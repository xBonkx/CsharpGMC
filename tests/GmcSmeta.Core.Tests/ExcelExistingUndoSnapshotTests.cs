using System.Text.Json;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ExcelExistingUndoSnapshotTests
{
    private static readonly string Hash = new('A', 64);
    private static readonly string PlanId = new('B', 64);

    private static ExcelExistingQuantityUndoRow Quantity(long id) =>
        new(id, 12, null, "Клапан", "шт", 2m, 3m, 500m, 400m, 100m,
            "Ручное примечание", "", 42,
            "{\"src\":\"Клапан\",\"excel_imported_qty\":\"2\"}");

    private static ExcelExistingUndoSnapshot Snapshot(long[]? added = null,
        ExcelExistingQuantityUndoRow[]? quantities = null) =>
        new(1, 123, Hash, PlanId, "before-rev", "after-rev",
            quantities ?? new[] { Quantity(1) }, added ?? Array.Empty<long>());

    [Fact]
    public void UndoProvesTheRestoredQuantityAndMetadataAfterItsJournalAndRevisionWrites()
    {
        const string relativePath = "src/GmcSmeta.Core/Db/SqlServerExcelExistingUpdate.Undo.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relativePath))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root.FullName, relativePath));
        var journal = source.IndexOf("N'excel_undo_v1',@details", StringComparison.Ordinal);
        var revision = source.IndexOf("BumpRevision(conn, tx)", StringComparison.Ordinal);
        var proof = source.IndexOf("THROW 51007,'Excel Undo values differ after DML',1", StringComparison.Ordinal);
        var read = source.IndexOf("SELECT [value] FROM dbo.meta", StringComparison.Ordinal);
        var verifyCollateral = source.IndexOf("VerifyExistingPreserved(conn, tx)", StringComparison.Ordinal);
        var commit = source.IndexOf("try { tx.Commit(); }", StringComparison.Ordinal);
        Assert.True(journal >= 0 && revision > journal && proof > revision && read > proof &&
            verifyCollateral > read && commit > verifyCollateral);
        var batch = source[revision..verifyCollateral];
        Assert.Contains("FROM #excel_undo_qty e LEFT JOIN dbo.positions p ON p.id=e.id", batch);
        Assert.Contains("WHERE p.id IS NULL OR EXISTS", batch);
        Assert.Contains("CONVERT(binary(8),p.qty),DATALENGTH(p.extra_json),CONVERT(varbinary(max),p.extra_json)", batch);
        Assert.Contains("EXCEPT", batch);
        Assert.Contains("CONVERT(binary(8),e.old_qty),DATALENGTH(e.old_extra),CONVERT(varbinary(max),e.old_extra)", batch);
        Assert.Single(batch.Split("new SqlCommand(", StringSplitOptions.None).Skip(1));
    }

    [Fact]
    public void ApplyAndUndoRequireExactOwnJournalRowsBeforeCommit()
    {
        const string relativePath="src/GmcSmeta.Core/Db/SqlServerExcelExistingUpdate";
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,relativePath+".cs"))) root=root.Parent;
        Assert.NotNull(root);
        var apply=File.ReadAllText(Path.Combine(root.FullName,relativePath+".cs"));
        var undo=File.ReadAllText(Path.Combine(root.FullName,relativePath+".Undo.cs"));
        Assert.Contains("OUTPUT 1,INSERTED.id,INSERTED.ts INTO #excel_audit",apply);
        Assert.Contains("OUTPUT 2,INSERTED.id,INSERTED.ts INTO #excel_audit",apply);
        Assert.Contains("OUTPUT 1,INSERTED.id,INSERTED.ts INTO #excel_audit",undo);
        var helper=File.ReadAllText(Path.Combine(root.FullName,relativePath+".Journal.cs"));
        Assert.Contains("l.id=own.id AND l.ts=own.ts",helper);
        Assert.Contains("l.entity_id=@contract AND l.contract_id=@contract AND l.object_id=@obj",helper);
        Assert.Contains("DATALENGTH(l.details)=DATALENGTH(wanted.details)",helper);
        Assert.Contains("CONVERT(varbinary(max),l.details)=CONVERT(varbinary(max),wanted.details)",helper);
        Assert.Contains("(1,N'excel_safe_update',@commitDetails),(2,N'excel_snapshot_v1',@details)",helper);
        Assert.Contains("(1,N'excel_undo_v1',@details)",helper);
        Assert.Contains("SqlDmlCount.Execute(evidence, terminalProof + ExcelAuditProofSql(undo: false))",apply);
        var bump=undo.IndexOf("BumpRevision(conn, tx)",StringComparison.Ordinal);
        var proof=undo.IndexOf("ExcelAuditProofSql(undo: true)",StringComparison.Ordinal);
        var commit=undo.IndexOf("try { tx.Commit(); }",StringComparison.Ordinal);
        Assert.True(bump>=0 && proof>bump && commit>proof);
    }

    [Fact]
    public void SnapshotRoundTripRetainsPriceFormulaSourceAndRevision()
    {
        var original = Snapshot();
        var parsed = ExcelExistingUndoSnapshot.Parse(JsonSerializer.Serialize(original), Hash, 123);
        Assert.True(parsed.CanUndoQuantities);
        Assert.Equal("before-rev", parsed.BeforeRevision);
        Assert.Equal("after-rev", parsed.AfterRevision);
        var change = Assert.Single(parsed.QuantityEdits);
        Assert.Equal(2m, change.BeforeQuantity);
        Assert.Equal(3m, change.AppliedQuantity);
        Assert.Equal(400m, change.PurchasePrice);
        Assert.Equal(100m, change.WorkPrice);
        Assert.Equal(42, change.SourceRow);
        Assert.Contains("excel_imported_qty", change.ExtraJson);
    }

    [Fact]
    public void ScopedEvidenceRoundTripsAndOldJournalsStayWithoutFingerprint()
    {
        var old = Snapshot();
        Assert.Null(ExcelExistingUndoSnapshot.Parse(JsonSerializer.Serialize(old), Hash, 123).AfterDocumentFingerprintV1);
        var scoped = old with { AfterDocumentFingerprintV1 = new string('C', 64) };
        var restored = ExcelExistingUndoSnapshot.Parse(JsonSerializer.Serialize(scoped), Hash, 123);
        Assert.Equal(scoped.AfterDocumentFingerprintV1, restored.AfterDocumentFingerprintV1);
        Assert.Throws<InvalidOperationException>(() =>
            (scoped with { AfterDocumentFingerprintV1 = "bad" }).Validate(Hash, 123));
        Assert.False((scoped with { AddedPositionIds = new long[] { 9 } }).CanUndoQuantities);
    }

    [Fact]
    public void AddedPositionsForbidImplicitDeleteAndPartialUndo()
    {
        var withAdd = Snapshot(added: new long[] { 99 });
        withAdd.Validate(Hash, 123);
        Assert.False(withAdd.CanUndoQuantities);
        Assert.False(Snapshot(quantities: Array.Empty<ExcelExistingQuantityUndoRow>()).CanUndoQuantities);
    }

    [Fact]
    public void DuplicateIdentityAndWrongContractOrVersionFailClosed()
    {
        Assert.Throws<InvalidOperationException>(() =>
            Snapshot(quantities: new[] { Quantity(1), Quantity(1) }).Validate(Hash, 123));
        Assert.Throws<InvalidOperationException>(() =>
            Snapshot(added: new long[] { 9, 9 }).Validate(Hash, 123));
        Assert.Throws<InvalidOperationException>(() => Snapshot().Validate(Hash, 999));
        Assert.Throws<InvalidOperationException>(() =>
            (Snapshot() with { Version = 2 }).Validate(Hash, 123));
        Assert.Throws<InvalidOperationException>(() =>
            ExcelExistingUndoSnapshot.Parse("{broken", Hash, 123));
    }

    [Theory]
    [InlineData(2_500)]
    [InlineData(10_000)]
    public void SyntheticLargeQuantitySnapshotRetainsEveryRow(int count)
    {
        var originals = Enumerable.Range(1, count).Select(id => Quantity(id)).ToArray();
        var snapshot = Snapshot(quantities: originals);
        var restored = ExcelExistingUndoSnapshot.Parse(JsonSerializer.Serialize(snapshot), Hash, 123);
        Assert.True(restored.CanUndoQuantities);
        Assert.Equal(count, restored.QuantityEdits.Count);
        Assert.Equal(1, restored.QuantityEdits[0].Id);
        Assert.Equal(count, restored.QuantityEdits[^1].Id);
    }

    [Theory]
    [InlineData("Server=localhost;Database=master;Integrated Security=true")]
    [InlineData("Server=localhost;Database=Production;Integrated Security=true")]
    public void UndoReadbackAndMutationRefuseNonPilotBeforeConnecting(string connectionString)
    {
        Assert.Throws<InvalidOperationException>(() =>
            SqlServerExcelExistingUpdate.ReadUndoSnapshot(connectionString, 123, Hash));
        Assert.Throws<InvalidOperationException>(() =>
            SqlServerExcelExistingUpdate.WasUndone(connectionString, 123, Hash));
        Assert.Throws<InvalidOperationException>(() =>
            SqlServerExcelExistingUpdate.UndoQuantities(connectionString, 123, Hash, "after-rev"));
    }

    [Fact]
    public void NewJournalKeepsBeforeAndAppliedIdentityForUndo()
    {
        var old = new ExcelExistingQuantityUndoRow(1, 2, null, "Ручная марка", "шт",
            2, 2, 100, 50, null, "", "", 10, "{\"src\":\"Клапан\"}");
        var row = old with { AppliedExtraJson = ExcelSourceIdentity.Applied(old.ExtraJson, "Новая марка", 2) };
        var roundTrip = System.Text.Json.JsonSerializer.Deserialize<ExcelExistingQuantityUndoRow>(
            System.Text.Json.JsonSerializer.Serialize(row));
        Assert.Equal(row, roundTrip);
        Assert.Equal("Клапан", ExcelSourceIdentity.MatchName(roundTrip!.ExtraJson, ""));
        Assert.Equal("Новая марка", ExcelSourceIdentity.MatchName(roundTrip.AppliedExtraJson, ""));
        Assert.Null(System.Text.Json.JsonSerializer.Deserialize<ExcelExistingQuantityUndoRow>(
            System.Text.Json.JsonSerializer.Serialize(old))!.AppliedExtraJson);
    }
}
