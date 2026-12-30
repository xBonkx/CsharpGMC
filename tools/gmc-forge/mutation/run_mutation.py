"""One reviewed tooling-only mutation in disposable copies. Never changes the checkout."""
from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import time

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "affected"))
sys.path.insert(0, str(HERE.parent / "output"))
from affected import clean_checkout
from index_store import git
from compact_output import summarize_log

CASE = "FORGE-EXIT-01"
SOURCE = "tools/gmc-forge/output/compact_output.py"
TEST = "tools/gmc-forge/output/test_compact_output.py"
TEST_ID = "test_compact_output.CompactOutputTests.test_build_requires_terminal_counts_and_observed_exit"
ANCHOR = b"    elif exit_code is None:"
REPLACEMENT = b"    elif False:"
ORACLE_LINE = b'        self.assertEqual(compact.summarize_log("build", p).status, "UNKNOWN")'
SHA = re.compile(r"(?:[a-f0-9]{40}|[a-f0-9]{64})\Z")
MAX_BLOB = 512 * 1024
MAX_LOG = 64 * 1024
TIMEOUT = 45

# Fixed stdlib-only runner. A fresh interpreter for each phase prevents import-cache reuse.
# The original unittest is copied unchanged. Exact failure test/line/message must match;
# an arbitrary assertion, syntax/import error, skip or child timeout is not a detection.
RUNNER = r"""
import json, pathlib, sys, traceback, unittest
root = pathlib.Path(sys.argv[1]).resolve(strict=True)
line = int(sys.argv[2])
wanted = 'test_compact_output.CompactOutputTests.test_build_requires_terminal_counts_and_observed_exit'
sys.path.insert(0, str(root))
try:
    import compact_output
    import test_compact_output
    if pathlib.Path(compact_output.__file__).resolve() != root / 'compact_output.py' or pathlib.Path(test_compact_output.__file__).resolve() != root / 'test_compact_output.py':
        raise RuntimeError('wrong module location')
    class Result(unittest.TestResult):
        def __init__(self):
            super().__init__()
            self.oracle = False
        def addFailure(self, test, err):
            super().addFailure(test, err)
            message = str(err[1]).splitlines()
            frames = traceback.extract_tb(err[2])
            self.oracle = bool(test.id() == wanted and err[0] is AssertionError and message
                and message[0] == "'PASS' != 'UNKNOWN'"
                and any(pathlib.Path(f.filename).resolve() == root / 'test_compact_output.py'
                        and f.name == 'test_build_requires_terminal_counts_and_observed_exit'
                        and f.lineno == line for f in frames))
    suite = unittest.defaultTestLoader.loadTestsFromName(wanted)
    result = Result()
    suite.run(result)
    record = dict(testId=wanted, testsRun=result.testsRun, failures=len(result.failures),
        errors=len(result.errors), skipped=len(result.skipped), expectedFailures=len(result.expectedFailures),
        unexpectedSuccesses=len(result.unexpectedSuccesses), oracleMatched=result.oracle, harnessError=False)
    print('FORGE_MUTATION_RESULT ' + json.dumps(record, separators=(',', ':')))
    sys.exit(0 if result.wasSuccessful() else 1)
except Exception:
    print('FORGE_MUTATION_RESULT ' + json.dumps(dict(harnessError=True), separators=(',', ':')))
    sys.exit(2)
"""


def digest(data):
    return hashlib.sha256(data).hexdigest()


def exact_root(repo):
    raw = Path(repo)
    if not raw.is_absolute() or ".." in raw.parts or str(raw).startswith("\\\\"):
        raise ValueError("An absolute local checkout root is required.")
    root = raw.resolve(strict=True)
    if raw != root or not root.is_dir():
        raise ValueError("Use the exact nonsymlink checkout root.")
    if Path(git(root, "rev-parse", "--show-toplevel").strip()).resolve(strict=True) != root:
        raise ValueError("Use the exact checkout root, not a subdirectory.")
    return root


def worktree_bytes(root, rel):
    path = root / rel
    if path.resolve(strict=True) != path or not path.is_file() or path.stat().st_size > MAX_BLOB:
        raise ValueError("Pinned tooling file is missing, relocated or too large.")
    with path.open("rb") as stream:
        raw = stream.read(MAX_BLOB + 1)
    if len(raw) > MAX_BLOB:
        raise ValueError("Pinned tooling file exceeds byte limit.")
    return raw


def pinned_blob(root, head, rel):
    row = git(root, "ls-tree", "-z", head, "--", rel).rstrip("\0")
    if not row or "\0" in row:
        raise ValueError("Expected one pinned regular tooling file.")
    metadata, name = row.split("\t", 1)
    mode, kind, oid = metadata.split()
    if name != rel or mode not in {"100644", "100755"} or kind != "blob" or not SHA.fullmatch(oid):
        raise ValueError("Expected a regular tracked blob, not a link or external path.")
    size = int(git(root, "cat-file", "-s", oid).strip())
    if not 0 < size <= MAX_BLOB:
        raise ValueError("Pinned blob is outside size limit.")
    result = subprocess.run(["git", "--no-optional-locks", "-C", str(root), "cat-file", "blob", oid],
                            stdin=subprocess.DEVNULL, capture_output=True, timeout=20, check=False)
    if result.returncode or len(result.stdout) != size:
        raise ValueError("Cannot read the exact local pinned blob.")
    return result.stdout


