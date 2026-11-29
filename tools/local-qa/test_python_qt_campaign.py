import csv
import json
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory
import unittest

from python_qt_campaign import campaign, check_sample, validate, STARTUP, DOCUMENT

DB = "GmcSmetaPilot_Demo_Python_abcdef012345"


def request():
    return dict(database=DB, reference="unused", meta=dict(
        sha="a"*40, run_id="run-1", client="Python", scenario="python_qt_document_open",
        topology="LOCAL", build="Release", cache="cold", runs=30, contract_id=1,
        rows=300, contracts=1, dataset="test", machine_profile="test",
        runtime="Python", os="Windows", sql_version="16", schema=31,
        dpi=96, resolution="1920x1080"))


def sample(meta):
    return dict(sha=meta["sha"], run_id=meta["run_id"], cache=meta["cache"], scenario=meta["scenario"],
                contract_id=meta["contract_id"], rows=meta["rows"], revision_stable=True,
                entry_ns=1000000, first_render_ns=2000000, ready_ns=4000000,
                first_render_ms=1, elapsed_ms=3, cpu_ms=2, sql_count=4,
                private_bytes=123, working_set_bytes=456)


class QtCampaignTests(unittest.TestCase):
    def test_exact_metrics_and_invalid_checkpoints(self):
        raw = sample(request()["meta"])
        self.assertEqual(3, check_sample(raw)["elapsed_ms"])
        for key, value in (("ready_ns", 2000000), ("elapsed_ms", 4), ("sql_count", 0),
                           ("cpu_ms", float("nan")), ("private_bytes", -1)):
            with self.subTest(key=key):
                with self.assertRaises(ValueError):
                    check_sample(dict(raw, **{key: value}))

    def test_reject_invalid_scope(self):
        req = request()
        validate(req["meta"], DB)
        for key, value in (("runs", 29), ("rows", 0), ("cache", "unknown"), ("client", "CSharp")):
            with self.assertRaises(ValueError):
                validate(dict(req["meta"], **{key: value}), DB)
        with self.assertRaises(ValueError):
            validate(req["meta"], "master")

    def test_full_campaign_and_no_overwrite(self):
        with TemporaryDirectory() as tmp:
            root, req = Path(tmp), request()
            def runner(args, **kw):
                Path(args[-1]).write_text(json.dumps(sample(req["meta"])), encoding="utf-8")
                return subprocess.CompletedProcess(args, 0)
            self.assertEqual(0, campaign(root, req, runner=runner))
            with (root / "run-1/raw.csv").open() as f:
                rows = list(csv.DictReader(f))
            self.assertEqual(31, len(rows))
            self.assertEqual("WARMUP", rows[0]["status"])
            self.assertEqual("OK", rows[-1]["status"])
            self.assertEqual("3", rows[-1]["elapsed_ms"])
            self.assertEqual("", rows[-1]["managed_bytes"])
            meta = json.loads((root / "run-1/run.json").read_text())
            self.assertEqual("UNVERIFIED", meta["correctness"])
            with self.assertRaises(FileExistsError):
                campaign(root, req, runner=runner)

    def test_failed_identity_and_timeout_are_not_success(self):
        with TemporaryDirectory() as tmp:
            root, req = Path(tmp), request()
            def runner(args, **kw):
                if "attempt-001" in args[-1]:
                    raise subprocess.TimeoutExpired(args, 1)
                raw = sample(req["meta"])
                raw["revision_stable"] = False
                Path(args[-1]).write_text(json.dumps(raw))
                return subprocess.CompletedProcess(args, 0)
            self.assertEqual(3, campaign(root, req, runner=runner))
            with (root / "run-1/raw.csv").open() as f:
                rows = list(csv.DictReader(f))
            self.assertEqual("FAIL", rows[0]["status"])
            self.assertEqual("TIMEOUT", rows[1]["status"])
            self.assertEqual("", rows[1]["elapsed_ms"])

    def test_cancel_does_not_invent_remaining_attempts(self):
        with TemporaryDirectory() as tmp:
            root, req = Path(tmp), request()
            def runner(args, **kw):
                raise KeyboardInterrupt()
            self.assertEqual(130, campaign(root, req, runner=runner))
            with (root / "run-1/raw.csv").open() as f:
                rows = list(csv.DictReader(f))
            self.assertEqual(["CANCELLED"], [r["status"] for r in rows])


class StartupCampaignTests(unittest.TestCase):
    def startup_request(self):
        req = request()
        req["meta"].update(scenario=STARTUP, nav_mode="contracts", contracts=10)
        return req

    def test_startup_scope_requires_cold_and_explicit_active_mode(self):
        req = self.startup_request()
        validate(req["meta"], DB)
        for change in (dict(cache="warm"), dict(nav_mode="archive"), dict(contracts=0)):
            with self.subTest(change=change):
                with self.assertRaises(ValueError):
                    validate(dict(req["meta"], **change), DB)
        with self.assertRaises(ValueError):
            validate(dict(req["meta"], scenario=DOCUMENT), DB)

    def test_startup_campaign_preserves_real_navigation_scope(self):
        with TemporaryDirectory() as tmp:
            root, req = Path(tmp), self.startup_request()
            def runner(args, **kw):
                raw = dict(sample(req["meta"]), nav_mode="contracts", navigation_contracts=10)
                Path(args[-1]).write_text(json.dumps(raw), encoding="utf-8")
                return subprocess.CompletedProcess(args, 0)
            self.assertEqual(0, campaign(root, req, runner=runner))
            with (root / "run-1/raw.csv").open() as f:
                rows = list(csv.DictReader(f))
            self.assertEqual(31, len(rows))
            self.assertEqual("10", rows[-1]["navigation_contracts"])
            meta = json.loads((root / "run-1/run.json").read_text())
            self.assertIn("preflight", meta["cache_scope"])
            self.assertEqual(STARTUP, meta["scenario"])
            self.assertEqual("UNVERIFIED", meta["correctness"])

    def test_startup_rejects_mismatched_scope_or_wrong_scenario(self):
        for change in (dict(navigation_contracts=9), dict(nav_mode="kp"),
                       dict(scenario=DOCUMENT), dict(navigation_contracts=True)):
            with self.subTest(change=change), TemporaryDirectory() as tmp:
                root, req = Path(tmp), self.startup_request()
                def runner(args, **kw):
                    raw = dict(sample(req["meta"]), nav_mode="contracts", navigation_contracts=10)
                    raw.update(change)
                    Path(args[-1]).write_text(json.dumps(raw), encoding="utf-8")
                    return subprocess.CompletedProcess(args, 0)
                self.assertEqual(3, campaign(root, req, runner=runner))
                with (root / "run-1/raw.csv").open() as f:
                    rows = list(csv.DictReader(f))
                self.assertTrue(all(r["status"] == "FAIL" for r in rows))


if __name__ == "__main__":
    unittest.main()
