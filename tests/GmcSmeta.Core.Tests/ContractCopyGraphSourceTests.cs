using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ContractCopyGraphSourceTests
{
    private static string Read(string name)
    {
        const string relative = "src/GmcSmeta.Core/Db";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, relative, name));
    }

    [Fact]
    public void WholeContractGraphIsProvedAfterRevisionBeforeCommit()
    {
        var code = Read("SqlServerWorkspace.cs").Split("public static long CopyContract(")[1];
        var begin = code.IndexOf("BeginCrossDocumentMap(conn, tx)", StringComparison.Ordinal);
        var copy = code.IndexOf("CopyStructure(conn, tx, sourceId, id)", StringComparison.Ordinal);
        var revision = code.IndexOf("BumpRevision(conn, tx)", StringComparison.Ordinal);
        var proof = code.IndexOf("VerifyContractMap(conn, tx, sourceId, id, withPositions)", StringComparison.Ordinal);
        var commit = code.IndexOf("tx.Commit()", StringComparison.Ordinal);
        Assert.True(begin >= 0 && begin < copy && copy < revision && revision < proof && proof < commit);
        Assert.Contains("INSERT #cross_copy_sections", code);
        Assert.Contains("inserted.parent_id INTO @made", code);
    }

    [Fact]
    public void CopyBindsOriginalNativeDiscountBeforeAuditAndBothDiscountsAfterRevision()
    {
        var writer = Read("SqlServerWorkspace.cs").Split("public static long CopyContract(")[1];
        var capture = writer.IndexOf("ReadSourceContract(conn, tx, sourceId, SqlSchemaCompatibility.HasPreviewColumns(conn))", StringComparison.Ordinal);
        var audit = writer.IndexOf("Log(conn, tx", StringComparison.Ordinal);
        var dml = writer.IndexOf("UPDATE dst SET discount_percent=src.discount_percent", StringComparison.Ordinal);
        var bump = writer.IndexOf("BumpRevision(conn, tx)", StringComparison.Ordinal);
        var proof = writer.IndexOf("VerifyCopiedTarget(id, order, agreementId)", StringComparison.Ordinal);
        var commit = writer.IndexOf("tx.Commit()", StringComparison.Ordinal);
        Assert.True(capture >= 0 && capture < audit && audit < dml && dml < bump && bump < proof && proof < commit);
        Assert.Contains("captureDiscount ?", writer);
        Assert.Contains("src.DiscountPercent is null ?", writer);
        Assert.Contains("s.discount_percent,d.discount_percent", writer);
        Assert.Contains("MatchesCopiedContractDiscount(actual, 22, discount)", writer);
    }

    [Fact]
    public void CopyDiscountProofDistinguishesSqlNullZeroAndBitExactDriftOnEitherSide()
    {
        const double original = 7.375d;
        Assert.True(Matches(original, original, original));
        Assert.True(Matches(null, null, null));
        Assert.False(Matches(null, null, 0d));
        Assert.False(Matches(0d, null, 0d));
        Assert.False(Matches(original, original, double.BitIncrement(original)));
        Assert.False(Matches(original, double.BitIncrement(original), original));
        Assert.False(Matches(original, 10d, 10d));

        static bool Matches(double? expected, double? source, double? target)
        {
            using var table = new DataTable();
            table.Columns.Add("source", typeof(double));
            table.Columns.Add("target", typeof(double));
            table.Rows.Add((object?)source ?? DBNull.Value, (object?)target ?? DBNull.Value);
            using var reader = table.CreateDataReader();
            Assert.True(reader.Read());
            return SqlServerWorkspace.MatchesCopiedContractDiscount(reader, 0, SqlWriteValue.From(expected));
        }
    }

    [Fact]
    public void WholeContractGraphChecksPhysicalOwnershipEdgesAndBothMembershipDirections()
    {
        var code = Read("SqlPositionCopy.cs");
        Assert.Contains("cross is not null || wholeContract", code);
        var proof = code.Split("internal static void VerifyContractMap(")[1]
            .Split("private static void CopyCore(")[0];
        Assert.Contains("SELECT @source,@target,k.src_parent,k.dst_parent", proof);
        Assert.Contains("d.contract_id=@target AND k.dst IS NULL", proof);
        Assert.Contains("s.contract_id=@source AND k.src IS NULL", proof);
        Assert.Contains("LEFT JOIN #cross_copy_positions p ON p.src=k.src_parent AND p.dst=k.dst_parent", proof);
        Assert.Contains("SELECT k.src_system,k.dst_system,k.src_parent,k.dst_parent", proof);
        Assert.Contains("k.catalog_item_id,k.catalog_item_id,k.source_row,k.source_row", proof);
        Assert.Contains("s.catalog_item_id,d.catalog_item_id,s.source_row,d.source_row", proof);
        Assert.Contains("WHERE p.dst IS NULL", proof);
        Assert.Contains("WHERE p.src IS NULL", proof);
        Assert.Contains("IF @withPositions=0", proof);
    }
}
