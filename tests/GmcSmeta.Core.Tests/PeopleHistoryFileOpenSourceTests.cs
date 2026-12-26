namespace GmcSmeta.Core.Tests;

public sealed class PeopleHistoryFileOpenSourceTests
{
    [Fact]
    public void OpenIssuedAccessListRechecksSelectionAndAdmissionAfterFileProbe()
    {
        var source = AppResourceSource.ReadSource("PeopleWindow.xaml.cs");
        var route = source[source.IndexOf("private async void OpenHistory_Click", StringComparison.Ordinal)..
            source.IndexOf("private async void Orders_Click", StringComparison.Ordinal)];
        Assert.Contains("await RunAsync(async () =>", route);
        Assert.Contains("if (HistoryBox.SelectedItem is not HistoryOption option) return;", route);
        Assert.Contains("await OpenHistoryFileAsync(option.History.File,", route);
        Assert.Contains("() => !_closed && LegacyAdmissionCurrent && ReferenceEquals(HistoryBox.SelectedItem, option)", route);
        Assert.Contains("path => Task.Run(() => File.Exists(path))", route);
        Assert.Contains("path => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })", route);
        var helper = route.IndexOf("internal static async Task OpenHistoryFileAsync", StringComparison.Ordinal);
        var initial = route.IndexOf("if (!isCurrent()) return;", helper, StringComparison.Ordinal);
        var probe = route.IndexOf("await probe(path)", initial, StringComparison.Ordinal);
        var staleError = route.IndexOf("catch when (!isCurrent()) { return; }", probe, StringComparison.Ordinal);
        var current = route.IndexOf("if (!isCurrent()) return;", staleError, StringComparison.Ordinal);
        var missing = route.IndexOf("if (!exists)", current, StringComparison.Ordinal);
        var open = route.IndexOf("open(path);", missing, StringComparison.Ordinal);
        Assert.True(helper >= 0 && initial > helper && probe > initial && staleError > probe &&
            current > staleError && missing > current && open > missing);
    }
}
