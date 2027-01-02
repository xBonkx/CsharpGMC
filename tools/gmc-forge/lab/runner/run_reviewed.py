"""One-shot reviewed orchestration for pinned fixtures and managed openings.

The installed admission owns the exact case, paths and SHA. A role exit or
synthetic proof alone never establishes a product acceptance.
"""
from __future__ import annotations

import argparse
from dataclasses import dataclass
from datetime import datetime, timezone, timedelta
import hashlib
import json
import os
from pathlib import Path
import re
import tempfile
import time
import uuid

import role_recipe as rr
from case_policy import OPENING, PAIR, THREE, FIVE, case_policy

CASE=PAIR.case
ROLES=PAIR.roles
TIMEOUT_SECONDS=240
SHA=re.compile(r"[0-9a-f]{64}\Z")
COMMIT=re.compile(r"[0-9a-f]{40}\Z")
SESSION=re.compile(r"[0-9a-f]{32}\Z")
CONSUMED_B_GUID="70d797ac-e066-403f-bc60-c112655cc81d"
PER_ROLE_PROOF=PAIR.terminal_marker
PASS_PEER=PAIR.peer_pattern


class Refused(ValueError):
    """Fixed reason code, never raw native/process details."""


def need(condition, reason):
    if not condition:
        raise Refused(reason)


def sha(value):
    return isinstance(value,str) and SHA.fullmatch(value) is not None


def time_utc():
    return datetime.now(timezone.utc)


def canonical_digest(value):
    raw=json.dumps(value,ensure_ascii=True,sort_keys=True,separators=(",",":")).encode()
    return hashlib.sha256(raw).hexdigest()


def identity_valid(identity):
    if not isinstance(identity,tuple) or len(identity)!=3:
        return False
    gid,deploy,epoch=identity
    try:
        return (str(uuid.UUID(gid))==gid and uuid.UUID(gid).int!=0 and
                str(uuid.UUID(epoch))==epoch and uuid.UUID(epoch).int!=0 and SESSION.fullmatch(deploy) is not None and
                int(deploy,16)!=0)
    except (ValueError,TypeError,AttributeError):
        return False


@dataclass(frozen=True)
class Admission:
    # Constructed only by reviewed installed source, not a caller JSON/CLI argument.
    repo: Path
    manifest: Path
    run_dir: Path
    preflight_dir: Path
    repo_sha: str
    identity: tuple
    recipe_pin_sha: str
    manifest_sha: str
    preflight_sha: str
    native_j0_sha: str | None
    approved_target_sha: str
    exact_wrapper_sha: str
    native_oracle_sha: str
    terminal_oracle_sha: str
    original_native_sha: str
    approval_sha: str
    simulated: bool=False
    case: str=PAIR.case
    backend_pin_sha: str | None=None


# Admissions are registered only by separately reviewed installed code.
# Never populate these from a sidecar, environment, CLI, or historical marker.
LIVE_ADMISSIONS: tuple[Admission,...]=()
LIVE_ADAPTER_FACTORIES={}


@dataclass(frozen=True)
class RoleSpec:
    role: str
    executable: Path
    launcher: Path
    clear_environment: Path
    portable_digest: Path
    mode: str
    fixed_environment: tuple
    trace_dir: Path
    log_file: Path
    native_claim: str
    native_profile: str
    document_id: int
    position_id: int | None
    owner_id: int


@dataclass(frozen=True)
class OwnHandle:
    role: str
    token: str


def recipe_pin(r):
    # Role-specific log/profile keys deliberately excluded. Both roles must bind
    # identical exact fixture/build/preflight bytes and approved evidence.
    keys=("repoSha","case","manifestSha256","preflightResultSha256","preflightBoundHashes",
          "additionalObservedHashes","reviewedEvidenceSha256","fixedMode","variantSelector",
          "requiredRoles","expectedJournal","expectedPositionAudit","roleTargets")
    if r.get("case")==OPENING.case:
        need(r.get("managedOpeningProtocol")==OPENING.protocol,"MANAGED_ROLE_PROTOCOL_REQUIRED")
        keys+=("managedOpeningProtocol",)
    return canonical_digest({k:r[k] for k in keys})


def require_managed_fixture_name(a):
    if a.case==OPENING.case and not a.simulated:
        need(re.fullmatch(r"fixture-[a-f0-9]{32}",a.manifest.parent.name) is not None,
             "REVIEWED_MANAGED_FIXTURE_NAME_REQUIRED")


