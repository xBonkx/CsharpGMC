"""Synthetic gate-aware fixed backend, no real Popen, WPF, SQL or deployment."""
from dataclasses import replace
from datetime import datetime, timezone, timedelta
import json
import hashlib
import base64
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
        armed_window=dict(window,Phase="armed",ExecutionAllowed=False,CurrentPass=False,
            ReadOnlyRoster=dict(window["ReadOnlyRoster"],ExecutionAllowed=False,CurrentPass=False,Role="App.Checks"))
        armed=backend._pair_proof(armed_window,"armed",H("d"),H("5"))
        self.assertEqual(set(armed),{"window","snapshotDigest","armedCohort"})
        backend._match_armed_pair(armed)
        for changes in (dict(ExecutionAllowed=True),dict(CurrentPass=True),dict(Role="StockWindow")):
            bad=copy.deepcopy(armed)
            bad["window"]["ReadOnlyRoster"].update(changes)
            with self.assertRaises(m.Refused):backend._match_armed_pair(bad)
        backend._match_armed_continuity(proof,False)
        # Native roster may evolve with actual selection, not the owner/PID
        # identity. Existing mounted -> terminal roster equality stays intact.
        evolved=copy.deepcopy(proof)
        evolved["observed"]["a"]["sharedCohort"]["participants"][0]["nativeSessions"][0]["sessionId"]+=10
        backend._match_armed_continuity(evolved,False)
        evolved["observed"]["a"]["sharedCohort"]["participants"][0]["processStartUtcTicks"]+=1
        with self.assertRaises(m.Refused):backend._match_armed_continuity(evolved,False)
        for changes in (dict(observed={}),dict(runtimeSessionId="a"*32),dict(terminal={})):
            with self.assertRaises(m.Refused):backend._match_armed_pair(dict(armed,**changes))
        for changes in (dict(authenticatedOwner="pc1"),dict(noTargetWriter=False),dict(complete=False),dict(registryProofSha256=H("9"))):
            bad=dict(armed,armedCohort=dict(armed["armedCohort"],**changes))
            with self.assertRaises(m.Refused):backend._match_armed_pair(bad)
        for changes in (dict(Journal=296),dict(CT=296),dict(PriorJournalPrefixSha256=H("0")),dict(Operations=[1])):
            with self.assertRaises(m.Refused):backend._pair_proof(dict(armed_window,**changes),"armed",H("d"),H("5"))
        with self.assertRaises(m.Refused):
            backend._pair_proof(dict(armed_window,OwnerObservation=dict(owner,BusinessTableCount=39)),"armed",H("d"),H("5"))
        for changes in (dict(processId=99),dict(processStartUtcTicks=99),dict(principalSha256=H("0"))):
            bad=copy.deepcopy(window)
            bad["ReadOnlyRoster"]["Participants"][0].update(changes)
            with self.assertRaises(m.Refused):backend._pair_proof(bad,"mounted",H("d"),H("5"))
            with self.assertRaises(m.Refused):backend._pair_proof(dict(bad,Phase="armed"),"armed",H("d"),H("5"))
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
        ready=dict(schema="gmc-forge.managed-readonly-ready.v2",runId=row["runId"],role="a",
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
                           dict(deadlineUtc=backend.started.isoformat()),dict(casePayloadSha256=H("9")),
                           dict(schema="gmc-forge.managed-readonly-ready.v1")):
                path.write_bytes(m.record_bytes(dict(ready,**change)))
                with self.assertRaises(ValueError):
                    backend._receive(h,"ready",b.time.monotonic()+1)


    def test_v2_armed_exact_signal_and_mounted_start_binding(self):
        from types import SimpleNamespace
        backend=object.__new__(b.ReviewedBackend)
        backend.simulated=True
        backend.meta=self.meta
        backend.started=m.time_utc()-timedelta(seconds=5)
        backend.hashes,backend.expires,backend.witness={},{},{}
        backend.armed_windows,backend.windows,backend.desktops={},{},{}
        backend.grant_issued,backend.grant_deadlines={},{}
        h=m.OwnHandle("a","token")
        child=SimpleNamespace(process=SimpleNamespace(poll=lambda:None))
        backend.children={h.token:(SimpleNamespace(role="a"),child)}
        backend._verify_process=lambda handle:self.assertEqual(handle,h)
        row=self.meta["roles"]["a"]
        w=dict(runId=row["runId"],role="a",casePayloadSha256=row["casePayload"]["sha256"],
               childPid=151,childStartUtcTicks=155,childNonce="b"*32)
        backend.witness["a"]=w
        backend.hashes["a","admit"]=H("a")
        backend.hashes["a","observe-start"]=H("c")
        for phase in ("admit","observe-start"):
            backend.grant_issued["a",phase]=m.time_utc()-timedelta(seconds=2)
            backend.grant_deadlines["a",phase]=m.time_utc()+timedelta(seconds=60)
        checkpoint={k:row["baseline"][k] for k in ("ctVersion","trackingBegin","journalTableObjectId","complete")}
        checkpoint["epoch"]=self.meta["target"]["epoch"]
        armed=dict(w,schema="gmc-forge.managed-readonly-armed.v2",status="ARMED",
            createdAtUtc=m.time_utc().isoformat(),admitSha256=H("a"),checkpoint=checkpoint,
            documentId=row["baseline"]["owner"]["documentIds"][0],objectId=row["baseline"]["owner"]["objectId"],windowHandle=987)
        with tempfile.TemporaryDirectory() as d:
            backend.fixture=Path(d)
            path=backend._signal("a","armed")
            m.write_new(path,armed)
            backend._receive(h,"armed",b.time.monotonic()+1)
            self.assertEqual(backend.armed_windows,{"a":987})
            self.assertEqual(backend.windows,{})
            for change in (dict(runtimeSessionId="a"*32),dict(admitSha256=H("9")),dict(objectId=999),
                           dict(documentId=999),dict(childPid=152),dict(childNonce="f"*32),
                           dict(schema="gmc-forge.managed-readonly-armed.v1"),
                           dict(checkpoint=dict(checkpoint,ctVersion=999)),
                           dict(createdAtUtc=(backend.grant_issued["a","admit"]-timedelta(seconds=1)).isoformat())):
                path.write_bytes(m.record_bytes(dict(armed,**change)))
                with self.assertRaises(ValueError):backend._receive(h,"armed",b.time.monotonic()+1)
            path.write_bytes(m.record_bytes(armed))
            backend._receive(h,"armed",b.time.monotonic()+1)
            mounted=dict(w,schema="gmc-forge.managed-readonly-mounted.v2",status="MOUNTED",
                         createdAtUtc=m.time_utc().isoformat(),admitSha256=H("a"),checkpoint=checkpoint,
                         runtimeSessionId="d"*32,windowHandle=987,observeStartSha256=H("c"))
            path=backend._signal("a","mounted")
            m.write_new(path,mounted)
            backend._receive(h,"mounted",b.time.monotonic()+1)
            self.assertEqual(backend.windows,{"a":(987,"d"*32)})
            for change in (dict(windowHandle=988),dict(observeStartSha256=H("9")),
                           dict(schema="gmc-forge.managed-readonly-mounted.v1")):
                path.write_bytes(m.record_bytes(dict(mounted,**change)))
                with self.assertRaises(ValueError):backend._receive(h,"mounted",b.time.monotonic()+1)

    def test_v2_start_grant_rechecks_entire_armed_chain_before_any_publish(self):
        from types import SimpleNamespace
        backend=object.__new__(b.ReviewedBackend)
        backend.simulated=True
        backend.meta=self.meta
        backend.policy=b.OPENING
        backend.lease_pin=H("e")
        backend.armed_snapshot=H("d")
        backend._snapshot=lambda:backend.armed_snapshot
        backend._verify_process=lambda handle:None
        backend.armed_windows={"a":987,"b":988}
        backend.desktops={"a":"private-a","b":"private-b"}
        backend.grant_issued,backend.grant_deadlines,backend.admit_hosts={},{},{}
        backend.expires,backend.gate_hashes,backend.witness,backend.hashes,backend.native_hashes={},{},{},{},{}
        handles=tuple(m.OwnHandle(role,role) for role in b.OPENING.roles)
        backend.children={}
        with tempfile.TemporaryDirectory() as d:
            backend.fixture=Path(d)
            backend.a=SimpleNamespace(run_dir=backend.fixture/"forge-run-test")
            backend.marker_sha=m.write_new(backend.fixture/rr.ATTEMPT_NAME,{"once":True})
            for phase in ("checkpoint","armed"):
                backend.native_hashes[phase]=m.write_new(backend.fixture/f"native-{phase}.json",{"phase":phase})
            for i,h in enumerate(handles):
                role=h.role
                row=self.meta["roles"][role]
                backend.witness[role]=dict(runId=row["runId"],role=role,childPid=100+i,
                    childStartUtcTicks=200+i,childNonce=str(i+1)*32,casePayloadSha256=row["casePayload"]["sha256"])
                host=SimpleNamespace(pid=300+i)
                backend.children[h.token]=(SimpleNamespace(role=role),SimpleNamespace(process=host))
                backend.admit_hosts[role]=(host.pid,host.pid+100)
                backend.grant_deadlines[role,"admit"]=m.time_utc()+timedelta(seconds=90)
                backend.gate_hashes[role]=m.write_new(backend._gate_path("role",role),{"gateToken":str(i)})
                for phase in ("ready","admit","armed"):
                    backend.hashes[role,phase]=m.write_new(backend._signal(role,phase),{"role":role,"phase":phase})
            with patch.object(b,"host_start_ticks",side_effect=lambda host:host.pid+100):
                with self.assertRaises(m.Refused):backend._publish(handles[:1],"observe-start")
                backend.armed_windows["b"]=987
                with self.assertRaises(m.Refused):backend._publish(handles,"observe-start")
                backend.armed_windows["b"]=988
                backend._snapshot=lambda:H("9")
                with self.assertRaises(m.Refused):backend._publish(handles,"observe-start")
                backend._snapshot=lambda:backend.armed_snapshot
                # A defect in the second role must not release the first.
                for path in (backend._signal("b","armed"),backend._signal("b","admit"),
                             backend._gate_path("role","b"),backend.fixture/"native-armed.json"):
                    old=path.read_bytes()
                    path.write_bytes(b"tamper")
                    with self.assertRaises(m.Refused):backend._publish(handles,"observe-start")
                    self.assertTrue(all(not backend._signal(h.role,"observe-start").exists() for h in handles))
                    path.write_bytes(old)
                backend.grant_deadlines["b","admit"]=m.time_utc()-timedelta(seconds=1)
                with self.assertRaises(m.Refused):backend._publish(handles,"observe-start")
                self.assertTrue(all(not backend._signal(h.role,"observe-start").exists() for h in handles))
                backend.grant_deadlines["b","admit"]=m.time_utc()+timedelta(seconds=90)
                backend._publish(handles,"observe-start")
            for h in handles:
                role=h.role
                path=backend._signal(role,"observe-start")
                value=json.loads(path.read_bytes())
                want=dict(backend.witness[role],schema="gmc-forge.managed-readonly-observe-start.v2",status="OBSERVE_START",
                          deadlineUtc=value["deadlineUtc"],armedSha256=backend.hashes[role,"armed"],
                          nativeArmedProofSha256=backend.native_hashes["armed"],leaseProofSha256=backend.lease_pin,
                          registrySnapshotSha256=backend.armed_snapshot)
                self.assertEqual(value,want)
                self.assertEqual(hashlib.sha256(path.read_bytes()).hexdigest(),backend.hashes[role,"observe-start"])



