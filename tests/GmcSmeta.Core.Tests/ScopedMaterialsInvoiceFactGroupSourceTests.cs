using System.Reflection;
using System.Runtime.CompilerServices;
using GmcSmeta.Core.Db;

public sealed class ScopedMaterialsInvoiceFactGroupSourceTests
{
    [Fact]
    public void GroupFactUsesWholeShownGroupAndTerminalMembershipProof()
    {
        var grid = Source("App/EstimateView.Materials.cs");
        var fact = Source("App/EstimateView.Materials.InvoiceFact.cs");
        var command = Source("Core/Db/SqlProcurementFieldCommand.cs");
        var group = Source("Core/Db/SqlCostGroupOriginal.cs");

        Assert.Contains("PrepareScopedMaterialsInvoiceFactGroup(nonce, ids, value, groups.Single())", grid);
        Assert.Contains("_materialsTop.Where", fact);
        Assert.Contains(".Select(source => source.Id).Order().SequenceEqual(ids)", fact);
        Assert.Contains("ids.All(id => MatchesScopedMaterialsInvoiceFact(basis, id))", fact);
        Assert.Contains("original.ProcurementId == source.NativeProcurementId", fact);
        Assert.Contains("null => source.Fact is null", fact);
        Assert.Contains("FromOwnedMaterialInvoiceFacts(rows, groupKey)", command);
        Assert.Contains("result.RequireOwnedMaterialIdentities(identities)", group);
        var readback = command[command.IndexOf("internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> ReadRequestReceiptValues(", StringComparison.Ordinal)..];
        Assert.Contains("materialGroup?.RequireCurrent(connection, transaction);", readback);
        var terminal = command[command.IndexOf("internal SqlWriteReceipt ApplyAndRecord(", StringComparison.Ordinal)..];
        Assert.True(terminal.IndexOf("SqlWriteReceiptStore.Record(", StringComparison.Ordinal) <
            terminal.IndexOf("ReadRequestReceiptValues(", StringComparison.Ordinal));
        Assert.Contains("receipt.Changes.Any(change =>", terminal);
        Assert.Contains("materialGroup, reverse, materialInvoiceFact", command);
    }

