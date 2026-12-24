using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SqlExcelKeptManualLabelTests
{
    private static readonly ExcelExistingDbRow Old=new(120,14,null,"П1","","1","Насос Н-1 «рабочий»","шт",
        1,50,null,null,"","",3,ExcelSourceIdentity.Initial("{}","Насос",1),false,false,true);

    private static ExcelImportBlock Workbook()
    {
        IReadOnlyList<IReadOnlyList<object?>> rows=[
            ["№","Наименование","Ед.","Кол-во","Цена","Всего"],
            [null,"П1",null,null,null,null],
            [1,"Насос","шт",1,50,50],
            [null,"П2",null,null,null,null],
            [2,"Шкаф","шт",1,100,100],
            [null,"Итого",null,null,null,150]];
        return Assert.Single(ExcelImportParser.ParseWorkbook("спецификация.xlsx",[("Лист1",rows)]).Blocks);
    }

    private static (ExcelExistingUpdatePlan Plan,SqlExcelAppendCommand.SectionSelection? Selection)
        Compare(ExcelImportBlock block,params ExcelExistingDbRow[] existing)
    {
        var plan=ExcelExistingUpdatePlan.Build(42,"shown",new string('A',64),existing,
            ExcelExistingUpdatePlan.Flatten([block]),["П1"]);
        return (plan,SqlExcelAppendCommand.SelectNewSections(block,plan.Differences,[new(14,null,"П1",null)]));
    }

    [Fact]
    public void ReimportOfTheOriginalNameKeepsTheManualLabelOutOfTheAppendAndItsOwnInverse()
    {
        var (plan,selection)=Compare(Workbook(),Old);
        var match=Assert.Single(plan.Differences,d=>d.Existing?.Id==Old.Id);
        Assert.Equal(ExcelExistingChangeKind.Unchanged,match.Kind);
        Assert.Equal("Excel: Насос\nКП: "+Old.Name,match.DisplayName);
        var selected=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(selection);
        Assert.Equal(Old,Assert.Single(selected.Kept).Existing);
        var added=Assert.Single(selected.Added.Sections);
        Assert.Equal("П2",added.Name);
        Assert.Equal("Шкаф",Assert.Single(added.Positions).Name);
        var layout=SqlExcelAppendCommand.DescribeFamilies(selected.Added);
        var inverse=SqlKpCopyUndoSql.AppendedShape([71,121],6,layout.RowsPerSection,layout.ParentOrdinals);
        Assert.Equal(121L,Assert.Single(inverse.Rows).Id);
    }

    [Fact]
    public void ConflictingLabelsUnprovenAliasesAndActualFieldEditsRemainIneligible()
    {
        var b=Workbook();
        foreach(var retained in new[]{Old with {Quantity=3},Old with {Price=0},Old with {Note="другое"}})
        {
            var selected=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(Compare(b,retained).Selection);
            var kept=Assert.Single(selected.Kept);
            Assert.True(kept.RetainsOrdinaryValues);
            Assert.Equal(retained,kept.Existing);
            Assert.Null(selected.ChangedOrdinals);
        }
        foreach(var old in new[]{Old with {IsImported=false},Old with {SourceRow=null},Old with {SourceRow=8,Quantity=3},
            Old with {Quantity=3,ExtraJson=ExcelSourceIdentity.Initial("{}","Насос",2)},
            Old with {ExtraJson=ExcelSourceIdentity.Applied(Old.ExtraJson,"Новое имя Excel",1)},
            Old with {ExtraJson=ExcelSourceIdentity.Applied(ExcelSourceIdentity.Initial("{}","Старое",1),"Насос",1)},
            Old with {HasSignedAct=true}})
            Assert.Null(Compare(b,old).Selection);

        foreach(var label in new[]{"НАСОС","Насос Н-1 «рабочий»"})
        {
            // Different persisted source key: the native matcher has just one candidate for
            // "Насос", but another visible label would still make the comparison ambiguous.
            var other=Old with {Id=121,Name=label,ExtraJson=ExcelSourceIdentity.Initial("{}","Сосед",1)};
            Assert.Null(Compare(b,Old,other).Selection);
        }
    }
}
