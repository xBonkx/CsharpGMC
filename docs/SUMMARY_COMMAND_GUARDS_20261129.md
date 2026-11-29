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


## Editable workbook apply 20261129

29.11.2026 — CTX-027.02 PARTIAL: new dedicated Pilot-only Serializable apply, locks meta.rev and reconstructs complete preview from raw stored inputs, refuses any changed preview including higher-precision current values; applies only confirmed applicable changes, reuses SaveCellCore for estimate fields/formulas/catalog, supplier source follows Python shop prefix, work and transport fields written in same transaction. Readback checks accepted values before single revision bump/commit; no retry on unknown commit. Two new xUnit cases authored, not run; UI access/undo/preview integration, actual rollback and formula/money parity acceptance remain. No database or release changes.
