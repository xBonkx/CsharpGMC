using System.Data;
using System.Diagnostics;
using System.Globalization;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

// Independent real-SQL API checks. Direct SQL is restricted to fixture setup,
// read-back assertions, fault injection and measurements (not business mutations).
internal static partial class PilotCases
{
    public static void RunAll(PilotRunner p)
    {
        p.RunCase("public-object-contract-section-position", () => CreateWorkspace(p));
        p.RunCase("empty-estimate-first-section-and-position", () => FirstPosition(p));
        var caseName = Environment.GetEnvironmentVariable("GMC_PILOT_E2E_CASE");
        if (caseName == "streamed-sql-totals-parity")
        {
            p.RunCase("streamed-sql-totals-parity", () => PilotStreamedTotalsCases.Run(p));
            return;
        }
        if (caseName == "excel-equipment-totals")
        {
            p.RunCase("excel-equipment-totals-2501-rows-readback-stale-and-rollback", () => PilotExcelEquipmentTotals.Run(p));
            return;
        }
        if (caseName == "excel-schedule-parity")
        {
            p.RunCase("excel-schedule-2501-rows-three-area-modes-trash-and-rollback", () => PilotExcelScheduleParity.Run(p));
            return;
        }
        if (caseName == "ks-print-requisites")
        {
            p.RunCase("ks-print-requisites-pilot", () => PilotExtendedCases.LegalDsAndKs3Opening(p));
            return;
        }
        if (caseName is "material-undo" or "cost-tabs-toolbar" or "estimate-toolbar" or "summary-sort" or "director-home14" or "director-home18" or "director-home16" or "director-home-layout")
        {
            p.RunCase(caseName + "-2500-plus-rows-live-wpf", () => PilotMaterialUndoAcceptance.Run(p));
            return;
        }
        if (caseName == "estimate-write-live")
    {
        p.RunCase("perf015-016-estimate-edit-undo-burst-and-close-live-wpf", () => PilotEstimateWriteLiveAcceptance.Run(p));
        return;
    }
    if (caseName == "estimate-live")
    {
        p.RunCase("perf009-040-cached-estimate-and-search-live-wpf", () => PilotEstimateLiveAcceptance.Run(p));
        return;
    }
    if (caseName == "director-acts-live")
    {
        p.RunCase("perf034-020-director-and-acts-live-wpf", () => PilotDirectorActsLiveAcceptance.Run(p));
        return;
    }
    if (caseName == "shipment-live")
        {
            p.RunCase("perf027-028-shipments-background-read-live-wpf", () => PilotShipmentLiveAcceptance.Run(p));
            return;
        }
        if (Environment.GetEnvironmentVariable("GMC_PILOT_E2E_CASE") == "specification-supplier")
        {
            p.RunCase("specification-quantity-supplier-and-prices", () => PilotSpecificationSupplierAcceptance.Run(p));
            return;
        }
        if (Environment.GetEnvironmentVariable("GMC_PILOT_E2E_CASE") == "supplier-transfer")
        {
            p.RunCase("supplier-price-transfer-undo-stale-and-equal", () => PilotSupplierTransferAcceptance.Run(p));
            return;
        }
        if (Environment.GetEnvironmentVariable("GMC_PILOT_E2E_CASE") == "stage-undo")
        {
            p.RunCase("stage-undo-edit-quantity-links-and-remainder", () => PilotStageUndoAcceptance.Run(p));
            return;
        }
        if (Environment.GetEnvironmentVariable("GMC_PILOT_E2E_CASE") == "bugf33")
        {
            p.RunCase("bugf33-catalog-prices-undo-guards-and-fault", () => PilotFillWorkAcceptance.Run(p));
            return;
        }
        if (Environment.GetEnvironmentVariable("GMC_PILOT_E2E_CASE") == "bugf47")
        {
            p.RunCase("bugf47-repeated-open-failure-and-recovery", () => PilotConnectionOwnershipAcceptance.Run(p));
            return;
        }
        if (Environment.GetEnvironmentVariable("GMC_PILOT_E2E_CASE") == "bugf36")
        {
            p.RunCase("bugf36-catalog-rename-merge-history", () => PilotCatalogRenameAcceptance.Run(p));
            return;
        }
        if (Environment.GetEnvironmentVariable("GMC_PILOT_E2E_CASE") == "bugf34-35")
        {
            p.RunCase("bugf34-system-rounding-python-reference", () => PilotSmrAcceptance.Rounding(p));
            p.RunCase("bugf35-batches-null-zero-rollback-undo", () => PilotSmrAcceptance.Batches(p));
            return;
        }
        if (Environment.GetEnvironmentVariable("GMC_PILOT_E2E_CASE") == "bugf27-28")
        {
            p.RunCase("bugf27-ds-links-and-signed-acts", () => PilotDocumentSafetyAcceptance.Links(p));
            p.RunCase("bugf28-archive-stage-and-revision", () => PilotDocumentSafetyAcceptance.Archive(p));
            return;
        }
        if (Environment.GetEnvironmentVariable("GMC_PILOT_E2E_CASE") == "ks-estimate-lock")
        {
            p.RunCase("ks-independent-of-estimate-signature", () => PilotKsEstimateLockCases.Run(p));
            return;
        }
        if (Environment.GetEnvironmentVariable("GMC_PILOT_E2E_CASE") == "parent-reorder")
        {
            p.RunCase("parent-kp-stages-section-position-reorder", () => PilotParentReorderCases.Run(p));
            return;
        }
        p.RunCase("indent-outdent-hierarchy-and-financial-safety", () => PilotIndentCases.Run(p));
        p.RunCase("2500-rows-bulk-fixture-read", () => SeedAndRead(p, p.SmallSystem, 2500));
        p.RunCase("10000-rows-bulk-fixture-read", () => SeedAndRead(p, p.LargeSystem, 10000));
        p.RunCase("two-real-sql-clients-revision-conflict", () => Concurrency(p));
        p.RunCase("three-client-cross-document-revision-and-readback",
            () => PilotConcurrencyReadCases.ThreeClients(p));
        p.RunCase("global-revision-invalidates-unrelated-buy-snapshot",
            () => PilotConcurrencyReadCases.GlobalRevision(p));
        p.RunCase("legacy-global-revision-invalidates-caches-and-stale-write",
            () => PilotSqlReadParityCases.LegacyRevision(p));
        p.RunCase("guarded-schema-revalidation-on-pooled-and-fresh-opens",
            () => PilotSqlReadParityCases.SchemaRevalidation(p));
        p.RunCase("procurement-all-column-correlated-parity-large-fixtures",
            () => PilotSqlReadParityCases.ProcurementLarge(p));
        p.RunCase("cancel-blocked-sql-revision-and-reopen",
            () => PilotConcurrencyReadCases.CancelBlockedRevision(p));
        p.RunCase("public-read-apis-pre-cancellation",
            () => PilotConcurrencyReadCases.PreCancelledReads(p));
        p.RunCase("controlled-sql-command-timeout-and-fresh-read",
            () => PilotConcurrencyReadCases.CommandTimeoutAndRecovery(p));
        p.RunCase("controlled-loopback-prelogin-fault-and-fresh-read",
            () => PilotConcurrencyReadCases.UnavailableTransportAndRecovery(p));
        p.RunCase("signed-acts-prices-and-linked-lines", () => SignedActs(p));
        p.RunCase("2500-atomic-numeric-paste-and-rollback",
            () => PilotAtomicNumericPasteCases.Run(p));
        p.RunCase("mid-transaction-fault-rollback", () => Rollback(p));
        p.RunCase("unknown-commit-ack-reconciliation-simulation", () => UnknownCommit(p));
        p.RunCase("stage-public-api-and-reopen", () => Stage(p));
        p.RunCase("stage-linked-price-writers", () => StageLinkedPrices(p));
        p.RunCase("parent-kp-stage-excel-name-only-paste", () => StageExcelPaste(p));
        p.RunCase("large-parent-kp-single-and-batch-delete", () => LargeParentDelete(p));
        p.RunCase("batch-120-work-prices-public-api", () => WorkPrices(p));
        p.RunCase("restart-as-fresh-dotnet-process", p.VerifyViaNewProcess);
        p.RunCase("public-save-cell-latencies", () => WriteLatencies(p));
        p.RunCase("subset-schema-inventory", () => PilotExtendedCases.SchemaInventory(p));
        p.RunCase("zero-negative-quantities-and-stale-client",
            () => PilotExtendedCases.ZeroNegativeAndStaleWrites(p));
        p.RunCase("stage-rest-component-allocation-and-overflow",
            () => PilotExtendedCases.StageRestAndComponents(p));
        p.RunCase("public-procurement-receipts-and-fixed-issue",
            () => PilotExtendedCases.ProcurementAndIssuedList(p));
        p.RunCase("ks-act-sheet-movement-independent-parity", () => PilotActSheetMovementCases.Run(p));
        p.RunCase("public-signed-ks2-and-ks3-figures",
            () => PilotExtendedCases.PublicSignedActAndKs3(p));
        p.RunCase("public-main-ds-signed-ks3-opening",
            () => PilotExtendedCases.LegalDsAndKs3Opening(p));
        p.RunCase("2500-public-sql-services-benchmark",
            () => PilotExtendedCases.RealServicesBenchmark(p, p.SmallContract, 2500));
        p.RunCase("10000-public-sql-services-benchmark",
            () => PilotExtendedCases.RealServicesBenchmark(p, p.LargeContract, 10000));

        p.RunCase("batched-cost-summary-financial-parity", () => PilotCostSummaryCases.Run(p));
        p.RunCase("batched-workspace-navigation-parity", () => PilotWorkspaceNavigationCases.Run(p));
        p.RunCase("sql-catalog-price-history-parity", () => PilotCatalogReadCases.Run(p));

        p.RunCase("estimate-indexed-hierarchy-and-financial-parity",
            () => EstimateHierarchy(p));
        p.RunCase("batched-object-card-projection-parity", () => PilotObjectCardCases.Run(p));
        p.RunCase("streamed-sql-totals-parity", () => PilotStreamedTotalsCases.Run(p));
        p.RunCase("batched-finance-director-parity", () => PilotFinanceBatchCases.Run(p));
        p.RunCase("director-movement-mode-parity", () => PilotDirectorMovementCases.Run(p));
        // Завершающий кейс: удаляет LargeContract через корзину — после всех
        // остальных сценариев, читающих fixture-объекты.
        p.RunCase("bugf01-25-acceptance-undo-replace-trash-procurement",
            () => PilotBugFAcceptanceCases.Run(p));

        // Last owned synthetic case temporarily enables the legal-ID projection on the v28 fixture.
        p.RunCase("agreement-procurement-shipment-document-scope-and-money",
            () => PilotAgreementProcurementCases.Run(p));
        p.RunCase("agreement-estimate-cost-and-stage-financial-scope",
            () => PilotAgreementEstimateCases.Run(p));

        p.RunCase("generic-dbconnection-sql-server-reader-parity", () => PilotSqlReadParityCases.SharedReaders(p));

        p.Skip("full-production-v28-schema-and-migrations",
            "Only a synthetic v28 subset is available in this repository; " +
            "schema_reference.sql is SQLite-oriented and is not runnable SQL Server DDL");
        p.Skip("ks-ds-full-signing-and-accumulated-balances",
            "Synthetic main/DS, KS-3 opening and signing included; original SQL Server full schema, " +
            "actual act creation workflow and golden document totals still unverified");
        p.Skip("procurement-full-financial-and-export-parity",
            "Real receipt, supplier, shipment and Core reader tested; monetary exports " +
            "and supplier requests are owned by other agents");
        p.Skip("public-api-cancellation-mid-flight",
            "Revision cancellation under a held lock and pre-cancelled read APIs are exercised separately; " +
            "mid-result cancellation of every projection and WPF navigation remain unverified");
        p.Skip("physical-disconnect-during-commit",
            "Lost acknowledgement is simulated AFTER real COMMIT; no TCP drop tested");
        p.Skip("actual-wpf-client-relaunch",
            "New .NET process verifies persisted state; WPF window requires Windows acceptance");
    }

