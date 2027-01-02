"""Publish a verified main artifact. No mutation of existing public assets."""
import http.client
import json
import os
from pathlib import Path
import re
import subprocess
import time
import urllib.request

from candidate import VERSION, digest, file_hash, files, git, load_plan, rank, require, sums


class GitHub:
    def __init__(self, repository):
        self.repo = repository
        self.base = "repos/" + repository

    def call(self, path, method="GET", body=None, pages=False):
        command = ["gh", "api", self.base + path, "--method", method]
        if pages:
            command.extend(["--paginate", "--slurp"])
        data = None
        if body is not None:
            command.extend(["--input", "-"])
            data = json.dumps(body).encode()
        response = subprocess.check_output(command, input=data, timeout=90)
        decoded = json.loads(response)
        return [item for page in decoded for item in page] if pages else decoded

    def releases(self):
        return self.call("/releases?per_page=100", pages=True)

    def refs(self, tag):
        return {item["ref"][10:]: item["object"]["sha"]
                for item in self.call("/git/matching-refs/tags/v")}

    def assets(self, release):
        return self.call(f"/releases/{release}/assets?per_page=100", pages=True)

    def upload(self, release, path):
        # Avoid sending the installation token to an arbitrary URL from a response.
        connection = http.client.HTTPSConnection("uploads.github.com", timeout=300)
        try:
            with path.open("rb") as stream:
                connection.request("POST", f"/{self.base}/releases/{release}/assets?name={path.name}",
                                   body=stream, headers={"Authorization": "Bearer " + os.environ["GH_TOKEN"],
                                   "Content-Type": "application/octet-stream",
                                   "Content-Length": str(path.stat().st_size),
                                   "User-Agent": "MirrorPulse-release"})
                response = connection.getresponse()
                require(response.status == 201, f"Asset upload failed ({response.status})")
                response.read()
        finally:
            connection.close()

    def readback(self, asset):
        return digest(subprocess.check_output(["gh", "api", self.base + "/releases/assets/" +
                      str(asset["id"]), "-H", "Accept: application/octet-stream"], timeout=300))

    def anonymous(self, tag, expected):
        for attempt in range(5):
            try:
                with urllib.request.urlopen("https://api.github.com/" + self.base +
                                            "/releases/tags/" + tag, timeout=45) as stream:
                    release = json.load(stream)
                require(not release["draft"] and release["tag_name"] == tag, "Wrong public release")
                require(sorted(a["name"] for a in release["assets"]) == sorted(expected), "Public asset set changed")
                for name, checksum in expected.items():
                    url = f"https://github.com/{self.repo}/releases/download/{tag}/{name}"
                    with urllib.request.urlopen(url, timeout=300) as stream:
                        require(digest(stream.read()) == checksum, "Public asset mismatch")
                return
            except OSError:
                if attempt == 4:
                    raise
                time.sleep(10 * (attempt + 1))


def inspect(api, version, sha):
    tag = "v" + version
    releases = api.releases()
    refs = api.refs(tag)
    matches = [r for r in releases if r["tag_name"] == tag]
    require(len(matches) <= 1, "Ambiguous drafts")
    existing = matches[0] if matches else None
    if tag in refs:
        require(refs[tag] == sha, "Version tag conflict")
    if existing:
        require(existing["target_commitish"] == sha and tag in refs, "Conflicting release source")
        if not existing["draft"]:
            return existing
    for other in set(refs) | {r["tag_name"] for r in releases}:
        if other.startswith("v") and VERSION.fullmatch(other[1:]):
            require(rank(other[1:]) <= rank(version), "Refusing a downgrade")
    return existing


def deliver(api, directory, version, sha, checksum, check_lease):
    require(sorted(p.name for p in directory.iterdir()) == sorted(files(version)), "Unexpected candidate files")
    payload = sums(directory, version)
    require(digest(payload) == checksum and (directory / "SHA256SUMS").read_bytes() == payload,
            "Candidate digest changed")
    manifest = json.loads((directory / "source.json").read_bytes())
    require(manifest["source"] == sha and manifest["version"] == version, "Candidate source mismatch")
    expected = {name: file_hash(directory / name) for name in files(version)}
    tag = "v" + version
    metadata = {"tag_name": tag, "target_commitish": sha, "name": "MirrorPulse " + version,
                "body": (directory / "release-notes.md").read_text(encoding="utf8").strip() +
                        f"\n\n<!-- source={sha} sha256sums={checksum} -->",
                "prerelease": "-preview." in version}
    existing = inspect(api, version, sha)
    if not existing or existing["draft"]:
        check_lease()
        if tag not in api.refs(tag):
            api.call("/git/refs", "POST", {"ref": "refs/tags/" + tag, "sha": sha})
        if not existing:
            existing = api.call("/releases", "POST", dict(metadata, draft=True))
    require(all(existing[k] == v for k, v in metadata.items()), "Existing release metadata conflict")
    release = existing["id"]
    assets = api.assets(release)
    names = [a["name"] for a in assets]
    require(len(names) == len(set(names)) and set(names) <= expected.keys(), "Unexpected remote assets")
    if existing["draft"]:
        for name in files(version):
            if name not in names:
                api.upload(release, directory / name)
        assets = api.assets(release)
    require(sorted(a["name"] for a in assets) == sorted(expected), "Incomplete remote set")
    for asset in assets:
        name = asset["name"]
        require(asset["state"] == "uploaded" and asset["digest"] == "sha256:" + expected[name] and
                api.readback(asset) == expected[name], f"Remote bytes changed: {name}")
    if existing["draft"]:
        check_lease()
        current = inspect(api, version, sha)
        require(current and current["id"] == release and current["draft"] and
                all(current[k] == v for k, v in metadata.items()), "Draft changed during verification")
        require(sorted((a["id"], a["name"], a["digest"]) for a in api.assets(release)) ==
                sorted((a["id"], a["name"], a["digest"]) for a in assets), "Assets replaced")
        api.call(f"/releases/{release}", "PATCH", {"draft": False,
                 "make_latest": "false" if metadata["prerelease"] else "true"})
    try:
        api.anonymous(tag, expected)
        require(api.refs(tag).get(tag) == sha, "Public tag changed")
        if "GITHUB_STEP_SUMMARY" in os.environ:
            with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf8") as summary:
                print(f"Release {release} · https://github.com/{os.environ['GITHUB_REPOSITORY']}/releases/tag/{tag}\n\n"
                      f"Tag target {sha} · anonymous asset digests verified\n\n"
                      + "\n".join(f"- {name} {value}" for name, value in expected.items()), file=summary)
    except Exception:
        print("::error::Public verification failed. Preserve this version. Investigate and issue a higher version.")
        raise


def main():
    env = os.environ
    plan = load_plan()
    require(plan["publish"] and env["GITHUB_EVENT_NAME"] == "push" and
            env["GITHUB_REF"] == "refs/heads/main" and env["GITHUB_REPOSITORY"].lower() == "mirrorpulse/mirrorpulse",
            "Publication restricted to main")
    api = GitHub(env["GITHUB_REPOSITORY"])
    sha = env["GITHUB_SHA"]
    require(git("rev-parse", "HEAD").decode().strip() == sha, "Unexpected checkout")

    def lease():
        require(0 <= time.time() - int(env["VERIFIED_AT"]) < 86400, "Approval expired")
        require(api.call("/git/ref/heads/main")["object"]["sha"] == sha, "Newer main supersedes candidate")

    deliver(api, Path("candidate"), plan["version"], sha, env["CHECKSUM"], lease)


if __name__ == "__main__":
    main()
