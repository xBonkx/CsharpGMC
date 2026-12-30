"""Synthetic exact git/gh responses. No network, build, database or dispatch."""
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import check_main as c


class Inputs:
    def __init__(self,root):
        self.root=root
        self.sha="a"*40
        self.local=self.sha
        self.base="b"*40
        self.remote=[self.sha,self.sha]
        self.blob=c.REVIEWED_BLOB
        self.origin="https://github.com/xBonkx/CsharpGMC.git"
        self.run={"databaseId":123,"workflowDatabaseId":9,"attempt":2,"headSha":self.sha,"headBranch":"main",
                  "status":"completed","conclusion":"success","event":"workflow_dispatch","workflowName":c.WORKFLOW_NAME}
        self.rows=[self.run.copy()]
        self.view=dict(self.run,jobs=[{"name":c.JOB_NAME,"status":"completed","conclusion":"success",
                        "steps":[{"name":n,"status":"completed","conclusion":"success"} for n in c.STEPS]}])
        self.gh_error=None
        self.diff="M\0docs/S1_START.md\0"
        self.ancestor=True
        self.ops=[]

    def execute(self,argv,**kwargs):
        self.ops.append(argv)
        def ok(x): return 0,x
        if argv[0]=="git":
            args=argv[4:]
            if args==["rev-parse","--show-toplevel"]:
                return ok(str(self.root)+"\n")
            if args==["remote","get-url","origin"]:
                return ok(self.origin+"\n")
            if args==["ls-remote","--exit-code","origin","refs/heads/main"]:
                val=self.remote.pop(0)
                if val is None:
                    return 1,""
                return ok(val+"\trefs/heads/main\n")
            if args==["rev-parse","--verify","HEAD"]:
                return ok(self.local+"\n")
            if args==["rev-parse","--verify",self.sha+":"+c.WORKFLOW]:
                return ok(self.blob+"\n")
            if args==["rev-parse","--verify",self.base+"^{commit}"]:
                return ok(self.base+"\n")
            if args==["merge-base","--is-ancestor",self.base,self.sha]:
                return (0 if self.ancestor else 1),""
            if args[:5]==["diff","--no-ext-diff","--no-textconv","--name-status","-z"]:
                return ok(self.diff)
        if argv[0]=="gh":
            if self.gh_error:
                raise c.Unknown(self.gh_error)
            if argv[1:3]==["run","list"]:
                assert "--workflow" in argv and argv[argv.index("--workflow")+1]=="csharp-build.yml"
                assert argv[argv.index("--commit")+1]==self.sha
                assert argv[argv.index("--branch")+1]=="main"
                assert argv[-2:]==["--repo",c.REPO]
                return ok(json.dumps(self.rows))
            if argv[1:3]==["run","view"]:
                assert argv[3]==str(self.run["databaseId"])
                return ok(json.dumps(self.view))
        raise AssertionError("unexpected command: "+repr(argv))


