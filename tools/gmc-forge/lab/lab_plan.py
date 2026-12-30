"""Read-only plan for one reviewed, isolated, *future* WPF laboratory run.

This never opens SQL, parses a connection string, creates a run directory,
installs a runtime, restores a backup, builds, or starts an executable. The
explicit metadata sidecar is a review record, not a new provisioning format or
an authorization token. Its hashed existing evidence still needs review and a
fresh native identity/J0 check through the established runtime before execution.

Use: python -B lab_plan.py --repo ROOT --case ordinary-two-wpf
       --fixture EXTERNAL/forge-lab-manifest.json --run-dir EXTERNAL/forge-run-UUIDHEX
       --exe ROOT/tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.exe
See README.md for the strict metadata-only sidecar fields.
"""
from __future__ import annotations

import argparse
from datetime import datetime, timedelta, timezone
import hashlib
import json
import os
from pathlib import Path
import re
import socket
import stat
import subprocess
import sys
import uuid
from typing import Any, Sequence

CASE = "ordinary-two-wpf"
MODE = "--runtime-financial-root-series-concurrent-check"
SCHEMA = "gmc-forge.lab-plan.v1"
MANIFEST = "forge-lab-manifest.json"
RUNNER = Path("tests/GmcSmeta.App.Checks/RuntimeOrdinaryTwoWpfClientsChecks.cs")
EXECUTABLE = Path("tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.exe")
OLD_DATABASE = "GmcSmetaPilot_Test_Dot_PosPairPeerWpf_20261226"
OLD_GUID = "8023895e-e7d8-45a9-815c-b77081b836de"
OLD_DEPLOYMENT = "4f1642f69da34cb7817f76b8801569af"
OLD_EPOCH = "2c3ef3f8-d266-4c07-9c8c-6ffbe8fcc021"
MAX_METADATA = 64 * 1024
MAX_EVIDENCE = 16 * 1024 * 1024
MAX_BINARY = 256 * 1024 * 1024
FRESH_FOR = timedelta(minutes=15)
SHA256 = re.compile(r"[0-9a-f]{64}")
SHA1 = re.compile(r"[0-9a-f]{40}")
SAFE_DB = re.compile(r"GmcSmetaPilot_Test_Dot_[A-Za-z0-9_]{1,90}")
SAFE_FILE = re.compile(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,100}\.(?:json|log)")
RUN_NAME = re.compile(r"forge-run-[0-9a-f]{32}")


class Blocked(Exception):
    """Fixed reason codes only: never echo untrusted input or exception text."""


def need(condition: bool, code: str) -> None:
    if not condition:
        raise Blocked(code)


def fields(value: Any, keys: set[str], code: str) -> dict:
    need(type(value) is dict and set(value) == keys, code)
    return value


def _unique_pairs(pairs: list[tuple[str, Any]]) -> dict:
    result: dict = {}
    for key, value in pairs:
        need(key not in result, "DUPLICATE_METADATA_KEY")
        result[key] = value
    return result


def sha(value: Any, regex: re.Pattern, code: str) -> str:
    need(isinstance(value, str) and regex.fullmatch(value.lower()) is not None and int(value, 16) != 0, code)
    return value.lower()


def guid(value: Any, code: str) -> str:
    need(isinstance(value, str) and re.fullmatch(r"[0-9a-fA-F-]{36}", value) is not None, code)
    try:
        parsed = uuid.UUID(value)
    except ValueError:
        raise Blocked(code) from None
    need(parsed.int != 0 and value.lower() == str(parsed), code)
    return str(parsed)


def _is_within(child: Path, parent: Path) -> bool:
    return child == parent or parent in child.parents


