namespace GmcSmeta.Core.Tests;

public sealed class Ks3DeferredSelectionOwnerSourceTests
{
    [Fact]
    public void DeferredRestoreChecksLivePaneBeforeAndAfterWpfReentrancy()
    {
        var source = Source("AllContractActsWindow.Selection.cs");
        var restore = source[source.IndexOf("private void QueueTreeSelection", StringComparison.Ordinal)..]
            .ReplaceLineEndings("\n");
        Assert.Contains("!_closed && version == _selectionVersion && IsLoaded && IsVisible && CanRead", restore);
        Assert.Contains("Dispatcher.BeginInvoke(new Action(() =>\n        {\n            if (!RequestCurrent()) return;", restore);
        Assert.Contains("parent.IsExpanded = expanded;\n                        if (!RequestCurrent()) return;", restore);
        Assert.Contains("parent.IsExpanded = true;\n                        if (!RequestCurrent()) return;", restore);
        Assert.Contains("parent.UpdateLayout();\n                        if (!RequestCurrent()) return;", restore);
        Assert.Contains("if (!RequestCurrent()) return;\n                if (target is not null) target.IsSelected = true;", restore);
    }

    [Fact]
    public void ShowingTreeAgainQueuesCurrentSelectionAndExpansion()
    {
        var tree = Source("AllContractActsWindow.xaml.cs").ReplaceLineEndings("\n");
        Assert.Contains("if (IsVisible)\n            {\n                QueueTreeSelection(restoreExpansion: true);", tree);
    }

    private static string Source(string file)
    {
        var path = Path.Combine("src", "GmcSmeta.App", file);
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, path))) root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, path));
    }
}
