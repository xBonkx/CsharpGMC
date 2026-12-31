"""Read-only claim dashboard: pinned inventory + live claims; safe private local HTML viewer."""
from __future__ import annotations

import base64
from collections import Counter,defaultdict
from datetime import datetime,timezone
import hashlib
from html import escape
import os
from pathlib import Path
import sys
import tempfile
import threading
import time
import webbrowser

import plan

MARKER="<!-- GMC-FORGE-DASHBOARD v1 -->"
MAX_ROWS=5000
SCRIPT="""const q=document.getElementById('q'), s=document.getElementById('state'), p=document.getElementById('priority'), role=document.getElementById('role');
function filter(){let n=0; for(const r of document.querySelectorAll('tr[data-state]')){const show=(!s.value||r.dataset.state===s.value)&&(!p.value||r.dataset.priority===p.value)&&(!role.value||r.dataset.role.split(',').includes(role.value))&&(!q.value||r.textContent.toLowerCase().includes(q.value.toLowerCase()));r.hidden=!show;if(show)n++;}document.getElementById('visible').textContent=n;try{sessionStorage.setItem('forge-filter',JSON.stringify([q.value,s.value,p.value,role.value]));}catch(e){}}
try{const f=JSON.parse(sessionStorage.getItem('forge-filter')||'null');if(Array.isArray(f)){q.value=f[0];s.value=f[1];p.value=f[2];role.value=f[3]||'';}}catch(e){}for(const e of [q,s,p,role])e.addEventListener('input',filter);filter();
const freshness=document.getElementById('freshness');function checkAge(){if(Date.now()-Date.parse(freshness.dataset.updated)>Number(freshness.dataset.maxAge)*1000){freshness.hidden=false;document.getElementById('dashboard-data').hidden=true;}}
checkAge();setInterval(checkAge,1000);"""
CSP=base64.b64encode(hashlib.sha256(SCRIPT.encode()).digest()).decode()


def projection(data):
    """Complete compact row set; no claim or trust/authorization inference."""
    tasks=data["tasks"]
    if len(tasks)>MAX_ROWS: raise ValueError("dashboard inventory exceeds complete display bound")
    rows=[]
    for t in tasks:
        record=t["records"][0]
        criterion=next((r["criterion"] for r in t["records"] if r.get("criterion")),"")
        rows.append({"key":t["key"],"id":t["id"],"parentKey":t["parentKey"],"state":t["state"],
                     "priorities":t["priorities"],"reportedStatuses":t["reportedStatuses"],
                     "roles":sorted({r["role"] for r in t["records"]}),"types":sorted({r["taskType"] for r in t["records"] if r.get("taskType")}),"source":record["source"],
                     "criterionPreview":criterion[:160],"criterionClipped":len(criterion)>160})
    return {"repoSha":data["repoSha"],"coverage":data["coverage"],"dirtyDocs":data["dirtyDocs"],
            "coverageIssues":data["coverageIssues"],"masterFour":data["masterFour"],"sourceCount":len(data["sourceCoverage"]),
            "countBoundary":data["countBoundary"],"rows":rows}


class Cache:
    """One host pin; immutable committed inventory, fresh tracked-dirty check on every refresh."""
    def __init__(self): self.lock=threading.Lock(); self.value=None
    def load(self,root,sha):
        module_path=Path(__file__).resolve().parents[1]/"inventory"
        if str(module_path) not in sys.path: sys.path.insert(0,str(module_path))
        import inventory
        with self.lock:
            if self.value is None:
                value=projection(inventory.assemble(root))
                if value["repoSha"]!=sha: raise ValueError("inventory SHA mismatch")
                self.value=value
            if self.value["repoSha"]!=sha: raise ValueError("inventory cache pin mismatch")
            # Current dirty state cannot be cached as authority; committed rows are immutable.
            pinned=inventory.Pinned(root)
            if pinned.sha!=sha: raise ValueError("dashboard HEAD changed")
            dirty=sorted(pinned.dirty(list(inventory.SOURCES)))
            if pinned.git(pinned.root,"rev-parse","--verify","HEAD").strip()!=sha: raise ValueError("dashboard HEAD changed")
            return dict(self.value,dirtyDocs=dirty,coverage="REVIEW_REQUIRED" if dirty else self.value["coverage"])


