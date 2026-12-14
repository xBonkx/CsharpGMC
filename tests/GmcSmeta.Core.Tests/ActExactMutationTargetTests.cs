namespace GmcSmeta.Core.Tests;

public sealed class ActExactMutationTargetTests
{
    private static string Source(string relative)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, relative));
    }

    [Theory]
    [InlineData("src/GmcSmeta.Core/Db/SqlServerActs.Schema31.cs", "private static SqlServerDatabase.SaveResult SaveDiscountCore(", "contractId")]
    [InlineData("src/GmcSmeta.Core/Db/SqlServerActs.Schema31Sections.cs", "private static SqlServerDatabase.SaveResult SaveSectionsCore(", "snapshot.ContractId")]
    [InlineData("src/GmcSmeta.Core/Db/SqlServerActs.Extras.cs", "public static long UpdateExtraLine(", "row.ContractId")]
    [InlineData("src/GmcSmeta.Core/Db/SqlServerActs.Extras.cs", "public static SqlServerDatabase.SaveResult MoveExtraLine(", "row.ContractId")]
    [InlineData("src/GmcSmeta.Core/Db/SqlServerActs.Extras.cs", "public static SqlServerDatabase.SaveResult DeleteExtraLine(", "row.ContractId")]
    [InlineData("src/GmcSmeta.Core/Db/SqlServerActs.cs", "public static long AddExtraLine(", "contractId")]
    public void ExpectedContractIsCheckedUnderRevisionLock(string path, string marker, string scope)
    {
        var source = Source(path);
        var start = source.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0);
        var revision = source.IndexOf("LockRevision", start, StringComparison.Ordinal);
        var target = source.IndexOf($"expectedContractId is long expected && expected != {scope}", start, StringComparison.Ordinal);
        var integrity = source.IndexOf("ActLinesMatchContract", start, StringComparison.Ordinal);
        Assert.True(revision > start && target > revision && integrity > target);
        Assert.Contains("IsolationLevel.Serializable", source[start..target]);
    }

    [Theory]
    [InlineData("src/GmcSmeta.App/ActsEditorView.Adjustments.cs", "result.Mode,result.Value,target.Revision,target.ContractId")]
    [InlineData("src/GmcSmeta.App/ActsEditorView.Adjustments.cs", "result,target.Revision,target.ContractId")]
    [InlineData("src/GmcSmeta.App/ActsEditorView.MoreCommands.cs", "value.Unit, value.Qty, value.Price, target.Revision, target.ContractId, target.WriteBaseline")]
    [InlineData("src/GmcSmeta.App/ActsEditorView.ExtraMenu.cs", "expectedContractId: contractId, documentBaseline: baseline")]
    [InlineData("src/GmcSmeta.App/ActsEditorView.xaml.cs", "values.Name, values.Unit, values.Price, target.Revision, target.ContractId, target.WriteBaseline")]
    public void UiPassesConfirmedDocument(string path, string call) =>
        Assert.Contains(call, Source(path));

    [Fact]
    public void ContractDiscountChecksOnlyAffectedDraftsBeforeWriting()
    {
        var source = Source("src/GmcSmeta.Core/Db/SqlServerActs.Schema31ContractDiscount.cs");
        var start = source.IndexOf("var integrity = new SqlCommand", StringComparison.Ordinal);
        var end = source.IndexOf("UPDATE dbo.contracts SET discount_percent", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var guard = source[start..end];
        Assert.Contains("a.contract_id=@id AND a.signed=0 AND a.discount_override=0 AND a.manual_total_cents<0", guard);
        Assert.Contains("sy.contract_id<>a.contract_id", guard);
        Assert.Contains("p.parent_id IS NOT NULL", guard);
        Assert.Contains("GROUP BY a.id,al.position_id HAVING COUNT_BIG(*)>1", guard);
        Assert.Contains("if(SqlInteger.RequireInt32(integrity.ExecuteScalar())!=1)",guard);
        Assert.Contains("return \"В черновиках КС есть некорректные позиции.", guard);
    }
}
