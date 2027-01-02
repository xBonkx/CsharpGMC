"""Metadata-only admission for the single existing managed QA target.

A reviewed backend must authenticate inputs independently. This module cannot
authorize SQL, launch, writes, or a PASS. Additive fixture setup is separate.
"""
from __future__ import annotations

import re

SCHEMA = "gmc-forge.managed-target.v1"
SCHEMA_SHARED = "gmc-forge.managed-target.v2-readonly-shared"
SERVER = "WIN-PJILKU9M5U1"
PC2_CLIENT = "WIN-03810OJ4GLM"
CATALOG = "GmcSmetaPilot_Test_Home_20261224_153318"
DB_ID = 193
DB_GUID = "8e351f6a-2b90-4dc4-be79-558d3593a4b7"
MECHANISM = "managed-test-home-native-runtime"

class Refused(ValueError):
    pass

def need(ok, reason):
    if not ok:
        raise Refused(reason)

def fields(v, keys, reason):
    need(type(v) is dict and set(v) == set(keys.split()), reason)
    return v

def pin(v, n, reason):
    need(type(v) is str and re.fullmatch(r"[a-f0-9]{%s}" % n, v) is not None
         and int(v, 16) != 0, reason)
    return v

def guid(v, reason):
    need(type(v) is str and re.fullmatch(r"[a-f0-9]{8}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{12}", v) is not None
         and v != "00000000-0000-0000-0000-000000000000", reason)
    return v

def number(v, minimum, reason):
    need(type(v) is int and minimum <= v <= 2**63 - 1, reason)
    return v

def token(v, reason):
    need(type(v) is str and re.fullmatch(r"[A-Za-z0-9_.:-]{1,96}", v) is not None, reason)
    return v

def ids(v, reason, cap=10000):
    need(type(v) is list and 0 < len(v) <= cap
         and all(type(x) is int and 0 < x <= 2**63 - 1 for x in v)
         and v == sorted(set(v)), reason)

def same(a, b):
    # bool/int and int/float are not interchangeable metadata witnesses.
    if type(a) is not type(b):
        return False
    if type(a) is dict:
        return set(a) == set(b) and all(same(v, b[k]) for k, v in a.items())
    if type(a) is list:
        return len(a) == len(b) and all(same(x, y) for x, y in zip(a,b))
    return a == b

def owner_for_target(v):
    """Validate metadata and identify the exact reviewed client, not its live identity."""
    fields(v,"serverMachine serverInstance database databaseId databaseGuid clientMachine endpoint contractVersion deployment epoch profileSha256 approvedTargetSha256 principalSha256","TARGET_SCHEMA")
    need(v["serverMachine"] == SERVER and v["serverInstance"]=="default"
         and v["database"]==CATALOG and same(v["databaseId"],DB_ID) and v["databaseGuid"]==DB_GUID,
         "SOLE_DESIGNATED_TARGET_REQUIRED")
    client=token(v["clientMachine"],"CLIENT_MACHINE_REQUIRED")
    # Canonical endpoint values from the reviewed local profile, not a connection string.
    if client == SERVER:
        need(v["endpoint"] in ("localhost","tcp:localhost,1433"),"OWNER_LOCAL_ENDPOINT_REQUIRED")
        owner="pc1"
    else:
        need(client==PC2_CLIENT,"REVIEWED_CLIENT_MACHINE_REQUIRED")
        need(v["endpoint"] in ("tcp:192.168.101.13,1433","tcp:"+SERVER+",1433"),"REMOTE_OWNER_ENDPOINT_REQUIRED")
        owner="pc2"
    # Current approved runtime is specifically v1. A v2 profile needs its own review.
    need(same(v["contractVersion"],1),"REVIEWED_RUNTIME_CONTRACT_REQUIRED")
    pin(v["deployment"],32,"DEPLOYMENT_REQUIRED"); guid(v["epoch"],"EPOCH_REQUIRED")
    for k in ("profileSha256","approvedTargetSha256","principalSha256"):
        pin(v[k],64,"TARGET_PIN_REQUIRED")
    return owner

def target(v):
    owner_for_target(v)

