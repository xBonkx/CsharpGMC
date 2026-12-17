using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class KsProgressExportProjectionTests
{
    private static SqlKsProgressExportProjection.Snapshot Progress()
    {
        var owner = new DocRow(11, 12, "main", "Договор", "Договор №1", "Работы", "1", "01.12.2026", false, 0, 0, 0, 0)
        {
            CompanyId = 13, LegalIdentity = new(51, true, "З/1", "01.12.2026", 13, "1"),
        };
        var first = new SqlServerActs.ActInfo(20, "1", new DateTime(2026, 12, 14), null, null, true, 1, 150,
            ContractId: 11, Materials: 100, Smr: 20);
        var second = first with { Id = 21, Number = "2.1", Signed = false, Total = 149 };
        var systems = new (SqlServerActs.SummarySystem, bool)[]
        {
            (new(1, "Родитель", false), true), (new(2, "Подсистема", true, 1), false),
        };
        var pos = new SqlServerActs.SummaryRow(15, 2, "01.2", "Позиция", "шт.", 4, 22, 4.5m, 100, -.5m, -11, 2,
            new Dictionary<long, decimal> { [20] = 4m, [21] = .5m });
        var pos2 = pos with { PositionId = 16, NumText = "01.3" };
        return new(owner, new(11, "main", "r4", 20, 200, 30, 230, 276, 46, 2),
            new([second, first], systems, [pos, pos2]));
    }

    private static bool Same(SqlKsProgressExportProjection.Snapshot expected, SqlKsProgressExportProjection.Snapshot fresh) =>
        SqlKsProgressExportProjection.SameWorkbookInputs(expected.Document, expected.Totals, expected.Summary,
            SqlKsProgressExportProjection.InWorkbookOrder(expected.Summary.Acts), fresh, default);

    [Fact]
    public void UnrelatedWriteUsesExactComparisonAndReturnsCheckpointWithoutRequiringUnprintedFields()
    {
        var epoch = Guid.NewGuid();
        var before = new SqlWriteFeedCursor(epoch, 15, 5, 6);
        var after = new SqlWriteFeedCursor(epoch, 16, 5, 6);
        var later = new SqlWriteFeedCursor(epoch, 17, 5, 6);
        var report = Progress();
        var current = Progress();
        var same = current with
        {
            Document = current.Document with { Locked = true, Materials = 900m },
            Totals = current.Totals with { Transport = 8m },
            Summary = current.Summary with { Acts = [current.Summary.Acts[0] with { DsExtra = "не печатается" }, current.Summary.Acts[1]] },
        };
        Assert.True(Same(report, same));
        var window = new SqlWriteFeedPage(after,
            [new(Guid.NewGuid(), Guid.NewGuid(), epoch, "", 16, [new(SqlWriteEntity.Contract, 99, "name")])]);
        var kinds = new HashSet<string> { "fixture32_note" };
        Assert.Same(after, SqlKpExportProjection.Confirm(before, kinds, window, 14, kinds, () => Same(report, same)));
        Assert.False(after.IsCompletedContinuationOf(later));
        Assert.Throws<SqlWriteDependencyException>(() => SqlKpExportProjection.Confirm(before, kinds, window, 16, kinds,
            () => throw new InvalidOperationException("Просроченная история не доказывает неизменность.")));
        Assert.Same(before, SqlKpExportProjection.Confirm(before, kinds, new(before, []), 14, kinds,
            () => throw new InvalidOperationException("В неизменившемся журнале не надо читать отчёт.")));
    }

    [Fact]
    public void HeaderBelongsToTheExactDisplayedContractObjectAndLegalIdentity()
    {
        var report = Progress();
        Assert.False(Same(report, report with { Document = report.Document with { ObjectId = 999 } }));
        Assert.False(Same(report, report with { Document = report.Document with { Number = "2" } }));
        Assert.False(Same(report, report with { Document = report.Document with { Date = "02.12.2026" } }));
        Assert.False(Same(report, report with { Document = report.Document with { LegalIdentity = report.Document.LegalIdentity! with { AgreementId = 52 } } }));
        Assert.False(Same(report, report with { Totals = report.Totals with { Smr = 29.99m } }));
        Assert.False(Same(report, report with { Totals = report.Totals with { Total = 276.001m } }));
    }

    [Fact]
    public void RawPrintValuesOrderedSectionsAndActQuantitiesMustBeEqual()
    {
        var report = Progress();
        var rendered = report.Summary;
        var act = rendered.Acts[0];
        var other = rendered.Acts[1];
        var position = rendered.Positions[0];
        var second = rendered.Positions[1];
        Assert.Equal(new long[] { 20, 21 }, SqlKsProgressExportProjection.InWorkbookOrder(rendered.Acts).Select(a => a.Id));
        bool SameData(SqlServerActs.SummaryData data) => Same(report, report with { Summary = data });
        Assert.False(SameData(rendered with { Acts = [act with { Date = act.Date.AddDays(-1) }, other] }));
        Assert.False(SameData(rendered with { Acts = [act with { Signed = !act.Signed }, other] }));
        Assert.False(SameData(rendered with { Acts = [act with { Materials = act.Materials + .001m }, other] }));
        Assert.False(SameData(rendered with { Acts = [act with { Number = "2.2" }, other] }));
        Assert.False(SameData(rendered with { Systems = rendered.Systems.Reverse().ToArray() }));
        Assert.False(SameData(rendered with { Positions = [second, position] }));
        Assert.False(SameData(rendered with { Positions = [position with { DoneSum = 100.0001m }, second] }));
        Assert.False(SameData(rendered with { Positions = [position with { Issued = 1.99m }, second] }));
        Assert.False(SameData(rendered with { Positions = [position with { PerAct = new Dictionary<long, decimal> { [20] = 4.5m, [21] = 0 } }, second] }));
        Assert.True(SameData(rendered with { Positions = [position with { PerAct = new Dictionary<long, decimal> { [21] = .5m, [20] = 4m } }, second] }));
    }
}
