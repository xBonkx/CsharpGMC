using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

/// <summary>
/// Evidence rule for publishing a newer revision-fenced read after a confirmed cost-tab
/// write: a colleague's change is accepted only inside independent scalar cells that the
/// local queue drain did not write. Everything else keeps the mandatory full readback.
/// </summary>
public sealed class CostTabIndependentReadbackTests
{
    private static UndoSnapshot Document(double purchase = 50, double price = 100, double qty = 2,
        double otherPurchase = 50, string name = "Item", string unit = "шт", long? catalog = 4,
        bool locked = false, string formulas = "{}", string otherFormulas = "{}", int rows = 2) => new(1, new()
        {
            ["contract"] = [new() { ["id"] = 1L, ["locked"] = locked, ["stage_of"] = null }],
            ["systems"] = [new() { ["id"] = 10L, ["contract_id"] = 1L, ["parent_id"] = null, ["order"] = 1 }],
            ["positions"] = Enumerable.Range(0, rows).Select(i => new Dictionary<string, object?>
            {
                ["id"] = 11L + i, ["system_id"] = 10L, ["parent_id"] = null, ["order"] = i,
                ["qty"] = qty, ["price"] = price,
                ["purchase_price"] = i == 0 ? purchase : otherPurchase,
                ["name"] = name, ["unit"] = unit, ["catalog_item_id"] = catalog,
                ["note"] = "", ["formulas"] = i == 0 ? formulas : otherFormulas,
            }).ToList(),
        }, sqlReadback: true);

    private static CellWriteBaseline Image(UndoSnapshot document, string context = "same") => new(document, context);

    [Theory]
    [InlineData(51, 50, true, false)]
    [InlineData(51, 77, true, true)]
    [InlineData(52, 50, false, false)]
    public void SharedFenceAcceptsOnlyProvenNewerImage(double purchase, double otherPurchase,
        bool allowed, bool independent)
    {
        var committed = Image(Document(purchase: 51));
        var observed = Image(Document(purchase: purchase, otherPurchase: otherPurchase));
        int baselineReads = 0;
        var accepted = CostTabRevisionPolicy.ReadConfirmedSnapshot(1, "r", committed, Document(),
            () => "new", () => "data", () => { baselineReads++; return observed; });
        Assert.Equal(1, baselineReads);
        if (!allowed) { Assert.Null(accepted); return; }
        Assert.NotNull(accepted);
        Assert.Same(observed, accepted!.Baseline);
        Assert.Equal("new", accepted.Revision);
        Assert.Equal("data", accepted.Data);
        Assert.Equal(independent, accepted.Independent);
    }

    [Fact]
    public void ColleagueCellOnAnotherRowIsAccepted()
    {
        var committed = Image(Document(purchase: 51));
        var colleague = Image(Document(purchase: 51, otherPurchase: 77));
        // The former rule rejected exactly this image.
        Assert.False(committed.MatchesDocument(colleague));
        Assert.True(committed.AcceptsIndependentReadback(Document(), colleague));
    }

    [Fact]
    public void ColleagueCellOnOurRowIsAccepted()
    {
        var committed = Image(Document(purchase: 51));
        Assert.True(committed.AcceptsIndependentReadback(Document(),
            Image(Document(purchase: 51, price: 140, qty: 9))));
        // The formula of another editable cell belongs to that cell only.
        Assert.True(committed.AcceptsIndependentReadback(Document(),
            Image(Document(purchase: 51, otherFormulas: "{\"price\":\"=70*2\"}"))));
    }

    [Fact]
    public void OverwrittenOwnCellIsNotAccepted()
    {
        var committed = Image(Document(purchase: 51));
        Assert.False(committed.AcceptsIndependentReadback(Document(), Image(Document(purchase: 52))));
        Assert.False(committed.AcceptsIndependentReadback(Document(), Image(Document())));
    }

    [Fact]
    public void EveryWriteOfTheDrainStaysProtected()
    {
        // First write: row 1 purchase 50 -> 51. Second write: row 2 purchase 50 -> 60.
        var committed = Image(Document(purchase: 51, otherPurchase: 60));
        Assert.True(committed.AcceptsIndependentReadback(Document(),
            Image(Document(purchase: 51, otherPurchase: 60, qty: 9))));
        Assert.False(committed.AcceptsIndependentReadback(Document(),
            Image(Document(purchase: 50, otherPurchase: 60))));
        Assert.False(committed.AcceptsIndependentReadback(Document(),
            Image(Document(purchase: 51, otherPurchase: 50))));
    }

