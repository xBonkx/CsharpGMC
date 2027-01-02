"""Synthetic orchestration only. No application, SQL, database or live fixture."""
import ast
from datetime import datetime, timezone
import inspect
from dataclasses import replace
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import run_reviewed as r

H=lambda c:c*64
IDENTITY=("11111111-1111-4111-8111-111111111111","2"*32,"33333333-3333-4333-8333-333333333333")


class Adapter:
    simulated=True
    def __init__(self):
        self.events=[]
        self.harmless_ok=True
        self.j0=0
        self.recheck_ok=True
        self.fail_start=None
        self.timeout=False
        self.same_session=False
        self.audit=4
        self.unknown=False
        self.bad_marker=False
        self.stopped=[]
        self.policy=r.PAIR
        self.bad_binding=False

    def harmless_role_preflight(self,a,spec):
        self.events.append("harmless-"+spec.role)
        assert not (a.manifest.parent/r.rr.ATTEMPT_NAME).exists()
        return dict(role=spec.role,wrapperSha256=a.exact_wrapper_sha,manifestSha256=a.manifest_sha,
                    repoSha=a.repo_sha,preflightSha256=a.preflight_sha,noApp=self.harmless_ok,
                    noSql=True,portableSha=True,proofSha256=H(spec.role))

    def native_preflight(self,a):
        self.events.append("native-j0")
        assert not (a.manifest.parent/r.rr.ATTEMPT_NAME).exists()
        policy=r.case_policy(a.case)
        return dict(oracleSha256=a.native_oracle_sha,identity=a.identity,verifiedIdentity=True,readOnly=True,
                    runtimeReady=True,journalCount=self.j0,originalNativeSha256=a.original_native_sha,
                    proofSha256=H("d"),observedAtUtc=datetime.now(timezone.utc),
                    bothOwnersExact=True,roleTargets=policy.targets())

    def revalidate(self,a,marker_sha):
        self.events.append("revalidate")
        assert (a.manifest.parent/r.rr.ATTEMPT_NAME).is_file()
        return dict(recipePinSha256=a.recipe_pin_sha,wrapperSha256=a.exact_wrapper_sha,
                    attemptSha256=marker_sha if self.recheck_ok else H("0"))

    def start_role(self,a,spec,marker_sha):
        self.events.append("start-"+spec.role)
        self.policy=r.case_policy(a.case)
        assert (a.manifest.parent/r.rr.ATTEMPT_NAME).is_file()
        assert (a.run_dir/f"role-{spec.role}-start.json").is_file()
        assert spec.trace_dir.is_dir() and not spec.log_file.exists()
        assert spec.mode==r.rr.lab.MODE
        assert dict(spec.fixed_environment)["GMC_ORDINARY_WPF_ROLE"]==spec.role
        assert "GMC_SMETA_SQL_CONNECTION" not in dict(spec.fixed_environment)
        if self.fail_start==spec.role:
            raise RuntimeError("synthetic start unknown")
        return r.OwnHandle(spec.role,"own-"+spec.role)

    def wait_role(self,handle,seconds):
        self.events.append("wait-"+handle.role)
        if self.timeout:
            raise TimeoutError("synthetic timeout")
        role=handle.role
        session=("a" if self.same_session else role)*32
        if self.policy==r.FIVE:
            marker=self.policy.terminal_marker.format(role=role,session=session)
            return dict(role=role,completed=True,exitCode=0,terminalMarkers=[marker] if not self.bad_marker else ["PASS LOCAL ONLY"])
        if self.policy==r.THREE:
            peer=f"PASS WPF_TRIPLE role={role} session={session} three_sessions=True peer_commits_before_A_ACK=True local_before_ACK=True peer_observed=True own_inverse=True native_restored=True applied=6"
        else:
            peer=f"PASS WPF_PEER twin=True role={role} company_summary=False grouped_work=False linked_rest=False same_root=False session={session} local_before_ACK=True peer_observed=True own_inverse=True native_restored=True applied=4"
        marker=self.policy.terminal_marker.format(role=role)
        return dict(role=role,completed=True,exitCode=0,terminalMarkers=[marker,peer] if not self.bad_marker else [marker,marker])

    def stop_own(self,handle):
        assert isinstance(handle,r.OwnHandle)
        self.stopped.append(handle.token)

    def native_postflight(self,a,sessions):
        self.events.append("independent-terminal")
        assert len(set(sessions))==len(self.policy.roles)
        bindings=[dict(self.policy.target(role),session=session,ownReceipts=2)
                  for role,session in zip(self.policy.roles,sessions)]
        if self.bad_binding:
            bindings[-1]["ownerId"]=10016
        return dict(oracleSha256=a.terminal_oracle_sha,identity=a.identity,verifiedIdentity=True,readOnly=True,
                    journalCount=self.policy.journal_count,receiptsBySession={s:2 for s in sessions},positionAuditRows=self.audit,
                    originalNativeRestored=True,foreignOriginalEqual=True,metaUnchanged=True,
                    retainedProcurementExact=True,unknownCommit=self.unknown,proofSha256=H("e"),
                    bothOwnersExact=True,receiptBindings=bindings)


