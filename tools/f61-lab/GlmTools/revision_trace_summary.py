"""Summarize SqlRevisionTrace samples (lock wait / hold and named checkpoints) of a DetailedTrace run.

Usage: python -I revision_trace_summary.py <outputs-dir-with-trace-a/trace-b>
Reads every trace-*/performance-*.csv and prints, per phase, median and maximum in milliseconds:
"<phase>_revision_us_committed": Value1 = wait for the revision lock command, Value2 = hold from its
return to the commit confirmation; "<phase>_revision_step_<name>_committed": Value1 = that step.
Values are microseconds in the trace. DetailedTrace adds overhead of its own; use it for the
proportion of steps inside the lock, not for absolute speed.
"""
import collections
import csv
import glob
import os
import statistics
import sys

root = sys.argv[1]
groups = collections.defaultdict(lambda: collections.defaultdict(list))
for path in sorted(glob.glob(os.path.join(root, "trace-*", "performance-*.csv"))):
    with open(path, encoding="utf-8-sig", newline="") as handle:
        for row in csv.DictReader(handle):
            phase = (row.get("Phase") or "").strip()
            if "revision" not in phase:
                continue
            for column in ("Value1", "Value2"):
                if row.get(column) not in ("", None):
                    groups[phase][column].append(float(row[column]))


def show(values):
    return "%7.1f/%-7.1f" % (statistics.median(values) / 1000.0, max(values) / 1000.0)


print("%-70s %3s  %17s  %17s" % ("phase", "n", "Value1 med/max", "Value2 med/max"))
for phase, columns in sorted(groups.items()):
    count = max(len(v) for v in columns.values())
    print("%-70s %3d  %17s  %17s" % (
        phase, count,
        show(columns["Value1"]) if columns["Value1"] else "-",
        show(columns["Value2"]) if columns["Value2"] else "-"))
