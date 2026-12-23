using System.Collections;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class KsManualSectionInputTests
{
    private sealed class Tracked(SqlServerActs.ActSheetRow[] raw) : IReadOnlyList<SqlServerActs.ActSheetRow>
    {
        public int Reads;
        public Action<int>? Read;
        public int Count => raw.Length;
        public SqlServerActs.ActSheetRow this[int i]
        {
            get { Reads++; Read?.Invoke(Reads); return raw[i]; }
        }
        public IEnumerator<SqlServerActs.ActSheetRow> GetEnumerator()
        {
            for (var i = 0; i < Count; ++i) yield return this[i];
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private const string Manual = """{"smr":{"2":7.01,"4":9.88,"99":11},"transport":{"2":1.95,"99":3}}""";

    private static SqlServerActs.ActDetails Details(bool positional, bool bySystem, string json) =>
        new(1, 2, "1", default, default, default, false, false, 32.77m, 4.65m, 0m, bySystem,
            positional ? "pos" : "", SectionAmountsJson: json);

    private static SqlServerActs.ActSheetRow[] Rows() => Enumerable.Range(1, 6204).Select(i =>
        new SqlServerActs.ActSheetRow(i, i % 2 + 1, "", "Позиция", "шт.", 1m, 4m, 2m, i % 11 == 0,
            "", i % 7 == 0 ? null : i, i % 3 == 0 ? -1m : 2m, "", .025m, .015m, 0m, 0m, false)).ToArray();

    private static SqlServerActs.ActSheetData Sheet(IReadOnlyList<SqlServerActs.ActSheetRow> rows) =>
        new([new(1, "Раздел", false, 0), new(2, "Подраздел", true, 1), new(4, "Пустой", false, 0)],
            rows, new Dictionary<long, string>(), new Dictionary<long, string>(), false, "r4");

    [Theory]
    [InlineData(false, true, true, Manual)]
    [InlineData(false, false, false, Manual)]
    [InlineData(false, true, false, "{}")]
    [InlineData(true, false, true, Manual)]
    [InlineData(true, true, false, "{}")]
    public void SameCanonicalAmountsAndRemaindersWithoutScanningUnusedPositions(
        bool positional, bool bySystem, bool round, string json)
    {
        var raw = Rows();
        var rows = new Tracked(raw);
        var sheet = Sheet(rows);
        var details = Details(positional, bySystem, json);
        var actual = KsActSheetProjection.ManualSectionAmounts(sheet, details, positional, round, default)!;
        Assert.Equal(positional ? raw.Length : 0, rows.Reads);
        var expected = KsActAllocation.Resolve(raw.Where(r => r.LineId is not null).Select(r =>
            new KsActAllocation.Line(r.SystemId, r.LineQty, r.LinePrice, r.LineWorkPrice)).ToList(),
            sheet.Systems.Select(s => s.SystemId).ToHashSet(), details.Smr, details.Transport, positional, bySystem, json, round);
        Assert.Equal(expected.Smr.OrderBy(k => k.Key), actual.Smr.OrderBy(k => k.Key));
        Assert.Equal(expected.Transport.OrderBy(k => k.Key), actual.Transport.OrderBy(k => k.Key));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingManualDataStillReturnsNullAndNeverReadsLines(bool positional)
    {
        var rows = new Tracked(Rows());
        Assert.Null(KsActSheetProjection.ManualSectionAmounts(Sheet(rows), null, positional, true, default));
        Assert.Null(KsActSheetProjection.ManualSectionAmounts(Sheet(rows), Details(positional, true, ""), positional, false, default));
        Assert.Equal(0, rows.Reads);
        Assert.ThrowsAny<System.Text.Json.JsonException>(() =>
            KsActSheetProjection.ManualSectionAmounts(Sheet(rows), Details(false, true, "{"), false, false, default));
        Assert.Equal(0, rows.Reads);
    }

    [Fact]
    public void CancellationInterruptsPositionalCaptureAndRejectsManualBeforeReading()
    {
        var rows = new Tracked(Rows());
        using var cts = new CancellationTokenSource();
        rows.Read = n => { if (n == 2711) cts.Cancel(); };
        Assert.Throws<OperationCanceledException>(() =>
            KsActSheetProjection.ManualSectionAmounts(Sheet(rows), Details(true, true, Manual), true, false, cts.Token));
        Assert.Equal(2711, rows.Reads);
        Assert.Throws<OperationCanceledException>(() =>
            KsActSheetProjection.ManualSectionAmounts(Sheet(rows), Details(false, true, Manual), false, false, cts.Token));
        Assert.Equal(2711, rows.Reads);
    }
}
