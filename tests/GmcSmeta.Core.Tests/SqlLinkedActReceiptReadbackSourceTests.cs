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
        var charge = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.Core/Db/SqlActChargeCommand.cs"));
        var executor = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.Core/Db/SqlWriteExecutor.cs"));
        Assert.Contains("originals[0].Identity.BaseContractId.HasValue;", charge);
        Assert.Contains("adapter is SqlActChargeCommand { RequiresTerminalGraph: true }", executor);
        Assert.Contains("charge.ApplyAndRecord(conn, tx, intent)", executor);
        var core = charge.Split("private static IReadOnlyList<SqlWriteAppliedChange> ApplySelectedCore(", StringSplitOptions.None)[1];
        var noOp = core.IndexOf("if(changed.Count==0)", StringComparison.Ordinal);
        var noOpRecord = core.IndexOf("record?.Invoke(actual);", noOp, StringComparison.Ordinal);
        var noOpVerify = core.IndexOf("var verified=SqlActChargeOriginal.ReadGroup", noOpRecord, StringComparison.Ordinal);
        var noOpReturn = core.IndexOf("return actual;", noOpVerify, StringComparison.Ordinal);
        Assert.True(noOp >= 0 && noOpRecord > noOp && noOpVerify > noOpRecord && noOpReturn > noOpVerify);
        var close = core.IndexOf("reader.Close();", StringComparison.Ordinal);
        var record = core.LastIndexOf("record?.Invoke(actual);", StringComparison.Ordinal);
        var verify = core.IndexOf("var persisted=SqlActChargeOriginal.ReadGroup", record, StringComparison.Ordinal);
        var neighbors = core.IndexOf("UnselectedAmounts.SequenceEqual(untouched)", verify, StringComparison.Ordinal);
        Assert.True(close > noOpReturn && record > close && verify > record && neighbors > verify);
    }
}
