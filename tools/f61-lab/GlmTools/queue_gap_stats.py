"""Largest client-side (non-SQL) gap inside each queue record, grouped by tab/shape (read-only analysis).

Usage: python -I queue_gap_stats.py <Results-root> <variant> [<variant> ...]
Skips DetailedTrace series. A gap ~650 ms is the product's post-save reload timer, not SQL time.
"""
import glob
import json
import os
import statistics
import sys
import zipfile

root = sys.argv[1]
for variant in sys.argv[2:]:
    groups = {}
    pattern = os.path.join(root, "Results", "Optimization", variant + "-*", "f61-series-*", "series.json")
    for series in sorted(glob.glob(pattern)):
        with open(series, encoding="utf-8-sig") as handle:
            data = json.load(handle)
        if data.get("DetailedTrace"):
            continue
        for step in data.get("Steps", []):
            if step.get("Mode") != "Test":
                continue
            archive_path = os.path.join(os.path.dirname(series), "%02d-Test" % step["Step"], step["RawArchive"])
            archive = zipfile.ZipFile(archive_path)
            prefix = [n for n in archive.namelist() if n.endswith("STOP")][0][: -len("STOP")]
            for role in ("a", "b"):
                client = json.loads(archive.read(prefix + "client-%s.json" % role).decode("utf-8-sig"))
                events = sorted(client["ProviderEvents"], key=lambda e: e["StartedTimestamp"])
                for record in client["Records"]:
                    if "queue_to_receipt_and_idle" not in record["Phase"] or record.get("StartedTimestamp") is None:
                        continue
                    start, end = record["StartedTimestamp"], record["FinishedTimestamp"]
                    inside = [e for e in events if start <= e["StartedTimestamp"] <= end]
                    cursor, gap = start, 0.0
                    for event in inside:
                        gap = max(gap, (event["StartedTimestamp"] - cursor) / 1e4)
                        cursor = event["FinishedTimestamp"]
                    commits = [e for e in inside if e["Kind"] == "commit"]
                    key = "/".join(record["Phase"].split("/")[0:2])
                    groups.setdefault(key, []).append((record["Ms"], gap, (commits[-1]["FinishedTimestamp"] - start) / 1e4 if commits else float("nan")))
    print("== %s: queue records grouped by tab/shape (ms; median/max over runs x roles)" % variant)
    print("%-30s %3s %12s %12s %13s %12s" % ("tab/shape", "n", "total", "max gap", "2nd commit at", "commit->idle"))
    for key, items in sorted(list(groups.items()) + [("ALL", sum(groups.values(), []))]):
        columns = list(zip(*items))
        after = [t - c for t, _, c in items]
        print("%-30s %3d %5.0f/%-6.0f %5.0f/%-6.0f %6.0f/%-6.0f %5.0f/%-6.0f" % (
            key, len(items), statistics.median(columns[0]), max(columns[0]), statistics.median(columns[1]), max(columns[1]),
            statistics.median(columns[2]), max(columns[2]), statistics.median(after), max(after)))
