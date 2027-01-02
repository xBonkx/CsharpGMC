"""Read-only reviewed role recipes. Deliberately cannot launch or consume a fixture.

The existing planner owns exact fixture admission. The historical B role wrapper
proved WinPS-compatible .NET hashing and fixed role invocation, but B is consumed
and is not a reusable executable admission policy. No caller-supplied SQL target,
connection, executable, child environment, shell command, or arbitrary role count.
"""
from __future__ import annotations

import argparse
from datetime import datetime, timezone
import ctypes
import json
from pathlib import Path
import re
import sys

HERE=Path(__file__).resolve().parent
LAB=HERE.parent
sys.path.insert(0,str(LAB))
sys.dont_write_bytecode=True
import lab_plan as lab
import managed_target_policy as managed
from case_policy import OPENING, PAIR, THREE, FIVE, case_policy

ATTEMPT_NAME="forge-lab-attempt.json"
MUST_FLAGS={"isolatedDesktopEcho":True,"processGmcEnvironmentCleared":True,
            "appCheckStarted":False,"sqlAccessed":False,"acceptanceEstablished":False,"executionAllowed":False}
PREFLIGHT_FIELDS={"status","repo","shellPath","shellVersion","manifestSha256","echoSha256","launcherSha256",
                  "clearEnvironmentSha256","preflightSha256","exeSha256",*MUST_FLAGS}
# Fixed existing case selectors. Do not populate actual connection/environment here.
ENV_NAMES=("GMC_SMETA_SQL_CONNECTION","GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",
           "GMC_COST_DEPLOYMENT","GMC_COST_EPOCH","GMC_COST_DOCUMENT",
           "GMC_FINANCIAL_ROOT_CONCURRENT_WPF",
           "GMC_FINANCIAL_ROOT_CONCURRENT_POSITIONS","GMC_ORDINARY_WPF_ROLE","GMC_SMETA_NO_UPDATE",
           "GMC_SMETA_AUTO_RESTART","GMC_SMETA_TEST_DIAGNOSTICS_DIR","GMC_SMETA_TEST_DIAGNOSTICS_SHA")


def system_binaries():
    # Actual Windows system directory, never PATH, caller executable or inherited ComSpec.
    try:
        kernel=ctypes.windll.kernel32
        buffer=ctypes.create_unicode_buffer(32768)
        size=kernel.GetSystemDirectoryW(buffer,len(buffer))
        lab.need(0<size<len(buffer),"SYSTEM_DIRECTORY_UNAVAILABLE")
        root=Path(buffer.value)
    except (AttributeError,OSError):
        raise lab.Blocked("WINDOWS_POWERSHELL_51_REQUIRED") from None
    return (root/"WindowsPowerShell"/"v1.0"/"powershell.exe", root/"cmd.exe")


def digest(path,limit=lab.MAX_BINARY):
    return lab._digest(path,limit,"RECIPE_ARTIFACT_UNAVAILABLE").lower()


def same_path(a,b):
    return isinstance(a,str) and Path(a).is_absolute() and Path(a)==b


