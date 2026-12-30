using System.Data;
using GmcSmeta.Core.Db;
using Xunit;
using Witness=GmcSmeta.Core.Db.SqlEstimateIdentityCommand.LinkedRestCopyWitness;

namespace GmcSmeta.Core.Tests;

public sealed class LinkedRestCopyWitnessTests
{
    private const long A=4496,AC=7852,B=4489,BC=7849;
    private static readonly long[] Roots=[A,B];
    private static readonly long[] Positions=[A,AC,B,BC];
    private static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
    private static SqlWriteTarget P(long id,string field)=>new(SqlWriteEntity.Position,id,field);
    private static readonly string[] Fields=
        ["name","unit","system_id","stage_src","parent_id","out_of_kp","qty","price","purchase_price","formulas",
        "work_price","work_sell","work_cost"];

    private static readonly string[] Member=["object_id","kind","stage_of","stage_rest","stage_sum","locked","smr_mode"];
    private static readonly string[] Fixed=["object_id","kind","stage_of","stage_rest","stage_sum","locked"];
    private static readonly string[] Absent=["has_child","has_act_line","has_procurement","has_shipment","has_movement","has_signed_act","has_based"];

    // Synthetic exact native graph/row decoder tests, NOT a SQL admission
    // test; no copied-root witness is wired to the live queue by this change.
    private static (SqlFinancialGraphOriginal Basis,SqlWriteFeedCursor Floor) Basis(
        Action<Dictionary<SqlWriteTarget,SqlWriteValue>>? alter=null)
    {
        var owner=new SqlSectionIdentity(13,2,Guid.NewGuid(),"","kp",2,null,null,"",null,null,null,false,true);
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        void Set(SqlWriteEntity entity,long id,string field,object? value)=>cells[new(entity,id,field)]=V(value);
        void Header(long id,long? source,bool rest,bool locked,double? sum,string mode)
        {
            void H(string f,object? value)=>Set(SqlWriteEntity.Contract,id,f,value);
            H("object_id",2L);H("kind","kp");H("stage_of",source);H("stage_rest",rest);H("locked",locked);
            H("stage_sum",sum);H("smr_mode",mode);
        }
        Header(13,null,false,false,null,"sum");
        Header(14,13,true,true,50d,"sum"); // cannot supply fixed non-rest witness
        Header(15,13,false,true,100d,"sum");
        Header(16,13,false,true,200d,"sum");
        Header(17,13,true,false,null,"systems");
        Set(SqlWriteEntity.Object,2,"archived",false);
        foreach(var (system,contract,source) in new (long,long,long?)[]{(591,13,null),(590,13,null),(831,17,591),(830,17,590)})
        {
            Set(SqlWriteEntity.System,system,"contract_id",contract);
            Set(SqlWriteEntity.System,system,"stage_sys_src",source);
        }
        foreach(var (id,source,system,qty,price,plan) in new (long,long?,long,double,double,double?)[]
            {(A,null,591,1,1325,null),(AC,A,831,1,1325,0),(B,null,590,2,533,0),(BC,B,830,2,533,null)})
        {
            void R(string f,object? value)=>Set(SqlWriteEntity.Position,id,f,value);
            R("name","Material");R("unit","ea");R("system_id",system);R("stage_src",source);R("parent_id",null);
            R("out_of_kp",false);R("qty",qty);R("price",price);R("purchase_price",plan);R("formulas","");
            R("work_price",null);R("work_sell",null);R("work_cost",null);
        }
        alter?.Invoke(cells);
        return (new(Guid.NewGuid().ToString("N"),owner,new(13,cells)){EstimateCells=true},
            new SqlWriteFeedCursor(owner.ProtocolEpoch,10,1,7));
    }

