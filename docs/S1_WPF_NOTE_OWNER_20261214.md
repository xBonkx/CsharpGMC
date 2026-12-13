# S-1 — первый изолированный WPF owner примечаний

14.12.2026 · S-1.14/.15/.16/.19/.20/.21/.23/.37 PARTIAL. Не production activation, не релиз.

## Реализация

- 83d37d2, 62590d7: owned note bootstrap accepts only the dedicated LocalDB instance GmcSqlConcur_<8 hex>, exact synthetic catalog GmcSmetaPilot_SqlConcur_<nonce prefix>, integrated authentication, no attach file, and exact GUID nonce/server/catalog provenance. Checks admitted position_note adapter, complete guard coverage and immutable journal tracking; originals and cursor captured in the same Snapshot. No DDL.
- dd5432c, 13d1e23, e747c13: SqlScopedNoteOwner binds a single session/epoch/connection and existing ordered gate plus existing ContractCellSaveQueue; original captured at editor entry. Protected FIFO handoff before releasing editor lease, exact own ACK advancement and inverse preparation, no blind replay. Retains raw input and exact intent/result for conflict and unknown outcome. Reconcile only exact operation through journal after FIFO drain; new bootstrap remains required. Close seals admissions, cancels read only, drains accepted writes/reconciliation and retains unresolved input. Refresh uses one physical reader, full admission guard, cursor advancement only after current owner publishes targeted notes; partial failure requires new bootstrap.
- ae702b3, e0a1702: reusable WPF S1ScopedNoteEditor binds actual TextBox and edit/save/cancel actions to the owner, retains input on failure and refuses observed publication while editing/saving/recovery. Not attached to legacy EstimateView or regular App startup.
- b1d4917, 2447c75, 98ad183: explicit App.Checks --s1-note-owner-check, actual dispatcher and WPF controls, two independent owners/sessions on two synthetic rows. Prepared checks: independent saves, exact inverse prepared (not executed here), targeted convergence, peer same-cell conflict, readback defers active editor, exact raw text retained, final SQL peer value and detach. Not two WPF processes; only one WPF process with two independent owners.
- f675753, de68561: optional child launched by existing retained protocol fixture runner only if GMC_S1_WPF_CHECK_EXE points to a built GmcSmeta.App.Checks.exe; after note history checks, before tracking reset. Owned nonce and target passed via child environment. No process kill on timeout, no DB cleanup or automatic repeat.
- 27144ec: two pure guard/cancellation unit cases prepared; not run.

## Windows target check (only fresh dedicated synthetic LocalDB)

Build the check harness separately (not release):
```powershell
dotnet build tests/GmcSmeta.App.Checks/GmcSmeta.App.Checks.csproj -c Release
$env:GMC_S1_WPF_CHECK_EXE = (Resolve-Path 'tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.exe').Path
# Use existing SQL-CONCUR retained runner setup: GMC_SQL_CONCUR_ADMIN must
# already name master on a fresh isolated LocalDB GmcSqlConcur_<8 hex>,
# integrated auth, no user databases. Never use office/home working DB.
dotnet run --project tests/GmcSmeta.Pilot.E2E/GmcSmeta.Pilot.E2E.csproj -c Release -- --sql-concurrency-protocol-probe
Remove-Item Env:GMC_S1_WPF_CHECK_EXE
```
Protocol probe runs the existing protocol scenarios as well as the optional WPF child; no full repository release suite. The expected child outcome is s1_wpf_note_owner_independent_conflict_pending_readback_and_detach. Retain the fixture/evidence on failure or timeout; do not delete/reuse until child/SQL drains. Do not pass real data or credentials in command line.

## Остаток

Actual build, unit/SQL/WPF execution NOT RUN (SDK/compiler/sqlcmd unavailable in current environment). No working DB access. New owner is limited to plain notes on the schema28 fixture; current regular КП, Materials, Summary, Procurement, Totals remain legacy. No mixed-mode activation permitted. Prepared inverse is not a wired Undo/Redo stack. Recovery is session-only; explicit reconciliation/readback/close dialog integration in regular views remains open. Actual two-process WPF/network acceptance, performance and memory metrics still open (.42/.47); .47 remains NOT STARTED for actual acceptance. Next: verify this owned scenario on Windows, then use the same owner lifecycle with logical numeric adapters and existing document/tab lifecycle after complete route admission. No automatic enablement or migration.

## 14.12.2026 — schema32 owner and actual exact single-note Undo/Redo

