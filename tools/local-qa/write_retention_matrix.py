"""Convert verified Pilot write or WPF retention evidence to the offline matrix.

Usage: python write_retention_matrix.py write|readback|batch-write|batch-readback|paste-write|paste-readback|rollback|rollback-readback|lost-ack-simulation|lost-ack-readback|cancel-read|cancel-readback|retention SOURCE CONTEXT OUTPUT
CONTEXT is a JSON object with the existing matrix comparison keys (dataset, machine,
SQL version, etc.). OUTPUT must be a new directory directly under the manifest
directory. No SQL or GUI is invoked.
"""
import argparse
import csv
import json
import math
from pathlib import Path
import re
import sys

import performance_matrix as matrix
from retention_evidence_counts import validate_counts, validate_resource_deltas
from retention_heap_evidence import validate_heap_attribution
from write_evidence_integrity import validate_report_integrity


def require(condition, message):
    if not condition:
        raise ValueError(message)


def integer(value):
    require(type(value) is int and value >= 0, "invalid integer")
    return value


def interval(start, finish, frequency):
    require(integer(finish) >= integer(start) and integer(frequency) > 0, "invalid clock")
    return (finish - start) * 1000 / frequency


def same_time(reported, actual):
    require(type(reported) in (int, float) and math.isfinite(reported) and
            math.isclose(reported, actual, rel_tol=1e-12, abs_tol=1e-9), "elapsed mismatch")


def identity(header, sha_key):
    require(integer(header["raw_timing_version"]) == 1 and integer(header["stopwatch_frequency"]) > 0,
            "unsupported timing format")
    require(isinstance(header[sha_key], str) and matrix.SHA.fullmatch(header[sha_key]) and
            isinstance(header["run_id"], str) and re.fullmatch(r"[A-Za-z0-9_.-]{1,80}", header["run_id"]),
            "missing identity")
    return header[sha_key], header["run_id"], header["stopwatch_frequency"]


WRITE_SCENARIOS = {
    "write": ("public_save_cell", "public-save-cell-latencies", 1, False),
    "readback": ("public_save_cell", "public-save-cell-latencies", 1, True),
    "batch-write": ("public_set_work_price_batch", "batch-120-work-prices-public-api", 120, False),
    "batch-readback": ("public_set_work_price_batch", "batch-120-work-prices-public-api", 120, True),
    "paste-write": ("public_numeric_paste_2500", "2500-atomic-numeric-paste-and-rollback", 2500, False),
    "paste-readback": ("public_numeric_paste_2500", "2500-atomic-numeric-paste-and-rollback", 2500, True),
    "rollback": ("public_save_cell_rollback", "mid-transaction-fault-rollback", 1, False),
    "rollback-readback": ("public_save_cell_rollback", "mid-transaction-fault-rollback", 1, True),
    "lost-ack-simulation": ("public_save_cell_lost_ack_simulation", "unknown-commit-ack-reconciliation-simulation", 1, False),
    "lost-ack-readback": ("public_save_cell_lost_ack_simulation", "unknown-commit-ack-reconciliation-simulation", 1, True),
    "cancel-read": ("blocked_revision_cancel", "cancel-blocked-sql-revision-and-reopen", 1, False),
    "cancel-readback": ("blocked_revision_cancel", "cancel-blocked-sql-revision-and-reopen", 1, True),
}


def validated_write_rows(report, operation, case, affected_rows, readback_mode, frequency):
    cases = [s for s in report["scenarios"] if s["Scenario"] == case]
    require(len(cases) == 1 and cases[0]["Status"] == "PASS", "write scenario not passed")
    rows = [row for row in report["write_evidence"] if row["Operation"] == operation]
    require(len(rows) == 31, "need 30 writes and warmup")
    result = []
    previous = 0
    phase, error, ack = {
        "public_save_cell_rollback": ("rolled_back", "SqlException:51031", False),
        "public_save_cell_lost_ack_simulation": ("reconciled_simulation", "", False),
        "blocked_revision_cancel": ("cancelled_read", "", False),
    }.get(operation, ("complete", "", True))
    for i, row in enumerate(rows):
        status = "WARMUP" if i == 0 else "OK"
        require(integer(row["Iteration"]) == i and integer(row["Rows"]) == affected_rows and
                row["Status"] == status and row["Phase"] == phase and row["ErrorType"] == error and
                row["CommitAcknowledged"] is ack and row["ReadbackVerified"] is True,
                "incomplete or unverified write")
        start, end = row["StartedTimestamp"], row["FinishedTimestamp"]
        rs, rf = row["ReadbackStartedTimestamp"], row["ReadbackFinishedTimestamp"]
        require(previous <= start <= end <= rs <= rf, "overlapping write/readback intervals")
        elapsed = interval(start, end, frequency)
        same_time(row["ElapsedMs"], elapsed)
        readback = interval(rs, rf, frequency)
        result.append(dict(iteration=i, status=status, elapsed_ms=readback if readback_mode else elapsed))
        previous = rf
    return result


