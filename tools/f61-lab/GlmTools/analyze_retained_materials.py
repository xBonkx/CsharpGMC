"""Read-only retained-fixture comparison. Usage: script lab-root output-dir start-file."""
import csv
from datetime import datetime
import json
from pathlib import Path
import statistics
import sys

lab, out, start_file = map(Path, sys.argv[1:4])
pooling_comparison = len(sys.argv) > 4 and sys.argv[4] == "pooling"
parse = lambda s: datetime.fromisoformat(s.strip().replace("Z", "+00:00"))
start = parse(start_file.read_text(encoding="utf-8-sig"))
rows = []
for path in sorted((lab / "Results/RetainedTests").glob("*/result.json")):
    result = json.loads(path.read_text(encoding="utf-8-sig"))
    if result["Check"] != "FirstMaterials" or parse(result["StartedUtc"]) < start:
        continue
    assert not result.get("PhaseProfiling") and not result.get("ThreadProfiling"), "Profiled run cannot enter normal timing comparison: " + str(path)
    assert result["Status"] == "PASS" and result["SnapshotUnchanged"], path
    assert result["DatabaseRetained"] and not result["DatabaseDeleted"] and not result["HostsTouched"], path
    assert (path.parent / "snapshot-before.json").read_bytes() == (path.parent / "snapshot-after.json").read_bytes(), path
    detail = json.loads((path.parent / "profile/first-materials.json").read_text(encoding="utf-8-sig"))
    m, events = detail["Metrics"], detail["ProviderEvents"]
    assert not any(e["Failed"] for e in events), path
    assert not any(e["Kind"] == "commit" for e in events), path
    variant = result["App"].split("/")[1].removeprefix("Probe-")
    if pooling_comparison:
        assert "ClientSqlPooling" in result, "Explicit client connection policy required"
        variant += "-pooling-" + ("on" if result["ClientSqlPooling"] else "off")
    rows.append(dict(Variant=variant, Run=path.parent.name, Database=result["Database"],
        **{k: m[k] for k in ("WorkspaceReadyMs", "EstimatePhaseMs", "MaterialsReadBindMs",
                            "MaterialsLayoutTailMs", "MaterialsIdleMs", "DispatcherMaxGapMs", "Rows", "Columns")},
        MaterialsCommands=sum(e["Kind"] == "command" and e["Phase"] == "materials_read_bind" for e in events),
        SqlOnUiThread=sum(e["Thread"] == m["UiThread"] for e in events), SnapshotUnchanged=True))
assert len(rows) == 8 and len({r["Database"] for r in rows}) == 1, "Expected one complete eight-run block on one fixture"
assert len({(r["Rows"], r["Columns"]) for r in rows}) == 1
summary = {}
for variant in sorted({r["Variant"] for r in rows}):
    data = [r for r in rows if r["Variant"] == variant]
    assert len(data) == 4
    summary[variant] = dict(Runs=len(data), MaterialsCommands=[r["MaterialsCommands"] for r in data],
        SqlOnUiThread=sum(r["SqlOnUiThread"] for r in data),
        **{k: dict(Median=statistics.median(r[k] for r in data), Min=min(r[k] for r in data), Max=max(r[k] for r in data))
           for k in ("WorkspaceReadyMs", "EstimatePhaseMs", "MaterialsReadBindMs", "MaterialsIdleMs", "DispatcherMaxGapMs")})
with (out / "measurements.csv").open("w", encoding="utf-8", newline="") as handle:
    writer = csv.DictWriter(handle, fieldnames=list(rows[0])); writer.writeheader(); writer.writerows(rows)
(out / "summary.json").write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")
print(json.dumps(summary, indent=2))
