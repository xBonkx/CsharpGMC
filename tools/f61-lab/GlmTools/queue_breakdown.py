"""Break the slow phase records of F61 raw archives into SQL / non-SQL parts (read-only analysis).

Usage: python -I queue_breakdown.py <Results> <variant-prefix>
For every Test step of every series of the variant: per slow record -> total ms, SQL commands,
summed SQL ms, largest single command (lock-wait proxy), non-SQL remainder.
"""
import glob
import json
import os
import statistics
import sys
import zipfile

root, variant = sys.argv[1], sys.argv[2]
groups = {}
for series in sorted(glob.glob(os.path.join(root, "Results", "Optimization", variant + "-*", "f61-series-*", "series.json"))):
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
            events = client["ProviderEvents"]
            for record in client["Records"]:
                if record.get("StartedTimestamp") is None:
                    continue
                family = record["Phase"].split("/")[-1] if "queue_to" in record["Phase"] else record["Phase"]
                if not ("queue_to" in record["Phase"] or record["Phase"].endswith("/load")):
                    continue
                start, end = record["StartedTimestamp"], record["FinishedTimestamp"]
                inside = sorted((e for e in events if start <= e["StartedTimestamp"] <= end), key=lambda e: e["StartedTimestamp"])
                sql_ms = sum(e["Ms"] for e in inside)
                first = inside[0]["Ms"] if inside else 0.0
                largest = max((e["Ms"] for e in inside), default=0.0)
                groups.setdefault(family, []).append((record["Ms"], len(inside), sql_ms, largest, first, record["Ms"] - sql_ms))

def col(values):
    return "%7.0f/%-7.0f" % (statistics.median(values), max(values))

print("%-26s %3s  %16s  %8s  %16s  %16s  %16s  %16s" % (
    "record family", "n", "total med/max", "cmds", "sql sum", "largest cmd", "first cmd", "non-sql"))
for family, items in sorted(groups.items()):
    columns = list(zip(*items))
    print("%-26s %3d  %16s  %8.1f  %16s  %16s  %16s  %16s" % (
        family, len(items), col(columns[0]), statistics.mean(columns[1]), col(columns[2]), col(columns[3]), col(columns[4]), col(columns[5])))
