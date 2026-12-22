using System.Collections;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class KsOpeningNumberPassTests
{
    private sealed class Counted<T>(T[] values) : IReadOnlyList<T>
    {
        public int Reads { get; private set; }
        public int Count => values.Length;
        public T this[int index] { get { Reads++; return values[index]; } }
        public IEnumerator<T> GetEnumerator()
        {
            for (var i = 0; i < Count; ++i) yield return this[i];
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static SqlServerActs.ActSheetRow Row(long id, long system, string number = "", bool extra = false) =>
        new(id, system, number, "P", "шт", 1m, 1m, 0m, extra, "", id, 1m, "", 1m, 0m, 0m, 0m, false);

    [Theory]
    [InlineData(false, "4.1", "3", "0")]
    [InlineData(true, "2,7.1", "2.7", "0")]
    public void OneSystemPassPreservesLateAnchorsSourceOrderAndAmbiguousReferences(
        bool manual, string anchored, string ref12, string orphan)
    {
        var systems = new Counted<(long, string, long)>([(1, "Без системы", 0), (2, "S", 0)]);
        // The extra precedes its anchor in presentation order, but follows it in system order.
        // The duplicate native ID at the end of S must supply the final automatic KP number.
        var positions = new Counted<SqlServerActs.ActSheetRow>([
            Row(10, 2, extra: true), Row(11, 1, " 2,7 "), Row(12, 2, "2.7"), Row(11, 2, " 2,7 "),
            Row(13, 3), Row(14, 3), Row(15, 3, "A")]);
        var result = KsActSheetProjection.NumberRows(systems, positions, manual);
        Assert.InRange(systems.Reads, 0, systems.Count);
        Assert.InRange(positions.Reads, 0, 2 * positions.Count);
        Assert.Equal(anchored, result.Rows[0].NumText);
        Assert.Equal(ref12, result.RefNumbers[12]);
        Assert.Equal(orphan, result.RefNumbers[13]);
        Assert.Equal(manual ? " 2,7 " : "4", result.Rows[1].NumText);
        Assert.False(result.RefDisplay.ContainsKey(13));
        Assert.False(result.RefDisplay.ContainsKey(14));
        Assert.False(result.RefDisplay.ContainsKey(15));
        Assert.Equal(!manual, result.RefDisplay.ContainsKey(12));
        Assert.Equal(new long[] {10,11,12,11,13,14,15}, result.Rows.Select(p => p.PositionId));
    }
}
