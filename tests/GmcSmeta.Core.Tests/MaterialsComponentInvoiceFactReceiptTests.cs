using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialsComponentInvoiceFactReceiptTests
{
    [Fact]
    public void ActualMaterialsFactRequiresTheExactReceiptBeforeCommit()
    {
        var queue = Read("App/EstimateView.Materials.Queue.cs");
        Assert.Contains("SqlServerProcurement.SetProc(", queue);
        Assert.Contains("clearCostPrice: number is null, documentBaseline: baseline", queue);
        var sql = Read("Core/Db/SqlServerProcurement.cs");
        var from = sql.IndexOf("public static SqlServerDatabase.SaveResult SetProc(", StringComparison.Ordinal);
        var to = sql.IndexOf("public static SqlServerDatabase.SaveResult AddMovement(", from, StringComparison.Ordinal);
        var route = sql[from..to];
        var audit = route.LastIndexOf("FlushWrites();", StringComparison.Ordinal);
        var revision = route.IndexOf("BumpPositionRevision(", audit, StringComparison.Ordinal);
        var receipt = route.IndexOf("DocumentWriteReceipt(", revision, StringComparison.Ordinal);
        var witness = route.IndexOf("expectedComponentFact.Matches(receipt.CommittedDocumentBaseline)", receipt, StringComparison.Ordinal);
        var commit = route.IndexOf("tx.Commit();", receipt, StringComparison.Ordinal);
        Assert.True(audit >= 0 && audit < revision && revision < receipt && receipt < witness && witness < commit);
    }

    [Fact]
    public void TerminalFactUsesOneTraversalAndDoesNotCopyWholeTableLists()
    {
        var route = Read("Core/Db/SqlServerProcurement.cs");
        var start = route.IndexOf("ExpectedExistingComponentFact(CellWriteBaseline?", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = route.IndexOf("private static long? ComponentFactId", start, StringComparison.Ordinal);
        Assert.True(end > start);
        Assert.DoesNotContain("WithProcurementInline(", route[start..end]);
        var snapshot = Read("Core/Db/CellWriteBaseline.cs");
        Assert.Contains("factReceipt is not null && table == \"procurement\"", snapshot);
        Assert.Contains("factReceipt.ExpectedCost.MatchesNative(raw)", snapshot);
    }

    [Theory]
    [InlineData(null, 0d)]
    [InlineData(0d, null)]
    [InlineData(0.12500000000001d, 0.12500000000002d)]
    [InlineData(0d, 0d)]
    [InlineData(null, null)]
    public void ExactNativeReceiptDistinguishesZeroAndNullAndDoesNotRewriteOtherFields(double? beforePrice, double? newPrice)
    {
        var before = Basis(beforePrice);
        var expected = SqlServerProcurement.ExpectedExistingComponentFact(before, 2, 101, newPrice);
        Assert.NotNull(expected);
        Assert.Same(before, expected!.Original);
        Assert.Same(before.Snapshot.Rows("procurement")[0], expected.OriginalRow);
        Assert.True(expected.Matches(Basis(newPrice)));
        Assert.False(expected.Matches(Basis(newPrice, note: "altered by a trigger")));
        Assert.False(expected.Matches(Basis(newPrice, peerPrice: 55)));
        Assert.False(expected.Matches(Basis(newPrice, plan: 55)));
        Assert.False(expected.Matches(Basis(newPrice, supplier: 6)));
        var wrongType = Basis(newPrice);
        wrongType.Snapshot.Rows("procurement")[0]["cost_price"] = 0m;
        Assert.False(expected.Matches(wrongType));
        var wrongId = Basis(newPrice);
        wrongId.Snapshot.Rows("procurement")[0]["id"] = 102L;
        Assert.False(expected.Matches(wrongId));
        Assert.False(new CellWriteBaseline.ProcurementFactReceipt(before,
            new Dictionary<string, object?>(expected.OriginalRow), expected.ExpectedCost).Matches(Basis(newPrice)));
        if (beforePrice == newPrice) Assert.True(expected.Matches(before));
    }

    [Fact]
    public void NoOpKeepsNativeSignedZeroAndStillChecksTheExpectedTarget()
    {
        var before = Basis(BitConverter.Int64BitsToDouble(long.MinValue));
        var expected = SqlServerProcurement.ExpectedExistingComponentFact(before, 2, 101, 0d)!;
        Assert.True(expected.Matches(before));
        Assert.False(expected.Matches(Basis(0d)));
        Assert.False(expected.Matches(Basis(null)));
    }

    [Fact]
    public void OnlyAnExistingDirectStandaloneComponentGetsTheNewReceipt()
    {
        foreach (var before in new[] { null,
            Basis(7d, child: false), Basis(7d, kind: "main"), Basis(7d, agreement: 88L),
            Basis(7d, linked: true), Basis(7d, exists: false), Basis(7d, otherSystem: true) })
            Assert.Null(SqlServerProcurement.ExpectedExistingComponentFact(before, 2, 101, 8d));
    }

    [Fact]
    public void ExistingUndoReplaysOnlyTheReceiptAndKeepsLaterPeerChanges()
    {
        var before = Basis(null);
        var after = Basis(25d);
        var patch = UndoCellPatch.TryCreate(after.Snapshot, before.Snapshot);
        Assert.NotNull(patch);
        Assert.Equal("cost_price", Assert.Single(patch!.ProcurementEdits).Field);
        var later = Basis(25d, note: "later peer", peerPrice: 50);
        var proposed = patch.Project(later.Snapshot, after.Snapshot);
        Assert.NotNull(proposed);
        Assert.True(UndoCellPatch.Equivalent(Basis(null, note: "later peer", peerPrice: 50).Snapshot, proposed!));
        Assert.Null(patch.Project(Basis(26d).Snapshot, after.Snapshot));
    }

    private static CellWriteBaseline Basis(double? fact, bool child = true, string kind = "kp", long? agreement = null,
        bool linked = false, bool exists = true, bool otherSystem = false, string note = "keep", double peerPrice = 37,
        double plan = 3, long supplier = 5)
    {
        var tables = new Dictionary<string, List<Dictionary<string, object?>>>
        {
            ["contract"] = [new() { ["id"] = 1, ["kind"] = kind, ["stage_of"] = linked ? 9L : null, ["agreement_id"] = agreement }],
            ["positions"] = [
                new() { ["id"] = 1L, ["parent_id"] = null, ["stage_src"] = null, ["system_id"] = 10L },
                new() { ["id"] = 2L, ["parent_id"] = child ? 1L : null, ["stage_src"] = null, ["system_id"] = otherSystem ? 11L : 10L,
                    ["purchase_price"] = plan, ["price"] = peerPrice, ["formulas"] = "{}" }],
            ["procurement"] = exists ? [new() { ["id"] = 101L, ["position_id"] = 2L, ["cost_price"] = fact, ["note"] = note,
                ["source"] = "buy", ["stage"] = "plan", ["supplier_id"] = supplier }] : []
        };
        return new CellWriteBaseline(new UndoSnapshot(1, tables, sqlReadback: true), "unchanged context");
    }

    private static string Read(string path)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core")))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta." + path));
    }
}
