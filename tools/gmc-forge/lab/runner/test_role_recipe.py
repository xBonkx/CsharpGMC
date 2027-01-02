"""Synthetic fixtures only. No product executable, SQL, restore or real fixture access."""
import copy
from datetime import datetime, timedelta, timezone
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

import role_recipe as r


class RecipeTest(unittest.TestCase):
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory()
        self.root=Path(self.temp.name).resolve()
        self.repo=self.root/"repo"
        self.fixture=self.root/"fixture"
        self.fixture.mkdir()
        self.manifest=self.fixture/"forge-lab-manifest.json"
        self.preflight=self.fixture/"forge-launcher-preflight-synthetic"
        self.preflight.mkdir()
        self.run=self.fixture/("forge-run-"+"a"*32)
        self.shell=self.root/"system"/"powershell.exe"
        self.cmd=self.root/"system"/"cmd.exe"
        self.exe=self.repo/r.lab.EXECUTABLE
        for file in (self.shell,self.cmd,self.exe,self.exe.with_suffix(".dll"),
                     self.exe.parent/"GmcSmeta.Core.dll",
                     self.repo/"tools/local-qa/Invoke-IsolatedWpf.ps1",
                     self.repo/"tools/local-qa/Clear-ReleaseAcceptanceEnvironment.ps1",
                     self.repo/"tools/gmc-forge/lab/launcher_preflight.ps1"):
            file.parent.mkdir(parents=True,exist_ok=True)
            file.write_bytes(("SYNTHETIC NEVER EXECUTED "+file.name).encode())
        self.echo=self.preflight/"echo.log"
        self.echo.write_bytes(b"FORGE_ISOLATED_DESKTOP_PREFLIGHT_PASS\r\n")
        self.meta={"case":r.lab.TWIN_CASE,"identity":{},"build":{"apphostSha256":r.digest(self.exe),
                  "managedSha256":r.digest(self.exe.with_suffix(".dll"))},
                  "evidence":{"approvedTarget":{"sha256":"a"*64},"nativeJ0":{"sha256":"b"*64}}}
        self.manifest.write_text(json.dumps(self.meta),encoding="utf-8")
        self.pr={"status":"PREFLIGHT_PASS","repo":str(self.repo),"shellPath":str(self.shell),
                 "shellVersion":"5.1.19041.5608","manifestSha256":r.digest(self.manifest),
                 "echoSha256":r.digest(self.echo),"exeSha256":r.digest(self.exe),
                 "launcherSha256":r.digest(self.repo/"tools/local-qa/Invoke-IsolatedWpf.ps1"),
                 "clearEnvironmentSha256":r.digest(self.repo/"tools/local-qa/Clear-ReleaseAcceptanceEnvironment.ps1"),
                 "preflightSha256":r.digest(self.repo/"tools/gmc-forge/lab/launcher_preflight.ps1"),
                 **r.MUST_FLAGS}
        self.proof_file=self.preflight/"preflight-result.json"
        self.write_proof()
        self.planned={"status":"READY_FOR_REVIEW","case":r.lab.TWIN_CASE,"mode":r.lab.MODE,"selector":r.lab.TWIN_SELECTOR,
                      "repoSha":"c"*40,"roles":[{"role":"a"},{"role":"b"}]}

    def tearDown(self):
        self.temp.cleanup()

    def write_proof(self):
        self.proof_file.write_text(json.dumps(self.pr),encoding="utf-8")

    def get(self,role="a",plan=None,case=r.PAIR.case):
        with patch.object(r.lab,"plan",return_value=plan or self.planned), \
             patch.object(r.lab,"_repo_pin"), \
             patch.object(r,"system_binaries",return_value=(self.shell,self.cmd)):
            result=r.recipe(self.repo,self.manifest,self.run,self.preflight,role,case=case)
        self.assertFalse(result["executionAllowed"])
        self.assertFalse(result["accepted"])
        self.assertFalse(result["attemptConsumed"])
        self.assertEqual(result["filesCreated"],0)
        self.assertEqual(result["wpfProcessesStarted"],0)
        self.assertFalse(result["sqlAccessed"])
        return result

    def test_both_recipes_fixed_distinct_and_no_side_effect(self):
        before=sorted(p.relative_to(self.fixture).as_posix() for p in self.fixture.rglob("*"))
        a,b=self.get("a"),self.get("b")
        self.assertEqual(a["status"],"RECIPE_FOR_REVIEW_ONLY")
        self.assertEqual(b["status"],"RECIPE_FOR_REVIEW_ONLY")
        self.assertEqual(a["fixedMode"],r.lab.MODE)
        self.assertEqual(a["manifestSha256"],b["manifestSha256"])
        self.assertEqual(a["additionalObservedHashes"],b["additionalObservedHashes"])
        for key in ("roleLog","roleTrace","nativeRoleClaim","nativeProfile"):
            self.assertNotEqual(a[key],b[key])
        self.assertEqual(a["attemptMarkerBasename"],r.ATTEMPT_NAME)
        self.assertEqual(before,sorted(p.relative_to(self.fixture).as_posix() for p in self.fixture.rglob("*")))
        self.assertFalse(self.run.exists())

    def test_natural_three_case_only_fixed_roles_and_selector(self):
        self.meta["case"]=r.THREE.case
        self.manifest.write_text(json.dumps(self.meta),encoding="utf-8")
        self.pr["manifestSha256"]=r.digest(self.manifest)
        self.write_proof()
        self.planned.update(case=r.THREE.case,selector=r.THREE.selector,
                            roles=[{"role":role} for role in r.THREE.roles])
        recipes=[self.get(role,case=r.THREE.case) for role in r.THREE.roles]
        for output in recipes:
            self.assertEqual(output["status"],"RECIPE_FOR_REVIEW_ONLY")
            self.assertEqual(output["expectedJournal"],6)
            self.assertEqual(output["expectedPositionAudit"],6)
            self.assertEqual(output["requiredRoles"],["a","b","c"])
            self.assertIn(r.THREE.selector,output["allowedEnvironmentNames"])
            self.assertNotIn(r.PAIR.selector,output["allowedEnvironmentNames"])
        self.assertEqual(len({x["roleLog"] for x in recipes}),3)
        self.assertEqual(self.get("c",case=r.PAIR.case)["reason"],"UNSUPPORTED_ROLE")
        self.assertFalse(self.run.exists())

    def test_five_two_doc_recipe_exact_global_mapping(self):
        self.meta["case"]=r.FIVE.case
        self.manifest.write_text(json.dumps(self.meta),encoding="utf-8")
        self.pr["manifestSha256"]=r.digest(self.manifest)
        self.write_proof()
        self.planned.update(case=r.FIVE.case,selector=r.FIVE.selector,
                            roles=[{"role":role} for role in r.FIVE.roles])
        recipes=[self.get(role,case=r.FIVE.case) for role in r.FIVE.roles]
        for output in recipes:
            self.assertEqual(output["status"],"RECIPE_FOR_REVIEW_ONLY")
            self.assertEqual(output["expectedJournal"],10)
            self.assertEqual(output["expectedPositionAudit"],10)
            self.assertEqual(output["requiredRoles"],["a","b","c","d","e"])
            self.assertEqual([x["documentId"] for x in output["roleTargets"]],[20066,20066,20066,37,37])
            self.assertIn(r.FIVE.selector,output["allowedEnvironmentNames"])
            self.assertNotIn(r.THREE.selector,output["allowedEnvironmentNames"])
        self.assertEqual(len({x["roleLog"] for x in recipes}),5)
        self.assertFalse(self.run.exists())

    def test_existing_admission_blocks_without_reading_preflight(self):
        with patch.object(r,"preflight_proof",side_effect=AssertionError("must stop before proof")):
            output=self.get(plan={"status":"BLOCKED","reason":"ATTEMPT_ALREADY_EXISTS"})
        self.assertEqual(output["plannerReason"],"ATTEMPT_ALREADY_EXISTS")

    def test_existing_one_shot_marker_blocks_even_if_plan_passes(self):
        (self.fixture/r.ATTEMPT_NAME).write_text("already consumed",encoding="ascii")
        out=self.get()
        self.assertEqual(out["reason"],"ATTEMPT_OR_RUN_ALREADY_EXISTS")

    def test_preflight_hash_flags_and_role(self):
        self.assertEqual(self.get("c")["reason"],"UNSUPPORTED_ROLE")
        self.pr["exeSha256"]="d"*64
        self.write_proof()
        self.assertEqual(self.get()["reason"],"PREFLIGHT_ARTIFACT_CHANGED")
        self.pr["exeSha256"]=r.digest(self.exe)
        self.pr["sqlAccessed"]=True
        self.write_proof()
        self.assertEqual(self.get()["reason"],"FIXED_HARMLESS_WINPS_PREFLIGHT_REQUIRED")
        self.pr["sqlAccessed"]=False
        self.echo.write_bytes(b"not the harmless terminal marker")
        self.pr["echoSha256"]=r.digest(self.echo)
        self.write_proof()
        self.assertEqual(self.get()["reason"],"PREFLIGHT_ECHO_MISMATCH")

    def test_preflight_is_bound_and_fresh(self):
        then=(datetime.now(timezone.utc)-timedelta(minutes=30)).timestamp()
        os.utime(self.proof_file,(then,then))
        self.assertEqual(self.get()["reason"],"PREFLIGHT_NOT_FRESH_FOR_MANIFEST")
        self.write_proof()
        self.manifest.write_text(json.dumps(dict(self.meta,changed=True)),encoding="utf-8")
        self.assertEqual(self.get()["reason"],"PREFLIGHT_ARTIFACT_CHANGED")

    @unittest.skipUnless(os.name=="nt","WinPS is Windows-only")
    def test_real_winps_harmless_portable_sha(self):
        # The only actual child process in these tests is a harmless hash script,
        # not App.Checks, SQL or a role launcher.
        shell,_=r.system_binaries()
        harmless=self.root/"harmless.txt"
        harmless.write_bytes(b"Forge harmless SHA fixture\n")
        script=Path(__file__).with_name("test_portable_digest.ps1").resolve()
        result=subprocess.run([str(shell),"-NoProfile","-NonInteractive","-ExecutionPolicy","Bypass",
                               "-File",str(script),"-Fixture",str(harmless)],stdin=subprocess.DEVNULL,
                              capture_output=True,timeout=20,check=False,shell=False)
        self.assertEqual(result.returncode,0)
        self.assertEqual(result.stdout.decode().strip(),hashlib.sha256(harmless.read_bytes()).hexdigest())


