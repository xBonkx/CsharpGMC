using GmcSmeta.Core.Db;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class StageProportionalTerminalTests
{
    [Fact]
    public void LinkedMoneyChangesWithoutLosingSourceIdentity()
    {
        var before = new SqlServerStages.StageSystemMoneyWitness(42, SqlWriteValue.From(null));
        var after = SqlServerStages.ProjectStageSystemMoneyWitness(before, 0m);
        Assert.Equal(42L, after.SourceId);
        Assert.Equal(SqlWriteValue.From(0d), after.Amount);
        Assert.NotEqual(before, after);
        Assert.NotEqual(after, after with { SourceId = 43 });
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0d)]
    [InlineData(17.00000123d)]
    public void UnlinkedSystemKeepsExactNativeAmount(double? native)
    {
        var before = new SqlServerStages.StageSystemMoneyWitness(null, SqlWriteValue.From(native));
        Assert.Equal(before, SqlServerStages.ProjectStageSystemMoneyWitness(before, null));
    }

    [Fact]
    public void MissingActualSourceAndUnplannedWriteBothFailClosed()
    {
        Assert.Throws<SqlWriteDependencyException>(() => SqlServerStages.ProjectStageSystemMoneyWitness(
            new(42, SqlWriteValue.From(0d)), null));
        Assert.Throws<SqlWriteDependencyException>(() => SqlServerStages.ProjectStageSystemMoneyWitness(
            new(null, SqlWriteValue.From(0d)), 10m));
    }

    [Fact]
    public void TerminalSystemProjectionProvesNativeLinksAndUntouchedAmounts()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "src", "GmcSmeta.Core", "Db");
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); !Directory.Exists(path); dir = dir.Parent!)
        {
            if (dir.Parent is null) throw new DirectoryNotFoundException("Repository sources not found.");
            path = Path.Combine(dir.FullName, "src", "GmcSmeta.Core", "Db");
        }

        var refresh = File.ReadAllText(Path.Combine(path, "SqlServerStages.MoneyRefresh.cs"));
        Assert.Contains("SELECT contract_id,id,stage_sys_src,smr_amount FROM dbo.systems", refresh);
        Assert.Contains("expectedSystem != ReadStageSystemMoneyWitness(reader, 2)", refresh);
        Assert.Contains("byStage.Value.Count", refresh);
        Assert.Contains("systems.Add(fullId, source ??", refresh);
        Assert.Contains("names + \",@full\"", refresh);
        var systemMoney = File.ReadAllText(Path.Combine(path, "SqlServerStages.SystemMoney.cs"));
        Assert.Contains("terminal?[fullId].Add(id, ReadStageSystemMoneyWitness(reader, 2));", systemMoney);
        var target = File.ReadAllText(Path.Combine(path, "SqlStageTargetCommand.cs"));
        Assert.Contains("terminal.Count != finance.Systems.Count", target);
        Assert.Contains("if (systems.TryGetValue(system.Id, out var amount))", target);
        Assert.Contains("amounts.TryGetValue(s.Id, out var amount)", target);
    }
}