def preflight_proof(root,manifest,preflight,meta,exe,now):
    fixture=manifest.parent
    directory=lab._no_reparse(preflight)
    lab.need(directory.parent==fixture and directory.is_dir() and
             re.fullmatch(r"forge-launcher-preflight-[A-Za-z0-9_-]+",directory.name) is not None,
             "EXACT_FIXTURE_PREFLIGHT_REQUIRED")
    proof_file=directory/"preflight-result.json"
    proof_hash=digest(proof_file,lab.MAX_EVIDENCE)
    proof=lab.fields(lab._json_evidence(proof_file),PREFLIGHT_FIELDS,"PREFLIGHT_SCHEMA_REQUIRED")
    shell,cmd=system_binaries()
    shell=lab._file(shell,lab.MAX_BINARY,"WINPS_BINARY_UNAVAILABLE")
    cmd=lab._file(cmd,lab.MAX_BINARY,"CMD_BINARY_UNAVAILABLE")
    lab.need(proof["status"]=="PREFLIGHT_PASS" and same_path(proof["repo"],root) and
             same_path(proof["shellPath"],shell) and isinstance(proof["shellVersion"],str) and
             re.fullmatch(r"5\.1(?:\.\d+){1,2}",proof["shellVersion"]) is not None and
             all(proof[k] is v for k,v in MUST_FLAGS.items()),"FIXED_HARMLESS_WINPS_PREFLIGHT_REQUIRED")
    manifest_hash=digest(manifest,lab.MAX_METADATA)
    app_hash=digest(exe)
    managed_hash=digest(exe.with_suffix(".dll"))
    launcher=root/"tools/local-qa/Invoke-IsolatedWpf.ps1"
    clear=root/"tools/local-qa/Clear-ReleaseAcceptanceEnvironment.ps1"
    preflight_script=root/"tools/gmc-forge/lab/launcher_preflight.ps1"
    echo=directory/"echo.log"
    marker=b"FORGE_ISOLATED_DESKTOP_PREFLIGHT_PASS"
    lab.need(lab._read_metadata(echo,256,"PREFLIGHT_ECHO_UNAVAILABLE") in
             (marker+b"\r\n",marker+b" \r\n"),"PREFLIGHT_ECHO_MISMATCH")
    bound={"manifestSha256":manifest_hash,"exeSha256":app_hash,"echoSha256":digest(echo,256),
           "launcherSha256":digest(launcher),"clearEnvironmentSha256":digest(clear),
           "preflightSha256":digest(preflight_script)}
    for key,actual in bound.items():
        lab.need(lab.sha(proof[key],lab.SHA256,"PREFLIGHT_SHA_REQUIRED")==actual,"PREFLIGHT_ARTIFACT_CHANGED")
    lab.need(app_hash==lab.sha(meta["build"]["apphostSha256"],lab.SHA256,"APPHOST_SHA_REQUIRED") and
             managed_hash==lab.sha(meta["build"]["managedSha256"],lab.SHA256,"MANAGED_SHA_REQUIRED"),
             "BUILD_ARTIFACT_CHANGED")
    observed=datetime.fromtimestamp(proof_file.stat().st_mtime,timezone.utc)
    lab.need(observed<=now and now-observed<=lab.FRESH_FOR and proof_file.stat().st_mtime>=manifest.stat().st_mtime,
             "PREFLIGHT_NOT_FRESH_FOR_MANIFEST")
    # These are observed portable launch bytes for a FUTURE review, not new trusted
    # fixture pins. The existing preflight did not hash winps/cmd/Core itself.
    extra={"winpsExe":digest(shell),"cmdExe":digest(cmd),"checksManaged":managed_hash,
           "coreAssembly":digest(exe.parent/"GmcSmeta.Core.dll"),
           "portableDigestHelper":digest(HERE/"portable_digest.ps1")}
    lab.need(proof_hash==digest(proof_file,lab.MAX_EVIDENCE),"PREFLIGHT_CHANGED_DURING_RECIPE")
    return bound,extra,proof_hash


