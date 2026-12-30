"""Detached RemoteSqlBench operation-profile evidence; never a WPF/server request count."""
from __future__ import annotations

import argparse
from datetime import datetime, timedelta
import hashlib
import json
import math
from pathlib import Path
import re

from trace_report import InvalidTrace, SHA, require, shape

SCOPE = "remote-sql-bench-read-only-operation-profile"
SCHEMA = "gmc-sql-profile-evidence-v1"
OPERATIONS = ("select1","estimate","totals","cost_summary","navigation","procurement")
PROVIDER_FIELDS = ("ServerRoundtrips","SelectCount","SelectRows","SumResultSets",
                   "BytesReceived","BytesSent","ExecutionTime","NetworkServerTime")
SERVER_FIELDS = ("CpuMs","LogicalReads","Reads","Writes")
OP_FIELDS = {"Operation","Rows","ElapsedMs","CommandCount","Provider","ServerDelta","WaitDelta","RevisionStable"}
PROOF_FIELDS = {"schema","evidenceKind","scope","sourceCommit","runId","evidenceSha256","profileSha256"}
HASH = re.compile(r"[0-9a-f]{64}")
RUN = re.compile(r"[0-9]{8}-[0-9]{6}-[0-9a-f]{8}")


def exact_object(data, keys, reason):
    require(isinstance(data,dict) and set(data)==set(keys),reason)


def unique_pairs(pairs):
    out={}
    for k,v in pairs:
        require(k not in out,"DUPLICATE_JSON_FIELD")
        out[k]=v
    return out


def reject_constant(_):
    raise InvalidTrace("NONFINITE_JSON_VALUE")


def read_json(path, limit):
    initial=shape(path)
    require(initial[0]<=limit,"SQL_EVIDENCE_BYTE_LIMIT")
    with path.open("rb") as stream:
        raw=stream.read(limit+1)
    require(len(raw)==initial[0] and shape(path)==initial,"SQL_EVIDENCE_CHANGED")
    data=json.loads(raw.decode("utf-8-sig"),object_pairs_hook=unique_pairs,parse_constant=reject_constant)
    return data,hashlib.sha256(raw).hexdigest()


def integer(v, minimum=0, maximum=2**63-1):
    require(type(v) is int and minimum<=v<=maximum,"INVALID_COUNTER")
    return v


def boolean(v):
    require(type(v) is bool,"INVALID_BOOLEAN")
    return v


def duration(v):
    require(type(v) in (int,float) and math.isfinite(v) and 0<=v<=1e12,"INVALID_DURATION")
    return round(v,3)


def nullable_counter(v):
    return None if v is None else integer(v)


def utc(v):
    require(isinstance(v,str) and len(v)<=48,"INVALID_RUN_TIME")
    value=datetime.fromisoformat(v)
    require(value.utcoffset()==timedelta(0),"INVALID_RUN_TIME")
    return value


def validate_assertion(proof, sha, evidence_digest, profile_digest):
    exact_object(proof,PROOF_FIELDS,"INVALID_ARTIFACT_ASSERTION")
    require(proof["schema"]==SCHEMA and proof["scope"]==SCOPE
            and proof["evidenceKind"]=="reviewed-artifact-pair","INVALID_ARTIFACT_ASSERTION_SCOPE")
    require(proof["sourceCommit"]==sha and isinstance(proof["runId"],str)
            and RUN.fullmatch(proof["runId"]),"ARTIFACT_ASSERTION_IDENTITY_MISMATCH")
    for key in ("evidenceSha256","profileSha256"):
        require(isinstance(proof[key],str) and HASH.fullmatch(proof[key]),"INVALID_ARTIFACT_DIGEST")
    require(proof["evidenceSha256"]==evidence_digest and proof["profileSha256"]==profile_digest,
            "ARTIFACT_DIGEST_MISMATCH")


