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
}
