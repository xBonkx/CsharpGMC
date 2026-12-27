using System.Data;
using System.Data.Common;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class EstimatePaletteTransportTests
{
    [Fact]
    public void TestTransportChangesOnlyTheExactTypedRequestedRows()
    {
        const string values=SqlPlainPositionRead.EstimatePaletteValuesSource;
        const string json=SqlPlainPositionRead.EstimatePaletteJsonSource;
        var baseline=SqlPlainPositionRead.EstimatePaletteSql(values);
        var candidate=SqlPlainPositionRead.EstimatePaletteSql(json);
        Assert.Equal(2,baseline.Split(values,StringSplitOptions.None).Length);
        Assert.Equal(baseline.Replace(values,json,StringComparison.Ordinal),candidate);
        Assert.DoesNotContain("{{targets}}",candidate);
        Assert.Contains("CASE WHEN requested.mask=1 THEN p.note ELSE NULL END",candidate);
        Assert.Contains("ORDER BY requested.ordinal;",candidate);
        Assert.Contains("AND c.locked=0 AND ISNULL(p.out_of_kp,0)=0",candidate);
        Assert.Contains("AND c.stage_of IS NULL AND p.stage_src IS NULL",candidate);
        Assert.Contains("WHERE al.position_id=p.id AND a.contract_id<>c.id",candidate);
    }
    [Fact]
    public void CompanyMaterialNoteTransportKeepsExactLegalSqlAndOrdinal()
    {
        const string values="(VALUES {{targets}}) requested(contract_id,position_id,ordinal)";
        const string json=SqlPlainPositionRead.EstimatePaletteJsonSource;
        var baseline=SqlPlainPositionRead.CompanyMaterialNoteSql(values);
        var candidate=SqlPlainPositionRead.CompanyMaterialNoteSql(json);
        Assert.Equal(2,baseline.Split(values,StringSplitOptions.None).Length);
        Assert.Equal(baseline.Replace(values,json,StringComparison.Ordinal),candidate);
        Assert.Contains("p.[cost_note]",candidate);
        Assert.Contains("CASE WHEN c.kind=N'kp' THEN p.extra_json END",candidate);
        Assert.Contains("pr.position_id=p.id AND pr.cost_price IS NULL",candidate);
        Assert.Contains("ORDER BY requested.ordinal;",candidate);
        Assert.DoesNotContain("{{targets}}",candidate);
        Assert.DoesNotContain("HOLDLOCK",candidate);
    }

    [Fact]
    public void CompanyMaterialNoteOpeningRequiresSameExactPositiveOwnerAndTargets()
    {
        using var conn=new SqlConnection();
        using var tx=new Transaction(conn);
        using var next=new Transaction(conn);
        using var weaker=new Transaction(conn,IsolationLevel.ReadCommitted);
        using var second=new SqlConnection();
        var epoch=Guid.NewGuid();var cursor=new SqlWriteFeedCursor(epoch,19,4,43);
        var partial=new SqlWriteFeedCursor(epoch,19,4,43,21,20,Guid.NewGuid());
        var owner=new SqlSectionIdentity(27,2,epoch,"","kp",2,null,null,"",null,null,null,false,true);
        var full=Enumerable.Range(1,1248).Select(id=>(ContractId:27L,PositionId:(long)id)).ToArray();
        var exact=new SqlPlainPositionRead.CompanyRootExclusion(tx,owner,cursor);
        bool Use(SqlPlainPositionRead.CompanyRootExclusion? proof,IReadOnlyList<(long,long)>? ids=null) =>
            SqlPlainPositionRead.CanReadCompanyMaterialNotes(conn,tx,epoch,ids??full,proof);
        Assert.True(Use(exact));
        Assert.False(Use(null));
        Assert.False(Use(exact,[]));
        Assert.False(Use(exact,[(27,1),(27,1)]));
        Assert.False(Use(exact,[(27,1),(27,0)]));
        Assert.False(Use(exact,[(27,1),(28,2)]));
        Assert.False(Use(new(tx,owner with {CompanyId=null},cursor)));
        Assert.False(Use(new(tx,owner with {Locked=true},cursor)));
        Assert.False(Use(new(tx,owner with {AgreementId=3},cursor)));
        Assert.False(Use(new(tx,owner with {BaseContractId=3},cursor)));
        Assert.False(Use(new(tx,owner with {AnnexNumber="1"},cursor)));
        Assert.False(Use(new(tx,owner,partial)));
        Assert.False(Use(new(next,owner,cursor)));
        Assert.False(SqlPlainPositionRead.CanReadCompanyMaterialNotes(conn,weaker,epoch,full,new(weaker,owner,cursor)));
        Assert.False(SqlPlainPositionRead.CanReadCompanyMaterialNotes(second,tx,epoch,full,exact));
        Assert.False(SqlPlainPositionRead.CanReadCompanyMaterialNotes(conn,tx,Guid.NewGuid(),full,exact));
        int packet=SqlPlainPositionRead.EstimatePalettePacketSize(conn,tx,epoch,full,exact);
        Assert.Equal(new[]{1024,224},full.Chunk(packet).Select(chunk=>chunk.Length));
        Assert.True(SqlPlainPositionRead.EstimatePaletteUsesJson(packet,1024));
        Assert.False(SqlPlainPositionRead.EstimatePaletteUsesJson(packet,224));
        // A proven large company material-note opening keeps even its small
        // tail in the same transport; the Estimate palette policy is unchanged.
        foreach(int count in new[]{1,224,256,257,1024})
        {
            Assert.True(SqlPlainPositionRead.CompanyMaterialNoteUsesJson(packet,count));
            Assert.False(SqlPlainPositionRead.CompanyMaterialNoteUsesJson(256,count));
        }
        Assert.False(SqlPlainPositionRead.CompanyMaterialNoteUsesJson(packet,0));
        Assert.False(SqlPlainPositionRead.CompanyMaterialNoteUsesJson(packet,1025));
        Assert.False(SqlPlainPositionRead.CompanyMaterialNoteUsesJson(
            SqlPlainPositionRead.EstimatePalettePacketSize(conn,tx,epoch,full[..1023],exact),224));
    }

    [Theory]
    [InlineData(false,false,false)]
    [InlineData(true,false,false)]
    [InlineData(true,true,false)]
    [InlineData(true,true,true)]
    public void CompanyProcurementTransportKeepsOriginalMasksAndEligibility(bool fact,bool markup,bool plan)
    {
        const string values="FROM (VALUES {{targets}}) requested(contract_id,position_id,ordinal{{maskColumn}}) JOIN dbo.positions p ON p.id=requested.position_id";
        var json="FROM "+SqlPlainPositionRead.EstimatePaletteJsonSource+" JOIN dbo.positions p ON p.id=requested.position_id";
        var baseline=SqlPlainPositionRead.ProcurementProjectionSql(true,true,true,markup,plan,fact);
        var candidate=SqlPlainPositionRead.ProcurementProjectionSql(true,true,true,markup,plan,fact,jsonPacket:true);
        Assert.Equal(2,baseline.Split(values,StringSplitOptions.None).Length);
        Assert.Equal(baseline.Replace(values,json,StringComparison.Ordinal),candidate);
        Assert.DoesNotContain("{{targets}}",candidate);
        Assert.Contains("requested.mask & 8192",candidate);
        Assert.Contains("pr.supplier_id",candidate);
        if(fact)
        {
            Assert.Contains("admitted.mask & 128",candidate);
            Assert.Contains("requested.mask & ~128",candidate);
            Assert.Contains("fact_child",candidate);
        }
        if(markup)Assert.Contains("p.formulas",candidate);
        if(plan)Assert.Contains("p.purchase_price",candidate);
    }

    [Fact]
    public void CompanyProcurementOpeningRequiresSameOwnerAndExactNativeMasks()
    {
        using var conn=new SqlConnection();
        using var tx=new Transaction(conn);
        using var next=new Transaction(conn);
        var epoch=Guid.NewGuid();var cursor=new SqlWriteFeedCursor(epoch,19,4,43);
        var owner=new SqlSectionIdentity(27,2,epoch,"","kp",2,null,null,"",null,null,null,false,true);
        var exact=new SqlPlainPositionRead.CompanyRootExclusion(tx,owner,cursor);
        var full=Enumerable.Range(1,421).Select(id=>(ContractId:27L,PositionId:(long)id)).ToArray();
        const SqlPositionFeedFields supplier=SqlPositionFeedFields.Supplier,fact=SqlPositionFeedFields.Supplier|SqlPositionFeedFields.FactCost;
        bool Use(SqlPlainPositionRead.CompanyRootExclusion? proof,SqlPositionFeedFields mask=fact,IReadOnlyList<(long,long)>? ids=null) =>
            SqlPlainPositionRead.CanReadCompanyMaterialsProcurement(conn,tx,epoch,ids??full,mask,proof);
        Assert.True(Use(exact));Assert.True(Use(exact,supplier));
        Assert.False(Use(exact,SqlPositionFeedFields.FactCost));
        Assert.False(Use(exact,fact|SqlPositionFeedFields.ProcurementNote));
        Assert.False(Use(exact,ids:[]));Assert.False(Use(exact,ids:[(27,1),(27,1)]));
        Assert.False(Use(exact,ids:[(27,1),(28,2)]));Assert.False(Use(exact,ids:[(27,0)]));
        Assert.False(Use(null));Assert.False(Use(new(next,owner,cursor)));
        Assert.False(Use(new(tx,owner with {CompanyId=null},cursor)));
        Assert.False(Use(new(tx,owner with {Locked=true},cursor)));
        Assert.False(Use(new(tx,owner with {AgreementId=3},cursor)));
        Assert.False(Use(new(tx,owner with {BaseContractId=3},cursor)));
        Assert.False(SqlPlainPositionRead.CanReadCompanyMaterialsProcurement(conn,tx,Guid.NewGuid(),full,fact,exact));
        using var command=new SqlCommand();
        SqlPlainPositionRead.BindCompanyMaterialsProcurementJson(command,[(27,3),(27,1)],fact);
        Assert.Equal(2,command.Parameters.Count);
        using var request=JsonDocument.Parse((string)command.Parameters["@palette"].Value);
        var rows=request.RootElement.EnumerateArray().ToArray();
        Assert.Equal(new[]{0,1},rows.Select(row=>row.GetProperty("ordinal").GetInt32()));
        Assert.Equal(new long[]{3,1},rows.Select(row=>row.GetProperty("position_id").GetInt64()));
        Assert.Equal(new[]{8320,8320},rows.Select(row=>row.GetProperty("mask").GetInt32()));
        using var rejected=new SqlCommand();
        Assert.Throws<ArgumentException>(()=>SqlPlainPositionRead.BindCompanyMaterialsProcurementJson(rejected,[(27,1)],SqlPositionFeedFields.FactCost));
        Assert.Throws<ArgumentException>(()=>SqlPlainPositionRead.BindCompanyMaterialsProcurementJson(rejected,[(27,1),(28,2)],fact));
        Assert.Throws<ArgumentException>(()=>SqlPlainPositionRead.BindCompanyMaterialsProcurementJson(rejected,[(27,1),(27,1)],fact));
        Assert.Equal(0,rejected.Parameters.Count);
    }

    private sealed class Transaction(DbConnection connection,IsolationLevel isolation=IsolationLevel.Snapshot) : DbTransaction
    {
        protected override DbConnection DbConnection=>connection;
        public override IsolationLevel IsolationLevel=>isolation;
        public override void Commit()=>throw new NotSupportedException();
        public override void Rollback()=>throw new NotSupportedException();
    }

    [Fact]
    public void FullCompanySnapshotRequiredForLargePaletteAndSmallTailKeepsValues()
    {
        using var conn=new SqlConnection();
        using var tx=new Transaction(conn);
        using var next=new Transaction(conn);
        using var weaker=new Transaction(conn,IsolationLevel.ReadCommitted);
        using var otherConn=new SqlConnection();
        var epoch=Guid.NewGuid();var cursor=new SqlWriteFeedCursor(epoch,19,4,43);
        var partial=new SqlWriteFeedCursor(epoch,19,4,43,21,20,Guid.NewGuid());
        var owner=new SqlSectionIdentity(27,2,epoch,"","kp",2,null,null,"",null,null,null,false,true);
        var full=Enumerable.Range(1,2323).Select(id=>(ContractId:27L,PositionId:(long)id)).ToArray();
        var exact=new SqlPlainPositionRead.CompanyRootExclusion(tx,owner,cursor);
        int Packet(SqlPlainPositionRead.CompanyRootExclusion? proof,IReadOnlyList<(long ContractId,long PositionId)>? selection=null) =>
            SqlPlainPositionRead.EstimatePalettePacketSize(conn,tx,epoch,selection??full,proof);
        Assert.Equal(1024,Packet(exact));
        Assert.Equal(1024,Packet(exact,full[..1024]));
        Assert.Equal(256,Packet(exact,full[..1023]));
        Assert.Equal(256,Packet(null));
        Assert.Equal(256,Packet(new(tx,owner with {CompanyId=null},cursor)));
        Assert.Equal(256,Packet(new(tx,owner with {Locked=true},cursor)));
        Assert.Equal(256,Packet(new(tx,owner,partial)));
        Assert.Equal(256,Packet(new(next,owner,cursor)));
        Assert.Equal(256,SqlPlainPositionRead.EstimatePalettePacketSize(conn,weaker,epoch,full,new(weaker,owner,cursor)));
        Assert.Equal(256,SqlPlainPositionRead.EstimatePalettePacketSize(otherConn,tx,epoch,full,exact));
        Assert.Equal(256,SqlPlainPositionRead.EstimatePalettePacketSize(conn,tx,Guid.NewGuid(),full,exact));
        var changed=full.ToArray();changed[^1]=(28,full[^1].PositionId);
        Assert.Equal(256,Packet(exact,changed));changed[^1]=full[0];Assert.Equal(256,Packet(exact,changed));
        foreach(int count in new[]{1,256,257,1024,1025})
        {
            Assert.False(SqlPlainPositionRead.EstimatePaletteUsesJson(256,count));
            Assert.Equal(count is >256 and <=1024,SqlPlainPositionRead.EstimatePaletteUsesJson(1024,count));
        }
        Assert.Equal(new[]{1024,1024,275},full.Chunk(Packet(exact)).Select(chunk=>chunk.Length));
        Assert.Equal(new[]{1024,1},full[..1025].Chunk(Packet(exact,full[..1025])).Select(chunk=>chunk.Length));
    }

    [Fact]
    public void SharedJsonBinderKeepsTypedOwnerAndExactOrderAndRejectsAmbiguousTargets()
    {
        using var command=new SqlCommand();
        SqlPlainPositionRead.BindEstimatePaletteJson(command,[(27,3),(27,1),(27,7)],[0,1,0]);
        Assert.Equal(2,command.Parameters.Count);
        Assert.Equal(SqlDbType.BigInt,command.Parameters["@contract"].SqlDbType);
        Assert.Equal(27L,(long)command.Parameters["@contract"].Value);
        Assert.Equal(SqlDbType.NVarChar,command.Parameters["@palette"].SqlDbType);Assert.Equal(-1,command.Parameters["@palette"].Size);
        using var request=JsonDocument.Parse((string)command.Parameters["@palette"].Value);
        var rows=request.RootElement.EnumerateArray().ToArray();
        Assert.Equal(new long[]{3,1,7},rows.Select(row=>row.GetProperty("position_id").GetInt64()));
        Assert.Equal(new[]{0,1,2},rows.Select(row=>row.GetProperty("ordinal").GetInt32()));
        Assert.Equal(new[]{0,1,0},rows.Select(row=>row.GetProperty("mask").GetInt32()));
        using var rejected=new SqlCommand();
        Assert.Throws<ArgumentException>(()=>SqlPlainPositionRead.BindEstimatePaletteJson(rejected,[(27,3),(28,1)],[1,1]));
        Assert.Throws<ArgumentException>(()=>SqlPlainPositionRead.BindEstimatePaletteJson(rejected,[(27,3),(27,3)],[1,1]));
        Assert.Throws<ArgumentException>(()=>SqlPlainPositionRead.BindEstimatePaletteJson(rejected,[(27,0)],[1]));
        Assert.Throws<ArgumentException>(()=>SqlPlainPositionRead.BindEstimatePaletteJson(rejected,[(27,3)],[2]));
        Assert.Throws<ArgumentException>(()=>SqlPlainPositionRead.BindEstimatePaletteJson(rejected,[(27,3)],[]));
        Assert.Equal(0,rejected.Parameters.Count);
    }
}
