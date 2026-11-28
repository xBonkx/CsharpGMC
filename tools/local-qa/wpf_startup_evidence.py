"""Convert opt-in WPF startup checkpoint CSVs into performance_matrix raw evidence.

The input JSON contains run_id, cache (operator-labelled cold/warm), runs, raw
(relative output path) and samples [{status, trace?}]. All paths are relative to
the manifest. Successful samples require three distinct checkpoint rows and
observed SQL provider command attempts. Failed/timeout/cancelled samples remain
in the denominator. This tool neither starts the application nor accesses SQL.
"""
import argparse
import csv
import json
from pathlib import Path
import re
import sys

from performance_matrix import METRICS, digest, local_file, number

PHASES = ("entry", "first_render", "editable_ready_render")
FIELDS = ("RunId", "Cache", "ProcessId", "Phase", "MonotonicTicks", "Frequency",
          "ProcessCpuMs", "PrivateBytes", "WorkingSetBytes", "ManagedBytes", "SqlCommandAttempts")
EXTRA = ("trace", "trace_sha256", "process_id", "frequency", "entry_ticks",
         "first_render_ticks", "editable_ready_ticks", "first_render_ms",
         "editable_ready_ms")


def read_sample(path, run_id, cache):
    with path.open(encoding="utf-8-sig", newline="") as stream:
        reader = csv.DictReader(stream)
        if tuple(reader.fieldnames or ()) != FIELDS:
            raise ValueError("unexpected WPF evidence header")
        rows = list(reader)
    if len(rows) != 3 or tuple(r["Phase"] for r in rows) != PHASES:
        raise ValueError("missing, duplicate or reordered checkpoints")
    if any(None in r or None in r.values() for r in rows):
        raise ValueError("malformed checkpoint")
    if any(r["RunId"] != run_id or r["Cache"] != cache for r in rows):
        raise ValueError("run/cache mismatch")
    pids = {int(r["ProcessId"]) for r in rows}
    freqs = {int(r["Frequency"]) for r in rows}
    ticks = [int(r["MonotonicTicks"]) for r in rows]
    if len(pids) != 1 or len(freqs) != 1 or min(pids) <= 0 or min(freqs) <= 0 or not 0 <= ticks[0] < ticks[1] < ticks[2]:
        raise ValueError("invalid process or clock")
    cpu = [number(r["ProcessCpuMs"]) for r in rows]
    if cpu != sorted(cpu):
        raise ValueError("CPU counter regressed")
    memory = [[int(r[k]) for k in ("PrivateBytes", "WorkingSetBytes", "ManagedBytes")] for r in rows]
    if any(v < 0 for sample in memory for v in sample):
        raise ValueError("invalid memory counter")
    counts = [int(r["SqlCommandAttempts"]) if r["SqlCommandAttempts"] else None for r in rows]
    observed = [v for v in counts if v is not None]
    if counts[-1] is None or any(v <= 0 for v in observed) or observed != sorted(observed):
        raise ValueError("SQL attempts unavailable or regressed")
    frequency = freqs.pop()
    first, ready = ((t - ticks[0]) * 1000 / frequency for t in ticks[1:])
    return {"process_id": pids.pop(), "frequency": frequency, "entry_ticks": ticks[0],
            "first_render_ticks": ticks[1], "editable_ready_ticks": ticks[2],
            "first_render_ms": first, "editable_ready_ms": ready, "elapsed_ms": ready,
            "sql_count": counts[-1], "cpu_ms": cpu[-1] - cpu[0],
            "private_bytes": memory[-1][0], "working_set_bytes": memory[-1][1],
            "managed_bytes": memory[-1][2]}


def convert(manifest):
    root = manifest.resolve().parent
    data = json.loads(manifest.read_text(encoding="utf-8-sig"))
    run_id, cache, runs = (data[k] for k in ("run_id", "cache", "runs"))
    if not isinstance(run_id, str) or not re.fullmatch(r"[A-Za-z0-9_.-]{1,80}", run_id) or cache not in ("cold", "warm"):
        raise ValueError("invalid run/cache label")
    samples = data["samples"]
    if type(runs) is not int or not 30 <= runs <= 300 or len(samples) != runs + 1:
        raise ValueError("need warmup and 30-300 samples")
    raw = Path(data["raw"])
    target = (root / raw).resolve()
    if raw.is_absolute() or not target.is_relative_to(root) or target == manifest.resolve():
        raise ValueError("output must be separate and inside run directory")
    result, seen_paths, seen_hashes = [], set(), set()
    for i, sample in enumerate(samples):
        status = sample["status"]
        expected = "WARMUP" if i == 0 else "OK"
        if status not in (expected, "FAIL", "TIMEOUT", "CANCELLED"):
            raise ValueError("invalid sample outcome")
        row = {"iteration": i, "status": status}
        if sample.get("trace"):
            path = local_file(root, sample["trace"])
            sha = digest(path)
            if path in seen_paths or sha in seen_hashes:
                raise ValueError("reused checkpoint evidence")
            seen_paths.add(path)
            seen_hashes.add(sha)
            row.update(trace=sample["trace"], trace_sha256=sha)
            if status == expected:
                row.update(read_sample(path, run_id, cache))
        elif status == expected:
            raise ValueError("successful sample has no checkpoint evidence")
        result.append(row)
    with target.open("x", encoding="utf-8", newline="") as stream:
        writer = csv.DictWriter(stream, fieldnames=("iteration", "status", *METRICS, *EXTRA))
        writer.writeheader()
        writer.writerows(result)
    return target


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("manifest", type=Path)
    args = parser.parse_args()
    try:
        convert(args.manifest)
        return 0
    except (OSError, ValueError, TypeError, KeyError) as error:
        print("WPF evidence rejected:", type(error).__name__, file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())
