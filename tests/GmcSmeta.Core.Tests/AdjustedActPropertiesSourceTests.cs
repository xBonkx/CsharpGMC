using GmcSmeta.Core.Db;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class AdjustedActPropertiesSourceTests
{
    [Fact]
    public void OrdinaryDsKeepsIndependentAmountsWhileStructuralEditBindsNativePeers()
    {
        var date=new DateTime(2026,12,17);
        var identity=new SqlActChargeOriginal.Scope(Guid.NewGuid(),1,2,3,"v","A","","1",date,date,date,
            "sum","main",null,"",null,false);
        var native=new SqlActPropertiesCommand.Native(identity,4,"old","","");
        var scope=new SqlServerKsContractScope.Scope(2,"A",[new(2,1,"main","A","",null,"",20m,"")],[]);
        var graph=new SqlActChargeCommand.LinkedInitialNativeGraph("owners","","native peers");
        var original=new SqlActPropertiesCommand.Original(native,scope,"legal") { LegalNativeGraph=graph };
        var edit=new SqlServerActs.ActDraftEdit("1",date,date,date,0,0,0,false,"new","","");
        SqlActPropertiesCommand Command(SqlActPropertiesCommand.Original basis,SqlServerActs.ActDraftEdit desired)=>
            SqlActPropertiesCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"),basis,desired,Guid.NewGuid(),Guid.NewGuid());
        var plain=Command(original,edit);
        Assert.Single(plain.Intent.Expectations,e=>e.Target.Field=="properties_identity");
        Assert.DoesNotContain(plain.Intent.Expectations,e=>e.Target.Field is "adjusted_properties_snapshot" or "ks3_properties_native_peers");
        var structural=Command(original,edit with { Number="2" });
        var proof=Assert.Single(structural.Intent.Expectations,e=>e.Target.Field=="ks3_properties_native_peers");
        Assert.DoesNotContain(proof,Command(original with { LegalNativeGraph=graph with { PeerLinesAndHeaders="other" } },
            edit with { Number="2" }).Intent.Expectations);
        Assert.All(plain.Intent.Changes,ch=>Assert.DoesNotContain(ch.Target.Field,new[]{"smr_amount","transport_amount","pnr_amount"}));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PropertiesUndoKeepsTheSameFinancialWitness(bool ordinaryTagged)
    {
        var date=new DateTime(2026,12,16);
        var epoch=Guid.NewGuid();
        var session=Guid.NewGuid();
        var identity=new SqlActChargeOriginal.Scope(epoch,1,2,3,"v","A","","1",date,date,date,
            "sum","main",null,"",null,false,ExplicitGroup:"1",ManualTotalCents:1500)
            { GrossAdjustmentCents=137 };
        var evidence=new SqlActPropertiesCommand.AdjustedEvidence(1,"lines","header",null,new(null,null,null),0,0,0);
        if(ordinaryTagged)
        {
            identity=identity with { Form="custom", ManualTotalCents=-1, GrossAdjustmentCents=0,
                SpecialForm=SqlActChargeOriginal.RequireSpecialForm("custom",5,"custom","{\"ds_per_act\":true}",20,false) };
            evidence=evidence with { TagId=5 };
        }
        var n=new SqlActPropertiesCommand.Native(identity,4,"old","","",evidence);
        var legal=new SqlServerKsContractScope.Scope(2,"A",[new(2,1,"main","A","",null,identity.Form,20m,"")],[]);
        var basis=new SqlActPropertiesCommand.Original(n,legal,"");
        var edit=new SqlServerActs.ActDraftEdit("1",date,date,date,0,0,0,false,"new","","");
        var nonce=Guid.NewGuid().ToString("N");
        SqlActPropertiesCommand Command(SqlActPropertiesCommand.Original original)=>
            SqlActPropertiesCommand.CreateOwnedSchema32(nonce,original,edit,Guid.NewGuid(),session);

        var command=Command(basis);
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes
            .Select(ch=>new SqlWriteAppliedChange(ch.Target,ch.Expected,ch.Desired)));
        var inverse=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        var proof=Assert.Single(command.Intent.Expectations.Where(e=>e.Target.Field=="adjusted_properties_snapshot"));
        Assert.Contains(proof,inverse.Intent.Expectations);
        Assert.DoesNotContain(proof,Command(basis with { Native=n with { Adjusted=evidence with { Lines="peer" } } }).Intent.Expectations);
        Assert.Equal("old",Assert.Single(inverse.Intent.Changes.Where(ch=>ch.Target.Field=="ds_no")).Desired.Value);
    }

    [Fact]
    public void AdjustedPropertiesBindExactEvidenceBeforeAndAfterJournal()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while(dir is not null && !Directory.Exists(Path.Combine(dir.FullName,"src","GmcSmeta.Core")))
            dir=dir.Parent;
        Assert.NotNull(dir);
        var source=File.ReadAllText(Path.Combine(dir.FullName,"src","GmcSmeta.Core","Db","SqlActPropertiesCommand.cs"));
        Assert.Contains("adjusted_properties_snapshot",source);
        Assert.Contains("SqlActLifecycleCommand.ReadNativeDeletionLines",source);
        var journal=source.IndexOf("if(record) SqlWriteReceiptStore.Record",StringComparison.Ordinal);
        Assert.True(journal>0);
        Assert.Contains("readback.Adjusted!=current.Adjusted",source[journal..]);
    }
}