    // A separate owned pilot fixture: no shared business document is modified.
    private static void EstimateHierarchy(PilotRunner p)
    {
        var obj = SqlServerWorkspace.CreateObject(p.PilotConnection,
            new ObjectProperties("Estimate hierarchy QA", "", "", "", "", ""), p.Revision());
        var contract = SqlServerWorkspace.CreateEmptyContract(p.PilotConnection, obj,
            new SqlServerWorkspace.NewContractData("kp", "QA-HIERARCHY", "", "Hierarchy QA",
                null, null), p.Revision());
        using var conn = p.Conn();
        p.RequireOwned(conn);
        PilotRunner.Execute(conn, "UPDATE dbo.contracts SET smr_mode=N'systems', form=N'' WHERE id=@id",
            ("@id", contract));

        long Section(string name, int order, long? parent = null, int smr = 0) =>
            PilotRunner.Long(conn,
                "INSERT dbo.systems(contract_id,name,[order],parent_id,smr_amount,heading,source_num) " +
                "OUTPUT inserted.id VALUES(@doc,@name,@order,@parent,@smr,N'',N'')",
                ("@doc", contract), ("@name", name), ("@order", order),
                ("@parent", (object?)parent ?? DBNull.Value), ("@smr", smr));
        long Position(long system, string name, int order, int price, long? parent = null,
            bool outside = false) => PilotRunner.Long(conn,
                "INSERT dbo.positions(system_id,parent_id,name,[order],qty,price,out_of_kp) " +
                "OUTPUT inserted.id VALUES(@system,@parent,@name,@order,1,@price,@outside)",
                ("@system", system), ("@parent", (object?)parent ?? DBNull.Value),
                ("@name", name), ("@order", order), ("@price", price), ("@outside", outside));

        var root = Section("П1", 10);
        var other = Section("В1", 0);
        var sub = Section("П1.1", 5, root, 40);
        var sub2 = Section("П1.2", 5, root, 5);
        var parent = Position(root, "Установка", 2, 100);
        var component = Position(root, "Привод", -1, 999, parent);
        var extra = Position(root, "Вне КП", 0, 777, outside: true);
        var item = Position(sub, "Клапан", 0, 50);
        var item2 = Position(sub2, "Датчик", 0, 25);
        var otherItem = Position(other, "Решётка", 0, 20);

        var estimate = EstimateReader.Load(conn, checked((int)contract));
        var asyncEstimate = EstimateReader.LoadSqlAsync(conn, checked((int)contract),
            CancellationToken.None).GetAwaiter().GetResult();

        PilotRunner.Check(estimate.Rows.Select(r => r.Name).SequenceEqual(new[]
        {
            "В1", "Решётка", "П1", "Вне КП", "Установка", "Привод", "П1.1",
            "Клапан", "П1.2", "Датчик"
        }), "Hierarchy order, tied subsystem order or component placement changed");
        PilotRunner.Check(estimate.Rows.Select(r => r.Level).SequenceEqual(
            new[] { 0, 1, 0, 1, 1, 2, 1, 2, 1, 2 }), "Hierarchy depth changed");
        PilotRunner.Check(estimate.Rows.Select(r => r.Num).SequenceEqual(
            new[] { "1", "2", "3", "", "4", "", "5", "6", "7", "8" }),
            "Display numbering changed");
        PilotRunner.Check(estimate.Rows.Select(r => r.SortKey).SequenceEqual(Enumerable.Range(0, 10)) &&
            estimate.PositionsInOrder.Select(r => (long)r.Id).SequenceEqual(
                new[] { otherItem, extra, parent, component, item, item2 }),
            "Sort keys or ordered position IDs changed");
        PilotRunner.Check(estimate.Rows.Where(r => r.IsSystem).Select(r => r.Amount)
            .SequenceEqual(new[] { 20m, 175m, 50m, 25m }) &&
            estimate.Rows.Single(r => r.IsSystem && r.SystemId == root).Note ==
                $"СМР раздела {GmcSmeta.Core.Money.Format(45m)}" &&
            estimate.Totals.Materials == 195m,
            "Section amounts, SMR note or document material total changed");
        PilotRunner.Check(estimate.Rows.SequenceEqual(asyncEstimate.Rows) &&
            estimate.PositionsInOrder.SequenceEqual(asyncEstimate.PositionsInOrder) &&
            estimate.Totals == asyncEstimate.Totals,
            "Synchronous and asynchronous estimate projections diverged");
    }