@unittest.skipUnless(b.os.name=="nt","Windows creation-time security descriptors")
class PrivateManagedOutputTest(unittest.TestCase):
    def setUp(self):
        from types import SimpleNamespace
        self.temp=tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root=Path(self.temp.name).resolve()
        self.fixture=self.root/"fixture"
        self.repo=self.root/"repo"
        self.repo.mkdir()
        self.client=b.forge_client()
        _,self.pairing=self.client.installed()
        b._create_private_directory(self.fixture,self.pairing)
        self.verify=self.client.private_verifier(self.fixture,self.repo,self.pairing)
        self.verify(self.fixture,directory=True)
        self.a=SimpleNamespace(run_dir=self.fixture/("forge-run-"+"a"*32),approval_sha=H("a"))
        self.backend=object.__new__(b.ReviewedBackend)
        self.backend.policy=b.OPENING
        self.backend.simulated=False
        self.backend.a=self.a
        self.backend.fixture=self.fixture
        self.backend._private_pairing=self.pairing
        self.backend.private=self.verify
        # Test only private file creation on disposable synthetic paths; never
        # invoke a backend constructor or execute any admission/SQL/WPF route.
        self.enterContext(patch.object(m,"LIVE_ADMISSIONS",[self.a]))
        self.enterContext(patch.object(m,"LIVE_ADAPTER_FACTORIES",{self.a.approval_sha:None}))

    def test_lab_private_directory_creator_refuses_existing_or_missing_owner(self):
        target=self.fixture/"new-private"
        b._create_private_directory(target,self.pairing)
        self.verify(target,directory=True)
        before=self.client.windows_sddl(target)
        with self.assertRaises((FileExistsError,OSError)):
            b._create_private_directory(target,self.pairing)
        self.assertEqual(self.client.windows_sddl(target),before)
        with patch.object(self.pairing,"current_user_sid",return_value=None):
            with self.assertRaises(m.Refused):
                b._create_private_directory(self.fixture/"must-not-exist",self.pairing)
        self.assertFalse((self.fixture/"must-not-exist").exists())

    def test_exact_record_state_and_run_directories_are_private_at_creation(self):
        marker=self.fixture/rr.ATTEMPT_NAME
        value={"test":"private ownership"}
        digest=self.backend.write_private_record(marker,value)
        self.assertEqual(digest,rr.digest(marker))
        self.verify(marker)
        self.backend.create_private_run_directory(self.a.run_dir)
        for role in b.OPENING.roles:
            trace=self.a.run_dir/f"trace-{role}"
            self.backend.create_private_run_directory(trace)
            self.verify(trace,directory=True)
            record=self.a.run_dir/f"role-{role}-start.json"
            self.backend.write_private_record(record,{"role":role})
            self.verify(record)
        state=self.a.run_dir/"state.jsonl"
        with self.backend.open_private_state(state) as stream:
            self.verify(state)
            m.log_event(stream,"ATTEMPT_CONSUMED")
        self.assertEqual(json.loads(state.read_bytes())["state"],"ATTEMPT_CONSUMED")
        self.verify(state)
        summary=self.a.run_dir/"terminal-evidence-summary.json"
        self.backend.write_private_record(summary,{"syntheticTest":True})
        self.verify(summary)
        original=marker.read_bytes(),self.client.windows_sddl(marker)
        with self.assertRaises((m.Refused,OSError)):self.backend.write_private_record(marker,{"modified":True})
        self.assertEqual((marker.read_bytes(),self.client.windows_sddl(marker)),original)
        with self.assertRaises((m.Refused,OSError)):self.backend.create_private_run_directory(self.a.run_dir)
        with self.assertRaises((m.Refused,OSError)):self.backend.open_private_state(state)
        for invalid in (self.fixture/"unreviewed.json",self.root/"elsewhere.json",self.repo/"blocked.json"):
            with self.assertRaises(m.Refused):self.backend.write_private_record(invalid,value)
            self.assertFalse(invalid.exists())
        self.backend.simulated=True
        with self.assertRaises(m.Refused):self.backend.write_private_record(marker,value)

    def test_new_verification_refusal_retains_marker_without_repair(self):
        marker=self.fixture/rr.ATTEMPT_NAME
        def private(path,directory=False):
            if path==marker:raise m.Refused("TEST_PRIVACY_REFUSED")
            self.verify(path,directory)
        self.backend.private=private
        with self.assertRaisesRegex(m.Refused,"TEST_PRIVACY_REFUSED"):
            self.backend.write_private_record(marker,{"test":True})
        # The exclusive creation succeeded. Never delete or rewrite the
        # consumed marker, even if a subsequent verifier refuses.
        self.assertTrue(marker.exists())
        self.assertEqual(marker.read_bytes(),b"")
        self.verify(marker)
        before=self.client.windows_sddl(marker)
        self.backend.private=self.verify
        with self.assertRaises((m.Refused,OSError)):self.backend.write_private_record(marker,{"test":False})
        self.assertEqual(marker.read_bytes(),b"")
        self.assertEqual(self.client.windows_sddl(marker),before)

    def test_private_atomic_gate_no_overwrite_and_stale_temp_refused(self):
        gate=self.fixture/"role-a-gate.json"
        value={"gate":"test"}
        digest=self.backend._publish_private_record(gate,value)
        self.verify(gate)
        self.assertEqual(digest,rr.digest(gate))
        self.assertFalse(gate.with_suffix(".tmp").exists())
        before=gate.read_bytes(),self.client.windows_sddl(gate)
        with self.assertRaises((m.Refused,OSError)):self.backend._publish_private_record(gate,{"gate":"bad"})
        self.assertEqual((gate.read_bytes(),self.client.windows_sddl(gate)),before)
        other=self.fixture/"role-b-gate.json"
        temporary=other.with_suffix(".tmp")
        b._write_private_record(temporary,value,self.pairing,self.verify)
        before=temporary.read_bytes(),self.client.windows_sddl(temporary)
        with self.assertRaises((m.Refused,OSError)):self.backend._publish_private_record(other,{"gate":"bad"})
        self.assertFalse(other.exists())
        self.assertEqual((temporary.read_bytes(),self.client.windows_sddl(temporary)),before)

    def _check_powershell_creation(self,shell,name):
        import subprocess
        import base64
        path=self.fixture/(name+".log")
        arg=base64.b64encode(str(path).encode("utf-8")).decode("ascii")
        source=b.PRIVATE_OUTPUT_PS+r"""
$ErrorActionPreference='Stop'
$path=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('ARG'))
try {
    $stream=New-ManagedPrivateOutput $path
    try {
        $raw=[Text.Encoding]::ASCII.GetBytes('synthetic-only')
        $stream.Write($raw,0,$raw.Length)
        $stream.Flush($true)
    } finally {$stream.Dispose()}
} catch {exit 17}
""".replace("ARG",arg)
        argv=[str(shell),"-NoProfile","-NonInteractive","-EncodedCommand",base64.b64encode(source.encode("utf-16le")).decode("ascii")]
        result=subprocess.run(argv,capture_output=True,timeout=30,check=False)
        self.assertEqual(result.returncode,0,result.stderr.decode("utf-8","replace"))
        self.verify(path)
        self.assertEqual(path.read_bytes(),b"synthetic-only")
        before=path.read_bytes(),self.client.windows_sddl(path)
        self.assertEqual(subprocess.run(argv,capture_output=True,timeout=30).returncode,17)
        self.assertEqual((path.read_bytes(),self.client.windows_sddl(path)),before)
        if name=="winps":
            # The pinned launcher uses ordinary cmd redirection to our
            # already private exclusive-created log; no launcher/app here.
            _,cmd=rr.system_binaries()
            # cmd's /s /c grammar is not the CRT argv quoting grammar.
            # Supply the exact command line like the pinned launcher does.
            result=subprocess.run(f'"{cmd}" /d /s /c "echo private-log > "{path}""',
                                  executable=str(cmd),capture_output=True,timeout=30)
            self.assertEqual(result.returncode,0,result.stderr.decode("utf-8","replace"))
            self.assertEqual(path.read_bytes().strip(),b"private-log")
            self.verify(path)
            self.assertEqual(self.client.windows_sddl(path),before[1])

    def test_winps_role_output_create_new_keeps_private_owner_on_redirect(self):
        shell,_=rr.system_binaries()
        self._check_powershell_creation(shell,"winps")

    def test_pwsh_native_output_create_new_has_exact_private_owner(self):
        import shutil
        shell=shutil.which("pwsh.exe")
        if not shell:self.skipTest("pwsh is unavailable")
        self._check_powershell_creation(Path(shell),"pwsh")

    def test_harmless_owner_proof_is_exclusive_private_and_bound_to_role_gate(self):
        gate=self.backend._gate_path("harmless","a")
        digest=self.backend._publish_private_record(gate,{"gate":"a"})
        probe=self.backend._harmless_probe("a")
        with self.assertRaises((ValueError,OSError)):self.backend._verify_harmless_owner_probe("a")
        with b._new_private_stream(probe,self.pairing,self.verify) as stream:
            stream.write(digest.encode("ascii"))
        self.assertEqual(self.backend._verify_harmless_owner_probe("a"),b.hashlib.sha256(digest.encode("ascii")).hexdigest())
        with self.assertRaises((m.Refused,OSError)):b._new_private_stream(probe,self.pairing,self.verify)
        other=self.backend._gate_path("harmless","b")
        self.backend._publish_private_record(other,{"gate":"b"})
        wrong=self.backend._harmless_probe("b")
        with b._new_private_stream(wrong,self.pairing,self.verify) as stream:
            stream.write(digest.encode("ascii"))
        with self.assertRaisesRegex(m.Refused,"HARMLESS_OWNER_PROOF_GATE_MISMATCH"):
            self.backend._verify_harmless_owner_probe("b")
        actual_verify=self.backend.private
        def private(path,directory=False):
            if path==probe:raise m.Refused("OWNER_PROBE_ACL_MISMATCH")
            actual_verify(path,directory)
        self.backend.private=private
        with self.assertRaisesRegex(m.Refused,"OWNER_PROBE_ACL_MISMATCH"):
            self.backend._verify_harmless_owner_probe("a")

    def test_both_fixed_scripts_use_creation_time_owner_before_output(self):
        self.assertLess(b.ROLE_PS.index("New-ManagedPrivateOutput $p.privateProbe"),b.ROLE_PS.index("& $p.launcher"))
        self.assertTrue(b.ROLE_PS.startswith(b.PRIVATE_OUTPUT_PS))
        self.assertTrue(b.NATIVE_PS.startswith(b.PRIVATE_OUTPUT_PS))
        self.assertLess(b.ROLE_PS.index("New-ManagedPrivateOutput $p.log"),b.ROLE_PS.index("& $p.launcher"))
        self.assertIn("$out=New-ManagedPrivateOutput $p.output",b.NATIVE_PS)
        self.assertNotIn("Set-Acl",b.ROLE_PS+b.NATIVE_PS)
        self.assertNotIn("[IO.File]::Open($p.output",b.NATIVE_PS)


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


