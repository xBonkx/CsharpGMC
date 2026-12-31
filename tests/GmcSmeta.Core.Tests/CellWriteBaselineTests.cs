using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class CellWriteBaselineTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static CellWriteBaseline Baseline(double qty = 2, double price = 100,
        string formulas = "", long system = 10, string context = "same", bool locked = false,
        string note = "", double second = 3, string extra = "") => new(new UndoSnapshot(1,
        new Dictionary<string, List<Dictionary<string, object?>>>
        {
            ["contract"] = [new() { ["id"] = 1L, ["locked"] = locked }],
            ["positions"] =
            [
                new() { ["id"] = 11L, ["system_id"] = system, ["qty"] = qty, ["price"] = price,
                    ["formulas"] = formulas, ["note"] = note, ["extra_json"] = extra },
                new() { ["id"] = 12L, ["system_id"] = 10L, ["qty"] = second, ["formulas"] = "" }
            ]
        }), context);

    [Fact]
    public void IndependentPriceAndQuantityKeepBothValues() =>
        Assert.Null(Baseline().Conflict(Baseline(price: 123), 11, "qty", "25"));

    [Fact]
    public void QueuedSellingPriceAdvancesOnlyItsOwnCellAfterForeignPurchase()
    {
        var original = Baseline();
        var foreign = Baseline();
        foreign.Snapshot.Rows("positions")[0]["purchase_price"] = 102d;
        Assert.Null(original.Conflict(foreign, 11, "price", "101"));
        var committed = Baseline(price: 101);
        committed.Snapshot.Rows("positions")[0]["purchase_price"] = 102d;
        var queued = original.Advance(committed, new HashSet<long> { 11L }, "price");
        Assert.Null(queued.Conflict(committed, 11, "price", "102"));
        Assert.NotNull(queued.Conflict(committed, 11, "purchase_price", "103"));
        Assert.NotNull(queued.Conflict(Baseline(price: 103), 11, "price", "102"));
        Assert.NotNull(queued.Conflict(Baseline(price: 101, locked: true), 11, "price", "102"));
    }

    [Fact]
    public void OtherRowMayChange() =>
        Assert.Null(Baseline().Conflict(Baseline(second: 25), 11, "qty", "25"));

    [Fact]
    public void ConflictIncludesThreeExactValues()
    {
        var error = Baseline().Conflict(Baseline(qty: 4), 11, "qty", "=5*5");
        Assert.Contains("«2»", error);
        Assert.Contains("«4»", error);
        Assert.Contains("«=5*5»", error);
    }

    [Fact]
    public void EquivalentNumberWithChangedFormulaStillConflicts() =>
        Assert.NotNull(Baseline().Conflict(Baseline(formulas: "{\"qty\":\"=1+1\"}"), 11, "qty", "25"));

    [Fact]
    public void IndependentFormulaIsPreserved() =>
        Assert.Null(Baseline().Conflict(Baseline(formulas: "{\"price\":\"=50+50\"}"), 11, "qty", "25"));

    [Fact]
    public void UnknownFormulaDependencyIsNotIgnored() =>
        Assert.NotNull(Baseline().Conflict(Baseline(formulas: "{\"area_manual\":\"=2+2\"}"), 11, "qty", "25"));

    [Fact]
    public void MoveSignatureAndDependencyChangesReject()
    {
        foreach (var now in new[] { Baseline(system: 20), Baseline(locked: true),
            Baseline(context: "changed"), Baseline(extra: "area") })
            Assert.NotNull(Baseline().Conflict(now, 11, "qty", "25"));
    }

    [Fact]
    public void MissingPositionRejects() =>
        Assert.NotNull(Baseline().Conflict(Baseline(), 99, "qty", "25"));

    [Fact]
    public void ChangedItemIdentityIsDependentOnItsQuantity()
    {
        var before = Baseline();
        var after = Baseline();
        after.Snapshot.Rows("positions")[0]["unit"] = "м²";
        Assert.NotNull(before.Conflict(after, 11, "qty", "25"));
        after = Baseline();
        after.Snapshot.Rows("positions")[0]["catalog_item_id"] = 7L;
        var advanced = before.Advance(after, 11, "note");
        Assert.NotNull(advanced.Conflict(after, 11, "qty", "25"));
    }

    [Fact]
    public void AdvanceAcknowledgesOnlyOwnCellAndCannotBlessQueuedForeignEdit()
    {
        var before = Baseline();
        var after = Baseline(qty: 25, price: 123, formulas: "{\"qty\":\"=5*5\",\"price\":\"=100+23\"}");
        var advanced = before.Advance(after, 11, "qty");
        Assert.Null(advanced.Conflict(after, 11, "qty", "26"));
        Assert.NotNull(advanced.Conflict(after, 11, "price", "150"));
        Assert.Null(before.Conflict(Baseline(price: 123), 11, "qty", "25"));
    }

    [Fact]
    public void AdvanceLargeConcurrentReceiptPreservesExactOriginalProjection()
    {
        string[] fields = ["qty", "price", "purchase_price", "work_price", "name", "unit", "note"];
        CellWriteBaseline Large(bool committed)
        {
            var seed = Baseline();
            var tables = seed.Snapshot.TableNames.ToDictionary(k => k, k => seed.Snapshot.Rows(k).ToList());
            tables["positions"] = Enumerable.Range(0, 2501).Select(i =>
                new Dictionary<string, object?>
                {
                    ["id"] = 11L + i, ["system_id"] = 10L, ["qty"] = 2d,
                    ["price"] = committed && i == 0 ? 110d : 100d,
                    ["purchase_price"] = committed ? 70d : 50d,
                    ["name"] = "Item", ["unit"] = "м", ["catalog_item_id"] = 4L,
                    ["formulas"] = (i % 4) switch
                    {
                        0 => "{}",
                        1 => "",
                        2 => committed ? "{\"purchase_price\":\"=35*2\",\"opaque\":1}" : "{\"purchase_price\":\"=25*2\",\"opaque\":1}",
                        _ => "{\"qty\":null,\"price\":\"=50*2\"}"
                    }
                }).ToList();
            return new CellWriteBaseline(new UndoSnapshot(1, tables), seed.Context);
        }

        var before = Large(false);
        var after = Large(true);
        var ids = new HashSet<long> { 11L };
        var oldRows = before.Snapshot.Rows("positions");
        var expectedTables = after.Snapshot.TableNames.ToDictionary(k => k,
            k => after.Snapshot.Rows(k).Select(row => new Dictionary<string, object?>(row)).ToList());
        // Reference implementation: the former per-cell parse/replace loop.
        for (int i = 0; i < oldRows.Count; i++)
        {
            var old = oldRows[i];
            var row = expectedTables["positions"][i];
            row["catalog_item_id"] = old.GetValueOrDefault("catalog_item_id");
            var currentText = (string)row["formulas"]!;
            var current = string.IsNullOrWhiteSpace(currentText) ? new System.Text.Json.Nodes.JsonObject() :
                System.Text.Json.Nodes.JsonNode.Parse(currentText)!.AsObject();
            foreach (var field in fields)
            {
                if (i == 0 && field == "price") continue;
                row[field] = old.GetValueOrDefault(field);
                var oldText = (string)old["formulas"]!;
                var formula = string.IsNullOrWhiteSpace(oldText) ? "" :
                    System.Text.Json.Nodes.JsonNode.Parse(oldText)!.AsObject()[field]?.ToJsonString() ?? "";
                if (formula.Length == 0) current.Remove(field);
                else current[field] = System.Text.Json.Nodes.JsonNode.Parse(formula);
            }
            row["formulas"] = current.ToJsonString();
        }

        var advanced = before.Advance(after, ids, "price");
        Assert.Equal(new UndoSnapshot(1, expectedTables).Canonical, advanced.Snapshot.Canonical);
        Assert.Null(advanced.Conflict(after, 11, "price", "120"));
        Assert.NotNull(advanced.Conflict(after, 11, "purchase_price", "80"));
        Assert.Equal(50d, before.Snapshot.Rows("positions")[0]["purchase_price"]);
        Assert.Equal(70d, after.Snapshot.Rows("positions")[0]["purchase_price"]);
    }

    [Fact]
    public void AdvanceSharesOnlyUnchangedCompleteRowsInLargeReceipt()
    {
        CellWriteBaseline Large()
        {
            var seed = Baseline();
            var tables = seed.Snapshot.TableNames.ToDictionary(k => k, k => seed.Snapshot.Rows(k).ToList());
            tables["positions"] = Enumerable.Range(0, 2501).Select(i =>
                new Dictionary<string, object?>
                {
                    ["id"] = 11L + i, ["system_id"] = 10L,
                    ["qty"] = 2d, ["price"] = 100d, ["purchase_price"] = 50d,
                    ["work_price"] = null, ["name"] = "Item", ["unit"] = "м",
                    ["note"] = "", ["catalog_item_id"] = null, ["formulas"] = "{}"
                }).ToList();
            return new CellWriteBaseline(new UndoSnapshot(1, tables), seed.Context);
        }
        var original = Large();
        var committed = Large();
        var before = original.Snapshot.Rows("positions");
        var after = committed.Snapshot.Rows("positions");
        after[0]["price"] = 110d; // our acknowledged edit
        after[1]["purchase_price"] = 70d; // colleague
        after[2].Remove("note"); // incomplete row needs old projection
        after[3]["formulas"] = ""; // must still normalize to "{}"
        before[4]["purchase_price"] = -0d;
        after[4]["purchase_price"] = 0d;
        before[5]["purchase_price"] = 50L; // exact CLR type must be preserved
        before[6]["formulas"] = "{\"price\":\"=50*2\"}";
        after[6]["formulas"] = "{\"price\":\"=50*2\"}";
        var advanced = original.Advance(committed, 11, "price");
        var rows = advanced.Snapshot.Rows("positions");
        Assert.Same(after[0], rows[0]);
        for (int i = 1; i <= 6; i++) Assert.NotSame(after[i], rows[i]);
        for (int i = 7; i < rows.Count; i++) Assert.Same(after[i], rows[i]);
        Assert.Equal(2495, rows.Where((row, i) => ReferenceEquals(row, after[i])).Count());
        Assert.Equal(110d, rows[0]["price"]);
        Assert.Equal(50d, rows[1]["purchase_price"]);
        Assert.Equal(70d, after[1]["purchase_price"]);
        Assert.Equal("", rows[2]["note"]);
        Assert.False(after[2].ContainsKey("note"));
        Assert.Equal("{}", rows[3]["formulas"]);
        Assert.Equal("", after[3]["formulas"]);
        Assert.Equal(BitConverter.DoubleToInt64Bits(-0d), BitConverter.DoubleToInt64Bits((double)rows[4]["purchase_price"]!));
        Assert.IsType<long>(rows[5]["purchase_price"]);
        Assert.Equal("{\"price\":\"=50*2\"}", rows[6]["formulas"]);
        Assert.Equal(100d, before[0]["price"]);
        Assert.NotNull(advanced.Conflict(committed, 12, "purchase_price", "80"));
    }

    [Theory]
    [InlineData("bad")]
    [InlineData("[]")]
    public void AdvanceDoesNotAcceptMalformedOriginalFormulaMap(string formulas)
    {
        Assert.ThrowsAny<System.Text.Json.JsonException>(() =>
            Baseline(formulas: formulas).Advance(Baseline(price: 123), 11, "price"));
    }

    [Fact]
    public void PurchaseGroupAllowsIndependentQuantityAndPriceChanges()
    {
        var before = Baseline();
        var now = Baseline(qty: 25, price: 123, second: 42);
        Assert.Null(before.PurchaseConflict(now, [(11L, "7741,66"), (12L, "7741,66")]));
    }

    [Fact]
    public void PurchaseGroupRejectsWhenSecondTargetChanged()
    {
        var before = Baseline();
        var now = Baseline();
        before.Snapshot.Rows("positions")[1]["purchase_price"] = 100d;
        now.Snapshot.Rows("positions")[1]["purchase_price"] = 120d;
        var error = before.PurchaseConflict(now, [(11L, "777"), (12L, "777")]);
        Assert.Contains("12", error);
        Assert.Contains("«100»", error);
        Assert.Contains("«120»", error);
        Assert.Contains("«777»", error);
    }

    [Fact]
    public void PurchaseGroupRejectsChangedFormulaAndGroupIdentity()
    {
        var before = Baseline();
        var now = Baseline();
        now.Snapshot.Rows("positions")[1]["formulas"] = "{\"purchase_price\":\"=10+20\"}";
        Assert.NotNull(before.PurchaseConflict(now, [(11L, "30"), (12L, "30")]));
        now = Baseline();
        now.Snapshot.Rows("positions")[1]["name"] = "Другой материал";
        Assert.NotNull(before.PurchaseConflict(now, [(11L, "30"), (12L, "30")]));
    }

    [Fact]
    public void PurchaseGroupAdvancesOnlyItsOwnCells()
    {
        var before = Baseline();
        var now = Baseline(price: 123);
        foreach (var row in now.Snapshot.Rows("positions"))
            row["purchase_price"] = 777d;
        var advanced = before.Advance(now, new HashSet<long> { 11L, 12L }, "purchase_price");
        Assert.Null(advanced.PurchaseConflict(now, [(11L, "888"), (12L, "888")]));
        Assert.NotNull(advanced.Conflict(now, 11, "price", "150"));
    }

    [Fact]
    public void StrictDocumentMatchIgnoresGlobalRevisionButProtectsKsDependencies()
    {
        var before = Baseline();
        Assert.True(before.MatchesDocument(Baseline()));
        Assert.False(before.MatchesDocument(Baseline(qty: 3)));
        Assert.False(before.MatchesDocument(Baseline(locked: true)));
        Assert.False(before.MatchesDocument(Baseline(context: "other")));
        Assert.False(before.MatchesDocument(null));
    }

    [Fact]
    public void CanonicalRowKeyPassPreservesOrderCaseCountAndNullSemantics()
    {
        var left = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = 42L, ["ID"] = 43L, ["empty"] = null, ["qty"] = 1.00m
        };
        var right = new Dictionary<string, object?>(left);
        Assert.True(CellWriteBaseline.SameCanonicalRow(left, right));
        Assert.False(CellWriteBaseline.SameCanonicalRow(left,
            left.Reverse().ToDictionary(p => p.Key, p => p.Value)));
        right["empty"] = "";
        Assert.False(CellWriteBaseline.SameCanonicalRow(left, right));
        right["empty"] = null;
        right["qty"] = 1m; // The JSON decimal scale is part of the proof.
        Assert.False(CellWriteBaseline.SameCanonicalRow(left, right));
        right["qty"] = 1.00m;
        right.Remove("ID");
        Assert.False(CellWriteBaseline.SameCanonicalRow(left, right));
        right["Id"] = 43L;
        Assert.False(CellWriteBaseline.SameCanonicalRow(left, right));

        Assert.True(CellWriteBaseline.SameCanonicalRow(new(), new()));
        var insensitive = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["id"] = 1L };
        Assert.True(CellWriteBaseline.SameCanonicalRow(insensitive, new() { ["id"] = 1 }));
        Assert.False(CellWriteBaseline.SameCanonicalRow(insensitive, new() { ["ID"] = 1L }));
    }

    [Fact]
    public void CanonicalRowRejectsLateKeyMismatchBeforeReadingMalformedValue()
    {
        var left = new Dictionary<string, object?> { ["bad"] = double.NaN, ["tail"] = 1 };
        var wrong = new Dictionary<string, object?> { ["bad"] = double.NaN, ["TAIL"] = 1 };
        Assert.False(CellWriteBaseline.SameCanonicalRow(left, wrong));
        Assert.True(CellWriteBaseline.SameCanonicalRow(left, left)); // Existing identity fast path.
        var equalKeys = new Dictionary<string, object?>(left);
        var originalError = Record.Exception(() => System.Text.Json.JsonSerializer.Serialize(double.NaN));
        var actualError = Record.Exception(() => CellWriteBaseline.SameCanonicalRow(left, equalKeys));
        Assert.NotNull(originalError);
        Assert.NotNull(actualError);
        Assert.Equal(originalError.GetType(), actualError.GetType());
    }

    [Fact]
    public void ProcurementFactReceiptRetainsExactNativeCostAndRejectsLateKeyMismatchFirst()
    {
        static CellWriteBaseline WithRow(Dictionary<string, object?> row) =>
            new(new UndoSnapshot(1, new Dictionary<string, List<Dictionary<string, object?>>>
            {
                ["procurement"] = [row]
            }), "same");
        var originalRow = new Dictionary<string, object?> { ["id"] = 1L, ["cost_price"] = 10d, ["note"] = null };
        var original = WithRow(originalRow);
        var receipt = new CellWriteBaseline.ProcurementFactReceipt(original, originalRow, SqlWriteValue.From(12d));
        var exact = new Dictionary<string, object?>(originalRow) { ["cost_price"] = 12d };
        Assert.True(receipt.Matches(WithRow(exact)));
        exact["cost_price"] = 12L;
        Assert.False(receipt.Matches(WithRow(exact)));
        exact["cost_price"] = 12d;
        exact["note"] = "";
        Assert.False(receipt.Matches(WithRow(exact)));
        Assert.False(receipt.Matches(WithRow(exact.Reverse().ToDictionary(p => p.Key, p => p.Value))));

        var malformed = new Dictionary<string, object?> { ["bad"] = double.NaN, ["cost_price"] = 10d, ["tail"] = null };
        var malformedReceipt = new CellWriteBaseline.ProcurementFactReceipt(WithRow(malformed), malformed, SqlWriteValue.From(12d));
        Assert.False(malformedReceipt.Matches(WithRow(new() { ["bad"] = double.NaN, ["cost_price"] = 12d, ["TAIL"] = null })));
        Assert.False(malformedReceipt.Matches(WithRow(new() { ["bad"] = double.NaN, ["cost_price"] = 12L, ["tail"] = null })));
    }

    [Theory]
    [InlineData(300)]
    [InlineData(2500)]
    [InlineData(10000)]
    public void CompleteCanonicalRowValidationAllocatesLessThanLegacyKeyPassAlone(int rowCount)
    {
        static Dictionary<string, object?> Row(int i) => new()
        {
            ["id"] = (long)i, ["system_id"] = 10L, ["qty"] = 1.5d,
            ["name"] = "Item", ["unit"] = "m", ["note"] = null, ["active"] = true
        };
        var left = Enumerable.Range(1, rowCount).Select(Row).ToArray();
        var right = Enumerable.Range(1, rowCount).Select(Row).ToArray();
        bool OldKeys()
        {
            for (var i = 0; i < rowCount; i++)
                if (!left[i].Keys.SequenceEqual(right[i].Keys, StringComparer.Ordinal)) return false;
            return true;
        }
        bool Now()
        {
            for (var i = 0; i < rowCount; i++)
                if (!CellWriteBaseline.SameCanonicalRow(left[i], right[i])) return false;
            return true;
        }
        for (var i = 0; i < 10; i++)
        {
            Assert.True(OldKeys());
            Assert.True(Now());
        }

        static long Measure(Func<bool> check)
        {
            const int iterations = 10;
            var valid = true;
            var start = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < iterations; i++) valid &= check();
            var bytes = GC.GetAllocatedBytesForCurrentThread() - start;
            Assert.True(valid);
            return bytes / iterations;
        }
        var oldKeys = Measure(OldKeys);
        var now = Measure(Now);
        output.WriteLine($"{rowCount} independent physical rows: previous key pass alone {oldKeys} B/pass; current complete row comparison {now} B/pass (warm Core only).");
        Assert.True(now < oldKeys, $"Expected fewer allocations: old keys {oldKeys}, full current comparison {now}.");
    }

    [Fact]
    public void StrictMatchPreservesCanonicalScalarAndOrderingSemantics()
    {
        var before = Baseline();
        var now = Baseline();
        void Compare() => Assert.Equal(before.Snapshot.Equals(now.Snapshot), before.MatchesDocument(now));
        before.Snapshot.Rows("positions")[1]["dependent"] = 1L;
        now.Snapshot.Rows("positions")[1]["dependent"] = 1;
        Compare();
        now = Baseline();
        now.Snapshot.Rows("positions")[1]["dependent"] = "1";
        Compare();
        now = Baseline();
        now.Snapshot.Rows("positions")[1]["dependent"] = null;
        Compare();
        before = Baseline();
        now = Baseline();
        before.Snapshot.Rows("positions")[1]["dependent"] = 1.00m;
        now.Snapshot.Rows("positions")[1]["dependent"] = 1m;
        Compare();

        before = Baseline();
        now = new CellWriteBaseline(new UndoSnapshot(1,
            before.Snapshot.TableNames.Reverse().ToDictionary(key => key,
                key => before.Snapshot.Rows(key).ToList())), "same");
        Compare();
        now = new CellWriteBaseline(new UndoSnapshot(1,
            before.Snapshot.TableNames.ToDictionary(key => key,
                key => before.Snapshot.Rows(key).Select(row =>
                    row.Reverse().ToDictionary(pair => pair.Key, pair => pair.Value)).ToList())), "same");
        Compare();
    }

    [Fact]
    public void IdenticalMalformedNonTargetFormulaStillFailsClosed()
    {
        var before = Baseline();
        var now = Baseline();
        before.Snapshot.Rows("positions")[1]["formulas"] = "broken";
        now.Snapshot.Rows("positions")[1]["formulas"] = "broken";
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => before.Conflict(now, 11, "qty", "25"));
    }

    [Fact]
    public void DependencyComparisonRejectsMissingNullColumnAndChangedRowOrder()
    {
        var before = Baseline();
        var now = Baseline();
        before.Snapshot.Rows("positions")[1]["dependent"] = null;
        Assert.NotNull(before.Conflict(now, 11, "qty", "25"));
        now.Snapshot.Rows("positions")[1]["dependent"] = null;
        Assert.Null(before.Conflict(now, 11, "qty", "25"));

        var reversed = new CellWriteBaseline(new UndoSnapshot(1,
            now.Snapshot.TableNames.ToDictionary(key => key, key =>
                key == "positions" ? now.Snapshot.Rows(key).Reverse().ToList() :
                    now.Snapshot.Rows(key).ToList())), "same");
        Assert.NotNull(before.Conflict(reversed, 11, "qty", "25"));
    }

    [Fact]
    public void DependencyComparisonPreservesJsonScalarSemanticsAndUnknownFormulas()
    {
        var before = Baseline(formulas: "{\"z\":\"=3\",\"a\":\"=2\"}");
        var now = Baseline(formulas: "{\"a\":\"=2\",\"z\":\"=3\",\"price\":\"=50+50\"}");
        before.Snapshot.Rows("positions")[1]["dependent"] = 1L;
        now.Snapshot.Rows("positions")[1]["dependent"] = 1;
        Assert.Null(before.Conflict(now, 11, "qty", "25"));
        now.Snapshot.Rows("positions")[1]["dependent"] = "1";
        Assert.NotNull(before.Conflict(now, 11, "qty", "25"));
        now.Snapshot.Rows("positions")[1]["dependent"] = 1;
        now.Snapshot.Rows("positions")[0]["formulas"] = "{\"z\":\"=4\",\"a\":\"=2\"}";
        Assert.NotNull(before.Conflict(now, 11, "qty", "25"));
    }

    [Fact]
    public void DependencyComparisonChecksLastRowOfLargeDocument()
    {
        CellWriteBaseline Large(bool changed)
        {
            var rows = Enumerable.Range(1, 10000).Select(i => new Dictionary<string, object?>
            {
                ["id"] = (long)i, ["system_id"] = 10L, ["qty"] = 2d,
                ["formulas"] = "", ["extra_json"] = changed && i == 10000 ? "changed" : ""
            }).ToList();
            return new(new UndoSnapshot(1, new()
            {
                ["contract"] = [new() { ["id"] = 1L }],
                ["positions"] = rows
            }), "same");
        }

        var before = Large(false);
        Assert.Null(before.Conflict(Large(false), 1, "qty", "25"));
        Assert.NotNull(before.Conflict(Large(true), 1, "qty", "25"));
        Assert.True(before.MatchesDocument(Large(false)));
        Assert.False(before.MatchesDocument(Large(true)));
    }

    [Fact]
    public void SingleRowReceiptUsesActualBeforeAndDoesNotMutateIt()
    {
        var before = Baseline(price: 123, note: "old");
        var old = before.Snapshot.Rows("positions")[0];
        var row = new Dictionary<string, object?>(old) { ["note"] = "new" };
        var receipt = before.ProjectReceipt(11, "note", row);
        Assert.NotNull(receipt);
        Assert.Equal("old", old["note"]);
        Assert.Equal("new", receipt.Snapshot.Rows("positions")[0]["note"]);
        Assert.Equal(123d, receipt.Snapshot.Rows("positions")[0]["price"]);
        Assert.Same(before.Snapshot.Rows("positions")[1], receipt.Snapshot.Rows("positions")[1]);
        row["note"] = "changed outside";
        Assert.Equal("new", receipt.Snapshot.Rows("positions")[0]["note"]);
    }

    [Fact]
    public void SqlReceiptSharesUntouchedPositionPagesAndTablesWithoutChangingCanonicalImage()
    {
        var seed = Baseline();
        var tables = seed.Snapshot.TableNames.ToDictionary(k => k, k => seed.Snapshot.Rows(k).ToList());
        var template = tables["positions"][0];
        tables["positions"] = Enumerable.Range(1, 2501).Select(i =>
            new Dictionary<string, object?>(template) { ["id"] = (long)i, ["purchase_price"] = 50d }).ToList();
        var before = new CellWriteBaseline(new UndoSnapshot(1, tables, sqlReadback: true), seed.Context);
        var initial = Assert.IsType<GmcSmeta.Core.Domain.GridSnapshotBuffer<Dictionary<string, object?>>>(before.Snapshot.Rows("positions"));
        Assert.Equal(new UndoSnapshot(1, tables).Canonical, before.Snapshot.Canonical);
        var actual = new Dictionary<string, object?>(initial[0]) { ["purchase_price"] = 60d };
        var next = before.ProjectReceipt(1, "purchase_price", actual);
        Assert.NotNull(next);
        var one = Assert.IsType<GmcSmeta.Core.Domain.GridSnapshotBuffer<Dictionary<string, object?>>>(next.Snapshot.Rows("positions"));
        Assert.Equal(9, initial.SharedPageCount(one));
        Assert.Same(before.Snapshot.Rows("contract"), next.Snapshot.Rows("contract"));
        Assert.Same(initial[2499], one[2499]);
        Assert.Equal(50d, initial[0]["purchase_price"]);
        Assert.Equal(60d, one[0]["purchase_price"]);
        actual["purchase_price"] = 999d;
        Assert.Equal(60d, one[0]["purchase_price"]);
        var first = new Dictionary<string, object?>(one[0]) { ["purchase_price"] = 70d };
        var last = new Dictionary<string, object?>(one[2500]) { ["purchase_price"] = 80d };
        var batch = next.ProjectPurchaseReceipt(new HashSet<long> { 1, 2501 }, [last, first]);
        Assert.NotNull(batch);
        var two = Assert.IsType<GmcSmeta.Core.Domain.GridSnapshotBuffer<Dictionary<string, object?>>>(batch.Snapshot.Rows("positions"));
        Assert.Equal(8, one.SharedPageCount(two));
        Assert.Equal(60d, one[0]["purchase_price"]);
        Assert.Equal(50d, one[2500]["purchase_price"]);
        Assert.Equal(70d, two[0]["purchase_price"]);
        Assert.Equal(80d, two[2500]["purchase_price"]);
        var expected = tables.ToDictionary(kv => kv.Key, kv => kv.Value.ToList());
        expected["positions"][0] = first;
        expected["positions"][2500] = last;
        Assert.Equal(new UndoSnapshot(1, expected).Canonical, batch.Snapshot.Canonical);
        Assert.True(batch.Snapshot.IsSqlReadback);
        Assert.True(CellWriteBaseline.SameFullSnapshot(batch.Snapshot, new UndoSnapshot(1, expected, sqlReadback: true)));
        Assert.False(CellWriteBaseline.SameFullSnapshot(before.Snapshot, batch.Snapshot));
    }

    [Fact]
    public void QueueAdvanceSharesReceiptPagesButNeverAdoptsColleagueCellOrSqlProvenance()
    {
        var tables = new Dictionary<string, List<Dictionary<string, object?>>>
        {
            ["contract"] = [new() { ["id"] = 1L }],
            ["positions"] = Enumerable.Range(1, 2501).Select(i => new Dictionary<string, object?>
            {
                ["id"] = (long)i, ["system_id"] = 10L, ["qty"] = 2d, ["price"] = 100d,
                ["purchase_price"] = 50d, ["work_price"] = null, ["name"] = "Item", ["unit"] = "м",
                ["note"] = "", ["catalog_item_id"] = null, ["formulas"] = "{}"
            }).ToList()
        };
        var baseline = new CellWriteBaseline(new UndoSnapshot(1, tables, sqlReadback: true), "same");
        var first = new Dictionary<string, object?>(tables["positions"][0]) { ["purchase_price"] = 60d };
        var last = new Dictionary<string, object?>(tables["positions"][2500]) { ["purchase_price"] = 70d };
        var own = baseline.ProjectReceipt(1, "purchase_price", first)!;
        var actual = own.ProjectReceipt(2501, "purchase_price", last)!;
        var noForeign = baseline.Advance(own, 1, "purchase_price");
        Assert.False(noForeign.Snapshot.IsSqlReadback);
        Assert.Same(own.Snapshot.Rows("positions"), noForeign.Snapshot.Rows("positions"));
        var hybrid = baseline.Advance(actual, 1, "purchase_price");
        Assert.False(hybrid.Snapshot.IsSqlReadback);
        var committedRows = Assert.IsType<GmcSmeta.Core.Domain.GridSnapshotBuffer<Dictionary<string, object?>>>(actual.Snapshot.Rows("positions"));
        var hybridRows = Assert.IsType<GmcSmeta.Core.Domain.GridSnapshotBuffer<Dictionary<string, object?>>>(hybrid.Snapshot.Rows("positions"));
        Assert.Equal(9, committedRows.SharedPageCount(hybridRows));
        Assert.Equal(60d, hybridRows[0]["purchase_price"]);
        Assert.Equal(50d, hybridRows[2500]["purchase_price"]);
        Assert.Equal(70d, committedRows[2500]["purchase_price"]);
        Assert.Same(actual.Snapshot.Rows("contract"), hybrid.Snapshot.Rows("contract"));
        Assert.NotNull(hybrid.Conflict(actual, 2501, "purchase_price", "80"));
        Assert.Null(SqlServerDatabase.FreshImage(hybrid, "r", 1, "r"));
        var reversed = new CellWriteBaseline(new UndoSnapshot(1, tables.ToDictionary(kv => kv.Key,
            kv => kv.Key == "positions" ? kv.Value.AsEnumerable().Reverse().ToList() : kv.Value.ToList())), "same");
        Assert.Equal(hybrid.Snapshot.Canonical, reversed.Advance(actual, 1, "purchase_price").Snapshot.Canonical);
    }

    [Fact]
    public void SingleRowReceiptRejectsUnexpectedShapeOrDependentWriter()
    {
        var before = Baseline();
        var row = new Dictionary<string, object?>(before.Snapshot.Rows("positions")[0]) { ["note"] = "new" };
        Assert.Null(before.ProjectReceipt(11, "qty", row));
        row["system_id"] = 20L;
        Assert.Null(before.ProjectReceipt(11, "note", row));
        row["system_id"] = 10L;
        row["new_column"] = null;
        Assert.Null(before.ProjectReceipt(11, "note", row));
        row.Remove("new_column");
        before.Snapshot.Rows("contract")[0]["stage_of"] = 99L;
        Assert.Null(before.ProjectReceipt(11, "note", row));
    }

    [Theory]
    [InlineData("qty")]
    [InlineData("price")]
    [InlineData("work_price")]
    public void NumericLeafReceiptRequiresProofAndPreservesUntouchedFormulas(string field)
    {
        var before = Baseline(formulas: "{\"purchase_price\":\"=3*4\"}");
        var original = before.Snapshot.Rows("positions")[0];
        original["parent_id"] = null;
        original["stage_src"] = null;
        original[field] = 10d;
        var actual = new Dictionary<string, object?>(original)
        {
            [field] = 20d,
            ["formulas"] = "{\"purchase_price\":\"=3*4\",\"" + field + "\":\"=2*10\"}"
        };
        Assert.Null(before.ProjectReceipt(11, field, actual));
        var projected = before.ProjectReceipt(11, field, actual, provenUnlinkedLeaf: true);
        Assert.NotNull(projected);
        Assert.Equal(20d, projected.Snapshot.Rows("positions")[0][field]);
        Assert.Equal(10d, original[field]);
        Assert.Same(before.Snapshot.Rows("positions")[1], projected.Snapshot.Rows("positions")[1]);
        actual["formulas"] = "{\"purchase_price\":\"=99\"}";
        Assert.Null(before.ProjectReceipt(11, field, actual, provenUnlinkedLeaf: true));
        actual["formulas"] = original["formulas"];
        before.Snapshot.Rows("positions")[1]["parent_id"] = 11L;
        Assert.Null(before.ProjectReceipt(11, field, actual, provenUnlinkedLeaf: true));
    }

    [Fact]
    public void PurchaseReceiptPreservesOtherCellAndFormula()
    {
        var before = Baseline(price: 123, formulas: "{\"price\":\"=100+23\"}");
        var old = before.Snapshot.Rows("positions")[0];
        old["purchase_price"] = null;
        var row = new Dictionary<string, object?>(old)
        {
            ["purchase_price"] = 75d,
            ["formulas"] = "{\"price\":\"=100+23\",\"purchase_price\":\"=3*25\"}"
        };
        var receipt = before.ProjectReceipt(11, "purchase_price", row);
        Assert.NotNull(receipt);
        Assert.Null(old["purchase_price"]);
        Assert.Equal(75d, receipt.Snapshot.Rows("positions")[0]["purchase_price"]);
        Assert.NotNull(before.Conflict(receipt, 11, "purchase_price", "80"));
        Assert.Null(before.Conflict(receipt, 11, "price", "130"));
    }

    [Fact]
    public void MalformedFormulaFailsClosed() =>
        Assert.ThrowsAny<System.Text.Json.JsonException>(() =>
            Baseline().Conflict(Baseline(formulas: "broken"), 11, "qty", "25"));

    [Fact]
    public void IsolatedConflictRequiresDirectFieldAndUnchangedDependencies()
    {
        var before = Baseline(note: "old");
        Assert.NotNull(before.Conflict(Baseline(note: "colleague"), 11, "note", "mine", out var isolated));
        Assert.True(isolated);
        foreach (var now in new[] { Baseline(note: "colleague", locked: true),
            Baseline(note: "colleague", context: "changed"), Baseline(note: "colleague", system: 20) })
        {
            Assert.NotNull(before.Conflict(now, 11, "note", "mine", out isolated));
            Assert.False(isolated);
        }
        var renamed = Baseline(note: "colleague");
        renamed.Snapshot.Rows("positions")[0]["name"] = "new name";
        Assert.NotNull(before.Conflict(renamed, 11, "note", "mine", out isolated));
        Assert.False(isolated);
        Assert.NotNull(before.Conflict(Baseline(qty: 3), 11, "qty", "4", out isolated));
        Assert.False(isolated);
        before.Snapshot.Rows("contract")[0]["stage_of"] = 99L;
        var stage = Baseline(note: "colleague");
        stage.Snapshot.Rows("contract")[0]["stage_of"] = 99L;
        Assert.NotNull(before.Conflict(stage, 11, "note", "mine", out isolated));
        Assert.False(isolated);
    }

    [Theory]
    [InlineData("qty")]
    [InlineData("price")]
    [InlineData("work_price")]
    public void NumericQueueCandidateRequiresOrdinaryUnlinkedLeaf(string field)
    {
        CellWriteBaseline Numeric(double value)
        {
            var b = Baseline();
            var row = b.Snapshot.Rows("positions")[0];
            row[field] = value;
            row["parent_id"] = null;
            row["stage_src"] = null;
            return b;
        }
        var original = Numeric(10);
        var now = Numeric(20);
        Assert.NotNull(original.Conflict(now, 11, field, "30", out var isolated));
        Assert.True(isolated);

        foreach (var key in new[] { "parent_id", "stage_src" })
        {
            var linked = Numeric(20);
            linked.Snapshot.Rows("positions")[0][key] = 99L;
            Assert.False(linked.CanContinueQueue(11, field));
        }
        var parent = Numeric(20);
        parent.Snapshot.Rows("positions")[1]["parent_id"] = 11L;
        Assert.False(parent.CanContinueQueue(11, field));

        var tables = now.Snapshot.TableNames.ToDictionary(k => k, k => now.Snapshot.Rows(k).ToList());
        tables["act_lines"] = [new() { ["position_id"] = 11L }];
        var withAct = new CellWriteBaseline(new UndoSnapshot(1, tables), "same");
        Assert.False(withAct.CanContinueQueue(11, field));
        Assert.False(Baseline().CanContinueQueue(11, field)); // missing identity fields
    }

    [Fact]
    public void PurchaseQueueClassifiesSecondCellConflictWithoutBlessingGroup()
    {
        var before = Baseline();
        var now = Baseline();
        now.Snapshot.Rows("positions")[1]["purchase_price"] = 20d;
        var group = new (long PositionId, string Input)[] { (11, "30"), (12, "30") };
        Assert.NotNull(before.PurchaseConflict(now, group, out var isolated));
        Assert.True(isolated);
        Assert.True(before.CanContinuePurchaseQueue(now, [(11L, "40")]));
        Assert.Null(before.PurchaseConflict(now, [(11L, "40")]));
    }

    [Fact]
    public void PurchaseQueueNeverClassifiesConflictWithChangedMembershipOrScope()
    {
        var before = Baseline();
        var group = new (long PositionId, string Input)[] { (11, "30"), (12, "30") };
        foreach (var now in new[] { Baseline(context: "foreign"), Baseline(locked: true), Baseline(system: 99) })
        {
            now.Snapshot.Rows("positions")[0]["purchase_price"] = 20d;
            Assert.NotNull(before.PurchaseConflict(now, group, out var isolated));
            Assert.False(isolated);
        }
        var renamed = Baseline();
        renamed.Snapshot.Rows("positions")[0]["purchase_price"] = 20d;
        renamed.Snapshot.Rows("positions")[1]["name"] = "changed";
        Assert.NotNull(before.PurchaseConflict(renamed, group, out var conflict));
        Assert.False(conflict);
        Assert.False(before.CanContinuePurchaseQueue(renamed, [(11L, "40")]));
    }

    [Fact]
    public void SummarySingletonPurchaseCannotBlessRenamedGroupMember()
    {
        var before = Baseline();
        var now = Baseline();
        now.Snapshot.Rows("positions")[1]["name"] = "changed";
        Assert.Null(before.PurchaseConflict(now, [(11L, "40")]));
        Assert.False(before.PurchaseGroupingMatches(now, [(11L, "40")]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CombinedPurchaseGuardMatchesSeparateChecksOn2501Rows(bool grouped)
    {
        CellWriteBaseline Large()
        {
            var seed = Baseline();
            var tables = seed.Snapshot.TableNames.ToDictionary(k => k, k => seed.Snapshot.Rows(k).ToList());
            tables["positions"] = Enumerable.Range(0, 2501).Select(i =>
                new Dictionary<string, object?>
                {
                    ["id"] = 11L + i, ["system_id"] = 10L, ["qty"] = 2d,
                    ["price"] = 100d, ["purchase_price"] = 50d,
                    ["name"] = "Item", ["unit"] = "м", ["formulas"] = "{}"
                }).ToList();
            return new CellWriteBaseline(new UndoSnapshot(1, tables), seed.Context);
        }
        var original = Large();
        var now = Large();
        var edits = grouped ? new[] { (11L, "60"), (12L, "60") } : new[] { (11L, "60") };
        var last = now.Snapshot.Rows("positions")[2500];
        last["price"] = 200d;
        Assert.Null(original.PurchaseConflict(now, edits, out _, preserveGrouping: true));
        Assert.True(original.PurchaseGroupingMatches(now, edits));
        last["name"] = "Renamed";
        Assert.NotNull(original.PurchaseConflict(now, edits, out var isolated, preserveGrouping: true));
        Assert.False(isolated);
        Assert.False(original.PurchaseGroupingMatches(now, edits));
        last["name"] = "Item";
        last["formulas"] = "{\"unit\":\"different\"}";
        Assert.NotNull(original.PurchaseConflict(now, edits, out _, preserveGrouping: true));
        last["formulas"] = "{}";
        now.Snapshot.Rows("positions")[0]["purchase_price"] = 51d;
        Assert.NotNull(original.PurchaseConflict(now, edits, out isolated, preserveGrouping: true));
        Assert.True(isolated);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SingletonPurchasePreservesFallbackForUnorderedSnapshots(bool preserveGrouping)
    {
        CellWriteBaseline Reversed(double price)
        {
            var seed = Baseline(price: price);
            var tables = seed.Snapshot.TableNames.ToDictionary(k => k, k => seed.Snapshot.Rows(k).ToList());
            tables["positions"].Reverse();
            return new CellWriteBaseline(new UndoSnapshot(1, tables), seed.Context);
        }
        var original = Reversed(100);
        var now = Reversed(150);
        Assert.Null(original.PurchaseConflict(now, [(11L, "60")], preserveGrouping));
        now.Snapshot.Rows("positions")[0]["name"] = "Renamed";
        var problem = original.PurchaseConflict(now, [(11L, "60")], preserveGrouping);
        Assert.Equal(preserveGrouping, problem is not null);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SingletonPurchaseStillRejectsDuplicatePositionIds(bool preserveGrouping)
    {
        var before = Baseline();
        var now = Baseline();
        before.Snapshot.Rows("positions")[1]["id"] = 11L;
        now.Snapshot.Rows("positions")[1]["id"] = 11L;
        Assert.Throws<ArgumentException>(() =>
            before.PurchaseConflict(now, [(11L, "60")], preserveGrouping));
    }

    [Fact]
    public void OrderedSingletonPurchaseStillRejectsTargetFormulaAndDependencyChanges()
    {
        var before = Baseline();
        var now = Baseline();
        now.Snapshot.Rows("positions")[0]["formulas"] = "{\"purchase_price\":\"=10+20\"}";
        Assert.NotNull(before.PurchaseConflict(now, [(11L, "60")], preserveGrouping: true));
        now = Baseline();
        now.Snapshot.Rows("positions")[1]["extra_json"] = "new dependency";
        Assert.NotNull(before.PurchaseConflict(now, [(11L, "60")], preserveGrouping: false));
    }

    [Fact]
    public void EmptyFormulaFastCellComparisonKeepsCanonicalScalarSemantics()
    {
        var before = Baseline(formulas: "{}");
        var now = Baseline(formulas: "");
        before.Snapshot.Rows("positions")[0]["price"] = 100L;
        now.Snapshot.Rows("positions")[0]["price"] = 100d;
        Assert.Null(before.Conflict(now, 11, "price", "110"));
        before.Snapshot.Rows("positions")[0]["price"] = 100.00m;
        Assert.NotNull(before.Conflict(now, 11, "price", "110"));
        before.Snapshot.Rows("positions")[0]["price"] = 100d;
        now.Snapshot.Rows("positions")[0]["formulas"] = "{\"price\":\"=50+50\"}";
        Assert.NotNull(before.Conflict(now, 11, "price", "110"));
    }

    [Fact]
    public void SummaryPurchaseGroupingAllowsIndependentNumericChangesButNotSupplierChange()
    {
        var before = Baseline();
        var now = Baseline(qty: 10, price: 99);
        Assert.True(before.PurchaseGroupingMatches(now, [(11L, "40")]));
        var tables = now.Snapshot.TableNames.ToDictionary(k => k, k => now.Snapshot.Rows(k).ToList());
        tables["procurement"] = [new() { ["position_id"] = 11L, ["supplier_id"] = 5L }];
        Assert.False(before.PurchaseGroupingMatches(new CellWriteBaseline(new UndoSnapshot(1, tables), "same"),
            [(11L, "40")]));
    }

    private static CellWriteBaseline ProcurementBaseline(string first = "a", string second = "b",
        DateTime? due = null, long supplier = 1, bool locked = false,
        double? firstCost = 12.34, double? secondCost = 20, string stage = "plan", string buySource = "buy",
        string order = "", string invoice = "", DateTime? paid = null)
    {
        var source = Baseline(locked: locked);
        var tables = source.Snapshot.TableNames.ToDictionary(k => k, k => source.Snapshot.Rows(k).ToList());
        tables["procurement"] =
        [
            new() { ["id"] = 101L, ["position_id"] = 11L, ["note"] = first, ["due_date"] = due, ["supplier_id"] = supplier,
                ["cost_price"] = firstCost, ["stage"] = stage, ["source"] = buySource,
                ["order_ref"] = order, ["invoice_ref"] = invoice, ["paid_date"] = paid },
            new() { ["id"] = 102L, ["position_id"] = 12L, ["note"] = second, ["due_date"] = null, ["supplier_id"] = 1L,
                ["cost_price"] = secondCost, ["stage"] = "plan", ["source"] = "buy",
                ["order_ref"] = "", ["invoice_ref"] = "", ["paid_date"] = null }
        ];
        return new CellWriteBaseline(new UndoSnapshot(1, tables), "same");
    }

    [Fact]
    public void ProcurementInlineAdvancePreservesForeignNoteAndOriginalPendingBaseline()
    {
        var original = ProcurementBaseline();
        var live = ProcurementBaseline(second: "colleague");
        Assert.Null(original.ProcurementInlineConflict(live, 11, "note", "mine", out var isolated));
        Assert.False(isolated);
        var actual = live.WithProcurementInline(11, "note", "mine");
        var queued = original.WithProcurementInline(11, "note", "mine");
        Assert.NotNull(queued.ProcurementInlineConflict(actual, 12, "note", "later", out isolated));
        Assert.True(isolated);
        Assert.Null(queued.ProcurementInlineConflict(actual, 11, "due_date", "10.12.2026", out isolated));
        Assert.False(isolated);
    }

    [Fact]
    public void ProcurementInlineConflictRequiresUnchangedDependencyScope()
    {
        var original = ProcurementBaseline();
        foreach (var live in new[] { ProcurementBaseline(first: "colleague", supplier: 2),
            ProcurementBaseline(first: "colleague", locked: true), Baseline() })
        {
            Assert.NotNull(original.ProcurementInlineConflict(live, 11, "note", "mine", out var isolated));
            Assert.False(isolated);
        }
        Assert.NotNull(original.ProcurementInlineConflict(ProcurementBaseline(due: new DateTime(2026, 12, 10)),
            11, "due_date", "+5", out var dateConflict));
        Assert.True(dateConflict);
        Assert.True(original.CanCompareProcurementInline(11, "cost_price"));
        Assert.False(original.CanCompareProcurementInline(11, "supplier"));
        Assert.True(original.CanCompareProcurementInline(11, "order_ref"));
    }

    [Fact]
    public void ProcurementCostConflictOnlyStopsItsRowAndDoesNotAdvanceForeignValue()
    {
        var original = ProcurementBaseline();
        var live = ProcurementBaseline(firstCost: 45.6789);
        Assert.NotNull(original.ProcurementInlineConflict(live, 11, "cost_price", "99", out var isolated));
        Assert.True(isolated);
        Assert.Null(original.ProcurementInlineConflict(live, 12, "cost_price", "25", out isolated));
        Assert.False(isolated);
        var actual = live.WithProcurementInline(12, "cost_price", 25d);
        var queued = original.WithProcurementInline(12, "cost_price", 25d);
        Assert.NotNull(queued.ProcurementInlineConflict(actual, 11, "cost_price", "99", out isolated));
        Assert.True(isolated);
        Assert.Equal(45.6789d, actual.Snapshot.Rows("procurement")[0]["cost_price"]);
        Assert.Null(queued.WithProcurementInline(12, "cost_price", null).Snapshot.Rows("procurement")[1]["cost_price"]);
    }

    [Fact]
    public void ProcurementStageAndSourceAdvanceTogetherButKeepUnrelatedPrice()
    {
        var original = ProcurementBaseline();
        var actual = original.WithProcurementInline(11, "stage", "shop_queued");
        var row = actual.Snapshot.Rows("procurement")[0];
        Assert.Equal("shop_queued", row["stage"]);
        Assert.Equal("shop", row["source"]);
        Assert.Equal(12.34d, row["cost_price"]);
        Assert.Equal("shop", actual.WithProcurementInline(11, "stage", "paid").Snapshot.Rows("procurement")[0]["source"]);
        Assert.Null(original.ProcurementInlineConflict(actual, 12, "stage", "paid", out var isolated));
        Assert.False(isolated);
        Assert.NotNull(original.ProcurementInlineConflict(actual, 11, "cost_price", "99", out isolated));
        Assert.False(isolated);
    }

    [Fact]
    public void ProcurementTargetDependenciesFailClosedBeforeIndependentContinuation()
    {
        var original = ProcurementBaseline();
        foreach (var live in new[] { ProcurementBaseline(stage: "paid"), ProcurementBaseline(buySource: "shop"),
            ProcurementBaseline(supplier: 2), ProcurementBaseline(firstCost: 40) })
        {
            Assert.NotNull(original.ProcurementInlineConflict(live, 11, "note", "mine", out var isolated));
            Assert.False(isolated);
        }
        Assert.NotNull(original.ProcurementInlineConflict(ProcurementBaseline(due: new DateTime(2026, 12, 10)),
            11, "stage", "paid", out var dateConflict));
        Assert.False(dateConflict);
        var stageConflict = original.ProcurementInlineConflict(ProcurementBaseline(stage: "paid"),
            11, "stage", "ordered", out var isolatedStage);
        Assert.NotNull(stageConflict);
        Assert.True(isolatedStage);
    }

    [Theory]
    [InlineData("", "ordered")]
    [InlineData("skip", "ordered")]
    [InlineData("plan", "ordered")]
    [InlineData("paid", "paid")]
    [InlineData("shop_work", "shop_work")]
    public void ProcurementOrderAdvancesOnlyItsReferenceAndImplicitStage(string stage, string expectedStage)
    {
        var original = ProcurementBaseline(stage: stage);
        var actual = original.WithProcurementInline(11, "order_ref", "A-10");
        Assert.Equal("A-10", actual.Snapshot.Rows("procurement")[0]["order_ref"]);
        Assert.Equal(expectedStage, actual.Snapshot.Rows("procurement")[0]["stage"]);
        Assert.Equal(12.34d, actual.Snapshot.Rows("procurement")[0]["cost_price"]);
        Assert.Equal(expectedStage, actual.WithProcurementInline(11, "order_ref", "").Snapshot.Rows("procurement")[0]["stage"]);
        Assert.Null(original.ProcurementInlineConflict(actual, 12, "order_ref", "B-20", out var isolated));
        Assert.False(isolated);
        Assert.NotNull(original.ProcurementInlineConflict(actual, 11, "order_ref", "A-20", out isolated));
        Assert.True(isolated);
    }

    [Fact]
    public void ProcurementOrderGuardsStageInvoicePaymentAndOtherQueuedInputs()
    {
        var original = ProcurementBaseline(stage: "paid");
        var live = ProcurementBaseline(stage: "paid", order: "colleague");
        Assert.NotNull(original.ProcurementInlineConflict(live, 11, "order_ref", "mine", out var isolated));
        Assert.True(isolated);
        var queued = original.WithProcurementInline(12, "order_ref", "second");
        var actual = live.WithProcurementInline(12, "order_ref", "second");
        Assert.NotNull(queued.ProcurementInlineConflict(actual, 11, "order_ref", "mine", out isolated));
        Assert.True(isolated);
        foreach (var changed in new[] { ProcurementBaseline(stage: "ordered"),
            ProcurementBaseline(stage: "paid", invoice: "I-20"),
            ProcurementBaseline(stage: "paid", paid: new DateTime(2026, 12, 10)) })
        {
            Assert.NotNull(original.ProcurementInlineConflict(changed, 11, "order_ref", "mine", out isolated));
            Assert.False(isolated);
        }
    }

    [Fact]
    public void ProcurementInlineReceiptRejectsRowCreationAndUnrelatedValues()
    {
        var before = ProcurementBaseline();
        var order = SqlServerProcurement.InlineChange.Create(11, "order_ref", "A-10", null, null, "plan");
        var after = before.WithProcurementInline(11, "order_ref", "A-10");
        Assert.True(SqlServerProcurement.IsExistingInlineReceipt(order, before.Snapshot, after.Snapshot));
        Assert.False(SqlServerProcurement.IsExistingInlineReceipt(order, Baseline().Snapshot, after.Snapshot));
        Assert.False(SqlServerProcurement.IsExistingInlineReceipt(order, before.Snapshot,
            after.WithProcurementInline(12, "note", "other").Snapshot));
        Assert.False(SqlServerProcurement.IsExistingInlineReceipt(order, before.Snapshot,
            after.WithProcurementInline(11, "cost_price", 90d).Snapshot));
    }

    [Fact]
    public void PurchaseBatchReceiptMatchesFullSnapshotAndPreservesUnchangedValues()
    {
        var before = Baseline(price: 123, second: 42, formulas: "{\"price\":\"=100+23\"}");
        foreach (var row in before.Snapshot.Rows("positions")) row["purchase_price"] = 10d;
        var rows = before.Snapshot.Rows("positions")
            .Select(row => new Dictionary<string, object?>(row)).ToArray();
        rows[0]["purchase_price"] = 15d;
        rows[1]["purchase_price"] = null;
        var projected = before.ProjectPurchaseReceipt(new HashSet<long> { 11, 12 }, rows.Reverse().ToArray());
        var tables = before.Snapshot.TableNames.ToDictionary(k => k, k =>
            k == "positions" ? rows.ToList() : before.Snapshot.Rows(k).ToList());
        Assert.NotNull(projected);
        Assert.True(projected!.MatchesDocument(new CellWriteBaseline(new UndoSnapshot(1, tables), before.Context)));
        Assert.Equal(10d, before.Snapshot.Rows("positions")[0]["purchase_price"]);
        Assert.Equal(123d, projected.Snapshot.Rows("positions")[0]["price"]);
    }

    [Fact]
    public void PurchaseBatchReceiptRejectsPartialDuplicateAndUnexpectedSideEffects()
    {
        var before = Baseline();
        foreach (var row in before.Snapshot.Rows("positions")) row["purchase_price"] = 10d;
        var rows = before.Snapshot.Rows("positions")
            .Select(row => new Dictionary<string, object?>(row)).ToArray();
        var ids = new HashSet<long> { 11, 12 };
        Assert.Null(before.ProjectPurchaseReceipt(ids, [rows[0]]));
        Assert.Null(before.ProjectPurchaseReceipt(ids, [rows[0], rows[0]]));
        rows[1]["qty"] = 99d;
        Assert.Null(before.ProjectPurchaseReceipt(ids, rows));
        rows[1]["qty"] = 3d;
        rows[0]["formulas"] = "{\"price\":\"=10\"}";
        Assert.Null(before.ProjectPurchaseReceipt(ids, rows));
        rows[0]["formulas"] = "{\"purchase_price\":\"=10+5\"}";
        Assert.NotNull(before.ProjectPurchaseReceipt(ids, rows));
        before.Snapshot.Rows("contract")[0]["stage_of"] = 7L;
        Assert.Null(before.ProjectPurchaseReceipt(ids, rows));
    }
}
