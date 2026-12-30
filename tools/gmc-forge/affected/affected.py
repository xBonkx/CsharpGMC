"""Conservative change-impact candidates from the existing Roslyn graph. Never executes tests."""
from __future__ import annotations

import argparse
import collections
import json
from pathlib import Path, PurePosixPath
import posixpath
import re
import sys
import xml.etree.ElementTree as ET

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parents[1] / "dev-index" / "mcp"))
sys.path.insert(0, str(HERE.parent / "scenarios"))
try:
    from index_store import IndexStore, git, compact, relevant
    from verify_plan import Pinned, load_catalog
finally:
    del sys.path[:2]

FULL_SHA = re.compile(r"(?:[a-f0-9]{40}|[a-f0-9]{64})\Z")
LIMIT_BYTES = 32768
MAX_CHANGED = 500
MAX_SYMBOLS = 1000
MAX_FILES = 400
MAX_DEPTH = 3
MAX_PROJECTS = 128
APP = "src/GmcSmeta.App/GmcSmeta.App.csproj"
CORE = "src/GmcSmeta.Core/GmcSmeta.Core.csproj"
LINK = "tools/launcher/GmcSmeta.Launcher/OfficeRuntimeLaunchProfile.cs"


def safe_path(p):
    return (isinstance(p, str) and 0 < len(p) <= 1024 and "\\" not in p and ":" not in p
            and not any(ord(c) < 32 for c in p)
            and all(part not in ("", ".", "..") for part in p.split("/")))


def clean_checkout(root):
    # No hidden dirty paths under assume-unchanged or skip-worktree/sparse patterns.
    tags = git(root, "ls-files", "-v", "-z").split("\0")
    if any(row and (row[0].islower() or row[0] == "S") for row in tags):
        raise ValueError("Hidden/sparse tracked files prevent an exact clean-checkout comparison.")
    if git(root, "status", "--porcelain=v1", "-z", "--untracked-files=all", "--ignore-submodules=none"):
        raise ValueError("affected requires a clean tracked and non-ignored worktree; commit intended changes first.")
    # An ignored source outside build output can also enter compile globs; do not silently miss it.
    ignored = git(root, "ls-files", "-z", "--others", "--ignored", "--exclude-standard",
                  "--", "src/GmcSmeta.Core", "src/GmcSmeta.App", ":(exclude,glob)**/obj/**",
                  ":(exclude,glob)**/bin/**").split("\0")
    if any(relevant(p) for p in ignored if p):
        raise ValueError("Ignored/untracked indexed source present outside build output.")


def change_list(root, base, head):
    if not FULL_SHA.fullmatch(base) or len(base) != len(head):
        raise ValueError("Use a full lowercase local ancestor commit SHA, not a branch/ref.")
    if git(root, "rev-parse", "--verify", base + "^{commit}").strip() != base:
        raise ValueError("Base must be an exact local commit SHA.")
    try:
        git(root, "merge-base", "--is-ancestor", base, head)
    except ValueError as exc:
        raise ValueError("Base is not a local ancestor of checkout HEAD.") from exc
    raw = git(root, "diff", "--no-ext-diff", "--no-textconv", "--no-renames",
              "--name-status", "-z", base, head, "--").split("\0")
    if raw[-1] != "":
        raise ValueError("Incomplete diff.")
    fields = raw[:-1]
    if len(fields) % 2:
        raise ValueError("Unexpected diff record.")
    changes = []
    for status, path in zip(fields[::2], fields[1::2]):
        # With --no-renames, rename/copy/delete cannot be mistaken for an unchanged symbol.
        if status not in {"A", "M", "D", "T", "U", "X", "B"} or not safe_path(path):
            raise ValueError("Unrecognised diff status or unsafe path.")
        changes.append({"status": status, "file": path})
    return changes


