using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class StageDistributionProjectionTests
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
}