def managed_pair(meta):
    """Review static identity before processes exist. Never invent warm PIDs."""
    p=managed
    p.fields(meta,"case target productSha toolingSha executableSha256 assemblySha256 roles","PAIR_SCHEMA")
    p.need(meta["case"]==OPENING.case,"PAIR_CASE")
    # Both processes must use the same reviewed client/endpoint. LAN ownership
    # and the actual local process identity are checked again by the backend.
    p.owner_for_target(meta["target"])
    for k in ("productSha","toolingSha","executableSha256","assemblySha256"):
        p.pin(meta[k],40 if k.endswith("Sha") else 64,"PAIR_BUILD_PIN")
    rows=p.fields(meta["roles"],"a b","EXACT_PAIR_REQUIRED")
    for role,task in zip(OPENING.roles,OPENING.tasks):
        row=p.fields(rows[role],"taskId runId baseline casePayload","PAIR_ROLE_SCHEMA")
        p.need(row["taskId"]==task,"EXACT_OPENING_TASK_REQUIRED")
        p.pin(row["runId"],32,"EXACT_CLAIM_REQUIRED")
        p.baseline(row["baseline"],"read_only")
        owner=row["baseline"]["owner"]
        p.need(owner["kind"]=="kp" and not owner["synthetic"] and len(owner["documentIds"])==1,"EXISTING_KP_REQUIRED")
        payload=p.fields(row["casePayload"],"schema basename sha256","OWNER_PAYLOAD")
        p.need(payload["schema"]=="gmc-forge.managed-readonly-owner.v1" and
               payload["basename"]==f"owner-{role}.json","EXACT_OWNER_PAYLOAD")
        p.pin(payload["sha256"],64,"OWNER_SHA_REQUIRED")
    a,b=rows.values()
    p.need(a["runId"]!=b["runId"] and a["casePayload"]["sha256"]!=b["casePayload"]["sha256"],
           "DISTINCT_CLAIMS_AND_PAYLOADS_REQUIRED")
    for key in ("journalCount","ctVersion","trackingBegin","journalTableObjectId","priorJournalPrefixSha256"):
        p.need(a["baseline"][key]==b["baseline"][key],"PAIR_CHECKPOINT_MISMATCH")
    return meta


def owner_payload(meta,role):
    row=meta["roles"][role]
    t,b,run=meta["target"],row["baseline"],row["runId"]
    owner=dict(b["owner"])
    owner.update({k:b[k] for k in ("ownerFingerprintSha256","targetRowsSha256","collateralSha256")})
    target={k:t[k] for k in ("databaseId","databaseGuid","deployment","epoch","profileSha256","principalSha256")}
    target.update(server=t["serverMachine"],catalog=t["database"],runtimeContractVersion=t["contractVersion"])
    checkpoint={k:b[k] for k in ("journalCount","ctVersion","trackingBegin","journalTableObjectId",
                                 "priorJournalPrefixSha256","complete")}
    return dict(schema=row["casePayload"]["schema"],taskId=row["taskId"],runId=run,role=role,
                forgeClaimId=run,standLeaseId=run,repoSha=meta["toolingSha"],
                target=target,owner=owner,checkpoint=checkpoint)


def managed_environment(manifest,role,meta):
    payload=meta["roles"][role]["casePayload"]
    return ((OPENING.selector,"1"),
            ("GMC_INPUT_MANAGED_READONLY_OWNER_MANIFEST",str(manifest.parent/payload["basename"])),
            ("GMC_INPUT_MANAGED_READONLY_OWNER_SHA256",payload["sha256"]))


def managed_recipe(repo,manifest,preflight,role):
    lab.need(manifest.name==lab.MANIFEST and preflight.parent==manifest.parent and
             not manifest.is_relative_to(repo),"MANAGED_PRIVATE_PATH_REQUIRED")
    meta=managed_pair(lab._json_evidence(manifest))
    lab._repo_pin(repo,meta["productSha"])
    exe=repo/lab.EXECUTABLE
    pins={"executableSha256":digest(exe),"assemblySha256":digest(exe.with_suffix(".dll"))}
    lab.need(all(meta[k]==v for k,v in pins.items()),"MANAGED_BUILD_MISMATCH")
    for key,row in meta["roles"].items():
        payload=row["casePayload"]
        pins[key]=digest(manifest.parent/payload["basename"],lab.MAX_METADATA)
        lab.need(managed.same(lab._json_evidence(manifest.parent/payload["basename"]),owner_payload(meta,key)),
                 "MANAGED_OWNER_SCOPE_MISMATCH")
        lab.need(pins[key]==payload["sha256"],"MANAGED_OWNER_BYTES_CHANGED")
    bound,extra,proof=preflight_proof(repo,manifest,preflight,{"build":{
        "apphostSha256":meta["executableSha256"],"managedSha256":meta["assemblySha256"]}},
        exe,datetime.now(timezone.utc))
    return dict(status="RECIPE_FOR_REVIEW_ONLY",case=OPENING.case,role=role,executionAllowed=False,
                accepted=False,repoSha=meta["productSha"],manifestSha256=digest(manifest,lab.MAX_METADATA),
                preflightResultSha256=proof,preflightBoundHashes={**bound,**pins},
                additionalObservedHashes=dict(extra,toolingSha=meta["toolingSha"]),
                reviewedEvidenceSha256={"approvedTarget":meta["target"]["approvedTargetSha256"]},
                fixedMode=OPENING.mode,variantSelector=OPENING.selector,requiredRoles=list(OPENING.roles),
                managedOpeningProtocol=OPENING.protocol,
                expectedJournal=meta["roles"][role]["baseline"]["journalCount"],expectedPositionAudit=0,
                roleTargets=OPENING.targets(),roleLog=f"role-{role}.log",roleTrace=f"trace-{role}",
                nativeRoleClaim=f"{role}-claimed",nativeProfile=f"profile-{role}")