def validate_admission(admission, adapter):
    a=admission
    case_policy(a.case)
    need(identity_valid(a.identity),"INVALID_REVIEWED_IDENTITY")
    need(a.identity[0] not in {rr.lab.CONSUMED_TWIN_A_GUID,CONSUMED_B_GUID,rr.lab.OLD_GUID},
         "HISTORICAL_FIXTURE_CONSUMED")
    need(a.native_j0_sha is None if a.case==OPENING.case else sha(a.native_j0_sha),"UNEXPECTED_J0_PIN")
    need(COMMIT.fullmatch(a.repo_sha) is not None and all(sha(x) for x in
        (a.recipe_pin_sha,a.manifest_sha,a.preflight_sha,a.approved_target_sha,a.exact_wrapper_sha,
         a.native_oracle_sha,a.terminal_oracle_sha,a.original_native_sha,a.approval_sha)),"INVALID_REVIEWED_HASH_PIN")
    if a.simulated:
        # Internal synthetic adapter path only.
        temp=Path(tempfile.gettempdir()).resolve()
        need(getattr(adapter,"simulated",False) is True and all(p.resolve().is_relative_to(temp)
             for p in (a.repo,a.manifest,a.run_dir,a.preflight_dir)),"SYNTHETIC_SCOPE_REQUIRED")
    else:
        need(a in LIVE_ADMISSIONS and getattr(adapter,"simulated",None) is False and
             a.approval_sha in LIVE_ADAPTER_FACTORIES,"NO_REVIEWED_LIVE_ADMISSION_OR_BACKEND")
    require_managed_fixture_name(a)
    root=rr.lab._no_reparse(a.repo)
    manifest=rr.lab._no_reparse(a.manifest)
    run=rr.lab._no_reparse(a.run_dir,missing_leaf=True)
    preflight=rr.lab._no_reparse(a.preflight_dir)
    need(root==a.repo and manifest==a.manifest and run==a.run_dir and preflight==a.preflight_dir and
         manifest.name==rr.lab.MANIFEST and run.parent==manifest.parent and
         preflight.parent==manifest.parent and rr.lab.RUN_NAME.fullmatch(run.name) is not None and
         not run.exists(),"REVIEWED_EXACT_PATH_REQUIRED")
    marker=manifest.parent/rr.ATTEMPT_NAME
    need(not marker.exists() and not marker.is_symlink(),"ATTEMPT_ALREADY_CONSUMED")
    return marker


def role_specs(admission):
    a=admission
    gid,deploy,epoch=a.identity
    policy=case_policy(a.case)
    if policy==OPENING:
        meta=managed_metadata(a)
        specs=[]
        for role in policy.roles:
            owner=meta["roles"][role]["baseline"]["owner"]
            specs.append(RoleSpec(role,a.repo/rr.lab.EXECUTABLE,a.repo/"tools/local-qa/Invoke-IsolatedWpf.ps1",
                a.repo/"tools/local-qa/Clear-ReleaseAcceptanceEnvironment.ps1",Path(__file__).with_name("portable_digest.ps1"),
                policy.mode,rr.managed_environment(a.manifest,role,meta),a.run_dir/f"trace-{role}",
                a.run_dir/f"role-{role}.log",f"{role}-claimed",f"profile-{role}",
                owner["documentIds"][0],None,owner["objectId"]))
        return tuple(specs)
    fixed=(("GMC_INPUT_DISPOSABLE_COPY","YES"),("GMC_INPUT_DATABASE_GUID",gid),("GMC_COST_DEPLOYMENT",deploy),
           ("GMC_COST_EPOCH",epoch),
           ("GMC_FINANCIAL_ROOT_CONCURRENT_WPF","1"),(policy.selector,"1"),
           ("GMC_FINANCIAL_ROOT_CONCURRENT_POSITIONS",",".join(map(str,policy.positions))),("GMC_SMETA_NO_UPDATE","1"),
           ("GMC_SMETA_AUTO_RESTART","0"),("GMC_SMETA_TEST_DIAGNOSTICS_SHA",a.repo_sha))
    # No SQL connection string or arbitrary environment argument. A future actual
    # adapter must obtain it only from the exact pinned approved target internally.
    return tuple(RoleSpec(role,a.repo/rr.lab.EXECUTABLE,a.repo/"tools/local-qa/Invoke-IsolatedWpf.ps1",
                   a.repo/"tools/local-qa/Clear-ReleaseAcceptanceEnvironment.ps1",
                   Path(__file__).with_name("portable_digest.ps1"),rr.lab.MODE,
                   fixed+(("GMC_COST_DOCUMENT",str(policy.target(role)["documentId"])),("GMC_ORDINARY_WPF_ROLE",role),("GMC_SMETA_TEST_DIAGNOSTICS_DIR",str(a.run_dir/f"trace-{role}"))),
                   a.run_dir/f"trace-{role}",a.run_dir/f"role-{role}.log",f"{role}-claimed",f"profile-{role}",
                   policy.target(role)["documentId"],policy.target(role)["positionId"],policy.target(role)["ownerId"]) for role in policy.roles)


