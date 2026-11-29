using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class KsSelectedGroupPreviewTests
{
    private static SqlServerKsContractScope.Scope Scope()
    {
        var date = new DateTime(2026, 11, 24);
        SqlServerActs.ActInfo Act(long id, string number, long doc, decimal gross, bool signed = false) =>
            new(id, number, date, date.AddDays(-10), date, signed, 5, gross, doc,
                Ks3Net: gross, Vat: 0);
        var docs = new SqlServerKsContractScope.Document[]
        {
            new(1, 7, "main", "Д", "Приложение 1", null, "", 0, ""),
            new(2, 7, "main", "Д", "Приложение 2", null, "", 0, ""),
            new(3, 7, "dop", "3", "ДС №3", 1, "", 0, "")
        };
        return new(1, "Д", docs, new[]
        {
            Act(101, "1", 1, 100m, true),
            Act(109, "9", 3, 5831710.40m),
            Act(110, "10", 1, 2645054.60m),
            Act(111, "11", 2, 24244m)
        }) { Revision = "v1" };
    }

    [Fact]
    public void ExactThreeDraftActsAcrossAnnexesProduceOneReportWithoutRenumbering()
    {
        var original = Scope();
        var preview = KsSelectedGroupPreview.Create(original, new long[] { 109, 110, 111 }, "9");
        var report = KsGroupReport.Calculate(preview, "9");
        Assert.Equal(8501009m, report.PeriodGross);
        Assert.Equal(new long[] { 109, 110, 111 }, report.Acts.Select(a => a.Id));
        Assert.Equal(new[] { "9", "10", "11" }, report.Acts.Select(a => a.Number));
        Assert.Equal(2, KsWorkspaceProjection.Build(preview.Acts).Count);
        Assert.Equal(4, KsWorkspaceProjection.Build(original.Acts).Count);
        Assert.Equal(original.Acts.Sum(a => a.Total), preview.Acts.Sum(a => a.Total));
        Assert.Equal(8501109m, report.SinceStartNet);
        Assert.All(original.Acts, a => Assert.Null(a.PreviewKs3Group));
    }

    [Fact]
    public void RejectsSignedUnknownDuplicateAndOccupiedGroup()
    {
        var source = Scope();
        Assert.Throws<InvalidOperationException>(() => KsSelectedGroupPreview.Create(source, new long[] { 101, 109 }, "9"));
        Assert.Throws<InvalidOperationException>(() => KsSelectedGroupPreview.Create(source, new long[] { 109, 999 }, "9"));
        Assert.Throws<InvalidOperationException>(() => KsSelectedGroupPreview.Create(source, new long[] { 109, 109 }, "9"));
        Assert.Throws<InvalidOperationException>(() => KsSelectedGroupPreview.Create(source, new long[] { 109, 110 }, "11"));
    }

    [Fact]
    public void RejectsPartialLegacyGroupAndDifferentActDates()
    {
        var source = Scope();
        var partial = source with { Acts = source.Acts.Append(source.Acts[1] with { Id = 112, Number = "9.2" }).ToArray() };
        Assert.Throws<InvalidOperationException>(() => KsSelectedGroupPreview.Create(partial, new long[] { 109, 110, 111 }, "9"));
        var differentDate = source with { Acts = source.Acts.Select(a => a.Id == 111 ? a with { Date = a.Date.AddDays(1) } : a).ToArray() };
        Assert.Throws<InvalidOperationException>(() => KsSelectedGroupPreview.Create(differentDate, new long[] { 109, 110, 111 }, "9"));
    }
}