class MachineTest(unittest.TestCase):
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory()
        self.root=Path(self.temp.name).resolve()
        repo=self.root/"repo"
        repo.mkdir()
        fixture=self.root/"fixture"
        fixture.mkdir()
        manifest=fixture/r.rr.lab.MANIFEST
        manifest.write_text("synthetic metadata",encoding="utf-8")
        preflight=fixture/"forge-launcher-preflight-synthetic"
        preflight.mkdir()
        run=fixture/("forge-run-"+"a"*32)
        self.pin={"status":"RECIPE_FOR_REVIEW_ONLY","case":r.CASE,"repoSha":"1"*40,
                  "manifestSha256":H("a"),"preflightResultSha256":H("b"),
                  "preflightBoundHashes":{"proof":H("c")},"additionalObservedHashes":{"winps":H("d")},
                  "reviewedEvidenceSha256":{"nativeJ0":H("e"),"approvedTarget":H("f")},
                  "fixedMode":r.rr.lab.MODE,"variantSelector":r.rr.lab.TWIN_SELECTOR,"executionAllowed":False,
                  "requiredRoles":list(r.PAIR.roles),"expectedJournal":4,"expectedPositionAudit":4,"roleTargets":r.PAIR.targets()}
        self.admission=r.Admission(repo,manifest,run,preflight,"1"*40,IDENTITY,r.recipe_pin(self.pin),
                                   H("a"),H("b"),H("e"),H("f"),H("c"),H("d"),H("e"),H("f"),H("1"),True)
        self.adapter=Adapter()
        self.marker=fixture/r.rr.ATTEMPT_NAME

    def tearDown(self):
        self.temp.cleanup()

    def recipes(self,repo,manifest,run,preflight,role,*,case=r.PAIR.case):
        assert not self.marker.exists()
        assert case==self.admission.case
        assert (repo,manifest,run,preflight)==(self.admission.repo,self.admission.manifest,
                                                self.admission.run_dir,self.admission.preflight_dir)
        return dict(self.pin,role=role,roleLog=f"role-{role}.log",roleTrace=f"trace-{role}",
                    nativeRoleClaim=f"{role}-claimed",nativeProfile=f"profile-{role}")

    def execute(self):
        return r.execute_reviewed(self.admission,self.adapter,recipe_provider=self.recipes)

    def test_synthetic_terminal_match_not_acceptance(self):
        out=self.execute()
        self.assertEqual(out["status"],"SYNTHETIC_TERMINAL_MATCH")
        self.assertFalse(out["accepted"])
        self.assertTrue(out["attemptConsumedByThisRun"])
        self.assertEqual(out["wpfProcessesStarted"],0)
        self.assertEqual(out["simulatedRoleStarts"],2)
        self.assertTrue(self.marker.is_file())
        self.assertTrue((self.admission.run_dir/"terminal-evidence-summary.json").is_file())
        self.assertEqual(self.adapter.events,["harmless-a","harmless-b","native-j0","revalidate","start-a","start-b",
                                               "wait-a","wait-b","independent-terminal"])
        again=self.execute()
        self.assertNotEqual(again["status"],"SYNTHETIC_TERMINAL_MATCH")
        self.assertEqual(again["wpfProcessesStarted"],0)

    def select_three(self):
        self.pin.update(case=r.THREE.case,variantSelector=r.THREE.selector,requiredRoles=list(r.THREE.roles),
                        expectedJournal=r.THREE.journal_count,expectedPositionAudit=r.THREE.position_audit_rows,roleTargets=r.THREE.targets())
        self.admission=replace(self.admission,case=r.THREE.case,recipe_pin_sha=r.recipe_pin(self.pin))
        self.adapter.audit=r.THREE.position_audit_rows

    def test_three_clients_fixed_roles_j6_audit6(self):
        self.select_three()
        specs=r.role_specs(self.admission)
        self.assertEqual([x.role for x in specs],["a","b","c"])
        for spec in specs:
            env=dict(spec.fixed_environment)
            self.assertEqual(env["GMC_FINANCIAL_ROOT_CONCURRENT_POSITIONS"],"57957,57973,58123")
            self.assertEqual(env[r.THREE.selector],"1")
            self.assertNotIn(r.PAIR.selector,env)
        out=self.execute()
        self.assertEqual(out["status"],"SYNTHETIC_TERMINAL_MATCH")
        self.assertEqual(out["simulatedRoleStarts"],3)
        self.assertEqual(out["wpfProcessesStarted"],0)
        self.assertFalse(out["accepted"])
        record=json.loads(self.marker.read_text())
        self.assertEqual(record["case"],r.THREE.case)
        self.assertEqual(record["roles"],["a","b","c"])
        terminal=json.loads((self.admission.run_dir/"terminal-evidence-summary.json").read_text())
        self.assertEqual(terminal["journalCount"],6)
        self.assertEqual(len(set(terminal["sessions"])),3)
        self.assertTrue(all((self.admission.run_dir/f"trace-{role}").is_dir() for role in r.THREE.roles))

    def test_three_rejects_pair_audit_and_no_replay(self):
        self.select_three()
        self.adapter.audit=4
        out=self.execute()
        self.assertEqual(out["status"],"HOLD_CONSUMED_UNKNOWN")
        self.assertEqual(out["reason"],"INDEPENDENT_NATIVE_TERMINAL_PROOF_UNPROVEN")
        self.assertEqual(out["simulatedRoleStarts"],3)
        self.assertTrue(self.marker.exists())
        self.assertFalse(out["accepted"])
        self.assertFalse(self.execute()["attemptConsumedByThisRun"])

    def test_three_recipe_with_pair_oracle_refuses_before_attempt(self):
        self.select_three()
        self.pin["expectedJournal"]=4
        # Even a superficially valid recipe digest cannot admit the wrong fixed policy.
        self.admission=replace(self.admission,recipe_pin_sha=r.recipe_pin(self.pin))
        out=self.execute()
        self.assertEqual(out["reason"],"RECIPE_PIN_MISMATCH")
        self.assertFalse(self.marker.exists())

    def test_three_timeout_stops_only_three_owned_handles(self):
        self.select_three()
        self.adapter.timeout=True
        out=self.execute()
        self.assertEqual(out["status"],"HOLD_CONSUMED_UNKNOWN")
        self.assertEqual(self.adapter.stopped,["own-a","own-b","own-c"])
        self.assertFalse(out["accepted"])

    def test_harmless_refusal_before_marker(self):
        self.adapter.harmless_ok=False
        out=self.execute()
        self.assertEqual(out["reason"],"ROLE_HARMLESS_PREFLIGHT_UNPROVEN")
        self.assertFalse(self.marker.exists())

    def test_native_j0_mismatch_before_marker(self):
        self.adapter.j0=1
        self.assertEqual(self.execute()["reason"],"FRESH_NATIVE_J0_UNPROVEN")
        self.assertFalse(self.marker.exists())

    def test_post_marker_revalidate_refusal_consumed(self):
        self.adapter.recheck_ok=False
        out=self.execute()
        self.assertEqual(out["status"],"HOLD_CONSUMED_UNKNOWN")
        self.assertTrue(self.marker.exists())
        self.assertEqual(out["wpfProcessesStarted"],0)

    def test_second_start_unknown_stops_only_own_first(self):
        self.adapter.fail_start="b"
        out=self.execute()
        self.assertEqual(out["status"],"HOLD_CONSUMED_UNKNOWN")
        self.assertTrue(self.marker.exists())
        self.assertEqual(self.adapter.stopped,["own-a"])

    def select_five(self):
        self.pin.update(case=r.FIVE.case,variantSelector=r.FIVE.selector,requiredRoles=list(r.FIVE.roles),
                        expectedJournal=10,expectedPositionAudit=10,roleTargets=r.FIVE.targets())
        self.admission=replace(self.admission,case=r.FIVE.case,recipe_pin_sha=r.recipe_pin(self.pin))
        self.adapter.audit=10

    def test_five_exact_two_docs_global_sessions_j10(self):
        self.select_five()
        specs=r.role_specs(self.admission)
        self.assertEqual([spec.document_id for spec in specs],[20066,20066,20066,37,37])
        self.assertEqual([spec.owner_id for spec in specs],[10016,10016,10016,12,12])
        self.assertEqual([dict(spec.fixed_environment)["GMC_COST_DOCUMENT"] for spec in specs],["20066","20066","20066","37","37"])
        self.assertTrue(all(dict(spec.fixed_environment)["GMC_FINANCIAL_ROOT_CONCURRENT_POSITIONS"]=="57957,57973,58123,15866,15867" for spec in specs))
        self.assertTrue(all(r.THREE.selector not in dict(spec.fixed_environment) for spec in specs))
        out=self.execute()
        self.assertEqual(out["status"],"SYNTHETIC_TERMINAL_MATCH")
        self.assertEqual(out["wpfProcessesStarted"],0)
        self.assertEqual(out["simulatedRoleStarts"],5)
        self.assertFalse(out["accepted"])
        record=json.loads(self.marker.read_text())
        self.assertEqual(record["roleTargets"],r.FIVE.targets())
        terminal=json.loads((self.admission.run_dir/"terminal-evidence-summary.json").read_text())
        self.assertEqual(terminal["journalCount"],10)
        self.assertEqual(len(set(terminal["sessions"])),5)

    def test_five_wrong_document_owner_binding_blocks_terminal(self):
        self.select_five()
        self.adapter.bad_binding=True
        out=self.execute()
        self.assertEqual(out["reason"],"TWO_DOCUMENT_TERMINAL_BINDINGS_UNPROVEN")
        self.assertFalse(out["accepted"])
        self.assertTrue(self.marker.exists())

    def test_five_local_diagnostic_marker_not_terminal(self):
        self.select_five()
        self.adapter.bad_marker=True
        out=self.execute()
        self.assertEqual(out["reason"],"ROLE_GLOBAL_TERMINAL_MARKER_UNPROVEN")
        self.assertFalse(out["accepted"])
        self.assertNotIn("independent-terminal",self.adapter.events)

    def test_timeout_stops_only_own_handles_no_retry(self):
        self.adapter.timeout=True
        out=self.execute()
        self.assertEqual(out["status"],"HOLD_CONSUMED_UNKNOWN")
        self.assertEqual(self.adapter.stopped,["own-a","own-b"])
        self.assertFalse(out["retryAllowed"])
        self.assertFalse((self.admission.run_dir/"terminal-evidence-summary.json").exists())

    def test_both_markers_but_native_audit_mismatch_not_accepted(self):
        self.adapter.audit=5
        out=self.execute()
        self.assertEqual(out["reason"],"INDEPENDENT_NATIVE_TERMINAL_PROOF_UNPROVEN")
        self.assertTrue(self.marker.exists())
        self.assertFalse(out["accepted"])

    def test_same_sessions_refuses_native_completion(self):
        self.adapter.same_session=True
        out=self.execute()
        self.assertEqual(out["reason"],"ROLE_SESSIONS_NOT_DISTINCT")
        self.assertNotIn("independent-terminal",self.adapter.events)

    def test_preexisting_marker_no_roles(self):
        self.marker.write_text("consumed",encoding="utf-8")
        out=self.execute()
        self.assertEqual(out["reason"],"ATTEMPT_ALREADY_CONSUMED")
        self.assertEqual(self.adapter.events,[])
        self.assertFalse(out["attemptConsumedByThisRun"])

    def test_cli_no_live_registry_or_backend(self):
        a=self.admission
        out=r.run_reviewed(a.repo,a.manifest,a.run_dir,a.preflight_dir,r.CASE,a.approval_sha)
        self.assertEqual(out["status"],"BLOCKED_NO_REVIEWED_LIVE_ADMISSION")
        self.assertFalse(out["executionAllowed"])
        self.assertFalse(self.marker.exists())


