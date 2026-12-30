"""Read-only, fail-closed report of the existing safe CI on exact remote main."""
from __future__ import annotations

import argparse
import json
from pathlib import Path
import re
import subprocess
import sys
import threading
import time

# Same child-only no-lazy-fetch policy as the other installed Forge readers.
MCP=Path(__file__).resolve().parents[2]/"dev-index"/"mcp"
sys.path.insert(0,str(MCP))
try:
    from index_store import local_git_environment
finally:
    sys.path.pop(0)

REPO = "xBonkx/CsharpGMC"
WORKFLOW = ".github/workflows/csharp-build.yml"
# Reviewed existing manual workflow at 180f2f240. Any workflow edit requires review,
# not a guessed step mapping or a new workflow. Git blob identity, not current HEAD.
REVIEWED_BLOB = "56a96544637915cd2aeac3786e6591c330fd2f8c"
WORKFLOW_NAME = "C# SQL Server - build and safe unit tests"
JOB_NAME = "Build WPF + CLI, test offline SQL parser"
STEPS = ("Checkout","Install .NET 10","Restore","Build entire solution","Run offline WPF checks",
         "Build remote SQL LAN benchmark (no database connection)","Compile KS SQL Pilot checks (no database connection)",
         "Run SQL Server offline unit tests","Publish single-file Windows desktop launcher","Upload downloadable desktop launcher")
SHA = re.compile(r"(?:[a-f0-9]{40}|[a-f0-9]{64})\Z")
RUN_FIELDS = "databaseId,headSha,headBranch,status,conclusion,event,workflowName,workflowDatabaseId,attempt"
VIEW_FIELDS = RUN_FIELDS + ",jobs"
MAX_READ = 256*1024
MAX_RUNS = 5


class Unknown(ValueError):
    """Fixed safe failure labels; never echo subprocess stderr or credentials."""


def run(argv, *, limit=MAX_READ, timeout=30):
    """Read bounded stdout only, with stdin/stderr disabled. No shell, no logs printed."""
    env=dict(local_git_environment(),GCM_INTERACTIVE="Never",
             GH_PROMPT_DISABLED="1",GH_NO_UPDATE_NOTIFIER="1",GH_PAGER="cat",GH_HOST="github.com")
    try:
        proc=subprocess.Popen(argv,shell=False,stdin=subprocess.DEVNULL,stdout=subprocess.PIPE,
                              stderr=subprocess.DEVNULL,env=env)
    except FileNotFoundError:
        raise Unknown("GH_NOT_FOUND" if argv[0]=="gh" else "GIT_NOT_FOUND") from None
    except OSError:
        raise Unknown("COMMAND_UNAVAILABLE") from None
    output=[]
    def read():
        try:
            output.append(proc.stdout.read(limit+1))
        except OSError:
            output.append(None)
    t=threading.Thread(target=read,daemon=True)
    t.start()
    start=time.monotonic()
    t.join(timeout)
    if t.is_alive() or not output or output[0] is None or len(output[0])>limit:
        proc.kill()
        try:
            proc.wait(timeout=2)
        except subprocess.TimeoutExpired:
            pass
        raise Unknown("COMMAND_TIMEOUT_OR_OUTPUT_LIMIT")
    try:
        rc=proc.wait(timeout=max(1,timeout-(time.monotonic()-start)))
    except subprocess.TimeoutExpired:
        proc.kill()
        try:
            proc.wait(timeout=2)
        except subprocess.TimeoutExpired:
            pass
        raise Unknown("COMMAND_TIMEOUT") from None
    finally:
        if not t.is_alive():
            proc.stdout.close()
    try:
        return rc,output[0].decode("utf-8","strict")
    except UnicodeError:
        raise Unknown("INVALID_COMMAND_OUTPUT") from None


