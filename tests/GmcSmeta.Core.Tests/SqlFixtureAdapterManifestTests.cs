using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlFixtureAdapterManifestTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ManifestPredicateRequiresExactCompleteKindSetAtExactVersion(bool requireDisabled)
    {
        using var command = new SqlCommand();
        var sql = SqlWriteProtocolAdmission.BindAdapterManifest(command, ["kind_a", "kind_b"], requireDisabled);
        Assert.StartsWith("(SELECT COUNT(*) FROM sys.columns", sql);
        Assert.Contains("OBJECT_ID(N'dbo.gmc_write_adapters',N'U')", sql);
        Assert.Contains("user_type_id=system_type_id AND is_nullable=0 AND is_computed=0", sql);
        Assert.Contains("name=N'kind' AND system_type_id=TYPE_ID(N'nvarchar') AND max_length=128", sql);
        Assert.Contains("name=N'protocol_version' AND system_type_id=TYPE_ID(N'int') AND max_length=4", sql);
        Assert.Contains("name=N'enabled' AND system_type_id=TYPE_ID(N'bit') AND max_length=1", sql);
        Assert.EndsWith("(SELECT COUNT(*) FROM dbo.gmc_write_adapters)=@manifestKindCount AND " +
            "NOT EXISTS(SELECT DATALENGTH(expected.kind),CONVERT(varbinary(128),expected.kind) FROM (VALUES (@manifestKind0),(@manifestKind1)) expected(kind) " +
            "EXCEPT SELECT DATALENGTH(kind),CONVERT(varbinary(128),kind) FROM dbo.gmc_write_adapters WHERE protocol_version=2" +
            (requireDisabled ? " AND enabled=0" : "") + ")", sql);
        Assert.Equal(2, command.Parameters["@manifestKindCount"].Value);
        Assert.Equal("kind_a", command.Parameters["@manifestKind0"].Value);
        Assert.Equal("kind_b", command.Parameters["@manifestKind1"].Value);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SqlWriteProtocolAdmission.BindAdapterManifest(command, [], requireDisabled));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SqlWriteProtocolAdmission.BindAdapterManifest(command, new string[513], requireDisabled));
        using var rejected = new SqlCommand();
        Assert.Throws<ArgumentException>(() =>
            SqlWriteProtocolAdmission.BindAdapterManifest(rejected, ["kind_a", "kind_a"], requireDisabled));
        Assert.Throws<ArgumentException>(() =>
            SqlWriteProtocolAdmission.BindAdapterManifest(rejected, ["KIND_A"], requireDisabled));
        Assert.Empty(rejected.Parameters);
    }
}
