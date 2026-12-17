namespace GmcSmeta.Core.Tests;

public sealed class ShipmentOrdinarySelectionSourceTests
{
    [Fact]
    public void SuccessfulOrdinaryReadDoesNotPublishAfterSelectionChangesDuringSql()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        string relative = Path.Combine("src", "GmcSmeta.App", "ShipmentsPane.Loading.cs");
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var reload = source[source.IndexOf("private async Task ReloadAsync", StringComparison.Ordinal)..];
        int read = reload.IndexOf("await ReadScopedShipmentAsync", StringComparison.Ordinal);
        int publish = reload.IndexOf("if (!PublishShipmentSnapshot", StringComparison.Ordinal);
        Assert.True(read >= 0 && publish > read);
        var afterRead = reload[read..publish];
        Assert.Contains("nonce is not null && !requiredReadback && readback is null", afterRead);
        Assert.Contains("readbackSelectionGeneration != _shipmentSelectionGeneration", afterRead);
        Assert.Contains("_resumeShipmentId ??= Current?.Id ?? 0;", afterRead);
        Assert.Contains("if (resumeOrdinarySelection && generation == _loadGeneration", reload);
    }
}
