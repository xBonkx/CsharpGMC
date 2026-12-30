"""Synthetic TLS localhost and real private client ACL; no actual LAN claims."""
import json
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
from server import execute, tools, BATCH_TOOLS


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
