using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class KsFinancialReadModelTests
{
    private static SqlServerActs.ActInfo Act(long id,long contract,decimal gross,string number="1",bool signed=false)
    {
        var date=new DateTime(2026,1,(int)id);
        return new(id,number,date,date,date,signed,1,gross,ContractId:contract,
            Materials:gross,VatRate:20m,Ks3Net:gross-0.01m,Vat:0.01m,RowsExact:true);
    }

    [Fact]
    public void FullFinancialOverviewReadsOnlyMissingDocumentsAndNeverRepreparesSelectedSignedAct()
    {
        var selected=Act(1,41,12.3456m,signed:true);
        var other=Act(2,42,45.6789m);
        var known=new Dictionary<long,SqlServerActs.ActInfo[]>{{41,[selected]}};
        var calls=new List<long[]>();
        IReadOnlyList<SqlServerActs.ActInfo> Read(long[] missing)
        {
            calls.Add(missing);
            Assert.Equal(new long[]{42,43},missing);
            return [other]; // document 43 is authoritatively empty, not unobserved
        }
        var first=SqlKsReadModel.ReadMissingDocuments(known,[41,42,43],Read,default);
        Assert.Single(calls);
        Assert.Same(selected,first[0]);
        Assert.Same(other,first[1]);
        first[0]=selected with {SourceName="display caption",PreviewKs3Group="draft"};
        first.Clear();
        var second=SqlKsReadModel.ReadMissingDocuments(known,[41,42,43],Read,default);
        Assert.Single(calls); // seed selected: 0 repeat reads; peers: 1 → 0
        Assert.Same(selected,second[0]);
        Assert.Same(other,second[1]);
        Assert.Empty(known[43]);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlKsReadModel.ReadMissingDocuments(known,[41,41],Read,default));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlKsReadModel.ReadMissingDocuments(known,[44],_=>[selected],default));
        Assert.False(known.ContainsKey(44));
    }

    [Fact]
    public void FrozenFinancialRowsReuseOneGroupPreparationWithoutBorrowingMutableOrLaterRows()
    {
        var source=new[]{Act(1,41,12.34m,"1.2",true),Act(2,42,23.45m,"1.10"),Act(3,41,34.56m,"2")};
        var frozen=KsWorkspaceProjection.FreezeActRows(source);
        var groups=KsWorkspaceProjection.Build(frozen);
        Assert.Same(groups,KsWorkspaceProjection.Build(frozen));
        Assert.Equal(KsWorkspaceProjection.Build(source).Select(g=>(g.Key,g.Total,g.Date,g.Signed)),
            groups.Select(g=>(g.Key,g.Total,g.Date,g.Signed)));
        Assert.Equal(new long[]{1,2},groups[0].Acts.Select(a=>a.Id));
        source[0]=source[0] with {Total=999m};
        Assert.False(KsWorkspaceProjection.Build(source)[0].Total==groups[0].Total);
        Assert.NotSame(groups,KsWorkspaceProjection.Build(KsWorkspaceProjection.FreezeActRows(source)));
        Assert.Throws<NotSupportedException>(()=>((IList<SqlServerActs.ActInfo>)groups[0].Acts)[0]=source[0]);
        Assert.Throws<InvalidOperationException>(()=>KsWorkspaceProjection.Build(KsWorkspaceProjection.FreezeActRows([source[0],source[0]])));
    }

    [Fact]
    public void PreparedReportsReuseOnlyTheirOwnGroupOrActAndRetainHistoricalAmounts()
    {
        var acts=KsWorkspaceProjection.FreezeActRows([Act(1,41,120m,"1",true),Act(2,41,240m,"2.1"),
            Act(3,42,360m,"2.2")]);
        var scope=new SqlServerKsContractScope.Scope(41,"X",[],acts);
        var prepared=new KsGroupReport.Prepared(scope);
        Assert.Same(KsWorkspaceProjection.Build(acts),prepared.Groups);
        var full=prepared.Group("2");
        var local=prepared.Group("2",selectedDocumentOnly:true);
        var single=prepared.Single(2);
        Assert.Same(full,prepared.Group("2"));
        Assert.Same(local,prepared.Group("2",selectedDocumentOnly:true));
        Assert.Same(single,prepared.Single(2));
        Assert.NotSame(full,local);
        Assert.Equal(600m,full.PeriodGross);
        Assert.Equal(240m,local.PeriodGross);
        Assert.Equal(240m,single.PeriodGross);
        Assert.Same(full.Previous[0],local.Previous[0]);
        Assert.Equal(119.99m,full.Previous[0].Net); // stored native signed net, not today's VAT calculation
        var changed=new KsGroupReport.Prepared(scope with {Acts=acts.Select(a=>a.Id==2?a with {Total=241m}:a).ToArray()});
        Assert.Equal(601m,changed.Group("2").PeriodGross);
        Assert.Equal(600m,prepared.Group("2").PeriodGross);
    }

    [Fact]
    public void EditorUsesOneExplicitModelAndLegalScopeNeverUpgradesMembershipIntoMoney()
    {
        var source=SqlActAdjustedSignatureAdmissionTests.Source("SqlKsReadModel");
        Assert.Contains("ReferenceEquals(tx,transaction)",source);
        Assert.Contains("schema!=32",source);
        Assert.Contains("var source=legal ?? (membershipOnly?membership:null)",source);
        Assert.Contains("if(membershipOnly) membership=CopyScope(scope,false)",source);
        var legal=SqlActAdjustedSignatureAdmissionTests.Source("SqlServerKsContractScope");
        Assert.Contains("readModel?.FindLegal",legal);
        Assert.Contains("readModel?.ReadActs",legal);
        var signature=SqlActAdjustedSignatureAdmissionTests.Source("SqlActSignatureCommand");
        Assert.Contains("ReadLinkedSignatureLegal(conn,tx,header,token,readModel)",signature);
        var charge=SqlActAdjustedSignatureAdmissionTests.Source("SqlActChargeCommand");
        Assert.Contains("requireOverview:true,membershipOnly:true,readModel:readModel",charge);
    }
}
