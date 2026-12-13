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


## 14.12.2026 — first isolated schema32 note write candidate (supersedes the previous read-only-only state)

- [41fa289](https://github.com/xBonkx/CsharpGMC/commit/41fa289a8a6b642448642825f11ba2915b3893ea), [9f1c2c4](https://github.com/xBonkx/CsharpGMC/commit/9f1c2c428b800674e30de85454f9408f4ad40e74), [c9b44dd](https://github.com/xBonkx/CsharpGMC/commit/c9b44dd9aa19ef6817bdd44944628b69b655d17c), [e8f54de](https://github.com/xBonkx/CsharpGMC/commit/e8f54dedb7480f0f5fa84802e17a06b638320fc0): SqlSchema32NoteCommand is an internal dedicated synthetic fixture kind, not the ordinary schema28 note API. Uses the shared original read, plain eligibility, exact field CAS/audit/receipt and common note batch adapter. Baseline explicitly marked schema32 fixture, expected agreement_id NULL, empty annex_number and absent migration mapping; rechecks all exclusions inside the write transaction, including identity, unsigned/unlinked state and prior exact note. Ordinary note intent/batch rejects schema32 baseline. Single note only; no actual schema32 grouped/financial/linked/numeric adapters, feed/Undo/WPF integration yet.
- [675e498](https://github.com/xBonkx/CsharpGMC/commit/675e49848a9849f24adb58552a01280c1d443c17), [34b633a](https://github.com/xBonkx/CsharpGMC/commit/34b633a05cac4ab0d98839a47b7ac1560b074726), [adfea5b](https://github.com/xBonkx/CsharpGMC/commit/adfea5b17762b8a9c824dbdbc55997ac35b6063b), [ac12ea1](https://github.com/xBonkx/CsharpGMC/commit/ac12ea1d6ffdfc96e57a1c08ee07772fd97e388c): same executor/operation/protocol locks, exact nonce-owned synthetic LocalDB transport and transactional provenance before journal access, distinct typed kind and explicit schema32/AGR10 predicate before new write. Ordinary open remains unchanged and ordinary scoped writer admission remains schema28; wrong adapter/kind/nonce rejected. Existing terminal outcomes preserved; missing evidence in fixture32 reconciliation additionally requires exact schema/manifest, then fences without re-executing adapter. No change to global meta.rev path or extra hot-path SQL in ordinary writers.
- [d3d1f06](https://github.com/xBonkx/CsharpGMC/commit/d3d1f0663a040b203e9c5b23fdebc7afe650e928), [4686992](https://github.com/xBonkx/CsharpGMC/commit/4686992e33bee75405f6d631e44b8d48947f3715), [03c6c35](https://github.com/xBonkx/CsharpGMC/commit/03c6c3557c75a53834dcc4f69bbb7ecd09f160cb), [373b942](https://github.com/xBonkx/CsharpGMC/commit/373b94288f56ad144d1608e5d0535a6c1443c407): shared installer and freeze now have explicit synthetic schema32 route. Installer requires owned provenance, exact pre-install tracked journal/guard absence and structural review (not report string filtering); installs only dedicated note kind disabled, no enable API. Separate test runner enables it on its own newly created fixture. Freeze retains guard manifest, epoch, committed notes and journal evidence; no resume or legacy rollback.
- [0fbf834](https://github.com/xBonkx/CsharpGMC/commit/0fbf834e11af5ce46971f5cc9a1d6299a4b36eb7), [84c15c7](https://github.com/xBonkx/CsharpGMC/commit/84c15c7623a4e208d7602d2a9fe21ff3dc1f6e73), [3bf83f2](https://github.com/xBonkx/CsharpGMC/commit/3bf83f25a7750005cdf5ce85d1422301e9145121): five SQL outcomes prepared: disabled install and legacy startup/DML rejection; disabled adapter and linked agreement rejection; two independent FIFO sessions on different rows of one document; same-cell conflict, exact ACK and delayed fence without global revision change; seal/drain then freeze with retained ACKs/fences. Synthetic shape extensions reused from the prior review, committed ONLY on the newly created disposable fixture by the test runner. Fixture retained, no automatic re-enable. Independent worker sessions are not two physical clients or WPF acceptance.
- [5fc6515](https://github.com/xBonkx/CsharpGMC/commit/5fc6515f9709721a6cd9d55e2ea9d5b36820f178), [d486cd1](https://github.com/xBonkx/CsharpGMC/commit/d486cd1175286984965b09ac37ca6f21901aca97): six unit cases prepared: separate kind/schema/nonce, fake adapter, ordinary reconciliation/transport/admin refusal, structural review independent of diagnostic wording. These and the five SQL outcomes are NOT RUN; SDK/csc/sqlcmd unavailable in current environment, no push workflow runs found for previous main. No actual database was accessed or changed by this implementation session.

### Targeted next verification

```powershell
dotnet test tests/GmcSmeta.Core.Tests/GmcSmeta.Core.Tests.csproj --filter "FullyQualifiedName~SqlSchema32NoteAdmissionTests|FullyQualifiedName~SqlWriteSchemaReviewTests|FullyQualifiedName~SqlWriteClientAdmissionTests"
powershell -ExecutionPolicy Bypass -File tools/sql-concurrency/Invoke-Baseline.ps1 -Schema32NoteWriter
```

The existing runner creates a fresh isolated LocalDB GmcSqlConcur_<8 hex>, never connects to Cutover, and records the explicit synthetic writer mode in baseline.json. PASS is not a real schema32 compatibility certificate, schema32 ordinary WPF enablement, or a full rollback rehearsal. Must first compile and resolve failures, then audit separately approved restored actual schema32 and convert other routes, wire feed/Undo/normal WPF and complete two-client/rollback acceptance. No production switch or release; S-1.14/.21/.22/.23/.46 PARTIAL; actual .50 remains NOT STARTED.


## 14.12.2026 — protocol barrier hardening before switching

- [da42e0b](https://github.com/xBonkx/CsharpGMC/commit/da42e0b1e95f9468e0acd0a59d0c00844804c346): business guard templates now require the exact transaction-owned shared protocol application lock and an enabled adapter kind in session context, in addition to the existing exclusive operation lock, epoch and no terminal evidence. The executor sets and clears the kind in the existing SQL batches. Freeze takes the incompatible exclusive protocol lock. This closes the missing barrier check on business DML; it is not an authorization boundary against a privileged SQL user. Existing installed triggers are not upgraded automatically; use a fresh owned fixture, not a restored or working database. No additional client roundtrip; server-side guard checks add work that must be measured.
- The same-COMMIT feed fixture now takes the shared protocol lock and uses common admission rather than constructing its own session context. Existing receipt/fence paths remain unchanged; no legacy fallback, new adapter admission or guard-removal path.
- One targeted unit test and three additional synthetic schema32 outcomes prepared: operation-only/unknown-kind raw DML refused; zero-timeout freeze cannot proceed while a shared owner is live; raw DML after freeze rejected even with the protocol lock and repeated freeze retains the epoch. Exact preserved notes/revision and receipt checks remain. NOT RUN (no .NET/LocalDB in this environment). Run the unit filter and -Schema32NoteWriter above, plus the existing targeted -ProtocolProbe for the feed path, on fresh owned fixtures. Actual schema32 and .50 remain unaccepted; no release or database operations performed.
