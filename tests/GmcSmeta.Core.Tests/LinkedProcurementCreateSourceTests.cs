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
        Assert.Contains("or SqlServerProcurement.OwnedLinkedNoteCreate or SqlServerProcurement.OwnedFirstReceipt) return false",
            Source("GmcSmeta.App", "ProcurementPane.Incremental.cs"));
    }

    [Fact]
    public void ExtraNoteReusesTheExactAbsentLinkPathAndNotLegacyStructuralUndo()
    {
        var source = Source("GmcSmeta.Core", "Db/SqlLinkedProcurementCreate.cs");
        Assert.Contains("p.out_of_kp=1 AND p.catalog_item_id IS NULL", source);
        Assert.Contains("MatchesLinkedNoteNativeExtra(reader, 7, row.OutOfKp)", source);
        Assert.Contains("MatchesLinkedNoteNativeExtra(reader, 6, Original.Row.OutOfKp)", source);
        Assert.Contains("r.OutOfKp == command.Original.Row.OutOfKp && r.ProcurementId == generated", source);
        foreach (var guard in new[] { "c.stage_of IS NULL", "q.parent_id=p.id OR q.stage_src=p.id",
            "dbo.act_lines WHERE position_id=p.id", "dbo.procurement pr WHERE pr.position_id=p.id",
            "WHERE position_id=@position" })
            Assert.Contains(guard, source);

        var legacyQueue = Source("GmcSmeta.App", "ProcurementPane.CellQueue.cs");
        var legacyWrite = Source("GmcSmeta.Core", "Db/SqlServerProcurement.InlinePreview.cs");
        Assert.Contains("SqlServerProcurement.SaveInlineChange(", legacyQueue);
        Assert.Contains("return SetProc(connection, contract, new[] { edit.PositionId }", legacyWrite);
        Assert.Contains("UndoCellPatch.TryCreate(after, before) is null", legacyWrite);
        var scopedQueue = Source("GmcSmeta.App", "ProcurementPane.ScopedCells.cs");
        var inverseStart = scopedQueue.IndexOf("private static bool HasScopedBuyInverse", StringComparison.Ordinal);
        Assert.True(inverseStart >= 0);
        var inverseEnd = scopedQueue.IndexOf(';', inverseStart);
        Assert.DoesNotContain("OwnedLinkedNoteCreate", scopedQueue[inverseStart..inverseEnd]);
    }

    [Fact]
    public void GeneratedIdentityIsProvedAfterAuditAndReadFromProtectedJournal()
    {
        var source = Source("GmcSmeta.Core", "Db/SqlLinkedProcurementCreate.cs");
        var audit = source.IndexOf("INSERT dbo.change_log", StringComparison.Ordinal);
        var artifact = source.IndexOf("GeneratedIdentity = protectedId", audit, StringComparison.Ordinal);
        var journal = source.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)", StringComparison.Ordinal);
        var native = source.IndexOf("ReadNative(conn, tx, generated, default, protectedId)", StringComparison.Ordinal);
        Assert.True(audit >= 0 && artifact > audit && journal > artifact && native > journal);
        Assert.Contains("SqlWriteGeneratedIds.ReadPayloadSql", source);
        Assert.Contains("SqlWriteGeneratedIds.BindPayloadRead(cmd, Intent, expectedPayload.Length)", source);
        Assert.Contains("expectedPayload.AsSpan().SequenceEqual(stored)", source);
        Assert.Contains("linkedNote.ApplyAndRecord(conn, tx, intent)",
            Source("GmcSmeta.Core", "Db/SqlWriteExecutor.cs"));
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
