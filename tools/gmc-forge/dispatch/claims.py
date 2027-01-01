"""Explicit, authenticated central claims (no agent launch or task completion)."""
from __future__ import annotations

import argparse
import getpass
import hashlib
import hmac
import http.client
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import re
import sqlite3
import ssl
import subprocess
import sys
import threading
import time
import uuid
import warnings
from urllib.parse import urlsplit

import plan

REPO_ID="github.com/xbonkx/csharpgmc"
ROUTE="/v1/claims"
KEY=re.compile(r"[A-Za-z0-9_-]{43,128}\Z")
CLAIM_ID=re.compile(r"[a-f0-9]{32}\Z")
LOOPBACK={"127.0.0.1"}
REQUEST_LIMIT=plan.MAX_INPUT
RESPONSE_LIMIT=plan.MAX_CLAIMS*(REQUEST_LIMIT+1024)+1024  # complete list, never partial
FIELDS={"id","domain","owner","scopeConfirmed","writePaths","readPaths","writeMechanisms",
        "readMechanisms","writeSymbols","readSymbols","priority","authorization","continuationConfirmed","dependencies"}
# One exact normalized claim per page. The wire cap stays bounded even if an
# individual stored claim is near REQUEST_LIMIT; the assembled list is at most
# MAX_CLAIMS and must fit the existing complete-list response bound internally.
SNAPSHOT_DIGEST=re.compile(r"[a-f0-9]{64}\Z")
SNAPSHOT_PAGE_LIMIT=REQUEST_LIMIT+2048
SNAPSHOT_DESCRIPTOR_LIMIT=2048
SNAPSHOT_DEADLINE_SECONDS=45
SNAPSHOT_FIELDS={"status","repository","repoSha","owner","snapshotDigest","totalClaims","pageCount","pageSize","claimsComplete"}
HOST_APPROVAL_ID=re.compile(r"Sentinel_[A-Za-z0-9_-]{8,100}\Z")
HOST_RELEASE_SCHEMA={
    "host_release_receipts":("table","CREATE TABLE host_release_receipts (authorization_id TEXT PRIMARY KEY NOT NULL, receipt TEXT NOT NULL)"),
    "host_release_no_update":("trigger","CREATE TRIGGER host_release_no_update BEFORE UPDATE ON host_release_receipts BEGIN SELECT RAISE(ABORT,'immutable host release receipt'); END"),
    "host_release_no_delete":("trigger","CREATE TRIGGER host_release_no_delete BEFORE DELETE ON host_release_receipts BEGIN SELECT RAISE(ABORT,'immutable host release receipt'); END"),
    "host_release_no_replace":("trigger","CREATE TRIGGER host_release_no_replace BEFORE INSERT ON host_release_receipts WHEN EXISTS (SELECT 1 FROM host_release_receipts WHERE authorization_id=NEW.authorization_id) BEGIN SELECT RAISE(ABORT,'consumed host release approval'); END")}


def raw_scope_digest(rows):
    return hashlib.sha256(json.dumps(rows,ensure_ascii=True,separators=(",",":")).encode("ascii")).hexdigest()


def host_release_receipt_schema(db):
    existing={name:(kind,sql) for kind,name,sql in db.execute(
        "SELECT type,name,sql FROM sqlite_master WHERE name IN (?,?,?,?)",tuple(HOST_RELEASE_SCHEMA))}
    if not existing:
        for _,sql in HOST_RELEASE_SCHEMA.values():db.execute(sql)
    else:
        refuse_unless(existing==HOST_RELEASE_SCHEMA,"HOST_RELEASE_RECEIPT_SCHEMA_MISMATCH")



def valid_candidate_fields(row):
    # Existing ordinary clients/claims retain their exact field shape. Only
    # the explicit wide-scope confirmation fields are optional; scope() validates them.
    return (isinstance(row,dict) and FIELDS<=set(row)
            and set(row)-FIELDS<={plan.LARGE_SCOPE_FIELD,plan.LARGE_READ_SCOPE_FIELD})


def hold(reason,**extra):
    return {"status":"HOLD","reason":reason,**extra}


def refuse_unless(value, reason):
    if not value:
        plan.fail(reason)


def identity(repo,sha):
    root=Path(repo).resolve(strict=True)
    refuse_unless(Path(plan.git(root,"rev-parse","--show-toplevel").strip()).resolve(strict=True)==root,"EXACT_CHECKOUT_ROOT_REQUIRED")
    url=plan.git(root,"config","--get","remote.origin.url").strip().casefold()
    refuse_unless(url in {"https://"+REPO_ID,"https://"+REPO_ID+".git","git@github.com:xbonkx/csharpgmc.git","git@github.com:xbonkx/csharpgmc","ssh://git@"+REPO_ID+".git","ssh://git@"+REPO_ID},"REPOSITORY_IDENTITY_MISMATCH")
    refuse_unless(isinstance(sha,str) and plan.SHA.fullmatch(sha) and plan.git(root,"rev-parse","--verify","HEAD").strip()==sha,"STALE_BASE_SHA")
    return root


def outside_repo(path,root,*,secret=False):
    p=Path(path)
    refuse_unless(p.is_absolute() and not p.is_symlink() and not getattr(p,"is_junction",lambda:False)(),"ABSOLUTE_UNLINKED_PATH_REQUIRED")
    p=p.resolve(strict=secret)
    refuse_unless(not p.is_relative_to(root),"PRIVATE_FILES_MUST_BE_OUTSIDE_REPO")
    return p


def local_db(path,root):
    p=outside_repo(path,root)
    refuse_unless(p.parent.is_dir() and not str(p).startswith(("\\\\","//")),"LOCAL_DATABASE_REQUIRED")
    if os.name=="nt":
        import ctypes
        refuse_unless(ctypes.windll.kernel32.GetDriveTypeW(str(p.anchor))==3,"LOCAL_FIXED_DISK_REQUIRED")
    return p


def read_json(raw,limit=REQUEST_LIMIT):
    refuse_unless(len(raw)<=limit,"INPUT_TOO_LARGE")
    def unique(pairs):
        result={}
        for k,v in pairs:
            refuse_unless(k not in result,"DUPLICATE_JSON_FIELD")
            result[k]=v
        return result
    value=json.loads(raw,object_pairs_hook=unique,parse_constant=lambda _:plan.fail("INVALID_JSON"))
    refuse_unless(isinstance(value,dict),"JSON_OBJECT_REQUIRED")
    return value


def file_json(path,root):
    p=outside_repo(path,root,secret=True)
    with p.open("rb") as f:
        return read_json(f.read(REQUEST_LIMIT+1))


def owner_key(value):
    refuse_unless(isinstance(value,str) and plan.OPAQUE.fullmatch(value),"UNKNOWN_OWNER")
    return value


def token(value):
    refuse_unless(isinstance(value,str) and KEY.fullmatch(value),"INVALID_OWNER_CREDENTIAL")
    return value


def grants(raw):
    refuse_unless(set(raw)=={"owners"} and isinstance(raw["owners"],dict) and 1<=len(raw["owners"])<=24,"INVALID_OWNER_GRANTS")
    result={}
    for owner,row in raw["owners"].items():
        owner_key(owner)
        refuse_unless(isinstance(row,dict) and set(row)=={"token","domains"},"INVALID_OWNER_GRANTS")
        domains=row["domains"]
        refuse_unless(isinstance(domains,list) and domains and all(isinstance(d,str) and d in plan.DOMAINS for d in domains) and len(set(domains))==len(domains),"INVALID_OWNER_GRANTS")
        result[owner]=(token(row["token"]),frozenset(domains))
    refuse_unless(len({k for k,_ in result.values()})==len(result),"SHARED_OWNER_CREDENTIAL_DENIED")
    return result


