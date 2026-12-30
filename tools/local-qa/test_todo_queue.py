"""Focused parser and committed-queue contracts (no product/test-stand execution)."""
from pathlib import Path
import unittest
from todo_queue import read_master, read_groups, summarize, pinned_summary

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