def build(v):
    fields(v,"productSha toolingSha executableSha256 assemblySha256 qualifiedProcessId peerQualifiedProcessId warmRuntime","BUILD_SCHEMA")
    for k,n in (("productSha",40),("toolingSha",40),("executableSha256",64),("assemblySha256",64)):
        pin(v[k],n,"BUILD_PIN_REQUIRED")
    number(v["qualifiedProcessId"],1,"WARM_PID_REQUIRED")
    peer=v["peerQualifiedProcessId"]
    if peer is not None:
        number(peer,1,"PEER_PID_REQUIRED")
        need(peer!=v["qualifiedProcessId"],"DISTINCT_PEER_PID_REQUIRED")
    need(v["warmRuntime"] is True,"WARM_RUNTIME_REQUIRED")

def scenario(v):
    fields(v,"mode operations expectedCtDelta requiresUnknownAckRecovery","SCENARIO_SCHEMA")
    mode=v["mode"]; ops=v["operations"]; delta=number(v["expectedCtDelta"],0,"CT_DELTA_REQUIRED")
    need(mode in ("read_only","mutating_reversible") and type(v["requiresUnknownAckRecovery"]) is bool,
         "MODE_REQUIRED")
    need(type(ops) is list and len(ops)<=100,"BOUNDED_OPERATIONS_REQUIRED")
    if mode=="read_only":
        need(not ops and delta==0 and v["requiresUnknownAckRecovery"] is False,"READ_ONLY_NO_OPERATIONS")
        return
    need(bool(ops) and delta==len(ops),"ONE_CONFIRMED_TRANSACTION_PER_OPERATION_REQUIRED")
    forward=set(); inverse=set()
    for i,op in enumerate(ops):
        fields(op,"role kind inverseOf scopeSha256","OPERATION_SCHEMA")
        need(op["role"] in ("wpf","peer","setup"),"ACTOR_ROLE_REQUIRED")
        token(op["kind"],"OPERATION_KIND_REQUIRED"); pin(op["scopeSha256"],64,"OPERATION_SCOPE_PIN_REQUIRED")
        ref=op["inverseOf"]
        if ref is None:
            forward.add(i)
        else:
            need(type(ref) is int and ref in forward and ref not in inverse and
                 ops[ref]["role"]==op["role"] and ops[ref]["scopeSha256"]==op["scopeSha256"],
                 "EXACT_OWN_INVERSE_REQUIRED")
            inverse.add(ref)
    need(forward==inverse and any(op["role"]=="wpf" for op in ops),"ALL_FORWARD_OPERATIONS_INVERTED_REQUIRED")

def baseline(v, mode):
    fields(v,"journalCount ctVersion trackingBegin journalTableObjectId complete priorJournalPrefixSha256 owner ownerNamespaceProofSha256 ownerFingerprintSha256 targetRowsSha256 collateralSha256","BASELINE_SCHEMA")
    number(v["journalCount"],0,"JOURNAL_BASELINE_REQUIRED")
    number(v["ctVersion"],0,"CT_BASELINE_REQUIRED")
    number(v["trackingBegin"],0,"TRACKING_BEGIN_REQUIRED")
    number(v["journalTableObjectId"],1,"JOURNAL_TABLE_REQUIRED")
    need(v["complete"] is True and v["ctVersion"]>=v["trackingBegin"],"COMPLETE_CURSOR_REQUIRED")
    for k in ("priorJournalPrefixSha256","ownerNamespaceProofSha256","ownerFingerprintSha256","targetRowsSha256","collateralSha256"):
        pin(v[k],64,"NATIVE_BASELINE_HASH_REQUIRED")
    o=fields(v["owner"],"namespace kind fixtureId ownerMarker objectId documentIds systemIds positionIds synthetic","OWNER_SCHEMA")
    token(o["kind"],"OWNER_KIND_REQUIRED"); number(o["objectId"],1,"OBJECT_ID_REQUIRED")
    ids(o["documentIds"],"EXACT_DOCUMENT_IDS_REQUIRED",32)
    ids(o["systemIds"],"EXACT_SYSTEM_IDS_REQUIRED")
    ids(o["positionIds"],"EXACT_POSITION_IDS_REQUIRED")
    if o["synthetic"] is True:
        fixture=pin(o["fixtureId"],32,"FIXTURE_ID_REQUIRED")
        need(o["namespace"]=="gmc-managed-qa" and o["ownerMarker"]=="GMC-QA-MANAGED-"+fixture,
             "SYNTHETIC_OWNER_MARKER_REQUIRED")
    else:
        need(mode=="read_only" and o["synthetic"] is False and o["namespace"]=="existing-read-only"
             and o["fixtureId"] is None and o["ownerMarker"] is None,"SYNTHETIC_OWNER_REQUIRED")

