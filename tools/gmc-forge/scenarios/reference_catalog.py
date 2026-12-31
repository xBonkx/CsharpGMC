"""Trusted installed scenario catalog and bounded exact Git references (no graph or test runner)."""
from __future__ import annotations

import importlib.util
import json
from pathlib import Path, PurePosixPath
import re

HERE = Path(__file__).resolve().parent
MCP = HERE.parents[1] / "dev-index" / "mcp"
REGISTRY = HERE / "scenario_refs.json"
MAX_BLOB = 3 * 1024 * 1024
MAX_PINNED_BYTES = 8 * 1024 * 1024
MAX_PINNED_FILES = 64
MAX_BYTES = 32768
MAX_REGISTRY = 64 * 1024
BACKEND_REVIEW_BLOCKED = "BLOCKED_BACKEND_REVIEW_REQUIRED"
SHA = re.compile(r"(?:[0-9a-f]{40}|[0-9a-f]{64})\Z")
SOURCE_PREFIXES = ("src/GmcSmeta.App/", "src/GmcSmeta.Core/", "tests/GmcSmeta.App.Checks/")
MODULE = None


def shared_git():
    """Import the existing Git reader from the installed tool, never the queried checkout."""
    global MODULE
    if MODULE is None:
        spec = importlib.util.spec_from_file_location("_gmc_scenario_shared_index", MCP / "index_store.py")
        if not spec or spec.loader is None:
            raise ValueError("installed index reader unavailable")
        mod = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(mod)
        MODULE = mod
    return MODULE.git


def key(value):
    if not isinstance(value, str) or not value.strip() or len(value) > 120 or any(ord(c)<32 for c in value):
        raise ValueError("one exact scenario ID required")
    return re.sub(r"^№\s+", "№", value.strip()).casefold()


def safe_path(value, source=False):
    if (not isinstance(value,str) or len(value)>220 or "\\" in value or ":" in value or "\0" in value or
            value.startswith("/") or any(p in {"",".",".."} for p in value.split("/"))):
        return False
    if source:
        return value.startswith(SOURCE_PREFIXES) and PurePosixPath(value).suffix==".cs"
    return value.startswith("docs/") and PurePosixPath(value).suffix==".md"


def check_reference(ref, anchor_field, source=False):
    if not isinstance(ref,dict) or not safe_path(ref.get("path"),source):
        raise ValueError("invalid pinned reference path")
    anchor=ref.get(anchor_field)
    if not isinstance(anchor,str) or not anchor.strip() or len(anchor)>700 or any(ord(c)<32 for c in anchor):
        raise ValueError("invalid exact locator")


def validate_catalog(catalog):
    if (not isinstance(catalog,dict) or catalog.get("schemaVersion")!=1 or
        not isinstance(catalog.get("scenarios"),list) or not 1<=len(catalog["scenarios"])<=64):
        raise ValueError("invalid scenario reference registry")
    seen=set()
    for row in catalog["scenarios"]:
        if not isinstance(row,dict):
            raise ValueError("invalid scenario row")
        variant=key(row.get("variantId"))
        if variant in seen:
            raise ValueError("duplicate stable variant ID")
        seen.add(variant)
        aliases=row.get("aliases")
        if not isinstance(aliases,list) or len(aliases)>8:
            raise ValueError("invalid scenario aliases")
        for a in aliases:
            key(a)
        key(row.get("contextId"))
        label=row.get("feature")
        if not isinstance(label,str) or len(label)>180 or any(ord(c)<32 for c in label):
            raise ValueError("invalid feature label")
        # Optional deny-only metadata: absence preserves older reference plans.
        # A catalog row can document a missing backend, never grant admission.
        if "backendReviewRequired" in row and row["backendReviewRequired"] is not True:
            raise ValueError("backendReviewRequired must be true when present")
        check_reference(row.get("taskReference"),"locator")
        entries=row.get("entryReferences")
        if not isinstance(entries,list) or not 1<=len(entries)<=8:
            raise ValueError("invalid entry references")
        for entry in entries:
            check_reference(entry,"signature",True)
        check_reference(row.get("testReference"),"signature",True)
        runner=row.get("runner")
        check_reference(runner,"signature",True)
        if (runner["path"]!="tests/GmcSmeta.App.Checks/Program.cs" or
            not re.fullmatch(r"--[a-z0-9-]{1,90}",str(runner.get("flag",""))) or
            ('"'+runner["flag"]+'"') not in runner["signature"]):
            raise ValueError("invalid existing runner selector")
        historical=row.get("historicalReference")
        check_reference(historical,"anchor")
        if not SHA.fullmatch(str(historical.get("commit",""))):
            raise ValueError("historical reference must use an immutable Git SHA")
        if historical.get("kind") not in {"explicit-historical-pass","residual-record"}:
            raise ValueError("unknown historical proof reference kind")
        if historical["kind"]=="explicit-historical-pass":
            identity=historical.get("acceptanceId")
            key(identity)
            marker=historical.get("passMarker")
            if (not isinstance(marker,str) or len(marker)>120 or
                not re.search(r"\b"+re.escape(identity)+r"\b",marker) or
                not re.fullmatch(r"\*\*[^\r\n*]+\*\*\s*[-–—]\s*PASS",marker)):
                raise ValueError("explicit historical PASS marker required")
        if row.get("fixturePolicy")!="fresh-approved-isolated-native-fixture":
            raise ValueError("fixture isolation policy required")
    return catalog


