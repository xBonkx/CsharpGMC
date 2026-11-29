"""Run isolated WPF document-open attempts and adapt their checkpoint CSVs.
No live database creation, forced cache flushing, or fabricated outcomes.
"""
import argparse
import json
import os
from pathlib import Path
import re
import subprocess
import sys

from wpf_startup_evidence import convert, read_sample
from performance_matrix import KEYS, SHA, TOPOLOGIES


def validate(meta):
    if not SHA.fullmatch(meta["sha"]) or not re.fullmatch(r"[A-Za-z0-9_.-]{1,80}", meta["run_id"]):
        raise ValueError("invalid run identity")
    if type(meta["runs"]) is not int or not 30 <= meta["runs"] <= 300:
        raise ValueError("need 30-300 measured attempts")
    if meta["cache"] not in ("cold", "warm") or meta["client"] != "CSharp" or meta["build"] != "Release":
        raise ValueError("invalid scope")
    if meta["scenario"] != "wpf_document_open" or meta["topology"] not in TOPOLOGIES:
        raise ValueError("invalid scenario or topology")
    if type(meta["contract_id"]) is not int or meta["contract_id"] <= 0 or type(meta["rows"]) is not int or meta["rows"] <= 0 or meta["contracts"] != 1:
        raise ValueError("invalid document fixture")
    if any(meta[k] in (None, "", "UNSPECIFIED") for k in KEYS):
        raise ValueError("missing comparison key")


def run_attempt(exe, directory, meta, index, timeout, runner=subprocess.run):
    sample_dir = directory / f"attempt-{index:03d}"
    sample_dir.mkdir()
    status = "WARMUP" if index == 0 else "OK"
    try:
        proc = runner([str(exe), "--wpf-document-open-check", str(sample_dir),
                       meta["run_id"], meta["cache"], str(meta["contract_id"]), str(meta["rows"])],
                      timeout=timeout, check=False, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        if proc.returncode:
            status = "FAIL"
    except subprocess.TimeoutExpired:
        status = "TIMEOUT"
    except KeyboardInterrupt:
        status = "CANCELLED"
    except OSError:
        status = "FAIL"
    traces = list(sample_dir.glob("wpf-document-*.csv"))
    sample = {"status": status}
    if len(traces) == 1 and traces[0].is_file() and traces[0].stat().st_size:
        sample["trace"] = traces[0].relative_to(directory).as_posix()
        if status in ("WARMUP", "OK"):
            try:
                read_sample(traces[0], meta["run_id"], meta["cache"])
            except (OSError, ValueError, TypeError, KeyError):
                sample["status"] = "FAIL"
    elif status in ("WARMUP", "OK"):
        sample["status"] = "FAIL"
    return sample


def campaign(exe, root, meta, timeout, runner=subprocess.run):
    validate(meta)
    if os.environ.get("GMC_SMETA_RETENTION_ISOLATED_ACCOUNT") != "1":
        raise ValueError("dedicated test account opt-in required")
    if not 1 <= timeout <= 600:
        raise ValueError("invalid process timeout")
    directory = root / meta["run_id"]
    directory.mkdir(parents=True, exist_ok=False)
    data = {**meta, "raw": "raw.csv", "correctness": "UNVERIFIED",
            "required_metrics": ["elapsed_ms", "sql_count", "cpu_ms", "private_bytes",
                                 "working_set_bytes", "managed_bytes"],
            "cache_scope": "first document in new process" if meta["cache"] == "cold" else
                           "same document reopened in new process after warmup",
            "samples": []}
    data.pop("correctness_evidence", None)
    manifest = directory / "run.json"
    # Checkpoint every actual attempt; cancellation does not invent remaining samples.
    for i in range(meta["runs"] + 1):
        sample = run_attempt(exe, directory, meta, i, timeout, runner)
        data["samples"].append(sample)
        pending = directory / "run.tmp"
        pending.write_text(json.dumps(data, indent=2, allow_nan=False), encoding="utf-8")
        pending.replace(manifest)
        if sample["status"] == "CANCELLED":
            return 130
    convert(manifest)
    return 0 if all(s["status"] in ("OK", "WARMUP") for s in data["samples"]) else 3


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("executable", type=Path)
    parser.add_argument("metadata", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--timeout", type=int, default=180)
    args = parser.parse_args()
    try:
        if os.name != "nt":
            raise ValueError("Windows WPF required")
        exe = args.executable.resolve(strict=True)
        if not exe.is_file() or exe.name.lower() != "gmcsmeta.app.checks.exe":
            raise ValueError("expected prebuilt App.Checks executable")
        meta = json.loads(args.metadata.read_text(encoding="utf-8-sig"))
        return campaign(exe, args.output.resolve(), meta, args.timeout)
    except (OSError, ValueError, TypeError, KeyError) as error:
        print("Document campaign rejected:", type(error).__name__, file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())
