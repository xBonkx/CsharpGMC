"""Independent small Git fixture; no product builds, user data or external packages."""
import json
from pathlib import Path
import subprocess
import tempfile
import unittest

from routes import MAX_JSON, Graph, fit, task_context, xaml_routes, xaml_sites


class RoutesTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.tmp = tempfile.TemporaryDirectory()
        cls.repo = r = Path(cls.tmp.name)
        app = r / "src/GmcSmeta.App"
        app.mkdir(parents=True)
        (r/"docs").mkdir()
        (r/"docs/S1_START.md").write_text("### R33 · Return\nR331 unrelated\n- R33: DoReturn, Возврат с объекта\n", encoding="utf-8")
        (r/"docs/irrelevant.md").write_text("R33 must never be shown", encoding="utf-8")
        (app/"Window.xaml").write_text(
            '<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"\n'
            ' xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Class="Example.View">\n'
            '<StackPanel><Button x:Name="ReturnButton" Content="Возврат с объекта" Click="DoReturn"/>\n'
            '<Button Content="Dynamic" Command="{Binding ReturnCommand}"/>\n'
            '<Button Content="Ambiguous" Click="Handle"/><Button Content="Missing" Click="NotFound"/></StackPanel>\n'
            '</Window>', encoding="utf-8")
        (app/"Window.cs").write_text('var label = "Назначить поставщика";\n', encoding="utf-8")
        (app/"DTD.xaml").write_text('<!DOCTYPE foo [<!ENTITY evil "outside">]><Button Content="&evil;"/>')
        def git(*args):
            return subprocess.check_output(["git","-C", str(r), *args], stderr=subprocess.DEVNULL).decode().strip()
        git("init","-q")
        git("add", "--","src","docs")
        git("-c","user.name=fixture","-c","user.email=fixture@localhost","-c","commit.gpgsign=false",
            "commit","-qm","fixture")
        cls.sha = git("rev-parse","HEAD")
        # Worktree changes and untracked files cannot become evidence from the pinned Git tree.
        (app/"Window.xaml").write_text("wrong checkout data")
        (app/"untracked.xaml").write_text("<Button Content='Возврат с объекта'/>")
        file = "src/GmcSmeta.App/Window.cs"
        def d(sid,name,container="Example.View",assembly="GMC-Smeta-Next"):
            return dict(id=sid,name=name,kind="Method",container=container,assembly=assembly,
                        file=file if assembly=="GMC-Smeta-Next" else "src/GmcSmeta.Core/Store.cs",line=1)
        def e(caller,callee,n):
            return dict(callerId=caller,calleeId=callee,file=file,line=n,kind="invocation")
        cls.index = dict(repoSha=cls.sha, diagnostics={"projects":[{"assembly":"GmcSmeta.Core","tfm":"net10.0"},
                         {"assembly":"GMC-Smeta-Next","tfm":"net10.0-windows"}]},
                         definitions=[d("root","DoReturn"),d("wrong","DoReturn","Example.View","GmcSmeta.Core"),d("h1","Handle"),d("h2","Handle"),
                         d("x","Handle","Other.View"),d("hop","Apply"),d("persist","Save","GmcSmeta.Core.SqlStore","GmcSmeta.Core"),
                         d("last","End"),d("indirect","Outside")],
                         calls=[e("root","hop",1),e("hop","persist",2),e("persist","last",3),e("last","indirect",4)],
                         references=[], files=[])

    @classmethod
    def tearDownClass(cls):
        cls.tmp.cleanup()

    def test_exact_xaml_semantic_edges(self):
        r=xaml_routes(self.repo,self.index,"Возврат с объекта",depth=999)
        self.assertEqual(len(r["sites"]),1)
        self.assertEqual(r["sites"][0]["line"],3)
        self.assertEqual(r["sites"][0]["bindings"][0]["symbolId"],"root")
        self.assertEqual([e["calleeId"] for e in r["calls"]],["hop","persist","last"])
        self.assertTrue(all(e["evidence"]=="semantic" for e in r["calls"]))
        self.assertIn("SQL",r["calls"][1]["targetClass"])
        self.assertTrue(any("DTD.xaml" in note for note in r["notes"]))

    def test_assembly_identity_not_xaml_namespace(self):
        r=xaml_routes(self.repo,self.index,"ReturnButton")
        match=r["sites"][0]["bindings"][0]
        self.assertEqual(match["symbolId"],"root")  # GMC-Smeta-Next, not Example or GmcSmeta.App
        # A conflicting second WPF assembly declaration leaves the route unresolved, never arbitrary.
        wrong=dict(self.index["definitions"][0], id="wrongApp", assembly="WrongApp")
        conflicted=dict(self.index, definitions=self.index["definitions"]+[wrong],
                        diagnostics={"projects":self.index["diagnostics"]["projects"]+[{"assembly":"WrongApp","tfm":"net10.0-windows"}]})
        rr=xaml_routes(self.repo,conflicted,"ReturnButton")
        self.assertEqual(rr["sites"][0]["bindings"][0]["status"],"unresolved")
        self.assertIn("not uniquely identified",rr["sites"][0]["bindings"][0]["reason"])

    def test_unresolved(self):
        for query,reason in [("Dynamic","markup"),("Ambiguous","ambiguous"),("Missing","no matching")]:
            with self.subTest(query=query):
                r=xaml_routes(self.repo,self.index,query)
                b=r["sites"][0]["bindings"][0]
                self.assertEqual(b["status"],"unresolved")
                self.assertIn(reason,b["reason"])
                self.assertFalse(r["calls"])

    def test_literal_not_verified_binding(self):
        r=xaml_routes(self.repo,self.index,"Назначить поставщика")
        self.assertEqual(r["sites"][0]["evidence"],"source text")
        self.assertEqual(r["sites"][0]["status"],"not a verified UI binding")
        self.assertEqual(r["sites"][0]["candidates"],["root"])

    def test_todo_and_limits(self):
        r=task_context(self.repo,self.index,"R33",limit=1)
        self.assertEqual([e["text"] for e in r["todo"]],["### R33 · Return"])
        self.assertTrue(r["truncated"])
        rr=task_context(self.repo,self.index,"R33",limit=30)
        self.assertEqual(len(rr["todo"]),2)
        self.assertTrue(all(e["file"]=="docs/S1_START.md" for e in rr["todo"]))
        self.assertIn("root",[s["id"] for s in rr["symbols"]])
        self.assertIn("heuristic",rr["sites"][0]["candidateEvidence"])
        self.assertEqual(rr["sites"][0]["fromTodo"]["line"],3)
        self.assertLessEqual(len(json.dumps(rr,ensure_ascii=False,separators=(",",":")).encode()),MAX_JSON)

    def test_sql_path_is_not_squeezed_out_by_noisy_first_level(self):
        actual = self.index["calls"]
        distractors = [dict(id="busy"+str(i), name="Helper"+str(i), kind="Method", assembly="GMC-Smeta-Next",
                            container="Example.View", file="src/GmcSmeta.App/Window.cs", line=i+10) for i in range(50)]
        busy_edges = [dict(actual[0],calleeId=d["id"],line=i+10) for i,d in enumerate(distractors)]
        graph = Graph(dict(self.index,definitions=self.index["definitions"]+distractors,calls=busy_edges+actual))
        out, clipped = graph.path({"root"},3,2)
        self.assertTrue(clipped)
        self.assertEqual([(e["callerId"],e["calleeId"]) for e in out],[("root","hop"),("hop","persist")])

    def test_byte_budget_drops_complete_records(self):
        r=fit({"query":"R33","symbols":[{"id":"Я"*20000} for _ in range(2)]},("symbols",))
        self.assertTrue(r["truncated"])
        self.assertEqual(r["symbols"],[])

    def test_verified_doc_only_head_uses_current_docs_without_rewriting_graph(self):
        # This is simulated INTERNAL verifier metadata only; the engine/IndexStore
        # integration must independently verify actual source fingerprint and graph bytes.
        from context_pack import context_pack
        with tempfile.TemporaryDirectory() as name:
            r=Path(name)
            app=r/"src/GmcSmeta.App"
            app.mkdir(parents=True)
            docs=r/"docs"
            docs.mkdir()
            todo=docs/"S1_START.md"
            todo.write_text("### R33 · old criterion\n- [ ] R33 — old criterion\n",encoding="utf-8")
            (app/"Window.xaml").write_text(
                '<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" '
                'xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Class="Example.View">'
                '<Button Content="R33" Click="DoReturn"/></Window>',encoding="utf-8")
            (app/"Window.cs").write_text("class View {}",encoding="utf-8")
            def git(*args):
                return subprocess.check_output(["git","-C",str(r),*args],stdin=subprocess.DEVNULL,
                                               stderr=subprocess.DEVNULL).decode().strip()
            def commit(message):
                git("add","--","src","docs")
                git("-c","user.name=fixture","-c","user.email=fixture@localhost","-c","commit.gpgsign=false",
                    "commit","-qm",message)
            git("init","-q")
            commit("old")
            old=git("rev-parse","HEAD")
            graph=dict(repoSha=old,sourceFingerprint="a"*64,
                       provenance=dict(schemaVersion=1,indexedAtSha=old,graphKey="b"*64,worktreeId="c"*64),
                       definitions=[dict(id="entry",name="DoReturn",kind="Method",container="Example.View",
                           assembly="GMC-Smeta-Next",file="src/GmcSmeta.App/Window.cs",line=1)],
                       calls=[],references=[],files=[])
            original= json.dumps(graph,sort_keys=True)
            todo.write_text("### R33 · new criterion\n- [ ] R33 — new criterion, DoReturn\n",encoding="utf-8")
            commit("docs only")
            head=git("rev-parse","HEAD")
            with self.assertRaises(ValueError):
                task_context(r,graph,"R33")
            with self.assertRaises(ValueError):
                xaml_routes(r,graph,"R33",verifiedRepoSha=old)
            with self.assertRaises(ValueError):
                context_pack(r,dict(graph,provenance={}),"R33",verifiedRepoSha=head)
            result=task_context(r,graph,"R33",verifiedRepoSha=head)
            self.assertEqual(result["repoSha"],head)
            self.assertEqual(result["verifiedRepoSha"],head)
            self.assertEqual(result["indexedAtSha"],old)
            self.assertEqual(result["sites"][0]["bindings"][0]["symbolId"],"entry")
            self.assertIn("new criterion",result["todo"][0]["text"])
            card=context_pack(r,graph,"R33",verifiedRepoSha=head)
            self.assertEqual(card["indexedAtSha"],old)
            self.assertEqual(card["verifiedRepoSha"],head)
            self.assertIn("new criterion",card["records"][0]["criterion"]["text"])
            self.assertEqual(json.dumps(graph,sort_keys=True),original)

    def test_reject_stale_base_and_bad_query(self):
        with self.assertRaises(ValueError):
            xaml_routes(self.repo,dict(self.index,repoSha="0"*40),"R33")
        for q in ["", "hi\0there", "x"*161]:
            with self.subTest(q=q), self.assertRaises(ValueError):
                xaml_routes(self.repo,self.index,q)


class StaticMarkupRouteTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.tmp = tempfile.TemporaryDirectory()
        cls.repo = r = Path(cls.tmp.name)
        app = r / "src/GmcSmeta.App"
        app.mkdir(parents=True)
        cls.xaml = app / "Commands.xaml"
        cls.cs = app / "Commands.cs"
        cls.markup = """<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Class="Example.CommandView">
    <Window.Resources><RoutedCommand x:Key="UploadCmd"/></Window.Resources>
    <Window.CommandBindings><CommandBinding Command="{StaticResource UploadCmd}" CanExecute="CanUpload" Executed="ExecuteUpload"/></Window.CommandBindings>
    <Grid>
        <Button Content="StaticUploadOne" Command="{StaticResource UploadCmd}"/>
        <Button Content="StaticUploadTwo" Command="{StaticResource UploadCmd}"/>
        <DataGrid x:Name="EditGrid" PreparingCellForEdit="PrepareEdit"/>
        <Border Tag="{Binding ElementName=EditGrid}"/>
        <DataGrid Tag="{Binding IsOdd}"/>
        <Button x:Name="TransportTile">
            <Button.Template>
                <ControlTemplate TargetType="Button">
                    <Border>
                        <StackPanel>
                            <TextBlock x:Name="TransportCaption"/>
                            <TextBlock Name="TransportValue"/>
                        </StackPanel>
                    </Border>
                </ControlTemplate>
            </Button.Template>
        </Button>
    </Grid>
</Window>"""
        cls.xaml.write_text(cls.markup, encoding="utf-8")
        cls.cs.write_text("class CommandView {}", encoding="utf-8")
        (app / "Other.xaml").write_text(
            '<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" '
            'xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Class="Example.Other">'
            '<DataGrid x:Name="EditGrid"/></Grid>', encoding="utf-8")
        def git(*args):
            return subprocess.check_output(["git", "-C", str(r), *args], stderr=subprocess.DEVNULL).decode().strip()
        git("init", "-q")
        git("add", "src")
        git("-c", "user.name=fixture", "-c", "user.email=fixture@localhost", "-c", "commit.gpgsign=false", "commit", "-qm", "markup fixture")
        path = "src/GmcSmeta.App/Commands.cs"
        def d(sid, name, clsname="Example.CommandView", assembly="GMC-Smeta-Next"):
            return dict(id=sid, name=name, kind="Method", container=clsname, assembly=assembly, file=path, line=1)
        cls.index = dict(repoSha=git("rev-parse","HEAD"),
            diagnostics={"projects":[{"assembly":"GmcSmeta.Core","tfm":"net10.0"},{"assembly":"GMC-Smeta-Next","tfm":"net10.0-windows"}]},
            definitions=[d("can","CanUpload"),d("exec","ExecuteUpload"),d("prep","PrepareEdit"),d("save","Save","Example.Store"),
                         d("wrong","ExecuteUpload","Example.CommandView","GmcSmeta.Core")],
            calls=[dict(callerId="exec",calleeId="save",file=path,line=2,kind="invocation"),
                   dict(callerId="prep",calleeId="save",file=path,line=3,kind="invocation")],references=[],files=[])

    @classmethod
    def tearDownClass(cls):
        cls.tmp.cleanup()

    def test_exact_static_routed_command_candidates(self):
        r=xaml_routes(self.repo,self.index,"UploadCmd")
        rows=[b for site in r["sites"] for b in site["bindings"] if b["status"]=="static routed-command candidate"]
        self.assertEqual(len(rows),2)
        for b in rows:
            self.assertEqual(b["resource"]["line"],3)
            self.assertEqual(b["commandBinding"]["line"],4)
            self.assertEqual(b["key"],"UploadCmd")
            self.assertEqual([(h["event"],h["symbolId"]) for h in b["handlers"]],[("CanExecute","can"),("Executed","exec")])
            self.assertEqual(b["runtimeStatus"],"unresolved")
            self.assertNotIn("symbolId",b)  # command markup isn't a semantic method invocation
        self.assertIn(("exec","save"),[(e["callerId"],e["calleeId"]) for e in r["calls"]])
        self.assertTrue(all(e["evidence"]=="semantic" for e in r["calls"]))

    def test_static_command_ambiguous_handler_or_dirty_markup(self):
        bad=dict(self.index,definitions=self.index["definitions"]+[dict(self.index["definitions"][1],id="duplicateExec")])
        r=xaml_routes(self.repo,bad,"StaticUploadOne")
        self.assertEqual(r["sites"][0]["bindings"][0]["status"],"unresolved")
        self.assertIn("ambiguous",r["sites"][0]["bindings"][0]["reason"])
        original=self.xaml.read_bytes()
        try:
            self.xaml.write_text("changed checkout markup",encoding="utf-8")
            r=xaml_routes(self.repo,self.index,"StaticUploadOne")
            self.assertEqual(r["sites"][0]["bindings"][0]["status"],"unresolved")
            self.assertIn("worktree differs",r["sites"][0]["markupState"])
            self.assertFalse(r["calls"])
        finally:
            self.xaml.write_bytes(original)

    def test_preparing_cell_exact_semantic_edge(self):
        r=xaml_routes(self.repo,self.index,"EditGrid")
        grid=[s for s in r["sites"] if s["class"]=="Example.CommandView" and s["element"]=="DataGrid"][0]
        self.assertEqual(grid["bindings"][0]["event"],"PreparingCellForEdit")
        self.assertEqual(grid["bindings"][0]["symbolId"],"prep")
        self.assertIn(("prep","save"),[(e["callerId"],e["calleeId"]) for e in r["calls"]])

    def test_element_name_same_document_candidate_only(self):
        r=xaml_routes(self.repo,self.index,"EditGrid")
        links=[link for site in r["sites"] for link in site.get("markupReferences",[])]
        self.assertEqual(len(links),1)
        self.assertEqual(links[0]["status"],"same-document name candidate")
        self.assertEqual(links[0]["runtimeStatus"],"unresolved")
        self.assertEqual(links[0]["target"]["file"],"src/GmcSmeta.App/Commands.xaml")
        self.assertEqual(links[0]["target"]["line"],8)
        self.assertNotIn("symbolId",links[0])
        self.assertFalse(any(site.get("markupReferences") for site in xaml_routes(self.repo,self.index,"IsOdd")["sites"]))

    def test_inline_template_part_exact_static_route(self):
        for name, line in (("TransportCaption", 16), ("TransportValue", 17)):
            with self.subTest(name=name):
                result = xaml_routes(self.repo, self.index, name)
                self.assertEqual(len(result["sites"]), 1)
                site = result["sites"][0]
                self.assertEqual(site["line"], line)
                self.assertEqual(site["status"], "markup evidence only")
                link = site["inlineTemplatePart"]
                self.assertEqual(link["status"], "inline template declaration")
                self.assertEqual(link["runtimeStatus"], "unresolved")
                self.assertIn("FindName", link["reason"])
                self.assertEqual((link["owner"]["name"], link["owner"]["element"], link["owner"]["line"]), ("TransportTile", "Button", 11))
                self.assertEqual((link["template"]["element"], link["template"]["line"]), ("ControlTemplate", 13))
                self.assertEqual((link["part"]["name"], link["part"]["line"]), (name, line))
                for record in (link["owner"], link["template"], link["part"]):
                    self.assertEqual(record["file"], "src/GmcSmeta.App/Commands.xaml")
                    self.assertGreater(record["column"], 0)
                    self.assertNotIn("symbolId", record)
                self.assertFalse(site["bindings"])
                self.assertFalse(result["calls"])
                self.assertFalse(result["symbols"])
        capped = xaml_routes(self.repo, self.index, "Transport", limit=2)
        self.assertEqual(len(capped["sites"]), 2)
        self.assertTrue(capped["truncated"])
        self.assertLessEqual(len(json.dumps(capped, ensure_ascii=False, separators=(",", ":")).encode()), MAX_JSON)

    def test_inline_template_dirty_markup_has_no_resolved_owner(self):
        original = self.xaml.read_bytes()
        try:
            self.xaml.write_text("changed checkout markup", encoding="utf-8")
            result = xaml_routes(self.repo, self.index, "TransportCaption")
            site = result["sites"][0]
            self.assertIn("worktree differs", site["markupState"])
            link = site["inlineTemplatePart"]
            self.assertEqual(link["status"], "unresolved")
            self.assertEqual(link["runtimeStatus"], "unresolved")
            self.assertNotIn("owner", link)
            self.assertNotIn("template", link)
            self.assertNotIn("part", link)
            self.assertFalse(result["calls"])
        finally:
            self.xaml.write_bytes(original)

    def test_inline_template_part_parser_fail_closed(self):
        before = ('<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" '
                  'xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" '
                  'xmlns:custom="clr-namespace:Example" x:Class="Example.View">')
        part = '<TextBlock x:Name="Part"/>'
        template = '<ControlTemplate TargetType="Button"><Border>' + part + '</Border></ControlTemplate>'
        prop = '<Button.Template>' + template + '</Button.Template>'
        button = '<Button x:Name="Owner">' + prop + '</Button>'
        def parse(markup):
            parts = {}
            cls, sites, commands, links = xaml_sites(markup.encode("utf-8"), inline_parts=parts)
            return parts, links
        positive, _ = parse(before + button + '</Grid>')
        self.assertEqual(len(positive), 1)
        self.assertEqual(next(iter(positive.values()))["owner"]["name"], "Owner")
        # No claim about runtime namescopes through indirect markup, and no guessing
        # duplicate/missing owner or template identities even in one pinned file.
        samples = {
            "missing owner name": button.replace(' x:Name="Owner"', ''),
            "duplicate owner": button + '<Button x:Name="Owner"/>',
            "duplicate part": button + '<TextBlock x:Name="Part"/>',
            "two name attributes": button.replace('x:Name="Part"', 'x:Name="Part" Name="Part"'),
            "nonliteral target": button.replace('TargetType="Button"', 'TargetType="{x:Type Button}"'),
            "wrong target": button.replace('TargetType="Button"', 'TargetType="TextBox"'),
            "template resource key": button.replace('TargetType="Button"', 'TargetType="Button" x:Key="Resource"'),
            "dynamic template": button.replace('x:Name="Owner"', 'x:Name="Owner" Template="{DynamicResource T}"'),
            "alias property": button.replace("Button.Template", "Control.Template"),
            "duplicate properties": '<Button x:Name="Owner">' + prop + '<Button.Template/></Button>',
            "multiple template children": button.replace(template, template + '<ControlTemplate/>'),
            "multiple visual roots": button.replace('</Border></ControlTemplate>', '</Border><Grid/></ControlTemplate>'),
            "wrong owner type": button.replace("Button", "Grid"),
            "custom owner": button.replace('<Button', '<custom:Button').replace('</Button', '</custom:Button'),
            "custom template descendant": button.replace('<Border>', '<custom:Border>').replace('</Border>', '</custom:Border>'),
            "nested popup": button.replace(part, '<Popup>' + part + '</Popup>'),
            "nested template": button.replace(part, '<DataTemplate>' + part + '</DataTemplate>'),
            "property wrapper": button.replace(part, '<Border.Tag>' + part + '</Border.Tag>'),
            "outer resources": '<Grid.Resources>' + button + '</Grid.Resources>',
            "outer custom scope": '<custom:Control>' + button + '</custom:Control>',
            "implicit style": '<Style><Setter>' + template + '</Setter></Style>',
            "explicit namescope": button.replace('<Border>', '<Border NameScope.NameScope="{Binding Scope}">'),
            "nested class": button.replace('<Border>', '<Border x:Class="Example.Nested">'),
            "keyed part": button.replace('x:Name="Part"', 'x:Name="Part" x:Key="Resource"'),
            "property-element names": button + '<TextBlock><TextBlock.Name>Part</TextBlock.Name></TextBlock>',
        }
        for reason, markup in samples.items():
            with self.subTest(reason=reason):
                parts, _ = parse(before + markup + '</Grid>')
                self.assertEqual(parts, {})
        parts, _ = parse(before.replace(' x:Class="Example.View"', '') + button + '</Grid>')
        self.assertEqual(parts, {})
        # A template-part declaration is NOT a root ElementName binding candidate.
        parts, links = parse(before + button + '<Border Tag="{Binding ElementName=Part}"/></Grid>')
        self.assertEqual(len(parts), 1)
        self.assertTrue(links)
        self.assertTrue(all("target" not in link for rows in links.values() for link in rows))

    def test_command_parser_fail_closed_unsupported_markup(self):
        samples = {
            "duplicate key": self.markup.replace("<Grid>", '<Grid><Grid.Resources><RoutedCommand x:Key="UploadCmd"/></Grid.Resources>'),
            "duplicate root binding": self.markup.replace("</Window.CommandBindings>", '<CommandBinding Command="{StaticResource UploadCmd}" CanExecute="CanUpload" Executed="ExecuteUpload"/></Window.CommandBindings>'),
            "nested binding": self.markup.replace("<Grid>", '<Grid><Grid.CommandBindings><CommandBinding Command="{StaticResource UploadCmd}" CanExecute="CanUpload" Executed="ExecuteUpload"/></Grid.CommandBindings>'),
            "dynamic resource": self.markup.replace("StaticResource UploadCmd","DynamicResource UploadCmd"),
            "explicit target": self.markup.replace('Command="{StaticResource UploadCmd}"/>', 'Command="{StaticResource UploadCmd}" CommandTarget="{Binding X}"/>'),
            "template": self.markup.replace("<Grid>", "<DataTemplate>").replace("</Grid>", "</DataTemplate>"),
            "merged dictionary": self.markup.replace("<RoutedCommand x:Key=\"UploadCmd\"/>", '<ResourceDictionary Source="Unknown.xaml"/><RoutedCommand x:Key="UploadCmd"/>'),
        }
        for reason, markup in samples.items():
            with self.subTest(reason=reason):
                _, _, commands, _=xaml_sites(markup.encode("utf-8"))
                self.assertEqual(commands,{})

    def test_element_name_duplicate_template_or_complex_unresolved(self):
        for markup in (
            self.markup.replace("<Grid>", '<Grid><ControlTemplate><Border x:Name="EditGrid"/></ControlTemplate>'),
            self.markup.replace('<Border Tag="{Binding ElementName=EditGrid}"/>','<DataTemplate><Border Tag="{Binding ElementName=EditGrid}"/></DataTemplate>')
        ):
            _,_,_,links=xaml_sites(markup.encode("utf-8"))
            self.assertTrue(links)
            self.assertTrue(all("target" not in link for rows in links.values() for link in rows))
        _,_,_,complex_links=xaml_sites(self.markup.replace("Binding ElementName=EditGrid","Binding Path=ActualWidth, ElementName=EditGrid").encode("utf-8"))
        self.assertFalse(complex_links)


if __name__=="__main__":
    unittest.main()
