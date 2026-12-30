"""Bounded offline summary of existing opted-in StartupTrace.LiveInput CSV files.

No launch, SQL, implicit discovery or raw records in output. Only measured
phases and provable same-session endpoints are reported; peer latency unknown.
"""
from __future__ import annotations

import argparse
import csv
import json
import math
from collections import Counter, defaultdict
from pathlib import Path
import re
import statistics
import sys

HEADER = "Utc,Session,SourceCommit,Sequence,Operation,Phase,MonotonicTicks,Frequency,DurationMs,DroppedBefore".split(",")
MAX_FILES, MAX_ROWS, MAX_BYTES = 16, 262144, 64 * 1024 * 1024
MAX_LINE = 1024
SHA = re.compile(r"[0-9a-f]{40}")
SESSION = re.compile(r"[0-9a-f]{32}")
NAME = re.compile(r"[a-zA-Z0-9_]{1,180}")
GRIDS = ("EstimateGrid", "MaterialsGrid", "SummaryGrid", "TotalsGrid", "ActGrid")
UI_MARKERS = ("enter", "editor_ready", "next_input", "waiting_key_handled")
UI_TIMINGS = ("cell_commit_total", "typing_total", "typing_native_begin", "typing_content_owner",
              "typing_find_editor", "typing_focus", "typing_focus_already", "typing_select",
              "typing_forward", "typing_insert", "prepare_focus_total", "prepare_focus_attempt",
              "prepare_focus_retry", "prepare_find_editor", "prepare_focus", "prepare_focus_already")
TIMINGS = {f"ui_input_{grid}_{phase}" for grid in GRIDS for phase in UI_TIMINGS}
TIMINGS |= {"s01_queue_" + phase for phase in ("dispatch", "policy", "reservation_wait", "execute",
                                              "execute_retry", "observe")}
TIMINGS |= {"s01_sql_" + phase for phase in ("prepare_scope", "execute_prepared", "adapter_validate",
    "adapter_apply_and_terminal", "adapter_apply", "adapter_verify_terminal", "reconcile",
    "transaction", "client_admission", "open", "begin_transaction", "lock_admission_lookup",
    "work", "commit", "rollback", "cleanup")}
RECEIPTS = ("s01_queue_receipt_confirmed", "s01_queue_receipt_unknown", "s01_queue_receipt_refused")
ADMITTED, DEQUEUED, NOT_DISPATCHED = "s01_queue_admitted", "s01_queue_dequeued", "s01_queue_not_dispatched"
TERMINALS = (*RECEIPTS, NOT_DISPATCHED)
MARKERS = set(TERMINALS) | {ADMITTED, DEQUEUED}
OUTCOMES = ("observedConfirmed", "observedUnknown", "observedRefused", "observedNotDispatched",
            "missingTerminal", "incomplete", "ambiguous", "reversed", "withoutQueueMarkers")
MARKERS |= {f"ui_input_{grid}_{phase}" for grid in GRIDS for phase in UI_MARKERS}
ENTER = {f"ui_input_{grid}_enter" for grid in GRIDS}
# "editor_ready" belongs to a gesture, but is not proof of next independent input
# or rendered paint. Neither metric is derived here.
ENDPOINTS = {
    "queue_wait": ({"s01_queue_admitted"}, {"s01_queue_dequeued"}),
    "dequeue_to_receipt_confirmed": ({"s01_queue_dequeued"}, {RECEIPTS[0]}),
    "enter_to_receipt_confirmed": (ENTER, {RECEIPTS[0]}),
}


class InvalidTrace(ValueError):
    pass


def require(condition, reason):
    if not condition:
        raise InvalidTrace(reason)


def number(value, lower=0):
    require(re.fullmatch(r"[0-9]{1,19}", value) is not None, "INVALID_NUMERIC_FIELD")
    n = int(value)
    require(lower <= n <= 2**63 - 1, "INVALID_NUMERIC_FIELD")
    return n


def shape(path):
    stat = path.stat()
    require(path.is_file() and 0 < stat.st_size <= MAX_BYTES, "INVALID_TRACE_FILE")
    return stat.st_size, stat.st_mtime_ns, stat.st_ino


