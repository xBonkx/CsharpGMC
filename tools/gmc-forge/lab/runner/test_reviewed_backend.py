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

    def test_pc2_pair_uses_only_exact_target_owner_and_pinned_snapshot(self):
        from test_role_recipe import managed_fixture
        for endpoint in ("tcp:192.168.101.13,1433","tcp:"+rr.managed.SERVER+",1433"):
            meta=managed_fixture(owner="pc2",endpoint=endpoint)
            rows=[dict(row,owner="pc2") for row in self.rows]
            snapshot=dict(self.snapshot,configuredOwner="pc2",claims=rows)
            self.assertEqual(b.verified_pair(meta,snapshot),H("e"))
            for changes in (dict(configuredOwner="pc1"),dict(repoSha="9"*40),
                            dict(snapshotVerified=False),dict(snapshotClaimCount=1),
                            dict(claims=[dict(rows[0],owner="pc1"),rows[1]]),
                            dict(claims=[dict(rows[0],repoSha="9"*40),rows[1]]),
                            dict(claims=[dict(rows[0],readMechanisms=[]),rows[1]]),
                            dict(snapshotClaimCount=3,claims=rows+[dict(rows[0],claimId="9"*32,
                                owner="pc1",writeMechanisms=[rr.managed.MECHANISM])])):
                with self.subTest(endpoint=endpoint,changes=changes),self.assertRaises(m.Refused):
                    b.verified_pair(meta,dict(snapshot,**changes))
            for change in (dict(clientMachine="OTHERHOST"),dict(endpoint="localhost"),
                           dict(databaseId=192),dict(databaseGuid="00000000-0000-0000-0000-000000000000"),
                           dict(profileSha256="broken")):
                with self.subTest(change=change),self.assertRaises(m.Refused):
                    b.verified_pair(dict(meta,target=dict(meta["target"],**change)),snapshot)
            with self.assertRaises(m.Refused):
                b.verified_pair(self.meta,snapshot)

    def test_local_client_host_and_independent_profile_bytes(self):
        from test_role_recipe import managed_fixture
        from hashlib import sha256
        with tempfile.TemporaryDirectory() as d:
            root=Path(d)
            pc1=root/"pc1-profile.json"
            pc2=root.joinpath(*b.MANAGED_PC2_PROFILE_PARTS)
            pc2.parent.mkdir(parents=True)
            raw=b'{"synthetic":"profile metadata only"}'
            pc1.write_bytes(raw)
            pc2.write_bytes(raw)
            for owner,profile in (("pc1",pc1),("pc2",pc2)):
                meta=managed_fixture(owner=owner)
                meta["target"]["profileSha256"]=sha256(raw).hexdigest()
                with patch.object(b.os,"name","nt"),patch.object(b.socket,"gethostname",
                        return_value=meta["target"]["clientMachine"].lower()):
                    self.assertEqual(b._local_target_owner(meta),owner)
                    with patch.object(b,"MANAGED_PC1_PROFILE",pc1),patch.object(b,"_known_local_appdata",return_value=root):
                        self.assertEqual(b._verify_profile_pin(meta),profile)
                        with self.assertRaisesRegex(m.Refused,"MANAGED_PROFILE_PIN_MISMATCH"):
                            b._verify_profile_pin(dict(meta,target=dict(meta["target"],profileSha256=H("9"))))
                other=rr.managed.SERVER if owner=="pc2" else rr.managed.PC2_CLIENT
                for host in (other,"FOREIGNHOST"):
                    with patch.object(b.os,"name","nt"),patch.object(b.socket,"gethostname",return_value=host), \
                         patch.object(b,"_known_local_appdata") as known, \
                         self.assertRaisesRegex(m.Refused,"MANAGED_CLIENT_MACHINE_MISMATCH"):
                        b._verify_profile_pin(meta)
                    known.assert_not_called()

    def test_pc2_known_folder_profile_ignores_environment_and_same_hash_alias(self):
        from test_role_recipe import managed_fixture
        from hashlib import sha256
        with tempfile.TemporaryDirectory() as d:
            known=Path(d)/"known"
            alternate=Path(d)/"alternate"
            canonical=known.joinpath(*b.MANAGED_PC2_PROFILE_PARTS)
            alias=alternate.joinpath(*b.MANAGED_PC2_PROFILE_PARTS)
            for path in (canonical,alias):
                path.parent.mkdir(parents=True)
                path.write_bytes(b"synthetic profile - identical bytes")
            meta=managed_fixture(owner="pc2")
            meta["target"]["profileSha256"]=sha256(canonical.read_bytes()).hexdigest()
            with patch.object(b.os,"name","nt"),patch.object(b.socket,"gethostname",return_value=rr.managed.PC2_CLIENT), \
                 patch.object(b,"_known_local_appdata",return_value=known), \
                 patch.dict(b.os.environ,{"LOCALAPPDATA":str(alternate)}):
                self.assertEqual(b._managed_profile_path(meta),canonical)
                self.assertEqual(b._verify_profile_pin(meta),canonical)
                canonical.unlink()
                with self.assertRaisesRegex(m.Refused,"MANAGED_PROFILE_PIN_MISMATCH"):
                    b._verify_profile_pin(meta)
                # Same reviewed SHA at an arbitrary alternate path is not a fallback.
                self.assertEqual(sha256(alias.read_bytes()).hexdigest(),meta["target"]["profileSha256"])

    def test_native_driver_binds_remote_endpoint_and_os_before_sql(self):
        # Build/inspect the fixed argument vector only. Never invoke PowerShell,
        # read a live profile, run native SQL or open WPF here.
        import base64
        from types import SimpleNamespace
        from test_role_recipe import managed_fixture
        backend=object.__new__(b.ReviewedBackend)
        backend.simulated=True
        backend.a=SimpleNamespace(repo=Path.cwd(),manifest=Path.cwd()/"manifest.json",
                                  manifest_sha=H("a"))
        backend.fixture=Path.cwd()
        backend.pins=SimpleNamespace(pwsh=Path.cwd()/"pwsh.exe",pwsh_sha=H("d"),warm_sha=H("e"),
                                     observer_sha=H("f"),runtime_sha=H("7"))
        backend.witness={}
        record=dict(purpose="checkpoint",role=None,attemptSha256=None)
        for owner in ("pc1","pc2"):
            meta=managed_fixture(owner=owner)
            known=Path.cwd()/"mock-known-folder"
            with patch.object(b.machine,"managed_metadata",return_value=meta), \
                 patch.object(rr,"digest",return_value=H("d")), \
                 patch.object(b,"_known_local_appdata",return_value=known):
                argv=backend._managed_argv(b.NATIVE_PS,Path.cwd()/"gate.json",record)
            source=base64.b64decode(argv[-1]).decode("utf-16le")
            encoded=source.split("FromBase64String('",1)[1].split("')",1)[0]
            args=json.loads(base64.b64decode(encoded))
            self.assertEqual(args["clientMachine"],meta["target"]["clientMachine"])
            self.assertEqual(args["profileHash"],meta["target"]["profileSha256"])
            self.assertEqual(args["endpoint"],meta["target"]["endpoint"])
            self.assertEqual(Path(args["profile"]),b.MANAGED_PC1_PROFILE if owner=="pc1" else
                             known.joinpath(*b.MANAGED_PC2_PROFILE_PARTS))
            self.assertLess(source.index("$clientMachine -cne $p.clientMachine"),
                            source.index("Read-ManagedJournalWindow @options"))
            self.assertLess(source.index("    CheckManagedProfile\n"),source.index("Read-ManagedJournalWindow @options"))
            # The role and native gate share the same exact path verifier.
            self.assertTrue(b.ROLE_PS.startswith(b.GATE_PS) and b.NATIVE_PS.startswith(b.GATE_PS))
            self.assertIn("GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)",b.GATE_PS)
            self.assertIn("[IO.FileAttributes]::ReparsePoint",b.GATE_PS)
            self.assertIn("CheckFile $profilePath $p.profileHash",b.GATE_PS)
            self.assertLess(source.index("Assert-ManagedConnection $builder"),
                            source.index("Read-ManagedJournalWindow @options"))
            self.assertLess(source.index("$builder.DataSource -cne $p.endpoint"),
                            source.index("Read-ManagedJournalWindow @options"))

    def test_pc2_native_pair_projection_checks_roster_principal_and_expected_pins(self):
        from types import SimpleNamespace
        from test_role_recipe import managed_fixture
        from test_managed_target_policy import shared_fixture
        meta=managed_fixture(owner="pc2")
        meta["roles"]["b"]["baseline"]=meta["roles"]["a"]["baseline"]
        backend=object.__new__(b.ReviewedBackend)
        backend.meta=meta
        backend.a=SimpleNamespace(approved_target_sha=meta["target"]["approvedTargetSha256"],recipe_pin_sha=H("1"))
        backend.native_hashes={"checkpoint":H("5")}
        backend.registry_before=shared_fixture(owner="pc2")[1]["registry"]
        backend.bound={}
        backend.witness={}
        roster=[]
        for i,role in enumerate(("a","b")):
            backend.witness[role]=dict(childPid=30+i,childStartUtcTicks=100+i)
            roster.append(dict(processId=30+i,processStartUtcTicks=100+i,principalSha256=meta["target"]["principalSha256"],
                               nativeSessions=[dict(sessionId=50+i,loginUtcTicks=120+i)]))
        cursor=dict(Journal=295,CT=295,TrackingBegin=0,JournalObject=1070626857)
        owner=dict(Complete=True,BusinessTableCount=40,ExecutionAllowed=False,CurrentPass=False,
            OwnerNamespaceProofSha256=H("a"),OwnerFingerprintSha256=H("6"),TargetRowsSha256=H("7"),CollateralSha256=H("8"))
        window=dict(cursor,Phase="mounted",Status="NATIVE_JOURNAL_OBSERVED",OwnerObservation=owner,
            Operations=[],PrefixCount=295,BaseCT=295,PriorJournalPrefixSha256=H("5"),
            ReadOnlyRoster=dict(cursor,Status="NATIVE_READONLY_SESSION_ROSTER_OBSERVED",Participants=roster))
        b.check_owner(meta,window,"mounted")
        proof=backend._pair_proof(window,"mounted",H("d"),H("5"))
        for row in proof["observed"].values():
            self.assertEqual(row["lease"]["owner"],"pc2")
            self.assertEqual(row["registry"]["authenticatedOwner"],"pc2")
            self.assertEqual(row["sharedCohort"]["authenticatedOwner"],"pc2")
            self.assertEqual({r["owner"] for r in row["sharedCohort"]["participants"]},{"pc2"})
        backend._match_pair(proof,False)
        import copy
        for changes in (dict(processId=99),dict(processStartUtcTicks=99),dict(principalSha256=H("0"))):
            bad=copy.deepcopy(window)
            bad["ReadOnlyRoster"]["Participants"][0].update(changes)
            with self.assertRaises(m.Refused):backend._pair_proof(bad,"mounted",H("d"),H("5"))
        for field,changes in (("lease",dict(owner="pc1")),("registry",dict(authenticatedOwner="pc1")),
                              ("build",dict(toolingSha="9"*40)),("target",dict(profileSha256=H("0")))):
            bad=copy.deepcopy(proof)
            bad["observed"]["a"][field].update(changes)
            with self.assertRaises(m.Refused):backend._match_pair(bad,False)
        for changes in (dict(Journal=296),dict(CT=296),dict(PriorJournalPrefixSha256=H("0"))):
            with self.assertRaises(m.Refused):b.check_window(meta,dict(window,**changes))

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


