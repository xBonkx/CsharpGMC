using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class LinkedProcurementCreateSourceTests
{
    private static string Source(string project, string path)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "src", project, path);
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
        }
        throw new FileNotFoundException(path);
    }

    [Fact]
    public void FirstNoteUsesDisplayEvidenceAndExistingQueue()
    {
        var grid = Source("GmcSmeta.App", "ProcurementPane.xaml.cs");
        var queue = Source("GmcSmeta.App", "ProcurementPane.ScopedCells.cs");
        Assert.Contains("TryGetLinkedNoteOriginal(row, field", grid);
        Assert.Contains("ReferenceEquals(linked, currentLink)", grid);
        Assert.Contains("TrySubmitLinkedNote(linked, rawInput)", grid);
        Assert.Contains("SubmitScopedBuyPrepared(SqlWriteExecutor.Prepare(command.Intent, command), basis)", queue);
        Assert.Contains("or SqlServerProcurement.OwnedLinkedNoteCreate) return false",
            Source("GmcSmeta.App", "ProcurementPane.Incremental.cs"));
    }

    [Fact]
    public void GeneratedIdentityIsProvedAfterAuditAndReadFromProtectedJournal()
    {
        var source = Source("GmcSmeta.Core", "Db/SqlLinkedProcurementCreate.cs");
        var audit = source.IndexOf("INSERT dbo.change_log", StringComparison.Ordinal);
        var native = source.IndexOf("RequirePostimage(conn, tx, generated", audit, StringComparison.Ordinal);
        var artifact = source.IndexOf("GeneratedIdentity = SqlWriteGeneratedIds.Encode", native, StringComparison.Ordinal);
        Assert.True(audit >= 0 && native > audit && artifact > native);
        Assert.Contains("SqlWriteGeneratedIds.Read(conn, tx, command.Intent, 1, ct)", source);
        Assert.Contains("SqlWriteGeneratedIds.Decode(payload, Intent, FixtureNonce, 1)", source);
        Assert.Contains("command.RequirePostimage(conn, tx, generated, ct)", source);
        Assert.Contains("journal_table_object_id=@journal AND journal_tracking_begin_version=@tracking", source);
        Assert.Contains("UPDLOCK,HOLDLOCK,FORCESEEK", source);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.shipment_lines WHERE position_id=p.id)", source);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.movements WHERE position_id=p.id)", source);
        Assert.DoesNotContain("SetProc(", source);
        Assert.DoesNotContain("tx.Commit(", source);
    }
}