    private static void CreateWorkspace(PilotRunner p)
    {
        using (var conn = p.Conn()) p.RequireOwned(conn);
        p.ObjectId = SqlServerWorkspace.CreateObject(p.PilotConnection,
            new ObjectProperties("Synthetic E2E", "", "", "", "", ""), p.Revision());
        p.SmallContract = SqlServerWorkspace.CreateEmptyContract(p.PilotConnection, p.ObjectId,
            new SqlServerWorkspace.NewContractData("kp", "QA-2500", "", "QA 2500 rows",
                null, null), p.Revision());
        p.LargeContract = SqlServerWorkspace.CreateEmptyContract(p.PilotConnection, p.ObjectId,
            new SqlServerWorkspace.NewContractData("kp", "QA-10000", "", "QA 10000 rows",
                null, null), p.Revision());
        var small = SqlServerDatabase.AddSection(p.PilotConnection, p.SmallContract,
            "S-2500", false, null, p.Revision());
        var large = SqlServerDatabase.AddSection(p.PilotConnection, p.LargeContract,
            "S-10000", false, null, p.Revision());
        PilotRunner.Check(small.Saved && small.SystemId.HasValue && large.Saved &&
            large.SystemId.HasValue, "Public AddSection failed");
        p.SmallSystem = small.SystemId.Value;
        p.LargeSystem = large.SystemId.Value;
        var first = SqlServerDatabase.AddPosition(p.PilotConnection, p.SmallContract,
            p.SmallSystem, null, null, p.Revision());
        PilotRunner.Check(first.Saved && first.PositionId.HasValue,
            "Public AddPosition failed");
        p.FirstPosition = first.PositionId.Value;
        var saved = SqlServerDatabase.SaveCell(p.PilotConnection, p.FirstPosition,
            "price", "100", p.Revision());
        PilotRunner.Check(saved.Saved, "First SaveCell failed");
        using var conn2 = p.Conn();
        PilotRunner.Check(SqlServerWorkspace.ReadContract(conn2, p.SmallContract).Id ==
            p.SmallContract, "Public contract reader cannot reopen saved contract");
    }

    private static void FirstPosition(PilotRunner p)
    {
        var contract = SqlServerWorkspace.CreateEmptyContract(p.PilotConnection, p.ObjectId,
            new SqlServerWorkspace.NewContractData("kp", "QA-FIRST", "", "QA first position",
                null, null), p.Revision());
        var revision = p.Revision();
        var result = SqlServerDatabase.AddFirstPosition(p.PilotConnection, contract, revision);
        PilotRunner.Check(result.Saved && result.PositionId.HasValue, result.Error ?? "First position failed");
        using var conn = p.Conn();
        PilotRunner.Check(PilotRunner.Long(conn,
            "SELECT COUNT_BIG(*) FROM dbo.systems WHERE contract_id=@id AND name=N'Новый раздел' AND parent_id IS NULL",
            ("@id", contract)) == 1, "Missing default root section");
        PilotRunner.Check(PilotRunner.Long(conn,
            "SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@id AND p.id=@position",
            ("@id", contract), ("@position", result.PositionId!.Value)) == 1, "Missing first position");
        var current = p.Revision();
        PilotRunner.Check(!SqlServerDatabase.AddFirstPosition(p.PilotConnection, contract, revision).Saved,
            "Stale retry must fail");
        PilotRunner.Check(!SqlServerDatabase.AddFirstPosition(p.PilotConnection, contract, current).Saved,
            "Nonempty estimate must not get another default section");
        PilotRunner.Check(p.Revision() == current && PilotRunner.Long(conn,
            "SELECT COUNT_BIG(*) FROM dbo.systems WHERE contract_id=@id", ("@id", contract)) == 1,
            "Rejected insertion changed document");
    }

    private static void SeedAndRead(PilotRunner p, long system, int desired)
    {
        PilotRunner.Check(system > 0, "Workspace was not prepared");
        using var conn = p.Conn();
        var already = checked((int)PilotRunner.Long(conn,
            "SELECT COUNT_BIG(*) FROM dbo.positions WHERE system_id=@id", ("@id", system)));
        var needed = desired - already;
        PilotRunner.Check(needed > 0, "Unexpected fixture size");
        var data = new DataTable();
        data.Columns.Add("system_id", typeof(long));
        data.Columns.Add("name", typeof(string));
        data.Columns.Add("unit", typeof(string));
        data.Columns.Add("qty", typeof(double));
        data.Columns.Add("price", typeof(double));
        data.Columns.Add("purchase_price", typeof(double));
        data.Columns.Add("work_price", typeof(double));
        data.Columns.Add("order", typeof(int));
        for (var i = 0; i < needed; i++)
            data.Rows.Add(system, "Synthetic QA row " +
                i.ToString(CultureInfo.InvariantCulture), "шт", 2.0d, 100.0d,
                70.0d, 15.0d, already + i);
        var sw = Stopwatch.StartNew();
        using (var copy = new SqlBulkCopy(conn) {
            DestinationTableName = "dbo.positions", BatchSize = 1000, BulkCopyTimeout = 180
        })
        {
            foreach (DataColumn col in data.Columns)
                copy.ColumnMappings.Add(col.ColumnName, col.ColumnName);
            copy.WriteToServer(data);
        }
        sw.Stop();
        p.MetricOne("sql_bulk_fixture_insert", desired, sw.Elapsed.TotalMilliseconds,
            "Synthetic fixture ingestion, not a product API");
        PilotRunner.Check(PilotRunner.Long(conn,
            "SELECT COUNT_BIG(*) FROM dbo.positions WHERE system_id=@id", ("@id", system))
            == desired, "Lost rows during fixture load");

        var samples = new List<double>();
        for (var round = 0; round < 22; round++)
        {
            var timer = Stopwatch.StartNew();
            using var query = new SqlCommand(
                "SELECT id,name,qty,price FROM dbo.positions WHERE system_id=@id " +
                "ORDER BY [order],id", conn);
            query.Parameters.Add("@id", SqlDbType.BigInt).Value = system;
            using var reader = query.ExecuteReader();
            var count = 0;
            while (reader.Read())
            {
                _ = reader.GetInt64(0);
                _ = reader.GetString(1);
                _ = reader.GetDouble(2);
                _ = reader.GetDouble(3);
                count++;
            }
            timer.Stop();
            PilotRunner.Check(count == desired, "Incorrect SQL SELECT row count");
            if (round > 0) samples.Add(timer.Elapsed.TotalMilliseconds);
        }
        p.MetricSamples("sql_read_positions", desired, samples,
            "21 warm-cache SQL reader samples; excludes WPF and EstimateReader.Load");
    }

    private static void Concurrency(PilotRunner p)
    {
        var revision = p.Revision();
        using var gate = new ManualResetEventSlim(false);
        var a = Task.Run(() => {
            gate.Wait();
            return SqlServerDatabase.SaveCell(p.PilotConnection, p.FirstPosition,
                "price", "311", revision);
        });
        var b = Task.Run(() => {
            gate.Wait();
            return SqlServerDatabase.SaveCell(p.PilotConnection, p.FirstPosition,
                "price", "322", revision);
        });
        gate.Set();
        Task.WaitAll(a, b);
        PilotRunner.Check(a.Result.Saved != b.Result.Saved,
            "Both writers committed or both writers failed");
        PilotRunner.Check(p.Revision() != revision, "No persisted revision after race");
        using var conn = p.Conn();
        var winner = a.Result.Saved ? 311.0d : 322.0d;
        PilotRunner.Check(PilotRunner.Double(conn,
            "SELECT price FROM dbo.positions WHERE id=@id", ("@id", p.FirstPosition))
            == winner, "Database does not contain winning client's price");
    }

