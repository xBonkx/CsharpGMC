"""Synthetic local Git/SQLite watcher; never touches real hosts or remote main."""
from contextlib import contextmanager, closing
from concurrent.futures import ThreadPoolExecutor
import hashlib
import os
import shutil
import stat
import threading
import time
import json
from pathlib import Path
import secrets
import sqlite3
import subprocess
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

import claims as c
import host_watch as w
import plan
from route_bridge import _load,ROUTES,CONTEXT
from test_claims import synthetic_v2_adopt


class CompatibleWatchTests(unittest.TestCase):
    def setUp(self):
        env=patch.dict(os.environ,{"GIT_NO_REPLACE_OBJECTS":"1"});env.start();self.addCleanup(env.stop)
        self.temp=tempfile.TemporaryDirectory(prefix="forge-watch-test-"); self.addCleanup(self.temp.cleanup)
        self.home=Path(self.temp.name).resolve(); self.repo=self.home/"base"; self.repo.mkdir()
        for args in (("init","-q"),("config","user.name","QA"),("config","user.email","qa@example.invalid"),
                     ("remote","add","origin","https://github.com/xBonkx/CsharpGMC.git")):
            self.git(self.repo,*args)
        (self.repo/"src").mkdir(); (self.repo/"docs").mkdir()
        (self.repo/"tools").mkdir(); (self.repo/"tests").mkdir()
        for rel,text in (("src/A.cs","class A {}"),("src/B.cs","class B {}"),("src/Shared.cs","class Shared {}"),
                         ("tools/Forge.py","# fixture"),("README.md","base")):
            (self.repo/rel).write_text(text,encoding="utf-8")
        for rel in w.POLICY_PATHS:
            path=self.repo/rel
            if rel=="tools/dev-index/engine":path=path/"Program.cs"
            path.parent.mkdir(parents=True,exist_ok=True);path.write_text("policy "+rel,encoding="utf-8")
        _load("routes",ROUTES); cp=_load("_gmc_context_pack",CONTEXT)
        for path in cp.TODOS: (self.repo/path).write_text("# fixture\n",encoding="utf-8")
        (self.repo/"docs/MASTER_TODO.md").write_text("| ID | P | Task | Status |\n|--|--|--|--|\n| CTX-002 | P1 | exact menu | CODE READY |\n",encoding="utf-8")
        (self.repo/"docs/DEVTOOLS_TODO.md").write_text("| ID | P | Task | Status |\n|--|--|--|--|\n| DEV-TEST-STAND-02 | P0 | exact stand "+"x"*1600+" tail alpha | IN PROGRESS |\n",encoding="utf-8")
        (self.repo/cp.ACCEPT_INDEX).write_text('- <a id="s01-accept-541"></a>[№541](S1_ACCEPT_500.md#s01-accept-541)\n'
             '- <a id="s01-accept-a1004"></a>[№A1004](S1_ACCEPT_A1000.md#s01-accept-a1004)\n',encoding="utf-8")
        (self.repo/cp.ACCEPT_DOCS[0]).write_text('<a id="s01-accept-541"></a>\n- [ ] **№541 CODE READY** exact catalog\n',encoding="utf-8")
        (self.repo/cp.ACCEPT_DOCS[1]).write_text("# none\n",encoding="utf-8")
        (self.repo/cp.ACCEPT_DOCS[2]).write_text('<a id="s01-accept-a1004"></a>\n- [ ] **№A1004 CODE READY** exact Excel\n',encoding="utf-8")
        self.commit(self.repo,"base"); self.sha=self.git(self.repo,"rev-parse","HEAD")
        self.git(self.repo,"checkout","--detach",self.sha)
        self.targets=self.home/"targets"; self.targets.mkdir()
        self.newroot=self.targets/"temporary-target"
        self.git(self.repo,"worktree","add","--detach",str(self.newroot),self.sha)
        (self.newroot/"README.md").write_text("unrelated published change",encoding="utf-8")
        doc=self.newroot/cp.ACCEPT_DOCS[2]
        doc.write_text("# unrelated introduction\n\n"+doc.read_text(encoding="utf-8"),encoding="utf-8")
        self.commit(self.newroot,"descendant"); self.nextsha=self.git(self.newroot,"rev-parse","HEAD")
        self.finalroot=self.targets/("GMCForgeClaimsHost-"+self.nextsha)
        self.git(self.repo,"worktree","move",str(self.newroot),str(self.finalroot));self.newroot=self.finalroot
        self.cache=self.home/"cache";self.cache.mkdir()
        self.index=self.cache/"index.json";self.index.write_text("{}",encoding="utf-8")
        self.proof_file=Path(str(self.index)+".proof.json");self.proof_file.write_text("proof",encoding="utf-8")
        self.graph_sha=hashlib.sha256(self.index.read_bytes()).hexdigest()
        self.db=self.home/"claims.sqlite";self.tokens={x:secrets.token_urlsafe(32) for x in ("pc1","pc2")}
        self.auth=c.grants({"owners":{k:{"token":v,"domains":["acceptance","forge"]} for k,v in self.tokens.items()}})
        self.old=c.Claims(self.repo,self.sha,self.db,self.index,self.auth,verify=lambda *_:True)
        self.old.initialize();self.new=self.registry()
        self.receipts=[]
        for ident,domain,path,priority in (("541","acceptance","src/A.cs","P1"),("DEV-TEST-STAND-02","forge","tools/Forge.py","P0"),
                                           ("A1004","acceptance","src/B.cs","P1"),("CTX-002","acceptance","tests/Prospective.cs","P1")):
            row=self.candidate(ident,domain,path,priority);self.receipts.append(self.request(self.old,"pc2","acquire",candidate=row))
        self.assertTrue(all(r["status"]=="ACQUIRED" for r in self.receipts))
        self.before,self.active=w.read_snapshot(self.old)

    @staticmethod
    def git(repo,*args):
        return subprocess.check_output(["git","-C",str(repo),*args],stderr=subprocess.PIPE,text=True).strip()

    def commit(self,repo,message):
        self.git(repo,"add","-A");self.git(repo,"-c","user.name=QA","-c","user.email=qa@example.invalid",
             "-c","commit.gpgsign=false","commit","--no-verify","-qm",message)

    def registry(self,**changes):
        registry=c.Claims(changes.get("root",self.newroot),changes.get("sha",self.nextsha),self.db,self.index,
                          changes.get("auth",self.auth),verify=lambda *_:True)
        registry.watch_graph_sha=self.graph_sha
        return registry

    def candidate(self,ident,domain,path,priority="P1"):
        return {"id":ident,"owner":"pc2","domain":domain,"scopeConfirmed":True,"priority":priority,
                "authorization":"confirmed","continuationConfirmed":True,"dependencies":[],"writePaths":[path],
                "readPaths":["src/Shared.cs"],"writeMechanisms":[],"readMechanisms":[],"writeSymbols":[],
                "readSymbols":["Fixture:M:Shared.Read"]}

    def request(self,registry,owner,action,**fields):
        return registry.request(owner,self.tokens[owner],{"schemaVersion":1,"repository":c.REPO_ID,
                                      "repoSha":registry.sha,"action":action,**fields})

    def proof(self,target,active):
        self.assertEqual(target.sha,self.new.sha)
        self.assertEqual(active,[dict(row,repoSha=w.durable_pin(self.db)) for row in self.active])
        return True

    def policy(self,target):return w.runtime_policy_matches(target,installed_root=self.repo)

    def roll(self,*,graph_check=None,published=None):
        return w.compatible_rollover(self.old,self.new,published or (lambda:self.new.sha),
                                      graph_check=graph_check or self.proof,policy_check=self.policy)

    def assert_old(self,before=None):
        self.assertEqual(w.durable_pin(self.db),self.sha)
        self.assertEqual(w.read_snapshot(self.old)[0],self.before if before is None else before)

    def update_target(self,rel,text):
        path=self.newroot/rel;path.parent.mkdir(parents=True,exist_ok=True)
        path.write_text(text,encoding="utf-8");self.commit(self.newroot,"changed")
        self.nextsha=self.git(self.newroot,"rev-parse","HEAD");self.new=self.registry()

    def stale_close_fixture(self,*,safe=True):
        # Replace fixture 541's legacy source writer with an independent W0
        # evidence lease, retaining every other owner row of the old registry.
        first=self.receipts[0]
        self.assertEqual(self.request(self.old,"pc2","release",id="541",claimId=first["claimId"])["status"],"RELEASED")
        candidate=dict(self.candidate("541","acceptance","src/A.cs"),owner="pc1",writePaths=[],
                       readMechanisms=[plan.EVIDENCE_ONLY],writeMechanisms=["fixture-native-541"])
        owned=self.request(self.old,"pc1","acquire",candidate=candidate);self.assertEqual(owned["status"],"ACQUIRED",owned)
        texts={path:w.publication_lines(w.publication_blob(self.old,path)[1])[2] for path in plan.ACCEPTANCE_DOCS}
        loc,_,_=w.publication_locators(texts);item=loc["541"]
        member={"id":"541","claimId":owned["claimId"],"criterionBlockSha256":w.publication_block_digest(item,texts[item["file"]]),
                "testedRepoSha":self.sha,"evidenceSha256":"a"*64}
        raw,active=w.read_snapshot(self.old);self.before,self.active=raw,active
        fields={"members":[member]}
        if safe:
            fields["recoveryProtocol"]=c.CLOSE_RECOVERY_PROTOCOL
            with patch.object(w,"published_main",return_value=self.sha):receipt=self.request(self.old,"pc1","close-reserve",**fields)
        else:
            # Genuine pre-upgrade state in the isolated fixture, not a new
            # legacy reserve supported by the upgraded stock server.
            with closing(self.old.connect()) as db:
                db.execute("BEGIN IMMEDIATE");rows=c.close_evidence_rows(self.old._active(db),"pc1",[member])
                receipt=c.close_receipt(self.sha,"pc1",[member],c.close_document_plan(self.repo,self.sha,[member]))
                payload=c.exact_json(c.close_promotion(self.repo,rows[0],receipt))
                self.assertEqual(db.execute("UPDATE claims SET payload=? WHERE claim_id=?",(payload,owned["claimId"])).rowcount,1);db.commit()
        self.assertEqual(receipt["status"],"ACCEPTANCE_CLOSE_RESERVED",receipt)
        index="docs/S1_ACCEPTANCE.md";self.update_target(index,"# unrelated published index text\n"+(self.newroot/index).read_text(encoding="utf-8"))
        return owned,receipt

    def test_stale_opt_in_no_attempt_restores_exact_evidence_and_rolls(self):
        owned,receipt=self.stale_close_fixture()
        promoted,_=w.read_snapshot(self.old);self.assertNotEqual(promoted,self.before)
        result=self.roll();self.assertEqual(result["status"],"COMPATIBLE_ROLLED_OVER",result)
        recovered=result["recoveredClose"]
        self.assertEqual((recovered["status"],recovered["claimId"],recovered["attemptRecorded"],recovered["evidenceRetained"]),
                         ("ACCEPTANCE_CLOSE_RECOVERED_NO_ATTEMPT",owned["claimId"],False,True))
        self.assertEqual(w.read_snapshot(self.new)[0],self.before)
        with closing(sqlite3.connect(self.db)) as db:self.assertEqual(c.close_event(db,receipt["receiptDigest"],"terminal"),recovered)

    def test_stale_recorded_attempt_and_legacy_do_not_automatically_demote(self):
        owned,receipt=self.stale_close_fixture();promoted,_=w.read_snapshot(self.old)
        # First-slice historical attempt has candidate SHA only, never infer a
        # direct object proof even when the candidate seems absent.
        with closing(self.old.connect()) as db:
            db.execute("BEGIN IMMEDIATE");c.append_close_event(db,receipt["receiptDigest"],"attempt",{"receiptDigest":receipt["receiptDigest"],"repoSha":self.sha,"candidateSha":"a"*40});db.commit()
        with self.assertRaisesRegex(plan.Refusal,"WATCH_CLOSE_ATTEMPT_RECONCILE_REQUIRED"):self.roll()
        self.assert_old(promoted)
        with closing(sqlite3.connect(self.db)) as db:self.assertIsNone(c.close_event(db,receipt["receiptDigest"],"terminal"))

    def record_direct_attempt(self,receipt,candidate=None):
        import base64
        if candidate is None:
            tree=self.git(self.repo,"rev-parse","HEAD^{tree}")
            raw=(f"tree {tree}\nparent {self.sha}\nauthor QA <qa@example.invalid> 1 +0000\ncommitter QA <qa@example.invalid> 1 +0000\n\nabsent exact test candidate\n").encode("ascii")
            candidate=hashlib.sha1(b"commit "+str(len(raw)).encode()+b"\0"+raw).hexdigest()
        else:raw=subprocess.check_output(["git","-C",str(self.newroot),"cat-file","commit",candidate])
        with patch.object(w,"published_main",return_value=self.sha):
            result=self.request(self.old,"pc1","close-attempt",receipt=receipt,candidateSha=candidate,candidateCommit=base64.b64encode(raw).decode("ascii"))
        self.assertEqual(result["status"],"ACCEPTANCE_CLOSE_ATTEMPT_RECORDED",result)
        return candidate

    def test_stale_direct_attempt_absent_complete_range_restores_evidence(self):
        own,receipt=self.stale_close_fixture();candidate=self.record_direct_attempt(receipt)
        result=self.roll();self.assertEqual(result["status"],"COMPATIBLE_ROLLED_OVER",result)
        recovered=result["recoveredClose"];proof=recovered["candidateAncestry"]
        self.assertEqual((recovered["status"],recovered["claimId"],recovered["attemptRecorded"],proof["candidateSha"],proof["candidateAbsent"]),
                         ("ACCEPTANCE_CLOSE_RECOVERED_CANDIDATE_ABSENT",own["claimId"],True,candidate,True))
        self.assertEqual(w.read_snapshot(self.new)[0],self.before)
        with closing(sqlite3.connect(self.db)) as db:self.assertEqual(c.close_event(db,receipt["receiptDigest"],"terminal"),recovered)

    def test_stale_direct_attempt_candidate_present_never_demotes(self):
        own,receipt=self.stale_close_fixture();candidate=self.git(self.newroot,"rev-list","--reverse",self.sha+".."+self.nextsha).splitlines()[0]
        self.record_direct_attempt(receipt,candidate);promoted,_=w.read_snapshot(self.old)
        with self.assertRaisesRegex(plan.Refusal,"WATCH_CLOSE_ATTEMPT_CANDIDATE_PUBLISHED_RECONCILE_REQUIRED"):self.roll()
        self.assert_old(promoted)

    def test_stale_direct_attempt_shallow_old_boundary_is_complete(self):
        own,receipt=self.stale_close_fixture();candidate=self.record_direct_attempt(receipt)
        common=Path(self.git(self.newroot,"rev-parse","--path-format=absolute","--git-common-dir"));(common/"shallow").write_text(self.sha+"\n",encoding="ascii")
        self.assertEqual(self.git(self.newroot,"rev-parse","--is-shallow-repository"),"true")
        result=self.roll();self.assertEqual(result["status"],"COMPATIBLE_ROLLED_OVER",result)
        proof=result["recoveredClose"]["candidateAncestry"];self.assertEqual((proof["candidateSha"],proof["shallowBoundaryCount"]),(candidate,1))
        self.assertEqual(w.read_snapshot(self.new)[0],self.before)

    def test_stale_direct_attempt_shallow_inside_range_stays_held(self):
        own,receipt=self.stale_close_fixture();candidate=self.record_direct_attempt(receipt)
        # A separate reachable side commit is marked shallow. OLD remains an
        # ancestor through the ordinary chain, but the complete range is unknown.
        tree=self.git(self.repo,"rev-parse","HEAD^{tree}")
        side=self.git(self.newroot,"commit-tree",tree,"-p",self.sha,"-m","independent shallow side")
        self.git(self.newroot,"-c","user.name=QA","-c","user.email=qa@example.invalid","merge","--no-ff","--no-edit",side)
        self.nextsha=self.git(self.newroot,"rev-parse","HEAD");self.new=self.registry()
        common=Path(self.git(self.newroot,"rev-parse","--path-format=absolute","--git-common-dir"));(common/"shallow").write_text(side+"\n",encoding="ascii")
        self.assertEqual(self.git(self.newroot,"merge-base",self.sha,self.nextsha),self.sha);promoted,_=w.read_snapshot(self.old)
        with self.assertRaisesRegex(plan.Refusal,"WATCH_CLOSE_ANCESTRY_SHALLOW_AMBIGUOUS"):self.roll()
        self.assert_old(promoted)

    def test_stale_legacy_promotion_has_no_recovery_record_and_stays_held(self):
        owned,receipt=self.stale_close_fixture(safe=False);promoted,_=w.read_snapshot(self.old)
        with self.assertRaisesRegex(plan.Refusal,"WATCH_CLAIMED_BLOB_OR_MODE_CHANGED"):self.roll()
        self.assert_old(promoted)

    def test_reviewed_registry_adoption_live_witness_rollback_and_compatible_rollover(self):
        import pairing
        from claims_client import ClientRefusal
        private=pairing.restricted_directory(self.home/"adoption-private",self.repo)
        new_db=private/"claims.sqlite";self.db.replace(new_db);self.db=new_db
        self.old=c.Claims(self.repo,self.sha,self.db,self.index,self.auth,verify=lambda *_:True)
        self.new=self.registry()
        def write(file,value):
            with os.fdopen(pairing.create_private_file(file),"wb") as stream:stream.write(c.exact_json(value).encode("ascii"))
        grants_path=private/"grants.json"
        write(grants_path,{"owners":{owner:{"token":token,"domains":sorted(domains)}
                                   for owner,(token,domains) in self.auth.items()}})
        def verifier(folder,repo,pairing):
            if folder!=private or repo!=self.repo:raise ClientRefusal("CLAIMS_PRIVATE_ACL_UNVERIFIED")
            def check(path,directory=False):
                if (path.resolve(strict=True)!=path or path.is_symlink() or
                    (directory and (path!=folder or not path.is_dir())) or
                    (not directory and (path.parent!=folder or not path.is_file()))):
                    raise ClientRefusal("CLAIMS_PRIVATE_ACL_UNVERIFIED")
            return check
        with closing(self.old.connect()) as db:
            db.execute("BEGIN")
            witness=c.listener_adoption_witness(self.old,db,grants_path,installed_repo=self.repo)
        self.assertEqual(witness["registryVersion"],1)
        self.assertEqual(witness["registryIdentityDigest"],c.registry_identity_digest(self.db))
        self.assertEqual(witness["registryRowsDigest"],c.raw_scope_digest(self.before))
        cfg={"schemaVersion":2,"repository":c.REPO_ID,"mode":"reviewed_host_group_registry_adoption_v2",
             "repoSha":self.sha,"owner":"pc2","registryFile":self.db.name,"grantsFile":grants_path.name,
             "cacheHome":str(self.cache),"authorizationId":"Sentinel_live_listener_review_test","listenerWitness":witness}
        path=private/"adopt.json";write(path,cfg)
        wrong=private/"wrong.json";write(wrong,dict(cfg,listenerWitness=dict(witness,registryIdentityDigest="0"*64)))
        def run(action,config=path,**kw):return w.run_group_publication_cli(action,self.repo,self.sha,config,**kw)
        policy=w.runtime_policy_matches;guard=w.final_host_reservation_check
        reached=[]
        def fail_after_adoption(registry,origin,stamp,db,deadline):
            guard(registry,origin,stamp,db,deadline)
            if db.execute("SELECT version FROM registry WHERE singleton=1").fetchone()==(2,):
                reached.append(True);plan.fail("SYNTHETIC_FAIL_AFTER_ADOPTION_WRITE")
        with patch("claims_client.private_verifier",side_effect=verifier), \
             patch.object(c,"resolve_rollover_index",return_value=(self.index,self.graph_sha)), \
             patch.object(c,"verified_index_pin",return_value=True),patch.object(c,"installed_runtime_sha",return_value=self.sha), \
             patch.object(w,"runtime_policy_matches",side_effect=lambda target:policy(target,installed_root=self.repo)), \
             patch.object(w,"verify_graph",side_effect=lambda registry,active:registry.sha==self.sha and len(active)==4), \
             patch.object(w,"published_main",return_value=self.sha):
            self.assertEqual(run("group-host-adoption-status")["status"],"GROUP_REGISTRY_NOT_ADOPTED")
            with self.assertRaisesRegex(plan.Refusal,"REGISTRY_LISTENER_WITNESS_CHANGED"):
                run("group-host-adopt",config=wrong,confirmed_migration=True)
            with self.assertRaisesRegex(plan.Refusal,"REGISTRY_HOST_ADOPTION_CONFIRMATION_REQUIRED"):
                run("group-host-adopt")
            with patch.object(w,"final_host_reservation_check",side_effect=fail_after_adoption), \
                 self.assertRaisesRegex(plan.Refusal,"SYNTHETIC_FAIL_AFTER_ADOPTION_WRITE"):
                run("group-host-adopt",confirmed_migration=True)
            self.assertEqual(reached,[True])
            self.assertEqual(w.durable_header(self.db),(self.sha,1))
            self.assertEqual(w.read_snapshot(self.old)[0],self.before)
            with closing(self.old.connect()) as db:self.assertFalse(c.registry_adoption_schema(db))
            receipt=run("group-host-adopt",confirmed_migration=True)
            self.assertEqual(receipt["status"],"GROUP_REGISTRY_V2_ADOPTED")
            self.assertEqual(receipt["ordinaryClaimCount"],4)
            self.assertEqual(w.durable_header(self.db),(self.sha,2))
            self.assertEqual(w.read_snapshot(self.old)[0],self.before)
            self.assertEqual(run("group-host-adoption-status")["receipt"],receipt)
            with self.assertRaisesRegex(plan.Refusal,"REGISTRY_HOST_ADOPTION_ALREADY_DONE"):
                run("group-host-adopt",confirmed_migration=True)
        result=self.roll()
        self.assertEqual(result["status"],"COMPATIBLE_ROLLED_OVER")
        self.assertEqual(w.durable_header(self.db),(self.nextsha,2))
        self.assertEqual(w.read_snapshot(self.new)[0],self.before)
        with closing(self.new.connect()) as db:self.assertEqual(c.registry_adoption_history(db,self.db),receipt)

    def test_four_claims_byte_preserved_and_old_clients_fenced(self):
        result=self.roll();self.assertEqual(result["status"],"COMPATIBLE_ROLLED_OVER")
        self.assertEqual(result["claimCount"],4);self.assertTrue(result["claimRowsPreserved"])
        self.assertEqual(w.durable_pin(self.db),self.nextsha)
        raw,active=w.read_snapshot(self.new)
        self.assertEqual(raw,self.before);self.assertEqual(active,[dict(row,repoSha=self.nextsha) for row in self.active])
        self.assertEqual(self.request(self.old,"pc2","list")["status"],"HOLD")
        old_request={"schemaVersion":1,"repository":c.REPO_ID,"repoSha":self.sha,"action":"list"}
        self.assertEqual(self.new.request("pc2",self.tokens["pc2"],old_request)["reason"],"STALE_OR_FOREIGN_REPOSITORY")
        self.assertEqual(self.request(self.new,"pc2","list")["claims"],active)
        self.assertEqual(self.request(self.new,"pc1","list")["claims"],active)
        forbidden=self.request(self.new,"pc1","release",id=active[0]["id"],claimId=active[0]["claimId"])
        self.assertEqual(forbidden["reason"],"EXACT_OWNER_CLAIM_NOT_FOUND")
        self.assertEqual(w.read_snapshot(self.new)[0],self.before)

    def test_changed_card_criterion_blocks_even_with_unchanged_scoped_files(self):
        path="docs/S1_ACCEPT_A1000.md";text=(self.newroot/path).read_text(encoding="utf-8")
        self.update_target(path,text.replace("exact Excel","different Excel"))
        with self.assertRaisesRegex(plan.Refusal,"WATCH_TASK_CARD_CHANGED"):self.roll()
        self.assert_old()

    def test_changed_write_read_and_prospective_blobs_block(self):
        original=self.nextsha
        for path in ("src/A.cs","src/Shared.cs","tests/Prospective.cs"):
            with self.subTest(path=path):
                self.update_target(path,"changed fixture text")
                with self.assertRaisesRegex(plan.Refusal,"WATCH_CLAIMED_BLOB_OR_MODE_CHANGED"):self.roll()
                self.assert_old()
                self.git(self.newroot,"reset","--hard",original);self.nextsha=original;self.new=self.registry()

    def test_mode_change_blocks_even_when_blob_equal(self):
        self.git(self.newroot,"update-index","--chmod=+x","src/A.cs")
        self.git(self.newroot,"-c","user.name=QA","-c","user.email=qa@example.invalid","-c","commit.gpgsign=false",
                 "commit","--no-verify","-qm","mode changed")
        self.nextsha=self.git(self.newroot,"rev-parse","HEAD");self.new=self.registry()
        with self.assertRaisesRegex(plan.Refusal,"WATCH_CLAIMED_BLOB_OR_MODE_CHANGED"):self.roll()
        self.assert_old()

    def test_dirty_and_assume_unchanged_scope_denied(self):
        path=self.newroot/"src/A.cs";original=path.read_bytes();path.write_bytes(b"dirty")
        with self.assertRaisesRegex(plan.Refusal,"WATCH_DIRTY_CHECKOUT"):self.roll()
        self.git(self.newroot,"update-index","--assume-unchanged","src/A.cs")
        with self.assertRaisesRegex(plan.Refusal,"WATCH_SCOPE_TRACKING_UNVERIFIED"):self.roll()
        self.git(self.newroot,"update-index","--no-assume-unchanged","src/A.cs");path.write_bytes(original)
        self.assert_old()

    def test_changed_grant_graph_and_remote_observation_hold_without_mutation(self):
        original=self.new;self.new=self.registry(auth={"pc1":self.auth["pc1"]})
        with self.assertRaisesRegex(plan.Refusal,"WATCH_REGISTRY_OR_GRANTS_CHANGED"):self.roll()
        self.new=original
        with self.assertRaisesRegex(plan.Refusal,"WATCH_NEW_GRAPH_NOT_VERIFIED"):self.roll(graph_check=lambda *_:False)
        pins=iter((self.nextsha,"f"*40))
        with self.assertRaisesRegex(plan.Refusal,"WATCH_PUBLISHED_MAIN_CHANGED"):self.roll(published=lambda:next(pins))
        self.assert_old()

    def test_non_fast_forward_and_new_claim_race_hold(self):
        self.git(self.newroot,"checkout","--detach",self.sha)
        # A distinct non-descendant of the original base (base with no parent).
        self.git(self.newroot,"checkout","--orphan","unrelated-watch-test")
        self.commit(self.newroot,"unrelated root");self.nextsha=self.git(self.newroot,"rev-parse","HEAD");self.new=self.registry()
        with self.assertRaises(ValueError):self.roll()
        self.assert_old()
        # Return to the known real descendant for a deterministic registry race.
        descendant=self.finalroot.name.split("GMCForgeClaimsHost-",1)[1]
        self.git(self.newroot,"checkout","--detach",descendant);self.nextsha=descendant;self.new=self.registry()
        original=w.read_snapshot
        def changed(old):
            value=original(old)
            row=self.candidate("CTX-009","acceptance","tests/Race.cs")
            self.assertEqual(self.request(old,"pc2","acquire",candidate=row)["status"],"ACQUIRED")
            return value
        with patch.object(w,"read_snapshot",side_effect=changed),self.assertRaisesRegex(plan.Refusal,"WATCH_CLAIMS_CHANGED_RETRY_LATER"):
            self.roll()
        raw,_=original(self.old);self.assertEqual(len(raw),5);self.assert_old(raw)

    def test_corrupt_overlap_and_transaction_rollback_keep_old_pin(self):
        # A corrupted persisted overlap is not silently discarded or accepted.
        payload=json.loads(self.before[0][1]);payload["id"]="CTX-099"
        with closing(sqlite3.connect(self.db)) as db, db:
            db.execute("INSERT INTO claims VALUES (?,?)",("f"*32,json.dumps(payload,separators=(",",":"))))
        try:
            with self.assertRaisesRegex(plan.Refusal,"REGISTRY_CONFLICT_OR_CORRUPTION"):self.roll()
            self.assertEqual(w.durable_pin(self.db),self.sha)
        finally:
            with closing(sqlite3.connect(self.db)) as db, db:db.execute("DELETE FROM claims WHERE claim_id=?",("f"*32,))
        original=w.raw_rows
        def fail_after_update(db):
            if db.execute("SELECT sha FROM registry").fetchone()==(self.new.sha,):raise RuntimeError("synthetic interruption before commit")
            return original(db)
        with patch.object(w,"raw_rows",side_effect=fail_after_update),self.assertRaisesRegex(RuntimeError,"before commit"):
            self.roll()
        self.assert_old()

    def test_automatic_watch_and_durable_restart_no_replay(self):
        server=SimpleNamespace(claims=self.old)
        watcher=w.HostWatch(self.repo,self.targets,self.cache,15,probe=lambda _:self.nextsha,graph_check=self.proof,policy_check=self.policy)
        with patch.object(c,"resolve_rollover_index",return_value=(self.index,self.graph_sha)):
            result=watcher.tick(server)
        self.assertEqual(result["status"],"COMPATIBLE_ROLLED_OVER")
        self.assertEqual(server.claims.sha,self.nextsha);self.assertEqual(w.read_snapshot(server.claims)[0],self.before)
        with patch.object(c,"resolve_rollover_index",return_value=(self.index,self.graph_sha)):
            self.assertEqual(watcher.tick(server)["status"],"WATCH_CURRENT")
            # Simulate lost in-memory pointer after durable commit, then restart.
            stale=SimpleNamespace(claims=self.old)
            with patch.object(w,"compatible_rollover",side_effect=AssertionError("must not replay")):
                self.assertEqual(watcher.tick(stale)["status"],"WATCH_RECOVERED")
            self.assertEqual(stale.claims.sha,self.nextsha)
            self.assertEqual(w.read_snapshot(stale.claims)[0],self.before)

    def test_unprepared_or_unpublished_target_does_not_change_live_pin(self):
        watcher=w.HostWatch(self.repo,self.targets,self.cache,15,probe=lambda _:"e"*40,graph_check=self.proof,policy_check=self.policy)
        server=SimpleNamespace(claims=self.old)
        with self.assertRaisesRegex(plan.Refusal,"WATCH_PHYSICAL_LOCAL_DIRECTORY_REQUIRED"):watcher.tick(server)
        self.assertIs(server.claims,self.old);self.assert_old()

    def test_scoped_git_metadata_batch_is_complete_and_bounded(self):
        paths=["src/Shared.cs"]+[f"tests/Prospective{i}.cs" for i in range(64)]
        with patch.object(plan,"git",wraps=plan.git) as reader:
            entries=w.tree_entries(self.old,paths)
        self.assertEqual(set(entries),set(paths))
        self.assertEqual(sum(value is None for value in entries.values()),64)
        self.assertEqual(entries["src/Shared.cs"][0:2],("100644","blob"))
        self.assertEqual(reader.call_count,6)  # 3 bounded batches, two literal queries each
        self.assertTrue(all(len(call.args)<=38 for call in reader.call_args_list))

    def test_replacement_commit_and_graft_or_environment_override_hold(self):
        compatible=self.nextsha;self.update_target("src/A.cs","incompatible real blob")
        self.git(self.newroot,"replace",self.nextsha,compatible)
        try:
            enabled=dict(os.environ);enabled.pop("GIT_NO_REPLACE_OBJECTS",None)
            shown=subprocess.check_output(["git","-C",str(self.newroot),"show",self.nextsha+":src/A.cs"],env=enabled)
            raw=subprocess.check_output(["git","--no-replace-objects","-C",str(self.newroot),"show",self.nextsha+":src/A.cs"])
            self.assertNotEqual(shown,raw);self.assertEqual(shown,b"class A {}")
            with self.assertRaisesRegex(plan.Refusal,"WATCH_GIT_REPLACE_REFS_DENIED"):self.roll()
        finally:self.git(self.newroot,"replace","-d",self.nextsha)
        graft=self.repo/".git/info/grafts";graft.write_text("# synthetic graft\n",encoding="utf-8")
        try:
            with self.assertRaisesRegex(plan.Refusal,"WATCH_GIT_GRAFTS_DENIED"):self.roll()
        finally:graft.unlink()
        with patch.dict(os.environ,{"GIT_REPLACE_REF_BASE":"refs/other-replacements/"}), self.assertRaisesRegex(plan.Refusal,"WATCH_GIT_ENV_OVERRIDE_DENIED"):self.roll()
        self.assert_old()

    def test_generic_change_after_card_projection_cap_is_detected(self):
        path="docs/DEVTOOLS_TODO.md";text=(self.newroot/path).read_text(encoding="utf-8")
        self.update_target(path,text.replace("tail alpha","tail bravo"))
        old=plan.read_task_cards(self.repo,self.sha,self.active)["DEV-TEST-STAND-02"]
        new=plan.read_task_cards(self.newroot,self.nextsha,self.active)["DEV-TEST-STAND-02"]
        self.assertEqual(w.card_identity(old),w.card_identity(new))
        self.assertNotEqual(w.full_card_digest(self.old,"DEV-TEST-STAND-02",old,{}),
                            w.full_card_digest(self.new,"DEV-TEST-STAND-02",new,{}))
        with self.assertRaisesRegex(plan.Refusal,"WATCH_TASK_CARD_CHANGED"):self.roll()
        self.assert_old()

    def test_runtime_policy_change_blocks_even_when_no_claim_scope_changes(self):
        self.update_target("tools/gmc-forge/dispatch/plan.py","modified gate policy")
        with self.assertRaisesRegex(plan.Refusal,"WATCH_RUNTIME_POLICY_CHANGED_RESTART_REQUIRED"):self.roll()
        self.assert_old()

    def test_todo_parser_change_blocks_even_when_no_claim_scope_changes(self):
        self.update_target("tools/local-qa/todo_queue.py","modified TODO parser")
        with self.assertRaisesRegex(plan.Refusal,"WATCH_RUNTIME_POLICY_CHANGED_RESTART_REQUIRED"):self.roll()
        self.assert_old()

    def test_slow_graph_proof_does_not_lock_concurrent_acquire_release(self):
        entered=threading.Event();proceed=threading.Event()
        def slow(target,active):
            entered.set();self.assertTrue(proceed.wait(6));return self.proof(target,active)
        with ThreadPoolExecutor(max_workers=2) as pool:
            rolling=pool.submit(self.roll,graph_check=slow)
            try:
                self.assertTrue(entered.wait(20))
                start=time.monotonic()
                receipt=self.request(self.old,"pc2","acquire",candidate=self.candidate("CTX-009","acceptance","tests/Race2.cs"))
                self.assertEqual(receipt["status"],"ACQUIRED")
                prior=self.receipts[0]
                self.assertEqual(self.request(self.old,"pc2","release",id=prior["id"],claimId=prior["claimId"])["status"],"RELEASED")
                self.assertLess(time.monotonic()-start,2.0) # far below the deliberately blocked proof
            finally:proceed.set()
            with self.assertRaisesRegex(plan.Refusal,"WATCH_CLAIMS_CHANGED_RETRY_LATER"):rolling.result(timeout=20)
        self.assertEqual(w.durable_pin(self.db),self.sha)
        _,active=w.read_snapshot(self.old);self.assertIn(receipt["claimId"],[r["claimId"] for r in active]);self.assertEqual(len(active),4)

    def test_graph_proof_artifact_race_refuses_cas(self):
        original=w.prove_compatibility
        def changed(*args,**kw):
            result=original(*args,**kw);self.proof_file.write_text("changed proof",encoding="utf-8");return result
        with patch.object(w,"prove_compatibility",side_effect=changed), self.assertRaisesRegex(plan.Refusal,"WATCH_PROOF_ARTIFACT_CHANGED"):self.roll()
        self.assert_old()

    def test_group_recovery_at_same_pin_but_watch_cannot_roll_or_prepare(self):
        members=[self.candidate(id,"acceptance","docs/S1_ACCEPTANCE.md") for id in ("542","A1005")]
        def proof(root,index,sha,rows):
            return [c.group_member_proof(row,{"ok":True,"checkboxStates":["unchecked"],
                        "sourceRecord":{"file":"docs/S1_ACCEPT_A1000.md"},
                        "acceptanceLocator":{"id":row["id"],"indexFile":"docs/S1_ACCEPTANCE.md","indexLine":1,
                            "anchor":"s01-accept-"+row["id"].lower(),"anchorLine":1,"lastLine":3,"checklistCount":1,
                            "criterionBlockSha256":c.value_digest(row["id"])}}) for row in rows]
        self.old.group_verify=proof;self.old.experimental_groups=True
        receipt=self.old.request("pc2",self.tokens["pc2"],c.group_request(self.sha,"group-acquire",candidates=members))
        self.assertEqual(receipt["status"],"GROUP_ACQUIRED",receipt)
        with self.assertRaisesRegex(plan.Refusal,"GROUP_PROTOCOL_REQUIRED"):w.read_snapshot(self.old)
        self.assertEqual(len(w.recovery_members(self.old)),6)
        with closing(sqlite3.connect(self.db)) as db: before=w.raw_rows(db)
        watcher=w.HostWatch(self.repo,self.targets,self.cache,15,prepare=True,probe=lambda _:self.nextsha)
        server=SimpleNamespace(claims=self.old)
        with patch.object(w,"prepare_host") as prepare, self.assertRaisesRegex(plan.Refusal,"GROUP_PUBLICATION_PHASE_NOT_AVAILABLE"):
            watcher.tick(server)
        prepare.assert_not_called()
        self.assertIs(server.claims,self.old)
        self.assertEqual(w.durable_pin(self.db),self.sha)
        # Reconstruct the exact durable listener without the experimental
        # acquire flag. Startup must recover the group rather than retire it
        # or fail to serve all requests after a restart.
        grants=self.home/"group-grants.json"
        grants.write_text(json.dumps({"owners":{k:{"token":v,"domains":["acceptance","forge"]} for k,v in self.tokens.items()}}),encoding="utf-8")
        actual=c.Claims
        def factory(*args,**kw):
            return actual(*args,**kw,index_verify=lambda *_:True)
        with patch.object(c,"Claims",side_effect=factory):
            restarted=watcher.bootstrap(str(self.repo),self.sha,str(self.db),str(self.index),str(grants))
        self.assertFalse(restarted.experimental_groups)
        self.assertEqual(len(w.recovery_members(restarted)),6)
        header=restarted.request("pc2",self.tokens["pc2"],c.group_request(self.sha))
        self.assertEqual((header["reservationCount"],header["taskCount"]),(5,6))
        with closing(sqlite3.connect(self.db)) as db:self.assertEqual(w.raw_rows(db),before)
        payload={k:receipt[k] for k in ("groupClaimId","memberIds","receiptDigest")}
        result=restarted.request("pc2",self.tokens["pc2"],c.group_request(self.sha,"group-cancel",**payload))
        self.assertEqual(result["status"],"GROUP_CANCELLED_NOT_ACCEPTED")
        self.assertEqual(w.read_snapshot(restarted)[0],self.before)
        self.assertEqual(w.durable_pin(self.db),self.sha)

    def test_actual_serve_bootstrap_with_retired_old_checkout_and_index(self):
        self.roll()
        # Independent miniature synthetic target/source objects, not a real host.
        independent=self.home/"independent";source=self.home/"source"
        for path,origin in ((independent,self.newroot),(source,self.newroot)):
            self.git(self.home,"clone","--quiet","--no-hardlinks","--no-checkout",str(origin),str(path))
            self.git(path,"remote","set-url","origin","https://github.com/xBonkx/CSharpGMC.git")
            self.git(path,"checkout","--detach",self.nextsha)
        self.git(self.repo,"worktree","remove","--force",str(self.newroot));independent.rename(self.newroot)
        def clear_readonly(fn,path,error):
            if not isinstance(error,PermissionError):raise error
            os.chmod(path,stat.S_IWRITE|stat.S_IREAD);fn(path)
        shutil.rmtree(self.repo,onexc=clear_readonly);self.assertFalse(self.repo.exists())
        missing_index=self.home/"retired-index.json";self.assertFalse(missing_index.exists())
        grants=self.home/"grants.json";grants.write_text(json.dumps({"owners":{k:{"token":v,"domains":["acceptance","forge"]} for k,v in self.tokens.items()}}),encoding="utf-8")
        watcher=w.HostWatch(source,self.targets,self.cache,15,graph_check=self.proof,
                            policy_check=lambda target:w.runtime_policy_matches(target,installed_root=target.root))
        observed=[]
        @contextmanager
        def server(registry,*_):
            observed.append(registry)
            yield SimpleNamespace(serve_forever=lambda:None)
        with patch.object(w,"HostWatch",return_value=watcher),patch.object(watcher,"start"),patch.object(watcher,"stop"), patch.object(c,"resolve_rollover_index",return_value=(self.index,self.graph_sha)),patch.object(c,"make_server",side_effect=server):
            rc=c.main(["serve","--repo",str(self.repo),"--sha",self.sha,"--db",str(self.db),"--index",str(missing_index),
                       "--grants",str(grants),"--watch-source",str(source),"--watch-targets",str(self.targets),"--watch-cache-home",str(self.cache)])
        self.assertEqual(rc,0);self.assertEqual(len(observed),1);self.assertEqual(observed[0].sha,self.nextsha)
        self.assertEqual(w.read_snapshot(observed[0])[0],self.before)

    def test_exact_graph_proof_and_new_direct_overlap_fail_closed(self):
        target=self.new;target.watch_graph_sha="a"*64
        class Store:
            graph_digest="a"*64
            def __init__(self,*args,**kw): pass
            def verify_workspace(self,*args): pass
            @contextmanager
            def batch_snapshot(self): yield
            def provenance_result(self):return {"indexedAtSha":target.sha,"verifiedRepoSha":target.sha}
            def query(self,*args):return {"repoSha":target.sha}
        with patch.object(plan,"IndexStore",Store),patch.object(plan,"semantic_scope",return_value={"ok":True}) as check:
            self.assertTrue(w.verify_graph(target,self.active));self.assertEqual(check.call_count,4)
        with patch.object(plan,"IndexStore",Store),patch.object(plan,"semantic_scope",return_value={"ok":False,"reason":"DIRECT_IMPACT_OUTSIDE_CONFIRMED_SCOPE"}):
            with self.assertRaisesRegex(plan.Refusal,"WATCH_SEMANTIC_SCOPE_NOT_REVALIDATED"):w.verify_graph(target,self.active)
        target.watch_graph_sha="b"*64
        with patch.object(plan,"IndexStore",Store),patch.object(plan,"semantic_scope") as check:
            with self.assertRaisesRegex(plan.Refusal,"WATCH_NEW_GRAPH_NOT_EXACT"):w.verify_graph(target,self.active)
            check.assert_not_called()
        self.assert_old()


