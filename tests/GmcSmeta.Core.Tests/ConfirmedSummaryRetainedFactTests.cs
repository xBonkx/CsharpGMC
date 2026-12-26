using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ConfirmedSummaryRetainedFactTests
{
    private static CostSummaryRow Read(long id,long procurement,long? supplier,string name,double? fact,
        double plan=5d,double qty=2d,bool supplierKnown=true) =>
        SqlServerCostSummary.FinalizeRow(SqlServerCostSummary.MapNativeSummaryPosition(id,2,"QA","m",qty,10d,
            plan,3d,4d,fact,name,"","",true,procurement,supplierKnown,supplier))
            .CaptureNativeComponents(NativeSummaryComponents.Empty);

    [Theory]
    [InlineData(null,0d)]
    [InlineData(0d,null)]
    [InlineData(2.67500049d,2.67500048d)]
    public void OwnSupplierChangePreservesExactRetainedFactAndOtherNativeOperands(double? fact,double? wrongFact)
    {
        const long id=1,procurement=54;
        var witness=new SqlServerCostSummary.SummarySupplierWitness(procurement,10,"buy","A",2,9,"QA","m","kp",null)
            {NativeInvoiceFact=fact};
        var chosen=witness with {SupplierId=20}; // same display name, different native directory ID
        var cleared=witness with {SupplierId=null,SupplierName=null};
        var original=Read(id,procurement,10,"A",fact);
        var assigned=Read(id,procurement,20,"A",fact);
        var removed=Read(id,procurement,null,"",fact);
        Assert.True(witness.MatchesPublishedRow(original));
        Assert.True(chosen.MatchesPublishedRow(assigned));
        Assert.True(cleared.MatchesPublishedRow(removed));
        Assert.False(chosen.MatchesPublishedRow(original));
        Assert.False(chosen.MatchesPublishedRow(Read(id,procurement,20,"A",wrongFact)));
        Assert.False(chosen.MatchesPublishedRow(Read(id,procurement+1,20,"A",fact)));
        Assert.False(chosen.MatchesPublishedRow(Read(id,procurement,20,"A",fact,supplierKnown:false)));
        Assert.False(chosen.MatchesPublishedRow(assigned with {})); // copied display, no reader-bound proof

        var unrelated=Read(2,55,10,"A",null);
        var baseline=new CostSummaryData([],SqlServerCostSummary.OwnFinancialRows([original,unrelated],default),[],[],0m);
        var fields=new Dictionary<long,SqlPositionFeedFields>{{id,SqlPositionFeedFields.Supplier}};
        var changed=Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryPatchPlanningRows(baseline,fields,[assigned],out _));
        Assert.Same(assigned,changed.Rows[0]);
        Assert.Same(unrelated,changed.Rows[1]);
        var restored=Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryPatchPlanningRows(changed,fields,[original],out _));
        Assert.Same(original,restored.Rows[0]);
        Assert.Same(unrelated,restored.Rows[1]);
        Assert.NotNull(SqlServerCostSummary.TryPatchPlanningRows(baseline,fields,[removed],out _));
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(baseline,fields,[Read(id,procurement,20,"A",wrongFact)],out _));
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(baseline,fields,[Read(id,procurement,20,"A",fact,plan:Math.BitIncrement(5d))],out _));
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(baseline,fields,[Read(id,procurement,20,"A",fact,qty:Math.BitIncrement(2d))],out _));
    }

    private static SqlProcurementFieldOriginal FactOriginal(long id,long procurement,Guid epoch,double? value)
    {
        var baseline=(SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string property,object raw)=>typeof(SqlNoteWriteBaseline)
            .GetField($"<{property}>k__BackingField",BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(baseline,raw);
        Set(nameof(baseline.Schema32Fixture),true);Set(nameof(baseline.ProtocolEpoch),epoch);
        Set(nameof(baseline.ContractId),42L);Set(nameof(baseline.ObjectId),9L);Set(nameof(baseline.SystemId),2L);
        Set(nameof(baseline.PositionId),id);Set(nameof(baseline.Field),"note");
        Set(nameof(baseline.Name),SqlWriteValue.From("QA"));Set(nameof(baseline.Unit),SqlWriteValue.From("m"));
        Set(nameof(baseline.CatalogId),SqlWriteValue.From(null));Set(nameof(baseline.Form),SqlWriteValue.From("kp"));
        Set(nameof(baseline.OriginalNote),SqlWriteValue.From(null));
        Set(nameof(baseline.ContractName),"Contract");Set(nameof(baseline.SystemName),"System");
        return new(baseline,procurement,SqlProcurementField.FactCost,SqlWriteValue.From(value),null);
    }

    [Theory]
    [InlineData(null,0d)]
    [InlineData(0d,2.67500049d)]
    [InlineData(2.67500049d,null)]
    [InlineData(2.67500049d,2.67500048d)]
    public void ActualFactReceiptAndInversePatchOnlyOwnedRootUsingExactRawOperands(double? initial,double? desired)
    {
        const long id=1,procurement=54;
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var original=FactOriginal(id,procurement,epoch,initial);
        var witness=new SqlServerCostSummary.SummarySupplierWitness(procurement,10,"buy","A",2,9,"QA","m","kp",null)
            {NativeInvoiceFact=initial};
        var nextWitness=witness with {NativeInvoiceFact=desired};
        var command=SqlProcurementFieldCommand.CreateOwnedMaterialInvoiceFact(Guid.NewGuid().ToString("N"),original,Guid.NewGuid(),
            session,desired?.ToString("R",CultureInfo.InvariantCulture)??"");
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var change=Assert.Single(receipt.Changes);
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Procurement,procurement,"cost_price"),change.Target);
        Assert.True(change.Before.MatchesNative(initial));Assert.True(change.After.MatchesNative(desired));
        var afterFact=original.WithConfirmed(change.After,null);
        Assert.True(witness.MatchesFact(original,epoch,42,id));
        Assert.False(nextWitness.MatchesFact(original,epoch,42,id));
        Assert.True(nextWitness.MatchesFact(afterFact,epoch,42,id));
        Assert.False(nextWitness.MatchesFact(FactOriginal(id,55,epoch,desired),epoch,42,id));
        Assert.False(nextWitness.MatchesFact(afterFact,Guid.NewGuid(),42,id));
        var inverse=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        var reverse=Assert.Single(inverse.Intent.Changes);
        Assert.Equal(change.After,reverse.Expected);Assert.Equal(change.Before,reverse.Desired);

        var old=Read(id,procurement,10,"A",initial);
        var next=Read(id,procurement,10,"A",desired);
        Assert.True(witness.MatchesPublishedRow(old));Assert.True(nextWitness.MatchesPublishedRow(next));
        var unrelated=Read(2,55,10,"A",null);
        var baseline=new CostSummaryData([],SqlServerCostSummary.OwnFinancialRows([old,unrelated],default),[],[],0m);
        var fields=new Dictionary<long,SqlPositionFeedFields>{{id,SqlPositionFeedFields.FactCost}};
        var changed=Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryPatchPlanningRows(baseline,fields,[next],out _));
        Assert.Same(next,changed.Rows[0]);Assert.Same(unrelated,changed.Rows[1]);
        var restored=Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryPatchPlanningRows(changed,fields,[old],out _));
        Assert.Same(old,restored.Rows[0]);Assert.Same(unrelated,restored.Rows[1]);
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(baseline,fields,[Read(id,procurement,20,"A",desired)],out _));
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(baseline,fields,[Read(id,procurement,10,"A",desired,plan:Math.BitIncrement(5d))],out _));
    }

    [Theory]
    [InlineData(null,10L)]
    [InlineData(0d,10L)]
    [InlineData(2.67500049d,null)]
    public void ActualFactSelectedPacketRetainsExactSupplierRoleAndOriginalBudget(double? fact,long? supplierId)
    {
        var epoch=Guid.NewGuid();var owner=new SqlSectionIdentity(42,9,epoch,"kp","kp",null,null,null,"",null,null,null,false,true);
        var actual=FactOriginal(1,54,epoch,fact);var name=supplierId.HasValue?"A":null;
        var expected=new SqlServerCostSummary.SummarySupplierWitness(54,supplierId,"buy",name,2,9,"QA","m","kp",null){NativeInvoiceFact=fact};
        var names=Enumerable.Range(0,23).Select(i=>"f"+i).ToArray();
        (CostSummaryRow Row,IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness> Witness) Decode(string? source,int admitted=1)
        {
            using var reader=ScriptedReader.Of((names,[new object?[]{1L,2L,"QA","m",2d,10d,5d,3d,4d,false,null,
                fact,name,"sum","","",54L,supplierId,source,9L,"kp",null,admitted}]));
            Assert.True(reader.Read());
            var row=SqlServerCostSummary.MapSummaryPosition(reader,supplierIdOrdinal:17);
            var current=new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>();
            Assert.True(SqlServerCostSummary.CaptureExistingSupplierWitness(reader,row,current,new SqlFeedProjectionBudget()));
            return (SqlServerCostSummary.FinalizeRow(row).CaptureNativeComponents(NativeSummaryComponents.Empty),current);
        }
        var (row,packet)=Decode("buy");var fresh=Assert.Single(packet).Value;
        bool Exact(SqlServerCostSummary.SummarySupplierWitness actualSupplier,CostSummaryRow selected,SqlProcurementFieldOriginal receiptFact,
            SqlSectionIdentity? currentOwner=null,SqlFeedProjectionBudget? budget=null)=>
            SqlServerCostSummary.MatchesSelectedSummaryFactSupplier(expected,actualSupplier,selected,receiptFact,currentOwner??owner,budget??new());
        var charge=new SqlFeedProjectionBudget();Assert.True(Exact(fresh,row,actual,budget:charge));
        Assert.Equal(2L*("QA".Length+"m".Length+"Contract".Length+"System".Length+"kp".Length+"buy".Length+(name?.Length??0)),charge.Bytes);
        Assert.Empty(Decode(null).Witness);Assert.Empty(Decode("buy",0).Witness);
        Assert.False(Exact(fresh with {Source="drift"},row,actual));
        Assert.False(Exact(fresh with {SupplierId=20,SupplierName="A"},row,actual));
        Assert.False(Exact(fresh with {ObjectId=99},row,actual));
        Assert.False(Exact(fresh with {NativeInvoiceFact=fact is null?0d:Math.BitIncrement(fact.Value)},row,actual));
        Assert.False(Exact(fresh,row,FactOriginal(1,55,epoch,fact)));
        Assert.False(Exact(fresh,row,FactOriginal(2,54,epoch,fact)));
        Assert.False(Exact(fresh,row,FactOriginal(1,54,Guid.NewGuid(),fact)));
        Assert.False(Exact(fresh,row,actual,owner with {Locked=true}));
        Assert.False(Exact(fresh,row,actual,owner with {CompanyId=7}));
        Assert.False(Exact(fresh,row,new(actual.Identity,54,SqlProcurementField.FactCost,actual.Value,null,documentLocked:true)));
        Assert.False(Exact(fresh,row with {},actual));
        var exhausted=new SqlFeedProjectionBudget();
        while(exhausted.Bytes<SqlWriteBinaryCodec.MaxPayloadBytes)
            exhausted.Charge(Math.Min(SqlWriteBinaryCodec.MaxTextLength,(SqlWriteBinaryCodec.MaxPayloadBytes-exhausted.Bytes)/2));
        Assert.Throws<SqlWriteDependencyException>(()=>Exact(fresh,row,actual,budget:exhausted));
    }
    [Fact]
    public void SingleSupplierReceiptAndOwnInverseReuseOneExactAmountPredecessor()
    {
        const int count=2500,id=1250;
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();
        var original=ScopedSummarySupplierSelectionTests.Original(epoch,id,10,"buy",name:"QA");
        var sy=original.Identity.SystemId;var unit=(string)original.Identity.Unit.Value!;
        CostSummaryRow Raw(long n,long? supplier,string name,double qty=2d,double sale=10d,double? fact=2d)=>
            SqlServerCostSummary.MapNativeSummaryPosition(n,sy,n==id?"QA":"other",unit,qty,sale,5d,3d,4d,
                fact,name,"","",true,n+20,true,supplier);
        var raw=Enumerable.Range(1,count).Select(n=>Raw(n,10,original.SupplierName!)).ToList();
        var data=SqlServerCostSummary.FinalizePrivateSummaryRows(raw,default,
            new SqlServerCostSummary.SummaryComponentCosts(captureNative:true),openingBounds:true)!
            .Attach(new([(sy,"system",false)],raw,[],[],0m));
        var opening=CostSummaryAmounts.PrepareSnapshot(data);
        var seed=Assert.IsType<CostSummaryAmounts.Snapshot>(CostSummaryAmounts.TryPrepareIndexedSnapshot(opening));
        var ids=new HashSet<long>{id};
        var selected=Assert.Single(SqlServerCostSummary.SelectUniqueSummaryRows(seed.Data,ids,default)!);
        Assert.Same(data.Rows[id-1],selected.Value);
        var command=SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(Guid.NewGuid().ToString("N"),[original],
            Guid.NewGuid(),session,new SqlSupplierChoice(20,"B",epoch),Guid.NewGuid(),[],summarySingleton:true,
            exactFacts:[new(id,original.ProcurementId,2d)]);
        Assert.True(command.IsOwnedSummarySupplier);
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var supplier=Assert.Single(receipt.Changes,c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Procurement,original.ProcurementId,"supplier_id"));
        var source=Assert.Single(receipt.Changes,c=>c.Target.Field=="source");
        Assert.Equal(source.Before,source.After);
        CostSummaryRow Observed(double qty=2d,double sale=10d,double fact=2d)=>SqlServerCostSummary.FinalizeRow(
            Raw(id,(long?)supplier.After.Value,"B",qty,sale,fact)).CaptureNativeComponents(NativeSummaryComponents.Empty);
        var fields=new Dictionary<long,SqlPositionFeedFields>{{id,SqlPositionFeedFields.Supplier}};
        var changed=Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryPatchPlanningRows(seed.Data,fields,[Observed()],out _));
        Assert.Equal(id-1,Assert.Single(GmcSmeta.Core.Domain.CostRowPreview.TryGetChangedIndices(seed.Data.Rows,changed.Rows)!));
        var confirmed=Assert.IsType<CostSummaryAmounts.Snapshot>(CostSummaryAmounts.TryUpdateSnapshot(seed,changed));
        Assert.True(confirmed.Exact);Assert.Same(opening.Amounts,confirmed.Amounts);
        Assert.Equal(CostSummaryAmounts.Calculate(changed),confirmed.Amounts);
        Assert.Same(data.Rows[id],changed.Rows[id]);
        var inverse=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        var reverse=Assert.Single(inverse.Intent.Changes,c=>c.Target==supplier.Target);
        Assert.Equal(supplier.After,reverse.Expected);Assert.Equal(supplier.Before,reverse.Desired);
        var restored=Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryPatchPlanningRows(changed,fields,[selected.Value],out _));
        Assert.Same(opening.Amounts,CostSummaryAmounts.TryUpdateSnapshot(confirmed,restored)!.Amounts);
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(seed.Data,fields,[Observed(qty:Math.BitIncrement(2d))],out _));
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(seed.Data,fields,[Observed(sale:Math.BitIncrement(10d))],out _));
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(seed.Data,fields,[Observed(fact:Math.BitIncrement(2d))],out _));
    }

    [Fact]
    public void ConfirmedGroupFactSharesOpeningFoldAndPatchesOnlyReceiptRootsIncludingUndo()
    {
        const int count=2500;
        var ids=new HashSet<long>{1,1250,count};
        var raw=Enumerable.Range(1,count).Select(i=>SqlServerCostSummary.MapNativeSummaryPosition(i,2,
            ids.Contains(i)?"QA":"other","m",2d,10d,5d,3d,4d,2d,"A","","",true,10000L+i,true,10)).ToList();
        var original=SqlServerCostSummary.FinalizePrivateSummaryRows(raw,default,
            new SqlServerCostSummary.SummaryComponentCosts(captureNative:true),openingBounds:true)!
            .Attach(new([(2L,"system",false)],raw,[],[],0m));
        var opening=CostSummaryAmounts.PrepareSnapshot(original);
        var seed=Assert.IsType<CostSummaryAmounts.Snapshot>(CostSummaryAmounts.TryPrepareIndexedSnapshot(opening));
        Assert.Same(opening.Amounts,seed.Amounts);
        var rows=SqlServerCostSummary.SelectUniqueSummaryRows(seed.Data,ids,default)!;
        Assert.Equal(ids.Count,rows.Count);
        Assert.All(ids,id=>Assert.Same(original.Rows[(int)id-1],rows[id]));

        var epoch=Guid.NewGuid();var session=Guid.NewGuid();
        var writer=SqlProcurementFieldCommand.CreateOwnedMaterialInvoiceFactGroup(Guid.NewGuid().ToString("N"),
            ids.Select(id=>FactOriginal(id,10000+id,epoch,2d)).ToArray(),Guid.NewGuid(),session,"3",("QA","m"),Guid.NewGuid());
        var receipt=new SqlWriteReceipt(writer.Intent,writer.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var observed=receipt.Changes.Select(c=>Read(c.Target.Id-10000,c.Target.Id,10,"A",(double?)c.After.Value)).ToArray();
        var fields=ids.ToDictionary(id=>id,_=>SqlPositionFeedFields.FactCost);
        var projected=Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryPatchPlanningRows(seed.Data,fields,observed,out _));
        Assert.Equal(ids.Select(id=>(int)id-1).Order(),GmcSmeta.Core.Domain.CostRowPreview.TryGetChangedIndices(seed.Data.Rows,projected.Rows)!.Order());
        Assert.Null(CostSummaryAmounts.TryUpdateSnapshot(opening,projected)); // unrelated row buffer cannot attest this delta
        var terminal=Assert.IsType<CostSummaryAmounts.Snapshot>(CostSummaryAmounts.TryUpdateSnapshot(seed,projected));
        Assert.True(terminal.Exact);
        Assert.Equal(CostSummaryAmounts.Calculate(projected),terminal.Amounts);
        Assert.Equal(6m,terminal.Amounts.MaterialCost-seed.Amounts.MaterialCost);
        Assert.Same(original.Rows[1],projected.Rows[1]);

        var inverse=writer.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        var undoRows=inverse.Intent.Changes.Select(c=>Read(c.Target.Id-10000,c.Target.Id,10,"A",(double?)c.Desired.Value)).ToArray();
        var restored=Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryPatchPlanningRows(projected,fields,undoRows,out _));
        Assert.Equal(opening.Amounts,CostSummaryAmounts.TryUpdateSnapshot(terminal,restored)!.Amounts);
        var first=observed[0];
        observed[0]=Read(first.Id,10000+first.Id,10,"A",3d,qty:Math.BitIncrement(2d));
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(seed.Data,fields,observed,out _));
        observed[0]=Read(first.Id,10000+first.Id,20,"A",3d);
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(seed.Data,fields,observed,out _));
    }

    [Fact]
    public void ActualMaterialsFactReceiptUsesSharedSummaryMapperAndRoleRebuildOnPresenceChange()
    {
        var app=AppResourceSource.AppDirectory();
        var src=File.ReadAllText(Path.Combine(app,"EstimateView.ScopedSummaryAckReadback.cs"));
        var proof=src.Split("private static AddressedCostReadback? PrepareConfirmedSummaryFactRead(")[1]
            .Split("private static AddressedCostReadback? PrepareConfirmedSummarySupplierRead(")[0];
        foreach(var fragment in new[]{"IsMaterialInvoiceFact:true","ExactSummaryProcurementReceipt","MatchesFact(before",
            "next.MatchesFact(after","supplierWitnesses:currentSupplier","MatchesSelectedSummaryFactSupplier","SummaryProcurementRowMatches","SqlPositionFeedFields.FactCost",
            "RebuildSummaryProcurementRoles","if(presenceChanged)","CarrySummaryPlanningSales"})
            Assert.Contains(fragment,proof);
        Assert.DoesNotContain("SqlServerCostSummary.Summary(",proof);
        Assert.DoesNotContain("SqlProcurementFieldOriginal.ReadCurrent",proof);
        Assert.Contains("var (baseline,cache)=SummaryAckBasis(summary,token)",proof);
        Assert.Contains("SelectUniqueSummaryRows(baseline,ids,token)",proof);
        Assert.DoesNotContain("TryGetUniqueById",proof);
        Assert.Contains("TryPatchPlanningRows(baseline,ids.ToDictionary",proof);
        Assert.Contains("PrepareSummaryProjection(projected,summary.Options,token,cache,",proof);
        Assert.Contains("confirmedSupplierSource:old.Data)",proof);
        var core=Path.Combine(Directory.GetParent(app)!.FullName,"GmcSmeta.Core","Db");
        var delta=File.ReadAllText(Path.Combine(core,"SqlServerCostSummary.Delta.cs"));
        Assert.Contains("supplierWitnesses is not null ? SupplierPositionsSelectSql",delta);
        Assert.Contains("CaptureExistingSupplierWitness(reader,row,selectedSuppliers,supplierBudget!)",delta);
        Assert.Contains("selectedSuppliers.Count!=ids.Length",delta);
        var nativeFactRead=File.ReadAllText(Path.Combine(core,"SqlPlainPositionRead.cs"));
        Assert.Contains("materialInvoiceFact ? OwnedMaterialSupplierTemplate.Replace(",nativeFactRead);
        Assert.Contains("\"WHERE c.id=requested.contract_id\", \"WHERE \" + MaterialInvoiceFactEligibility",nativeFactRead);
        Assert.Contains("c.kind=N'kp' AND c.stage_of IS NULL AND c.locked=0",nativeFactRead);
        Assert.Contains("AND NOT EXISTS(SELECT 1 FROM dbo.positions fact_child WHERE fact_child.parent_id=p.id)",nativeFactRead);
        Assert.Contains("PrepareConfirmedSummaryFactRead(conn,tx,nonce,summaryPlanning,planningTerminal,document,page,enabled,summarySupplierNative,ct)",
            File.ReadAllText(Path.Combine(app,"EstimateView.ScopedDiscount.cs")));
        Assert.Contains("summary_scoped_own_fact_sparse",File.ReadAllText(Path.Combine(app,"EstimateView.AddressedPurchaseCostReadback.cs")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0d)]
    [InlineData(2.67500049d)]
    public void CompleteStableSupplierWorkCohortRetainsOnlyExactNativePairs(double? fact)
    {
        var epoch=Guid.NewGuid();var owner=new SqlSectionIdentity(42,9,epoch,"kp","kp",null,null,null,"",null,null,null,false,true);
        var oldWitness=new SqlServerCostSummary.SummarySupplierWitness(54,10,"buy","A",2,9,"QA","m","kp",null){NativeInvoiceFact=fact};
        var nextWitness=oldWitness with {SupplierId=20,SupplierName="B"};
        var peerWitness=oldWitness with {ProcurementId=55,SupplierId=30,SupplierName="Peer",NativeInvoiceFact=null};
        var oldSuppliers=new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>{{1,oldWitness},{2,peerWitness}};
        var newSuppliers=new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>{{1,nextWitness},{2,peerWitness}};
        var previous=Read(1,54,10,"A",fact);var assigned=Read(1,54,20,"B",fact);var peer=Read(2,55,30,"Peer",null);
        var baseline=new CostSummaryData([],SqlServerCostSummary.OwnFinancialRows([previous,peer],default),[],[],0m);
        var projected=Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryPatchPlanningRows(baseline,
            new Dictionary<long,SqlPositionFeedFields>{{1,SqlPositionFeedFields.Supplier}},[assigned],out _));
        IReadOnlySet<string> kinds=new HashSet<string>{SqlPurchasePriceKeyCommand.FixtureKind};
        var prior=SqlServerCostSummary.SummarySupplierWorkTargets(baseline,oldSuppliers,42,false,kinds);
        var current=SqlServerCostSummary.SummarySupplierWorkTargets(projected,newSuppliers,42,false,kinds);
        Assert.Equal(2,prior.Keys.Length+prior.FactKeys.Length);
        Assert.Equal(prior.Keys,current.Keys);Assert.Equal(prior.FactKeys,current.FactKeys);
        var pairs=new Dictionary<(long,string),SqlScopedNumericCell>();
        foreach(var id in new long[]{1,2})
        {
            var identity=FactOriginal(id,id+53,epoch,null).Identity;
            pairs.Add((id,"work_cost"),new(identity,SqlPositionNumericField.WorkCost,SqlWriteValue.From(3d),SqlWriteValue.From(null)));
            pairs.Add((id,"work_sell"),new(identity,SqlPositionNumericField.WorkSell,SqlWriteValue.From(4d),SqlWriteValue.From(null)));
        }
        bool Keep(CostSummaryData data,IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness> witnesses,
            IReadOnlyDictionary<(long,string),SqlScopedNumericCell> cells,SqlSectionIdentity? currentOwner=null)=>
            SqlServerCostSummary.CanRetainSummarySupplierWorkPairs(baseline,data,oldSuppliers,witnesses,prior,current,cells,currentOwner??owner);
        Assert.True(Keep(projected,newSuppliers,pairs));
        Assert.True(SqlServerCostSummary.CanRetainSummarySupplierWorkPairs(projected,baseline,newSuppliers,oldSuppliers,current,prior,pairs,owner));
        var missing=new Dictionary<(long,string),SqlScopedNumericCell>(pairs);missing.Remove((2,"work_sell"));
        Assert.False(Keep(projected,newSuppliers,missing));
        var altered=new Dictionary<(long,string),SqlScopedNumericCell>(pairs);
        altered[(1,"work_cost")]=new(pairs[(1,"work_cost")].Identity,SqlPositionNumericField.WorkCost,SqlWriteValue.From(Math.BitIncrement(3d)),SqlWriteValue.From(null));
        Assert.False(Keep(projected,newSuppliers,altered));
        altered[(1,"work_cost")]=new(pairs[(1,"work_cost")].Identity,SqlPositionNumericField.WorkCost,SqlWriteValue.From(null),SqlWriteValue.From(null));
        Assert.False(Keep(projected,newSuppliers,altered));
        Assert.False(Keep(projected,newSuppliers,pairs,owner with {ProtocolEpoch=Guid.NewGuid()}));
        Assert.False(Keep(projected,newSuppliers,pairs,owner with {Locked=true}));
        Assert.False(Keep(projected,newSuppliers,pairs,owner with {ObjectId=99}));
        var drift=new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>(newSuppliers){[1]=nextWitness with {Source="other"}};
        Assert.False(Keep(projected,drift,pairs));
        drift[1]=nextWitness with {NativeInvoiceFact=fact is null?0d:null};Assert.False(Keep(projected,drift,pairs));
        drift[1]=nextWitness with {SupplierId=null};Assert.False(Keep(projected,drift,pairs));
        Assert.False(Keep(projected with {Rows=[assigned with {},peer]},newSuppliers,pairs));
        Assert.False(SqlServerCostSummary.CanRetainSummarySupplierWorkPairs(baseline,projected,oldSuppliers,newSuppliers,prior,
            (current.Keys.Skip(1).ToArray(),current.FactKeys),pairs,owner));
    }
    [Theory]
    [InlineData(null,0d)]
    [InlineData(0d,null)]
    public void PresenceReceiptOutsideSupplierCohortBorrowsOnlyItsTwoUnchangedNativeCells(double? from,double? to)
    {
        var epoch=Guid.NewGuid();var owner=new SqlSectionIdentity(42,9,epoch,"kp","kp",null,null,null,"",null,null,null,false,true);
        var witness=new SqlServerCostSummary.SummarySupplierWitness(54,10,"buy","A",2,9,"QA","m","kp",null);
        var unrelated=witness with {ProcurementId=55,SupplierId=null,SupplierName=null,NativeInvoiceFact=from};
        var oldSuppliers=new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>{{1,witness},{2,unrelated}};
        var suppliers=new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>(oldSuppliers){[2]=unrelated with {NativeInvoiceFact=to}};
        var peer=Read(1,54,10,"A",null);var changed=Read(2,55,null,"",to);
        var baseline=new CostSummaryData([],SqlServerCostSummary.OwnFinancialRows([peer,Read(2,55,null,"",from)],default),[],[],0m);
        var projected=Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryPatchPlanningRows(baseline,
            new Dictionary<long,SqlPositionFeedFields>{{2,SqlPositionFeedFields.FactCost}},[changed],out _));
        var oldCells=new Dictionary<(long,string),SqlScopedNumericCell>();
        foreach(var (field,column,value) in new[]{(SqlPositionNumericField.WorkCost,"work_cost",3d),(SqlPositionNumericField.WorkSell,"work_sell",4d)})
            oldCells.Add((1,column),new(FactOriginal(1,54,epoch,null).Identity,field,SqlWriteValue.From(value),SqlWriteValue.From(null)));
        var plain=oldCells[(1,"work_cost")];
        oldCells.Add((99,"work_cost"),plain); // not a selected supplier key; must never cross the receipt
        var output=new Dictionary<(long,string),SqlScopedNumericCell>{{(98,"purchase_price"),plain}};
        var kinds=new HashSet<string>{SqlPurchasePriceKeyCommand.FixtureKind};
        var targets=SqlServerCostSummary.SummarySupplierWorkTargets(projected,suppliers,42,false,kinds);
        Assert.Equal((42L,1L),Assert.Single(targets.Keys));Assert.Empty(targets.FactKeys);
        bool Borrow()=>SqlServerCostSummary.TryAppendUnchangedSupplierWork(baseline,projected,oldSuppliers,suppliers,
            oldCells,owner,kinds,targets,output,default);
        var cost=oldCells[(1,"work_cost")];var sell=oldCells[(1,"work_sell")];
        Assert.True(Borrow());Assert.Equal(3,output.Count);Assert.Same(cost,output[(1,"work_cost")]);Assert.Same(sell,output[(1,"work_sell")]);
        Assert.Same(plain,output[(98,"purchase_price")]);Assert.False(output.ContainsKey((99,"work_cost")));
        output.Clear();
        suppliers[1]=witness with {};Assert.False(Borrow());Assert.Empty(output); // touched witness
        suppliers[1]=witness;oldCells.Remove((1,"work_sell"));Assert.False(Borrow());Assert.Empty(output); // incomplete pair
        oldCells.Add((1,"work_sell"),sell);output.Add((1,"work_sell"),plain);
        Assert.False(Borrow());Assert.Single(output); // exact current plain table may not be overwritten
    }

    [Fact]
    public void PresenceRoleRebuildUsesProvedCohortOrOriginalBoundedSqlRead()
    {
        var src=File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(),"EstimateView.ScopedSummaryAckReadback.cs"));
        var route=src.Split("private static OwnedSummarySnapshot? RebuildSummaryProcurementRoles(")[1].Split("// WPF's row transaction")[0];
        Assert.Contains("ReadScopedSummaryNumbers(conn,tx",route);
        Assert.Contains("SummarySupplierWorkTargets(projected,suppliers",route);
        Assert.Contains("TryAppendUnchangedSupplierWork(old.Data,projected,oldSuppliers,suppliers,",route);
        Assert.Contains("else if(!AppendExactRegroupedSummaryWork(conn,tx,projected,suppliers,owner,cursor,targets,numbers,token))return null;",route);
        Assert.Contains("summary_presence_ack_supplier_work_reused",route);
    }

    [Fact]
    public void ActiveSupplierReadbackUsesSamePublishedRowProofBeforeAndAfterWithoutNewSummaryReader()
    {
        var app=AppResourceSource.AppDirectory();
        var src=File.ReadAllText(Path.Combine(app,"EstimateView.ScopedSummaryAckReadback.cs"));
        var proof=src.Split("private static AddressedCostReadback? PrepareConfirmedSummarySupplierRead(")[1]
            .Split("private static bool AppendExactRegroupedSummaryWork(")[0];
        Assert.Contains("!SummaryProcurementRowMatches(row,witness)",proof);
        Assert.Contains("!SummaryProcurementRowMatches(r,w)",proof);
        Assert.Contains("!before.SameOwnership(after)",proof);
        Assert.Contains("SqlPositionFeedFields.Supplier",proof);
        Assert.Contains("SummarySupplierWorkTargets(projected,suppliers",proof);
        Assert.Contains("SummaryAckBasis(summary,token)",proof);
        Assert.Contains("SelectUniqueSummaryRows(baseline,ids,token)",proof);
        Assert.Contains("TryPatchPlanningRows(baseline,ids.",proof);
        Assert.Contains("CanRetainSummarySupplierWorkPairs(baseline,projected,originalSuppliers,suppliers",proof);
        Assert.Contains("PrepareSummaryProjection(projected,summary.Options,token,cache,",proof);
        Assert.Contains("confirmedSupplierSource:old.Data)",proof);
        Assert.Contains("else if(!AppendExactRegroupedSummaryWork",proof);
        Assert.DoesNotContain("witness.NativeInvoiceFact is not null",proof);
        Assert.DoesNotContain("SqlServerCostSummary.Summary(",proof);
        Assert.Contains("witness.MatchesPublishedRow(row)",src);
    }
}