def shared_cohort(v, m):
    """Metadata for two read-only participants on the same reviewed client.

    The reviewed observer must independently authenticate the complete central
    registry and native SQL session/process identities. Repeated user fields
    are not that proof. A writer or uncertain outcome remains globally exclusive.
    """
    owner=owner_for_target(m["target"])
    fields(v,"snapshotDigest registryProofSha256 complete authenticatedOwner exactRepoPin noTargetWriter participants","SHARED_COHORT_SCHEMA")
    pin(v["snapshotDigest"],64,"SHARED_SNAPSHOT_DIGEST_REQUIRED")
    need(v["registryProofSha256"]==m["evidence"]["registryProofSha256"] and v["complete"] is True
         and v["authenticatedOwner"]==owner and v["exactRepoPin"]==m["lease"]["repoSha"]
         and v["noTargetWriter"] is True,"SHARED_VERIFIED_REGISTRY_REQUIRED")
    need(m["lease"]["owner"]==owner and m["build"]["peerQualifiedProcessId"] is not None,
         "SHARED_LOCAL_QUALIFIED_PAIR_REQUIRED")
    rows=v["participants"]
    need(type(rows) is list and len(rows)==2,"SHARED_EXACT_TWO_PARTICIPANTS_REQUIRED")
    seen_claims=set(); seen_tasks=set(); seen_pids=set(); seen_sessions=set()
    own=None
    for row in rows:
        fields(row,"claimId taskId owner processId processStartUtcTicks executableSha256 profileSha256 principalSha256 documentIds readMechanisms writeMechanisms nativeSessions","SHARED_PARTICIPANT_SCHEMA")
        claim=pin(row["claimId"],32,"SHARED_CLAIM_ID_REQUIRED")
        task=token(row["taskId"],"SHARED_TASK_REQUIRED")
        pid=number(row["processId"],1,"SHARED_PROCESS_ID_REQUIRED")
        number(row["processStartUtcTicks"],1,"SHARED_PROCESS_START_REQUIRED")
        need(row["owner"]==owner and claim not in seen_claims and task not in seen_tasks and pid not in seen_pids
             and row["executableSha256"]==m["build"]["executableSha256"]
             and row["profileSha256"]==m["target"]["profileSha256"]
             and row["principalSha256"]==m["target"]["principalSha256"],"SHARED_DISTINCT_EXACT_PROCESSES_REQUIRED")
        ids(row["documentIds"],"SHARED_EXACT_DOC_IDS_REQUIRED",10)
        mechanisms=sorted([MECHANISM,*("qa-testhome-193-doc"+str(i) for i in row["documentIds"])])
        need(same(row["readMechanisms"],mechanisms) and same(row["writeMechanisms"],[]),"SHARED_READ_MECHANISM_ONLY")
        sessions=row["nativeSessions"]
        need(type(sessions) is list and 1<=len(sessions)<=32,"SHARED_NATIVE_SESSIONS_REQUIRED")
        prior=0
        for session in sessions:
            fields(session,"sessionId loginUtcTicks","SHARED_NATIVE_SESSION_SCHEMA")
            sid=number(session["sessionId"],1,"SHARED_SQL_SESSION_REQUIRED")
            number(session["loginUtcTicks"],1,"SHARED_SQL_LOGIN_REQUIRED")
            need(sid>prior and sid not in seen_sessions,"SHARED_DISTINCT_NATIVE_SESSIONS_REQUIRED")
            prior=sid;seen_sessions.add(sid)
        seen_claims.add(claim);seen_tasks.add(task);seen_pids.add(pid)
        if claim==m["runId"]:own=row
    need([r["claimId"] for r in rows]==sorted(seen_claims)
         and seen_pids=={m["build"]["qualifiedProcessId"],m["build"]["peerQualifiedProcessId"]}
         and own is not None and own["taskId"]==m["taskId"]
         and own["processId"]==m["build"]["qualifiedProcessId"]
         and same(own["documentIds"],m["baseline"]["owner"]["documentIds"]),
         "SHARED_EXACT_OWN_CLAIM_REQUIRED")