def join(snapshot,claims,sha,repository):
    if snapshot["repoSha"]!=sha or len(snapshot["rows"])>MAX_ROWS: raise ValueError("dashboard pin/scope mismatch")
    by_id=defaultdict(list); by_key={}
    for row in snapshot["rows"]:
        by_id[row["id"]].append(row["key"]);by_key[row["key"]]=row
    def ancestors(key):
        seen=set(); current=by_key.get(key)
        while current and current.get("parentKey") and current["parentKey"] not in seen:
            parent=current["parentKey"];seen.add(parent);current=by_key.get(parent)
        return seen
    ancestry={key:ancestors(key) for key in by_key}
    def linked(row,other):
        if plan.related_tasks(row["id"],other): return True
        key=row["key"]
        if any(p.split(":",1)[-1]==other for p in ancestry[key]): return True
        # Explicit canonical parent links can differ from dotted raw IDs.
        return any(key in ancestry.get(k,set()) for k in by_id[other])
    rows=[]
    for row in snapshot["rows"]:
        task=row["id"]
        related=[c for c in claims if linked(row,c["id"])]
        exact=[c for c in related if c["id"]==task]
        ambiguous=len(by_id[task])>1
        if ambiguous: state="ID_AMBIGUOUS_REVIEW"
        elif exact: state="HELD_EXACT"
        elif related: state="HELD_RELATED"
        elif row["state"] in {"FUTURE","DEFERRED","CHECKED_NOT_ACCEPTED"}: state="NOT_ACTIVE_QUEUE"
        elif row["state"]=="CONFLICT": state="STATUS_CONFLICT"
        elif row["state"] in {"UNKNOWN","OPEN_STATUS_UNRESOLVED"}: state="REVIEW_REQUIRED"
        elif row["state"]=="ACCEPTANCE_PENDING" or row["reportedStatuses"]==["CODE READY"]: state="ACCEPTANCE_REVIEW"
        else: state="UNCLAIMED_ID_ONLY"
        rows.append(dict(row,claimState=state,relatedClaims=[{"id":c["id"],"owner":c["owner"],"claimId":c["claimId"]} for c in related],dispatchAllowed=False))
    totals=active_totals(rows)
    return {"status":"DASHBOARD_COMPLETE","repository":repository,"repoSha":sha,"claimsComplete":True,
            "activeTotals":totals,
            "claims":claims,"claimsCount":len(claims),"inventoryCoverage":snapshot["coverage"],"dirtyDocs":snapshot["dirtyDocs"],
            "coverageIssues":snapshot["coverageIssues"],"masterFour":snapshot["masterFour"],"sourceCount":snapshot["sourceCount"],
            "countBoundary":snapshot["countBoundary"],"rowStates":dict(Counter(r["claimState"] for r in rows)),
            "rows":rows,"agentTelemetry":"Not available; claims show reservations only","executionAllowed":False,
            "availabilityBoundary":"UNCLAIMED_ID_ONLY means no related registered ID. Full semantic/file/mechanism scope is not proved; get ACQUIRED before work."}