class PreAdmitReconciliationTest(unittest.TestCase):
    """Synthetic exact-case proof only: no SQL, Windows process launch or receipt writer."""
    def setUp(self):
        from test_role_recipe import managed_fixture
        from dataclasses import replace
        from unittest.mock import patch
        self.temp=tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.fixture=Path(self.temp.name).resolve()/"pair-reviewed-test"
        self.fixture.mkdir()
        self.run=self.fixture/("forge-run-"+"6"*32);self.run.mkdir()
        self.dirs=(self.run.name,self.run.name+"/trace-a",self.run.name+"/trace-b")
        for d in self.dirs[1:]: (self.fixture/d).mkdir()
        self.files=[];self.proofs=[]
        self.private=lambda *_args,**_kw:None
        self.legacy=lambda *_args,**_kw:None
        def hist(name,data,legacy=True):
            path=self.fixture/name
            raw=data if isinstance(data,bytes) else m.record_bytes(data)
            path.write_bytes(raw)
            sha=hashlib.sha256(raw).hexdigest()
            self.files.append((name,sha,legacy))
            return sha
        def ext(key,data):
            name="review-"+key+".json";path=self.fixture.parent/name
            sha=m.write_new(path,data);self.proofs.append((key,name,sha));return sha
        self.meta=managed_fixture(owner="pc2")
        self.meta["productSha"]=self.meta["toolingSha"]
        self.meta["roles"]["b"]["baseline"]=self.meta["roles"]["a"]["baseline"]
        target=self.meta["target"]
        target["approvedTargetSha256"]=hist("approved-target.json",{"test":True},False)
        reviewed=hist("admission-approval.json",{"test":True},False)
        for role,row in self.meta["roles"].items():
            row["casePayload"]["sha256"]=hist(row["casePayload"]["basename"],rr.owner_payload(self.meta,role),False)
        manifest=hist(rr.lab.MANIFEST,self.meta,False)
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
        before=hist("native-checkpoint.json",self.window)
        now=datetime(2027,1,2,2,1,27,tzinfo=timezone.utc)
        self.claims=[self.meta["roles"][role]["runId"] for role in m.OPENING.roles]
        ident=[target[k] for k in ("databaseGuid","deployment","epoch")]
        self.record=dict(case=m.OPENING.case,once=True,synthetic=False,roles=list(m.OPENING.roles),
            roleTargets=m.OPENING.targets(),repoSha=self.meta["productSha"],manifestSha256=manifest,
            identityGuidDeploymentEpoch=ident,claims=self.claims,approvedTargetSha256=target["approvedTargetSha256"],
            reviewedApprovalSha256=reviewed,runDirectoryName=self.run.name,liveCheckpointSha256=before,
            consumedAtUtc=now.isoformat())
        marker=hist(rr.ATTEMPT_NAME,self.record)
        hist("run-attempt.json",dict(OuterAttemptSha256=marker,ManifestSha256=manifest,RepoSha=self.meta["toolingSha"],
            Roles=list(m.OPENING.roles),Case=m.OPENING.case,RoleTargets=m.OPENING.targets(),
            DatabaseGuid=ident[0],DeploymentId=ident[1],Epoch=ident[2]))
        steps=[("ATTEMPT_CONSUMED",None),("ROLE_START_REQUESTED","a"),("ROLE_STARTED","a"),
               ("ROLE_START_REQUESTED","b"),("ROLE_STARTED","b"),("HOLD_CONSUMED_NO_RETRY",None)]
        hist(self.run.name+"/state.jsonl",b"".join(m.record_bytes(dict(state=step,utc=(now+timedelta(seconds=i)).isoformat(),
            **({"role":role} if role else {}))) for i,(step,role) in enumerate(steps)))
        for role in m.OPENING.roles:
            row=self.meta["roles"][role]
            hist(self.run.name+f"/role-{role}-start.json",dict(role=role,attemptSha256=marker))
            hist(self.run.name+f"/role-{role}.log",b"")
            hist(f"role-{role}-gate.json",dict(protocol=b.PROTOCOL,purpose="role",gateToken="4"*32,
                case=m.OPENING.case,role=role,repoSha=self.meta["toolingSha"],manifestSha256=manifest,attemptSha256=marker))
        a=self.meta["roles"]["a"]
        ready=dict(schema="gmc-forge.managed-readonly-ready.v1",runId=a["runId"],role="a",
            casePayloadSha256=a["casePayload"]["sha256"],childPid=12345,childStartUtcTicks=99,childNonce="9"*32,
            status="READY_NO_SQL",executableSha256=self.meta["executableSha256"],assemblySha256=self.meta["assemblySha256"],
            createdAtUtc=(now+timedelta(seconds=4)).isoformat(),deadlineUtc=(now+timedelta(seconds=94)).isoformat())
        hist("owner-a.json.ready.json",ready)
        self.closed=dict(self.window,Phase="closed")
        closed=ext("closed",self.closed)
        self.snapshot_utc=(now+timedelta(seconds=10)).isoformat()
        claims=[]
        for role in m.OPENING.roles:
            row=self.meta["roles"][role];doc=row["baseline"]["owner"]["documentIds"][0]
            claims.append(dict(id=row["taskId"],claimId=row["runId"],repoSha=self.meta["toolingSha"],domain="acceptance",
                owner="pc2",scopeConfirmed=True,writeMechanisms=[],readMechanisms=[rr.managed.MECHANISM,f"qa-testhome-193-doc{doc}"]))
        self.snapshot=dict(status="VERIFIED_INTERNAL_SNAPSHOT",claimsComplete=True,snapshotVerified=True,
            configuredOwner="pc2",repoSha=self.meta["toolingSha"],snapshotClaimCount=2,claims=claims,
            snapshotDigest=H("f"),currentPass=False,executionAllowed=False)
        historical=ext("snapshot",dict(consumedMarkerSha256=marker,independentClosedSha256=closed,
            observedAtUtc=self.snapshot_utc,snapshot=self.snapshot))
        self.process_utc=(now+timedelta(seconds=20)).isoformat()
        self.process=dict(schema="gmc-forge.pc2-closed-process-inventory.v1",observedAtUtc=self.process_utc,
            clientMachine="WIN-03810OJ4GLM",fixture=str(self.fixture),knownAProcessId=12345,knownAStartUtcTicks=99,
            knownAProcessStillPresent=False,knownAIdentityExited=True,historicalProcessIdentityComplete=False,
            appCheckProcessCount=0,consumedOwnedRunnerProcessCount=0,unreadableCandidateShellCount=0,
            observerAncestorCount=4,currentNoLocalClients=True,noSqlOrWpfStarted=True)
        inventory=ext("process",self.process)
        self.approval_utc=(now+timedelta(seconds=30)).isoformat()
        self.approval=dict(schema=b.PRE_ADMIT_APPROVAL_SCHEMA,fixtureName=self.fixture.name,runName=self.run.name,
            reviewId="synthetic-review",markerSha256=marker,manifestSha256=manifest,historicalRepoSha=self.meta["toolingSha"],
            nativeBeforeSha256=before,independentNativeClosedSha256=closed,historicalRegistryArtifactSha256=historical,
            historicalRegistrySnapshotSha256=self.snapshot["snapshotDigest"],observedCurrentProcessInventorySha256=inventory,
            historicalProcessIdentityComplete=False,knownAIdentityExited=True,nativeNoWrite=True,accepted=False,
            taskAcceptanceVerified=False,synthetic=False,retryAllowed=False,userApprovalScope="test-only",
            userApprovalUtc=self.approval_utc)
        ext("approval",self.approval)
        self.case=replace(b.PRE_ADMIT_CASE,fixture=self.fixture,run_name=self.run.name,
            repo_sha=self.meta["toolingSha"],claims=tuple(self.claims),files=tuple(self.files),dirs=self.dirs,
            proof_files=tuple(self.proofs),snapshot_digest=self.snapshot["snapshotDigest"],snapshot_utc=self.snapshot_utc,
            process_utc=self.process_utc,approval_utc=self.approval_utc,approval_scope="test-only",review_id="synthetic-review")
        self.patch=patch.object(b,"PRE_ADMIT_CASE",self.case);self.patch.start();self.addCleanup(self.patch.stop)

    def history(self):
        return b._reconciliation_history(self.fixture,self.private,self.legacy)

    def test_exact_pre_admit_receipt_is_not_acceptance_or_retry(self):
        run,meta,bindings,processes,observed=self.history()
        self.assertEqual(processes,[(12345,99)])
        self.assertFalse(bindings["historicalProcessIdentityComplete"])
        self.assertEqual(bindings["unknownHistoricalIdentities"],["a-host","b-host","b-child"])
        self.assertEqual(bindings["historicalRegistryObservationPhase"],"after_hold_before_release")
        self.assertNotIn("historicalLeaseScopeSha256",bindings)
        self.assertTrue(bindings["nativeNoWrite"])
        self.assertEqual(run,self.run)
        receipt=dict(schema="gmc-forge.managed-readonly-reconciliation-receipt.v1",status="RECONCILED_NO_WRITE",
            case=m.OPENING.case,accepted=False,taskAcceptanceVerified=False,synthetic=False,retryAllowed=False,
            bindings=bindings,reviewRegistryRepoSha="9"*40,reviewRegistrySnapshotSha256=H("8"),recordedUtc=self.approval_utc)
        path=run/b.RECONCILIATION_NAME
        with self.assertRaisesRegex(m.Refused,"PREVIOUS_ATTEMPT_UNRESOLVED"):
            b._validate_pre_admit_ledger_receipt(self.case,{"new-role"},self.private,self.legacy)
        visits=[]
        def priv(candidate,directory=False):
            visits.append(("private",candidate,directory))
            self.assertEqual(candidate,path);self.assertFalse(directory)
        def legacy(candidate,directory=False):
            visits.append(("historical-parent",candidate,directory))
            self.assertEqual(candidate,run);self.assertTrue(directory)
        receipt_private=b._pre_admit_receipt_private(self.case,path,priv,legacy)
        class Pairing:
            def create_private_file(self,where):
                import os
                return os.open(where,os.O_WRONLY|os.O_CREAT|os.O_EXCL,0o600)
        # Simulated creation path: historical ACL only for this exact parent,
        # ordinary private verification for the new receipt on its own handle.
        b._write_private_record(path,receipt,Pairing(),receipt_private)
        self.assertEqual(visits,[("historical-parent",run,True),("private",path,False),("private",path,False)])
        with self.assertRaises(m.Refused):receipt_private(self.fixture,directory=True)
        with self.assertRaises(m.Refused):receipt_private(run/"other.json")
        with self.assertRaises(m.Refused):b._pre_admit_receipt_private(self.case,run/"other.json",priv,legacy)
        self.assertEqual(b._read_reconciliation_receipt(self.fixture,self.private,self.legacy),receipt)
        self.assertEqual(b._validate_pre_admit_ledger_receipt(self.case,{"new-role"},self.private,self.legacy),receipt)
        with self.assertRaisesRegex(m.Refused,"CLAIM_ALREADY_CONSUMED"):
            b._validate_pre_admit_ledger_receipt(self.case,{self.claims[0]},self.private,self.legacy)
        for key in ("accepted","taskAcceptanceVerified","retryAllowed","synthetic"):
            path.write_bytes(m.record_bytes(dict(receipt,**{key:True})))
            with self.subTest(key=key),self.assertRaises(m.Refused):
                b._read_reconciliation_receipt(self.fixture,self.private,self.legacy)
        path.write_bytes(m.record_bytes(receipt))
        with self.assertRaises(FileExistsError):m.write_new(path,receipt)
        self.assertFalse((run/"terminal-evidence-summary.json").exists())

    def test_historical_exact_path_and_artifacts(self):
        for name,_,_ in self.files:
            path=self.fixture/name;old=path.read_bytes()
            path.write_bytes(old+b" ")
            with self.subTest(name=name),self.assertRaises(m.Refused):self.history()
            path.write_bytes(old)
        for key,name,_ in self.proofs:
            path=self.fixture.parent/name;old=path.read_bytes();path.write_bytes(old+b" ")
            with self.subTest(key=key),self.assertRaises(m.Refused):self.history()
            path.write_bytes(old)
        for name in ("owner-b.json.ready.json","owner-a.json.admit.json","owner-b.json.admit.json",
                     "owner-a.json.mounted.json","owner-b.json.observe.json","owner-a.json.observed.json",
                     "owner-b.json.close.json","native-mounted.json","native-closed.json",
                     "owner-b.json.ready.tmp",self.run.name+"/terminal-evidence-summary.json"):
            path=self.fixture/name;path.write_bytes(b"{}")
            with self.subTest(name=name),self.assertRaises(m.Refused):self.history()
            path.unlink()
        (self.fixture/"profile-b").mkdir()
        with self.assertRaises(m.Refused):self.history()
        (self.fixture/"profile-b").rmdir()
        with self.assertRaises(m.Refused):b._pre_admit_path(self.fixture.parent/"other"/self.fixture.name)
        with self.assertRaises(m.Refused):b._reconciliation_history(self.fixture,self.private)
        self.history()

    def test_closed_window_and_inventory_semantics_not_just_pins(self):
        # Even a test-only re-pin cannot turn nonzero operations or foreign
        # sessions, a changed owner, or falsely complete identity into proof.
        from dataclasses import replace
        from unittest.mock import patch
        for key,changes in (("closed",dict(Operations=[{}])),("closed",dict(ReadOnlyRoster=dict(
               self.closed["ReadOnlyRoster"],Participants=[{}]))),
               ("closed",dict(OwnerObservation=dict(self.closed["OwnerObservation"],BusinessTableCount=39))),
               ("process",dict(historicalProcessIdentityComplete=True)),
               ("process",dict(consumedOwnedRunnerProcessCount=1)),
               ("process",dict(unreadableCandidateShellCount=1))):
            path,_=self.case.proof(key);old=path.read_bytes()
            value=dict(b._pre_admit_json(old),**changes)
            raw=m.record_bytes(value);path.write_bytes(raw);pin=hashlib.sha256(raw).hexdigest()
            with patch.object(b,"PRE_ADMIT_CASE",replace(self.case,proof_files=tuple(
                (k,n,pin if k==key else h) for k,n,h in self.case.proof_files))):
                with self.subTest(changes=changes),self.assertRaises(m.Refused):self.history()
            path.write_bytes(old)

    def test_historical_admin_acl_exact_and_current_process_scope(self):
        sid="S-1-5-21-1-2-3-4"
        file=f"O:BAD:(A;ID;FA;;;{sid})(A;ID;FA;;;SY)"
        directory=f"O:BAD:(A;OICIID;FA;;;{sid})(A;OICIID;FA;;;SY)"
        self.assertTrue(b._pre_admit_legacy_acl(file,sid,False))
        self.assertTrue(b._pre_admit_legacy_acl(directory,sid,True))
        for bad in (file.replace("O:BA","O:"+sid),file.replace("D:","D:AI"),file.replace("FA","FR"),
                    file+"(A;ID;FA;;;WD)",file.replace(sid,"S-1-5-21-8-7-6-5"),directory):
            self.assertFalse(b._pre_admit_legacy_acl(bad,sid,False))
        current="9"*40
        snap=dict(status="VERIFIED_INTERNAL_SNAPSHOT",claimsComplete=True,snapshotVerified=True,
            configuredOwner="pc2",repoSha=current,snapshotClaimCount=0,claims=[],snapshotDigest=H("e"))
        self.assertEqual(b._pre_admit_current_snapshot(self.meta,snap,current),H("e"))
        for bad in (dict(snap,claimsComplete=False),dict(snap,configuredOwner="pc1"),
                    dict(snap,snapshotClaimCount=1,claims=[dict(claimId="9"*32,readMechanisms=[],
                        writeMechanisms=[rr.managed.MECHANISM])])):
            with self.assertRaises(m.Refused):b._pre_admit_current_snapshot(self.meta,bad,current)
        self.assertTrue(b._pre_admit_process_rows_clear(self.case,[dict(Name="cmd.exe",ProcessId=15,CommandLine="cmd /c echo ok")]))
        encoded=base64.b64encode(str(self.fixture).encode("utf-16-le")).decode()
        for bad in (dict(Name="GmcSmeta.App.Checks.exe",ProcessId=15,CommandLine=""),
                    dict(Name="powershell.exe",ProcessId=15,CommandLine=None),
                    dict(Name="cmd.exe",ProcessId=15,CommandLine=str(self.fixture)),
                    dict(Name="powershell.exe",ProcessId=15,CommandLine="powershell -EncodedCommand "+encoded),
                    dict(Name="powershell.exe",ProcessId=15,CommandLine="powershell -EncodedCommand !!!")):
            with self.assertRaises(m.Refused):b._pre_admit_process_rows_clear(self.case,[bad])