    private static DataTable NativeRows(SqlFinancialGraphOriginal basis,Action<DataTable>? alter=null)
    {
        var rows=new DataTable();
        foreach(var f in new[]{"id"}.Concat(Fields).Concat(new[]{"area_manual","extra_json","incoming_count"}).Concat(Absent)
            .Concat(new[]{"member_contract_id","member_stage_sys_src"}).Concat(Member.Select(f=>"member_"+f))
            .Concat(new[]{"member_archived","member_company_id","member_agreement_id","member_base_contract_id"}).Concat(Fixed.Select(f=>"fixed_"+f)))
            rows.Columns.Add(f,typeof(object));
        foreach(var id in Positions)
        {
            var row=rows.NewRow();row["id"]=id;
            foreach(var field in Fields)
                row[field]=basis.Graph.Cells.TryGetValue(P(id,field),out var value)?value.Value??DBNull.Value:DBNull.Value;
            row["area_manual"]=DBNull.Value;row["extra_json"]=id==AC?"{\"m2\":null}":DBNull.Value;
            bool root=id is A or B;
            row["incoming_count"]=root?1L:0L;
            foreach(var field in Absent)row[field]=false;
            long system=id switch{A=>591,AC=>831,B=>590,_=>830};long member=root?13:17;
            object Cell(SqlWriteEntity entity,long key,string field)=>basis.Graph.Cells.TryGetValue(new(entity,key,field),out var value)?value.Value??DBNull.Value:DBNull.Value;
            row["member_contract_id"]=Cell(SqlWriteEntity.System,system,"contract_id");
            row["member_stage_sys_src"]=Cell(SqlWriteEntity.System,system,"stage_sys_src");
            foreach(var f in Member)row["member_"+f]=Cell(SqlWriteEntity.Contract,member,f);
            row["member_archived"]=Cell(SqlWriteEntity.Object,2,"archived");row["member_company_id"]=2L;
            row["member_agreement_id"]=DBNull.Value;row["member_base_contract_id"]=DBNull.Value;
            foreach(var f in Fixed)row["fixed_"+f]=Cell(SqlWriteEntity.Contract,15,f);
            rows.Rows.Add(row);
        }
        alter?.Invoke(rows);
        return rows;
    }
    private static Witness[]? Decode(SqlFinancialGraphOriginal basis,SqlWriteFeedCursor floor,Action<DataTable>? alter=null)
    {
        using var rows=NativeRows(basis,alter);using var reader=rows.CreateDataReader();
        return Witness.Decode(basis,floor,Roots,reader);
    }
    private static DataRow Row(DataTable table,long id)=>table.Rows.Cast<DataRow>().Single(r=>(long)r["id"]==id);

    [Fact]
    public void TwoPhysicalPairsShareExactRestAndFixedTermsButNotTheirRawIdentity()
    {
        var (basis,floor)=Basis();
        var witnesses=Decode(basis,floor);
        Assert.NotNull(witnesses);Assert.Equal(2,witnesses.Length);
        Assert.Collection(witnesses,
            a=>{Assert.Equal(A,a.Root);Assert.Equal(AC,a.Copy);Assert.Equal(17L,a.RestStage);
                Assert.Equal(15L,a.FixedStage);Assert.Equal(100d,a.FixedSum);Assert.True(a.IsFor(basis,floor,A));
                Assert.Equal(V(null),a.NativeValues[P(A,"purchase_price")]);Assert.Equal(V(0d),a.NativeValues[P(AC,"purchase_price")]);
                Assert.Equal(V("{\"m2\":null}"),a.NativeValues[P(AC,"extra_json")]);Assert.False(a.NativeValues.ContainsKey(P(B,"qty")));},
            b=>{Assert.Equal(B,b.Root);Assert.Equal(BC,b.Copy);Assert.Equal(17L,b.RestStage);
                Assert.Equal(15L,b.FixedStage);Assert.Equal(100d,b.FixedSum);Assert.True(b.IsFor(basis,floor,B));
                Assert.Equal(V(0d),b.NativeValues[P(B,"purchase_price")]);Assert.Equal(V(null),b.NativeValues[P(BC,"purchase_price")]);});
        var equalFloor=new SqlWriteFeedCursor(floor.ProtocolEpoch,floor.Version,floor.TrackingStartVersion,floor.JournalTableObjectId);
        Assert.False(witnesses[0].IsFor(basis,equalFloor,A));
        Assert.False(witnesses[0].IsFor(basis with {},floor,A));
        Assert.False(witnesses[0].IsFor(basis,floor,B));
        Assert.True(SqlEstimateIdentityCommand.LinkedQuantitySeries.TryFixedStage(basis.Graph,basis.Identity,default,out var stage,out var sum));
        Assert.Equal(15L,stage);Assert.Equal(100d,sum);
    }

