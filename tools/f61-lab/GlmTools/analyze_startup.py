"""Summarize separate cold-process startup probes, not ordinary F61 queue series.
Usage: python -I analyze_startup.py <step-result-dir> <started-utc-file> [output-dir]
"""
import csv
import json
from pathlib import Path
import statistics
import sys
from datetime import datetime

root = Path(sys.argv[1])
output = Path(sys.argv[3]) if len(sys.argv) > 3 else root
output.mkdir(parents=True, exist_ok=True)
parse = lambda s: datetime.fromisoformat(s.strip().replace("Z", "+00:00"))
started = parse(Path(sys.argv[2]).read_text(encoding="utf-8-sig"))
rows = []
keys = ["ResourcesMs", "ConstructorMs", "WorkspaceReadyMs", "FirstRenderIdleMs", "DispatcherMaxGapMs"]
for path in sorted((root / "probe").glob("*/background-Startup.log")):
    raw = path.read_bytes()
    text = raw.decode("utf-16") if raw.startswith((b"\xff\xfe", b"\xfe\xff")) else raw.decode("utf-8-sig")
    for line in text.splitlines():
        if not line.startswith("STARTUP_METRICS "):
            continue
        data = json.loads(line[len("STARTUP_METRICS "):])
        if parse(data["RecordedUtc"]) < started:
            continue
        result = json.loads((path.parent / "result.json").read_text(encoding="utf-8-sig"))
        assert result["Status"] == "PASS" and result["Cleaned"], str(path)
        tested = json.loads((path.parent / "tested-binary.json").read_text(encoding="utf-8-sig"))
        variant = tested["App"].split("/")[1].removeprefix("Probe-")
        rows.append(dict(Variant=variant, Run=path.parent.name, RecordedUtc=data["RecordedUtc"],
                         **{key: data[key] for key in keys}))
assert rows, "No matching startup measurements"
with (output / "startup-measurements.csv").open("w", encoding="utf-8", newline="") as handle:
    writer = csv.DictWriter(handle, fieldnames=list(rows[0]))
    writer.writeheader()
    writer.writerows(rows)
summary = {}
for variant in sorted(set(r["Variant"] for r in rows)):
    subset = [r for r in rows if r["Variant"] == variant]
    summary[variant] = {"Runs": len(subset), **{key: {
        "Median": statistics.median(r[key] for r in subset),
        "Min": min(r[key] for r in subset), "Max": max(r[key] for r in subset)} for key in keys}}
(output / "startup-summary.json").write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")
print(json.dumps(summary, indent=2))
