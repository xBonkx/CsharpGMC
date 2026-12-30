using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class EmptyKpTrashReceiptUiSourceTests
{
    [Fact]
    public void StandaloneDocumentReceiptIsVisibleForEmptyAndPopulatedBeforeConfirmingRestore()
    {
        var markup = XDocument.Parse(Source("TrashWindow.xaml"));
        XNamespace wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var number = Assert.Single(markup.Descendants(wpf + "DataGridTextColumn")
            .Where(column => (string?)column.Attribute("Header") == "№ записи"));
        Assert.Equal("{Binding DocumentEntryNumber}", (string?)number.Attribute("Binding"));
        Assert.Equal("True", (string?)number.Attribute("IsReadOnly"));
        Assert.Equal("Collapsed", (string?)number.Attribute("Visibility"));

        var window = Source("TrashWindow.xaml.cs");
        Assert.Contains("DocumentEntryNumberColumn.Visibility = Visibility.Visible;", window);
        Assert.Contains("Entry is { Kind: \"contract\", StageOf: null }", window);
        Assert.Contains("Entry.Id.ToString(CultureInfo.InvariantCulture)", window);
        Assert.Contains("!forget && (standalone is not null || paired is not null) && row.DocumentEntryNumber.Length > 0", window);
        Assert.Contains("Запись №{row.DocumentEntryNumber}", window);

        var move = Source("MainWindow.EmptyKpTrash.cs");
        Assert.Contains("Запись №{loaded.Entry}", move);
        Assert.Contains("этот номер в столбце «№ записи»", move);
    }

    [Fact]
    public void ProtectedKpSnapshotSupportsOnlyAdmittedRestoreAndNeverPermanentDelete()
    {
        var window = Source("TrashWindow.xaml.cs");
        Assert.Contains("ProtectedKpSnapshot => Entry.IsProcurementKpSnapshot || Entry.IsLegacyAreaKpSnapshot", window);
        Assert.Contains("Entry.IsProcurementKpSnapshot && Entry.ProcurementSnapshotRestoreAvailable", window);
        Assert.Contains("Entry.IsLegacyAreaKpSnapshot && Entry.LegacyAreaSnapshotRestoreAvailable", window);
        Assert.Contains("if (row.ProtectedKpSnapshot)", window);
        Assert.Contains("return !forget && row.ProtectedKpRestoreAvailable && row.Entry.StageOf is null;", window);
        Assert.DoesNotContain("return !forget && row.ProtectedKpRestoreAvailable && row.Entry.StageOf is null && row.Entry.DaysLeft", window);
        Assert.Contains("!rows.Any(row=>row.ProtectedKpSnapshot)", window);
        Assert.Contains("!row.ProtectedKpSnapshot&&row.Entry.StageOf==full", window);
        Assert.Contains("standalone is { HasLegacyArea: true }", window);
        Assert.Contains("standalone is { ProcurementCount: > 0 } withProcurement", window);
        Assert.Contains("Закупочных записей: {withProcurement.ProcurementCount}", window);
    }

    [Fact]
    public void RecoveryUsesOwnerStateCapturedBeforeTheUnknownWrite()
    {
        var move = Source("MainWindow.EmptyKpTrash.cs").ReplaceLineEndings("\n");
        Assert.Contains("long Visit, long Generation, object? Page, NavigationMode Mode", move);
        Assert.Contains("() => { if (_openDocumentId==doc.Id) ShowEmptyPage(); }", move);
        var submit = move.IndexOf("if (ticket.HasQueueAdmission) onAdmission?.Invoke();", StringComparison.Ordinal);
        var capture = move.IndexOf("if (ticket.HasQueueAdmission)\n                pending = _emptyKpTrashPending = pending with", submit, StringComparison.Ordinal);
        var awaitCompletion = move.IndexOf("ack = await completion;", capture, StringComparison.Ordinal);
        Assert.True(submit >= 0 && capture > submit && awaitCompletion > capture);
        var finish = move[move.IndexOf("private async Task FinishEmptyKpTrashAsync", StringComparison.Ordinal)..];
        var reconcile = finish.IndexOf("SqlWriteExecutor.ReconcileOwnedSchema32(pending.Connection, pending.Nonce, command.Intent)", StringComparison.Ordinal);
        var fence = finish.IndexOf("if (!SameShell()) throw new SqlWriteDependencyException(\"Подключение изменилось после сверки.\")", reconcile, StringComparison.Ordinal);
        var nonApp = finish.IndexOf("SqlWriteReceipt.IsConfirmedNonApplication(session, command.Intent, result, journalOnly: true)", StringComparison.Ordinal);
        Assert.True(reconcile >= 0 && fence > reconcile && nonApp > fence);
        Assert.Contains("var session=pending.Session;",finish);
        Assert.Contains("CurrentMode,_emptyKpTrashSession);",move);
        var owner = finish.IndexOf("var visit = pending.Visit;", StringComparison.Ordinal);
        var compare = finish.IndexOf("visit != _estimateOpenGeneration || generation != _navigationDataGeneration", StringComparison.Ordinal);
        Assert.True(reconcile >= 0 && compare > reconcile);
        Assert.DoesNotContain("var visit = _estimateOpenGeneration;", finish);
        Assert.DoesNotContain("var page = PageHost.Content;", finish);
        Assert.True(owner >= 0);
        Assert.Contains("var page = pending.Page;", finish);
        Assert.Contains("var mode = pending.Mode;", finish);
    }

    private static string Source(string name)
    {
        var path = Path.Combine("src", "GmcSmeta.App", name);
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, path))) root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, path));
    }
}
