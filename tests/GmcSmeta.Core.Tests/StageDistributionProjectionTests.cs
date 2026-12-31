using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class StageDistributionProjectionTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public void PreservesStageOrderDecimalsFormulaAndNegativeRemainder()
    {
        SqlServerStages.StageInfo[] stages =
        [
            new(42, 1, false, "A", "A", null),
            new(17, 2, false, "B", "B", null),
            new(31, 3, false, "C", "C", null)
        ];
        Dictionary<long, decimal>[] quantities = [new() { [9] = 0.123456m }, new() { [9] = 1.000001m }, new()];
        var formulas = new Dictionary<long, Dictionary<long, string>>
        {
            [17] = new() { [9] = "=1+0.000001" },
            [31] = new(),
            [42] = new() { [9] = "=0.123456" }
        };
        var projection = new StageDistributionProjection(stages, quantities, formulas);
        var row = projection.Project(3, "System", 9, "Position", "m", 1.000000m, 123.45m);
        Assert.Equal(3L, row.SystemId);
        Assert.Equal(9L, row.SrcId);
        Assert.Equal(123.45m, row.Price);
        Assert.Equal(new[] { 0.123456m, 1.000001m, 0m }, row.PerStage);
        Assert.Equal(new[] { "=0.123456", "=1+0.000001", "" }, row.StageFormulas);
        Assert.Equal(-0.123457m, row.Rest);
        var missing = projection.Project(3, "System", 10, "Other", "m", 2m, 7m);
        Assert.Equal(new[] { 0m, 0m, 0m }, missing.PerStage);
        Assert.Equal(new[] { "", "", "" }, missing.StageFormulas);
        Assert.Equal(2m, missing.Rest);
    }

    [Fact]
    public void NoStagesKeepsFullQuantity()
    {
        var projection = new StageDistributionProjection([], [],
            new Dictionary<long, Dictionary<long, string>>());
        var row = projection.Project(3, "System", 9, "Position", "m", 3.125m, 2m);
        Assert.Empty(row.PerStage);
        Assert.Empty(row.StageFormulas);
        Assert.Equal(3.125m, row.Rest);
    }

    [Fact]
    public void MismatchedMapCountsRejected()
    {
        Assert.Throws<ArgumentException>(() => new StageDistributionProjection(
            [new(1, 1, false, "A", "A", null)], [],
            new Dictionary<long, Dictionary<long, string>>()));
    }

    [Fact]
    public void BothSqlReadRoutesRejectDuplicateSourceRows()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerStages.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var code = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerStages.cs"));
        Assert.Equal(1, code.Split("!map.TryAdd(srcId, qty)", StringSplitOptions.None).Length - 1);
        Assert.Contains("ReadStageTableRows(conn, fullId, stages, tx)", code);
        Assert.Contains("ReadStageDistributionCore(conn, fullId, null, token)", code);
        Assert.Contains("ReadStageTableRows(conn, fullId, stages, transaction, token: token,", code);
        Assert.Contains("rows.Add(projection.Project(", code);
        Assert.Contains("stages.Count > 0 && tx?.IsolationLevel == IsolationLevel.Snapshot", code);
        Assert.Contains("Read(allocationsSql + \";\\n\" + rootsSql, r =>", code);
        Assert.Contains("Read(ScopedStageHeadersSql + \";\\n\" + allocationsSql + \";\\n\" + rootsSql, r =>", code);
        Assert.Contains("snapshotHeaders: headers", code);
        Assert.Contains("ReadStageHeaders(r, snapshotHeaders, token, scoped: true);", code);
        Assert.Contains("stages.AddRange(snapshotHeaders.Where(stage => !stage.Rest));", code);
        Assert.Contains("snapshotHeaders.Count(stage => stage.Rest) > 1", code);
        Assert.Contains("if (transaction?.IsolationLevel == IsolationLevel.Snapshot)", code);
        var scoped = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerStages.ScopedRead.cs"));
        Assert.Contains("var (name, problem) = ReadDistributionParent(conn, tx, fullId, ct);", scoped);
        Assert.Contains("SELECT f.kind,f.stage_of,f.locked,o.archived,f.name", scoped);
        Assert.Contains("FullMutationProblemFromRow(reader)", scoped);
        Assert.DoesNotContain("FullMutationProblem(conn, tx, fullId, ct)", scoped);
        var safety = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerStages.Safety.cs"));
        Assert.Contains("FullMutationProblemFromRow(r.Read() ? r : null)", safety);
        Assert.Contains("WITH (UPDLOCK,HOLDLOCK)", safety);
        Assert.Contains("if (!r.NextResult())", code);
        Assert.Contains("if (reader.NextResult())", code);
        Assert.Contains("if (stages.Count > 0) Read(allocationsSql, ReadAllocations);", code);
        Assert.Contains("Read(rootsSql, ReadRoots);", code);
    }

    [Fact]
    public void LinkedCardMatchRetainsExactRootMembershipAndFallback()
    {
        var db = Path.Combine(AppResourceSource.AppDirectory(), "..", "GmcSmeta.Core", "Db");
        var handoff = File.ReadAllText(Path.Combine(db, "SqlLinkedFinancialGraph.ClientMoney.Handoff.cs"));
        Assert.Contains("actual.IsSameCompletedCheckpoint(Cursor)", handoff);
        Assert.Contains("roots.Count!=rows.Count || allocations.Any(a=>a.Keys.Any(id=>!roots.Contains(id)))", handoff);
        Assert.Contains("if(!roots.Remove(row.SrcId))return null;", handoff);
        Assert.Contains("if(!projection.Matches(row,sy,Text(S,sy,\"name\"),p,Text(P,p,\"name\"),Text(P,p,\"unit\"),Amount(V(source,P,p,\"qty\")),Amount(V(source,P,p,\"price\"))))return null;", handoff);
        var scoped = File.ReadAllText(Path.Combine(db, "SqlServerStages.ScopedRead.cs"));
        Assert.Contains("borrowed??Totals.ReadSelected(conn, selected, ct, tx, rehearsalSchema: 32)", scoped);
    }

    private static bool Previous(StageDistributionProjection projection, SqlServerStages.StageTableRow row,
        long systemId, string systemName, long sourceId, string name, string unit, decimal quantity, decimal price)
    {
        var expected = projection.Project(systemId, systemName, sourceId, name, unit, quantity, price);
        return row.SystemId == expected.SystemId && row.SystemName == expected.SystemName && row.Name == expected.Name &&
            row.Unit == expected.Unit && row.Qty == expected.Qty && row.Price == expected.Price && row.Rest == expected.Rest &&
            row.PerStage.SequenceEqual(expected.PerStage) && row.StageFormulas.SequenceEqual(expected.StageFormulas);
    }

    private static StageDistributionProjection Fixture(int stageCount, int count)
    {
        var stages = new SqlServerStages.StageInfo[stageCount];
        var quantities = new Dictionary<long, decimal>[stageCount];
        var formulas = new Dictionary<long, Dictionary<long, string>>();
        for (int i = 0; i < stageCount; i++)
        {
            var id = 100L + stageCount - i; // stage order is intentionally not ID order
            stages[i] = new(id, i + 1, false, "Stage", "Stage", null);
            quantities[i] = new();
            formulas[id] = new();
        }
        if (stageCount > 0)
            for (int i = 0; i < count; i++)
            {
                int index = i % stageCount;
                long id = i + 1L;
                quantities[index][id] = 2.123456m;
                if (i % 3 == 0) formulas[stages[index].Id][id] = "=2+0.123456";
            }
        return new(stages, quantities, formulas);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(20)]
    public void ArrayMatchHasExactProjectionParity(int stageCount)
    {
        var projection = Fixture(stageCount, 2);
        var row = projection.Project(3, "System", 1, "Position", "m", 1m, 123.45m);
        var variants = new List<SqlServerStages.StageTableRow>
        {
            row,
            row with { SystemId = 4 }, row with { SystemName = "Система" },
            row with { Name = "position" }, row with { Unit = "M" },
            row with { Qty = 0m }, row with { Price = 123.450001m },
            row with { Rest = row.Rest + 0.000001m },
            row with { PerStage = [.. row.PerStage, 0m] },
            row with { StageFormulas = row.StageFormulas.Append("").ToArray() }
        };
        if (stageCount > 0)
        {
            var changedQty = row.PerStage.ToArray();
            changedQty[0] += 0.000001m;
            var changedFormula = row.StageFormulas.ToArray();
            changedFormula[0] = "";
            variants.Add(row with { PerStage = changedQty });
            variants.Add(row with { PerStage = row.PerStage[..^1] });
            variants.Add(row with { StageFormulas = changedFormula });
            variants.Add(row with { StageFormulas = row.StageFormulas.ToArray()[..^1] });
            changedFormula = row.StageFormulas.ToArray();
            changedFormula[0] = null!;
            variants.Add(row with { StageFormulas = changedFormula });
            if (stageCount > 1)
            {
                var swappedQty = row.PerStage.ToArray();
                (swappedQty[0], swappedQty[1]) = (swappedQty[1], swappedQty[0]);
                variants.Add(row with { PerStage = swappedQty });
            }
        }
        for (int i = 0; i < variants.Count; i++)
        {
            var variant = variants[i];
            bool before = Previous(projection, variant, 3, "System", 1, "Position", "m", 1m, 123.45m);
            Assert.Equal(i == 0, before);
            Assert.Equal(before, projection.Matches(variant, 3, "System", 1, "Position", "m", 1m, 123.45m));
        }
        // Missing quantities and formulas are 0 and "", not null. The exact
        // negative remainder in the assigned row is retained above as well.
        var missing = projection.Project(3, "System", 99, "Position", "m", 1m, 123.45m);
        Assert.True(projection.Matches(missing, 3, "System", 99, "Position", "m", 1m, 123.45m));
        if (stageCount > 0)
        {
            var nullInsteadOfMissing = missing.StageFormulas.ToArray();
            nullInsteadOfMissing[0] = null!;
            Assert.False(projection.Matches(missing with { StageFormulas = nullInsteadOfMissing },
                3, "System", 99, "Position", "m", 1m, 123.45m));
        }
    }

    [Fact]
    public void GenericFormulaListAndNullArraysRetainPreviousContract()
    {
        var projection = Fixture(1, 1);
        var row = projection.Project(3, "System", 1, "Position", "m", 1m, 123.45m);
        var generic = row with { StageFormulas = new EnumeratedFormulas(row.StageFormulas.ToArray()) };
        Assert.True(Previous(projection, generic, 3, "System", 1, "Position", "m", 1m, 123.45m));
        Assert.True(projection.Matches(generic, 3, "System", 1, "Position", "m", 1m, 123.45m));
        // Array SequenceEqual uses the span overload: null quantities compare as empty.
        var nullQuantities = row with { PerStage = null! };
        Assert.False(Previous(projection, nullQuantities, 3, "System", 1, "Position", "m", 1m, 123.45m));
        Assert.False(projection.Matches(nullQuantities, 3, "System", 1, "Position", "m", 1m, 123.45m));
        foreach (var malformed in new[] { row with { StageFormulas = null! } })
        {
            Assert.Throws<ArgumentNullException>(() => Previous(projection, malformed, 3, "System", 1, "Position", "m", 1m, 123.45m));
            Assert.Throws<ArgumentNullException>(() => projection.Matches(malformed, 3, "System", 1, "Position", "m", 1m, 123.45m));
            var mismatch = malformed with { SystemId = 4 };
            Assert.False(Previous(projection, mismatch, 3, "System", 1, "Position", "m", 1m, 123.45m));
            Assert.False(projection.Matches(mismatch, 3, "System", 1, "Position", "m", 1m, 123.45m));
        }
    }

    private sealed class EnumeratedFormulas(string[] values) : IReadOnlyList<string>
    {
        public int Count => values.Length;
        public string this[int index] => throw new InvalidOperationException("Enumeration is the previous contract.");
        public IEnumerator<string> GetEnumerator() => ((IEnumerable<string>)values).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void NativeNullFormulaAndDecimalOverflowOrderAreNotNormalized()
    {
        SqlServerStages.StageInfo[] stages = [new(5, 1, false, "A", "A", null), new(1, 2, false, "B", "B", null)];
        Dictionary<long, decimal>[] quantities = [new() { [1] = decimal.MaxValue, [2] = 1m }, new()];
        var formulas = new Dictionary<long, Dictionary<long, string>> { [5] = new() { [2] = null! }, [1] = new() };
        var projection = new StageDistributionProjection(stages, quantities, formulas);
        var row = projection.Project(3, "System", 2, "Position", "m", 1m, 123.45m);
        Assert.Null(row.StageFormulas[0]);
        Assert.True(projection.Matches(row, 3, "System", 2, "Position", "m", 1m, 123.45m));
        Assert.False(projection.Matches(row with { StageFormulas = new[] { "", "" } }, 3, "System", 2, "Position", "m", 1m, 123.45m));
        // Project's summation overflow occurs before a mismatch is returned,
        // including a wrong length, metadata, or ordinary values.
        quantities[1][1] = 1m;
        Assert.Throws<OverflowException>(() => Previous(projection, row, 4, "Other", 1, "Other", "m", 1m, 123.45m));
        Assert.Throws<OverflowException>(() => projection.Matches(row, 4, "Other", 1, "Other", "m", 1m, 123.45m));
        quantities[1].Clear();
        Assert.Throws<OverflowException>(() => Previous(projection, row, 4, "Other", 1, "Other", "m", -1m, 123.45m));
        Assert.Throws<OverflowException>(() => projection.Matches(row, 4, "Other", 1, "Other", "m", -1m, 123.45m));
    }

    [Theory]
    [InlineData(300)]
    [InlineData(2500)]
    [InlineData(25000)]
    public void WarmMatchAvoidsProjectedRowsAndVectors(int count)
    {
        const int stageCount = 20;
        var projection = Fixture(stageCount, count);
        var rows = new SqlServerStages.StageTableRow[count];
        for (int i = 0; i < count; i++)
            rows[i] = projection.Project(3, "System", i + 1L, "Position", "m", 1m, 123.45m);
        int repeats = count > 10000 ? 4 : count > 1000 ? 8 : 16;
        (long Bytes, int Matched) Measure(bool previous, int iterations)
        {
            var matched = 0;
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < iterations; i++)
                foreach (var row in rows)
                    if (previous
                        ? Previous(projection, row, 3, "System", row.SrcId, "Position", "m", 1m, 123.45m)
                        : projection.Matches(row, 3, "System", row.SrcId, "Position", "m", 1m, 123.45m))
                        matched++;
            return (GC.GetAllocatedBytesForCurrentThread() - start, matched);
        }
        _ = Measure(true, 1);
        _ = Measure(false, 1);
        var before = Measure(true, repeats);
        var after = Measure(false, repeats);
        Assert.Equal(count * repeats, before.Matched);
        Assert.Equal(before.Matched, after.Matched);
        output.WriteLine($"{count} rows x {stageCount} stages, {repeats} repetitions, allocation {before.Bytes / repeats} -> {after.Bytes / repeats} bytes/distribution");
        Assert.True(after.Bytes < before.Bytes, $"Expected less allocation: {before.Bytes} -> {after.Bytes} bytes.");
    }
}
