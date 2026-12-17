using System.Globalization;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerExcelExistingUpdate
{
    private readonly record struct NativeMatchedQuantity(long SystemId, long QuantityBits, string ExtraJson);

    // V1 already persists a decimal, and legacy Undo casts it back to SQL FLOAT.
    // Prefer a bit-exact decimal carrier only when both the selected original
    // and the freshly fenced storage prove the same physical non-NULL input.
    // Leave older/ambiguous/unsupported originals on the existing path.
    internal static ExcelExistingQuantityUndoRow[] PreserveOrdinaryNativeQuantities(
        ExcelExistingQuantityUndoRow[] edits, UndoSnapshot? original, UndoSnapshot? current,
        long contractId, long objectId, CancellationToken token)
    {
        if (edits.Length == 0 || !IsOrdinaryNativeOwner(original, contractId, objectId) ||
            !IsOrdinaryNativeOwner(current, contractId, objectId))
            return edits;

        var ids = edits.Select(edit => edit.Id).ToHashSet();
        if (ids.Count != edits.Length || ReadNativeQuantities(original!, ids, token) is not { } originals)
            return edits;

        var exact = new List<(int Index, NativeMatchedQuantity Original, decimal Encoded)>();
        for (var i = 0; i < edits.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var edit = edits[i];
            if (edit.ParentId is null && originals.TryGetValue(edit.Id, out var raw) &&
                raw.SystemId == edit.SystemId && raw.ExtraJson == edit.ExtraJson &&
                TryEncodeV1Quantity(raw.QuantityBits, edit.BeforeQuantity, out var encoded))
                exact.Add((i, raw, encoded));
        }

        if (exact.Count == 0 ||
            ReadNativeQuantities(current!, exact.Select(entry => edits[entry.Index].Id).ToHashSet(), token)
                is not { } actual)
            return edits;

        // A rounding-equivalent peer write is not evidence that the v1
        // carrier represents the quantity from the accepted preview.
        foreach (var item in exact)
        {
            token.ThrowIfCancellationRequested();
            if (!actual.TryGetValue(edits[item.Index].Id, out var observed) || observed != item.Original)
                return edits;
        }

        var pinned = (ExcelExistingQuantityUndoRow[])edits.Clone();
        foreach (var item in exact)
            pinned[item.Index] = pinned[item.Index] with { BeforeQuantity = item.Encoded };
        return pinned;
    }

    private static bool IsOrdinaryNativeOwner(UndoSnapshot? snapshot, long contractId, long objectId)
    {
        if (snapshot is not { IsSqlReadback: true } || snapshot.ContractId != contractId ||
            snapshot.Rows("contract") is not [{ } owner])
            return false;
        return ExactSqlId(owner.GetValueOrDefault("id")) == contractId &&
            ExactSqlId(owner.GetValueOrDefault("object_id")) == objectId &&
            owner.GetValueOrDefault("kind") is "kp";
    }

    private static Dictionary<long, NativeMatchedQuantity>? ReadNativeQuantities(
        UndoSnapshot snapshot, HashSet<long> ids, CancellationToken token)
    {
        var result = new Dictionary<long, NativeMatchedQuantity>(ids.Count);
        var seen = new HashSet<long>();
        foreach (var row in snapshot.Rows("positions"))
        {
            token.ThrowIfCancellationRequested();
            if (ExactSqlId(row.GetValueOrDefault("id")) is not long id || !ids.Contains(id)) continue;
            if (!seen.Add(id)) return null;
            if (ExactSqlId(row.GetValueOrDefault("system_id")) is long system &&
                row.TryGetValue("parent_id", out var parent) && parent is null &&
                row.GetValueOrDefault("qty") is double quantity && double.IsFinite(quantity) &&
                row.GetValueOrDefault("extra_json") is string extra)
                result.Add(id, new(system, BitConverter.DoubleToInt64Bits(quantity), extra));
        }
        return result;
    }

    private static long? ExactSqlId(object? value) =>
        value is long or int or short or byte ? SqlInteger.RequireInt64(value) : null;

    private static bool TryEncodeV1Quantity(long bits, decimal displayed, out decimal encoded)
    {
        encoded = displayed;
        var native = BitConverter.Int64BitsToDouble(bits);
        // Preserve the historic path for zero, including native negative zero:
        // the v1 decimal JSON carrier is not a storage proof for signed zero.
        if (native <= 0 || BitConverter.DoubleToInt64Bits((double)displayed) == bits)
            return false;
        try
        {
            if (Convert.ToDecimal(native) != displayed) return false;
        }
        catch (OverflowException) { return false; }
        return decimal.TryParse(native.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float,
                   CultureInfo.InvariantCulture, out encoded) &&
            BitConverter.DoubleToInt64Bits((double)encoded) == bits;
    }
}
