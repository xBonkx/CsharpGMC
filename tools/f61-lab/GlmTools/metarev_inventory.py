"""Inventory of SQL Server writers for the meta.rev map (read-only source analysis, no SQL).

Usage: python -I metarev_inventory.py <baseline-src-root> <out-dir>

For every C# file under the given source root (bin/obj excluded) it finds
  * transaction starts (BeginTransaction ...),
  * revision lock calls (SqlServerDatabase.LockRevision / private LockRevision wrappers / the raw
    "WITH (UPDLOCK, HOLDLOCK) ... [key]=N'rev'" statement),
  * revision bumps (BumpPositionRevision / a direct UPDATE of dbo.meta ... rev),
and attributes each site to its enclosing method. For a locked method it lists the tables the
method's own SQL writes to (INSERT/UPDATE/DELETE/MERGE/SET IDENTITY_INSERT targets) and whether
the method bumps the revision itself. Calls to other helpers are NOT followed: the tables column is
a lower bound, to be checked by reading the method.
Output: writers.csv (one row per method) and summary.txt.
"""
import csv
import os
import re
import sys

root, out = sys.argv[1], sys.argv[2]
os.makedirs(out, exist_ok=True)

LOCK = re.compile(r"\bLockRevision\(|WITH \(UPDLOCK, ?HOLDLOCK\) WHERE \[key\] ?= ?N'rev'|meta WITH \(UPDLOCK, ?HOLDLOCK\) WHERE \[key\] ?= ?N'rev'", re.I)
TX = re.compile(r"BeginTransaction\(([^)]*)\)")
BUMP = re.compile(r"BumpPositionRevision\(|UPDATE dbo\.meta SET \[value\]=@\w+ WHERE \[key\]=N'rev'", re.I)
WRITE = re.compile(r"(?:INSERT(?: INTO)?|UPDATE|DELETE(?: FROM)?|MERGE INTO|IDENTITY_INSERT)\s+(?:dbo\.|\[)(\w+)", re.I)
METHOD = re.compile(r"^ {4,12}(?:public|private|internal|protected)\s+(?:static\s+)?(?:async\s+)?(?:[\w<>\[\],?.? ()]+?)\s+(\w+)\s*\(", re.M)
METHOD_INDENT = re.compile(r"^( +)(?:public|private|internal|protected)\s", re.M)


def enclosing(lines, index):
    """Name of the method that contains lines[index] (nearest declaration above with smaller indent)."""
    indent = len(lines[index]) - len(lines[index].lstrip())
    best = None
    for i in range(index, -1, -1):
        m = METHOD_INDENT.match(lines[i])
        if m and lines[i].lstrip().startswith(("if ", "for ", "foreach ", "while ", "using ", "else", "catch", "try")):
            continue
        if m and len(m.group(1)) < indent:
            name = METHOD.match(lines[i])
            best = name.group(1) if name and name.start() == 0 else lines[i].strip()[:60]
            break
        if m and i != index and len(m.group(1)) == indent and METHOD.match(lines[i]):
            best = METHOD.match(lines[i]).group(1)
            break
    return best or "?"


rows = []
for directory, dirs, files in os.walk(root):
    dirs[:] = [d for d in dirs if d not in ("bin", "obj", ".vs")]
    for name in files:
        if not name.endswith(".cs"):
            continue
        path = os.path.join(directory, name)
        with open(path, encoding="utf-8-sig", errors="replace") as handle:
            lines = handle.read().split("\n")
        text = "\n".join(lines)
        if "BeginTransaction" not in text and not LOCK.search(text):
            continue
        methods = {}
        for i, line in enumerate(lines):
            for pattern, kind in ((TX, "tx"), (LOCK, "lock"), (BUMP, "bump")):
                for m in pattern.finditer(line):
                    key = enclosing(lines, i)
                    entry = methods.setdefault(key, {"lines": set(), "tx": set(), "lock": 0, "bump": 0, "tables": set(), "rawlock": 0})
                    entry[kind] = entry[kind] + 1 if kind != "tx" else entry["tx"] | {m.group(1).strip()} if kind == "tx" else entry["tx"]
                    entry["lines"].add(i + 1)
                    if "UPDLOCK" in m.group(0):
                        entry["rawlock"] += 1
        # Tables written by each method body (text from its first line to the next method declaration).
        starts = sorted((min(v["lines"]), k) for k, v in methods.items())
        for n, (first, key) in enumerate(starts):
            last = starts[n + 1][0] - 1 if n + 1 < len(starts) else len(lines)
            body = "\n".join(lines[max(0, first - 40):last])
            methods[key]["tables"] = sorted({m.group(1) for m in WRITE.finditer(body)})
        for key, v in methods.items():
            rel = os.path.relpath(path, root).replace(os.sep, "/")
            rows.append({
                "file": rel, "method": key, "line": min(v["lines"]),
                "tx": ";".join(sorted(t for t in v["tx"] if t)) or "",
                "lock": v["lock"], "raw_lock_stmt": v["rawlock"], "bump": v["bump"],
                "writes_tables": ",".join(v["tables"]),
            })

rows.sort(key=lambda r: (r["file"], r["line"]))
with open(os.path.join(out, "writers.csv"), "w", newline="", encoding="utf-8") as handle:
    writer = csv.DictWriter(handle, fieldnames=list(rows[0].keys()))
    writer.writeheader()
    writer.writerows(rows)

locked = [r for r in rows if r["lock"]]
unlocked_tx = [r for r in rows if r["tx"] and not r["lock"]]
summary = [
    "files with a transaction or a revision lock: %d" % len({r["file"] for r in rows}),
    "methods with a revision lock: %d (in %d files)" % (len(locked), len({r["file"] for r in locked})),
    "methods that start a transaction without a revision lock in the same method: %d" % len(unlocked_tx),
    "locked methods that do not bump the revision in the same method: %d" % sum(1 for r in locked if not r["bump"]),
    "",
    "## Transaction without a revision lock in the same method (check each: read-only tx, helper lock, or a bypass writer)",
]
summary += ["%s:%s %s tx=[%s] writes=%s" % (r["file"], r["line"], r["method"], r["tx"], r["writes_tables"] or "-") for r in unlocked_tx]
summary += ["", "## Locked method without its own revision bump (bump may live in a helper)"]
summary += ["%s:%s %s writes=%s" % (r["file"], r["line"], r["method"], r["writes_tables"] or "-") for r in locked if not r["bump"]]
with open(os.path.join(out, "summary.txt"), "w", encoding="utf-8") as handle:
    handle.write("\n".join(summary) + "\n")
print("\n".join(summary))
