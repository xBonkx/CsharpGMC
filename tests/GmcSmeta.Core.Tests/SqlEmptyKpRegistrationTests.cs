using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlEmptyKpRegistrationTests
{
    private const string Kind = "fixture32_empty_kp_create";

    [Fact]
    public void EmptyKpKindIsKnownButNotEnabledByTheDefaultSet()
    {
        Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(Kind));
        Assert.False(SqlWriteProtocolAdmission.IsFixture32Kind(Kind.ToUpperInvariant()));
        Assert.DoesNotContain(Kind, SqlWriteProtocolAdmission.Fixture32Kinds);
    }

    [Fact]
    public void EmptyKpExtensionIsCountedOnlyWhenItsBinaryExactKindExists()
    {
        using var command = new SqlCommand();
        var sql = SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(command);
        Assert.Equal(44, command.Parameters["@manifestKindCount"].Value);
        const string parameter = "@manifestEmptyKpCreateKind";
        Assert.True(command.Parameters.Contains(parameter));
        Assert.Equal(Kind, command.Parameters[parameter].Value);
        // The current registry aggregate computes one flag per exact binary
        // extension rather than a separate EXISTS scan. Bind the actual flag
        // to its use in the required registry total, not a hardcoded alias.
        var expression = "MAX(CASE WHEN protocol_version=2 AND DATALENGTH(kind)=DATALENGTH(" +
            parameter + ") AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128)," +
            parameter + ") THEN 1 ELSE 0 END) AS ";
        var flags = System.Text.RegularExpressions.Regex.Matches(sql,
            System.Text.RegularExpressions.Regex.Escape(expression) + @"(k[0-9]+)(?=,| FROM)");
        var flag = Assert.Single(flags.Cast<System.Text.RegularExpressions.Match>()).Groups[1].Value;
        Assert.Contains(" + CASE WHEN flags." + flag + "=1 THEN 1 ELSE 0 END", sql, StringComparison.Ordinal);
        Assert.Contains("SELECT COUNT(*) AS total,", sql, StringComparison.Ordinal);
        Assert.Contains("FROM dbo.gmc_write_adapters) flags WHERE flags.total=(@manifestKindCount +", sql, StringComparison.Ordinal);
        Assert.Contains("EXCEPT SELECT DATALENGTH(kind),CONVERT(varbinary(128),kind) FROM dbo.gmc_write_adapters WHERE protocol_version=2", sql, StringComparison.Ordinal);
    }
}
