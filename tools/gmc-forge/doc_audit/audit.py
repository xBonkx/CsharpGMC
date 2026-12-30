"""Read-only, bounded audit of committed active documentation, not a deletion tool."""
from __future__ import annotations

import argparse
import collections
import importlib.util
import json
from pathlib import Path, PurePosixPath
import posixpath
import re
import sys
from urllib.parse import unquote, urlsplit

HERE = Path(__file__).resolve().parent
TOOLS = HERE.parents[1]
ROUTES = TOOLS / "dev-index" / "routes"
MCP = TOOLS / "dev-index" / "mcp"
ACTIVE = ("AGENTS.md", "CURRENT_TASK.md", "docs/DEVTOOLS_TODO.md", "docs/MASTER_TODO.md",
          "docs/S1_START.md", "docs/S1_REMAINING_STEPS_20261214.md", "docs/ACCEPTANCE_TODO.md",
          "docs/EXECUTION_TODO_20261128.md")
FORGE = "docs/DEVTOOLS_TODO.md"
MASTER = "docs/MASTER_TODO.md"
TODO_PARSER = TOOLS / "local-qa" / "todo_queue.py"
SCENARIO_CATALOG = HERE.parent / "scenarios" / "reference_catalog.py"
QUEUE = "docs/S1_REMAINING_STEPS_20261214.md"
SHA = re.compile(r"(?:[a-f0-9]{40}|[a-f0-9]{64})\Z")
TASK = re.compile(r"DEV-[A-Z][A-Z0-9-]*-\d+\Z")
LINK = re.compile(r"(?<!!)\[[^\]\n]*\]\(\s*(?:<([^>\r\n]+)>|((?:\\[ ()]|[^\s()])+))(?:\s+(?:\"[^\"]*\"|'[^']*'))?\s*\)")
ANCHOR = re.compile(r"<a\b[^>]*\b(?:id|name)\s*=\s*['\"]([^'\"]+)['\"][^>]*>", re.I)
FENCE = re.compile(r"^ {0,3}(\x60{3,}|~{3,})")
INLINE = re.compile(r"(\x60+).*?\1")
MAX_TARGETS = 512
MAX_BLOBS = 128
MAX_BLOB = 3 * 1024 * 1024
MAX_BYTES = 16 * 1024 * 1024
MAX_LINKS = 5000
MAX_OUTPUT = 32_768
sys.dont_write_bytecode = True


def shared():
    """Only import installed helpers, never Python code from the audited checkout."""
    spec = importlib.util.spec_from_file_location("_forge_doc_git", MCP / "index_store.py")
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    sys.path.insert(0, str(ROUTES))
    try:
        # Same table parsing and exact ID normalization as context_pack.
        from context_pack import cell_list, norm_id
    finally:
        sys.path.pop(0)
    return mod.git, cell_list, norm_id


def canonical_todo_parser():
    """Reuse the installed canonical queue parser, never code from the audited repo."""
    spec=importlib.util.spec_from_file_location("_forge_doc_todo_parser",TODO_PARSER)
    if spec is None or spec.loader is None:
        raise ValueError("canonical TODO parser unavailable")
    mod=importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


def master_totals(text):
    return canonical_todo_parser().audit_master_totals(text)


def queue_coverage(master,execution,limit):
    try:
        if master is None or execution is None:
            raise ValueError("canonical sources unavailable")
        return canonical_todo_parser().audit_queue_coverage(master,execution,limit)
    except (ValueError,OSError,ImportError):
        return {"status":"UNVERIFIED","reason":"Canonical MASTER or acceptance-group source unavailable or invalid.",
                "executionAllowed":False,"currentPass":False}


def scenario_audit(repo,limit):
    spec=importlib.util.spec_from_file_location("_forge_doc_scenarios",SCENARIO_CATALOG)
    if spec is None or spec.loader is None:
        raise ValueError("scenario reference catalog unavailable")
    mod=importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod.audit_references(repo,limit)


