using System.Data;
using System.Reflection;
using System.Runtime.CompilerServices;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlMaterialsPlannedPurchaseTests
{
    private static SqlWriteTarget P(string field) => new(SqlWriteEntity.Position, 3, field);
    private static (SqlFinancialGraphOriginal Graph, SqlMaterialMarkupOriginal Row) Original(
        long? procurement, double? actual, double? plan = null)
    {
        Guid epoch = Guid.NewGuid();
        var identity = new SqlSectionIdentity(1,9,epoch,"","kp",12,null,null,"",null,null,null,false,true,null);
        var cells = new Dictionary<SqlWriteTarget, SqlWriteValue>
        {
            [P("name")] = SqlWriteValue.From("Example"),
            [P("unit")] = SqlWriteValue.From("pcs"),
            [P("system_id")] = SqlWriteValue.From(2L),
            [P("parent_id")] = SqlWriteValue.From(null),
            [P("stage_src")] = SqlWriteValue.From(null),
            [P("out_of_kp")] = SqlWriteValue.From(false),
            [P("purchase_price")] = SqlWriteValue.From(plan),
            [P("price")] = SqlWriteValue.From(9d),
            [P("formulas")] = SqlWriteValue.From(" { \"price\":\"=3*3\" } "),
            [new(SqlWriteEntity.System,2,"contract_id")] = SqlWriteValue.From(1L),
        };
        var native = (SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string property, object value) => typeof(SqlNoteWriteBaseline)
            .GetField($"<{property}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(native, value);
        Set(nameof(native.Schema32Fixture), true);
        Set(nameof(native.ProtocolEpoch), epoch);
        Set(nameof(native.ContractId), 1L);
        Set(nameof(native.ObjectId), 9L);
        Set(nameof(native.SystemId), 2L);
        Set(nameof(native.PositionId), 3L);
        Set(nameof(native.Field), "note");
        Set(nameof(native.Name), cells[P("name")]);
        Set(nameof(native.Unit), cells[P("unit")]);
        Set(nameof(native.CatalogId), SqlWriteValue.From(null));
        Set(nameof(native.Form), SqlWriteValue.From(""));
        return (new(Guid.NewGuid().ToString("N"), identity, new(1, cells)),
            new(new(native, cells[P("price")], cells[P("formulas")], SqlPositionNumericField.SalePrice),
                new(native, cells[P("purchase_price")], cells[P("formulas")], SqlPositionNumericField.PurchasePrice),
                procurement, SqlWriteValue.From(actual)));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(71L, 0d)]
    public void CompanyBearingUnsignedRootKeepsExactPlanAndProcurementAcrossHistory(long? procurement, double? plan)
    {
        var (graph,row) = Original(procurement, null, plan);
        Assert.True(SqlFinancialGraphCommand.SupportsMaterialsPlannedPurchase(graph, row));
        var session = Guid.NewGuid();
        var edit = SqlFinancialGraphCommand.CreateMaterialsPlannedPurchase(graph, row, "10.5", Guid.NewGuid(), session);
        SqlWriteExecutionResult Confirm(SqlFinancialGraphCommand cmd) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(cmd.Intent, cmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        var undo = edit.CreateInverse(session, Confirm(edit), Guid.NewGuid());
        var redo = undo.CreateInverse(session, Confirm(undo), Guid.NewGuid());
        foreach (var command in new[] { edit, undo, redo })
        {
            Assert.Equal(3L, command.MaterialsPlannedPurchasePositionId);
            Assert.Contains(command.Intent.Expectations, w => w.Target == P("material_plan_procurement_id") &&
                w.Expected.MatchesNative(procurement));
            Assert.True(command.MatchesMaterialsPlannedPurchaseFact(row));
            Assert.False(command.MatchesMaterialsPlannedPurchaseFact(row with { Fact = SqlWriteValue.From(0d) }));
            Assert.False(command.MatchesMaterialsPlannedPurchaseFact(row with { ProcurementId = (procurement ?? 71L) + 1 }));
            Assert.False(command.MatchesMaterialsPlannedPurchaseFact(null));
            Assert.Throws<InvalidOperationException>(()=>command.Apply(null!, null!, command.Intent));
        }
        Assert.Equal(10.5d, edit.ExpectedGraph.Cells[P("purchase_price")].Value);
        Assert.Equal(graph.Graph.Cells[P("purchase_price")], undo.ExpectedGraph.Cells[P("purchase_price")]);
        Assert.Equal(graph.Graph.Cells[P("formulas")], undo.ExpectedGraph.Cells[P("formulas")]);
        Assert.Equal(edit.ExpectedGraph.Cells[P("purchase_price")], redo.ExpectedGraph.Cells[P("purchase_price")]);
        Assert.Equal(graph.Graph.Cells[P("price")], redo.ExpectedGraph.Cells[P("price")]);
    }

    private static (SqlFinancialGraphOriginal Graph,SqlMaterialMarkupOriginal Row,SqlEstimateIdentityOriginal Identity) LiteralParent(double? initial)
    {
        var (graph,row)=Original(71,null,initial);var cells=graph.Graph.Cells.ToDictionary();
        SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        cells[P("qty")]=V(6d);cells[P("formulas")]=V("{}");
        cells[new(SqlWriteEntity.Object,graph.Identity.ObjectId,"archived")]=V(false);
        graph=graph with {Graph=new(1,cells),EstimateCells=true,IndependentCompanyQuantities=new HashSet<long>()};
        row=row with {
            Sale=new(row.Sale.Identity,cells[P("price")],cells[P("formulas")],SqlPositionNumericField.SalePrice),
            Plan=new(row.Plan.Identity,cells[P("purchase_price")],cells[P("formulas")],SqlPositionNumericField.PurchasePrice)};
        var native=new SqlEstimateIdentityOriginal(graph.FixtureNonce,graph.Identity,[
            new(3,2,null,null,false,V("Example"),V("pcs"),V(null),V(6d),V(null),V("{}"),V("{}"))]){EstimateCells=true};
        return (graph,row,native);
    }

    private static SqlWriteReceipt Receipt(SqlFinancialGraphCommand cmd)=>
        new(cmd.Intent,cmd.Intent.Changes.Select(d=>new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired)));

    private static SqlMaterialMarkupOriginal NativePlan(SqlMaterialMarkupOriginal row,SqlFinancialGraphCommand command)=>
        row with {Plan=new(row.Plan.Identity,command.ExpectedGraph.Cells[P("purchase_price")],command.ExpectedGraph.Cells[P("formulas")],
            SqlPositionNumericField.PurchasePrice)};

    [Theory]
    [InlineData("ok",1)]
    [InlineData("terms",1)]
    [InlineData("fact-zero",0)]
    [InlineData("different-purchase",0)]
    [InlineData("missing-purchase",0)]
    [InlineData("price-native",0)]
    [InlineData("sale-native",0)]
    [InlineData("native-qty",0)]
    [InlineData("map",0)]
    [InlineData("owner",0)]
    [InlineData("peer",0)]
    [InlineData("silent",0)]
    [InlineData("formula",0)]
    [InlineData("membership",0)]
    [InlineData("previous",0)]
    public void CompanyPlanLiteralKeepsExactWriterGraphOnlyWithActualNativePlanAndNullInvoice(string mode,int termReads)
    {
        var (graph,row,identity)=LiteralParent(2d);
        var session=Guid.NewGuid();
        var command=SqlFinancialGraphCommand.CreateMaterialsPlannedPurchase(graph,row,mode=="formula"?"3*4":"12",Guid.NewGuid(),session);
        var receipt=Receipt(command);
        var value=command.OwnLiteralCompanyPlan(receipt,session);
        Assert.Equal(mode!="formula",value is not null);
        var current=NativePlan(row,command);
        SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        current=mode switch
        {
            "fact-zero"=>current with {Fact=V(0d)},
            "different-purchase"=>current with {ProcurementId=72},
            "missing-purchase"=>current with {ProcurementId=null},
            "price-native"=>current with {Plan=new(current.Plan.Identity,V(Math.BitIncrement(12d)),current.Plan.Formulas,SqlPositionNumericField.PurchasePrice)},
            "sale-native"=>current with {Sale=new(current.Sale.Identity,V(Math.BitIncrement(9d)),current.Sale.Formulas,SqlPositionNumericField.SalePrice)},
            _=>current
        };
        var native=identity.Rows[3];
        native=mode=="native-qty"?native with {Quantity=V(7d)} : mode=="map"?native with {Formulas=V("{} ")}:native;
        var observed=new SqlEstimateIdentityOriginal(identity.Nonce,mode=="owner"?identity.Owner with {CompanyId=72}:identity.Owner,[native]){EstimateCells=true};
        var parent=graph;
        if(mode=="membership") parent=parent with {IndependentCompanyQuantities=new HashSet<long>{3}};
        if(mode=="previous")
        {
            var cells=parent.Graph.Cells.ToDictionary();cells[P("purchase_price")]=V(5d);parent=parent with {Graph=new(1,cells)};
        }
        var epoch=graph.Identity.ProtocolEpoch;var floor=new SqlWriteFeedCursor(epoch,10,1,7);
        var page=new SqlWriteFeedPage(new(epoch,11,1,7),[new(mode=="peer"?Guid.NewGuid():receipt.OperationId,
            session,epoch,receipt.RequestFingerprint,11,receipt.Changes.Where(d=>!d.Before.Equals(d.After)).Select(d=>d.Target).ToArray())],
            silentJournalEntries:mode=="silent");
        int terms=0;
        var read=command.AfterOwnCompanyPlan(parent,observed,floor,page,receipt,session,current,()=>{terms++;return mode!="terms";});
        Assert.Equal(termReads,terms);
        if(mode!="ok"){Assert.Null(read);return;}
        Assert.NotNull(read);Assert.Same(command.ExpectedGraph,read.Graph);
        Assert.Same(parent.IndependentCompanyQuantities,read.IndependentCompanyQuantities);
        Assert.Same(identity,identity.AfterOwnCompanyPurchase(identity.Nonce,identity.Owner,native,value!,current.Plan.Price));
        Assert.Null(identity.AfterOwnCompanyPurchase(identity.Nonce,identity.Owner,native,value!,V(Math.BitIncrement(12d))));
        Assert.Equal(V(2d),parent.Graph.Cells[P("purchase_price")]);
        Assert.Equal(V(12d),read.Graph.Cells[P("purchase_price")]);
        Assert.True(command.MatchesReadback(read));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(2d)]
    public void CompanyPlanLiteralUndoRedoPreserveSameIdentityAndNullFact(double? initial)
    {
        var (graph,row,identity)=LiteralParent(initial);
        var session=Guid.NewGuid();
        var forward=SqlFinancialGraphCommand.CreateMaterialsPlannedPurchase(graph,row,"12",Guid.NewGuid(),session);
        var undo=forward.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,Receipt(forward)),Guid.NewGuid());
        var redo=undo.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,Receipt(undo)),Guid.NewGuid());
        SqlFinancialGraphOriginal Read(SqlFinancialGraphCommand command,SqlFinancialGraphOriginal before,int version)
        {
            var receipt=Receipt(command);var value=command.OwnLiteralCompanyPlan(receipt,session);
            Assert.NotNull(value);
            var current=NativePlan(row,command);
            Assert.Same(identity,identity.AfterOwnCompanyPurchase(identity.Nonce,identity.Owner,identity.Rows[3],value,current.Plan.Price));
            var epoch=before.Identity.ProtocolEpoch;var floor=new SqlWriteFeedCursor(epoch,version-1,1,7);
            var page=new SqlWriteFeedPage(new(epoch,version,1,7),[new(receipt.OperationId,session,epoch,receipt.RequestFingerprint,version,[value.Target])]);
            var read=command.AfterOwnCompanyPlan(before,identity,floor,page,receipt,session,current,()=>true);
            Assert.NotNull(read);Assert.True(command.MatchesReadback(read));return read;
        }
        var changed=Read(forward,graph,11);var restored=Read(undo,changed,12);var reapplied=Read(redo,restored,13);
        Assert.True(SqlLinkedFinancialGraph.Same(graph.Graph,restored.Graph));
        Assert.True(SqlLinkedFinancialGraph.Same(changed.Graph,reapplied.Graph));
    }

    [Theory]
    [InlineData("stage_src", 3L, false)]
    [InlineData("parent_id", 3L, false)]
    [InlineData("system_id", 3L, true)]
    [InlineData("parent_id", 3, true)] // int and long are distinct SQL original values
    [InlineData("parent_id", null, true)]
    public void SummaryBatchMatchesIndependentRowAndDoesNotBorrowOtherGraph(string field, object? value, bool allowed)
    {
        var (original,row) = Original(null, null, Math.BitIncrement(2d));
        var cells = original.Graph.Cells.ToDictionary();
        cells[new(SqlWriteEntity.Position,4,field)] = SqlWriteValue.From(value);
        var graph = original with { Graph = new(1, cells) };
        var first = SqlFinancialGraphCommand.SummaryPlanSelection(original, 10000, default);
        var second = SqlFinancialGraphCommand.SummaryPlanSelection(graph, 10000, default);
        Assert.True(first(row)); Assert.Equal(allowed, second(row));
        Assert.Equal(SqlFinancialGraphCommand.SupportsMaterialsPlannedPurchase(graph,row), second(row));
        Assert.True(first(row)); // both closures are tied to their own immutable graph
        Assert.False(second(row with { Fact = SqlWriteValue.From(0d) }));
        Assert.Throws<OperationCanceledException>(() =>
            SqlFinancialGraphCommand.SummaryPlanSelection(graph, 2, new CancellationToken(true))(row));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(71L)]
    public void SharedAndFreshPlanPublicationBindEveryDisplayedNativeRootBeforeExposingAnEditor(long? procurement)
    {
        var (graph,row)=Original(procurement,null,Math.BitIncrement(2d));
        var shown=new CostSummaryRow(3,2,"Example","pcs",1m,"",2m,9m,0m,0m,false,false,false,false,
            2m,9m,null,null,false,2m,false,false) {ProcurementIdentityKnown=true,NativeProcurementId=procurement};
        IReadOnlyDictionary<long,SqlMaterialMarkupOriginal>? Bind(CostSummaryRow display,SqlMaterialMarkupOriginal current)=>
            SqlMaterialMarkupOriginal.BindSummaryPlans(graph,[display],[current],default);
        Assert.Same(row,Bind(shown,row)![3]);
        // If the display did not have a native procurement identity, only the
        // current full operand read can provide one (never the handoff).
        Assert.Same(row,Bind(shown with {ProcurementIdentityKnown=false},row)![3]);
        Assert.Null(Bind(shown,row with {ProcurementId=procurement is null?71L:72L}));
        Assert.Null(Bind(shown,row with {Fact=SqlWriteValue.From(0d)}));
        Assert.Null(Bind(shown with {Fact=true,FactPrice=0m},row));
        Assert.Null(Bind(shown with {Id=4},row));
        Assert.Null(Bind(shown with {SystemId=10},row));
        Assert.Null(Bind(shown with {Name="Другой"},row));
        Assert.Null(Bind(shown with {Unit="м"},row));
        Assert.Null(Bind(shown with {Plan=3m,UCost=3m},row));
        Assert.Null(SqlMaterialMarkupOriginal.BindSummaryPlans(graph,[shown,shown with {Id=4}],[row],default));
        var foreign=Original(procurement,null,Math.BitIncrement(2d)).Row;
        Assert.Null(Bind(shown,foreign)); // exact epoch belongs to its own graph
        var linked=graph.Graph.Cells.ToDictionary();linked[new(SqlWriteEntity.Position,4,"parent_id")]=SqlWriteValue.From(3L);
        Assert.Empty(SqlMaterialMarkupOriginal.BindSummaryPlans(graph with {Graph=new(1,linked)},[shown],[row],default)!);
    }

    [Fact]
    public void LinkedCostPlanRequiresOneExactRestCopyAndNativeEmptyFactAndSupplier()
    {
        var (original,row)=Original(71,null,2d);
        row=row with {Quantity=SqlWriteValue.From(1d)};
        var cells=original.Graph.Cells.ToDictionary();
        void Set(SqlWriteEntity entity,long id,string field,object? value)=>cells[new(entity,id,field)]=SqlWriteValue.From(value);
        const SqlWriteEntity Pn=SqlWriteEntity.Position,S=SqlWriteEntity.System,C=SqlWriteEntity.Contract;
        Set(Pn,3,"qty",1d);Set(S,2,"stage_sys_src",null);
        Set(C,1,"smr_mode","sum");Set(C,1,"stage_rest",false);
        Set(C,4,"object_id",9L);Set(C,4,"kind","kp");Set(C,4,"stage_of",1L);
        Set(C,4,"stage_rest",true);Set(C,4,"stage_sum",null);Set(C,4,"locked",false);
        Set(C,5,"object_id",9L);Set(C,5,"kind","kp");Set(C,5,"stage_of",1L);
        Set(C,5,"stage_rest",false);Set(C,5,"stage_sum",5d);Set(C,5,"locked",true);
        Set(S,6,"contract_id",4L);Set(S,6,"stage_sys_src",2L);
        Set(Pn,7,"system_id",6L);Set(Pn,7,"parent_id",null);Set(Pn,7,"stage_src",3L);
        Set(Pn,7,"out_of_kp",false);Set(Pn,7,"price",9d);
        Set(SqlWriteEntity.Object,9,"archived",false);
        var graph=original with {Graph=new(1,cells)};
        Assert.False(SqlFinancialGraphCommand.SupportsMaterialsPlannedPurchase(graph,row));
        Assert.True(SqlFinancialGraphCommand.SupportsLinkedMaterialsPlannedPurchase(graph,row));
        Assert.True(SqlFinancialGraphCommand.SummaryPlanSelection(graph,1000,default)(row));
        Assert.False(SqlFinancialGraphCommand.SupportsLinkedMaterialsPlannedPurchase(graph with {EstimateCells=true},row));
        Assert.False(SqlFinancialGraphCommand.SupportsLinkedMaterialsPlannedPurchase(graph,row with {Fact=SqlWriteValue.From(0d)}));
        var shown=new CostSummaryRow(3,2,"Example","pcs",1m,"",2m,9m,0m,0m,false,false,false,false,
            2m,9m,null,null,false,2m,false,false){ProcurementIdentityKnown=true,NativeProcurementId=71};
        shown.CaptureNativeSaleInputs(1d,9d);shown.CaptureNativeCostInputs(2d,null,null,null,true,null);
        Assert.True(SqlFinancialGraphCommand.MatchesLinkedPlanNative(row,71,shown.NativeReadValues,shown.NativeCostValues));
        Assert.False(SqlFinancialGraphCommand.MatchesLinkedPlanNative(row,72,shown.NativeReadValues,shown.NativeCostValues));
        Assert.False(SqlFinancialGraphCommand.MatchesLinkedPlanNative(row,71,shown.NativeReadValues,
            NativeCostInputs.Read(2d,null,null,null,true,88)));
        Assert.False(SqlFinancialGraphCommand.MatchesLinkedPlanNative(row,71,shown.NativeReadValues,
            NativeCostInputs.Read(2d,null,null,0d,true,null)));
        Assert.False(SqlFinancialGraphCommand.MatchesLinkedPlanNative(row,71,shown.NativeReadValues,
            NativeCostInputs.Read(Math.BitIncrement(2d),null,null,null,true,null)));
        Assert.Same(row,SqlMaterialMarkupOriginal.BindSummaryPlans(graph,[shown],[row],default)![3]);
        Assert.Empty(SqlMaterialMarkupOriginal.BindSummaryPlans(graph,[shown with {ProcurementIdentityKnown=false}],[row],default)!);
        SqlFinancialGraphOriginal Changed(SqlWriteTarget target,object? value)
        {
            var modified=cells.ToDictionary();modified[target]=SqlWriteValue.From(value);
            return graph with {Graph=new(1,modified)};
        }
        foreach(var changed in new[]{Changed(new(Pn,8,"stage_src"),3L),Changed(new(Pn,8,"parent_id"),7L),
            Changed(new(SqlWriteEntity.ActLine,1,"position_id"),7L),Changed(new(C,4,"locked"),true),
            Changed(new(S,6,"stage_sys_src"),100L),Changed(new(Pn,7,"price"),99d)})
            Assert.False(SqlFinancialGraphCommand.SupportsLinkedMaterialsPlannedPurchase(changed,row));
        // A selected linked plan cannot fall through to the generic graph writer.
        Assert.Throws<SqlWriteDependencyException>(()=>SqlFinancialGraphCommand.CreateMaterialsPlannedPurchase(graph,row,"3",Guid.NewGuid(),Guid.NewGuid()));
    }

    [Fact]
    public void MissingDifferentOrUnexpectedProcurementOriginalReturnsToWholeKeyedRead()
    {
        var row = Original(null, null, Math.BitIncrement(2d)).Row;
        var raw = new Dictionary<long,SqlMaterialMarkupOriginal> { [3] = row };
        Assert.Same(row, Assert.Single(SqlMaterialMarkupOriginal.OrderComplete([3], raw)!));
        Assert.Null(SqlMaterialMarkupOriginal.OrderComplete([3,5], raw));
        Assert.Null(SqlMaterialMarkupOriginal.OrderComplete([9], raw));
        raw[5] = row;
        Assert.Null(SqlMaterialMarkupOriginal.OrderComplete([3,5], raw)); // no pairing by ordinal alone
        raw.Remove(5); raw[3] = row with { ProcurementId = 73L };
        Assert.Null(SqlMaterialMarkupOriginal.OrderComplete([3], raw));
        raw[3] = row with { Fact = SqlWriteValue.From(0d) };
        Assert.Null(SqlMaterialMarkupOriginal.OrderComplete([3], raw));
    }

    [Fact]
    public void CompanySnapshotExtendsOnlySelectAndKeepsTheEntireAbsencePredicate()
    {
        var direct = SqlFinancialGraphCommand.DirectCompanyQuantitySql(false);
        var combined = SqlFinancialGraphCommand.DirectCompanyQuantitySql(false, summaryOperands: true);
        const string from = " FROM dbo.positions";
        Assert.Equal(direct[direct.IndexOf(from,StringComparison.Ordinal)..],
            combined[combined.IndexOf(from,StringComparison.Ordinal)..]);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.procurement pr WHERE pr.position_id=p.id)", combined);
        Assert.Contains("@epoch," + SqlMaterialMarkupOriginal.OperandFields +
            "CAST(NULL AS bigint),CAST(NULL AS float),p.id,p.extra_json", combined);
        Assert.Throws<ArgumentException>(() =>
            SqlFinancialGraphCommand.DirectCompanyQuantitySql(true, summaryOperands:true));
    }

    [Theory]
    [InlineData(0d)]
    [InlineData(7d)]
    public void InvoiceEvenRealZeroForbidsEditingHiddenPlan(double fact)
    {
        var (graph,row) = Original(71, fact);
        Assert.False(SqlFinancialGraphCommand.SupportsMaterialsPlannedPurchase(graph, row));
        Assert.Throws<SqlWriteDependencyException>(() => SqlFinancialGraphCommand.CreateMaterialsPlannedPurchase(
            graph, row, "10", Guid.NewGuid(), Guid.NewGuid()));
    }

    [Fact]
    public void RefusesStaleNativePlanDifferentOwnerOrDocumentLock()
    {
        var (graph,row) = Original(71, null, 2d);
        var before = row.Plan;
        var stale = new SqlPurchasePriceOriginal(before.Identity, SqlWriteValue.From(Math.BitIncrement(2d)),
            before.Formulas, SqlPositionNumericField.PurchasePrice);
        Assert.False(SqlFinancialGraphCommand.SupportsMaterialsPlannedPurchase(graph, row with { Plan = stale }));
        Assert.False(SqlFinancialGraphCommand.SupportsMaterialsPlannedPurchase(
            graph with { Identity = graph.Identity with { Locked = true } }, row));
        Assert.False(SqlFinancialGraphCommand.SupportsMaterialsPlannedPurchase(
            graph with { Identity = graph.Identity with { ObjectId = 122L } }, row));
    }

    [Theory]
    [InlineData(null, "missing", true)]
    [InlineData(71L, "missing", false)]
    [InlineData(71L, "one", true)]
    [InlineData(null, "one", false)]
    [InlineData(71L, "different", false)]
    [InlineData(71L, "zero", false)]
    [InlineData(71L, "duplicate", false)]
    public void PhysicalGuardNeverMistakesMissingRowForNullFact(long? expected, string fixture, bool pass)
    {
        using var rows = new DataTable();
        rows.Columns.Add("id", typeof(long));
        rows.Columns.Add("cost_price", typeof(double));
        if (fixture != "missing") rows.Rows.Add(fixture == "different" ? 73L : 71L,
            fixture == "zero" ? (object)0d : DBNull.Value);
        if (fixture == "duplicate") rows.Rows.Add(74L, DBNull.Value);
        using var reader = rows.CreateDataReader();
        var result = SqlFinancialGraphCommand.IsExactMaterialsPlannedPurchaseFact(reader, expected);
        Assert.Equal(pass, result);
    }
    [Fact]
    public void ParentReadbackRequiresExactProcurementWitnessInTheSameSnapshot()
    {
        const string relative = "src/GmcSmeta.App/EstimateView.MaterialMarkup.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var entry = source.IndexOf("private static ScopedFinancialBasis? ReadScopedFinancialBasisForMarkupPublication(", StringComparison.Ordinal);
        Assert.True(entry >= 0);
        var body = source[entry..];
        var read = body.IndexOf("SqlMaterialMarkupOriginal.ReadCurrent(connection, transaction, contract, [id], snapshotRead: true)", StringComparison.Ordinal);
        var check = body.IndexOf("rows.Count != 1 || !plan.MatchesMaterialsPlannedPurchaseFact(rows[0])", StringComparison.Ordinal);
        var publish = body.IndexOf("return basis;", StringComparison.Ordinal);
        Assert.True(read >= 0 && check > read && publish > check);
        Assert.Contains("MaterialsPlannedPurchasePositionId: long id", body);
        Assert.Contains("catch (SqlWriteDependencyException) { return null; }", body);
        // An optional sparse proof can fail closed before the full native
        // reader; the actual plan receipt check still has only its narrow catch.
        int fallback=body.IndexOf("var basis = ReadScopedFinancialBasis(",StringComparison.Ordinal);
        int proofCatch=body.IndexOf("catch (Exception ex) when (ex is SqlWriteDependencyException or System.IO.InvalidDataException or FormatException or OverflowException)",StringComparison.Ordinal);
        Assert.True(proofCatch>=0 && fallback>proofCatch && read>fallback);
        Assert.DoesNotContain("catch (Exception",body[fallback..]);
        Assert.DoesNotContain("catch (OperationCanceledException", body);

        var parent = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.App/EstimateView.ScopedDiscount.cs"));
        // A1965 only skips initial remainder probes; any document owner,
        // accepted receipt, pending readback or sparse history must use the
        // same exact financial/plan witness route as before.
        var passive=parent[parent.IndexOf("var passiveRestOpening =",StringComparison.Ordinal)..
            parent.IndexOf("var financialBasis =",StringComparison.Ordinal)];
        Assert.Contains("metadata.StageRest && requiredDisplayed is null && string.IsNullOrEmpty(publishedRevision)",passive);
        Assert.Contains("pending is null && !hasCellReadbacks && stageReadbacks.Length==0 && sparse is null",passive);
        Assert.Contains("var financialBasis = passiveRestOpening || historicalSparse is not null?null:companySparse?.Financial ?? retainedHeaderFinancial ?? retainedSystemFinancial ?? retainedMixedSupplierFinancial ?? ReadScopedFinancialBasisForMarkupPublication(conn, tx, nonce", parent);
        Assert.Contains("if(!passiveRestOpening && historicalSale is null && financialBasis is null && document is {Locked:false} && !cursor.IsPartial",parent);
        var history=File.ReadAllText(Path.Combine(root.FullName,"src/GmcSmeta.Core/Db/SqlFinancialGraphCommand.HistoricalKpSale.cs"));
        Assert.Contains("c.stage_of IS NULL AND c.stage_rest=0 AND c.base_contract_id IS NULL",history);
        Assert.Contains("Financial: financialBasis", parent);
        Assert.Contains("(loaded.Financial ?? loaded.HistoricalKpSale) is { } currentFinancial && financial.MatchesReadback(currentFinancial.Original)", parent);
        Assert.Contains("sale.OwnLiteralCompanyPlan(companyReceipt,literalSession) is not null",parent);
        var sparse=source.Split("private static CompanyScalarSparse? TryReadOwnCompanyScalarSparse(")[1].Split("// The #956 native/display route")[0];
        var planRead=sparse.IndexOf("SqlMaterialMarkupOriginal.ReadCurrent(conn,tx,contract,[values[0].Target.Id],snapshotRead:true)",StringComparison.Ordinal);
        var planIdentity=sparse.IndexOf("before.AfterOwnCompanyPurchase",StringComparison.Ordinal);
        var planGraph=sparse.IndexOf("command.AfterOwnCompanyPlan(prior.Original,advanced,floor,page,receipt,session,plan",StringComparison.Ordinal);
        Assert.True(planRead>=0 && planIdentity>planRead && planGraph>planIdentity);
        var collector=File.ReadAllText(Path.Combine(root.FullName,"src/GmcSmeta.App/EstimateView.ScopedCells.cs"));
        Assert.Contains("sale.OwnLiteralCompanyPlan(single.Receipt,_scopedSession) is not null",collector);
    }
    [Theory]
    [InlineData("EstimateView.Materials.cs", "ScopedMaterialsCompanyQuantityBasis", "SubmitScopedMaterialsCompanyQuantityAsync", "FinancialPlan")]
    [InlineData("EstimateView.CostSummary.cs", "ScopedSummaryCompanyQuantityBasis", "SubmitScopedSummaryCompanyQuantityAsync", "SinglePlanOriginal")]
    public void TabKeepsQuantityPlanAndIdentityOnSeparateEditorRoutes(string file, string selectQuantity,
        string submitQuantity, string plan)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        string FileAt(string name) => Path.Combine(root!.FullName, "src/GmcSmeta.App", name);
        while (root is not null && !File.Exists(FileAt(file))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(FileAt(file));
        Assert.Contains("CompanyQuantityBasis = ", source);
        Assert.Contains(selectQuantity, source);
        Assert.Contains(submitQuantity, source);
        Assert.Contains(plan, source);
        Assert.Contains("CostTabIdentity", source);
        var quantity = File.ReadAllText(FileAt("EstimateView.CostCompanyQuantity.cs"));
        Assert.Contains("await Task.Run", quantity);
        Assert.Contains("SqlFinancialGraphCommand.CreateDirectCompanyQuantity", quantity);
        Assert.Contains("await SubmitScopedCellAsync(prepared,ids,name,\"qty\"", quantity);
        Assert.DoesNotContain("SaveSummaryCells", quantity);
    }
    [Fact]
    public void SummaryIndentForARegularSystemPositionDoesNotBlockIdentityInput()
    {
        const string relative = "src/GmcSmeta.App/EstimateView.CostTabIdentity.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var start = source.IndexOf("private SqlEstimateIdentityOriginal? SummaryCostTabIdentity", StringComparison.Ordinal);
        var end = source.IndexOf("private void QueueMaterialsCostTabIdentity", start, StringComparison.Ordinal);
        var approval = source[start..end];
        Assert.Contains("row.MemberIds is not [var id] || id != row.PositionId", approval);
        Assert.Contains("if(row.HasKids || row.IsFact) return null;", approval);
        Assert.Contains("SupportsCostTabFamilyText(native,_costSummaryData,id,field)",approval);
        Assert.Contains("!original.HasChildren(id)",approval);
        Assert.DoesNotContain("row.IsIndented", approval);
        var projection = File.ReadAllText(Path.Combine(root.FullName,
            "src/GmcSmeta.App/EstimateView.CostSummary.Projection.cs"));
        Assert.Contains("SummaryRowFromRec(records[i], markKinds, odd: false, indented: true)", projection);
    }
}
