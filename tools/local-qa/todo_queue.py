"""Read-only view of the four active MASTER_TODO sections.

Run from the checkout: python tools/local-qa/todo_queue.py
For a specific fixture: python tools/local-qa/todo_queue.py --group 7 --family NAV
"""
import argparse
from collections import Counter
import json
from pathlib import Path
import re
import sys

SECTION_SOURCES = {
    "Визуальный паритет": "UI_VISUAL_TODO_20261124.md",
    "Быстродействие": "PERFORMANCE_TODO_20261124.md",
    "Контекстные меню": "CONTEXT_MENU_TODO_20261124.md",
    "Функциональные дефекты": "FUNCTIONAL_BUG_TODO_20261124.md",
}
SECTIONS = set(SECTION_SOURCES)
CLOSED = {"DONE", "N/A", "DUPLICATE"}
STATES = CLOSED | {
    "CODE READY", "PARTIAL", "BLOCKED", "NOT STARTED", "IN PROGRESS", "UNVERIFIED",
}
PRIORITY = {"P0": 0, "P1": 1, "P2": 2, "P3": 3}
MODES = {"acceptance": {"CODE READY"},
         "development": {"PARTIAL", "NOT STARTED", "IN PROGRESS", "UNVERIFIED"}}
ID = r"[A-Z][A-Z0-9]*(?:-[A-Z0-9]+)+"
MASTER_ROW = re.compile(r"^\|\s*\[(" + ID + r")\]\(")
PACK_ID = re.compile(r"\[(" + ID + r")\]\([^\n)]*MASTER_TODO\.md(?:#L\d+)?\)")
GROUP = re.compile(r"^### (\d+)\. (.*?) \(\d+\)$")


def _read_master(source):
    rows = {}
    sections = {name: {} for name in SECTION_SOURCES}
    seen = set()
    section = ""
    for line in source.splitlines():
        if line.startswith("## "):
            section = line[3:]
            if section in SECTIONS:
                seen.add(section)
        match = MASTER_ROW.match(line) if section in SECTIONS else None
        if not match:
            continue
        task = match[1]
        fields = [field.strip() for field in line.strip("|").split(" | ")]
        if len(fields) >= 4 and re.fullmatch(r"DONE \d{2}\.\d{2}\.\d{4}", fields[3]):
            fields[3] = "DONE"
        if len(fields) < 4 or fields[3] not in STATES or fields[1] not in PRIORITY:
            raise ValueError(f"{task}: не распознаны приоритет и статус в MASTER")
        if task in rows:
            raise ValueError(f"{task}: повтор в MASTER")
        rows[task] = (fields[1], fields[3], fields[2], fields[5].strip() if len(fields) > 5 else "")
        sections[section][task] = rows[task]
    if seen != SECTIONS or not rows:
        raise ValueError("Не найдены все четыре основных раздела MASTER")
    return rows,sections


def read_master(source):
    return _read_master(source)[0]


def read_groups(source):
    groups = {}
    entered = False
    group = None
    ids = set()
    for line in source.splitlines():
        if line.startswith("## "):
            if entered:
                break
            entered = line.startswith("## Очередь совместной приёмки")
        if not entered:
            continue
        match = GROUP.match(line)
        if match:
            group = int(match[1])
            if group in groups:
                raise ValueError(f"Группа {group}: номер повторяется")
            groups[group] = (match[2], [])
        if group is not None:
            for task in PACK_ID.findall(line):
                if task in ids:
                    raise ValueError(f"{task}: повтор в маршрутах приёмки")
                ids.add(task)
                groups[group][1].append(task)
    if not groups or any(not ids for _, ids in groups.values()):
        raise ValueError("Не найдены группы или ID в рабочем TODO")
    return groups


def family(task):
    return re.sub(r"-?(?:\d+|[A-Z]\d+)$", "", task)


