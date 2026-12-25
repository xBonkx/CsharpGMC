using System.Reflection;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class KsCompleteFormulaReceiptReadbackTests
{
    private static readonly Guid Owner=Guid.NewGuid();
    private static SqlWriteValue V(double n)=>SqlWriteValue.From(n);
    private static SqlActQuantityCommand.Row Line(long id,double n,string formula="")=>
        new(51,id,71,V(n),V(500),V(11),V(3),formula,HistoricalPrice:10.005,HistoricalWorkPrice:2.5);
    private static SqlActChargeOriginal Header(string mode="sum",bool allocated=false)
    {
        var date=new DateTime(2026,1,1);
        var scope=new SqlActChargeOriginal.Scope(Guid.NewGuid(),7,41,31,"0000000000000001","X","","1",date,date,date,mode,"main",null,"7",null,false,
            ManualTotalCents:allocated ? 50000L : -1L,SmrBySystem:allocated);
        return (SqlActChargeOriginal)typeof(SqlActChargeOriginal).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single()
            .Invoke([scope,51L,SqlActChargeField.Pnr,V(0),true,Array.Empty<SqlWriteValue>(),null,null]);
    }

    private static SqlWriteReceipt Receipt(SqlActQuantityCommand c)=>
        new(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)));
    private static SqlActQuantityCommand Prepare(SqlActQuantityCommand.Original graph,long id,decimal qty,string formula)=>
        SqlActQuantityCommand.CreateFormulaOwnedSchema32(Guid.NewGuid().ToString("N"),graph,Guid.NewGuid(),Owner,
            [new(id,qty,formula,false)],Guid.NewGuid());

    [Fact]
    public void LargeChangedFormulaGraphReusesEveryNativeRootAndOwnInverse()
    {
        var rows=Enumerable.Range(61,150).Select(i=>Line(i,2)).ToArray();
        rows[1]=rows[1] with {Formula="@61"};
        var before=new SqlActQuantityCommand.Original(Header(),rows,[],true);
        var command=Prepare(before,61,6m,"=2*3");
        var fresh=before with {Rows=[rows[0] with {Quantity=V(6),Formula="=2*3"},rows[1] with {Quantity=V(6)},..rows.Skip(2)]};
        var receipt=Receipt(command);
        var proof=Assert.IsType<SqlActQuantityCommand.FormulaReadbackCoverage>(command.ReuseFormulaReadback(41,51,receipt,fresh));
        Assert.Equal(150,proof.OrdinaryPositions.Count);
        Assert.Equal(receipt.Changes.Count,proof.Count);
        Assert.True(command.CanReuseEntireFormulaReceipt(proof,receipt));
        var undo=command.CreateInverse(Owner,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        var inverse=Receipt(undo);
        Assert.True(undo.CanReuseEntireFormulaReceipt(Assert.IsType<SqlActQuantityCommand.FormulaReadbackCoverage>(
            undo.ReuseFormulaReadback(41,51,inverse,before)),inverse));
        Assert.Null(undo.ReuseFormulaReadback(41,51,receipt,before));
        Assert.Null(command.ReuseFormulaReadback(41,51,receipt,fresh with {
            Rows=[..fresh.Rows.Take(149),fresh.Rows[^1] with {Formula="=1+1"}]}));
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public void ExactExtraFormulaAndAggregateCanBeReusedWhenTheirEvidenceIsPresent(bool allocated,bool literal)
    {
        var root=Line(61,2);
        var extra=new SqlActQuantityCommand.FixedExtra(80,90,V(2),V(15),V(0),"@61");
        var p=new SqlActExtraCommand.Position(90,1,"Доп","шт",2,15,true,true,false,true,false,"",false,0,"",false,SystemId:72);
        var evidence=new SqlActExtraCommand.FormulaDeletionEvidence([p],[],[80],null);
        var before=new SqlActQuantityCommand.Original(Header(allocated:allocated),[root],[],true,null,[extra],evidence);
        var cmd=literal ? Prepare(before,90,3,"=1+2") : Prepare(before,61,3,"");
        var receipt=Receipt(cmd);
        var resultingExtra=extra with {Quantity=V(3),Formula=literal?"=1+2":"@61"};
        var fresh=before with {Rows=[literal?root:root with {Quantity=V(3)}],ExtraLines=[resultingExtra],
            LinkedExtraEvidence=literal?null:evidence with {Positions=[p with {Qty=3}]},
            ExtraReadbackOwners=new Dictionary<long,SqlActQuantityCommand.ExtraReadbackOwner>{{90,new(72,V(3))}}};
        var coverage=Assert.IsType<SqlActQuantityCommand.FormulaReadbackCoverage>(cmd.ReuseFormulaReadback(41,51,receipt,fresh));
        Assert.Equal(receipt.Changes.Count,coverage.Count);
        Assert.Contains(80L,coverage.ExtraLines);
        Assert.Contains(90L,coverage.ExtraPositions);
        Assert.Equal(!allocated,cmd.CanReuseEntireFormulaReceipt(coverage,receipt));
        var missing=Assert.IsType<SqlActQuantityCommand.FormulaReadbackCoverage>(cmd.ReuseFormulaReadback(41,51,receipt,
            fresh with {ExtraReadbackOwners=null}));
        Assert.Single(missing.OrdinaryPositions); Assert.Empty(missing.ExtraLines); Assert.Empty(missing.ExtraPositions);
        var changed=Assert.IsType<SqlActQuantityCommand.FormulaReadbackCoverage>(cmd.ReuseFormulaReadback(41,51,receipt,
            fresh with {ExtraReadbackOwners=new Dictionary<long,SqlActQuantityCommand.ExtraReadbackOwner>{{90,new(72,V(Math.BitIncrement(3d)))}}}));
        Assert.Empty(changed.ExtraPositions); // leave exact native SQL fallback
        Assert.Null(cmd.ReuseFormulaReadback(41,51,receipt,fresh with {ExtraLines=[resultingExtra with {Formula="=3"}]}));
        Assert.Null(cmd.ReuseFormulaReadback(41,51,receipt,fresh with {ExtraLines=[resultingExtra with {Price=V(Math.BitIncrement(15d))}]}));

        var undo=cmd.CreateInverse(Owner,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        var restored=before with {ExtraReadbackOwners=new Dictionary<long,SqlActQuantityCommand.ExtraReadbackOwner>{{90,new(72,V(2))}}};
        var inverse=Receipt(undo);
        var undoCoverage=Assert.IsType<SqlActQuantityCommand.FormulaReadbackCoverage>(undo.ReuseFormulaReadback(41,51,inverse,restored));
        Assert.Equal(inverse.Changes.Count,undoCoverage.Count);
        Assert.Equal(!allocated,undo.CanReuseEntireFormulaReceipt(undoCoverage,inverse));
    }

    [Fact]
    public void StandaloneExtraLiteralUsesTheSamePhysicalSnapshotProof()
    {
        var header=Header();
        var p=new SqlActExtraCommand.Position(90,1,"Доп","шт",2,15,true,true,false,true,false,"",false,0,"",false,SystemId:72);
        var l=new SqlActExtraCommand.Line(80,90,2,"=1+1",15,0);
        var original=new SqlActExtraCommand.Original(header,72,"system",0,0,[p],[l],[]);
        var command=SqlActExtraCommand.SetQuantity(Guid.NewGuid().ToString("N"),original,90,3m,Guid.NewGuid(),Owner,"=1+2");
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)));
        var extra=new SqlActQuantityCommand.FixedExtra(80,90,V(3),V(15),V(0),"=1+2");
        var fresh=new SqlActQuantityCommand.Original(header,[],[],true,null,[extra])
        {ExtraReadbackOwners=new Dictionary<long,SqlActQuantityCommand.ExtraReadbackOwner>{{90,new(72,V(3))}}};
        var coverage=Assert.IsType<SqlActQuantityCommand.FormulaReadbackCoverage>(command.ReuseFormulaReadback(41,51,receipt,fresh));
        Assert.Equal(3,coverage.Count);
        Assert.Contains(80L,coverage.ExtraLines); Assert.Contains(90L,coverage.ExtraPositions);
        Assert.Null(command.ReuseFormulaReadback(41,51,receipt,fresh with {ExtraLines=[extra with {Formula="=3"}]}));
        Assert.Null(command.ReuseFormulaReadback(41,51,receipt,fresh with {ExtraLines=[extra with {LineId=81}]}));
        Assert.Null(command.ReuseFormulaReadback(41,51,receipt,fresh with {ExtraReadbackOwners=null}));
        Assert.Null(command.ReuseFormulaReadback(41,51,receipt,fresh with {
            ExtraReadbackOwners=new Dictionary<long,SqlActQuantityCommand.ExtraReadbackOwner>{{90,new(73,V(3))}}}));
    }

    [Fact]
    public void StructuralFormulaClearNeverInfersGlobalDeletionFromMissingActLine()
    {
        var root=Line(61,2);
        var extra=new SqlActQuantityCommand.FixedExtra(80,90,V(2),V(15),V(0),"@61");
        var p=new SqlActExtraCommand.Position(90,1,"Доп","шт",2,15,true,true,false,true,false,"",false,0,"",false,SystemId:72);
        var before=new SqlActQuantityCommand.Original(Header(),[root],[],true,null,[extra],new([p],[],[80],null));
        var cmd=Prepare(before,61,0,"");
        var receipt=Receipt(cmd);
        Assert.True(cmd.IsStructural);
        var fresh=before with {Rows=[root with {Quantity=SqlWriteValue.From(null),HistoricalPrice=null,HistoricalWorkPrice=null}],
            ExtraLines=[],LinkedExtraEvidence=null,ExtraReadbackOwners=new Dictionary<long,SqlActQuantityCommand.ExtraReadbackOwner>()};
        var proof=Assert.IsType<SqlActQuantityCommand.FormulaReadbackCoverage>(cmd.ReuseFormulaReadback(41,51,receipt,fresh));
        Assert.Single(proof.OrdinaryPositions);
        Assert.Empty(proof.ExtraPositions);
        Assert.Empty(proof.ExtraLines);
        Assert.False(cmd.CanReuseEntireFormulaReceipt(proof,receipt));
    }
}
