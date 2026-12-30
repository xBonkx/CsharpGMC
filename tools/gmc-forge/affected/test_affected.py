"""Synthetic Git/semantic graph checks. No product build, SQL or index generation."""
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

import affected as module
from index_store import IndexStore, relevant

CORE_FILE = "src/GmcSmeta.Core/Writer.cs"
APP_FILE = "src/GmcSmeta.App/Window.cs"
OTHER_FILE = "src/GmcSmeta.App/Other.cs"
CORE_PK = "src/GmcSmeta.Core/GmcSmeta.Core.csproj"
APP_PK = "src/GmcSmeta.App/GmcSmeta.App.csproj"
TEST_PK = "tests/GmcSmeta.App.Checks/GmcSmeta.App.Checks.csproj"
CORE_TEST = "tests/GmcSmeta.Core.Tests/GmcSmeta.Core.Tests.csproj"
TEST_FILE = "tests/GmcSmeta.App.Checks/Check.cs"
RUNNER = "tests/GmcSmeta.App.Checks/Program.cs"
DOC = "docs/S1_START.md"
C = "GmcSmeta.Core:M:Writer.Write"
I = "GmcSmeta.Core:M:IWriter.Write"
A = "GMC-Smeta-Next:M:Window.Save"
O = "GMC-Smeta-Next:M:Other.Write"


class AffectedTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="forge-affected-test-")
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name).resolve() / "repo"
        self.root.mkdir()
        self.index = self.root.parent / "index.json"
        self.run_git("init", "-q")
        self.write(CORE_FILE, "void Write() {}\nvoid InterfaceWrite() {}\n")
        self.write(APP_FILE, "void Save() {}\n")
        self.write(OTHER_FILE, "void Write() {}\n")
        self.write(CORE_PK, '<Project Sdk="Microsoft.NET.Sdk"></Project>')
        self.write(APP_PK, '<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><ProjectReference Include="../GmcSmeta.Core/GmcSmeta.Core.csproj"/></ItemGroup></Project>')
        self.write(TEST_PK, '<Project><ItemGroup><ProjectReference Include="../../src/GmcSmeta.App/GmcSmeta.App.csproj"/></ItemGroup></Project>')
        self.write(CORE_TEST, '<Project><ItemGroup><ProjectReference Include="../../src/GmcSmeta.Core/GmcSmeta.Core.csproj"/></ItemGroup></Project>')
        self.write(TEST_FILE, "static int Run() => 0;\n")
        self.write(RUNNER, 'if (arg == "--fixture") return Check.Run();\n')
        self.write(DOC, "fixture-anchor\n")
        self.commit("base")
        self.base = self.head()
        self.catalog = {"schemaVersion": 1, "scenarios": [{
            "variantId": "fixture.save", "contextId": "fixture", "aliases": [], "feature": "fixture",
            "entryReferences": [{"path": APP_FILE, "signature": "void Save() {}"}],
            "testReference": {"path": TEST_FILE, "signature": "static int Run() => 0;"},
            "runner": {"path": RUNNER, "signature": 'if (arg == "--fixture") return Check.Run();', "flag": "--fixture"},
            "taskReference": {"path": DOC, "locator": "fixture-anchor"},
        }]}

    def run_git(self, *args):
        # Local disposable repo; never configure global Git or touch a remote.
        out = subprocess.run(["git", "-C", str(self.root), "-c", "user.name=Forge Test",
                              "-c", "user.email=forge-test@example.invalid", *args],
                             capture_output=True, check=True)
        return out.stdout.decode("utf-8").strip()

    def write(self, rel, text):
        p = self.root / rel
        p.parent.mkdir(parents=True, exist_ok=True)
        p.write_text(text, encoding="utf-8", newline="\n")

    def commit(self, msg):
        self.run_git("add", "--all")
        self.run_git("commit", "-qm", msg)

    def head(self):
        return self.run_git("rev-parse", "HEAD")

    def graph(self, *, moved=None):
        def definition(s, path, line):
            return {"id": s, "name": s.rsplit(".", 1)[-1], "container": "fixture", "kind": "Method",
                    "signature": "fixture", "file": path, "line": line, "column": 1, "assembly": s.split(":")[0]}
        core = moved or CORE_FILE
        defs = [definition(A, APP_FILE, 1), definition(O, OTHER_FILE, 1)]
        if (self.root / core).is_file():
            defs += [definition(C, core, 1), definition(I, core, 2)]
        files = []
        fp = hashlib.sha256()
        for p in sorted(self.run_git("ls-files", "-z").split("\0")):
            if relevant(p):
                sha = hashlib.sha256((self.root / p).read_bytes()).hexdigest()
                files.append({"path": p, "sha256": sha})
                fp.update((p + "\0" + sha + "\n").encode())
        refs, calls, relations = [], [], []
        if (self.root / core).is_file():
            refs = [{"symbolId": I, "callerId": A, "file": APP_FILE, "line": 1, "column": 1, "kind": "name"},
                    {"symbolId": C, "callerId": None, "file": APP_FILE, "line": 1, "column": 1, "kind": "name"}]
            calls = [{"callerId": A, "calleeId": I, "file": APP_FILE, "line": 1, "column": 1, "kind": "invocation"}]
            relations = [{"sourceId": C, "targetId": I, "file": core, "line": 1, "column": 1, "kind": "implements"}]
        data = {"schemaVersion": 1, "repoSha": self.head(), "sourceFingerprint": fp.hexdigest(),
                "files": files, "definitions": defs, "references": refs, "calls": calls, "relations": relations,
                "diagnostics": {"completeness": "partial"}}
        self.index.write_text(json.dumps(data), encoding="utf-8")
        return data

    def analyze(self, **kw):
        base = kw.pop("base", self.base)
        return module.affected(str(self.root), str(self.index), base, catalog=self.catalog, **kw)

    def changed_core(self):
        self.write(CORE_FILE, "void Write() {}\nvoid InterfaceWrite() {}\n// edit\n")
        self.commit("edit core")
        self.graph()

    def test_graph_cross_assembly_and_scenario(self):
        self.changed_core()
        result = self.analyze()
        self.assertEqual(result["analysisStatus"], "CANDIDATES_ONLY")
        self.assertFalse(result["complete"] or result["safeToSkip"] or result["executionAllowed"] or result["currentPass"])
        self.assertTrue(result["fullRegressionRequiredBeforeRelease"])
        self.assertIn("partial_semantic_graph", result["unknownReasons"])
        self.assertIn("unattributed_reference", result["unknownReasons"])
        projects = {p["project"] for p in result["projectCandidates"]}
        self.assertTrue({CORE_PK, APP_PK, TEST_PK, CORE_TEST} <= projects)
        scenario = result["scenarioCandidates"][0]
        self.assertEqual(scenario["selection"], "direct_or_graph_candidate")
        self.assertTrue(scenario["runnerResolved"])
        self.assertEqual(scenario["entries"][0]["evidence"], "exact_reached_symbol")
        self.assertEqual(scenario["entries"][0]["chain"][0]["symbolId"], A)
        store = IndexStore(self.root, self.index)
        data = store.fresh()
        seen, _, _, _, cap = module.walk(store, data, {CORE_FILE}, set())
        self.assertIn(A, seen)
        self.assertNotIn(O, seen)  # same name alone is not a dependency
        self.assertFalse(cap)

    def test_exact_changed_pointer_distinguishes_neighbouring_runner_and_task_lines(self):
        self.write(TEST_FILE,"static int Run() => 1;\n")
        self.catalog["scenarios"][0]["testReference"]["signature"]="static int Run() => 1;"
        first=self.catalog["scenarios"][0]
        second=dict(first,variantId="aaa.file-review",testReference={"path":RUNNER,"signature":first["runner"]["signature"]})
        self.catalog["scenarios"].append(second)
        self.write(RUNNER,'if (arg == "--fixture") return Check.Run();\n// unrelated runner change\n')
        self.write(DOC,"fixture-anchor\nnew unrelated line\n")
        self.commit("test declaration and unrelated neighbours")
        self.graph()
        result=self.analyze()
        row,review=result["scenarioCandidates"]
        self.assertEqual(row["variantId"],"fixture.save")
        self.assertEqual(review["variantId"],"aaa.file-review")
        self.assertTrue(review["directTestOrTaskChange"])
        evidence={p["role"]:p for p in row["directPointerEvidence"]}
        self.assertEqual(evidence["test"]["evidence"],"exact_changed_locator_line")
        self.assertEqual(evidence["test"]["line"],1)
        self.assertEqual(evidence["runner"]["evidence"],"changed_file_review")
        self.assertEqual(evidence["task"]["evidence"],"changed_file_review")
        self.assertTrue(row["directTestOrTaskChange"] and row["runnerResolved"])
        self.assertFalse(result["safeToSkip"] or row["executionAllowed"] or row["currentPass"])
        self.assertIn("full_release_regression",result["requiredChecks"])
        # A stale registered declaration is not counted as an exact changed test.
        self.catalog["scenarios"][0]["testReference"]["signature"]="static int Run() => 0;"
        stale=next(r for r in self.analyze()["scenarioCandidates"] if r["variantId"]=="fixture.save")
        self.assertFalse(stale["runnerResolved"])
        self.assertEqual(stale["directPointerEvidence"][0]["evidence"],"unresolved_current_pointer")

    def test_pointer_deletion_only_keeps_file_review(self):
        self.write(RUNNER,'if (arg == "--fixture") return Check.Run();\n// removable\n')
        self.commit("before deletion")
        base=self.head()
        self.write(RUNNER,'if (arg == "--fixture") return Check.Run();\n')
        self.commit("delete neighbour")
        self.graph()
        row,=self.analyze(base=base)["scenarioCandidates"]
        evidence,=row["directPointerEvidence"]
        self.assertEqual(evidence["role"],"runner")
        self.assertEqual(evidence["evidence"],"changed_file_review")
        self.assertTrue(row["directTestOrTaskChange"])

    def test_existing_store_parity_and_local_git_scope(self):
        self.changed_core()
        baseline=self.analyze()
        store=IndexStore(self.root,self.index)
        original={key:os.environ.get(key) for key in ("GIT_NO_LAZY_FETCH","GIT_TERMINAL_PROMPT")}
        with patch.object(store,"fresh",wraps=store.fresh) as fresh:
            actual=module.affected_with_store(store,self.base,catalog=self.catalog)
            self.assertEqual(fresh.call_count,1)
        self.assertEqual(actual,baseline)
        self.assertEqual({key:os.environ.get(key) for key in original},original)
        with self.assertRaises(ValueError):
            module.affected_with_store(store,"HEAD",catalog=self.catalog)
        self.assertEqual({key:os.environ.get(key) for key in original},original)

    def test_handoff_and_forge_queue_do_not_broaden_product_checks(self):
        for path in ("CURRENT_TASK.md","tools/local-qa/todo_queue.py","tools/local-qa/test_todo_queue.py"):
            self.write(path,"fixture tooling or documentation")
        self.commit("Forge only")
        self.graph()
        r=self.analyze()
        self.assertEqual({x["category"] for x in r["changes"]},{"documentation","tooling"})
        self.assertEqual(r["unknownReasons"],[])
        self.assertEqual(r["projectCandidatesTotal"],0)
        self.assertEqual(r["scenarioCandidatesTotal"],0)
        self.assertEqual(r["requiredChecks"],["full_release_regression","Forge_tooling_tests"])
        self.assertFalse(r["safeToSkip"] or r["executionAllowed"])
        self.assertNotEqual(module.category("RELEASE_VERSION"),"documentation")
        self.assertNotEqual(module.category("tools/local-qa/Invoke-IsolatedWpf.ps1"),"tooling")

    def test_deleted_rename_broadens(self):
        moved = "src/GmcSmeta.Core/Moved.cs"
        (self.root / CORE_FILE).rename(self.root / moved)
        self.commit("rename")
        self.graph(moved=moved)
        result = self.analyze()
        self.assertEqual({x["status"] for x in result["changes"]}, {"A", "D"})
        self.assertIn("deletion_rename_type_or_other_unknown", result["unknownReasons"])
        self.assertEqual(result["fallback"], "all_project_review")

    def test_xaml_sql_unknown_fallback(self):
        self.write("src/GmcSmeta.App/View.xaml", "<Window/>")
        self.write("src/GmcSmeta.Core/change.sql", "-- fixture")
        self.commit("xaml/sql")
        self.graph()
        result = self.analyze()
        self.assertTrue({"unmodeled_xaml", "unmodeled_sql"} <= set(result["unknownReasons"]))
        self.assertEqual(result["fallback"], "all_project_review")
        self.assertEqual(result["scenarioCandidates"][0]["selection"], "fallback_review")
        self.assertIn("review_WPF_SQL_UndoRedo_two_client_as_applicable", result["requiredChecks"])

    def test_same_sha_no_candidate_or_false_skip(self):
        self.graph()
        result = self.analyze(base=self.head())
        self.assertEqual(result["changes"], [])
        self.assertEqual(result["scenarioCandidates"], [])
        self.assertEqual(result["projectCandidates"], [])
        self.assertFalse(result["safeToSkip"])

    def test_dirty_and_untracked_rejected(self):
        self.graph()
        self.write(CORE_FILE, "changed")
        with self.assertRaises(ValueError):
            self.analyze()
        self.run_git("checkout", "--", CORE_FILE)
        self.write("src/GmcSmeta.Core/Untracked.cs", "untracked")
        with self.assertRaises(ValueError):
            self.analyze()

    def test_wrong_workspace_and_foreign_base(self):
        self.graph()
        with self.assertRaises(ValueError):
            module.affected(str(self.root / "src"), str(self.index), self.base, catalog=self.catalog)
        for base in ("main", "HEAD", "a" * 40, "../outside"):
            with self.subTest(base=base), self.assertRaises(ValueError):
                self.analyze(base=base)

    def test_stale_graph_and_missing_cache_proof(self):
        self.graph()
        with self.assertRaises(ValueError):
            self.analyze(verify_cache=True)
        self.write(DOC, "new doc")
        self.commit("docs only")
        with self.assertRaises(ValueError):
            self.analyze()

    def test_byte_budget_preserves_scenarios_then_projects(self):
        changes = [{"file": str(i), "details": "x" * 400} for i in range(50)]
        projects = [{"project": str(i), "details": "p" * 210} for i in range(35)]
        scenarios = [{"variantId": str(i), "evidence": "e" * 2200} for i in range(10)]
        result = module.cap_payload({"changes": changes, "projectCandidates": projects,
                                     "scenarioCandidates": scenarios, "truncated": False,
                                     "safeToSkip": False, "fullRegressionRequiredBeforeRelease": True}, 50)
        self.assertEqual(result["scenarioCandidates"], scenarios)
        self.assertEqual(result["projectCandidates"], projects)
        self.assertLess(len(result["changes"]), len(changes))
        self.assertEqual(result["changes"], changes[:len(result["changes"])])
        for name, rows in (("changes", changes), ("projectCandidates", projects),
                           ("scenarioCandidates", scenarios)):
            self.assertEqual(result[name + "Total"], len(rows))
        self.assertTrue(result["truncated"])
        self.assertFalse(result["safeToSkip"])
        self.assertTrue(result["fullRegressionRequiredBeforeRelease"])
        self.assertLessEqual(len(module.compact(result).encode("utf-8")), module.LIMIT_BYTES)

    def test_byte_budget_can_trim_scenarios_only_after_lower_priority(self):
        scenarios = [{"variantId": str(i), "evidence": "e" * 16000} for i in range(4)]
        result = module.cap_payload({"changes": [{"file": "a"}],
                                     "projectCandidates": [{"project": "b"}],
                                     "scenarioCandidates": scenarios, "truncated": False}, 50)
        self.assertEqual(result["changes"], [])
        self.assertEqual(result["projectCandidates"], [])
        self.assertEqual(result["scenarioCandidates"], scenarios[:1])
        self.assertEqual(result["scenarioCandidatesTotal"], 4)
        self.assertEqual(result["changesTotal"], 1)
        self.assertEqual(result["projectCandidatesTotal"], 1)
        self.assertTrue(result["truncated"])
        self.assertEqual(result["fallback"], "broadened_review_required_output_or_graph_incomplete")
        self.assertLessEqual(len(module.compact(result).encode("utf-8")), module.LIMIT_BYTES)

    def test_graph_budget_output_budget(self):
        self.changed_core()
        store = IndexStore(self.root, self.index)
        unknown = set()
        _, _, _, _, cap = module.walk(store, store.fresh(), {CORE_FILE}, unknown, symbol_cap=1)
        self.assertTrue(cap)
        self.assertIn("graph_budget_or_depth", unknown)
        result = self.analyze(limit=1)
        self.assertTrue(result["truncated"])
        self.assertFalse(result["safeToSkip"])
        self.assertLessEqual(len(json.dumps(result, ensure_ascii=False).encode("utf-8")), module.LIMIT_BYTES)

    def test_moving_head_refused(self):
        self.graph()
        original = module.clean_checkout
        visits = 0

        def move_at_end(root):
            nonlocal visits
            visits += 1
            if visits == 2:
                self.run_git("commit", "--allow-empty", "-qm", "move head during analysis")
            original(root)

        with patch.object(module, "clean_checkout", move_at_end), self.assertRaisesRegex(ValueError, "HEAD"):
            self.analyze()

    def test_hidden_tracked_rejected(self):
        self.graph()
        self.run_git("update-index", "--assume-unchanged", CORE_FILE)
        with self.assertRaisesRegex(ValueError, "Hidden"):
            self.analyze()


if __name__ == "__main__":
    unittest.main()
