"""Strict bounded PHYSICAL_* runner evidence; no trace join, launch or SQL."""
from __future__ import annotations

from collections import Counter
import hashlib
import io
import json
from pathlib import Path
import re
import sys
import uuid

from trace_report import MAX_ROWS, NAME, SHA, InvalidTrace, number, require, shape, stats

TABS = ("Estimate", "Materials", "Summary")
BUDGET = 50
BASE_FIELDS = Counter({"qty":10, "price":10, "purchase_price":10, "name":3, "unit":3})
NOTES = {"Estimate":"note", "Materials":"cost_note"}
HEX64 = re.compile(r"[0-9a-f]{64}")
PROOF_KEYS = {"schema","sourceCommit","fixtureGuid","documentId","processId","appHostSha256",
              "assemblySha256","logSha256","exitCode","evidenceKind"}
MARKERS = {
    "PHYSICAL_STRICT_SCOPE", "PHYSICAL_TAB", "PHYSICAL_PLAN", "PHYSICAL_INPUT",
    "PHYSICAL_SETTLE", "PHYSICAL_SQL", "PHYSICAL_STRICT_LATENCY",
    "PHYSICAL_STRICT_COVERAGE", "PHYSICAL_STRICT_FINISH", "PHYSICAL_TIMEOUT",
}
CHAOS_MARKERS = {"CHAOS_CAMPAIGN","CHAOS_ORDER","CHAOS_PLAN","CHAOS_RECEIPTS","CHAOS_TERMINAL",
                 "PHYSICAL_RESULT","CHAOS_TOTALS","CHAOS_FINISH","CHAOS_RECEIPT_BINDING","CHAOS_RECEIPT",
                 "FORGE_PHYSICAL_CAMPAIGN_IDENTITY"}
DIAGNOSTIC_MARKERS = {"PHYSICAL_EDITOR_EVIDENCE","FORGE_PHYSICAL_SHUTDOWN","FORGE_PHYSICAL_TRACE_DRAIN"}
EDITOR_FLAGS = ("pre_clean_click","first_handled","beginning_canceled","same_current","same_source",
    "grid_focus","cell_focus","cell_editing","grid_enabled","grid_readonly","cell_enabled","cell_readonly",
    "column_readonly","editor_present","editor_visible","editor_enabled","editor_focus","editor_readonly",
    "editor_first_matches","waiting_draft","scoped_pending","awaiting_readback","refreshing","input_readback",
    "burst_present","addressed_lane","financial_root_basis","queue_blocked","queue_failed","recovery",
    "materials_editor","summary_editor","addressed_materials","addressed_summary")
CLOSE_FLAGS = ("recovery","close_barrier","scoped_pending","awaiting_readback","queue_blocked",
               "unresolved","save_error","conflict")
CLOSE_COUNTS = ("queue_pending","windows","visible_windows","active_windows")
CLOSE_STAGES = ("close_begin","close_returned","shutdown_begin","shutdown_returned")
RECEIPT_TARGET_ENTITY={"Object","Contract","System","Position","Act","ActLine","Procurement","Supplier",
                       "CatalogItem","Agreement","Attachment","Trash","Tag","Car","Shipment","Company","Person"}
RECEIPT_HASH=re.compile(r"[0-9A-Fa-f]{64}")
GUID_N=re.compile(r"[0-9a-f]{32}")
KV = re.compile(r"(?:^| )([A-Za-z][A-Za-z0-9_]*)=")


def fields(text):
    # Exact machine marker fields. Free text is never emitted in the report.
    hits = list(KV.finditer(text))
    require(hits and hits[0].start() == 0, "MALFORMED_PHYSICAL_MARKER")
    out = {}
    for i, match in enumerate(hits):
        key = match[1]
        require(key not in out, "DUPLICATE_MARKER_FIELD")
        out[key] = text[match.end():hits[i+1].start() if i+1 < len(hits) else len(text)]
    return out


def get(d, key):
    require(key in d, "MISSING_MARKER_FIELD")
    return d[key]


def count(d, key, lower=0):
    return number(get(d,key), lower)


def truth(d, key):
    value = get(d,key)
    require(value in ("True","False","true","false"), "INVALID_MARKER_BOOLEAN")
    return value.lower() == "true"


def ms(d, key, allow_nan=False):
    value = get(d,key)
    # Actual ru-RU WPF runner uses NumberFormatInfo.NaNSymbol with a
    # non-breaking space. It is missing evidence, never a measured zero.
    if allow_nan and value in ("NaN", "не\u00a0число"):
        return None
    require(re.fullmatch(r"[0-9]{1,12}(?:[.,][0-9]{1,3})?", value) is not None, "INVALID_MARKER_DURATION")
    return float(value.replace(",", "."))


def ratio(d, key, denominator):
    match = re.fullmatch(r"([0-9]{1,3})/([0-9]{1,3})", get(d,key))
    require(match and int(match[2]) == denominator and int(match[1]) <= denominator, "INVALID_MARKER_RATIO")
    return int(match[1])


def labels(d,key):
    value = get(d,key)
    if value == "-":
        return set()
    parts = value.split("|")
    require(len(parts) <= 64 and len(set(parts)) == len(parts)
            and all(NAME.fullmatch(p) for p in parts), "INVALID_FIELD_COVERAGE")
    return set(parts)


def strict_json(pairs):
    out = {}
    for k,v in pairs:
        require(k not in out,"DUPLICATE_IDENTITY_FIELD")
        out[k]=v
    return out