def managed_metadata(a):
    meta=rr.managed_pair(rr.lab._json_evidence(a.manifest))
    target=meta["target"]
    need(rr.digest(a.manifest,rr.lab.MAX_METADATA)==a.manifest_sha and
         a.repo_sha==meta["productSha"] and target["approvedTargetSha256"]==a.approved_target_sha and
         a.identity==(target["databaseGuid"],target["deployment"],target["epoch"]),
         "MANAGED_REVIEWED_BINDING_MISMATCH")
    return meta


def verify_recipes(a,provider):
    policy=case_policy(a.case)
    items=[]
    for role in policy.roles:
        r=provider(a.repo,a.manifest,a.run_dir,a.preflight_dir,role,case=policy.case)
        if policy==OPENING:
            meta=managed_metadata(a)
            need(r.get("executionAllowed") is False and r.get("status")=="RECIPE_FOR_REVIEW_ONLY" and
                 r["case"]==a.case and r["role"]==role and r["fixedMode"]==policy.mode and
                 r["variantSelector"]==policy.selector and r["roleTargets"]==policy.targets() and
                 r.get("managedOpeningProtocol")==policy.protocol and
                 r.get("requiredRoles")==list(policy.roles) and rr.managed.same(r.get("expectedPositionAudit"),0) and
                 r["repoSha"]==a.repo_sha and r["manifestSha256"]==a.manifest_sha and
                 r["preflightResultSha256"]==a.preflight_sha and recipe_pin(r)==a.recipe_pin_sha and
                 r["expectedJournal"]==meta["roles"][role]["baseline"]["journalCount"],"MANAGED_RECIPE_MISMATCH")
            items.append(r)
            continue
        need(r.get("status")=="RECIPE_FOR_REVIEW_ONLY" and r.get("case")==policy.case and r.get("role")==role and
             r.get("repoSha")==a.repo_sha and r.get("manifestSha256")==a.manifest_sha and
             r.get("preflightResultSha256")==a.preflight_sha and r.get("fixedMode")==rr.lab.MODE and
             r.get("variantSelector")==policy.selector and r.get("executionAllowed") is False and
             r.get("requiredRoles")==list(policy.roles) and r.get("expectedJournal")==policy.journal_count and
             r.get("expectedPositionAudit")==policy.position_audit_rows and r.get("roleTargets")==policy.targets() and
             r.get("reviewedEvidenceSha256",{}).get("nativeJ0")==a.native_j0_sha and
             r.get("reviewedEvidenceSha256",{}).get("approvedTarget")==a.approved_target_sha and
             recipe_pin(r)==a.recipe_pin_sha and r.get("roleLog")==f"role-{role}.log" and
             r.get("roleTrace")==f"trace-{role}" and r.get("nativeRoleClaim")==f"{role}-claimed" and
             r.get("nativeProfile")==f"profile-{role}","RECIPE_PIN_MISMATCH")
        items.append(r)
    for k in ("roleLog","roleTrace","nativeRoleClaim","nativeProfile"):
        need(len({item.get(k) for item in items})==len(policy.roles),"ROLE_RESOURCES_NOT_DISTINCT")
    return items


def verify_harmless(a,proof,role):
    need(isinstance(proof,dict) and proof.get("role")==role and proof.get("wrapperSha256")==a.exact_wrapper_sha and
         proof.get("manifestSha256")==a.manifest_sha and proof.get("repoSha")==a.repo_sha and
         proof.get("preflightSha256")==a.preflight_sha and proof.get("noApp") is True and proof.get("noSql") is True and
         proof.get("portableSha") is True and sha(proof.get("proofSha256")),"ROLE_HARMLESS_PREFLIGHT_UNPROVEN")
    return proof["proofSha256"]