def active_totals(rows):
    # Canonical identities were already merged across source documents. Count active
    # leaves, not their aggregate parents; separate acceptance from implementation.
    by_key={r["key"]:r for r in rows}
    active_states={"ACTIVE_REPORTED","OPEN_CHECKLIST","OPEN_STATUS_UNRESOLVED","ACCEPTANCE_PENDING"}
    active={k:r for k,r in by_key.items() if r["state"] in active_states}
    aggregate_keys=set()
    for key in active:
        seen={key};current=by_key[key]
        while current and current.get("parentKey") and current["parentKey"] not in seen:
            parent=current["parentKey"];seen.add(parent);current=by_key.get(parent)
            if parent in active: aggregate_keys.add(parent)
    leaves=[r for key,r in active.items() if key not in aggregate_keys]
    acceptance=sum(r["state"]=="ACCEPTANCE_PENDING" for r in leaves)
    return {"total":len(leaves),"work":len(leaves)-acceptance,"acceptance":acceptance,
            "aggregateParentsExcluded":len(aggregate_keys),
            "unresolvedOpen":sum(r["state"]=="OPEN_STATUS_UNRESOLVED" for r in leaves)}


def h(value): return escape(str(value if value is not None else "—"),quote=True)


LABELS={"HELD_EXACT":"Занято: точный ID","HELD_RELATED":"Занято: родитель/подзадача","ID_AMBIGUOUS_REVIEW":"Неоднозначный ID","REVIEW_REQUIRED":"Нужна сверка","STATUS_CONFLICT":"Конфликт источников","UNCLAIMED_ID_ONLY":"ID свободен; scope не проверен","ACCEPTANCE_REVIEW":"Приёмка: ID без брони","NOT_ACTIVE_QUEUE":"Будущее/отложено/отметка"}
STYLE="""*{box-sizing:border-box}body{margin:0;background:#f2f5fa;color:#17233a;font:14px system-ui,Segoe UI,sans-serif}main{max-width:1600px;margin:auto;padding:28px}h1{font-size:28px;margin:0}h2{font-size:19px;margin:26px 0 10px}.muted{color:#5d6b80}.note{border-left:4px solid #d88a16;background:#fff2dc;padding:12px;margin:18px 0;border-radius:4px}.ok{background:#e5f7ea;border-left-color:#2b7d43}.hold{border-left-color:#a92b35;background:#ffeaec}.cards{display:grid;grid-template-columns:repeat(auto-fit,minmax(170px,1fr));gap:12px;margin:16px 0}.card{background:white;border:1px solid #dce5ef;border-radius:10px;padding:14px}.card strong{display:block;font-size:26px;color:#234d98}.card.total{border-color:#9cbeee;background:#edf5ff}.card.total strong{font-size:34px}.filters{display:flex;flex-wrap:wrap;gap:8px;align-items:center;margin-bottom:12px}input,select{background:white;border:1px solid #b5c3d6;border-radius:6px;padding:9px;color:#17233a;font:inherit}input{min-width:240px;flex:1}.table{overflow:auto;background:white;border-radius:10px;border:1px solid #dce5ef;max-height:68vh}table{border-collapse:collapse;width:100%;min-width:850px}td,th{padding:9px 10px;text-align:left;border-bottom:1px solid #e8edf4;vertical-align:top}th{position:sticky;top:0;background:#e8effb;z-index:1}tr:hover{background:#f5f8fe}td.small{font-size:12px;color:#67758b}td:first-child{white-space:nowrap;font-weight:650}tr[data-state^=HELD]{background:#e7f2ff}tr[data-state=REVIEW_REQUIRED],tr[data-state=STATUS_CONFLICT],tr[data-state=ID_AMBIGUOUS_REVIEW]{background:#fff4db}tr[hidden]{display:none}code{overflow-wrap:anywhere;white-space:normal}summary{cursor:pointer;font-weight:650}sup{color:#666}"""


