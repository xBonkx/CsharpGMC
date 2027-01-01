"""Compact task card on top of the existing pinned Roslyn navigation (read-only)."""
from __future__ import annotations

import argparse
from collections import Counter, defaultdict
import hashlib
import importlib.util
import json
from pathlib import Path
import re
import sys

from routes import DOCS, Graph, Repo, bounded_int, clean_query, fit, task_context

RULES = ("AGENTS.md", "docs/PROJECT_RULES.md")
FORGE = "docs/DEVTOOLS_TODO.md"
TODOS = (FORGE,) + DOCS
ACCEPT_INDEX = "docs/S1_ACCEPTANCE.md"
ACCEPT_DOCS = tuple(f"docs/S1_ACCEPT_{i}.md" for i in ("500", "662", "A1000"))
ACCEPT_SOURCES = (ACCEPT_INDEX,) + ACCEPT_DOCS
# These identity ranges belong to the explicit acceptance index, not R-ID aliases.
ACCEPT_ID = re.compile(r"(?:[5-9]\d{2}|A[1-9]\d{3,})\Z", re.I)
ACCEPT_RE = re.compile(r'^- <a id="(s01-accept-([a-z]?\d+))"></a>\[(.*?)\]\((S1_ACCEPT_(?:500|662|A1000)[.]md)#([^)]*)\)', re.I)
ACCEPT_ANCHOR = re.compile(r'<a id="(s01-accept-[a-z]?\d+)"></a>', re.I)
ACCEPT_CHECK = re.compile(r"^\s*[-*] \[([ xX])\]", re.I)
ACCEPT_LABEL = re.compile(r"^(?:№\s*)?([Aa]?\d+(?:[.]\d+)*)(?![A-Za-z0-9])", re.I)
ACCEPT_EXPLICIT_CHECK_ID = re.compile(r"^\s*[-*] \[[ xX]\]\s+\**(?:№\s*)?((?:[Aa]\d+|[5-9]\d{2})(?:[.]\d+)*)(?![A-Za-z0-9])", re.I)
PRIORITY = re.compile(r"(?<![\w-])P[0123](?!\w)", re.I)
TASK_ID = re.compile(r"(?:(?:[A-Z]+(?:-[A-Z]+)*-?[0-9]+|[0-9]+)(?:\.[0-9]+)*)", re.I)
LINK = re.compile(r"\[([^\]\n]{1,140})\]\(([^)\n]{1,500})\)")
STATUS_HEADERS = {"статус", "status", "статус исходного списка"}
CRITERION_HEADERS = {"задача", "задача и критерий", "конкретный пакет", "критерий окончания", "критерий"}
EVIDENCE_HEADERS = {"доказательство", "evidence", "evidence / агент"}
DEPENDENCY_HEADERS = {"зависимости", "dependencies"}
REMAINDER_HEADERS = {"остаток", "остаток / приёмка", "блокер"}
FORGE_REMAINDER = re.compile(r"(?:^|[.!?;]\s+)(?P<value>Остаток\s*:|Остались\b|Осталось\b|Остаются\b)", re.I)


def norm_id(value):
    return value.strip(" \t*#\x60").upper()


def cell_id(value):
    """An ID cell may be a Markdown link; use its exact label, never its target."""
    raw=value.strip(" \t*")
    link=LINK.fullmatch(raw)
    return norm_id(link.group(1) if link else raw)


def cell_list(line):
    """Split tracked table cells, preserving escaped and balanced inline-code pipes."""
    if not (line.startswith("|") and line.endswith("|")):
        return []
    cells=[]; start=1; i=1
    while i<len(line):
        if line[i]=="`":
            end=i+1
            while end<len(line) and line[end]=="`": end+=1
            delimiter=line[i:end]
            close=re.search(r"(?<!`)"+re.escape(delimiter)+r"(?!`)",line[end:])
            if close:
                i=end+close.end(); continue
            i=end; continue  # unmatched code marker is ordinary text
        if line[i]=="|":
            previous=i-1
            while previous>=0 and line[previous]=="\\": previous-=1
            if (i-1-previous)%2==0:
                cells.append(line[start:i].strip());start=i+1
        i+=1
    return cells


def excerpt(value, max_chars=500):
    return {"text":value[:max_chars], "partial":len(value)>max_chars}


