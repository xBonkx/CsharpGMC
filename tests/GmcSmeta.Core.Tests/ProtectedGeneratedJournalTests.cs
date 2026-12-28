using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ProtectedGeneratedJournalTests
{
    [Fact]
    public void SinglePayloadReadAcceptsExactRequestAndCancelsBeforeSql()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        var identity = new SqlWriteGeneratedIds.RequestIdentity(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new string('A', 64));
        Assert.Throws<OperationCanceledException>(() =>
            SqlWriteGeneratedIds.ReadPayload(null!, null!, identity, SqlWriteGeneratedIds.PayloadBytes(1), stop.Token));
        Assert.Throws<OperationCanceledException>(() =>
            SqlWriteGeneratedIds.ReadRequiredPayload(null!, null!, identity, SqlWriteGeneratedIds.PayloadBytes(1)+40, stop.Token));
    }

    [Fact]
    public void FirstReceiptAndAreaUndoUseSharedReaderWithoutLegacyFallback()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var db = Path.Combine(root.FullName, "src/GmcSmeta.Core/Db");
        var firstReceipt = File.ReadAllText(Path.Combine(db, "SqlServerProcurement.FirstReceiptWrite.cs"));
        var areaUndo = File.ReadAllText(Path.Combine(db, "SqlAreaBySystemCommand.cs"));
        // First receipt admission requires the native generated slot. Its
        // forward/Undo/readback may use the static required reader, never EXEC.
        Assert.Contains("SqlWriteGeneratedIds.StandardGeneratedIdentitySlotPredicate", firstReceipt);
        Assert.Contains("SqlWriteGeneratedIds.ReadRequiredPayload(conn,tx,source,ProofBytes,ct)", firstReceipt);
        Assert.DoesNotContain("SqlWriteGeneratedIds.ReadPayload(conn,tx,source", firstReceipt);
        Assert.Contains("ReadProtected(conn,tx,prior.Request,default)!=prior.Proof", firstReceipt);
        Assert.Contains("ReadProtected(conn,tx,new(intent),default)!=proof", firstReceipt);
        Assert.Contains("ReadProtected(conn,tx,new(Intent),ct)", firstReceipt);
        Assert.Contains("SqlWriteGeneratedIds.ReadPayload(conn, tx, inverse.Source, length, token)", areaUndo);
        Assert.DoesNotContain("SqlWriteGeneratedIds.ReadPayloadSql", firstReceipt);
        Assert.DoesNotContain("SqlWriteGeneratedIds.ReadPayloadSql", areaUndo);
    }
}
