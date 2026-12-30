using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateCellFormulaTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static readonly System.Text.RegularExpressions.Regex LegacyToken =
        new(@"\[(\d+)\]", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    // Independent copy of the pre-optimization parser. Compare both exact
    // dependency ordering and allocation in the same warmed managed process.
    private static IReadOnlyList<int> LegacyReferences(string? expression)
    {
        if (string.IsNullOrEmpty(expression)) return Array.Empty<int>();
        List<int>? references = null;
        HashSet<int>? seen = null;
        var count = 0;
        for (var match = LegacyToken.Match(expression); match.Success; match = match.NextMatch())
        {
            if (++count > NumberText.MaxNormalizedLength / 3) return Array.Empty<int>();
            if (!int.TryParse(match.Groups[1].ValueSpan, out var n) || n <= 0) continue;
            seen ??= new HashSet<int>();
            if (!seen.Add(n)) continue;
            references ??= new List<int>();
            references.Add(n);
        }
        return references is null ? Array.Empty<int>() : references.ToArray();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("=3+2")]
    [InlineData("=[3]+[1]+[3]+[0]+[0002]+[999999999999999999999]")]
    [InlineData("=[2147483647]+[2147483648]+[00000000001]+[1]")]
    [InlineData("=[١٢]+[１２]+[3]+[٠]+[0003]")]
    [InlineData("=[[1]] + [-2] + [+3] + [4 5] + [6]")]
    [InlineData("[1] [2] [3] [4] [5] [6] [7] [8] [9] [10] [11] [12] [13]")]
    [InlineData("[1] [2] [3] [4] [5] [6] [7] [8] [9] [10] [11] [12] [13] [14]")]
    [InlineData("[0][0][0][0][0][0][0][0][0][0][0][0][0][1]")]
    public void ReferenceSpansExactlyMatchPreviousParser(string? expression)
        => Assert.Equal(LegacyReferences(expression), EstimateCellFormula.References(expression));

    [Fact]
    public void MixedReferenceTokensMatchPreviousParserOnDeterministicCorpus()
    {
        var random = new Random(531);
        string[] tokens = ["[0]", "[01]", "[2147483647]", "[2147483648]", "[٣]", "[4]",
            "[４]", "[-1]", "[]", "[", "]", "abc", "[5]", "[6]", " + "];
        for (int i = 0; i < 1000; i++)
        {
            var expression = "=" + string.Concat(Enumerable.Range(0, random.Next(30))
                .Select(_ => tokens[random.Next(tokens.Length)]));
            Assert.Equal(LegacyReferences(expression), EstimateCellFormula.References(expression));
        }
    }

    [Fact]
    public void ReferenceSpansAllocateLessForWarmedEditorExpressions()
    {
        const int repeats = 2000;
        static (long Bytes, int Count) Measure(Func<string?, IReadOnlyList<int>> parse, string expression, int repeats)
        {
            for (int i = 0; i < 1000; i++) _ = parse(expression);
            var before = GC.GetAllocatedBytesForCurrentThread();
            int count = 0;
            for (int i = 0; i < repeats; i++) count += parse(expression).Count;
            return (GC.GetAllocatedBytesForCurrentThread() - before, count);
        }

        string[] expressions = ["=[3]+[1]+[3]+[0002]", "=" + string.Concat(Enumerable.Range(1, 13).Select(i => $"[{i}]")),
            "=" + string.Concat(Enumerable.Repeat("[1]", 14))];
        foreach (var expression in expressions)
        {
            var old = Measure(LegacyReferences, expression, repeats);
            var next = Measure(EstimateCellFormula.References, expression, repeats);
            Assert.Equal(old.Count, next.Count);
            Assert.True(next.Bytes < old.Bytes, $"legacy={old.Bytes}, candidate={next.Bytes}");
            output.WriteLine($"REFERENCE_ALLOC repeats={repeats} legacy_bytes={old.Bytes} candidate_bytes={next.Bytes}");
        }
    }

    // Exact previous Expand algorithm, with the same regex and numeric parser.
    private static string? LegacyExpand(string text, IReadOnlyDictionary<int, decimal> values)
    {
        var first = LegacyToken.Match(text);
        var count = 0;
        for (var match = first; match.Success; match = match.NextMatch())
            if (++count > NumberText.MaxNormalizedLength / 3) return null;
        var missing = false;
        var result = !first.Success ? text : LegacyToken.Replace(text, m =>
        {
            if (!int.TryParse(m.Groups[1].Value, out var n) || !values.TryGetValue(n, out var value))
            {
                missing = true;
                return m.Value;
            }
            return "(" + value.ToString("0.############################", System.Globalization.CultureInfo.InvariantCulture) + ")";
        });
        if (missing || NumberText.Parse(result) is not decimal) return null;
        return result;
    }

    private sealed class TracingPickValues : Dictionary<int, decimal>, IReadOnlyDictionary<int, decimal>
    {
        public List<int> Lookups { get; } = new();
        bool IReadOnlyDictionary<int, decimal>.TryGetValue(int key, out decimal value)
        {
            Lookups.Add(key);
            return base.TryGetValue(key, out value);
        }
    }

    [Theory]
    [InlineData("=2+3")]
    [InlineData("")]
    [InlineData("=[2]*2-[1]+[0002]")]
    [InlineData("=[2]+[99]+[1]")]
    [InlineData("=[0]+[1]+[2147483648]+[2]")]
    [InlineData("=[١٢]+[１２]+[1]+[2]")]
    [InlineData("=[3]/0")]
    [InlineData("=[[1]] + [-2] + [+3] + [4 5] + [2]")]
    [InlineData("=[1]+[2]+[1]+[2]+[1]+[2]+[1]+[2]+[1]+[2]+[1]+[2]+[1]")]
    [InlineData("=[1]+[2]+[1]+[2]+[1]+[2]+[1]+[2]+[1]+[2]+[1]+[2]+[1]+[2147483648]")]
    public void ExpansionCountPassPreservesLegacyOutputAndLookups(string text)
    {
        TracingPickValues oldValues = new() { [0] = 0m, [1] = 0.125m, [2] = 2m, [3] = -3m };
        TracingPickValues nextValues = new() { [0] = 0m, [1] = 0.125m, [2] = 2m, [3] = -3m };
        Assert.Equal(LegacyExpand(text, oldValues), EstimateCellFormula.Expand(text, nextValues));
        Assert.Equal(oldValues.Lookups, nextValues.Lookups);
        if (text.EndsWith("+[2147483648]", StringComparison.Ordinal)) Assert.Empty(nextValues.Lookups);
    }

    [Fact]
    public void ExpansionCountPassPreservesRuntimeNullRejection()
    {
        var values = new Dictionary<int, decimal>();
        var old = Assert.Throws<ArgumentNullException>(() => LegacyExpand(null!, values));
        var next = Assert.Throws<ArgumentNullException>(() => EstimateCellFormula.Expand(null!, values));
        Assert.Equal(old.ParamName, next.ParamName);
    }

    [Fact]
    public void ExpansionCountPassReducesWarmedAllocations()
    {
        const int repeats = 2000;
        static (long Bytes, int Length) Measure(Func<string, string?> expand, string expression, int repeats)
        {
            for (int i = 0; i < 1000; i++) _ = expand(expression);
            var before = GC.GetAllocatedBytesForCurrentThread();
            int length = 0;
            for (int i = 0; i < repeats; i++) length += expand(expression)?.Length ?? 0;
            return (GC.GetAllocatedBytesForCurrentThread() - before, length);
        }

        var values = new Dictionary<int, decimal> { [1] = 1m, [2] = 2m };
        string[] expressions = ["=[1]+[2]+[1]+[2]", "=" + string.Join("+", Enumerable.Repeat("[1]", 13)),
            "=" + string.Join("+", Enumerable.Repeat("[1]", 14))];
        foreach (var expression in expressions)
        {
            var old = Measure(text => LegacyExpand(text, values), expression, repeats);
            var next = Measure(text => EstimateCellFormula.Expand(text, values), expression, repeats);
            Assert.Equal(old.Length, next.Length);
            Assert.True(next.Bytes < old.Bytes, $"legacy={old.Bytes}, candidate={next.Bytes}");
            output.WriteLine($"EXPAND_ALLOC repeats={repeats} legacy_bytes={old.Bytes} candidate_bytes={next.Bytes}");
        }
    }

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