def _no_reparse(path: Path, *, missing_leaf: bool = False) -> Path:
    # Reject relative/UNC, ADS, traversal, junctions and symlinks before opening.
    need(path.is_absolute() and ".." not in path.parts and not path.as_posix().startswith("//"), "UNSAFE_PATH")
    need(all(":" not in x for x in path.parts[1:]), "UNSAFE_PATH")
    for item in reversed((path, *path.parents)):
        try:
            st = item.lstat()
        except FileNotFoundError:
            if item == path and missing_leaf:
                continue
            raise Blocked("PATH_MISSING") from None
        attrs = getattr(st, "st_file_attributes", 0)
        need(not stat.S_ISLNK(st.st_mode) and not attrs & getattr(stat, "FILE_ATTRIBUTE_REPARSE_POINT", 0x400), "REPARSE_PATH")
    resolved = path.resolve(strict=not missing_leaf)
    need(resolved == path, "PATH_ALIAS")
    return resolved


def _file(path: Path, limit: int, code: str) -> Path:
    try:
        exact = _no_reparse(path)
    except Blocked as error:
        if str(error) == "PATH_MISSING":
            raise Blocked(code) from None
        raise
    need(exact.is_file() and 0 < exact.stat().st_size <= limit, code)
    return exact


def _stamp(st: os.stat_result) -> tuple:
    return st.st_dev, st.st_ino, st.st_size, st.st_mtime_ns


def _read_metadata(path: Path, limit: int, code: str) -> bytes:
    exact = _file(path, limit, code)
    before = exact.lstat()
    with exact.open("rb") as stream:
        need(_stamp(before) == _stamp(os.fstat(stream.fileno())), "FILE_CHANGED")
        data = stream.read(limit + 1)
    need(len(data) == before.st_size <= limit and _stamp(before) == _stamp(exact.lstat()), "FILE_CHANGED")
    return data


def _digest(path: Path, limit: int, code: str) -> str:
    exact = _file(path, limit, code)
    before = exact.lstat()
    h = hashlib.sha256()
    read = 0
    # Evidence is deliberately opaque, including the already approved target;
    # never decode, display or parse its connection fields.
    with exact.open("rb") as stream:
        need(_stamp(before) == _stamp(os.fstat(stream.fileno())), "FILE_CHANGED")
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            read += len(block)
            need(read <= limit, code)
            h.update(block)
    after = exact.lstat()
    need(read == before.st_size and _stamp(before) == _stamp(after), "FILE_CHANGED")
    return h.hexdigest()


def _git(repo: Path, *args: str) -> str:
    # Only non-mutating local git queries, no shell/remote/default repository.
    try:
        done = subprocess.run(["git", "--no-optional-locks", "-c", "core.fsmonitor=false",
                               "-c", f"safe.directory={repo.as_posix()}", "-C", str(repo), *args],
                              stdin=subprocess.DEVNULL, capture_output=True, text=True,
                              encoding="utf-8", errors="replace", timeout=15, check=False, shell=False)
    except (OSError, subprocess.SubprocessError):
        raise Blocked("GIT_UNAVAILABLE") from None
    need(done.returncode == 0, "GIT_UNAVAILABLE")
    return done.stdout.strip()


def _repo_pin(repo: Path, declared: str) -> None:
    need(repo.is_dir(), "REPO_MISSING")
    top = Path(_git(repo, "rev-parse", "--show-toplevel")).resolve()
    need(top == repo, "NOT_EXACT_REPO_ROOT")
    need(_git(repo, "rev-parse", "--verify", "HEAD").lower() == declared, "BUILD_SOURCE_SHA_MISMATCH")
    # Require exact tracked source state. Untracked Forge plans are irrelevant;
    # no attempt to infer which tracked edits might influence this build.
    need(not _git(repo, "status", "--porcelain", "--untracked-files=no", "--ignore-submodules=none"), "TRACKED_SOURCE_DIRTY")
    _git(repo, "ls-files", "--error-unmatch", "--", RUNNER.as_posix())


