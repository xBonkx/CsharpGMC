"""Deterministic local Forge graph readiness; explicit ensure only builds the index."""
from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import secrets
import stat
import subprocess
import sys
from contextlib import contextmanager

sys.dont_write_bytecode = True
HERE = Path(__file__).resolve().parent
TRUSTED_ROOT = HERE.parents[2]
sys.path.insert(0, str(HERE.parents[1] / "dev-index" / "mcp"))
from index_store import git, compact, IndexErrorDetail

ENGINE_DIR = "tools/dev-index/engine"
ENGINE_DLL = ENGINE_DIR + "/bin/Release/net10.0/GmcSmeta.DevIndex.dll"
SERVER = "tools/dev-index/mcp/server.py"
FORGE_CLI = "tools/gmc-forge/gmc.py"
DEFAULT_CACHE = r"D:\GMC-dev-index-cache"
HEX64 = re.compile(r"[0-9a-f]{64}\Z")
GIT_SHA = re.compile(r"(?:[0-9a-f]{40}|[0-9a-f]{64})\Z")


class Refusal(ValueError):
    def __init__(self, status, message):
        super().__init__(message)
        self.status = status


def present(path):
    # lexists detects a dangling symlink too; no following it.
    return os.path.lexists(path)


def local_path(value, *, must_exist=True):
    try:
        p = Path(value)
        if (not p.is_absolute() or ".." in p.parts or p.anchor.startswith(("\\\\", "//"))
                or any("\x00" in part or ":" in part for part in p.parts[1:])):
            raise Refusal("INVALID_PATH", "Use an absolute physical local path, not UNC or a traversal.")
        for part in [*reversed(p.parents), p]:
            try:
                info = part.lstat()
            except FileNotFoundError:
                continue
            if (stat.S_ISLNK(info.st_mode) or
                    getattr(info, "st_file_attributes", 0) & getattr(stat, "FILE_ATTRIBUTE_REPARSE_POINT", 0x400)):
                raise Refusal("INVALID_PATH", "Symlink/reparse paths are not accepted for Forge caches or checkouts.")
        canonical = p.resolve(strict=must_exist)
        if canonical != p:
            raise Refusal("INVALID_PATH", "Use the canonical physical local path.")
        return canonical
    except (OSError, RuntimeError) as exc:
        raise Refusal("INVALID_PATH", "Local path unavailable.") from exc