def queue_membership(rows, groups):
    """One authority for active MASTER IDs and their acceptance-group membership."""
    active = {task: data for task, data in rows.items() if data[1] not in CLOSED}
    mapped = {task for _, ids in groups.values() for task in ids}
    return active,mapped


def audit_queue_coverage(master, execution, limit=12):
    """Exact membership review, independent of status mirrors or historical proof."""
    if type(limit) is not int or not 1<=limit<=50:
        raise ValueError("limit must be 1..50")
    rows,groups=read_master(master),read_groups(execution)
    active,mapped=queue_membership(rows,groups)
    if any(len(task)>80 for task in rows.keys()|mapped):
        raise ValueError("unsupported task identifier")
    unmapped=sorted(active.keys()-mapped)
    unknown=sorted(mapped-rows.keys())
    closed=sorted((mapped&rows.keys())-active.keys())
    cap=min(limit,12)
    return {"status":"REVIEW_REQUIRED" if unmapped or unknown or closed else "COVERAGE_COMPLETE",
            "counts":{"groups":len(groups),"open":len(active),"mappedOpen":len(active.keys()&mapped),
                      "unmappedOpen":len(unmapped),"unknownGroupIds":len(unknown),"closedMapped":len(closed)},
            "unmappedOpen":[{"id":task,"priority":active[task][0],"status":active[task][1]} for task in unmapped[:cap]],
            "unknownGroupIds":unknown[:cap],"closedMapped":closed[:cap],
            "truncated":any(len(items)>cap for items in (unmapped,unknown,closed)),
            "executionAllowed":False,"currentPass":False,
            "boundary":"Review exact membership only; no automatic regrouping, deletion, claim or acceptance."}


def summarize(rows, groups, requested_family=None, *, mode="acceptance"):
    if mode not in MODES:
        raise ValueError("mode must be acceptance or development")
    active,mapped=queue_membership(rows,groups)
    details = []
    for number, (name, ids) in groups.items():
        current = [task for task in ids if task in active]
        ready = sorted(
            (task for task in current if active[task][1] in MODES[mode]),
            key=lambda task: PRIORITY[active[task][0]],
        )
        eligible_families=dict(sorted(Counter(family(task) for task in ready).items()))
        prefix = requested_family or (family(ready[0]) if ready else None)
        ready = [task for task in ready if family(task) == prefix]
        details.append({
            "number": number, "name": name, "open": len(current),
            "counts": dict(Counter(active[task][1] for task in current)),
            "candidateFamily": prefix,
            "eligibleFamilies": eligible_families,
            "candidateCount": len(ready),
            "candidates": [
                {"id": task, "priority": active[task][0], "status": active[task][1],
                 "title": active[task][2], "remaining": active[task][3]}
                for task in ready[:3]
            ],
        })
    unmapped=sorted(active.keys()-mapped)
    ungrouped=sorted((task for task in unmapped if active[task][1] in MODES[mode]
                      and (requested_family is None or family(task)==requested_family)),
                     key=lambda task:(PRIORITY[active[task][0]],task))
    return {
        "mode":mode, "open": len(active), "counts": dict(Counter(data[1] for data in active.values())),
        "groups": details, "unmapped": unmapped,
        "unknown": sorted(mapped - rows.keys()),
        "unmappedCandidateCount":len(ungrouped),
        "unmappedCandidates":[{"id":task,"priority":active[task][0],"status":active[task][1]} for task in ungrouped[:3]],
        "unmappedCandidatesTruncated":len(ungrouped)>3,
    }