def verify_native_j0(a,p):
    need(isinstance(p,dict) and p.get("oracleSha256")==a.native_oracle_sha and p.get("identity")==a.identity and
         p.get("verifiedIdentity") is True and p.get("readOnly") is True and p.get("runtimeReady") is True and
         type(p.get("journalCount")) is int and p["journalCount"]==0 and p.get("originalNativeSha256")==a.original_native_sha and
         sha(p.get("proofSha256")),"FRESH_NATIVE_J0_UNPROVEN")
    if a.case==FIVE.case:
        need(p.get("bothOwnersExact") is True and p.get("roleTargets")==FIVE.targets(),
             "TWO_DOCUMENT_NATIVE_J0_UNPROVEN")
    observed=p.get("observedAtUtc")
    need(isinstance(observed,datetime) and observed.tzinfo is not None and
         timedelta()<=time_utc()-observed<=rr.lab.FRESH_FOR,"NATIVE_J0_OBSERVATION_STALE")
    return p["proofSha256"]


def immutable_marker(a,live_j0,role_preflights):
    policy=case_policy(a.case)
    marker={"case":policy.case,"repoSha":a.repo_sha,"manifestSha256":a.manifest_sha,"preflightResultSha256":a.preflight_sha,
            "approvedTargetSha256":a.approved_target_sha,
            "identityGuidDeploymentEpoch":list(a.identity),"recipePinSha256":a.recipe_pin_sha,
            "exactWrapperSha256":a.exact_wrapper_sha,"nativeOracleSha256":a.native_oracle_sha,
            "terminalOracleSha256":a.terminal_oracle_sha,"reviewedApprovalSha256":a.approval_sha,
            "harmlessRoleProofs":dict(zip(policy.roles,role_preflights)),"roles":list(policy.roles),"roleTargets":policy.targets(),
            "runDirectoryName":a.run_dir.name,"consumedAtUtc":time_utc().isoformat(),"once":True,"synthetic":a.simulated}


    if policy==OPENING:
        marker["liveCheckpointSha256"]=live_j0
        marker["claims"]=[managed_metadata(a)["roles"][r]["runId"] for r in policy.roles]
    else:
        marker.update(nativeJ0Sha256=a.native_j0_sha,liveNativeJ0Sha256=live_j0)
    return marker


def record_bytes(value):
    return (json.dumps(value,ensure_ascii=True,sort_keys=True,separators=(",",":"))+"\n").encode()


def write_new(path,value):
    raw=record_bytes(value)
    need(len(raw)<65536,"MARKER_TOO_LARGE")
    # O_EXCL/CreateNew semantics. Never overwrite, remove or release after refusal.
    with path.open("xb") as file:
        file.write(raw)
        file.flush()
        os.fsync(file.fileno())
    return hashlib.sha256(raw).hexdigest()


def artifact_creators(a,adapter):
    if a.case==OPENING.case and not a.simulated:
        # Import the installed reviewed backend only after exact admission.
        # A duck-typed adapter, subclass, absent method or failed verification
        # must never fall back to inherited/default filesystem permissions.
        from reviewed_backend import ReviewedBackend
        need(type(adapter) is ReviewedBackend and adapter.a==a and
             adapter.policy==OPENING and adapter.simulated is False,
             "REVIEWED_MANAGED_PRIVATE_BACKEND_REQUIRED")
        return (adapter.write_private_record,adapter.create_private_run_directory,
                adapter.open_private_state)
    return write_new,lambda path:path.mkdir(exist_ok=False),lambda path:path.open("xb")


def consumed_after_error(consumed,live_marker_attempted,marker):
    # Never stat an object whose privacy verification itself failed.
    return bool(consumed or live_marker_attempted or (marker is not None and marker.exists()))


def log_event(stream,state,role=None):
    row={"state":state,"utc":time_utc().isoformat()}
    if role is not None:
        row["role"]=role
    stream.write((json.dumps(row,separators=(",",":"))+"\n").encode())
    stream.flush()
    os.fsync(stream.fileno())


