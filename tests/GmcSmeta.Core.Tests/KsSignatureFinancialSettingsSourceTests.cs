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
        var receipt = source.IndexOf("return new(intent,", apply, StringComparison.Ordinal);
        Assert.True(before > apply && write > before && after > write && receipt > after);
        Assert.Contains("SELECT c.vat_rate,a.rows_exact", source);
        Assert.Contains("Signed=desired,Discount=ResultRate(h.Identity,desired)", source[write..receipt]);
    }
}
