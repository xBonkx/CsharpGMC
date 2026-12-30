"""Generate a pinned, non-executable TODO inventory; no claim or status mutation."""
from __future__ import annotations

import argparse
from collections import Counter, defaultdict
import json
from pathlib import Path
import re
import sys

HERE=Path(__file__).resolve().parent
TOOLS=HERE.parents[1]
sys.path[:0]=[str(TOOLS/"dev-index"/"routes"),str(TOOLS/"local-qa"),str(HERE.parent/"scenarios")]
sys.dont_write_bytecode=True
from context_pack import cell_id,cell_list,fields_for,LINK,PRIORITY,FORGE_REMAINDER
from todo_queue import read_master,CLOSED,STATES
from reference_catalog import Pinned

MASTER="docs/MASTER_TODO.md"
EXEC="docs/EXECUTION_TODO_20261128.md"
ACCEPT="docs/ACCEPTANCE_TODO.md"
START="docs/S1_START.md"
REMAIN="docs/S1_REMAINING_STEPS_20261214.md"
S1_ACCEPT="docs/S1_ACCEPTANCE.md"
SQL="docs/SQL_CONCURRENCY_TODO_20261213.md"
FORGE="docs/DEVTOOLS_TODO.md"
MAP="docs/README.md"
SQL_DOCS=tuple(f"docs/S1_SQL_{i}.md" for i in range(1,7))
ACCEPT_DOCS=tuple(f"docs/S1_ACCEPT_{i}.md" for i in ("500","662","A1000"))
TABLES={MASTER:"master",EXEC:"execution",ACCEPT:"acceptance-mirror",FORGE:"forge",
        "docs/S2_LEGACY_TODO.md":"legacy","docs/GRID_UNIFY_TODO_20261213.md":"grid",
        "docs/KS_WORKSPACE_UX_TODO_20261130.md":"ks-ux",**{p:"sql" for p in SQL_DOCS}}
HEADINGS={"docs/AGREEMENT_ANNEX_TODO_20261127.md":"agreement","docs/ARCHITECTURE_SIZE_TODO_20261126.md":"architecture",
          "docs/KS_WORKSPACE_V2_TODO.md":"ks-v2"}
CHECKS={START:"s1",REMAIN:"s1","docs/S1_FUTURE_FEATURES.md":"future","docs/COST_SUMMARY_VISUAL_TODO_20261125.md":"sum-visual"}
OTHER={SQL:"sql-index",S1_ACCEPT:"s1-acceptance-index",**{p:"s1-acceptance-detail" for p in ACCEPT_DOCS},
       "docs/DEMO_MODE_TODO_20261128.md":"demo","docs/SQL_MIGRATION_RELEASE_TODO.md":"migration",
       "docs/GRAND_KS_IMPORT_TODO_20261202.md":"grand",MAP:"authority-map"}
