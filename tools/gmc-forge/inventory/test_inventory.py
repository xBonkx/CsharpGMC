"""Exact source fixtures. No product, SQL, claims or Roslyn execution."""
from pathlib import Path
import unittest
from unittest.mock import patch

import inventory as q

HEADER="| ID | P | Задача | Статус | Доказательство | Остаток |"
MASTER="\n".join("## "+section+"\n"+HEADER+"\n| ["+id+"](Profile.md) | P1 | criterion | "+state+" | proof | residual |" for section,id,state in (
 ("Визуальный паритет","QA-01","PARTIAL"),("Быстродействие","PERF-01","CODE READY"),("Контекстные меню","CTX-01","BLOCKED"),("Функциональные дефекты","BUG-01","DONE")))
EXEC="""| ID | Приоритет | Тип | Конкретный пакет | Критерий окончания | Статус | Evidence / агент |
| QA-01.01 | P1 | C | package | criterion | PARTIAL | proof |
"""
ACCEPT="""| ID (исходная строка MASTER) | P | Задача | Остаток приёмки из MASTER | Статус | Evidence / агент |
| [QA-01](MASTER_TODO.md#L1) | P1 | criterion | verify | CODE READY | proof |
"""
FORGE="""## Активно
| ID | P | Задача и критерий | Статус |
| DEV-TEST-STAND-02 | P0 | receipt `PASS|1248|2`; Остаток: native | IN PROGRESS |
"""
START="""- [ ] **№02.** Parent
- [ ] 02.4 parent substep [R12](#r12)
  - [ ] anonymous exact check
- [ ] 02.4a suffix detail
"""
SQL="""- [S-1.01 · inventory](S1_SQL_1.md#sql-01)"""
SQL1="""| ID | Подзадача | Результат и критерий закрытия | Зависит от | Статус |
| SQL-CONCUR-01.01 | <a id="sql-01"></a> inventory | exact | SQL-CONCUR-01.02 | PARTIAL |
"""
ACCEPT_INDEX="""- <a id="s01-accept-500"></a>[№500 · R60.06](S1_ACCEPT_500.md#s01-accept-500)
- <a id="s01-accept-501"></a>[№501 · R03](S1_ACCEPT_500.md#s01-accept-501)
- <a id="s01-accept-502"></a>[№502 · R04](S1_ACCEPT_500.md#s01-accept-502)
"""
ACCEPT_DETAIL="""- [ ] R60.06 **(№500)** <a id="s01-accept-500"></a> — **P2** · exact acceptance
<a id="s01-accept-501"></a>
- [x] old check
<a id="s01-accept-502"></a>
See [history](https://example.invalid/completed.md).
"""


class FakePinned:
    sha="a"*40
    root=Path(".")
    docs={q.MASTER:MASTER,q.EXEC:EXEC,q.ACCEPT:ACCEPT,q.FORGE:FORGE,q.START:START,q.SQL:SQL,
          q.SQL_DOCS[0]:SQL1,q.S1_ACCEPT:ACCEPT_INDEX,q.ACCEPT_DOCS[0]:ACCEPT_DETAIL,
          q.MAP:"[new task](UNCLASSIFIED_TODO.md)","docs/S1_FUTURE_FEATURES.md":"- [ ] **F01 (new).** future only"}
    def __init__(self,*_): self.head=self.sha
    def blob(self,sha,path):
        assert sha==self.sha
        return self.docs[path].splitlines() if path in self.docs else None
    def dirty(self,paths): return {q.START}
    def git(self,*_): return self.head


