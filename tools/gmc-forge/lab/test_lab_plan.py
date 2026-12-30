"""Synthetic review tests only: no SQL, WPF, product build or real fixtures."""
from datetime import datetime, timedelta, timezone
import hashlib
import contextlib
import io
import json
from pathlib import Path
import socket
import shutil
import subprocess
import tempfile
import unittest
from unittest import mock
import uuid

import lab_plan as lab


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


class LabPlanTests(unittest.TestCase):
    def test_consumed_h_any_identity_pin_never_replay(self):
        keys = ("database", "databaseGuid", "deploymentId", "epoch")
        original = dict(self.data["identity"])
        # Each component independently denies replay; also deny the complete
        # exact historical tuple even if no attempt file exists in this fixture.
        for key, old in zip(keys, lab.CONSUMED_H):
            with self.subTest(key=key):
                self.data["identity"][key] = old
                try:
                    self.blocked("CONSUMED_NATURAL_H_FIXTURE")
                finally:
                    self.data["identity"] = dict(original)
        self.data["identity"].update(zip(keys, lab.CONSUMED_H))
        try:
            self.blocked("CONSUMED_NATURAL_H_FIXTURE")
        finally:
            self.data["identity"] = dict(original)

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


class NaturalTwinPlanTests(unittest.TestCase):
    test_consumed_h_any_identity_pin_never_replay = LabPlanTests.test_consumed_h_any_identity_pin_never_replay
    git = LabPlanTests.git
    when = LabPlanTests.when

    def setUp(self):
        # Every positive fixture is synthetic. Production's immutable reviewed
        # evidence pin is replaced *only* inside this test process.
        LabPlanTests.setUp(self)
        self.data["case"] = lab.TWIN_CASE
        self.data["identity"].update(documentId=20066, positions=[57957, 57973])
        self.data["restore"]["sourceBackupSha256"] = lab.TWIN_BACKUP_SHA
        self.data["native"]["rowCount"] = 1248
        paths = {"approvedTarget": "approved-target.json", "restore": "restore-proof.json",
                 "nativeJ0": "native-twin-installed-j0-proof.log",
                 "officialStatus": "runtime-evidence/installation-status.json",
                 "naturalBinding": "natural-twin-j0-binding.json", "build": "build.log"}
        evidence = {}
        identity = self.data["identity"]
        restore = self.fixture / paths["restore"]
        restore.write_text(json.dumps({"Database": self.db, "DatabaseGuid": self.guid,
                         "BackupSha256": lab.TWIN_BACKUP_SHA, "RestoreExit": 0, "UseReplace": False}), encoding="utf-8")
        official = self.fixture / paths["officialStatus"]
        official.parent.mkdir()
        official.write_text(json.dumps({"Status": "INSTALLED_NOT_FUNCTIONALLY_ACCEPTED", "Server": identity["machine"],
                            "Database": self.db, "DatabaseGuid": self.guid, "Deployment": self.deployment, "Epoch": self.epoch,
                            "OriginalValuesVerifiedBeforeCommit": True, "ContractVersion": 1}), encoding="utf-8")
        native_log = self.fixture / paths["nativeJ0"]
        native_log.write_text("FORGE_NATURAL_TWIN_INSTALLED_J0_PASS|1248|2|39|0|1|1\n", encoding="utf-8")
        self.data["native"]["observedAtUtc"] = datetime.fromtimestamp(native_log.stat().st_mtime, timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
        self.sql = self.fixture / "native-twin-installed-j0-proof.sql"
        self.sql.write_text("synthetic proof text only; not executed", encoding="utf-8")
        self.build_log = self.fixture / paths["build"]
        self.build_log.write_text("Build succeeded.\n    0 Warning(s)\n    0 Error(s)\nTime Elapsed 00:00:01.00\n", encoding="utf-8")
        positions = [
            {"Id":57957,"SystemId":32560,"CatalogId":34791,"Quantity":2,"SalePrice":115059,"PurchasePrice":69035.4,"WorkCost":10000,
             "QtySqlIeeeHex":"4000000000000000","SaleSqlIeeeHex":"40FC173000000000","PlanSqlIeeeHex":"40F0DAB666666666","WorkCostSqlIeeeHex":"40C3880000000000",
             "WorkPrice":None,"WorkSell":None,"RetainedCostFact":None,"RetainedProcurementId":4587,"FormulaEmptyObject":True},
            {"Id":57973,"SystemId":32560,"CatalogId":55188,"Quantity":1,"SalePrice":1716,"PurchasePrice":858,"WorkCost":500,
             "QtySqlIeeeHex":"3FF0000000000000","SaleSqlIeeeHex":"409AD00000000000","PlanSqlIeeeHex":"408AD00000000000","WorkCostSqlIeeeHex":"407F400000000000",
             "WorkPrice":None,"WorkSell":None,"RetainedCostFact":None,"RetainedProcurementId":4255,"FormulaEmptyObject":True},
        ]
        self.binding_data = {"Status":"INSTALLED_TWIN_NATIVE_J0_REVIEWED_NOT_FUNCTIONALLY_ACCEPTED", "Case":lab.TWIN_CASE,
            "Identity":identity,"Native":self.data["native"],"RuntimeStartupVerified":False,"WpfAttempt":False,"Accepted":False,"ExecutionAllowed":False,
            "AuthoredFreshSqlExactMatch":True,"NativeStructuralAbsenceGuardsPassed":True,"CanonicalOriginalTables":39,"RawMetaRevUnchanged":True,"OriginalAuditCount":27657,"OriginalAuditMax":117193,
            "SourceBackupSha256":lab.TWIN_BACKUP_SHA,"ApprovedTargetSha256":digest(self.fixture / paths["approvedTarget"]),
            "OfficialStatusSha256":digest(official),"IndependentProofLog":paths["nativeJ0"],"IndependentProofLogSha256":digest(native_log),
            "IndependentProofFile":self.sql.name,"IndependentProofSha256":digest(self.sql),"Positions":positions,
            "Owner":{"ObjectId":10016,"CompanyId":2,"SmrMode":"sum","StageRest":0,"Locked":0,"Form":"","AnnexBytes":0,"StageOf":None,"BaseContractId":None,"AgreementId":None,"ObjectArchived":0,"OwnerActs":0}}
        self.binding_file = self.fixture / paths["naturalBinding"]
        self.binding_file.write_text(json.dumps(self.binding_data), encoding="utf-8")
        for kind, filename in paths.items():
            evidence[kind] = {"file":filename, "sha256":digest(self.fixture / filename)}
        self.fixed = {k:(v["file"], v["sha256"]) for k,v in evidence.items() if k != "build"}
        for patch in (mock.patch.object(lab, "TWIN_FIXED_EVIDENCE", self.fixed), mock.patch.object(lab,"TWIN_PROOF", (self.sql.name,digest(self.sql)))):
            patch.start()
            self.addCleanup(patch.stop)
        self.data["evidence"] = evidence
        self.twin_runner = self.repo / lab.TWIN_RUNNER
        self.twin_runner.write_text(
            f'internal const string NaturalDb="{self.db}";\n'
            f'internal static readonly Guid NaturalGuid=Guid.Parse("{self.guid.upper()}");\n'
            f'internal const string NaturalDeployment="{self.deployment}";\n'
            f'internal static readonly Guid NaturalEpoch=Guid.Parse("{self.epoch}");\n'
            f'internal const string NaturalManifest=@"{self.fixture / paths["approvedTarget"]}";\n'
            f'internal const string NaturalManifestSha="{evidence["approvedTarget"]["sha256"].upper()}";\n'
            'internal const long A=57957,B=57973;\ninternal const int Document=20066;\ninternal const string Positions="57957,57973";\n'
            'using var stream=File.OpenRead(NaturalManifest);\nif(Convert.ToHexString(SHA256.HashData(stream))!=NaturalManifestSha)\n', encoding="utf-8")
        with self.runner.open("a", encoding="utf-8") as source:
            source.write(f'bool naturalTwin=Environment.GetEnvironmentVariable("{lab.TWIN_SELECTOR}")=="1";\n'
                         'if(naturalTwin)RuntimeTwinTwoWpfClientsChecks.RequireNaturalManifest();\n'
                         'Need(!naturalTwin||!twinPair&&!three&&!stale&&!company&&!grouped&&!sameRoot&&!linked,\n'
                         'var profile=Path.Combine(barriers,"profile-"+role);\n'
                         '"GMC_S01_Dot_20261225",(naturalTwin?"forgeNaturalTwinWpf-barriers-":Other)\n'
                         'using(var claim=new StreamWriter(new FileStream(Marker(role!,"claimed"),FileMode.CreateNew,FileAccess.Write,FileShare.None)))\n')
            for field in ("Db", "Guid", "Deployment", "Epoch"):
                source.write(f'var expected{field}=naturalTwin?RuntimeTwinTwoWpfClientsChecks.Natural{field}:Other;\n')
        self.repin_build()

    def repin_build(self):
        self.git("add", "--", lab.RUNNER.as_posix(), lab.TWIN_RUNNER.as_posix())
        self.git("-c", "user.name=Forge Synthetic", "-c", "user.email=synthetic@example.invalid", "commit", "-qm", "synthetic Twin pin only")
        self.data["build"].update(repoSha=self.git("rev-parse", "HEAD").strip(), runnerSha256=digest(self.runner), twinRunnerSha256=digest(self.twin_runner), exitCode=0)

    def result(self, *, case=lab.TWIN_CASE, run=None):
        self.manifest.write_text(json.dumps(self.data), encoding="utf-8")
        return lab.plan(self.repo, self.manifest, run or self.run_dir, self.exe, case)

    def blocked(self, code, **kwargs):
        result = self.result(**kwargs)
        self.assertEqual("BLOCKED", result["status"], result)
        self.assertEqual(code, result["reason"], result)
        self.assertFalse(result["executionAllowed"])
        self.assertFalse(result["accepted"])
        self.assertFalse(self.run_dir.exists())
        self.assertNotIn("FAKE_SECRET", json.dumps(result))

    def test_twin_exact_review_only(self):
        result = self.result()
        self.assertEqual("READY_FOR_REVIEW", result["status"], result)
        self.assertEqual(lab.TWIN_SELECTOR, result["selector"])
        self.assertEqual(1248, result["rowCount"])
        self.assertTrue(result["launcherPreflightRequired"])
        self.assertEqual("SEPARATE_EXACT_MANIFEST_AND_EXE_PREFLIGHT_REQUIRED_BEFORE_ANY_ATTEMPT", result["launcherPreflightStatus"])
        self.assertEqual(["a-claimed", "b-claimed"], [r["claim"] for r in result["roles"]])
        self.assertEqual(["profile-a", "profile-b"], [r["profile"] for r in result["roles"]])
        self.assertFalse(result["accepted"])
        self.assertFalse(result["executionAllowed"])
        self.assertFalse(result["nativeFreshnessLiveVerified"])
        self.assertEqual(0, result["wpfProcessesStarted"])
        self.assertNotIn("FAKE_SECRET", json.dumps(result))
        self.assertFalse(self.run_dir.exists())

    def test_consumed_a_never_replay_even_if_native_j0_metadata(self):
        for key, old in (("database", lab.CONSUMED_TWIN_A_DATABASE),
                         ("databaseGuid", lab.CONSUMED_TWIN_A_GUID),
                         ("deploymentId", lab.CONSUMED_TWIN_A_DEPLOYMENT),
                         ("epoch", lab.CONSUMED_TWIN_A_EPOCH)):
            with self.subTest(key=key):
                original = self.data["identity"][key]
                self.data["identity"][key] = old
                self.blocked("CONSUMED_TWIN_A_FIXTURE")
                self.data["identity"][key] = original

    def test_consumed_f_any_identity_pin_never_replay_other_modes(self):
        for key, old in zip(("database", "databaseGuid", "deploymentId", "epoch"), lab.CONSUMED_F):
            with self.subTest(key=key):
                original = self.data["identity"][key]
                self.data["identity"][key] = old
                self.blocked("CONSUMED_NATURAL_F_FIXTURE")
                self.data["identity"][key] = original

    def test_consumed_g_any_identity_pin_never_replay_other_modes(self):
        for key, old in zip(("database", "databaseGuid", "deploymentId", "epoch"), lab.CONSUMED_G):
            with self.subTest(key=key):
                original = self.data["identity"][key]
                self.data["identity"][key] = old
                self.blocked("CONSUMED_NATURAL_G_FIXTURE")
                self.data["identity"][key] = original

    def test_consumed_e_any_identity_pin_never_replay_other_modes(self):
        for key, old in zip(("database", "databaseGuid", "deploymentId", "epoch"), lab.CONSUMED_E):
            with self.subTest(key=key):
                original = self.data["identity"][key]
                self.data["identity"][key] = old
                self.blocked("CONSUMED_NATURAL_E_FIXTURE")
                self.data["identity"][key] = original

    def test_consumed_d_any_identity_pin_never_replay_other_modes(self):
        for key, old in zip(("database", "databaseGuid", "deploymentId", "epoch"), lab.CONSUMED_D):
            with self.subTest(key=key):
                original = self.data["identity"][key]
                self.data["identity"][key] = old
                self.blocked("CONSUMED_NATURAL_D_FIXTURE")
                self.data["identity"][key] = original

    def test_consumed_bc_any_identity_pin_never_replay(self):
        for consumed in lab.CONSUMED_BC:
            for key, old in zip(("database", "databaseGuid", "deploymentId", "epoch"), consumed):
                with self.subTest(key=key):
                    original = self.data["identity"][key]
                    self.data["identity"][key] = old
                    self.blocked("CONSUMED_NATURAL_BC_FIXTURE")
                    self.data["identity"][key] = original

    def test_wrong_document(self):
        self.data["identity"]["documentId"] = 30072
        self.blocked("EXACT_SCENARIO_POSITIONS_REQUIRED")

    def test_wrong_mode(self):
        self.blocked("MANIFEST_CASE_MISMATCH", case=lab.CASE)

    def test_build_proof_absent(self):
        self.data["build"] = None
        self.blocked("BUILD_PROOF_REQUIRED")

    def test_build_log_failed_even_when_metadata_exit_zero(self):
        self.build_log.write_text("Build FAILED.\n    0 Warning(s)\n    1 Error(s)\n", encoding="utf-8")
        self.data["evidence"]["build"]["sha256"] = digest(self.build_log)
        self.blocked("BUILD_LOG_NOT_VERIFIED")

    def test_stale_claim_and_profile(self):
        barrier = self.home / "GMC_S01_Dot_20261225" / ("forgeNaturalTwinWpf-barriers-" + uuid.UUID(self.guid).hex)
        (barrier / "profile-a").mkdir(parents=True)
        (barrier / "a-claimed").write_text("synthetic consumed", encoding="utf-8")
        self.blocked("NATIVE_ROLE_BARRIER_EXISTS")

    def test_wrong_source_guid_even_after_clean_synthetic_commit(self):
        self.twin_runner.write_text(self.twin_runner.read_text(encoding="utf-8").replace(self.guid.upper(), str(uuid.uuid4())), encoding="utf-8")
        self.repin_build()
        self.blocked("FRESH_REVIEWED_TWIN_SOURCE_PIN_REQUIRED")

    def test_wrong_selector_even_after_clean_synthetic_commit(self):
        self.runner.write_text(self.runner.read_text(encoding="utf-8").replace(lab.TWIN_SELECTOR,"GMC_FINANCIAL_ROOT_CONCURRENT_WPF_TWIN"), encoding="utf-8")
        self.repin_build()
        self.blocked("FRESH_REVIEWED_TWIN_SOURCE_PIN_REQUIRED")

    def test_cross_fixture_path_even_with_exact_copied_evidence(self):
        self.manifest.write_text(json.dumps(self.data), encoding="utf-8")
        other = self.root / "other-fixture"
        shutil.copytree(self.fixture, other)
        result = lab.plan(self.repo, other/lab.MANIFEST, other/self.run_dir.name, self.exe, lab.TWIN_CASE)
        self.assertEqual("FRESH_REVIEWED_TWIN_SOURCE_PIN_REQUIRED", result["reason"], result)
        self.assertFalse(result["executionAllowed"])

    def test_wrong_retained_procurement_even_if_test_binding_hash_reapproved(self):
        self.binding_data["Positions"][0]["RetainedProcurementId"] = 9999
        self.binding_file.write_text(json.dumps(self.binding_data), encoding="utf-8")
        new_hash = digest(self.binding_file)
        self.fixed["naturalBinding"] = (self.binding_file.name, new_hash)
        self.data["evidence"]["naturalBinding"]["sha256"] = new_hash
        self.blocked("TWIN_EXACT_RETAINED_ROOTS_REQUIRED")

    def test_wrong_nested_evidence(self):
        self.data["evidence"]["officialStatus"]["file"] = "runtime-evidence/other.json"
        self.blocked("EVIDENCE_PATH_UNSAFE")

    def test_stale_native_j0(self):
        self.data["native"]["observedAtUtc"] = self.when(16)
        self.blocked("J0_PROOF_STALE")


class NaturalTriplePlanTests(unittest.TestCase):
    test_consumed_h_any_identity_pin_never_replay = LabPlanTests.test_consumed_h_any_identity_pin_never_replay
    git = LabPlanTests.git
    when = LabPlanTests.when
    repin_build = NaturalTwinPlanTests.repin_build
    blocked = NaturalTwinPlanTests.blocked
    test_consumed_bc_any_identity_pin_never_replay = NaturalTwinPlanTests.test_consumed_bc_any_identity_pin_never_replay

    def setUp(self):
        NaturalTwinPlanTests.setUp(self)
        self.data["case"] = lab.TRIPLE_CASE
        identity = self.data["identity"]
        # Use separate synthetic identities. Production B/C remain permanently
        # consumed even without marker files.
        for patch in (mock.patch.object(lab, "TRIPLE_DB", self.db), mock.patch.object(lab, "TRIPLE_GUID", self.guid)):
            patch.start()
            self.addCleanup(patch.stop)
        identity.update(database=self.db, databaseGuid=self.guid, deploymentId=self.deployment,
                        epoch=self.epoch, positions=[57957, 57973, 58123])
        evidence = self.data["evidence"]
        for kind, update in (("restore", {"Database": identity["database"], "DatabaseGuid": identity["databaseGuid"]}),
                             ("officialStatus", {"Database": identity["database"], "DatabaseGuid": identity["databaseGuid"],
                                                 "Deployment": identity["deploymentId"], "Epoch": identity["epoch"]})):
            path = self.fixture / evidence[kind]["file"]
            doc = json.loads(path.read_text(encoding="utf-8"))
            doc.update(update)
            path.write_text(json.dumps(doc), encoding="utf-8")
            evidence[kind]["sha256"] = digest(path)
        native_log = self.fixture / evidence["nativeJ0"]["file"]
        native_log.write_text(lab.TRIPLE_REVIEWED["nativeMarker"] + "\n", encoding="utf-8")
        evidence["nativeJ0"]["sha256"] = digest(native_log)
        self.data["native"]["observedAtUtc"] = datetime.fromtimestamp(native_log.stat().st_mtime, timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
        self.binding_data.update(Status=lab.TRIPLE_REVIEWED["bindingStatus"], Case=lab.TRIPLE_CASE,
                                 PreviousIndependentBConsumed=True, OfficialStatusSha256=evidence["officialStatus"]["sha256"],
                                 IndependentProofLogSha256=evidence["nativeJ0"]["sha256"])
        self.binding_data["Positions"].append(
            {"Id":58123,"SystemId":32559,"CatalogId":685,"Quantity":2,"SalePrice":6690,"PurchasePrice":3990,"WorkCost":1300,
             "QtySqlIeeeHex":"4000000000000000","SaleSqlIeeeHex":"40BA220000000000","PlanSqlIeeeHex":"40AF2C0000000000",
             "WorkCostSqlIeeeHex":"4094500000000000","WorkPrice":None,"WorkSell":None,"RetainedCostFact":None,
             "RetainedProcurementId":4231,"FormulaEmptyObject":True})
        self.binding_file.write_text(json.dumps(self.binding_data), encoding="utf-8")
        evidence["naturalBinding"]["sha256"] = digest(self.binding_file)
        self.c_pins = dict(lab.TRIPLE_REVIEWED, deployment=self.deployment, epoch=self.epoch, proof=(self.sql.name,digest(self.sql)),
                           evidence={k:(v["file"],v["sha256"]) for k,v in evidence.items() if k != "build"})
        patch = mock.patch.object(lab, "TRIPLE_REVIEWED", self.c_pins)
        patch.start()
        self.addCleanup(patch.stop)
        self.triple_runner = self.repo / lab.TRIPLE_RUNNER
        self.triple_runner.write_text(
            f'internal const string NaturalDb="{identity["database"]}";\n'
            f'internal static readonly Guid NaturalGuid=Guid.Parse("{identity["databaseGuid"].upper()}");\n'
            f'internal const string NaturalDeployment="{identity["deploymentId"]}";\n'
            f'internal static readonly Guid NaturalEpoch=Guid.Parse("{identity["epoch"]}");\n'
            f'internal const string NaturalManifest=@"{self.fixture / "approved-target.json"}";\n'
            f'internal const string NaturalManifestSha="{evidence["approvedTarget"]["sha256"].upper()}";\n'
            'internal const long C=58123;\ninternal const string Positions="57957,57973,58123";\n'
            'using var stream=File.OpenRead(NaturalManifest);\nif(Convert.ToHexString(SHA256.HashData(stream))!=NaturalManifestSha)\n',
            encoding="utf-8")
        body = self.runner.read_text(encoding="utf-8")
        body = body.replace('if(naturalTwin)RuntimeTwinTwoWpfClientsChecks.RequireNaturalManifest();',
                            'if(naturalTriple)RuntimeTwinThreeWpfClientsChecks.RequireNaturalManifest();\nelse if(naturalTwin)RuntimeTwinTwoWpfClientsChecks.RequireNaturalManifest();')
        body = body.replace('(naturalTwin?"forgeNaturalTwinWpf-barriers-":',
                            '(naturalTriple?"forgeNaturalTwinTripleWpf-barriers-":naturalTwin?"forgeNaturalTwinWpf-barriers-":')
        for field in ("Db","Guid","Deployment","Epoch"):
            body = body.replace(f'expected{field}=naturalTwin?',f'expected{field}=naturalTriple?RuntimeTwinThreeWpfClientsChecks.Natural{field}:naturalTwin?')
        body += (f'bool naturalTriple=Environment.GetEnvironmentVariable("{lab.TRIPLE_SELECTOR}")=="1";\n'
                 'bool three=oldThree||naturalTriple||fivePlan?.Twin==true;\n'
                 'Need(!naturalTriple||!naturalTwin&&!oldThree&&!twinPair&&!stale&&!company&&!grouped&&!sameRoot&&!linked,\n'
                 'if(naturalTwin||naturalTriple)\n'
                 'Console.WriteLine($"FORGE_NATURAL_TWIN_TRIPLE role={role} exact_native_roots=True original_owner=True own2_each=True J6=True independent_full_native_postflight_required=True");\n')
        self.runner.write_text(body, encoding="utf-8")
        self.repin_triple()

    def repin_triple(self):
        self.git("add", "--", lab.RUNNER.as_posix(), lab.TWIN_RUNNER.as_posix(), lab.TRIPLE_RUNNER.as_posix())
        self.git("-c", "user.name=Forge Synthetic", "-c", "user.email=synthetic@example.invalid", "commit", "-qm", "synthetic triple pin only")
        self.data["build"].update(repoSha=self.git("rev-parse","HEAD").strip(), runnerSha256=digest(self.runner),
                                  twinRunnerSha256=digest(self.twin_runner), tripleRunnerSha256=digest(self.triple_runner), exitCode=0)

    def result(self, *, case=lab.TRIPLE_CASE, run=None):
        self.manifest.write_text(json.dumps(self.data), encoding="utf-8")
        return lab.plan(self.repo, self.manifest, run or self.run_dir, self.exe, case)

    def test_exact_three_roles_review_only(self):
        result = self.result()
        self.assertEqual("READY_FOR_REVIEW", result["status"], result)
        self.assertEqual(lab.TRIPLE_SELECTOR, result["selector"])
        self.assertEqual("FORGE_NATURAL_TWIN_TRIPLE", result["nativeTerminalMarker"])
        self.assertEqual(["a","b","c"], [r["role"] for r in result["roles"]])
        self.assertEqual(["a-claimed","b-claimed","c-claimed"], [r["claim"] for r in result["roles"]])
        self.assertEqual(0, result["wpfProcessesStarted"])
        self.assertFalse(result["executionAllowed"])
        self.assertFalse(result["accepted"])

    def test_no_reviewed_triple_pin_or_wrong_case(self):
        with mock.patch.object(lab,"TRIPLE_REVIEWED",None):
            self.blocked("TWIN_THREE_REVIEWED_PIN_REQUIRED")
        self.data["case"] = lab.TWIN_CASE
        self.blocked("TWIN_THREE_FIXTURE_MODE_MISMATCH", case=lab.TWIN_CASE)

    def test_third_exact_root_witness_even_if_metadata_hash_reapproved(self):
        self.binding_data["Positions"][2]["RetainedProcurementId"] = 4232
        self.binding_file.write_text(json.dumps(self.binding_data), encoding="utf-8")
        self.c_pins["evidence"]["naturalBinding"] = (self.binding_file.name,digest(self.binding_file))
        self.data["evidence"]["naturalBinding"]["sha256"] = digest(self.binding_file)
        self.blocked("TWIN_EXACT_RETAINED_ROOTS_REQUIRED")

    def test_existing_third_role_barrier_consumes_fixture(self):
        barrier = self.home / "GMC_S01_Dot_20261225" / ("forgeNaturalTwinTripleWpf-barriers-" + uuid.UUID(lab.TRIPLE_GUID).hex)
        (barrier / "profile-c").mkdir(parents=True)
        self.blocked("NATIVE_ROLE_BARRIER_EXISTS")

    def test_stale_triple_expression_refuses_even_with_reapproved_hash(self):
        body = self.runner.read_text(encoding="utf-8")
        current = "bool three=oldThree||naturalTriple||fivePlan?.Twin==true;"
        self.assertEqual(1, body.count(current))
        self.runner.write_text(body.replace(current, "bool three=oldThree||naturalTriple;"), encoding="utf-8")
        self.repin_triple()
        self.blocked("FRESH_REVIEWED_TRIPLE_SOURCE_PIN_REQUIRED")

    def test_missing_triple_source_hash_refuses(self):
        del self.data["build"]["tripleRunnerSha256"]
        self.blocked("BUILD_PROOF_REQUIRED")


class NaturalFivePlanTests(unittest.TestCase):
    test_consumed_h_any_identity_pin_never_replay = LabPlanTests.test_consumed_h_any_identity_pin_never_replay
    git = LabPlanTests.git
    when = LabPlanTests.when
    repin_build = NaturalTwinPlanTests.repin_build
    repin_triple = NaturalTriplePlanTests.repin_triple
    blocked = NaturalTwinPlanTests.blocked

    def setUp(self):
        NaturalTriplePlanTests.setUp(self)
        self.data["case"] = lab.FIVE_CASE
        identity = self.data["identity"]
        five_db, five_guid = "GmcSmetaPilot_Test_Dot_SyntheticFive_" + uuid.uuid4().hex, str(uuid.uuid4())
        for patch in (mock.patch.object(lab, "FIVE_DB", five_db), mock.patch.object(lab, "FIVE_GUID", five_guid)):
            patch.start()
            self.addCleanup(patch.stop)
        identity.pop("documentId")
        identity.pop("positions")
        identity.update(database=five_db, databaseGuid=five_guid, deploymentId=uuid.uuid4().hex,
                        epoch=str(uuid.uuid4()), documents=[{"documentId":20066,"positions":[57957,57973,58123]},
                                                          {"documentId":37,"positions":[15866,15867]}])
        native = self.data["native"]
        native.pop("rowCount")
        native["rowCounts"] = {"20066":1248,"37":616}
        evidence = self.data["evidence"]
        for kind, update in (("restore", {"Database":five_db,"DatabaseGuid":five_guid}),
                             ("officialStatus", {"Database":five_db,"DatabaseGuid":five_guid,
                                                 "Deployment":identity["deploymentId"],"Epoch":identity["epoch"]})):
            path = self.fixture / evidence[kind]["file"]
            doc = json.loads(path.read_text(encoding="utf-8"))
            doc.update(update)
            path.write_text(json.dumps(doc), encoding="utf-8")
            evidence[kind]["sha256"] = digest(path)
        native_log = self.fixture / evidence["nativeJ0"]["file"]
        marker = "FORGE_NATURAL_FIVE_INSTALLED_J0_PASS|1248|616|5|39|0|1|1"
        native_log.write_text(marker + "\n", encoding="utf-8")
        evidence["nativeJ0"]["sha256"] = digest(native_log)
        native["observedAtUtc"] = datetime.fromtimestamp(native_log.stat().st_mtime, timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
        owner = self.binding_data.pop("Owner")
        status = "INSTALLED_FIVE_NATIVE_J0_REVIEWED_NOT_FUNCTIONALLY_ACCEPTED"
        self.binding_data.update(Status=status, Case=lab.FIVE_CASE, PreviousIndependentAConsumed=True,
                                 PreviousIndependentCConsumed=True, PreviousIndependentDConsumed=True,
                                 PreviousIndependentDTerminal=dict(lab.CONSUMED_D_TERMINAL), AuthoredCompanySourcePath=lab.RUNNER.as_posix(),
                                 AuthoredCompanyFreshSqlExactMatch=True,
                                 Owners={"20066":owner,"37":dict(owner,ObjectId=12,Status="kp",SmrAmount=0,Vat=22,Linked=0,Migration=0)},
                                 OfficialStatusSha256=evidence["officialStatus"]["sha256"],
                                 IndependentProofLogSha256=evidence["nativeJ0"]["sha256"])
        for position in self.binding_data["Positions"]:
            position["DocumentId"] = 20066
        for pid, cat, count, h in ((15866,3725,166,"f8802611ba806887a67e0c5ef109138afa17c315fd1e68026ddeeB5cdbb7d43f"),
                                    (15867,3726,182,"c255325cb901cf682071b7611073b7ee3a1720a9acD767559f19bfcd70a03271")):
            self.binding_data["Positions"].append({"Id":pid,"DocumentId":37,"SystemId":1640,"CatalogId":cat,"Quantity":1,
                "SalePrice":0,"PurchasePrice":None,"WorkCost":None,"WorkPrice":None,"WorkSell":None,
                "RetainedCostFact":None,"RetainedProcurementId":None,"PlanSqlIeeeHex":None,"WorkCostSqlIeeeHex":None,
                "QtySqlIeeeHex":"3FF0000000000000","SaleSqlIeeeHex":"0000000000000000","FormulaEmptyString":True,
                "FormulaBytes":0,"FormulaSha256":"e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
                "ExtraBytes":count,"ExtraSha256":h.lower()})
        self.binding_file.write_text(json.dumps(self.binding_data), encoding="utf-8")
        evidence["naturalBinding"]["sha256"] = digest(self.binding_file)
        self.five_pins = {"deployment":identity["deploymentId"],"epoch":identity["epoch"],"bindingStatus":status,"nativeMarker":marker,
                          "proof":(self.sql.name,digest(self.sql)),"evidence":{k:(v["file"],v["sha256"]) for k,v in evidence.items() if k != "build"}}
        patch = mock.patch.object(lab,"FIVE_REVIEWED",self.five_pins)
        patch.start()
        self.addCleanup(patch.stop)
        self.five_runner = self.repo / lab.FIVE_RUNNER
        self.five_runner.write_text(
            f'internal const string NaturalDb="{five_db}";\n'
            f'internal static readonly Guid NaturalGuid=Guid.Parse("{five_guid.upper()}");\n'
            f'internal const string NaturalDeployment="{identity["deploymentId"]}";\n'
            f'internal static readonly Guid NaturalEpoch=Guid.Parse("{identity["epoch"]}");\n'
            f'internal const string NaturalManifest=@"{self.fixture / "approved-target.json"}";\n'
            f'internal const string NaturalManifestSha="{evidence["approvedTarget"]["sha256"].upper()}";\n'
            'using var stream=File.OpenRead(NaturalManifest);\nif(Convert.ToHexString(SHA256.HashData(stream))!=NaturalManifestSha)\n'
            'internal const string Positions="57957,57973,58123,15866,15867";\n'
            'internal static readonly string[] Roles=["a","b","c","d","e"];\n'
            '"a"=>new("a","a",true,20066,10016,57957,"qty",2m,3m),\n'
            '"b"=>new("b","b",true,20066,10016,57973,"price",1716m,1720m),\n'
            '"c"=>new("c","c",true,20066,10016,58123,"purchase_price",3990m,4000m),\n'
            '"d"=>new("d","a",false,37,12,15866,"work_cost",null,7m),\n'
            '"e"=>new("e","b",false,37,12,15867,"work_sell",null,8m),\n'
            'internal string ProfileDirectory=>Path.Combine(root,"profile-"+Plan.GlobalRole);\n'
            '"GMC_S01_Dot_20261225","forgeNaturalFiveWpf-barriers-"+fixture.ToString("N"));\n'
            'using(var claim=new StreamWriter(new FileStream(Marker(Plan.GlobalRole,"claimed"),FileMode.CreateNew,FileAccess.Write,FileShare.None)))\n', encoding="utf-8")
        body = self.runner.read_text(encoding="utf-8")
        for field in ("Db","Guid","Deployment","Epoch"):
            body = body.replace(f'expected{field}=naturalTriple?',f'expected{field}=fiveNatural?RuntimeFiveWpfClientsChecks.Natural{field}:naturalTriple?')
        body += (f'bool fiveNatural=Environment.GetEnvironmentVariable("{lab.FIVE_SELECTOR}")=="1";\n'
                 'if(fiveNatural)RuntimeFiveWpfClientsChecks.RequireNaturalManifest();\n'
                 'var fivePlan=fiveNatural?RuntimeFiveWpfClientsChecks.ForRole(requestedRole??""):null;\n'
                 'Need(!fiveNatural||!naturalTwin&&!naturalTriple&&!oldThree&&!twinPair&&!stale&&!oldCompany&&!grouped&&!sameRoot&&!linked&&\n'
                 'document==(fiveNatural?fivePlan!.Document:Other) && Environment.GetEnvironmentVariable("GMC_FINANCIAL_ROOT_CONCURRENT_POSITIONS")== (fiveNatural?RuntimeFiveWpfClientsChecks.Positions:Other),\n'
                 'five?.ClaimBeforeLease();\n'
                 'if(five is not null)EstimateUiSettings.CheckProfileDirectory=five.ProfileDirectory;\n'
                 'Console.WriteLine($"FORGE_NATURAL_FIVE role={globalRole} session={session:N} exact_native_roots=True both_owners=True own2_each=True J10=True independent_full_native_postflight_required=True");\n')
        self.runner.write_text(body,encoding="utf-8")
        self.company_runner = self.repo / lab.COMPANY_RUNNER
        self.company_runner.write_text("// synthetic company oracle identity only\n", encoding="utf-8")
        self.git("add","--",lab.RUNNER.as_posix(),lab.TWIN_RUNNER.as_posix(),lab.TRIPLE_RUNNER.as_posix(),lab.FIVE_RUNNER.as_posix(),lab.COMPANY_RUNNER.as_posix())
        self.git("-c","user.name=Forge Synthetic","-c","user.email=synthetic@example.invalid","commit","-qm","synthetic five pin only")
        self.data["build"].update(repoSha=self.git("rev-parse","HEAD").strip(),runnerSha256=digest(self.runner),
                                  twinRunnerSha256=digest(self.twin_runner),tripleRunnerSha256=digest(self.triple_runner),
                                  fiveRunnerSha256=digest(self.five_runner),companyRunnerSha256=digest(self.company_runner),exitCode=0)

    def result(self, *, case=lab.FIVE_CASE, run=None):
        self.manifest.write_text(json.dumps(self.data),encoding="utf-8")
        return lab.plan(self.repo,self.manifest,run or self.run_dir,self.exe,case)

    def test_exact_five_roles_and_two_docs_review_only(self):
        result = self.result()
        self.assertEqual("READY_FOR_REVIEW",result["status"],result)
        self.assertEqual(lab.FIVE_SELECTOR,result["selector"])
        self.assertEqual({"20066":1248,"37":616},result["rowCounts"])
        self.assertNotIn("rowCount",result)
        self.assertEqual([("a",20066,10016,57957,"qty"),("b",20066,10016,57973,"price"),
                          ("c",20066,10016,58123,"purchase_price"),("d",37,12,15866,"work_cost"),
                          ("e",37,12,15867,"work_sell")],
                         [tuple(r[k] for k in ("role","documentId","ownerId","positionId","field")) for r in result["roles"]])
        self.assertFalse(result["executionAllowed"])
        self.assertEqual(0,result["wpfProcessesStarted"])

    def test_company_oracle_hash_required_and_matches(self):
        old = self.data["build"].pop("companyRunnerSha256")
        self.blocked("BUILD_PROOF_REQUIRED")
        self.data["build"]["companyRunnerSha256"] = "f"*64
        self.blocked("RUNNER_SOURCE_SHA_MISMATCH")
        self.data["build"]["companyRunnerSha256"] = old

    def test_d_terminal_cannot_be_accepted_even_with_reapproved_hash(self):
        self.binding_data["PreviousIndependentDTerminal"]["Accepted"] = True
        self.binding_file.write_text(json.dumps(self.binding_data),encoding="utf-8")
        self.five_pins["evidence"]["naturalBinding"]=(self.binding_file.name,digest(self.binding_file))
        self.data["evidence"]["naturalBinding"]["sha256"]=digest(self.binding_file)
        self.blocked("FIVE_PRIOR_D_FAILED_TERMINAL_REQUIRED")

    def test_consumed_e_any_identity_pin_never_replay_five_mode(self):
        for key, old in zip(("database", "databaseGuid", "deploymentId", "epoch"), lab.CONSUMED_E):
            with self.subTest(key=key):
                original = self.data["identity"][key]
                self.data["identity"][key] = old
                self.blocked("CONSUMED_NATURAL_E_FIXTURE")
                self.data["identity"][key] = original

    def test_consumed_d_any_identity_pin_never_replay_five_mode(self):
        for key, old in zip(("database", "databaseGuid", "deploymentId", "epoch"), lab.CONSUMED_D):
            with self.subTest(key=key):
                original = self.data["identity"][key]
                self.data["identity"][key] = old
                self.blocked("CONSUMED_NATURAL_D_FIXTURE")
                self.data["identity"][key] = original

    def test_unreviewed_pin_and_wrong_second_doc(self):
        with mock.patch.object(lab,"FIVE_REVIEWED",None):
            self.blocked("FIVE_REVIEWED_PIN_REQUIRED")
        self.data["identity"]["documents"][1]["documentId"] = 20066
        self.blocked("FIVE_EXACT_DOCUMENTS_REQUIRED")

    def test_never_flatten_native_row_counts(self):
        self.data["native"]["rowCounts"] = {"20066":1864,"37":0}
        self.blocked("FIVE_EXACT_ROW_COUNTS_REQUIRED")

    def test_existing_e_role_barrier_consumes_fixture(self):
        barrier=self.home/"GMC_S01_Dot_20261225"/("forgeNaturalFiveWpf-barriers-"+uuid.UUID(lab.FIVE_GUID).hex)
        (barrier/"profile-e").mkdir(parents=True)
        self.blocked("NATIVE_ROLE_BARRIER_EXISTS")

    def test_d_null_work_cost_cannot_be_zero_even_with_reapproved_hash(self):
        self.binding_data["Positions"][3]["WorkCost"]=0
        self.binding_file.write_text(json.dumps(self.binding_data),encoding="utf-8")
        self.five_pins["evidence"]["naturalBinding"]=(self.binding_file.name,digest(self.binding_file))
        self.data["evidence"]["naturalBinding"]["sha256"]=digest(self.binding_file)
        self.blocked("FIVE_EXACT_NULL_ROOT_REQUIRED")


class NaturalDoc27DiagnosticPlanTests(unittest.TestCase):
    test_consumed_h_any_identity_pin_never_replay = LabPlanTests.test_consumed_h_any_identity_pin_never_replay
    git = LabPlanTests.git
    when = LabPlanTests.when
    blocked = LabPlanTests.blocked

    def setUp(self):
        LabPlanTests.setUp(self)
        self.data["case"] = lab.DIAGNOSTIC_CASE
        identity = self.data["identity"]
        identity.pop("positions")
        identity.update(documentId=27,ownerId=2,companyId=2)
        for patch in (mock.patch.object(lab,"DIAGNOSTIC_DB",self.db), mock.patch.object(lab,"DIAGNOSTIC_GUID",self.guid)):
            patch.start()
            self.addCleanup(patch.stop)
        self.data["restore"]["sourceBackupSha256"] = lab.TWIN_BACKUP_SHA
        native = self.data["native"]
        native.update(rowCount=2323,systemCount=154)
        evidence = self.data["evidence"]
        restore = self.fixture / evidence["restore"]["file"]
        restore.write_text(json.dumps({"Database":self.db,"DatabaseGuid":self.guid,"BackupSha256":lab.TWIN_BACKUP_SHA,
                                       "RestoreExit":0,"UseReplace":False}),encoding="utf-8")
        evidence["restore"]["sha256"] = digest(restore)
        official = self.fixture / evidence["officialStatus"]["file"]
        official.write_text(json.dumps({"Status":"INSTALLED_NOT_FUNCTIONALLY_ACCEPTED","Server":identity["machine"],
            "Database":self.db,"DatabaseGuid":self.guid,"Deployment":self.deployment,"Epoch":self.epoch,
            "OriginalValuesVerifiedBeforeCommit":True,"ContractVersion":1}),encoding="utf-8")
        evidence["officialStatus"]["sha256"] = digest(official)
        native_log = self.fixture / evidence["nativeJ0"]["file"]
        marker = "FORGE_NATURAL_DOC27_DIAGNOSTIC_INSTALLED_J0_PASS|2323|154|39|0|1|1"
        native_log.write_text(marker+"\n",encoding="utf-8")
        evidence["nativeJ0"]["sha256"] = digest(native_log)
        native["observedAtUtc"] = datetime.fromtimestamp(native_log.stat().st_mtime, timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
        proof = self.fixture / "native-perf-doc27-installed-j0-proof.sql"
        proof.write_text("synthetic proof, never execute",encoding="utf-8")
        base_sql = self.fixture / lab.DIAGNOSTIC_BASELINE_SQL[0]
        base_log = self.fixture / lab.DIAGNOSTIC_BASELINE_LOG[0]
        base_sql.write_text("synthetic baseline, never execute",encoding="utf-8")
        with base_log.open("wb") as stream:
            stream.truncate(8116856)
        for patch in (mock.patch.object(lab,"DIAGNOSTIC_BASELINE_SQL",(base_sql.name,digest(base_sql))),
                      mock.patch.object(lab,"DIAGNOSTIC_BASELINE_LOG",(base_log.name,digest(base_log)))):
            patch.start()
            self.addCleanup(patch.stop)
        self.baseline = self.fixture / "native-perf-doc27-hash-baseline.json"
        self.baseline.write_text(json.dumps({"Status":"HASH_ONLY_BASELINE_COMPLETE_NOT_ACCEPTED","AcceptanceEstablished":False,
            "Database":self.db,"DatabaseGuid":self.guid,"DeploymentId":self.deployment,"Epoch":self.epoch,
            "DocumentId":27,"OwnerId":2,"CompanyId":2,"Counts":lab.DIAGNOSTIC_BASELINE_COUNTS,
            "ForeignPositionCount":18660,"ForeignProcurementCount":2818,"OriginalAuditCount":27657,"OriginalAuditMax":117193,
            "LogBytes":8116856,"SqlFile":base_sql.name,"SqlSha256":digest(base_sql),"LogFile":base_log.name,"LogSha256":digest(base_log)}),encoding="utf-8")
        evidence["baseline"] = {"file":self.baseline.name,"sha256":digest(self.baseline)}
        status = "INSTALLED_NATURAL_DOC27_DIAGNOSTIC_J0_REVIEWED_NOT_FUNCTIONALLY_ACCEPTED"
        self.bound = {"Status":status,"Case":lab.DIAGNOSTIC_CASE,"Identity":identity,"Native":native,
            "RuntimeStartupVerified":False,"WpfAttempt":False,"Accepted":False,"ExecutionAllowed":False,
            "NativeStructuralAbsenceGuardsPassed":True,"CanonicalOriginalTables":39,"RawMetaRevUnchanged":True,
            "OriginalAuditCount":27657,"OriginalAuditMax":117193,"SourceBackupSha256":lab.TWIN_BACKUP_SHA,
            "ApprovedTargetSha256":evidence["approvedTarget"]["sha256"],"OfficialStatusSha256":digest(official),
            "IndependentProofLog":native_log.name,"IndependentProofLogSha256":digest(native_log),
            "IndependentProofFile":proof.name,"IndependentProofSha256":digest(proof),
            "Scope":dict(lab.DIAGNOSTIC_SCOPE),"Owner":dict(lab.DIAGNOSTIC_OWNER),
            "NativeEligibility":dict(lab.DIAGNOSTIC_ELIGIBILITY),"Natural2500Feasibility":dict(lab.DIAGNOSTIC_FEASIBILITY),
            **{f"PreviousIndependent{x}Consumed":True for x in "ABCDEF"},
            "PriorDoc27Failure":dict(lab.DIAGNOSTIC_PRIOR_F),
            "PriorFiveFailures":[{"DatabaseGuid":old[1],"Status":"CONSUMED_FAILED_J1_NOT_ACCEPTED","JournalRows":1,
                                  "Accepted":False,"ReplayAllowed":False} for old in (lab.CONSUMED_D,lab.CONSUMED_E)],
            "BaselineFile":self.baseline.name,"BaselineSha256":digest(self.baseline),"BaselineLogSha256":digest(base_log)}
        self.binding = self.fixture / "natural-doc27-j0-binding.json"
        self.binding.write_text(json.dumps(self.bound),encoding="utf-8")
        evidence["naturalBinding"] = {"file":self.binding.name,"sha256":digest(self.binding)}
        self.pins = {"deployment":self.deployment,"epoch":self.epoch,"bindingStatus":status,"nativeMarker":marker,
                     "proof":(proof.name,digest(proof)),"evidence":{k:(v["file"],v["sha256"]) for k,v in evidence.items() if k != "build"}}
        patch = mock.patch.object(lab,"DIAGNOSTIC_REVIEWED",self.pins)
        patch.start()
        self.addCleanup(patch.stop)
        build = self.fixture / evidence["build"]["file"]
        build.write_text("Build succeeded.\n    0 Warning(s)\n    0 Error(s)\n",encoding="utf-8")
        evidence["build"]["sha256"] = digest(build)
        runner = self.repo / lab.DIAGNOSTIC_RUNNER
        physical = self.repo / lab.PHYSICAL_RUNNER
        chaos = self.repo / lab.CHAOS_RUNNER
        runner.write_text('_=RuntimePhysicalInputChecks.ReadChaosSeed(); // refuse conflicting selectors before SQL\n'
            'var deployment=Env("GMC_COST_DEPLOYMENT"); var epoch=Guid.Parse(Env("GMC_COST_EPOCH")); var document=int.Parse(Env("GMC_COST_DOCUMENT"));\n'
            'if(physicalMixed)\n{\n'
            'if(Environment.GetEnvironmentVariable(RuntimePhysicalInputChecks.ChaosSeedFlag) is not null)chaosShutdownPage=page;\n'
            'return RuntimePhysicalInputChecks.Run(page,cs,lease.Nonce,document);\n}\n',encoding="utf-8")
        physical.write_text('var chaos=ReadChaosSeed();\nbool strict=StrictBurst;\n'
            'bool mixed=strict||Environment.GetEnvironmentVariable("GMC_INPUT_PHYSICAL_MIXED")=="1";\n'
            'ClaimChaos(document,runSeed);\n'
            'FORGE_PHYSICAL_CAMPAIGN_IDENTITY database_guid={fixtureId} document={document} pid={Environment.ProcessId}\n'
            'CHAOS_CAMPAIGN seed={runSeed} document={document} no_retry=True routed=True visible_only={visibleOnly}\n',encoding="utf-8")
        chaos.write_text('internal const string ChaosSeedFlag="GMC_INPUT_PHYSICAL_CHAOS_SEED";\n'
            'private static void ClaimChaos(int document,int seed)\n'
            'var dir=Path.Combine(Path.GetTempPath(),"GmcSmeta-physical-chaos-consumed");\n'
            'using var stream=new FileStream(Path.Combine(dir,$"{db:N}-{epoch:N}-{document}.consumed"),FileMode.CreateNew,FileAccess.Write,FileShare.None);\n',encoding="utf-8")
        self.git("add","--",lab.DIAGNOSTIC_RUNNER.as_posix(),lab.PHYSICAL_RUNNER.as_posix(),lab.CHAOS_RUNNER.as_posix())
        self.git("-c","user.name=Forge Synthetic","-c","user.email=synthetic@example.invalid","commit","-qm","synthetic diagnostic pins only")
        self.data["build"].update(repoSha=self.git("rev-parse","HEAD").strip(),runnerSha256=digest(runner),
                                  physicalRunnerSha256=digest(physical),chaosRunnerSha256=digest(chaos),exitCode=0)
        self.marker_root = self.root / "temp"
        self.marker_root.mkdir()
        patch = mock.patch.object(lab.tempfile,"gettempdir",return_value=str(self.marker_root))
        patch.start()
        self.addCleanup(patch.stop)

    def result(self, *, case=lab.DIAGNOSTIC_CASE, run=None, exe=None):
        self.manifest.write_text(json.dumps(self.data),encoding="utf-8")
        return lab.plan(self.repo,self.manifest,run or self.run_dir,exe or self.exe,case)

    def draft_review(self):
        path = self.fixture / lab.BUILD_REVIEW
        observed = {k:self.data["build"][k] for k in ("repoSha","apphostSha256","managedSha256","exitCode")}
        observed["buildLog"] = dict(self.data["evidence"]["build"])
        observed["restoreReview"] = {"newDatabase":True,"withReplace":False,"headerOnly":True,"verifyOnlyWithChecksum":True}
        path.write_text(json.dumps(observed),encoding="utf-8")
        return path, observed

    def draft(self, review, review_sha=None, case=lab.DIAGNOSTIC_CASE):
        return lab.prepare_draft(self.repo,self.manifest,self.run_dir,self.exe,case,
                                 review,review_sha or digest(review))

    def test_draft_reuses_exact_binding_and_source_hashes_without_review_or_write(self):
        review, observed = self.draft_review()
        files_before = sorted(p.name for p in self.fixture.iterdir())
        result = self.draft(review)
        self.assertEqual("DRAFT_REVIEW_REQUIRED",result["status"],result)
        self.assertFalse(result["executionAllowed"])
        self.assertFalse(result["accepted"])
        self.assertFalse(result["nativeFreshnessLiveVerified"])
        self.assertFalse(result["sqlAccessed"])
        self.assertEqual(0,result["wpfProcessesStarted"])
        self.assertEqual(0,result["filesCreated"])
        self.assertEqual(files_before,sorted(p.name for p in self.fixture.iterdir()))
        self.assertFalse(self.manifest.exists())
        self.assertFalse(self.run_dir.exists())
        raw = result["manifest"]
        self.assertFalse(raw["approval"]["reviewed"])
        self.assertEqual(self.data["identity"],raw["identity"])
        self.assertEqual(self.data["native"],raw["native"])
        self.assertEqual(self.data["build"],raw["build"])
        self.assertEqual(self.data["evidence"],raw["evidence"])
        self.assertNotIn("FAKE_SECRET",json.dumps(result))
        # Writing this synthetic draft without explicit review still cannot
        # produce an ordinary READY_FOR_REVIEW plan.
        self.manifest.write_text(json.dumps(raw),encoding="utf-8")
        refused = lab.plan(self.repo,self.manifest,self.run_dir,self.exe,lab.DIAGNOSTIC_CASE)
        self.assertEqual("APPROVED_FRESH_COPY_REQUIRED",refused["reason"],refused)
        raw["approval"]["reviewed"] = True
        self.manifest.write_text(json.dumps(raw),encoding="utf-8")
        self.assertEqual("READY_FOR_REVIEW",lab.plan(self.repo,self.manifest,self.run_dir,self.exe,lab.DIAGNOSTIC_CASE)["status"])

    def test_draft_does_not_infer_review_or_accept_untrusted_path_or_binary(self):
        review, observed = self.draft_review()
        self.assertEqual("DRAFT_BUILD_REVIEW_HASH_MISMATCH",self.draft(review,"f"*64)["reason"])
        self.assertEqual("DRAFT_EXACT_BUILD_REVIEW_PATH_REQUIRED",self.draft(self.fixture/"other.json","a"*64)["reason"])
        observed["restoreReview"]["verifyOnlyWithChecksum"] = False
        review.write_text(json.dumps(observed),encoding="utf-8")
        self.assertEqual("DRAFT_EXPLICIT_RESTORE_REVIEW_REQUIRED",self.draft(review)["reason"])
        observed["restoreReview"]["verifyOnlyWithChecksum"] = True
        observed["apphostSha256"] = "f"*64
        review.write_text(json.dumps(observed),encoding="utf-8")
        self.assertEqual("APPHOST_SHA_MISMATCH",self.draft(review)["reason"])

    def test_draft_refuses_consumed_fixture_without_marker(self):
        review, _ = self.draft_review()
        for key, old in zip(("database","databaseGuid","deploymentId","epoch"),lab.CONSUMED_F):
            with self.subTest(key=key):
                original = self.bound["Identity"][key]
                self.bound["Identity"][key] = old
                self.binding.write_text(json.dumps(self.bound),encoding="utf-8")
                self.pins["evidence"]["naturalBinding"]=(self.binding.name,digest(self.binding))
                blocked = self.draft(review)
                self.assertEqual("CONSUMED_NATURAL_F_FIXTURE",blocked["reason"],blocked)
                self.bound["Identity"][key] = original

    def test_draft_refuses_stale_j0_and_existing_manifest(self):
        review, _ = self.draft_review()
        self.bound["Native"]["observedAtUtc"] = self.when(16)
        self.binding.write_text(json.dumps(self.bound),encoding="utf-8")
        self.pins["evidence"]["naturalBinding"]=(self.binding.name,digest(self.binding))
        self.assertEqual("J0_PROOF_STALE",self.draft(review)["reason"])
        self.manifest.write_text("unchanged",encoding="utf-8")
        self.assertEqual("DRAFT_REQUIRES_NEW_MANIFEST_PATH",self.draft(review)["reason"])
        self.assertEqual("unchanged",self.manifest.read_text(encoding="utf-8"))

    def test_draft_ordinary_has_no_reviewed_binding(self):
        review, _ = self.draft_review()
        self.assertEqual("DRAFT_REQUIRES_FIXED_REVIEWED_BINDING",self.draft(review,case=lab.CASE)["reason"])

    def test_exact_doc27_review_plan_no_strict_claim(self):
        result = self.result()
        self.assertEqual("READY_FOR_REVIEW",result["status"],result)
        self.assertEqual("--runtime-input-burst-check",result["mode"])
        self.assertEqual("GMC_INPUT_PHYSICAL_MIXED",result["selector"])
        self.assertEqual(27001,result["chaosSeed"])
        self.assertEqual(2323,result["rowCount"])
        self.assertEqual(154,result["systemCount"])
        self.assertEqual([("diagnostic",27,2,2)], [tuple(r[k] for k in ("role","documentId","ownerId","companyId")) for r in result["roles"]])
        self.assertTrue(result["diagnosticOnly"])
        self.assertFalse(result["strict2500"])
        self.assertFalse(result["executionAllowed"])
        self.assertFalse(result["perfAcceptance"])
        self.assertEqual(0,result["wpfProcessesStarted"])

    def test_consumed_f_any_identity_pin_never_replay_diagnostic_mode(self):
        for key, old in zip(("database", "databaseGuid", "deploymentId", "epoch"), lab.CONSUMED_F):
            with self.subTest(key=key):
                original = self.data["identity"][key]
                self.data["identity"][key] = old
                self.blocked("CONSUMED_NATURAL_F_FIXTURE")
                self.data["identity"][key] = original

    def test_consumed_g_any_identity_pin_never_replay_diagnostic_mode(self):
        for key, old in zip(("database", "databaseGuid", "deploymentId", "epoch"), lab.CONSUMED_G):
            with self.subTest(key=key):
                original = self.data["identity"][key]
                self.data["identity"][key] = old
                self.blocked("CONSUMED_NATURAL_G_FIXTURE")
                self.data["identity"][key] = original

    def test_unreviewed_fixture_and_fake_2500_refuse(self):
        with mock.patch.object(lab,"DIAGNOSTIC_REVIEWED",None):
            self.blocked("DOC27_REVIEWED_PIN_REQUIRED")
        self.data["native"]["rowCount"] = 2500
        self.blocked("DOC27_EXACT_NATIVE_SHAPE_REQUIRED")

    def test_no_fixed_positions_or_arbitrary_owner(self):
        self.data["identity"]["positions"] = [1,2]
        self.blocked("IDENTITY_REQUIRED")
        del self.data["identity"]["positions"]
        self.data["identity"]["ownerId"] = 3
        self.blocked("DOC27_EXACT_OWNER_REQUIRED")

    def test_strict_scope_tampering_refused_even_beyond_binding_hash(self):
        self.bound["Scope"]["strict2500"] = True
        self.binding.write_text(json.dumps(self.bound),encoding="utf-8")
        self.pins["evidence"]["naturalBinding"] = (self.binding.name,digest(self.binding))
        self.data["evidence"]["naturalBinding"]["sha256"] = digest(self.binding)
        self.blocked("DOC27_EXACT_DIAGNOSTIC_SCOPE_REQUIRED")

    def test_prior_f_consumption_and_failure_refused_even_beyond_binding_hash(self):
        for key, changed in (("PreviousIndependentFConsumed", False),
                             ("PriorDoc27Failure", {**lab.DIAGNOSTIC_PRIOR_F, "Accepted": True}),
                             ("PriorDoc27Failure", {**lab.DIAGNOSTIC_PRIOR_F, "ReplayAllowed": True}),
                             ("PriorDoc27Failure", {**lab.DIAGNOSTIC_PRIOR_F, "JournalRows": 0})):
            with self.subTest(key=key, changed=changed):
                original = self.bound[key]
                self.bound[key] = changed
                self.binding.write_text(json.dumps(self.bound),encoding="utf-8")
                self.pins["evidence"]["naturalBinding"] = (self.binding.name,digest(self.binding))
                self.data["evidence"]["naturalBinding"]["sha256"] = digest(self.binding)
                self.blocked("DOC27_PRIOR_F_FAILURE_REQUIRED")
                self.bound[key] = original

    def test_original_chaos_marker_already_consumed(self):
        d = self.marker_root / "GmcSmeta-physical-chaos-consumed"
        d.mkdir()
        marker = d / f"{uuid.UUID(self.guid).hex}-{uuid.UUID(self.epoch).hex}-27.consumed"
        marker.write_text("27001",encoding="utf-8")
        self.blocked("DOC27_NATIVE_CHAOS_CLAIM_EXISTS")

    def test_obsolete_or_changed_physical_mixed_route_and_claim_are_refused(self):
        runner = self.repo / lab.DIAGNOSTIC_RUNNER
        physical = self.repo / lab.PHYSICAL_RUNNER
        chaos = self.repo / lab.CHAOS_RUNNER
        for path, before, after in (
                (runner, "if(Environment.GetEnvironmentVariable(RuntimePhysicalInputChecks.ChaosSeedFlag) is not null)chaosShutdownPage=page;", ""),
                (runner, "return RuntimePhysicalInputChecks.Run(page,cs,lease.Nonce,document);", "return RuntimeOtherChecks.Run(page,cs,lease.Nonce,document);"),
                (chaos, "FileMode.CreateNew", "FileMode.Create")):
            with self.subTest(path=path.name, replacement=after):
                source = path.read_bytes()
                self.assertIn(before.encode(),source)
                path.write_bytes(source.replace(before.encode(),after.encode(),1))
                try:
                    with self.assertRaisesRegex(lab.Blocked,"FRESH_REVIEWED_DOC27_SOURCE_PIN_REQUIRED"):
                        lab._diagnostic_source_pin(self.repo,digest(runner),digest(physical),digest(chaos))
                finally:
                    path.write_bytes(source)

    def test_missing_chaos_source_hash_refused(self):
        del self.data["build"]["chaosRunnerSha256"]
        self.blocked("BUILD_PROOF_REQUIRED")


if __name__ == "__main__":
    unittest.main()