class ObservedCloseReconciliationTest(unittest.TestCase):
    """Only fabricated local records; no historical write, SQL or live launch."""
    def setUp(self):
        from test_role_recipe import managed_fixture
        self.temp=tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.fixture=Path(self.temp.name).resolve()/("fixture-"+"e"*32)
        self.fixture.mkdir()
        self.run=self.fixture/("forge-run-"+"f"*32);self.run.mkdir()
        (self.fixture/"preflight").mkdir()
        self.files=[];self.dirs=((self.run.name,False),("preflight",True))
        self.private=lambda *_args,**_kwargs:None
        self.legacy=lambda *_args,**_kwargs:None
        def hist(name,data,legacy=False):
            raw=data if isinstance(data,bytes) else m.record_bytes(data)
            (self.fixture/name).write_bytes(raw)
            sha=hashlib.sha256(raw).hexdigest();self.files.append((name,sha,legacy))
            return sha
        self.hist=hist
        self.meta=managed_fixture(owner="pc2")
        self.meta["productSha"]=self.meta["toolingSha"]
        self.meta["roles"]["b"]["baseline"]=self.meta["roles"]["a"]["baseline"]
        target=self.meta["target"];target["approvedTargetSha256"]=hist("approved-target.json",{"test":True})
        review_sha=hist("admission-approval.json",{"syntheticTest":True})
        for role,row in self.meta["roles"].items():
            row["casePayload"]["sha256"]=hist(row["casePayload"]["basename"],rr.owner_payload(self.meta,role))
        manifest=hist(rr.lab.MANIFEST,self.meta)
        baseline=self.meta["roles"]["a"]["baseline"]
        cursor=dict(Journal=baseline["journalCount"],CT=baseline["ctVersion"],TrackingBegin=baseline["trackingBegin"],
                    JournalObject=baseline["journalTableObjectId"])
        owner=dict(Status="NATIVE_READONLY_OWNER_OBSERVED",Complete=True,BusinessTableCount=40,
            ExecutionAllowed=False,CurrentPass=False,
            **{k[0].upper()+k[1:]:baseline[k] for k in ("ownerNamespaceProofSha256","ownerFingerprintSha256","targetRowsSha256","collateralSha256")})
        roster=dict(cursor,Status="NATIVE_READONLY_SESSION_ROSTER_OBSERVED",CurrentPass=False,ExecutionAllowed=False,Participants=[])
        self.window=dict(cursor,Status="NATIVE_JOURNAL_OBSERVED",OwnerObservation=owner,
            Phase="checkpoint",ExecutionAllowed=False,CurrentPass=False,MinValidCT=0,BaseCT=cursor["CT"],
            PrefixCount=cursor["Journal"],PriorJournalPrefixSha256=baseline["priorJournalPrefixSha256"],Operations=[],ReadOnlyRoster=roster)
        before=hist("native-checkpoint.json",self.window)
        native_roster=dict(roster,Role="App.Checks",ServerLoginTimeZone="Vladivostok Standard Time",
            ServerLoginTimeZoneSource="SQL_CURRENT_TIMEZONE_ID",ServerUtcOffsetMinutes=600,Participants=[
                dict(processId=100+i,processStartUtcTicks=1000+i,principalSha256=H("a"),
                     nativeSessions=[dict(sessionId=80+i,loginUtcTicks=2000+i)]) for i in range(2)])
        mounted_native=hist("native-mounted.json",dict(self.window,Phase="mounted",ReadOnlyRoster=native_roster))
        observed_native=hist("native-observed.json",dict(self.window,Phase="observed",ReadOnlyRoster=native_roster))
        closed=hist(b.OBSERVED_CLOSE_PROOF,dict(self.window,Phase="closed"))
        self.claims=[row["runId"] for row in self.meta["roles"].values()]
        ident=[target[k] for k in ("databaseGuid","deployment","epoch")]
        now=datetime(2027,1,1,5,45,0,tzinfo=timezone.utc)
        self.stamp=lambda n:(now+timedelta(seconds=n)).isoformat()
        repo_sha=self.meta["toolingSha"]
        preflight=hist("preflight/preflight-result.json",{"test":True},True)
        marker=hist(rr.ATTEMPT_NAME,dict(approvedTargetSha256=target["approvedTargetSha256"],
            case=m.OPENING.case,claims=self.claims,consumedAtUtc=self.stamp(0),exactWrapperSha256=H("1"),
            harmlessRoleProofs=dict(a=H("2"),b=H("3")),identityGuidDeploymentEpoch=ident,
            liveCheckpointSha256=before,manifestSha256=manifest,nativeOracleSha256=H("4"),once=True,
            preflightResultSha256=preflight,recipePinSha256=H("5"),repoSha=repo_sha,reviewedApprovalSha256=review_sha,
            roleTargets=m.OPENING.targets(),roles=list(m.OPENING.roles),runDirectoryName=self.run.name,
            synthetic=False,terminalOracleSha256=H("6")))
        hist("run-attempt.json",dict(Case=m.OPENING.case,DatabaseGuid=ident[0],DeploymentId=ident[1],Epoch=ident[2],
            ManifestSha256=manifest,OuterAttemptSha256=marker,PreflightSha256=preflight,RepoSha=repo_sha,
            RoleTargets=m.OPENING.targets(),Roles=list(m.OPENING.roles)))
        events=[("ATTEMPT_CONSUMED",None),("ROLE_START_REQUESTED","a"),("ROLE_STARTED","a"),
                ("ROLE_START_REQUESTED","b"),("ROLE_STARTED","b"),("BOTH_OWNED_WPF_CLIENTS_OBSERVED",None),("HOLD_CONSUMED_NO_RETRY",None)]
        hist(self.run.name+"/state.jsonl",b"".join(m.record_bytes(dict(state=step,utc=self.stamp(seconds),
            **({"role":role} if role else {}))) for (step,role),seconds in zip(events,(1,2,3,4,5,20,21))))
        self.coordinator=dict(status="HOLD_CONSUMED_UNKNOWN",accepted=False,attemptConsumed=True,wpfProcessesStarted=2,
            executionAllowed=False,synthetic=False,retryAllowed=False,attemptConsumedByThisRun=True,
            simulatedRoleStarts=0,reason="MANAGED_ROLE_EXIT_UNPROVEN",retainEvidence=True)
        hist("coordinator-one-shot.log",self.coordinator,True)
        lease=H("f");processes=[];claims=[]
        checkpoint=dict({k:baseline[k] for k in ("ctVersion","trackingBegin","journalTableObjectId","complete")},epoch=target["epoch"])
        report=("MANAGED_READONLY_REPORT_BEGIN\nMATERIALS_CASCADE_WITNESS first_visible=0 current_pass=false\n"
                "COST_OPENING_READONLY mode=materials same_packet=True provider_failed=0 provider_unfinished=0 provider_complete=True exact_tiles=True clean=True\nMANAGED_READONLY_REPORT_END\n").encode()
        for i,role in enumerate(m.OPENING.roles):
            row=self.meta["roles"][role];base=row["casePayload"]["basename"]
            env=dict(runId=row["runId"],role=role,casePayloadSha256=row["casePayload"]["sha256"],childPid=100+i,
                     childStartUtcTicks=1000+i,childNonce=str(i+4)*32)
            def signal(key,**values):
                return hist(base+"."+key+".json",dict(env,schema=f"gmc-forge.managed-readonly-{key}.v1",**values))
            ready=signal("ready",status="READY_NO_SQL",executableSha256=self.meta["executableSha256"],
                assemblySha256=self.meta["assemblySha256"],createdAtUtc=self.stamp(6),deadlineUtc=self.stamp(90))
            token=str(i+6)*32
            gate=hist(f"role-{role}-gate.json",dict(protocol=b.PROTOCOL,purpose="role",gateToken=token,
                case=m.OPENING.case,role=role,repoSha=repo_sha,manifestSha256=manifest,attemptSha256=marker))
            admit=signal("admit",status="ADMITTED",readySha256=ready,manifestSha256=manifest,attemptSha256=marker,
                gateSha256=gate,gateTokenSha256=hashlib.sha256(token.encode()).hexdigest(),hostPid=102+i,
                hostStartUtcTicks=998+i,leaseProofSha256=lease,nativeBeforeSha256=before,deadlineUtc=self.stamp(92))
            mounted=signal("mounted",status="MOUNTED",admitSha256=admit,checkpoint=checkpoint,
                runtimeSessionId=str(i+8)*32,windowHandle=500+i,createdAtUtc=self.stamp(8))
            observe=signal("observe",status="OBSERVE",mountedSha256=mounted,nativeMountedProofSha256=mounted_native,
                deadlineUtc=self.stamp(300))
            observed=signal("observed",status="NOT_WITNESSED_TIMING",observeSha256=observe,
                reportSha256=b.opening_report(report.decode()),criteria=dict.fromkeys(b.OBSERVED_CLOSE_CRITERIA.split(),False),
                createdAtUtc=self.stamp(12))
            signal("close",status="TERMINAL_OK",observedSha256=observed,terminalProofSha256=observed_native,
                leaseProofSha256=lease,deadlineUtc=self.stamp(100))
            hist(self.run.name+f"/role-{role}-start.json",dict(role=role,attemptSha256=marker))
            hist(self.run.name+f"/role-{role}.log",report)
            processes.extend([dict(role=role,kind="child",pid=100+i,startUtcTicks=1000+i,exitedOrReused=True),
                              dict(role=role,kind="host",pid=102+i,startUtcTicks=998+i,exitedOrReused=True)])
            claims.append(dict(id=row["taskId"],claimId=row["runId"],repoSha=repo_sha,domain="acceptance",
                owner="pc2",scopeConfirmed=True,writeMechanisms=[],readMechanisms=[rr.managed.MECHANISM,
                    f"qa-testhome-193-doc{row['baseline']['owner']['documentIds'][0]}"]))
        snap=dict(status="VERIFIED_INTERNAL_SNAPSHOT",claimsComplete=True,snapshotVerified=True,configuredOwner="pc2",
            repoSha=repo_sha,snapshotClaimCount=2,claims=claims,snapshotDigest=H("d"),currentPass=False,executionAllowed=False)
        hist(b.OBSERVED_CLOSE_SNAPSHOT,dict(acceptanceVerified=False,attemptSha256=marker,closedSha256=closed,
            observedUtc=self.stamp(30),processes=processes,productSha=repo_sha,status="NO_WRITE_OBSERVED",snapshot=snap,
            purpose="Independent observed-close diagnostic; not runner terminal, reconciliation receipt or task acceptance"))
        self.case=replace(b.OBSERVED_CLOSE_CASE,fixture=self.fixture,run_name=self.run.name,repo_sha=repo_sha,
            claims=tuple(self.claims),files=tuple(self.files),dirs=self.dirs,
            inventory_sha=m.canonical_digest(dict(files=self.files,dirs=self.dirs)),snapshot_digest=snap["snapshotDigest"],
            snapshot_utc=self.stamp(30),review_id="review-test",approval_scope="synthetic test only",approval_sha=None)
        self.patcher=patch.object(b,"OBSERVED_CLOSE_CASE",self.case);self.patcher.start();self.addCleanup(self.patcher.stop)
        # Pure read-only binding review, independent of any approval. The
        # exact historical entry point still refuses a receipt until separately pinned.
        _,_,captured,_,_=b._observed_close_evidence(self.case,self.private,self.legacy)
        with self.assertRaisesRegex(m.Refused,"OBSERVED_CLOSE_EXPLICIT_APPROVAL_REQUIRED"):
            self.history()
        self.approval=dict(schema=b.OBSERVED_CLOSE_APPROVAL_SCHEMA,fixtureName=self.fixture.name,runName=self.run.name,
            reviewId=self.case.review_id,bindingsSha256=m.canonical_digest(captured),attemptSha256=marker,manifestSha256=manifest,
            historicalRegistryArtifactSha256=self.case.pin(b.OBSERVED_CLOSE_SNAPSHOT),
            independentNativeClosedSha256=closed,historicalRoleExitVerified=False,historicalNoWrite=True,accepted=False,
            taskAcceptanceVerified=False,synthetic=False,retryAllowed=False,userApprovalScope=self.case.approval_scope,
            userApprovalUtc=self.stamp(40))
        self.approval_path=self.fixture/b.RECONCILIATION_APPROVAL
        approval_sha=m.write_new(self.approval_path,self.approval)
        self.case=replace(self.case,approval_sha=approval_sha)
        self.approval_patch=patch.object(b,"OBSERVED_CLOSE_CASE",self.case);self.approval_patch.start()
        self.addCleanup(self.approval_patch.stop)

    def history(self):
        return b._reconciliation_history(self.fixture,self.private,self.legacy)

    def test_exact_historical_observed_close_receipt_not_acceptance(self):
        run,meta,bindings,processes,approved=self.history()
        self.assertEqual((run,meta,processes),(self.run,self.meta,[(100,1000),(102,998),(101,1001),(103,999)]))
        self.assertFalse(bindings["historicalRoleExitVerified"])
        self.assertTrue(bindings["nativeNoWrite"])
        self.assertNotEqual(bindings["historicalLeaseScopeSha256"],bindings["historicalRegistrySnapshotSha256"])
        self.assertEqual({v["observedStatus"] for v in bindings["roles"].values()},{"NOT_WITNESSED_TIMING"})
        self.assertEqual({v["closeStatus"] for v in bindings["roles"].values()},{"TERMINAL_OK"})
        receipt=dict(schema="gmc-forge.managed-readonly-reconciliation-receipt.v1",status="RECONCILED_NO_WRITE",
            case=m.OPENING.case,accepted=False,taskAcceptanceVerified=False,synthetic=False,retryAllowed=False,
            bindings=bindings,reviewRegistryRepoSha="9"*40,reviewRegistrySnapshotSha256=H("8"),recordedUtc=self.stamp(45))
        path=run/b.RECONCILIATION_NAME
        with self.assertRaisesRegex(m.Refused,"PREVIOUS_ATTEMPT_UNRESOLVED"):
            b._validate_observed_close_ledger_receipt(self.case,{"new-role"},self.private,self.legacy)
        m.write_new(path,receipt)
        self.assertEqual(b._validate_observed_close_ledger_receipt(self.case,{"new-role"},self.private,self.legacy),receipt)
        with self.assertRaisesRegex(m.Refused,"CLAIM_ALREADY_CONSUMED"):
            b._validate_observed_close_ledger_receipt(self.case,{self.claims[0]},self.private,self.legacy)
        for key in ("accepted","taskAcceptanceVerified","retryAllowed","synthetic"):
            path.write_bytes(m.record_bytes(dict(receipt,**{key:True})))
            with self.subTest(key=key),self.assertRaises(m.Refused):b._read_reconciliation_receipt(self.fixture,self.private,self.legacy)
        path.write_bytes(m.record_bytes(receipt))
        with self.assertRaises(FileExistsError):m.write_new(path,receipt)
        self.assertFalse((run/"terminal-evidence-summary.json").exists())

    def test_exact_approval_required_never_self_approved(self):
        with patch.object(b,"OBSERVED_CLOSE_CASE",replace(self.case,approval_sha=None)):
            with self.assertRaisesRegex(m.Refused,"OBSERVED_CLOSE_EXPLICIT_APPROVAL_REQUIRED"):self.history()
        raw=self.approval_path.read_bytes()
        for changed in (dict(historicalRoleExitVerified=True),dict(accepted=True),dict(retryAllowed=True),
                        dict(userApprovalScope="all future tasks"),dict(userApprovalUtc=self.stamp(20)),dict(bindingsSha256=H("5"))):
            value=m.record_bytes(dict(self.approval,**changed));self.approval_path.write_bytes(value)
            with self.subTest(changed=changed),self.assertRaises(m.Refused):self.history()
            # Even test-only re-pinning must not authorize altered approval scope.
            with patch.object(b,"OBSERVED_CLOSE_CASE",replace(self.case,approval_sha=hashlib.sha256(value).hexdigest())):
                with self.assertRaises(m.Refused):self.history()
        self.approval_path.unlink()
        with self.assertRaises((m.Refused,rr.lab.Blocked,FileNotFoundError)):self.history()
        self.approval_path.write_bytes(raw)

    def test_exact_path_no_extra_or_changed_historical_artifacts(self):
        with self.assertRaises(m.Refused):b._observed_close_path(self.fixture.parent/"other"/self.fixture.name)
        moved=self.fixture.parent/("fixture-"+"d"*32);moved.mkdir()
        (moved/rr.ATTEMPT_NAME).write_bytes((self.fixture/rr.ATTEMPT_NAME).read_bytes())
        with self.assertRaisesRegex(m.Refused,"OBSERVED_CLOSE_EXACT_FIXTURE_REQUIRED"):
            b._reconciliation_history(moved,self.private)
        for name,_,_ in self.case.files:
            path=self.fixture/name;raw=path.read_bytes();path.write_bytes(raw+b" ")
            with self.subTest(name=name),self.assertRaises(m.Refused):self.history()
            path.write_bytes(raw)
        for path in (self.run/"terminal-evidence-summary.json",self.fixture/"native-closed.json",self.fixture/"owner-a.json.close.tmp"):
            path.write_bytes(b"{}")
            with self.subTest(path=path.name),self.assertRaises(m.Refused):self.history()
            path.unlink()
        unexpected=self.fixture/"new-directory";unexpected.mkdir()
        with self.assertRaises(m.Refused):self.history()
        unexpected.rmdir()

    def test_semantic_refusals_even_if_test_only_inventory_repinned(self):
        for name,transform in (
            ("coordinator-one-shot.log",lambda d:dict(d,reason="OTHER_REASON")),
            ("owner-a.json.observed.json",lambda d:dict(d,status="WITNESSED")),
            ("owner-a.json.close.json",lambda d:dict(d,status="ABORT")),
            ("owner-b.json.close.json",lambda d:dict(d,leaseProofSha256=H("4"))),
            (b.OBSERVED_CLOSE_SNAPSHOT,lambda d:dict(d,processes=d["processes"][:1])),
            (b.OBSERVED_CLOSE_PROOF,lambda d:dict(d,Operations=[{}])),
            (b.OBSERVED_CLOSE_PROOF,lambda d:dict(d,OwnerObservation=dict(d["OwnerObservation"],BusinessTableCount=39))),
            (b.OBSERVED_CLOSE_PROOF,lambda d:dict(d,ReadOnlyRoster=dict(d["ReadOnlyRoster"],Participants=[{}]))),
            ("native-observed.json",lambda d:dict(d,ReadOnlyRoster=dict(d["ReadOnlyRoster"],Participants=[{}]))),
            ("owner-b.json.ready.json",lambda d:dict(d,childPid=100))):
            path=self.fixture/name;raw=path.read_bytes()
            value=m.record_bytes(transform(b._observed_close_json(raw)));path.write_bytes(value)
            file_table=tuple((n,hashlib.sha256(value).hexdigest() if n==name else h,legacy) for n,h,legacy in self.case.files)
            changed=replace(self.case,files=file_table,inventory_sha=m.canonical_digest(dict(files=file_table,dirs=self.case.dirs)))
            with patch.object(b,"OBSERVED_CLOSE_CASE",changed),patch.object(b,"_observed_close_approval") as approval:
                with self.subTest(name=name),self.assertRaises((m.Refused,rr.managed.Refused)):
                    self.history()
                approval.assert_not_called()
            path.write_bytes(raw)

    def test_legacy_acl_whitelist_and_future_scope(self):
        sid="S-1-5-21-1-2-3-4"
        from unittest.mock import Mock
        pairing=Mock();pairing.current_user_sid.return_value=sid
        client=Mock();client.windows_sddl.return_value=f"O:BAD:(A;ID;FA;;;{sid})(A;ID;FA;;;SY)"
        verify=b._observed_close_legacy_reader(self.case,self.private,client,pairing)
        verify(self.fixture/"coordinator-one-shot.log")
        with self.assertRaises(m.Refused):verify(self.fixture/"owner-a.json.close.json")
        client.windows_sddl.return_value+= "(A;ID;FA;;;WD)"
        with self.assertRaises(m.Refused):verify(self.fixture/"coordinator-one-shot.log")
        current="9"*40
        snap=dict(status="VERIFIED_INTERNAL_SNAPSHOT",claimsComplete=True,snapshotVerified=True,
            configuredOwner="pc2",repoSha=current,snapshotClaimCount=0,claims=[],snapshotDigest=H("e"))
        self.assertEqual(b._pre_admit_current_snapshot(self.meta,snap,current),H("e"))
        for bad in (dict(snap,claimsComplete=False),dict(snap,configuredOwner="pc1"),
                    dict(snap,snapshotClaimCount=1,claims=[dict(claimId="9"*32,readMechanisms=[],
                        writeMechanisms=[rr.managed.MECHANISM])])):
            with self.assertRaises(m.Refused):b._pre_admit_current_snapshot(self.meta,bad,current)



if __name__=="__main__":
    unittest.main()