def _source_pin(repo: Path, actual: dict, expected_hash: str) -> None:
    source = repo / RUNNER
    content = _read_metadata(source, MAX_EVIDENCE, "RUNNER_SOURCE_MISSING")
    need(hashlib.sha256(content).hexdigest() == expected_hash, "RUNNER_SOURCE_SHA_MISMATCH")
    body = content.decode("utf-8-sig")
    # Verify the exact current ordinary branch literal positions, not comments,
    # alternate modes, a dynamic override, or a duplicate implementation. A
    # changed runner shape must be reviewed rather than accepted by guessing.
    checks = (
        rf'^\s*private const string Db="{re.escape(actual["database"])}";\s*$',
        rf'^\s*private static readonly Guid DbGuid=Guid\.Parse\("{re.escape(actual["databaseGuid"])}"\);\s*$',
        rf'^\s*var expectedDeployment=[^\r\n]+:"{re.escape(actual["deploymentId"])}";\s*$',
        rf'^\s*var expectedEpoch=[^\r\n]+:Guid\.Parse\("{re.escape(actual["epoch"])}"\);\s*$',
        r'^\s*private const long A=71128,B=71130,',
    )
    for expression in checks:
        need(len(re.findall(expression, body, re.MULTILINE)) == 1, "FRESH_REVIEWED_SOURCE_PIN_REQUIRED")


def _artifacts(root: Path, evidence: Any) -> None:
    records = fields(evidence, {"approvedTarget", "restore", "nativeJ0", "officialStatus", "build"}, "EVIDENCE_REQUIRED")
    seen: set[str] = set()
    for kind, raw in records.items():
        ref = fields(raw, {"file", "sha256"}, "EVIDENCE_REQUIRED")
        name = ref["file"]
        need(isinstance(name, str) and SAFE_FILE.fullmatch(name) is not None and ".." not in name, "EVIDENCE_PATH_UNSAFE")
        need(name.lower() not in seen and name != MANIFEST and not name.lower().endswith("attempt.json"), "EVIDENCE_FILE_REUSE")
        if kind == "approvedTarget":
            need(name == "approved-target.json", "APPROVED_TARGET_REQUIRED")
        seen.add(name.lower())
        expected = sha(ref["sha256"], SHA256, "EVIDENCE_SHA_REQUIRED")
        need(_digest(root / name, MAX_EVIDENCE, "EVIDENCE_FILE_MISSING") == expected, "EVIDENCE_SHA_MISMATCH")


def _freshness(root: Path, run: Path, identity: dict, native: dict) -> None:
    need(run.parent == root and RUN_NAME.fullmatch(run.name) is not None and
         uuid.UUID(hex=run.name.removeprefix("forge-run-")).int != 0, "RUN_DIR_OUTSIDE_FIXTURE")
    _no_reparse(run, missing_leaf=True)
    need(not run.exists(), "RUN_DIR_ALREADY_EXISTS")
    # Only fixture's direct entries, not other user folders. Restore/install
    # attempt logs are valid; WPF/lab attempt or terminal proof is consumed.
    for entry in root.iterdir():
        name = entry.name.lower()
        need(not name.startswith("forge-run-") and not (
            ("wpf" in name or "lab" in name or name.startswith("run-")) and "attempt" in name
        ) and name not in {"terminal-evidence.json", "wpf-return-confirmed.json"}, "ATTEMPT_ALREADY_EXISTS")
    # Check exact native role barrier directory used by the existing runner;
    # even a known empty directory is conservative evidence of possible use.
    barrier = Path.home() / "GMC_S01_Dot_20261225" / ("pospairPeerWpf-barriers-" + uuid.UUID(identity["databaseGuid"]).hex)
    need(not barrier.exists() and not barrier.is_symlink(), "NATIVE_ROLE_BARRIER_EXISTS")
    stamp = native["observedAtUtc"]
    need(isinstance(stamp, str) and re.fullmatch(r"\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ", stamp) is not None, "FRESH_J0_TIMESTAMP_REQUIRED")
    try:
        observed = datetime.strptime(stamp, "%Y-%m-%dT%H:%M:%SZ").replace(tzinfo=timezone.utc)
    except ValueError:
        raise Blocked("FRESH_J0_TIMESTAMP_REQUIRED") from None
    age = datetime.now(timezone.utc) - observed
    need(timedelta(0) <= age <= FRESH_FOR, "J0_PROOF_STALE")


