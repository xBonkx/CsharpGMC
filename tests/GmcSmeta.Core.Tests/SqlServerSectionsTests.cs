using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

/// <summary>
/// Pre-connection validation for SQL Server section writes (no database touched).
/// SQL Server transaction and concurrency tests require an isolated test instance on Windows.
/// </summary>
public sealed class SqlServerSectionsTests
{
    [Theory]
    [InlineData("", false, null, "пустым")]
    [InlineData("    ", true, 2L, "пустым")]
    [InlineData("П1", true, null, "выбери")]
    public void AddSection_RejectsInvalidInputWithoutConnecting(
        string name, bool subsection, long? anchor, string expected)
    {
        var result = SqlServerDatabase.AddSection("not-a-connection-string", 1,
            name, subsection, anchor, "rev");
        Assert.False(result.Saved);
        Assert.Contains(expected, result.Error!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("rev", result.Revision);
    }

    [Fact]
    public void AddSection_RejectsLongNameBeforeNetwork()
    {
        var result = SqlServerDatabase.AddSection("not-a-connection-string", 1,
            new string('П', 256), false, null, "rev");
        Assert.False(result.Saved);
        Assert.Contains("255", result.Error!);
    }

    [Theory]
    [InlineData(0L, 1L, "П1")]
    [InlineData(1L, 0L, "П1")]
    [InlineData(1L, 1L, "   ")]
    public void RenameSection_RejectsInvalidInputWithoutConnecting(long contractId, long systemId, string name)
    {
        var result = SqlServerDatabase.RenameSection("not-a-connection-string", contractId,
            systemId, name, "rev");
        Assert.False(result.Saved);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public void SectionWritersUseOriginalDocumentAndOwnTransactionReceipt()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var sql = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerSections.cs"))
            .Replace("\r\n", "\n");
        Assert.Equal(2, sql.Split("RequireDocumentBaseline(conn, tx, (int)contractId, expectedRevision, currentRev, documentBaseline)").Length - 1);
        Assert.Equal(2, sql.Split("SqlServerWorkspace.KpArchiveExistsForContractSql").Length - 1);
        Assert.Equal(2, sql.Split("var receipt = DocumentWriteReceipt(conn, tx, (int)contractId, expectedRevision, currentRev, newRev, before);\n        tx.Commit();").Length - 1);
        var ui = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.Sections.cs"));
        Assert.Contains("name, subsection, anchorId, revision, baseline", ui);
        Assert.Contains("systemId, name, revision, baseline", ui);
        Assert.Contains("if (result.WriteReceipt is { } receipt) AcceptMoveReceipt(receipt);", ui);
        Assert.Contains("AcceptMoveReceipt(result);", ui);
    }

    [Fact]
    public void SectionDeletionAndFirstInsertUsePinnedScopeAndReceipts()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var db = Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db");
        foreach (var name in new[] { "SqlServerSectionActions.cs", "SqlServerPositions.cs", "SqlServerDatabase.cs" })
        {
            var source = File.ReadAllText(Path.Combine(db, name));
            Assert.Contains("RequireDocumentBaseline(conn, tx, (int)contractId, expectedRevision", source);
            Assert.Contains("IsKpArchived(conn, tx, contractId)", source);
            Assert.Contains("var receipt = DocumentWriteReceipt(conn, tx, (int)contractId, expectedRevision", source);
        }
        var ui = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.Sections.cs"));
        Assert.Contains("_sqlConnectionString, _contractId, revision, baseline));", ui);
        Assert.Contains("sectionId, revision, baseline)", ui);
        Assert.Contains("if (sqlAttempted && !receiptReceived) MainWindow.Undo?.Forget(_contractId);", ui);
    }

    [Fact]
    public void RenameSection_RejectsLongNameBeforeNetwork()
    {
        var result = SqlServerDatabase.RenameSection("not-a-connection-string", 1,
            1, new string('П', 256), "rev");
        Assert.False(result.Saved);
        Assert.Contains("255", result.Error!);
    }
}