def audit_master_totals(source):
    """Compare only explicit, uniquely identified aggregate mirrors with canonical rows."""
    rows,sections=_read_master(source)
    active={task:data for task,data in rows.items() if data[1] not in CLOSED}
    states=Counter(data[1] for data in rows.values())
    lines=source.splitlines()
    result={"checked":0,"absent":0,"unverified":0,"issues":[]}
    def compare(line,field,declared,observed):
        result["checked"]+=1
        if declared!=observed:
            result["issues"].append({"line":line,"field":field,"declared":declared,"observed":observed})
    prose=re.compile(r"^\*\*Открыто (\d+), из них (\d+) CODE READY и (\d+) в других статусах\.\*\*")
    matches=[(i,m) for i,l in enumerate(lines,1) if (m:=prose.match(l))]
    if len(matches)==1:
        line,m=matches[0]
        for field,reported,expected in zip(("open","code_ready","other_open"),map(int,m.groups()),
                (len(active),states["CODE READY"],len(active)-states["CODE READY"])):
            compare(line,"open_summary."+field,reported,expected)
    else:
        result["absent" if not matches else "unverified"]+=1
    def cells(line):
        return [v.strip() for v in line.strip("|").split("|")] if line.startswith("|") and line.endswith("|") else []
    def aggregate(header,total_expected,name,section_expected):
        starts=[i for i,l in enumerate(lines) if cells(l)==header]
        if len(starts)!=1:
            result["absent" if not starts else "unverified"]+=1
            return
        expected={"**Всего**":(name,total_expected),**section_expected}
        matched={label:[] for label in expected}
        for i in range(starts[0]+1,len(lines)):
            row=cells(lines[i])
            if not row:
                break
            if row[0] in matched:
                matched[row[0]].append((i+1,row))
        for label,(field_prefix,values) in expected.items():
            candidates=matched[label]
            # Missing optional section rows are not assertions. An ambiguous
            # or malformed exact row must never be treated as verified.
            if not candidates and label!="**Всего**":
                result["absent"]+=1
                continue
            if (len(candidates)!=1 or len(candidates[0][1])!=len(header) or
                    not all(re.fullmatch(r"\d+",v) for v in candidates[0][1][1:])):
                result["unverified"]+=1
                continue
            line,row=candidates[0]
            for field,reported,observed in zip(header[1:],map(int,row[1:]),values):
                compare(line,field_prefix+"."+field,reported,observed)
    states_order=["UNVERIFIED","PARTIAL","CODE READY","DONE","NOT STARTED","BLOCKED","IN PROGRESS","DUPLICATE","N/A"]
    def status_counts(section_rows):
        counts=Counter(data[1] for data in section_rows.values())
        return [len(section_rows),*(counts[state] for state in states_order)]
    def priority_counts(section_rows):
        counts=Counter(data[0] for data in section_rows.values() if data[1] not in CLOSED)
        return [counts["P0"],counts["P1"],counts["P2"],sum(counts.values())]
    aggregate(["Источник","Всего",*states_order],status_counts(rows),"status_total",{
        f"[{file}]({file})":("status_section."+file,status_counts(sections[section]))
        for section,file in SECTION_SOURCES.items()})
    aggregate(["Раздел","P0 открыто","P1 открыто","P2 открыто","Осталось"],
              priority_counts(rows),"priority_total",{
                  section:("priority_section."+section,priority_counts(section_rows))
                  for section,section_rows in sections.items()})
    return result


