namespace GmcSmeta.Core.Tests;

public sealed class ShipmentCommittedReadbackSourceTests
{
    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", name)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name));
    }

    [Fact]
    public void FullReadbackMustPublishBeforeSuccess()
    {
        var source = Source("ShipmentsPane.xaml.cs");
        Assert.Contains("outcome.Committed && reload", source);
        Assert.Contains("_loadGeneration != beforeReadback + 1", source);
        Assert.Contains("_needsReloadAfterAttach || string.IsNullOrWhiteSpace(_revision)", source);
        Assert.Contains("SetStatus(committedMessage);", source);
        Assert.Contains("не повторяйте запись", source);
    }

    [Fact]
    public void HiddenShipmentCannotInitiateOrConfirmWrite()
    {
        var source = Source("ShipmentsPane.xaml.cs");
        Assert.Contains("CanStartWrite => LegacyAdmissionCurrent && IsLoaded && IsVisible && IsEnabled", source);
        Assert.Contains("CurrentTarget() => LegacyAdmissionCurrent && IsLoaded && IsVisible && _quantityBusy", source);
        Assert.Contains("if (!LegacyAdmissionCurrent || !IsLoaded || !IsVisible || attachment != _attachmentGeneration) return;", source);
    }

    [Fact]
    public void CreationAndQuantityWritesDistinguishCommitFromCancellation()
    {
        var source = Source("ShipmentsPane.xaml.cs");
        Assert.Contains("new OperationOutcome(\"Ведомость создана.\", Committed: true)", source);
        Assert.Contains("new OperationOutcome(success, Reload: false, Committed: true)", source);
        Assert.Contains("new OperationOutcome(success, Committed: true)", source);
        Assert.Contains("bool Committed = false", source);
    }

    [Fact]
    public void SupplierRequestCannotMarkRowsOutsideItsSnapshot()
    {
        var source = Source("ProcurementPane.Requests.cs");
        var check = source.IndexOf("marked.Any(id => !allowed.Contains(id))", StringComparison.Ordinal);
        var write = source.IndexOf("var revision = operation.BeginWrite();", StringComparison.Ordinal);
        Assert.True(check >= 0 && write > check);
        Assert.Contains("!snapshot.Children.Contains(row.PositionId)", source);
        Assert.Contains("marked.Distinct().Count() != marked.Length", source);
    }
}