def result(status, **extra):
    return {"status":status,"executionAllowed":False,"currentPass":False,**extra}

def validate_review_only(manifest, observed):
    try:
        shared=type(manifest) is dict and manifest.get("schema")==SCHEMA_SHARED
        suffix=" sharedCohort" if shared else ""
        m=fields(manifest,"schema taskId runId approval target build lease baseline scenario evidence casePayload"+suffix,"MANIFEST_SCHEMA")
        o=fields(observed,"target build lease baseline evidence casePayload runtime registry"+suffix,"OBSERVED_SCHEMA")
        need(m["schema"] in (SCHEMA,SCHEMA_SHARED),"SCHEMA_REQUIRED"); token(m["taskId"],"TASK_ID_REQUIRED")
        run=pin(m["runId"],32,"RUN_ID_REQUIRED")
        a=fields(m["approval"],"managedSingleDatabase reviewed","APPROVAL_SCHEMA")
        need(a["managedSingleDatabase"] is True and type(a["reviewed"]) is bool,"MANAGED_ONLY_REQUIRED")
        owner=owner_for_target(m["target"])
        build(m["build"]); scenario(m["scenario"]); baseline(m["baseline"],m["scenario"]["mode"])
        if shared:need(m["scenario"]["mode"]=="read_only","SHARED_READ_ONLY_REQUIRED")
        if owner=="pc2":need(m["scenario"]["mode"]=="read_only","REMOTE_READ_ONLY_REQUIRED")
        l=fields(m["lease"],"forgeClaimId standLeaseId owner repoSha targetGuid runId mechanism exclusive scopeConfirmed","LEASE_SCHEMA")
        need(l["forgeClaimId"]==l["standLeaseId"]==l["runId"]==run and l["mechanism"]==MECHANISM
             and l["owner"]==owner
             and l["repoSha"]==m["build"]["toolingSha"] and l["targetGuid"]==DB_GUID and
             l["exclusive"] is (not shared) and l["scopeConfirmed"] is True,"EXACT_SHARED_OR_EXCLUSIVE_LEASE_REQUIRED" if shared else "EXACT_EXCLUSIVE_LEASE_REQUIRED")
        e=fields(m["evidence"],"approvedTargetSha256 nativeBeforeSha256 buildReviewSha256 leaseProofSha256 registryProofSha256","EVIDENCE_SCHEMA")
        for value in e.values():
            pin(value,64,"EVIDENCE_PIN_REQUIRED")
        need(e["approvedTargetSha256"]==m["target"]["approvedTargetSha256"],"APPROVED_TARGET_PIN_MISMATCH")
        payload=fields(m["casePayload"],"schema basename sha256","CASE_PAYLOAD_SCHEMA")
        schemas=("gmc-forge.managed-group-owner.v1","gmc-forge.managed-supplier-owner.v1","gmc-forge.managed-readonly-owner.v1")
        need(payload["schema"] in schemas and (payload["schema"]==schemas[2])==(m["scenario"]["mode"]=="read_only"),
             "CASE_PAYLOAD_MODE_MISMATCH")
        name=payload["basename"]
        need(type(name) is str and re.fullmatch(r"[A-Za-z0-9_-]{1,96}[.]json",name) is not None
             and re.fullmatch(r"(?i)(con|prn|aux|nul|com[1-9]|lpt[1-9])[.]json",name) is None,
             "CASE_PAYLOAD_BASENAME_REQUIRED")
        pin(payload["sha256"],64,"CASE_PAYLOAD_SHA_REQUIRED")
        for k in ("target","build","baseline","lease","evidence","casePayload"):
            need(same(m[k],o[k]),"OBSERVED_"+k.upper()+"_MISMATCH")
        r=fields(o["runtime"],"identityGuidIndependentlyVerified verifiedTls missingPermissionCount principalSha256 guardReady actualWpfQualified peerWpfQualified unmanagedSessionCount","RUNTIME_PROOF_SCHEMA")
        need(r["identityGuidIndependentlyVerified"] is True and r["verifiedTls"] is True
             and same(r["missingPermissionCount"],0) and r["principalSha256"]==m["target"]["principalSha256"]
             and r["guardReady"] is True and r["actualWpfQualified"] is True
             and r["peerWpfQualified"] is (m["build"]["peerQualifiedProcessId"] is not None)
             and same(r["unmanagedSessionCount"],0),"RUNTIME_GUID_TLS_ACCESS_GUARD_REQUIRED")
        reg=fields(o["registry"],"complete markerAbsent thisRunRecorded unresolvedOnTarget authenticatedOwner exactRepoPin","REGISTRY_SCHEMA")
        need(reg["complete"] is True and reg["markerAbsent"] is True and reg["thisRunRecorded"] is False
             and reg["unresolvedOnTarget"] is False and reg["authenticatedOwner"]==l["owner"]
             and reg["exactRepoPin"]==l["repoSha"],"CONSUMED_UNKNOWN_OR_INCOMPLETE_HOLD")
        if shared:
            shared_cohort(m["sharedCohort"],m)
            need(same(m["sharedCohort"],o["sharedCohort"]),"OBSERVED_SHARED_COHORT_MISMATCH")
        return result("READY_FOR_REVIEW",taskId=m["taskId"],runId=run,
                      journalStart=m["baseline"]["journalCount"],ctStart=m["baseline"]["ctVersion"],
                      **({"leaseMode":"shared_read_only","backgroundConcurrency":2,"nativeBackendApproved":False,
                          "timingMode":"concurrent_not_solo_baseline"} if shared else {}))
    except Refused as exc:
        return result("HOLD",reason=str(exc))
    except (TypeError,KeyError,RecursionError):
        return result("HOLD",reason="INVALID_MANAGED_METADATA")