def git(repo,*args,allow_fail=False,limit=MAX_READ):
    rc,text=run(["git","--no-optional-locks","-C",str(repo),*args],limit=limit)
    if rc!=0 and not allow_fail:
        raise Unknown("GIT_READ_FAILED")
    return rc,text


def origin_ok(url):
    value=url.strip()
    return bool(re.fullmatch(r"(?:https://github\.com/|git@github\.com:|ssh://git@github\.com/)"
                             r"xBonkx/CsharpGMC(?:\.git)?/?",value,re.I))


def main_sha(repo):
    _,text=git(repo,"ls-remote","--exit-code","origin","refs/heads/main",limit=1024)
    m=re.fullmatch(r"([a-f0-9]{40}|[a-f0-9]{64})\s+refs/heads/main",text.strip())
    if not m:
        raise Unknown("REMOTE_MAIN_IDENTITY_UNKNOWN")
    return m.group(1)


def diff_scope(repo,head,base):
    out={"base":base,"baseSource":"caller-provided comparison base; prior CI success not independently rechecked",
         "requiresExactShaEvidence":True,"classification":"UNKNOWN","paths":[]}
    if base is None:
        out["reason"]="NO_BASE"
        return out
    if not isinstance(base,str) or not SHA.fullmatch(base):
        out["reason"]="INVALID_BASE_SHA"
        return out
    try:
        rc,actual=git(repo,"rev-parse","--verify",base+"^{commit}",allow_fail=True,limit=1024)
        if rc!=0 or actual.strip()!=base:
            out["reason"]="BASE_OBJECT_UNAVAILABLE"
            return out
        rc,_=git(repo,"merge-base","--is-ancestor",base,head,allow_fail=True,limit=1024)
        if rc!=0:
            out["reason"]="ANCESTRY_NOT_ESTABLISHED"
            return out
        # Only the path set is used for conservative CI classification. Rename
        # similarity can lazily fetch missing blobs; delete/add preserves both
        # paths without reading their content in a partial clone.
        _,text=git(repo,"diff","--no-ext-diff","--no-textconv","--name-status","-z","--no-renames",base,head,"--")
        fields=text.split("\0")
        if fields[-1]!="":
            raise Unknown("INCOMPLETE_DIFF")
        fields.pop()
        paths=[]
        n=0
        while n<len(fields):
            status=fields[n]
            n+=1
            if not re.fullmatch(r"(?:[AMDTUXB]|[RC]\d{1,3})",status):
                raise Unknown("UNSUPPORTED_DIFF_STATUS")
            count=2 if status.startswith(("R","C")) else 1
            if n+count>len(fields):
                raise Unknown("INCOMPLETE_DIFF")
            for path in fields[n:n+count]:
                if not path or any(ord(c)<32 for c in path):
                    raise Unknown("UNSAFE_DIFF_PATH")
                paths.append(path)
            n+=count
        categories=set()
        for path in paths:
            p=path.casefold()
            if p=="release_version" or p==".github/workflows/csharp-release.yml":
                categories.add("release-policy")
            elif p.startswith(("src/","tests/","tools/","resources/","assets/")) or p.endswith((".csproj",".slnx",".sln",".props",".targets",".cs",".xaml")):
                categories.add("code-test-build")
            elif p.startswith(".github/") or p in ("global.json","nuget.config","directory.packages.props"):
                categories.add("ci-build-config")
            elif p.startswith("docs/") or p.endswith((".md",".rst")):
                categories.add("documentation-or-readme")
            else:
                categories.add("other-unknown")
        out.update(pathCount=len(paths),paths=[p[:180] for p in paths[:40]],truncated=len(paths)>40,
                   categories=sorted(categories),
                   classification="NO_CHANGES" if not paths else "DOC_ONLY_STILL_REQUIRE_EXACT_CI" if categories=={"documentation-or-readme"} else "CHANGED_REQUIRE_EXACT_CI")
    except Unknown as exc:
        out["reason"]=str(exc)
    return out


