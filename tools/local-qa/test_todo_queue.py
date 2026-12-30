"""Focused parser and committed-queue contracts (no product/test-stand execution)."""
from pathlib import Path
import unittest
from todo_queue import read_master, read_groups, summarize, pinned_summary, audit_master_totals, audit_queue_coverage

MASTER="""## Визуальный паритет
| [QA-01](QA.md) | P1 | Ready | CODE READY | evidence | check WPF |
| [QA-02](QA.md) | P0 | Fix | PARTIAL | evidence | native guard |
## Быстродействие
| [PERF-01](PERF.md) | P0 | Held | BLOCKED | evidence | waiting |
| [PERF-02](PERF.md) | P1 | Work | NOT STARTED | evidence | profile |
## Контекстные меню
| [CTX-01](CTX.md) | P0 | Current | IN PROGRESS | evidence |  |
## Функциональные дефекты
| [BUG-01](BUG.md) | P2 | Done | DONE | evidence |  |
"""
GROUPS="""## Очередь совместной приёмки
### 1. Sample (3)
[QA-01](MASTER_TODO.md#L1), [QA-02](MASTER_TODO.md#L2), [PERF-01](MASTER_TODO.md#L3)
### 2. Other (3)
[PERF-02](MASTER_TODO.md#L4), [CTX-01](MASTER_TODO.md#L5), [BUG-01](MASTER_TODO.md#L6)
"""

class Root:
    root=Path(".")
    sha="a"*40
    head=sha
    def blob(self,sha,path):
        assert sha==self.sha
        return {"docs/MASTER_TODO.md":MASTER.splitlines(),
                "docs/EXECUTION_TODO_20261128.md":GROUPS.splitlines()}.get(path)
    def dirty(self,paths): return {"docs/MASTER_TODO.md"}
    def git(self,root,*args): return self.head

