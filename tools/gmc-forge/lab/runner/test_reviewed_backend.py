"""Synthetic gate-aware fixed backend, no real Popen, WPF, SQL or deployment."""
from dataclasses import replace
from datetime import datetime, timezone
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import reviewed_backend as b
import run_reviewed as m
import role_recipe as rr


H=lambda c:c*64
IDENTITY=("11111111-1111-4111-8111-111111111111","2"*32,"33333333-3333-4333-8333-333333333333")


class BackendTest(unittest.TestCase):
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory()
        self.root=Path(self.temp.name).resolve()
        repo=self.root/"repo"
        repo.mkdir()
        fixture=self.root/"fixture"
        fixture.mkdir()
        manifest=fixture/rr.lab.MANIFEST
        preflight=fixture/"forge-launcher-preflight-test"
        preflight.mkdir()
        run=fixture/("forge-run-"+"a"*32)
        self.shell=self.root/"powershell.exe"
        self.cmd=self.root/"cmd.exe"
        self.shell.write_bytes(b"synthetic WinPS NEVER EXECUTED")
        self.cmd.write_bytes(b"synthetic cmd NEVER EXECUTED")
        files=["role-wrapper.ps1","j0-driver.ps1","terminal-driver.ps1","j0-oracle.sql","terminal-oracle.sql"]
        for name in files:
            (fixture/name).write_text("synthetic "+name,encoding="utf-8")
        j0=b.NativeDriverPin("j0-driver.ps1",rr.digest(fixture/"j0-driver.ps1"),
                             "j0-oracle.sql",rr.digest(fixture/"j0-oracle.sql"),"native-j0-proof.log")
        terminal=b.NativeDriverPin("terminal-driver.ps1",rr.digest(fixture/"terminal-driver.ps1"),
                                   "terminal-oracle.sql",rr.digest(fixture/"terminal-oracle.sql"),"native-terminal-proof.log")
        meta={"evidence":{"nativeJ0":{"sha256":H("e")},"approvedTarget":{"sha256":H("f")}}}
        manifest.write_text(json.dumps(meta),encoding="utf-8")
        self.pin={"status":"RECIPE_FOR_REVIEW_ONLY","case":m.FIVE.case,"repoSha":"1"*40,
                  "manifestSha256":rr.digest(manifest),"preflightResultSha256":H("b"),
                  "preflightBoundHashes":{"manifestSha256":rr.digest(manifest)},"additionalObservedHashes":{"winps":H("d")},
                  "reviewedEvidenceSha256":{"nativeJ0":H("e"),"approvedTarget":H("f")},
                  "fixedMode":rr.lab.MODE,"variantSelector":m.FIVE.selector,"executionAllowed":False,
                  "requiredRoles":list(m.FIVE.roles),"expectedJournal":10,"expectedPositionAudit":10,"roleTargets":m.FIVE.targets()}
        a=m.Admission(repo,manifest,run,preflight,"1"*40,IDENTITY,m.recipe_pin(self.pin),
                      self.pin["manifestSha256"],H("b"),H("e"),H("f"),rr.digest(fixture/"role-wrapper.ps1"),
                      j0.oracle_sha,terminal.oracle_sha,H("a"),H("1"),True,m.FIVE.case)
        pins=b.BackendPins(a,"role-wrapper.ps1",rr.digest(self.shell),rr.digest(self.cmd),j0,terminal)
        self.a=replace(a,backend_pin_sha=pins.digest())
        self.pins=replace(pins,admission=self.a)
        self.calls=[]
        self.bad_gate=False
        self.bad_artifact=False

    def tearDown(self):
        self.temp.cleanup()

    def recipes(self,repo,manifest,run,preflight,role,*,case):
        self.assertEqual(case,m.FIVE.case)
        self.assertFalse((self.a.manifest.parent/rr.ATTEMPT_NAME).exists())
        return dict(self.pin,role=role,roleLog=f"role-{role}.log",roleTrace=f"trace-{role}",
                    nativeRoleClaim=f"{role}-claimed",nativeProfile=f"profile-{role}")

    def factory(self,argv):
        self.calls.append(argv)
        gate=Path(argv[argv.index("-ForgeGate")+1])
        token=argv[argv.index("-GateToken")+1]
        script=Path(argv[argv.index("-File")+1]).name
        self.assertFalse(gate.exists())  # would be assigned to own job before gate publish
        self.assertEqual(Path(argv[0]),self.shell)
        self.assertIn("-NoProfile",argv)
        outer=self
        class Child:
            def stop(self):
                pass
            def wait(self,seconds):
                claim=json.loads(gate.read_text())
                outer.assertEqual(claim["gateToken"],token)
                if script==outer.pins.wrapper:
                    role=argv[argv.index("-Role")+1]
                    if "-Preflight" in argv:
                        outer.assertFalse((outer.a.manifest.parent/rr.ATTEMPT_NAME).exists())
                        return 0,b.HARMLESS_MARKER.format(role=role)+"\n"
                    outer.assertIn("-AttemptSha",argv)
                    outer.assertTrue((outer.a.run_dir/"run-attempt.json").is_file())
                    # Local diagnostic PASS must not count as D global proof.
                    line=m.FIVE.terminal_marker.format(role=role,session=role*32)
                    (outer.a.run_dir/f"role-{role}.log").write_text("PASS LOCAL NOT GLOBAL\n"+line+"\n",encoding="utf-8")
                    return 0,"not used as terminal proof"
                is_terminal=script==outer.pins.native_terminal.driver
                driver=outer.pins.native_terminal if is_terminal else outer.pins.native_j0
                artifact=(outer.a.run_dir if is_terminal else outer.a.manifest.parent)/driver.artifact
                artifact.write_text("synthetic native proof, NEVER SQL",encoding="utf-8")
                proof=dict(oracleSha256=driver.oracle_sha,identity=list(IDENTITY),verifiedIdentity=True,
                           readOnly=True,gateVerified=not outer.bad_gate,journalCount=10 if is_terminal else 0,
                           proofSha256=H("0") if outer.bad_artifact else rr.digest(artifact))
                if is_terminal:
                    outer.assertFalse(any(arg.startswith("-Session") for arg in argv))
                    process=json.loads((outer.a.run_dir/"process-results.json").read_text())
                    outer.assertEqual(process["status"],"PROCESS_EXITS_AND_MARKERS_MATCHED_NOT_ACCEPTED")
                    outer.assertEqual([row["role"] for row in process["roles"]],list(m.FIVE.roles))
                    outer.assertTrue(all(row["exitCode"]==0 and row["logSha256"]==rr.digest(outer.a.run_dir/row["log"]) for row in process["roles"]))
                    sessions=[row["session"] for row in process["roles"]]
                    proof.update(receiptsBySession={s:2 for s in sessions},positionAuditRows=10,originalNativeRestored=True,
                                 foreignOriginalEqual=True,metaUnchanged=True,retainedProcurementExact=True,unknownCommit=False,
                                 bothOwnersExact=True,receiptBindings=[dict(m.FIVE.target(role),session=session,ownReceipts=2)
                                     for role,session in zip(m.FIVE.roles,sessions)])
                else:
                    proof.update(runtimeReady=True,originalNativeSha256=outer.a.original_native_sha,
                                 observedAtUtc=datetime.now(timezone.utc).isoformat(),
                                 bothOwnersExact=True,roleTargets=m.FIVE.targets())
                return 0,json.dumps(proof)
        return Child()

    def backend(self):
        with patch.object(rr,"system_binaries",return_value=(self.shell,self.cmd)):
            return b.ReviewedBackend(self.pins,child_factory=self.factory)

    def test_synthetic_fixed_backend_one_shot_five(self):
        adapter=self.backend()
        bound=self.pin["preflightBoundHashes"]
        extra=self.pin["additionalObservedHashes"]
        refs={k:{"sha256":v} for k,v in self.pin["reviewedEvidenceSha256"].items()}
        with patch.object(rr.lab,"_repo_pin"),patch.object(rr.lab,"_artifacts",return_value=refs), \
             patch.object(rr,"preflight_proof",return_value=(bound,extra,self.a.preflight_sha)):
            out=m.execute_reviewed(self.a,adapter,recipe_provider=self.recipes)
        self.assertEqual(out["status"],"SYNTHETIC_TERMINAL_MATCH")
        self.assertEqual(out["wpfProcessesStarted"],0)
        self.assertEqual(out["simulatedRoleStarts"],5)
        self.assertFalse(out["accepted"])
        self.assertEqual(len(self.calls),12)  # five harmless, J0, five role starts, terminal.
        self.assertTrue(all("GMC_SMETA_SQL_CONNECTION" not in argv for argv in self.calls))
        self.assertTrue((self.a.run_dir/"run-attempt.json").exists())
        self.assertTrue((self.a.run_dir/"terminal-evidence-summary.json").exists())

    def test_changed_reviewed_wrapper_stops_before_child(self):
        adapter=self.backend()
        (self.a.manifest.parent/self.pins.wrapper).write_text("changed source",encoding="utf-8")
        with self.assertRaises(m.Refused):
            adapter.harmless_role_preflight(self.a,m.role_specs(self.a)[0])
        self.assertFalse(self.calls)

    def test_native_proof_missing_gate_and_artifact_block(self):
        self.bad_gate=True
        adapter=self.backend()
        with self.assertRaises(m.Refused):
            adapter.native_preflight(self.a)
        self.assertFalse((self.a.manifest.parent/rr.ATTEMPT_NAME).exists())

    def test_backend_digest_mismatch_and_no_live_admission(self):
        altered=replace(self.pins,cmd_sha=H("0"))
        with patch.object(rr,"system_binaries",return_value=(self.shell,self.cmd)):
            with self.assertRaises(m.Refused):
                b.ReviewedBackend(altered,child_factory=self.factory)
            live=replace(self.a,simulated=False)
            with self.assertRaises(m.Refused):
                b.ReviewedBackend(replace(self.pins,admission=live))
        self.assertFalse(self.calls)

    def test_stop_refuses_unowned_handle(self):
        with self.assertRaises(m.Refused):
            self.backend().stop_own(m.OwnHandle("a","not-owned"))