class CheckTests(unittest.TestCase):
    def setUp(self):
        self.tmp=tempfile.TemporaryDirectory()
        self.input=Inputs(Path(self.tmp.name).resolve())

    def tearDown(self):
        self.tmp.cleanup()

    def check(self,base=None,query_ci=True):
        with patch.object(c,"run",side_effect=self.input.execute):
            r=c.check_main(self.input.root,base,query_ci=query_ci)
        self.assertEqual(r["release"],"NOT_REQUESTED")
        self.assertEqual(r["liveAcceptance"],"NOT_VERIFIED")
        self.assertIsNone(r["buildCounters"])
        self.assertIsNone(r["testCounters"])
        self.assertEqual(r["writes"],0)
        return r

    def test_exact_safe_ci_pass(self):
        r=self.check(self.input.base)
        self.assertEqual(r["status"],"SAFE_CI_PASS")
        self.assertEqual(r["headSha"],self.input.sha)
        self.assertEqual(r["recheckedMainSha"],self.input.sha)
        self.assertEqual(r["ci"]["attempt"],2)
        self.assertEqual(len(r["ci"]["requiredSteps"]),10)
        self.assertEqual(r["changeScope"]["classification"],"DOC_ONLY_STILL_REQUIRE_EXACT_CI")
        self.assertTrue(r["changeScope"]["requiresExactShaEvidence"])

    def test_missing_skipped_or_failed_step_no_success(self):
        self.input.view["jobs"][0]["steps"][1]["conclusion"]="skipped"
        self.assertEqual(self.check()["status"],"UNKNOWN_CI_STEPS")

    def test_workflow_changed_refuses_even_green(self):
        self.input.blob="c"*40
        self.assertEqual(self.check()["status"],"UNKNOWN_WORKFLOW")
        self.assertFalse(any(row[0]=="gh" for row in self.input.ops))

    def test_main_advanced_after_success_stale(self):
        self.input.remote=[self.input.sha,"d"*40]
        r=self.check()
        self.assertEqual(r["status"],"STALE_MAIN_MOVED")
        self.assertEqual(r["ci"]["status"],"SAFE_CI_PASS")
        self.assertNotEqual(r["headSha"],r["recheckedMainSha"])

    def test_remote_unavailable_and_recheck(self):
        self.input.remote=[None]
        self.assertEqual(self.check()["status"],"UNKNOWN_REMOTE_MAIN")
        self.input.remote=[self.input.sha,None]
        self.assertEqual(self.check()["status"],"UNKNOWN_REMOTE_RECHECK")

    def test_latest_pending_or_cancelled_not_green(self):
        for state,conclusion,expected in [("in_progress","","PENDING"),("completed","cancelled","CANCELLED"),
                                           ("completed","failure","FAILED")]:
            with self.subTest(state=expected):
                self.input.remote=[self.input.sha,self.input.sha]
                self.input.view.update(status=state,conclusion=conclusion)
                self.input.rows=[dict(self.input.run,databaseId=122),
                                 dict(self.input.run,status=state,conclusion=conclusion)]
                self.assertEqual(self.check()["status"],expected)

    def test_stale_mismatched_sha_event_attempt(self):
        self.input.rows[0]["headSha"]="0"*40
        self.assertEqual(self.check()["status"],"STALE_OR_MISMATCHED_RUN")
        self.input.remote=[self.input.sha,self.input.sha]
        self.input.rows=[self.input.run.copy()]
        self.input.view["attempt"]=3
        self.assertEqual(self.check()["status"],"STALE_OR_MISMATCHED_RUN")

    def test_gh_missing_and_empty(self):
        self.input.gh_error="GH_NOT_FOUND"
        self.assertEqual(self.check()["ci"]["reason"],"GH_NOT_FOUND")
        self.input.remote=[self.input.sha,self.input.sha]
        self.input.gh_error=None
        self.input.rows=[]
        self.assertEqual(self.check()["status"],"NOT_RUN")

    def test_rename_release_and_unknown_path_never_skip(self):
        self.input.diff="R100\0README.md\0RELEASE_VERSION\0M\0unknown.bin\0"
        r=self.check(self.input.base)
        self.assertIn("release-policy",r["changeScope"]["categories"])
        self.assertIn("other-unknown",r["changeScope"]["categories"])
        self.assertIn("README.md",r["changeScope"]["paths"])
        self.assertTrue(r["changeScope"]["requiresExactShaEvidence"])

    def test_nonancestor_no_diff_claim(self):
        self.input.ancestor=False
        r=self.check(self.input.base)
        self.assertEqual(r["changeScope"]["classification"],"UNKNOWN")
        self.assertEqual(r["changeScope"]["reason"],"ANCESTRY_NOT_ESTABLISHED")

    def test_unexpected_origin_no_remote_request(self):
        self.input.origin="https://example.com/other.git"
        self.assertEqual(self.check()["reason"],"ORIGIN_NOT_EXPECTED_GITHUB_REPO")
        self.assertFalse(any("ls-remote" in row for row in self.input.ops))

    def test_no_ci_does_not_dispatch(self):
        self.assertEqual(self.check(query_ci=False)["status"],"CI_NOT_REQUESTED")
        self.assertFalse(any(row[0]=="gh" for row in self.input.ops))


if __name__=="__main__":
    unittest.main()
