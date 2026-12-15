namespace GmcSmeta.Core.Tests;

public sealed class ProcurementReturnGuardSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", file));
    }

    [Fact]
    public void ReturnRequiresExplicitConfirmationAndCurrentSelection()
    {
        var source = Source("GmcSmeta.App/ProcurementPane.MovementFlows.cs");
        var confirm = source.IndexOf("if (kind is \"back\" or \"back_supplier\")", StringComparison.Ordinal);
        var guard = source.IndexOf("!operation.IsCurrent() || !CurrentBuyingSelection(chosen)", confirm, StringComparison.Ordinal);
        var write = source.IndexOf("operation.BeginWrite()", guard, StringComparison.Ordinal);
        Assert.True(confirm >= 0 && guard > confirm && write > guard);
        Assert.Contains("MessageBoxResult.No", source[confirm..guard]);
        var ui = Source("GmcSmeta.App/ProcurementPane.xaml.cs");
        Assert.Contains("_owner._snapshotDay == DateTime.Today", ui);
    }

    [Fact]
    public void EditingReturnConfirmsQuantityAndRechecksHistoryBeforeWrite()
    {
        var source = Source("GmcSmeta.App/ProcurementPane.MovementFlows.cs");
        var confirm = source.IndexOf("Подтверждение изменения возврата", StringComparison.Ordinal);
        var guard = source.IndexOf("!CurrentHistoryTarget(position, movement, operation.Revision)", confirm, StringComparison.Ordinal);
        var write = source.IndexOf("operation.BeginWrite()", guard, StringComparison.Ordinal);
        Assert.True(confirm >= 0 && guard > confirm && write > guard);
        Assert.Contains("MessageBoxResult.No", source[confirm..guard]);
    }

    [Fact]
    public void CommittedWriteCannotReportReadbackWhenNoSnapshotWasPublished()
    {
        var source = Source("GmcSmeta.App/ProcurementPane.Incremental.cs");
        Assert.Contains("if (!await ReloadAsync(preserveStatus: true))", source);
        Assert.Contains("окно закрыто до сверки", source);
        Assert.Contains("_needsReloadAfterAttach = true", source);
        Assert.Contains("Обновите таблицу, не повторяйте запись.", source);
    }

    [Fact]
    public void UnknownMovementKindCannotBeEditedOrDeleted()
    {
        var sql = Source("GmcSmeta.Core/Db/SqlServerProcurement.cs");
        Assert.Contains("kind is \"in\" or \"out\" or \"back\" or \"back_supplier\"", sql);
        Assert.Contains("IndependentMovementError(movement?.Id, movement?.PositionId, movement?.Kind", sql);
        var edit = Source("GmcSmeta.Core/Db/SqlServerProcurement.Movements.cs");
        Assert.Contains("AND m.shipment_id IS NULL AND m.kind IN (N'in',N'out',N'back',N'back_supplier')", edit);
        Assert.Contains("IndependentMovementError(before.Id, before.PositionId, before.Kind, before.ShipmentId", edit);
    }
}
