using System.Text.RegularExpressions;
using GmcSmeta.Core.Db;
namespace GmcSmeta.Core.Tests;

public sealed class MaterialsSnapshotProjectionSourceTests
{
    private static string Read(string name,string project="GmcSmeta.Core")
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src",project))) root=root.Parent;
        Assert.NotNull(root);return File.ReadAllText(Path.Combine(root!.FullName,"src",project,name));
    }
    [Fact]
    public void SupplierOrdinalStaysBoundToSqlContextWireShape()
    {
        var code=Read("Db/SqlServerDatabase.CellConcurrency.cs");
        var start=code.IndexOf("const string sql =",StringComparison.Ordinal);var end=code.IndexOf("var snapshot =",start,StringComparison.Ordinal);
        var sql=code[start..end];var supplier=sql.IndexOf("(SELECT su.id,su.name",StringComparison.Ordinal);
        Assert.True(supplier>0);Assert.Equal(MaterialsSnapshotProjection.SuppliersContextOrdinal,Regex.Matches(sql[..supplier],"FOR JSON PATH").Count);
        Assert.Equal(MaterialsSnapshotProjection.ContextFieldCount,Regex.Matches(sql,"FOR JSON PATH").Count);
    }
    [Fact]
    public void ExistingPublishedGuardAndTwoRevisionFenceSurroundProjectionAndFallback()
    {
        var code=Read("EstimateView.Materials.cs","GmcSmeta.App");
        var capture=code.IndexOf("var publishedBaseline = CapturePublishedCostBaseline(expected, force);",StringComparison.Ordinal);
        var worker=code.IndexOf("var snapshot = await Task.Run(",capture,StringComparison.Ordinal);
        var before=code.IndexOf("SqlServerDatabase.RevisionAsync(conn, token)",worker,StringComparison.Ordinal);
        var project=code.IndexOf("SqlServerCostSummary.TryMaterialsFromPublishedBaseline(publishedBaseline,",before,StringComparison.Ordinal);
        var fallback=code.IndexOf("?? SqlServerCostSummary.MaterialsData(conn, contract, token)",project,StringComparison.Ordinal);
        var after=code.IndexOf("revision != await SqlServerDatabase.RevisionAsync(conn, token)",fallback,StringComparison.Ordinal);
        var guard=code.IndexOf("!CostReadCurrent(request, version, _materialsLoadVersion, contract, connection)",after,StringComparison.Ordinal);
        Assert.True(capture>=0 && worker>capture && before>worker && project>before && fallback>project && after>fallback && guard>after);
        Assert.Contains("!ConfirmCostTabRevision(expected, snapshot.revision)",code[guard..]);
        Assert.Contains("CacheReadOrWriteInProgress",Read("EstimateView.CostTabQueue.cs","GmcSmeta.App"));
    }
}
