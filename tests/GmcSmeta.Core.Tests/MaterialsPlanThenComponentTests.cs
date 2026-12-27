using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialsPlanThenComponentTests
{
    private const string Nonce = "abcdef0123456789abcdef0123456789";
    private readonly Guid _epoch = Guid.NewGuid(), _session = Guid.NewGuid();

    private SqlScopedNumericCell Original(long id, long? parent, double? previous, string? formula = null, string? name = null)
    {
        using var native = new DataTable();
        Type[] types = [typeof(Guid),typeof(long),typeof(long),typeof(string),typeof(string),typeof(long),
            typeof(string),typeof(string),typeof(string),typeof(string),typeof(long)];
        foreach (var t in types) native.Columns.Add("c"+native.Columns.Count,t);
        native.Rows.Add(_epoch,14L,13L,name??"Строка "+id,"шт",DBNull.Value,"","КП","Система","",(object?)parent ?? DBNull.Value);
        using var r = native.CreateDataReader(); Assert.True(r.Read());
        var basis = new SqlNoteWriteBaseline(r,12,id,true,parentOrdinal:10,componentNumeric:parent.HasValue);
        return new SqlScopedNumericCell(basis,parent.HasValue ? SqlPositionNumericField.Quantity : SqlPositionNumericField.PurchasePrice,
            SqlWriteValue.From(previous),SqlWriteValue.From(formula));
    }

    private SqlPurchasePriceKeyCommand Number(long id, long? parent, double? previous, string input)
    {
        var cell = Original(id,parent,previous);
        return parent.HasValue
            ? SqlPurchasePriceKeyCommand.CreateOwnedLogical(Nonce,cell,Guid.NewGuid(),_session,input,requireInEstimate:true)
            : SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(Nonce,cell,Guid.NewGuid(),_session,input);
    }

    private static SqlWritePreparedCommand Prepare(SqlPurchasePriceKeyCommand n) => SqlWriteExecutor.Prepare(n.Intent,n);
    private static SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand n) => new(SqlWriteExecutionState.ConfirmedApplied,
        new SqlWriteReceipt(n.Intent,n.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired))));

    [Fact]
    public void OffscreenLeafFromFullSnapshotSkipsFormulaAndRequiresTheSameNativePublication()
    {
        CostMaterialsPosition Row(long id, long? parent) =>
            new(id,14,parent,"Строка "+id,"шт",2,4m,2m,null,"","","",false);
        var parent = Row(52,null); var folded = Row(53,52); var formula = Row(51,52);
        var root = Row(1,null); var hidden = new CostMaterialsData([(14,"Система",false,null)],
            [root,parent,formula,folded],0,null,false);
        var leafQty = Original(53,52,2d);
        var numbers = new Dictionary<(long,string),SqlScopedNumericCell> {
            [(51,"qty")] = Original(51,52,2d,"2"), [(53,"qty")] = leafQty };
        var roots = new Dictionary<long,CostMaterialsPosition> { [52] = parent };
        var nonLeaves = new HashSet<long> {52};
        SqlServerCostSummary.MaterialPlanLeaf? Find(CostMaterialsData data) =>
            SqlServerCostSummary.FindMaterialPlanLeaf(data,roots,nonLeaves,numbers,12,_epoch,default);
        var witness = Assert.IsType<SqlServerCostSummary.MaterialPlanLeaf>(Find(hidden));
        var index = hidden.Positions.ToDictionary(p=>p.Id);
        Assert.True(witness.IsCurrent(root.Id,index,numbers,12,_epoch));
        index[53] = folded with {}; // an equal snapshot can reuse its published WPF hierarchy
        Assert.True(witness.IsCurrent(root.Id,index,numbers,12,_epoch));
        Assert.False(witness.IsCurrent(52,index,numbers,12,_epoch));
        Assert.False(witness.IsCurrent(root.Id,index,numbers,13,_epoch));
        Assert.False(witness.IsCurrent(root.Id,index,numbers,12,Guid.NewGuid()));
        index[53] = folded with {Qty=3m};
        Assert.False(witness.IsCurrent(root.Id,index,numbers,12,_epoch));
        Assert.Null(Find(hidden with {Positions=[root,parent,formula,index[53]]}));
        var exactLeaf=(folded with {}).CaptureNativeSaleInputs(2d,4d);
        var drift=(folded with {}).CaptureNativeSaleInputs(Math.BitIncrement(2d),4d);
        var exact=Assert.IsType<SqlServerCostSummary.MaterialPlanLeaf>(Find(hidden with {Positions=[root,parent,formula,exactLeaf]}));
        index[53]=drift;
        Assert.False(exact.IsCurrent(root.Id,index,numbers,12,_epoch));
        Assert.Null(Find(hidden with {Positions=[root,parent,formula,drift]}));
        var quantity=Prepare(Number(53,52,2d,"3"));
        Assert.True(SqlServerCostSummary.MatchesComponentSnapshot(quantity,exactLeaf));
        Assert.False(SqlServerCostSummary.MatchesComponentSnapshot(quantity,drift));
        index[53] = folded; numbers[(53,"qty")] = Original(53,52,2d);
        Assert.False(witness.IsCurrent(root.Id,index,numbers,12,_epoch));
        Assert.Null(Find(hidden with {Locked=true}));
        nonLeaves.Add(53); Assert.Null(Find(hidden)); // nested child cannot justify the plan writer
        nonLeaves.Remove(53); numbers.Remove((53,"qty")); Assert.Null(Find(hidden));
    }

    [Fact]
    public void WarmOrdinaryPlanReusesUnsignedNativeExpectationBeforeIndependentWork()
    {
        var open=new CostMaterialsData([],[],0,null,false);
        var plain=Number(1,null,3d,"7");
        var guarded=SqlServerCostSummary.ProtectMaterialPlanOrigin(plain,open);
        var unlocked=new SqlWriteExpectation(new(SqlWriteEntity.Contract,12,"locked"),SqlWriteValue.From(false));
        Assert.DoesNotContain(unlocked,plain.Intent.Expectations);
        Assert.Contains(unlocked,guarded.Intent.Expectations);
        Assert.False(SqlServerCostSummary.UnsignedMaterialOwner(Prepare(plain),12));
        Assert.True(SqlServerCostSummary.UnsignedMaterialOwner(Prepare(guarded),12));
        Assert.Equal(plain.Intent.OperationId,guarded.Intent.OperationId);
        Assert.NotEqual(plain.Intent.RequestFingerprint,guarded.Intent.RequestFingerprint);
        Assert.True(plain.Intent.Changes.SequenceEqual(guarded.Intent.Changes));
        Assert.Same(plain,SqlServerCostSummary.ProtectMaterialPlanOrigin(plain,open with {Locked=true}));
        SqlPurchasePriceKeyCommand Work(long id)
        {
            var native=Original(id,null,2d);
            return SqlPurchasePriceKeyCommand.CreateOwnedLogical(Nonce,
                new SqlScopedNumericCell(native.Identity,SqlPositionNumericField.WorkPrice,native.Value,native.FormulaEvidence),
                Guid.NewGuid(),_session,"4",requireInEstimate:true);
        }
        var work=Work(2);
        Assert.True(guarded.AllowsEstimatePriceAfterMaterialPurchase(work));
        Assert.False(Prepare(guarded).DomainScope.ConflictsWith(Prepare(work).DomainScope));
        Assert.False(guarded.AllowsEstimatePriceAfterMaterialPurchase(Work(1)));
        var inverse=guarded.CreateInverse(_session,Confirm(guarded),Guid.NewGuid());
        Assert.Contains(unlocked,inverse.Intent.Expectations);
        Assert.True(SqlServerCostSummary.UnsignedMaterialOwner(Prepare(inverse),12));
    }

    [Fact]
    public void WarmPlanCandidateIsCurrentUnsignedNativeMountedRootNotJustVisibleText()
    {
        const string relative="src/GmcSmeta.App/EstimateView.Materials.PricePreview.cs";
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,relative)))root=root.Parent;
        Assert.NotNull(root);
        var source=File.ReadAllText(Path.Combine(root!.FullName,relative));
        var guard=source.Split("private bool WarmOrdinaryMaterialPlanOriginReady(",StringSplitOptions.None)[1]
            .Split("private bool MaterialsComponentBurstReady(",StringSplitOptions.None)[0];
        foreach(var proof in new[]{"_scopedCellBurst is null","OrdinaryEstimateMoneyOwner","_doc.CompanyId is null",
            "Locked:false","AgreementId:null,BaseContractId:null,StageOf:null","identity.Owner==_scopedStructureIdentity",
            "cursor.IsSameCompletedCheckpoint(owner)","ReferenceEquals(cursor,_materialsFeedBasis)",
            "_materialsFeedObserved?.IsSameCompletedCheckpoint(cursor)==true","kinds.SetEquals(kpKinds)",
            "MaterialsWarmNumericPublication(data) is not null","Parent:null,StageSource:null,SourceOwner:null",
            "HasPublishedIndependentLeaf(root.PositionId,owner,nonce)","NativeProcurementId:null,Fact:null",
            "!root.HasChildren","!root.HasFact","Supplier.Length:0","ReferenceEquals(retained,cost)",
            "index.MountedPosition","CanProjectIndependentLeaf(target.Source,\"price\",kp)",
            "SameWarmMaterialPlanNative(owner.ProtocolEpoch,target.Source,cost)"})
            Assert.Contains(proof,guard);
        // Warm KP price/plan now supports both the original grouped
        // sort and an exactly published flat sort, not a supplier/same view.
        var patch=File.ReadAllText(Path.Combine(root.FullName,"src/GmcSmeta.App/EstimateView.Materials.KpPatch.cs"));
        var publication=patch.Split("private object? MaterialsWarmNumericPublication(",StringSplitOptions.None)[1]
            .Split("private void RememberMaterialsOrdered(",StringSplitOptions.None)[0];
        Assert.Contains("""_materialsMode!="kp" || _materialsKpContract!=_contractId""",publication);
        Assert.Contains("!ReferenceEquals(data,_materialsData)) return null",publication);
        Assert.Contains("""if (_materialsSort=="kp")""",publication);
        Assert.Contains("ReferenceEquals(data,_materialsKpPublished) && _materialsKpCounts is {} grouped",publication);
        Assert.Contains("ReferenceEquals(grouped.Source,data.Positions) ? grouped : null",publication);
        Assert.Contains("ReferenceEquals(ordered.Counts.Source,data.Positions)",publication);
        Assert.Contains("ReferenceEquals(ordered.FlatRowsFor(data,_contractId,_materialsMode,_materialsSort,_materialsOrderVersion,ordered.Counts)",publication);
        Assert.Contains("_materialsBuilt) ? ordered : null;",publication);
        var flat=patch.Split("internal IReadOnlyList<MaterialsRow>? FlatRowsFor(",StringSplitOptions.None)[1]
            .Split("private MaterialsOrderedPublication?",StringSplitOptions.None)[0];
        Assert.Contains("""Mode == "kp" && Sort != "kp" && Mode == mode && Sort == sort && Contract == contract""",flat);
        Assert.Contains("OrderVersion == order && ReferenceEquals(Data, data) && ReferenceEquals(Counts, totals) ? Rows : null;",flat);
        var caller=File.ReadAllText(Path.Combine(root.FullName,"src/GmcSmeta.App/EstimateView.Materials.cs"));
        Assert.Contains("MaterialsPlanSeriesOriginReady(row) || WarmOrdinaryMaterialPlanOriginReady(row)",caller);
        Assert.Contains("command = SqlServerCostSummary.ProtectMaterialPlanOrigin(command,firstPlanOrigin)",caller);
        var shared=File.ReadAllText(Path.Combine(root.FullName,"src/GmcSmeta.App/EstimateView.ScopedCells.cs"));
        Assert.Contains("SameWarmMaterialPlanNative(burst.Cursor.ProtocolEpoch,row,cost)",shared);
        Assert.Contains("SameWarmRootNumbers(kp,materials,row.Id,epoch)",shared);
        Assert.Contains("p.FormulaEvidence.Value is null && c.FormulaEvidence.Value is null && p.Value.Equals(c.Value)",shared);
    }

    [Fact]
    public void GuardBelongsToTheFirstTicketBeforeAdmissionAndNeverRetrofittedToARegularReceipt()
    {
        var open = new CostMaterialsData([],[],0,null,false);
        var plain = Number(1,null,null,"7.35"); var q = Number(3,2,2,"3.5");
        Assert.Same(plain,SqlServerCostSummary.ProtectMaterialPlanOrigin(plain,open with { Locked=true }));
        foreach (var standalone in new[] { Number(1,null,7.35,"7.35"),Number(1,null,7.35,""),Number(1,null,7.35,"7+2"),q })
            Assert.Same(standalone,SqlServerCostSummary.ProtectMaterialPlanOrigin(standalone,open));
        var guarded = SqlServerCostSummary.ProtectMaterialPlanOrigin(plain,open);
        var first = Prepare(guarded); var second = Prepare(q);
        var unlocked = new SqlWriteExpectation(new(SqlWriteEntity.Contract,12,"locked"),SqlWriteValue.From(false));
        Assert.DoesNotContain(unlocked,plain.Intent.Expectations); Assert.Contains(unlocked,first.Intent.Expectations);
        Assert.Equal(plain.Intent.OperationId,first.Intent.OperationId); Assert.NotEqual(plain.Intent.RequestFingerprint,first.Intent.RequestFingerprint);
        Assert.True(SqlServerCostSummary.IndependentMaterialComponentPrice(second,first));
        Assert.False(SqlServerCostSummary.IndependentMaterialComponentPrice(second,Prepare(plain)));
        var ps = Confirm(guarded); var qs = Confirm(q);
        long[]? Read(params (ISqlWriteAdapter,SqlWriteReceipt)[] records) =>
            SqlServerCostSummary.MaterialComponentReceiptIds(records,[first,second]);
        Assert.Null(Read((guarded,ps.Receipt!))); // root-only prefix needs no child projection
        Assert.Null(Read((q,qs.Receipt!))); Assert.Null(Read((guarded,Confirm(plain).Receipt!),(q,qs.Receipt!)));
        Assert.Equal(new long[]{3},Read((q,qs.Receipt!),(guarded,ps.Receipt!)));
        var cells = new Dictionary<(long,string),SqlScopedNumericCell> {
            [(1,"purchase_price")]=guarded.AdvanceOwnedLogical(_session,ps),[(3,"qty")]=q.AdvanceOwnedLogical(_session,qs) };
        Assert.True(guarded.MatchesOwnedReadback(ps.Receipt!,cells)); Assert.True(q.MatchesOwnedReadback(qs.Receipt!,cells));
        cells.Remove((3,"qty")); Assert.False(q.MatchesOwnedReadback(qs.Receipt!,cells));
        Assert.Equal(2d,q.CreateInverse(_session,qs,Guid.NewGuid()).Intent.Changes.Single(c=>c.Target.Field=="qty").Desired.Value);
        var undo = guarded.CreateInverse(_session,ps,Guid.NewGuid());
        Assert.Null(undo.Intent.Changes.Single(c=>c.Target.Field=="purchase_price").Desired.Value); Assert.Contains(unlocked,undo.Intent.Expectations);
        Assert.Throws<InvalidOperationException>(()=>guarded.CreateInverse(_session,Confirm(plain),Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(()=>q.CreateInverse(_session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0d)]
    public void BothPaintsKeepContractTotalsAndMatchExactCostCoverageAndMissingCount(double? previous)
    {
        EstimateRow Row(int id,int? parent,decimal q,decimal p,decimal? plan)=>new(RowKind.Position,parent.HasValue?2:1,id,id,
            parent.HasValue,id.ToString(),"Строка "+id,"шт",q,p,Money.Round2(q*p),plan,false,""){ SystemId=14,ParentPositionId=parent };
        EstimateRow[] rows=[Row(1,null,5,5.25m,(decimal?)previous),Row(2,null,4,10m,1m),Row(3,2,2,14m,2m),Row(4,2,1,7m,3m)];
        var header=new EstimateRow(RowKind.System,0,0,0,false,"","Система","",0,0,0,null,false,""){SystemId=14};
        var confirmed=new ContractTotals(12,"kp","test",22,0,0,0,0,0,4,0,0,3);
        var basis=new EstimateDocument(12,"","","","","test",22,true,false,"",1,4,[header,..rows],rows,confirmed){
            RoundRows=true,SmrMode="percent",SmrPercent=4 };
        var e=EstimateDeletePreview.Calculate(basis,basis.Rows,true);
        var positions=rows.Select(r=>new CostMaterialsPosition(r.Id,14,r.ParentPositionId,r.Name,r.Unit,
            r.Qty,r.Price,r.PurchasePrice,r.Id==3?1.25m:null,"","","",false)).ToArray();
        var m=new CostMaterialsData([],positions,0,null,false);
        var p=Prepare(SqlServerCostSummary.ProtectMaterialPlanOrigin(Number(1,null,previous,"7.35"),m));
        var q=Prepare(Number(3,2,2,"3.5"));
        SqlServerCostSummary.MaterialsComponentInput child=new(3,2,q.Intent.Changes,q);
        var after=m with { Positions=positions.Select(x=>x.Id switch { 1=>x with { Plan=7.35m },3=>x with { Qty=3.5m },_=>x }).ToArray() };
        Assert.True(SqlServerCostSummary.MatchesRootPriceSnapshot(p,positions[0],after.Positions[0]));
        Assert.False(SqlServerCostSummary.MatchesRootPriceSnapshot(p,positions[0] with { Plan=previous is null ? 0m : null }));
        Assert.Equal(e.Totals,SqlServerCostSummary.PreviewMaterialsComponentFamily(e,m,[child],default,p));
        var old=MaterialsTileTotals.CountSnapshot(positions);
        var tiles=MaterialsTileTotals.TryApplyExactTotalDelta(old,MaterialsKpPatchPlan.TryCreate(m,after,2,"kp")!)!.Total;
        Assert.Equal(MaterialsTileTotals.Count(after.Positions),tiles); Assert.Equal(old.Total.Rev,tiles.Rev);
        Assert.Equal(old.Total.Cost + 5m*7.35m + 1.5m*1.25m,tiles.Cost);
        Assert.Equal(old.Total.Cov + (previous is null ? 5m*5.25m : 0m),tiles.Cov);
        Assert.Equal(old.Total.Missing-(previous is null ? 1 : 0),tiles.Missing);
        Assert.Null(SqlServerCostSummary.PreviewMaterialsComponentFamily(e,m with { Positions=positions[..3] },[child],default,p));
        Assert.Null(SqlServerCostSummary.PreviewMaterialsComponentFamily(e with { Locked=true },m,[child],default,p));
    }

    [Theory]
    [InlineData(null,null)]
    [InlineData(null,0d)]
    [InlineData(0d,null)]
    [InlineData(0d,0d)]
    [InlineData(2.67499951d,1.25d)]
    public void IncompletePlanFirstKeepsStandaloneReceiptThenUsesFreshCompleteFamily(double? previous,double? actualFact)
    {
        const double lower=2.67499951d,higher=2.67500049d;
        var oldPlan=previous is double raw?Money.FromDouble(raw):(decimal?)null;
        EstimateRow Row(int id,int? parent,decimal q,decimal sale,decimal? plan,double? nativeSale=null)
        {
            var r=new EstimateRow(RowKind.Position,parent.HasValue?2:1,id,id,parent.HasValue,id.ToString(),
                "Строка "+id,"шт",q,sale,Money.Amount(q,sale),plan,false,""){SystemId=14,ParentPositionId=parent};
            if(nativeSale is double v)r.CaptureNativeSaleInputs(Totals.NativeClientValues.Read((double)q,v,null));
            return r;
        }
        using var settings=new DataTable();settings.Columns.Add("key");settings.Columns.Add("rules");
        settings.Rows.Add("test","{\"round_rows\":true,\"vat_top\":true}");
        using var reader=settings.CreateDataReader();var tags=TagRules.Read(reader);
        var terms=new TotalsContract(12,"kp","test",22m,"percent",0m,4.25m,5m,3m,7m);
        EstimateRow[] Rows(decimal? plan,double parentSale)=>[Row(1,null,5,5.25m,plan),Row(2,null,4,2.675m,1m,parentSale),
            Row(3,2,2,14m,2m),Row(4,2,1,7m,3m)];
        EstimateDocument Document(EstimateRow[] rows)
        {
            var totals=Totals.CalculateOne(tags,terms,[new(14,0m)],rows.Select(r=>new TotalsPosition(r.SystemId,r.Qty,r.Price,0m,false,r.IsSub)).ToArray(),4);
            var header=new EstimateRow(RowKind.System,0,0,0,false,"","Система","",0,0,totals.Materials,null,false,""){SystemId=14};
            return new(12,"","","","","test",22,true,false,"",1,4,[header,..rows],rows,totals)
                {RoundRows=true,RowRounding=tags.RowRounding("test"),SmrMode=terms.SmrMode,SmrPercent=terms.SmrPercent,Statistics=EstimateReader.Statistics(totals)};
        }
        CostMaterialsPosition Material(EstimateRow r)
        {
            decimal? fact=r.Id==3 && actualFact is double rawFact?Money.FromDouble(rawFact):null;
            var m=new CostMaterialsPosition(r.Id,14,r.ParentPositionId,r.Name,r.Unit,r.Qty,r.Price,r.PurchasePrice,
                fact,r.Id==3 && actualFact.HasValue?"Сохранённый поставщик":"","","",false)
                {NativeProcurementId=r.Id==3 && actualFact.HasValue?57L:null};
            if(r.NativeSaleValues?.SalePair is {} pair)m.CaptureNativeSaleInputs(pair.Qty,pair.Price);
            return m;
        }
        var before=Document(Rows(oldPlan,lower));
        var full=new CostMaterialsData([(14,"Система",false,null)],before.PositionsInOrder.Select(Material).ToArray(),terms.Transport,null,false);
        var incomplete=full with {Positions=full.Positions.Take(3).ToArray()}; // a hidden sibling/native component original is not proved yet
        var firstOriginal=Original(1,null,previous);
        var partialNumbers=new Dictionary<(long,string),SqlScopedNumericCell>{{(1,"purchase_price"),firstOriginal}};
        var roots=new Dictionary<long,CostMaterialsPosition>{{2,incomplete.Positions[1]}};
        Assert.Null(SqlServerCostSummary.FindMaterialPlanLeaf(incomplete,roots,new HashSet<long>{2},partialNumbers,12,_epoch,default));
        // Real ordinary standalone writer: no speculative unsigned guard or invented child original.
        var plan=SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(Nonce,firstOriginal,Guid.NewGuid(),_session,"7.35");
        var first=Prepare(plan);Assert.False(SqlServerCostSummary.UnsignedMaterialOwner(first,12));
        var image=Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.Create(before,before,[first.Intent.Changes],default));
        var paint=Assert.IsType<CostMaterialsData>(image.Materials(incomplete,default));
        Assert.Equal(7.35m,paint.Positions[0].Plan);Assert.Equal(before.Totals,image.Document.Totals);
        Assert.Equal(oldPlan,full.Positions[0].Plan);Assert.Equal(incomplete.Positions.Count,paint.Positions.Count);
        var ack=Confirm(plan);
        Assert.Null(SqlServerCostSummary.MaterialComponentReceiptIds([(plan,ack.Receipt!)],null));
        Assert.False(plan.MatchesOwnedReadback(ack.Receipt!,partialNumbers));
        partialNumbers[(1,"purchase_price")]=Original(1,null,7.35000049d);
        Assert.False(plan.MatchesOwnedReadback(ack.Receipt!,partialNumbers)); // equal six places is not the terminal native value
        Assert.Throws<InvalidOperationException>(()=>plan.CreateInverse(_session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));

        // The authoritative replacement has the actual terminal plan, the full
        // physical family and a fresh typed child. A peer raw-only sale drift
        // requires a source rebind even though no displayed amount changed.
        var observed=Document(Rows(7.35m,higher));
        var fresh=full with {Positions=observed.PositionsInOrder.Select(Material).ToArray()};
        Assert.Equal(before.Totals,observed.Totals);
        var patch=Assert.IsType<MaterialsKpPatchPlan>(MaterialsKpPatchPlan.TryCreate(full,fresh,2,"kp"));
        Assert.Same(fresh.Positions[1],patch.Changed[2]);
        Assert.DoesNotContain(patch.FinancialChanges,c=>c.Before.Id==2);
        var freshNumbers=new Dictionary<(long,string),SqlScopedNumericCell>
        {[(1,"purchase_price")]=Original(1,null,7.35d),[(3,"qty")]=Original(3,2,2d)};
        Assert.True(plan.MatchesOwnedReadback(ack.Receipt!,freshNumbers));
        var leaf=Assert.IsType<SqlServerCostSummary.MaterialPlanLeaf>(SqlServerCostSummary.FindMaterialPlanLeaf(fresh,
            new Dictionary<long,CostMaterialsPosition>{{2,fresh.Positions[1]}},new HashSet<long>{2},freshNumbers,12,_epoch,default));
        Assert.True(leaf.IsCurrent(1,fresh.Positions.ToDictionary(r=>r.Id),freshNumbers,12,_epoch));
        var staleIndex=fresh.Positions.ToDictionary(r=>r.Id);staleIndex[2]=full.Positions[1];
        Assert.False(leaf.IsCurrent(1,staleIndex,freshNumbers,12,_epoch));
        var q=SqlPurchasePriceKeyCommand.CreateOwnedLogical(Nonce,leaf.Cell,Guid.NewGuid(),_session,"3.5",requireInEstimate:true);
        var second=Prepare(q);Assert.False(SqlServerCostSummary.IndependentMaterialComponentPrice(second,first));
        Assert.Null(SqlServerCostSummary.MaterialComponentReceiptIds([(plan,ack.Receipt!),(q,Confirm(q).Receipt!)],[first,second]));
        var input=new SqlServerCostSummary.MaterialsComponentInput(3,2,second.Intent.Changes,second);
        Assert.Null(SqlServerCostSummary.PreviewMaterialsComponentFamily(observed,paint,[input],default));
        Assert.Null(SqlServerCostSummary.PreviewMaterialsComponentFamily(observed,fresh with
            {Positions=[fresh.Positions[0],full.Positions[1],fresh.Positions[2],fresh.Positions[3]]},[input],default));
        EstimateDocument? projected=null;
        Assert.Equal(observed.Totals,SqlServerCostSummary.PreviewMaterialsComponentFamily(observed,fresh,[input],default,share:e=>projected=e));
        var delta=Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.Create(observed,Assert.IsType<EstimateDocument>(projected),[second.Intent.Changes],default));
        var next=Assert.IsType<CostMaterialsData>(delta.Materials(fresh,default));
        Assert.Equal(3.5m,next.Positions[2].Qty);Assert.Equal(7.35m,next.Positions[0].Plan);
        Assert.Equal(fresh.Positions[2].Fact,next.Positions[2].Fact);Assert.Equal(fresh.Positions[2].NativeProcurementId,next.Positions[2].NativeProcurementId);
        Assert.Equal(fresh.Positions[2].Supplier,next.Positions[2].Supplier);
        var prior=MaterialsTileTotals.CountSnapshot(fresh.Positions);
        var after=MaterialsTileTotals.TryApplyExactTotalDelta(prior,MaterialsKpPatchPlan.TryCreate(fresh,next,1,"kp")!)!.Total;
        Assert.Equal(MaterialsTileTotals.Count(next.Positions),after);Assert.Equal(prior.Total.Rev,after.Rev);
        Assert.Equal(prior.Total.Cost+1.5m*(fresh.Positions[2].Fact??2m),after.Cost);
        var qtyAck=Confirm(q);freshNumbers[(3,"qty")]=Original(3,2,3.5d);
        Assert.True(q.MatchesOwnedReadback(qtyAck.Receipt!,freshNumbers));
        var undo=plan.CreateInverse(_session,ack,Guid.NewGuid());
        Assert.Equal(SqlWriteValue.From(previous),undo.Intent.Changes.Single(c=>c.Target.Field=="purchase_price").Desired);
        Assert.False(SqlServerCostSummary.UnsignedMaterialOwner(Prepare(undo),12));
        Assert.Equal(SqlWriteValue.From(2d),q.CreateInverse(_session,qtyAck,Guid.NewGuid()).Intent.Changes.Single(c=>c.Target.Field=="qty").Desired);
    }


    [Fact]
    public void FirstGroupPlanCannotBorrowAnIncompleteReadbackOrBecomeAnIndependentComponentPrefix()
    {
        // A displayed Materials group consists of at least two same-name/unit
        // roots; singleton keys are independent rows, not two fictitious groups.
        SqlScopedNumericCell GroupOriginal(long id,double? value)=>Original(id,null,value,name:"Строка группы");
        var roots=new[]{GroupOriginal(1,null),GroupOriginal(5,0d)};
        var selected=SqlCostGroupOriginal.FromOwnedMaterials(roots,[("Строка группы","шт")]);
        var group=SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(Nonce,roots,Guid.NewGuid(),_session,
            roots.ToDictionary(r=>r.PositionId,_=>"7.35"),Guid.NewGuid(),selected,requireInEstimate:true);
        var first=Prepare(group);var result=Confirm(group);
        Assert.Same(group,SqlServerCostSummary.ProtectMaterialPlanOrigin(group,new([],[],0,null,false)));
        Assert.False(group.MatchesOwnedGroupComposition([1]));Assert.True(group.MatchesOwnedGroupComposition([1,5]));
        var q=Number(3,2,2,"3.5");var next=Prepare(q);
        Assert.False(SqlServerCostSummary.IndependentMaterialComponentPrice(next,first));
        Assert.Null(SqlServerCostSummary.MaterialComponentReceiptIds([(group,result.Receipt!),(q,Confirm(q).Receipt!)],[first,next]));
        var observed=new Dictionary<(long,string),SqlScopedNumericCell>{[(1,"purchase_price")]=GroupOriginal(1,7.35d)};
        Assert.False(group.MatchesOwnedReadback(result.Receipt!,observed));
        observed[(5,"purchase_price")]=GroupOriginal(5,7.35000049d);
        Assert.False(group.MatchesOwnedReadback(result.Receipt!,observed));
        observed[(5,"purchase_price")]=GroupOriginal(5,7.35d);
        Assert.True(group.MatchesOwnedReadback(result.Receipt!,observed));
        var undo=group.CreateInverse(_session,result,Guid.NewGuid());
        Assert.Null(undo.Intent.Changes.Single(c=>c.Target.Id==1 && c.Target.Field=="purchase_price").Desired.Value);
        Assert.Equal(0d,undo.Intent.Changes.Single(c=>c.Target.Id==5 && c.Target.Field=="purchase_price").Desired.Value);
    }

}