def unique_line(data, anchor):
    matches = [i for i, line in enumerate(data.splitlines(), 1) if line == anchor]
    if len(matches) != 1 or data.count(anchor) != 1:
        raise ValueError("Reviewed exact mutation/oracle anchor missing or ambiguous.")
    return matches[0]


def classify(record, exit_code):
    if not isinstance(record, dict) or record.get("harnessError") is not False or record.get("testId") != TEST_ID:
        return "UNKNOWN"
    counts = ("testsRun", "failures", "errors", "skipped", "expectedFailures", "unexpectedSuccesses")
    if any(type(record.get(key)) is not int or record[key] < 0 for key in counts) or type(record.get("oracleMatched")) is not bool:
        return "UNKNOWN"
    if record["testsRun"] != 1 or any(record[key] for key in counts[2:]):
        return "UNKNOWN"
    if exit_code == 0 and record["failures"] == 0 and not record["oracleMatched"]:
        return "GREEN"
    if exit_code == 1 and record["failures"] == 1 and record["oracleMatched"]:
        return "EXPECTED_ASSERTION"
    return "UNKNOWN"


def run_phase(temp, name, line, *, timeout=TIMEOUT):
    log = temp / (name + ".log")
    start = time.monotonic()
    exit_code = None
    blocked = None
    try:
        with log.open("xb") as target:
            try:
                finished = subprocess.run([sys.executable, "-I", "-S", "-B", "-c", RUNNER, str(temp), str(line)],
                                          cwd=temp, stdin=subprocess.DEVNULL, stdout=target, stderr=subprocess.STDOUT,
                                          timeout=timeout, shell=False, check=False)
                exit_code = finished.returncode
            except subprocess.TimeoutExpired:
                blocked = "TIMEOUT"
            except OSError:
                blocked = "LAUNCH_ERROR"
    except OSError:
        return {"phase": name, "status": "UNKNOWN", "reason": "LOG_UNAVAILABLE", "exitCode": None}

    # Reuse the established compact summary for observed process status, not as the test oracle.
    try:
        summary = summarize_log("generic", log, exit_code=exit_code,
                                duration_seconds=time.monotonic() - start, root=temp)
    except (ValueError, OSError):
        return {"phase": name, "status": "UNKNOWN", "reason": "SUMMARY_UNAVAILABLE", "exitCode": exit_code}
    row = {"phase": name, "status": "UNKNOWN", "reason": blocked or "ORACLE_UNCONFIRMED", "exitCode": exit_code,
           "processSummary": summary.status, "processReason": summary.reason,
           "durationSeconds": round(time.monotonic() - start, 3)}
    if blocked or log.stat().st_size > MAX_LOG or summary.status != ("COMPLETED" if exit_code == 0 else "FAIL"):
        return row
    try:
        markers = [l[len(b"FORGE_MUTATION_RESULT "):] for l in log.read_bytes().splitlines()
                   if l.startswith(b"FORGE_MUTATION_RESULT ")]
        if len(markers) != 1:
            return row
        record = json.loads(markers[0])
        outcome = classify(record, exit_code)
        row["status"] = outcome
        if outcome != "UNKNOWN":
            row["reason"] = "ONE_TEST_GREEN" if outcome == "GREEN" else "EXACT_EXPECTED_ASSERTION"
        if isinstance(record, dict) and record.get("testId") == TEST_ID:
            row["testsRun"] = record.get("testsRun") if type(record.get("testsRun")) is int else None
    except (ValueError, UnicodeError, OSError):
        pass
    return row


def not_run(name):
    return {"phase": name, "status": "NOT_RUN", "reason": "PREREQUISITE_NOT_PROVEN", "exitCode": None}


