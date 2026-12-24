namespace GmcSmeta.Core.Tests;

public sealed class PairedEmptyDopRestoreUiTests
{
    [Fact]
    public void Paired_snapshot_has_distinct_verified_restore_and_forget_without_standalone_fallback()
    {
        var dialog = App("TrashWindow.xaml.cs");
        Assert.Contains("if (row.Entry.IsPairedEmptyDop)", dialog);
        Assert.Contains("return row.Entry.PairedEmptyDopRestoreAvailable && row.Entry.StageOf is null && (forget || row.Entry.DaysLeft > 0);", dialog);
        var select = Between(dialog, "private async Task SelectScopedStageAsync", "private async Task ForgetAsync");
        var capture = select.IndexOf("SqlEmptyDopTrashRestoreCommand.CaptureOwnedEntryAsync", StringComparison.Ordinal);
        var legacy = select.IndexOf("SqlStandaloneTrashRestoreCommand.CaptureOwnedEntryAsync", StringComparison.Ordinal);
        var forget = select.IndexOf("SqlTrashForgetCommand.CaptureOwnedEntryAsync", StringComparison.Ordinal);
        Assert.True(forget >= 0 && forget < capture && capture < legacy);
        Assert.Contains("if (forget)", select[..forget]);
        Assert.Contains("else if (row.Entry.IsPairedEmptyDop)", select[forget..capture]);
        Assert.Contains("ScopedForgetSelection = discard;", select[select.IndexOf("if (accepted && SameSelection())", StringComparison.Ordinal)..]);
        Assert.Contains("row.Entry, shown, token", select[capture..legacy]);
        Assert.Contains("ScopedEmptyDopSelection = paired;", select[select.IndexOf("if (accepted && SameSelection())", StringComparison.Ordinal)..]);
        Assert.Contains("!CanSelectScoped(row, forget)", select);
    }

    [Fact]
    public void Paired_restore_in_both_owners_uses_native_receipt_and_does_not_repeat_write()
    {
        var shell = App("MainWindow.Trash.cs");
        Assert.Contains("dialog.ScopedEmptyDopSelection", shell);
        Assert.Contains("new SqlEmptyDopTrashRestoreCommand(nonce, paired, operation, _shellTrashSession)", shell);
        Assert.Contains("paired.AffectsLiveContract(id)", shell);
        var resumed = Between(shell, "var pending = _shellTrashPending!;", "private static bool TrashAffectsContract");
        Assert.Contains("ReconcileOwnedSchema32(pending.Connection, pending.Nonce, pending.Command.Intent)", resumed);
        Assert.Contains("ReadScopedLifecycleReceipt", resumed);
        Assert.DoesNotContain("EnqueueScoped", resumed);

        var estimate = App("EstimateView.ScopedStages.cs");
        Assert.Contains("dialog.ScopedEmptyDopSelection", estimate);
        Assert.Contains("ownerBeforeAdmission: () => !retired && submissionOwner()", estimate);
        Assert.Contains("shell.CanStartScopedTrashLifecycle", estimate);
        var readback = App("EstimateView.ScopedDiscount.cs");
        Assert.Contains("pendingReadback?.Receipt.GeneratedIdentity", readback);
        Assert.Contains("SqlEmptyDopTrashRestoreCommand", readback);
        var db = Path.Combine(AppResourceSource.AppDirectory(), "..", "GmcSmeta.Core", "Db");
        Assert.Contains("case SqlEmptyDopTrashRestoreCommand paired:", File.ReadAllText(Path.Combine(db, "SqlServerTrashRestore.cs")));
    }

    private static string App(string file) => File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(), file));

    private static string Between(string text, string from, string to) =>
        text[text.IndexOf(from, StringComparison.Ordinal)..text.IndexOf(to, StringComparison.Ordinal)];
}
