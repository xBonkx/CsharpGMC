"""Focused fixtures for the card extension, no product build or SQL."""
import json
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch
import context_pack as cp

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
            "| DEV-CONTEXT-060 | P2 | not same ID | DONE |\n"
            "| DEV-LONG-01 | P1 | " + ("previous evidence " * 120) + ". Остаток: exact missing route. | IN PROGRESS |\n",encoding="utf-8")
        (docs/"MASTER_TODO.md").write_text(
            "## Active\n| ID | P | Задача | Статус | Доказательство | Остаток | Зависимости |\n|---|---|---|---|---|---|---|\n"
            "| DEV-TEST-02 | P1 | exact acceptance criterion | CODE READY | [previous run](evidence/old.md) | live pending | [DEV-CONTEXT-06](DEVTOOLS_TODO.md) |\n"
            "| R34 | P2 | contradictory task | DONE | [old proof](example.md) | none | — |\n"
            "| R35 | P1 | path mention | NOT STARTED | — | — | — |\n"
            "| [PERF-014](historical.md#exact) | P0 | linked exact ID | PARTIAL | [proof](old.md) | remaining live | — |\n"
            "| [PERF-0141](historical.md#other) | P1 | not same ID | DONE | — | — | — |\n",encoding="utf-8")
        (docs/"S1_REMAINING_STEPS_20261214.md").write_text("# Queue\n",encoding="utf-8")
        (docs/"EXECUTION_TODO_20261128.md").write_text("# Execution\n",encoding="utf-8")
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
        checks=r/"tests/GmcSmeta.App.Checks"
        checks.mkdir(parents=True)
        (checks/"Test.cs").write_text("internal static int Run(string manifest)\n",encoding="utf-8")
        (checks/"Program.cs").write_text('if (args is ["--verify-example",var manifest]) return Example.Run(manifest);\n',encoding="utf-8")
        (docs/"Historical.md").write_text('<a id="example"></a>**A777** - PASS historical only\n'
                                         '<a id="removed"></a>**A404** - PASS historical only\n',encoding="utf-8")
        def git(*args):
            return subprocess.check_output(["git","-C",str(r),*args],stdin=subprocess.DEVNULL,stderr=subprocess.DEVNULL).decode().strip()
        git("init","-q")
        git("add","--","src","docs","tests","AGENTS.md")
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

    def reference_fixture(self):
        module=cp.installed_reference_catalog()
        primary={"variantId":"R33.variant","aliases":["R33","A777"],"contextId":"R33","feature":"Sample exact route",
                 "fixturePolicy":"fresh-approved-isolated-native-fixture",
                 "taskReference":{"path":"docs/S1_START.md","locator":"### R33"},
                 "entryReferences":[{"path":"src/GmcSmeta.App/Window.cs","signature":"class View {}"}],
                 "testReference":{"path":"tests/GmcSmeta.App.Checks/Test.cs","signature":"internal static int Run(string manifest)"},
                 "runner":{"path":"tests/GmcSmeta.App.Checks/Program.cs","signature":'if (args is ["--verify-example",var manifest]) return Example.Run(manifest);',"flag":"--verify-example"},
                 "historicalReference":{"commit":self.sha,"path":"docs/Historical.md","anchor":'<a id="example"></a>',
                                     "kind":"explicit-historical-pass","acceptanceId":"A777","passMarker":"**A777** - PASS"}}
        retired=dict(primary,variantId="A404.retired",aliases=["A404"],contextId="R404",
                     taskReference={"path":"docs/S1_START.md","locator":"R404 historical DONE"},
                     historicalReference=dict(primary["historicalReference"],anchor='<a id="removed"></a>',
                                              acceptanceId="A404",passMarker="**A404** - PASS"))
        return module,module.validate_catalog({"schemaVersion":1,"scenarios":[primary,retired]})

    def test_registered_variant_one_semantic_query_and_exact_pointers(self):
        module,catalog=self.reference_fixture()
        with patch.object(module,"load_catalog",return_value=catalog),patch.object(cp,"task_context",wraps=cp.task_context) as route:
            r=self.pack("R33.variant")
            self.assertEqual(route.call_count,1)  # No nested verify_plan or semantic subprocess.
            self.assertEqual(r["requestedTaskId"],"R33.variant")
            self.assertEqual(r["task"]["id"],"R33")
            scenario=r["scenarioReferences"]
            self.assertEqual(scenario["status"],"POINTERS_RESOLVED")
            self.assertEqual(scenario["entryReferences"][0]["line"],1)
            self.assertEqual(scenario["testReference"]["file"],"tests/GmcSmeta.App.Checks/Test.cs")
            self.assertEqual(scenario["runnerFlag"],"--verify-example")
            self.assertEqual(scenario["historicalReference"]["revision"],self.sha)
            self.assertIn("historical PASS",scenario["historicalReference"]["historicalStatus"])
            self.assertFalse(scenario["executionAllowed"])
            self.assertFalse(scenario["currentPass"])
        with patch.object(module,"load_catalog",return_value=catalog):
            alias=self.pack("A777")
            self.assertEqual(alias["scenarioReferences"]["variantId"],"R33.variant")
            self.assertEqual(alias["task"]["id"],"R33")
            self.assertNotIn("scenarioReferences",self.pack("R3"))

    def test_canonical_task_discovers_variants_without_choosing_runner(self):
        module,catalog=self.reference_fixture()
        first=dict(catalog["scenarios"][0],aliases=["A777"])
        second=dict(first,variantId="R33.alternative",aliases=["A778"],feature="Alternative")
        choices=module.validate_catalog({"schemaVersion":1,"scenarios":[first,second]})
        with patch.object(module,"load_catalog",return_value=choices),patch.object(module,"resolve_references",wraps=module.resolve_references) as resolver:
            result=self.pack("R33")
            limited=self.pack("R33",1)
            self.assertEqual(resolver.call_count,0)
        refs=result["scenarioReferences"]
        self.assertEqual(refs["status"],"VARIANTS_AVAILABLE")
        self.assertEqual(refs["candidateCount"],2)
        self.assertEqual([x["variantId"] for x in refs["variants"]],["R33.variant","R33.alternative"])
        self.assertFalse(refs["currentPass"])
        self.assertFalse(refs["executionAllowed"])
        self.assertNotIn("runnerFlag",refs)
        self.assertTrue(limited["scenarioReferences"]["variantCandidatesTruncated"])
        self.assertTrue(limited["truncated"])
        self.assertEqual(len(limited["scenarioReferences"]["variants"]),1)
        self.assertEqual(module.select(choices,"R33"),[])

    def test_removed_active_task_historical_pointer_not_current_status(self):
        module,catalog=self.reference_fixture()
        with patch.object(module,"load_catalog",return_value=catalog):
            r=self.pack("A404")
        self.assertEqual(r["task"]["id"],"R404")
        self.assertFalse(r["records"])
        self.assertIn("not evidence of completion",r["task"]["resolution"])
        self.assertIn("historical PASS",r["scenarioReferences"]["historicalReference"]["historicalStatus"])
        self.assertFalse(r["scenarioReferences"]["currentPass"])
        self.assertFalse(r["scenarioReferences"]["executionAllowed"])

    def test_scenario_source_dirty_is_explicitly_blocked(self):
        module,catalog=self.reference_fixture()
        path=self.repo/"tests/GmcSmeta.App.Checks/Test.cs"
        original=path.read_bytes()
        try:
            path.write_text("changed test",encoding="utf-8")
            with patch.object(module,"load_catalog",return_value=catalog):
                r=self.pack("R33")
            self.assertEqual(r["scenarioReferences"]["status"],"BLOCKED_SOURCE_REFERENCE")
            self.assertIn("tests/GmcSmeta.App.Checks/Test.cs",r["scenarioReferences"]["changedSourcePaths"])
            self.assertFalse(r["scenarioReferences"]["currentPass"])
        finally:
            path.write_bytes(original)

    def test_exact_forge_task_and_relevant_rules(self):
        r=self.pack("DEV-CONTEXT-06")
        self.assertEqual(r["task"]["reportedStatus"],"IN PROGRESS")
        self.assertEqual(r["task"]["reportedPriority"],"P0")
        self.assertEqual(len(r["records"]),1)
        self.assertTrue(any(x["category"]=="Forge scope" for x in r["rules"]))
        self.assertFalse(any(x["file"]=="docs/PROJECT_RULES.md" for x in r["rules"]))
        self.assertNotIn("uncommitted rules",json.dumps(r,ensure_ascii=False))

    def test_brief_preserves_primary_fields_and_tail(self):
        full=self.pack("DEV-LONG-01")
        brief=context_pack(self.repo,self.index,"DEV-LONG-01",brief=True)
        a,b=full["records"][0],brief["records"][0]
        self.assertTrue(a["criterion"]["partial"])
        self.assertEqual(a["reportedRemainder"]["text"],"Остаток: exact missing route.")
        self.assertEqual(a["remainderSource"],"explicit literal in Forge criterion")
        self.assertNotIn("text",b)
        self.assertEqual(b["reportedRemainder"],a["reportedRemainder"])
        self.assertEqual(b["criterion"],a["criterion"])
        self.assertEqual(brief["task"],full["task"])
        self.assertEqual(brief["rules"],full["rules"])
        self.assertEqual(brief["linkedReferences"],full["linkedReferences"])
        self.assertEqual(brief["presentation"]["rawRecordsOmitted"],1)
        self.assertLess(len(json.dumps(brief)),len(json.dumps(full)))
        with self.assertRaises(ValueError):
            context_pack(self.repo,self.index,"DEV-LONG-01",brief="yes")

    def test_brief_keeps_conflicts_scenario_and_route_evidence(self):
        module,catalog=self.reference_fixture()
        with patch.object(module,"load_catalog",return_value=catalog):
            full=self.pack("R33.variant")
            brief=context_pack(self.repo,self.index,"R33.variant",brief=True)
        self.assertEqual(brief["task"],full["task"])
        self.assertEqual(brief["scenarioReferences"],full["scenarioReferences"])
        for field in ("sites","symbols","calls","sectionDetails","missingEvidence","proofBoundary"):
            self.assertEqual(full[field],brief[field])
        conflict=context_pack(self.repo,self.index,"R34",brief=True)
        self.assertIn("conflicting",conflict["task"]["resolution"])
        self.assertFalse(conflict["task"]["acceptanceVerified"])

    def test_linked_master_id_and_git_only_card(self):
        full=self.pack("PERF-014")
        self.assertEqual(full["task"]["exactRecords"],1)
        self.assertEqual(full["task"]["reportedStatus"],"PARTIAL")
        self.assertEqual(full["records"][0]["criterion"]["text"],"linked exact ID")
        self.assertEqual(full["records"][0]["reportedRemainder"]["text"],"remaining live")
        with patch.object(cp,"task_context",side_effect=AssertionError("no graph route expected")):
            card=cp.todo_card(self.repo,"PERF-014")
            unknown=cp.todo_card(self.repo,"PERF-999")
        self.assertEqual(card["task"],full["task"])
        self.assertEqual(card["linkedReferences"],full["linkedReferences"])
        self.assertEqual(card["sectionDetails"],full["sectionDetails"])
        self.assertEqual(card["records"][0]["reportedRemainder"],full["records"][0]["reportedRemainder"])
        self.assertFalse(card["workingTreeAudited"] or card["executionAllowed"] or card["currentPass"])
        self.assertNotIn("text",card["records"][0])
        self.assertNotIn("not same ID",json.dumps(card))
        self.assertFalse(unknown["records"])
        self.assertFalse(unknown["task"]["acceptanceVerified"])
        conflict=cp.todo_card(self.repo,"R34")
        self.assertEqual(conflict["task"],self.pack("R34")["task"])

    def test_multiple_cards_share_exact_committed_snapshot(self):
        ids=["PERF-014","R34","PERF-999","DEV-LONG-01"]
        expected=[cp.todo_card(self.repo,key) for key in ids]
        module=cp.installed_reference_catalog()
        original_blob=module.Pinned.blob
        original_dirty=module.Pinned.dirty
        with patch.object(module.Pinned,"blob",autospec=True,side_effect=original_blob) as blob, \
             patch.object(module.Pinned,"dirty",autospec=True,side_effect=original_dirty) as dirty, \
             patch.object(cp,"task_context",side_effect=AssertionError("no graph route expected")):
            batch=cp.todo_cards(self.repo,ids)
            self.assertEqual(blob.call_count,len(cp.TODOS))
            dirty.assert_called_once()
        shared={key:batch[key] for key in batch["sharedFields"]}
        self.assertEqual([dict(shared,**card) for card in batch["cards"]],expected)
        self.assertEqual(batch["count"],4)
        self.assertFalse(batch["executionAllowed"] or batch["currentPass"])
        for bad in ([],["PERF-014","perf-014"],["not an ID"],[None],ids+ids):
            with self.assertRaises(ValueError):
                cp.todo_cards(self.repo,bad)
        root=module.Pinned(self.repo)
        original_git=root.git
        def changed(repo,*args):
            if args==("rev-parse","--verify","HEAD"):
                return "0"*40
            return original_git(repo,*args)
        with patch.object(module,"Pinned",return_value=root), patch.object(root,"git",side_effect=changed):
            with self.assertRaisesRegex(ValueError,"HEAD changed"):
                cp.todo_cards(self.repo,ids)

    def test_todo_cards_with_scenarios_share_pinned_snapshot(self):
        module,catalog=self.reference_fixture()
        first=dict(catalog["scenarios"][0],aliases=["A777"])
        alternative=dict(first,variantId="R33.alternative",aliases=["A778"])
        choices=module.validate_catalog({"schemaVersion":1,"scenarios":[first,alternative,catalog["scenarios"][1]]})
        ids=["A777","R33","A404.retired","PERF-014"]
        canonical=["R33","R33","R404","PERF-014"]
        with patch.object(module,"load_catalog",return_value=choices), \
             patch.object(cp,"task_context",side_effect=AssertionError("no graph route expected")):
            cards=[cp.todo_card(self.repo,key) for key in canonical]
            refs=[module.lookup_references(self.repo,key)["scenarioReferences"] for key in ids]
            with patch.object(module,"Pinned",wraps=module.Pinned) as pinned:
                batch=cp.todo_cards(self.repo,ids,scenarios=True)
                pinned.assert_called_once()
            shared={key:batch[key] for key in batch["sharedFields"]}
            reconstructed=[dict(shared,**card) for card in batch["cards"]]
            self.assertEqual(reconstructed,[cp.todo_card(self.repo,key,scenarios=True) for key in ids])
            for i,card in enumerate(reconstructed):
                self.assertEqual(card["scenarioReferences"],refs[i])
                self.assertEqual(card["task"],cards[i]["task"])
                self.assertEqual(card["records"],cards[i]["records"])
                self.assertFalse(card["executionAllowed"] or card["currentPass"] or card["task"]["acceptanceVerified"])
            self.assertEqual(reconstructed[0]["requestedTaskId"],"A777")
            self.assertEqual(reconstructed[1]["scenarioReferences"]["status"],"VARIANTS_AVAILABLE")
            self.assertNotIn("runnerFlag",reconstructed[1]["scenarioReferences"])
            self.assertEqual(reconstructed[3]["scenarioReferences"]["status"],"UNKNOWN_SCENARIO")
            self.assertTrue(cp.todo_card(self.repo,"R33",limit=1,scenarios=True)["truncated"])
            for bad in (["A777","a777"],["not an ID"],["R33.nonexistent"]):
                with self.assertRaises(ValueError):
                    cp.todo_cards(self.repo,bad,scenarios=True)
            with self.assertRaises(ValueError):
                cp.todo_card(self.repo,"A777",scenarios="true")
            with self.assertRaises(ValueError):
                cp.todo_card(self.repo,"R33.alternative")

    def test_todo_scenario_dirty_and_moving_head_remain_visible(self):
        module,catalog=self.reference_fixture()
        path=self.repo/"tests/GmcSmeta.App.Checks/Test.cs"
        original=path.read_bytes()
        try:
            path.write_text("dirty test",encoding="utf-8")
            with patch.object(module,"load_catalog",return_value=catalog):
                card=cp.todo_card(self.repo,"A777",scenarios=True)
            self.assertEqual(card["scenarioReferences"]["status"],"BLOCKED_SOURCE_REFERENCE")
            self.assertFalse(card["executionAllowed"] or card["currentPass"])
        finally:
            path.write_bytes(original)
        root=module.Pinned(self.repo)
        original_git=root.git
        def changed(repo,*args):
            if args==("rev-parse","--verify","HEAD"):
                return "0"*40
            return original_git(repo,*args)
        with patch.object(module,"load_catalog",return_value=catalog), \
             patch.object(module,"Pinned",return_value=root), patch.object(root,"git",side_effect=changed):
            with self.assertRaisesRegex(ValueError,"HEAD changed"):
                cp.todo_card(self.repo,"A777",scenarios=True)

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


