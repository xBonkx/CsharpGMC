namespace GmcSmeta.Core.Tests;

public sealed class IndependentMovementResidualBasisSourceTests
{
    [Fact]
    public void IndependentAddPreservesSelectedNativeResidualBasisAfterAllAuditWrites()
    {
        const string relativePath = "src/GmcSmeta.Core/Db/SqlServerProcurement.Movements.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relativePath))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relativePath));
        var apply = source.IndexOf("private static string? ApplyIndependentMovementBatch(", StringComparison.Ordinal);
        var linked = source.IndexOf("public static (long ShipmentId, SqlServerDatabase.SaveResult Receipt) IssueViaListBatch(",
            StringComparison.Ordinal);
        Assert.True(apply >= 0 && linked > apply);
        var independent = source[apply..linked];
        var staging = independent.IndexOf("@parent,@stage_src,@out_of_kp,@position_qty_bytes", StringComparison.Ordinal);
        var audit = independent.IndexOf("pending.Add(log);", StringComparison.Ordinal);
        var after = independent.IndexOf("SELECT p.parent_id,p.stage_src,CONVERT(bigint,p.out_of_kp),CONVERT(binary(8),p.qty)",
            StringComparison.Ordinal);
        Assert.True(staging >= 0 && audit > staging && after > audit);
        Assert.Contains("SELECT e.parent_id,e.stage_src,e.out_of_kp,e.position_qty_bytes", independent);
        Assert.Contains("requireIssueHierarchy ? null : ReadIndependentMovementBasis(reader, 5)", independent);
        Assert.Contains(",p.parent_id,p.stage_src,CONVERT(bigint,p.out_of_kp),CONVERT(binary(8),p.qty) ", independent);
        Assert.Contains("THROW 51007,'Independent movement batch readback mismatch'", independent);
        Assert.Contains("ReadMovementTargets(conn, tx, contractId, rows, requireIssueHierarchy: true)", source[linked..]);
        Assert.DoesNotContain("BeginTransaction", independent[..independent.IndexOf("Edit an independent movement", StringComparison.Ordinal)]);
    }
    [Theory]
    [InlineData("exact", true)]
    [InlineData("unexpected-addition", false)]
    [InlineData("replaced-old-id", false)]
    [InlineData("changed-old-bytes", false)]
    [InlineData("removed-old-row", false)]
    [InlineData("missing-created-id", false)]
    [InlineData("duplicated-created-id", false)]
    public void ExistingSnapshotConfirmsExactlyTheStagedIndependentAppends(string variant, bool expected)
    {
        static Dictionary<string, object?> Row(long id, string? note = null) =>
            new() { ["id"] = id, ["position_id"] = 17L, ["qty"] = 1d, ["note"] = note };
        Dictionary<string, object?>[] before = [Row(1), Row(3, "Склад")];
        Dictionary<string, object?>[] after = variant switch
        {
            "unexpected-addition" => [Row(1), Row(3, "Склад"), Row(8), Row(9)],
            "replaced-old-id" => [Row(1), Row(4, "Склад"), Row(8)],
            "changed-old-bytes" => [Row(1, ""), Row(3, "Склад "), Row(8)],
            "removed-old-row" => [Row(1), Row(8)],
            "missing-created-id" => [Row(1), Row(3, "Склад"), Row(9)],
            _ => [Row(1), Row(3, "Склад"), Row(8)]
        };
        long[] staged = variant == "duplicated-created-id" ? [8, 8] : [8];
        Assert.Equal(expected, GmcSmeta.Core.Db.SqlServerProcurement.MatchesIndependentMovementAppend(before, after, staged));
    }

    [Fact]
    public void IndependentEditKeepsPositionBasisThroughItsExistingExactAfterImage()
    {
        const string relativePath = "src/GmcSmeta.Core/Db/SqlServerProcurement.Movements.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relativePath))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relativePath));
        var edit = source[source.IndexOf("public static SqlServerDatabase.SaveResult EditMovement(", StringComparison.Ordinal)..
            source.IndexOf("/// Multi-line issue", StringComparison.Ordinal)];
        var commit = edit.IndexOf("tx.Commit()", StringComparison.Ordinal);
        var receipt = edit.IndexOf("DocumentWriteReceipt(", StringComparison.Ordinal);
        var verify = edit.IndexOf("VerifyIndependentMovementEdit(conn, tx,", StringComparison.Ordinal);
        var audit = edit.IndexOf("SqlDmlCount.Execute(log)", StringComparison.Ordinal);
        var expected = edit.IndexOf("expected = before with", StringComparison.Ordinal);
        var reread = edit.IndexOf("var actual = ReadMovementMutationOriginal(", StringComparison.Ordinal);
        var compare = edit.IndexOf("actual != expected", StringComparison.Ordinal);
        Assert.True(receipt >= 0 && verify > receipt && commit > verify);
        Assert.True(audit >= 0 && expected > audit && reread > expected && compare > reread);
        Assert.Contains("p.parent_id,p.stage_src,CONVERT(bigint,p.out_of_kp),CONVERT(binary(8),p.qty)", edit);
        Assert.Contains("ReadIndependentMovementBasis(reader, 13)", edit);
        Assert.Contains("basis.QuantityBytes is { } bytes ? BitConverter.ToInt64(bytes) : null", edit);
    }
}
