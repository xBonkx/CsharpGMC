"""Synthetic dispatcher scope/semantic proofs. Never launches an agent or product."""
from contextlib import contextmanager
from datetime import datetime, timezone, timedelta
from pathlib import Path
import json
import tempfile
import unittest
from unittest.mock import patch

import plan as p


HEAD="a"*40
NOW=datetime(2026,12,30,12,0,tzinfo=timezone.utc)


def candidate(n,**changes):
    id=f"R{n}.01"
    path=f"src/GmcSmeta.App/F{n}.cs"
    c=dict(id=id,domain="functional",owner=f"coordinator-{n}",scopeConfirmed=True,priority="P1",
           authorization="confirmed",continuationConfirmed=False,dependencies=[],writePaths=[path],readPaths=[],
           writeMechanisms=[],readMechanisms=[],writeSymbols=[f"GMC-Smeta-Next:M:Example.F{n}"],readSymbols=[])
    return dict(c,**changes)


def claim(n,**changes):
    return dict(candidate(n),**changes)


def raw(candidates,claims=None,**changes):
    return dict(dict(schemaVersion=1,repoSha=HEAD,source="coordinator:s01",
                    createdAt=(NOW-timedelta(minutes=1)).isoformat(),expiresAt=(NOW+timedelta(minutes=10)).isoformat(),
                    claimsComplete=True,optimizationState="released-by-coordinator",claims=claims or [],
                    candidates=candidates),**changes)


def proof(rows):
    return {r["id"]:{"ok":True,"exactSymbols":1,"knownDirectConsumerFiles":1} for r in rows}


