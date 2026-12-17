using GmcSmeta.Core.Db;
using static GmcSmeta.Core.Db.SqlServerProcurement;

namespace GmcSmeta.Core.Tests;

public sealed class ProcurementSparseOriginalsTests
{
    private static BuyRow Row(long id) => new(id,"sys","row","m",1,1,"","","","",null,"","","",null,null,"","",false,0,0,false,false,[])
        { ProcurementId = id + 10000 };

    [Fact]
    public void FullScreenMatchesOnlyExplicitPhysicalMembersAndNeverAuthorizesAPrefix()
    {
        var all = Enumerable.Range(1,2501).Select(i => Row(i)).ToArray();
        var scope = BuyEditScope.For([all[0], all[^1]]);
        Assert.NotNull(scope);
        Assert.Same(scope, scope!.OnScreen(all));
        all[0] = all[0] with { Note = "peer", CostPrice = 2m };
        Assert.Same(scope, scope.OnScreen(all)); // new Snapshot supplies the values
        var last = all[^1];
        foreach (var changed in new[] { last with { ProcurementId = 987 }, last with { ParentPositionId = 234 },
            last with { OutOfKp = true }, last with { Work = true }, all[0] })
        {
            all[^1] = changed;
            Assert.NotSame(scope,scope.OnScreen(all));
        }
        all[^1] = last with { ProcurementId = 987 };
        var receiptOnly = scope.OnScreen(all);
        Assert.NotNull(receiptOnly);
        Assert.Equal(new long[] {1}, receiptOnly!.Ids);
        Assert.True(receiptOnly.Includes(1,10001));
        Assert.False(receiptOnly.Includes(1,10002));
        Assert.NotSame(scope,scope.OnScreen(all[..^1]));
        Assert.Null(BuyEditScope.For([last, last]));
        Assert.Null(BuyEditScope.For([last with { ProcurementId = null }]));
        Assert.Null(BuyEditScope.For(Enumerable.Range(1,2501).Select(i => Row(i))));
    }

    [Fact]
    public void NewReviewCannotFollowSelectionOrVisitABAAndDoesNotSave()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App","ProcurementPane.ScopedCells.cs"))) root = root.Parent;
        var app = Path.Combine(root!.FullName,"src","GmcSmeta.App");
        var ui = File.ReadAllText(Path.Combine(app,"ProcurementPane.ScopedCells.cs"));
        var start = ui.IndexOf("private async void PrepareScopedBuyRows_Click", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var fn = ui[start..ui.IndexOf("private void UpdateScopedSupplierButton",start,StringComparison.Ordinal)];
        Assert.Contains("selection == _scopedBuySelectionVersion",fn);
        Assert.Contains("visit == _controlExportVisibilityGeneration",fn);
        Assert.Contains("ReferenceEquals(basis, _scopedBuySnapshot)",fn);
        Assert.Contains("CurrentBuyingSelection(selected)",fn);
        Assert.Contains("ReferenceEquals(scope, fresh.ReviewedRows)",fn);
        Assert.Contains("preparedRows: rows, reviewGuard: ReviewCurrent",fn);
        Assert.Contains("!cells.Contains((row.PositionId,cell.Column)))) escaped = true",fn);
        Assert.Contains("cells.SetEquals(after.Cells)",fn);
        Assert.Contains("BuyGrid.SelectedCellsChanged -= ObserveSelection",fn);
        Assert.DoesNotContain("SubmitScoped",fn);
        var loads = File.ReadAllText(Path.Combine(app,"ProcurementPane.Loading.cs"));
        Assert.Contains("pending?.ReviewedRows ?? _lastBuyEditScope",loads);
        Assert.Contains("_lastBuyEditScope = scoped?.ReviewedRows",loads);
        Assert.Contains("reviewGuard?.Invoke(true) == false",loads);
    }
}
