using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedExcelReplaceTests
{
    private static SqlEstimateIdentityOriginal.Row Row(long id,long system=17,long? parent=null) =>
        new(id,system,parent,null,false,SqlWriteValue.From("Прежняя"),SqlWriteValue.From("м"),
            SqlWriteValue.From(4L),SqlWriteValue.From(2d),SqlWriteValue.From(null),SqlWriteValue.From("{\"imported\":true}"),
            SqlWriteValue.From("""{"qty":"1+1","price":"4*5","purchase_price":"2*3","work_price":"10/2"}"""))
        { Price=SqlWriteValue.From(20d),Purchase=SqlWriteValue.From(null),Order=SqlWriteValue.From(3) };

    [Fact]
    public void SameCountReplacementKeepsPhysicalIdImportAndUnchangedFormulas()
    {
        var old=Row(10);
        var edit=SqlEstimateIdentityCommand.PlanExcelReplacement(old,new(10,"Новая",null,2,23,0));
        Assert.Equal(old.Id,edit.Id);
        Assert.Equal(old.Order,edit.Order);
        Assert.Equal(old.Extra,edit.Extra);
        Assert.Equal(old.Quantity,edit.Quantity);
        Assert.Equal(old.Unit,edit.Unit);
        Assert.True(edit.Price.MatchesNative(23d));
        Assert.True(edit.Purchase.MatchesNative(0d));
        Assert.Contains("qty",(string)edit.Formulas.Value!);
        Assert.Contains("work_price",(string)edit.Formulas.Value!);
        Assert.DoesNotContain("\"price\"",(string)edit.Formulas.Value!);
        Assert.DoesNotContain("purchase_price",(string)edit.Formulas.Value!);
        Assert.Throws<SqlWriteDependencyException>(()=>
            SqlEstimateIdentityCommand.PlanExcelReplacement(old,new(99,"Новая",null,1,null,null)));
    }

    [Fact]
    public void ReplacementAdmitsOnlyExactOrdinaryLeafSelectionOfOneSection()
    {
        var owner=new SqlSectionIdentity(41,8,Guid.NewGuid(),"","kp",null,null,null,"",null,null,null,false,true);
        var original=new SqlEstimateIdentityOriginal(Guid.NewGuid().ToString("N"),owner,
            [Row(10),Row(11),Row(12,18),Row(13,17,11)]);
        Assert.True(SqlEstimateIdentityCommand.SupportsExcelReplacement(original,[10]));
        Assert.False(SqlEstimateIdentityCommand.SupportsExcelReplacement(original,[10,12]));
        Assert.False(SqlEstimateIdentityCommand.SupportsExcelReplacement(original,[10,11]));
        Assert.False(SqlEstimateIdentityCommand.SupportsExcelReplacement(original,[10,10]));
    }

    [Fact]
    public void ScopedSameCountDoesNotInvokeLegacyReplacementAndHasOneTerminalJournal()
    {
        var app=AppResourceSource.ReadSource("EstimateView.ExcelReplace.cs");
        Assert.Contains("table.Count!=selected.Length",app);
        Assert.Contains("ownerBeforeAdmission:BeforeAdmission",app);
        Assert.DoesNotContain("SqlServerDatabase.ReplaceRows(",app);
        var sql=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlEstimateIdentityCommand.ExcelReplace.cs");
        var journal=sql.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",StringComparison.Ordinal);
        Assert.True(journal>0 && sql.IndexOf("RequireCurrent(conn,tx,after",StringComparison.Ordinal)>journal);
        Assert.Contains("ReadProof(conn,tx,history",sql);
        Assert.Contains("ReadExcelReplacementLeafEvidence",sql);
    }
}