def render(data,refresh):
    now=datetime.now(timezone.utc).isoformat(timespec="seconds")
    head=(MARKER+'\n<!doctype html><html lang="ru"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">'+
          f"""<meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; script-src 'sha256-{CSP}'">"""+
          (f'<meta http-equiv="refresh" content="{refresh}">' if refresh else '')+f'<title>GMC Forge · задачи LAN</title><style>{STYLE}</style></head><body><main>')
    heading=f'<h1>GMC Forge · задачи LAN</h1><p class="muted">Обновлено: {h(now)} · только чтение · пин Git: <code>{h(data.get("repoSha"))}</code></p>'
    if data.get("status")!="DASHBOARD_COMPLETE":
        return head+heading+f'<div class="note hold"><strong>HOLD.</strong> Общий реестр недоступен/ответ не подтверждён: {h(data.get("reason"))}. Не брать задачи по старой картине.</div></main></body></html>'
    coverage=data.get("inventoryCoverage")
    banner=f'<div class="note {"ok" if coverage=="DECLARED_MAP_PARSED" else ""}"><strong>{h(coverage)}</strong> · {h(data["availabilityBoundary"])}<br>Сведения об активности агентов недоступны; занятость означает только запись в общем реестре. {h(data["countBoundary"])}</div>'
    stats=data["rowStates"]
    cards=[("Активные claims",data["claimsCount"]),("MASTER открыто (4 группы)",(data.get("masterFour") or {}).get("open")),("Строк ID без брони",stats.get("UNCLAIMED_ID_ONLY",0)),("Строк приёмки без брони",stats.get("ACCEPTANCE_REVIEW",0)),("Сверить ID/статус",stats.get("REVIEW_REQUIRED",0)+stats.get("STATUS_CONFLICT",0)+stats.get("ID_AMBIGUOUS_REVIEW",0)),("Источники",data["sourceCount"])]
    # Also supports read-only viewing against a previously pinned host.
    totals=active_totals(data["rows"])
    total_card=""
    if totals is not None:
        total_card=(f'<div class="card total"><strong>{h(totals["total"])}</strong>Итого активных ID '
                    f'<div class="muted">Задачи: {h(totals["work"])}<br>Приёмка: {h(totals["acceptance"])}<br>'
                    f'Без дублей, без родительских итогов</div></div>')
    card_html='<div class="cards">'+total_card+''.join(f'<div class="card"><strong>{h(n)}</strong>{h(label)}</div>' for label,n in cards)+'</div>'
    issues=''.join(f'<li>{h(i.get("file"))}:{h(i.get("line"))} — {h(i.get("reason"))} {h(i.get("id",""))}</li>' for i in data["coverageIssues"])
    if data["dirtyDocs"]: issues+='<li>Рабочие правки не проверены: '+h(", ".join(data["dirtyDocs"]))+'</li>'
    issue_html=f'<details><summary>Пробелы покрытия ({len(data["coverageIssues"])})</summary><ul>{issues}</ul></details>'
    claim_rows=[]
    for c in data["claims"]:
        scopes=[]
        for field,label in (("writePaths","Файлы W"),("readPaths","Файлы R"),("writeMechanisms","Механизмы W"),("readMechanisms","Механизмы R"),("writeSymbols","Символы W"),("readSymbols","Символы R")):
            if c[field]: scopes.append(f'{label}: '+", ".join(c[field]))
        claim_rows.append(f'<tr><td>{h(c["id"])}</td><td>{h(c["owner"])}</td><td>{h(c["domain"])}</td><td><code>{h(c["claimId"])}</code></td><td>{"<br>".join(h(x) for x in scopes)}</td></tr>')
    claims_html='<h2>Занятые работы · только подтверждённый реестр</h2>'+('<div class="table"><table><thead><tr><th>ID</th><th>Владелец</th><th>Область</th><th>Claim</th><th>Scope</th></tr></thead><tbody>'+''.join(claim_rows)+'</tbody></table></div>' if claim_rows else '<p class="muted">В общем реестре пока нет claims.</p>')
    options=''.join(f'<option value="{h(k)}">{h(v)}</option>' for k,v in LABELS.items())
    rows=[]
    rank={"HELD_EXACT":0,"HELD_RELATED":1,"ID_AMBIGUOUS_REVIEW":2,"STATUS_CONFLICT":3,"REVIEW_REQUIRED":3,"UNCLAIMED_ID_ONLY":4,"ACCEPTANCE_REVIEW":5,"NOT_ACTIVE_QUEUE":6}
    for r in sorted(data["rows"],key=lambda t:(rank.get(t["claimState"],9),min(t["priorities"],default="P9"),t["key"])):
        prio=min(r["priorities"],default="UNKNOWN")
        owners=', '.join(f'{c["owner"]}: {c["id"]}' for c in r["relatedClaims"])
        criterion=r["criterionPreview"]+("…" if r["criterionClipped"] else "")
        source=f'{r["source"]["file"]}:{r["source"]["line"]}'
        role_value=",".join(r["roles"])
        rows.append(f'<tr data-state="{h(r["claimState"])}" data-priority="{h(prio)}" data-role="{h(role_value)}"><td>{h(r["id"])}<br><span class="muted">{h(r["parentKey"] or "")}</span></td><td>{h(", ".join(r["priorities"]) or "—")}</td><td>{h(", ".join(r["reportedStatuses"]) or r["state"])}</td><td>{h(LABELS.get(r["claimState"],r["claimState"]))}</td><td>{h(owners or "—")}</td><td>{h(criterion)}<br><span class="muted">{h(", ".join(r["roles"]+r.get("types",[])))}</span></td><td class="small">{h(source)}</td></tr>')
    role_options="".join(f'<option>{h(role)}</option>' for role in sorted({v for r in data["rows"] for v in r["roles"]}))
    listing=('<h2>Реестр задач · отдельные источники, родитель/дочерние и приёмка</h2><div class="filters"><input id="q" type="search" placeholder="Поиск по ID, тексту, владельцу"><select id="state"><option value="">Все состояния</option>'+options+'</select><select id="priority"><option value="">Все приоритеты</option>'+''.join(f'<option>{p}</option>' for p in ("P0","P1","P2","P3","UNKNOWN"))+'</select><select id="role"><option value="">Все источники</option>'+role_options+'</select><span class="muted">Показано <strong id="visible">'+str(len(rows))+'</strong></span></div><div class="table"><table><thead><tr><th>ID / родитель</th><th>P</th><th>Статус источника</th><th>Бронь</th><th>Владелец</th><th>Критерий (кратко)</th><th>Источник</th></tr></thead><tbody>'+''.join(rows)+'</tbody></table></div>')
    return head+heading+f'<div id="freshness" data-updated="{h(now)}" data-max-age="{max(30,refresh*2) if refresh else 120}" class="note hold" hidden><strong>HOLD.</strong> Снимок устарел; не брать работу, обновите клиент.</div><div id="dashboard-data">'+banner+card_html+issue_html+claims_html+listing+f'</div><script>{SCRIPT}</script></main></body></html>'