def file_hash(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def checkout(value):
    root = local_path(value)
    if not root.is_dir() or Path(git(root, "rev-parse", "--show-toplevel").strip()).resolve() != root:
        raise Refusal("INVALID_REPO", "Use the exact canonical Git checkout root.")
    return root


def cache_directory(value, repo, trusted):
    if value is None:
        if os.name != "nt" or not Path(DEFAULT_CACHE).is_dir():
            raise Refusal("CACHE_ROOT_REQUIRED", "Specify an existing owner-approved local --cache-home.")
        value = DEFAULT_CACHE
    home = local_path(value)
    if (not home.is_dir() or home.parent == home or home.is_relative_to(repo) or home.is_relative_to(trusted)
            or repo.is_relative_to(home) or trusted.is_relative_to(home)):
        raise Refusal("INVALID_CACHE_ROOT", "Cache home must be an existing dedicated directory outside the checkouts.")
    return home


def engine_sources(root):
    # The invoked installed engine, not a requester-selected executable,
    # defines trusted source. Only exact tracked engine paths are compared.
    try:
        tracked = git(root, "ls-files", "-z", "--cached", "--", ENGINE_DIR).split("\0")
        extras = git(root, "ls-files", "-z", "--others", "--exclude-standard", "--", ENGINE_DIR).split("\0")
        dirty = git(root, "diff", "--no-ext-diff", "--no-textconv", "--name-only", "-z", "HEAD", "--", ENGINE_DIR)
    except IndexErrorDetail as exc:
        raise Refusal("ENGINE_BUILD_REQUIRED", "Cannot establish exact tracked engine sources.") from exc
    if dirty or any(extras):
        raise Refusal("ENGINE_BUILD_REQUIRED", "Engine sources are modified or untracked; review and build the engine explicitly.")
    result = {}
    for rel in sorted(set(p for p in tracked if p)):
        if (not rel.startswith(ENGINE_DIR + "/") or "\\" in rel or ":" in rel
                or any(part in {"", ".", "..", "bin", "obj"} for part in rel.split("/"))):
            raise Refusal("ENGINE_BUILD_REQUIRED", "Unexpected tracked engine source path.")
        path = local_path(root / rel)
        if not path.is_relative_to(root) or not path.is_file():
            raise Refusal("ENGINE_BUILD_REQUIRED", "Tracked engine source is not an ordinary local file.")
        result[rel] = file_hash(path)
    if not {ENGINE_DIR + "/Program.cs", ENGINE_DIR + "/GmcSmeta.DevIndex.csproj"} <= result.keys():
        raise Refusal("ENGINE_BUILD_REQUIRED", "Tracked Forge engine sources are missing.")
    return result


def trusted_engine(repo, trusted):
    if engine_sources(repo) != engine_sources(trusted):
        raise Refusal("ENGINE_BUILD_REQUIRED", "This checkout's engine sources differ from the trusted installed engine sources.")
    dll = trusted / ENGINE_DLL
    for p in (dll, dll.with_suffix(".deps.json"), dll.with_suffix(".runtimeconfig.json")):
        if not present(p):
            raise Refusal("ENGINE_BUILD_REQUIRED", "Trusted Release engine is not installed; build only the local Forge engine explicitly.")
        if not local_path(p).is_file():
            raise Refusal("ENGINE_BUILD_REQUIRED", "Trusted Release engine file unavailable.")
    return dll


def run_engine(dll, repo, action, index=None, *, reuse_core=None, transfer_from=None):
    """Fixed installed engine only; no shell, arbitrary DLL, product or SQL."""
    args = ["dotnet", str(dll), action, "--repo", str(repo)]
    if action == "verify-cache":
        args += ["--index", str(index)]
    elif action == "build":
        args += ["--out", str(index)]
        if reuse_core is not None:
            args += ["--reuse-core", str(reuse_core)]
    elif action == "transfer-identical":
        if transfer_from is None:raise RuntimeError("Exact prior repo and graph required")
        prior_root,prior_index=transfer_from
        args += ["--out",str(index),"--from-repo",str(prior_root),"--from-index",str(prior_index)]
    elif action != "cache-key":
        raise RuntimeError("unsupported engine operation")
    if transfer_from is not None and action!="transfer-identical":raise RuntimeError("Transfer is only an explicit engine operation")
    if reuse_core is not None and action != "build":
        raise RuntimeError("Core reuse is only an explicit build option")
    try:
        process = subprocess.run(args, stdin=subprocess.DEVNULL, capture_output=True,
                                 timeout=300 if action in ("build","transfer-identical") else 120, check=False)
    except (OSError, subprocess.TimeoutExpired) as exc:
        status = "BUILD_UNCONFIRMED" if action in ("build","transfer-identical") else "ENGINE_VERIFICATION_UNAVAILABLE"
        raise Refusal(status, "Installed engine did not complete the requested operation; no automatic retry.") from exc
    if process.returncode or len(process.stdout) > 32768:
        status = "BUILD_UNCONFIRMED" if action in ("build","transfer-identical") else "ENGINE_VERIFICATION_REFUSED"
        raise Refusal(status, "Installed engine refused the operation; no fallback to another graph.")
    try:
        result = json.loads(process.stdout)
    except (ValueError, UnicodeError) as exc:
        raise Refusal("BUILD_UNCONFIRMED" if action in ("build","transfer-identical") else "ENGINE_VERIFICATION_REFUSED",
                      "Installed engine returned no valid bounded proof.") from exc
    if not isinstance(result, dict):
        raise Refusal("BUILD_UNCONFIRMED" if action in ("build","transfer-identical") else "ENGINE_VERIFICATION_REFUSED",
                      "Invalid installed engine result.")
    return result


def key_for(repo, dll):
    head = git(repo, "rev-parse", "--verify", "HEAD").strip()
    if not GIT_SHA.fullmatch(head):
        raise Refusal("INVALID_REPO", "Cannot establish exact checkout HEAD.")
    key = run_engine(dll, repo, "cache-key")
    if (key.get("indexedAtSha") != head or
            any(not HEX64.fullmatch(str(key.get(k, ""))) for k in ("worktreeId", "graphKey", "sourceFingerprint"))
            or git(repo, "rev-parse", "--verify", "HEAD").strip() != head):
        raise Refusal("PLAN_CHANGED", "HEAD or engine key changed during planning; retry explicitly.")
    # Feature support comes from the actual installed binary's read-only
    # cache-key response, not an inference from source text or DLL timestamps.
    features = key.get("features")
    return {**{k: key[k] for k in ("worktreeId", "graphKey", "sourceFingerprint", "indexedAtSha")},
            "reuseCoreSupported": isinstance(features, list) and "reuse-core" in features,
            "transferIdenticalSupported": isinstance(features,list) and "transfer-identical" in features}


def proof_for(repo, dll, path, key):
    proof = run_engine(dll, repo, "verify-cache", path)
    if (proof.get("verified") is not True or proof.get("verifiedRepoSha") != key["indexedAtSha"]
            or not GIT_SHA.fullmatch(str(proof.get("indexedAtSha", "")))
            or any(proof.get(k) != key[k] for k in ("worktreeId", "graphKey", "sourceFingerprint"))
            or not HEX64.fullmatch(str(proof.get("graphSha256", "")))
            or git(repo, "rev-parse", "--verify", "HEAD").strip() != key["indexedAtSha"]):
        raise Refusal("ENGINE_VERIFICATION_REFUSED", "Engine proof does not bind the exact current checkout and cache key.")
    return {k: proof[k] for k in ("indexedAtSha", "verifiedRepoSha", "graphSha256")}


def safe_index(home, path):
    p = local_path(path, must_exist=False)
    if p.name != "index.json" or not p.is_relative_to(home):
        raise Refusal("INVALID_CANDIDATE", "Candidate must be an exact index.json inside the approved cache home.")
    return p


def prior_core(home, prior, derived):
    try:
        index = safe_index(home, prior)
        if index == derived:
            raise Refusal("INVALID_REUSE_CORE", "Prior graph cannot be the target graph.")
        proof = local_path(str(index) + ".proof.json")
        stamps = []
        for path in (local_path(index), proof):
            if not path.is_file():
                raise Refusal("INVALID_REUSE_CORE", "Prior index.json and its immutable proof must both exist.")
            info = path.stat()
            stamps.append((info.st_dev, info.st_ino, info.st_size, info.st_mtime_ns))
        return index, tuple(stamps)
    except Refusal as exc:
        raise Refusal("INVALID_REUSE_CORE", str(exc)) from exc
    except OSError as exc:
        raise Refusal("INVALID_REUSE_CORE", "Prior graph or proof unavailable.") from exc


def incremental_metadata(summary):
    # Report only the bounded, typed metadata actually emitted by build.
    # A requested flag alone does not establish reuse or even compatibility.
    info = summary.get("incremental")
    if (not isinstance(info, dict) or type(info.get("requested")) is not bool or
            type(info.get("reused")) is not bool or (info["reused"] and not info["requested"])):
        return None
    observed = {"requested": info["requested"], "reused": info["reused"]}
    reason = info.get("reason")
    if isinstance(reason, str) and len(reason) <= 160 and all(ord(c) >= 32 for c in reason):
        observed["reason"] = reason
    for name in ("reusedReferences", "reusedCalls"):
        count = info.get(name)
        if type(count) is int and count >= 0:
            observed[name] = count
    return observed


def check_graph(repo, dll, home, path, key, *, candidate):
    p = safe_index(home, path)
    proof_path = local_path(str(p) + ".proof.json", must_exist=False)
    occupied = present(p), present(proof_path)
    if occupied == (False, False) and not candidate:
        return {"status": "NEEDS_BUILD"}
    if occupied != (True, True) or not p.is_file() or not proof_path.is_file():
        return {"status": "CANDIDATE_INVALID" if candidate else "INVALID_CACHE",
                "reason": "Graph and exact sidecar proof must both exist as local files; occupied cache not overwritten."}
    try:
        verified = proof_for(repo, dll, p, key)
    except Refusal as exc:
        return {"status": "CANDIDATE_INVALID" if candidate else "INVALID_CACHE", "reason": str(exc)}
    return {"status": "READY", "index": str(p), **verified, "reused": True}


@contextmanager
def exact_lock(home, directory):
    # Only the deterministic key path may be created. A pre-existing lock is
    # never overridden or removed; no cleanup of other graphs.
    for p in (directory.parent, directory):
        local_path(p, must_exist=False)
        if not p.is_relative_to(home):
            raise Refusal("INVALID_PATH", "Derived cache path escaped its owner-approved root.")
        p.mkdir(exist_ok=True)
        if not local_path(p).is_dir():
            raise Refusal("INVALID_PATH", "Derived cache directory is not an ordinary local directory.")
    path = local_path(directory / ".ensure.lock", must_exist=False)
    token = secrets.token_hex(16).encode()
    try:
        fd = os.open(path, os.O_CREAT | os.O_EXCL | os.O_WRONLY, 0o600)
    except FileExistsError as exc:
        raise Refusal("BUSY", "A per-key ensure lock already exists; no wait, overwrite or automatic takeover.") from exc
    identity = None
    written = False
    try:
        try:
            identity = os.fstat(fd)
            if os.write(fd, token) != len(token):
                raise OSError("incomplete exclusive lock write")
            written = True
        finally:
            os.close(fd)
        yield
    finally:
        # Remove only this invocation's exclusively created lock, and only
        # while file identity/token still agree. A failed initialization may
        # leave a prefix of our token; never delete someone else's lock.
        try:
            local_path(path)
            now = path.lstat()
            if identity is not None and (now.st_dev, now.st_ino) == (identity.st_dev, identity.st_ino):
                with path.open("rb") as stream:
                    received = stream.read(len(token) + 1)
                if received == token or (not written and token.startswith(received)):
                    path.unlink()
        except (OSError, Refusal):
            pass


def mcp_snippet(trusted, repo, index, worktree):
    name = "gmc-forge-" + worktree[:12]
    args = ["-B", str(trusted / SERVER), "--repo", str(repo), "--index", str(index), "--verify-cache", "stdio"]
    # Text only. Do not edit global or project config, trust, permissions, or
    # register an MCP server. The owner chooses the local configuration.
    fmt = lambda v: json.dumps(v, ensure_ascii=False)
    return "\n".join(("[mcp_servers." + name + "]", "command = " + fmt(sys.executable),
                      "args = " + fmt(args), "cwd = " + fmt(str(repo))))


def manage(repo, cache_home=None, candidate_index=None, *, ensure=False, snippet=False, reuse_core=None, transfer_from=None,
           _trusted=TRUSTED_ROOT):
    os.environ["GIT_NO_LAZY_FETCH"] = "1"
    os.environ["GIT_TERMINAL_PROMPT"] = "0"
    try:
        if transfer_from is not None and (not ensure or candidate_index is not None or reuse_core is not None
                                           or not isinstance(transfer_from,(tuple,list)) or len(transfer_from)!=2):
            raise Refusal("INVALID_OPTION","Identical transfer requires explicit ensure, deterministic target, and one prior exact repo/index pair.")
        if reuse_core is not None and (not ensure or candidate_index is not None):
            raise Refusal("INVALID_OPTION", "--reuse-core is only for explicit ensure of a deterministic target, not status or candidate-index.")
        trusted, root = checkout(_trusted), checkout(repo)
        home = cache_directory(cache_home, root, trusted)
        dll = trusted_engine(root, trusted)
        key = key_for(root, dll)
        derived = safe_index(home, home / key["worktreeId"] / key["graphKey"] / "index.json")
        candidate = candidate_index is not None
        index = safe_index(home, candidate_index) if candidate else derived
        prior, prior_stamp = prior_core(home, reuse_core, derived) if reuse_core is not None else (None, None)
        transfer_root=transfer_index=transfer_stamp=transfer_key=None
        transfer_info=None
        if transfer_from is not None:
            transfer_root=checkout(transfer_from[0]);transfer_index,transfer_stamp=prior_core(home,transfer_from[1],derived)
            if transfer_root==root:raise Refusal("INVALID_REUSE_CORE","Identical transfer requires a distinct prior checkout.")
            transfer_info={"requested":True,"reused":False,"reason":"unsupported_engine"}
            if key["transferIdenticalSupported"]:
                if trusted_engine(transfer_root,trusted)!=dll:
                    raise Refusal("ENGINE_BUILD_REQUIRED","Prior checkout differs from installed trusted engine.")
                transfer_key=key_for(transfer_root,dll)
                transfer_info["reason"]="different_source_fingerprint"
                if transfer_key["sourceFingerprint"]==key["sourceFingerprint"]:
                    proof=proof_for(transfer_root,dll,transfer_index,transfer_key)
                    if proof["indexedAtSha"]!=transfer_key["indexedAtSha"]:
                        raise Refusal("INVALID_REUSE_CORE","Transfer prior graph is not indexed at its exact previous pin.")
                    transfer_info["reason"]="eligible_source_fingerprint"
        identity = {"workspace": str(root), "cacheHome": str(home), "derivedIndex": str(derived),
                    "trustedForgeCli": str(trusted / FORGE_CLI), "trustedServer": str(trusted / SERVER),
                    "currentHead": key["indexedAtSha"], "worktreeId": key["worktreeId"],
                    "graphKey": key["graphKey"], "sourceFingerprint": key["sourceFingerprint"],
                    "reuseCoreSupported": key["reuseCoreSupported"],"transferIdenticalSupported":key["transferIdenticalSupported"]}
        if prior is not None:
            identity["coreReuseRequested"] = True
        result = check_graph(root, dll, home, index, key, candidate=candidate)
        if ensure and result["status"] == "NEEDS_BUILD":
            if candidate or index != derived:
                raise Refusal("INVALID_CANDIDATE", "Ensure builds only the deterministic derived cache path.")
            if prior is not None and not key["reuseCoreSupported"]:
                raise Refusal("ENGINE_FEATURE_UNAVAILABLE", "Installed engine does not advertise reuse-core; use explicit cold ensure or update the trusted engine.")
            with exact_lock(home, derived.parent):
                # Full key before and after build; reuse a valid graph if a
                # concurrent invocation completed before the lock was acquired.
                dll = trusted_engine(root, trusted)
                if key_for(root, dll) != key:
                    raise Refusal("PLAN_CHANGED", "Inputs changed before build; replan explicitly.")
                result = check_graph(root, dll, home, derived, key, candidate=False)
                if result["status"] == "NEEDS_BUILD":
                    summary=None
                    if transfer_info is not None and transfer_info["reason"]=="eligible_source_fingerprint":
                        if prior_core(home,transfer_index,derived)[1]!=transfer_stamp or key_for(transfer_root,dll)!=transfer_key:
                            raise Refusal("PLAN_CHANGED","Prior graph or exact inputs changed before transfer.")
                        outcome=run_engine(dll,root,"transfer-identical",derived,transfer_from=(transfer_root,transfer_index))
                        if prior_core(home,transfer_index,derived)[1]!=transfer_stamp or key_for(transfer_root,dll)!=transfer_key:
                            raise Refusal("PLAN_CHANGED","Prior graph or exact inputs changed during transfer.")
                        if outcome.get("eligible") is True:
                            count=outcome.get("transferredBytes")
                            if (outcome.get("reason")!="verified_identical_inputs" or outcome.get("repoSha")!=key["indexedAtSha"]
                                    or outcome.get("graphKey")!=key["graphKey"] or outcome.get("fromRepoSha")!=transfer_key["indexedAtSha"]
                                    or type(count) is not int or count<=0):
                                raise Refusal("BUILD_UNCONFIRMED","Installed engine transfer returned no exact proof.")
                            transfer_info={"requested":True,"reused":True,"reason":"verified_identical_inputs","transferredBytes":count}
                            summary=outcome
                        elif outcome=={"eligible":False,"reason":"different_verified_inputs"}:
                            if check_graph(root,dll,home,derived,key,candidate=False)["status"]!="NEEDS_BUILD":
                                raise Refusal("BUILD_UNCONFIRMED","Ineligible transfer occupied the target cache.")
                            transfer_info["reason"]="different_verified_inputs"
                        else:raise Refusal("BUILD_UNCONFIRMED","Installed engine transfer outcome unverified; no automatic retry.")
                    if prior is not None:
                        if prior_core(home, prior, derived)[1] != prior_stamp:
                            raise Refusal("PLAN_CHANGED", "Prior graph or proof changed before build; replan explicitly.")
                        # The engine validates prior compatibility and may
                        # cold-fallback. Do not verify an old graph against the
                        # current App snapshot or silently select a prior.
                        summary = run_engine(dll, root, "build", derived, reuse_core=prior)
                        if prior_core(home, prior, derived)[1] != prior_stamp:
                            raise Refusal("PLAN_CHANGED", "Prior graph or proof changed during build; no reuse result established.")
                    elif summary is None:
                        summary = run_engine(dll, root, "build", derived)
                    dll = trusted_engine(root, trusted)
                    if key_for(root, dll) != key:
                        raise Refusal("PLAN_CHANGED", "Inputs changed during index build; do not use that graph.")
                    result = check_graph(root, dll, home, derived, key, candidate=False)
                    if result["status"] != "READY":
                        raise Refusal("BUILD_UNCONFIRMED", "Index build did not yield an exact verified graph; no retry or deletion.")
                    result["reused"] = False
                    observed = incremental_metadata(summary)
                    if observed is not None:
                        result["incremental"] = observed
                    if transfer_info is not None:result["transferIdentical"]=transfer_info
        if snippet and result["status"] == "READY":
            result["mcpConfigSnippet"] = mcp_snippet(trusted, root, result["index"], key["worktreeId"])
            result["configSaved"] = False
        return {**identity, **result}
    except Refusal as exc:
        return {"status": exc.status, "reason": str(exc)}
    except (OSError, ValueError, UnicodeError, KeyError) as exc:
        return {"status": "UNKNOWN", "reason": "Could not establish a safe local Forge cache: " + type(exc).__name__}


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("action", choices=("status", "ensure"))
    parser.add_argument("--repo", required=True)
    parser.add_argument("--cache-home", help="existing owner-approved local cache directory")
    parser.add_argument("--candidate-index", help="explicit existing index.json inside the approved cache home")
    parser.add_argument("--reuse-core", help="ensure only: explicit prior index.json in the approved cache home; engine may cold-fallback")
    parser.add_argument("--mcp-snippet", action="store_true", help="print optional local config text, save nothing")
    opt = parser.parse_args(argv)
    result = manage(opt.repo, opt.cache_home, opt.candidate_index, ensure=opt.action == "ensure",
                    snippet=opt.mcp_snippet, reuse_core=opt.reuse_core)
    sys.stdout.buffer.write((compact(result) + "\n").encode("utf-8"))
    return 0 if result["status"] in {"READY", "NEEDS_BUILD"} else 2


if __name__ == "__main__":
    raise SystemExit(main())