def category(path):
    name = PurePosixPath(path).name.casefold()
    suffix = PurePosixPath(path).suffix.casefold()
    if name in {"directory.build.props", "directory.build.targets", "directory.packages.props",
                "global.json", "packages.lock.json", "nuget.config"} or suffix in {".csproj", ".sln", ".slnx", ".props", ".targets"}:
        return "configuration"
    if suffix == ".sql":
        return "sql"
    if suffix == ".xaml":
        return "xaml"
    if relevant(path) and suffix == ".cs":
        return "indexed_csharp"
    if path.startswith("tests/"):
        return "test"
    if path.startswith(("tools/gmc-forge/", "tools/dev-index/")) or path in {
            "tools/local-qa/todo_queue.py", "tools/local-qa/test_todo_queue.py"}:
        return "tooling"
    # CURRENT_TASK is the required human/agent handoff note, not runtime config.
    if path.startswith("docs/") or name in {"readme.md", "agents.md"} or path=="CURRENT_TASK.md":
        return "documentation"
    if suffix == ".cs":
        return "nonindexed_csharp"
    return "unknown"


def read_projects(root):
    """Literal, tracked ProjectReference candidates only; never run/evaluate MSBuild."""
    files = sorted({p for p in git(root, "ls-files", "-z", "--", "src", "tests", "tools").split("\0")
                    if p.endswith(".csproj") and safe_path(p)})
    if len(files) > MAX_PROJECTS:
        return {}, True
    graph = {p: set() for p in files}
    uncertain = False
    for p in files:
        f = root / p
        try:
            if f.resolve(strict=True) != f or f.stat().st_size > 256 * 1024:
                raise ValueError("unsafe project file")
            raw = f.read_bytes()
            if b"<!DOCTYPE" in raw.upper() or b"<!ENTITY" in raw.upper():
                raise ValueError("unsupported project XML")
            xml = ET.fromstring(raw)
            for entry in xml.iter():
                tag = entry.tag.rsplit("}", 1)[-1]
                if tag in {"Import", "Choose"}:
                    uncertain = True
                if tag != "ProjectReference":
                    continue
                include = entry.get("Include", "").replace("\\", "/")
                if not include or any(c in include for c in ":$@%*?;") or include.startswith("/"):
                    uncertain = True
                    continue
                ref = posixpath.normpath(posixpath.join(posixpath.dirname(p), include))
                if ref not in graph or not safe_path(ref):
                    uncertain = True
                    continue
                graph[p].add(ref)
                if entry.get("Condition"):
                    uncertain = True
        except (OSError, ValueError, ET.ParseError):
            uncertain = True
    return graph, uncertain


def owner_projects(path, projects):
    matches = [p for p in projects if path.startswith(posixpath.dirname(p) + "/")]
    owners = {p for p in matches if len(posixpath.dirname(p)) == max(map(lambda x: len(posixpath.dirname(x)), matches))}
    if path == LINK and APP in projects:
        owners.add(APP)
    return owners


def closure(projects, seeds):
    result = set(seeds)
    for _ in range(len(projects) + 1):
        next_projects = {p for p, refs in projects.items() if refs & result}
        if next_projects <= result:
            return result
        result.update(next_projects)
    raise ValueError("Project dependency closure failed.")


