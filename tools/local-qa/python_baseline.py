"""Read-only Python reference producer for performance_matrix.py.

Run from a separate C# checkout, against a clean Python checkout and its
generator-owned local demo database. Never opens office SQL or executes writes.
SQL/client-only evidence; no GUI timing or independent financial parity claim.
"""
import argparse
import csv
import hashlib
import json
import platform
from pathlib import Path
import re
import subprocess
import sys
import time
import uuid

from performance_matrix import METRICS

DATABASE = re.compile(r"GmcSmetaPilot_Demo_Python_[0-9a-f]{12}")
LABEL = re.compile(r"[A-Za-z0-9_.-]{1,80}")
SIZES = (300, 2500, 10000, 25000)
FIELDS = ("iteration", "status", *METRICS, "started_ns", "finished_ns",
          "observed_rows", "result_digest", "error_type")


def validate(args):
    if not DATABASE.fullmatch(args.database):
        raise ValueError("Generator-owned Python demo database required")
    if not 30 <= args.runs <= 300 or args.contract <= 0:
        raise ValueError("Invalid run count or contract")
    if args.second_contract is not None and (args.second_contract <= 0 or
                                             args.second_contract == args.contract):
        raise ValueError("Second contract must be distinct and positive")
    for value in (args.dataset, args.machine_profile):
        if not LABEL.fullmatch(value) or value == "UNSPECIFIED":
            raise ValueError("Explicit non-secret labels required")


def clean_sha(repo):
    def git(*args):
        return subprocess.check_output(
            ["git", "-C", str(repo), *args], text=True, timeout=15,
            stderr=subprocess.DEVNULL).strip()
    if Path(git("rev-parse", "--show-toplevel")).resolve() != repo.resolve():
        raise ValueError("Expected Python checkout root")
    if git("status", "--porcelain"):
        raise ValueError("Python checkout must be clean")
    sha = git("rev-parse", "HEAD")
    if not re.fullmatch(r"[a-f0-9]{40}|[a-f0-9]{64}", sha):
        raise ValueError("Invalid Git identity")
    return sha


def read_only_sql(statement):
    # Conservative guard for trusted reference-generated SQL, not a general
    # T-SQL parser or replacement for the local demo database identity guard.
    if not re.match(r"\s*SELECT\b", statement, re.I) or ";" in statement:
        return False
    return not re.search(
        r"\b(?:INTO|INSERT|UPDATE|DELETE|MERGE|EXEC(?:UTE)?|CREATE|ALTER|DROP|"
        r"TRUNCATE|GRANT|DENY|REVOKE|BACKUP|RESTORE|DBCC|USE|SET)\b",
        statement, re.I)


def fingerprint(value):
    return hashlib.sha256(repr(value).encode("utf-8")).hexdigest()


def failure_status(exc):
    if isinstance(exc, KeyboardInterrupt):
        return "CANCELLED"
    orig = getattr(exc, "orig", exc)
    args = getattr(orig, "args", ())
    if isinstance(exc, TimeoutError) or (args and args[0] in ("HYT00", "HYT01")):
        return "TIMEOUT"
    return "FAIL"


MEMORY_METRICS = ("private_bytes", "working_set_bytes")


def windows_memory_probe():
    """Return a process-memory sampler; no extra packages or SQL required."""
    if sys.platform != "win32":
        return None
    import ctypes
    from ctypes import wintypes

    class ProcessMemoryCountersEx(ctypes.Structure):
        _fields_ = [
            ("cb", wintypes.DWORD), ("PageFaultCount", wintypes.DWORD),
            ("PeakWorkingSetSize", ctypes.c_size_t),
            ("WorkingSetSize", ctypes.c_size_t),
            ("QuotaPeakPagedPoolUsage", ctypes.c_size_t),
            ("QuotaPagedPoolUsage", ctypes.c_size_t),
            ("QuotaPeakNonPagedPoolUsage", ctypes.c_size_t),
            ("QuotaNonPagedPoolUsage", ctypes.c_size_t),
            ("PagefileUsage", ctypes.c_size_t),
            ("PeakPagefileUsage", ctypes.c_size_t),
            ("PrivateUsage", ctypes.c_size_t),
        ]

    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    psapi = ctypes.WinDLL("psapi", use_last_error=True)
    kernel.GetCurrentProcess.argtypes = []
    kernel.GetCurrentProcess.restype = wintypes.HANDLE
    read = psapi.GetProcessMemoryInfo
    read.argtypes = [wintypes.HANDLE, ctypes.POINTER(ProcessMemoryCountersEx), wintypes.DWORD]
    read.restype = wintypes.BOOL
    handle = kernel.GetCurrentProcess()

    def sample():
        counters = ProcessMemoryCountersEx()
        counters.cb = ctypes.sizeof(counters)
        if not read(handle, ctypes.byref(counters), counters.cb):
            raise ctypes.WinError(ctypes.get_last_error())
        return dict(private_bytes=int(counters.PrivateUsage),
                    working_set_bytes=int(counters.WorkingSetSize))
    return sample


