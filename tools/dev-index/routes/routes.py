"""Read-only, bounded navigation over a pinned Git tree and a Roslyn index (Python stdlib)."""
from __future__ import annotations

import argparse
from collections import defaultdict
import json
from pathlib import Path
import re
import subprocess
import sys
from xml.parsers import expat

APP = "src/GmcSmeta.App/"
DOCS = ("docs/MASTER_TODO.md", "docs/S1_START.md", "docs/S1_REMAINING_STEPS_20261214.md",
        "docs/EXECUTION_TODO_20261128.md")
CONTEXT_DOCS = ("AGENTS.md", "docs/PROJECT_RULES.md", "docs/DEVTOOLS_TODO.md")
XNS = "http://schemas.microsoft.com/winfx/2006/xaml|"
EVENTS = frozenset(("Click SelectionChanged Checked Unchecked Loaded Unloaded Closed Closing "
                    "PreviewKeyDown PreviewKeyUp KeyDown KeyUp MouseDown MouseUp MouseDoubleClick "
                    "PreviewMouseDown PreviewMouseUp PreviewMouseLeftButtonDown PreviewMouseRightButtonDown "
                    "LostFocus GotFocus TextChanged CellEditEnding BeginningEdit RowEditEnding "
                    "CurrentCellChanged SelectedCellsChanged ContextMenuOpening Opened Executed CanExecute "
                    "PreviewExecuted PreviewCanExecute DragOver Drop PreviewDrop ValueChanged").split())
IDENT = re.compile(r"[^\W\d]\w*\Z", re.UNICODE)
ID = re.compile(r"(?:(?:[A-Z]{1,6}\d+|[A-Z]{2,}(?:-[A-Z]+)*-\d+)(?:\.\d+)*|[0-9]+(?:\.[0-9]+)+)\Z", re.I)
MAX_JSON = 24000                 # UTF-8 compact serialized response, not an estimated token count.
MAX_BLOB = 3 * 1024 * 1024
MAX_BATCH = 12 * 1024 * 1024
MAX_SITES = 30


def bounded_int(value, high):
    if isinstance(value, bool):
        raise ValueError("integer required")
    try:
        return min(high, max(1, int(value)))
    except (TypeError, ValueError):
        raise ValueError("integer required") from None


def clean_query(query):
    if not isinstance(query, str) or not query.strip() or len(query) > 160 or any(ord(c) < 32 for c in query):
        raise ValueError("query must be 1..160 printable characters")
    return query.strip()


def text_match(query):
    boundary = ID.fullmatch(query) is not None
    return re.compile((r"(?<!\w)" if boundary else "") + re.escape(query) + (r"(?!\w)" if boundary else ""), re.I)


def short(text, count=180):
    return text if len(text) <= count else text[:count - 1] + "…"


