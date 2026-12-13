using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ActCommandPolicyTests
{
    [Fact]
    public void ChargesBoundariesAndModeArePreserved()
    {
        Assert.True(ActCommandPolicy.ValidCharges(null, 0m, 1_000_000_000_000m));
        Assert.False(ActCommandPolicy.ValidCharges(-0.01m, 0m, 0m));
        Assert.False(ActCommandPolicy.ValidCharges(0m, 1_000_000_000_001m, 0m));
        Assert.False(ActCommandPolicy.ValidCharges(0m, 0m, -1m));
        Assert.True(ActCommandPolicy.ChargesMatchMode("pos", null));
        Assert.False(ActCommandPolicy.ChargesMatchMode("pos", 0m));
        Assert.False(ActCommandPolicy.ChargesMatchMode("sum", null));
        Assert.True(ActCommandPolicy.ChargesMatchMode("sum", 0m));
        foreach (var mode in new[] { "", "sum", "pos", "percent", "systems" })
        {
            Assert.Equal(mode != "pos", ActCommandPolicy.CanEditCharge("Smr", mode, false));
            Assert.False(ActCommandPolicy.CanEditCharge("Smr", mode, true));
            Assert.True(ActCommandPolicy.CanEditCharge("Transport", mode, false));
            Assert.False(ActCommandPolicy.CanEditCharge("Transport", mode, true));
            Assert.True(ActCommandPolicy.CanEditCharge("Pnr", mode, false));
            Assert.True(ActCommandPolicy.CanEditCharge("Pnr", mode, true));
            Assert.False(ActCommandPolicy.CanEditCharge("unknown", mode, false));
        }
    }

    [Fact]
    public void BatchInputKeepsEmptyChargeOnlyAndRejectsDuplicateOrInvalidRows()
    {
        var empty = Array.Empty<(long, decimal)>();
        Assert.NotNull(ActCommandPolicy.BatchInputError(null, true));
        Assert.NotNull(ActCommandPolicy.BatchInputError(empty, false));
        Assert.Null(ActCommandPolicy.BatchInputError(empty, true));
        Assert.Null(ActCommandPolicy.BatchInputError(new[] { (1L, 0m), (2L, 1m) }, false));
        Assert.NotNull(ActCommandPolicy.BatchInputError(new[] { (1L, 1m), (1L, 2m) }, false));
        Assert.NotNull(ActCommandPolicy.BatchInputError(new[] { (0L, 1m) }, false));
        Assert.NotNull(ActCommandPolicy.BatchInputError(new[] { (1L, -0.000001m) }, false));
    }

    [Fact]
    public void FormulaPlanPreservesLiteralEditAndDependentOrder()
    {
        var lines = new Dictionary<long, (string, decimal)>
        {
            [1] = ("", 1m), [2] = ("=@1*2", 2m), [3] = ("=@2+1", 3m),
            [4] = ("=@1*0", 0m)
        };
        var result = ActCommandPolicy.PlanFormulaUpdates(lines,
            new HashSet<long> { 1, 2, 3, 4 }, 1, 3m, "=1+2");
        Assert.Equal(new[] { 1L, 2L, 3L }, result.Select(r => r.PositionId));
        Assert.Equal(new[] { 3m, 6m, 7m }, result.Select(r => r.Qty));
        Assert.Equal(new[] { "=1+2", "=@1*2", "=@2+1" }, result.Select(r => r.Formula));
        Assert.True(result[0].FromEdit);
        Assert.All(result.Skip(1), r => Assert.False(r.FromEdit));
    }

    [Fact]
    public void FormulaPlanRejectsCyclesAndForeignReferences()
    {
        var lines = new Dictionary<long, (string, decimal)> { [1] = ("", 1m), [2] = ("=@1", 1m) };
        var scope = new HashSet<long> { 1, 2 };
        Assert.Throws<InvalidOperationException>(() =>
            ActCommandPolicy.PlanFormulaUpdates(lines, scope, 1, 1m, "=@2"));
        Assert.Throws<InvalidOperationException>(() =>
            ActCommandPolicy.PlanFormulaUpdates(lines, scope, 1, 1m, "=@99"));
    }

    [Fact]
    public void DraftNormalizationPreservesClampOrderAndValidation()
    {
        var date = new DateTime(2026, 11, 29, 13, 30, 0);
        var result = ActCommandPolicy.NormalizeDraftHeader(" 2.1 ", date, date.AddDays(2),
            date.AddDays(1), 1m, 2m, 3m);
        Assert.Equal(("2.1", date.Date, date.Date, date.Date), result);
        Assert.Throws<ArgumentException>(() =>
            ActCommandPolicy.NormalizeDraftHeader(" ", date, date, date, 0m, 0m, 0m));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ActCommandPolicy.NormalizeDraftHeader("1", date, date, date, -1m, 0m, 0m));
    }
}
