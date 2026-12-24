using System.Data;
using System.Text.Json;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SqlExcelSpecificationBasisTests
{
    private static readonly string RootBasis = new('Я',64);
    private static readonly ExcelExistingDbRow Old = new(120,14,null,"П1","","1","Насос","шт",1,50,null,null,
        "","",null,"{}",false,false,false);

    private static ExcelImportBlock Parse()
    {
        IReadOnlyList<IReadOnlyList<object?>> rows=[
            ["№","Наименование","Ед.","Кол-во","Цена","Всего","Обоснование"],
            [null,"П1",null,null,null,null,null],
            [1,"Насос","шт",1,50,50,"СП-1"],
            [null,"П2",null,null,null,null,null],
            [2,"Установка","шт",1,100,100,RootBasis],
            [null,"Крепёж","компл",2,null,null,"ТУ «А»"],
            [null,"Итого",null,null,null,150,null]];
        return Assert.Single(ExcelImportParser.ParseWorkbook("спецификация.xlsx",[("Лист1",rows)]).Blocks);
    }

    private static SqlExcelAppendCommand.SectionSelection? Select(ExcelImportBlock block,ExcelExistingDbRow old)
    {
        var plan=ExcelExistingUpdatePlan.Build(42,"shown",new string('A',64),[old],
            ExcelExistingUpdatePlan.Flatten([block]),["П1"]);
        return SqlExcelAppendCommand.SelectNewSections(block,plan.Differences,[new(14,null,"П1",null)]);
    }

    [Fact]
    public void ParsedKeptBasisIsAttestedWhileOnlyNewFamilyIsStagedWithExactBasis()
    {
        var b=Parse();
        var selected=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(Select(b,Old));
        var kept=Assert.Single(selected.Kept);
        Assert.Equal((120L,"СП-1"),(kept.Existing.Id,kept.Source.Basis));
        var added=Assert.Single(selected.Added.Sections);
        Assert.Equal("П2",added.Name);
        b.Sections[1].Positions[0].Extra["basis"]="замена после сравнения";
        using var stage=SqlServerExcelPositionBatch.NewTable();
        int index=0;long chars=0;
        SqlServerExcelPositionBatch.AddSectionRows(stage,71,added,ref index,ref chars,_=>throw new InvalidOperationException(),default);
        var staged=stage.Rows.Cast<DataRow>().ToArray();
        Assert.Equal(new[]{RootBasis,"ТУ «А»"},staged.Select(r=>(string)r["basis"]));
        Assert.Equal(new[]{RootBasis,"ТУ «А»"},staged.Select(r=>
        {
            using var json=JsonDocument.Parse((string)r["extra_json"]);
            return json.RootElement.GetProperty("basis").GetString();
        }));
        var layout=SqlExcelAppendCommand.DescribeFamilies(selected.Added);
        var inverse=SqlKpCopyUndoSql.AppendedShape([71,99,114],6,layout.RowsPerSection,layout.ParentOrdinals);
        Assert.Equal(new long?[]{null,99},inverse.Rows.Select(r=>r.ParentId));
    }

    [Fact]
    public void ReimportKeepsManualBasisOnSamePhysicalSourceAndOwnsOnlyTheNewSection()
    {
        var b=Parse();
        using var stage=SqlServerExcelPositionBatch.NewTable();
        int index=0;long chars=0;
        SqlServerExcelPositionBatch.AddSectionRows(stage,14,b.Sections[0],ref index,ref chars,_=>throw new InvalidOperationException(),default);
        var original=Assert.Single(stage.Rows.Cast<DataRow>());
        var old=Old with {IsImported=true,SourceRow=(int)original["source_row"],ExtraJson=(string)original["extra_json"]};
        var selected=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(Select(b,old));
        var kept=Assert.Single(selected.Kept);
        const string manual="Ручное А-17";
        Assert.NotEqual(manual,(string)original["basis"]);
        Assert.True(SqlExcelAppendCommand.MatchesKeptBasis(kept,manual));
        Assert.False(SqlExcelAppendCommand.MatchesKeptBasis(kept,null));
        foreach(var changed in new[]{old with {SourceRow=old.SourceRow+1},old with {HasDependencies=true},
            old with {ExtraJson=ExcelSourceIdentity.Initial("{}",old.Name,old.Quantity)},
            old with {ExtraJson=ExcelSourceIdentity.Initial("{\"basis\":\"ИНОЕ\"}",old.Name,old.Quantity)},
            old with {ExtraJson=ExcelSourceIdentity.Initial("{\"basis\":\"СП-1\",\"custom\":\"1\"}",old.Name,old.Quantity)}})
            Assert.False(SqlExcelAppendCommand.MatchesKeptBasis(kept with {Existing=changed},manual));
        var layout=SqlExcelAppendCommand.DescribeFamilies(selected.Added);
        var inverse=SqlKpCopyUndoSql.AppendedShape([71,99,114],6,layout.RowsPerSection,layout.ParentOrdinals);
        Assert.Equal("П2",Assert.Single(selected.Added.Sections).Name);
        Assert.Equal(new[]{99L,114L},inverse.Rows.Select(r=>r.Id));
        b.Sections[0].Positions[0].Extra["basis"]="изменено в Excel";
        var changedWorkbook=Assert.Single(Assert.IsType<SqlExcelAppendCommand.SectionSelection>(Select(b,old)).Kept);
        Assert.False(SqlExcelAppendCommand.MatchesKeptBasis(changedWorkbook,manual));
        // An independently reference-only price/note difference cannot attest a different workbook basis.
        foreach(var reference in new[]{old with {Note="ручное примечание"},old with {Price=51m}})
        {
            var keptReference=Assert.Single(Assert.IsType<SqlExcelAppendCommand.SectionSelection>(Select(b,reference)).Kept);
            Assert.False(SqlExcelAppendCommand.MatchesKeptBasis(keptReference,manual));
        }
    }

    [Fact]
    public void BasisIsNotApprovalForOtherMetadataATruncatedValueOrChangingExistingQuantity()
    {
        var b=Parse();
        // A genuine independently eligible quantity edit is still not part of this append receipt.
        var changed=Old with {Quantity=2,IsImported=true,SourceRow=3,ExtraJson=ExcelSourceIdentity.Initial("{}",Old.Name,2)};
        Assert.Null(Select(b,changed));
        var root=b.Sections[1].Positions[0];
        foreach(var p in new[]{b.Sections[0].Positions[0],root,Assert.Single(root.Children)})
        {
            p.Extra["unknown"]="x";
            Assert.Null(Select(b,Old));
            p.Extra.Remove("unknown");
        }
        root.Extra["basis"]=new string('Я',65);
        Assert.Throws<ArgumentException>(()=>Select(b,Old));
    }
}