class QueueTests(unittest.TestCase):
    def test_existing_acceptance_remains_separate(self):
        rows,groups=read_master(MASTER),read_groups(GROUPS)
        acceptance=summarize(rows,groups)
        development=summarize(rows,groups,mode="development")
        self.assertEqual(acceptance["counts"],development["counts"])
        self.assertEqual(acceptance["open"],5)
        self.assertEqual([x["id"] for x in acceptance["groups"][0]["candidates"]],["QA-01"])
        self.assertEqual([x["id"] for x in development["groups"][0]["candidates"]],["QA-02"])
        self.assertEqual([x["id"] for x in development["groups"][1]["candidates"]],["CTX-01"])
        self.assertEqual(development["groups"][1]["candidateFamily"],"CTX")
        self.assertEqual(development["groups"][1]["eligibleFamilies"],{"CTX":1,"PERF":1})
        filtered=summarize(rows,groups,"PERF",mode="development")
        self.assertEqual([x["id"] for x in filtered["groups"][1]["candidates"]],["PERF-02"])
        self.assertNotIn("PERF-01",[c["id"] for g in development["groups"] for c in g["candidates"]])
    def test_unmapped_candidate_modes_and_coverage(self):
        master=MASTER.replace("## Быстродействие", "| [QA-03](QA.md) | P1 | Ready | CODE READY | evidence | check |\n## Быстродействие")
        master=master.replace("## Контекстные меню", "| [PERF-03](PERF.md) | P0 | Fix | PARTIAL | evidence | profile |\n## Контекстные меню")
        groups=GROUPS+"[CTX-99](MASTER_TODO.md#L7)\n"
        rows,parsed=read_master(master),read_groups(groups)
        dev=summarize(rows,parsed,mode="development")
        accept=summarize(rows,parsed,mode="acceptance")
        self.assertEqual(dev["unmapped"],["PERF-03","QA-03"])
        self.assertEqual(dev["unmappedCandidates"],[{"id":"PERF-03","priority":"P0","status":"PARTIAL"}])
        self.assertEqual(accept["unmappedCandidates"],[{"id":"QA-03","priority":"P1","status":"CODE READY"}])
        self.assertEqual(summarize(rows,parsed,"QA",mode="development")["unmappedCandidateCount"],0)
        coverage=audit_queue_coverage(master,groups,1)
        self.assertEqual(coverage["status"],"REVIEW_REQUIRED")
        self.assertEqual(coverage["counts"],{"groups":2,"open":7,"mappedOpen":5,"unmappedOpen":2,"unknownGroupIds":1,"closedMapped":1})
        self.assertEqual(coverage["unmappedOpen"],dev["unmappedCandidates"])
        self.assertEqual(coverage["unknownGroupIds"],["CTX-99"])
        self.assertEqual(coverage["closedMapped"],["BUG-01"])
        self.assertTrue(coverage["truncated"])
        self.assertFalse(coverage["executionAllowed"] or coverage["currentPass"])
        clean=audit_queue_coverage(MASTER,GROUPS.replace(", [BUG-01](MASTER_TODO.md#L6)",""))
        self.assertEqual(clean["status"],"COVERAGE_COMPLETE")
        with self.assertRaises(ValueError):
            audit_queue_coverage(MASTER,GROUPS+"[QA-01](MASTER_TODO.md#L1)")

    def test_exact_master_aggregate_mirrors(self):
        mirrors="""**Открыто 5, из них 1 CODE READY и 4 в других статусах.** Current.
| Источник | Всего | UNVERIFIED | PARTIAL | CODE READY | DONE | NOT STARTED | BLOCKED | IN PROGRESS | DUPLICATE | N/A |
|---|---|---|---|---|---|---|---|---|---|---|
| **Всего** | 6 | 0 | 1 | 1 | 1 | 1 | 1 | 1 | 0 | 0 |
| Раздел | P0 открыто | P1 открыто | P2 открыто | Осталось |
|---|---|---|---|---|
| **Всего** | 3 | 2 | 0 | 5 |

"""
        # Separate tables exactly as they are written in MASTER.
        mirrors=mirrors.replace("| 1 | 1 | 0 | 0 |\n| Раздел","| 1 | 1 | 0 | 0 |\n\n| Раздел")
        result=audit_master_totals(mirrors+MASTER)
        self.assertEqual(result["checked"],17)
        self.assertFalse(result["issues"])
        wrong=mirrors.replace("Открыто 5","Открыто 9").replace("| **Всего** | 3 | 2 | 0 | 5 |","| **Всего** | 4 | 2 | 0 | 5 |")
        findings=audit_master_totals(wrong+MASTER)["issues"]
        self.assertEqual({i["field"] for i in findings},{"open_summary.open","priority_total.P0 открыто"})
        self.assertEqual(audit_master_totals(MASTER)["absent"],3)

    def test_section_mirrors_detect_compensating_stale_counts(self):
        rows = """**Открыто 5, из них 1 CODE READY и 4 в других статусах.** Current.
| Источник | Всего | UNVERIFIED | PARTIAL | CODE READY | DONE | NOT STARTED | BLOCKED | IN PROGRESS | DUPLICATE | N/A |
|---|---|---|---|---|---|---|---|---|---|---|
| [UI_VISUAL_TODO_20261124.md](UI_VISUAL_TODO_20261124.md) | 2 | 0 | 1 | 1 | 0 | 0 | 0 | 0 | 0 | 0 |
| [PERFORMANCE_TODO_20261124.md](PERFORMANCE_TODO_20261124.md) | 2 | 0 | 0 | 0 | 0 | 1 | 1 | 0 | 0 | 0 |
| [CONTEXT_MENU_TODO_20261124.md](CONTEXT_MENU_TODO_20261124.md) | 1 | 0 | 0 | 0 | 0 | 0 | 0 | 1 | 0 | 0 |
| [FUNCTIONAL_BUG_TODO_20261124.md](FUNCTIONAL_BUG_TODO_20261124.md) | 1 | 0 | 0 | 0 | 1 | 0 | 0 | 0 | 0 | 0 |
| **Всего** | 6 | 0 | 1 | 1 | 1 | 1 | 1 | 1 | 0 | 0 |

| Раздел | P0 открыто | P1 открыто | P2 открыто | Осталось |
|---|---|---|---|---|
| Визуальный паритет | 1 | 1 | 0 | 2 |
| Быстродействие | 1 | 1 | 0 | 2 |
| Контекстные меню | 1 | 0 | 0 | 1 |
| Функциональные дефекты | 0 | 0 | 0 | 0 |
| **Всего** | 3 | 2 | 0 | 5 |

"""
        result=audit_master_totals(rows+MASTER)
        self.assertEqual((result["checked"],result["absent"],result["unverified"],result["issues"]),(73,0,0,[]))
        wrong=rows.replace("| 2 | 0 | 1 | 1 | 0 | 0 | 0 | 0 | 0 | 0 |", "| 2 | 0 | 0 | 1 | 0 | 1 | 0 | 0 | 0 | 0 |")
        wrong=wrong.replace("| 2 | 0 | 0 | 0 | 0 | 1 | 1 | 0 | 0 | 0 |", "| 2 | 0 | 1 | 0 | 0 | 0 | 1 | 0 | 0 | 0 |")
        wrong=wrong.replace("| Визуальный паритет | 1 | 1 | 0 | 2 |", "| Визуальный паритет | 0 | 2 | 0 | 2 |")
        wrong=wrong.replace("| Быстродействие | 1 | 1 | 0 | 2 |", "| Быстродействие | 2 | 0 | 0 | 2 |")
        findings=audit_master_totals(wrong+MASTER)["issues"]
        self.assertEqual({i["field"] for i in findings},{
            f"status_section.{source}.{field}" for source in ("UI_VISUAL_TODO_20261124.md","PERFORMANCE_TODO_20261124.md")
            for field in ("PARTIAL","NOT STARTED")
        } | {
            f"priority_section.{section}.{field}" for section in ("Визуальный паритет","Быстродействие")
            for field in ("P0 открыто","P1 открыто")
        })
        self.assertEqual(len(findings),8)
        row="| Визуальный паритет | 1 | 1 | 0 | 2 |"
        duplicate=audit_master_totals(rows.replace(row,row+"\n"+row)+MASTER)
        self.assertEqual((duplicate["checked"],duplicate["unverified"],duplicate["issues"]),(69,1,[]))
        missing=audit_master_totals(rows.replace(row+"\n", "")+MASTER)
        self.assertEqual((missing["checked"],missing["absent"],missing["issues"]),(69,1,[]))
        malformed=audit_master_totals(rows.replace(row,row.replace("| 1 |", "| ? |",1))+MASTER)
        self.assertEqual((malformed["checked"],malformed["unverified"],malformed["issues"]),(69,1,[]))

    def test_pinned_overview_and_group_detail(self):
        root=Root()
        overview=pinned_summary(root)
        self.assertFalse(overview["workingTreeAudited"])
        self.assertFalse(overview["executionAllowed"])
        self.assertEqual(overview["dirtyDocs"],["docs/MASTER_TODO.md"])
        self.assertEqual(overview["repoSha"],root.sha)
        found=overview["groups"][0]["candidates"][0]
        self.assertEqual(found,{"id":"QA-02","priority":"P0","status":"PARTIAL"})
        group=pinned_summary(root,"development",1)
        self.assertTrue(group["detailsIncluded"])
        self.assertEqual(group["groups"][0]["candidates"][0]["remaining"],"native guard")
        self.assertEqual(len(group["groups"]),1)
        root.head="b"*40
        with self.assertRaisesRegex(ValueError,"HEAD changed"):
            pinned_summary(root)
    def test_invalid_mode_group_family_and_missing_doc(self):
        root=Root()
        for kwargs in ({"mode":"unknown"},{"group":True},{"group":3},{"requested_family":"../secret"}):
            with self.assertRaises(ValueError): pinned_summary(root,**kwargs)
        root.blob=lambda *args:None
        with self.assertRaisesRegex(ValueError,"TODO source"):
            pinned_summary(root)

if __name__=="__main__":
    unittest.main()
