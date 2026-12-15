namespace GmcSmeta.Core.Tests;

public sealed class ScopedMaterialsFeedSourceTests
{
    [Fact]
    public void SettledMaterialsUsesSharedWorkerAndOnlyReadsFullSnapshotOnChangedWindow()
    {
        var timer = Source("EstimateView.ScopedFeed.cs");
        Assert.Contains("MaterialsPanel.IsVisibleChanged", timer);
        Assert.Contains("await PollScopedMaterialsAsync();", timer);
        var route = Source("EstimateView.ScopedMaterialsFeed.cs");
        Assert.Contains("_materialsFeedVisit == visit", route);
        Assert.Contains("!HasGridEdit(MaterialsGrid)", route);
        Assert.Contains("ReferenceEquals(displayed, _scopedMaterialsCursor)", route);
        Assert.Contains("!checkpoint.Unchanged && checkpoint.Cursor.IsCompletedContinuationOf(owner)", route);
        Assert.Equal(1, route.Split("RunOwnedSchema32Async", StringSplitOptions.None).Length - 1);
        Assert.DoesNotContain("LoadMaterialsAsync", route);
        Assert.Contains("if (!Current() || _materialsMode != options.Mode || _materialsSort != options.Sort || options.OrderVersion != _materialsOrderVersion) return;", route);
        Assert.Contains("PublishScopedMaterialsSnapshot(scoped, prepared, expected);", Source("EstimateView.Materials.cs"));
        Assert.Contains("!_materialsProjection.IsPending && !_materialsSearchProjection.IsPending", route);
        Assert.Contains("ReferenceEquals(previous, _materialsData)", route);
        Assert.Contains("ReferenceEquals(_materialsKpPublished, previous)", route);
        Assert.Contains("ReferenceEquals(ordered.Data, previous)", route);
        Assert.Contains("MaterialsProjection.TryReuseEqualReadback(previous, snapshot.Data, token)", route);
        var equalBranch = route[route.IndexOf("if (prepared is null)", StringComparison.Ordinal)..
            route.IndexOf("else PublishScopedMaterialsSnapshot(snapshot, prepared, revision)", StringComparison.Ordinal)];
        Assert.Contains("PublishScopedMaterialsEvidence(snapshot);", equalBranch);
        Assert.DoesNotContain("MaterialsRebuild", equalBranch);
        Assert.Contains("_scopedMaterialsCells = scoped.Cells;", route);
        Assert.Contains("_scopedMaterialsArticles = scoped.Articles;", route);
        Assert.Contains("ReadDirectOwned(conn, tx, contract, kind, token,", route);
        Assert.Contains("includeTransportNote: true", route);
        var materials = Source("EstimateView.Materials.cs");
        var click = materials[materials.IndexOf("private async void MatTileTrans_Click", StringComparison.Ordinal)..];
        var owned = click.IndexOf("await EditScopedMaterialsTransportAsync();", StringComparison.Ordinal);
        var legacy = click.IndexOf("SqlServerCostOperations.SaveTransport", StringComparison.Ordinal);
        Assert.True(owned >= 0 && legacy > owned);
        Assert.Contains("return;", click[owned..legacy]);
        var scoped = click[click.IndexOf("private async Task EditScopedMaterialsTransportAsync", StringComparison.Ordinal)..];
        Assert.Contains("original.SameTransportEvidence(fresh)", scoped);
        Assert.Contains("ReferenceEquals(original, _scopedMaterialsArticles)", scoped);
        Assert.Contains("ReferenceEquals(displayed, _scopedMaterialsCursor)", scoped);
        Assert.Contains("SqlServerCostOperations.ReadSupplierCosts(conn, tx, contract, false, ct)", scoped);
        Assert.Contains("SqlTotalsArticleCommand.CreateOwnedTransport(nonce, original", scoped);
        Assert.Contains("await SubmitScopedEstimateAsync", scoped);
        Assert.Contains("new CostTransportDialog(current, suppliers, original.Locked.Value is true)", scoped);
        Assert.Contains("dialog.PreserveCalculationNote", scoped);
        var dialog = Source("CostTransportDialog.cs");
        Assert.Contains("_customer.Text == initialCustomerText", dialog);
        Assert.Contains("unchangedCost ? current.Cost", dialog);
        Assert.Contains("CalculationNote = current.Note", dialog);
        Assert.DoesNotContain("SqlServerDatabase.Revision", scoped);
        Assert.DoesNotContain("SqlServerCostOperations.SaveTransport", scoped);
        Assert.True(scoped.IndexOf("if (!Current()) throw", StringComparison.Ordinal) <
            scoped.IndexOf("await SubmitScopedEstimateAsync", StringComparison.Ordinal));
        Assert.Contains("_scopedMaterialsCursor = scoped.Cursor;", route);
        Assert.DoesNotContain("SqlServerDatabase.Revision", route);
    }

    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", name)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name));
    }
}
