"""Read-only, bounded queries against a pinned Roslyn index. Python stdlib only."""
from __future__ import annotations

import hashlib
import json
import os
import re
import subprocess
from collections import defaultdict
from contextlib import contextmanager
from threading import get_ident
from pathlib import Path, PurePosixPath

ROOTS = ("src/GmcSmeta.App/", "src/GmcSmeta.Core/")
EXTRA = {"src/GmcSmeta.Core/GmcSmeta.Core.csproj", "src/GmcSmeta.App/GmcSmeta.App.csproj",
         "src/Directory.Build.targets", "tools/launcher/GmcSmeta.Launcher/OfficeRuntimeLaunchProfile.cs"}
RELATION_KINDS = {"implements", "overrides", "inherits"}
MAX_LIMIT = 50
MAX_RESULT_BYTES = 32768
MAX_EXCERPT_SOURCE_BYTES = 4 * 1024 * 1024
MAX_EXCERPT_TEXT_BYTES = 6000


class IndexErrorDetail(ValueError):
    """Expected user-actionable failure, safe to show to a local caller."""


def relevant(p):
    rel = PurePosixPath(p)
    return p in EXTRA or (p.startswith(ROOTS) and rel.suffix.lower() == ".cs"
                          and not ({"bin", "obj"} & set(x.lower() for x in rel.parts)))


def compact(obj):
    return json.dumps(obj, ensure_ascii=False, separators=(",", ":"), allow_nan=False)


def bound(text, length):
    return text if len(text) <= length else text[:length - 1] + "…"


def bounded_result(rows, total, **extra):
    result = dict(extra, total=total, truncated=False, rows=rows)
    while result["rows"] and len(compact(result).encode("utf-8")) > MAX_RESULT_BYTES - 1024:
        result["rows"].pop()
    result["truncated"] = len(result["rows"]) < total
    return result


def local_git_environment():
    """Only a child may inherit these settings: no fetch, prompt or optional writes."""
    return dict(os.environ, GIT_NO_LAZY_FETCH="1", GIT_TERMINAL_PROMPT="0", GIT_OPTIONAL_LOCKS="0")


def git(repo, *args):
    try:
        # Never change Git configuration, update the index, run hooks or contact a remote.
        out = subprocess.run(["git", "--no-optional-locks", "-C", str(repo), *args],
                             stdin=subprocess.DEVNULL, capture_output=True, timeout=30, check=False,
                             env=local_git_environment())
    except (OSError, subprocess.TimeoutExpired) as exc:
        raise IndexErrorDetail("Cannot inspect the local Git checkout.") from exc
    if out.returncode:
        raise IndexErrorDetail("Git refused the local checkout or a required object is unavailable locally. Verify path, ownership and local objects.")
    return out.stdout.decode("utf-8", "strict")


def run_engine_verifier(repo, index, check):
    # Installed local engine only. Neither executable, DLL nor proof paths are
    # supplied by a tool caller. The engine resolves the associated proof.
    installed = Path(__file__).resolve().parents[1]
    dll = installed / "engine" / "bin" / "Release" / "net10.0" / "GmcSmeta.DevIndex.dll"
    try:
        if dll.resolve(strict=True) != dll or not dll.is_file():
            raise IndexErrorDetail("Installed cache verifier missing or relocated; build the local Forge Release engine.")
    except OSError as exc:
        raise IndexErrorDetail("Installed cache verifier unavailable; build the local Forge Release engine.") from exc
    check()
    try:
        done = subprocess.run(["dotnet", str(dll), "verify-cache", "--repo", str(repo), "--index", str(index)],
                              stdin=subprocess.DEVNULL, capture_output=True, timeout=120, check=False,
                              env=local_git_environment())
    except (OSError, subprocess.TimeoutExpired) as exc:
        raise IndexErrorDetail("Engine cache verification unavailable or timed out; rebuild before querying.") from exc
    check()
    if done.returncode or len(done.stdout) > 8192:
        raise IndexErrorDetail("Engine cache verification refused this graph; rebuild before querying.")
    try:
        result = json.loads(done.stdout)
    except (ValueError, UnicodeError) as exc:
        raise IndexErrorDetail("Invalid engine cache verification response; rebuild before querying.") from exc
    if not isinstance(result, dict):
        raise IndexErrorDetail("Invalid engine cache verification response; rebuild before querying.")
    return result


