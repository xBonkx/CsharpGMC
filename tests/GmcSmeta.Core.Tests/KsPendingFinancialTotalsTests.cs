using System.Reflection;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class KsPendingFinancialTotalsTests
{
    private static readonly DateTime Date=new(2026,1,1);
    private static SqlActChargeOriginal Header(string mode="sum")
    {
        var scope=new SqlActChargeOriginal.Scope(Guid.NewGuid(),7,41,31,"0000000000000001","X","","1",Date,Date,Date,mode,"main",null,"7",null,false);
        var ctor=typeof(SqlActChargeOriginal).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single();
        return (SqlActChargeOriginal)ctor.Invoke([scope,51L,SqlActChargeField.Pnr,SqlWriteValue.From(0d),false,Array.Empty<SqlWriteValue>(),null,null]);
    }

    private static SqlServerActs.ActInfo Act(decimal materials,bool round=false)=>new(51,"1",Date,Date,Date,false,2,materials,
        ContractId:41,Materials:materials,VatRate:20,VatOnTop:true,RoundRows:round);

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void ConfirmedSingleQuantityUsesOnlyFreshNativeOwnedRow(int desired)
    {
        var header=Header();
        var before=NativeRow(61,1,1.005,2);
        var original=new SqlActQuantityCommand.Original(header,[before],[]);
        var nonce=Guid.NewGuid().ToString("N"); var session=Guid.NewGuid();
        SqlActQuantityCommand Prepare() => SqlActQuantityCommand.CreateOwnedSchema32(nonce,original,
            Guid.NewGuid(),session,new Dictionary<long,decimal>{[61]=desired});
        var command=Prepare();
        SqlWriteReceipt Receipt(SqlActQuantityCommand c)=>new(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)));
        var receipt=Receipt(command);
        var after=before with { Quantity=receipt.Changes.Single().After };
        bool Matches(SqlActQuantityCommand.Row row,SqlWriteReceipt? evidence=null,SqlActQuantityCommand.Original? basis=null)=>
            command.ProvesPlainQuantityReadback(41,51,evidence??receipt,new Dictionary<long,SqlActQuantityCommand.Original>
                {[61]=basis??(original with {Rows=[row]})});
        Assert.True(Matches(after));
        Assert.False(Matches(after with {Quantity=before.Quantity}));
        Assert.False(Matches(after with {SystemId=72}));
        Assert.False(Matches(after with {ActId=52}));
        Assert.False(Matches(after,basis:original with {Header=Header()})); // different epoch
        Assert.False(Matches(after,Receipt(Prepare()))); // another real command, same quantity
        if(desired==0) Assert.False(Matches(after with {Quantity=V(0)})); // missing line is not SQL zero
        else
        {
            Assert.False(Matches(after with {Quantity=V(Math.BitIncrement((double)desired))}));
            Assert.False(Matches(after with {HistoricalPrice=Math.BitIncrement(1.005)}));
            Assert.False(Matches(after with {HistoricalWorkPrice=Math.BitIncrement(2d)}));
            // Source price changed but this existing line still has the same exact historical price.
            Assert.True(Matches(after with {Price=V(9),HistoricalPrice=1.005}));
        }
    }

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
        var originals=new Dictionary<long,SqlActQuantityCommand.Original>{[61]=new(basis,[row],[])};
        Assert.Equal(requested==0?(0d,0d):((double)requested,historical),KsQuantityPreview.PreparedOrdinaryCells(write,originals)[61]);
        Assert.Empty(KsQuantityPreview.PreparedOrdinaryCells(write,new Dictionary<long,SqlActQuantityCommand.Original>{[61]=new(basis,[row with {Quantity=SqlWriteValue.From(2d)}],[])}));
        Assert.Empty(KsQuantityPreview.PreparedOrdinaryCells(write,new Dictionary<long,SqlActQuantityCommand.Original>{[61]=new(Header(),[row],[])}));
        decimal All(decimal quantity)=>KsFinancialPolicy.Materials([(2m,2.50m),(quantity,1.0049999m)],false,round);
        var act=Act(All(1),round);
        var expected=KsFinancialPolicy.Calculate(All(requested),0,0,0,20,true);
        Assert.Equal(expected,KsQuantityPreview.PendingTotals(act,write));
        Assert.Null(KsQuantityPreview.PendingTotals(act with {RowsExact=true},write));
        Assert.Null(KsQuantityPreview.PendingTotals(act with {Signed=true},write));
        Assert.Null(KsQuantityPreview.PendingTotals(act with {ContractId=42},write));
    }

    private static SqlWriteValue V(double value)=>SqlWriteValue.From(value);
    private static SqlActQuantityCommand.Row NativeRow(long id,double quantity,double price,double work,string formula="")=>
        new(51,id,71,V(quantity),V(50),V(price),V(work),formula);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PacketUsesCompleteNativeAmountsOrOnlySafeRoundedDelta(bool exact)
    {
        var rows=new[]{NativeRow(61,1,.004,0),NativeRow(62,1,.004,0)};
        var command=SqlActQuantityCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"),new(Header(),rows,[]),
            Guid.NewGuid(),Guid.NewGuid(),new Dictionary<long,decimal>{[61]=2,[62]=2},Guid.NewGuid());
        var write=SqlWriteExecutor.Prepare(command.Intent,command);
        var act=Act(exact?.01m:0m) with {RowsExact=exact};
        Assert.Equal(.02m,KsQuantityPreview.PendingTotals(act,write)!.Materials);
        var more=act with {Materials=100.01m,Lines=3};
        if(exact) Assert.Null(KsQuantityPreview.PendingTotals(more,write));
        else Assert.Equal(100.03m,KsQuantityPreview.PendingTotals(more,write)!.Materials);
        Assert.Null(KsQuantityPreview.PendingTotals(act with {Materials=100},write));
    }

    [Fact]
    public void NarrowExactChangeUsesCompleteOwnedSheetNotVisibleDecimals()
    {
        var row=NativeRow(61,1,.004,0);
        var command=SqlActQuantityCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"),new(Header(),[row],[]),
            Guid.NewGuid(),Guid.NewGuid(),new Dictionary<long,decimal>{[61]=3});
        var write=SqlWriteExecutor.Prepare(command.Intent,command);
        SqlServerActs.ActSheetRow Shown(long id,long line,double actual)=>new SqlServerActs.ActSheetRow(id,71,"","","",1,99,0,false,"",
            line,1,"",99,0,0,0,false){NativeLineBits=(BitConverter.DoubleToInt64Bits(1d),BitConverter.DoubleToInt64Bits(actual),0)};
        var selected=Shown(61,161,.004); var other=Shown(62,162,.003);
        var sheet=new SqlServerActs.ActSheetData([], [selected,other],new Dictionary<long,string>(),new Dictionary<long,string>(),false,"")
            {NativeOwner=(41,51)};
        var act=Act(.01m) with {RowsExact=true};
        Assert.Equal(.02m,KsQuantityPreview.PendingTotals(act,write,sheet)!.Materials);
        foreach(var invalid in new[]{sheet with {NativeOwner=(42L,51L)},sheet with {NativeOwner=(41L,52L)},
            sheet with {Positions=[selected,other with {NativeLineBits=null}]},sheet with {Positions=[selected,selected]},
            sheet with {Positions=[Shown(61,161,.005),other]},sheet with {Positions=[selected]},
            sheet with {Positions=[selected,Shown(62,161,.003)]}})
            Assert.Null(KsQuantityPreview.PendingTotals(act,write,invalid));
        Assert.Null(KsQuantityPreview.PendingTotals(act with {Materials=.02m},write,sheet));
    }

    [Fact]
    public void FormulaAndPositionalSmrUsePreparedValuesAndIncludeUneditedExtra()
    {
        var rows=new[]{NativeRow(61,1,1.005,2),NativeRow(62,2,.004,1,"@61*2")};
        var extra=new SqlActQuantityCommand.FixedExtra(80,90,V(1),V(3.33333),V(1));
        var graph=new SqlActQuantityCommand.Original(Header("pos"),rows,[],true,V(5),[extra]);
        var command=SqlActQuantityCommand.CreateFormulaOwnedSchema32(Guid.NewGuid().ToString("N"),graph,
            Guid.NewGuid(),Guid.NewGuid(),[new(61,2m,"",false)],Guid.NewGuid());
        var write=SqlWriteExecutor.Prepare(command.Intent,command);
        var act=Act(4.35m) with {Lines=3,RowsExact=true,Smr=5};
        Assert.Equal(KsFinancialPolicy.Calculate(5.36m,9,0,0,20,true),KsQuantityPreview.PendingTotals(act,write));
        Assert.Null(KsQuantityPreview.PendingTotals(act with {Lines=4},write));
    }

    [Theory]
    [InlineData("add",7.01)]
    [InlineData("edit",4.01)]
    [InlineData("quantity",6.02)]
    [InlineData("delete",0.00)]
    public void ExtraOperationUsesNativeActLinesWithoutChangingConfirmedFigures(string action,double expected)
    {
        var pos=new SqlActExtraCommand.Position(71,0,"Строка","шт.",1,2.006,true,true,false,true,true,"",false,0,"",true,SystemId:7);
        var line=new SqlActExtraCommand.Line(161,71,1,"",2.005,0);
        var other=new SqlActExtraCommand.Line(171,81,1,"",.004,0);
        var basis=new SqlActExtraCommand.Original(Header(),7,"system",0,0,[pos],[line,other],[]);
        var nonce=Guid.NewGuid().ToString("N"); var op=Guid.NewGuid(); var session=Guid.NewGuid();
        var command=action switch {
            "add"=>SqlActExtraCommand.Add(nonce,basis,"Новая","шт.",2,2.50m,op,session),
            "edit"=>SqlActExtraCommand.Edit(nonce,basis,pos.Id,pos.Name,pos.Unit,4.006m,op,session),
            "quantity"=>SqlActExtraCommand.SetQuantity(nonce,basis,pos.Id,3m,op,session),
            _=>SqlActExtraCommand.Delete(nonce,basis,pos.Id,op,session)
        };
        var write=SqlWriteExecutor.Prepare(command.Intent,command);
        var act=Act(2.01m) with {RowsExact=true};
        var shown=new SqlServerActs.ActSheetRow(pos.Id,7,"1",pos.Name,pos.Unit,100,999,0,true,"",line.Id,100,"",
            999,0,0,0,false) {NativeLineBits=(BitConverter.DoubleToInt64Bits(line.Qty),BitConverter.DoubleToInt64Bits(line.Price),0)};
        (double Qty,double Price)? projected=action switch {
            "quantity"=>(3d,2.005d),"edit"=>(1d,4.006d),"delete"=>(0d,0d),_=>(ValueTuple<double,double>?)null };
        Assert.Equal(projected,KsQuantityPreview.PreparedExtraCell(act,shown,write));
        Assert.Null(KsQuantityPreview.PreparedExtraCell(act with {Signed=true},shown,write));
        Assert.Null(KsQuantityPreview.PreparedExtraCell(act with {Id=52},shown,write));
        Assert.Null(KsQuantityPreview.PreparedExtraCell(act with {ContractId=42},shown,write));
        Assert.Null(KsQuantityPreview.PreparedExtraCell(act,shown with {LineId=null},write));
        if(action is "quantity" or "edit")
            Assert.Null(KsQuantityPreview.PreparedExtraCell(act,shown with {NativeLineBits=(0,0,0)},write));
        Assert.Equal((decimal)expected,KsQuantityPreview.PendingTotals(act,write)!.Materials);
        Assert.Equal(2.01m,act.Materials);
        Assert.Null(KsQuantityPreview.PendingTotals(act with {Signed=true},write));
        Assert.Null(KsQuantityPreview.PendingTotals(act with {Lines=3},write));
    }

    [Fact]
    public void ExtraCreationDraftCarriesOnlyEnteredOrClonedValuesAndNeverAnotherActsVolume()
    {
        var pos=new SqlActExtraCommand.Position(71,0,"Строка","шт.",3,8.5,true,true,false,true,true,"",true,2,"",true,SystemId:7);
        var line=new SqlActExtraCommand.Line(161,71,1,"",2.005,0);
        var peer=new SqlActExtraCommand.PeerLine(52,41,true,new(171,71,2,"",11,0));
        var original=new SqlActExtraCommand.Original(Header(),7,"system",0,0,[pos],[line],[peer]);
        var nonce=Guid.NewGuid().ToString("N");var session=Guid.NewGuid();
        var add=SqlActExtraCommand.Add(nonce,original,"Новая","м",2.75m,120.05m,Guid.NewGuid(),session);
        Assert.Equal(("Новая","м",2.75d,120.05d),add.CreationDraft!.Value);
        var clone=SqlActExtraCommand.Edit(nonce,original,71,"Копия","м",0m,Guid.NewGuid(),session,preservePrice:true);
        Assert.True(clone.RequiresTerminalClone);
        Assert.Equal(("Копия","м",1d,2.005d),clone.CreationDraft!.Value);
        var priceOnly=SqlActExtraCommand.Edit(nonce,original,71,pos.Name,pos.Unit,5m,Guid.NewGuid(),session);
        Assert.Null(priceOnly.CreationDraft);
        Assert.Equal(2d,peer.Line.Qty);
    }

    [Fact]
    public void ExactAggregateDoesNotGuessWhenAdditionCouldDependOnReadOrder()
    {
        var act=Act(1000000000000m) with {RowsExact=true};
        Assert.Null(KsQuantityPreview.ReplaceMaterials(act,[(1e12,1d),(1e-22,1d)],[(1e12,1d)],true));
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