def _validate(repo: Path, manifest: Path, run: Path, exe: Path, case: str) -> str:
    need(case == CASE, "UNKNOWN_CASE")
    repo = _no_reparse(repo)
    manifest = _file(manifest, MAX_METADATA, "MANIFEST_MISSING")
    need(manifest.name == MANIFEST, "METADATA_ONLY_MANIFEST_REQUIRED")
    root = manifest.parent
    need(root.parent != root and root != Path.home().resolve() and not _is_within(root, repo) and not _is_within(repo, root), "FIXTURE_MUST_BE_EXTERNAL")
    raw = json.loads(_read_metadata(manifest, MAX_METADATA, "MANIFEST_MISSING").decode("utf-8-sig"),
                     object_pairs_hook=_unique_pairs)
    top = fields(raw, {"schema", "case", "approval", "identity", "restore", "native", "build", "evidence"}, "MANIFEST_SCHEMA_REQUIRED")
    need(top["schema"] == SCHEMA and top["case"] == case, "MANIFEST_CASE_MISMATCH")
    approval = fields(top["approval"], {"reviewed", "freshDisposableCopy"}, "APPROVAL_REQUIRED")
    need(approval["reviewed"] is True and approval["freshDisposableCopy"] is True, "APPROVED_FRESH_COPY_REQUIRED")
    identity = fields(top["identity"], {"machine", "transport", "integratedWindows", "database", "databaseGuid", "deploymentId", "epoch", "documentId", "positions"}, "IDENTITY_REQUIRED")
    need(identity["machine"] == socket.gethostname() and identity["transport"] in ("localhost", "tcp:localhost,1433") and identity["integratedWindows"] is True, "LOCAL_WINDOWS_IDENTITY_REQUIRED")
    db = identity["database"]
    need(isinstance(db, str) and SAFE_DB.fullmatch(db) is not None and not any(word in db.lower() for word in ("cutover", "office", "prod", "production")), "TEST_DATABASE_REQUIRED")
    identity["databaseGuid"] = guid(identity["databaseGuid"], "DATABASE_GUID_REQUIRED")
    identity["epoch"] = guid(identity["epoch"], "EPOCH_REQUIRED")
    deployment = identity["deploymentId"]
    need(isinstance(deployment, str) and re.fullmatch(r"[0-9a-f]{32}", deployment) is not None and int(deployment, 16) != 0, "DEPLOYMENT_REQUIRED")
    need(db != OLD_DATABASE and identity["databaseGuid"] != OLD_GUID and deployment != OLD_DEPLOYMENT and identity["epoch"] != OLD_EPOCH, "HISTORICAL_FIXTURE_CONSUMED")
    need(type(identity["documentId"]) is int and identity["documentId"] == 30072 and type(identity["positions"]) is list and all(type(x) is int for x in identity["positions"]) and identity["positions"] == [71128, 71130], "EXACT_SCENARIO_POSITIONS_REQUIRED")
    restore = fields(top["restore"], {"newDatabase", "withReplace", "sourceBackupSha256", "headerOnly", "verifyOnlyWithChecksum"}, "RESTORE_PROOF_REQUIRED")
    need(restore["newDatabase"] is True and restore["withReplace"] is False and restore["headerOnly"] is True and restore["verifyOnlyWithChecksum"] is True, "FRESH_RESTORE_PROOF_REQUIRED")
    sha(restore["sourceBackupSha256"], SHA256, "BACKUP_SHA_REQUIRED")
    native = fields(top["native"], {"verifiedIdentity", "journalCount", "originalEqual", "runtimeReady", "rowCount", "observedAtUtc"}, "NATIVE_J0_PROOF_REQUIRED")
    need(native["verifiedIdentity"] is True and type(native["journalCount"]) is int and native["journalCount"] == 0 and native["originalEqual"] is True and native["runtimeReady"] is True and type(native["rowCount"]) is int and native["rowCount"] == 47, "NATIVE_J0_PROOF_REQUIRED")
    _freshness(root, run, identity, native)
    _artifacts(root, top["evidence"])
    build = fields(top["build"], {"repoSha", "apphostSha256", "managedSha256", "runnerSha256"}, "BUILD_PROOF_REQUIRED")
    commit = sha(build["repoSha"], SHA1, "BUILD_SOURCE_SHA_REQUIRED")
    _repo_pin(repo, commit)
    _source_pin(repo, identity, sha(build["runnerSha256"], SHA256, "RUNNER_SHA_REQUIRED"))
    need(exe == repo / EXECUTABLE, "EXECUTABLE_PATH_NOT_ALLOWLISTED")
    need(_digest(exe, MAX_BINARY, "APPHOST_MISSING") == sha(build["apphostSha256"], SHA256, "APPHOST_SHA_REQUIRED"), "APPHOST_SHA_MISMATCH")
    need(_digest(exe.with_suffix(".dll"), MAX_BINARY, "MANAGED_ASSEMBLY_MISSING") == sha(build["managedSha256"], SHA256, "MANAGED_SHA_REQUIRED"), "MANAGED_ASSEMBLY_SHA_MISMATCH")
    _repo_pin(repo, commit)
    return commit


