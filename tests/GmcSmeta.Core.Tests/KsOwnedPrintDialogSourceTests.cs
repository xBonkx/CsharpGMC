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
    public void OwnedPrintDialogDisplaysExactSnapshotButCannotEnterLegacyWriter()
    {
        var dialog = Source("KsRequisitesWindow.xaml.cs");
        var open = dialog.IndexOf("private async Task LoadOwnedAsync(", StringComparison.Ordinal);
        Assert.True(open >= 0, "S-01 requisites do not have a dedicated owned read route.");
        var owned = dialog[open..dialog.IndexOf("private async void Save_Click(", StringComparison.Ordinal)];
        Assert.Contains("ReadOwnedSnapshotAsync(_connectionString, owned.Nonce, _contractId, owned.Print.ObjectId, owned.Print.AgreementId, start, token)", owned);
        Assert.Contains("cursor.IsCompletedContinuationOf(owned.CurrentFloor())", owned);
        Assert.Contains("box.IsReadOnly = true;", owned);
        Assert.Contains("DisplayValues(values);", owned);
        Assert.Contains("RequisitesFields.IsEnabled = true;", owned);
        Assert.Contains("Сохранение в S-01 пока недоступно.", owned);
        Assert.Contains("if (_owned is not null) return;", dialog[dialog.IndexOf("private async void Save_Click(", StringComparison.Ordinal)..]);
        Assert.DoesNotContain("SqlServerKsRequisites.Save(", owned);
        Assert.DoesNotContain("ReadSnapshot(", owned);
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
