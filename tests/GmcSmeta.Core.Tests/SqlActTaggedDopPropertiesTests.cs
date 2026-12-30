using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlActTaggedDopPropertiesTests
{
    [Fact]
    public void TaggedAnnexUsesSharedExactLegalParentAdmission()
    {
        var owner=SqlActAdjustedSignatureAdmissionTests.Source("SqlActChargeCommand");
        Assert.Contains("b.kind=N'main' AND b.object_id=c.object_id",owner);
        Assert.Contains("b.agreement_id=g.id AND b.base_contract_id IS NULL",owner);
        Assert.Contains("b.stage_rest=0 AND DATALENGTH(b.number)>0",SqlActChargeOriginal.DocumentOwnerEligibility);
        Assert.Contains("c.company_id=g.company_id",owner);
        var properties=SqlActAdjustedSignatureAdmissionTests.Source("SqlActPropertiesCommand");
        Assert.Contains("allowSpecialFinancialCharges:true",properties);
        Assert.Contains("SqlActChargeCommand.ReadLegalNativeGraph",properties);
        Assert.Contains("current.Adjusted?.Lines!=original.SelectedLines",properties);
    }

    [Theory]
    [InlineData("main")]
    [InlineData("dop")]
    public void TaggedPropertiesRetainEveryLegalOwnerForStructuralProof(string kind)
    {
        var main=new SqlServerKsContractScope.Document(7,42,"main","MAIN","",null,kind=="main"?"special":"",20m,"");
        var dop=new SqlServerKsContractScope.Document(8,42,"dop","DS","",7,kind=="dop"?"special":"",20m,"");
        var other=dop with { Id=10,Form="" };
        var doc=kind=="main" ? main : dop;
        var date=new DateTime(2026,12,17);
        var identity=new SqlActChargeOriginal.Scope(Guid.NewGuid(),42,doc.Id,3,"v",doc.Number,"special","1.1",
            date,date,date,"sum",kind,doc.BaseContractId,"",kind=="dop"?"MAIN":null,false)
        {
            SpecialForm=SqlActChargeOriginal.RequireSpecialForm("special",9,"special","{}",20,false)
        };
        var evidence=new SqlActPropertiesCommand.AdjustedEvidence(0,"lines","header",9,new(null,null,null),0,0,0);
        var native=new SqlActPropertiesCommand.Native(identity,4,"old","","",evidence);
        var legal=new SqlServerKsContractScope.Scope(doc.Id,"MAIN",[main,dop,other],[]) { LegalAgreementId=3 };
        var basis=new SqlActPropertiesCommand.Original(native,legal,"scope") {
            LegalNativeGraph=new("owners","","native peers"),SelectedLines="lines" };
        var edit=new SqlServerActs.ActDraftEdit("2.1",date,date,date,0,0,0,false,"new","","");
        var command=SqlActPropertiesCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"),basis,edit,Guid.NewGuid(),Guid.NewGuid());
        Assert.True(command.IsStructural);
        foreach(var member in legal.Documents)
        {
            Assert.True(command.PrepareScope(command.Intent).TryGetMode(
                new(SqlWriteEntity.Contract,member.Id,SqlWriteScopeRole.State),out var mode));
            Assert.Equal(SqlWriteLockMode.Exclusive,mode);
        }
        Assert.Contains(command.Intent.Expectations,e=>e.Target.Field=="ks3_properties_native_peers");
        Assert.Contains(command.Intent.Expectations,e=>e.Target.Field=="adjusted_properties_snapshot");
    }
}