def locate(path, line, section):
    return {"file":path,"line":line,"section":section}


def fields_for(headers, cells, choices):
    return [cells[i] for i,h in enumerate(headers) if h in choices and i < len(cells) and cells[i] not in ("","—","-")]


def evidence_links(values, source, role):
    # Return labels and literal destinations only; never visit them or infer successful acceptance.
    found = []
    for value in values:
        for m in LINK.finditer(value):
            if len(found)>=5:
                return found
            found.append(dict(source, role=role, label=m.group(1), destination=m.group(2),
                              verified=False))
    return found


def acceptance_locators(index_lines, detail_blobs):
    """One exact index -> unique literal detail anchor -> bounded checklist.

    Shared by inventory and task cards. Indexed rows and locator issues remain
    distinct: a task card refuses an ID with any issue instead of guessing.
    """
    locators, issues, seen = [], [], set()
    anchors, ends, line_counts, detail_ids = {}, {}, {}, set()
    anchor_counts = Counter()
    for path in ACCEPT_DOCS:
        by_anchor, positions = defaultdict(list), []
        for n, line in enumerate(detail_blobs.get(path, ()), 1):
            for m in ACCEPT_ANCHOR.finditer(line):
                anchor = m.group(1).lower()
                by_anchor[anchor].append(n)
                positions.append(n)
                detail_ids.add(anchor.removeprefix("s01-accept-").upper())
                anchor_counts[anchor] += 1
        anchors[path] = by_anchor
        line_counts[path] = Counter(positions)
        ends[path] = {n: positions[i+1]-1 if i+1<len(positions) else len(detail_blobs.get(path, ()))
                      for i,n in enumerate(positions)}
    for i, line in enumerate(index_lines, 1):
        m = ACCEPT_RE.match(line)
        if not m:
            literal = ACCEPT_ANCHOR.match(line,2) if line.startswith("- ") else None
            if literal:
                issues.append({"line":i,"reason":"malformed acceptance index link",
                               "id":literal.group(1).removeprefix("s01-accept-").upper()})
            continue
        anchor, task, label, file, target = m.groups()
        task, target, path = task.upper(), target.lower(), "docs/"+file
        label_id = ACCEPT_LABEL.match(label)
        positions = anchors.get(path, {}).get(target, [])
        if (task in seen or target!=anchor.lower() or len(positions)!=1
                or anchor_counts[target]!=1 or line_counts[path][positions[0]]!=1
                or not label_id or label_id.group(1).upper()!=task):
            issues.append({"line":i,"reason":"duplicate or unresolved acceptance locator","id":task})
            continue
        seen.add(task)
        n = positions[0]
        end = ends[path][n]
        detail = detail_blobs[path]
        checks = [(k+1,detail[k]) for k in range(n-1,end) if ACCEPT_CHECK.match(detail[k])]
        if not checks:
            issues.append({"line":i,"reason":"acceptance target has no exact checklist","id":task})
            continue
        row, crit = checks[0]
        explicit = ACCEPT_EXPLICIT_CHECK_ID.match(crit)
        if explicit and explicit.group(1).upper()!=task:
            issues.append({"line":i,"reason":"acceptance checklist ID disagrees with locator","id":task})
            continue
        locators.append({"id":task,"indexLine":i,"label":label,"file":path,"anchor":target,
                         "anchorLine":n,"lastLine":end,"checks":checks,"line":row,"criterion":crit,
                         "checkbox":"checked" if ACCEPT_CHECK.match(crit).group(1).lower()=="x" else "unchecked",
                         "reportedStatus":"CODE READY" if re.search(r"(?:—|·|-)\s*\**CODE READY\b",crit[:400]) else None})
    return locators, issues, detail_ids


