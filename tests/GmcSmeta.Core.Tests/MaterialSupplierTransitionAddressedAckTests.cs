using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialSupplierTransitionAddressedAckTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CompleteNativeSourceAndDestinationGroupRetainsMissingPeerFactAndOwnUndo(bool assign)
    {
        const string nonce="abcdef0123456789abcdef0123456789";
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();
        SqlProcurementFieldOriginal Root(long id,long procurement,long? supplier,string? name)
        {
            var identity=(SqlNoteWriteBaseline)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
            void Set(string property,object value)=>typeof(SqlNoteWriteBaseline)
                .GetField($"<{property}>k__BackingField",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!
                .SetValue(identity,value);
            Set("Field","supplier");Set("ProtocolEpoch",epoch);Set("Schema32Fixture",true);
            Set("ContractId",5L);Set("SystemId",10L);Set("ObjectId",6L);Set("PositionId",id);
            Set("Name",SqlWriteValue.From("Material"));Set("Unit",SqlWriteValue.From("ea"));
            Set("CatalogId",SqlWriteValue.From(null));Set("Form",SqlWriteValue.From("kp"));
            return new(identity,procurement,SqlProcurementField.Supplier,SqlWriteValue.From(supplier),
                SqlWriteValue.From("shop"),name,materialSupplier:true);
        }
        var selected=Root(1,21,assign?null:32L,assign?null:"B");
        var peer=Root(3,23,32L,"B");
        var absent=new SqlMaterialSupplierAbsence(5,2,epoch,10,6,null,"Material","ea",false,null,null)
            {OrdinaryRootForm="kp"};
        var absentById=new Dictionary<long,SqlMaterialSupplierAbsence>{{2,absent}};
        var targets=new HashSet<long>{1};
        var chosen=assign?new SqlSupplierChoice(32,"B",epoch):null;
        var transition=SqlCostGroupOriginal.SupplierTransition.CreateMultiple([selected,peer],targets,chosen,[absent]);
        var command=SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce,[selected],Guid.NewGuid(),session,
            chosen,Guid.NewGuid(),[],transition);
        _=SqlWriteExecutor.Prepare(command.Intent,command);
        SqlWriteReceipt Receipt(SqlProcurementFieldCommand writer)=>new(writer.Intent,
            writer.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var receipt=Receipt(command);
        // Keep the generic receipt reader's explicit transition refusal; only
        // the separately bound Materials group publication can authorize it.
        Assert.Null(command.MatchOwnedMaterialReceipt(5,nonce,epoch,session,receipt,()=>throw new Exception("Never read a generic transition.")));
        var oldRoles=new Dictionary<long,SqlProcurementFieldOriginal>{{1,selected},{3,peer}};
        CostMaterialsPosition Material(long id,SqlProcurementFieldOriginal? row,double? fact,long? wrongSupplier=null)=>
            new CostMaterialsPosition(id,10,null,"Material","ea",2m,7m,4m,fact is double d?Money.FromDouble(d):null,
                row?.SupplierName??"","","",false){NativeProcurementId=row?.ProcurementId}
                .CaptureNativeSaleInputs(2d,7d).CaptureNativeCostInputs(4d,fact,true,
                    wrongSupplier??(row?.Value.Value is long supplierId?supplierId:null));
        var target=Material(1,selected,9d);var absentRow=Material(2,null,null);var peerRow=Material(3,peer,0d);
        var unrelated=new CostMaterialsPosition(9,10,null,"Other","ea",1m,7m,4m,null,"Other","","",false);
        var old=new CostMaterialsData([(10L,"System",false,null)],[target,absentRow,peerRow,unrelated],0m,null,false);
        Assert.True(transition.MatchesPublishedBefore(old,oldRoles,absentById,epoch,default));
        Assert.False(transition.MatchesPublishedBefore(old,oldRoles,absentById,Guid.NewGuid(),default));
        Assert.False(transition.MatchesPublishedBefore(old,oldRoles,new Dictionary<long,SqlMaterialSupplierAbsence>(),epoch,default));
        Assert.False(transition.MatchesPublishedBefore(old with {Positions=[target,absentRow,peerRow with {},unrelated]},oldRoles,absentById,epoch,default));
        Assert.False(transition.MatchesPublishedBefore(old with {Positions=[target,absentRow,Material(3,peer,0d,99),unrelated]},oldRoles,absentById,epoch,default));
        Assert.False(transition.MatchesPublishedBefore(old with {Positions=[target,peerRow,unrelated]},oldRoles,absentById,epoch,default));

        var assigned=selected.WithConfirmed(SqlWriteValue.From(chosen?.Id),selected.Companion,chosen?.Name);
        var changed=Assert.IsType<CostMaterialsPosition>(target.ConfirmProcurementReadback(selected,assigned,
            target.NativeReadValues!.Value,SqlWriteValue.From(4d)));
        var currentRoles=new Dictionary<long,SqlProcurementFieldOriginal>(oldRoles) {[1]=assigned};
        var projected=MaterialsProjection.PreviewRows(old,targets,_=>changed);
        Assert.True(command.MatchesMaterialSupplierPublication(projected,currentRoles,absentById,epoch,receipt,default));
        Assert.Same(absentRow,projected.Positions[1]);Assert.Same(peerRow,projected.Positions[2]);Assert.Same(unrelated,projected.Positions[3]);
        Assert.Equal(target.NativeCostValues!.Value.Fact,changed.NativeCostValues!.Value.Fact);
        Assert.Equal(target.NativeCostValues!.Value.Plan,changed.NativeCostValues!.Value.Plan);
        Assert.Equal(0m,peerRow.Fact);Assert.Null(absentRow.Fact);
        var group=Assert.Single(MaterialsProjection.SupplierGroups(projected.Positions),g=>g.Supplier==(assign?"B":""));
        Assert.Equal(assign?new long[]{1,3}:new long[]{1,2},group.Members.Select(row=>row.Id).Order());
        Assert.Equal(assign?18m:26m,group.Cost);
        Assert.Equal(MaterialsTileTotals.CountSnapshot(old.Positions).Total,MaterialsTileTotals.CountSnapshot(projected.Positions).Total);
        var late=Root(2,22,null,null);
        Assert.False(command.MatchesMaterialSupplierPublication(projected with {Positions=[changed,Material(2,late,null),peerRow,unrelated]},
            new Dictionary<long,SqlProcurementFieldOriginal>(currentRoles){[2]=late},absentById,epoch,receipt,default));
        var inverse=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        Assert.True(inverse.MaterialSupplierTransition!.MatchesPublishedBefore(projected,currentRoles,absentById,epoch,default));
        var restored=Assert.IsType<CostMaterialsPosition>(changed.ConfirmProcurementReadback(assigned,selected,
            changed.NativeReadValues!.Value,SqlWriteValue.From(4d)));
        var undone=MaterialsProjection.PreviewRows(projected,targets,_=>restored);
        Assert.True(inverse.MatchesMaterialSupplierPublication(undone,oldRoles,absentById,epoch,Receipt(inverse),default));
        Assert.Equal(target,restored);Assert.True(target.SameNativeInputs(restored));
        Assert.Same(absentRow,undone.Positions[1]);Assert.Same(peerRow,undone.Positions[2]);
    }

    [Fact]
    public void SparseGroupAckPinsExactPublicationMarkerAndBothMembershipsBeforePublishing()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App")))root=root.Parent;
        Assert.NotNull(root);
        var app=Path.Combine(root!.FullName,"src","GmcSmeta.App");
        var read=File.ReadAllText(Path.Combine(app,"EstimateView.ScopedMaterialsAckReadback.cs"));
        Assert.Contains("!ReferenceEquals(marker.Command,own.Command.Adapter) || !ReferenceEquals(marker.Receipt,own.Receipt)",read);
        Assert.Contains("ReferenceEquals(marker,_materialsSupplierPublication)",read);
        Assert.Contains("transition.MatchesPublishedBefore(old.Data,supplier.Originals,supplier.Absent",read);
        Assert.Contains("!writer!.MatchesMaterialSupplierPublication(projected,roles.Originals,roles.Absent",read);
        Assert.Contains("PrepareMaterialsProjection(projected,material.Options,token,previousCounts:material.Counts)",read);
        var common=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db","SqlCostGroupOriginal.cs"));
        Assert.Contains("token,before,requireNative:true",common);
        Assert.Contains("token,after,requireNative:false",common);
        Assert.Contains("requireNative && row.NativeReadValues is null",common);
    }
}
