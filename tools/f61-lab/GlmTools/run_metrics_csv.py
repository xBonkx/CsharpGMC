"""Export per-run series metrics of F61 comparison blocks to CSV (read-only analysis).

Usage: python -I run_metrics_csv.py <lab-root> <block-tag[,tag2...]> <variant1> [<variant2> ...]

One row per Test step of every Results/GLM/runs/<Variant>-*-<block>/f61-series-*/series.json:
the same numbers Run-F61.ps1 writes (maxima over the series, milliseconds). Check steps and
DetailedTrace series are skipped. Output goes to stdout as comma-separated text.
"""
import glob
import json
import os
import sys

root, block = sys.argv[1], sys.argv[2]
variants = sys.argv[3:]
COLUMNS = ("QueueMaxMs", "OpeningGapMaxMs", "EditGapMaxMs", "AdmissionMaxMs", "DocumentLoadMaxMs", "SqlPingMaxMs")

print("Variant,Block,Run,Step,StartedUtc," + ",".join(COLUMNS) + ",DataStatus,LatitudeStatus,Created,Cleaned")
for variant in variants:
    for tag in block.split(","):
        pattern = os.path.join(root, "Results", "GLM", "runs", "%s-*-%s" % (variant, tag), "f61-series-*", "series.json")
        for series_file in sorted(glob.glob(pattern)):
            with open(series_file, encoding="utf-8-sig") as handle:
                series = json.load(handle)
            if series.get("DetailedTrace"):
                continue
            run = os.path.basename(os.path.dirname(os.path.dirname(series_file)))
            for step in series.get("Steps", []):
                if step.get("Mode") != "Test":
                    continue
                values = ["%.1f" % float(step[c]) if step.get(c) is not None else "" for c in COLUMNS]
                print(",".join([variant, tag, run, str(step["Step"]), series.get("StartedUtc", "")] + values +
                               [str(step.get("DataStatus")), str(step.get("LatencyStatus")),
                                str(step.get("Created")), str(step.get("Cleaned"))]))