    private static void SignedActs(PilotRunner p)
    {
        using (var conn = p.Conn())
        {
            var signed = PilotRunner.Long(conn,
                "INSERT dbo.acts(contract_id,number,signed) OUTPUT INSERTED.id " +
                "VALUES(@id,N'S',1)", ("@id", p.SmallContract));
            var unsigned = PilotRunner.Long(conn,
                "INSERT dbo.acts(contract_id,number,signed) OUTPUT INSERTED.id " +
                "VALUES(@id,N'U',0)", ("@id", p.SmallContract));
            foreach (var id in new[] { signed, unsigned })
                PilotRunner.Execute(conn,
                    "INSERT dbo.act_lines(act_id,position_id,qty,price,work_price) " +
                    "VALUES(@act,@pos,1,100,10)",
                    ("@act", id), ("@pos", p.FirstPosition));
        }
        var saved = SqlServerDatabase.SaveCell(p.PilotConnection, p.FirstPosition,
            "price", "450", p.Revision());
        PilotRunner.Check(saved.Saved, "Unlocked contract was not editable");
        using var check = p.Conn();
        var purchase = PilotRunner.Double(check,
            "SELECT ISNULL(purchase_price,-1) FROM dbo.positions WHERE id=@id",
            ("@id", p.FirstPosition));
        PilotRunner.Check(PilotRunner.Double(check,
            "SELECT price FROM dbo.act_lines WHERE position_id=@id AND " +
            "act_id IN (SELECT id FROM dbo.acts WHERE signed=1)",
            ("@id", p.FirstPosition)) == 100, "Signed act-line price overwritten");
        PilotRunner.Check(PilotRunner.Double(check,
            "SELECT price FROM dbo.act_lines WHERE position_id=@id AND " +
            "act_id IN (SELECT id FROM dbo.acts WHERE signed=0)",
            ("@id", p.FirstPosition)) == 450, "Unsigned act-line price not synced");
        PilotRunner.Execute(check, "UPDATE dbo.contracts SET locked=1 WHERE id=@id",
            ("@id", p.SmallContract));
        try
        {
            var revision = p.Revision();
            var rejected = SqlServerDatabase.SaveCell(p.PilotConnection,
                p.FirstPosition, "price", "999", revision);
            PilotRunner.Check(!rejected.Saved && p.Revision() == revision,
                "Locked contract allowed a revised price");
            PilotRunner.Check(PilotRunner.Double(check,
                "SELECT price FROM dbo.positions WHERE id=@id",
                ("@id", p.FirstPosition)) == 450, "Locked contract price was mutated");
            PilotRunner.Check(PilotRunner.Double(check,
                "SELECT ISNULL(purchase_price,-1) FROM dbo.positions WHERE id=@id",
                ("@id", p.FirstPosition)) == purchase,
                "Previously stored purchase price was mutated");
        }
        finally
        {
            PilotRunner.Execute(check, "UPDATE dbo.contracts SET locked=0 WHERE id=@id",
                ("@id", p.SmallContract));
        }
    }

    private static void Rollback(PilotRunner p) => PilotFaultWriteEvidence.Rollback(p);

    private static void UnknownCommit(PilotRunner p) => PilotFaultWriteEvidence.UnknownCommit(p);

    private static void Stage(PilotRunner p)
    {
        var stage = SqlServerStages.CreateStage(p.PilotConnection, p.SmallContract,
            p.Revision());
        using var conn = p.Conn();
        PilotRunner.Check(SqlServerStages.StagesOf(conn, p.SmallContract)
            .Any(x => x.Id == stage), "Public stage disappeared on connection reopen");

        // A separate owned document exercises a rest refresh across two field
        // batches without changing quantities or recreating row identities.
        var cs = p.PilotConnection;
        var full = SqlServerWorkspace.CreateEmptyContract(cs, p.ObjectId,
            new SqlServerWorkspace.NewContractData("kp", "QA-REST-BATCH", "", "QA rest batch", null, null), p.Revision());
        var system = SqlServerDatabase.AddSection(cs, full, "QA rest", false, null, p.Revision()).SystemId!.Value;
        var source = SqlServerDatabase.AddPosition(cs, full, system, null, null, p.Revision()).PositionId!.Value;
        PilotRunner.Check(SqlServerDatabase.SaveCell(cs, source, "qty", "4", p.Revision()).Saved, "Rest seed quantity");
        var remainder = SqlServerStages.CreateRest(cs, full, p.Revision());
        var restSystem = PilotRunner.Long(conn, "SELECT id FROM dbo.systems WHERE contract_id=@id", ("@id", remainder));
        PilotRunner.Execute(conn, """
            ;WITH n AS(SELECT TOP(256) ROW_NUMBER() OVER(ORDER BY (SELECT NULL)) i
                FROM sys.all_objects a CROSS JOIN sys.all_objects b)
            INSERT dbo.positions(system_id,name,qty,price,[order])
            SELECT @system,N'Before batch',4,7,i FROM n;
            INSERT dbo.positions(system_id,stage_src,name,qty,price,[order])
            SELECT @rest,p.id,p.name,p.qty,p.price,p.[order]
            FROM dbo.positions p WHERE p.system_id=@system AND p.id<>@source;
            """, ("@system", system), ("@rest", restSystem), ("@source", source));
        List<(long Id, long Source)> Identities()
        {
            using var cmd = new SqlCommand("SELECT id,stage_src FROM dbo.positions WHERE system_id=@id ORDER BY id", conn);
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = restSystem;
            using var reader = cmd.ExecuteReader();
            var result = new List<(long, long)>();
            while (reader.Read()) result.Add((SqlInteger.ReadInt64(reader, 0), SqlInteger.ReadInt64(reader, 1)));
            return result;
        }
        var identities = Identities();
        PilotRunner.Check(identities.Count == 257, "Rest identity fixture");
        PilotRunner.Execute(conn, "UPDATE dbo.positions SET name=N'Before batch',note=N'Before note' WHERE system_id=@id", ("@id", restSystem));
        PilotRunner.Execute(conn, "UPDATE dbo.positions SET name=N'After batch',note=N'Exact rest note' WHERE system_id=@id", ("@id", system));
        var changed = SqlServerStages.SyncRest(cs, full, p.Revision());
        PilotRunner.Check(changed == 257 && PilotRunner.Long(conn,
            "SELECT COUNT_BIG(*) FROM dbo.positions WHERE system_id=@id AND name=N'After batch' AND note=N'Exact rest note' AND qty=4", ("@id", restSystem)) == 257,
            "Rest field batch across 250-row boundary");
        PilotRunner.Check(identities.SequenceEqual(Identities()),
            "Rest field synchronization replaced identities");
        PilotRunner.Check(SqlServerStages.SyncRest(cs, full, p.Revision()) == 0, "Rest unchanged field batch should be a no-op");

        // A separate owned document avoids touching the 257-row rest fixture.
        var childFull = SqlServerWorkspace.CreateEmptyContract(cs, p.ObjectId,
            new SqlServerWorkspace.NewContractData("kp", "QA-STAGE-CHILDREN", "", "QA stage children", null, null), p.Revision());
        var childSystem = SqlServerDatabase.AddSection(cs, childFull, "QA components", false, null, p.Revision()).SystemId!.Value;
        var parent = SqlServerDatabase.AddPosition(cs, childFull, childSystem, null, null, p.Revision()).PositionId!.Value;
        PilotRunner.Check(SqlServerDatabase.SaveCell(cs, parent, "qty", "4", p.Revision()).Saved, "Stage child source qty");
        PilotRunner.Check(SqlServerDatabase.SaveCell(cs, parent, "price", "100", p.Revision()).Saved, "Stage child source price");
        PilotRunner.Execute(conn, """
            ;WITH n AS(SELECT TOP(129) ROW_NUMBER() OVER(ORDER BY (SELECT NULL)) i
                FROM sys.all_objects a CROSS JOIN sys.all_objects b)
            INSERT dbo.positions(system_id,parent_id,name,qty,price,formulas,[order])
            SELECT @system,@parent,N'QA component',3,0,N'{"qty":"=1+2","price":"=0"}',i FROM n;
            UPDATE dbo.contracts SET smr_mode=N'sum',smr_amount=200,transport_amount=40,pnr_amount=20 WHERE id=@full;
            """, ("@system", childSystem), ("@parent", parent), ("@full", childFull));
        var childStage = SqlServerStages.CreateStage(cs, childFull, p.Revision());
        PilotRunner.Check(SqlServerStages.SetStageQty(cs, childStage, parent, 1m, p.Revision()).Saved, "Initial stage components");
        var stageParent = PilotRunner.Long(conn, """
            SELECT p.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
            WHERE sy.contract_id=@stage AND p.stage_src=@source AND p.parent_id IS NULL
            """, ("@stage", childStage), ("@source", parent));
        List<long> ComponentIds()
        {
            using var cmd = new SqlCommand("SELECT id FROM dbo.positions WHERE parent_id=@id ORDER BY id", conn);
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = stageParent;
            using var reader = cmd.ExecuteReader();
            var ids = new List<long>();
            while (reader.Read()) ids.Add(SqlInteger.ReadInt64(reader, 0));
            return ids;
        }
        var componentIds = ComponentIds();
        PilotRunner.Check(componentIds.Count == 129, "Initial component cardinality");
        PilotRunner.Check(SqlServerStages.SetStageQty(cs, childStage, parent, 2m, p.Revision()).Saved, "Stage child batch update");
        PilotRunner.Check(componentIds.SequenceEqual(ComponentIds()) && PilotRunner.Long(conn, """
            SELECT COUNT_BIG(*) FROM dbo.positions WHERE parent_id=@id AND qty=1.5
                AND JSON_VALUE(formulas,'$.qty') IS NULL AND JSON_VALUE(formulas,'$.price')=N'=0'
            """, ("@id", stageParent)) == 129, "Stage component identity, scaling or formula mismatch");
        PilotRunner.Check(PilotRunner.Long(conn, """
            SELECT COUNT_BIG(*) FROM dbo.contracts WHERE id=@id AND smr_amount=100 AND transport_amount=20 AND pnr_amount=10
            """, ("@id", childStage)) == 1, "Stage material share and money mismatch");
        PilotRunner.Check(PilotRunner.Long(conn, """
            SELECT COUNT_BIG(*) FROM dbo.positions WHERE parent_id=@id AND qty=3 AND JSON_VALUE(formulas,'$.qty')=N'=1+2'
            """, ("@id", parent)) == 129, "Stage component update modified source");


    }