def walk(store, data, changed, unknown, *, symbol_cap=MAX_SYMBOLS, depth_cap=MAX_DEPTH, file_cap=MAX_FILES):
    """One bounded traversal over the already loaded graph. No C# syntax guesses."""
    store._lookups()
    by_id = store.by_id
    seeds = set()
    seen = {}              # id -> (previous id, evidence kind, location)
    hits = {}              # file -> first evidence path to that file
    capped = False

    def hit(file, line, sid, kind, from_id=None):
        nonlocal capped
        if file in hits:
            return
        if len(hits) >= file_cap:
            capped = True
            return
        hits[file] = {"file": file, "line": line, "symbolId": sid, "kind": kind, "fromId": from_id}

    def coord(row):
        store._coordinate(row)

    for d in data["definitions"]:
        if d["file"] in changed:
            coord(d)
            seeds.add(d["id"])
    for table in ("references", "calls"):
        for edge in data[table]:
            if edge["file"] in changed and edge.get("callerId"):
                coord(edge)
                seeds.add(edge["callerId"])
    for sid in sorted(seeds):
        if sid not in by_id:
            raise ValueError("Unknown seeded symbol in semantic index.")
        if len(seen) >= symbol_cap:
            capped = True
            break
        seen[sid] = (None, "changed_file_symbol", None)

    def visit(sid):
        for d in by_id[sid]:
            coord(d)
            previous, kind, location = seen[sid]
            hit(d["file"], d["line"], sid, kind, previous)

    for sid in seen:
        visit(sid)
    frontier = set(seen)
    for depth in range(depth_cap + 1):
        if not frontier:
            break
        # The extra layer detects truncation rather than presenting a depth-limited walk as complete.
        next_ids = {}

        def add(source, target, edge, kind):
            nonlocal capped
            if target not in frontier:
                return
            coord(edge)
            if source is not None and source not in by_id:
                raise ValueError("Unknown endpoint in semantic graph.")
            hit(edge["file"], edge["line"], source or target, kind, target)
            if source is None:
                unknown.add("unattributed_reference")
                return
            if source in seen or source in next_ids:
                return
            if depth >= depth_cap or len(seen) + len(next_ids) >= symbol_cap:
                capped = True
                return
            next_ids[source] = (target, kind, (edge["file"], edge["line"]))

        for edge in data["references"]:
            add(edge.get("callerId"), edge["symbolId"], edge, "reverse_reference")
        for edge in data["calls"]:
            add(edge["callerId"], edge["calleeId"], edge, "reverse_call")
        if "relations" not in data:
            unknown.add("relations_not_indexed")
        for edge in data.get("relations", ()):
            if edge["kind"] not in {"implements", "overrides", "inherits"}:
                raise ValueError("Unknown relation kind in index.")
            add(edge["sourceId"], edge["targetId"], edge, "relation_" + edge["kind"])
            add(edge["targetId"], edge["sourceId"], edge, "relation_" + edge["kind"])
        seen.update(next_ids)
        for sid in next_ids:
            visit(sid)
        frontier = set(next_ids)
    if capped:
        unknown.add("graph_budget_or_depth")
    for path in changed:
        hits.setdefault(path, {"file": path, "line": None, "symbolId": None,
                               "kind": "changed_file", "fromId": None})

    def chain(sid):
        rows = []
        while sid in seen and len(rows) <= depth_cap + 1:
            previous, kind, location = seen[sid]
            rows.append({"kind": kind, "symbolId": sid[:400], "viaFile": location[0] if location else None,
                         "viaLine": location[1] if location else None})
            sid = previous
        return rows

    return seen, hits, chain, len(seeds), capped


class ChangedPointerEvidence:
    """Literal current-locator changes, never an assertion of test coverage."""
    HUNK=re.compile(r"^@@ -\d+(?:,\d+)? \+(\d+)(?:,(\d+))? @@(?:.*)$")
    MAX_PATHS=32
    MAX_MATCHES=128

    def __init__(self,pinned,base,changes,catalog):
        self.pinned=pinned
        self.base=base
        self.status={r["file"]:r["status"] for r in changes}
        self._added={}
        self.anchors={}
        for variant in catalog["scenarios"]:
            for field,key in (("testReference","signature"),("runner","signature"),("taskReference","locator")):
                ref=variant[field]
                self.anchors.setdefault(ref["path"],set()).add(ref[key])

    def added_lines(self,path,source):
        if path in self._added:
            return self._added[path]
        if len(self._added)>=self.MAX_PATHS:
            return set()
        lines=set()
        self._added[path]=lines
        status=self.status[path]
        if status not in {"A","M"}:
            return lines
        # Bound both blobs before reading a zero-context diff. Missing old
        # history, nonregular files or oversized inputs remain file-level review.
        if self.pinned.blob(self.pinned.sha,path,source) is None or (status=="M" and self.pinned.blob(self.base,path,source) is None):
            return lines
        try:
            raw=self.pinned.git(self.pinned.root,"diff","--no-color","--no-ext-diff","--no-textconv","--no-renames",
                                "--unified=0",self.base,self.pinned.sha,"--",":(literal)"+path)
        except (ValueError,OSError,UnicodeError):
            return lines
        current=None
        anchors=self.anchors[path]
        for line in raw.split("\n"):
            line=line.rstrip("\r")
            hunk=self.HUNK.fullmatch(line)
            if hunk:
                current=int(hunk[1]) if int(hunk[2] or 1)>0 else None
            elif line.startswith("diff --git "):
                current=None
            elif current is not None and line.startswith("+"):
                added=line[1:]
                for anchor in anchors:
                    if (added.strip()==anchor if source else anchor in added):
                        lines.add((current,anchor))
                if len(lines)>self.MAX_MATCHES:
                    lines.clear()
                    return lines
                current+=1
            elif current is not None and line.startswith(" "):
                current+=1
        return lines

    def pointer(self,role,reference,resolved):
        path=resolved["file"]
        if path not in self.status:
            return None
        row={"role":role,"file":path,"changeStatus":self.status[path],
             "evidence":"changed_file_review"}
        if resolved["resolution"]!="resolved":
            row["evidence"]="unresolved_current_pointer"
            return row
        row["line"]=resolved["line"]
        source=role!="task"
        anchor=reference["signature" if source else "locator"]
        # Require both the exact committed locator and its literal added line.
        # Body-only changes, line-number shifts and deletion-only hunks stay file-level.
        if (row["line"],anchor) in self.added_lines(path,source):
            row["evidence"]="exact_changed_locator_line"
        return row


