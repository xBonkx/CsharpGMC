"""Mini local Git fixtures; scenario planner must never launch a test or mutate a DB."""
import json
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

import verify_plan as v


class PlanTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.tmp=tempfile.TemporaryDirectory()
        cls.repo=r=Path(cls.tmp.name)
        for folder in ("docs","src/GmcSmeta.App","tests/GmcSmeta.App.Checks"):
            (r/folder).mkdir(parents=True)
        (r/"docs/Task.md").write_text('<a id="task"></a>\n- [ ] R25.21 criterion\n',encoding="utf-8")
        (r/"docs/Done.md").write_text('<a id="accepted"></a>**A2063** — PASS old fixture only\n',encoding="utf-8")
        (r/"src/GmcSmeta.App/Entry.cs").write_text("private void Handler()\n",encoding="utf-8")
        (r/"tests/GmcSmeta.App.Checks/Test.cs").write_text("internal static int Run(string manifest)\n",encoding="utf-8")
        (r/"tests/GmcSmeta.App.Checks/Program.cs").write_text('if (args is ["--verify-example",var manifest]) return Example.Run(manifest);\n',encoding="utf-8")
        def git(*args):
            return subprocess.check_output(["git","-C",str(r),*args],stdin=subprocess.DEVNULL,stderr=subprocess.DEVNULL).decode().strip()
        cls.git=staticmethod(git)
        git("init","-q")
        git("add","--","src","docs","tests")
        git("-c","user.name=fixture","-c","user.email=fixture@localhost","-c","commit.gpgsign=false","commit","-qm","fixture")
        cls.sha=git("rev-parse","HEAD")
        cls.row={"variantId":"R25.21.sample","aliases":["R25.21","№563"],"contextId":"R25.21","feature":"Sample only",
                 "fixturePolicy":"fresh-approved-isolated-native-fixture",
                 "taskReference":{"path":"docs/Task.md","locator":'<a id="task"></a>'},
                 "entryReferences":[{"path":"src/GmcSmeta.App/Entry.cs","signature":"private void Handler()"}],
                 "testReference":{"path":"tests/GmcSmeta.App.Checks/Test.cs","signature":"internal static int Run(string manifest)"},
                 "runner":{"path":"tests/GmcSmeta.App.Checks/Program.cs","signature":'if (args is ["--verify-example",var manifest]) return Example.Run(manifest);',"flag":"--verify-example"},
                 "historicalReference":{"commit":cls.sha,"path":"docs/Done.md","anchor":'<a id="accepted"></a>',
                                     "kind":"explicit-historical-pass","acceptanceId":"A2063","passMarker":"**A2063** — PASS"}}

    @classmethod
    def tearDownClass(cls):
        cls.tmp.cleanup()

    def catalog(self,*rows):
        return v.validate_catalog({"schemaVersion":1,"scenarios":list(rows or [self.row])})

    def plan(self,query="№ 563",index=None,catalog=None):
        answer=v._plan(self.repo,index,query,15,catalog or self.catalog())
        self.assertEqual(answer["runs"],0)
        self.assertFalse(answer["currentPass"])
        self.assertFalse(answer["executionAllowed"])
        self.assertLessEqual(len(json.dumps(answer,ensure_ascii=False,separators=(",",":")).encode()),v.MAX_BYTES)
        return answer

    def test_exact_ref_discovery_without_index(self):
        r=self.plan()
        self.assertEqual(r["planStatus"],"BLOCKED_INDEX")
        self.assertEqual(r["entryReferences"][0]["line"],1)
        self.assertIn("historical PASS",r["historicalReference"]["historicalStatus"])
        self.assertFalse(r["historicalReference"]["currentPass"])
        self.assertEqual(r["executionStatus"],"BLOCKED_FRESH_MANIFEST_REQUIRED")

    def test_ready_readonly_plan_not_execution(self):
        ctx={"resolution":"resolved","task":{"reportedStatus":"CODE READY","acceptanceVerified":False},
             "records":[{"line":2,"criterion":{"text":"actual current criterion","partial":False}}]}
        with patch.object(v,"query_context",return_value=ctx) as provider:
            r=self.plan(index="existing")
            provider.assert_called_once()
        self.assertEqual(r["planStatus"],"READY_PLAN_ONLY")
        self.assertEqual(r["context"]["records"][0]["criterion"]["text"],"actual current criterion")
        self.assertEqual(r["runnerFlag"],"--verify-example")

    def test_backend_review_required_is_deny_only_even_with_resolved_context(self):
        from reference_catalog import BACKEND_REVIEW_BLOCKED, lookup_references
        residual={"commit":self.sha,"path":"docs/Task.md","anchor":'<a id="task"></a>',
                  "kind":"residual-record"}
        row=dict(self.row,backendReviewRequired=True,historicalReference=residual)
        catalog=self.catalog(row)
        ctx={"resolution":"resolved","task":{"reportedStatus":"CODE READY","acceptanceVerified":False},
             "records":[{"line":2,"criterion":{"text":"actual current criterion","partial":False}}]}
        with patch.object(v,"query_context",return_value=ctx):
            plan=self.plan(index="existing",catalog=catalog)
        self.assertEqual(plan["planStatus"],BACKEND_REVIEW_BLOCKED)
        self.assertEqual(plan["executionStatus"],BACKEND_REVIEW_BLOCKED)
        self.assertIs(plan["backendReviewRequired"],True)
        self.assertIn("not authorization",plan["executionPrerequisites"][0])
        self.assertEqual(plan["historicalReference"]["kind"],"residual-record")
        self.assertIn("not a native PASS assertion",plan["historicalReference"]["historicalStatus"])
        self.assertFalse(plan["historicalReference"]["currentPass"])
        no_index=self.plan(catalog=catalog)
        self.assertEqual(no_index["planStatus"],BACKEND_REVIEW_BLOCKED)
        self.assertEqual(no_index["context"]["resolution"],"blocked")
        with patch("reference_catalog.load_catalog",return_value=catalog):
            result=lookup_references(self.repo,"№563")
        refs=result["scenarioReferences"]
        self.assertEqual(refs["status"],"POINTERS_RESOLVED")
        self.assertEqual(refs["executionStatus"],BACKEND_REVIEW_BLOCKED)
        self.assertIs(refs["backendReviewRequired"],True)
        self.assertFalse(result["currentPass"] or result["executionAllowed"] or
                         refs["currentPass"] or refs["executionAllowed"])
        for bad in (False,None,0,1,"true","reviewed"):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                self.catalog(dict(self.row,backendReviewRequired=bad))
        # Existing registry rows without this field retain their exact prior plan.
        with patch.object(v,"query_context",return_value=ctx):
            old=self.plan(index="existing")
        self.assertEqual(old["planStatus"],"READY_PLAN_ONLY")
        self.assertEqual(old["executionStatus"],"BLOCKED_FRESH_MANIFEST_REQUIRED")
        self.assertNotIn("backendReviewRequired",old)

    def test_backend_review_does_not_hide_bad_reference_or_choose_ambiguous_runner(self):
        from reference_catalog import BACKEND_REVIEW_BLOCKED
        row=dict(self.row,backendReviewRequired=True)
        entry=dict(row["entryReferences"][0],signature="private void Missing()")
        stale=self.plan(catalog=self.catalog(dict(row,entryReferences=[entry])))
        self.assertEqual(stale["planStatus"],"BLOCKED_SOURCE_REFERENCE")
        self.assertEqual(stale["executionStatus"],BACKEND_REVIEW_BLOCKED)
        old=dict(row["historicalReference"],commit="0"*40)
        with patch.object(v,"query_context",return_value={"resolution":"resolved","records":[{}]}):
            history=self.plan(index="existing",catalog=self.catalog(dict(row,historicalReference=old)))
        self.assertEqual(history["planStatus"],"BLOCKED_HISTORICAL_REFERENCE")
        self.assertEqual(history["executionStatus"],BACKEND_REVIEW_BLOCKED)
        other=dict(row,variantId="R25.21.other")
        ambiguous=self.plan(catalog=self.catalog(row,other))
        self.assertEqual(ambiguous["planStatus"],"AMBIGUOUS_SCENARIO")
        self.assertNotIn("runnerFlag",ambiguous)

    def test_registered_a1000_stock_route_is_residual_and_backend_blocked(self):
        from reference_catalog import load_catalog, select, for_context
        catalog=load_catalog()
        row,=select(catalog,"A1000")
        self.assertEqual(row["variantId"],"A1000.kp-checked-opening")
        self.assertEqual(select(catalog,"№A1000"),[row])
        self.assertIn(row,for_context(catalog,"A1000"))
        self.assertIs(row["backendReviewRequired"],True)
        anchor='<a id="s01-accept-a1000"></a>'
        self.assertEqual(row["taskReference"],{"path":"docs/S1_ACCEPT_A1000.md","locator":anchor})
        self.assertEqual(row["historicalReference"],{"commit":"18d639236f365df90f6c2c7fa1c7c63842047475",
                         "path":"docs/S1_ACCEPT_A1000.md","anchor":anchor,"kind":"residual-record"})
        self.assertEqual(row["fixturePolicy"],"fresh-approved-isolated-native-fixture")
        self.assertEqual(row["testReference"],{"path":"tests/GmcSmeta.App.Checks/OwnedEstimateOpeningGrantChecks.cs",
                         "signature":"internal static int Run(string manifestPath,string documentText,string expectedJournalText,string expectedCheckpointText)"})
        self.assertEqual(row["runner"]["flag"],"--owned-estimate-opening-grant-check")
        self.assertEqual([x["path"] for x in row["entryReferences"]],
                         ["src/GmcSmeta.App/EstimateView.xaml.cs","src/GmcSmeta.App/EstimateView.OpeningViewport.cs",
                          "src/GmcSmeta.App/OpeningGridRows.cs"])
        self.assertEqual([x["signature"] for x in row["entryReferences"]],
                         ["internal async Task ShowInitialEstimateViewportAsync(long request, EstimateDocument document, SqlWriteFeedCursor? cursor,",
                          "internal Task<bool> BindOpeningRows<T>(DataGrid grid, IReadOnlyList<T> rows, Func<bool> current, Stack<Action> undo,",
                          "internal static async Task<bool> Bind<T>(DataGrid grid, IReadOnlyList<T> rows, Func<bool> current, Stack<Action> undo,"])

    def test_unknown_ambiguous_never_query(self):
        with patch.object(v,"Pinned",side_effect=AssertionError("unknown should not inspect repo")):
            self.assertEqual(self.plan("other")["planStatus"],"UNKNOWN_SCENARIO")
            other=dict(self.row,variantId="R25.21.other")
            self.assertEqual(self.plan("№563",catalog=self.catalog(self.row,other))["planStatus"],"AMBIGUOUS_SCENARIO")

    def test_standalone_reference_lookup_pinned_and_nonexecuting(self):
        from reference_catalog import lookup_references
        catalog=self.catalog()
        with patch("reference_catalog.load_catalog",return_value=catalog):
            result=lookup_references(self.repo,"№563")
            self.assertEqual(result["repoSha"],self.sha)
            self.assertEqual(result["scenarioReferences"]["status"],"POINTERS_RESOLVED")
            self.assertFalse(result["currentPass"])
            self.assertFalse(result["executionAllowed"])
            self.assertEqual(result["scenarioReferences"]["testReference"]["line"],1)
            unknown=lookup_references(self.repo,"missing")
            self.assertEqual(unknown["scenarioReferences"]["status"],"UNKNOWN_SCENARIO")
        first=dict(self.row,aliases=["variant-one"])
        second=dict(first,variantId="R25.21.other",aliases=["variant-two"])
        with patch("reference_catalog.load_catalog",return_value=self.catalog(first,second)):
            result=lookup_references(self.repo,"R25.21",1)
            refs=result["scenarioReferences"]
            self.assertEqual(refs["candidateCount"],2)
            self.assertTrue(refs["variantCandidatesTruncated"])
            self.assertNotIn("runnerFlag",refs)
        with patch("reference_catalog.load_catalog",return_value=catalog):
            before=(self.repo/"src/GmcSmeta.App/Entry.cs").read_bytes()
            try:
                (self.repo/"src/GmcSmeta.App/Entry.cs").write_text("dirty",encoding="utf-8")
                blocked=lookup_references(self.repo,"№563")
                self.assertEqual(blocked["scenarioReferences"]["status"],"BLOCKED_SOURCE_REFERENCE")
            finally:
                (self.repo/"src/GmcSmeta.App/Entry.cs").write_bytes(before)

    def test_audit_current_stale_and_historical_unknown_separate(self):
        from reference_catalog import audit_references
        old=self.row
        stale=dict(old,variantId="fixture.stale",entryReferences=[dict(old["entryReferences"][0],signature="private void Missing()")])
        history=dict(old,variantId="fixture.history",historicalReference=dict(old["historicalReference"],commit="0"*40))
        result=audit_references(self.repo,catalog=self.catalog(old,stale,history))
        self.assertEqual(result["counts"]["resolvedVariants"],1)
        self.assertEqual(result["counts"]["staleCurrentPointers"],1)
        self.assertEqual(result["counts"]["unverifiedHistoricalVariants"],1)
        self.assertEqual(result["stalePointers"][0]["variantId"],"fixture.stale")
        self.assertFalse(result["executionAllowed"] or result["currentPass"])

    def test_pinned_blob_cache_exact_bounded_and_request_local(self):
        import reference_catalog as r
        root=r.Pinned(self.repo)
        with patch.object(root,"git",wraps=root.git) as reader:
            first=root.blob(root.sha,"docs/Task.md")
            self.assertIsInstance(first,tuple)
            self.assertEqual(root.blob(root.sha,"docs/Task.md"),first)
            self.assertEqual(reader.call_count,3)
            # Path and revision restrictions still run before a cache hit.
            self.assertIsNone(root.blob(root.sha,"docs/Task.md",source=True))
            self.assertIsNone(root.blob("0"*40,"docs/Task.md"))
            after=reader.call_count
            self.assertIsNone(root.blob("0"*40,"docs/Task.md"))
            self.assertGreater(reader.call_count,after)  # failures are never cached
            self.assertEqual(root.blob(root.sha,"docs/Task.md"),first)
        other=r.Pinned(self.repo)
        with patch.object(other,"git",wraps=other.git) as reader:
            self.assertEqual(other.blob(other.sha,"docs/Task.md"),first)
            self.assertEqual(reader.call_count,3)
        uncached=r.Pinned(self.repo)
        with patch.object(r,"MAX_PINNED_BYTES",0), patch.object(uncached,"git",wraps=uncached.git) as reader:
            self.assertEqual(uncached.blob(uncached.sha,"docs/Task.md"),first)
            self.assertEqual(uncached.blob(uncached.sha,"docs/Task.md"),first)
            self.assertEqual(reader.call_count,6)
        # A dirty working file cannot turn an already cached literal into fresh evidence.
        original=(self.repo/"src/GmcSmeta.App/Entry.cs").read_bytes()
        good=r.resolve_references(root,self.row)
        self.assertEqual(good["status"],"POINTERS_RESOLVED")
        try:
            (self.repo/"src/GmcSmeta.App/Entry.cs").write_text("dirty",encoding="utf-8")
            self.assertEqual(r.resolve_references(root,self.row)["status"],"BLOCKED_SOURCE_REFERENCE")
        finally:
            (self.repo/"src/GmcSmeta.App/Entry.cs").write_bytes(original)

    def test_audit_cache_preserves_results_and_avoids_repeated_git_reads(self):
        import reference_catalog as r
        second=dict(self.row,variantId="R25.21.sample2",aliases=["sample2"])
        catalog=self.catalog(self.row,second)
        real=r.shared_git()
        def measured(cache_bytes):
            with patch.object(r,"MAX_PINNED_BYTES",cache_bytes), \
                 patch.object(r,"shared_git",return_value=real) as factory:
                root=r.Pinned(self.repo)
                with patch.object(r,"Pinned",return_value=root), patch.object(root,"git",wraps=root.git) as reader:
                    result=r.audit_references(self.repo,catalog=catalog)
                    calls=reader.call_count
            return result,calls
        baseline,old_calls=measured(0)
        actual,new_calls=measured(r.MAX_PINNED_BYTES)
        self.assertEqual(actual,baseline)
        self.assertEqual(actual["counts"]["resolvedVariants"],2)
        self.assertLess(new_calls,old_calls)
        # No cached historical PASS becomes a current one.
        self.assertFalse(actual["executionAllowed"] or actual["currentPass"])

    def test_registered_shipment_variants_do_not_choose_runner_by_parent(self):
        from reference_catalog import load_catalog, select, for_context, describe_context_variants
        catalog=load_catalog()
        for alias,kind in (("A2062","shipment-filtered-stock"),("A2075","shipment-filtered-remainder")):
            row,=select(catalog,alias)
            self.assertEqual(row["variantId"],alias+"."+kind)
            self.assertEqual(row["historicalReference"]["acceptanceId"],alias)
            self.assertEqual(row["runner"]["flag"],"--runtime-owned-shipment-add-check")
        self.assertEqual(select(catalog,"R34.01"),[])
        variants=describe_context_variants(catalog,"R34.01",8)
        self.assertEqual(variants["candidateCount"],2)
        self.assertFalse(variants["executionAllowed"] or variants["currentPass"])
        self.assertNotIn("runnerFlag",variants)
        supplier,=select(catalog,"A2065")
        self.assertEqual(for_context(catalog,"R43.01"),[supplier])
        self.assertEqual(supplier["historicalReference"]["passMarker"],"**A2065 / R43.20** - PASS")

    def test_registered_letter_variants_preserve_distinct_fixture_paths(self):
        from reference_catalog import load_catalog, select, describe_context_variants
        catalog=load_catalog()
        main,=select(catalog,"A2064")
        dop,=select(catalog,"A2070")
        self.assertEqual(main["contextId"],"07.3")
        self.assertEqual(dop["contextId"],"07.3")
        self.assertEqual(main["runner"],dop["runner"])
        self.assertEqual(main["runner"]["flag"],"--runtime-guid-letter-create-ui-check")
        self.assertEqual(main["historicalReference"]["acceptanceId"],"A2064")
        self.assertEqual(dop["historicalReference"]["passMarker"],"**A2070 / 07.3 blank DOP** - PASS")
        self.assertEqual(dop["entryReferences"][:len(main["entryReferences"])],main["entryReferences"])
        self.assertEqual([x["signature"] for x in dop["entryReferences"][len(main["entryReferences"]):]],
                         ["internal static int Prepare()","internal static Letter.Scenario LoadScenario(string cs)"])
        self.assertEqual(select(catalog,"07.3"),[])
        parent=describe_context_variants(catalog,"07.3",8)
        self.assertEqual(parent["candidateCount"],2)
        self.assertFalse(parent["executionAllowed"] or parent["currentPass"])
        self.assertNotIn("runnerFlag",parent)

    def test_historical_anchor_not_pass_without_exact_id(self):
        ref=dict(self.row["historicalReference"],acceptanceId="A2064",passMarker="**A2064** — PASS")
        with patch.object(v,"query_context",return_value={"resolution":"resolved","records":[{}]}):
            r=self.plan(index="existing",catalog=self.catalog(dict(self.row,historicalReference=ref)))
        self.assertEqual(r["historicalReference"]["resolution"],"unresolved")
        self.assertEqual(r["planStatus"],"BLOCKED_HISTORICAL_REFERENCE")

    def test_reference_missing_refuses(self):
        entry=dict(self.row["entryReferences"][0],signature="private void Missing()")
        r=self.plan(catalog=self.catalog(dict(self.row,entryReferences=[entry])))
        self.assertEqual(r["planStatus"],"BLOCKED_SOURCE_REFERENCE")

    def test_dirty_source_is_pinned_and_blocked(self):
        path=self.repo/"src/GmcSmeta.App/Entry.cs"
        original=path.read_bytes()
        try:
            path.write_text("changed source",encoding="utf-8")
            r=self.plan()
            self.assertEqual(r["planStatus"],"BLOCKED_SOURCE_REFERENCE")
            self.assertIn("src/GmcSmeta.App/Entry.cs",r["changedSourcePaths"])
            self.assertEqual(r["entryReferences"][0]["resolution"],"resolved")
        finally:
            path.write_bytes(original)

    def test_registry_rejects_escape_and_duplicate(self):
        for bad in ["../secret.cs","src/GmcSmeta.App/../secret.cs","C:/secret.cs","src/GmcSmeta.App/Entry.cs\0"]:
            row=dict(self.row,entryReferences=[{"path":bad,"signature":"foo"}])
            with self.assertRaises(ValueError):
                self.catalog(row)
        with self.assertRaises(ValueError):
            self.catalog(self.row,self.row)

    def test_context_api_validates_pinned_identity_and_arguments(self):
        root=v.Pinned(self.repo)
        fake={"repoSha":self.sha,"task":{"id":"R25.21","exactRecords":1,"reportedStatus":"CODE READY"},"records":[{"criterion":{"text":"live doc"}}]}
        reply=subprocess.CompletedProcess([],0,json.dumps(fake).encode(),b"")
        with patch.object(v.subprocess,"run",return_value=reply) as child:
            r=v.query_context(root,"explicit-cache.json","R25.21",15)
            cmd=child.call_args.args[0]
            self.assertIn("context_pack",cmd)
            self.assertNotIn("--verify-example",cmd)
            self.assertNotIn("--verify-cache",cmd)
            self.assertEqual(r["resolution"],"resolved")
        with patch.object(v.subprocess,"run",return_value=reply):
            self.assertEqual(v.query_context(root,"explicit-cache.json","R25.21",15,verify_cache=True)["resolution"],"blocked")
        verified=dict(fake,repoSha="a"*40,verifiedRepoSha=self.sha,indexedAtSha="a"*40,verificationMode="engine")
        with patch.object(v.subprocess,"run",return_value=subprocess.CompletedProcess([],0,json.dumps(verified).encode(),b"")) as child:
            r=v.query_context(root,"explicit-cache.json","R25.21",15,verify_cache=True)
            self.assertIn("--verify-cache",child.call_args.args[0])
            self.assertEqual(r["resolution"],"resolved")
            self.assertEqual(r["indexedAtSha"],"a"*40)
        for wrong in (dict(verified,indexedAtSha="b"*40), dict(verified,verifiedRepoSha="b"*40),
                      dict(verified,records=[]),dict(verified,task={"id":"R33","exactRecords":1})):
            with patch.object(v.subprocess,"run",return_value=subprocess.CompletedProcess([],0,json.dumps(wrong).encode(),b"")):
                self.assertEqual(v.query_context(root,"explicit-cache.json","R25.21",15,verify_cache=True)["resolution"],"blocked")
        with patch.object(v.subprocess,"run",return_value=subprocess.CompletedProcess([],0,json.dumps(verified).encode(),b"")):
            self.assertEqual(v.query_context(root,"explicit-cache.json","R25.21",15)["resolution"],"blocked")
        # Opt-in cannot make an absent index executable.
        self.assertEqual(v.query_context(root,None,"R25.21",15,verify_cache=True)["resolution"],"blocked")
        bad=dict(fake,repoSha="0"*40)
        with patch.object(v.subprocess,"run",return_value=subprocess.CompletedProcess([],0,json.dumps(bad).encode(),b"")):
            self.assertEqual(v.query_context(root,"explicit-cache.json","R25.21",15)["resolution"],"blocked")



class GapReuseTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        import reference_catalog as refs
        import sys
        sys.path.insert(0,str(refs.MCP.parent/"routes"))
        import context_pack as cp
        cls.cp=cp;cls.ref=refs;cls.tmp=tempfile.TemporaryDirectory();cls.repo=r=Path(cls.tmp.name)
        for path in [*cp.TODOS,*cp.ACCEPT_SOURCES]:
            (r/path).parent.mkdir(parents=True,exist_ok=True);(r/path).write_text("# Fixture\n",encoding="utf-8")
        (r/"docs/DEVTOOLS_TODO.md").write_text("| ID | P | Task | Status |\n|--|--|--|--|\n| DEV-SCENARIO-03 | P0 | scenario gaps | IN PROGRESS |\n| DEV-TEST-STAND-02 | P0 | reviewed backend | IN PROGRESS |\n",encoding="utf-8")
        ids=("A1000","A1001","A1002","A1003","A1004")
        (r/cp.ACCEPT_INDEX).write_text("\n".join(f'- <a id="s01-accept-{i.lower()}"></a>[\u2116{i}](S1_ACCEPT_A1000.md#s01-accept-{i.lower()})' for i in ids)+"\n",encoding="utf-8")
        def assertion(i):
            literal=f'<a id="s01-accept-{i.lower()}"></a>\n- [{"x" if i=="A1003" else " "}] **\u2116{i} - CODE READY** exact assertion {i}'
            return literal+(" detail"*130 if i=="A1002" else " long continuation"*130 if i=="A1004" else "")
        (r/cp.ACCEPT_DOCS[2]).write_text("\n".join(assertion(i) for i in ids)+"\n",encoding="utf-8")
        for path,text in {
            "src/GmcSmeta.App/Entry.cs":"private void Handler()\n",
            "tests/GmcSmeta.App.Checks/Test.cs":"internal static int Run(string manifest)\nprivate void AssertSecond()\n",
            "tests/GmcSmeta.App.Checks/Program.cs":'if (args is ["--verify-example",var manifest]) return Example.Run(manifest);\n'}.items():
            (r/path).parent.mkdir(parents=True,exist_ok=True);(r/path).write_text(text,encoding="utf-8")
        def git(*args):return subprocess.check_output(["git","-C",str(r),*args],stderr=subprocess.DEVNULL).decode().strip()
        cls.git=staticmethod(git);git("init","-q");git("add","docs","src","tests");git("-c","user.name=fixture","-c","user.email=fixture@localhost","-c","commit.gpgsign=false","commit","-qm","gap fixture")
        cls.sha=git("rev-parse","HEAD")
        root=refs.Pinned(r);cls.criteria={i:refs.criterion_pointer(root,i,cp.todo_card(r,i)) for i in ids}
        cls.row={"variantId":"A1000.opening","aliases":["A1000"],"contextId":"A1000","feature":"Fixture only",
                 "fixturePolicy":"fresh-approved-isolated-native-fixture","backendReviewRequired":True,
                 "taskReference":{"path":cp.ACCEPT_DOCS[2],"locator":'<a id="s01-accept-a1000"></a>'},
                 "entryReferences":[{"path":"src/GmcSmeta.App/Entry.cs","signature":"private void Handler()"}],
                 "testReference":{"path":"tests/GmcSmeta.App.Checks/Test.cs","signature":"internal static int Run(string manifest)"},
                 "runner":{"path":"tests/GmcSmeta.App.Checks/Program.cs","signature":'if (args is ["--verify-example",var manifest]) return Example.Run(manifest);',"flag":"--verify-example"},
                 "historicalReference":{"commit":cls.sha,"path":cp.ACCEPT_DOCS[2],"anchor":'<a id="s01-accept-a1000"></a>',"kind":"residual-record"}}
        cls.second=dict(cls.row,variantId="A1001.second",aliases=["A1001"],contextId="A1001",taskReference={"path":cp.ACCEPT_DOCS[2],"locator":'<a id="s01-accept-a1001"></a>'},
                        acceptanceAssertions=[{"taskId":"A1001","criterionSha256":cls.criteria["A1001"]["criterionSha256"],"assertionReference":{"path":"tests/GmcSmeta.App.Checks/Test.cs","signature":"private void AssertSecond()"}}]);del cls.second["backendReviewRequired"]
        cls.catalog=refs.validate_catalog({"schemaVersion":1,"scenarios":[cls.row,cls.second]})

    @classmethod
    def tearDownClass(cls):cls.tmp.cleanup()

    def route(self,task,catalog=None):
        with patch.object(self.ref,"load_catalog",return_value=catalog or self.catalog):
            return self.ref.lookup_references(self.repo,task)["scenarioReferences"]

    def test_exact_unknown_gap_mcp_cli_and_card_parity(self):
        task="A1002";refs=self.route(task);gap=refs["gapCard"]
        self.assertEqual(gap["gapKind"],"SCENARIO_MAPPING_MISSING")
        self.assertEqual(gap["criterion"],self.criteria[task])
        self.assertGreater(len(gap["criterion"]["requiredAssertion"]),650)
        self.assertTrue(self.cp.todo_card(self.repo,task)["records"][0]["criterion"]["partial"])
        self.assertNotIn("requiresFullCriterionReview",gap["criterion"])
        self.assertEqual(gap["forgeTask"]["registration"],"EXISTING_CANONICAL_TODO")
        self.assertEqual(gap["forgeTask"]["id"],"DEV-SCENARIO-03")
        self.assertFalse(gap["executionAllowed"] or gap["autoClose"] or gap["currentPass"])
        self.assertEqual(gap["runs"],0)
        plan=v._plan(self.repo,None,task,8,self.catalog)
        self.assertEqual(plan["planStatus"],"UNKNOWN_SCENARIO")
        self.assertEqual(plan["gapCard"],gap)
        module=self.cp.installed_reference_catalog()
        with patch.object(module,"load_catalog",return_value=self.catalog):
            self.assertEqual(self.cp.todo_card(self.repo,task,scenarios=True)["scenarioReferences"],refs)
        for absent in ("A9999","A1003"):
            self.assertNotIn("gapCard",self.route(absent))

    def test_full_literal_tamper_and_bounded_continuation(self):
        import copy
        root=self.ref.Pinned(self.repo); card=self.cp.todo_card(self.repo,"A1002")
        self.assertIsNotNone(self.ref.criterion_pointer(root,"A1002",card))
        for field in ("prefix","digest","anchor","line","checkbox","checklistCount"):
            bad=copy.deepcopy(card);rec=bad["records"][0];loc=rec["acceptanceLocator"]
            if field=="prefix":rec["criterion"]["text"]="different prefix"
            elif field=="digest":loc["criterionBlockSha256"]="0"*64
            elif field=="anchor":loc["anchor"]="s01-accept-a1001"
            elif field=="line":rec["line"]+=1
            elif field=="checkbox":rec["checkbox"]="checked"
            else:loc["checklistCount"]+=1
            self.assertIsNone(self.ref.criterion_pointer(root,"A1002",bad),field)
        big=self.route("A1004");c=big["gapCard"]["criterion"]
        self.assertEqual(big["gapStatus"],"EXACT_GAP_REQUIRES_FULL_CRITERION_REVIEW")
        self.assertEqual(len(c["requiredAssertion"]),2000)
        self.assertTrue(c["requiresFullCriterionReview"])
        self.assertGreater(c["criterionContinuation"]["literalChars"],2000)
        self.assertEqual(c["criterionContinuation"]["criterionSha256"],c["criterionSha256"])
        self.assertFalse(big["gapCard"]["executionAllowed"] or big["gapCard"]["currentPass"])

    def test_backend_same_gap_key_and_designated_fixture_no_replay(self):
        r=self.route("A1000");gap=r["gapCard"]
        self.assertEqual(gap["gapKind"],"BACKEND_REVIEW_REQUIRED")
        self.assertEqual(gap["backendTask"]["id"],"DEV-TEST-STAND-02")
        self.assertIn("wait for live claim",gap["backendTask"]["coordination"])
        self.assertIn("sole coordinator-designated existing QA DB (Test_Home",gap["fixtureRequirement"])
        self.assertIn("native Jbase/CT",gap["fixtureRequirement"])
        self.assertIn("Legacy fresh-J0-only runners stay BLOCKED",gap["fixtureRequirement"])
        self.assertIn("never create, restore, reset to J0, or replay",gap["fixtureRequirement"])
        self.assertEqual(r["fixturePolicy"],"fresh-approved-isolated-native-fixture")
        self.assertEqual(r["fixturePolicyBoundary"],gap["fixtureRequirement"])
        cli=v._plan(self.repo,None,"A1000",8,self.catalog)
        self.assertEqual(cli["fixturePolicyBoundary"],gap["fixtureRequirement"])
        self.assertEqual(cli["fixturePolicy"],r["fixturePolicy"])
        self.assertIn("native Jbase/CT"," ".join(cli["executionPrerequisites"]))
        self.assertNotIn("authorization for a fresh isolated fixture"," ".join(cli["executionPrerequisites"]))
        self.assertFalse(cli["executionAllowed"] or cli["currentPass"])
        unknown=self.ref.enrich_refs(self.ref.Pinned(self.repo),self.catalog,"A1000","A1000",{"status":"UNKNOWN_SCENARIO"},self.cp.todo_card(self.repo,"A1000"))
        self.assertEqual(unknown["gapCard"]["gapKey"],gap["gapKey"])
        # Unrelated pin changes do not alter this criterion-bound identity.
        from types import SimpleNamespace
        other=self.ref.scenario_gap(SimpleNamespace(sha="a"*40,blob=lambda *args:()),"A1000",self.criteria["A1000"],r)
        self.assertEqual(other["gapKey"],gap["gapKey"])
        changed=dict(self.criteria["A1000"],criterionSha256="0"*64)
        self.assertNotEqual(self.ref.scenario_gap(SimpleNamespace(sha="a"*40,blob=lambda *args:()),"A1000",changed,r)["gapKey"],gap["gapKey"])

    def test_same_script_distinct_assertions_and_group_is_not_acceptance(self):
        left=self.route("A1000")["reusePlan"];right=self.route("A1001")["reusePlan"]
        self.assertEqual(left["scriptRouteKey"],right["scriptRouteKey"])
        self.assertNotEqual(left["variantRouteKey"],right["variantRouteKey"])
        self.assertEqual(left["candidateCount"],2)
        self.assertNotEqual(left["currentTask"]["criterionSha256"],right["currentTask"]["criterionSha256"])
        self.assertEqual(right["assertionMappingStatus"],"EXACT_DECLARED_ASSERTION_POINTER")
        self.assertEqual(right["declaredAssertionReference"]["line"],2)
        self.assertRegex(right["sourceWitnessSha256"],r"^[0-9a-f]{64}$")
        self.assertFalse(right["evidenceReuseAllowed"] or right["groupedRunAllowed"] or right["currentPass"])
        module=self.cp.installed_reference_catalog()
        with patch.object(module,"load_catalog",return_value=self.catalog):
            batch=self.cp.todo_cards(self.repo,["A1000","A1001"],scenarios=True)
        group,=batch["scenarioReuseGroups"]
        self.assertEqual([x["taskId"] for x in group["tasks"]],["A1000","A1001"])
        self.assertFalse(group["groupedRunAllowed"] or group["evidenceReuseAllowed"] or group["currentPass"])

    def test_stale_assertion_and_dirty_card_fail_closed(self):
        mapping=dict(self.second["acceptanceAssertions"][0],criterionSha256="0"*64)
        stale=dict(self.second,acceptanceAssertions=[mapping]);catalog=self.ref.validate_catalog({"schemaVersion":1,"scenarios":[self.row,stale]})
        r=self.route("A1001",catalog)
        self.assertEqual(r["executionStatus"],self.ref.ASSERTION_REVIEW_BLOCKED)
        self.assertEqual(r["gapCard"]["gapKind"],"ASSERTION_MAPPING_REVIEW_REQUIRED")
        self.assertFalse(r["reusePlan"]["evidenceReuseAllowed"])
        with patch.object(v,"query_context",return_value={"resolution":"resolved","records":[{}]}):
            plan=v._plan(self.repo,"existing","A1001",8,catalog)
        self.assertEqual(plan["planStatus"],self.ref.ASSERTION_REVIEW_BLOCKED)
        card=self.cp.todo_card(self.repo,"A1002");card["dirtyDocs"]=[card["records"][0]["file"]]
        refs=self.ref.enrich_refs(self.ref.Pinned(self.repo),self.catalog,"A1002","A1002",{"status":"UNKNOWN_SCENARIO"},card)
        self.assertNotIn("gapCard",refs)

    def test_planned_case_scaffolds_share_route_but_never_assert_or_run(self):
        def mapped(task,case_id):
            return {"taskId":task,"criterionSha256":self.criteria[task]["criterionSha256"],
                    "caseIds":[case_id],"caseReference":{"path":"tests/GmcSmeta.App.Checks/Test.cs","signature":"private void AssertSecond()"},
                    "residuals":["reviewed native admission and independent per-ID run"]}
        row=dict(self.row,aliases=[],fixturePolicy="managed-existing-native-owner-one-attempt",
                 plannedCases=[mapped("A1000","case-a"),mapped("A1001","case_b")])
        catalog=self.ref.validate_catalog({"schemaVersion":1,"scenarios":[row]})
        left,right=(self.route(i,catalog) for i in ("A1000","A1001"))
        for refs,task,case_id in ((left,"A1000","case-a"),(right,"A1001","case_b")):
            plan=refs["reusePlan"]; cases=plan["plannedCases"]
            self.assertEqual(refs["executionStatus"],self.ref.BACKEND_REVIEW_BLOCKED)
            self.assertEqual(plan["currentTask"]["taskId"],task)
            self.assertEqual(plan["assertionMappingStatus"],"NO_EXPLICIT_ASSERTION_MAPPING")
            self.assertEqual(cases["status"],"EXACT_DECLARED_CASE_POINTER_ONLY")
            self.assertEqual(cases["caseIds"],[case_id])
            self.assertEqual(cases["nativeRuns"],0)
            self.assertFalse(cases["executionAllowed"] or cases["currentPass"] or plan["groupedRunAllowed"] or plan["evidenceReuseAllowed"])
            self.assertEqual(refs["gapCard"]["gapKind"],"BACKEND_REVIEW_REQUIRED")
            self.assertEqual(v._plan(self.repo,None,task,8,catalog)["reusePlan"]["plannedCases"],cases)
        self.assertEqual(left["reusePlan"]["scriptRouteKey"],right["reusePlan"]["scriptRouteKey"])
        self.assertEqual(left["reusePlan"]["candidateVariants"][0]["candidateAcceptanceIds"],["A1000","A1001"])
        unknown=self.ref.enrich_refs(self.ref.Pinned(self.repo),catalog,"A1001","A1001",{"status":"UNKNOWN_SCENARIO"},self.cp.todo_card(self.repo,"A1001"))
        self.assertEqual(unknown["gapCard"]["gapKey"],right["gapCard"]["gapKey"])
        stale=dict(row,plannedCases=[dict(mapped("A1001","case_b"),criterionSha256="0"*64)])
        refs=self.route("A1001",self.ref.validate_catalog({"schemaVersion":1,"scenarios":[stale]}))
        self.assertEqual(refs["reusePlan"]["plannedCases"]["status"],"STALE_OR_UNVERIFIED_CASE_MAPPING")
        self.assertFalse(refs["currentPass"] or refs["executionAllowed"])
        bad_pointer=dict(mapped("A1001","case_b"),caseReference={"path":"tests/GmcSmeta.App.Checks/Test.cs","signature":"private void Missing()"})
        refs=self.route("A1001",self.ref.validate_catalog({"schemaVersion":1,"scenarios":[dict(row,plannedCases=[bad_pointer])]}))
        self.assertEqual(refs["status"],"BLOCKED_SOURCE_REFERENCE")
        self.assertEqual(refs["reusePlan"]["plannedCases"]["status"],"STALE_OR_UNVERIFIED_CASE_MAPPING")
        for bad in (dict(row,backendReviewRequired=False),dict(row,fixturePolicy="fresh-approved-isolated-native-fixture"),
                    dict(row,plannedCases=[mapped("A1000","case-a"),mapped("A1000","case-b")]),
                    dict(row,plannedCases=[mapped("A1000","case-a"),mapped("A1001","case-a")]),
                    dict(row,plannedCases=[dict(mapped("A1000","case-a"),residuals=[]) ])):
            with self.assertRaises(ValueError):self.ref.validate_catalog({"schemaVersion":1,"scenarios":[bad]})

    def test_installed_managed_catalog_exact_case_counts_remain_deny_only(self):
        catalog=self.ref.load_catalog()
        expected={"804":3,"828":2,"834":3,"852":9,"589":1,"634":1}
        for task,count in expected.items():
            row,=self.ref.select(catalog,task)
            mapping,=[x for x in row["plannedCases"] if x["taskId"]==task]
            self.assertEqual(len(mapping["caseIds"]),count)
            self.assertIs(row["backendReviewRequired"],True)
            self.assertNotIn("acceptanceAssertions",row)
        self.assertEqual(self.ref.select(catalog,"559"),[])
        self.assertEqual(self.ref.select(catalog,"583"),[])
        self.assertNotIn("plannedCases",self.ref.select(catalog,"R25.21.ordinary2")[0])

    def test_duplicate_script_definition_visible_no_runner_selection(self):
        duplicate=dict(self.row,variantId="A1000.duplicate")
        catalog=self.ref.validate_catalog({"schemaVersion":1,"scenarios":[self.row,duplicate]})
        self.assertEqual(self.route("A1000",catalog)["status"],"AMBIGUOUS_VARIANT")
        plan=self.route(self.row["variantId"],catalog)["reusePlan"]
        self.assertEqual(plan["duplicateDefinitionCount"],1)
        self.assertFalse(plan["groupedRunAllowed"] or plan["evidenceReuseAllowed"])