class Fixtures(unittest.TestCase):
    def setUp(self):
        self.tmp=tempfile.TemporaryDirectory()
        self.root=Path(self.tmp.name).resolve()

    def tearDown(self):
        self.tmp.cleanup()

    def choose(self,rows,claims=None,**changes):
        snapshot=p.snapshot_schema(self.root,raw(rows,claims,**changes),HEAD,NOW)
        return p.select_batch(snapshot,proof(snapshot["candidates"]))

    def test_central_optimization_policy_is_internal_and_preserves_legacy(self):
        active=claim(1,domain="optimization",writeMechanisms=["one"])
        independent=candidate(2,domain="optimization",writeMechanisms=["two"])
        overlap=candidate(3,domain="optimization",readMechanisms=["one"])
        missing=candidate(4,domain="optimization")
        request=raw([independent,overlap,missing],[active],optimizationState="external-active",source="central-verified-snapshot")
        legacy=p.snapshot_schema(self.root,request,HEAD,NOW)
        self.assertIsNone(p.conflict(legacy["claims"][0],legacy["candidates"][0]))
        proposed,held=p.select_batch(legacy,proof(legacy["candidates"]))
        self.assertEqual(proposed,[]);self.assertEqual(held[0]["reason"],"OPTIMIZATION_OWNED_BY_OTHER_AGENT")
        # Raw caller cannot grant central authority by a source string or a fake
        # policy flag. Canonical field names are reserved, not ignored as opt-in.
        for extra in ({"optimization_coordination_confirmed":True},{"_centralOptimizationPolicy":"registered-exact"},
                      {"optimizationState":"registered-exact"}):
            with patch.object(p,"git",side_effect=[str(self.root),HEAD]):
                result=p.plan_dispatch(self.root,None,dict(request,**extra),now=NOW)
            self.assertEqual(result["status"],"HOLD");self.assertEqual(result["proposed"],[])
        # Internal policy is set only by the authenticated MCP entry point. This
        # test uses synthetic card/graph proof while exercising actual selection.
        live_now=datetime.now(timezone.utc)
        request=dict(request,createdAt=(live_now-timedelta(seconds=1)).isoformat(),expiresAt=(live_now+timedelta(minutes=1)).isoformat())
        def evidence(root,index,snapshot,verify_cache):
            self.assertTrue(verify_cache)
            return proof(snapshot["candidates"]),{"mode":"fixture-complete"}
        with patch.object(p,"git",side_effect=[str(self.root),HEAD,HEAD]),patch.object(p,"evidence_for",side_effect=evidence):
            denied=p._plan_dispatch_central(self.root,"fixture",request,optimization_coordination_confirmed=False)
        self.assertEqual(denied["proposed"],[]);self.assertTrue(all(r["reason"]=="EXTERNAL_OPTIMIZATION_OWNERSHIP_UNCONFIRMED" for r in denied["held"]))
        with patch.object(p,"git",side_effect=[str(self.root),HEAD,HEAD]),patch.object(p,"evidence_for",side_effect=evidence):
            accepted=p._plan_dispatch_central(self.root,"fixture",request,optimization_coordination_confirmed=True)
        self.assertEqual([r["id"] for r in accepted["proposed"]],[independent["id"]])
        self.assertEqual([r["reason"] for r in accepted["held"]],["SHARED_MECHANISM_OVERLAP","OPTIMIZATION_SHARED_SCOPE_UNKNOWN"])
        self.assertEqual(accepted["dispatchCount"],0);self.assertEqual(accepted["optimizationCoordination"],"registered-exact")

    def test_large_write_scope_explicit_bound_preserves_ordinary_shape(self):
        paths=[f"src/F{i:02}.cs" for i in range(33)];base=candidate(1,writePaths=paths[:12])
        ordinary=p.scope(self.root,base);self.assertNotIn(p.LARGE_SCOPE_FIELD,ordinary)
        for flag in ({}, {p.LARGE_SCOPE_FIELD:False}, {p.LARGE_SCOPE_FIELD:1}):
            with self.assertRaisesRegex(p.Refusal,"LARGE_WRITE_SCOPE_CONFIRMATION_REQUIRED"):
                p.scope(self.root,dict(base,writePaths=paths[:13],**flag))
        with self.assertRaisesRegex(p.Refusal,"LARGE_WRITE_SCOPE_FLAG_ONLY_FOR_WIDE"):
            p.scope(self.root,dict(base,largeWriteScopeConfirmed=True))
        wide=dict(base,writePaths=paths[:21],largeWriteScopeConfirmed=True,
                  writeSymbols=[f"X:M:Example.F{i}" for i in range(13)])
        self.assertEqual(p.scope(self.root,wide)["writePaths"],paths[:21])
        stored=p.scope(self.root,wide,claim=True);self.assertTrue(stored[p.LARGE_SCOPE_FIELD]);self.assertEqual(stored["writeSymbols"],wide["writeSymbols"])
        self.assertEqual(p.scope(self.root,dict(wide,writePaths=paths[:32]))["writePaths"],paths[:32])
        for changed in (dict(writePaths=paths),dict(writeSymbols=[f"X:M:Example.F{i}" for i in range(33)]),
                        dict(readPaths=[f"src/R{i}.cs" for i in range(51)]),dict(writePaths=paths[:20]+[paths[0].upper()])):
            with self.assertRaises(p.Refusal):p.scope(self.root,dict(wide,**changed))
        with self.assertRaises(p.Refusal):p.scope(self.root,dict(base,writeSymbols=wide["writeSymbols"]))

    def test_explicit_wide_read_cap_roundtrip_tail_conflict_and_ordinary_shape(self):
        writes=[f"src/W{i:02}.cs" for i in range(21)]
        reads=[f"src/R{i:02}.cs" for i in range(97)]
        base=candidate(1,writePaths=writes,largeWriteScopeConfirmed=True,readPaths=reads[:75])
        for flags in ({},{"largeReadScopeConfirmed":False},{"largeReadScopeConfirmed":1}):
            with self.assertRaisesRegex(p.Refusal,"LARGE_READ_SCOPE_CONFIRMATION_REQUIRED"):
                p.scope(self.root,dict(base,**flags))
        wide=dict(base,largeReadScopeConfirmed=True)
        for changes,reason in (
            (dict(readPaths=reads[:50]),"LARGE_READ_SCOPE_FLAG_ONLY_FOR_WIDE"),
            (dict(readPaths=reads),"LARGE_READ_SCOPE_BOUND"),
            (dict(readPaths=reads[:74]+[reads[0].upper()]),"DUPLICATE_SCOPE_ENTRY"),
        ):
            with self.subTest(reason=reason),self.assertRaisesRegex(p.Refusal,reason):
                p.scope(self.root,dict(wide,**changes))
        with self.assertRaisesRegex(p.Refusal,"LARGE_READ_SCOPE_REQUIRES_LARGE_WRITE_SCOPE"):
            p.scope(self.root,candidate(1,readPaths=reads[:75],largeReadScopeConfirmed=True))
        ordinary=p.scope(self.root,candidate(1,readPaths=reads[:50]))
        self.assertNotIn(p.LARGE_READ_SCOPE_FIELD,ordinary);self.assertNotIn(p.LARGE_SCOPE_FIELD,ordinary)
        self.assertNotIn(p.LARGE_READ_SCOPE_FIELD,p.scope(self.root,dict(base,readPaths=reads[:50])))
        self.assertEqual(p.scope(self.root,dict(wide,readPaths=reads[:96]))["readPaths"],reads[:96])
        self.assertEqual(p.scope(self.root,wide,claim=True)["readPaths"],reads[:75])
        self.assertTrue(p.scope(self.root,wide,claim=True)[p.LARGE_READ_SCOPE_FIELD])
        late=candidate(2,writePaths=[reads[74].upper()])
        proposed,held=self.choose([wide,late])
        self.assertEqual(proposed[0]["readPaths"],reads[:75]);self.assertTrue(proposed[0][p.LARGE_READ_SCOPE_FIELD])
        self.assertEqual(held[0]["reason"],"FILE_SCOPE_OVERLAP")
        self.assertEqual(held[0]["conflictEvidence"]["otherKey"],reads[74])
        self.assertEqual(p.conflict(wide,late),p.conflict(late,wide))
        self.assertIsNone(p.conflict(wide,candidate(2,readPaths=[reads[74]])))

    def test_large_scope_exact_21_files_every_existing_csharp_anchor_and_direct_reads(self):
        sources=[f"src/F{i:02}.cs" for i in range(13)];prospective="src/New.cs"
        tests=[f"tests/T{i:02}.cs" for i in range(6)]+["tests/GmcSmeta.App.Checks/Program.cs"]
        for file in sources+tests:
            q=self.root/file;q.parent.mkdir(parents=True,exist_ok=True);q.touch()
        ids=[f"X:M:Example.F{i}" for i in range(len(sources))]
        lookup=dict(zip(ids,sources));direct=["src/Caller.cs","src/LateCaller.cs"]
        row=p.scope(self.root,candidate(1,writePaths=sources+[prospective]+tests,writeSymbols=ids,
                            readPaths=direct,largeWriteScopeConfirmed=True))
        class Store:
            repo=self.root
            def query(_,name,args):
                if name=="definition":return {"rows":[{"id":args["symbol"],"file":lookup[args["symbol"]]}],"truncated":False}
                return {"rows":[{"file":path} for path in direct],"total":len(direct),"indexed":True,"scope":"direct","truncated":False}
        with patch.object(p,"git",return_value="\0".join(sources+tests)):
            result=p.semantic_scope(Store(),row);self.assertTrue(result["ok"]);self.assertEqual(result["anchoredExistingWriteFiles"],sources)
            self.assertEqual(result["prospectiveWritePaths"],[prospective]);self.assertEqual(result["knownDirectConsumerFiles"],2)
            self.assertEqual(p.semantic_scope(Store(),dict(row,writeSymbols=ids[:-1]))["reason"],"LARGE_WRITE_FILE_WITHOUT_SYMBOL_EVIDENCE")
            self.assertEqual(p.semantic_scope(Store(),dict(row,readPaths=direct[:-1]))["reason"],"DIRECT_IMPACT_OUTSIDE_CONFIRMED_SCOPE")
        # A tracked absent file cannot masquerade as prospective.
        with patch.object(p,"git",return_value="\0".join(sources+tests+[prospective])):
            self.assertEqual(p.semantic_scope(Store(),row)["reason"],"LARGE_WRITE_FILE_WITHOUT_SYMBOL_EVIDENCE")

    def test_wide_output_budget_never_returns_partial_proposal(self):
        rows=[candidate(n,largeWriteScopeConfirmed=True,
                        writePaths=[f"src/W{n}-{i:02}-"+"x"*160+".cs" for i in range(32)],
                        readPaths=[f"src/R{n}-{i:02}-"+"x"*160+".cs" for i in range(50)]) for n in range(1,4)]
        request=raw(rows);self.assertLessEqual(len(json.dumps(request,separators=(",",":")).encode()),p.MAX_INPUT)
        with patch.object(p,"git",side_effect=[str(self.root),HEAD,HEAD]),patch.object(p,"evidence_for",return_value=(proof(rows),{"mode":"fixture-complete"})):
            result=p.plan_dispatch(self.root,"cache",request,now=NOW)
        self.assertEqual(result["status"],"HOLD");self.assertEqual(result["reason"],"OUTPUT_BUDGET");self.assertEqual(result["proposed"],[])
        self.assertTrue(all(r["reason"]=="OUTPUT_BUDGET" for r in result["held"]))

    def test_limit_deterministic_seven_candidates(self):
        a,b=self.choose([candidate(i) for i in reversed(range(1,8))])
        self.assertEqual(len(a),6)
        self.assertEqual([x["id"] for x in a],[f"R{i}.01" for i in range(1,7)])
        self.assertEqual(b,[{"id":"R7.01","state":"held","reason":"BATCH_LIMIT"}])
        self.assertTrue(all(x["state"]=="proposed" and x["requiresLiveCoordinatorConfirmation"] for x in a))

    def test_windows_casefold_write_write_and_read(self):
        a={**candidate(1),"writePaths":["src/GmcSmeta.App/Foo.cs"]}
        b={**candidate(2),"writePaths":["SRC/gmcsmeta.app/foo.CS"]}
        c={**candidate(3),"readPaths":["src/gmcsmeta.app/FOO.cs"]}
        selected,held=self.choose([a,b,c])
        self.assertEqual([r["id"] for r in selected],["R1.01"])
        self.assertEqual([r["reason"] for r in held],["FILE_SCOPE_OVERLAP","FILE_SCOPE_OVERLAP"])

    def test_exact_conflict_witness_direction_and_source(self):
        path="tests/GmcSmeta.App.Checks/GridEditingChecks.cs"
        active=claim(1,id="CTX-045.01",writePaths=[path])
        pending=candidate(2,id="PERF-064.01",readPaths=[path])
        selected,held=self.choose([pending],[active]);self.assertEqual(selected,[])
        self.assertEqual(p.conflict(pending,active),"FILE_SCOPE_OVERLAP")
        self.assertEqual(held[0]["conflictsWithId"],"CTX-045.01")
        self.assertEqual(held[0]["conflictEvidence"],dict(kind="file",candidateKey=path,otherKey=path,
            candidateAccess="read",otherAccess="write",matchingKeys=1,omittedMatchingKeys=0,
            evidenceTruncated=False,source="claim-snapshot"))
        # Same file, differently cased, candidate write vs other read and WW.
        for writes,reads,expected in (([path.upper()],[],"write"),([], [path.upper()],"read")):
            other=claim(1,writePaths=writes or ["src/Other.cs"],readPaths=reads)
            row=candidate(2,writePaths=[path]);selected,held=self.choose([other,row])
            witness=held[0]["conflictEvidence"]
            self.assertEqual(witness["source"],"proposed-batch");self.assertEqual(witness["candidateAccess"],"write")
            self.assertEqual(witness["otherAccess"],expected);self.assertEqual(witness["otherKey"],path.upper())

    def test_first_reason_witness_and_old_decision_parity(self):
        def old(a,b):
            if p.related_tasks(a["id"],b["id"]): return "SAME_OR_PARENT_CHILD_TASK"
            for write,read,reason in (("writePaths","readPaths","FILE_SCOPE_OVERLAP"),
              ("writeMechanisms","readMechanisms","SHARED_MECHANISM_OVERLAP"),("writeSymbols","readSymbols","SHARED_SYMBOL_OVERLAP")):
                aw={v.casefold() for v in a[write]};ar={v.casefold() for v in a[read]}
                bw={v.casefold() for v in b[write]};br={v.casefold() for v in b[read]}
                if aw & (bw|br) or bw & ar:return reason
        a=candidate(1,writePaths=["src/A.cs"],readPaths=["src/B.cs"],writeMechanisms=["Queue"],readSymbols=["GMC-Smeta-Next:M:Example.Read"])
        variants=[candidate(2),candidate(2,readPaths=["src/A.cs"]),candidate(2,writePaths=["SRC/B.CS"]),
                  candidate(2,readPaths=["src/B.cs"]),candidate(2,readMechanisms=["queue"]),
                  candidate(2,writeSymbols=["GMC-Smeta-Next:M:Example.Read"]),candidate(2,id="R1"),candidate(2,id=a["id"]),
                  candidate(2,writePaths=["src/A.cs"],readMechanisms=["Queue"])]
        for b in variants:
            for left,right in ((a,b),(b,a)):
                reason,evidence=p._conflict(left,right,explain=True)
                self.assertEqual(reason,old(left,right));self.assertEqual(p.conflict(left,right),reason)
                self.assertEqual(evidence is None,reason is None)
        self.assertEqual(p._conflict(a,variants[4],explain=True)[1]["kind"],"mechanism")
        self.assertEqual(p._conflict(a,variants[5],explain=True)[1]["kind"],"symbol")
        self.assertEqual(p._conflict(a,variants[6],explain=True)[1]["relation"],"parent-child")
        self.assertEqual(p._conflict(a,variants[7],explain=True)[1]["relation"],"same")
        self.assertEqual(p._conflict(a,variants[8],explain=True)[1]["kind"],"file")

    def test_witness_is_one_deterministic_key_and_explicit_remainder(self):
        paths=[f"src/F{i:02}.cs" for i in range(12)]
        a=candidate(1,writePaths=paths);b=candidate(2,readPaths=list(reversed(paths)))
        reason,witness=p._conflict(b,a,explain=True)
        self.assertEqual(reason,"FILE_SCOPE_OVERLAP");self.assertEqual(witness["candidateKey"],paths[0]);self.assertEqual(witness["otherKey"],paths[0])
        self.assertEqual(witness["matchingKeys"],12);self.assertEqual(witness["omittedMatchingKeys"],11);self.assertTrue(witness["evidenceTruncated"])
        self.assertEqual(p._conflict(dict(b,readPaths=paths),dict(a,writePaths=list(reversed(paths))),explain=True)[1],witness)
        self.assertLess(len(json.dumps(witness)),512)

    def test_separate_files_shared_mechanism_and_symbol(self):
        rows=[candidate(1,writeMechanisms=["FIFO"]),candidate(2,readMechanisms=["fifo"]),
              candidate(3,readSymbols=["GMC-Smeta-Next:M:Example.F1"])]
        selected,held=self.choose(rows)
        self.assertEqual(len(selected),1)
        self.assertEqual([r["reason"] for r in held],["SHARED_MECHANISM_OVERLAP","SHARED_SYMBOL_OVERLAP"])

    def test_parent_child_no_co_run_and_dependency_cycle(self):
        rows=[candidate(1,id="R1"),candidate(2,id="R1.01"),candidate(3,dependencies=["R4.01"]),
              candidate(4,dependencies=["R3.01"])]
        selected,held=self.choose(rows)
        self.assertEqual([r["id"] for r in selected],["R1"])
        self.assertEqual(held[0]["reason"],"SAME_OR_PARENT_CHILD_TASK")
        self.assertTrue(all(r["reason"]=="DECLARED_DEPENDENCY_REQUIRES_VERIFIED_CLEARANCE" for r in held[1:]))

    def test_external_optimization_owner_and_claim_overlap(self):
        external=claim(99,domain="optimization",writeMechanisms=["queue"])
        rows=[candidate(1,domain="optimization"),candidate(2,readMechanisms=["queue"]),candidate(3)]
        selected,held=self.choose(rows,[external],optimizationState="external-active")
        self.assertEqual([r["id"] for r in selected],["R3.01"])
        self.assertEqual(held[0]["reason"],"OPTIMIZATION_OWNED_BY_OTHER_AGENT")
        self.assertEqual(held[1]["conflictsWithId"],"R99.01")
        with self.assertRaises(p.Refusal):
            p.snapshot_schema(self.root,raw(rows,optimizationState="external-active"),HEAD,NOW)
        with self.assertRaises(p.Refusal):
            p.snapshot_schema(self.root,raw(rows,[claim(99,domain="optimization")],optimizationState="external-active"),HEAD,NOW)

    def test_approval_and_missing_semantics_held(self):
        ss=p.snapshot_schema(self.root,raw([candidate(1,authorization="required"),candidate(2)]),HEAD,NOW)
        selected,held=p.select_batch(ss,{})
        self.assertFalse(selected)
        self.assertEqual([r["reason"] for r in held],["OWNER_APPROVAL_REQUIRED","SEMANTIC_PROOF_UNAVAILABLE"])

    def test_expired_unknown_or_unsafe_snapshot(self):
        for change in ({"repoSha":"b"*40},{"claimsComplete":False},{"expiresAt":NOW.isoformat()},
                       {"optimizationState":"unknown"},{"source":"https://external/token"}):
            with self.subTest(change=change),self.assertRaises(p.Refusal):
                p.snapshot_schema(self.root,raw([candidate(1)],**change),HEAD,NOW)
        for bad in ("../secret.txt","src/../file.cs","C:/secret.txt","src/CON.cs","src/file.cs:ads","src/data.db","src/*"):
            with self.subTest(path=bad),self.assertRaises(p.Refusal):
                p.snapshot_schema(self.root,raw([candidate(1,writePaths=[bad])]),HEAD,NOW)

    def test_missing_index_and_head_change_never_propose(self):
        def fake_git(root,*args):
            if args==("rev-parse","--show-toplevel"):
                return str(self.root)
            return HEAD
        with patch.object(p,"git",side_effect=fake_git):
            result=p.plan_dispatch(self.root,None,raw([candidate(1)]),now=NOW)
        self.assertEqual(result["dispatchCount"],0)
        self.assertEqual(result["status"],"HOLD")
        self.assertFalse(result["proposed"])
        self.assertEqual(result["held"][0]["reason"],"SEMANTIC_PROOF_UNAVAILABLE")
        with patch.object(p,"git",side_effect=[str(self.root),HEAD,"b"*40]),patch.object(p,"evidence_for",return_value=(proof([candidate(1)]),{})):
            result=p.plan_dispatch(self.root,"cache",raw([candidate(1)]),now=NOW)
        self.assertEqual(result["reason"],"HEAD_OR_SCOPE_CHANGED_DURING_PLAN")
        self.assertFalse(result["proposed"])

    def test_failed_index_preflight_never_propose(self):
        with patch.object(p,"git",side_effect=[str(self.root),HEAD,HEAD]),patch.object(p,"evidence_for",side_effect=ValueError("stale")):
            result=p.plan_dispatch(self.root,"cache",raw([candidate(1)]),now=NOW)
        self.assertEqual(result["indexProof"]["mode"],"unavailable-or-stale")
        self.assertFalse(result["proposed"])