    private static void StageLinkedPrices(PilotRunner p)
    {
        var cs = p.PilotConnection;
        var full = SqlServerWorkspace.CreateEmptyContract(cs, p.ObjectId,
            new SqlServerWorkspace.NewContractData("kp", "QA-PRICES", "", "QA linked prices",
                null, null), p.Revision());
        var section = SqlServerDatabase.AddSection(cs, full, "Linked prices", false, null, p.Revision());
        PilotRunner.Check(section.Saved && section.SystemId.HasValue, "Could not create source section");
        var system = section.SystemId!.Value;
        long Position(string price)
        {
            var result = SqlServerDatabase.AddPosition(cs, full, system, null, null, p.Revision());
            PilotRunner.Check(result.Saved && result.PositionId.HasValue, "Could not create source position");
            var id = result.PositionId!.Value;
            foreach (var (field, value) in new[] { ("name", "Equal rows"), ("qty", "4"), ("price", price) })
                PilotRunner.Check(SqlServerDatabase.SaveCell(cs, id, field, value, p.Revision()).Saved,
                    "Could not seed source position");
            return id;
        }
        var first = Position("100");
        var second = Position("80");
        // Owned fixture: exercise a shared full-KP system read across both
        // open stages and rest without changing the existing price scenario.
        using (var c = p.Conn())
        {
            p.RequireOwned(c);
            PilotRunner.Execute(c, "UPDATE dbo.contracts SET smr_mode=N'systems' WHERE id=@full; " +
                "UPDATE dbo.systems SET smr_amount=400 WHERE id=@system", ("@full", full), ("@system", system));
        }
        var open = SqlServerStages.CreateStage(cs, full, p.Revision());
        var signed = SqlServerStages.CreateStage(cs, full, p.Revision());
        foreach (var (stage, source) in new[] { (open, first), (open, second), (signed, second) })
            PilotRunner.Check(SqlServerStages.SetStageQty(cs, stage, source, 1, p.Revision()).Saved,
                "Could not allocate stage position");
        PilotRunner.Check(SqlServerWorkspace.SetContractLocked(cs, signed, true, p.Revision()),
            "Could not sign stage");
        var rest = SqlServerStages.CreateRest(cs, full, p.Revision());

        using var readback = p.Conn();
        decimal Price(long stage, long source) => Convert.ToDecimal(PilotRunner.Scalar(readback, """
            SELECT p.price FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
            WHERE s.contract_id=@stage AND p.stage_src=@source
            """, ("@stage", stage), ("@source", source)), CultureInfo.InvariantCulture);
        void AssertPrices(decimal expectedFirst, decimal expectedSecond)
        {
            PilotRunner.Check(Price(open, first) == expectedFirst && Price(rest, first) == expectedFirst &&
                Price(open, second) == expectedSecond && Price(rest, second) == expectedSecond &&
                Price(signed, second) == 80m, "Linked prices or signed snapshot differ on SQL readback");
        }

        PilotRunner.Check(SqlServerDatabase.SaveCell(cs, first, "price", "120", p.Revision()).Saved,
            "Editor price save failed");
        AssertPrices(120m, 80m);
        PilotRunner.Check(SqlServerStages.ReadStageMoney(cs, open).Smr == 100m &&
            SqlServerStages.ReadStageMoney(cs, rest).Smr == 260m &&
            SqlServerStages.ReadStageMoney(cs, signed).Smr == 44.44m,
            "Shared system material read changed proportional or signed SMR");
        var beforePreviewMismatch = p.Revision();
        var wrongPlan = new GmcSmeta.Core.Domain.PriceLikeBatchPlan.Plan(120m, new long[] { long.MaxValue });
        var mismatched = SqlServerPriceLike.SetPriceLike(cs, full, first, "price", beforePreviewMismatch, wrongPlan);
        PilotRunner.Check(!mismatched.Saved && p.Revision() == beforePreviewMismatch,
            "Mismatched menu preview must not change price or revision");
        AssertPrices(120m, 80m);
        var blankPurchase = SqlServerPriceLike.SetPriceLike(cs, full, first, "purchase_price", beforePreviewMismatch);
        PilotRunner.Check(!blankPurchase.Saved && p.Revision() == beforePreviewMismatch,
            "Blank purchase price must not clear other prices");
        var expected = new GmcSmeta.Core.Domain.PriceLikeBatchPlan.Plan(120m, new long[] { second });
        var copied = SqlServerPriceLike.SetPriceLike(cs, full, first, "price", p.Revision(), expected);
        PilotRunner.Check(copied.Saved && copied.Changed == 1, "Copy same price failed");
        AssertPrices(120m, 120m);
        PilotRunner.Check(SqlServerCostSummary.SaveSummaryCells(cs, checked((int)full),
            [(first, "130"), (second, "140")], "price", p.Revision()).Saved, "Summary price save failed");
        AssertPrices(130m, 140m);
        var previous = p.Revision();
        var pasted = SqlServerDatabase.SaveNumericPasteAtomic(cs, full, "price",
            [new(first, 150m), new(second, 160m)], previous);
        PilotRunner.Check(pasted.Saved && pasted.Changed == 2, "Numeric price paste failed");
        AssertPrices(150m, 160m);
        var stale = SqlServerDatabase.SaveNumericPasteAtomic(cs, full, "price", [new(first, 170m)], previous);
        PilotRunner.Check(!stale.Saved && p.Revision() == pasted.Revision, "Stale price paste changed revision");
        AssertPrices(150m, 160m);
        var beforePriceLike = p.Revision();
        var staleLike = SqlServerPriceLike.SetPriceLike(cs, full, first, "price", previous);
        PilotRunner.Check(!staleLike.Saved && staleLike.Changed == 0 && p.Revision() == beforePriceLike,
            "Stale price-like command changed data or revision");
        var signedPosition = PilotRunner.Long(readback, """
            SELECT p.id FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
            WHERE s.contract_id=@stage AND p.stage_src=@source
            """, ("@stage", signed), ("@source", second));
        foreach (var field in new[] { "price", "purchase_price" })
        {
            var denied = SqlServerPriceLike.SetPriceLike(cs, signed, signedPosition, field, beforePriceLike);
            PilotRunner.Check(!denied.Saved && denied.Changed == 0 && p.Revision() == beforePriceLike,
                "Signed stage allowed bulk price-like command: " + field);
        }
        // CTX-020.01 (silent-write r3): persist unlock — снятие блокировки обязано
        // зафиксироваться: contracts.locked=0, meta.rev bumped, change_log пополнен.
        var unlocked = SqlServerWorkspace.SetContractLocked(cs, signed, false, p.Revision());
        PilotRunner.Check(unlocked, "Unlock did not persist");
        PilotRunner.Check(PilotRunner.Long(readback,
            "SELECT COUNT_BIG(*) FROM dbo.contracts WHERE id=@id AND ISNULL(locked,0)=0",
            ("@id", signed)) == 1, "Unlock readback: contract still locked");
        PilotRunner.Check(p.Revision() != beforePriceLike, "Unlock did not bump meta.rev");
        PilotRunner.Check(PilotRunner.Long(readback,
            "SELECT COUNT_BIG(*) FROM dbo.change_log WHERE entity=N'contract' AND entity_id=@id " +
            "AND details LIKE N'%блокировка снята%'",
            ("@id", signed)) >= 1, "Unlock did not append change_log");
        AssertPrices(150m, 160m);

        PilotRunner.Execute(readback, "INSERT dbo.acts(contract_id,number) VALUES(@rest,N'Legacy KS')",
            ("@rest", rest));
        PilotRunner.Check(SqlServerDatabase.SaveCell(cs, first, "price", "180", p.Revision()).Saved,
            "Editor price save failed with legacy KS attached to rest");
        PilotRunner.Check(Price(open, first) == 180m && Price(rest, first) == 150m,
            "A rest document with a legacy KS must keep its price");
        // Mixed parent modes: the original scalar FLOAT sums and the parent
        // half-even rounding must remain distinct from the stage display.
        PilotRunner.Execute(readback, """
            UPDATE dbo.contracts SET smr_mode=N'systems',transport_amount=4 WHERE id=@open;
            UPDATE dbo.contracts SET smr_mode=N'pos',transport_amount=5 WHERE id=@signed;
            UPDATE dbo.contracts SET smr_mode=N'percent',smr_percent=0,transport_amount=6 WHERE id=@rest;
            UPDATE dbo.systems SET smr_amount=1.005 WHERE contract_id=@open;
            UPDATE dbo.positions SET work_price=2.675 WHERE id=@position;
            """, ("@open", open), ("@signed", signed), ("@rest", rest), ("@position", signedPosition));
        SqlServerStages.SetStageTarget(cs, open, 100m, p.Revision(), full);
        PilotRunner.Check(SqlServerStages.ReadStageMoney(cs, open).Smr == 1.005m &&
            SqlServerStages.ReadStageMoney(cs, signed).Smr == 2.68m &&
            PilotRunner.Double(readback, "SELECT smr_amount FROM dbo.contracts WHERE id=@id", ("@id", full)) == 3.68d &&
            PilotRunner.Double(readback, "SELECT transport_amount FROM dbo.contracts WHERE id=@id", ("@id", full)) == 15d,
            "Batched parent SMR sums changed rounding, mode, or transport");
    }

