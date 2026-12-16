using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateCellFormulaTests
{
    [Fact]
    public void PickedNumbersBecomePersistableArithmeticNotOnlyResult()
    {
        var values = new Dictionary<int, decimal> { [1] = 12.5m, [2] = 3m };
        var expanded = EstimateCellFormula.Expand("=[1]*2-[2]", values);
        Assert.Equal("=(12.5)*2-(3)", expanded);
        Assert.Equal(22m, GmcSmeta.Core.NumberText.Parse(expanded));
        Assert.Equal(expanded, GmcSmeta.Core.NumberText.FormulaText(expanded));
        Assert.Equal(new[] { 1, 2 }, EstimateCellFormula.References("=[1]+[2]-[1]"));
        Assert.Null(EstimateCellFormula.Expand("=[1]+[3]", values));
        Assert.Null(EstimateCellFormula.Expand("=[1]/0", values));
    }

    [Fact]
    public void NormalizedFortyCharacterFormulaKeepsNumberedPickOrderAndRepeats()
    {
        const string text = "== + [2] + [1] + [2] + [1] + [2] + [1] + [2] + [1] + [2] + [1] ₽";
        const string expanded = "== + (2) + (1) + (2) + (1) + (2) + (1) + (2) + (1) + (2) + (1) ₽";
        var values = new Dictionary<int, decimal> { [1] = 1, [2] = 2 };
        Assert.Equal(40, NumberText.Normalize(expanded).Length);
        Assert.Equal(new[] { 2, 1 }, EstimateCellFormula.References(text));
        Assert.Equal(expanded, EstimateCellFormula.ResolveInput(text, values, stage: false).Input);
        Assert.Equal(expanded, EstimateCellFormula.ResolveCommit(text, values,
            "rev", "rev", conflict: false, pendingWrites: 0, stage: false).Input);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OversizedNumberedFormulaDoesNotReturnAPartialReferenceList(bool repeated)
    {
        Assert.Empty(EstimateCellFormula.References(OversizedFormula(repeated)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OversizedNumberedFormulaIsRejectedBeforeLookingUpAnyValues(bool repeated)
    {
        var values = new CountingPickValues();
        var text = OversizedFormula(repeated);
        var resolved = EstimateCellFormula.ResolveInput(text, values, stage: false);
        Assert.Null(resolved.Input);
        Assert.NotEmpty(resolved.Error!);
        Assert.Equal(0, values.Lookups);
    }

    private static string OversizedFormula(bool repeated) => "=" +
        string.Join("+", Enumerable.Range(1, 100_000).Select(i => repeated ? "[1]" : $"[{i}]"));

    private sealed class CountingPickValues : Dictionary<int, decimal>, IReadOnlyDictionary<int, decimal>
    {
        public int Lookups { get; private set; }

        bool IReadOnlyDictionary<int, decimal>.TryGetValue(int key, out decimal value)
        {
            Lookups++;
            value = 0;
            return true;
        }
    }

    [Theory]
    [InlineData("=1,25", false, "=(1.25)")]
    [InlineData("=[1]+[2]", false, "=(0.125)+(2)")]
    [InlineData("=[1]+[2]", true, "=(0.125)+(2)")]
    [InlineData("=0", true, "=0")]
    [InlineData("=1-1", true, null)]
    [InlineData("=0.0000001", true, "=0.0000001")]
    [InlineData("=0.0000001*1", true, null)]
    [InlineData("=1/0", false, null)]
    [InlineData("=[3]", false, null)]
    [InlineData("=-1", true, null)]
    public void ResolvedInputPreservesArithmeticAndStageBoundary(string text, bool stage, string? expected)
    {
        var values = new Dictionary<int, decimal> { [1] = 0.125m, [2] = 2m };
        Assert.Equal(expected, EstimateCellFormula.ResolveInput(text, values, stage).Input);
    }

    [Fact]
    public void StageFormulaRejectsMismatchAndZeroBeforeOpeningDatabase()
    {
        var mismatch = GmcSmeta.Core.Db.SqlServerStages.SetStageQty("not a connection", 1, 2, 5m,
            "rev", qtyFormula: "=2+2");
        Assert.False(mismatch.Saved);
        var zero = GmcSmeta.Core.Db.SqlServerStages.SetStageQty("not a connection", 1, 2, 0m,
            "rev", qtyFormula: "=2-2");
        Assert.False(zero.Saved);
    }

    [Fact]
    public void StoredExpressionReopensAndOtherFieldsAreNotConfused()
    {
        Assert.Equal("=2*3", EstimateCellFormula.Read("{\"qty\":\"=2*3\",\"price\":\"=4+5\"}", "qty"));
        Assert.Equal("=4+5", EstimateCellFormula.Read("{\"qty\":\"=2*3\",\"price\":\"=4+5\"}", "price"));
        Assert.Equal("", EstimateCellFormula.Read("broken", "qty"));
        Assert.Equal("", EstimateCellFormula.Read("{}", "qty"));
    }
}
