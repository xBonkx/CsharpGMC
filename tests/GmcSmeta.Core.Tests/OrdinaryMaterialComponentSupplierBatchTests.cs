using System.Data;
using System.Xml.Linq;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class OrdinaryMaterialComponentSupplierBatchTests
{
    private const string Nonce="abcdef0123456789abcdef0123456789";
    private static SqlProcurementFieldOriginal Component(Guid epoch,long id,long? parent,long? supplier,string? name,string source,
        long? company=null,bool locked=false,string? lockedBy=null)
    {
        using var rows=new DataTable();
        foreach(var type in new[]{typeof(Guid),typeof(long),typeof(long),typeof(string),typeof(string),typeof(long),
            typeof(string),typeof(string),typeof(string),typeof(string)})rows.Columns.Add(null,type);
        rows.Rows.Add(epoch,10L,9L,"Material","ea",DBNull.Value,DBNull.Value,"KP","Section","kp");
        using var reader=rows.CreateDataReader();Assert.True(reader.Read());
        return new SqlProcurementFieldOriginal(new SqlNoteWriteBaseline(reader,7,id,schema32Fixture:true),id+100,
            SqlProcurementField.Supplier,SqlWriteValue.From(supplier),SqlWriteValue.From(source),name,
            nativeParentId:parent,materialSupplier:true,documentLocked:locked,documentLockedBy:lockedBy)
            {MaterialCompanyId=company};
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExplicitOrdinaryComponentBatchBindsEveryParentAndOwnInverse(bool sameParent)
    {
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var operation=Guid.NewGuid();var group=Guid.NewGuid();
        var a=Component(epoch,11,5,23,"A","buy");var b=Component(epoch,12,sameParent?5:6,24,"B","shop");
        var choice=new SqlSupplierChoice(42,"Supply",epoch);
        SqlProcurementFieldCommand Prepare(params SqlProcurementFieldOriginal[] rows)=>
            SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(Nonce,rows,operation,session,choice,group,[],ordinaryComponentBatch:true);
        var command=Prepare(b,a);
        Assert.True(command.IsOrdinaryComponentSupplierBatch);
        Assert.Equal(command.Intent.RequestFingerprint,Prepare(a,b).Intent.RequestFingerprint);
        Assert.Equal(group,command.Intent.AtomicGroupId);
        var marker=Assert.Single(command.Intent.Expectations,e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Contract,7,"material_supplier_component_batch"));
        Assert.Equal(true,marker.Expected.Value);
        Assert.DoesNotContain(command.Intent.Expectations,e=>e.Target.Field=="display_group");
        foreach(var row in new[]{a,b})
        {
            var parent=Assert.Single(command.Intent.Expectations,e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Position,row.PositionId,"parent_id"));
            Assert.Equal(row.NativeParentId,parent.Expected.Value);
            foreach(var role in new[]{SqlWriteScopeRole.Structure,SqlWriteScopeRole.Membership,SqlWriteScopeRole.Identity})
                Assert.Contains(command.PrepareScope(command.Intent).Requests,r=>r.Key==new SqlWriteScopeKey(SqlWriteEntity.Position,row.NativeParentId!.Value,role)&&r.Mode==SqlWriteLockMode.Shared);
        }
        Assert.Equal(new long[]{111,112},command.Intent.Changes.Where(c=>c.Target.Field=="supplier_id").Select(c=>c.Target.Id));
        Assert.All(command.Intent.Changes.Where(c=>c.Target.Field=="supplier_id"),c=>Assert.Equal(42L,c.Desired.Value));
        Assert.Equal(new object?[]{"buy","shop"},command.Intent.Changes.Where(c=>c.Target.Field=="source").Select(c=>c.Desired.Value));
        Assert.All(command.Intent.Changes.Where(c=>c.Target.Field=="source"),c=>Assert.Equal(c.Expected,c.Desired));
        var result=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(command.Intent,
            command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        var inverse=command.CreateInverse(session,result,Guid.NewGuid());
        Assert.True(inverse.IsOrdinaryComponentSupplierBatch);Assert.Contains(marker,inverse.Intent.Expectations);
        Assert.Equal(new object?[]{23L,24L},inverse.Intent.Changes.Where(c=>c.Target.Field=="supplier_id").Select(c=>c.Desired.Value));
        Assert.All(inverse.Intent.Changes.Where(c=>c.Target.Field=="source"),c=>Assert.Equal(c.Expected,c.Desired));
        var wrongParent=Prepare(a,Component(epoch,12,66,24,"B","shop"));
        Assert.NotEqual(command.Intent.RequestFingerprint,wrongParent.Intent.RequestFingerprint);
        Assert.Throws<InvalidOperationException>(()=>wrongParent.CreateInverse(session,result,Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(Guid.NewGuid(),result,Guid.NewGuid()));
    }

    [Fact]
    public void OrdinaryComponentCapabilityNeverAdmitsCompanyRootSignedMixedOrClearAndLeavesOldPathsUnchanged()
    {
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var a=Component(epoch,11,5,23,"A","buy");
        var b=Component(epoch,12,6,24,"B","shop");var choice=new SqlSupplierChoice(42,"Supply",epoch);
        SqlProcurementFieldCommand Prepare(SqlProcurementFieldOriginal[] rows,SqlSupplierChoice? desired,bool strict=true)=>
            SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(Nonce,rows,Guid.NewGuid(),session,desired,Guid.NewGuid(),[],ordinaryComponentBatch:strict);
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare([a],choice));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare([a,b],null));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare([a,b],choice,strict:false));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare([a,Component(epoch,12,null,24,"B","shop")],choice));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare([a,Component(epoch,12,6,24,"B","shop",company:15)],choice));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare([Component(epoch,11,5,23,"A","buy",company:15),
            Component(epoch,12,6,24,"B","shop",company:15)],choice));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare([a,Component(epoch,12,6,24,"B","shop",locked:true)],choice));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare([a,Component(epoch,12,6,24,"B","shop",lockedBy:"peer")],choice));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare([a,a],choice));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(Nonce,[a,b],Guid.NewGuid(),
            session,choice,Guid.NewGuid(),[("Material","ea")],ordinaryComponentBatch:true));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(Nonce,[a,b],Guid.NewGuid(),
            session,choice,Guid.NewGuid(),[],summarySingleton:true,ordinaryComponentBatch:true));
        Assert.False(Prepare([a],choice,strict:false).IsOrdinaryComponentSupplierBatch);
        Assert.False(Prepare([a,b],null,strict:false).IsOrdinaryComponentSupplierBatch);
        Assert.True(Prepare([a,b],choice).IsOrdinaryComponentSupplierBatch);
    }

    [Theory]
    [InlineData(33)]
    [InlineData(SqlMaterialSupplierCreateCommand.MaxMaterialsReassignmentPositions)]
    public void LargeComponentBatchPreparesOneSetAndOwnUndoRedoAtRetainedNativeReadBudget(int count)
    {
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();
        var rows=Enumerable.Range(1,count).Select(i=>Component(epoch,i+100,5000+i,8000+i,"Supply "+i,"buy")).ToArray();
        var choice=new SqlSupplierChoice(42,"Target",epoch);
        var command=SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(Nonce,rows.Reverse(),Guid.NewGuid(),session,
            choice,Guid.NewGuid(),[],ordinaryComponentBatch:true);
        using var probe=new SqlCommand();
        SqlProcurementFieldCommand.BindOrdinaryComponentBatchProbe(probe,rows,writing:true);
        Assert.Equal(3,probe.Parameters.Count);
        var pairs=XElement.Parse((string)probe.Parameters["@componentPairs"].Value).Elements("p").ToArray();
        Assert.Equal(rows.Select(r=>(r.PositionId,r.NativeParentId!.Value,r.ProcurementId)),
            pairs.Select(p=>((long)p.Attribute("id")!,(long)p.Attribute("parent")!,(long)p.Attribute("procurement")!)));
        SqlProcurementFieldCommand Invert(SqlProcurementFieldCommand step)
        {
            var result=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(step.Intent,
                step.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
            Assert.Throws<InvalidOperationException>(()=>step.CreateInverse(Guid.NewGuid(),result,Guid.NewGuid()));
            return step.CreateInverse(session,result,Guid.NewGuid());
        }
        var undo=Invert(command);var redo=Invert(undo);
        foreach(var step in new[]{command,undo,redo})
        {
            Assert.True(step.IsOrdinaryComponentSupplierBatch);
            Assert.NotNull(SqlWriteExecutor.Prepare(step.Intent,step));
            Assert.Equal(2*count,step.Intent.Changes.Count);
            var suppliers=step.Intent.Changes.Where(c=>c.Target.Field=="supplier_id").ToArray();
            Assert.Equal(rows.Select(r=>r.ProcurementId),suppliers.Select(c=>c.Target.Id));
            Assert.Equal(rows.Select(r=>step==undo?r.Value.Value:(object?)choice.Id),suppliers.Select(c=>c.Desired.Value));
            Assert.All(step.Intent.Changes.Where(c=>c.Target.Field=="source"),c=>Assert.Equal(c.Expected,c.Desired));
        }
    }

    [Fact]
    public void ReadSideEligibilityOneBoundedProbeMayOmitOnlyTheIndividuallyUnprovedComponents()
    {
        var epoch=Guid.NewGuid();var rows=Enumerable.Range(1,SqlMaterialSupplierCreateCommand.MaxMaterialsReassignmentPositions+1).Select(i=>Component(epoch,i+100,5,i+40,"Supply "+i,"buy")).ToArray();
        Assert.False(SqlProcurementFieldCommand.CanAssignOrdinaryExistingComponentBatch(rows));
        Assert.True(SqlProcurementFieldCommand.CanAssignOrdinaryExistingComponentBatch(rows[..^1]));
        using var projection=new SqlCommand();SqlProcurementFieldCommand.BindOrdinaryComponentBatchProbe(projection,rows,writing:false,projection:true);
        Assert.Equal(rows.Length,XElement.Parse((string)projection.Parameters["@componentPairs"].Value).Elements("p").Count());
        Assert.Throws<SqlWriteDependencyException>(()=>SqlProcurementFieldCommand.BindOrdinaryComponentBatchProbe(new SqlCommand(),rows,writing:true));
        var matched=Read(101,103);
        Assert.True(matched.SetEquals(new long[]{101,103}));Assert.DoesNotContain(102L,matched);
        Assert.Throws<SqlWriteDependencyException>(()=>Read(101,101));
        Assert.Throws<SqlWriteDependencyException>(()=>Read(1));

        HashSet<long> Read(params long[] ids)
        {
            using var table=new DataTable();table.Columns.Add("id",typeof(long));foreach(var id in ids)table.Rows.Add(id);
            using var reader=table.CreateDataReader();return SqlProcurementFieldCommand.DecodeOrdinaryComponentMatches(reader,rows,default);
        }
    }

    [Fact]
    public void NativeProbeBindsExactPhysicalPairsAndReusesStrictIncomingAndReceiptExclusions()
    {
        var epoch=Guid.NewGuid();var a=Component(epoch,11,5,23,"A","buy");var b=Component(epoch,12,6,24,"B","shop");
        using var probe=new SqlCommand();SqlProcurementFieldCommand.BindOrdinaryComponentBatchProbe(probe,[a,b],writing:true);
        var query=probe.CommandText;
        Assert.Contains("p.parent_id=selected.n.value('(@parent)[1]','bigint')",query);
        Assert.Contains("pr.id=selected.n.value('(@procurement)[1]','bigint')",query);
        Assert.Contains("c.company_id IS NULL",query);Assert.Contains("c.agreement_id IS NULL",query);
        Assert.Contains("c.stage_of IS NULL",query);Assert.Contains("c.base_contract_id IS NULL",query);
        Assert.Contains("p.stage_src IS NULL",query);Assert.Contains("d.stage_of=c.id OR d.base_contract_id=c.id",query);
        Assert.Contains("linked.stage_src=cp.id",query);Assert.Contains("ch.parent_id=p.id OR ch.stage_src=p.id",query);
        Assert.Contains("cp.system_id=p.system_id",query);Assert.Contains("cp.parent_id IS NULL",query);
        Assert.Contains("sy.stage_sys_src IS NULL",query);Assert.Contains("linkedSystem.stage_sys_src=sy.id",query);
        Assert.Contains("dbo.act_lines al WITH (HOLDLOCK)",query);Assert.Contains("dbo.shipment_lines sl WITH (HOLDLOCK)",query);
        Assert.Contains("dbo.movements m WITH (HOLDLOCK)",query);Assert.Contains("c.locked=0",query);
        Assert.Equal(7L,probe.Parameters["@componentContract"].Value);Assert.Equal(9L,probe.Parameters["@componentObject"].Value);
        var pairs=XElement.Parse((string)probe.Parameters["@componentPairs"].Value).Elements("p").ToArray();
        Assert.Equal(new long[]{11,12},pairs.Select(x=>(long)x.Attribute("id")!));
        Assert.Equal(new long[]{5,6},pairs.Select(x=>(long)x.Attribute("parent")!));
        Assert.Equal(new long[]{111,112},pairs.Select(x=>(long)x.Attribute("procurement")!));
        using var snapshot=new SqlCommand();SqlProcurementFieldCommand.BindOrdinaryComponentBatchProbe(snapshot,[a,b],writing:false);
        Assert.DoesNotContain("HOLDLOCK",snapshot.CommandText);Assert.Contains("d.stage_of=c.id OR d.base_contract_id=c.id",snapshot.CommandText);
        Assert.Equal(probe.Parameters["@componentPairs"].Value,snapshot.Parameters["@componentPairs"].Value);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlProcurementFieldCommand.BindOrdinaryComponentBatchProbe(new SqlCommand(),
            [a,Component(epoch,12,6,24,"B","shop",company:15)],writing:true));
    }
}