def snapshot_digest(sha,owner,rows):
    body=json.dumps({"repository":REPO_ID,"repoSha":sha,"owner":owner,"claims":rows},
                    ensure_ascii=True,sort_keys=True,separators=(",",":"),allow_nan=False).encode("ascii")
    refuse_unless(len(body)<=RESPONSE_LIMIT,"CLAIMS_SNAPSHOT_TOTAL_BOUND")
    return hashlib.sha256(body).hexdigest()


def snapshot_header(sha,owner,rows):
    refuse_unless(len(rows)<=plan.MAX_CLAIMS,"CLAIMS_SNAPSHOT_COUNT_BOUND")
    return {"status":"CLAIMS_SNAPSHOT","repository":REPO_ID,"repoSha":sha,"owner":owner,
            "snapshotDigest":snapshot_digest(sha,owner,rows),"totalClaims":len(rows),
            "pageCount":len(rows),"pageSize":1,"claimsComplete":False}


def verify_snapshot_header(value,sha,owner):
    refuse_unless(isinstance(value,dict) and set(value)==SNAPSHOT_FIELDS and value.get("status")=="CLAIMS_SNAPSHOT"
                  and value.get("repository")==REPO_ID and value.get("repoSha")==sha and value.get("owner")==owner
                  and isinstance(value.get("snapshotDigest"),str) and SNAPSHOT_DIGEST.fullmatch(value["snapshotDigest"])
                  and type(value.get("totalClaims")) is int and 0<=value["totalClaims"]<=plan.MAX_CLAIMS
                  and type(value.get("pageCount")) is int and value["pageCount"]==value["totalClaims"]
                  and type(value.get("pageSize")) is int and value["pageSize"]==1
                  and value.get("claimsComplete") is False,"CLAIMS_SNAPSHOT_DESCRIPTOR_UNVERIFIED")
    return value


def verify_snapshot_page(value,header,page):
    refuse_unless(isinstance(value,dict) and set(value)==SNAPSHOT_FIELDS|{"pageIndex","claims"}
                  and value.get("status")=="CLAIMS_SNAPSHOT_PAGE" and type(value.get("pageIndex")) is int
                  and value["pageIndex"]==page and isinstance(value.get("claims"),list) and len(value["claims"])==1,
                  "CLAIMS_SNAPSHOT_PAGE_UNVERIFIED")
    expected=dict(header,status="CLAIMS_SNAPSHOT_PAGE")
    refuse_unless(all(value[k]==v and type(value[k]) is type(v) for k,v in expected.items()),
                  "CLAIMS_SNAPSHOT_CHANGED_OR_PAGE_MISMATCH")
    refuse_unless(len(json.dumps(value,ensure_ascii=True,separators=(",",":")).encode("ascii"))<=SNAPSHOT_PAGE_LIMIT,
                  "CLAIMS_SNAPSHOT_PAGE_BOUND")
    return value["claims"][0]


def verify_snapshot_claim(root,sha,row):
    refuse_unless(isinstance(row,dict) and isinstance(row.get("claimId"),str) and CLAIM_ID.fullmatch(row["claimId"]),
                  "CLAIMS_SNAPSHOT_SCOPE_UNVERIFIED")
    normalized=plan.scope(root,row,claim=True)
    refuse_unless(row==dict(normalized,scopeConfirmed=True,claimId=row["claimId"],repoSha=sha),
                  "CLAIMS_SNAPSHOT_SCOPE_UNVERIFIED")
    return row


def snapshot_request(sha,action="snapshot",**fields):
    return {"schemaVersion":1,"repository":REPO_ID,"repoSha":sha,"action":action,**fields}


def complete_snapshot(root,sha,owner,fetch,check=lambda:None):
    """No partial success: every ordered, normalized row plus final live digest."""
    deadline=time.monotonic()+SNAPSHOT_DEADLINE_SECONDS
    def get(request):
        check();remaining=deadline-time.monotonic()
        refuse_unless(remaining>0,"CLAIMS_SNAPSHOT_DEADLINE")
        value=fetch(request,min(5.0,remaining))
        refuse_unless(time.monotonic()<=deadline,"CLAIMS_SNAPSHOT_DEADLINE")
        refuse_unless(isinstance(value,dict) and value.get("status")!="HOLD","CLAIMS_SNAPSHOT_INCOMPLETE_OR_STALE")
        return value
    header=verify_snapshot_header(get(snapshot_request(sha)),sha,owner)
    rows=[];ids=set();claim_ids=set()
    for page in range(header["pageCount"]):
        value=get(snapshot_request(sha,"snapshot-page",snapshotDigest=header["snapshotDigest"],pageIndex=page))
        row=verify_snapshot_claim(root,sha,verify_snapshot_page(value,header,page))
        refuse_unless(row["id"] not in ids and row["claimId"] not in claim_ids
                      and (not rows or rows[-1]["claimId"]<row["claimId"])
                      and not any(plan.conflict(row,old) for old in rows),"CLAIMS_SNAPSHOT_DUPLICATE_OR_CONFLICT")
        ids.add(row["id"]);claim_ids.add(row["claimId"]);rows.append(row)
    refuse_unless(len(rows)==header["totalClaims"] and snapshot_digest(sha,owner,rows)==header["snapshotDigest"],
                  "CLAIMS_SNAPSHOT_DIGEST_OR_COUNT_MISMATCH")
    final=verify_snapshot_header(get(snapshot_request(sha)),sha,owner)
    refuse_unless(final==header,"CLAIMS_SNAPSHOT_CHANGED")
    return header,rows


def canonical(root,index,sha,candidate):
    # The same exact Git-card + verified graph gates as dispatch-plan. Never
    # trust client-supplied evidence/proposal, nor load a different workspace.
    snapshot={"repoSha":sha,"candidates":[candidate],"claims":[],"optimizationState":"released-by-coordinator"}
    evidence,_=plan.evidence_for(root,index,snapshot,verify_cache=True)
    proof=evidence.get(candidate["id"],{})
    return proof.get("ok") is True


def verified_index_pin(root,index,sha,*,expected_graph=None):
    store=plan.IndexStore(root,index,verify_cache=True)
    store.verify_workspace(str(root))
    with store.batch_snapshot():
        proof=store.provenance_result()
        original=store.query("status",{}).get("repoSha")
        return (isinstance(original,str) and plan.SHA.fullmatch(original) is not None and
                proof.get("verifiedRepoSha")==sha and proof.get("indexedAtSha")==original and
                (expected_graph is None or (original==sha and store.graph_digest==expected_graph)))


