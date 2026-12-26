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
        SqlProcurementFieldOriginal Root(long id,long procurement,long? supplier,string? name) =>
            SupplierRoot(epoch,id,procurement,supplier,name);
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

    private static SqlProcurementFieldOriginal SupplierRoot(Guid epoch,long id,long procurement,long? supplier,string? name,long? company=null)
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
            SqlWriteValue.From("shop"),name,materialSupplier:true){MaterialCompanyId=company};
    }

    private sealed class CountRows(CostMaterialsPosition[] rows) : IReadOnlyList<CostMaterialsPosition>
    {
        public int Visits { get; set; }
        public int Count=>rows.Length;
        public CostMaterialsPosition this[int index] { get { Visits++;return rows[index]; } }
        public IEnumerator<CostMaterialsPosition> GetEnumerator()
        { for(var i=0;i<Count;i++)yield return this[i]; }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()=>GetEnumerator();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MultiRootSupplierAckUsesPreparedIndexWithoutRescanningPriorRowsOrBorrowingStaleEvidence(bool companyOwned)
    {
        const string nonce="abcdef0123456789abcdef0123456789";
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();
        var floor=new SqlWriteFeedCursor(epoch,61,2,10);var next=new SqlWriteFeedCursor(epoch,62,2,10);
        long? company=companyOwned?15:null;
        var selected=new[]{SupplierRoot(epoch,1,21,31,"Alpha",company),SupplierRoot(epoch,2,22,31,"Alpha",company)};
        var peer=SupplierRoot(epoch,3,23,32,"Beta",company);
        var choice=new SqlSupplierChoice(32,"Beta",epoch);
        var ids=selected.Select(x=>x.PositionId).ToHashSet();
        var roles=selected.Append(peer).ToDictionary(x=>x.PositionId);
        var absent=new Dictionary<long,SqlMaterialSupplierAbsence>();
        var transition=SqlCostGroupOriginal.SupplierTransition.CreateMultiple(selected.Append(peer).ToArray(),ids,choice);
        var command=SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce,selected,Guid.NewGuid(),session,
            choice,Guid.NewGuid(),[],transition,exactFacts:[new(1,21,null),new(2,22,7.625d)]);
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var rows=Enumerable.Range(1,2501).Select(i=>
        {
            var r=roles.GetValueOrDefault(i);
            double? fact=i==2?7.625d:null;
            return new CostMaterialsPosition(i,10,null,r is null?"Other":"Material","ea",2m,7m,4m,
                fact is double f?Money.FromDouble(f):null,r?.SupplierName??"","","",false){NativeProcurementId=r?.ProcurementId}
                .CaptureNativeSaleInputs(2d,7d).CaptureNativeCostInputs(4d,fact,true,r?.Value.Value as long?);
        }).ToArray();
        var counted=new CountRows(rows);
        var previous=new CostMaterialsData([(10L,"System",false,null)],counted,0m,null,false);
        Assert.True(transition.MatchesPublishedBefore(previous,roles,absent,epoch,default));
        var publication=previous.CaptureOrdinarySales(5,floor,(s,id,q,p)=>OrdinarySaleEvidence.Capture(5,s,id,false,q,p))!;
        var priors=ids.ToDictionary(id=>id,id=>rows[(int)id-1]);
        var now=new Dictionary<long,SqlProcurementFieldOriginal>(roles);
        var result=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        var terminal=command.AdvanceConfirmed(session,result);
        foreach(var r in terminal)now[r.PositionId]=r;
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(Guid.NewGuid(),result,Guid.NewGuid()));
        var owner=new SqlSectionIdentity(5,6,epoch,"kp","kp",company,null,null,"",null,null,null,false,true);
        var pairs=selected.Zip(terminal,(a,b)=>(a,b)).ToArray();
        var quantityRoots=new HashSet<long>{99};
        var keys=SqlFinancialGraphCommand.ConfirmedCompanySupplierRoots(owner,pairs,quantityRoots);
        if(companyOwned)
        {
            Assert.NotNull(keys);Assert.Equal(21L,keys[1]);Assert.Equal(22L,keys[2]);
            Assert.Null(SqlFinancialGraphCommand.ConfirmedCompanySupplierRoots(owner,[(selected[0],terminal[1]),(selected[1],terminal[0])],quantityRoots));
            Assert.Null(SqlFinancialGraphCommand.ConfirmedCompanySupplierRoots(owner,[pairs[0],pairs[0]],quantityRoots));
            Assert.Null(SqlFinancialGraphCommand.ConfirmedCompanySupplierRoots(owner,pairs,new HashSet<long>{2}));
            Assert.Null(SqlFinancialGraphCommand.ConfirmedCompanySupplierRoots(owner with {CompanyId=16},pairs,quantityRoots));
        }
        else Assert.Null(keys);
        var projected=MaterialsProjection.PreviewRows(previous,ids,r=>r.ConfirmProcurementReadback(roles[r.Id],now[r.Id],
            r.NativeReadValues!.Value,SqlWriteValue.From(4d))!);
        Assert.True(command.MatchesMaterialSupplierPublication(projected,now,absent,epoch,receipt,default));
        var stale=new Dictionary<long,SqlProcurementFieldOriginal>(now){[3]=SupplierRoot(epoch,3,99,32,"Beta")};
        Assert.False(command.MatchesMaterialSupplierPublication(projected,stale,absent,epoch,receipt,default));
        var inverse=command.CreateInverse(session,result,Guid.NewGuid());
        var undoneReceipt=new SqlWriteReceipt(inverse.Intent,inverse.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var restored=inverse.AdvanceConfirmed(session,new(SqlWriteExecutionState.ConfirmedApplied,undoneReceipt));
        var undone=MaterialsProjection.PreviewRows(projected,ids,r=>r.ConfirmProcurementReadback(now[r.Id],roles[r.Id],
            r.NativeReadValues!.Value,SqlWriteValue.From(4d))!);
        Assert.True(inverse.MaterialSupplierTransition!.MatchesPublishedBefore(projected,now,absent,epoch,default));
        Assert.True(inverse.MatchesMaterialSupplierPublication(undone,roles,absent,epoch,undoneReceipt,default));
        if(companyOwned)Assert.NotNull(SqlFinancialGraphCommand.ConfirmedCompanySupplierRoots(owner,
            terminal.Zip(restored,(a,b)=>(a,b)).ToArray(),quantityRoots));
        Assert.True(rows[0].SameNativeInputs(undone.Positions[0]));Assert.True(rows[1].SameNativeInputs(undone.Positions[1]));
        Assert.Same(rows[2],undone.Positions[2]);
        var map=MaterialsProjection.BuildLookup(projected.Positions).ById;
        counted.Visits=0;
        var rebound=projected.RebindProcurementOrdinarySales(5,next,previous,floor,publication,priors,map)!;
        Assert.Equal(0,counted.Visits);
        foreach(var id in new[]{1L,2L,3L,2501L})
        {
            var proof=publication.For(previous,floor,rows[(int)id-1]);
            Assert.NotNull(proof);
            Assert.Same(proof,rebound.For(projected,next,map[id]));
        }
        Assert.NotSame(rows[0],map[1]);Assert.NotSame(rows[1],map[2]);
        Assert.Same(rows[2],map[3]);Assert.Same(rows[^1],map[2501]);
        // An unrelated refresh may carry identical raw money. Neither equal
        // values nor a stale lookup may lend it the old row's publication.
        var clone=new CostMaterialsPosition(rows[^1].Id,10,null,"Other","ea",2m,7m,4m,null,"","","",false)
            .CaptureNativeSaleInputs(2d,7d);
        var later=projected with {Positions=[..projected.Positions.Take(2500),clone]};
        Assert.Null(later.RebindProcurementOrdinarySales(5,next,previous,floor,publication,priors,map));
        var refreshed=later.RebindProcurementOrdinarySales(5,next,previous,floor,publication,priors,
            MaterialsProjection.BuildLookup(later.Positions).ById)!;
        Assert.Null(refreshed.For(later,next,clone));
        var duplicate=projected with {Positions=[..projected.Positions.Take(2500),rows[2]]};
        Assert.Null(duplicate.RebindProcurementOrdinarySales(5,next,previous,floor,publication,priors,
            MaterialsProjection.BuildLookup(duplicate.Positions).ById));
        Assert.Null(projected.RebindProcurementOrdinarySales(5,new(Guid.NewGuid(),62,2,10),previous,floor,publication,priors,map));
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
        Assert.Contains("proven,priorRows,prepared.ById,token",read);
        Assert.DoesNotContain("old.Data.Positions.ToDictionary",read);
        Assert.Contains("Originals=facts??invoice.Originals",read);
        Assert.Contains("Originals=markups??m.Originals",read);
        var common=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db","SqlCostGroupOriginal.cs"));
        Assert.Contains("token,before,requireNative:true",common);
        Assert.Contains("token,after,requireNative:false",common);
        Assert.Contains("requireNative && row.NativeReadValues is null",common);
    }
}