def identity_evidence(path, log_path, digest, document, sha, exit_code, campaign=None, require_campaign=False):
    if path is None:
        return False, "NO_EXPLICIT_REVIEWED_IDENTITY_EVIDENCE"
    p = Path(path).resolve(strict=True)
    require(p != log_path, "IDENTITY_EVIDENCE_NOT_SEPARATE")
    original = shape(p)
    require(original[0] <= 16384, "IDENTITY_EVIDENCE_TOO_LARGE")
    with p.open("rb") as stream:
        raw = stream.read(16385)
    require(len(raw) <= 16384 and shape(p)==original, "IDENTITY_EVIDENCE_CHANGED")
    data = json.loads(raw.decode("utf-8-sig"), object_pairs_hook=strict_json)
    require(isinstance(data,dict) and set(data)==PROOF_KEYS, "INVALID_IDENTITY_EVIDENCE")
    require(data["schema"]=="gmc-physical-input-evidence-v1"
            and data["evidenceKind"]=="reviewed-run-manifest", "INVALID_IDENTITY_EVIDENCE")
    require(type(data["documentId"]) is int and data["documentId"] > 0
            and type(data["processId"]) is int and 0 < data["processId"] <= 2**32-1
            and type(data["exitCode"]) is int, "INVALID_IDENTITY_EVIDENCE")
    for k in ("appHostSha256","assemblySha256","logSha256"):
        require(isinstance(data[k],str) and HEX64.fullmatch(data[k]), "INVALID_IDENTITY_EVIDENCE")
    require(isinstance(data["fixtureGuid"],str)
            and str(uuid.UUID(data["fixtureGuid"])) == data["fixtureGuid"]
            and uuid.UUID(data["fixtureGuid"]).int != 0, "INVALID_IDENTITY_EVIDENCE")
    require(data["sourceCommit"]==sha and data["documentId"]==document
            and data["logSha256"]==digest and exit_code is not None
            and data["exitCode"]==exit_code, "IDENTITY_EVIDENCE_MISMATCH")
    if require_campaign or campaign is not None:
        require(campaign is not None,"CAMPAIGN_IDENTITY_MARKER_MISSING")
        require(get(campaign,"database_guid")==uuid.UUID(data["fixtureGuid"]).hex
                and count(campaign,"document",1)==document
                and count(campaign,"pid",1)==data["processId"]
                and get(campaign,"trace_sha")==sha and count(campaign,"seed")==27001,
                "CAMPAIGN_IDENTITY_MARKER_MISMATCH")
    # This validates a supplied assertion and artifact bytes, NOT a signature,
    # actual apphost/PID/fixture verification or approval of the assertion.
    return True, ("EXPLICIT_ASSERTION_AND_CAMPAIGN_MARKER_MATCHED" if campaign is not None
                  else "EXPLICIT_ASSERTION_MATCHED_LOG_SHA_DOCUMENT_EXIT_AND_SOURCE_SHA")


def diagnostic_flag(d,key):
    v=get(d,key)
    require(v in ("true","false","UNKNOWN"),"INVALID_DIAGNOSTIC_BOOLEAN")
    return None if v=="UNKNOWN" else v=="true"


def diagnostic_count(d,key):
    v=get(d,key)
    return None if v=="UNKNOWN" else number(v)


