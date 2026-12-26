namespace GmcSmeta.Core.Tests;

public sealed class KsDraftNoticeSourceTests
{
    [Fact]
    public void NormalDraftHasNoModeHintAndRealReadOnlyRemainsVisible()
    {
        var scoped = Source("ActsEditorView.ScopedWrites.cs");
        var slice = scoped[scoped.IndexOf("private void ApplyScopedInputAccess()", StringComparison.Ordinal)..
            scoped.IndexOf("private static string FormatChargeInput", StringComparison.Ordinal)];
        Assert.DoesNotContain("доступны проверенные операции", scoped);
        Assert.DoesNotContain("согласованный снимок КС", Source("ActsEditorView.xaml.cs"));
        Assert.Contains("Акт подписан", slice);
        Assert.Contains("Только просмотр", slice);
        Assert.Contains("notice is null ? Visibility.Collapsed : Visibility.Visible", slice);
        Assert.Contains("SignedCheck.IsEnabled=admitted && _scopedInputs?.Signature is not null", slice);
    }

    [Fact]
    public void RejectedDraftInputReportsTheReasonWithoutOpeningARecoveryModal()
    {
        var scoped = Source("ActsEditorView.ScopedWrites.cs");
        var modal = scoped.IndexOf("private bool _scopedQuantityConfirmationOpen", StringComparison.Ordinal);
        var quantity = scoped.IndexOf("private void CommitScopedQuantity(", StringComparison.Ordinal);
        Assert.True(quantity >= 0);
        var capture = scoped.IndexOf("RememberActRecoveryText(recovery);", quantity, StringComparison.Ordinal);
        Assert.True(capture >= 0 && modal > capture);
        var rejectionEnd = scoped.IndexOf("private async Task CommitScopedFormulaQuantityAsync", capture, StringComparison.Ordinal);
        Assert.True(rejectionEnd > capture && rejectionEnd < modal);
        var rejection = scoped[capture..rejectionEnd];
        Assert.Contains("SetStatus(\"Объём не сохранён: \"+ex.Message,true)", rejection);
        Assert.DoesNotContain("ShowActRecoveryText", rejection);
        Assert.Contains("ShowActRecoveryText(text)", scoped[modal..]);
    }

    [Fact]
    public void OverrunConfirmationPinsTheOriginalBeforeTheDialogAndBeforeFifo()
    {
        var scoped = Source("ActsEditorView.ScopedWrites.cs");
        var start = scoped.IndexOf("private async Task ConfirmScopedQuantityOverrunAsync", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = scoped.IndexOf("private void LastRejectedQuantity_Click", start, StringComparison.Ordinal);
        Assert.True(end > start);
        var method = scoped[start..end];
        var yield = method.IndexOf("Dispatcher.Yield", StringComparison.Ordinal);
        var ask = method.IndexOf("MessageBox.Show(owner", StringComparison.Ordinal);
        var factory = method.IndexOf("allowConfirmedOverrun: true", StringComparison.Ordinal);
        var enqueue = method.IndexOf("BeginScopedActWrite", StringComparison.Ordinal);
        Assert.True(yield >= 0 && ask > yield && factory > ask && enqueue > factory);
        Assert.Contains("if(!Current()) { Preserve(); return; }", method[yield..ask]);
        Assert.Contains("MessageBoxResult.No", method[ask..factory]);
        Assert.Contains("if(!Current()) { Preserve(); return; }", method[ask..factory]);
        Assert.Contains("if(!Current()) { Preserve(); return; }", method[factory..enqueue]);
        Assert.Contains("ReferenceEquals(current,basis)", method[..yield]);
        Assert.Contains("ReferenceEquals(ScopedReadCursor,cursor)", method[..yield]);
        Assert.Contains("ReferenceEquals(ActGrid.ItemsSource,source)", method[..yield]);
        Assert.DoesNotContain("SetQtyWithFormula", method);
    }

    private static string Source(string file) =>
        File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(), file));
}