class GroupPublicationTests(unittest.TestCase):
    git=staticmethod(CompatibleWatchTests.git)
    commit=CompatibleWatchTests.commit
    registry=CompatibleWatchTests.registry
    candidate=CompatibleWatchTests.candidate
    request=CompatibleWatchTests.request

    def setUp(self):
        CompatibleWatchTests.setUp(self)
        # Reuse the same synthetic registry and real temporary Git fixtures.
        # Release only this test's two IDs before taking their group.
        for receipt in self.receipts:
            if receipt["id"] in {"541","A1004"}:
                self.assertEqual(self.request(self.old,"pc2","release",id=receipt["id"],claimId=receipt["claimId"])["status"],"RELEASED")
        self.surviving=w.read_snapshot(self.old)[0]
        import pairing
        self.private=pairing.restricted_directory(self.home/"review-private",self.repo)
        # Windows temp-directory ownership is host dependent (for example
        # BUILTIN Administrators despite a restricted DACL). Test only the
        # fixture boundary here; the production owner/ACL verifier is NOT
        # relaxed. A separate negative test replaces this seam with ACL deny.
        private_mock=patch("claims_client.private_verifier",side_effect=self.synthetic_private_verifier)
        private_mock.start();self.addCleanup(private_mock.stop)
        new_db=self.private/"claims.sqlite";self.db.replace(new_db);self.db=new_db
        self.old=c.Claims(self.repo,self.sha,self.db,self.index,self.auth,verify=lambda *_:True)
        self.new=c.Claims(self.newroot,self.nextsha,self.db,self.index,self.auth,verify=lambda *_:True)
        self.adoption=synthetic_v2_adopt(self.old)
        self.rows=[]
        for ident,detail in (("541","docs/S1_ACCEPT_500.md"),("A1004","docs/S1_ACCEPT_A1000.md")):
            row=self.candidate(ident,"acceptance",w.PUBLICATION_INDEX)
            row["writePaths"].append(detail);self.rows.append(row)
        self.old.experimental_groups=True
        self.old.group_verify=self.canonical_fixture
        self.receipt=self.old.request("pc2",self.tokens["pc2"],c.group_request(self.sha,"group-acquire",candidates=self.rows))
        self.assertEqual(self.receipt["status"],"GROUP_ACQUIRED",self.receipt)
        self.group=next(u for u in w.read_recovery_units(self.old) if u["kind"]==c.GROUP_KIND)
        self.pubroot=self.targets/"publication-target"
        self.git(self.repo,"worktree","add","--detach",str(self.pubroot),self.sha)
        # Exact byte-removal of these two simple old blocks.
        for path in w.PUBLICATION_DOCS:
            raw=(self.pubroot/path).read_bytes()
            remove=set()
            for member in self.group["members"]:
                loc=member["locator"]
                if path==w.PUBLICATION_INDEX:remove.add(loc["indexLine"])
                if path==member["detailFile"]:remove.update(range(loc["anchorLine"],loc["lastLine"]+1))
            (self.pubroot/path).write_bytes(b"".join(line for i,line in enumerate(raw.splitlines(keepends=True),1) if i not in remove))
        self.commit(self.pubroot,"acceptance document-only candidate")
        self.pubsha=self.git(self.pubroot,"rev-parse","HEAD")
        self.pub=c.Claims(self.pubroot,self.pubsha,self.db,self.index,self.auth,verify=lambda *_:True)
        self.pub.watch_graph_sha=self.graph_sha
        self.tree=self.git(self.pubroot,"rev-parse","HEAD^{tree}")
        self.remote_sha=self.sha
        self.approval=self.write_review()

    def synthetic_private_verifier(self,folder,repo,pairing):
        from claims_client import ClientRefusal
        if folder!=self.private or repo!=self.repo:
            raise ClientRefusal("CLAIMS_PRIVATE_ACL_UNVERIFIED")
        def verify(path,directory=False):
            if (path.resolve(strict=True)!=path or path.is_symlink() or getattr(path,"is_junction",lambda:False)()
                or (directory and (path!=folder or not path.is_dir()))
                or (not directory and (path.parent!=folder or not path.is_file()))):
                raise ClientRefusal("CLAIMS_PRIVATE_ACL_UNVERIFIED")
        return verify

    def canonical_fixture(self,root,index,sha,rows):
        # Actual canonical locators and exact criterion hashes; only the
        # Roslyn proof is a synthetic fixture for these SQLite/Git tests.
        data={path:w.publication_lines(w.publication_blob(self.old,path)[1])[2] for path in w.PUBLICATION_DOCS}
        locators,_,_=w.publication_locators(data)
        proofs=[]
        for row in rows:
            loc=locators[row["id"]]
            locator={k:loc[k] for k in ("id","indexLine","anchor","anchorLine","lastLine")}
            locator.update(indexFile=w.PUBLICATION_INDEX,checklistCount=len(loc["checks"]),
                           criterionBlockSha256=w.publication_block_digest(loc,data[loc["file"]]))
            proofs.append(c.group_member_proof(row,{"ok":True,"checkboxStates":["unchecked"],
                           "sourceRecord":{"file":loc["file"]},"acceptanceLocator":locator}))
        return proofs

    def write_private(self,path,value):
        import pairing
        data=c.exact_json(value).encode("ascii")
        with os.fdopen(pairing.create_private_file(path),"wb") as stream:stream.write(data)
        return hashlib.sha256(data).hexdigest()

    def write_review(self):
        authorization="Sentinel_group_review_fixture"
        evidence=[]
        for member in self.group["members"]:
            ident=member["candidate"]["id"];criterion=member["locator"]["criterionBlockSha256"]
            name=f"evidence-{ident}.json"
            artifact={"schemaVersion":1,"authorizationId":authorization,"repository":c.REPO_ID,"id":ident,
                      "groupClaimId":self.receipt["groupClaimId"],"receiptDigest":self.receipt["receiptDigest"],
                      "criterionBlockSha256":criterion,"testedRepoSha":self.pubsha,"testedTree":self.tree,
                      "outcome":"PASS","checks":[{"name":"synthetic addressed witness","outcome":"PASS","witness":"test fixture pass"}]}
            digest=self.write_private(self.private/name,artifact)
            evidence.append({"id":ident,"criterionBlockSha256":criterion,"evidenceFile":name,"evidenceSha256":digest})
        path=self.private/"group-review.json"
        self.write_private(path,{"schemaVersion":1,"authorizationId":authorization,"authorizationKind":"host_reviewed_group_acceptance",
                                 "repository":c.REPO_ID,"repoSha":self.sha,"owner":"pc2","groupClaimId":self.receipt["groupClaimId"],
                                 "receiptDigest":self.receipt["receiptDigest"],"targetRepoSha":self.pubsha,"targetTree":self.tree,
                                 "memberEvidence":evidence})
        return path

    def graph(self,target,active):
        self.assertEqual(target.sha,self.pubsha)
        self.assertEqual({row["id"] for row in active},{"DEV-TEST-STAND-02","CTX-002"})
        return True

    def policy(self,target):
        return w.runtime_policy_matches(target,installed_root=self.repo)

    def prepare(self):
        return w.prepare_group_publication(self.old,self.pub,self.approval,published=lambda:self.remote_sha,
                                            graph_check=self.graph,policy_check=self.policy)

    def attempt(self):
        return w.record_group_publish_attempt(self.old,self.pub,published=lambda:self.remote_sha,
                                              graph_check=self.graph,policy_check=self.policy)

    def abort(self,confirmed=True,published=None):
        return w.abort_group_publication(self.old,self.pub,no_external_attempt_confirmed=confirmed,
                                         published=published or (lambda:self.remote_sha),
                                         graph_check=self.graph,policy_check=self.policy)

    def finalize(self,graph=None):
        return w.finalize_group_publication(self.old,self.pub,published=lambda:self.remote_sha,
                                             graph_check=graph or self.graph,policy_check=self.policy)

    def query(self,registry):
        return registry.request("pc2",self.tokens["pc2"],c.group_request(registry.sha,"group-publication-status",
                 groupClaimId=self.receipt["groupClaimId"],receiptDigest=self.receipt["receiptDigest"]))

    def test_publication_exact_prepare_pending_freeze_finalize_and_historical_receipt(self):
        proof=w.prove_group_document_removal(self.old,self.pub,self.group)
        self.assertEqual({m["id"] for m in proof["members"]},{"541","A1004"})
        prepared=self.prepare();self.assertEqual(prepared["status"],"PUBLISH_PENDING")
        self.assertEqual(self.query(self.old)["current"],prepared)
        raw,_,_,generation=w.publication_state(self.old)
        self.assertEqual(prepared["frozenGeneration"],generation)
        self.assertEqual(prepared["frozenRowsDigest"],c.raw_scope_digest(raw))
        cancel={k:self.receipt[k] for k in ("groupClaimId","memberIds","receiptDigest")}
        self.assertEqual(self.old.request("pc2",self.tokens["pc2"],c.group_request(self.sha,"group-cancel",**cancel))["reason"],"GROUP_PUBLICATION_PENDING")
        self.assertEqual(w.durable_pin(self.db),self.sha)
        with self.assertRaisesRegex(plan.Refusal,"GROUP_PUBLICATION_ATTEMPT_REQUIRED"):self.finalize()
        attempt=self.attempt();self.assertEqual(attempt["status"],"PUBLISH_ATTEMPT_RECORDED")
        self.assertEqual(self.query(self.old)["attempt"],attempt)
        with self.assertRaisesRegex(plan.Refusal,"GROUP_PUBLICATION_ATTEMPT_ALREADY_RECORDED"):self.attempt()
        with self.assertRaisesRegex(plan.Refusal,"GROUP_PUBLICATION_ATTEMPT_EXISTS_ABORT_DENIED"):self.abort()
        with self.assertRaisesRegex(plan.Refusal,"GROUP_PUBLICATION_REMOTE_NOT_TARGET"):self.finalize()
        self.remote_sha=self.pubsha
        final=self.finalize();self.assertEqual(final["status"],"GROUP_PUBLISHED")
        self.assertEqual(final["generationAfter"],final["generationBefore"]+3)
        self.assertEqual(final["generationBefore"],prepared["frozenGeneration"])
        self.assertEqual(final["previousRowsDigest"],prepared["frozenRowsDigest"])
        for bad in (dict(final,generationBefore=final["generationBefore"]+1,generationAfter=final["generationAfter"]+1),
                    dict(final,previousRowsDigest="0"*64)):
            with self.assertRaisesRegex(plan.Refusal,"GROUP_PUBLICATION_TERMINAL_UNVERIFIED"):
                c.verify_publication_terminal(bad,prepared,attempt)
        self.assertEqual(w.read_snapshot(self.pub)[0],self.surviving)
        self.assertEqual(w.durable_header(self.db),(self.pubsha,2))
        with closing(self.pub.connect()) as db:self.assertEqual(c.registry_adoption_history(db,self.db),self.adoption)
        # Lost ACK: reconstruct the new listener at the durable pin and query
        # the historical exact receipt; no second write or publication.
        restarted=c.Claims(self.pubroot,self.pubsha,self.db,self.index,self.auth)
        recovered=self.query(restarted)
        self.assertEqual(recovered["prepared"],prepared);self.assertEqual(recovered["current"],final)
        self.assertEqual(recovered["attempt"],attempt)
        self.assertEqual(final["attemptDigest"],attempt["attemptDigest"])
        self.assertEqual(w.read_snapshot(restarted)[0],self.surviving)
        self.assertEqual(self.query(self.old)["status"],"HOLD")

    def test_publication_aba_same_raw_rows_during_graph_proof_holds(self):
        self.prepare();self.attempt();self.remote_sha=self.pubsha
        before=w.read_recovery_units(self.old)
        def aba(target,active):
            with closing(sqlite3.connect(self.db,isolation_level=None)) as db:
                row=self.candidate("BUG-99","acceptance","src/Unrelated.cs")
                payload=json.dumps(dict(plan.scope(self.repo,row,claim=True),scopeConfirmed=True),separators=(",",":"))
                db.execute("INSERT INTO claims VALUES (?,?)",("f"*32,payload))
                db.execute("DELETE FROM claims WHERE claim_id=?",("f"*32,))
            return self.graph(target,active)
        with self.assertRaisesRegex(plan.Refusal,"GROUP_PUBLICATION_GENERATION_OR_SCOPE_CHANGED"):self.finalize(aba)
        self.assertEqual(w.read_recovery_units(self.old),before)
        self.assertEqual(w.durable_pin(self.db),self.sha)
        self.assertEqual(self.query(self.old)["current"]["status"],"PUBLISH_PENDING")
        # No retry may silently bless a new baseline, even after restart.
        restarted=c.Claims(self.repo,self.sha,self.db,self.index,self.auth,experimental_groups=True)
        self.old=restarted
        with self.assertRaisesRegex(plan.Refusal,"GROUP_PUBLICATION_FROZEN_SCOPE_CHANGED"):self.finalize()
        self.assertEqual(w.durable_pin(self.db),self.sha)
        self.assertEqual(self.query(self.old)["current"]["status"],"PUBLISH_PENDING")

    def test_publication_frozen_baseline_rejects_aba_before_finalizer(self):
        prepared=self.prepare();self.attempt()
        before=w.publication_state(self.old)
        with closing(sqlite3.connect(self.db,isolation_level=None)) as db:
            row=self.candidate("BUG-98","acceptance","src/Unrelated.cs")
            payload=json.dumps(dict(plan.scope(self.repo,row,claim=True),scopeConfirmed=True),separators=(",",":"))
            db.execute("INSERT INTO claims VALUES (?,?)",("f"*32,payload))
            db.execute("DELETE FROM claims WHERE claim_id=?",("f"*32,))
        after=w.publication_state(self.old)
        self.assertEqual(after[:3],before[:3])
        self.assertGreater(after[3],prepared["frozenGeneration"])
        self.remote_sha=self.pubsha
        with self.assertRaisesRegex(plan.Refusal,"GROUP_PUBLICATION_FROZEN_SCOPE_CHANGED"):self.finalize()
        self.assertEqual(self.query(self.old)["current"],prepared)
        self.assertEqual(w.durable_pin(self.db),self.sha)

    def test_publication_failure_after_terminal_marker_and_pin_rolls_back_everything(self):
        prepared=self.prepare();self.attempt();self.remote_sha=self.pubsha
        before=w.publication_state(self.old)
        actual=c.publication_history;reached=[]
        def fail_after_writes(db,cid):
            pin=db.execute("SELECT sha FROM registry WHERE singleton=1").fetchone()[0]
            if pin==self.pubsha:
                terminal=db.execute("SELECT receipt FROM group_publication_terminals WHERE claim_id=?",(cid,)).fetchone()
                marker=db.execute("SELECT payload FROM claims WHERE claim_id=?",(cid,)).fetchone()
                self.assertIsNotNone(terminal);self.assertIsNone(marker)
                self.assertEqual(c.publication_generation(db),prepared["frozenGeneration"]+3)
                reached.append(cid)
                plan.fail("SYNTHETIC_FAIL_AFTER_PUBLICATION_WRITES")
            return actual(db,cid)
        with patch.object(c,"publication_history",side_effect=fail_after_writes),self.assertRaisesRegex(plan.Refusal,"SYNTHETIC_FAIL_AFTER_PUBLICATION_WRITES"):
            self.finalize()
        self.assertEqual(reached,[self.receipt["groupClaimId"]])
        self.assertEqual(w.publication_state(self.old),before)
        self.assertEqual(w.durable_pin(self.db),self.sha)
        self.assertEqual(self.query(self.old)["current"],prepared)
        with closing(sqlite3.connect(self.db,isolation_level=None)) as db:
            self.assertIsNone(db.execute("SELECT receipt FROM group_publication_terminals WHERE claim_id=?",(self.receipt["groupClaimId"],)).fetchone())
        # A truly rolled-back transaction has not changed the frozen baseline.
        self.assertEqual(self.finalize()["status"],"GROUP_PUBLISHED")

    def test_publication_abort_pre_attempt_is_exact_terminal_and_preserves_survivors(self):
        prepared=self.prepare()
        before=w.publication_state(self.old)
        with self.assertRaisesRegex(plan.Refusal,"GROUP_PUBLICATION_NO_EXTERNAL_ATTEMPT_CONFIRMATION_REQUIRED"):
            self.abort(False)
        self.remote_sha=self.pubsha
        with self.assertRaisesRegex(plan.Refusal,"GROUP_PUBLICATION_REMOTE_NOT_OLD_PIN"):self.abort()
        self.remote_sha=self.sha
        self.assertEqual(w.publication_state(self.old),before)
        result=self.abort()
        self.assertEqual(result["status"],"GROUP_PUBLICATION_ABORTED_NOT_ACCEPTED")
        self.assertIsNone(result["attemptDigest"])
        self.assertEqual(result["generationAfter"],prepared["frozenGeneration"]+2)
        self.assertEqual(w.durable_pin(self.db),self.sha)
        self.assertEqual(w.read_snapshot(self.old)[0],self.surviving)
        self.assertEqual(self.query(self.old)["current"],result)
        self.assertIsNone(self.query(self.old)["attempt"])
        with self.assertRaisesRegex(plan.Refusal,"GROUP_PUBLICATION_PENDING_TARGET_REQUIRED"):self.attempt()

    def test_publication_abort_remote_changes_under_cas_preserves_pending(self):
        prepared=self.prepare()
        before=w.publication_state(self.old)
        remote=iter((self.sha,self.pubsha))
        with self.assertRaisesRegex(plan.Refusal,"GROUP_PUBLICATION_REMOTE_NOT_OLD_PIN"):
            self.abort(published=lambda:next(remote))
        self.assertEqual(w.publication_state(self.old),before)
        self.assertEqual(self.query(self.old)["current"],prepared)
        self.assertIsNone(self.query(self.old)["attempt"])

    def test_publication_unknown_attempt_survives_restart_and_denies_abort(self):
        prepared=self.prepare();attempt=self.attempt()
        self.old=c.Claims(self.repo,self.sha,self.db,self.index,self.auth,experimental_groups=True)
        self.assertEqual(self.query(self.old)["current"],prepared)
        self.assertEqual(self.query(self.old)["attempt"],attempt)
        with self.assertRaisesRegex(plan.Refusal,"GROUP_PUBLICATION_ATTEMPT_ALREADY_RECORDED"):self.attempt()
        with self.assertRaisesRegex(plan.Refusal,"GROUP_PUBLICATION_ATTEMPT_EXISTS_ABORT_DENIED"):self.abort()
        with self.assertRaisesRegex(plan.Refusal,"GROUP_PUBLICATION_REMOTE_NOT_TARGET"):self.finalize()
        self.assertEqual(w.durable_pin(self.db),self.sha)

    def test_publication_orphan_attempt_holds(self):
        with closing(sqlite3.connect(self.db,isolation_level=None)) as db:
            db.execute("INSERT INTO group_publication_attempts VALUES (?,?)",("f"*32,"{}"))
        self.assertEqual(self.query(self.old)["reason"],"GROUP_PUBLICATION_ORPHAN_ATTEMPT")

    @contextmanager
    def host_cli_seams(self):
        # Actual host config/SQLite/Git proof path; only Roslyn and actual
        # configured origin query are replaced by synthetic exact witnesses.
        policy=w.runtime_policy_matches
        with patch.object(c,"resolve_rollover_index",return_value=(self.index,self.graph_sha)), \
             patch.object(c,"verified_index_pin",return_value=True), \
             patch.object(w,"runtime_policy_matches",side_effect=lambda target:policy(target,installed_root=self.repo)), \
             patch.object(w,"verify_graph",side_effect=self.graph), \
             patch.object(w,"published_main",side_effect=lambda *a,**k:self.remote_sha):
            yield

    def host_config(self,registry=None,reserve=False):
        grants=self.private/"host-grants.json"
        if not grants.exists():
            self.write_private(grants,{"owners":{owner:{"token":token,"domains":sorted(domains)}
                                               for owner,(token,domains) in self.auth.items()}})
        cfg={"schemaVersion":2,"repository":c.REPO_ID,"mode":"reviewed_host_group_reservation_v2" if reserve else "reviewed_host_group_publication_v2",
             "repoSha":self.sha,"owner":"pc2","registryFile":(registry or self.db).name,
             "grantsFile":grants.name,"cacheHome":str(self.cache)}
        if reserve:
            cfg.update(authorizationId="Sentinel_reserve_host_fixture",candidates=self.rows)
        else:
            cfg.update(targetRepo=str(self.pubroot),targetRepoSha=self.pubsha,
                       groupClaimId=self.receipt["groupClaimId"],receiptDigest=self.receipt["receiptDigest"],
                       approvalFile=self.approval.name)
        path=self.private/("host-reserve.json" if reserve else "host-publish.json")
        self.write_private(path,cfg)
        return path,cfg

    def test_host_cli_publish_exact_config_sequence_and_readonly_reconcile(self):
        path,_=self.host_config()
        def run(action,**kw):return w.run_group_publication_cli(action,self.repo,self.sha,path,**kw)
        # Old ordinary scope parser cannot interpret the discriminator.
        with self.assertRaises(plan.Refusal):plan.scope(self.repo,self.group,claim=True)
        with self.host_cli_seams():
            self.assertEqual(run("group-publish-status")["status"],"GROUP_HOST_PUBLICATION_NOT_PREPARED")
            self.assertEqual(run("group-publish-reconcile")["reason"],"PREPARE_REQUIRED")
            prepared=run("group-publish-prepare")
            digest=prepared["prepareDigest"]
            before=w.publication_state(self.old)
            self.assertEqual(run("group-publish-reconcile")["reason"],"NOT_ATTEMPTED_REMOTE_OLD")
            with self.assertRaisesRegex(plan.Refusal,"GROUP_PUBLICATION_EXACT_PREPARE_DIGEST_REQUIRED"):
                run("group-publish-attempt",prepare_digest="0"*64)
            self.assertEqual(w.publication_state(self.old),before)
            attempt=run("group-publish-attempt",prepare_digest=digest)
            self.assertEqual(attempt["status"],"PUBLISH_ATTEMPT_RECORDED")
            unknown=run("group-publish-reconcile")
            self.assertEqual((unknown["status"],unknown["reason"]),("HOLD","GROUP_PUBLICATION_ATTEMPT_OUTCOME_UNKNOWN"))
            self.assertEqual(w.publication_state(self.old),before)  # attempt metadata only, no claim or pin mutation
            with self.assertRaisesRegex(plan.Refusal,"GROUP_PUBLICATION_ATTEMPT_EXISTS_ABORT_DENIED"):
                run("group-publish-abort",prepare_digest=digest,no_external_attempt_confirmed=True)
            self.remote_sha=self.pubsha
            self.assertEqual(run("group-publish-reconcile")["reason"],"EXACT_TARGET_OBSERVED_FINALIZE_ONLY")
            result=run("group-publish-finalize",prepare_digest=digest)
            self.assertEqual(result["status"],"GROUP_PUBLISHED")
            self.assertEqual(run("group-publish-status")["current"],result)
            self.assertEqual(run("group-publish-reconcile")["reason"],"PUBLISHED_EXACT_RECEIPT")
            with self.assertRaisesRegex(plan.Refusal,"GROUP_HOST_PUBLICATION_PIN_CHANGED_RECONCILE"):
                run("group-publish-finalize",prepare_digest=digest)
        self.assertEqual(w.read_snapshot(self.pub)[0],self.surviving)

    def test_host_cli_reserve_status_and_exact_cancel_uses_existing_synthetic_registry(self):
        # This is an isolated temp claims-registry fixture, not a product DB.
        reg=self.private/"host-reserve-fixture.sqlite"
        registry=c.Claims(self.repo,self.sha,reg,self.index,self.auth)
        registry.initialize();synthetic_v2_adopt(registry)
        path,_=self.host_config(registry=reg,reserve=True)
        def run(action,**kw):return w.run_group_publication_cli(action,self.repo,self.sha,path,**kw)
        def proof(registry,candidates,deadline):return self.canonical_fixture(registry.root,registry.index,registry.sha,candidates)
        with self.host_cli_seams(),patch.object(c.Claims,"_group_proofs",autospec=True,side_effect=proof):
            self.assertEqual(run("group-reserve-status")["status"],"GROUP_HOST_RESERVATION_NOT_RECORDED")
            result=run("group-reserve")
            self.assertEqual(result["status"],"GROUP_ACQUIRED",result)
            status=run("group-reserve-status")
            self.assertEqual(status["current"],result)
            self.assertEqual(status["review"]["authorizationId"],"Sentinel_reserve_host_fixture")
            self.assertEqual(run("group-reserve")["reason"],"GROUP_HOST_EXISTING_GROUP_HOLD")
            with self.assertRaisesRegex(plan.Refusal,"GROUP_HOST_EXACT_RESERVATION_REQUIRED"):
                run("group-reserve-cancel",group_claim_id=result["groupClaimId"],receipt_digest="0"*64)
            cancelled=run("group-reserve-cancel",group_claim_id=result["groupClaimId"],receipt_digest=result["receiptDigest"])
            self.assertEqual(cancelled["status"],"GROUP_CANCELLED_NOT_ACCEPTED")
            self.assertEqual(run("group-reserve-status")["current"],cancelled)
            self.assertEqual(run("group-reserve")["reason"],"GROUP_HOST_REVIEW_ALREADY_CONSUMED")
            registry=c.Claims(self.repo,self.sha,reg,self.index,self.auth)
            self.assertEqual(w.read_recovery_units(registry),[])
        self.assertEqual(w.durable_pin(self.db),self.sha)
        self.assertEqual(self.query(self.old)["status"],"HOLD")

    def test_host_reserve_post_remote_mutations_rollback_before_receipts(self):
        # All paths and registry here belong to this temporary synthetic stand.
        # The second real remote-seam call occurs INSIDE BEGIN IMMEDIATE after
        # the previous graph proof. The final guard must not trust that proof.
        reg=self.private/"host-reserve-cas-fixture.sqlite"
        registry=c.Claims(self.repo,self.sha,reg,self.index,self.auth)
        registry.initialize();synthetic_v2_adopt(registry)
        path,_=self.host_config(registry=reg,reserve=True)
        grants_path=self.private/"host-grants.json"
        originals={name:name.read_bytes() for name in (path,grants_path,self.index,self.proof_file,self.repo/"README.md")}
        raw_db_identity=w.host_file_identity
        from claims_client import ClientRefusal
        normal_verifier=self.synthetic_private_verifier
        def proof(registry,candidates,deadline):return self.canonical_fixture(registry.root,registry.index,registry.sha,candidates)
        for attack in ("dirty","head","index-flags","graph","graph-proof","config","grants","db-identity","acl"):
            with self.subTest(attack=attack):
                calls=[];state={"changed":False}
                def remote(*args,**kwargs):
                    calls.append(True)
                    if len(calls)==2:
                        state["changed"]=True
                        if attack=="dirty":(self.repo/"README.md").write_bytes(b"dirty after remote")
                        elif attack=="head":self.git(self.repo,"checkout","--detach",self.nextsha)
                        elif attack=="index-flags":self.git(self.repo,"update-index","--assume-unchanged","--","docs/S1_ACCEPT_A1000.md")
                        elif attack=="graph":self.index.write_bytes(b"changed graph")
                        elif attack=="graph-proof":self.proof_file.write_bytes(b"changed proof")
                        elif attack=="config":path.write_bytes(originals[path]+b" ")
                        elif attack=="grants":
                            denied=json.loads(originals[grants_path]);del denied["owners"]["pc2"]
                            grants_path.write_bytes(c.exact_json(denied).encode("ascii"))
                        # DB replacement is represented by a stable-file-ID
                        # witness change; Windows SQLite may lock actual rename.
                    return self.sha
                def file_id(file,*,directory=False):
                    ident=raw_db_identity(file,directory=directory)
                    return (*ident[:-1],ident[-1]+1) if attack=="db-identity" and state["changed"] and file==reg else ident
                def verifier(folder,repo,pairing):
                    check=normal_verifier(folder,repo,pairing)
                    def wrapped(file,directory=False):
                        if attack=="acl" and state["changed"] and file==grants_path:
                            raise ClientRefusal("CLAIMS_PRIVATE_ACL_UNVERIFIED")
                        return check(file,directory=directory)
                    return wrapped
                try:
                    with self.host_cli_seams(),patch.object(w,"published_main",side_effect=remote), \
                         patch.object(c.Claims,"_group_proofs",autospec=True,side_effect=proof), \
                         patch.object(w,"host_file_identity",side_effect=file_id), \
                         patch("claims_client.private_verifier",side_effect=verifier):
                        result=w.run_group_publication_cli("group-reserve",self.repo,self.sha,path)
                    self.assertEqual(len(calls),2,result)
                    self.assertEqual(result["status"],"HOLD",result)
                    with closing(sqlite3.connect(reg,isolation_level=None)) as db:
                        self.assertEqual(db.execute("SELECT COUNT(*) FROM claims").fetchone(),(0,),result)
                        if c.group_receipt_schema(db):
                            self.assertEqual(db.execute("SELECT COUNT(*) FROM group_acquire_receipts").fetchone(),(0,))
                            self.assertEqual(db.execute("SELECT COUNT(*) FROM group_host_reviews").fetchone(),(0,))
                    self.assertEqual(w.durable_pin(reg),self.sha)
                finally:
                    if attack=="head":self.git(self.repo,"checkout","--detach",self.sha)
                    if attack=="index-flags":self.git(self.repo,"update-index","--no-assume-unchanged","--","docs/S1_ACCEPT_A1000.md")
                    for file,data in originals.items():
                        if file.read_bytes()!=data:file.write_bytes(data)

    def test_host_cli_config_and_installed_policy_fail_closed(self):
        path,cfg=self.host_config()
        before=w.publication_state(self.old)
        bad=self.private/"bad-host.json"
        self.write_private(bad,dict(cfg,endpoint="https://invalid.invalid"))
        with self.host_cli_seams():
            with self.assertRaisesRegex(plan.Refusal,"GROUP_HOST_CONFIG_SCHEMA_OR_PIN_MISMATCH"):
                w.run_group_publication_cli("group-publish-status",self.repo,self.sha,bad)
        with self.host_cli_seams(),patch.object(w,"runtime_policy_matches",return_value=False):
            with self.assertRaisesRegex(plan.Refusal,"WATCH_RUNTIME_POLICY_UNVERIFIED"):
                w.run_group_publication_cli("group-publish-status",self.repo,self.sha,path)
        with self.host_cli_seams(),patch.object(c,"verified_index_pin",return_value=False):
            with self.assertRaisesRegex(plan.Refusal,"GROUP_HOST_EXACT_INDEX_REQUIRED"):
                w.run_group_publication_cli("group-publish-status",self.repo,self.sha,path)
        self.assertEqual(w.publication_state(self.old),before)

    def test_publication_review_artifacts_rechecked_after_remote_before_prepare(self):
        evidence=self.private/"evidence-541.json"
        originals={self.approval:self.approval.read_bytes(),evidence:evidence.read_bytes()}
        from claims_client import ClientRefusal
        normal_verifier=self.synthetic_private_verifier
        before=w.publication_state(self.old)
        for attack in ("approval-bytes","evidence-bytes","same-bytes-new-file","acl"):
            with self.subTest(attack=attack):
                calls=[];changed=[]
                def remote():
                    calls.append(True)
                    if len(calls)==2:
                        changed.append(True)
                        if attack=="approval-bytes":self.approval.write_bytes(originals[self.approval]+b" ")
                        elif attack=="evidence-bytes":evidence.write_bytes(originals[evidence]+b" ")
                        elif attack=="same-bytes-new-file":
                            replacement=self.private/"replacement-evidence.json"
                            replacement.write_bytes(originals[evidence]);os.replace(replacement,evidence)
                    return self.sha
                def verifier(folder,repo,pairing):
                    check=normal_verifier(folder,repo,pairing)
                    def wrapped(file,directory=False):
                        if attack=="acl" and changed and file==evidence:raise ClientRefusal("CLAIMS_PRIVATE_ACL_UNVERIFIED")
                        return check(file,directory=directory)
                    return wrapped
                try:
                    with patch("claims_client.private_verifier",side_effect=verifier):
                        with self.assertRaises(plan.Refusal):
                            w.prepare_group_publication(self.old,self.pub,self.approval,published=remote,
                                                        graph_check=self.graph,policy_check=self.policy)
                    self.assertEqual(len(calls),2);self.assertEqual(w.publication_state(self.old),before)
                    self.assertEqual(w.durable_pin(self.db),self.sha)
                    with closing(sqlite3.connect(self.db,isolation_level=None)) as db:
                        self.assertEqual(db.execute("SELECT COUNT(*) FROM group_publication_prepares").fetchone(),(0,))
                    self.assertEqual(self.query(self.old)["status"],"HOLD")
                finally:
                    for file,data in originals.items():
                        if file.read_bytes()!=data:file.write_bytes(data)

    def test_publication_review_changed_after_prepare_insert_rolls_back(self):
        evidence=self.private/"evidence-541.json"; data=evidence.read_bytes()
        before=w.publication_state(self.old)
        actual=c.pending_publication;reached=[]
        def changed(db):
            pending=actual(db)
            if pending is not None and not reached:
                reached.append(pending["groupClaimId"]);evidence.write_bytes(data+b" ")
            return pending
        try:
            with patch.object(c,"pending_publication",side_effect=changed),self.assertRaises(plan.Refusal):
                self.prepare()
            self.assertEqual(reached,[self.receipt["groupClaimId"]])
            self.assertEqual(w.publication_state(self.old),before)
            with closing(sqlite3.connect(self.db,isolation_level=None)) as db:
                self.assertEqual(db.execute("SELECT COUNT(*) FROM group_publication_prepares").fetchone(),(0,))
            self.assertEqual(self.query(self.old)["status"],"HOLD")
        finally:evidence.write_bytes(data)

    def test_publication_mutated_evidence_and_unreviewed_target_never_prepare(self):
        # Existing unrelated descendant left intact by the original fixture.
        with self.assertRaisesRegex(plan.Refusal,"GROUP_PUBLICATION_CANONICAL_SET_CHANGED"):
            w.prove_group_document_removal(self.old,self.new,self.group)
        file=self.private/"evidence-541.json"
        file.write_text('{"outcome":"PASS"}',encoding="utf-8")
        with self.assertRaisesRegex(plan.Refusal,"GROUP_PUBLICATION_MEMBER_EVIDENCE_UNVERIFIED"):self.prepare()
        self.assertEqual(w.durable_pin(self.db),self.sha)
        self.assertEqual(self.query(self.old)["status"],"HOLD")
        self.assertEqual(len(w.recovery_members(self.old)),4)

    def test_publication_review_parent_acl_must_be_verified_before_file(self):
        from claims_client import ClientRefusal
        calls=[]
        def verifier(*_):
            def check(path,directory=False):
                calls.append((path,directory))
                if directory:raise ClientRefusal("CLAIMS_PRIVATE_ACL_UNVERIFIED")
            return check
        with patch("claims_client.private_verifier",side_effect=verifier),self.assertRaisesRegex(plan.Refusal,"GROUP_PUBLICATION_REVIEW_FILE_NOT_PRIVATE"):
            self.prepare()
        self.assertEqual(calls,[(self.private,True)])
        self.assertEqual(self.query(self.old)["status"],"HOLD")

    def proof_pair(self,*,shared=False,dangling=False,adjacent=False):
        from copy import deepcopy
        source=self.targets/"proof-source";target=self.targets/"proof-target"
        self.git(self.repo,"worktree","add","--detach",str(source),self.sha)
        if adjacent:
            index=source/w.PUBLICATION_INDEX
            # Keep the existing 541 locator and construct four adjacent
            # canonical cards in the same detail file.
            existing=index.read_text(encoding="utf-8").splitlines()[0]+"\n"
            def line(id):
                return f'- <a id="s01-accept-{id.lower()}"></a>[\u2116{id}](S1_ACCEPT_A1000.md#s01-accept-{id.lower()})\n'
            index.write_text(existing+"".join(line(id) for id in ("A1003","A1004","A1005","A1006")),encoding="utf-8")
            def block(id):
                return f'<a id="s01-accept-{id.lower()}"></a>\n\n- [ ] **\u2116{id} CODE READY** criterion {id}\n\n'
            (source/"docs/S1_ACCEPT_A1000.md").write_text("# exact neighbor blocks\n"+
                "".join(block(id) for id in ("A1003","A1004","A1005","A1006")),encoding="utf-8")
        if shared:
            path=source/"docs/S1_ACCEPT_500.md"
            path.write_bytes(path.read_bytes()+b"  indented narrative without ownership proof\n")
        if dangling:
            path=source/w.PUBLICATION_INDEX
            line='- <a id="s01-accept-a1999"></a>[\u2116A1999](S1_ACCEPT_A1000.md#s01-accept-a1999)\n'
            path.write_bytes(path.read_bytes()+line.encode("utf-8"))
        self.commit(source,"proof old fixture");sha=self.git(source,"rev-parse","HEAD")
        old=c.Claims(source,sha,self.db,self.index,self.auth)
        data={path:w.publication_lines(w.publication_blob(old,path)[1])[2] for path in w.PUBLICATION_DOCS}
        locators,_,_=w.publication_locators(data)
        unit=deepcopy(self.group)
        if adjacent:
            unit["repoSha"]=sha
            unit["members"]=[deepcopy(self.group["members"][1]) for _ in range(2)]
            for member,ident in zip(unit["members"],("A1004","A1005")):
                member["candidate"]["id"]=ident
            normalized=[plan.scope(old.root,m["candidate"]) for m in unit["members"]]
            unit["unionScope"]=plan.acceptance_group_union({"candidates":normalized})
        for member in unit["members"]:
            loc=locators[member["candidate"]["id"]]
            member["locator"].update(id=loc["id"],anchor=loc["anchor"],indexLine=loc["indexLine"],anchorLine=loc["anchorLine"],lastLine=loc["lastLine"],
                                     criterionBlockSha256=w.publication_block_digest(loc,data[loc["file"]]))
        if adjacent:
            unit["receiptDigest"]=c.value_digest({k:v for k,v in unit.items() if k!="receiptDigest"})
            c.verify_group_unit(old.root,old.sha,unit)
        self.git(source,"worktree","add","--detach",str(target),sha)
        for path in w.PUBLICATION_DOCS:
            raw=(target/path).read_bytes();remove=set()
            for member in unit["members"]:
                loc=member["locator"]
                if path==w.PUBLICATION_INDEX:remove.add(loc["indexLine"])
                if path==member["detailFile"]:remove.update(range(loc["anchorLine"],loc["lastLine"]+1))
            (target/path).write_bytes(b"".join(line for i,line in enumerate(raw.splitlines(keepends=True),1) if i not in remove))
        self.commit(target,"proof candidate exact removal")
        new=c.Claims(target,self.git(target,"rev-parse","HEAD"),self.db,self.index,self.auth)
        return old,new,unit

    def test_publication_refuses_trailing_nested_or_shared_narrative(self):
        old,new,unit=self.proof_pair(shared=True)
        with self.assertRaisesRegex(plan.Refusal,"GROUP_PUBLICATION_AMBIGUOUS_BLOCK"):
            w.prove_group_document_removal(old,new,unit)

    def test_publication_preserves_preexisting_dangling_nonmember_locator(self):
        old,new,unit=self.proof_pair(dangling=True)
        proof=w.prove_group_document_removal(old,new,unit)
        self.assertEqual({m["id"] for m in proof["members"]},{"541","A1004"})
        self.assertIn(b"s01-accept-a1999",w.publication_blob(new,w.PUBLICATION_INDEX)[1])

    def test_publication_two_adjacent_same_detail_members_preserve_both_neighbors(self):
        old,new,unit=self.proof_pair(adjacent=True)
        proof=w.prove_group_document_removal(old,new,unit)
        self.assertEqual({m["id"] for m in proof["members"]},{"A1004","A1005"})
        self.assertEqual(set(proof["changedDocs"]),{w.PUBLICATION_INDEX,"docs/S1_ACCEPT_A1000.md"})
        old_text={path:w.publication_lines(w.publication_blob(old,path)[1])[2] for path in w.PUBLICATION_DOCS}
        new_text={path:w.publication_lines(w.publication_blob(new,path)[1])[2] for path in w.PUBLICATION_DOCS}
        previous,_,_=w.publication_locators(old_text)
        remaining,_,_=w.publication_locators(new_text)
        self.assertEqual(set(remaining),{"541","A1003","A1006"})
        for id in ("A1003","A1006"):
            self.assertEqual(w.publication_block_digest(previous[id],old_text[previous[id]["file"]]),
                             w.publication_block_digest(remaining[id],new_text[remaining[id]["file"]]))
        old_bytes=w.publication_blob(old,"docs/S1_ACCEPT_A1000.md")[1]
        new_bytes=w.publication_blob(new,"docs/S1_ACCEPT_A1000.md")[1]
        for id in ("A1003","A1006"):
            phrase=f"criterion {id}".encode()
            self.assertIn(phrase,old_bytes);self.assertIn(phrase,new_bytes)

    def test_publication_rejects_orphan_and_malformed_history(self):
        with closing(sqlite3.connect(self.db,isolation_level=None)) as db:
            db.execute("INSERT INTO group_publication_terminals VALUES (?,?)",("f"*32,"{}"))
        result=self.old.request("pc2",self.tokens["pc2"],c.group_request(self.sha))
        self.assertEqual(result["reason"],"GROUP_PUBLICATION_ORPHAN_TERMINAL")

    def test_publication_rejects_malformed_prepare(self):
        with closing(sqlite3.connect(self.db,isolation_level=None)) as db:
            db.execute("INSERT INTO group_publication_prepares VALUES (?,?)",(self.receipt["groupClaimId"],"{}"))
        self.assertEqual(self.query(self.old)["reason"],"GROUP_PUBLICATION_PREPARE_UNVERIFIED")

    def test_publication_rejects_orphan_prepare_even_with_valid_shape(self):
        prepared=self.prepare()
        orphan=dict(prepared,groupClaimId="f"*32)
        orphan["prepareDigest"]=c.value_digest({k:v for k,v in orphan.items() if k!="prepareDigest"})
        with closing(sqlite3.connect(self.db,isolation_level=None)) as db:
            db.execute("INSERT INTO group_publication_prepares VALUES (?,?)",("f"*32,c.exact_json(orphan)))
        self.assertEqual(self.query(self.old)["reason"],"GROUP_DURABLE_RECEIPT_UNVERIFIED")

    def test_publication_rejects_malformed_terminal(self):
        self.prepare()
        with closing(sqlite3.connect(self.db,isolation_level=None)) as db:
            db.execute("INSERT INTO group_publication_terminals VALUES (?,?)",(self.receipt["groupClaimId"],"{}"))
        self.assertEqual(self.query(self.old)["reason"],"GROUP_PUBLICATION_TERMINAL_UNVERIFIED")

    def test_publication_rejects_cancel_and_terminal_for_same_group(self):
        self.prepare();self.attempt();self.remote_sha=self.pubsha
        final=self.finalize();self.assertEqual(final["status"],"GROUP_PUBLISHED")
        with closing(sqlite3.connect(self.db,isolation_level=None)) as db:
            db.execute("INSERT INTO group_cancel_receipts VALUES (?,?)",(self.receipt["groupClaimId"],
                       c.exact_json(dict(self.receipt,status="GROUP_CANCELLED_NOT_ACCEPTED"))))
        self.assertEqual(self.query(self.pub)["reason"],"GROUP_PUBLICATION_CANCEL_CONFLICT")