class PhysicalDiagnosticEvidence:
    """Optional diagnostic overlay: never alters strict/chaos outcome or credits.
    Keep only bounded slot identities for cross-checking, never emit them.
    """
    def __init__(self):
        self.editor={t:{} for t in TABS}
        self.editor_seen={t:set() for t in TABS}
        self.editor_invalid={t:set() for t in TABS}
        self.editor_issues={t:Counter() for t in TABS}
        self.issues=Counter()
        self.shutdown={}
        self.shutdown_issues=Counter()
        self.trace={}
        self.trace_issues=Counter()
        self.seen=0

    def observe(self,name,rest,current,last_stage,tabs,scope,finish):
        self.seen+=1
        if name=="PHYSICAL_EDITOR_EVIDENCE":
            self.observe_editor(rest,current,last_stage,tabs,scope,finish)
        elif name=="FORGE_PHYSICAL_SHUTDOWN":
            self.observe_shutdown(rest,scope)
        else:
            self.observe_trace(rest,scope)

    def observe_editor(self,rest,current,last_stage,tabs,scope,finish):
        tab,_,body=rest.partition(" ")
        if tab not in TABS:
            self.issues["UNKNOWN_DIAGNOSTIC_TAB"]+=1
            return
        issues=self.editor_issues[tab]
        idx=None
        try:
            d=fields(body)
            idx=count(d,"index",1)
            require(idx<=39,"DIAGNOSTIC_INDEX_OUT_OF_RANGE")
            if idx in self.editor_seen[tab]:
                issues["DUPLICATE_EDITOR_EVIDENCE"]+=1
                self.editor_invalid[tab].add(idx)
                self.editor[tab].pop(idx,None)
                return
            self.editor_seen[tab].add(idx)
            require(scope is not None and finish is None and not self.shutdown and
                    current==tab and last_stage==2 and tab in tabs,
                    "EDITOR_EVIDENCE_OUT_OF_ORDER")
            input_rows=tabs[tab]["input"]
            require(input_rows and next(reversed(input_rows))==idx,
                    "EDITOR_EVIDENCE_SLOT_MISMATCH")
            r=input_rows[idx]
            require(truth(r,"attempted"),"EDITOR_EVIDENCE_WITHOUT_ATTEMPT")
            if set(d)=={"index","observation_error"}:
                require(NAME.fullmatch(d["observation_error"]),"INVALID_DIAGNOSTIC_ERROR_SHAPE")
                issues["EDITOR_OBSERVATION_ERROR"]+=1
                self.editor_invalid[tab].add(idx)
                return
            require(set(d)=={"index","row","field","beginning_count","queue_pending"}|set(EDITOR_FLAGS),
                    "INVALID_EDITOR_EVIDENCE_FIELDS")
            require(count(d,"row",1)==count(r,"row",1) and get(d,"field")==get(r,"field"),
                    "EDITOR_EVIDENCE_SLOT_MISMATCH")
            flags={k:diagnostic_flag(d,k) for k in EDITOR_FLAGS}
            # Each these is a direct bool in the source, not a missing probe.
            direct=("pre_clean_click","first_handled","same_current","same_source","grid_focus","cell_focus",
                    "cell_editing","grid_enabled","grid_readonly","cell_enabled","cell_readonly","column_readonly",
                    "editor_present","input_readback","burst_present","recovery","materials_editor",
                    "summary_editor","addressed_materials","addressed_summary")
            require(all(flags[k] is not None for k in direct),"UNEXPECTED_UNKNOWN_EDITOR_FLAG")
            beginnings=count(d,"beginning_count")
            pending=diagnostic_count(d,"queue_pending")
            require((beginnings==0)==(flags["beginning_canceled"] is None),"EDITOR_BEGINNING_CONTRADICTION")
            related=("editor_visible","editor_enabled","editor_focus","editor_readonly","editor_first_matches")
            require(all((flags[k] is not None)==flags["editor_present"] for k in related),
                    "EDITOR_PRESENCE_CONTRADICTION")
            require(all((flags[k] is not None)==(pending is not None) for k in ("queue_blocked","queue_failed")),
                    "EDITOR_QUEUE_CONTRADICTION")
            require(not flags["same_current"] or flags["same_source"],"EDITOR_OWNER_CONTRADICTION")
            ready=(flags["first_handled"] and flags["same_current"] and flags["cell_editing"]
                   and flags["editor_present"] and flags["editor_focus"] and flags["editor_readonly"] is False
                   and flags["editor_first_matches"])
            require(flags["pre_clean_click"]==truth(r,"click_clean") and bool(ready)==truth(r,"editor_ready"),
                    "EDITOR_READINESS_MISMATCH")
            self.editor[tab][idx]=(flags,beginnings,pending)
        except InvalidTrace as error:
            issues[str(error)]+=1
            if idx is not None and 1<=idx<=39:
                self.editor_invalid[tab].add(idx)
                self.editor[tab].pop(idx,None)

    def observe_shutdown(self,rest,scope):
        issues=self.shutdown_issues
        try:
            d=fields(rest)
            phase=get(d,"phase")
            require(scope is not None and phase in CLOSE_STAGES,"INVALID_SHUTDOWN_STAGE")
            require(phase not in self.shutdown,"DUPLICATE_SHUTDOWN_STAGE")
            require(phase==CLOSE_STAGES[len(self.shutdown)],"OUT_OF_ORDER_SHUTDOWN_STAGE")
            if set(d)=={"phase","observation_error"}:
                require(phase in CLOSE_STAGES[:2] and NAME.fullmatch(d["observation_error"]),
                        "INVALID_DIAGNOSTIC_ERROR_SHAPE")
                issues["SHUTDOWN_OBSERVATION_ERROR"]+=1
                self.shutdown[phase]=None
                return
            if phase in CLOSE_STAGES[2:]:
                require(set(d)=={"phase"},"INVALID_SHUTDOWN_EVIDENCE_FIELDS")
                self.shutdown[phase]={}
                return
            require(set(d)=={"phase","window_types"}|set(CLOSE_FLAGS)|set(CLOSE_COUNTS),
                    "INVALID_SHUTDOWN_EVIDENCE_FIELDS")
            flags={k:diagnostic_flag(d,k) for k in CLOSE_FLAGS}
            counts={k:diagnostic_count(d,k) for k in CLOSE_COUNTS}
            windows=counts["windows"]
            if windows is None:
                require(counts["active_windows"] is None and counts["visible_windows"] is None and
                        get(d,"window_types")=="UNKNOWN","SHUTDOWN_WINDOW_CONTRADICTION")
            else:
                types=get(d,"window_types").split(",") if windows else []
                require(len(types)==windows<=256 and all(NAME.fullmatch(t) for t in types)
                        and (windows or get(d,"window_types")=="")
                        and all(counts[k] is not None and counts[k]<=windows for k in ("visible_windows","active_windows")),
                        "SHUTDOWN_WINDOW_CONTRADICTION")
            require((flags["queue_blocked"] is None)==(counts["queue_pending"] is None),
                    "SHUTDOWN_QUEUE_CONTRADICTION")
            self.shutdown[phase]={"flags":flags,"counts":counts}
        except InvalidTrace as error:
            issues[str(error)]+=1

    def observe_trace(self,rest,scope):
        issues=self.trace_issues
        try:
            require(scope is not None and "close_begin" in self.shutdown,"TRACE_DRAIN_WITHOUT_CLOSE_BEGIN")
            d=fields(rest)
            if set(d)=={"observation_error"}:
                require(NAME.fullmatch(d["observation_error"]) and "error" not in self.trace,
                        "INVALID_OR_DUPLICATE_TRACE_DRAIN_ERROR")
                self.trace["error"]=True;issues["TRACE_DRAIN_OBSERVATION_ERROR"]+=1
            elif "requested" in d:
                require("requested" not in self.trace and "completion" not in self.trace and "error" not in self.trace,
                        "DUPLICATE_OR_LATE_TRACE_DRAIN_REQUEST")
                requested=diagnostic_flag(d,"requested")
                require(requested is not None,"INVALID_TRACE_DRAIN_REQUEST")
                if requested:
                    require(set(d)=={"requested","writer_failed_before"},"INVALID_TRACE_DRAIN_FIELDS")
                    failed=diagnostic_flag(d,"writer_failed_before")
                    require(failed is not None,"INVALID_TRACE_DRAIN_REQUEST")
                    self.trace.update(requested=True,writerFailedBefore=failed)
                else:
                    require(set(d)=={"requested","reason"} and get(d,"reason")=="no_live_writer",
                            "INVALID_TRACE_DRAIN_FIELDS")
                    self.trace["requested"]=False
            else:
                require(set(d)=={"completed_task","elapsed_ms","trace_validity"} and self.trace.get("requested") is True
                        and "completion" not in self.trace and "error" not in self.trace,
                        "INVALID_OR_DUPLICATE_TRACE_DRAIN_COMPLETION")
                require(get(d,"completed_task") in ("RanToCompletion","Faulted","Canceled")
                        and get(d,"trace_validity")=="UNKNOWN","INVALID_TRACE_DRAIN_COMPLETION")
                self.trace["completion"]={"taskStatus":get(d,"completed_task"),"elapsedMs":ms(d,"elapsed_ms")}
        except InvalidTrace as error:
            issues[str(error)]+=1

    def report(self,tabs,campaign,identity_matched):
        # Receipt sessions are a negative cross-check, not an authentication
        # of these optional diagnostic markers or a timestamp correlation.
        sessions={b.get("session") for d in tabs.values() for b in d["bindings"].values()}
        identity_ok=bool(identity_matched and campaign and GUID_N.fullmatch(campaign.get("session",""))
                         and int(campaign["session"],16)>0 and (not sessions or sessions=={campaign["session"]}))
        binding_issue=None if identity_ok else ("DIAGNOSTIC_SESSION_MISMATCH" if sessions and campaign
                      and sessions!={campaign.get("session")} else "DIAGNOSTIC_IDENTITY_UNPROVED")
        reports={}
        complete=identity_ok and self.seen>0 and not self.issues
        for tab in TABS:
            d=tabs.get(tab,{"input":{}})
            expected={i for i,r in d["input"].items() if truth(r,"attempted")}
            observed=self.editor[tab]
            valid={i:v for i,v in observed.items() if i in expected and i not in self.editor_invalid[tab]}
            missing=expected-self.editor_seen[tab]
            issues=self.editor_issues[tab].copy()
            if missing:issues["EDITOR_EVIDENCE_MISSING"]+=len(missing)
            if not expected:issues["NO_ATTEMPT_EVIDENCE"]+=1
            flag_counts={k:{"true":sum(v[0][k] is True for v in valid.values()),
                            "false":sum(v[0][k] is False for v in valid.values()),
                            "unknown":sum(v[0][k] is None for v in valid.values())} for k in EDITOR_FLAGS}
            pending=[v[2] for v in valid.values() if v[2] is not None]
            ok=identity_ok and bool(expected) and set(valid)==expected and not issues
            complete &= ok
            reports[tab]={"status":"OBSERVED_ONLY" if ok else "UNKNOWN","expectedAttemptSlots":len(expected),
                          "markerSlots":len(self.editor_seen[tab]),"matchedSlots":len(valid),
                          "missingSlots":len(missing),"invalidSlots":len(self.editor_invalid[tab]),
                          "beginningSeenSlots":sum(v[1]>0 for v in valid.values()),
                          "beginningEventCount":sum(v[1] for v in valid.values()),
                          "flagCounts":flag_counts,
                          "queuePending":{"known":len(pending),"unknown":len(valid)-len(pending),
                                          "max":max(pending,default=None)},
                          "issues":dict(issues)}
        shutdown=dict(self.shutdown)
        shutdown_ok=identity_ok and set(shutdown)==set(CLOSE_STAGES) and all(v is not None for v in shutdown.values()) and not self.shutdown_issues
        trace=self.trace.copy()
        requested=trace.get("requested")
        # A completed worker can still have an internally failed/empty trace.
        # It never establishes validity; report status of the task only.
        trace_ok=identity_ok and requested is True and "completion" in trace and not self.trace_issues
        return {"status":"OBSERVED_ONLY" if complete and shutdown_ok and trace_ok else "UNKNOWN",
                "identityBinding":"REVIEWED_LOG_ASSERTION_ONLY" if identity_ok else "UNKNOWN",
                "identityIssue":binding_issue,"markerCount":self.seen,"issues":dict(self.issues),
                "tabs":reports,"shutdown":{"status":"OBSERVED_ONLY" if shutdown_ok else "UNKNOWN",
                    "observedStages":[s for s in CLOSE_STAGES if s in shutdown],
                    "missingStages":[s for s in CLOSE_STAGES if s not in shutdown],
                    "snapshots":{s:shutdown[s] for s in CLOSE_STAGES[:2] if s in shutdown and shutdown[s] is not None},
                    "issues":dict(self.shutdown_issues)},
                "traceDrain":{"status":"OBSERVED_ONLY" if trace_ok else "UNKNOWN","requested":requested,
                    "writerFailedBefore":trace.get("writerFailedBefore"),"completion":trace.get("completion"),
                    "traceValidity":"UNKNOWN","issues":dict(self.trace_issues)},
                "acceptanceCredit":False,"timingComparison":"DIAGNOSTIC_ONLY"}


