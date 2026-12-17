using GmcSmeta.Core.Db;
using Microsoft.Data.Sqlite;

namespace GmcSmeta.Core.Tests;

public sealed class LegalLinkWriteProofTests
{
    // Exercise the production predicate on synthetic rows, not a SQL Server trigger simulation.
    [Theory]
    [InlineData(9L, 44L, 44L, 9L, 0, true)]
    [InlineData(9L, null, null, null, null, true)]
    [InlineData(9L, null, 44L, 9L, 0, false)]
    [InlineData(9L, 44L, null, 9L, 0, false)]
    [InlineData(9L, 45L, 44L, 9L, 0, false)]
    [InlineData(8L, 44L, 44L, 9L, 0, false)]
    [InlineData(9L, 44L, 44L, 8L, 0, false)]
    [InlineData(9L, 44L, 44L, 9L, 1, false)]
    [InlineData(9L, 44L, 44L, null, null, false)]
    [InlineData(null, null, null, null, null, false)]
    public void LinkMustMatchBothOwnersAndTheExactNullableTarget(long? docOwner, long? actual,
        long? expected, long? cardOwner, int? archived, bool accepts)
    {
        using var conn = new SqliteConnection("Data Source=:memory:");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            ATTACH DATABASE ':memory:' AS dbo;
            CREATE TABLE dbo.contracts(id INTEGER PRIMARY KEY, object_id INTEGER, agreement_id INTEGER);
            CREATE TABLE dbo.agreements(id INTEGER PRIMARY KEY, object_id INTEGER, archived INTEGER);
            INSERT INTO dbo.contracts SELECT 3,@docOwner,@actual WHERE @docOwner IS NOT NULL;
            INSERT INTO dbo.agreements SELECT 44,@cardOwner,@archived WHERE @cardOwner IS NOT NULL;
            """;
        void Param(string name, object? value) => cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        Param("@docOwner", docOwner); Param("@actual", actual);
        Param("@cardOwner", cardOwner); Param("@archived", archived);
        cmd.ExecuteNonQuery();
        cmd.Parameters.Clear();
        Param("@id", 3); Param("@object", 9L); Param("@agreement", expected);
        cmd.CommandText = "SELECT EXISTS (" + SqlServerAgreements.DocumentAgreementPostimage + ")";
        Assert.Equal(accepts, Convert.ToInt64(cmd.ExecuteScalar()) == 1L);
    }
}
