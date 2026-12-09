import tempfile
import unittest
from pathlib import Path

from menu_inventory import candidates, git, snapshot, validate_review, REVIEW_FIELDS, write_csv, resolve_review_sources, coverage_report, load_review_json

class MenuInventoryTests(unittest.TestCase):
    def test_candidate_routes_and_default_editors(self):
        cs = list(candidates("var menu = new ContextMenu();\nPreviewMouseRightButtonDown += Click;\nvar e = new TextBox();", "cs"))
        self.assertEqual(["menu"], cs[0][1])
        self.assertIn("route", cs[1][1])
        self.assertIn("editor", cs[2][1])
        py = list(candidates("menu = QMenu(self)\nself.customContextMenuRequested.connect(open_menu)\nQMessageBox.exec()", "py"))
        self.assertEqual(3, len(py))
        self.assertIn("dialog", py[2][1])
        self.assertIn("menu", list(candidates("<DataGrid.ContextMenu>", "xaml"))[0][1])

    def test_committed_tree_only_and_exclusions(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            git(root, "init")
            git(root, "config", "user.name", "test")
            git(root, "config", "user.email", "test@example.invalid")
            (root / "Меню с пробелами.cs").write_text("new ContextMenu();\n", encoding="utf-8")
            (root / "no_menu.cs").write_text("class Empty {}\n", encoding="utf-8")
            (root / "skip.g.cs").write_text("new ContextMenu();\n", encoding="utf-8")
            (root / "test_menu.py").write_text("QMenu()\n", encoding="utf-8")
            git(root, "add", ".")
            git(root, "commit", "-m", "fixture")
            (root / "Меню с пробелами.cs").write_text("no menu", encoding="utf-8")
            cs = snapshot(root, "HEAD", {"cs", "xaml"})
            py = snapshot(root, "HEAD", {"py"})
            self.assertEqual(2, cs["scanned_files"])
            self.assertEqual({"no_menu.cs": 0, "Меню с пробелами.cs": 1},
                             {entry["path"]: entry["candidate_count"] for entry in cs["files"]})
            self.assertIn("skip.g.cs", cs["excluded"])
            self.assertEqual("Меню с пробелами.cs", cs["candidates"][0]["path"])
            self.assertEqual("test", py["candidates"][0]["scope"])
            self.assertEqual(cs, snapshot(root, "HEAD", {"cs", "xaml"}))

    def test_review_requires_two_real_sources_for_match(self):
        rows = [dict(candidate_id="p", language="python", scope="source"),
                dict(candidate_id="c", language="csharp", scope="source"),
                dict(candidate_id="t", language="csharp", scope="test")]
        command = {field: "N/A" for field in REVIEW_FIELDS}
        command.update(menu_id="estimate", state="editable", command_id="delete",
                       text="Delete", order=0, enabled="editable only", visible="yes",
                       python_candidate_ids=["p"], csharp_candidate_ids=["c"], classification="MATCH")
        self.assertEqual(1, validate_review([command], rows))
        with self.assertRaises(ValueError):
            validate_review([command, command], rows)
        with self.assertRaises(ValueError):
            validate_review([{**command, "csharp_candidate_ids": []}], rows)
        with self.assertRaises(ValueError):
            validate_review([{**command, "python_candidate_ids": ["c"]}], rows)
        with self.assertRaises(ValueError):
            validate_review([{**command, "classification": "DONE"}], rows)
        with self.assertRaises(ValueError):
            validate_review([{**command, "enabled": "unknown"}], rows)

        with self.assertRaises(ValueError):
            validate_review([{**command, "csharp_candidate_ids": ["t"]}], rows)
        with self.assertRaises(ValueError):
            validate_review([{**command, "classification": "EXTENSION", "csharp_candidate_ids": []}], rows)
        with self.assertRaises(ValueError):
            validate_review([command], rows + [rows[0]])
        with self.assertRaises(ValueError):
            validate_review([{**command, "menu_id": " estimate "}], rows)
        with self.assertRaises(ValueError):
            validate_review([{**command, "handler": " UNKNOWN "}], rows)
        with self.assertRaises(ValueError):
            validate_review([{**command, "notes": "TBD"}], rows)

    def test_duplicate_json_fields_and_unexplained_classification_are_rejected(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "review.json"
            path.write_text('[{"command_id":"delete","command_id":"restore"}]', encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "Duplicate JSON field: command_id"):
                load_review_json(path)
            path.write_text('[{"candidate_id":"c","reason":"test only"}]', encoding="utf-8")
            self.assertEqual("c", load_review_json(path)[0]["candidate_id"])

        rows = [dict(candidate_id="c", language="csharp", scope="source")]
        command = {field: "N/A" for field in REVIEW_FIELDS}
        command.update(menu_id="estimate", state="editable", command_id="delete",
                       text="Delete", order=0, enabled="editable only", visible="yes",
                       python_candidate_ids=[], csharp_candidate_ids=["c"], classification="EXTENSION")
        with self.assertRaisesRegex(ValueError, "specific explanation"):
            validate_review([command], rows)
        with self.assertRaisesRegex(ValueError, "classification"):
            validate_review([{**command, "classification": []}], rows)
        self.assertEqual(1, validate_review(
            [{**command, "notes": "C# only: an explicit new command"}], rows))

    def test_identity_placeholders_are_rejected(self):
        rows = [dict(candidate_id="p", language="python", scope="source"),
                dict(candidate_id="c", language="csharp", scope="source")]
        command = {field: "N/A" for field in REVIEW_FIELDS}
        command.update(menu_id="estimate", state="editable", command_id="delete", order=0,
                       python_candidate_ids=["p"], csharp_candidate_ids=["c"], classification="MATCH")
        self.assertEqual(1, validate_review([command], rows))
        for field in ("menu_id", "state", "command_id"):
            for value in ("UNKNOWN", "ToDo", "TBD", "unverified", "REVIEW", "N/A", "None", "-"):
                with self.subTest(field=field, value=value), self.assertRaisesRegex(ValueError, "placeholder"):
                    validate_review([{**command, field: value}], rows)

    def test_exclusion_placeholders_are_rejected(self):
        rows = [{"candidate_id": "c"}]
        for reason in ("UNKNOWN", "ToDo", "TBD", "unverified", "REVIEW", "N/A", " None ", "-"):
            with self.subTest(reason=reason), self.assertRaisesRegex(ValueError, "specific reason"):
                coverage_report([], rows, [{"candidate_id": "c", "reason": reason}])
        self.assertTrue(coverage_report([], rows, [{"candidate_id": "c", "reason": "test fixture only"}])["complete"])

    def test_resolved_sources_keep_revision_path_line_and_scope(self):
        rows = [dict(candidate_id="p", language="python", scope="source", revision="py-sha", path="ui/menu.py", line=7),
                dict(candidate_id="c", language="csharp", scope="source", revision="cs-sha", path="Menu.cs", line=12)]
        command = dict(menu_id="estimate", state="editable", command_id="delete",
                       python_candidate_ids=["p"], csharp_candidate_ids=["c"])
        resolved = resolve_review_sources([command], rows)[0]
        self.assertEqual("delete", resolved["command_id"])
        self.assertEqual(dict(candidate_id="p", scope="source", revision="py-sha", path="ui/menu.py", line=7),
                         resolved["python"][0])
        self.assertEqual(12, resolved["csharp"][0]["line"])

    def test_coverage_requires_every_candidate_and_rejects_bad_exclusions(self):
        rows = [{"candidate_id": item} for item in ("p", "c", "t")]
        review = [{"python_candidate_ids": ["p"], "csharp_candidate_ids": ["c"]}]
        partial = coverage_report(review, rows, [])
        self.assertEqual(["t"], partial["unreviewed_candidate_ids"])
        self.assertFalse(partial["complete"])
        good = [{"candidate_id": "t", "reason": "test fixture only"}]
        complete = coverage_report(review, rows, good)
        self.assertTrue(complete["complete"])
        self.assertEqual((3, 2, 1, 0), tuple(complete[k] for k in ("total", "mapped", "excluded", "remaining")))
        self.assertEqual(3, coverage_report([], rows, [])["remaining"])
        for bad in ([{"candidate_id": "c", "reason": "mapped"}],
                    [{"candidate_id": "x", "reason": "absent"}],
                    good + good, [{"candidate_id": "t", "reason": " TODO "}],
                    {}, [{"candidate_id": "t", "reason": ""}]):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                coverage_report(review, rows, bad)

    def test_csv_escapes_formula_candidate_without_overwrite(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "rows.csv"
            write_csv(path, [{"source": "=unsafe()"}])
            self.assertIn("'=unsafe()", path.read_text(encoding="utf-8-sig"))
            with self.assertRaises(FileExistsError):
                write_csv(path, [])

if __name__ == "__main__":
    unittest.main()
