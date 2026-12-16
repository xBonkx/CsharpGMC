using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlStrictMetaRevGuardTests
{
    [Theory]
    [InlineData("SELECT [value] FROM dbo.meta WHERE [key]=N'rev'")]
    [InlineData("SELECT [value] FROM dbo.meta WHERE [key]=N'rev '")]
    [InlineData("UPDATE [dbo].[meta] SET [value]=@v WHERE [key]='REV'")]
    [InlineData("SELECT [value] FROM dbo.meta WHERE [key]=@key")]
    [InlineData("SELECT * FROM dbo.meta")]
    [InlineData("SELECT * FROM meta WHERE [key]='safe' OR 1=1")]
    [InlineData("SELECT * FROM meta WHERE NOT [key]='safe'")]
    [InlineData("SELECT * FROM meta m WHERE NOT m.[key]='safe'")]
    [InlineData("SELECT * FROM meta WHERE CASE WHEN [key]='safe' THEN 0 ELSE 1 END=1")]
    [InlineData("SELECT * FROM meta WHERE [key]='r'+'ev'")]
    [InlineData("SELECT * FROM meta WHERE [key] LIKE 'r%'")]
    [InlineData("SELECT * FROM meta WHERE [key] IN ('safe','rev')")]
    [InlineData("SELECT * FROM meta WHERE [key]='safe'; SELECT * FROM meta")]
    [InlineData("SELECT * FROM meta SELECT * FROM meta WHERE [key]='safe'")]
    [InlineData("UPDATE meta SET [key]='rev' WHERE [key]='safe'")]
    [InlineData("UPDATE meta SET [key]=CHAR(114)+'ev' WHERE [key]='safe'")]
    [InlineData("EXEC(N'SELECT value FROM dbo.meta')")]
    public void RejectsRevisionAndUnprovedMetaAccessBeforeExecution(string sql)
    {
        using var command = new SqlCommand(sql);
        command.Parameters.AddWithValue("@key", "rev");
        Assert.Throws<InvalidOperationException>(() => SqlStrictMetaRevGuard.RequireAllowed(command));
        Assert.Equal(sql, command.CommandText);
    }

    [Theory]
    [InlineData("SELECT [value] FROM dbo.meta WHERE [key]=N'schema_version'")]
    [InlineData("SELECT m.[value] FROM dbo.meta m WHERE m.[key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),@id)")]
    [InlineData("SELECT m.[value] FROM dbo.meta m WHERE m.[key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),@id) AND m.[value] IS NOT NULL")]
    [InlineData("SELECT [key],[value] FROM dbo.meta WHERE [key] IN (@a,@b)")]
    [InlineData("SELECT * FROM dbo.positions; -- meta rev\n")]
    [InlineData("SELECT 'meta rev' AS text")]
    [InlineData("SELECT [value] FROM dbo.meta /* outer /* rev */ end */ WHERE [key]='schema_version'")]
    public void AllowsProvedOtherKeysAndNonMetadataCommands(string sql)
    {
        using var command = new SqlCommand(sql);
        command.Parameters.AddWithValue("@a", "ks3_order:1");
        command.Parameters.AddWithValue("@b", "ks3_initial:1");
        SqlStrictMetaRevGuard.RequireAllowed(command);
    }

    [Fact]
    public void ReportContainsCallerButNoSqlOrValues()
    {
        var report = SqlStrictMetaRevGuard.CaptureReport();
        Assert.Contains(nameof(ReportContainsCallerButNoSqlOrValues), report.Site);
        Assert.Equal(12, report.Id.Length);
        Assert.NotEmpty(report.Stack);
        Assert.DoesNotContain("SELECT", System.Text.Json.JsonSerializer.Serialize(report));
    }
}