def gh_json(args):
    rc,text=run(["gh",*args,"--repo",REPO],limit=MAX_READ)
    if rc!=0:
        raise Unknown("GH_READ_FAILED_AUTH_OR_NETWORK")
    try:
        return json.loads(text)
    except ValueError:
        raise Unknown("INVALID_CI_JSON") from None


def positive_int(x):
    return type(x) is int and x>0


def run_identity(row,head):
    return (isinstance(row,dict) and row.get("headSha")==head and row.get("headBranch")=="main" and
            row.get("event")=="workflow_dispatch" and row.get("workflowName")==WORKFLOW_NAME and
            positive_int(row.get("databaseId")) and positive_int(row.get("workflowDatabaseId")) and
            positive_int(row.get("attempt")))


def run_status(row):
    state=row.get("status")
    if state in ("queued","in_progress","requested","waiting","pending"):
        return "PENDING"
    if state!="completed":
        return "UNKNOWN_CI_STATE"
    return {"cancelled":"CANCELLED","failure":"FAILED","timed_out":"FAILED",
            "action_required":"NOT_ACCEPTED","skipped":"NOT_ACCEPTED",
            "neutral":"NOT_ACCEPTED","success":"COMPLETED_SUCCESS"}.get(row.get("conclusion"),"UNKNOWN_CI_STATE")


def inspect_steps(view):
    jobs=view.get("jobs")
    if not isinstance(jobs,list):
        return "UNKNOWN_CI_STEPS",[]
    matching=[j for j in jobs if isinstance(j,dict) and j.get("name")==JOB_NAME]
    if len(matching)!=1:
        return "UNKNOWN_CI_STEPS",[]
    job=matching[0]
    steps=job.get("steps")
    if not isinstance(steps,list):
        return "UNKNOWN_CI_STEPS",[]
    result=[]
    for name in STEPS:
        candidates=[s for s in steps if isinstance(s,dict) and s.get("name")==name]
        if len(candidates)!=1:
            result.append({"name":name,"status":"missing-or-ambiguous"})
            continue
        step=candidates[0]
        if step.get("status")=="completed" and step.get("conclusion")=="success":
            result.append({"name":name,"status":"success"})
        else:
            result.append({"name":name,"status":"not-success"})
    if (job.get("status")!="completed" or job.get("conclusion")!="success" or
        any(x["status"]!="success" for x in result)):
        return "UNKNOWN_CI_STEPS",result
    return "SAFE_CI_PASS",result


def ci_for(head):
    try:
        rows=gh_json(["run","list","--workflow","csharp-build.yml","--branch","main","--commit",head,
                      "--limit",str(MAX_RUNS),"--json",RUN_FIELDS])
        if not isinstance(rows,list) or len(rows)>MAX_RUNS:
            raise Unknown("INVALID_CI_RUN_LIST")
        if not rows:
            return {"status":"NOT_RUN","reason":"NO_RUN_FOR_EXACT_MAIN_SHA"}
        # Reject any mismatched/ambiguous list, even if another row is superficially green.
        if not all(run_identity(row,head) for row in rows):
            return {"status":"STALE_OR_MISMATCHED_RUN","reason":"RUN_IDENTITY_NOT_EXACT"}
        ids=[r["databaseId"] for r in rows]
        if len(ids)!=len(set(ids)):
            raise Unknown("AMBIGUOUS_CI_RUN_LIST")
        latest=max(rows,key=lambda r:r["databaseId"])
        view=gh_json(["run","view",str(latest["databaseId"]),"--json",VIEW_FIELDS])
        if (not run_identity(view,head) or
            any(view.get(k)!=latest.get(k) for k in ("databaseId","workflowDatabaseId","attempt"))):
            return {"status":"STALE_OR_MISMATCHED_RUN","reason":"RUN_CHANGED_OR_WORKFLOW_MISMATCH"}
        result={"status":run_status(view),"runId":view["databaseId"],"attempt":view["attempt"],
                "workflowId":view["workflowDatabaseId"],
                "proofUrl":f"https://github.com/{REPO}/actions/runs/{view['databaseId']}"}
        if result["status"]=="COMPLETED_SUCCESS":
            result["status"],result["requiredSteps"]=inspect_steps(view)
        return result
    except Unknown as exc:
        return {"status":"CI_UNAVAILABLE","reason":str(exc)}


