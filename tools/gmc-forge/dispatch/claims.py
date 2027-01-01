"""Explicit, authenticated central claims (no agent launch or task completion)."""
from __future__ import annotations

import argparse
import base64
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
import stat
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
# Experimental protocol v2. A group is ONE registry reservation with a
# discriminator deliberately invalid as an ordinary v1 scope. Its member IDs
# are real task IDs; groupClaimId is not a task ID. No expiry or publishing.
REGISTRY_ORDINARY_VERSION=1
REGISTRY_ADOPTED_VERSION=2
GROUP_SCHEMA_VERSION=2
GROUP_KIND="acceptance-group"
GROUP_HEADER_FIELDS={"status","schemaVersion","repository","repoSha","owner","snapshotDigest",
                     "reservationCount","taskCount","pageCount","pageSize","claimsComplete"}
GROUP_RECEIPT_FIELDS={"status","schemaVersion","repository","repoSha","owner","groupClaimId","memberIds","receiptDigest"}
HOST_GROUP_REVIEW_FIELDS={"status","schemaVersion","repository","repoSha","owner","groupClaimId","memberIds",
                          "receiptDigest","authorizationId","configDigest","candidateDigest"}
GROUP_RECEIPT_SCHEMA={
    "group_host_reviews":("table","CREATE TABLE group_host_reviews (authorization_id TEXT PRIMARY KEY NOT NULL, claim_id TEXT UNIQUE NOT NULL, receipt TEXT NOT NULL)"),
    "group_host_reviews_no_update":("trigger","CREATE TRIGGER group_host_reviews_no_update BEFORE UPDATE ON group_host_reviews BEGIN SELECT RAISE(ABORT,'immutable host group review'); END"),
    "group_host_reviews_no_delete":("trigger","CREATE TRIGGER group_host_reviews_no_delete BEFORE DELETE ON group_host_reviews BEGIN SELECT RAISE(ABORT,'immutable host group review'); END"),
    "group_host_reviews_no_replace":("trigger","CREATE TRIGGER group_host_reviews_no_replace BEFORE INSERT ON group_host_reviews WHEN EXISTS (SELECT 1 FROM group_host_reviews WHERE authorization_id=NEW.authorization_id OR claim_id=NEW.claim_id) BEGIN SELECT RAISE(ABORT,'consumed host group review'); END")}

for _table in ("group_acquire_receipts","group_cancel_receipts"):
    GROUP_RECEIPT_SCHEMA[_table]=("table",f"CREATE TABLE {_table} (claim_id TEXT PRIMARY KEY NOT NULL, receipt TEXT NOT NULL)")
    for _action in ("update","delete"):
        GROUP_RECEIPT_SCHEMA[f"{_table}_no_{_action}"]=("trigger",f"CREATE TRIGGER {_table}_no_{_action} BEFORE {_action.upper()} ON {_table} BEGIN SELECT RAISE(ABORT,'immutable group receipt'); END")
    GROUP_RECEIPT_SCHEMA[f"{_table}_no_replace"]=("trigger",f"CREATE TRIGGER {_table}_no_replace BEFORE INSERT ON {_table} WHEN EXISTS (SELECT 1 FROM {_table} WHERE claim_id=NEW.claim_id) BEGIN SELECT RAISE(ABORT,'consumed group receipt'); END")
# Publication stage is host-reviewed only. Experimental acquisition installs
# the generation guards before the group's first durable mutation.
PUBLICATION_SCHEMA={
    "group_registry_generation":("table","CREATE TABLE group_registry_generation (singleton INTEGER PRIMARY KEY CHECK(singleton=1), generation INTEGER NOT NULL CHECK(typeof(generation)='integer' AND generation>=0))"),
    "group_generation_no_delete":("trigger","CREATE TRIGGER group_generation_no_delete BEFORE DELETE ON group_registry_generation BEGIN SELECT RAISE(ABORT,'immutable generation singleton'); END"),
    "group_generation_no_replace":("trigger","CREATE TRIGGER group_generation_no_replace BEFORE INSERT ON group_registry_generation WHEN EXISTS (SELECT 1 FROM group_registry_generation) BEGIN SELECT RAISE(ABORT,'immutable generation singleton'); END"),
    "group_generation_monotone":("trigger","CREATE TRIGGER group_generation_monotone BEFORE UPDATE ON group_registry_generation WHEN NEW.singleton!=OLD.singleton OR NEW.generation!=OLD.generation+1 BEGIN SELECT RAISE(ABORT,'nonmonotone generation'); END")}
for _table in ("group_publication_prepares","group_publication_attempts","group_publication_terminals"):
    PUBLICATION_SCHEMA[_table]=("table",f"CREATE TABLE {_table} (claim_id TEXT PRIMARY KEY NOT NULL, receipt TEXT NOT NULL)")
    for _action in ("update","delete"):
        PUBLICATION_SCHEMA[f"{_table}_no_{_action}"]=("trigger",f"CREATE TRIGGER {_table}_no_{_action} BEFORE {_action.upper()} ON {_table} BEGIN SELECT RAISE(ABORT,'immutable publication receipt'); END")
    PUBLICATION_SCHEMA[f"{_table}_no_replace"]=("trigger",f"CREATE TRIGGER {_table}_no_replace BEFORE INSERT ON {_table} WHEN EXISTS (SELECT 1 FROM {_table} WHERE claim_id=NEW.claim_id) BEGIN SELECT RAISE(ABORT,'consumed publication receipt'); END")
for _table,_actions in (("claims",("insert","update","delete")),("registry",("update",)),
                         ("group_publication_prepares",("insert",)),("group_publication_terminals",("insert",))):
    for _action in _actions:
        _name=f"group_generation_{_table}_{_action}"
        PUBLICATION_SCHEMA[_name]=("trigger",f"CREATE TRIGGER {_name} AFTER {_action.upper()} ON {_table} BEGIN UPDATE group_registry_generation SET generation=generation+1 WHERE singleton=1; SELECT CASE WHEN changes()!=1 THEN RAISE(ABORT,'generation unavailable') END; END")
REGISTRY_ADOPTION_SCHEMA={
    "group_registry_adoption":("table","CREATE TABLE group_registry_adoption (singleton INTEGER PRIMARY KEY CHECK(singleton=1), receipt TEXT NOT NULL)"),
    "group_registry_adoption_no_update":("trigger","CREATE TRIGGER group_registry_adoption_no_update BEFORE UPDATE ON group_registry_adoption BEGIN SELECT RAISE(ABORT,'immutable registry adoption'); END"),
    "group_registry_adoption_no_delete":("trigger","CREATE TRIGGER group_registry_adoption_no_delete BEFORE DELETE ON group_registry_adoption BEGIN SELECT RAISE(ABORT,'immutable registry adoption'); END"),
    "group_registry_adoption_no_replace":("trigger","CREATE TRIGGER group_registry_adoption_no_replace BEFORE INSERT ON group_registry_adoption WHEN EXISTS (SELECT 1 FROM group_registry_adoption) BEGIN SELECT RAISE(ABORT,'consumed registry adoption'); END"),
    "group_registry_version_no_downgrade":("trigger","CREATE TRIGGER group_registry_version_no_downgrade BEFORE UPDATE OF version ON registry WHEN OLD.version=2 AND NEW.version!=2 BEGIN SELECT RAISE(ABORT,'adopted registry downgrade denied'); END"),
    "group_registry_identity_no_delete":("trigger","CREATE TRIGGER group_registry_identity_no_delete BEFORE DELETE ON registry WHEN OLD.version=2 BEGIN SELECT RAISE(ABORT,'adopted registry deletion denied'); END"),
    "group_registry_identity_no_replace":("trigger","CREATE TRIGGER group_registry_identity_no_replace BEFORE INSERT ON registry WHEN EXISTS (SELECT 1 FROM registry WHERE version=2) BEGIN SELECT RAISE(ABORT,'adopted registry replacement denied'); END")}
LISTENER_WITNESS_FIELDS={"repository","repoSha","registryVersion","registryIdentityDigest","registryRowsDigest","grantsDigest","runtimeSha"}
ADOPTION_RECEIPT_FIELDS={"status","schemaVersion","repository","repoSha","previousVersion","registryVersion","authorizationId",
                         "configDigest","listenerWitness","ordinaryClaimCount","generationBefore","generationAfter","receiptDigest"}
PREPARE_FIELDS={"status","schemaVersion","repository","repoSha","owner","groupClaimId","memberIds","receiptDigest",
                "targetRepoSha","targetTree","authorizationId","approvalDigest","memberEvidence","documentProofDigest",
                "frozenGeneration","frozenRowsDigest","prepareDigest"}
ATTEMPT_FIELDS={"status","schemaVersion","repository","repoSha","targetRepoSha","owner","groupClaimId",
                "receiptDigest","prepareDigest","attemptDigest"}
GROUP_HISTORY_BOUND=1024
TERMINAL_FIELDS={"status","schemaVersion","repository","repoSha","previousRepoSha","owner","groupClaimId","memberIds",
                 "receiptDigest","prepareDigest","targetTree","documentProofDigest","memberEvidence","authorizationId",
                 "approvalDigest","generationBefore","generationAfter","previousRowsDigest","remainingRowsDigest",
                 "targetRepoSha","attemptDigest"}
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



def group_receipt_schema(db,*,create=False):
    found={name:(kind,sql) for kind,name,sql in db.execute(
        "SELECT type,name,sql FROM sqlite_master WHERE name IN ("+",".join("?" for _ in GROUP_RECEIPT_SCHEMA)+")",tuple(GROUP_RECEIPT_SCHEMA))}
    if found:
        refuse_unless(found==GROUP_RECEIPT_SCHEMA,"GROUP_RECEIPT_SCHEMA_MISMATCH")
        return True
    if create:
        for _,sql in GROUP_RECEIPT_SCHEMA.values():db.execute(sql)
    return create


def publication_schema(db,*,create=False):
    found={name:(kind,sql) for kind,name,sql in db.execute(
        "SELECT type,name,sql FROM sqlite_master WHERE name IN ("+",".join("?" for _ in PUBLICATION_SCHEMA)+")",tuple(PUBLICATION_SCHEMA))}
    if found:
        refuse_unless(found==PUBLICATION_SCHEMA,"GROUP_PUBLICATION_SCHEMA_MISMATCH")
        publication_generation(db)
        return True
    if create:
        for _,sql in PUBLICATION_SCHEMA.values():db.execute(sql)
        db.execute("INSERT INTO group_registry_generation VALUES (1,0)")
    return create


def publication_generation(db):
    rows=db.execute("SELECT singleton,generation FROM group_registry_generation").fetchall()
    refuse_unless(len(rows)==1 and rows[0][0]==1 and type(rows[0][1]) is int and 0<=rows[0][1]<2**63,
                  "GROUP_PUBLICATION_GENERATION_UNVERIFIED")
    return rows[0][1]


def registry_identity_digest(path):
    # Stable physical file identity; no database byte hash and no content
    # read. Replacement/copy/restore/move requires separately reviewed recovery.
    p=Path(path)
    refuse_unless(p.is_absolute() and p.resolve(strict=True)==p and not p.is_symlink()
                  and not getattr(p,"is_junction",lambda:False)(),"REGISTRY_PHYSICAL_IDENTITY_UNVERIFIED")
    info=p.stat(follow_symlinks=False)
    refuse_unless(stat.S_ISREG(info.st_mode) and type(info.st_dev) is int and type(info.st_ino) is int and info.st_ino>0,
                  "REGISTRY_PHYSICAL_IDENTITY_UNVERIFIED")
    return value_digest({"repository":REPO_ID,"path":str(p),"device":str(info.st_dev),"fileId":str(info.st_ino)})


def registry_adoption_schema(db,*,create=False):
    found={name:(kind,sql) for kind,name,sql in db.execute(
        "SELECT type,name,sql FROM sqlite_master WHERE name IN ("+",".join("?" for _ in REGISTRY_ADOPTION_SCHEMA)+")",
        tuple(REGISTRY_ADOPTION_SCHEMA))}
    if found:
        refuse_unless(found==REGISTRY_ADOPTION_SCHEMA,"REGISTRY_ADOPTION_SCHEMA_MISMATCH")
        return True
    if create:
        for _,sql in REGISTRY_ADOPTION_SCHEMA.values():db.execute(sql)
    return create


def verify_listener_witness(value):
    refuse_unless(isinstance(value,dict) and set(value)==LISTENER_WITNESS_FIELDS and value["repository"]==REPO_ID
                  and type(value["registryVersion"]) is int and value["registryVersion"] in (REGISTRY_ORDINARY_VERSION,REGISTRY_ADOPTED_VERSION)
                  and all(isinstance(value[k],str) and plan.SHA.fullmatch(value[k]) for k in ("repoSha","runtimeSha"))
                  and all(isinstance(value[k],str) and SNAPSHOT_DIGEST.fullmatch(value[k])
                          for k in ("registryIdentityDigest","registryRowsDigest","grantsDigest")),
                  "REGISTRY_LISTENER_WITNESS_UNVERIFIED")
    return value


def verify_registry_adoption(record):
    refuse_unless(isinstance(record,dict) and set(record)==ADOPTION_RECEIPT_FIELDS
                  and record["status"]=="GROUP_REGISTRY_V2_ADOPTED" and type(record["schemaVersion"]) is int
                  and record["schemaVersion"]==GROUP_SCHEMA_VERSION and record["repository"]==REPO_ID
                  and type(record["previousVersion"]) is int and record["previousVersion"]==REGISTRY_ORDINARY_VERSION
                  and type(record["registryVersion"]) is int and record["registryVersion"]==REGISTRY_ADOPTED_VERSION
                  and isinstance(record["authorizationId"],str) and HOST_APPROVAL_ID.fullmatch(record["authorizationId"])
                  and all(isinstance(record[k],str) and SNAPSHOT_DIGEST.fullmatch(record[k]) for k in ("configDigest","receiptDigest"))
                  and type(record["ordinaryClaimCount"]) is int and 0<=record["ordinaryClaimCount"]<=plan.MAX_CLAIMS
                  and type(record["generationBefore"]) is int and type(record["generationAfter"]) is int
                  and record["generationBefore"]==0 and record["generationAfter"]==1,
                  "REGISTRY_ADOPTION_RECEIPT_UNVERIFIED")
    witness=verify_listener_witness(record["listenerWitness"])
    refuse_unless(witness["registryVersion"]==REGISTRY_ORDINARY_VERSION and record["repoSha"]==witness["repoSha"]
                  and value_digest({k:v for k,v in record.items() if k!="receiptDigest"})==record["receiptDigest"],
                  "REGISTRY_ADOPTION_RECEIPT_UNVERIFIED")
    return record


def registry_adoption_history(db,path):
    if not registry_adoption_schema(db):return None
    rows=db.execute("SELECT singleton,receipt FROM group_registry_adoption").fetchall()
    refuse_unless(len(rows)==1 and rows[0][0]==1 and isinstance(rows[0][1],str),"REGISTRY_ADOPTION_RECEIPT_UNVERIFIED")
    record=verify_registry_adoption(read_json(rows[0][1].encode("utf-8")))
    refuse_unless(record["listenerWitness"]["registryIdentityDigest"]==registry_identity_digest(path),
                  "REGISTRY_ADOPTION_PHYSICAL_IDENTITY_CHANGED")
    return record


