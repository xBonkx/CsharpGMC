using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ExcelImportPreviewBlockOwnershipTests
{
    private static IReadOnlyList<object?> Row(params object?[] values)=>values;

    [Theory]
    [InlineData(true,false)]
    [InlineData(false,true)]
    [InlineData(true,true)]
    public void RepeatedPhysicalHeadersKeepCaptionAndMissingPriceWarningInTheirOwnDocument(bool missingFirst,bool missingSecond)
    {
        var rows=new IReadOnlyList<object?>[]
        {
            Row("№","Наименование","Ед.","Кол-во","Стоимость материалов",null,"Стоимость работ",null),
            Row(null,null,null,null,"за ед. изм","Всего","за ед. изм","Всего"),
            Row(null,"ВЕ1"),
            Row(null,"Короба:"),
            Row(1,"толщина 0,8","м",2,100,200,20,40),
            Row(2,"Без цены A","шт",1,missingFirst?null:7,missingFirst?null:7),
            Row(null,"Итого",null,null,null,missingFirst?240:247),
            Row("№","Наименование","Ед.","Кол-во","Стоимость материалов",null,"Стоимость работ",null),
            Row(null,null,null,null,"за ед. изм","Всего","за ед. изм","Всего"),
            Row(1,"кабель","м",1,30,30,5,5),
            Row(2,"Без цены B","шт",1,missingSecond?null:9,missingSecond?null:9),
            Row(null,"Итого",null,null,null,missingSecond?35:44)
        };
        var result=ExcelImportParser.ParseWorkbook("two-reviewed-blocks.xlsx",[("Лист1",rows)]);
        Assert.Equal(2,result.Blocks.Count);
        var first=result.Blocks[0];var second=result.Blocks[1];
        Assert.Equal((3,7),(first.FirstRow,first.LastRow));
        Assert.Equal((10,12),(second.FirstRow,second.LastRow));
        var a=Assert.Single(first.Sections);var b=Assert.Single(second.Sections);
        Assert.Equal("ВЕ1",a.Name);Assert.Equal("Без системы",b.Name);
        Assert.Equal(new[]{"Короба: толщина 0,8","Без цены A"},a.Positions.Select(p=>p.Name));
        Assert.Equal(new[]{"кабель","Без цены B"},b.Positions.Select(p=>p.Name));
        Assert.Equal(new[]{5,6},a.Positions.Select(p=>p.SourceRow));
        Assert.Equal(new[]{10,11},b.Positions.Select(p=>p.SourceRow));
        Assert.All(a.Positions.Concat(b.Positions),p=>Assert.Empty(p.Children));
        Assert.Equal(240m+(missingFirst?0m:7m),first.CalculatedTotal);
        Assert.Equal(35m+(missingSecond?0m:9m),second.CalculatedTotal);
        string[] warningsA=first.Warnings.Where(w=>w.StartsWith("Нет цен у",StringComparison.Ordinal)).ToArray();
        string[] warningsB=second.Warnings.Where(w=>w.StartsWith("Нет цен у",StringComparison.Ordinal)).ToArray();
        Assert.Equal(missingFirst?new[]{"Нет цен у 1 строк: 6."}:Array.Empty<string>(),warningsA);
        Assert.Equal(missingSecond?new[]{"Нет цен у 1 строк: 11."}:Array.Empty<string>(),warningsB);
    }
}
