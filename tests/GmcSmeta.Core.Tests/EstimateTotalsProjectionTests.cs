using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateTotalsProjectionTests
{
    [Theory]
    [InlineData("main", "sum", "smr", true)]
    [InlineData("dop", "percent", "trans", true)]
    [InlineData("kp", "systems", "pnr", false)]
    [InlineData("kp", "pos", "trans", false)]
    public void LinkedArticlePreviewMatchesFullSelectedDocumentButNotAnUnprovenGroup(
        string kind, string mode, string key, bool vatTop)
    {
        using var tags = new DataTable();
        tags.Columns.Add("key", typeof(string)); tags.Columns.Add("rules", typeof(string));
        tags.Rows.Add("test", vatTop ? "{\"vat_top\":true}" : "{}");
        using var reader = tags.CreateDataReader();
        var rules = TagRules.Read(reader);
        var contract = new TotalsContract(15, kind, "test", 20m, mode, 11m, 4m, 10m, 7m, 3.5m);
        CostTotalsData Full(TotalsContract c)
        {
            var amounts = Totals.CalculateOne(rules, c, [new(5, 23m)], [new(5, 3m, 25.225m, 1.53m, false, false)], 1);
            return SqlServerCostTotals.ProjectTotals(new(12m, 0m, 4m, 0m, 0m, 0m, amounts.Materials, amounts.Smr),
                amounts, 0, vatTop, false, mode == "sum", 0m, c.Pnr, 0m, c.Transport, 0m, 0m, 0m);
        }
        var shown = Full(contract);
        var before = SqlWriteValue.From((double)(key == "smr" ? contract.SmrAmount : key == "pnr" ? contract.Pnr : contract.Transport));
        var after = key switch { "smr" => contract with { SmrAmount = 20.125m },
            "pnr" => contract with { Pnr = 20.125m }, _ => contract with { Transport = 20.125m } };
        Assert.True(shown.MatchesShownArticle(key, "sell", before));
        Assert.True(shown.PreviewLine(key, "sell", 20.125m).SameTotals(Full(after)));
        Assert.False(shown.MatchesShownArticle(key, "sell", SqlWriteValue.From(40d)));
        Assert.False((shown with { Total = shown.Total + .01m }).MatchesShownArticle(key, "sell", before));
        Assert.False((shown with { Vat = shown.Vat + .01m }).MatchesShownArticle(key, "sell", before));
        Assert.True(shown.MatchesShownArticle("other", "cost", SqlWriteValue.From(null)));
        Assert.False(shown.MatchesShownArticle("absent", "sell", before));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MixedOrdinaryKpInputsMatchFullNetVatAndPayableWithoutChangingOtherRows(bool vatTop)
    {
        using var tags = new DataTable(); tags.Columns.Add("key"); tags.Columns.Add("rules");
        tags.Rows.Add("test", vatTop ? "{\"vat_top\":true}" : "{}");
        using var reader = tags.CreateDataReader(); var rules = TagRules.Read(reader);
        var c = new TotalsContract(15, "kp", "test", 20m, "sum", 11m, 0m, 10m, 7m, 3.5m);
        CostTotalsData Full(TotalsContract contract, decimal transportCost)
        {
            var result = Totals.CalculateOne(rules, contract, [new(5, 23m)], [new(5, 3m, 25.225m, 1.53m, false, false)], 1);
            return SqlServerCostTotals.ProjectTotals(new(12m, 0m, 4m, 0m, 0m, 0m, result.Materials, result.Smr),
                result, 0, vatTop, false, true, 5m, contract.Pnr, transportCost, contract.Transport, 0m, 0m, 19m);
        }
        var shown = Full(c, 9.7m);
        var combined = shown.PreviewLine("trans", "cost", 12.875m).PreviewLine("pnr", "sell", null)
            .PreviewLine("trans", "sell", 23.125m).PreviewLine("smr", "sell", 52.135m);
        Assert.True(combined.SameTotals(Full(c with { Pnr = 0m, Transport = 23.125m, SmrAmount = 52.135m }, 12.875m)));
        Assert.True(shown.SameTotals(Full(c, 9.7m)));
    }

    [Fact]
    public void PendingTransportPreservesOtherArticlesAndRecalculatesVatAndDiscount()
    {
        var snapshot = new CostTotalsData(
            new[] { new CostTotalsLine("mat", "Материалы", 80m, 100m, false, false),
                new CostTotalsLine("trans", "Транспорт", 15m, 20m, true, true) },
            0, true, 20m, 24m, 129.60m, false, false) { DiscountPercent = 10m };

        var preview = snapshot.PreviewLine("trans", "cost", 0m).PreviewLine("trans", "sell", 50m);

        Assert.Equal(snapshot.Lines[0], preview.Lines[0]);
        Assert.Null(preview.Lines[1].Cost);
        Assert.Equal(50m, preview.Lines[1].Sell);
        Assert.Equal(30m, preview.Vat);
        Assert.Equal(162m, preview.Total);
        Assert.Equal(20m, snapshot.Lines[1].Sell);
        Assert.Equal((80m, 150m), preview.ArticleSubtotals());

        // Synthetic decimal precision boundary: the two half-kopeck
        // non-position articles must be combined before adding the large
        // derived material subtotal, exactly as CostSummaryAmounts does.
        const decimal large = 100000000000000000000000000m;
        var boundary = snapshot with
        {
            Lines = [
                new("mat", "Материалы", large, 100m, false, false),
                new("smr", "СМР", 0m, 10m, false, false),
                new("pnr", "ПНР", 0.005m, 7m, true, true),
                new("trans", "Транспорт", 0.005m, 5m, true, true),
                new("consumables", "Расходные", null, null, true, false),
                new("other", "Прочие", null, null, true, false),
                new("reserve", "Резерв", null, null, true, false)
            ]
        };
        var canonical = new CostSummaryAmounts(large, 100m, 0m, 10m, 0.010m, 12m, 100m, 10m);
        Assert.Equal(large + 0.01m, boundary.ArticleSubtotals().Cost);
        Assert.Equal((canonical.TotalCost, canonical.DocumentSell), boundary.ArticleSubtotals());
        Assert.Equal((large, 122m), boundary.PreviewLine("pnr", "cost", null)
            .PreviewLine("trans", "cost", null).ArticleSubtotals());
    }

    [Fact]
    public void SameTotalsComparesFiguresNotLineBuffers()
    {
        CostTotalsData Figures(decimal work) => new(
            new[] { new CostTotalsLine("mat", "Материалы", 80m, 100m, false, false),
                new CostTotalsLine("smr", "СМР (монтаж)", work, 50m, false, true),
                new CostTotalsLine("pnr", "ПНР (пусконаладка)", null, 7m, true, true) },
            2, true, 20m, 31.40m, 188.40m, false, true) { DiscountPercent = 5m };
        var shown = Figures(80m);
        // The record ties equality to the line buffer, so a fresh read never equals it.
        Assert.NotEqual(shown, Figures(80m));
        Assert.True(shown.SameTotals(Figures(80.00m)));
        Assert.False(shown.SameTotals(null));
        foreach (var changed in new[]
        {
            Figures(81m), shown with { NoCost = 0 }, shown with { VatTop = false }, shown with { VatRate = 18m },
            shown with { Vat = 30m }, shown with { Total = 189m }, shown with { Locked = true },
            shown with { SmrEditable = false }, shown with { DiscountPercent = 4m },
            shown with
            {
                Lines = shown.Lines.Select((line, index) => index == 0
                    ? line with { Name = "Материалы и оборудование" } : line).ToArray()
            },
            shown with
            {
                Lines = shown.Lines.Select((line, index) => index == 2
                    ? line with { CostEditable = false, Cost = 0.5m } : line).ToArray()
            }
        })
            Assert.False(shown.SameTotals(changed));
    }

    [Theory]
    [InlineData(false, "sum")]
    [InlineData(false, "percent")]
    [InlineData(false, "systems")]
    [InlineData(false, "pos")]
    [InlineData(true, "sum")]
    [InlineData(true, "percent")]
    [InlineData(true, "systems")]
    [InlineData(true, "pos")]
    public void LargeProjectionPreservesMoneyAndCounts(bool roundRows, string mode)
    {
        using var table = new DataTable();
        table.Columns.Add("key", typeof(string));
        table.Columns.Add("rules", typeof(string));
        table.Rows.Add("qa", roundRows ? "{\"round_rows\":true,\"vat_top\":true}" : "{}");
        using var reader = table.CreateDataReader();
        var rules = TagRules.Read(reader);
        var contract = new TotalsContract(17, "main", "qa", 22m, mode, 12m, 10m, 5m, 7m, 2.5m);
        var systems = new[] { new TotalsSystem(20, 3m), new TotalsSystem(10, 7m), new TotalsSystem(30, 11m) };
        var rows = new List<TotalsPosition>(25000);
        for (var i = 0; i < 5000; i++)
        {
            rows.Add(new TotalsPosition(20, 1m, 1.005m, 0.125m, false, false));
            rows.Add(new TotalsPosition(10, -1m, 0.004m, 0.005m, false, false));
            rows.Add(new TotalsPosition(20, 1m, 999m, 999m, false, true));
            rows.Add(new TotalsPosition(10, 1m, 999m, 999m, true, false));
            rows.Add(new TotalsPosition(999, 1m, 999m, 999m, false, false));
        }
        var actual = Totals.CalculateOne(rules, contract, systems, rows, rows.Count);
        var materials = roundRows ? 5050m : 5005m;
        var smr = mode switch
        {
            "percent" => materials / 10m,
            "systems" => 21m,
            "pos" => 600m,
            _ => 12m,
        };
        var net = materials + smr + 12m;
        var vatTop = decimal.Round(net * 0.22m, 2, MidpointRounding.AwayFromZero);
        var gross = roundRows ? net + vatTop : net;
        var discount = decimal.Round(gross * 0.025m, 2, MidpointRounding.AwayFromZero);
        var payable = gross - discount;
        var vat = roundRows ? vatTop : payable * 22m / 122m;
        Assert.Equal(new ContractTotals(17, "main", "qa", 22m, materials, smr, net, payable,
            vat, 25000, 5m, 7m, 2.5m, discount), actual);
    }

    [Fact]
    public void EmptyProjectionPreservesFixedExpensesAndSystemSmr()
    {
        var contract = new TotalsContract(1, "main", "", 0m, "systems", 0m, 0m, 5m, 7m);
        var total = Totals.CalculateOne(new TagRules(), contract,
            new[] { new TotalsSystem(7, 3m) }, Array.Empty<TotalsPosition>(), 0);
        Assert.Equal(0m, total.Materials);
        Assert.Equal(3m, total.Smr);
        Assert.Equal(15m, total.Total);
        Assert.Equal(0, total.Positions);
    }
    [Theory]
    [InlineData(false, "sum")]
    [InlineData(false, "percent")]
    [InlineData(false, "systems")]
    [InlineData(false, "pos")]
    [InlineData(true, "sum")]
    [InlineData(true, "percent")]
    [InlineData(true, "systems")]
    [InlineData(true, "pos")]
    public void ScopedFinancialProjectionUsesCanonicalClientTotalsForEveryMode(bool vatTop, string mode)
    {
        using var table = new DataTable();
        table.Columns.Add("key", typeof(string)); table.Columns.Add("rules", typeof(string));
        table.Rows.Add("qa", vatTop ? "{\"round_rows\":true,\"vat_top\":true}" : "{}");
        using var reader = table.CreateDataReader();
        var rules = TagRules.Read(reader);
        var contract = new TotalsContract(17, "kp", "qa", 22m, mode, 12m, 10m, 5m, 7m, 2.5m);
        var systems = new[] { new TotalsSystem(20, 3m) };
        var original = Totals.CalculateOne(rules, contract, systems,
            [new(20, 2m, 1.005m, 0.125m, false, false)], 1);
        var observed = Totals.CalculateOne(rules, contract, systems,
            [new(20, 7m, 2.015m, 0.55m, false, false)], 1);
        var before = SqlServerCostTotals.ProjectTotals(
            new CostSummaryAmounts(80m, 0m, 90m, 0m, 15m, 12m, original.Materials, original.Smr),
            original, 1, vatTop, false, mode == "sum", 2m, 7m, 3m, 5m, 4m, 0m, 6m);
        var amounts = new CostSummaryAmounts(123.456m, 17m, 234.567m, 40m, 15m, 12m,
            observed.Materials, observed.Smr);
        Assert.True(SqlFinancialArticleSnapshot.SameClientContext(original, observed));
        Assert.False(SqlFinancialArticleSnapshot.SameClientContext(original, observed with { Positions = 2 }));
        Assert.False(SqlFinancialArticleSnapshot.SameClientContext(original, observed with { DiscountPercent = 3m }));
        Assert.False(SqlFinancialArticleSnapshot.SameClientContext(original, observed with { Transport = 6m }));
        var next = SqlServerCostTotals.ApplyFinancialAmounts(before, amounts, observed, 0);
        Assert.Equal(observed.Materials, next.Lines[0].Sell);
        Assert.Equal(observed.Smr, next.Lines[1].Sell);
        Assert.Equal(amounts.MaterialCost, next.Lines[0].Cost);
        Assert.Equal(amounts.WorkCost, next.Lines[1].Cost);
        Assert.Equal(amounts.TotalCost, next.Lines.Sum(line => line.Cost ?? 0m));
        // A separate round of each derived article would turn 373.023 into
        // 373.03, while Summary displays the unrounded sum as 373.02.
        Assert.Equal("373,02", Money.Format(amounts.TotalCost));
        Assert.Equal(Money.Format(amounts.TotalCost), Money.Format(next.Lines.Sum(line => line.Cost ?? 0m)));
        Assert.Equal(observed.Total, next.Total);
        Assert.Equal(vatTop ? decimal.Round(observed.Vat, 2) : 0m, next.Vat);
        Assert.Equal(observed.DiscountPercent, next.DiscountPercent);
        Assert.Equal(before.Lines.Skip(2), next.Lines.Skip(2));
        Assert.Equal(before.SmrEditable, next.SmrEditable);
        Assert.Equal(0, next.NoCost);
        Assert.Same(next, SqlServerCostTotals.ApplyFinancialAmounts(next, amounts, observed, 0));
        var countOnly = SqlServerCostTotals.ApplyFinancialAmounts(next, amounts, observed, 1);
        Assert.Same(next.Lines, countOnly.Lines);
        Assert.Equal(1, countOnly.NoCost);
        var materialOnly = SqlServerCostTotals.ApplyFinancialAmounts(next,
            amounts with { MaterialCost = amounts.MaterialCost + 1m }, observed, 0);
        Assert.NotSame(next.Lines, materialOnly.Lines);
        Assert.NotSame(next.Lines[0], materialOnly.Lines[0]);
        Assert.Same(next.Lines[1], materialOnly.Lines[1]);
        Assert.Equal(next.Lines[0].Cost + 1m, materialOnly.Lines[0].Cost);
        for (var i = 2; i < next.Lines.Count; i++)
            Assert.Same(next.Lines[i], materialOnly.Lines[i]);

        // Mixed actual/plan prices (including an actual zero), correction,
        // components and fractional common costs must use the same subtotal
        // in Summary and Totals. Preserve the canonical document sale rather
        // than substituting the position-based retail subtotal.
        CostSummaryRow Raw(long id, decimal qty, decimal? fact, decimal? plan, decimal workCost,
            decimal workSell, decimal componentCost) =>
            new(id, 20, "Позиция " + id, "шт", qty, "", componentCost, 0m, 0m, 0m,
                false, false, false, false, SqlServerCostSummary.EffectiveUnitCost(fact, plan),
                2.015m, workCost, workSell, fact.HasValue, plan, componentCost != 0m, false,
                FactPrice: fact) { ComponentCost = componentCost };
        var mixedRows = SqlServerCostSummary.FinalizeRows([
            Raw(1, 1m, 0m, 123.456m, 1.005m, 4m, 0.01m),
            Raw(2, 2m, 20.125m, 999m, 2.125m, 3m, 0m),
            Raw(3, -2m, null, 5.555m, 0.005m, 2m, 0m)]);
        var mixedDocument = Totals.CalculateOne(rules, contract, systems,
            mixedRows.Select(r => new TotalsPosition(20, r.Qty, r.UPrice, r.UWsell ?? 0m, false, false)).ToArray(), 3);
        var extras = new List<(string Name, decimal Cost, decimal Sell, string Kind)>
        {
            ("Куплено вне КП", 0.006m, 0m, "mat"),
            ("Прочие затраты на монтаж", 0.006m, 0m, "works"),
        };
        var notes = new List<string>();
        CostArticleProjection.Append(extras, notes, 2m, 7m, 3m, 5m, 4m, null, 6m);
        var mixed = new CostSummaryData([(20L, "Система", false)], mixedRows, extras, notes, mixedDocument.Smr)
            { DocumentTotals = mixedDocument };
        var mixedAmounts = mixed.Amounts;
        Assert.Equal(0m, mixedRows[0].UCost);
        Assert.Equal(20.125m, mixedRows[1].UCost);
        Assert.Equal(5.555m, mixedRows[2].UCost);
        Assert.Equal(29.156m, mixedAmounts.MaterialCost);
        Assert.Equal(5.246m, mixedAmounts.WorkCost);
        Assert.Equal(49.402m, mixedAmounts.TotalCost);
        var projected = SqlServerCostTotals.ApplyFinancialAmounts(before, mixedAmounts, mixedDocument, 0);
        // Compare with the real full-reader projection, not a second hand-built
        // seven-line model. Also cover main/dop and the form-specific rounding
        // rules with fractional articles and explicit NULL/zero display policy.
        var full = SqlServerCostTotals.ProjectTotals(mixedAmounts, mixedDocument, 0,
            vatTop, false, mode == "sum", 2m, 7m, 3m, 5m, 4m, 0m, 6m);
        Assert.Equal(full.Lines.ToArray(), projected.Lines.ToArray());
        Assert.Equal(full.Total, projected.Total);
        Assert.Equal(full.Vat, projected.Vat);
        Assert.Equal(full.DiscountPercent, projected.DiscountPercent);
        Assert.Null(full.Lines.Single(l => l.Key == "other").Cost);
        Assert.Equal(mixedAmounts.TotalCost, full.Lines.Sum(line => line.Cost ?? 0m));
        Assert.Equal((mixedAmounts.TotalCost, mixedAmounts.DocumentSell), full.ArticleSubtotals());
        Assert.Equal(full.ArticleSubtotals(), projected.ArticleSubtotals());
        Assert.Equal(mixedDocument.Net, full.Lines.Sum(line => line.Sell ?? 0m));
        Assert.Equal(mixedAmounts.TotalCost, projected.Lines.Sum(line => line.Cost ?? 0m));
        Assert.Equal(mixedAmounts.DocumentSell, projected.Lines.Sum(line => line.Sell ?? 0m));
        Assert.Equal(mixedDocument.Total, projected.Total);
        Assert.Equal("49,40", Money.Format(projected.Lines.Sum(line => line.Cost ?? 0m)));
        var grid = CostSummaryPresentation.Build(mixed);
        var total = Assert.Single(grid.Where(row => row.IsTotal));
        Assert.Equal(mixedAmounts.TotalCost, total.TotalCost);
        Assert.Equal(mixedAmounts.PositionSell, total.TotalSell);
        Assert.DoesNotContain(CostSummaryPresentation.Filter(grid, 20, null, false), row => row.IsTotal);
        Assert.Equal(mixedAmounts.TotalCost, total.TotalCost);

        foreach (var kind in new[] { "main", "dop" })
        {
            var legalDocument = Totals.CalculateOne(rules, contract with { Kind = kind }, systems,
                mixedRows.Select(r => new TotalsPosition(20, r.Qty, r.UPrice, r.UWsell ?? 0m, false, false)).ToArray(), 3);
            var legal = mixed with { DocumentTotals = legalDocument, SmrContract = legalDocument.Smr };
            var legalAmounts = legal.Amounts;
            var legalFull = SqlServerCostTotals.ProjectTotals(legalAmounts, legalDocument, 0,
                vatTop, true, false, 2m, 7m, 3m, 5m, 4m, 0m, 6m);
            Assert.Equal(legalAmounts.TotalCost, legalFull.Lines.Sum(line => line.Cost ?? 0m));
            Assert.Equal((legalAmounts.TotalCost, legalAmounts.DocumentSell), legalFull.ArticleSubtotals());
            Assert.Equal(legalAmounts.DocumentSell, legalFull.Lines.Sum(line => line.Sell ?? 0m));
            Assert.Equal(legalDocument.Net, legalAmounts.DocumentSell);
            Assert.Equal(legalDocument.Total, legalFull.Total);
            Assert.Equal(legalAmounts.Margin,
                legalFull.Lines.Sum(line => line.Sell ?? 0m) - legalFull.Lines.Sum(line => line.Cost ?? 0m));
            Assert.All(legalFull.Lines, line => Assert.False(line.SellEditable));
            Assert.True(legalFull.Lines.Single(line => line.Key == "trans").CostEditable);
        }
    }


    [Theory]
    [InlineData("{\"round_rows\":false}", false, false)]
    [InlineData("{}", null, false)]
    [InlineData(null, null, false)]
    [InlineData("broken", null, false)]
    [InlineData("{\"round_rows\":\"false\"}", null, false)]
    [InlineData("{\"round_rows\":false,\"round_rows\":true}", null, true)]
    public void MixedRowRoundingEvidencePreservesContractAndInverse(string? json, bool? explicitRule, bool effective)
    {
        using var table = new DataTable();
        table.Columns.Add("key", typeof(string)); table.Columns.Add("rules", typeof(string));
        table.Rows.Add("qa", (object?)json ?? DBNull.Value);
        using var reader = table.CreateDataReader();
        var rules = TagRules.Read(reader);
        var decision = rules.RowRounding("qa");
        Assert.Equal(explicitRule, decision.Explicit);
        Assert.Equal(effective, decision.Effective);
        // Unknown does not grant the explicitly-false native-cents display
        // capability, even where the historical aggregate rule is false.
        Assert.Equal(explicitRule is false,
            OrdinarySaleEvidence.Capture(17, 7, 1, decision.Explicit, 1d, 1.005d) is not null);

        foreach (var mode in new[] { "sum", "pos", "percent", "systems" })
        {
            var contract = new TotalsContract(17, "kp", "qa", 22m, mode, 11m, 13m, 5m, 7m, 2.5m);
            TotalsSystem[] systems = [new(7, 3m)];
            EstimateRow Row(int id, decimal qty, decimal price) =>
                new(RowKind.Position, 1, id, id, false, id.ToString(), "Material", "unit", qty,
                    price, Money.Amount(qty, price), null, false, "") { SystemId = 7, WorkPrice = .125m };
            var a = Row(1, 1m, 1.005m); var b = Row(2, 1m, 1.005m);
            var section = new EstimateRow(RowKind.System, 0, 0, 0, false, "", "Section", "", 0m, 0m, 0m,
                null, false, "") { SystemId = 7 };
            ContractTotals Canonical(EstimateRow row) => Totals.CalculateOne(rules, contract, systems,
                new[] { row, b }.Select(r => new TotalsPosition(7, r.Qty, r.Price, r.WorkPrice!.Value, false, false)).ToArray(), 2);
            Totals.ClientRow Native(EstimateRow row) => new(row.Id, 7, row.Qty, row.Price, row.WorkPrice!.Value)
            {
                Native = Totals.NativeClientValues.Read((double)row.Qty, (double)row.Price, (double)row.WorkPrice.Value)
            };
            var original = Canonical(a);
            Assert.Equal(effective ? 2.02m : 2.01m, original.Materials);
            var source = new EstimateDocument(17, "", "", "", "", "qa", 22m, false, false, "", 1, 2,
                [section, a, b], [a, b], original)
            { RoundRows = effective, RowRounding = decision, SmrMode = mode, SmrPercent = 13m };
            source = EstimateDeletePreview.Calculate(source, source.Rows, effective);

            var projection = Assert.IsType<EstimateDeletePreview.RootSaleProjection>(
                EstimateDeletePreview.RootSaleProjection.Capture(source, default));
            var basis = Assert.IsType<Totals.ClientBasis>(Totals.ClientBasis.TryCreate(contract, effective, false,
                3m, 2, [Native(a), Native(b)], original));
            var initial = basis;
            var prefix = new List<EstimateEditPreview.Edit>();
            var current = a;
            // Literal price and quantity followed by their reverse native
            // operands. The arithmetic inverse is not a SQL Undo receipt.
            foreach (var (field, input, desired) in new[]
            {
                ("price", "1.015", 1.015m), ("qty", "3", 3m),
                ("qty", "1", 1m), ("price", "1.005", 1.005m)
            })
            {
                var old = field == "qty" ? current.Qty : current.Price;
                var next = field == "qty" ? Row(1, desired, current.Price) : Row(1, current.Qty, desired);
                var edit = new EstimateEditPreview.Edit(1, field, input);
                prefix.Add(edit);
                projection = Assert.IsType<EstimateDeletePreview.RootSaleProjection>(projection.Append(edit));
                var full = Assert.IsType<EstimateDocument>(EstimateEditPreview.TryCreate(source, prefix));
                var change = new SqlWriteChange(new(SqlWriteEntity.Position, 1, field),
                    SqlWriteValue.From((double)old), SqlWriteValue.From((double)desired));
                Assert.True(basis.TryProjectLiteral(change, Native(next), out var applied));
                var mask = field == "qty" ? SqlPositionFeedFields.Quantity : SqlPositionFeedFields.SalePrice;
                basis = Assert.IsType<Totals.ClientBasis>(basis.TryAdvance(
                    new Dictionary<long, SqlPositionFeedFields> { [1] = mask },
                    new Dictionary<long, Totals.ClientRow> { [1] = applied }, default));
                Assert.Equal(Canonical(next), basis.Document);
                Assert.Equal(basis.Document, full.Totals);
                Assert.Equal(full.Totals, projection.Document.Totals);
                Assert.Equal(full.Statistics, projection.Document.Statistics);
                Assert.Equal(full.Rows.ToArray(), projection.Document.Rows.ToArray());
                Assert.Equal(Money.Amount(next.Qty, next.Price), projection.Document.PositionsInOrder[0].Amount);
                Assert.Same(b, projection.Document.PositionsInOrder[1]);
                Assert.Equal(decision, projection.Document.RowRounding!.Value);
                current = next;
            }
            Assert.Equal(original, initial.Document);
            Assert.Equal(original, projection.Document.Totals);
            Assert.Equal(source.Rows.ToArray(), projection.Document.Rows.ToArray());
            Assert.Null(EstimateEditPreview.TryCreate(source with { RoundRows = null }, [prefix[0]]));
            Assert.Null(EstimateDeletePreview.RootSaleProjection.Capture(source with { RoundRows = null }, default));
        }
    }
}
