"""List performance-trace phases inside one client record window (read-only analysis).

Usage: python -I perf_window.py <performance-*.csv> <client-x.json> <record-phase-substring> [ordinal]
Timestamps of StartupTrace and the harness records share one monotonic clock per process.
"""
import csv
import json
import sys

trace_path, client_path, needle = sys.argv[1], sys.argv[2], sys.argv[3]
ordinal = int(sys.argv[4]) if len(sys.argv) > 4 else 0
with open(client_path, encoding="utf-8-sig") as handle:
    client = json.load(handle)
matches = [r for r in client["Records"] if needle in r["Phase"] and r.get("StartedTimestamp") is not None]
matches.sort(key=lambda r: -r["Ms"])
record = matches[ordinal]
start, end = record["StartedTimestamp"], record["FinishedTimestamp"]
print("%s total=%.1f ms" % (record["Phase"], record["Ms"]))
with open(trace_path, encoding="utf-8-sig", newline="") as handle:
    rows = [r for r in csv.DictReader(handle) if start <= int(r["MonotonicTicks"]) <= end]
print("%9s %9s %12s %12s  %-44s %s %s" % ("t+ms", "dur", "threadAlloc", "cpuMs", "phase", "v1", "v2"))
for row in rows:
    print("%9.1f %9.1f %12s %12.1f  %-44s %s %s" % (
        (int(row["MonotonicTicks"]) - start) / 1e4, float(row["DurationMs"]), row["ThreadAllocatedBytes"],
        float(row["ProcessCpuMs"]), row["Phase"], row["Value1"], row["Value2"]))