def parse_log(path, chaos_mode=False):
    sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "output"))
    from compact_output import _encoding, _physical_lines
    initial = shape(path)
    scope, finish = None, None
    tabs, current = {}, None
    timeout = False
    last_stage = -1
    order=None; totals=[]; campaign=None
    diagnostics=PhysicalDiagnosticEvidence() if chaos_mode else None
    with path.open("rb") as raw:
        digest = hashlib.file_digest(raw,"sha256").hexdigest()
        raw.seek(0)
        encoding = _encoding(raw)
        stream = io.TextIOWrapper(raw,encoding=encoding,errors="strict",newline=None)
        try:
            for n,(line,damaged) in enumerate(_physical_lines(stream),1):
                require(n<=MAX_ROWS,"PHYSICAL_LOG_ROW_LIMIT")
                require(line is not None and not damaged and line.endswith("\n"),"TRUNCATED_OR_OVERSIZED_PHYSICAL_LINE")
                name,_,rest=line.rstrip("\r\n").partition(" ")
                # Optional evidence has its own validator, including the
                # shutdown/trace markers emitted after CHAOS_FINISH.
                if diagnostics is not None and name in DIAGNOSTIC_MARKERS:
                    diagnostics.observe(name,rest,current,last_stage,tabs,scope,finish)
                    continue
                if name not in MARKERS and not (chaos_mode and name in CHAOS_MARKERS):
                    continue
                if diagnostics is not None and diagnostics.shutdown:
                    diagnostics.issues["CAMPAIGN_MARKER_AFTER_CLOSE_BEGIN"]+=1
                require(finish is None,"MARKER_AFTER_STRICT_FINISH")
                if name=="FORGE_PHYSICAL_CAMPAIGN_IDENTITY":
                    require(chaos_mode and campaign is None and scope is None and not tabs,
                            "DUPLICATE_OR_LATE_CAMPAIGN_IDENTITY")
                    campaign=fields(rest)
                    require(set(campaign)=={"database_guid","document","pid","trace_sha","session","seed"},
                            "INVALID_CAMPAIGN_IDENTITY_FIELDS")
                    continue
                if name in ("PHYSICAL_STRICT_SCOPE","CHAOS_CAMPAIGN"):
                    require((name=="CHAOS_CAMPAIGN")==chaos_mode,"PHYSICAL_MODE_MISMATCH")
                    require(scope is None and not tabs,"DUPLICATE_OR_LATE_STRICT_SCOPE")
                    scope=fields(rest)
                    continue
                if name in ("PHYSICAL_STRICT_FINISH","CHAOS_FINISH"):
                    require((name=="CHAOS_FINISH")==chaos_mode,"PHYSICAL_MODE_MISMATCH")
                    require(scope is not None,"STRICT_SCOPE_REQUIRED")
                    finish=fields(rest)
                    continue
                if chaos_mode and name=="CHAOS_ORDER":
                    require(scope is not None and order is None and not tabs,"DUPLICATE_OR_LATE_CHAOS_ORDER")
                    order=rest.split("|")
                    require(len(order)==3 and set(order)==set(TABS),"INVALID_CHAOS_ORDER")
                    continue
                if chaos_mode and name=="CHAOS_TOTALS":
                    require(current is not None and current not in {x[0] for x in totals},"DUPLICATE_OR_UNBOUND_TOTALS_VISIT")
                    totals.append((current,fields(rest)))
                    continue
                if name=="PHYSICAL_TIMEOUT":
                    # Failure text may contain arbitrary text. No raw fields retained.
                    timeout=True
                    continue
                # A non-strict log still contains PHYSICAL_INPUT; do not infer
                # the strict scenario without PHYSICAL_STRICT_SCOPE.
                require(scope is not None,"STRICT_SCOPE_REQUIRED")
                tab,_,body=rest.partition(" ")
                require(tab in TABS,"UNSUPPORTED_PHYSICAL_TAB")
                if name=="PHYSICAL_TAB":
                    require(tab not in tabs,"DUPLICATE_PHYSICAL_TAB")
                    require(current is None or last_stage>= (5 if chaos_mode else 7),"INCOMPLETE_OR_INTERLEAVED_PHYSICAL_TAB")
                    if chaos_mode:
                        require(order is not None and tab==order[len(tabs)],"CHAOS_TAB_ORDER_MISMATCH")
                    current=tab
                    last_stage=0
                    tabs[tab]={"tab":fields(body),"input":{},"sql":{},"bindings":{},"receiptSlots":{}}
                    continue
                require(tab==current,"INTERLEAVED_PHYSICAL_TAB")
                if name=="CHAOS_PLAN":
                    require(chaos_mode and last_stage==0 and "chaosPlan" not in tabs[tab],"DUPLICATE_OR_LATE_CHAOS_PLAN")
                    plan={}
                    for item in body.split("|"):
                        parts=item.split(":")
                        require(len(parts)==3 and NAME.fullmatch(parts[2]),"INVALID_CHAOS_PLAN")
                        i, row=number(parts[0],1),number(parts[1])
                        require(i<=39 and i not in plan,"DUPLICATE_OR_OUT_OF_RANGE_INPUT")
                        plan[i]=(row,parts[2])
                    tabs[tab]["chaosPlan"]=plan
                    continue
                stage={"PHYSICAL_PLAN":1,"PHYSICAL_INPUT":2,"PHYSICAL_SETTLE":3,
                       "PHYSICAL_SQL":4,"CHAOS_RECEIPTS":4,"CHAOS_TERMINAL":4,
                       "CHAOS_RECEIPT_BINDING":4,"CHAOS_RECEIPT":4,
                       "PHYSICAL_RESULT":5,"PHYSICAL_STRICT_LATENCY":6,"PHYSICAL_STRICT_COVERAGE":7}[name]
                # Strict latency can follow an early failed settle; report
                # absence, not inferred measurements, for the missing stages.
                require(stage>=last_stage,"OUT_OF_ORDER_PHYSICAL_MARKER")
                last_stage=stage
                key={"PHYSICAL_PLAN":"plan","PHYSICAL_INPUT":"input","PHYSICAL_SETTLE":"settle",
                     "PHYSICAL_SQL":"sql","PHYSICAL_STRICT_LATENCY":"latency",
                     "PHYSICAL_STRICT_COVERAGE":"coverage","CHAOS_RECEIPTS":"receipts",
                     "CHAOS_TERMINAL":"chaosTerminal","PHYSICAL_RESULT":"result",
                     "CHAOS_RECEIPT_BINDING":"bindings","CHAOS_RECEIPT":"receiptSlots"}[name]
                if key=="input":
                    body=body.split(" reason=",1)[0]  # redact free text even if it looks like fields
                d=fields(body)
                if key in ("input","sql","bindings","receiptSlots"):
                    idx=count(d,"index",1)
                    require(idx<=39 and idx not in tabs[tab][key],"DUPLICATE_OR_OUT_OF_RANGE_INPUT")
                    tabs[tab][key][idx]=d
                else:
                    require(key not in tabs[tab],"DUPLICATE_PHYSICAL_MARKER")
                    tabs[tab][key]=d
        finally:
            stream.detach()
        raw.seek(0)
        require(hashlib.file_digest(raw,"sha256").hexdigest()==digest,"PHYSICAL_LOG_CHANGED")
    require(shape(path)==initial,"PHYSICAL_LOG_CHANGED")
    return scope, tabs, finish, timeout, digest, totals, campaign, diagnostics


