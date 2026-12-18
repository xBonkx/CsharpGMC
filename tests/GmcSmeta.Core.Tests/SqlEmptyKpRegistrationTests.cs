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
        Assert.Contains("CASE WHEN EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE protocol_version=2 AND DATALENGTH(kind)=DATALENGTH(" +
            parameter + ") AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128)," +
            parameter + ")) THEN 1 ELSE 0 END", sql, StringComparison.Ordinal);
        Assert.Contains("FROM dbo.gmc_write_adapters)=", sql, StringComparison.Ordinal);
    }
}