def registry_header(db,path,expected_sha=None,reason="REGISTRY_IDENTITY_MISMATCH"):
    rows=db.execute("SELECT singleton,repo,sha,version FROM registry").fetchall()
    refuse_unless(len(rows)==1 and rows[0][0:2]==(1,REPO_ID) and isinstance(rows[0][2],str)
                  and plan.SHA.fullmatch(rows[0][2]) and (expected_sha is None or rows[0][2]==expected_sha)
                  and type(rows[0][3]) is int and rows[0][3] in (REGISTRY_ORDINARY_VERSION,REGISTRY_ADOPTED_VERSION),reason)
    sha,version=rows[0][2:]
    if version==REGISTRY_ORDINARY_VERSION:
        refuse_unless(not registry_adoption_schema(db),"REGISTRY_ADOPTION_VERSION_MISMATCH")
    else:
        refuse_unless(registry_adoption_history(db,path) is not None and group_receipt_schema(db)
                      and publication_schema(db),"REGISTRY_ADOPTION_REQUIRED")
    return sha,version


def installed_runtime_sha(installed_repo=None):
    root=Path(installed_repo or Path(__file__).resolve().parents[3]).resolve(strict=True)
    sha=plan.git(root,"rev-parse","--verify","HEAD^{commit}").strip()
    identity(root,sha)
    return sha


def listener_adoption_witness(registry,db,grants_path,*,installed_repo=None):
    # Emitted only by the actual registered listener's startup. No endpoint,
    # credentials, raw paths or claim payloads in the witness.
    _,version=registry_header(db,registry.db,registry.sha)
    grant_path=outside_repo(grants_path,registry.root,secret=True)
    with grant_path.open("rb") as stream:data=stream.read(REQUEST_LIMIT+1)
    refuse_unless(grants(read_json(data))==registry.authorized,"REGISTRY_LISTENER_GRANTS_CHANGED")
    return verify_listener_witness({"repository":REPO_ID,"repoSha":registry.sha,"registryVersion":version,
           "registryIdentityDigest":registry_identity_digest(registry.db),
           "registryRowsDigest":raw_scope_digest(registry._registry_rows(db)),
           "grantsDigest":hashlib.sha256(data).hexdigest(),"runtimeSha":installed_runtime_sha(installed_repo)})


def install_registry_adoption(registry,db,review,before):
    """Private host CAS primitive; caller owns exact reviewed lock/proofs."""
    refuse_unless(registry_header(db,registry.db,registry.sha)[1]==REGISTRY_ORDINARY_VERSION
                  and not group_receipt_schema(db) and not publication_schema(db)
                  and registry._registry_rows(db)==before
                  and all(unit["kind"]=="ordinary" for unit in registry._active_units(db)),
                  "REGISTRY_ADOPTION_REQUIRES_PRISTINE_V1_GROUP_HISTORY")
    witness=verify_listener_witness(review["listenerWitness"])
    refuse_unless(witness["repoSha"]==registry.sha and witness["registryVersion"]==REGISTRY_ORDINARY_VERSION
                  and witness["registryIdentityDigest"]==registry_identity_digest(registry.db)
                  and witness["registryRowsDigest"]==raw_scope_digest(before),"REGISTRY_LISTENER_WITNESS_CHANGED")
    group_receipt_schema(db,create=True);publication_schema(db,create=True);registry_adoption_schema(db,create=True)
    record={"status":"GROUP_REGISTRY_V2_ADOPTED","schemaVersion":GROUP_SCHEMA_VERSION,"repository":REPO_ID,
            "repoSha":registry.sha,"previousVersion":REGISTRY_ORDINARY_VERSION,"registryVersion":REGISTRY_ADOPTED_VERSION,
            "authorizationId":review["authorizationId"],"configDigest":review["configDigest"],"listenerWitness":witness,
            "ordinaryClaimCount":len(before),"generationBefore":0,"generationAfter":1}
    record["receiptDigest"]=value_digest(record)
    verify_registry_adoption(record)
    db.execute("INSERT INTO group_registry_adoption VALUES (1,?)",(exact_json(record),))
    refuse_unless(db.execute("UPDATE registry SET version=? WHERE singleton=1 AND repo=? AND sha=? AND version=?",
                             (REGISTRY_ADOPTED_VERSION,REPO_ID,registry.sha,REGISTRY_ORDINARY_VERSION)).rowcount==1
                  and registry_header(db,registry.db,registry.sha)[1]==REGISTRY_ADOPTED_VERSION
                  and registry_adoption_history(db,registry.db)==record and publication_generation(db)==1
                  and registry._registry_rows(db)==before,"REGISTRY_ADOPTION_WRITE_UNVERIFIED")
    return record


def verify_publication_prepare(record):
    refuse_unless(isinstance(record,dict) and set(record)==PREPARE_FIELDS and record["status"]=="PUBLISH_PENDING"
                  and type(record["schemaVersion"]) is int and record["schemaVersion"]==GROUP_SCHEMA_VERSION
                  and record["repository"]==REPO_ID and all(isinstance(record[k],str) and plan.SHA.fullmatch(record[k])
                    for k in ("repoSha","targetRepoSha","targetTree")) and record["repoSha"]!=record["targetRepoSha"]
                  and isinstance(record["groupClaimId"],str) and CLAIM_ID.fullmatch(record["groupClaimId"])
                  and isinstance(record["authorizationId"],str) and HOST_APPROVAL_ID.fullmatch(record["authorizationId"])
                  and all(isinstance(record[k],str) and SNAPSHOT_DIGEST.fullmatch(record[k])
                    for k in ("receiptDigest","approvalDigest","documentProofDigest","frozenRowsDigest","prepareDigest"))
                  and type(record["frozenGeneration"]) is int and 0<record["frozenGeneration"]<2**63-3,
                  "GROUP_PUBLICATION_PREPARE_UNVERIFIED")
    owner_key(record["owner"])
    ids=record["memberIds"]
    evidence=record["memberEvidence"]
    refuse_unless(isinstance(ids,list) and 2<=len(ids)<=plan.MAX_BATCH
                  and all(isinstance(x,str) and plan.NUMBERED_ACCEPTANCE.fullmatch(x) and plan.exact_id(x)==x for x in ids)
                  and ids==sorted(set(ids)) and isinstance(evidence,list) and len(evidence)==len(ids),
                  "GROUP_PUBLICATION_PREPARE_UNVERIFIED")
    for id,row in zip(ids,evidence):
        refuse_unless(isinstance(row,dict) and set(row)=={"id","criterionBlockSha256","evidenceSha256"} and row["id"]==id
                      and all(isinstance(row[k],str) and SNAPSHOT_DIGEST.fullmatch(row[k]) for k in ("criterionBlockSha256","evidenceSha256")),
                      "GROUP_PUBLICATION_EVIDENCE_UNVERIFIED")
    refuse_unless(value_digest({k:v for k,v in record.items() if k!="prepareDigest"})==record["prepareDigest"],
                  "GROUP_PUBLICATION_PREPARE_DIGEST_MISMATCH")
    return record


def pending_publication(db):
    if not publication_schema(db):return None
    rows=db.execute("SELECT claim_id,receipt FROM group_publication_prepares p WHERE NOT EXISTS (SELECT 1 FROM group_publication_terminals t WHERE t.claim_id=p.claim_id) LIMIT 2").fetchall()
    refuse_unless(len(rows)<=1,"GROUP_PUBLICATION_MULTIPLE_PENDING")
    if not rows:return None
    cid,text=rows[0]
    value=verify_publication_prepare(read_json(text.encode("utf-8")))
    refuse_unless(value["groupClaimId"]==cid,"GROUP_PUBLICATION_PREPARE_UNVERIFIED")
    return value


def verify_publication_attempt(attempt,prepare):
    refuse_unless(isinstance(attempt,dict) and set(attempt)==ATTEMPT_FIELDS
                  and attempt["status"]=="PUBLISH_ATTEMPT_RECORDED"
                  and type(attempt["schemaVersion"]) is int and attempt["schemaVersion"]==GROUP_SCHEMA_VERSION
                  and attempt["repository"]==REPO_ID
                  and all(attempt[k]==prepare[k] for k in ("repoSha","targetRepoSha","owner","groupClaimId",
                                                        "receiptDigest","prepareDigest"))
                  and isinstance(attempt["attemptDigest"],str) and SNAPSHOT_DIGEST.fullmatch(attempt["attemptDigest"])
                  and value_digest({k:v for k,v in attempt.items() if k!="attemptDigest"})==attempt["attemptDigest"],
                  "GROUP_PUBLICATION_ATTEMPT_UNVERIFIED")
    return attempt


def publication_attempt(db,prepare):
    if not publication_schema(db):return None
    row=db.execute("SELECT receipt FROM group_publication_attempts WHERE claim_id=?",(prepare["groupClaimId"],)).fetchone()
    return None if row is None else verify_publication_attempt(read_json(row[0].encode("utf-8")),prepare)


def verify_publication_terminal(terminal,prepare,attempt=None):
    status=terminal.get("status") if isinstance(terminal,dict) else None
    published=status=="GROUP_PUBLISHED"
    abort=status=="GROUP_PUBLICATION_ABORTED_NOT_ACCEPTED"
    refuse_unless(isinstance(terminal,dict) and set(terminal)==TERMINAL_FIELDS and (published or abort)
                  and type(terminal["schemaVersion"]) is int and terminal["schemaVersion"]==GROUP_SCHEMA_VERSION
                  and terminal["repository"]==REPO_ID
                  and terminal["repoSha"]==prepare["targetRepoSha" if published else "repoSha"]
                  and terminal["previousRepoSha"]==prepare["repoSha"]
                  and terminal["targetRepoSha"]==prepare["targetRepoSha"]
                  and all(terminal[k]==prepare[k] for k in ("owner","groupClaimId","memberIds","receiptDigest","prepareDigest",
                                                          "targetTree","documentProofDigest","memberEvidence","authorizationId","approvalDigest"))
                  and type(terminal["generationBefore"]) is int and type(terminal["generationAfter"]) is int
                  and 0<=terminal["generationBefore"]<terminal["generationAfter"]<2**63
                  and terminal["generationAfter"]==terminal["generationBefore"]+(3 if published else 2)
                  and terminal["generationBefore"]==prepare["frozenGeneration"]
                  and terminal["previousRowsDigest"]==prepare["frozenRowsDigest"]
                  and all(isinstance(terminal[k],str) and SNAPSHOT_DIGEST.fullmatch(terminal[k]) for k in ("previousRowsDigest","remainingRowsDigest"))
                  and ((published and attempt is not None and terminal["attemptDigest"]==verify_publication_attempt(attempt,prepare)["attemptDigest"])
                       or (abort and attempt is None and terminal["attemptDigest"] is None)),
                  "GROUP_PUBLICATION_TERMINAL_UNVERIFIED")
    return terminal


def verified_acquire_receipt(text,cid):
    value=read_json(text.encode("utf-8"))
    refuse_unless(set(value)==GROUP_RECEIPT_FIELDS and value["status"]=="GROUP_ACQUIRED"
                  and type(value["schemaVersion"]) is int and value["schemaVersion"]==GROUP_SCHEMA_VERSION
                  and value["repository"]==REPO_ID and isinstance(value["repoSha"],str) and plan.SHA.fullmatch(value["repoSha"])
                  and value["groupClaimId"]==cid and isinstance(cid,str) and CLAIM_ID.fullmatch(cid)
                  and isinstance(value["receiptDigest"],str) and SNAPSHOT_DIGEST.fullmatch(value["receiptDigest"]),
                  "GROUP_DURABLE_RECEIPT_UNVERIFIED")
    owner_key(value["owner"])
    ids=value["memberIds"]
    refuse_unless(isinstance(ids,list) and 2<=len(ids)<=plan.MAX_BATCH
                  and all(isinstance(id,str) and plan.NUMBERED_ACCEPTANCE.fullmatch(id) and plan.exact_id(id)==id for id in ids)
                  and ids==sorted(set(ids)),"GROUP_DURABLE_RECEIPT_UNVERIFIED")
    return value


def publication_history(db,cid):
    if not publication_schema(db):return None
    row=db.execute("SELECT receipt FROM group_publication_prepares WHERE claim_id=?",(cid,)).fetchone()
    terminal=db.execute("SELECT receipt FROM group_publication_terminals WHERE claim_id=?",(cid,)).fetchone()
    if row is None:
        refuse_unless(terminal is None,"GROUP_PUBLICATION_ORPHAN_TERMINAL")
        refuse_unless(db.execute("SELECT 1 FROM group_publication_attempts WHERE claim_id=?",(cid,)).fetchone() is None,
                      "GROUP_PUBLICATION_ORPHAN_ATTEMPT")
        return None
    refuse_unless(db.execute("SELECT 1 FROM group_cancel_receipts WHERE claim_id=?",(cid,)).fetchone() is None,
                  "GROUP_PUBLICATION_CANCEL_CONFLICT")
    prepared=verify_publication_prepare(read_json(row[0].encode("utf-8")))
    refuse_unless(prepared["groupClaimId"]==cid,"GROUP_PUBLICATION_PREPARE_UNVERIFIED")
    acquired=db.execute("SELECT receipt FROM group_acquire_receipts WHERE claim_id=?",(cid,)).fetchone()
    refuse_unless(acquired is not None,"GROUP_DURABLE_RECEIPT_UNVERIFIED")
    expected={"status":"GROUP_ACQUIRED","schemaVersion":GROUP_SCHEMA_VERSION,"repository":REPO_ID,
              **{k:prepared[k] for k in ("repoSha","owner","groupClaimId","memberIds","receiptDigest")}}
    refuse_unless(acquired==(exact_json(expected),) and verified_acquire_receipt(acquired[0],cid)==expected,
                  "GROUP_DURABLE_RECEIPT_UNVERIFIED")
    attempt=publication_attempt(db,prepared)
    if terminal is None:return prepared
    return verify_publication_terminal(read_json(terminal[0].encode("utf-8")),prepared,attempt)


def verify_host_group_review(record,authorization_id,claim_id,acquired):
    refuse_unless(isinstance(record,dict) and set(record)==HOST_GROUP_REVIEW_FIELDS
                  and record["status"]=="HOST_REVIEWED_GROUP_RESERVED"
                  and type(record["schemaVersion"]) is int and record["schemaVersion"]==GROUP_SCHEMA_VERSION
                  and record["repository"]==REPO_ID
                  and isinstance(authorization_id,str) and HOST_APPROVAL_ID.fullmatch(authorization_id)
                  and record["authorizationId"]==authorization_id and record["groupClaimId"]==claim_id
                  and all(record[k]==acquired[k] for k in ("repoSha","owner","groupClaimId","receiptDigest","memberIds"))
                  and all(isinstance(record[k],str) and SNAPSHOT_DIGEST.fullmatch(record[k]) for k in ("configDigest","candidateDigest")),
                  "GROUP_HOST_REVIEW_RECEIPT_UNVERIFIED")
    return record


def host_group_reservation_history(db,authorization_id):
    if not group_receipt_schema(db):return None
    review=db.execute("SELECT claim_id,receipt FROM group_host_reviews WHERE authorization_id=?",(authorization_id,)).fetchone()
    if review is None:return None
    cid,text=review
    acquired=db.execute("SELECT receipt FROM group_acquire_receipts WHERE claim_id=?",(cid,)).fetchone()
    refuse_unless(acquired is not None,"GROUP_HOST_REVIEW_RECEIPT_UNVERIFIED")
    return verify_host_group_review(read_json(text.encode("utf-8")),authorization_id,cid,verified_acquire_receipt(acquired[0],cid))


