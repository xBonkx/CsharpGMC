"""Aggregate F61 series.json critical observations per phase/kind (read-only analysis).

Usage: python -I agg_observations.py <lab_root> [variant-filter]
"""
import glob
import json
import os
import statistics
import sys

root = sys.argv[1]
variant_filter = sys.argv[2] if len(sys.argv) > 2 else ""
rows = {}
for series in sorted(glob.glob(os.path.join(root, "Results", "Optimization", "*", "f61-series-*", "series.json"))):
    variant = os.path.basename(os.path.dirname(os.path.dirname(series))).split("-2026")[0]
    if variant_filter and variant != variant_filter:
        continue
    with open(series, encoding="utf-8-sig") as handle:
        data = json.load(handle)
    for step in data.get("Steps", []):
        if step.get("Mode") != "Test":
            continue
        for item in step.get("CriticalObservations", []):
            key = (item.get("Phase"), item.get("Kind"))
            rows.setdefault(key, {"variant": variant, "detailed": data.get("DetailedTrace"), "ms": []})
            rows[key]["ms"].append(float(item["Ms"]))

print("variant=%s detailed=%s" % (variant_filter or "*", "?"))
print("%-55s %-11s %3s %9s %9s %9s" % ("phase", "kind", "n", "max", "median", "min"))
ordered = sorted(rows.items(), key=lambda pair: -max(pair[1]["ms"]))
for (phase, kind), info in ordered:
    ms = info["ms"]
    print("%-55s %-11s %3d %9.1f %9.1f %9.1f  [%s%s]" % (phase, kind, len(ms), max(ms), statistics.median(ms), min(ms), info["variant"], " DT" if info["detailed"] else ""))