    [Fact]
    public void DependentChangesAreNotAccepted()
    {
        var committed = Image(Document(purchase: 51));
        foreach (var change in new Action<UndoSnapshot>[]
        {
            document => document.Rows("positions")[1]["name"] = "Other",
            document => document.Rows("positions")[1]["unit"] = "м²",
            document => document.Rows("positions")[1]["catalog_item_id"] = 9L,
            document => document.Rows("positions")[1]["order"] = 5,
            document => document.Rows("positions")[1]["parent_id"] = 11L,
            document => document.Rows("positions")[1]["work_cost"] = 3d,
            document => document.Rows("contract")[0]["locked"] = true,
            document => document.Rows("contract")[0]["transport_cost"] = 5d,
            document => document.Rows("systems")[0]["name"] = "New",
        })
        {
            var colleague = Image(Document(purchase: 51));
            change(colleague.Snapshot);
            Assert.False(committed.AcceptsIndependentReadback(Document(), colleague));
        }
        var moved = Image(Document(purchase: 51));
        moved.Snapshot.Rows("positions")[0]["order"] = 1;
        moved.Snapshot.Rows("positions")[1]["order"] = 0;
        Assert.False(committed.AcceptsIndependentReadback(Document(), moved));
        Assert.False(committed.AcceptsIndependentReadback(Document(), Image(Document(purchase: 51, rows: 1))));
        Assert.False(committed.AcceptsIndependentReadback(Document(), Image(Document(purchase: 51, locked: true))));
        Assert.False(committed.AcceptsIndependentReadback(Document(), Image(Document(purchase: 51), "changed")));
        // A formula outside the editable cells is a dependency.
        Assert.False(committed.AcceptsIndependentReadback(Document(),
            Image(Document(purchase: 51, otherFormulas: "{\"area_manual\":\"=2*2\"}"))));
    }

    [Fact]
    public void FormulaOfOurOwnCellOnOurRowIsNotGuessed()
    {
        // Our write added the formula; a colleague's formula for another cell of the same
        // row changed the same JSON column. The column-level evidence cannot separate them.
        var committed = Image(Document(purchase: 102, formulas: "{\"purchase_price\":\"=51*2\"}"));
        var colleague = Image(Document(purchase: 102, formulas: "{\"purchase_price\":\"=51*2\",\"qty\":\"=1+1\"}"));
        Assert.False(committed.AcceptsIndependentReadback(Document(), colleague));
    }

    [Fact]
    public void ColleagueChangeMergedBeforeOurWriteOnlyTightensTheCheck()
    {
        // The colleague's cell was already inside the image our transaction compared with.
        var committed = Image(Document(purchase: 51, otherPurchase: 77));
        Assert.True(committed.AcceptsIndependentReadback(Document(),
            Image(Document(purchase: 51, otherPurchase: 77))));
        // A second change of it looks like our own from the first before-image: never blessed.
        Assert.False(committed.AcceptsIndependentReadback(Document(),
            Image(Document(purchase: 51, otherPurchase: 78))));
    }

    [Fact]
    public void MissingOrForeignEvidenceFailsClosed()
    {
        var committed = Image(Document(purchase: 51));
        Assert.False(committed.AcceptsIndependentReadback(null, committed));
        Assert.False(committed.AcceptsIndependentReadback(Document(), null));
        Assert.False(committed.AcceptsIndependentReadback(Document(), Image(Document(purchase: 51), "changed")));
        var otherContract = Document();
        Assert.False(committed.AcceptsIndependentReadback(
            new UndoSnapshot(2, otherContract.TableNames.ToDictionary(k => k, k => otherContract.Rows(k).ToList())), committed));
        // Rows of the first before-image no longer line up with the committed image.
        var misaligned = Document();
        misaligned.Rows("positions")[0]["id"] = 99L;
        Assert.False(committed.AcceptsIndependentReadback(misaligned, Image(Document(purchase: 51, otherPurchase: 77))));
    }

    [Fact]
    public void AcceptedReadbackKeepsOwnUndoAndTheColleagueCell()
    {
        var before = Document();
        var committed = Document(purchase: 51);
        var colleagueDocument = Document(purchase: 51, otherPurchase: 77);
        var colleague = Image(colleagueDocument);
        Assert.True(Image(committed).AcceptsIndependentReadback(before, colleague));

        UndoSnapshot? state = committed;
        var manager = new UndoManager(_ => state,
            (_, _, _, _) => throw new InvalidOperationException("The confirmed cell delta must stay selective."),
            (_, target, expected, _) =>
            {
                var projected = UndoCellPatch.TryCreate(expected!, target)?.Project(state!, expected!);
                if (projected is null) return new(UndoApplyStatus.Moved, null, state);
                state = projected;
                return new(UndoApplyStatus.Applied, state, null);
            });
        manager.RecordChange(1, before, committed);
        // The accepted readback is the server state from now on.
        state = colleagueDocument;
        manager.ReconcilePublishedDocument(1, colleague);
        Assert.True(manager.CanUndo(1));
        Assert.Equal(UndoManager.ApplyStatus.Applied, manager.DoUndo(1));
        Assert.Equal(50d, state!.Rows("positions")[0]["purchase_price"]);
        Assert.Equal(77d, state.Rows("positions")[1]["purchase_price"]);
    }
}
