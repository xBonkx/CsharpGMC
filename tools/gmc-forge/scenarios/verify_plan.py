"""Read-only scenario plan using the shared exact references and current context API."""
from __future__ import annotations

import argparse
import json
from pathlib import Path
import subprocess
import sys

# Keep existing public imports for affected/other consumers; one resolver implementation.
from reference_catalog import Pinned, load_catalog, validate_catalog, select, key, SHA, MAX_BYTES, MCP, resolve_references, BACKEND_REVIEW_BLOCKED, ASSERTION_REVIEW_BLOCKED, MANAGED_FIXTURE_BOUNDARY, enrich_refs, exact_task_id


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
        result=dict(base,planStatus="UNKNOWN_SCENARIO" if not candidates else "AMBIGUOUS_SCENARIO",
                    candidateIds=[r["variantId"] for r in candidates][:8])
        if not candidates and exact_task_id(scenario_id):
            root=Pinned(repo);refs=enrich_refs(root,catalog,scenario_id,scenario_id,{"status":"UNKNOWN_SCENARIO"})
            if root.git(root.root,"rev-parse","--verify","HEAD").strip()!=root.sha:
                return dict(base,planStatus="BLOCKED_HEAD_CHANGED",reason="retry with a stable checkout")
            result.update(repoSha=root.sha,**{k:refs[k] for k in ("gapCard","gapStatus","reusePlan") if k in refs})
        return result
    ref=candidates[0]
    root=Pinned(repo)
    result=dict(base,repoSha=root.sha,variantId=ref["variantId"],feature=ref["feature"],
                canonicalContextId=ref["contextId"],fixturePolicy=ref["fixturePolicy"],
                fixturePolicyBoundary=MANAGED_FIXTURE_BOUNDARY,
                runnerFlag=ref["runner"]["flag"],
                executionStatus="BLOCKED_FRESH_MANIFEST_REQUIRED",
                executionPrerequisites=["explicit authorization for a reviewed managed admission on the designated existing QA DB only",
                  "exact native Jbase/CT, current owner/deployment/epoch and immutable manifest; a fresh manifest is not a new DB or J0 reset",
                  "current build and independent native readback; unknown commit/timeout never replay"],
                boundary="Read-only plan. A historical proof or checklist is never current PASS.")
    references=enrich_refs(root,catalog,scenario_id,ref["contextId"],resolve_references(root,ref))
    result.update({k:references[k] for k in ("gapCard","gapStatus","reusePlan") if k in references})
    if references.get("backendReviewRequired") is True:
        result.update(backendReviewRequired=True,executionStatus=BACKEND_REVIEW_BLOCKED)
        result["executionPrerequisites"].insert(0,"separately reviewed exact native backend and immutable managed Jbase/CT admission; a stock runner pointer is not authorization")
    for field in ("taskReference","entryReferences","testReference","runnerReference",
                  "historicalReference","changedSourcePaths"):
        result[field]=references[field]
    result["context"]=query_context(root,index,ref["contextId"],limit,verify_cache=verify_cache)
    if root.git(root.root,"rev-parse","--verify","HEAD").strip()!=root.sha:
        # Don't return mixed-SHA evidence when HEAD moved mid-query.
        return dict(base,planStatus="BLOCKED_HEAD_CHANGED",reason="retry with a stable checkout")
    if references["status"]=="BLOCKED_SOURCE_REFERENCE":
        result["planStatus"]="BLOCKED_SOURCE_REFERENCE"
    elif references.get("backendReviewRequired") is True and references["status"]=="POINTERS_RESOLVED":
        # Show the known execution blocker even when no graph is available.
        # The context response still reports its own independent proof state.
        result["planStatus"]=BACKEND_REVIEW_BLOCKED
    elif references.get("executionStatus")==ASSERTION_REVIEW_BLOCKED:
        result.update(planStatus=ASSERTION_REVIEW_BLOCKED,executionStatus=ASSERTION_REVIEW_BLOCKED)
    elif result["context"]["resolution"]!="resolved":
        result["planStatus"]="BLOCKED_INDEX"
    elif references["status"]=="BLOCKED_HISTORICAL_REFERENCE":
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
