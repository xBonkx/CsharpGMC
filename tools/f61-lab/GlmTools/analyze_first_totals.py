"""Read-only Totals comparison with financial/baseline equivalence checks. lab out UTC-start-file."""
import csv
from datetime import datetime
import json
from pathlib import Path
import statistics
import sys

lab,out,start_path=map(Path,sys.argv[1:])
parse=lambda value:datetime.fromisoformat(value.strip().replace("Z","+00:00"))
start=parse(start_path.read_text(encoding="utf-8-sig"))
rows=[]
for path in sorted((lab/"Results/RetainedTests").glob("*/result.json")):
    result=json.loads(path.read_text(encoding="utf-8-sig"))
    if result["Check"]!="FirstTotals" or parse(result["StartedUtc"])<start:continue
    assert result["Status"]=="PASS" and result["SnapshotUnchanged"],path
    assert not result.get("PhaseProfiling") and not result.get("ThreadProfiling"),path
    assert not result.get("TotalsUnpublishedParent"),"Fallback diagnostic must stay separate: "+str(path)
    assert result["ClientSqlPooling"] and result["DatabaseRetained"] and not result["DatabaseDeleted"] and not result["HostsTouched"],path
    assert (path.parent/"snapshot-before.json").read_bytes()==(path.parent/"snapshot-after.json").read_bytes(),path
    data=json.loads((path.parent/"profile/first-totals.json").read_text(encoding="utf-8-sig"))
    m,e,events=data["Metrics"],data["Evidence"],data["ProviderEvents"]
    assert e["SameBaselineAsParent"] and not any(ev["Failed"] or ev["Kind"]=="commit" for ev in events),path
    rows.append(dict(Variant=result["App"].split("/")[1].removeprefix("Probe-"),Run=path.parent.name,Database=result["Database"],
        **{k:m[k] for k in ["WorkspaceReadyMs","TotalsReadBindMs","TotalsIdleMs","DispatcherMaxGapMs","Rows","Columns"]},
        Commands=sum(ev["Kind"]=="command" and ev["Phase"]=="totals_read_bind" for ev in events),
        SqlOnUiThread=sum(ev["Thread"]==m["UiThread"] for ev in events),**e))
assert len(rows)==8 and len({r["Database"] for r in rows})==1,"Expected one eight-run block on one fixture"
for key in ["Rows","Columns","BaselineHash","BaselineContextHash","FinancialHash","DisplayedRowsHash","Revision"]:
    assert len({r[key] for r in rows})==1,"Different workload/financial/baseline result: "+key
assert all(r["SqlOnUiThread"]==0 for r in rows)
summary={}
for variant in sorted({r["Variant"] for r in rows}):
    data=[r for r in rows if r["Variant"]==variant];assert len(data)==4
    summary[variant]=dict(Runs=4,Commands=[r["Commands"] for r in data],BaselineReused=[r["BaselineReused"] for r in data],
        **{k:dict(Median=statistics.median(r[k] for r in data),Min=min(r[k] for r in data),Max=max(r[k] for r in data))
           for k in ["WorkspaceReadyMs","TotalsReadBindMs","TotalsIdleMs","DispatcherMaxGapMs"]})
with (out/"measurements.csv").open("w",encoding="utf-8",newline="") as handle:
    writer=csv.DictWriter(handle,fieldnames=list(rows[0]));writer.writeheader();writer.writerows(rows)
(out/"summary.json").write_text(json.dumps(summary,indent=2)+"\n",encoding="utf-8")
print(json.dumps(summary,indent=2))