def terminal_session(role,result,policy=PAIR):
    need(isinstance(result,dict) and result.get("role")==role and result.get("completed") is True and
         type(result.get("exitCode")) is int and result["exitCode"]==0,"ROLE_EXIT_OR_COMPLETION_UNPROVEN")
    markers=result.get("terminalMarkers")
    need(role in policy.roles,"ROLE_NOT_REVIEWED")
    if policy.global_session_pattern is not None:
        # D local Twin/Company PASS markers are diagnostic only. The reviewed
        # global marker binds the global role to its own session at J10.
        need(isinstance(markers,list) and len(markers)==1 and isinstance(markers[0],str),
             "ROLE_GLOBAL_TERMINAL_MARKER_UNPROVEN")
        m=policy.global_session_pattern.fullmatch(markers[0])
        need(m is not None and m.group(1)==role and int(m.group(2),16)!=0,
             "ROLE_GLOBAL_TERMINAL_MARKER_UNPROVEN")
        return m.group(2)
    need(isinstance(markers,list) and len(markers)==2 and all(isinstance(x,str) for x in markers),
         "ROLE_TERMINAL_MARKERS_UNPROVEN")
    exact=policy.terminal_marker.format(role=role)
    need(markers.count(exact)==1,"ROLE_NATIVE_MARKER_UNPROVEN")
    peer=next(x for x in markers if x!=exact)
    m=policy.peer_pattern.fullmatch(peer)
    need(m is not None and m.group(1)==role and int(m.group(2),16)!=0,"ROLE_PEER_MARKER_UNPROVEN")
    return m.group(2)


# The backend binds each role status to the reviewed observer report in wait_role.
# An exit 2 is diagnostic (not a success); it is only admissible when that
# exact role's bound report explicitly says NOT_WITNESSED_TIMING.
_MANAGED_ROLE_EXIT = {"WITNESSED":0,"NOT_WITNESSED_TIMING":2}


def managed_role_exit(a,adapter,role,result):
    timing=getattr(adapter,"timing",None)
    results=getattr(adapter,"role_results",None)
    need(isinstance(timing,dict) and isinstance(results,dict) and
         role in OPENING.roles and isinstance(results.get(role),dict),
         "MANAGED_ROLE_EXIT_UNPROVEN")
    status=timing.get(role)
    need(type(status) is str and status in _MANAGED_ROLE_EXIT and
         rr.managed.same(results[role].get("status"),status) and
         isinstance(result,dict) and rr.managed.same(result.get("role"),role) and
         result.get("completed") is True and
         rr.managed.same(result.get("exitCode"),_MANAGED_ROLE_EXIT[status]) and
         rr.managed.same(result.get("runId"),managed_metadata(a)["roles"][role]["runId"]),
         "MANAGED_ROLE_EXIT_UNPROVEN")
    return result["runId"],status


def managed_armed_bindings(adapter,checkpoint):
    # Freeze the independently observed v2 phases and role-specific START grants.
    native=getattr(adapter,"native_hashes",None)
    hashes=getattr(adapter,"hashes",None)
    phases={"checkpoint","armed","mounted","observed"}
    wanted={(role,"observe-start") for role in OPENING.roles}
    need(isinstance(native,dict) and set(native)==phases and
         all(sha(value) for value in native.values()) and len(set(native.values()))==len(phases) and
         rr.managed.same(native["checkpoint"],checkpoint),"MANAGED_ARMED_NATIVE_PROOF_REQUIRED")
    need(isinstance(hashes,dict) and wanted.issubset(hashes) and
         all(sha(hashes[key]) for key in wanted) and len({hashes[key] for key in wanted})==len(wanted),
         "MANAGED_OBSERVE_START_PROOF_REQUIRED")
    return dict(native),{role:hashes[role,"observe-start"] for role in OPENING.roles}


def verify_managed_armed_roles(adapter,baseline,grants,closed=None):
    # The final receipts cannot replace, omit or re-label the earlier native/start proof.
    native=getattr(adapter,"native_hashes",None)
    hashes=getattr(adapter,"hashes",None)
    results=getattr(adapter,"role_results",None)
    expected=dict(baseline)
    if closed is not None:
        need(sha(closed) and closed not in baseline.values(),"MANAGED_TERMINAL_REQUIRED")
        expected["closed"]=closed
    need(isinstance(native,dict) and rr.managed.same(native,expected),"MANAGED_ARMED_NATIVE_PROOF_CHANGED")
    need(isinstance(hashes,dict) and isinstance(results,dict) and set(results)==set(OPENING.roles) and
         all(isinstance(results[role],dict) and
             rr.managed.same(hashes.get((role,"observe-start")),grants[role]) and
             rr.managed.same(results[role].get("observeStartSha256"),grants[role]) and
             rr.managed.same(results[role].get("nativeArmedProofSha256"),baseline["armed"])
             for role in OPENING.roles),"MANAGED_OBSERVE_START_PROOF_CHANGED")


