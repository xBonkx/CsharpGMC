"""MCP client for the authenticated central Forge registry; never owns a local DB."""
from __future__ import annotations

import ctypes
import json
import os
from pathlib import Path
import re
import stat
import subprocess

import route_bridge

DISPATCH = Path(__file__).resolve().parents[2] / "gmc-forge" / "dispatch"
TOOLS = ("claims_status", "claims_acquire", "claims_release")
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


def verify_private(config, repo, protocol, pairing):
    config = Path(config)
    require(config.is_absolute() and config.name == "client-pin.json" and not str(config).startswith(("\\\\", "//")),
            "CLAIMS_PRIVATE_CONFIG_REQUIRED")
    folder = config.parent
    ca = folder / "ca.pem"
    sid = None
    if os.name == "nt":
        require(ctypes.windll.kernel32.GetDriveTypeW(str(folder.anchor)) == 3, "CLAIMS_LOCAL_FIXED_DISK_REQUIRED")
        raw = subprocess.check_output(["whoami", "/user", "/fo", "csv", "/nh"], stderr=subprocess.DEVNULL, timeout=10)
        match = re.search(rb"S-1-(?:\d+-)*\d+", raw)
        require(match is not None, "CLAIMS_LOCAL_OWNER_UNKNOWN")
        sid = match.group().decode("ascii")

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


def request(store, tool, args, check, *, result_limit):
    """Explicit mutation only; HOLD is not an acquisition or release receipt."""
    if store.claims_config is None:
        return {"status": "HOLD", "reason": "CLAIMS_CLIENT_NOT_CONFIGURED"}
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
        action = {"claims_status":"list", "claims_acquire":"acquire", "claims_release":"release"}[tool]
        payload = {"schemaVersion": 1, "repository": protocol.REPO_ID, "repoSha": sha, "action": action}
        if action != "list":
            require(args.get("confirmed") is True, "CLAIMS_EXPLICIT_CONFIRMATION_REQUIRED")
        if action == "acquire":
            candidate = args["candidate"]
            require(isinstance(candidate, dict) and set(candidate) == protocol.FIELDS, "INVALID_CLAIM_SCOPE_FIELDS")
            normalized = protocol.plan.scope(root, candidate)
            require(normalized["owner"] == owner and normalized["authorization"] == "confirmed" and not normalized["dependencies"],
                    "OWNER_SCOPE_NOT_AUTHORIZED")
            require(protocol.verified_index_pin(root, store.index, sha), "CLAIMS_LOCAL_INDEX_PIN_MISMATCH")
            payload["candidate"] = candidate
        elif action == "release":
            payload["id"] = protocol.plan.exact_id(args["id"])
            require(isinstance(args["claim_id"], str) and protocol.CLAIM_ID.fullmatch(args["claim_id"]), "INVALID_CLAIM_ID")
            payload["claimId"] = args["claim_id"]
        auth = protocol.file_json(auth_file, root)
        require(set(auth) == {"owner", "token"} and auth["owner"] == owner, "CLAIMS_CONFIG_OWNER_MISMATCH")
        secret = protocol.token(auth["token"])
        require(secret not in json.dumps(payload, ensure_ascii=True), "CLAIMS_CREDENTIAL_IN_REQUEST_DENIED")
        # Recheck exact checkout directly before the remote request. Never send
        # token to a caller-supplied target, never retry unknown mutation outcome.
        protocol.identity(root, sha)
        check()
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
        if len(json.dumps(result, ensure_ascii=True).encode("utf-8")) > result_limit:
            return {"status":"HOLD", "reason":"COMPLETE_LIST_OUTPUT_BOUND", "claimsComplete":False}
        if result.get("status") == "CLAIMS_COMPLETE":
            result = dict(result, configuredOwner=owner)
        return result
    except ClientRefusal as exc:
        return {"status":"HOLD", "reason":str(exc)}
    except (ValueError, KeyError, TypeError, OSError, subprocess.SubprocessError, RecursionError):
        # Fixed code only: no paths, credential strings or arbitrary exception text.
        return {"status":"HOLD", "reason":"CLAIMS_CLIENT_CONFIG_SCOPE_OR_PIN_UNVERIFIED"}