def acceptance_card_record(locator, detail, cap):
    task, path, row = locator["id"], locator["file"], locator["line"]
    crit, label = locator["criterion"], locator["label"]
    source = locate(path,row,label[-220:])
    block = detail[locator["anchorLine"]-1:locator["lastLine"]]
    record = dict(source,kind="exact acceptance checklist ID",evidence="tracked TODO",
                  checkbox=locator["checkbox"],criterion=excerpt(crit,650),**excerpt(crit,1100),
                  acceptanceLocator={"id":task,"indexFile":ACCEPT_INDEX,"indexLine":locator["indexLine"],
                                     "anchor":locator["anchor"],"anchorLine":locator["anchorLine"],
                                     "lastLine":locator["lastLine"],"checklistCount":len(locator["checks"]),
                                     "criterionBlockSha256":hashlib.sha256("\n".join(block).encode("utf-8")).hexdigest()})
    if locator["reportedStatus"]:
        record["reportedStatus"] = excerpt(locator["reportedStatus"])
    prio = {p.upper() for p in PRIORITY.findall(crit)}
    if len(prio)==1:
        record["reportedPriority"] = excerpt(next(iter(prio)))
    links = []
    details = []
    warnings = []
    for line, text in locator["checks"][1:]:
        details.append(dict(locate(path,line,label[-220:]),kind="acceptance checklist",evidence="exact registered card",
                            checkbox="checked" if ACCEPT_CHECK.match(text).group(1).lower()=="x" else "unchecked",
                            **excerpt(text,500)))
    checklist_lines = {line for line,_ in locator["checks"]}
    for i,text in enumerate(block,locator["anchorLine"]):
        dependency = re.match(r"^\s*(?:[-*]\s+)?\**(Зависимости|Dependencies)\s*\**:\**\s*(.+)",text,re.I)
        if dependency:
            details.append(dict(locate(path,i,label[-220:]),kind="Зависимости",evidence="exact registered card",
                                **excerpt(text,500)))
        # Do not attach links from a neighboring group's heading or prose.
        if i in checklist_lines or dependency:
            if len(LINK.findall(text))>5 and "task references capped" not in warnings:
                warnings.append("task references capped")
            links.extend(evidence_links([text],locate(path,i,label[-220:]),"task reference"))
    if len(details)>min(cap,8):
        warnings.append("exact acceptance checklist details capped")
    if len(links)>cap and "task references capped" not in warnings:
        warnings.append("task references capped")
    return [record], links[:cap], details[:min(cap,8)], warnings


def primary_records(root, task, cap):
    return parse_primary_records(root.blobs(TODOS, (".md",), len(TODOS)),task,cap)