def run_case(action, runs, expected_rows, count, memory=None):
    """Preserve every actual attempt, including warmup and first failure."""
    samples = []
    baseline = None
    for i in range(runs + 1):
        queries_before = count()
        cpu = time.process_time_ns()
        started = time.perf_counter_ns()
        result = {}
        try:
            rows, signature = action()
            finished = time.perf_counter_ns()
            if rows != expected_rows or (baseline is not None and signature != baseline):
                raise ValueError("Result changed during run")
            baseline = signature
            result = {"observed_rows": rows, "result_digest": signature}
            status = "WARMUP" if i == 0 else "OK"
            error = ""
        except (Exception, KeyboardInterrupt) as exc:
            finished = time.perf_counter_ns()
            status, error = failure_status(exc), type(exc).__name__
        # Sample memory after the timed action: the API overhead is not
        # included in elapsed/cpu or SQL counters. These are point-in-time
        # process counters, not peaks, retained allocations or managed bytes.
        cpu_ms = (time.process_time_ns()-cpu)/1_000_000
        sql_count = count()-queries_before
        if memory is not None:
            try:
                measured = memory()
                if set(measured) != set(MEMORY_METRICS) or any(
                        type(value) is not int or value < 0 for value in measured.values()):
                    raise ValueError("Invalid process memory counters")
                result.update(measured)
            except (Exception, KeyboardInterrupt) as exc:
                # Preserve the original action failure, if there was one.
                if not error:
                    status, error = failure_status(exc), type(exc).__name__
        sample = dict(iteration=i, status=status,
                      elapsed_ms=(finished-started)/1_000_000,
                      cpu_ms=cpu_ms,
                      sql_count=sql_count, started_ns=started,
                      finished_ns=finished, error_type=error, **result)
        samples.append(sample)
        if error:
            break
    return samples


def write_case(root, run_id, scenario, metadata, samples, stable):
    directory = root / run_id
    raw = directory / (scenario + ".csv")
    meta = directory / (scenario + ".json")
    with raw.open("x", encoding="utf-8", newline="") as stream:
        writer = csv.DictWriter(stream, fieldnames=FIELDS)
        writer.writeheader()
        writer.writerows(samples)
    complete = stable and len(samples) == metadata["runs"] + 1 and all(
        s["status"] in ("WARMUP", "OK") for s in samples)
    # This producer never marks independent correctness PASS. A stable row
    # count/digest and revision do not prove Python/C# money parity.
    required_metrics = ["elapsed_ms", "cpu_ms", "sql_count"]
    if metadata.get("memory_scope") == "windows_process_post_action":
        required_metrics.extend(MEMORY_METRICS)
        complete = complete and all(
            all(type(s.get(key)) is int and s[key] >= 0 for key in MEMORY_METRICS)
            for s in samples)
    payload = dict(metadata, run_id=run_id, scenario=scenario, client="Python",
                   raw=raw.relative_to(root).as_posix(), correctness="UNVERIFIED",
                   required_metrics=required_metrics,
                   revision_stable=stable, complete=complete,
                   timing_clock="perf_counter_ns", timing_frequency=1_000_000_000,
                   scope="SQL/client only; no physical render or editable-ready timing")
    with meta.open("x", encoding="utf-8") as stream:
        json.dump(payload, stream, indent=2, allow_nan=False)
    return complete


