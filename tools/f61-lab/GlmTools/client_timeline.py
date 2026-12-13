"""Print a client-side timeline from an F61 raw archive (read-only analysis).

Usage: python -I client_timeline.py <F61-Results-*.zip> <role a|b> [min_ms]
Shows phase records chronologically and, for slow records, the SQL provider events inside them.
"""
import json
import sys
import zipfile

path, role = sys.argv[1], sys.argv[2]
min_ms = float(sys.argv[3]) if len(sys.argv) > 3 else 0.0
archive = zipfile.ZipFile(path)
prefix = [n for n in archive.namelist() if n.endswith("STOP")][0][: -len("STOP")]
client = json.loads(archive.read(prefix + "client-%s.json" % role).decode("utf-8-sig"))
records = client["Records"]
events = client["ProviderEvents"]
stamped = [r for r in records if r.get("StartedTimestamp") is not None]
t0 = stamped[0]["StartedTimestamp"]
print("status=%s records=%d provider_events=%d" % (client["Status"], len(records), len(events)))
print("note=%s" % client.get("Note", "")[:400])
print("%9s %-58s %9s %9s %s" % ("t+ms", "phase", "ms", "prev_end", "pass"))
for index, record in enumerate(records):
    if record["Ms"] < min_ms:
        continue
    start, end = record.get("StartedTimestamp"), record.get("FinishedTimestamp")
    at = (start - t0) / 1e4 if start is not None else float("nan")
    prev_end = float("nan")
    for earlier in reversed(records[:index]):
        if earlier.get("FinishedTimestamp") is not None:
            prev_end = (start - earlier["FinishedTimestamp"]) / 1e4
            break
    print("%9.1f %-58s %9.1f %9.1f %s" % (at, record["Phase"], record["Ms"], prev_end, record["Passed"]))
    if record["Ms"] >= 250 and start is not None:
        inside = [e for e in events if start <= e["StartedTimestamp"] <= end]
        sql_ms = sum(e["Ms"] for e in inside)
        print("           sql commands inside: %d, sum ms %.1f, non-sql %.1f" % (len(inside), sql_ms, record["Ms"] - sql_ms))
        by_kind = {}
        for e in inside:
            item = by_kind.setdefault(e["Kind"], [0, 0.0])
            item[0] += 1
            item[1] += e["Ms"]
        for kind, (count, total) in sorted(by_kind.items(), key=lambda kv: -kv[1][1]):
            print("             kind %-22s n=%3d sum=%8.1f" % (kind, count, total))
        for e in sorted(inside, key=lambda e: -e["Ms"])[:6]:
            print("             %8.1f ms  %-18s thread=%d t+%.1f" % (e["Ms"], e["Kind"], e["Thread"], (e["StartedTimestamp"] - t0) / 1e4))