def task_card(row,**changes):
    return dict({"task":{"id":row["id"],"exactRecords":1,"acceptanceVerified":False,
                         "reportedStatus":"NOT STARTED","reportedPriority":row["priority"],"checkboxStates":[]},
                 "records":[{"file":"docs/MASTER_TODO.md","line":8,"criterion":{"text":"criterion"}}],
                 "sectionDetails":[],"notes":[],"sourceDocsMissing":[],"dirtyDocs":[],
                 "workingTreeAudited":False,"truncated":False,"repoSha":HEAD},**changes)


class AcceptanceGroupTests(unittest.TestCase):
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root=Path(self.temp.name).resolve()
        self.members=[candidate(i,id=f"A{1040+i}",domain="acceptance",owner="one",
                      writePaths=["docs/S1_ACCEPTANCE.md"],readPaths=[f"src/F{i}.cs"],
                      writeSymbols=[],readSymbols=[f"Demo:M:Example.F{i}"]) for i in range(1,7)]
        self.cards={}
        self.definitions=[]
        self.indexed=HEAD
        self.verified=HEAD
        self.original=HEAD

    def make_card(self,row):
        ident=row["id"]
        # The synthetic route returns the exact pinned canonical locator,
        # not a generic CODE READY item or scenario alias.
        card=task_card(row)
        card["task"].update(reportedStatus="CODE READY",checkboxStates=["unchecked"])
        card["records"]=[{"file":"docs/S1_ACCEPT_A1000.md","line":2,
                          "criterion":{"text":"individual criterion "+ident},
                          "kind":"exact acceptance checklist ID","checkbox":"unchecked",
                          "acceptanceLocator":{"id":ident,"indexFile":"docs/S1_ACCEPTANCE.md",
                               "indexLine":1,"anchor":"s01-accept-"+ident.lower(),"anchorLine":1,"lastLine":3,
                               "checklistCount":1,"criterionBlockSha256":("%064x"%int(ident[1:]))}}]
        return card

    def plan(self,members=None,claims=None,*,index="index",head_after=HEAD,overrides=None):
        members=self.members[:2] if members is None else members
        fixture=self
        class Store:
            repo=fixture.root
            def __init__(self,repo,index,verify_cache=False):
                fixture.assertTrue(verify_cache)
            def verify_workspace(self,value):
                fixture.assertEqual(value,str(fixture.root))
            @contextmanager
            def batch_snapshot(self):
                yield
            def provenance_result(self):
                return {"verifiedRepoSha":fixture.verified,"indexedAtSha":fixture.indexed}
            def query(self,name,args):
                if name=="status":return {"repoSha":fixture.original}
                if name=="definition":
                    symbol=args["symbol"];fixture.definitions.append(symbol)
                    return {"rows":[{"file":"src/"+symbol.rsplit(".",1)[-1]+".cs","id":symbol}],"truncated":False}
                raise AssertionError(name)
        actual=p.evidence_for
        def exact_evidence(repo,index,snapshot,verify_cache,*,exact_acceptance_group):
            self.assertTrue(exact_acceptance_group)
            return actual(repo,index,snapshot,verify_cache,store_factory=Store,exact_acceptance_group=exact_acceptance_group)
        def read_cards(repo,head,rows):
            self.assertEqual(head,HEAD)
            return {r["id"]:self.cards.get(r["id"]) or self.make_card(r) for r in rows}
        request=raw(members,claims)
        if overrides:request.update(overrides)
        with patch.object(p,"git",side_effect=[str(self.root),HEAD,head_after]), \
                patch.object(p,"read_task_cards",side_effect=read_cards), \
                patch.object(p,"evidence_for",side_effect=exact_evidence):
            return p._plan_acceptance_group(self.root,index,request,now=NOW)

    def held(self,result,reason):
        self.assertEqual((result["status"],result.get("reason")),("HOLD",reason),result)
        self.assertIsNone(result["groupProposal"])
        self.assertFalse(result["executionAllowed"])
        self.assertFalse(result["groupAcquireAllowed"])
        self.assertFalse(result["centralClaimsVerified"])
        self.assertTrue(result["planOnly"])
        self.assertEqual(result["dispatchCount"],0)

    def test_exact_members_have_distinct_proofs_and_shared_union_only(self):
        result=self.plan(self.members)
        self.assertEqual(result["status"],"GROUP_PROPOSAL_ONLY",result)
        self.assertFalse(result["groupAcquireAllowed"]);self.assertFalse(result["executionAllowed"])
        self.assertFalse(result["centralClaimsVerified"]);self.assertEqual(result["dispatchCount"],0)
        group=result["groupProposal"]
        self.assertEqual(group["owner"],"one");self.assertTrue(group["sequentialOnly"])
        self.assertTrue(group["requiresFutureLiveGroupAcquire"])
        self.assertEqual(group["unionScope"]["writePaths"],["docs/S1_ACCEPTANCE.md"])
        self.assertEqual(len(group["unionScope"]["readPaths"]),6)
        self.assertEqual(len(group["unionScope"]["readSymbols"]),6)
        self.assertEqual(len(self.definitions),6)
        for out,expected in zip(group["members"],self.members):
            self.assertEqual(out["id"],expected["id"])
            self.assertFalse(out["scopeConfirmed"])
            self.assertEqual(out["declaredScope"]["readSymbols"],expected["readSymbols"])
            self.assertEqual(out["evidence"]["acceptanceLocator"]["id"],expected["id"])
            self.assertNotIn("claimId",out)
        self.assertEqual(len({m["evidence"]["acceptanceLocator"]["criterionBlockSha256"] for m in group["members"]}),6)
        # Existing ordinary batch planner STILL excludes overlapping writes.
        normalized=p.snapshot_schema(self.root,raw(self.members[:2]),HEAD,NOW)
        proposed,held=p.select_batch(normalized,proof(normalized["candidates"]))
        self.assertEqual(len(proposed),1);self.assertEqual(held[0]["reason"],"FILE_SCOPE_OVERLAP")

    def test_noncanonical_owner_size_or_approval_never_partially_propose(self):
        a,b=self.members[:2]
        variants=(
            ([a],"ACCEPTANCE_GROUP_SIZE_BOUND"),
            (self.members+[dict(a,id="A1070")],"ACCEPTANCE_GROUP_SIZE_BOUND"),
            ([a,dict(b,id=a["id"])],"DUPLICATE_TASK_SCOPE"),
            ([a,dict(b,id=b["id"].lower())],"EXACT_TASK_ID_REQUIRED"),
            ([a,dict(b,id=a["id"]+".1")],"ACCEPTANCE_GROUP_NUMBERED_TASKS_ONLY"),
            ([a,dict(b,domain="functional")],"ACCEPTANCE_GROUP_NUMBERED_TASKS_ONLY"),
            ([a,dict(b,owner="other")],"ACCEPTANCE_GROUP_SINGLE_OWNER_REQUIRED"),
            ([a,dict(b,authorization="required")],"OWNER_APPROVAL_REQUIRED"),
            ([a,dict(b,dependencies=[a["id"]])],"DECLARED_DEPENDENCY_REQUIRES_VERIFIED_CLEARANCE"),
            ([a,dict(b,claimId="a"*32)],"INVALID_ACCEPTANCE_GROUP_CANDIDATE_FIELDS"),
            ([a,dict(b,scopeConfirmed=False)],"UNCONFIRMED_SCOPE"))
        for rows,reason in variants:
            with self.subTest(reason=reason): self.held(self.plan(rows),reason)
        self.held(self.plan(overrides={"groupAcquireAllowed":True}),"INVALID_ACCEPTANCE_GROUP_SNAPSHOT_FIELDS")
        self.held(self.plan(overrides={"claimsComplete":False}),"OWNERSHIP_SNAPSHOT_UNCONFIRMED")

    def test_group_union_bound_and_cross_access_alias(self):
        a,b=self.members[:2]
        cases=(
            (dict(a,writePaths=[f"docs/W{i}.md" for i in range(8)]),dict(b,writePaths=[f"docs/V{i}.md" for i in range(5)])),
            (dict(a,readPaths=[f"src/R{i}.cs" for i in range(30)]),dict(b,readPaths=[f"src/S{i}.cs" for i in range(21)])),
            (dict(a,writeSymbols=[f"Demo:M:Example.W{i}" for i in range(4)]),dict(b,writeSymbols=[f"Demo:M:Example.V{i}" for i in range(3)])),
            (dict(a,readSymbols=[f"Demo:M:Example.W{i}" for i in range(4)]),dict(b,readSymbols=[f"Demo:M:Example.V{i}" for i in range(3)])),
            (dict(a,writeMechanisms=[f"w{i}" for i in range(7)]),dict(b,writeMechanisms=[f"v{i}" for i in range(6)])),
            (dict(a,readMechanisms=[f"w{i}" for i in range(7)]),dict(b,readMechanisms=[f"v{i}" for i in range(6)])))
        for left,right in cases:
            self.held(self.plan([left,right]),"ACCEPTANCE_GROUP_UNION_SCOPE_BOUND")
        self.held(self.plan([a,dict(b,readPaths=["docs/s1_acceptance.md"])]),"ACCEPTANCE_GROUP_SCOPE_ALIAS_AMBIGUOUS")
        self.held(self.plan([dict(a,writePaths=[f"docs/W{i}.md" for i in range(13)],
                                  largeWriteScopeConfirmed=True),b]),"ACCEPTANCE_GROUP_UNION_SCOPE_BOUND")

    def test_external_conflict_by_every_member_no_group_or_fake_claim(self):
        a,b=self.members[:2]
        variants=(
            (candidate(8,id=b["id"]+".1"),"SAME_OR_PARENT_CHILD_TASK",b["id"]),
            (candidate(8,readPaths=["docs/S1_ACCEPTANCE.md"]),"FILE_SCOPE_OVERLAP",a["id"]),
            (candidate(8,writePaths=b["readPaths"]),"FILE_SCOPE_OVERLAP",b["id"]),
            (candidate(8,writeSymbols=b["readSymbols"]),"SHARED_SYMBOL_OVERLAP",b["id"]),
            (candidate(8,writeMechanisms=["runtime"]),"SHARED_MECHANISM_OVERLAP",b["id"]))
        for active,reason,target in variants:
            rows=[a,dict(b,readMechanisms=["runtime"])]
            result=self.plan(rows,[active])
            self.held(result,reason)
            self.assertEqual(result["blockedId"],target)
            self.assertEqual(result["conflictsWithId"],active["id"])
            self.assertEqual(result["conflictEvidence"]["source"],"claim-snapshot")

    def test_dirty_ambiguous_stale_or_missing_member_proof_holds_whole_group(self):
        a,b=self.members[:2]
        pristine=self.make_card(b)
        for bad,reason in (
            (dict(pristine,dirtyDocs=["docs/S1_ACCEPTANCE.md"]),"CURRENT_TODO_SNAPSHOT_INCOMPLETE_OR_DIRTY"),
            (dict(pristine,truncated=True),"CURRENT_TODO_SNAPSHOT_INCOMPLETE_OR_DIRTY"),
            (dict(pristine,records=[]),"CURRENT_EXACT_TASK_RECORD_UNRESOLVED"),
            (dict(pristine,task=dict(pristine["task"],checkboxStates=["checked"])),"CHECKLIST_ALREADY_CHECKED_OR_AMBIGUOUS"),
            (dict(pristine,repoSha="b"*40),"CURRENT_EXACT_ACCEPTANCE_LOCATOR_UNRESOLVED"),
            (dict(pristine,records=[dict(pristine["records"][0],acceptanceLocator={})]),"CURRENT_EXACT_ACCEPTANCE_LOCATOR_UNRESOLVED")):
            self.cards[b["id"]]=bad
            result=self.plan([a,b])
            self.held(result,reason)
            self.assertEqual(result["blockedId"],b["id"])
        self.cards.clear()
        self.held(self.plan([a,dict(b,readPaths=["src/Other.cs"])]),"SEMANTIC_DECLARATION_OUTSIDE_CONFIRMED_SCOPE")
        self.held(self.plan(index=None),"EXACT_VERIFIED_DRAFT_INDEX_REQUIRED")
        self.original=self.indexed="b"*40
        self.held(self.plan(),"EXACT_VERIFIED_DRAFT_INDEX_REQUIRED")
        self.original=self.indexed=HEAD
        self.held(self.plan(head_after="b"*40),"HEAD_OR_SCOPE_CHANGED_DURING_PLAN")

    def test_output_budget_never_returns_partial_member_proposal(self):
        with patch.object(p,"MAX_OUTPUT",120):
            self.held(self.plan(),"OUTPUT_BUDGET")


