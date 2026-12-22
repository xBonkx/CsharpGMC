using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class EstimatePurchasePairIndependentNumberTests
{
    private readonly Guid session = Guid.NewGuid(), epoch = Guid.NewGuid();
    private readonly string nonce = Guid.NewGuid().ToString("N");

    private SqlScopedNumericCell Cell(long id, SqlPositionNumericField field, double value,
        string? formula = null, long contract = 5)
    {
        using var records = new DataTable();
        Type[] schema = [typeof(Guid),typeof(long),typeof(long),typeof(string),typeof(string),typeof(long),
            typeof(string),typeof(string),typeof(string),typeof(string)];
        for (var i = 0; i < schema.Length; i++) records.Columns.Add($"c{i}",schema[i]);
        records.Rows.Add(epoch, 3L, 2L, id is 11 or 12 ? "Труба" : "Кран", "шт", DBNull.Value, "", "КП", "Раздел", "");
        using var reader = records.CreateDataReader();
        reader.Read();
        return new(new(reader, contract, id, schema32Fixture: true), field,
            SqlWriteValue.From(value), SqlWriteValue.From(formula));
    }

    private SqlPurchasePriceKeyCommand Pair(string input = "25")
    {
        SqlScopedNumericCell[] cells = [Cell(11, SqlPositionNumericField.PurchasePrice, 5),
            Cell(12, SqlPositionNumericField.PurchasePrice, 10)];
        var membership = SqlCostGroupOriginal.FromOwnedEstimate(cells, EstimateGroups.Key("Труба", "шт"));
        return SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce, cells, Guid.NewGuid(), session,
            cells.ToDictionary(c => c.PositionId, _ => input), Guid.NewGuid(), membership, requireInEstimate: true,
            formulaCreationFromEstimateEditor: true);
    }

    private SqlPurchasePriceKeyCommand Next(SqlScopedNumericCell cell, string input = "7.5",
        Guid? owner = null, string? fixture = null) =>
        SqlPurchasePriceKeyCommand.CreateOwnedLogical(fixture ?? nonce, cell, Guid.NewGuid(), owner ?? session,
            input, requireInEstimate: true, formulaCreationFromEstimateEditor: true);

    [Theory]
    [InlineData(SqlPositionNumericField.Quantity)]
    [InlineData(SqlPositionNumericField.SalePrice)]
    [InlineData(SqlPositionNumericField.WorkPrice)]
    public void SeparateLeafRetainsExactPairAndScalarPostimagesAndSeparateUndo(SqlPositionNumericField field)
    {
        var pair = Pair();
        var next = Next(Cell(13, field, 6));
        Assert.True(pair.AllowsIndependentEstimateNumber(next));
        static SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand c) => new(SqlWriteExecutionState.ConfirmedApplied,
            new(c.Intent, c.Intent.Changes.Select(w => new SqlWriteAppliedChange(w.Target, w.Expected, w.Desired))));
        var first = Confirm(pair);
        var second = Confirm(next);
        var column = SqlPositionNumericPolicy.Column(field);
        var both = new Dictionary<(long,string), SqlScopedNumericCell>
        {
            [(11,"purchase_price")] = Cell(11, SqlPositionNumericField.PurchasePrice, 25),
            [(12,"purchase_price")] = Cell(12, SqlPositionNumericField.PurchasePrice, 25),
            [(13,column)] = Cell(13, field, 7.5)
        };
        Assert.True(pair.MatchesOwnedReadback(first.Receipt!,both));
        Assert.True(next.MatchesOwnedReadback(second.Receipt!,both));
        both[(13,column)] = Cell(13, field, 7.51);
        Assert.True(pair.MatchesOwnedReadback(first.Receipt!,both));
        Assert.False(next.MatchesOwnedReadback(second.Receipt!,both));
        var inverse = next.CreateInverse(session,second,Guid.NewGuid());
        Assert.All(inverse.Intent.Changes, change => Assert.Equal(13L,change.Target.Id));
        Assert.Equal(6d, inverse.Intent.Changes.Single(c => c.Target.Field == column).Desired.Value);
        Assert.DoesNotContain(pair.CreateInverse(session,first,Guid.NewGuid()).Intent.Changes, c => c.Target.Id == 13L);
        Assert.Throws<InvalidOperationException>(() => next.CreateInverse(session,first,Guid.NewGuid()));
    }

    [Fact]
    public void DoesNotAdmitMemberFormulaPriceOfProcurementOrAnotherOwner()
    {
        var pair = Pair();
        var price = SqlPositionNumericField.SalePrice;
        var cell = Cell(13, price, 6);
        Assert.False(pair.AllowsIndependentEstimateNumber(Next(Cell(12,price,6))));
        Assert.False(pair.AllowsIndependentEstimateNumber(Next(Cell(13,SqlPositionNumericField.PurchasePrice,6))));
        Assert.False(pair.AllowsIndependentEstimateNumber(Next(Cell(13,price,6,"\"=2+4\""))));
        Assert.False(pair.AllowsIndependentEstimateNumber(Next(cell,"=3+4")));
        Assert.False(Pair("=20+5").AllowsIndependentEstimateNumber(Next(cell)));
        Assert.False(pair.AllowsIndependentEstimateNumber(Next(cell,owner:Guid.NewGuid())));
        Assert.False(pair.AllowsIndependentEstimateNumber(Next(Cell(13,price,6,contract:99))));
        Assert.False(pair.AllowsIndependentEstimateNumber(Next(cell,fixture:Guid.NewGuid().ToString("N"))));
    }
}
