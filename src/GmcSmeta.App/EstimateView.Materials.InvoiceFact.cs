using System.Globalization;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record ScopedMaterialsInvoiceFactBasis(SqlWriteFeedCursor Cursor,
        IReadOnlyDictionary<long, SqlProcurementFieldOriginal> Originals)
    {
        internal IReadOnlyDictionary<long, SqlScopedNumericCell>? MarkupSales { get; init; }
    }

    private long[]? ScopedMaterialFactMarkupTarget(MaterialsRow row, SqlWriteFeedCursor cursor)
    {
        if (ScopedMaterialsInvoiceFactTarget(row, cursor) is not { } target ||
            row.Source is not { Fact: decimal fact } displayed || fact == 0m ||
            _scopedMaterialsInvoiceFact?.MarkupSales is not { } sales ||
            !sales.TryGetValue(row.PositionId, out var sale)) return null;
        return (sale.Value.Value switch
            {
                null => displayed.Price == 0m,
                double raw when double.IsFinite(raw) => Money.FromDouble(raw) == displayed.Price,
                _ => false
            }) && row.Price == displayed.Price &&
            string.Equals(row.PriceRaw, MaterialsSaleInput(displayed), StringComparison.Ordinal) &&
            string.Equals(row.PriceText, MatMoney(displayed.Price), StringComparison.Ordinal) ? target : null;
    }
    private ScopedMaterialsInvoiceFactBasis? _scopedMaterialsInvoiceFact;

    private long[]? ScopedMaterialsInvoiceFactTarget(MaterialsRow row, SqlWriteFeedCursor cursor)
    {
        if (row.IsGroup || row.IsSub || _scopedMaterialsInvoiceFact is not { } basis ||
            !ReferenceEquals(basis.Cursor, cursor) ||
            !_materialsById.TryGetValue(row.PositionId, out var source) || !Equals(row.Source, source) ||
            source.ParentId is not null || source.Work || source.IsAreaSummary ||
            !basis.Originals.TryGetValue(row.PositionId, out var original))
            return null;

        // Only display admission uses the rounded projection. The adapter
        // receives the captured native FLOAT/NULL original, never the text.
        var matchesFact = original.Value.Value switch
        {
            null => source.Fact is null,
            double native when double.IsFinite(native) => Money.FromDouble(native) == source.Fact,
            _ => false
        };
        return original.ProcurementId == source.NativeProcurementId &&
            original.Identity.SystemId == source.SystemId &&
            string.Equals(original.Identity.Name.Value as string ?? "", source.Name, StringComparison.Ordinal) &&
            string.Equals(original.Identity.Unit.Value as string ?? "", source.Unit, StringComparison.Ordinal) &&
            matchesFact && row.HasFact == source.Fact.HasValue &&
            string.Equals(row.FactRaw, source.Fact is decimal fact ? NumberText.QtyText(fact) : "", StringComparison.Ordinal) &&
            string.Equals(row.FactText, source.Fact is decimal displayed ? MatMoney(displayed) : "", StringComparison.Ordinal)
            ? [row.PositionId] : null;
    }

    private SqlWritePreparedCommand PrepareScopedMaterialsInvoiceFact(string nonce, long[] ids, string input)
    {
        if (ids.Length != 1 || _scopedMaterialsInvoiceFact is not { } basis ||
            !ReferenceEquals(basis.Cursor, _scopedMaterialsCursor) || !basis.Originals.TryGetValue(ids[0], out var original))
            throw new SqlWriteDependencyException("Недоступен исходный факт по счёту.");
        // Preserve the Materials parser, then pass the normalized input to
        // the existing procurement scalar policy. Blank clears; zero writes 0.
        var normalized = input.Length == 0 ? "" : (NumberText.Parse(input) ??
            throw new ArgumentException("Недопустимый факт по счёту.")).ToString(CultureInfo.InvariantCulture);
        var command = SqlProcurementFieldCommand.CreateOwnedMaterialInvoiceFact(nonce, original,
            Guid.NewGuid(), _scopedSession, normalized);
        return SqlWriteExecutor.Prepare(command.Intent, command);
    }
}