def parse_primary_records(blobs, task, cap):
    key = norm_id(task)
    records, links, notes, details = [], [], [], []
    for path, data in blobs:
        section, headers, heading_stack = "", [], {}
        for n,line in enumerate(data.decode("utf-8-sig","strict").splitlines(),1):
            heading = re.match(r"^(#{1,6})\s+(.+)$",line)
            if heading:
                level = len(heading.group(1))
                heading_stack = {i:s for i,s in heading_stack.items() if i<level}
                heading_stack[level] = heading.group(2)
                section = " / ".join(heading_stack.values())[-220:]
                headers = []
            in_task_section = any(re.match(r"^\**"+re.escape(key)+r"(?![\w.-])", h, re.I)
                                  for h in heading_stack.values())
            # Exact task heading anchors adjacent explicit residual/criterion and its numbered children.
            if in_task_section and not heading:
                detail = re.match(r"^\s*(?:[-*]\s+)?\**(Остаток|Критерий(?: окончания| приёмки)?|Блокер|Зависимости|Доказательства|Evidence)\s*\**:\**\s*(.+)",line,re.I)
                child = re.match(r"^\s*[-*]\s+\[([ xX])\]\s+\**("+re.escape(key)+r"\.\d+(?:\.\d+)*)(?![\w.-])",line,re.I)
                if detail:
                    source = locate(path,n,section)
                    details.append(dict(source,kind=detail.group(1),evidence="explicit exact-ID section",**excerpt(line,500)))
                    role="declared evidence" if detail.group(1).casefold() in ("доказательства","evidence") else "task reference"
                    links.extend(evidence_links([detail.group(2)],source,role))
                if child:
                    details.append(dict(locate(path,n,section),kind="child checklist",id=child.group(2).upper(),
                                        evidence="explicit child task",checkbox="checked" if child.group(1).lower()=="x" else "unchecked",
                                        **excerpt(line,260)))
            cells = cell_list(line)
            if cells:
                canon = [c.strip(" *").casefold() for c in cells]
                if "id" in canon and any(h in STATUS_HEADERS for h in canon):
                    headers = canon
                    continue
                if not headers or headers.index("id")>=len(cells) or cell_id(cells[headers.index("id")])!=key:
                    continue
                source = locate(path,n,section)
                status = fields_for(headers,cells,STATUS_HEADERS)
                priority = fields_for(headers,cells,{"p","приоритет","priority"})
                criteria = fields_for(headers,cells,CRITERION_HEADERS)
                proof = fields_for(headers,cells,EVIDENCE_HEADERS)
                dependencies = fields_for(headers,cells,DEPENDENCY_HEADERS)
                remainder = fields_for(headers,cells,REMAINDER_HEADERS)
                inline_remainder = False
                # Long Forge history often puts the explicit residual at the end of
                # the criterion; preserve it before clipping the criterion/raw row.
                if path == FORGE and not remainder:
                    for value in criteria:
                        matches = list(FORGE_REMAINDER.finditer(value))
                        if matches:
                            remainder.append(value[matches[-1].start("value"):])
                    inline_remainder = bool(remainder)
                rec = dict(source, kind="exact table ID", evidence="tracked TODO",
                           **excerpt(line,1100))
                for label, vals, max_len in (("reportedStatus",status,140),("reportedPriority",priority,30),
                         ("criterion",criteria,650),("reportedEvidence",proof,250),
                         ("reportedDependencies",dependencies,220),("reportedRemainder",remainder,350)):
                    if vals:
                        rec[label] = excerpt(" | ".join(vals),max_len)
                if inline_remainder:
                    rec["remainderSource"] = "explicit literal in Forge criterion"
                records.append(rec)
                links.extend(evidence_links(proof,source,"declared evidence"))
                links.extend(evidence_links(dependencies,source,"declared dependency"))
                links.extend(evidence_links(criteria+remainder,source,"task reference"))
                continue
            headers=[]
            # An unchecked/checked line describes checklist state, NOT proven Code Done/acceptance.
            check = re.match(r"^\s*[-*]\s+\[([ xX])\]\s+\**(?:№\s*|#)?("+re.escape(key)+r")(?![\w.-])\**[.:)]?\s*(.*)$",
                             line, re.I)
            if check:
                source=locate(path,n,section)
                rest = check.group(3)
                rec=dict(source,kind="exact checklist ID",evidence="tracked TODO",
                         checkbox="checked" if check.group(1).lower()=="x" else "unchecked",
                         criterion=excerpt(rest,650),**excerpt(line,1100))
                explicit = re.findall(r"—\s*\*\*(P[0123])\*\*(?!\w)",rest,re.I)
                pm=PRIORITY.search(rest)
                if len(explicit)==1:
                    # In S1 cards the current bold P precedes an optional "(originally P...)" history.
                    rec["reportedPriority"]=excerpt(explicit[0])
                elif pm and len(PRIORITY.findall(rest))==1:
                    rec["reportedPriority"]=excerpt(pm.group())
                records.append(rec)
                links.extend(evidence_links([rest],source,"task reference"))
    if len(records)>cap:
        notes.append("exact task records capped")
    if len(links)>cap:
        notes.append("task references capped")
    details.sort(key=lambda d: d["kind"]=="child checklist")
    if len(details)>min(cap,8):
        notes.append("exact section details capped")
    return records[:cap], links[:cap], details[:min(cap,8)], notes


def summary(task, records, clipped=False):
    """Report source-literal status. Do not equate absence, checkboxes, or hyperlinks with accepted."""
    status = {r["reportedStatus"]["text"] for r in records if "reportedStatus" in r}
    prio = {r["reportedPriority"]["text"] for r in records if "reportedPriority" in r}
    out = {"id":task,"exactRecords":len(records), "statusSource":"tracked TODO only, not live verification"}
    if clipped:
        out["resolution"]="records truncated; inspect source before determining status"
    elif not records:
        out["resolution"]="no exact active TODO record found; not evidence of completion"
    elif len(status)>1 or len(prio)>1:
        out["resolution"]="conflicting reported status or priority; reconcile source"
    elif not status:
        out["resolution"]="no explicit table status; checklist state is not acceptance"
    else:
        out["resolution"]="reported source status only"
        out["reportedStatus"]=next(iter(status))
        out["statusLocations"]=[{k:r[k] for k in ("file","line")} for r in records if "reportedStatus" in r][:3]
    if len(prio)==1 and not clipped:
        out["reportedPriority"]=next(iter(prio))
    if len(status)>1 or len(prio)>1:
        out["conflictingStatus"]=sorted(status)[:4]
        out["conflictingPriority"]=sorted(prio)[:4]
    if records:
        out["checkboxStates"]=sorted({r["checkbox"] for r in records if "checkbox" in r})
    out["acceptanceVerified"]=False
    return out


