using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class SqlProcurementSupplierChecks
{
    internal static string[] Run(string cs, Guid epoch, Guid session, int document, long a, long b)
    {
        using var conn = new SqlConnection(cs);
        conn.Open();
        using (var register = new SqlCommand("""
            INSERT dbo.gmc_write_adapters VALUES (N'supplier_fixture',2,1),
                (N'procurement_stage',2,1),(N'procurement_stage_history',2,1),
                (N'procurement_supplier_id',2,1),(N'procurement_supplier_id_history',2,1)
            """, conn)) register.ExecuteNonQuery();
        var outcomes = new List<string>();
        var peer = Guid.NewGuid();
        var day = new DateTime(2026, 12, 13);
        void Pass(string name) { outcomes.Add(name); Console.WriteLine("PASS " + name); }
        SqlProcurementFieldOriginal Read(long id, SqlProcurementField field) =>
            SqlProcurementFieldOriginal.ReadOriginals(cs, [(document, id)], field).Single();
        SqlProcurementFieldCommand Create(long id, SqlProcurementField field, string input, Guid? actor = null) =>
            SqlProcurementFieldCommand.Create(Read(id, field), Guid.NewGuid(), actor ?? session, input, day);
        SqlWriteExecutionResult Execute(SqlProcurementFieldCommand command) =>
            SqlWriteExecutor.Execute(cs, command.Intent, command);
        SqlWriteExecutionResult Applied(SqlWriteExecutionResult result)
        {
            if (result.State != SqlWriteExecutionState.ConfirmedApplied)
                throw new Exception("Supplier/stage command failed: " + result.ErrorType + "/" + result.SqlErrorNumber);
            return result;
        }
        var shopName = "Цех S1 " + Guid.NewGuid().ToString("N");
        var buyName = "Поставщик S1 " + Guid.NewGuid().ToString("N");
        long Seed(string name, long marker)
        {
            var intent = new SqlWriteIntent(Guid.NewGuid(), peer, "supplier_fixture",
                [new(new(SqlWriteEntity.Position, marker, "supplier_fixture"), SqlWriteValue.From(null), SqlWriteValue.From(name))],
                protocolEpoch: epoch);
            Applied(SqlWriteExecutor.Execute(cs, intent, new DirectoryFixture()));
            using var query = new SqlCommand("SELECT id FROM dbo.suppliers WHERE name=@name", conn);
            query.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = name;
            return SqlInteger.RequireInt64(query.ExecuteScalar());
        }
        var shop = Seed(shopName, a);
        var buy = Seed(buyName, b);
        SqlProcurementFieldCommand Assign(long[] ids, long? supplier)
        {
            using var snapshot = conn.BeginTransaction(IsolationLevel.Snapshot);
            var originals = SqlProcurementFieldOriginal.ReadOriginals(conn, snapshot, ids.Select(i => ((long)document, i)), SqlProcurementField.Supplier);
            var choice = supplier is long id ? SqlSupplierChoice.Capture(conn, snapshot, id) : null;
            snapshot.Commit();
            return SqlProcurementFieldCommand.AssignSupplier(originals, Guid.NewGuid(), session, choice, Guid.NewGuid());
        }
        void ExpectSupplier(long id, long? supplier, string source)
        {
            var original = Read(id, SqlProcurementField.Supplier);
            if (!original.Value.Equals(SqlWriteValue.From(supplier)) || !Equals(original.Companion?.Value, source))
                throw new Exception("Unexpected supplier or source.");
        }
        var initial = Read(a, SqlProcurementField.Supplier);
        var assignment = Assign([a, b], shop);
        var ack = Applied(Execute(assignment));
        ExpectSupplier(a, shop, "shop");
        ExpectSupplier(b, shop, "shop");
        if (ack.Receipt?.Changes.Count != 4) throw new Exception("Supplier group missing exact source evidence.");
        Applied(Execute(Create(a, SqlProcurementField.Note, "peer supplier note", peer)));
        Applied(Execute(assignment.CreateInverse(session, ack, Guid.NewGuid())));
        ExpectSupplier(a, (long?)initial.Value.Value, (string)initial.Companion!.Value!);
        if (!Equals(Read(a, SqlProcurementField.Note).Value.Value, "peer supplier note"))
            throw new Exception("Supplier undo restored a peer note.");
        Pass("procurement_supplier_group_and_inverse_own_only_supplier_and_source");

        Applied(Execute(Assign([a], buy)));
        var stage = Create(a, SqlProcurementField.Stage, "shop_queued");
        var stageAck = Applied(Execute(stage));
        ExpectSupplier(a, buy, "shop");
        if (!Equals(Read(a, SqlProcurementField.Stage).Value.Value, "shop_queued") ||
            stageAck.Receipt?.Changes.Count != 2)
            throw new Exception("Stage transition lost source evidence.");
        Applied(Execute(stage.CreateInverse(session, stageAck, Guid.NewGuid())));
        ExpectSupplier(a, buy, "buy");
        var staleStage = Create(a, SqlProcurementField.Stage, "paid");
        Applied(Execute(Assign([a], shop)));
        var refused = Execute(staleStage);
        if (refused.State != SqlWriteExecutionState.Rejected || refused.Conflict is not null)
            throw new Exception("Changed source did not stop stale stage.");
        Applied(Execute(Assign([a], null)));
        ExpectSupplier(a, null, "shop");
        Pass("procurement_stage_source_and_supplier_clear_preserve_legacy_rules");

        var staleChoice = Assign([a], buy);
        var rename = new SqlWriteIntent(Guid.NewGuid(), peer, "supplier_fixture",
            [new(new(SqlWriteEntity.Supplier, buy, "name"), SqlWriteValue.From(buyName), SqlWriteValue.From(buyName + " renamed"))],
            protocolEpoch: epoch);
        Applied(SqlWriteExecutor.Execute(cs, rename, new DirectoryFixture()));
        if (Execute(staleChoice).State != SqlWriteExecutionState.Rejected)
            throw new Exception("Renamed supplier choice accepted.");
        ExpectSupplier(a, null, "shop");
        Pass("procurement_supplier_renamed_after_selection_rejects_stale_assignment");

        SqlProcurementFeedBootstrap bootstrap;
        using (var snapshot = conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            bootstrap = SqlProcurementFeedBootstrap.Capture(conn, snapshot, document, [a], SqlPositionFeedFields.ProcurementAll);
            snapshot.Commit();
        }
        if (bootstrap.Originals.Count != 7 || bootstrap.Originals.Select(o => o.ProcurementId).Distinct().Count() != 1)
            throw new Exception("Procurement bootstrap did not capture complete bounded fields and ID.");
        var procurementId = bootstrap.Originals[0].ProcurementId;
        var gate = new SqlNoteFeedPublicationGate(bootstrap.View, bootstrap.Cursor);
        gate.SetPending(a, SqlPositionFeedFields.ProcurementNote, true);
        Applied(Execute(Create(a, SqlProcurementField.FactCost, "91,25", peer)));
        Applied(Execute(Create(a, SqlProcurementField.InvoiceRef, "new invoice", peer)));
        Applied(Execute(Create(b, SqlProcurementField.FactCost, "91,25", peer)));
        SqlNoteFeedRefreshResult Refresh()
        {
            var ticket = gate.TryBegin() ?? throw new Exception("Missing procurement ticket.");
            using var snapshot = conn.BeginTransaction(IsolationLevel.Snapshot);
            var result = SqlNoteFeedReadback.Read(conn, snapshot, ticket);
            snapshot.Commit();
            return result;
        }
        var result = Refresh();
        if (result.State != SqlNoteFeedRefreshState.Ready || result.ProcurementOriginals.Count != 2 ||
            result.ProcurementOriginals.Any(o => o.ProcurementId != procurementId) ||
            !result.ProcurementOriginals.Any(o => o.Field == SqlProcurementField.FactCost && Equals(o.Value.Value, 91.25d)) ||
            !result.ProcurementOriginals.Any(o => o.Field == SqlProcurementField.InvoiceRef && Equals(o.Value.Value, "new invoice")) ||
            !gate.ConfirmPublished(result))
            throw new Exception("Procurement scoped refresh did not coalesce independent fields.");
        Applied(Execute(Create(a, SqlProcurementField.Note, "peer pending note", peer)));
        var deferred = Refresh();
        if (deferred.State != SqlNoteFeedRefreshState.DeferredPendingInput || !gate.Reject(deferred))
            throw new Exception("Pending procurement note was not protected.");
        gate.SetPending(a, SqlPositionFeedFields.ProcurementNote, false);
        var retry = Refresh();
        if (retry.State != SqlNoteFeedRefreshState.Ready || retry.ProcurementOriginals.Count != 1 ||
            !Equals(retry.ProcurementOriginals[0].Value.Value, "peer pending note") || !gate.ConfirmPublished(retry))
            throw new Exception("Deferred procurement read was lost.");
        gate.Close();
        Pass("procurement_feed_coalesces_actual_ids_and_replays_pending_note");

        var large = SqlProcurementFeedBootstrap.CaptureLargeAsync(cs, document, [b, a],
            SqlPositionFeedFields.ProcurementAll).GetAwaiter().GetResult();
        if (large.Originals.Count != 14 ||
            !large.Originals.Select(o => o.PositionId).Distinct().SequenceEqual(new[] { b, a }) ||
            large.Originals.Select(o => o.ProcurementId).Distinct().Count() != 2 ||
            large.Originals.Any(o => o.ProtocolEpoch != large.Cursor.ProtocolEpoch))
            throw new Exception("Large procurement entry point lost identity or field groups.");
        Pass("procurement_large_bootstrap_entry_point_preserves_exact_map_and_fields");

        var financial = SqlFinancialArticleSnapshot.CaptureAsync(cs, document, includePlanningRows: true).GetAwaiter().GetResult();
        var financialGate = new SqlNoteFeedPublicationGate(financial.View, financial.Cursor);
        if (financial.View.FinancialProcurements?.GetValueOrDefault(procurementId) != a)
            throw new Exception("Financial bootstrap lost actual procurement identity.");
        void CompareFinancial()
        {
            var full = SqlServerCostTotals.SummaryAndTotals(conn, document);
            if (!financial.Summary.Rows.SequenceEqual(full.Summary.Rows) ||
                !financial.Summary.Extra.SequenceEqual(full.Summary.Extra) ||
                financial.Amounts.Amounts != full.Summary.Amounts ||
                !financial.Totals.Lines.SequenceEqual(full.Totals.Lines) ||
                (financial.Totals with { Lines = full.Totals.Lines }) != full.Totals)
                throw new Exception("Procurement financial delta differs from full read.");
        }
        SqlFinancialArticleRefresh RefreshFinancial()
        {
            var ticket = financialGate.TryBegin() ?? throw new Exception("Missing financial ticket.");
            return financial.ReadNextAsync(cs, ticket).GetAwaiter().GetResult();
        }
        void PublishFinancial(SqlFinancialArticleRefresh refresh)
        {
            if (refresh.Next is not { } next || !financialGate.CanPublish(refresh.Readback))
                throw new Exception("Financial refresh rejected: " + refresh.Readback.Reason);
            financial = next;
            if (!financialGate.ConfirmPublished(refresh.Readback))
                throw new Exception("Financial cursor not confirmed.");
            CompareFinancial();
        }

        CompareFinancial();
        var originalFinancial = financial;
        financialGate.SetFinancialRowPending(b, true);
        Applied(Execute(Create(a, SqlProcurementField.FactCost, "0", peer)));
        Applied(Execute(Assign([a], shop)));
        Applied(Execute(Create(b, SqlProcurementField.InvoiceRef, "financially independent", peer)));
        PublishFinancial(RefreshFinancial());
        var fact = financial.Summary.Rows.Single(r => r.Id == a);
        if (!fact.Fact || fact.FactPrice != 0m || fact.UCost != 0m || fact.Supplier != shopName ||
            !ReferenceEquals(originalFinancial.Summary.DocumentTotals, financial.Summary.DocumentTotals) ||
            !ReferenceEquals(originalFinancial.Summary.Rows.Single(r => r.Id == b),
                financial.Summary.Rows.Single(r => r.Id == b)))
            throw new Exception("Financial actual zero, supplier or independent row was lost.");
        Pass("financial_procurement_zero_and_supplier_delta_preserve_client_totals_and_other_pending_row");

        Applied(Execute(Create(b, SqlProcurementField.FactCost, "95", peer)));
        var blockedFinancial = RefreshFinancial();
        if (blockedFinancial.Next is not null ||
            blockedFinancial.Readback.State != SqlNoteFeedRefreshState.DeferredPendingInput ||
            !financialGate.Reject(blockedFinancial.Readback) ||
            !ReferenceEquals(financialGate.Cursor, financial.Cursor))
            throw new Exception("Financial procurement refresh overwrote pending row.");
        financialGate.SetFinancialRowPending(b, false);
        Applied(Execute(Create(a, SqlProcurementField.FactCost, "", peer)));
        PublishFinancial(RefreshFinancial());
        fact = financial.Summary.Rows.Single(r => r.Id == a);
        if (fact.Fact || fact.FactPrice is not null || fact.UCost != fact.Plan)
            throw new Exception("Cleared actual price did not restore planned cost.");
        Pass("financial_procurement_pending_overlap_and_null_fact_restore_plan");

        // Exercise the same physical FIFO for a financial row editor. Own SQL
        // acknowledgement must not release protection until the owner resolves it.
        var financialFifo = new OrderedWriteGate();
        var financialQueue = new ContractCellSaveQueue(new SqlWriteQueueMode(session, epoch,
            prepared => Task.FromResult(SqlWriteExecutor.ExecutePrepared(cs, prepared))));
        var financialInput = Create(a, SqlProcurementField.FactCost, "96");
        var submission = financialQueue.EnqueueProtected(
            SqlWriteExecutor.Prepare(financialInput.Intent, financialInput), financialFifo, financialGate);
        var financialAck = submission.Completion.WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        if (!financialAck.Saved || !ReferenceEquals(financialAck.ScopedIntent, financialInput.Intent))
            throw new Exception("Protected financial write did not retain its exact acknowledgement.");
        var ownPending = RefreshFinancial();
        if (ownPending.Next is not null || ownPending.Readback.State != SqlNoteFeedRefreshState.DeferredPendingInput ||
            !financialGate.Reject(ownPending.Readback) || !ReferenceEquals(financialGate.Cursor, financial.Cursor))
            throw new Exception("Financial acknowledgement released its pending row prematurely.");
        // The test owner has the exact confirmed receipt and explicitly resolves
        // the input before publishing the coherent catch-up snapshot.
        submission.ReleaseAfterOwnerResolution();
        PublishFinancial(RefreshFinancial());
        if (financial.Summary.Rows.Single(r => r.Id == a).FactPrice != 96m)
            throw new Exception("Protected financial write did not reach coherent totals.");
        Pass("financial_protected_fifo_defers_own_pending_row_then_matches_full_totals");

        var unchanged = financial;
        Applied(Execute(Create(a, SqlProcurementField.InvoiceRef, "invoice only financial", peer)));
        Applied(Execute(Create(a, SqlProcurementField.Note, "note only financial", peer)));
        PublishFinancial(RefreshFinancial());
        if (!ReferenceEquals(unchanged.Amounts, financial.Amounts) ||
            !ReferenceEquals(unchanged.Totals, financial.Totals))
            throw new Exception("Nonfinancial procurement edit recomputed financial totals.");
        Pass("financial_procurement_known_nonfinancial_events_reuse_exact_calculations");

        var directoryChange = new SqlWriteIntent(Guid.NewGuid(), peer, "supplier_fixture",
            [new(new(SqlWriteEntity.Supplier, shop, "name"), SqlWriteValue.From(shopName),
                SqlWriteValue.From(shopName + " renamed"))], protocolEpoch: epoch);
        Applied(SqlWriteExecutor.Execute(cs, directoryChange, new DirectoryFixture()));
        var resync = RefreshFinancial();
        if (resync.Next is not null || resync.Readback.State != SqlNoteFeedRefreshState.RequiresResync ||
            !financialGate.Reject(resync.Readback) || !ReferenceEquals(financialGate.Cursor, financial.Cursor))
            throw new Exception("Supplier directory change bypassed financial dependency check.");
        financialGate.Close();
        Pass("financial_procurement_directory_rename_requires_full_refresh");

        return outcomes.ToArray();
    }

    // Only the disposable owned Pilot fixture may create or rename suppliers here.
    private sealed class DirectoryFixture : ISqlWriteAdapter
    {
        public string Kind => "supplier_fixture";
        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
        {
            var target = intent.Changes.Single().Target;
            return new([new(new(target.Entity, target.Id, SqlWriteScopeRole.Identity), SqlWriteLockMode.Exclusive)]);
        }
        public void Validate(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent) { }
        public SqlWriteReceipt Apply(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
        {
            var change = intent.Changes.Single();
            var insert = change.Target.Entity == SqlWriteEntity.Position;
            using var command = new SqlCommand(insert ? """
                SET NOCOUNT ON;
                IF EXISTS(SELECT 1 FROM dbo.suppliers WHERE name=@after) THROW 51020,'Duplicate fixture supplier',1;
                INSERT dbo.suppliers(name) VALUES(@after);
                SELECT CAST(NULL AS nvarchar(255)),name FROM dbo.suppliers WHERE name=@after;
                """ : """
                SET NOCOUNT ON;
                DECLARE @actual TABLE(b nvarchar(255),a nvarchar(255));
                UPDATE dbo.suppliers SET name=@after OUTPUT deleted.name,inserted.name INTO @actual
                WHERE id=@id AND name COLLATE Latin1_General_100_BIN2=@before COLLATE Latin1_General_100_BIN2
                    AND DATALENGTH(name)=DATALENGTH(@before);
                SELECT b,a FROM @actual;
                """, connection, transaction);
            command.Parameters.Add("@id", SqlDbType.BigInt).Value = change.Target.Id;
            command.Parameters.Add("@before", SqlDbType.NVarChar, 255).Value = change.Expected.Value ?? DBNull.Value;
            command.Parameters.Add("@after", SqlDbType.NVarChar, 255).Value = change.Desired.Value!;
            using var reader = command.ExecuteReader();
            if (!reader.Read()) throw new InvalidDataException("Missing supplier fixture evidence.");
            return new(intent, [new(change.Target, SqlWriteValue.From(reader.IsDBNull(0) ? null : reader.GetString(0)), SqlWriteValue.From(reader.GetString(1)))]);
        }
    }
}
