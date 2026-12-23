using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class KsWorkspaceProjectionTests
{
    private static readonly IReadOnlyList<SqlServerActs.ActInfo> Sample = new[]
    {
        new SqlServerActs.ActInfo(101, "8.1", new DateTime(2026,11,1), null, null, true, 8, 120m),
        new SqlServerActs.ActInfo(102, "8.2", new DateTime(2026,11,2), null, null, false, 3, 80m),
        new SqlServerActs.ActInfo(103, "9", new DateTime(2026,11,3), null, null, false, 0, 0m),
    };

    [Theory]
    [InlineData("8.1", "8")]
    [InlineData("8.2", "8")]
    [InlineData("9", "9")]
    [InlineData(" № 10.2 ", "10")]
    [InlineData("", "Без номера")]
    public void GroupKey_FollowsPythonKs3Grouping(string number, string expected) =>
        Assert.Equal(expected, KsWorkspaceProjection.GroupKey(number));

    [Fact]
    public void ImportedGrossCorrectionGroupsDashSuffixOnlyWhenAdjusted()
    {
        var special = new SqlServerActs.ActInfo(220, "4-2",
            new DateTime(2026, 11, 21), null, null, false, 0, 1m,
            GrossAdjustmentCents: 1);
        var ordinary = special with { GrossAdjustmentCents = 0 };
        Assert.Equal("4", KsWorkspaceProjection.GroupKey(special));
        Assert.Equal("4-2", KsWorkspaceProjection.GroupKey(ordinary));
    }

    [Fact]
    public void GroupOrderUsesDateThenNaturalNumberRatherThanId()
    {
        var acts = new[] {
            Sample[1] with { Id = 1, Number = "8.10", Date = Sample[0].Date },
            Sample[1] with { Id = 2, Number = "8.2", Date = Sample[0].Date },
            Sample[1] with { Id = 3, Number = "8.1", Date = Sample[0].Date },
            Sample[1] with { Id = 4, Number = "8.0", Date = Sample[0].Date.AddDays(1) }
        };
        var group = Assert.Single(KsWorkspaceProjection.Build(acts));
        Assert.Equal(new long[] { 3, 2, 1, 4 }, group.Acts.Select(a => a.Id));
    }

    [Fact]
    public void StoredOrderChangesPresentationButNotFinancialDateOrAmounts()
    {
        var acts = new[] {
            Sample[0] with { Signed = false, ContractId = 10 },
            Sample[1] with { ContractId = 10 }
        };
        var original = Assert.Single(KsWorkspaceProjection.Build(acts));
        var order = KsWorkspaceProjection.ReorderWithinGroup(original, 102, 101, true);
        Assert.Equal(new long[] { 102, 101 }, order);
        var stored = new Dictionary<string, long[]> { ["8"] = order! };
        var reordered = KsWorkspaceProjection.ApplyStoredOrder(acts, stored);
        var scope = new SqlServerKsContractScope.Scope(10, "Договор",
            Array.Empty<SqlServerKsContractScope.Document>(), acts);
        var baseline = KsGroupReport.Calculate(scope, "8");
        var report = KsGroupReport.Calculate(scope with { Acts = reordered }, "8");
        Assert.Equal(order, report.Acts.Select(a => a.Id));
        Assert.Equal(baseline.Date, report.Date);
        Assert.Equal(baseline.PeriodGross, report.PeriodGross);
        Assert.Equal(baseline.PeriodNet, report.PeriodNet);
        Assert.Equal(baseline.YearNet, report.YearNet);
        Assert.Equal(baseline.SinceStartNet, report.SinceStartNet);
        Assert.Equal(acts.Select(a => (a.Id, a.Number, a.Date, a.Total)),
            reordered.Select(a => (a.Id, a.Number, a.Date, a.Total)));
        Assert.Null(KsWorkspaceProjection.ReorderWithinGroup(original, 101, 102, true));
        Assert.Null(KsWorkspaceProjection.ReorderWithinGroup(original, 101, 999, false));
        Assert.Null(KsWorkspaceProjection.ReorderWithinGroup(
            Assert.Single(KsWorkspaceProjection.Build(new[] { acts[0] with { Signed = true }, acts[1] })),
            102, 101, true));
    }

    [Fact]
    public void StaleStoredOrderDoesNotChangeGroupMembership()
    {
        var acts = new[] { Sample[0], Sample[1] };
        foreach (var invalid in new[] { new long[] { 102 }, new long[] { 102, 102 }, new long[] { 102, 999 } })
        {
            var result = KsWorkspaceProjection.ApplyStoredOrder(acts,
                new Dictionary<string, long[]> { ["8"] = invalid });
            Assert.Equal(new long[] { 101, 102 },
                Assert.Single(KsWorkspaceProjection.Build(result)).Acts.Select(a => a.Id));
        }
    }

    [Fact]
    public void ApplyingOneGroupOrderReusesUnchangedActsButClearsStaleRanks()
    {
        var acts = Enumerable.Range(0, 10000).Select(i => Sample[0] with
            { Id = i + 1, ExplicitKs3Group = (i / 100).ToString() }).ToArray();
        acts[225] = acts[225] with { Ks3OrderGroup = "removed", Ks3OrderIndex = 0 };
        var order = new Dictionary<string, long[]> { ["1"] = acts.Skip(100).Take(100).Reverse().Select(a => a.Id).ToArray() };
        var next = KsWorkspaceProjection.ApplyStoredOrder(acts, order);
        Assert.NotSame(acts, next);
        Assert.Equal(9899, acts.Zip(next).Count(p => ReferenceEquals(p.First, p.Second)));
        Assert.Null(next[225].Ks3OrderGroup);
        Assert.Null(next[225].Ks3OrderIndex);
        Assert.Equal("removed", acts[225].Ks3OrderGroup);
        Assert.Equal(order["1"], Assert.Single(KsWorkspaceProjection.Build(next).Where(g => g.Key == "1")).Acts.Select(a => a.Id));
        Assert.All(next.Zip(KsWorkspaceProjection.ApplyStoredOrder(next, order)), p => Assert.Same(p.First, p.Second));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(null)]
    public void IncompleteOrDuplicateStoredRankFallsBackToWholeNaturalOrder(int? rank)
    {
        var a = Sample[0] with { Number = "8.10", Ks3OrderGroup = "8", Ks3OrderIndex = 0 };
        var b = Sample[1] with { Number = "8.2", Date = a.Date, Ks3OrderGroup = "8", Ks3OrderIndex = rank };
        Assert.Equal(new[] { b.Id, a.Id }, Assert.Single(KsWorkspaceProjection.Build([a, b])).Acts.Select(r => r.Id));
    }

    [Fact]
    public void RequestedActIdWinsOverPreviouslyDisplayedAct()
    {
        Assert.Equal(103L, KsWorkspaceProjection.ResolveActId(Sample, 103L));
        Assert.Equal(101L, KsWorkspaceProjection.ResolveActId(Sample, 101L));
        Assert.Equal(102L, KsWorkspaceProjection.ResolveActId(Sample, 102L));
        Assert.Equal(103L, KsWorkspaceProjection.ResolveActId(Sample, 999L));
        Assert.Equal(0L, KsWorkspaceProjection.ResolveActId(Array.Empty<SqlServerActs.ActInfo>(), 101L));
    }

    [Fact]
    public void OverviewFilterClearsHiddenSelectionAndRetainsVisibleAct()
    {
        var groups = KsWorkspaceProjection.Build(Sample);
        var visible = KsWorkspaceProjection.Filter(groups, "", true).SelectMany(g => g.Acts);
        Assert.Null(KsWorkspaceProjection.VisibleAct(visible, 102L));
        Assert.Equal(101L, KsWorkspaceProjection.VisibleAct(visible, 101L)!.Id);
        Assert.Null(KsWorkspaceProjection.VisibleAct(Array.Empty<SqlServerActs.ActInfo>(), 101L));
    }

    [Fact]
    public void OverviewSearchIncludesAnnexName()
    {
        var groups = KsWorkspaceProjection.Build(new[] { Sample[0] with { SourceName = "ДС № 2" }, Sample[1] });
        var result = KsWorkspaceProjection.Filter(groups, "ДС", null);
        Assert.Equal(101L, Assert.Single(Assert.Single(result).Acts).Id);
    }

    [Fact]
    public void Build_GroupsAllActsAndNeverCountsGroupRowsAsExtraMoney()
    {
        var result = KsWorkspaceProjection.Build(Sample);
        Assert.Equal(2, result.Count);
        var group = Assert.Single(result.Where(g => g.Key == "8"));
        Assert.Equal(2, group.Count);
        Assert.Equal(200m, group.Total);
        Assert.False(group.Signed);
        Assert.Equal(Sample.Sum(a => a.Total), result.Sum(g => g.Total));
        Assert.True(KsWorkspaceProjection.Build(new[] { Sample[0] })[0].Signed);
        // KS-3 status is derived from all included KS-2 acts; there is no
        // independent signature mutation or separate persisted Boolean.
        var allSigned = Sample.Select(a => a.Id == 102 ? a with { Signed = true } : a).ToArray();
        var signedGroup = Assert.Single(KsWorkspaceProjection.Build(allSigned).Where(g => g.Key == "8"));
        Assert.True(signedGroup.Signed);
        Assert.Equal("Подписана", signedGroup.Status);
        Assert.Equal(group.Total, signedGroup.Total);
        Assert.Equal(group.Acts.Select(a => a.Id), signedGroup.Acts.Select(a => a.Id));
        var reopened = allSigned.Select(a => a.Id == 101 ? a with { Signed = false } : a).ToArray();
        var reopenedGroup = Assert.Single(KsWorkspaceProjection.Build(reopened).Where(g => g.Key == "8"));
        Assert.False(reopenedGroup.Signed);
        Assert.Equal("На подготовке", reopenedGroup.Status);
        Assert.Equal(group.Total, reopenedGroup.Total);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VisibleSummaryGroups_MatchOriginalScanOnLargeSnapshot(bool onlyRest)
    {
        var systems = new List<(SqlServerActs.SummarySystem System, bool SectionHeader)>();
        for (var i = 0; i < 250; i++)
        {
            long parent = 1000 + i;
            systems.Add((new(parent, $"Группа {i}", false), true));
            systems.Add((new(i * 2 + 1, "П1", true, parent), false));
            systems.Add((new(i * 2 + 2, "П1", true, parent), false));
        }
        var perAct = new Dictionary<long, decimal> { [101] = 2m, [102] = 3m };
        var positions = Enumerable.Range(1, 25000).Select(i =>
        {
            long systemId = (i - 1) % 500 + 1;
            var left = systemId % 5 == 0 ? 0m :
                i % 4 == 0 ? -2m : i % 3 == 0 ? 0.000001m : 3m;
            return new SqlServerActs.SummaryRow(i, systemId, i.ToString(), "Позиция", "шт",
                5m + left, 10m, 5m, 50m, left, left * 10m, 1m, perAct);
        }).ToArray();
        // Empty section and empty child must not become visible.
        systems.Add((new(2000, "Пустая", false), true));
        systems.Add((new(999, "Пустая", true, 2000), false));
        var summary = new SqlServerActs.SummaryData(Sample, systems, positions);

        bool Visible(SqlServerActs.SummaryRow p) => !onlyRest || Math.Abs(p.Left) > 0.000001m;
        var expected = new List<(long Id, bool Header, long Position)>();
        foreach (var (system, header) in systems)
        {
            if (header)
            {
                if (systems.Any(s => !s.SectionHeader && s.System.ParentId == system.SystemId &&
                    positions.Any(p => p.SystemId == s.System.SystemId && Visible(p))))
                    expected.Add((system.SystemId, true, 0));
                continue;
            }
            foreach (var p in positions.Where(p => p.SystemId == system.SystemId && Visible(p)))
                expected.Add((system.SystemId, false, p.PositionId));
        }
        var groups = KsWorkspaceProjection.VisibleSummaryGroups(summary, onlyRest).ToArray();
        var actual = groups.SelectMany(g => g.SectionHeader
            ? new[] { (g.System.SystemId, true, 0L) }
            : g.Positions.Select(p => (g.System.SystemId, false, p.PositionId))).ToArray();
        Assert.Equal(expected.ToArray(), actual);
        Assert.All(groups.SelectMany(g => g.Positions), p =>
            Assert.Same(positions[checked((int)p.PositionId - 1)], p));
    }

    [Fact]
    public void Filter_HidesUnmatchedActsButLeavesOriginalDataUnchanged()
    {
        var original = KsWorkspaceProjection.Build(Sample);
        var signed = KsWorkspaceProjection.Filter(original, "", true);
        var only = Assert.Single(signed);
        Assert.Equal(101, Assert.Single(only.Acts).Id);
        Assert.Equal(120m, only.Total);
        var byNumber = KsWorkspaceProjection.Filter(original, "8.2", null);
        Assert.Equal(102, Assert.Single(Assert.Single(byNumber).Acts).Id);
        Assert.Equal(200m, original.Single(x=>x.Key=="8").Total);
        Assert.Empty(KsWorkspaceProjection.Filter(original, "does-not-exist", false));
    }

    [Fact]
    public void ExportSummaryGroupsRetainEmptyHeadersAndEveryPositionInSourceOrder()
    {
        var systems = new List<(SqlServerActs.SummarySystem System, bool SectionHeader)>();
        for (var i = 1; i <= 500; i++)
            systems.Add((new(i, "Система " + i, false), false));
        systems.Insert(0, (new(1000, "Пустая группа", false), true));
        systems.Add((new(1001, "Пустая система", false), false));
        var perAct = new Dictionary<long, decimal> { [101] = 2m, [102] = 3m };
        var rows = Enumerable.Range(1, 25000).Select(i =>
            new SqlServerActs.SummaryRow(i, i % 500 + 1, i.ToString(), "Позиция", "шт",
                5m, 10m, 5m, 50m, 0m, 0m, 1m, perAct)).Reverse().ToArray();
        var summary = new SqlServerActs.SummaryData(Sample, systems, rows);
        var groups = KsWorkspaceProjection.ExportSummaryGroups(summary).ToArray();
        Assert.Equal(systems.Count, groups.Length);
        Assert.Equal(systems.Select(s => (s.System, s.SectionHeader)),
            groups.Select(g => (g.System, g.SectionHeader)));
        Assert.Empty(groups[0].Positions);
        Assert.Empty(groups[^1].Positions);
        Assert.Equal(rows.Length, groups.Sum(g => g.Positions.Count));
        foreach (var group in groups)
            Assert.Equal(rows.Where(r => r.SystemId == group.System.SystemId), group.Positions);
        Assert.Equal(rows.Sum(r => r.QtyByKp * r.Price),
            groups.SelectMany(g => g.Positions).Sum(r => r.QtyByKp * r.Price));
        Assert.Empty(KsWorkspaceProjection.VisibleSummaryGroups(summary, true));
    }


    [Theory]
    [InlineData("", null)]
    [InlineData("", true)]
    [InlineData("КС-3 ДС", false)]
    [InlineData("дс 2026", null)]
    [InlineData("дс\t2026\n", null)]
    [InlineData(" \t\n ", null)]
    [InlineData("не найдено", null)]
    public void PreparedOverviewSearchMatchesCommonWordFilterOnLargeList(string search, bool? signed)
    {
        var acts = Enumerable.Range(1, 5000).Select(i => Sample[i % 3] with
        {
            Id = i, Number = $"{i / 10}.{i % 10}",
            SourceName = i % 2 == 0 ? "ДС № 2" : "Приложение 1",
            Total = i * 0.13m,
            Signed = i % 3 == 0
        }).ToArray();
        var groups = KsWorkspaceProjection.Build(acts);
        var index = new KsOverviewSearchIndex(groups);
        var words = search.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var expected = groups.Select(g => (g.Key, Acts: g.Acts.Where(a =>
            (signed is null || a.Signed == signed) &&
            words.All(w => ($"{g.Title} {a.Number} {a.Date:dd.MM.yyyy} {a.SourceName}")
                .Contains(w, StringComparison.OrdinalIgnoreCase))).ToArray()))
            .Where(g => g.Acts.Length != 0).ToArray();
        var actual = index.Filter(search, signed);
        Assert.Equal(expected.Select(g => g.Key), actual.Select(g => g.Key));
        for (var i = 0; i < actual.Count; i++)
        {
            Assert.Equal(expected[i].Acts.Select(a => a.Id), actual[i].Acts.Select(a => a.Id));
            Assert.Equal(expected[i].Acts.Sum(a => a.Total), actual[i].Total);
            Assert.Equal(expected[i].Acts.All(a => a.Signed), actual[i].Signed);
        }
        Assert.Same(groups, index.Filter("", null));
        Assert.Same(groups, KsWorkspaceProjection.Filter(groups, " \t ", null));
        Assert.Equal(acts.Sum(a => a.Total), groups.Sum(g => g.Total));
        var originals = groups.ToDictionary(g => g.Key, StringComparer.Ordinal);
        foreach (var match in actual)
        {
            var original = originals[match.Key];
            if (original.Acts.Count == match.Acts.Count) Assert.Same(original, match);
            else Assert.NotSame(original, match);
        }
    }

}