def rule_pack(root, task, records, limit):
    """Scope exact rule excerpts using explicit work categories; never reprint a complete rule file."""
    key=norm_id(task)
    is_forge=key.startswith("DEV-")
    is_s1=((key.startswith("R") and key[1:2].isdigit()) or key.startswith(("S-01","S01","S-1","SQL-CONCUR"))
           or any(Path(r["file"]).name.startswith("S1_") for r in records))
    corpus=" ".join(r.get("criterion",{}).get("text","") for r in records).casefold()
    use_input=not is_forge and any(t in corpus for t in ("ввод","блокиров","ячейк","fifo","задержк"))
    items=[]
    for path,data in root.blobs(RULES,(".md",),len(RULES)):
        section=""
        for n,line in enumerate(data.decode("utf-8-sig","strict").splitlines(),1):
            s=line.lstrip()
            h=re.match(r"^(#{1,6})\s+(.+)",s)
            if h:
                section=h.group(2)
                continue
            lower=s.casefold()
            category=None
            if path=="AGENTS.md":
                for prefix,kind in (
                    ("- сверить свежий main","fresh scope"),
                    ("- читать один раз","bounded reading"),
                    ("- унификация обязательна","reuse"),
                    ("- рабочую бд не","database isolation"),
                    ("2. проверить diff","git safety"),
                    ("- полный прогон только","release boundary")):
                    if lower.startswith(prefix):
                        category=kind
                        break
                if is_forge and lower.startswith("- **gmc forge**"):
                    category="Forge scope"
                if use_input and lower.startswith("- быстрый ввод"):
                    category="input responsiveness"
                if is_s1 and ("постоянный регламент" in section.casefold() and s.startswith("Для S01")):
                    category="S-01 scope"
            elif path=="docs/PROJECT_RULES.md" and is_s1:
                if section=="Реализация" and lower.startswith(("- перед кодом","- переиспользовать прежние","- проверить штатный")):
                    category="S-01 implementation"
                elif section=="Передача" and lower.startswith("перед сменой статуса"):
                    category="S-01 handoff"
            if category:
                items.append(dict(locate(path,n,section),evidence="rule text",category=category,
                                  **excerpt(line,340)))
    # Prioritize the applicable task category over generic instructions; retain exact file/line.
    items.sort(key=lambda i:(0 if i["category"].startswith(("Forge","S-01")) else 1,
                             i["file"],i["line"]))
    cap=min(limit,10)
    return items[:cap], len(items)>cap


_REFERENCE_MODULE = None


def installed_reference_catalog():
    """Load only the installed sibling catalog, never user-supplied checkout code."""
    global _REFERENCE_MODULE
    if _REFERENCE_MODULE is None:
        path=Path(__file__).resolve().parents[2]/"gmc-forge"/"scenarios"/"reference_catalog.py"
        spec=importlib.util.spec_from_file_location("_gmc_context_reference_catalog",path)
        if spec is None or spec.loader is None:
            raise ValueError("installed scenario catalog unavailable")
        module=importlib.util.module_from_spec(spec)
        spec.loader.exec_module(module)
        _REFERENCE_MODULE=module
    return _REFERENCE_MODULE


def compact_primary_records(records):
    count=0
    for record in records:
        if "criterion" in record:
            record.pop("text",None)
            record.pop("partial",None)
            count+=1
    return count


