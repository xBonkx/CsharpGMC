using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

[Collection("S01 process-wide diagnostic guard")]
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
    [InlineData("SELECT initial_net.[value] FROM dbo.agreements g " + SqlActChargeOriginal.LinkedInitialNetJoin)]
    public void AllowsProvedOtherKeysAndNonMetadataCommands(string sql)
    {
        using var command = new SqlCommand(sql);
        command.Parameters.AddWithValue("@a", "ks3_order:1");
        command.Parameters.AddWithValue("@b", "ks3_initial:1");
        SqlStrictMetaRevGuard.RequireAllowed(command);
    }

    [Fact]
    public void RequiredGeneratedReceiptReadIsStaticAndOptionalDynamicReadRemainsBlocked()
    {
        using var exact = new SqlCommand(SqlWriteGeneratedIds.ReadRequiredPayloadSql);
        var identity = new SqlWriteGeneratedIds.RequestIdentity(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new string('a',64));
        SqlWriteGeneratedIds.BindPayloadRead(exact, identity, SqlWriteGeneratedIds.PayloadBytes(2));
        SqlStrictMetaRevGuard.RequireAllowed(exact);
        Assert.Contains(SqlWriteGeneratedIds.RequireFixtureColumnSql, exact.CommandText);
        Assert.Contains("operation_id=@op AND client_session_id=@owner", exact.CommandText);
        Assert.Contains("request_hash=@fingerprint AND receipt_version=1 AND outcome=1", exact.CommandText);
        Assert.Contains("DATALENGTH(generated_identity)=@length", exact.CommandText);
        using var optional = new SqlCommand(SqlWriteGeneratedIds.ReadPayloadSql);
        SqlWriteGeneratedIds.BindPayloadRead(optional, identity, SqlWriteGeneratedIds.PayloadBytes(2));
        Assert.Throws<InvalidOperationException>(() => SqlStrictMetaRevGuard.RequireAllowed(optional));
    }

    [Fact]
    public void MandatoryIdentityCatalogReceiptUsesTheStaticReaderInAllThreePhases()
    {
        var source=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlEstimateIdentityCommand.Sql.cs");
        Assert.Contains("SqlWriteGeneratedIds.ReadRequiredPayload(conn, tx, identity, ProofBytes, token)",source);
        Assert.DoesNotContain("SqlWriteGeneratedIds.ReadPayload(conn, tx, identity, ProofBytes, token)",source);
        Assert.Contains("previous is { } history ? ReadProof(conn, tx, history, default)",source);
        Assert.Contains("var proof = ReadProof(conn, tx, new(intent), default)",source);
        Assert.Contains("var proof = ReadProof(conn, tx, new(Intent), token)",source);
    }

    [Fact]
    public async Task ForeignConnectionIsRejectedBeforeSyncAndAsyncOpen()
    {
        const string nonce = "0123456789abcdef0123456789abcdef";
        const string owned = @"Data Source=(localdb)\GmcSqlConcur_01234567;Initial Catalog=GmcSmetaPilot_SqlConcur_0123456789ab;Integrated Security=true;Pooling=false";
        // Loopback port 1 is deliberately NOT a working database. A regression
        // must never exercise a real office server, even in this negative test.
        const string foreign = "Data Source=tcp:127.0.0.1,1;Initial Catalog=NotAnOwnedFixture;Integrated Security=true;Connect Timeout=1;ConnectRetryCount=0;Pooling=false";
        using var guard = SqlStrictMetaRevGuard.BeginOwned(owned, nonce);
        using var sync = new SqlConnection(foreign);
        var syncError = Assert.Throws<InvalidOperationException>(() => sync.Open());
        Assert.Equal(SqlStrictMetaRevGuard.TargetError, syncError.Message);
        Assert.Equal(System.Data.ConnectionState.Closed, sync.State);
        using var asyncConnection = new SqlConnection(foreign);
        var asyncError = await Assert.ThrowsAsync<InvalidOperationException>(async () => await asyncConnection.OpenAsync());
        Assert.Equal(SqlStrictMetaRevGuard.TargetError, asyncError.Message);
        Assert.Equal(System.Data.ConnectionState.Closed, asyncConnection.State);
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

[CollectionDefinition("S01 process-wide diagnostic guard", DisableParallelization = true)]
public sealed class S01ProcessWideDiagnosticGuardCollection { }
