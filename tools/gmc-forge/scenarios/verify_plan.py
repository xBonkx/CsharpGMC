"""Read-only scenario reference resolver. No DB, test invocation, or fixture creation."""
from __future__ import annotations

import argparse
import importlib.util
import json
from pathlib import Path, PurePosixPath
import re
import subprocess
import sys

HERE = Path(__file__).resolve().parent
MCP = HERE.parents[1] / "dev-index" / "mcp"
REGISTRY = HERE / "scenario_refs.json"
MAX_BLOB = 3 * 1024 * 1024
MAX_BYTES = 32768
MAX_REGISTRY = 64 * 1024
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


class Pinned:
    def __init__(self, path):
        self.root=Path(path).resolve(strict=True)
        self.git=shared_git()
        if Path(self.git(self.root,"rev-parse","--show-toplevel").strip()).resolve(strict=True)!=self.root:
            raise ValueError("repo must be exact checkout root")
        self.sha=self.git(self.root,"rev-parse","--verify","HEAD").strip()
        if not SHA.fullmatch(self.sha):
            raise ValueError("invalid repo SHA")

    def blob(self, sha, path, source=False):
        if not SHA.fullmatch(sha) or not safe_path(path,source):
            return None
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
            return self.git(self.root,"cat-file","blob",oid).splitlines()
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


def query_context(root, index, task_id, limit, *, verify_cache=False):
    """Use the same server CLI/freshness checks. No independent graph or stale-index fallback."""
    if index is None:
        return {"resolution":"blocked","reason":"explicit fresh index required"}
    try:
        # The existing MCP adapter owns SHA/fingerprint validation and bounded context construction.
        child=subprocess.run([sys.executable,"-B",str(MCP/"server.py"),"--repo",str(root.root),
                              "--index",str(index),*(["--verify-cache"] if verify_cache else []),"query","context_pack",
                              json.dumps({"task_id":task_id,"limit":limit},separators=(",",":"))],
                             stdin=subprocess.DEVNULL,capture_output=True,check=False,timeout=90)
        if child.returncode!=0 or len(child.stdout)>MAX_BYTES:
            return {"resolution":"blocked","reason":"existing context API unavailable, stale or rejected; rebuild exact index"}
        result=json.loads(child.stdout)
        if (not isinstance(result,dict) or not isinstance(result.get("task"),dict) or
            key(result["task"].get("id"))!=key(task_id)):
            return {"resolution":"blocked","reason":"context identity mismatch"}
        if verify_cache:
            # The MCP envelope intentionally preserves the graph's original repoSha.
            # Only verifiedRepoSha attests to the current checkout after engine verification.
            indexed=result.get("indexedAtSha")
            if (not isinstance(indexed,str) or not SHA.fullmatch(indexed) or
                result.get("repoSha")!=indexed or result.get("verifiedRepoSha")!=root.sha):
                return {"resolution":"blocked","reason":"explicit cache verification provenance absent or mismatched"}
        elif result.get("repoSha")!=root.sha:
            return {"resolution":"blocked","reason":"context identity mismatch"}
        if not result.get("records") or not result["task"].get("exactRecords"):
            return {"resolution":"blocked","reason":"no exact current task record/criterion was established"}
        # Preserve source-literal status/records, criteria and existing route candidates. Never expose raw logs.
        return {"resolution":"resolved","task":result["task"],"records":result.get("records",[]),
                **{k:result[k] for k in ("indexedAtSha","verifiedRepoSha","verificationMode") if k in result},
                "sectionDetails":result.get("sectionDetails",[]),"sites":result.get("sites",[]),
                "symbols":result.get("symbols",[]),"calls":result.get("calls",[]),
                "linkedReferences":result.get("linkedReferences",[]),"truncated":bool(result.get("truncated"))}
    except (ValueError,OSError,subprocess.SubprocessError):
        return {"resolution":"blocked","reason":"existing context API unavailable or invalid; inspect exact index"}


def bounded(result):
    context=result.get("context",{})
    keys=("calls","symbols","sites","linkedReferences","sectionDetails","records")
    def bytes_count():
        return len(json.dumps(result,ensure_ascii=False,separators=(",",":")).encode())
    while bytes_count()>MAX_BYTES:
        candidates=[k for k in keys if isinstance(context.get(k),list) and context[k]]
        if not candidates:
            raise ValueError("scenario metadata exceeds output budget")
        context[max(candidates,key=lambda k:len(json.dumps(context[k],ensure_ascii=False)))].pop()
        context["truncated"]=True
    return result