class Repo:
    """Use regular Git blobs ONLY. Never open a path taken from a TODO, XAML or index."""
    def __init__(self, path, index, *, verifiedRepoSha=None):
        self.root = Path(path).resolve(strict=True)
        self.sha = self.git("rev-parse", "--verify", "HEAD").decode("ascii").strip()
        top = Path(self.git("rev-parse", "--show-toplevel").decode().strip()).resolve(strict=True)
        if top != self.root:
            raise ValueError("repo must be the checkout root")
        sha_pattern = r"(?:[a-f0-9]{40}|[a-f0-9]{64})"
        self.indexed_sha = index.get("repoSha")
        if (not re.fullmatch(sha_pattern, self.sha) or not isinstance(self.indexed_sha, str)
                or not re.fullmatch(sha_pattern, self.indexed_sha)):
            raise ValueError("missing or invalid index repoSha")
        self.verified_sha = verifiedRepoSha
        if verifiedRepoSha is None:
            if self.indexed_sha != self.sha:
                raise ValueError("missing or stale index repoSha; rebuild for this HEAD")
        else:
            # INTERNAL bridge only: the existing IndexStore has already verified the full
            # source fingerprint, graph digest and same-worktree provenance with the engine.
            # A user CLI/MCP request never supplies this argument. Do not rewrite repoSha.
            provenance = index.get("provenance")
            if (not isinstance(verifiedRepoSha, str) or verifiedRepoSha != self.sha or
                    not isinstance(provenance, dict) or type(provenance.get("schemaVersion")) is not int or
                    provenance["schemaVersion"] != 1 or provenance.get("indexedAtSha") != self.indexed_sha or
                    any(not re.fullmatch(r"[a-f0-9]{64}", str(provenance.get(k, "")))
                        for k in ("graphKey","worktreeId")) or
                    not re.fullmatch(r"[a-f0-9]{64}", str(index.get("sourceFingerprint", "")))):
                raise ValueError("verified route HEAD or graph provenance mismatch")
            indexed_commit = self.git("rev-parse","--verify",self.indexed_sha+"^{commit}").decode("ascii").strip()
            if indexed_commit != self.indexed_sha:
                raise ValueError("indexed Git commit is not available in this repository")
        self.notes = []
        self.dirty = set(self.git("diff","--no-ext-diff","--no-textconv","--name-only","-z",self.sha,"--",APP).decode("utf-8","replace").split("\0"))

    def ensure_current_head(self):
        if self.git("rev-parse","--verify","HEAD").decode("ascii").strip() != self.sha:
            raise ValueError("HEAD changed during route query; retry on a stable checkout")

    def git(self, *args, data=None, allow_nomatch=False):
        result = subprocess.run(["git", "-c", "safe.directory=" + self.root.as_posix(), "-c", "core.quotepath=false",
                                 "-C", str(self.root), *args], input=data, stdin=subprocess.DEVNULL if data is None else None,
                                capture_output=True, timeout=15, check=False)
        if result.returncode not in ((0, 1) if allow_nomatch else (0,)):
            raise ValueError("could not read pinned repository with git " + args[0])
        return result.stdout

    def blobs(self, requested, suffixes, max_files):
        # ls-tree returns only hashes, object sizes and relative names; -- does not permit revisions.
        if not requested:
            return []
        rows = self.git("ls-tree", "-zrl", "--full-tree", self.sha, "--", *requested)
        chosen, size = [], 0
        for row in rows.rstrip(b"\0").split(b"\0"):
            if not row:
                continue
            meta, name = row.split(b"\t", 1)
            mode, kind, oid, nbytes = meta.split()
            name = name.decode("utf-8", "replace")
            if mode not in (b"100644", b"100755") or kind != b"blob" or not name.endswith(suffixes):
                continue
            if name not in DOCS and name not in CONTEXT_DOCS and not name.startswith(APP):
                continue
            n = int(nbytes)
            if n > MAX_BLOB or size + n > MAX_BATCH or len(chosen) >= max_files:
                if "file coverage capped" not in self.notes:
                    self.notes.append("file coverage capped")
                continue
            chosen.append((name, oid, n))
            size += n
        if not chosen:
            return []
        output = self.git("cat-file", "--batch", data=b"\n".join(row[1] for row in chosen) + b"\n")
        result, offset = [], 0
        for name, oid, n in chosen:
            header_end = output.index(b"\n", offset)
            h = output[offset:header_end].split()
            if h != [oid, b"blob", str(n).encode("ascii")]:
                raise ValueError("invalid cat-file record")
            start = header_end + 1
            result.append((name, output[start:start+n]))
            offset = start + n + 1
        return result

    def source_hits(self, query, limit):
        # Git only returns matching filenames; use bounded pinned blobs for line numbers and Unicode matching.
        output = self.git("grep", "--no-textconv", "-IlziF", "-e", query, self.sha,
                          "--", ":(glob)" + APP + "**/*.cs", allow_nomatch=True)
        prefix = self.sha + ":"
        names = [entry.decode("utf-8", "replace") for entry in output.split(b"\0") if entry]
        files = [entry[len(prefix):] for entry in names if entry.startswith(prefix + APP)]
        if len(files) > limit:
            self.notes.append("source file results capped")
        hits, match = [], text_match(query)
        for file, data in self.blobs(files[:limit], (".cs",), limit):
            for line, value in enumerate(data.decode("utf-8-sig", "replace").splitlines(), 1):
                if match.search(value):
                    hits.append((file, line))
                    if len(hits) >= limit:
                        return hits
        return hits


