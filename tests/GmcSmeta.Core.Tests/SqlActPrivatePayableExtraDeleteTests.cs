using System.Reflection;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class SqlActPrivatePayableExtraDeleteTests
{
    private static SqlActExtraCommand.Original Basis(bool top=false)
    {
        const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
        var date=new DateTime(2026,12,22);
        var key=top ? "dns" : "";
        var scope=new SqlActChargeOriginal.Scope(Guid.NewGuid(),1,2,3,"v1","C",key,"1",date,date,date,"sum","main",
            null,"",null,false,DiscountOverride:true,ManualTotalCents:12345,
            SpecialForm:top ? SqlActChargeOriginal.RequireSpecialForm(key,9,key,"{}",20d,true) : null);
        var h=(SqlActChargeOriginal)typeof(SqlActChargeOriginal).GetConstructors(hidden).Single().Invoke([
            scope,4L,SqlActChargeField.Pnr,SqlWriteValue.From(7d),true,new[]{SqlWriteValue.From(5d),SqlWriteValue.From(3d)},
            null,((long?)BitConverter.DoubleToInt64Bits(20d),(bool?)true)]);
        typeof(SqlActChargeOriginal).GetProperty("NativeRequisites",hidden)!.SetValue(h,new byte[]?[]{null,[],[65,0]});
        var p=new SqlActExtraCommand.Position(7,1,"Доп","шт",3,10.005,true,true,false,true,false,"",false,0,"",false,SystemId:5);
        var line=new SqlActExtraCommand.Line(8,p.Id,3,"",10.005,0);
        var other=p with {Id=11,Extra=false,Qty=1,Price=50.985};
        var a=KsFinancialPolicy.Calculate(81m,3m,5m,7m,20m,top,manualTotalCents:12345);
        var act=new SqlServerActs.ActInfo(4,"1",date,date,date,false,2,a.Gross,ContractId:2,Ks3Net:a.Ks3Net,
            Vat:a.Vat,Materials:a.Materials,Smr:3m,Transport:5m,Pnr:7m,VatRate:20m,VatOnTop:top,
            RowsExact:true,DiscountOverride:true,ManualTotalCents:12345);
        return new(h,5,"system",3,5,[p,other],[line,line with {Id=12,PositionId=11,Qty=1,Price=50.985}],[],
            LinkedDeletionTarget:7,ProtectedDeletion:new(0,"empty"))
        {
            AllowDeletionFinancialMetadata=true,PayableAct=act,PayableTag=new(2,key,top ? 9L : null,top ? key : null,top ? "{}" : null,false),
            SpecialRequisites=top ? new(SqlWriteValue.From(null),SqlWriteValue.From(""),SqlWriteValue.From("A")) : null,
        };
    }

    private static SqlActExtraCommand Delete(SqlActExtraCommand.Original o)=>
        SqlActExtraCommand.Delete(Guid.NewGuid().ToString("N"),o,7,Guid.NewGuid(),Guid.NewGuid());

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CompleteNativeLinesUseCanonicalVatAndKeepManualPayable(bool top)
    {
        var o=Basis(top); var act=o.PayableAct!;
        var command=Delete(o);
        var after=KsFinancialPolicy.Calculate(50.99m,3m,5m,7m,20m,top,manualTotalCents:12345);
        Assert.Equal(after,command.PayableAfter);
        Assert.Equal(123.45m,after.Gross);
        Assert.Equal(top ? 13.20m : 20.58m,after.Vat);
        Assert.False(command.SupportsStructuralHistory);
        Assert.False(SqlActExtraCommand.CanDeleteSavedManualEmpty(o,7));
        Assert.Equal(2,command.Intent.Changes.Count);
        Assert.All(command.Intent.Changes,c=>Assert.Equal("extra_exists",c.Target.Field));
        Assert.Contains(command.Intent.Expectations,e=>e.Target.Field=="manual_total_cents" && e.Expected.MatchesNative(12345L));
        var displayed=act with {Lines=1,Materials=after.Materials,Vat=after.Vat,Ks3Net=after.Ks3Net};
        Assert.True(command.MatchesPayableAfter(displayed));
        Assert.False(command.MatchesPayableAfter(displayed with {Materials=51m}));
        Assert.Equal(after,KsQuantityPreview.PendingTotals(act,SqlWriteExecutor.Prepare(command.Intent,command)));
    }

    [Fact]
    public void MissingPeerMoneyTagOrPrivateGraphNeverGrantsCapability()
    {
        var o=Basis(); var a=o.PayableAct!; var p=o.Positions[0]; var line=o.Lines[0];
        foreach(var changed in new[]{o with {PayableAct=a with {Materials=81.01m}},o with {PayableAct=a with {Lines=1}},
            o with {PayableAct=a with {Vat=a.Vat+0.01m}},o with {PayableAct=a with {Signed=true}},
            o with {PayableAct=a with {ManualTotalCents=12344}},o with {PayableAct=a with {VatOnTop=true}},
            o with {PayableTag=o.PayableTag! with {Id=23,Key="",Rules="{}"}},o with {PayableTag=null},
            o with {AllowDeletionChildStage=true},o with {ProtectedDeletion=new(1,"procurement")},
            o with {Positions=[p with {Qty=4},o.Positions[1]]},o with {Positions=[p with {Shared=true},o.Positions[1]]},
            o with {PeerLines=[new(64,2,true,line with {Id=99})]},o with {Lines=[line,o.Lines[1] with {Formula="@11"}]},
            o with {Smr=3.1},o with {Lines=[line with {WorkPrice=1},o.Lines[1]]}})
        {
            Assert.Null(SqlActExtraCommand.PrivatePayableAfter(changed,7));
            Assert.Throws<SqlWriteDependencyException>(()=>Delete(changed));
        }
    }
}
