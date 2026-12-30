using System.Data;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateDeletePreviewTests
{
    [Theory]
    [InlineData(false, "sum")]
    [InlineData(false, "percent")]
    [InlineData(false, "systems")]
    [InlineData(false, "pos")]
    [InlineData(true, "sum")]
    [InlineData(true, "percent")]
    [InlineData(true, "systems")]
    [InlineData(true, "pos")]
    public void PreviewMatchesCanonicalTotalsAndRemovesExactChildren(bool roundRows, string mode)
    {
        using var table = new DataTable();
        table.Columns.Add("key", typeof(string));
        table.Columns.Add("rules", typeof(string));
        table.Rows.Add("qa", roundRows ? "{\"round_rows\":true,\"vat_top\":true}" : "{}");
        using var reader = table.CreateDataReader();
        var rules = TagRules.Read(reader);
        var contract = new TotalsContract(1, "main", "qa", 22m, mode, 11m, 10m, 5m, 7m, 2.5m);
        var systems = new[] { new TotalsSystem(7, 3m), new TotalsSystem(8, 4m) };
        EstimateRow Row(int id, int system, int? parent, decimal qty, decimal price, decimal work,
            string name, bool outside = false) => new(RowKind.Position, parent is null ? 1 : 2,
            id + 2, id, parent is not null, id.ToString(), name, "шт", qty, price,
            qty * price, null, outside, "") { SystemId = system, ParentPositionId = parent, WorkPrice = work };
        var a = Row(1, 7, null, 3m, 1.005m, 0.125m, "Монтаж");
        var child = Row(2, 7, 1, 1m, 999m, 999m, "Комплектующая");
        var b = Row(3, 8, null, 3m, 2.005m, 0.225m, "Материал");
        var outside = Row(4, 8, null, 1m, 999m, 999m, "Вне КП", true);
        var positions = new[] { a, child, b, outside };
        ContractTotals Canonical(EstimateRow[] values) => Totals.CalculateOne(rules, contract, systems,
            values.Select(r => new TotalsPosition(r.SystemId, r.Qty, r.Price, r.WorkPrice ?? 0m,
                r.OutOfKp, r.IsSub)).ToArray(), values.Length);
        var before = Canonical(positions);
        var workRows = decimal.Round(a.Qty * a.Price, 2, MidpointRounding.ToEven);
        var rows = new[] {
            new EstimateRow(RowKind.System, 0, 0, 0, false, "1", "П1", "", 0m, 0m, 0m, null, false, "") { SystemId = 7 },
            new EstimateRow(RowKind.System, 1, 1, 0, false, "2", "П2", "", 0m, 0m, 0m, null, false, "") { SystemId = 8, ParentSystemId = 7 },
            a, child, b, outside
        };
        var doc = new EstimateDocument(1, "", "", "", "", "qa", 22m, roundRows,
            false, "", 2, positions.Length, rows, positions, before)
        {
            RoundRows = roundRows, SmrMode = mode, SmrPercent = 10m,
            Statistics = new EstimateStatistics(decimal.Round(before.Materials - workRows, 2),
                decimal.Round(before.Smr + workRows, 2), workRows)
        };
        // Use the same canonical fixture for ordered cell previews across all
        // four SMR modes, VAT, discount and row rounding.
        var edited = Assert.IsType<EstimateDocument>(EstimateEditPreview.TryCreate(doc,
            new EstimateEditPreview.Edit[]
            {
                new(1, "qty", "=2+3"), new(1, "price", "4"),
                new(3, "work_price", "1.25"), new(1, "qty", "6"),
                new(3, "price", "")
            }));
        var updatedA = a with { Qty = 6m, Price = 4m, Amount = 24m };
        var updatedB = b with { WorkPrice = 1.25m, Price = 0m, Amount = 0m };
        Assert.Equal(Canonical(new[] { updatedA, child, updatedB, outside }), edited.Totals);
        Assert.Equal(24m, edited.Statistics.WorkRows);
        Assert.Equal(24m, edited.Rows[0].Amount);
        Assert.Equal(0m, edited.Rows[1].Amount);
        using (var cancellation = new CancellationTokenSource())
        {
            var cancellable = Assert.IsType<EstimateDocument>(EstimateEditPreview.TryCreate(doc,
                Array.Empty<EstimateRow>(), new EstimateEditPreview.Edit[] { new(1, "qty", "6") },
                token: cancellation.Token));
            Assert.Equal(Canonical(new[] { a with { Qty = 6m }, child, b, outside }), cancellable.Totals);
            cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => EstimateEditPreview.TryCreate(doc,
                Array.Empty<EstimateRow>(), new EstimateEditPreview.Edit[] { new(1, "qty", "6") },
                token: cancellation.Token));
        }
        Assert.Equal(before, doc.Totals);
        Assert.Equal(a, doc.PositionsInOrder[0]);
        Assert.Null(EstimateEditPreview.TryCreate(doc, new EstimateEditPreview.Edit[] { new(1, "qty", "bad"), new(1, "qty", "6") }));
        Assert.Null(EstimateEditPreview.TryCreate(doc, new EstimateEditPreview.Edit[] { new(2, "qty", "6") }));
        Assert.Null(EstimateEditPreview.TryCreate(doc, new EstimateEditPreview.Edit[] { new(999, "price", "6") }));
        Assert.Null(EstimateEditPreview.TryCreate(doc, new EstimateEditPreview.Edit[] { new(1, "qty", "-6") }));
        Assert.Null(EstimateEditPreview.TryCreate(doc with { MoneyFromStages = true }, new EstimateEditPreview.Edit[] { new(1, "qty", "6") }));
        Assert.Null(EstimateEditPreview.TryCreate(doc with { RoundRows = null }, new EstimateEditPreview.Edit[] { new(1, "qty", "6") }));
        // Inserted drafts and edits to old rows use one calculation; their
        // IDs stay local even when a server receipt arrives before readback.
        var draft = Row(-1, 8, null, 2m, 10m, 1m, "Новая");
        var draftChild = Row(-2, 8, -1, 1m, 0m, 0m, "Комплектующая");
        var draft2 = Row(-3, 7, null, 1m, 8m, 0m, "Новая");
        var draftRows = new[] { draft, draftChild, draft2 };
        var noEdits = Assert.IsType<EstimateDocument>(EstimateEditPreview.TryCreate(doc,
            draftRows, Array.Empty<EstimateEditPreview.Edit>()));
        Assert.Equal(Canonical(positions.Concat(draftRows).ToArray()), noEdits.Totals);
        var combined = Assert.IsType<EstimateDocument>(EstimateEditPreview.TryCreate(doc, draftRows,
            new EstimateEditPreview.Edit[]
            {
                new(-1, "name", "Монтаж"), new(-1, "qty", "=2+3"),
                new(-1, "price", "12"), new(-1, "work_price", "2"),
                new(-2, "qty", "8"), new(3, "price", "4"),
                new(-1, "qty", "6"), new(-3, "price", "")
            }));
        var finalDraft = draft with { Name = "Монтаж", Qty = 6m, Price = 12m, WorkPrice = 2m, Amount = 72m };
        var expected = new[] { a, child, b with { Price = 4m }, outside,
            finalDraft, draftChild with { Qty = 8m }, draft2 with { Price = 0m } };
        Assert.Equal(Canonical(expected), combined.Totals);
        Assert.Equal(75.02m, combined.Statistics.WorkRows);
        Assert.Equal(84m, combined.Rows[1].Amount);
        Assert.Equal(84m + (roundRows ? Money.Round2(a.Qty * a.Price) : a.Qty * a.Price),
            combined.Rows[0].Amount);
        Assert.Equal(72m, combined.PositionsInOrder.Single(r => r.Id == -1).Amount);
        Assert.Equal(before, doc.Totals);
        Assert.Equal(4, doc.Positions);
        Assert.Equal(2m, draft.Qty);
        Assert.Null(EstimateEditPreview.TryCreate(doc, new[] { draft, draft }, Array.Empty<EstimateEditPreview.Edit>()));
        Assert.Null(EstimateEditPreview.TryCreate(doc, new[] { draft with { Id = 1 } }, Array.Empty<EstimateEditPreview.Edit>()));
        Assert.Null(EstimateEditPreview.TryCreate(doc, new[] { draftChild }, Array.Empty<EstimateEditPreview.Edit>()));
        Assert.Null(EstimateEditPreview.TryCreate(doc, new[] { draft, draftChild with { SystemId = 7 } }, Array.Empty<EstimateEditPreview.Edit>()));
        Assert.Null(EstimateEditPreview.TryCreate(doc, new[] { draft with { IsAreaSummary = true } }, Array.Empty<EstimateEditPreview.Edit>()));
        Assert.Null(EstimateEditPreview.TryCreate(doc, draftRows, new EstimateEditPreview.Edit[] { new(-1, "area_manual", "2") }));
        Assert.Null(EstimateEditPreview.TryCreate(doc with { MoneyFromStages = true }, draftRows, Array.Empty<EstimateEditPreview.Edit>()));
        Assert.Null(EstimateEditPreview.TryCreate(doc, draftRows, new EstimateEditPreview.Edit[] { new(-999, "qty", "2") }));

        var afterDraftDelete = Assert.IsType<EstimateDocument>(EstimateEditPreview.TryCreate(doc,
            draftRows, new EstimateEditPreview.Edit[]
            {
                new(-1, "qty", "6"), new(-1, "price", "12"), new(3, "price", "4")
            }, new HashSet<int> { -1, -2 }));
        Assert.Equal(Canonical(new[] { a, child, b with { Price = 4m }, outside, draft2 }), afterDraftDelete.Totals);
        Assert.DoesNotContain(afterDraftDelete.PositionsInOrder, r => r.Id is -1 or -2);
        Assert.Equal(before, doc.Totals);
        Assert.Null(EstimateEditPreview.TryCreate(doc, draftRows, Array.Empty<EstimateEditPreview.Edit>(),
            new HashSet<int> { -1 })); // a remaining child must not become an orphan
        Assert.Null(EstimateEditPreview.TryCreate(doc, draftRows, Array.Empty<EstimateEditPreview.Edit>(),
            new HashSet<int> { 1 }));
        Assert.Null(EstimateEditPreview.TryCreate(doc, draftRows, Array.Empty<EstimateEditPreview.Edit>(),
            new HashSet<int> { -99 }));

        var result = Assert.IsType<EstimateDocument>(EstimateDeletePreview.TryCreate(doc, new long[] { 1, 2 }));
        Assert.Equal(new[] { 3, 4 }, result.PositionsInOrder.Select(r => r.Id));
        Assert.Equal(Canonical(new[] { b, outside }), result.Totals);
        Assert.Equal(0m, result.Statistics.WorkRows);
        Assert.Equal(result.Rows[1].Amount, result.Rows[0].Amount);
        Assert.Same(b, result.PositionsInOrder[0]);
        Assert.Equal(4, doc.Positions);
        Assert.Null(EstimateDeletePreview.TryCreate(doc, new long[] { 999 }));
        Assert.Null(EstimateDeletePreview.TryCreate(doc with { RoundRows = null }, new long[] { 1 }));
        Assert.Null(EstimateDeletePreview.TryCreate(doc with { MoneyFromStages = true }, new long[] { 1 }));
        var stage = doc with { MoneyFromStages = true };
        var pending = Assert.IsType<EstimateDocument>(EstimateDeletePreview.TryHideRows(stage, new long[] { 1, 2 }));
        Assert.Equal(new[] { 3, 4 }, pending.PositionsInOrder.Select(r => r.Id));
        Assert.Same(stage.Totals, pending.Totals); // UI must mark last-confirmed money as pending.
        Assert.Equal(2, pending.Positions);
        Assert.Equal(4, stage.Positions);
        Assert.Null(EstimateDeletePreview.TryHideRows(stage, new long[] { 999 }));
        Assert.Null(EstimateDeletePreview.TryHideRows(stage, Array.Empty<long>()));
        Assert.Null(EstimateDeletePreview.TryHideRows(stage, new long[] { 0 }));
        Assert.Equal(new[] { 1, 3, 4 }, EstimateDeletePreview.TryHideRows(stage, new long[] { 2 })!
            .PositionsInOrder.Select(r => r.Id));
        var componentOnly = Assert.IsType<EstimateDocument>(EstimateDeletePreview.TryCreate(doc, new long[] { 2 }));
        Assert.Equal(Canonical(new[] { a, b, outside }), componentOnly.Totals);
        Assert.Equal(new[] { 1, 3, 4 }, componentOnly.PositionsInOrder.Select(r => r.Id));
        // A missing COMMIT acknowledgement is resolved by observed IDs only.
        Assert.Equal((2, 0), EstimateDeletePreview.CompareReadback(doc, result, new long[] { 1 })!.Value);
        Assert.Equal((2, 2), EstimateDeletePreview.CompareReadback(doc, doc, new long[] { 1 })!.Value);
        Assert.Equal((2, 1), EstimateDeletePreview.CompareReadback(doc, componentOnly, new long[] { 1 })!.Value);
        Assert.Null(EstimateDeletePreview.CompareReadback(doc, result with { ContractId = 99 }, new long[] { 1 }));
        Assert.Null(EstimateDeletePreview.CompareReadback(doc, result with { Totals = doc.Totals }, new long[] { 1 }));
        Assert.Null(EstimateDeletePreview.CompareReadback(doc, result, new long[] { 999 }));
        // Equal position counts alone do not prove a complete immutable readback.
        // The two reader partitions must agree on each exact ordered row instance.
        var brokenBefore = new[]
        {
            doc with { PositionsInOrder = [a, child, b] }, // missing slot
            doc with { PositionsInOrder = [child, a, b, outside] }, // reordered
            doc with { PositionsInOrder = [a, a, b, outside] }, // duplicate
            doc with { PositionsInOrder = [a with { }, child, b, outside] } // equal, not same
        };
        foreach (var contradictory in brokenBefore)
            Assert.Null(EstimateDeletePreview.CompareReadback(contradictory, result, [1L]));

        var brokenCurrent = new[]
        {
            result with { PositionsInOrder = [b] }, // missing slot
            result with { PositionsInOrder = [a, child] }, // same count, but "removed" IDs remain
            result with { PositionsInOrder = [outside, b] }, // reordered
            result with { PositionsInOrder = [b, b] }, // duplicate
            result with { PositionsInOrder = [b with { }, outside] } // equal, not same
        };
        foreach (var contradictory in brokenCurrent)
            Assert.Null(EstimateDeletePreview.CompareReadback(doc, contradictory, [1L]));

        var empty = Assert.IsType<EstimateDocument>(EstimateDeletePreview.TryCreate(doc, [1L, 2L, 3L, 4L]));
        Assert.Empty(empty.PositionsInOrder);
        Assert.Equal((4, 0), EstimateDeletePreview.CompareReadback(doc, empty, [1L, 2L, 3L, 4L])!.Value);
        Assert.Null(EstimateDeletePreview.CompareReadback(doc,
            empty with { PositionsInOrder = [a] }, [1L, 2L, 3L, 4L]));
    }
}