def resolve_rollover_index(root,sha,cache_home,*,manage=None):
    # Use the same deterministic verified cache as `gmc index status`; never
    # build or scan for an alternative graph during a server transition.
    if manage is None:
        directory=str(Path(__file__).resolve().parents[1]/"index_manager")
        if directory not in sys.path: sys.path.insert(0,directory)
        from manager import manage
    result=manage(root,cache_home,ensure=False)
    refuse_unless(result.get("status")=="READY" and result.get("currentHead")==sha and
                  result.get("indexedAtSha")==sha and result.get("verifiedRepoSha")==sha and
                  isinstance(result.get("graphSha256"),str) and SNAPSHOT_DIGEST.fullmatch(result["graphSha256"]),
                  "ROLLOVER_INDEX_NOT_EXACT_READY")
    home=outside_repo(cache_home,root,secret=True)
    index=outside_repo(result.get("index",""),root,secret=True)
    refuse_unless(index.name=="index.json" and index.is_file() and index.is_relative_to(home) and
                  str(index)==result.get("derivedIndex") and str(index)==result.get("index"),
                  "ROLLOVER_INDEX_NOT_DETERMINISTIC")
    proof=outside_repo(str(index)+".proof.json",root,secret=True)
    refuse_unless(proof.is_file(),"ROLLOVER_INDEX_PROOF_MISSING")
    return index,result["graphSha256"]


