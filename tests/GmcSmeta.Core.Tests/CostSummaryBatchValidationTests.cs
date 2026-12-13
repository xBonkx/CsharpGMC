using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class CostSummaryBatchValidationTests
{
    private const string Pilot = "Server=invalid;Database=GmcSmetaPilot_BatchValidation;Integrated Security=true;Connect Timeout=1";
    private const string Production = "Server=invalid;Database=GmcSmeta;Integrated Security=true;Connect Timeout=1";

    [Fact]
    public void CancelledReadDoesNotAttemptToUseClosedConnection()
    {
        using var connection = new Microsoft.Data.SqlClient.SqlConnection(Pilot);
        var token = new CancellationToken(canceled: true);
        Assert.Throws<OperationCanceledException>(() => SqlServerCostSummary.Summary(connection, 1, token));
        Assert.Equal(System.Data.ConnectionState.Closed, connection.State);
    }

    [Fact]
    public void CancelledMaterialsReadDoesNotAttemptToUseClosedConnection()
    {
        using var connection = new Microsoft.Data.SqlClient.SqlConnection(Pilot);
        var token = new CancellationToken(canceled: true);
        Assert.Throws<OperationCanceledException>(() => SqlServerCostSummary.MaterialsData(connection, 1, token));
        Assert.Equal(System.Data.ConnectionState.Closed, connection.State);
    }

    [Fact]
    public async Task CancelledTotalsReadDoesNotAttemptToUseClosedConnection()
    {
        using var connection = new Microsoft.Data.SqlClient.SqlConnection(Pilot);
        var token = new CancellationToken(canceled: true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CostFinancialSnapshot.ReadTotalsAsync(connection, 1, null, "", token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CostFinancialSnapshot.ReadTotalsAsync(Pilot, 1, null, "", token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CostFinancialSnapshot.ReadTotalsWithBaselineAsync(connection, 1, null, "", "rev", null, token));
        Assert.Throws<OperationCanceledException>(() =>
            SqlServerCostTotals.SummaryAndTotals(connection, 1, token));
        Assert.Equal(System.Data.ConnectionState.Closed, connection.State);
    }

    [Fact]
    public void BatchRefusesProductionBeforeOpeningConnection()
    {
        Assert.Throws<InvalidOperationException>(() => SqlServerCostSummary.SaveSummaryCells(
            Production, 1, new[] { (1L, "12"), (2L, "13") }, "price", "rev"));
    }

    [Theory]
    [InlineData("price", "bad")]
    [InlineData("purchase_price", "-1")]
    [InlineData("work_sell", "bad")]
    public void BatchValidatesAllInputsBeforeOpeningConnection(string field, string input)
    {
        var result = SqlServerCostSummary.SaveSummaryCells(
            Pilot, 1, new[] { (1L, "12"), (2L, input) }, field, "rev");
        Assert.False(result.Saved);
        Assert.Equal("rev", result.Revision);
    }

    [Fact]
    public void SingleSellingPriceReusesAuditedReceiptAfterLinkedRefresh()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db")))
            root = root.Parent;
        Assert.NotNull(root);
        var dir = Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db");
        var sql = File.ReadAllText(Path.Combine(dir, "SqlServerCostSummary.cs"));
        var refresh = sql.IndexOf("SqlServerStages.RefreshLinkedPrices(conn, tx, contractId, linkedPriceSources)", StringComparison.Ordinal);
        var receipt = sql.IndexOf("SqlServerDatabase.ReadCellReceiptBaseline(conn, tx, before, edits[0].PositionId, field)", StringComparison.Ordinal);
        Assert.True(refresh >= 0 && receipt > refresh);
        Assert.Contains("field == \"price\" && edits.Count == 1", sql);
        var shared = File.ReadAllText(Path.Combine(dir, "SqlServerDatabase.CellConcurrency.cs"));
        Assert.Contains("before.CanProjectLeafReceipt(positionId, field)", shared);
        Assert.Contains("ReadIsolatedCellReceiptRow(conn, tx, before.ContractId, positionId, leaf)", shared);
        Assert.Contains("return ReadCellWriteBaseline(conn, tx, before.ContractId)", shared);
    }

    [Fact]
    public void BatchRefusesDuplicateAndInvalidTargets()
    {
        foreach (var ids in new[] { new[] { (1L, "12"), (1L, "13") }, new[] { (1L, "12"), (0L, "13") } })
            Assert.False(SqlServerCostSummary.SaveSummaryCells(Pilot, 1, ids, "price", "rev").Saved);
    }
}
