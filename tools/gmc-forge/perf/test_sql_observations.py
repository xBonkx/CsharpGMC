"""Synthetic detached SQL artifact pairs only; no database, WPF or actual benchmark."""
from copy import deepcopy
import hashlib
import json
from pathlib import Path
import tempfile
import unittest
from contextlib import redirect_stdout
from io import StringIO

from sql_observations import (OPERATIONS, PROVIDER_FIELDS, SCOPE, SCHEMA,
                              main, summarize_sql_profile)

SHA="a"*40
RUN="20261231-150000-abcdef12"


def profile():
    return [{"Operation":name,"Rows":1+i,"ElapsedMs":12.5+i,"CommandCount":1+i,
             "Provider":dict.fromkeys(PROVIDER_FIELDS,2),"ServerDelta":{
                 "CpuMs":3,"LogicalReads":100,"Reads":0,"Writes":0},
             "WaitDelta":{"PRIVATE_WAIT_IDENTIFIER":{"Count":1,"Milliseconds":1}},"RevisionStable":True}
            for i,name in enumerate(OPERATIONS)]


def evidence():
    return {"FormatVersion":2,"RawTimingVersion":1,"StopwatchFrequency":10_000_000,
            "RunId":RUN,"SourceSha":SHA,"StartedUtc":"2026-12-31T15:00:00.0000000+00:00",
            "FinishedUtc":"2026-12-31T15:00:10.0000000+00:00",
            "ContractId":27,"PositionCount":2323,"DiagnosticsRequested":True,
            "RevisionStable":True,"ExitCode":0,"FailureType":"",
            "FailedSamples":0,"TimeoutSamples":0,"CancelledSamples":0,
            "Dataset":"PRIVATE_DATASET","Cases":[{"Private":"SELECT SECRET_SQL"}],
            "Diagnostics":[{"Name":"operation_profile","Status":"OK",
                            "Detail":"PRIVATE_DIAGNOSTIC_TEXT","File":"sql-operation-profile.json"}]}


