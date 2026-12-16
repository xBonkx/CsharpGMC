using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlServerPriceLikeValidationTests
{
    private const string Production =
        "Server=localhost;Database=GmcSmetaProduction;Integrated Security=True;TrustServerCertificate=True";

    [Fact]
    public void BatchedPriceCopyNeverConnectsToProduction()
    {
        var result = SqlServerPriceLike.SetPriceLike(Production, 10, 100,
            "price", "rev");
        Assert.False(result.Saved);
        Assert.Equal("rev", result.Revision);
        Assert.Contains("GmcSmetaPilot_", result.Error!);
    }

    [Theory]
    [InlineData("qty")]
    [InlineData("price;DELETE FROM dbo.positions")]
    [InlineData("work_price")]
    public void RejectsUnwhitelistedFieldsBeforeConnection(string field)
    {
        var result = SqlServerPriceLike.SetPriceLike("bad", 10, 100, field, "rev");
        Assert.False(result.Saved);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void MissingRevisionIsRejectedBeforeConnection(string revision)
    {
        var result = SqlServerPriceLike.SetPriceLike("bad", 10, 100, "price", revision);
        Assert.False(result.Saved);
        Assert.Equal(0, result.Changed);
        Assert.Equal(revision, result.Revision);
    }

    [Fact]
    public void InvalidIdentifiersAreRejectedBeforeConnection()
    {
        var result = SqlServerPriceLike.SetPriceLike("bad", 0, 100, "price", "rev");
        Assert.False(result.Saved);
        Assert.Equal(0, result.Changed);
    }

    [Fact]
    public void SalePricePreparationAndInversePatchOnlyTheSaleFormula()
    {
        const SqlPositionNumericField field = SqlPositionNumericField.SalePrice;
        var column = SqlPositionNumericPolicy.Column(field);
        Assert.Equal("price", column);
        Assert.Equal("formula_price", SqlPositionNumericPolicy.FormulaTarget(field));
        var stored = SqlWriteValue.From("""{"price":"=10+1","purchase_price":"=5*3","qty":"=2*4"}""");
        var oldFormula = SqlFormulaKeyEvidence.Read(stored, column);
        var desired = SqlPositionNumericPolicy.Prepare(field, SqlWriteValue.From(11d), oldFormula, "86");
        Assert.Equal(86d, Assert.IsType<double>(desired.Value.Value));
        Assert.Null(desired.Formula.Value);
        var applied = SqlFormulaKeyEvidence.Patch(stored, column, oldFormula, desired.Formula);
        Assert.Equal("""{"purchase_price":"=5*3","qty":"=2*4"}""", applied.Value);
        var reverted = SqlFormulaKeyEvidence.Patch(applied, column, desired.Formula, oldFormula);
        Assert.Equal(oldFormula, SqlFormulaKeyEvidence.Read(reverted, column));
        foreach (var other in new[] { "purchase_price", "qty" })
            Assert.Equal(SqlFormulaKeyEvidence.Read(stored, other), SqlFormulaKeyEvidence.Read(reverted, other));
    }

    [Fact]
    public void CandidateReadRestrictsRowsWithoutRelaxingTransactionGuards()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerPriceLike.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerPriceLike.cs"));
        Assert.Contains("WHERE sy.contract_id=@contract AND p.parent_id IS NULL ", source);
        Assert.Contains("AND (p.out_of_kp=0 OR p.out_of_kp IS NULL) ", source);
        Assert.Contains("ORDER BY sy.[order],sy.id,p.[order],p.id", source);
        Assert.Contains("WITH (UPDLOCK,HOLDLOCK)", source);
        Assert.Contains("PriceLikeBatchPlan.Build(RowsOf(conn, contractId, tx), positionId, field)", source);
        Assert.Contains("IF (SELECT COUNT(1) FROM @updated) <> @expected", source);
    }

    [Fact]
    public void LegacyPriceCopyUsesCallerTransactionCoreBeforeBumpingRevision()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerPriceLike.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var db = Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db");
        var source = File.ReadAllText(Path.Combine(db, "SqlServerPriceLike.cs"));
        var start = source.IndexOf("internal static void ApplyPriceLikeCore(", StringComparison.Ordinal);
        Assert.True(start > 0, "The same DML must be available to a caller-owned transaction.");
        var legacy = source[..start];
        var core = source[start..];
        Assert.Matches(@"(?s)LockRevision.*ApplyPriceLikeCore.*BumpPositionRevision.*tx.Commit", legacy);
        Assert.DoesNotContain("UPDATE p SET", legacy);
        Assert.Matches(@"(?s)UPDATE p SET.*UPDATE al SET.*WHERE a.signed=0.*INSERT INTO dbo.change_log.*RefreshLinkedPrices", core);
        Assert.Contains("deferredStageMoney", core);
        Assert.DoesNotContain("LockRevision", core);
        Assert.DoesNotContain("BumpPositionRevision", core);
        Assert.DoesNotContain(".Commit(", core);

        var stages = File.ReadAllText(Path.Combine(db, "SqlServerStages.SystemMoney.cs"));
        Assert.Contains("verify: deferredMoney is not null, deferred: deferredMoney", stages);
    }
}
