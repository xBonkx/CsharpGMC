"""SQL timeline of the slowest queue records of one variant in a block (read-only analysis).

Usage: python -I block_records.py <lab-root> <block-tag> <variant> <count> [tab/shape filter]
Prints the <count> slowest queue_to_receipt_and_idle records (or those of one tab/shape,
e.g. "Summary/different_rows") with every provider event and the client-side gap before it.
A gap of ~650 ms between commands is the product's post-save reload timer.
"""
import glob
import json
import os
import sys
import zipfile

root, block, variant, count = sys.argv[1], sys.argv[2], sys.argv[3], int(sys.argv[4])
shape = sys.argv[5] if len(sys.argv) > 5 else ""
found = []
pattern = os.path.join(root, "Results", "GLM", "runs", "%s-*-%s" % (variant, block), "f61-series-*", "series.json")
for series_file in sorted(glob.glob(pattern)):
    with open(series_file, encoding="utf-8-sig") as handle:
        series = json.load(handle)
    for step in series.get("Steps", []):
        if step.get("Mode") != "Test":
            continue
        series_dir = os.path.dirname(series_file)
        archive = zipfile.ZipFile(os.path.join(series_dir, "%02d-%s" % (step["Step"], step["Mode"]), step["RawArchive"]))
        prefix = [n for n in archive.namelist() if n.endswith("STOP")][0][: -len("STOP")]
        for role in ("a", "b"):
            client = json.loads(archive.read(prefix + "client-%s.json" % role).decode("utf-8-sig"))
            events = sorted(client["ProviderEvents"], key=lambda e: e["StartedTimestamp"])
            for record in client["Records"]:
                if "queue_to_receipt_and_idle" in record["Phase"] and record.get("StartedTimestamp") is not None \
                        and (not shape or "/".join(record["Phase"].split("/")[0:2]) == shape):
                    found.append((record["Ms"], series_file.split(os.sep)[-3][-16:], step["Step"], role, record, events))
found.sort(key=lambda item: -item[0])
print("%s: %d queue records; showing %d slowest%s" % (variant, len(found), min(count, len(found)), (" of " + shape) if shape else ""))
for total, stamp, step_no, role, record, events in found[:count]:
    start, end = record["StartedTimestamp"], record["FinishedTimestamp"]
    inside = [e for e in events if start <= e["StartedTimestamp"] <= end]
    sql = sum(e["Ms"] for e in inside)
    print("\n%s step %d role=%s  %s  total=%.1f ms  commands=%d  sql=%.1f  non-sql=%.1f" % (
        stamp, step_no, role, record["Phase"], total, len(inside), sql, total - sql))
    cursor = start
    for event in inside:
        gap = (event["StartedTimestamp"] - cursor) / 1e4
        mark = "   <-- client gap %.0f ms" % gap if gap >= 100 else ""
        print("   t+%7.1f  gap %6.1f  %-7s %7.1f  thread=%d%s" % (
            (event["StartedTimestamp"] - start) / 1e4, gap, event["Kind"], event["Ms"], event["Thread"], mark))
        cursor = event["FinishedTimestamp"]
    print("   tail after last sql: %.1f ms" % ((end - cursor) / 1e4))
