"""MCP client for the authenticated central Forge registry; never owns a local DB."""
from __future__ import annotations

import ctypes
from datetime import datetime, timezone, timedelta
import json
import os
from pathlib import Path
import re
import secrets
import stat
import subprocess

import route_bridge

DISPATCH = Path(__file__).resolve().parents[2] / "gmc-forge" / "dispatch"
TOOLS = ("claims_status", "claims_acquire", "claims_release", "claims_plan", "claims_close_reserve", "claims_close_unreserve", "claims_close_release", "claims_evidence_acquire_batch")
# Trusted installed Python callers only. Not a tool, CLI action, or public
# interface for caller-supplied callbacks/credentials.
_INTERNAL_SNAPSHOT = "_internal_verified_snapshot"
MAX_PLAN_CANDIDATES = 6
CONFIG_FIELDS = {"endpoint", "repoSha", "owner", "leafSha256", "authFile", "caFile"}


def installed():
    # Never load executable code from a caller-selected worktree.
    route_bridge._load("plan", DISPATCH / "plan.py")
    protocol = route_bridge._load("claims", DISPATCH / "claims.py")
    pairing = route_bridge._load("pairing", DISPATCH / "pairing.py")
    return protocol, pairing


class ClientRefusal(ValueError):
    """Only fixed local refusal codes, never a path or credential."""


def require(value, reason):
    if not value:
        raise ClientRefusal(reason)


def windows_sddl(path):
    """Native security descriptor; no localized text, temp files or secret bytes."""
    from ctypes import wintypes
    adv = ctypes.WinDLL("advapi32", use_last_error=True)
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    ptr = ctypes.c_void_p
    get = adv.GetNamedSecurityInfoW
    get.argtypes = [wintypes.LPWSTR, wintypes.DWORD, wintypes.DWORD,
                    ctypes.POINTER(ptr), ctypes.POINTER(ptr), ctypes.POINTER(ptr),
                    ctypes.POINTER(ptr), ctypes.POINTER(ptr)]
    get.restype = wintypes.DWORD
    convert = adv.ConvertSecurityDescriptorToStringSecurityDescriptorW
    convert.argtypes = [ptr, wintypes.DWORD, wintypes.DWORD, ctypes.POINTER(ptr), ctypes.POINTER(wintypes.DWORD)]
    convert.restype = wintypes.BOOL
    free = kernel.LocalFree
    free.argtypes = [ptr]
    free.restype = ptr
    owner, dacl, descriptor, text = ptr(), ptr(), ptr(), ptr()
    try:
        require(get(str(path), 1, 5, ctypes.byref(owner), None, ctypes.byref(dacl), None,
                    ctypes.byref(descriptor)) == 0 and bool(dacl), "CLAIMS_PRIVATE_ACL_UNVERIFIED")
        require(convert(descriptor, 1, 5, ctypes.byref(text), None), "CLAIMS_PRIVATE_ACL_UNVERIFIED")
        return ctypes.wstring_at(text)
    finally:
        if text: free(text)
        if descriptor: free(descriptor)


def private_file_sddl(value, sid):
    # Inherited files have ID ACE flags; explicitly restricted files have none.
    match = re.fullmatch(r"D:(?:P(?:AI|AR)*|AI|AR)(\([^()]+\)\([^()]+\))", value)
    if not match:
        return False
    principals = set()
    for ace in re.findall(r"\(([^()]+)\)", match.group(1)):
        fields = ace.split(";")
        if (len(fields) != 6 or fields[0] != "A" or fields[1] not in {"", "ID"}
                or fields[2].casefold() not in {"fa", "0x1f01ff"} or fields[3] or fields[4]):
            return False
        principals.add("S-1-5-18" if fields[5] == "SY" else fields[5])
    return principals == {sid, "S-1-5-18"}


