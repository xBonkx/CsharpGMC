using System.Data;
using System.Runtime.CompilerServices;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlStageDeleteTerminalTests
{
    [Fact]
    public void DeleteConfirmsOwnTrashAndGlobalStageAbsenceAfterParentRefreshBeforeReceipt()
    {
        var source = File.ReadAllText(Source());
        var apply = source.IndexOf("public SqlWriteReceipt Apply(", StringComparison.Ordinal);
        var delete = source.IndexOf("SqlServerStages.DeleteStageCore(", apply, StringComparison.Ordinal);
        var parent = source.IndexOf("RequireCanonicalParentMoney(", delete, StringComparison.Ordinal);
        var proof = source.IndexOf("ReadDeletionProof(conn, tx, default, expectedTrashId: trash)", parent, StringComparison.Ordinal);
        var receipt = source.IndexOf("return new(intent,", parent, StringComparison.Ordinal);
        Assert.True(proof > parent && receipt > proof, "The receipt must follow the physical stage and durable trash proof.");
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.contracts removed WHERE removed.id=@stage)", source[..apply]);
        Assert.Contains("ReadDeletionProof(conn, tx, token)", source[..apply]);
    }

    [Theory]
    [InlineData("exact")]
    [InlineData("wrong-returned-id")]
    [InlineData("wrong-joined-id")]
    [InlineData("different-payload")]
    [InlineData("duplicate")]
    [InlineData("extra-result")]
    [InlineData("no-stage-proof")]
    public void DeleteProofRejectsChangedOrUnboundDurableEvidence(string fault)
    {
        const string marker = " | S1:abc:trash:";
        const string payload = "{\"positions\":[]}";
        using var source = new StringReader(payload);
        var proof = new SqlServerTrash.StageDeletionProof(SqlServerTrash.DigestPayload(source), 0, 0);
        using var result = new DataTable();
        result.Columns.Add("details", typeof(string));
        result.Columns.Add("id", typeof(long));
        result.Columns.Add("kind", typeof(string));
        result.Columns.Add("rows", typeof(long));
        result.Columns.Add("data", typeof(string));
        var details = "Stage" + marker + "21";
        if (fault != "no-stage-proof")
            result.Rows.Add(details, fault == "wrong-joined-id" ? 22L : 21L, "contract", 0L,
                fault == "different-payload" ? payload + " " : payload);
        if (fault == "duplicate") result.Rows.Add(details, 21L, "contract", 0L, payload);
        using var extra = new DataTable();
        extra.Columns.Add("extra", typeof(int));
        using var reader = fault == "extra-result" ? new DataTableReader([result, extra]) : result.CreateDataReader();
        var expectedId = fault == "wrong-returned-id" ? 22L : 21L;
        if (fault == "exact")
            Assert.Equal(proof.Digest, SqlStageDeleteCommand.ReadDeletionProofRow(reader, marker, expectedId, proof));
        else
            Assert.Throws<SqlWriteDependencyException>(() => SqlStageDeleteCommand.ReadDeletionProofRow(reader, marker, expectedId, proof));
    }

    private static string Source([CallerFilePath] string test = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(test)!, "../../src/GmcSmeta.Core/Db/SqlStageDeleteCommand.cs"));
}