def verify_group_history(db,*,publications):
    # Historical rows participate in determining whether a group's active
    # marker may be absent. Never let a forged/partial terminal hide a claim.
    cancelled=db.execute("SELECT c.claim_id,c.receipt,a.receipt FROM group_cancel_receipts c LEFT JOIN group_acquire_receipts a ON a.claim_id=c.claim_id LIMIT ?",
                         (GROUP_HISTORY_BOUND+1,)).fetchall()
    refuse_unless(len(cancelled)<=GROUP_HISTORY_BOUND,"GROUP_HISTORY_BOUND")
    for cid,text,acquired in cancelled:
        refuse_unless(isinstance(acquired,str) and read_json(text.encode("utf-8"))==dict(verified_acquire_receipt(acquired,cid),status="GROUP_CANCELLED_NOT_ACCEPTED"),
                      "GROUP_DURABLE_RECEIPT_UNVERIFIED")
    host_reviews=db.execute("SELECT authorization_id FROM group_host_reviews LIMIT ?",(GROUP_HISTORY_BOUND+1,)).fetchall()
    refuse_unless(len(host_reviews)<=GROUP_HISTORY_BOUND,"GROUP_HISTORY_BOUND")
    for (aid,) in host_reviews:host_group_reservation_history(db,aid)
    if publications:
        prepares=db.execute("SELECT claim_id FROM group_publication_prepares LIMIT ?",(GROUP_HISTORY_BOUND+1,)).fetchall()
        terminals=db.execute("SELECT claim_id FROM group_publication_terminals LIMIT ?",(GROUP_HISTORY_BOUND+1,)).fetchall()
        attempts=db.execute("SELECT claim_id FROM group_publication_attempts LIMIT ?",(GROUP_HISTORY_BOUND+1,)).fetchall()
        refuse_unless(len(prepares)<=GROUP_HISTORY_BOUND and len(terminals)<=GROUP_HISTORY_BOUND
                      and len(attempts)<=GROUP_HISTORY_BOUND,"GROUP_HISTORY_BOUND")
        ids={r[0] for r in prepares}
        refuse_unless({r[0] for r in terminals}<=ids,"GROUP_PUBLICATION_ORPHAN_TERMINAL")
        refuse_unless({r[0] for r in attempts}<=ids,"GROUP_PUBLICATION_ORPHAN_ATTEMPT")
        for cid in ids:publication_history(db,cid)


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


def exact_json(value):
    return json.dumps(value,ensure_ascii=True,sort_keys=True,separators=(",",":"),allow_nan=False)


def value_digest(value):
    return hashlib.sha256(exact_json(value).encode("ascii")).hexdigest()


CLOSE_MEMBER_FIELDS={"id","claimId","criterionBlockSha256","testedRepoSha","evidenceSha256"}
CLOSE_RECEIPT_FIELDS={"status","repoSha","repository","owner","members","writePaths","receiptDigest","accepted","executionAllowed"}
CLOSE_RECOVERY_PROTOCOL="durable-attempt-v1"
CLOSE_RECOVERY_NONCE="recoveryNonce"
CLOSE_COMMIT_MAX_BYTES=16*1024
CLOSE_ATTEMPT_V1_FIELDS={"receiptDigest","candidateSha","repoSha"}
CLOSE_ATTEMPT_PROOF_FIELDS={"candidateSha","candidateParent","candidateTree","commitProofSha256"}
CLOSE_ATTEMPT_V2_FIELDS=CLOSE_ATTEMPT_V1_FIELDS|CLOSE_ATTEMPT_PROOF_FIELDS
CLOSE_RECOVERY_SCHEMA={
    "acceptance_close_events":("table","CREATE TABLE acceptance_close_events (receipt_digest TEXT NOT NULL, phase TEXT NOT NULL, event TEXT NOT NULL, PRIMARY KEY(receipt_digest,phase))"),
    "acceptance_close_no_update":("trigger","CREATE TRIGGER acceptance_close_no_update BEFORE UPDATE ON acceptance_close_events BEGIN SELECT RAISE(ABORT,'immutable acceptance close event'); END"),
    "acceptance_close_no_delete":("trigger","CREATE TRIGGER acceptance_close_no_delete BEFORE DELETE ON acceptance_close_events BEGIN SELECT RAISE(ABORT,'immutable acceptance close event'); END"),
    "acceptance_close_no_replace":("trigger","CREATE TRIGGER acceptance_close_no_replace BEFORE INSERT ON acceptance_close_events WHEN EXISTS (SELECT 1 FROM acceptance_close_events WHERE receipt_digest=NEW.receipt_digest AND phase=NEW.phase) BEGIN SELECT RAISE(ABORT,'consumed acceptance close event'); END")}


def close_recovery_schema(db,*,create=False):
    found={name:(kind,sql) for kind,name,sql in db.execute("SELECT type,name,sql FROM sqlite_master WHERE name IN (?,?,?,?)",tuple(CLOSE_RECOVERY_SCHEMA))}
    if found:refuse_unless(found==CLOSE_RECOVERY_SCHEMA,"ACCEPTANCE_CLOSE_RECOVERY_SCHEMA_MISMATCH")
    elif create:
        for _,sql in CLOSE_RECOVERY_SCHEMA.values():db.execute(sql)
    return bool(found or create)


def close_event(db,digest,phase):
    if not close_recovery_schema(db):return None
    row=db.execute("SELECT event FROM acceptance_close_events WHERE receipt_digest=? AND phase=?",(digest,phase)).fetchone()
    if row is None:return None
    value=json.loads(row[0]);refuse_unless(exact_json(value)==row[0],"ACCEPTANCE_CLOSE_RECOVERY_EVENT_CHANGED")
    return value


def append_close_event(db,digest,phase,value):
    close_recovery_schema(db,create=True)
    refuse_unless(phase in ("reserve","attempt","terminal") and close_event(db,digest,phase) is None,"ACCEPTANCE_CLOSE_RECOVERY_EVENT_ALREADY_RECORDED")
    record=exact_json(value)
    db.execute("INSERT INTO acceptance_close_events VALUES (?,?,?)",(digest,phase,record))
    refuse_unless(close_event(db,digest,phase)==value,"ACCEPTANCE_CLOSE_RECOVERY_EVENT_UNVERIFIED")


def close_members(rows):
    refuse_unless(isinstance(rows,list) and 1<=len(rows)<=plan.MAX_CLOSE_BATCH,"ACCEPTANCE_CLOSE_BATCH_BOUND")
    for row in rows:
        refuse_unless(isinstance(row,dict) and set(row)==CLOSE_MEMBER_FIELDS and isinstance(row["id"],str)
                      and plan.NUMBERED_ACCEPTANCE.fullmatch(row["id"]) and plan.exact_id(row["id"])==row["id"]
                      and isinstance(row["claimId"],str) and CLAIM_ID.fullmatch(row["claimId"])
                      and isinstance(row["testedRepoSha"],str) and plan.SHA.fullmatch(row["testedRepoSha"])
                      and all(isinstance(row[k],str) and SNAPSHOT_DIGEST.fullmatch(row[k]) for k in ("criterionBlockSha256","evidenceSha256")),
                      "ACCEPTANCE_CLOSE_EXACT_REVIEW_REQUIRED")
    refuse_unless(len({r["id"] for r in rows})==len(rows)==len({r["claimId"] for r in rows}),"ACCEPTANCE_CLOSE_DUPLICATE_MEMBER")
    return sorted(rows,key=lambda row:row["id"])


def close_document_plan(root,sha,members):
    """Use committed canonical parser and byte witnesses; no edits or new checkout."""
    from types import SimpleNamespace
    from host_watch import publication_blob,publication_lines,publication_locators,publication_block_digest
    view=SimpleNamespace(root=root,sha=sha)
    original={path:publication_blob(view,path) for path in plan.ACCEPTANCE_DOCS}
    before={path:publication_lines(blob) for path,(_,blob) in original.items()}
    text={p:v[2] for p,v in before.items()}; loc,issues,anchors=publication_locators(text)
    ids={row["id"] for row in members}; removed={p:set() for p in before}
    refuse_unless(ids<=set(loc),"ACCEPTANCE_CLOSE_CARD_MISSING")
    for row in members:
        item=loc[row["id"]]; detail=item["file"]; lines=text[detail]
        a,z,line,idx=(item[k] for k in ("anchorLine","lastLine","line","indexLine"))
        refuse_unless(item["checkbox"]=="unchecked" and len(item["checks"])==1
                      and publication_block_digest(item,lines)==row["criterionBlockSha256"]
                      and a<line<=z and lines[a-1].strip()==f'<a id="{item["anchor"]}"></a>'
                      and all(not x.strip() for x in lines[a:line-1]+lines[line:z]),"ACCEPTANCE_CLOSE_CRITERION_OR_BLOCK_CHANGED")
        span=set(range(a,z+1)); index="docs/S1_ACCEPTANCE.md"
        refuse_unless(not removed[detail]&span and idx not in removed[index],"ACCEPTANCE_CLOSE_OVERLAPPING_REMOVAL")
        removed[detail].update(span);removed[index].add(idx)
    expected={p:bom+b"".join(line for i,line in enumerate(physical,1) if i not in removed[p])
              for p,(bom,physical,_) in before.items()}
    after={p:publication_lines(blob)[2] for p,blob in expected.items()}; new_loc,new_issues,new_anchors=publication_locators(after)
    def issue_identity(rows):return sorted(exact_json({k:v for k,v in row.items() if k!="line"}) for row in rows)
    refuse_unless(set(new_loc)==set(loc)-ids and new_anchors==anchors-ids and issue_identity(issues)==issue_identity(new_issues),
                  "ACCEPTANCE_CLOSE_CANONICAL_SET_CHANGED")
    for ident,item in new_loc.items():
        prior=loc[ident]
        refuse_unless(all(item[k]==prior[k] for k in ("file","label","anchor","checkbox"))
                      and publication_block_digest(item,after[item["file"]])==publication_block_digest(prior,text[prior["file"]]),
                      "ACCEPTANCE_CLOSE_NONMEMBER_CHANGED")
    return {p:expected[p] for p in expected if removed[p]}


def close_evidence_rows(active,owner,members,*,receipt=None):
    by_id={row["claimId"]:row for row in active}; selected=[]
    for i,member in enumerate(members):
        row=by_id.get(member["claimId"])
        refuse_unless(row is not None and row["id"]==member["id"] and row["owner"]==owner
                      and row["domain"]=="acceptance" and plan.EVIDENCE_ONLY in row["readMechanisms"],"ACCEPTANCE_CLOSE_EXACT_OWNER_EVIDENCE_REQUIRED")
        if receipt is not None and i==0:
            refuse_unless(row["writePaths"]==receipt["writePaths"] and plan.CLOSE_PUBLICATION in row["writeMechanisms"]
                          and plan.CLOSE_BATCH_PREFIX+receipt["receiptDigest"] in row["readMechanisms"],"ACCEPTANCE_CLOSE_EXACT_RESERVATION_REQUIRED")
        else:
            refuse_unless(not row["writePaths"] and plan.CLOSE_PUBLICATION not in row["writeMechanisms"],"ACCEPTANCE_CLOSE_EVIDENCE_NOT_AVAILABLE")
        selected.append(row)
    return selected


def close_receipt(sha,owner,members,paths,nonce=None):
    value={"status":"ACCEPTANCE_CLOSE_RESERVED","repoSha":sha,"repository":REPO_ID,"owner":owner,
           "members":members,"writePaths":sorted(paths),"accepted":False,"executionAllowed":False}
    if nonce is not None:value[CLOSE_RECOVERY_NONCE]=nonce
    value["receiptDigest"]=value_digest(value)
    return value


def verify_close_receipt(value,owner):
    refuse_unless(isinstance(value,dict) and set(value) in (CLOSE_RECEIPT_FIELDS,CLOSE_RECEIPT_FIELDS|{CLOSE_RECOVERY_NONCE}) and value.get("owner")==owner
                  and (CLOSE_RECOVERY_NONCE not in value or (isinstance(value[CLOSE_RECOVERY_NONCE],str) and CLAIM_ID.fullmatch(value[CLOSE_RECOVERY_NONCE])))
                  and isinstance(value.get("repoSha"),str) and plan.SHA.fullmatch(value["repoSha"])
                  and isinstance(value.get("writePaths"),list) and all(isinstance(p,str) for p in value["writePaths"])
                  and {"docs/S1_ACCEPTANCE.md"}<set(value["writePaths"])<=plan.ACCEPTANCE_DOCS,
                  "ACCEPTANCE_CLOSE_EXACT_RECEIPT_REQUIRED")
    members=close_members(value["members"])
    refuse_unless(value==close_receipt(value["repoSha"],owner,members,value["writePaths"],value.get(CLOSE_RECOVERY_NONCE)),"ACCEPTANCE_CLOSE_EXACT_RECEIPT_REQUIRED")
    return value


def close_source_parity(root,sha,member,row):
    tested=member["testedRepoSha"]
    if tested!=sha:
        refuse_unless(plan.git(root,"--no-replace-objects","merge-base",tested,sha).strip()==tested,"ACCEPTANCE_CLOSE_TESTED_SHA_NOT_ANCESTOR")
        args=("--no-replace-objects","--literal-pathspecs","ls-tree","-z")
        old=plan.git(root,*args,tested,"--",*row["readPaths"])
        new=plan.git(root,*args,sha,"--",*row["readPaths"])
        refuse_unless(old==new and len(new.rstrip("\0").split("\0"))==len(row["readPaths"]),"ACCEPTANCE_CLOSE_TESTED_SOURCE_CHANGED")


def close_tested_card_parity(root,sha,members):
    # The reviewed criterion must also have existed exactly in the actual
    # tested commit, not merely happen to match today's canonical card.
    older={}
    for member in members:
        if member["testedRepoSha"]!=sha:older.setdefault(member["testedRepoSha"],[]).append(member)
    for tested,rows in older.items():
        close_document_plan(root,tested,rows)


def close_promotion(root,row,receipt):
    stored={k:v for k,v in row.items() if k not in ("claimId","repoSha")}
    stored["writePaths"]=receipt["writePaths"]
    stored["writeMechanisms"]=stored["writeMechanisms"]+[plan.CLOSE_PUBLICATION]
    stored["readMechanisms"]=stored["readMechanisms"]+[plan.CLOSE_BATCH_PREFIX+receipt["receiptDigest"]]
    return dict(plan.scope(root,stored,claim=True),scopeConfirmed=True)


def close_unpromotion(root,row,receipt):
    stored={k:v for k,v in row.items() if k not in ("claimId","repoSha")}
    stored["writePaths"]=[]
    stored["writeMechanisms"]=[k for k in stored["writeMechanisms"] if k!=plan.CLOSE_PUBLICATION]
    stored["readMechanisms"]=[k for k in stored["readMechanisms"] if k!=plan.CLOSE_BATCH_PREFIX+receipt["receiptDigest"]]
    return dict(plan.scope(root,stored,claim=True),scopeConfirmed=True)