MIRRORS={"docs/UI_VISUAL_TODO_20261124.md","docs/PERFORMANCE_TODO_20261124.md","docs/CONTEXT_MENU_TODO_20261124.md","docs/FUNCTIONAL_BUG_TODO_20261124.md"}
DEFERRED={"docs/COUNTERPARTIES_TODO_20261127.md","docs/UNIFICATION_TODO_20261207.md"}
EVIDENCE={"docs/CODE_AUDIT_20261220.md","docs/WPF_VISUAL_AUDIT.md","docs/REMOTE_SQL_BENCHMARK.md","docs/AGREEMENT_STORAGE_PROPOSAL_20261127.md","docs/MAP.md","docs/PYTHON_0664_TO_0679_PARITY.md","docs/MIGRATION.md","docs/SQL_PILOT_E2E.md","docs/REMOTE_SQL_SETUP.md","docs/KS_EXPORT_PARITY.md","docs/KS_FORMS_GOLDEN_ACCEPTANCE.md","docs/DOCUMENTS_GOLDEN_ACCEPTANCE.md","docs/DOCX_PARITY_ACCEPTANCE.md","docs/CONTRACT_EXPORT_ACCEPTANCE_20261121.md","docs/GRAND_KS_FINANCIAL_AUDIT_20261202.md","docs/CHANGELOG.md"}
SOURCES={**TABLES,**HEADINGS,**CHECKS,**OTHER,**dict.fromkeys(sorted(MIRRORS),"profile-mirror"),**dict.fromkeys(sorted(DEFERRED),"deferred"),**dict.fromkeys(sorted(EVIDENCE),"criterion/evidence")}
IDENT=re.compile(r"[A-Z][A-Z0-9]*(?:-[A-Z0-9]+)*(?:[.]\d+)*\Z",re.I)
STATUSES=sorted(STATES|{"REMOVED","ACCEPTED"},key=len,reverse=True)
STATUS_RE=re.compile(r"^("+"|".join(re.escape(x) for x in STATUSES)+r")(?![A-Z])",re.I)
CHECK_RE=re.compile(r"^\s*[-*]\s+\[([ xX])\]\s+\**(?:№\s*)?([A-Z]+[0-9]+[A-Z]?(?:[.]\d+[A-Z]?)*|[0-9]+[A-Z]?(?:[.]\d+[A-Z]?)*)(?![\w-]|[.]\d)",re.I)
ACCEPT_RE=re.compile(r'^- <a id="(s01-accept-([a-z]?\d+))"></a>\[(.*?)\]\((S1_ACCEPT_(?:500|662|A1000)[.]md)#([^)]*)\)',re.I)
SQL_RE=re.compile(r'^- \[S-1[.](\d+) · (.*?)\]\((S1_SQL_[1-6][.]md)#(sql-\d+)\)')
MAX_FILE_BYTES=12*1024*1024


def status(value):
    m=STATUS_RE.match(value.strip(" *")) if value else None
    return m.group(1).upper() if m else None


def priority(text):
    values=set(x.upper() for x in PRIORITY.findall(text or ""))
    return next(iter(values)) if len(values)==1 else None


def record(path,line,role,task,*,namespace="project",raw_status=None,prio=None,criterion=None,remainder=None,dependencies=None,checkbox=None,kind=None,**extra):
    return {"key":namespace+":"+task,"id":task,"role":role,"source":{"file":path,"line":line},
            "reportedStatus":raw_status,"status":status(raw_status),"priority":prio,"criterion":criterion,
            "remainder":remainder,"dependencies":dependencies,"checkbox":checkbox,"taskType":kind,**extra}


def tables(path,lines,role):
    headers=None; section=""; result=[]; unresolved=[]
    for i,line in enumerate(lines,1):
        if line.startswith("## "): section=line[3:]
        cells=cell_list(line)
        if not cells: headers=None; continue
        canon=[c.strip(" *").casefold() for c in cells]
        if canon and (canon[0]=="id" or canon[0].startswith("id (исходная строка master)")):
            if role=="master" and section.startswith(("Мелкие задачи","ROADMAP","Матрица охвата")):
                headers=None; continue
            if "статус" in canon or role=="legacy": headers=canon
            else: headers=None
            continue
        if not headers or not cells or re.fullmatch(r"[-: ]+",cells[0]): continue
        task=cell_id(cells[0]);
        if not IDENT.fullmatch(task):
            unresolved.append({"line":i,"reason":"unrecognized ID row"}); continue
        if len(cells)!=len(headers):
            unresolved.append({"line":i,"reason":"unexpected column count"});continue
        def get(keys):
            values=fields_for(headers,cells,keys); return " | ".join(values) if values else None
        raw=get({"статус","status","статус исходного списка"})
        crit=get({"задача","задача и критерий","конкретный пакет","критерий окончания","критерий","результат и критерий закрытия","механизм / конечный критерий","механизм / критерий","подзадача"})
        if crit is None:
            # Exact known table schema, preserve all non-status cells as criterion when heading varies.
            crit=" | ".join(cells[j] for j,h in enumerate(headers) if j and h not in {"статус","приоритет","p","evidence / агент","доказательство"}) or None
        rem=get({"остаток","остаток / приёмка","остаток приёмки из master","блокер"})
        if not rem and role=="forge" and crit:
            matches=list(FORGE_REMAINDER.finditer(crit))
            if matches: rem=crit[matches[-1].start("value"):]
        prio=priority(get({"p","приоритет","priority"}))
        if role=="legacy" and any(l.startswith("P2 ·") and "открытых задач" in l for l in lines[:8]): prio="P2"
        result.append(record(path,i,role,task,raw_status=raw,prio=prio,criterion=crit,remainder=rem,
                             dependencies=get({"зависимости","dependencies","зависит от"}),kind=get({"тип"}),section=section,
                             evidence=get({"доказательство","evidence","evidence / агент"}),references=[{"label":a,"target":b} for c in cells for a,b in LINK.findall(c)],
                             queueDeclaredOpen=role=="legacy",deferred=bool(raw and "отложено" in raw.casefold())))
    return result,unresolved


