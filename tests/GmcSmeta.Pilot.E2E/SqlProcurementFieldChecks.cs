using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class SqlProcurementFieldChecks
{
    internal static string[] Run(string cs, Guid epoch, Guid session, int document, long row)
    {
        using var conn = new SqlConnection(cs);
        conn.Open();
        using (var register = new SqlCommand("""
            INSERT dbo.gmc_write_adapters VALUES (N'procurement_fixture',2,1),
              (N'procurement_cost_price',2,1),(N'procurement_cost_price_history',2,1),
              (N'procurement_note',2,1),(N'procurement_note_history',2,1),
              (N'procurement_order_ref',2,1),(N'procurement_order_ref_history',2,1),
              (N'procurement_invoice_ref',2,1),(N'procurement_invoice_ref_history',2,1),
              (N'procurement_due_date',2,1),(N'procurement_due_date_history',2,1)
            """, conn)) register.ExecuteNonQuery();
        var outcomes = new List<string>();
        void Pass(string name) { outcomes.Add(name); Console.WriteLine("PASS " + name); }
        var a = row + 90;
        var b = a + 1;
        var peer = Guid.NewGuid();
        var day = new DateTime(2026, 12, 13);
        SqlProcurementFieldOriginal Read(long id, SqlProcurementField field) =>
            SqlProcurementFieldOriginal.ReadOriginals(cs, [(document, id)], field).Single();
        SqlProcurementFieldCommand Create(SqlProcurementFieldOriginal original, string input, Guid? actor = null) =>
            SqlProcurementFieldCommand.Create(original, Guid.NewGuid(), actor ?? session, input, day);
        SqlWriteExecutionResult Execute(SqlProcurementFieldCommand command) =>
            SqlWriteExecutor.Execute(cs, command.Intent, command);
        SqlWriteExecutionResult Applied(SqlWriteExecutionResult result)
        {
            if (result.State != SqlWriteExecutionState.ConfirmedApplied)
                throw new Exception("Procurement command failed: " + result.ErrorType + "/" + result.SqlErrorNumber);
            return result;
        }
        void Fixture(long id, bool before, bool after)
        {
            var intent = new SqlWriteIntent(Guid.NewGuid(), peer, "procurement_fixture",
                [new(new(SqlWriteEntity.Position, id, "procurement_exists"), SqlWriteValue.From(before), SqlWriteValue.From(after))],
                protocolEpoch: epoch);
            Applied(SqlWriteExecutor.Execute(cs, intent, new ExistingRowFixture(document)));
        }
        void Expect(long id, SqlProcurementField field, object? value)
        {
            if (!Read(id, field).Value.Equals(SqlWriteValue.From(value)))
                throw new Exception("Unexpected procurement field: " + field);
        }
        void Set(long id, SqlProcurementField field, string input) => Applied(Execute(Create(Read(id, field), input, peer)));

        try { _ = Read(a, SqlProcurementField.FactCost); throw new Exception("Missing procurement original exposed."); }
        catch (SqlWriteDependencyException) { }
        Fixture(a, false, true);
        Fixture(b, false, true);
        try
        {
            var original = Read(a, SqlProcurementField.FactCost);
            var cost = Create(original, "1234,5678");
            Set(a, SqlProcurementField.Note, "foreign before");
            Set(a, SqlProcurementField.InvoiceRef, "I-111");
            var ack = Applied(Execute(cost));
            Expect(a, SqlProcurementField.FactCost, 1234.5678d);
            Expect(a, SqlProcurementField.Note, "foreign before");
            Expect(a, SqlProcurementField.InvoiceRef, "I-111");
            if (ack.Receipt?.Changes.Count != 1 || ack.Receipt.Changes[0].Target.Entity != SqlWriteEntity.Procurement ||
                ack.Receipt.Changes[0].Target.Id != original.ProcurementId)
                throw new Exception("Incorrect procurement receipt address.");
            Set(a, SqlProcurementField.Note, "foreign after");
            var inverse = cost.CreateInverse(session, ack, Guid.NewGuid());
            var undone = Applied(Execute(inverse));
            Expect(a, SqlProcurementField.FactCost, original.Value.Value);
            Expect(a, SqlProcurementField.Note, "foreign after");
            Applied(Execute(inverse.CreateInverse(session, undone, Guid.NewGuid())));
            Expect(a, SqlProcurementField.FactCost, 1234.5678d);
            Pass("procurement_fact_own_inverse_preserves_foreign_note_and_invoice");

            var order = Create(Read(a, SqlProcurementField.OrderRef), "A-10");
            var orderAck = Applied(Execute(order));
            if (orderAck.Receipt?.Changes.Count != 2 || Read(a, SqlProcurementField.OrderRef).Stage?.Value is not "ordered")
                throw new Exception("Order did not record its derived stage.");
            Set(a, SqlProcurementField.DueDate, "+7");
            var orderUndo = Applied(Execute(order.CreateInverse(session, orderAck, Guid.NewGuid())));
            Expect(a, SqlProcurementField.OrderRef, "");
            if (Read(a, SqlProcurementField.OrderRef).Stage?.Value is not "plan" ||
                orderUndo.Receipt?.Changes.Count != 2)
                throw new Exception("Order inverse lost original stage.");
            Expect(a, SqlProcurementField.DueDate, day.AddDays(7));
            Pass("procurement_order_stage_is_atomic_and_inverse_preserves_foreign_due_date");

            var staleOrder = Create(Read(a, SqlProcurementField.OrderRef), "A-11");
            Set(a, SqlProcurementField.OrderRef, "A-12");
            var refusal = Execute(staleOrder);
            if (refusal.State != SqlWriteExecutionState.Rejected || refusal.Conflict is not null)
                throw new Exception("Stale order stage dependency not rejected.");
            Expect(a, SqlProcurementField.OrderRef, "A-12");
            Pass("procurement_changed_order_stage_rejects_stale_operation");

            var queueBootstrap = SqlProcurementFeedBootstrap.CaptureAsync(cs, document, [a],
                SqlPositionFeedFields.FactCost | SqlPositionFeedFields.ProcurementNote).GetAwaiter().GetResult();
            var publication = new SqlNoteFeedPublicationGate(queueBootstrap.View, queueBootstrap.Cursor);
            var costBasis = queueBootstrap.Originals.Single(o => o.Field == SqlProcurementField.FactCost);
            var stale = Create(costBasis, "10");
            var independent = Create(queueBootstrap.Originals.Single(o => o.Field == SqlProcurementField.Note), "independent queued note");
            Applied(Execute(Create(costBasis, "11", peer)));
            var gate = new OrderedWriteGate();
            using var hold = gate.Reserve();
            var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(session, epoch,
                prepared => Task.FromResult(SqlWriteExecutor.ExecutePrepared(cs, prepared))));
            var first = queue.EnqueueProtected(SqlWriteExecutor.Prepare(stale.Intent, stale), gate, publication);
            var second = queue.EnqueueProtected(SqlWriteExecutor.Prepare(independent.Intent, independent), gate, publication);
            var protectedRead = publication.TryBegin()!;
            if (protectedRead.Pending.Count != 2)
                throw new Exception("Protected procurement FIFO did not retain both field groups.");
            publication.Release(protectedRead);
            hold.Dispose();
            var results = Task.WhenAll(first.Completion, second.Completion).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
            queue.WhenIdleAsync().GetAwaiter().GetResult();
            if (!results[0].IsolatedConflict || !results[1].Saved || !queue.Blocked)
                throw new Exception("Procurement FIFO lost independent queued edit.");
            Expect(a, SqlProcurementField.FactCost, 11d);
            Expect(a, SqlProcurementField.Note, "independent queued note");
            Pass("procurement_fifo_continues_independent_same_row_note_after_cost_conflict");
            // Simulate publication of the acknowledged note in this test owner.
            // Retain the rejected cost until explicit resolution.
            second.ReleaseAfterOwnerResolution();
            var pendingTicket = publication.TryBegin()!;
            if (!pendingTicket.Pending.SetEquals(new[] { (a, SqlPositionFeedFields.FactCost) }))
                throw new Exception("Confirmed note released rejected cost protection.");
            var pendingRead = SqlNoteFeedReadback.ReadAsync(cs, pendingTicket, default).GetAwaiter().GetResult();
            if (pendingRead.State != SqlNoteFeedRefreshState.DeferredPendingInput ||
                !publication.Reject(pendingRead) || !ReferenceEquals(publication.Cursor, queueBootstrap.Cursor))
                throw new Exception("Protected procurement FIFO allowed stale publication.");
            publication.Close();
            Pass("procurement_protected_fifo_retains_rejected_input_and_feed_cursor");

            var both = SqlProcurementFieldOriginal.ReadOriginals(cs, [(document, a), (document, b)], SqlProcurementField.FactCost);
            SqlProcurementFieldCommand Group(IReadOnlyList<SqlProcurementFieldOriginal> rows, string input) =>
                SqlProcurementFieldCommand.CreateGroup(rows.Reverse(), Guid.NewGuid(), session,
                    rows.ToDictionary(o => o.PositionId, _ => input), day, Guid.NewGuid());
            var batch = Group(both, "50,125");
            Set(b, SqlProcurementField.FactCost, "12");
            if (Execute(batch).State != SqlWriteExecutionState.Rejected)
                throw new Exception("Stale procurement group accepted.");
            Expect(a, SqlProcurementField.FactCost, 11d);
            Expect(b, SqlProcurementField.FactCost, 12d);
            both = SqlProcurementFieldOriginal.ReadOriginals(cs, [(document, a), (document, b)], SqlProcurementField.FactCost);
            batch = Group(both, "50,125");
            var batchAck = Applied(Execute(batch));
            Expect(a, SqlProcurementField.FactCost, 50.125d);
            Expect(b, SqlProcurementField.FactCost, 50.125d);
            if (batchAck.Receipt?.Changes.Count != 2 || !Applied(Execute(batch)).AlreadyRecorded)
                throw new Exception("Procurement group receipt/idempotence failed.");
            Applied(Execute(batch.CreateInverse(session, batchAck, Guid.NewGuid())));
            Expect(a, SqlProcurementField.FactCost, 11d);
            Expect(b, SqlProcurementField.FactCost, 12d);
            Pass("procurement_atomic_group_rejects_stale_member_and_supports_exact_inverse");

            var clear = Create(Read(a, SqlProcurementField.FactCost), "");
            var cleared = Applied(Execute(clear));
            Expect(a, SqlProcurementField.FactCost, null);
            Applied(Execute(clear.CreateInverse(session, cleared, Guid.NewGuid())));
            Expect(a, SqlProcurementField.FactCost, 11d);
            Pass("procurement_fact_clear_preserves_sql_null_distinct_from_zero");

            var staleIdentity = Create(Read(b, SqlProcurementField.Note), "must reject");
            Fixture(b, true, false);
            Fixture(b, false, true);
            var changedIdentity = Execute(staleIdentity);
            if (changedIdentity.State != SqlWriteExecutionState.Rejected || changedIdentity.Conflict is not null)
                throw new Exception("Replacement procurement row accepted stale intent.");
            Expect(b, SqlProcurementField.Note, "");
            Pass("procurement_recreated_row_rejects_stale_identity");

            var unsigned = Create(Read(a, SqlProcurementField.Note), "must reject signed");
            void Sign(bool before, bool after)
            {
                var sign = new SqlWriteIntent(Guid.NewGuid(), peer, "note_state_probe",
                    [new(new(SqlWriteEntity.Contract, document, "locked"), SqlWriteValue.From(before), SqlWriteValue.From(after))],
                    protocolEpoch: epoch);
                Applied(SqlWriteExecutor.Execute(cs, sign, new SqlNoteAdapterChecks.StateProbeAdapter()));
            }
            Sign(false, true);
            try
            {
                if (Execute(unsigned).State != SqlWriteExecutionState.Rejected)
                    throw new Exception("Signed procurement accepted stale edit.");
            }
            finally { Sign(true, false); }
            Pass("procurement_signed_document_remains_protected");
            outcomes.AddRange(SqlProcurementSupplierChecks.Run(cs, epoch, session, document, a, b));
            var financial = SqlFinancialArticleSnapshot.CaptureAsync(cs, document, includePlanningRows: true).GetAwaiter().GetResult();
            var financialGate = new SqlNoteFeedPublicationGate(financial.View, financial.Cursor);
            Fixture(b, true, false);
            Fixture(b, false, true);
            // Even direct scoped projection with a stale identity map must
            // refuse a replacement row; the journal path must also resync.
            using (var snapshot = conn.BeginTransaction(IsolationLevel.Snapshot))
            {
                try
                {
                    _ = SqlServerCostSummary.ReadFinancialRootRows(conn, snapshot, financial.View, [b], default);
                    throw new Exception("Stale financial procurement identity accepted.");
                }
                catch (SqlWriteDependencyException) { }
                snapshot.Commit();
            }
            var financialTicket = financialGate.TryBegin()!;
            var refresh = financial.ReadNextAsync(cs, financialTicket).GetAwaiter().GetResult();
            if (refresh.Next is not null || refresh.Readback.State != SqlNoteFeedRefreshState.RequiresResync ||
                !financialGate.Reject(refresh.Readback) || !ReferenceEquals(financialGate.Cursor, financial.Cursor))
                throw new Exception("Procurement replacement advanced stale financial cursor.");
            financialGate.Close();
            Pass("financial_procurement_replacement_rejects_stale_identity_and_requires_rebootstrap");
            outcomes.AddRange(SqlMixedCellChecks.Run(cs, epoch, session, document, row, a));
        }
        finally
        {
            Fixture(b, true, false);
            Fixture(a, true, false);
        }
        return outcomes.ToArray();
    }

    // Test-only writer to seed/remove existing procurement rows after protocol
    // installation. Business code does not admit creation/deletion here.
    private sealed class ExistingRowFixture(long contractId) : ISqlWriteAdapter
    {
        public string Kind => "procurement_fixture";
        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) => new([
            new(new(SqlWriteEntity.Contract, contractId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive),
            new(new(SqlWriteEntity.Position, intent.Changes.Single().Target.Id, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive)]);
        public void Validate(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent) { }
        public SqlWriteReceipt Apply(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
        {
            var change = intent.Changes.Single();
            using var cmd = new SqlCommand("""
                SET NOCOUNT ON;
                DECLARE @old bit=CASE WHEN EXISTS(SELECT 1 FROM dbo.procurement WHERE position_id=@id) THEN 1 ELSE 0 END;
                IF @old<>@before OR NOT EXISTS(SELECT 1 FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                    WHERE p.id=@id AND sy.contract_id=@contract)
                  THROW 51020,'Procurement fixture original mismatch',1;
                IF @after=1 INSERT dbo.procurement(position_id,stage,buy_name) SELECT id,N'plan',name FROM dbo.positions WHERE id=@id;
                ELSE DELETE dbo.procurement WHERE position_id=@id;
                SELECT @old,CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.procurement WHERE position_id=@id) THEN 1 ELSE 0 END AS bit);
                """, connection, transaction);
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = change.Target.Id;
            cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            cmd.Parameters.Add("@before", SqlDbType.Bit).Value = change.Expected.Value!;
            cmd.Parameters.Add("@after", SqlDbType.Bit).Value = change.Desired.Value!;
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) throw new InvalidDataException("Missing procurement fixture evidence.");
            return new(intent, [new(change.Target, SqlWriteValue.From(reader.GetBoolean(0)), SqlWriteValue.From(reader.GetBoolean(1)))]);
        }
    }
}