def collect(files, expected_sha):
    require(isinstance(expected_sha, str) and SHA.fullmatch(expected_sha), "EXPECTED_SHA_REQUIRED")
    require(1 <= len(files) <= MAX_FILES, "TRACE_FILE_LIMIT")
    sessions = {}
    seen_paths, total_bytes, total_rows, ignored, uncorrelated = set(), 0, 0, 0, 0
    for filename in files:
        path = Path(filename).resolve(strict=True)
        require(path not in seen_paths, "DUPLICATE_TRACE_FILE")
        seen_paths.add(path)
        initial = shape(path)
        total_bytes += initial[0]
        require(total_bytes <= MAX_BYTES, "TRACE_BYTE_LIMIT")
        with path.open("rb") as stream:
            first = stream.readline(MAX_LINE + 1)
            require(len(first) <= MAX_LINE and first.endswith(b"\n"), "INVALID_HEADER")
            require(next(csv.reader([first.decode("utf-8-sig").strip()], strict=True)) == HEADER, "INVALID_HEADER")
            while raw := stream.readline(MAX_LINE + 1):
                require(len(raw) <= MAX_LINE and raw.endswith(b"\n"), "TRUNCATED_OR_OVERSIZED_ROW")
                row = next(csv.reader([raw.decode("utf-8").rstrip("\r\n")], strict=True))
                require(len(row) == len(HEADER), "INVALID_ROW")
                _, session, sha, seq, op, phase, ticks, freq, duration, dropped = row
                require(SESSION.fullmatch(session) and sha == expected_sha, "SESSION_OR_SHA_MISMATCH")
                require(NAME.fullmatch(phase), "INVALID_PHASE")
                seq, op, ticks, freq, dropped = number(seq, 1), number(op), number(ticks), number(freq, 1), number(dropped)
                require(re.fullmatch(r"[0-9]{1,16}(?:\.[0-9]{1,9})?", duration) is not None,
                        "INVALID_DURATION")
                duration = float(duration)
                require(math.isfinite(duration), "INVALID_DURATION")
                total_rows += 1
                require(total_rows <= MAX_ROWS, "TRACE_ROW_LIMIT")
                s = sessions.setdefault(session, {"freq": set(), "seq": set(), "dupes": 0, "dropped": 0,
                                                  "ops": defaultdict(list), "uncorrelated": 0})
                s["freq"].add(freq)
                s["dupes"] += seq in s["seq"]
                s["seq"].add(seq)
                s["dropped"] += dropped
                if phase not in TIMINGS and phase not in MARKERS:
                    ignored += 1
                if not op:
                    uncorrelated += 1
                elif phase in TIMINGS or phase in MARKERS:
                    s["ops"][op].append((phase, ticks, duration))
        require(shape(path) == initial, "TRACE_CHANGED_DURING_READ")
    require(total_rows > 0, "NO_TRACE_ROWS")
    return sessions, total_rows, ignored, uncorrelated


def stats(values):
    if not values:
        return {"n": 0, "p50_ms": None, "p95_ms": None, "max_ms": None}
    values.sort()
    return {"n": len(values), "p50_ms": round(statistics.median(values), 3),
            "p95_ms": round(values[math.ceil(.95 * len(values)) - 1], 3),
            "max_ms": round(values[-1], 3)}


def queue_outcome(found):
    """Classify one same-session gesture only with a unique, ordered queue path.

    A gesture may contain several queue entries: repeated admission/dequeue or
    terminal markers are ambiguous, not several proved operations.
    """
    admitted=found[ADMITTED]
    dequeued=found[DEQUEUED]
    terminal=[(phase,tick) for phase in TERMINALS for tick in found[phase]]
    if not admitted and not dequeued and not terminal:
        return "withoutQueueMarkers"
    if len(admitted)>1 or len(dequeued)>1 or len(terminal)>1:
        return "ambiguous"
    if not admitted:
        return "incomplete"
    if dequeued and dequeued[0]<admitted[0]:
        return "reversed"
    if not terminal:
        return "missingTerminal"
    phase,tick=terminal[0]
    if phase==NOT_DISPATCHED:
        if dequeued:
            return "ambiguous"
        return "reversed" if tick<admitted[0] else "observedNotDispatched"
    if not dequeued:
        return "incomplete"
    if tick<dequeued[0]:
        return "reversed"
    return {RECEIPTS[0]:"observedConfirmed", RECEIPTS[1]:"observedUnknown", RECEIPTS[2]:"observedRefused"}[phase]