def tab_report(tab,d,document,chaos_mode=False):
    issues=Counter()
    failure=False
    def issue(condition, code, *, failed=False):
        nonlocal failure
        if not condition:
            issues[code]+=1
            failure |= failed
    issue(count(d["tab"],"document",1)==document,"DOCUMENT_MISMATCH")
    ms(d["tab"],"ready_ms"); count(d["tab"],"rows")
    p=d.get("plan")
    if p is None:
        return {"issues":{"PLAN_MISSING":1},"observedScopedResult":"UNKNOWN"}
    columns=labels(p,"columns")
    expected=BASE_FIELDS.copy()
    note=NOTES.get(tab)
    if note in columns:
        expected[note]=3
    total=sum(expected.values())
    planned_next=total-1
    issue(count(p,"numeric")==30 and count(p,"text")==total-30,"PLAN_QUOTA_MISMATCH")
    issue(not any(truth(p,k) for k in ("financial_roots","same_root","repeat_field")),"UNSUPPORTED_PLAN_VARIANT")
    issue(count(p,"unique_roots")==total and count(p,"actual_candidates")>=total,"PLAN_ROOT_COUNT_MISMATCH")
    rows=d["input"]; sql=d["sql"]
    keys=set(range(1,total+1))
    issue(set(rows)==keys,"INPUT_INDEX_SET_MISMATCH")
    committed_keys={i for i,r in rows.items() if truth(r,"committed")}
    issue(set(sql)==(committed_keys if chaos_mode else keys),"SQL_INDEX_SET_MISMATCH")
    if chaos_mode:
        issue(set(d.get("chaosPlan",{}))==keys,"CHAOS_PLAN_INDEX_SET_MISMATCH")
    roots=set(); observed_fields=Counter(); enter=[]; next_times=[]; raw_candidates=[]
    source_attempts=0; source_next=[]; source_text_next=source_scroll_next=0
    explicit_count=sum("previous_enter_index" in r for r in rows.values())
    explicit_complete=bool(rows) and explicit_count==len(rows)
    if not explicit_complete:
        issue(False,"PREVIOUS_ENTER_INDEX_EVIDENCE_MISSING")
    complete=0; ready=committed=attempted=immediate=verified=0
    prev_ready=False; prev_enter=None
    for i in sorted(rows):
        r=rows[i]
        row=count(r,"row")
        field=get(r,"field")
        numeric=truth(r,"numeric")
        if chaos_mode:
            issue(d.get("chaosPlan",{}).get(i)==(row,field),"CHAOS_PLAN_INPUT_MISMATCH")
        issue(row>0 and row not in roots,"NON_UNIQUE_OR_MISSING_ROOT")
        roots.add(row); observed_fields[field]+=1
        issue(field in expected and numeric==(field in ("qty","price","purchase_price")),"UNEXPECTED_FIELD_TYPE")
        a=truth(r,"attempted"); b=truth(r,"editor_ready"); c=truth(r,"committed"); e=truth(r,"immediate")
        ca=truth(r,"commit_attempted")
        event_count=count(r,"commit_events")
        ready+=b; committed+=c; attempted+=a; immediate+=e
        issue(not c or (ca and event_count==1 and a and b),"COMMIT_EVENT_CONTRADICTION")
        v=False
        if i in sql:
            x=sql[i]
            exact=count(x,"row")==row and get(x,"field")==field and count(x,"terminal_input_index",1)==i
            issue(exact,"SQL_TERMINAL_BINDING_MISMATCH")
            v=exact and truth(x,"verified")
        verified+=v
        good=a and b and ca and c and e and event_count==1 and v
        complete+=good
        issue(good,"INPUT_OR_NATIVE_VERIFICATION_FAILED",failed=True)
        et=ms(r,"enter_ms",allow_nan=True); nt=ms(r,"next_ms",allow_nan=True)
        scroll=ms(r,"scroll_ms",allow_nan=True)
        previous=r.get("previous_enter_index","UNKNOWN")
        previous=None if previous=="UNKNOWN" else number(previous,1)
        issue(previous is None or previous<i,"INVALID_PREVIOUS_ENTER_INDEX")
        if ca and et is not None:
            enter.append(et)
        else:
            issue(False,"ENTER_SAMPLE_MISSING")
        if i==1:
            issue(nt is None and previous is None,"FIRST_NEXT_NOT_ABSENT")
        else:
            # Old logs omit PreviousEnterIndex. Preserve candidates separately
            # without promoting them to proven adjacency. New logs carry the
            # exact source endpoint: never infer it from input order or UTC.
            # Match C# StrictResult exactly: an attempted transition can have
            # finite NextMs before Ready is known. A rejected preceding Enter
            # may also be the actual previous Enter; that is source telemetry,
            # not a successful independent-edit transition.
            if previous==i-1 and nt is not None:
                source_attempts+=1
                if b:
                    source_next.append(nt)
                    source_text_next+=not numeric
                    source_scroll_next+=scroll is not None and scroll>0
            prev=rows.get(i-1)
            if prev is not None and prev_ready and b and nt is not None:
                issue(prev_enter is not None and nt>=prev_enter,"NEXT_BEFORE_PRIOR_ENTER_RETURN")
                raw_candidates.append(nt)
                if previous==i-1:
                    next_times.append(nt)
                else:
                    issue(False,"ADJACENT_PREVIOUS_ENTER_INDEX_UNPROVED")
            else:
                issue(False,"ADJACENT_NEXT_SAMPLE_MISSING")
        prev_ready=ca and c and b; prev_enter=et
    issue(observed_fields==expected,"FIELD_QUOTA_MISMATCH")
    settle=d.get("settle")
    if settle is not None:
        ms(settle,"ms")
        issue(count(settle,"committed")==committed,"SETTLE_COUNT_MISMATCH")
        issue(not truth(settle,"unsafe"),"UNSAFE_SETTLE",failed=True)
    else:
        issue(False,"SETTLE_MISSING")
    en=stats(enter); ne=stats(next_times); candidate_stats=stats(raw_candidates); source_stats=stats(source_next)
    issue(len(enter)==total and len(next_times)==planned_next,"LATENCY_SAMPLE_COUNT_MISMATCH")
    if not chaos_mode:
        # A long raw legacy candidate is not an exact adjacent latency claim.
        issue(all(v<=BUDGET for v in enter+next_times),"BUDGET_EXCEEDED",failed=True)
    l=d.get("latency")
    strict_match=None
    if l is None and not chaos_mode:
        issue(False,"STRICT_LATENCY_MISSING")
    elif l is not None and explicit_complete:
        # Atomic source aggregate is authoritative at the 50.0 rounding
        # boundary: displayed values are one-decimal measurements.
        strict_match=(count(l,"planned")==total and count(l,"complete")==complete
            and count(l,"blocked")==len(rows)-ready and count(l,"not_attempted")==len(rows)-attempted
            and count(l,"not_committed")==len(rows)-committed and count(l,"not_immediate")==len(rows)-immediate
            and count(l,"not_verified")==len(rows)-verified
            and ratio(l,"enter_n",total)==len(enter) and count(l,"missing_enter")==total-len(enter)
            and ratio(l,"next_n",planned_next)==source_stats["n"]
            and count(l,"next_attempt_n")==source_attempts
            and count(l,"next_failed_attempt_n")==source_attempts-source_stats["n"]
            and count(l,"missing_next")==planned_next-source_stats["n"]
            and count(l,"text_next_n")==source_text_next and count(l,"scroll_next_n")==source_scroll_next
            and truth(l,"includes_text_scroll") and ms(l,"budget_ms")==BUDGET
            and ms(l,"enter_p95_ms",True)==en["p95_ms"] and ms(l,"enter_max_ms",True)==en["max_ms"]
            and ms(l,"next_p95_ms",True)==source_stats["p95_ms"] and ms(l,"next_max_ms",True)==source_stats["max_ms"])
        # A matched strict aggregate can describe a failing/partial run. It is
        # not evidence that every planned transition succeeded.
        if not chaos_mode:
            issue(strict_match,"STRICT_LATENCY_COUNTER_OR_STATS_MISMATCH")
            issue(truth(l,"settled") and truth(l,"pass"),"STRICT_LATENCY_FAILED",failed=True)
    elif l is not None and not chaos_mode:
        # Exact source counters cannot be independently recomputed from
        # legacy lines without PreviousEnterIndex. Still honor explicit fail.
        issue(truth(l,"settled") and truth(l,"pass"),"STRICT_LATENCY_FAILED",failed=True)
    cv=d.get("coverage")
    if cv is None and not chaos_mode:
        issue(False,"STRICT_COVERAGE_MISSING")
    elif cv is not None and not chaos_mode:
        issue(labels(cv,"planned_fields")==set(expected) and labels(cv,"verified_fields")==set(expected),
              "STRICT_COVERAGE_FIELD_MISMATCH")
        issue(get(cv,"scope")=="visible_single_root_cells" and truth(cv,"conditional_non_root_unverified"),
              "UNSUPPORTED_COVERAGE_SCOPE")
        issue(truth(cv,"visible_complete") and get(cv,"uncovered_visible")=="-",
              "VISIBLE_COVERAGE_FAILED",failed=True)
        # Hidden candidate names may be private. Do not copy them.
        get(cv,"hidden_candidates_unverified")
    if chaos_mode:
        result=d.get("result")
        receipts=d.get("receipts")
        terminal=d.get("chaosTerminal")
        if result is None or receipts is None or terminal is None:
            issue(False,"CHAOS_TERMINAL_EVIDENCE_MISSING")
        else:
            issue(count(result,"planned")==total and count(result,"attempted")==attempted
                  and count(result,"editor_ready")==ready and count(result,"committed")==committed
                  and count(result,"verified")==verified and not truth(result,"financial_roots"),
                  "CHAOS_RESULT_COUNT_MISMATCH")
            issue(truth(result,"pass") and truth(result,"settled"),"CHAOS_RESULT_FAILED",failed=True)
            issue(count(receipts,"committed")==committed and count(receipts,"journal_delta")==committed
                  and count(receipts,"matched")==committed and truth(receipts,"exact"),"CHAOS_RECEIPTS_FAILED",failed=True)
            issue(count(terminal,"admitted")==committed and count(terminal,"verified")==verified
                  and truth(terminal,"denied_field_unchanged") and truth(terminal,"receipt_delta_exact"),
                  "CHAOS_TERMINAL_FAILED",failed=True)
    return {"observedScopedResult":"FAIL" if failure else "UNKNOWN" if issues else "PASS",
            "expectedInputs":total,"inputRows":len(rows),"nativeReadbackRows":len(sql),
            "completeInputs":complete,"plannedNextSamples":planned_next,
            "enterLatency":en,"adjacentNextEditorLatency":dict(ne,status=(
                "OBSERVED_ONLY" if explicit_complete and len(next_times)==planned_next else "UNKNOWN"),
                method="EXPLICIT_PREVIOUS_ENTER_INDEX" if explicit_complete else "LEGACY_OR_INCOMPLETE_ENDPOINT_UNKNOWN"),
            "rawNextCandidateLatency":dict(candidate_stats,method="NOT_PROOF_OF_ADJACENCY"),
            "sourceNextAttemptEvidence":{"status":"OBSERVED_ONLY" if explicit_complete else "UNKNOWN",
                "adjacentAttempts":source_attempts,"failedEditorAttempts":source_attempts-source_stats["n"],
                "readyEditorLatency":source_stats,"method":"EXPLICIT_PREVIOUS_ENTER_INDEX_AND_CURRENT_READY",
                "requiresPriorSuccessfulCommit":False},
            "strictAggregateMatches":strict_match,"issues":dict(issues)}