def master_initiatives(lines):
    result=[]
    for i,line in enumerate(lines,1):
        if line.startswith("**S-1 (SQL-CONCUR-01) · IN PROGRESS."):
            result.append(record(MASTER,i,"master-initiative","SQL-CONCUR-01",raw_status="IN PROGRESS",prio="P0",criterion=line))
        elif line.startswith("GRID-UNIFY-01 — PARTIAL,"):
            result.append(record(MASTER,i,"master-initiative","GRID-UNIFY-01",raw_status="PARTIAL",criterion=line))
        elif line.startswith("**UNIFY-01 / P2 / NOT STARTED (BACKLOG)**"):
            result.append(record(MASTER,i,"master-initiative","UNIFY-01",raw_status="NOT STARTED (BACKLOG)",prio="P2",criterion=line,deferred=True))
    return result


def headings(path,lines,role):
    result=[]; unresolved=[]
    patterns={"agreement":r"^### (AGR-\d+) — (P[0123]) — ([^:]+):\s*(.*)$",
              "architecture":r"^### (ARCH-SIZE-\d+) \((P[0123])\) — (.*)$",
              "ks-v2":r"^## \d+[.] (KS-V2-\d+) — (.*?) \((P[0123])(?:; (.*?))?\) — (.*)$"}
    for i,line in enumerate(lines,1):
        m=re.match(patterns[role],line)
        if not m: continue
        if role=="agreement": task,prio,raw,crit=m.groups(); deps=None
        elif role=="architecture": task,prio,raw=m.groups(); crit=line; deps=None
        else: task,crit,prio,deps,raw=m.groups()
        end=next((j for j in range(i,len(lines)) if re.match(r"^#{1,"+("2" if role=="ks-v2" else "3")+r"} ",lines[j])),len(lines))
        # Only bounded exact section bullets, no subsequent history or anonymous fabricated IDs.
        residual=[{"line":n+1,"text":lines[n]} for n in range(i,end) if re.match(r"^\s*[-*] \[ \]",lines[n])]
        result.append(record(path,i,role,task,raw_status=raw,prio=prio,criterion=crit,dependencies=deps,
                             remainder="\n".join(r["text"] for r in residual) or None,remainderLocations=[r["line"] for r in residual]))
    return result,unresolved


