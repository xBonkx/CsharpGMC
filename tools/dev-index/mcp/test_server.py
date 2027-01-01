import hashlib
import json
import os
import queue
import threading
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch
from types import SimpleNamespace
import re
from pathlib import Path

from index_store import IndexStore, IndexErrorDetail, git, local_git_environment
from server import execute, Cancelled, RpcError, tools

SERVER = Path(__file__).with_name("server.py")
SOURCE = "src/GmcSmeta.Core/A.cs"
APP_SOURCE = "src/GmcSmeta.App/B.cs"
PREFIX = "Demo:M:Demo."


class LocalMcp(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(prefix="gmc-devindex-test-")
        self.addCleanup(self.tmp.cleanup)
        home = Path(self.tmp.name)
        self.home = home
        self.repo = home / "repo"
        self.repo.mkdir()
        self.index = home / "index.json"
        self.file = self.repo / SOURCE
        self.file.parent.mkdir(parents=True)
        self.file.write_bytes(b"class A { void One() {} }")
        self.app_file = self.repo / APP_SOURCE
        self.app_file.parent.mkdir(parents=True)
        self.app_file.write_bytes(b"class B { void Test() {} }")
        def git(*args):
            return subprocess.check_output(["git", "-C", str(self.repo), *args], stderr=subprocess.PIPE).decode().strip()
        git("init", "--quiet")
        git("-c", "core.autocrlf=false", "add", SOURCE, APP_SOURCE)
        git("-c", "user.name=Local fixture", "-c", "user.email=fixture@localhost",
            "-c", "commit.gpgSign=false", "-c", "core.hooksPath=" + str(home / "nohooks"),
            "commit", "--quiet", "-m", "fixture")
        files = [{"path": path, "sha256": hashlib.sha256((self.repo / path).read_bytes()).hexdigest()}
                 for path in sorted([SOURCE, APP_SOURCE])]
        fp = hashlib.sha256("".join(f["path"] + "\0" + f["sha256"] + "\n" for f in files).encode()).hexdigest()
        self.data = {"schemaVersion": 1, "repoSha": git("rev-parse", "HEAD"),
                     "sourceFingerprint": fp,
                     "generatedAt": "2026-01-01T00:00:00Z", "diagnostics": {"completeness": "partial"},
                     "definitions": [], "references": [], "calls": [], "relations": [], "files": files}
        one, a, b = [PREFIX + x for x in ("A.One", "A.Test", "B.Test")]
        for line, sid in enumerate((one, a, b), 1):
            self.data["definitions"].append(dict(id=sid, name=sid.split(".")[-1], file=APP_SOURCE if sid == b else SOURCE, line=line,
                                               column=4, assembly="Demo", kind="Method", signature=sid))
        self.data["references"].append(dict(symbolId=one, file=SOURCE, line=4, column=3, kind="name", callerId=a))
        self.data["calls"].append(dict(callerId=a, calleeId=one, file=SOURCE, line=4, column=3, kind="call"))
        self.data["relations"].extend([
            dict(sourceId=a, targetId=one, file=SOURCE, line=2, column=4, kind="implements"),
            dict(sourceId=b, targetId=one, file=APP_SOURCE, line=3, column=4, kind="overrides"),
        ])
        self.save()
        self.command = [sys.executable, "-B", str(SERVER), "--repo", str(self.repo), "--index", str(self.index)]

    def save(self):
        self.index.write_text(json.dumps(self.data), encoding="utf-8")

    def query(self, tool, args=None, fail=False):
        p = subprocess.run(self.command + ["query", tool, json.dumps(args or {})], capture_output=True, timeout=20)
        self.assertEqual(p.returncode, 2 if fail else 0, (p.stdout, p.stderr))
        return json.loads(p.stdout)

    def test_partial_clone_git_reads_never_fetch(self):
        # Real local-only promisor fixture. A missing blob may be lazily
        # downloaded even by cat-file; ordinary local queries must not do so.
        from route_bridge import _load, ROUTES
        Repo = _load("routes", ROUTES).Repo
        def run(root, *args, env=None, check=True):
            return subprocess.run(["git", "-C", str(root), *args], env=env,
                                  capture_output=True, timeout=20, check=check)
        run(self.repo, "config", "uploadpack.allowFilter", "true")
        run(self.repo, "config", "uploadpack.allowAnySHA1InWant", "true")
        oid=run(self.repo,"rev-parse","HEAD:"+SOURCE).stdout.decode().strip()
        allowed=dict(os.environ,GIT_NO_LAZY_FETCH="0",GIT_TERMINAL_PROMPT="0")
        for name in ("guarded", "positive-control"):
            clone=self.home/name
            run(self.home,"clone","--quiet","--filter=blob:none","--no-checkout",self.repo.as_uri(),str(clone))
            self.assertNotEqual(run(clone,"cat-file","-e",oid,env=local_git_environment(),check=False).returncode,0)
            if name=="guarded":
                route=Repo.__new__(Repo)
                route.root=clone
                with patch.dict(os.environ,{"GIT_NO_LAZY_FETCH":"0","GIT_TERMINAL_PROMPT":"1"}):
                    before=dict(os.environ)
                    with self.assertRaises(IndexErrorDetail):
                        git(clone,"cat-file","blob",oid)
                    with self.assertRaises(ValueError):
                        route.git("cat-file","blob",oid)
                    self.assertEqual(os.environ,before)
                self.assertNotEqual(run(clone,"cat-file","-e",oid,env=local_git_environment(),check=False).returncode,0)
            else:
                self.assertEqual(run(clone,"cat-file","blob",oid,env=allowed).stdout,self.file.read_bytes())
                self.assertEqual(run(clone,"cat-file","-e",oid,env=local_git_environment()).returncode,0)

    def test_cli_and_bounds(self):
        self.assertTrue(self.query("status")["fresh"])
        self.assertEqual(self.query("search_symbols", {"query": "TesT", "limit": 1})["truncated"], True)
        self.assertTrue(self.query("definition", {"symbol": "Test"})["ambiguous"])
        self.assertEqual(self.query("definition", {"symbol": PREFIX + "A.Test"})["rows"][0]["line"], 2)
        self.assertEqual(self.query("references", {"symbol": "One"})["total"], 1)
        self.assertEqual(self.query("callers", {"symbol": "One"})["rows"][0]["callerId"], PREFIX + "A.Test")
        self.assertEqual(self.query("callees", {"symbol": PREFIX + "A.Test"})["rows"][0]["calleeId"], PREFIX + "A.One")
        self.assertFalse(self.query("definition", {"symbol": "Unknown"})["found"])
        self.assertIn("error", self.query("search_symbols", {"query": "a", "limit": 51}, True))
        self.assertIn("error", self.query("status", {"path": "outside"}, True))
        self.assertIn("error", self.query("context_pack", {"task_id": "DEV-CONTEXT-06", "brief": "true"}, True))
        brief=self.query("context_pack", {"task_id": "DEV-CONTEXT-06", "brief": True})
        self.assertEqual(brief["presentation"]["mode"], "brief")

    def test_source_excerpt_exact_and_no_path_or_ambiguity(self):
        r=self.query("source_excerpt",{"symbol":"One","before":0,"after":3})
        self.assertEqual(r["total"],1)
        row=r["rows"][0]
        self.assertEqual(row["file"],SOURCE)
        self.assertEqual(row["startLine"],1)
        self.assertEqual(row["endLine"],1)
        self.assertEqual(row["text"],self.file.read_text(encoding="utf-8"))
        self.assertEqual(row["sourceSha256"],hashlib.sha256(self.file.read_bytes()).hexdigest())
        ambiguity=self.query("source_excerpt",{"symbol":"Test"})
        self.assertTrue(ambiguity["ambiguous"])
        self.assertTrue(all("text" not in x for x in ambiguity["rows"]))
        for bad in ({"symbol":"One","path":"outside"},{"symbol":"One","before":21},{"symbol":"One","limit":4}):
            self.assertIn("error",self.query("source_excerpt",bad,True))
        store=IndexStore(self.repo,self.index)
        fresh=store.fresh
        def mutate(check):
            data=fresh(check)
            self.file.write_bytes(b"changed after preflight")
            return data
        original=self.file.read_bytes()
        try:
            with patch.object(store,"fresh",side_effect=mutate):
                with self.assertRaisesRegex(IndexErrorDetail,"Stale excerpt"):
                    execute(store,"source_excerpt",{"workspace":str(self.repo.resolve()),"symbol":"One"})
        finally:
            self.file.write_bytes(original)

    def test_dirty_and_scope(self):
        self.file.write_bytes(b"class B { void Two() {} }")
        self.assertIn("Stale", self.query("definition", {"symbol": "One"}, True)["error"])
        self.file.write_bytes(b"class A { void One() {} }")
        (self.file.parent / "Untracked.cs").write_text("class Untracked {}")
        self.assertIn("inventory", self.query("status", fail=True)["error"])
        self.data["repoSha"] = "0" * 40
        self.save()
        self.assertIn("HEAD", self.query("status", fail=True)["error"])

    def test_corrupt_manifest(self):
        self.data["sourceFingerprint"] = "0" * 64
        self.save()
        self.assertIn("fingerprint", self.query("status", fail=True)["error"])
        self.data["files"][0]["path"] = "src/GmcSmeta.Core/../../outside.cs"
        self.save()
        self.assertIn("Unsafe", self.query("status", fail=True)["error"])

    def test_doc_audit_independent_of_index(self):
        # The auditor reads only pinned committed Git documents. Missing graph
        # and dirty graph inputs must not prevent this separate read-only query.
        self.index.unlink()
        self.file.write_bytes(b"dirty source")
        result = self.query("audit_docs", {"limit": 1})
        self.assertEqual(result["repoSha"], self.data["repoSha"])
        self.assertEqual(Path(result["workspace"]), self.repo.resolve())
        self.assertEqual(result["scope"], "committed active documents only")
        self.assertFalse(result["workingTreeAudited"])
        self.assertFalse(result["coverageComplete"])
        self.assertEqual(result["counts"]["source_skipped"], 8)
        self.assertIn("error", self.query("audit_docs", {"limit": 51}, True))
        self.assertIn("error", self.query("audit_docs", {"path": "outside"}, True))
        self.assertIn("error", self.query("audit_docs", {"workspace": str(self.home)}, True))
        self.assertIn("error", self.query("query_batch", {"queries": [
            {"name": "audit_docs", "arguments": {}}]}, True))

    def test_scenario_refs_independent_of_index(self):
        self.index.unlink()
        self.file.write_bytes(b"dirty source")
        result=self.query("scenario_refs", {"task_id":"not-known"})
        self.assertEqual(result["repoSha"],self.data["repoSha"])
        self.assertEqual(result["scenarioReferences"]["status"],"UNKNOWN_SCENARIO")
        self.assertFalse(result["executionAllowed"])
        self.assertFalse(result["currentPass"])
        self.assertIn("error", self.query("scenario_refs", {"task_id":"R33","workspace":str(self.home)}, True))
        self.assertIn("error", self.query("scenario_refs", {"task_id":"R33","limit":9}, True))
        self.assertIn("error", self.query("query_batch", {"queries":[{"name":"scenario_refs","arguments":{"task_id":"R33"}}]}, True))

    def test_todo_queue_independent_and_no_arbitrary_paths(self):
        self.index.unlink()
        result=self.query("todo_queue", {}, True)  # Fixture has no authoritative docs.
        self.assertIn("TODO source",result["error"])
        self.assertIn("Forge TODO source",self.query("todo_queue",{"scope":"forge"},True)["error"])
        self.assertIn("error",self.query("todo_queue",{"scope":"forge","group":1},True))
        self.assertIn("error",self.query("todo_queue",{"group":0},True))
        self.assertIn("error",self.query("todo_queue",{"mode":"invalid"},True))
        self.assertIn("error",self.query("todo_queue",{"workspace":str(self.home)},True))
        self.assertIn("error",self.query("todo_queue",{"path":"outside"},True))
        self.assertIn("error",self.query("query_batch",{"queries":[{"name":"todo_queue","arguments":{}}]},True))

    def test_inventory_summary_does_not_load_graph_or_write_file(self):
        self.index.unlink()
        r=self.query("todo_inventory",{"limit":2})
        self.assertEqual(r["repoSha"],self.data["repoSha"])
        self.assertEqual(r["coverage"],"REVIEW_REQUIRED")
        self.assertFalse(r["workingTreeAudited"] or r["executionAllowed"])
        self.assertGreater(r["coverageIssueCount"],2)
        self.assertEqual(len(r["coverageIssues"]),2)
        self.assertIn("error",self.query("todo_inventory",{"output":"arbitrary.json"},True))
        self.assertIn("error",self.query("todo_inventory",{"limit":31},True))
        self.assertIn("error",self.query("query_batch",{"queries":[{"name":"todo_inventory","arguments":{}}]},True))

    def test_todo_card_on_missing_graph_is_explicitly_incomplete(self):
        self.index.unlink()
        r=self.query("todo_card",{"task_id":"PERF-014"})
        self.assertEqual(r["repoSha"],self.data["repoSha"])
        self.assertTrue(r["sourceDocsMissing"])
        self.assertFalse(r["task"]["acceptanceVerified"])
        self.assertFalse(r["executionAllowed"])
        self.assertIn("error",self.query("todo_card",{"task_id":"not an ID"},True))
        self.assertIn("error",self.query("todo_card",{"task_id":"PERF-014","workspace":str(self.home)},True))
        self.assertIn("error",self.query("query_batch",{"queries":[{"name":"todo_card","arguments":{"task_id":"PERF-014"}}]},True))

    def test_exact_file_selector_requires_batch_and_resolves_lazy_lookup(self):
        self.data["definitions"].append(dict(self.data["definitions"][1],id=PREFIX+"A.Test(System.Int32)"));self.save()
        store=IndexStore(self.repo,self.index)
        with self.assertRaises(IndexErrorDetail):store.exact_symbols_in_file(SOURCE,name="Test")
        with store.batch_snapshot():
            self.assertIsNone(store.by_id)
            self.assertEqual(store.exact_symbols_in_file(SOURCE,name="Test"),[PREFIX+"A.Test",PREFIX+"A.Test(System.Int32)"])
            self.assertEqual(store.exact_symbols_in_file(APP_SOURCE,name="Test"),[PREFIX+"B.Test"])
            self.assertEqual(store.exact_symbols_in_file(SOURCE,name="test"),[])
            self.assertEqual(store.exact_symbols_in_file(SOURCE,symbol=PREFIX+"A.Test"),[PREFIX+"A.Test"])
            self.assertEqual(store.exact_symbols_in_file(APP_SOURCE,symbol=PREFIX+"A.Test"),[])

    def test_acceptance_close_mcp_schema_bounded_explicit_receipt(self):
        from server import tool_spec
        cohort=tool_spec("claims_evidence_acquire_batch")["inputSchema"]
        self.assertEqual((cohort["properties"]["candidates"]["minItems"],cohort["properties"]["candidates"]["maxItems"]),(2,12))
        self.assertIn("confirmed",cohort["required"])
        reserve=tool_spec("claims_close_reserve")["inputSchema"]
        self.assertEqual(reserve["properties"]["members"]["maxItems"],12)
        self.assertIn("confirmed",reserve["required"])
        for name in ("claims_close_unreserve","claims_close_release"):
            schema=tool_spec(name)["inputSchema"]
            self.assertIn("confirmed",schema["required"])
            self.assertFalse(schema["properties"]["receipt"]["additionalProperties"])

    def test_wide_scope_schema_explicit_optional_marker_and_bounds(self):
        from server import tool_spec,CLAIM_MAX_LARGE_WRITE_PATHS,CLAIM_MAX_LARGE_WRITE_SYMBOLS,CLAIM_MAX_READ_PATHS,CLAIM_MAX_LARGE_READ_PATHS
        for name in ("claims_acquire","claims_plan"):
            props=tool_spec(name)["inputSchema"]["properties"]
            candidate=props["candidate"] if name=="claims_acquire" else props["candidates"]["items"]
            self.assertEqual(candidate["properties"]["writePaths"]["maxItems"],32)
            self.assertEqual(candidate["properties"]["writeSymbols"]["maxItems"],32)
            self.assertNotIn("largeWriteScopeConfirmed",candidate["required"])
            self.assertEqual(candidate["properties"]["largeWriteScopeConfirmed"]["type"],"boolean")
            self.assertEqual(candidate["properties"]["readPaths"]["maxItems"],96)
            self.assertNotIn("largeReadScopeConfirmed",candidate["required"])
            self.assertEqual(candidate["properties"]["largeReadScopeConfirmed"]["type"],"boolean")
        draft=tool_spec("scope_draft")["inputSchema"]
        self.assertEqual(draft["properties"]["writeSelectors"]["maxItems"],32)
        self.assertEqual(draft["properties"]["writePaths"]["maxItems"],32)
        self.assertNotIn("largeWriteScopeRequested",draft["required"])
        self.assertNotIn("largeWriteScopeConfirmed",draft["properties"])
        self.assertEqual(draft["properties"]["readPaths"]["maxItems"],96)
        self.assertFalse(draft["properties"]["largeReadScopeRequested"]["default"])
        self.assertNotIn("largeReadScopeRequested",draft["required"])
        self.assertNotIn("largeReadScopeConfirmed",draft["properties"])
        self.assertEqual((CLAIM_MAX_LARGE_WRITE_PATHS,CLAIM_MAX_LARGE_WRITE_SYMBOLS),(32,32))
        self.assertEqual((CLAIM_MAX_READ_PATHS,CLAIM_MAX_LARGE_READ_PATHS),(50,96))

    def test_scope_draft_is_read_only_standalone_and_requires_verified_index(self):
        store=IndexStore(self.repo,self.index)
        args=dict(workspace=str(self.repo),repo_sha=self.data["repoSha"],id="BUG-1",domain="functional",priority="P1",owner="pc1",
                  writePaths=[SOURCE],readPaths=[],writeMechanisms=[],readMechanisms=[],dependencies=[],
                  writeSelectors=[{"path":SOURCE,"name":"One"}],readSelectors=[])
        tool=next(t for t in tools(store) if t["name"]=="scope_draft")
        self.assertTrue(tool["annotations"]["readOnlyHint"])
        self.assertNotIn("authorization",tool["inputSchema"]["properties"])
        with patch("claims_client.request",side_effect=AssertionError("no central request")):
            self.assertEqual(execute(store,"scope_draft",args)["reason"],"EXACT_VERIFIED_DRAFT_INDEX_REQUIRED")
            with self.assertRaises(ValueError): execute(store,"scope_draft",dict(args,authorization="confirmed"))
            with self.assertRaises(RpcError): execute(store,"query_batch",{"workspace":str(self.repo),"queries":[{"name":"scope_draft","arguments":{k:v for k,v in args.items() if k!="workspace"}}]})

    def test_todo_card_batch_does_not_load_graph(self):
        self.index.unlink()
        ids=["PERF-014","R34.01"]
        batch=self.query("todo_card",{"task_ids":ids})
        self.assertEqual(batch["count"],2)
        shared={key:batch[key] for key in batch["sharedFields"]}
        shared["workspace"]=batch["workspace"]
        self.assertEqual([dict(shared,**r) for r in batch["cards"]],
                         [self.query("todo_card",{"task_id":key}) for key in ids])
        for args in ({},{"task_ids":[]},{"task_ids":["R34","r34"]},{"task_ids":[1]},
                     {"task_ids":["R34"],"task_id":"R34"},{"task_ids":["R34"]*6},
                     {"task_ids":ids,"workspace":str(self.home)}):
            self.assertIn("error",self.query("todo_card",args,True))
        self.assertIn("error",self.query("query_batch",{"queries":[{"name":"todo_card","arguments":{"task_ids":ids}}]},True))
        spec=next(t for t in tools() if t["name"]=="todo_card")["inputSchema"]
        self.assertEqual(spec["oneOf"],[{"required":["task_id"]},{"required":["task_ids"]}])
        store=IndexStore(self.repo,self.index)
        with patch("route_bridge.invoke_todo_card",return_value={"cards":[{"record":"X"*33000}]}):
            with self.assertRaisesRegex(ValueError,"context budget"):
                execute(store,"todo_card",{"task_ids":ids,"workspace":str(self.repo)})

    def test_exact_acceptance_cards_mcp_git_only_and_registered_alias_priority(self):
        from route_bridge import _load,ROUTES,CONTEXT
        _load("routes",ROUTES)
        cp=_load("_gmc_context_pack",CONTEXT)
        docs=self.repo/"docs";docs.mkdir(exist_ok=True)
        for file in cp.TODOS:
            (self.repo/file).write_text("# ordinary\n",encoding="utf-8")
        (docs/"MASTER_TODO.md").write_text("| ID | P | задача | статус |\n|--|--|--|--|\n"
                                         "| PERF-014 | P0 | ordinary estimate | CODE READY |\n",encoding="utf-8")
        def link(ident,file):
            return f'- <a id="s01-accept-{ident.lower()}"></a>[№{ident}](S1_ACCEPT_{file}.md#s01-accept-{ident.lower()})'
        (self.repo/cp.ACCEPT_INDEX).write_text("\n".join(link(i,f) for i,f in
            (("500","500"),("838","662"),("A1000","A1000"),("A2064","A1000")))+"\n",encoding="utf-8")
        (self.repo/cp.ACCEPT_DOCS[0]).write_text('<a id="s01-accept-500"></a>\n- [ ] **№500** exact old acceptance\n',encoding="utf-8")
        (self.repo/cp.ACCEPT_DOCS[1]).write_text('<a id="s01-accept-838"></a>\nSee archived record only\n',encoding="utf-8")
        (self.repo/cp.ACCEPT_DOCS[2]).write_text('<a id="s01-accept-a1000"></a>\n- [ ] **A1000 - CODE READY** live pending\n'
            '<a id="s01-accept-a2064"></a>\n- [ ] **A2064** exact registered acceptance rather than scenario alias\n',encoding="utf-8")
        subprocess.check_call(["git","-C",str(self.repo),"add","docs"],stdout=subprocess.DEVNULL)
        subprocess.check_call(["git","-C",str(self.repo),"-c","user.name=fixture","-c","user.email=fixture@localhost",
                               "-c","commit.gpgSign=false","commit","-qm","acceptance fixture"],stdout=subprocess.DEVNULL)
        self.index.unlink()
        ids=["500","A1000","838","A2064","PERF-014"]
        batch=self.query("todo_card",{"task_ids":ids,"scenarios":True})
        shared={key:batch[key] for key in batch["sharedFields"]};shared["workspace"]=batch["workspace"]
        cards=[dict(shared,**r) for r in batch["cards"]]
        self.assertEqual(cards,[self.query("todo_card",{"task_id":key,"scenarios":True}) for key in ids])
        for card,ident in zip(cards,ids):
            self.assertEqual(card["task"]["id"],ident)
            self.assertFalse(card["task"]["acceptanceVerified"] or card["executionAllowed"] or card["currentPass"])
        for card,ident in ((cards[0],"500"),(cards[1],"A1000"),(cards[3],"A2064")):
            self.assertEqual(card["task"]["exactRecords"],1)
            self.assertEqual(card["records"][0]["acceptanceLocator"]["id"],ident)
        self.assertEqual(cards[2]["task"]["exactRecords"],0);self.assertTrue(cards[2]["truncated"])
        self.assertIn("acceptance target has no exact checklist",cards[2]["notes"])
        self.assertEqual(cards[1]["task"]["reportedStatus"],"CODE READY")
        self.assertNotIn("reportedStatus",cards[0]["task"])

    def test_todo_scenarios_without_graph_and_strict_opt_in(self):
        self.index.unlink()
        ids=["07.3","A2064","PERF-014"]
        batch=self.query("todo_card",{"task_ids":ids,"scenarios":True})
        shared={key:batch[key] for key in batch["sharedFields"]}
        shared["workspace"]=batch["workspace"]
        self.assertEqual([dict(shared,**r) for r in batch["cards"]],
                         [self.query("todo_card",{"task_id":key,"scenarios":True}) for key in ids])
        self.assertEqual(batch["cards"][0]["scenarioReferences"]["status"],"VARIANTS_AVAILABLE")
        self.assertEqual(batch["cards"][1]["task"]["id"],"07.3")
        self.assertEqual(batch["cards"][1]["scenarioReferences"],
                         self.query("scenario_refs",{"task_id":"A2064"})["scenarioReferences"])
        self.assertFalse(batch["currentPass"] or batch["executionAllowed"])
        self.assertNotIn("scenarioReferences",self.query("todo_card",{"task_id":"07.3"}))
        self.assertIn("error",self.query("todo_card",{"task_id":"07.3","scenarios":"true"},True))
        self.assertIn("error",self.query("todo_card",{"task_id":"A2064.letter-draft-main"},True))
        self.assertIn("error",self.query("todo_card",{"task_id":"unknown text","scenarios":True},True))

    def test_affected_uses_configured_store_and_not_batch(self):
        store=IndexStore(self.repo,self.index)
        args={"workspace":str(self.repo.resolve()),"base":self.data["repoSha"]}
        with patch.object(store,"fresh",wraps=store.fresh) as fresh:
            result=execute(store,"affected",args)
            self.assertEqual(fresh.call_count,1)
        self.assertEqual(result["analysisStatus"],"CANDIDATES_ONLY")
        self.assertEqual(result["repoSha"],self.data["repoSha"])
        self.assertFalse(result["safeToSkip"] or result["executionAllowed"] or result["currentPass"])
        self.assertEqual(result["runs"],0)
        self.assertIn("error",self.query("affected",{"base":self.data["repoSha"],"workspace":str(self.home)},True))
        self.assertIn("error",self.query("affected",{"base":"main"},True))
        self.assertIn("error",self.query("query_batch",{"queries":[{"name":"affected","arguments":{"base":self.data["repoSha"]}}]},True))
        self.file.write_bytes(b"dirty")
        with self.assertRaisesRegex(ValueError,"clean"):
            execute(store,"affected",args)

    def test_arch_audit_pinned_and_nonbatch(self):
        store=IndexStore(self.repo,self.index)
        args={"workspace":str(self.repo.resolve()),"base":self.data["repoSha"]}
        result=execute(store,"audit_arch",args)
        self.assertFalse(result["testsRun"])
        self.assertEqual(result["architectureAcceptance"],"not established")
        self.assertEqual(result["verifiedRepoSha"],self.data["repoSha"])
        self.assertIsNone(store._batch_snapshot)
        with self.assertRaises(RpcError):
            execute(store,"query_batch",self._batch_args(("audit_arch",{"base":self.data["repoSha"]})))
        self.assertIn("error",self.query("audit_arch",{"base":"main"},True))
        self.assertIn("error",self.query("audit_arch",dict(args,workspace=str(self.home)),True))

    def test_relations_and_impact(self):
        # A partial declaration with the same stable ID is not a second implementation.
        original = self.data["relations"][0]
        self.data["relations"].append(dict(original, line=9))
        self.data["definitions"].append(dict(self.data["definitions"][1], line=9))
        self.save()
        status = self.query("status")
        self.assertTrue(status["relationsIndexed"])
        self.assertEqual(status["counts"]["relations"], 3)
        rows = self.query("implementations", {"symbol": "One"})
        self.assertEqual(rows["total"], 2)
        self.assertEqual({r["kind"] for r in rows["rows"]}, {"implements", "overrides"})
        self.assertEqual({r["file"] for r in rows["rows"]}, {SOURCE, APP_SOURCE})
        self.assertEqual(next(r for r in rows["rows"] if r["file"] == SOURCE)["line"], 2)
        self.assertTrue(self.query("implementations", {"symbol": "One", "limit": 1})["truncated"])
        ambiguity = self.query("implementations", {"symbol": "Test"})
        self.assertTrue(ambiguity["ambiguous"])
        self.assertEqual(ambiguity["total"], 2)
        self.assertFalse(self.query("implementations", {"symbol": "missing"})["found"])
        self.assertEqual(self.query("implementations", {"symbol": PREFIX + "A.Test"})["total"], 0)

        impact = self.query("impact", {"symbol": "One"})
        self.assertEqual(impact["scope"], "direct")
        self.assertFalse(impact["complete"])
        self.assertEqual(impact["total"], 2)
        by_file = {r["file"]: r for r in impact["rows"]}
        self.assertEqual([by_file[SOURCE][k] for k in ("references", "calls", "relations")], [1, 1, 1])
        self.assertEqual([by_file[APP_SOURCE][k] for k in ("references", "calls", "relations")], [0, 0, 1])
        limited = self.query("impact", {"symbol": "One", "limit": 1})
        self.assertTrue(limited["truncated"])
        self.assertEqual(len(limited["modules"]), 2)
        self.assertTrue(self.query("impact", {"symbol": "Test"})["ambiguous"])
        self.assertIn("error", self.query("implementations", {"symbol": "One", "limit": 51}, True))
        self.app_file.write_bytes(b"dirty")
        self.assertIn("Stale", self.query("impact", {"symbol": "One"}, True)["error"])
        self.assertIn("Stale", self.query("implementations", {"symbol": "One"}, True)["error"])

    def test_older_index_has_no_relations(self):
        del self.data["relations"]
        self.save()
        self.assertFalse(self.query("status")["relationsIndexed"])
        self.assertNotIn("relations", self.query("status")["counts"])
        self.assertEqual(self.query("callers", {"symbol": "One"})["total"], 1)
        for t in ("implementations", "impact"):
            self.assertIn("not indexed", self.query(t, {"symbol": "One"}, True)["error"])
        self.data["relations"] = {}
        self.save()
        self.assertIn("Malformed index array", self.query("status", fail=True)["error"])

    def test_two_worktrees_fail_closed(self):
        # Both real worktrees begin at identical HEAD and source bytes, then diverge.
        other = self.home / "other"
        git = ["git", "-C", str(self.repo)]
        subprocess.run(git + ["worktree", "add", "--detach", str(other), self.data["repoSha"]],
                       stdin=subprocess.DEVNULL, capture_output=True, check=True, timeout=20)
        self.assertEqual((other / SOURCE).read_bytes(), self.file.read_bytes())
        self.assertEqual(subprocess.check_output(["git", "-C", str(other), "rev-parse", "HEAD"]).decode().strip(),
                         self.data["repoSha"])
        original = self.query("status")
        self.assertEqual(Path(original["workspace"]), self.repo.resolve())
        self.assertEqual(original["repoSha"], self.data["repoSha"])
        self.assertIn("Workspace mismatch", self.query("status", {"workspace": str(other)}, True)["error"])
        self.assertIn("Workspace mismatch", self.query("status", {"workspace":
                      str(self.repo.parent / "other" / ".." / self.repo.name)}, True)["error"])
        self.assertIn("Workspace mismatch", self.query("status", {"workspace": "."}, True)["error"])

        # A wrong workspace is refused even when the pinned cache cannot be parsed.
        self.index.write_bytes(b"not valid JSON")
        self.assertIn("Workspace mismatch", self.query("status", {"workspace": str(other)}, True)["error"])
        self.assertIn("unreadable", self.query("status", fail=True)["error"])
        self.save()
        (other / SOURCE).write_bytes(b"dirty second worktree")
        self.assertTrue(self.query("status")["fresh"])
        wrong = subprocess.run([sys.executable, "-B", str(SERVER), "--repo", str(other),
                                "--index", str(self.index), "query", "status"],
                               capture_output=True, timeout=20)
        self.assertEqual(wrong.returncode, 2)
        self.assertIn("Stale", json.loads(wrong.stdout)["error"])

    def _cache_fixture(self):
        # This fixture mocks the read-only engine process contract, not Roslyn
        # verification itself. Real graph provenance is tested separately.
        graph_key, worktree = "a" * 64, "b" * 64
        self.data["provenance"] = {"schemaVersion": 1, "indexedAtSha": self.data["repoSha"],
                                   "graphKey": graph_key, "worktreeId": worktree}
        self.save()
        proof = {"verified": True, **{k: self.data["provenance"][k] for k in ("indexedAtSha", "graphKey", "worktreeId")},
                 "verifiedRepoSha": self.data["repoSha"], "sourceFingerprint": self.data["sourceFingerprint"],
                 "graphSha256": hashlib.sha256(self.index.read_bytes()).hexdigest()}
        store = IndexStore(self.repo, self.index, verify_cache=True)
        args = {"workspace": str(self.repo.resolve())}
        return store, proof, args

    def test_opted_cache_requires_fresh_engine_proof(self):
        store, proof, args = self._cache_fixture()
        with patch("index_store.run_engine_verifier", return_value=proof) as verifier:
            current = execute(store, "status", args)
            self.assertEqual(current["repoSha"], self.data["repoSha"])
            self.assertEqual(current["verifiedRepoSha"], self.data["repoSha"])
            self.assertEqual(current["indexedAtSha"], self.data["repoSha"])
            self.assertEqual(current["verificationMode"], "engine_per_query")
            execute(store, "definition", dict(args, symbol="One"))
            self.assertEqual(verifier.call_count, 2)
        # A dependency/source/engine mismatch refusal on a subsequent invocation
        # must not fall back to the last successful proof.
        with patch("index_store.run_engine_verifier", side_effect=IndexErrorDetail("engine refused changed dependency")):
            with self.assertRaisesRegex(IndexErrorDetail, "refused changed dependency"):
                execute(store, "status", args)
        self.assertIsNone(store.cache_proof)
        with patch("index_store.run_engine_verifier", return_value=dict(proof, verified=False)):
            with self.assertRaisesRegex(IndexErrorDetail, "does not bind"):
                execute(store, "status", args)
        for key in ("indexedAtSha", "graphKey", "worktreeId", "sourceFingerprint", "graphSha256", "verifiedRepoSha"):
            with patch("index_store.run_engine_verifier", return_value=dict(proof, **{key: "x"})):
                with self.assertRaisesRegex(IndexErrorDetail, "does not bind"):
                    execute(store, "status", args)
        # Caller cannot switch repo or invoke a verifier on an arbitrary pointer.
        with patch("index_store.run_engine_verifier", return_value=proof) as verifier:
            with self.assertRaisesRegex(IndexErrorDetail, "Workspace mismatch"):
                execute(store, "status", {"workspace": str(self.home)})
            verifier.assert_not_called()
        # The loaded JSON bytes must agree with the reported graph digest.
        self.data["definitions"][0]["signature"] = "tampered graph"
        self.save()
        with patch("index_store.run_engine_verifier", return_value=proof):
            with self.assertRaisesRegex(IndexErrorDetail, "does not bind"):
                execute(store, "status", args)

    def test_opted_cache_docs_only_head_change(self):
        store, proof, args = self._cache_fixture()
        original_graph = self.index.read_bytes()
        original_head = self.data["repoSha"]
        # A separate docs-only commit with identical scoped sources.
        docs = self.repo / "docs"
        docs.mkdir()
        (docs / "DEVTOOLS_TODO.md").write_text("# Forge\n\n| ID | Priority | Status | Task |\n| --- | --- | --- | --- |\n| DEV-CACHE-10 | P0 | IN PROGRESS | New verified HEAD note |\n", encoding="utf-8")
        git = ["git", "-C", str(self.repo)]
        subprocess.run(git + ["add", "docs/DEVTOOLS_TODO.md"], capture_output=True, check=True, timeout=20)
        subprocess.run(git + ["-c", "user.name=Local fixture", "-c", "user.email=fixture@localhost",
                       "-c", "commit.gpgSign=false", "-c", "core.hooksPath=" + str(self.home / "nohooks"),
                       "commit", "--quiet", "-m", "docs only"], capture_output=True, check=True, timeout=20)
        head = subprocess.check_output(git + ["rev-parse", "HEAD"]).decode().strip()
        self.assertNotEqual(head, original_head)
        self.assertIn("HEAD", self.query("status", fail=True)["error"])
        proof["verifiedRepoSha"] = head
        with patch("index_store.run_engine_verifier", return_value=proof) as verifier:
            result = execute(store, "definition", dict(args, symbol="One"))
            self.assertEqual(result["repoSha"], original_head)
            self.assertEqual(result["indexedAtSha"], original_head)
            self.assertEqual(result["verifiedRepoSha"], head)
            self.assertEqual(result["rows"][0]["id"], PREFIX + "A.One")
            verifier.assert_called_once()
            # The internal verified SHA pins current TODO/XAML reads. The
            # graph metadata and bytes still retain their original revision.
            for tool, param in (("xaml_routes", {"query": "One"}), ("task_context", {"query": "One"}),
                                ("context_pack", {"task_id": "DEV-CACHE-10"})):
                route = execute(store, tool, dict(args, **param))
                self.assertEqual(route["repoSha"], original_head)
                self.assertEqual(route["indexedAtSha"], original_head)
                self.assertEqual(route["verifiedRepoSha"], head)
                if tool == "context_pack":
                    self.assertIn("New verified HEAD note", json.dumps(route))
            with self.assertRaisesRegex(ValueError, "Invalid tool arguments"):
                execute(store, "task_context", dict(args, query="One", verifiedRepoSha=head))
            mechanism = execute(store, "find_mechanism", dict(args, query="queue"))
            self.assertEqual(mechanism["verifiedRepoSha"], head)
            self.assertEqual(mechanism["repoSha"], original_head)
        self.assertEqual(self.index.read_bytes(), original_graph)
        self.assertEqual(store.data["repoSha"], original_head)

    def test_opted_older_index_requires_provenance(self):
        with patch("index_store.run_engine_verifier") as verifier:
            with self.assertRaisesRegex(IndexErrorDetail, "no supported cache provenance"):
                execute(IndexStore(self.repo, self.index, verify_cache=True), "status",
                        {"workspace": str(self.repo.resolve())})
            verifier.assert_not_called()
        # The default mode remains compatible with original index format.
        self.assertTrue(self.query("status")["fresh"])

    def _batch_args(self, *items):
        return {"workspace": str(self.repo.resolve()), "queries":
                [{"name": t, "arguments": a} for t, a in items]}

    def test_compact_mechanism_option_in_batch(self):
        store=IndexStore(self.repo,self.index)
        args={"workspace":str(self.repo.resolve()),"query":"queue","compact":True}
        result=execute(store,"find_mechanism",args)
        self.assertEqual(result["idEncoding"],"symbolIds[integer]")
        batch=execute(store,"query_batch",self._batch_args(("find_mechanism",{"query":"queue","compact":True})))
        self.assertEqual(batch["results"][0]["result"],result)
        with self.assertRaisesRegex(ValueError,"Boolean argument"):
            execute(store,"find_mechanism",dict(args,compact="yes"))

    def test_batch_parity_and_bounds(self):
        store = IndexStore(self.repo, self.index)
        items = [("definition", {"symbol": "One"}), ("callers", {"symbol": "One"}),
                 ("impact", {"symbol": "One"}), ("status", {}), ("search_symbols", {"query": "Test"}),
                 ("find_mechanism", {"query": "queue"})]
        args = self._batch_args(*items)
        with patch.object(store, "_load", wraps=store._load) as loads, \
                patch.object(store, "verify_workspace", wraps=store.verify_workspace) as workspace:
            batch = execute(store, "query_batch", args)
            self.assertEqual(loads.call_count, 2)
            workspace.assert_called_once()
        self.assertEqual(batch["snapshotValidation"], "preflight_postflight")
        self.assertEqual(batch["repoSha"], self.data["repoSha"])
        self.assertEqual(len(batch["results"]), len(items))
        for (tool, inner), row in zip(items, batch["results"]):
            self.assertEqual(row["name"], tool)
            self.assertEqual(row["result"], execute(store, tool, dict(inner, workspace=args["workspace"])))
        self.assertIsNone(store._batch_snapshot)
        with patch.object(store, "_load", wraps=store._load) as loads:
            for bad in (self._batch_args(), self._batch_args(*([("status", {})] * 7)),
                        self._batch_args(("status", {"workspace": str(self.repo)}))):
                with self.assertRaises(ValueError):
                    execute(store, "query_batch", bad)
            for name in ("query_batch", "invented_tool"):
                with self.assertRaises(RpcError):
                    execute(store, "query_batch", self._batch_args((name, {})))
            with self.assertRaisesRegex(IndexErrorDetail, "Workspace mismatch"):
                execute(store, "query_batch", dict(args, workspace=str(self.home)))
            loads.assert_not_called()
        invalid = execute(store, "query_batch", self._batch_args(("status", {}), ("definition", {"symbol": "One", "limit": 999})))
        self.assertIn("result", invalid["results"][0])
        self.assertTrue(invalid["results"][1]["isError"])
        with patch.object(store, "query", return_value={"large": "x" * 10000}):
            oversized = execute(store, "query_batch", self._batch_args(("status", {})))
        self.assertTrue(oversized["results"][0]["isError"])
        self.assertIn("8 KiB", oversized["results"][0]["message"])
        # JSON escaping can exceed the aggregate budget even when each entry
        # fits. Never send oversized encoded MCP payloads.
        with patch.object(store, "query", return_value={"escaped": "\\" * 3500}):
            with self.assertRaisesRegex(ValueError, "overall context budget"):
                execute(store, "query_batch", self._batch_args(*([("status", {})] * 6)))

    def test_compact_batch_single_shared_identity_and_same_results(self):
        store=IndexStore(self.repo,self.index)
        args=self._batch_args(("definition",{"symbol":"One"}),("status",{}),
                              ("references",{"symbol":"One"}),("source_excerpt",{"symbol":"One"}),
                              ("definition",{"symbol":"One","limit":999}))
        full=execute(store,"query_batch",args)
        small=execute(store,"query_batch",dict(args,compact=True))
        identity={k:small[k] for k in small["sharedIdentityKeys"]}
        for old,new in zip(full["results"],small["results"]):
            if "result" in old:
                self.assertFalse(set(new["result"]) & set(identity))
                self.assertEqual(old["result"],dict(new["result"],**identity))
            else:
                self.assertEqual(old,new)
        self.assertLess(len(json.dumps(small)),len(json.dumps(full)))
        with self.assertRaises(ValueError):
            execute(store,"query_batch",dict(args,compact="true"))

    def test_batch_proof_checked_twice(self):
        store, proof, expected = self._cache_fixture()
        args = self._batch_args(("status", {}), ("definition", {"symbol": "One"}),
                                ("references", {"symbol": "One"}), ("callers", {"symbol": "One"}),
                                ("impact", {"symbol": "One"}), ("find_mechanism", {"query": "unknown fixture"}))
        with patch("index_store.run_engine_verifier", return_value=proof) as verifier:
            batch = execute(store, "query_batch", args)
            self.assertEqual(verifier.call_count, 2)
        self.assertEqual(batch["verificationMode"], "engine_batch_preflight_postflight")
        self.assertEqual(batch["indexedAtSha"], proof["indexedAtSha"])
        self.assertEqual(batch["verifiedRepoSha"], proof["verifiedRepoSha"])
        self.assertTrue(all(r["result"]["verificationMode"] == batch["verificationMode"] for r in batch["results"]))
        with patch("index_store.run_engine_verifier",return_value=proof) as verifier:
            small=execute(store,"query_batch",dict(args,compact=True))
            self.assertEqual(verifier.call_count,2)
        identity={k:small[k] for k in small["sharedIdentityKeys"]}
        for old,new in zip(batch["results"],small["results"]):
            self.assertEqual(old["result"],dict(new["result"],**identity))
        with patch("index_store.run_engine_verifier", side_effect=[proof, IndexErrorDetail("postflight proof refused")]) as verifier:
            with self.assertRaisesRegex(IndexErrorDetail, "postflight proof refused"):
                execute(store, "query_batch", dict(args,compact=True))
            self.assertEqual(verifier.call_count, 2)
        self.assertIsNone(store._batch_snapshot)
        self.assertIsNone(store.cache_proof)

    def test_batch_abort_on_mutation_and_cancel(self):
        store = IndexStore(self.repo, self.index)
        args = self._batch_args(("status", {}), ("definition", {"symbol": "One"}))
        original_query = store.query
        original_source = self.file.read_bytes()
        original_graph = self.index.read_bytes()
        def source_mutation(*a, **k):
            result = original_query(*a, **k)
            self.file.write_bytes(b"edited mid-batch")
            return result
        with patch.object(store, "query", side_effect=source_mutation):
            with self.assertRaisesRegex(IndexErrorDetail, "Stale"):
                execute(store, "query_batch", args)
        self.assertIsNone(store._batch_snapshot)
        self.file.write_bytes(original_source)

        def graph_mutation(*a, **k):
            result = original_query(*a, **k)
            self.data["definitions"][0]["signature"] = "different graph"
            self.save()
            return result
        with patch.object(store, "query", side_effect=graph_mutation):
            with self.assertRaisesRegex(IndexErrorDetail, "changed during batch"):
                execute(store, "query_batch", args)
        self.assertIsNone(store._batch_snapshot)
        self.index.write_bytes(original_graph)
        with patch.object(store, "query", side_effect=Cancelled):
            with self.assertRaises(Cancelled):
                execute(store, "query_batch", args)
        self.assertIsNone(store._batch_snapshot)
        self.assertTrue(execute(store, "status", {"workspace": args["workspace"]})["fresh"])

    def test_batch_observed_refusal_aborts_even_if_reverted(self):
        store = IndexStore(self.repo, self.index)
        original_query = store.query
        original_source = self.file.read_bytes()
        # The first result would otherwise be returned. Simulate a second
        # operation observing stale state that has already reverted by the
        # time a possible postflight would start.
        for tool, error in (("definition", IndexErrorDetail("Stale source observed during batch")),
                            ("xaml_routes", ValueError("HEAD changed during route query; retry on a stable checkout")),
                            ("task_context", ValueError("verified route HEAD or graph provenance mismatch")),
                            ("context_pack", ValueError("HEAD changed between route and context; retry"))):
            with self.subTest(tool=tool):
                inner = {"symbol": "One"} if tool == "definition" else (
                    {"task_id": "DEV-CACHE-10"} if tool == "context_pack" else {"query": "One"})
                args = self._batch_args(("status", {}), (tool, inner))
                def transient(name, *a, **k):
                    if name == tool:
                        self.file.write_bytes(b"transient observed change")
                        self.file.write_bytes(original_source)
                        raise error
                    return original_query(name, *a, **k)
                with patch.object(store, "query", side_effect=transient), \
                        patch.object(store, "_load", wraps=store._load) as loads:
                    with self.assertRaises(type(error)):
                        execute(store, "query_batch", args)
                    self.assertEqual(loads.call_count, 1)
                self.assertIsNone(store._batch_snapshot)
                self.assertIsNone(store._batch_owner)
                # The later stable snapshot is independently valid, but must
                # never launder an earlier observed refusal.
                self.assertTrue(execute(store, "status", {"workspace": args["workspace"]})["fresh"])

        normal = execute(store, "query_batch", self._batch_args(("definition", {"symbol": "Test"}),
                         ("definition", {"symbol": "One", "limit": 999})))
        self.assertTrue(normal["results"][0]["result"]["ambiguous"])
        self.assertTrue(normal["results"][1]["isError"])

    def test_lab_evidence_opt_in_workspace_and_nonbatch(self):
        default = IndexStore(self.repo, self.index)
        args = {"workspace": str(self.repo.resolve()), "evidence_id": "forge-run-" + "a" * 32}
        self.assertNotIn("lab_evidence", {t["name"] for t in tools(default)})
        with self.assertRaises(RpcError):
            execute(default, "lab_evidence", args)
        redacted = self.home / "redacted"
        redacted.mkdir()
        enabled = IndexStore(self.repo, self.index, lab_evidence_root=redacted)
        listing = {t["name"]: t for t in tools(enabled)}
        self.assertEqual(len(listing), len(tools(default)) + 1)
        self.assertIn("lab_evidence", listing)
        self.assertNotIn("lab_evidence", listing["query_batch"]["inputSchema"]["properties"]["queries"]["items"]["properties"]["name"]["enum"])
        # Mock only the already independently tested redacted reader. The
        # transport must assert current workspace/HEAD before invoking it.
        with patch("server._evidence_module") as loader:
            reader = loader.return_value.read_evidence
            head = self.data["repoSha"]
            loader.return_value.SHA = re.compile(r"[0-9a-f]{40}\Z")
            loader.return_value.REVIEWED_CASES = {
                args["evidence_id"]: SimpleNamespace(workspace=self.repo.resolve(), build_sha=head, accepted_at_sha=head)}
            reader.return_value = {"status": "ACCEPTED", "acceptedCurrent": True, "attemptConsumed": True,
                                   "buildSha": head, "acceptedAtSha": head, "verifiedRepoSha": head}
            result = execute(enabled, "lab_evidence", args)
            self.assertEqual(result["status"], "ACCEPTED")
            self.assertTrue(result["acceptedCurrent"])
            self.assertFalse(result["graphUsed"])
            self.assertEqual(result["verificationMode"], "git_clean_head_preflight_postflight")
            self.assertNotIn("indexedAtSha", result)
            self.assertNotIn("sourceFingerprint", result)
            reader.assert_called_once_with(redacted, self.repo.resolve(), self.data["repoSha"], args["evidence_id"])
            reader.reset_mock()
            with self.assertRaisesRegex(IndexErrorDetail, "Workspace mismatch"):
                execute(enabled, "lab_evidence", dict(args, workspace=str(self.home)))
            with self.assertRaisesRegex(ValueError, "Invalid tool arguments"):
                execute(enabled, "lab_evidence", dict(args, path="arbitrary"))
            with self.assertRaises(RpcError):
                execute(enabled, "query_batch", self._batch_args(("lab_evidence", {"evidence_id": args["evidence_id"]})))
            self.file.write_bytes(b"dirty")
            with self.assertRaisesRegex(IndexErrorDetail, "Stale"):
                execute(enabled, "lab_evidence", args)
            reader.assert_not_called()
        # Explicit startup cannot select arbitrary fixture/cache roots.
        command = [sys.executable, "-B", str(SERVER), "--repo", str(self.repo), "--index", str(self.index),
                   "--lab-evidence-root", str(redacted), "query", "status"]
        refused = subprocess.run(command, capture_output=True, timeout=20)
        self.assertEqual(refused.returncode, 2)
        self.assertIn("redacted lab-evidence root unavailable", json.loads(refused.stdout)["error"])

    def _evidence_commit(self, name):
        subprocess.run(["git", "-C", str(self.repo), "-c", "user.name=Local fixture",
                        "-c", "user.email=fixture@localhost", "-c", "commit.gpgSign=false",
                        "-c", "core.hooksPath=" + str(self.home / "nohooks"),
                        "commit", "--quiet", "--allow-empty", "-m", name],
                       check=True, capture_output=True, timeout=20)
        return git(self.repo, "rev-parse", "HEAD").strip()

    def test_lab_evidence_git_only_reuses_clean_history_not_graph(self):
        old = self.data["repoSha"]
        reviewed = self._evidence_commit("review")
        self.file.write_bytes(b"class A { void One() {} void Two() {} }")
        subprocess.run(["git", "-C", str(self.repo), "add", SOURCE], check=True, capture_output=True, timeout=20)
        current = self._evidence_commit("new product")
        redacted = self.home / "redacted"
        redacted.mkdir()
        enabled = IndexStore(self.repo, self.index, lab_evidence_root=redacted, verify_cache=True)
        args = {"workspace": str(self.repo.resolve()), "evidence_id": "forge-run-" + "a" * 32}
        with patch("server._evidence_module") as loader, \
                patch.object(enabled, "fresh", side_effect=AssertionError("graph verifier forbidden")), \
                patch.object(enabled, "_load", side_effect=AssertionError("graph load forbidden")):
            module = loader.return_value
            module.SHA = re.compile(r"[0-9a-f]{40}\Z")
            module.REVIEWED_CASES = {args["evidence_id"]: SimpleNamespace(
                workspace=self.repo.resolve(), build_sha=old, accepted_at_sha=reviewed)}
            module.read_evidence.return_value = {"status": "FAILED_NOT_ACCEPTED", "acceptedCurrent": False,
                "buildSha": old, "reviewedAtSha": reviewed, "verifiedRepoSha": current}
            # The stale, corrupt, and absent graph versions all give the same
            # exact redacted historical result. No graph provenance is claimed.
            for state in ("stale", "corrupt", "missing"):
                if state == "corrupt":
                    self.index.write_bytes(b"not a graph")
                elif state == "missing":
                    self.index.unlink()
                answer = execute(enabled, "lab_evidence", args)
                self.assertEqual(answer["repoSha"], current)
                self.assertEqual(answer["verifiedRepoSha"], current)
                self.assertEqual(answer["buildSha"], old)
                self.assertEqual(answer["reviewedAtSha"], reviewed)
                self.assertFalse(answer["acceptedCurrent"])
                self.assertFalse(answer["graphUsed"])
                self.assertNotIn("indexedAtSha", answer)
                self.assertNotIn("sourceFingerprint", answer)
                self.assertEqual(answer["verificationMode"], "git_clean_head_preflight_postflight")
            self.assertEqual(module.read_evidence.call_count, 3)
            # Known ID from an unrelated clean branch is not authorized by
            # merely sharing the old build. The review must be in its ancestry.
            subprocess.run(["git", "-C", str(self.repo), "checkout", "--quiet", "--detach", old],
                           check=True, capture_output=True, timeout=20)
            unrelated = self._evidence_commit("other branch")
            self.assertNotEqual(unrelated, current)
            module.read_evidence.reset_mock()
            with self.assertRaisesRegex(IndexErrorDetail, "ancestry"):
                execute(enabled, "lab_evidence", args)
            module.read_evidence.assert_not_called()
            # Exact historical build remains queryable with known immutable
            # review, matching the prior acceptedCurrent contract.
            subprocess.run(["git", "-C", str(self.repo), "checkout", "--quiet", "--detach", old],
                           check=True, capture_output=True, timeout=20)
            module.read_evidence.return_value.update(verifiedRepoSha=old)
            self.assertEqual(execute(enabled, "lab_evidence", args)["verifiedRepoSha"], old)
            module.REVIEWED_CASES[args["evidence_id"]].accepted_at_sha = "0"*40
            module.read_evidence.reset_mock()
            with self.assertRaisesRegex(IndexErrorDetail, "ancestry"):
                execute(enabled, "lab_evidence", args)
            module.read_evidence.assert_not_called()
            # Back to real current checkout for ordinary semantic refusal.
            subprocess.run(["git", "-C", str(self.repo), "checkout", "--quiet", "--detach", current],
                           check=True, capture_output=True, timeout=20)
        self.save()
        strict = IndexStore(self.repo, self.index)
        with self.assertRaisesRegex(IndexErrorDetail, "Stale"):
            execute(strict, "status", {"workspace": args["workspace"]})

    def test_lab_evidence_detects_dirty_hidden_and_midread_changes(self):
        head = self.data["repoSha"]
        root = self.home / "redacted"
        root.mkdir()
        store = IndexStore(self.repo, self.index, lab_evidence_root=root)
        args = {"workspace": str(self.repo.resolve()), "evidence_id": "forge-run-" + "a" * 32}
        with patch("server._evidence_module") as loader:
            module = loader.return_value
            module.SHA = re.compile(r"[0-9a-f]{40}\Z")
            module.REVIEWED_CASES = {args["evidence_id"]: SimpleNamespace(
                workspace=self.repo.resolve(), build_sha=head, accepted_at_sha=head)}
            answer = {"status": "ACCEPTED", "acceptedCurrent": True, "buildSha": head,
                      "acceptedAtSha": head, "verifiedRepoSha": head}
            reader = module.read_evidence
            reader.return_value = answer
            original = self.file.read_bytes()
            # Tracked and untracked dirt are refused before the redacted read.
            self.file.write_bytes(b"dirty")
            with self.assertRaisesRegex(IndexErrorDetail, "dirty checkout"):
                execute(store, "lab_evidence", args)
            self.file.write_bytes(original)
            untracked = self.repo / "untracked.txt"
            untracked.write_bytes(b"test")
            with self.assertRaisesRegex(IndexErrorDetail, "dirty checkout"):
                execute(store, "lab_evidence", args)
            untracked.unlink()
            subprocess.run(["git", "-C", str(self.repo), "update-index", "--assume-unchanged", SOURCE],
                           check=True, capture_output=True, timeout=20)
            with self.assertRaisesRegex(IndexErrorDetail, "dirty checkout"):
                execute(store, "lab_evidence", args)
            subprocess.run(["git", "-C", str(self.repo), "update-index", "--no-assume-unchanged", SOURCE],
                           check=True, capture_output=True, timeout=20)
            reader.assert_not_called()
            def dirty(*a):
                self.file.write_bytes(b"dirty during read")
                return answer
            reader.side_effect = dirty
            with self.assertRaisesRegex(IndexErrorDetail, "dirty checkout"):
                execute(store, "lab_evidence", args)
            self.file.write_bytes(original)
            def changed(*a):
                self._evidence_commit("change during read")
                return answer
            reader.side_effect = changed
            with self.assertRaisesRegex(IndexErrorDetail, "HEAD changed"):
                execute(store, "lab_evidence", args)
            reader.side_effect = None
            # A verdict with unbound identity is refused, not relabelled.
            with self.assertRaisesRegex(IndexErrorDetail, "identity"):
                execute(store, "lab_evidence", args)

    def test_external_source_pointer_refused(self):
        self.data["definitions"][0]["file"] = "../outside.cs"
        self.save()
        self.assertIn("coordinate", self.query("definition", {"symbol": "One"}, True)["error"])
        self.data["calls"][0]["file"] = "../outside.cs"
        self.save()
        self.assertIn("coordinate", self.query("callers", {"symbol": "One"}, True)["error"])
        self.data["relations"][0]["file"] = "../outside.cs"
        self.save()
        self.assertIn("coordinate", self.query("implementations", {"symbol": "One"}, True)["error"])

    def test_real_stdio(self):
        p = subprocess.Popen(self.command + ["stdio"], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                             stderr=subprocess.PIPE, text=True, encoding="utf-8")
        replies = queue.Queue()
        def reader():
            for line in p.stdout:
                replies.put(line)
        threading.Thread(target=reader, daemon=True).start()
        try:
            def send(method, params=None, rid=None, add_workspace=True):
                if method == "tools/call" and add_workspace:
                    params = dict(params)
                    args = dict(params.get("arguments", {}))
                    args.setdefault("workspace", str(self.repo.resolve()))
                    params["arguments"] = args
                m = {"jsonrpc": "2.0", "method": method}
                if params is not None: m["params"] = params
                if rid is not None: m["id"] = rid
                p.stdin.write(json.dumps(m) + "\n")
                p.stdin.flush()

            def read(rid):
                try:
                    reply = json.loads(replies.get(timeout=10))
                except queue.Empty:
                    self.fail(f"MCP timeout at {rid}, child exit {p.poll()}")
                self.assertEqual(reply["id"], rid)
                return reply
            send("initialize", {"protocolVersion": "future", "capabilities": {}, "clientInfo":
                                {"name": "local-smoke", "version": "1"}}, 1)
            self.assertEqual(read(1)["result"]["protocolVersion"], "2025-11-25")
            send("notifications/initialized")
            send("tools/list", {}, 2)
            listed = read(2)["result"]["tools"]
            names = {t["name"] for t in listed}
            self.assertLessEqual({"status", "definition", "references", "callers", "callees", "search_symbols",
                                  "implementations", "impact", "context_pack", "find_mechanism", "query_batch", "audit_docs", "scenario_refs", "affected", "todo_queue", "todo_card", "audit_arch"}, names)
            self.assertTrue(all("workspace" in t["inputSchema"]["required"] for t in listed))
            self.assertNotIn("lab_evidence", names)  # lab evidence is still opt-in
            send("tools/call", {"name": "status", "arguments": {}}, 21, add_workspace=False)
            self.assertTrue(read(21)["result"]["isError"])
            send("tools/call", {"name": "status", "arguments": {"workspace": str(self.home)}}, 22)
            self.assertIn("Workspace mismatch", read(22)["result"]["content"][0]["text"])
            send("notifications/cancelled", {"requestId": "nonexistent"})
            send("ping", {}, 3)
            self.assertEqual(read(3)["result"], {})
            send("tools/call", {"name": "callers", "arguments": {"symbol": "One"}}, 4)
            caller_result = json.loads(read(4)["result"]["content"][0]["text"])
            self.assertEqual(caller_result["total"], 1)
            self.assertEqual(Path(caller_result["workspace"]), self.repo.resolve())
            self.assertEqual(caller_result["repoSha"], self.data["repoSha"])
            send("tools/call", {"name": "implementations", "arguments": {"symbol": "One"}}, 41)
            self.assertEqual(json.loads(read(41)["result"]["content"][0]["text"])["total"], 2)
            send("tools/call", {"name": "impact", "arguments": {"symbol": "One"}}, 42)
            self.assertEqual(json.loads(read(42)["result"]["content"][0]["text"])["total"], 2)
            send("tools/call", {"name": "context_pack", "arguments": {"task_id": "DEV-CONTEXT-06"}}, 43)
            ctx = json.loads(read(43)["result"]["content"][0]["text"])
            self.assertIn("proofBoundary", ctx)
            self.assertEqual(ctx["repoSha"], self.data["repoSha"])
            send("tools/call", {"name": "find_mechanism", "arguments": {"query": "queue"}}, 44)
            mech = json.loads(read(44)["result"]["content"][0]["text"])
            self.assertEqual(mech["status"], "not_indexed")
            self.assertEqual(Path(mech["workspace"]), self.repo.resolve())
            send("tools/call", {"name": "find_mechanism", "arguments": {"query": "unknown fixture mechanism"}}, 45)
            unknown = json.loads(read(45)["result"]["content"][0]["text"])
            self.assertEqual(unknown["status"], "unknown_category")
            self.assertEqual(unknown["repoSha"], self.data["repoSha"])
            send("tools/call", {"name": "query_batch", "arguments": {"queries": [
                {"name": "definition", "arguments": {"symbol": "One"}},
                {"name": "callers", "arguments": {"symbol": "One"}}]}}, 47)
            batch = json.loads(read(47)["result"]["content"][0]["text"])
            self.assertEqual(batch["snapshotValidation"], "preflight_postflight")
            self.assertEqual(len(batch["results"]), 2)
            self.file.write_bytes(b"stale source")
            send("tools/call", {"name": "find_mechanism", "arguments": {"query": "unknown fixture mechanism"}}, 46)
            self.assertIn("Stale", read(46)["result"]["content"][0]["text"])
            send("tools/call", {"name": "audit_docs", "arguments": {"limit": 1}}, 48)
            doc_audit = json.loads(read(48)["result"]["content"][0]["text"])
            self.assertEqual(doc_audit["repoSha"], self.data["repoSha"])
            self.assertEqual(doc_audit["counts"]["source_skipped"], 8)
            self.assertFalse(doc_audit["workingTreeAudited"])
            send("tools/call", {"name": "status", "arguments": {}}, 5)
            self.assertTrue(read(5)["result"]["isError"])
            send("tools/call", {"name": "made_up", "arguments": {}}, 6)
            self.assertEqual(read(6)["error"]["code"], -32602)
            p.stdin.close()
            self.assertEqual(p.wait(timeout=5), 0)
            self.assertEqual(p.stderr.read(), "")
        finally:
            if p.poll() is None: p.kill()
            p.wait(timeout=10)
            for stream in (p.stdin, p.stdout, p.stderr):
                stream.close()


if __name__ == "__main__":
    unittest.main()
