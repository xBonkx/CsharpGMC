namespace GmcSmeta.Core.Tests;

public sealed class SqlLinkedActReceiptReadbackSourceTests
{
    [Fact]
    public void LinkedChargeRejectsChangedLegalParentInTheSameReceiptSnapshot()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "src/GmcSmeta.Core/Db/SqlActReceiptReadback.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root.FullName, relative));
        Assert.Contains("SqlFeedSnapshot.RequireSnapshot(conn,tx);", source);
        Assert.Contains("new SqlWriteTarget(SqlWriteEntity.Contract,contractId,\"base_contract_id\")", source);
        Assert.Contains("LEFT JOIN dbo.contracts b ON b.id=c.base_contract_id AND b.agreement_id=c.agreement_id", source);
        Assert.Contains("b.object_id=c.object_id AND b.kind=N'main' AND b.base_contract_id IS NULL", source);
        Assert.Contains("expectedParent is not null && !witness.Matches(reader,2,expectedParent)", source);
    }
}
