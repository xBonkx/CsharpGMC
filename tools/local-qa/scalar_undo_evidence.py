"""Verify native scalar-write/own-Undo observations in a Pilot baseline.json.

Run: python scalar_undo_evidence.py BASELINE.json
Older reports without exact pairs cannot verify this criterion. These are native
correctness checks, not WPF latency, throughput, heap or retained-byte samples.
"""
import argparse
import json
from pathlib import Path
import sys
from uuid import UUID


def require(ok, message):
    if not ok:
        raise ValueError(message)


def guid(value):
    require(isinstance(value, str) and str(UUID(value)) == value and UUID(value).int != 0,
            "invalid operation/session identity")
    return value


def number(value):
    require(type(value) is int and value >= 0, "invalid integer")
    return value


def validate(report):
    require(report["ScalarFive"] is True and report["Schema32Writer"] is True and
            report["Status"] == "PASS" and report["FailureType"] == "" and
            report["ScalarFiveUnfinishedProviderPhases"] == [], "unfinished or wrong fixture")
    nonce = report["Nonce"]
    require(isinstance(nonce, str) and UUID(nonce).hex == nonce and UUID(nonce).int != 0 and
            report["Database"] == "GmcSmetaPilot_SqlConcur_" + nonce[:12] and
            report["DatabaseCreated"] is True and report["HostsTouched"] is False, "wrong fixture identity")
    attempts = report["ScalarFiveAttempts"]
    cycles = report["ScalarFiveCycles"]
    require(isinstance(attempts, list) and len(attempts) == 13 and
            isinstance(cycles, list) and len(cycles) == 6, "incomplete attempts or cycles")
    by_key, by_id, sessions = {}, {}, {}
    for a in attempts:
        phase, client = a["Phase"], number(a["Client"])
        op, session = guid(a["Operation"]), guid(a["Session"])
        require((phase, client) not in by_key and op not in by_id and
                sessions.setdefault(client, session) == session, "duplicate or mismatched attempt")
        require(number(a["Document"]) > 0 and number(a["Position"]) > 0 and
                number(a["RequestStart"]) <= number(a["RequestEnd"]), "invalid target or clock")
        require(a["AlreadyRecorded"] is False, "replayed attempt")
        if a["State"] == "ConfirmedApplied":
            require(a["Confirmed"] is True and a["Conflict"] is False and
                    a["ErrorType"] is None and a["SqlErrorNumber"] is None, "unconfirmed mutation")
        else:
            require(phase == "same-field" and a["State"] == "Rejected" and a["Confirmed"] is False and
                    a["Conflict"] is True and a["SqlErrorNumber"] is None and
                    a["ErrorType"] in (None, "SqlWriteConflictException"), "unknown or unverified outcome")
        by_key[phase, client] = by_id[op] = a

    winners = [c for c in (5, 6) if by_key["same-field", c]["Confirmed"]]
    require(len(winners) == 1 and len(set(sessions.values())) == 7, "invalid conflict or clients")
    winner = winners[0]
    expected = {(p, i) for p in ("independent", "independent-undo") for i in range(5)}
    expected.update({("same-field", 5), ("same-field", 6), ("same-field-undo", winner)})
    require(set(by_key) == expected, "missing or unknown phase/client")
    edits = [by_key["independent", i] for i in range(5)]
    docs = [a["Document"] for a in edits]
    require(docs[:3] == [docs[0]] * 3 and docs[3:] == [docs[3]] * 2 and docs[0] != docs[3] and
            len({a["Position"] for a in edits}) == 5, "invalid independent fixture targets")
    conflicts = [by_key["same-field", i] for i in (5, 6)]
    for a in conflicts:
        require((a["Document"], a["Position"]) == (docs[0], edits[0]["Position"]), "wrong conflict target")
    for group in (edits, conflicts):
        require(max(a["RequestStart"] for a in group) < min(a["RequestEnd"] for a in group),
                "missing request overlap")

    seen = set()
    for c in cycles:
        mutation, undo = by_id[c["Mutation"]], by_id[c["Undo"]]
        client, phase = mutation["Client"], mutation["Phase"]
        require(client not in seen and phase in ("independent", "same-field") and mutation["Confirmed"] and
                undo is by_key[phase + "-undo", client] and
                mutation["Document"] == undo["Document"] and mutation["Position"] == undo["Position"],
                "duplicate, unrelated or missing own Undo")
        seen.add(client)
        marker = ("scalar-five-" + str(client) if phase == "independent" else
                  ("scalar-conflict-left" if client == 5 else "scalar-conflict-right"))
        require((c["Before"], c["After"], c["UndoBefore"], c["UndoAfter"]) == ("", marker, marker, ""),
                "native mutation/Undo values do not restore the original")
        group = edits if phase == "independent" else conflicts
        require(max(a["RequestEnd"] for a in group) <= number(c["MutationVerifiedAt"]) <= undo["RequestStart"] and
                undo["RequestEnd"] <= number(c["UndoVerifiedAt"]), "missing ordered readback")
    require(seen == {*range(5), winner}, "missing verified own Undo")
    ordered = sorted(cycles, key=lambda c: by_id[c["Mutation"]]["Client"])
    for previous, following in zip(ordered, ordered[1:]):
        next_client = by_id[following["Mutation"]]["Client"]
        start = (min(a["RequestStart"] for a in conflicts) if next_client == winner else
                 by_id[following["Undo"]]["RequestStart"])
        require(previous["UndoVerifiedAt"] <= start, "next step precedes verified Undo")
    return len(cycles)


def unique_object(pairs):
    result = {}
    for key, value in pairs:
        require(key not in result, "duplicate JSON field")
        result[key] = value
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("baseline", type=Path)
    args = parser.parse_args()
    try:
        with args.baseline.open(encoding="utf-8-sig") as source:
            count = validate(json.load(source, object_pairs_hook=unique_object))
    except (OSError, KeyError, ValueError, TypeError) as err:
        print("Evidence rejected:", err, file=sys.stderr)
        return 2
    print(f"Verified {count} native scalar note/own-Undo pairs; not a performance measurement.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