def receipt_bindings(tabs,campaign):
    """Validate marker shape/cross-slot identity only, not native proof or trace SQL counts."""
    ops=set(); sessions=set(); expected=observed=catalog_count=0
    instrumentation=any(d["bindings"] or any("previous_enter_index" in r for r in d["input"].values()) for d in tabs.values())
    exact=True
    for d in tabs.values():
        committed={i for i,r in d["input"].items() if truth(r,"committed")}
        expected+=len(committed)
        observed+=len(d["bindings"])
        if not instrumentation:
            continue
        exact &= set(d["bindings"])==committed and set(d["receiptSlots"])==committed
        for i,b in d["bindings"].items():
            r=d["input"].get(i)
            old=d["receiptSlots"].get(i)
            required={"index","row","field","operation","session","request_sha256","receipt_sha256","generated_sha256","targets"}
            require(set(b) in (required,required|{"catalog_delta"}),
                    "INVALID_RECEIPT_BINDING_FIELDS")
            row=count(b,"row",1); field=get(b,"field")
            require(NAME.fullmatch(field),"INVALID_RECEIPT_BINDING_FIELD")
            op=get(b,"operation"); session=get(b,"session")
            require(GUID_N.fullmatch(op) and int(op,16)>0 and GUID_N.fullmatch(session) and int(session,16)>0,
                    "INVALID_RECEIPT_BINDING_GUID")
            require(op not in ops,"DUPLICATE_RECEIPT_OPERATION")
            ops.add(op); sessions.add(session)
            require(RECEIPT_HASH.fullmatch(get(b,"request_sha256")) and RECEIPT_HASH.fullmatch(get(b,"receipt_sha256")),
                    "INVALID_RECEIPT_BINDING_HASH")
            artifact=get(b,"generated_sha256")
            require(artifact=="NULL" or RECEIPT_HASH.fullmatch(artifact),"INVALID_GENERATED_BINDING_HASH")
            targets=set()
            pieces=get(b,"targets").split(",")
            require(1<=len(pieces)<=256,"RECEIPT_TARGET_LIMIT")
            for piece in pieces:
                parts=piece.split(":")
                require(len(parts)==3 and parts[0] in RECEIPT_TARGET_ENTITY
                        and re.fullmatch(r"[a-z][a-z0-9_]{0,63}",parts[2]),"INVALID_RECEIPT_TARGET")
                target=(parts[0],number(parts[1],1),parts[2])
                require(target not in targets,"DUPLICATE_RECEIPT_TARGET")
                targets.add(target)
            catalog=b.get("catalog_delta","UNKNOWN")
            if catalog!="UNKNOWN":
                deltas=catalog.split(",")
                require(1<=len(deltas)<=256 and artifact!="NULL" and field in ("name","unit"),
                        "INVALID_CATALOG_DELTA_BINDING")
                previous=0
                for delta in deltas:
                    parts=delta.split(":")
                    require(len(parts)==3,"INVALID_CATALOG_DELTA_BINDING")
                    pos=number(parts[0],1)
                    require(pos>previous,"UNSORTED_OR_DUPLICATE_CATALOG_DELTA")
                    previous=pos
                    for catalog_id in parts[1:]:
                        if catalog_id!="NULL":
                            number(catalog_id,1)
                catalog_count+=1
            exact &= ("Position",row,field) in targets and i in committed and r is not None and old is not None
            if r is not None and old is not None:
                exact &= (count(r,"row")==count(old,"row")==row and get(r,"field")==get(old,"field")==field
                          and truth(old,"exact"))
    exact &= expected>0 and observed==expected and len(ops)==expected and len(sessions)==1
    if instrumentation:
        exact &= campaign is not None and sessions=={get(campaign,"session")}
    return {"status":"LOG_BINDINGS_COMPLETE" if instrumentation and exact else "UNKNOWN",
            "bindingInstrumentationPresent":instrumentation,"expectedCommittedSlots":expected,
            "bindingMarkers":observed,"distinctOperations":len(ops),"distinctSessions":len(sessions),
            "catalogDeltaShapeMarkers":catalog_count,
            "nativeReceiptProof":"EXTERNAL_INDEPENDENT_POSTFLIGHT_REQUIRED",
            "traceSqlCorrelation":"UNKNOWN"}


