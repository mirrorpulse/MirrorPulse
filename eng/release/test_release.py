"""Offline rehearsal. Exercise production publication logic against an in-memory API."""
from pathlib import Path
from contextlib import redirect_stdout
from io import StringIO
import os
import json
import tempfile
import unittest
from unittest.mock import patch

from candidate import assemble, digest, file_hash, files, load_plan, rank, require, resolve, review_link
from publish import deliver


class Fixture:
    def __init__(self):
        self.tags = {}
        self.release = None
        self.blobs = {}
        self.writes = []
        self.interrupt = None
        self.read_fault = False

    def releases(self):
        return [self.release.copy()] if self.release else []

    def refs(self, tag):
        return self.tags.copy()

    def call(self, path, method, body):
        self.writes.append((method, path))
        if path == "/git/refs":
            tag = body["ref"][10:]
            require(tag not in self.tags, "Concurrent tag")
            self.tags[tag] = body["sha"]
        elif path == "/releases":
            require(self.release is None and body["draft"], "Not a fresh draft")
            self.release = dict(body, id=7)
            return self.release.copy()
        else:
            require(path == "/releases/7" and method == "PATCH" and self.release["draft"], "Unexpected mutation")
            self.release.update(body)

    def assets(self, release):
        return [dict(name=name, id=i, state="uploaded", digest="sha256:" + digest(data))
                for i, (name, data) in enumerate(self.blobs.items())]

    def upload(self, release, path):
        require(path.name not in self.blobs and self.release["draft"], "Overwrite")
        self.blobs[path.name] = path.read_bytes()
        self.writes.append(("upload", path.name))
        if self.interrupt == len(self.blobs):
            raise TimeoutError()

    def readback(self, asset):
        return digest(self.blobs[asset["name"]]) if not self.read_fault else "0" * 64

    def anonymous(self, tag, expected):
        require(not self.release["draft"], "Still private")
        require({name: digest(data) for name, data in self.blobs.items()} == expected, "Public mismatch")


class Rehearsal(unittest.TestCase):
    def setUp(self):
        self.api = Fixture()
        self.source = "1" * 40
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.folder = Path(folder.name)
        self.plan = dict(load_plan(), publish=False)
        self.version = self.plan["version"]
        self.hashes = {}
        for arch in ("arm64", "x64"):
            path = self.folder / f"MirrorPulse-{self.version}-{arch}.msi"
            path.write_bytes(arch.encode())
            self.hashes[arch] = file_hash(path)
        self.lock = dict(mirrorPulseSourceSha=self.source, selection="stable", adapters=["a", "b", "c"])
        with redirect_stdout(StringIO()), patch("candidate.os.environ", dict(os.environ, GITHUB_RUN_ID="7", GITHUB_REPOSITORY="mirrorpulse/MirrorPulse")):
            self.checksum = assemble(self.folder, self.source, self.plan, self.hashes, self.lock)

    def send(self, lease=lambda: None):
        with patch("publish.os.environ", {}):
            deliver(self.api, self.folder, self.version, self.source, self.checksum, lease)

    def test_non_release_push_stops_before_freeze(self):
        with patch("candidate.os.environ", dict(os.environ, GITHUB_EVENT_NAME="push", BEFORE="2" * 40)), patch("candidate.output") as output:
            for active, change in ((False, b"plan"), (True, b""), (True, b"plan")):
                with patch("candidate.load_plan", return_value=dict(self.plan, publish=active)), patch("candidate.git", return_value=change):
                    with redirect_stdout(StringIO()):
                        resolve()
            output.assert_called_once_with("version", self.version)

    def test_approval_compares_the_exact_candidate_to_its_base(self):
        event = self.folder / "event.json"
        event.write_text(json.dumps({"before": "2" * 40, "pull_request": {"base": {"sha": "3" * 40}}}))
        for trigger, base in (("push", "2" * 40), ("pull_request", "3" * 40)):
            with patch("candidate.os.environ", dict(os.environ, GITHUB_EVENT_NAME=trigger, GITHUB_EVENT_PATH=str(event),
                                              GITHUB_REPOSITORY="mirrorpulse/MirrorPulse")):
                self.assertEqual(review_link(self.source),
                                 f"https://github.com/mirrorpulse/MirrorPulse/compare/{base}...{self.source}")

    def test_version_order(self):
        versions = ("0.255.255", "1.0.0-preview.1", "1.0.0-preview.255", "1.0.0", "1.0.1", "255.255.255")
        self.assertEqual(sorted(reversed(versions), key=rank), list(versions))
        for bad in ("01.0.0", "256.0.0", "1.0.0-preview.0", "1.0.0-preview.256", "1.0.0+nightly"):
            with self.assertRaises(ValueError):
                rank(bad)

    def test_denied_or_expired(self):
        def reject():
            raise PermissionError()
        with self.assertRaises(PermissionError):
            self.send(reject)
        self.assertFalse(self.api.writes)

    def test_wrong_sha(self):
        self.source = "a" * 40
        with self.assertRaises(ValueError):
            self.send()
        self.assertFalse(self.api.writes)

    def test_missing_or_changed_evidence(self):
        with self.assertRaises(ValueError):
            assemble(self.folder, self.source, dict(self.plan, publish=True, desktop={"inputs": "stale"}),
                     self.hashes, self.lock)

    def test_altered_candidate(self):
        (self.folder / files(self.version)[0]).write_bytes(b"replacement")
        with self.assertRaises(ValueError):
            self.send()
        self.assertFalse(self.api.writes)

    def test_conflict_and_downgrade(self):
        for tag in ("v" + self.version, "v255.255.255"):
            self.api.tags = {tag: "3" * 40}
            with self.assertRaises(ValueError):
                self.send()
        self.assertFalse(self.api.writes)

    def test_half_upload_and_public_replay(self):
        self.api.interrupt = 2
        with self.assertRaises(TimeoutError):
            self.send()
        self.assertTrue(self.api.release["draft"])
        self.send()
        self.assertFalse(self.api.release["draft"])
        writes = self.api.writes.copy()
        self.send()
        self.assertEqual(self.api.writes, writes)

    def test_draft_asset_replaced(self):
        self.api.interrupt = 3
        with self.assertRaises(TimeoutError):
            self.send()
        self.api.blobs[files(self.version)[0]] = b"wrong"
        with self.assertRaises(ValueError):
            self.send()
        self.assertTrue(self.api.release["draft"])

    def test_readback(self):
        self.api.read_fault = True
        with self.assertRaises(ValueError):
            self.send()
        self.assertTrue(self.api.release["draft"])

    def test_new_main_during_upload(self):
        def guard():
            if self.api.blobs:
                raise ValueError("superseded")
        with self.assertRaises(ValueError):
            self.send(guard)
        self.assertTrue(self.api.release["draft"])

    def test_public_failure_does_not_retract_or_replace(self):
        with redirect_stdout(StringIO()), patch.object(self.api, "anonymous", side_effect=TimeoutError):
            with self.assertRaises(TimeoutError):
                self.send()
        self.assertFalse(self.api.release["draft"])
        writes = self.api.writes.copy()
        self.api.blobs["source.json"] = b"replacement"
        with self.assertRaises(ValueError):
            self.send()
        self.assertEqual(writes, self.api.writes)


if __name__ == "__main__":
    unittest.main()