def xaml_sites(data):
    """Expat does not evaluate WPF markup; DTD and external entity parsing are forbidden."""
    parser = expat.ParserCreate(namespace_separator="|")
    parser.SetParamEntityParsing(expat.XML_PARAM_ENTITY_PARSING_NEVER)
    def forbid(*_):
        raise ValueError("DTD or external entity rejected")
    parser.StartDoctypeDeclHandler = forbid
    parser.ExternalEntityRefHandler = forbid
    root_class, sites, depth = "", [], 0

    def start(tag, attrs):
        nonlocal root_class, depth
        if depth == 0:
            root_class = attrs.get(XNS + "Class", "")
        depth += 1
        labels = {a: short(attrs[a]) for a in ("Header", "Content", "Name", "Title", "ToolTip", "AutomationProperties.Name") if a in attrs}
        if XNS + "Name" in attrs:
            labels["Name"] = short(attrs[XNS + "Name"])
        bindings = {}
        for attr, value in attrs.items():
            if "|" in attr:  # no design-time/XML extension attribute is a runtime event
                continue
            key = attr.rsplit(".", 1)[-1]
            if key in EVENTS or key == "Command":
                bindings[key] = short(value, 360)
        if tag.rsplit("|", 1)[-1] == "EventSetter" and attrs.get("Handler"):
            bindings["EventSetter." + attrs.get("Event", "?")] = attrs["Handler"]
        if labels or bindings:
            sites.append((parser.CurrentLineNumber, tag.rsplit("|", 1)[-1], labels, bindings))

    def end(_):
        nonlocal depth
        depth -= 1
    parser.StartElementHandler, parser.EndElementHandler = start, end
    parser.Parse(data, True)
    return root_class, sites


def symbol_summary(d):
    return {k:d[k] for k in ("id", "name", "kind", "container", "file", "line") if k in d}


def sql_symbol(d):
    """This classifies named *code* entry points, never a runtime SQL query, lock, or transaction."""
    kind = str(d.get("container", "")).removeprefix("global::")
    assembly = str(d.get("assembly", ""))
    cls = kind.rsplit(".", 1)[-1]
    if kind.startswith(("Microsoft.Data.SqlClient.", "System.Data.SqlClient.")):
        return "SQL client API symbol"
    if (assembly == "GmcSmeta.Core" or kind.startswith("GmcSmeta.Core.")) and cls.startswith("Sql"):
        return "core SQL-named type (not runtime evidence)"
    return None


class Graph:
    def __init__(self, index):
        self.ids, self.names, self.handlers = {}, defaultdict(list), defaultdict(dict)
        # Roslyn assembly identity is NOT the XAML namespace (the App is named GMC-Smeta-Next).
        # Establish exactly one WPF assembly using project diagnostics and App declaration paths.
        definitions = index.get("definitions", ())
        candidates = {d.get("assembly") for d in definitions
                      if d.get("assembly") and str(d.get("file","")).startswith(APP)}
        projects = index.get("diagnostics", {}).get("projects", ())
        if projects:
            wpf = {p.get("assembly") for p in projects if "-windows" in str(p.get("tfm",""))}
            candidates &= wpf
        self.app_assembly = next(iter(candidates)) if len(candidates) == 1 else None
        for d in definitions:
            if not d.get("id") or not d.get("name"):
                continue
            self.ids.setdefault(d["id"], d)
            self.names[d["name"].casefold()].append(d)
            if (str(d.get("kind", "")).casefold() == "method" and self.app_assembly is not None and d.get("assembly") == self.app_assembly
                    and str(d.get("file","")).startswith(APP)):
                self.handlers[(str(d.get("container", "")).removeprefix("global::"), d["name"])][d["id"]] = d
        self.calls = index.get("calls", ())
        self.refs = index.get("references", ())

    def path(self, roots, depth, limit):
        depth = max(0, min(3, int(depth)))
        allowed = {r for r in roots if r in self.ids}
        if not allowed or depth == 0:
            return [], False
        # Search beyond a busy UI handler before choosing the small output; preserve full ancestry
        # of reached SQL-named core symbols. This is static code evidence, not proof of execution.
        frontier, visited = allowed, set(allowed)
        pool, parents, sites, capped = [], {}, set(), False
        for level in range(1, depth+1):
            if not frontier:
                break
            nxt = set()
            for e in self.calls:
                u, v = e.get("callerId"), e.get("calleeId")
                if u not in frontier or v not in self.ids:
                    continue
                key = (u,v,e.get("file"),e.get("line"),e.get("column"))
                if key in sites:
                    continue
                if len(pool) >= 3000:
                    capped = True
                    break
                sites.add(key)
                entry = {k:e[k] for k in ("callerId","calleeId","file","line","kind") if k in e}
                entry.update(depth=level,evidence="semantic",target=self.ids[v]["name"])
                marker = sql_symbol(self.ids[v])
                if marker:
                    entry["targetClass"] = marker
                pool.append(entry)
                if v not in visited:
                    parents.setdefault(v, entry)
                    if len(nxt) < 400:
                        nxt.add(v)
                    else:
                        capped = True
            visited.update(nxt)
            frontier = nxt
        chosen, used = [], set()
        for leaf in [e for e in pool if "targetClass" in e] + pool:
            if len(chosen) >= limit:
                break
            chain = [leaf]
            while chain[-1]["callerId"] not in allowed:
                parent = parents.get(chain[-1]["callerId"])
                if parent is None or parent["depth"] >= chain[-1]["depth"]:
                    break
                chain.append(parent)
            extra = [e for e in reversed(chain) if id(e) not in used]
            if len(chosen) + len(extra) <= limit:
                chosen.extend(extra)
                used.update(id(e) for e in extra)
        return chosen, capped or len(chosen)<len(pool)