    private static void StageExcelPaste(PilotRunner p)
    {
        var cs = p.PilotConnection;
        var full = SqlServerWorkspace.CreateEmptyContract(cs, p.ObjectId,
            new SqlServerWorkspace.NewContractData("kp", "QA-PASTE", "", "QA stage clipboard",
                null, null), p.Revision());
        var section = SqlServerDatabase.AddSection(cs, full, "В1.5", false, null, p.Revision());
        PilotRunner.Check(section.Saved && section.SystemId.HasValue, "Could not create section");
        var system = section.SystemId!.Value;
        var first = SqlServerDatabase.AddPosition(cs, full, system, null, null, p.Revision());
        PilotRunner.Check(first.Saved && first.PositionId.HasValue, "Could not create anchor");
        var anchor = first.PositionId!.Value;
        PilotRunner.Check(SqlServerDatabase.SaveCell(cs, anchor, "name", "Исходная позиция", p.Revision()).Saved,
            "Could not name anchor");
        PilotRunner.Check(SqlServerDatabase.SaveCell(cs, anchor, "qty", "4", p.Revision()).Saved,
            "Could not set anchor quantity");
        var stage = SqlServerStages.CreateStage(cs, full, p.Revision());
        PilotRunner.Check(SqlServerStages.SetStageQty(cs, stage, anchor, 1, p.Revision()).Saved,
            "Could not allocate stage position");
        var names = Enumerable.Range(1, 8).Select(i => $"Вентиляция — QA {(i + 1) / 2}").ToArray();
        var rows = PastedPositions.Parse(string.Join("\r\n", names));
        var revision = p.Revision();
        var result = SqlServerDatabase.PastePositions(cs, full, system, anchor, rows, revision);
        PilotRunner.Check(result.Saved, "Parent KP clipboard paste failed: " + result.Error);
        using var conn = p.Conn();
        var actual = new List<string>();
        var actualIds = new List<long>();
        using (var cmd = new SqlCommand(
            "SELECT name,id FROM dbo.positions WHERE system_id=@system ORDER BY [order],id", conn))
        {
            cmd.Parameters.Add("@system", SqlDbType.BigInt).Value = system;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                actual.Add(reader.GetString(0));
                actualIds.Add(reader.GetInt64(1));
            }
        }
        PilotRunner.Check(actual.SequenceEqual(new[] { "Исходная позиция" }.Concat(names)),
            "Parent KP clipboard order or count is incorrect");
        PilotRunner.Check(result.InsertedPositionIds.SequenceEqual(actualIds.Skip(1)),
            "Excel receipt did not identify duplicate-named rows by source order");
        var allocated = Convert.ToDecimal(PilotRunner.Scalar(conn, """
            SELECT p.qty FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
            WHERE s.contract_id=@stage AND p.stage_src=@anchor
            """, ("@stage", stage), ("@anchor", anchor)), CultureInfo.InvariantCulture);
        PilotRunner.Check(allocated == 1m, "Paste changed an existing stage allocation");
        PilotRunner.Check(PilotRunner.Long(conn, """
            SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
            WHERE s.contract_id=@stage
            """, ("@stage", stage)) == 1, "Paste unexpectedly inserted positions into the stage");
        var stale = SqlServerDatabase.PastePositions(cs, full, system, anchor, rows, revision);
        PilotRunner.Check(!stale.Saved && stale.InsertedPositionIds.Count == 0 && p.Revision() == result.Revision,
            "Stale clipboard retry changed revision or returned identities");
        PilotRunner.Check(PilotRunner.Long(conn,
            "SELECT COUNT_BIG(*) FROM dbo.positions WHERE system_id=@system",
            ("@system", system)) == 9, "Stale clipboard retry duplicated rows");