def private_verifier(folder, repo, pairing):
    sid = None
    if os.name == "nt":
        require(ctypes.windll.kernel32.GetDriveTypeW(str(folder.anchor)) == 3, "CLAIMS_LOCAL_FIXED_DISK_REQUIRED")
        sid = pairing.current_user_sid()
        require(sid is not None, "CLAIMS_LOCAL_OWNER_UNKNOWN")

    def verify(path, directory=False):
        require(path.resolve(strict=True) == path and not path.is_symlink() and
                not getattr(path, "is_junction", lambda: False)() and not path.is_relative_to(repo),
                "CLAIMS_LINKED_OR_REPO_CONFIG_DENIED")
        require(path.is_dir() if directory else path.is_file(), "CLAIMS_PRIVATE_CONFIG_REQUIRED")
        if sid is not None:
            descriptor = windows_sddl(path)
            # Native owner must be the current local SID, not another principal.
            owner, sep, dacl = descriptor.partition("D:")
            require(sep and owner == "O:" + sid, "CLAIMS_PRIVATE_ACL_UNVERIFIED")
            check_acl = pairing.private_sddl if directory else private_file_sddl
            require(check_acl("D:" + dacl, sid), "CLAIMS_PRIVATE_ACL_UNVERIFIED")
        else:
            info = path.stat()
            require(info.st_uid == os.getuid() and stat.S_IMODE(info.st_mode) & 0o077 == 0,
                    "CLAIMS_PRIVATE_ACL_UNVERIFIED")

    return verify


def verify_private(config, repo, protocol, pairing):
    config = Path(config)
    require(config.is_absolute() and config.name == "client-pin.json" and not str(config).startswith(("\\\\", "//")),
            "CLAIMS_PRIVATE_CONFIG_REQUIRED")
    folder = config.parent
    ca = folder / "ca.pem"
    verify = private_verifier(folder, repo, pairing)
    verify(folder, directory=True); verify(config); verify(ca)
    pin = protocol.file_json(config, repo)  # Only after ACL validation.
    require(set(pin) == CONFIG_FIELDS and pin["caFile"] == "ca.pem", "CLAIMS_CONFIG_PIN_OR_SCHEMA_MISMATCH")
    owner = protocol.owner_key(pin["owner"])
    allowed = {"auth.json"}
    # Host-local provisioning may reuse its already restricted per-owner file;
    # never read an arbitrary name or a credential for another owner.
    if re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,95}", owner):
        allowed.add(owner + "-auth.json")
    require(isinstance(pin["authFile"], str) and pin["authFile"] in allowed, "CLAIMS_CONFIG_AUTH_BASENAME_DENIED")
    auth = folder / pin["authFile"]
    verify(auth)
    return pin, auth, ca


