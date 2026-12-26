using System.Collections;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class KsPreparedBatchSelectionTests
{
    private sealed class Counted<T>(T[] items) : IReadOnlyList<T>
    {
        public int Passes { get; private set; }
        public int Count => items.Length;
        public T this[int index] => items[index];
        public IEnumerator<T> GetEnumerator() { Passes++; return ((IEnumerable<T>)items).GetEnumerator(); }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static SqlServerActs.ActSheetRow P(long id, decimal now = 1m, bool extra = false, string formula = "") =>
        new(id, 50, id.ToString(), "p", "m", 10m, 100m, 0m, extra, "", id,
            now, formula, 100m, 0m, 3m, 0m, false);

    private static SqlServerActs.ActSheetData Sheet(IReadOnlyList<SqlServerActs.ActSheetRow> positions) =>
        new([new(50, "section", false, 0)], positions,
            new Dictionary<long,string>(), new Dictionary<long,string>(), false, "r");

    [Fact]
    public void PreparedNativeSheetDoesNotScanAnyRowsForPositionOnlySelection()
    {
        var native = new Counted<SqlServerActs.ActSheetRow>(Enumerable.Range(1,2500).Select(i=>P(i)).ToArray());
        var sheet = Sheet(native);
        var displayed = new Counted<KsBatchSelectionRow>(Enumerable.Range(1,2500)
            .Select(i=>new KsBatchSelectionRow(false,50,i)).ToArray());
        Assert.True(KsBatchSelection.PrepareSheet(sheet, default));
        Assert.Equal(1, native.Passes);

        for (var i = 0; i < 10; i++)
        {
            var states = KsBatchSelection.ResolveSheet(sheet, displayed, [new(false,50,1234)]);
            Assert.Equal(new[]{(1234L,7m)}, KsBatchQuantities.FillRemaining(states));
            Assert.Equal(new[]{(1234L,0m)}, KsBatchQuantities.Clear(states));
        }
        Assert.Equal(1, native.Passes);
        Assert.Equal(0, displayed.Passes);

        // A new readback/with-expression with the same IDs must not reuse
        // old amounts; its own authoritative collection is the fallback.
        var next = sheet with { Positions = [P(1234, now:7m)] };
        Assert.Empty(KsBatchQuantities.FillRemaining(KsBatchSelection.ResolveSheet(next,displayed,[new(false,50,1234)])));
    }

    [Fact]
    public void PreparedSectionSelectionMatchesFallbackOrderAndCurrentDisplayedMembership()
    {
        var sheet = Sheet([P(1),P(2,formula:"@1"),P(3,extra:true),P(4)]);
        KsBatchSelectionRow[] display = [new(true,50,0), new(false,50,3), new(false,50,2), new(false,50,99),
            new(false,50,1)]; // 4 exists in sheet, not in this displayed section.
        KsBatchSelectionRow[] selection = [new(false,50,2),new(true,50,0),new(false,50,2)];
        var cold = KsBatchSelection.ResolveSheet(sheet,display,selection);
        Assert.True(KsBatchSelection.PrepareSheet(sheet,default));
        var hot = KsBatchSelection.ResolveSheet(sheet,display,selection);
        Assert.Equal(new long[]{2,3,1},hot.Select(x=>x.PositionId));
        Assert.Equal(cold,hot);
        Assert.Equal(KsBatchQuantities.Clear(cold),KsBatchQuantities.Clear(hot));
        Assert.Equal(KsBatchQuantities.FillRemaining(cold),KsBatchQuantities.FillRemaining(hot));
    }

    [Fact]
    public void DuplicateNativeIdsDoNotPublishAUsableIndex()
    {
        var sheet = Sheet([P(1),P(1)]);
        Assert.False(KsBatchSelection.PrepareSheet(sheet,default));
        Assert.Throws<ArgumentException>(()=>KsBatchSelection.ResolveSheet(sheet,[],[new(false,50,1)]));
    }
}
