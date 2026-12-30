using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlFeedSnapshotAdmissionPacketTests
{
    [Fact]
    public void BothOwnedCheckpointPathsUseOneAdmissionPacket()
    {
        var source = File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(), "..",
            "GmcSmeta.Core", "Db", "SqlPositionFeedBootstrap.cs"));
        var start = source.IndexOf("internal static OwnedProjectionCheckpoint Capture(", StringComparison.Ordinal);
        var end = source.IndexOf("// Reuse the same coherent bootstrap", start, StringComparison.Ordinal);
        var checkpoint = source[start..end];
        Assert.Single(checkpoint.Split("ReadAdmittedSchema32Kinds(conn, tx, token)", StringSplitOptions.None).Skip(1));
        Assert.DoesNotContain("ReadEnabledSchema32Kinds(conn, tx, token)", checkpoint);
        Assert.DoesNotContain("IsSchema32ReadAdmitted(conn, tx, token)", checkpoint);
        Assert.Contains("page.Cursor.IsCompletedContinuationOf(probeCursor)", checkpoint);
        Assert.Contains("ReadAdmittedSchema32Kinds(conn, tx, token) is { } enabled", checkpoint);
        Assert.Contains("CaptureSchema32ReadCursorAndKinds(conn, tx, token, recoveryBasis)", checkpoint);
        var helperStart = source.IndexOf("CaptureSchema32ReadCursorAndKinds(SqlConnection", StringComparison.Ordinal);
        var helperEnd = source.IndexOf("private const string Schema32ReadUnavailableMessage", helperStart, StringComparison.Ordinal);
        var helper = source[helperStart..helperEnd];
        Assert.Contains("CaptureSchema32Continuation(conn, tx, token, displayed, out var minimum)", helper);
        Assert.Contains("ReadAdmittedSchema32Kinds(conn, tx, token)", helper);
        Assert.Contains("throw new InvalidOperationException(Schema32ReadUnavailableMessage)", helper);
        Assert.True(helper.IndexOf("CaptureSchema32Continuation", StringComparison.Ordinal) <
            helper.IndexOf("ReadAdmittedSchema32Kinds", StringComparison.Ordinal));
        Assert.DoesNotContain("RequireRecoveryBasis", helper);
    }

    [Fact]
    public void PacketKeepsSchemaAndManifestProofAndConditionallySelectsEnabledKinds()
    {
        using var expected = new SqlCommand();
        var manifest = SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(expected);
        var expression = "CASE WHEN (" + SqlWriteProtocolAdmission.Fixture32SchemaPredicate +
            ") AND (@needNote=0 OR EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE kind=@note AND protocol_version=2 AND enabled=1))" +
            " AND (@needNumeric=0 OR EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE kind=@numeric AND protocol_version=2 AND enabled=1))" +
            " AND (@needProcurement=0 OR EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE kind=@procurement AND protocol_version=2 AND enabled=1))" +
            " AND (@needArticles=0 OR EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE kind=@articles AND protocol_version=2 AND enabled=1))" +
            " AND " + manifest + " THEN 1 ELSE 0 END";

        using var actual = new SqlCommand();
        Assert.Equal("DECLARE @readAdmission int = " + expression +
            "; SELECT @readAdmission; IF @readAdmission=1 BEGIN SELECT kind FROM dbo.gmc_write_adapters WHERE protocol_version=2 AND enabled=1; END;",
            SqlFeedSnapshot.BindSchema32ReadAdmissionPacket(actual));

        foreach (SqlParameter parameter in expected.Parameters)
        {
            var bound = actual.Parameters[parameter.ParameterName];
            Assert.Equal(parameter.SqlDbType, bound.SqlDbType);
            Assert.Equal(parameter.Size, bound.Size);
            Assert.Equal(parameter.Value, bound.Value);
        }
        Assert.Equal(expected.Parameters.Count + 8, actual.Parameters.Count);
        foreach (var flag in new[] { "@needNote", "@needNumeric", "@needProcurement", "@needArticles" })
        {
            Assert.Equal(SqlDbType.Bit, actual.Parameters[flag].SqlDbType);
            Assert.Equal(false, actual.Parameters[flag].Value);
        }
        Assert.Equal(SqlSchema32NoteCommand.CommandKind, actual.Parameters["@note"].Value);
        Assert.Equal(SqlPurchasePriceKeyCommand.FixtureKind, actual.Parameters["@numeric"].Value);
        Assert.Equal(SqlProcurementFieldCommand.FixtureKind, actual.Parameters["@procurement"].Value);
        Assert.Equal(SqlTotalsArticleCommand.FixtureKind, actual.Parameters["@articles"].Value);
    }

    [Fact]
    public void DecoderReturnsExactOrdinalSetIncludingEmpty()
    {
        using var reader = new DataTableReader([Admission(1), Kinds("fixture32_a", "fixture32_B")]);
        var enabled = SqlFeedSnapshot.DecodeSchema32AdmissionKinds(reader, default);
        Assert.NotNull(enabled);
        Assert.True(enabled.SetEquals(["fixture32_a", "fixture32_B"]));
        Assert.False(enabled.Contains("fixture32_b"));
        using var empty = new DataTableReader([Admission(1), Kinds()]);
        Assert.Empty(SqlFeedSnapshot.DecodeSchema32AdmissionKinds(empty, default)!);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void RefusedOrUnknownGuardDoesNotAuthorizeKinds(int flag)
    {
        using var reader = new DataTableReader(Admission(flag));
        Assert.Null(SqlFeedSnapshot.DecodeSchema32AdmissionKinds(reader, default));
        using var unexpected = new DataTableReader([Admission(flag), Kinds("unexpected")]);
        Assert.Throws<InvalidDataException>(() => SqlFeedSnapshot.DecodeSchema32AdmissionKinds(unexpected, default));
    }

    [Fact]
    public void DecoderRejectsDuplicateMissingAndUnexpectedResults()
    {
        using var duplicate = new DataTableReader([Admission(1), Kinds("fixture32_a", "fixture32_a")]);
        Assert.Throws<InvalidDataException>(() => SqlFeedSnapshot.DecodeSchema32AdmissionKinds(duplicate, default));
        using var missing = new DataTableReader(Admission(1));
        Assert.Throws<InvalidDataException>(() => SqlFeedSnapshot.DecodeSchema32AdmissionKinds(missing, default));
        using var extra = new DataTableReader([Admission(1), Kinds("fixture32_a"), Kinds()]);
        Assert.Throws<InvalidDataException>(() => SqlFeedSnapshot.DecodeSchema32AdmissionKinds(extra, default));
        using var extraFlag = new DataTableReader([Admission(1, 1), Kinds("fixture32_a")]);
        Assert.Throws<InvalidDataException>(() => SqlFeedSnapshot.DecodeSchema32AdmissionKinds(extraFlag, default));
    }

    [Fact]
    public void CancellationRejectsPacketBeforePublication()
    {
        using var reader = new DataTableReader([Admission(1), Kinds("fixture32_a")]);
        Assert.Throws<OperationCanceledException>(() =>
            SqlFeedSnapshot.DecodeSchema32AdmissionKinds(reader, new CancellationToken(canceled: true)));
    }

    private static DataTable Admission(params int[] flags)
    {
        var table = new DataTable();
        table.Columns.Add("admitted", typeof(int));
        foreach (var flag in flags) table.Rows.Add(flag);
        return table;
    }

    private static DataTable Kinds(params string[] kinds)
    {
        var table = new DataTable();
        table.Columns.Add("kind", typeof(string));
        foreach (var kind in kinds) table.Rows.Add(kind);
        return table;
    }
}