def write_view(path,content):
    """Only replace our generated regular file within the already-private auth directory."""
    if path.is_symlink() or getattr(path,"is_junction",lambda:False)(): raise ValueError("linked dashboard path denied")
    if path.exists():
        if not path.is_file(): raise ValueError("dashboard output must be a regular file")
        with path.open("r",encoding="utf-8") as f:
            if f.readline().strip()!=MARKER: raise ValueError("refusing to overwrite non-dashboard file")
    fd,tmp=tempfile.mkstemp(prefix=".forge-dashboard-",suffix=".tmp",dir=path.parent)
    try:
        with os.fdopen(fd,"w",encoding="utf-8",newline="\n") as f: f.write(content)
        os.replace(tmp,path)
    finally:
        if os.path.exists(tmp): os.unlink(tmp)


def view_loop(fetch,path,*,refresh=15,once=False,open_browser=False):
    if type(refresh) is not int or not 5<=refresh<=300: raise ValueError("refresh must be 5..300 seconds")
    first=True
    while True:
        data=fetch()
        write_view(path,render(data,0 if once else refresh))
        if first:
            if open_browser: webbrowser.open(path.as_uri())
            first=False
        if once: return {"status":data.get("status"),"reason":data.get("reason"),"repoSha":data.get("repoSha"),"output":str(path)}
        time.sleep(refresh)