class McpForgeScopeTests(unittest.TestCase):
    def setUp(self):
        from types import SimpleNamespace
        self.temp=tempfile.TemporaryDirectory();self.addCleanup(self.temp.cleanup)
        self.root=Path(self.temp.name).resolve()
        p.git(self.root,"init","-q")
        self.writes=sorted(p.MCP_DISPATCH_WRITES)
        self.reads=sorted(p.MCP_DISPATCH_READS-p.MCP_DISPATCH_WRITES)
        self.other="tools/dev-index/mcp/unrelated.py"
        self.forge="tools/gmc-forge/dispatch/example.py"
        for name in sorted(set(self.writes+self.reads+[self.other,self.forge,"AGENTS.md"]) | p.DISPATCH_GUIDANCE_READS | p.CACHE_TRANSFER_WRITES | p.CACHE_TRANSFER_READS):
            path=self.root/name;path.parent.mkdir(parents=True,exist_ok=True);path.write_bytes(b"# fixture\n")
        p.git(self.root,"add","-A")
        p.git(self.root,"-c","user.name=QA","-c","user.email=qa@example.invalid","-c","commit.gpgsign=false",
              "commit","--no-verify","-qm","fixture")
        self.sha=p.git(self.root,"rev-parse","HEAD").strip()
        self.store=SimpleNamespace(repo=self.root,provenance_result=lambda:{"verifiedRepoSha":self.sha})
        self.row={"id":"DEV-DISPATCH-15","domain":"forge","writePaths":self.writes,"readPaths":self.reads}

    def test_exact_mcp_w4_r2_only_for_dispatch_and_existing_forge_unchanged(self):
        proof=p.forge_git_paths(self.store,self.row)
        self.assertEqual(set(proof["blobs"]),set(self.writes+self.reads))
        for bad in (dict(self.row,id="DEV-DISPATCH-15.1"),dict(self.row,id="DEV-OTHER-01"),
                    dict(self.row,domain="functional"),dict(self.row,writePaths=[self.reads[0]]),
                    dict(self.row,writePaths=[self.forge,self.other]),dict(self.row,readPaths=[self.other]),
                    dict(self.row,writePaths=["tools/dev-index/mcp/CLAIMS_CLIENT.py"])):
            self.assertIsNone(p.forge_git_paths(self.store,bad),bad)
        self.assertIsNotNone(p.forge_git_paths(self.store,dict(self.row,id="DEV-OTHER-01",writePaths=[self.forge],readPaths=[])))

    def test_exact_cache_transfer_and_guidance_git_proofs_no_general_engine_docs_allowance(self):
        cache={"id":"DEV-CACHE-10","domain":"forge","writePaths":sorted(p.CACHE_TRANSFER_WRITES),
               "readPaths":sorted(p.CACHE_TRANSFER_READS),"writeMechanisms":["forge-identical-graph-transfer"],"readMechanisms":[]}
        guide={"id":"DEV-DISPATCH-15","domain":"forge","writePaths":["AGENTS.md"],
               "readPaths":sorted(p.DISPATCH_GUIDANCE_READS),"writeMechanisms":["forge-acceptance-guidance"],"readMechanisms":[]}
        for row in (cache,guide):
            proof=p.forge_git_paths(self.store,row)
            self.assertEqual(set(proof["blobs"]),set(row["writePaths"]+row["readPaths"]))
            for bad in (dict(row,id="DEV-OTHER-01"),dict(row,domain="functional"),dict(row,writeMechanisms=[]),
                        dict(row,readPaths=row["readPaths"][:-1]),dict(row,writePaths=row["writePaths"]+[self.other]),
                        dict(row,readMechanisms=["unreviewed"]),dict(row,writeSymbols=["X:M:X.Run"])):
                self.assertIsNone(p.forge_git_paths(self.store,bad),bad)
        for row,path in ((cache,"tools/dev-index/engine/CacheProof.cs"),(guide,"AGENTS.md")):
            file=self.root/path;file.write_bytes(b"# dirty\n")
            self.assertIsNone(p.forge_git_paths(self.store,row))
            p.git(self.root,"update-index","--assume-unchanged","--",path)
            self.assertIsNone(p.forge_git_paths(self.store,row))
            p.git(self.root,"update-index","--no-assume-unchanged","--",path);file.write_bytes(b"# fixture\n")
            self.assertIsNotNone(p.forge_git_paths(self.store,row))
            original=Path.is_symlink
            with patch.object(Path,"is_symlink",lambda obj:obj==file or original(obj)):
                self.assertIsNone(p.forge_git_paths(self.store,row))

    def test_mcp_dirty_hidden_flags_or_link_never_prove(self):
        path=self.root/self.writes[0]
        path.write_bytes(b"# dirty\n")
        self.assertIsNone(p.forge_git_paths(self.store,self.row))
        p.git(self.root,"update-index","--assume-unchanged","--",self.writes[0])
        self.assertIsNone(p.forge_git_paths(self.store,self.row))
        p.git(self.root,"update-index","--no-assume-unchanged","--",self.writes[0])
        path.write_bytes(b"# fixture\n")
        p.git(self.root,"update-index","--skip-worktree","--",self.writes[0])
        self.assertIsNone(p.forge_git_paths(self.store,self.row))
        p.git(self.root,"update-index","--no-skip-worktree","--",self.writes[0])
        self.assertIsNotNone(p.forge_git_paths(self.store,self.row))
        # Path symlink check is also asserted on Windows without requiring
        # Developer Mode privileges on the user's actual test computer.
        original=Path.is_symlink
        with patch.object(Path,"is_symlink",lambda obj:obj==path or original(obj)):
            self.assertIsNone(p.forge_git_paths(self.store,self.row))


