using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialsOrdinarySaleTransportTests
{
    private static readonly SqlServerCostSummary.MaterialsPositionOrdinals Shape =
        new(0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13);

    private static CostMaterialsPosition Read(long id, object qty, object price, object? parent = null)
    {
        using var table = new DataTable();
        for (var i = 0; i < 14; i++) table.Columns.Add($"f{i}", typeof(object));
        table.Rows.Add(id, 17L, parent ?? DBNull.Value, "Позиция", "шт", qty, price, DBNull.Value,
            DBNull.Value, "", "", "", "", DBNull.Value);
        using var reader = table.CreateDataReader();
        Assert.True(reader.Read());
        return SqlServerCostSummary.ReadMaterialsPosition(reader, Shape, false);
    }

    private static SqlWriteFeedCursor Cursor() => new(Guid.NewGuid(), 61, 2, 10);
    private static CostMaterialsData Image(params CostMaterialsPosition[] rows) =>
        new([(17L, "Раздел", false, null)], Array.AsReadOnly(rows), 0, null, false);

    [Fact]
    public void SameDisplayedDecimalsKeepDistinctSqlPairsAndCannotReuseProofOnCopiesOrPending()
    {
        const double lower = 2.67499951, higher = 2.67500049;
        var a = Read(1, 1d, lower);
        var b = Read(1, 1d, higher);
        var original = Image(a);
        var next = Image(b);
        var cursor = Cursor();
        OrdinarySaleEvidence? Match(long system, long id, object? q, object? p) =>
            OrdinarySaleEvidence.Capture(27, system, id, false, q, p);
        var first = original.CaptureOrdinarySales(27, cursor, Match)!;
        var refreshed = next.CaptureOrdinarySales(27, cursor, Match)!;
        Assert.Equal(a.Price, b.Price);
        Assert.Equal(lower, a.NativeSaleInputs!.Value.Price);
        Assert.Equal(higher, b.NativeSaleInputs!.Value.Price);
        Assert.Equal(a, b);
        Assert.Equal(a, Read(1, 1m, a.Price));
        // Display/workbook equality remains unchanged, but reusing its list
        // after new native evidence would retain the wrong raw FLOAT pair.
        Assert.Null(MaterialsProjection.TryReuseEqualReadback(original, next));
        var same = Image(Read(1,1d,lower));
        var reused = MaterialsProjection.TryReuseEqualReadback(original, same);
        Assert.NotNull(reused);
        Assert.Null(first.For(reused, cursor, a));
        Assert.Null(refreshed.For(reused, cursor, a));
        Assert.Equal(2.67m, first.For(original, cursor, a)!.Amount);
        Assert.Equal(2.68m, refreshed.For(next, cursor, b)!.Amount);
        Assert.Null(first.For(original, cursor, a, pending: true));
        Assert.Null(first.For(next, cursor, b));
        Assert.Null(first.For(original with { }, cursor, a));
        Assert.Null(first.For(original, new SqlWriteFeedCursor(cursor.ProtocolEpoch, 61, 2, 10), a));
        var pending = a with { Price = a.Price };
        Assert.Null(pending.NativeSaleInputs);
        Assert.Null(first.For(original, cursor, pending));
        // No tab may switch to the new cents unilaterally.
        Assert.Equal(2.68m, MaterialsProjection.Position(a).Amount);
        Assert.Equal(2.68m, MaterialsProjection.Position(b).Amount);
    }

    [Fact]
    public void ReadbackReuseRequiresBitIdentityAndNativePresenceEvenAtTheSameDisplayedValue()
    {
        var original = Image(Read(1,1.00000001d,2.675d));
        var changedQuantity = Image(Read(1,1.00000002d,2.675d));
        Assert.Equal(original.Positions[0], changedQuantity.Positions[0]);
        Assert.Null(MaterialsProjection.TryReuseEqualReadback(original, changedQuantity));
        var positive = Image(Read(1,0d,2.675d));
        var negative = Image(Read(1,BitConverter.Int64BitsToDouble(long.MinValue),2.675d));
        Assert.Equal(positive.Positions[0], negative.Positions[0]);
        Assert.Null(MaterialsProjection.TryReuseEqualReadback(positive, negative));
        var copy = Image(original.Positions[0] with {});
        Assert.Equal(copy.Positions[0], original.Positions[0]);
        Assert.Null(MaterialsProjection.TryReuseEqualReadback(copy, original));
        Assert.Null(MaterialsProjection.TryReuseEqualReadback(original, copy));
        Assert.NotNull(MaterialsProjection.TryReuseEqualReadback(copy, copy));
    }

    [Fact]
    public void PartialOrLockedAndMissingWrongOrAmbiguousOperandsNeverGainEvidence()
    {
        var row = Read(8, 1d, 2.675);
        var notNative = Read(9, 1m, 2.675m);
        var missing = Read(10, DBNull.Value, 2.675);
        var child = Read(11, 1d, 2.675, 8L);
        Assert.Null(notNative.NativeSaleInputs);
        Assert.Null(missing.NativeSaleInputs);
        Assert.Null(child.NativeSaleInputs);
        var cursor = Cursor();
        var image = Image(row, notNative, missing, child);
        var calls = 0;
        OrdinarySaleEvidence? Exact(long s, long id, object? q, object? p)
        { calls++; return OrdinarySaleEvidence.Capture(27, s, id, false, q, p); }
        var result = image.CaptureOrdinarySales(27, cursor, Exact)!;
        Assert.Equal(1, calls);
        Assert.NotNull(result.For(image, cursor, row));
        Assert.Null(result.For(image, cursor, child));
        Assert.Null((image with { Locked = true }).CaptureOrdinarySales(27, cursor, Exact));
        Assert.Null(image.CaptureOrdinarySales(27, new(cursor.ProtocolEpoch, 61, 2, 10, 62, 62, Guid.NewGuid()), Exact));
        Assert.Null(image.CaptureOrdinarySales(27, cursor, (_, _, _, _) => null)!.For(image, cursor, row));
        Assert.Null(image.CaptureOrdinarySales(27, cursor, (s,id,q,p) =>
            OrdinarySaleEvidence.Capture(27, s, id, false, q, 2.67500001d))!.For(image, cursor, row));
        var duplicate = Image(row, Read(8, 1d, 2.675));
        Assert.Null(duplicate.CaptureOrdinarySales(27, cursor, Exact)!.For(duplicate, cursor, row));
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => image.CaptureOrdinarySales(27, cursor, Exact, cancel.Token));
    }

    private static CostMaterialsPosition NativeMaterial(long id,long? parent,double qty=2d,double price=10d,
        double? plan=5d,double? fact=6d,long supplier=31)
    {
        object?[] values=[id,17L,parent,"Позиция","шт",qty,price,plan,fact,"Поставщик","","","",id+100,supplier];
        using var table=new DataTable();for(var i=0;i<values.Length;i++) table.Columns.Add("f"+i,typeof(object));
        table.Rows.Add(values.Select(v=>v??DBNull.Value).ToArray());
        using var reader=table.CreateDataReader();Assert.True(reader.Read());
        var shape=new SqlServerCostSummary.MaterialsPositionOrdinals(0,1,2,3,4,5,6,7,8,9,10,11,12,13,14);
        return SqlServerCostSummary.ReadMaterialsPosition(reader,shape,true);
    }

    [Theory]
    [InlineData("plan",false)] [InlineData("plan",true)]
    [InlineData("fact",false)] [InlineData("fact",true)]
    [InlineData("supplier",false)] [InlineData("supplier",true)]
    [InlineData("qty",true)] [InlineData("price",true)]
    public void ActualEqualDisplayReadbackReplacesRawRootOrComponentSourceWithoutRecalculatingMoney(string field,bool child)
    {
        long? parent=child?2L:null;
        var before=NativeMaterial(1,parent);
        var fresh=NativeMaterial(1,parent,field=="qty"?Math.BitIncrement(2d):2d,field=="price"?Math.BitIncrement(10d):10d,
            field=="plan"?Math.BitIncrement(5d):5d,field=="fact"?Math.BitIncrement(6d):6d,field=="supplier"?32L:31L);
        Assert.Equal(before,fresh); Assert.False(before.SameNativeInputs(fresh));
        if(child) Assert.Null(fresh.NativeSaleInputs); // no new ordinary money admission
        Assert.NotNull(fresh.NativeCostValues); Assert.Null((fresh with {}).NativeCostValues);
        var untouched=NativeMaterial(2,null);
        var data=Image(before,untouched);
        var next=MaterialsProjection.PreviewRows(data,new HashSet<long>{1},_=>fresh);
        Assert.Same(fresh,next.Positions[0]); Assert.Same(untouched,next.Positions[1]);
        Assert.Null(MaterialsProjection.TryReuseEqualReadback(data,next));
        var patch=Assert.IsType<MaterialsKpPatchPlan>(MaterialsKpPatchPlan.TryCreate(data,next,orderedMode:"kp"));
        Assert.Same(fresh,Assert.Single(patch.Changed).Value); Assert.Empty(patch.FinancialChanges);
        var lookup=MaterialsProjection.BuildLookup(data.Positions);
        Assert.True(MaterialsProjection.TryRefreshLookup(data.Positions,next.Positions,lookup.Top,lookup.ById,topIndices:lookup.TopIndices));
        Assert.Same(fresh,lookup.ById[1]); Assert.Same(untouched,lookup.ById[2]);
        var counts=MaterialsTileTotals.CountSnapshot(data.Positions);
        Assert.Equal(counts.Total,MaterialsTileTotals.TryApplyExactTotalDelta(counts,patch)!.Total);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void ConfirmedProcurementReadbackRebindsOnlyActualNativeFactOrSupplier(bool component)
    {
        long? parent=component?2L:null;
        var row=NativeMaterial(1,parent);var sale=row.NativeReadValues!.Value;
        using var table=new DataTable();
        object[] values=[Guid.NewGuid(),17L,14L,"Позиция","шт",DBNull.Value,"","КП","Раздел","kp"];
        foreach(var value in values)table.Columns.Add("c"+table.Columns.Count,value is DBNull?typeof(long):value.GetType());
        table.Rows.Add(values);using var reader=table.CreateDataReader();Assert.True(reader.Read());
        var identity=new SqlNoteWriteBaseline(reader,27,1,schema32Fixture:true);
        var fact=new SqlProcurementFieldOriginal(identity,101,SqlProcurementField.FactCost,SqlWriteValue.From(6d),null,nativeParentId:parent);
        var current=fact.WithConfirmed(SqlWriteValue.From(Math.BitIncrement(6d)),null);
        var updated=Assert.IsType<CostMaterialsPosition>(row.ConfirmProcurementReadback(fact,current,sale,SqlWriteValue.From(5d)));
        Assert.Equal(row,updated);Assert.False(row.SameNativeInputs(updated));
        Assert.Equal(sale,updated.NativeReadValues!.Value);
        Assert.Equal(NativeMaterial(1,parent,fact:Math.BitIncrement(6d)).NativeCostValues,updated.NativeCostValues);
        Assert.Null(row.ConfirmProcurementReadback(fact,current,sale,SqlWriteValue.From(Math.BitIncrement(5d))));
        Assert.Null(row.ConfirmProcurementReadback(current,fact,sale,SqlWriteValue.From(5d)));
        Assert.Null((row with {}).ConfirmProcurementReadback(fact,current,sale,SqlWriteValue.From(5d)));
        var supplier=new SqlProcurementFieldOriginal(identity,101,SqlProcurementField.Supplier,SqlWriteValue.From(31L),
            SqlWriteValue.From(""),"Поставщик",nativeParentId:parent,materialSupplier:true);
        var assigned=supplier.WithConfirmed(SqlWriteValue.From(32L),SqlWriteValue.From(""),"Поставщик");
        var next=Assert.IsType<CostMaterialsPosition>(updated.ConfirmProcurementReadback(supplier,assigned,sale,SqlWriteValue.From(5d)));
        Assert.Equal(updated,next);Assert.False(updated.SameNativeInputs(next));
        Assert.Equal(32L,next.NativeCostValues!.Value.SupplierId);
        Assert.Equal(updated.NativeCostValues!.Value.Fact,next.NativeCostValues!.Value.Fact);
        if(component)Assert.Null(next.NativeSaleValues);
    }

    [Fact]
    public void ActualComponentFactZeroAndClearKeepPhysicalParentAndUseExistingTileDelta()
    {
        var root=NativeMaterial(1,null); var child=NativeMaterial(2,1L,fact:0d);
        var cleared=NativeMaterial(2,1L,fact:null);
        var data=Image(root,child);
        Assert.Equal(0m,child.UnitCost); Assert.Equal(5m,cleared.UnitCost);
        Assert.Equal(child.NativeProcurementId,cleared.NativeProcurementId);
        var next=MaterialsProjection.PreviewRows(data,new HashSet<long>{2},_=>cleared);
        var patch=Assert.IsType<MaterialsKpPatchPlan>(MaterialsKpPatchPlan.TryCreate(data,next));
        Assert.Same(root,next.Positions[0]); Assert.Equal(17L,Assert.Single(patch.FinancialSystems));
        var before=MaterialsTileTotals.CountSnapshot(data.Positions);
        var after=MaterialsTileTotals.TryApplyExactTotalDelta(before,patch)!;
        Assert.Equal(before.Total.Cost+10m,after.Total.Cost); Assert.Equal(MaterialsTileTotals.Count(next.Positions),after.Total);
        Assert.Null(MaterialsKpPatchPlan.TryCreate(data,data with {Positions=[root,cleared with {ParentId=9L}]}));
    }

}
