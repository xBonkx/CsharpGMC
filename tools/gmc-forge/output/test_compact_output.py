"""Synthetic, local-only checks for the compact Forge output entry point."""
from __future__ import annotations

import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

import compact_output as compact


class CompactOutputTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.cli = Path(compact.__file__)

    def log(self, name: str, text: str, encoding: str = "utf-8") -> Path:
        p = self.root / name
        p.write_text(text, encoding=encoding)
        return p

    def cli_run(self, *args: str) -> subprocess.CompletedProcess:
        return subprocess.run(
            [sys.executable, "-B", str(self.cli), *args],
            stdout=subprocess.PIPE, stderr=subprocess.PIPE, check=False,
        )

    def test_build_repeats_diagnostic_but_preserves_reported_count_and_no_messages(self):
        p = self.log(
            "build.log",
            "C:\\outside\\private\\a.cs(10,4): error CS1001: DO_NOT_ECHO_TOKEN=secret\n"
            "C:\\outside\\private\\a.cs(10,8): error CS1001: duplicate\n"
            "src\\b.cs(11,7): error CS2002: another secret\n"
            "MSBUILD : error MSB1009: private detail\n"
            "Build FAILED.\n"
            "    0 Warning(s)\n"
            "    3 Error(s)\n"
            "Time Elapsed 00:01:02.30\n",
        )
        result = compact.summarize_log("build", p, exit_code=1, max_errors=2)
        self.assertEqual((result.status, result.build_errors, result.error_lines), ("FAIL", 3, 4))
        self.assertEqual((result.unique_errors, result.omitted_errors_at_least), (3, 1))
        self.assertEqual(result.errors[0], compact.Diagnostic("a.cs", 10, "CS1001"))
        self.assertEqual(result.errors[1], compact.Diagnostic("src/b.cs", 11, "CS2002"))
        self.assertAlmostEqual(result.duration_seconds, 62.3)
        text = compact.render_text(result)
        self.assertNotIn("DO_NOT_ECHO_TOKEN", text)
        self.assertNotIn("secret", text)
        self.assertNotIn("C:\\outside\\private", text)
        self.assertIn("omitted unique errors >= 1", text)
        self.assertTrue(result.unique_errors_exact)

    def test_build_requires_terminal_counts_and_observed_exit(self):
        p = self.log("ok.log", "Build succeeded.\n    688 Warning(s)\n    0 Error(s)\nTime Elapsed 00:02:10.89\n")
        self.assertEqual(compact.summarize_log("build", p).status, "UNKNOWN")
        yes = compact.summarize_log("build", p, exit_code=0)
        self.assertEqual((yes.status, yes.build_warnings, yes.build_errors), ("PASS", 688, 0))
        self.assertAlmostEqual(yes.duration_seconds, 130.89)
        self.assertEqual(compact.summarize_log("build", p, exit_code=7).status, "FAIL")
        partial = self.log("truncated.log", "Build succeeded.\n    0 Warning(s)\n")
        self.assertEqual(compact.summarize_log("build", partial, exit_code=0).status, "UNKNOWN")

    def test_ru_and_real_windows_mojibake_and_utf16(self):
        ru_build = (
            "Сборка успешно завершена.\n"
            "    Предупреждений: 688\n    Ошибок: 0\n"
            "Прошло времени 00:02:10.89\n"
        )
        damaged = ru_build.encode("utf-8").decode("cp866")
        for index, (text, encoding) in enumerate(((ru_build, "utf-16"), (damaged, "utf-8"))):
            p = self.log(f"ru-{index}.log", text, encoding)
            result = compact.summarize_log("build", p, exit_code=0)
            self.assertEqual((result.status, result.build_warnings, result.log_lines), ("PASS", 688, 4))
            self.assertAlmostEqual(result.duration_seconds, 130.89)
        ru_test = (
            "Пройден!   : не пройдено     0, пройдено   338, пропущено     0, "
            "всего   338, длительность 317 ms. - GmcSmeta.Core.Tests.dll (net10.0)\n"
        )
        p = self.log("ru-test.log", ru_test.encode("utf-8").decode("cp866"))
        result = compact.summarize_log("test", p, exit_code=0)
        self.assertEqual((result.status, result.tests_passed, result.tests_total), ("PASS", 338, 338))
        self.assertAlmostEqual(result.duration_seconds, .317)

    def test_test_failure_location_and_aggregation_no_test_name_or_message(self):
        p = self.log(
            "tests.log",
            "[xUnit.net 00:00:02.99]     PRIVATE_TEST_NAME [FAIL]\n"
            "  Assert.True() Failure: password=DO_NOT_ECHO\n"
            "     at Test() in C:\\outside\\private\\Case.cs:line 22\n"
            "Failed! : Failed: 1, Passed: 333, Skipped: 0, Total: 334, Duration: 412 ms. - X.dll\n"
            "Passed! : Failed: 0, Passed: 3, Skipped: 0, Total: 3, Duration: 1 s. - Y.dll\n",
        )
        result = compact.summarize_log("test", p, exit_code=1)
        self.assertEqual((result.status, result.tests_passed, result.tests_failed, result.tests_total), ("FAIL", 336, 1, 337))
        self.assertEqual(result.errors, (compact.Diagnostic("Case.cs", 22, "TEST_FAIL"),))
        self.assertAlmostEqual(result.duration_seconds, 1.412)
        output = compact.render_text(result) + json.dumps(result.to_dict())
        for secret in ("PRIVATE_TEST_NAME", "DO_NOT_ECHO", "outside"):
            self.assertNotIn(secret, output)

    def test_test_skips_missing_inconsistent_and_no_tests_never_pass(self):
        skip = self.log("skip.log", "Passed! : Failed: 0, Passed: 3, Skipped: 1, Total: 4, Duration: 1 s\n")
        self.assertEqual(compact.summarize_log("test", skip, exit_code=0).status, "PARTIAL")
        bad = self.log("bad.log", "Passed! : Failed: 0, Passed: 3, Skipped: 0, Total: 4\n")
        self.assertEqual(compact.summarize_log("test", bad, exit_code=0).status, "UNKNOWN")
        none = self.log("none.log", "No test is available in Test.dll\n")
        self.assertEqual(compact.summarize_log("test", none, exit_code=0).status, "UNKNOWN")
        no_exit = self.log("unknown.log", "Passed! : Failed: 0, Passed: 3, Skipped: 0, Total: 3\n")
        self.assertEqual(compact.summarize_log("test", no_exit).status, "UNKNOWN")
        contradictory = self.log("contradictory.log", "Failed! : Failed: 0, Passed: 3, Skipped: 0, Total: 3\n")
        self.assertEqual(compact.summarize_log("test", contradictory, exit_code=0).status, "FAIL")

    def test_oversized_and_invalid_encoding_never_pass(self):
        p = self.log("big.log", "x" * (compact.MAX_LINE_CHARS * 4) + "\n"
                          "Build succeeded.\n0 Warning(s)\n0 Error(s)\n")
        result = compact.summarize_log("build", p, exit_code=0)
        self.assertEqual((result.status, result.oversized_lines, result.log_lines), ("UNKNOWN", 1, 4))
        p = self.root / "bad-utf8.log"
        p.write_bytes(b"\xff unexpected\nBuild succeeded.\n0 Warning(s)\n0 Error(s)\n")
        result = compact.summarize_log("build", p, exit_code=0)
        self.assertEqual(result.status, "UNKNOWN")
        self.assertGreater(result.decode_replacements, 0)

    def test_unique_error_cap_is_explicit_lower_bound(self):
        p = self.log("many.log", "".join(f"a.cs({n},1): error CS1001: detail\n" for n in range(1, 20)))
        with patch.object(compact, "MAX_UNIQUE_ERRORS", 4):
            result = compact.summarize_log("build", p, exit_code=1, max_errors=2)
        self.assertEqual((result.unique_errors, result.unique_errors_exact), (4, False))
        self.assertEqual(result.omitted_errors_at_least, 3)
        self.assertIn("unique-errors=>=4", compact.render_text(result))
        self.assertIn("omitted unique errors >= 3", compact.render_text(result))

    def test_relative_file_under_explicit_root_and_colon_diagnostic(self):
        source = self.root / "src" / "Example.cs"
        p = self.log("relative.log", f"{source}:12:2: error CS1234: message\n")
        result = compact.summarize_log("build", p, exit_code=1, root=self.root)
        self.assertEqual(result.errors, (compact.Diagnostic("src/Example.cs", 12, "CS1234"),))

    def test_run_argv_keeps_combined_full_log_and_does_not_echo_argv(self):
        p = self.root / "run.log"
        secret = "PRIVATE_ARG & echo NOT_A_SHELL_COMMAND"
        proc = self.cli_run(
            "run", "--kind", "test", "--log", str(p), "--json", "--",
            sys.executable, "-c",
            "import sys; print(sys.argv[1]); print('stderr-full', file=sys.stderr); "
            "print('Passed! : Failed: 0, Passed: 2, Skipped: 0, Total: 2, Duration: 1 ms')",
            secret,
        )
        self.assertEqual(proc.returncode, 0, proc.stderr)
        outcome = json.loads(proc.stdout)
        self.assertEqual((outcome["status"], outcome["exit_code"], outcome["tests_total"]), ("PASS", 0, 2))
        self.assertEqual(outcome["duration_source"], "measured")
        full = p.read_text(encoding="utf-8")
        self.assertIn(secret, full)
        self.assertIn("stderr-full", full)
        self.assertNotIn(secret.encode(), proc.stdout)
        self.assertNotIn(b"stderr-full", proc.stdout)
        before = p.read_bytes()
        again = self.cli_run("run", "--kind", "generic", "--log", str(p), "--", sys.executable, "-c", "print('new')")
        self.assertEqual(again.returncode, 2)
        self.assertEqual(p.read_bytes(), before)

    def test_run_nonzero_generic_and_missing_executable_are_not_pass(self):
        p = self.root / "fail.log"
        proc = self.cli_run("run", "--kind", "generic", "--log", str(p), "--json", "--",
                            sys.executable, "-c", "import sys; print('technical detail'); sys.exit(7)")
        self.assertEqual(proc.returncode, 7)
        self.assertEqual(json.loads(proc.stdout)["status"], "FAIL")
        self.assertIn("technical detail", p.read_text(encoding="utf-8"))
        missing = self.root / "missing.log"
        result = compact.run_logged("generic", missing, [str(self.root / "not-installed-executable")])
        self.assertEqual((result.status, result.reason, result.exit_code), ("FAIL", "LAUNCH_FAILED", None))
        self.assertTrue(missing.is_file())
        generic = self.root / "generic-ok.log"
        result = compact.run_logged("generic", generic, [sys.executable, "-c", "print('OK')"])
        self.assertEqual((result.status, result.reason), ("COMPLETED", "EXIT_ZERO_ONLY"))

    def test_cli_summary_without_observed_exit_and_existing_log_unchanged(self):
        p = self.log("summary.log", "Build succeeded.\n0 Warning(s)\n0 Error(s)\n")
        before = p.read_bytes()
        proc = self.cli_run("summary", "--kind", "build", "--log", str(p), "--json")
        self.assertEqual(proc.returncode, 2)
        self.assertEqual(json.loads(proc.stdout)["reason"], "EXIT_NOT_OBSERVED")
        self.assertEqual(p.read_bytes(), before)


if __name__ == "__main__":
    unittest.main()