def _todo_snapshot(repo, task_ids, limit, *, scenarios=False):
    if type(scenarios) is not bool:
        raise ValueError("scenarios must be boolean")
    if type(task_ids) is not list or not 1<=len(task_ids)<=5:
        raise ValueError("one to five exact task IDs required")
    queries=[clean_query(task) for task in task_ids]
    module=installed_reference_catalog()
    keys=[module.key(query) if scenarios else norm_id(query) for query in queries]
    if len(set(keys))!=len(keys) or (not scenarios and any(not TASK_ID.fullmatch(key) for key in keys)):
        raise ValueError("distinct exact task IDs required")
    if type(limit) is not int or not 1<=limit<=30:
        raise ValueError("limit must be 1..30")
    root=module.Pinned(repo)
    catalog=module.load_catalog() if scenarios else None
    docs=[]
    skipped=[]
    for path in TODOS:
        lines=root.blob(root.sha,path)
        if lines is None:
            skipped.append(path)
        else:
            docs.append((path,"\n".join(lines).encode("utf-8")))
    docs.sort()
    numbered = any(ACCEPT_ID.fullmatch(norm_id(query)) for query in queries)
    accept_blobs, accept_missing, accept_rows, accept_issues, accept_detail_ids = {}, [], {}, {}, set()
    if numbered:
        for path in ACCEPT_SOURCES:
            lines = root.blob(root.sha,path)
            if lines is None:
                accept_missing.append(path)
            else:
                accept_blobs[path] = lines
        locators, issues, accept_detail_ids = acceptance_locators(accept_blobs.get(ACCEPT_INDEX,()),accept_blobs)
        accept_rows = {row["id"]:row for row in locators}
        for issue in issues:
            accept_issues.setdefault(issue["id"],[]).append(issue)
    dirty = sorted(root.dirty(TODOS+ACCEPT_SOURCES if numbered else TODOS))
    shared={"repoSha":root.sha,"scope":("committed task records and registered Git pointers; no semantic route or current acceptance"
                                       if scenarios else "committed task records only; no semantic route or current acceptance"),
            "sourceDocsMissing":skipped,"dirtyDocs":[p for p in dirty if p in TODOS],"workingTreeAudited":False,
            "executionAllowed":False,"currentPass":False}
    cards=[]
    for requested in queries:
        query,refs=module.lookup_at(root,catalog,requested,min(limit,8)) if scenarios else (requested,None)
        key = norm_id(requested)
        numbered_request = ACCEPT_ID.fullmatch(key) is not None
        indexed_or_detail = key in accept_rows or key in accept_issues or key in accept_detail_ids
        # A previously registered scenario-only alias remains available for
        # navigation when there is no corresponding active/indexed detail.
        # It never certifies the numbered ID (dispatch requires exact identity).
        is_acceptance = numbered_request and (indexed_or_detail or norm_id(query)==key)
        card_shared = shared
        if numbered_request:
            card_shared = dict(shared,sourceDocsMissing=skipped+accept_missing,dirtyDocs=dirty)
        if is_acceptance:
            # Always preserve the explicit numbered ID; a registered scenario
            # alias is a pointer only, not a substitute canonical task.
            query = key
            records,links,details,warnings = [],[],[],[]
            if query in accept_issues:
                warnings.extend(issue["reason"] for issue in accept_issues[query])
            elif query in accept_rows:
                locator = accept_rows[query]
                records,links,details,warnings = acceptance_card_record(locator,accept_blobs[locator["file"]],limit)
                # Same literal ID in another active queue is ambiguous, not a
                # license to combine unrelated criteria into this reservation.
                other,_,_,_ = parse_primary_records(docs,query,limit)
                if other:
                    warnings.append("acceptance ID also has an exact record in another queue")
            elif query in accept_detail_ids:
                warnings.append("acceptance detail has no registered index entry")
        else:
            if not TASK_ID.fullmatch(norm_id(query)):
                raise ValueError("exact task ID or uniquely registered scenario variant required")
            records,links,details,warnings=parse_primary_records(docs,query,limit)
        task=summary(query,records,clipped=bool(card_shared["sourceDocsMissing"]) or "exact task records capped" in warnings)
        if is_acceptance and warnings:
            task["resolution"]="acceptance locator or card requires review"

        omissions=compact_primary_records(records)
        card=dict(card_shared,task=task,records=records,linkedReferences=links,sectionDetails=details,
                  notes=warnings,truncated=bool(card_shared["sourceDocsMissing"] or warnings),
                  presentation={"rawRecordsOmitted":omissions,"fullContextAvailable":True})
        if refs is not None:
            refs=module.enrich_refs(root,catalog,requested,query,refs,card)
            card["scenarioReferences"]=refs
            if requested!=query:
                card["requestedTaskId"]=requested
            card["truncated"] |= any(refs.get(k,False) for k in ("entryReferencesTruncated","variantCandidatesTruncated","candidateIdsTruncated"))
        cards.append(fit(card,("records","linkedReferences","sectionDetails")))
    if root.git(root.root,"rev-parse","--verify","HEAD").strip()!=root.sha:
        raise ValueError("HEAD changed while reading TODO cards; retry")
    # Mixed batches preserve individual source coverage/dirty state exactly.
    shared={k:v for k,v in shared.items() if all(card.get(k)==v for card in cards)}
    return shared,cards


