using System.Collections;
using System.Globalization;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialsFrozenOpeningTests
{
    private static CostMaterialsPosition Row(long i) =>
        new(i, 1, null, $"Труба {i % 7}", "м", 1, i + 1, i % 9, null, $"П{i % 3}", "", "", false);

    private sealed class Observed(CostMaterialsPosition[] rows, Action<int>? observe = null)
        : IReadOnlyList<CostMaterialsPosition>
    {
        public int Reads { get; private set; }
        public int Count => rows.Length;
        public CostMaterialsPosition this[int i] { get { Reads++; observe?.Invoke(Reads); return rows[i]; } }
        public IEnumerator<CostMaterialsPosition> GetEnumerator()
        {
            for (var i = 0; i < Count; ++i) yield return this[i];
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Theory]
    [InlineData("same")]
    [InlineData("sup")]
    [InlineData("sup_same")]
    public void FreshGroupViewUsesLinearSourceOrderAndLeavesFrozenRanksShared(string mode)
    {
        var rows = Enumerable.Range(1, 12005).Select(i => Row(i)).ToArray();
        // Count every source read independently of which interface is used.
        var source = new Observed(rows);
        var live = new MaterialsOrder();
        var grouped = live.Order(7, mode, "kp", source, [], default);
        Assert.True(live.UsesIdentityPermutation);
        Assert.Equal(2 * rows.Length, source.Reads); // capture keys/IDs and return current rows
        Assert.Equal(rows.Length, grouped.Count);
        for (var i = 0; i < grouped.Count; ++i) Assert.Same(rows[i], grouped[i]);

        var worker = live.Fork();
        Assert.True(live.SharesFrozenRanksWith(worker));
        var edited = rows.Select(r => r with { Price = 3, Name = "Исправлено" }).ToArray();
        var reused = worker.Order(7, mode, "kp", edited, []);
        Assert.True(live.SharesFrozenRanksWith(worker)); // neither fork nor a read copied N keys
        for (var i = 0; i < edited.Length; ++i) Assert.Same(edited[i], reused[i]);
        var changed = new[] { Row(50000), edited[6] }.Concat(edited.Reverse()).ToArray();
        var next = worker.Order(7, mode, "kp", changed, []);
        Assert.False(live.SharesFrozenRanksWith(worker));
        Assert.False(worker.UsesIdentityPermutation);
        var ranks = rows.Select((r, i) => (r.Id, i)).ToDictionary(x => x.Id, x => x.i);
        ranks[50000] = 0; // first observation of this ID in the new input
        var expected = changed.OrderBy(r => ranks[r.Id]).ToArray();
        for (var i = 0; i < expected.Length; ++i) Assert.Same(expected[i], next[i]);
        Assert.True(live.UsesIdentityPermutation);
    }

    [Fact]
    public void RecheckIdentityOnCultureChangeAndDoNotPublishACancelledFork()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("sv-SE");
            string[] names = ["z", "å", "a", "ö", "ä"];
            var native = Enumerable.Range(1, 3100).Select(i => Row(i) with { Name = names[i % names.Length] })
                .OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            var live = new MaterialsOrder();
            live.Order(9, "sup", "name", native, []);
            Assert.True(live.UsesIdentityPermutation);
            var worker = live.Fork();
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            Assert.Equal(native.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToArray(),
                worker.Order(9, "sup", "name", native, []).ToArray());
            Assert.True(live.SharesFrozenRanksWith(worker));
            using var cancel = new CancellationTokenSource();
            var added = native.Select((r, i) => i == 0 ? Row(20000) : r).ToArray();
            var interrupt = new Observed(added, n => { if (n == 500) cancel.Cancel(); });
            Assert.Throws<OperationCanceledException>(() => worker.Order(9, "sup", "name", interrupt, [], cancel.Token));
            Assert.False(live.SharesFrozenRanksWith(worker));
            Assert.True(live.UsesIdentityPermutation);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void UncachedDuplicateRootsStillUseStableFirstIdRanksAndCurrentValues()
    {
        var a = Row(4); var b = Row(2); var alias = a with { Qty = 71 };
        var rows = Enumerable.Range(0, 100005).Select(i => i % 3 == 0 ? a : i % 3 == 1 ? b : alias).ToArray();
        var order = new MaterialsOrder();
        var sorted = order.Order(7, "sup_same", "kp", rows, []);
        var expected = rows.OrderBy(r => r.Id == a.Id ? 0 : 1).ToArray();
        Assert.False(order.UsesIdentityPermutation);
        for (var i = 0; i < rows.Length; i++) Assert.Same(expected[i], sorted[i]);
    }
}
