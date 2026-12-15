namespace GmcSmeta.Core.Tests;

public sealed class ProcurementOwnedSheetInvoiceAfterImageSourceTests
{
    [Fact]
    public void InvoiceApplyReusesPostAuditReadForNativeDependenciesBeforeReceipt()
    {
        const string relativePath = "src/GmcSmeta.Core/Db/SqlServerProcurement.SheetInvoiceWrite.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relativePath))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relativePath));
        var applyAt = source.IndexOf("public SqlWriteReceipt Apply(", StringComparison.Ordinal);
        var end = source.IndexOf("private SqlWriteExecutionResult ConfirmInner(", StringComparison.Ordinal);
        Assert.True(applyAt >= 0 && end > applyAt);
        var apply = source[applyAt..end];
        var nestedWrite = apply.IndexOf("writer.Apply(conn,tx,writer.Intent)", StringComparison.Ordinal);
        var native = apply.IndexOf("ReadInvoiceOriginals(conn,tx,contractId,ids)", StringComparison.Ordinal);
        var exact = apply.IndexOf("MatchesInvoiceAfterImage(writer.Intent,", StringComparison.Ordinal);
        var receipt = apply.IndexOf("return new SqlWriteReceipt(Intent,applied.Changes);", StringComparison.Ordinal);
        Assert.True(nestedWrite >= 0 && native > nestedWrite && exact > native && receipt > exact);
        Assert.Single(apply.Split("ReadInvoiceOriginals(", StringSplitOptions.None).Skip(1));
        Assert.Contains("row.Dependencies().Append", apply);
        Assert.Contains("row.ProtocolEpoch!=Intent.ProtocolEpoch", apply);
        Assert.Contains("preserveOthersOnly:true", apply);
        Assert.DoesNotContain("Execute", apply);
        Assert.DoesNotContain("Commit(", apply);
    }
}