def _plan(repo,index,scenario_id,limit,catalog,*,verify_cache=False):
    base={"query":scenario_id,"executionAllowed":False,"currentPass":False,"runs":0}
    candidates=select(catalog,scenario_id)
    if len(candidates)!=1:
        return dict(base,planStatus="UNKNOWN_SCENARIO" if not candidates else "AMBIGUOUS_SCENARIO",
                    candidateIds=[r["variantId"] for r in candidates][:8])
    ref=candidates[0]
    root=Pinned(repo)
    result=dict(base,repoSha=root.sha,variantId=ref["variantId"],feature=ref["feature"],
                canonicalContextId=ref["contextId"],fixturePolicy=ref["fixturePolicy"],
                runnerFlag=ref["runner"]["flag"],
                executionStatus="BLOCKED_FRESH_MANIFEST_REQUIRED",
                executionPrerequisites=["explicit authorization for a fresh isolated fixture",
                  "exact manifest, deployment, epoch and one-attempt admission verified by existing runner",
                  "current build and independent native readback; unknown commit/timeout never replay"],
                boundary="Read-only plan. A historical proof or checklist is never current PASS.")
    result["taskReference"]=root.locate(ref["taskReference"],"locator")
    sources=ref["entryReferences"]+[ref["testReference"],ref["runner"]]
    result["entryReferences"]=[root.locate(x,"signature",True) for x in ref["entryReferences"]]
    result["testReference"]=root.locate(ref["testReference"],"signature",True)
    result["runnerReference"]=root.locate(ref["runner"],"signature",True)
    result["historicalReference"]=root.historical(ref["historicalReference"])
    dirty=root.dirty([x["path"] for x in sources]+[ref["taskReference"]["path"]])
    result["changedSourcePaths"]=sorted(dirty)
    result["context"]=query_context(root,index,ref["contextId"],limit,verify_cache=verify_cache)
    checks=result["entryReferences"]+[result["testReference"],result["runnerReference"],result["taskReference"]]
    if root.git(root.root,"rev-parse","--verify","HEAD").strip()!=root.sha:
        # Don't return mixed-SHA evidence when HEAD moved mid-query.
        return dict(base,planStatus="BLOCKED_HEAD_CHANGED",reason="retry with a stable checkout")
    if dirty or any(x["resolution"]!="resolved" for x in checks):
        result["planStatus"]="BLOCKED_SOURCE_REFERENCE"
    elif result["context"]["resolution"]!="resolved":
        result["planStatus"]="BLOCKED_INDEX"
    elif result["historicalReference"]["resolution"]!="resolved":
        result["planStatus"]="BLOCKED_HISTORICAL_REFERENCE"
    else:
        result["planStatus"]="READY_PLAN_ONLY"
    return bounded(result)


def verify_plan(repo,index,scenario_id,limit=15,*,verify_cache=False):
    """Return only a plan from trusted scenario references and an exact checkout/index."""
    key(scenario_id)
    if isinstance(limit,bool) or not isinstance(limit,int) or not 1<=limit<=30:
        raise ValueError("limit must be 1..30")
    if type(verify_cache) is not bool:
        raise ValueError("verify_cache must be bool")
    return _plan(repo,index,scenario_id,limit,load_catalog(),verify_cache=verify_cache)


def main(argv=None):
    cli=argparse.ArgumentParser(description=__doc__)
    cli.add_argument("scenario_id")
    cli.add_argument("--repo",required=True)
    cli.add_argument("--index",help="exact existing local index; omit only to inspect a blocked plan")
    cli.add_argument("--limit",type=int,default=15)
    cli.add_argument("--verify-cache",action="store_true",help="opt in to the existing engine cache verifier")
    args=cli.parse_args(argv)
    sys.stdout.reconfigure(encoding="utf-8")
    try:
        result=verify_plan(args.repo,args.index,args.scenario_id,args.limit,verify_cache=args.verify_cache)
        print(json.dumps(result,ensure_ascii=False,separators=(",",":")))
        return 0 if result["planStatus"]=="READY_PLAN_ONLY" else 2
    except (ValueError,OSError) as exc:
        # No raw compiler/SQL logs, credentials or manifest content.
        print(json.dumps({"planStatus":"BLOCKED_INPUT","reason":str(exc)[:180],
                          "executionAllowed":False,"currentPass":False,"runs":0},ensure_ascii=False))
        return 2


if __name__=="__main__":
    raise SystemExit(main())
