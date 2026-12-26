using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateSqlMutationScopeTests
{
    [Theory]
    [InlineData("qty")]
    [InlineData("basis")]
    [InlineData("area_manual")]
    public void InvalidContractIdCannotReachSql(string field)
    {
        var result = SqlServerDatabase.SaveCell("invalid", 1, field, "1", "rev", 0);
        Assert.False(result.Saved);
        Assert.Equal("rev", result.Revision);
    }

    [Fact]
    public void OrdinaryCellWriterRejectsNonPilotBeforeOpeningConnection()
    {
        Assert.Throws<InvalidOperationException>(() => SqlServerDatabase.SaveCell(
            "Server=localhost;Database=GmcSmetaProd;Integrated Security=True", 1, "qty", "1", "rev", 2));
    }

    [Theory]
    [InlineData("SqlServerDatabase.cs")]
    [InlineData("SqlServerDatabase.SpecialColumns.cs")]
    public void BothWritersKeepContractAndActiveObjectScope(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", file)))
            root = root.Parent;
        Assert.NotNull(root);
        var code = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", file));
        Assert.Contains("expectedContractId.HasValue && contractId != expectedContractId.Value", code);
        Assert.Contains("ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0", code);
    }

    [Theory]
    [InlineData("SqlServerEditorOps.cs")]
    [InlineData("SqlServerCostOperations.cs")]
    [InlineData("SqlServerCostOperations.Batch.cs")]
    public void BatchMutationChecksActiveDocumentInTransaction(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", file)))
            root = root.Parent;
        Assert.NotNull(root);
        var dir = Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db");
        Assert.Contains("EstimateMutationScope.RequireDocument(conn, tx, contractId", File.ReadAllText(Path.Combine(dir, file)));
        var guard = File.ReadAllText(Path.Combine(dir, "EstimateMutationScope.cs"));
        Assert.Contains("WITH (UPDLOCK,HOLDLOCK)", guard);
        Assert.Contains("ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0", guard);
        Assert.Contains("!allowLocked && Convert.ToBoolean(locked)", guard);
        Assert.Contains("id=@id AND contract_id=@contract", guard);
    }

    [Fact]
    public void ScopedTotalsArticlesCheckActiveOwnerInWriteTransactionBeforeDml()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlTotalsArticleCommand.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var code = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlTotalsArticleCommand.cs"));
        Assert.Contains("c.id=@id AND pm.id=1 AND pm.protocol_version=2", code);
        Assert.Contains("c.stage_of IS NULL AND c.base_contract_id IS NULL AND ISNULL(c.stage_rest,0)=0", code);
        Assert.Contains("AND o.archived=0", code);
        Assert.Contains("gmc_kp_archived:", code);
        Assert.Contains("!ReferenceEquals(tx.Connection, conn)", code);
        var apply = code.IndexOf("private SqlWriteReceipt ApplyCore", StringComparison.Ordinal);
        Assert.True(apply >= 0);
        var body = code[apply..];
        var read = body.IndexOf("SqlTotalsArticleOriginal.Read(conn, tx, original.ContractId", StringComparison.Ordinal);
        var identity = body.IndexOf("!original.SameIdentity(current)", StringComparison.Ordinal);
        var editable = body.IndexOf("current.RequireEditable(", StringComparison.Ordinal);
        var conflict = body.IndexOf("if (conflict is not null) throw new SqlWriteConflictException", StringComparison.Ordinal);
        var update = body.IndexOf("UPDATE dbo.contracts SET", StringComparison.Ordinal);
        Assert.True(read >= 0 && identity > read && editable > identity && conflict > editable && update > conflict);
        Assert.Contains("!MatchesRepeatOwner(current.Locked,current.SmrMode)", body[editable..conflict]);
        Assert.Contains("!original.Locked.Equals(current.Locked)", body[editable..conflict]);
    }

    [Fact]
    public void SharedArchiveMarkerIsCheckedInsideExistingLockedRead()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db")))
            root = root.Parent;
        Assert.NotNull(root);
        string Read(string name) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", name));
        var archive = Read("SqlServerWorkspace.KpArchive.cs");
        Assert.Contains("km.[value] IS NOT NULL", archive);
        Assert.Contains("km WITH (HOLDLOCK)", archive);
        foreach (var name in new[] { "EstimateMutationScope.cs", "SqlServerDatabase.cs",
            "SqlServerDatabase.SpecialColumns.cs", "SqlServerCostSummary.cs" })
            Assert.Contains("SqlServerWorkspace.KpArchiveExistsForContractSql", Read(name));
        // The first-row insertion keeps its own HOLDLOCK marker read, but it must
        // stay inside the same transaction after the document baseline is fixed.
        var database = Read("SqlServerDatabase.cs");
        var addPosition = database.IndexOf("private static InsertPositionResult AddPositionCore", StringComparison.Ordinal);
        var baseline = database.IndexOf("RequireDocumentBaseline(conn, tx", addPosition, StringComparison.Ordinal);
        var apply = database.IndexOf("ApplyAddPosition(conn, tx, contractId", baseline, StringComparison.Ordinal);
        Assert.True(addPosition >= 0 && baseline > addPosition && apply > baseline);
        var insert = Read("SqlServerPositions.Insert.cs");
        var kernel = insert.IndexOf("ApplyAddPosition(", StringComparison.Ordinal);
        var archiveCheck = insert.IndexOf("SqlServerWorkspace.IsKpArchived(conn, tx, contractId)", kernel, StringComparison.Ordinal);
        var activeDocument = insert.IndexOf("ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0", archiveCheck, StringComparison.Ordinal);
        Assert.True(kernel >= 0 && archiveCheck > kernel && activeDocument > archiveCheck);
    }

}