class ManagedAdapter(Adapter):
    def __init__(self):
        super().__init__()
        self.timing={"a":"WITNESSED","b":"WITNESSED"}
        self.report_status=dict(self.timing)
        self.exit_codes={"a":0,"b":0}
        self.wait_overrides={}
        self.extra_results={}
        self.terminal=H("4")
        self.closed_proof=H("4")
        self.refuse_postflight=False

    def managed_checkpoint(self,a):
        self.events.append("native-baseline")
        return H("5")

    def start_role(self,a,spec,marker_sha):
        assert spec.mode=="--runtime-input-burst-check"
        assert len(spec.fixed_environment)==3
        self.events.append("start-"+spec.role)
        return r.OwnHandle(spec.role,"own-"+spec.role)

    def observe_pair(self,a,handles,marker_sha,deadline):
        assert [h.role for h in handles]==["a","b"]
        self.events.append("live-pair")
        self.role_results=dict(self.extra_results)
        self.native_hashes=dict(checkpoint=H("5"),armed=H("6"),mounted=H("7"),observed=H("8"))
        self.hashes={(role,"observe-start"):H(c) for role,c in (("a","a"),("b","b"))}
        if self.unknown:
            raise r.Refused("FOREIGN_CHILD")

    def wait_role(self,handle,seconds):
        self.events.append("exit-"+handle.role)
        role=handle.role
        if role in self.report_status:
            self.role_results[role]={"synthetic":True,"status":self.report_status[role],
                "observeStartSha256":self.hashes[role,"observe-start"],
                "nativeArmedProofSha256":self.native_hashes["armed"]}
        return dict(role=role,completed=True,exitCode=self.exit_codes[role],runId={"a":"2","b":"3"}[role]*32) | self.wait_overrides.get(role,{})

    def managed_postflight(self,a,marker_sha):
        self.events.append("closed")
        if self.refuse_postflight:
            raise r.Refused("MANAGED_NATIVE_CLOSED_REFUSED")
        if self.closed_proof is not None:
            self.native_hashes["closed"]=self.closed_proof
        return self.terminal


