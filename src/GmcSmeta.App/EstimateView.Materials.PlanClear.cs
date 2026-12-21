using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Same native operands and graph are read together in the shown Materials
    // snapshot. Explicit rows in the estimate order do not depend on a supplier group.
    private (ScopedFinancialBasis Financial, ScopedMaterialsMarkupBasis Markup,
        SqlFinancialGraphCommand.SummaryPlanClearTarget[] Targets)? CaptureMaterialsPlanClear(long[] ids, MaterialsRow[] rows)
    {
        if (ids.Length is < 2 or > SqlPurchasePriceWriteCommand.MaxPositions || rows.Length != ids.Length ||
            _materialsMode != "kp" || _doc is not { Kind: "kp", IsStage: false, StageRest: false } ||
            _estimate is not { Locked: false, MoneyFromStages: false } estimate || !ScopedEstimateReady(estimate) ||
            _visibleEstimateMode != "materials" || !MaterialsPanel.IsVisible ||
            _materialsLoading || _materialsBusy || _materialsSearchDirty || _materialsFilterDeferred ||
            _materialsProjection.IsPending || _materialsSearchProjection.IsPending || _materialsViewProjection.IsPending ||
            _materialsRevision != _serverRevision || _materialsData is not { Locked: false } data ||
            !MaterialsRowsPublished(data) || _scopedMaterialsCursor is not { } cursor ||
            !cursor.IsCompletedContinuationOf(_scopedCursor) || _materialsFeedObserved?.IsCompletedContinuationOf(cursor) != true ||
            _scopedMaterialsFinancial is not { } financial || !FinancialBasisCurrent(financial, cursor) ||
            financial.Original.Identity is not { Kind: "kp", Locked: false, StageOf: null, AgreementId: null, BaseContractId: null } ||
            _scopedMaterialsMarkup is not { } markup || !ReferenceEquals(markup.Cursor, cursor))
            return null;

        var remaining = ids.ToHashSet();
        var targets = new SqlFinancialGraphCommand.SummaryPlanClearTarget[rows.Length];
        var hasProcurement = false;
        var hasPrice = false;
        for (var i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            if (row is not { IsGroup: false, IsSub: false, IsSystemHeader: false, IsWork: false, HasChildren: false,
                    Source: { ParentId: null, IsAreaSummary: false, Work: false, Fact: null } source } ||
                row.PositionId != source.Id || !remaining.Remove(source.Id) ||
                !_materialsById.TryGetValue(source.Id, out var shown) || !ReferenceEquals(shown, source) ||
                row.HasFact || row.Plan != source.Plan || row.UnitCost != source.Plan ||
                !string.Equals(row.Supplier, source.Supplier, StringComparison.Ordinal) ||
                !string.Equals(row.CostRaw, MaterialsPlanInput(source), StringComparison.Ordinal) ||
                !markup.Originals.TryGetValue(source.Id, out var original) || original.Fact.Value is not null ||
                !MatchesScopedMaterialsMarkup(source.Id, markup)) return null;

            var target = new SqlFinancialGraphCommand.SummarySaleTarget(source.Id, source.SystemId, row.Name, row.Unit);
            if (!SqlFinancialGraphCommand.TryGetSummaryMaterialClearEvidence(financial.Original, target,
                    "purchase_price", out var price, out var formula) || !original.Plan.Price.Equals(price))
                return null;
            targets[i] = new(target, source.NativeProcurementId);
            hasProcurement |= source.NativeProcurementId is > 0;
            hasPrice |= price.Value is not null || formula.Value is not null;
        }
        // Keep the existing route for selections without any purchase records.
        return remaining.Count == 0 && hasProcurement && hasPrice ? (financial, markup, targets) : null;
    }
}
