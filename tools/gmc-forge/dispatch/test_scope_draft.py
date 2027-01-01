from contextlib import contextmanager
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import plan
import scope_draft as d
from test_plan import task_card, HEAD

SID="Demo:M:Demo.A.Run(System.Int32)"
ALT="Demo:M:Demo.A.Run(System.String)"
READ="Demo:M:Demo.B.Use"

class Store:
    verify_cache=True
    def __init__(self,root):
        self.repo=root;self.by_id={SID:[{"id":SID,"name":"Run","file":"src/A.cs"}],READ:[{"id":READ,"name":"Use","file":"src/B.cs"}]}
        self.impacts={"rows":[{"file":"src/B.cs"},{"file":"src/C.cs"}],"total":2,"indexed":True,"scope":"direct","truncated":False}
        self.history=[];self.head=HEAD
    def verify_workspace(self,value):
        if value!=str(self.repo): raise ValueError("bad workspace")
    @contextmanager
    def batch_snapshot(self,check):
        self.history.append("pre");yield;self.history.append("post")
    def provenance_result(self): return {"verifiedRepoSha":self.head,"indexedAtSha":self.head}
    def exact_symbols_in_file(self,path,*,name=None,symbol=None):
        return sorted(sid for sid,ds in self.by_id.items() if any(d["file"]==path and
                    (sid==symbol if symbol is not None else d["name"]==name) for d in ds))
    def query(self,name,args,check=lambda:None):
        if name=="status":return {"repoSha":self.head}
        if name=="definition":return {"rows":self.by_id.get(args["symbol"],[]),"truncated":False}
        if name=="impact":return self.impacts
        raise AssertionError(name)