def scenario_candidates(pinned, catalog, store, seen, hits, chain, changed, broaden, unknown, pointer_evidence):
    by_id = store.by_id
    result = []
    for scenario in catalog["scenarios"]:
        entry_hits = []
        unresolved = False
        for ref in scenario["entryReferences"]:
            where = pinned.locate(ref, "signature", True)
            if where["resolution"] != "resolved":
                unresolved = True
                continue
            path, line = where["file"], where["line"]
            ids = [sid for sid in seen if any(d["file"] == path and d["line"] == line for d in by_id[sid])]
            if len(ids) == 1:
                entry_hits.append({"file": path, "line": line, "evidence": "exact_reached_symbol", "chain": chain(ids[0])})
            elif path in hits:
                evidence = hits[path]
                entry_hits.append({"file": path, "line": line, "evidence": "changed_or_reached_file",
                                   "chain": chain(evidence["symbolId"])})
        test = pinned.locate(scenario["testReference"], "signature", True)
        runner = pinned.locate(scenario["runner"], "signature", True)
        task = pinned.locate(scenario["taskReference"], "locator")
        if unresolved or any(x["resolution"] != "resolved" for x in (test, runner, task)):
            unknown.add("unresolved_scenario_locator")
        direct_pointers=[row for row in (pointer_evidence.pointer("test",scenario["testReference"],test),
                      pointer_evidence.pointer("runner",scenario["runner"],runner),
                      pointer_evidence.pointer("task",scenario["taskReference"],task)) if row is not None]
        direct_test=bool(direct_pointers)
        if not entry_hits and not direct_test and not broaden:
            continue
        ready = not unresolved and all(x["resolution"] == "resolved" for x in (test, runner, task))
        result.append({"variantId": scenario["variantId"], "contextId": scenario["contextId"],
                       "selection": "direct_or_graph_candidate" if entry_hits or direct_test else "fallback_review",
                       "entries": entry_hits[:3], "directTestOrTaskChange": direct_test,
                       "directPointerEvidence":direct_pointers,
                       "testFile": test["file"], "testLine": test.get("line"), "runnerFlag": scenario["runner"]["flag"],
                       "runnerResolved": ready, "executionAllowed": False, "currentPass": False,
                       "next": "review_existing_verify_plan" if ready else "repair_pinned_locator_before_run"})
    return sorted(result, key=lambda x: (x["selection"] == "fallback_review",
                    not any(p["evidence"]=="exact_changed_locator_line" for p in x["directPointerEvidence"]),x["variantId"]))


