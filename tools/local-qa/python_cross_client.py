"""Compare actual Python/C# benchmark artifacts without relabelling scenarios.

Inputs are read-only. Independent correctness snapshots are required for PASS:
they are captured outside timed iterations, not inferred from timing or row count.
"""
import argparse
import csv
import hashlib
import json
import math
from decimal import Decimal
from pathlib import Path
import re
import statistics
import sys

SQL_CASES = {"sql_roundtrip_select1", *("sample_" + str(n) for n in (300, 2500, 10000, 25000))}
COMMON = ("dataset", "machine_profile", "topology", "cache", "build", "schema",
          "contract_id", "rows", "runs")
SHA = re.compile(r"[0-9a-f]{40}|[0-9a-f]{64}")
LABEL = re.compile(r"[A-Za-z0-9_.-]{1,80}")
MONEY = ("materials", "smr", "total")


def read_json(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def evidence_file(root, name):
    if not isinstance(name, str) or not name or Path(name).is_absolute():
        raise ValueError("relative evidence path required")
    path = (root / name).resolve(strict=True)
    if not path.is_relative_to(root) or not path.is_file():
        raise ValueError("evidence outside directory")
    return path


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def validate_meta(meta):
    if not SHA.fullmatch(meta["sha"]) or not LABEL.fullmatch(meta["run_id"]) or meta["run_id"] == "UNSPECIFIED":
        raise ValueError("invalid run identity")
    for k in ("dataset", "machine_profile", "runtime", "os", "sql_version", "schema"):
        if not isinstance(meta[k], str) or meta[k] in ("", "UNSPECIFIED", "N/A"):
            raise ValueError("missing environment: " + k)
    if meta["topology"] != "LOCAL" or meta["build"] != "Release":
        raise ValueError("require comparable local Release runs")
    for k in ("contract_id", "rows", "runs"):
        if type(meta[k]) is not int or meta[k] <= 0:
            raise ValueError("invalid scope")
    if not 30 <= meta["runs"] <= 300:
        raise ValueError("invalid iteration count")


def csv_rows(path):
    with path.open(encoding="utf-8-sig", newline="") as stream:
        reader = csv.DictReader(stream)
        if not reader.fieldnames or len(reader.fieldnames) != len(set(reader.fieldnames)):
            raise ValueError("invalid CSV header")
        rows = list(reader)
    if any(None in r or None in r.values() for r in rows):
        raise ValueError("malformed CSV")
    return rows


def interval(start, end, frequency, recorded):
    start, end, frequency = int(start), int(end), int(frequency)
    ms = float(recorded)
    if frequency <= 0 or start < 0 or end <= start or not math.isfinite(ms) or ms <= 0:
        raise ValueError("invalid elapsed clock")
    if not math.isclose(ms, (end-start)*1000/frequency, rel_tol=1e-10, abs_tol=1e-8):
        raise ValueError("elapsed clock mismatch")
    return ms


def load_python(path, scenario):
    meta = read_json(path)
    if meta["client"] != "Python" or meta["scenario"] != scenario:
        raise ValueError("wrong Python scenario")
    validate_meta(meta)
    sql = scenario in SQL_CASES
    if sql:
        if meta["cache"] != "warm_process_existing_sql_cache" or meta.get("revision_stable") is not True:
            raise ValueError("unstable Python SQL run")
        # Baseline stores raw relative to the parent of the run directory.
        raw = evidence_file(path.parent.parent, meta["raw"])
        if raw.parent != path.parent:
            raise ValueError("raw file not owned by Python run")
    else:
        raw = evidence_file(path.parent, meta["raw"])
    rows = csv_rows(raw)
    return meta, raw, rows


def same_sql_version(left, right):
    if left == right:
        return True
    # SqlClient ServerVersion may omit the fourth ProductVersion component.
    # Only the actually available numeric components can be compared.
    if not all(re.fullmatch(r"\d+(?:\.\d+){2,3}", v) for v in (left, right)):
        return False
    a, b = ([int(x) for x in v.split(".")] for v in (left, right))
    return a[:min(len(a),len(b))] == b[:min(len(a),len(b))]


def load_csharp(path, scenario, python):
    original = read_json(path)
    if scenario in SQL_CASES:
        case = [c for c in original["Cases"] if c["Name"] == scenario]
        if len(case) != 1 or original["RevisionStable"] is not True or original["ExitCode"] != 0:
            raise ValueError("incomplete C# SQL run")
        meta = dict(sha=original["SourceSha"], run_id=original["RunId"], dataset=original["Dataset"],
                    machine_profile=original["MachineProfile"], topology=original["Topology"],
                    build=original["BuildConfiguration"], runtime=original["Runtime"], os=original["Os"],
                    sql_version=original["SqlServerVersion"], schema=str(original["SchemaVersion"]),
                    contract_id=original["ContractId"], rows=1 if scenario == "sql_roundtrip_select1"
                    else int(scenario.split("_")[1]), runs=original["Runs"],
                    cache="warm_process_existing_sql_cache")
        raw = evidence_file(path.parent, "samples.csv")
        rows = [r for r in csv_rows(raw) if r["case"] == scenario]
        if any(r["cache_mode"] != meta["cache"] or int(r["contract_id"]) != meta["contract_id"]
               or r["second_contract_id"] for r in rows):
            raise ValueError("C# SQL sample scope mismatch")
    else:
        meta = original
        if meta["client"] != "CSharp" or meta["scenario"] != "wpf_document_open":
            raise ValueError("wrong WPF scenario")
        raw = evidence_file(path.parent, meta["raw"])
        rows = csv_rows(raw)
    validate_meta(meta)
    if any(meta[k] != python[k] for k in COMMON) or not same_sql_version(meta["sql_version"], python["sql_version"]):
        raise ValueError("different comparison scope")
    if scenario not in SQL_CASES and (meta["contracts"] != 1 or python["contracts"] != 1 or
            any(meta[k] in (None, "", "N/A", "UNSPECIFIED") or meta[k] != python[k]
                for k in ("dpi", "resolution", "contracts"))):
        raise ValueError("different UI scope")
    return meta, raw, rows


def summarize(rows, meta, scenario, python):
    if not rows or len(rows) > meta["runs"] + 1:
        raise ValueError("invalid raw attempt count")
    if len(rows) < meta["runs"] + 1 and rows[-1]["status"] not in ("FAIL", "TIMEOUT", "CANCELLED"):
        raise ValueError("unexplained missing attempts")
    results = {"elapsed_ms": []}
    if scenario not in SQL_CASES:
        results["first_render_ms"] = []
    failures = 0
    signatures = set()
    outcomes = {"FAIL": 0, "TIMEOUT": 0, "CANCELLED": 0}
    for i, row in enumerate(rows):
        if int(row["iteration"]) != i:
            raise ValueError("invalid attempt index")
        expected = "WARMUP" if i == 0 else "OK"
        if row["status"] in ("FAIL", "TIMEOUT", "CANCELLED"):
            failures += 1
            outcomes[row["status"]] += 1
            continue
        if row["status"] != expected:
            raise ValueError("invalid outcome")
        if scenario in SQL_CASES:
            if int(row["observed_rows" if python else "rows"]) != meta["rows"]:
                raise ValueError("row count mismatch")
            if python:
                signature = row["result_digest"]
                if not re.fullmatch(r"[0-9a-f]{64}", signature):
                    raise ValueError("missing Python result digest")
                signatures.add(signature)
                ms = interval(row["started_ns"], row["finished_ns"], 10**9, row["elapsed_ms"])
            else:
                ms = interval(row["started_timestamp"], row["finished_timestamp"],
                              row["stopwatch_frequency"], row["elapsed_ms"])
        else:
            start, first, ready, freq = (
                (row["entry_ns"], row["first_render_ns"], row["ready_ns"], 10**9) if python else
                (row["entry_ticks"], row["first_render_ticks"], row["editable_ready_ticks"], row["frequency"]))
            first_ms = interval(start, first, freq, row["first_render_ms"])
            ms = interval(start, ready, freq, row["elapsed_ms"])
            if not first_ms < ms:
                raise ValueError("invalid paint/ready order")
            if i:
                results["first_render_ms"].append(first_ms)
        if i:
            results["elapsed_ms"].append(ms)
    if len(signatures) > 1:
        raise ValueError("Python result changed")
    def stats(values):
        if len(values) != meta["runs"]:
            return None
        values = sorted(values)
        return dict(p50=statistics.median(values), p95=values[math.ceil(.95*len(values))-1],
                    p99=values[math.ceil(.99*len(values))-1] if len(values) >= 100 else None)
    return {k: stats(v) for k, v in results.items()}, failures, outcomes


def snapshot(value):
    ids = value["position_ids"]
    if not isinstance(ids, list) or not ids or any(type(i) is not int or i <= 0 for i in ids) or len(set(ids)) != len(ids):
        raise ValueError("invalid snapshot identities")
    amounts = value["amounts"]
    if set(amounts) != set(MONEY):
        raise ValueError("missing financial fields")
    if any(not isinstance(amounts[k], str) or not re.fullmatch(r"-?\d+\.\d{2}", amounts[k]) for k in MONEY):
        raise ValueError("money must be exact two-decimal strings")
    return tuple(sorted(ids)), tuple(Decimal(amounts[k]) for k in MONEY)


def sql_snapshot(value, scenario, rows):
    # Independent exported result, not a row count or a money-only document
    # snapshot. Decimals are strings; exact values include NULL and row order.
    result = value["result"]
    if scenario == "sql_roundtrip_select1":
        if type(result) is not int or result != 1:
            raise ValueError("SELECT 1 proof must be scalar 1")
        return result
    if not isinstance(result, list) or len(result) != rows:
        raise ValueError("SQL proof row count mismatch")
    ids = []
    normalized = []
    for row in result:
        if not isinstance(row, list) or len(row) != 6 or type(row[0]) is not int or row[0] <= 0:
            raise ValueError("invalid SQL projection row")
        if row[1] is not None and not isinstance(row[1], str):
            raise ValueError("invalid projected name")
        ids.append(row[0])
        if any(v is not None and (not isinstance(v, str) or not re.fullmatch(r"-?\d+(?:\.\d+)?", v)) for v in row[2:]):
            raise ValueError("projected numbers must be exact decimal strings or NULL")
        normalized.append((row[0], row[1], *(Decimal(v) if v is not None else None for v in row[2:])))
    if ids != sorted(set(ids)):
        raise ValueError("SQL projection IDs must be unique and ordered")
    return tuple(normalized)


def correctness(proof, python, csharp, raw_python, raw_csharp):
    if proof is None:
        return "UNVERIFIED"
    data = read_json(proof)
    scenario = python["scenario"]
    if data["format"] != 1 or data["dataset"] != python["dataset"] or data["contract_id"] != python["contract_id"] or data["scenario"] != scenario:
        raise ValueError("wrong independent fixture")
    if not isinstance(data["expected"].get("source"), str) or not data["expected"]["source"].strip():
        raise ValueError("independent expectation provenance required")
    read = (lambda value: sql_snapshot(value, scenario, python["rows"])) if scenario in SQL_CASES else snapshot
    expected = read(data["expected"])
    for key, meta, raw in (("python", python, raw_python), ("csharp", csharp, raw_csharp)):
        item = data[key]
        if item["sha"] != meta["sha"] or item["run_id"] != meta["run_id"] or item["raw_sha256"] != digest(raw):
            raise ValueError("independent snapshot not bound to raw run")
        if item["revision_stable"] is not True:
            raise ValueError("unstable correctness snapshot")
        if key == "python" and python["scenario"] not in SQL_CASES and len(expected[0]) != python["rows"]:
            raise ValueError("independent snapshot count mismatch")
    return "PASS" if read(data["python"]) == expected == read(data["csharp"]) else "FAIL"


def compare(python_path, csharp_path, proof=None):
    scenario = read_json(python_path)["scenario"]
    if scenario not in SQL_CASES and scenario != "python_qt_document_open":
        raise ValueError("no equivalent C# timing scope (startup and ORM projections stay separate)")
    py, pyraw, pyrows = load_python(python_path, scenario)
    cs, csraw, csrows = load_csharp(csharp_path, scenario, py)
    if py["run_id"] == cs["run_id"] or pyraw == csraw or digest(pyraw) == digest(csraw):
        raise ValueError("reused evidence")
    a, af, ao = summarize(pyrows, py, scenario, True)
    b, bf, bo = summarize(csrows, cs, scenario, False)
    proof_status = correctness(proof, py, cs, pyraw, csraw)
    if af or bf:
        proof_status = "UNVERIFIED" if proof_status == "PASS" else proof_status
    # Framework/client counters and different paint mechanisms are deliberately
    # not treated as identical SQL counts, allocations or physical presentation.
    return dict(format=1, scenario=scenario, scope="SQL/client" if scenario in SQL_CASES else
                "document open; framework-specific paint/ready checkpoints, not hardware presentation",
                metadata={k: py[k] for k in COMMON}, python=dict(sha=py["sha"], run_id=py["run_id"],
                raw_sha256=digest(pyraw), runtime=py["runtime"], os=py["os"], sql_version=py["sql_version"], metrics=a, failed=af, outcomes=ao, attempted=len(pyrows)),
                csharp=dict(sha=cs["sha"], run_id=cs["run_id"], raw_sha256=digest(csraw),
                runtime=cs["runtime"], os=cs["os"], sql_version=cs["sql_version"], metrics=b, failed=bf, outcomes=bo, attempted=len(csrows)),
                correctness=proof_status, proof_sha256=digest(proof) if proof else None,
                status="BLOCKED" if af or bf or proof_status == "FAIL" else
                "DONE" if proof_status == "PASS" else "PARTIAL")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("python", type=Path)
    parser.add_argument("csharp", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--proof", type=Path)
    args = parser.parse_args()
    try:
        result = compare(args.python.resolve(), args.csharp.resolve(), args.proof)
        with args.output.open("x", encoding="utf-8") as stream:
            json.dump(result, stream, indent=2, allow_nan=False)
        return 0 if result["status"] == "DONE" else 3
    except (OSError, ValueError, TypeError, KeyError, OverflowError, ArithmeticError) as error:
        print("Comparison rejected:", type(error).__name__, file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())