def visible(text):
    fence = None
    for line, raw in enumerate(text.splitlines(), 1):
        m = FENCE.match(raw)
        if m:
            token = m.group(1)
            if fence is None:
                fence = token
            elif token[0] == fence[0] and len(token) >= len(fence) and not raw[m.end():].strip():
                fence = None
            continue
        if fence is None and not raw.startswith(("    ", "\t")):
            yield line, INLINE.sub("", raw)


def forge_rows(text,cell_list,norm_id):
    """The one canonical active/backlog Forge table parser, excluding code/history."""
    table=False
    section=None
    for line,content in visible(text):
        heading=re.match(r"^#{1,2}\s+(.+)$",content)
        if heading:
            section={"активно":"active","в очереди":"queued"}.get(heading.group(1).strip().casefold())
            table=False
        cells=cell_list(content)
        if cells and norm_id(cells[0])=="ID":
            table=section is not None and len(cells)>=4 and cells[1].strip().upper()=="P"
        elif table and not cells:
            table=False
        elif table and len(cells)==4 and TASK.fullmatch(norm_id(cells[0])) and re.fullmatch(r"P[0-3]",cells[1]):
            yield {"id":norm_id(cells[0]),"priority":cells[1],"status":cells[3],
                   "section":section,"file":FORGE,"line":line}


def target(source, literal):
    """No filesystem path from a document. Normalize only Git-relative lexical coordinates."""
    u = re.sub(r"\\([ ()])", r"\1", literal)
    if any(ord(c) < 32 for c in u) or "\\" in u or u.startswith("/"):
        return None, "outside_or_unsupported"
    try:
        parsed = urlsplit(u)
    except ValueError:
        return None, "unsupported"
    if parsed.scheme or parsed.netloc:
        return None, "external"
    if parsed.query:
        return None, "unsupported"
    raw = unquote(parsed.path)
    fragment = unquote(parsed.fragment)
    if (any(ord(c) < 32 for c in raw + fragment) or raw.startswith("/") or
            "\\" in raw or ":" in raw or len(raw)>1000 or len(fragment)>300):
        return None, "outside_or_unsupported"
    path = posixpath.normpath(posixpath.join(str(PurePosixPath(source).parent), raw)) if raw else source
    if path == "." or path == ".." or path.startswith("../") or ".git" in path.split("/"):
        return None, "outside_or_unsupported"
    return (path, fragment), None


class Pinned:
    def __init__(self, repo, git):
        self.repo = Path(repo).resolve(strict=True)
        self.git = lambda *args: git(self.repo, *args)
        if Path(self.git("rev-parse","--show-toplevel").strip()).resolve()!=self.repo:
            raise ValueError("repo must be exact Git checkout root")
        self.sha = self.git("rev-parse","--verify","HEAD").strip()
        if not SHA.fullmatch(self.sha):
            raise ValueError("invalid Git HEAD")
        self.dirty = set(self.git("diff","--no-ext-diff","--no-textconv","--name-only","-z",
                                  self.sha,"--",*ACTIVE).split("\0")) - {""}
        self.dirty.update(set(self.git("ls-files","-z","--others","--exclude-standard","--",*ACTIVE).split("\0"))-{""})
        self.cache = {}
        self.read_count = self.read_bytes = 0

    def ensure(self):
        if self.git("rev-parse","--verify","HEAD").strip()!=self.sha:
            raise ValueError("HEAD changed during audit; retry on a stable checkout")

    def entries(self, paths):
        result={}
        paths=sorted(set(paths))
        for start in range(0,len(paths),40):
            # Literal pathspecs, not arbitrary revision or path from a link.
            for row in self.git("--literal-pathspecs","ls-tree","-zl","--full-tree",self.sha,
                                "--",*paths[start:start+40]).split("\0"):
                if not row:
                    continue
                meta,path=row.split("\t",1)
                mode,kind,oid,size=meta.split()
                if path in paths:
                    result[path]=(mode,kind,oid,int(size) if size.isdigit() else 0)
        return result

    def blob(self,path,entry):
        if path in self.cache:
            return self.cache[path]
        if (entry is None or entry[0] not in ("100644","100755") or entry[1]!="blob" or
                not SHA.fullmatch(entry[2]) or entry[3]>MAX_BLOB or
                self.read_count>=MAX_BLOBS or self.read_bytes+entry[3]>MAX_BYTES):
            return None
        raw=self.git("cat-file","blob",entry[2])
        self.read_count+=1
        self.read_bytes+=entry[3]
        self.cache[path]=raw.removeprefix("\ufeff")
        return self.cache[path]


