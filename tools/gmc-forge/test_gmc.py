"""Thin Forge CLI translation tests; no product builds, index generation or SQL."""
from __future__ import annotations

import contextlib
import io
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

import gmc


class TranslationTests(unittest.TestCase):
    def assert_launch(self, argv, script, expected):
        with patch.object(gmc, "_launch", return_value=19) as launch:
            self.assertEqual(gmc.main(argv), 19)
            launch.assert_called_once_with(script, expected)

    def test_build_and_test_translate_only_explicit_log(self):
        for command, kind in gmc.OUTPUT_KINDS.items():
            with self.subTest(command=command):
                self.assert_launch(
                    [command, "--log", "original.log", "--exit-code", "0"],
                    gmc.OUTPUT_CLI,
                    ["summary", "--kind", kind, "--log", "original.log", "--exit-code", "0"],
                )

    def test_run_has_explicit_boundary_and_exact_argv_no_default_command(self):
        args = ["python", "-c", "print('x & y')", "--log", "child value"]
        self.assert_launch(
            ["test", "--log", "full.log", "--json", "--", *args],
            gmc.OUTPUT_CLI,
            ["run", "--kind", "test", "--log", "full.log", "--json", "--", *args],
        )
        with patch.object(gmc, "_launch") as launch, contextlib.redirect_stderr(io.StringIO()):
            self.assertEqual(gmc.main(["build", "--log", "new.log", "--"]), 2)
            launch.assert_not_called()

    def test_generic_query_passes_existing_schema_and_raw_json(self):
        raw = '{"symbol":"Type.Member; x","limit":7}'
        self.assert_launch(
            ["--repo", "R path", "--index", "I path", "query", "references", raw],
            gmc.SERVER_CLI,
            ["--repo", "R path", "--index", "I path", "query", "references", raw],
        )

    def test_semantic_aliases_share_existing_tool_names_and_payloads(self):
        cases = [
            (["find", "--mechanism", "queue", "--limit", "6"], "find_mechanism", {"query": "queue", "limit": 6}),
            (["find", "Name"], "search_symbols", {"query": "Name"}),
            (["context", "R33", "--limit", "10"], "context_pack", {"task_id": "R33", "limit": 10}),
            (["route", "Save_Click", "--depth", "2"], "xaml_routes", {"query": "Save_Click", "depth": 2}),
            (["refs", "Type.Имя", "--limit", "4"], "references", {"symbol": "Type.Имя", "limit": 4}),
        ]
        for argv, tool, payload in cases:
            with self.subTest(tool=tool), patch.object(gmc, "_launch", return_value=0) as launch:
                self.assertEqual(gmc.main([*argv, "--repo", "R", "--index", "I"]), 0)
                script, args = launch.call_args.args
                self.assertEqual(script, gmc.SERVER_CLI)
                self.assertEqual(args[:6], ["--repo", "R", "--index", "I", "query", tool])
                self.assertEqual(json.loads(args[6]), payload)

    def test_explicit_cache_mode_all_semantic_aliases(self):
        cases = [
            ["query", "status"], ["find", "Name"], ["find", "--mechanism", "queue"],
            ["context", "R33"], ["route", "Save_Click"], ["refs", "Type.Member"],
        ]
        for argv in cases:
            for outer in (False, True):
                with self.subTest(argv=argv, outer=outer), patch.object(gmc, "_launch", return_value=0) as launch:
                    flag = ["--verify-cache"]
                    cli = [*flag, *argv] if outer else [*argv, *flag]
                    self.assertEqual(gmc.main([*cli, "--repo", "R", "--index", "I"]), 0)
                    script, args = launch.call_args.args
                    self.assertEqual(script, gmc.SERVER_CLI)
                    self.assertEqual(args[:6], ["--repo", "R", "--index", "I", "--verify-cache", "query"])
                    self.assertEqual(args.count("--verify-cache"), 1)
        self.assert_launch(["--verify-cache", "query", "status", "--repo", "R", "--index", "I", "--verify-cache"],
                           gmc.SERVER_CLI, ["--repo", "R", "--index", "I", "--verify-cache", "query", "status", "{}"])

    def test_verify_delegates_plan_only(self):
        self.assert_launch(["verify", "R33", "--repo", "R path", "--index", "I path", "--limit", "3"],
                           gmc.VERIFY_CLI, ["R33", "--repo", "R path", "--index", "I path", "--limit", "3"])
        self.assert_launch(["--repo", "R", "verify", "R33"], gmc.VERIFY_CLI, ["R33", "--repo", "R"])
        for flag, argv in ((["--verify-cache"], ["verify", "R33", "--repo", "R", "--index", "I"]),
                           ([], ["verify", "R33", "--repo", "R", "--index", "I", "--verify-cache"])):
            self.assert_launch([*flag, *argv], gmc.VERIFY_CLI,
                               ["R33", "--repo", "R", "--index", "I", "--verify-cache"])
        for argv in (["verify", "R33"], ["verify", "R33", "--repo", "R", "--execute"]):
            with self.subTest(argv=argv), patch.object(gmc, "_launch") as launch, contextlib.redirect_stderr(io.StringIO()):
                with self.assertRaises(SystemExit) as failure:
                    gmc.main(argv)
                self.assertEqual(failure.exception.code, 2)
                launch.assert_not_called()

    def test_lab_requires_explicit_plan_and_only_allows_review_options(self):
        opts = ["--repo", "R path", "--case", "ordinary-two-wpf",
                "--fixture", "F path", "--run-dir", "D path", "--exe", "E path"]
        self.assert_launch(["lab", "--plan", *opts], gmc.LAB_CLI, opts)
        bad = [
            ["lab", *opts], ["lab", "--pl", *opts], ["lab", "--plan", *opts[:-2]],
            *[["lab", "--plan", *opts, flag] for flag in ("--run", "--execute", "--restore", "--sql", "--verify-cache")],
            ["--index", "I", "lab", "--plan", *opts],
            ["--repo", "other", "lab", "--plan", *opts],
            ["lab", "--plan", *opts, "--", "python", "-c", "anything"],
        ]
        for argv in bad:
            with self.subTest(argv=argv), patch.object(gmc, "_launch") as launch, contextlib.redirect_stderr(io.StringIO()):
                with self.assertRaises(SystemExit) as failure:
                    gmc.main(argv)
                self.assertEqual(failure.exception.code, 2)
                launch.assert_not_called()

    def test_exact_workspace_required_and_conflicting_rejected_without_launch(self):
        bad = [
            ["context", "R33"],
            ["route", "Save_Click", "--repo", "R"],
            ["--repo", "R", "--index", "I", "refs", "A", "--repo", "Other"],
            ["--repo", "R", "--index", "I", "find", "Name", "--mechanism", "queue"],
            ["--repo", "R", "--index", "I", "find"],
        ]
        for args in bad:
            with self.subTest(args=args), patch.object(gmc, "_launch") as launch, contextlib.redirect_stderr(io.StringIO()):
                with self.assertRaises(SystemExit) as failure:
                    gmc.main(args)
                self.assertEqual(failure.exception.code, 2)
                launch.assert_not_called()

    def test_subprocess_uses_argv_shell_false_and_inherits_exit(self):
        with patch.object(gmc.subprocess, "run") as run:
            run.return_value.returncode = 9
            value = gmc._launch(gmc.SERVER_CLI, ["--repo", "A; B", "--index", "x", "query", "status", "{}"])
            self.assertEqual(value, 9)
            run.assert_called_once_with(
                [sys.executable, "-B", str(gmc.SERVER_CLI), "--repo", "A; B", "--index", "x", "query", "status", "{}"],
                shell=False, check=False,
            )


class EntryPointTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)

    def cli(self, *args):
        return subprocess.run(
            [sys.executable, "-B", str(Path(gmc.__file__)), *map(str, args)],
            stdout=subprocess.PIPE, stderr=subprocess.PIPE, check=False,
        )

    def test_real_build_summary_retains_full_log_no_default_build(self):
        p = self.root / "build.log"
        raw = b"Build succeeded.\n    0 Warning(s)\n    0 Error(s)\n"
        p.write_bytes(raw)
        proc = self.cli("build", "--log", p, "--exit-code", 0, "--json")
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertEqual(json.loads(proc.stdout)["status"], "PASS")
        self.assertEqual(p.read_bytes(), raw)
        absent = self.root / "missing.log"
        proc = self.cli("build", "--log", absent)
        self.assertEqual(proc.returncode, 2)
        self.assertFalse(absent.exists())  # no implicit dotnet build/run

    def test_real_explicit_test_wrapper_and_generic_perf_preserve_exit(self):
        p = self.root / "test.log"
        proc = self.cli(
            "test", "--log", p, "--json", "--", sys.executable, "-c",
            "print('FULL_PRIVATE_DETAIL'); print('Passed! : Failed: 0, Passed: 2, Skipped: 0, Total: 2')",
        )
        self.assertEqual(proc.returncode, 0, proc.stderr)
        result = json.loads(proc.stdout)
        self.assertEqual((result["status"], result["tests_total"]), ("PASS", 2))
        self.assertIn(b"FULL_PRIVATE_DETAIL", p.read_bytes())
        self.assertNotIn(b"FULL_PRIVATE_DETAIL", proc.stdout)
        perf = self.root / "perf.log"
        proc = self.cli("perf", "--log", perf, "--json", "--", sys.executable, "-c", "import sys; sys.exit(7)")
        self.assertEqual(proc.returncode, 7)
        self.assertEqual(json.loads(proc.stdout)["status"], "FAIL")

    def test_real_lab_plan_refuses_missing_fixture_without_creation(self):
        fixture = self.root / "missing-manifest.json"
        run = self.root / "missing-run"
        exe = self.root / "missing.exe"
        repo = Path(gmc.__file__).resolve().parents[2]
        proc = self.cli("lab", "--plan", "--repo", repo, "--case", "ordinary-two-wpf",
                        "--fixture", fixture, "--run-dir", run, "--exe", exe)
        self.assertEqual(proc.returncode, 2)
        result = json.loads(proc.stdout)
        self.assertEqual(result["status"], "BLOCKED")
        self.assertFalse(result["executionAllowed"])
        self.assertFalse(result["accepted"])
        self.assertEqual(list(self.root.iterdir()), [])

    def test_existing_semantic_cli_locally_refuses_missing_index(self):
        # This exercises the actual delegated CLI error path, not an index
        # construction or a product command; no files are created by Forge.
        repo = self.root / "repo"
        repo.mkdir()
        index = self.root / "missing-index.json"
        proc = self.cli("query", "--repo", repo, "--index", index, "status", "{}")
        self.assertEqual(proc.returncode, 2)
        self.assertIn("error", json.loads(proc.stdout))
        self.assertFalse(index.exists())
        self.assertEqual(list(repo.iterdir()), [])


if __name__ == "__main__":
    unittest.main()