    [Theory]
    [InlineData("additional-copy")]
    [InlineData("missing-copy")]
    [InlineData("wrong-system")]
    [InlineData("child")]
    [InlineData("act-line")]
    [InlineData("signed-stage")]
    [InlineData("signed-owner")]
    [InlineData("locked")]
    [InlineData("non-rest")]
    [InlineData("fixed-rest-target")]
    [InlineData("missing-fixed-stage")]
    [InlineData("copy-outside")]
    [InlineData("missing-price")]
    [InlineData("bad-formula")]
    [InlineData("quantity-formula")]
    [InlineData("archived")]
    public void TopologyAndNativeFinancialIdentityFailClosed(string fault)
    {
        var (basis,floor)=Basis(cells=>
        {
            void Set(SqlWriteEntity e,long id,string field,object? v)=>cells[new(e,id,field)]=V(v);
            switch(fault)
            {
                case "additional-copy":Set(SqlWriteEntity.Position,999,"stage_src",A);break;
                case "missing-copy":Set(SqlWriteEntity.Position,AC,"stage_src",null);break;
                case "wrong-system":Set(SqlWriteEntity.System,831,"stage_sys_src",590L);break;
                case "child":Set(SqlWriteEntity.Position,999,"parent_id",AC);break;
                case "act-line":Set(SqlWriteEntity.ActLine,1,"position_id",AC);break;
                case "signed-stage":Set(SqlWriteEntity.Act,1,"contract_id",17L);Set(SqlWriteEntity.Act,1,"signed",true);break;
                case "signed-owner":Set(SqlWriteEntity.Act,1,"contract_id",13L);Set(SqlWriteEntity.Act,1,"signed",true);break;
                case "locked":Set(SqlWriteEntity.Contract,17,"locked",true);break;
                case "non-rest":Set(SqlWriteEntity.Contract,17,"stage_rest",false);break;
                case "fixed-rest-target":Set(SqlWriteEntity.Contract,17,"stage_sum",50d);break;
                case "missing-fixed-stage":
                    Set(SqlWriteEntity.Contract,15,"locked",false);Set(SqlWriteEntity.Contract,16,"locked",false);break;
                case "copy-outside":Set(SqlWriteEntity.Position,AC,"out_of_kp",true);break;
                case "missing-price":cells.Remove(P(AC,"purchase_price"));break;
                case "bad-formula":Set(SqlWriteEntity.Position,AC,"formulas","{bad");break;
                case "quantity-formula":Set(SqlWriteEntity.Position,AC,"formulas","{\"qty\":\"2+2\"}");break;
                case "archived":Set(SqlWriteEntity.Object,2,"archived",true);break;
            }
        });
        Assert.Null(Decode(basis,floor));
        // A no-copy root still belongs only to the existing no-copy range,
        // never to this new staged rest-copy witness.
        if(fault=="missing-copy")
            Assert.True(SqlEstimateIdentityCommand.LinkedQuantitySeries.TryFixedStage(basis.Graph,basis.Identity,default,out _,out _));
    }

