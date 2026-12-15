namespace GmcSmeta.Core.Tests;

public sealed class KsSignatureFinancialSettingsSourceTests
{
    [Fact]
    public void SignAndUnsignPreserveNativeVatAndRoundingAfterAudit()
    {
        const string relativePath = "src/GmcSmeta.Core/Db/SqlActSignatureCommand.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relativePath))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relativePath));
        var apply = source.IndexOf("public SqlWriteReceipt Apply(", StringComparison.Ordinal);
        Assert.True(apply >= 0);
        var before = source.IndexOf("var financialSettings=ReadNativeFinancialSettings(conn,tx,h.Identity.ContractId,h.ActId);", apply,
            StringComparison.Ordinal);
        var write = source.IndexOf("SqlServerActs.ApplySignature(", apply, StringComparison.Ordinal);
        var after = source.IndexOf("ReadNativeFinancialSettings(conn,tx,h.Identity.ContractId,h.ActId)!=financialSettings", apply,
            StringComparison.Ordinal);
        var receipt = source.IndexOf("return receipt;", apply, StringComparison.Ordinal);
        Assert.True(before > apply && write > before && after > write && receipt > after);
        Assert.Contains("SELECT c.vat_rate,a.rows_exact", source);
        Assert.Contains("Signed=desired,Discount=ResultRate(h.Identity,desired)", source[write..receipt]);
        Assert.Contains("after.Identity.SameNative(expected)", source[write..receipt]);
    }

    [Fact]
    public void ScopedSignatureConfirmsItsExactAuditRowAfterTriggers()
    {
        const string relativePath = "src/GmcSmeta.Core/Db/SqlServerActs.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relativePath))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relativePath));
        var apply = source.IndexOf("internal static string? ApplySignature(", StringComparison.Ordinal);
        Assert.True(apply >= 0);
        var insert = source.IndexOf("OUTPUT INSERTED.id,INSERTED.ts,INSERTED.object_id INTO @inserted", apply, StringComparison.Ordinal);
        Assert.True(insert > apply);
        var read = source.IndexOf("FROM dbo.change_log l WHERE l.id=i.id", insert, StringComparison.Ordinal);
        Assert.True(read > insert);
        var verify = source.IndexOf("!reader.Read() || !reader.GetBoolean(0) || reader.Read() || reader.NextResult()", read, StringComparison.Ordinal);
        Assert.True(verify > read);
        var readback = source[read..verify];
        Assert.Contains("l.ts=i.ts",readback);
        Assert.Contains("l.object_id IS NULL AND i.object_id IS NULL",readback);
        Assert.Contains("confirmed_native_audit",readback);
        Assert.Contains("l.contract_id=@contract AND l.entity_id=@id",readback);
        Assert.Contains("DATALENGTH(l.entity)=DATALENGTH(N'act')",readback);
        Assert.Contains("CONVERT(varbinary(max),l.[user])=CONVERT(varbinary(max),@user)",readback);
        Assert.Contains("CONVERT(varbinary(max),l.action)=CONVERT(varbinary(max),@action)",readback);
        Assert.Contains("CONVERT(varbinary(max),l.details)=CONVERT(varbinary(max),@details)",readback);
        Assert.Contains("if (SqlDmlCount.Execute(log) != 1)",readback);
        var command = File.ReadAllText(Path.Combine(root.FullName,"src/GmcSmeta.Core/Db/SqlActSignatureCommand.cs"));
        Assert.Contains("schema31:true,verifyNativeAudit:true",command);
    }
}
