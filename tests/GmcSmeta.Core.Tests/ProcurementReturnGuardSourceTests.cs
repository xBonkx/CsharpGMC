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
        var call = source.IndexOf("if (!ConfirmMovementReturn(Window.GetWindow(this),kind,items,date)) return;", confirm, StringComparison.Ordinal);
        var guard = source.IndexOf("!operation.IsCurrent() || !CurrentBuyingSelection(chosen)", call, StringComparison.Ordinal);
        var write = source.IndexOf("operation.BeginWrite()", guard, StringComparison.Ordinal);
        Assert.True(confirm >= 0 && call > confirm && guard > call && write > guard);

        // The extracted confirmation is still an explicit Yes, with No as the safe default.
        var helperStart = source.IndexOf("private static bool ConfirmMovementReturn(", StringComparison.Ordinal);
        var helperEnd = source.IndexOf("private bool CanUndoSelectedReceipt(", helperStart, StringComparison.Ordinal);
        Assert.True(helperStart >= 0 && helperEnd > helperStart);
        var helper = source[helperStart..helperEnd];
        Assert.Contains("MessageBox.Show(owner,", helper);
        Assert.Contains("MessageBoxButton.YesNo, MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes;", helper);

        // The scoped return must use that same confirmation before rechecking the
        // frozen offer and preparing/submitting the typed command.
        var scoped = source.IndexOf("private void OpenScopedObjectReturn(", StringComparison.Ordinal);
        var scopedCall = source.IndexOf("if(!ConfirmMovementReturn(owner,\"back\",dialog.Items,date))return;", scoped, StringComparison.Ordinal);
        var scopedGuard = source.IndexOf("if(!Current() || !offer.MatchesScreen(nonce,basis,observed,item.PositionId))", scopedCall, StringComparison.Ordinal);
        var scopedCreate = source.IndexOf("var command=offer.CreateCommand(", scopedGuard, StringComparison.Ordinal);
        var scopedWrite = source.IndexOf("SubmitScopedBuyPrepared(SqlWriteExecutor.Prepare(command.Intent, command)", scopedCreate, StringComparison.Ordinal);
        Assert.True(scoped >= 0 && scopedCall > scoped && scopedGuard > scopedCall && scopedCreate > scopedGuard && scopedWrite > scopedCreate);
        Assert.Contains("if(!Current() || command.PositionId!=item.PositionId", source[scopedCreate..scopedWrite]);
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
