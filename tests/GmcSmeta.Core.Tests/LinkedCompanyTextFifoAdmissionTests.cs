using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class LinkedCompanyTextFifoAdmissionTests
{
    [Fact]
    public void LinkedCompanyGateRequiresActualNativeLeafAndPureExistingFifo()
    {
        // Source integration guard: actual WPF/SQL speed and refusal scenarios
        // are verified separately, not simulated by this source test.
        var text=AppResourceSource.ReadSource("EstimateView.CostTabIdentity.cs");
        Assert.Contains("document.MoneyFromStages || original.Owner.CompanyId is >0",text);
        Assert.Contains("""mode=="estimate" && LinkedCompanyEstimateTextScope""",text);
        Assert.Contains("document.MoneyFromStages && !linkedEstimate",text);
        Assert.Contains("financial.Identity!=owner || financial.FixtureNonce!=original.Nonce",text);
        Assert.Contains("native is not {Parent:null,StageSource:null,SourceOwner:null,Outside:false}",text);
        Assert.Contains("original.HasChildren(row.Id)",text);
        Assert.Contains("displayed.Source==document.Rows[displayed.Source.SortKey]",text);
        Assert.Contains("burst.CompanyRows is null && burst.PurchasePair is null && burst.CostTabOwner is null",text);
        Assert.Contains("OrdinaryIdentityTextPrefix(burst,id)",text);
        Assert.Contains("SqlEstimateIdentityCommand.CanFollowOrdinaryTextQueue(a.Command,next)",text);
    }

    [Fact]
    public void CompanyRootTextKeepsNativeCatalogMembershipAndDistinctPhysicalRows()
    {
        var nonce=Guid.NewGuid().ToString("N");var epoch=Guid.NewGuid();var session=Guid.NewGuid();
        var owner=new SqlSectionIdentity(13,2,epoch,"kp","kp",8,null,null,"",null,null,null,false,true);
        static SqlWriteValue V(object? v)=>SqlWriteValue.From(v);
        static SqlEstimateIdentityOriginal.Row Row(long id,long? parent=null,bool outside=false,long? stageSource=null) =>
            new(id,3,parent,stageSource,outside,V("A"),V("m"),V(71L),V(8d),V(null),V("{}"),V("{}"));
        var original=new SqlEstimateIdentityOriginal(nonce,owner,[Row(1),Row(2),Row(3),Row(4,3),Row(5,outside:true),Row(6,stageSource:9)]){EstimateCells=true};
        Assert.True(SqlEstimateIdentityCommand.SupportsEstimateTextBurst(original,1,"name"));
        Assert.True(SqlEstimateIdentityCommand.SupportsCostTabRootText(original,2,"unit"));
        Assert.False(SqlEstimateIdentityCommand.SupportsEstimateTextBurst(original,3,"name"));
        Assert.False(SqlEstimateIdentityCommand.SupportsCostTabRootText(original,4,"unit"));
        Assert.False(SqlEstimateIdentityCommand.SupportsCostTabRootText(original,5,"name"));
        Assert.False(SqlEstimateIdentityCommand.SupportsCostTabRootText(original,6,"name"));
        var signed=new SqlEstimateIdentityOriginal(nonce,owner with {Locked=true},[Row(1)]){EstimateCells=true};
        Assert.False(SqlEstimateIdentityCommand.SupportsEstimateTextBurst(signed,1,"name"));

        SqlWritePreparedCommand Prepare(SqlEstimateIdentityOriginal basis,long id,string field,string input,Guid actor)
        {
            var command=SqlEstimateIdentityCommand.Create(basis,field,[id],input,Guid.NewGuid(),actor);
            return SqlWriteExecutor.Prepare(command.Intent,command);
        }
        var a=Prepare(original,1,"name","B",session);
        var b=Prepare(original,2,"unit","kg",session);
        var membership=new SqlWriteScopeKey(SqlWriteEntity.Contract,owner.ContractId,SqlWriteScopeRole.Membership);
        Assert.Contains(new SqlWriteScopeRequest(membership,SqlWriteLockMode.Exclusive),a.DomainScope.Requests);
        Assert.Contains(new SqlWriteScopeRequest(membership,SqlWriteLockMode.Exclusive),b.DomainScope.Requests);
        Assert.True(a.DomainScope.ConflictsWith(b.DomainScope));
        Assert.True(SqlEstimateIdentityCommand.CanFollowOrdinaryTextQueue(a,b));
        Assert.True(SqlEstimateIdentityCommand.CanFollowOrdinaryTextQueue(b,a));
        Assert.False(SqlEstimateIdentityCommand.CanFollowOrdinaryTextQueue(a,Prepare(original,1,"unit","kg",session)));
        Assert.False(SqlEstimateIdentityCommand.CanFollowOrdinaryTextQueue(a,Prepare(original,2,"unit","kg",Guid.NewGuid())));
        var replaced=new SqlEstimateIdentityOriginal(nonce,owner,original.Rows.Values){EstimateCells=true};
        Assert.False(SqlEstimateIdentityCommand.CanFollowOrdinaryTextQueue(a,Prepare(replaced,2,"unit","kg",session)));
    }
}