def summarize(files, expected_sha):
    sessions, rows, ignored, uncorrelated = collect(files, expected_sha)
    issues = Counter()
    timings, endpoints = defaultdict(list), defaultdict(list)
    endpoint_issues = {k: Counter() for k in ENDPOINTS}
    receipt_counts = Counter()
    outcomes = Counter()
    ops_total = 0
    for s in sessions.values():
        missing_sequence = max(s["seq"]) - len(s["seq"])
        issues["sequence_missing_or_rotation"] += missing_sequence
        issues["sequence_duplicate"] += s["dupes"]
        issues["dropped_before"] += s["dropped"]
        issues["frequency_mismatch_sessions"] += len(s["freq"]) != 1
        ops_total += len(s["ops"])
        if missing_sequence or s["dupes"] or s["dropped"] or len(s["freq"]) != 1:
            # Exclude all samples in an untrustworthy session. A gap may hide
            # competing endpoints and no interval in it can be proved unique.
            issues["excluded_sessions"] += 1
            issues["excluded_operations"] += len(s["ops"])
            continue
        freq = next(iter(s["freq"]))
        for records in s["ops"].values():
            found = defaultdict(list)
            for phase, ticks, duration in records:
                found[phase].append(ticks)
                if phase in TIMINGS:
                    timings[phase].append(duration)
                if phase in RECEIPTS:
                    receipt_counts[phase] += 1
            outcomes[queue_outcome(found)] += 1
            ambiguous_terminal = sum(len(found[p]) for p in TERMINALS)>1
            ambiguous_queue_path = len(found[ADMITTED])>1 or len(found[DEQUEUED])>1
            for label, (start, end) in ENDPOINTS.items():
                a = [tick for p in start for tick in found[p]]
                b = [tick for p in end for tick in found[p]]
                if not a and not b:
                    continue
                if len(a) > 1 or len(b) > 1 or (RECEIPTS[0] in end and ambiguous_terminal):
                    endpoint_issues[label]["duplicate_or_conflicting"] += 1
                elif len(a) != 1 or len(b) != 1:
                    endpoint_issues[label]["missing"] += 1
                elif b[0] < a[0]:
                    endpoint_issues[label]["reversed"] += 1
                elif RECEIPTS[0] in end and ambiguous_queue_path:
                    endpoint_issues[label]["duplicate_or_conflicting"] += 1
                else:
                    endpoints[label].append((b[0] - a[0]) * 1000 / freq)
    partial = bool(any(issues.values()) or any(any(v.values()) for v in endpoint_issues.values()) or
                   any(outcomes[k] for k in ("missingTerminal","incomplete","ambiguous","reversed")))
    has_metrics = any(timings.values()) or any(endpoints.values())
    return {
        "status": "PARTIAL" if partial or not has_metrics else "OBSERVED_ONLY",
        "sourceCommit": expected_sha, "sessions": len(sessions), "rows": rows,
        "correlatableOperations": ops_total, "unknownPhaseRowsIgnored": ignored,
        "operationZeroRowsExcluded": uncorrelated, "traceIssues": dict(issues),
        "phaseDurations": {phase: stats(v) for phase, v in sorted(timings.items())},
        "intervals": {name: dict(stats(endpoints[name]), issues=dict(endpoint_issues[name])) for name in ENDPOINTS},
        "receiptMarkers": {p: receipt_counts[p] for p in RECEIPTS},
        "queueOperationOutcomes": {"counts":{k:outcomes[k] for k in OUTCOMES},
            "trustedOperations":sum(outcomes.values()),
            "excludedOperations":ops_total-sum(outcomes.values()),
            "boundary":"Unique ordered admitted/dequeued/terminal markers in one intact session; not native receipt readback. Raw marker counts are not operation counts."},
        "peerLatency": {"status": "UNKNOWN", "reason": "NO_SHARED_CROSS_SESSION_OPERATION_ID"},
        "paintLatency": {"status": "UNKNOWN", "reason": "COMMIT_MARKER_NOT_PAINT"},
        "nextIndependentEditorLatency": {"status": "UNKNOWN", "reason": "NO_UNAMBIGUOUS_NEXT_GESTURE_ENDPOINT"},
        "sqlRequestsPerOperation": {"status": "UNKNOWN", "reason": "NO_OPERATION_TO_SQL_REQUEST_LINK"},
        "scope": "Observed bounded trace only; no acceptance or terminal-capture guarantee. SQL/queue phases overlap; never sum."
    }