def fit(result, arrays):
    # Bound even very long Roslyn symbol IDs. Remove complete records, never corrupt an ID.
    result["truncated"] = bool(result.get("truncated"))
    def size():
        return len(json.dumps(result, ensure_ascii=False, separators=(",",":")).encode())
    while size() > MAX_JSON:
        # Keep some evidence of each kind; drop the heaviest tail.
        options = [k for k in arrays if result.get(k)]
        if not options:
            raise ValueError("fixed metadata exceeded result budget")
        key = max(options, key=lambda k: len(json.dumps(result[k], ensure_ascii=False)))
        result[key].pop()
        result["truncated"] = True
    return result


def doc_hits(repo, query, limit):
    pattern, results = text_match(query), []
    for path, data in repo.blobs(DOCS, (".md",), len(DOCS)):
        for ln, line in enumerate(data.decode("utf-8-sig", "replace").splitlines(), 1):
            m = pattern.search(line)
            if not m:
                continue
            # Preserve exact literal substring, centered on the match if the original line is long.
            start = max(0, min(m.start()-70, len(line)-350))
            end = min(len(line), start+350)
            rank = (0 if line.lstrip().startswith("#") else 1 if re.match(r"^\s*[-*]\s+\[[ xX]\]\s+\**" + re.escape(query) + r"(?!\w)", line, re.I) else 2)
            results.append((rank, {
                "file":path,"line":ln,"text":line[start:end],"partial":start>0 or end<len(line),"evidence":"todo text"}))
    results.sort(key=lambda pair:(pair[0], DOCS.index(pair[1]["file"]), pair[1]["line"]))
    return [v for _, v in results[:limit]], len(results) > limit


