"""Synthetic localhost races; no real user repo, database, or external network."""
from concurrent.futures import ThreadPoolExecutor
import json
from pathlib import Path
import secrets
import shutil
import subprocess
import sys
import tempfile
import threading
import unittest

import claims as c


class ClaimsTests(unittest.TestCase):
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory(); self.addCleanup(self.temp.cleanup)
        self.home=Path(self.temp.name); self.repo=self.home/"git"; self.repo.mkdir()
        for args in (("init","-q"),("config","user.name","QA"),("config","user.email","qa@example.invalid"),
                     ("remote","add","origin","https://github.com/xBonkx/CsharpGMC.git")):
            self.git(*args)
        (self.repo/"src").mkdir(); (self.repo/"src/A.cs").write_text("a")
        self.git("add","."); self.git("commit","--no-verify","-qm","fixture"); self.sha=self.git("rev-parse","HEAD")
        self.index=self.home/"index.json"; self.index.write_text("{}")
        self.db=self.home/"claims.sqlite"; self.tokens={owner:secrets.token_urlsafe(32) for owner in ("alice","bob")}
        self.auth=c.grants({"owners":{k:{"token":v,"domains":["functional"]} for k,v in self.tokens.items()}})
        self.registry=c.Claims(self.repo,self.sha,self.db,self.index,self.auth,verify=lambda *_:True)
        self.registry.initialize()
        self.server=c.make_server(self.registry,port=0)
        self.thread=threading.Thread(target=self.server.serve_forever,daemon=True); self.thread.start()
        self.endpoint=f"http://127.0.0.1:{self.server.server_port}"
        self.addCleanup(self.stop)
    def stop(self):
        self.server.shutdown(); self.server.server_close(); self.thread.join(3)
    def git(self,*args):
        return subprocess.check_output(["git","-C",str(self.repo),*args],stderr=subprocess.PIPE,text=True).strip()
    def candidate(self,id,owner,path,**changes):
        value={"id":id,"owner":owner,"domain":"functional","scopeConfirmed":True,
               "writePaths":[path],"readPaths":[],"writeMechanisms":[],"readMechanisms":[],"writeSymbols":[],"readSymbols":[],
               "priority":"P1","authorization":"confirmed","continuationConfirmed":False,"dependencies":[]}
        return dict(value,**changes)
    def request(self,owner,action,**payload):
        return c.remote(self.endpoint,owner,self.tokens[owner],{"schemaVersion":1,"repository":c.REPO_ID,"repoSha":self.sha,"action":action,**payload})
    def race(self,a,b):
        # Both server threads reach the same semantic proof barrier before
        # BEGIN IMMEDIATE. Neither coordinator sees the other's prior result.
        barrier=threading.Barrier(2)
        def gate(*_): barrier.wait(15); return True
        old=self.registry.verify; self.registry.verify=gate
        try:
            with ThreadPoolExecutor(max_workers=2) as pool:
                jobs=[pool.submit(self.request,row["owner"],"acquire",candidate=row) for row in (a,b)]
                return [job.result(timeout=30) for job in jobs]
        finally: self.registry.verify=old
    def release(self,receipt):
        return self.request(receipt["owner"],"release",id=receipt["id"],claimId=receipt["claimId"])
    def test_conflicting_real_http_races_and_disjoint(self):
        a=self.candidate("BUG-1","alice","src/A.cs")
        b=self.candidate("BUG-2","bob","src/B.cs")
        conflicts=[(dict(b,id=a["id"]),"SAME_OR_PARENT_CHILD_TASK"),
                   (dict(b,id=a["id"]+".1"),"SAME_OR_PARENT_CHILD_TASK"),
                   (dict(b,writePaths=["src/a.cs"]),"FILE_SCOPE_OVERLAP"),
                   (dict(b,readPaths=["src/A.cs"]),"FILE_SCOPE_OVERLAP"),
                   (dict(b,writePaths=["src/B.cs"],readMechanisms=["Queue"]),"SHARED_MECHANISM_OVERLAP"),
                   (dict(b,readSymbols=["X:M:Shared.Run"]),"SHARED_SYMBOL_OVERLAP")]
        for other,reason in conflicts:
            with self.subTest(reason=reason,other=other["id"]):
                first=dict(a,writeMechanisms=["queue"],writeSymbols=["X:M:Shared.Run"])
                results=self.race(first,other)
                self.assertEqual(sorted(r["status"] for r in results),["ACQUIRED","HOLD"])
                self.assertEqual(next(r for r in results if r["status"]=="HOLD")["reason"],reason)
                self.assertEqual(len(self.request("alice","list")["claims"]),1)
                self.assertEqual(self.release(next(r for r in results if r["status"]=="ACQUIRED"))["status"],"RELEASED")
        results=self.race(dict(a,readPaths=["src/C.cs"]),dict(b,readPaths=["src/C.cs"]))
        self.assertEqual([r["status"] for r in results],["ACQUIRED","ACQUIRED"])
        self.assertEqual(len(self.request("bob","list")["claims"]),2)
    def test_high_fanout_canonical_omission_bounds_and_late_overlap(self):
        files=[f"src/Fanout{i:02}.cs" for i in range(39)]
        sid="Demo:M:Ledger.RecordFailure"
        row=self.candidate("BUG-1","alice","src/A.cs",writeSymbols=[sid],readPaths=files)
        state={"truncated":False}
        class SyntheticImpact:
            def query(self,name,args):
                if name=="definition":return {"rows":[{"id":sid,"file":"src/A.cs"}],"truncated":False}
                return {"rows":[{"file":path} for path in files],"total":39,
                        "indexed":True,"scope":"direct","truncated":state["truncated"]}
        evidence=[]
        def gate(root,index,sha,candidate):
            if candidate["id"]!="BUG-1":return True
            result=c.plan.semantic_scope(SyntheticImpact(),candidate);evidence.append(result);return result["ok"]
        self.registry.verify=gate
        omitted=self.request("alice","acquire",candidate=dict(row,readPaths=files[:-1]))
        self.assertEqual(omitted["reason"],"CANONICAL_TASK_OR_SEMANTIC_SCOPE_NOT_VERIFIED")
        self.assertEqual(evidence[-1]["reason"],"DIRECT_IMPACT_OUTSIDE_CONFIRMED_SCOPE")
        state["truncated"]=True
        truncated=self.request("alice","acquire",candidate=row)
        self.assertEqual(truncated["status"],"HOLD");self.assertEqual(evidence[-1]["reason"],"DIRECT_IMPACT_INCOMPLETE_OR_UNAVAILABLE")
        state["truncated"]=False
        too_many=self.request("alice","acquire",candidate=dict(row,readPaths=[f"src/Fanout{i:02}.cs" for i in range(51)]))
        self.assertEqual(too_many["reason"],"MISSING_OR_UNBOUNDED_SCOPE")
        self.assertEqual(self.request("alice","list")["claims"],[])
        acquired=self.request("alice","acquire",candidate=row);self.assertEqual(acquired["status"],"ACQUIRED")
        listed=self.request("bob","list");self.assertEqual(listed["status"],"CLAIMS_COMPLETE")
        self.assertEqual(listed["claims"][0]["readPaths"],files)
        overlap=self.request("bob","acquire",candidate=self.candidate("BUG-2","bob",files[-1].upper()))
        self.assertEqual(overlap["reason"],"FILE_SCOPE_OVERLAP")
        separate=self.request("bob","acquire",candidate=self.candidate("BUG-2","bob","src/Separate.cs",readPaths=[files[-1]]))
        self.assertEqual(separate["status"],"ACQUIRED")
        self.assertEqual(len(self.request("alice","list")["claims"]),2)
        self.assertEqual(self.release(acquired)["status"],"RELEASED")
        self.assertEqual(self.release(separate)["status"],"RELEASED")

    def test_two_cli_processes_with_distinct_checkouts_share_one_registry(self):
        clients={}
        for owner in ("alice","bob"):
            repo=self.home/owner
            subprocess.run(["git","clone","-q","--no-hardlinks",str(self.repo),str(repo)],capture_output=True,check=True)
            subprocess.run(["git","-C",str(repo),"remote","set-url","origin","https://github.com/xBonkx/CsharpGMC.git"],capture_output=True,check=True)
            auth=self.home/(owner+"-auth.json")
            auth.write_text(json.dumps({"owner":owner,"token":self.tokens[owner]}),encoding="utf-8")
            clients[owner]=(repo,auth)
        forge=Path(c.__file__).resolve().parents[1]/"gmc.py"
        barrier=threading.Barrier(2)
        self.registry.verify=lambda *_:(barrier.wait(15) >= 0)
        def cli(owner):
            repo,auth=clients[owner]
            proc=subprocess.run([sys.executable,"-B",str(forge),"claims","acquire","--repo",str(repo),"--sha",self.sha,
                                 "--endpoint",self.endpoint,"--auth-file",str(auth)],
                                input=json.dumps({"candidate":self.candidate("BUG-1",owner,"src/A.cs")}),
                                text=True,capture_output=True,timeout=40)
            self.assertNotIn(self.tokens[owner],proc.stdout+proc.stderr)
            return proc.returncode,json.loads(proc.stdout)
        with ThreadPoolExecutor(max_workers=2) as pool:
            jobs=[pool.submit(cli,k) for k in clients]
            results=[job.result(timeout=45) for job in jobs]
        self.assertEqual(sorted(code for code,_ in results),[0,2])
        self.assertEqual(sorted(r["status"] for _,r in results),["ACQUIRED","HOLD"])
        self.assertEqual(len(self.request("alice","list")["claims"]),1)

    def test_owner_identity_scope_and_release(self):
        a=self.candidate("BUG-1","alice","src/A.cs")
        self.assertEqual(self.request("bob","acquire",candidate=a)["reason"],"OWNER_SCOPE_NOT_AUTHORIZED")
        self.assertEqual(self.request("alice","acquire",candidate=dict(a,domain="forge"))["reason"],"OWNER_SCOPE_NOT_AUTHORIZED")
        self.assertEqual(self.request("alice","acquire",candidate=dict(a,authorization="required"))["reason"],"OWNER_SCOPE_NOT_AUTHORIZED")
        self.assertEqual(self.request("alice","acquire",candidate=dict(a,dependencies=["BUG-2"]))["reason"],"DEPENDENCY_REQUIRES_CLEARANCE")
        r=self.request("alice","acquire",candidate=a); self.assertEqual(r["status"],"ACQUIRED")
        self.assertEqual(self.request("bob","release",id=r["id"],claimId=r["claimId"])["reason"],"EXACT_OWNER_CLAIM_NOT_FOUND")
        self.assertEqual(self.request("alice","release",id="BUG-3",claimId=r["claimId"])["reason"],"EXACT_OWNER_CLAIM_NOT_FOUND")
        self.assertEqual(self.request("alice","release",id=r["id"],claimId="0"*32)["reason"],"EXACT_OWNER_CLAIM_NOT_FOUND")
        reopened=c.Claims(self.repo,self.sha,self.db,self.index,self.auth,verify=lambda *_:True)
        raw={"schemaVersion":1,"repository":c.REPO_ID,"repoSha":self.sha,"action":"list"}
        response=reopened.request("alice",self.tokens["alice"],raw)
        self.assertEqual(response["claims"][0]["claimId"],r["claimId"])
        self.assertTrue(response["claims"][0]["scopeConfirmed"])
        with self.assertRaises(FileExistsError): reopened.initialize()
        self.assertEqual(self.release(r)["status"],"RELEASED")
        self.assertEqual(self.release(r)["reason"],"EXACT_OWNER_CLAIM_NOT_FOUND")
    def test_fail_closed_stale_unknown_or_invalid_scope(self):
        a=self.candidate("BUG-1","alice","src/A.cs")
        self.assertEqual(self.request("alice","acquire",candidate=dict(a,writePaths=["../bad.cs"]))["reason"],"UNSAFE_SCOPE_PATH")
        self.assertEqual(self.request("alice","acquire",candidate=dict(a,scopeConfirmed=False))["reason"],"UNCONFIRMED_SCOPE")
        raw={"schemaVersion":1,"repository":c.REPO_ID,"repoSha":"a"*40,"action":"list"}
        self.assertEqual(c.remote(self.endpoint,"alice",self.tokens["alice"],raw)["reason"],"STALE_OR_FOREIGN_REPOSITORY")
        raw["repoSha"]=self.sha; raw["repository"]="other"
        self.assertEqual(c.remote(self.endpoint,"alice",self.tokens["alice"],raw)["reason"],"STALE_OR_FOREIGN_REPOSITORY")
        raw["repository"]=c.REPO_ID
        self.assertEqual(c.remote(self.endpoint,"alice",self.tokens["bob"],raw)["reason"],"AUTHENTICATION_REQUIRED")
        self.assertEqual(c.remote("http://192.0.2.1:8765","alice",self.tokens["alice"],raw)["reason"],"LAN_REQUIRES_TLS")
        with self.assertRaisesRegex(c.plan.Refusal,"LAN_REQUIRES_TLS"):
            c.make_server(self.registry,bind="0.0.0.0",port=0)
        self.registry.verify=lambda *_:False
        self.assertEqual(self.request("alice","acquire",candidate=a)["reason"],"CANONICAL_TASK_OR_SEMANTIC_SCOPE_NOT_VERIFIED")
        self.assertEqual(self.request("alice","list")["claims"],[])
        self.git("commit","--allow-empty","--no-verify","-qm","new base")
        self.assertEqual(self.request("alice","list")["reason"],"STALE_BASE_SHA")
    def test_real_canonical_gate_refuses_missing_task_or_index(self):
        self.registry.verify=c.canonical
        a=self.candidate("BUG-1","alice","src/A.cs")
        result=self.request("alice","acquire",candidate=a)
        self.assertEqual(result["status"],"HOLD")
        self.assertEqual(self.request("alice","list")["claims"],[])
    def test_unavailable_registry_and_service(self):
        self.registry.db=self.home/"absent.sqlite"
        self.assertEqual(self.request("alice","list")["reason"],"CLAIMS_REGISTRY_NOT_INITIALIZED")
        self.assertFalse(self.registry.db.exists())
        self.stop(); self.stop=lambda:None
        result=self.request("alice","list")
        self.assertEqual(result["reason"],"SERVICE_UNAVAILABLE_OR_OUTCOME_UNKNOWN_RECONCILE_LIST")
    def test_authenticated_dashboard_reads_current_claims_and_private_cli_view(self):
        import dashboard
        rows=[{"key":"project:BUG-1","id":"BUG-1","parentKey":None,"state":"ACTIVE_REPORTED","priorities":["P1"],"reportedStatuses":["PARTIAL"],"roles":["master"],"source":{"file":"docs/MASTER_TODO.md","line":1},"criterionPreview":"fixture","criterionClipped":False}]
        self.registry.dashboard_loader=lambda *_:{"repoSha":self.sha,"coverage":"REVIEW_REQUIRED","dirtyDocs":[],"coverageIssues":[],"masterFour":{"open":1},"sourceCount":1,"countBoundary":"separate","rows":rows}
        a=self.candidate("BUG-1","alice","src/A.cs")
        r=self.request("alice","acquire",candidate=a)
        before=self.request("bob","list")
        view=self.request("bob","dashboard")
        self.assertEqual(view["status"],"DASHBOARD_COMPLETE")
        self.assertEqual(view["rows"][0]["claimState"],"HELD_EXACT")
        self.assertEqual(view["claims"],before["claims"])
        self.assertEqual(self.request("bob","list"),before)
        raw={"schemaVersion":1,"repository":c.REPO_ID,"repoSha":self.sha,"action":"dashboard"}
        self.assertEqual(c.remote(self.endpoint,"bob",self.tokens["alice"],raw)["reason"],"AUTHENTICATION_REQUIRED")
        auth=self.home/"bob-auth.json";auth.write_text(json.dumps({"owner":"bob","token":self.tokens["bob"]}),encoding="utf-8")
        forge=Path(c.__file__).resolve().parents[1]/"gmc.py"
        args=[sys.executable,"-B",str(forge),"claims","dashboard","--repo",str(self.repo),"--sha",self.sha,"--endpoint",self.endpoint,"--auth-file",str(auth),"--once"]
        proc=subprocess.run(args,capture_output=True,text=True,timeout=30)
        self.assertEqual(proc.returncode,0,proc.stderr)
        file=self.home/"forge-dashboard.html"; html=file.read_text(encoding="utf-8")
        self.assertIn("BUG-1",html);self.assertIn("alice",html);self.assertNotIn(self.tokens["bob"],html+proc.stdout+proc.stderr)
        self.assertEqual(self.release(r)["status"],"RELEASED")
        view=self.request("bob","dashboard")
        self.assertEqual(view["rows"][0]["claimState"],"UNCLAIMED_ID_ONLY")
        self.assertEqual(view["claimsCount"],0)
        self.assertEqual(subprocess.run(args,capture_output=True,text=True,timeout=30).returncode,0)
        self.assertNotIn("alice",file.read_text(encoding="utf-8"))

    def test_rollover_same_db_requires_verified_new_pin_and_zero_active_claims(self):
        newer=self.home/"newer"
        subprocess.run(["git","clone","-q","--no-hardlinks",str(self.repo),str(newer)],capture_output=True,check=True)
        for args in (("remote","set-url","origin","https://github.com/xBonkx/CsharpGMC.git"),
                     ("config","user.name","QA"),("config","user.email","qa@example.invalid"),
                     ("commit","--allow-empty","--no-verify","-qm","next")):
            subprocess.run(["git","-C",str(newer),*args],capture_output=True,check=True)
        next_sha=subprocess.check_output(["git","-C",str(newer),"rev-parse","HEAD"],text=True).strip()
        next_registry=c.Claims(newer,next_sha,self.db,self.index,self.auth,verify=lambda *_:True,index_verify=lambda *_:False)
        with self.assertRaisesRegex(c.plan.Refusal,"NEW_PIN_INDEX_NOT_VERIFIED"):
            next_registry.rollover(self.sha)
        # Real production verifier must refuse the intentionally empty index.
        next_registry.index_verify=c.verified_index_pin
        with self.assertRaises(ValueError): next_registry.rollover(self.sha)
        next_registry.index_verify=lambda *_:True
        a=self.candidate("BUG-1","alice","src/A.cs")
        r=self.request("alice","acquire",candidate=a)
        self.assertEqual(r["status"],"ACQUIRED")
        with self.assertRaisesRegex(c.plan.Refusal,"ACTIVE_OR_UNKNOWN_CLAIMS_HOLD_ROLLOVER"):
            next_registry.rollover(self.sha)
        self.assertEqual(self.request("alice","list")["claims"][0]["claimId"],r["claimId"])
        self.assertEqual(self.release(r)["status"],"RELEASED")
        with self.assertRaisesRegex(c.plan.Refusal,"OLD_REGISTRY_PIN_MISMATCH"):
            next_registry.rollover("f"*40)
        self.assertEqual(next_registry.rollover(self.sha)["status"],"ROLLED_OVER")
        # The old host checkout still has the old SHA, but its shared DB pin
        # has moved; list and acquire via the old listener both fail closed.
        self.assertEqual(self.request("alice","list")["reason"],"REGISTRY_IDENTITY_MISMATCH")
        self.assertEqual(self.request("alice","acquire",candidate=a)["reason"],"REGISTRY_IDENTITY_MISMATCH")
        with c.make_server(next_registry,port=0) as server:
            worker=threading.Thread(target=server.serve_forever,daemon=True); worker.start()
            try:
                url=f"http://127.0.0.1:{server.server_port}"
                raw={"schemaVersion":1,"repository":c.REPO_ID,"repoSha":self.sha,"action":"list"}
                self.assertEqual(c.remote(url,"alice",self.tokens["alice"],raw)["reason"],"STALE_OR_FOREIGN_REPOSITORY")
                raw["repoSha"]=next_sha
                result=c.remote(url,"alice",self.tokens["alice"],raw)
                self.assertEqual((result["status"],result["claims"],result["repoSha"]),("CLAIMS_COMPLETE",[],next_sha))
                raw.update(action="acquire",candidate=a)
                self.assertEqual(c.remote(url,"alice",self.tokens["alice"],raw)["status"],"ACQUIRED")
            finally:
                server.shutdown(); worker.join(3)

    def test_tls_localhost_trust_and_hostname(self):
        openssl=shutil.which("openssl")
        git_openssl=Path(r"C:/Program Files/Git/usr/bin/openssl.exe")
        if not openssl and git_openssl.is_file(): openssl=str(git_openssl)
        if not openssl: self.skipTest("openssl unavailable for ephemeral localhost certificate")
        cert=self.home/"localhost-cert.pem"; key=self.home/"localhost-key.pem"
        subprocess.run([openssl,"req","-x509","-newkey","rsa:2048","-nodes","-days","1",
                        "-subj","/CN=Forge localhost test","-addext","subjectAltName=IP:127.0.0.1",
                        "-addext","basicConstraints=critical,CA:TRUE","-out",str(cert),"-keyout",str(key)],
                       capture_output=True,check=True,timeout=30)
        with c.make_server(self.registry,port=0,cert=cert,key=key) as server:
            worker=threading.Thread(target=server.serve_forever,daemon=True); worker.start()
            try:
                url=f"https://127.0.0.1:{server.server_port}"
                raw={"schemaVersion":1,"repository":c.REPO_ID,"repoSha":self.sha,"action":"list"}
                self.assertEqual(c.remote(url,"alice",self.tokens["alice"],raw,cert)["status"],"CLAIMS_COMPLETE")
                self.assertEqual(c.remote(url,"alice",self.tokens["alice"],raw)["status"],"HOLD")
                self.assertEqual(c.remote(url.replace("127.0.0.1","localhost"),"alice",self.tokens["alice"],raw,cert)["status"],"HOLD")
            finally:
                server.shutdown(); worker.join(3)

    def test_duplicate_grants_and_duplicate_json_fields(self):
        with self.assertRaisesRegex(c.plan.Refusal,"SHARED_OWNER_CREDENTIAL_DENIED"):
            c.grants({"owners":{k:{"token":self.tokens["alice"],"domains":["functional"]} for k in ("alice","bob")}})
        with self.assertRaisesRegex(c.plan.Refusal,"DUPLICATE_JSON_FIELD"):
            c.read_json(b'{"a":1,"a":2}')


if __name__=="__main__": unittest.main()