        // OUTPUT can report an ID even though an AFTER trigger moved its child.
        // Fail before commit rather than hand Undo a receipt for a broken kit.
        PilotRunner.Execute(conn, """
            CREATE TRIGGER dbo.pilot_clipboard_reparents_child ON dbo.positions AFTER INSERT AS
            BEGIN
                SET NOCOUNT ON;
                UPDATE p SET parent_id=NULL
                FROM dbo.positions p JOIN inserted i ON i.id=p.id
                WHERE i.name=N'QA clipboard receipt fault child' AND i.parent_id IS NOT NULL;
            END
            """);
        try
        {
            var beforeFault = p.Revision();
            var rejected = false;
            try
            {
                SqlServerDatabase.InsertCopiedRows(cs, full, system, actualIds[3],
                    [new CopiedRow("QA clipboard receipt fault root", "шт", 2m, 3m, null, "", "",
                        [new CopiedChild("QA clipboard receipt fault child", "шт", 1m, "")])], beforeFault);
            }
            catch (DBConcurrencyException ex) when (ex.Message.StartsWith(
                "Список ID вставленных строк неполный.", StringComparison.Ordinal))
            {
                rejected = true;
            }
            PilotRunner.Check(rejected && p.Revision() == beforeFault && PilotRunner.Long(conn, """
                SELECT COUNT_BIG(*) FROM dbo.positions
                WHERE system_id=@system AND (name LIKE N'QA clipboard receipt fault %' OR [order]>=9)
                """, ("@system", system)) == 0, "Clipboard accepted fake child relationship or failed to roll back");
        }
        finally { PilotRunner.Execute(conn, "DROP TRIGGER dbo.pilot_clipboard_reparents_child"); }