class PrivateDesktopWitnessTest(unittest.TestCase):
    def test_unique_exact_private_desktop_only(self):
        a="GmcIsolatedQa_"+"a"*32;bname="GmcIsolatedQa_"+"b"*32
        self.assertEqual(b._unique_private_window([a,bname],lambda x:x==bname),bname)
        for names,probe in (([a,bname],lambda _:False),([a,bname],lambda _:True),
                            ([a,a],lambda _:True),(["Default"],lambda _:True),
                            ([],lambda _:True),([f"GmcIsolatedQa_{i:032x}" for i in range(17)],lambda _:True)):
            with self.subTest(names=names),self.assertRaises(m.Refused):b._unique_private_window(names,probe)

    def test_native_membership_does_not_require_foreign_desktop_handle(self):
        # Actual system evidence: cross-process GetThreadDesktop(TID) returns
        # NULL/ACCESS_DENIED, while attached worker + native enumeration prove
        # exact desktop membership. This mock is only an offline regression.
        from types import SimpleNamespace
        from unittest.mock import Mock
        a="GmcIsolatedQa_"+"a"*32;bname="GmcIsolatedQa_"+"b"*32
        def run(*,pid=200,visible=True,interactive=False,member=True,wrong_name=False):
            names={11:"Default",12:bname if interactive else "Default",21:a,22:bname};current=[11]
            def thread_desktop(tid):return current[0] if tid==44 else 0  # foreign denied
            def name_info(handle,_,buffer,capacity,needed):
                buffer.value=names[handle];needed._obj.value=(len(buffer.value)+1)*2;return 1
            def enum_desktops(station,callback,data):
                return int(all(callback(n,0) for n in ("Default",a,bname)))
            def attach(handle):current[0]=handle;return 1
            def enum_windows(handle,callback,data):
                return int(callback(100 if handle==22 and member else 999,0))
            def window_pid(hwnd,out):out._obj.value=pid;return 77
            def window_class(hwnd,buf,capacity):buf.value="HwndWrapper[Forge]";return len(buf.value)
            user=SimpleNamespace(**{k:Mock(side_effect=v) for k,v in {
                "GetProcessWindowStation":lambda:1,"EnumDesktopsW":enum_desktops,
                "OpenDesktopW":lambda n,*_:21 if n==a else (21 if wrong_name else 22),
                "OpenInputDesktop":lambda *_:12,"CloseDesktop":lambda h:int(h!=current[0]),
                "SetThreadDesktop":attach,"EnumDesktopWindows":enum_windows,
                "GetWindowThreadProcessId":window_pid,"GetThreadDesktop":thread_desktop,
                "GetUserObjectInformationW":name_info,"GetClassNameW":window_class,
                "IsWindowVisible":lambda _:int(visible)}.items()})
            kernel=SimpleNamespace(GetCurrentThreadId=Mock(return_value=44))
            with patch.object(b.ctypes,"WinDLL",side_effect=lambda n,**_:user if n=="user32" else kernel,create=True), \
                 patch.object(b.ctypes,"WINFUNCTYPE",b.ctypes.CFUNCTYPE,create=True):
                try:return b._private_window_worker(100,200)
                finally:
                    self.assertTrue(all(c.args==(44,) for c in user.GetThreadDesktop.call_args_list))
                    self.assertEqual(current[0],11)
        self.assertEqual(run(),bname)
        for change in (dict(pid=201),dict(visible=False),dict(interactive=True),dict(member=False),dict(wrong_name=True)):
            with self.subTest(change=change),self.assertRaises(m.Refused):run(**change)

    def test_worker_is_fresh_and_propagates_refusal(self):
        import threading
        caller=threading.get_ident();observed=[];name="GmcIsolatedQa_"+"a"*32
        def probe(hwnd,pid):
            observed.append((threading.get_ident(),hwnd,pid));return name
        with patch.object(b,"_private_window_worker",side_effect=probe):
            self.assertEqual(b.isolated_window(100,200),name)
        self.assertEqual(observed[0][1:],(100,200));self.assertNotEqual(observed[0][0],caller)
        with patch.object(b,"_private_window_worker",side_effect=m.Refused("FOREIGN_WINDOW_HANDLE")):
            with self.assertRaises(m.Refused):b.isolated_window(100,200)
        with patch.object(b,"_private_window_worker") as probe:
            for hwnd,pid in ((0,200),(100,0),(True,200),(100,2**32)):
                with self.assertRaises(m.Refused):b.isolated_window(hwnd,pid)
            probe.assert_not_called()


