"""Print a StartupTrace CSV compactly: phase, elapsed since first mark, delta since previous mark (read-only).

Usage: python -I startup_trace.py <startup-*.csv> [min_delta_ms]
"""
import csv
import sys

path = sys.argv[1]
minimum = float(sys.argv[2]) if len(sys.argv) > 2 else 0.0
with open(path, encoding="utf-8-sig", newline="") as handle:
    rows = list(csv.DictReader(handle))
print("%d marks; showing deltas >= %s ms" % (len(rows), minimum))
print("%9s %8s  %s" % ("t+ms", "delta", "phase"))
previous = 0.0
for row in rows:
    elapsed = float(row["ElapsedMs"])
    delta = elapsed - previous
    previous = elapsed
    if delta >= minimum:
        print("%9.1f %8.1f  %s" % (elapsed, delta, row["Phase"]))