def observed_log(path, exit_code):
    # Reuse the established parser. Do not copy its path or diagnostics into
    # perf output (a full path or compiler text may contain private data).
    sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "output"))
    from compact_output import summarize_log
    result = summarize_log("generic", path, exit_code=exit_code, max_errors=0)
    return {k: getattr(result, k) for k in ("status", "exit_code", "log_lines", "log_bytes", "duration_seconds")}


class Parser(argparse.ArgumentParser):
    def error(self, message):
        raise InvalidTrace("INVALID_CLI_ARGUMENTS")


def main(argv=None):
    cli = Parser(description=__doc__, allow_abbrev=False)
    cli.add_argument("--trace", action="append", help="exact existing CSV part, repeat for rotation")
    cli.add_argument("--expected-sha", required=True)
    cli.add_argument("--log", help="optional observed runner log")
    cli.add_argument("--physical-log", help="explicit strict physical-input runner log")
    cli.add_argument("--physical-proof", help="optional separate reviewed run identity assertion")
    cli.add_argument("--physical-mode", choices=("strict","chaos-27001"), default="strict")
    cli.add_argument("--exit-code", type=int, help="optional explicit observed runner exit code")
    try:
        args = cli.parse_args(argv)
        require(args.trace or args.physical_log, "TRACE_OR_PHYSICAL_LOG_REQUIRED")
        require(args.log is not None or args.physical_log is not None or args.exit_code is None, "EXIT_CODE_WITHOUT_LOG")
        require(args.physical_log is not None or args.physical_proof is None, "PHYSICAL_PROOF_WITHOUT_LOG")
        require(args.physical_log is not None or args.physical_mode=="strict", "PHYSICAL_MODE_WITHOUT_LOG")
        require(args.log is None or args.physical_log is None, "AMBIGUOUS_RUN_EXIT_CODE")
        require(SHA.fullmatch(args.expected_sha), "EXPECTED_SHA_REQUIRED")
        result = summarize(args.trace, args.expected_sha) if args.trace else {
            "status":"UNKNOWN", "sourceCommit":args.expected_sha, "traceStatus":"NOT_REQUESTED",
            "nextIndependentEditorLatency":{"status":"UNKNOWN","reason":"NO_TRACE_REQUESTED"},
            "peerLatency":{"status":"UNKNOWN","reason":"NO_TRACE_REQUESTED"},
            "paintLatency":{"status":"UNKNOWN","reason":"NO_TRACE_REQUESTED"},
            "sqlRequestsPerOperation":{"status":"UNKNOWN","reason":"NO_TRACE_REQUESTED"},
        }
        if args.log is not None:
            result["observedRun"] = observed_log(args.log, args.exit_code)
        if args.physical_log is not None:
            from physical_input import summarize_physical
            result["physicalInput"] = summarize_physical(args.physical_log,args.expected_sha,args.exit_code,args.physical_proof,args.physical_mode)
            if not args.trace:
                result["status"]=result["physicalInput"]["status"]
        print(json.dumps(result, ensure_ascii=True, separators=(",", ":"), allow_nan=False))
        return 2 if (result["status"] in ("PARTIAL","UNKNOWN","FAIL")
                     or result.get("observedRun", {}).get("status") == "FAIL"
                     or args.physical_log and result["physicalInput"]["status"] != "OBSERVED_ONLY") else 0
    except InvalidTrace as exc:
        print(json.dumps({"status": "UNKNOWN", "reason": str(exc)}))
        return 2
    except (OSError, ValueError, UnicodeError, csv.Error):
        print(json.dumps({"status": "UNKNOWN", "reason": "UNREADABLE_OR_INVALID_EVIDENCE"}))
        return 2


if __name__ == "__main__":
    raise SystemExit(main())