def rebind(repo, old_sha, new_sha, config):
    """Explicit authenticated new base; atomically change only the private repoSha."""
    lock = temporary = None
    lock_identity = temp_identity = None
    replaced = False
    try:
        protocol, pairing = installed()
        require(isinstance(old_sha, str) and protocol.plan.SHA.fullmatch(old_sha) and old_sha != new_sha,
                "CLAIMS_REBIND_EXACT_DISTINCT_OLD_SHA_REQUIRED")
        root = protocol.identity(repo, new_sha)
        pin, _, _ = verify_private(config, root, protocol, pairing)
        require(pin["repoSha"] == old_sha, "CLAIMS_REBIND_OLD_PIN_MISMATCH")
        config = Path(config)
        verify = private_verifier(config.parent, root, pairing)
        lock = config.parent / ".client-pin.rebind.lock"
        # All cooperating writers serialize on the same local-only file. An
        # abandoned lock is HOLD, never automatically deleted by another writer.
        try:
            fd = pairing.create_private_file(lock)
        except FileExistsError:
            return {"status":"HOLD", "reason":"CLAIMS_REBIND_LOCKED"}
        try:
            lock_identity = os.fstat(fd)
        finally:
            os.close(fd)
        verify(lock)
        pin, auth_file, ca = verify_private(config, root, protocol, pairing)
        require(pin["repoSha"] == old_sha, "CLAIMS_REBIND_OLD_PIN_MISMATCH")
        with config.open("rb") as f:
            original = f.read(protocol.REQUEST_LIMIT + 1)
        require(protocol.read_json(original) == pin, "CLAIMS_REBIND_CONFIG_CHANGED")
        pairing.endpoint(pin["endpoint"])
        require(isinstance(pin["leafSha256"], str) and pairing.HEX64.fullmatch(pin["leafSha256"]),
                "CLAIMS_TLS_PIN_REQUIRED")
        ca_content = pairing.public_ca(ca)
        owner = protocol.owner_key(pin["owner"])
        auth = protocol.file_json(auth_file, root)
        require(set(auth) == {"owner", "token"} and auth["owner"] == owner, "CLAIMS_CONFIG_OWNER_MISMATCH")
        secret = protocol.token(auth["token"])
        payload = {"schemaVersion":1, "repository":protocol.REPO_ID, "repoSha":new_sha, "action":"list"}
        def verify_remote_pin():
            result = protocol.remote(pin["endpoint"].rstrip("/"), owner, secret, payload, ca,
                                     leaf_sha256=pin["leafSha256"])
            require(result.get("status") == "CLAIMS_COMPLETE" and result.get("repoSha") == new_sha and
                    result.get("repository") == protocol.REPO_ID and result.get("claimsComplete") is True,
                    "CLAIMS_REBIND_AUTHENTICATED_NEW_PIN_UNVERIFIED")
            protocol.identity(root, new_sha)
        verify_remote_pin()
        desired = dict(pin, repoSha=new_sha)
        temporary = config.parent / (".client-pin.rebind-" + secrets.token_hex(8) + ".tmp")
        fd = pairing.create_private_file(temporary)
        try:
            temp_identity = os.fstat(fd)
            with os.fdopen(fd, "wb", closefd=False) as f:
                f.write(json.dumps(desired, ensure_ascii=True, separators=(",", ":")).encode("utf-8"))
                f.flush(); os.fsync(f.fileno())
        finally:
            os.close(fd)
        verify(temporary)
        def verify_unchanged():
            latest, latest_auth, latest_ca = verify_private(config, root, protocol, pairing)
            with config.open("rb") as f:
                unchanged = f.read(protocol.REQUEST_LIMIT + 1) == original
            require(latest == pin and unchanged and latest_auth == auth_file and latest_ca == ca,
                    "CLAIMS_REBIND_CONFIG_CHANGED")
            require(protocol.file_json(auth_file, root) == auth and pairing.public_ca(ca) == ca_content,
                    "CLAIMS_REBIND_CREDENTIAL_FILES_CHANGED")
        verify_unchanged()
        verify_remote_pin()  # Reconfirm the exact authenticated host immediately before replacement.
        verify_unchanged()
        protocol.identity(root, new_sha)
        require(os.path.samestat(lock_identity, lock.stat(follow_symlinks=False)) and
                os.path.samestat(temp_identity, temporary.stat(follow_symlinks=False)), "CLAIMS_REBIND_STAGING_CHANGED")
        os.replace(temporary, config)  # Atomic, same local private folder.
        replaced = True
        updated, final_auth, final_ca = verify_private(config, root, protocol, pairing)
        require(updated == desired and final_auth == auth_file and final_ca == ca,
                "CLAIMS_REBIND_POSTFLIGHT_UNVERIFIED")
        protocol.identity(root, new_sha)
        return {"status":"REBOUND", "previousRepoSha":old_sha, "repoSha":new_sha, "owner":owner}
    except ClientRefusal as exc:
        return {"status":"HOLD", "reason":"CLAIMS_REBIND_OUTCOME_UNKNOWN_CHECK_CONFIG" if replaced else str(exc)}
    except (ValueError, KeyError, TypeError, OSError, subprocess.SubprocessError, RecursionError):
        return {"status":"HOLD", "reason":"CLAIMS_REBIND_OUTCOME_UNKNOWN_CHECK_CONFIG" if replaced else "CLAIMS_REBIND_CONFIG_OR_PIN_UNVERIFIED"}
    finally:
        # Never delete another writer's lock/staging file, including after a
        # failed exclusive create; the auth/CA are never opened for writing.
        for path, identity in ((temporary, temp_identity), (lock, lock_identity)):
            if path is not None and identity is not None:
                try:
                    if not path.is_symlink() and os.path.samestat(identity, path.stat(follow_symlinks=False)):
                        path.unlink()
                except OSError:
                    pass


