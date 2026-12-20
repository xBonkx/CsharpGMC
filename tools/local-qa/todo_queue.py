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

SECTIONS = {
    "Визуальный паритет", "Быстродействие", "Контекстные меню",
    "Функциональные дефекты",
}
CLOSED = {"DONE", "N/A", "DUPLICATE"}
STATES = CLOSED | {
    "CODE READY", "PARTIAL", "BLOCKED", "NOT STARTED", "IN PROGRESS", "UNVERIFIED",
}
PRIORITY = {"P0": 0, "P1": 1, "P2": 2, "P3": 3}
ID = r"[A-Z][A-Z0-9]*(?:-[A-Z0-9]+)+"
MASTER_ROW = re.compile(r"^\|\s*\[(" + ID + r")\]\(")
PACK_ID = re.compile(r"\[(" + ID + r")\]\([^\n)]*MASTER_TODO\.md(?:#L\d+)?\)")
GROUP = re.compile(r"^### (\d+)\. (.*?) \(\d+\)$")


def read_master(source):
    rows = {}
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
        fields = line.strip("|").split(" | ")
        if len(fields) >= 4 and re.fullmatch(r"DONE \d{2}\.\d{2}\.\d{4}", fields[3]):
            fields[3] = "DONE"
        if len(fields) < 4 or fields[3] not in STATES or fields[1] not in PRIORITY:
            raise ValueError(f"{task}: не распознаны приоритет и статус в MASTER")
        if task in rows:
            raise ValueError(f"{task}: повтор в MASTER")
        rows[task] = (fields[1], fields[3], fields[2], fields[5].strip() if len(fields) > 5 else "")
    if seen != SECTIONS or not rows:
        raise ValueError("Не найдены все четыре основных раздела MASTER")
    return rows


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


def summarize(rows, groups, requested_family=None):
    active = {task: data for task, data in rows.items() if data[1] not in CLOSED}
    mapped = {task for _, ids in groups.values() for task in ids}
    details = []
    for number, (name, ids) in groups.items():
        current = [task for task in ids if task in active]
        ready = sorted(
            (task for task in current if active[task][1] == "CODE READY"),
            key=lambda task: PRIORITY[active[task][0]],
        )
        prefix = requested_family or (family(ready[0]) if ready else None)
        ready = [task for task in ready if family(task) == prefix]
        details.append({
            "number": number, "name": name, "open": len(current),
            "counts": dict(Counter(active[task][1] for task in current)),
            "candidates": [
                {"id": task, "priority": active[task][0], "title": active[task][2],
                 "remaining": active[task][3]}
                for task in ready[:3]
            ],
        })
    return {
        "open": len(active), "counts": dict(Counter(data[1] for data in active.values())),
        "groups": details, "unmapped": sorted(active.keys() - mapped),
        "unknown": sorted(mapped - rows.keys()),
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=Path(__file__).resolve().parents[2])
    parser.add_argument("--group", type=int, help="Детали одной группы вместо сводки")
    parser.add_argument("--family", help="Связанная серия, например NAV, CTX или PERF")
    parser.add_argument("--json", action="store_true", help="Машиночитаемый результат")
    args = parser.parse_args()
    docs = args.root / "docs"
    try:
        source = (docs / "MASTER_TODO.md").read_text(encoding="utf-8-sig")
        if "](MASTER_DONE.md)" in source:
            source += "\n" + (docs / "MASTER_DONE.md").read_text(encoding="utf-8-sig")
        rows = read_master(source)
        groups = read_groups((docs / "EXECUTION_TODO_20261128.md").read_text(encoding="utf-8-sig"))
        result = summarize(rows, groups, args.family.upper() if args.family else None)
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
    print("Кандидаты CODE READY. Перед работой сверить критерии и текущий проход.")
    for group in result["groups"]:
        if not group["open"] and args.group is None:
            continue
        choices = ", ".join(f"{row['id']} ({row['priority']})" for row in group["candidates"])
        print(f"{group['number']:>2}. {group['name']} — {group['open']}: {choices or 'нет CODE READY'}")
        if args.group is not None:
            for row in group["candidates"]:
                print(f"    {row['id']}: {row['title']}")
                if row["remaining"] and row["remaining"] != "—":
                    print(f"      Остаток: {row['remaining']}")
    for key, label in (("unmapped", "Без группы"), ("unknown", "Из группы отсутствуют в MASTER")):
        if result[key]:
            print(f"{label}: {', '.join(result[key])}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
