"""Synthetic review tests only: no SQL, WPF, product build or real fixtures."""
from datetime import datetime, timedelta, timezone
import hashlib
import contextlib
import io
import json
from pathlib import Path
import socket
import subprocess
import tempfile
import unittest
from unittest import mock
import uuid

import lab_plan as lab


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


class LabPlanTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory(prefix="forge-lab-synthetic-")
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve()
        self.repo = self.root / "checkout"
        self.repo.mkdir()
        self.fixture = self.root / "fixture"
        self.fixture.mkdir()
        self.home = self.root / "home"
        self.home.mkdir()
        patch = mock.patch.object(lab.Path, "home", return_value=self.home)
        patch.start()
        self.addCleanup(patch.stop)
        self.manifest = self.fixture / lab.MANIFEST
        self.run_dir = self.fixture / ("forge-run-" + uuid.uuid4().hex)
        self.db = "GmcSmetaPilot_Test_Dot_ForgeSynthetic" + uuid.uuid4().hex[:6]
        self.guid = str(uuid.uuid4())
        self.deployment = uuid.uuid4().hex
        self.epoch = str(uuid.uuid4())
        self.runner = self.repo / lab.RUNNER
        self.runner.parent.mkdir(parents=True)
        self.runner.write_text(
            f'private const string Db="{self.db}";\n'
            f'private static readonly Guid DbGuid=Guid.Parse("{self.guid}");\n'
            f'var expectedDeployment=alternate?Other:"{self.deployment}";\n'
            f'var expectedEpoch=alternate?Other:Guid.Parse("{self.epoch}");\n'
            'private const long A=71128,B=71130,LinkedA=4496,LinkedB=4489;\n', encoding="utf-8")
        self.exe = self.repo / lab.EXECUTABLE
        self.exe.parent.mkdir(parents=True)
        self.exe.write_bytes(b"not an executable, only synthetic hash")
        self.exe.with_suffix(".dll").write_bytes(b"not an assembly, only synthetic hash")
        self.git("init", "-q")
        self.git("add", "--", lab.RUNNER.as_posix())
        self.git("-c", "user.name=Forge Synthetic", "-c", "user.email=synthetic@example.invalid", "commit", "-qm", "synthetic runner metadata only")
        self.commit = self.git("rev-parse", "HEAD").strip()
        files = {"approvedTarget": "approved-target.json", "restore": "restore-proof.json",
                 "nativeJ0": "native-before-wpf.log", "officialStatus": "runtime-status.json", "build": "build.log"}
        evidence = {}
        for kind, filename in files.items():
            path = self.fixture / filename
            # Target is opaque: deliberately invalid JSON containing a fake
            # secret is NEVER parsed or echoed by the planner.
            path.write_text("SYNTHETIC_PROOF " + kind + " FAKE_SECRET_NOT_FOR_OUTPUT", encoding="utf-8")
            evidence[kind] = {"file": filename, "sha256": digest(path)}
        self.data = {
            "schema": lab.SCHEMA, "case": lab.CASE,
            "approval": {"reviewed": True, "freshDisposableCopy": True},
            "identity": {"machine": socket.gethostname(), "transport": "localhost", "integratedWindows": True,
                         "database": self.db, "databaseGuid": self.guid, "deploymentId": self.deployment,
                         "epoch": self.epoch, "documentId": 30072, "positions": [71128, 71130]},
            "restore": {"newDatabase": True, "withReplace": False, "sourceBackupSha256": "a" * 64,
                        "headerOnly": True, "verifyOnlyWithChecksum": True},
            "native": {"verifiedIdentity": True, "journalCount": 0, "originalEqual": True, "runtimeReady": True,
                       "rowCount": 47, "observedAtUtc": self.when()},
            "build": {"repoSha": self.commit, "apphostSha256": digest(self.exe),
                      "managedSha256": digest(self.exe.with_suffix(".dll")), "runnerSha256": digest(self.runner)},
            "evidence": evidence,
        }

    def git(self, *args):
        return subprocess.run(["git", "-C", str(self.repo), *args], check=True, capture_output=True,
                              text=True, timeout=15, shell=False).stdout

    def when(self, minutes=0):
        return (datetime.now(timezone.utc) - timedelta(minutes=minutes)).strftime("%Y-%m-%dT%H:%M:%SZ")

    def result(self, *, case=lab.CASE, run=None, exe=None):
        self.manifest.write_text(json.dumps(self.data), encoding="utf-8")
        return lab.plan(self.repo, self.manifest, run or self.run_dir, exe or self.exe, case)

    def blocked(self, code, **kwargs):
        result = self.result(**kwargs)
        self.assertEqual("BLOCKED", result["status"], result)
        self.assertEqual(code, result["reason"], result)
        self.assertFalse(result["executionAllowed"])
        self.assertFalse(result["accepted"])
        self.assertFalse(result["sqlAccessed"])
        self.assertEqual(0, result["wpfProcessesStarted"])
        self.assertFalse(self.run_dir.exists())
        self.assertNotIn("FAKE_SECRET", json.dumps(result))

    def test_hash_matched_plan_is_review_only(self):
        before = sorted(path.name for path in self.fixture.iterdir())
        result = self.result()
        self.assertEqual("READY_FOR_REVIEW", result["status"], result)
        self.assertEqual(lab.MODE, result["mode"])
        self.assertEqual(["a", "b"], [x["role"] for x in result["roles"]])
        self.assertEqual(47, result["rowCount"])
        self.assertFalse(result["perfAcceptance"])
        self.assertFalse(result["executionAllowed"])
        self.assertFalse(result["accepted"])
        self.assertFalse(result["nativeFreshnessLiveVerified"])
        self.assertEqual(0, result["filesCreated"])
        self.assertEqual(0, result["wpfProcessesStarted"])
        self.assertEqual(sorted(before + [lab.MANIFEST]), sorted(path.name for path in self.fixture.iterdir()))
        self.assertNotIn("FAKE_SECRET", json.dumps(result))
        self.assertNotIn(str(self.fixture), json.dumps(result))

    def test_unknown_case(self):
        self.blocked("UNKNOWN_CASE", case="--office-guid-transition")

    def test_cli_malformed_secret_not_echoed(self):
        stdout = io.StringIO()
        stderr = io.StringIO()
        with contextlib.redirect_stdout(stdout), contextlib.redirect_stderr(stderr):
            status = lab.main(["--connection", "FAKE_SECRET"])
        self.assertEqual(2, status)
        self.assertEqual("INVALID_CLI_ARGUMENTS", json.loads(stdout.getvalue())["reason"])
        self.assertNotIn("FAKE_SECRET", stdout.getvalue() + stderr.getvalue())

    def test_wrong_host(self):
        self.data["identity"]["machine"] = "some-remote-host"
        self.blocked("LOCAL_WINDOWS_IDENTITY_REQUIRED")

    def test_wrong_transport(self):
        self.data["identity"]["transport"] = "tcp:office,1433"
        self.blocked("LOCAL_WINDOWS_IDENTITY_REQUIRED")

    def test_production_ish_names(self):
        for name in ("GmcSmeta", "GmcSmetaPilot_Cutover", "GmcSmetaPilot_Test_Dot_Production", "GmcSmetaPilot_Test_Dot_Office"):
            with self.subTest(name=name):
                self.data["identity"]["database"] = name
                self.blocked("TEST_DATABASE_REQUIRED")

    def test_consumed_ordinary_identity_any_old_pin(self):
        for key, old in (("database", lab.OLD_DATABASE), ("databaseGuid", lab.OLD_GUID),
                         ("deploymentId", lab.OLD_DEPLOYMENT), ("epoch", lab.OLD_EPOCH)):
            with self.subTest(key=key):
                original = self.data["identity"][key]
                self.data["identity"][key] = old
                self.blocked("HISTORICAL_FIXTURE_CONSUMED")
                self.data["identity"][key] = original

    def test_not_fresh_restore(self):
        self.data["restore"]["withReplace"] = True
        self.blocked("FRESH_RESTORE_PROOF_REQUIRED")

    def test_journal_not_zero(self):
        self.data["native"]["journalCount"] = 1
        self.blocked("NATIVE_J0_PROOF_REQUIRED")

    def test_old_j0_record(self):
        self.data["native"]["observedAtUtc"] = self.when(16)
        self.blocked("J0_PROOF_STALE")

    def test_reused_attempt(self):
        (self.fixture / "wpf-attempt.json").write_text("{}", encoding="utf-8")
        self.blocked("ATTEMPT_ALREADY_EXISTS")

    def test_reused_native_barrier(self):
        (self.home / "GMC_S01_Dot_20261225" / ("pospairPeerWpf-barriers-" + uuid.UUID(self.guid).hex)).mkdir(parents=True)
        self.blocked("NATIVE_ROLE_BARRIER_EXISTS")

    def test_run_dir_outside_fixture(self):
        self.blocked("RUN_DIR_OUTSIDE_FIXTURE", run=self.root / self.run_dir.name)

    def test_evidence_escape(self):
        self.data["evidence"]["restore"]["file"] = "../outside.log"
        self.blocked("EVIDENCE_PATH_UNSAFE")

    def test_missing_proof(self):
        (self.fixture / "native-before-wpf.log").unlink()
        self.blocked("EVIDENCE_FILE_MISSING")

    def test_wrong_proof_hash(self):
        self.data["evidence"]["restore"]["sha256"] = "b" * 64
        self.blocked("EVIDENCE_SHA_MISMATCH")

    def test_credential_fields_rejected_without_echo(self):
        self.data["identity"]["password"] = "FAKE_SECRET"
        self.blocked("IDENTITY_REQUIRED")

    def test_exe_escape(self):
        self.blocked("EXECUTABLE_PATH_NOT_ALLOWLISTED", exe=self.fixture / self.exe.name)

    def test_managed_assembly_hash(self):
        self.exe.with_suffix(".dll").write_bytes(b"different")
        self.blocked("MANAGED_ASSEMBLY_SHA_MISMATCH")

    def test_new_fixture_needs_matching_source_pin(self):
        self.data["identity"]["databaseGuid"] = str(uuid.uuid4())
        self.blocked("FRESH_REVIEWED_SOURCE_PIN_REQUIRED")

    def test_build_head_mismatch(self):
        self.data["build"]["repoSha"] = "f" * 40
        self.blocked("BUILD_SOURCE_SHA_MISMATCH")

    def test_tracked_dirty_source(self):
        with self.runner.open("a", encoding="utf-8") as stream:
            stream.write("// edited after build\n")
        self.blocked("TRACKED_SOURCE_DIRTY")


if __name__ == "__main__":
    unittest.main()
