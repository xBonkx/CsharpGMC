"""Synthetic TLS localhost and real private client ACL; no actual LAN claims."""
import json
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import secrets
import shutil
import subprocess
import sys
import tempfile
import threading
import unittest
from unittest.mock import patch

import claims_client as bridge
from index_store import IndexStore
from server import execute, tools, BATCH_TOOLS, RpcError


class ClaimsMcp(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory(prefix="gmc-forge-mcp-claims-test-")
        self.addCleanup(tmp.cleanup)
        self.home = Path(tmp.name).resolve(); self.repo = self.home / "repo"; self.repo.mkdir()
        for args in (("init","-q"),("config","user.name","QA"),("config","user.email","qa@example.invalid"),
                     ("remote","add","origin","https://github.com/xBonkx/CsharpGMC.git")):
            self.git(*args)
        (self.repo/"src").mkdir(); (self.repo/"src/A.cs").write_text("a")
        self.git("add","."); self.git("commit","--no-verify","-qm","fixture"); self.sha=self.git("rev-parse","HEAD")
        self.index=self.home/"index.json";self.index.write_text("{}")
        self.protocol,self.pairing=bridge.installed()
        self.token=secrets.token_urlsafe(32); self.other=secrets.token_urlsafe(32)
        self.registry=self.protocol.Claims(self.repo,self.sha,self.home/"claims.sqlite",self.index,
            self.protocol.grants({"owners":{"alice":{"token":self.token,"domains":["functional"]},
                                             "bob":{"token":self.other,"domains":["functional"]}}}),verify=lambda *_:True)
        self.registry.initialize()
        openssl=shutil.which("openssl")
        fallback=Path(r"C:/Program Files/Git/usr/bin/openssl.exe")
        if not openssl and fallback.is_file():openssl=str(fallback)
        if not openssl:self.skipTest("openssl unavailable for synthetic TLS")
        cert=self.home/"fixture.pem";key=self.home/"key.pem"
        subprocess.run([openssl,"req","-x509","-newkey","rsa:2048","-nodes","-days","1","-subj","/CN=Forge fixture",
                        "-addext","subjectAltName=IP:127.0.0.1","-addext","basicConstraints=critical,CA:TRUE",
                        "-out",str(cert),"-keyout",str(key)],capture_output=True,check=True,timeout=30)
        server=self.protocol.make_server(self.registry,port=0,cert=cert,key=key,enrollment_ca=cert)
        self.server=server
        worker=threading.Thread(target=server.serve_forever,daemon=True); worker.start()
        self.addCleanup(lambda:(server.shutdown(),server.server_close(),worker.join(3)))
        self.url=f"https://127.0.0.1:{server.server_port}"
        code=self.pairing.host_pair(self.registry,"alice",self.url,cert,cert,120)
        self.folder=self.home/"client"; self.pairing.enroll(code,self.repo,self.sha,self.folder)
        self.config=self.folder/"client-pin.json"
        self.store=IndexStore(self.repo,self.index,claims_config=str(self.config))

    def git(self,*args):
        return subprocess.check_output(["git","-C",str(self.repo),*args],stderr=subprocess.PIPE,text=True).strip()

    def call(self,tool,**kw):
        result=execute(self.store,tool,{"workspace":str(self.repo),"repo_sha":self.sha,**kw})
        self.assertNotIn(self.token,json.dumps(result));self.assertNotIn(self.other,json.dumps(result))
        return result

    def candidate(self,owner="alice"):
        return {"id":"BUG-1","domain":"functional","owner":owner,"scopeConfirmed":True,"priority":"P1",
                "authorization":"confirmed","continuationConfirmed":False,"dependencies":[],"writePaths":["src/A.cs"],
                "readPaths":[],"writeMechanisms":[],"readMechanisms":[],"writeSymbols":[],"readSymbols":[]}

    def config_change(self, **kw):
        data=json.loads(self.config.read_text(encoding="utf-8"));data.update(kw)
        self.config.write_text(json.dumps(data),encoding="utf-8")

    def test_real_tls_status_acquire_release_and_no_duplicate(self):
        # Fixture graph proof is injected, while both real HTTPS and central SQLite
        # acquire/release and scope conflict paths are exercised end-to-end.
        self.assertEqual(self.call("claims_status")["claims"],[])
        with patch.object(self.protocol,"verified_index_pin",return_value=True):
            first=self.call("claims_acquire",candidate=self.candidate(),confirmed=True)
            self.assertEqual(first["status"],"ACQUIRED")
            second=self.call("claims_acquire",candidate=self.candidate(),confirmed=True)
            self.assertEqual(second["status"],"HOLD")
        state=self.call("claims_status")
        self.assertEqual(state["configuredOwner"],"alice");self.assertEqual(len(state["claims"]),1)
        self.assertEqual(self.call("claims_release",id="BUG-1",claim_id="0"*32,confirmed=True)["status"],"HOLD")
        self.assertEqual(self.call("claims_release",id="BUG-1",claim_id=first["claimId"],confirmed=True)["status"],"RELEASED")
        self.assertEqual(self.call("claims_status")["claims"],[])

    def test_internal_snapshot_handoff_real_tls_complete_current_and_not_public(self):
        own=self.registry.request("alice",self.token,{"schemaVersion":1,"repository":self.protocol.REPO_ID,
            "repoSha":self.sha,"action":"acquire","candidate":self.candidate()})
        peer=dict(self.candidate("bob"),id="BUG-2",writePaths=["src/B.cs"])
        second=self.registry.request("bob",self.other,{"schemaVersion":1,"repository":self.protocol.REPO_ID,
            "repoSha":self.sha,"action":"acquire","candidate":peer})
        self.assertEqual((own["status"],second["status"]),("ACQUIRED","ACQUIRED"))
        checks=[]
        result=bridge.read_verified_snapshot(self.store,self.sha,lambda:checks.append(True))
        self.assertEqual(result["status"],"VERIFIED_INTERNAL_SNAPSHOT")
        self.assertEqual(result["configuredOwner"],"alice")
        self.assertEqual(result["repoSha"],self.sha)
        self.assertTrue(result["claimsComplete"] and result["snapshotVerified"])
        self.assertEqual(result["snapshotClaimCount"],2)
        self.assertEqual({r["claimId"] for r in result["claims"]},{own["claimId"],second["claimId"]})
        self.assertEqual(result["snapshotDigest"],self.protocol.snapshot_digest(self.sha,"alice",result["claims"]))
        self.assertGreaterEqual(len(checks),4)  # header + two pages + final header
        self.assertFalse(result["executionAllowed"] or result["currentPass"])
        self.assertNotIn(self.token,json.dumps(result));self.assertNotIn(self.other,json.dumps(result))
        self.assertNotIn(bridge._INTERNAL_SNAPSHOT,bridge.TOOLS)
        self.assertNotIn(bridge._INTERNAL_SNAPSHOT,BATCH_TOOLS)
        self.assertNotIn(bridge._INTERNAL_SNAPSHOT,{s["name"] for s in tools(self.store)})
        with self.assertRaisesRegex(RpcError,"Unknown tool"):self.call(bridge._INTERNAL_SNAPSHOT)
        self.assertEqual(len(self.call("claims_status")["claims"]),2)

    def test_internal_snapshot_handoff_refuses_stale_or_changed_without_rows(self):
        self.config_change(repoSha="0"*40)
        with patch.object(self.protocol,"remote",side_effect=AssertionError("network forbidden")):
            stale=bridge.read_verified_snapshot(self.store,self.sha)
        self.assertEqual(stale["status"],"HOLD");self.assertFalse(stale["claimsComplete"] or stale["snapshotVerified"])
        self.assertNotIn("claims",stale);self.assertFalse(stale["executionAllowed"])
        self.config_change(repoSha=self.sha)
        receipt=self.registry.request("alice",self.token,{"schemaVersion":1,"repository":self.protocol.REPO_ID,
            "repoSha":self.sha,"action":"acquire","candidate":self.candidate()})
        self.assertEqual(receipt["status"],"ACQUIRED")
        remote=self.protocol.remote;changed=[]
        def race(endpoint,owner,secret,request,ca,**kwargs):
            result=remote(endpoint,owner,secret,request,ca,**kwargs)
            if request["action"]=="snapshot-page" and not changed:
                changed.append(True)
                self.assertEqual(self.registry.request("alice",self.token,{"schemaVersion":1,"repository":self.protocol.REPO_ID,
                    "repoSha":self.sha,"action":"release","id":receipt["id"],"claimId":receipt["claimId"]})["status"],"RELEASED")
            return result
        with patch.object(self.protocol,"remote",side_effect=race):
            result=bridge.read_verified_snapshot(self.store,self.sha)
        self.assertEqual(result["status"],"HOLD")
        self.assertEqual(result["reason"],"CLAIMS_SNAPSHOT_INCOMPLETE_OR_STALE")
        self.assertFalse(result["claimsComplete"] or result["snapshotVerified"] or result["executionAllowed"])
        self.assertNotIn("claims",result)

    def test_stale_owner_confirmation_and_bad_identity_do_not_send(self):
        with patch.object(self.protocol,"remote",side_effect=AssertionError("network forbidden")):
            self.assertEqual(self.call("claims_status",repo_sha="0"*40)["status"],"HOLD")
            self.assertEqual(self.call("claims_acquire",candidate=self.candidate(),confirmed=False)["status"],"HOLD")
            self.assertEqual(self.call("claims_acquire",candidate=self.candidate("bob"),confirmed=True)["status"],"HOLD")
            with patch.object(self.protocol,"verified_index_pin",return_value=False):
                self.assertEqual(self.call("claims_acquire",candidate=self.candidate(),confirmed=True)["status"],"HOLD")
            self.config_change(repoSha="0"*40)
            self.assertEqual(self.call("claims_status")["status"],"HOLD")
        self.config_change(repoSha=self.sha)
        self.assertEqual(self.call("claims_status")["claims"],[])

    def test_tls_leaf_mismatch_before_request_and_invalid_config_basename(self):
        self.config_change(leafSha256="0"*64)
        with patch.object(self.registry,"request",side_effect=AssertionError("request received before TLS pin")):
            self.assertEqual(self.call("claims_status")["reason"],"CLAIMS_TLS_PIN_MISMATCH")
        self.config_change(authFile="../external.json")
        with patch.object(self.protocol,"remote",side_effect=AssertionError("network forbidden")):
            self.assertEqual(self.call("claims_status")["status"],"HOLD")

    def test_evidence_batch_mcp_requires_explicit_owner_and_local_index(self):
        candidates=[dict(self.candidate(),id=i,domain="acceptance",writePaths=[],readPaths=["src/A.cs"],readSymbols=["Demo:M:A.Run"],
                         readMechanisms=[self.protocol.plan.EVIDENCE_ONLY],writeMechanisms=["qa-route"]) for i in ("541","542")]
        with patch.object(self.protocol,"remote",side_effect=AssertionError("no network without confirmation")):
            self.assertEqual(self.call("claims_evidence_acquire_batch",confirmed=False,candidates=candidates)["reason"],"CLAIMS_EXPLICIT_CONFIRMATION_REQUIRED")
        with patch.object(self.protocol,"verified_index_pin",return_value=False):
            self.assertEqual(self.call("claims_evidence_acquire_batch",confirmed=True,candidates=candidates)["reason"],"CLAIMS_LOCAL_INDEX_PIN_MISMATCH")
        with patch.object(self.protocol,"verified_index_pin",return_value=True):
            self.assertEqual(self.call("claims_evidence_acquire_batch",confirmed=True,candidates=candidates)["reason"],"OWNER_SCOPE_NOT_AUTHORIZED")

    def test_acceptance_close_real_tls_requires_reviewed_exact_owner_claim(self):
        member={"id":"541","claimId":"a"*32,"criterionBlockSha256":"b"*64,"testedRepoSha":self.sha,"evidenceSha256":"c"*64}
        with patch.object(self.protocol,"remote",side_effect=AssertionError("no network without confirmation")):
            self.assertEqual(self.call("claims_close_reserve",confirmed=False,members=[member])["reason"],"CLAIMS_EXPLICIT_CONFIRMATION_REQUIRED")
        denied=self.call("claims_close_reserve",confirmed=True,members=[member])
        self.assertEqual(denied["reason"],"OWNER_SCOPE_NOT_AUTHORIZED",denied)
        key,domains=self.registry.authorized["alice"]
        self.registry.authorized["alice"]=(key,domains|{"acceptance"}) # synthetic fixture only
        actual=self.call("claims_close_reserve",confirmed=True,members=[member])
        self.assertEqual(actual["reason"],"ACCEPTANCE_CLOSE_EXACT_OWNER_EVIDENCE_REQUIRED",actual)
        self.assertEqual(self.call("claims_status")["claims"],[])

    def test_missing_config_schema_no_credentials_or_batch(self):
        self.store.claims_config=None
        self.assertEqual(self.call("claims_status")["reason"],"CLAIMS_CLIENT_NOT_CONFIGURED")
        for spec in (s for s in tools(self.store) if s["name"] in bridge.TOOLS):
            self.assertNotIn("token",spec["inputSchema"]["properties"])
            self.assertNotIn("endpoint",spec["inputSchema"]["properties"])
            self.assertNotIn(spec["name"],BATCH_TOOLS)
        with self.assertRaises(ValueError):
            self.call("claims_status",auth_file=str(self.config))

    def test_other_owner_cannot_release_and_actual_stdio_status(self):
        candidate=self.candidate("bob")
        held=self.registry.request("bob",self.other,{"schemaVersion":1,"repository":self.protocol.REPO_ID,
            "repoSha":self.sha,"action":"acquire","candidate":candidate})
        self.assertEqual(held["status"],"ACQUIRED")
        refusal=self.call("claims_release",id="BUG-1",claim_id=held["claimId"],confirmed=True)
        self.assertEqual(refusal["status"],"HOLD")
        server=Path(__file__).with_name("server.py")
        with subprocess.Popen([sys.executable,"-B",str(server),"--repo",str(self.repo),"--index",str(self.index),
              "--claims-config",str(self.config),"stdio"],stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.PIPE,
              text=True,encoding="utf-8") as proc:
            try:
                def send(message):
                    proc.stdin.write(json.dumps({"jsonrpc":"2.0",**message})+"\n");proc.stdin.flush()
                send({"id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"fixture","version":"1"}}})
                self.assertEqual(json.loads(proc.stdout.readline())["id"],1)
                send({"method":"notifications/initialized"})
                send({"id":2,"method":"tools/list","params":{}})
                self.assertTrue(set(bridge.TOOLS)<={x["name"] for x in json.loads(proc.stdout.readline())["result"]["tools"]})
                send({"id":3,"method":"tools/call","params":{"name":"claims_status","arguments":{"workspace":str(self.repo),"repo_sha":self.sha}}})
                reply=json.loads(proc.stdout.readline()); self.assertEqual(reply["id"],3)
                result=json.loads(reply["result"]["content"][0]["text"])
                self.assertEqual(result["status"],"CLAIMS_COMPLETE");self.assertEqual(len(result["claims"]),1)
                self.assertEqual(result["claims"][0]["owner"],"bob")
                self.assertNotIn(self.token,json.dumps(reply));self.assertNotIn(self.other,json.dumps(reply))
            finally:
                proc.stdin.close();proc.wait(timeout=15)

    def test_host_local_exact_owner_auth_basename(self):
        (self.folder/"auth.json").rename(self.folder/"alice-auth.json")
        self.config_change(authFile="alice-auth.json")
        self.assertEqual(self.call("claims_status")["claims"],[])
        self.config_change(authFile="bob-auth.json")
        with patch.object(self.protocol,"remote",side_effect=AssertionError("network forbidden")):
            self.assertEqual(self.call("claims_status")["status"],"HOLD")

    def test_cli_public_leaf_pin_and_remote_stale_sha(self):
        data=json.loads(self.config.read_text(encoding="utf-8"))
        cli=bridge.DISPATCH/"claims.py"
        base=[sys.executable,"-B",str(cli),"list","--repo",str(self.repo),"--sha",self.sha,
              "--endpoint",self.url,"--auth-file",str(self.folder/"auth.json"),"--ca",str(self.folder/"ca.pem"),"--leaf-sha256"]
        for fingerprint,status in ((data["leafSha256"],"CLAIMS_COMPLETE"),("0"*64,"HOLD")):
            proc=subprocess.run(base+[fingerprint],capture_output=True,timeout=30)
            result=json.loads(proc.stdout);self.assertEqual(result["status"],status)
            self.assertNotIn(self.token,proc.stdout.decode());self.assertNotIn(self.token,proc.stderr.decode())
        self.assertEqual(self.call("claims_status",workspace=str(self.home))["reason"],"CLAIMS_WORKSPACE_MISMATCH")
        self.git("commit","--allow-empty","--no-verify","-qm","next")
        next_sha=self.git("rev-parse","HEAD")
        self.config_change(repoSha=next_sha)
        self.assertEqual(self.call("claims_status",repo_sha=next_sha)["reason"],"STALE_OR_FOREIGN_REPOSITORY")

    def test_local_pin_changed_during_remote_request_holds(self):
        remote=self.protocol.remote
        def changed(*args,**kw):
            result=remote(*args,**kw)
            self.git("commit","--allow-empty","--no-verify","-qm","next")
            return result
        with patch.object(self.protocol,"remote",side_effect=changed):
            self.assertEqual(self.call("claims_status")["reason"],"CLAIMS_LOCAL_PIN_CHANGED_RECONCILE_LIST")

    def rollover_fixture(self):
        # Same TLS endpoint/leaf and durable synthetic registry, changed exact Git
        # pin. No actual product/LAN claims or live config touches.
        self.git("commit","--allow-empty","--no-verify","-qm","next")
        new=self.git("rev-parse","HEAD")
        registry=self.protocol.Claims(self.repo,new,self.home/"claims.sqlite",self.index,
            self.protocol.grants({"owners":{"alice":{"token":self.token,"domains":["functional"]},
                                             "bob":{"token":self.other,"domains":["functional"]}}}),
            verify=lambda *_:True,index_verify=lambda *_:True)
        self.assertEqual(registry.rollover(self.sha)["status"],"ROLLED_OVER")
        self.server.claims=registry
        self.registry=registry
        return new

    def assert_rebind_only_sha(self,old,new,auth,ca):
        config=json.loads(self.config.read_text(encoding="utf-8"))
        self.assertEqual(config,dict(old,repoSha=new))
        self.assertTrue((self.folder/"auth.json").read_bytes()==auth)
        self.assertTrue((self.folder/"ca.pem").read_bytes()==ca)
        verified,_,_=bridge.verify_private(self.config,self.repo,self.protocol,self.pairing)
        self.assertEqual(verified,config)
        self.assertFalse((self.folder/".client-pin.rebind.lock").exists())
        self.assertEqual(list(self.folder.glob(".client-pin.rebind-*.tmp")),[])
        self.assertEqual(self.call("claims_status",repo_sha=new)["status"],"CLAIMS_COMPLETE")

    def test_rebind_cli_actual_tls_exact_config_and_acl(self):
        previous=json.loads(self.config.read_text(encoding="utf-8"));auth=(self.folder/"auth.json").read_bytes();ca=(self.folder/"ca.pem").read_bytes()
        new=self.rollover_fixture()
        self.assertEqual(self.call("claims_status",repo_sha=new)["status"],"HOLD")
        cli=bridge.DISPATCH.parent/"gmc.py"
        args=[sys.executable,"-B",str(cli),"claims","rebind","--repo",str(self.repo),"--old-sha",self.sha,"--sha",new,"--claims-config",str(self.config)]
        proc=subprocess.run(args,capture_output=True,timeout=30)
        self.assertEqual(proc.returncode,0);result=json.loads(proc.stdout)
        self.assertEqual(result,{"status":"REBOUND","previousRepoSha":self.sha,"repoSha":new,"owner":"alice"})
        self.assertNotIn(self.token,proc.stdout.decode());self.assertNotIn(self.token,proc.stderr.decode())
        self.assert_rebind_only_sha(previous,new,auth,ca)
        again=subprocess.run(args,capture_output=True,timeout=30)
        self.assertEqual(json.loads(again.stdout)["status"],"HOLD")
        self.assert_rebind_only_sha(previous,new,auth,ca)

    @unittest.skipUnless(sys.platform == "win32", "Windows security descriptors")
    def test_rebind_windows_protected_staging(self):
        previous=json.loads(self.config.read_text(encoding="utf-8"))
        auth=(self.folder/"auth.json").read_bytes();ca=(self.folder/"ca.pem").read_bytes()
        new=self.rollover_fixture()
        native=bridge.windows_sddl
        # Older enrollments inherit their two ACEs from the private directory.
        for path in self.folder.iterdir():
            subprocess.run(["icacls",str(path),"/reset"],capture_output=True,check=True,timeout=10)
        bridge.verify_private(self.config,self.repo,self.protocol,self.pairing)
        original=self.config.read_bytes()
        def wrong_owner(path):
            descriptor=native(path)
            if path.suffix==".tmp":
                return "O:BA"+descriptor[descriptor.index("D:"):]
            return descriptor
        with patch.object(bridge,"windows_sddl",side_effect=wrong_owner):
            refused=bridge.rebind(self.repo,self.sha,new,self.config)
        self.assertEqual(refused,{"status":"HOLD","reason":"CLAIMS_PRIVATE_ACL_UNVERIFIED"})
        self.assertEqual(self.config.read_bytes(),original)
        self.assertFalse((self.folder/".client-pin.rebind.lock").exists())
        self.assertEqual(list(self.folder.glob(".client-pin.rebind-*.tmp")),[])
        seen=set()
        def inspect(path):
            descriptor=native(path)
            if path.name.startswith(".client-pin.rebind"):
                seen.add(path.suffix)
                # Model a host where default ownership of inherited files differs.
                if "D:P" not in descriptor:
                    return "O:BA"+descriptor[descriptor.index("D:"):]
            return descriptor
        with patch.object(bridge,"windows_sddl",side_effect=inspect):
            result=bridge.rebind(self.repo,self.sha,new,self.config)
        self.assertEqual(result.get("status"),"REBOUND",result)
        self.assertEqual(seen,{".lock",".tmp"})
        self.assertIn("D:P",native(self.config))
        self.assert_rebind_only_sha(previous,new,auth,ca)

    def test_rebind_concurrent_exactly_one_and_lock_not_removed(self):
        previous=json.loads(self.config.read_text(encoding="utf-8"));auth=(self.folder/"auth.json").read_bytes();ca=(self.folder/"ca.pem").read_bytes()
        new=self.rollover_fixture();lock=self.folder/".client-pin.rebind.lock";lock.write_bytes(b"other writer")
        self.assertEqual(bridge.rebind(self.repo,self.sha,new,self.config)["reason"],"CLAIMS_REBIND_LOCKED")
        self.assertEqual(lock.read_bytes(),b"other writer");lock.unlink()
        barrier=threading.Barrier(2)
        def attempt():
            barrier.wait(timeout=10);return bridge.rebind(self.repo,self.sha,new,self.config)["status"]
        with ThreadPoolExecutor(max_workers=2) as pool:
            fs=[pool.submit(attempt) for _ in range(2)]
            self.assertEqual(sorted(f.result(timeout=30) for f in fs),["HOLD","REBOUND"])
        self.assert_rebind_only_sha(previous,new,auth,ca)

    def test_rebind_wrong_leaf_owner_and_stale_server_leave_config(self):
        # Local HEAD moves while server registry remains at old pin.
        self.git("commit","--allow-empty","--no-verify","-qm","next")
        new=self.git("rev-parse","HEAD");original=self.config.read_bytes()
        self.assertEqual(bridge.rebind(self.repo,self.sha,new,self.config)["status"],"HOLD")
        self.assertEqual(self.config.read_bytes(),original)
        self.config_change(leafSha256="0"*64);wrong=self.config.read_bytes()
        self.assertEqual(bridge.rebind(self.repo,self.sha,new,self.config)["status"],"HOLD")
        self.assertEqual(self.config.read_bytes(),wrong)
        self.config_change(owner="bob");wrong=self.config.read_bytes()
        with patch.object(self.protocol,"remote",side_effect=AssertionError("network forbidden")):
            self.assertEqual(bridge.rebind(self.repo,self.sha,new,self.config)["reason"],"CLAIMS_CONFIG_OWNER_MISMATCH")
            self.assertEqual(bridge.rebind(self.repo,"0"*40,new,self.config)["reason"],"CLAIMS_REBIND_OLD_PIN_MISMATCH")
        self.assertEqual(self.config.read_bytes(),wrong)
        self.assertFalse((self.folder/".client-pin.rebind.lock").exists())

    def test_rebind_config_bytes_changed_during_request_no_replacement(self):
        new=self.rollover_fixture();original=self.config.read_bytes();remote=self.protocol.remote
        def changed(*args,**kw):
            result=remote(*args,**kw)
            self.config.write_bytes(original+b"\n")
            return result
        with patch.object(self.protocol,"remote",side_effect=changed):
            result=bridge.rebind(self.repo,self.sha,new,self.config)
        self.assertEqual(result["reason"],"CLAIMS_REBIND_CONFIG_CHANGED")
        self.assertEqual(self.config.read_bytes(),original+b"\n")
        self.assertFalse((self.folder/".client-pin.rebind.lock").exists())
        self.assertEqual(list(self.folder.glob(".client-pin.rebind-*.tmp")),[])

    def test_rebind_local_head_changed_during_request_no_replacement(self):
        new=self.rollover_fixture();original=self.config.read_bytes();remote=self.protocol.remote
        def changed(*args,**kw):
            result=remote(*args,**kw);self.git("commit","--allow-empty","--no-verify","-qm","moved again");return result
        with patch.object(self.protocol,"remote",side_effect=changed):
            self.assertEqual(bridge.rebind(self.repo,self.sha,new,self.config)["status"],"HOLD")
        self.assertEqual(self.config.read_bytes(),original)
        self.assertFalse((self.folder/".client-pin.rebind.lock").exists())

    def test_rebind_second_remote_check_and_credential_change_hold(self):
        new=self.rollover_fixture();original=self.config.read_bytes();remote=self.protocol.remote;calls=[]
        def host_changed(*args,**kw):
            calls.append(1)
            return remote(*args,**kw) if len(calls)==1 else {"status":"HOLD","reason":"STALE_OR_FOREIGN_REPOSITORY"}
        with patch.object(self.protocol,"remote",side_effect=host_changed):
            self.assertEqual(bridge.rebind(self.repo,self.sha,new,self.config)["reason"],"CLAIMS_REBIND_AUTHENTICATED_NEW_PIN_UNVERIFIED")
        self.assertEqual(len(calls),2);self.assertEqual(self.config.read_bytes(),original)
        auth=self.folder/"auth.json"
        def auth_changed(*args,**kw):
            result=remote(*args,**kw)
            auth.write_text(json.dumps({"owner":"alice","token":self.other}),encoding="utf-8")
            return result
        with patch.object(self.protocol,"remote",side_effect=auth_changed):
            self.assertEqual(bridge.rebind(self.repo,self.sha,new,self.config)["reason"],"CLAIMS_REBIND_CREDENTIAL_FILES_CHANGED")
        self.assertEqual(self.config.read_bytes(),original)
        self.assertFalse((self.folder/".client-pin.rebind.lock").exists())

    def test_rebind_cli_interrupt_and_endpoint_override_fail_closed(self):
        from contextlib import redirect_stdout
        import io
        class Capture(io.StringIO):
            def reconfigure(self, **kw): pass
        original=self.config.read_bytes();new=self.rollover_fixture()
        args=["rebind","--repo",str(self.repo),"--old-sha",self.sha,"--sha",new,"--claims-config",str(self.config)]
        with patch.object(bridge,"rebind",side_effect=KeyboardInterrupt):
            out=Capture()
            with redirect_stdout(out): code=self.protocol.main(args)
            self.assertEqual(code,2);self.assertEqual(json.loads(out.getvalue())["reason"],"CLAIMS_REBIND_INTERRUPTED_CHECK_CONFIG")
        out=Capture()
        with redirect_stdout(out): code=self.protocol.main(args+["--endpoint",self.url])
        self.assertEqual(code,2);self.assertEqual(json.loads(out.getvalue())["status"],"HOLD")
        self.assertEqual(self.config.read_bytes(),original)

    def test_rebind_foreign_basename_and_linked_config_denied(self):
        import os
        original=self.config.read_bytes();new=self.rollover_fixture()
        foreign=self.folder/"other.json";foreign.write_bytes(original)
        with patch.object(self.protocol,"remote",side_effect=AssertionError("network forbidden")):
            self.assertEqual(bridge.rebind(self.repo,self.sha,new,foreign)["reason"],"CLAIMS_PRIVATE_CONFIG_REQUIRED")
        target=self.folder/"linked-target.json";self.config.rename(target)
        try:
            try: os.symlink(target,self.config)
            except OSError:
                self.skipTest("symlink creation unavailable; foreign basename refusal passed")
            with patch.object(self.protocol,"remote",side_effect=AssertionError("network forbidden")):
                self.assertEqual(bridge.rebind(self.repo,self.sha,new,self.config)["reason"],"CLAIMS_LINKED_OR_REPO_CONFIG_DENIED")
            self.assertEqual(target.read_bytes(),original)
        finally:
            if self.config.is_symlink():self.config.unlink()
            target.rename(self.config)

    def test_wide_mcp_exact_marker_roundtrip_and_late_file_hold(self):
        paths=[f"src/Scope{i:02}.cs" for i in range(20)]+["tests/GmcSmeta.App.Checks/Program.cs"]
        row=dict(self.candidate(),id="BUG-1",writePaths=paths,largeWriteScopeConfirmed=True)
        bad=dict(row);bad.pop("largeWriteScopeConfirmed")
        with patch.object(self.protocol,"remote",side_effect=AssertionError("no network for unconfirmed wide scope")):
            result=self.call("claims_acquire",candidate=bad,confirmed=True);self.assertEqual(result["status"],"HOLD")
        with patch.object(self.protocol,"verified_index_pin",return_value=True):
            receipt=self.call("claims_acquire",candidate=row,confirmed=True)
        self.assertEqual(receipt["status"],"ACQUIRED")
        listed=self.call("claims_status");self.assertEqual(listed["status"],"CLAIMS_COMPLETE")
        self.assertEqual(listed["claims"][0]["writePaths"],paths);self.assertTrue(listed["claims"][0]["largeWriteScopeConfirmed"])
        overlap=dict(self.candidate(),id="BUG-2",readPaths=[paths[-1]])
        plan=self.call("claims_plan",candidates=[overlap]);self.assertEqual(plan["status"],"HOLD")
        self.assertEqual(plan["held"][0]["reason"],"FILE_SCOPE_OVERLAP")
        self.assertEqual(plan["held"][0]["conflictEvidence"]["otherKey"],paths[-1])
        self.assertEqual(self.call("claims_release",id="BUG-1",claim_id=receipt["claimId"],confirmed=True)["status"],"RELEASED")

    def test_wide_read_r75_mcp_plan_acquire_snapshot_and_tail_conflict(self):
        # Real TLS + registry + MCP schema/client/planner with injected graph proof.
        writes=[f"src/WideReadW{i:02}.cs" for i in range(21)]
        reads=[f"src/WideReadR{i:02}.cs" for i in range(75)]
        row=dict(self.candidate(),writePaths=writes,readPaths=reads,
                 largeWriteScopeConfirmed=True,largeReadScopeConfirmed=True)
        absent=dict(row);absent.pop("largeReadScopeConfirmed")
        with patch.object(self.protocol,"remote",side_effect=AssertionError("no network for unconfirmed wide read")):
            for bad in (absent,dict(row,largeReadScopeConfirmed=False),dict(row,readPaths=reads[:50])):
                self.assertEqual(self.call("claims_acquire",candidate=bad,confirmed=True)["status"],"HOLD")
            self.assertEqual(self.call("claims_acquire",candidate=row,confirmed=False)["status"],"HOLD")
            self.assertEqual(self.call("claims_plan",candidates=[absent])["status"],"HOLD")
        seen=[]
        def evidence(root,index,snapshot,verify_cache):
            self.assertTrue(verify_cache)
            for candidate in snapshot["candidates"]:
                if candidate["id"]=="BUG-1":
                    self.assertEqual(candidate["readPaths"],reads);self.assertTrue(candidate["largeReadScopeConfirmed"])
                seen.append(candidate["id"])
            return {r["id"]:{"ok":True,"exactSymbols":1,"knownDirectConsumerFiles":50} for r in snapshot["candidates"]},{"mode":"fixture-complete"}
        with patch.object(self.protocol.plan,"evidence_for",side_effect=evidence):
            proposed=self.call("claims_plan",candidates=[row])
        self.assertEqual(seen,["BUG-1"]);self.assertEqual(proposed["status"],"PROPOSALS_ONLY")
        self.assertEqual(proposed["dispatchCount"],0);self.assertEqual(proposed["proposed"][0]["readPaths"],reads)
        self.assertTrue(proposed["proposed"][0]["largeReadScopeConfirmed"])
        self.assertEqual(self.call("claims_status")["claims"],[])
        with patch.object(self.protocol,"verified_index_pin",return_value=True):
            receipt=self.call("claims_acquire",candidate=row,confirmed=True)
        self.assertEqual(receipt["status"],"ACQUIRED")
        state=self.call("claims_status")
        self.assertEqual(state["status"],"CLAIMS_COMPLETE");self.assertEqual(state["claims"][0]["readPaths"],reads)
        self.assertTrue(state["claims"][0]["largeReadScopeConfirmed"])
        overlap=dict(self.candidate(),id="BUG-2",writePaths=[reads[-1].upper()])
        plan=self.call("claims_plan",candidates=[overlap])
        self.assertEqual(plan["status"],"HOLD");self.assertEqual(plan["held"][0]["reason"],"FILE_SCOPE_OVERLAP")
        self.assertEqual(plan["held"][0]["conflictEvidence"]["otherKey"],reads[-1])
        self.assertEqual(plan["held"][0]["conflictEvidence"]["otherAccess"],"read")
        self.assertEqual(self.call("claims_release",id="BUG-1",claim_id=receipt["claimId"],confirmed=True)["status"],"RELEASED")
        # Ordinary client and stored shape remain flag-free.
        with patch.object(self.protocol,"verified_index_pin",return_value=True):
            ordinary=self.call("claims_acquire",candidate=dict(self.candidate(),readPaths=reads[:50]),confirmed=True)
        self.assertEqual(ordinary["status"],"ACQUIRED")
        old=self.call("claims_status")["claims"][0]
        self.assertEqual(old["readPaths"],reads[:50]);self.assertNotIn("largeReadScopeConfirmed",old)
        self.assertNotIn("largeWriteScopeConfirmed",old)
        self.assertEqual(self.call("claims_release",id="BUG-1",claim_id=ordinary["claimId"],confirmed=True)["status"],"RELEASED")

    def test_high_fanout_mcp_status_budget_never_returns_partial_claims(self):
        # Actual MCP HTTPS acquire/release of a 39-read scope with explicit
        # synthetic local/host semantic proof (real proof covered separately).
        direct=[f"src/Direct{i:02}.cs" for i in range(39)]
        with patch.object(self.protocol,"verified_index_pin",return_value=True):
            receipt=self.call("claims_acquire",candidate=dict(self.candidate(),id="BUG-0",readPaths=direct),confirmed=True)
        self.assertEqual(receipt["status"],"ACQUIRED")
        self.assertEqual(self.call("claims_status")["claims"][0]["readPaths"],direct)
        self.assertEqual(self.call("claims_release",id="BUG-0",claim_id=receipt["claimId"],confirmed=True)["status"],"RELEASED")
        for n in range(1,7):
            row=dict(self.candidate(),id=f"BUG-{n}",writePaths=[f"src/Scope{n}.cs"],
                     readPaths=[f"src/High{n}-{i:02}-"+"x"*160+".cs" for i in range(50)])
            result=self.registry.request("alice",self.token,{"schemaVersion":1,"repository":self.protocol.REPO_ID,
                "repoSha":self.sha,"action":"acquire","candidate":row})
            self.assertEqual(result["status"],"ACQUIRED")
        complete=self.registry.request("alice",self.token,{"schemaVersion":1,"repository":self.protocol.REPO_ID,
            "repoSha":self.sha,"action":"list"})
        self.assertEqual(len(complete["claims"]),6)
        self.assertTrue(all(len(row["readPaths"])==50 for row in complete["claims"]))
        result=self.call("claims_status")
        self.assertEqual(result["status"],"HOLD");self.assertEqual(result["reason"],"COMPLETE_LIST_OUTPUT_BOUND")
        self.assertFalse(result["claimsComplete"]);self.assertTrue(result["snapshotVerified"])
        self.assertEqual(result["snapshotClaimCount"],6);self.assertNotIn("claims",result)
        # Actual TLS page assembly supplies all 6×50 scopes internally to the
        # existing planner. Only the semantic task/graph proof is a synthetic
        # fixture; conflict selection, bounded output and registry are real.
        disjoint=dict(self.candidate(),id="BUG-7",writePaths=["src/Separate.cs"])
        overlap=dict(self.candidate(),id="BUG-8",writePaths=[complete["claims"][-1]["readPaths"][-1]])
        seen=[]
        def evidence(root,index,snapshot,verify_cache):
            self.assertTrue(verify_cache)
            self.assertEqual(snapshot["claims"],[self.protocol.plan.scope(self.repo,r,claim=True) for r in complete["claims"]])
            seen.append(len(snapshot["claims"]))
            return {r["id"]:{"ok":True,"exactSymbols":1,"knownDirectConsumerFiles":0} for r in snapshot["candidates"]},{"mode":"fixture-complete"}
        with patch.object(self.protocol.plan,"evidence_for",side_effect=evidence):
            planned=self.call("claims_plan",candidates=[disjoint,overlap])
        self.assertEqual(seen,[6]);self.assertEqual(planned["status"],"PROPOSALS_ONLY")
        self.assertEqual(planned["dispatchCount"],0);self.assertTrue(planned["planOnly"])
        self.assertEqual([r["id"] for r in planned["proposed"]],["BUG-7"])
        self.assertEqual(planned["held"][0]["reason"],"FILE_SCOPE_OVERLAP")
        self.assertEqual(planned["snapshotDigest"],result["snapshotDigest"])
        self.assertFalse(planned["claimsComplete"]);self.assertNotIn("claims",planned)
        self.assertEqual(len(self.registry.request("alice",self.token,{"schemaVersion":1,"repository":self.protocol.REPO_ID,"repoSha":self.sha,"action":"list"})["claims"]),6)
        remote=self.protocol.remote
        def omitted(url,owner,secret,request,ca=None,**kw):
            value=remote(url,owner,secret,request,ca,**kw)
            if request["action"]=="snapshot-page" and request["pageIndex"]==1:value["claims"]=[]
            return value
        with patch.object(self.protocol,"remote",side_effect=omitted):
            incomplete=self.call("claims_status")
        self.assertEqual(incomplete["status"],"HOLD");self.assertFalse(incomplete["claimsComplete"])
        self.assertNotIn("claims",incomplete);self.assertNotIn("snapshotVerified",incomplete)

    def test_claims_plan_changed_after_internal_snapshot_and_owner_mismatch_hold(self):
        row=self.candidate();receipt=self.registry.request("alice",self.token,{"schemaVersion":1,"repository":self.protocol.REPO_ID,"repoSha":self.sha,"action":"acquire","candidate":row})
        self.assertEqual(receipt["status"],"ACQUIRED")
        proposal=dict(row,id="BUG-2",domain="optimization",writePaths=["src/Separate.cs"],writeMechanisms=["separate"])
        def changed(root,index,snapshot,verify_cache):
            self.assertEqual(len(snapshot["claims"]),1)
            self.assertEqual(self.registry.request("alice",self.token,{"schemaVersion":1,"repository":self.protocol.REPO_ID,"repoSha":self.sha,"action":"release","id":receipt["id"],"claimId":receipt["claimId"]})["status"],"RELEASED")
            return {proposal["id"]:{"ok":True,"exactSymbols":1,"knownDirectConsumerFiles":0}},{"mode":"fixture-complete"}
        with patch.object(self.protocol.plan,"evidence_for",side_effect=changed):
            result=self.call("claims_plan",candidates=[proposal],optimization_coordination_confirmed=True)
        self.assertEqual(result["reason"],"CLAIMS_SNAPSHOT_CHANGED_DURING_PLAN")
        self.assertEqual(result["proposed"],[]);self.assertEqual(result["dispatchCount"],0);self.assertFalse(result["claimsComplete"])
        with patch.object(self.protocol,"remote",side_effect=AssertionError("network forbidden")):
            result=self.call("claims_plan",candidates=[dict(proposal,owner="bob")],optimization_coordination_confirmed=True)
        self.assertEqual(result["reason"],"CLAIMS_PLAN_OWNER_MISMATCH")
        self.assertFalse(result["claimsComplete"]);self.assertEqual(result["proposed"],[])

    def test_claims_plan_registered_optimization_needs_explicit_external_coordination(self):
        independent=dict(self.candidate(),id="PERF-2.01",domain="optimization",writePaths=["src/Separate.cs"],writeMechanisms=["mine"])
        # Even an empty registry does not prove external work is absent.
        empty=self.call("claims_plan",candidates=[independent])
        self.assertEqual(empty["status"],"HOLD");self.assertEqual(empty["held"][0]["reason"],"EXTERNAL_OPTIMIZATION_OWNERSHIP_UNCONFIRMED")
        self.assertEqual(empty["optimizationCoordination"],"external-unknown")
        self.registry.authorized["bob"]=(self.other,frozenset({"functional","optimization"}))
        existing=dict(self.candidate("bob"),id="PERF-1.01",domain="optimization",writePaths=["src/Existing.cs"],writeMechanisms=["other"])
        receipt=self.registry.request("bob",self.other,{"schemaVersion":1,"repository":self.protocol.REPO_ID,"repoSha":self.sha,"action":"acquire","candidate":existing})
        self.assertEqual(receipt["status"],"ACQUIRED")
        default=self.call("claims_plan",candidates=[independent])
        self.assertEqual(default["held"][0]["reason"],"EXTERNAL_OPTIMIZATION_OWNERSHIP_UNCONFIRMED")
        unproved=self.call("claims_plan",candidates=[independent],optimization_coordination_confirmed=True)
        self.assertEqual(unproved["status"],"HOLD");self.assertEqual(unproved["proposed"],[])
        # Actual legacy CLI path, no new private policy can be supplied through
        # a raw source string or a fake coordinator authorization field.
        from datetime import datetime,timezone,timedelta
        now=datetime.now(timezone.utc);live=self.call("claims_status")
        raw={"schemaVersion":1,"repoSha":self.sha,"source":"central-verified-snapshot",
             "createdAt":now.isoformat(),"expiresAt":(now+timedelta(minutes=1)).isoformat(),
             "claimsComplete":True,"claims":live["claims"],"candidates":[independent],"optimizationState":"external-active"}
        cli=[sys.executable,"-B",str(bridge.DISPATCH/"plan.py"),"--repo",str(self.repo),"--index",str(self.index)]
        for spoof in (False,True):
            value=dict(raw,optimization_coordination_confirmed=True) if spoof else raw
            process=subprocess.run(cli,input=json.dumps(value).encode(),capture_output=True,timeout=30)
            result=json.loads(process.stdout);self.assertEqual(result["status"],"HOLD");self.assertEqual(result["proposed"],[])
            if spoof:self.assertEqual(result["reason"],"CENTRAL_OPTIMIZATION_POLICY_REQUIRES_AUTHENTICATED_MCP")
            else:self.assertEqual(result["held"][0]["reason"],"OPTIMIZATION_OWNED_BY_OTHER_AGENT")
        overlap=dict(independent,id="PERF-3.01",writePaths=["src/Existing.cs"])
        mechanism=dict(independent,id="PERF-4.01",writePaths=["src/Third.cs"],readMechanisms=["other"])
        missing=dict(independent,id="PERF-5.01",writePaths=["src/Fourth.cs"],writeMechanisms=[])
        # Real TLS snapshot and conflict selector; synthetic positive graph/card
        # proof only. The actual canonical proof remains required in production.
        def evidence(root,index,snapshot,verify_cache):
            self.assertTrue(verify_cache);self.assertEqual(snapshot["_centralOptimizationPolicy"],"registered-exact")
            self.assertEqual(len(snapshot["claims"]),1)
            return {r["id"]:{"ok":True,"exactSymbols":1,"knownDirectConsumerFiles":0} for r in snapshot["candidates"]},{"mode":"fixture-complete"}
        with patch.object(self.protocol.plan,"evidence_for",side_effect=evidence):
            result=self.call("claims_plan",candidates=[independent,overlap,mechanism,missing],optimization_coordination_confirmed=True)
        self.assertEqual(result["status"],"PROPOSALS_ONLY");self.assertEqual(result["dispatchCount"],0)
        self.assertEqual([r["id"] for r in result["proposed"]],[independent["id"]])
        self.assertEqual([r["reason"] for r in result["held"]],["FILE_SCOPE_OVERLAP","SHARED_MECHANISM_OVERLAP","OPTIMIZATION_SHARED_SCOPE_UNKNOWN"])
        self.assertEqual(result["optimizationCoordination"],"registered-exact")
        self.assertFalse(result["claimsComplete"]);self.assertEqual(len(self.call("claims_status")["claims"]),1)
        # Explicit coordination is not sufficient when the authenticated snapshot
        # is partial; no plan/evidence execution is allowed.
        remote=self.protocol.remote
        def omitted(url,owner,secret,request,ca=None,**kw):
            value=remote(url,owner,secret,request,ca,**kw)
            if request["action"]=="snapshot-page":value["claims"]=[]
            return value
        with patch.object(self.protocol,"remote",side_effect=omitted),patch.object(self.protocol.plan,"evidence_for",side_effect=AssertionError("no graph with incomplete claims")):
            bad=self.call("claims_plan",candidates=[independent],optimization_coordination_confirmed=True)
        self.assertEqual(bad["status"],"HOLD");self.assertEqual(bad["proposed"],[]);self.assertFalse(bad["claimsComplete"])

    def test_real_cli_status_and_private_file_acl(self):
        server=Path(__file__).with_name("server.py")
        proc=subprocess.run([sys.executable,"-B",str(server),"--repo",str(self.repo),"--index",str(self.index),
            "--claims-config",str(self.config),"query","claims_status",json.dumps({"repo_sha":self.sha})],
            capture_output=True,timeout=30)
        self.assertEqual(proc.returncode,0); result=json.loads(proc.stdout)
        self.assertEqual(result["status"],"CLAIMS_COMPLETE");self.assertEqual(result["claims"],[])
        self.assertNotIn(self.token,proc.stdout.decode());self.assertNotIn(self.token,proc.stderr.decode())
        # Real enrollment created the ACL; widening one file invalidates access.
        import os
        auth=self.folder/"auth.json"
        if os.name=="nt":
            subprocess.run(["icacls",str(auth),"/grant","*S-1-1-0:R"],capture_output=True,check=True,timeout=15)
        else: auth.chmod(0o644)
        with patch.object(self.protocol,"remote",side_effect=AssertionError("network forbidden")):
            self.assertEqual(self.call("claims_status")["status"],"HOLD")


if __name__=="__main__":
    unittest.main()
