using GmcSmeta.Core.Domain;
namespace GmcSmeta.Core.Tests;

public sealed class IndentHierarchyPlanTests
{
    private static IndentHierarchyPlan.Row R(long id, long? parent, long order, bool normal = true) =>
        new(id, parent, order, normal);

    [Fact]
    public void IndentKeepsEveryRowAndUsesImmediateRootWithStableTieBreak()
    {
        var plan = IndentHierarchyPlan.Build(new[] { R(5,null,3), R(2,null,1),
            R(3,2,2), R(4,null,3), R(6,null,4) }, 5, true);
        Assert.Null(plan.OldParentId);
        Assert.Equal(4L, plan.NewParentId);
        Assert.Equal(new long[] { 2,3,4,5,6 }, plan.OrderedIds);
    }

    [Fact]
    public void OutdentRetainsOriginalOrderAndOtherComponents()
    {
        var plan = IndentHierarchyPlan.Build(new[] { R(1,null,0), R(2,1,1),
            R(3,1,2), R(4,null,3) }, 2, false);
        Assert.Equal(1L, plan.OldParentId);
        Assert.Null(plan.NewParentId);
        Assert.Equal(new long[] { 1,3,2,4 }, plan.OrderedIds);
    }

    [Fact]
    public void RejectsFirstRootAndRootWithChildren()
    {
        var rows = new[] { R(1,null,0), R(2,null,1), R(3,2,2) };
        Assert.Throws<InvalidOperationException>(() => IndentHierarchyPlan.Build(rows,1,true));
        Assert.Throws<InvalidOperationException>(() => IndentHierarchyPlan.Build(rows,2,true));
    }

    [Fact]
    public void RejectsProtectedParentRatherThanSkippingToEarlierRoot()
    {
        var rows = new[] { R(1,null,0), R(2,null,1,false), R(3,null,2), R(4,2,3) };
        Assert.Throws<InvalidOperationException>(() => IndentHierarchyPlan.Build(rows,3,true));
        Assert.Throws<InvalidOperationException>(() => IndentHierarchyPlan.Build(rows,4,false));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void RejectsMalformedHierarchyBeforeAnyChange(int kind)
    {
        var bad = kind switch
        {
            0 => new[] { R(1,null,0), R(2,99,1) },
            1 => new[] { R(1,2,0), R(2,1,1) },
            2 => new[] { R(1,null,0), R(2,1,1), R(3,2,2) },
            _ => new[] { R(1,null,0), R(1,null,1) }
        };
        Assert.Throws<InvalidOperationException>(() => IndentHierarchyPlan.Build(bad,1,false));
    }

    [Fact]
    public void OwnedIndentRechecksRelatedRowsAfterAuditAndBeforeReceipt()
    {
        const string relative = "src/GmcSmeta.Core/Db/SqlScopedPositionIndentWrite.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        const string proof = "LockMembership(conn,tx,original,moving.Id,moving.ParentId,desiredParent)";
        var before = source.IndexOf(proof, StringComparison.Ordinal);
        var update = source.IndexOf("UPDATE p SET parent_id=@next", StringComparison.Ordinal);
        var audit = source.IndexOf("SqlServerDatabase.LogPositionChanges(", StringComparison.Ordinal);
        var after = source.LastIndexOf(proof, StringComparison.Ordinal);
        var receipt = source.IndexOf("return new SqlWriteReceipt(", StringComparison.Ordinal);
        Assert.True(before >= 0 && update > before && audit > update && after > audit && receipt > after);

        var membership = source[source.IndexOf("private static HashSet<long> LockMembership", StringComparison.Ordinal)..];
        Assert.Contains("CASE WHEN p.id IN (@id,@old,@next) THEN p.extra_json END", membership);
        foreach (var link in new[] { "dbo.act_lines", "dbo.procurement", "dbo.movements", "dbo.shipment_lines", "p.stage_src IN" })
            Assert.Contains(link, membership);
        Assert.Contains("if (reader.NextResult())", membership);
    }

    [Fact]
    public void MissingSourceAndWrongDirectionRejected()
    {
        var rows = new[] { R(1,null,0), R(2,1,1) };
        Assert.Throws<InvalidOperationException>(() => IndentHierarchyPlan.Build(rows,99,true));
        Assert.Throws<InvalidOperationException>(() => IndentHierarchyPlan.Build(rows,2,true));
        Assert.Throws<InvalidOperationException>(() => IndentHierarchyPlan.Build(rows,1,false));
    }
}