def checklists(path,lines,role):
    result=[];unresolved=[];last_parent=None;parent_indent=0
    for i,line in enumerate(lines,1):
        if not re.match(r"^\s*[-*]\s+\[[ xX]\]",line): continue
        m=CHECK_RE.match(line)
        if not m:
            indent=len(line)-len(line.lstrip())
            if role=="s1" and last_parent and indent>parent_indent:
                last_parent.setdefault("anonymousSubtasks",[]).append({"line":i,"text":line.strip()})
            else: unresolved.append({"line":i,"reason":"checkbox without exact ID"})
            continue
        task=m.group(2).upper(); rest=line[m.end():].lstrip(" *.:·—–")
        namespace={"s1":"s1-r" if task.startswith("R") else "s1-step","future":"future","sum-visual":"SUM-VIS-01-child"}[role]
        checked=m.group(1).casefold()=="x"
        reported=None  # literal checkbox is not acceptance/Code Done
        p=priority(rest)
        explicit=re.findall(r"—\s*\*\*(P[0123])\*\*",rest,re.I)
        if len(explicit)==1: p=explicit[0].upper()
        result.append(record(path,i,role,task,namespace=namespace,raw_status=reported,prio=p,criterion=rest,
                             checkbox="checked" if checked else "unchecked",queueDeclaredOpen=not checked,
                             explicitParent="project:SUM-VIS-01" if role=="sum-visual" else None,
                             relations=[label for label,_ in LINK.findall(rest) if re.fullmatch(r"R\d+(?:[.]\d+)*|S-1[.]\d+",label,re.I)]))
        last_parent=result[-1];parent_indent=len(line)-len(line.lstrip())
    return result,unresolved


def summary_other(path,lines,role):
    result=[];unresolved=[]
    if role=="demo":
        # Current summary only, never date-stamped implementation history.
        end=next((i for i,l in enumerate(lines) if l=="## Установка двух ярлыков"),len(lines))
        for i,line in enumerate(lines[:end],1):
            m=re.match(r"^- DEMO-(\d+)(?:/(\d+))? ([A-Z ]+): (.*)$",line)
            if m:
                group=[m.group(1)]+([m.group(2)] if m.group(2) else [])
                for number in group: result.append(record(path,i,role,"DEMO-"+number,raw_status=m.group(3),criterion=m.group(4),sharedSummaryIds=["DEMO-"+n for n in group]))
        for i,line in enumerate(lines,1):
            if line.startswith("## DEMO-08 —"):
                result.append(record(path,i,role,"DEMO-08",criterion=line,queueDeclaredOpen=True))
                break
    elif role=="grand":
        task="GRAND-KS-01"; raw=next(((i,l.split("**Статус:**",1)[1].strip()) for i,l in enumerate(lines[:12],1) if "**Статус:**" in l),None)
        p=next((priority(l) for l in lines[:12] if l.startswith("**Приоритет:**")),None)
        if raw: result.append(record(path,raw[0],role,task,raw_status=raw[1],prio=p,criterion=next((l for l in lines[:12] if l.startswith("**Область:**")),None)))
        else: unresolved.append({"line":1,"reason":"explicit current GRAND status missing"})
    elif role=="migration":
        # Current work checklist has no exact child IDs; do not generate fake IDs.
        start=next((i for i,l in enumerate(lines,1) if l=="## Задание для Codex: закончить интеграцию"),None)
        if start:
            end=next((i for i in range(start,len(lines)) if lines[i].startswith("## ")),len(lines))
            result.append(record(path,start,role,"MIG-REL-01",criterion="\n".join(lines[start:end]),queueDeclaredOpen=True))
            unresolved.append({"line":start,"reason":"current migration checklist has no exact child IDs; status not inferred from historical PASS"})
        else: unresolved.append({"line":1,"reason":"migration current block missing"})
    return result,unresolved