def check_main(repo,verified_base=None,*,query_ci=True):
    """Never dispatch, build, run tests, install, fetch, push, tag or release."""
    result={"status":"UNKNOWN","repo":REPO,"workflow":WORKFLOW,"headSha":None,
            "release":"NOT_REQUESTED","liveAcceptance":"NOT_VERIFIED",
            "buildCounters":None,"testCounters":None,"counterEvidence":"No exact-run log supplied; no counters inferred.",
            "writes":0}
    try:
        root=Path(repo).resolve(strict=True)
        _,top=git(root,"rev-parse","--show-toplevel",limit=4096)
        if Path(top.strip()).resolve(strict=True)!=root:
            raise Unknown("EXACT_CHECKOUT_ROOT_REQUIRED")
        _,url=git(root,"remote","get-url","origin",limit=4096)
        if not origin_ok(url):
            raise Unknown("ORIGIN_NOT_EXPECTED_GITHUB_REPO")
        try:
            head=main_sha(root)
        except Unknown as exc:
            result.update(status="UNKNOWN_REMOTE_MAIN",reason=str(exc))
            return result
        result["headSha"]=head
        _,local=git(root,"rev-parse","--verify","HEAD",limit=1024)
        result["localHeadSha"]=local.strip() if SHA.fullmatch(local.strip()) else None
        result["checkoutMatchesRemoteMain"]=result["localHeadSha"]==head
        result["changeScope"]=diff_scope(root,head,verified_base)
        rc,blob=git(root,"rev-parse","--verify",head+":"+WORKFLOW,allow_fail=True,limit=1024)
        result["workflowBlob"]=blob.strip() if rc==0 and SHA.fullmatch(blob.strip()) else None
        if result["workflowBlob"]!=REVIEWED_BLOB:
            result["ci"]={"status":"UNKNOWN_WORKFLOW","reason":"EXACT_WORKFLOW_BLOB_UNAVAILABLE_OR_UNREVIEWED"}
        elif not query_ci:
            result["ci"]={"status":"CI_NOT_REQUESTED"}
        else:
            result["ci"]=ci_for(head)
        result["status"]=result["ci"]["status"]
        # Recheck remote even after a pending/failed/missing run. Nothing reported as current if main moved.
        try:
            end=main_sha(root)
            result["recheckedMainSha"]=end
            if end!=head:
                result.update(status="STALE_MAIN_MOVED",reason="MAIN_ADVANCED_DURING_CHECK")
        except Unknown as exc:
            result.update(status="UNKNOWN_REMOTE_RECHECK",reason=str(exc))
        return result
    except (Unknown,OSError,ValueError) as exc:
        result.update(status="UNKNOWN_INPUT",reason=str(exc) if isinstance(exc,Unknown) else "CHECKOUT_OR_COMMAND_UNAVAILABLE")
        return result


def main(argv=None):
    cli=argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--repo",required=True)
    cli.add_argument("--verified-base",help="caller-supplied prior success SHA for conservative comparison only")
    cli.add_argument("--no-ci",action="store_true",help="read exact remote main only, without gh")
    args=cli.parse_args(argv)
    sys.stdout.reconfigure(encoding="utf-8")
    result=check_main(args.repo,args.verified_base,query_ci=not args.no_ci)
    print(json.dumps(result,ensure_ascii=False,separators=(",",":")))
    return 0 if result["status"]=="SAFE_CI_PASS" else 2


if __name__=="__main__":
    raise SystemExit(main())