    [Theory]
    [InlineData("stale-qty")]
    [InlineData("null-vs-zero")]
    [InlineData("stale-map")]
    [InlineData("paid")]
    [InlineData("issued")]
    [InlineData("movement")]
    [InlineData("unread-paid")]
    [InlineData("area")]
    [InlineData("area-extra")]
    [InlineData("missing-column")]
    [InlineData("missing-row")]
    [InlineData("duplicate-row")]
    [InlineData("foreign-root-copy")]
    [InlineData("foreign-copy-of-copy")]
    [InlineData("global-copy-missing")]
    [InlineData("foreign-child")]
    [InlineData("foreign-act")]
    [InlineData("unknown-child")]
    [InlineData("signed-member")]
    [InlineData("foreign-base")]
    [InlineData("stale-system-owner")]
    [InlineData("stale-system-source")]
    [InlineData("stale-stage-lock")]
    [InlineData("stale-stage-rest")]
    [InlineData("stale-stage-sum")]
    [InlineData("stale-fixed-sum")]
    [InlineData("stale-company")]
    [InlineData("legal-member")]
    [InlineData("archived-member")]
    public void AuxiliaryNativeRowsCannotBeInferredFromGraph(string fault)
    {
        var (basis,floor)=Basis();
        Assert.Null(Decode(basis,floor,rows=>
        {
            switch(fault)
            {
                case "stale-qty":Row(rows,AC)["qty"]=1.0001d;break;
                case "null-vs-zero":Row(rows,A)["purchase_price"]=0d;break;
                case "stale-map":Row(rows,AC)["formulas"]="{}";break;
                case "paid":Row(rows,A)["has_procurement"]=true;break;
                case "issued":Row(rows,BC)["has_shipment"]=true;break;
                case "movement":Row(rows,AC)["has_movement"]=true;break;
                case "unread-paid":Row(rows,B)["has_procurement"]=DBNull.Value;break;
                case "area":Row(rows,AC)["area_manual"]=0d;break;
                case "area-extra":Row(rows,AC)["extra_json"]="{\"m2\":1}";break;
                case "missing-column":rows.Columns.Remove("has_shipment");break;
                case "missing-row":rows.Rows.Remove(Row(rows,BC));break;
                case "duplicate-row":rows.Rows.Add(Row(rows,AC).ItemArray);break;
                case "foreign-root-copy":Row(rows,A)["incoming_count"]=2L;break;
                case "foreign-copy-of-copy":Row(rows,AC)["incoming_count"]=1L;break;
                case "global-copy-missing":Row(rows,A)["incoming_count"]=0L;break;
                case "foreign-child":Row(rows,AC)["has_child"]=true;break;
                case "foreign-act":Row(rows,A)["has_act_line"]=true;break;
                case "unknown-child":Row(rows,A)["has_child"]=DBNull.Value;break;
                case "signed-member":Row(rows,AC)["has_signed_act"]=true;break;
                case "foreign-base":Row(rows,A)["has_based"]=true;break;
                case "stale-system-owner":Row(rows,AC)["member_contract_id"]=40L;break;
                case "stale-system-source":Row(rows,AC)["member_stage_sys_src"]=590L;break;
                case "stale-stage-lock":Row(rows,AC)["member_locked"]=true;break;
                case "stale-stage-rest":Row(rows,AC)["member_stage_rest"]=false;break;
                case "stale-stage-sum":Row(rows,AC)["member_stage_sum"]=0d;break;
                case "stale-fixed-sum":Row(rows,A)["fixed_stage_sum"]=100.0001d;break;
                case "stale-company":Row(rows,AC)["member_company_id"]=3L;break;
                case "legal-member":Row(rows,AC)["member_base_contract_id"]=40L;break;
                case "archived-member":Row(rows,AC)["member_archived"]=true;break;
            }
        }));
    }

    [Fact]
    public void StaleCopyAndWrongCheckpointNeverInheritWitness()
    {
        var (basis,floor)=Basis();var witness=Decode(basis,floor)![0];
        var changed=basis with {Graph=basis.Graph.ProjectCell(new(P(AC,"qty"),V(1d),V(2d)))};
        Assert.False(witness.IsFor(changed,floor,A));
        using var native=NativeRows(basis);using var reader=native.CreateDataReader();
        Assert.Null(Witness.Decode(changed,floor,Roots,reader));
        var partial=new SqlWriteFeedCursor(floor.ProtocolEpoch,10,1,7,12,11,Guid.NewGuid());
        Assert.Null(Decode(basis,partial));
        var wrong=new SqlWriteFeedCursor(Guid.NewGuid(),10,1,7);
        Assert.Null(Decode(basis,wrong));
    }