def run(repo_path, index, query, limit, depth, include_docs, *, verifiedRepoSha=None):
    query, limit = clean_query(query), bounded_int(limit, MAX_SITES)
    if not isinstance(index, dict):
        raise ValueError("parsed Roslyn index required")
    root, graph = Repo(repo_path, index, verifiedRepoSha=verifiedRepoSha), Graph(index)
    matcher = text_match(query)
    evidence_docs, clipped_docs = doc_hits(root, query, MAX_SITES) if include_docs else ([], False)
    docs = evidence_docs[:limit]
    clipped_docs |= len(evidence_docs) > limit
    by_task_id = include_docs and ID.fullmatch(query) is not None
    out = {"repoSha":root.sha, "indexedAtSha":root.indexed_sha, "query":query, "source":"HEAD blobs; semantic calls from index", "sites":[], "symbols":[], "calls":[],
           "notes":root.notes, "truncated":clipped_docs}
    if root.verified_sha is not None:
        out["verifiedRepoSha"] = root.verified_sha
    if include_docs:
        out["todo"] = docs
    starts = set()
    for path, data in root.blobs([APP.rstrip("/")], (".xaml",), 256):
        try:
            cls, sites = xaml_sites(data)
        except (expat.ExpatError, ValueError):
            if len(root.notes) < 8:
                root.notes.append("XAML not parsed: " + path)
            continue
        for line, tag, labels, bindings in sites:
            corpus = "\n".join([tag, *labels.values(), *bindings.values()])
            task_line = None
            if not matcher.search(corpus):
                if not by_task_id:
                    continue
                # A shared multi-word label narrows the search; it does not prove a task owns this command.
                for attr in ("Content", "Header", "Title"):
                    label = labels.get(attr, "").strip(" …._").casefold()
                    if label.startswith("{") or len(label)<10 or len(label.split())<3:
                        continue
                    task_line = next((d for d in evidence_docs if label in d["text"].casefold()),None)
                    if task_line:
                        break
                if not task_line:
                    continue
            if len(out["sites"]) >= limit:
                out["truncated"] = True
                break
            site = {"file":path,"line":line,"element":tag,"labels":labels,"class":cls,
                    "evidence":"xaml syntax","bindings":[]}
            if task_line:
                site["candidateEvidence"] = "heuristic: same label occurs in TODO; task ownership not verified"
                site["fromTodo"] = {k:task_line[k] for k in ("file","line")}
            for event, val in bindings.items():
                direct = event != "Command" and IDENT.fullmatch(val)
                found = list(graph.handlers.get((cls,val), {}).values()) if direct and cls else []
                b = {"event":event,"value":short(val),"status":"unresolved"}
                if not direct:
                    b["reason"] = "markup or command needs runtime binding"
                elif len(found) == 1 and found[0]["file"] in root.dirty:
                    b["reason"] = "worktree differs from pinned route source"
                elif len(found) == 1:
                    b.update(status="resolved definition", symbolId=found[0]["id"], evidence="exact class + handler name")
                    starts.add(found[0]["id"])
                elif len(found) > 1:
                    b["reason"] = "ambiguous method"
                elif not graph.app_assembly:
                    b["reason"] = "WPF source assembly not uniquely identified"
                else:
                    b["reason"] = "no matching indexed method"
                site["bindings"].append(b)
            if not bindings:
                site["status"] = "no handler on element"
            out["sites"].append(site)
    # Programmatic menus can have no XAML. Do not equate any source string with a working button.
    slots = max(0, limit - len(out["sites"]))
    if slots:
        locations = root.source_hits(query, slots + 1)
        if len(locations) > slots:
            out["truncated"] = True
        source = {(f,n):set() for f,n in locations[:slots]}
        if source:
            for rows in (graph.calls, graph.refs):
                for e in rows:
                    key = (e.get("file"),e.get("line"))
                    caller = e.get("callerId")
                    if key in source and key[0] not in root.dirty and caller in graph.ids:
                        source[key].add(caller)
        for (f,n), candidates in source.items():
            ordered = sorted(candidates)
            site = {"file":f,"line":n,"evidence":"source text","status":"not a verified UI binding"}
            if ordered:
                site.update(candidates=ordered[:3], candidateEvidence="heuristic: indexed caller on matching line")
                starts.update(ordered[:3])
            out["sites"].append(site)
    # Only exact identifier matches from nearby TODO text. A text mention is not a call edge.
    names = [(query, "query")]
    if include_docs:
        tokens = dict.fromkeys(re.findall(r"\b[A-Z][A-Za-z0-9_]{3,}\b", "\n".join(d["text"] for d in docs)))
        names.extend((s, "identifier in TODO excerpt") for s in tokens if s != query and not s.isupper())
    summarized = set()
    def add(d, why):
        if d["id"] in summarized or len(out["symbols"]) >= limit:
            return
        summarized.add(d["id"])
        out["symbols"].append(dict(symbol_summary(d), evidence=why))
    for sid in sorted(starts):
        add(graph.ids[sid],"indexed definition at route candidate")
    for s, why in names:
        for d in graph.names.get(s.casefold(), []):
            if len(out["symbols"]) >= limit:
                out["truncated"] = True
                break
            add(d,why)
            if str(d.get("kind", "")).casefold() == "method":
                starts.add(d["id"])
    out["calls"], cut = graph.path(starts, depth, limit)
    out["truncated"] |= cut or bool(root.notes)
    root.ensure_current_head()
    return fit(out, ("sites","symbols","calls","todo"))


def xaml_routes(repo, index, query, limit=20, depth=3, *, verifiedRepoSha=None):
    """Navigation candidates; only calls tagged semantic come from Roslyn, never inferred event invocations."""
    return run(repo,index,query,limit,depth,False,verifiedRepoSha=verifiedRepoSha)


def task_context(repo, index, query, limit=20, *, verifiedRepoSha=None):
    """Pinned, bounded TODO + UI + code evidence for one task/keyword."""
    return run(repo,index,query,limit,3,True,verifiedRepoSha=verifiedRepoSha)


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("command", choices=("routes","context"))
    cli.add_argument("query")
    cli.add_argument("--repo", required=True, type=Path)
    cli.add_argument("--index", required=True, type=Path)
    cli.add_argument("--limit", type=int, default=20)
    cli.add_argument("--depth", type=int, default=3)
    args = cli.parse_args()
    try:
        index = json.loads(args.index.read_text(encoding="utf-8-sig"))
        answer = (xaml_routes(args.repo,index,args.query,args.limit,args.depth) if args.command=="routes"
                  else task_context(args.repo,index,args.query,args.limit))
        print(json.dumps(answer, ensure_ascii=False, separators=(",",":")))
    except (ValueError, KeyError, OSError, subprocess.SubprocessError) as err:
        cli.exit(1, str(err)+"\n")
