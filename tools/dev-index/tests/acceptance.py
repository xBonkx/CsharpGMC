"""Live read-only acceptance for this checkout; --scratch is for disposable stale guards."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import shutil
import statistics
import subprocess
import sys
import tempfile
import time

from mcp_probe import Probe as StdioProbe


class Probe(StdioProbe):
    """The calling agent supplies its independently known worktree, never one fetched from status."""
    def __init__(self, repo, index, script, verify=False):
        self.workspace = Path(repo).resolve()
        super().__init__(repo,index,script)
        if verify:
            self.command.append("--verify-cache")

    def call(self, tool, expect_error=False, **args):
        return super().call(tool, expect_error=expect_error,
                            **{"workspace":str(self.workspace),**args})


APP = "src/GmcSmeta.App/"
CORE = "src/GmcSmeta.Core/Db/"
CASES = (
    ("AssignScopedMaterialsSupplierAsync", APP + "EstimateView.Materials.Supplier.cs",
     r"\bTask\s+AssignScopedMaterialsSupplierAsync\s*\("),
    ("ConfirmMovementReturn", APP + "ProcurementPane.MovementFlows.cs",
     r"\bbool\s+ConfirmMovementReturn\s*\("),
    ("RetainedObjectIssue", CORE + "SqlServerProcurement.ObjectReturn.cs",
     r"\bclass\s+RetainedObjectIssue\b"),
)
READ_TOOLS = {"status", "search_symbols", "definition", "references", "callers", "callees",
              "xaml_routes", "task_context", "implementations", "impact", "context_pack", "find_mechanism"}


def rows(res):
    found = res["rows"]
    assert isinstance(found, list)
    return found


def ids(row):
    """Only explicit service fields; no guessing edges from nearby terms."""
    return {row[k] for k in ("id", "symbolId", "callerId", "calleeId") if isinstance(row.get(k), str)}


def verify_line(repo, row, name):
    rel = row["file"]
    assert rel and not Path(rel).is_absolute() and ".." not in Path(rel).parts
    lines = (repo / rel).read_text(encoding="utf-8-sig").splitlines()
    line = lines[row["line"] - 1]
    assert re.search(r"\b" + re.escape(name) + r"\b", line), (rel, row["line"], name)
    return line


def choose(mcp, name, file, kind=None):
    results = rows(mcp.call("search_symbols", query=name, limit=30))
    hits = [r for r in results if r.get("name") == name and r.get("file") == file and
            (not kind or r.get("kind", "").lower() == kind)]
    if not hits and kind:
        hits = [r for r in results if r.get("file") == file and r.get("name") == name and
                f"class {name}" in r.get("signature", "")]
    assert len(hits) == 1, (name, [(r.get("kind"), r.get("file")) for r in results])
    return hits[0]


def run(*args, cwd):
    call = subprocess.run(args, cwd=cwd, stdout=subprocess.PIPE, stderr=subprocess.PIPE, check=False)
    if call.returncode:
        raise AssertionError((args[:2], call.returncode, call.stderr[:250]))
    return call.stdout


def new_tools(repo,m,verify=False):
    """Actual Forge contexts and mechanism evidence (no acceptance inferred from TODO)."""
    docs="docs/DEVTOOLS_TODO.md"
    sha=run("git","rev-parse","HEAD",cwd=repo).decode().strip()
    lines=(repo/docs).read_text(encoding="utf-8-sig").splitlines()
    for task in ("DEV-CONTEXT-06","DEV-CACHE-10"):
        row=next((i,line) for i,line in enumerate(lines,1) if line.startswith("| "+task+" |"))
        expected=row[1].split("|")[-2].strip()
        start=time.perf_counter()
        result=m.call("context_pack",task_id=task,limit=12)
        top=result["task"]
        assert top["id"]==task and top["reportedPriority"]==row[1].split("|")[2].strip(),top
        assert top["reportedStatus"]==expected and top["acceptanceVerified"] is False,top
        assert any(rec["file"]==docs and rec["line"]==row[0] and rec.get("criterion",{}).get("text")
                   for rec in result["records"]),result
        assert Path(result["workspace"]).resolve()==repo
        if verify:
            assert result["verifiedRepoSha"]==sha and result["repoSha"]==result["indexedAtSha"],result
        else:
            assert result["repoSha"]==sha,result
        # Re-query not needed: record compact JSON content bytes, not tool overhead or tokenizer estimates.
        print("PACK",task,top["reportedStatus"],top["exactRecords"],
              len(m.last_text),
              round((time.perf_counter()-start)*1000,1),flush=True)
    s1=m.call("context_pack",task_id="R33",limit=12)
    assert s1["task"]["exactRecords"]>0 and s1["task"]["acceptanceVerified"] is False,s1
    assert any(r["file"].startswith("docs/S1_") and
               r["line"]>0 for r in s1["records"]),s1
    assert s1.get("sectionDetails"),s1
    print("PACK R33",len(m.last_text),"records",s1["task"]["exactRecords"],
          "section details",len(s1["sectionDetails"]),flush=True)
    # Closed tasks may be deleted from active TODO. Verify absence without
    # encoding a permanent "must never exist" constraint into an evolving list.
    if not any(line.startswith("| DEV-MECHANISMS-07 |") for line in lines):
        removed=m.call("context_pack",task_id="DEV-MECHANISMS-07",limit=5)
        assert removed["task"]["exactRecords"]==0 and removed["task"]["acceptanceVerified"] is False,removed
        assert "reportedStatus" not in removed["task"],removed
    absent=m.call("context_pack",task_id="DEV-MISSING-9876543",limit=5)
    assert absent["task"]["exactRecords"]==0 and absent["task"]["acceptanceVerified"] is False,absent
    assert "reportedStatus" not in absent["task"],absent
    print("PASS context exact task, explicit source status, and absent-not-done",flush=True)
    for category in ("preview","queue","owner","writer","recovery","undo","sync"):
        start=time.perf_counter()
        result=m.call("find_mechanism",query=category,limit=6)
        assert result["category"]==category and result["status"] in ("found","not_indexed"),result
        assert result["confidence"]=={"membership":"curated_candidate","evidence":"direct_roslyn_only"},result
        assert len(result["candidates"])<=6 and result["relationsIndexed"],result
        for group,bucket in result["evidence"].items():
            assert len(bucket["rows"])<=6 and bucket["omitted"]==bucket["total"]-len(bucket["rows"]),(category,group,bucket)
        if category=="queue":
            c=next(r for r in result["candidates"] if r["name"]=="EnqueueScoped" and
                   r["file"]==CORE+"ContractCellSaveQueue.cs")
            assert "Task<Receipt> EnqueueScoped(" in verify_line(repo,c,"EnqueueScoped"),c
            assert result["evidence"]["callers"]["total"]>0 and any(
                r["calleeId"]==c["id"] for r in result["evidence"]["callers"]["rows"]),result
        print("MECHANISM",category,result["status"],len(result["candidates"]),len(m.last_text),
              round((time.perf_counter()-start)*1000,1),flush=True)
    unknown=m.call("find_mechanism",query="not a real Forge category")
    assert unknown["status"]=="unknown_category" and "queue" in unknown["categories"],unknown
    print("PASS mechanism candidate/exact evidence bounds and unknown category",flush=True)


def semantic_relations(repo, m, rg):
    # Search by qualified name to disambiguate two interfaces declaring LegalTransportLink.
    base_path = CORE+"SqlSummaryWorkbookLegalTransportLink.cs"
    base = choose(m, "ISqlSummaryWorkbookLegalTransportPart", base_path, "namedtype")
    rels = m.call("implementations", symbol=base["id"])
    actual = CORE+"SqlTotalsArticleCommand.LegalWorkbookTransport.cs"
    source_type = choose(m, "LegalWorkbookTransportPart", actual, "namedtype")
    assert rels["indexed"] and rels["completeness"] == "partial", rels
    edge = next(r for r in rows(rels) if r["sourceId"] == source_type["id"])
    assert edge["targetId"] == base["id"] and edge["file"] == actual, edge
    assert edge["kind"] == "implements", edge
    verify_line(repo, edge, "LegalWorkbookTransportPart")
    prop = rows(m.call("search_symbols", query="ISqlSummaryWorkbookLegalTransportPart.LegalTransportLink"))
    member0 = [r for r in prop if r["file"] == base_path and r["name"] == "LegalTransportLink"]
    assert len(member0) == 1, prop
    impls = m.call("implementations", symbol=member0[0]["id"])
    property_edge = next(r for r in rows(impls) if r["file"] == actual)
    assert property_edge["targetId"]==member0[0]["id"], property_edge
    assert "LegalTransportLink=>link" in verify_line(repo,property_edge,"LegalTransportLink"),property_edge
    # Explicit qualified interface member — known source declarations AND a real call site.
    target = rows(m.call("search_symbols", query="ISqlWriteAdapter.Apply", limit=20))
    member = [r for r in target if r["file"] == CORE+"SqlWriteExecutor.cs" and r["name"] == "Apply"]
    assert len(member) == 1, target
    assert "SqlWriteReceipt Apply(" in verify_line(repo, member[0], "Apply")
    answer = m.call("implementations", symbol=member[0]["id"], limit=50)
    assert answer["indexed"] and answer["completeness"] == "partial", answer
    explicit = next(r for r in rows(answer) if r["file"] == CORE+"SqlExcelAppendCommand.cs" and
                    "ISqlWriteAdapter.Apply" in verify_line(repo, r, "Apply"))
    assert explicit["targetId"] == member[0]["id"], explicit
    assert "SqlExcelAppendCommand" in explicit["sourceId"] and explicit["sourceId"] != explicit["targetId"]
    bounded = m.call("implementations", symbol=member[0]["id"], limit=1)
    assert len(rows(bounded)) == 1 and bounded["truncated"] and bounded["total"] == answer["total"], bounded
    callers = m.call("callers", symbol=member[0]["id"])
    assert any(r["file"] == CORE+"SqlMixedCellWriteCommand.cs" and
               "part.Adapter.Apply(" in verify_line(repo,r,"Apply") and
               "SqlMixedCellWriteCommand.Apply" in r["callerId"] for r in rows(callers)), callers
    # The executor's call at :466 is inside its Run lambda. It has a resolved reference,
    # but no invented named caller: this is a documented incompleteness of the engine.
    refs=m.call("references",symbol=member[0]["id"])
    assert any(r["file"]==member[0]["file"] and "adapter.Apply(" in verify_line(repo,r,"Apply")
               and not r.get("callerId") for r in rows(refs)), refs
    # Narrow interface impact must report independent UI and Core consumers.
    direct = m.call("impact", symbol=base["id"], limit=30)
    assert direct["scope"] == "direct" and direct["completeness"] == "partial" and direct["complete"] is False, direct
    assert {p["project"] for p in direct["modules"]} == {APP.rstrip("/"), "src/GmcSmeta.Core"}, direct
    assert sum(p["files"] for p in direct["modules"]) == direct["total"], direct
    found = {r["file"]:r for r in rows(direct)}
    assert len(found) == len(rows(direct))
    assert APP+"EstimateView.SummaryWorkbookExchange.cs" in found and actual in found, direct
    little = m.call("impact", symbol=base["id"], limit=1)
    assert len(rows(little)) == 1 and little["truncated"] and little["total"] == direct["total"], little
    a,b=[],[]
    for _ in range(3):
        start=time.perf_counter()
        repeat=m.call("impact",symbol=base["id"],limit=30)
        a.append((time.perf_counter()-start)*1000)
        assert repeat["rows"]==direct["rows"]
        size=len(m.last_text)
        start=time.perf_counter()
        raw=run(rg,"--no-config","--color","never","--no-heading","-n","--path-separator","/",
                "-g","*.cs","-g","!**/bin/**","-g","!**/obj/**","-w",base["name"],
                "src/GmcSmeta.App","src/GmcSmeta.Core",cwd=repo)
        b.append((time.perf_counter()-start)*1000)
        assert actual.encode() in raw and (APP+"EstimateView.SummaryWorkbookExchange.cs").encode() in raw
    print("BENCH", json.dumps(dict(question="direct impact:"+base["name"],mcp_content_bytes=size,
            mcp_files=len(found),mcp_ms=round(statistics.median(a),1),rg_stdout_bytes=len(raw),
            rg_lines=len(raw.splitlines()),rg_ms=round(statistics.median(b),1),
            note="rg literal mentions are not semantic edges; both show the known UI and Core files")),flush=True)
    print("PASS exact interface relation", f"{edge['file']}:{edge['line']}", edge["kind"],
          "and explicit implementation",f"{explicit['file']}:{explicit['line']}",explicit["kind"],
          "interface implementations",answer["total"],"impact direct files",len(found), flush=True)


def synthetic(script, scratch):
    """Standalone git repo with no remote, no user source changes; same persistent MCP session across edits."""
    with tempfile.TemporaryDirectory(prefix="dev-index-qa-", dir=scratch) as root:
        base = Path(root)
        repo = base / "mini"
        dir_ = repo / APP
        dir_.mkdir(parents=True)
        path = dir_ / "Demo.cs"
        rel = path.relative_to(repo).as_posix()
        data = b"interface ITick { void DoWork(); }\nclass Demo { void Tick() {} void Tick(int value) {} }\n"
        path.write_bytes(data)
        impl = dir_ / "Impl.cs"
        impl_rel = impl.relative_to(repo).as_posix()
        impl_data = b"class Impl : ITick { void ITick.DoWork() {} }\n"
        impl.write_bytes(impl_data)
        consumer = repo / CORE / "Consumer.cs"
        consumer.parent.mkdir(parents=True)
        use_rel = consumer.relative_to(repo).as_posix()
        use_data = b"class Consumer { void Call(ITick x) { x.DoWork(); } }\n"
        consumer.write_bytes(use_data)
        git = ["git", "-c", "core.autocrlf=false", "-c", "core.hooksPath=" + str(base / "no-hooks"),
               "-c", "user.name=DevIndexTest", "-c", "user.email=local@example.invalid",
               "-c", "commit.gpgsign=false"]
        run(*git, "init", "-q", cwd=repo)
        run(*git, "add", "--", rel, impl_rel, use_rel, cwd=repo)
        run(*git, "commit", "-qm", "Mini QA fixture", cwd=repo)
        sha = run(*git, "rev-parse", "HEAD", cwd=repo).decode().strip()
        manifest = [{"path":p,"sha256":hashlib.sha256(d).hexdigest()}
                    for p,d in sorted(((rel,data),(impl_rel,impl_data),(use_rel,use_data)))]
        fp = hashlib.sha256("".join(f["path"]+"\0"+f["sha256"]+"\n" for f in manifest).encode()).hexdigest()
        mk = lambda i: dict(id="M:Local.Demo.Tick" + i, name="Tick", kind="Method",
                            container="Demo", signature="void Tick(" + i + ")", file=rel,
                            line=2, column=19, assembly="GmcSmeta.App")
        declaration = dict(id="M:ITick.DoWork", name="DoWork", kind="Method",
                           container="ITick", signature="void DoWork()", file=rel,line=1,column=24,assembly="GmcSmeta.App")
        implementation = dict(id="M:Impl.ITick#DoWork",name="ITick.DoWork",kind="Method",
                              container="Impl",signature="void ITick.DoWork()",file=impl_rel,line=1,column=33,assembly="GmcSmeta.App")
        usage = dict(id="M:Consumer.Call",name="Call",kind="Method",container="Consumer",signature="void Call(ITick x)",
                     file=use_rel,line=1,column=23,assembly="GmcSmeta.Core")
        relation = dict(sourceId=implementation["id"], targetId=declaration["id"],kind="implements",
                        file=impl_rel,line=1,column=implementation["column"])
        idx = base / "index.json"
        content = dict(schemaVersion=1, repoSha=sha, sourceFingerprint=fp,
            generatedAt="2026-01-01T00:00:00Z", diagnostics={"completeness":"partial"},
            definitions=[mk(""),mk("(int)"), declaration,implementation,usage],
            references=[dict(symbolId=declaration["id"],file=use_rel,line=1,column=42,kind="name",callerId=usage["id"])],
            calls=[dict(callerId=usage["id"],calleeId=declaration["id"],file=use_rel,line=1,column=42,kind="invocation")],
            files=manifest)
        idx.write_text(json.dumps(content),encoding="utf-8")
        with Probe(repo,idx,script) as old:
            for t in ("implementations","impact"):
                error=old.call(t,symbol=declaration["id"],expect_error=True)
                assert "index" in str(error).lower(), error
        # Distinct controlled checkout B, same commit, then an independent source edit.
        # Passing B to a server configured for A must refuse even before indexing state.
        other = base / "second"
        run(*git, "clone", "-q", "--no-hardlinks", "--", str(repo), str(other), cwd=base)
        assert run(*git,"rev-parse","HEAD",cwd=other).decode().strip()==sha
        (other / rel).write_bytes(data.replace(b"Tick",b"Tock"))
        content["relations"]=[relation]
        idx.write_text(json.dumps(content),encoding="utf-8")
        with Probe(repo, idx, script) as m:
            missing_scope = StdioProbe.call(m,"status",expect_error=True)
            assert "workspace" in str(missing_scope).lower() or "arguments" in str(missing_scope).lower(),missing_scope
            for tool,args in (("status",{}),("definition",{"symbol":"Tick"}),
                              ("context_pack",{"task_id":"DEV-CONTEXT-06"}),
                              ("find_mechanism",{"query":"sql"})):
                wrong_scope=m.call(tool,workspace=str(other),expect_error=True,**args)
                assert "workspace" in str(wrong_scope).lower(),wrong_scope
            with Probe(other,idx,script) as b:
                stale=m.call("status")
                assert stale["workspace"]==str(repo.resolve())
                wrong=b.call("status",expect_error=True)
                assert "stale" in str(wrong).lower(),wrong
            ambiguity = m.call("definition", symbol="Tick")
            assert ambiguity.get("ambiguous") and len(rows(ambiguity)) == 2, ambiguity
            assert len(rows(m.call("definition", symbol=mk("")["id"]))) == 1
            cli_args=json.dumps({"symbol":mk("")["id"]})
            cli_res=json.loads(run(sys.executable,"-B",str(script),"--repo",str(repo),"--index",str(idx),
                                   "query","definition",cli_args,cwd=repo))
            assert cli_res==m.call("definition",symbol=mk("")["id"]),cli_res
            limited = m.call("search_symbols", query="Tick", limit=1)
            assert len(rows(limited)) == 1 and limited["truncated"], limited
            missing = m.call("definition", symbol="NoSuchXYZ")
            assert missing.get("found") is False and missing.get("ambiguous") is False and not rows(missing)
            matches = m.call("implementations", symbol=declaration["id"])
            assert matches["indexed"] and rows(matches) == [relation], matches
            uncertain = m.call("implementations", symbol="Tick")
            assert uncertain["ambiguous"] is True and len(rows(uncertain)) == 2, uncertain
            no_match = m.call("implementations", symbol="Missing")
            assert no_match["found"] is False and not rows(no_match), no_match
            direct = m.call("impact",symbol=declaration["id"])
            assert direct["scope"]=="direct" and direct["complete"] is False, direct
            actual = {r["file"]:r for r in rows(direct)}
            assert impl_rel in actual and use_rel in actual, actual
            assert actual[impl_rel]["relations"]==1 and actual[use_rel]["references"]==1 and actual[use_rel]["calls"]==1, actual
            small = m.call("impact",symbol=declaration["id"],limit=1)
            assert small["truncated"] and len(rows(small))==1 and small["total"]==direct["total"], small
            path.write_bytes(data.replace(b"Tick", b"Tock"))
            for tool in ("implementations","impact"):
                error=m.call(tool,symbol=declaration["id"],expect_error=True)
                assert "stale" in str(error).lower(),error
            rejected = m.call("definition", symbol="Tick", expect_error=True)
            unknown_stale=m.call("find_mechanism",query="not a real Forge category",expect_error=True)
            assert "stale" in str(unknown_stale).lower(),unknown_stale
            assert "stale" in str(rejected).lower(), rejected
            path.write_bytes(data)
            with Probe(repo, idx, script) as m2:
                assert len(rows(m2.call("definition", symbol=mk("")["id"]))) == 1
                run(*git, "commit", "--allow-empty", "-qm", "Advance fixture HEAD", cwd=repo)
                rejected = m2.call("search_symbols", query="Tick", expect_error=True)
                assert "stale" in str(rejected).lower(), rejected


def benchmark(repo, rg, probe, name, regex, chosen):
    """Warm local reader vs warm filesystem/new rg process; declaration location, same supplied term and scope."""
    timings = {"mcp_ms": [], "rg_ms": []}
    target_id = chosen["id"]
    for _ in range(3):
        start = time.perf_counter()
        reply = probe.call("definition", symbol=name)
        timings["mcp_ms"].append((time.perf_counter() - start) * 1000)
        hits = rows(reply)
        assert any(target_id in ids(r) for r in hits)
        size = len(probe.last_text)
        start = time.perf_counter()
        out = run(rg, "--no-config", "--color", "never", "--no-heading", "-n", "--path-separator", "/",
                  "-g", "*.cs", "-g", "!**/bin/**", "-g", "!**/obj/**", regex,
                  "src/GmcSmeta.App", "src/GmcSmeta.Core", cwd=repo)
        timings["rg_ms"].append((time.perf_counter() - start) * 1000)
        assert (f"{chosen['file']}:{chosen['line']}:").encode() in out, (name, out[:250])
    return dict(question="definition:" + name, mcp_content_bytes=size, mcp_rows=len(hits),
                rg_stdout_bytes=len(out), rg_lines=len(out.splitlines()),
                **{k:round(statistics.median(v), 1) for k,v in timings.items()})


def benchmark_caller(repo, rg, probe, supplier, caller):
    # Give rg the smallest context sufficient to identify the actual direct caller.
    name = supplier["name"]
    rg_times, mcp_times = [], []
    for _ in range(3):
        start = time.perf_counter()
        incoming = rows(probe.call("callers", symbol=name))
        mcp_times.append((time.perf_counter() - start) * 1000)
        edges = [r for r in incoming if r.get("callerId") == caller["id"]]
        assert len(edges) == 1, edges
        size = len(probe.last_text)
        before = edges[0]["line"] - caller["line"]
        assert 0 < before <= 12, before
        start = time.perf_counter()
        out = run(rg, "--no-config", "--color", "never", "--no-heading", "-n",
                  "--path-separator", "/", "-g", "*.cs", "-g", "!**/bin/**", "-g",
                  "!**/obj/**", "-B", str(before), r"\bawait\s+" + name + r"\s*\(",
                  "src/GmcSmeta.App", "src/GmcSmeta.Core", cwd=repo)
        rg_times.append((time.perf_counter() - start) * 1000)
        assert caller["name"].encode() in out and f"{edges[0]['file']}:{edges[0]['line']}:".encode() in out
    return dict(question="direct caller:" + name, mcp_content_bytes=size, mcp_rows=len(incoming),
                mcp_ms=round(statistics.median(mcp_times), 1), rg_stdout_bytes=len(out),
                rg_lines=len(out.splitlines()), rg_ms=round(statistics.median(rg_times),1),
                rg_preceding_lines=before)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repo", type=Path, required=True)
    parser.add_argument("--index", type=Path, required=True)
    parser.add_argument("--rg", default=shutil.which("rg"), help="Path to rg.exe when not in PATH.")
    parser.add_argument("--scratch", type=Path, required=True, help="Existing writable directory on test disk.")
    parser.add_argument("--verify-cache",action="store_true",help="Explicit proof verification mode for changed tooling-only HEAD.")
    parser.add_argument("--indexed-sha",help="Expected original graph commit; required with --verify-cache.")
    a = parser.parse_args()
    if not a.rg:
        parser.error("Pass --rg; no timing substitution for missing ripgrep.")
    repo = a.repo.resolve()
    script = repo / "tools/dev-index/mcp/server.py"
    assert script.is_file() and a.index.is_file() and a.scratch.is_dir()
    head=run("git","rev-parse","HEAD",cwd=repo).decode().strip()
    if a.verify_cache:
        assert a.indexed_sha and a.indexed_sha!=head, "Explicit changed-HEAD verification requires known old graph SHA."
        # One deliberate fail-closed check before the one shared opted-in reader.
        with Probe(repo,a.index.resolve(),script) as strict:
            err=strict.call("status",expect_error=True)
            assert "stale" in str(err).lower(),err
        print("PASS strict default rejects old SHA",a.indexed_sha,head,flush=True)
    with Probe(repo, a.index.resolve(), script, verify=a.verify_cache) as m:
        assert m.init.get("protocolVersion") and "tools" in m.init["capabilities"]
        assert m.request("ping") == {}
        inventory = {t["name"] for t in m.request("tools/list")["tools"]}
        assert READ_TOOLS <= inventory, inventory
        status = m.call("status")
        if a.verify_cache:
            assert status["repoSha"]==status["indexedAtSha"]==a.indexed_sha and status["verifiedRepoSha"]==head,status
            assert status["verificationMode"]=="engine_per_query" and status["graphSha256"],status
            print("PASS proof",status["repoSha"],status["verifiedRepoSha"],status["graphSha256"],flush=True)
        else:
            assert status["repoSha"]==head,status
        print("STATUS", json.dumps({k:status[k] for k in ("repoSha","fresh","counts","diagnostics")},
                                    ensure_ascii=True), flush=True)
        chosen = {}
        for name, file, pattern in CASES:
            row = choose(m, name, file, "namedtype" if name == "RetainedObjectIssue" else None)
            assert re.search(pattern, verify_line(repo, row, name)), row
            chosen[name] = row
            own = rows(m.call("definition", symbol=row["id"]))
            assert len(own) == 1 and own[0]["id"] == row["id"] and own[0]["line"] == row["line"], own
            refs = rows(m.call("references", symbol=row["id"], limit=30))
            assert refs, name
            assert any(row["id"] in ids(r) and name in verify_line(repo,r,name) for r in refs), refs
            print("PASS definition/references", name, f"{file}:{row['line']}", flush=True)
        confirm = chosen["ConfirmMovementReturn"]
        moves = rows(m.call("callers", symbol=confirm["id"]))
        points = [(r["file"], r["line"]) for r in moves]
        actual_moves = [i for i,line in enumerate((repo / confirm["file"]).read_text(
            encoding="utf-8-sig").splitlines(),1) if re.search(r"if\s*\(\s*!ConfirmMovementReturn\(",line)]
        assert len(actual_moves) >= 2 and all((confirm["file"], n) in points for n in actual_moves), points
        for name,path,kind in (("ReadReceiptStock",CORE+"SqlServerProcurement.FirstReceiptStock.cs",None),
                                ("OfficeRuntimeLaunchProfile",
                                 "tools/launcher/GmcSmeta.Launcher/OfficeRuntimeLaunchProfile.cs","namedtype")):
            row = choose(m, name, path, kind)
            verify_line(repo,row,name)
            extra_refs = m.call("references", symbol=row["id"], limit=10)
            assert extra_refs["total"] > 0 and rows(extra_refs), name
            direct = m.call("callers", symbol=row["id"], limit=10)["total"] if kind is None else None
            print("PASS linked/core symbol", name, f"{path}:{row['line']}", "refs",extra_refs["total"],
                  "attributed_call_sites",direct, flush=True)
        print("PASS real movement callers", points, flush=True)
        supplier = chosen["AssignScopedMaterialsSupplierAsync"]
        caller = choose(m, "MaterialsSupplier_Click", APP + "EstimateView.Materials.cs")
        incoming = rows(m.call("callers", symbol=supplier["id"]))
        outgoing = rows(m.call("callees", symbol=caller["id"], limit=50))
        assert any(caller["id"] in ids(r) for r in incoming), incoming
        assert any(supplier["id"] in ids(r) for r in outgoing), outgoing
        semantic_relations(repo,m,a.rg)
        new_tools(repo,m,a.verify_cache)
        print("PASS actual C# call in both directions: MaterialsSupplier_Click -> AssignScopedMaterialsSupplierAsync",
              flush=True)
        assert not rows(m.call("search_symbols", query="SuchASymbolIsNotPresent9a88"))
        links = m.call("xaml_routes", query="ProcurementCategory_Click", limit=10)
        match = [site for site in links["sites"] if site["file"] == APP+"ProcurementPane.xaml"
                 and site["evidence"] == "xaml syntax"]
        assert any(binding.get("value") == "ProcurementCategory_Click" and
                   binding.get("status") == "resolved definition" and binding.get("symbolId") and
                   'Click="ProcurementCategory_Click"' in "\n".join((repo/site["file"]).read_text(
                       encoding="utf-8-sig").splitlines()[site["line"]-1:site["line"]+12]).split(">", 1)[0]
                   for site in match for binding in site["bindings"]), links
        ctx = m.call("task_context", query="R33", limit=12)
        assert any(x["file"] == "docs/S1_REMAINING_STEPS_20261214.md" and re.match(r"^#{1,6}\s+R33\b",
            (repo / x["file"]).read_text(encoding="utf-8-sig").splitlines()[x["line"] - 1])
            for x in ctx["todo"]), ctx
        print("PASS exact XAML category handler and bounded R33 TODO source link", flush=True)
        for tool,term in (("task_context","R33"),("xaml_routes","ProcurementCategory_Click"),
                          ("xaml_routes","Назначить поставщика"),("xaml_routes","Возврат с объекта")):
            start = time.perf_counter()
            result = m.call(tool, query=term, limit=5)
            print("CONTEXT", json.dumps(dict(tool=tool, query=term, content_bytes=len(m.last_text),
                  ms=round((time.perf_counter()-start)*1000,1), todo=len(result.get("todo",[])),
                  sites=len(result.get("sites",[])), calls=len(result.get("calls",[])),
                  verified_bindings=sum(b.get("status")=="resolved definition" for s in result["sites"]
                                            for b in s.get("bindings",[])))) , flush=True)
        print("BENCH", json.dumps(benchmark_caller(repo,a.rg,m,supplier,caller)), flush=True)
        for name,file,pattern in CASES:
            print("BENCH", json.dumps(benchmark(repo,a.rg,m,name,pattern,chosen[name])), flush=True)
    synthetic(script, a.scratch.resolve())
    print("PASS mini-repo ambiguity, bounds, missing symbols, stale tracked bytes and stale HEAD; EOF exit.", flush=True)


if __name__ == "__main__":
    main()