        // Insert into the middle (not just append). Existing IDs and their
        // display order must survive the fused repack + gap update.
        var copied = SqlServerDatabase.InsertCopiedRows(cs, full, system, actualIds[3],
            [new CopiedRow("QA gap root", "шт", 2m, 3m, null, "", "",
                [new CopiedChild("QA gap child", "шт", 1m, "")])], p.Revision());
        PilotRunner.Check(copied.Saved && copied.InsertedPositionIds.Count == 2, "Middle copy with component failed");
        var middle = SqlServerDatabase.PastePositions(cs, full, system, copied.InsertedPositionIds[1],
            PastedPositions.Parse("QA gap Excel"), copied.Revision);
        PilotRunner.Check(middle.Saved && middle.InsertedPositionIds.Count == 1, "Excel insert after component failed");
        var expectedIds = actualIds.Take(4).Concat(copied.InsertedPositionIds)
            .Concat(middle.InsertedPositionIds).Concat(actualIds.Skip(4)).ToArray();
        using (var read = new SqlCommand("SELECT id,[order] FROM dbo.positions WHERE system_id=@system ORDER BY [order],id", conn))
        {
            read.Parameters.Add("@system", SqlDbType.BigInt).Value = system;
            using var reader = read.ExecuteReader();
            var index = 0;
            while (reader.Read())
            {
                PilotRunner.Check(index < expectedIds.Length && reader.GetInt64(0) == expectedIds[index] &&
                    SqlInteger.ReadInt32(reader, 1) == index, "Fused insertion order or identity mismatch");
                index++;
            }
            PilotRunner.Check(index == expectedIds.Length, "Fused insertion row count mismatch");
        }
        PilotRunner.Check(PilotRunner.Long(conn, "SELECT parent_id FROM dbo.positions WHERE id=@id",
            ("@id", copied.InsertedPositionIds[1])) == copied.InsertedPositionIds[0], "Copied component lost parent");
    }

    private static void LargeParentDelete(PilotRunner p)
    {
        var cs = p.PilotConnection;
        var full = SqlServerWorkspace.CreateEmptyContract(cs, p.ObjectId,
            new SqlServerWorkspace.NewContractData("kp", "QA-DELETE", "", "QA large deletion",
                null, null), p.Revision());
        var section = SqlServerDatabase.AddSection(cs, full, "QA delete", false, null, p.Revision());
        PilotRunner.Check(section.Saved && section.SystemId.HasValue, "Could not create section");
        var system = section.SystemId!.Value;
        var anchor = SqlServerDatabase.AddPosition(cs, full, system, null, null, p.Revision());
        PilotRunner.Check(anchor.Saved && anchor.PositionId.HasValue, "Could not create anchor");
        var source = anchor.PositionId!.Value;
        PilotRunner.Check(SqlServerDatabase.SaveCell(cs, source, "qty", "4", p.Revision()).Saved,
            "Could not set anchor quantity");
        var stage = SqlServerStages.CreateStage(cs, full, p.Revision());
        PilotRunner.Check(SqlServerStages.SetStageQty(cs, stage, source, 1, p.Revision()).Saved,
            "Could not allocate stage anchor");
        var rows = Enumerable.Range(1, 2500)
            .Select(i => new PastedPosition("QA delete item", "шт", 1m, 0m, null, ""))
            .ToArray();
        var pasted = SqlServerDatabase.PastePositions(cs, full, system, source, rows, p.Revision());
        PilotRunner.Check(pasted.Saved, "Could not seed large parent: " + pasted.Error);
        using var conn = p.Conn();
        long Count() => PilotRunner.Long(conn,
            "SELECT COUNT_BIG(*) FROM dbo.positions WHERE system_id=@id", ("@id", system));
        var ids = new List<long>();
        using (var cmd = new SqlCommand(
            "SELECT TOP(3) id FROM dbo.positions WHERE system_id=@system AND id<>@source ORDER BY [order],id", conn))
        {
            cmd.Parameters.Add("@system", SqlDbType.BigInt).Value = system;
            cmd.Parameters.Add("@source", SqlDbType.BigInt).Value = source;
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) ids.Add(reader.GetInt64(0));
        }
        PilotRunner.Check(ids.Count == 3 && Count() == 2501, "Unexpected delete fixture");
        var single = SqlServerDatabase.DeletePositions(cs, full, new[] { ids[0] }, p.Revision());
        PilotRunner.Check(single.Saved && Count() == 2500, "Single delete failed: " + single.Error);
        var batch = SqlServerDatabase.DeletePositions(cs, full, ids.Skip(1).ToArray(), single.Revision);
        PilotRunner.Check(batch.Saved && Count() == 2498, "Batch delete failed: " + batch.Error);
        var stale = SqlServerDatabase.DeletePositions(cs, full, new[] { source }, single.Revision);
        PilotRunner.Check(!stale.Saved && Count() == 2498 && p.Revision() == batch.Revision,
            "Stale deletion modified the document");
        PilotRunner.Check(PilotRunner.Long(conn,
            "SELECT COUNT_BIG(*) FROM dbo.positions WHERE system_id=@id AND id=@source",
            ("@id", system), ("@source", source)) == 1, "Unselected stage anchor disappeared");
        var qty = Convert.ToDecimal(PilotRunner.Scalar(conn, """
            SELECT p.qty FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
            WHERE s.contract_id=@stage AND p.stage_src=@source
            """, ("@stage", stage), ("@source", source)), CultureInfo.InvariantCulture);
        PilotRunner.Check(qty == 1m, "Deletion changed unrelated stage allocation");
        PilotRunner.Check(PilotRunner.Long(conn, """
            SELECT COUNT_BIG(*) FROM (
                SELECT [order],ROW_NUMBER() OVER(ORDER BY [order],id)-1 AS expected
                FROM dbo.positions WHERE system_id=@system
            ) q WHERE q.[order]<>q.expected
            """, ("@system", system)) == 0, "Remaining order was not compacted");

        var many = new List<long>();
        using (var cmd = new SqlCommand(
            "SELECT TOP(257) id FROM dbo.positions WHERE system_id=@system AND id<>@source ORDER BY [order],id", conn))
        {
            cmd.Parameters.Add("@system", SqlDbType.BigInt).Value = system;
            cmd.Parameters.Add("@source", SqlDbType.BigInt).Value = source;
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) many.Add(SqlInteger.ReadInt64(reader, 0));
        }
        PilotRunner.Check(many.Count == 257, "Multi-chunk delete selection");
        // Invalid hierarchy in an affected section, even outside the deletion
        // selection, must reject rather than silently compacting corrupt rows.
        // Restore the synthetic fixture immediately after the refused attempt.
        var malformed = many[1];
        var oldParent = PilotRunner.Scalar(conn, "SELECT parent_id FROM dbo.positions WHERE id=@id", ("@id", malformed));
        PilotRunner.Check(oldParent is null or DBNull, "Expected root for hierarchy probe");
        PilotRunner.Execute(conn, "UPDATE dbo.positions SET parent_id=id WHERE id=@id", ("@id", malformed));
        try
        {
            var invalidRevision = p.Revision();
            var invalidRejected = false;
            try { _ = SqlServerDatabase.DeletePositions(cs, full, [many[0]], invalidRevision); }
            catch (InvalidOperationException) { invalidRejected = true; }
            PilotRunner.Check(invalidRejected && Count() == 2498 && p.Revision() == invalidRevision,
                "Invalid unselected hierarchy rejects entire deletion");
        }
        finally
        {
            PilotRunner.Execute(conn, "UPDATE dbo.positions SET parent_id=NULL WHERE id=@id", ("@id", malformed));
        }
        var auditBefore = PilotRunner.Long(conn,
            "SELECT COUNT_BIG(*) FROM dbo.change_log WHERE contract_id=@id AND entity=N'position' AND action=N'delete'", ("@id", full));
        var beforeReject = p.Revision();
        var blocked = SqlServerDatabase.DeletePositions(cs, full, many.Append(source).ToArray(), beforeReject);
        PilotRunner.Check(!blocked.Saved && Count() == 2498 && p.Revision() == beforeReject,
            "Linked stage row rejects complete large selection");
        var manyDeleted = SqlServerDatabase.DeletePositions(cs, full, many, beforeReject);
        PilotRunner.Check(manyDeleted.Saved && Count() == 2241 && p.Revision() == manyDeleted.Revision,
            "Multi-chunk selection deleted");
        PilotRunner.Check(PilotRunner.Long(conn,
            "SELECT COUNT_BIG(*) FROM dbo.change_log WHERE contract_id=@id AND entity=N'position' AND action=N'delete'", ("@id", full)) == auditBefore + 257,
            "Exactly one audit per explicit selection across chunks");
        PilotRunner.Check(PilotRunner.Long(conn,
            "SELECT COUNT_BIG(*) FROM dbo.positions WHERE id=@source", ("@source", source)) == 1,
            "Linked stage anchor survives bulk delete");

        // Force a terminal refusal after ordinary DML, audit and revision
        // updates. The SQL result must be a definitive refusal, not an
        // unknown COMMIT. The injected link is part of the same rollback.
        var victim = SqlServerDatabase.AddPosition(cs, full, system, null, null, p.Revision());
        PilotRunner.Check(victim.Saved && victim.PositionId is > 0, "Create terminal bulk delete fixture");
        var victimId = victim.PositionId!.Value;
        var terminalRevision = p.Revision();
        PilotRunner.Execute(conn, $"""
            CREATE TRIGGER dbo.pilot_bulk_delete_restores_link ON dbo.change_log AFTER INSERT AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS (SELECT 1 FROM inserted WHERE contract_id={full} AND entity=N'position' AND entity_id={victimId} AND action=N'delete')
                    UPDATE dbo.positions SET stage_src={victimId} WHERE id={source};
            END
            """);
        try
        {
            var refusal = SqlServerDatabase.DeletePositions(cs, full, [victimId], terminalRevision);
            PilotRunner.Check(!refusal.Saved && refusal.Revision == terminalRevision && p.Revision() == terminalRevision,
                "Terminal bulk-delete mismatch must return a negative receipt at the original revision");
            PilotRunner.Check(Count() == 2242 && PilotRunner.Long(conn,
                "SELECT COUNT_BIG(*) FROM dbo.positions WHERE id=@victim OR (id=@source AND stage_src IS NULL)",
                ("@victim", victimId), ("@source", source)) == 2,
                "Terminal refusal rolls back the victim deletion and the injected link");
            PilotRunner.Check(PilotRunner.Long(conn,
                "SELECT COUNT_BIG(*) FROM dbo.change_log WHERE contract_id=@full AND entity=N'position' AND entity_id=@victim AND action=N'delete'",
                ("@full", full), ("@victim", victimId)) == 0, "Terminal refusal rolls back the audit");
        }
        finally
        {
            PilotRunner.Execute(conn, "DROP TRIGGER dbo.pilot_bulk_delete_restores_link");
        }
    }

    private static void WorkPrices(PilotRunner p) => PilotBatchWriteEvidence.Run(p);

    private static void WriteLatencies(PilotRunner p)
    {
        var timings = new List<double>();
        const int runs = 30;
        const string operation = "public_save_cell";
        // An independent physical connection for every readback; never use a
        // mutable office fixture or retry an ambiguous write.
        var readbackCs = new SqlConnectionStringBuilder(p.PilotConnection) { Pooling = false }.ConnectionString;
        for (var i = 0; i <= runs; i++)
        {
            var revision = p.Revision(); // Explicitly outside the timed save.
            PilotRunner.Check(!string.IsNullOrWhiteSpace(revision), "Missing write revision");
            var marker = "perf-write-" + Guid.NewGuid().ToString("N");
            var started = Stopwatch.GetTimestamp();
            long? finished = null, readbackStarted = null, readbackFinished = null;
            bool acknowledged = false, verified = false;
            var phase = "save";
            try
            {
                var result = SqlServerDatabase.SaveCell(p.PilotConnection, p.FirstPosition,
                    "note", marker, revision);
                finished = Stopwatch.GetTimestamp();
                acknowledged = result.Saved;
                PilotRunner.Check(acknowledged && !string.IsNullOrWhiteSpace(result.Revision) &&
                    result.Revision != revision, "Public SaveCell failed or did not advance revision");
                phase = "readback";
                readbackStarted = Stopwatch.GetTimestamp();
                using (var independent = SqlServerDatabase.Open(readbackCs))
                {
                    p.RequireOwned(independent);
                    var value = PilotRunner.Text(independent, "SELECT note FROM dbo.positions WHERE id=@id",
                        ("@id", p.FirstPosition));
                    var entries = PilotRunner.Long(independent,
                        "SELECT COUNT_BIG(*) FROM dbo.change_log WHERE entity=N'position' " +
                        "AND entity_id=@id AND details LIKE @marker",
                        ("@id", p.FirstPosition), ("@marker", "%" + marker + "%"));
                    verified = value == marker && SqlServerDatabase.Revision(independent) == result.Revision &&
                        entries == 1;
                }
                readbackFinished = Stopwatch.GetTimestamp();
                PilotRunner.Check(verified, "Independent write/readback or single journal entry mismatch");
                p.RecordWriteEvidence(operation, i, i == 0 ? "WARMUP" : "OK", "complete",
                    started, finished.Value, readbackStarted, readbackFinished, acknowledged, verified, "");
                if (i > 0) timings.Add((finished.Value - started) * 1000d / Stopwatch.Frequency);
            }
            catch (Exception ex)
            {
                var stopped = Stopwatch.GetTimestamp();
                var status = ex is OperationCanceledException ? "CANCELLED" :
                    ex is TimeoutException or SqlException { Number: -2 } ? "TIMEOUT" : "FAIL";
                p.RecordWriteEvidence(operation, i, status, phase, started, finished ?? stopped,
                    readbackStarted, readbackStarted is null ? null : readbackFinished ?? stopped,
                    acknowledged, verified, ex.GetType().Name);
                throw;
            }
        }
        p.MetricSamples(operation, 1, timings,
            "30 measured writes after warmup; API return includes COMMIT acknowledgement, revision lookup and independent readback excluded; raw readback timing recorded separately");
    }
}