def writes(source, mode):
    operation, _, _, readback_mode = WRITE_SCENARIOS[mode]
    report = json.loads(source)
    sha, run_id, frequency = identity(report, "git_sha")
    require(integer(report["fail"]) == 0 and
            report["fixture_kind"] == "synthetic partial schema v28, not production migration",
            "failed or non-owned fixture report")
    definitions = {op: (case, rows) for op, case, rows, _ in WRITE_SCENARIOS.values()}
    present = {row["Operation"] for row in report["write_evidence"]}
    require(present <= definitions.keys(), "unknown write operation")
    # Validate all emitted groups, not just the selected mode. A passing
    # scenario cannot omit its raw evidence, and a malformed sibling group
    # cannot be hidden by choosing a different mode.
    passed = {s["Scenario"] for s in report["scenarios"] if s["Status"] == "PASS"}
    version = integer(report.get("write_evidence_contract_version", 1))
    require(version in (1, 2), "unsupported write evidence contract")
    validate_report_integrity(report, version)
    expected = {op for op, (case, _) in definitions.items() if case in passed}
    # Old reports ran the paste correctness case without timing samples.
    # Require the group for modern reports; never allow selecting an absent group.
    if version == 1 and "public_numeric_paste_2500" not in present:
        expected.discard("public_numeric_paste_2500")
    require(present == expected,
            "write scenario/evidence coverage mismatch")
    require(operation in present, "selected write evidence missing")
    result = None
    for op in sorted(present):
        case, affected_rows = definitions[op]
        rows = validated_write_rows(report, op, case, affected_rows,
                                    op == operation and readback_mode, frequency)
        if op == operation:
            result = rows
    return sha, run_id, result, "PASS", 1, ["elapsed_ms"]


def retention(source):
    records = [json.loads(line) for line in source.splitlines() if line.strip()]
    require(len(records) >= 3, "missing retention records")
    head, tail = records[0], records[-1]
    sha, run_id, frequency = identity(head, "sha")
    require(head["scenario"] == "workspace-retention" and integer(head["plannedCycles"]) == 60 and
            tail["status"] == "MEASURED" and tail["revisionStable"] is True and
            integer(tail["completedCycles"]) == 60 and integer(tail["rapidSwitchesVerified"]) == 12 and
            integer(tail["distinctDocuments"]) >= 4 and integer(tail["evicted"]) > 0 and
            integer(tail["evictedStillAlive"]) <= tail["evicted"] <= integer(tail["observedViews"]),
            "incomplete retention run")
    phases = [(0, "baseline")]
    for i in range(1, 61):
        if i % 5 == 0:
            phases.append((i, "superseded_open"))
        phases.append((i, "closed"))
    phases.append((60, "post_gc_probe"))
    require(len(records) == len(phases) + 2 and all(r["run_id"] == run_id for r in records),
            "missing, extra or mixed retention samples")
    result = []
    previous = last_closed = None
    for (cycle, phase), row in zip(phases, records[1:-1]):
        require(integer(row["cycle"]) == cycle and row["phase"] == phase and
                integer(row["stopwatchFrequency"]) == frequency,
                "unexpected retention phase")
        start, end = row["startedTimestamp"], row["finishedTimestamp"]
        require(previous is None or start == previous, "noncontiguous retention clock")
        same_time(row["elapsedMs"], interval(start, end, frequency))
        memory = row["memory"]
        require(integer(memory["MonotonicTicks"]) == end and integer(memory["Frequency"]) == frequency and
                row["settled"] is True and row["overBudget"] is False, "unsettled cache or clock mismatch")
        values = {key: integer(memory[field]) for key, field in
                  (("private_bytes", "PrivateBytes"), ("working_set_bytes", "WorkingSetBytes"),
                   ("managed_bytes", "ManagedLiveBytes"))}
        if phase in ("baseline", "closed"):
            # Baseline is not a timed warmup. Include the whole superseded-open cycle in elapsed time.
            result.append(dict(iteration=cycle, status="WARMUP" if cycle == 0 else "OK",
                               elapsed_ms="" if last_closed is None else interval(last_closed, end, frequency),
                               **values))
            last_closed = end
        previous = end
    validate_counts(records)
    validate_resource_deltas(records)
    retention_endpoint_summary(records)
    validate_heap_attribution(records)
    # Post-GC counters are evidence, not retained byte attribution or a leak-free verdict.
    return sha, run_id, result, "UNVERIFIED", tail["distinctDocuments"], [
        "elapsed_ms", "private_bytes", "working_set_bytes", "managed_bytes", "retained_bytes"]


