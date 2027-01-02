"""Synthetic TLS localhost enrollment, exact owner/ACL, no real host or credentials."""
from concurrent.futures import ThreadPoolExecutor
import hmac
import json
import os
from pathlib import Path
import secrets
import shutil
import ssl
import subprocess
import sys
import tempfile
import threading
import unittest
from unittest.mock import patch

import claims as c
import pairing as p


class PrivateDirectoryTests(unittest.TestCase):
    def setUp(self):
        temporary=tempfile.TemporaryDirectory(prefix="gmc-forge-private-dir-test-")
        self.addCleanup(temporary.cleanup)
        self.home=Path(temporary.name).resolve(strict=True)
        self.repo=self.home/"repo";self.repo.mkdir()

    def security(self,path):
        if os.name=="nt":
            from claims_client import windows_sddl
            return windows_sddl(path)
        info=path.stat()
        return (info.st_uid,info.st_mode)

    def verify(self,path,directory=False):
        from claims_client import private_verifier
        private_verifier(path if directory else path.parent,self.repo,p)(path,directory=directory)

    def test_create_private_directory_exact_owner_and_exclusive_artifacts(self):
        dest=self.home/"private"
        p.create_private_directory(dest)
        self.verify(dest,directory=True)
        self.assertEqual(list(dest.iterdir()),[])
        if os.name=="nt":
            sid=p.current_user_sid()
            self.assertIsNotNone(sid)
            owner,sep,dacl=self.security(dest).partition("D:")
            self.assertTrue(sep)
            self.assertEqual(owner,"O:"+sid)
            self.assertTrue(p.private_sddl("D:"+dacl,sid))
        else:
            self.assertEqual(dest.stat().st_mode & 0o077,0)
        child=dest/"private-child"
        p.create_private_directory(child)
        self.verify(child,directory=True)
        evidence=child/"synthetic.json"
        with os.fdopen(p.create_private_file(evidence),"wb") as stream:
            stream.write(b"synthetic evidence")
        self.verify(evidence)
        before={x:self.security(x) for x in (dest,child,evidence)}
        with self.assertRaises(FileExistsError):p.create_private_directory(dest)
        with self.assertRaises(FileExistsError):p.create_private_directory(child)
        with self.assertRaises(FileExistsError):p.create_private_directory(evidence)
        self.assertEqual(evidence.read_bytes(),b"synthetic evidence")
        self.assertEqual({x:self.security(x) for x in before},before)

    def test_existing_unrestricted_directory_and_children_never_changed(self):
        dest=self.home/"existing";dest.mkdir()
        evidence=dest/"existing.json";evidence.write_bytes(b"keep")
        before=(self.security(dest),self.security(evidence))
        with self.assertRaises(FileExistsError):p.create_private_directory(dest)
        with self.assertRaisesRegex(c.plan.Refusal,"PAIR_NEW_LOCAL_DIRECTORY_REQUIRED"):
            p.restricted_directory(dest,self.repo)
        self.assertEqual((self.security(dest),self.security(evidence)),before)
        self.assertEqual(list(dest.iterdir()),[evidence])
        self.assertEqual(evidence.read_bytes(),b"keep")

    def test_restricted_creation_still_verifies_and_refuses_missing_parent(self):
        dest=self.home/"restricted"
        self.assertEqual(p.restricted_directory(dest,self.repo),dest)
        self.verify(dest,directory=True)
        self.assertEqual(list(dest.iterdir()),[])
        parent=self.home/"absent"
        with self.assertRaises(FileNotFoundError):p.create_private_directory(parent/"new")
        self.assertFalse(parent.exists())
        with self.assertRaisesRegex(c.plan.Refusal,"PAIR_LINKED_OR_REPO_OUTPUT_DENIED"):
            p.restricted_directory(self.repo/"denied",self.repo)

    @unittest.skipUnless(os.name=="nt","Windows security descriptor required")
    def test_native_creator_refuses_unknown_sid_without_inherited_fallback(self):
        dest=self.home/"unknown"
        with patch.object(p,"current_user_sid",return_value=None):
            with self.assertRaisesRegex(c.plan.Refusal,"PAIR_LOCAL_OWNER_UNKNOWN"):
                p.create_private_directory(dest)
        self.assertFalse(dest.exists())

    @unittest.skipUnless(os.name=="nt","Windows security descriptor required")
    def test_restricted_verifier_failure_never_deletes_replacement(self):
        from claims_client import ClientRefusal
        dest=self.home/"target";moved=self.home/"original"
        def replace_and_refuse(path):
            path.rename(moved)
            path.mkdir()
            raise ClientRefusal("CLAIMS_PRIVATE_ACL_UNVERIFIED")
        with patch("claims_client.windows_sddl",side_effect=replace_and_refuse):
            with self.assertRaisesRegex(c.plan.Refusal,"PAIR_PRIVATE_ACL_UNVERIFIED"):
                p.restricted_directory(dest,self.repo)
        self.assertTrue(dest.is_dir())
        self.verify(moved,directory=True)
        self.assertEqual(list(dest.iterdir()),[])