def plan(repo: Path, manifest: Path, run_dir: Path, executable: Path, case: str) -> dict:
    out: dict[str, Any] = {"status": "BLOCKED", "executionAllowed": False, "accepted": False,
                           "nativeFreshnessLiveVerified": False, "sqlAccessed": False,
                           "wpfProcessesStarted": 0, "filesCreated": 0}
    try:
        source = _validate(repo, manifest, run_dir, executable, case)
    except Blocked as error:
        return {**out, "reason": str(error)}
    except (OSError, ValueError, UnicodeError, TypeError, RecursionError):
        return {**out, "reason": "INVALID_OR_UNREADABLE_METADATA"}
    return {**out, "status": "READY_FOR_REVIEW", "case": CASE, "mode": MODE, "repoSha": source,
            "roles": [{"role": "a", "process": "independent-WPF", "log": "role-a.log"},
                      {"role": "b", "process": "independent-WPF", "log": "role-b.log"}],
            "rowCount": 47, "perfAcceptance": False,
            "evidence": "HASHES_MATCH_METADATA_ONLY",
            "mustReview": ["approved-target identity and native J0 via existing SqlRuntimeInstallTarget.RequireIdentity",
                           "review existing restore, checksum, official runtime status and build provenance",
                           "new run-attempt marker atomically before either role; no reset or replay",
                           "existing isolated WPF launcher, fixed mode and explicit allowlisted process environment",
                           "both exit 0 plus distinct PASS WPF_PEER local_before_ACK=True peer_observed=True own_inverse=True native_restored=True applied=4",
                           "independent terminal J4 exactly two receipts per session, native pair restored"],
            "onUnknown": "HOLD_FIXTURE_AND_LOGS_NO_RETRY_OR_CLEANUP"}


class _SafeParser(argparse.ArgumentParser):
    def error(self, message: str) -> None:
        # argparse normally repeats raw unknown flags and values. The user may
        # mistakenly paste a connection string; never return it in plan output.
        raise Blocked("INVALID_CLI_ARGUMENTS")


def main(argv: Sequence[str] | None = None) -> int:
    parser = _SafeParser(description=__doc__)
    parser.add_argument("--repo", required=True, type=Path)
    parser.add_argument("--case", required=True)
    parser.add_argument("--fixture", required=True, type=Path)
    parser.add_argument("--run-dir", required=True, type=Path)
    parser.add_argument("--exe", required=True, type=Path)
    try:
        args = parser.parse_args(argv)
    except Blocked:
        print(json.dumps({"status": "BLOCKED", "executionAllowed": False,
                          "accepted": False, "reason": "INVALID_CLI_ARGUMENTS"}))
        return 2
    result = plan(args.repo, args.fixture, args.run_dir, args.exe, args.case)
    print(json.dumps(result, ensure_ascii=True, indent=2))
    return 0 if result["status"] == "READY_FOR_REVIEW" else 2


if __name__ == "__main__":
    raise SystemExit(main())