def native_profile_status(evidence, proof, parent):
    require(isinstance(evidence,dict),"INVALID_RUN_EVIDENCE")
    require(integer(evidence.get("FormatVersion"))==2 and integer(evidence.get("RawTimingVersion"))==1,
            "UNSUPPORTED_BENCHMARK_FORMAT")
    integer(evidence.get("StopwatchFrequency"),1)
    require(evidence.get("SourceSha")==proof["sourceCommit"] and evidence.get("RunId")==proof["runId"]
            and parent.name==proof["runId"],"NATIVE_RUN_IDENTITY_MISMATCH")
    datetime.strptime(proof["runId"][:15],"%Y%m%d-%H%M%S")
    require(utc(evidence.get("FinishedUtc"))>=utc(evidence.get("StartedUtc")),"INVALID_RUN_TIME")
    integer(evidence.get("ContractId"),1,2**31-1); integer(evidence.get("PositionCount"))
    require(boolean(evidence.get("DiagnosticsRequested")),"PROFILE_DIAGNOSTICS_NOT_REQUESTED")
    require(boolean(evidence.get("RevisionStable")) and evidence.get("FailureType")=="","BENCHMARK_RUN_NOT_STABLE")
    exit_code=integer(evidence.get("ExitCode"),0,2**31-1)
    # Program emits 6 for an incomplete optional diagnostic, not a failed
    # read/write or revision change. Its unrelated diagnostic failures do not
    # erase a separately observed provider counter, but mark the report partial.
    require(exit_code in (0,6),"BENCHMARK_RUN_NOT_COMPLETED")
    require(all(integer(evidence.get(k))==0 for k in ("FailedSamples","TimeoutSamples","CancelledSamples")),
            "BENCHMARK_SAMPLES_INCOMPLETE")
    diag=evidence.get("Diagnostics")
    require(isinstance(diag,list) and 1<=len(diag)<=64 and all(isinstance(d,dict) for d in diag),
            "INVALID_DIAGNOSTICS_INDEX")
    names=[d.get("Name") for d in diag]
    require(all(isinstance(n,str) and re.fullmatch(r"[a-z][a-z0-9_]{0,80}",n) for n in names)
            and len(names)==len(set(names)),"INVALID_DIAGNOSTICS_INDEX")
    matches=[d for d in diag if d.get("Name")=="operation_profile"]
    require(len(matches)==1,"EXACT_OPERATION_PROFILE_REQUIRED")
    entry=matches[0]
    exact_object(entry,{"Name","Status","Detail","File"},"INVALID_PROFILE_INDEX_ENTRY")
    status=entry["Status"]
    require(status in ("OK","INCOMPLETE") and entry["File"]=="sql-operation-profile.json",
            "OPERATION_PROFILE_UNAVAILABLE")
    require((exit_code==0)==all(d.get("Status")=="OK" for d in diag),"BENCHMARK_EXIT_STATUS_MISMATCH")
    require(all(d.get("Status") in ("OK","INCOMPLETE","UNAVAILABLE") for d in diag),"INVALID_DIAGNOSTIC_STATUS")
    return status,exit_code


def operation(row):
    exact_object(row,OP_FIELDS,"INVALID_OPERATION_PROFILE_ROW")
    name=row["Operation"]
    require(name in OPERATIONS,"UNKNOWN_PROFILE_OPERATION")
    rows=integer(row["Rows"],0,2**31-1); elapsed=duration(row["ElapsedMs"])
    # SqlOperationProfile.CommandCounter.Count returns null when no event was
    # observed, not 0; a literal zero cannot come from that producer.
    commands=None if row["CommandCount"] is None else integer(row["CommandCount"],1,2**31-1)
    provider=row["Provider"]
    exact_object(provider,PROVIDER_FIELDS,"INVALID_PROVIDER_COUNTER_FIELDS")
    counters={k:nullable_counter(provider[k]) for k in PROVIDER_FIELDS}
    server=row["ServerDelta"]
    if server is not None:
        exact_object(server,SERVER_FIELDS,"INVALID_SERVER_COUNTER_FIELDS")
        server={k:integer(server[k]) for k in SERVER_FIELDS}
    waits=row["WaitDelta"]
    if waits is not None:
        require(isinstance(waits,dict) and len(waits)<=1024,"INVALID_WAIT_COUNTER_FIELDS")
        for wait,v in waits.items():
            require(re.fullmatch(r"[A-Za-z0-9_]{1,120}",wait),"INVALID_WAIT_COUNTER_NAME")
            exact_object(v,{"Count","Milliseconds"},"INVALID_WAIT_COUNTER_FIELDS")
            integer(v["Count"]); integer(v["Milliseconds"])
    stable=boolean(row["RevisionStable"])
    complete=stable and commands is not None and server is not None and waits is not None and all(
        v is not None for v in counters.values())
    # A rejected revision cannot establish a controlled read measurement. Do
    # not release those counters as comparable data even if the bytes exist.
    if not stable:
        return name,{"status":"UNKNOWN","reason":"OPERATION_REVISION_NOT_STABLE"},complete
    return name,{"status":"OBSERVED_ONLY" if complete else "PARTIAL",
        "rowsReturned":rows,"elapsed_ms":elapsed,
        "providerExecuteCalls":commands,
        "providerRoundTrips":counters["ServerRoundtrips"],
        "providerSelectCount":counters["SelectCount"],
        "providerSelectRows":counters["SelectRows"],
        "providerResultSets":counters["SumResultSets"],
        "providerBytesReceived":counters["BytesReceived"],
        "providerBytesSent":counters["BytesSent"],
        "providerExecutionTimeMs":counters["ExecutionTime"],
        "providerNetworkServerTimeMs":counters["NetworkServerTime"],
        "observedServerSessionDelta":server,
        "waitDeltaObserved":waits is not None,
        "sqlServerRequestCount":{"status":"UNKNOWN","reason":"EXECUTE_CALL_OR_ROUNDTRIP_IS_NOT_SERVER_REQUEST"},
        },complete