def accept_index(path,lines,blobs):
    result=[];unresolved=[]; seen=set()
    anchors={}
    for target in ACCEPT_DOCS:
        found=defaultdict(list)
        for n,l in enumerate(blobs.get(target,()),1):
            for m in re.finditer(r'<a id="(s01-accept-[a-z]?\d+)"></a>',l,re.I): found[m.group(1).lower()].append(n)
        anchors[target]=found
    for i,l in enumerate(lines,1):
        m=ACCEPT_RE.match(l)
        if not m: continue
        anchor,task,label,file,target=m.groups(); task=task.upper(); target=target.lower(); path2="docs/"+file
        if task in seen or target!=anchor.lower() or len(anchors[path2].get(target,[]))!=1:
            unresolved.append({"line":i,"reason":"duplicate or unresolved acceptance locator","id":task}); continue
        seen.add(task); n=anchors[path2][target][0]; detail=blobs[path2]
        end=next((k for k in range(n,len(detail)) if detail[k].startswith('<a id="s01-accept-')),len(detail))
        checks=[(k+1,detail[k]) for k in range(n-1,end) if re.match(r"^\s*[-*] \[[ xX]\]",detail[k])]
        if not checks:
            unresolved.append({"line":i,"reason":"acceptance target has no exact checklist","id":task});continue
        row,crit=checks[0]; checked=bool(re.match(r"^\s*[-*] \[x\]",crit,re.I))
        result.append(record(path2,row,"s1-acceptance",task,namespace="s1-acceptance",raw_status="CODE READY" if re.search(r"(?:—|·|-)\s*\**CODE READY\b",crit[:400]) else None,prio=priority(crit),criterion=crit,
                             checkbox="checked" if checked else "unchecked",queueDeclaredOpen=not checked,indexSource={"file":path,"line":i},
                             indexLabel=label,relations=re.findall(r"\bR\d+(?:[.]\d+)*\b",label)))
    return result,unresolved


