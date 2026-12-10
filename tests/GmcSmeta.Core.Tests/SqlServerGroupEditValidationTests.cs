using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

/// <summary>
/// Rejected requests never open a SQL connection. This complements the
/// real SQL Server pilot transaction test to be run on the user's PC.
/// </summary>
public sealed class SqlServerGroupEditValidationTests
{
    [Fact]
    public void SingleRowCannotBeSavedAsEqualGroup()
    {
        var result = SqlServerDatabase.SaveGroup("not a connection string",
            20, "вентилятор|шт", new long[] { 2 }, "price", "300", "rev");
        Assert.False(result.Saved);
        Assert.Equal(0, result.Changed);
    }

    [Fact]
    public void DuplicateIdsCannotBeEditedTwice()
    {
        var result = SqlServerDatabase.SaveGroup("not a connection string",
            20, "вентилятор|шт", new long[] { 2, 2 }, "price", "300", "rev");
        Assert.False(result.Saved);
    }

    [Theory]
    [InlineData("qty")]
    [InlineData("note")]
    [InlineData("contract_id")]
    [InlineData("price; DROP TABLE positions")]
    public void OnlyWhitelistedColumnsAllowed(string field)
    {
        var result = SqlServerDatabase.SaveGroup("not a connection string",
            20, "вентилятор|шт", new long[] { 2, 3 }, field, "300", "rev");
        Assert.False(result.Saved);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("abc")]
    [InlineData("1/0")]
    public void InvalidNumericInputFailsBeforeConnection(string input)
    {
        var result = SqlServerDatabase.SaveGroup("not a connection string",
            20, "вентилятор|шт", new long[] { 2, 3 }, "price", input, "rev");
        Assert.False(result.Saved);
    }

    [Fact]
    public void EmptyNameRejectedWithoutContactingSqlServer()
    {
        var result = SqlServerDatabase.SaveGroup("not a connection string",
            20, "вентилятор|шт", new long[] { 2, 3 }, "name", "", "rev");
        Assert.False(result.Saved);
    }

    [Fact]
    public void GroupWriterKeepsOriginalBaselineAndBatchesActUpdates()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerGroupEdit.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var sql = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerGroupEdit.cs"));
        Assert.Contains("RequireDocumentBaseline(conn, tx", sql);
        Assert.Contains("EstimateMutationScope.RequireDocument(conn, tx", sql);
        Assert.Contains("EstimateGroups.SameMembers", sql);
        Assert.Contains("WHERE a.contract_id<>@contract", sql);
        Assert.Contains("WHERE a.signed=0 AND a.contract_id=@contract", sql);
        Assert.DoesNotContain("TouchedUnsignedActs(conn, tx, row.Id", sql);
        Assert.Contains("SqlServerStages.RefreshLinkedPrices(conn, tx, contractId, linkedPriceSources)", sql);
        var receipt = sql.IndexOf("var receipt = DocumentWriteReceipt", StringComparison.Ordinal);
        Assert.True(receipt >= 0 && sql.IndexOf("tx.Commit();", receipt, StringComparison.Ordinal) > receipt);
        var ui = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.Groups.cs"));
        Assert.Contains("var revision = _publishedEstimateRevision;", ui);
        Assert.Contains("field, input, revision, baseline", ui);
        Assert.DoesNotContain("field, input, _serverRevision", ui);
        Assert.Contains("AcceptMoveReceipt(receipt)", ui);
    }

}
