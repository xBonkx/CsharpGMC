using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class KsGroupReportTests
{
    private static SqlServerActs.ActInfo Act(long id, string number, DateTime when,
        decimal gross, decimal net, decimal vat, long contractId) =>
        new(id,number,when,when.AddDays(-7),when,true,5,gross,
            contractId,"ДС",net,vat,VatRate:22m);

    private static SqlServerKsContractScope.Scope Example()
    {
        var acts = new[]
        {
            Act(1,"1.1",new DateTime(2025,12,25),122,100,22,10),
            Act(2,"2.1",new DateTime(2026,1,20),244,200,44,10),
            Act(3,"2.2",new DateTime(2026,1,22),366,300,66,11),
            Act(4,"3",new DateTime(2026,2,12),122,100,22,10),
        };
        return new SqlServerKsContractScope.Scope(10,"05-10/ЗБ2",
            Array.Empty<SqlServerKsContractScope.Document>(),acts);
    }

    [Fact]
    public void CardActionsRequireTheSameSavedGroupAndLegalSnapshot()
    {
        var scope = Example() with { LegalAgreementId = 4,
            Storage = new SqlServerKsContractScope.GroupStorage(null,null,null) };
        var g = KsWorkspaceProjection.Build(scope.Acts).Single(x => x.Key == "2");
        var r = KsGroupReport.Calculate(scope,"2");
        bool Match(SqlServerKsContractScope.Scope printed, KsGroupReport report) =>
            SqlKsGroupCommand.MatchesDisplayedReport(scope,g,printed,report);
        Assert.True(Match(scope with { Acts=scope.Acts.ToArray() },r));
        Assert.False(Match(scope with { LegalAgreementId=5 },r));
        Assert.False(Match(scope with { SelectedDocumentId=11 },r));
        Assert.False(Match(scope with { Storage=null },r));
        Assert.False(Match(scope with { Storage=scope.Storage with { Order="changed" } },r));
        Assert.False(Match(scope with { Acts=scope.Acts.Select(a=>a with { Signed=!a.Signed }).ToArray() },r));
        Assert.False(Match(scope,r with { Key="3" }));
        Assert.False(Match(scope,r with { Acts=r.Acts.Take(1).ToArray() }));
        Assert.False(Match(scope,r with { Acts=r.Acts.Reverse().ToArray() }));
    }

    [Fact]
    public void GroupIncludesKs2FromMultipleDocumentsWithoutDoubleCounting()
    {
        var scope = Example();
        var g = KsGroupReport.Calculate(scope,"2");
        var overview = KsWorkspaceProjection.Build(scope.Acts).Single(group => group.Key == g.Key);
        Assert.Equal(overview.Total, g.PeriodGross);
        Assert.Equal(overview.Date, g.Date);
        Assert.Equal(overview.Acts.Select(act => (act.Id, act.ContractId)),
            g.Acts.Select(act => (act.Id, act.ContractId)));
        Assert.Equal(2,g.Acts.Count);
        Assert.Equal(new long[]{10,11},g.Acts.Select(a=>a.ContractId));
        Assert.Equal(500m,g.PeriodNet);
        Assert.Equal(610m,g.PeriodGross);
        Assert.Equal(110m,g.PeriodVat);
        Assert.Equal(600m,g.SinceStartNet);
        Assert.Equal(500m,g.YearNet);
        Assert.Equal(new DateTime(2026,1,22),g.Date);
    }

    [Theory]
    [InlineData("2.2")] // double count in the current group
    [InlineData("1.2")] // double count through a previous group
    public void DuplicateLinkedActFailsBeforeProducingFinancialReport(string duplicateNumber)
    {
        var scope = Example();
        var annexAct = scope.Acts.Single(a => a.Id == 3);
        scope = scope with { Acts = scope.Acts.Append(annexAct with { Number = duplicateNumber }).ToArray() };

        Assert.Throws<InvalidOperationException>(() => KsWorkspaceProjection.Build(scope.Acts));
        Assert.Throws<InvalidOperationException>(() => KsGroupReport.Calculate(scope, "2"));
        Assert.Throws<InvalidOperationException>(() => KsGroupReport.CalculateSingle(scope, 2));
    }

    [Fact]
    public void PreviewClosingDateMatchesOverviewEvenWhenNativeDatesTie()
    {
        var scope = Example();
        var acts = scope.Acts.Select(a => a.Id switch
        {
            2 => a with { Date = new DateTime(2026, 1, 22), ExplicitKs3Group = "20",
                ExplicitKs3Date = new DateTime(2026, 2, 1), PreviewKs3Group = "2" },
            3 => a with { ExplicitKs3Group = "21", ExplicitKs3Date = new DateTime(2026, 1, 31),
                PreviewKs3Group = "2" },
            _ => a
        }).ToArray();
        scope = scope with { Acts = acts };
        var overview = KsWorkspaceProjection.Build(acts).Single(g => g.Key == "2");
        var prepared = new KsGroupReport.Prepared(scope);
        var report = prepared.Group("2");
        Assert.Equal(new DateTime(2026, 2, 1), report.Date);
        Assert.Equal(overview.Date, report.Date);
        Assert.Equal(overview.Total, report.PeriodGross);
        Assert.Equal(overview.Acts.Select(a => a.Id), report.Acts.Select(a => a.Id));
        Assert.Equal(new DateTime(2026, 2, 1), prepared.Group("2", selectedDocumentOnly: true).Date);
        Assert.Equal(new DateTime(2026, 1, 31), KsGroupReport.Calculate(
            scope with { SelectedDocumentId = 11 }, "2", selectedDocumentOnly: true).Date);
    }

    [Fact]
    public void GroupKeepsNativeVatWhileSingleUsesLegacyGrossExtraction()
    {
        var scope = Example();
        var adjusted = KsFinancialPolicy.Calculate(100m, 20m, 0m, 0m, 22m, true, 5);
        var acts = new[]
        {
            Act(1, "1", new DateTime(2025, 12, 31), 122m, 100m, 22m, 10),
            Act(2, "2.1", new DateTime(2026, 1, 22), adjusted.Gross,
                adjusted.Ks3Net, adjusted.Vat, 10) with { VatOnTop = true, GrossAdjustmentCents = 5 },
            Act(3, "2.2", new DateTime(2026, 1, 22), 120m, 100m, 20m, 11) with { VatRate = 20m },
            Act(4, "3", new DateTime(2026, 2, 1), 100m, 100m, 0m, 12) with { VatRate = 0m }
        };
        var prepared = new KsGroupReport.Prepared(scope with { Acts = acts });
        var group = prepared.Group("2");
        Assert.Equal(266.45m, group.PeriodGross);
        Assert.Equal(220.05m, group.PeriodNet);
        Assert.Equal(46.40m, group.PeriodVat);
        Assert.Equal(group.PeriodGross, group.PeriodNet + group.PeriodVat);
        Assert.Equal(320.05m, group.SinceStartNet);
        Assert.Equal(220.05m, group.YearNet);
        var local = prepared.Group("2", selectedDocumentOnly: true);
        Assert.Equal(120.05m, local.PeriodNet);
        Assert.Equal(26.40m, local.PeriodVat);
        var single = prepared.Single(2);
        Assert.Equal(146.45m, single.PeriodGross);
        Assert.Equal(120.04m, single.PeriodNet);
        Assert.Equal(26.41m, single.PeriodVat);
        Assert.Equal(220.04m, single.SinceStartNet);
        Assert.Equal(120.04m, single.YearNet);
        var later = prepared.Group("3");
        Assert.Equal(266.45m, later.Previous[1].Gross);
        Assert.Equal(220.05m, later.Previous[1].Net);
        Assert.Equal(46.40m, later.Previous[1].Vat);
        Assert.Equal(420.05m, later.SinceStartNet);
        Assert.Equal(320.05m, later.YearNet);
    }

    [Fact]
    public void PersistedDeductionsRequireExactLegalMemberAndDate()
    {
        var scope = Example();
        var deductions = new Ks3Deductions(12.34m, 5.67m);
        var date = new DateTime(2026, 1, 25);
        var ledger = new KsExplicitGroups(1, new[]
        {
            new KsExplicitGroup("2", new[] { new KsExplicitGroupMember(2, 10),
                new KsExplicitGroupMember(3, 11) }, date) { Deductions = deductions }
        });
        scope = ledger.Apply(scope);
        var report = KsGroupReport.Calculate(scope, "2");
        Assert.Equal(deductions, report.Deductions);
        Assert.Equal(591.99m, deductions.Payable(report.PeriodGross));
        Assert.Null(KsGroupReport.Calculate(scope, "2", selectedDocumentOnly: true).Deductions);

        foreach (var changed in new[]
        {
            scope.Acts.Select(a => a.Id == 3 ? a with { ContractId = 10 } : a).ToArray(),
            scope.Acts.Select(a => a.Id == 3 ? a with { ExplicitKs3Date = date.AddDays(1) } : a).ToArray(),
            scope.Acts.Select(a => a.Id == 3 ? a with { ExplicitKs3Group = null } : a).ToArray(),
            scope.Acts.Select(a => a.Id == 3 ? a with { PreviewKs3Group = "2" } : a).ToArray(),
            scope.Acts.Where(a => a.Id != 3).ToArray()
        })
            Assert.Throws<InvalidOperationException>(() => KsGroupReport.Calculate(scope with { Acts = changed }, "2"));
    }

    [Fact]
    public void ExplicitZeroDeductionsSurviveAnUnchangedDraftPreview()
    {
        var scope = Example();
        var zero = new Ks3Deductions(0m, 0m);
        var date = new DateTime(2026, 1, 25);
        var ledger = new KsExplicitGroups(1, new[]
        {
            new KsExplicitGroup("2", new[] { new KsExplicitGroupMember(2, 10),
                new KsExplicitGroupMember(3, 11) }, date) { Deductions = zero }
        });
        scope = ledger.Apply(scope);
        var preview = scope with { Acts = scope.Acts.Select(a => a.Id is 2 or 3
            ? a with { PreviewKs3Group = "2" } : a).ToArray() };
        // A saved explicit zero is different from null (legacy R4 default).
        Assert.Equal(zero, KsGroupReport.Calculate(preview, "2").Deductions);
        Assert.Null(KsGroupReport.Calculate(preview with { Acts = preview.Acts.Select(a =>
            a.Id == 3 ? a with { ContractId = 10 } : a).ToArray() }, "2").Deductions);
    }

    [Fact]
    public void GroupKeepsCanonicalDiscountAndManualPayableAmounts()
    {
        var scope = Example();
        var discounted = KsFinancialPolicy.Calculate(100m, 20m, 0m, 0m, 22m, true,
            discountPercent: 10m);
        var manual = KsFinancialPolicy.Calculate(100m, 20m, 0m, 0m, 20m, false,
            manualTotalCents: 10001);
        var acts = new[]
        {
            Act(2, "2.1", new DateTime(2026, 1, 22), discounted.Gross,
                discounted.Ks3Net, discounted.Vat, 10) with { VatOnTop = true, DiscountPercent = 10m },
            Act(3, "2.2", new DateTime(2026, 1, 22), manual.Gross,
                manual.Ks3Net, manual.Vat, 11) with { VatRate = 20m, ManualTotalCents = 10001 }
        };
        var report = KsGroupReport.Calculate(scope with { Acts = acts }, "2");
        Assert.Equal(231.77m, report.PeriodGross);
        Assert.Equal(43.07m, report.PeriodVat);
        Assert.Equal(188.70m, report.PeriodNet);
        Assert.Equal(report.PeriodGross, report.PeriodNet + report.PeriodVat);
        Assert.Equal(report.PeriodNet, report.YearNet);
        Assert.Equal(report.PeriodNet, report.SinceStartNet);
    }

    [Fact]
    public void DocumentExportKeepsOnlyLocalCurrentActsButLegalAgreementHistory()
    {
        var scope = Example();
        var group = KsGroupReport.Calculate(scope, "2", selectedDocumentOnly: true);
        Assert.Single(group.Acts);
        Assert.Equal(2L, group.Acts[0].Id);
        Assert.Equal(200m, group.PeriodNet);
        Assert.Equal(244m, group.PeriodGross);
        Assert.Equal(44m, group.PeriodVat);
        Assert.Equal(300m, group.SinceStartNet);
        Assert.Equal(200m, group.YearNet);
        Assert.Single(group.Previous);
        var later = KsGroupReport.Calculate(scope, "3", selectedDocumentOnly: true);
        Assert.Equal(700m, later.SinceStartNet); // prior legal group includes the annex
        Assert.Equal(600m, later.YearNet);
        Assert.Throws<InvalidOperationException>(() =>
            KsGroupReport.Calculate(scope with { SelectedDocumentId = 11 }, "3", selectedDocumentOnly: true));
        Assert.Equal(610m, KsGroupReport.Calculate(scope, "2").PeriodGross);
    }

    [Fact]
    public void PreviousGroupsAreNotIncludedInPeriod()
    {
        var g = KsGroupReport.Calculate(Example(),"3");
        Assert.Equal(100m,g.PeriodNet);
        Assert.Equal(100m + 500m + 100m,g.SinceStartNet);
        Assert.Equal(600m,g.YearNet);
        Assert.Equal(2,g.Previous.Count);
        Assert.Equal(122m,g.Previous[0].Gross);
    }

    [Fact]
    public void MissingGroupFailsAndDoesNotEmitEmptyKs3()
    {
        Assert.Throws<InvalidOperationException>(() =>
            KsGroupReport.Calculate(Example(),"999"));
    }

    [Fact]
    public void FirstGroupHasNoPreviousItems()
    {
        var g = KsGroupReport.Calculate(Example(),"1");
        Assert.Empty(g.Previous);
        Assert.Equal(100m,g.SinceStartNet);
    }

    [Fact]
    public void SingleActDoesNotIncludeSiblingOrOtherDocumentInCumulativeAmounts()
    {
        var scope = Example();
        var report = KsGroupReport.CalculateSingle(scope, 2);
        Assert.Equal("2.1", report.Key);
        Assert.Equal(200m, report.PeriodNet);
        Assert.Equal(200m, report.YearNet);
        Assert.Equal(300m, report.SinceStartNet);
        Assert.Single(report.Acts);
        Assert.Single(report.Previous);
        Assert.Throws<InvalidOperationException>(() => KsGroupReport.CalculateSingle(scope, 3));
    }

    [Fact]
    public void SingleActWithOpeningCountsOnlySelectedCurrentAct()
    {
        var scope = Example() with { Opening = new Ks3OpeningBalance(new DateTime(2025, 12, 31), 1000m) };
        var report = KsGroupReport.CalculateSingle(scope, 2);
        Assert.True(report.GrossCumulative);
        Assert.Equal(1244m, report.SinceStartNet);
        Assert.Equal(244m, report.YearNet);
        Assert.Equal(200m, report.PeriodNet);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreparedSingleBatchMatchesIndependentLegacyCalculationWithMixedVat(bool opening)
    {
        var scope = Example() with
        {
            Acts = Enumerable.Range(1, 500).Select(i =>
                Act(i, $"{i / 4}.{i % 4}", new DateTime(2025, 11, 1).AddDays(i / 2),
                    i * 0.13m, i * 0.1m, i * 0.03m, i % 3 == 0 ? 11 : 10)
                    with { VatRate = i % 5 == 0 ? 0m : i % 2 == 0 ? 20m : 22m })
                .Reverse().ToArray(),
            Opening = opening ? new Ks3OpeningBalance(new DateTime(2025, 12, 31), 1234.56m) : null
        };
        var local = scope.Acts.Where(a => a.ContractId == scope.SelectedDocumentId)
            .OrderBy(a => a.Date).ThenBy(a => a.Id).ToArray();
        var groups = KsWorkspaceProjection.Build(scope.Acts);
        var prepared = new KsGroupReport.Prepared(scope);
        foreach (var act in local)
        {
            var expected = SqlServerActs.CalculateKs3ReportFromActs(local, act.Id);
            var groupIndex = groups.ToList().FindIndex(g => g.Key == KsWorkspaceProjection.GroupKey(act));
            var cumulative = scope.Opening?.Cumulative(act.Date,
                groups.Take(groupIndex).SelectMany(g => g.Acts).Select(a => (a.Date, a.Total)),
                new[] { (act.Date, act.Total) });
            var actual = prepared.Single(act.Id);
            Assert.Equal(expected.Period, actual.PeriodNet);
            Assert.Equal(expected.Vat, actual.PeriodVat);
            Assert.Equal(expected.Total, actual.PeriodGross);
            Assert.Equal(cumulative?.YearGross ?? expected.Year, actual.YearNet);
            Assert.Equal(cumulative?.SinceStartGross ?? expected.Start, actual.SinceStartNet);
            Assert.Equal(cumulative is not null, actual.GrossCumulative);
            Assert.Equal(expected.Previous.Select(a => a.Net), actual.Previous.Select(a => a.Net));
            Assert.Equal(act.Id, Assert.Single(actual.Acts).Id);
        }
        Assert.Throws<InvalidOperationException>(() => prepared.Single(3));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreparedGroupsPreservePreviousLegalHistoryAndLocalMembership(bool localOnly)
    {
        var scope = Example() with { Acts = Example().Acts.Reverse().ToArray(),
            Opening = new Ks3OpeningBalance(new DateTime(2025, 12, 31), 1000m) };
        var prepared = new KsGroupReport.Prepared(scope);
        var later = prepared.Group("3", localOnly);
        var current = prepared.Group("2", localOnly);
        Assert.Equal(100m, later.PeriodNet);
        Assert.Equal(1732m, later.SinceStartNet);
        Assert.Equal(732m, later.YearNet);
        Assert.Equal(2, later.Previous.Count);
        Assert.Equal(610m, later.Previous[1].Gross);
        Assert.Equal(localOnly ? 244m : 610m, current.PeriodGross);
        Assert.Equal(localOnly ? 1244m : 1610m, current.SinceStartNet);
        Assert.Equal(localOnly ? new long[] { 2 } : new long[] { 2, 3 },
            current.Acts.Select(a => a.Id));
        Assert.Same(later.Previous[0], current.Previous[0]);
        Assert.Throws<InvalidOperationException>(() => prepared.Group("999"));
    }

}
