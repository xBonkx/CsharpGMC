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
from unittest.mock import patch

import claims as c


def synthetic_v2_adopt(registry):
    """Only temp-test registries; use actual atomic schema/receipt primitive."""
    from contextlib import closing
    with closing(registry.connect()) as db:
        db.execute("BEGIN IMMEDIATE")
        before=registry._registry_rows(db)
        witness={"repository":c.REPO_ID,"repoSha":registry.sha,"registryVersion":1,
                 "registryIdentityDigest":c.registry_identity_digest(registry.db),
                 "registryRowsDigest":c.raw_scope_digest(before),"grantsDigest":"a"*64,"runtimeSha":registry.sha}
        review={"authorizationId":"Sentinel_synthetic_registry_adoption","configDigest":"b"*64,"listenerWitness":witness}
        receipt=c.install_registry_adoption(registry,db,review,before)
        db.commit()
        return receipt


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
    def direct_attempt_fields(self,parent=None):
        import base64,hashlib
        tree=self.git("rev-parse","HEAD^{tree}");base=parent or self.sha
        raw=(f"tree {tree}\nparent {base}\nauthor QA <qa@example.invalid> 1 +0000\ncommitter QA <qa@example.invalid> 1 +0000\n\nsynthetic exact direct candidate\n").encode("ascii")
        return {"candidateSha":hashlib.sha1(b"commit "+str(len(raw)).encode()+b"\0"+raw).hexdigest(),"candidateCommit":base64.b64encode(raw).decode("ascii")}

    def request(self,owner,action,**payload):
        if action=="close-reserve":payload.setdefault("recoveryProtocol",c.CLOSE_RECOVERY_PROTOCOL)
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
    def group_fixture(self):
        self.auth=c.grants({"owners":{k:{"token":v,"domains":["functional","acceptance"]}
                                     for k,v in self.tokens.items()}})
        self.registry.authorized=self.auth
        self.registry.experimental_groups=True
        self.registry.group_verify=self.group_proof
        return [self.candidate(f"A10{i:02}","alice","docs/S1_ACCEPTANCE.md",domain="acceptance",
                               readPaths=[f"src/G{i}.cs"],readSymbols=[f"Demo:M:Demo.G{i}"]) for i in (4,5)]

    @staticmethod
    def group_proof(root,index,sha,candidates):
        # Synthetic independent proof fixtures ONLY. Production default
        # canonical_group always invokes exact Git card and verified graph.
        return [c.group_member_proof(row,{"ok":True,"checkboxStates":["unchecked"],
                    "sourceRecord":{"file":"docs/S1_ACCEPT_A1000.md"},
                    "acceptanceLocator":{"id":row["id"],"indexFile":"docs/S1_ACCEPTANCE.md","indexLine":1,
                      "anchor":"s01-accept-"+row["id"].lower(),"anchorLine":1,"lastLine":3,"checklistCount":1,
                      "criterionBlockSha256":c.value_digest(row["id"])}}) for row in candidates]

    def group_request(self,owner,action,**payload):
        return c.remote(self.endpoint,owner,self.tokens[owner],c.group_request(self.sha,action,**payload))

    def group_snapshot(self,owner="alice"):
        return c.complete_group_snapshot(self.repo,self.sha,owner,
                lambda request,timeout:c.remote(self.endpoint,owner,self.tokens[owner],request,timeout=timeout))

    def test_group_discriminator_legacy_hold_exact_snapshot_and_cancel(self):
        from contextlib import closing
        members=self.group_fixture()
        ordinary=self.request("bob","acquire",candidate=self.candidate("BUG-1","bob","src/A.cs"))
        self.assertEqual(ordinary["status"],"ACQUIRED")
        self.registry.experimental_groups=False
        self.assertEqual(self.group_request("alice","group-acquire",candidates=members)["reason"],"GROUP_ACQUIRE_EXPERIMENT_ONLY")
        self.registry.experimental_groups=True
        group=self.group_request("alice","group-acquire",candidates=members)
        self.assertEqual(group["status"],"GROUP_ACQUIRED",group)
        self.assertEqual(group["memberIds"],["A1004","A1005"])
        # Legacy procedures, even exact ordinary release, must not act on a
        # partial picture. The group's row is deliberately not a legal v1 scope.
        for reply in (self.request("bob","list"),self.request("bob","snapshot"),
                      self.request("bob","acquire",candidate=self.candidate("BUG-2","bob","src/N.cs")),
                      self.release(ordinary)):
            self.assertEqual(reply["reason"],"GROUP_PROTOCOL_REQUIRED",reply)
        header,units=self.group_snapshot("bob")
        self.assertEqual((header["reservationCount"],header["taskCount"]),(2,3))
        unit=next(u for u in units if u["kind"]==c.GROUP_KIND)
        self.assertEqual(unit["unionScope"]["writePaths"],["docs/S1_ACCEPTANCE.md"])
        self.assertEqual(c.group_receipt(unit),group)
        with self.assertRaises(c.plan.Refusal): c.plan.scope(self.repo,unit,claim=True)
        cancel={k:group[k] for k in ("groupClaimId","memberIds","receiptDigest")}
        for owner,payload in (("bob",cancel),("alice",dict(cancel,receiptDigest="0"*64)),
                              ("alice",dict(cancel,memberIds=["A1004","A1006"])),
                              ("alice",dict(cancel,groupClaimId="0"*32))):
            self.assertEqual(self.group_request(owner,"group-cancel",**payload)["status"],"HOLD")
        wrong=c.remote(self.endpoint,"alice",self.tokens["alice"],c.group_request("0"*40,"group-cancel",**cancel))
        self.assertEqual(wrong["status"],"HOLD")
        # A restarted default listener can read and cancel the existing
        # reservation but cannot acquire another experimental group.
        self.server.claims=c.Claims(self.repo,self.sha,self.db,self.index,self.auth,verify=lambda *_:True)
        self.assertEqual(self.group_snapshot()[1],units)
        self.assertEqual(self.group_request("alice","group-acquire",candidates=members)["reason"],"GROUP_ACQUIRE_EXPERIMENT_ONLY")
        self.assertEqual(self.group_request("alice","group-cancel",**cancel)["status"],"GROUP_CANCELLED_NOT_ACCEPTED")
        self.assertEqual(self.group_request("alice","group-cancel",**cancel)["status"],"HOLD")
        self.assertEqual(self.request("bob","list")["claims"][0]["claimId"],ordinary["claimId"])
        with closing(self.registry.connect()) as db:
            self.assertEqual(db.execute("SELECT claim_id FROM claims").fetchall(),[(ordinary["claimId"],)])
            receipt=db.execute("SELECT receipt FROM group_acquire_receipts").fetchone()[0]
            terminal=db.execute("SELECT receipt FROM group_cancel_receipts").fetchone()[0]
            self.assertEqual(json.loads(receipt),group)
            self.assertEqual(json.loads(terminal)["status"],"GROUP_CANCELLED_NOT_ACCEPTED")
            for table,stored in (("group_acquire_receipts",receipt),("group_cancel_receipts",terminal)):
                for stmt,params in ((f"DELETE FROM {table}",()),(f"UPDATE {table} SET receipt='{{}}'",()),
                                    (f"INSERT OR REPLACE INTO {table} VALUES (?,?)",(group["groupClaimId"],"{}"))):
                    with self.assertRaises(c.sqlite3.IntegrityError): db.execute(stmt,params)
                self.assertEqual(db.execute(f"SELECT receipt FROM {table}").fetchone()[0],stored)

    def test_group_conflict_two_coordinators_and_reproof_under_lock(self):
        members=self.group_fixture()
        # The second proof for a winner occurs under the transaction. Let
        # both competing HTTP threads finish their preflight together.
        barrier=threading.Barrier(2);local=threading.local()
        def gate(root,index,sha,candidates):
            if not getattr(local,"seen",False):
                local.seen=True;barrier.wait(10)
            return self.group_proof(root,index,sha,candidates)
        self.registry.group_verify=gate
        rival=[dict(row,id=f"A200{i}",owner="bob") for i,row in enumerate(members)]
        with ThreadPoolExecutor(max_workers=2) as pool:
            jobs=[pool.submit(self.group_request,owner,"group-acquire",candidates=rows)
                  for owner,rows in (("alice",members),("bob",rival))]
            results=[j.result(timeout=30) for j in jobs]
        self.assertEqual(sorted(r["status"] for r in results),["GROUP_ACQUIRED","HOLD"],results)
        denied=next(r for r in results if r["status"]=="HOLD")
        self.assertEqual(denied["reason"],"FILE_SCOPE_OVERLAP")
        winner=next(r for r in results if r["status"]=="GROUP_ACQUIRED")
        self.assertEqual(self.group_snapshot()[0]["taskCount"],2)
        cancel={k:winner[k] for k in ("groupClaimId","memberIds","receiptDigest")}
        self.assertEqual(self.group_request(winner["owner"],"group-cancel",**cancel)["status"],"GROUP_CANCELLED_NOT_ACCEPTED")
        calls=[]
        def changed(root,index,sha,candidates):
            calls.append(1)
            proof=self.group_proof(root,index,sha,candidates)
            if len(calls)==2:proof[-1]["proofDigest"]="0"*64
            return proof
        self.registry.group_verify=changed
        self.assertEqual(self.group_request("alice","group-acquire",candidates=members)["reason"],"GROUP_PROOF_CHANGED_DURING_ACQUIRE")
        self.assertEqual(len(calls),2);self.assertEqual(self.group_snapshot()[1],[])
        self.registry.group_verify=self.group_proof
        new=self.group_request("alice","group-acquire",candidates=members)
        self.assertEqual(new["status"],"GROUP_ACQUIRED");self.assertNotEqual(new["groupClaimId"],winner["groupClaimId"])

    def test_group_failure_and_capacity_never_partial(self):
        from contextlib import closing
        rows=self.group_fixture();a,b=rows
        for bad in ([a], [a,dict(b,id=a["id"])], [a,dict(b,domain="functional")],
                    [a,dict(b,owner="bob")],[a,dict(b,authorization="required")],
                    [a,dict(b,dependencies=[a["id"]])]):
            self.assertEqual(self.group_request("alice","group-acquire",candidates=bad)["status"],"HOLD")
        def bad_last(*args):
            proof=self.group_proof(*args)
            proof[-1]["locator"]["id"]="A9999"
            return proof
        self.registry.group_verify=bad_last
        self.assertEqual(self.group_request("alice","group-acquire",candidates=rows)["status"],"HOLD")
        self.assertEqual(self.group_snapshot()[1],[])
        self.registry.group_verify=self.group_proof
        ordinary=self.request("bob","acquire",candidate=self.candidate("A1005.1","bob","src/Unrelated.cs"))
        self.assertEqual(ordinary["status"],"ACQUIRED")
        denied=self.group_request("alice","group-acquire",candidates=rows)
        self.assertEqual(denied["reason"],"SAME_OR_PARENT_CHILD_TASK",denied)
        self.assertEqual(self.release(ordinary)["status"],"RELEASED")
        # Only synthetic temp-registry rows: 23 ordinary claims + 2 group
        # members cannot fit the original 24 logical-task cap.
        with closing(self.registry.connect()) as db:
            for i in range(23):
                row=self.candidate(f"BUG-{100+i}","bob",f"src/N{i}.cs")
                payload=json.dumps(dict(c.plan.scope(self.repo,row,claim=True),scopeConfirmed=True),separators=(",",":"))
                db.execute("INSERT INTO claims VALUES (?,?)",(f"{i+1:032x}",payload))
        denied=self.group_request("alice","group-acquire",candidates=rows)
        self.assertEqual(denied["reason"],"CLAIM_CAPACITY_REACHED")
        self.assertEqual(self.group_snapshot()[0]["taskCount"],23)

    def test_group_snapshot_mutation_reordering_and_receipt_absence_hold(self):
        from contextlib import closing
        rows=self.group_fixture()
        self.assertEqual(self.request("bob","acquire",candidate=self.candidate("BUG-1","bob","src/A.cs"))["status"],"ACQUIRED")
        result=self.group_request("alice","group-acquire",candidates=rows)
        self.assertEqual(result["status"],"GROUP_ACQUIRED",result)
        header,units=self.group_snapshot()
        def changed(kind):
            def fetch(req,timeout):
                current=c.remote(self.endpoint,"alice",self.tokens["alice"],req,timeout=timeout)
                if req["action"]=="group-snapshot-page":
                    if kind=="missing":return dict(current,reservation={})
                    if kind=="reordered":return dict(current,reservation=units[1-req["pageIndex"]])
                    if kind=="digest":return dict(current,snapshotDigest="0"*64)
                    if kind=="member" and current["reservation"]["kind"]==c.GROUP_KIND:
                        unit=current["reservation"]
                        return dict(current,reservation=dict(unit,members=unit["members"][:-1]))
                return current
            return fetch
        for kind in ("missing","reordered","digest","member"):
            with self.assertRaises(c.plan.Refusal):c.complete_group_snapshot(self.repo,self.sha,"alice",changed(kind))
        self.assertEqual(self.group_snapshot()[0],header)
        # A corrupt or lost active marker must not silently turn the
        # remaining ordinary row into a complete v1 or v2 snapshot.
        with closing(self.registry.connect()) as db:
            db.execute("DELETE FROM claims WHERE claim_id=?",(result["groupClaimId"],))
        self.assertEqual(self.request("alice","list")["reason"],"GROUP_DURABLE_RECEIPT_UNVERIFIED")
        self.assertEqual(self.group_request("alice","group-snapshot")["reason"],"GROUP_DURABLE_RECEIPT_UNVERIFIED")

    def test_group_blocks_legacy_pairing_and_host_invalidation_and_preserves_receipts(self):
        import pairing
        from contextlib import closing
        approval,_,kept=self.host_release_fixture()
        members=self.group_fixture()
        # A committed acquire response may be lost. Reconcile entire v2
        # snapshot before acting, and do not replay the acquisition.
        self.registry.request("alice",self.tokens["alice"],c.group_request(self.sha,"group-acquire",candidates=members))
        header,units=self.group_snapshot()
        self.assertEqual(header["taskCount"],7)
        unit=next(u for u in units if u["kind"]==c.GROUP_KIND)
        group=c.group_receipt(unit)
        with closing(self.registry.connect()) as db:before=self.registry._registry_rows(db)
        with self.assertRaisesRegex(c.plan.Refusal,"GROUP_PROTOCOL_REQUIRED"):
            pairing.pair_status(self.registry,"alice")
        with patch.object(self.registry,"index_verify",return_value=True),self.assertRaisesRegex(c.plan.Refusal,"GROUP_PROTOCOL_REQUIRED"):
            self.registry.host_release_approved(approval)
        with closing(self.registry.connect()) as db:self.assertEqual(self.registry._registry_rows(db),before)
        denied=self.group_request("alice","group-acquire",candidates=members)
        self.assertEqual(denied["reason"],"SAME_OR_PARENT_CHILD_TASK",denied)
        cancel={k:group[k] for k in ("groupClaimId","memberIds","receiptDigest")}
        self.assertEqual(self.group_request("alice","group-cancel",**cancel)["status"],"GROUP_CANCELLED_NOT_ACCEPTED")
        self.assertIn(kept["claimId"],[r["claimId"] for r in self.request("alice","list")["claims"]])

    def test_group_canonical_shared_strict_member_evidence_is_required(self):
        rows=self.group_fixture();candidates,_=c.group_candidates(self.repo,rows)
        artifacts={}
        for candidate in candidates:
            member=self.group_proof(self.repo,self.index,self.sha,[candidate])[0]
            artifacts[candidate["id"]]={"ok":True,"checkboxStates":["unchecked"],
                    "acceptanceLocator":member["locator"],"sourceRecord":{"file":member["detailFile"]}}
        with patch.object(c.plan,"evidence_for",return_value=(artifacts,{})) as evidence:
            proof=c.canonical_group(self.repo,self.index,self.sha,candidates)
            self.assertEqual([m["candidate"]["id"] for m in proof],["A1004","A1005"])
            self.assertTrue(evidence.call_args.kwargs["verify_cache"])
            self.assertTrue(evidence.call_args.kwargs["exact_acceptance_group"])
        with patch.object(c.plan,"evidence_for",return_value=({},{})),self.assertRaisesRegex(c.plan.Refusal,"ACCEPTANCE_GROUP_MEMBER_PROOF_INCOMPLETE"):
            c.canonical_group(self.repo,self.index,self.sha,candidates)

    def test_group_path_mutation_during_locked_proof_and_before_insert_holds(self):
        from contextlib import closing
        members=self.group_fixture()
        changed=self.repo/"docs"/"S1_ACCEPTANCE.md"
        self.assertFalse(changed.exists())
        calls=[]
        def mutate_on_reproof(*args):
            calls.append(1)
            proof=self.group_proof(*args)
            if len(calls)==2: changed.mkdir(parents=True)
            return proof
        self.registry.group_verify=mutate_on_reproof
        reply=self.group_request("alice","group-acquire",candidates=members)
        self.assertEqual(reply["reason"],"NOT_EXACT_REPOSITORY_FILE",reply)
        self.assertEqual(len(calls),2)
        self.assertEqual(self.group_snapshot()[1],[])
        changed.rmdir()
        # Even after the valid payload and receipt are constructed, changing
        # an exact prospective file into a directory must not reach INSERT.
        self.registry.group_verify=self.group_proof
        actual=c.verify_group_unit
        def mutate_after_check(*args):
            unit=actual(*args)
            changed.mkdir()
            return unit
        with patch.object(c,"verify_group_unit",side_effect=mutate_after_check):
            reply=self.group_request("alice","group-acquire",candidates=members)
        self.assertEqual(reply["reason"],"NOT_EXACT_REPOSITORY_FILE",reply)
        self.assertEqual(self.group_snapshot()[1],[])
        with closing(self.registry.connect()) as db:
            if c.group_receipt_schema(db):
                self.assertEqual(db.execute("SELECT COUNT(*) FROM group_acquire_receipts").fetchone(),(0,))

    def test_group_active_registry_conflict_keeps_group_specific_hold(self):
        from contextlib import closing
        members=self.group_fixture()
        self.assertEqual(self.group_request("alice","group-acquire",candidates=members)["status"],"GROUP_ACQUIRED")
        # Corrupt synthetic SQLite with an overlapping v1 row; unlike an
        # entirely ordinary registry this must keep the group-specific reason.
        row=self.candidate("BUG-1","bob","docs/S1_ACCEPTANCE.md")
        payload=json.dumps(dict(c.plan.scope(self.repo,row,claim=True),scopeConfirmed=True),separators=(",",":"))
        with closing(self.registry.connect()) as db:
            db.execute("INSERT INTO claims VALUES (?,?)",("0"*32,payload))
            before=self.registry._registry_rows(db)
        self.assertEqual(self.group_request("alice","group-snapshot")["reason"],"GROUP_SNAPSHOT_CONFLICT_OR_CAPACITY")
        with closing(self.registry.connect()) as db:self.assertEqual(self.registry._registry_rows(db),before)

    def host_release_fixture(self):
        import sqlite3
        from contextlib import closing
        held=[]
        for i in range(4):
            candidate=self.candidate(f"BUG-{i+10}","bob",f"src/B{i}.cs")
            result=self.registry.request("bob",self.tokens["bob"],{"schemaVersion":1,"repository":c.REPO_ID,
                "repoSha":self.sha,"action":"acquire","candidate":candidate})
            self.assertEqual(result["status"],"ACQUIRED");held.append({"id":result["id"],"claimId":result["claimId"]})
        kept=self.registry.request("alice",self.tokens["alice"],{"schemaVersion":1,"repository":c.REPO_ID,
            "repoSha":self.sha,"action":"acquire","candidate":self.candidate("BUG-99","alice","src/Keep.cs")})
        self.assertEqual(kept["status"],"ACQUIRED")
        with closing(sqlite3.connect(self.db)) as db:raw=tuple(db.execute("SELECT claim_id,payload FROM claims ORDER BY claim_id"))
        owner_ids={x["claimId"] for x in held}
        owner_raw=tuple(x for x in raw if x[0] in owner_ids)
        approval={"schemaVersion":1,"authorizationId":"Sentinel_fixture_owner_release","authorizationKind":"owner_authorized_invalidation",
                  "approvedRepoSha":self.sha,"repoSha":self.sha,"sourceOwner":"bob","sourceOwnerFreezeVerified":False,
                  "allOwnerClaims":True,"expectedOwnerRowsSha256":c.raw_scope_digest(owner_raw),
                  "expectedRegistryRowsSha256":c.raw_scope_digest(raw),"claims":held}
        return approval,raw,kept

    def test_host_approved_exact_four_release_preserves_other_and_immutable_receipt(self):
        import sqlite3,copy
        from contextlib import closing
        approval,raw,kept=self.host_release_fixture()
        public=self.registry.request("bob",self.tokens["bob"],{"schemaVersion":1,"repository":c.REPO_ID,
            "repoSha":self.sha,"action":"host-release-approved","approval":approval})
        self.assertEqual(public["status"],"HOLD")
        for field,value in (("repoSha","0"*40),("sourceOwner","alice"),("sourceOwnerFreezeVerified",True),
                            ("allOwnerClaims",False),("expectedOwnerRowsSha256","f"*64),("expectedRegistryRowsSha256","e"*64),
                            ("claims",approval["claims"][:3]),("claims",approval["claims"]+[approval["claims"][0]]),
                            ("claims",approval["claims"][:3]+[{"id":kept["id"],"claimId":kept["claimId"]}])):
            with self.subTest(field=field):
                bad=copy.deepcopy(approval);bad[field]=value
                with patch.object(self.registry,"index_verify",return_value=True),self.assertRaises(c.plan.Refusal):
                    self.registry.host_release_approved(bad)
                with closing(sqlite3.connect(self.db)) as db:
                    self.assertEqual(tuple(db.execute("SELECT claim_id,payload FROM claims ORDER BY claim_id")),raw)
        with patch.object(self.registry,"index_verify",return_value=False),self.assertRaises(c.plan.Refusal):
            self.registry.host_release_approved(approval)
        with patch.object(self.registry,"index_verify",return_value=True):
            result=self.registry.host_release_approved(approval)
            self.assertEqual(result["status"],"HOST_APPROVED_OWNER_CLAIMS_RELEASED")
            self.assertEqual(result["releasedCount"],4);self.assertEqual(result["remainingClaimCount"],1)
            self.assertTrue(result["unrelatedRowsPreserved"]);self.assertFalse(result["sourceOwnerFreezeVerified"])
            self.assertEqual({x["claimId"] for x in result["released"]},{x["claimId"] for x in approval["claims"]})
            with self.assertRaisesRegex(c.plan.Refusal,"HOST_RELEASE_APPROVAL_ALREADY_CONSUMED"):
                self.registry.host_release_approved(approval)
        with closing(sqlite3.connect(self.db)) as db:
            remaining=tuple(db.execute("SELECT claim_id,payload FROM claims ORDER BY claim_id"))
            self.assertEqual(remaining,tuple(x for x in raw if x[0]==kept["claimId"]))
            self.assertEqual(c.raw_scope_digest(remaining),result["registryRowsSha256"])
            saved=db.execute("SELECT receipt FROM host_release_receipts WHERE authorization_id=?",(approval["authorizationId"],)).fetchone()[0]
            self.assertEqual(json.loads(saved),result)
            for sql,args in (("UPDATE host_release_receipts SET receipt='changed'",()),("DELETE FROM host_release_receipts",()),
                             ("INSERT OR REPLACE INTO host_release_receipts VALUES (?,?)",(approval["authorizationId"],"replace"))):
                with self.assertRaises(sqlite3.IntegrityError):db.execute(sql,args)
            self.assertEqual(db.execute("SELECT receipt FROM host_release_receipts").fetchone()[0],saved)

    def test_host_release_cli_exact_private_host_only(self):
        import os,sqlite3
        from contextlib import closing
        import pairing
        approval,raw,kept=self.host_release_fixture()
        approval_file=self.home/"approved-release.json"
        with os.fdopen(pairing.create_private_file(approval_file),"wb") as stream:
            stream.write(json.dumps(approval).encode("utf-8"))
        grants_file=self.home/"grants.json"
        grants_file.write_text(json.dumps({"owners":{k:{"token":v,"domains":["functional"]} for k,v in self.tokens.items()}}),encoding="utf-8")
        args=["host-release-approved","--repo",str(self.repo),"--sha",self.sha,"--db",str(self.db),
              "--index",str(self.index),"--grants",str(grants_file),"--approval-file",str(approval_file)]
        with self.assertRaises(SystemExit):c.main(args+["--endpoint",self.endpoint])
        with closing(sqlite3.connect(self.db)) as db:self.assertEqual(tuple(db.execute("SELECT claim_id,payload FROM claims ORDER BY claim_id")),raw)
        with patch.object(c,"verified_index_pin",return_value=True):self.assertEqual(c.main(args),0)
        with closing(sqlite3.connect(self.db)) as db:
            rows=tuple(db.execute("SELECT claim_id,payload FROM claims ORDER BY claim_id"))
            self.assertEqual(rows,tuple(x for x in raw if x[0]==kept["claimId"]))
            self.assertEqual(db.execute("SELECT COUNT(*) FROM host_release_receipts").fetchone()[0],1)

    def close_fixture(self):
        from host_watch import publication_locators,publication_block_digest
        self.stop(); self.registry.authorized=c.grants({"owners":{k:{"token":v,"domains":["functional","acceptance"]} for k,v in self.tokens.items()}})
        docs=self.repo/"docs";docs.mkdir(); ids=[str(i) for i in range(541,549)]
        index="".join(f'- <a id="s01-accept-{i}"></a>[\u2116{i}](S1_ACCEPT_500.md#s01-accept-{i})\n' for i in ids)
        detail="".join(f'<a id="s01-accept-{i}"></a>\n\n- [ ] **\u2116{i} CODE READY** criterion {i}\n\n' for i in ids)
        for path,body in (("S1_ACCEPTANCE.md",index),("S1_ACCEPT_500.md",detail),("S1_ACCEPT_662.md",""),("S1_ACCEPT_A1000.md","")):
            (docs/path).write_text(body,encoding="utf-8")
        self.git("add",".");self.git("commit","-qm","literal acceptance fixture");self.sha=self.git("rev-parse","HEAD")
        # Fixture only: initialize a fresh temporary registry at the new exact commit.
        self.db=self.home/"acceptance-claims.sqlite";self.registry=c.Claims(self.repo,self.sha,self.db,self.index,self.registry.authorized,verify=lambda *_:True);self.registry.initialize()
        self.server=c.make_server(self.registry,port=0);self.thread=threading.Thread(target=self.server.serve_forever,daemon=True);self.thread.start();self.endpoint=f"http://127.0.0.1:{self.server.server_port}"
        # Exact synthetic published pin; these tests never contact GitHub.
        self.published_main=patch("host_watch.published_main",return_value=self.sha)
        self.remote_main=self.published_main.start();self.addCleanup(self.published_main.stop)
        text={f"docs/{p.name}":p.read_text(encoding="utf-8").splitlines() for p in docs.iterdir()};loc,_,_=publication_locators(text)
        def candidate(ident,owner):return self.candidate(ident,owner,"src/A.cs",domain="acceptance",writePaths=[],readPaths=["src/A.cs"],readSymbols=["Demo:M:Demo.A.Run"],readMechanisms=[c.plan.EVIDENCE_ONLY],writeMechanisms=["qa-route-"+ident])
        def member(receipt,evidence="a"*64):
            ident=receipt["id"];return {"id":ident,"claimId":receipt["claimId"],"criterionBlockSha256":publication_block_digest(loc[ident],text[loc[ident]["file"]]),"testedRepoSha":self.sha,"evidenceSha256":evidence}
        return ids,candidate,member

    def test_acceptance_evidence_two_owners_short_batch_and_foreign_writer(self):
        ids,candidate,member=self.close_fixture()
        a,b=self.race(candidate(ids[0],"alice"),candidate(ids[6],"bob")); self.assertEqual((a["status"],b["status"]),("ACQUIRED","ACQUIRED"))
        own=[a]+[self.request("alice","acquire",candidate=candidate(i,"alice")) for i in ids[1:6]]
        self.assertTrue(all(x["status"]=="ACQUIRED" for x in own),own)
        members=[member(x) for x in own]
        # Same native write key still conflicts even when both claims are W0.
        conflict=self.request("bob","acquire",candidate=dict(candidate(ids[7],"bob"),writeMechanisms=["qa-route-"+ids[0]]))
        self.assertEqual(conflict["reason"],"SHARED_MECHANISM_OVERLAP",conflict)
        # Legacy peer can publish now while six Alice evidence claims continue.
        legacy=self.request("bob","acquire",candidate=self.candidate(ids[7],"bob","docs/S1_ACCEPTANCE.md",domain="acceptance"))
        self.assertEqual(legacy["status"],"ACQUIRED",legacy)
        self.assertEqual(self.request("alice","close-reserve",members=members)["reason"],"FILE_SCOPE_OVERLAP")
        self.assertEqual(self.release(legacy)["status"],"RELEASED")
        self.assertEqual(self.request("bob","close-reserve",members=members)["reason"],"ACCEPTANCE_CLOSE_EXACT_OWNER_EVIDENCE_REQUIRED")
        invalid=[dict(members[0],criterionBlockSha256="b"*64)]+members[1:]
        self.assertEqual(self.request("alice","close-reserve",members=invalid)["reason"],"ACCEPTANCE_CLOSE_CRITERION_OR_BLOCK_CHANGED")
        historical=[dict(members[0],testedRepoSha=self.git("rev-parse","HEAD^"))]+members[1:]
        self.assertEqual(self.request("alice","close-reserve",members=historical)["status"],"HOLD")
        self.assertEqual(self.request("alice","close-reserve",members=members+members[:1])["reason"],"ACCEPTANCE_CLOSE_DUPLICATE_MEMBER")
        reserved=self.request("alice","close-reserve",members=members)
        self.assertEqual(reserved["status"],"ACCEPTANCE_CLOSE_RESERVED",reserved)
        self.assertEqual(set(reserved["writePaths"]),{"docs/S1_ACCEPT_500.md","docs/S1_ACCEPTANCE.md"})
        self.assertFalse(reserved["accepted"])
        peer=self.request("bob","acquire",candidate=candidate(ids[7],"bob"));self.assertEqual(peer["status"],"ACQUIRED",peer)
        snap=self.request("bob","list");self.assertEqual(snap["status"],"CLAIMS_COMPLETE");self.assertEqual(len(snap["claims"]),8)
        self.assertEqual(self.request("bob","close-reserve",members=[member(b),member(peer)])["reason"],"FILE_SCOPE_OVERLAP")
        self.assertEqual(self.request("bob","close-release",receipt=reserved)["reason"],"ACCEPTANCE_CLOSE_EXACT_RECEIPT_REQUIRED")
        undone=self.request("alice","close-unreserve",receipt=reserved);self.assertEqual(undone["status"],"ACCEPTANCE_CLOSE_UNRESERVED",undone)
        self.assertTrue(all(not row["writePaths"] for row in self.request("bob","list")["claims"]))
        reserved=self.request("alice","close-reserve",members=members);self.assertEqual(reserved["status"],"ACCEPTANCE_CLOSE_RESERVED",reserved)
        fields=self.direct_attempt_fields();attempted=self.request("alice","close-attempt",receipt=reserved,**fields);self.assertEqual(attempted["status"],"ACCEPTANCE_CLOSE_ATTEMPT_RECORDED",attempted)
        self.remote_main.return_value=fields["candidateSha"]
        released=self.request("alice","close-release",receipt=reserved);self.assertEqual((released["status"],released["releasedCount"]),("ACCEPTANCE_CLOSE_RELEASED",6))
        self.assertEqual({row["claimId"] for row in self.request("bob","list")["claims"]},{b["claimId"],peer["claimId"]})

    def test_acceptance_evidence_batch_shared_native_key_same_owner_only(self):
        from host_watch import publication_locators,publication_block_digest
        ids,candidate,member=self.close_fixture()
        text={f"docs/{p.name}":p.read_text(encoding="utf-8").splitlines() for p in (self.repo/"docs").iterdir()};loc,_,_=publication_locators(text)
        def proof(root,index,sha,candidates):
            out=[]
            for row in candidates:
                item=loc[row["id"]];locator={k:item[k] for k in ("id","indexLine","anchor","anchorLine","lastLine")}
                locator.update(indexFile="docs/S1_ACCEPTANCE.md",checklistCount=len(item["checks"]),criterionBlockSha256=publication_block_digest(item,text[item["file"]]))
                out.append(c.group_member_proof(row,{"ok":True,"checkboxStates":["unchecked"],"sourceRecord":{"file":item["file"]},"acceptanceLocator":locator}))
            return out
        self.registry.group_verify=proof  # exact synthetic literal; fixture has no real Roslyn engine
        key="qa-native-shared-owner-1"
        own=[dict(candidate(i,"alice"),writeMechanisms=[key]) for i in ids[:3]]
        disjoint=self.request("bob","acquire",candidate=candidate(ids[6],"bob"));self.assertEqual(disjoint["status"],"ACQUIRED")
        foreign=self.request("bob","acquire",candidate=dict(candidate(ids[7],"bob"),writeMechanisms=[key]))
        self.assertEqual(foreign["status"],"ACQUIRED")
        rejected=self.request("alice","evidence-acquire-batch",candidates=own)
        self.assertEqual(rejected["reason"],"SHARED_MECHANISM_OVERLAP",rejected)
        self.assertEqual(len(self.request("bob","list")["claims"]),2)
        self.assertEqual(self.release(foreign)["status"],"RELEASED")
        acquired=self.request("alice","evidence-acquire-batch",candidates=own)
        self.assertEqual(acquired["status"],"EVIDENCE_BATCH_ACQUIRED",acquired)
        self.assertEqual(len(acquired["members"]),3); self.assertFalse(acquired["accepted"])
        snap=self.request("bob","list");self.assertEqual(snap["status"],"CLAIMS_COMPLETE")
        cohort=c.plan.EVIDENCE_BATCH_PREFIX+acquired["batchId"]
        self.assertEqual(sum(cohort in row["readMechanisms"] for row in snap["claims"]),3)
        # A separate ordinary acquisition cannot forge or reuse the marker,
        # even by the same owner. Another cohort is also an outside conflict.
        forged=dict(candidate(ids[4],"alice"),readMechanisms=[c.plan.EVIDENCE_ONLY,cohort],writeMechanisms=[key])
        self.assertEqual(self.request("alice","acquire",candidate=forged)["reason"],"ACCEPTANCE_EVIDENCE_BATCH_RESERVATION_REQUIRED")
        self.assertEqual(self.request("alice","acquire",candidate=dict(candidate(ids[4],"alice"),writeMechanisms=[key]))["reason"],"SHARED_MECHANISM_OVERLAP")
        self.assertEqual(self.request("bob","acquire",candidate=dict(candidate(ids[7],"bob"),writeMechanisms=[key]))["reason"],"SHARED_MECHANISM_OVERLAP")
        self.assertEqual(self.request("alice","evidence-acquire-batch",candidates=[dict(candidate(i,"alice"),writeMechanisms=[key]) for i in ids[3:5]])["reason"],"SHARED_MECHANISM_OVERLAP")
        # Two ready IDs close together, third remains independently visible and
        # still protects the shared native scope. Peer unrelated work proceeds.
        reviewed=[dict(m,testedRepoSha=self.sha,evidenceSha256="d"*64) for m in acquired["members"][:2]]
        reserved=self.request("alice","close-reserve",members=reviewed);self.assertEqual(reserved["status"],"ACCEPTANCE_CLOSE_RESERVED",reserved)
        self.assertEqual(self.request("bob","list")["status"],"CLAIMS_COMPLETE")
        fields=self.direct_attempt_fields();attempted=self.request("alice","close-attempt",receipt=reserved,**fields);self.assertEqual(attempted["status"],"ACCEPTANCE_CLOSE_ATTEMPT_RECORDED",attempted)
        self.remote_main.return_value=fields["candidateSha"]
        released=self.request("alice","close-release",receipt=reserved);self.assertEqual((released["status"],released["releasedCount"]),("ACCEPTANCE_CLOSE_RELEASED",2))
        self.assertEqual({row["claimId"] for row in self.request("bob","list")["claims"]},{disjoint["claimId"],acquired["members"][2]["claimId"]})
        self.assertEqual(self.request("bob","acquire",candidate=dict(candidate(ids[7],"bob"),writeMechanisms=[key]))["reason"],"SHARED_MECHANISM_OVERLAP")
        tail=acquired["members"][2];self.assertEqual(self.request("alice","release",id=tail["id"],claimId=tail["claimId"])["status"],"RELEASED")
        self.assertEqual(self.request("bob","acquire",candidate=dict(candidate(ids[7],"bob"),writeMechanisms=[key]))["status"],"ACQUIRED")

    def test_acceptance_close_publish_one_checkout_exact_bytes_and_no_global_fence(self):
        import hashlib
        ids,candidate,member=self.close_fixture(); shared=self.home/"review.json";shared.write_text("reviewed exact synthetic evidence",encoding="utf-8")
        evidence=hashlib.sha256(shared.read_bytes()).hexdigest()
        own=[self.request("alice","acquire",candidate=candidate(i,"alice")) for i in ids[:6]]
        peer=self.request("bob","acquire",candidate=candidate(ids[6],"bob"));self.assertEqual(peer["status"],"ACQUIRED")
        members=[member(x,evidence) for x in own]; receipt=self.request("alice","close-reserve",members=members)
        self.assertEqual(receipt["status"],"ACCEPTANCE_CLOSE_RESERVED",receipt)
        client=self.home/"client";self.git("worktree","add","--detach",str(client),self.sha);published=[self.sha]
        def fetch(req,timeout):return c.remote(self.endpoint,"alice",self.tokens["alice"],req,timeout=timeout)
        raw={"receipt":receipt,"evidenceFiles":{m["id"]:str(shared) for m in members},"confirmed":True}
        stale=c.close_publish(client,self.sha,"alice",raw,fetch,published=lambda:"a"*40,push=lambda _:self.fail("stale push"))
        self.assertEqual((stale["reason"],stale["reservationDemoted"],stale["evidenceRetained"]),("ACCEPTANCE_CLOSE_PUBLISHED_BASE_CHANGED",True,True))
        self.assertEqual(self.git("rev-parse","HEAD"),self.sha)
        self.assertTrue(all(not row["writePaths"] for row in self.request("bob","list")["claims"]))
        receipt=self.request("alice","close-reserve",members=members);self.assertEqual(receipt["status"],"ACCEPTANCE_CLOSE_RESERVED",receipt)
        raw["receipt"]=receipt
        def push(new):
            published[0]=new;self.remote_main.return_value=new
        result=c.close_publish(client,self.sha,"alice",raw,fetch,published=lambda:published[0],push=push)
        self.assertEqual(result["status"],"ACCEPTANCE_CLOSE_PUBLISHED",result)
        self.assertEqual(result["closedIds"],ids[:6]);self.assertEqual(result["releasedCount"],6)
        self.assertEqual({row["claimId"] for row in self.request("bob","list")["claims"]},{peer["claimId"]})
        for i in ids[:6]:self.assertNotIn("s01-accept-"+i,(client/"docs/S1_ACCEPTANCE.md").read_text(encoding="utf-8"))
        for i in ids[6:]:self.assertIn("s01-accept-"+i,(client/"docs/S1_ACCEPTANCE.md").read_text(encoding="utf-8"))

    def test_acceptance_close_stale_reserve_and_registry_race_keep_foreign_evidence(self):
        ids,candidate,member=self.close_fixture()
        own=self.request("alice","acquire",candidate=candidate(ids[0],"alice"))
        peer=self.request("bob","acquire",candidate=candidate(ids[1],"bob"))
        self.assertEqual((own["status"],peer["status"]),("ACQUIRED","ACQUIRED"))
        before=self.request("alice","list")["claims"]
        self.remote_main.return_value="a"*40
        stale=self.request("bob","close-reserve",members=[member(peer)])
        self.assertEqual(stale["reason"],"ACCEPTANCE_CLOSE_PUBLISHED_BASE_CHANGED",stale)
        self.assertEqual(self.request("alice","list")["claims"],before)
        # Simulate another coordinator completing its publication/release during
        # the unlocked remote proof; even a stale observed SHA cannot promote.
        def race(_root):
            self.assertEqual(self.release(own)["status"],"RELEASED")
            return self.sha
        self.remote_main.side_effect=race
        refused=self.request("bob","close-reserve",members=[member(peer)])
        self.assertEqual(refused["reason"],"ACCEPTANCE_CLOSE_REGISTRY_CHANGED_BEFORE_PROMOTION",refused)
        self.assertEqual(self.request("alice","list")["claims"],[row for row in before if row["claimId"]==peer["claimId"]])
        self.remote_main.side_effect=None;self.remote_main.return_value=self.sha
        receipt=self.request("bob","close-reserve",members=[member(peer)])
        self.assertEqual(receipt["status"],"ACCEPTANCE_CLOSE_RESERVED",receipt)

    def test_acceptance_close_postcommit_stale_demotes_but_unknown_push_stays_reserved(self):
        import hashlib
        ids,candidate,member=self.close_fixture(); shared=self.home/"review.json";shared.write_text("reviewed exact synthetic evidence",encoding="utf-8")
        evidence=hashlib.sha256(shared.read_bytes()).hexdigest()
        own=self.request("alice","acquire",candidate=candidate(ids[0],"alice"))
        peer=self.request("bob","acquire",candidate=candidate(ids[1],"bob"))
        before=self.request("alice","list")["claims"];members=[member(own,evidence)]
        receipt=self.request("alice","close-reserve",members=members);self.assertEqual(receipt["status"],"ACCEPTANCE_CLOSE_RESERVED",receipt)
        client=self.home/"client";self.git("worktree","add","--detach",str(client),self.sha)
        def fetch(req,timeout):return c.remote(self.endpoint,"alice",self.tokens["alice"],req,timeout=timeout)
        raw={"receipt":receipt,"evidenceFiles":{own["id"]:str(shared)},"confirmed":True};heads=iter((self.sha,"a"*40))
        stale=c.close_publish(client,self.sha,"alice",raw,fetch,published=lambda:next(heads),push=lambda _:self.fail("stale push"))
        self.assertEqual((stale["reason"],stale["reservationDemoted"],stale["evidenceRetained"]),("ACCEPTANCE_CLOSE_PUBLISHED_BASE_CHANGED",True,True))
        self.assertEqual(subprocess.check_output(["git","-C",str(client),"rev-parse","HEAD"],text=True).strip(),stale["localCommit"])
        self.assertEqual(self.request("alice","list")["claims"],before)
        # New temp fixture operation only. No replay of the known stale local
        # commit; keep it intact and use another test checkout for unknown push.
        other=self.home/"unknown";self.git("worktree","add","--detach",str(other),self.sha)
        receipt=self.request("alice","close-reserve",members=members);self.assertEqual(receipt["status"],"ACCEPTANCE_CLOSE_RESERVED",receipt);raw["receipt"]=receipt
        def unknown(_):raise OSError("synthetic unknown push")
        result=c.close_publish(other,self.sha,"alice",raw,fetch,published=lambda:self.sha,push=unknown)
        self.assertEqual(result["reason"],"ACCEPTANCE_CLOSE_PUSH_OUTCOME_UNKNOWN_RECONCILE",result)
        after=self.request("alice","list")["claims"]
        self.assertEqual(next(row for row in after if row["claimId"]==peer["claimId"]),next(row for row in before if row["claimId"]==peer["claimId"]))
        self.assertEqual(next(row for row in after if row["claimId"]==own["claimId"])["writePaths"],receipt["writePaths"])

    def test_legacy_new_reserve_and_stock_publish_refuse_without_demotion(self):
        from contextlib import closing
        ids,candidate,member=self.close_fixture();own=self.request("alice","acquire",candidate=candidate(ids[0],"alice"))
        members=[member(own)]
        # Old client's exact request receives a clear upgrade HOLD, no new lock.
        request=c.snapshot_request(self.sha,"close-reserve",members=members)
        denied=c.remote(self.endpoint,"alice",self.tokens["alice"],request)
        self.assertEqual(denied["reason"],"ACCEPTANCE_CLOSE_RECOVERY_PROTOCOL_UPGRADE_REQUIRED",denied)
        # Model a genuine already-held pre-upgrade receipt only in this temp DB.
        with closing(self.registry.connect()) as db:
            db.execute("BEGIN IMMEDIATE");active=self.registry._active(db);rows=c.close_evidence_rows(active,"alice",members)
            receipt=c.close_receipt(self.sha,"alice",members,c.close_document_plan(self.repo,self.sha,members))
            payload=c.exact_json(c.close_promotion(self.repo,rows[0],receipt))
            self.assertEqual(db.execute("UPDATE claims SET payload=? WHERE claim_id=?",(payload,own["claimId"])).rowcount,1);db.commit()
        before=self.request("alice","list")["claims"]
        raw={"receipt":receipt,"evidenceFiles":{own["id"]:str(self.home/"nonexistent-legacy-proof")},"confirmed":True}
        with self.assertRaisesRegex(c.plan.Refusal,"ACCEPTANCE_CLOSE_LEGACY_RECEIPT_RECONCILE_REQUIRED"):
            c.close_publish(self.repo,self.sha,"alice",raw,lambda *_:self.fail("unexpected legacy mutation"),published=lambda:"a"*40,push=lambda _:self.fail("legacy push"))
        self.assertEqual(self.request("alice","list")["claims"],before)
        # Explicit owner-known cancellation is still supported for old receipts.
        self.assertEqual(self.request("alice","close-unreserve",receipt=receipt)["status"],"ACCEPTANCE_CLOSE_UNRESERVED")

    def test_durable_close_attempt_required_and_exact_stock_publish(self):
        import hashlib,sqlite3
        from contextlib import closing
        ids,candidate,member=self.close_fixture(); shared=self.home/"review-safe.json";shared.write_text("exact synthetic evidence",encoding="utf-8")
        evidence=hashlib.sha256(shared.read_bytes()).hexdigest()
        own=self.request("alice","acquire",candidate=candidate(ids[0],"alice"))
        peer=self.request("bob","acquire",candidate=candidate(ids[1],"bob"))
        initial=self.request("alice","list")["claims"];members=[member(own,evidence)]
        def reserve():return self.request("alice","close-reserve",members=members,recoveryProtocol=c.CLOSE_RECOVERY_PROTOCOL)
        receipt=reserve();self.assertEqual(receipt["status"],"ACCEPTANCE_CLOSE_RESERVED",receipt);self.assertIn(c.CLOSE_RECOVERY_NONCE,receipt)
        digest=receipt["receiptDigest"]
        with closing(sqlite3.connect(self.db)) as db:
            self.assertEqual(c.close_event(db,digest,"reserve")["receipt"],receipt)
            self.assertIsNone(c.close_event(db,digest,"attempt"))
            with self.assertRaises(sqlite3.IntegrityError):db.execute("UPDATE acceptance_close_events SET event='{}' WHERE receipt_digest=?",(digest,))
        self.assertEqual(self.request("alice","close-release",receipt=receipt)["reason"],"ACCEPTANCE_CLOSE_ATTEMPT_REQUIRED")
        self.assertEqual(self.release(own)["reason"],"ACCEPTANCE_CLOSE_USE_EXACT_TERMINAL")
        self.assertEqual(self.request("alice","close-unreserve",receipt=receipt)["status"],"ACCEPTANCE_CLOSE_UNRESERVED")
        self.assertEqual(self.request("alice","list")["claims"],initial)
        receipt=reserve();self.assertNotEqual(receipt["receiptDigest"],digest)
        client=self.home/"safe-client";self.git("worktree","add","--detach",str(client),self.sha);published=[self.sha]
        def fetch(req,timeout):return c.remote(self.endpoint,"alice",self.tokens["alice"],req,timeout=timeout)
        raw={"receipt":receipt,"evidenceFiles":{own["id"]:str(shared)},"confirmed":True}
        def push(target):
            with closing(sqlite3.connect(self.db)) as db:
                import base64
                raw_commit=subprocess.check_output(["git","-C",str(client),"cat-file","commit",target])
                proof=c.close_commit_proof(self.sha,target,base64.b64encode(raw_commit).decode("ascii"))
                self.assertEqual(c.close_event(db,receipt["receiptDigest"],"attempt"),{"receiptDigest":receipt["receiptDigest"],"repoSha":self.sha,**proof})
            published[0]=target;self.remote_main.return_value=target
        result=c.close_publish(client,self.sha,"alice",raw,fetch,published=lambda:published[0],push=push)
        self.assertEqual(result["status"],"ACCEPTANCE_CLOSE_PUBLISHED",result)
        self.assertEqual(self.request("bob","list")["claims"],[row for row in initial if row["claimId"]==peer["claimId"]])
        with closing(sqlite3.connect(self.db)) as db:self.assertEqual(c.close_event(db,receipt["receiptDigest"],"terminal")["status"],"ACCEPTANCE_CLOSE_RELEASED")

    def test_attempt_requires_exact_direct_commit_object_and_upgrade(self):
        from contextlib import closing
        import sqlite3
        ids,candidate,member=self.close_fixture();own=self.request("alice","acquire",candidate=candidate(ids[0],"alice"))
        receipt=self.request("alice","close-reserve",members=[member(own)],recoveryProtocol=c.CLOSE_RECOVERY_PROTOCOL)
        self.assertEqual(receipt["status"],"ACCEPTANCE_CLOSE_RESERVED",receipt);fields=self.direct_attempt_fields();digest=receipt["receiptDigest"]
        self.assertEqual(self.request("alice","close-attempt",receipt=receipt,candidateSha=fields["candidateSha"])["reason"],"ACCEPTANCE_CLOSE_ATTEMPT_PROOF_UPGRADE_REQUIRED")
        self.assertEqual(self.request("alice","close-attempt",receipt=receipt,**dict(fields,candidateCommit="not-base64"))["reason"],"ACCEPTANCE_CLOSE_COMMIT_PROOF_INVALID")
        self.assertEqual(self.request("alice","close-attempt",receipt=receipt,**dict(fields,candidateSha="a"*40))["reason"],"ACCEPTANCE_CLOSE_COMMIT_HASH_MISMATCH")
        self.assertEqual(self.request("alice","close-attempt",receipt=receipt,**self.direct_attempt_fields(parent="b"*40))["reason"],"ACCEPTANCE_CLOSE_DIRECT_COMMIT_REQUIRED")
        with closing(sqlite3.connect(self.db)) as db:self.assertIsNone(c.close_event(db,digest,"attempt"))
        proof=c.close_commit_proof(self.sha,fields["candidateSha"],fields["candidateCommit"])
        result=self.request("alice","close-attempt",receipt=receipt,**fields)
        self.assertEqual(result,c.close_attempt_receipt(self.sha,"alice",receipt,proof))
        with closing(sqlite3.connect(self.db)) as db:
            record=c.close_event(db,digest,"attempt");self.assertEqual(record,{"receiptDigest":digest,"repoSha":self.sha,**proof})
            self.assertNotIn("candidateCommit",record)

    def test_close_push_url_mismatch_or_multiple_refuses_before_write_or_attempt(self):
        import hashlib,sqlite3
        from contextlib import closing
        ids,candidate,member=self.close_fixture(); shared=self.home/"review-destination.json";shared.write_text("exact synthetic evidence",encoding="utf-8")
        own=self.request("alice","acquire",candidate=candidate(ids[0],"alice"))
        receipt=self.request("alice","close-reserve",members=[member(own,hashlib.sha256(shared.read_bytes()).hexdigest())],recoveryProtocol=c.CLOSE_RECOVERY_PROTOCOL)
        self.assertEqual(receipt["status"],"ACCEPTANCE_CLOSE_RESERVED",receipt)
        client=self.home/"url-client";self.git("worktree","add","--detach",str(client),self.sha)
        def fetch(req,timeout):return c.remote(self.endpoint,"alice",self.tokens["alice"],req,timeout=timeout)
        raw={"receipt":receipt,"evidenceFiles":{own["id"]:str(shared)},"confirmed":True}
        for urls in (("https://example.invalid/wrong.git",),("https://github.com/xBonkx/CsharpGMC.git","https://github.com/xBonkx/CsharpGMC.git")):
            for url in urls:self.git("config","--add","remote.origin.pushurl",url)
            with self.assertRaisesRegex(c.plan.Refusal,"ACCEPTANCE_CLOSE_PUSH_DESTINATION_UNVERIFIED"):
                c.close_publish(client,self.sha,"alice",raw,fetch,published=lambda:self.sha,push=lambda _:self.fail("unexpected push"))
            self.assertEqual(subprocess.check_output(["git","-C",str(client),"rev-parse","HEAD"],text=True).strip(),self.sha)
            self.assertEqual(subprocess.check_output(["git","-C",str(client),"status","--porcelain"],text=True),"")
            with closing(sqlite3.connect(self.db)) as db:self.assertIsNone(c.close_event(db,receipt["receiptDigest"],"attempt"))
            self.git("config","--unset-all","remote.origin.pushurl")
        self.assertEqual(self.request("alice","close-unreserve",receipt=receipt)["status"],"ACCEPTANCE_CLOSE_UNRESERVED")

    def test_durable_close_unknown_attempt_cannot_unreserve_or_replay(self):
        import hashlib,sqlite3
        from contextlib import closing
        ids,candidate,member=self.close_fixture(); shared=self.home/"review-unknown-safe.json";shared.write_text("exact synthetic evidence",encoding="utf-8")
        evidence=hashlib.sha256(shared.read_bytes()).hexdigest()
        own=self.request("alice","acquire",candidate=candidate(ids[0],"alice"));peer=self.request("bob","acquire",candidate=candidate(ids[1],"bob"))
        receipt=self.request("alice","close-reserve",members=[member(own,evidence)],recoveryProtocol=c.CLOSE_RECOVERY_PROTOCOL)
        self.assertEqual(receipt["status"],"ACCEPTANCE_CLOSE_RESERVED",receipt)
        client=self.home/"unknown-safe-client";self.git("worktree","add","--detach",str(client),self.sha)
        def fetch(req,timeout):return c.remote(self.endpoint,"alice",self.tokens["alice"],req,timeout=timeout)
        def unknown(_):raise OSError("synthetic unknown push")
        raw={"receipt":receipt,"evidenceFiles":{own["id"]:str(shared)},"confirmed":True}
        result=c.close_publish(client,self.sha,"alice",raw,fetch,published=lambda:self.sha,push=unknown)
        self.assertEqual(result["reason"],"ACCEPTANCE_CLOSE_PUSH_OUTCOME_UNKNOWN_RECONCILE",result)
        with closing(sqlite3.connect(self.db)) as db:
            attempt=c.close_event(db,receipt["receiptDigest"],"attempt");self.assertEqual(attempt["candidateSha"],result["localCommit"])
            self.assertIsNone(c.close_event(db,receipt["receiptDigest"],"terminal"))
        self.assertEqual(self.request("alice","close-unreserve",receipt=receipt)["reason"],"ACCEPTANCE_CLOSE_ATTEMPT_RECONCILE_REQUIRED")
        self.assertEqual(self.release(own)["reason"],"ACCEPTANCE_CLOSE_USE_EXACT_TERMINAL")
        self.assertEqual(self.request("alice","close-attempt",receipt=receipt,candidateSha=attempt["candidateSha"])["reason"],"ACCEPTANCE_CLOSE_ATTEMPT_RECONCILE_REQUIRED")
        self.assertEqual(self.request("alice","close-release",receipt=receipt)["reason"],"ACCEPTANCE_CLOSE_ATTEMPT_RECONCILE_REQUIRED")
        self.assertEqual(len(self.request("bob","list")["claims"]),2)

    def test_managed_read_only_two_actual_claims_and_writer_conflict(self):
        self.registry.authorized=c.grants({"owners":{k:{"token":v,"domains":["functional","acceptance"]}
                                                  for k,v in self.tokens.items()}})
        common=dict(domain="acceptance",writePaths=[],readPaths=["src/A.cs"],
                    readMechanisms=["managed-test-home-native-runtime","qa-testhome-193-doc13"],
                    readSymbols=["Demo:M:Demo.A.Run"])
        a=self.candidate("974","alice","src/A.cs",**common)
        b=self.candidate("980","bob","src/A.cs",**common)
        first,second=self.race(a,b)
        self.assertEqual((first["status"],second["status"]),("ACQUIRED","ACQUIRED"))
        state=self.request("alice","list")
        self.assertEqual(state["status"],"CLAIMS_COMPLETE")
        self.assertEqual({r["id"] for r in state["claims"]},{"974","980"})
        self.assertTrue(all(r["writePaths"]==[] and r["writeSymbols"]==[] and r["writeMechanisms"]==[] for r in state["claims"]))
        for writer,reason in (
            (self.candidate("BUG-1","alice","src/A.cs"),"FILE_SCOPE_OVERLAP"),
            (self.candidate("BUG-2","alice","src/B.cs",writeMechanisms=["managed-test-home-native-runtime"]),"SHARED_MECHANISM_OVERLAP"),
            (self.candidate("BUG-3","alice","src/B.cs",writeSymbols=["Demo:M:Demo.A.Run"]),"SHARED_SYMBOL_OVERLAP"),
            (dict(b,id="974"),"SAME_OR_PARENT_CHILD_TASK")):
            with self.subTest(id=writer["id"]):
                denied=self.request(writer["owner"],"acquire",candidate=writer)
                self.assertEqual((denied["status"],denied["reason"]),("HOLD",reason))
        self.assertEqual(self.release(first)["status"],"RELEASED")
        self.assertEqual(self.release(second)["status"],"RELEASED")
        self.assertEqual(self.request("alice","list")["claims"],[])

    def test_managed_read_only_rejects_empty_or_hidden_write_scope(self):
        self.registry.authorized=c.grants({"owners":{k:{"token":v,"domains":["functional","acceptance"]}
                                                  for k,v in self.tokens.items()}})
        good=self.candidate("974","alice","src/A.cs",domain="acceptance",writePaths=[],readPaths=["src/A.cs"],
            readMechanisms=["managed-test-home-native-runtime","qa-testhome-193-doc13"],readSymbols=["Demo:M:Demo.A.Run"])
        for bad in (dict(good,domain="functional"),dict(good,id="BUG-1"),
                    dict(good,writeMechanisms=["hidden-writer"]),dict(good,writeSymbols=["Demo:M:Demo.A.Run"]),
                    dict(good,readPaths=[]),dict(good,readPaths=["src/Missing.cs"]),dict(good,readSymbols=[]),
                    dict(good,readMechanisms=["managed-test-home-native-runtime"]),
                    dict(good,readMechanisms=["managed-test-home-native-runtime","qa-testhome-193-doc0"]),
                    dict(good,readMechanisms=["managed-test-home-native-runtime","qa-testhome-193-doc13","extra"]),
                    dict(good,readMechanisms=["managed-test-home-native-runtime","qa-testhome-193-doc9999999999999999999"])):
            with self.subTest(candidate=bad):
                self.assertEqual(self.request("alice","acquire",candidate=bad)["status"],"HOLD")
        self.assertEqual(self.request("alice","list")["claims"],[])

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
    def test_wide_exact_scope_roundtrip_atomic_late_file_and_program_conflicts(self):
        paths=[f"src/Wide{i:02}.cs" for i in range(20)]+["tests/GmcSmeta.App.Checks/Program.cs"]
        existing=paths[:13];ids=[f"X:M:Wide.F{i}" for i in range(len(existing))];lookup=dict(zip(ids,existing))
        for path in existing:(self.repo/path).touch()
        direct=["src/Caller.cs"]
        a=self.candidate("BUG-1","alice","src/A.cs",writePaths=paths,largeWriteScopeConfirmed=True,writeSymbols=ids,readPaths=direct)
        b=self.candidate("BUG-2","bob","src/B.cs")
        evidence=[]
        class Store:
            repo=self.repo
            def query(_,name,args):
                if name=="definition":return {"rows":[{"id":args["symbol"],"file":lookup[args["symbol"]]}],"truncated":False}
                return {"rows":[{"file":path} for path in direct],"total":len(direct),"indexed":True,"scope":"direct","truncated":False}
        def gate(root,index,sha,candidate):
            if candidate["id"]!="BUG-1":return True
            result=c.plan.semantic_scope(Store(),candidate);evidence.append(result);return result["ok"]
        self.registry.verify=gate
        absent=dict(a);absent.pop("largeWriteScopeConfirmed")
        for bad in (absent,dict(a,largeWriteScopeConfirmed=False),dict(a,largeWriteScopeConfirmed=1),
                    dict(a,writePaths=paths+[f"src/Extra{i}.cs" for i in range(12)]),dict(a,writePaths=paths[:-1]+[paths[0].upper()])):
            self.assertEqual(self.request("alice","acquire",candidate=bad)["status"],"HOLD")
        self.assertEqual(self.request("alice","list")["claims"],[])
        for bad,reason in ((dict(a,writeSymbols=ids[:-1]),"LARGE_WRITE_FILE_WITHOUT_SYMBOL_EVIDENCE"),
                           (dict(a,readPaths=[]),"DIRECT_IMPACT_OUTSIDE_CONFIRMED_SCOPE")):
            result=self.request("alice","acquire",candidate=bad)
            self.assertEqual(result["reason"],"CANONICAL_TASK_OR_SEMANTIC_SCOPE_NOT_VERIFIED")
            self.assertEqual(evidence[-1]["reason"],reason)
        receipt=self.request("alice","acquire",candidate=a);self.assertEqual(receipt["status"],"ACQUIRED")
        self.assertEqual(evidence[-1]["anchoredExistingWriteFiles"],existing)
        header,rows=c.complete_snapshot(self.repo,self.sha,"alice",self.snapshot_fetch)
        self.assertEqual(header["totalClaims"],1);self.assertEqual(rows[0]["writePaths"],paths);self.assertTrue(rows[0]["largeWriteScopeConfirmed"])
        self.assertEqual(rows,self.request("bob","list")["claims"])
        bad=dict(rows[0]);bad.pop("largeWriteScopeConfirmed")
        with self.assertRaises(c.plan.Refusal):c.verify_snapshot_claim(self.repo,self.sha,bad)
        for path in (paths[19],paths[20]):
            self.assertEqual(self.request("bob","acquire",candidate=dict(b,readPaths=[path]))["reason"],"FILE_SCOPE_OVERLAP")
        self.assertEqual(self.release(receipt)["status"],"RELEASED")
        # Synthetic graph gate only; actual HTTP server/transaction and late write/read conflict.
        race=self.race(a,dict(b,readPaths=[paths[-1]]));self.assertEqual(sorted(r["status"] for r in race),["ACQUIRED","HOLD"])
        self.assertEqual(next(r for r in race if r["status"]=="HOLD")["reason"],"FILE_SCOPE_OVERLAP")
        self.assertEqual(self.release(next(r for r in race if r["status"]=="ACQUIRED"))["status"],"RELEASED")
        disjoint=dict(b,writePaths=[f"src/Other{i}.cs" for i in range(21)],largeWriteScopeConfirmed=True)
        race=self.race(a,disjoint);self.assertEqual([r["status"] for r in race],["ACQUIRED","ACQUIRED"])
        _,rows=c.complete_snapshot(self.repo,self.sha,"alice",self.snapshot_fetch);self.assertEqual(len(rows),2)
        self.assertTrue(all(len(r["writePaths"])==21 and r["largeWriteScopeConfirmed"] is True for r in rows))
        for r in race:self.assertEqual(self.release(r)["status"],"RELEASED")
        normal=self.request("bob","acquire",candidate=b);self.assertEqual(normal["status"],"ACQUIRED")
        self.assertNotIn("largeWriteScopeConfirmed",self.request("alice","list")["claims"][0])

    def test_wide_read_r75_http_store_digest_tail_race_and_canonical_coverage(self):
        # Actual HTTP/SQLite transaction, synthetic exact semantic graph.
        sources=[f"src/WideR{i:02}.cs" for i in range(13)]
        writes=sources+[f"tests/T{i:02}.cs" for i in range(8)]
        declared=[f"src/OriginalR{i:02}.cs" for i in range(38)]
        added=[f"src/DirectR{i:02}.cs" for i in range(37)]
        reads=declared+added;direct=writes[:9]+declared[:4]+added
        for path in writes:
            f=self.repo/path;f.parent.mkdir(parents=True,exist_ok=True);f.touch()
        ids=[f"X:M:WideRead.F{i}" for i in range(13)];lookup=dict(zip(ids,sources))
        impacts={sid:(direct[:33],direct[28:39],direct[42:],direct[37:44])[i%4] for i,sid in enumerate(ids)}
        a=self.candidate("BUG-1","alice","src/A.cs",writePaths=writes,writeSymbols=ids,
                         readPaths=reads,largeWriteScopeConfirmed=True,largeReadScopeConfirmed=True)
        b=self.candidate("BUG-2","bob",reads[-1].upper())
        evidence=[]
        class Store:
            repo=self.repo
            def query(_,name,args):
                sid=args["symbol"]
                if name=="definition":return {"rows":[{"id":sid,"file":lookup[sid]}],"truncated":False}
                files=impacts[sid]
                return {"rows":[{"file":path} for path in files],"total":len(files),
                        "indexed":True,"scope":"direct","truncated":False}
        def gate(root,index,sha,candidate):
            if candidate["id"]!="BUG-1":return True
            result=c.plan.semantic_scope(Store(),candidate);evidence.append(result);return result["ok"]
        self.registry.verify=gate
        absent=dict(a);absent.pop("largeReadScopeConfirmed")
        for bad,reason in (
            (absent,"LARGE_READ_SCOPE_CONFIRMATION_REQUIRED"),
            (dict(a,largeReadScopeConfirmed=False),"LARGE_READ_SCOPE_CONFIRMATION_REQUIRED"),
            (dict(a,largeReadScopeConfirmed=1),"LARGE_READ_SCOPE_CONFIRMATION_REQUIRED"),
            (dict(a,readPaths=reads[:50]),"LARGE_READ_SCOPE_FLAG_ONLY_FOR_WIDE"),
            (dict(a,readPaths=reads+[f"src/ExtraR{i}.cs" for i in range(22)]),"LARGE_READ_SCOPE_BOUND"),
            (dict(a,readPaths=reads[:-1]+[reads[0].upper()]),"DUPLICATE_SCOPE_ENTRY"),
        ):
            self.assertEqual(self.request("alice","acquire",candidate=bad)["reason"],reason)
        self.assertEqual(evidence,[])
        omitted=self.request("alice","acquire",candidate=dict(a,readPaths=reads[:-1]))
        self.assertEqual(omitted["reason"],"CANONICAL_TASK_OR_SEMANTIC_SCOPE_NOT_VERIFIED")
        self.assertEqual(evidence[-1]["reason"],"DIRECT_IMPACT_OUTSIDE_CONFIRMED_SCOPE")
        self.assertEqual(self.request("alice","list")["claims"],[])
        receipt=self.request("alice","acquire",candidate=a);self.assertEqual(receipt["status"],"ACQUIRED")
        self.assertEqual(evidence[-1]["knownDirectConsumerFiles"],50)
        self.assertEqual(evidence[-1]["readPathCount"],75)
        header,rows=c.complete_snapshot(self.repo,self.sha,"alice",self.snapshot_fetch)
        self.assertEqual(header["totalClaims"],1)
        self.assertEqual(rows[0]["readPaths"],reads);self.assertTrue(rows[0]["largeReadScopeConfirmed"])
        self.assertEqual(rows,self.request("bob","list")["claims"])
        bad=dict(rows[0]);bad.pop("largeReadScopeConfirmed")
        with self.assertRaises(c.plan.Refusal):c.verify_snapshot_claim(self.repo,self.sha,bad)
        def drop_tail(request,timeout):
            value=self.snapshot_fetch(request,timeout)
            if request["action"]=="snapshot-page":value["claims"][0]["readPaths"]=reads[:-1]
            return value
        with self.assertRaisesRegex(c.plan.Refusal,"CLAIMS_SNAPSHOT_DIGEST_OR_COUNT_MISMATCH"):
            c.complete_snapshot(self.repo,self.sha,"alice",drop_tail)
        self.assertEqual(self.request("bob","acquire",candidate=b)["reason"],"FILE_SCOPE_OVERLAP")
        self.assertEqual(self.release(receipt)["status"],"RELEASED")
        race=self.race(a,b)
        self.assertEqual(sorted(r["status"] for r in race),["ACQUIRED","HOLD"])
        self.assertEqual(next(r for r in race if r["status"]=="HOLD")["reason"],"FILE_SCOPE_OVERLAP")
        self.assertEqual(self.release(next(r for r in race if r["status"]=="ACQUIRED"))["status"],"RELEASED")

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

    def snapshot_fetch(self,request,timeout):
        return c.remote(self.endpoint,"alice",self.tokens["alice"],request,timeout=timeout)

    def snapshot_claims(self):
        first=self.request("alice","acquire",candidate=self.candidate("BUG-1","alice","src/A.cs",readPaths=[f"src/R{i}.cs" for i in range(39)]))
        second=self.request("bob","acquire",candidate=self.candidate("BUG-2","bob","src/B.cs"))
        self.assertEqual(first["status"],"ACQUIRED");self.assertEqual(second["status"],"ACQUIRED")
        return first,second

    def test_snapshot_real_server_owner_pin_page_and_changed_digest(self):
        empty,rows=c.complete_snapshot(self.repo,self.sha,"alice",self.snapshot_fetch)
        self.assertEqual(empty["totalClaims"],0);self.assertEqual(rows,[])
        first,second=self.snapshot_claims()
        header=self.request("alice","snapshot")
        self.assertEqual(header["status"],"CLAIMS_SNAPSHOT");self.assertFalse(header["claimsComplete"])
        self.assertNotIn("claims",header);self.assertEqual(header["pageCount"],2)
        page=self.request("alice","snapshot-page",snapshotDigest=header["snapshotDigest"],pageIndex=0)
        self.assertEqual(page["status"],"CLAIMS_SNAPSHOT_PAGE");self.assertFalse(page["claimsComplete"])
        self.assertEqual(len(page["claims"]),1)
        self.assertEqual(self.request("bob","snapshot-page",snapshotDigest=header["snapshotDigest"],pageIndex=0)["reason"],"CLAIMS_SNAPSHOT_CHANGED")
        self.assertEqual(self.request("alice","snapshot-page",snapshotDigest=header["snapshotDigest"],pageIndex=True)["status"],"HOLD")
        self.assertEqual(self.request("alice","snapshot-page",snapshotDigest=header["snapshotDigest"],pageIndex=2)["status"],"HOLD")
        complete,rows=c.complete_snapshot(self.repo,self.sha,"alice",self.snapshot_fetch)
        self.assertEqual(complete,header);self.assertEqual(rows,self.request("alice","list")["claims"])
        self.assertEqual(len(rows),2);self.assertEqual(len(next(r for r in rows if r["id"]=="BUG-1")["readPaths"]),39)
        self.assertEqual(self.release(first)["status"],"RELEASED")
        self.assertEqual(self.request("alice","snapshot-page",snapshotDigest=header["snapshotDigest"],pageIndex=0)["reason"],"CLAIMS_SNAPSHOT_CHANGED")

    def test_snapshot_client_omitted_reordered_duplicate_owner_scope_and_digest_hold(self):
        self.snapshot_claims()
        first=self.request("alice","snapshot")
        firstrow=self.request("alice","snapshot-page",snapshotDigest=first["snapshotDigest"],pageIndex=0)["claims"][0]
        secondrow=self.request("alice","snapshot-page",snapshotDigest=first["snapshotDigest"],pageIndex=1)["claims"][0]
        def tamper(kind,request,timeout):
            value=self.snapshot_fetch(request,timeout)
            if request["action"]=="snapshot" and kind=="descriptor-owner":value["owner"]="bob"
            if request["action"]=="snapshot-page":
                if kind=="omitted" and request["pageIndex"]==1:value["claims"]=[]
                if kind=="reordered" and request["pageIndex"]==0:value["claims"]=[secondrow]
                if kind=="duplicate" and request["pageIndex"]==1:value["claims"]=[firstrow]
                if kind=="page-index":value["pageIndex"]=1-request["pageIndex"]
                if kind=="page-owner":value["owner"]="bob"
                if kind=="digest":value["snapshotDigest"]="0"*64
                if kind=="scope":value["claims"][0]["scopeConfirmed"]=False
                if kind=="digest-content":value["claims"][0]["readPaths"]=[]
            return value
        for kind in ("descriptor-owner","omitted","reordered","duplicate","page-index","page-owner","digest","scope","digest-content"):
            with self.subTest(kind=kind):
                with self.assertRaises(c.plan.Refusal):
                    c.complete_snapshot(self.repo,self.sha,"alice",lambda request,timeout:tamper(kind,request,timeout))
        self.assertEqual(len(self.request("alice","list")["claims"]),2)

    def test_snapshot_final_recheck_changed_and_page_bound(self):
        first,second=self.snapshot_claims();seen=0
        def changed(request,timeout):
            nonlocal seen
            if request["action"]=="snapshot":
                seen+=1
                if seen==2:self.assertEqual(self.release(first)["status"],"RELEASED")
            return self.snapshot_fetch(request,timeout)
        with self.assertRaisesRegex(c.plan.Refusal,"CLAIMS_SNAPSHOT_CHANGED"):
            c.complete_snapshot(self.repo,self.sha,"alice",changed)
        header=self.request("alice","snapshot")
        with patch.object(c,"SNAPSHOT_PAGE_LIMIT",256):
            result=self.request("alice","snapshot-page",snapshotDigest=header["snapshotDigest"],pageIndex=0)
            self.assertEqual(result["status"],"HOLD")
        with patch.object(c.time,"monotonic",side_effect=[0,0,46]):
            with self.assertRaisesRegex(c.plan.Refusal,"CLAIMS_SNAPSHOT_DEADLINE"):
                c.complete_snapshot(self.repo,self.sha,"alice",lambda *_:header)
        self.assertEqual(len(self.request("alice","list")["claims"]),1)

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

    def test_deterministic_rollover_index_only_exact_ready(self):
        cache=self.home/"cache"; cache.mkdir(); index=cache/"index.json"; index.write_text("{}")
        proof=Path(str(index)+".proof.json"); proof.write_text("{}")
        valid=dict(status="READY",currentHead=self.sha,indexedAtSha=self.sha,verifiedRepoSha=self.sha,
                   graphSha256="a"*64,index=str(index),derivedIndex=str(index))
        def resolve(**changes):
            with patch.object(c,"outside_repo",wraps=c.outside_repo):
                def manage(root,home,*,ensure):
                    self.assertEqual(root,self.repo); self.assertEqual(home,cache); self.assertFalse(ensure)
                    return dict(valid,**changes)
                return c.resolve_rollover_index(self.repo,self.sha,cache,manage=manage)
        self.assertEqual(resolve(),(index,"a"*64))
        for change in (dict(status="NEEDS_BUILD"),dict(currentHead="b"*40),dict(indexedAtSha="b"*40),
                       dict(verifiedRepoSha="b"*40),dict(graphSha256="bad")):
            with self.subTest(change=change), self.assertRaisesRegex(c.plan.Refusal,"ROLLOVER_INDEX_NOT_EXACT_READY"):
                resolve(**change)
        with self.assertRaisesRegex(c.plan.Refusal,"ROLLOVER_INDEX_NOT_DETERMINISTIC"):
            resolve(derivedIndex=str(cache/"other.json"))
        with self.assertRaisesRegex(c.plan.Refusal,"ROLLOVER_INDEX_NOT_DETERMINISTIC"):
            resolve(index=str(self.index),derivedIndex=str(self.index))
        proof.unlink()  # only synthetic fixture
        with self.assertRaises(FileNotFoundError): resolve()

    def test_host_reviewed_group_reservation_single_use_and_remote_cas(self):
        from contextlib import closing
        members=self.group_fixture()
        synthetic_v2_adopt(self.registry)
        normalized,_=c.group_candidates(self.repo,members)
        review={"authorizationId":"Sentinel_host_reservation_test","configDigest":"a"*64,"owner":"alice",
                "candidateDigest":c.value_digest([dict(row,scopeConfirmed=True) for row in normalized])}
        self.registry.host_group_review=review
        # Core unit fixture supplies explicit synthetic guard witnesses; the
        # host CLI integration tests exercise the real private/Git checks.
        self.registry.host_context_guard=lambda db,deadline:None
        self.registry.host_group_final_check=lambda db,deadline:None
        self.registry.host_group_remote_check=lambda deadline:"b"*40
        self.assertEqual(self.group_request("alice","group-acquire",candidates=members)["reason"],
                         "GROUP_PUBLICATION_REMOTE_NOT_OLD_PIN")
        self.assertEqual(self.group_snapshot()[1],[])
        self.registry.host_group_remote_check=lambda deadline:self.sha
        result=self.group_request("alice","group-acquire",candidates=members)
        self.assertEqual(result["status"],"GROUP_ACQUIRED",result)
        with closing(self.registry.connect()) as db:
            stored=c.host_group_reservation_history(db,review["authorizationId"])
            self.assertEqual(stored["groupClaimId"],result["groupClaimId"])
            self.assertEqual(stored["configDigest"],review["configDigest"])
            self.assertEqual(stored["candidateDigest"],review["candidateDigest"])
            self.assertEqual(stored["receiptDigest"],result["receiptDigest"])
        self.assertEqual(self.group_request("alice","group-acquire",candidates=members)["reason"],"GROUP_HOST_EXISTING_GROUP_HOLD")
        self.assertEqual(self.group_request("alice","group-cancel",**{k:result[k] for k in ("groupClaimId","memberIds","receiptDigest")})["status"],
                         "GROUP_CANCELLED_NOT_ACCEPTED")
        self.assertEqual(self.group_request("alice","group-acquire",candidates=members)["reason"],"GROUP_HOST_REVIEW_ALREADY_CONSUMED")
        self.registry.host_group_review=dict(review,authorizationId="Sentinel_host_reservation_second")
        self.assertEqual(self.group_request("alice","group-acquire",candidates=members)["reason"],"GROUP_HOST_RESERVATION_ALREADY_RECORDED")
        self.assertEqual(self.group_snapshot()[1],[])

    def test_registry_v2_version_fence_persists_without_groups_and_copy_holds(self):
        from contextlib import closing
        import sqlite3
        ordinary=self.request("alice","acquire",candidate=self.candidate("BUG-1","alice","src/A.cs"))
        self.assertEqual(ordinary["status"],"ACQUIRED")
        raw={"schemaVersion":1,"repository":c.REPO_ID,"repoSha":self.sha,"action":"list"}
        class LegacyVersionOneHost(c.Claims):
            def _registry_rows(self,db):
                # Exact prior engine identity gate: not an old client wire
                # schema. Old binaries must never process a v2 registry.
                c.refuse_unless(db.execute("SELECT singleton,repo,sha,version FROM registry").fetchall()==[(1,c.REPO_ID,self.sha,1)],
                                "REGISTRY_IDENTITY_MISMATCH")
                return super()._registry_rows(db)
        legacy=LegacyVersionOneHost(self.repo,self.sha,self.db,self.index,self.auth)
        self.assertEqual(legacy.request("alice",self.tokens["alice"],raw)["status"],"CLAIMS_COMPLETE")
        before=self.request("alice","list")
        receipt=synthetic_v2_adopt(self.registry)
        self.assertEqual(receipt["ordinaryClaimCount"],1)
        self.assertEqual(self.request("alice","list"),before)
        self.assertEqual(legacy.request("alice",self.tokens["alice"],raw)["reason"],"REGISTRY_IDENTITY_MISMATCH")
        self.assertEqual(self.release(ordinary)["status"],"RELEASED")
        self.assertEqual(self.request("alice","list")["claims"],[])
        self.assertEqual(legacy.request("alice",self.tokens["alice"],raw)["reason"],"REGISTRY_IDENTITY_MISMATCH")
        with closing(self.registry.connect()) as db:
            self.assertEqual(c.registry_header(db,self.db,self.sha),(self.sha,2))
            self.assertEqual(c.registry_adoption_history(db,self.db),receipt)
            for sql in ("UPDATE registry SET version=1","DELETE FROM registry",
                        "INSERT OR REPLACE INTO registry VALUES (1,'github.com/xbonkx/csharpgmc','"+"0"*40+"',1)",
                        "DELETE FROM group_registry_adoption"):
                with self.assertRaises(sqlite3.IntegrityError):db.execute(sql)
        copied=self.home/"copied-claims-fixture.sqlite"
        shutil.copy2(self.db,copied)
        clone=c.Claims(self.repo,self.sha,copied,self.index,self.auth)
        self.assertEqual(clone.request("alice",self.tokens["alice"],raw)["reason"],"REGISTRY_ADOPTION_PHYSICAL_IDENTITY_CHANGED")

    def test_registry_version_2_without_receipt_fails_closed(self):
        from contextlib import closing
        with closing(self.registry.connect()) as db:db.execute("UPDATE registry SET version=2")
        self.assertEqual(self.request("alice","list")["reason"],"REGISTRY_ADOPTION_REQUIRED")

    def test_host_group_cli_denies_endpoint_extra_missing_and_duplicate_arguments(self):
        forge=Path(c.__file__).resolve().parents[1]/"gmc.py"
        base=[sys.executable,"-B",str(forge),"claims"]
        common=["--repo",str(self.repo),"--sha",self.sha,
                "--group-publication-config",str(self.home/"unused.json")]
        for action,args in (("group-publish-status",common+["--endpoint",self.endpoint]),
                            ("group-publish-status",common+["--sha",self.sha]),
                            ("group-publish-attempt",common),
                            ("group-publish-abort",common+["--prepare-digest","a"*64]),
                            ("group-reserve-cancel",common+["--group-claim-id","a"*32]),
                            ("group-host-adopt",common),
                            ("group-host-adoption-status",common+["--confirm-reviewed-host-migration"]),
                            ("list",common)):
            with self.subTest(action=action,args=args):
                result=subprocess.run(base+[action,*args],capture_output=True,text=True,timeout=20)
                self.assertEqual(result.returncode,2)
                self.assertIn("INVALID_CLAIMS_CLI_ARGUMENTS",result.stdout+result.stderr)
                for secret in self.tokens.values():self.assertNotIn(secret,result.stdout+result.stderr)
        self.assertEqual(self.request("alice","list")["claims"],[])

    def test_rollover_cli_duplicate_or_mixed_index_options_refused_without_mutation(self):
        cli=Path(c.__file__)
        base=[sys.executable,"-B",str(cli),"preflight","--repo",str(self.repo),"--sha",self.sha,
              "--old-sha","a"*40,"--db",str(self.db),"--grants",str(self.home/"unused.json")]
        for extra in (["--cache-home",str(self.home),"--cache-home",str(self.home)],
                      ["--cache-home",str(self.home),"--sha="+self.sha],
                      ["--cache-home",str(self.home),"--index",str(self.index)]):
            result=subprocess.run(base+extra,capture_output=True,text=True)
            self.assertEqual(result.returncode,2); self.assertIn("HOLD",result.stdout+result.stderr)
        self.assertEqual(self.request("alice","list")["claims"],[])

    def test_watch_is_explicit_host_serve_only_and_never_implicit_rollover(self):
        cli=Path(c.__file__)
        common=["--repo",str(self.repo),"--sha",self.sha]
        all_watch=["--watch-source",str(self.repo),"--watch-targets",str(self.home),"--watch-cache-home",str(self.home)]
        for action,extra,reason in (("list",all_watch,"WATCH_EXPLICIT_HOST_SERVE_ONLY"),
                                    ("rollover",all_watch,"WATCH_EXPLICIT_HOST_SERVE_ONLY"),
                                    ("serve",["--watch-seconds","60"],"WATCH_EXPLICIT_HOST_SERVE_ONLY"),
                                    ("serve",all_watch+["--watch-seconds","1"],"WATCH_EXPLICIT_HOST_SERVE_ONLY"),
                                    ("serve",all_watch+["--watch-source",str(self.repo)],"DUPLICATE_WATCH_OPTION")):
            with self.subTest(action=action,reason=reason):
                result=subprocess.run([sys.executable,"-B",str(cli),action,*common,*extra],
                                      capture_output=True,text=True,timeout=20)
                self.assertEqual(result.returncode,2)
                self.assertEqual(json.loads(result.stdout)["reason"],reason)
        self.assertEqual(self.request("alice","list")["claims"],[])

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
        with self.assertRaisesRegex(c.plan.Refusal,"OLD_REGISTRY_PIN_MISMATCH"):
            next_registry.rollover_preflight("f"*40)
        before=self.db.read_bytes()
        preflight=next_registry.rollover_preflight(self.sha)
        self.assertEqual(preflight["status"],"PREFLIGHT_READY")
        self.assertTrue(preflight["advisoryOnly"]); self.assertEqual(preflight["claimCount"],0)
        self.assertEqual(self.db.read_bytes(),before)
        self.assertEqual(self.request("alice","list")["repoSha"],self.sha)
        a=self.candidate("BUG-1","alice","src/A.cs")
        r=self.request("alice","acquire",candidate=a)
        self.assertEqual(r["status"],"ACQUIRED")
        with self.assertRaisesRegex(c.plan.Refusal,"ACTIVE_OR_UNKNOWN_CLAIMS_HOLD_ROLLOVER"):
            next_registry.rollover_preflight(self.sha)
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
