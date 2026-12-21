namespace GmcSmeta.Core.Tests;

public sealed class DirectorReattachSourceTests
{
    private static string Source => AppResourceSource.ReadSource("DirectorView.xaml.cs");

    [Fact]
    public void ReattachRetainsOnlyTheCurrentOwnedDayModeAndExactBinding()
    {
        var source = Source;
        Assert.Contains("ReloadAsync(reattach: true)", source);
        var load = source[source.IndexOf("private async Task ReloadAsync", StringComparison.Ordinal)..];
        var beforeRead = load[..load.IndexOf("await _readGate.WaitAsync(token)", StringComparison.Ordinal)];
        Assert.Contains("_snapshotReady = false;", beforeRead);
        Assert.Contains("ExportButton.IsEnabled = false;", beforeRead);
        Assert.Contains("reattach && OwnedNonce is not null && _snapshots.GetValueOrDefault(mode)", beforeRead);
        Assert.Contains("shown.Day == DateTime.Today", beforeRead);
        Assert.Contains("ReferenceEquals(DirectorGrid.ItemsSource, shown.Rows)", beforeRead);
        Assert.Contains("OwnsCurrentProjection(shown.Cursor)", beforeRead);
        Assert.Contains("if (!keepBound)", beforeRead);
    }

    [Fact]
    public void CheckedReattachDoesNotRebindAndFailedOrChangedReadsStillFollowNormalPaths()
    {
        var source = Source;
        var read = source.IndexOf("var data = await Task.Run", StringComparison.Ordinal);
        var early = source.IndexOf("if (keepBound && ReferenceEquals(cached?.Rows, data.Rows))", read, StringComparison.Ordinal);
        var rebind = source.IndexOf("DirectorGrid.ItemsSource = data.Rows;", read, StringComparison.Ordinal);
        Assert.True(read > 0 && early > read && rebind > early);
        var reuse = source[early..rebind];
        Assert.Contains("if (!SameBoundProjection())", reuse);
        Assert.Contains("if (token.IsCancellationRequested || generation != _loadGeneration || !IsLoaded) return;", reuse);
        Assert.Contains("StartupTrace.Mark(\"director_reattach_reused_projection\")", reuse);
        Assert.DoesNotContain("DirectorGrid.ItemsSource =", reuse);
        Assert.DoesNotContain("TileTotalValue.Text =", reuse);
        var failure = source.IndexOf("catch (Exception ex)", rebind, StringComparison.Ordinal);
        Assert.Contains("DirectorGrid.ItemsSource = null;", source[failure..]);
    }
}
