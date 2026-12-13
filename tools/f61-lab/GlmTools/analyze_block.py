"""Summarize F61 comparison blocks measured by Run-GlmBlock.ps1 (read-only analysis).

Usage: python -I analyze_block.py <lab-root> <block-tag> <variant1> [<variant2> ...]

For every Results/GLM/runs/<Variant>-*-<block>/f61-series-*/series.json it reads each Test step's raw
archive and reports, per variant:
  1. series-level metrics exactly as the harness computes them (maxima per series, then median/max);
  2. queue records grouped by tab/shape: total, largest client-side gap between SQL commands
     (~650 ms = the product's post-save reload timer), and time from the second COMMIT to idle;
  3. correctness counters: data status, cleanup, every measured record passed.
DetailedTrace series are skipped.
"""
import glob
import json
import os
import statistics
import sys
import zipfile

root, block = sys.argv[1], sys.argv[2]
variants = sys.argv[3:]
METRICS = ("QueueMaxMs", "OpeningGapMaxMs", "EditGapMaxMs", "AdmissionMaxMs", "DocumentLoadMaxMs", "SqlPingMaxMs")


def med_max(values):
    return "%.1f / %.1f" % (statistics.median(values), max(values))


for variant in variants:
    # Several block tags may be combined: "p1,p2".
    series_files = sorted(sum((glob.glob(os.path.join(root, "Results", "GLM", "runs", "%s-*-%s" % (variant, tag),
                                                         "f61-series-*", "series.json")) for tag in block.split(",")), []))
    if not series_files:
        print("== %s: no series found for block %s" % (variant, block))
        continue
    per_metric = {m: [] for m in METRICS}
    complete = 0
    groups = {}
    all_totals = []
    timer_records = 0
    passed = failed = 0
    for series_file in series_files:
        with open(series_file, encoding="utf-8-sig") as handle:
            series = json.load(handle)
        if series.get("DetailedTrace"):
            continue
        complete += series.get("Status") == "COMPLETE"
        series_dir = os.path.dirname(series_file)
        for step in series.get("Steps", []):
            if step.get("Mode") != "Test":
                continue
            for metric in METRICS:
                per_metric[metric].append(float(step[metric]))
            archive_path = os.path.join(series_dir, "%02d-%s" % (step["Step"], step["Mode"]), step["RawArchive"])
            archive = zipfile.ZipFile(archive_path)
            prefix = [n for n in archive.namelist() if n.endswith("STOP")][0][: -len("STOP")]
            for role in ("a", "b"):
                client = json.loads(archive.read(prefix + "client-%s.json" % role).decode("utf-8-sig"))
                events = sorted(client["ProviderEvents"], key=lambda e: e["StartedTimestamp"])
                for record in client["Records"]:
                    if record.get("StartedTimestamp") is None:
                        continue
                    if record.get("Passed"):
                        passed += 1
                    else:
                        failed += 1
                    if "queue_to_receipt_and_idle" not in record["Phase"]:
                        continue
                    start, end = record["StartedTimestamp"], record["FinishedTimestamp"]
                    inside = [e for e in events if start <= e["StartedTimestamp"] <= end]
                    cursor, gap = start, 0.0
                    for event in inside:
                        gap = max(gap, (event["StartedTimestamp"] - cursor) / 1e4)
                        cursor = event["FinishedTimestamp"]
                    commits = [e for e in inside if e["Kind"] == "commit"]
                    key = "/".join(record["Phase"].split("/")[0:2])
                    tail = ((commits[-1]["FinishedTimestamp"] - start) / 1e4) if commits else float("nan")
                    groups.setdefault(key, []).append((record["Ms"], gap, record["Ms"] - tail))
                    all_totals.append(record["Ms"])
                    timer_records += gap >= 600
    print("== %s (block %s): series=%d complete=%d, measured records passed=%d failed=%d" % (
        variant, block, len(series_files), complete, passed, failed))
    print("   %-18s %8s   %-15s %-15s" % ("series metric (ms)", "n", "median", "max"))
    for metric in METRICS:
        values = per_metric[metric]
        print("   %-18s %8d   %-15s %-15s  %s" % (metric, len(values), "%.1f" % statistics.median(values), "%.1f" % max(values),
                                                   " ".join("%.0f" % v for v in values)))
    ranked = sorted(all_totals)
    print("   all %d queue records: median %.1f, p90 %.1f, max %.1f, over 1000 ms: %d; records with client gap >= 600 ms: %d" % (
        len(ranked), statistics.median(ranked), ranked[int(len(ranked) * 0.9) - 1], ranked[-1],
        sum(1 for v in ranked if v > 1000), timer_records))
    print("   %-30s %3s %13s %13s %15s %s" % ("tab/shape", "n", "total med/max", "client gap", "commit->idle", "gap>=600ms"))
    for key, items in sorted(list(groups.items()) + [("ALL", sum(groups.values(), []))]):
        columns = list(zip(*items))
        print("   %-30s %3d %13s %13s %15s %d" % (
            key, len(items), med_max(columns[0]), med_max(columns[1]), med_max(columns[2]),
            sum(1 for g in columns[1] if g >= 600)))
