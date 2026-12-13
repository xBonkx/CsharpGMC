"""Read-only provider-event counts for normal two-input queue records.

Usage: python -I sql_command_counts.py <lab-root> <block> <output-dir> <variant> [...]
The provider records command boundaries, not SQL text. Counts include readback/recovery.
ExecuteReader events can end before all result sets are consumed. CommandDurationSumMs
is only the sum of provider-event durations, never the full SQL/batch-consumption time.
"""
import collections
import csv
import glob
import json
import os
import statistics
import sys
import zipfile

root, block, output = sys.argv[1:4]
rows = []
for variant in sys.argv[4:]:
    pattern = os.path.join(root, "Results", "GLM", "runs", variant + "-*-" + block,
                           "f61-series-*", "series.json")
    for path in sorted(glob.glob(pattern)):
        with open(path, encoding="utf-8-sig") as handle:
            series = json.load(handle)
        if series.get("DetailedTrace"):
            continue
        for step in series["Steps"]:
            if step["Mode"] != "Test":
                continue
            archive = os.path.join(os.path.dirname(path), "%02d-Test" % step["Step"], step["RawArchive"])
            with zipfile.ZipFile(archive) as bundle:
                for role in ("a", "b"):
                    name = next(n for n in bundle.namelist() if n.endswith("client-%s.json" % role))
                    client = json.loads(bundle.read(name).decode("utf-8-sig"))
                    for record in client["Records"]:
                        if not record.get("StartedTimestamp") or "queue_to_receipt_and_idle" not in record["Phase"]:
                            continue
                        assert record["Passed"], (variant, record["Phase"])
                        events = [e for e in client["ProviderEvents"] if
                                  record["StartedTimestamp"] <= e["StartedTimestamp"] <= record["FinishedTimestamp"]]
                        commands = [e for e in events if e["Kind"] == "command"]
                        rows.append(dict(Variant=variant, Run=os.path.basename(os.path.dirname(os.path.dirname(path))),
                                         Step=step["Step"], Role=role, Phase=record["Phase"], Commands=len(commands),
                                         Commits=sum(e["Kind"] == "commit" for e in events),
                                         TotalMs=record["Ms"], CommandDurationSumMs=round(sum(e["Ms"] for e in commands), 3)))
os.makedirs(output, exist_ok=True)
with open(os.path.join(output, "command-counts.csv"), "w", encoding="utf-8", newline="") as handle:
    writer = csv.DictWriter(handle, fieldnames=list(rows[0]))
    writer.writeheader()
    writer.writerows(rows)
summary = []
for variant in sys.argv[4:]:
    data = [r for r in rows if r["Variant"] == variant]
    groups = sorted(set(r["Phase"] for r in data)) + ["ALL"]
    for phase in groups:
        subset = [r for r in data if phase == "ALL" or r["Phase"] == phase]
        summary.append(dict(Variant=variant, Phase=phase, Records=len(subset),
                            CommandsMedian=statistics.median(r["Commands"] for r in subset),
                            CommandsMean=round(statistics.mean(r["Commands"] for r in subset), 3),
                            CommandCountDistribution=dict(sorted(collections.Counter(r["Commands"] for r in subset).items())),
                            CommitCountDistribution=dict(sorted(collections.Counter(r["Commits"] for r in subset).items()))))
with open(os.path.join(output, "command-counts-summary.json"), "w", encoding="utf-8") as handle:
    json.dump(summary, handle, indent=2)
    handle.write("\n")
for row in summary:
    print(json.dumps(row))