def summarize_physical(log, expected_sha, exit_code=None, proof=None, mode="strict"):
    base={"status":"UNKNOWN","observedScopedResult":"UNKNOWN",
          "identityEvidenceMatched":False,"fullAcceptance":False,
          "traceCorrelation":{"status":"UNKNOWN","reason":"NO_PHYSICAL_MARKER_TO_TRACE_OPERATION_LINK"},
          "paintLatency":{"status":"UNKNOWN","reason":"EDITOR_READY_IS_NOT_PAINT"},
          "peerLatency":{"status":"UNKNOWN","reason":"NO_SHARED_CROSS_SESSION_OPERATION_ID"},
          "sqlRequestsPerOperation":{"status":"UNKNOWN","reason":"NATIVE_READBACK_IS_NOT_SQL_REQUEST_COUNT"}}
    try:
        require(isinstance(expected_sha,str) and SHA.fullmatch(expected_sha),"EXPECTED_SHA_REQUIRED")
        require(mode in ("strict","chaos-27001"),"UNSUPPORTED_PHYSICAL_MODE")
        chaos_mode=mode=="chaos-27001"
        base.update({"mode":mode,"strictRequirementApplied":not chaos_mode})
        path=Path(log).resolve(strict=True)
        scope,tabs,finish,timed_out,digest,totals,campaign,diagnostics=parse_log(path,chaos_mode)
        require(scope is not None,"STRICT_SCOPE_REQUIRED")
        document=count(scope,"document",1)
        if chaos_mode:
            require(count(scope,"seed")==27001 and truth(scope,"no_retry") and truth(scope,"routed")
                    and not truth(scope,"visible_only"),"UNSUPPORTED_CHAOS_SCOPE")
            positions=None  # generic CHAOS_CAMPAIGN does not emit a native count
        else:
            positions=count(scope,"positions")
            require(count(scope,"minimum")==2500 and get(scope,"expected_tabs")=="Estimate|Materials|Summary"
                    and get(scope,"route")=="routed_WPF" and truth(scope,"native_SQL"),"UNSUPPORTED_STRICT_SCOPE")
        reports={tab:tab_report(tab,tabs[tab],document,chaos_mode) for tab in TABS if tab in tabs}
        complete=all(t in reports and reports[t]["observedScopedResult"]=="PASS" for t in TABS)
        if chaos_mode:
            bindings=receipt_bindings(tabs,campaign)
            base["receiptBindingEvidence"]=bindings
            if bindings["bindingInstrumentationPresent"]:
                complete &= bindings["status"]=="LOG_BINDINGS_COMPLETE"
        failure=timed_out or (positions is not None and positions<2500) or (exit_code is not None and exit_code!=0) or any(
            x["observedScopedResult"]=="FAIL" for x in reports.values())
        terminal=False
        if finish is not None:
            if chaos_mode:
                terminal=(count(finish,"seed")==27001 and ratio(finish,"edit_tabs",3)==3
                          and count(finish,"totals_read_only_visits")==len(totals)==3 and truth(finish,"pass")
                          and get(finish,"scope")=="planned_visible_root_fields" and truth(finish,"totals_input_not_covered")
                          and truth(finish,"no_replay") and all(truth(t,"ready") and truth(t,"read_only_visit")
                          and truth(t,"display_exact") and truth(t,"same_checkpoint") and truth(t,"no_own_write") for _,t in totals))
            else:
                terminal=truth(finish,"all_tabs_reported") and truth(finish,"scoped_pass") and not truth(finish,"full_acceptance")
            failure |= not terminal
        # A non-zero exit/explicit failure is reportable as observed evidence;
        # success needs exact 3 tabs, every row+SQL readback and terminal exit.
        observed="FAIL" if failure else "PASS" if complete and terminal and exit_code==0 else "UNKNOWN"
        base.update({"observedScopedResult":observed,"nativePositionCount":positions,
                     "tabs":reports,"expectedInputs":sum(x.get("expectedInputs",0) for x in reports.values()),
                     "completeInputs":sum(x.get("completeInputs",0) for x in reports.values()),
                     "plannedNextSamples":sum(x.get("plannedNextSamples",0) for x in reports.values()),
                     "observedAdjacentNextSamples":sum(x.get("adjacentNextEditorLatency",{}).get("n",0) for x in reports.values()),
                     "terminalMarkerMatched":terminal})
        matched, why=identity_evidence(proof,path,digest,document,expected_sha,exit_code,campaign,
                                       chaos_mode and bindings["bindingInstrumentationPresent"])
        if diagnostics is not None:
            base["diagnosticEvidence"]=diagnostics.report(tabs,campaign,matched)
        base.update({"identityEvidenceMatched":matched,"identityEvidenceReason":why,
                     "status":"FAIL" if matched and observed=="FAIL" else "OBSERVED_ONLY" if matched and observed=="PASS" else "UNKNOWN",
                     "scope":("Generic chaos diagnostic only; no strict 2500-row/50ms credit; supplied identity assertion is not independently authenticated."
                              if chaos_mode else "Strict routed WPF log only; supplied identity assertion is not independently authenticated; no full acceptance.")})
    except InvalidTrace as exc:
        base["reason"]=str(exc)
    except (OSError,ValueError,TypeError,UnicodeError,OverflowError):
        base["reason"]="UNREADABLE_OR_INVALID_PHYSICAL_EVIDENCE"
    return base
