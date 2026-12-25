using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ExcelExplicitReviewPhysicalAddressTests
{
    private static IReadOnlyList<object?> Row(params object?[] values)=>values;

    [Fact]
    public void SameNormalizedRootsRetainDistinctPhysicalAddressesAndStillRequireExplicitPairs()
    {
        var rows=new IReadOnlyList<object?>[]
        {
            Row("№","Наименование","Ед.","Кол-во","Цена","Всего"),
            Row(null,"П1"),Row(1,"Клапан","шт",3,10,30),
            Row(null,"п1"),Row(1,"клапан","шт",3,10,30),
            Row(null,"Итого",null,null,null,60)
        };
        var block=Assert.Single(ExcelImportParser.ParseWorkbook("duplicate-physical-sections.xlsx",[("Сравнение",rows)]).Blocks);
        var incoming=ExcelExistingUpdatePlan.Flatten([block]);
        Assert.Equal(new[]{3,5},incoming.Select(r=>r.SourceRow));
        Assert.Equal(new[]{1,2},incoming.Select(r=>r.Ordinal));
        Assert.Equal(new[]{"П1","п1"},incoming.Select(r=>r.SectionPath));
        Assert.Equal(ExcelExistingUpdatePlan.Normalize(incoming[0].SectionPath),ExcelExistingUpdatePlan.Normalize(incoming[1].SectionPath));
        var native=new[]
        {
            new ExcelExistingDbRow(1001,71,null,"П1 ","","1","Клапан","шт",2,10,null,null,"manual A","",12,"",false,false,true),
            new ExcelExistingDbRow(1002,72,null,"п1","","1","клапан ","шт",2,10,null,null,"manual B","",24,"",false,false,true)
        };
        var sourceBefore=incoming.ToArray();var nativeBefore=native.ToArray();
        var plan=ExcelExistingUpdatePlan.Build(4,"preview-checkpoint",new string('A',64),native,incoming,["П1 ","п1"],false);
        Assert.All(plan.Differences.Where(r=>r.Source is not null),r=>
        {
            Assert.Equal(ExcelExistingChangeKind.Ambiguous,r.Kind);
            Assert.False(r.SafeToApply);Assert.False(r.Apply);
        });
        Assert.Equal(new long[]{1001,1002},plan.MappingCandidates(incoming[1].Ordinal).Select(r=>r.Id));
        string sourceA=SqlServerExcelExistingUpdate.ReviewSourceText(block,incoming[0]);
        string sourceB=SqlServerExcelExistingUpdate.ReviewSourceText(block,incoming[1]);
        Assert.Contains("лист «Сравнение», блок 2–6",sourceA);
        Assert.Contains("стр. 3 | порядок в сравнении 1",sourceA);Assert.Contains("раздел «П1»",sourceA);
        Assert.Contains("стр. 5 | порядок в сравнении 2",sourceB);Assert.Contains("раздел «п1»",sourceB);
        Assert.NotEqual(sourceA,sourceB);
        string dbA=SqlServerExcelExistingUpdate.ReviewNativeText(native[0]);
        string dbB=SqlServerExcelExistingUpdate.ReviewNativeText(native[1]);
        Assert.Contains("SQL ID 1001 | раздел SQL ID 71 «П1\\u0020»",dbA);
        Assert.Contains("ранее сохранённая строка Excel 12",dbA);
        Assert.Contains("SQL ID 1002 | раздел SQL ID 72 «п1»",dbB);
        Assert.Contains("КП: «клапан\\u0020»",dbB);Assert.Contains("ранее сохранённая строка Excel 24",dbB);
        Assert.NotEqual(dbA,dbB);
        Assert.Contains("родитель SQL ID 1001 «\\u0020Клапан»",SqlServerExcelExistingUpdate.ReviewNativeAddress(
            native[1] with {ParentId=1001,ParentName=" Клапан"}));
        Assert.Contains("родитель (порядок 1) «Клапан»",SqlServerExcelExistingUpdate.ReviewSourceAddress(block,
            incoming[1] with {ParentOrdinal=1,ParentName="Клапан"}));
        // Reading labels does not resolve a row or change the source/native
        // image. Even when the next candidate is the only one remaining, it
        // remains an explicit review, never a selected write.
        var reviewed=plan.WithExplicitMapping(incoming[1].Ordinal,native[1].Id);
        var chosen=Assert.Single(reviewed.Differences.Where(r=>r.Source?.Ordinal==incoming[1].Ordinal));
        Assert.Equal(native[1].Id,chosen.Existing!.Id);Assert.Equal(incoming[1],chosen.Source);
        var other=Assert.Single(reviewed.Differences.Where(r=>r.Source?.Ordinal==incoming[0].Ordinal));
        Assert.Equal(ExcelExistingChangeKind.Ambiguous,other.Kind);Assert.False(other.SafeToApply);
        Assert.Equal(new long[]{1001},reviewed.MappingCandidates(incoming[0].Ordinal).Select(r=>r.Id));
        Assert.All(reviewed.Differences,r=>Assert.False(r.Apply));
        Assert.Equal(sourceBefore,incoming.ToArray());Assert.Equal(nativeBefore,native);
    }

    [Fact]
    public void FinalConfirmationAndCandidateReviewUseTheSameReadOnlyPhysicalLabels()
    {
        var source=AppResourceSource.ReadSource("ExcelExistingUpdatePreviewWindow.cs");
        Assert.Contains("SqlServerExcelExistingUpdate.ReviewNativeText(Row)",source);
        Assert.Contains("SqlServerExcelExistingUpdate.ReviewSourceText(sourceBlock,row.Source)",source);
        Assert.Contains("SqlServerExcelExistingUpdate.ReviewSourceText(SourceBlock,pair.Source)",source);
        var start=source.IndexOf("if (MessageBox.Show(dialog,",StringComparison.Ordinal);
        var confirm=source[start..source.IndexOf("mapping = true;",start,StringComparison.Ordinal)];
        Assert.Contains("SqlServerExcelExistingUpdate.ReviewSourceText(sourceBlock,source)",confirm);
        Assert.Contains("SqlServerExcelExistingUpdate.ReviewNativeText(old)",confirm);
        Assert.Contains("MessageBoxResult.No",confirm);
        Assert.Contains("choices.SelectedIndex = -1;",source);
        Assert.Contains("offer.Choose(_mappingChoices,source.Ordinal,old?.Id??0,chosen.Family)",source);
        Assert.Contains("plan.WithExplicitMapping(source.Ordinal, old.Id, token)",source);
    }
}