    [Theory]
    [InlineData("work_cost","work_sell")]
    [InlineData("work_sell","work_cost")]
    public void PlanningWorkDependenciesKeepQuantityAndOppositeRateWithoutMintingNativeAuthority(string field,string opposite)
    {
        var (basis,floor)=Basis();var witness=Decode(basis,floor)!.Single(w=>w.Root==A);
        var deps=witness.PlanningWorkDependencies(field).ToDictionary(d=>d.Target,d=>d.Expected);
        Assert.DoesNotContain(P(A,field),deps.Keys);
        Assert.Equal(V(1d),deps[P(A,"qty")]);
        Assert.Equal(V(null),deps[P(A,opposite)]);
        Assert.Equal(V(null),deps[P(AC,field)]);
        Assert.Equal(V(1L),deps[P(A,"linked_qty_global_incoming")]);
        Assert.Equal(V(0L),deps[P(AC,"linked_qty_global_incoming")]);
        Assert.Equal(V(true),deps[P(A,"linked_qty_protected_refs_absent")]);
        Assert.Equal(V(true),deps[P(AC,"linked_qty_protected_refs_absent")]);
        Assert.Throws<ArgumentOutOfRangeException>(()=>witness.PlanningWorkDependencies("qty").ToArray());
        // Decoder-only rows have no native index seal. Even identical raw data
        // cannot become the live addressed Work authority.
        var tab=basis with {EstimateCells=false};
        Assert.False(witness.PlanningWorkOpeningMatches(basis,floor,tab,floor,A,field));
    }

    [Theory]
    [InlineData("work_cost")]
    [InlineData("work_sell")]
    public void PlanningWorkShapeAllowsOnlyExactScalarAndOwnRawNullInverse(string field)
    {
        var (parent,_)=Basis();var tab=parent with {EstimateCells=false};
        var change=new SqlWriteChange(P(A,field),V(null),V(-1d));
        var after=tab.Graph.ProjectCell(change);
        Assert.True(SqlFinancialGraphCommand.IsExactAddressedPlanningWorkChange(tab,after,A,field,[change],inverse:false));
        var inverse=new SqlWriteChange(change.Target,change.Desired,change.Expected);
        Assert.True(SqlFinancialGraphCommand.IsExactAddressedPlanningWorkChange(tab with {Graph=after},tab.Graph,A,field,[inverse],inverse:true));
        Assert.False(SqlFinancialGraphCommand.IsExactAddressedPlanningWorkChange(tab with {Graph=after},tab.Graph,A,field,[inverse],inverse:false));
        Assert.False(SqlFinancialGraphCommand.IsExactAddressedPlanningWorkChange(parent,after,A,field,[change],inverse:false));
        Assert.False(SqlFinancialGraphCommand.IsExactAddressedPlanningWorkChange(tab,after,AC,field,[change],inverse:false));
        var copy=new SqlWriteChange(P(AC,field),V(null),V(-1d));
        Assert.False(SqlFinancialGraphCommand.IsExactAddressedPlanningWorkChange(tab,tab.Graph.ProjectCells([change,copy]),A,field,[change,copy],inverse:false));
        var wrong=new SqlWriteChange(P(A,"price"),V(1325d),V(1d));
        Assert.False(SqlFinancialGraphCommand.IsExactAddressedPlanningWorkChange(tab,tab.Graph.ProjectCell(wrong),A,"price",[wrong],inverse:false));
        var full=new SqlLinkedFinancialGraph.Snapshot(tab.Graph.OwnerId,after.Cells.ToDictionary());
        Assert.False(SqlFinancialGraphCommand.IsExactAddressedPlanningWorkChange(tab,full,A,field,[change],inverse:false));
    }
}
