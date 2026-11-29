namespace GmcSmeta.Core.Tests;

public sealed class AuxiliaryGridVirtualizationSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    [Fact]
    public void DirectorGridExplicitlyKeepsContentScrollingAndRecycling()
    {
        var source = Source("DirectorView.xaml");
        var start = source.IndexOf("x:Name=\"DirectorGrid\"", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var tag = source[start..source.IndexOf('>', start)];
        Assert.Contains("EnableRowVirtualization=\"True\"", tag);
        Assert.Contains("EnableColumnVirtualization=\"True\"", tag);
        Assert.Contains("VirtualizingPanel.VirtualizationMode=\"Recycling\"", tag);
        Assert.Contains("VirtualizingPanel.IsVirtualizing=\"True\"", tag);
        Assert.Contains("ScrollViewer.CanContentScroll=\"True\"", tag);
    }

    [Fact]
    public void SpecificationPreviewExplicitlyUsesRecycledContainersWithoutRestyling()
    {
        var source = Source("EstimateView.SpecUpdate.cs");
        var start = source.IndexOf("var grid = new DataGrid", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = source.IndexOf("grid.Columns.Add(new DataGridCheckBoxColumn", start, StringComparison.Ordinal);
        Assert.True(end > start);
        var setup = source[start..end];
        Assert.Contains("EnableRowVirtualization = true", setup);
        Assert.Contains("EnableColumnVirtualization = true", setup);
        Assert.Contains("VirtualizingPanel.SetIsVirtualizing(grid, true)", setup);
        Assert.Contains("VirtualizingPanel.SetVirtualizationMode(grid, VirtualizationMode.Recycling)", setup);
        Assert.Contains("ScrollViewer.SetCanContentScroll(grid, true)", setup);
        Assert.DoesNotContain("StyleTable", setup);
    }
}