def todo_card(repo,task_id,limit=8,*,scenarios=False):
    """Exact committed TODO record, optionally with registered pointers; no graph or execution."""
    _, cards=_todo_snapshot(repo,[task_id],limit,scenarios=scenarios)
    return cards[0]


def todo_cards(repo,task_ids,limit=8,*,scenarios=False):
    """One pinned Git read for several distinct IDs, with exact individual card payloads."""
    shared,cards=_todo_snapshot(repo,task_ids,limit,scenarios=scenarios)
    result=dict(shared,cards=[{k:v for k,v in card.items() if k not in shared} for card in cards],
                sharedFields=list(shared),count=len(cards),truncated=any(card["truncated"] for card in cards))
    if scenarios:result["scenarioReuseGroups"]=installed_reference_catalog().reuse_groups(cards)
    return result


def scenario_semantic_entries(index, attachment, limit):
    """Join exact registered source coordinates onto the existing graph; no guessed dispatch."""
    pins=attachment.get("entryReferences", ())
    if not pins:
        return []
    coords={(p["file"],p["line"]) for p in pins if p.get("resolution")=="resolved"}
    matches={key:{} for key in coords}
    source_ready=attachment.get("status")=="POINTERS_RESOLVED"
    if source_ready:
        for d in index.get("definitions", ()):
            key=(d.get("file"),d.get("line"))
            if key in matches and d.get("id"):
                matches[key].setdefault(d["id"],d)
    graph=None
    rows=[]
    for p in pins:
        row={k:p[k] for k in ("file","line") if k in p}
        row.update(resolution="unresolved",directCalls=[],truncated=False)
        candidates=matches.get((p.get("file"),p.get("line")),{})
        if not source_ready:
            row["reason"]="registered source/history pointers blocked"
        elif len(candidates)!=1:
            row["reason"]="no unique indexed definition at exact pinned coordinate"
        else:
            d=next(iter(candidates.values()))
            row.update(resolution="indexed declaration",symbolId=d["id"],kind=d.get("kind"),
                       evidence="exact pinned Git line + Roslyn definition")
            if str(d.get("kind","")).casefold()=="method":
                if graph is None:
                    graph=Graph(index)
                edges,cut=graph.path({d["id"]},depth=1,limit=min(limit,8))
                # A partial method's other declaration/body must not be presented
                # as the call site for this exact source pin.
                row["directCalls"]=[e for e in edges if e.get("file")==p["file"]]
                row["truncated"]=cut or len(row["directCalls"])<len(edges)
                row["callScope"]="bounded attributed direct Roslyn calls only; missing edges are not absence"
            else:
                row["reason"]="non-method declaration; no invocation inferred"
        rows.append(row)
    return rows

