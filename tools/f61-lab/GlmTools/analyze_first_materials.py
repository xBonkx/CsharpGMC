"""Read-only full first-Materials probe analysis. No SQL or product operations.
Usage: python -I analyze_first_materials.py <step-dir> <started-utc-file>
"""
import csv
from datetime import datetime
import json
from pathlib import Path
import statistics
import sys

root = Path(sys.argv[1])
parse = lambda s: datetime.fromisoformat(s.strip().replace("Z", "+00:00"))
start = parse(Path(sys.argv[2]).read_text(encoding="utf-8-sig"))
rows, details = [], []
for path in sorted((root / "probe").glob("*/background-FirstMaterials.log")):
    raw = path.read_bytes()
    text = raw.decode("utf-16") if raw.startswith((b"\xff\xfe", b"\xfe\xff")) else raw.decode("utf-8-sig")
    detail_path = next((line[len("FIRST_MATERIALS_DETAIL "):] for line in text.splitlines()
                        if line.startswith("FIRST_MATERIALS_DETAIL ")), None)
    if not detail_path:
        continue
    payload = json.loads(Path(detail_path).read_text(encoding="utf-8-sig"))
    m = payload["Metrics"]
    if parse(m["RecordedUtc"]) < start:
        continue
    result = json.loads((path.parent / "result.json").read_text(encoding="utf-8-sig"))
    assert result["Status"] == "PASS" and result["Cleaned"], str(path)
    before = (path.parent / "snapshot-before.txt").read_bytes().splitlines()[1:]
    after = (path.parent / "snapshot-after.txt").read_bytes().splitlines()[1:]
    assert before == after, "Read changed SQL snapshot: " + str(path)
    tested = json.loads((path.parent / "tested-binary.json").read_text(encoding="utf-8-sig"))
    variant = tested["App"].split("/")[1].removeprefix("Probe-")
    row = dict(Variant=variant, Run=path.parent.name, **{k: v for k, v in m.items() if k != "Note"})
    events = payload["ProviderEvents"]
    assert not any(e["Failed"] for e in events), str(path)
    row.update(SqlCommands=sum(e["Kind"] == "command" for e in events),
               SqlEventsOnUiThread=sum(e["Thread"] == m["UiThread"] for e in events),
               SqlCommits=sum(e["Kind"] == "commit" for e in events), SnapshotUnchanged=True)
    assert row["SqlCommits"] == 0, "Read-only probe committed SQL"
    rows.append(row)
    phases = {}
    for phase in sorted(set(e["Phase"] for e in events) | set(p["Phase"] for p in payload["Pulses"])):
        ev = [e for e in events if e["Phase"] == phase]
        ps = [p for p in payload["Pulses"] if p["Phase"] == phase]
        phases[phase] = dict(ProviderEvents=len(ev), ProviderDurationSumMs=sum(e["Ms"] for e in ev),
                             LargestProviderEventMs=max((e["Ms"] for e in ev), default=0),
                             LastProviderEndMs=max(((e["FinishedTimestamp"] - m["TotalStartedTimestamp"]) * 1000 /
                                                    m["StopwatchFrequency"] for e in ev), default=None),
                             MaxPulseGapMs=max((p["GapMs"] for p in ps), default=0))
    details.append(dict(Variant=variant, Run=path.parent.name, Phases=phases,
                        Caveat="phase labels belong to event start/pulse end; intervals may cross stage boundaries; provider durations exclude later reader consumption"))
assert rows
assert len({(r["Rows"], r["Columns"]) for r in rows}) == 1, "Different visible workloads"
with (root / "measurements.csv").open("w", encoding="utf-8", newline="") as handle:
    writer = csv.DictWriter(handle, fieldnames=list(rows[0])); writer.writeheader(); writer.writerows(rows)
keys = ["WorkspaceReadyMs", "EstimatePhaseMs", "MaterialsReadBindMs", "MaterialsLayoutTailMs",
        "MaterialsIdleMs", "DispatcherMaxGapMs"]
summary = {}
for variant in sorted(set(r["Variant"] for r in rows)):
    data = [r for r in rows if r["Variant"] == variant]
    summary[variant] = {"Runs": len(data), "Rows": data[0]["Rows"], "Columns": data[0]["Columns"],
                        "SqlEventsOnUiThread": sum(r["SqlEventsOnUiThread"] for r in data),
                        **{key: dict(Median=statistics.median(r[key] for r in data),
                                     Min=min(r[key] for r in data), Max=max(r[key] for r in data)) for key in keys}}
(root / "summary.json").write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")
(root / "phases.json").write_text(json.dumps(details, indent=2) + "\n", encoding="utf-8")
print(json.dumps(summary, indent=2))