def require_managed_role_set(adapter,verified):
    timing=getattr(adapter,"timing",None)
    results=getattr(adapter,"role_results",None)
    need(set(verified)==set(OPENING.roles) and rr.managed.same(timing,verified) and
         isinstance(results,dict) and set(results)==set(OPENING.roles) and
         all(isinstance(results[role],dict) and rr.managed.same(results[role].get("status"),verified[role])
             for role in OPENING.roles),"MANAGED_ROLE_EXIT_UNPROVEN")


def verify_postflight(a,p,sessions):
    policy=case_policy(a.case)
    need(len(sessions)==len(policy.roles) and len(set(sessions))==len(policy.roles),"ROLE_SESSIONS_NOT_DISTINCT")
    need(isinstance(p,dict) and p.get("oracleSha256")==a.terminal_oracle_sha and p.get("identity")==a.identity and
         p.get("verifiedIdentity") is True and p.get("readOnly") is True and
         type(p.get("journalCount")) is int and p["journalCount"]==policy.journal_count and
         p.get("receiptsBySession")=={session:2 for session in sessions} and
         all(type(v) is int for v in p["receiptsBySession"].values()) and
         type(p.get("positionAuditRows")) is int and p["positionAuditRows"]==policy.position_audit_rows and
         p.get("originalNativeRestored") is True and p.get("foreignOriginalEqual") is True and
         p.get("metaUnchanged") is True and p.get("retainedProcurementExact") is True and
         p.get("unknownCommit") is False and sha(p.get("proofSha256")),"INDEPENDENT_NATIVE_TERMINAL_PROOF_UNPROVEN")
    if policy.case==FIVE.case:
        expected=[dict(policy.target(role),session=session,ownReceipts=2)
                  for role,session in zip(policy.roles,sessions)]
        need(p.get("bothOwnersExact") is True and p.get("receiptBindings")==expected,
             "TWO_DOCUMENT_TERMINAL_BINDINGS_UNPROVEN")
    return p["proofSha256"]