def close_commit_proof(base,candidate,encoded):
    """Verify the actual Git commit object, retaining only cryptographic metadata.

    The hash binds the entire raw commit (including its unique direct parent).
    No unreviewed content or Git object is installed on the host. A valid
    candidate can only be an ordinary direct child of the reserved base.
    """
    refuse_unless(isinstance(base,str) and isinstance(candidate,str) and plan.SHA.fullmatch(base)
                  and plan.SHA.fullmatch(candidate) and len(base)==len(candidate) and candidate!=base
                  and isinstance(encoded,str) and 0<len(encoded)<=4*((CLOSE_COMMIT_MAX_BYTES+2)//3),"ACCEPTANCE_CLOSE_COMMIT_PROOF_REQUIRED")
    try:raw=base64.b64decode(encoded,validate=True)
    except (ValueError,TypeError):plan.fail("ACCEPTANCE_CLOSE_COMMIT_PROOF_INVALID")
    refuse_unless(0<len(raw)<=CLOSE_COMMIT_MAX_BYTES and base64.b64encode(raw).decode("ascii")==encoded,"ACCEPTANCE_CLOSE_COMMIT_PROOF_INVALID")
    algorithm=hashlib.sha1 if len(candidate)==40 else hashlib.sha256
    refuse_unless(algorithm(b"commit "+str(len(raw)).encode("ascii")+b"\0"+raw).hexdigest()==candidate,"ACCEPTANCE_CLOSE_COMMIT_HASH_MISMATCH")
    header,separator,_=raw.partition(b"\n\n");lines=header.split(b"\n")
    trees=[line[5:] for line in lines if line.startswith(b"tree ")]
    parents=[line[7:] for line in lines if line.startswith(b"parent ")]
    refuse_unless(separator and len(trees)==1 and lines[0]==b"tree "+trees[0] and parents==[base.encode("ascii")]
                  and len(lines)>1 and lines[1]==b"parent "+parents[0],"ACCEPTANCE_CLOSE_DIRECT_COMMIT_REQUIRED")
    try:tree=trees[0].decode("ascii")
    except UnicodeError:plan.fail("ACCEPTANCE_CLOSE_COMMIT_PROOF_INVALID")
    refuse_unless(plan.SHA.fullmatch(tree) and len(tree)==len(candidate),"ACCEPTANCE_CLOSE_COMMIT_PROOF_INVALID")
    return {"candidateSha":candidate,"candidateParent":base,"candidateTree":tree,"commitProofSha256":hashlib.sha256(raw).hexdigest()}


def close_recovery_record(root,db,receipt,rows,before):
    """Strictly bind the durable receipt and complete prior/active member bytes."""
    digest=receipt["receiptDigest"]
    refuse_unless(CLOSE_RECOVERY_NONCE in receipt and rows,"ACCEPTANCE_CLOSE_RECOVERY_RECEIPT_REQUIRED")
    record=close_event(db,digest,"reserve")
    refuse_unless(isinstance(record,dict) and set(record)=={"receipt","previousRows","promotedLeadPayload"}
                  and record["receipt"]==receipt and close_event(db,digest,"terminal") is None,
                  "ACCEPTANCE_CLOSE_RECOVERY_RECORD_CHANGED")
    previous=record["previousRows"]
    ids=[row["claimId"] for row in rows];cid=ids[0]
    refuse_unless(isinstance(previous,list) and len(previous)==len(ids)
                  and all(isinstance(item,list) and len(item)==2 and all(isinstance(v,str) for v in item) for item in previous)
                  and [item[0] for item in previous]==ids,"ACCEPTANCE_CLOSE_RECOVERY_MEMBER_CHANGED")
    raw=dict(before);old=dict(previous)
    refuse_unless(raw[cid]==record["promotedLeadPayload"] and all(raw[k]==old[k] for k in ids[1:])
                  and json.loads(old[cid])==close_unpromotion(root,rows[0],receipt),"ACCEPTANCE_CLOSE_RECOVERY_SCOPE_CHANGED")
    attempt=close_event(db,digest,"attempt")
    if attempt is not None:
        refuse_unless(isinstance(attempt,dict) and set(attempt) in (CLOSE_ATTEMPT_V1_FIELDS,CLOSE_ATTEMPT_V2_FIELDS)
                      and attempt["receiptDigest"]==digest and attempt["repoSha"]==receipt["repoSha"]
                      and isinstance(attempt["candidateSha"],str) and plan.SHA.fullmatch(attempt["candidateSha"])
                      and attempt["candidateSha"]!=receipt["repoSha"],"ACCEPTANCE_CLOSE_RECOVERY_ATTEMPT_CHANGED")
        if set(attempt)==CLOSE_ATTEMPT_V2_FIELDS:
            refuse_unless(attempt["candidateParent"]==receipt["repoSha"] and isinstance(attempt["candidateTree"],str)
                          and plan.SHA.fullmatch(attempt["candidateTree"]) and len(attempt["candidateTree"])==len(attempt["candidateSha"])
                          and len(attempt["candidateParent"])==len(attempt["candidateSha"])
                          and isinstance(attempt["commitProofSha256"],str) and SNAPSHOT_DIGEST.fullmatch(attempt["commitProofSha256"]),"ACCEPTANCE_CLOSE_RECOVERY_ATTEMPT_CHANGED")
    return old[cid],attempt


def close_attempt_receipt(sha,owner,receipt,proof):
    return {"status":"ACCEPTANCE_CLOSE_ATTEMPT_RECORDED","repoSha":sha,"owner":owner,
            "receiptDigest":receipt["receiptDigest"],**proof,"accepted":False,"executionAllowed":False}


def evidence_batch_candidates(root,owner,rows):
    refuse_unless(isinstance(rows,list) and 2<=len(rows)<=plan.MAX_CLOSE_BATCH,"ACCEPTANCE_EVIDENCE_BATCH_BOUND")
    candidates=[]
    for row in rows:
        refuse_unless(valid_candidate_fields(row),"INVALID_CLAIM_SCOPE_FIELDS")
        value=plan.scope(root,row)
        refuse_unless(row["id"]==value["id"] and value["owner"]==owner and value["domain"]=="acceptance"
                      and value["authorization"]=="confirmed" and not value["dependencies"] and not value["writePaths"]
                      and plan.EVIDENCE_ONLY in value["readMechanisms"] and len(value["readMechanisms"])<=10
                      and len(value["writeMechanisms"])<=11,"ACCEPTANCE_EVIDENCE_BATCH_MEMBER_REQUIRED")
        candidates.append(value)
    refuse_unless(not any(plan.related_tasks(row["id"],prior["id"]) for i,row in enumerate(candidates) for prior in candidates[:i]),
                  "ACCEPTANCE_EVIDENCE_BATCH_RELATED_OR_DUPLICATE_ID")
    return sorted(candidates,key=lambda row:row["id"])


def verify_evidence_batch_receipt(result,request,owner):
    refuse_unless(isinstance(result,dict) and set(result)=={"status","repoSha","repository","owner","batchId","members","accepted","executionAllowed"}
                  and result["status"]=="EVIDENCE_BATCH_ACQUIRED" and result["repoSha"]==request["repoSha"]
                  and result["repository"]==REPO_ID and result["owner"]==owner and result["accepted"] is False and result["executionAllowed"] is False
                  and isinstance(result["batchId"],str) and CLAIM_ID.fullmatch(result["batchId"])
                  and isinstance(result["members"],list) and len(result["members"])==len(request["candidates"]),"ACCEPTANCE_EVIDENCE_BATCH_RECEIPT_UNVERIFIED")
    expected=sorted(row["id"] for row in request["candidates"])
    refuse_unless(all(isinstance(row,dict) and set(row)=={"id","claimId","criterionBlockSha256"}
                      and isinstance(row["claimId"],str) and CLAIM_ID.fullmatch(row["claimId"])
                      and isinstance(row["criterionBlockSha256"],str) and SNAPSHOT_DIGEST.fullmatch(row["criterionBlockSha256"])
                      for row in result["members"]) and [row["id"] for row in result["members"]]==expected
                      and len({row["claimId"] for row in result["members"]})==len(expected),"ACCEPTANCE_EVIDENCE_BATCH_RECEIPT_UNVERIFIED")
    return result


def group_candidates(root,rows):
    refuse_unless(isinstance(rows,list) and 2<=len(rows)<=plan.MAX_BATCH,"ACCEPTANCE_GROUP_SIZE_BOUND")
    candidates=[]
    for row in rows:
        refuse_unless(valid_candidate_fields(row),"INVALID_CLAIM_SCOPE_FIELDS")
        checked=plan.scope(root,row)
        refuse_unless(row["id"]==checked["id"],"EXACT_TASK_ID_REQUIRED")
        candidates.append(checked)
    candidates.sort(key=lambda c:c["id"])
    union=plan.acceptance_group_union({"candidates":candidates})
    return candidates,union


def verify_group_locator(candidate,locator,file):
    keys={"id","indexFile","indexLine","anchor","anchorLine","lastLine","checklistCount","criterionBlockSha256"}
    refuse_unless(isinstance(locator,dict) and set(locator)==keys
                  and locator["id"]==candidate["id"] and locator["indexFile"]=="docs/S1_ACCEPTANCE.md"
                  and locator["anchor"]=="s01-accept-"+candidate["id"].lower() and file in plan.ACCEPTANCE_DETAILS
                  and all(type(locator[k]) is int and locator[k]>0 for k in ("indexLine","anchorLine","lastLine","checklistCount"))
                  and locator["lastLine"]>=locator["anchorLine"]
                  and isinstance(locator["criterionBlockSha256"],str) and SNAPSHOT_DIGEST.fullmatch(locator["criterionBlockSha256"]),
                  "GROUP_CANONICAL_MEMBER_PROOF_UNVERIFIED")


def group_member_proof(candidate,evidence):
    refuse_unless(evidence.get("ok") is True and evidence.get("checkboxStates")==["unchecked"],
                  "GROUP_CANONICAL_MEMBER_PROOF_UNVERIFIED")
    locator=evidence.get("acceptanceLocator",{})
    file=evidence.get("sourceRecord",{}).get("file")
    verify_group_locator(candidate,locator,file)
    return {"candidate":dict(candidate,scopeConfirmed=True),"locator":dict(locator),"detailFile":file,
            "proofDigest":value_digest(evidence)}


def canonical_group(root,index,sha,candidates):
    snapshot={"repoSha":sha,"candidates":candidates,"claims":[],"optimizationState":"released-by-coordinator"}
    evidence,_=plan.evidence_for(root,index,snapshot,verify_cache=True,exact_acceptance_group=True)
    refuse_unless(set(evidence)=={c["id"] for c in candidates},"ACCEPTANCE_GROUP_MEMBER_PROOF_INCOMPLETE")
    return [group_member_proof(c,evidence[c["id"]]) for c in candidates]


def group_receipt(unit,status="GROUP_ACQUIRED"):
    return {"status":status,"schemaVersion":GROUP_SCHEMA_VERSION,"repository":REPO_ID,
            "repoSha":unit["repoSha"],"owner":unit["owner"],"groupClaimId":unit["groupClaimId"],
            "memberIds":[m["candidate"]["id"] for m in unit["members"]],"receiptDigest":unit["receiptDigest"]}


def verify_group_unit(root,sha,unit):
    fields={"kind","schemaVersion","groupClaimId","repoSha","owner","members","unionScope","receiptDigest"}
    refuse_unless(isinstance(unit,dict) and set(unit)==fields and unit["kind"]==GROUP_KIND
                  and type(unit["schemaVersion"]) is int and unit["schemaVersion"]==GROUP_SCHEMA_VERSION
                  and isinstance(unit["groupClaimId"],str) and CLAIM_ID.fullmatch(unit["groupClaimId"])
                  and unit["repoSha"]==sha and isinstance(unit["receiptDigest"],str) and SNAPSHOT_DIGEST.fullmatch(unit["receiptDigest"])
                  and isinstance(unit["members"],list) and 2<=len(unit["members"])<=plan.MAX_BATCH,
                  "GROUP_RESERVATION_UNVERIFIED")
    owner_key(unit["owner"])
    members=unit["members"]
    refuse_unless(all(isinstance(m,dict) and set(m)=={"candidate","locator","detailFile","proofDigest"}
                      for m in members),"GROUP_RESERVATION_UNVERIFIED")
    candidates,union=group_candidates(root,[m["candidate"] for m in members])
    refuse_unless(unit["owner"]==candidates[0]["owner"] and union==unit["unionScope"],"GROUP_UNION_UNVERIFIED")
    for member,candidate in zip(members,candidates):
        refuse_unless(member["candidate"]==dict(candidate,scopeConfirmed=True)
                      and isinstance(member["proofDigest"],str) and SNAPSHOT_DIGEST.fullmatch(member["proofDigest"]),
                      "GROUP_MEMBER_SCOPE_UNVERIFIED")
        # Validate locator shape independently from its durable, server-issued
        # proof digest; a reader never treats this as a new task authorization.
        verify_group_locator(candidate,member["locator"],member["detailFile"])
    payload={k:v for k,v in unit.items() if k!="receiptDigest"}
    refuse_unless(value_digest(payload)==unit["receiptDigest"] and len(exact_json(unit).encode("ascii"))<=REQUEST_LIMIT,
                  "GROUP_DIGEST_OR_SIZE_UNVERIFIED")
    return unit


def unit_members(unit):
    if unit["kind"]=="ordinary": return [unit["claim"]]
    return [member["candidate"] for member in unit["members"]]


def unit_id(unit):
    return unit["claim"]["claimId"] if unit["kind"]=="ordinary" else unit["groupClaimId"]


def verify_units(root,sha,units):
    refuse_unless(isinstance(units,list) and len(units)<=plan.MAX_CLAIMS,"GROUP_SNAPSHOT_CAPACITY")
    prior=[];last=None;tasks=0
    for unit in units:
        refuse_unless(isinstance(unit,dict),"GROUP_SNAPSHOT_UNIT_UNVERIFIED")
        if unit.get("kind")=="ordinary":
            refuse_unless(set(unit)=={"kind","claim"},"GROUP_SNAPSHOT_UNIT_UNVERIFIED")
            verify_snapshot_claim(root,sha,unit["claim"])
        else: verify_group_unit(root,sha,unit)
        cid=unit_id(unit)
        refuse_unless(last is None or cid>last,"GROUP_SNAPSHOT_UNIT_ORDER")
        members=unit_members(unit);tasks+=len(members)
        refuse_unless(tasks<=plan.MAX_CLAIMS and not any(plan.conflict(c,old) for c in members for old in prior),
                      "GROUP_SNAPSHOT_CONFLICT_OR_CAPACITY")
        prior.extend(members);last=cid
    return tasks


def group_snapshot_header(root,sha,owner,units):
    tasks=verify_units(root,sha,units)
    body={"schemaVersion":GROUP_SCHEMA_VERSION,"repository":REPO_ID,"repoSha":sha,"owner":owner,"reservations":units}
    refuse_unless(len(exact_json(body).encode("ascii"))<=RESPONSE_LIMIT,"GROUP_SNAPSHOT_TOTAL_BOUND")
    return {"status":"GROUP_SNAPSHOT","schemaVersion":GROUP_SCHEMA_VERSION,"repository":REPO_ID,"repoSha":sha,
            "owner":owner,"snapshotDigest":value_digest(body),"reservationCount":len(units),"taskCount":tasks,
            "pageCount":len(units),"pageSize":1,"claimsComplete":False}


def verify_group_header(value,sha,owner):
    refuse_unless(isinstance(value,dict) and set(value)==GROUP_HEADER_FIELDS and value["status"]=="GROUP_SNAPSHOT"
                  and value["repository"]==REPO_ID and value["repoSha"]==sha and value["owner"]==owner
                  and type(value["schemaVersion"]) is int and value["schemaVersion"]==GROUP_SCHEMA_VERSION
                  and isinstance(value["snapshotDigest"],str) and SNAPSHOT_DIGEST.fullmatch(value["snapshotDigest"])
                  and type(value["reservationCount"]) is int and type(value["taskCount"]) is int
                  and 0<=value["reservationCount"]<=value["taskCount"]<=plan.MAX_CLAIMS
                  and type(value["pageCount"]) is int and value["pageCount"]==value["reservationCount"]
                  and type(value["pageSize"]) is int and value["pageSize"]==1 and value["claimsComplete"] is False,
                  "GROUP_SNAPSHOT_HEADER_UNVERIFIED")
    return value


def verify_group_page(value,header,page):
    refuse_unless(isinstance(value,dict) and set(value)==GROUP_HEADER_FIELDS|{"pageIndex","reservation"}
                  and value["status"]=="GROUP_SNAPSHOT_PAGE" and type(value["pageIndex"]) is int and value["pageIndex"]==page
                  and isinstance(value["reservation"],dict),"GROUP_SNAPSHOT_PAGE_UNVERIFIED")
    expected=dict(header,status="GROUP_SNAPSHOT_PAGE")
    refuse_unless(all(value[k]==v and type(value[k]) is type(v) for k,v in expected.items())
                  and len(exact_json(value).encode("ascii"))<=SNAPSHOT_PAGE_LIMIT,"GROUP_SNAPSHOT_CHANGED")
    return value["reservation"]


def group_request(sha,action="group-snapshot",**fields):
    return {"schemaVersion":GROUP_SCHEMA_VERSION,"repository":REPO_ID,"repoSha":sha,"action":action,**fields}


def complete_group_snapshot(root,sha,owner,fetch,check=lambda:None):
    """One bounded, fully rechecked v2 snapshot; no partial output."""
    deadline=time.monotonic()+SNAPSHOT_DEADLINE_SECONDS
    def get(request):
        check();remaining=deadline-time.monotonic()
        refuse_unless(remaining>0,"GROUP_SNAPSHOT_DEADLINE")
        value=fetch(request,min(5.0,remaining))
        refuse_unless(time.monotonic()<=deadline and isinstance(value,dict) and value.get("status")!="HOLD",
                      "GROUP_SNAPSHOT_INCOMPLETE_OR_STALE")
        return value
    header=verify_group_header(get(group_request(sha)),sha,owner)
    units=[]
    for page in range(header["pageCount"]):
        value=get(group_request(sha,"group-snapshot-page",snapshotDigest=header["snapshotDigest"],pageIndex=page))
        units.append(verify_group_page(value,header,page))
    refuse_unless(group_snapshot_header(root,sha,owner,units)==header,"GROUP_SNAPSHOT_DIGEST_OR_COUNT_MISMATCH")
    refuse_unless(verify_group_header(get(group_request(sha)),sha,owner)==header,"GROUP_SNAPSHOT_CHANGED")
    return header,units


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
    def __init__(self,repo,sha,db,index,authorized,*,verify=canonical,index_verify=verified_index_pin,dashboard_loader=None,
                 group_verify=canonical_group,experimental_groups=False):
        self.sha=sha
        self.root=identity(repo,sha)
        self.db=local_db(db,self.root)
        self.index=outside_repo(index,self.root,secret=True)
        self.authorized=authorized
        self.verify=verify
        refuse_unless(type(experimental_groups) is bool,"INVALID_GROUP_EXPERIMENT_FLAG")
        self.group_verify=group_verify
        self.experimental_groups=experimental_groups  # Ordinary serve never enables acquire.
        self.host_group_review=None  # Only private, explicitly opted-in local host reservation CLI sets this.
        self.host_group_remote_check=None
        self.host_group_final_check=None
        self.host_context_guard=None  # Verified private host CLI context, never a network request field.
        self.host_adoption_review=None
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
            registry_header(db,self.db,old_sha,"OLD_REGISTRY_PIN_MISMATCH")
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
            _,version=registry_header(db,self.db,old_sha,"OLD_REGISTRY_PIN_MISMATCH")
            refuse_unless(db.execute("SELECT claim_id FROM claims LIMIT 1").fetchone() is None,"ACTIVE_OR_UNKNOWN_CLAIMS_HOLD_ROLLOVER")
            refuse_unless(db.execute("UPDATE registry SET sha=? WHERE singleton=1 AND repo=? AND sha=? AND version=?",
                                    (self.sha,REPO_ID,old_sha,version)).rowcount==1
                          and registry_header(db,self.db,self.sha)[1]==version and not self._active_units(db),
                          "REGISTRY_ROLLOVER_WRITE_UNVERIFIED")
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

    def _registry_rows(self,db):
        registry_header(db,self.db,self.sha)
        rows=db.execute("SELECT claim_id,payload FROM claims ORDER BY claim_id LIMIT ?",(plan.MAX_CLAIMS+1,)).fetchall()
        refuse_unless(len(rows)<=plan.MAX_CLAIMS,"REGISTRY_CAPACITY_OR_CORRUPTION")
        return rows

    def _active_units(self,db):
        """Whole v1/v2 registry or HOLD. Never silently omit a discriminator."""
        units=[];groups=set()
        receipts=group_receipt_schema(db)
        publications=publication_schema(db)
        refuse_unless(not publications or receipts,"GROUP_DURABLE_RECEIPT_UNVERIFIED")
        if receipts:verify_group_history(db,publications=publications)
        pending=pending_publication(db) if publications else None
        for claim_id,raw in self._registry_rows(db):
            refuse_unless(isinstance(claim_id,str) and CLAIM_ID.fullmatch(claim_id),"REGISTRY_CORRUPTION")
            value=read_json(raw.encode("utf-8"))
            if value.get("kind")==GROUP_KIND:
                unit=verify_group_unit(self.root,self.sha,value)
                refuse_unless(receipts and unit["groupClaimId"]==claim_id
                              and db.execute("SELECT receipt FROM group_acquire_receipts WHERE claim_id=?",(claim_id,)).fetchone()
                                  ==(exact_json(group_receipt(unit)),)
                              and db.execute("SELECT 1 FROM group_cancel_receipts WHERE claim_id=?",(claim_id,)).fetchone() is None
                              and (not publications or db.execute("SELECT 1 FROM group_publication_terminals WHERE claim_id=?",(claim_id,)).fetchone() is None),
                              "GROUP_DURABLE_RECEIPT_UNVERIFIED")
                review_row=db.execute("SELECT authorization_id FROM group_host_reviews WHERE claim_id=?",(claim_id,)).fetchone()
                if review_row is not None:
                    review=host_group_reservation_history(db,review_row[0])
                    refuse_unless(review["candidateDigest"]==value_digest([member["candidate"] for member in unit["members"]]),
                                  "GROUP_HOST_REVIEW_CANDIDATE_CHANGED")
                units.append(unit);groups.add(claim_id)
            else:
                checked=plan.scope(self.root,value,claim=True)
                refuse_unless(value==dict(checked,scopeConfirmed=True),"REGISTRY_CORRUPTION")
                units.append({"kind":"ordinary","claim":dict(checked,scopeConfirmed=True,claimId=claim_id,repoSha=self.sha)})
        if receipts:
            query="SELECT claim_id FROM group_acquire_receipts a WHERE NOT EXISTS (SELECT 1 FROM group_cancel_receipts c WHERE c.claim_id=a.claim_id)"
            if publications:
                query+=" AND NOT EXISTS (SELECT 1 FROM group_publication_terminals t WHERE t.claim_id=a.claim_id)"
            active_receipts=db.execute(query+" LIMIT ?",(plan.MAX_CLAIMS+1,)).fetchall()
            refuse_unless(len(active_receipts)==len(groups) and {r[0] for r in active_receipts}==groups,
                          "GROUP_DURABLE_RECEIPT_UNVERIFIED")
        if pending is not None:
            matches=[u for u in units if u["kind"]==GROUP_KIND and unit_id(u)==pending["groupClaimId"]]
            refuse_unless(len(matches)==1 and publication_history(db,pending["groupClaimId"])==pending
                          and pending["repoSha"]==self.sha and pending["receiptDigest"]==matches[0]["receiptDigest"],
                          "GROUP_PUBLICATION_PENDING_MARKER_UNVERIFIED")
        try:
            verify_units(self.root,self.sha,units)
        except plan.Refusal as exc:
            # Preserve the established v1 corruption code on an entirely
            # ordinary registry. Physical row count was already bounded.
            if not groups and str(exc)=="GROUP_SNAPSHOT_CONFLICT_OR_CAPACITY":
                plan.fail("REGISTRY_CONFLICT_OR_CORRUPTION")
            raise
        return units

    def _active(self,db):
        units=self._active_units(db)
        refuse_unless(all(u["kind"]=="ordinary" for u in units),"GROUP_PROTOCOL_REQUIRED")
        return [u["claim"] for u in units]

    def _group_proofs(self,candidates,deadline):
        refuse_unless(time.monotonic()<deadline,"GROUP_ACQUIRE_PROOF_DEADLINE")
        proof=self.group_verify(self.root,self.index,self.sha,candidates)
        refuse_unless(time.monotonic()<deadline and isinstance(proof,list) and len(proof)==len(candidates),
                      "GROUP_ACQUIRE_PROOF_DEADLINE_OR_INCOMPLETE")
        # Validate even injected test verifier output before storage.
        for member,candidate in zip(proof,candidates):
            refuse_unless(isinstance(member,dict) and set(member)=={"candidate","locator","detailFile","proofDigest"}
                          and member["candidate"]==dict(candidate,scopeConfirmed=True)
                          and isinstance(member["proofDigest"],str) and SNAPSHOT_DIGEST.fullmatch(member["proofDigest"]),
                          "GROUP_CANONICAL_MEMBER_PROOF_UNVERIFIED")
            verify_group_locator(candidate,member["locator"],member["detailFile"])
        return proof

    def _request_group(self,owner,domains,raw):
        refuse_unless(type(raw.get("schemaVersion")) is int and raw["schemaVersion"]==GROUP_SCHEMA_VERSION,
                      "INVALID_GROUP_SCHEMA")
        action=raw.get("action")
        fields={"group-acquire":{"candidates"},"group-cancel":{"groupClaimId","memberIds","receiptDigest"},
                "group-snapshot":set(),"group-snapshot-page":{"snapshotDigest","pageIndex"},
                "group-publication-status":{"groupClaimId","receiptDigest"}}
        refuse_unless(isinstance(action,str) and action in fields and
                      set(raw)=={"schemaVersion","repository","repoSha","action"}|fields[action],"INVALID_GROUP_REQUEST")
        identity(self.root,self.sha)
        deadline=time.monotonic()+SNAPSHOT_DEADLINE_SECONDS
        if action=="group-acquire":
            # Experimental fixture-only constructor opt-in. The production
            # serve/CLI and the existing MCP expose no group acquire.
            refuse_unless(self.experimental_groups,"GROUP_ACQUIRE_EXPERIMENT_ONLY")
            candidates,union=group_candidates(self.root,raw["candidates"])
            refuse_unless(candidates[0]["owner"]==owner and "acceptance" in domains,
                          "OWNER_SCOPE_NOT_AUTHORIZED")
            prior_proof=self._group_proofs(candidates,deadline)
        elif action=="group-cancel":
            refuse_unless(isinstance(raw["groupClaimId"],str) and CLAIM_ID.fullmatch(raw["groupClaimId"])
                          and isinstance(raw["receiptDigest"],str) and SNAPSHOT_DIGEST.fullmatch(raw["receiptDigest"])
                          and isinstance(raw["memberIds"],list) and 2<=len(raw["memberIds"])<=plan.MAX_BATCH
                          and all(isinstance(id,str) and plan.NUMBERED_ACCEPTANCE.fullmatch(id) and plan.exact_id(id)==id
                                  for id in raw["memberIds"]) and raw["memberIds"]==sorted(set(raw["memberIds"])),
                          "EXACT_GROUP_RECEIPT_REQUIRED")
        elif action=="group-publication-status":
            refuse_unless(isinstance(raw["groupClaimId"],str) and CLAIM_ID.fullmatch(raw["groupClaimId"])
                          and isinstance(raw["receiptDigest"],str) and SNAPSHOT_DIGEST.fullmatch(raw["receiptDigest"]),
                          "EXACT_GROUP_RECEIPT_REQUIRED")
        elif action=="group-snapshot-page":
            refuse_unless(isinstance(raw["snapshotDigest"],str) and SNAPSHOT_DIGEST.fullmatch(raw["snapshotDigest"])
                          and type(raw["pageIndex"]) is int and 0<=raw["pageIndex"]<plan.MAX_CLAIMS,
                          "GROUP_SNAPSHOT_PAGE_REQUEST_INVALID")
        db=self.connect()
        try:
            db.execute("BEGIN" if action in ("group-snapshot","group-snapshot-page","group-publication-status") else "BEGIN IMMEDIATE")
            identity(self.root,self.sha)
            if action in ("group-acquire","group-cancel") and self.host_context_guard is not None:
                self.host_context_guard(db,deadline)
            active=self._active_units(db)
            if action in ("group-acquire","group-cancel"):
                refuse_unless(pending_publication(db) is None,"GROUP_PUBLICATION_PENDING")
            if action=="group-publication-status":
                history=publication_history(db,raw["groupClaimId"])
                refuse_unless(history is not None and history["owner"]==owner and "acceptance" in domains
                              and history["receiptDigest"]==raw["receiptDigest"],"EXACT_OWNER_PUBLICATION_RECEIPT_NOT_FOUND")
                prepared=db.execute("SELECT receipt FROM group_publication_prepares WHERE claim_id=?",(raw["groupClaimId"],)).fetchone()
                refuse_unless(prepared is not None,"GROUP_PUBLICATION_PREPARE_UNVERIFIED")
                prepared_value=verify_publication_prepare(read_json(prepared[0].encode("utf-8")))
                result={"status":"GROUP_PUBLICATION_RECEIPT","schemaVersion":GROUP_SCHEMA_VERSION,"repository":REPO_ID,
                        "repoSha":self.sha,"owner":owner,"groupClaimId":raw["groupClaimId"],"receiptDigest":raw["receiptDigest"],
                        "prepared":prepared_value,"attempt":publication_attempt(db,prepared_value),"current":history}
            elif action in ("group-snapshot","group-snapshot-page"):
                header=group_snapshot_header(self.root,self.sha,owner,active)
                if action=="group-snapshot": result=header
                else:
                    page=raw["pageIndex"]
                    refuse_unless(raw["snapshotDigest"]==header["snapshotDigest"] and page<header["pageCount"],
                                  "GROUP_SNAPSHOT_CHANGED")
                    result=dict(header,status="GROUP_SNAPSHOT_PAGE",pageIndex=page,reservation=active[page])
                    refuse_unless(len(exact_json(result).encode("ascii"))<=SNAPSHOT_PAGE_LIMIT,"GROUP_SNAPSHOT_PAGE_BOUND")
            elif action=="group-acquire":
                # Explicit local host reviewed route admits one publishable
                # group at a time; ordinary experimental fixtures retain the
                # same external conflict semantics. Review ID is single-use.
                host_review=self.host_group_review
                if host_review is not None:
                    refuse_unless(registry_header(db,self.db,self.sha)[1]==REGISTRY_ADOPTED_VERSION,
                                  "GROUP_HOST_REGISTRY_ADOPTION_REQUIRED")
                    refuse_unless(isinstance(host_review,dict) and set(host_review)=={"authorizationId","configDigest","owner","candidateDigest"}
                                  and isinstance(host_review["authorizationId"],str) and HOST_APPROVAL_ID.fullmatch(host_review["authorizationId"])
                                  and isinstance(host_review["configDigest"],str) and SNAPSHOT_DIGEST.fullmatch(host_review["configDigest"])
                                  and host_review["owner"]==owner and host_review["candidateDigest"]==value_digest([dict(row,scopeConfirmed=True) for row in candidates])
                                  and callable(self.host_group_remote_check) and callable(self.host_group_final_check)
                                  and callable(self.host_context_guard),"GROUP_HOST_REVIEW_ADMISSION_UNVERIFIED")
                    refuse_unless(all(u["kind"]=="ordinary" for u in active),"GROUP_HOST_EXISTING_GROUP_HOLD")
                    if group_receipt_schema(db):
                        refuse_unless(host_group_reservation_history(db,host_review["authorizationId"]) is None,
                                      "GROUP_HOST_REVIEW_ALREADY_CONSUMED")
                        history=db.execute("SELECT claim_id,receipt FROM group_acquire_receipts LIMIT ?",(GROUP_HISTORY_BOUND+1,)).fetchall()
                        refuse_unless(len(history)<=GROUP_HISTORY_BOUND,"GROUP_HISTORY_BOUND")
                        for prior_id,prior_text in history:
                            prior=verified_acquire_receipt(prior_text,prior_id)
                            refuse_unless(not (prior["repoSha"]==self.sha and prior["owner"]==owner
                                                and prior["memberIds"]==[row["id"] for row in candidates]),
                                          "GROUP_HOST_RESERVATION_ALREADY_RECORDED")
                # Treat all other reservations' real member IDs/scopes as the
                # external footprint; only within-group overlap is allowed.
                existing=[c for unit in active for c in unit_members(unit)]
                for row in candidates:
                    for current in existing:
                        reason=plan.conflict(row,current)
                        if reason: return hold(reason,blockedId=row["id"],conflictsWithId=current["id"])
                refuse_unless(len(existing)+len(candidates)<=plan.MAX_CLAIMS,"CLAIM_CAPACITY_REACHED")
                # Reprove every exact card/graph under this lock, not just
                # caller-provided hashes or pre-transaction evidence.
                again,again_union=group_candidates(self.root,raw["candidates"])
                refuse_unless(again==candidates and again_union==union,"GROUP_SCOPE_CHANGED_DURING_ACQUIRE")
                proof=self._group_proofs(candidates,deadline)
                refuse_unless(proof==prior_proof,"GROUP_PROOF_CHANGED_DURING_ACQUIRE")
                identity(self.root,self.sha)
                refuse_unless(time.monotonic()<deadline,"GROUP_ACQUIRE_PROOF_DEADLINE")
                before=self._registry_rows(db)
                cid=uuid.uuid4().hex
                group_receipt_schema(db,create=True)
                publication_schema(db,create=True)
                refuse_unless(db.execute("SELECT 1 FROM group_acquire_receipts WHERE claim_id=?",(cid,)).fetchone() is None,
                              "GROUP_ID_ALREADY_CONSUMED")
                unit={"kind":GROUP_KIND,"schemaVersion":GROUP_SCHEMA_VERSION,"groupClaimId":cid,"repoSha":self.sha,
                      "owner":owner,"members":proof,"unionScope":union}
                unit["receiptDigest"]=value_digest(unit)
                verify_group_unit(self.root,self.sha,unit)
                payload=exact_json(unit)
                result=group_receipt(unit)
                # Revalidate exact physical paths one final time, after the
                # in-lock proof and receipt construction, before either write.
                if host_review is not None:
                    refuse_unless(self.host_group_remote_check(deadline)==self.sha,"GROUP_PUBLICATION_REMOTE_NOT_OLD_PIN")
                    self.host_group_final_check(db,deadline)
                    refuse_unless(time.monotonic()<deadline,"GROUP_ACQUIRE_PROOF_DEADLINE")
                final,final_union=group_candidates(self.root,raw["candidates"])
                refuse_unless(final==candidates and final_union==union,"GROUP_SCOPE_CHANGED_DURING_ACQUIRE")
                db.execute("INSERT INTO group_acquire_receipts VALUES (?,?)",(cid,exact_json(result)))
                if host_review is not None:
                    reviewed=dict(result,status="HOST_REVIEWED_GROUP_RESERVED",**{k:host_review[k] for k in ("authorizationId","configDigest","candidateDigest")})
                    verify_host_group_review(reviewed,host_review["authorizationId"],cid,result)
                    db.execute("INSERT INTO group_host_reviews VALUES (?,?,?)",
                               (host_review["authorizationId"],cid,exact_json(reviewed)))
                    refuse_unless(host_group_reservation_history(db,host_review["authorizationId"])==reviewed,
                                  "GROUP_HOST_REVIEW_RECEIPT_UNVERIFIED")
                db.execute("INSERT INTO claims VALUES (?,?)",(cid,payload))
                refuse_unless(self._registry_rows(db)==sorted(before+[(cid,payload)])
                              and self._active_units(db)==sorted(active+[unit],key=unit_id),
                              "GROUP_ACQUIRE_UNRELATED_SCOPE_CHANGED")
            else:
                matches=[unit for unit in active if unit["kind"]==GROUP_KIND and unit["groupClaimId"]==raw["groupClaimId"]]
                refuse_unless(len(matches)==1 and matches[0]["owner"]==owner and "acceptance" in domains,
                              "EXACT_OWNER_GROUP_NOT_FOUND")
                unit=matches[0];cid=unit_id(unit)
                result=group_receipt(unit,status="GROUP_CANCELLED_NOT_ACCEPTED")
                refuse_unless(result["receiptDigest"]==raw["receiptDigest"] and result["memberIds"]==raw["memberIds"],
                              "EXACT_GROUP_RECEIPT_REQUIRED")
                before=self._registry_rows(db)
                db.execute("INSERT INTO group_cancel_receipts VALUES (?,?)",(cid,exact_json(result)))
                payload=next((v for k,v in before if k==cid),None)
                refuse_unless(payload is not None and db.execute("DELETE FROM claims WHERE claim_id=? AND payload=?",(cid,payload)).rowcount==1
                              and self._registry_rows(db)==[r for r in before if r[0]!=cid]
                              and self._active_units(db)==[u for u in active if unit_id(u)!=cid]
                              and db.execute("SELECT receipt FROM group_cancel_receipts WHERE claim_id=?",(cid,)).fetchone()==(exact_json(result),),
                              "GROUP_CANCEL_UNRELATED_SCOPE_CHANGED")
            if action=="group-acquire":
                if self.host_group_review is not None:self.host_group_final_check(db,deadline)
                refuse_unless(time.monotonic()<deadline,"GROUP_ACQUIRE_PROOF_DEADLINE")
            elif action=="group-cancel" and self.host_context_guard is not None:
                self.host_context_guard(db,deadline)
            db.commit()
            return result
        finally:db.close()

    def _acquire_evidence_batch(self,owner,domains,raw):
        """Atomic ordinary cohort, not a group discriminator or global fence."""
        refuse_unless("acceptance" in domains,"OWNER_SCOPE_NOT_AUTHORIZED")
        candidates=evidence_batch_candidates(self.root,owner,raw["candidates"])
        deadline=time.monotonic()+SNAPSHOT_DEADLINE_SECONDS
        # All exact literal+semantic proofs in one verified graph batch,
        # outside the registry write lock. Existing groups are not created.
        proof=self._group_proofs(candidates,deadline)
        marker=uuid.uuid4().hex; key=plan.EVIDENCE_BATCH_PREFIX+marker
        stored=[];members=[]
        for candidate,member in zip(candidates,proof):
            value=dict(candidate,scopeConfirmed=True,readMechanisms=candidate["readMechanisms"]+[key])
            scope=dict(plan.scope(self.root,value,claim=True),scopeConfirmed=True)
            payload=exact_json(scope);cid=uuid.uuid4().hex
            refuse_unless(len(payload.encode("ascii"))<=REQUEST_LIMIT,"NORMALIZED_SCOPE_TOO_LARGE")
            stored.append((cid,payload,scope));members.append({"id":candidate["id"],"claimId":cid,"criterionBlockSha256":member["locator"]["criterionBlockSha256"]})
        db=self.connect()
        try:
            db.execute("BEGIN IMMEDIATE");identity(self.root,self.sha);active=self._active(db)
            refuse_unless(time.monotonic()<deadline and evidence_batch_candidates(self.root,owner,raw["candidates"])==candidates,"ACCEPTANCE_EVIDENCE_BATCH_SCOPE_CHANGED")
            refuse_unless(len(active)+len(stored)<=plan.MAX_CLAIMS,"CLAIM_CAPACITY_REACHED")
            # The entire union must be disjoint from all existing ordinary
            # claims, even another batch of the same owner. No partial grant.
            for i,(cid,payload,scope) in enumerate(stored):
                for other in active:
                    reason=plan.conflict(scope,other)
                    if reason:return hold(reason,conflictsWithId=other["id"])
                refuse_unless(not any(plan.conflict(scope,prior[2]) for prior in stored[:i]),"ACCEPTANCE_EVIDENCE_BATCH_INTERNAL_CONFLICT")
            before=self._registry_rows(db)
            refuse_unless(not any(plan.evidence_cohort(row)==key for row in active),"ACCEPTANCE_EVIDENCE_BATCH_ID_COLLISION")
            for cid,payload,_ in stored:db.execute("INSERT INTO claims VALUES (?,?)",(cid,payload))
            refuse_unless(self._registry_rows(db)==sorted(before+[(cid,payload) for cid,payload,_ in stored]),"ACCEPTANCE_EVIDENCE_BATCH_UNRELATED_SCOPE_CHANGED")
            self._active(db)  # all ordinary claims complete, same native keys only in this cohort
            result={"status":"EVIDENCE_BATCH_ACQUIRED","repoSha":self.sha,"repository":REPO_ID,"owner":owner,"batchId":marker,
                    "members":members,"accepted":False,"executionAllowed":False}
            verify_evidence_batch_receipt(result,raw,owner);db.commit();return result
        finally:db.close()

    def _acceptance_close(self,owner,domains,raw):
        """Short ordinary lock, never a v2 group fence or client PASS."""
        refuse_unless("acceptance" in domains,"OWNER_SCOPE_NOT_AUTHORIZED")
        action=raw["action"];receipt=None; selected=None
        if action=="close-reserve":
            # Old clients may reconcile already-held legacy receipts, but no
            # new short lock may bypass the stock durable attempt protocol.
            refuse_unless(raw.get("recoveryProtocol")==CLOSE_RECOVERY_PROTOCOL,"ACCEPTANCE_CLOSE_RECOVERY_PROTOCOL_UPGRADE_REQUIRED")
            members=close_members(raw["members"])
            # Read proof and Git bytes outside the SQLite write lock. The old
            # pin is immutable; only exact selected rows must remain identical.
            db=self.connect()
            try:
                db.execute("BEGIN");selected=close_evidence_rows(self._active(db),owner,members)
            finally:db.close()
            for member,row in zip(members,selected): close_source_parity(self.root,self.sha,member,row)
            close_tested_card_parity(self.root,self.sha,members)
            patch=close_document_plan(self.root,self.sha,members)
            receipt=close_receipt(self.sha,owner,members,patch,uuid.uuid4().hex)
            # A preceding publication may have advanced remote main before the
            # watcher changes this durable pin. Do not strand a new common-doc
            # lock on that stale base. Observe the complete registry immediately
            # before the remote proof; CAS it below without a network call under
            # the SQLite write lock (a preceding coordinated publish/release
            # changes those rows). External Git races still fail in the client.
            db=self.connect()
            try:
                db.execute("BEGIN")
                refuse_unless(close_evidence_rows(self._active(db),owner,members)==selected,"ACCEPTANCE_CLOSE_EVIDENCE_CHANGED")
                promotion_registry=self._registry_rows(db)
            finally:db.close()
            from host_watch import published_main
            refuse_unless(published_main(self.root)==self.sha,"ACCEPTANCE_CLOSE_PUBLISHED_BASE_CHANGED")
        else:
            receipt=verify_close_receipt(raw["receipt"],owner);members=receipt["members"]
            if action=="close-attempt" or (action=="close-release" and CLOSE_RECOVERY_NONCE in receipt):
                db=self.connect()
                try:
                    db.execute("BEGIN");selected=close_evidence_rows(self._active(db),owner,members,receipt=receipt)
                    promotion_registry=self._registry_rows(db)
                    _,attempt=close_recovery_record(self.root,db,receipt,selected,promotion_registry)
                    if action=="close-attempt":
                        candidate=raw["candidateSha"]
                        refuse_unless(attempt is None and receipt["repoSha"]==self.sha and isinstance(candidate,str)
                                      and plan.SHA.fullmatch(candidate) and candidate!=self.sha,"ACCEPTANCE_CLOSE_ATTEMPT_RECONCILE_REQUIRED")
                        refuse_unless("candidateCommit" in raw,"ACCEPTANCE_CLOSE_ATTEMPT_PROOF_UPGRADE_REQUIRED")
                        commit_proof=close_commit_proof(self.sha,candidate,raw["candidateCommit"])
                        expected_published=self.sha
                    else:
                        refuse_unless(attempt is not None,"ACCEPTANCE_CLOSE_ATTEMPT_REQUIRED")
                        expected_published=attempt["candidateSha"]
                finally:db.close()
                from host_watch import published_main
                refuse_unless(published_main(self.root)==expected_published,"ACCEPTANCE_CLOSE_PUBLISHED_BASE_CHANGED" if action=="close-attempt" else "ACCEPTANCE_CLOSE_ATTEMPT_RECONCILE_REQUIRED")
        db=self.connect()
        try:
            db.execute("BEGIN IMMEDIATE");identity(self.root,self.sha);active=self._active(db)
            rows=close_evidence_rows(active,owner,members,receipt=None if action=="close-reserve" else receipt)
            before=self._registry_rows(db);first=rows[0];cid=first["claimId"]
            if action=="close-reserve":
                refuse_unless(rows==selected,"ACCEPTANCE_CLOSE_EVIDENCE_CHANGED")
                refuse_unless(before==promotion_registry,"ACCEPTANCE_CLOSE_REGISTRY_CHANGED_BEFORE_PROMOTION")
                promoted=close_promotion(self.root,first,receipt)
                for other in active:
                    if other["claimId"]==cid:continue
                    reason=plan.conflict(promoted,other)
                    if reason:return hold(reason,conflictsWithId=other["id"])
                replacement=exact_json(promoted)
                previous=dict(before)[cid]
                refuse_unless(db.execute("UPDATE claims SET payload=? WHERE claim_id=? AND payload=?",(replacement,cid,previous)).rowcount==1,"ACCEPTANCE_CLOSE_SCOPE_CHANGED")
                expected=sorted((key,replacement if key==cid else payload) for key,payload in before)
                if CLOSE_RECOVERY_NONCE in receipt:
                    previous_rows=[[row["claimId"],dict(before)[row["claimId"]]] for row in rows]
                    append_close_event(db,receipt["receiptDigest"],"reserve",{"receipt":receipt,"previousRows":previous_rows,"promotedLeadPayload":replacement})
                result=receipt
            elif action=="close-attempt":
                refuse_unless(before==promotion_registry and rows==selected,"ACCEPTANCE_CLOSE_REGISTRY_CHANGED_BEFORE_ATTEMPT")
                _,attempt=close_recovery_record(self.root,db,receipt,rows,before)
                refuse_unless(attempt is None,"ACCEPTANCE_CLOSE_ATTEMPT_RECONCILE_REQUIRED")
                append_close_event(db,receipt["receiptDigest"],"attempt",{"receiptDigest":receipt["receiptDigest"],"repoSha":self.sha,**commit_proof})
                expected=before;result=close_attempt_receipt(self.sha,owner,receipt,commit_proof)
            elif action=="close-unreserve":
                if CLOSE_RECOVERY_NONCE in receipt:
                    replacement,attempt=close_recovery_record(self.root,db,receipt,rows,before)
                    refuse_unless(attempt is None,"ACCEPTANCE_CLOSE_ATTEMPT_RECONCILE_REQUIRED")
                    append_close_event(db,receipt["receiptDigest"],"terminal",{"status":"ACCEPTANCE_CLOSE_UNRESERVED","repoSha":self.sha,"receiptDigest":receipt["receiptDigest"]})
                else:replacement=exact_json(close_unpromotion(self.root,first,receipt))
                previous=dict(before)[cid]
                refuse_unless(db.execute("UPDATE claims SET payload=? WHERE claim_id=? AND payload=?",(replacement,cid,previous)).rowcount==1,"ACCEPTANCE_CLOSE_SCOPE_CHANGED")
                expected=sorted((key,replacement if key==cid else payload) for key,payload in before)
                result={"status":"ACCEPTANCE_CLOSE_UNRESERVED","repoSha":self.sha,"owner":owner,"receiptDigest":receipt["receiptDigest"],"accepted":False,"executionAllowed":False}
            else:
                if CLOSE_RECOVERY_NONCE in receipt:
                    refuse_unless(before==promotion_registry and rows==selected,"ACCEPTANCE_CLOSE_REGISTRY_CHANGED_BEFORE_RELEASE")
                    _,attempt=close_recovery_record(self.root,db,receipt,rows,before)
                    refuse_unless(attempt is not None and attempt["candidateSha"]==expected_published,"ACCEPTANCE_CLOSE_ATTEMPT_RECONCILE_REQUIRED")
                    append_close_event(db,receipt["receiptDigest"],"terminal",{"status":"ACCEPTANCE_CLOSE_RELEASED","repoSha":self.sha,"receiptDigest":receipt["receiptDigest"],"candidateSha":expected_published})
                keys={row["claimId"] for row in rows}
                for key in keys:
                    refuse_unless(db.execute("DELETE FROM claims WHERE claim_id=? AND payload=?",(key,dict(before)[key])).rowcount==1,"ACCEPTANCE_CLOSE_SCOPE_CHANGED")
                expected=[row for row in before if row[0] not in keys]
                result={"status":"ACCEPTANCE_CLOSE_RELEASED","repoSha":self.sha,"owner":owner,"receiptDigest":receipt["receiptDigest"],"releasedCount":len(keys),"accepted":False,"executionAllowed":False}
            refuse_unless(self._registry_rows(db)==expected,"ACCEPTANCE_CLOSE_UNRELATED_SCOPE_CHANGED")
            self._active(db)  # all ordinary scopes, exact conflicts, no foreign omission
            db.commit();return result
        finally:db.close()

    def request(self,owner,secret,raw):
        domains=self.authenticate(owner,secret)
        if domains is None:
            return hold("AUTHENTICATION_REQUIRED")
        try:
            if isinstance(raw,dict) and raw.get("schemaVersion")==GROUP_SCHEMA_VERSION and type(raw.get("schemaVersion")) is int:
                refuse_unless(raw.get("repository")==REPO_ID and raw.get("repoSha")==self.sha,"STALE_OR_FOREIGN_REPOSITORY")
                return self._request_group(owner,domains,raw)
            refuse_unless(isinstance(raw,dict) and raw.get("schemaVersion")==1 and type(raw.get("schemaVersion")) is int,"INVALID_CLAIMS_SCHEMA")
            refuse_unless(raw.get("repository")==REPO_ID and raw.get("repoSha")==self.sha,"STALE_OR_FOREIGN_REPOSITORY")
            action=raw.get("action")
            common={"schemaVersion","repository","repoSha","action"}
            fields={"acquire":{"candidate"},"list":set(),"dashboard":set(),"release":{"claimId","id"},
                    "snapshot":set(),"snapshot-page":{"snapshotDigest","pageIndex"},
                    "close-reserve":{"members"},"close-unreserve":{"receipt"},"close-release":{"receipt"},"close-attempt":{"receipt","candidateSha","candidateCommit"},"evidence-acquire-batch":{"candidates"}}
            refuse_unless(isinstance(action,str) and action in fields and (set(raw)==common|fields[action]
                          or (action=="close-reserve" and set(raw)==common|fields[action]|{"recoveryProtocol"} and raw["recoveryProtocol"]==CLOSE_RECOVERY_PROTOCOL)
                          or (action=="close-attempt" and set(raw)==common|{"receipt","candidateSha"})),"INVALID_CLAIMS_REQUEST")
            identity(self.root,self.sha)
            if action in ("close-reserve","close-unreserve","close-release","close-attempt"):
                return self._acceptance_close(owner,domains,raw)
            if action=="evidence-acquire-batch":return self._acquire_evidence_batch(owner,domains,raw)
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
                    # A safe close's members must retain exact evidence until
                    # its own terminal action. Ordinary release cannot silently
                    # orphan an immutable in-flight candidate/receipt.
                    for lead in active:
                        if lead["owner"]!=owner or plan.CLOSE_PUBLICATION not in lead["writeMechanisms"]:continue
                        markers=[key[len(plan.CLOSE_BATCH_PREFIX):] for key in lead["readMechanisms"] if key.startswith(plan.CLOSE_BATCH_PREFIX)]
                        refuse_unless(len(markers)==1,"ACCEPTANCE_CLOSE_RECOVERY_MARKER_INVALID")
                        record=close_event(db,markers[0],"reserve")
                        if record is not None:
                            receipt=verify_close_receipt(record["receipt"],owner)
                            refuse_unless(raw["claimId"] not in {member["claimId"] for member in receipt["members"]},"ACCEPTANCE_CLOSE_USE_EXACT_TERMINAL")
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


def verify_group_response(result,request,owner):
    action=request["action"];sha=request["repoSha"]
    if result.get("status")=="HOLD":
        refuse_unless(set(result)<={"status","reason","blockedId","conflictsWithId"}
                      and isinstance(result.get("reason"),str) and re.fullmatch(r"[A-Z][A-Z0-9_]{0,95}",result["reason"]),
                      "INVALID_GROUP_RESPONSE")
        for field in ("blockedId","conflictsWithId"):
            if field in result:
                refuse_unless(plan.exact_id(result[field])==result[field],"INVALID_GROUP_RESPONSE")
        return result
    if action=="group-publication-status":
        refuse_unless(set(result)=={"status","schemaVersion","repository","repoSha","owner","groupClaimId","receiptDigest","prepared","attempt","current"}
                      and result["status"]=="GROUP_PUBLICATION_RECEIPT" and type(result["schemaVersion"]) is int
                      and result["schemaVersion"]==GROUP_SCHEMA_VERSION and result["repository"]==REPO_ID
                      and result["repoSha"]==sha and result["owner"]==owner
                      and result["groupClaimId"]==request["groupClaimId"] and result["receiptDigest"]==request["receiptDigest"],
                      "GROUP_PUBLICATION_RECEIPT_UNVERIFIED")
        prepared=verify_publication_prepare(result["prepared"])
        refuse_unless(all(prepared[k]==result[k] for k in ("owner","groupClaimId","receiptDigest")),
                      "GROUP_PUBLICATION_RECEIPT_UNVERIFIED")
        attempt=result["attempt"]
        if attempt is not None:verify_publication_attempt(attempt,prepared)
        if result["current"]!=prepared:verify_publication_terminal(result["current"],prepared,attempt)
        else:refuse_unless(prepared["repoSha"]==sha,"GROUP_PUBLICATION_PENDING_PIN_CHANGED")
        return result
    if action=="group-snapshot":
        return verify_group_header(result,sha,owner)
    if action=="group-snapshot-page":
        header={k:v for k,v in result.items() if k in GROUP_HEADER_FIELDS};header["status"]="GROUP_SNAPSHOT"
        verify_group_header(header,sha,owner)
        refuse_unless(header["snapshotDigest"]==request["snapshotDigest"],"GROUP_SNAPSHOT_CHANGED")
        verify_group_page(result,header,request["pageIndex"])
        return result
    refuse_unless(action in ("group-acquire","group-cancel") and set(result)==GROUP_RECEIPT_FIELDS
                  and result["status"]==("GROUP_ACQUIRED" if action=="group-acquire" else "GROUP_CANCELLED_NOT_ACCEPTED")
                  and type(result["schemaVersion"]) is int and result["schemaVersion"]==GROUP_SCHEMA_VERSION
                  and result["repository"]==REPO_ID and result["repoSha"]==sha and result["owner"]==owner
                  and isinstance(result["groupClaimId"],str) and CLAIM_ID.fullmatch(result["groupClaimId"])
                  and isinstance(result["receiptDigest"],str) and SNAPSHOT_DIGEST.fullmatch(result["receiptDigest"])
                  and isinstance(result["memberIds"],list) and 2<=len(result["memberIds"])<=plan.MAX_BATCH
                  and all(isinstance(id,str) and plan.NUMBERED_ACCEPTANCE.fullmatch(id) and plan.exact_id(id)==id
                          for id in result["memberIds"]) and result["memberIds"]==sorted(set(result["memberIds"])),
                  "INVALID_GROUP_RECEIPT")
    if action=="group-acquire":
        refuse_unless(result["memberIds"]==sorted(c["id"] for c in request["candidates"]),
                      "INVALID_GROUP_RECEIPT")
    else:
        refuse_unless(all(result[k]==request[k] for k in ("groupClaimId","memberIds","receiptDigest")),
                      "INVALID_GROUP_RECEIPT")
    return result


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
            limit={"snapshot":SNAPSHOT_DESCRIPTOR_LIMIT,"snapshot-page":SNAPSHOT_PAGE_LIMIT,
                   "group-snapshot":SNAPSHOT_DESCRIPTOR_LIMIT,"group-snapshot-page":SNAPSHOT_PAGE_LIMIT,
                   "group-acquire":SNAPSHOT_DESCRIPTOR_LIMIT,"group-cancel":SNAPSHOT_DESCRIPTOR_LIMIT,
                   "group-publication-status":SNAPSHOT_PAGE_LIMIT}.get(request.get("action"),RESPONSE_LIMIT)
            result=read_json(response.read(limit+1),limit)
            refuse_unless(response.status in (200,400,401,404,405),"UNEXPECTED_CLAIMS_RESPONSE")
            if request.get("schemaVersion")==GROUP_SCHEMA_VERSION:
                if result.get("status")!="HOLD": refuse_unless(response.status==200,"INVALID_GROUP_RESPONSE")
                return verify_group_response(result,request,owner)
            refuse_unless(result.get("status") in ("HOLD","ACQUIRED","RELEASED","CLAIMS_COMPLETE","DASHBOARD_COMPLETE","CLAIMS_SNAPSHOT","CLAIMS_SNAPSHOT_PAGE",
                    "ACCEPTANCE_CLOSE_RESERVED","ACCEPTANCE_CLOSE_UNRESERVED","ACCEPTANCE_CLOSE_RELEASED","ACCEPTANCE_CLOSE_ATTEMPT_RECORDED","EVIDENCE_BATCH_ACQUIRED"),"INVALID_CLAIMS_RESPONSE")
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
                elif action=="evidence-acquire-batch":
                    verify_evidence_batch_receipt(result,request,owner)
                elif action=="close-reserve":
                    verify_close_receipt(result,owner)
                    refuse_unless(result["members"]==close_members(request["members"]) and (CLOSE_RECOVERY_NONCE in result)==(request.get("recoveryProtocol")==CLOSE_RECOVERY_PROTOCOL),"ACCEPTANCE_CLOSE_EXACT_RECEIPT_REQUIRED")
                elif action=="close-attempt":
                    receipt=verify_close_receipt(request["receipt"],owner)
                    proof=close_commit_proof(request["repoSha"],request["candidateSha"],request.get("candidateCommit"))
                    refuse_unless(CLOSE_RECOVERY_NONCE in receipt and result==close_attempt_receipt(request["repoSha"],owner,receipt,proof),"ACCEPTANCE_CLOSE_ATTEMPT_RECEIPT_UNVERIFIED")
                elif action in ("close-unreserve","close-release"):
                    receipt=verify_close_receipt(request["receipt"],owner)
                    expected={"status":"ACCEPTANCE_CLOSE_UNRESERVED" if action=="close-unreserve" else "ACCEPTANCE_CLOSE_RELEASED", "repoSha":request["repoSha"],"owner":owner,"receiptDigest":receipt["receiptDigest"],"accepted":False,"executionAllowed":False}
                    if action=="close-release":expected["releasedCount"]=len(receipt["members"])
                    refuse_unless(result==expected,"ACCEPTANCE_CLOSE_EXACT_RECEIPT_REQUIRED")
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
        return hold("GROUP_OUTCOME_UNKNOWN_RECONCILE_SNAPSHOT" if isinstance(request,dict) and request.get("schemaVersion")==GROUP_SCHEMA_VERSION
                    else "SERVICE_UNAVAILABLE_OR_OUTCOME_UNKNOWN_RECONCILE_LIST")


CLOSE_CLIENT_ACTIONS=("close-reserve","close-unreserve","close-release","close-publish","evidence-acquire-batch")


def close_publish(root,sha,owner,raw,fetch,*,published=None,push=None):
    """One clean checkout, exact reviewed files, ordinary fast-forward only.

    A receipt is not acceptance. The coordinator explicitly reviews every
    literal against its artifact before requesting this command. Never push
    on an unknown snapshot, dirty local tree or changed published base.
    """
    from types import SimpleNamespace
    from host_watch import clean,published_main,publication_blob,git_read,enable_safe_git_environment
    enable_safe_git_environment()
    refuse_unless(set(raw)=={"receipt","evidenceFiles","confirmed"} and raw["confirmed"] is True,"ACCEPTANCE_CLOSE_EXPLICIT_PUBLICATION_REQUIRED")
    receipt=verify_close_receipt(raw["receipt"],owner);members=receipt["members"]
    # A legacy receipt carries no durable proof of previous push attempts.
    # Never auto-unreserve or publish it from a new checkout; reconcile first.
    refuse_unless(CLOSE_RECOVERY_NONCE in receipt,"ACCEPTANCE_CLOSE_LEGACY_RECEIPT_RECONCILE_REQUIRED")
    refuse_unless(receipt["repoSha"]==sha,"ACCEPTANCE_CLOSE_REPLAN_ON_CURRENT_PIN")
    files=raw["evidenceFiles"]
    refuse_unless(isinstance(files,dict) and set(files)=={r["id"] for r in members},"ACCEPTANCE_CLOSE_EXACT_REVIEW_REQUIRED")
    for member in members:
        path=outside_repo(files[member["id"]],root,secret=True)
        refuse_unless(path.is_file() and 0<path.stat().st_size<=16*1024*1024,"ACCEPTANCE_CLOSE_EVIDENCE_FILE_BOUND")
        refuse_unless(hashlib.sha256(path.read_bytes()).hexdigest()==member["evidenceSha256"],"ACCEPTANCE_CLOSE_EVIDENCE_FILE_CHANGED")
    clean(root,sha);remote_head=published or (lambda:published_main(root))
    def verify_push_destination():
        configured=git_read(root,"config","--get","remote.origin.url").strip()
        effective=git_read(root,"remote","get-url","origin").strip()
        pushes=git_read(root,"remote","get-url","--push","--all","origin").splitlines()
        refuse_unless(configured and effective.casefold()==configured.casefold() and len(pushes)==1
                      and pushes[0].strip().casefold()==effective.casefold(),"ACCEPTANCE_CLOSE_PUSH_DESTINATION_UNVERIFIED")
    verify_push_destination()
    def stale_base_before_push(local_commit=None):
        # Called only by definite remote-SHA mismatch branches BEFORE this
        # invocation attempts any push. Keep evidence leases and any exact
        # local commit. Never retry a mutation or demote after an unknown push.
        details={"receiptDigest":receipt["receiptDigest"]}
        if local_commit is not None:details["localCommit"]=local_commit
        expected={"status":"ACCEPTANCE_CLOSE_UNRESERVED","repoSha":sha,"owner":owner,
                  "receiptDigest":receipt["receiptDigest"],"accepted":False,"executionAllowed":False}
        try:demoted=fetch(snapshot_request(sha,"close-unreserve",receipt=receipt),10.0)
        except (OSError,ValueError,subprocess.SubprocessError):demoted=None
        if demoted==expected:
            return hold("ACCEPTANCE_CLOSE_PUBLISHED_BASE_CHANGED",reservationDemoted=True,evidenceRetained=True,**details)
        return hold("ACCEPTANCE_CLOSE_UNRESERVE_RECONCILE_REQUIRED",publishedBaseChanged=True,reservationDemoted=False,**details)
    if remote_head()!=sha:return stale_base_before_push()
    _,active=complete_snapshot(root,sha,owner,fetch)
    selected=close_evidence_rows(active,owner,members,receipt=receipt)
    for member,row in zip(members,selected):close_source_parity(root,sha,member,row)
    close_tested_card_parity(root,sha,members)
    patch=close_document_plan(root,sha,members)
    refuse_unless(sorted(patch)==receipt["writePaths"],"ACCEPTANCE_CLOSE_DOCUMENT_SCOPE_CHANGED")
    # Recheck the exact own promoted claim after the review/patch work; no
    # long SQLite transaction and no restriction on unrelated ordinary claims.
    _,now=complete_snapshot(root,sha,owner,fetch)
    refuse_unless(close_evidence_rows(now,owner,members,receipt=receipt)==selected,"ACCEPTANCE_CLOSE_EVIDENCE_CHANGED")
    clean(root,sha)
    for path,blob in patch.items():
        plan.exact_path(root,path);(root/path).write_bytes(blob)
    def git_action(*args):
        subprocess.run(["git","-C",str(root),"--no-replace-objects",*args],check=True,
                       stdin=subprocess.DEVNULL,stdout=subprocess.PIPE,stderr=subprocess.PIPE,timeout=60)
    git_action("--literal-pathspecs","add","--",*sorted(patch))
    staged=git_read(root,"diff","--cached","--name-only","-z")
    refuse_unless(set(staged.rstrip("\0").split("\0"))==set(patch),"ACCEPTANCE_CLOSE_STAGED_SCOPE_CHANGED")
    for path,blob in patch.items():
        actual=subprocess.check_output(["git","-C",str(root),"--no-replace-objects","show",":"+path],stderr=subprocess.PIPE,timeout=10)
        refuse_unless(actual==blob,"ACCEPTANCE_CLOSE_STAGED_BYTES_CHANGED")
    git_action("commit","-m","Accept reviewed IDs "+", ".join(row["id"] for row in members))
    target=git_read(root,"rev-parse","--verify","HEAD").strip();clean(root,target)
    base=SimpleNamespace(root=root,sha=sha);view=SimpleNamespace(root=root,sha=target)
    refuse_unless(git_read(root,"rev-list","--parents","-n","1",target).split()==[target,sha],"ACCEPTANCE_CLOSE_DIRECT_COMMIT_REQUIRED")
    change=git_read(root,"diff-tree","--no-commit-id","--name-only","--no-renames","-r","-z",sha,target)
    refuse_unless(set(change.rstrip("\0").split("\0"))==set(patch),"ACCEPTANCE_CLOSE_COMMIT_SCOPE_CHANGED")
    for path,blob in patch.items():
        mode,actual=publication_blob(view,path)
        refuse_unless(mode==publication_blob(base,path)[0] and actual==blob,"ACCEPTANCE_CLOSE_COMMITTED_BYTES_CHANGED")
    # Never force, never silently rebase, never lose a competing main update.
    # A definite stale base before any push can return only the own short
    # publication lock to evidence. An unknown push leaves everything intact.
    if remote_head()!=sha:return stale_base_before_push(target)
    try:
        _,last=complete_snapshot(root,sha,owner,fetch)
        refuse_unless(close_evidence_rows(last,owner,members,receipt=receipt)==selected,"ACCEPTANCE_CLOSE_EVIDENCE_CHANGED")
    except (OSError,ValueError,subprocess.SubprocessError):
        return hold("ACCEPTANCE_CLOSE_RESERVATION_CHANGED_BEFORE_PUSH",localCommit=target,receiptDigest=receipt["receiptDigest"])
    verify_push_destination()
    if CLOSE_RECOVERY_NONCE in receipt:
        # Never push without a durable exact candidate attempt. A lost response
        # does not authorize either a retry or an unreserve after a recorded attempt.
        raw_commit=subprocess.check_output(["git","-C",str(root),"--no-replace-objects","cat-file","commit",target],stderr=subprocess.PIPE,timeout=10)
        encoded_commit=base64.b64encode(raw_commit).decode("ascii")
        proof=close_commit_proof(sha,target,encoded_commit)
        try:attempt=fetch(snapshot_request(sha,"close-attempt",receipt=receipt,candidateSha=target,candidateCommit=encoded_commit),60.0)
        except (OSError,ValueError,subprocess.SubprocessError):attempt=None
        if attempt!=close_attempt_receipt(sha,owner,receipt,proof):
            if isinstance(attempt,dict) and attempt.get("reason")=="ACCEPTANCE_CLOSE_PUBLISHED_BASE_CHANGED":return stale_base_before_push(target)
            return hold("ACCEPTANCE_CLOSE_ATTEMPT_RECONCILE_REQUIRED",localCommit=target,receiptDigest=receipt["receiptDigest"])
    try:
        verify_push_destination()
        if push is None:git_action("push","--no-follow-tags","origin",target+":refs/heads/main")
        else:push(target)
        if remote_head()!=target:return hold("ACCEPTANCE_CLOSE_PUSH_OUTCOME_UNKNOWN_RECONCILE",localCommit=target,receiptDigest=receipt["receiptDigest"])
    except (OSError,ValueError,subprocess.SubprocessError):
        return hold("ACCEPTANCE_CLOSE_PUSH_OUTCOME_UNKNOWN_RECONCILE",localCommit=target,receiptDigest=receipt["receiptDigest"])
    try:released=fetch(snapshot_request(sha,"close-release",receipt=receipt),10.0)
    except (OSError,ValueError,subprocess.SubprocessError):released={"status":"HOLD"}
    return {"status":"ACCEPTANCE_CLOSE_PUBLISHED" if released.get("status")=="ACCEPTANCE_CLOSE_RELEASED" else "ACCEPTANCE_CLOSE_PUBLISHED_RELEASE_PENDING",
            "repoSha":target,"oldRepoSha":sha,"receiptDigest":receipt["receiptDigest"],"closedIds":[r["id"] for r in members],
            "releasedCount":released.get("releasedCount",0),"accepted":False,"executionAllowed":False}


HOST_GROUP_CLI_ACTIONS=("group-host-adopt","group-host-adoption-status","group-reserve","group-reserve-status","group-reserve-cancel","group-publish-prepare",
                        "group-publish-attempt","group-publish-finalize","group-publish-abort","group-publish-status","group-publish-reconcile")


class SafeParser(argparse.ArgumentParser):
    def error(self,message):
        # Never echo an accidentally pasted pairing code or credential argument.
        self.exit(2,"HOLD: INVALID_CLAIMS_CLI_ARGUMENTS\n")


def main(argv=None):
    p=SafeParser(description=__doc__,allow_abbrev=False)
    p.add_argument("action",choices=["init","serve","preflight","rollover","list","status","check","acquire","release","dashboard","pair-code","pair-status","enroll","rebind","host-release-approved",*HOST_GROUP_CLI_ACTIONS,*CLOSE_CLIENT_ACTIONS])
    p.add_argument("--repo",required=True); p.add_argument("--sha",required=True)
    p.add_argument("--db"); p.add_argument("--index"); p.add_argument("--grants"); p.add_argument("--old-sha")
    p.add_argument("--group-publication-config",help="explicit ACL-private reviewed local host group config")
    p.add_argument("--prepare-digest",help="exact immutable prepare digest, host group attempt/finalize/abort only")
    p.add_argument("--group-claim-id",help="exact group reservation ID for pre-prepare cancellation")
    p.add_argument("--receipt-digest",help="exact reservation receipt digest for pre-prepare cancellation")
    p.add_argument("--confirm-no-publish-attempt",action="store_true",help="host independently verified never attempted any external push; pre-attempt abort only")
    p.add_argument("--confirm-reviewed-host-migration",action="store_true",help="explicit reviewed migration on the actual live registry; group-host-adopt only")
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
    publication_options={"--group-publication-config","--prepare-digest","--group-claim-id","--receipt-digest","--confirm-no-publish-attempt",
                         "--confirm-reviewed-host-migration"}
    options=[v.split("=",1)[0] for v in raw if v.startswith("--")]
    if args.action in HOST_GROUP_CLI_ACTIONS:
        allowed={"--repo","--sha","--group-publication-config"}
        if args.action in ("group-publish-attempt","group-publish-finalize","group-publish-abort"):allowed.add("--prepare-digest")
        if args.action=="group-publish-abort":allowed.add("--confirm-no-publish-attempt")
        if args.action=="group-reserve-cancel":allowed|={"--group-claim-id","--receipt-digest"}
        if args.action=="group-host-adopt":allowed.add("--confirm-reviewed-host-migration")
        if set(options)!=allowed or len(options)!=len(allowed):p.error("unexpected host group options")
        try:
            from host_watch import run_group_publication_cli
            result=run_group_publication_cli(args.action,args.repo,args.sha,args.group_publication_config,
                      prepare_digest=args.prepare_digest,group_claim_id=args.group_claim_id,receipt_digest=args.receipt_digest,
                      no_external_attempt_confirmed=args.confirm_no_publish_attempt,
                      confirmed_migration=args.confirm_reviewed_host_migration)
        except plan.Refusal as exc:result=hold(str(exc))
        except (ValueError,TypeError,KeyError,OSError,sqlite3.Error,RecursionError,subprocess.SubprocessError):
            result=hold("GROUP_HOST_PROOF_OR_REGISTRY_UNAVAILABLE")
        except KeyboardInterrupt:result=hold("GROUP_HOST_INTERRUPTED_RECONCILE_STATUS")
        print(json.dumps(result,ensure_ascii=True,separators=(",",":")))
        return 2 if result["status"]=="HOLD" else 0
    if set(options)&publication_options:p.error("host group options only")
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
        refuse_unless(not args.leaf_sha256 or (args.action in ("list","acquire","release","dashboard",*CLOSE_CLIENT_ACTIONS) and args.ca),"CLAIMS_TLS_PIN_CLIENT_CA_REQUIRED")
        refuse_unless(auto_client or args.action in ("rebind",*CLOSE_CLIENT_ACTIONS) or not args.claims_config,"CLAIMS_CONFIG_ONLY_FOR_REBIND")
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
                try:
                    db.execute("BEGIN")
                    registry._active_units(db)
                    try:witness=listener_adoption_witness(registry,db,args.grants)
                    except Exception:witness=None  # Ordinary v1 serving does not depend on optional migration witness.
                finally: db.close()
                with make_server(registry,args.bind,args.port,args.cert,args.key,args.enrollment_ca) as server:
                    print(json.dumps({"status":"SERVING","repoSha":registry.sha,"tls":args.cert is not None,
                                      "groupAdoptionWitness":witness}),flush=True)
                    if watcher is not None:
                        watcher.start(server,lambda result:print(json.dumps(result,ensure_ascii=True,separators=(",",":")),flush=True))
                    try: server.serve_forever()
                    finally:
                        if watcher is not None: watcher.stop()
                return 0
        else:
            if args.action in CLOSE_CLIENT_ACTIONS:
                # New commands use the already enrolled private client config;
                # never put a token in argv, JSON input or output.
                refuse_unless(args.claims_config and not (args.endpoint or args.auth_file or args.ca or args.leaf_sha256),"ACCEPTANCE_CLOSE_ENROLLED_CONFIG_REQUIRED")
                from claims_client import verify_private
                import pairing
                pin,auth_file,ca_file=verify_private(args.claims_config,root,sys.modules[__name__],pairing)
                refuse_unless(pin["repoSha"]==args.sha,"CLAIMS_CONFIG_PIN_OR_SCHEMA_MISMATCH")
                args.endpoint=pin["endpoint"];args.auth_file=str(auth_file);args.ca=str(ca_file);args.leaf_sha256=pin["leafSha256"]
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
                fields={"acquire":{"candidate"},"release":{"id","claimId"},"close-reserve":{"members"},
                        "close-unreserve":{"receipt"},"close-release":{"receipt"},"close-publish":{"receipt","evidenceFiles","confirmed"},"evidence-acquire-batch":{"candidates"}}
                refuse_unless(set(raw)==fields.get(args.action),"INVALID_CLIENT_REQUEST")
                if args.action!="close-publish":request.update(raw)
                if args.action=="close-reserve":request["recoveryProtocol"]=CLOSE_RECOVERY_PROTOCOL
            owner=owner_key(auth["owner"]); secret=token(auth["token"])
            ca=outside_repo(args.ca,root,secret=True) if args.ca else None
            if args.action=="close-publish":
                def fetch(value,timeout):return remote(args.endpoint,owner,secret,value,ca,leaf_sha256=args.leaf_sha256,timeout=timeout)
                result=close_publish(root,args.sha,owner,raw,fetch)
            elif args.action=="dashboard":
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
