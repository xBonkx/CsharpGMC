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

    def test_dirty_missing_code_ready_and_stale_fail_closed(self):
        for change in ({"dirtyDocs":["docs/MASTER_TODO.md"]},{"sourceDocsMissing":["docs/S1_START.md"]},{"truncated":True}):
            self.assertEqual(self.run_draft(change)["reason"],"CURRENT_TODO_SNAPSHOT_INCOMPLETE_OR_DIRTY")
        card=task_card(self.args);card["task"]["reportedStatus"]="CODE READY"
        self.assertEqual(self.run_draft({"task":card["task"]})["reason"],"CODE_READY_NEEDS_ACCEPTANCE_SCOPE")
        self.store.head="b"*40;self.assertEqual(self.run_draft()["reason"],"EXACT_VERIFIED_DRAFT_INDEX_REQUIRED")
        self.store.verify_cache=False;self.assertEqual(self.run_draft()["reason"],"EXACT_VERIFIED_DRAFT_INDEX_REQUIRED")

if __name__=="__main__":unittest.main()
