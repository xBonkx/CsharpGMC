"""Read-only dashboard projection, filtering markup, redaction and safe refresh."""
from pathlib import Path
import tempfile
import unittest
import dashboard as d


def row(id,state="ACTIVE_REPORTED",key=None,parent=None):
    return {"key":key or "project:"+id,"id":id,"parentKey":parent,"state":state,"priorities":["P1"],
            "reportedStatuses":["PARTIAL"],"roles":["execution"],"source":{"file":"docs/TODO.md","line":1},
            "criterionPreview":"<script>evil()</script>","criterionClipped":False}


def snapshot(rows):
    return {"repoSha":"a"*40,"coverage":"REVIEW_REQUIRED","dirtyDocs":[],"coverageIssues":[{"file":"docs/TODO.md","line":2,"reason":"unresolved"}],
            "masterFour":{"open":2},"sourceCount":1,"countBoundary":"do not sum parents and children","rows":rows}


def claim(id):
    return {"id":id,"owner":"pc1","domain":"functional","claimId":"a"*32,"writePaths":["src/A.cs"],"readPaths":[],"writeMechanisms":["queue"],"readMechanisms":[],"writeSymbols":[],"readSymbols":[],"scopeConfirmed":True}


class DashboardTests(unittest.TestCase):
    def test_join_only_actual_exact_related_claim_not_fake_availability(self):
        rows=[row("BUG-1"),row("BUG-1.1",parent="project:BUG-1"),row("CHILD-01",parent="project:BUG-1"),row("BUG-2"),row("BUG-3","CONFLICT"),row("F01","FUTURE"),row("01",key="s1-step:01"),row("01",key="s1-acceptance:01")]
        result=d.join(snapshot(rows),[claim("BUG-1")],"a"*40,"github.com/xbonkx/csharpgmc")
        actual={r["key"]:r["claimState"] for r in result["rows"]}
        self.assertEqual(actual,{"project:BUG-1":"HELD_EXACT","project:BUG-1.1":"HELD_RELATED","project:CHILD-01":"HELD_RELATED","project:BUG-2":"UNCLAIMED_ID_ONLY","project:BUG-3":"STATUS_CONFLICT","project:F01":"NOT_ACTIVE_QUEUE","s1-step:01":"ID_AMBIGUOUS_REVIEW","s1-acceptance:01":"ID_AMBIGUOUS_REVIEW"})
        self.assertEqual(result["claimsCount"],1)
        self.assertEqual(result["inventoryCoverage"],"REVIEW_REQUIRED")
        self.assertFalse(result["executionAllowed"] or any(r["dispatchAllowed"] for r in result["rows"]))
        self.assertIn("reservations only",result["agentTelemetry"])
    def test_total_canonical_active_leaves_independent_of_claims(self):
        rows=[row("BUG-1"),row("BUG-1.1",parent="project:BUG-1"),
              row("BUG-1.1.1",parent="project:BUG-1.1"),row("BUG-2","OPEN_CHECKLIST"),
              row("01","ACCEPTANCE_PENDING",key="s1-acceptance:01"),
              row("01",key="s1-step:01"),row("F01","FUTURE"),row("D1","DEFERRED"),
              row("C1","CONFLICT"),row("U1","UNKNOWN"),row("U2","OPEN_STATUS_UNRESOLVED"),
              row("C2","CHECKED_NOT_ACCEPTED")]
        expected={"total":5,"work":4,"acceptance":1,"aggregateParentsExcluded":2,"unresolvedOpen":1}
        for claims in ([],[claim("BUG-1")]):
            result=d.join(snapshot(rows),claims,"a"*40,"repo")
            self.assertEqual(result["activeTotals"],expected)
            self.assertIn('<div class="card total"><strong>5</strong>',d.render(result,15))
            del result["activeTotals"]
            self.assertIn('<div class="card total"><strong>5</strong>',d.render(result,15))

    def test_html_safe_content_controls_and_staleness(self):
        result=d.join(snapshot([row("BUG-1"),row("BUG-2")]),[claim("BUG-1")],"a"*40,"repo")
        doc=d.render(result,15)
        self.assertTrue(doc.startswith(d.MARKER))
        self.assertIn("REVIEW_REQUIRED",doc);self.assertIn("src/A.cs",doc);self.assertIn("pc1",doc)
        self.assertIn("&lt;script&gt;evil()&lt;/script&gt;",doc);self.assertNotIn("<script>evil()",doc)
        self.assertIn('id="q"',doc);self.assertIn('id="state"',doc);self.assertIn('id="priority"',doc);self.assertIn('id="role"',doc)
        self.assertIn('http-equiv="refresh" content="15"',doc);self.assertIn('id="freshness"',doc)
        self.assertIn("sha256-"+d.CSP,doc);self.assertNotIn("Authorization",doc)
        stale=d.render({"status":"HOLD","reason":"<bad>","repoSha":"a"*40},15)
        self.assertIn("&lt;bad&gt;",stale);self.assertNotIn("BUG-1",stale)
    def test_atomic_private_refresh_and_refuse_user_file(self):
        with tempfile.TemporaryDirectory() as home:
            path=Path(home)/"view.html"
            result=d.join(snapshot([row("BUG-1")]),[],"a"*40,"repo")
            self.assertEqual(d.view_loop(lambda:result,path,once=True)["status"],"DASHBOARD_COMPLETE")
            self.assertIn("BUG-1",path.read_text(encoding="utf-8"))
            hold={"status":"HOLD","reason":"SERVICE_UNAVAILABLE"}
            self.assertEqual(d.view_loop(lambda:hold,path,once=True)["status"],"HOLD")
            self.assertNotIn("BUG-1",path.read_text(encoding="utf-8"))
            other=Path(home)/"notes.html";other.write_text("user notes",encoding="utf-8")
            with self.assertRaisesRegex(ValueError,"non-dashboard"):
                d.write_view(other,d.render(result,15))
            self.assertEqual(other.read_text(encoding="utf-8"),"user notes")


if __name__=="__main__": unittest.main()
