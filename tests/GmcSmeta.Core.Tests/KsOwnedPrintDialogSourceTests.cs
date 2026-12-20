namespace GmcSmeta.Core.Tests;

public sealed class KsOwnedPrintDialogSourceTests
{
    [Fact]
    public void PrintMenuUsesItsOwnCompletedOwnedCursorWithoutRequiringInitialCosts()
    {
        var menu = Source("ContractActsWorkspace.Commands.cs");
        var handler = Source("ContractActsWorkspace.xaml.cs");
        Assert.Contains("RequisitesMenuItem.IsEnabled = target is { ScopedNonce: null } or { PrintScope: not null };", menu);
        Assert.Contains("_allActs?.CaptureOwnedPrintRequisitesTarget(_contractId) is not null", menu);
        Assert.Contains("IsCurrentSettingsBinding(target)", handler);
        Assert.Contains("current.Cursor.IsCompletedContinuationOf(print.Cursor)", handler);
        Assert.Contains("new KsRequisitesWindow(target.Connection, target.Document, nonce, print, CurrentFloor)", handler);
        Assert.Contains("new KsRequisitesWindow(target.Connection, target.Document, LegacyTargetCurrent)", handler);
    }

    [Fact]
    public void OwnedPrintDialogOnlyOpensTheAdmittedFieldAndNeverEntersLegacyWriter()
    {
        var dialog = Source("KsRequisitesWindow.xaml.cs");
        var open = dialog.IndexOf("private async Task LoadOwnedAsync(", StringComparison.Ordinal);
        Assert.True(open >= 0, "S-01 requisites do not have a dedicated owned read route.");
        var owned = dialog[open..dialog.IndexOf("private async void Save_Click(", StringComparison.Ordinal)];
        Assert.Contains("ReadOwnedEditableSnapshotAsync(", owned);
        Assert.Contains("cursor.IsCompletedContinuationOf(owned.CurrentFloor())", owned);
        Assert.Contains("box.IsReadOnly = true;", owned);
        Assert.Contains("DisplayValues(values);", owned);
        Assert.Contains("RequisitesFields.IsEnabled = true;", owned);
        Assert.Contains("SitePartBox.IsReadOnly = editable is null;", owned);
        Assert.Contains("SaveButton.Visibility = editable is null ? Visibility.Collapsed : Visibility.Visible;", owned);
        Assert.Contains("if (_owned is { } owned) { await SaveOwnedAsync(owned); return; }", dialog[dialog.IndexOf("private async void Save_Click(", StringComparison.Ordinal)..]);
        Assert.DoesNotContain("SqlServerKsRequisites.Save(", owned);
        Assert.DoesNotContain("ReadSnapshot(", owned);
    }

    [Fact]
    public void OwnedSaveChecksTheExactReceiptAndReadsBackWithoutRepeatingAnUncertainWrite()
    {
        var route = Source("KsRequisitesWindow.Scoped.cs");
        Assert.Contains("SqlKsSitePartCommand.Create(", route);
        var retry = route.IndexOf("if (_attempt is { } previous)", StringComparison.Ordinal);
        var prepare = route.IndexOf("SqlWriteExecutor.Prepare(", StringComparison.Ordinal);
        Assert.True(retry >= 0 && prepare > retry);
        Assert.Contains("await ResolveOwnedAsync(owned, previous);", route[retry..prepare]);
        Assert.Contains("queue.EnqueueScoped(prepared, ticket)", route);
        Assert.Contains("ticket?.DiscardIfUnused()", route);
        Assert.Contains("queue.SealScopedAndDrainAsync()", route);
        Assert.Contains("SqlWriteExecutor.ReconcileOwnedSchema32(", route);
        Assert.Contains("journalOnly: true", route);
        Assert.Contains("ReadOwnedEditableSnapshotAsync(", route);
        Assert.Contains(".MatchesReadback(_session, result, editable)", route);
        Assert.DoesNotContain("SqlServerKsRequisites.Save(", route);
    }

    private static string Source(string file)
    {
        const string app = "src/GmcSmeta.App";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, app))) root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, app, file));
    }
}