class PreparationTests(unittest.TestCase):
    def setUp(self):
        tmp=tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root=Path(tmp.name).resolve()
        env=patch.dict(os.environ,{"GIT_NO_REPLACE_OBJECTS":"1"})
        env.start(); self.addCleanup(env.stop)
        self.git("init","-b","main")
        self.git("remote","add","origin","https://github.com/xBonkx/CsharpGMC.git")
        self.path="tools/gmc-forge/dispatch/plan.py"
        file=self.root/self.path
        file.parent.mkdir(parents=True)
        file.write_text("# fixture")
        self.old=self.commit()
        (self.root/"note").write_text("update")
        self.new=self.commit()
        self.git("switch","-c","saved")
        self.git("branch","-f","main",self.old)
        self.git("switch","main")

    def git(self,*args):
        return subprocess.check_output(["git","-C",str(self.root),"-c","user.name=Test",
            "-c","user.email=test@example.invalid","-c","core.hooksPath="+os.devnull,*args],
            stderr=subprocess.PIPE,text=True).strip()

    def commit(self):
        self.git("add","."); self.git("commit","-m","fixture")
        return self.git("rev-parse","HEAD")

    def test_git_paths(self):
        store=SimpleNamespace(repo=self.root,provenance_result=lambda:{"verifiedRepoSha":self.old})
        row=dict(domain="forge",writePaths=[self.path],readPaths=[],writeSymbols=[],readSymbols=[])
        self.assertEqual(plan.semantic_scope(store,row)["basis"],"forge_git_paths")
        for bad in (dict(domain="functional"),dict(readPaths=["src/Anything.cs"]),dict(writePaths=[self.path+"x.py"])):
            self.assertFalse(plan.semantic_scope(store,dict(row,**bad))["ok"])
        (self.root/self.path).write_text("dirty")
        self.assertFalse(plan.semantic_scope(store,row)["ok"])

    def follow(self,*,missing=False,server=True):
        def request(action,sha,pin):
            if action=="dashboard": return "dashboard"
            return dict(status="CLAIMS_COMPLETE",repoSha=sha,claimsComplete=server,repository=c.REPO_ID)
        with patch("claims_client.verify_private",return_value=({"repoSha":self.old},None,None)), \
             patch("claims_client.rebind",return_value={"status":"REBOUND"}) as bind, \
             patch.object(w,"published_main",return_value=self.new),patch.object(w,"fetch_main"), \
             patch.object(w,"ensure_exact",side_effect=plan.Refusal("INDEX_MISSING") if missing else None):
            try: return w.follow_client(self.root,"config","cache",request)
            finally: self.bound=bind.called

    def test_client_fast_forward(self):
        self.assertEqual(self.follow(),"dashboard")
        self.assertTrue(self.bound)
        self.assertEqual(self.git("rev-parse","HEAD"),self.new)

    def test_dirty_and_server_hold(self):
        with self.assertRaisesRegex(plan.Refusal,"WAITING_FOR_SERVER"): self.follow(server=False)
        (self.root/"local").write_text("mine")
        with self.assertRaisesRegex(plan.Refusal,"DIRTY"): self.follow()
        self.assertFalse(self.bound)
        self.assertEqual(self.git("rev-parse","HEAD"),self.old)

    def test_missing_index_then_retry(self):
        with self.assertRaisesRegex(plan.Refusal,"INDEX_MISSING"): self.follow(missing=True)
        self.assertFalse(self.bound)
        self.assertEqual(self.follow(),"dashboard")

    def test_rollover_preserves_claims_and_rolls_back_on_race(self):
        from unittest.mock import MagicMock
        old=SimpleNamespace(root=self.root,sha=self.old,db="registry",authorized={},connect=MagicMock())
        new=SimpleNamespace(root=self.root,sha=self.new,db=old.db,authorized={})
        db=old.connect.return_value
        rows=[("974","unchanged"),("980","unchanged")]
        db.execute.return_value.rowcount=1
        with patch.object(w,"clean"),patch.object(w,"fast_forward"),patch.object(w,"final_clean"), \
             patch.object(w,"read_snapshot",return_value=(rows,[])),patch.object(w,"proof_stamps",return_value=1), \
             patch.object(w,"prove_compatibility",return_value=(1,("a","b"),time.monotonic())), \
             patch.object(c,"registry_header",side_effect=[(x,1) for x in (self.old,self.new,self.old)]), \
             patch.object(w,"raw_rows",side_effect=[rows,rows,rows[:1]]):
            result=w.compatible_rollover(old,new,lambda:self.new)
            self.assertTrue(result["claimRowsPreserved"])
            self.assertEqual(result["claimCount"],2)
            with self.assertRaisesRegex(plan.Refusal,"CLAIMS_CHANGED"):
                w.compatible_rollover(old,new,lambda:self.new)
            db.commit.assert_called_once()
            db.rollback.assert_called_once()

    def test_prepare_and_policy_conflict(self):
        watch=SimpleNamespace(source=self.root,targets=self.root/"targets",policy_check=lambda _:True,
                              cache_home=self.root)
        watch.targets.mkdir()
        with patch.object(w,"fetch_main"),patch.object(w,"ensure_exact") as ensure:
            current=SimpleNamespace(sha=self.old,root=self.root,index=self.root/"prior-index.json")
            w.prepare_host(watch,current,self.new)
            ensure.assert_called_once_with(watch.targets/("GMCForgeClaimsHost-"+self.new),self.new,watch.cache_home,prior=current)
            watch.policy_check=lambda _:False
            with self.assertRaisesRegex(plan.Refusal,"POLICY"): w.prepare_host(watch,current,self.new)
            ensure.assert_called_once()
            self.assertEqual(current.sha,self.old)


