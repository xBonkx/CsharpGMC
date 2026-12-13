using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class SqlTotalsArticleChecks
{
    internal static string[] Run(string cs, Guid epoch, Guid session, int document, long row)
    {
        using var conn = new SqlConnection(cs);
        conn.Open();
        using (var register = new SqlCommand("""
            INSERT dbo.gmc_write_adapters VALUES (N'totals_internal_articles',2,1),(N'totals_internal_articles_history',2,1),
              (N'totals_client_articles',2,1),(N'totals_client_articles_history',2,1)
            """, conn)) register.ExecuteNonQuery();
        var outcomes = new List<string>();
        var peer = Guid.NewGuid();
        void Pass(string name) { outcomes.Add(name); Console.WriteLine("PASS " + name); }
        SqlTotalsArticleOriginal Read() => SqlTotalsArticleOriginal.CaptureAsync(cs, document).GetAwaiter().GetResult();
        SqlTotalsArticleCommand Create(SqlTotalsArticleOriginal original, SqlTotalsArticle article, decimal? amount, Guid? actor = null) =>
            SqlTotalsArticleCommand.Create(original, Guid.NewGuid(), actor ?? session,
                new Dictionary<SqlTotalsArticle, decimal?> { [article] = amount });
        SqlWriteExecutionResult Execute(SqlTotalsArticleCommand command) =>
            SqlWriteExecutor.Execute(cs, command.Intent, command);
        SqlWriteExecutionResult Applied(SqlWriteExecutionResult result)
        {
            if (result.State != SqlWriteExecutionState.ConfirmedApplied)
                throw new Exception("Internal article failed: " + result.ErrorType + "/" + result.SqlErrorNumber);
            return result;
        }
        void Set(SqlTotalsArticle article, decimal? amount) => Applied(Execute(Create(Read(), article, amount, peer)));
        void Expect(SqlTotalsArticle article, object? value)
        {
            if (!Read().Value(article).Equals(SqlWriteValue.From(value)))
                throw new Exception("Unexpected article " + article);
        }
        void PeerNote(string input)
        {
            var note = SqlNoteWriteBaseline.ReadOriginal(cs, document, row + 900);
            Applied(SqlWriteExecutor.Execute(cs, note.CreateIntent(Guid.NewGuid(), peer, input), new SqlNoteWriteAdapter(note)));
        }
        object? Scalar(string column)
        {
            if (column is not ("transport_note" or "transport_amount" or "smr_amount")) throw new ArgumentException("Probe column.");
            using var cmd = new SqlCommand("SELECT [" + column + "] FROM dbo.contracts WHERE id=@id", conn);
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = document;
            return cmd.ExecuteScalar();
        }
        long Journal(Guid operation)
        {
            using var query = new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations WHERE operation_id=@operation", conn);
            query.Parameters.Add("@operation", SqlDbType.UniqueIdentifier).Value = operation;
            return (long)query.ExecuteScalar()!;
        }

        var transportNote = Scalar("transport_note");
        var transportAmount = Scalar("transport_amount");
        var smrAmount = Scalar("smr_amount");
        var before = Read();
        var group = SqlTotalsArticleCommand.Create(before, Guid.NewGuid(), session,
            new Dictionary<SqlTotalsArticle, decimal?> {
                [SqlTotalsArticle.TransportCost] = 123.456m, [SqlTotalsArticle.PnrCost] = 0m,
                [SqlTotalsArticle.ConsumablesCost] = null }, Guid.NewGuid());
        Set(SqlTotalsArticle.OtherCost, 313m);
        PeerNote("independent article peer note");
        var ack = Applied(Execute(group));
        if (ack.Receipt?.Changes.Count != 3 || Journal(group.Intent.OperationId) != 1)
            throw new Exception("Atomic article receipt incomplete.");
        Expect(SqlTotalsArticle.TransportCost, 123.456d);
        Expect(SqlTotalsArticle.PnrCost, 0d);
        Expect(SqlTotalsArticle.ConsumablesCost, null);
        Expect(SqlTotalsArticle.OtherCost, 313d);
        if (!Equals(Scalar("transport_note"), transportNote) || !Equals(Scalar("transport_amount"), transportAmount) ||
            !Equals(Scalar("smr_amount"), smrAmount))
            throw new Exception("Direct Totals cost changed transport calculator or client amounts.");
        var duplicate = Applied(Execute(group));
        if (!duplicate.AlreadyRecorded || Journal(group.Intent.OperationId) != 1)
            throw new Exception("Article duplicate did not preserve original receipt.");
        Pass("totals_articles_atomic_group_preserves_independent_position_and_contract_fields");

        Set(SqlTotalsArticle.OtherCost, 314m);
        var inverse = group.CreateInverse(session, ack, Guid.NewGuid());
        var undone = Applied(Execute(inverse));
        foreach (var article in new[] { SqlTotalsArticle.TransportCost, SqlTotalsArticle.PnrCost, SqlTotalsArticle.ConsumablesCost })
            Expect(article, before.Value(article).Value);
        Expect(SqlTotalsArticle.OtherCost, 314d);
        Applied(Execute(inverse.CreateInverse(session, undone, Guid.NewGuid())));
        Expect(SqlTotalsArticle.TransportCost, 123.456d);
        Expect(SqlTotalsArticle.OtherCost, 314d);
        Pass("totals_articles_exact_own_undo_redo_preserves_foreign_article");

        var staleBasis = Read();
        var stale = SqlTotalsArticleCommand.Create(staleBasis, Guid.NewGuid(), session,
            new Dictionary<SqlTotalsArticle, decimal?> {
                [SqlTotalsArticle.TransportCost] = 400m, [SqlTotalsArticle.ReserveCost] = 500m }, Guid.NewGuid());
        Set(SqlTotalsArticle.TransportCost, 401m);
        var refusal = Execute(stale);
        if (refusal.State != SqlWriteExecutionState.Rejected || refusal.Conflict is not { Isolated: true } conflict ||
            conflict.Target.Field != "transport_cost" || !conflict.Current.Equals(SqlWriteValue.From(401d)) ||
            Journal(stale.Intent.OperationId) != 0)
            throw new Exception("Article conflict evidence missing.");
        Expect(SqlTotalsArticle.ReserveCost, staleBasis.Value(SqlTotalsArticle.ReserveCost).Value);
        Expect(SqlTotalsArticle.TransportCost, 401d);
        if (SqlWriteExecutor.Reconcile(cs, stale.Intent).State != SqlWriteExecutionState.ConfirmedFenced ||
            Execute(stale).State != SqlWriteExecutionState.ConfirmedFenced)
            throw new Exception("Rejected article was replayed after its fence.");
        Pass("totals_articles_same_field_rejects_complete_group_and_fences_replay");

        // The narrow internal cost path intentionally remains editable when signed.
        void State(SqlWriteEntity entity, long id, string field, bool old, bool next)
        {
            var intent = new SqlWriteIntent(Guid.NewGuid(), peer, "note_state_probe",
                [new(new(entity, id, field), SqlWriteValue.From(old), SqlWriteValue.From(next))], protocolEpoch: epoch);
            Applied(SqlWriteExecutor.Execute(cs, intent, new SqlNoteAdapterChecks.StateProbeAdapter()));
        }
        State(SqlWriteEntity.Contract, document, "locked", false, true);
        try { Set(SqlTotalsArticle.PnrCost, 11m); Expect(SqlTotalsArticle.PnrCost, 11d); }
        finally { State(SqlWriteEntity.Contract, document, "locked", true, false); }
        var protectedBasis = Read();
        var protectedCommand = Create(protectedBasis, SqlTotalsArticle.PnrCost, 12m);
        State(SqlWriteEntity.Contract, document, "kp_archived", false, true);
        try
        {
            var result = Execute(protectedCommand);
            if (result.State != SqlWriteExecutionState.Rejected || result.Conflict is not null ||
                result.ErrorType != nameof(SqlWriteDependencyException))
                throw new Exception("Archived document allowed an internal article edit.");
        }
        finally { State(SqlWriteEntity.Contract, document, "kp_archived", true, false); }
        Pass("totals_articles_signed_cost_exception_and_archived_document_guard");

        var bootstrap = SqlTotalsArticleFeed.CaptureAsync(cs, document).GetAwaiter().GetResult();
        var gate = new SqlNoteFeedPublicationGate(bootstrap.View, bootstrap.Cursor);
        gate.SetPending(document, SqlPositionFeedFields.PnrCost, true);
        PeerNote("article feed unrelated position");
        Set(SqlTotalsArticle.OtherCost, 315m);
        Set(SqlTotalsArticle.ReserveCost, 316m);
        var ticket = gate.TryBegin()!;
        SqlNoteFeedRefreshResult refresh;
        using (var snapshot = conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            refresh = SqlNoteFeedReadback.Read(conn, snapshot, ticket);
            snapshot.Commit();
        }
        if (refresh.State != SqlNoteFeedRefreshState.Ready ||
            refresh.ArticleFields != (SqlPositionFeedFields.OtherCost | SqlPositionFeedFields.ReserveCost) ||
            refresh.ArticleOriginal is null || !gate.CanPublish(refresh))
            throw new Exception("Article feed lost exact changed fields or blocked independent input.");
        var merged = bootstrap.Original.MergeObserved(refresh);
        if (!merged.Value(SqlTotalsArticle.OtherCost).Equals(SqlWriteValue.From(315d)) ||
            !merged.Value(SqlTotalsArticle.ReserveCost).Equals(SqlWriteValue.From(316d)) ||
            !merged.Value(SqlTotalsArticle.PnrCost).Equals(bootstrap.Original.Value(SqlTotalsArticle.PnrCost)) ||
            !gate.ConfirmPublished(refresh))
            throw new Exception("Article feed overwrote a pending field or lost the cursor.");
        Set(SqlTotalsArticle.PnrCost, 17m);
        ticket = gate.TryBegin()!;
        using (var snapshot = conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            refresh = SqlNoteFeedReadback.Read(conn, snapshot, ticket);
            snapshot.Commit();
        }
        if (refresh.State != SqlNoteFeedRefreshState.DeferredPendingInput || refresh.ArticleOriginal is not null ||
            !gate.Reject(refresh) || !ReferenceEquals(gate.Cursor, ticket.Cursor))
            throw new Exception("Pending article update incorrectly advanced cursor.");
        gate.Close();
        Pass("totals_articles_feed_merges_only_changed_fields_and_defers_pending_overlap");

        var queueBootstrap = SqlTotalsArticleFeed.CaptureAsync(cs, document).GetAwaiter().GetResult();
        var queuePublication = new SqlNoteFeedPublicationGate(queueBootstrap.View, queueBootstrap.Cursor);
        var queueBasis = queueBootstrap.Original;
        var failed = Create(queueBasis, SqlTotalsArticle.PnrCost, 21m);
        var independent = Create(queueBasis, SqlTotalsArticle.OtherCost, 22m);
        var overlapping = Create(queueBasis, SqlTotalsArticle.PnrCost, 23m);
        Set(SqlTotalsArticle.PnrCost, 24m);
        var fifo = new OrderedWriteGate();
        using var hold = fifo.Reserve();
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(session, epoch,
            prepared => Task.FromResult(SqlWriteExecutor.ExecutePrepared(cs, prepared))));
        var submissions = new[] { failed, independent, overlapping }.Select(command =>
            queue.EnqueueProtected(SqlWriteExecutor.Prepare(command.Intent, command), fifo, queuePublication)).ToArray();
        var queueTicket = queuePublication.TryBegin()!;
        if (queueTicket.Pending.Count != 2)
            throw new Exception("Protected article FIFO did not coalesce pending fields.");
        queuePublication.Release(queueTicket);
        hold.Dispose();
        var receipts = Task.WhenAll(submissions.Select(s => s.Completion)).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        queue.WhenIdleAsync().GetAwaiter().GetResult();
        if (receipts[0].Saved || !receipts[0].IsolatedConflict || !receipts[1].Saved || receipts[2].Saved ||
            !ReferenceEquals(receipts[2].ScopedIntent, overlapping.Intent) || !queue.Blocked)
            throw new Exception("Article FIFO lost independent continuation or overlapping input.");
        Expect(SqlTotalsArticle.PnrCost, 24d);
        Expect(SqlTotalsArticle.OtherCost, 22d);
        Pass("totals_articles_fifo_continues_independent_article_after_isolated_conflict");
        submissions[1].ReleaseAfterOwnerResolution(); // confirmed independent article published by test owner
        queueTicket = queuePublication.TryBegin()!;
        if (!queueTicket.Pending.SetEquals(new[] { ((long)document, SqlPositionFeedFields.PnrCost) }))
            throw new Exception("Article acknowledgement released unrelated pending input.");
        var queueRead = SqlNoteFeedReadback.ReadAsync(cs, queueTicket, default).GetAwaiter().GetResult();
        if (queueRead.State != SqlNoteFeedRefreshState.DeferredPendingInput ||
            !queuePublication.Reject(queueRead) || !ReferenceEquals(queuePublication.Cursor, queueBootstrap.Cursor))
            throw new Exception("Protected article FIFO advanced the cursor despite unresolved overlap.");
        queuePublication.Close();
        Pass("totals_articles_protected_fifo_retains_conflicted_and_unsent_input");

        // A complete financial view needs stronger evidence than the article-only
        // editor: one coherent bootstrap and no skipped monetary dependencies.
        var financial = SqlFinancialArticleSnapshot.CaptureAsync(cs, document).GetAwaiter().GetResult();
        var financialGate = new SqlNoteFeedPublicationGate(financial.View, financial.Cursor);
        void CompareFull(SqlFinancialArticleSnapshot candidate)
        {
            var full = SqlServerCostTotals.SummaryAndTotals(conn, document);
            if (!candidate.Summary.Rows.SequenceEqual(full.Summary.Rows) ||
                !candidate.Summary.Systems.SequenceEqual(full.Summary.Systems) ||
                !candidate.Summary.Extra.SequenceEqual(full.Summary.Extra) ||
                !candidate.Summary.Notes.SequenceEqual(full.Summary.Notes) ||
                candidate.Summary.DocumentTotals != full.Summary.DocumentTotals ||
                candidate.Amounts.Amounts != full.Summary.Amounts ||
                !candidate.Totals.Lines.SequenceEqual(full.Totals.Lines) ||
                (candidate.Totals with { Lines = full.Totals.Lines }) != full.Totals)
                throw new Exception("Scoped financial snapshot differs from full read.");
        }
        CompareFull(financial);
        var beforeFinancial = financial;
        financialGate.SetPending(document, SqlPositionFeedFields.PnrCost, true);
        Set(SqlTotalsArticle.TransportCost, null);
        Set(SqlTotalsArticle.OtherCost, 915m);
        PeerNote("financial view ignores nonfinancial note");
        var financialTicket = financialGate.TryBegin()!;
        var delta = financial.ReadNextAsync(cs, financialTicket).GetAwaiter().GetResult();
        financial = delta.Next ?? throw new Exception("Article-only financial delta rejected: " + delta.Readback.Reason);
        if (!ReferenceEquals(beforeFinancial.Summary.Rows, financial.Summary.Rows) ||
            !ReferenceEquals(beforeFinancial.Summary.Systems, financial.Summary.Systems) ||
            !ReferenceEquals(beforeFinancial.Summary.DocumentTotals, financial.Summary.DocumentTotals) ||
            !beforeFinancial.Original.Value(SqlTotalsArticle.PnrCost).Equals(financial.Original.Value(SqlTotalsArticle.PnrCost)) ||
            !financialGate.ConfirmPublished(delta.Readback))
            throw new Exception("Article delta replaced unchanged financial inputs or pending original.");
        CompareFull(financial);
        Pass("financial_articles_coherent_bootstrap_and_delta_match_full_projection");

        financialTicket = financialGate.TryBegin()!;
        delta = financial.ReadNextAsync(cs, financialTicket).GetAwaiter().GetResult();
        if (delta.Next is not { } idle || !ReferenceEquals(idle.Amounts, financial.Amounts) ||
            !ReferenceEquals(idle.Totals, financial.Totals) || !financialGate.ConfirmPublished(delta.Readback))
            throw new Exception("Idle financial feed unnecessarily replaced calculations.");
        financial = idle;
        Set(SqlTotalsArticle.PnrCost, 916m);
        financialTicket = financialGate.TryBegin()!;
        delta = financial.ReadNextAsync(cs, financialTicket).GetAwaiter().GetResult();
        if (delta.Next is not null || delta.Readback.State != SqlNoteFeedRefreshState.DeferredPendingInput ||
            !financialGate.Reject(delta.Readback) || !ReferenceEquals(financialGate.Cursor, financial.Cursor))
            throw new Exception("Financial delta published over pending article input.");
        financialGate.SetPending(document, SqlPositionFeedFields.PnrCost, false);
        var changedPrice = SqlPurchasePriceKeyCommand.Create(
            SqlPurchasePriceOriginal.ReadOriginal(cs, document, row + 900, SqlPositionNumericField.PurchasePrice),
            Guid.NewGuid(), peer, "217*3");
        Applied(SqlWriteExecutor.Execute(cs, changedPrice.Intent, changedPrice));
        financialTicket = financialGate.TryBegin()!;
        delta = financial.ReadNextAsync(cs, financialTicket).GetAwaiter().GetResult();
        if (delta.Next is not null || delta.Readback.State != SqlNoteFeedRefreshState.RequiresResync ||
            financialGate.CanPublish(delta.Readback) || !financialGate.Reject(delta.Readback) ||
            !ReferenceEquals(financialGate.Cursor, financial.Cursor))
            throw new Exception("Monetary position change skipped by complete financial view.");
        financialGate.Close();
        Pass("financial_articles_pending_and_dependent_row_events_never_advance_cursor");

        financial = SqlFinancialArticleSnapshot.CaptureAsync(cs, document).GetAwaiter().GetResult();
        financialGate = new SqlNoteFeedPublicationGate(financial.View, financial.Cursor);
        Set(SqlTotalsArticle.OtherCost, 917m);
        Set(SqlTotalsArticle.ReserveCost, 918m);
        financialTicket = financialGate.TryBegin()!;
        delta = financial.ReadNextAsync(cs, financialTicket, pageSize: 1).GetAwaiter().GetResult();
        if (delta.Next is not null || delta.Readback.State != SqlNoteFeedRefreshState.RequiresResync ||
            !financialGate.Reject(delta.Readback) || !ReferenceEquals(financialGate.Cursor, financial.Cursor))
            throw new Exception("Partial financial window was incorrectly published.");
        financialGate.Close();
        Pass("financial_articles_partial_window_requires_coherent_rebootstrap");

        financial = SqlFinancialArticleSnapshot.CaptureAsync(cs, document).GetAwaiter().GetResult();
        financialGate = new SqlNoteFeedPublicationGate(financial.View, financial.Cursor);
        // This suite is entered only on the already owned disposable SQL
        // protocol fixture. No business mutations while its guard is disabled.
        int tableId;
        using (var query = new SqlCommand("SELECT OBJECT_ID(N'dbo.positions')", conn))
            tableId = (int)query.ExecuteScalar()!;
        var trigger = SqlWriteProtocolSchema.TriggerName(tableId);
        using (var disable = new SqlCommand("DISABLE TRIGGER [" + trigger + "] ON dbo.positions;", conn))
            disable.ExecuteNonQuery();
        try
        {
            financialTicket = financialGate.TryBegin()!;
            delta = financial.ReadNextAsync(cs, financialTicket).GetAwaiter().GetResult();
            if (delta.Next is not null || delta.Readback.State != SqlNoteFeedRefreshState.RequiresResync ||
                !financialGate.Reject(delta.Readback))
                throw new Exception("Financial readback accepted missing business guard at idle watermark.");
        }
        finally
        {
            using var enable = new SqlCommand("ENABLE TRIGGER [" + trigger + "] ON dbo.positions;", conn);
            enable.ExecuteNonQuery();
        }
        financialGate.Close();
        Pass("financial_articles_idle_cursor_still_requires_complete_guard_manifest");

        financial = SqlFinancialArticleSnapshot.CaptureAsync(cs, document, includePlanningRows: true).GetAwaiter().GetResult();
        financialGate = new SqlNoteFeedPublicationGate(financial.View, financial.Cursor);
        var target = row + 900;
        var secondTarget = row + 901;
        void Numeric(long id, SqlPositionNumericField field, string input)
        {
            var command = SqlPurchasePriceKeyCommand.Create(
                SqlPurchasePriceOriginal.ReadOriginal(cs, document, id, field), Guid.NewGuid(), peer, input);
            Applied(SqlWriteExecutor.Execute(cs, command.Intent, command));
        }
        var previousFinancial = financial;
        financialGate.SetFinancialRowPending(secondTarget, true);
        Numeric(target, SqlPositionNumericField.PurchasePrice, "31*7");
        Numeric(target, SqlPositionNumericField.WorkCost, "43");
        Numeric(target, SqlPositionNumericField.WorkSell, "47");
        Set(SqlTotalsArticle.OtherCost, 919m);
        financialTicket = financialGate.TryBegin()!;
        delta = financial.ReadNextAsync(cs, financialTicket).GetAwaiter().GetResult();
        financial = delta.Next ?? throw new Exception("Planning row delta rejected: " + delta.Readback.Reason);
        if (!ReferenceEquals(previousFinancial.Summary.DocumentTotals, financial.Summary.DocumentTotals) ||
            !ReferenceEquals(previousFinancial.Summary.Systems, financial.Summary.Systems) ||
            !ReferenceEquals(previousFinancial.Summary.Rows.First(r => r.Id == secondTarget),
                financial.Summary.Rows.First(r => r.Id == secondTarget)) ||
            previousFinancial.Totals.Total != financial.Totals.Total ||
            !financialGate.ConfirmPublished(delta.Readback))
            throw new Exception("Planning row delta replaced unrelated or customer-side values.");
        CompareFull(financial);
        Pass("financial_planning_rows_and_articles_match_full_projection_preserve_other_pending_row");

        Numeric(secondTarget, SqlPositionNumericField.WorkCost, "51");
        financialTicket = financialGate.TryBegin()!;
        delta = financial.ReadNextAsync(cs, financialTicket).GetAwaiter().GetResult();
        if (delta.Next is not null || delta.Readback.State != SqlNoteFeedRefreshState.DeferredPendingInput ||
            !financialGate.Reject(delta.Readback) || !ReferenceEquals(financialGate.Cursor, financial.Cursor))
            throw new Exception("Planning refresh overwrote pending row.");
        financialGate.SetFinancialRowPending(secondTarget, false);
        financialTicket = financialGate.TryBegin()!;
        delta = financial.ReadNextAsync(cs, financialTicket).GetAwaiter().GetResult();
        financial = delta.Next ?? throw new Exception("Planning catch-up refused after pending input.");
        if (!financialGate.ConfirmPublished(delta.Readback)) throw new Exception("Planning catch-up could not publish.");
        CompareFull(financial);
        Pass("financial_planning_row_pending_defers_then_catches_up_without_losing_cursor");

        Numeric(target, SqlPositionNumericField.Quantity, "53");
        financialTicket = financialGate.TryBegin()!;
        delta = financial.ReadNextAsync(cs, financialTicket).GetAwaiter().GetResult();
        if (delta.Next is not null || delta.Readback.State != SqlNoteFeedRefreshState.RequiresResync ||
            !financialGate.Reject(delta.Readback) || !ReferenceEquals(financialGate.Cursor, financial.Cursor))
            throw new Exception("Quantity requires authoritative client-side totals rebootstrap.");
        financialGate.Close();
        Pass("financial_planning_delta_refuses_quantity_and_client_total_dependencies");

        financial = SqlFinancialArticleSnapshot.CaptureAsync(cs, document,
            includePlanningRows: true, includeClientAmounts: true).GetAwaiter().GetResult();
        financialGate = new SqlNoteFeedPublicationGate(financial.View, financial.Cursor);
        var clientBasis = financial;
        if (!clientBasis.HasExactClientBasis)
            throw new Exception("Synthetic 2500-row client basis failed exact proof.");
        financialGate.SetFinancialRowPending(secondTarget, true);
        Numeric(target, SqlPositionNumericField.Quantity, "54");
        Numeric(target, SqlPositionNumericField.SalePrice, "61.25");
        Numeric(target, SqlPositionNumericField.WorkPrice, "17.5");
        Numeric(target, SqlPositionNumericField.WorkSell, "49");
        Set(SqlTotalsArticle.OtherCost, 920m);
        financialTicket = financialGate.TryBegin()!;
        delta = financial.ReadNextAsync(cs, financialTicket).GetAwaiter().GetResult();
        financial = delta.Next ?? throw new Exception("Client amount delta refused: " + delta.Readback.Reason);
        if (delta.ClientCalculation != SqlClientCalculation.ExactDelta || !financial.HasExactClientBasis ||
            !ReferenceEquals(clientBasis.Summary.Systems, financial.Summary.Systems) ||
            !ReferenceEquals(clientBasis.Summary.Rows.First(r => r.Id == secondTarget),
                financial.Summary.Rows.First(r => r.Id == secondTarget)) ||
            financial.Summary.Rows.Single(r => r.Id == target).Qty != 54m ||
            financial.Summary.Rows.Single(r => r.Id == target).UPrice != 61.25m ||
            !financialGate.ConfirmPublished(delta.Readback))
            throw new Exception("Client amount refresh lost exact row or overwrote unrelated input.");
        CompareFull(financial);
        Pass("financial_client_quantity_sale_work_price_and_article_refresh_matches_canonical_full_projection");

        Numeric(secondTarget, SqlPositionNumericField.SalePrice, "73");
        financialTicket = financialGate.TryBegin()!;
        delta = financial.ReadNextAsync(cs, financialTicket).GetAwaiter().GetResult();
        if (delta.Next is not null || delta.Readback.State != SqlNoteFeedRefreshState.DeferredPendingInput ||
            !financialGate.Reject(delta.Readback) || !ReferenceEquals(financialGate.Cursor, financial.Cursor))
            throw new Exception("Client amount refresh overwrote pending row.");
        financialGate.SetFinancialRowPending(secondTarget, false);
        financialTicket = financialGate.TryBegin()!;
        delta = financial.ReadNextAsync(cs, financialTicket).GetAwaiter().GetResult();
        financial = delta.Next ?? throw new Exception("Client amount catch-up refused.");
        if (delta.ClientCalculation != SqlClientCalculation.ExactDelta || !financialGate.ConfirmPublished(delta.Readback))
            throw new Exception("Client cursor not confirmed through exact delta.");
        CompareFull(financial);
        Pass("financial_client_pending_row_defers_then_refreshes_authoritative_totals");

        var formulaBasis = financial;
        Numeric(secondTarget, SqlPositionNumericField.SalePrice, "70+3");
        financialTicket = financialGate.TryBegin()!;
        delta = financial.ReadNextAsync(cs, financialTicket).GetAwaiter().GetResult();
        financial = delta.Next ?? throw new Exception("Formula-only client refresh refused.");
        if (!delta.Readback.Page.Notifications.SelectMany(n => n.Targets).Any(t =>
                t.Entity == SqlWriteEntity.Position && t.Id == secondTarget && t.Field == "formula_price") ||
            delta.Readback.Page.Notifications.SelectMany(n => n.Targets).Any(t =>
                t.Entity == SqlWriteEntity.Position && t.Id == secondTarget && t.Field == "price") ||
            delta.ClientCalculation != SqlClientCalculation.None ||
            !ReferenceEquals(formulaBasis.Amounts, financial.Amounts) ||
            !ReferenceEquals(formulaBasis.Totals, financial.Totals) ||
            !financialGate.ConfirmPublished(delta.Readback))
            throw new Exception("Logical formula-only notification caused financial reread or lost evidence.");
        CompareFull(financial);
        Pass("financial_client_formula_only_event_reuses_amounts_and_totals");

        // Force a contribution larger than the exact-sum proof allows (not
        // an invalid business input). Canonical calculation must still work.
        Numeric(target, SqlPositionNumericField.SalePrice, "100000000000");
        financialTicket = financialGate.TryBegin()!;
        delta = financial.ReadNextAsync(cs, financialTicket).GetAwaiter().GetResult();
        financial = delta.Next ?? throw new Exception("Out-of-proof contribution refused instead of fallback.");
        if (delta.ClientCalculation != SqlClientCalculation.FullNumericRead || financial.HasExactClientBasis ||
            !financialGate.ConfirmPublished(delta.Readback))
            throw new Exception("Out-of-proof contribution incorrectly used incremental sum.");
        CompareFull(financial);
        Numeric(target, SqlPositionNumericField.SalePrice, "61.25");
        financialTicket = financialGate.TryBegin()!;
        delta = financial.ReadNextAsync(cs, financialTicket).GetAwaiter().GetResult();
        financial = delta.Next ?? throw new Exception("Client basis rebuild refused.");
        if (delta.ClientCalculation != SqlClientCalculation.FullNumericRead || !financial.HasExactClientBasis ||
            !financialGate.ConfirmPublished(delta.Readback))
            throw new Exception("Canonical fallback failed to rebuild exact evidence.");
        CompareFull(financial);
        Numeric(target, SqlPositionNumericField.WorkPrice, "19.25");
        financialTicket = financialGate.TryBegin()!;
        delta = financial.ReadNextAsync(cs, financialTicket).GetAwaiter().GetResult();
        financial = delta.Next ?? throw new Exception("Client exact refresh after recovery refused.");
        if (delta.ClientCalculation != SqlClientCalculation.ExactDelta || !financialGate.ConfirmPublished(delta.Readback))
            throw new Exception("Client basis recovery did not restore exact incremental calculation.");
        CompareFull(financial);
        financialGate.Close();
        Pass("financial_client_exact_proof_fallback_rebuild_and_resume");

        // Direct customer articles use the same guarded adapter with separate
        // admission kinds, exact original and own inverse. No mode mutation.
        var directBasis = Read();
        var direct = SqlTotalsArticleCommand.Create(directBasis, Guid.NewGuid(), session,
            new Dictionary<SqlTotalsArticle, decimal?> {
                [SqlTotalsArticle.PnrAmount] = 77.125m,
                [SqlTotalsArticle.TransportAmount] = 88m }, Guid.NewGuid());
        if (direct.Intent.Kind != SqlTotalsArticleCommand.ClientKind)
            throw new Exception("Client write reused internal-only admission.");
        var transportNoteBefore = Scalar("transport_note");
        Set(SqlTotalsArticle.TransportCost, 93m);
        var directAck = Applied(Execute(direct));
        Expect(SqlTotalsArticle.PnrAmount, 77.125d);
        Expect(SqlTotalsArticle.TransportAmount, 88d);
        Expect(SqlTotalsArticle.TransportCost, 93d);
        if (!Equals(Scalar("transport_note"), transportNoteBefore))
            throw new Exception("Direct client write changed transport calculator note.");
        var directInverse = direct.CreateInverse(session, directAck, Guid.NewGuid());
        if (directInverse.Intent.Kind != SqlTotalsArticleCommand.ClientHistoryKind)
            throw new Exception("Client history used internal-only admission.");
        Applied(Execute(directInverse));
        Expect(SqlTotalsArticle.PnrAmount, directBasis.Value(SqlTotalsArticle.PnrAmount).Value);
        Expect(SqlTotalsArticle.TransportAmount, directBasis.Value(SqlTotalsArticle.TransportAmount).Value);
        Expect(SqlTotalsArticle.TransportCost, 93d);
        Pass("totals_client_atomic_amounts_and_own_undo_preserve_independent_cost");

        var unsignedClient = Create(Read(), SqlTotalsArticle.PnrAmount, 101m);
        State(SqlWriteEntity.Contract, document, "locked", false, true);
        try
        {
            if (Execute(unsignedClient).State != SqlWriteExecutionState.Rejected)
                throw new Exception("Stale unsigned client article accepted after signing.");
            try
            {
                _ = Create(Read(), SqlTotalsArticle.TransportAmount, 101m);
                throw new Exception("Signed customer article prepared.");
            }
            catch (SqlWriteDependencyException) { }
            Set(SqlTotalsArticle.PnrCost, 102m);
        }
        finally { State(SqlWriteEntity.Contract, document, "locked", true, false); }
        var mode = Read().SmrMode.Value as string ?? "sum";
        foreach (var article in new[] { SqlTotalsArticle.SmrAmount, SqlTotalsArticle.SmrPercent })
        {
            if (SqlTotalsArticlePolicy.RequiredMode(article) == mode) continue;
            try
            {
                _ = Create(Read(), article, 103m);
                throw new Exception("Wrong SMR mode accepted for direct amount.");
            }
            catch (SqlWriteDependencyException) { }
        }
        Pass("totals_client_signed_state_and_smr_mode_guards_keep_internal_cost_exception");

        financial = SqlFinancialArticleSnapshot.CaptureAsync(cs, document,
            includePlanningRows: true, includeClientAmounts: true).GetAwaiter().GetResult();
        financialGate = new SqlNoteFeedPublicationGate(financial.View, financial.Cursor);
        var termsBasis = financial;
        financialGate.SetPending(document, SqlPositionFeedFields.SmrAmount, true);
        Set(SqlTotalsArticle.PnrAmount, 111m);
        Set(SqlTotalsArticle.TransportAmount, 112m);
        Set(SqlTotalsArticle.TransportCost, null);
        financialTicket = financialGate.TryBegin()!;
        delta = financial.ReadNextAsync(cs, financialTicket).GetAwaiter().GetResult();
        financial = delta.Next ?? throw new Exception("Direct customer article refresh refused.");
        if (delta.ClientCalculation != SqlClientCalculation.ExactDelta ||
            !ReferenceEquals(termsBasis.Summary.Rows, financial.Summary.Rows) ||
            !ReferenceEquals(termsBasis.Summary.Systems, financial.Summary.Systems) ||
            financial.Totals.Lines[2].Sell != 111m || financial.Totals.Lines[3].Sell != 112m ||
            !financialGate.ConfirmPublished(delta.Readback))
            throw new Exception("Client terms failed exact repricing or replaced root rows.");
        CompareFull(financial);
        Pass("financial_client_direct_terms_reprice_without_selected_root_or_full_numeric_read");

        financialGate.SetPending(document, SqlPositionFeedFields.SmrAmount, false);
        var editableSmr = mode == "sum" ? SqlTotalsArticle.SmrAmount :
            mode == "percent" ? SqlTotalsArticle.SmrPercent : (SqlTotalsArticle?)null;
        if (editableSmr is { } smr)
        {
            var mask = SqlTotalsArticleFeed.GroupFor(smr);
            financialGate.SetPending(document, mask, true);
            Set(smr, 113m);
            financialTicket = financialGate.TryBegin()!;
            delta = financial.ReadNextAsync(cs, financialTicket).GetAwaiter().GetResult();
            if (delta.Next is not null || delta.Readback.State != SqlNoteFeedRefreshState.DeferredPendingInput ||
                !financialGate.Reject(delta.Readback) || !ReferenceEquals(financialGate.Cursor, financial.Cursor))
                throw new Exception("SMR amount publication overwrote pending input.");
            financialGate.SetPending(document, mask, false);
            Numeric(target, SqlPositionNumericField.Quantity, "55");
            financialTicket = financialGate.TryBegin()!;
            delta = financial.ReadNextAsync(cs, financialTicket).GetAwaiter().GetResult();
            financial = delta.Next ?? throw new Exception("SMR and position catch-up refused.");
            if (delta.ClientCalculation != SqlClientCalculation.ExactDelta || !financialGate.ConfirmPublished(delta.Readback))
                throw new Exception("SMR and position catch-up did not use exact basis.");
            CompareFull(financial);
            Pass("financial_client_smr_terms_pending_and_position_delta_reprice_together");
        }
        financialGate.Close();
        return outcomes.ToArray();
    }
}
