using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public class MoneyTests
{
    [Theory]
    [InlineData("4882.895", "4882.90")]   // тот самый случай из xround: полкопейки вверх
    [InlineData("0.005", "0.01")]
    [InlineData("1693.822791987", "1693.82")]
    [InlineData("-4882.895", "-4882.90")]  // возвраты считаются так же
    [InlineData("100", "100.00")]
    public void Round2_HalfUp(string input, string expected)
    {
        Assert.Equal(decimal.Parse(expected), Money.Round2(decimal.Parse(input)));
    }

    [Fact]
    public void Round2_DecimalIsExactWhereFloatIsNot()
    {
        // Python round(2.675, 2) даёт 2.67 (двоичная дробь), Excel и бухгалтерия — 2.68.
        // Ради этого в Python-версии и появился костыль xround.
        Assert.Equal(2.68m, Money.Round2(2.675m));
    }

    [Fact]
    public void Amount_IsQtyTimesPrice_ToKopecks()
    {
        Assert.Equal(1693.82m, Money.Amount(3m, 564.607597329m));
        Assert.Equal(0m, Money.Amount(0m, 999.99m));
    }

    [Theory]
    [InlineData(1, 1005, 101, 100)]
    [InlineData(-1, 1005, -101, -100)]
    [InlineData(3, 335, 101, 100)]
    [InlineData(1, 1015, 102, 102)]
    [InlineData(0, 1005, 0, 0)]
    public void RowAmountPreservesTheCurrentTabPolicy(int qty, int thousandths, int estimateCents, int summaryCents)
    {
        decimal price = thousandths / 1000m;
        var material = new CostMaterialsPosition(1, 2, null, "Строка", "шт", qty, price, price, null, "", "", "", false);
        var row = MaterialsProjection.Position(material);
        Assert.Equal(estimateCents / 100m, row.Amount);
        Assert.Equal(row.Amount, Money.Amount(qty, price));
        Assert.Equal(row.Amount, row.CostSum);
        Assert.Equal(row.Amount, MaterialsMerge.Summarize([material]).Sum);
        var summary = new CostSummaryRow(1, 2, "", "", qty, "", .01m, 0, 0, 0, false, false, false, false,
            price, price, price, price, false, price, true, false);
        var projected = Assert.Single(SqlServerCostSummary.FinalizeRows([summary]));
        Assert.Equal(summaryCents / 100m, projected.MSell);
        Assert.Equal(projected.MSell, projected.WCost);
        Assert.Equal(projected.MSell, projected.WSell);
        Assert.Equal(decimal.Round(qty * price + .01m, 2, MidpointRounding.ToEven), projected.MCost);

        List<CostSummaryRow> tagged = [summary, summary with { Id = 2, Work = true }];
        SqlServerCostSummary.FinalizePrivateSummaryRows(tagged, default, roundClientRows: true);
        Assert.Equal(projected with { MSell = row.Amount }, tagged[0]); // all expenses and component costs unchanged
        Assert.Equal(projected with { Id = 2, Work = true }, tagged[1]); // no change to «Монтаж»
        var data = new CostSummaryData([], tagged, [], [], 0) { RoundClientRows = true };
        var next = price + .01m;
        SqlWriteChange change = new(new(SqlWriteEntity.Position,1,"price"),SqlWriteValue.From((double)price),SqlWriteValue.From((double)next));
        var pending = SqlServerCostSummary.PreparedMoneyRows(data,[1],[change])[1];
        Assert.Equal(MaterialsProjection.Position(material with { Price = next }).Amount, pending.MSell);
        Assert.Equal(row.Amount, data.Rows[0].MSell); // draft never changes the confirmed row
    }

    [Fact]
    public void ClientRowPolicyRequiresTheActualDocumentAndItsTag()
    {
        using var tags = new System.Data.DataTable();
        tags.Columns.Add("key"); tags.Columns.Add("rules");
        tags.Rows.Add("A","""{"round_rows":true}""");
        tags.Rows.Add("B","""{"round_rows":false}""");
        using var reader = tags.CreateDataReader();
        var rules = TagRules.Read(reader);
        var terms = new ContractTotals(4,"kp","A",20,0,0,0,0,0,0);
        Assert.True(SqlServerCostSummary.ClientRowRounding(4,terms,rules)?.Effective);
        Assert.False(SqlServerCostSummary.ClientRowRounding(4,terms with { Form = "B" },rules)?.Effective);
        Assert.False(SqlServerCostSummary.ClientRowRounding(4,terms with { Form = "unlisted" },rules)?.Effective);
        Assert.Null(SqlServerCostSummary.ClientRowRounding(5,terms,rules));
        Assert.Null(SqlServerCostSummary.ClientRowRounding(4,terms with { Kind = "main" },rules));
        Assert.Null(SqlServerCostSummary.ClientRowRounding(4,null,rules));
    }

    [Fact]
    public void Vat_IncludedInPrice()
    {
        Assert.Equal(220m, Money.VatIncluded(1220m, 22m));
        Assert.Equal(0m, Money.VatIncluded(1220m, 0m));
        Assert.Equal(47.62m, Money.Round2(Money.VatIncluded(1000m, 5m)));
        Assert.Equal(1000m, Money.NetFromGross(1220m, 22m));
    }

    [Fact]
    public void Vat_OnTop_ForDnsForm()
    {
        Assert.Equal(220m, Money.VatOnTop(1000m, 22m));
    }
}
