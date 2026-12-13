"""Show the SQL-command timeline of one slow queue record with client gaps (read-only analysis).

Usage: python -I queue_detail.py <Results-root> <variant-prefix> <ordinal>
The ordinal selects from all queue_to_receipt_and_idle records sorted by total ms descending (0 = slowest).
Prints every provider event with the client-side gap before it, so UI/worker work between SQL round trips is visible.
"""
import glob
import json
import os
import sys
import zipfile

root, variant, ordinal = sys.argv[1], sys.argv[2], int(sys.argv[3])
found = []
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
            for record in client["Records"]:
                if "queue_to_receipt_and_idle" in record["Phase"] and record.get("StartedTimestamp") is not None:
                    found.append((record["Ms"], os.path.basename(os.path.dirname(os.path.dirname(series))), role, record, client))
found.sort(key=lambda item: -item[0])
total, run, role, record, client = found[ordinal]
print("%s role=%s phase=%s total=%.1f ms (rank %d of %d)" % (run, role, record["Phase"], total, ordinal, len(found)))
start, end = record["StartedTimestamp"], record["FinishedTimestamp"]
events = sorted((e for e in client["ProviderEvents"] if start <= e["StartedTimestamp"] <= end), key=lambda e: e["StartedTimestamp"])
print("dispatcher pulses (gap>40 ms) of the same phase:")
for pulse in client["DispatcherPulses"]:
    if pulse["GapMs"] > 40 and pulse["Phase"] == record["Phase"]:
        print("   gap %.1f ms pending=%d materials_queue=%d summary_queue=%d" % (
            pulse["GapMs"], pulse["PendingWrites"], pulse["MaterialsQueue"], pulse["SummaryQueue"]))
print("sql timeline (gap = client time before the command):")
cursor = start
for event in events:
    print("   t+%7.1f  gap %7.1f  %-8s %7.1f ms  thread=%d" % (
        (event["StartedTimestamp"] - start) / 1e4, (event["StartedTimestamp"] - cursor) / 1e4, event["Kind"], event["Ms"],
        event["Thread"]))
    cursor = event["FinishedTimestamp"]
print("   tail after last sql: %.1f ms" % ((end - cursor) / 1e4))