class ReconciliationTest(unittest.TestCase):
    def setUp(self):
        from test_role_recipe import managed_fixture
        self.temp=tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.fixture=Path(self.temp.name).resolve()/("fixture-"+"1"*32)
        self.fixture.mkdir()
        self.run=self.fixture/("forge-run-"+"2"*32);self.run.mkdir()
        self.private=lambda *args,**kw:None
        self.meta=managed_fixture();self.meta["roles"]["b"]["baseline"]=self.meta["roles"]["a"]["baseline"]
        target=self.meta["target"]
        target["approvedTargetSha256"]=m.write_new(self.fixture/"approved-target.json",{"test":True})
        for role,row in self.meta["roles"].items():
            row["casePayload"]["sha256"]=m.write_new(self.fixture/row["casePayload"]["basename"],
                                                       rr.owner_payload(self.meta,role))
        self.manifest=m.write_new(self.fixture/rr.lab.MANIFEST,self.meta)
        baseline=self.meta["roles"]["a"]["baseline"]
        cursor=dict(Journal=baseline["journalCount"],CT=baseline["ctVersion"],TrackingBegin=baseline["trackingBegin"],
                    JournalObject=baseline["journalTableObjectId"])
        owner=dict(Status="NATIVE_READONLY_OWNER_OBSERVED",Complete=True,BusinessTableCount=40,
                   ExecutionAllowed=False,CurrentPass=False,
                   **{k[0].upper()+k[1:]:baseline[k] for k in ("ownerNamespaceProofSha256","ownerFingerprintSha256",
                       "targetRowsSha256","collateralSha256")})
        self.window=dict(cursor,Phase="checkpoint",Status="NATIVE_JOURNAL_OBSERVED",OwnerObservation=owner,
            ExecutionAllowed=False,CurrentPass=False,Operations=[],PrefixCount=cursor["Journal"],BaseCT=cursor["CT"],
            PriorJournalPrefixSha256=baseline["priorJournalPrefixSha256"],ReadOnlyRoster=dict(cursor,
                Status="NATIVE_READONLY_SESSION_ROSTER_OBSERVED",ExecutionAllowed=False,CurrentPass=False,Participants=[]))
        self.before=m.write_new(self.fixture/"native-checkpoint.json",self.window)
        now=datetime(2027,1,1,5,45,0,tzinfo=timezone.utc)
        self.claims=[self.meta["roles"][role]["runId"] for role in m.OPENING.roles]
        self.record=dict(case=m.OPENING.case,once=True,synthetic=False,roles=list(m.OPENING.roles),
            roleTargets=m.OPENING.targets(),repoSha=self.meta["productSha"],manifestSha256=self.manifest,
            identityGuidDeploymentEpoch=[target[k] for k in ("databaseGuid","deployment","epoch")],
            claims=self.claims,approvedTargetSha256=target["approvedTargetSha256"],runDirectoryName=self.run.name,
            liveCheckpointSha256=self.before,consumedAtUtc=now.isoformat())
        self.attempt=m.write_new(self.fixture/rr.ATTEMPT_NAME,self.record)
        self.leases=H("f")
        for i,role in enumerate(m.OPENING.roles):
            row=self.meta["roles"][role]
            base=self.fixture/row["casePayload"]["basename"]
            env=dict(runId=row["runId"],role=role,casePayloadSha256=row["casePayload"]["sha256"],
                     childPid=100+i,childStartUtcTicks=1000+i,childNonce=str(i+4)*32)
            ready=dict(env,schema="gmc-forge.managed-readonly-ready.v1",status="READY_NO_SQL",
                executableSha256=self.meta["executableSha256"],assemblySha256=self.meta["assemblySha256"],
                createdAtUtc=(now+m.timedelta(seconds=1)).isoformat(),deadlineUtc=(now+m.timedelta(seconds=90)).isoformat())
            ready_sha=m.write_new(base.with_name(base.name+".ready.json"),ready)
            token=str(i+6)*32
            gate=dict(protocol=b.PROTOCOL,purpose="role",gateToken=token,case=m.OPENING.case,role=role,
                repoSha=self.meta["toolingSha"],manifestSha256=self.manifest,attemptSha256=self.attempt)
            gate_sha=m.write_new(self.fixture/f"role-{role}-gate.json",gate)
            admit=dict(env,schema="gmc-forge.managed-readonly-admit.v1",status="ADMITTED",readySha256=ready_sha,
                manifestSha256=self.manifest,attemptSha256=self.attempt,gateSha256=gate_sha,
                gateTokenSha256=b.hashlib.sha256(token.encode("ascii")).hexdigest(),hostPid=102+i,
                hostStartUtcTicks=1002+i,leaseProofSha256=self.leases,nativeBeforeSha256=self.before,
                deadlineUtc=(now+m.timedelta(seconds=92)).isoformat())
            m.write_new(base.with_name(base.name+".admit.json"),admit)
            (self.run/f"role-{role}.log").write_text(b.RECONCILIATION_LOG+"\n",encoding="utf-8")
        events=[("ATTEMPT_CONSUMED",None),("ROLE_START_REQUESTED","a"),("ROLE_STARTED","a"),
                ("ROLE_START_REQUESTED","b"),("ROLE_STARTED","b"),("HOLD_CONSUMED_NO_RETRY",None)]
        (self.run/"state.jsonl").write_text("".join(json.dumps(dict(state=event,utc=(now+m.timedelta(seconds=i)).isoformat(),
            **({"role":role} if role else {})))+"\n" for i,(event,role) in enumerate(events)),encoding="utf-8")
        m.write_new(self.fixture/"run-attempt.json",dict(OuterAttemptSha256=self.attempt,ManifestSha256=self.manifest,
            RepoSha=self.meta["toolingSha"],Roles=list(m.OPENING.roles),Case=m.OPENING.case,RoleTargets=m.OPENING.targets()))
        self.closed_name="reconcile-closed-20270101-054810437.json"
        self.closed=dict(schema="gmc-forge.managed-readonly-reconciliation.v1",
            purpose="independent closed after consumed unknown; not runner terminal or acceptance",
            attemptSha256=self.attempt,fixtureManifestSha256=self.manifest,claims=self.claims,oldOwningProcessesExited=True,
            writes=0,exactClosed=True,nativeWindow=dict(self.window,Phase="closed"))
        closed_sha=m.write_new(self.fixture/self.closed_name,self.closed)
        self.approval=dict(schemaVersion=1,authorizationKind=b.RECONCILIATION_KIND,reviewId="root-fixture-review",
            attemptSha256=self.attempt,manifestSha256=self.manifest,closedProofFile=self.closed_name,
            closedProofSha256=closed_sha,historicalRegistrySnapshotSha256=H("d"),historicalLeaseScopeSha256=self.leases,
            historicalRegistryObservedUtc="2027-01-01T05:49:45+00:00",productSha=self.meta["productSha"],
            toolingSha=self.meta["toolingSha"],claims=self.claims)
        m.write_new(self.fixture/b.RECONCILIATION_APPROVAL,self.approval)

    def history(self):
        return b._reconciliation_history(self.fixture,self.private)

    def test_exact_distinct_receipt_remains_historical_under_new_pin(self):
        run,meta,bindings,processes,observed=self.history()
        self.assertEqual((run,meta,processes),(self.run,self.meta,[(100,1000),(102,1002),(101,1001),(103,1003)]))
        receipt=dict(schema="gmc-forge.managed-readonly-reconciliation-receipt.v1",status="RECONCILED_NO_WRITE",
            case=m.OPENING.case,accepted=False,taskAcceptanceVerified=False,synthetic=False,retryAllowed=False,
            bindings=bindings,reviewRegistryRepoSha="9"*40,reviewRegistrySnapshotSha256=H("e"),
            recordedUtc="2027-01-01T05:50:00+00:00")
        path=run/b.RECONCILIATION_NAME
        m.write_new(path,receipt)
        self.assertEqual(b._read_reconciliation_receipt(self.fixture,self.private),receipt)
        self.assertFalse((run/"terminal-evidence-summary.json").exists())
        self.assertEqual(rr.digest(self.fixture/rr.ATTEMPT_NAME),self.attempt)
        with self.assertRaises(FileExistsError):m.write_new(path,receipt)
        path.write_bytes(m.record_bytes(dict(receipt,accepted=True)))
        with self.assertRaises(m.Refused):b._read_reconciliation_receipt(self.fixture,self.private)

    def test_native_or_role_or_approval_drift_never_reconciles(self):
        import copy
        proof=self.fixture/self.closed_name;approval=self.fixture/b.RECONCILIATION_APPROVAL
        for changes in (dict(writes=1),dict(oldOwningProcessesExited=False),dict(exactClosed=False),
                        dict(attemptSha256=H("0")),dict(claims=self.claims[:1]),
                        dict(nativeWindow=dict(self.closed["nativeWindow"],Operations=[{}])),
                        dict(nativeWindow=dict(self.closed["nativeWindow"],OwnerObservation=dict(
                            self.window["OwnerObservation"],CollateralSha256=H("9"))))):
            bad=dict(self.closed,**changes);proof.write_bytes(m.record_bytes(bad))
            approval.write_bytes(m.record_bytes(dict(self.approval,closedProofSha256=rr.digest(proof))))
            with self.subTest(changes=changes),self.assertRaises((m.Refused,rr.managed.Refused)):
                self.history()
        proof.write_bytes(m.record_bytes(self.closed));approval.write_bytes(m.record_bytes(self.approval))
        self.history()
        late=self.fixture/"owner-a.json.mounted.json";late.write_text("{}")
        with self.assertRaises(m.Refused):self.history()
        late.unlink()
        log=self.run/"role-a.log";log.write_text("OTHER_HOLD\n")
        with self.assertRaises(m.Refused):self.history()

    def test_retained_pair_refusal_is_exact_reviewed_attempt_not_full_snapshot(self):
        approval=self.fixture/b.RECONCILIATION_APPROVAL
        old=dict(self.approval)
        new={k:v for k,v in old.items() if k not in ("historicalRegistrySnapshotSha256","historicalRegistryObservedUtc")}
        new.update(schemaVersion=2,historicalEvidenceKind=b.RECONCILIATION_RETAINED_KIND,
            reviewedUtc=old["historicalRegistryObservedUtc"],retainedAdmitSha256={
                role:rr.digest(self.fixture/(self.meta["roles"][role]["casePayload"]["basename"]+".admit.json"))
                for role in m.OPENING.roles})
        for role in m.OPENING.roles:
            (self.run/f"role-{role}.log").write_bytes(b"MANAGED_READONLY_HOLD InvalidCastException\r\n")
        approval.write_bytes(m.record_bytes(new))
        # Real exception binding is intentionally not an arbitrary approval opt-in.
        with self.assertRaises(m.Refused):self.history()
        fixture_pin={k:new[k] for k in b.RECONCILIATION_RETAINED_CAST if k!="roleLogSha256"}
        fixture_pin["roleLogSha256"]=rr.digest(self.run/"role-a.log")
        with patch.object(b,"RECONCILIATION_RETAINED_CAST",fixture_pin):
            run,_,bindings,_,_=self.history()
            self.assertEqual(bindings["historicalEvidenceKind"],"retained_admitted_pair_only")
            self.assertEqual(bindings["retainedAdmitSha256"],new["retainedAdmitSha256"])
            self.assertNotIn("historicalRegistrySnapshotSha256",bindings)
            receipt=dict(schema="gmc-forge.managed-readonly-reconciliation-receipt.v1",status="RECONCILED_NO_WRITE",
                case=m.OPENING.case,accepted=False,taskAcceptanceVerified=False,synthetic=False,retryAllowed=False,
                bindings=bindings,reviewRegistryRepoSha="9"*40,reviewRegistrySnapshotSha256=H("e"),
                recordedUtc="2027-01-01T05:50:00+00:00")
            m.write_new(run/b.RECONCILIATION_NAME,receipt)
            self.assertEqual(b._read_reconciliation_receipt(self.fixture,self.private),receipt)
            for change in (dict(historicalRegistrySnapshotSha256=H("0")),dict(attemptSha256=H("0")),
                           dict(historicalLeaseScopeSha256=H("0")),dict(retainedAdmitSha256=dict(a=H("0"),b=H("1")))):
                approval.write_bytes(m.record_bytes(dict(new,**change)))
                with self.subTest(change=change),self.assertRaises((m.Refused,rr.managed.Refused)):self.history()
            approval.write_bytes(m.record_bytes(new))
            (self.run/"role-b.log").write_bytes(b"MANAGED_READONLY_HOLD InvalidCastException\n")
            with self.assertRaises(m.Refused):self.history()
        # The old v1 approval must not become an alternative broad cast path.
        approval.write_bytes(m.record_bytes(old))
        with self.assertRaises(m.Refused):self.history()

    def test_exact_mounted_before_observe_reconciliation_is_distinct(self):
        approval=self.fixture/b.RECONCILIATION_APPROVAL
        new=dict(self.approval,schemaVersion=3,historicalEvidenceKind=b.RECONCILIATION_MOUNTED_KIND,
                 retainedAdmitSha256={},retainedMountedSha256={})
        observed="2027-01-01T05:48:10.4367932Z"  # filename recorded one ms later
        closed=dict(self.closed,observedAtUtc=observed)
        proof=self.fixture/self.closed_name;proof.write_bytes(m.record_bytes(closed))
        new["closedProofSha256"]=rr.digest(proof)
        roles={}
        for i,role in enumerate(m.OPENING.roles):
            base=self.fixture/self.meta["roles"][role]["casePayload"]["basename"]
            ready=json.loads(base.with_name(base.name+".ready.json").read_bytes())
            admit_sha=rr.digest(base.with_name(base.name+".admit.json"));new["retainedAdmitSha256"][role]=admit_sha
            baseline=self.meta["roles"][role]["baseline"]
            checkpoint={k:baseline[k] for k in ("ctVersion","trackingBegin","journalTableObjectId","complete")}
            mounted=dict({k:ready[k] for k in ("runId","role","casePayloadSha256","childPid","childStartUtcTicks","childNonce")},
                schema="gmc-forge.managed-readonly-mounted.v1",status="MOUNTED",admitSha256=admit_sha,
                checkpoint=dict(checkpoint,epoch=self.meta["target"]["epoch"]),runtimeSessionId=str(i+4)*32,
                windowHandle=800+i,createdAtUtc="2027-01-01T05:45:03+00:00")
            mounted_path=base.with_name(base.name+".mounted.json");roles[role]=(mounted_path,mounted)
            new["retainedMountedSha256"][role]=m.write_new(mounted_path,mounted)
            (self.fixture/f"profile-{role}").mkdir();(self.run/f"role-{role}.log").write_bytes(b"")
        approval.write_bytes(m.record_bytes(new))
        # Generic mounted unknown remains unreconciled; no caller opt-in.
        with self.assertRaises(m.Refused):self.history()
        fixture_pin={k:new[k] for k in b.RECONCILIATION_MOUNTED_EXACT}
        with patch.object(b,"RECONCILIATION_MOUNTED_EXACT",fixture_pin), \
             patch.object(b,"RECONCILIATION_MOUNTED_CLOSED_OBSERVED",observed):
            run,_,bindings,_,_=self.history()
            self.assertEqual(bindings["historicalEvidenceKind"],"mounted_before_observe")
            self.assertEqual(bindings["retainedMountedSha256"],new["retainedMountedSha256"])
            self.assertEqual(bindings["historicalRegistrySnapshotSha256"],new["historicalRegistrySnapshotSha256"])
            receipt=dict(schema="gmc-forge.managed-readonly-reconciliation-receipt.v1",status="RECONCILED_NO_WRITE",
                case=m.OPENING.case,accepted=False,taskAcceptanceVerified=False,synthetic=False,retryAllowed=False,
                bindings=bindings,reviewRegistryRepoSha="9"*40,reviewRegistrySnapshotSha256=H("e"),
                recordedUtc="2027-01-01T05:50:00+00:00")
            m.write_new(run/b.RECONCILIATION_NAME,receipt)
            self.assertEqual(b._read_reconciliation_receipt(self.fixture,self.private),receipt)
            for k in ("native-mounted.json","owner-a.json.observe.json","owner-b.json.observed.json","owner-b.json.close.json"):
                late=self.fixture/k;late.write_bytes(b"{}")
                with self.subTest(late=k),self.assertRaises(m.Refused):self.history()
                late.unlink()
            path,mounted=roles["a"];path.write_bytes(m.record_bytes(dict(mounted,windowHandle=999)))
            with self.assertRaises(m.Refused):self.history()
            path.write_bytes(m.record_bytes(mounted));(self.run/"role-b.log").write_bytes(b"unexpected")
            with self.assertRaises(m.Refused):self.history()
            (self.run/"role-b.log").write_bytes(b"")
            # Even exact pinned proof/approval must be temporally consistent.
            for bad in ("2027-01-01T05:44:59Z","2027-01-01T05:48:12Z","2027-01-01T05:49:46Z"):
                proof.write_bytes(m.record_bytes(dict(closed,observedAtUtc=bad)))
                digest=rr.digest(proof);approval.write_bytes(m.record_bytes(dict(new,closedProofSha256=digest)))
                with patch.object(b,"RECONCILIATION_MOUNTED_EXACT",dict(fixture_pin,closedProofSha256=digest)), \
                     patch.object(b,"RECONCILIATION_MOUNTED_CLOSED_OBSERVED",bad):
                    with self.subTest(observedAtUtc=bad),self.assertRaises(m.Refused):self.history()
            proof.write_bytes(m.record_bytes(closed));approval.write_bytes(m.record_bytes(new))
            for k in ("historicalRegistrySnapshotSha256","historicalLeaseScopeSha256","closedProofSha256"):
                approval.write_bytes(m.record_bytes(dict(new,**{k:H("0")})))
                with self.subTest(key=k),self.assertRaises(m.Refused):self.history()
        # Existing v1 refusal cannot reconcile a mounted child, regardless of log.
        approval.write_bytes(m.record_bytes(self.approval))
        with self.assertRaises((m.Refused,rr.managed.Refused)):self.history()

    def test_pc2_reconciliation_snapshot_refuses_foreign_registry_or_target_claim(self):
        from test_role_recipe import managed_fixture
        meta=managed_fixture(owner="pc2")
        current="9"*40
        snapshot=dict(status="VERIFIED_INTERNAL_SNAPSHOT",claimsComplete=True,snapshotVerified=True,
            configuredOwner="pc2",repoSha=current,snapshotClaimCount=0,claims=[],snapshotDigest=H("e"))
        self.assertEqual(b._reconciliation_snapshot(meta,snapshot,current),H("e"))
        for bad in (dict(snapshot,configuredOwner="pc1"),dict(snapshot,repoSha="8"*40),
                    dict(snapshot,snapshotClaimCount=1,claims=[dict(claimId="9"*32,
                        readMechanisms=[],writeMechanisms=[rr.managed.MECHANISM])])):
            with self.assertRaises(m.Refused):b._reconciliation_snapshot(meta,bad,current)

    def test_current_authenticated_scope_refuses_foreign_target(self):
        current="9"*40
        snapshot=dict(status="VERIFIED_INTERNAL_SNAPSHOT",claimsComplete=True,snapshotVerified=True,
            configuredOwner="pc1",repoSha=current,snapshotClaimCount=0,claims=[],snapshotDigest=H("e"))
        self.assertEqual(b._reconciliation_snapshot(self.meta,snapshot,current),H("e"))
        for bad in (dict(snapshot,claimsComplete=False),dict(snapshot,configuredOwner="pc2"),
                    dict(snapshot,snapshotClaimCount=1,claims=[dict(claimId="9"*32,readMechanisms=[],
                        writeMechanisms=[rr.managed.MECHANISM])])):
            with self.assertRaises(m.Refused):b._reconciliation_snapshot(self.meta,bad,current)


if __name__=="__main__":
    unittest.main()
