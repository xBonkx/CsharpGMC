# S-1 — schema32 preflight and narrow note compatibility review

14.12.2026 · implementation prepared, NOT RUN · no change of application write admission.

## What was implemented

- 49db696, d5b30d4, a3a34b0: bounded metadata report SqlWriteSchemaReview. SQL version/compatibility, Snapshot, Change Tracking, visible metadata, schema marker/AGR10 manifest and protocol footprint; dbo columns (type, byte capacity, nullability, identity/computed/default presence/collation), FK columns and actions/trust, index columns and primary identities, trigger identity/status/definition visibility. Each catalog set bounded at 16384 records, no business rows/values copied. Review compares required v31/v32 additions and trusted composite contract/agreement object FK. All reports remain non-admission, even if the minimal shape matches. This is diagnostic ReadCommitted metadata, not proof of coherent schema under concurrent DDL, full constraint/default/trigger definitions, grants, SQL permissions or actual domain behavior.
- 969ce49, 9f1b855: exact nonce-owned fixture provenance for the transactional review entries. No extra SQL on the regular save path.
- b1410e7, 9f1b855: common plain-position eligibility SQL shared with existing schema28 originals; separate read-only schema32 note target classification. Requires exact schema32 + AGR10 marker, agreement_id NULL, empty annex_number (DATALENGTH=0), no migration link; retains all prior exclusions (signed/archived, company, parent/child, stage/base, act/shipment/movement/procurement links, foreign contract IDs). Returns only eligible IDs, never a writable original or new epoch. Current normal writer remains restricted to schema28.
- 273f33b, de1b524, ca30c94, 46081f9, 4aed222, 9a25636: explicit synthetic review mode of existing fresh retained LocalDB runner. The existing PilotSchema has simplified agreement tables, not actual schema32. A single transaction adds a minimal v31/v32 review shape, tests agreement/annex/migration-link/locked/foreign target exclusion, then rolls back all synthetic changes and compares catalog evidence to baseline. Four prepared outcomes; no migration of a restored or working database.
- f59c298, fa2b30e, 4386509, ea84bfd: separate read-only metadata command for explicitly selected restored copy with exact dedicated LocalDB instance and nonce-derived GmcSmetaPilot_S1Review_<12 hex> catalog. Integrated auth, no attach file, no Cutover, actual server-enforced READ_ONLY checked before inventory. No automatic backup, restore, schema alteration, write or fallback to ordinary environment. No claim that this path verifies backup provenance; copy must be separately authorized/provisioned, DDL quiesced. Output CreateNew, no overwrite.
- 57fc0cc, ea84bfd: seven pure unit cases prepared: complete-looking metadata still not admission, old SQL/visibility/marker failures, composite FK trust, column capacity/types/PK/trigger failures, synthetic and restored target restrictions, cancellation before SQL.
- be2e25e: retained runner does not stop its own LocalDB on failed protocol probe if optional WPF child may still be draining SQL. Manual inspection required, no process kill.

## Windows verification (not release)

From repo root on an isolated Windows developer machine with .NET 10 SDK and SQL LocalDB, not office SQL:

```powershell
dotnet test tests/GmcSmeta.Core.Tests/GmcSmeta.Core.Tests.csproj --filter FullyQualifiedName~SqlWriteSchemaReviewTests
powershell -ExecutionPolicy Bypass -File tools/sql-concurrency/Invoke-Baseline.ps1 -Schema32Review
```

The runner creates a new dedicated LocalDB, seeds synthetic schema28, runs only schema review, retains fixture and evidence. Check schema32-review.json and baseline.json. PASS here means synthetic metadata and classification/rollback checks, NOT schema32 writer acceptance.

Actual restored-copy metadata (separate explicit approval, no current source/working DB connection): provision an isolated LocalDB GmcSqlConcur_<8 hex> and restored catalog GmcSmetaPilot_S1Review_<first12 of N-format GUID>, set the restored catalog READ_ONLY independently, then provide its exact connection and nonce through GMC_S1_SCHEMA_REVIEW_CS and GMC_S1_SCHEMA_REVIEW_NONCE; set GMC_S1_SCHEMA_REVIEW_APPROVED=1 for this one review. Invoke:

```powershell
dotnet run --project tests/GmcSmeta.Pilot.E2E/GmcSmeta.Pilot.E2E.csproj -- --sql-concurrency-schema32-copy-review artifacts/s1-schema32-copy.json
```

Output parent must exist, output file must not exist. Remove the review environment variables after use. This only records visible catalog metadata; it never creates or migrates a copy and is not a switch. On production SQL Server check its actual version separately: Windows Server 2012 does not identify SQL Server version; current S-1 protocol requires SQL Server 2016+ SESSION_CONTEXT and reviewed compatibility level >=130.

## Switch gates still open

1. Build current tree and run targeted tests. No SDK/compiler/sqlcmd available in current environment; no tests, SQL or PowerShell runner executed here.
2. Actual approved restored schema32 metadata and full permission/trigger/constraint/cascade review; compare to source and resolve blockers. Synthetic shape is not the true schema32.
3. Convert note adapter admission, original evidence and domain validation for actual schema32 in an isolated copy, then numeric/procurement/financial/linked KS/structure/remaining lifecycle routes. Existing writer remains schema28 only; no automatic enable based on report or marker.
4. Ordinary WPF integration, two real clients, measured SQL/UI/memory, complete route coverage. Rehearse full quiesce/receipt-preserving rollback on a separate approved copy before any rollout.

No working database read/write, release or production switch. S-1.02/.06/.21/.22/.23 PARTIAL; actual .50 still NOT STARTED. No claim of CODE READY/DONE or real acceleration.
