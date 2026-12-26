# DEMO-06.01 — historical storage inventory (29.11.2026)

Pinned repository metadata at e201fd6452eb173b5c48ef37c9d556c9b056ebcd: non-truncated tree, 1,397 tracked blobs (613 src, 536 tests, 108 tools, 103 docs, 37 other), 27 .csproj files, zero tracked .db/.sqlite/.sqlite3/.db-wal/.db-shm. Indexed provider, specific legacy type, fixture file and SQL-token searches, plus direct pinned source reads of the following candidates. Indexed search is not an exhaustive tracked-content scan. Runtime guard and SQL-only code are DEMO-06.02; fixture replacement/removal is DEMO-06.03, not this inventory.

## Implementations and actual consumers

All 15 implementation files are in tests/GmcSmeta.Core.Tests/Legacy/: Database.cs, LegacyActRead.cs, LegacyArea.cs, LegacyCatalog.cs, LegacyCatalogRead.cs, LegacyChangeLog.cs, LegacyDocuments.cs, LegacyTrash.cs, Migrations.cs, PositionEditor.cs, PositionEditorApply.cs, RowWriter.cs, Schema.cs, SchemaData.cs, Seeding.cs. LegacyFileDatabaseFixture.cs (including InitLock) lives beside that directory. The sole indexed provider PackageReference is GmcSmeta.Core.Tests.csproj (Microsoft.Data.Sqlite 11.0.0); the runtime Core/App/CLI are separated (see DEMO_0602_RUNTIME_SQL_ONLY_20261129.md). No runtime provider reintroduced.

| Test in Core.Tests | Classification and preserved coverage |
|---|---|
| DatabaseTests | Historical schema/version/open/migration and temporary file fixture, runtime reflection boundary |
| CatalogReadTests | In-memory historical catalog/history, independent price fields and zero prices |
| ObjectPropertiesTests | In-memory object form normalization, history and rollback |
| FinanceTests | In-memory financial/frozen-price checks and optional read-only reference copy |
| ContractCopyParityTests | Optional reference copy copied into temporary fixture before writes |
| DocumentsTests | In-memory document/system/position hierarchy, lock and rollback |
| GenericReaderAndSqlPilotTests | In-memory generic DbConnection readers and separate pre-network SQL guard tests |
| DocumentsEditorTests | In-memory row/system moves, editing, quantity/formulas and history |
| ObjectActionsTests | In-memory archive, deletion, trash, history and rollback |
| NavigationAndCardsDtoTests | In-memory independent navigation and totals |
| ContractWriteTests | In-memory copy, requisites, signed restrictions, trash and rollback |
| EstimateSparseReadbackTests | In-memory sparse/full readback and structural rejection |
| TotalsParityTests, EstimateParityTests, EstimateDisplayTests, NavigationParityTests, ActsTests, WorkspaceTests | Optional local reference copy, read-only finance, estimates, navigation, presentation and KS parity |

Boundary/inspection tests, not historical DB consumers: LegacyStorageBoundaryTests, LegacyActIsolationTests, RuntimeSqlProviderBoundaryTests, SqlScalarIntegerPolicyTests, SqlOnlyCliSourceTests, SqlServerCostSummaryProjectionTests (provider-free comment). ProcurementMovementBatchTests, DirectorReadLifecycleTests, PtoPackageListProjectionTests contain C# #pragma directives, not file SQL. PilotCases.cs rejects archived schema DDL for SQL Server and uses SQL Server connections.

## Runtime mentions and tool/history boundaries

Directly read all 16 indexed runtime provider mentions: src/Directory.Build.targets is the active build/publish prohibition, not a dependency; PtoBackup.cs rejects old archives and PtoArchive.cs documents that it never opens them; LettersArchive.cs describes logical archive format. ActQuantityPolicy.cs, PeopleAccess.cs, Estimate.cs, SqlServerTrash.cs, SqlServerCatalog.cs, SqlServerLetters.cs, SqlServerPassports.cs, SqlServerMetalWarehouse.cs, SqlServerDatabase.cs, SqlServerWorkspace.cs, SqlServerSectionActions.cs, MainWindow.Navigation.cs have historical/comment-only references. No runtime source edits here (including these comments).