def assemble(repo):
    root=Pinned(repo); blobs={}; sources=[]; issues=[]; rows=[]
    def issue(path,row): issues.append(dict(file=path,**row))
    for path,role in SOURCES.items():
        lines=root.blob(root.sha,path)
        if lines is None:
            sources.append({"file":path,"role":role,"coverage":"MISSING"});issue(path,{"reason":"source missing/unreadable"});continue
        blobs[path]=lines
        sources.append({"file":path,"role":role,"coverage":"CLASSIFIED" if role in {"profile-mirror","deferred","criterion/evidence","authority-map","sql-index","s1-acceptance-detail","s1-acceptance-index"} else "PARSED","records":0})
    by_source={s["file"]:s for s in sources}
    for path,lines in blobs.items():
        role=SOURCES[path]
        if path in TABLES: parsed,unknown=tables(path,lines,role)
        elif path in HEADINGS: parsed,unknown=headings(path,lines,role)
        elif path in CHECKS: parsed,unknown=checklists(path,lines,role)
        elif role in {"demo","migration","grand"}: parsed,unknown=summary_other(path,lines,role)
        elif path==S1_ACCEPT: parsed,unknown=accept_index(path,lines,blobs)
        else: continue
        if path==MASTER: parsed.extend(master_initiatives(lines))
        rows.extend(parsed); by_source[path]["records"]=len(parsed)
        if unknown or not parsed:
            by_source[path]["coverage"]="REVIEW_REQUIRED"
            for row in unknown: issue(path,row)
            if not parsed: issue(path,{"reason":"no exact task records parsed"})
    # Verify the canonical MASTER four-group count against the existing parser.
    master_counts=None
    if MASTER in blobs:
        try:
            master=read_master("\n".join(blobs[MASTER])); master_counts={"all":len(master),"open":sum(v[1] not in CLOSED for v in master.values())}
            parsed={r["id"]:(r["priority"],r["status"]) for r in rows if r["role"]=="master" and r["id"] in master}
            if parsed!={k:v[:2] for k,v in master.items()}: issue(MASTER,{"reason":"shared four-section MASTER parser parity mismatch"})
        except ValueError: issue(MASTER,{"reason":"canonical MASTER parser unavailable"})
    # SQL index literal aliases must resolve one current profile table row per active link.
    sql_rows=defaultdict(list)
    for r in rows:
        if r["role"]=="sql": sql_rows[r["id"]].append(r)
    if SQL in blobs:
        seen=set()
        for i,l in enumerate(blobs[SQL],1):
            m=SQL_RE.match(l)
            if not m: continue
            task="SQL-CONCUR-01."+m.group(1); file="docs/"+m.group(3); anchor=m.group(4)
            matches=[r for r in sql_rows[task] if r["source"]["file"]==file and f'id="{anchor}"' in blobs[file][r["source"]["line"]-1]] if file in blobs else []
            if task in seen or len(matches)!=1: issue(SQL,{"line":i,"reason":"unresolved SQL index locator","id":task})
            else: matches[0]["indexSource"]={"file":SQL,"line":i};matches[0]["alias"]="S-1."+m.group(1)
            seen.add(task)
        for task in sorted(sql_rows.keys()-seen): issue(SQL,{"reason":"SQL table row absent from active index; review, not completion","id":task})
        by_source[SQL]["records"]=len(seen)
    for target in ACCEPT_DOCS:
        if target in blobs:
            by_source[target]["records"]=sum(r["role"]=="s1-acceptance" and r["source"]["file"]==target for r in rows)
            by_source[target]["coverage"]="PARSED"
    # Explicit map and live parent links are coverage inputs; never promote historical/evidence docs.
    for authority in (MAP,MASTER,EXEC,START,REMAIN):
        for i,l in enumerate(blobs.get(authority,()),1):
            for _,target in LINK.findall(l):
                if re.fullmatch(r"[A-Za-z0-9_-]*TODO[A-Za-z0-9_-]*[.]md(?:#.*)?",target,re.I):
                    p="docs/"+target.split("#")[0]
                    if p not in SOURCES: issue(authority,{"line":i,"reason":"unclassified TODO link","target":p})
    grouped=defaultdict(list)
    for r in rows: grouped[r["key"]].append(r)
    tasks=[];closed=0
    for key,records in sorted(grouped.items()):
        sts={r["status"] for r in records if r["status"]}; ps={r["priority"] for r in records if r["priority"]}; checks={r["checkbox"] for r in records if r["checkbox"]}
        conflict=len(sts)>1 or len(ps)>1 or len(checks)>1
        active=bool(sts-({"DONE","N/A","DUPLICATE","REMOVED","ACCEPTED"})) or any(r.get("queueDeclaredOpen") for r in records)
        explicit_closed=bool(sts) and not active and not conflict
        if explicit_closed: closed+=1; continue
        if checks=={"checked"} and not sts and not active:
            # Checkbox is not completion proof; do not count as active work, retain review state.
            state="CHECKED_NOT_ACCEPTED"
        elif conflict: state="CONFLICT"
        elif any(r.get("deferred") for r in records): state="DEFERRED"
        elif any(r["role"]=="future" for r in records): state="FUTURE"
        elif active:
            if any(r["role"]=="s1-acceptance" for r in records): state="ACCEPTANCE_PENDING"
            elif checks=={"unchecked"} and not sts: state="OPEN_CHECKLIST"
            else: state="ACTIVE_REPORTED" if sts else "OPEN_STATUS_UNRESOLVED"
        else: state="UNKNOWN"
        task=records[0]["id"]; namespace=key.split(":",1)[0]
        parent=next((r.get("explicitParent") for r in records if r.get("explicitParent")),None)
        if not parent and "." in task:
            candidate=namespace+":"+task.rsplit(".",1)[0]
            parent=candidate if candidate in grouped else None
        tasks.append({"key":key,"id":task,"parentKey":parent,"parentUnresolved":bool(not parent and "." in task),
                      "state":state,"reportedStatuses":sorted(sts),"priorities":sorted(ps),"checkboxStates":sorted(checks),"records":records,
                      "dispatchAllowed":False})
    dirty=sorted(root.dirty(list(SOURCES)))
    if root.git(root.root,"rev-parse","--verify","HEAD").strip()!=root.sha: raise ValueError("HEAD changed during inventory")
    # Counts by role/state only; parent, child, mirrors, and acceptance scenarios are never summed as project work totals.
    role_counts={role:dict(Counter(r["status"] or ("CHECKLIST_"+r["checkbox"].upper() if r["checkbox"] else "UNKNOWN") for r in rows if r["role"]==role)) for role in sorted({r["role"] for r in rows})}
    return {"schemaVersion":1,"repoSha":root.sha,"scope":"committed explicit source map; not runtime or acceptance verification","workingTreeAudited":False,
            "dirtyDocs":dirty,"coverage":"REVIEW_REQUIRED" if issues or dirty or any(t["state"] in {"CONFLICT","UNKNOWN","OPEN_STATUS_UNRESOLVED","CHECKED_NOT_ACCEPTED"} for t in tasks) else "DECLARED_MAP_PARSED",
            "sourceCoverage":sources,"coverageIssues":issues,"masterFour":master_counts,"recordCountsByRole":role_counts,
            "uniqueIdentityStates":dict(Counter(t["state"] for t in tasks)),"countBoundary":"identity rows include parent/child, independent queues and acceptance IDs; not a summed project work total","reportedClosedIdentitiesOmitted":closed,
            "claims":"not read; join exact live authenticated registry separately","executionAllowed":False,"tasks":tasks}