class SemanticTests(unittest.TestCase):
    def test_existing_store_batch_proof_contract(self):
        with tempfile.TemporaryDirectory() as name:
            root=Path(name).resolve()
            row=candidate(1)
            snap=p.snapshot_schema(root,raw([row]),HEAD,NOW)
            sid=row["writeSymbols"][0]
            history=[]
            class Store:
                def __init__(self,repo,index,verify_cache):
                    self.repo=repo
                    self.verify_cache=verify_cache
                    history.append("one-store")
                def verify_workspace(self,value):
                    assert value==str(self.repo)
                @contextmanager
                def batch_snapshot(self):
                    history.append("preflight")
                    yield
                    history.append("postflight")
                def provenance_result(self):
                    return {"verifiedRepoSha":HEAD,"indexedAtSha":"b"*40}
                def query(self,name,args):
                    if name=="status":
                        return {"repoSha":"b"*40}
                    if name=="context_pack":
                        raise AssertionError("semantic task context must not be loaded")
                    if name=="definition":
                        return {"rows":[{"id":sid,"file":row["writePaths"][0]}],"truncated":False}
                    return {"rows":[],"total":0,"scope":"direct","indexed":True,"truncated":False}
            with patch.object(p,"read_task_cards",return_value={row["id"]:task_card(row)}) as reader:
                result,identity=p.evidence_for(root,"cache",snap,verify_cache=True,store_factory=Store)
                reader.assert_called_once_with(root,HEAD,snap["candidates"])
            self.assertTrue(result[row["id"]]["ok"])
            self.assertEqual(identity["indexedAtSha"],"b"*40)
            self.assertEqual(history,["one-store","preflight","postflight"])

    def test_task_gate_exact_status_dependencies(self):
        r=candidate(1)
        ctx=task_card(r)
        self.assertIsNone(p.task_gate(r,ctx))
        for status in ("DONE","BLOCKED","IN PROGRESS","CODE READY"):
            bad=dict(ctx,task=dict(ctx["task"],reportedStatus=status))
            with self.subTest(status=status):
                self.assertIsNotNone(p.task_gate(r,bad))
        dep=dict(ctx,records=[dict(ctx["records"][0],reportedDependencies={"text":"R2"})])
        self.assertEqual(p.task_gate(r,dep),"CURRENT_TODO_DEPENDENCY_REQUIRES_CLEARANCE")
        missing=dict(ctx,records=[])
        self.assertIsNotNone(p.task_gate(r,missing))

    def test_numbered_acceptance_exact_locator_domain_and_checked_guard(self):
        from route_bridge import _load, ROUTES, CONTEXT
        _load("routes",ROUTES)
        cp=_load("_gmc_context_pack",CONTEXT)
        self.assertEqual(p.NUMBERED_ACCEPTANCE.pattern,cp.ACCEPT_ID.pattern)
        for ident,status,file in (("500",None,"500"),("A1000","CODE READY","A1000")):
            row=candidate(1,id=ident,domain="acceptance")
            card=task_card(row)
            task=dict(card["task"],checkboxStates=["unchecked"])
            if status:task["reportedStatus"]=status
            else:task.pop("reportedStatus")
            rec={"file":f"docs/S1_ACCEPT_{file}.md","line":2,"criterion":{"text":"exact criterion"},
                 "kind":"exact acceptance checklist ID","checkbox":"unchecked",
                 "acceptanceLocator":{"id":ident,"indexFile":"docs/S1_ACCEPTANCE.md","indexLine":1,
                    "anchor":"s01-accept-"+ident.lower(),"anchorLine":1,"lastLine":3,"checklistCount":1,
                    "criterionBlockSha256":"a"*64}}
            exact=dict(card,task=task,records=[rec])
            self.assertIsNone(p.task_gate(row,exact))
            self.assertEqual(p.task_gate(dict(row,domain="functional"),exact),"CODE_READY_NEEDS_ACCEPTANCE_SCOPE")
            for bad in (dict(rec,kind="exact checklist ID"),dict(rec,acceptanceLocator={}),
                        dict(rec,acceptanceLocator=dict(rec["acceptanceLocator"],id="777")),
                        dict(rec,acceptanceLocator=dict(rec["acceptanceLocator"],anchor="s01-accept-other")),
                        dict(rec,acceptanceLocator=dict(rec["acceptanceLocator"],lastLine=1))):
                self.assertEqual(p.task_gate(row,dict(exact,records=[bad])),"CURRENT_EXACT_ACCEPTANCE_LOCATOR_UNRESOLVED")
            checked=dict(exact,task=dict(task,checkboxStates=["checked"]),records=[dict(rec,checkbox="checked")])
            self.assertEqual(p.task_gate(row,checked),"CHECKLIST_ALREADY_CHECKED_OR_AMBIGUOUS")
            self.assertEqual(p.task_gate(row,dict(exact,dirtyDocs=[rec["file"]])),"CURRENT_TODO_SNAPSHOT_INCOMPLETE_OR_DIRTY")
            self.assertEqual(p.task_gate(row,dict(exact,task=dict(task,id="R33"))),"CURRENT_EXACT_TASK_RECORD_UNRESOLVED")

    def test_incomplete_or_dirty_todo_cannot_propose(self):
        row=candidate(1)
        card=task_card(row)
        for changed in ({"truncated":True,"notes":["exact section details capped"]},
                        {"dirtyDocs":["docs/MASTER_TODO.md"]},
                        {"sourceDocsMissing":["docs/S1_START.md"]},
                        {"sectionDetails":None}):
            with self.subTest(changed=changed):
                self.assertEqual(p.task_gate(row,dict(card,**changed)),"CURRENT_TODO_SNAPSHOT_INCOMPLETE_OR_DIRTY")
        self.assertEqual(p.task_gate(row,dict(card,task=dict(card["task"],exactRecords=2))),
                         "CURRENT_EXACT_TASK_RECORD_UNRESOLVED")
        with tempfile.TemporaryDirectory() as name:
            root=Path(name).resolve()
            snap=p.snapshot_schema(root,raw([row]),HEAD,NOW)
            with patch.object(p,"read_task_cards",return_value={row["id"]:dict(card,truncated=True)}):
                def no_store(*args,**kwargs):
                    raise AssertionError("a held task must not load the graph")
                proof,identity=p.evidence_for(root,"cache",snap,store_factory=no_store)
            self.assertEqual(identity["mode"],"not-needed-task-gate")
            proposed,held=p.select_batch(snap,proof)
            self.assertFalse(proposed)
            self.assertEqual(held[0]["reason"],"CURRENT_TODO_SNAPSHOT_INCOMPLETE_OR_DIRTY")

    def test_card_chunks_and_pinned_snapshot_rejection(self):
        rows=[candidate(i) for i in range(1,8)]
        byid={r["id"]:task_card(r) for r in rows}
        calls=[]
        def batch(repo,task_id,limit,ids):
            self.assertIsNone(task_id)
            self.assertEqual(limit,8)
            calls.append(ids)
            return {"repoSha":HEAD,"count":len(ids),"sharedFields":["repoSha"],
                    "cards":[{k:v for k,v in byid[id].items() if k!="repoSha"} for id in ids]}
        with patch.object(p,"invoke_todo_card",side_effect=batch):
            result=p.read_task_cards(Path("."),HEAD,rows)
        self.assertEqual([len(c) for c in calls],[5,2])
        self.assertEqual(result,byid)
        with patch.object(p,"invoke_todo_card",return_value={"repoSha":"b"*40}):
            with self.assertRaisesRegex(p.Refusal,"TODO_SNAPSHOT_IDENTITY_MISMATCH"):
                p.read_task_cards(Path("."),HEAD,rows)

    def test_definition_positive_and_impact_within_scope(self):
        row=candidate(1,readPaths=["src/GmcSmeta.App/Other.cs"])
        sid=row["writeSymbols"][0]
        class Store:
            def query(self,name,args):
                if name=="definition":
                    return {"rows":[{"id":sid,"file":row["writePaths"][0]}],"truncated":False}
                return {"rows":[{"file":"src/GmcSmeta.App/Other.cs"}],"total":1,"indexed":True,"scope":"direct","truncated":False}
        self.assertTrue(p.semantic_scope(Store(),row)["ok"])
        self.assertEqual(p.semantic_scope(Store(),dict(row,readPaths=[]))["reason"],"DIRECT_IMPACT_OUTSIDE_CONFIRMED_SCOPE")
        self.assertEqual(p.semantic_scope(Store(),dict(row,writeSymbols=[]))["reason"],"NO_POSITIVE_SEMANTIC_SCOPE_EVIDENCE")
        class Truncated(Store):
            def query(self,name,args):
                result=super().query(name,args)
                if name=="impact":
                    result["truncated"]=True
                return result
        self.assertFalse(p.semantic_scope(Truncated(),row)["ok"])


