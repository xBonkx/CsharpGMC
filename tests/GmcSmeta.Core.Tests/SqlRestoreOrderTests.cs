using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public class SqlRestoreOrderTests
{
    private static Dictionary<string,object?> Row(object id,object? parent) =>
        new() { ["id"]=id, ["parent_id"]=parent };

    [Fact]
    public void MixedNativeWidthsKeepOriginalIdsAndParents()
    {
        var leaf=Row(5000000000L,(short)7);
        var child=Row(7L,42);
        var root=Row(42L,DBNull.Value);
        var sibling=Row(8,42L);
        var result=SqlServerUndo.RestoreOrder([leaf,child,sibling,root]);
        Assert.Equal(new[]{root,child,sibling,leaf},result);
        Assert.Same(leaf,result[^1]);
        Assert.Equal((short)7,leaf["parent_id"]);
    }

    [Fact]
    public void RejectsCyclesMissingParentsAndDuplicateIdsBeforeWriting()
    {
        Assert.Throws<InvalidOperationException>(()=>SqlServerUndo.RestoreOrder([Row(1,2),Row(2,1)]));
        Assert.Throws<InvalidOperationException>(()=>SqlServerUndo.RestoreOrder([Row(1,7)]));
        Assert.Throws<InvalidOperationException>(()=>SqlServerUndo.RestoreOrder([Row(1,null),Row(1L,null)]));
        Assert.Throws<InvalidCastException>(()=>SqlServerUndo.RestoreOrder([Row(1,"2")]));
    }
}
