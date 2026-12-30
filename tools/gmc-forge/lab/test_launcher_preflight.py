"""Launcher preflight refusal tests (never invoke isolated desktop or product)."""
from __future__ import annotations

import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile
import unittest

SCRIPT = Path(__file__).with_name("launcher_preflight.ps1").resolve()
ROOT = SCRIPT.parents[3]
WINPS = Path(os.environ.get("SystemRoot", "C:/Windows")) / "System32/WindowsPowerShell/v1.0/powershell.exe"


@unittest.skipUnless(os.name == "nt" and WINPS.is_file(), "Windows PowerShell 5.1 required")
class PreflightRefusals(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="forge-preflight-refusal-")
        self.addCleanup(self.temp.cleanup)
        self.fixture = Path(self.temp.name).resolve()
        self.manifest = self.fixture / "forge-lab-manifest.json"
        self.manifest.write_bytes(b"fixture metadata PRIVATE_SENTINEL")
        self.sha = hashlib.sha256(self.manifest.read_bytes()).hexdigest()

    def invoke(self, *, repo=ROOT, sha=None, logs=None):
        proc = subprocess.run([str(WINPS), "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(SCRIPT),
                               "-Repo", str(repo), "-Manifest", str(self.manifest),
                               "-ManifestSha", sha or self.sha, "-LogDir",
                               str(logs or self.fixture / "forge-launcher-preflight-refused")],
                              stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=20)
        self.assertEqual(proc.returncode, 2, proc.stderr.decode(errors="replace"))
        self.assertNotIn(b"PRIVATE_SENTINEL", proc.stdout + proc.stderr)
        out = json.loads(proc.stdout)
        self.assertEqual(out["status"], "BLOCKED")
        self.assertFalse(out["appCheckStarted"])
        self.assertFalse(out["sqlAccessed"])
        self.assertFalse(out["executionAllowed"])
        return out

    def test_bad_manifest_hash_has_no_side_effects(self):
        self.assertEqual(self.invoke(sha="0"*64)["reason"], "MANIFEST_HASH_MISMATCH")
        self.assertEqual(list(self.fixture.iterdir()), [self.manifest])

    def test_refuses_wrong_repo(self):
        self.assertEqual(self.invoke(repo=self.fixture)["reason"], "UNSAFE_OR_MISSING_INPUT")
        self.assertEqual(list(self.fixture.iterdir()), [self.manifest])

    def test_refuses_nonfresh_log_directory(self):
        logs = self.fixture / "forge-launcher-preflight-existing"
        logs.mkdir()
        sentinel = logs / "sentinel.txt"
        sentinel.write_bytes(b"keep")
        self.assertEqual(self.invoke(logs=logs)["reason"], "LOG_DIR_REFUSED")
        self.assertEqual(list(logs.iterdir()), [sentinel])
        self.assertEqual(sentinel.read_bytes(), b"keep")

    def test_refuses_log_name_or_shell_metacharacters(self):
        for name in ("bad-log", "forge-launcher-preflight-unsafe%value"):
            logs = self.fixture / name
            with self.subTest(name=name):
                self.assertEqual(self.invoke(logs=logs)["reason"], "LOG_DIR_REFUSED")
                self.assertFalse(logs.exists())


if __name__ == "__main__":
    unittest.main()