class IndexStore:
    def __init__(self, repo, index, verify_cache=False, lab_evidence_root=None, claims_config=None):
        self.repo = Path(repo).resolve(strict=True)
        self.index = Path(index).resolve(strict=False)
        if not self.repo.is_dir() or self.index.is_relative_to(self.repo):
            raise IndexErrorDetail("Use a checkout root and a separate index file outside the checkout.")
        if Path(git(self.repo, "rev-parse", "--show-toplevel").strip()).resolve() != self.repo:
            raise IndexErrorDetail("--repo must name the exact checkout root.")
        self.identity = None
        self.data = self.by_id = self.by_name = None
        self.verify_cache = verify_cache
        # Optional startup-only redacted evidence root; never selected by a
        # request tool or inferred from the repository.
        self.lab_evidence_root = lab_evidence_root
        # Startup-only path; validated by the authenticated claims bridge.
        self.claims_config = claims_config
        self.graph_digest = None
        self.cache_proof = None
        self._batch_snapshot = None
        self._batch_owner = None

    def verify_workspace(self, workspace):
        # The request is a checkout assertion, not a way to select another repo.
        # Reject different/remote paths lexically before any filesystem lookup
        # on a caller-supplied path. The configured repo is already canonical.
        if not isinstance(workspace, str) or not workspace or "\x00" in workspace:
            raise IndexErrorDetail("Workspace is required: use the actual checkout root of the calling agent.")
        path = Path(workspace)
        if not path.is_absolute() or ".." in path.parts or path != self.repo:
            raise IndexErrorDetail("Workspace mismatch: this MCP connection serves a different checkout. Use the correct local index/connection.")
        try:
            if path.resolve(strict=True) != self.repo:
                raise IndexErrorDetail("Workspace moved or changed; reconnect to the correct checkout.")
        except OSError as exc:
            raise IndexErrorDetail("Workspace unavailable; reconnect to the correct checkout.") from exc

    def _load(self):
        try:
            st = self.index.stat()
            # Engine publishes using atomic replacement. Re-open on change, never merge caches.
            identity = (st.st_dev, st.st_ino, st.st_size, st.st_mtime_ns)
            if identity == self.identity:
                return
            with self.index.open("rb") as stream:
                # Bind the exact parsed bytes to a digest on load. The explicit
                # batch checks this even in strict mode; cache-proof mode
                # additionally binds it to the installed engine's verifier.
                raw = stream.read()
                graph_digest = hashlib.sha256(raw).hexdigest()
                data = json.loads(raw)
                del raw
        except (OSError, ValueError, UnicodeError) as exc:
            raise IndexErrorDetail("Index missing or unreadable; build an index for this checkout.") from exc
        if not isinstance(data, dict) or type(data.get("schemaVersion")) is not int or data["schemaVersion"] != 1:
            raise IndexErrorDetail("Unsupported index schema; rebuild with the matching engine.")
        for k in ("files", "definitions", "references", "calls"):
            if not isinstance(data.get(k), list):
                raise IndexErrorDetail("Malformed index array: " + k)
        if "relations" in data and not isinstance(data["relations"], list):
            raise IndexErrorDetail("Malformed index array: relations")
        if (not re.fullmatch(r"[a-fA-F0-9]{40}|[a-fA-F0-9]{64}", str(data.get("repoSha", "")))
                or not re.fullmatch(r"[0-9a-f]{64}", str(data.get("sourceFingerprint", "")))):
            raise IndexErrorDetail("Malformed index identity.")
        self.data = data
        self.identity = identity
        self.graph_digest = graph_digest
        self.by_id = self.by_name = None

    def _verify_proof(self, head, check):
        data = self.data
        prov = data.get("provenance")
        if (not isinstance(prov, dict) or type(prov.get("schemaVersion")) is not int or prov["schemaVersion"] != 1
                or prov.get("indexedAtSha") != data["repoSha"]
                or any(not re.fullmatch(r"[0-9a-f]{64}", str(prov.get(k, ""))) for k in ("graphKey", "worktreeId"))):
            raise IndexErrorDetail("Graph has no supported cache provenance; rebuild with proof-enabled engine.")
        proof = run_engine_verifier(self.repo, self.index, check)
        expected = {"indexedAtSha": data["repoSha"], "verifiedRepoSha": head,
                    "sourceFingerprint": data["sourceFingerprint"], "graphSha256": self.graph_digest,
                    "graphKey": prov["graphKey"], "worktreeId": prov["worktreeId"]}
        if proof.get("verified") is not True or any(proof.get(k) != v for k, v in expected.items()):
            raise IndexErrorDetail("Engine proof does not bind this loaded graph and checkout; rebuild before querying.")
        # Do not accept a proof for a revision changed during verification.
        if git(self.repo, "rev-parse", "--verify", "HEAD").strip() != head:
            raise IndexErrorDetail("HEAD changed during cache verification; query again with a fresh graph.")
        return {**expected, "verificationMode": "engine_per_query"}

    def provenance_result(self):
        if self.cache_proof is None:
            return {}
        p = self.cache_proof
        return {k: p[k] for k in ("indexedAtSha", "verifiedRepoSha", "verificationMode")}

    def _batch_stamp(self, check):
        check()
        try:
            st = self.index.stat()
            identity = (st.st_dev, st.st_ino, st.st_size, st.st_mtime_ns)
            if identity != self.identity:
                raise IndexErrorDetail("Index changed during batch; no batch results returned.")
            if self.cache_proof is None:
                # Strict mode's ordinary source checks do not read the entire
                # cached graph again; explicitly bind the batch to its bytes.
                with self.index.open("rb") as stream:
                    digest = hashlib.file_digest(stream, "sha256").hexdigest()
                if digest != self.graph_digest:
                    raise IndexErrorDetail("Graph bytes changed during batch; no batch results returned.")
            # In proof mode the installed verifier hashes the graph itself.
            end = self.index.stat()
            if (end.st_dev, end.st_ino, end.st_size, end.st_mtime_ns) != identity:
                raise IndexErrorDetail("Index changed during batch; no batch results returned.")
        except OSError as exc:
            raise IndexErrorDetail("Index changed or became unreadable during batch; no batch results returned.") from exc
        check()
        return (identity, self.graph_digest, self.data["repoSha"], self.data["sourceFingerprint"],
                frozenset(self.verified_files), dict(self.cache_proof) if self.cache_proof else None)

    @contextmanager
    def batch_snapshot(self, check=lambda: None):
        # Only the single MCP worker executing this explicit batch may reuse
        # its read-only loaded graph. The private state always clears on error
        # or cancellation, and a real postflight precedes any returned results.
        if self._batch_snapshot is not None:
            raise IndexErrorDetail("Nested or concurrent batch is not supported.")
        data = self.fresh(check)
        before = self._batch_stamp(check)
        self._batch_snapshot, self._batch_owner = data, get_ident()
        try:
            yield
        finally:
            self._batch_snapshot = self._batch_owner = None
        check()
        post = self.fresh(check)
        after = self._batch_stamp(check)
        if post is not data or before != after:
            raise IndexErrorDetail("Checkout or index changed during batch; no batch results returned.")

    def fresh(self, check=lambda: None):
        if self._batch_snapshot is not None:
            if self._batch_owner != get_ident():
                raise IndexErrorDetail("Concurrent batch snapshot access refused.")
            check()
            return self._batch_snapshot
        self.cache_proof = None
        self._load()
        data = self.data
        head = git(self.repo, "rev-parse", "--verify", "HEAD").strip()
        if not self.verify_cache and head != data["repoSha"]:
            raise IndexErrorDetail("Stale index: HEAD changed. Rebuild before querying.")
        manifest = {}
        for f in data["files"]:
            p, h = f.get("path"), f.get("sha256")
            if (not isinstance(p, str) or not relevant(p) or "\\" in p or ":" in p or "\x00" in p
                    or any(part in {"", ".", ".."} for part in p.split("/"))
                    or not re.fullmatch(r"[0-9a-f]{64}", str(h)) or p in manifest):
                raise IndexErrorDetail("Unsafe or duplicate path, or invalid digest in index manifest.")
            manifest[p] = h
        current = git(self.repo, "ls-files", "-z", "--cached", "--others", "--exclude-standard",
                      "--", *ROOTS, *sorted(EXTRA)).split("\0")
        current_set = {p for p in current if relevant(p)}
        if not manifest or set(manifest) != current_set:
            raise IndexErrorDetail("Stale/incomplete index: source inventory changed. Include intended new sources in Git and rebuild.")
        fp = hashlib.sha256()
        for p in sorted(manifest, key=lambda x: x.encode("utf-16-be")):
            check()
            h = manifest[p]
            if not self.verify_cache:
                try:
                    f = (self.repo / p).resolve(strict=True)
                    if not f.is_relative_to(self.repo):
                        raise IndexErrorDetail("Indexed source is not inside the checkout.")
                    with f.open("rb") as stream:
                        actual = hashlib.file_digest(stream, "sha256").hexdigest()
                except OSError as exc:
                    raise IndexErrorDetail("Indexed source is missing or unreadable; rebuild before querying.") from exc
                if h != actual:
                    raise IndexErrorDetail("Stale index: content changed in " + p + ". Rebuild before querying.")
            fp.update((p + "\0" + h + "\n").encode("utf-8"))
        if fp.hexdigest() != data["sourceFingerprint"]:
            raise IndexErrorDetail("Index fingerprint does not match the verified source manifest.")
        if self.verify_cache:
            # The engine checks actual source/reference/toolchain bytes and graph
            # digest before/after. Verify every opted query, not cached evidence.
            self.cache_proof = self._verify_proof(head, check)
        self.verified_files = set(manifest)
        return data

    def _lookups(self):
        if self.by_id is None:
            ids, names = defaultdict(list), defaultdict(list)
            for d in self.data["definitions"]:
                sid, name = d["id"], d["name"]
                if sid not in ids:
                    names[name].append(sid)
                ids[sid].append(d)
            self.by_id, self.by_name = ids, names

    def exact_symbols_in_file(self, path, *, name=None, symbol=None):
        """Use complete verified batch declarations, not fuzzy/truncated search."""
        if self._batch_snapshot is None or (name is None)==(symbol is None):
            raise IndexErrorDetail("Exact file selector requires a verified batch and one selector.")
        self.fresh()  # enforce the existing snapshot-owner guard
        self._lookups()
        ids=[symbol] if symbol is not None else self.by_name.get(name,[])
        return sorted(sid for sid in ids if any(d["file"].casefold()==path.casefold()
                      for d in self.by_id.get(sid,[])))

    def query(self, tool, args, check=lambda: None):
        if tool == "find_mechanism":
            # The shared registry verifies the same store once; do not hash twice.
            from route_bridge import invoke_mechanism
            return invoke_mechanism(self, args, check)
        data = self.fresh(check)
        diag = data.get("diagnostics", {})
        completeness = bound(str(diag.get("completeness", "unspecified")), 80)
        meta = {"completeness": completeness}
        if tool == "status":
            return {**meta, "fresh": True, "schemaVersion": 1, "repoSha": data["repoSha"],
                    "sourceFingerprint": data["sourceFingerprint"], "generatedAt": data.get("generatedAt"),
                    "counts": {k: len(data[k]) for k in ("files", "definitions", "references", "calls", "relations") if k in data},
                    "relationsIndexed": "relations" in data,
                    "diagnostics": diagnostic_summary(diag),
                    **({"graphKey": self.cache_proof["graphKey"], "worktreeId": self.cache_proof["worktreeId"],
                        "graphSha256": self.cache_proof["graphSha256"]} if self.cache_proof else {})}
        limit = args.get("limit", 1 if tool=="source_excerpt" else 20)
        if tool in {"xaml_routes", "task_context", "context_pack"}:
            # The internal verified revision is supplied only from the actual
            # engine verification for this query. Never rewrite graph repoSha
            # or allow the caller to choose a revision through the route API.
            if "verifiedRepoSha" in args:
                raise IndexErrorDetail("Verified revision cannot be supplied by a caller.")
            route_args = dict(args)
            if self.cache_proof is not None:
                route_args["verifiedRepoSha"] = self.cache_proof["verifiedRepoSha"]
            from route_bridge import invoke
            return invoke(tool, self.repo, data, route_args)
        self._lookups()
        if tool in {"implementations", "impact"}:
            if "relations" not in data:
                raise IndexErrorDetail("Semantic relations not indexed; rebuild with an engine that indexes them.")
            meta["indexed"] = True
        if tool == "search_symbols":
            q = args["query"].casefold()
            ids = []
            for sid, decls in self.by_id.items():
                name = decls[0]["name"].casefold()
                rank = (0 if q == name else 1 if name.startswith(q) else 2 if q in name
                        else 3 if q in sid.casefold() else 4)
                if rank < 4:
                    ids.append((rank, name, sid))
            ids.sort()
            rows = [self.candidate(sid) for _, _, sid in ids[:limit]]
            return bounded_result(rows, len(ids), **meta)
        key = args["symbol"]
        ids = [key] if key in self.by_id else self.by_name.get(key, [])
        if len(ids) != 1:
            return bounded_result([self.candidate(sid) for sid in sorted(ids)[:limit]], len(ids),
                                  ambiguous=len(ids) > 1, found=bool(ids), **meta)
        sid = ids[0]
        if tool == "definition":
            ds = self.by_id[sid]
            return bounded_result([self.decl(d) for d in ds[:limit]], len(ds), **meta)
        if tool == "source_excerpt":
            before,after=args.get("before",3),args.get("after",20)
            if (type(before) is not int or not 0<=before<=20 or type(after) is not int or
                    not 0<=after<=40 or type(limit) is not int or not 1<=limit<=3):
                raise ValueError("Excerpt bounds: before 0..20, after 0..40, limit 1..3.")
            ds=self.by_id[sid]
            rows=[self._source_excerpt(d,before,after,check) for d in ds[:limit]]
            return bounded_result(rows,len(ds),**meta,scope="exact indexed declaration excerpts; UTF-8 lines only")
        if tool == "implementations":
            relations = self._incoming_relations(sid, check)
            return bounded_result(relations[:limit], len(relations), **meta)
        if tool == "impact":
            return self._impact(sid, limit, check, **meta)
        table, match = {"references": ("references", "symbolId"), "callers": ("calls", "calleeId"),
                        "callees": ("calls", "callerId")}[tool]
        # Iterate a compact read-only array; no second full copy of large edge tables.
        total, rows = 0, []
        for i, edge in enumerate(data[table]):
            if i % 4096 == 0:
                check()
            if edge[match] == sid:
                total += 1
                if len(rows) < limit:
                    self._coordinate(edge)
                    rows.append({k: edge[k] for k in ("file", "line", "column", "kind", "callerId",
                                                       "calleeId", "symbolId") if k in edge})
        return bounded_result(rows, total, **meta)

    def _incoming_relations(self, sid, check):
        # Relations are directed from a concrete declaration to its declared
        # interface/base target. Partial declarations may share a stable ID.
        found = {}
        for i, edge in enumerate(self.data["relations"]):
            if i % 4096 == 0:
                check()
            if edge["targetId"] != sid:
                continue
            self._coordinate(edge)
            source, kind = edge["sourceId"], edge["kind"]
            if source not in self.by_id or source == sid or kind not in RELATION_KINDS:
                raise IndexErrorDetail("Index contains an invalid semantic relation; rebuild before querying.")
            row = {k: edge[k] for k in ("sourceId", "targetId", "kind", "file", "line", "column")}
            key = (kind, source)
            prior = found.get(key)
            loc = (row["file"], row["line"], row["column"])
            if prior is None or loc < (prior["file"], prior["line"], prior["column"]):
                found[key] = row
        return sorted(found.values(), key=lambda r: (r["file"], r["line"], r["column"], r["kind"], r["sourceId"]))

    def _impact(self, sid, limit, check, **meta):
        per_file = {}

        def add(edge, category):
            self._coordinate(edge)
            path = edge["file"]
            row = per_file.setdefault(path, {"file": path, "references": 0, "calls": 0, "relations": 0})
            row[category] += 1
            if (edge["line"], edge["column"]) < (row.get("line", float("inf")), row.get("column", float("inf"))):
                row.update(line=edge["line"], column=edge["column"])

        # Keep category counts separate: a call site can be a reference too.
        # Counts must not be added as though they were distinct edited locations.
        for table, field in (("references", "symbolId"), ("calls", "calleeId")):
            for i, edge in enumerate(self.data[table]):
                if i % 4096 == 0:
                    check()
                if edge[field] == sid:
                    add(edge, table)
        for edge in self._incoming_relations(sid, check):
            add(edge, "relations")

        modules = {}
        for path, row in per_file.items():
            project = next((p.rstrip("/") for p in ROOTS if path.startswith(p)), "linked launcher")
            summary = modules.setdefault(project, {"project": project, "files": 0, "references": 0, "calls": 0, "relations": 0})
            summary["files"] += 1
            for key in ("references", "calls", "relations"):
                summary[key] += row[key]
        rows = [per_file[p] for p in sorted(per_file)]
        return bounded_result(rows[:limit], len(rows), **meta, scope="direct", complete=False,
                              modules=[modules[k] for k in sorted(modules)],
                              limitations="Exact incoming evidence only; counts overlap, no transitive, XAML, runtime, or test-selection guarantee.")

    def _source_excerpt(self,decl,before,after,check):
        row=self.decl(decl)
        name=row["file"]
        if PurePosixPath(name).suffix.lower()!=".cs":
            raise IndexErrorDetail("Source excerpts require indexed C# source.")
        hashes=[f["sha256"] for f in self.data["files"] if f["path"]==name]
        if len(hashes)!=1:
            raise IndexErrorDetail("Source excerpt has no exact manifest hash.")
        check()
        try:
            path=(self.repo/name).resolve(strict=True)
            if not path.is_relative_to(self.repo):
                raise IndexErrorDetail("Indexed excerpt path left the checkout.")
            with path.open("rb") as stream:
                raw=stream.read(MAX_EXCERPT_SOURCE_BYTES+1)
        except OSError as exc:
            raise IndexErrorDetail("Indexed excerpt source is missing or unreadable.") from exc
        if len(raw)>MAX_EXCERPT_SOURCE_BYTES:
            raise ValueError("Source file exceeds excerpt size limit.")
        if hashlib.sha256(raw).hexdigest()!=hashes[0]:
            raise IndexErrorDetail("Stale excerpt: indexed source bytes changed; rebuild before querying.")
        check()
        try:
            body=raw.decode("utf-8-sig","strict")
        except UnicodeError as exc:
            raise ValueError("Source excerpt requires UTF-8 text.") from exc
        # Roslyn coordinates are source lines. Refuse unusual separators rather
        # than presenting a potentially wrong line number as exact evidence.
        if any(sep in body for sep in ("\u0085","\u2028","\u2029","\x0b","\x0c")):
            raise ValueError("Source uses unsupported line separators for exact excerpts.")
        lines=re.split(r"\r\n|\n|\r",body)
        line=row["line"]
        if line>len(lines):
            raise IndexErrorDetail("Indexed declaration line is outside the verified source.")
        lo,hi=max(1,line-before),min(len(lines),line+after)
        wanted=(lo,hi)
        def excerpt(): return "\n".join(lines[lo-1:hi])
        while len(excerpt().encode("utf-8"))>MAX_EXCERPT_TEXT_BYTES:
            if hi>line:
                hi-=1
            elif lo<line:
                lo+=1
            else:
                raise ValueError("Declaration line alone exceeds excerpt text budget.")
        return dict(row,startLine=lo,endLine=hi,text=excerpt(),sourceSha256=hashes[0],
                    budgetTrimmed=(lo,hi)!=wanted)

    def _coordinate(self, row):
        if (row.get("file") not in self.verified_files or type(row.get("line")) is not int or row["line"] < 1
                or type(row.get("column")) is not int or row["column"] < 1):
            raise IndexErrorDetail("Index contains an invalid source coordinate; rebuild before querying.")

    def decl(self, d):
        self._coordinate(d)
        row = {k: d[k] for k in ("id", "name", "kind", "container", "assembly", "file", "line", "column") if k in d}
        row["signature"] = bound(d.get("signature") or "", 350)
        return row

    def candidate(self, sid):
        decls = self.by_id[sid]
        return dict(self.decl(decls[0]), declarations=len(decls))


def diagnostic_summary(diag):
    # Never echo compiler source lines, full exceptions or unbounded logs.
    result = {}
    for key, value in list(diag.items())[:30]:
        if isinstance(value, (int, float, bool)) or value is None:
            result[key] = value
        elif key in ("completeness", "scope") and isinstance(value, str):
            result[key] = bound(value, 180)
        elif key == "projects" and isinstance(value, list):
            result[key] = [{k: bound(v, 120) if isinstance(v, str) else v for k, v in p.items()
                            if k in ("assembly", "tfm", "sourceFiles", "compilerErrorCount")
                            and type(v) in (str, int)} for p in value[:2] if isinstance(p, dict)]
        elif isinstance(value, list):
            result[key + "Count"] = len(value)
        elif isinstance(value, dict):
            result[key] = {k: v for k, v in list(value.items())[:24] if type(v) in (int, bool)}
    return result