def recipe(repo,manifest,run_dir,preflight,role,*,case=PAIR.case,now=None):
    """Reuse exact existing admission; no attempt marker creation or role launch."""
    base={"status":"BLOCKED","executionAllowed":False,"accepted":False,"attemptConsumed":False,"nativeFreshnessLiveVerified":False,
          "filesCreated":0,"wpfProcessesStarted":0,"sqlAccessed":False}
    try:
        try:
            policy=case_policy(case)
        except ValueError:
            raise lab.Blocked("UNSUPPORTED_REVIEWED_CASE") from None
        lab.need(role in policy.roles,"UNSUPPORTED_ROLE")
        repo=lab._no_reparse(Path(repo))
        manifest=lab._no_reparse(Path(manifest))
        run_dir=lab._no_reparse(Path(run_dir),missing_leaf=True)
        if policy==OPENING:
            lab.need(not (manifest.parent/ATTEMPT_NAME).exists() and not run_dir.exists() and
                     run_dir.parent==manifest.parent and lab.RUN_NAME.fullmatch(run_dir.name),"MANAGED_FRESH_ATTEMPT_REQUIRED")
            return managed_recipe(repo,manifest,lab._no_reparse(Path(preflight)),role)
        executable=repo/lab.EXECUTABLE
        # The existing exact planner rejects consumed B/A, arbitrary targets,
        # missing native J0/build evidence and any unreviewed admission changes.
        # Recipe never parses approved-target.json or extracts a connection.
        before=digest(manifest,lab.MAX_METADATA)
        planned=lab.plan(repo,manifest,run_dir,executable,policy.case)
        if planned.get("status")!="READY_FOR_REVIEW":
            return {**base,"reason":"EXISTING_EXACT_LAB_ADMISSION_BLOCKED",
                    "plannerReason":planned.get("reason","EXACT_REVIEW_REQUIRED")}
        fixture=manifest.parent
        attempt=fixture/ATTEMPT_NAME
        lab.need(not attempt.exists() and not attempt.is_symlink() and not run_dir.exists(),
                 "ATTEMPT_OR_RUN_ALREADY_EXISTS")
        lab.need(before==digest(manifest,lab.MAX_METADATA),"MANIFEST_CHANGED_DURING_RECIPE")
        meta=lab._json_evidence(manifest)
        lab.need(meta.get("case")==policy.case and planned.get("case")==policy.case and
                 planned.get("mode")==lab.MODE and planned.get("selector")==policy.selector and
                 [r["role"] for r in planned.get("roles",[])]==list(policy.roles),"CASE_OR_ROLE_REVIEW_MISMATCH")
        bound,extra,proof_hash=preflight_proof(repo,manifest,Path(preflight),meta,executable,now or datetime.now(timezone.utc))
        lab.need(before==bound["manifestSha256"]==digest(manifest,lab.MAX_METADATA),
                 "MANIFEST_CHANGED_DURING_RECIPE")
        lab.need(not attempt.exists() and not run_dir.exists(),"ATTEMPT_OR_RUN_ALREADY_EXISTS")
        lab._repo_pin(repo,planned["repoSha"])
        # No shell string and no credentials. These are immutable recipe pointers.
        # Actual launch needs separately reviewed fresh identity, atomic consumption,
        # per-role harmless wrapper preflight and independent terminal oracle.
        return {**base,"status":"RECIPE_FOR_REVIEW_ONLY","case":policy.case,"role":role,
                "repoSha":planned["repoSha"],"manifestSha256":before,"preflightResultSha256":proof_hash,
                "preflightBoundHashes":bound,"additionalObservedHashes":extra,
                "reviewedEvidenceSha256":{k:v["sha256"] for k,v in meta["evidence"].items()},
                "fixedMode":lab.MODE,"variantSelector":policy.selector,"allowedEnvironmentNames":list(ENV_NAMES)+( [policy.selector]),
                "requiredRoles":list(policy.roles),"expectedJournal":policy.journal_count,"expectedPositionAudit":policy.position_audit_rows,
                "roleTargets":policy.targets(),
                "roleLog":f"role-{role}.log","roleTrace":f"trace-{role}","nativeRoleClaim":f"{role}-claimed",
                "nativeProfile":f"profile-{role}","attemptMarkerBasename":ATTEMPT_NAME,
                "attemptRequiredFields":["case","repoSha","manifestSha256","preflightResultSha256","nativeJ0Sha256",
                                         "approvedTargetSha256","identityGuidDeploymentEpoch","observedLaunchBinaryHashes",
                                         "roles","consumedAtUtc"],
                "beforeAnyRole":[
                    "reuse existing official exact identity and independent live native J0 recheck",
                    "fresh reviewed fixture and exact role wrapper harmless preflight for all fixed roles",
                    "create external fixture-local attempt atomically CreateNew and flush, before either role",
                    "bind actual launched apphost/managed/Core/WinPS/cmd/wrapper SHA; recheck all evidence",
                    "separate per-role exclusive start claim/log/profile; never reuse an existing attempt"],
                "terminalBoundary":"fixed WPF role exits and markers are not independent native postflight or PASS",
                "onUnknown":"HOLD_FIXTURE_LOGS_NO_RETRY_OR_CLEANUP"}
    except lab.Blocked as exc:
        return {**base,"reason":str(exc)}
    except (OSError,ValueError,TypeError,KeyError,AttributeError,RecursionError):
        return {**base,"reason":"INVALID_OR_UNREADABLE_RECIPE_EVIDENCE"}


class Parser(argparse.ArgumentParser):
    def error(self,message):
        raise lab.Blocked("INVALID_CLI_ARGUMENTS")


def main(argv=None):
    parser=Parser(description=__doc__)
    parser.add_argument("--repo",required=True,type=Path)
    parser.add_argument("--fixture",required=True,type=Path,help="external exact forge-lab-manifest.json")
    parser.add_argument("--run-dir",required=True,type=Path)
    parser.add_argument("--preflight",required=True,type=Path,help="existing harmless preflight directory")
    parser.add_argument("--role",required=True)
    parser.add_argument("--case",default=PAIR.case)
    try:
        args=parser.parse_args(argv)
        result=recipe(args.repo,args.fixture,args.run_dir,args.preflight,args.role,case=args.case)
    except lab.Blocked as exc:
        result={"status":"BLOCKED","reason":str(exc),"executionAllowed":False,"accepted":False,
                "attemptConsumed":False,"filesCreated":0,"wpfProcessesStarted":0,"sqlAccessed":False}
    print(json.dumps(result,ensure_ascii=True,separators=(",",":")))
    return 0 if result["status"]=="RECIPE_FOR_REVIEW_ONLY" else 2


if __name__=="__main__":
    raise SystemExit(main())