def read_verified_snapshot(store, repo_sha, check=lambda:None):
    """Internal handoff of the existing authenticated complete paged snapshot.

    Read-only, no execution or lease grant. The caller must bind the exact
    relevant owner/claim scope to its native observation and recheck when
    required; this instantaneous proof is not a continuous lease.
    """
    return request(store,_INTERNAL_SNAPSHOT,{"repo_sha":repo_sha},check,result_limit=0)


def request(store, tool, args, check, *, result_limit):
    """Read-only advisory planning and explicit mutations; HOLD is never authority."""
    def failure(reason):
        result={"status":"HOLD","reason":reason}
        if tool=="claims_plan":result.update(planOnly=True,dispatchCount=0,proposed=[],claimsComplete=False)
        elif tool=="claims_status":result["claimsComplete"]=False
        elif tool==_INTERNAL_SNAPSHOT:result.update(claimsComplete=False,snapshotVerified=False,executionAllowed=False,currentPass=False)
        return result
    if store.claims_config is None:
        return failure("CLAIMS_CLIENT_NOT_CONFIGURED")
    try:
        protocol, pairing = installed()
        sha = args["repo_sha"]
        root = protocol.identity(store.repo, sha)
        pin, auth_file, ca = verify_private(store.claims_config, root, protocol, pairing)
        require(pin["repoSha"] == sha, "CLAIMS_CONFIG_PIN_OR_SCHEMA_MISMATCH")
        pairing.endpoint(pin["endpoint"])
        require(isinstance(pin["leafSha256"], str) and pairing.HEX64.fullmatch(pin["leafSha256"]),
                "CLAIMS_TLS_PIN_REQUIRED")
        owner = protocol.owner_key(pin["owner"])
        pairing.public_ca(ca)
        action = {"claims_status":"list", "claims_acquire":"acquire", "claims_release":"release", "claims_plan":"snapshot",
                  "claims_close_reserve":"close-reserve", "claims_close_unreserve":"close-unreserve", "claims_close_release":"close-release",
                  "claims_evidence_acquire_batch":"evidence-acquire-batch",
                  _INTERNAL_SNAPSHOT:"snapshot"}[tool]
        payload = {"schemaVersion": 1, "repository": protocol.REPO_ID, "repoSha": sha, "action": action}
        candidates = None
        optimization_coordination_confirmed = False
        if action in ("acquire", "release", "close-reserve", "close-unreserve", "close-release", "evidence-acquire-batch"):
            require(args.get("confirmed") is True, "CLAIMS_EXPLICIT_CONFIRMATION_REQUIRED")
        if tool == "claims_plan":
            optimization_coordination_confirmed=args.get("optimization_coordination_confirmed",False)
            require(type(optimization_coordination_confirmed) is bool,"EXTERNAL_OPTIMIZATION_OWNERSHIP_UNCONFIRMED")
            candidates = args["candidates"]
            require(isinstance(candidates,list) and 1<=len(candidates)<=MAX_PLAN_CANDIDATES,
                    "CLAIMS_PLAN_CANDIDATES_BOUND")
            for candidate in candidates:
                require(protocol.valid_candidate_fields(candidate),"INVALID_CLAIM_SCOPE_FIELDS")
                normalized=protocol.plan.scope(root,candidate)
                require(normalized["owner"]==owner,"CLAIMS_PLAN_OWNER_MISMATCH")
        if action == "acquire":
            candidate = args["candidate"]
            require(protocol.valid_candidate_fields(candidate), "INVALID_CLAIM_SCOPE_FIELDS")
            normalized = protocol.plan.scope(root, candidate)
            require(normalized["owner"] == owner and normalized["authorization"] == "confirmed" and not normalized["dependencies"],
                    "OWNER_SCOPE_NOT_AUTHORIZED")
            require(protocol.verified_index_pin(root, store.index, sha), "CLAIMS_LOCAL_INDEX_PIN_MISMATCH")
            payload["candidate"] = candidate
        elif action == "release":
            payload["id"] = protocol.plan.exact_id(args["id"])
            require(isinstance(args["claim_id"], str) and protocol.CLAIM_ID.fullmatch(args["claim_id"]), "INVALID_CLAIM_ID")
            payload["claimId"] = args["claim_id"]
        elif action == "evidence-acquire-batch":
            protocol.evidence_batch_candidates(root,owner,args["candidates"])
            require(protocol.verified_index_pin(root,store.index,sha),"CLAIMS_LOCAL_INDEX_PIN_MISMATCH")
            payload["candidates"]=args["candidates"]
        elif action == "close-reserve":
            payload["members"] = protocol.close_members(args["members"])
            payload["recoveryProtocol"] = protocol.CLOSE_RECOVERY_PROTOCOL
        elif action in ("close-unreserve", "close-release"):
            payload["receipt"] = protocol.verify_close_receipt(args["receipt"],owner)
        auth = protocol.file_json(auth_file, root)
        require(set(auth) == {"owner", "token"} and auth["owner"] == owner, "CLAIMS_CONFIG_OWNER_MISMATCH")
        secret = protocol.token(auth["token"])
        require(secret not in json.dumps(payload, ensure_ascii=True) and
                (candidates is None or secret not in json.dumps(candidates,ensure_ascii=True)),
                "CLAIMS_CREDENTIAL_IN_REQUEST_DENIED")
        def fetch_snapshot(req,timeout):
            response=protocol.remote(pin["endpoint"].rstrip("/"),owner,secret,req,ca,
                                     leaf_sha256=pin["leafSha256"],timeout=timeout)
            require(secret not in json.dumps(response,ensure_ascii=True),"CLAIMS_RESPONSE_REDACTED_RECONCILE_LIST")
            return response
        def verified_snapshot():
            try:
                return protocol.complete_snapshot(root,sha,owner,fetch_snapshot,check)
            except protocol.plan.Refusal:
                raise ClientRefusal("CLAIMS_SNAPSHOT_INCOMPLETE_OR_STALE") from None
        def snapshot_summary(header):
            # This response does NOT contain the complete scope list. Never
            # present an internally verified digest/count as complete claims.
            return {"claimsComplete":False,"snapshotVerified":True,"snapshotDigest":header["snapshotDigest"],
                    "snapshotClaimCount":header["totalClaims"],"repoSha":sha,"configuredOwner":owner}
        def bounded(value):
            return len(json.dumps(value,ensure_ascii=True).encode("utf-8"))<=result_limit
        # Recheck exact checkout directly before the remote request. Never send
        # token to a caller-supplied target, never retry unknown mutation outcome.
        protocol.identity(root, sha)
        check()
        if tool == _INTERNAL_SNAPSHOT:
            header,rows=verified_snapshot()
            check(); protocol.identity(root,sha)
            result={"status":"VERIFIED_INTERNAL_SNAPSHOT","repoSha":sha,"configuredOwner":owner,
                    "snapshotDigest":header["snapshotDigest"],"snapshotClaimCount":header["totalClaims"],
                    "claimsComplete":True,"snapshotVerified":True,"claims":rows,
                    "executionAllowed":False,"currentPass":False}
            require(secret not in json.dumps(result,ensure_ascii=True),"CLAIMS_RESPONSE_REDACTED_RECONCILE_LIST")
            # Internal consumers receive the already bounded protocol snapshot,
            # never an MCP result or a partial list induced by MCP byte limits.
            require(len(json.dumps(result,ensure_ascii=True).encode("utf-8"))<=protocol.RESPONSE_LIMIT+2048,
                    "CLAIMS_SNAPSHOT_OUTPUT_BOUND")
            return result
        if tool == "claims_plan":
            header,rows=verified_snapshot()
            protocol.identity(root,sha)
            now=datetime.now(timezone.utc)
            snapshot={"schemaVersion":1,"repoSha":sha,"source":"central-verified-snapshot",
                      "createdAt":now.isoformat(),"expiresAt":(now+timedelta(minutes=2)).isoformat(),
                      "claimsComplete":True,"claims":rows,"candidates":candidates,
                      "optimizationState":"external-active" if any(r["domain"]=="optimization" for r in rows) else "released-by-coordinator"}
            planned=protocol.plan._plan_dispatch_central(root,store.index,snapshot,
                        optimization_coordination_confirmed=optimization_coordination_confirmed)
            check()
            try:
                final=protocol.verify_snapshot_header(fetch_snapshot(protocol.snapshot_request(sha),5.0),sha,owner)
                require(final==header,"CLAIMS_SNAPSHOT_CHANGED_DURING_PLAN")
            except protocol.plan.Refusal:
                raise ClientRefusal("CLAIMS_SNAPSHOT_CHANGED_DURING_PLAN") from None
            protocol.identity(root,sha)
            require(type(planned.get("dispatchCount")) is int and planned["dispatchCount"]==0 and planned.get("planOnly") is True,
                    "CLAIMS_PLAN_ADVISORY_PROOF_UNVERIFIED")
            result=dict(planned,**snapshot_summary(header))
            require(secret not in json.dumps(result,ensure_ascii=True),"CLAIMS_RESPONSE_REDACTED_RECONCILE_LIST")
            if not bounded(result):
                return dict(snapshot_summary(header),status="HOLD",reason="OUTPUT_BUDGET",planOnly=True,dispatchCount=0,proposed=[])
            return result
        result = protocol.remote(pin["endpoint"].rstrip("/"), owner, secret, payload, ca, leaf_sha256=pin["leafSha256"])
        try:
            protocol.identity(root, sha)
        except (ValueError, OSError, subprocess.SubprocessError):
            # A mutation might already be durable on the old pin; do not claim
            # authority in the now-changed local checkout or retry automatically.
            return {"status":"HOLD", "reason":"CLAIMS_LOCAL_PIN_CHANGED_RECONCILE_LIST"}
        # No credential echoes, even if a misbehaving peer returns arbitrary data.
        if secret in json.dumps(result, ensure_ascii=True):
            return {"status":"HOLD", "reason":"CLAIMS_RESPONSE_REDACTED_RECONCILE_LIST"}
        if result.get("status") == "CLAIMS_COMPLETE":
            result = dict(result,configuredOwner=owner)
            if not bounded(result):
                header,rows=verified_snapshot()
                protocol.identity(root,sha)
                whole={"status":"CLAIMS_COMPLETE","claims":rows,"claimsComplete":True,"repoSha":sha,
                       "repository":protocol.REPO_ID,"configuredOwner":owner,"snapshotDigest":header["snapshotDigest"]}
                if bounded(whole):return whole
                return dict(snapshot_summary(header),status="HOLD",reason="COMPLETE_LIST_OUTPUT_BOUND")
        if not bounded(result):
            return {"status":"HOLD", "reason":"COMPLETE_LIST_OUTPUT_BOUND", "claimsComplete":False}
        return result
    except ClientRefusal as exc:
        return failure(str(exc))
    except (ValueError, KeyError, TypeError, OSError, subprocess.SubprocessError, RecursionError):
        # Fixed code only: no paths, credential strings or arbitrary exception text.
        return failure("CLAIMS_CLIENT_CONFIG_SCOPE_OR_PIN_UNVERIFIED")