def execute_reviewed(a,adapter,*,recipe_provider=rr.recipe):
    """Internal reviewed orchestration. Tests inject only synthetic temporary adapters.

    Live adapters must remain installed reviewed code with fixed commands.
    """
    base={"status":"BLOCKED","accepted":False,"attemptConsumed":False,"wpfProcessesStarted":0,
          "executionAllowed":False,"synthetic":bool(a.simulated),"retryAllowed":False,"attemptConsumedByThisRun":False,
          "simulatedRoleStarts":0}
    marker=None
    log=None
    own=[]
    finished=set()
    consumed=False
    live_marker_attempted=False
    started=0
    try:
        policy=case_policy(a.case)
        if policy==OPENING:
            base["taskAcceptanceVerified"]=False
        marker=validate_admission(a,adapter)
        save_record,create_directory,open_state=artifact_creators(a,adapter)
        verify_recipes(a,recipe_provider)
        specs=role_specs(a)
        proofs=[verify_harmless(a,adapter.harmless_role_preflight(a,spec),spec.role) for spec in specs]
        need(len(set(proofs))==len(policy.roles),"ROLE_HARMLESS_PREFLIGHT_PROOFS_NOT_DISTINCT")
        managed=policy==OPENING
        if managed:
            live=adapter.managed_checkpoint(a)
            need(sha(live),"MANAGED_CHECKPOINT_REQUIRED")
        else:
            live=verify_native_j0(a,adapter.native_preflight(a))
        # Last exact recipe check before irreversible attempt consumption.
        verify_recipes(a,recipe_provider)
        marker_data=immutable_marker(a,live,proofs)
        # A CREATE_NEW followed by a failed privacy proof is an unknown
        # consumed attempt even if its restrictive ACL prevents stat/readback.
        live_marker_attempted=managed and not a.simulated
        marker_sha=save_record(marker,marker_data)
        consumed=True
        create_directory(a.run_dir)
        log=open_state(a.run_dir/"state.jsonl")
        log_event(log,"ATTEMPT_CONSUMED")
        # No retry of a known prelaunch refusal; marker remains consumed.
        bind=adapter.revalidate(a,marker_sha)
        need(isinstance(bind,dict) and bind.get("recipePinSha256")==a.recipe_pin_sha and
             bind.get("wrapperSha256")==a.exact_wrapper_sha and bind.get("attemptSha256")==marker_sha,
             "POST_CONSUME_ARTIFACT_RECHECK_FAILED")
        for spec in specs:
            create_directory(spec.trace_dir)
            need(not spec.log_file.exists() and not spec.log_file.is_symlink(),"ROLE_LOG_ALREADY_EXISTS")
            save_record(a.run_dir/f"role-{spec.role}-start.json",{"role":spec.role,"attemptSha256":marker_sha})
            # Mark as possibly started before invoking the adapter. A backend
            # exception after creation but before handle return remains unknown.
            log_event(log,"ROLE_START_REQUESTED",spec.role)
            handle=adapter.start_role(a,spec,marker_sha)
            need(isinstance(handle,OwnHandle) and handle.role==spec.role and
                 isinstance(handle.token,str) and bool(handle.token) and
                 all(h.token!=handle.token for h in own),"ROLE_HANDLE_UNPROVEN")
            own.append(handle)
            started+=1
            log_event(log,"ROLE_STARTED",spec.role)
        deadline=time.monotonic()+(600 if managed else TIMEOUT_SECONDS)
        if managed:
            adapter.observe_pair(a,tuple(own),marker_sha,deadline)
            armed_native,observe_grants=managed_armed_bindings(adapter,live)
            log_event(log,"BOTH_OWNED_WPF_CLIENTS_OBSERVED")
        sessions=[]
        verified_timing={}
        for handle in own:
            remaining=deadline-time.monotonic()
            need(remaining>0,"ROLE_WAIT_TIMEOUT")
            result=adapter.wait_role(handle,remaining)
            if isinstance(result,dict) and result.get("completed") is True:
                finished.add(handle.token)
            if managed:
                session,status=managed_role_exit(a,adapter,handle.role,result)
                sessions.append(session)
                verified_timing[handle.role]=status
            else:
                sessions.append(terminal_session(handle.role,result,policy))
            log_event(log,"ROLE_EXIT_AND_MARKERS_MATCHED",handle.role)
        need(len(sessions)==len(policy.roles) and len(set(sessions))==len(policy.roles),"ROLE_SESSIONS_NOT_DISTINCT")
        if managed:
            require_managed_role_set(adapter,verified_timing)
            verify_managed_armed_roles(adapter,armed_native,observe_grants)
            terminal=adapter.managed_postflight(a,marker_sha)
            native=getattr(adapter,"native_hashes",None)
            need(sha(terminal) and isinstance(native,dict) and
                 rr.managed.same(native.get("closed"),terminal),"MANAGED_TERMINAL_REQUIRED")
            require_managed_role_set(adapter,verified_timing)
            verify_managed_armed_roles(adapter,armed_native,observe_grants,terminal)
            baseline=managed_metadata(a)["roles"]["a"]["baseline"]
            counts={"journalCount":baseline["journalCount"],"ctVersion":baseline["ctVersion"],"writes":0}
        else:
            terminal=verify_postflight(a,adapter.native_postflight(a,tuple(sessions)),tuple(sessions))
            counts={"journalCount":policy.journal_count}
        accepted=not a.simulated
        status="SYNTHETIC_TERMINAL_MATCH" if a.simulated else "VERIFIED_PASS"
        if managed:
            # Successful orchestration is never a full product acceptance.
            accepted=False
            counts.update(roles=adapter.role_results,taskAcceptanceVerified=False,
                          managedOpeningProtocol=policy.protocol,
                          nativeProofs=adapter.native_hashes,productSha=a.repo_sha,
                          toolingSha=managed_metadata(a)["toolingSha"])
            if "NOT_WITNESSED_TIMING" in verified_timing.values():
                status="NOT_WITNESSED_TIMING"
            elif not a.simulated:
                status="MANAGED_OPENING_OBSERVED"
        log_event(log,"INDEPENDENT_NATIVE_TERMINAL_PROOF_MATCHED")
        save_record(a.run_dir/"terminal-evidence-summary.json",{"case":policy.case,"attemptSha256":marker_sha,"status":status,
                  "independentNativeProofSha256":terminal,"sessions":sessions,**counts,
                  "synthetic":a.simulated,"accepted":accepted})
        return {**base,"status":status,
                "accepted":accepted,"attemptConsumed":True,"attemptConsumedByThisRun":True,"wpfProcessesStarted":0 if a.simulated else started,
                "simulatedRoleStarts":started if a.simulated else 0,
                "independentNativeProofSha256":terminal,"attemptSha256":marker_sha,
                **({"nativeArmedProofSha256":armed_native["armed"],"managedOpeningProtocol":policy.protocol}
                   if managed else {})}
    except (Exception,KeyboardInterrupt) as exc:
        # Only stop handles returned by this invocation that have not been proven complete.
        for handle in own:
            if handle.token not in finished:
                try:
                    adapter.stop_own(handle)
                except Exception:
                    pass
        consumed_here=consumed
        consumed=consumed_after_error(consumed,live_marker_attempted,marker)
        if log is not None:
            try:
                log_event(log,"HOLD_CONSUMED_NO_RETRY" if consumed else "REFUSED_BEFORE_ATTEMPT")
            except OSError:
                pass
        return {**base,"status":"HOLD_CONSUMED_UNKNOWN" if consumed else "BLOCKED_BEFORE_ATTEMPT",
                "reason":str(exc) if isinstance(exc,Refused) else "ADAPTER_OR_IO_REFUSED_OR_UNKNOWN",
                "attemptConsumed":consumed,"attemptConsumedByThisRun":consumed_here,"wpfProcessesStarted":0 if a.simulated else started,
                "simulatedRoleStarts":started if a.simulated else 0,"retainEvidence":consumed}
    finally:
        if log is not None:
            log.close()


