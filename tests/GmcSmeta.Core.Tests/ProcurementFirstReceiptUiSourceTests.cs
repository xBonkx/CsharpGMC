namespace GmcSmeta.Core.Tests;

public sealed class ProcurementFirstReceiptUiSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file))) root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    [Fact]
    public void FirstReceiptUsesTheCommonOwnedMenuAndCannotReachLegacyMovementWriter()
    {
        var menu = Source("ProcurementPane.Navigation.cs");
        Assert.Contains("var hasFirstReceipt = CanOpenScopedFirstReceipt(selection);", menu);
        Assert.Contains("await OpenScopedFirstReceiptAsync(selection);", menu);
        Assert.Contains("enabled: hasFirstReceipt", menu);
        Assert.Contains("if (PopulateScopedBulkStatusMenu(scopedMenu,", menu);
        Assert.Contains("PopulateScopedBulkStatusMenu(MovementMenu, selected, includeSupplier: true)", Source("ProcurementPane.xaml.cs"));
        var flows = Source("ProcurementPane.MovementFlows.cs");
        var open = flows.IndexOf("private async Task OpenScopedFirstReceiptAsync(", StringComparison.Ordinal);
        var legacy = flows.IndexOf("private async Task OpenMovementDialogAsync(", StringComparison.Ordinal);
        Assert.True(open >= 0 && legacy > open);
        var scoped = flows[..legacy];
        Assert.Contains("selected is [var row]", scoped);
        Assert.Contains("SqlServerProcurement.CanSelectFirstReceipt(basis, row.PositionId)", scoped);
        Assert.Contains("!HasUnsubmittedBuyDetails()", scoped);
        var preflight = scoped.IndexOf("CanOfferFirstReceiptAsync(connection, nonce, observed)", StringComparison.Ordinal);
        var dialog = scoped.IndexOf("new ProcurementMovementDialog(\"in\", selected, firstReceiptOnly: true)", StringComparison.Ordinal);
        var prepare = scoped.IndexOf("await SqlServerProcurement.PrepareFirstReceiptAsync", StringComparison.Ordinal);
        var enqueue = scoped.IndexOf("SubmitScopedBuyPrepared(SqlWriteExecutor.Prepare(command.Intent, command), basis, reviewedEdit: true)", StringComparison.Ordinal);
        Assert.True(preflight >= 0 && dialog > preflight && prepare > dialog && enqueue > prepare);
        Assert.Contains("!Current() || dialog.Items is not [var item]", scoped[dialog..prepare]);
        Assert.Contains("!Current() || command.PositionId != item.PositionId", scoped[prepare..enqueue]);
        Assert.Contains("ReferenceEquals(basis, _scopedBuySnapshot)", scoped);
        Assert.Contains("ReferenceEquals(observed, _scopedBuyHistoryCursor)", scoped);
        Assert.Contains("selection == _scopedBuySelectionVersion", scoped);
        Assert.Contains("basis.ReviewedRows?.Includes(displayed.PositionId, procurement) != false", scoped);
        Assert.Contains("следующую поставку этой позиции здесь не провести", Source("ProcurementMovementDialog.cs"));
        Assert.DoesNotContain("AddMovements(", scoped);
        Assert.DoesNotContain("TryBeginOperation(", scoped);
    }

    [Fact]
    public void FirstReceiptOnlyPublishesUndoFromTheMatchingNativeFullSnapshot()
    {
        var loader = Source("ProcurementPane.Loading.cs");
        var full = loader.IndexOf("await SqlServerProcurement.ReadOwnedFirstReceiptAsync", StringComparison.Ordinal);
        Assert.True(full >= 0);
        var native = loader.IndexOf("RequireScopedBuyReadback(pending, scoped!)", full, StringComparison.Ordinal);
        Assert.True(native > full);
        var publish = loader.IndexOf("_scopedBuySnapshot = scoped;", native, StringComparison.Ordinal);
        Assert.True(publish > native);
        var finish = loader.IndexOf("CompleteScopedBuyReadback(pending", publish, StringComparison.Ordinal);
        Assert.True(finish > publish);
        var sparse = Source("ProcurementPane.Incremental.cs");
        Assert.Contains("or SqlServerProcurement.OwnedFirstReceipt) return false;", sparse);
        var fifo = Source("ProcurementPane.ScopedCells.cs");
        Assert.Contains("movement.MatchesReadback(current, _scopedBuySession, result)", fifo);
        Assert.Contains("_scopedBuySnapshot?.ConfirmedFirstReceipt is { MatchesCurrent: true } proof", fifo);
        Assert.Contains("SqlServerProcurement.OwnedExtraEdit or SqlServerProcurement.OwnedFirstReceipt", fifo);
        Assert.Contains("movement.CreateInverse(_scopedBuySession, previous.Result, proof, Guid.NewGuid())", fifo);
        Assert.Contains("SubmitScopedBuyPrepared(inverse, basis, undo ? -1 : 1, previous)", fifo);
        Assert.Contains("if (historyRetained && !irreversible)", fifo);
        Assert.Contains("SqlWriteExecutor.ReconcileOwnedSchema32(_connectionString, nonce, pending.Command.Intent)", fifo);
        Assert.Contains("повторная отправка запрещена.", fifo);
    }
}
