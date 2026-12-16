using GmcSmeta.Core.Db;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class AdjustedActPropertiesSourceTests
{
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
            evidence=evidence with { TagId=5,OrdinaryTaggedPeers="peer-headers-and-lines" };
        }
        var n=new SqlActPropertiesCommand.Native(identity,4,"old","","",evidence);
        var basis=new SqlActPropertiesCommand.Original(n,null!,"");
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
        if(ordinaryTagged)
        {
            var peers=Assert.Single(inverse.Intent.Expectations.Where(e=>e.Target.Field=="ordinary_tagged_properties_peers"));
            Assert.Contains(peers,command.Intent.Expectations);
            Assert.DoesNotContain(peers,Command(basis with { Native=n with { Adjusted=evidence with
                { OrdinaryTaggedPeers="changed peer money" } } }).Intent.Expectations);
        }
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
        Assert.Contains("readback.Adjusted!=n.Adjusted",source[journal..]);
    }
}