class JournaledSupplierPinTests(unittest.TestCase):
    def test_r25_catalog_pins_journaled_supplier_dispatch_not_apply_guard(self):
        from reference_catalog import load_catalog, select, Pinned
        rows=select(load_catalog(),"R25.21.ordinary2")
        self.assertEqual(len(rows),1)
        path="src/GmcSmeta.Core/Db/SqlMaterialSupplierCreateCommand.cs"
        writer=[x for x in rows[0]["entryReferences"] if x["path"]==path]
        guard="public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>"
        journal="internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)"
        self.assertEqual(writer,[{"path":path,"signature":journal}])
        with tempfile.TemporaryDirectory(prefix="forge-r25-pin-") as name:
            root=Path(name)
            file=root/path
            file.parent.mkdir(parents=True)
            file.write_text(guard+"\n    throw new InvalidOperationException();\n"+journal+"\n",encoding="utf-8")
            def git(*args):
                return subprocess.check_output(["git","-C",str(root),*args],stderr=subprocess.DEVNULL).decode().strip()
            git("init","-q")
            git("add","src")
            git("-c","user.name=fixture","-c","user.email=fixture@localhost","-c","commit.gpgsign=false",
                "commit","-qm","journaled pin fixture")
            pinned=Pinned(root).locate(writer[0],"signature",True)
            self.assertEqual((pinned["resolution"],pinned["line"]),("resolved",3))
            self.assertNotEqual(pinned["signature"],guard)



