using System.Globalization;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record ScopedMaterialsInvoiceFactBasis(SqlWriteFeedCursor Cursor,
        IReadOnlyDictionary<long, SqlProcurementFieldOriginal> Originals)
    {
        internal IReadOnlyDictionary<long, SqlScopedNumericCell>? MarkupSales { get; init; }
        internal IReadOnlyDictionary<long, SqlScopedNumericCell>? MarkupPlans { get; init; }
        // The supplier/fact projection also admits linked stages. Only these IDs
        // passed the stricter ordinary, unlinked price-owner predicate.
        internal IReadOnlySet<long>? DirectRoots { get; init; }
    }

    private long[]? ScopedMaterialFactMarkupTarget(MaterialsRow row, SqlWriteFeedCursor cursor)
    {
        if (row.IsGroup || row.IsSub) return null;
        if (ScopedMaterialsInvoiceFactTarget(row, cursor) is not { } target ||
            row.Source is not { Fact: decimal fact } displayed || fact == 0m ||
            _scopedMaterialsInvoiceFact?.MarkupSales is not { } sales ||
            !sales.TryGetValue(row.PositionId, out var sale)) return null;
        return MatchesDisplayedMaterialsMarkupSale(row, displayed, sale) ? target : null;
    }
    private long[]? ScopedMaterialPlanMarkupTarget(MaterialsRow row)
    {
        if (row.IsGroup || row.IsSub || row.Source is not { Fact: null, NativeProcurementId: null, Plan: decimal plan } ||
            plan == 0m || row.HasFact || row.UnitCost != plan) return null;
        // The ordinary native sale original already excludes any procurement
        // row; a displayed NULL alone would not prove physical absence.
        return ScopedMaterialsTargets(row, "price") is { Length: 1 } target &&
            ScopedMaterialsTargets(row, "purchase_price") is { Length: 1 } ? target : null;
    }

    private (SqlScopedNumericCell Sale, SqlScopedNumericCell Plan, SqlProcurementFieldOriginal Fact)?
        ScopedMaterialNullFactPlanMarkup(MaterialsRow row, SqlWriteFeedCursor cursor)
    {
        if (row.IsGroup || row.IsSub || row.HasFact || row.Source is not { Fact: null, Plan: decimal plan } displayed ||
            plan == 0m || row.Plan != plan || row.UnitCost != plan || ScopedMaterialsInvoiceFactTarget(row, cursor) is not { Length: 1 } ||
            _scopedMaterialsInvoiceFact is not { } basis || !basis.Originals.TryGetValue(row.PositionId, out var original) ||
            original.Value.Value is not null ||
            basis.MarkupPlans is not { } plans || !plans.TryGetValue(row.PositionId, out var nativePlan) ||
            nativePlan.Value.Value is not double raw || !double.IsFinite(raw) || Money.FromDouble(raw) != plan ||
            basis.MarkupSales is not { } sales || !sales.TryGetValue(row.PositionId, out var sale)) return null;
        return MatchesDisplayedMaterialsMarkupSale(row, displayed, sale) ? (sale, nativePlan, original) : null;
    }

    private (SqlScopedNumericCell Cell, SqlProcurementFieldOriginal Fact)? ScopedExistingMaterialsPrice(
        MaterialsRow row, string field, SqlWriteFeedCursor cursor)
    {
        if (row.IsSub || row.IsGroup || row.Source is not { } source ||
            _scopedMaterialsInvoiceFact?.DirectRoots?.Contains(row.PositionId) != true ||
            ScopedMaterialsInvoiceFactTarget(row, cursor) is not { Length: 1 } ||
            _scopedMaterialsInvoiceFact is not { } basis || !basis.Originals.TryGetValue(row.PositionId, out var fact) ||
            fact.DocumentLocked || fact.ProtocolEpoch != cursor.ProtocolEpoch || fact.ContractId != _contractId)
            return null;
        if (field == "price" && basis.MarkupSales?.TryGetValue(row.PositionId, out var sale) == true &&
            MatchesDisplayedMaterialsMarkupSale(row, source, sale)) return (sale, fact);
        // Here "Закуп за ед." displays the effective cost. Do not edit a hidden plan
        // behind an actual invoice value, even when that value is a real zero.
        if (field != "purchase_price" || row.HasFact || fact.Value.Value is not null ||
            basis.MarkupPlans is not { } plans || !plans.TryGetValue(row.PositionId, out var plan) ||
            row.Plan != source.Plan || row.UnitCost != source.Plan ||
            !string.Equals(row.CostRaw, MaterialsPlanInput(source), StringComparison.Ordinal)) return null;
        return (plan.Value.Value switch
        {
            null => source.Plan is null,
            double raw when double.IsFinite(raw) => Money.FromDouble(raw) == source.Plan,
            _ => false
        }) ? (plan, fact) : null;
    }

    private static bool MatchesDisplayedMaterialsMarkupSale(MaterialsRow row, CostMaterialsPosition displayed,
        SqlScopedNumericCell sale) =>
        (sale.Value.Value switch
            {
                null => displayed.Price == 0m,
                double price when double.IsFinite(price) => Money.FromDouble(price) == displayed.Price,
                _ => false
            }) && row.Price == displayed.Price &&
            string.Equals(row.PriceRaw, MaterialsSaleInput(displayed), StringComparison.Ordinal) &&
            string.Equals(row.PriceText, MatMoney(displayed.Price), StringComparison.Ordinal);

    private ScopedMaterialsInvoiceFactBasis? _scopedMaterialsInvoiceFact;

    private long[]? ScopedMaterialsInvoiceFactTarget(MaterialsRow row, SqlWriteFeedCursor cursor)
    {
        if (_scopedMaterialsInvoiceFact is not { } basis ||
            !ReferenceEquals(basis.Cursor, cursor)) return null;
        if (row.IsGroup)
        {
            // The aggregate has a blank fact editor even for a mixed group.
            // Admit the complete displayed group, not just its visible members.
            if (_materialsMode != "same" || row.FactRaw.Length != 0 || row.FactText.Length != 0 ||
                row.MemberIds.Length is < 2 or > SqlPurchasePriceWriteCommand.MaxPositions) return null;
            var ids = row.MemberIds.Order().ToArray();
            var key = MaterialsMerge.IdentityKey(row.Name, row.Unit);
            return _materialsTop.Where(source => MaterialsMerge.IdentityKey(source.Name, source.Unit) == key)
                    .Select(source => source.Id).Order().SequenceEqual(ids) &&
                ids.All(id => MatchesScopedMaterialsInvoiceFact(basis, id)) ? ids : null;
        }
        if (!MatchesScopedMaterialsInvoiceFact(basis, row.PositionId) ||
            !_materialsById.TryGetValue(row.PositionId, out var source) || !Equals(row.Source, source))
            return null;
        return row.HasFact == source.Fact.HasValue &&
            string.Equals(row.FactRaw, source.Fact is decimal fact ? NumberText.QtyText(fact) : "", StringComparison.Ordinal) &&
            string.Equals(row.FactText, source.Fact is decimal displayed ? MatMoney(displayed) : "", StringComparison.Ordinal)
            ? [row.PositionId] : null;
    }

    private bool MatchesScopedMaterialsInvoiceFact(ScopedMaterialsInvoiceFactBasis basis, long positionId)
    {
        if (!_materialsById.TryGetValue(positionId, out var source) ||
            source.Work || source.IsAreaSummary ||
            source.ParentId is long parent &&
                (!_materialsById.TryGetValue(parent, out var root) || root.ParentId is not null ||
                 root.SystemId != source.SystemId || root.Work) ||
            !basis.Originals.TryGetValue(positionId, out var original)) return false;

        // Only display admission uses the rounded projection. The adapter
        // receives the captured native FLOAT/NULL original, never the text.
        var matchesFact = original.Value.Value switch
        {
            null => source.Fact is null,
            double native when double.IsFinite(native) => Money.FromDouble(native) == source.Fact,
            _ => false
        };
        return original.ProcurementId == source.NativeProcurementId &&
            original.NativeParentId == source.ParentId &&
            original.Identity.SystemId == source.SystemId &&
            string.Equals(original.Identity.Name.Value as string ?? "", source.Name, StringComparison.Ordinal) &&
            string.Equals(original.Identity.Unit.Value as string ?? "", source.Unit, StringComparison.Ordinal) &&
            matchesFact;
    }

    private SqlWritePreparedCommand PrepareScopedMaterialsInvoiceFact(string nonce, long[] ids, string input)
    {
        if (ids.Length > 1 && input.Length == 0 && _scopedMaterialsInvoiceFact is { } selected &&
            ReferenceEquals(selected.Cursor, _scopedMaterialsCursor))
        {
            var clear = SqlProcurementFieldCommand.ClearOwnedSelectedMaterialFacts(nonce,
                ids.Select(id => selected.Originals[id]).ToArray(), Guid.NewGuid(), _scopedSession);
            return SqlWriteExecutor.Prepare(clear.Intent, clear);
        }
        if (ids.Length != 1 || _scopedMaterialsInvoiceFact is not { } basis ||
            !ReferenceEquals(basis.Cursor, _scopedMaterialsCursor) || !basis.Originals.TryGetValue(ids[0], out var original))
            throw new SqlWriteDependencyException("Недоступен исходный факт по счёту.");
        // Preserve the Materials parser, then pass the normalized input to
        // the existing procurement scalar policy. Blank clears; zero writes 0.
        var command = SqlProcurementFieldCommand.CreateOwnedMaterialInvoiceFact(nonce, original,
            Guid.NewGuid(), _scopedSession, NormalizeMaterialsInvoiceFact(input));
        return SqlWriteExecutor.Prepare(command.Intent, command);
    }

    private SqlWritePreparedCommand PrepareScopedMaterialsInvoiceFactGroup(string nonce, long[] ids, string input,
        MaterialsRow group)
    {
        if (_scopedMaterialsInvoiceFact is not { } basis ||
            ScopedMaterialsInvoiceFactTarget(group, basis.Cursor) is not { } exact || !exact.SequenceEqual(ids) ||
            !ReferenceEquals(basis.Cursor, _scopedMaterialsCursor))
            throw new SqlWriteDependencyException("Изменился исходный состав группы факта по счёту.");
        var command = SqlProcurementFieldCommand.CreateOwnedMaterialInvoiceFactGroup(nonce,
            ids.Select(id => basis.Originals[id]).ToArray(), Guid.NewGuid(), _scopedSession,
            NormalizeMaterialsInvoiceFact(input), (group.Name, group.Unit), Guid.NewGuid());
        return SqlWriteExecutor.Prepare(command.Intent, command);
    }

    private static string NormalizeMaterialsInvoiceFact(string input) => input.Length == 0 ? "" :
        (NumberText.Parse(input) ?? throw new ArgumentException("Недопустимый факт по счёту."))
            .ToString(CultureInfo.InvariantCulture);
}
