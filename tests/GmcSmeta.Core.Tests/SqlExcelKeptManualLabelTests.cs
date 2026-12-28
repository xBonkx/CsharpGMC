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

    [Fact]
    public void ReimportWithExactLocalFormulasRetainsOriginalAndAppendsOnlyIndependentNewRows()
    {
        var b=Workbook();
        foreach(var retained in new[]{Old with {Formulas="""{"qty":"=2-1"}"""},
            Old with {Quantity=3,Formulas="""{"qty":"=1+2"}"""},
            Old with {Price=42,Note="manual note",Formulas="""{"price":"=6*7"}"""},
            Old with {PurchasePrice=7.25m,Formulas="""{"purchase_price":"=29/4"}"""}})
        {
            var (plan,selection)=Compare(b,retained);
            var reviewed=Assert.Single(plan.Differences,d=>d.Existing?.Id==retained.Id);
            Assert.False(reviewed.SafeToApply);
            Assert.False(reviewed.SafeForBulk);
            Assert.True(ExcelExistingUpdatePlan.IsExactOrdinaryPreservedSource(reviewed));
            var selected=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(selection);
            var kept=Assert.Single(selected.Kept);
            Assert.True(kept.RetainsOrdinaryValues);
            Assert.Equal(retained,kept.Existing);
            Assert.Equal(retained.Formulas,kept.Existing.Formulas);
            Assert.Null(selected.ChangedOrdinals); // no quantity, formula or commercial DML on the original
            Assert.Single(selected.Appended!);
            Assert.Single(selected.Added.Sections);
            var layout=SqlExcelAppendCommand.DescribeFamilies(selected.Added);
            var inverse=SqlKpCopyUndoSql.AppendedShape([71,121],6,layout.RowsPerSection,layout.ParentOrdinals);
            Assert.Equal(121L,Assert.Single(inverse.Rows).Id);
            Assert.DoesNotContain(inverse.Rows,row=>row.Id==retained.Id);
        }
        // Attestation uses the existing native packet, but also compares the
        // actual unmodified formula text; the receipt's whole old graph digest
        // protects it before write, after journal and during own inverse.
        var writer=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlExcelAppendCommand.Specification.cs");
        Assert.Contains("p.work_price,p.basis,p.formulas",writer);
        Assert.Contains("!string.Equals(Value(7) as string,old.Formulas,StringComparison.Ordinal)",writer);
        Assert.Contains("ExistingDigest(conn,tx,doc,false,ct,absent ? null",writer);
    }

    [Fact]
    public void UnprovedFormulaOrActualWorkbookChangeCannotMasqueradeAsRetainedOriginal()
    {
        var b=Workbook();
        var valid=Old with {Quantity=3,Formulas="""{"qty":"=1+2"}"""};
        foreach(var blocked in new[]{valid with {Formulas="""{"qty":"=1+1"}"""},
            valid with {Formulas="""{"qty":"=[7]+1"}"""},
            valid with {Formulas="""{"qty":"=1+2","qty":"=1+2"}"""},
            valid with {Formulas="""{"other":"=1+2"}"""},
            valid with {HasSignedAct=true},valid with {HasDependencies=true},valid with {AreaMember=true},
            valid with {SourceRow=8},valid with {IsImported=false},
            valid with {ExtraJson=ExcelSourceIdentity.Initial("{}",ExcelSourceIdentity.FirstName(Old.ExtraJson)!,2)}})
            Assert.Null(Compare(b,blocked).Selection);
        b.Sections[0].Positions[0].Quantity=2m;
        Assert.Null(Compare(b,valid).Selection); // workbook no longer has the exact previously imported quantity
    }

}