class Claims:
    def __init__(self,repo,sha,db,index,authorized,*,verify=canonical,index_verify=verified_index_pin,dashboard_loader=None):
        self.sha=sha
        self.root=identity(repo,sha)
        self.db=local_db(db,self.root)
        self.index=outside_repo(index,self.root,secret=True)
        self.authorized=authorized
        self.verify=verify
        self.index_verify=index_verify
        self.dashboard_loader=dashboard_loader
        self.dashboard_cache=None
        self.dashboard_cache_lock=threading.Lock()

    def connect(self):
        # Do not silently create/reset a registry during an ordinary request.
        refuse_unless(self.db.is_file(),"CLAIMS_REGISTRY_NOT_INITIALIZED")
        db=sqlite3.connect(self.db.as_uri()+"?mode=rw",uri=True,timeout=10,isolation_level=None)
        db.execute("PRAGMA synchronous=FULL")
        return db

    def initialize(self):
        # Explicit one-time initialization only. Never replace existing state.
        identity(self.root,self.sha)
        fd=os.open(self.db,os.O_CREAT|os.O_EXCL|os.O_WRONLY,0o600)
        os.close(fd)
        db=sqlite3.connect(self.db,isolation_level=None)
        try:
            db.execute("PRAGMA synchronous=FULL")
            db.execute("BEGIN IMMEDIATE")
            db.execute("CREATE TABLE registry (singleton INTEGER PRIMARY KEY CHECK(singleton=1), repo TEXT NOT NULL, sha TEXT NOT NULL, version INTEGER NOT NULL)")
            db.execute("CREATE TABLE claims (claim_id TEXT PRIMARY KEY, payload TEXT NOT NULL)")
            db.execute("INSERT INTO registry VALUES (1,?,?,1)",(REPO_ID,self.sha))
            db.commit()
        finally:
            db.close()

    def rollover_preflight(self,old_sha):
        # Advisory host-only read snapshot while the old listener remains up;
        # rollover itself must repeat the exact check under BEGIN IMMEDIATE.
        refuse_unless(isinstance(old_sha,str) and plan.SHA.fullmatch(old_sha) and old_sha!=self.sha,"EXACT_DISTINCT_OLD_SHA_REQUIRED")
        identity(self.root,self.sha)
        refuse_unless(self.index_verify(self.root,self.index,self.sha) is True,"NEW_PIN_INDEX_NOT_VERIFIED")
        refuse_unless(self.db.is_file(),"CLAIMS_REGISTRY_NOT_INITIALIZED")
        db=sqlite3.connect(self.db.as_uri()+"?mode=ro",uri=True,timeout=10,isolation_level=None)
        try:
            db.execute("BEGIN")
            refuse_unless(db.execute("SELECT singleton,repo,sha,version FROM registry").fetchall()==[(1,REPO_ID,old_sha,1)],"OLD_REGISTRY_PIN_MISMATCH")
            refuse_unless(db.execute("SELECT claim_id FROM claims LIMIT 1").fetchone() is None,"ACTIVE_OR_UNKNOWN_CLAIMS_HOLD_ROLLOVER")
            return {"status":"PREFLIGHT_READY","previousRepoSha":old_sha,"repoSha":self.sha,
                    "repository":REPO_ID,"claimCount":0,"advisoryOnly":True}
        finally: db.close()

    def rollover(self,old_sha):
        # Host-only, same durable DB. A simultaneous old acquire can either
        # commit first (then HOLD rollover) or see the new registry pin (HOLD).
        refuse_unless(isinstance(old_sha,str) and plan.SHA.fullmatch(old_sha) and old_sha!=self.sha,"EXACT_DISTINCT_OLD_SHA_REQUIRED")
        identity(self.root,self.sha)
        refuse_unless(self.index_verify(self.root,self.index,self.sha) is True,"NEW_PIN_INDEX_NOT_VERIFIED")
        db=self.connect()
        try:
            db.execute("BEGIN IMMEDIATE")
            identity(self.root,self.sha)
            refuse_unless(db.execute("SELECT singleton,repo,sha,version FROM registry").fetchall()==[(1,REPO_ID,old_sha,1)],"OLD_REGISTRY_PIN_MISMATCH")
            refuse_unless(db.execute("SELECT claim_id FROM claims LIMIT 1").fetchone() is None,"ACTIVE_OR_UNKNOWN_CLAIMS_HOLD_ROLLOVER")
            db.execute("UPDATE registry SET sha=? WHERE singleton=1 AND repo=? AND sha=? AND version=1",(self.sha,REPO_ID,old_sha))
            db.commit()
            return {"status":"ROLLED_OVER","previousRepoSha":old_sha,"repoSha":self.sha,"repository":REPO_ID}
        finally:
            db.close()

    def host_release_approved(self,approval):
        """Host-local owner-authorized exact invalidation; no public action,
        impersonation, remote process stop, task completion or credential change."""
        fields={"schemaVersion","authorizationId","authorizationKind","approvedRepoSha","repoSha","sourceOwner",
                "sourceOwnerFreezeVerified","allOwnerClaims","expectedOwnerRowsSha256","expectedRegistryRowsSha256","claims"}
        refuse_unless(isinstance(approval,dict) and set(approval)==fields and type(approval["schemaVersion"]) is int
                      and approval["schemaVersion"]==1,"HOST_RELEASE_APPROVAL_SCHEMA")
        aid=approval["authorizationId"];source=owner_key(approval["sourceOwner"])
        approved=approval["approvedRepoSha"]; expected=approval["expectedRegistryRowsSha256"]; owner_digest=approval["expectedOwnerRowsSha256"]
        refuse_unless(isinstance(aid,str) and HOST_APPROVAL_ID.fullmatch(aid)
                      and approval["authorizationKind"]=="owner_authorized_invalidation"
                      and approval["sourceOwnerFreezeVerified"] is False
                      and approval["allOwnerClaims"] is True and source in self.authorized,
                      "HOST_RELEASE_EXPLICIT_OWNER_APPROVAL_REQUIRED")
        refuse_unless(approval["repoSha"]==self.sha and isinstance(approved,str) and plan.SHA.fullmatch(approved)
                      and isinstance(expected,str) and SNAPSHOT_DIGEST.fullmatch(expected)
                      and isinstance(owner_digest,str) and SNAPSHOT_DIGEST.fullmatch(owner_digest),
                      "HOST_RELEASE_EXACT_PIN_AND_DIGESTS_REQUIRED")
        items=approval["claims"]
        refuse_unless(isinstance(items,list) and 1<=len(items)<=plan.MAX_CLAIMS,"HOST_RELEASE_EXACT_LIST_REQUIRED")
        selected=set(); task_ids=set(); claim_ids=set()
        for item in items:
            refuse_unless(isinstance(item,dict) and set(item)=={"id","claimId"}
                          and isinstance(item["claimId"],str) and CLAIM_ID.fullmatch(item["claimId"]),
                          "HOST_RELEASE_EXACT_CLAIM_REQUIRED")
            task=plan.exact_id(item["id"]);cid=item["claimId"]
            refuse_unless(task==item["id"] and task not in task_ids and cid not in claim_ids,"HOST_RELEASE_DUPLICATE_OR_NONCANONICAL_ID")
            selected.add((task,cid));task_ids.add(task);claim_ids.add(cid)
        from host_watch import enable_safe_git_environment,reject_rewrites,git_read,raw_rows
        enable_safe_git_environment();reject_rewrites(self.root)
        identity(self.root,self.sha)
        refuse_unless(git_read(self.root,"merge-base",approved,self.sha).strip()==approved,"HOST_RELEASE_APPROVAL_PIN_NOT_ANCESTOR")
        refuse_unless(self.index_verify(self.root,self.index,self.sha) is True,"HOST_RELEASE_CURRENT_INDEX_NOT_VERIFIED")
        db=self.connect()
        try:
            db.execute("BEGIN IMMEDIATE")
            identity(self.root,self.sha);reject_rewrites(self.root)
            active=self._active(db); before=raw_rows(db)
            refuse_unless([r[0] for r in before]==[row["claimId"] for row in active],"HOST_RELEASE_RAW_SCOPE_MISMATCH")
            host_release_receipt_schema(db)
            refuse_unless(db.execute("SELECT 1 FROM host_release_receipts WHERE authorization_id=?",(aid,)).fetchone() is None,
                          "HOST_RELEASE_APPROVAL_ALREADY_CONSUMED")
            owner_rows=[row for row in active if row["owner"]==source]
            refuse_unless({(row["id"],row["claimId"]) for row in owner_rows}==selected,"HOST_RELEASE_EXACT_OWNER_SET_CHANGED")
            owned_raw=tuple(row for row in before if row[0] in claim_ids)
            refuse_unless(raw_scope_digest(before)==expected and raw_scope_digest(owned_raw)==owner_digest,"HOST_RELEASE_RAW_SCOPE_CHANGED")
            remaining=tuple(row for row in before if row[0] not in claim_ids)
            for _,cid in sorted(selected):
                deleted=db.execute("DELETE FROM claims WHERE claim_id=?",(cid,))
                refuse_unless(deleted.rowcount==1,"HOST_RELEASE_EXACT_DELETE_FAILED")
            refuse_unless(raw_rows(db)==remaining and self._active(db)==[row for row in active if row["claimId"] not in claim_ids],
                          "HOST_RELEASE_UNRELATED_SCOPE_CHANGED")
            receipt={"status":"HOST_APPROVED_OWNER_CLAIMS_RELEASED","authorizationId":aid,"authorizationKind":approval["authorizationKind"],
                     "approvedRepoSha":approved,"repoSha":self.sha,"sourceOwner":source,"sourceOwnerFreezeVerified":False,
                     "released":[{"id":task,"claimId":cid} for task,cid in sorted(selected)],
                     "releasedCount":len(selected),"remainingClaimCount":len(remaining),"ownerRowsSha256":owner_digest,
                     "previousRegistryRowsSha256":expected,"registryRowsSha256":raw_scope_digest(remaining),
                     "unrelatedRowsPreserved":True,"approvalSha256":hashlib.sha256(json.dumps(approval,sort_keys=True,ensure_ascii=True,separators=(",",":")).encode("ascii")).hexdigest(),
                     "recordedUtc":time.strftime("%Y-%m-%dT%H:%M:%SZ",time.gmtime())}
            payload=json.dumps(receipt,sort_keys=True,ensure_ascii=True,separators=(",",":"))
            db.execute("INSERT INTO host_release_receipts VALUES (?,?)",(aid,payload))
            refuse_unless(db.execute("SELECT receipt FROM host_release_receipts WHERE authorization_id=?",(aid,)).fetchone()==(payload,),
                          "HOST_RELEASE_RECEIPT_UNVERIFIED")
            db.commit()
            return receipt
        except BaseException:
            db.rollback();raise
        finally:db.close()

    def authenticate(self,owner,secret):
        row=self.authorized.get(owner) if isinstance(owner,str) else None
        if row and isinstance(secret,str) and KEY.fullmatch(secret) and hmac.compare_digest(row[0],secret):
            return row[1]
        return None

    def _active(self,db):
        refuse_unless(db.execute("SELECT singleton,repo,sha,version FROM registry").fetchall()==[(1,REPO_ID,self.sha,1)],"REGISTRY_IDENTITY_MISMATCH")
        rows=db.execute("SELECT claim_id,payload FROM claims ORDER BY claim_id LIMIT ?",(plan.MAX_CLAIMS+1,)).fetchall()
        refuse_unless(len(rows)<=plan.MAX_CLAIMS,"REGISTRY_CAPACITY_OR_CORRUPTION")
        result=[]
        for claim_id,raw in rows:
            refuse_unless(isinstance(claim_id,str) and CLAIM_ID.fullmatch(claim_id),"REGISTRY_CORRUPTION")
            value=read_json(raw.encode("utf-8"))
            checked=plan.scope(self.root,value,claim=True)
            refuse_unless(value==dict(checked,scopeConfirmed=True),"REGISTRY_CORRUPTION")
            refuse_unless(not any(plan.conflict(checked,old) for old in result),"REGISTRY_CONFLICT_OR_CORRUPTION")
            result.append(dict(checked,scopeConfirmed=True,claimId=claim_id,repoSha=self.sha))
        return result

    def request(self,owner,secret,raw):
        domains=self.authenticate(owner,secret)
        if domains is None:
            return hold("AUTHENTICATION_REQUIRED")
        try:
            refuse_unless(isinstance(raw,dict) and raw.get("schemaVersion")==1 and type(raw.get("schemaVersion")) is int,"INVALID_CLAIMS_SCHEMA")
            refuse_unless(raw.get("repository")==REPO_ID and raw.get("repoSha")==self.sha,"STALE_OR_FOREIGN_REPOSITORY")
            action=raw.get("action")
            common={"schemaVersion","repository","repoSha","action"}
            fields={"acquire":{"candidate"},"list":set(),"dashboard":set(),"release":{"claimId","id"},
                    "snapshot":set(),"snapshot-page":{"snapshotDigest","pageIndex"}}
            refuse_unless(isinstance(action,str) and action in fields and set(raw)==common|fields[action],"INVALID_CLAIMS_REQUEST")
            identity(self.root,self.sha)
            candidate=None
            payload=None
            snapshot=None
            if action=="dashboard":
                # No graph or writes; immutable inventory loaded once per exact pin.
                import dashboard
                if self.dashboard_loader is not None: snapshot=self.dashboard_loader(self.root,self.sha)
                else:
                    with self.dashboard_cache_lock:
                        if self.dashboard_cache is None: self.dashboard_cache=dashboard.Cache()
                        cache=self.dashboard_cache
                    snapshot=cache.load(self.root,self.sha)
                refuse_unless(snapshot.get("repoSha")==self.sha,"DASHBOARD_INVENTORY_PIN_MISMATCH")
            if action=="acquire":
                row=raw["candidate"]
                refuse_unless(valid_candidate_fields(row),"INVALID_CLAIM_SCOPE_FIELDS")
                candidate=plan.scope(self.root,row)
                refuse_unless(candidate["owner"]==owner and candidate["domain"] in domains and candidate["authorization"]=="confirmed","OWNER_SCOPE_NOT_AUTHORIZED")
                refuse_unless(not candidate["dependencies"],"DEPENDENCY_REQUIRES_CLEARANCE")
                stored=dict(plan.scope(self.root,row,claim=True),scopeConfirmed=True)
                payload=json.dumps(stored,ensure_ascii=True,separators=(",",":"))
                refuse_unless(len(payload.encode("ascii"))<=REQUEST_LIMIT,"NORMALIZED_SCOPE_TOO_LARGE")
                refuse_unless(self.verify(self.root,self.index,self.sha,candidate) is True,"CANONICAL_TASK_OR_SEMANTIC_SCOPE_NOT_VERIFIED")
            elif action=="snapshot-page":
                refuse_unless(isinstance(raw["snapshotDigest"],str) and SNAPSHOT_DIGEST.fullmatch(raw["snapshotDigest"])
                              and type(raw["pageIndex"]) is int and 0<=raw["pageIndex"]<plan.MAX_CLAIMS,
                              "CLAIMS_SNAPSHOT_PAGE_REQUEST_INVALID")
            elif action=="release":
                refuse_unless(isinstance(raw["claimId"],str) and CLAIM_ID.fullmatch(raw["claimId"]),"EXACT_CLAIM_ID_REQUIRED")
                task_id=plan.exact_id(raw["id"])
            db=self.connect()
            try:
                db.execute("BEGIN" if action in ("dashboard","snapshot","snapshot-page") else "BEGIN IMMEDIATE")
                # The durable registry is the sole authority: even identical
                # independently generated plans are serialized and rechecked.
                identity(self.root,self.sha)
                active=self._active(db)
                if action=="dashboard":
                    db.commit()  # release read snapshot before rendering/projection
                    return dashboard.join(snapshot,active,self.sha,REPO_ID)
                if action in ("snapshot","snapshot-page"):
                    header=snapshot_header(self.sha,owner,active)
                    if action=="snapshot":result=header
                    else:
                        refuse_unless(raw["snapshotDigest"]==header["snapshotDigest"],"CLAIMS_SNAPSHOT_CHANGED")
                        page=raw["pageIndex"]
                        refuse_unless(page<header["pageCount"],"CLAIMS_SNAPSHOT_PAGE_REQUEST_INVALID")
                        result=dict(header,status="CLAIMS_SNAPSHOT_PAGE",pageIndex=page,claims=[active[page]])
                        refuse_unless(len(json.dumps(result,ensure_ascii=True,separators=(",",":")).encode("ascii"))<=min(SNAPSHOT_PAGE_LIMIT,RESPONSE_LIMIT),"CLAIMS_SNAPSHOT_PAGE_BOUND")
                elif action=="list":
                    result={"status":"CLAIMS_COMPLETE","claims":active,"claimsComplete":True,"repoSha":self.sha,"repository":REPO_ID}
                elif action=="release":
                    matches=[c for c in active if c["claimId"]==raw["claimId"] and c["id"]==task_id and c["owner"]==owner]
                    refuse_unless(len(matches)==1,"EXACT_OWNER_CLAIM_NOT_FOUND")
                    db.execute("DELETE FROM claims WHERE claim_id=?",(raw["claimId"],))
                    result={"status":"RELEASED","claimId":raw["claimId"],"id":task_id,"repoSha":self.sha}
                else:
                    for row in active:
                        reason=plan.conflict(candidate,row)
                        if reason:
                            return hold(reason,conflictsWithId=row["id"])
                    refuse_unless(len(active)<plan.MAX_CLAIMS,"CLAIM_CAPACITY_REACHED")
                    claim_id=uuid.uuid4().hex
                    # Validate again under the transaction in case a scope path
                    # was replaced by a link while canonical evidence was read.
                    refuse_unless(plan.scope(self.root,raw["candidate"])==candidate,"SCOPE_CHANGED_DURING_ACQUIRE")
                    db.execute("INSERT INTO claims VALUES (?,?)",(claim_id,payload))
                    result={"status":"ACQUIRED","claimId":claim_id,"id":candidate["id"],"owner":owner,"repoSha":self.sha}
                db.commit()
                return result
            finally:
                db.close()
        except plan.Refusal as exc:
            return hold(str(exc))
        except (ValueError,TypeError,KeyError,OSError,sqlite3.Error,RecursionError):
            return hold("REGISTRY_OR_CANONICAL_EVIDENCE_UNAVAILABLE")


