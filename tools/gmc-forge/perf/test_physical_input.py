"""Synthetic marker fixtures only: no WPF, SQL, external run or acceptance."""
import hashlib
import json
import re
from pathlib import Path
import tempfile
import unittest
from contextlib import redirect_stdout
from io import StringIO

from physical_input import TABS, summarize_physical
from trace_report import main

SHA="a"*40
GUID="11111111-2222-3333-4444-555555555555"


def fixture(notes=False, strict_pass=True, finish_pass=True):
    lines=["PHYSICAL_STRICT_SCOPE document=13 positions=2500 minimum=2500 expected_tabs=Estimate|Materials|Summary route=routed_WPF native_SQL=true"]
    for tab in TABS:
        fields=[]
        note={"Estimate":"note","Materials":"cost_note"}.get(tab) if notes else None
        for i in range(30):
            fields.append(("qty","price","purchase_price")[i%3])
            if (i+1)%5==0:
                fields.append("name" if (i//5)%2==0 else "unit")
            if note and i%10==4:
                fields.append(note)
        total=len(fields); n=total-1
        names="|".join(sorted(set(fields)))
        lines.extend([f"PHYSICAL_TAB {tab} document=13 ready_ms=10,0 rows=2500 utc=2026-12-30T00:00:00Z",
            f"PHYSICAL_PLAN {tab} numeric=30 text={total-30} financial_roots=False same_root=False repeat_field=False unique_roots={total} actual_candidates=100 existing_null_fact_preferred=0 columns={names}"])
        for i,f in enumerate(fields,1):
            numeric=f in ("qty","price","purchase_price")
            nextms="NaN" if i==1 else "12,0"
            lines.append(f"PHYSICAL_INPUT {tab} index={i} row={1000+i} field={f} numeric={numeric} clicked=True click_clean=True initially_visible=True visible_at_input=True attempted=True editor_ready=True commit_attempted=True commit_events=1 committed=True immediate=True queue_ms=0,0 scroll_ms=0,0 click_ms=1,0 first_symbol_ms=1,0 input_ms=1,0 visible_response_ms=1,0 next_ms={nextms} enter_ms=2,0 previous_enter_index={i-1 if i>1 else 'UNKNOWN'} attempt_utc=2026-12-30T00:00:00Z commit_utc=2026-12-30T00:00:00Z reason=PRIVATE_SECRET reason_code=PRIVATE_123")
        lines.append(f"PHYSICAL_SETTLE {tab} ms=1,0 committed={total} unsafe=False utc=2026-12-30T00:00:00Z")
        for i,f in enumerate(fields,1):
            lines.append(f"PHYSICAL_SQL {tab} index={i} row={1000+i} field={f} verified=True terminal_input_index={i}")
        lines.extend([f"PHYSICAL_STRICT_LATENCY {tab} pass={strict_pass} settled=True planned={total} complete={total} blocked=0 not_attempted=0 not_committed=0 not_immediate=0 not_verified=0 enter_n={total}/{total} missing_enter=0 enter_p95_ms=2.0 enter_max_ms=2.0 next_n={n}/{n} next_attempt_n={n} next_failed_attempt_n=0 missing_next=0 next_p95_ms=12.0 next_max_ms=12.0 text_next_n={total-30} scroll_next_n=0 includes_text_scroll=true budget_ms=50",
            f"PHYSICAL_STRICT_COVERAGE {tab} visible_complete=True planned_fields={names} verified_fields={names} uncovered_visible=- hidden_candidates_unverified=PRIVATE HIDDEN scope=visible_single_root_cells conditional_non_root_unverified=true"])
    lines.append(f"PHYSICAL_STRICT_FINISH all_tabs_reported=true scoped_pass={str(finish_pass).lower()} full_acceptance=false")
    return "\n".join(lines)+"\n"


def chaos_fixture():
    original=fixture(notes=True,strict_pass=False).splitlines()
    session="f"*32
    lines=[f"FORGE_PHYSICAL_CAMPAIGN_IDENTITY database_guid={GUID.replace('-','')} document=13 pid=42 trace_sha={SHA} session={session} seed=27001",
           "CHAOS_CAMPAIGN seed=27001 document=13 no_retry=True routed=True visible_only=False",
           "CHAOS_ORDER Estimate|Materials|Summary"]
    op=0
    for tab in TABS:
        rows=[l for l in original if l.startswith(f"PHYSICAL_INPUT {tab} ")]
        targets=["%s:%s:%s"%tuple(x.split("=",1)[1] for x in l.split()[2:5]) for l in rows]
        n=len(rows)
        lines.extend([next(l for l in original if l.startswith(f"PHYSICAL_TAB {tab} ")),
                      f"CHAOS_PLAN {tab} "+"|".join(targets)])
        lines.extend(l for l in original if any(l.startswith(f"{name} {tab} ") for name in
                     ("PHYSICAL_PLAN","PHYSICAL_INPUT","PHYSICAL_SETTLE","PHYSICAL_SQL")))
        for target in targets:
            i,row,field=target.split(":")
            op+=1
            lines.append(f"CHAOS_RECEIPT_BINDING {tab} index={i} row={row} field={field} operation={op:032x} session={session} request_sha256={'A'*64} receipt_sha256={'B'*64} generated_sha256=NULL targets=Position:{row}:{field}")
            lines.append(f"CHAOS_RECEIPT {tab} index={i} row={row} field={field} exact=True")
        lines.extend([f"CHAOS_RECEIPTS {tab} committed={n} journal_delta={n} matched={n} exact=True",
                      f"CHAOS_TERMINAL {tab} admitted={n} verified={n} denied_field_unchanged=True receipt_delta_exact=True",
                      f"PHYSICAL_RESULT {tab} pass=True settled=True financial_roots=False planned={n} attempted={n} editor_ready={n} committed={n} verified={n}"])
        lines.extend(l for l in original if any(l.startswith(f"{name} {tab} ") for name in
                     ("PHYSICAL_STRICT_LATENCY","PHYSICAL_STRICT_COVERAGE")))
        lines.append("CHAOS_TOTALS ready=True ms=1.0 lines=10 display_exact=True same_checkpoint=True no_own_write=True read_only_visit=True")
    lines.append("CHAOS_FINISH seed=27001 edit_tabs=3/3 totals_read_only_visits=3 pass=True scope=planned_visible_root_fields totals_input_not_covered=True no_replay=True")
    return "\n".join(lines)+"\n"


def diagnostic_fixture():
    # Synthetic shape copied from reviewed test-only C# marker; no live claim.
    lines=[]
    for line in chaos_fixture().splitlines():
        lines.append(line)
        if not line.startswith("PHYSICAL_INPUT "):
            continue
        _,tab,idx,row,field,*_=line.split()
        lines.append(f"PHYSICAL_EDITOR_EVIDENCE {tab} {idx} {row} {field} pre_clean_click=true "
            "first_handled=true beginning_count=1 beginning_canceled=false same_current=true same_source=true "
            "grid_focus=true cell_focus=true cell_editing=true grid_enabled=true grid_readonly=false "
            "cell_enabled=true cell_readonly=false column_readonly=false editor_present=true editor_visible=true "
            "editor_enabled=true editor_focus=true editor_readonly=false editor_first_matches=true waiting_draft=false "
            "scoped_pending=true awaiting_readback=false refreshing=false input_readback=true burst_present=true "
            "addressed_lane=true financial_root_basis=false queue_pending=1 queue_blocked=false queue_failed=false "
            "recovery=false materials_editor=false summary_editor=false addressed_materials=false addressed_summary=false")
    snapshot=(" recovery=false close_barrier=false scoped_pending=false awaiting_readback=false queue_pending=0 "
              "queue_blocked=false unresolved=false save_error=false conflict=false")
    lines.extend(["FORGE_PHYSICAL_SHUTDOWN phase=close_begin"+snapshot+
                  " windows=1 visible_windows=1 active_windows=0 window_types=PRIVATEWindow",
                  "FORGE_PHYSICAL_TRACE_DRAIN requested=true writer_failed_before=false",
                  "FORGE_PHYSICAL_SHUTDOWN phase=close_returned"+snapshot+
                  " windows=0 visible_windows=0 active_windows=0 window_types=",
                  "FORGE_PHYSICAL_SHUTDOWN phase=shutdown_begin",
                  "FORGE_PHYSICAL_SHUTDOWN phase=shutdown_returned",
                  "FORGE_PHYSICAL_TRACE_DRAIN completed_task=RanToCompletion elapsed_ms=2.500 trace_validity=UNKNOWN"])
    return "\n".join(lines)+"\n"


class PhysicalTests(unittest.TestCase):
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root=Path(self.temp.name)
        self.log=self.root/"private-run.log"
        self.proof=self.root/"evidence.json"

    def write(self, text, *, exit_code=0, proof=True, mode="strict", **overrides):
        self.log.write_text(text,encoding="utf-8")
        data={"schema":"gmc-physical-input-evidence-v1","evidenceKind":"reviewed-run-manifest",
              "sourceCommit":SHA,"fixtureGuid":GUID,"documentId":13,"processId":42,
              "appHostSha256":"b"*64,"assemblySha256":"c"*64,
              "logSha256":hashlib.sha256(self.log.read_bytes()).hexdigest(),"exitCode":exit_code}
        data.update(overrides)
        self.proof.write_text(json.dumps(data),encoding="utf-8")
        return summarize_physical(self.log,SHA,exit_code,self.proof if proof else None,mode)

    def test_exact_three_tabs_and_identity_assertion(self):
        r=self.write(fixture())
        self.assertEqual(r["status"],"OBSERVED_ONLY",r)
        self.assertEqual(r["observedScopedResult"],"PASS")
        self.assertTrue(r["identityEvidenceMatched"])
        self.assertFalse(r["fullAcceptance"])
        self.assertEqual((r["expectedInputs"],r["completeInputs"],r["plannedNextSamples"],r["observedAdjacentNextSamples"]),(108,108,105,105))
        self.assertEqual(r["traceCorrelation"]["status"],"UNKNOWN")
        self.assertEqual(r["paintLatency"]["status"],"UNKNOWN")
        self.assertEqual(r["peerLatency"]["status"],"UNKNOWN")
        self.assertEqual(r["sqlRequestsPerOperation"]["status"],"UNKNOWN")
        self.assertNotIn("PRIVATE",json.dumps(r))
        self.assertNotIn(GUID,json.dumps(r))
        self.assertNotIn(str(self.log),json.dumps(r))
        self.assertNotIn("1001",json.dumps(r))

    def test_declared_visible_note_fields_are_additional_not_skipped(self):
        r=self.write(fixture(notes=True))
        self.assertEqual(r["status"],"OBSERVED_ONLY",r)
        self.assertEqual((r["expectedInputs"],r["completeInputs"],r["plannedNextSamples"],r["observedAdjacentNextSamples"]),(114,114,111,111))
        self.assertEqual(r["tabs"]["Summary"]["expectedInputs"],36)

    def test_valid_markers_without_explicit_identity_are_unknown(self):
        r=self.write(fixture(),proof=False)
        self.assertEqual(r["observedScopedResult"],"PASS",r)
        self.assertEqual(r["status"],"UNKNOWN")
        self.assertFalse(r["identityEvidenceMatched"])

    def test_incorrect_proof_sha_doc_pid_guid_fail_closed(self):
        for overrides in ({"sourceCommit":"d"*40},{"documentId":14},{"processId":0},
                          {"fixtureGuid":"00000000-0000-0000-0000-000000000000"},{"logSha256":"d"*64},{"exitCode":17}):
            with self.subTest(overrides=overrides):
                r=self.write(fixture(),**overrides)
                self.assertEqual(r["status"],"UNKNOWN")
                self.assertFalse(r["identityEvidenceMatched"])

    def test_duplicate_input_and_truncated_final_line_unknown(self):
        text=fixture()
        line=next(l for l in text.splitlines() if l.startswith("PHYSICAL_INPUT Estimate index=2 "))
        r=self.write(text.replace(line+"\n",line+"\n"+line+"\n"))
        self.assertEqual(r["status"],"UNKNOWN")
        self.assertEqual(r["reason"],"DUPLICATE_OR_OUT_OF_RANGE_INPUT")
        r=self.write(text[:-1])
        self.assertEqual(r["reason"],"TRUNCATED_OR_OVERSIZED_PHYSICAL_LINE")

    def test_missing_raw_row_no_adjacency_inference(self):
        text="\n".join(l for l in fixture().splitlines() if not l.startswith("PHYSICAL_INPUT Estimate index=2 "))+"\n"
        r=self.write(text)
        self.assertNotEqual(r["status"],"OBSERVED_ONLY")
        self.assertEqual(r["tabs"]["Estimate"]["adjacentNextEditorLatency"]["n"],33)
        self.assertIn("ADJACENT_NEXT_SAMPLE_MISSING",r["tabs"]["Estimate"]["issues"])

    def test_missing_sql_row_and_wrong_terminal_index(self):
        text=fixture()
        for change in (
             "\n".join(l for l in text.splitlines() if not l.startswith("PHYSICAL_SQL Estimate index=2 "))+"\n",
             text.replace("PHYSICAL_SQL Estimate index=2 row=1002 field=price verified=True terminal_input_index=2",
                          "PHYSICAL_SQL Estimate index=2 row=1002 field=price verified=True terminal_input_index=1")):
            r=self.write(change)
            self.assertNotEqual(r["status"],"OBSERVED_ONLY")
            self.assertLess(r["completeInputs"],108)

    def test_one_slow_or_blocked_sample_not_hidden_by_aggregate(self):
        r=self.write(fixture().replace("next_ms=12,0","next_ms=51,0",1))
        self.assertEqual(r["status"],"FAIL",r)
        self.assertIn("BUDGET_EXCEEDED",r["tabs"]["Estimate"]["issues"])
        r=self.write(fixture().replace("editor_ready=True","editor_ready=False",1))
        self.assertEqual(r["status"],"FAIL",r)
        self.assertLess(r["tabs"]["Estimate"]["adjacentNextEditorLatency"]["n"],35)

    def test_strict_false_and_nonzero_exit_remain_failure(self):
        text=fixture(strict_pass=False,finish_pass=False)
        # 50.0 displayed is not enough if exact internal value >50. Source
        # strict false is authoritative at boundary; never round away refusal.
        r=self.write(text)
        self.assertEqual(r["status"],"FAIL")
        r=self.write(fixture(),exit_code=7)
        self.assertEqual(r["observedScopedResult"],"FAIL")
        self.assertEqual(r["status"],"FAIL")

    def test_wrong_document_quota_settle_unsafe_or_scope(self):
        for text in (
            fixture().replace("PHYSICAL_TAB Estimate document=13","PHYSICAL_TAB Estimate document=14",1),
            fixture().replace("PHYSICAL_PLAN Estimate numeric=30","PHYSICAL_PLAN Estimate numeric=29",1),
            fixture().replace("committed=36 unsafe=False","committed=36 unsafe=True",1),
            fixture().replace("positions=2500","positions=2499",1)):
            with self.subTest(text=text[:80]):
                self.assertNotEqual(self.write(text)["status"],"OBSERVED_ONLY")

    def test_incomplete_finish_and_fake_duplicate_tab_unknown(self):
        text=fixture()
        r=self.write(text[:text.index("PHYSICAL_TAB Summary")])
        self.assertEqual(r["status"],"UNKNOWN")
        line=next(l for l in text.splitlines() if l.startswith("PHYSICAL_TAB Estimate "))
        r=self.write(text.replace(line+"\n",line+"\n"+line+"\n"))
        self.assertEqual(r["status"],"UNKNOWN")

    def test_cli_physical_only_separate_from_trace(self):
        self.write(fixture())
        stdout=StringIO()
        with redirect_stdout(stdout):
            rc=main(["--expected-sha",SHA,"--physical-log",str(self.log),"--physical-proof",str(self.proof),"--exit-code","0"])
        r=json.loads(stdout.getvalue())
        self.assertEqual(rc,0,r)
        self.assertEqual(r["traceStatus"],"NOT_REQUESTED")
        self.assertEqual(r["nextIndependentEditorLatency"]["status"],"UNKNOWN")
        self.assertEqual(r["physicalInput"]["observedAdjacentNextSamples"],105)

    def test_generic_chaos_is_diagnostic_and_does_not_apply_strict(self):
        r=self.write(chaos_fixture(),mode="chaos-27001")
        self.assertEqual(r["status"],"OBSERVED_ONLY",r)
        self.assertFalse(r["strictRequirementApplied"])
        self.assertIsNone(r["nativePositionCount"])
        self.assertEqual((r["expectedInputs"],r["completeInputs"],r["observedAdjacentNextSamples"]),(114,114,111))
        self.assertFalse(r["fullAcceptance"])
        # Strict latency marker is intentionally false in a nonstrict run.
        self.assertEqual(r["observedScopedResult"],"PASS")
        self.assertEqual(self.write(chaos_fixture())["status"],"UNKNOWN")

    def test_chaos_exact_plan_and_terminal_required(self):
        for text in (
            chaos_fixture().replace("CHAOS_PLAN Estimate 1:1001:qty","CHAOS_PLAN Estimate 1:9999:qty",1),
            chaos_fixture().replace("receipt_delta_exact=True","receipt_delta_exact=False",1),
            chaos_fixture().replace("totals_read_only_visits=3","totals_read_only_visits=2",1),
            chaos_fixture().replace("seed=27001","seed=27002",1),
        ):
            self.assertNotEqual(self.write(text,mode="chaos-27001")["status"],"OBSERVED_ONLY")

    def test_explicit_previous_index_and_legacy_no_inference(self):
        r=self.write(fixture().replace("previous_enter_index=1 ","previous_enter_index=UNKNOWN ",1))
        self.assertEqual(r["status"],"UNKNOWN")
        self.assertEqual(r["tabs"]["Estimate"]["adjacentNextEditorLatency"]["n"],34)
        legacy=re.sub(r" previous_enter_index=(?:UNKNOWN|\d+)","",fixture())
        r=self.write(legacy)
        self.assertEqual(r["status"],"UNKNOWN")
        self.assertEqual(r["observedAdjacentNextSamples"],0)
        self.assertEqual(r["tabs"]["Estimate"]["rawNextCandidateLatency"]["n"],35)
        self.assertEqual(r["tabs"]["Estimate"]["adjacentNextEditorLatency"]["status"],"UNKNOWN")

    def test_exact_receipt_binding_counts_and_privacy(self):
        r=self.write(chaos_fixture(),mode="chaos-27001")
        b=r["receiptBindingEvidence"]
        self.assertEqual(b["status"],"LOG_BINDINGS_COMPLETE")
        self.assertEqual((b["expectedCommittedSlots"],b["bindingMarkers"],b["distinctOperations"],b["distinctSessions"]),(114,114,114,1))
        self.assertNotIn("Position:",json.dumps(r))
        self.assertNotIn("f"*32,json.dumps(r))
        self.assertNotIn("A"*64,json.dumps(r))
        self.assertEqual(b["nativeReceiptProof"],"EXTERNAL_INDEPENDENT_POSTFLIGHT_REQUIRED")

    def test_binding_missing_duplicate_bad_target_and_campaign_mismatch(self):
        text=chaos_fixture()
        line=next(l for l in text.splitlines() if l.startswith("CHAOS_RECEIPT_BINDING Estimate index=2 "))
        for bad in (text.replace(line+"\n",""),text.replace(line+"\n",line+"\n"+line+"\n"),
                    text.replace("targets=Position:1001:qty","targets=Position:9001:qty",1),
                    text.replace(" pid=42 "," pid=43 ",1),
                    text.replace("operation="+("0"*31)+"2","operation="+("0"*31)+"1",1)):
            self.assertNotEqual(self.write(bad,mode="chaos-27001")["status"],"OBSERVED_ONLY")

    def test_optional_catalog_delta_shape_not_native_proof(self):
        text=chaos_fixture()
        line=next(l for l in text.splitlines() if l.startswith("CHAOS_RECEIPT_BINDING Estimate") and " field=name " in l)
        row=re.search(r" row=(\d+) ",line)[1]
        extended=line.replace("generated_sha256=NULL","generated_sha256="+"C"*64)+f" catalog_delta={row}:NULL:9999"
        r=self.write(text.replace(line,extended),mode="chaos-27001")
        self.assertEqual(r["receiptBindingEvidence"]["catalogDeltaShapeMarkers"],1)
        self.assertNotIn("9999",json.dumps(r))
        bad=extended+f",{row}:NULL:9999"
        self.assertEqual(self.write(text.replace(line,bad),mode="chaos-27001")["status"],"UNKNOWN")

    def test_exact_russian_nan_only_for_optional_duration(self):
        localized=fixture().replace("next_ms=NaN","next_ms=не\u00a0число")
        r=self.write(localized)
        self.assertEqual(r["status"],"OBSERVED_ONLY",r)
        self.assertEqual(r["observedAdjacentNextSamples"],105)
        wrong=localized.replace("ready_ms=10,0","ready_ms=не\u00a0число",1)
        self.assertEqual(self.write(wrong)["reason"],"INVALID_MARKER_DURATION")
        wrong=localized.replace("next_ms=не\u00a0число","next_ms=не число",1)
        self.assertEqual(self.write(wrong)["reason"],"INVALID_MARKER_DURATION")

    def test_failed_editor_attempt_is_not_ready_and_source_aggregate_matches(self):
        text=fixture()
        line=next(l for l in text.splitlines() if l.startswith("PHYSICAL_INPUT Estimate index=2 "))
        blocked=(line.replace("editor_ready=True","editor_ready=False")
                 .replace("commit_attempted=True commit_events=1 committed=True immediate=True",
                          "commit_attempted=False commit_events=0 committed=False immediate=False")
                 .replace("enter_ms=2,0","enter_ms=не\u00a0число"))
        text=text.replace(line,blocked)
        line=next(l for l in text.splitlines() if l.startswith("PHYSICAL_INPUT Estimate index=3 "))
        text=text.replace(line,line.replace("previous_enter_index=2","previous_enter_index=1"))
        sql=next(l for l in text.splitlines() if l.startswith("PHYSICAL_SQL Estimate index=2 "))
        text=text.replace(sql+"\n","").replace("PHYSICAL_SETTLE Estimate ms=1,0 committed=36","PHYSICAL_SETTLE Estimate ms=1,0 committed=35")
        latency=next(l for l in text.splitlines() if l.startswith("PHYSICAL_STRICT_LATENCY Estimate "))
        negative=(latency.replace("pass=True","pass=False").replace("complete=36 blocked=0","complete=35 blocked=1")
                  .replace("not_committed=0 not_immediate=0 not_verified=0","not_committed=1 not_immediate=1 not_verified=1")
                  .replace("enter_n=36/36 missing_enter=0","enter_n=35/36 missing_enter=1")
                  .replace("next_n=35/35 next_attempt_n=35 next_failed_attempt_n=0 missing_next=0",
                           "next_n=33/35 next_attempt_n=34 next_failed_attempt_n=1 missing_next=2"))
        r=self.write(text.replace(latency,negative),exit_code=1)
        t=r["tabs"]["Estimate"]
        self.assertEqual(r["status"],"FAIL",r)
        self.assertTrue(t["strictAggregateMatches"],t)
        self.assertEqual(t["sourceNextAttemptEvidence"]["adjacentAttempts"],34)
        self.assertEqual(t["sourceNextAttemptEvidence"]["failedEditorAttempts"],1)
        self.assertEqual(t["sourceNextAttemptEvidence"]["readyEditorLatency"]["n"],33)
        self.assertEqual(t["adjacentNextEditorLatency"]["n"],33)
        self.assertIn("LATENCY_SAMPLE_COUNT_MISMATCH",t["issues"])

    def test_diagnostic_overlay_exact_observation_and_privacy_no_credit(self):
        r=self.write(diagnostic_fixture(),mode="chaos-27001")
        self.assertEqual(r["status"],"OBSERVED_ONLY",r)
        d=r["diagnosticEvidence"]
        self.assertEqual(d["status"],"OBSERVED_ONLY",d)
        self.assertFalse(d["acceptanceCredit"])
        self.assertEqual(d["timingComparison"],"DIAGNOSTIC_ONLY")
        tab=d["tabs"]["Materials"]
        self.assertEqual((tab["expectedAttemptSlots"],tab["matchedSlots"],tab["beginningSeenSlots"]),(39,39,39))
        self.assertEqual(tab["flagCounts"]["beginning_canceled"],{"true":0,"false":39,"unknown":0})
        self.assertEqual(tab["queuePending"],{"known":39,"unknown":0,"max":1})
        self.assertEqual(d["shutdown"]["status"],"OBSERVED_ONLY")
        self.assertEqual(d["shutdown"]["snapshots"]["close_begin"]["counts"]["windows"],1)
        self.assertEqual(d["traceDrain"]["completion"]["taskStatus"],"RanToCompletion")
        self.assertEqual(d["traceDrain"]["traceValidity"],"UNKNOWN")
        compact=json.dumps(d)
        for private in (GUID,"1001","PRIVATE","f"*32):
            self.assertNotIn(private,compact)

    def test_missing_diagnostic_evidence_does_not_change_base_outcome(self):
        r=self.write(chaos_fixture(),mode="chaos-27001")
        self.assertEqual(r["status"],"OBSERVED_ONLY")
        d=r["diagnosticEvidence"]
        self.assertEqual(d["status"],"UNKNOWN")
        self.assertEqual(d["tabs"]["Materials"]["missingSlots"],39)
        self.assertEqual(d["shutdown"]["missingStages"],["close_begin","close_returned","shutdown_begin","shutdown_returned"])
        self.assertIsNone(d["traceDrain"]["requested"])
        self.assertFalse(d["acceptanceCredit"])

    def test_diagnostic_duplicate_malformed_mismatch_and_error_are_not_accepted(self):
        text=diagnostic_fixture()
        marker=next(l for l in text.splitlines() if l.startswith("PHYSICAL_EDITOR_EVIDENCE Estimate index=2 "))
        for changed,issue in (
            (marker+"\n"+marker,"DUPLICATE_EDITOR_EVIDENCE"),
            (marker.replace(" first_handled=true"," first_handled=maybe"),"INVALID_DIAGNOSTIC_BOOLEAN"),
            (marker.replace(" row=1002 "," row=9999 "),"EDITOR_EVIDENCE_SLOT_MISMATCH"),
            (marker.replace(" editor_first_matches=true"," editor_first_matches=false"),"EDITOR_READINESS_MISMATCH"),
            ("PHYSICAL_EDITOR_EVIDENCE Estimate index=2 observation_error=InvalidOperationException","EDITOR_OBSERVATION_ERROR"),
            (marker.replace(" waiting_draft=false",""),"INVALID_EDITOR_EVIDENCE_FIELDS")):
            with self.subTest(issue=issue):
                r=self.write(text.replace(marker,changed),mode="chaos-27001")
                self.assertEqual(r["status"],"OBSERVED_ONLY",r)
                d=r["diagnosticEvidence"];tab=d["tabs"]["Estimate"]
                self.assertEqual(d["status"],"UNKNOWN",d)
                self.assertEqual(tab["matchedSlots"],38)
                self.assertEqual(tab["invalidSlots"],1)
                self.assertIn(issue,tab["issues"])
                self.assertFalse(d["acceptanceCredit"])

    def test_mixed_session_unknown_and_no_identity_inference(self):
        text=diagnostic_fixture()
        line=next(l for l in text.splitlines() if l.startswith("CHAOS_RECEIPT_BINDING Estimate"))
        r=self.write(text.replace(line,line.replace("session="+"f"*32,"session="+"e"*32)),mode="chaos-27001")
        self.assertNotEqual(r["status"],"OBSERVED_ONLY")
        d=r["diagnosticEvidence"]
        self.assertEqual(d["identityIssue"],"DIAGNOSTIC_SESSION_MISMATCH")
        self.assertEqual(d["tabs"]["Estimate"]["status"],"UNKNOWN")
        self.assertNotIn("e"*32,json.dumps(d))
        r=self.write(text,mode="chaos-27001",proof=False)
        self.assertEqual(r["diagnosticEvidence"]["identityBinding"],"UNKNOWN")

    def test_shutdown_missing_duplicate_malformed_and_trace_task_not_csv(self):
        text=diagnostic_fixture()
        begin=next(l for l in text.splitlines() if l.startswith("FORGE_PHYSICAL_SHUTDOWN phase=close_begin"))
        for bad in (text.replace(begin,begin+"\n"+begin),text.replace(" windows=1 "," windows=UNKNOWN ",1),
                    text.replace("phase=shutdown_begin","phase=shutdown_returned",1)):
            r=self.write(bad,mode="chaos-27001")
            self.assertEqual(r["status"],"OBSERVED_ONLY")
            self.assertEqual(r["diagnosticEvidence"]["shutdown"]["status"],"UNKNOWN")
        r=self.write(text.split("FORGE_PHYSICAL_SHUTDOWN phase=close_returned")[0],mode="chaos-27001")
        self.assertEqual(r["status"],"OBSERVED_ONLY")
        self.assertEqual(r["diagnosticEvidence"]["shutdown"]["missingStages"],["close_returned","shutdown_begin","shutdown_returned"])
        self.assertEqual(r["diagnosticEvidence"]["traceDrain"]["status"],"UNKNOWN")
        r=self.write(text.replace("trace_validity=UNKNOWN","trace_validity=PASS"),mode="chaos-27001")
        self.assertEqual(r["status"],"OBSERVED_ONLY")
        self.assertEqual(r["diagnosticEvidence"]["traceDrain"]["status"],"UNKNOWN")
        self.assertEqual(r["diagnosticEvidence"]["traceDrain"]["traceValidity"],"UNKNOWN")

    def test_diagnostic_waiting_and_canceled_count_not_promoted_to_ready(self):
        text=diagnostic_fixture()
        marker=next(l for l in text.splitlines() if l.startswith("PHYSICAL_EDITOR_EVIDENCE Materials index=2 "))
        input_line=next(l for l in text.splitlines() if l.startswith("PHYSICAL_INPUT Materials index=2 "))
        blocked=marker.replace("beginning_canceled=false","beginning_canceled=true").replace("cell_editing=true","cell_editing=false")
        blocked=blocked.replace("editor_present=true","editor_present=false").replace("waiting_draft=false","waiting_draft=true")
        for field in ("editor_visible","editor_enabled","editor_focus","editor_readonly","editor_first_matches"):
            blocked=re.sub(rf"{field}=(true|false)",f"{field}=UNKNOWN",blocked)
        r=self.write(text.replace(marker,blocked).replace(input_line,input_line.replace("editor_ready=True","editor_ready=False")),
                     mode="chaos-27001",exit_code=1)
        self.assertEqual(r["status"],"FAIL",r)
        tab=r["diagnosticEvidence"]["tabs"]["Materials"]
        self.assertEqual(tab["flagCounts"]["waiting_draft"]["true"],1)
        self.assertEqual(tab["flagCounts"]["beginning_canceled"]["true"],1)
        self.assertEqual(tab["flagCounts"]["editor_present"]["false"],1)
        self.assertFalse(r["diagnosticEvidence"]["acceptanceCredit"])

    def test_source_ready_after_failed_enter_is_not_successful_transition(self):
        text=fixture()
        line=next(l for l in text.splitlines() if l.startswith("PHYSICAL_INPUT Estimate index=2 "))
        text=text.replace(line,line.replace("committed=True immediate=True","committed=False immediate=False"))
        sql=next(l for l in text.splitlines() if l.startswith("PHYSICAL_SQL Estimate index=2 "))
        text=text.replace(sql+"\n","").replace("PHYSICAL_SETTLE Estimate ms=1,0 committed=36","PHYSICAL_SETTLE Estimate ms=1,0 committed=35")
        latency=next(l for l in text.splitlines() if l.startswith("PHYSICAL_STRICT_LATENCY Estimate "))
        negative=(latency.replace("pass=True","pass=False").replace("complete=36","complete=35")
                  .replace("not_committed=0 not_immediate=0 not_verified=0","not_committed=1 not_immediate=1 not_verified=1"))
        r=self.write(text.replace(latency,negative),exit_code=1)
        t=r["tabs"]["Estimate"]
        self.assertEqual(r["status"],"FAIL",r)
        self.assertTrue(t["strictAggregateMatches"],t)
        self.assertEqual(t["sourceNextAttemptEvidence"]["readyEditorLatency"]["n"],35)
        self.assertEqual(t["adjacentNextEditorLatency"]["n"],34)


if __name__=="__main__":
    unittest.main()
