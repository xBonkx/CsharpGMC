"""Focused fixtures for the card extension, no product build or SQL."""
import json
from pathlib import Path
import subprocess
import tempfile
import unittest

from context_pack import context_pack
from routes import MAX_JSON


class PackTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.tmp=tempfile.TemporaryDirectory()
        cls.repo=r=Path(cls.tmp.name)
        docs=r/"docs"
        app=r/"src/GmcSmeta.App"
        docs.mkdir(parents=True)
        app.mkdir(parents=True)
        (r/"AGENTS.md").write_text(
            "# Rules\n- Сверить свежий main перед кодом.\n- Рабочую БД не открывать.\n"
            "- **GMC Forge** — отделить инструменты и переиспользовать индекс.\n"
            "- Быстрый ввод — правило без дублей.\n- unrelated secret-looking fixture not relevant\n",encoding="utf-8")
        (docs/"PROJECT_RULES.md").write_text(
            "## S‑01\n### Реализация\n- Переиспользовать прежние расчёты и SQL.\n"
            "### Передача\nПеред сменой статуса нужна приёмка.\n"
            "## Архитектура\nnot applicable unrelated rule\n",encoding="utf-8")
        (docs/"DEVTOOLS_TODO.md").write_text(
            "## Активно\n| ID | P | Задача и критерий | Статус |\n|---|---|---|---|\n"
            "| DEV-CONTEXT-06 | P0 | indexed context | IN PROGRESS |\n"
            "| DEV-CONTEXT-060 | P2 | not same ID | DONE |\n",encoding="utf-8")
        (docs/"MASTER_TODO.md").write_text(
            "## Active\n| ID | P | Задача | Статус | Доказательство | Остаток | Зависимости |\n|---|---|---|---|---|---|---|\n"
            "| DEV-TEST-02 | P1 | exact acceptance criterion | CODE READY | [previous run](evidence/old.md) | live pending | [DEV-CONTEXT-06](DEVTOOLS_TODO.md) |\n"
            "| R34 | P2 | contradictory task | DONE | [old proof](example.md) | none | — |\n"
            "| R35 | P1 | path mention | NOT STARTED | — | — | — |\n",encoding="utf-8")
        (docs/"S1_START.md").write_text(
            "## Tasks\n### R33 · movement\n- [ ] R33 **(№022)** — **P2** (исходно P1) — Ввод результата, DoReturn\n- [ ] R33.01 child\nОстаток: typed receipt missing\n### Other\n"
            "- [x] R32 — checked marker not acceptance\n"
            "| ID | P | Задача | Статус |\n|---|---|---|---|\n| R34 | P2 | conflict | BLOCKED |\n"
            "## History\n- R404 historical DONE link, no actual row\n",encoding="utf-8")
        (app/"Window.xaml").write_text(
            '<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" '
            'xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Class="Example.View">'
            '<Button Content="Ввод результата" Click="DoReturn"/></Window>',encoding="utf-8")
        (app/"Window.cs").write_text("class View {}",encoding="utf-8")
        def git(*args):
            return subprocess.check_output(["git","-C",str(r),*args],stdin=subprocess.DEVNULL,stderr=subprocess.DEVNULL).decode().strip()
        git("init","-q")
        git("add","--","src","docs","AGENTS.md")
        git("-c","user.name=fixture","-c","user.email=fixture@localhost","-c","commit.gpgsign=false","commit","-qm","fixture")
        cls.sha=git("rev-parse","HEAD")
        # No uncommitted rules or task records may masquerade as committed evidence.
        (r/"AGENTS.md").write_text("- Сверить свежий main (modified) uncommitted rules",encoding="utf-8")
        cls.index={"repoSha":cls.sha,"definitions":[dict(id="r",name="DoReturn",kind="Method",
                       assembly="GMC-Smeta-Next",container="Example.View",file="src/GmcSmeta.App/Window.cs",line=1),
                   dict(id="save",name="Save",kind="Method",assembly="GmcSmeta.Core",container="GmcSmeta.Core.SqlStore",
                        file="src/GmcSmeta.Core/Store.cs",line=1)],
                   "calls":[dict(callerId="r",calleeId="save",file="src/GmcSmeta.App/Window.cs",line=1,kind="invocation")],
                   "references":[]}

    @classmethod
    def tearDownClass(cls):
        cls.tmp.cleanup()

    def pack(self,task,limit=20):
        result=context_pack(self.repo,self.index,task,limit)
        self.assertEqual(result["repoSha"],self.sha)
        self.assertFalse(result["task"]["acceptanceVerified"])
        self.assertLessEqual(len(json.dumps(result,ensure_ascii=False,separators=(",",":")).encode()),MAX_JSON)
        return result

    def test_exact_forge_task_and_relevant_rules(self):
        r=self.pack("DEV-CONTEXT-06")
        self.assertEqual(r["task"]["reportedStatus"],"IN PROGRESS")
        self.assertEqual(r["task"]["reportedPriority"],"P0")
        self.assertEqual(len(r["records"]),1)
        self.assertTrue(any(x["category"]=="Forge scope" for x in r["rules"]))
        self.assertFalse(any(x["file"]=="docs/PROJECT_RULES.md" for x in r["rules"]))
        self.assertNotIn("uncommitted rules",json.dumps(r,ensure_ascii=False))

    def test_primary_task_gets_criterion_and_references_not_acceptance(self):
        r=self.pack("DEV-TEST-02")
        row=r["records"][0]
        self.assertEqual(row["criterion"]["text"],"exact acceptance criterion")
        self.assertEqual(row["reportedRemainder"]["text"],"live pending")
        self.assertEqual(r["task"]["reportedStatus"],"CODE READY")
        self.assertTrue(any(v["role"]=="declared evidence" and not v["verified"] for v in r["linkedReferences"]))
        self.assertTrue(any(v["role"]=="declared dependency" for v in r["linkedReferences"]))

    def test_checkboxes_and_route(self):
        r=self.pack("R33")
        self.assertEqual(r["records"][0]["checkbox"],"unchecked")
        self.assertNotIn("reportedStatus",r["task"])
        self.assertEqual(r["task"]["reportedPriority"],"P2")
        self.assertEqual(r["task"]["checkboxStates"],["unchecked"])
        self.assertEqual(len(r["calls"]),1)
        self.assertEqual(r["calls"][0]["evidence"],"semantic")
        self.assertIn("SQL",r["calls"][0]["targetClass"])
        self.assertTrue(any(x["kind"]=="Остаток" and "typed receipt" in x["text"] for x in r["sectionDetails"]))
        self.assertTrue(any(x["kind"]=="child checklist" and x["id"]=="R33.01" for x in r["sectionDetails"]))
        self.assertTrue(any(x["category"]=="S-01 implementation" for x in r["rules"]))
        self.assertEqual(self.pack("R32")["records"][0]["checkbox"],"checked")
        self.assertFalse(self.pack("R32")["task"]["acceptanceVerified"])

    def test_sources_conflict_not_done(self):
        r=self.pack("R34")
        self.assertIn("conflicting",r["task"]["resolution"])
        self.assertNotIn("reportedStatus",r["task"])
        self.assertEqual(set(r["task"]["conflictingStatus"]),{"DONE","BLOCKED"})

    def test_missing_no_inference(self):
        r=self.pack("R404")
        self.assertIn("not evidence of completion",r["task"]["resolution"])
        self.assertFalse(r["records"])
        self.assertFalse(self.pack("R3")["records"])

    def test_limit_and_mixed_records(self):
        r=self.pack("R34",1)
        self.assertTrue(r["truncated"])
        self.assertNotIn("reportedStatus",r["task"])

    def test_keyword_refused(self):
        with self.assertRaises(ValueError):
            context_pack(self.repo,self.index,"fake query")


if __name__=="__main__":
    unittest.main()
