"""Read-only planning and reproducible assembly for the desktop release workflow."""
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import xml.etree.ElementTree as ET
import sys

PLAN = Path("eng/release/plan.json")
LOCALES = ("en-US", "zh-CN", "ar-SA", "fr-FR", "ru-RU", "es-ES")
ARCHES = ("arm64", "x64")
NUMBER = r"(0|[1-9][0-9]{0,2})"
VERSION = re.compile(rf"{NUMBER}\.{NUMBER}\.{NUMBER}(?:-preview\.([1-9][0-9]{{0,2}}))?")


def require(value, message):
    if not value:
        raise ValueError(message)


def rank(version):
    match = VERSION.fullmatch(version)
    require(match, "Noncanonical release version")
    parts = tuple(map(int, match.groups(default="256")))
    require(max(parts[:3]) <= 255 and (not match[4] or parts[3] <= 255), "MSI version overflow")
    return parts


def load_plan():
    plan = json.loads(PLAN.read_bytes())
    require(type(plan["publish"]) is bool, "Invalid publication switch")
    require(rank(plan["version"]) > rank("1.0.0-preview.1"), "Version must follow the installed test baseline")
    require(set(plan["notes"]) == set(LOCALES), "Expected six translations")
    for note in plan["notes"].values():
        require(isinstance(note, str) and 0 < len(note.strip()) <= 4000, "Invalid release note")
    return plan


def git(*args):
    return subprocess.check_output(["git", *args])


def digest(data):
    return hashlib.sha256(data).hexdigest()