- tools/sql-migrations/verify-python-finance.py deliberately runs the original Python finance model against an isolated temporary synthetic reference, not the current application backend. It guards dialect/path; replacement policy belongs to .03.
- tools/local-qa/legacy-storage-inventory.sh is an active read-only inspection tool, not a DB client.
- README.md, .github/workflows/csharp-release.yml and tools/publish-release.ps1 document/filter optional local reference-copy tests. schema_reference.sql is archived reference DDL, not runnable SQL Server migration.
- Indexed historical/current-document mentions (docs/): PORTING_CHECKLIST_SQLITE.md, ROADMAP.md, [PASSPORTS_PARITY_20261121.md](https://github.com/xBonkx/CsharpGMC/blob/9f6c42a7bf01c681d89356ab0051455335cb86e5/docs/PASSPORTS_PARITY_20261121.md), [PTO_PARITY_20261121.md](https://github.com/xBonkx/CsharpGMC/blob/9f6c42a7bf01c681d89356ab0051455335cb86e5/docs/PTO_PARITY_20261121.md), ARCHIVE_AGENTS_ROOT.md, ARCHIVE_AGENTS_CSHARP.md, KS_EXPORT_PARITY.md, SCHEMA31_PORT.md, DEMO_MODE_TODO_20261128.md, CHANGELOG.md, FUNCTION_PARITY_AUDIT_20261121.md, MIGRATION.md, DESIGN_NOTES.md, SQL_PILOT_E2E.md, REMOTE_SQL_SETUP.md, SMALL_TASKS.md, SQL_MIGRATION_RELEASE_TODO.md, SQL_SERVER_REGRESSION_20261121.md, PERFORMANCE_SQLSERVER_20261121_2.md, KS_ACTS_PARITY_ISSUE33.md, ARCHIVE_OPEN_ISSUES.md, UI_PARITY_AUDIT_20261122.md, PROCUREMENT_PARITY_20261121.md, PYTHON_0664_TO_0679_PARITY.md, EXECUTION_TODO_20261128.md, CONTEXT_MENU_TODO_20261124.md, PERFORMANCE_TODO_20261124.md, PEOPLE_ACCESS_ORDERS_PARITY_20261121.md, FUNCTIONAL_BUG_TODO_20261124.md, LETTERS_PARITY_20261121.md, COUNTERPARTIES_TODO_20261127.md, AGREEMENT_ANNEX_TODO_20261127.md; CURRENT_TASK.md. Current instructions and archive history must be distinguished before any text cleanup; no archival rewrite here.

## Implementation and verification

Found nine actual stale calls to the removed Database.Open in seven test files (TotalsParityTests and EstimateParityTests twice; EstimateDisplayTests, NavigationParityTests, ActsTests, WorkspaceTests, FinanceTests once). Updated them to the test-only LegacyFileDatabaseFixture.OpenReadOnly. The method opens only an existing file in ReadOnly mode, never creates a directory/file or initializes/migrates it; existing historical fixture API remains internal. Two xUnit regressions authored for missing reference and write rejection, not executed (no .NET runtime). No DB opened in this task.

The inventory tool now emits path-based historical implementation/archive/tracked-database categories as well as exact symbol/provider/file-SQL/mention candidates, handles Unicode/spaces using NUL-delimited git records, rejects TSV-breaking paths, distinguishes active runtime build guards, excludes the SqlServerDatabase.Open prefix and normal #pragma directives. Run from a full clone:
    bash tools/local-qa/legacy-storage-inventory.sh <commit-sha> > legacy-inventory.tsv
    python -m unittest discover -s tools/local-qa -p test_legacy_storage_inventory.py -v

Three synthetic Git-repository regression tests passed locally (old/new pinned tree, scope and symbol boundaries, empty/invalid ref). Tested shell blob 588f6edb272a4745ad5bd4f97e45d09327adc674; test blob 82e655414dc3de67a4309f7f149ba0835d37947f. Source changes reconciled against e8b8ecd82866bd448d01bef83fe65e1d789891e8. Implementation and candidate map are ready; actual full-clone tracked-content scan and .NET execution remain acceptance checks, indexed search does not certify no other candidates. DEMO-06.03 still owns replacing/removing all historical fixtures and deciding archive/tool retention. No working database, schema, runtime provider, financial logic or release changes.