def compare_terminal(manifest, observed_before, terminal):
    """Match reviewed consistent metadata, NOT acknowledgement or native PASS.

    The typed scenario supplies scope and exact inverse evidence; raw SQL receipt
    bytes alone cannot prove application/ACK. Fenced and additive cases need a
    separate reviewed policy; never force them through this reversible schema.
    """
    admission=validate_review_only(manifest,observed_before)
    if admission["status"]!="READY_FOR_REVIEW":
        return admission
    try:
        m=manifest; b=m["baseline"]; s=m["scenario"]; ops=s["operations"]; shared=m["schema"]==SCHEMA_SHARED
        suffix=" sharedCohort leaseContinuousHeld" if shared else ""
        t=fields(terminal,"target runId journalCount ctVersion trackingBegin journalTableObjectId priorJournalPrefixSha256 ownerFingerprintSha256 targetRowsSha256 collateralSha256 complete uncertain unknownAckRecoveryObserved unknownAckRecoveryProofSha256 unmanagedSessionCount markerConsumed markerSha256 standLeaseId leaseExclusiveHeld terminalProofSha256 receipts"+suffix,"TERMINAL_SCHEMA")
        need(same(t["target"],m["target"]) and t["runId"]==m["runId"] and t["complete"] is True
             and t["uncertain"] is False,"TERMINAL_IDENTITY_OR_UNKNOWN")
        need(t["markerConsumed"] is True and t["standLeaseId"]==m["lease"]["standLeaseId"]
             and t["leaseExclusiveHeld"] is (not shared),"TERMINAL_MARKER_LEASE_REQUIRED")
        if shared:
            # The current complete registry proof may have a different snapshot
            # digest after unrelated source-only claim changes. The two exact
            # participants, native sessions, identity and own continuous lease
            # must still match. No writes or consumed/uncertain run are allowed.
            cohort=t["sharedCohort"]
            fields(cohort,"snapshotDigest registryProofSha256 complete authenticatedOwner exactRepoPin noTargetWriter participants","SHARED_COHORT_SCHEMA")
            pin(cohort["registryProofSha256"],64,"SHARED_TERMINAL_REGISTRY_PROOF_REQUIRED")
            final_manifest=dict(m,evidence=dict(m["evidence"],registryProofSha256=cohort["registryProofSha256"]))
            shared_cohort(cohort,final_manifest)
            need(t["leaseContinuousHeld"] is True and same(cohort["participants"],m["sharedCohort"]["participants"]),
                 "SHARED_COHORT_OR_CONTINUOUS_LEASE_CHANGED")
        pin(t["markerSha256"],64,"TERMINAL_MARKER_HASH_REQUIRED")
        need(t["unknownAckRecoveryObserved"] is s["requiresUnknownAckRecovery"],"UNKNOWN_ACK_RECOVERY_EVIDENCE_REQUIRED")
        if s["requiresUnknownAckRecovery"]:
            pin(t["unknownAckRecoveryProofSha256"],64,"UNKNOWN_ACK_RECOVERY_PROOF_REQUIRED")
        else:
            need(t["unknownAckRecoveryProofSha256"] is None,"UNEXERCISED_UNKNOWN_ACK_CLAIM")
        need(same(t["unmanagedSessionCount"],0),"UNMANAGED_SESSION_HOLD")
        pin(t["terminalProofSha256"],64,"TERMINAL_PROOF_HASH_REQUIRED")
        need(same(t["journalCount"],b["journalCount"]+len(ops)) and same(t["ctVersion"],b["ctVersion"]+s["expectedCtDelta"])
             and same(t["trackingBegin"],b["trackingBegin"]) and same(t["journalTableObjectId"],b["journalTableObjectId"]),
             "TERMINAL_JOURNAL_CT_MISMATCH")
        for k in ("priorJournalPrefixSha256","ownerFingerprintSha256","targetRowsSha256","collateralSha256"):
            need(t[k]==b[k],"TERMINAL_RESTORATION_MISMATCH")
        receipts=t["receipts"]; need(type(receipts) is list and len(receipts)==len(ops),"TERMINAL_RECEIPT_COUNT_MISMATCH")
        op_ids=[]; sessions={}; receipt_hashes=set(); notification_hashes=set()
        for i,(expected, receipt) in enumerate(zip(ops,receipts)):
            fields(receipt,"operationId sessionId role kind outcome receiptSha256 notificationSha256 inverseOfOperationId scopeExact scopeSha256 journalOrdinal ctVersion","RECEIPT_SCHEMA")
            opid=pin(receipt["operationId"],32,"OPERATION_ID_REQUIRED")
            sid=pin(receipt["sessionId"],32,"SESSION_ID_REQUIRED")
            role=expected["role"]
            need(opid not in op_ids and receipt["role"]==role and receipt["kind"]==expected["kind"]
                 and receipt["outcome"]=="confirmed" and receipt["scopeExact"] is True
                 and receipt["scopeSha256"]==expected["scopeSha256"] and same(receipt["journalOrdinal"],b["journalCount"]+i+1)
                 and same(receipt["ctVersion"],b["ctVersion"]+i+1),"EXACT_RECEIPT_REQUIRED")
            need(role not in sessions or sessions[role]==sid,"ROLE_SESSION_CHANGED")
            need(all(other==role or other_sid!=sid for other,other_sid in sessions.items()),"DISTINCT_ROLE_SESSION_REQUIRED")
            sessions[role]=sid
            rh=pin(receipt["receiptSha256"],64,"RECEIPT_HASH_REQUIRED")
            nh=pin(receipt["notificationSha256"],64,"NOTIFICATION_HASH_REQUIRED")
            need(rh not in receipt_hashes and nh not in notification_hashes,"REPEATED_RECEIPT_OR_NOTIFICATION")
            receipt_hashes.add(rh); notification_hashes.add(nh)
            ref=expected["inverseOf"]
            need(receipt["inverseOfOperationId"]==(None if ref is None else op_ids[ref]),"INVERSE_RECEIPT_LINK_REQUIRED")
            op_ids.append(opid)
        return result("TERMINAL_METADATA_MATCHED")
    except Refused as exc:
        return result("HOLD",reason=str(exc))
    except (TypeError,KeyError,IndexError,RecursionError):
        return result("HOLD",reason="INVALID_TERMINAL_METADATA")