class ManagedRunTest(unittest.TestCase):
    def setUp(self):
        self.case=self.new_case()

    def new_case(self):
        from test_role_recipe import managed_fixture
        case=MachineTest()
        case.setUp()
        self.addCleanup(case.tearDown)
        meta=managed_fixture()
        target=meta["target"]
        a=case.admission
        a.manifest.write_text(json.dumps(meta))
        case.pin.update(case=r.OPENING.case,fixedMode=r.OPENING.mode,variantSelector=r.OPENING.selector,
            managedOpeningProtocol=r.OPENING.protocol,requiredRoles=list(r.OPENING.roles),
            repoSha=meta["productSha"],manifestSha256=r.rr.digest(a.manifest),roleTargets=r.OPENING.targets(),
            expectedJournal=295,expectedPositionAudit=0,reviewedEvidenceSha256={"approvedTarget":H("b")})
        case.admission=replace(a,case=r.OPENING.case,identity=tuple(target[k] for k in ("databaseGuid","deployment","epoch")),
            repo_sha=meta["productSha"],native_j0_sha=None,approved_target_sha=H("b"),
            recipe_pin_sha=r.recipe_pin(case.pin),manifest_sha=case.pin["manifestSha256"])
        case.adapter=ManagedAdapter()
        return case

    def test_live_managed_name_is_exact_and_synthetic_path_unchanged(self):
        a=self.case.admission
        r.require_managed_fixture_name(a)  # legacy synthetic fixture path
        live=replace(a,simulated=False)
        good=live.manifest.parent.parent/("fixture-"+"a"*32)/live.manifest.name
        r.require_managed_fixture_name(replace(live,manifest=good))
        for name in ("pair-"+"a"*32,"fixture-"+"A"*32,"fixture-"+"a"*31,
                     "fixture-"+"a"*33,"fixture-"+"g"*32,"fixture-"+"a"*32+"-old"):
            with self.subTest(name=name),self.assertRaisesRegex(r.Refused,"REVIEWED_MANAGED_FIXTURE_NAME_REQUIRED"):
                r.require_managed_fixture_name(replace(live,manifest=good.parent.parent/name/good.name))

    def test_live_creators_are_exact_reviewed_backend_methods_without_fallback(self):
        # Inspect the live branch without registering or running a fake live admission.
        tree=ast.parse(inspect.getsource(r.artifact_creators))
        branch=tree.body[0].body[0]
        self.assertIsInstance(branch,ast.If)
        returned=branch.body[-1]
        self.assertIsInstance(returned,ast.Return)
        self.assertEqual([x.attr for x in returned.value.elts],
            ["write_private_record","create_private_run_directory","open_private_state"])
        from reviewed_backend import ReviewedBackend
        self.assertEqual(tuple(inspect.signature(ReviewedBackend.write_private_record).parameters),("self","path","value"))
        self.assertEqual(tuple(inspect.signature(ReviewedBackend.create_private_run_directory).parameters),("self","path"))
        self.assertEqual(tuple(inspect.signature(ReviewedBackend.open_private_state).parameters),("self","path"))
        fake=self.case.adapter
        fake.simulated=False
        for name in ("write_private_record","create_private_run_directory","open_private_state"):
            setattr(fake,name,lambda *args:self.fail("unreviewed filesystem creator ran"))
        with self.assertRaisesRegex(r.Refused,"REVIEWED_MANAGED_PRIVATE_BACKEND_REQUIRED"):
            r.artifact_creators(replace(self.case.admission,simulated=False),fake)
        self.assertFalse(self.case.marker.exists())
        self.assertFalse(self.case.admission.run_dir.exists())

    def test_all_orchestration_artifacts_use_selected_creators(self):
        # Observe the actual synthetic orchestration, not a simulated live admission.
        a=self.case.admission; events=[]
        def save(path,value):
            events.append(("record",path.name));return r.write_new(path,value)
        def directory(path):
            events.append(("dir",path.name));path.mkdir(exist_ok=False)
        def state(path):
            events.append(("state",path.name));return path.open("xb")
        with patch.object(r,"artifact_creators",return_value=(save,directory,state)) as selected:
            out=self.case.execute()
        selected.assert_called_once_with(a,self.case.adapter)
        self.assertEqual(out["status"],"SYNTHETIC_TERMINAL_MATCH",out)
        self.assertEqual(events,[("record",r.rr.ATTEMPT_NAME),("dir",a.run_dir.name),
            ("state","state.jsonl"),("dir","trace-a"),("record","role-a-start.json"),
            ("dir","trace-b"),("record","role-b-start.json"),("record","terminal-evidence-summary.json")])

    def test_verifier_refusal_after_creation_retains_marker_without_replay(self):
        a=self.case.admission
        def failing_save(path,value):
            r.write_new(path,value)
            raise r.Refused("PRIVATE_VERIFICATION_FAILED")
        with patch.object(r,"artifact_creators",return_value=(failing_save,
                lambda p:self.fail("run directory after marker proof failure"),
                lambda p:self.fail("state after marker proof failure"))):
            out=self.case.execute()
        self.assertEqual(out["status"],"HOLD_CONSUMED_UNKNOWN")
        self.assertTrue(out["attemptConsumed"]);self.assertFalse(out["retryAllowed"])
        self.assertTrue(out["retainEvidence"]);self.assertTrue(self.case.marker.is_file())
        self.assertFalse(a.run_dir.exists());self.assertNotIn("start-a",self.case.adapter.events)
        evidence=self.case.marker.read_bytes()
        again=self.case.execute()
        self.assertEqual(again["reason"],"ATTEMPT_ALREADY_CONSUMED")
        self.assertEqual(self.case.marker.read_bytes(),evidence)
        # A failed private ACL proof can make even stat unavailable. Once the
        # live exclusive create was attempted, unknown must be held without stat.
        with patch.object(Path,"exists",side_effect=AssertionError("must not stat unknown marker")):
            self.assertTrue(r.consumed_after_error(False,True,self.case.marker))

    def test_consumed_once_parallel_pair_nonzero_baseline(self):
        out=self.case.execute()
        self.assertEqual(out["status"],"SYNTHETIC_TERMINAL_MATCH",out)
        self.assertFalse(out["accepted"])
        self.assertEqual(self.case.adapter.events[-6:],["start-a","start-b","live-pair","exit-a","exit-b","closed"])
        marker=json.loads(self.case.marker.read_bytes())
        self.assertNotIn("nativeJ0Sha256",marker)
        self.assertEqual(marker["liveCheckpointSha256"],H("5"))
        evidence=json.loads((self.case.admission.run_dir/"terminal-evidence-summary.json").read_bytes())
        self.assertEqual((evidence["journalCount"],evidence["ctVersion"],evidence["writes"]),(295,295,0))
        self.assertFalse(evidence["taskAcceptanceVerified"])
        self.assertEqual(evidence["managedOpeningProtocol"],r.OPENING.protocol)
        self.assertEqual(evidence["nativeProofs"],dict(checkpoint=H("5"),armed=H("6"),mounted=H("7"),
            observed=H("8"),closed=H("4")))
        self.assertEqual(out["nativeArmedProofSha256"],H("6"))
        self.assertFalse(self.case.execute()["attemptConsumedByThisRun"])
        self.assertEqual(self.case.adapter.events.count("live-pair"),1)

    def diagnostic(self,case,*roles):
        for role in roles:
            case.adapter.timing[role]=case.adapter.report_status[role]="NOT_WITNESSED_TIMING"
            case.adapter.exit_codes[role]=2

    def assert_managed_hold(self,case,reason="MANAGED_ROLE_EXIT_UNPROVEN",*,postflight=False):
        out=case.execute()
        self.assertEqual((out["status"],out["reason"]),("HOLD_CONSUMED_UNKNOWN",reason),out)
        self.assertFalse(out["accepted"])
        self.assertFalse(out["taskAcceptanceVerified"])
        self.assertFalse(out["retryAllowed"])
        self.assertTrue(out["attemptConsumedByThisRun"])
        self.assertTrue(case.marker.is_file())
        self.assertEqual("closed" in case.adapter.events,postflight)
        self.assertFalse((case.admission.run_dir/"terminal-evidence-summary.json").exists())
        before=case.marker.read_bytes()
        events=list(case.adapter.events)
        stopped=list(case.adapter.stopped)
        # A run directory was created during this attempt. The earlier exact
        # path guard must refuse it before the later marker-only guard.
        self.assertTrue(case.admission.run_dir.is_dir())
        again=case.execute()
        self.assertFalse(again["attemptConsumedByThisRun"])
        self.assertEqual(again["reason"],"REVIEWED_EXACT_PATH_REQUIRED")
        self.assertFalse(again["accepted"])
        self.assertFalse(again["taskAcceptanceVerified"])
        self.assertFalse(again["retryAllowed"])
        self.assertEqual(again["wpfProcessesStarted"],0)
        self.assertEqual(again["simulatedRoleStarts"],0)
        self.assertEqual(case.adapter.events,events)
        self.assertEqual(case.adapter.stopped,stopped)
        self.assertEqual(case.marker.read_bytes(),before)
        self.assertFalse((case.admission.run_dir/"terminal-evidence-summary.json").exists())

    def test_diagnostic_pair_exit_two_and_mixed_exits_preserve_closed_proof_without_acceptance(self):
        for roles in (("a","b"),("a",),("b",)):
            with self.subTest(roles=roles):
                case=self.new_case()
                self.diagnostic(case,*roles)
                out=case.execute()
                self.assertEqual(out["status"],"NOT_WITNESSED_TIMING",out)
                self.assertFalse(out["accepted"])
                self.assertFalse(out["taskAcceptanceVerified"])
                self.assertTrue(out["synthetic"])
                self.assertTrue(out["attemptConsumedByThisRun"])
                self.assertEqual(out["independentNativeProofSha256"],H("4"))
                self.assertEqual(case.adapter.events[-3:],["exit-a","exit-b","closed"])
                summary=json.loads((case.admission.run_dir/"terminal-evidence-summary.json").read_bytes())
                self.assertEqual(summary["status"],"NOT_WITNESSED_TIMING")
                self.assertFalse(summary["accepted"])
                self.assertFalse(summary["taskAcceptanceVerified"])
                self.assertEqual(summary["nativeProofs"]["closed"],H("4"))
                self.assertEqual(summary["nativeProofs"]["armed"],H("6"))
                self.assertEqual(summary["managedOpeningProtocol"],r.OPENING.protocol)
                self.assertEqual(out["nativeArmedProofSha256"],H("6"))
                self.assertEqual(summary["independentNativeProofSha256"],H("4"))
                self.assertEqual(summary["sessions"],["2"*32,"3"*32])
                self.assertEqual({role:row["status"] for role,row in summary["roles"].items()},case.adapter.timing)
                self.assertEqual((summary["journalCount"],summary["ctVersion"],summary["writes"]),(295,295,0))
                self.assertEqual(case.adapter.stopped,[])
                marker_before=case.marker.read_bytes()
                evidence_path=case.admission.run_dir/"terminal-evidence-summary.json"
                evidence_before=evidence_path.read_bytes()
                events=list(case.adapter.events)
                again=case.execute()
                self.assertFalse(again["attemptConsumedByThisRun"])
                self.assertEqual(again["reason"],"REVIEWED_EXACT_PATH_REQUIRED")
                self.assertFalse(again["accepted"])
                self.assertFalse(again["taskAcceptanceVerified"])
                self.assertFalse(again["retryAllowed"])
                self.assertEqual(again["simulatedRoleStarts"],0)
                self.assertEqual(case.adapter.events,events)
                self.assertEqual(case.marker.read_bytes(),marker_before)
                self.assertEqual(evidence_path.read_bytes(),evidence_before)
                self.assertEqual(case.adapter.events.count("closed"),1)

    def test_exits_must_match_report_bound_timing_with_exact_integer_type(self):
        for status,exit_code in (("WITNESSED",2),("WITNESSED",False),("WITNESSED",0.0),
                ("NOT_WITNESSED_TIMING",0),("NOT_WITNESSED_TIMING",1),("NOT_WITNESSED_TIMING",3),
                ("NOT_WITNESSED_TIMING",-1),("NOT_WITNESSED_TIMING",2.0),("NOT_WITNESSED_TIMING","2")):
            with self.subTest(status=status,exit=exit_code):
                case=self.new_case()
                case.adapter.timing["a"]=case.adapter.report_status["a"]=status
                case.adapter.exit_codes["a"]=exit_code
                self.assert_managed_hold(case)

    def test_report_and_timing_must_agree_and_cover_exact_roles(self):
        for invalid in ("missing_timing","missing_report","unknown_status","wrong_status_type",
                        "mismatch","foreign_timing","foreign_report"):
            with self.subTest(invalid=invalid):
                case=self.new_case()
                self.diagnostic(case,"a","b")
                adapter=case.adapter
                if invalid=="missing_timing":
                    del adapter.timing["a"]
                elif invalid=="missing_report":
                    del adapter.report_status["b"]
                elif invalid=="unknown_status":
                    adapter.timing["a"]=adapter.report_status["a"]="REFUSED"
                elif invalid=="wrong_status_type":
                    adapter.timing["a"]=adapter.report_status["a"]=2
                elif invalid=="mismatch":
                    adapter.report_status["a"]="WITNESSED"
                elif invalid=="foreign_timing":
                    adapter.timing["c"]="WITNESSED"
                else:
                    adapter.extra_results["c"]={"status":"WITNESSED"}
                self.assert_managed_hold(case)

    def test_diagnostic_exit_still_requires_exact_role_completion_and_run_id(self):
        for override in ({"completed":False},{"completed":1},{"role":"b"},
                        {"runId":None},{"runId":"3"*32},{"runId":2}):
            with self.subTest(override=override):
                case=self.new_case()
                self.diagnostic(case,"a","b")
                case.adapter.wait_overrides["a"]=override
                self.assert_managed_hold(case)

    def test_exit_two_without_closed_native_proof_holds_consumed(self):
        for problem in ("refusal","missing_closed","mismatch_closed","wrong_digest"):
            with self.subTest(problem=problem):
                case=self.new_case()
                self.diagnostic(case,"a","b")
                if problem=="refusal":
                    case.adapter.refuse_postflight=True
                elif problem=="missing_closed":
                    case.adapter.closed_proof=None
                elif problem=="mismatch_closed":
                    case.adapter.closed_proof=H("6")
                else:
                    case.adapter.terminal="not-a-proof"
                self.assert_managed_hold(case,"MANAGED_NATIVE_CLOSED_REFUSED" if problem=="refusal"
                                         else "MANAGED_TERMINAL_REQUIRED",postflight=True)

    def test_closed_proof_cannot_relabel_the_verified_role_status(self):
        for mutation in ("timing","report","both","missing","extra"):
            with self.subTest(mutation=mutation):
                case=self.new_case()
                self.diagnostic(case,"a")
                adapter=case.adapter
                closed=adapter.managed_postflight

                def mutate_after_close(*args):
                    proof=closed(*args)
                    if mutation in ("timing","both"):
                        adapter.timing["a"]="WITNESSED"
                    if mutation in ("report","both"):
                        adapter.role_results["a"]["status"]="WITNESSED"
                    if mutation=="missing":
                        del adapter.role_results["b"]
                    if mutation=="extra":
                        adapter.timing["c"]="WITNESSED"
                        adapter.role_results["c"]={"status":"WITNESSED"}
                    return proof

                with patch.object(adapter,"managed_postflight",side_effect=mutate_after_close):
                    self.assert_managed_hold(case,postflight=True)
                self.assertEqual(adapter.native_hashes["closed"],H("4"))
                self.assertEqual(adapter.stopped,[])

    def test_existing_marker_and_run_directory_refusal_order_never_replays(self):
        for has_run in (False,True):
            with self.subTest(has_run=has_run):
                case=self.new_case()
                case.marker.write_bytes(b"already consumed")
                if has_run:
                    case.admission.run_dir.mkdir()
                    evidence=case.admission.run_dir/"terminal-evidence-summary.json"
                    evidence.write_bytes(b"preserved terminal evidence")
                out=case.execute()
                expected="REVIEWED_EXACT_PATH_REQUIRED" if has_run else "ATTEMPT_ALREADY_CONSUMED"
                self.assertEqual(out["reason"],expected)
                self.assertFalse(out["accepted"])
                self.assertFalse(out["taskAcceptanceVerified"])
                self.assertFalse(out["retryAllowed"])
                self.assertFalse(out["attemptConsumedByThisRun"])
                self.assertEqual(out["simulatedRoleStarts"],0)
                self.assertEqual(case.adapter.events,[])
                self.assertEqual(case.marker.read_bytes(),b"already consumed")
                if has_run:
                    self.assertEqual(evidence.read_bytes(),b"preserved terminal evidence")
                else:
                    self.assertFalse(case.admission.run_dir.exists())

    def test_managed_v2_recipe_required_before_attempt_and_h_pin_unchanged(self):
        for value in (None,"gmc-forge.managed-readonly.v1","unknown"):
            case=self.new_case()
            if value is None:del case.pin["managedOpeningProtocol"]
            else:case.pin["managedOpeningProtocol"]=value
            out=case.execute()
            self.assertEqual((out["status"],out["reason"]),("BLOCKED_BEFORE_ATTEMPT","MANAGED_RECIPE_MISMATCH"),out)
            self.assertFalse(case.marker.exists())
            self.assertEqual(case.adapter.events,[])
        ordinary=MachineTest();ordinary.setUp();self.addCleanup(ordinary.tearDown)
        ordinary.select_three()
        # The H and all unrelated recipe digests retain the exact old projection.
        original=r.recipe_pin(ordinary.pin)
        self.assertEqual(original,r.recipe_pin(dict(ordinary.pin,managedOpeningProtocol=r.OPENING.protocol)))

    def test_armed_native_and_exact_start_grants_required_before_role_results(self):
        for problem,reason in (
            ("missing-armed","MANAGED_ARMED_NATIVE_PROOF_REQUIRED"),
            ("foreign-phase","MANAGED_ARMED_NATIVE_PROOF_REQUIRED"),
            ("wrong-checkpoint","MANAGED_ARMED_NATIVE_PROOF_REQUIRED"),
            ("duplicate-phase","MANAGED_ARMED_NATIVE_PROOF_REQUIRED"),
            ("non-sha","MANAGED_ARMED_NATIVE_PROOF_REQUIRED"),
            ("missing-grant","MANAGED_OBSERVE_START_PROOF_REQUIRED"),
            ("duplicate-grant","MANAGED_OBSERVE_START_PROOF_REQUIRED")):
            with self.subTest(problem=problem):
                case=self.new_case();adapter=case.adapter
                old=adapter.observe_pair
                def mutate(*args):
                    old(*args)
                    if problem=="missing-armed":del adapter.native_hashes["armed"]
                    elif problem=="foreign-phase":adapter.native_hashes["foreign"]=H("9")
                    elif problem=="wrong-checkpoint":adapter.native_hashes["checkpoint"]=H("9")
                    elif problem=="duplicate-phase":adapter.native_hashes["armed"]=adapter.native_hashes["mounted"]
                    elif problem=="non-sha":adapter.native_hashes["armed"]="bad"
                    elif problem=="missing-grant":del adapter.hashes["a","observe-start"]
                    else:adapter.hashes["a","observe-start"]=adapter.hashes["b","observe-start"]
                with patch.object(adapter,"observe_pair",side_effect=mutate):
                    self.assert_managed_hold(case,reason)
                self.assertNotIn("exit-a",adapter.events)

    def test_role_result_must_bind_armed_native_and_unique_observe_start_before_closed(self):
        for field in ("observeStartSha256","nativeArmedProofSha256"):
            with self.subTest(field=field):
                case=self.new_case();self.diagnostic(case,"a");adapter=case.adapter
                old=adapter.wait_role
                def mutate(*args):
                    result=old(*args)
                    adapter.role_results[args[0].role][field]=H("9")
                    return result
                with patch.object(adapter,"wait_role",side_effect=mutate):
                    self.assert_managed_hold(case,"MANAGED_OBSERVE_START_PROOF_CHANGED")

    def test_closed_proof_cannot_rewrite_armed_native_or_start_grant(self):
        for problem,reason in (
            ("armed","MANAGED_ARMED_NATIVE_PROOF_CHANGED"),
            ("mounted","MANAGED_ARMED_NATIVE_PROOF_CHANGED"),
            ("grant","MANAGED_OBSERVE_START_PROOF_CHANGED"),
            ("role-native","MANAGED_OBSERVE_START_PROOF_CHANGED"),
            ("closed-duplicates","MANAGED_TERMINAL_REQUIRED")):
            with self.subTest(problem=problem):
                case=self.new_case();self.diagnostic(case,"a");adapter=case.adapter
                old=adapter.managed_postflight
                def mutate(*args):
                    proof=old(*args)
                    if problem=="armed":adapter.native_hashes["armed"]=H("9")
                    elif problem=="mounted":adapter.native_hashes["mounted"]=H("9")
                    elif problem=="grant":
                        adapter.hashes["a","observe-start"]=H("9")
                        adapter.role_results["a"]["observeStartSha256"]=H("9")
                    elif problem=="role-native":adapter.role_results["b"]["nativeArmedProofSha256"]=H("9")
                    else:
                        proof=adapter.native_hashes["armed"]
                        adapter.native_hashes["closed"]=proof
                    return proof
                with patch.object(adapter,"managed_postflight",side_effect=mutate):
                    self.assert_managed_hold(case,reason,postflight=True)

    def test_diagnostic_timing_does_not_skip_harmless_preflight(self):
        self.diagnostic(self.case,"a","b")
        self.case.adapter.harmless_ok=False
        out=self.case.execute()
        self.assertEqual(out["status"],"BLOCKED_BEFORE_ATTEMPT")
        self.assertEqual(out["reason"],"ROLE_HARMLESS_PREFLIGHT_UNPROVEN")
        self.assertFalse(out["accepted"])
        self.assertFalse(out["taskAcceptanceVerified"])
        self.assertFalse(self.case.marker.exists())
        self.assertFalse(self.case.admission.run_dir.exists())
        self.assertNotIn("start-a",self.case.adapter.events)

    def test_pair_refusal_stops_only_own_handles_no_retry(self):
        self.case.adapter.unknown=True
        out=self.case.execute()
        self.assertEqual(out["status"],"HOLD_CONSUMED_UNKNOWN")
        self.assertEqual(self.case.adapter.stopped,["own-a","own-b"])
        self.assertFalse(out["retryAllowed"])
        self.assertNotIn("closed",self.case.adapter.events)


if __name__=="__main__":
    unittest.main()