class Handler(BaseHTTPRequestHandler):
    protocol_version="HTTP/1.0"
    def setup(self):
        super().setup()
        self.connection.settimeout(15)
    def log_message(self,*_):
        pass  # no body, credential, URI or client IP logs
    def _send(self,result,code=200):
        body=json.dumps(result,ensure_ascii=False,separators=(",",":")).encode("utf-8")
        if len(body)>RESPONSE_LIMIT:
            body=b'{"status":"HOLD","reason":"COMPLETE_LIST_OUTPUT_BOUND"}'
        self.send_response(code)
        self.send_header("Content-Type","application/json")
        self.send_header("Content-Length",str(len(body)))
        self.send_header("Cache-Control","no-store")
        self.end_headers()
        self.wfile.write(body)
    def _payload(self,limit):
        lengths=self.headers.get_all("Content-Length",[])
        refuse_unless(len(lengths)==1 and lengths[0].isdigit() and len(lengths[0])<=8 and not self.headers.get("Transfer-Encoding") and self.headers.get("Content-Type")=="application/json","INVALID_REQUEST_FRAMING")
        size=int(lengths[0]); refuse_unless(0<size<=limit,"INPUT_TOO_LARGE")
        payload=self.rfile.read(size);refuse_unless(len(payload)==size,"INVALID_REQUEST_FRAMING")
        return read_json(payload,limit)
    def do_POST(self):
        try:
            if self.path=="/v1/enroll":
                if self.server.enrollment_ca is None:
                    self._send(hold("ENROLLMENT_DISABLED"),404);return
                if not self.server.enrollment_limiter.allow(self.client_address[0]):
                    self._send(hold("ENROLL_RATE_LIMITED"),429);return
                import pairing
                self._send(pairing.redeem(self.server.claims,self._payload(pairing.MAX_REQUEST),self.server.enrollment_ca));return
            if self.path!=ROUTE:
                self._send(hold("UNKNOWN_ENDPOINT"),404); return
            if self.headers.get_all("Authorization",[])==[] or len(self.headers.get_all("Authorization"))!=1 or len(self.headers.get_all("X-Forge-Owner",[]))!=1:
                self._send(hold("AUTHENTICATION_REQUIRED"),401); return
            owner=self.headers.get("X-Forge-Owner")
            auth=self.headers.get("Authorization","")
            secret=auth[7:] if auth.startswith("Bearer ") else ""
            if self.server.claims.authenticate(owner,secret) is None:
                self._send(hold("AUTHENTICATION_REQUIRED"),401); return
            result=self.server.claims.request(owner,secret,self._payload(REQUEST_LIMIT))
            if result.get("status")=="CLAIMS_COMPLETE":
                result["enrollmentEnabled"]=self.server.enrollment_ca is not None
            self._send(result)
        except (ValueError,UnicodeError,TimeoutError,RecursionError):
            self._send(hold("INVALID_OR_UNBOUNDED_REQUEST"),400)
    def do_GET(self):
        self._send(hold("POST_REQUIRED"),405)


