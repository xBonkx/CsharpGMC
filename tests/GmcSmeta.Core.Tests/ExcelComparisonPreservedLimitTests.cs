using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ExcelComparisonPreservedLimitTests
{
    private static SqlServerExcelExistingUpdate.PreviewPayload ReadOrdinaryRows(int sections,int positions)
    {
        // Section names are not unique, so insertion systems cannot stand in for physical rows.
        var physical=Enumerable.Range(1,sections).Select(i=>new ExcelExistingSectionIdentity(i,null,"П1",null)).ToArray();
        var raw=Enumerable.Range(1,positions).Select(i=>new ExcelExistingDbRow(i,1,i==2?1L:null,"П1",
            i==2?"Установка":"","",i==1?"Установка":"Деталь "+i,"шт",1,1,null,null,"","",null,"{}",
            false,false,false) { HasChildren=i==1 && positions>1 }).ToArray();
        var unique=physical.GroupBy(s=>s.Name).Where(group=>group.Count()==1).Select(group=>group.Key).ToArray();
        var projection=new ExcelExistingAreaProjection("",raw,physical.ToDictionary(s=>s.Id,s=>s.Name),unique)
            {NativeSections=physical};
        return new(8,false,"",projection,null);
    }

    [Theory]
    [InlineData(0,0)]
    [InlineData(3,508)]
    [InlineData(3,509)]
    [InlineData(511,0)]
    [InlineData(512,0)]
    [InlineData(1,1300)]
    public void FullPhysicalCardinalityMatchesBoundedSqlEvenWithUnmatchedRowsAndRepeatedSectionLabels(int sections,int rows)
    {
        var original=ReadOrdinaryRows(sections,rows);
        const int cap=SqlEstimateIdentityCommand.MaxExcelPreservedRows;
        var nativeBound=1+Math.Min(sections,cap)+Math.Min(rows,cap)<=cap;
        Assert.Equal(sections==1?1:0,original.Projection.InsertionSystems.Count);
        Assert.Equal(nativeBound,SqlServerExcelExistingUpdate.ComparisonSnapshot.OrdinaryQuantityLimit(original,8));
    }

    [Fact]
    public void ProtectedWrongObjectOrFoldedProjectionCannotSubstituteForTheNativeCount()
    {
        var original=ReadOrdinaryRows(1,3);
        foreach(var projected in new[]{original with {Protected=true},original with {ObjectId=9},original with {AreaMode="sys"}})
            Assert.Throws<SqlWriteDependencyException>(()=>
                SqlServerExcelExistingUpdate.ComparisonSnapshot.OrdinaryQuantityLimit(projected,8));
    }
}
