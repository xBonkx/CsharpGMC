# Summary command guards

29.11.2026 — chat-cost-command-2144 (бронь 635d6f67): CTX-008.02 / CTX-027.01 PARTIAL: shared SummaryCommandPolicy; begin/commit same exact displayed row + active document and lock checks, mixed row selection rejected, second writer-gate check; SQL SummaryDocumentWritable under serializable revision lock rejects archive/computed remainder and client-side edits to signed documents, while preserving internal cost edits. Direct work updates limited to top-level estimate rows. Existing money formulas unchanged. Python pinned 90df9b26, smeta/ui/cost_summary_view.py:_save, _markup_all/_markup_menu/_transfer_smr, smeta/summary_excel.py (v1 workbook identity/inputs/preview/apply): supplier edit and full editable Excel import/export not yet implemented in C#, do not claim parity. CTX-027.02 PARTIAL unchanged; existing report export is not round-trip. 25 xUnit cases added, not run; build/Windows/SQL acceptance pending. Other estimate/material/stage mutation guards require separate audit. No working DB, schema or release changes.


## Supplier scope 20261129

29.11.2026 — CTX-008.02 / CTX-027.01 PARTIAL: single supplier edit and batch supplier use the common document guard under the revision-locked Serializable transaction (archive and computed rest rejected; internal supplier on signed estimates still allowed, as in Python). Single supplier lookup now trims and uses typed parameters; empty name does not resolve a supplier; duplicate procurement rows reject; batch rejects invalid IDs and mismatched source set. Standalone summary checks the same current row/tab at edit opening and commit. Two offline test methods/cases added; not run. Embedded summary supplier column, complete mutation inventory and editable Excel round-trip remain open. No monetary rules, schema, live DB or release changes.


## Embedded supplier 20261129

29.11.2026 — CTX-008.02 / CTX-027.01 PARTIAL: embedded estimate summary now has a supplier command in the existing row context menu, including groups and merged positions. Valid selection projected to exact distinct positive IDs; any total/extra/invalid member rejects whole selection. Existing displayed column count/layout unchanged (SUM-VIS B08); separate optional supplier column parity remains. Modal prompt starts with common supplier, mixed suppliers indicated; clearing needs explicit No-default confirmation. Document/revision/selection checked before and after dialog, shared write queue and existing Serializable supplier batch used; signed estimates allow internal supplier as Python. Seven offline cases authored, not run; full estimate/material/stage mutation inventory and editable Excel round-trip remain. No schema, monetary rules, live DB or release changes.


## Editable workbook parser 20261129

29.11.2026 — CTX-027.02 PARTIAL: new pure SummaryRoundTrip v1 input contract and ClosedXML adapter, based on Python smeta/summary_excel.py (read_excel). Validate version, document identity shape, exact headers, original fields/types, positive Excel-safe row IDs, unknown/duplicate/missing rows; extract typed edits, use saved numeric formula cache only (no evaluation), preserve generated client-total formulas without needing a cache, resolve changed client total to unit price and quantity basis, reject conflicting unit price/total. Deliberately stricter than Python: missing original rows are rejected rather than ignored. Twelve offline test cases authored, not run; no SQL plan/apply, editable exporter or UI integration yet; existing display-report exporter unchanged. Identity is not authorization; future transactional writer must compare it and actual originals, revision and complete scope. No database or release changes.


## Editable workbook export 20261129

29.11.2026 — CTX-027.02 PARTIAL: dedicated editable workbook exporter accepts one whole-document snapshot (identity, summary, nullable transport); writes Python v1 headers, hidden metadata, inputs, plan/fact, grouped formulas, extras and totals. Additional hidden AA-AF preserve exact captured material/work totals for unchanged inputs; C# reader recognizes the extended work-sell formula as well as Python v1. Python reading a C# export with the extended work formula may require Excel recalculation/save; cross-version and formula calculation not verified. Input validation self-read requires zero edits; snapshot mismatch, duplicate IDs and cancellation reject. Dedicated saved/reopened App.Checks fixture wired into existing summary checks, not run. Existing displayed report untouched; SQL revision-fenced capture, preview/apply and UI remain. No database or release changes.


## Editable workbook preview 20261129

29.11.2026 — CTX-027.02 PARTIAL: dedicated read-only SQL capture fences identity, complete summary and dependency flags by the displayed meta.rev; missing/moved/changed rows, locked/archived/stage/rest document, linked acts/stages, component quantities and stage-derived transport are handled by pure typed preview planner. Distinguishes applicable, already-applied and conflict statuses; total-derived prices require actual accepted quantity. Eight xUnit scenarios authored, not run. Existing financial projection used (six-decimal normalized input); transactional apply must recheck actual stored values, rights, all dependency guards and exact revision inside one write transaction. No live SQL, UI, schema or release changes.


## Summary command parity 20261129