def context_pack(repo, index, task_id, limit=20, *, verifiedRepoSha=None, brief=False):
    """Read the exact task source plus selected rules and the same route evidence as task_context."""
    if type(brief) is not bool:
        raise ValueError("brief must be boolean")
    requested=clean_query(task_id)
    query=requested
    module=None
    reference=None
    attachment=None
    try:
        module=installed_reference_catalog()
        catalog=module.load_catalog()
        matches=module.select(catalog,requested)
        if len(matches)==1:
            reference=matches[0]
            # Historical/variant aliases are explicit catalog mappings. Current task
            # status still comes only from the canonical exact active TODO record.
            query=reference["contextId"]
        elif len(matches)>1:
            attachment={"status":"AMBIGUOUS_VARIANT","candidateIds":[r["variantId"] for r in matches[:5]],
                        "executionAllowed":False,"currentPass":False}
        else:
            attachment=module.describe_context_variants(catalog,requested,bounded_int(limit,30))
    except (ValueError,OSError,ImportError):
        attachment={"status":"CATALOG_UNAVAILABLE","executionAllowed":False,"currentPass":False}
    if not TASK_ID.fullmatch(norm_id(query)):
        raise ValueError("context expects one task ID or an exact registered scenario variant; use route search for keywords")
    limit=bounded_int(limit,30)
    route=task_context(repo,index,norm_id(query),limit=limit,verifiedRepoSha=verifiedRepoSha)
    root=Repo(repo,index,verifiedRepoSha=verifiedRepoSha)
    if root.sha != route["repoSha"]:
        raise ValueError("HEAD changed between route and context; retry")
    records, links, details, warnings=primary_records(root,query,limit)
    rules,rules_clipped=rule_pack(root,query,records,limit)
    coords={(r["file"],r["line"]) for r in records}
    route["mentions"]=[v for v in route.pop("todo",[]) if (v["file"],v["line"]) not in coords]
    route["task"]=summary(query,records,clipped="exact task records capped" in warnings)
    if reference is not None:
        route["requestedTaskId"]=requested
        route["task"]["scope"]="current canonical TODO only; not a current PASS for the registered variant"
        try:
            # One semantic task_context above. Reuse its verified repo checkout and
            # the same exact Git-literal locator as standalone verify_plan.
            attachment=module.resolve_references(module.Pinned.from_route_repo(root),reference,
                                                 compact=True,limit=min(limit,8))
        except (ValueError,OSError):
            attachment={"variantId":reference["variantId"],"status":"UNRESOLVED_REFERENCE",
                        "executionAllowed":False,"currentPass":False}
    if attachment is not None:
        route["scenarioReferences"]=attachment
        if attachment.get("entryReferences"):
            route["scenarioSemanticEntries"]=scenario_semantic_entries(index,attachment,limit)
            route["truncated"] |= any(row["truncated"] for row in route["scenarioSemanticEntries"])
        route["truncated"] |= bool(attachment.get("entryReferencesTruncated") or attachment.get("variantCandidatesTruncated"))
    route["records"]=records
    route["rules"]=rules
    route["linkedReferences"]=links
    route["sectionDetails"]=details
    for note in warnings+root.notes:
        if note not in route["notes"] and len(route["notes"])<12:
            route["notes"].append(note)
    route["truncated"] |= bool(warnings) or rules_clipped or bool(root.notes)
    route["proofBoundary"]="Only source literals and semantic route candidates; no test/SQL/acceptance run. The Roslyn engine does not index test projects."
    route["missingEvidence"]={
        "actualAcceptance":"not verified by this helper",
        "tests":"no Roslyn test-project edges; exact registered test/runner pointers if matched, no test execution",
        "route":"see candidate sites/symbols/calls; empty or partial means not established"
    }
    if brief:
        # Do not change declared status, primary evidence, semantic coverage or scenario pointers.
        # Drop only the repeated raw row when the parsed criterion is available; keep its
        # exact file/line and parsed residual, and explicitly indicate omissions.
        raw_rows=compact_primary_records(route["records"])
        mentions = len(route["mentions"])
        route["mentions"] = route["mentions"][:3]
        route["presentation"] = {"mode":"brief","rawRecordsOmitted":raw_rows,
                                 "additionalMentionsOmitted":max(0, mentions-3),
                                 "fullAvailable":True}
    root.ensure_current_head()
    return fit(route,("mentions","records","rules","linkedReferences","sectionDetails","sites","calls","symbols","scenarioSemanticEntries"))


if __name__=="__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    cli=argparse.ArgumentParser(description=__doc__)
    cli.add_argument("task_id")
    cli.add_argument("--repo",required=True,type=Path)
    cli.add_argument("--index",required=True,type=Path)
    cli.add_argument("--limit",type=int,default=20)
    cli.add_argument("--brief",action="store_true")
    args=cli.parse_args()
    try:
        index=json.loads(args.index.read_text(encoding="utf-8-sig"))
        print(json.dumps(context_pack(args.repo,index,args.task_id,args.limit,brief=args.brief),ensure_ascii=False,separators=(",",":")))
    except (ValueError,KeyError,OSError) as exc:
        cli.exit(1,str(exc)+"\n")
