namespace GmcSmeta.Core.Tests;

public sealed class MaterialsOpeningViewportSourceTests
{
    [Fact]
    public void WholeDocumentFinancialPassFollowsPassivePrefixAndPrecedesCompletedGrid()
    {
        var route = AppResourceSource.ReadSource("EstimateView.Materials.cs");
        var build = route[route.IndexOf("internal static List<MaterialsRow> MaterialsBuildKp(", StringComparison.Ordinal)..];
        Assert.Contains("opening is null ? groupedCounts().BySystem : null", build);
        var fullPrefix = build.IndexOf("openingViewport!(opening.AsReadOnly())", StringComparison.Ordinal);
        var exact = build.IndexOf("CompleteHeaderAmounts();", fullPrefix, StringComparison.Ordinal);
        var shortPrefix = build.IndexOf("openingViewport!(opening.AsReadOnly())", exact, StringComparison.Ordinal);
        var finish = build.IndexOf("CompleteHeaderAmounts();", shortPrefix, StringComparison.Ordinal);
        Assert.True(fullPrefix >= 0 && exact > fullPrefix && shortPrefix > exact && finish > shortPrefix);
        Assert.Contains("token.ThrowIfCancellationRequested();", build[..fullPrefix]);
        Assert.Contains("header.PrepareKpHeaderAmounts(countsBySystem.GetValueOrDefault(header.SystemId))", build);
        Assert.Contains("grouped ??= MaterialsTileTotals.CountBySystem(data.Positions, token)",
            AppResourceSource.ReadSource("EstimateView.Materials.Projection.cs"));
    }

    [Fact]
    public void CheckedColdRowsStayInTheRealGridUntilAuthoritativeHandoff()
    {
        var route = AppResourceSource.ReadSource("EstimateView.Materials.cs");
        var completeRead = route.IndexOf("scoped = await SqlFeedSnapshot.RunOwnedSchema32Async(", StringComparison.Ordinal);
        var cascade = route.IndexOf("await PrepareCheckedMaterialsGridAsync(scoped.Data", completeRead, StringComparison.Ordinal);
        var publish = route.IndexOf("PublishScopedMaterialsSnapshot(scoped", cascade, StringComparison.Ordinal);
        Assert.True(completeRead >= 0 && cascade > completeRead && publish > cascade);
        Assert.Contains("!scoped.HistoryLost && !scoped.Cursor.IsPartial", route[cascade..publish]);
        Assert.Contains("scoped.Cursor.IsCompletedContinuationOf(owner) && !ScopedLoadInvalid()", route[cascade..publish]);
        Assert.Contains("ReferenceEquals(opening.Data, data) && ReferenceEquals(opening.Source, MaterialsGrid.ItemsSource)", route);

        var handoff = AppResourceSource.ReadSource("EstimateView.Materials.OpeningViewport.cs");
        Assert.Contains("ReferenceEquals(visit, _checkedMaterialsOpening) && Current()", handoff);
        Assert.Contains("BindOpeningRows(grid, await first.Task, Live", handoff);
        Assert.DoesNotContain("PublishScopedMaterialsEvidence", handoff);
        var grid = AppResourceSource.ReadSource("EstimateView.OpeningViewport.cs");
        Assert.Contains("grid.BeginningEdit += BlockEdit;", grid);
        Assert.Contains("if (!ReferenceEquals(visible[i], rows[i])) return false;", grid);
        Assert.Contains("while (visible.Count < end && Owns()) visible.Add", grid);
        Assert.Contains("ReferenceEquals(grid.ItemsSource, visible) && retained?.Invoke() != true", grid);
    }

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
        var post = load.IndexOf("OfferMaterialsOpeningViewport(", StringComparison.Ordinal);
        var prepare = load.IndexOf("early = Task.Run(() => PrepareMaterialsProjection(data", StringComparison.Ordinal);
        var handoff = load.IndexOf("checkpoint.Cursor.IsCompletedContinuationOf(owner) ? StartDisplay : null", StringComparison.Ordinal);
        var join = load.IndexOf("early is not null ? (await early, false)", StringComparison.Ordinal);
        var publish = load.IndexOf("PublishScopedMaterialsSnapshot(scoped", StringComparison.Ordinal);
        Assert.True(post >= 0 && prepare > post && read > prepare && handoff > read && join > handoff && publish > join);
        Assert.Contains("!ScopedLoadInvalid()", load[post..prepare]);
        Assert.Contains("previewCancel?.Cancel();", load[handoff..join]);
        Assert.Contains("if (ScopedLoadInvalid()) return;", load[join..publish]);
        Assert.Contains("HideMaterialsOpeningViewport(version);", load[join..publish]);
        Assert.Contains("HideMaterialsOpeningViewport(version);", load[publish..]);
        var feed = App("EstimateView.ScopedMaterialsFeed.cs");
        var data = feed.IndexOf("var data = common.Data;", StringComparison.Ordinal);
        var ready = feed.IndexOf("graphAndMarkup: financial, displayReady: displayReady", StringComparison.Ordinal);
        var proof = feed.IndexOf("ReadScopedMaterialsCells(conn, tx", StringComparison.Ordinal);
        Assert.True(ready >= 0 && data > ready && proof > data);
        Assert.Contains("opening.Count == openingRows", route);
        Assert.Contains("visible: position.IsExpanded", route);
        Assert.Contains("OpeningViewportRowBudget(grid.ActualHeight", route);
        Assert.DoesNotContain("if (data.Positions.Count <= openingRows) return;", route);
        Assert.Contains("if (opening is { Count: > 0 })", route);

        var layer = App("EstimateView.Materials.OpeningViewport.cs");
        Assert.Contains("if (_materialsLoading) { ShowPrewarmedMaterialsOpening(); return; }", load);
        Assert.Contains("if (pending.Version == _materialsLoadVersion) pending.Show();", layer);
        Assert.Contains("if (_prewarmedMaterialsOpening?.Version == version) _prewarmedMaterialsOpening = null;", layer);
        Assert.Contains("MaterialsOpeningRows.ItemsSource = rows;", layer);
        Assert.Contains("MaterialsGrid?.ItemsSource is not null", layer);
        Assert.DoesNotContain("MaterialsGrid.ItemsSource =", layer);
        Assert.DoesNotContain("_materialsData =", layer);
        Assert.DoesNotContain("_materialsRevision =", layer);
        Assert.DoesNotContain("PublishScopedMaterialsEvidence(", layer);
        Assert.DoesNotContain("SqlFeedSnapshot.", layer);
    }
}