class DraftTests(unittest.TestCase):
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory();self.addCleanup(self.temp.cleanup);self.root=Path(self.temp.name).resolve();self.store=Store(self.root)
        (self.root/"src").mkdir()
        for path in ["A.cs","B.cs","C.cs"]+[f"R{i}.cs" for i in range(50)]: (self.root/"src"/path).touch()
        self.args=dict(workspace=str(self.root),repo_sha=HEAD,id="BUG-1",domain="functional",priority="P1",owner="pc1",
                       writePaths=["src/A.cs"],readPaths=["src/B.cs"],writeMechanisms=["run"],readMechanisms=[],dependencies=[],
                       writeSelectors=[{"path":"src/A.cs","name":"Run"}],readSelectors=[{"path":"src/B.cs","symbol":READ}])
    def run_draft(self,card_changes=None,**kw):
        def reader(root,head,rows):
            self.assertEqual(root,self.root);self.assertEqual(head,HEAD)
            row=rows[0];return {row["id"]:task_card(row,**(card_changes or {}))}
        with patch.object(plan,"git",return_value=HEAD):return d.draft(self.store,self.args,card_reader=reader,**kw)
    def managed_card(self):
        id=self.args["id"]
        return {"task":{"id":id,"exactRecords":1,"acceptanceVerified":False,"reportedStatus":"CODE READY",
                        "reportedPriority":"P1","checkboxStates":["unchecked"]},
                "records":[{"file":"docs/S1_ACCEPT_662.md","line":10,"kind":"exact acceptance checklist ID",
                            "criterion":{"text":"actual managed read-only opening"},"checkbox":"unchecked",
                            "acceptanceLocator":{"id":id,"indexFile":"docs/S1_ACCEPTANCE.md","anchor":"s01-accept-"+id.lower(),
                                "indexLine":1,"anchorLine":9,"lastLine":11,"checklistCount":1,"criterionBlockSha256":"a"*64}}]}

    def test_managed_read_only_draft_resolves_exact_read_and_never_grants(self):
        self.args.update(id="974",domain="acceptance",writePaths=[],writeMechanisms=[],writeSelectors=[],
                         readPaths=["src/B.cs"],readMechanisms=["managed-test-home-native-runtime","qa-testhome-193-doc13"])
        result=self.run_draft(self.managed_card())
        self.assertEqual(result["status"],"DRAFT_ONLY")
        cand=result["candidate"]
        self.assertEqual((cand["writePaths"],cand["writeSymbols"],cand["writeMechanisms"]),([],[],[]))
        self.assertEqual(cand["readSymbols"],[READ]);self.assertEqual(result["suggestedReadPaths"],[])
        self.assertFalse(cand["scopeConfirmed"]);self.assertEqual(cand["authorization"],"required")
        self.assertEqual(result["dispatchCount"],0)
        self.assertEqual(plan.scope(self.root,dict(cand,scopeConfirmed=True,authorization="confirmed"))["readSymbols"],[READ])
        self.args["readSelectors"]=[]
        self.assertEqual(self.run_draft(self.managed_card())["status"],"HOLD")
        self.args["readSelectors"]=[{"path":"src/B.cs","symbol":READ}]
        self.args["writeSelectors"]=[{"path":"src/B.cs","symbol":READ}]
        self.assertEqual(self.run_draft(self.managed_card())["status"],"HOLD")
        self.args["writeSelectors"]=[];self.args["domain"]="functional"
        self.assertEqual(self.run_draft(self.managed_card())["status"],"HOLD")

    def test_evidence_only_draft_allows_exact_native_write_keys_but_never_shared_doc_lock(self):
        self.args.update(id="974",domain="acceptance",writePaths=[],writeMechanisms=["qa-testhome-193-doc13"],writeSelectors=[],
                         readPaths=["src/B.cs"],readMechanisms=[plan.EVIDENCE_ONLY])
        result=self.run_draft(self.managed_card())
        self.assertEqual(result["status"],"DRAFT_ONLY",result)
        self.assertFalse(result["candidate"]["scopeConfirmed"])
        self.args["readPaths"].append("docs/S1_ACCEPTANCE.md")
        self.assertEqual(self.run_draft(self.managed_card())["reason"],"ACCEPTANCE_EVIDENCE_SCOPE_REQUIRED")

    def test_managed_read_only_schema_exposes_zero_write_paths_on_all_entries(self):
        from server import tool_spec
        draft=tool_spec("scope_draft")["inputSchema"]["properties"]
        plan_schema=tool_spec("claims_plan")["inputSchema"]["properties"]["candidates"]["items"]["properties"]
        acquire=tool_spec("claims_acquire")["inputSchema"]["properties"]["candidate"]["properties"]
        self.assertEqual([x["writePaths"]["minItems"] for x in (draft,plan_schema,acquire)],[0,0,0])

    def test_exact_draft_adds_only_missing_reads_and_not_authority(self):
        result=self.run_draft();self.assertEqual(result["status"],"DRAFT_ONLY");self.assertEqual(result["suggestedReadPaths"],["src/C.cs"])
        cand=result["candidate"];self.assertFalse(cand["scopeConfirmed"]);self.assertEqual(cand["authorization"],"required");self.assertFalse(cand["continuationConfirmed"])
        self.assertEqual(cand["readPaths"],["src/B.cs","src/C.cs"]);self.assertEqual(cand["writeSymbols"],[SID]);self.assertEqual(cand["readSymbols"],[READ]);self.assertEqual(result["dispatchCount"],0)
        self.assertEqual(self.store.history,["pre","post"])
        with self.assertRaisesRegex(plan.Refusal,"UNCONFIRMED_SCOPE"): plan.scope(self.root,cand)
    def test_ambiguity_exact_case_and_path_only(self):
        self.store.by_id[ALT]=[{"id":ALT,"name":"Run","file":"src/A.cs"}]
        res=self.run_draft();self.assertEqual(res["reason"],"AMBIGUOUS_EXACT_FILE_SYMBOL");self.assertEqual(res["matchCount"],2);self.assertNotIn("candidate",res)
        self.args["writeSelectors"]=[{"path":"src/A.cs","symbol":SID}];self.assertEqual(self.run_draft()["status"],"DRAFT_ONLY")
        self.args["writeSelectors"]=[{"path":"src/A.cs","name":"run"}];self.assertEqual(self.run_draft()["reason"],"SYMBOL_NOT_FOUND_IN_EXACT_FILE")
        self.args["writeSelectors"]=[{"path":"src/B.cs","symbol":SID}];self.assertEqual(self.run_draft()["reason"],"SELECTOR_OUTSIDE_DECLARED_SCOPE")
    def test_incomplete_impact_or_bounds_never_partial(self):
        initial=self.store.impacts
        for bad in (dict(initial,truncated=True),dict(initial,total=3),dict(initial,indexed=False),dict(initial,rows=[{"file":"src/B.cs"}]*2)):
            self.store.impacts=bad;result=self.run_draft();self.assertEqual(result["reason"],"DIRECT_IMPACT_INCOMPLETE_OR_UNAVAILABLE");self.assertNotIn("candidate",result)
        self.store.impacts=dict(initial,total=50,rows=[{"file":f"src/R{i}.cs"} for i in range(50)])
        self.assertEqual(self.run_draft()["reason"],"DIRECT_IMPACT_SCOPE_BOUND")
        self.store.impacts=initial;self.assertEqual(self.run_draft(result_limit=100)["reason"],"DRAFT_OUTPUT_BOUND")
        self.args["readPaths"].append("src/Missing.cs");self.assertEqual(self.run_draft()["reason"],"DECLARED_READ_FILE_NOT_FOUND");self.args["readPaths"].pop()
        (self.root/"src/C.cs").unlink();self.assertEqual(self.run_draft()["reason"],"DIRECT_READ_FILE_NOT_FOUND")
    def test_large_draft_requires_explicit_request_but_never_confirms(self):
        sources=[f"src/W{i:02}.cs" for i in range(12)];new="src/New.cs";tests=[f"tests/T{i}.cs" for i in range(8)]
        for f in sources+tests:
            path=self.root/f;path.parent.mkdir(parents=True,exist_ok=True);path.touch()
        selectors=[]
        for i,file in enumerate(sources):
            sid=f"Demo:M:Demo.W{i}.Run";self.store.by_id[sid]=[{"id":sid,"name":"Run","file":file}]
            selectors.append({"path":file,"name":"Run"})
        self.args.update(writePaths=sources+[new]+tests,writeSelectors=selectors)
        self.assertEqual(self.run_draft()["reason"],"LARGE_WRITE_SCOPE_CONFIRMATION_REQUIRED")
        self.args["largeWriteScopeRequested"]=True
        result=self.run_draft();self.assertEqual(result["status"],"DRAFT_ONLY");cand=result["candidate"]
        self.assertEqual(len(cand["writePaths"]),21);self.assertEqual(len(cand["writeSymbols"]),12)
        self.assertFalse(cand["scopeConfirmed"]);self.assertFalse(cand["largeWriteScopeConfirmed"]);self.assertEqual(cand["authorization"],"required")
        self.assertEqual(result["evidence"]["prospectiveWritePaths"],[new]);self.assertEqual(result["suggestedReadPaths"],["src/C.cs"])
        self.args["writeSelectors"]=selectors[:-1]
        denied=self.run_draft();self.assertEqual(denied["reason"],"LARGE_WRITE_FILE_WITHOUT_SYMBOL_EVIDENCE")
        self.assertEqual(denied["missingWritePaths"],[sources[-1]]);self.assertNotIn("candidate",denied)

    def wide_read_fixture(self):
        # Shape from the verified external PERF-068.01 reproduction, synthetic
        # files/IDs here: 21 W, 38 explicit R, 25 write symbols, 50 distinct
        # incoming files = 9 W + 4 existing R + 37 new R. No product data.
        sources=[f"src/W{i:02}.cs" for i in range(13)]
        writes=sources+[f"tests/T{i:02}.cs" for i in range(8)]
        reads=[f"src/OriginalR{i:02}.cs" for i in range(38)]
        added=[f"src/Consumer{i:02}.cs" for i in range(37)]
        for file in writes+reads+added:
            path=self.root/file;path.parent.mkdir(parents=True,exist_ok=True);path.touch()
        direct=writes[:9]+reads[:4]+added
        selectors=[];impacts={}
        for i in range(25):
            file=sources[i%len(sources)];sid=f"Demo:M:Demo.W{i}.Run"
            self.store.by_id[sid]=[{"id":sid,"name":"Run","file":file}]
            selectors.append({"path":file,"symbol":sid})
            files=(direct[:33],direct[28:39],direct[42:],direct[37:44])[i%4]
            impacts[sid]={"rows":[{"file":f} for f in files],"total":len(files),
                          "indexed":True,"scope":"direct","truncated":False}
        query=self.store.query
        self.store.query=lambda name,args,check=lambda:None: impacts[args["symbol"]] if name=="impact" else query(name,args,check)
        self.args.update(writePaths=writes,readPaths=reads,writeSelectors=selectors,readSelectors=[],
                         largeWriteScopeRequested=True)
        return reads,added,impacts

    def test_wide_read_complete_distinct_r75_draft_is_never_authority(self):
        reads,added,impacts=self.wide_read_fixture()
        expected=dict(declaredReadPathCount=38,addedReadPathCount=37,requiredReadPathCount=75,knownDirectConsumerFiles=50)
        denied=self.run_draft()
        self.assertEqual(denied["reason"],"DIRECT_IMPACT_SCOPE_BOUND")
        self.assertEqual({k:denied[k] for k in expected},expected)
        self.assertEqual(denied["readPathBound"],50);self.assertNotIn("candidate",denied)
        self.args["largeReadScopeRequested"]=True
        result=self.run_draft();self.assertEqual(result["status"],"DRAFT_ONLY")
        cand=result["candidate"]
        self.assertEqual(cand["readPaths"],reads+sorted(added,key=str.casefold))
        self.assertEqual(result["suggestedReadPaths"],sorted(added,key=str.casefold))
        self.assertEqual(len(cand["writePaths"]),21);self.assertEqual(len(cand["writeSymbols"]),25)
        self.assertEqual({k:result["evidence"][k] for k in expected},expected)
        self.assertEqual(result["evidence"]["readPathBound"],96)
        self.assertFalse(cand["scopeConfirmed"]);self.assertFalse(cand["largeWriteScopeConfirmed"])
        self.assertFalse(cand["largeReadScopeConfirmed"]);self.assertFalse(cand["continuationConfirmed"])
        self.assertEqual(cand["authorization"],"required");self.assertEqual(result["dispatchCount"],0)
        self.assertNotIn("candidate",self.run_draft(result_limit=100))
        # The same complete explicit list may be reviewed without additions;
        # request is still mandatory and the candidate confirmation stays false.
        self.args["readPaths"]=cand["readPaths"]
        full=self.run_draft();self.assertEqual(full["candidate"]["readPaths"],cand["readPaths"])
        self.assertFalse(full["candidate"]["largeReadScopeConfirmed"]);self.assertEqual(full["suggestedReadPaths"],[])
        self.args.pop("largeReadScopeRequested")
        denied=self.run_draft();self.assertEqual(denied["reason"],"LARGE_READ_SCOPE_REQUEST_REQUIRED")
        self.assertEqual(denied["declaredReadPathCount"],75);self.assertNotIn("candidate",denied)
        self.args["largeReadScopeRequested"]=True
        next(iter(impacts.values()))["truncated"]=True
        denied=self.run_draft();self.assertEqual(denied["reason"],"DIRECT_IMPACT_INCOMPLETE_OR_UNAVAILABLE")
        self.assertNotIn("candidate",denied)

    def test_wide_read_96_bound_and_flag_only_when_required(self):
        reads,added,_=self.wide_read_fixture()
        self.args["largeReadScopeRequested"]=True
        more=[f"src/AdditionalR{i:02}.cs" for i in range(22)]
        for f in more:(self.root/f).touch()
        self.args["readPaths"]=reads+more[:-1]
        result=self.run_draft();self.assertEqual(result["status"],"DRAFT_ONLY")
        self.assertEqual(len(result["candidate"]["readPaths"]),96)
        self.args["readPaths"]=reads+more
        denied=self.run_draft();self.assertEqual(denied["reason"],"DIRECT_IMPACT_SCOPE_BOUND")
        self.assertEqual(denied["requiredReadPathCount"],97);self.assertEqual(denied["readPathBound"],96)
        self.assertEqual(denied["knownDirectConsumerFiles"],50);self.assertNotIn("candidate",denied)
        self.args["readPaths"]=reads[:4]
        result=self.run_draft();self.assertEqual(len(result["candidate"]["readPaths"]),41)
        self.assertNotIn("largeReadScopeConfirmed",result["candidate"])
        self.args["largeReadScopeRequested"]=1
        self.assertEqual(self.run_draft()["reason"],"LARGE_READ_SCOPE_REQUEST_INVALID")
        self.args["largeReadScopeRequested"]=True;self.args["largeWriteScopeRequested"]=False
        self.assertEqual(self.run_draft()["reason"],"LARGE_READ_SCOPE_REQUIRES_LARGE_WRITE_SCOPE")

    def test_numbered_acceptance_draft_exact_card_is_not_authority(self):
        self.args.update(id="A1000",domain="acceptance")
        card=task_card(self.args)
        card["task"].update(reportedStatus="CODE READY",checkboxStates=["unchecked"])
        card["records"]=[{"file":"docs/S1_ACCEPT_A1000.md","line":7,"criterion":{"text":"exact acceptance criterion"},
                         "kind":"exact acceptance checklist ID","checkbox":"unchecked",
                         "acceptanceLocator":{"id":"A1000","indexFile":"docs/S1_ACCEPTANCE.md","indexLine":10,
                             "anchor":"s01-accept-a1000","anchorLine":5,"lastLine":9,"checklistCount":1,
                             "criterionBlockSha256":"a"*64}}]
        result=self.run_draft(card)
        self.assertEqual(result["status"],"DRAFT_ONLY")
        self.assertEqual(result["candidate"]["id"],"A1000")
        self.assertEqual(result["candidate"]["domain"],"acceptance")
        self.assertFalse(result["candidate"]["scopeConfirmed"])
        self.assertEqual(result["candidate"]["authorization"],"required")
        self.assertEqual(result["dispatchCount"],0)
        self.args["domain"]="functional"
        self.assertEqual(self.run_draft(card)["reason"],"CODE_READY_NEEDS_ACCEPTANCE_SCOPE")

    def test_dirty_missing_code_ready_and_stale_fail_closed(self):
        for change in ({"dirtyDocs":["docs/MASTER_TODO.md"]},{"sourceDocsMissing":["docs/S1_START.md"]},{"truncated":True}):
            self.assertEqual(self.run_draft(change)["reason"],"CURRENT_TODO_SNAPSHOT_INCOMPLETE_OR_DIRTY")
        card=task_card(self.args);card["task"]["reportedStatus"]="CODE READY"
        self.assertEqual(self.run_draft({"task":card["task"]})["reason"],"CODE_READY_NEEDS_ACCEPTANCE_SCOPE")
        self.store.head="b"*40;self.assertEqual(self.run_draft()["reason"],"EXACT_VERIFIED_DRAFT_INDEX_REQUIRED")
        self.store.verify_cache=False;self.assertEqual(self.run_draft()["reason"],"EXACT_VERIFIED_DRAFT_INDEX_REQUIRED")

if __name__=="__main__":unittest.main()
