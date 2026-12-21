using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialsExplicitComponentSupplierClearTests
{
    [Fact]
    public void SupplierMenuDispatchesOnlyExplicitComponentClearsWithoutAGroupProof()
    {
        var source = AppResourceSource.ReadSource("EstimateView.Materials.Supplier.cs");
        Assert.Contains("rows.All(row => row is { IsSub: true, IsGroup: false, IsSystemHeader: false })", source);
        Assert.Contains("basis.Originals[id].NativeParentId == parent", source);
        Assert.Contains("choice is null && groups.Count == 0 &&", source);
        Assert.Contains("!mixedComponentClear && !explicitComponentClear", source);
        Assert.Contains("ClearMaterialsAsync(\"supplier\", \"поставщика\", ids, _materialsRevision, null)", source);
        Assert.Contains("AssignOwnedMaterialSupplier(nonce", source);
    }

    [Fact]
    public void ComponentClearRechecksTheConfirmedSelectionBeforeFifoAdmission()
    {
        var source = AppResourceSource.ReadSource("EstimateView.Materials.cs");
        var start = source.IndexOf("var independentComponentsClear =", StringComparison.Ordinal);
        var end = source.IndexOf("ownerBeforeAdmission: exactClear ? ExactClearCurrent : null", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var route = source[start..end];
        Assert.Contains("independentComponentsClear || field == \"cost_price\" && selection.Length > 1", route);
        var guard = route[route.IndexOf("bool ExactClearCurrent()", StringComparison.Ordinal)..
            route.IndexOf("if (MessageBox.Show", StringComparison.Ordinal)];
        Assert.Contains("supplierContextCurrent?.Invoke() != false", guard);
        Assert.Contains("SequenceEqual(selection, ReferenceEqualityComparer.Instance)", guard);
    }

    [Fact]
    public void ExistingWriterClearsOnlySupplierIdsAndUndoRestoresEachSupplier()
    {
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var nonce = Guid.NewGuid().ToString("N");
        using var rows = new DataTable();
        foreach (var type in new[] { typeof(Guid), typeof(long), typeof(long), typeof(string), typeof(string),
            typeof(long), typeof(string), typeof(string), typeof(string), typeof(string) })
            rows.Columns.Add(null, type);
        rows.Rows.Add(epoch, 10L, 9L, "Деталь", "шт", DBNull.Value, DBNull.Value, "КП", "В1", "");
        using var reader = rows.CreateDataReader();
        Assert.True(reader.Read());
        SqlProcurementFieldOriginal Component(long position, long parent, long supplier, string name, string source) =>
            new(new SqlNoteWriteBaseline(reader, 7, position, schema32Fixture: true), position + 100,
                SqlProcurementField.Supplier, SqlWriteValue.From(supplier), SqlWriteValue.From(source), name,
                nativeParentId: parent, materialSupplier: true);
        var selected = new[] { Component(11, 5, 23, "A", "buy"), Component(12, 6, 24, "Цех Б", "shop") };
        var command = SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce, selected, Guid.NewGuid(), session,
            null, Guid.NewGuid(), []);
        Assert.NotNull(command.Intent.AtomicGroupId);
        Assert.Null(command.MaterialSupplierTransition);
        Assert.Contains(command.Intent.Expectations, x =>
            x.Target == new SqlWriteTarget(SqlWriteEntity.Position, 11, "parent_id") && x.Expected.Value is 5L);
        Assert.Contains(command.Intent.Expectations, x =>
            x.Target == new SqlWriteTarget(SqlWriteEntity.Position, 12, "parent_id") && x.Expected.Value is 6L);
        Assert.All(command.Intent.Changes, change =>
        {
            if (change.Target.Field == "supplier_id") Assert.Null(change.Desired.Value);
            else { Assert.Equal("source", change.Target.Field); Assert.Equal(change.Expected, change.Desired); }
        });
        var result = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(x => new SqlWriteAppliedChange(x.Target, x.Expected, x.Desired))));
        var undo = command.CreateInverse(session, result, Guid.NewGuid());
        Assert.Equal(new object?[] { 23L, 24L }, undo.Intent.Changes.Where(x => x.Target.Field == "supplier_id").Select(x => x.Desired.Value));
        Assert.Throws<SqlWriteDependencyException>(() => SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce,
            selected, Guid.NewGuid(), session, new SqlSupplierChoice(42, "Другой", epoch), Guid.NewGuid(), []));
    }
}