def managed_fixture(owner="pc1", endpoint=None):
    from test_managed_target_policy import shared_fixture
    m,_=shared_fixture(owner=owner, endpoint=endpoint)
    roles={}
    for role,task,entry in zip(r.OPENING.roles,r.OPENING.tasks,m["sharedCohort"]["participants"]):
        baseline=copy.deepcopy(m["baseline"])
        baseline["owner"].update(kind="kp",documentIds=entry["documentIds"])
        roles[role]=dict(taskId=task,runId=entry["claimId"],baseline=baseline,
            casePayload=dict(m["casePayload"],basename=f"owner-{role}.json",sha256=role*64))
    return dict(case=r.OPENING.case,target=m["target"],roles=roles,
        **{k:m["build"][k] for k in ("productSha","toolingSha","executableSha256","assemblySha256")})


class ManagedRecipeTest(unittest.TestCase):
    def test_existing_owner_and_nonzero_checkpoint(self):
        for owner,endpoint in (("pc1","localhost"),("pc1","tcp:localhost,1433"),
                               ("pc2","tcp:192.168.101.13,1433"),
                               ("pc2","tcp:"+r.managed.SERVER+",1433")):
            with self.subTest(owner=owner,endpoint=endpoint):
                fixture=managed_fixture(owner,endpoint if owner=="pc2" else None)
                if owner=="pc1":
                    fixture["target"]["endpoint"]=endpoint
                meta=r.managed_pair(fixture)
                self.assertEqual(r.managed.owner_for_target(meta["target"]),owner)
                for role in r.OPENING.roles:
                    env=dict(r.managed_environment(Path.cwd()/"manifest.json",role,meta))
                    self.assertEqual(len(env),3)
                    self.assertEqual(env[r.OPENING.selector],"1")
                    self.assertTrue(all(k.startswith("GMC_INPUT_MANAGED_") for k in env))
                    payload=r.owner_payload(meta,role)
                    self.assertEqual(payload["checkpoint"]["journalCount"],295)
                    self.assertEqual(payload["forgeClaimId"],meta["roles"][role]["runId"])
                    self.assertEqual(payload["target"]["server"],r.managed.SERVER)
                    self.assertNotIn("childPid",payload)
                    self.assertEqual(payload["schema"],"gmc-forge.managed-readonly-owner.v1")

    def test_active_recipe_pins_v2_without_changing_static_owner_payload(self):
        import run_reviewed as machine
        with tempfile.TemporaryDirectory() as d:
            root=Path(d)
            repo=root/"repo"; repo.mkdir()
            fixture=root/"fixture";fixture.mkdir()
            manifest=fixture/r.lab.MANIFEST
            preflight=fixture/"forge-launcher-preflight-test";preflight.mkdir()
            exe=repo/r.lab.EXECUTABLE;exe.parent.mkdir(parents=True)
            exe.write_bytes(b"synthetic executable not runnable")
            exe.with_suffix(".dll").write_bytes(b"synthetic managed DLL")
            meta=managed_fixture("pc2")
            meta.update(executableSha256=r.digest(exe),assemblySha256=r.digest(exe.with_suffix(".dll")))
            # Static payload is the original exact owner shape, not live authority.
            for role in r.OPENING.roles:
                owner=fixture/f"owner-{role}.json"
                owner.write_text(json.dumps(r.owner_payload(meta,role)),encoding="utf-8")
                meta["roles"][role]["casePayload"]["sha256"]=r.digest(owner)
            manifest.write_text(json.dumps(meta),encoding="utf-8")
            with patch.object(r.lab,"_repo_pin"),patch.object(r,"preflight_proof",
                    return_value=({"manifestSha256":r.digest(manifest)},{"test":"synthetic"},"d"*64)):
                a=r.managed_recipe(repo,manifest,preflight,"a")
                b=r.managed_recipe(repo,manifest,preflight,"b")
            self.assertEqual(a["managedOpeningProtocol"],"gmc-forge.managed-readonly.v2")
            self.assertEqual(machine.recipe_pin(a),machine.recipe_pin(b))
            self.assertFalse(a["executionAllowed"]);self.assertFalse(b["accepted"])
            for wrong in (None,"gmc-forge.managed-readonly.v1","arbitrary",True):
                altered=dict(a,managedOpeningProtocol=wrong)
                with self.subTest(wrong=wrong),self.assertRaisesRegex(machine.Refused,"MANAGED_ROLE_PROTOCOL_REQUIRED"):
                    machine.recipe_pin(altered)
            missing=dict(a);del missing["managedOpeningProtocol"]
            with self.assertRaisesRegex(machine.Refused,"MANAGED_ROLE_PROTOCOL_REQUIRED"):
                machine.recipe_pin(missing)

    def test_reject_unreviewed_client_or_mismatched_endpoint(self):
        cases=(("pc2","endpoint","localhost"),("pc2","endpoint","tcp:localhost,1433"),
               ("pc2","endpoint","tcp:192.168.101.13,1434"),
               ("pc2","clientMachine","UNREVIEWED-PC"),
               ("pc2","clientMachine",r.managed.SERVER),
               ("pc1","endpoint","tcp:192.168.101.13,1433"),
               ("pc1","clientMachine",r.managed.PC2_CLIENT))
        for owner,key,value in cases:
            meta=managed_fixture(owner)
            meta["target"][key]=value
            with self.subTest(owner=owner,key=key,value=value),self.assertRaises(r.managed.Refused):
                r.managed_pair(meta)

    def test_reject_foreign_owner_duplicate_claim_drift_and_write(self):
        for owner in ("pc1","pc2"):
            for path,value in [(("target","databaseId"),194),(("roles","a","taskId"),"980"),
                    (("roles","b","runId"),"2"*32),(("roles","a","baseline","ctVersion"),296),
                    (("roles","b","baseline","owner","synthetic"),True),
                    (("roles","b","casePayload","basename"),"../owner-b.json"),
                    (("roles","b","casePayload","schema"),"gmc-forge.managed-group-owner.v1"),
                    (("roles","b","casePayload","sha256"),"a"*64),
                    (("productSha",),"not-a-build-pin"),
                    (("assemblySha256",),"b"*63)]:
                meta=managed_fixture(owner)
                obj=meta
                for key in path[:-1]:
                    obj=obj[key]
                obj[path[-1]]=value
                with self.subTest(owner=owner,path=path),self.assertRaises(r.managed.Refused):
                    r.managed_pair(meta)


if __name__=="__main__":
    unittest.main()