def load_catalog():
    with REGISTRY.open("rb") as stream:
        raw = stream.read(MAX_REGISTRY+1)
    if len(raw)>MAX_REGISTRY:
        raise ValueError("scenario reference registry too large")
    return validate_catalog(json.loads(raw.decode("utf-8-sig")))


def select(catalog, value):
    query=key(value)
    return [r for r in catalog["scenarios"] if query in {key(r["variantId"]),*(key(a) for a in r["aliases"])}]


def for_context(catalog, value):
    """Exact canonical task lookup; discovery only, never pick a runner by parent ID."""
    query=key(value)
    return [r for r in catalog["scenarios"] if key(r["contextId"])==query]


def describe_context_variants(catalog, value, limit):
    variants=for_context(catalog,value)
    if not variants:
        return None
    cap=min(limit,8)
    return {"status":"VARIANTS_AVAILABLE","candidateCount":len(variants),
            "variants":[{"variantId":r["variantId"],"feature":r["feature"]} for r in variants[:cap]],
            "variantCandidatesTruncated":len(variants)>cap,
            "executionAllowed":False,"currentPass":False}


class Pinned:
    def __init__(self, path):
        self.root=Path(path).resolve(strict=True)
        self.git=shared_git()
        if Path(self.git(self.root,"rev-parse","--show-toplevel").strip()).resolve(strict=True)!=self.root:
            raise ValueError("repo must be exact checkout root")
        self.sha=self.git(self.root,"rev-parse","--verify","HEAD").strip()
        if not SHA.fullmatch(self.sha):
            raise ValueError("invalid repo SHA")
        self._init_blob_cache()

    def _init_blob_cache(self):
        # Request-local only: pinned commits are immutable. Never cache dirty
        # state, HEAD or failures; next invocation always reads its own tree.
        self._blobs={}
        self._blob_bytes=0

    @classmethod
    def from_route_repo(cls, root):
        """Reuse the already verified route checkout/HEAD and its Git reader."""
        result=cls.__new__(cls)
        result.root=root.root
        result.sha=root.sha
        result.git=lambda _path,*args: root.git(*args).decode("utf-8","strict")
        result._init_blob_cache()
        return result

    def blob(self, sha, path, source=False):
        if not SHA.fullmatch(sha) or not safe_path(path,source):
            return None
        key=(sha,path)
        if key in self._blobs:
            return self._blobs[key]
        try:
            row=self.git(self.root,"ls-tree","-z",sha,"--",path).rstrip("\0")
            if "\0" in row or not row:
                return None
            meta, name=row.split("\t",1)
            mode, kind, oid=meta.split()
            if name!=path or mode not in {"100644","100755"} or kind!="blob" or not SHA.fullmatch(oid):
                return None
            size=int(self.git(self.root,"cat-file","-s",oid).strip())
            if not 0<=size<=MAX_BLOB:
                return None
            raw=self.git(self.root,"cat-file","blob",oid)
            if len(raw.encode("utf-8"))!=size:
                return None
            lines=tuple(raw.splitlines())
            # Count raw bytes plus conservative per-line overhead. Once the
            # cache is full the exact uncached read path remains available.
            cost=size+64*len(lines)
            if len(self._blobs)<MAX_PINNED_FILES and self._blob_bytes+cost<=MAX_PINNED_BYTES:
                self._blobs[key]=lines
                self._blob_bytes+=cost
            return lines
        except (ValueError,OSError,UnicodeError):
            return None

    def dirty(self, paths):
        return set(self.git(self.root,"diff","--no-ext-diff","--no-textconv","--name-only","-z",self.sha,
                            "--",*paths).split("\0"))-{""}

    def locate(self, reference, field, source=False, sha=None):
        revision=sha or self.sha
        result={"file":reference["path"],"revision":revision,"resolution":"unresolved",
                "evidence":"pinned Git literal, not a semantic call edge"}
        lines=self.blob(revision,reference["path"],source)
        if lines is None:
            result["reason"]="missing, not a regular Git blob or outside size limit"
            return result
        anchor=reference[field]
        # Method/runner signatures are exact line content (ignoring indentation).
        # Document anchors are exact literal occurrences; multiple occurrences are ambiguous.
        locations=[i for i,line in enumerate(lines,1) if
                   (line.strip()==anchor if source else anchor in line)]
        if len(locations)!=1:
            result.update(reason="exact locator missing or ambiguous",matches=len(locations))
            return result
        line=locations[0]
        result.update(resolution="resolved",line=line)
        if source:
            result["signature"]=anchor
        return result

    def historical(self, ref):
        result=self.locate(ref,"anchor",sha=ref["commit"])
        result.update(kind=ref["kind"],currentPass=False)
        if result["resolution"]!="resolved":
            result["historicalStatus"]="proof reference unresolved"
            return result
        if ref["kind"]=="explicit-historical-pass":
            lines=self.blob(ref["commit"],ref["path"])
            anchor_line=lines[result["line"]-1] if lines else ""
            # Exact ID and explicit PASS must occur together on the anchored evidence line.
            if re.search(re.escape(ref["passMarker"])+r"(?!\w)",anchor_line):
                result["historicalStatus"]="documented historical PASS for scoped ID"
            else:
                result.update(resolution="unresolved",historicalStatus="explicit historical PASS unresolved",
                              reason="anchored line does not state PASS for exact ID")
        else:
            result["historicalStatus"]="residual record reference present; not a native PASS assertion"
        return result