- [19c28cb](https://github.com/xBonkx/CsharpGMC/commit/19c28cb08c70a8dd576210c39ad0720727854023): explicit `OpenOwnedSchema32Async` uses the existing UI owner, queue, edit ticket, recovery ledger, receipt publication and lifecycle. Owned schema32 original, refresh, reconcile and inverse stay on the nonce route. Ordinary workspace is unchanged. No schema28 fallback.
- [72adf00](https://github.com/xBonkx/CsharpGMC/commit/72adf005a3bc5de0aeb6094716d9a8b29fe0ce8f): existing optional WPF child accepts schema32, uses two untouched fixture notes, before final freeze. Source schema32 is explicitly passed in child environment, no auto-detection/ordinary startup.
- [b633b3e](https://github.com/xBonkx/CsharpGMC/commit/b633b3e4c103e96c614dabef6b2b1924c731c528): existing editor now exposes actual Undo/Redo of last own confirmed single-note operation, on both isolated schema routes. Same owner protection, ordered queue, receipt and recovery; no fresh rebase. One current exact inverse per displayed note, consumed on admission, other owner/older history rejected, observed peer change invalidates the available inverse. Confirmed inverse returns the exact opposite; no document-wide snapshot or independent writer. WPF check actually submits Undo/Redo, checks own result, peer preservation and consumed/foreign history refusal. Full document history stack and regular UI still open.
- Windows targeted execution: `.\tools\sql-concurrency\Invoke-Baseline.ps1 -Schema32NoteWriter -WithWpf`. The wrapper builds App.Checks and Pilot harnesses, checks the child path before creating a fresh dedicated LocalDB, restores environment, retains a potentially running fixture on child error/timeout. Actual build and SQL/WPF NOT RUN. The WPF child is one process with two independent sessions, not physical two-process/network acceptance. No working DB or release.

## 14.12.2026 — same owner for notes, six numeric fields and a financial selection

- Logical numeric originals are reduced to own scalar and formula token on a worker; no full JSON map retained in displayed state/history. Existing `SqlScopedNoteOwner` tracks `(position ID, field)` and keeps one existing FIFO/session, read slot, publication gate, raw recovery and exact last-own history. `S1ScopedNoteEditor` overloads reuse the same control and lifecycle for numeric fields. Source schema32 only for numeric; original schema28 note API remains. No normal UI activation.
- New explicit `OpenOwnedSchema32FinancialAsync`: coherent full financial projection + up to 32 selected editable plain numeric roots (excluding procurement rows, components and grouped rows), one owner/cursor. Financial amounts stay last confirmed snapshot and are marked stale for pending/acknowledged edits or failed/retired read; atomic callback publishes canonical totals and selected changed cells, including formula-only readback. No separate queue or timer. The selected-original read is an extra bounded query inside the same Snapshot. Actual normal Materials/Summary owners, additional editing domains and full local Undo stack remain open.
- Optional existing child has four extra outcomes: same-row independent formula edits/history/planning, raw pending numeric conflict, financial selected-cell convergence against full canonical amounts, formula-only pending and amount reuse. Four unit and one SQL logical continuation case also prepared, NOT RUN. See [schema32 evidence](S1_SCHEMA32_REVIEW_20261214.md). Existing targeted Windows wrapper `-Schema32NoteWriter -WithWpf` is unchanged. Two independent owners are in one WPF process; physical two-process/network verification and ordinary app remain open. No working DB or release.

## 14.12.2026 — procurement and atomic same-field group editor lifecycle

- The existing isolated owner and WPF control now handle seven existing-row procurement fields, explicit existing supplier ID/name selection, exact own history and targeted companion readback. All work shares the existing queue/session and physical read slot. Dependent sibling inputs are conservatively protected and changed companions remain stale until exact readback. No creation of procurement or supplier records. Supplier selection in the isolated control is a non-editable choice, not arbitrary name entry.
- One homogeneous selected group of 2–32 rows (notes, logical numeric fields or procurement, common input) uses one editor group ID, admission, receipt, raw recovery and owner publication. No single-member cancellation or save, no partial history inverse. Explicit group owner APIs are exercised by WPF checks; the normal grid's group gesture/paste is not connected. Reentrant mutations during publication rejected. Financial selected numeric roots can reuse group lifecycle; procurement rows in financial projection remain read-only by that route.
- Four optional new WPF/owner outcomes: procurement companions/supplier history; procurement group and conflict; numeric group own inverse preserving foreign formula; note group conflict and raw recovery. Two SQL/four unit cases also prepared, NOT RUN. Existing targeted Windows wrapper `-Schema32NoteWriter -WithWpf`. Still one isolated child with independent owners, not physical two-process acceptance or ordinary Materials/Summary/KP/Procurement integration. See [schema32 evidence](S1_SCHEMA32_REVIEW_20261214.md).
