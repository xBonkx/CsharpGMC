using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class SqlCostGroupMarkupChecks
{
    internal static string[] Run(string cs, Guid epoch, Guid session, int document, long row)
    {
        using var conn = new SqlConnection(cs);
        conn.Open();
        using (var register = new SqlCommand("""
            INSERT dbo.gmc_write_adapters VALUES
              (N'position_work_sell_markup',2,1),(N'position_work_sell_markup_history',2,1)
            """, conn)) register.ExecuteNonQuery();
        var outcomes = new List<string>();
        void Pass(string name) { outcomes.Add(name); Console.WriteLine("PASS " + name); }
        var a = row + 46;
        var b = a + 1;
        var peer = Guid.NewGuid();
        SqlPurchasePriceOriginal Read(long id, SqlPositionNumericField field) =>
            SqlPurchasePriceOriginal.ReadOriginal(cs, document, id, field);
        SqlWriteExecutionResult Execute(SqlPurchasePriceKeyCommand command) =>
            SqlWriteExecutor.Execute(cs, command.Intent, command);
        SqlWriteExecutionResult Applied(SqlWriteExecutionResult result)
        {
            if (result.State != SqlWriteExecutionState.ConfirmedApplied)
                throw new Exception("Group or markup command failed: " + result.ErrorType + "/" + result.SqlErrorNumber);
            return result;
        }
        void Set(long id, SqlPositionNumericField field, string input) =>
            Applied(Execute(SqlPurchasePriceKeyCommand.Create(Read(id, field), Guid.NewGuid(), peer, input)));
        void Expect(long id, SqlPositionNumericField field, object? value)
        {
            if (!Read(id, field).NumericValue.Equals(SqlWriteValue.From(value)))
                throw new Exception("Unexpected value " + id + "/" + field);
        }
        void Rename(long id, SqlWriteValue before, SqlWriteValue after)
        {
            var intent = new SqlWriteIntent(Guid.NewGuid(), peer, "note_state_probe",
                [new(new(SqlWriteEntity.Position, id, "name"), before, after)], protocolEpoch: epoch);
            Applied(SqlWriteExecutor.Execute(cs, intent, new GroupRenameProbe(document)));
        }
        var first = Read(a, SqlPositionNumericField.WorkCost);
        var second = Read(b, SqlPositionNumericField.WorkCost);
        var unique = SqlWriteValue.From("S1_GROUP_" + Guid.NewGuid().ToString("N"));
        Rename(a, first.Identity.Name, unique);
        try
        {
            var current = Read(a, SqlPositionNumericField.WorkCost);
            var sameUnit = Equals(current.Identity.Unit.Value, second.Identity.Unit.Value);
            if (!sameUnit) throw new Exception("Group fixture requires matching units.");
            SqlCostGroupOriginal group;
            IReadOnlyList<SqlPurchasePriceOriginal> basis;
            using (var snap = conn.BeginTransaction(IsolationLevel.Snapshot))
            {
                group = SqlCostGroupOriginal.Capture(conn, snap, document, SqlCostGroupMode.Same, [a],
                    name: " " + ((string)unique.Value!).ToLowerInvariant() + " ", unit: (string?)current.Identity.Unit.Value);
                basis = SqlPurchasePriceOriginal.ReadOriginals(conn, snap, [(document, a)], SqlPositionNumericField.WorkCost);
                snap.Commit();
            }
            var input = new Dictionary<long, string> { [a] = "30" };
            var grouped = SqlPurchasePriceKeyCommand.CreateDisplayGroup(group, basis, Guid.NewGuid(), session, input, Guid.NewGuid());
            if (!grouped.Intent.Expectations.Any(e => e.Target.Field == "display_group") ||
                group.ProtocolEpoch != epoch) throw new Exception("Group membership missing in immutable intent.");
            Rename(b, second.Identity.Name, unique);
            try
            {
                var rejected = Execute(grouped);
                if (rejected.State != SqlWriteExecutionState.Rejected || rejected.Conflict is not null)
                    throw new Exception("A new group member did not reject stale command.");
                Expect(a, SqlPositionNumericField.WorkCost, basis[0].NumericValue.Value);
                try
                {
                    using var snap = conn.BeginTransaction(IsolationLevel.Snapshot);
                    _ = SqlCostGroupOriginal.Capture(conn, snap, document, SqlCostGroupMode.Same, [a],
                        name: (string)unique.Value!, unit: (string?)current.Identity.Unit.Value);
                    throw new Exception("Incomplete group captured.");
                }
                catch (SqlWriteDependencyException) { }
                SqlCostGroupOriginal complete;
                IReadOnlyList<SqlPurchasePriceOriginal> both;
                using (var snap = conn.BeginTransaction(IsolationLevel.Snapshot))
                {
                    complete = SqlCostGroupOriginal.Capture(conn, snap, document, SqlCostGroupMode.SupplierSame, [b, a],
                        name: (string)unique.Value!, unit: (string?)current.Identity.Unit.Value, supplier: "");
                    both = SqlPurchasePriceOriginal.ReadOriginals(conn, snap, [(document, a), (document, b)], SqlPositionNumericField.WorkCost);
                    snap.Commit();
                }
                var full = SqlPurchasePriceKeyCommand.CreateDisplayGroup(complete, both, Guid.NewGuid(), session,
                    both.ToDictionary(o => o.PositionId, _ => "47"), Guid.NewGuid());
                var ack = Applied(Execute(full));
                Expect(a, SqlPositionNumericField.WorkCost, 47d);
                Expect(b, SqlPositionNumericField.WorkCost, 47d);
                Applied(Execute(full.CreateInverse(session, ack, Guid.NewGuid())));
                foreach (var original in both) Expect(original.PositionId, SqlPositionNumericField.WorkCost, original.NumericValue.Value);
                Pass("cost_group_exact_membership_rejects_entering_row_and_accepts_complete_group");
            }
            finally { Rename(b, unique, second.Identity.Name); }
        }
        finally { Rename(a, unique, first.Identity.Name); }

        Set(a, SqlPositionNumericField.WorkCost, "100");
        Set(b, SqlPositionNumericField.WorkCost, "");
        Set(a, SqlPositionNumericField.WorkSell, "80");
        Set(b, SqlPositionNumericField.WorkSell, "19");
        SqlPurchasePriceKeyCommand Markup()
        {
            using var snap = conn.BeginTransaction(IsolationLevel.Snapshot);
            var originals = SqlPurchasePriceOriginal.ReadMarkupOriginals(conn, snap, [(document, a), (document, b)]);
            snap.Commit();
            return SqlPurchasePriceKeyCommand.CreateMarkup(originals, Guid.NewGuid(), session, 25m, Guid.NewGuid());
        }
        var stale = Markup();
        Set(a, SqlPositionNumericField.WorkCost, "120");
        var refusal = Execute(stale);
        if (refusal.State != SqlWriteExecutionState.Rejected || refusal.Conflict is not null)
            throw new Exception("Stale markup source cost was accepted.");
        Expect(a, SqlPositionNumericField.WorkSell, 80d);
        Expect(b, SqlPositionNumericField.WorkSell, 19d);
        Pass("summary_markup_changed_source_rejects_whole_selection");

        var command = Markup();
        Set(a, SqlPositionNumericField.Quantity, "2*9");
        var formulas = Read(a, SqlPositionNumericField.Quantity).Formulas;
        var ack2 = Applied(Execute(command));
        Expect(a, SqlPositionNumericField.WorkSell, 150d);
        Expect(b, SqlPositionNumericField.WorkSell, 19d);
        if (ack2.Receipt?.Changes.Count != 2 || ack2.Receipt.Changes.Count(c => c.Before.Equals(c.After)) != 1 ||
            !Read(a, SqlPositionNumericField.Quantity).Formulas.Equals(formulas))
            throw new Exception("Markup lost skipped row evidence or peer formulas.");
        Applied(Execute(command.CreateInverse(session, ack2, Guid.NewGuid())));
        Expect(a, SqlPositionNumericField.WorkSell, 80d);
        Expect(b, SqlPositionNumericField.WorkSell, 19d);
        Pass("summary_markup_preserves_null_cost_skip_and_foreign_formula_and_own_inverse");

        var scope = Markup();
        var cost = SqlPurchasePriceKeyCommand.Create(Read(a, SqlPositionNumericField.WorkCost), Guid.NewGuid(), peer, "121");
        var qty = SqlPurchasePriceKeyCommand.Create(Read(a, SqlPositionNumericField.Quantity), Guid.NewGuid(), peer, "20");
        if (!scope.PrepareScope(scope.Intent).ConflictsWith(cost.PrepareScope(cost.Intent)) ||
            scope.PrepareScope(scope.Intent).ConflictsWith(qty.PrepareScope(qty.Intent)))
            throw new Exception("Markup source scope is missing or overbroad.");
        Pass("summary_markup_locks_exact_source_cost_not_unrelated_quantity");
        return outcomes.ToArray();
    }

    private sealed class GroupRenameProbe(long contractId) : ISqlWriteAdapter
    {
        private readonly SqlNoteAdapterChecks.StateProbeAdapter inner = new();
        public string Kind => inner.Kind;
        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) => new(inner.PrepareScope(intent).Requests.Append(
            new(new(SqlWriteEntity.Contract, contractId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive)));
        public void Validate(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent) =>
            inner.Validate(connection, transaction, intent);
        public SqlWriteReceipt Apply(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent) =>
            inner.Apply(connection, transaction, intent);
    }
}
