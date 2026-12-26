using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class CompanyLinkedQuantityExclusionTests
{
    [Fact]
    public void FreshLinkedTerminalDirectStageOnlyProvesEmptyIndependentCompanyQuantityRole()
    {
        var epoch=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");
        var owner=new SqlSectionIdentity(13,2,epoch,"","kp",2,null,null,"",null,null,null,false,true);
        SqlFinancialGraphOriginal Basis(SqlSectionIdentity identity,long? stageSource,bool stagePresent=true)
        {
            var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>
            {
                [new(SqlWriteEntity.Contract,13,"stage_of")]=SqlWriteValue.From(null),
                [new(SqlWriteEntity.Contract,13,"object_id")]=SqlWriteValue.From(2L)
            };
            if(stagePresent)cells.Add(new(SqlWriteEntity.Contract,40,"stage_of"),SqlWriteValue.From(stageSource));
            return new(nonce,identity,new(13,cells)){EstimateCells=true};
        }
        // This is a scalar predicate only, and the actual reader below must
        // first prove the whole current native terms and the changed rows.
        var linked=Basis(owner,13);
        Assert.True(SqlFinancialGraphCommand.VerifiedDirectStageExcludesCompanyQuantities(linked,owner));
        Assert.False(SqlFinancialGraphCommand.VerifiedDirectStageExcludesCompanyQuantities(Basis(owner,99),owner));
        Assert.False(SqlFinancialGraphCommand.VerifiedDirectStageExcludesCompanyQuantities(Basis(owner,null),owner));
        Assert.False(SqlFinancialGraphCommand.VerifiedDirectStageExcludesCompanyQuantities(Basis(owner,null,false),owner));
        Assert.False(SqlFinancialGraphCommand.VerifiedDirectStageExcludesCompanyQuantities(linked,owner with {CompanyId=9}));
        foreach(var other in new[]{owner with {CompanyId=null},owner with {StageOf=7},owner with {Locked=true},
            owner with {AgreementId=5},owner with {BaseContractId=3},owner with {Form="other"},owner with {AnnexNumber="2"}})
            Assert.False(SqlFinancialGraphCommand.VerifiedDirectStageExcludesCompanyQuantities(Basis(other,13),other));
        Assert.False(SqlFinancialGraphCommand.SupportsDirectCompanyQuantity(linked with {
            IndependentCompanyQuantities=System.Collections.Frozen.FrozenSet<long>.Empty},4718));
        Assert.False(SqlFinancialGraphCommand.SupportsCell(linked,4718,"qty"));

        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx")))root=root.Parent;
        Assert.NotNull(root);
        string Read(string path)=>File.ReadAllText(Path.Combine(root!.FullName,path));
        var source=Read("src/GmcSmeta.Core/Db/SqlFinancialGraphCommand.LinkedPublication.cs");
        var actual=source.Split("internal SqlFinancialGraphOriginal? ReadOwnLinkedRootPublication(")[1];
        int current=actual.IndexOf("(terminal=LinkedStageClientMoney.TerminalRead.Capture(conn,tx,graph,ids,token)) is not null",StringComparison.Ordinal),
            proof=actual.IndexOf("VerifiedDirectStageExcludesCompanyQuantities(retained,current)",StringComparison.Ordinal);
        Assert.True(current>=0&&current<proof);
        Assert.Contains("if(retained is null)return null;",actual);
        Assert.Contains("IndependentCompanyQuantities=noCompanyQuantities?FrozenSet<long>.Empty",actual);
        Assert.Contains("ReadIndependentCompanyQuantities(conn,tx,current,token:token)",actual);
        Assert.Contains("AddressedPurchase.CaptureAll(conn,tx,retained,token)",actual);
        Assert.Contains("LinkedStageClientMoney.TryReadOwnTerminal(conn,tx,retained,this,own,session,token,fullParentOrders,terminal)",actual);
        Assert.Contains("AND NOT EXISTS(SELECT 1 FROM dbo.contracts linked{hold} WHERE linked.stage_of=c.id)",
            Read("src/GmcSmeta.Core/Db/SqlFinancialGraphCommand.CompanyQuantity.cs"));
        var graph=Read("src/GmcSmeta.Core/Db/SqlLinkedFinancialGraph.cs");
        Assert.Contains("INSERT @owners SELECT id FROM dbo.contracts WHERE id=@owner OR stage_of=@owner",graph);
        Assert.Contains("DecodeWarmLinkedTermsCurrent(reader,graph,token,positionTail:true)",graph);
    }
}
