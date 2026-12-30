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

    def test_perf_trace_delegates_only_offline_parser(self):
        opts = ["--trace", "first path.csv", "--trace=next.csv", "--expected-sha", "a"*40,
                "--log", "observed.log", "--exit-code", "0"]
        self.assert_launch(["perf", *opts], gmc.PERF_TRACE_CLI, opts)
        for args in ([*opts, "--", "python", "-c", "anything"],
                     ["--expected-sha", "a"*40, "--", "python"],
                     ["--trace=x", "--"]):
            with self.subTest(args=args), patch.object(gmc, "_launch") as launch, contextlib.redirect_stderr(io.StringIO()):
                self.assertEqual(gmc.main(["perf", *args]), 2)
                launch.assert_not_called()
        # The child's own --trace argument after an explicit executable
        # keeps its original semantics; only wrapper options select mode.
        self.assert_launch(["perf", "--log", "existing.log", "--", "child", "--trace", "x"],
                           gmc.OUTPUT_CLI, ["run", "--kind", "generic", "--log", "existing.log", "--", "child", "--trace", "x"])

    def test_perf_sql_profile_is_an_explicit_offline_mode(self):
        opts = ["--expected-sha", "a"*40, "--run-evidence", "run.json", "--operation-profile", "ops.json", "--artifact-assertion", "review.json"]
        self.assert_launch(["perf", "--sql-profile", *opts], gmc.SQL_PROFILE_CLI, opts)
        for extra in (["--", "python"], ["--trace", "other.csv"], ["--physical-log", "other.log"]):
            with patch.object(gmc, "_launch") as launch, contextlib.redirect_stderr(io.StringIO()):
                if extra[0] == "--":
                    self.assertEqual(gmc.main(["perf", "--sql-profile", *opts, *extra]), 2)
                else:
                    with self.assertRaises(SystemExit) as failure:
                        gmc.main(["perf", "--sql-profile", *opts, *extra])
                    self.assertEqual(failure.exception.code, 2)
                launch.assert_not_called()

    def test_perf_physical_delegates_offline_only(self):
        opts = ["--physical-log", "exact.log", "--expected-sha", "a"*40,
                "--physical-mode", "chaos-27001", "--exit-code", "0", "--physical-proof", "proof.json"]
        self.assert_launch(["perf", *opts], gmc.PERF_TRACE_CLI, opts)
        for option in ("--physical-log", "--physical-proof", "--physical-mode"):
            with self.subTest(option=option), patch.object(gmc, "_launch") as launch, contextlib.redirect_stderr(io.StringIO()):
                self.assertEqual(gmc.main(["perf", option, "x", "--", "python"]), 2)
                launch.assert_not_called()

    def test_audit_docs_delegates_only_read_only_options(self):
        opts = ["--repo", "R path", "--limit", "3"]
        self.assert_launch(["audit", "--docs", *opts], gmc.DOC_AUDIT_CLI, opts)
        self.assert_launch(["audit", "--docs", *opts, "--scenarios"], gmc.DOC_AUDIT_CLI, [*opts,"--scenarios"])
        self.assert_launch(["audit", "--repo", "R", "--docs"], gmc.DOC_AUDIT_CLI, ["--repo", "R"])
        for args in (["--docs", *opts, "--", "python"], ["--docs", "--"]):
            with self.subTest(args=args), patch.object(gmc, "_launch") as launch, contextlib.redirect_stderr(io.StringIO()):
                self.assertEqual(gmc.main(["audit", *args]), 2)
                launch.assert_not_called()
        for args in (["--docs"], ["--docs", *opts, "--log", "other.log"],
                     ["--docs", *opts, "--delete"], ["--docs", *opts, "--lim", "2"]):
            with self.subTest(args=args), patch.object(gmc, "_launch") as launch, contextlib.redirect_stderr(io.StringIO()):
                with self.assertRaises(SystemExit) as failure:
                    gmc.main(["audit", *args])
                self.assertEqual(failure.exception.code, 2)
                launch.assert_not_called()
        self.assert_launch(["audit", "--log", "existing.log", "--", "child", "--docs"],
                           gmc.OUTPUT_CLI, ["run", "--kind", "generic", "--log", "existing.log", "--", "child", "--docs"])

    def test_audit_arch_delegates_only_read_only_options(self):
        opts = ["--repo", "R path", "--index", "I path", "--base", "a"*40, "--verify-cache", "--limit", "3"]
        self.assert_launch(["audit", "--arch", *opts], gmc.ARCH_AUDIT_CLI, opts)
        for args in (["--arch", *opts, "--", "python"], ["--arch", "--docs", *opts], ["--arch", "--"]):
            with self.subTest(args=args), patch.object(gmc, "_launch") as launch, contextlib.redirect_stderr(io.StringIO()):
                self.assertEqual(gmc.main(["audit", *args]), 2)
                launch.assert_not_called()
        for args in (["--arch", "--repo", "R", "--index", "I"], ["--arch", *opts, "--log", "other.log"],
                     ["--arch", "--repo", "R", "--base", "a"*40], ["--arch", *opts, "--run"],
                     ["--arch", *opts, "--lim", "2"]):
            with self.subTest(args=args), patch.object(gmc, "_launch") as launch, contextlib.redirect_stderr(io.StringIO()):
                with self.assertRaises(SystemExit) as failure:
                    gmc.main(["audit", *args])
                self.assertEqual(failure.exception.code, 2)
                launch.assert_not_called()
        self.assert_launch(["audit", "--log", "existing.log", "--", "child", "--arch"],
                           gmc.OUTPUT_CLI, ["run", "--kind", "generic", "--log", "existing.log", "--", "child", "--arch"])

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
            (["find","--mechanism","queue","--compact"],"find_mechanism",{"query":"queue","compact":True}),
            (["find", "Name"], "search_symbols", {"query": "Name"}),
            (["context", "R33", "--limit", "10"], "context_pack", {"task_id": "R33", "limit": 10}),
            (["context", "R33", "--brief"], "context_pack", {"task_id": "R33", "brief": True}),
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

    def test_affected_requires_explicit_base_and_workspace_and_delegates_only_read_only_args(self):
        base = "a"*40
        opts = ["--base", base, "--repo", "R path", "--index", "I path"]
        self.assert_launch(["affected", *opts], gmc.AFFECTED_CLI, opts)
        self.assert_launch(["--verify-cache", "affected", *opts, "--limit", "3", "--verify-cache"],
                           gmc.AFFECTED_CLI, [*opts, "--verify-cache", "--limit", "3"])
        for argv in (["affected", *opts[2:]], ["affected", *opts[:-2]],
                     ["affected", *opts, "--run"], ["affected", *opts, "--fetch"],
                     ["affected", *opts, "--", "python"], ["affected", "--ba", base, *opts[2:]]):
            with self.subTest(argv=argv), patch.object(gmc, "_launch") as launch, contextlib.redirect_stderr(io.StringIO()):
                with self.assertRaises(SystemExit) as failure:
                    gmc.main(argv)
                self.assertEqual(failure.exception.code, 2)
                launch.assert_not_called()

    def test_check_main_only_explicit_review_options(self):
        opts = ["--repo", "R path", "--verified-base", "a"*40, "--no-ci"]
        self.assert_launch(["check-main", *opts], gmc.CHECK_MAIN_CLI, opts)
        self.assert_launch(["check-main", "--repo", "R"], gmc.CHECK_MAIN_CLI, ["--repo", "R"])
        for argv in (["check-main"], ["check-main", "--repo", "R", "--dispatch"],
                     ["check-main", "--repo", "R", "--release"],
                     ["check-main", "--repo", "R", "--push"],
                     ["check-main", "--repo", "R", "--no-c"],
                     ["--repo", "other", "check-main", "--repo", "R"],
                     ["--index", "I", "check-main", "--repo", "R"],
                     ["--verify-cache", "check-main", "--repo", "R"],
                     ["check-main", "--repo", "R", "--", "python"]):
            with self.subTest(argv=argv), patch.object(gmc, "_launch") as launch, contextlib.redirect_stderr(io.StringIO()):
                with self.assertRaises(SystemExit) as failure:
                    gmc.main(argv)
                self.assertEqual(failure.exception.code, 2)
                launch.assert_not_called()

    def test_mutation_one_reviewed_case_and_only_explicit_args(self):
        opts = ["FORGE-EXIT-01", "--repo", "R path", "--sha", "a"*40]
        self.assert_launch(["mutation", *opts], gmc.MUTATION_CLI, opts)
        for argv in (["mutation"], ["mutation", *opts[:-2]], ["mutation", *opts[:1], "--sha", "a"*40],
                     ["mutation", "OTHER", *opts[1:]], ["mutation", *opts, "--path", "arbitrary"],
                     ["mutation", *opts, "--command", "arbitrary"], ["mutation", *opts, "--", "python"],
                     ["--repo", "other", "mutation", *opts], ["--index", "I", "mutation", *opts],
                     ["--verify-cache", "mutation", *opts]):
            with self.subTest(argv=argv), patch.object(gmc, "_launch") as launch, contextlib.redirect_stderr(io.StringIO()):
                with self.assertRaises(SystemExit) as failure:
                    gmc.main(argv)
                self.assertEqual(failure.exception.code, 2)
                launch.assert_not_called()

    def test_dispatch_plan_delegates_only_proposals_and_inherits_stdin(self):
        opts = ["--repo", "R path", "--index", "I path", "--verify-cache"]
        self.assert_launch(["dispatch-plan", *opts], gmc.DISPATCH_CLI, opts)
        self.assert_launch(["dispatch-plan", "--repo", "R"], gmc.DISPATCH_CLI, ["--repo", "R"])
        self.assert_launch(["--verify-cache", "dispatch-plan", *opts], gmc.DISPATCH_CLI, opts)
        for argv in (["dispatch-plan"], ["dispatch-plan", *opts, "--run"],
                     ["dispatch-plan", *opts, "--scope", "arbitrary"],
                     ["dispatch-plan", *opts, "--launch-agents"], ["dispatch-plan", *opts, "--", "python"],
                     ["--repo", "other", "dispatch-plan", *opts]):
            with self.subTest(argv=argv), patch.object(gmc, "_launch") as launch, contextlib.redirect_stderr(io.StringIO()):
                with self.assertRaises(SystemExit) as failure:
                    gmc.main(argv)
                self.assertEqual(failure.exception.code, 2)
                launch.assert_not_called()
        with patch.object(gmc.subprocess, "run") as run:
            run.return_value.returncode = 2
            self.assertEqual(gmc.main(["dispatch-plan", "--repo", "R"]), 2)
            run.assert_called_once_with([sys.executable, "-B", str(gmc.DISPATCH_CLI), "--repo", "R"],
                                        shell=False, check=False)

    def test_inventory_delegates_read_only_cli(self):
        opts=["--repo","R path","--summary","--limit","4"]
        self.assert_launch(["inventory",*opts],gmc.INVENTORY_CLI,opts)

    def test_claims_delegation_requires_explicit_child_parser(self):
        opts=["acquire","--repo","R path","--sha","a"*40,"--auth-file","outside.json","--endpoint","https://forge.invalid"]
        self.assert_launch(["claims",*opts],gmc.CLAIMS_CLI,opts)
        with patch.object(gmc,"_launch") as launch, contextlib.redirect_stderr(io.StringIO()):
            with self.assertRaises(SystemExit):
                gmc.main(["--repo","R","claims"])
            launch.assert_not_called()

    def test_index_manager_explicit_action_and_reviewed_args_only(self):
        opts = ["--repo", "R path", "--cache-home", "C path", "--candidate-index", "I path", "--mcp-snippet"]
        for action in ("status", "ensure"):
            self.assert_launch(["index", action, *opts], gmc.INDEX_MANAGER_CLI, [action, *opts])
        self.assert_launch(["index", "status", "--repo", "R"],
                           gmc.INDEX_MANAGER_CLI, ["status", "--repo", "R"])
        for argv in (["index", *opts], ["index", "status"], ["index", "build", *opts],
                     ["index", "status", *opts, "--engine", "untrusted.dll"],
                     ["index", "status", *opts, "--trust"], ["index", "status", *opts, "--save-config"],
                     ["index", "status", *opts, "--cache-h", "other"],
                     ["index", "ensure", *opts, "--", "python"],
                     ["--repo", "other", "index", "status", *opts],
                     ["--index", "I", "index", "status", *opts],
                     ["--verify-cache", "index", "status", *opts]):
            with self.subTest(argv=argv), patch.object(gmc, "_launch") as launch, contextlib.redirect_stderr(io.StringIO()):
                with self.assertRaises(SystemExit) as failure:
                    gmc.main(argv)
                self.assertEqual(failure.exception.code, 2)
                launch.assert_not_called()

    def test_index_reuse_core_explicit_ensure_only(self):
        opts = ["--repo", "R path", "--cache-home", "C path", "--reuse-core", "C:/cache/prior/index.json"]
        self.assert_launch(["index", "ensure", *opts], gmc.INDEX_MANAGER_CLI, ["ensure", *opts])
        for argv in (["index", "status", *opts], ["index", "ensure", *opts, "--candidate-index", "I path"],
                     ["index", "ensure", "--repo", "R", "--reuse-core"]):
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

    def test_lab_draft_uses_both_explicit_review_parameters(self):
        opts = ["--repo", "R", "--case", "natural-doc27-diagnostic", "--fixture", "F", "--run-dir", "D", "--exe", "E"]
        draft = ["--draft-build-review", "review.json", "--draft-build-sha", "a"*64]
        self.assert_launch(["lab", "--plan", *opts, *draft], gmc.LAB_CLI, [*opts, *draft])
        with patch.object(gmc, "_launch") as launch, contextlib.redirect_stderr(io.StringIO()):
            with self.assertRaises(SystemExit) as failure:
                gmc.main(["lab", "--plan", *opts, *draft[:2]])
            self.assertEqual(failure.exception.code, 2)
            launch.assert_not_called()

    def test_lab_preflight_fixed_shell_explicit_mode_and_args_only(self):
        opts = ["--repo", "R path", "--manifest", "manifest.json", "--manifest-sha", "a"*64, "--log-dir", "fresh dir"]
        with patch.object(gmc.subprocess, "run") as run:
            run.return_value.returncode = 0
            self.assertEqual(gmc.main(["lab", "--preflight", *opts, "--expected-exe-sha", "b"*64]), 0)
            run.assert_called_once_with([str(gmc.WINPS), "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
                                         str(gmc.LAB_PREFLIGHT), "-Repo", "R path", "-Manifest", "manifest.json",
                                         "-ManifestSha", "a"*64, "-LogDir", "fresh dir", "-ExpectedExeSha", "b"*64],
                                        shell=False, check=False)
        for args in (["lab", "--preflight", *opts, "--plan"], ["lab", "--preflight", *opts[:-2]],
                     ["lab", "--preflight", *opts, "--exe", "custom.exe"], ["lab", "--preflight", *opts, "--run"],
                     ["lab", "--preflight", *opts, "--sql"], ["lab", "--preflight", *opts, "--", "python"],
                     ["lab", "--plan", "--repo", "R", "--case", "C", "--fixture", "F", "--run-dir", "D",
                      "--exe", "E", "--manifest", "M"]):
            with self.subTest(args=args), patch.object(gmc.subprocess, "run") as run, contextlib.redirect_stderr(io.StringIO()):
                with self.assertRaises(SystemExit) as failure:
                    gmc.main(args)
                self.assertEqual(failure.exception.code, 2)
                run.assert_not_called()

    def test_lab_run_reviewed_h_maps_only_exact_installed_entry(self):
        opts = ["--repo", "R path", "--fixture", "F path", "--run-dir", "fresh run",
                "--preflight-dir", "preflight path", "--case", "natural-twin-three",
                "--confirm-admission-sha", "a" * 64]
        self.assertEqual(gmc.LAB_REVIEWED_H, gmc.FORGE / "lab" / "runner" / "reviewed_h_admission.py")
        with patch.object(gmc, "_reviewed_h_entry_available", return_value=True) as ready, \
                patch.object(gmc, "_launch", return_value=19) as launch:
            self.assertEqual(gmc.main(["lab", "--run-reviewed", *opts]), 19)
            ready.assert_called_once_with()
            launch.assert_called_once_with(gmc.LAB_REVIEWED_H,
                ["--repo", "R path", "--fixture", "F path", "--run-dir", "fresh run",
                 "--preflight", "preflight path", "--case", "natural-twin-three",
                 "--confirm-admission-sha", "a" * 64])

    def test_lab_run_reviewed_h_refuses_unavailable_or_nonexact_entry(self):
        opts = ["--repo", "R", "--fixture", "F", "--run-dir", "D", "--preflight-dir", "P",
                "--case", "natural-twin-three", "--confirm-admission-sha", "b" * 64]
        # Never invoke a missing installed entry or fall back to another launcher.
        with tempfile.TemporaryDirectory() as temp:
            path = Path(temp).resolve() / "not-installed.py"
            with patch.object(gmc, "LAB_REVIEWED_H", path), patch.object(gmc, "_launch") as launch, \
                    contextlib.redirect_stderr(io.StringIO()) as err:
                self.assertEqual(gmc.main(["lab", "--run-reviewed", *opts]), 2)
                self.assertIn("REVIEWED_H_ENTRYPOINT_UNAVAILABLE", err.getvalue())
                launch.assert_not_called()
            # A resolved path outside the fixed sibling is also refused.
            with patch.object(gmc, "LAB_REVIEWED_H", path), patch.object(Path, "resolve", return_value=path.with_name("other.py")), \
                    patch.object(gmc, "_launch") as launch, contextlib.redirect_stderr(io.StringIO()):
                self.assertEqual(gmc.main(["lab", "--run-reviewed", *opts]), 2)
                launch.assert_not_called()

    def test_lab_run_reviewed_h_rejects_other_cases_missing_hash_and_mixed_modes(self):
        opts = ["--repo", "R", "--fixture", "F", "--run-dir", "D", "--preflight-dir", "P",
                "--case", "natural-twin-three", "--confirm-admission-sha", "c" * 64]
        prefix = ["lab", "--run-reviewed"]
        bad = [
            prefix + opts[:-2],
            prefix + [x if x != "natural-twin-three" else "natural-twin-two" for x in opts],
            prefix + [x if x != "c" * 64 else "C" * 64 for x in opts],
            prefix + [x if x != "c" * 64 else "x" for x in opts],
            prefix + opts[:6] + opts[8:],
            ["--repo", "Other", *prefix, *opts],
            ["--verify-cache", *prefix, *opts],
            *[prefix + opts + extra for extra in (
                ["--plan"], ["--preflight"], ["--exe", "other.exe"], ["--manifest", "other.json"],
                ["--manifest-sha", "d" * 64], ["--log-dir", "other"], ["--expected-exe-sha", "e" * 64],
                ["--draft-build-review", "other"], ["--draft-build-sha", "f" * 64],
                ["--runner", "arbitrary.py"], ["--env", "GMC_X=1"], ["--", "python", "-c", "anything"])],
            ["lab", "--plan", "--repo", "R", "--case", "natural-twin-three", "--fixture", "F",
             "--run-dir", "D", "--exe", "E", "--confirm-admission-sha", "c" * 64],
            ["lab", "--preflight", "--repo", "R", "--manifest", "M", "--manifest-sha", "a" * 64,
             "--log-dir", "L", "--preflight-dir", "P"],
        ]
        for argv in bad:
            with self.subTest(argv=argv), patch.object(gmc, "_reviewed_h_entry_available") as ready, \
                    patch.object(gmc, "_launch") as launch, patch.object(gmc.subprocess, "run") as process, \
                    contextlib.redirect_stderr(io.StringIO()):
                with self.assertRaises(SystemExit) as failure:
                    gmc.main(argv)
                self.assertEqual(failure.exception.code, 2)
                ready.assert_not_called()
                launch.assert_not_called()
                process.assert_not_called()

    def test_exact_workspace_required_and_conflicting_rejected_without_launch(self):
        bad = [
            ["context", "R33"],
            ["route", "Save_Click", "--repo", "R"],
            ["--repo", "R", "--index", "I", "refs", "A", "--repo", "Other"],
            ["--repo", "R", "--index", "I", "find", "Name", "--mechanism", "queue"],
            ["--repo","R","--index","I","find","Name","--compact"],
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

    def test_real_perf_trace_malformed_or_missing_never_launches(self):
        missing = self.root / "missing.csv"
        for args in (["--trace", missing], ["--expected-sha", "a"*40],
                     ["--trace", missing, "--expected-sha", "a"*40],
                     ["--trace", missing, "--expected-sha", "a"*40, "--unexpected"]):
            with self.subTest(args=args):
                proc = self.cli("perf", *args)
                self.assertEqual(proc.returncode, 2)
                self.assertEqual(json.loads(proc.stdout)["status"], "UNKNOWN")
        self.assertEqual(list(self.root.iterdir()), [])

    def test_real_affected_invalid_base_or_missing_checkout_refuses_without_creation(self):
        # No existing index or product checkout needed for this refusal.
        missing = self.root / "missing-checkout"
        index = self.root / "missing-index"
        proc = self.cli("affected", "--base", "origin/main", "--repo", missing, "--index", index)
        self.assertEqual(proc.returncode, 2)
        result = json.loads(proc.stdout)
        self.assertEqual(result["analysisStatus"], "BLOCKED")
        self.assertFalse(result["executionAllowed"])
        self.assertFalse(result["safeToSkip"])
        self.assertEqual(result["runs"], 0)
        self.assertEqual(list(self.root.iterdir()), [])

    def test_real_audit_docs_refuses_missing_repo_without_creation(self):
        missing = self.root / "missing-checkout"
        proc = self.cli("audit", "--docs", "--repo", missing)
        self.assertEqual(proc.returncode, 2)
        self.assertIn("error", json.loads(proc.stdout))
        self.assertEqual(list(self.root.iterdir()), [])

    def test_real_mutation_refuses_invalid_sha_before_execution(self):
        proc = self.cli("mutation", "FORGE-EXIT-01", "--repo", self.root, "--sha", "main")
        self.assertEqual(proc.returncode, 2)
        result = json.loads(proc.stdout)
        self.assertEqual(result["outcome"], "BLOCKED")
        self.assertFalse(result["currentProductPass"])
        self.assertFalse(result["releaseReady"])
        self.assertEqual(list(self.root.iterdir()), [])

    def test_real_dispatch_plan_malformed_stdin_returns_hold_without_actions(self):
        proc = subprocess.run(
            [sys.executable, "-B", str(Path(gmc.__file__)), "dispatch-plan", "--repo", str(self.root)],
            input=b"not a scope JSON", stdout=subprocess.PIPE, stderr=subprocess.PIPE, check=False,
        )
        self.assertEqual(proc.returncode, 2)
        result = json.loads(proc.stdout)
        self.assertEqual(result["status"], "HOLD")
        self.assertTrue(result["planOnly"])
        self.assertEqual(result["dispatchCount"], 0)
        self.assertEqual(result["proposed"], [])
        self.assertEqual(list(self.root.iterdir()), [])

    def test_real_audit_arch_missing_checkout_refuses_without_creation(self):
        proc = self.cli("audit", "--arch", "--repo", self.root / "missing-checkout",
                        "--index", self.root / "missing-index", "--base", "main")
        self.assertEqual(proc.returncode, 2)
        result = json.loads(proc.stdout)
        self.assertEqual(result["status"], "UNKNOWN")
        self.assertFalse(result["testsRun"])
        self.assertEqual(list(self.root.iterdir()), [])

    def test_real_index_status_missing_workspace_refuses_without_creation(self):
        proc = self.cli("index", "status", "--repo", self.root / "missing-checkout",
                        "--cache-home", self.root / "missing-cache")
        self.assertEqual(proc.returncode, 2)
        result = json.loads(proc.stdout)
        self.assertNotIn(result["status"], ("READY", "NEEDS_BUILD"))
        self.assertEqual(list(self.root.iterdir()), [])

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