def exercise(source, test, *, repo_root):
    mutation_line = unique_line(source, ANCHOR)
    oracle_line = unique_line(test, ORACLE_LINE)
    if test.count(b"    def test_build_requires_terminal_counts_and_observed_exit(self):") != 1:
        raise ValueError("Reviewed test selector is missing or ambiguous.")
    changed = source.replace(ANCHOR, REPLACEMENT, 1)
    if changed == source or changed.splitlines()[mutation_line - 1] != REPLACEMENT:
        raise ValueError("The reviewed replacement did not modify exactly the selected line.")
    rows = {name: not_run(name) for name in ("baseline", "mutant", "restored")}
    result = {"sourceSha256": digest(source), "testSha256": digest(test), "mutantSha256": digest(changed),
              "mutationLine": mutation_line, "oracleLine": oracle_line, "restoredBytes": False, "phases": rows}
    # This directory contains only two pinned tooling/test blobs and private phase logs.
    # It is never a checkout or product build directory, and cleanup targets only our own new temp directory.
    temp_base = Path(tempfile.gettempdir()).resolve(strict=True)
    if temp_base.is_relative_to(repo_root):
        raise ValueError("Mutation requires a temporary root outside the checkout.")
    with tempfile.TemporaryDirectory(prefix="gmc-forge-exit-mutation-", dir=temp_base) as name:
        temp = Path(name).resolve(strict=True)
        if temp.parent != temp_base or temp.is_relative_to(repo_root) or not temp.name.startswith("gmc-forge-exit-mutation-"):
            raise ValueError("Mutation requires a separate disposable directory.")
        tool_copy = temp / "compact_output.py"
        oracle = temp / "test_compact_output.py"
        tool_copy.write_bytes(source)
        oracle.write_bytes(test)
        baseline_clean = False
        mutant_clean = False
        restored_clean = False
        try:
            rows["baseline"] = run_phase(temp, "baseline", oracle_line)
            baseline_clean = (tool_copy.read_bytes() == source and oracle.read_bytes() == test)
            if baseline_clean and rows["baseline"]["status"] == "GREEN":
                tool_copy.write_bytes(changed)
                if tool_copy.read_bytes() != changed:
                    raise OSError("Disposable mutation did not persist.")
                rows["mutant"] = run_phase(temp, "mutant", oracle_line)
                mutant_clean = tool_copy.read_bytes() == changed and oracle.read_bytes() == test
        finally:
            # Always restore both copied blobs, even if the child timed out or an unexpected exception occurred.
            tool_copy.write_bytes(source)
            oracle.write_bytes(test)
            result["restoredBytes"] = tool_copy.read_bytes() == source and oracle.read_bytes() == test
        if baseline_clean and rows["baseline"]["status"] == "GREEN" and result["restoredBytes"]:
            try:
                rows["restored"] = run_phase(temp, "restored", oracle_line)
                restored_clean = tool_copy.read_bytes() == source and oracle.read_bytes() == test
            finally:
                # Restoration must remain byte-exact even if the restored test behaved unexpectedly.
                tool_copy.write_bytes(source)
                oracle.write_bytes(test)
                result["restoredBytes"] = tool_copy.read_bytes() == source and oracle.read_bytes() == test
        verified = (baseline_clean and mutant_clean and restored_clean and result["restoredBytes"] and
                    rows["baseline"]["status"] == rows["restored"]["status"] == "GREEN")
        result["outcome"] = ("DETECTED" if verified and rows["mutant"]["status"] == "EXPECTED_ASSERTION" else
                             "SURVIVED" if verified and rows["mutant"]["status"] == "GREEN" else "UNKNOWN")
    return result


def run_mutation(case, repo, sha):
    if case != CASE:
        raise ValueError("Unknown reviewed mutation case.")
    if not isinstance(sha, str) or not SHA.fullmatch(sha):
        raise ValueError("A full lowercase current local commit SHA is required.")
    os.environ["GIT_NO_LAZY_FETCH"] = "1"
    os.environ["GIT_TERMINAL_PROMPT"] = "0"
    root = exact_root(repo)
    if git(root, "rev-parse", "--verify", "HEAD").strip() != sha:
        raise ValueError("Current checkout HEAD does not match the explicitly requested SHA.")
    clean_checkout(root)
    originals = {rel: digest(worktree_bytes(root, rel)) for rel in (SOURCE, TEST)}
    source, test = pinned_blob(root, sha, SOURCE), pinned_blob(root, sha, TEST)
    result = exercise(source, test, repo_root=root)
    # No result can be DETECTED if the original checkout changed, even outside the fixture.
    clean_checkout(root)
    original_unchanged = (git(root, "rev-parse", "--verify", "HEAD").strip() == sha and
                          all(digest(worktree_bytes(root, rel)) == h for rel, h in originals.items()))
    if not original_unchanged:
        result["outcome"] = "UNKNOWN"
    return {"caseId": CASE, "repoSha": sha, "sourceFile": SOURCE, "testFile": TEST, "testId": TEST_ID,
            "scope": "disposable_tooling_only", "originalUnchanged": original_unchanged,
            **result, "currentProductPass": False, "releaseReady": False, "productMutationCoverage": "not_run",
            "limitations": "One reviewed tooling mutation only; no product, database, build or release verification."}


def main(argv=None):
    cli = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    cli.add_argument("case", choices=[CASE])
    cli.add_argument("--repo", required=True)
    cli.add_argument("--sha", required=True)
    opt = cli.parse_args(argv)
    sys.stdout.reconfigure(encoding="utf-8")
    try:
        result = run_mutation(opt.case, opt.repo, opt.sha)
        print(json.dumps(result, ensure_ascii=False, separators=(",", ":")))
        return {"DETECTED": 0, "SURVIVED": 1, "UNKNOWN": 2}[result["outcome"]]
    except (ValueError, OSError, subprocess.SubprocessError):
        print(json.dumps({"caseId": CASE, "outcome": "BLOCKED", "reason": "Pinned prerequisites or isolated execution not proven.",
                          "currentProductPass": False, "releaseReady": False}, separators=(",", ":")))
        return 2


if __name__ == "__main__":
    raise SystemExit(main())