def summary(data,limit=12):
    if type(limit) is not int or not 1<=limit<=30: raise ValueError("summary limit must be 1..30")
    out={k:v for k,v in data.items() if k not in {"tasks","coverageIssues"}}
    out["coverageIssueCount"]=len(data["coverageIssues"]);out["coverageIssues"]=data["coverageIssues"][:limit]
    order={"CONFLICT":0,"OPEN_STATUS_UNRESOLVED":1,"UNKNOWN":1,"ACTIVE_REPORTED":2,"OPEN_CHECKLIST":3,"ACCEPTANCE_PENDING":4}
    sample=sorted(data["tasks"],key=lambda t:(order.get(t["state"],5),min(t["priorities"],default="P9"),t["key"]))[:limit]
    out["sample"]=[{k:t[k] for k in ("key","id","parentKey","state","reportedStatuses","priorities")}|{"source":t["records"][0]["source"]} for t in sample]
    out["sampleTruncated"]=len(data["tasks"])>limit;out["fullInventoryAvailableVia"]="gmc inventory --repo ROOT --output ABS_NEW_FILE_OUTSIDE_REPO"
    return out


def main(argv=None):
    p=argparse.ArgumentParser(description=__doc__,allow_abbrev=False); p.add_argument("--repo",required=True);p.add_argument("--output");p.add_argument("--summary",action="store_true");p.add_argument("--limit",type=int,default=12)
    args=p.parse_args(argv); sys.stdout.reconfigure(encoding="utf-8")
    try:
        data=assemble(args.repo)
        rendered=json.dumps(summary(data,args.limit) if args.summary else data,ensure_ascii=False,separators=(",",":"))
        if len(rendered.encode("utf-8"))>MAX_FILE_BYTES: raise ValueError("inventory too large; no truncated file emitted")
        if args.output:
            root=Path(args.repo).resolve(strict=True); target=Path(args.output)
            if not target.is_absolute() or target.exists() or target.is_symlink() or target.resolve().is_relative_to(root): raise ValueError("new absolute output file outside repo required")
            with target.open("x",encoding="utf-8",newline="\n") as f: f.write(rendered+"\n")
            print(json.dumps({"status":"WRITTEN","repoSha":data["repoSha"],"coverage":data["coverage"],"bytes":len(rendered.encode("utf-8"))+1}))
        else: print(rendered)
        return 0
    except (ValueError,OSError,UnicodeError,KeyError) as exc:
        print(json.dumps({"status":"HOLD","reason":type(exc).__name__+": inventory unavailable or unsafe output"})); return 2


if __name__=="__main__": raise SystemExit(main())