    [Fact]
    public void AtomicFactGroupRetainsNullZeroAndBothPhysicalTargetsThroughOwnUndo()
    {
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var group = Guid.NewGuid();
        var rows = new[] { NativeFact(41, 90, 0d, epoch), NativeFact(42, 85, null, epoch) };
        var command = SqlProcurementFieldCommand.CreateOwnedMaterialInvoiceFactGroup(Guid.NewGuid().ToString("N"),
            rows, Guid.NewGuid(), session, "0", ("Фланец", "шт"), group);
        var intent = command.Intent;
        Assert.Equal(group, intent.AtomicGroupId);
        Assert.Equal(new long[] { 85, 90 }, intent.Changes.Select(change => change.Target.Id));
        Assert.Null(intent.Changes[0].Expected.Value);
        Assert.Equal(0d, intent.Changes[1].Expected.Value);
        Assert.All(intent.Changes, change => Assert.Equal(0d, change.Desired.Value));

        var membership = Assert.Single(intent.Expectations, evidence => evidence.Target.Field == "display_group");
        Assert.Equal(SqlWriteEntity.Contract, membership.Target.Entity);
        var scope = command.PrepareScope(intent).Requests;
        Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Contract, 12, SqlWriteScopeRole.Membership),
            SqlWriteLockMode.Shared), scope);
        foreach (var row in rows)
        {
            Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Procurement, row.ProcurementId,
                SqlWriteScopeRole.Field, "cost_price"), SqlWriteLockMode.Exclusive), scope);
            Assert.Contains(intent.Expectations, evidence => evidence.Target == row.Target("position_id") &&
                Equals(evidence.Expected.Value, row.PositionId));
        }

        // Include the second row's exact no-op witness in the confirmed receipt.
        var receipt = new SqlWriteReceipt(intent, intent.Changes.Select(change =>
            new SqlWriteAppliedChange(change.Target, change.Expected, change.Desired)));
        var result = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, receipt);
        Assert.Throws<InvalidOperationException>(() => command.CreateInverse(Guid.NewGuid(), result, Guid.NewGuid()));
        var undo = command.CreateInverse(session, result, Guid.NewGuid());
        Assert.True(undo.IsMaterialInvoiceFact);
        Assert.Equal(group, undo.Intent.AtomicGroupId);
        Assert.Contains(membership, undo.Intent.Expectations);
        Assert.Equal(intent.Changes.Select(change => change.Target), undo.Intent.Changes.Select(change => change.Target));
        Assert.All(undo.Intent.Changes, change => Assert.Equal(0d, change.Expected.Value));
        Assert.Null(undo.Intent.Changes[0].Desired.Value);
        Assert.Equal(0d, undo.Intent.Changes[1].Desired.Value);
    }

    [Fact]
    public void ClearingWholeGroupPreservesExactZeroAndNullAcrossUndoAndRedo()
    {
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var group = Guid.NewGuid();
        var command = SqlProcurementFieldCommand.CreateOwnedMaterialInvoiceFactGroup(Guid.NewGuid().ToString("N"),
            [NativeFact(41, 90, 0d, epoch), NativeFact(42, 85, null, epoch)],
            Guid.NewGuid(), session, "", ("Фланец", "шт"), group);
        Assert.All(command.Intent.Changes, change => Assert.Null(change.Desired.Value));

        SqlWriteExecutionResult Confirm(SqlProcurementFieldCommand action) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(action.Intent, action.Intent.Changes.Select(change =>
                new SqlWriteAppliedChange(change.Target, change.Expected, change.Desired))));
        var undo = command.CreateInverse(session, Confirm(command), Guid.NewGuid());
        Assert.All(undo.Intent.Changes, change => Assert.Null(change.Expected.Value));
        Assert.Null(undo.Intent.Changes[0].Desired.Value);
        Assert.Equal(0d, undo.Intent.Changes[1].Desired.Value);
        var redo = undo.CreateInverse(session, Confirm(undo), Guid.NewGuid());
        Assert.Equal(group, redo.Intent.AtomicGroupId);
        Assert.Equal(command.Intent.Changes.ToArray(), redo.Intent.Changes.ToArray());
        var membership = Assert.Single(command.Intent.Expectations, item => item.Target.Field == "display_group");
        Assert.Contains(membership, redo.Intent.Expectations);
    }

    private static SqlProcurementFieldOriginal NativeFact(long position, long procurement, double? value, Guid epoch)
    {
        // Substitute only the SqlDataReader-backed baseline; exercise the real
        // procurement original, atomic command constructor, receipt and inverse.
        var basis = (SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string property, object value) => typeof(SqlNoteWriteBaseline)
            .GetField($"<{property}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(basis, value);
        Set(nameof(basis.Schema32Fixture), true);
        Set(nameof(basis.ProtocolEpoch), epoch);
        Set(nameof(basis.ContractId), 12L);
        Set(nameof(basis.ObjectId), 13L);
        Set(nameof(basis.SystemId), 14L);
        Set(nameof(basis.PositionId), position);
        Set(nameof(basis.Field), "note");
        Set(nameof(basis.Name), SqlWriteValue.From("Фланец"));
        Set(nameof(basis.Unit), SqlWriteValue.From("шт"));
        Set(nameof(basis.CatalogId), SqlWriteValue.From(null));
        Set(nameof(basis.Form), SqlWriteValue.From(null));
        Set(nameof(basis.OriginalNote), SqlWriteValue.From(null));
        return new(basis, procurement, SqlProcurementField.FactCost, SqlWriteValue.From(value), null);
    }

    private static string Source(string file)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App")))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta." + file));
    }
}
