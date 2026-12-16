namespace GmcSmeta.Core.Tests;

public sealed class ShipmentStandaloneLiveFloorSourceTests
{
    [Fact]
    public void StandaloneReadAndPollUseNewestFloorWithoutAdvancingDisplayedCursor()
    {
        var shell = Source("MainWindow.SqlServer.cs");
        var standalone = shell[shell.IndexOf("else if (workspace == \"shipments\")", StringComparison.Ordinal)..];
        Assert.Contains("snapshot.Cursor,", standalone);
        Assert.Contains("scopedLiveCursor: () => ScopedShellCursor", standalone);
        Assert.Contains("displayed, scopedLiveCursor", Source("ShipmentsWindow.xaml.cs"));
        Assert.Contains("_scopedLiveCursor = scopedLiveCursor;", Source("ShipmentsPane.xaml.cs"));

        var loading = Source("ShipmentsPane.Loading.cs");
        Assert.Contains("ReadScopedShipmentAsync(nonce, target, displayed,", loading);
        Assert.Contains("ReadScopedShipmentAsync(nonce, targetId, displayed,", loading);
        var read = loading[loading.IndexOf("private async Task<ShipmentSnapshot> ReadScopedShipmentAsync", StringComparison.Ordinal)..];
        var gate = read.IndexOf("await _scopedShipmentReadGate.WaitAsync(token);", StringComparison.Ordinal);
        var floor = read.IndexOf("SqlFeedSnapshot.RequireRecoveryBasis(displayed, RequireShipmentLiveCursor())", StringComparison.Ordinal);
        var sql = read.IndexOf("ReadScopedSnapshot(nonce, requestedId, floor,", StringComparison.Ordinal);
        Assert.True(gate >= 0 && floor > gate && sql > floor);
        Assert.DoesNotContain("_scopedShipmentCursor = floor", loading);
    }

    [Fact]
    public void AcceptedStandaloneCursorStillCoversLiveShellAfterReentrantBinding()
    {
        var loading = Source("ShipmentsPane.Loading.cs");
        var publication = loading[loading.IndexOf("private bool PublishShipmentSnapshot", StringComparison.Ordinal)..];
        var guard = publication[..publication.IndexOf("if (_scopedNonce is not null &&", StringComparison.Ordinal)];
        Assert.Contains("snapshot.Object.Cursor?.IsCompletedContinuationOf(RequireShipmentLiveCursor()) != true", guard);
        Assert.Contains("_scopedLiveCursor?.Invoke() is { IsPartial: false }", loading);
        var binding = publication[publication.IndexOf("bool CurrentBind()", StringComparison.Ordinal)..];
        Assert.Contains("if (current) RequireCurrentSnapshot();", binding);
        Assert.Contains("if (!CurrentBind()) return false;\n        _objectSnapshot = snapshot.Object;", publication);
        Assert.Contains("if (snapshot.Object.Cursor is { } cursor) _scopedShipmentCursor = cursor;", publication);
    }

    private static string Source(string file)
    {
        var path = Path.Combine("src", "GmcSmeta.App", file);
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, path))) root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, path)).ReplaceLineEndings("\n");
    }
}
