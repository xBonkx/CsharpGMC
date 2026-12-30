"""Synthetic exact artifact pins; never reads or publishes real B evidence."""
from dataclasses import replace
from contextlib import redirect_stdout
import hashlib
import io
import json
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

from evidence import (REVIEWED_B, REVIEWED_C, REVIEWED_D, REVIEWED_E, REVIEWED_F, REVIEWED_G, REVIEWED_H, REVIEWED_CASES, canonical, configured_root, publish, read_evidence,
                      reviewed_record, main, MAX_REDACTED, PHYSICAL_DIAGNOSTIC_CASE, lab)


class Evidence(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="forge-evidence-test-")
        self.addCleanup(self.temp.cleanup)
        home = Path(self.temp.name).resolve()
        self.workspace, self.fixture, self.root = (home / p for p in ("repo", "private-fixture", "redacted"))
        for p in (self.workspace, self.fixture, self.root):
            p.mkdir()
        self.git("init", "--quiet")
        (self.workspace / "source.txt").write_text("fixture source", encoding="utf-8")
        self.commit("build")
        build = self.git("rev-parse", "HEAD")
        (self.workspace / "note.md").write_text("historical review", encoding="utf-8")
        self.commit("review")
        accepted = self.git("rev-parse", "HEAD")
        pins = []
        self.secret = "SECRET_TEST_ONLY_CONNECTION"
        for key, rel, _ in REVIEWED_B.artifacts:
            p = self.fixture / rel
            p.parent.mkdir(parents=True, exist_ok=True)
            data = ("opaque " + key + " " + self.secret).encode()
            p.write_bytes(data)
            pins.append((key, rel, hashlib.sha256(data).hexdigest()))
        self.case = replace(REVIEWED_B, workspace=self.workspace, fixture=self.fixture, artifacts=tuple(pins),
                            build_sha=build, accepted_at_sha=accepted)
        self.doc = self.root / (self.case.evidence_id + ".json")
        self.sidecar = self.root / (self.case.evidence_id + ".sha256")

    def git(self, *args):
        return subprocess.check_output(["git", "-C", str(self.workspace), *args],
                                       stdin=subprocess.DEVNULL, stderr=subprocess.PIPE, timeout=20).decode().strip()

    def commit(self, msg):
        self.git("add", "--all")
        self.git("-c", "user.name=Local fixture", "-c", "user.email=fixture@localhost",
                 "-c", "commit.gpgSign=false", "-c", "core.hooksPath=" + str(self.workspace.parent / "nohooks"),
                 "commit", "--quiet", "-m", msg)

    def publish(self):
        return publish(self.workspace, self.root, case=self.case, approved_root=self.root)

    def read(self, **kw):
        return read_evidence(kw.pop("root", self.root), kw.pop("workspace", self.workspace),
                             kw.pop("head", self.case.accepted_at_sha), kw.pop("id", self.case.evidence_id),
                             case=self.case, approved_root=self.root)

    def test_exact_published_record_and_historical_no_raw_payload(self):
        result = self.publish()
        self.assertEqual(result["status"], "PUBLISHED")
        raw, witness = self.doc.read_bytes(), self.sidecar.read_bytes()
        self.assertEqual(result["manifestSha256"], hashlib.sha256(raw).hexdigest())
        self.assertEqual(self.publish()["status"], "ALREADY_PUBLISHED")
        self.assertEqual(self.doc.read_bytes(), raw)
        self.assertEqual(self.sidecar.read_bytes(), witness)
        # No raw evidence reads or digesting on MCP path.
        with patch.object(lab, "_digest", side_effect=AssertionError("fixture read forbidden")):
            history = self.read()
            self.assertEqual(history["status"], "ACCEPTED")
            self.assertFalse(history["acceptedCurrent"])
            self.assertEqual(history["proofAge"], "HISTORICAL")
            self.assertTrue(history["attemptConsumed"])
            self.assertFalse(history["replayAllowed"])
            self.assertFalse(history["executionAllowed"])
            self.assertFalse(history["performanceAccepted"])
            self.assertFalse(history["freshRunClaim"])
            self.assertEqual(history["metrics"]["journalApplied"], 4)
            self.assertEqual(history["metrics"]["auditRows"], 4)
            exact = self.read(head=self.case.build_sha)
            self.assertTrue(exact["acceptedCurrent"])
            self.assertEqual(exact["proofAge"], "EXACT_BUILD")
        dump = canonical(history)
        self.assertNotIn(self.secret.encode(), raw + dump)
        self.assertNotIn(str(self.fixture).encode(), raw + dump)
        self.assertNotIn(b".log", raw + dump)
        self.assertNotIn(b".sql", raw + dump)
        self.assertLess(len(dump), MAX_REDACTED)

    def test_hash_refusal_missing_preflight_and_native_no_publish(self):
        key, rel, _ = next(x for x in self.case.artifacts if x[0] == "preflight")
        p = self.fixture / rel
        original = p.read_bytes()
        p.write_bytes(b"wrong preflight")
        with self.assertRaisesRegex(lab.Blocked, "HASH_MISMATCH"):
            self.publish()
        self.assertEqual(list(self.root.iterdir()), [])
        p.write_bytes(original)
        _, native, _ = next(x for x in self.case.artifacts if x[0] == "terminalResult")
        (self.fixture / native).unlink()
        with self.assertRaisesRegex(lab.Blocked, "MISSING"):
            self.publish()
        self.assertEqual(list(self.root.iterdir()), [])

    def test_altered_manifest_with_recomputed_hash_is_not_reviewed(self):
        self.publish()
        raw = self.doc.read_bytes()
        for change in ({"status": "ACCEPTED", "database": self.secret},
                       {"metrics": {"journalApplied": 0}},
                       {"attemptConsumed": False},
                       {"status": "PREFLIGHT_PASS"}):
            tampered = dict(json.loads(raw), **change)
            data = canonical(tampered)
            self.doc.write_bytes(data)
            self.sidecar.write_bytes((hashlib.sha256(data).hexdigest() + "\n").encode())
            result = self.read()
            self.assertEqual(result["status"], "UNKNOWN")
            self.assertEqual(result["reason"], "REDACTED_RECORD_NOT_REVIEWED")
            self.assertNotIn(self.secret, json.dumps(result))
            with self.assertRaisesRegex(lab.Blocked, "NOT_REVIEWED"):
                self.publish()
            self.assertEqual(self.doc.read_bytes(), data)
        self.doc.write_bytes(b'{"status":"ACCEPTED","status":"ACCEPTED"}')
        data = self.doc.read_bytes()
        self.sidecar.write_bytes((hashlib.sha256(data).hexdigest() + "\n").encode())
        self.assertEqual(self.read()["status"], "UNKNOWN")

    def test_missing_sidecar_and_oversize_never_auto_repair(self):
        self.assertEqual(self.read()["status"], "UNKNOWN")
        self.publish()
        self.sidecar.unlink()
        self.assertEqual(self.read()["status"], "UNKNOWN")
        with self.assertRaisesRegex(lab.Blocked, "PROOF_MISSING"):
            self.publish()
        self.assertFalse(self.sidecar.exists())
        self.doc.write_bytes(b"x" * (MAX_REDACTED + 1))
        self.assertEqual(self.read()["status"], "UNKNOWN")

    def _synthetic_case(self, template, tag):
        fixture = self.fixture.parent / ("private-" + tag + "-fixture")
        fixture.mkdir()
        pins = []
        for key, rel, _ in template.artifacts:
            p = fixture / rel
            p.parent.mkdir(parents=True, exist_ok=True)
            data = ("opaque " + tag + " " + key + " " + self.secret).encode()
            p.write_bytes(data)
            pins.append((key, rel, hashlib.sha256(data).hexdigest()))
        return replace(template, workspace=self.workspace, fixture=fixture, artifacts=tuple(pins),
                       build_sha=self.case.build_sha, accepted_at_sha=self.case.accepted_at_sha)

    def _synthetic_c(self):
        return self._synthetic_case(REVIEWED_C, "c")

    def test_c_registry_preserves_b_byte_identity_and_selects_exact_id(self):
        # The real B published byte digest must never change. The fixed B
        # workspace/hash is a Windows production fixture; check the same
        # canonical bytes across the shared constructor refactor.
        if Path(REVIEWED_B.workspace).is_absolute():
            self.assertEqual(hashlib.sha256(canonical(reviewed_record(REVIEWED_B))).hexdigest(),
                             "49f668eaa7809b24aedf73bfaf40cdbba7abd2832eb4ffd293928ba6282c7cf8")
            self.assertEqual(hashlib.sha256(canonical(reviewed_record(REVIEWED_C))).hexdigest(),
                             "e8f75240495ceff00d9b1db5178a041467ee470bd3e91b3b8f012fe14d0f1c52")
            self.assertEqual(hashlib.sha256(canonical(reviewed_record(REVIEWED_D))).hexdigest(),
                             "2681afbeead6396929c8a852c038906852284d8c28b2015348cf56a25d11b222")
            self.assertEqual(hashlib.sha256(canonical(reviewed_record(REVIEWED_E))).hexdigest(),
                             "f4914ce3f0ded0750cf264a855fa33150c2d1c33ef8f75368e1fd7a3596448b1")
            self.assertEqual(hashlib.sha256(canonical(reviewed_record(REVIEWED_F))).hexdigest(),
                             "9e1c06fbad5871892f52da66c7a8efacba6276ec5182f5a8de6fead948c3fb1a")
            self.assertEqual(hashlib.sha256(canonical(reviewed_record(REVIEWED_G))).hexdigest(),
                             "57a72d28b1e3e48356902b85e192e853a26741d8f4f47666c20139e15abd5035")
            self.assertEqual(hashlib.sha256(canonical(reviewed_record(REVIEWED_H))).hexdigest(),
                             "6cf5c4a3415364d8e81db31a2e50c28fcfabeb9f500c90a1eebadcb4504a4503")
        self.assertEqual(set(REVIEWED_CASES), {c.evidence_id for c in (REVIEWED_B, REVIEWED_C, REVIEWED_D, REVIEWED_E, REVIEWED_F, REVIEWED_G, REVIEWED_H)})
        self.assertEqual(REVIEWED_D.fixture.name, "forge-five-fixture-3112d")
        self.assertEqual(REVIEWED_E.fixture.name, "forge-five-fixture-3112e")
        self.assertEqual(self.publish()["status"], "PUBLISHED")
        b_raw, b_witness = self.doc.read_bytes(), self.sidecar.read_bytes()
        c = self._synthetic_c()
        out = publish(self.workspace, self.root, case=c, approved_root=self.root)
        self.assertEqual(out["status"], "PUBLISHED")
        with patch.dict("evidence.REVIEWED_CASES", {self.case.evidence_id: self.case, c.evidence_id: c}, clear=True):
            def read(id, head=self.case.accepted_at_sha):
                return read_evidence(self.root, self.workspace, head, id, approved_root=self.root)
            b = read(self.case.evidence_id)
            history = read(c.evidence_id)
            self.assertEqual(b["case"], "natural-twin-two")
            self.assertEqual(b["metrics"]["journalApplied"], 4)
            self.assertEqual(history["case"], "natural-twin-three")
            self.assertEqual(history["nativePostflight"], "PASS_INDEPENDENT_J6_AND_EXACT_AUDIT")
            self.assertEqual(history["metrics"]["clients"], 3)
            self.assertTrue(history["metrics"]["peerCommitsBeforeAAck"])
            self.assertEqual(history["metrics"]["journalApplied"], 6)
            self.assertEqual(history["metrics"]["auditRows"], 6)
            self.assertEqual(history["metrics"]["receiptsPerSession"], 2)
            self.assertNotIn("previousTerminalFailure", history["artifactSha256"])
            self.assertFalse(history["acceptedCurrent"])
            self.assertFalse(history["replayAllowed"])
            self.assertTrue(read(c.evidence_id, c.build_sha)["acceptedCurrent"])
        self.assertEqual(self.doc.read_bytes(), b_raw)
        self.assertEqual(self.sidecar.read_bytes(), b_witness)

    def test_c_tampered_terminal_artifact_refused_independently(self):
        self.publish()
        existing_b = self.doc.read_bytes()
        c = self._synthetic_c()
        _, rel, _ = next(x for x in c.artifacts if x[0] == "terminalResult")
        (c.fixture / rel).write_bytes(b"wrong C proof")
        with self.assertRaisesRegex(lab.Blocked, "HASH_MISMATCH"):
            publish(self.workspace, self.root, case=c, approved_root=self.root)
        self.assertFalse((self.root / (c.evidence_id + ".json")).exists())
        self.assertEqual(self.doc.read_bytes(), existing_b)

    def test_publisher_cli_only_explicit_reviewed_id(self):
        args = ["publish", "--repo", str(self.workspace), "--evidence-root", str(self.root)]
        with patch("evidence.publish", return_value={"status": "PUBLISHED"}) as pub, redirect_stdout(io.StringIO()):
            self.assertEqual(main(args), 0)
            self.assertIs(pub.call_args.kwargs["case"], REVIEWED_B)
            for known in (REVIEWED_C, REVIEWED_D, REVIEWED_E, REVIEWED_F, REVIEWED_G, REVIEWED_H):
                self.assertEqual(main(args + ["--evidence-id", known.evidence_id]), 0)
                self.assertIs(pub.call_args.kwargs["case"], known)
            pub.reset_mock()
            self.assertEqual(main(args + ["--evidence-id", "forge-run-" + "0" * 32]), 2)
            pub.assert_not_called()

    def test_d_e_negative_cannot_be_promoted_on_exact_or_historical_head(self):
        self.publish()
        c = self._synthetic_c()
        publish(self.workspace, self.root, case=c, approved_root=self.root)
        prior = {case.evidence_id: (self.root / (case.evidence_id + ".json")).read_bytes()
                 for case in (self.case, c)}
        d, e = (self._synthetic_case(template, tag)
                for template, tag in ((REVIEWED_D, "d"), (REVIEWED_E, "e")))
        for case in (d, e):
            result = publish(self.workspace, self.root, case=case, approved_root=self.root)
            self.assertEqual(result["evidenceStatus"], "FAILED_NOT_ACCEPTED")
        registry = {case.evidence_id: case for case in (self.case, c, d, e)}
        with patch.dict("evidence.REVIEWED_CASES", registry, clear=True):
            for case in (d, e):
                for head in (case.build_sha, case.accepted_at_sha):
                    result = read_evidence(self.root, self.workspace, head, case.evidence_id,
                                           approved_root=self.root)
                    self.assertEqual(result["status"], "FAILED_NOT_ACCEPTED")
                    self.assertFalse(result["acceptedCurrent"])
                    self.assertIn("reviewedAtSha", result)
                    self.assertNotIn("acceptedAtSha", result)
                    self.assertTrue(result["attemptConsumed"])
                    self.assertFalse(result["replayAllowed"])
                    self.assertFalse(result["executionAllowed"])
                    self.assertFalse(result["performanceAccepted"])
                    self.assertFalse(result["freshRunClaim"])
                    self.assertEqual(result["metrics"]["clients"], 5)
                    self.assertEqual(result["metrics"]["journalApplied"], 1)
                    self.assertEqual(result["metrics"]["auditRows"], 1)
                    self.assertEqual(result["metrics"]["distinctReceiptSessions"], 1)
                    self.assertEqual(result["metrics"]["otherRootsExact"], 4)
                    self.assertFalse(result["metrics"]["nativeRestored"])
                    self.assertTrue(result["metrics"]["oldAuditPrefixUnchanged"])
                    self.assertFalse(result["diagnostic"]["productBugEstablished"])
                    self.assertFalse(result["diagnostic"]["actualCellTextObserved"])
                    self.assertNotIn(self.secret, json.dumps(result))
                    if case is e:
                        self.assertTrue(result["diagnostic"]["observedBlocked"])
                        self.assertTrue(result["diagnostic"]["observedPending"])
                        self.assertFalse(result["diagnostic"]["observedExact"])
                        self.assertFalse(result["diagnostic"]["observedRowAUnit"])
                    else:
                        self.assertNotIn("observedBlocked", result["diagnostic"])
            # A checksummed edit trying to turn negative evidence into
            # acceptance must fail even when source/workspace match.
            doc = self.root / (e.evidence_id + ".json")
            side = self.root / (e.evidence_id + ".sha256")
            bad = canonical(dict(json.loads(doc.read_bytes()), status="ACCEPTED"))
            doc.write_bytes(bad)
            side.write_bytes((hashlib.sha256(bad).hexdigest() + "\n").encode())
            self.assertEqual(read_evidence(self.root, self.workspace, e.build_sha, e.evidence_id,
                                           approved_root=self.root)["status"], "UNKNOWN")
        for id, raw in prior.items():
            self.assertEqual((self.root / (id + ".json")).read_bytes(), raw)

    def test_negative_missing_j1_evidence_is_not_publishable(self):
        d = self._synthetic_case(REVIEWED_D, "d")
        _, rel, _ = next(x for x in d.artifacts if x[0] == "nativeFailureResult")
        (d.fixture / rel).unlink()
        with self.assertRaisesRegex(lab.Blocked, "MISSING"):
            publish(self.workspace, self.root, case=d, approved_root=self.root)
        self.assertFalse((self.root / (d.evidence_id + ".json")).exists())

    def _physical_fixture(self, tag):
        # Entirely synthetic terminal contract, not the actual F run or its
        # exact independently reviewed journal. No real artifacts are read.
        artifact_keys = ("buildLog", "attempt", "processResult", "physicalLog", "ownProcessAbsence",
                         "nativeTerminalProof", "nativeTerminalResult")
        template = replace(REVIEWED_E,
            evidence_id="forge-run-" + ("1" if tag == "wrapper" else "2") * 32,
            case_name=PHYSICAL_DIAGNOSTIC_CASE,
            scope="synthetic_single_client_non_strict_diagnostic",
            roles="WRAPPER_FAILED_APP_EXIT_UNKNOWN",
            native_postflight="INDEPENDENT_TERMINAL_NATIVE_READBACK",
            metrics=tuple({
                "clients": 1, "markerSessions": 1,
                "documentRows": 100, "systems": 5,
                "attemptedSlots": 10, "verifiedMarkerSlots": 3, "editorRefusals": 7,
                "journalApplied": 2, "distinctReceiptSessions": 1,
                "wrapperExitCode": 2, "wrapperExitObserved": True,
                "appExitCode": None, "appExitObserved": False,
                "ownProcessAbsentVerified": True, "nativeTerminalObserved": True,
                "strictScope": False, "fullAcceptance": False,
            }.items()),
            diagnostic=tuple({"mode": "GENERIC_MIXED_DIAGNOSTIC", "finishMarker": "CHAOS_FINISH_FAIL",
                              "terminalType": "WRAPPER_FAILED_APP_EXIT_UNKNOWN",
                              "productBugEstablished": False}.items()),
            artifacts=tuple((key, key + ".log", "0" * 64) for key in artifact_keys),
            plan_status="DIAGNOSTIC_PLAN_REVIEWED", preflight_status="NOT_REPORTED")
        return self._synthetic_case(template, tag)

    def test_physical_incomplete_or_unobserved_process_never_publishable(self):
        case = self._physical_fixture("wrapper")
        self.assertNotIn(case.evidence_id, REVIEWED_CASES)
        self.assertEqual(len(REVIEWED_CASES), 7)
        metrics = dict(case.metrics)
        variants = [
            replace(case, status="UNKNOWN"),
            replace(case, status="ACCEPTED"),
            replace(case, metrics=tuple((k, v) for k, v in metrics.items() if k != "wrapperExitCode")),
            replace(case, metrics=tuple(dict(metrics, ownProcessAbsentVerified=False).items())),
            replace(case, metrics=tuple(dict(metrics, nativeTerminalObserved=False).items())),
            replace(case, metrics=tuple(dict(metrics, appExitCode=2).items())),
            replace(case, metrics=tuple((k, v) for k, v in metrics.items() if k != "journalApplied")),
            replace(case, artifacts=tuple(a for a in case.artifacts if a[0] != "nativeTerminalResult")),
            replace(case, artifacts=tuple(a for a in case.artifacts if a[0] != "ownProcessAbsence")),
            replace(case, diagnostic=tuple(dict(dict(case.diagnostic), terminalType="TIMED_OUT_OWN_TREE_STOPPED").items())),
        ]
        for invalid in variants:
            with patch.object(lab, "_digest", side_effect=AssertionError("unreviewed fixture must not open")), \
                    patch.object(lab, "_read_metadata", side_effect=AssertionError("unreviewed record must not open")):
                with self.assertRaises(lab.Blocked):
                    publish(self.workspace, self.root, case=invalid, approved_root=self.root)
                result = read_evidence(self.root, self.workspace, case.accepted_at_sha,
                                       invalid.evidence_id, case=invalid, approved_root=self.root)
                self.assertEqual(result["status"], "UNKNOWN")
                self.assertFalse(result["acceptedCurrent"])
        # A caller cannot opt into a synthetic/unknown F ID.
        self.assertEqual(read_evidence(self.root, self.workspace, case.accepted_at_sha,
                                       case.evidence_id, approved_root=self.root)["reason"], "EVIDENCE_ID_NOT_REVIEWED")
        self.assertEqual(list(self.root.iterdir()), [])

    def test_physical_synthetic_terminal_contract_distinguishes_app_and_wrapper_exit(self):
        wrapped = self._physical_fixture("wrapper")
        observed = self._physical_fixture("app")
        observed = replace(observed, roles="APP_EXIT_OBSERVED",
                           metrics=tuple(dict(dict(observed.metrics), appExitCode=1, appExitObserved=True).items()),
                           diagnostic=tuple(dict(dict(observed.diagnostic), terminalType="APP_EXIT_OBSERVED").items()))
        for case in (wrapped, observed):
            out = publish(self.workspace, self.root, case=case, approved_root=self.root)
            self.assertEqual(out["evidenceStatus"], "FAILED_NOT_ACCEPTED")
            row = read_evidence(self.root, self.workspace, case.build_sha, case.evidence_id,
                                case=case, approved_root=self.root)
            self.assertEqual(row["status"], "FAILED_NOT_ACCEPTED")
            self.assertFalse(row["acceptedCurrent"])
            self.assertFalse(row["performanceAccepted"])
            self.assertFalse(row["metrics"]["strictScope"])
            self.assertFalse(row["metrics"]["fullAcceptance"])
            self.assertFalse(row["replayAllowed"])
            self.assertEqual(row["metrics"]["journalApplied"], 2)
            self.assertEqual(row["metrics"]["verifiedMarkerSlots"], 3)
            self.assertTrue(row["metrics"]["ownProcessAbsentVerified"])
            if case is wrapped:
                self.assertIsNone(row["metrics"]["appExitCode"])
                self.assertFalse(row["metrics"]["appExitObserved"])
                self.assertEqual(row["diagnostic"]["terminalType"], "WRAPPER_FAILED_APP_EXIT_UNKNOWN")
            else:
                self.assertEqual(row["metrics"]["appExitCode"], 1)
                self.assertTrue(row["metrics"]["appExitObserved"])
                self.assertEqual(row["diagnostic"]["terminalType"], "APP_EXIT_OBSERVED")
            self.assertNotIn(self.secret, json.dumps(row))

    def test_physical_timeout_direct_termination_is_not_natural_app_exit(self):
        template = self._physical_fixture("wrapper")
        kind = "WRAPPER_TIMEOUT_DIRECT_TERMINATION_OBSERVED"
        metrics = dict(template.metrics)
        metrics.update(wrapperExitCode=124, wrapperTimeoutObserved=True,
                       appExitCode=1, appExitObserved=True, appDirectTerminationObserved=True,
                       appExitAfterWrapperTimeout=True, appNaturalExitObserved=False,
                       wrapperProcessAbsentVerified=True, appProcessAbsentVerified=True)
        diagnostic = dict(template.diagnostic, terminalType=kind)
        extra = []
        for key in ("timeoutResult", "directTerminationResult"):
            rel = key + ".json"
            raw = ("synthetic " + key + self.secret).encode()
            (template.fixture / rel).write_bytes(raw)
            extra.append((key, rel, hashlib.sha256(raw).hexdigest()))
        case = replace(template, roles=kind, metrics=tuple(metrics.items()),
                       diagnostic=tuple(diagnostic.items()), artifacts=template.artifacts + tuple(extra))
        # The ID here is synthetic, never any actual reviewed fixture.
        self.assertNotIn(case.evidence_id, REVIEWED_CASES)
        self.assertEqual(len(REVIEWED_CASES), 7)
        variants = [
            replace(case, status="ACCEPTED"), replace(case, status="UNKNOWN"),
            replace(case, roles="APP_EXIT_OBSERVED"),
            replace(case, diagnostic=tuple(dict(diagnostic, terminalType="APP_EXIT_OBSERVED").items())),
            replace(case, diagnostic=tuple(dict(diagnostic, terminalType="WRAPPER_FAILED_APP_EXIT_UNKNOWN").items())),
            replace(case, metrics=tuple(dict(metrics, wrapperExitCode=2).items())),
            replace(case, metrics=tuple(dict(metrics, appExitCode=None).items())),
            replace(case, metrics=tuple(dict(metrics, appExitCode=0).items())),
            replace(case, metrics=tuple(dict(metrics, appNaturalExitObserved=True).items())),
            replace(case, artifacts=tuple(a for a in case.artifacts if a[0] != "processResult")),
            replace(case, artifacts=tuple(a for a in case.artifacts if a[0] != "timeoutResult")),
            replace(case, artifacts=tuple(a for a in case.artifacts if a[0] != "directTerminationResult")),
            replace(case, artifacts=tuple(a for a in case.artifacts if a[0] != "ownProcessAbsence")),
            replace(case, artifacts=tuple(a for a in case.artifacts if a[0] != "nativeTerminalResult")),
        ]
        for key in ("wrapperTimeoutObserved", "appExitObserved", "appDirectTerminationObserved",
                    "appExitAfterWrapperTimeout", "wrapperProcessAbsentVerified",
                    "appProcessAbsentVerified", "ownProcessAbsentVerified", "nativeTerminalObserved"):
            variants.append(replace(case, metrics=tuple(dict(metrics, **{key: False}).items())))
            variants.append(replace(case, metrics=tuple((k, v) for k, v in metrics.items() if k != key)))
        for invalid in variants:
            with patch.object(lab, "_digest", side_effect=AssertionError("unreviewed fixture must not open")), \
                    patch.object(lab, "_read_metadata", side_effect=AssertionError("unreviewed record must not open")):
                with self.assertRaises(lab.Blocked):
                    publish(self.workspace, self.root, case=invalid, approved_root=self.root)
                result = read_evidence(self.root, self.workspace, case.accepted_at_sha,
                                       invalid.evidence_id, case=invalid, approved_root=self.root)
                self.assertEqual(result["status"], "UNKNOWN")
                self.assertFalse(result["acceptedCurrent"])
        self.assertEqual(list(self.root.iterdir()), [])
        out = publish(self.workspace, self.root, case=case, approved_root=self.root)
        self.assertEqual(out["evidenceStatus"], "FAILED_NOT_ACCEPTED")
        for head in (case.build_sha, case.accepted_at_sha):
            result = read_evidence(self.root, self.workspace, head, case.evidence_id,
                                   case=case, approved_root=self.root)
            self.assertEqual(result["status"], "FAILED_NOT_ACCEPTED")
            self.assertFalse(result["acceptedCurrent"])
            self.assertFalse(result["performanceAccepted"])
            self.assertFalse(result["executionAllowed"])
            self.assertFalse(result["replayAllowed"])
            self.assertTrue(result["attemptConsumed"])
            self.assertEqual(result["diagnostic"]["terminalType"], kind)
            self.assertEqual(result["metrics"]["wrapperExitCode"], 124)
            self.assertEqual(result["metrics"]["appExitCode"], 1)
            self.assertFalse(result["metrics"]["appNaturalExitObserved"])
            self.assertTrue(result["metrics"]["appExitAfterWrapperTimeout"])
            self.assertTrue(result["metrics"]["appDirectTerminationObserved"])
            self.assertTrue(result["metrics"]["wrapperProcessAbsentVerified"])
            self.assertTrue(result["metrics"]["appProcessAbsentVerified"])
            self.assertEqual(result["metrics"]["journalApplied"], 2)
            self.assertNotIn(self.secret, json.dumps(result))

    def test_f_reviewed_negative_exact_binding_does_not_promote_acceptance(self):
        case = self._synthetic_case(REVIEWED_F, "f")
        result = publish(self.workspace, self.root, case=case, approved_root=self.root)
        self.assertEqual(result["evidenceStatus"], "FAILED_NOT_ACCEPTED")
        for head in (case.build_sha, case.accepted_at_sha):
            record = read_evidence(self.root, self.workspace, head, case.evidence_id,
                                   case=case, approved_root=self.root)
            self.assertEqual(record["status"], "FAILED_NOT_ACCEPTED")
            self.assertFalse(record["acceptedCurrent"])
            self.assertFalse(record["performanceAccepted"])
            self.assertFalse(record["replayAllowed"])
            self.assertFalse(record["executionAllowed"])
            self.assertEqual(record["metrics"]["journalApplied"], 41)
            self.assertEqual(record["metrics"]["receiptBindingsExact"], 41)
            self.assertEqual(record["metrics"]["unclassifiedFormulaChanges"], 2)
            self.assertFalse(record["metrics"]["fullComparatorInvoked"])
            self.assertFalse(record["metrics"]["perOperationAuditAttributionEstablished"])
            self.assertIsNone(record["metrics"]["appExitCode"])
            self.assertEqual(record["metrics"]["wrapperExitCode"], 2)
            self.assertTrue(record["metrics"]["ownProcessAbsentVerified"])
            self.assertFalse(record["metrics"]["strictScope"])
            self.assertNotIn(self.secret, json.dumps(record))
            self.assertLess(len(canonical(record)), MAX_REDACTED)

    def test_g_reviewed_negative_direct_app_observation_preserves_scope(self):
        case = self._synthetic_case(REVIEWED_G, "g")
        out = publish(self.workspace, self.root, case=case, approved_root=self.root)
        self.assertEqual(out["evidenceStatus"], "FAILED_NOT_ACCEPTED")
        for head in (case.build_sha, case.accepted_at_sha):
            record = read_evidence(self.root, self.workspace, head, case.evidence_id,
                                   case=case, approved_root=self.root)
            self.assertEqual(record["status"], "FAILED_NOT_ACCEPTED")
            self.assertFalse(record["acceptedCurrent"])
            self.assertFalse(record["performanceAccepted"])
            self.assertFalse(record["executionAllowed"])
            self.assertFalse(record["replayAllowed"])
            self.assertTrue(record["attemptConsumed"])
            self.assertEqual(record["metrics"]["wrapperExitCode"], 124)
            self.assertEqual(record["metrics"]["appExitCode"], 1)
            self.assertIsNone(record["metrics"]["launcherAppExitCode"])
            self.assertFalse(record["metrics"]["appNaturalExitObserved"])
            self.assertTrue(record["metrics"]["appExitAfterWrapperTimeout"])
            self.assertTrue(record["metrics"]["receiptMembershipAndDigestExact"])
            self.assertEqual(record["metrics"]["journalApplied"], 41)
            self.assertEqual(record["metrics"]["receiptBindingsExact"], 41)
            self.assertEqual(record["metrics"]["unclassifiedFormulaChanges"], 2)
            self.assertEqual(record["metrics"]["semanticFormulaKeyDelta"], 0)
            self.assertFalse(record["metrics"]["fullComparatorInvoked"])
            self.assertFalse(record["metrics"]["perOperationAuditAttributionEstablished"])
            self.assertNotIn(self.secret, json.dumps(record))
            self.assertLess(len(canonical(record)), MAX_REDACTED)

    def test_h_one_command_triple_exact_build_and_refusal_artifact_bound(self):
        case = self._synthetic_case(REVIEWED_H, "h")
        key, rel, _ = next(x for x in case.artifacts if x[0] == "oneCommandResult")
        path = case.fixture / rel
        original = path.read_bytes()
        path.write_bytes(b"tampered final command result")
        with self.assertRaisesRegex(lab.Blocked, "HASH_MISMATCH"):
            publish(self.workspace, self.root, case=case, approved_root=self.root)
        self.assertEqual(list(self.root.iterdir()), [])
        path.write_bytes(original)
        out = publish(self.workspace, self.root, case=case, approved_root=self.root)
        self.assertEqual(out["evidenceStatus"], "ACCEPTED")
        for head in (case.build_sha, case.accepted_at_sha):
            record = read_evidence(self.root, self.workspace, head, case.evidence_id,
                                   case=case, approved_root=self.root)
            self.assertEqual(record["status"], "ACCEPTED")
            self.assertEqual(record["acceptedCurrent"], head == case.build_sha)
            self.assertFalse(record["performanceAccepted"])
            self.assertFalse(record["executionAllowed"])
            self.assertFalse(record["replayAllowed"])
            self.assertTrue(record["attemptConsumed"])
            self.assertEqual(record["metrics"]["clients"], 3)
            self.assertEqual(record["metrics"]["journalApplied"], 6)
            self.assertEqual(record["metrics"]["auditRows"], 6)
            self.assertEqual(record["metrics"]["wpfProcessesStarted"], 3)
            self.assertEqual(record["metrics"]["preAttemptRefusals"], 2)
            self.assertEqual(record["metrics"]["priorAttemptsConsumed"], 0)
            self.assertEqual(record["metrics"]["roleMarkerBindingsVerified"], 15)
            self.assertTrue(record["metrics"]["ownProcessesAbsentVerified"])
            self.assertEqual(record["diagnostic"]["oneCommandResult"], "VERIFIED_PASS")
            self.assertNotEqual(record["diagnostic"]["reviewedToolSha"], record["buildSha"])
            self.assertTrue(record["diagnostic"]["precedingPreAttemptRefusalsRetained"])
            self.assertIn("previousRecipeRefusal", record["artifactSha256"])
            self.assertIn("previousDriverRefusal", record["artifactSha256"])
            self.assertNotIn(self.secret, json.dumps(record))
            self.assertLess(len(canonical(record)), MAX_REDACTED)

    def test_bad_id_root_workspace_or_head_denied_before_reads(self):
        self.publish()
        with patch.object(lab, "_read_metadata", side_effect=AssertionError("must not read")):
            for bad in ("../forge-run-evil", r"D:\file", "forge-run-" + "0" * 32, "x" * 1000):
                self.assertEqual(self.read(id=bad)["status"], "UNKNOWN")
            self.assertEqual(self.read(workspace=self.fixture)["reason"], "EVIDENCE_WORKSPACE_MISMATCH")
            self.assertEqual(self.read(head="bad")["reason"], "VERIFIED_HEAD_REQUIRED")
            self.assertEqual(self.read(root=self.fixture)["reason"], "EVIDENCE_ROOT_NOT_APPROVED")
        with self.assertRaisesRegex(lab.Blocked,"ROOT_NOT_APPROVED"):
            configured_root(self.fixture, approved=self.root)


if __name__ == "__main__":
    unittest.main()
