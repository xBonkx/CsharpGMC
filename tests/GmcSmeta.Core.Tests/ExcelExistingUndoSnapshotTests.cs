using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;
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

    private static UndoSnapshot RawQuantityBaseline(double qty, string? extra, long systemId = 12,
        long objectId = 7, bool sqlOrigin = true)
    {
        Dictionary<string, List<Dictionary<string, object?>>> tables = new()
        {
            ["contract"] = [new() { ["id"] = 123, ["object_id"] = objectId, ["kind"] = "kp" }],
            ["positions"] = [new() { ["id"] = 1L, ["system_id"] = systemId, ["parent_id"] = null,
                ["qty"] = qty, ["extra_json"] = extra }]
        };
        return new UndoSnapshot(123, tables, sqlReadback: sqlOrigin);
    }

    private static ExcelExistingQuantityUndoRow[] PinOriginalQuantity(ExcelExistingQuantityUndoRow[] rows,
        UndoSnapshot snapshot, UndoSnapshot? current = null) =>
        SqlServerExcelExistingUpdate.PreserveOrdinaryNativeQuantities(rows, snapshot, current ?? snapshot,
            123, 7, CancellationToken.None);

    [Theory]
    [InlineData(1.0000000000000002)]
    [InlineData(12345.678901234567)]
    public void OrdinaryNativeQuantityCanRoundTripInTheUnchangedV1UndoShape(double native)
    {
        var row = Quantity(1) with { BeforeQuantity = Convert.ToDecimal(native) };
        var originalBits = BitConverter.DoubleToInt64Bits(native);
        Assert.NotEqual(originalBits, BitConverter.DoubleToInt64Bits((double)row.BeforeQuantity));
        var old = new[] { row };
        var proposed = PinOriginalQuantity(old, RawQuantityBaseline(native, row.ExtraJson),
            RawQuantityBaseline(native, row.ExtraJson));
        Assert.NotSame(old, proposed);
        Assert.Equal(row, Assert.Single(proposed) with { BeforeQuantity = row.BeforeQuantity });
        Assert.Equal(row.BeforeQuantity, old[0].BeforeQuantity);
        var json = System.Text.Json.JsonSerializer.Serialize(Snapshot(quantities: proposed));
        var readByV1 = ExcelExistingUndoSnapshot.Parse(json, Hash, 123);
        Assert.Equal(1, readByV1.Version);
        Assert.Equal(originalBits, BitConverter.DoubleToInt64Bits((double)Assert.Single(readByV1.QuantityEdits).BeforeQuantity));
        Assert.Equal(row.ExtraJson, readByV1.QuantityEdits[0].ExtraJson);
    }

    [Fact]
    public void OrdinaryNativeQuantityLeavesUnknownAndUnrepresentableOriginalsOnLegacyPath()
    {
        var native = Math.BitIncrement(1d);
        var row = Quantity(1) with { BeforeQuantity = 1m };
        var rows = new[] { row };
        Assert.Same(rows, PinOriginalQuantity(rows, RawQuantityBaseline(native, null)));
        Assert.Same(rows, PinOriginalQuantity(rows, RawQuantityBaseline(native, row.ExtraJson + " ")));
        Assert.Same(rows, PinOriginalQuantity(rows, RawQuantityBaseline(native, row.ExtraJson, systemId: 99)));
        Assert.Same(rows, PinOriginalQuantity(rows, RawQuantityBaseline(native, row.ExtraJson, objectId: 99)));
        Assert.Same(rows, PinOriginalQuantity(rows, RawQuantityBaseline(native, row.ExtraJson, sqlOrigin: false)));
        // A peer value with the same displayed quantity is not the selected native original.
        Assert.Same(rows, PinOriginalQuantity(rows, RawQuantityBaseline(native, row.ExtraJson),
            RawQuantityBaseline(Math.BitIncrement(native), row.ExtraJson)));

        var zero = new[] { row with { BeforeQuantity = 0m } };
        var negativeZero = BitConverter.Int64BitsToDouble(long.MinValue);
        Assert.NotEqual(BitConverter.DoubleToInt64Bits(0d), BitConverter.DoubleToInt64Bits(negativeZero));
        Assert.Same(zero, PinOriginalQuantity(zero, RawQuantityBaseline(negativeZero, row.ExtraJson)));
        Assert.Same(zero, PinOriginalQuantity(zero, RawQuantityBaseline(1e-40, row.ExtraJson)));
    }

    [Fact]
    public void OrdinaryApplyBindsExactQuantityAfterCurrentBaselineAndBeforeV1Staging()
    {
        const string relativePath = "src/GmcSmeta.Core/Db/SqlServerExcelExistingUpdate.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relativePath))) root = root.Parent;
        Assert.NotNull(root);
        var sql = File.ReadAllText(Path.Combine(root.FullName, relativePath));
        var guard = sql.IndexOf("var confirmedBaseline = SqlServerDatabase.RequireDocumentBaseline(conn, tx", StringComparison.Ordinal);
        var bind = sql.IndexOf("quantitySnapshot = PreserveOrdinaryNativeQuantities(quantitySnapshot", StringComparison.Ordinal);
        var stage = sql.IndexOf("ApplyMatchedRowsInTransaction(conn, tx, plan.ContractId, objectId,", StringComparison.Ordinal);
        var journal = sql.IndexOf("var snapshot = new ExcelExistingUndoSnapshot(1,", StringComparison.Ordinal);
        Assert.True(guard >= 0 && bind > guard && stage > bind && journal > stage);
        Assert.Contains("areaMode.Length == 0 && adds.Length == 0", sql[guard..bind]);
        Assert.Contains("plan.DocumentBaseline?.ReadbackSnapshot, confirmedBaseline?.ReadbackSnapshot, plan.ContractId, objectId", sql[bind..stage]);
        Assert.Contains("(double)old.BeforeQuantity", sql[stage..]);
        Assert.Contains("p.qty<>e.old_qty", sql[stage..]);
    }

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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReconciliationBindsOnlyRetainedAuditKeysAndExactPayloads(bool undo)
    {
        var time = new DateTime(2026, 12, 17, 1, 2, 3).AddTicks(1234567);
        var first = new SqlServerExcelExistingUpdate.ExcelAuditAnchor(19, time, "свой маркер ");
        var second = new SqlServerExcelExistingUpdate.ExcelAuditAnchor(23, time.AddTicks(1), "{\"v\":1}");
        var result = new SqlServerDatabase.SaveResult(true, null, "original-revision");
        var proof = new SqlServerExcelExistingUpdate.ExcelAuditRecovery(("server", "GmcSmetaPilot_Exact"),
            123, 44, "client ", result, first, undo ? null : second);
        using var conn = new SqlConnection();
        using var command = SqlServerExcelExistingUpdate.BuildExcelAuditRecoveryCommand(conn, proof);
        Assert.Equal(19L, command.Parameters["@auditId1"].Value);
        Assert.Equal(time, command.Parameters["@auditTs1"].Value);
        Assert.Equal(SqlDbType.DateTime2, command.Parameters["@auditTs1"].SqlDbType);
        Assert.Equal((byte)7, command.Parameters["@auditTs1"].Scale);
        Assert.Equal("свой маркер ", command.Parameters["@auditDetails1"].Value);
        Assert.Equal("client ", command.Parameters["@user"].Value);
        Assert.Equal(123L, command.Parameters["@contract"].Value);
        Assert.Equal(44L, command.Parameters["@obj"].Value);
        var sql = command.CommandText;
        Assert.Contains("l.id=own.id AND l.ts=own.ts", sql);
        Assert.Contains("WITH (READCOMMITTEDLOCK,FORCESEEK)", sql);
        Assert.Contains("DATALENGTH(l.details)=DATALENGTH(wanted.details)", sql);
        Assert.Contains("CONVERT(varbinary(max),l.details)=CONVERT(varbinary(max),wanted.details)", sql);
        Assert.DoesNotContain("meta", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(" LIKE ", sql, StringComparison.OrdinalIgnoreCase);
        if (undo)
        {
            Assert.Contains("N'excel_undo_v1'", sql);
            Assert.False(command.Parameters.Contains("@auditId2"));
        }
        else
        {
            Assert.Contains("N'excel_safe_update'", sql);
            Assert.Contains("N'excel_snapshot_v1'", sql);
            Assert.Equal(23L, command.Parameters["@auditId2"].Value);
            Assert.Equal(time.AddTicks(1), command.Parameters["@auditTs2"].Value);
            Assert.Equal("{\"v\":1}", command.Parameters["@auditDetails2"].Value);
        }
    }

    [Fact]
    public void ReconciliationDoesNotFindHistoryForUnwitnessedOrForeignAttempts()
    {
        const string unreachable = "Server=tcp:invalid.invalid,1;Database=GmcSmetaPilot_Exact;Integrated Security=true;Connect Timeout=1";
        var cause = new TimeoutException();
        var apply = new ExcelExistingCommitUncertainException(Hash, cause);
        var undo = new ExcelExistingUndoCommitUncertainException(Hash, cause);
        Assert.Null(SqlServerExcelExistingUpdate.TryReconcileCommit(unreachable, 123, apply));
        Assert.Null(SqlServerExcelExistingUpdate.TryReconcileUndoCommit(unreachable, 123, undo));

        var first = new SqlServerExcelExistingUpdate.ExcelAuditAnchor(1, DateTime.UnixEpoch, "first");
        var second = first with { Id = 2, Details = "second" };
        var proof = new SqlServerExcelExistingUpdate.ExcelAuditRecovery(("server", "GmcSmetaPilot_Exact"),
            123, 44, "user", new(true, null, "original"), first, second);
        Assert.Null(SqlServerExcelExistingUpdate.TryReconcileCommit(unreachable, 124,
            new(Hash, cause) { Audit = proof }));
        Assert.Null(SqlServerExcelExistingUpdate.TryReconcileCommit(unreachable, 123,
            new(Hash, cause) { Audit = proof with { Second = null } }));
        Assert.Null(SqlServerExcelExistingUpdate.TryReconcileCommit(unreachable, 123,
            new(Hash, cause) { Audit = proof with { Second = first } }));
        Assert.Null(SqlServerExcelExistingUpdate.TryReconcileUndoCommit(unreachable, 123,
            new(Hash, cause) { Audit = proof }));
    }

    [Fact]
    public void MainWindowRecoversOnlyExactAcknowledgementWithoutClaimingCurrentState()
    {
        const string relativePath="src/GmcSmeta.App/MainWindow.ExcelExistingUpdate.cs";
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,relativePath))) root=root.Parent;
        Assert.NotNull(root);
        var source=File.ReadAllText(Path.Combine(root!.FullName,relativePath));
        var recovery=source[source.IndexOf("catch (ExcelExistingCommitUncertainException",StringComparison.Ordinal)..
            source.IndexOf("catch (Exception verificationError)",StringComparison.Ordinal)];
        Assert.Contains("SqlServerExcelExistingUpdate.TryReconcileCommit(",recovery);
        Assert.Contains("if (committed is { Saved: true })",recovery);
        Assert.Contains("Исходный COMMIT подтверждён",recovery);
        Assert.Contains("Исход COMMIT неизвестен",recovery);
        Assert.DoesNotContain("WasCommitted(",recovery);
        Assert.DoesNotContain("SqlServerExcelExistingUpdate.Apply(",recovery);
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
