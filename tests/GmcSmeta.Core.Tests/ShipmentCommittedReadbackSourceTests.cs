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
        var loading = Source("ShipmentsPane.Loading.cs");
        Assert.Contains("HasCacheActivity => _shipmentReadback is not null", source);
        Assert.Contains("outcome.ShipmentId ?? shipmentId", source);
        Assert.Contains("new ShipmentReadback(shipmentId, ex.Message, Committed: false)", source);
        Assert.Contains("if (_shipmentReadback is not null)", source);
        Assert.Contains("readback?.ShipmentId ?? requestedId", loading);
        Assert.Contains("!IsVisible && (!requiredReadback || readback is not null)", loading);
        Assert.Contains("nonce is null && readback is null ? null : CurrentVisit", loading);
        Assert.Contains("ReferenceEquals(_shipmentReadback, readback)", loading);
        var unknown = loading.IndexOf("if (!readback.Committed)", StringComparison.Ordinal);
        var missingCreation = loading.IndexOf("readback.MustMatchTarget && snapshot.ShipmentId != readback.ShipmentId", StringComparison.Ordinal);
        var settle = loading.IndexOf("_shipmentReadback = null;", StringComparison.Ordinal);
        Assert.True(unknown >= 0 && missingCreation > unknown && settle > missingCreation);
        Assert.Contains("MustMatchTarget: outcome.ShipmentId.HasValue", source);
        Assert.Contains("не подтверждён", loading);
    }

    [Fact]
    public void UnknownWriteNeedsExplicitVerificationOnTheSameVisit()
    {
        var source = Source("ShipmentsPane.xaml.cs");
        var refresh = source[source.IndexOf("private async void Refresh_Click", StringComparison.Ordinal)..
            source.IndexOf("private async void Shipment_Changed", StringComparison.Ordinal)];
        var read = refresh.IndexOf("await ReloadAsync", StringComparison.Ordinal);
        var dialog = refresh.IndexOf("Ask(\"Сверка ведомости", StringComparison.Ordinal);
        Assert.True(read >= 0 && dialog > read);
        var recheck = refresh.IndexOf("CanConfirmReadback())", dialog, StringComparison.Ordinal);
        var settle = refresh.IndexOf("_shipmentReadback = null", StringComparison.Ordinal);
        Assert.True(recheck > dialog && settle > recheck);
        Assert.Contains("readback is { Committed: false }", refresh);
        Assert.Contains("attachment == _attachmentGeneration && load == _loadGeneration", refresh);
        Assert.Contains("_shipmentReadback is null && !_needsReloadAfterAttach", source);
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
        Assert.Contains("new OperationOutcome(\"Ведомость создана.\", Committed: true, ShipmentId: createdId)", source);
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
