"""Validate complete Pilot write-report status and chronology before conversion."""
from collections import Counter


def validate_report_integrity(report, version):
    seen = set()
    statuses = Counter()
    for scenario in report["scenarios"]:
        name, status = scenario["Scenario"], scenario["Status"]
        if (not isinstance(name, str) or not name.strip() or name in seen or
                status not in ("PASS", "FAIL", "SKIP")):
            raise ValueError("invalid or duplicate scenario outcome")
        seen.add(name)
        statuses[status] += 1
    if statuses["FAIL"]:
        raise ValueError("failed scenario in write report")
    # The v2 Pilot producer always emits all three aggregate counts. Older
    # minimal v1 reports remain readable, but supplied counts must reconcile.
    if version >= 2 or "pass" in report or "skip" in report:
        for key in ("pass", "fail", "skip"):
            count = report.get(key)
            if type(count) is not int or count != statuses[key.upper()]:
                raise ValueError("scenario outcome count mismatch")
    # PilotCases.RunAll is sequential and RecordWriteEvidence appends rows.
    # Checking each operation alone would permit impossible overlapping runs
    # or a shuffled group with otherwise valid iteration numbers and clocks.
    previous = 0
    for row in report["write_evidence"]:
        start = row["StartedTimestamp"]
        finish = row["ReadbackFinishedTimestamp"]
        if (type(start) is not int or type(finish) is not int or
                not previous <= start <= finish):
            raise ValueError("nonsequential write evidence across operations")
        previous = finish
