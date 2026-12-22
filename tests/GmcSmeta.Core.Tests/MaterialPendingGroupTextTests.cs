using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialPendingGroupTextTests
{
    private static SqlWriteChange Change(long id, string field, object? desired, SqlWriteEntity entity = SqlWriteEntity.Position) =>
        new(new(entity, id, field), SqlWriteValue.From(null), SqlWriteValue.From(desired));

    [Fact]
    public void MergedSaleUsesRoundedPreparedValuesAndIgnoresFormulaTargets()
    {
        SqlWriteChange[] changes = [Change(2,"price",1.125d), Change(1,"formula_price","1+1"), Change(1,"price",1.125d)];
        Assert.Equal(Money.Format(1.13m), MaterialsMerge.PreparedCellText(changes, [1,2], "price"));
        Assert.Null(MaterialsMerge.PreparedCellText(changes, [1,3], "price"));
        Assert.Null(MaterialsMerge.PreparedCellText(changes.Append(Change(3,"price",1.125d)), [1,2], "price"));
    }

    [Fact]
    public void QuantityTakesOnlyTheIntendedSingletonAndDoesNotFormatMoney()
    {
        SqlWriteChange[] changes = [Change(8,"formula_qty","=1/8"), Change(8,"qty",0.125d)];
        Assert.Equal("0,125", MaterialsMerge.PreparedCellText(changes, [8], "qty"));
        Assert.Null(MaterialsMerge.PreparedCellText(changes, [7], "qty"));
        Assert.Null(MaterialsMerge.PreparedCellText([changes[0]], [8], "qty"));
        Assert.Null(MaterialsMerge.PreparedCellText(changes.Append(Change(9,"qty",0.125d)), [8,9], "qty"));
        Assert.Null(MaterialsMerge.PreparedCellText([Change(8,"qty",null)], [8], "qty"));
    }

    [Fact]
    public void MissingPlanIsNotZeroAndMixedValuesAreNotPaintedAsOnePrice()
    {
        Assert.Equal("", MaterialsMerge.PreparedCellText([Change(1,"purchase_price",null)], [1], "purchase_price"));
        Assert.Equal(Money.Format(0m), MaterialsMerge.PreparedCellText([Change(1,"purchase_price",0d)], [1], "purchase_price"));
        Assert.Null(MaterialsMerge.PreparedCellText([Change(1,"purchase_price",null),Change(2,"purchase_price",0d)], [1,2], "purchase_price"));
    }

    [Fact]
    public void NotesUseExactPreparedTextForEveryMember()
    {
        Assert.Equal("срок 2 дня", MaterialsMerge.PreparedCellText([Change(1,"cost_note","срок 2 дня")], [1], "cost_note"));
        Assert.Equal("", MaterialsMerge.PreparedCellText([Change(1,"cost_note",null),Change(2,"cost_note","")], [1,2], "cost_note"));
        Assert.Null(MaterialsMerge.PreparedCellText([Change(1,"cost_note","1"),Change(2,"cost_note","2")], [1,2], "cost_note"));
        Assert.Null(MaterialsMerge.PreparedCellText([Change(1,"cost_note","1",SqlWriteEntity.Procurement)], [1], "cost_note"));
    }
}
