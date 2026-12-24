using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ClientTotalsBasisTests
{
    private static TagRules Rules(bool roundRows, bool vatTop)
    {
        using var table = new DataTable();
        table.Columns.Add("key", typeof(string)); table.Columns.Add("rules", typeof(string));
        table.Rows.Add("qa", "{\"round_rows\":" + (roundRows ? "true" : "false") +
            ",\"vat_top\":" + (vatTop ? "true" : "false") + "}");
        using var reader = table.CreateDataReader();
        return TagRules.Read(reader);
    }

    private static ContractTotals Canonical(TotalsContract contract, TagRules rules,
        TotalsSystem[] systems, IEnumerable<Totals.ClientRow> rows, int count) =>
        Totals.CalculateOne(rules, contract, systems,
            rows.Select(r => new TotalsPosition(r.SystemId, r.Qty, r.Price, r.WorkPrice, false, false)).ToArray(), count);

    [Theory]
    [InlineData("sum", false)]
    [InlineData("percent", false)]
    [InlineData("systems", false)]
    [InlineData("pos", false)]
    [InlineData("sum", true)]
    [InlineData("percent", true)]
    [InlineData("systems", true)]
    [InlineData("pos", true)]
    public void RepeatedSparseClientDeltaMatchesCanonical2500Rows(string mode, bool roundRows)
    {
        var rules = Rules(roundRows, roundRows);
        var contract = new TotalsContract(17, "kp", "qa", 22m, mode, 120m, 17.5m, 7m, 8m, 2.5m);
        TotalsSystem[] systems = [new(1, 7m), new(2, 11m)];
        var rows = Enumerable.Range(1, 2500).Select(i => new Totals.ClientRow(i, i % 2 + 1,
            i % 7 == 0 ? -1.25m : 2.5m, 1.005m + i / 100m, 0.125m)).ToArray();
        // Count includes components excluded from the canonical numeric contributions.
        const int count = 2600;
        var original = Canonical(contract, rules, systems, rows, count);
        var basis = Assert.IsType<Totals.ClientBasis>(Totals.ClientBasis.TryCreate(contract, roundRows, roundRows,
            18m, count, rows, original));
        Assert.True(basis.MatchesRoots(rows.Select(r => r.Id).ToHashSet()));
        var first = basis;
        for (var iteration = 0; iteration < 20; iteration++)
        {
            var a = iteration * 11;
            var b = rows.Length - 1 - iteration;
            var nextA = rows[a] with { Qty = -3.25m + iteration, Price = 3.005m };
            var nextB = rows[b] with { WorkPrice = 5.005m + iteration };
            var masks = new Dictionary<long, SqlPositionFeedFields> {
                [nextA.Id] = SqlPositionFeedFields.Quantity | SqlPositionFeedFields.SalePrice,
                [nextB.Id] = SqlPositionFeedFields.WorkPrice
            };
            var observed = new Dictionary<long, Totals.ClientRow> { [nextB.Id] = nextB, [nextA.Id] = nextA };
            basis = Assert.IsType<Totals.ClientBasis>(basis.TryAdvance(masks, observed, default));
            rows[a] = nextA; rows[b] = nextB;
            Assert.Equal(Canonical(contract, rules, systems, rows, count), basis.Document);
        }
        Assert.Equal(original, first.Document);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NativeReadbackDetectsUnaddressedBitsAndCarriesTypedInvisibleLiteral(bool roundRows)
    {
        const double lower=2.67499951d,upper=2.67500049d;
        Assert.Equal(Money.FromDouble(lower),Money.FromDouble(upper));
        var rules=Rules(roundRows,false);
        var contract=new TotalsContract(1,"kp","qa",0m,"pos",0m,0m,0m,0m);
        TotalsSystem[] systems=[new(1,0m)];
        var row=new Totals.ClientRow(1,1,1m,2.675m,0m) { Native=Totals.NativeClientValues.Read(1d,lower,null) };
        var canonical=Canonical(contract,rules,systems,[row],1);
        var basis=Assert.IsType<Totals.ClientBasis>(Totals.ClientBasis.TryCreate(contract,roundRows,false,0m,1,[row],canonical));
        Dictionary<long,Totals.ClientRow> Observed(Totals.ClientRow r) => new() { [1]=r };
        var quantity=new Dictionary<long,SqlPositionFeedFields> { [1]=SqlPositionFeedFields.Quantity };
        var sale=new Dictionary<long,SqlPositionFeedFields> { [1]=SqlPositionFeedFields.SalePrice };
        var changedQty=row with { Qty=2m,Native=Totals.NativeClientValues.Read(2d,lower,null) };
        Assert.NotNull(basis.TryAdvance(quantity,Observed(changedQty),default));
        Assert.Null(basis.TryAdvance(quantity,Observed(changedQty with { Native=Totals.NativeClientValues.Read(2d,upper,null) }),default));
        Assert.Null(basis.TryAdvance(quantity,Observed(changedQty with { Native=Totals.NativeClientValues.Read(2d,lower,0d) }),default));
        Assert.Null(basis.TryAdvance(quantity,Observed(changedQty with { Native=null }),default));

        var target=new SqlWriteTarget(SqlWriteEntity.Position,1,"price");
        var change=new SqlWriteChange(target,SqlWriteValue.From(lower),SqlWriteValue.From(upper));
        Assert.False(basis.TryProjectLiteral(change with { Expected=SqlWriteValue.From(upper) },row with { Native=null },out _));
        Assert.True(basis.TryProjectLiteral(change,row with { Native=null },out var nativeAfter));
        Assert.Equal(Totals.NativeClientValues.Read(1d,upper,null),nativeAfter.Native);
        var advanced=Assert.IsType<Totals.ClientBasis>(basis.TryAdvance(sale,Observed(nativeAfter),default));
        Assert.Same(canonical,advanced.Document); // current contract arithmetic stays intact
        Assert.False(advanced.MatchesRow(row));
        Assert.True(advanced.MatchesRow(nativeAfter));
        Assert.Null(advanced.TryAdvance(quantity,Observed(changedQty),default));
        Assert.NotNull(advanced.TryAdvance(quantity,Observed(changedQty with { Native=Totals.NativeClientValues.Read(2d,upper,null) }),default));
    }

    [Fact]
    public void SubcentContributionsRetainUnroundedEvidenceAcrossVisibleNoOp()
    {
        var contract = new TotalsContract(1, "kp", "qa", 0m, "pos", 0m, 0m, 0m, 0m);
        TotalsSystem[] systems = [new(1, 0m)];
        var rules = Rules(false, false);
        var row = new Totals.ClientRow(1, 1, 1m, 0.001m, 0.001m);
        var original = Canonical(contract, rules, systems, [row], 1);
        var basis = Totals.ClientBasis.TryCreate(contract, false, false, 0m, 1, [row], original)!;
        var fields = new Dictionary<long, SqlPositionFeedFields> { [1] = SqlPositionFeedFields.SalePrice | SqlPositionFeedFields.WorkPrice };
        var first = row with { Price = 0.004m, WorkPrice = 0.004m };
        var advanced = Assert.IsType<Totals.ClientBasis>(basis.TryAdvance(fields,
            new Dictionary<long, Totals.ClientRow> { [1] = first }, default));
        Assert.Same(original, advanced.Document);
        var second = first with { Price = 0.005m, WorkPrice = 0.005m };
        var final = Assert.IsType<Totals.ClientBasis>(advanced.TryAdvance(fields,
            new Dictionary<long, Totals.ClientRow> { [1] = second }, default));
        Assert.Equal(Canonical(contract, rules, systems, [second], 1), final.Document);
        Assert.Equal(0.01m, final.Document.Materials);
        Assert.Equal(0.01m, final.Document.Smr);
    }

    [Fact]
    public void UnexpectedFieldIdentityAndPrecisionFailureRemainDistinct()
    {
        var contract = new TotalsContract(1, "kp", "qa", 0m, "sum", 0m, 0m, 0m, 0m);
        TotalsSystem[] systems = [new(1, 0m)];
        var rules = Rules(false, false);
        var row = new Totals.ClientRow(1, 1, 1m, 1m, 1m);
        var canonical = Canonical(contract, rules, systems, [row], 1);
        var basis = Totals.ClientBasis.TryCreate(contract, false, false, 0m, 1, [row], canonical)!;
        var fields = new Dictionary<long, SqlPositionFeedFields> { [1] = SqlPositionFeedFields.SalePrice };
        Dictionary<long, Totals.ClientRow> Changed(Totals.ClientRow value) => new() { [1] = value };
        Assert.False(basis.MatchesChanges(fields, Changed(row with { WorkPrice = 2m }), default));
        Assert.False(basis.MatchesChanges(fields, Changed(row with { SystemId = 2 }), default));
        Assert.False(basis.MatchesChanges(fields, Changed(row with { Id = 2 }), default));
        Assert.False(basis.MatchesChanges(fields, new Dictionary<long, Totals.ClientRow>(), default));
        var highPrecision = row with { Price = 0.000000001m };
        Assert.True(basis.MatchesChanges(fields, Changed(highPrecision), default));
        Assert.Null(basis.TryAdvance(fields, Changed(highPrecision), default));
        var oversized = row with { Price = 1_000_000_000_001m };
        Assert.True(basis.MatchesChanges(fields, Changed(oversized), default));
        Assert.Null(basis.TryAdvance(fields, Changed(oversized), default));
        Assert.Null(Totals.ClientBasis.TryCreate(contract, false, false, 0m, 1, [highPrecision],
            Canonical(contract, rules, systems, [highPrecision], 1)));
        Assert.Null(Totals.ClientBasis.TryCreate(contract, false, false, 0m, 2, [row, row], canonical));
        Assert.Null(Totals.ClientBasis.TryCreate(contract, false, false, 0m, 1, [row], canonical with { Materials = 99m }));
        Assert.False(basis.MatchesRoots(new HashSet<long> { 2 }));
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => basis.TryAdvance(fields, Changed(row), cancel.Token));
    }
    [Theory]
    [InlineData("sum", false)]
    [InlineData("percent", false)]
    [InlineData("systems", false)]
    [InlineData("pos", false)]
    [InlineData("sum", true)]
    [InlineData("percent", true)]
    [InlineData("systems", true)]
    [InlineData("pos", true)]
    public void RepriceContractTermsReusesExactContributionsAndCanonicalModes(string mode, bool roundRows)
    {
        var rules = Rules(roundRows, roundRows);
        var contract = new TotalsContract(17, "kp", "qa", 22m, mode, 120m, 17.5m, 7m, 8m, 2.5m);
        TotalsSystem[] systems = [new(1, 7m), new(2, 11m)];
        var rows = Enumerable.Range(1, 2500).Select(i => new Totals.ClientRow(i, i % 2 + 1,
            i % 7 == 0 ? -1.25m : 2.5m, 1.005m + i / 100m, 0.125m)).ToArray();
        var canonical = Canonical(contract, rules, systems, rows, rows.Length);
        var basis = Assert.IsType<Totals.ClientBasis>(Totals.ClientBasis.TryCreate(contract, roundRows, roundRows,
            18m, rows.Length, rows, canonical));
        Assert.True(basis.MatchesTerms(mode, 8m, 7m, 120m, 17.5m));
        Assert.False(basis.MatchesTerms(mode, 9m, 7m, 120m, 17.5m));
        Assert.Null(basis.TryReprice("unknown", 8m, 7m, 120m, 17.5m));
        Assert.Same(basis, basis.TryReprice(mode, 8m, 7m, 120m, 17.5m));
        var next = contract with { Pnr = 55.125m, Transport = 77.5m, SmrAmount = 333m, SmrPercent = 7.25m };
        var repriced = Assert.IsType<Totals.ClientBasis>(basis.TryReprice(mode, next.Pnr, next.Transport,
            next.SmrAmount, next.SmrPercent));
        Assert.Equal(Canonical(next, rules, systems, rows, rows.Length), repriced.Document);
        Assert.True(repriced.MatchesTerms(mode, next.Pnr, next.Transport, next.SmrAmount, next.SmrPercent));
        var row = rows[0] with { Qty = 19m, WorkPrice = 7.225m };
        var advanced = Assert.IsType<Totals.ClientBasis>(repriced.TryAdvance(
            new Dictionary<long, SqlPositionFeedFields> { [row.Id] = SqlPositionFeedFields.Quantity | SqlPositionFeedFields.WorkPrice },
            new Dictionary<long, Totals.ClientRow> { [row.Id] = row }, default));
        rows[0] = row;
        Assert.Equal(Canonical(next, rules, systems, rows, rows.Length), advanced.Document);
        Assert.Equal(canonical, basis.Document);
    }

}