class BoundedServer(ThreadingHTTPServer):
    # A coordinator cannot flood this process with unlimited worker threads.
    def __init__(self,*args,**kwargs):
        self.slots=threading.BoundedSemaphore(12)
        super().__init__(*args,**kwargs)
    def get_request(self):
        client,address=super().get_request()
        client.settimeout(8)
        if getattr(self,"tls_context",None):
            try: client=self.tls_context.wrap_socket(client,server_side=True)
            except BaseException:
                client.close(); raise
        return client,address
    def process_request(self,request,address):
        if not self.slots.acquire(blocking=False):
            self.shutdown_request(request); return
        try:
            super().process_request(request,address)
        except BaseException:
            self.slots.release(); raise
    def process_request_thread(self,request,address):
        try: super().process_request_thread(request,address)
        finally: self.slots.release()
    def handle_error(self,*_):
        pass


def make_server(claims,bind="127.0.0.1",port=8765,cert=None,key=None,enrollment_ca=None):
    refuse_unless((cert is None)==(key is None),"TLS_CERT_AND_KEY_REQUIRED")
    refuse_unless(bind in LOOPBACK or (cert is not None and key is not None),"LAN_REQUIRES_TLS")
    context=None
    ca_bundle=None; limiter=None
    if enrollment_ca is not None:
        refuse_unless(cert is not None and key is not None,"ENROLLMENT_REQUIRES_TLS")
        import pairing
        ca_bundle=pairing.public_ca(outside_repo(enrollment_ca,claims.root,secret=True));limiter=pairing.Limiter()
    if cert is not None:
        context=ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER); context.minimum_version=ssl.TLSVersion.TLSv1_2
        context.load_cert_chain(str(outside_repo(cert,claims.root,secret=True)),str(outside_repo(key,claims.root,secret=True)))
    server=BoundedServer((bind,port),Handler)
    server.claims=claims
    server.enrollment_ca=ca_bundle;server.enrollment_limiter=limiter
    try:
        server.tls_context=context
        return server
    except BaseException:
        server.server_close(); raise


def remote(url,owner,secret,request,ca=None,*,leaf_sha256=None,timeout=60):
    try:
        u=urlsplit(url)
        refuse_unless(u.scheme in {"http","https"} and u.hostname and not u.username and not u.password and u.path in ("",ROUTE) and not u.query and not u.fragment,"INVALID_CLAIMS_ENDPOINT")
        refuse_unless(u.scheme=="https" or u.hostname in LOOPBACK,"LAN_REQUIRES_TLS")
        owner_key(owner); token(secret)
        if u.scheme=="https":
            context=ssl.create_default_context(cafile=str(ca) if ca else None)
            context.minimum_version=ssl.TLSVersion.TLSv1_2
            connection=http.client.HTTPSConnection(u.hostname,u.port or 443,timeout=timeout,context=context)
        else:
            connection=http.client.HTTPConnection(u.hostname,u.port or 80,timeout=timeout)
        try:
            if leaf_sha256 is not None:
                refuse_unless(u.scheme=="https" and isinstance(leaf_sha256,str) and re.fullmatch(r"[a-f0-9]{64}",leaf_sha256),"CLAIMS_TLS_PIN_REQUIRED")
                connection.connect()  # Standard CA/hostname validation first.
                actual=hashlib.sha256(connection.sock.getpeercert(binary_form=True)).hexdigest()
                refuse_unless(hmac.compare_digest(actual,leaf_sha256),"CLAIMS_TLS_PIN_MISMATCH")
            body=json.dumps(request,ensure_ascii=True,separators=(",",":")).encode()
            refuse_unless(len(body)<=REQUEST_LIMIT,"INPUT_TOO_LARGE")
            connection.request("POST",ROUTE,body=body,headers={"Content-Type":"application/json","Authorization":"Bearer "+secret,"X-Forge-Owner":owner})
            response=connection.getresponse()
            limit={"snapshot":SNAPSHOT_DESCRIPTOR_LIMIT,"snapshot-page":SNAPSHOT_PAGE_LIMIT}.get(request.get("action"),RESPONSE_LIMIT)
            result=read_json(response.read(limit+1),limit)
            refuse_unless(response.status in (200,400,401,404,405),"UNEXPECTED_CLAIMS_RESPONSE")
            refuse_unless(result.get("status") in ("HOLD","ACQUIRED","RELEASED","CLAIMS_COMPLETE","DASHBOARD_COMPLETE","CLAIMS_SNAPSHOT","CLAIMS_SNAPSHOT_PAGE"),"INVALID_CLAIMS_RESPONSE")
            if result["status"]!="HOLD":
                refuse_unless(result.get("repoSha")==request.get("repoSha"),"SERVER_BASE_SHA_MISMATCH")
                action=request.get("action")
                if action=="dashboard":
                    refuse_unless(result["status"]=="DASHBOARD_COMPLETE" and result.get("claimsComplete") is True and result.get("repository")==REPO_ID and isinstance(result.get("rows"),list) and len(result["rows"])<=5000 and result.get("executionAllowed") is False,"INCOMPLETE_DASHBOARD_RESPONSE")
                elif action=="snapshot":
                    verify_snapshot_header(result,request["repoSha"],owner)
                elif action=="snapshot-page":
                    header={k:v for k,v in result.items() if k in SNAPSHOT_FIELDS};header["status"]="CLAIMS_SNAPSHOT"
                    verify_snapshot_header(header,request["repoSha"],owner)
                    refuse_unless(header["snapshotDigest"]==request["snapshotDigest"],"CLAIMS_SNAPSHOT_CHANGED_OR_PAGE_MISMATCH")
                    verify_snapshot_page(result,header,request["pageIndex"])
                elif action=="list":
                    refuse_unless(result["status"]=="CLAIMS_COMPLETE" and result.get("claimsComplete") is True and result.get("repository")==REPO_ID and isinstance(result.get("claims"),list) and len(result["claims"])<=plan.MAX_CLAIMS,"INCOMPLETE_REGISTRY_RESPONSE")
                else:
                    expected="ACQUIRED" if action=="acquire" else "RELEASED"
                    id=request["candidate"]["id"] if action=="acquire" else request["id"]
                    refuse_unless(result["status"]==expected and result.get("id")==plan.exact_id(id) and isinstance(result.get("claimId"),str) and CLAIM_ID.fullmatch(result["claimId"]),"UNEXPECTED_CLAIM_RECEIPT")
                    refuse_unless((result.get("owner")==owner if action=="acquire" else result["claimId"]==request["claimId"]),"UNEXPECTED_CLAIM_RECEIPT")
            return result
        finally:
            connection.close()
    except plan.Refusal as exc:
        return hold(str(exc))
    except (OSError,ValueError,TypeError,KeyError,http.client.HTTPException,RecursionError):
        # A timed-out acquire may already be durable. Reconcile via list;
        # never retry blindly or proceed with a local fallback.
        return hold("SERVICE_UNAVAILABLE_OR_OUTCOME_UNKNOWN_RECONCILE_LIST")


class SafeParser(argparse.ArgumentParser):
    def error(self,message):
        # Never echo an accidentally pasted pairing code or credential argument.
        self.exit(2,"HOLD: INVALID_CLAIMS_CLI_ARGUMENTS\n")