class PairingTests(unittest.TestCase):
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory(prefix="gmc-forge-pairing-test-");self.addCleanup(self.temp.cleanup)
        self.home=Path(self.temp.name);self.repo=self.home/"git";self.repo.mkdir()
        for args in (("init","-q"),("config","user.name","QA"),("config","user.email","qa@example.invalid"),
                     ("remote","add","origin","https://github.com/xBonkx/CsharpGMC.git")):
            self.git(*args)
        (self.repo/"src").mkdir();(self.repo/"src/A.cs").write_text("a")
        self.git("add",".");self.git("commit","--no-verify","-qm","fixture");self.sha=self.git("rev-parse","HEAD")
        self.index=self.home/"index.json";self.index.write_text("{}")
        self.tokens={owner:secrets.token_urlsafe(32) for owner in ("alice","bob")}
        self.grants={"owners":{k:{"token":v,"domains":["functional"]} for k,v in self.tokens.items()}}
        self.registry=c.Claims(self.repo,self.sha,self.home/"claims.sqlite",self.index,c.grants(self.grants),verify=lambda *_:True)
        self.registry.initialize()
        self.openssl=shutil.which("openssl")
        installed=Path(r"C:/Program Files/Git/usr/bin/openssl.exe")
        if not self.openssl and installed.is_file():self.openssl=str(installed)
    def git(self,*args):return subprocess.check_output(["git","-C",str(self.repo),*args],stderr=subprocess.PIPE,text=True).strip()
    def certificate(self,name):
        if not self.openssl:self.skipTest("openssl unavailable for ephemeral synthetic TLS")
        cert=self.home/(name+".pem");key=self.home/(name+"-key.pem")
        subprocess.run([self.openssl,"req","-x509","-newkey","rsa:2048","-nodes","-days","1","-subj","/CN=Forge fixture", "-addext","subjectAltName=IP:127.0.0.1","-addext","basicConstraints=critical,CA:TRUE","-out",str(cert),"-keyout",str(key)],capture_output=True,check=True,timeout=30)
        return cert,key
    def start(self,cert,key,ca):
        server=c.make_server(self.registry,port=0,cert=cert,key=key,enrollment_ca=ca)
        worker=threading.Thread(target=server.serve_forever,daemon=True);worker.start()
        self.addCleanup(lambda:(server.shutdown(),server.server_close(),worker.join(3)))
        return f"https://127.0.0.1:{server.server_port}"
    def issue(self,owner="bob",now=1000):
        code=p.issue(self.registry,owner,"https://127.0.0.1:8765","a"*64,60,now=now)
        return p.decode(code,self.sha,now=now)
    def raw(self,data):return {"schemaVersion":1,"repository":c.REPO_ID,"repoSha":self.sha,"owner":data["owner"],"pairId":data["pairId"],"secret":data["secret"]}
    def pair_state(self,id):
        db=self.registry.connect()
        try:return db.execute("SELECT failed,used FROM pairings WHERE pair_id=?",(id,)).fetchone()
        finally:db.close()
    def claim(self,owner="bob"):
        candidate={"id":"BUG-1","domain":"functional","owner":owner,"scopeConfirmed":True,"priority":"P1","authorization":"confirmed","continuationConfirmed":False,"dependencies":[],"writePaths":["src/A.cs"],"readPaths":[],"writeMechanisms":[],"readMechanisms":[],"writeSymbols":[],"readSymbols":[]}
        req={"schemaVersion":1,"repository":c.REPO_ID,"repoSha":self.sha,"action":"acquire","candidate":candidate}
        return self.registry.request(owner,self.tokens[owner],req)
    def release(self,r,owner="bob"):
        req={"schemaVersion":1,"repository":c.REPO_ID,"repoSha":self.sha,"action":"release","id":r["id"],"claimId":r["claimId"]}
        return self.registry.request(owner,self.tokens[owner],req)
    def test_pair_status_metadata_only_latest_and_byte_identical(self):
        def status(now,owner="bob"):
            before=self.registry.db.read_bytes();result=p.pair_status(self.registry,owner,now=now)
            self.assertEqual(self.registry.db.read_bytes(),before)
            self.assertEqual(set(result),{"status","repository","repoSha","owner","advisoryOnly","expiresAtEpoch","secondsRemaining"})
            self.assertTrue(result["advisoryOnly"]);self.assertEqual(result["repoSha"],self.sha)
            return result
        self.assertEqual(status(1000)["status"],"NOT_ISSUED")
        first=p.decode(p.issue(self.registry,"bob","https://127.0.0.1:8765","a"*64,600,now=1000),self.sha,now=1000)
        fresh=status(1001);self.assertEqual((fresh["status"],fresh["secondsRemaining"],fresh["expiresAtEpoch"]),("READY",599,1600))
        for secret in (first["pairId"],first["secret"],p.digest(first["secret"]),self.tokens["bob"],p.grant_digest(self.registry.authorized["bob"])):
            self.assertNotIn(secret,json.dumps(fresh))
        self.assertEqual(status(1001,"alice")["status"],"NOT_ISSUED")
        self.assertEqual(p.redeem(self.registry,self.raw(first),"synthetic-ca",now=1002)["status"],"ENROLLED")
        self.assertEqual(status(1002)["status"],"USED")
        second=self.issue(now=1003)
        latest=status(1004);self.assertEqual((latest["status"],latest["expiresAtEpoch"],latest["secondsRemaining"]),("READY",1063,59))
        self.assertEqual(status(1063)["status"],"EXPIRED")
        self.assertEqual(self.pair_state(second["pairId"]),(0,0))

    def test_pair_status_refuses_active_owner_grant_change_attempts_and_stale(self):
        with self.assertRaisesRegex(c.plan.Refusal,"PAIR_OWNER_NOT_CONFIGURED"):p.pair_status(self.registry,"unknown",now=1000)
        data=self.issue();r=self.claim()
        before=self.registry.db.read_bytes()
        with self.assertRaisesRegex(c.plan.Refusal,"PAIR_OWNER_HAS_ACTIVE_CLAIM"):p.pair_status(self.registry,"bob",now=1001)
        self.assertEqual(self.registry.db.read_bytes(),before);self.assertEqual(self.release(r)["status"],"RELEASED")
        old=self.registry.authorized;self.registry.authorized=c.grants({"owners":{"bob":{"token":secrets.token_urlsafe(32),"domains":["functional"]}}})
        with self.assertRaisesRegex(c.plan.Refusal,"PAIR_GRANT_CHANGED"):p.pair_status(self.registry,"bob",now=1001)
        self.registry.authorized=old
        wrong=dict(self.raw(data),secret=secrets.token_urlsafe(32))
        for _ in range(p.MAX_ATTEMPTS):self.assertEqual(p.redeem(self.registry,wrong,"synthetic-ca",now=1002)["status"],"HOLD")
        with self.assertRaisesRegex(c.plan.Refusal,"PAIR_ATTEMPTS_EXHAUSTED"):p.pair_status(self.registry,"bob",now=1003)
        self.assertEqual(self.pair_state(data["pairId"]),(p.MAX_ATTEMPTS,0))
        self.git("commit","--allow-empty","--no-verify","-qm","next")
        with self.assertRaisesRegex(c.plan.Refusal,"STALE_BASE_SHA"):p.pair_status(self.registry,"bob",now=1003)
        newer=c.Claims(self.repo,self.git("rev-parse","HEAD"),self.registry.db,self.index,self.registry.authorized)
        with self.assertRaisesRegex(c.plan.Refusal,"REGISTRY_IDENTITY_MISMATCH"):p.pair_status(newer,"bob",now=1003)

    def test_pair_status_missing_or_corrupt_registry_and_remote_route_refused(self):
        missing=c.Claims(self.repo,self.sha,self.home/"missing.sqlite",self.index,self.registry.authorized)
        with self.assertRaisesRegex(c.plan.Refusal,"CLAIMS_REGISTRY_NOT_INITIALIZED"):p.pair_status(missing,"bob",now=1000)
        self.assertFalse(missing.db.exists())
        remote=self.registry.request("bob",self.tokens["bob"],{"schemaVersion":1,"repository":c.REPO_ID,"repoSha":self.sha,"action":"pair-status"})
        self.assertEqual(remote["status"],"HOLD")
        data=self.issue();db=self.registry.connect()
        try:db.execute("UPDATE pairings SET used=2 WHERE pair_id=?",(data["pairId"],))
        finally:db.close()
        before=self.registry.db.read_bytes()
        with self.assertRaisesRegex(c.plan.Refusal,"PAIR_STATUS_METADATA_INVALID"):p.pair_status(self.registry,"bob",now=1001)
        self.assertEqual(self.registry.db.read_bytes(),before)

    def test_pair_status_cli_host_only_options_and_no_sensitive_fields(self):
        grants=self.home/"grants.json";grants.write_text(json.dumps(self.grants),encoding="utf-8")
        cli=Path(c.__file__);args=[sys.executable,"-B",str(cli),"pair-status","--repo",str(self.repo),"--sha",self.sha,
            "--db",str(self.registry.db),"--index",str(self.index),"--grants",str(grants),"--owner","bob"]
        before=self.registry.db.read_bytes();result=subprocess.run(args,capture_output=True,text=True,timeout=20)
        self.assertEqual(result.returncode,0);self.assertEqual(json.loads(result.stdout)["status"],"NOT_ISSUED")
        self.assertEqual(self.registry.db.read_bytes(),before)
        for options in (["--owner","alice"],["--ttl","180"],["--endpoint","https://127.0.0.1:8765"],["--auth-file",str(grants)],["--cert",str(grants)],["--port","8765"]):
            result=subprocess.run(args+options,capture_output=True,text=True,timeout=20)
            self.assertEqual(result.returncode,2);self.assertIn("HOLD",result.stdout+result.stderr)
            self.assertNotIn(self.tokens["bob"],result.stdout+result.stderr)
        self.assertEqual(self.registry.db.read_bytes(),before)

    def test_exact_owner_expiry_attempt_cap_active_claim_and_no_reissue(self):
        with self.assertRaisesRegex(c.plan.Refusal,"PAIR_OWNER_NOT_CONFIGURED"):self.issue("unknown")
        r=self.claim();self.assertEqual(r["status"],"ACQUIRED")
        with self.assertRaisesRegex(c.plan.Refusal,"PAIR_OWNER_HAS_ACTIVE_CLAIM"):self.issue()
        self.assertEqual(self.release(r)["status"],"RELEASED")
        data=self.issue();self.assertEqual(self.pair_state(data["pairId"]),(0,0))
        with self.assertRaisesRegex(c.plan.Refusal,"PAIR_OWNER_ALREADY_HAS_ACTIVE_CODE"):self.issue()
        r=self.claim();self.assertEqual(p.redeem(self.registry,self.raw(data),"public-ca",now=1001)["reason"],"PAIR_OWNER_HAS_ACTIVE_CLAIM")
        self.assertEqual(self.release(r)["status"],"RELEASED")
        expired=p.redeem(self.registry,self.raw(data),"public-ca",now=1060);self.assertEqual(expired["status"],"HOLD")
        data=self.issue(now=1061);wrong=dict(self.raw(data),secret=secrets.token_urlsafe(32))
        for _ in range(p.MAX_ATTEMPTS):self.assertEqual(p.redeem(self.registry,wrong,"public-ca",now=1062)["status"],"HOLD")
        self.assertEqual(self.pair_state(data["pairId"]),(p.MAX_ATTEMPTS,0))
        self.assertEqual(p.redeem(self.registry,self.raw(data),"public-ca",now=1062)["status"],"HOLD")
        other=self.issue(now=1063)
        self.assertEqual(p.redeem(self.registry,dict(self.raw(other),owner="alice"),"public-ca",now=1064)["status"],"HOLD")
        self.assertEqual(self.pair_state(other["pairId"]),(0,0))
        self.git("commit","--allow-empty","--no-verify","-qm","next")
        self.assertEqual(p.redeem(self.registry,self.raw(other),"public-ca",now=1064)["status"],"HOLD")
    def test_tls_exact_pin_before_secret_single_use_atomic_concurrent(self):
        cert,key=self.certificate("good");url=self.start(cert,key,cert)
        code=p.host_pair(self.registry,"bob",url,cert,cert,120);data=p.decode(code,self.sha)
        wrong=dict(data,fingerprint="f"*64)
        with self.assertRaisesRegex(c.plan.Refusal,"PAIR_TLS_PIN_MISMATCH"):p.obtain(wrong)
        self.assertEqual(self.pair_state(data["pairId"]),(0,0)) # secret not sent
        barrier=threading.Barrier(2)
        def attempt():
            barrier.wait(10)
            try:
                auth,ca=p.obtain(data)
                self.assertEqual(auth["owner"],"bob");self.assertTrue(hmac.compare_digest(auth["token"],self.tokens["bob"]))
                self.assertEqual(ca,cert.read_text(encoding="ascii"));return "ENROLLED"
            except c.plan.Refusal as exc:
                self.assertIn(str(exc),{"PAIR_REFUSED_OR_EXPIRED"});return "HOLD"
        with ThreadPoolExecutor(max_workers=2) as pool:
            results=[pool.submit(attempt) for _ in range(2)]
            self.assertEqual(sorted(r.result(timeout=30) for r in results),["ENROLLED","HOLD"])
        self.assertEqual(self.pair_state(data["pairId"]),(0,1))
        self.assertEqual(c.remote(url,"bob",self.tokens["bob"],{"schemaVersion":1,"repository":c.REPO_ID,"repoSha":self.sha,"action":"list"},cert)["claims"],[])
    def test_real_private_client_store_and_no_overwrite(self):
        cert,key=self.certificate("good");url=self.start(cert,key,cert)
        code=p.host_pair(self.registry,"bob",url,cert,cert,120)
        output=self.home/"private-client";r=p.enroll(code,self.repo,self.sha,output)
        self.assertEqual(r["status"],"ENROLLED")
        self.assertEqual({f.name for f in output.iterdir()},{"auth.json","ca.pem","client-pin.json"})
        auth=json.loads((output/"auth.json").read_text(encoding="utf-8"));self.assertTrue(hmac.compare_digest(auth["token"],self.tokens["bob"]))
        config=(output/"client-pin.json").read_text(encoding="utf-8");self.assertNotIn(self.tokens["bob"],config)
        next_code=p.host_pair(self.registry,"bob",url,cert,cert,120);data=p.decode(next_code,self.sha)
        before=(output/"auth.json").read_bytes()
        with self.assertRaisesRegex(c.plan.Refusal,"PAIR_NEW_LOCAL_DIRECTORY_REQUIRED"):p.enroll(next_code,self.repo,self.sha,output)
        self.assertTrue(hmac.compare_digest((output/"auth.json").read_bytes(),before));self.assertEqual(self.pair_state(data["pairId"]),(0,0))
        with self.assertRaisesRegex(c.plan.Refusal,"PAIR_LINKED_OR_REPO_OUTPUT_DENIED"):p.enroll(next_code,self.repo,self.sha,self.repo/"private-client")
    def test_received_wrong_ca_refuses_before_store_even_after_valid_pin(self):
        cert,key=self.certificate("good");bad,_=self.certificate("unrelated");url=self.start(cert,key,bad)
        code=p.host_pair(self.registry,"bob",url,cert,cert,120)
        dest=self.home/"refused-client"
        with self.assertRaises(ssl.SSLError):p.enroll(code,self.repo,self.sha,dest)
        self.assertFalse(dest.exists())
        self.assertEqual(self.pair_state(p.decode(code,self.sha)["pairId"]),(0,1))
    def test_disabled_route_and_interactive_only_commands(self):
        cert,key=self.certificate("good");url=self.start(cert,key,None)
        with self.assertRaisesRegex(c.plan.Refusal,"PAIR_LIVE_SERVICE_NOT_ENROLLMENT_READY"):p.host_pair(self.registry,"bob",url,cert,cert,120)
        auth=self.home/"grants.json";auth.write_text(json.dumps(self.grants),encoding="utf-8")
        forge=Path(c.__file__).resolve().parents[1]/"gmc.py"
        common=[sys.executable,"-B",str(forge),"claims"]
        r=subprocess.run([*common,"pair-code","--repo",str(self.repo),"--sha",self.sha,"--db",str(self.registry.db),"--index",str(self.index),"--grants",str(auth),"--owner","bob","--endpoint",url,"--cert",str(cert),"--enrollment-ca",str(cert)],capture_output=True,text=True,timeout=15)
        self.assertEqual(r.returncode,2);self.assertEqual(json.loads(r.stdout)["reason"],"PAIR_CODE_LOCAL_INTERACTIVE_CONSOLE_REQUIRED")
        dest=self.home/"noninteractive";r=subprocess.run([*common,"enroll","--repo",str(self.repo),"--sha",self.sha,"--enroll-dir",str(dest)],input="not-a-code",capture_output=True,text=True,timeout=15)
        self.assertEqual(r.returncode,2);self.assertEqual(json.loads(r.stdout)["reason"],"INTERACTIVE_NO_ECHO_REQUIRED");self.assertFalse(dest.exists())
        canary="GMCFORGE1."+secrets.token_urlsafe(32)
        r=subprocess.run([*common,"enroll","--repo",str(self.repo),"--sha",self.sha,"--enroll-dir",str(dest),canary],capture_output=True,text=True,timeout=15)
        self.assertEqual(r.returncode,2);self.assertFalse(canary in r.stdout+r.stderr)
    def test_real_route_rate_limit_and_secret_hash_only(self):
        cert,key=self.certificate("good");url=self.start(cert,key,cert)
        data=p.decode(p.host_pair(self.registry,"bob",url,cert,cert,120),self.sha)
        self.assertFalse(data["secret"].encode() in self.registry.db.read_bytes())
        bad=dict(self.raw(data),secret=secrets.token_urlsafe(32))
        for _ in range(6):
            result=p.post(url,data["fingerprint"],p.pin_context(),p.ROUTE,bad)
            self.assertEqual(result["status"],"HOLD")
        result=p.post(url,data["fingerprint"],p.pin_context(),p.ROUTE,self.raw(data))
        self.assertEqual(result["reason"],"ENROLL_RATE_LIMITED")
        self.assertEqual(self.pair_state(data["pairId"]),(p.MAX_ATTEMPTS,0))

    def test_exact_grant_change_and_registry_rollover_refuse_old_pairing(self):
        data=self.issue();old_grant=self.registry.authorized["bob"]
        self.registry.authorized["bob"]=(secrets.token_urlsafe(32),frozenset({"functional","optimization"}))
        self.assertEqual(p.redeem(self.registry,self.raw(data),"ca",now=1001)["status"],"HOLD")
        self.assertEqual(self.pair_state(data["pairId"]),(0,0));self.registry.authorized["bob"]=old_grant
        newer=self.home/"newer";subprocess.run(["git","clone","-q","--no-hardlinks",str(self.repo),str(newer)],capture_output=True,check=True)
        for args in (("remote","set-url","origin","https://github.com/xBonkx/CsharpGMC.git"),("config","user.name","QA"),("config","user.email","qa@example.invalid"),("commit","--allow-empty","--no-verify","-qm","next")):
            subprocess.run(["git","-C",str(newer),*args],capture_output=True,check=True)
        sha=subprocess.check_output(["git","-C",str(newer),"rev-parse","HEAD"],text=True).strip()
        newer_registry=c.Claims(newer,sha,self.registry.db,self.index,self.registry.authorized,verify=lambda *_:True,index_verify=lambda *_:True)
        self.assertEqual(newer_registry.rollover(self.sha)["status"],"ROLLED_OVER")
        self.assertEqual(p.redeem(newer_registry,self.raw(data),"ca",now=1001)["reason"],"PAIR_BASE_SHA_MISMATCH")
        self.assertEqual(p.redeem(newer_registry,dict(self.raw(data),repoSha=sha),"ca",now=1001)["status"],"HOLD")
        self.assertEqual(self.pair_state(data["pairId"]),(0,0))

    def test_exact_private_acl_parser_never_accepts_extra_inherited_or_weak_rules(self):
        sid="S-1-5-21-1-2-3-1001"; good=f"D:PAI(A;OICI;FA;;;SY)(A;OICI;FA;;;{sid})"
        self.assertTrue(p.private_sddl(good,sid))
        for bad in (good+"(A;OICI;FA;;;BU)",good.replace("D:P","D:"),good.replace("OICI","OI"),good.replace("FA","FR"),good.replace("(A;","(D;",1),good.replace(sid,"BA")):
            self.assertFalse(p.private_sddl(bad,sid))

    def test_rate_limit_per_source_and_global(self):
        limiter=p.Limiter();self.assertTrue(all(limiter.allow("one",now=100) for _ in range(6)));self.assertFalse(limiter.allow("one",now=100))
        self.assertTrue(all(limiter.allow(str(i),now=100) for i in range(24)));self.assertFalse(limiter.allow("another",now=100));self.assertTrue(limiter.allow("another",now=161))


if __name__=="__main__": unittest.main()
