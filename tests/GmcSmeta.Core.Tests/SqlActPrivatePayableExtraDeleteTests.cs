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

    [Theory]
    [InlineData(7L,false,false)]
    [InlineData(13L,true,true)]
    [InlineData(7L,true,true)]
    public void MultiplePrivateExtrasDeleteOnlyChosenIdentityAndRenumberSurvivor(long chosen,bool top,bool manualNumbers)
    {
        var o=Basis(top);
        var added=o.Positions[0] with {Id=13,Order=2,Qty=1,Price=12};
        var extraLine=new SqlActExtraCommand.Line(14,13,1,"",12,0);
        var before=KsFinancialPolicy.Calculate(93m,3,5,7,20,top,manualTotalCents:12345);
        var act=o.PayableAct! with { Lines=3,Materials=before.Materials,Total=before.Gross,Vat=before.Vat,Ks3Net=before.Ks3Net };
        o=o with {Positions=[..o.Positions,added],Lines=[..o.Lines,extraLine],PayableAct=act,
            ProvedPrivatePayableIds=new HashSet<long>{7,13}};
        Assert.Null(o.ForPrivatePayable(11));
        Assert.Null((o with {ProtectedDeletion=new(1,"peer")}).ForPrivatePayable(13));
        Assert.Null((o with {ProvedPrivatePayableIds=null}).ForPrivatePayable(13));
        var target=o.ForPrivatePayable(chosen)!;
        var cmd=SqlActExtraCommand.Delete(Guid.NewGuid().ToString("N"),target,chosen,Guid.NewGuid(),Guid.NewGuid());
        var left=chosen==7 ? 13 : 7;
        var line=o.Lines.Single(l=>l.PositionId==chosen);
        Assert.Equal(KsFinancialPolicy.Calculate(chosen==7 ? 62.99m : 81m,3,5,7,20,top,manualTotalCents:12345),cmd.PayableAfter);
        Assert.False(cmd.SupportsStructuralHistory);
        Assert.Equal(2,cmd.Intent.Changes.Count);
        Assert.Contains(cmd.Intent.Changes,c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,chosen,"extra_exists"));
        Assert.Contains(cmd.Intent.Changes,c=>c.Target==new SqlWriteTarget(SqlWriteEntity.ActLine,line.Id,"extra_exists"));
        var anchor=manualNumbers ? "КП-4" : "2";
        SqlServerActs.ActSheetRow Row(long id,string num)
        {
            var p=o.Positions.Single(p=>p.Id==id); var l=o.Lines.Single(l=>l.PositionId==id);
            return new(id,p.SystemId,num,p.Name,p.Unit,(decimal)p.Qty,(decimal)p.Price,0,p.Extra,"",l.Id,(decimal)l.Qty,"",
                (decimal)l.Price,0,0,0,false) {NativeLineBits=(BitConverter.DoubleToInt64Bits(l.Qty),BitConverter.DoubleToInt64Bits(l.Price),0)};
        }
        var sheet=new SqlServerActs.ActSheetData([new(5,"Раздел",false,0)],
            [Row(11,anchor),Row(7,anchor+".1"),Row(13,anchor+".2")],new Dictionary<long,string>(),new Dictionary<long,string>(),
            manualNumbers,top ? "dns" : "") {NativeOwner=(2,4)};
        var projected=cmd.PrivatePayableSheetAfter(sheet);
        Assert.Equal(new long[]{11,left},projected.Positions.Select(p=>p.PositionId));
        Assert.Equal(anchor+".1",projected.Positions[1].NumText);
        Assert.Equal(o.Lines.Single(l=>l.PositionId==left).Id,projected.Positions[1].LineId);
        Assert.Equal(anchor+".2",sheet.Positions[2].NumText);
        var section=Assert.Single(KsActSheetProjection.Sections(projected,null,false,false));
        Assert.Equal(chosen==7 ? 62.98m : 81m,section.Amount); // section rounds displayed rows; act uses native exact total
        Assert.True(cmd.MatchesPayableAfter(act with {Lines=2,Materials=cmd.PayableAfter!.Materials,
            Vat=cmd.PayableAfter.Vat,Ks3Net=cmd.PayableAfter.Ks3Net}));
        Assert.Throws<SqlWriteDependencyException>(()=>cmd.PrivatePayableSheetAfter(sheet with {NativeOwner=(2,99)}));
        Assert.Throws<SqlWriteDependencyException>(()=>cmd.PrivatePayableSheetAfter(sheet with {
            Positions=[sheet.Positions[0],sheet.Positions[1],sheet.Positions[2] with {NativeLineBits=(0,0,0)}]}));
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
