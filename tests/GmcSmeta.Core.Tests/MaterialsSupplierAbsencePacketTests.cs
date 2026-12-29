using System.Data;
using System.Data.Common;
using System.Text.Json;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialsSupplierAbsencePacketTests
{
    private sealed class Transaction(DbConnection connection,IsolationLevel isolation=IsolationLevel.Snapshot) : DbTransaction
    {
        protected override DbConnection DbConnection=>connection;
        public override IsolationLevel IsolationLevel=>isolation;
        public override void Commit()=>throw new NotSupportedException();
        public override void Rollback()=>throw new NotSupportedException();
    }

    [Fact]
    public void FullCompanyTransportChangesOnlyTheExactOrdinalSource()
    {
        const string values="FROM (VALUES {{targets}}) requested(contract_id,position_id,ordinal{{maskColumn}}) JOIN dbo.positions p ON p.id=requested.position_id";
        string json="FROM "+SqlPlainPositionRead.EstimatePaletteJsonSource+" JOIN dbo.positions p ON p.id=requested.position_id";
        foreach(var flags in new[]{(false,false,false),(true,false,false),(true,true,false),(true,true,true)})
        {
            var ordinary=SqlPlainPositionRead.MaterialSupplierAbsenceSql(flags.Item1,flags.Item2,flags.Item3,jsonPacket:false);
            var packet=SqlPlainPositionRead.MaterialSupplierAbsenceSql(flags.Item1,flags.Item2,flags.Item3,jsonPacket:true);
            Assert.Contains(values,ordinary);
            Assert.Equal(ordinary.Replace(values,json,StringComparison.Ordinal),packet);
            Assert.DoesNotContain("{{targets}}",packet);
            Assert.Contains("LEFT JOIN dbo.procurement pr ON pr.position_id=p.id",packet);
            Assert.Contains("WHERE pr.id IS NULL AND c.id=requested.contract_id",packet);
            Assert.Contains("ORDER BY requested.ordinal",packet);
            Assert.Contains("dbo.movements",packet);
            Assert.Contains("dbo.shipment_lines",packet);
            Assert.Contains("dbo.act_lines",packet);
        }
        // The reused parameter binder preserves exact ordinal, not ID order.
        var targets=Enumerable.Range(1,817).Reverse().Select(i=>(ContractId:13L,PositionId:(long)i)).ToArray();
        using var command=new SqlCommand();
        SqlPlainPositionRead.BindEstimatePaletteJson(command,targets,new int[targets.Length]);
        Assert.Equal(2,command.Parameters.Count);
        Assert.Equal(13L,command.Parameters["@contract"].Value);
        using var encoded=JsonDocument.Parse((string)command.Parameters["@palette"].Value);
        Assert.Equal(targets.Length,encoded.RootElement.GetArrayLength());
        for(var i=0;i<targets.Length;i++)
        {
            var row=encoded.RootElement[i];
            Assert.Equal(i,row.GetProperty("ordinal").GetInt32());
            Assert.Equal(targets[i].PositionId,row.GetProperty("position_id").GetInt64());
            Assert.Equal(0,row.GetProperty("mask").GetInt32());
        }
    }

    [Fact]
    public void LargePacketRequiresSameNativeIndependentCompanyAndBounds()
    {
        using var conn=new SqlConnection();
        using var tx=new Transaction(conn);
        using var next=new Transaction(conn);
        using var foreign=new SqlConnection();
        using var readCommitted=new Transaction(conn,IsolationLevel.ReadCommitted);
        var epoch=Guid.NewGuid();
        var cursor=new SqlWriteFeedCursor(epoch,19,4,43);
        var partial=new SqlWriteFeedCursor(epoch,19,4,43,21,20,Guid.NewGuid());
        var owner=new SqlSectionIdentity(13,2,epoch,"","kp",2,null,null,"",null,null,null,false,true);
        var company=new SqlPlainPositionRead.CompanyRootExclusion(tx,owner,cursor);
        var selected=Enumerable.Range(1,817).Select(i=>(ContractId:13L,PositionId:(long)i)).ToArray();
        int Packet(SqlPlainPositionRead.CompanyRootExclusion? proof,DbConnection connection,DbTransaction transaction,
            Guid? expected,IReadOnlyList<(long ContractId,long PositionId)> targets,bool first=true,bool firstCompany=true) =>
            SqlPlainPositionRead.MaterialSupplierAbsencePacketSize(connection,transaction,expected,targets,proof,first,firstCompany);
        Assert.Equal(1024,Packet(company,conn,tx,epoch,selected));
        Assert.Single(selected.Chunk(Packet(company,conn,tx,epoch,selected)));
        Assert.Equal(4,selected.Chunk(Packet(null,conn,tx,epoch,selected)).Count());
        var max=Enumerable.Range(1,2500).Select(i=>(ContractId:13L,PositionId:(long)i)).ToArray();
        Assert.Equal(3,max.Chunk(Packet(company,conn,tx,epoch,max)).Count());
        Assert.Equal(256,Packet(company,conn,tx,epoch,max.Take(256).ToArray()));
        Assert.Equal(256,Packet(company,conn,tx,epoch,[..max,(13L,2501L)]));
        Assert.Equal(256,Packet(company,conn,next,epoch,selected));
        Assert.Equal(256,Packet(company,foreign,tx,epoch,selected));
        Assert.Equal(256,Packet(company,conn,tx,Guid.NewGuid(),selected));
        Assert.Equal(256,Packet(company,conn,tx,null,selected));
        Assert.Equal(256,Packet(company,conn,tx,epoch,selected,first:false));
        Assert.Equal(256,Packet(company,conn,tx,epoch,selected,firstCompany:false));
        Assert.Equal(256,Packet(company,conn,tx,epoch,[..selected,(13L,0L)]));
        Assert.Equal(256,Packet(company,conn,tx,epoch,[..selected,selected[0]]));
        Assert.Equal(256,Packet(company,conn,tx,epoch,[..selected,(14L,999L)]));
        Assert.Equal(256,Packet(new(readCommitted,owner,cursor),conn,readCommitted,epoch,selected));
        Assert.Equal(256,Packet(new(tx,owner,partial),conn,tx,epoch,selected));
        foreach(var denied in new[]{owner with {CompanyId=null},owner with {Locked=true},owner with {StageOf=40},
            owner with {AgreementId=2},owner with {BaseContractId=4},owner with {Kind="main"},owner with {Form="dop"},owner with {AnnexNumber="1"}})
            Assert.Equal(256,Packet(new(tx,denied,cursor),conn,tx,epoch,selected));
    }

    [Fact]
    public void CompanyRootSubsetOmitsOnlyProvenComponentsOfTheExactLargeAbsenceSnapshot()
    {
        using var conn=new SqlConnection();using var tx=new Transaction(conn);using var next=new Transaction(conn);
        var epoch=Guid.NewGuid();var cursor=new SqlWriteFeedCursor(epoch,19,4,43);
        var owner=new SqlSectionIdentity(13,2,epoch,"","kp",2,null,null,"",null,null,null,false,true);
        var proof=new SqlPlainPositionRead.CompanyRootExclusion(tx,owner,cursor);
        CostMaterialsPosition Row(long i,long? parent)=>new(i,11,parent,"item","m",1m,2m,null,null,"","","",false);
        var rows=Enumerable.Range(1,818).Select(i=>Row(i,i==1?null:1)).ToDictionary(r=>r.Id);
        var ids=rows.Keys.Reverse().ToArray();
        IReadOnlyList<long> Select(SqlPlainPositionRead.CompanyRootExclusion? ownerProof= null,DbTransaction? transaction=null,
            Guid? expected=null,IReadOnlyList<long>? keys=null,bool first=true,bool companyFirst=true) =>
            SqlPlainPositionRead.CompanyMaterialSupplierAbsenceRootTargets(conn,transaction??tx,13,expected??epoch,keys??ids,rows,ownerProof,
                first,companyFirst);
        Assert.Equal(new long[]{1},Select(proof));
        Assert.Same(ids,Select());
        Assert.Same(ids,Select(proof,next));
        Assert.Same(ids,Select(proof,expected:Guid.NewGuid()));
        Assert.Same(ids,Select(proof,first:false));Assert.Same(ids,Select(proof,companyFirst:false));
        var small=ids.Take(256).ToArray();Assert.Same(small,Select(proof,keys:small));
        var duplicate=ids.Append(ids[0]).ToArray();Assert.Same(duplicate,Select(proof,keys:duplicate));
        foreach(var denied in new[]{owner with {CompanyId=null},owner with {Locked=true},owner with {StageOf=40},owner with {AgreementId=2},owner with {BaseContractId=4},owner with {Kind="main"}})
            Assert.Same(ids,Select(new(tx,denied,cursor)));
        var child=rows[2];rows[2]=child with {SystemId=12};Assert.Same(ids,Select(proof));rows[2]=child;
        rows[2]=child with {NativeProcurementId=9};Assert.Same(ids,Select(proof));rows[2]=child;
        rows.Remove(2);Assert.Same(ids,Select(proof));rows[2]=child;
        var onlyChildren=ids.Where(id=>id!=1).ToArray();Assert.Empty(Select(proof,keys:onlyChildren));
    }
    [Fact]
    public void OpeningAlonePassesTheNativeExclusionAndBothTransportsUseOneDecoder()
    {
        var feed=AppResourceSource.ReadSource("EstimateView.ScopedMaterialsFeed.cs");
        Assert.Contains("var companyRootExclusion=CaptureMaterialsCompanyRootExclusion(tx,contract,kind,checkpoint,common,articles,stageGroupHint)",feed);
        Assert.Contains("ReadScopedMaterialsSuppliers(conn, tx, contract, data, cursor, enabledKinds, token, companyFirstHint,companyRootExclusion)",feed);
        var app=AppResourceSource.ReadSource("EstimateView.Materials.Supplier.cs");
        Assert.Contains("companyFirstHint && companyRootExclusion is not null",app);
        Assert.Contains("company:companyRootExclusion,expectedEpoch:cursor.ProtocolEpoch",app);
        Assert.Contains("combinedBudget = budget.Fork()",app);
        Assert.Contains("absent.Clear()",app);
        var ack=AppResourceSource.ReadSource("EstimateView.ScopedMaterialsAckReadback.cs");
        Assert.DoesNotContain("companyRootExclusion",ack);
    }
}
