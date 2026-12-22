using System.Reflection;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class KsPendingFinancialTotalsTests
{
    private static readonly DateTime Date=new(2026,1,1);
    private static SqlActChargeOriginal Header()
    {
        var scope=new SqlActChargeOriginal.Scope(Guid.NewGuid(),7,41,31,"0000000000000001","X","","1",Date,Date,Date,"sum","main",null,"7",null,false);
        var ctor=typeof(SqlActChargeOriginal).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single();
        return (SqlActChargeOriginal)ctor.Invoke([scope,51L,SqlActChargeField.Pnr,SqlWriteValue.From(0d),false,Array.Empty<SqlWriteValue>(),null,null]);
    }

    private static SqlServerActs.ActInfo Act(decimal materials,bool round=false)=>new(51,"1",Date,Date,Date,false,2,materials,
        ContractId:41,Materials:materials,VatRate:20,VatOnTop:true,RoundRows:round);

    [Theory]
    [InlineData(true,2)]
    [InlineData(false,2)]
    [InlineData(true,0)]
    public void OneLineUsesNativeActRateAndMatchesWholeAct(bool round,int requested)
    {
        const double historical=1.0049999d;
        var basis=Header();
        var row=new SqlActQuantityCommand.Row(51,61,71,SqlWriteValue.From(1d),SqlWriteValue.From(50d),
            SqlWriteValue.From(9d),SqlWriteValue.From(0d),HistoricalPrice:historical);
        var command=SqlActQuantityCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"),new(basis,[row],[]),
            Guid.NewGuid(),Guid.NewGuid(),new Dictionary<long,decimal>{[61]=requested});
        var write=SqlWriteExecutor.Prepare(command.Intent,command);
        decimal All(decimal quantity)=>KsFinancialPolicy.Materials([(2m,2.50m),(quantity,1.0049999m)],false,round);
        var act=Act(All(1),round);
        var expected=KsFinancialPolicy.Calculate(All(requested),0,0,0,20,true);
        Assert.Equal(expected,KsQuantityPreview.PendingTotals(act,write));
        Assert.Null(KsQuantityPreview.PendingTotals(act with {RowsExact=true},write));
        Assert.Null(KsQuantityPreview.PendingTotals(act with {Signed=true},write));
        Assert.Null(KsQuantityPreview.PendingTotals(act with {ContractId=42},write));
    }

    [Fact]
    public void ChargeCanReuseRoundedFullMaterialsInExactRowsMode()
    {
        var header=Header();
        var command=SqlActChargeCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"),header,Guid.NewGuid(),Guid.NewGuid(),11.25m);
        var write=SqlWriteExecutor.Prepare(command.Intent,command);
        var act=Act(100) with {RowsExact=true};
        Assert.Equal(KsFinancialPolicy.Calculate(100,0,0,11.25m,20,true),KsQuantityPreview.PendingTotals(act,write));
        Assert.Null(KsQuantityPreview.PendingTotals(act with {Id=52},write));
    }

    [Theory]
    [InlineData("total")]
    [InlineData("percent")]
    public void DiscountUsesActualPreparedValuesIncludingFractionalRate(string mode)
    {
        var header=Header();
        var basis=new SqlActAdjustmentCommand.Original(header.Identity,51,new(false,-1,0,0,0,0,false,"",0),
            "projection",0,"lines","header",null);
        decimal value=mode=="percent" ? 1.23456789m : 25.53m;
        var command=SqlActAdjustmentCommand.Discount(Guid.NewGuid().ToString("N"),basis,mode,value,Guid.NewGuid(),Guid.NewGuid());
        var write=SqlWriteExecutor.Prepare(command.Intent,command);
        var act=Act(10000000) with {VatOnTop=false};
        Assert.Equal(KsFinancialPolicy.Calculate(act.Materials,0,0,0,20,false,0,mode=="percent"?value:0,mode=="total"?2553:-1),
            KsQuantityPreview.PendingTotals(act,write));
    }
}