def summarize_sql_profile(evidence_path, profile_path, assertion_path, expected_sha):
    """Report only a pinned detached artifact pair; no implicit search or execution."""
    result={"status":"UNKNOWN","scope":SCOPE,"artifactIdentityAssertionMatched":False,
            "nativeSourceShaVerifiedAsBuildIdentity":False,
            "wpfSqlRequestsPerOperation":{"status":"UNKNOWN","reason":"DETACHED_SQL_READ_PROFILE_NOT_WPF_TRACE"},
            "sqlServerRequestCount":{"status":"UNKNOWN","reason":"PROVIDER_CALLS_AND_ROUNDTRIPS_NOT_SERVER_REQUESTS"},
            "dmvSampleRequestCount":{"status":"UNKNOWN","reason":"NO_REVIEWED_DMV_CAPTURE_AND_SAMPLING_NOT_COMPLETE"}}
    try:
        require(isinstance(expected_sha,str) and SHA.fullmatch(expected_sha),"EXPECTED_SHA_REQUIRED")
        require(assertion_path is not None,"ARTIFACT_ASSERTION_REQUIRED")
        ep=Path(evidence_path).resolve(strict=True)
        pp=Path(profile_path).resolve(strict=True)
        ap=Path(assertion_path).resolve(strict=True)
        require(len({ep,pp,ap})==3 and ep.name=="evidence.json" and pp.name=="sql-operation-profile.json"
                and ep.parent==pp.parent,"EXACT_ARTIFACT_PAIR_REQUIRED")
        assertion,_=read_json(ap,16*1024)
        evidence,edigest=read_json(ep,16*1024*1024)
        profile,pdigest=read_json(pp,256*1024)
        validate_assertion(assertion,expected_sha,edigest,pdigest)
        profile_status,exit_code=native_profile_status(evidence,assertion,ep.parent)
        # Native evidence carries RunId/SourceSha, not a profile digest. The
        # detached review assertion binds both raw artifact hashes; neither a
        # signature nor a process/build authentication claim.
        require(isinstance(profile,list) and len(profile)==len(OPERATIONS),"EXACT_SIX_READ_OPERATIONS_REQUIRED")
        operations={}; all_complete=True
        for row in profile:
            name,item,complete=operation(row)
            require(name not in operations,"DUPLICATE_PROFILE_OPERATION")
            operations[name]=item
            all_complete &= complete
        require(set(operations)==set(OPERATIONS),"EXACT_SIX_READ_OPERATIONS_REQUIRED")
        require((profile_status=="OK")==all_complete,"PROFILE_STATUS_COUNTER_MISMATCH")
        result.update({"artifactIdentityAssertionMatched":True,"nativeRunMetadataMatched":True,
            "nativeProfileStatus":profile_status,"nativeBenchmarkExitCode":exit_code,
            "status":"OBSERVED_ONLY" if all_complete and exit_code==0 else "PARTIAL",
            "operations":{name:operations[name] for name in OPERATIONS},
            "limitations":"Independent isolated nonpooled read-only benchmark; supplied artifact assertion is not authenticated. No WPF/operation join, exact server requests, writes/COMMIT or full acceptance. Never sum provider metrics."})
    except InvalidTrace as exc:
        result["reason"]=str(exc)
    except (OSError,ValueError,TypeError,UnicodeError,OverflowError,KeyError,RecursionError):
        result["reason"]="UNREADABLE_OR_INVALID_SQL_EVIDENCE"
    return result


class Parser(argparse.ArgumentParser):
    def error(self,message):
        raise InvalidTrace("INVALID_CLI_ARGUMENTS")


def main(argv=None):
    cli=Parser(description=__doc__,allow_abbrev=False)
    cli.add_argument("--expected-sha",required=True)
    cli.add_argument("--run-evidence",required=True)
    cli.add_argument("--operation-profile",required=True)
    cli.add_argument("--artifact-assertion",required=True)
    try:
        a=cli.parse_args(argv)
        result=summarize_sql_profile(a.run_evidence,a.operation_profile,a.artifact_assertion,a.expected_sha)
    except InvalidTrace as exc:
        result={"status":"UNKNOWN","reason":str(exc)}
    print(json.dumps(result,ensure_ascii=True,separators=(",",":"),allow_nan=False))
    return 0 if result["status"]=="OBSERVED_ONLY" else 2


if __name__=="__main__":
    raise SystemExit(main())