def retention_endpoint_summary(records):
    head, tail = records[0], records[-1]
    fields = ("baselineManagedBytes", "postGcManagedBytes", "managedHeapDeltaBytes",
              "managedHeapDeltaScope", "controlledOrdering")
    if not any(key in tail for key in fields):
        return None
    require(all(key in tail for key in fields), "partial endpoint evidence")
    baseline = integer(tail["baselineManagedBytes"])
    post = integer(tail["postGcManagedBytes"])
    delta = tail["managedHeapDeltaBytes"]
    controlled = tail["controlledOrdering"]
    require(type(delta) is int and delta == post - baseline and
            baseline == records[1]["memory"]["ManagedLiveBytes"] and
            post == records[-2]["memory"]["ManagedLiveBytes"] and
            tail["managedHeapDeltaScope"] == "process-wide-full-gc-endpoints" and
            type(controlled) is bool and
            head["scope"] == ("read-only WPF navigation; controlled late-result preflight before baseline"
                              if controlled else "read-only WPF navigation; no controlled response ordering"),
            "invalid endpoint evidence")
    return {"baseline_managed_bytes": baseline, "post_gc_managed_bytes": post,
            "managed_heap_delta_bytes": delta, "scope": tail["managedHeapDeltaScope"],
            "controlled_ordering": controlled, "evicted_still_alive": tail["evictedStillAlive"]}


def convert(mode, source_path, context_path, output):
    require(mode in (*WRITE_SCENARIOS, "retention"), "unknown mode")
    raw = source_path.read_bytes()
    source = raw.decode("utf-8-sig")
    sha, run_id, rows, correctness, contracts, metrics = (
        retention(source) if mode == "retention" else writes(source, mode))
    context = json.loads(context_path.read_text(encoding="utf-8-sig"))
    scenario = {"write": "public_save_cell", "readback": "public_save_cell_readback",
                "batch-write": "public_set_work_price_batch", "batch-readback": "public_set_work_price_batch_readback",
                "paste-write": "public_numeric_paste_2500", "paste-readback": "public_numeric_paste_2500_readback",
                "rollback": "public_save_cell_rollback", "rollback-readback": "public_save_cell_rollback_readback",
                "lost-ack-simulation": "public_save_cell_lost_ack_simulation",
                "lost-ack-readback": "public_save_cell_lost_ack_simulation_readback",
                "cancel-read": "blocked_revision_cancel", "cancel-readback": "blocked_revision_cancel_readback",
                "retention": "workspace_retention"}[mode]
    require(context["client"] == "CSharp" and context["scenario"] == scenario and
            integer(context["contracts"]) == contracts and
            (integer(context["rows"]) >= 0 if mode == "retention" else
             integer(context["rows"]) == WRITE_SCENARIOS[mode][2]),
            "context scope mismatch")
    meta = {k: context[k] for k in matrix.KEYS}
    meta.update(sha=sha, run_id=run_id + "-" + mode, runs=len(rows) - 1,
                raw=(Path(output.name) / "samples.csv").as_posix(), required_metrics=metrics,
                correctness=correctness, correctness_evidence=(Path(output.name) / "source.json").as_posix(),
                source_evidence=(Path(output.name) / "source.json").as_posix(),
                scope_note="Context labels supplied by operator; source proof retained.")
    if mode == "retention":
        records = [json.loads(line) for line in source.splitlines() if line.strip()]
        endpoint = retention_endpoint_summary(records)
        attribution = validate_heap_attribution(records)
        if attribution is not None:
            meta["retention_heap_attribution"] = attribution
        if endpoint is not None:
            # Keep endpoint evidence distinct from the per-cycle retained_bytes metric.
            meta["retention_endpoint_summary"] = endpoint
            require(context["cache"] == ("retention-controlled" if endpoint["controlled_ordering"]
                                         else "retention-normal"), "retention ordering mismatch")
    # Never overwrite or merge into an existing run. Validate using the same matrix reader.
    output.mkdir()
    try:
        (output / "source.json").write_bytes(raw)
        with (output / "samples.csv").open("x", newline="", encoding="utf-8") as f:
            writer = csv.DictWriter(f, fieldnames=["iteration", "status", *matrix.METRICS])
            writer.writeheader()
            writer.writerows(rows)
        (output / "metadata.json").write_text(json.dumps(meta, indent=2), encoding="utf-8")
        matrix.load_run(output.parent.resolve(), (Path(output.name) / "metadata.json").as_posix())
    except Exception:
        for name in ("metadata.json", "samples.csv", "source.json"):
            (output / name).unlink(missing_ok=True)
        output.rmdir()
        raise
    return output / "metadata.json"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("mode", choices=(*WRITE_SCENARIOS, "retention"))
    parser.add_argument("source", type=Path)
    parser.add_argument("context", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    try:
        print(convert(args.mode, args.source, args.context, args.output))
        return 0
    except (OSError, ValueError, TypeError, KeyError) as exc:
        print("Evidence rejected:", type(exc).__name__, file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())
