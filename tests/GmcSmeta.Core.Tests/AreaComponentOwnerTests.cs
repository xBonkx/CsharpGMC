using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class AreaComponentOwnerTests
{
    [Fact]
    public void ParentAndEveryContributorMustBelongToTheEditedSystemBeforeParentCalculation()
    {
        var source = Read("Core/Db/SqlServerDatabase.SpecialColumns.cs");
        var refresh = source[source.IndexOf("private static void RefreshAreaParent(", StringComparison.Ordinal)..];
        Assert.Contains("JOIN dbo.systems sy ON sy.id=p.system_id", refresh);
        Assert.Contains("RequireAreaSummaryOwner(positionId, summaryId, childSystem, summarySystem, childContract, contractId);", refresh);
        var members = refresh.IndexOf("RequireAreaSummaryMember(id, SqlInteger.ReadInt64(r, 5), summaryId, summarySystem);", StringComparison.Ordinal);
        var compute = refresh.IndexOf("AreaCellPresentation.SummaryQuantity(values)", StringComparison.Ordinal);
        var update = refresh.IndexOf("UPDATE dbo.positions SET qty=@qty WHERE id=@id AND system_id=@system", StringComparison.Ordinal);
        Assert.True(members >= 0 && members < compute && compute < update);
        Assert.Contains("if (!editedChildFound)", refresh[..compute]);
    }

    [Fact]
    public void MaterialsAndCompanionCallersRetainOneParentWriterAndExistingFinancialFences()
    {
        Assert.Contains("SqlServerCostSummary.SaveSummaryCells", Read("App/EstimateView.Materials.Queue.cs"));
        Assert.Contains("SqlServerDatabase.SaveCellCore", Read("Core/Db/SqlServerCostSummary.cs"));
        var cell = Read("Core/Db/SqlServerDatabase.cs");
        Assert.Contains("THEN 1 ELSE 0 END,p.parent_id ", cell);
        Assert.Contains("FROM dbo.positions p WITH (UPDLOCK, HOLDLOCK)", cell);
        Assert.Contains("hasParent = !r.IsDBNull(15);", cell);
        Assert.Contains("bool scopedArea = assignedCatalogs is not null || scopedQuantity is not null;", cell);
        Assert.Contains("if ((hasParent || !scopedArea) && field is (\"qty\" or \"name\" or \"unit\"))\n            RefreshAreaParent", cell);
        Assert.Contains("RefreshAreaParent(conn, tx, id, contractId, objectId", Read("Core/Db/SqlServerNumericPaste.cs"));
        var refresh = Read("Core/Db/SqlServerDatabase.SpecialColumns.cs");
        Assert.Contains("if (field == \"area_manual\")\n            RefreshAreaParent", refresh);
        Assert.Contains("a.signed=1", refresh);
        Assert.Contains("sh.fixed=1", refresh);
        Assert.Contains("shipment_id IS NOT NULL", refresh);
        Assert.Contains("c.stage_of=@full", refresh);
    }

    [Theory]
    [InlineData(21L, 20L, 31L, 31L, 41L, 41L, true)]
    [InlineData(21L, 20L, 31L, 32L, 41L, 41L, false)]
    [InlineData(21L, 20L, 31L, 31L, 41L, 42L, false)]
    [InlineData(20L, 20L, 31L, 31L, 41L, 41L, false)]
    [InlineData(3_000_000_001L, 3_000_000_002L, 3_000_000_003L, 3_000_000_003L, 41L, 41L, true)]
    public void NativeParentScopeIsExact(long position, long parent, long childSystem, long parentSystem,
        long contract, long expected, bool accepted)
    {
        void Require() => SqlServerDatabase.RequireAreaSummaryOwner(position, parent, childSystem, parentSystem, contract, expected);
        if (accepted) Require();
        else Assert.Throws<DBConcurrencyException>(Require);
    }

    [Fact]
    public void AForeignSiblingCannotBeIncludedEvenWhenTheEditedChildIsValid()
    {
        SqlServerDatabase.RequireAreaSummaryOwner(3, 1, 21, 21, 9, 9);
        SqlServerDatabase.RequireAreaSummaryMember(4, 21, 1, 21);
        Assert.Throws<DBConcurrencyException>(() => SqlServerDatabase.RequireAreaSummaryMember(5, 22, 1, 21));
        Assert.Throws<DBConcurrencyException>(() => SqlServerDatabase.RequireAreaSummaryMember(1, 21, 1, 21));
    }

    private static string Read(string path)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core")))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta." + path)).Replace("\r\n", "\n");
    }
}