def cap_payload(result, limit):
    # Byte pressure must not evict rich scenario evidence merely because its
    # array is larger. Preserve the ranked scenario prefix, then projects,
    # then raw changed-file details; each field still has its exact total.
    fields = ("changes", "projectCandidates", "scenarioCandidates")
    for field in fields:
        full = result[field]
        result[field + "Total"] = len(full)
        result[field] = full[:limit]
        if len(result[field]) != len(full):
            result["truncated"] = True
    while len(compact(result).encode("utf-8")) > LIMIT_BYTES - 1024:
        field = next((f for f in fields if result[f]), None)
        if field is None:
            raise ValueError("Result metadata exceeds bound.")
        result[field].pop()
        result["truncated"] = True
    if result["truncated"]:
        result["fallback"] = "broadened_review_required_output_or_graph_incomplete"
    return result


def affected(repo, index, base, limit=30, *, verify_cache=False, catalog=None):
    if type(verify_cache) is not bool:
        raise ValueError("verify_cache must be bool.")
    if not Path(repo).is_absolute():
        raise ValueError("Use the absolute checkout root.")
    store = IndexStore(repo, index, verify_cache=verify_cache)
    store.verify_workspace(str(Path(repo)))
    return _affected_store(store, base, limit, catalog=catalog)


def affected_with_store(store, base, limit=30, *, catalog=None, check=lambda: None):
    """Reuse the already workspace-validated MCP store; no nested graph or process."""
    if store._batch_snapshot is not None:
        raise ValueError("affected requires its own stable clean-checkout comparison, not a batch.")
    return _affected_store(store,base,limit,catalog=catalog,check=check)