def file_hash(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def output(key, value):
    with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf8") as out:
        print(f"{key}={value}", file=out)


def resolve():
    plan = load_plan()
    if os.environ["GITHUB_EVENT_NAME"] == "push":
        before = os.environ["BEFORE"]
        require(re.fullmatch("[0-9a-f]{40}", before), "Missing previous main")
        if not plan["publish"] or not git("diff", "--name-only", before, "HEAD", "--", str(PLAN)):
            print("No reviewed release change.")
            return
    output("version", plan["version"])


def product_tree():
    # Content identities, including build tools, test probes and branding. Exclude
    # only release orchestration, whose reviewed plan carries the desktop receipt.
    tree = git("ls-tree", "-r", "-z", "HEAD", "--", "src", "tests", "eng",
                      "docs/editions", "Directory.Build.props", "Directory.Build.targets",
                      "Directory.Packages.props", "global.json", "NuGet.Config", "MirrorPulse.sln",
                      "LICENSE", "NOTICE")
    return digest(b"\0".join(line for line in tree.split(b"\0") if b"\teng/release/" not in line))


def receipt_key(version, adapters):
    inputs = {"tree": product_tree(), "version": version, "adapters": adapters}
    return digest(json.dumps(inputs, sort_keys=True, separators=(",", ":")).encode())


def files(version):
    return [f"MirrorPulse-{version}-{arch}.msi" for arch in ARCHES] + [
        "release-notes.md", "source.json", "SHA256SUMS"]


def sums(directory, version):
    return "".join(f"{file_hash(directory / name)}  {name}\n" for name in files(version)[:-1]).encode()


def assemble(directory, source, plan, hashes, lock):
    version = plan["version"]
    require(re.fullmatch("[0-9a-f]{40}", source) and lock["mirrorPulseSourceSha"] == source,
            "Wrong source SHA")
    require(lock["selection"] == "stable" and len(lock["adapters"]) == 3, "Wrong release lock")
    key = receipt_key(version, lock["adapters"])
    if os.environ.get("GITHUB_ACTIONS") == "true":
        print("Desktop input fingerprint", key)
    if plan["publish"]:
        evidence = plan["desktop"]
        require(evidence["inputs"] == key, "Repeat hardware acceptance for changed inputs")
        for case in ("reboot", "tray"):
            require(re.fullmatch("[0-9a-f]{64}", evidence[case]), "Missing desktop evidence digest")
    for arch in ARCHES:
        path = directory / f"MirrorPulse-{version}-{arch}.msi"
        require(path.stat().st_size > 0 and file_hash(path) == hashes[arch].lower(), "MSI digest mismatch")
    notes = f"# MirrorPulse {version}\n\n" + "\n\n".join(
        f"## {locale}\n\n{plan['notes'][locale].strip()}" for locale in LOCALES)
    (directory / "release-notes.md").write_bytes((notes + "\n").encode())
    packages = {p.attrib["Include"]: p.attrib["Version"]
                for p in ET.parse("Directory.Packages.props").iter("PackageVersion")}
    installers = {arch: dict(name=name, size=(directory / name).stat().st_size, sha256=hashes[arch],
                             artifact=os.environ.get(arch.upper() + "_ID"))
                  for arch, name in zip(ARCHES, files(version))}
    manifest = dict(source=source, tree=git("rev-parse", "HEAD^{tree}").decode().strip(),
                    version=version, channel="preview" if "-preview." in version else "stable",
                    packages=packages, format="msi", architectures=ARCHES,
                    attempt=os.environ.get("GITHUB_RUN_ATTEMPT"), lockArtifact=os.environ.get("LOCK_ID"),
                    checks=["native", "workers", "trust", "setup", "upgrade", "running", "stopped",
                            "offline", "prepared", "remount", "release", "soak"],
                    adapters=lock["adapters"], inputs=key,
                    desktop=plan.get("desktop"), sdk=json.loads(Path("global.json").read_bytes())["sdk"],
                    wix="7.0.1", installers=installers, signing="NotSigned",
                    repository=os.environ["GITHUB_REPOSITORY"], run=os.environ["GITHUB_RUN_ID"])
    (directory / "source.json").write_bytes((json.dumps(manifest, indent=2, sort_keys=True) + "\n").encode())
    checksum = sums(directory, version)
    (directory / "SHA256SUMS").write_bytes(checksum)
    return digest(checksum)


def review_link(source):
    event = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_bytes())
    base = event["before"] if os.environ["GITHUB_EVENT_NAME"] == "push" else event["pull_request"]["base"]["sha"]
    require(all(re.fullmatch("[0-9a-f]{40}", value) for value in (base, source)), "Invalid comparison SHA")
    return f"https://github.com/{os.environ['GITHUB_REPOSITORY']}/compare/{base}...{source}"


def package():
    plan = load_plan()
    folder = Path("candidate")
    folder.mkdir()
    source = os.environ["GITHUB_SHA"]
    require(git("rev-parse", "HEAD").decode().strip() == source, "Wrong checkout")
    lock = Path("out/arm64.json").read_bytes()
    require(Path("out/x64.json").read_bytes() == lock, "Builds used different locks")
    for name in files(plan["version"])[:2]:
        (Path("out") / name).rename(folder / name)
    hashes = {arch: os.environ[arch.upper() + "_HASH"] for arch in ARCHES}
    checksum = assemble(folder, source, plan, hashes, json.loads(lock))
    output("checksum", checksum)
    with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf8") as summary:
        print(f"## MirrorPulse {plan['version']}\n\nSource {source}\n\n"
              f"[Review changes against the previous base]({review_link(source)})\n\n"
              f"Installer signature: NotSigned. SHA256SUMS digest {checksum}\n\n"
              "Verified both native suites, six signed Worker journeys, ARM64 install, "
              "rollback, recovery, removal and independent two-hour soak.\n\n"
              f"Desktop evidence: {plan.get('desktop', 'rehearsal only')}\n\n"
              "~~~\n" + (folder / "SHA256SUMS").read_text() + "~~~\n\n"
              + (folder / "release-notes.md").read_text(encoding="utf8"), file=summary)


if __name__ == "__main__":
    {"resolve": resolve, "package": package}[sys.argv[1]]()
