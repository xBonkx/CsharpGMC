"""Opt-in real Python Qt workspace startup and document-open comparison.

Controller runs one fresh process per attempt. Startup = QApplication through
ready workspace after reference imports and guarded SQL preflight. Document cold
= first document after workspace startup; warm = reopen in the same process.
None means cold OS/server cache. No business mutations or physical scan-out claim.
"""
import argparse
import csv
import json
import math
import os
from pathlib import Path
import re
import subprocess
import sys
import time

METRICS = ("elapsed_ms", "sql_count", "ui_stall_ms", "private_bytes", "working_set_bytes",
           "managed_bytes", "cpu_ms", "retained_bytes", "bytes_received")
EXTRA = ("entry_ns", "first_render_ns", "ready_ns", "first_render_ms", "navigation_contracts", "error_type")
DOCUMENT = "python_qt_document_open"
STARTUP = "python_qt_workspace_startup"
REQUIRED = ("elapsed_ms", "sql_count", "cpu_ms", "private_bytes", "working_set_bytes")
LABEL = re.compile(r"[A-Za-z0-9_.-]{1,80}")
DATABASE = re.compile(r"GmcSmetaPilot_Demo_Python_[0-9a-f]{12}")


def validate(meta, database):
    if not DATABASE.fullmatch(database) or not re.fullmatch(r"[a-f0-9]{40}|[a-f0-9]{64}", meta["sha"]):
        raise ValueError("invalid demo database or reference identity")
    if not LABEL.fullmatch(meta["run_id"]) or meta["run_id"] == "UNSPECIFIED":
        raise ValueError("invalid run ID")
    scenario = meta["scenario"]
    if (meta["client"], meta["topology"], meta["build"]) != ("Python", "LOCAL", "Release") or \
            scenario not in (DOCUMENT, STARTUP) or meta["cache"] not in ("cold", "warm"):
        raise ValueError("invalid comparison scope")
    if scenario == STARTUP and (meta["cache"] != "cold" or meta.get("nav_mode") not in ("contracts", "kp")):
        raise ValueError("startup requires cold process and explicit active navigation mode")
    for key in ("runs", "rows", "contract_id", "contracts"):
        if type(meta[key]) is not int or meta[key] <= 0:
            raise ValueError("invalid fixture or run count")
    if not 30 <= meta["runs"] <= 300 or (scenario == DOCUMENT and meta["contracts"] != 1):
        raise ValueError("need 30-300 measured attempts and valid document scope")
    for key in ("dataset", "machine_profile", "runtime", "os", "sql_version", "schema", "dpi", "resolution"):
        if meta[key] in ("", None, "UNSPECIFIED", "N/A"):
            raise ValueError("missing measured environment label")


def check_sample(sample):
    for key in ("entry_ns", "first_render_ns", "ready_ns", "sql_count", "private_bytes", "working_set_bytes"):
        if type(sample[key]) is not int or sample[key] < 0:
            raise ValueError("invalid raw counter")
    entry, first, ready = (sample[k] for k in ("entry_ns", "first_render_ns", "ready_ns"))
    if not entry < first < ready or sample["sql_count"] <= 0:
        raise ValueError("missing paint/read evidence")
    for key, expected in (("elapsed_ms", (ready-entry)/1e6), ("first_render_ms", (first-entry)/1e6)):
        if not math.isclose(sample[key], expected, rel_tol=1e-12, abs_tol=1e-9):
            raise ValueError("invalid derived interval")
    if not math.isfinite(sample["cpu_ms"]) or sample["cpu_ms"] < 0:
        raise ValueError("invalid CPU")
    result = {key: sample[key] for key in (*REQUIRED, "entry_ns", "first_render_ns", "ready_ns", "first_render_ms")}
    if "navigation_contracts" in sample:
        count = sample["navigation_contracts"]
        if type(count) is not int or count <= 0:
            raise ValueError("invalid navigation count")
        result["navigation_contracts"] = count
    return result