def audit(repo, limit=30, *, _git=None, scenarios=False):
    if type(scenarios) is not bool:
        raise ValueError("scenarios must be boolean")
    if type(limit) is not int or not 1<=limit<=50:
        raise ValueError("limit must be 1..50")
    git,cell_list,norm_id=shared()
    state=Pinned(repo,_git or git)
    entries=state.entries(ACTIVE)
    counters=collections.Counter()
    issues=[]
    duplicates=collections.defaultdict(list)
    candidates=[]
    target_paths=set()
    incomplete=False

    def add(kind,file,line,token,reason,prior=None):
        counters[kind]+=1
        if len(issues)<limit:
            item={"kind":kind,"file":file,"line":line,"target":token[:350],"reason":reason}
            if prior is not None:
                item["firstLine"]=prior
            issues.append(item)

    for path in ACTIVE:
        text=state.blob(path,entries.get(path))
        if text is None:
            counters["source_skipped"]+=1
            incomplete=True
            continue
        counters["sources_read"]+=1
        if path==MASTER:
            try:
                totals=master_totals(text)
                counters["master_summary_fields_checked"]+=totals["checked"]
                counters["master_summary_optional_absent"]+=totals["absent"]
                counters["master_summary_unverified"]+=totals["unverified"]
                for finding in totals["issues"]:
                    add("stale_master_total",path,finding["line"],finding["field"],
                        f'Declared {finding["declared"]}; canonical rows {finding["observed"]}.')
            except (ValueError,OSError,ImportError):
                counters["master_summary_unverified"]+=1
        if path==FORGE:
            for row in forge_rows(text,cell_list,norm_id):
                duplicates[row["id"]].append(row["line"])
        for line,content in visible(text):
            for match in LINK.finditer(content):
                counters["links_seen"]+=1
                if counters["links_seen"]>MAX_LINKS:
                    incomplete=True
                    break
                literal=match.group(1) or match.group(2)
                dest,why=target(path,literal)
                if why=="external":
                    counters["external_ignored"]+=1
                elif why:
                    counters["unresolved_target"]+=1
                elif dest[0] not in target_paths and len(target_paths)>=MAX_TARGETS:
                    counters["target_budget_skipped"]+=1
                    incomplete=True
                else:
                    target_paths.add(dest[0])
                    candidates.append((path,line,literal,dest))
            if counters["links_seen"]>MAX_LINKS:
                break
        if counters["links_seen"]>MAX_LINKS:
            break

    for id_,lines in sorted(duplicates.items()):
        for other in lines[1:]:
            add("duplicate_primary_task",FORGE,other,id_,
                "Duplicate exact Forge ID within its authoritative primary table",lines[0])
    # Explicit same-file and linked anchors only; ordinary Markdown heading slugs are not
    # asserted missing because GitHub escaping/collision rules are not modeled.
    targets=state.entries(target_paths)
    for source,line,literal,(path,fragment) in candidates:
        entry=targets.get(path)
        if entry is None:
            # Missing exact tree entry (not symlink, URI, historical remote, or rejected path).
            add("missing_relative_path",source,line,literal,"Relative path does not exist in pinned Git tree")
            continue
        if entry[0] not in ("100644","100755") or entry[1]!="blob":
            counters["nonregular_or_directory"]+=1
            continue
        if not fragment:
            counters["verified_path"]+=1
            continue
        if PurePosixPath(path).suffix.lower()!=".md":
            counters["unverified_fragment"]+=1
            continue
        text=state.blob(path,entry)
        if text is None:
            counters["anchor_budget_skipped"]+=1
            incomplete=True
            continue
        anchors={m.group(1) for _,v in visible(text) for m in ANCHOR.finditer(v)}
        if fragment in anchors:
            counters["verified_explicit_anchor"]+=1
        elif path==QUEUE and re.fullmatch(r"s01-queue-r\d+",fragment):
            add("missing_explicit_queue_anchor",source,line,literal,
                "Known S1 explicit queue anchor namespace, exact anchor absent")
        else:
            counters["unverified_fragment"]+=1
    state.ensure()
    result={"scope":"committed active documents only","repoSha":state.sha,
            "dirtyActiveDocs":sorted(state.dirty),"workingTreeAudited":False,
            "coverageComplete":not incomplete,"counts":dict(sorted(counters.items())),
            "issues":issues,"totalIssues":sum(counters[k] for k in ("duplicate_primary_task","missing_relative_path","missing_explicit_queue_anchor","stale_master_total")),
            "queueCoverage":queue_coverage(state.cache.get(MASTER),state.cache.get("docs/EXECUTION_TODO_20261128.md"),limit),
            "limits":{"files":MAX_BLOBS,"decodedBytes":MAX_BYTES,"targets":MAX_TARGETS,"links":MAX_LINKS},
            "limitations":"No deletion; MASTER aggregate mismatches are exact issues, group membership gaps are separate review candidates. Unverified fragments or historical/cross-authority status mirrors are not defects. No remote fetch or runtime/test inference."}
    if scenarios:
        scenario_result=scenario_audit(state.repo,limit)
        if scenario_result["repoSha"]!=state.sha:
            raise ValueError("HEAD changed between documentation and scenario audits; retry")
        result["scenarioAudit"]=scenario_result
        state.ensure()
    while issues and len(json.dumps(result,ensure_ascii=False,separators=(",",":")).encode())>MAX_OUTPUT-1024:
        issues.pop()
    result["truncated"]=len(issues)<result["totalIssues"] or incomplete or result["queueCoverage"].get("truncated",False)
    return result


