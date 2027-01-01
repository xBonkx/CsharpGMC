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
        db.execute.return_value.fetchall.side_effect=[[(1,c.REPO_ID,x,1)] for x in (self.old,self.new,self.old)]
        with patch.object(w,"clean"),patch.object(w,"fast_forward"),patch.object(w,"final_clean"), \
             patch.object(w,"read_snapshot",return_value=(rows,[])),patch.object(w,"proof_stamps",return_value=1), \
             patch.object(w,"prove_compatibility",return_value=(1,("a","b"),time.monotonic())), \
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
            current=SimpleNamespace(sha=self.old)
            w.prepare_host(watch,current,self.new)
            ensure.assert_called_once()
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