def run_attempt(directory, request, index, timeout, runner=subprocess.run):
    attempt = directory / f"attempt-{index:03d}"
    attempt.mkdir()
    config = attempt / "request.json"
    config.write_text(json.dumps(request, allow_nan=False), encoding="utf-8")
    report = attempt / "sample.json"
    status = "WARMUP" if index == 0 else "OK"
    try:
        proc = runner([sys.executable, str(Path(__file__).resolve()), "--worker",
                       str(config), str(report)], timeout=timeout, check=False,
                      stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        if proc.returncode:
            status = "FAIL"
        elif not report.is_file():
            raise ValueError("missing worker evidence")
        else:
            raw = json.loads(report.read_text(encoding="utf-8"))
            if raw["sha"] != request["meta"]["sha"] or raw["run_id"] != request["meta"]["run_id"] or \
                    raw["cache"] != request["meta"]["cache"] or raw["contract_id"] != request["meta"]["contract_id"] or \
                    raw["rows"] != request["meta"]["rows"] or raw["revision_stable"] is not True:
                raise ValueError("worker identity mismatch")
            if raw.get("scenario") != request["meta"]["scenario"]:
                raise ValueError("worker scenario mismatch")
            if raw["scenario"] == STARTUP:
                if raw.get("nav_mode") != request["meta"]["nav_mode"] or \
                        raw.get("navigation_contracts") != request["meta"]["contracts"]:
                    raise ValueError("worker navigation scope mismatch")
            elif "navigation_contracts" in raw:
                raise ValueError("unexpected startup evidence in document sample")
            return dict(iteration=index, status=status, **check_sample(raw))
    except subprocess.TimeoutExpired:
        status = "TIMEOUT"
    except KeyboardInterrupt:
        status = "CANCELLED"
    except (OSError, ValueError, TypeError, KeyError, OverflowError):
        status = "FAIL"
    return dict(iteration=index, status=status)


def campaign(root, request, timeout=180, runner=subprocess.run):
    meta = request["meta"]
    validate(meta, request["database"])
    if not 1 <= timeout <= 600:
        raise ValueError("invalid timeout")
    directory = root / meta["run_id"]
    directory.mkdir(parents=True, exist_ok=False)
    data = dict(meta, raw="raw.csv", correctness="UNVERIFIED",
                required_metrics=list(REQUIRED), timing_clock="perf_counter_ns",
                cache_scope=("fresh process; SQL preflight and reference imports precede timing"
                             if meta["scenario"] == STARTUP else
                             ("first document in new process after workspace startup" if meta["cache"] == "cold"
                              else "same document reopened after warmup in new process")),
                scope=("QApplication through navigation viewport paint and ready workspace; no physical presentation"
                       if meta["scenario"] == STARTUP else
                       "Qt viewport paint and enabled editor checkpoints; no physical presentation"))
    data.pop("correctness_evidence", None)
    with (directory / "run.json").open("x", encoding="utf-8") as f:
        json.dump(data, f, indent=2, allow_nan=False)
    all_ok = True
    with (directory / "raw.csv").open("x", encoding="utf-8", newline="") as f:
        writer = csv.DictWriter(f, fieldnames=("iteration", "status", *METRICS, *EXTRA))
        writer.writeheader()
        for i in range(meta["runs"] + 1):
            sample = run_attempt(directory, request, i, timeout, runner)
            writer.writerow(sample)
            f.flush()
            if sample["status"] == "CANCELLED":
                return 130
            all_ok = all_ok and sample["status"] in ("WARMUP", "OK")
    return 0 if all_ok else 3


def worker(request):
    if os.name != "nt" or os.environ.get("GMC_SMETA_RETENTION_ISOLATED_ACCOUNT") != "1":
        raise ValueError("Windows dedicated test account required")
    from python_baseline import clean_sha, windows_memory_probe
    from python_baseline_guard import require_reference_files, read_only_sql
    meta, database = request["meta"], request["database"]
    validate(meta, database)
    repo = Path(request["reference"]).resolve(strict=True)
    require_reference_files(repo)
    if clean_sha(repo) != meta["sha"] or any(n == "smeta" or n.startswith("smeta.") for n in sys.modules):
        raise ValueError("reference changed or already imported")
    sys.dont_write_bytecode = True
    sys.path.insert(0, str(repo))
    sys.argv[:] = [sys.argv[0], "--demo", database, "--smoke-test"]
    from smeta import demo_sql, sql_server
    demo_sql.configure_profile(database)
    from PySide6.QtCore import QObject, QEvent
    from PySide6.QtWidgets import QApplication
    from sqlalchemy import event
    from smeta.ui.theme import apply_theme
    from smeta.ui.main_window import MainWindow
    from smeta.ui.kp_columns import ROLE, LAZY
    from smeta.db import Contract
    factory = sql_server.open_sql_server(database)
    engine = factory.kw["bind"]
    queries = 0

    @event.listens_for(engine, "before_cursor_execute")
    def guard(conn, cursor, statement, parameters, context, executemany):
        nonlocal queries
        if not read_only_sql(statement):
            raise RuntimeError("Non-read SQL rejected by Qt benchmark")
        queries += 1

    def snapshot():
        with engine.connect().execution_options(isolation_level="AUTOCOMMIT") as conn:
            demo_sql.require_local(conn.exec_driver_sql(demo_sql.IDENTITY_SQL).one(), database)
            rev = conn.exec_driver_sql("SELECT [value] FROM dbo.meta WHERE [key]=N'rev'").scalar_one()
            schema = conn.exec_driver_sql("SELECT [value] FROM dbo.meta WHERE [key]=N'schema_version'").scalar_one()
            version = conn.exec_driver_sql("SELECT CONVERT(nvarchar(128),SERVERPROPERTY('ProductVersion'))").scalar_one()
            ids = {int(r[0]) for r in conn.exec_driver_sql(
                "SELECT p.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=?",
                (meta["contract_id"],))}
            if not rev or str(schema) != str(meta["schema"]) or str(version) != str(meta["sql_version"]) or len(ids) != meta["rows"]:
                raise ValueError("fixture identity, schema, version or row count mismatch")
            nav_ids = None
            if meta["scenario"] == STARTUP:
                kinds = ("main", "dop") if meta["nav_mode"] == "contracts" else ("kp", "kp")
                nav_ids = {int(r[0]) for r in conn.exec_driver_sql(
                    "SELECT c.id FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id "
                    "WHERE o.archived=0 AND c.kind IN (?,?)", kinds)}
                if len(nav_ids) != meta["contracts"] or meta["contract_id"] not in nav_ids:
                    raise ValueError("navigation fixture scope mismatch")
            return rev, ids, nav_ids

    def pump_until(predicate):
        deadline = time.monotonic() + 60
        while not predicate():
            app.processEvents()
            if time.monotonic() >= deadline:
                raise TimeoutError("Qt checkpoint not reached")
            time.sleep(.001)

    class PaintProbe(QObject):
        paints = 0
        def eventFilter(self, obj, event):
            if event.type() == QEvent.Type.Paint:
                self.paints += 1
            return False

    window = None
    original_open = sql_server.open_sql_server
    try:
        before = snapshot()
        with factory(autoflush=False) as session:
            doc = session.get(Contract, meta["contract_id"])
            if doc is None or doc.locked or doc.stage_of is not None or doc.stage_rest or doc.obj.archived:
                raise ValueError("need unlocked active non-stage document")
        memory = windows_memory_probe()
        if memory is None:
            raise RuntimeError("Windows process memory unavailable")
        startup_queries, startup_cpu, startup_entry = queries, time.process_time_ns(), time.perf_counter_ns()
        app = QApplication([])
        apply_theme(app)
        # Reuse the already guarded factory only within this isolated process.
        def guarded_open(name):
            if name != database:
                raise ValueError("different database requested")
            return factory
        sql_server.open_sql_server = guarded_open
        window = MainWindow(sql_database=database)
        window._sync_timer.stop()  # never run heartbeat writes
        if window.Session is not factory or window.editor is None:
            raise RuntimeError("reference workspace did not initialize")
        editor = window.editor
        if editor.contract_id is not None:
            raise RuntimeError("workspace already opened a document")
        if meta["scenario"] == STARTUP:
            if window._nav_mode() != meta["nav_mode"]:
                raise ValueError("isolated profile navigation mode differs from metadata")
            navigation = window.tree.viewport()
            startup_probe = PaintProbe(navigation)
            navigation.installEventFilter(startup_probe)
            window.show()
            window._show(None)
            navigation.update()
            pump_until(lambda: startup_probe.paints >= 1)
            first = time.perf_counter_ns()

            def workspace_ready():
                return (window.isVisible() and window.isEnabled() and window.Session is factory
                        and window.pages.currentWidget() is window.empty
                        and editor.contract_id is None and window.tree.isVisible() and window.tree.isEnabled()
                        and not window.tree.signalsBlocked() and app.activeModalWidget() is None)

            pump_until(workspace_ready)
            seen = startup_probe.paints
            navigation.update()
            pump_until(lambda: startup_probe.paints > seen and workspace_ready())
            finished = time.perf_counter_ns()
            cpu_ms = (time.process_time_ns()-startup_cpu)/1e6
            sql_count = queries-startup_queries
            result = dict(entry_ns=startup_entry, first_render_ns=first, ready_ns=finished,
                          elapsed_ms=(finished-startup_entry)/1e6, first_render_ms=(first-startup_entry)/1e6,
                          cpu_ms=cpu_ms, sql_count=sql_count, **memory())
            # Compare the complete tree, including collapsed child documents, to
            # independent SQL IDs outside the timing interval.
            ids, stack = [], [window.tree.topLevelItem(i) for i in range(window.tree.topLevelItemCount())]
            while stack:
                item = stack.pop()
                key = item.data(0, ROLE)
                if key and key[0] == "contract":
                    ids.append(int(key[1]))
                stack.extend(item.child(i) for i in range(item.childCount()))
            if len(ids) != len(before[2]) or set(ids) != before[2]:
                raise RuntimeError("workspace navigation identities differ from fixture")
            result["navigation_contracts"] = len(ids)
            check_sample(result)
            if snapshot() != before or clean_sha(repo) != meta["sha"]:
                raise RuntimeError("fixture or source changed during attempt")
            return dict(result, revision_stable=True, sha=meta["sha"], run_id=meta["run_id"],
                        scenario=STARTUP, nav_mode=meta["nav_mode"], cache=meta["cache"],
                        contract_id=meta["contract_id"], rows=meta["rows"])

        window.show()
        window._show(None)
        pump_until(lambda: window.isVisible())
        app.processEvents()
        viewport = editor.tree.viewport()
        probe = PaintProbe(viewport)
        viewport.installEventFilter(probe)

        def ready():
            return (window.pages.currentWidget() is editor and editor.contract_id == meta["contract_id"]
                    and editor.body.currentIndex() == 0 and editor.tree.isVisible() and editor.tree.isEnabled()
                    and not editor._loading and not getattr(editor, "_filling", False)
                    and getattr(editor, "_ckpt", None) is None and not editor._lock)

        def open_document():
            probe.paints = 0
            start_queries, cpu, entry = queries, time.process_time_ns(), time.perf_counter_ns()
            window._show(("contract", meta["contract_id"]))
            viewport.update()
            pump_until(lambda: probe.paints >= 1)
            first = time.perf_counter_ns()  # after event dispatch, not hardware presentation
            pump_until(ready)
            seen = probe.paints
            viewport.update()
            pump_until(lambda: probe.paints > seen and ready())
            finished = time.perf_counter_ns()
            cpu_ms = (time.process_time_ns()-cpu)/1e6
            sql_count = queries-start_queries
            result = dict(entry_ns=entry, first_render_ns=first, ready_ns=finished,
                          elapsed_ms=(finished-entry)/1e6, first_render_ms=(first-entry)/1e6,
                          cpu_ms=cpu_ms, sql_count=sql_count, **memory())
            # Independent exact identity check is outside the timing interval.
            ids, stack = [], [editor.tree.topLevelItem(i) for i in range(editor.tree.topLevelItemCount())]
            while stack:
                item = stack.pop()
                key = item.data(0, ROLE)
                if key and key[0] == "pos":
                    ids.append(int(key[1]))
                stack.extend(item.child(i) for i in range(item.childCount()))
            if len(ids) != len(before[1]) or set(ids) != before[1]:
                raise RuntimeError("editor row identities differ from fixture")
            visible = editor.tree.itemAt(5, 2)
            while visible is not None and editor.tree.visualItemRect(visible).top() < viewport.height():
                if visible.data(0, LAZY) is False:
                    raise RuntimeError("visible row not materialized")
                visible = editor.tree.itemBelow(visible)
            check_sample(result)
            return result

        if meta["cache"] == "warm":
            open_document()
            window._show(None)
            app.processEvents()
        result = open_document()
        if snapshot() != before or clean_sha(repo) != meta["sha"]:
            raise RuntimeError("fixture or source changed during attempt")
        return dict(result, revision_stable=True, sha=meta["sha"], run_id=meta["run_id"],
                    scenario=DOCUMENT, cache=meta["cache"], contract_id=meta["contract_id"], rows=meta["rows"])
    finally:
        sql_server.open_sql_server = original_open
        if window is not None:
            window._sync_timer.stop()
            window.Session = None  # closeEvent must not issue presence DELETE
            window.close()
        engine.dispose()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--worker", nargs=2, type=Path)
    parser.add_argument("--reference", type=Path)
    parser.add_argument("--database")
    parser.add_argument("--metadata", type=Path)
    parser.add_argument("--out", type=Path)
    parser.add_argument("--timeout", type=int, default=180)
    args = parser.parse_args()
    try:
        if args.worker:
            config, report = args.worker
            result = worker(json.loads(config.read_text(encoding="utf-8")))
            with report.open("x", encoding="utf-8") as f:
                json.dump(result, f, allow_nan=False)
            return 0
        if os.name != "nt" or os.environ.get("GMC_SMETA_RETENTION_ISOLATED_ACCOUNT") != "1":
            raise ValueError("Windows dedicated test account required")
        from python_baseline import clean_sha
        from python_baseline_guard import require_external_output, require_reference_files
        repo = args.reference.resolve(strict=True)
        require_reference_files(repo)
        meta = json.loads(args.metadata.read_text(encoding="utf-8-sig"))
        if clean_sha(repo) != meta["sha"]:
            raise ValueError("metadata SHA differs from checkout")
        return campaign(require_external_output(repo, args.out),
                        dict(meta=meta, database=args.database, reference=str(repo)), args.timeout)
    except KeyboardInterrupt:
        return 130
    except Exception as exc:
        print("Python Qt campaign stopped:", type(exc).__name__, file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())
