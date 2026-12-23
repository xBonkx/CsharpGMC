using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SqlExcelKeptFamilyTests
{
    private static readonly ExcelExistingDbRow Root = new(101,14,null,"П1","","1","Установка","шт",1,100,
        null,null,"","",3,ExcelSourceIdentity.Initial("{\"basis\":\"СП-1\"}","Установка",1),false,false,true) { HasChildren=true };
    private static readonly ExcelExistingDbRow Member = new(102,14,101,"П1","Установка","","Крепёж","компл",2,0,
        null,null,"","",4,ExcelSourceIdentity.Initial("{\"basis\":\"ТУ-1\"}","Крепёж",2),false,false,true);

    private static ExcelImportBlock Parse()
    {
        IReadOnlyList<IReadOnlyList<object?>> rows=[
            ["№","Наименование","Ед.","Кол-во","Цена","Всего","Обоснование"],
            [null,"П1",null,null,null,null,null],
            [1,"Установка","шт",1,100,100,"СП-1"],
            [null,"Крепёж","компл",2,null,null,"ТУ-1"],
            [null,"П2",null,null,null,null,null],
            [2,"Шкаф","шт",1,50,50,null],
            [null,"Итого",null,null,null,150,null]];
        return Assert.Single(ExcelImportParser.ParseWorkbook("спецификация.xlsx",[("Лист1",rows)]).Blocks);
    }

    private static (ExcelExistingUpdatePlan Plan,SqlExcelAppendCommand.SectionSelection? Selection)
        Select(ExcelImportBlock block,params ExcelExistingDbRow[] existing)
    {
        var native=new ExcelExistingAreaProjection("",existing,new Dictionary<long,string>{{14,"П1"}},["П1"])
            {NativeSections=[new(14,null,"П1",null)]};
        var plan=ExcelExistingUpdatePlan.Build(42,"shown",new string('A',64),native.Rows,
            ExcelExistingUpdatePlan.Flatten([block]),native.InsertionSystems);
        return (plan,SqlExcelAppendCommand.SelectNewSections(block,plan.Differences,native.NativeSections));
    }

    [Fact]
    public void WholeKeptFamilyRemainsProtectedWhileOnlyTheNewSectionEntersTheWriteAndInverse()
    {
        var (plan,selection)=Select(Parse(),Root,Member);
        var selected=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(selection);
        Assert.Equal(new[]{(101L,(long?)null,1,"СП-1"),(102L,(long?)101,2,"ТУ-1")},selected.Kept.Select(r=>
            (r.Existing.Id,r.Existing.ParentId,r.Source.Ordinal,r.Source.Basis)));
        Assert.All(plan.Differences.Where(d=>d.Existing is not null),d=>{
            Assert.Equal(ExcelExistingChangeKind.Unchanged,d.Kind);
            Assert.True(d.Existing!.HasDependencies);
            Assert.False(d.SafeToApply);
        });
        Assert.Equal("П2",Assert.Single(selected.Added.Sections).Name);
        var layout=SqlExcelAppendCommand.DescribeFamilies(selected.Added);
        var inverse=SqlKpCopyUndoSql.AppendedShape([71,119],6,layout.RowsPerSection,layout.ParentOrdinals);
        Assert.Equal(119L,Assert.Single(inverse.Rows).Id);
    }

    [Fact]
    public void ExternalDependenciesPhysicalFamilySourceIdentityAndExactValuesCannotBeSubstituted()
    {
        var block=Parse();
        foreach(var changed in new[]{Member with {HasDependencies=true},Member with {HasSignedAct=true},
            Member with {ParentId=888},Member with {HasChildren=true},Member with {SystemId=15},
            Member with {Quantity=3},Member with {Price=1},Member with {PurchasePrice=0},
            Member with {SourceRow=7},Member with {Formulas="{\"qty\":\"2\"}"},
            Member with {ExtraJson=ExcelSourceIdentity.Initial("{}","Крепёж",3)}})
            Assert.Null(Select(block,Root,changed).Selection);
        Assert.Null(Select(block,Root with {HasDependencies=true},Member).Selection);
        Assert.Null(Select(block,Root,Member,Member with {Id=105,Name="Дополнительная деталь"}).Selection);
        Assert.Null(Select(block,Root,Member,Root with {Id=113,Unit="компл",HasChildren=false}).Selection);
        block.Sections[0].Positions[0].Children.Clear();
        Assert.Null(Select(block,Root,Member).Selection);
    }
}