class CanonicalDispatchPinTests(unittest.TestCase):
    @staticmethod
    def entries(alias):
        from reference_catalog import load_catalog, select
        row,=select(load_catalog(),alias)
        return [(x["path"],x["signature"]) for x in row["entryReferences"]]

    def test_native_receipt_supplier_shipment_pins_avoid_metadata_and_legacy_guards(self):
        writer="internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)"
        receipt=("src/GmcSmeta.Core/Db/SqlServerProcurement.FirstReceiptWrite.cs",writer)
        next_pins=self.entries("A2063")
        self.assertEqual(next_pins[1:],[
            ("src/GmcSmeta.Core/Db/SqlServerProcurement.NextReceipt.cs",
             "internal static Task<OwnedFirstReceipt> PrepareNextReceiptAsync(string cs,string nonce,ScopedBuySnapshot displayed,"),receipt])
        supplier=[x for x in self.entries("A2065") if x[0]=="src/GmcSmeta.Core/Db/SqlSupplierDirectoryCreateCommand.cs"]
        self.assertEqual(supplier,[("src/GmcSmeta.Core/Db/SqlSupplierDirectoryCreateCommand.cs",writer)])
        for alias,handler in (("A2062","StockRows_Click"),("A2075","AddRows_Click")):
            with self.subTest(alias=alias):
                self.assertEqual(self.entries(alias)[:3],[
                    ("src/GmcSmeta.App/ShipmentsPane.xaml.cs",f"private async void {handler}(object sender, RoutedEventArgs e)"),
                    ("src/GmcSmeta.App/ShipmentsPane.ScopedWrites.cs","private async Task AddScopedDraftRowsAsync(bool onlyStock = false)"),
                    ("src/GmcSmeta.Core/Db/SqlServerShipments.OwnedAddRows.cs",writer)])
                self.assertFalse(any("AddVisibleRows" in sig or "SqlWriteReceipt Apply(" in sig for _,sig in self.entries(alias)))

    def test_third_receipt_uses_real_menu_offer_and_keeps_stale_peer_wrapper(self):
        path="src/GmcSmeta.Core/Db/SqlServerProcurement.NextReceipt.Continuation.cs"
        capture=(path,"internal static Task<ThirdReceiptOffer> CaptureThirdReceiptOfferAsync(string cs,string nonce,ScopedBuySnapshot displayed,")
        create=(path,"internal OwnedFirstReceipt CreateCommand(string nonce,ScopedBuySnapshot displayed,SqlWriteFeedCursor cursor,")
        peer=(path,"internal static Task<OwnedFirstReceipt> PrepareThirdReceiptAsync(string cs,string nonce,ScopedBuySnapshot displayed,")
        guard=("src/GmcSmeta.Core/Db/SqlServerProcurement.NextReceipt.cs",
               "private void RequireReceiptStock(SqlConnection conn,SqlTransaction tx,IndependentMovementLedgerRow? own)")
        writer=("src/GmcSmeta.Core/Db/SqlServerProcurement.FirstReceiptWrite.cs",
                "internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)")
        self.assertEqual(self.entries("A2077")[1:],[capture,create,writer,guard])
        self.assertEqual(self.entries("A2083")[1:],[capture,create,peer,guard])
        # Refusal variants still pin their actual proof checks, rather than a
        # writer which the refused action must not enter.
        self.assertEqual(self.entries("A2068")[-1],guard)
        self.assertTrue(self.entries("A2067")[-1][1].startswith("internal static RetainedFirstArrival ResolvePriorArrival("))


if __name__=="__main__":
    unittest.main()
