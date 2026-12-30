"""Read-only, bounded queries against a pinned Roslyn index. Python stdlib only."""
from __future__ import annotations

import hashlib
import json
import re
import subprocess
from collections import defaultdict
from pathlib import Path, PurePosixPath

ROOTS = ("src/GmcSmeta.App/", "src/GmcSmeta.Core/")
EXTRA = {"src/GmcSmeta.Core/GmcSmeta.Core.csproj", "src/GmcSmeta.App/GmcSmeta.App.csproj",
         "src/Directory.Build.targets", "tools/launcher/GmcSmeta.Launcher/OfficeRuntimeLaunchProfile.cs"}
RELATION_KINDS = {"implements", "overrides", "inherits"}
MAX_LIMIT = 50
MAX_RESULT_BYTES = 32768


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


def git(repo, *args):
    try:
        # Never change Git configuration, update the index, run hooks or contact a remote.
        out = subprocess.run(["git", "--no-optional-locks", "-C", str(repo), *args],
                             stdin=subprocess.DEVNULL, capture_output=True, timeout=30, check=False)
    except (OSError, subprocess.TimeoutExpired) as exc:
        raise IndexErrorDetail("Cannot inspect the local Git checkout.") from exc
    if out.returncode:
        raise IndexErrorDetail("Git refused the local checkout. Verify its path and ownership under your account.")
    return out.stdout.decode("utf-8", "strict")


class IndexStore:
    def __init__(self, repo, index):
        self.repo = Path(repo).resolve(strict=True)
        self.index = Path(index).resolve(strict=False)
        if not self.repo.is_dir() or self.index.is_relative_to(self.repo):
            raise IndexErrorDetail("Use a checkout root and a separate index file outside the checkout.")
        if Path(git(self.repo, "rev-parse", "--show-toplevel").strip()).resolve() != self.repo:
            raise IndexErrorDetail("--repo must name the exact checkout root.")
        self.identity = None
        self.data = self.by_id = self.by_name = None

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
                data = json.load(stream)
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
        self.by_id = self.by_name = None

    def fresh(self, check=lambda: None):
        self._load()
        data = self.data
        head = git(self.repo, "rev-parse", "--verify", "HEAD").strip()
        if head != data["repoSha"]:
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
            try:
                f = (self.repo / p).resolve(strict=True)
                if not f.is_relative_to(self.repo):
                    raise IndexErrorDetail("Indexed source is not inside the checkout.")
                with f.open("rb") as stream:
                    h = hashlib.file_digest(stream, "sha256").hexdigest()
            except OSError as exc:
                raise IndexErrorDetail("Indexed source is missing or unreadable; rebuild before querying.") from exc
            if h != manifest[p]:
                raise IndexErrorDetail("Stale index: content changed in " + p + ". Rebuild before querying.")
            fp.update((p + "\0" + h + "\n").encode("utf-8"))
        if fp.hexdigest() != data["sourceFingerprint"]:
            raise IndexErrorDetail("Index fingerprint does not match the verified source manifest.")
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
                    "diagnostics": diagnostic_summary(diag)}
        limit = args.get("limit", 20)
        if tool in {"xaml_routes", "task_context", "context_pack"}:
            # Import only the sibling module installed with this server, not arbitrary checkout code.
            from route_bridge import invoke
            return invoke(tool, self.repo, data, args)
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