def main(argv=None):
    p=SafeParser(description=__doc__,allow_abbrev=False)
    p.add_argument("action",choices=["init","serve","preflight","rollover","list","status","check","acquire","release","dashboard","pair-code","pair-status","enroll","rebind","host-release-approved"])
    p.add_argument("--repo",required=True); p.add_argument("--sha",required=True)
    p.add_argument("--db"); p.add_argument("--index"); p.add_argument("--grants"); p.add_argument("--old-sha")
    p.add_argument("--approval-file",help="private host-local exact owner-approved invalidation record; host-release-approved only")
    p.add_argument("--cache-home",help="existing deterministic Forge cache, preflight or rollover only")
    p.add_argument("--auto-update",action="store_true",help="prepare host targets or follow main on enrolled dashboard")
    p.add_argument("--watch-source",help="opt-in host-only trusted checkout for published main polling")
    p.add_argument("--watch-targets",help="existing physical directory of detached exact-sha prepared host checkouts")
    p.add_argument("--watch-cache-home",help="existing deterministic verified cache; --auto-update enables preparation")
    p.add_argument("--watch-seconds",type=int,default=60)
    p.add_argument("--bind",default="127.0.0.1"); p.add_argument("--port",type=int,default=8765)
    p.add_argument("--cert"); p.add_argument("--key"); p.add_argument("--enrollment-ca",help="explicit public CA enables TLS one-time enrollment on host")
    p.add_argument("--owner"); p.add_argument("--ttl",type=int,default=180); p.add_argument("--enroll-dir")
    p.add_argument("--endpoint"); p.add_argument("--auth-file"); p.add_argument("--ca")
    p.add_argument("--claims-config",help="existing ACL-private client-pin.json, for rebind or automatic dashboard")
    p.add_argument("--leaf-sha256",help="optional public exact TLS certificate SHA-256 pin; requires explicit CA")
    p.add_argument("--output",help="dashboard HTML in private auth-file directory"); p.add_argument("--refresh",type=int,default=15); p.add_argument("--once",action="store_true"); p.add_argument("--open",action="store_true")
    raw=list(sys.argv[1:] if argv is None else argv)
    args=p.parse_args(raw); sys.stdout.reconfigure(encoding="utf-8")
    if args.action in ("preflight","rollover","pair-status","host-release-approved"):
        options=[v.split("=",1)[0] for v in raw if v.startswith("--")]
        if len(options)!=len(set(options)): p.error("duplicate rollover option")
        if args.action=="pair-status" and set(options)-{"--repo","--sha","--db","--index","--grants","--owner"}: p.error("unexpected pair status option")
        if args.action=="host-release-approved" and set(options)!={"--repo","--sha","--db","--index","--grants","--approval-file"}: p.error("unexpected host release option")
    if args.action in ("status","check"): args.action="list"
    try:
        watcher=None; watch_registry=None
        watch_flags=[v.split("=",1)[0] for v in raw if v.startswith("--watch-")]
        refuse_unless(len(watch_flags)==len(set(watch_flags)),"DUPLICATE_WATCH_OPTION")
        watch_requested=bool(watch_flags)
        refuse_unless(not watch_requested or (args.action=="serve" and args.watch_source and args.watch_targets
                      and args.watch_cache_home and 15<=args.watch_seconds<=300),"WATCH_EXPLICIT_HOST_SERVE_ONLY")
        auto_client=args.auto_update and args.action=="dashboard"
        refuse_unless(not args.auto_update or watch_requested or (auto_client and args.claims_config and args.cache_home),
                       "AUTO_UPDATE_REQUIRES_WATCH_OR_ENROLLED_DASHBOARD")
        if watch_requested:
            refuse_unless(args.db and args.index and args.grants and not (args.cache_home or args.old_sha or args.auth_file or args.ca or args.endpoint),
                          "WATCH_HOST_ARGUMENTS_REQUIRED")
            from host_watch import HostWatch, enable_safe_git_environment
            enable_safe_git_environment()
            watcher=HostWatch(args.watch_source,args.watch_targets,args.watch_cache_home,args.watch_seconds,prepare=args.auto_update)
            watch_registry=watcher.bootstrap(args.repo,args.sha,args.db,args.index,args.grants)
            root=watch_registry.root
        else: root=identity(args.repo,args.sha)
        refuse_unless(args.action=="dashboard" or not (args.output or args.once or args.open or args.refresh!=15),"DASHBOARD_OPTIONS_ONLY")
        refuse_unless(args.action in ("pair-code","pair-status") or not (args.owner or args.ttl!=180),"PAIR_CODE_OPTIONS_ONLY")
        refuse_unless(args.action!="pair-status" or (args.owner and args.ttl==180 and not (args.endpoint or args.auth_file or args.ca or args.cert or args.key or args.enrollment_ca or args.old_sha or args.claims_config or args.enroll_dir or args.leaf_sha256 or args.bind!="127.0.0.1" or args.port!=8765)),"PAIR_STATUS_HOST_ARGUMENTS_ONLY")
        refuse_unless(args.action in ("pair-code","serve") or not args.enrollment_ca,"ENROLLMENT_CA_ONLY_FOR_HOST")
        refuse_unless(args.action=="enroll" or not args.enroll_dir,"ENROLL_DIRECTORY_ONLY_FOR_CLIENT")
        refuse_unless(not args.leaf_sha256 or (args.action in ("list","acquire","release","dashboard") and args.ca),"CLAIMS_TLS_PIN_CLIENT_CA_REQUIRED")
        refuse_unless(auto_client or args.action=="rebind" or not args.claims_config,"CLAIMS_CONFIG_ONLY_FOR_REBIND")
        refuse_unless(bool(args.approval_file)==(args.action=="host-release-approved"),"HOST_RELEASE_APPROVAL_FILE_ONLY")
        refuse_unless(auto_client or args.cache_home is None or (bool(args.cache_home) and args.action in ("preflight","rollover") and args.index is None),"CACHE_HOME_ONLY_FOR_ROLLOVER_WITHOUT_INDEX")
        if args.action=="rebind":
            refuse_unless(args.claims_config and args.old_sha and not (args.endpoint or args.auth_file or args.ca or args.db or args.index or args.grants or args.cert or args.key or args.bind!="127.0.0.1" or args.port!=8765),"REBIND_CONFIG_AND_EXACT_SHAS_ONLY")
            from claims_client import rebind
            result=rebind(root,args.old_sha,args.sha,args.claims_config)
        elif args.action=="enroll":
            refuse_unless(args.enroll_dir and not (args.endpoint or args.auth_file or args.ca or args.db or args.index or args.grants or args.cert or args.key or args.old_sha),"ENROLL_CLIENT_ARGUMENTS_REQUIRED")
            refuse_unless(sys.stdin.isatty(),"INTERACTIVE_NO_ECHO_REQUIRED")
            import pairing
            try:
                with warnings.catch_warnings():
                    warnings.simplefilter("error",getpass.GetPassWarning)
                    code=getpass.getpass("One-time Forge pairing string (no echo): ").strip()
            except getpass.GetPassWarning: plan.fail("INTERACTIVE_NO_ECHO_REQUIRED")
            result=pairing.enroll(code,root,args.sha,args.enroll_dir)
        elif args.action in ("init","serve","preflight","rollover","pair-code","pair-status","host-release-approved"):
            refuse_unless(args.db and (args.index or args.cache_home) and args.grants and not (args.auth_file or args.ca) and (args.action=="pair-code" or not args.endpoint),"HOST_ARGUMENTS_REQUIRED")
            refuse_unless((args.old_sha is not None)==(args.action in ("preflight","rollover")),"OLD_SHA_ONLY_FOR_ROLLOVER")
            refuse_unless(args.action!="preflight" or args.cache_home,"PREFLIGHT_REQUIRES_DETERMINISTIC_CACHE")
            refuse_unless(args.action not in ("preflight","rollover") or not (args.cert or args.key or args.bind!="127.0.0.1" or args.port!=8765),"ROLLOVER_HOST_ARGUMENTS_ONLY")
            graph_sha=None
            if args.cache_home: args.index,graph_sha=resolve_rollover_index(root,args.sha,args.cache_home)
            index_verify=verified_index_pin if graph_sha is None else lambda r,i,s: verified_index_pin(r,i,s,expected_graph=graph_sha)
            registry=watch_registry if watch_registry is not None else Claims(root,args.sha,args.db,args.index,grants(file_json(args.grants,root)),index_verify=index_verify)
            if args.action=="init":
                registry.initialize(); result={"status":"INITIALIZED","repoSha":args.sha}
            elif args.action in ("preflight","rollover"):
                result=registry.rollover_preflight(args.old_sha) if args.action=="preflight" else registry.rollover(args.old_sha)
                if graph_sha is not None:
                    result.update(index=str(registry.index),graphSha256=graph_sha)
            elif args.action=="host-release-approved":
                import pairing
                from claims_client import private_verifier,ClientRefusal
                path=outside_repo(args.approval_file,root,secret=True)
                refuse_unless(path.parent==registry.db.parent,"HOST_RELEASE_APPROVAL_SAME_PRIVATE_DIRECTORY_REQUIRED")
                try:private_verifier(path.parent,root,pairing)(path)
                except ClientRefusal:plan.fail("HOST_RELEASE_APPROVAL_FILE_NOT_PRIVATE")
                result=registry.host_release_approved(file_json(path,root))
            elif args.action=="pair-status":
                import pairing
                result=pairing.pair_status(registry,args.owner)
            elif args.action=="pair-code":
                refuse_unless(args.owner and args.endpoint and args.cert and args.enrollment_ca and not args.key,"PAIR_HOST_ARGUMENTS_REQUIRED")
                refuse_unless(sys.stdout.isatty() and sys.stdin.isatty(),"PAIR_CODE_LOCAL_INTERACTIVE_CONSOLE_REQUIRED")
                import pairing
                code=pairing.host_pair(registry,args.owner,args.endpoint,outside_repo(args.cert,root,secret=True),outside_repo(args.enrollment_ca,root,secret=True),args.ttl)
                print(code,flush=True)  # local interactive display only; never redirected logs/API
                return 0
            else:
                # Opt-in watcher was bootstrapped from the durable registry pin
                # before requiring a potentially retired old checkout/index.
                # Validate existing registry before accepting any network request.
                db=registry.connect()
                try: registry._active(db)
                finally: db.close()
                with make_server(registry,args.bind,args.port,args.cert,args.key,args.enrollment_ca) as server:
                    print(json.dumps({"status":"SERVING","repoSha":registry.sha,"tls":args.cert is not None}),flush=True)
                    if watcher is not None:
                        watcher.start(server,lambda result:print(json.dumps(result,ensure_ascii=True,separators=(",",":")),flush=True))
                    try: server.serve_forever()
                    finally:
                        if watcher is not None: watcher.stop()
                return 0
        else:
            if auto_client:
                from claims_client import verify_private
                import pairing
                pin,auth_file,ca_file=verify_private(args.claims_config,root,sys.modules[__name__],pairing)
                args.endpoint=args.endpoint or pin["endpoint"]
                args.auth_file=args.auth_file or str(auth_file)
                args.ca=args.ca or str(ca_file)
            refuse_unless(args.endpoint and args.auth_file and not (args.db or args.index or args.grants or args.cert or args.key or args.old_sha),"CLIENT_ARGUMENTS_REQUIRED")
            auth=file_json(args.auth_file,root); refuse_unless(set(auth)=={"owner","token"},"INVALID_CLIENT_AUTH_FILE")
            request={"schemaVersion":1,"repository":REPO_ID,"repoSha":args.sha,"action":args.action}
            if args.action not in ("list","dashboard"):
                raw=read_json(sys.stdin.buffer.read(REQUEST_LIMIT+1))
                refuse_unless(set(raw)==({"candidate"} if args.action=="acquire" else {"id","claimId"}),"INVALID_CLIENT_REQUEST")
                request.update(raw)
            owner=owner_key(auth["owner"]); secret=token(auth["token"])
            ca=outside_repo(args.ca,root,secret=True) if args.ca else None
            if args.action=="dashboard":
                import dashboard
                auth_path=outside_repo(args.auth_file,root,secret=True)
                output=outside_repo(args.output or str(auth_path.parent/"forge-dashboard.html"),root)
                refuse_unless(output.parent==auth_path.parent,"DASHBOARD_OUTPUT_REQUIRES_PRIVATE_AUTH_DIRECTORY")
                def fetch():
                    return remote(args.endpoint,owner,secret,request,ca,leaf_sha256=args.leaf_sha256)
                if auto_client:
                    from host_watch import enable_safe_git_environment,follow_client
                    enable_safe_git_environment()
                    def enrolled(action,sha,pin):
                        refuse_unless(pin["owner"]==owner and pin["endpoint"].rstrip("/")==args.endpoint.rstrip("/")
                                      and ca==Path(args.claims_config).parent/"ca.pem"
                                      and auth_path==Path(args.claims_config).parent/pin["authFile"]
                                      and (not args.leaf_sha256 or args.leaf_sha256==pin["leafSha256"]),
                                      "CLIENT_ENROLLMENT_MISMATCH")
                        return remote(args.endpoint,owner,secret,dict(request,action=action,repoSha=sha),ca,
                                      leaf_sha256=pin["leafSha256"])
                    def fetch():
                        try: return follow_client(root,args.claims_config,args.cache_home,enrolled)
                        except plan.Refusal as exc: return hold(str(exc))
                        except (ValueError,OSError,subprocess.SubprocessError): return hold("CLIENT_UPDATE_UNVERIFIED")
                result=dashboard.view_loop(fetch,output,refresh=args.refresh,once=args.once,open_browser=args.open)
            else: result=remote(args.endpoint,owner,secret,request,ca,leaf_sha256=args.leaf_sha256)
    except plan.Refusal as exc:
        result=hold(str(exc))
    except (ValueError,TypeError,OSError,sqlite3.Error,RecursionError,subprocess.SubprocessError):
        result=hold("INVALID_CONFIGURATION_OR_SERVICE_UNAVAILABLE")
    except KeyboardInterrupt:
        if args.action=="host-release-approved":
            result=hold("HOST_RELEASE_INTERRUPTED_RECONCILE_RECEIPT")
        elif args.action!="rebind":
            return 0
        else:result=hold("CLAIMS_REBIND_INTERRUPTED_CHECK_CONFIG")
    print(json.dumps(result,ensure_ascii=True,separators=(",",":")))
    return 2 if result["status"]=="HOLD" else 0


if __name__=="__main__":
    raise SystemExit(main())
