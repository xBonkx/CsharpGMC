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


class ManagedBackendTest(unittest.TestCase):
    def setUp(self):
        from test_role_recipe import managed_fixture
        self.meta=managed_fixture()
        self.rows=[dict(claimId=row["runId"],id=row["taskId"],owner="pc1",repoSha=self.meta["toolingSha"],
            scopeConfirmed=True,domain="acceptance",writeMechanisms=[],
            readMechanisms=[rr.managed.MECHANISM,"qa-testhome-193-doc"+str(row["baseline"]["owner"]["documentIds"][0])])
            for row in self.meta["roles"].values()]
        self.snapshot=dict(status="VERIFIED_INTERNAL_SNAPSHOT",claimsComplete=True,snapshotVerified=True,
            repoSha=self.meta["toolingSha"],configuredOwner="pc1",snapshotClaimCount=2,claims=self.rows,snapshotDigest=H("e"))

    def test_forge_claims_exact_even_for_unrelated_writer(self):
        self.assertEqual(b.verified_pair(self.meta,self.snapshot),H("e"))
        for change in (dict(owner="pc2"),dict(scopeConfirmed=False),dict(id="980"),
                       dict(claimId="9"*32),dict(writeMechanisms=[rr.managed.MECHANISM]),dict(readMechanisms=[])):
            with self.subTest(change=change),self.assertRaises(m.Refused):
                b.verified_pair(self.meta,dict(self.snapshot,claims=[dict(self.rows[0],**change),self.rows[1]]))
        with self.assertRaises(m.Refused):
            b.verified_pair(self.meta,dict(self.snapshot,claimsComplete=False))
        with self.assertRaises(m.Refused):
            b.verified_pair(self.meta,dict(self.snapshot,snapshotClaimCount=3,
                claims=self.rows+[dict(self.rows[0],claimId="4"*32,writeMechanisms=[rr.managed.MECHANISM])]))

    def test_exact_native_and_terminal_pair(self):
        from test_managed_target_policy import shared_fixture,shared_terminal
        import copy
        backend=object.__new__(b.ReviewedBackend)
        backend.meta=self.meta
        backend.bound={}
        backend.marker_sha=H("b")
        backend.witness={}
        shared=shared_fixture()[0]["sharedCohort"]
        participants=shared["participants"]
        window=dict(Status="NATIVE_JOURNAL_OBSERVED",Journal=295,CT=295,TrackingBegin=0,JournalObject=1070626857,
                    PrefixCount=295,BaseCT=295,PriorJournalPrefixSha256=H("5"),Operations=[])
        roster={k:window[k] for k in ("Journal","CT","TrackingBegin","JournalObject")}
        roster.update(Status="NATIVE_READONLY_SESSION_ROSTER_OBSERVED",Participants=[
            {k:v[k] for k in ("processId","processStartUtcTicks","principalSha256","nativeSessions")} for v in participants])
        window["ReadOnlyRoster"]=roster
        proof=dict(window=window,snapshotDigest=H("d"),observed={},terminal={})
        for i,role in enumerate(("a","b")):
            row=self.meta["roles"][role]
            part=participants[i]
            part["taskId"]=row["taskId"]
            backend.witness[role]=dict(childPid=part["processId"],childStartUtcTicks=part["processStartUtcTicks"])
            _,obs=shared_fixture()
            obs.update(sharedCohort=shared,baseline=row["baseline"],casePayload=row["casePayload"])
            obs["lease"].update(runId=row["runId"],standLeaseId=row["runId"],forgeClaimId=row["runId"])
            obs["build"].update(qualifiedProcessId=part["processId"],peerQualifiedProcessId=participants[1-i]["processId"])
            proof["observed"][role]=obs
        backend._match_pair(proof,False)
        for role,(manifest,_) in backend.bound.items():
            proof["terminal"][role]=shared_terminal(manifest)
        backend._match_pair(proof,True)
        for change in (dict(CT=296),dict(Journal=296),dict(Operations=[1]),dict(PriorJournalPrefixSha256=H("7"))):
            with self.assertRaises(m.Refused):
                backend._match_pair(dict(proof,window=dict(window,**change)),True)
        bad=copy.deepcopy(proof)
        bad["window"]["ReadOnlyRoster"]["Participants"][0]["nativeSessions"][0]["sessionId"]+=2
        with self.assertRaises(m.Refused):
            backend._match_pair(bad,True)
        bad=copy.deepcopy(proof)
        bad["terminal"]["b"]["collateralSha256"]=H("9")
        with self.assertRaises(m.Refused):
            backend._match_pair(bad,True)
        backend.witness["a"]["childStartUtcTicks"]+=1
        with self.assertRaises(m.Refused):
            backend._match_pair(proof,True)


    def test_native_full_pair_policy_projection_and_closed_drift(self):
        from types import SimpleNamespace
        from test_managed_target_policy import shared_fixture
        meta=self.meta
        meta["roles"]["b"]["baseline"]=meta["roles"]["a"]["baseline"]
        backend=object.__new__(b.ReviewedBackend)
        backend.a=SimpleNamespace(approved_target_sha=H("b"),recipe_pin_sha=H("1"))
        backend.meta=meta
        backend.native_hashes={"checkpoint":H("5")}
        backend.registry_before=shared_fixture()[1]["registry"]
        backend._claims_unchanged=lambda:True
        backend.bound={}
        backend.witness={}
        roster=[]
        for i,role in enumerate(("a","b")):
            backend.witness[role]=dict(childPid=30+i,childStartUtcTicks=100+i)
            roster.append(dict(processId=30+i,processStartUtcTicks=100+i,principalSha256=H("c"),
                nativeSessions=[dict(sessionId=50+i,loginUtcTicks=120+i)]))
        cursor=dict(Journal=295,CT=295,TrackingBegin=0,JournalObject=1070626857)
        owner=dict(Complete=True,BusinessTableCount=40,ExecutionAllowed=False,CurrentPass=False,
            OwnerNamespaceProofSha256=H("a"),OwnerFingerprintSha256=H("6"),TargetRowsSha256=H("7"),CollateralSha256=H("8"))
        window=dict(cursor,Phase="mounted",Status="NATIVE_JOURNAL_OBSERVED",OwnerObservation=owner,
            Operations=[],PrefixCount=295,BaseCT=295,PriorJournalPrefixSha256=H("5"),
            ReadOnlyRoster=dict(cursor,Status="NATIVE_READONLY_SESSION_ROSTER_OBSERVED",Participants=roster))
        b.check_owner(meta,window,"mounted")
        backend._match_pair(backend._pair_proof(window,"mounted",H("d"),H("5")),False)
        with tempfile.TemporaryDirectory() as d:
            backend.fixture=Path(d)
            backend.marker_sha=m.write_new(backend.fixture/rr.ATTEMPT_NAME,{"once":True})
            window["Phase"]="observed"
            terminal=backend._pair_proof(window,"observed",H("e"),H("6"))
            backend._match_pair(terminal,True)
            backend._claims_unchanged=lambda:False
            with self.assertRaises(m.Refused):
                backend._match_pair(backend._pair_proof(window,"observed",H("e"),H("6")),True)
        window["Phase"]="closed"
        for key in ("OwnerFingerprintSha256","OwnerNamespaceProofSha256","CollateralSha256","TargetRowsSha256"):
            with self.assertRaises(m.Refused):
                b.check_owner(meta,dict(window,OwnerObservation=dict(owner,**{key:H("0")})),"closed")

    def test_report_hash_includes_normalized_content_only(self):
        import hashlib
        body=("MATERIALS_CASCADE_WITNESS first_visible=10\n"
              "COST_OPENING_READONLY mode=materials provider_failed=0 provider_unfinished=0 "
              "provider_complete=True exact_tiles=True same_packet=True clean=True\n")
        text="prefix\nMANAGED_READONLY_REPORT_BEGIN\n"+body+"MANAGED_READONLY_REPORT_END\nsuffix"
        self.assertEqual(b.opening_report(text.replace("\n","\r\n")),hashlib.sha256(body.encode()).hexdigest())
        for bad in (text+text,text.replace("clean=True","clean=False"),text.replace("materials","summary"),body):
            with self.assertRaises(m.Refused):
                b.opening_report(bad)

    def test_private_ready_gate_bound_and_stale_refusal(self):
        from types import SimpleNamespace
        backend=object.__new__(b.ReviewedBackend)
        backend.simulated=True
        backend.meta=self.meta
        backend.started=m.time_utc()
        backend.hashes,backend.expires,backend.witness={},{},{}
        h=m.OwnHandle("a","token")
        child=SimpleNamespace(process=SimpleNamespace(poll=lambda:None))
        backend.children={h.token:(SimpleNamespace(role="a"),child)}
        backend._verify_process=lambda handle:self.assertEqual(handle,h)
        row=self.meta["roles"]["a"]
        ready=dict(schema="gmc-forge.managed-readonly-ready.v1",runId=row["runId"],role="a",
            casePayloadSha256=H("a"),childPid=151,childStartUtcTicks=155,childNonce="b"*32,
            executableSha256=H("f"),assemblySha256=H("1"),status="READY_NO_SQL",
            createdAtUtc=m.time_utc().isoformat(),deadlineUtc=(m.time_utc()+m.timedelta(seconds=60)).isoformat())
        with tempfile.TemporaryDirectory() as d:
            backend.fixture=Path(d)
            path=backend._signal("a","ready")
            digest=m.write_new(path,ready)
            backend._receive(h,"ready",b.time.monotonic()+1)
            self.assertEqual(backend.hashes["a","ready"],digest)
            for change in (dict(role="b"),dict(childNonce="0"*32),dict(extra=1),dict(assemblySha256=H("9")),
                           dict(deadlineUtc=backend.started.isoformat()),dict(casePayloadSha256=H("9"))):
                path.write_bytes(m.record_bytes(dict(ready,**change)))
                with self.assertRaises(ValueError):
                    backend._receive(h,"ready",b.time.monotonic()+1)


if __name__=="__main__":
    unittest.main()
