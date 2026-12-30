"""Synthetic mutation oracle fixtures, never mutate the real Forge files."""
from pathlib import Path
import subprocess
import tempfile
import unittest

import run_mutation as m

# Tiny stand-in tooling and test blobs exercise the same exact reviewed mutation
# anchor and test name. The real case is run separately on a clean current checkout.
def fake_source(otherwise="PASS"):
    return ('from types import SimpleNamespace\n'
            'def summarize_log(kind, p, exit_code=None):\n'
            '    if exit_code not in (0, None):\n'
            '        status = "FAIL"\n'
            '    elif exit_code is None:\n'
            '        status = "UNKNOWN"\n'
            '    else:\n'
            '        status = ' + repr(otherwise) + '\n'
            '    return SimpleNamespace(status=status)\n').encode()


def fake_test(extra=""):
    return ('import unittest\nimport compact_output as compact\n'
            'class CompactOutputTests(unittest.TestCase):\n'
            '    def test_build_requires_terminal_counts_and_observed_exit(self):\n'
            '        p = None\n' + extra +
            '        self.assertEqual(compact.summarize_log("build", p).status, "UNKNOWN")\n').encode()


class MutationTests(unittest.TestCase):
    def setUp(self):
        self.home = tempfile.TemporaryDirectory(prefix="forge-mutation-test-")
        self.addCleanup(self.home.cleanup)
        self.root = Path(self.home.name).resolve() / "repo"
        self.root.mkdir()
        self.git("init", "-q")

    def git(self, *args):
        return subprocess.run(["git", "-C", str(self.root), "-c", "user.name=Forge Test",
                               "-c", "user.email=forge-test@example.invalid", *args],
                              capture_output=True, check=True).stdout.decode("utf-8").strip()

    def install(self, source, test):
        for path, data in ((m.SOURCE, source), (m.TEST, test)):
            file = self.root / path
            file.parent.mkdir(parents=True, exist_ok=True)
            file.write_bytes(data)
        self.git("add", "--all")
        self.git("commit", "-qm", "synthetic mutation fixture")
        return self.git("rev-parse", "HEAD")

    def analyze(self, source, test):
        head = self.install(source, test)
        before = {p: (self.root / p).read_bytes() for p in (m.SOURCE, m.TEST)}
        result = m.run_mutation(m.CASE, str(self.root), head)
        self.assertEqual(self.git("rev-parse", "HEAD"), head)
        self.assertEqual(self.git("status", "--porcelain"), "")
        self.assertTrue(result["restoredBytes"] and result["originalUnchanged"])
        self.assertFalse(result["currentProductPass"] or result["releaseReady"])
        for p, data in before.items():
            self.assertEqual((self.root / p).read_bytes(), data)
        return result

    def test_exact_mutation_detected_and_restored(self):
        r = self.analyze(fake_source(), fake_test())
        self.assertEqual(r["outcome"], "DETECTED")
        self.assertEqual([r["phases"][p]["status"] for p in ("baseline", "mutant", "restored")],
                         ["GREEN", "EXPECTED_ASSERTION", "GREEN"])
        self.assertNotEqual(r["sourceSha256"], r["mutantSha256"])

    def test_survivor_explicitly_not_detected(self):
        r = self.analyze(fake_source("UNKNOWN"), fake_test())
        self.assertEqual(r["outcome"], "SURVIVED")
        self.assertEqual(r["phases"]["mutant"]["status"], "GREEN")

    def test_unrelated_assertion_unknown(self):
        r = self.analyze(fake_source("BAD"), fake_test())
        self.assertEqual(r["outcome"], "UNKNOWN")
        self.assertEqual(r["phases"]["mutant"]["status"], "UNKNOWN")
        self.assertEqual(r["phases"]["restored"]["status"], "GREEN")

    def test_same_message_wrong_line_unknown(self):
        test = fake_test('        if compact.summarize_log("build", p).status != "UNKNOWN":\n'
                         '            self.assertEqual("PASS", "UNKNOWN")\n')
        r = self.analyze(fake_source(), test)
        self.assertEqual(r["outcome"], "UNKNOWN")
        self.assertEqual(r["phases"]["mutant"]["status"], "UNKNOWN")

    def test_error_in_mutant_unknown(self):
        source = fake_source().replace(b"        status = 'PASS'", b"        raise RuntimeError('private synthetic error')")
        r = self.analyze(source, fake_test())
        self.assertEqual(r["outcome"], "UNKNOWN")
        self.assertNotIn("private synthetic error", str(r))

    def test_baseline_failure_never_mutates(self):
        source = fake_source().replace(b'status = "UNKNOWN"', b'status = "PASS"')
        r = self.analyze(source, fake_test())
        self.assertEqual(r["outcome"], "UNKNOWN")
        self.assertEqual(r["phases"]["mutant"]["status"], "NOT_RUN")

    def test_missing_or_duplicate_anchor_refused(self):
        for src in (b"nothing", fake_source() + m.ANCHOR + b"\n"):
            with self.assertRaises(ValueError):
                m.exercise(src, fake_test(), repo_root=self.root)

    def test_bad_sha_wrong_checkout_dirty_and_untracked(self):
        head = self.install(fake_source(), fake_test())
        for sha in ("HEAD", "0" * len(head)):
            with self.assertRaises(ValueError):
                m.run_mutation(m.CASE, str(self.root), sha)
        with self.assertRaises(ValueError):
            m.run_mutation(m.CASE, str(self.root / "tools"), head)
        (self.root / m.SOURCE).write_bytes(b"dirty")
        with self.assertRaises(ValueError):
            m.run_mutation(m.CASE, str(self.root), head)
        self.git("checkout", "--", m.SOURCE)
        (self.root / "untracked.cs").write_text("untracked")
        with self.assertRaises(ValueError):
            m.run_mutation(m.CASE, str(self.root), head)

    def test_timeout_and_malformed_phase_not_detection(self):
        self.assertEqual(m.classify(None, 1), "UNKNOWN")
        self.assertEqual(m.classify({"harnessError": True}, 1), "UNKNOWN")
        record = {"harnessError": False, "testId": m.TEST_ID, "testsRun": 1, "failures": 1,
                  "errors": 0, "skipped": 0, "expectedFailures": 0, "unexpectedSuccesses": 0, "oracleMatched": True}
        self.assertEqual(m.classify(record, 1), "EXPECTED_ASSERTION")
        self.assertEqual(m.classify(record, None), "UNKNOWN")
        self.assertEqual(m.classify(record, 0), "UNKNOWN")
        self.assertEqual(m.classify(dict(record, errors=1), 1), "UNKNOWN")
        self.assertEqual(m.classify(dict(record, oracleMatched=False), 1), "UNKNOWN")
        with tempfile.TemporaryDirectory(prefix="forge-timeout-fixture-") as directory:
            p = Path(directory)
            (p / "compact_output.py").write_text("import time; time.sleep(2)")
            (p / "test_compact_output.py").write_bytes(fake_test())
            phase = m.run_phase(p, "test-timeout", 1, timeout=.05)
            self.assertEqual((phase["status"], phase["reason"]), ("UNKNOWN", "TIMEOUT"))


if __name__ == "__main__":
    unittest.main()