class JournaledSupplierRouteTests(unittest.TestCase):
    def test_r25_journaled_anchor_to_exact_graph_not_unattributed_dispatch(self):
        from routes import Graph
        module=cp.installed_reference_catalog()
        selected=module.select(module.load_catalog(),"R25.21.ordinary2")
        self.assertEqual(len(selected),1)
        row=selected[0]
        path="src/GmcSmeta.Core/Db/SqlMaterialSupplierCreateCommand.cs"
        writer=[x for x in row["entryReferences"] if x["path"]==path]
        self.assertEqual(len(writer),1)
        guard="public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>"
        journal="internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)"
        self.assertEqual(writer[0]["signature"],journal)
        with tempfile.TemporaryDirectory(prefix="forge-r25-context-") as name:
            root=Path(name)
            def write(rel,text):
                p=root/rel
                p.parent.mkdir(parents=True,exist_ok=True)
                p.write_text(text,encoding="utf-8")
            def git(*args):
                return subprocess.check_output(["git","-C",str(root),*args],stderr=subprocess.DEVNULL).decode().strip()
            write("docs/S1_START.md","### R25.21 · supplier\n- [ ] R25.21 confirmed native receipt required\n")
            write(row["taskReference"]["path"],row["taskReference"]["locator"]+"\n")
            write(row["testReference"]["path"],row["testReference"]["signature"]+"\n")
            write(row["runner"]["path"],row["runner"]["signature"]+"\n")
            write(path,guard+"\n    throw new InvalidOperationException();\n"+journal+"\n    SqlWriteReceiptStore.Record(conn, tx, intent, receipt);\n")
            executor="src/GmcSmeta.Core/Db/SqlWriteExecutor.cs"
            receipt="src/GmcSmeta.Core/Db/SqlWriteReceiptStore.cs"
            write(executor,"internal static void ExecutePrepared()\n    Run(() => supplier.ApplyAndRecord(conn, tx, intent));\n")
            write(receipt,"internal static void Record()\n")
            git("init","-q")
            git("add","src","docs","tests")
            git("-c","user.name=fixture","-c","user.email=fixture@localhost","-c","commit.gpgsign=false","commit","-qm","semantic journal fixture")
            sha=git("rev-parse","HEAD")
            ref=dict(row,entryReferences=writer,historicalReference=dict(row["historicalReference"],commit=sha))
            catalog=module.validate_catalog({"schemaVersion":1,"scenarios":[ref]})
            def d(sid,name,file,line,container):
                return dict(id=sid,name=name,kind="Method",assembly="GmcSmeta.Core",container=container,file=file,line=line,column=1)
            typed="GmcSmeta.Core:M:SqlMaterialSupplierCreateCommand.ApplyAndRecord"
            blocked="GmcSmeta.Core:M:SqlMaterialSupplierCreateCommand.Apply"
            interface="GmcSmeta.Core:M:ISqlWriteAdapter.Apply"
            dispatch="GmcSmeta.Core:M:SqlWriteExecutor.ExecutePrepared"
            recorded="GmcSmeta.Core:M:SqlWriteReceiptStore.Record"
            definitions=[
                d(blocked,"Apply",path,1,"SqlMaterialSupplierCreateCommand"),
                d(typed,"ApplyAndRecord",path,3,"SqlMaterialSupplierCreateCommand"),
                d(recorded,"Record",receipt,1,"SqlWriteReceiptStore"),
                d(dispatch,"ExecutePrepared",executor,1,"SqlWriteExecutor"),
                d(interface,"Apply",executor,1,"ISqlWriteAdapter"),
            ]
            graph=dict(repoSha=sha,diagnostics={"projects":[{"assembly":"GmcSmeta.Core","tfm":"net10.0"}]},
                definitions=definitions,
                calls=[dict(callerId=typed,calleeId=recorded,file=path,line=4,column=5,kind="invocation")],
                references=[dict(symbolId=typed,file=executor,line=2,column=24,kind="name")],
                relations=[dict(sourceId=blocked,targetId=interface,file=path,line=1,column=1,kind="implements")],files=[])
            with patch.object(module,"load_catalog",return_value=catalog):
                card=context_pack(root,graph,"R25.21.ordinary2",limit=8,brief=True)
            attachment=card["scenarioReferences"]
            self.assertEqual(attachment["status"],"POINTERS_RESOLVED")
            self.assertFalse(attachment["currentPass"] or attachment["executionAllowed"])
            self.assertEqual(attachment["testReference"]["file"],row["testReference"]["path"])
            self.assertEqual(attachment["runnerFlag"],row["runner"]["flag"])
            pin=attachment["entryReferences"][0]
            self.assertEqual((pin["file"],pin["line"]),(path,3))
            # The shipped context exposes only the exact pinned declaration's
            # attributed direct calls, not a fictional callback/interface edge.
            semantic,=card["scenarioSemanticEntries"]
            self.assertEqual((semantic["resolution"],semantic["symbolId"]),("indexed declaration",typed))
            self.assertFalse(semantic["truncated"])
            self.assertEqual([(e["callerId"],e["calleeId"],e["evidence"]) for e in semantic["directCalls"]],
                             [(typed,recorded,"semantic")])
            self.assertEqual(Graph(graph).path({dispatch},depth=2,limit=8)[0],[])
            self.assertEqual(Graph(graph).path({interface},depth=2,limit=8)[0],[])
            self.assertEqual(graph["references"][0]["symbolId"],typed)
            self.assertNotIn("callerId",graph["references"][0])  # callback caller remains UNKNOWN
            self.assertFalse(any(e.get("calleeId")==blocked for e in card["calls"]))
            self.assertFalse(attachment["currentPass"] or attachment["executionAllowed"])
            # Ambiguous and non-method pins do not become invocations.
            conflict=dict(graph,definitions=definitions+[dict(definitions[1],id="other-method")])
            unknown,=cp.scenario_semantic_entries(conflict,attachment,8)
            self.assertEqual(unknown["resolution"],"unresolved")
            self.assertFalse(unknown["directCalls"])
            field_graph=dict(graph,definitions=[dict(d,kind="Field") if d["id"]==typed else d for d in definitions])
            field,=cp.scenario_semantic_entries(field_graph,attachment,8)
            self.assertEqual(field["kind"],"Field")
            self.assertFalse(field["directCalls"])
            # A call belonging to an alternate partial body is not evidence at this pin.
            alternate=dict(graph,calls=[dict(graph["calls"][0],file=executor)])
            other,=cp.scenario_semantic_entries(alternate,attachment,8)
            self.assertTrue(other["truncated"])
            self.assertFalse(other["directCalls"])
            original=(root/path).read_bytes()
            try:
                write(path,"changed source")
                with patch.object(module,"load_catalog",return_value=catalog):
                    dirty=context_pack(root,graph,"R25.21.ordinary2",limit=8,brief=True)
                self.assertEqual(dirty["scenarioReferences"]["status"],"BLOCKED_SOURCE_REFERENCE")
                dirty_row,=dirty["scenarioSemanticEntries"]
                self.assertEqual(dirty_row["resolution"],"unresolved")
                self.assertNotIn("symbolId",dirty_row)
                self.assertFalse(dirty_row["directCalls"])
            finally:
                (root/path).write_bytes(original)



class AcceptanceCardTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.tmp=tempfile.TemporaryDirectory()
        cls.repo=r=Path(cls.tmp.name)
        (r/"docs").mkdir()
        for file in cp.TODOS:
            (r/file).write_text("# Ordinary tasks\n",encoding="utf-8")
        (r/"docs/MASTER_TODO.md").write_text(
            "| ID | P | Task | Status |\n|---|---|---|---|\n"
            "| DEV-CONTEXT-06 | P0 | Existing card | IN PROGRESS |\n",encoding="utf-8")
        def link(ident,file,label=None,target=None):
            low=ident.lower()
            return f'- <a id="s01-accept-{low}"></a>[№{label or ident}](S1_ACCEPT_{file}.md#s01-accept-{target or low})'
        ids=[("500","500"),("501","500"),("502","500"),("503","500"),("503","500"),
             ("505","500"),("506","500"),("662","662"),("A1000","A1000")]
        lines=[link(*x) for x in ids]+[link("504","500",label="505"),link("507","500",target="500"),
                                      link("A1003","A1000"),link("A1003","wrong")]
        (r/cp.ACCEPT_INDEX).write_text("\n".join(lines)+"\n",encoding="utf-8")
        (r/cp.ACCEPT_DOCS[0]).write_text(
            '- [ ] R60.06 (№500) <a id="s01-accept-500"></a> - **P2** old card; [historical PASS](Historical.md#old)\n'
            '<a id="s01-accept-501"></a>\n- [x] **№501** checked only\n'
            '<a id="s01-accept-502"></a>\nSee old archive, no checklist\n'
            '<a id="s01-accept-503"></a>\n- [ ] **№503** duplicated index\n'
            '<a id="s01-accept-504"></a>\n- [ ] **№504** wrong label\n'
            '<a id="s01-accept-505"></a>\n- [ ] **№509** wrong exact checklist ID\n'
            '<a id="s01-accept-506"></a>\n- [ ] **№506** duplicate anchor\n',encoding="utf-8")
        (r/cp.ACCEPT_DOCS[1]).write_text(
            '<a id="s01-accept-662"></a>\n- [ ] **№662** exact drag route\n'
            '<a id="s01-accept-700"></a>\n- [ ] **№700** unindexed detail\n'
            '<a id="s01-accept-506"></a>\n- [ ] **№506** second duplicate\n',encoding="utf-8")
        (r/cp.ACCEPT_DOCS[2]).write_text(
            '<a id="s01-accept-a1000"></a>\n- [ ] **№A1000 · CODE READY** first screen\n'
            '- [ ] preserve exact peer behavior\n'
            '<a id="s01-accept-a1003"></a>\n- [ ] **A1003** malformed duplicate index link\n',encoding="utf-8")
        def git(*args):
            return subprocess.check_output(["git","-C",str(r),*args],stderr=subprocess.DEVNULL).decode().strip()
        git("init","-q");git("add","docs")
        git("-c","user.name=fixture","-c","user.email=fixture@localhost","-c","commit.gpgsign=false","commit","-qm","fixture")
        cls.sha=git("rev-parse","HEAD")

    @classmethod
    def tearDownClass(cls):
        cls.tmp.cleanup()

    def test_registered_cards_exact_source_status_hash_and_batch_parity(self):
        import hashlib
        ids=["500","662","A1000","501","DEV-CONTEXT-06"]
        cards=[cp.todo_card(self.repo,ident) for ident in ids]
        batch=cp.todo_cards(self.repo,ids)
        shared={key:batch[key] for key in batch["sharedFields"]}
        self.assertEqual([dict(shared,**r) for r in batch["cards"]],cards)
        for card,ident,file,line in zip(cards[:4],ids,("500","662","A1000","500"),(1,2,2,3)):
            self.assertEqual(card["repoSha"],self.sha)
            self.assertEqual(card["task"]["id"],ident)
            self.assertEqual(card["task"]["exactRecords"],1)
            rec=card["records"][0];loc=rec["acceptanceLocator"]
            self.assertEqual(rec["line"],line);self.assertEqual(rec["file"],f"docs/S1_ACCEPT_{file}.md")
            self.assertEqual(loc["id"],ident);self.assertEqual(loc["anchor"],"s01-accept-"+ident.lower())
            block=(self.repo/rec["file"]).read_text(encoding="utf-8").splitlines()[loc["anchorLine"]-1:loc["lastLine"]]
            self.assertEqual(loc["criterionBlockSha256"],hashlib.sha256("\n".join(block).encode()).hexdigest())
            self.assertFalse(card["task"]["acceptanceVerified"] or card["currentPass"] or card["executionAllowed"] or card["truncated"])
        self.assertNotIn("reportedStatus",cards[0]["task"])  # historical PASS link is not acceptance
        self.assertFalse(cards[0]["linkedReferences"][0]["verified"])
        self.assertEqual(cards[2]["task"]["reportedStatus"],"CODE READY")
        self.assertEqual(cards[2]["records"][0]["acceptanceLocator"]["checklistCount"],2)
        self.assertEqual(cards[2]["sectionDetails"][0]["kind"],"acceptance checklist")
        self.assertEqual(cards[3]["task"]["checkboxStates"],["checked"])

    def test_malformed_or_unregistered_never_redirects_or_claims_completion(self):
        cases={"502":"no exact checklist","503":"duplicate or unresolved","504":"duplicate or unresolved",
               "505":"checklist ID disagrees","506":"duplicate or unresolved","507":"duplicate or unresolved",
               "700":"no registered index","A1003":"malformed acceptance index link"}
        for ident,reason in cases.items():
            with self.subTest(ident=ident):
                card=cp.todo_card(self.repo,ident)
                self.assertEqual(card["task"]["id"],ident)
                self.assertEqual(card["task"]["exactRecords"],0);self.assertFalse(card["records"])
                self.assertIn(reason," ".join(card["notes"]))
                self.assertTrue(card["truncated"]);self.assertFalse(card["task"]["acceptanceVerified"])
        unknown=cp.todo_card(self.repo,"A9999")
        self.assertEqual(unknown["task"]["exactRecords"],0)
        self.assertFalse(unknown["currentPass"])

    def test_exact_active_id_wins_registered_alias_and_dirty_docs_stay_per_card(self):
        module=cp.installed_reference_catalog()
        pointer={"status":"POINTERS_RESOLVED","executionAllowed":False,"currentPass":False}
        with patch.object(module,"load_catalog",return_value={}),patch.object(module,"lookup_at",return_value=("R33",pointer)):
            active=cp.todo_card(self.repo,"A1000",scenarios=True)
            self.assertEqual(active["task"]["id"],"A1000")
            self.assertEqual(active["records"][0]["acceptanceLocator"]["id"],"A1000")
            self.assertEqual(active["scenarioReferences"],pointer)
            unresolved=cp.todo_card(self.repo,"700",scenarios=True)
            self.assertEqual(unresolved["task"]["id"],"700");self.assertFalse(unresolved["records"])
        path=self.repo/cp.ACCEPT_DOCS[1];original=path.read_bytes()
        try:
            path.write_text("changed checkout",encoding="utf-8")
            ids=["DEV-CONTEXT-06","662"]
            batch=cp.todo_cards(self.repo,ids)
            shared={key:batch[key] for key in batch["sharedFields"]}
            cards=[dict(shared,**r) for r in batch["cards"]]
            self.assertEqual(cards,[cp.todo_card(self.repo,x) for x in ids])
            self.assertEqual(cards[0]["dirtyDocs"],[])
            self.assertEqual(cards[1]["dirtyDocs"],[cp.ACCEPT_DOCS[1]])
            self.assertEqual(cards[1]["task"]["exactRecords"],1)  # pinned, not dirty contents
        finally:path.write_bytes(original)


if __name__=="__main__":
    unittest.main()