class InventoryTests(unittest.TestCase):
    def test_shared_parser_balanced_code_and_escape(self):
        self.assertEqual(q.cell_list(r"| DEV-01 | P1 | `PASS|2|3` and \| | PARTIAL |"),["DEV-01","P1",r"`PASS|2|3` and \|","PARTIAL"])
        self.assertEqual(q.cell_list("| A | ``literal ` | still code`` | B |"),["A","``literal ` | still code``","B"])
        self.assertEqual(q.cell_list("| A | `unmatched | B |"),["A","`unmatched","B"])
        rows,issues=q.tables(q.FORGE,FORGE.splitlines(),"forge")
        self.assertEqual(issues,[]);self.assertEqual(rows[0]["id"],"DEV-TEST-STAND-02")
        self.assertEqual(rows[0]["remainder"],"Остаток: native")
    def test_inventory_identity_authorities_conflicts_no_automatic_completion(self):
        with patch.object(q,"Pinned",FakePinned): data=q.assemble("ignored")
        tasks={r["key"]:r for r in data["tasks"]}
        self.assertEqual(data["repoSha"],FakePinned.sha)
        self.assertEqual(data["masterFour"],{"all":4,"open":3})
        self.assertEqual(tasks["project:QA-01"]["state"],"CONFLICT")
        self.assertEqual(len(tasks["project:QA-01"]["records"]),2)
        self.assertEqual(tasks["project:QA-01.01"]["parentKey"],"project:QA-01")
        self.assertNotIn("project:BUG-01",tasks)
        self.assertEqual(tasks["future:F01"]["state"],"FUTURE")
        self.assertEqual(tasks["s1-step:02.4"]["parentKey"],"s1-step:02")
        self.assertEqual(tasks["s1-step:02.4"]["records"][0]["anonymousSubtasks"],[{"line":3,"text":"- [ ] anonymous exact check"}])
        self.assertIn("s1-step:02.4A",tasks)
        self.assertEqual(tasks["s1-acceptance:500"]["state"],"ACCEPTANCE_PENDING")
        self.assertEqual(tasks["s1-acceptance:501"]["state"],"CHECKED_NOT_ACCEPTED")
        self.assertNotIn("s1-acceptance:502",tasks) # unresolved, not counted as accepted/active
        self.assertTrue(any(x.get("id")=="502" for x in data["coverageIssues"]))
        sql=tasks["project:SQL-CONCUR-01.01"]["records"][0]
        self.assertEqual(sql["alias"],"S-1.01")
        self.assertEqual(sql["dependencies"],"SQL-CONCUR-01.02")
        self.assertEqual(data["coverage"],"REVIEW_REQUIRED")
        self.assertIn(q.START,data["dirtyDocs"])
        self.assertFalse(data["workingTreeAudited"] or data["executionAllowed"])
        self.assertTrue(any(x.get("target")=="docs/UNCLASSIFIED_TODO.md" for x in data["coverageIssues"]))
        self.assertFalse(any(t["dispatchAllowed"] for t in tasks.values()))
        summary=q.summary(data,2)
        self.assertTrue(summary["sampleTruncated"])
        self.assertEqual(summary["sample"][0]["key"],"project:QA-01")
    def test_HEAD_must_remain_exact(self):
        class Changed(FakePinned):
            def git(self,*_): return "b"*40
        with patch.object(q,"Pinned",Changed),self.assertRaisesRegex(ValueError,"HEAD changed"):
            q.assemble("ignored")
    def test_malformed_and_ambiguous_ID_records_visible(self):
        rows,issues=q.tables(q.FORGE,(FORGE+"| DEV-03 | P0 | malformed | EXTRA | PARTIAL |").splitlines(),"forge")
        self.assertEqual(len(rows),1);self.assertEqual(len(issues),1)
        rows,issues=q.accept_index(q.S1_ACCEPT,ACCEPT_INDEX.splitlines(),{q.ACCEPT_DOCS[0]:(ACCEPT_DETAIL+"<a id=\"s01-accept-500\"></a>").splitlines()})
        self.assertTrue(any(x.get("id")=="500" for x in issues))
        self.assertFalse(any(r["id"]=="500" for r in rows))


    def test_inventory_and_card_share_exact_locators_and_fail_closed_boundaries(self):
        from context_pack import acceptance_locators
        blobs={q.ACCEPT_DOCS[0]:ACCEPT_DETAIL.splitlines()}
        locators,issues,ids=acceptance_locators(ACCEPT_INDEX.splitlines(),blobs)
        records,oldissues=q.accept_index(q.S1_ACCEPT,ACCEPT_INDEX.splitlines(),blobs)
        self.assertEqual(issues,oldissues)
        self.assertEqual([(r["id"],r["line"],r["criterion"],r["checkbox"]) for r in locators],
                         [(r["id"],r["source"]["line"],r["criterion"],r["checkbox"]) for r in records])
        self.assertEqual(set(ids),{"500","501","502"})
        self.assertEqual([r["id"] for r in records],["500","501"])
        malformed=ACCEPT_INDEX+'- <a id="s01-accept-500"></a>[№500](Wrong.md#s01-accept-500)\n'
        _,bad,_=acceptance_locators(malformed.splitlines(),blobs)
        self.assertTrue(any(x["id"]=="500" and x["reason"]=="malformed acceptance index link" for x in bad))


if __name__=="__main__": unittest.main()
