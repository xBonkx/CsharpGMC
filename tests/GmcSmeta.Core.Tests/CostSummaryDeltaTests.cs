using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class CostSummaryDeltaTests
{
    private static CostSummaryRow Row() => new(1, 2, "QA", "m", 2m, "A",
        12m, 20m, 6m, 8m, false, false, false, false,
        5m, 10m, 3m, 4m, false, 5m, true, false);

    // Exercise the same accumulator used by the active embedded Summary, not
    // the retired separate cost window's financial grouping implementation.
    private static (decimal MaterialCost,decimal MaterialSell,decimal WorkCost,decimal WorkSell)
        GroupSums(IEnumerable<CostSummaryRow> rows)
    {
        var amounts=new SummaryGroupAccumulator();
        foreach(var row in rows)amounts.Add(row.MCost,row.MSell,row.WCost,row.WSell,
            row.UCost,row.UPrice,row.UWcost,row.UWsell,false,false,false,false,
            row.NoCost,row.NoPrice,row.NowCost,row.NowSell);
        return (amounts.MaterialCost,amounts.MaterialSell,amounts.WorkCost,amounts.WorkSell);
    }

    [Fact]
    public void ExistingSupplierRegroupRecomputesGlobalNoFactPriorityAndWholeFactGroups()
    {
        var rows=Enumerable.Range(1,259).Select(i=>Row() with {Id=i,Kids=false,Work=false,
            Supplier=i<=257?"S"+i:"Fact",Fact=i>257,FactPrice=i>257?1m:null}).ToArray();
        var suppliers=rows.ToDictionary(r=>r.Id,r=>new SqlServerCostSummary.SummarySupplierWitness(r.Id+1000,
            r.Id<=257?r.Id:300,"src",r.Supplier,r.SystemId,9,r.Name,r.Unit,"kp",null){NativeInvoiceFact=r.Fact?1d:null});
        IReadOnlySet<string> kinds=new HashSet<string>{SqlPurchasePriceKeyCommand.FixtureKind};
        var before=new CostSummaryData([],rows,[],[],0m);
        var first=SqlServerCostSummary.SummarySupplierWorkTargets(before,suppliers,10,false,kinds);
        Assert.Empty(first.Keys);Assert.Empty(first.FactKeys);
        // Clear three existing assignments; an unrelated complete fact group
        // must regain eligibility, not just the edited supplier groups.
        var projected=rows.Select(r=>r.Id<=3?r with {Supplier=""}:r).ToArray();
        foreach(var id in new long[]{1,2,3})suppliers[id]=suppliers[id] with {SupplierId=null,SupplierName=null};
        var second=SqlServerCostSummary.SummarySupplierWorkTargets(before with {Rows=projected},suppliers,10,false,kinds);
        Assert.Equal(254,second.Keys.Length);Assert.Equal(new long[]{258,259},second.FactKeys.Select(x=>x.PositionId));
        Assert.DoesNotContain(second.Keys,x=>x.PositionId<=3);
        suppliers.Remove(259);
        var missing=SqlServerCostSummary.SummarySupplierWorkTargets(before with {Rows=projected},suppliers,10,false,kinds);
        Assert.Equal(second.Keys,missing.Keys);Assert.Empty(missing.FactKeys);
        var expected=second.Keys.Concat(second.FactKeys).Select(x=>x.PositionId).ToHashSet();
        var pairs=expected.SelectMany(id=>new[]{(id,SqlPositionNumericField.WorkCost),(id,SqlPositionNumericField.WorkSell)}).ToArray();
        Assert.True(SqlServerCostSummary.CompleteSummarySupplierWorkPairs(expected,pairs));
        Assert.False(SqlServerCostSummary.CompleteSummarySupplierWorkPairs(expected,pairs.SkipLast(1)));
        Assert.False(SqlServerCostSummary.CompleteSummarySupplierWorkPairs(expected,pairs.SkipLast(1).Append(pairs[0])));
        Assert.False(SqlServerCostSummary.CompleteSummarySupplierWorkPairs(expected,pairs.Append((1L,SqlPositionNumericField.WorkCost))));
        Assert.True(SqlServerCostSummary.CompleteSummarySupplierWorkPairs(new HashSet<long>(),[]));
        Assert.False(SqlServerCostSummary.CompleteSummarySupplierWorkPairs(expected,[]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProcurementPresenceNeedsExactGeneratedNativeIdentityAndPreservesAllOtherOperands(bool delete)
    {
        CostSummaryRow Read(long id,long? procurement,double plan=5d,double? fact=null,double qty=2d)=>
            SqlServerCostSummary.FinalizeRow(SqlServerCostSummary.MapNativeSummaryPosition(id,2,"QA","m",qty,10d,plan,3d,4d,fact,
                procurement.HasValue?"A":"","","",true,procurement,true,procurement.HasValue?55L:null))
                .CaptureNativeComponents(NativeSummaryComponents.Empty);
        var absent=Read(1,null);var present=Read(1,99);var unrelated=Read(2,null);
        var old=delete?present:absent;var next=delete?absent:present;
        var mask=new Dictionary<long,SqlPositionFeedFields>{{1,SqlPositionFeedFields.Supplier}};
        var exact=new Dictionary<long,(long?,long?)>{{1,(old.NativeProcurementId,next.NativeProcurementId)}};
        var data=new CostSummaryData([],SqlServerCostSummary.OwnFinancialRows([old,unrelated],default),[],[],0m);
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(data,mask,[next],out _));
        var patched=Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryPatchPlanningRows(data,mask,[next],out var delta,procurementTransitions:exact));
        Assert.Equal(0,delta);Assert.Same(next,patched.Rows[0]);Assert.Same(unrelated,patched.Rows[1]);Assert.Same(old,data.Rows[0]);
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(data,mask,[next],out _,procurementTransitions:new Dictionary<long,(long?,long?)>{{1,(old.NativeProcurementId,123)}}));
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(data,mask,[Read(1,next.NativeProcurementId,Math.BitIncrement(5d))],out _,procurementTransitions:exact));
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(data,mask,[Read(1,next.NativeProcurementId,5d,0d)],out _,procurementTransitions:exact));
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(data,mask,[Read(1,next.NativeProcurementId,5d,null,Math.BitIncrement(2d))],out _,procurementTransitions:exact));
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(data,mask,[next with {}],out _,procurementTransitions:exact));
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(data,new Dictionary<long,SqlPositionFeedFields>{{1,SqlPositionFeedFields.PurchasePrice}},[next],out _,procurementTransitions:exact));
    }

    [Fact]
    public void OnlyDeclaredFieldsMayChange()
    {
        var row = Row();
        Assert.True(SqlServerCostSummary.CanPatchCostRow(row, row with { Supplier = "B" }, "supplier"));
        Assert.True(SqlServerCostSummary.CanPatchCostRow(row, row with { MCost = 16, UCost = 7, Plan = 7 }, "purchase_price"));
        Assert.True(SqlServerCostSummary.CanPatchCostRow(row, row with { UWcost = null, WCost = 0, NowCost = true }, "work_cost"));
        Assert.True(SqlServerCostSummary.CanPatchCostRow(row, row with { UWsell = 5, WSell = 10 }, "work_sell"));
        Assert.False(SqlServerCostSummary.CanPatchCostRow(row, row with { Supplier = "B", Qty = 3 }, "supplier"));
        Assert.False(SqlServerCostSummary.CanPatchCostRow(row, row with { SystemId = 3 }, "purchase_price"));
        Assert.False(SqlServerCostSummary.CanPatchCostRow(row, row with { FactPrice = 7 }, "supplier"));
        Assert.False(SqlServerCostSummary.CanPatchCostRow(row, row, "price"));
    }

    [Fact]
    public void UnsupportedOrMissingIdentityAndCancelledReadDoNotContactSql()
    {
        using var conn = new SqlConnection();
        var summary = new CostSummaryData([], [Row()], [], [], 0);
        Assert.Null(SqlServerCostSummary.ReadChangedCostRow(conn, 1, summary, 1, "price", "r"));
        Assert.Null(SqlServerCostSummary.ReadChangedCostRow(conn, 1, summary, 2, "supplier", "r"));
        Assert.Null(SqlServerCostSummary.ReadChangedCostRow(conn, 1, summary, 1, "supplier", ""));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            SqlServerCostSummary.ReadChangedCostRow(conn, 1, summary, 1, "supplier", "r", cancellation.Token));
    }
    [Fact]
    public void FinancialSelectionIsBoundedDistinctAndPreservesRequestedOrder()
    {
        var ids = Enumerable.Range(1, 256).Reverse().Select(i => (long)i).ToArray();
        Assert.Equal(ids, SqlServerCostSummary.ValidateCostRowSelection(1, ids));
        Assert.Throws<ArgumentException>(() => SqlServerCostSummary.ValidateCostRowSelection(1, []));
        Assert.Throws<ArgumentException>(() => SqlServerCostSummary.ValidateCostRowSelection(1, [1, 1]));
        Assert.Throws<ArgumentException>(() => SqlServerCostSummary.ValidateCostRowSelection(1, [0]));
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlServerCostSummary.ValidateCostRowSelection(0, [1]));
        var visited = 0;
        IEnumerable<long> Infinite()
        {
            while (true) yield return ++visited;
        }
        Assert.Throws<ArgumentException>(() => SqlServerCostSummary.ValidateCostRowSelection(1, Infinite()));
        Assert.Equal(257, visited);
    }

    [Fact]
    public async Task CancelledSelectedFinancialReadNeverOpensSql()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SqlServerCostSummary.ReadSelectedCostRowsAsync(
            "must not connect", 1, [1L], cts.Token));
    }

    [Fact]
    public void MixedPlanningChangesPreserveClientInputsAndExactPredecessor()
    {
        var rows = SqlServerCostSummary.OwnFinancialRows(Enumerable.Range(1, 2500)
            .Select(i => Row() with { Id = i }).ToArray(), default);
        var before = new CostSummaryData([], rows, [], [], 123m);
        var snapshot = CostSummaryAmounts.PrepareSnapshot(before);
        var fields = new Dictionary<long, SqlPositionFeedFields> {
            [1] = SqlPositionFeedFields.PurchasePrice | SqlPositionFeedFields.WorkCost,
            [2500] = SqlPositionFeedFields.WorkSell
        };
        var first = rows[0] with { Plan = null, UCost = null, MCost = 2m, NoCost = true,
            UWcost = 8m, WCost = 16m };
        var last = rows[2499] with { UWsell = 15m, WSell = 30m };
        var next = Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryPatchPlanningRows(
            before, fields, [last, first], out var missing));
        Assert.Equal(1, missing);
        Assert.Same(rows[10], next.Rows[10]);
        Assert.Same(first, next.Rows[0]);
        Assert.Same(last, next.Rows[2499]);
        Assert.Equal(before.Rows[0], rows[0]);
        var delta = Assert.IsType<CostSummaryAmounts.Snapshot>(CostSummaryAmounts.TryUpdateSnapshot(snapshot, next));
        Assert.Equal(next.Amounts, delta.Amounts);
        Assert.True(delta.Exact);
        Assert.Equal(snapshot.Amounts.DocumentWorkSell, delta.Amounts.DocumentWorkSell);
        Assert.Equal(snapshot.Amounts.DocumentMaterialSell, delta.Amounts.DocumentMaterialSell);
    }

    [Fact]
    public void PlanningPatchRejectsForeignFieldsAndMissingOrRepeatedRows()
    {
        var row = Row();
        var before = new CostSummaryData([], [row], [], [], 0m);
        var fields = new Dictionary<long, SqlPositionFeedFields> { [1] = SqlPositionFeedFields.PurchasePrice };
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(before, fields, [row with { Qty = 99 }], out _));
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(before, fields, [row with { ComponentCost = 99 }], out _));
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(before, fields, [], out _));
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(before, fields, [row with { Id = 2 }], out _));
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(before with { Rows = [row, row] }, fields, [row], out _));
        Assert.Same(before, SqlServerCostSummary.TryPatchPlanningRows(before, fields, [row], out var unchanged));
        Assert.Equal(0, unchanged);
        var both = new Dictionary<long, SqlPositionFeedFields>(fields) { [2] = SqlPositionFeedFields.Supplier };
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(before, both, [row, row with { Id = 2 }], out var missing));
        Assert.Equal(0, missing);
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(before, both, [row, row], out _));
    }

    [Fact]
    public void ActualZeroAndClearedFactRetainPlanAndOnlyExpectedFinancialEffects()
    {
        var row = Row();
        var zero = row with { FactPrice = 0m, Fact = true, UCost = 0m, MCost = row.ComponentCost, NoCost = false };
        var fields = new Dictionary<long, SqlPositionFeedFields> { [row.Id] = SqlPositionFeedFields.FactCost };
        var data = new CostSummaryData([], [row], [], [], 0m);
        var next = Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryPatchPlanningRows(data, fields, [zero], out var missing));
        Assert.Equal(0, missing);
        Assert.Equal(row.Plan, next.Rows[0].Plan);
        Assert.Equal(0m, next.Rows[0].FactPrice);
        Assert.True(next.Rows[0].Fact);
        var cleared = Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryPatchPlanningRows(next, fields, [row], out _));
        Assert.Equal(row, cleared.Rows[0]);
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(data, fields, [zero with { Plan = 999m }], out _));
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(data, fields, [zero with { Supplier = "B" }], out _));
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(data, fields, [zero with { ComponentCost = 99m }], out _));
        fields[row.Id] |= SqlPositionFeedFields.Supplier;
        Assert.NotNull(SqlServerCostSummary.TryPatchPlanningRows(data, fields, [zero with { Supplier = "B" }], out _));
    }

    [Fact]
    public void ClientQuantityAndPricePermitOnlyCanonicalRowEffects()
    {
        var before = Row();
        var quantity = before with { Qty = 5m, MCost = 25m, MSell = 50m, WCost = 15m, WSell = 20m };
        Assert.True(SqlServerCostSummary.CanPatchPlanningRow(before, quantity, SqlPositionFeedFields.Quantity));
        Assert.False(SqlServerCostSummary.CanPatchPlanningRow(before, quantity with { UPrice = 11m }, SqlPositionFeedFields.Quantity));
        Assert.False(SqlServerCostSummary.CanPatchPlanningRow(before, quantity with { ComponentCost = 1m }, SqlPositionFeedFields.Quantity));
        Assert.False(SqlServerCostSummary.CanPatchPlanningRow(before, quantity with { UWcost = 4m }, SqlPositionFeedFields.Quantity));
        var both = quantity with { UPrice = 0m, MSell = 0m, NoPrice = true };
        Assert.True(SqlServerCostSummary.CanPatchPlanningRow(before, both, SqlPositionFeedFields.Quantity | SqlPositionFeedFields.SalePrice));
        Assert.False(SqlServerCostSummary.CanPatchPlanningRow(before, both, SqlPositionFeedFields.SalePrice));
        Assert.True(SqlServerCostSummary.CanPatchPlanningRow(before, before, SqlPositionFeedFields.WorkPrice));
        Assert.False(SqlServerCostSummary.CanPatchPlanningRow(before, before with { WSell = 1m }, SqlPositionFeedFields.WorkPrice));
        Assert.False(SqlServerCostSummary.CanPatchCostRow(before, quantity, "qty")); // old rev path stays narrow

        var combined = SqlPositionFeedFields.PurchasePrice | SqlPositionFeedFields.FactCost |
            SqlPositionFeedFields.Supplier | SqlPositionFeedFields.WorkCost | SqlPositionFeedFields.WorkSell |
            SqlPositionFeedFields.Quantity | SqlPositionFeedFields.SalePrice | SqlPositionFeedFields.WorkPrice;
        var changed = before with
        {
            Plan = 6m, FactPrice = 7m, Fact = true, UCost = 7m, MCost = 35m,
            NoCost = true, Supplier = "B", UWcost = 8m, WCost = 40m,
            NowCost = true, MarkupCostOverride = 8.0000001m, UWsell = 9m,
            WSell = 45m, NowSell = true, Qty = 5m, UPrice = 12m, MSell = 60m, NoPrice = true
        };
        Assert.True(SqlServerCostSummary.CanPatchPlanningRow(before, changed, combined));
        Assert.False(SqlServerCostSummary.CanPatchPlanningRow(before, changed with { ComponentCost = 99m }, combined));
        Assert.False(SqlServerCostSummary.CanPatchPlanningRow(before, changed with { SystemId = 99 }, combined));
        Assert.False(SqlServerCostSummary.CanPatchPlanningRow(before, changed, combined & ~SqlPositionFeedFields.Supplier));
    }

    [Theory]
    [InlineData("quantity",true)]
    [InlineData("price",true)]
    [InlineData("null-zero",true)]
    [InlineData("signed-zero",true)]
    [InlineData("foreign-qty",false)]
    [InlineData("foreign-price",false)]
    [InlineData("missing-current",false)]
    [InlineData("missing-prior",false)]
    public void ExactNativeSaleOperandReadbackNeverKeepsRoundedEqualStaleRows(string mode,bool accepted)
    {
        double? qty=mode=="null-zero"?null:mode=="signed-zero"?BitConverter.Int64BitsToDouble(long.MinValue):2d;
        double price=10d;
        object? nextQty=mode is "quantity" or "foreign-qty"?Math.BitIncrement(2d):mode is "null-zero" or "signed-zero"?0d:qty;
        object? nextPrice=mode is "price" or "foreign-price"?Math.BitIncrement(price):price;
        CostSummaryRow Read(object? nativeQty,object? nativePrice,bool capture)
        {
            decimal Display(object? n)=>n is double d?GmcSmeta.Core.Money.FromDouble(d):0m;
            var raw=Row() with {Qty=Display(nativeQty),UPrice=Display(nativePrice),MCost=0m};
            if(capture)raw.CaptureNativeSaleInputs(nativeQty,nativePrice);
            return SqlServerCostSummary.FinalizeRow(raw);
        }
        var displayed=Read(qty,price,mode!="missing-prior");
        var current=Read(nextQty,nextPrice,mode!="missing-current");
        Assert.Equal(displayed,current); // monetary display intentionally ignores native evidence
        Assert.False(displayed.SameNativeSaleInputs(current));
        var mask=mode switch
        {
            "quantity" or "null-zero" or "signed-zero" or "foreign-price"=>SqlPositionFeedFields.Quantity,
            "price" or "foreign-qty"=>SqlPositionFeedFields.SalePrice,
            _=>SqlPositionFeedFields.PurchasePrice
        };
        Assert.Equal(accepted,SqlServerCostSummary.CanPatchPlanningRow(displayed,current,mask));
        // Both actual and detached projections are tested with the same owned
        // immutable buffer the Summary/Totals shared native reader publishes.
        var rows=SqlServerCostSummary.OwnFinancialRows(Enumerable.Range(1,2500)
            .Select(i=>i==1?displayed:Row() with {Id=i}).ToArray(),default);
        var data=new CostSummaryData([],rows,[],[],0m);
        var snapshot=CostSummaryAmounts.PrepareSnapshot(data);
        var fields=new Dictionary<long,SqlPositionFeedFields>{{1L,mask}};
        var advance=SqlServerCostSummary.TryPatchPlanningRows(data,fields,[current],out var missing);
        Assert.Equal(0,missing);
        Assert.Same(displayed,data.Rows[0]);
        if(!accepted){Assert.Null(advance);return;}
        Assert.NotNull(advance);
        Assert.NotSame(data,advance);
        Assert.Same(current,advance.Rows[0]);
        Assert.Same(rows[2499],advance.Rows[2499]);
        Assert.Equal(current.NativeSaleValues,advance.Rows[0].NativeSaleValues);
        var changed=GmcSmeta.Core.Domain.CostRowPreview.TryGetChangedIndices(data.Rows,advance.Rows);
        Assert.Equal(0,Assert.Single(changed!));
        var amounts=Assert.IsType<CostSummaryAmounts.Snapshot>(CostSummaryAmounts.TryUpdateSnapshot(snapshot,advance));
        Assert.Same(snapshot.Amounts,amounts.Amounts); // actual contributions are unchanged
        var groupBefore=Assert.Single(CostViewGroups.InFirstSeenOrder(data.Rows,r=>MaterialsMerge.IdentityKey(r.Name,r.Unit)));
        var groupAfter=Assert.Single(CostViewGroups.InFirstSeenOrder(advance.Rows,r=>MaterialsMerge.IdentityKey(r.Name,r.Unit)));
        Assert.Equal(groupBefore.Key,groupAfter.Key);
        Assert.Equal(groupBefore.Members.Select(r=>r.Id),groupAfter.Members.Select(r=>r.Id));
        Assert.Equal(GroupSums(groupBefore.Members),GroupSums(groupAfter.Members));
    }

    [Theory]
    [InlineData(17,"qty")]
    [InlineData(18,"price")]
    [InlineData(17,"null-zero")]
    [InlineData(18,"signed-zero")]
    public void NativeWorkRowsKeepPhysicalBitsButNeverGainOrdinarySaleProof(int ordinal,string field)
    {
        double? qty=field=="null-zero"?null:field=="signed-zero"?BitConverter.Int64BitsToDouble(long.MinValue):2d;
        double price=10d;
        CostSummaryRow Read(object? q,object? p)
        {
            object?[] values=[1L,2L,"Монтаж воздуховодов","шт",q,p,5d,3d,4d,false,null,null,"","sum","","",null];
            if(ordinal==18)values=[..values,7d]; // existing client work_price column
            values=[..values,null];
            using var table=new DataTable();for(int i=0;i<values.Length;i++)table.Columns.Add("c"+i,typeof(object));
            table.Rows.Add(values.Select(v=>v??DBNull.Value).ToArray());
            using var reader=table.CreateDataReader();Assert.True(reader.Read());
            return SqlServerCostSummary.FinalizeRow(SqlServerCostSummary.MapSummaryPosition(reader,supplierIdOrdinal:ordinal));
        }
        var before=Read(qty,price);
        var after=Read(field=="qty"?Math.BitIncrement(2d):field is "null-zero" or "signed-zero"?0d:qty,
            field=="price"?Math.BitIncrement(price):price);
        Assert.True(before.Work); Assert.Equal(before,after);
        Assert.Null(before.NativeSaleValues);Assert.Null(after.NativeSaleValues);
        Assert.NotNull(before.NativeReadValues);Assert.NotNull(after.NativeReadValues);
        Assert.False(before.SameNativeInputs(after));Assert.Null((before with{}).NativeReadValues);
        var mask=field=="price"?SqlPositionFeedFields.SalePrice:SqlPositionFeedFields.Quantity;
        Assert.True(SqlServerCostSummary.CanPatchPlanningRow(before,after,mask));
        Assert.False(SqlServerCostSummary.CanPatchPlanningRow(before,after,SqlPositionFeedFields.WorkCost));
        var data=new CostSummaryData([],SqlServerCostSummary.OwnFinancialRows([before,Row() with {Id=2}],default),[],[],0m);
        var next=Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryPatchPlanningRows(data,
            new Dictionary<long,SqlPositionFeedFields>{{1,mask}},[after],out _));
        Assert.Same(after,next.Rows[0]); Assert.Same(data.Rows[1],next.Rows[1]);
        Assert.Null(SqlServerCostSummary.TryReuseEqualReadback(data,next));
        var scalar=field=="price"?"price":"qty";
        object? original=field=="price"?(object)price:qty;
        var change=new SqlWriteChange(new(SqlWriteEntity.Position,1,scalar),SqlWriteValue.From(original),SqlWriteValue.From(7d));
        Assert.Single(SqlServerCostSummary.PreparedMoneyRows(data,[1], [change]));
        Assert.Empty(SqlServerCostSummary.PreparedMoneyRows(next,[1],[change]));
    }

    [Theory]
    [InlineData("purchase_price",5d)]
    [InlineData("work_cost",3d)]
    [InlineData("work_sell",4d)]
    public void PreparedPlanningScalarChecksNativeSelectedOldBitsAndRetainsRawMarkupOperand(string field,double raw)
    {
        var original=NativeCostsRow(field=="purchase_price"?Math.BitIncrement(raw):5d,
            field=="work_cost"?Math.BitIncrement(raw):3d,field=="work_sell"?Math.BitIncrement(raw):4d,6d);
        var data=new CostSummaryData([], [original], [], [], 0m);
        const double desired=7.123456789012345d;
        SqlWriteChange Change(double old)=>new(new(SqlWriteEntity.Position,1,field),SqlWriteValue.From(old),SqlWriteValue.From(desired));
        Assert.Empty(SqlServerCostSummary.PreparedMoneyRows(data,[1],[Change(raw)]));
        Assert.Empty(SqlServerCostSummary.PreparedMoneyRows(data,[1],[Change(raw)],clearFamilies:true));
        var predicted=Assert.Single(SqlServerCostSummary.PreparedMoneyRows(data,[1],[Change(Math.BitIncrement(raw))])).Value;
        Assert.Null(predicted.NativeReadValues);Assert.Null(predicted.NativeCostValues);
        if(field=="work_cost")
        {
            Assert.Equal(GmcSmeta.Core.Money.FromDouble(desired),predicted.UWcost);
            Assert.Equal(Convert.ToDecimal(desired),predicted.MarkupCostOverride);
        }
        Assert.Same(original,data.Rows[0]);
    }

    [Fact]
    public void ExactSameNativeSaleOperandsStillReuseUnchangedSummaryRows()
    {
        var before=Row().CaptureNativeSaleInputs(2d,10d);
        var after=Row().CaptureNativeSaleInputs(2d,10d);
        var data=new CostSummaryData([],SqlServerCostSummary.OwnFinancialRows([before],default),[],[],0m);
        Assert.Same(data,SqlServerCostSummary.TryPatchPlanningRows(data,new Dictionary<long,SqlPositionFeedFields>
            {{before.Id,SqlPositionFeedFields.WorkCost}},[after],out var missing));
        Assert.Equal(0,missing);
    }


    private static CostSummaryRow NativeCostsRow(double? plan,double? cost,double? sell,double? fact) =>
        SqlServerCostSummary.FinalizeRow(SqlServerCostSummary.MapNativeSummaryPosition(1,2,"QA","m",2d,10d,
            plan,cost,sell,fact,"A","","",true,54));

    [Theory]
    [InlineData(SqlPositionFeedFields.PurchasePrice)]
    [InlineData(SqlPositionFeedFields.WorkCost)]
    [InlineData(SqlPositionFeedFields.WorkSell)]
    [InlineData(SqlPositionFeedFields.FactCost)]
    public void ActualNativePlanningAndInvoiceBitsCannotBeHiddenByEqualRoundedSummaryRows(SqlPositionFeedFields mask)
    {
        var before=NativeCostsRow(5d,3d,4d,6d);
        var current=NativeCostsRow(mask==SqlPositionFeedFields.PurchasePrice?Math.BitIncrement(5d):5d,
            mask==SqlPositionFeedFields.WorkCost?Math.BitIncrement(3d):3d,
            mask==SqlPositionFeedFields.WorkSell?Math.BitIncrement(4d):4d,
            mask==SqlPositionFeedFields.FactCost?Math.BitIncrement(6d):6d);
        Assert.Equal(before,current);
        Assert.True(before.SameNativeSaleInputs(current));
        Assert.NotNull(before.NativeCostValues); Assert.NotNull(current.NativeCostValues);
        Assert.False(before.SameNativeInputs(current));
        Assert.Null((before with {}).NativeCostValues);
        Assert.True(SqlServerCostSummary.CanPatchPlanningRow(before,current,mask));
        Assert.False(SqlServerCostSummary.CanPatchPlanningRow(before,current,SqlPositionFeedFields.Supplier));
        Assert.False(SqlServerCostSummary.CanPatchPlanningRow(before,current with {},mask));
        var rows=SqlServerCostSummary.OwnFinancialRows(Enumerable.Range(1,2500)
            .Select(i=>i==1?before:Row() with {Id=i}).ToArray(),default);
        var data=new CostSummaryData([],rows,[],[],0m);
        var amounts=CostSummaryAmounts.PrepareSnapshot(data);
        var next=Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryPatchPlanningRows(data,
            new Dictionary<long,SqlPositionFeedFields>{{1,mask}},[current],out var missing));
        Assert.Equal(0,missing);
        Assert.Same(current,next.Rows[0]); Assert.Same(rows[2499],next.Rows[2499]);
        Assert.Same(before,data.Rows[0]);
        Assert.Equal(0,Assert.Single(GmcSmeta.Core.Domain.CostRowPreview.TryGetChangedIndices(data.Rows,next.Rows)!));
        Assert.Same(amounts.Amounts,Assert.IsType<CostSummaryAmounts.Snapshot>(CostSummaryAmounts.TryUpdateSnapshot(amounts,next)).Amounts);
        Assert.Null(SqlServerCostSummary.TryReuseEqualReadback(data,next));
        var same=NativeCostsRow(5d,3d,4d,6d);
        Assert.Same(data,SqlServerCostSummary.TryPatchPlanningRows(data,
            new Dictionary<long,SqlPositionFeedFields>{{1,mask}},[same],out _));
    }

    [Fact]
    public void InvoiceNativeNullZeroAndSignedZeroAreNotAPlannedPrice()
    {
        var plan=NativeCostsRow(5d,3d,4d,null);
        var zero=NativeCostsRow(5d,3d,4d,0d);
        var negative=NativeCostsRow(5d,3d,4d,BitConverter.Int64BitsToDouble(long.MinValue));
        Assert.Null(plan.FactPrice); Assert.Equal(5m,plan.UCost);
        Assert.True(zero.Fact); Assert.Equal(0m,zero.UCost); Assert.Equal(plan.Plan,zero.Plan);
        Assert.Equal(zero,negative); Assert.False(zero.SameNativeInputs(negative));
        Assert.True(SqlServerCostSummary.CanPatchPlanningRow(plan,zero,SqlPositionFeedFields.FactCost));
        Assert.True(SqlServerCostSummary.CanPatchPlanningRow(zero,plan,SqlPositionFeedFields.FactCost));
        Assert.True(SqlServerCostSummary.CanPatchPlanningRow(zero,negative,SqlPositionFeedFields.FactCost));
        Assert.False(SqlServerCostSummary.CanPatchPlanningRow(zero,negative,SqlPositionFeedFields.PurchasePrice));
    }


    private static CostSummaryRow SupplierNativeRow(long id,long procurement,long? supplierId,string supplier,double? fact,int supplierOrdinal=17)
    {
        object?[] values=[id,2L,"QA","m",2d,10d,5d,3d,4d,false,null,fact,supplier,"sum","","",procurement];
        if(supplierOrdinal==18) values=[..values,7d]; // existing client work_price ordinal 17
        values=[..values,supplierId];
        using var table=new DataTable();
        for(var i=0;i<values.Length;i++) table.Columns.Add("c"+i,typeof(object));
        table.Rows.Add(values.Select(v=>v??DBNull.Value).ToArray());
        using var reader=table.CreateDataReader();Assert.True(reader.Read());
        return SqlServerCostSummary.FinalizeRow(SqlServerCostSummary.MapSummaryPosition(reader,supplierIdOrdinal:supplierOrdinal));
    }

    [Theory]
    [InlineData(17)]
    [InlineData(18)]
    public void SameSupplierLabelCannotHideAnUnaddressedNativeSupplierIdentity(int ordinal)
    {
        var before=SupplierNativeRow(1,54,10,"A",6d,ordinal);
        var changed=SupplierNativeRow(1,54,20,"A",6d,ordinal);
        Assert.Equal(before,changed);
        Assert.True(before.NativeCostValues!.Value.SupplierKnown);
        Assert.Equal(10L,before.NativeCostValues.Value.SupplierId);
        Assert.Equal(20L,changed.NativeCostValues!.Value.SupplierId);
        Assert.False(before.SameNativeInputs(changed));
        Assert.False(SqlServerCostSummary.CanPatchPlanningRow(before,changed,SqlPositionFeedFields.WorkCost));
        Assert.True(SqlServerCostSummary.CanPatchPlanningRow(before,changed,SqlPositionFeedFields.Supplier));
        Assert.False(SqlServerCostSummary.CanPatchPlanningRow(before,SupplierNativeRow(1,54,10,"renamed catalog",6d,ordinal),SqlPositionFeedFields.Supplier));
        var unknown=NativeCostsRow(5d,3d,4d,6d);
        Assert.False(unknown.NativeCostValues!.Value.SupplierKnown);
        Assert.False(SqlServerCostSummary.CanPatchPlanningRow(before,unknown,SqlPositionFeedFields.Supplier));
        Assert.False(SqlServerCostSummary.CanPatchPlanningRow(unknown,unknown,SqlPositionFeedFields.Supplier));
        var data=new CostSummaryData([],SqlServerCostSummary.OwnFinancialRows([before,Row() with {Id=2}],default),[],[],0m);
        var mask=new Dictionary<long,SqlPositionFeedFields>{{1,SqlPositionFeedFields.Supplier}};
        var next=Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryPatchPlanningRows(data,mask,[changed],out var missing));
        Assert.Equal(0,missing); Assert.Same(changed,next.Rows[0]); Assert.Same(data.Rows[1],next.Rows[1]);
        Assert.Null(SqlServerCostSummary.TryReuseEqualReadback(data,next));
        var cleared=SupplierNativeRow(1,54,null,"",6d,ordinal);
        Assert.True(cleared.NativeCostValues!.Value.SupplierKnown); Assert.Null(cleared.NativeCostValues.Value.SupplierId);
        Assert.True(SqlServerCostSummary.CanPatchPlanningRow(before,cleared,SqlPositionFeedFields.Supplier));
        Assert.False(SqlServerCostSummary.CanPatchPlanningRow(before,cleared,SqlPositionFeedFields.FactCost));
    }

    [Fact]
    public void CompleteProcurementWindowReusesUntouchedRootsAndRegroupsNativeSupplierAndInvoiceChanges()
    {
        var a=SupplierNativeRow(1,54,10,"A",6d);
        var b=SupplierNativeRow(2,55,10,"A",6d);
        var c=SupplierNativeRow(3,56,20,"B",6d);
        var moved=SupplierNativeRow(2,55,20,"B",0d);
        var rows=SqlServerCostSummary.OwnFinancialRows([a,b,c],default);
        var data=new CostSummaryData([],rows,[],[],0m);
        var floor=new SqlWriteFeedCursor(Guid.NewGuid(),10,2,1);
        SqlWriteFeedPage Page(params SqlWriteTarget[] targets)=>new(new(floor.ProtocolEpoch,11,floor.TrackingStartVersion,floor.JournalTableObjectId),
            [new SqlWriteNotification(Guid.NewGuid(),Guid.NewGuid(),floor.ProtocolEpoch,new string('A',64),11,targets)]);
        HashSet<long> roots=[1,2,3];var procurements=new Dictionary<long,long>{{54,1},{55,2},{56,3}};
        Assert.True(SqlFinancialArticleSnapshot.TryPlanWindow(floor,Page(new(SqlWriteEntity.Procurement,55,"supplier_id"),
            new(SqlWriteEntity.Procurement,55,"cost_price")),roots,out var mask,procurements:procurements));
        Assert.Equal(SqlPositionFeedFields.Supplier|SqlPositionFeedFields.FactCost,mask[2]);
        Assert.False(SqlFinancialArticleSnapshot.TryPlanWindow(floor,Page(new SqlWriteTarget(SqlWriteEntity.Procurement,99,"supplier_id")),roots,out _,procurements:procurements));
        var next=Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryPatchPlanningRows(data,mask,[moved],out var missing));
        Assert.Equal(0,missing); Assert.Same(a,next.Rows[0]); Assert.Same(c,next.Rows[2]); Assert.Same(moved,next.Rows[1]);
        var groups=SummaryProjectionGroups.InViewOrder(next.Rows,next.Systems,new Dictionary<long,string>(),
            true,r=>r,default).ToDictionary(g=>g.SupplierKey!,g=>g.Items.ToArray());
        Assert.Equal(new long[]{1},groups["A"].Select(r=>r.Id).ToArray());
        Assert.Equal(new long[]{2,3},groups["B"].Select(r=>r.Id).ToArray());
        Assert.Equal(12m,GroupSums(groups["A"]).MaterialCost); Assert.Equal(12m,GroupSums(groups["B"]).MaterialCost);
        Assert.Equal(36m,data.Amounts.MaterialCost); Assert.Equal(24m,next.Amounts.MaterialCost);
        Assert.Equal(data.Amounts.MaterialSell,next.Amounts.MaterialSell);
        Assert.Equal(next.Amounts,Assert.IsType<CostSummaryAmounts.Snapshot>(CostSummaryAmounts.TryUpdateSnapshot(CostSummaryAmounts.PrepareSnapshot(data),next)).Amounts);
    }

    private static object?[][] Children() =>
    [
        [1L,2L,1d,101L,2d,false,null,null,null],
        [1L,2L,2d,102L,1d,false,2d,501L,10L],
        [1L,2L,0d,103L,null,false,null,502L,null], // unpriced child
        [1L,2L,1d,104L,3d,true,null,null,null] // outside KP child
    ];

    private static CostSummaryRow NativeChildrenRow(object?[][] children,SqlPositionFeedFields change=0,
        bool capture=true,long id=1)
    {
        using var table=new DataTable();
        for(int i=0;i<9;i++) table.Columns.Add("c"+i,typeof(object));
        foreach(var child in children) table.Rows.Add(child.Select(v=>v??DBNull.Value).ToArray());
        var costs=new SqlServerCostSummary.SummaryComponentCosts(capture);
        using var reader=table.CreateDataReader();
        while(reader.Read())
        {
            costs.ObserveNative(reader,id);
            var cost=reader.IsDBNull(6)?reader.GetValue(4):reader.GetValue(6);
            if(!Equals(cost,DBNull.Value) && (reader.IsDBNull(5)||!Convert.ToBoolean(reader.GetValue(5))))
                costs.Add(id,Convert.ToDecimal(reader.GetValue(2)),Convert.ToDecimal(cost));
        }
        var supplier=(change & SqlPositionFeedFields.Supplier)!=0;
        var roots=new List<CostSummaryRow> { SqlServerCostSummary.MapNativeSummaryPosition(id,2,"QA","m",
            (change & SqlPositionFeedFields.Quantity)!=0?3d:2d,(change & SqlPositionFeedFields.SalePrice)!=0?11d:10d,
            (change & SqlPositionFeedFields.PurchasePrice)!=0?7d:5d,(change & SqlPositionFeedFields.WorkCost)!=0?4d:3d,
            (change & SqlPositionFeedFields.WorkSell)!=0?6d:4d,(change & SqlPositionFeedFields.FactCost)!=0?0d:6d,
            supplier?"B":"A","","",true,54+id,true,supplier?20:10) };
        SqlServerCostSummary.FinalizePrivateSummaryRows(roots,default,costs);
        return roots.Single();
    }

    [Theory]
    [InlineData(SqlPositionFeedFields.PurchasePrice)]
    [InlineData(SqlPositionFeedFields.WorkCost)]
    [InlineData(SqlPositionFeedFields.WorkSell)]
    [InlineData(SqlPositionFeedFields.FactCost)]
    [InlineData(SqlPositionFeedFields.Supplier)]
    [InlineData(SqlPositionFeedFields.Quantity)]
    [InlineData(SqlPositionFeedFields.SalePrice)]
    [InlineData(SqlPositionFeedFields.WorkPrice)]
    [InlineData(SqlPositionFeedFields.Supplier|SqlPositionFeedFields.FactCost|SqlPositionFeedFields.PurchasePrice|SqlPositionFeedFields.WorkCost)]
    public void EveryAddressedRootFieldRequiresTheSameCompleteOrderedNativeChildren(SqlPositionFeedFields fields)
    {
        var before=NativeChildrenRow(Children());
        var exact=NativeChildrenRow(Children(),fields);
        Assert.Equal(4,before.NativeComponents!.Value.Count);
        Assert.Equal(6m,before.ComponentCost);
        Assert.Equal(before.NativeComponents,exact.NativeComponents);
        Assert.True(SqlServerCostSummary.CanPatchPlanningRow(before,exact,fields));
        var drift=Children();drift[1][4]=Math.BitIncrement(1d); // plan under unchanged fact
        var changed=NativeChildrenRow(drift,fields);
        Assert.Equal(exact,changed); // displayed row and subtotal identical
        Assert.False(exact.SameNativeInputs(changed));
        Assert.False(SqlServerCostSummary.CanPatchPlanningRow(before,changed,fields));
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(new([], [before], [], [], 0m),new Dictionary<long,SqlPositionFeedFields>{{1,fields}},
            [changed],out _));
        Assert.Null((exact with {}).NativeComponents);
        Assert.False(SqlServerCostSummary.CanPatchPlanningRow(before,exact with {},fields));
        Assert.False(SqlServerCostSummary.CanPatchPlanningRow(before,NativeChildrenRow(Children(),fields,capture:false),fields));
        var untouched=Row() with { Id=2 };
        var data=new CostSummaryData([],SqlServerCostSummary.OwnFinancialRows([before,untouched],default),[],[],0m);
        var next=Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryPatchPlanningRows(data,
            new Dictionary<long,SqlPositionFeedFields>{{1,fields}},[exact],out _));
        Assert.Same(untouched,next.Rows[1]);Assert.Equal(exact,next.Rows[0]);
        Assert.Equal(next.Amounts,Assert.IsType<CostSummaryAmounts.Snapshot>(CostSummaryAmounts.TryUpdateSnapshot(
            CostSummaryAmounts.PrepareSnapshot(data),next)).Amounts);
    }

    [Fact]
    public void NativeChildReorderMembershipSupplierNullableAndHiddenOperandDriftCannotHideInEqualGroupTotals()
    {
        var before=NativeChildrenRow(Children());
        var candidates=new List<object?[][]>();
        void Drift(int child,int field,object? value)
        { var rows=Children();rows[child][field]=value;candidates.Add(rows); }
        Drift(0,3,111L); // same cost, different child
        Drift(0,1,20L); // changed section
        Drift(1,7,999L); // changed procurement
        Drift(1,8,20L); // changed supplier ID
        Drift(0,2,Math.BitIncrement(1d));
        Drift(1,6,Math.BitIncrement(2d));
        Drift(2,5,null); // native NULL vs false on unpriced child
        Drift(2,4,0d); // zero-quantity child, NULL vs actual zero
        Drift(3,4,4d); // outside KP excluded from root subtotal
        Drift(2,2,-0d); // same displayed zero
        var order=Children();(order[0],order[1])=(order[1],order[0]);candidates.Add(order);
        candidates.Add(Children().Where((_,i)=>i!=2).ToArray()); // unpriced child removed
        candidates.Add([..Children(),[1L,2L,1d,105L,null,false,null,null,null]]);
        foreach(var rows in candidates)
        {
            var changed=NativeChildrenRow(rows);
            Assert.Equal(before,changed);
            Assert.False(before.SameNativeInputs(changed));
            Assert.False(SqlServerCostSummary.CanPatchPlanningRow(before,changed,SqlPositionFeedFields.Supplier));
        }
        var absent=NativeChildrenRow([]);
        var unpriced=NativeChildrenRow([[1L,2L,1d,105L,null,false,null,null,null]]);
        Assert.False(absent.Kids); Assert.False(unpriced.Kids);
        Assert.Equal(NativeSummaryComponents.Empty,absent.NativeComponents);
        Assert.Equal(absent,unpriced);
        Assert.False(SqlServerCostSummary.CanPatchPlanningRow(absent,unpriced,SqlPositionFeedFields.PurchasePrice));
        var repeated=Children();repeated[1][3]=101L;
        var ambiguous=NativeChildrenRow(repeated);
        Assert.Equal(NativeSummaryComponents.Unavailable,ambiguous.NativeComponents);
        Assert.False(SqlServerCostSummary.CanPatchPlanningRow(ambiguous,ambiguous,SqlPositionFeedFields.Supplier));
        var legacy=NativeChildrenRow(Children(),capture:false);
        Assert.Null(legacy.NativeComponents);
        Assert.True(SqlServerCostSummary.CanPatchPlanningRow(legacy,legacy,SqlPositionFeedFields.Supplier));
    }

    [Fact]
    public void ExactComponentWitnessSurvivesAffectedSupplierFactRegroupAndPreservesUnchangedRoots()
    {
        var a=NativeChildrenRow([]);
        var b=NativeChildrenRow(Children(),id:1);
        // Keep a distinct untouched source row with its own native proof.
        var untouched=NativeChildrenRow([],id:2);
        var current=NativeChildrenRow(Children(),SqlPositionFeedFields.Supplier|SqlPositionFeedFields.FactCost);
        var data=new CostSummaryData([],SqlServerCostSummary.OwnFinancialRows([b,untouched],default),[],[],0m);
        var next=Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryPatchPlanningRows(data,
            new Dictionary<long,SqlPositionFeedFields>{{1,SqlPositionFeedFields.Supplier|SqlPositionFeedFields.FactCost}},
            [current],out _));
        Assert.Same(current,next.Rows[0]);Assert.Same(untouched,next.Rows[1]);
        var groups=SummaryProjectionGroups.InViewOrder(next.Rows,next.Systems,new Dictionary<long,string>(),
            true,r=>r,default).ToDictionary(g=>g.SupplierKey!,g=>g.Items.ToArray());
        Assert.Equal(new[]{2L},groups["A"].Select(r=>r.Id).ToArray());
        Assert.Equal(new[]{1L},groups["B"].Select(r=>r.Id).ToArray());
        Assert.Equal(12m,GroupSums(groups["A"]).MaterialCost);
        Assert.Equal(6m,GroupSums(groups["B"]).MaterialCost); // retained component subtotal + zero fact
        Assert.Equal(18m,next.Amounts.MaterialCost);
        Assert.Equal(NativeSummaryComponents.Empty,a.NativeComponents);
    }

    [Fact]
    public void FullAndSelectedNativeComponentEvidenceSharesActualOrderedResultAndStrictEmptyReadback()
    {
        var app=AppResourceSource.AppDirectory();
        var db=Path.Combine(app,"..","GmcSmeta.Core","Db");
        var full=File.ReadAllText(Path.Combine(db,"SqlServerCostSummary.Read.cs"));
        var selected=File.ReadAllText(Path.Combine(db,"SqlServerCostSummary.Delta.cs"));
        Assert.Contains("NativeSummaryComponentsSelectSql + SummaryComponentsOrderSql",full);
        Assert.Contains("pr.cost_price, pr.id, pr.supplier_id ",full);
        Assert.Contains("ORDER BY p.[order], p.id",full);
        Assert.Contains("components.ObserveNative(r,parent)",full);
        Assert.Contains("CaptureNativeComponents(components?.NativeFor(row.Id,token))",full);
        Assert.Contains("(procurementsByRow is null ? SummaryComponentsSelectSql : NativeSummaryComponentsSelectSql)",selected);
        Assert.Contains("componentCosts.ObserveNative(reader,parentId)",selected);
        Assert.Contains("CaptureNativeComponents(componentCosts.NativeFor(id,token))",selected);
        Assert.Contains("if(priorComponents!=currentComponents || priorComponents is { Complete:false }) return false",selected);
        var strict=File.ReadAllText(Path.Combine(db,"SqlPlainPositionRead.cs"));
        Assert.Contains("ownedRoots != OwnedRootProjection.Strict",strict);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.parent_id=p.id OR ch.stage_src=p.id)",strict);
        var literal=File.ReadAllText(Path.Combine(db,"..","Domain","EstimateReader.Sparse.cs"));
        Assert.Contains("summary=financial.CaptureNativeComponents(NativeSummaryComponents.Empty)",literal);
        var series=File.ReadAllText(Path.Combine(db,"SqlFinancialGraphCommand.FinancialRootSeries.Readback.cs"));
        Assert.Contains("RequireCurrentFinancialRootRanges(conn,tx,displayed,currentOperands,roots,token)",series);
        var cost=File.ReadAllText(Path.Combine(app,"EstimateView.AddressedPurchaseCostReadback.cs"));
        Assert.Contains("confirmedEmptyComponents:financialPlanSeries",cost);
    }

}