class PublishedProbeTests(unittest.TestCase):
    def test_exact_remote_response_only_and_no_untrusted_url_rewrite(self):
        origin="https://github.com/xBonkx/CsharpGMC.git";sha="a"*40
        with patch.dict(os.environ,{"GIT_NO_REPLACE_OBJECTS":"1"}),patch.object(w,"reject_rewrites"),patch.object(plan,"git",side_effect=["b"*40,origin,origin]),patch.object(c,"identity"),              patch.object(w.subprocess,"run",return_value=SimpleNamespace(returncode=0,stdout=(sha+"\trefs/heads/main\n").encode("ascii"))) as run:
            self.assertEqual(w.published_main(Path(".")),sha)
            self.assertEqual(run.call_args.args[0][-5:],["ls-remote","--exit-code","--refs","origin","refs/heads/main"])
            self.assertEqual(run.call_args.kwargs["env"]["GIT_TERMINAL_PROMPT"],"0")
        with patch.dict(os.environ,{"GIT_NO_REPLACE_OBJECTS":"1"}),patch.object(w,"reject_rewrites"),patch.object(plan,"git",side_effect=["b"*40,origin,"https://example.invalid/rewrite"]),patch.object(c,"identity"),patch.object(w.subprocess,"run") as run:
            with self.assertRaisesRegex(plan.Refusal,"WATCH_REMOTE_URL_REWRITE_DENIED"):w.published_main(Path("."))
            run.assert_not_called()