def pinned_summary(root, mode="development", group=None, requested_family=None):
    """Same parser on exact committed Git docs; overview or one bounded group."""
    if mode not in MODES:
        raise ValueError("mode must be acceptance or development")
    if group is not None and (type(group) is not int or group<1 or group>99):
        raise ValueError("group must be 1..99")
    if requested_family is not None:
        if not isinstance(requested_family,str) or not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9-]{0,31}",requested_family):
            raise ValueError("one exact task family required")
        requested_family=requested_family.upper()
    paths=("docs/MASTER_TODO.md","docs/EXECUTION_TODO_20261128.md")
    blobs=[root.blob(root.sha,path) for path in paths]
    if any(blob is None for blob in blobs):
        raise ValueError("required committed TODO source missing or unsupported")
    rows=read_master("\n".join(blobs[0]))
    groups=read_groups("\n".join(blobs[1]))
    if group is not None and group not in groups:
        raise ValueError("unknown TODO group")
    result=summarize(rows,groups,requested_family,mode=mode)
    if group is not None:
        result["groups"]=[g for g in result["groups"] if g["number"]==group]
    for g in result["groups"]:
        for candidate in g["candidates"]:
            if group is None:
                # The exact ID is enough to request the full context later.
                candidate.pop("title")
                candidate.pop("remaining")
            else:
                clipped=[]
                for field in ("title","remaining"):
                    if len(candidate[field])>400:
                        candidate[field]=candidate[field][:400]
                        clipped.append(field)
                if clipped:
                    candidate["truncatedFields"]=clipped
    result.update(repoSha=root.sha,scope="four committed product TODO sections, not Forge or S-01 queue",
                  workingTreeAudited=False,dirtyDocs=sorted(root.dirty(paths)),
                  detailsIncluded=group is not None,
                  selectionBoundary="Declared statuses are review candidates, not authorization or current acceptance. Confirm scope/claims and exact criteria.",
                  executionAllowed=False,currentPass=False)
    if root.git(root.root,"rev-parse","--verify","HEAD").strip()!=root.sha:
        raise ValueError("HEAD changed while reading TODO queue; retry")
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=Path(__file__).resolve().parents[2])
    parser.add_argument("--group", type=int, help="Детали одной группы вместо сводки")
    parser.add_argument("--family", help="Связанная серия, например NAV, CTX или PERF")
    parser.add_argument("--mode", choices=sorted(MODES), default="acceptance", help="Кандидаты приёмки или разработки")
    parser.add_argument("--json", action="store_true", help="Машиночитаемый результат")
    args = parser.parse_args()
    docs = args.root / "docs"
    try:
        source = (docs / "MASTER_TODO.md").read_text(encoding="utf-8-sig")
        rows = read_master(source)
        groups = read_groups((docs / "EXECUTION_TODO_20261128.md").read_text(encoding="utf-8-sig"))
        result = summarize(rows, groups, args.family.upper() if args.family else None, mode=args.mode)
        if args.group is not None and args.group not in groups:
            raise ValueError(f"Неизвестная группа {args.group}")
    except (ValueError, OSError) as exc:
        parser.exit(2, f"{exc}\n")

    if args.group is not None:
        result["groups"] = [group for group in result["groups"] if group["number"] == args.group]
    if args.json:
        print(json.dumps(result, ensure_ascii=True, indent=2))
        return 0
    print(f"Открыто: {result['open']}. " + ", ".join(
        f"{status}: {count}" for status, count in sorted(result["counts"].items())
    ))
    print(("Кандидаты CODE READY." if args.mode=="acceptance" else "Кандидаты разработки, статус не означает допуск.") + " Перед работой сверить критерии и текущий проход.")
    for group in result["groups"]:
        if not group["open"] and args.group is None:
            continue
        choices = ", ".join(f"{row['id']} ({row['priority']})" for row in group["candidates"])
        print(f"{group['number']:>2}. {group['name']} — {group['open']}: {choices or ('нет CODE READY' if args.mode=='acceptance' else 'нет кандидатов')}")
        if args.group is not None:
            for row in group["candidates"]:
                print(f"    {row['id']}: {row['title']}")
                if row["remaining"] and row["remaining"] != "—":
                    print(f"      Остаток: {row['remaining']}")
    if result["unmappedCandidates"]:
        choices=", ".join(f"{row['id']} ({row['priority']}, {row['status']})" for row in result["unmappedCandidates"])
        print(f"Кандидаты без группы (обзор, всего {result['unmappedCandidateCount']}): {choices}")
    for key, label in (("unmapped", "Без группы"), ("unknown", "Из группы отсутствуют в MASTER")):
        if result[key]:
            print(f"{label}: {', '.join(result[key])}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