class FixedHReasonTest(unittest.TestCase):
    def test_only_exact_nonzero_h_driver_reason_propagates(self):
        from types import SimpleNamespace
        backend=object.__new__(b.ReviewedBackend)
        backend.a=SimpleNamespace(case="natural-twin-three")
        with self.assertRaisesRegex(b.machine.Refused,"^H_GATE_CONTENT_MISMATCH$"):
            backend._refuse_fixed_h_child_reason(Path("h-role.ps1"),1,"H_GATE_CONTENT_MISMATCH\n")
        for file,rc,output in (("h-role.ps1",0,"H_GATE_CONTENT_MISMATCH"),
                               ("h-role.ps1",1,"H_GATE_CONTENT_MISMATCH\nsecret"),
                               ("h-role.ps1",1,"H_GATE secret"),
                               ("other-role.ps1",1,"H_GATE_CONTENT_MISMATCH"),
                               ("h-role.ps1",1,"H_"+"A"*81)):
            self.assertIsNone(backend._refuse_fixed_h_child_reason(Path(file),rc,output))
        backend.a=SimpleNamespace(case="natural-twin-two")
        self.assertIsNone(backend._refuse_fixed_h_child_reason(Path("h-role.ps1"),1,"H_GATE_CONTENT_MISMATCH"))


if __name__=="__main__":
    unittest.main()