def resolve_references(root, ref, *, compact=False, limit=8):
    """Single exact-literal resolver shared by verify_plan, context_pack and scenario_refs.

    A returned pointer never claims a semantic call, successful current test or
    permission to run an isolated fixture. The catalog is trusted installed metadata.
    """
    sources=ref["entryReferences"]+[ref["testReference"],ref["runner"]]
    all_entries=[root.locate(x,"signature",True) for x in ref["entryReferences"]]
    task=root.locate(ref["taskReference"],"locator")
    test=root.locate(ref["testReference"],"signature",True)
    runner=root.locate(ref["runner"],"signature",True)
    history=root.historical(ref["historicalReference"])
    dirty=sorted(root.dirty([x["path"] for x in sources]+[ref["taskReference"]["path"]]))
    checks=all_entries+[task,test,runner]
    state=("BLOCKED_SOURCE_REFERENCE" if dirty or any(x["resolution"]!="resolved" for x in checks)
           else "BLOCKED_HISTORICAL_REFERENCE" if history["resolution"]!="resolved" else "POINTERS_RESOLVED")
    if compact:
        def pointer(r, historical=False):
            fields=("file","line","resolution","reason")
            if historical:
                fields+=("revision","kind","historicalStatus","currentPass")
            return {k:r[k] for k in fields if k in r}
        entry_rows=[pointer(x) for x in all_entries[:limit]]
        task,test,runner,history=pointer(task),pointer(test),pointer(runner),pointer(history,True)
    else:
        entry_rows=all_entries
    result={"variantId":ref["variantId"],"feature":ref["feature"],"canonicalContextId":ref["contextId"],
            "repoSha":root.sha,"runnerFlag":ref["runner"]["flag"],"fixturePolicy":ref["fixturePolicy"],
            "status":state,"currentPass":False,"executionAllowed":False,
            "taskReference":task,"entryReferences":entry_rows,"testReference":test,
            "runnerReference":runner,"historicalReference":history,
            "changedSourcePaths":dirty,
            "entryReferencesTruncated":len(entry_rows)<len(all_entries),
            "evidence":"exact pinned Git literal pointers; no current test/SQL/acceptance execution"}
    if ref.get("backendReviewRequired") is True:
        result.update(backendReviewRequired=True,executionStatus=BACKEND_REVIEW_BLOCKED)
    return result


