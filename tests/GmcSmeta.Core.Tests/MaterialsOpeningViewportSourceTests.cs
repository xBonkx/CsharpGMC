namespace GmcSmeta.Core.Tests;

public sealed class MaterialsOpeningViewportSourceTests
{
    [Fact]
    public void TheFirstScreenIsDisplayOnlyAndSharesTheExistingSqlAndCanonicalBuilder()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        string App(string file) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));

        var xaml = App("EstimateMaterialsPanel.xaml");
        Assert.Contains("x:Name=\"MaterialsOpeningLayer\"", xaml);
        Assert.Contains("x:Name=\"MaterialsOpeningRows\"", xaml);

        var route = App("EstimateView.Materials.cs");
        var load = route[route.IndexOf("private async Task LoadMaterialsAsync(", StringComparison.Ordinal)..];
        var read = load.IndexOf("await SqlFeedSnapshot.RunOwnedSchema32Async(", StringComparison.Ordinal);
        var post = load.IndexOf("ShowMaterialsOpeningViewport(", StringComparison.Ordinal);
        var prepare = load.IndexOf("PrepareMaterialsProjection(scoped.Data", StringComparison.Ordinal);
        var publish = load.IndexOf("PublishScopedMaterialsSnapshot(scoped", StringComparison.Ordinal);
        Assert.True(read >= 0 && post > read && prepare > post && publish > prepare);
        Assert.Contains("!ScopedLoadInvalid()", load[post..prepare]);
        Assert.Contains("HideMaterialsOpeningViewport(version);", load[prepare..publish]);
        Assert.Contains("HideMaterialsOpeningViewport(version);", load[publish..]);
        Assert.Contains("opening.Count == openingRows", route);
        Assert.Contains("visible: position.IsExpanded", route);
        Assert.Contains("OpeningViewportRowBudget(grid.ActualHeight", route);
        Assert.Contains("scoped.Data.Positions.Count > openingRows", route);

        var layer = App("EstimateView.Materials.OpeningViewport.cs");
        Assert.Contains("MaterialsOpeningRows.ItemsSource = rows;", layer);
        Assert.Contains("MaterialsGrid?.ItemsSource is not null", layer);
        Assert.DoesNotContain("MaterialsGrid.ItemsSource =", layer);
        Assert.DoesNotContain("_materialsData =", layer);
        Assert.DoesNotContain("_materialsRevision =", layer);
        Assert.DoesNotContain("PublishScopedMaterialsEvidence(", layer);
        Assert.DoesNotContain("SqlFeedSnapshot.", layer);
    }
}