29.11.2026 — CTX-027.01 CODE READY: compared pinned Python cost_summary_view.py blob 2c82d8635163ab98db7f5f1928d9732046c41379: `_save` name/unit/quantity/material unit cost/sell/work unit cost/sell/supplier, transport extra row cost/sell, `_markup_all`, `_markup_menu`, `_transfer_smr` all map to existing embedded C# handlers and revision-fenced writers. The remaining supplier cell route now exists as an optional hidden-by-default column (matches Python hidden default, no additional default visible width), with correct position header band and automatic width. Individual, merged and group targets use exact positive member IDs and existing guarded SetSupplierBatch; mixed suppliers never become a fabricated supplier name or implicit blank clear; explicit menu clear still No-default. Existing lock restrictions are retained (including stricter unit guard on signed documents), and every summary write requires the summary tab at dispatch and after queue wait. Existing layout source tests and lazy construction check updated for 20 declared/16 default visible columns, 5 policy cases and 2 additional source tests authored. Static replacement/anchor checks passed; .NET/xUnit/WPF and SQL Pilot not run. Remaining acceptance: optional-column menu/show/hide, mixed/uniform edits, signed internal vs customer fields, selection/revision, all-row/selected markup, transfer and readback. Editable Excel round-trip explicitly separate CTX-027.02; no claim it is ready. No new money formula, schema, production DB or release changes. Reservation released.


<a id="editable-workbook-complete-20261129"></a>

## Editable workbook completion 20261129 — CTX-027.02 CODE READY

- Integrated PR #52 source against matching base blobs, including exact preview confirmation and serializable Pilot-only apply. Both ordinary embedded summary and legacy CostSummaryPane have Excel dropdown (Python pinned `90df9b26`, `smeta/ui/cost_summary_view.py:248–253`, `summary_excel_dialog.py:77–139`; existing download glyph, plain text actions). Editable whole-document export, import of typed changes, complete virtualized read-only preview (all statuses and current/original/proposed values, explicit non-default apply), and separate existing report. Cancel/invalid/stale file performs no write; document/attachment/revision rechecked after dialogs and at write gate. Existing estimate queue and standalone operation/readback guard retained.
- Raw persisted inputs shared by preview and transactional apply, export combines those inputs with unchanged projected financial amounts; unchanged transport formulas preserve normalized amounts. Apply checks exact confirmed edits, verifies readback inside the same transaction, captures before/after document Undo snapshots inside it and returns pair only after COMMIT; UI records one undo step only in the Undo manager belonging to the exact active SQL connection. Supplier catalog entries are shared and not deleted by document Undo (existing policy); no new finance rules, schema or production database changes. Explicit no automatic replay on uncertain outcome.
- Two PR52 unit cases plus six completion cases (one pure export precision/sums case and five UI/SQL source cases) and one additional workbook fixture scenario authored; no .NET/WPF/SQL execution in this environment. Runtime acceptance (including real Excel formulas, Pilot stale/invalid files and Ctrl+Z) remains CTX-027.03, not DONE. Parent CTX-027 remains PARTIAL until acceptance.


<a id="ctx-00802-estimate-mutation-completion-0140"></a>
## CTX-008.02 — estimate mutation completion (29.11.2026)

Reservation: chat-estimate-guards-0140, pinned base `68dfe847f755f01b9e6e544f0fad787999a0fe80`. Implementation snapshots culminate in `f515d6d4825b5116f88fef5f227d6fac06bd9af3`; integrated on main without overwriting concurrent source changes. CTX-008.02 CODE READY (implementation only), not DONE. CTX-008.01 and CTX-008.06 remain separate.

Route/scope evidence:

| Route family | Guard at execution / evidence |
|---|---|
| Ordinary/group/special estimate cells and buffered FIFO | Active editor/row/group membership; captured contract ID supplied to SaveCell, SaveSpecialCell and SaveCellCore; central Pilot gate; same transaction rejects foreign contract, archive and computed rest. Already accepted buffered writes retain their captured target. |
| Structural commands, sort, convert positions to sections, copy systems, area collapse, drag/drop, specification update | Captured snapshot/revision and target predicate checked before dispatch and after queue wait; drag identity and uncertain result handling; SQL EditorOps verifies owning system and active unlocked document, rejects invalid position selection atomically. |
| Estimate header, SMR mode and work prices, catalogue fill | Captured current tab/document/revision and active permission recheck; SQL active-object/rest and existing signed-state checks retained. |
| Embedded material/summary and standalone cost panes | Prior CTX-027.01/.02 evidence retained; active tab and current row IDs; legacy pending operation invalidated on tab change; cost batch operations reject foreign/missing IDs, active-document gate inside revision-locked transaction; existing field-specific signed/internal-cost policy retained. |
| Inline stage commands, batch and cells; stage dialog | Current full estimate, active page, stage identity and revision at opening/dispatch and gate; exact selected source IDs and stage/column membership; monetary result FullId/StageId checked before modal and after confirmation, busy lease released. |
| SQL cost totals, additional SMR costs, markup/transfer, price-like, Excel append | Active-document/rest fences and selected IDs under Serializable transaction; centralized Pilot permission checks in affected write gates. No DDL or financial formula changes. |

Regression files: `tests/GmcSmeta.Core.Tests/EstimateMutationGateCompletionSourceTests.cs` and `EstimateSqlMutationScopeTests.cs`. Tests authored for gate reuse, stage IDs, selection, queue/drag lifecycle, contract ID, non-Pilot refusal and active SQL scope. Exact source replacements and tree reconciliation checked; build, xUnit, actual Windows/WPF and two-client Pilot conflict/sign/selection acceptance not executed. No database or release operations. Release reservation; practical refusal/readback and concurrent client verification belong to CTX-008.06. Parent remains PARTIAL until remaining workspace and acceptance work.
