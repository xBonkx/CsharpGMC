using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class KsOrderedOpeningSheetTests
{
    private static readonly (long Id, string Name, long Parent)[] Systems =
        [(30,"Пустой",0), (12,"Без системы",0), (5,"Раздел",0), (11,"Подраздел",5)];

    private static SqlServerActs.ActSheetRow Row(long id, long system, string number, bool extra, bool inAct = true) =>
        new(id, system, number, "R", "шт", 10m, 4m, 1m, extra, "19", inAct ? id : null,
            -0.5m, "К2", 7m, 2m, 1m, -5m, true)
        { NativeLineBits = inAct ? (-2L, 123L, 9L) : null };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LargeOrderedSnapshotKeepsPureNumberingAndUsesTheOwnedBuffer(bool manual)
    {
        // Empty and suppressed section labels, duplicate identity, leading and cross-section
        // extras, missing act line, native bits and ambiguous manual anchors.
        var source = new List<SqlServerActs.ActSheetRow> {
            Row(4,12,"",true), Row(8,12,"3,7",false), Row(9,12,"",true),
            Row(10,5,"",true), Row(8,5,"3,7",false), Row(22,5,"",true,false),
            Row(21,5,"3.7",false)
        };
        for (var i = 0; i < 8192; ++i) source.Add(Row(1000+i,11,"",i % 7 == 0));
        var canonical = KsActSheetProjection.NumberRows(Systems, source, manual);
        var actual = KsActSheetProjection.NumberLoadedRows(Systems, source, manual, default);
        if (!manual)
        {
            Assert.Same(actual.RefNumbers, actual.RefDisplay);
            Assert.Throws<NotSupportedException>(() => ((IDictionary<long,string>)actual.RefDisplay).Add(-1, "1"));
        }
        else Assert.NotSame(actual.RefNumbers, actual.RefDisplay);
        Assert.Same(source, actual.Rows);
        Assert.Equal(canonical.Rows.ToArray(), actual.Rows.ToArray());
        Assert.Equal(canonical.RefNumbers.ToArray(), actual.RefNumbers.ToArray());
        Assert.Equal(canonical.RefDisplay.ToArray(), actual.RefDisplay.ToArray());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OutOfOrderOrMissingSectionFallsBackBeforeModifyingTheOwnedRows(bool orphan)
    {
        var source = new List<SqlServerActs.ActSheetRow> {
            Row(101,12,"",false), Row(9,11,"",true), Row(901,orphan ? 99 : 5,"",false)
        };
        var original = source.ToArray();
        var canonical = KsActSheetProjection.NumberRows(Systems, source, false);
        var actual = KsActSheetProjection.NumberLoadedRows(Systems, source, false, default);
        Assert.NotSame(source, actual.Rows);
        Assert.True(original.SequenceEqual(source));
        Assert.Equal(canonical.Rows.ToArray(), actual.Rows.ToArray());
        Assert.Equal(canonical.RefDisplay.ToArray(), actual.RefDisplay.ToArray());
        Assert.Throws<OperationCanceledException>(() =>
            KsActSheetProjection.NumberLoadedRows(Systems, source, false, new CancellationToken(true)));
    }
}