def lookup_at(root, catalog, task_id, limit=8):
    """Resolve one exact ID on an existing pinned snapshot; never choose a runner from a parent-only discovery list."""
    if type(limit) is not int or not 1<=limit<=8:
        raise ValueError("limit must be 1..8")
    key(task_id)
    matches=select(catalog,task_id)
    canonical=task_id
    if len(matches)==1:
        canonical=matches[0]["contextId"]
        refs=resolve_references(root,matches[0],compact=True,limit=limit)
    elif len(matches)>1:
        refs={"status":"AMBIGUOUS_VARIANT","candidateCount":len(matches),
              "candidateIds":[r["variantId"] for r in matches[:limit]],
              "candidateIdsTruncated":len(matches)>limit,
              "executionAllowed":False,"currentPass":False}
    else:
        refs=describe_context_variants(catalog,task_id,limit) or {
            "status":"UNKNOWN_SCENARIO","executionAllowed":False,"currentPass":False}
    return canonical,refs


def lookup_references(repo, task_id, limit=8):
    """Pinned Git-only scenario evidence; no Roslyn dependency, no runtime admission."""
    if type(limit) is not int or not 1<=limit<=8:
        raise ValueError("limit must be 1..8")
    key(task_id)
    root=Pinned(repo)
    _,refs=lookup_at(root,load_catalog(),task_id,limit)
    if root.git(root.root,"rev-parse","--verify","HEAD").strip()!=root.sha:
        raise ValueError("HEAD changed while reading scenario references; retry")
    return {"repoSha":root.sha,"scope":"registered Git pointers only; not full task context",
            "scenarioReferences":refs,"executionAllowed":False,"currentPass":False}


def audit_references(repo, limit=12, *, catalog=None):
    """Check all registered current pointers; unavailable historical evidence is unknown."""
    if type(limit) is not int or not 1<=limit<=50:
        raise ValueError("limit must be 1..50")
    root=Pinned(repo)
    if catalog is None:
        catalog=load_catalog()
    counts={"registeredVariants":len(catalog["scenarios"]),"resolvedVariants":0,
            "resolvedCurrentPointers":0,"staleCurrentPointers":0,"unverifiedCurrentPointers":0,
            "unverifiedHistoricalVariants":0,"dirtyVariants":0}
    findings=[]
    for ref in catalog["scenarios"]:
        resolved=resolve_references(root,ref)
        counts["resolvedVariants"]+=resolved["status"]=="POINTERS_RESOLVED"
        counts["dirtyVariants"]+=bool(resolved["changedSourcePaths"])
        counts["unverifiedHistoricalVariants"]+=resolved["historicalReference"]["resolution"]!="resolved"
        pairs=[("task",resolved["taskReference"]),("test",resolved["testReference"]),
               ("runner",resolved["runnerReference"])]
        pairs.extend(("entry",p) for p in resolved["entryReferences"])
        for role,pointer in pairs:
            if pointer["resolution"]=="resolved":
                counts["resolvedCurrentPointers"]+=1
                continue
            if pointer.get("reason")=="exact locator missing or ambiguous":
                counts["staleCurrentPointers"]+=1
                if len(findings)<min(limit,12):
                    findings.append({"variantId":ref["variantId"],"role":role,
                                     "file":pointer["file"],"matches":pointer["matches"],
                                     "reason":pointer["reason"]})
            else:
                counts["unverifiedCurrentPointers"]+=1
    if root.git(root.root,"rev-parse","--verify","HEAD").strip()!=root.sha:
        raise ValueError("HEAD changed while auditing scenario references; retry")
    return {"repoSha":root.sha,"scope":"registered committed pointers only; historic gaps are unknown",
            "counts":counts,"stalePointers":findings,
            "truncated":len(findings)<counts["staleCurrentPointers"],
            "executionAllowed":False,"currentPass":False}