def forge_queue(repo):
    """Committed canonical Forge tasks only; no product queue, claim or execution."""
    git,cell_list,norm_id=shared()
    state=Pinned(repo,git)
    text=state.blob(FORGE,state.entries([FORGE]).get(FORGE))
    if text is None:
        raise ValueError("required committed Forge TODO source missing or unsupported")
    rows=list(forge_rows(text,cell_list,norm_id))
    if not rows:
        raise ValueError("canonical Forge task tables missing")
    if len({r["id"] for r in rows})!=len(rows):
        raise ValueError("duplicate canonical Forge IDs; run audit_docs")
    state.ensure()
    return {"repoSha":state.sha,"scope":"committed Forge active/backlog tables, not product TODO",
            "tasks":rows,"counts":dict(collections.Counter(r["status"] for r in rows)),
            "sectionCounts":dict(collections.Counter(r["section"] for r in rows)),
            "workingTreeAudited":False,"dirtyDocs":[FORGE] if FORGE in state.dirty else [],
            "selectionBoundary":"Reported statuses are not ownership/claims or acceptance. Confirm scope before work.",
            "executionAllowed":False,"currentPass":False}


def main():
    cli=argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--repo",required=True)
    cli.add_argument("--limit",type=int,default=30)
    cli.add_argument("--scenarios",action="store_true",help="also check exact registered current scenario pointers")
    opt=cli.parse_args()
    sys.stdout.reconfigure(encoding="utf-8")
    try:
        print(json.dumps(audit(opt.repo,opt.limit,scenarios=opt.scenarios),ensure_ascii=False,separators=(",",":")))
        return 0
    except (ValueError,OSError) as exc:
        print(json.dumps({"error":str(exc)[:180]}))
        return 2


if __name__=="__main__":
    raise SystemExit(main())