def _affected_store(store, base, limit=30, *, catalog=None, check=lambda: None):
    if type(limit) is not int or not 1 <= limit <= 50:
        raise ValueError("limit must be 1..50.")
    if not isinstance(base, str) or not FULL_SHA.fullmatch(base):
        raise ValueError("A full lowercase local ancestor SHA is required.")
    check()
    root = store.repo
    head = git(root, "rev-parse", "--verify", "HEAD").strip()
    if not FULL_SHA.fullmatch(head):
        raise ValueError("Invalid checkout HEAD.")
    clean_checkout(root)
    changes = change_list(root, base, head)
    data = store.fresh(check)    # The only graph load/freshness request.
    proven_head = store.provenance_result().get("verifiedRepoSha", data["repoSha"])
    if proven_head != head:
        raise ValueError("Index and compared HEAD differ.")
    unknown = set()
    categories = {}
    changed = {row["file"] for row in changes}
    current_files = store.verified_files
    for row in changes:
        path = row["file"]
        row["category"] = category(path)
        categories[path] = row["category"]
        if row["status"] in {"D", "T", "U", "X", "B"}:
            unknown.add("deletion_rename_type_or_other_unknown")
        if row["category"] in {"sql", "xaml", "configuration", "unknown", "nonindexed_csharp"}:
            unknown.add("unmodeled_" + row["category"])
    product = any(c not in {"documentation", "tooling", "test"} for c in categories.values())
    if data.get("diagnostics", {}).get("completeness") != "complete" and product:
        unknown.add("partial_semantic_graph")
    indexed = {p for p in changed if p in current_files and categories[p] == "indexed_csharp"}
    if len(changes) > MAX_CHANGED:
        unknown.add("changed_file_budget")
        indexed = set(sorted(indexed)[:MAX_CHANGED])
    seen, hits, chain, seed_count, capped = walk(store, data, indexed, unknown)
    check()
    if indexed and not seed_count:
        unknown.add("no_graph_seed")
    if any(c == "indexed_csharp" for c in categories.values()):
        unknown.add("changed_csharp_old_bindings_not_proven")
    projects, uncertain = read_projects(root)
    if uncertain:
        unknown.add("project_reference_unknown")
    owners = set()
    for path in set(hits) | changed:
        if path in changed and categories[path] in {"documentation", "tooling"}:
            continue
        own = owner_projects(path, projects)
        owners.update(own)
        if not own:
            unknown.add("no_project_owner")
    broad_reasons = {"deletion_rename_type_or_other_unknown", "unmodeled_sql", "unmodeled_configuration",
                     "unmodeled_unknown", "unmodeled_nonindexed_csharp", "project_reference_unknown",
                     "graph_budget_or_depth", "changed_file_budget", "no_project_owner", "no_graph_seed"}
    broaden = bool(unknown & broad_reasons)
    # XAML and lexical gaps require at least App/project closure, plus explicit live WPF review.
    if "unmodeled_xaml" in unknown and APP in projects:
        owners.add(APP)
    if broaden:
        owners.update(projects)
    affected_projects = closure(projects, owners)
    pinned = Pinned(root)
    if pinned.sha != head:
        raise ValueError("HEAD moved while planning.")
    if catalog is None:
        catalog = load_catalog()
    scenarios = scenario_candidates(pinned, catalog, store, seen, hits, chain, changed,
                                    broaden or bool(product and unknown), unknown,ChangedPointerEvidence(pinned,base,changes,catalog))
    # Verify a stable clean checkout/diff again; do not return a mixed revision result.
    check()
    clean_checkout(root)
    if git(root, "rev-parse", "--verify", "HEAD").strip() != head:
        raise ValueError("Checkout HEAD changed during affected analysis.")
    checks = ["full_release_regression"]
    if product or any(p.startswith(("src/GmcSmeta.App/", "src/GmcSmeta.Core/")) for p in hits) or broaden:
        checks.extend(["project_build_and_targeted_checks", "review_WPF_SQL_UndoRedo_two_client_as_applicable"])
    if any(c == "tooling" for c in categories.values()):
        checks.append("Forge_tooling_tests")
    result = {"analysisStatus": "CANDIDATES_ONLY", "baseSha": base, "repoSha": head,
              "indexedAtSha": data["repoSha"], "sourceFingerprint": data["sourceFingerprint"], **store.provenance_result(),
              "complete": False, "safeToSkip": False, "fullRegressionRequiredBeforeRelease": True,
              "executionAllowed": False, "runs": 0, "currentPass": False, "scope": "bounded_reverse_graph_and_literal_project_refs",
              "truncated": capped or len(changes) > MAX_CHANGED,
              "unknownReasons": sorted(unknown), "fallback": "all_project_review" if broaden else "project_closure_and_manual_review",
              "requiredChecks": checks, "seedSymbols": seed_count, "reachedSymbols": len(seen),
              "registeredScenarioCount": len(catalog["scenarios"]),
              "changes": changes,
              "projectCandidates": [{"project": p, "testProject": p.startswith("tests/"),
                                     "evidence": "direct_or_broadened_owner" if p in owners else "literal_project_reference_closure"}
                                    for p in sorted(affected_projects)],
              "scenarioCandidates": scenarios,
              "limitations": "Partial source graph; old/deleted symbols, runtime dispatch, XAML-generated members, SQL and test coverage are not proven by absence of edges. No test or fixture was executed."}
    check()
    return cap_payload(result, limit)


def main(argv=None):
    cli = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    cli.add_argument("--base", required=True, help="full local ancestor commit SHA")
    cli.add_argument("--repo", required=True, help="absolute clean checkout root")
    cli.add_argument("--index", required=True, help="existing semantic index outside checkout")
    cli.add_argument("--verify-cache", action="store_true")
    cli.add_argument("--limit", type=int, default=30)
    opt = cli.parse_args(argv)
    sys.stdout.reconfigure(encoding="utf-8")
    try:
        result = affected(opt.repo, opt.index, opt.base, opt.limit, verify_cache=opt.verify_cache)
        print(compact(result))
        return 0
    except (ValueError, OSError, KeyError, TypeError) as exc:
        # Never echo source, SQL, arbitrary tool output or fixture contents.
        print(compact({"analysisStatus": "BLOCKED", "reason": str(exc)[:180] if isinstance(exc, ValueError) else "Cannot safely inspect checkout/index.",
                       "complete": False, "safeToSkip": False, "fullRegressionRequiredBeforeRelease": True,
                       "executionAllowed": False, "runs": 0, "currentPass": False}))
        return 2


if __name__ == "__main__":
    raise SystemExit(main())