class OperationProfileTests(unittest.TestCase):
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root=Path(self.temp.name)
        self.run=self.root/RUN
        self.run.mkdir()
        self.e=self.run/"evidence.json"
        self.p=self.run/"sql-operation-profile.json"
        self.a=self.root/"assertion.json"

    def write(self,ev=None,pro=None,*,review=None,evidence_raw=None,profile_raw=None,assertion_raw=None,assertion=True):
        self.e.write_bytes(evidence_raw if evidence_raw is not None else json.dumps(evidence() if ev is None else ev).encode())
        self.p.write_bytes(profile_raw if profile_raw is not None else json.dumps(profile() if pro is None else pro).encode())
        data={"schema":SCHEMA,"scope":SCOPE,"evidenceKind":"reviewed-artifact-pair",
              "sourceCommit":SHA,"runId":RUN,"evidenceSha256":hashlib.sha256(self.e.read_bytes()).hexdigest(),
              "profileSha256":hashlib.sha256(self.p.read_bytes()).hexdigest()}
        if review: data.update(review)
        self.a.write_bytes(assertion_raw if assertion_raw is not None else json.dumps(data).encode())
        return summarize_sql_profile(self.e,self.p,self.a if assertion else None,SHA)

    def test_exact_profile_and_detached_counts_not_sql_requests(self):
        r=self.write()
        self.assertEqual(r["status"],"OBSERVED_ONLY",r)
        self.assertTrue(r["artifactIdentityAssertionMatched"])
        self.assertTrue(r["nativeRunMetadataMatched"])
        self.assertFalse(r["nativeSourceShaVerifiedAsBuildIdentity"])
        self.assertEqual(tuple(r["operations"]),OPERATIONS)
        one=r["operations"]["select1"]
        self.assertEqual(one["providerExecuteCalls"],1)
        self.assertEqual(one["providerRoundTrips"],2)
        self.assertEqual(one["observedServerSessionDelta"]["Reads"],0)
        self.assertEqual(one["sqlServerRequestCount"]["status"],"UNKNOWN")
        self.assertEqual(r["sqlServerRequestCount"]["status"],"UNKNOWN")
        self.assertEqual(r["wpfSqlRequestsPerOperation"]["status"],"UNKNOWN")
        self.assertEqual(r["dmvSampleRequestCount"]["status"],"UNKNOWN")
        out=json.dumps(r)
        self.assertNotIn("PRIVATE",out)
        self.assertNotIn("SECRET_SQL",out)
        self.assertNotIn(str(self.root),out)
        self.assertNotIn(RUN,out)
        self.assertNotIn("2323",out)
        self.assertNotIn("totalRequests",out)

    def test_missing_assertion_no_counts(self):
        r=self.write(assertion=False)
        self.assertEqual(r["status"],"UNKNOWN")
        self.assertEqual(r["reason"],"ARTIFACT_ASSERTION_REQUIRED")
        self.assertNotIn("operations",r)

    def test_independent_native_and_artifact_identity_mismatch(self):
        for review in ({"profileSha256":"b"*64},{"evidenceSha256":"c"*64},{"sourceCommit":"d"*40},
                       {"runId":"20261231-150001-abcdef12"},{"scope":"wpf"},{"extra":"private"}):
            with self.subTest(review=review):
                r=self.write(review=review)
                self.assertEqual(r["status"],"UNKNOWN")
                self.assertFalse(r["artifactIdentityAssertionMatched"])
                self.assertNotIn("operations",r)
        ev=evidence(); ev["SourceSha"]="b"*40
        self.assertEqual(self.write(ev)["reason"],"NATIVE_RUN_IDENTITY_MISMATCH")

    def test_artifact_mutated_after_pinning_is_not_reused(self):
        self.write()
        self.p.write_text(self.p.read_text()+" ",encoding="utf-8")
        r=summarize_sql_profile(self.e,self.p,self.a,SHA)
        self.assertEqual(r["reason"],"ARTIFACT_DIGEST_MISMATCH")
        self.assertNotIn("operations",r)

    def test_missing_provider_event_and_dmv_visibility_remain_null(self):
        ev=evidence(); ev["ExitCode"]=6; ev["Diagnostics"][0]["Status"]="INCOMPLETE"
        p=profile(); p[1]["CommandCount"]=None; p[1]["Provider"]["ServerRoundtrips"]=None
        p[1]["ServerDelta"]=None; p[1]["WaitDelta"]=None
        r=self.write(ev,p)
        self.assertEqual(r["status"],"PARTIAL",r)
        self.assertTrue(r["artifactIdentityAssertionMatched"])
        one=r["operations"]["estimate"]
        self.assertIsNone(one["providerExecuteCalls"])
        self.assertIsNone(one["providerRoundTrips"])
        self.assertIsNone(one["observedServerSessionDelta"])
        self.assertFalse(one["waitDeltaObserved"])
        self.assertEqual(one["providerSelectCount"],2)
        self.assertEqual(r["operations"]["select1"]["providerExecuteCalls"],1)

    def test_unrelated_optional_diagnostic_partial_not_profile_missing(self):
        ev=evidence(); ev["ExitCode"]=6
        ev["Diagnostics"].append({"Name":"index_inventory","Status":"UNAVAILABLE","Detail":"PRIVATE","File":""})
        r=self.write(ev)
        self.assertEqual(r["status"],"PARTIAL")
        self.assertEqual(r["nativeProfileStatus"],"OK")
        self.assertEqual(r["operations"]["estimate"]["providerExecuteCalls"],2)

    def test_unstable_run_or_operation_is_not_comparable(self):
        ev=evidence(); ev["RevisionStable"]=False; ev["ExitCode"]=4
        r=self.write(ev)
        self.assertEqual(r["status"],"UNKNOWN")
        self.assertNotIn("operations",r)
        ev=evidence(); ev["ExitCode"]=6; ev["Diagnostics"][0]["Status"]="INCOMPLETE"
        p=profile(); p[3]["RevisionStable"]=False
        r=self.write(ev,p)
        self.assertEqual(r["status"],"PARTIAL")
        self.assertEqual(r["operations"]["cost_summary"]["status"],"UNKNOWN")
        self.assertNotIn("providerExecuteCalls",r["operations"]["cost_summary"])

    def test_fail_closed_missing_operation_duplicate_invalid_counter_and_status(self):
        cases=[]
        p=profile(); p.pop(); cases.append(p)
        p=profile(); p[1]["Operation"]="select1"; cases.append(p)
        p=profile(); p[2]["Operation"]="write"; cases.append(p)
        p=profile(); p[3]["CommandCount"]=0; cases.append(p)
        p=profile(); p[3]["Provider"]["ServerRoundtrips"]=-1; cases.append(p)
        p=profile(); p[3]["Provider"]["SelectCount"]=True; cases.append(p)
        p=profile(); p[3]["ElapsedMs"]=-1.0; cases.append(p)
        p=profile(); p[3]["CommandCount"]=None; cases.append(p)  # inconsistent native OK
        for p in cases:
            r=self.write(pro=p)
            self.assertEqual(r["status"],"UNKNOWN")
            self.assertNotIn("operations",r)

    def test_native_diag_relative_path_not_followed(self):
        ev=evidence(); ev["Diagnostics"][0]["File"]="../PRIVATE.json"
        r=self.write(ev)
        self.assertEqual(r["reason"],"OPERATION_PROFILE_UNAVAILABLE")
        self.assertNotIn("PRIVATE",json.dumps(r))
        self.assertNotIn("operations",r)

    def test_duplicate_json_keys_and_nonfinite_never_accepted(self):
        raw=json.dumps(profile()).replace('"Rows": 1','"Rows": 1, "Rows": 2',1).encode()
        self.assertEqual(self.write(profile_raw=raw)["reason"],"DUPLICATE_JSON_FIELD")
        raw=json.dumps(profile()).replace('"ElapsedMs": 12.5','"ElapsedMs": NaN',1).encode()
        self.assertEqual(self.write(profile_raw=raw)["reason"],"NONFINITE_JSON_VALUE")

    def test_cli_returns_compact_only(self):
        self.write()
        stdout=StringIO()
        with redirect_stdout(stdout):
            rc=main(["--expected-sha",SHA,"--run-evidence",str(self.e),"--operation-profile",str(self.p),
                     "--artifact-assertion",str(self.a)])
        r=json.loads(stdout.getvalue())
        self.assertEqual(rc,0)
        self.assertEqual(r["operations"]["procurement"]["providerExecuteCalls"],6)
        self.assertNotIn(str(self.root),stdout.getvalue())


if __name__=="__main__":
    unittest.main()