class HighFanout(unittest.TestCase):
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory();self.addCleanup(self.temp.cleanup)
        self.root=Path(self.temp.name).resolve()
        self.files=[f"src/GmcSmeta.App/Fanout{i:02}.cs" for i in range(39)]
        self.row=candidate(1,readPaths=self.files)

    def store(self,impact=None):
        row=self.row;files=self.files
        value={"rows":[{"file":path} for path in files],"total":len(files),
               "scope":"direct","indexed":True,"truncated":False,"complete":False}
        if impact is not None:value=impact(value)
        class Store:
            def query(self,name,args):
                if name=="definition":
                    return {"rows":[{"id":args["symbol"],"file":row["writePaths"][0]}],"truncated":False}
                return value
        return Store()

    def test_exact_39_direct_files_and_known_extra_reads_accepted(self):
        row=dict(self.row,readPaths=self.files+["src/GmcSmeta.App/ExplicitContext.cs"])
        scoped=p.scope(self.root,row)
        self.assertEqual(len(scoped["readPaths"]),40)
        proof=p.semantic_scope(self.store(),scoped)
        self.assertTrue(proof["ok"]);self.assertEqual(proof["knownDirectConsumerFiles"],39)
        omitted=dict(row,readPaths=row["readPaths"][:-2]+row["readPaths"][-1:])
        self.assertEqual(p.semantic_scope(self.store(),p.scope(self.root,omitted))["reason"],"DIRECT_IMPACT_OUTSIDE_CONFIRMED_SCOPE")

    def test_missing_truncated_duplicate_or_over_limit_direct_rows_hold(self):
        invalid=[lambda v:dict(v,rows=v["rows"][:-1]),lambda v:dict(v,truncated=True),
                 lambda v:{k:x for k,x in v.items() if k!="total"},
                 lambda v:{k:x for k,x in v.items() if k!="truncated"},
                 lambda v:{k:x for k,x in v.items() if k!="indexed"},
                 lambda v:dict(v,total=True),lambda v:dict(v,total=p.MAX_DIRECT_IMPACT_FILES+1),
                 lambda v:dict(v,scope="transitive"),lambda v:dict(v,indexed=1),
                 lambda v:dict(v,rows=v["rows"][:-1]+[{"file":self.files[0].upper()}]),
                 lambda v:dict(v,rows=v["rows"][:-1]+[None]),lambda v:dict(v,rows=None)]
        for mutate in invalid:
            with self.subTest(case=invalid.index(mutate)):
                self.assertEqual(p.semantic_scope(self.store(mutate),self.row)["reason"],"DIRECT_IMPACT_INCOMPLETE_OR_UNAVAILABLE")

    def test_high_fanout_output_budget_holds_entire_batch(self):
        rows=[candidate(n,readPaths=[f"src/GmcSmeta.App/{n}-{i:02}-"+"x"*160+".cs" for i in range(50)]) for n in range(1,7)]
        request=raw(rows)
        self.assertLessEqual(len(json.dumps(request,separators=(",",":")).encode()),p.MAX_INPUT)
        with patch.object(p,"git",side_effect=[str(self.root),HEAD,HEAD]),patch.object(p,"evidence_for",return_value=(proof(rows),{"mode":"fixture-complete"})):
            result=p.plan_dispatch(self.root,"cache",request,now=NOW)
        self.assertEqual(result["status"],"HOLD");self.assertEqual(result["reason"],"OUTPUT_BUDGET")
        self.assertEqual(result["proposed"],[]);self.assertEqual(len(result["held"]),6)
        self.assertTrue(all(r["reason"]=="OUTPUT_BUDGET" for r in result["held"]))

    def test_read_cap_schema_and_late_overlap(self):
        from server import tool_spec,CLAIM_MAX_READ_PATHS,CLAIM_MAX_LARGE_READ_PATHS
        from index_store import MAX_LIMIT
        self.assertEqual(p.MAX_DIRECT_IMPACT_FILES,MAX_LIMIT)
        self.assertEqual(CLAIM_MAX_READ_PATHS,p.MAX_READ_PATHS)
        self.assertEqual(CLAIM_MAX_LARGE_READ_PATHS,p.MAX_LARGE_READ_PATHS)
        field=tool_spec("claims_acquire")["inputSchema"]["properties"]["candidate"]["properties"]["readPaths"]
        self.assertEqual(field["maxItems"],p.MAX_LARGE_READ_PATHS)
        self.assertEqual(p.MAX_READ_PATHS,p.MAX_DIRECT_IMPACT_FILES)
        full=[f"src/GmcSmeta.App/Bound{i:02}.cs" for i in range(p.MAX_READ_PATHS)]
        scoped=p.scope(self.root,dict(self.row,readPaths=full));self.assertEqual(len(scoped["readPaths"]),50)
        with self.assertRaisesRegex(p.Refusal,"MISSING_OR_UNBOUNDED_SCOPE"):
            p.scope(self.root,dict(self.row,readPaths=full+["src/GmcSmeta.App/TooMany.cs"]))
        late=p.scope(self.root,candidate(2,writePaths=[self.files[-1].upper()]))
        first=p.scope(self.root,self.row)
        self.assertEqual(p.conflict(first,late),"FILE_SCOPE_OVERLAP")
        self.assertEqual(p.conflict(late,first),"FILE_SCOPE_OVERLAP")
        self.assertIsNone(p.conflict(first,p.scope(self.root,candidate(2,readPaths=[self.files[-1]]))))


if __name__=="__main__":
    unittest.main()