def produce(args):
    validate(args)
    repo = args.python_checkout.resolve(strict=True)
    sha = clean_sha(repo)
    if not (repo / "smeta" / "sql_server.py").is_file():
        raise ValueError("Missing reference Python client")
    root = args.out.resolve()
    run_id = "python-" + uuid.uuid4().hex
    (root / run_id).mkdir(parents=True, exist_ok=False)
    sys.dont_write_bytecode = True
    sys.path.insert(0, str(repo))
    # The reference's own demo guard verifies local shared-memory transport,
    # exact database, generator marker and schema before exposing the session.
    from smeta import demo_sql, builder
    from smeta.db import Contract
    from smeta.sql_server import open_sql_server
    from sqlalchemy import event
    import pyodbc
    old_argv = sys.argv[:]
    try:
        sys.argv[:] = [old_argv[0], "--demo", args.database]
        demo_sql.configure_profile(args.database)
        factory = open_sql_server(args.database)
    finally:
        sys.argv[:] = old_argv
    engine = factory.kw["bind"]
    query_count = 0

    @event.listens_for(engine, "before_cursor_execute")
    def count_select(conn, cursor, statement, parameters, context, executemany):
        nonlocal query_count
        if not read_only_sql(statement):
            raise RuntimeError("Non-read SQL rejected by benchmark")
        query_count += 1

    def count():
        return query_count

    def revision(conn):
        value = conn.exec_driver_sql(
            "SELECT [value] FROM dbo.meta WHERE [key]=N'rev'").scalar_one()
        if not value:
            raise ValueError("Missing revision")
        return value

    def positions(conn, contract):
        return int(conn.exec_driver_sql(
            "SELECT COUNT(*) FROM dbo.positions p JOIN dbo.systems sy "
            "ON sy.id=p.system_id WHERE sy.contract_id=?", (contract,)).scalar_one())

    def projection(contract):
        with factory(autoflush=False) as session:
            c = session.get(Contract, contract)
            if c is None:
                raise ValueError("Unknown contract")
            builder.preload_contract(session, c)
            rows = tuple(p.id for p in c.all_positions())
            # Real Python estimate money calculation, never a saved mutation.
            return len(rows), fingerprint((rows, c.material_sum(), c.smr(), c.total()))

    try:
        memory = windows_memory_probe()
        with engine.connect() as conn:
            # The reference factory uses SERIALIZABLE for its ORM sessions.
            # Do not keep a revision-row read lock across the entire benchmark:
            # each metadata/sample SELECT must observe committed state anew.
            conn = conn.execution_options(isolation_level="AUTOCOMMIT")
            if conn.exec_driver_sql("SELECT DB_NAME()").scalar_one() != args.database:
                raise ValueError("Unexpected database")
            rev = revision(conn)
            sql_version = str(conn.exec_driver_sql(
                "SELECT CONVERT(nvarchar(128),SERVERPROPERTY('ProductVersion'))").scalar_one())
            schema = str(conn.exec_driver_sql(
                "SELECT [value] FROM dbo.meta WHERE [key]=N'schema_version'").scalar_one())
            size = positions(conn, args.contract)
            if size <= 0:
                raise ValueError("Empty fixture")
            metadata = dict(sha=sha, dataset=args.dataset, machine_profile=args.machine_profile,
                            topology="LOCAL", cache="warm_process_existing_sql_cache",
                            build="Release", runtime="Python " + platform.python_version(),
                            os=platform.platform(), sql_version=sql_version,
                            schema=schema, dpi="N/A", resolution="N/A", runs=args.runs,
                            contract_id=args.contract, fixture_positions=size,
                            driver_version=pyodbc.version,
                            sample_isolation="AUTOCOMMIT", orm_isolation="reference_factory",
                            memory_scope=("windows_process_post_action" if memory is not None
                                          else "unavailable_on_this_platform"))
            all_complete = True
            def record(name, action, rows, contracts=1, **extra):
                nonlocal all_complete
                if revision(conn) != rev:
                    raise ValueError("Fixture changed before scenario")
                samples = run_case(action, args.runs, rows, count, memory=memory)
                try:
                    stable = revision(conn) == rev
                except Exception:
                    stable = False
                complete = write_case(root, run_id, name,
                    dict(metadata, rows=rows, contracts=contracts, **extra), samples, stable)
                all_complete = all_complete and complete
                if not complete:
                    raise RuntimeError("Incomplete scenario; see raw evidence")

            def roundtrip():
                return 1, fingerprint(conn.exec_driver_sql("SELECT 1").scalar_one())
            record("sql_roundtrip_select1", roundtrip, 1)
            for limit in SIZES:
                if size < limit:
                    # Explicit missing fixture, never a fabricated PASS or zero.
                    with (root / run_id / ("sample_%d.skip.json" % limit)).open("x", encoding="utf-8") as f:
                        json.dump(dict(status="SKIP", needed=limit, found=size), f)
                    all_complete = False
                    continue
                def sample(limit=limit):
                    data = [tuple(row) for row in conn.exec_driver_sql(
                        "SELECT TOP (%d) p.id,p.name,p.qty,p.price,p.purchase_price,p.work_price "
                        "FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id "
                        "WHERE sy.contract_id=? ORDER BY p.id" % limit, (args.contract,))]
                    return len(data), fingerprint(data)
                record("sample_%d" % limit, sample, limit)
            # Distinct scenario name: Python ORM projection is not a WPF load.
            record("python_estimate_projection", lambda: projection(args.contract), size)
            if args.second_contract is not None:
                second_size = positions(conn, args.second_contract)
                if second_size <= 0:
                    raise ValueError("Empty second fixture")
                def switch():
                    first = projection(args.contract)
                    second = projection(args.second_contract)
                    return second[0], fingerprint((first, second))
                record("python_switch_projection_a_to_b", switch, second_size, contracts=2,
                       second_contract_id=args.second_contract, second_fixture_positions=second_size)
            else:
                with (root / run_id / "switch.skip.json").open("x", encoding="utf-8") as f:
                    json.dump(dict(status="SKIP", reason="second contract not supplied"), f)
                all_complete = False
            print("Local evidence:", root / run_id)
            return 0 if all_complete else 3
    finally:
        engine.dispose()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--python-checkout", type=Path, required=True)
    parser.add_argument("--database", required=True)
    parser.add_argument("--contract", type=int, required=True)
    parser.add_argument("--second-contract", type=int)
    parser.add_argument("--runs", type=int, default=30)
    parser.add_argument("--dataset", required=True)
    parser.add_argument("--machine-profile", required=True)
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    try:
        return produce(args)
    except KeyboardInterrupt:
        return 130
    except Exception as exc:
        # Provider details could contain secrets or internal paths.
        print("Python benchmark stopped:", type(exc).__name__, file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())