def run_reviewed(repo,manifest,run_dir,preflight_dir,case,confirmation):
    result={"status":"BLOCKED_NO_REVIEWED_LIVE_ADMISSION","accepted":False,"executionAllowed":False,
            "attemptConsumed":False,"wpfProcessesStarted":0,"sqlAccessed":False,"retryAllowed":False}
    try:
        policy=case_policy(case)
    except ValueError:
        return dict(result,reason="UNSUPPORTED_REVIEWED_CASE")
    # Never read an unreviewed manifest or start an unregistered process.
    candidates=[a for a in LIVE_ADMISSIONS if not a.simulated and a.case==policy.case and a.repo==repo and a.manifest==manifest and
                a.run_dir==run_dir and a.preflight_dir==preflight_dir and a.approval_sha==confirmation]
    if len(candidates)!=1:
        return dict(result,reason="NO_REVIEWED_MANAGED_OPENING_ADMISSION" if policy==OPENING
                    else "NO_ACTIVE_REVIEWED_FRESH_FIXTURE")
    a=candidates[0]
    factory=LIVE_ADAPTER_FACTORIES.get(a.approval_sha)
    if factory is None:
        return dict(result,reason="NO_REVIEWED_NATIVE_PROCESS_ADAPTER")
    try:
        adapter=factory()
    except (OSError,ValueError,TypeError):
        return dict(result,reason="REVIEWED_BACKEND_INITIALIZATION_REFUSED")
    return execute_reviewed(a,adapter)


class SafeParser(argparse.ArgumentParser):
    def error(self,message):
        raise Refused("INVALID_CLI_ARGUMENTS")


def main(argv=None):
    parser=SafeParser(description=__doc__)
    parser.add_argument("--repo",required=True,type=Path)
    parser.add_argument("--fixture",required=True,type=Path)
    parser.add_argument("--run-dir",required=True,type=Path)
    parser.add_argument("--preflight",required=True,type=Path)
    parser.add_argument("--case",required=True)
    parser.add_argument("--confirm-admission-sha",required=True)
    try:
        args=parser.parse_args(argv)
        result=run_reviewed(args.repo,args.fixture,args.run_dir,args.preflight,args.case,args.confirm_admission_sha)
    except Refused:
        result={"status":"BLOCKED","reason":"INVALID_CLI_ARGUMENTS","accepted":False,"executionAllowed":False,
                "attemptConsumed":False,"wpfProcessesStarted":0,"retryAllowed":False}
    print(json.dumps(result,ensure_ascii=True,separators=(",",":")))
    return 0 if result["status"] in ("VERIFIED_PASS","MANAGED_OPENING_OBSERVED") else 2


if __name__=="__main__":
    raise SystemExit(main())
