using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ActMutationLineScopeTests
{
    private static string Source()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "src/GmcSmeta.Core/Db/SqlServerActs.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, relative));
    }

    [Theory]
    [InlineData("public static SqlServerDatabase.SaveResult Delete(", "INSERT dbo.change_log")]
    [InlineData("public static SqlServerDatabase.SaveResult SetQty(", "if (!PositionBelongsToContract")]
    [InlineData("public static SqlServerDatabase.SaveResult SetQtyWithFormula(", "ApplyWithFormula(conn")]
    [InlineData("private static SqlServerDatabase.SaveResult SaveQuantityBatchCore(", "ApplyWithFormula(conn")]
    [InlineData("private static SqlServerDatabase.SaveResult ToggleSignedCore(", "UPDATE dbo.acts SET signed")]
    public void MutationsValidateEveryExistingActLineBeforeWriting(string startMarker, string writeMarker)
    {
        var source = Source();
        var start = source.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.True(start >= 0);
        var guard = source.IndexOf("if (!ActLinesMatchContract(conn, tx, actId, contractId))", start, StringComparison.Ordinal);
        var write = source.IndexOf(writeMarker, start, StringComparison.Ordinal);
        var revision = source.IndexOf("LockRevision", start, StringComparison.Ordinal);
        Assert.True(revision >= start && guard > revision && write > guard);
        Assert.Contains("IsolationLevel.Serializable", source[start..guard]);
        Assert.Contains("SaveResult.Fail", source[guard..write]);
    }

    [Fact]
    public void GuardRejectsMissingForeignChildAndDuplicatePositions()
    {
        var source = Source();
        var start = source.IndexOf("internal static bool ActLinesMatchContract(", StringComparison.Ordinal);
        var end = source.IndexOf("private static bool PositionBelongsToContract(", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var method = source[start..end];
        foreach (var check in new[] { "LEFT JOIN dbo.positions", "LEFT JOIN dbo.systems",
            "p.id IS NULL", "sy.id IS NULL", "sy.contract_id IS NULL", "sy.contract_id<>@cid",
            "p.parent_id IS NOT NULL", "GROUP BY position_id HAVING COUNT_BIG(*)>1",
            "WHERE al.act_id=@act", "WHERE act_id=@act", "conn, tx",
            "SqlDbType.BigInt).Value = actId", "SqlDbType.BigInt).Value = contractId" })
            Assert.Contains(check, method);
        Assert.Contains("InvalidActLinesPredicate", method);
        var scopedPath = "src/GmcSmeta.Core/Db/SqlActChargeCommand.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, scopedPath))) root = root.Parent;
        Assert.NotNull(root);
        var scoped = File.ReadAllText(Path.Combine(root!.FullName, scopedPath));
        Assert.Contains("SqlServerActs.InvalidActLinesPredicate", scoped);
        Assert.Contains("AND DATALENGTH(c.form)=0", scoped);
        Assert.DoesNotContain("AND c.form=N''", scoped);
        Assert.DoesNotContain("SqlServerActs.ActLinesMatchContract(", scoped);
        Assert.Contains("c.id=@cid", scoped);
        Assert.Contains("cmd.Parameters.Add(\"@cid\",SqlDbType.BigInt).Value=contractId", scoped);
    }
    [Fact]
    public void DirectChargeAcknowledgementRechecksMainAndLinkedNativeAmountsAfterTriggers()
    {
        const string relative = "src/GmcSmeta.Core/Db/SqlActChargeCommand.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var apply = source.IndexOf("internal static IReadOnlyList<SqlWriteAppliedChange> ApplySelected(", StringComparison.Ordinal);
        Assert.True(apply >= 0);
        var evidence = source[apply..];
        var original = evidence.IndexOf("var current=SqlActChargeOriginal.ReadGroup", StringComparison.Ordinal);
        var output = evidence.IndexOf("OUTPUT", StringComparison.Ordinal);
        var reread = evidence.IndexOf("var persisted=SqlActChargeOriginal.ReadGroup", StringComparison.Ordinal);
        var result = evidence.LastIndexOf("return actual;", StringComparison.Ordinal);
        Assert.True(original >= 0 && output > original && reread > output && result > reread);
        Assert.Contains("reader.Close();", evidence[output..reread]);
        Assert.Contains("row.Value.Equals(receipt.After)", evidence[reread..result]);
        Assert.Contains("row.Value.Equals(requested.Desired)", evidence[reread..result]);
        Assert.Contains("captureUnselected:true", evidence[reread..result]);
        Assert.DoesNotContain("if(linked)", evidence[output..result]);
        Assert.Contains("deleted.[{SqlActChargeOriginal.Column(field)}]", evidence[output..reread]);
        Assert.Contains("persisted[0].UnselectedAmounts.SequenceEqual(untouched)", evidence[reread..result]);
    }

    [Fact]
    public void DirectSpecialChargePinsExactTagRulesAndFinancialInputs()
    {
        var tag=SqlActChargeOriginal.RequireSpecialForm("dns",7,"dns","{\"vat_top\":true}",20d,true);
        var date=new DateTime(2026,12,15);
        var basis=new SqlActChargeOriginal.Scope(Guid.NewGuid(),1,2,3,"version","MAIN","dns",
            "A-1",date,date,date,"sum","main",null,"",null,false,SpecialForm:tag);
        Assert.True(basis.SameNative(basis with {}));
        Assert.False(basis.SameNative(basis with {SpecialForm=tag with {Id=8}}));
        Assert.False(basis.SameNative(basis with {SpecialForm=tag with {Rules="{}"}}));
        Assert.False(basis.SameNative(basis with {SpecialForm=tag with {VatRateBits=BitConverter.DoubleToInt64Bits(21d)}}));
        Assert.False(basis.SameNative(basis with {SpecialForm=tag with {RowsExact=false}}));
        var fence=new SqlWriteScopeRequest(new(SqlWriteEntity.Tag,7,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared);
        Assert.Contains(fence,SqlActChargeCommand.SharedScopeRequests(basis,10));
        Assert.DoesNotContain(fence,SqlActChargeCommand.SharedScopeRequests(basis with {Form="",SpecialForm=null},10));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlActChargeOriginal.RequireSpecialForm("dns",7,"DNS","{}",20d,true));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlActChargeOriginal.RequireSpecialForm("dns ",7,"dns ","{}",20d,true));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlActChargeOriginal.RequireSpecialForm("dns",7,"dns","[]",20d,true));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlActChargeOriginal.RequireSpecialForm("dns",7,"dns","{",20d,true));
        // The editor treats any true occurrence as enabled, but financial
        // reports read the last property. Such a form is not an exact basis.
        const string ambiguous="{\"vat_top\":true,\"vat_top\":false}";
        Assert.False(GmcSmeta.Core.Domain.KsFinancialPolicy.HasRule(ambiguous,"vat_top"));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlActChargeOriginal.RequireSpecialForm("dns",7,"dns",ambiguous,20d,true));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlActChargeOriginal.RequireSpecialForm("r4",8,"r4",
            "{\"round_rows\":false,\"round_rows\":true}",20d,false));
        Assert.Equal("{\"vat_top\":true,\"round_rows\":false}",
            SqlActChargeOriginal.RequireSpecialForm("dns",7,"dns",
                "{\"vat_top\":true,\"round_rows\":false}",20d,true).Rules);

        // Native NVARCHAR budgets count UTF-16 code units, including spaces,
        // not characters after trimming or supplementary-character folding.
        const string unicodeRules="{\"note\":\"\uD83D\uDE00\"}";
        var boundary=unicodeRules+new string(' ',SqlWriteBinaryCodec.MaxTextLength-unicodeRules.Length);
        Assert.Same(boundary,SqlActChargeOriginal.RequireSpecialForm("dns",7,"dns",boundary,20d,true).Rules);
        Assert.Throws<SqlWriteDependencyException>(()=>
            SqlActChargeOriginal.RequireSpecialForm("dns",7,"dns",boundary+" ",20d,true));
    }

}
