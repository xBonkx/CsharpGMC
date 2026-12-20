using GmcSmeta.Core;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    public sealed partial class MaterialsRow
    {
        private PendingCellDisplay? _salePreview;
        private bool _previewCost;
        private bool _previewFact;
        public string PendingSaleText => !_previewCost && !_previewFact ? _salePreview?.Text ?? PriceText : PriceText;
        public string PendingCostText => _previewCost ? _salePreview?.Text ?? CostText : CostText;
        public string PendingFactText => _previewFact ? _salePreview?.Text ?? FactText : FactText;
        public bool PendingCostMissing => _previewCost && _salePreview?.Text is { } pending
            ? pending == "—" : CostMissing;
        public string PendingCostTooltip => _previewCost && _salePreview?.Text is not null ? "" : CostTooltip;
        public string PendingSaleStatus => _salePreview?.Status ?? "";
        public string PendingSaleMarker => PendingSaleStatus switch
        {
            "" => "",
            "Исход неизвестен" => "?",
            _ => "…"
        };
        public string PriceTooltip => _previewCost || _previewFact ? "" : PendingSaleStatus;

        internal PendingCellDisplay.Edit BeginSalePreview(string text, bool cost, bool fact)
        {
            _previewCost = cost && !fact;
            _previewFact = fact;
            return (_salePreview ??= new()).Begin(text);
        }

        internal void CompleteSalePreview(PendingCellDisplay.Edit edit, PendingCellOutcome outcome)
        {
            if (_salePreview?.Complete(edit, outcome) == true) NotifySalePreview();
        }

        internal void NotifySalePreview()
        {
            try
            {
                PropertyChanged?.Invoke(this, new(nameof(PendingSaleText)));
                PropertyChanged?.Invoke(this, new(nameof(PendingCostText)));
                PropertyChanged?.Invoke(this, new(nameof(PendingFactText)));
                PropertyChanged?.Invoke(this, new(nameof(PendingCostMissing)));
                PropertyChanged?.Invoke(this, new(nameof(PendingCostTooltip)));
                PropertyChanged?.Invoke(this, new(nameof(PendingSaleStatus)));
                PropertyChanged?.Invoke(this, new(nameof(PendingSaleMarker)));
                PropertyChanged?.Invoke(this, new(nameof(PriceTooltip)));
            }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        }
    }

    private sealed class MaterialsSalePreview(PendingCellDisplay.Edit token, int visit)
    {
        internal PendingCellDisplay.Edit Token { get; } = token;
        internal int Visit { get; } = visit;
        internal long SettledAfter { get; set; } = long.MaxValue;
    }

    private readonly Dictionary<MaterialsRow, MaterialsSalePreview> _materialsSalePreviews = new();
    private long _materialsSalePreviewClock;

    private Action<PendingCellOutcome>? BeginMaterialsSalePreview(ScopedMaterialsEditor editor, string input)
    {
        var row = editor.Row;
        var plannedPurchase = editor.Field == "purchase_price";
        if ((!plannedPurchase && editor.Field is not ("price" or "work_cost" or "work_sell")) ||
            (plannedPurchase && (row.IsWork || row.HasFact ||
                row.Source is not { ParentId: null, Fact: null, IsAreaSummary: false, Work: false })) ||
            SqlServerDatabase.ValidateCellInput(row.IsWork && editor.Field == "price" ? "work_sell" : editor.Field,
                input, out _, out _, out var value) is not null)
            return null;

        var text = plannedPurchase && value is null ? MissingMaterialPurchaseText(row.Price)
            : MatMoney(value ?? 0m);
        return BeginMaterialsPricePreview(editor, text, cost: plannedPurchase || editor.Field == "work_cost");
    }

    private Action<PendingCellOutcome>? BeginMaterialsInvoiceFactPreview(ScopedMaterialsEditor editor, SqlWritePreparedCommand prepared)
    {
        if (editor.Field != "cost_price" ||
            editor.Row.Source is not { ParentId: null, IsAreaSummary: false, Work: false, NativeProcurementId: long procurement } ||
            prepared.Adapter is not SqlProcurementFieldCommand { IsMaterialInvoiceFact: true } ||
            prepared.Intent.Changes.Count != 1 ||
            prepared.Intent.Changes[0].Target != new SqlWriteTarget(SqlWriteEntity.Procurement, procurement, "cost_price"))
            return null;

        // Show only the edited invoice field. Effective cost, sums and margin
        // still belong to the authoritative projection. SQL NULL is not zero.
        var text = prepared.Intent.Changes[0].Desired.Value switch
        {
            null => "",
            double native when native >= 0d && native < (double)decimal.MaxValue => MatMoney(Money.FromDouble(native)),
            _ => null
        };
        return text is null ? null : BeginMaterialsPricePreview(editor, text, fact: true);
    }

    private Action<PendingCellOutcome>? BeginMaterialsPricePreview(ScopedMaterialsEditor editor, string text,
        bool cost = false, bool fact = false)
    {
        var row = editor.Row;
        if (row.IsGroup || row.IsSub || row.IsSystemHeader || editor.Ids.Length != 1 || editor.Ids[0] != row.PositionId ||
            editor.Visit != _materialsFeedVisit || editor.Contract != _contractId ||
            editor.Nonce != _scopedReadNonce || !ReferenceEquals(editor.Snapshot, _materialsData) ||
            _detached || _visibleEstimateMode != "materials" || !MaterialsPanel.IsVisible ||
            !GridSelectionScope.IsCurrentRow(MaterialsGrid, row))
            return null;

        var token = row.BeginSalePreview(text, cost, fact);
        var preview = new MaterialsSalePreview(token, editor.Visit);
        _materialsSalePreviews[row] = preview;
        row.NotifySalePreview();
        // PropertyChanged may retire this grid or start a newer token.
        if (!_materialsSalePreviews.TryGetValue(row, out var shown) || !ReferenceEquals(shown, preview))
            return null;
        if (editor.Visit != _materialsFeedVisit || editor.Contract != _contractId || editor.Nonce != _scopedReadNonce ||
            !ReferenceEquals(editor.Snapshot, _materialsData) || _detached || _visibleEstimateMode != "materials")
        {
            _materialsSalePreviews.Remove(row);
            row.CompleteSalePreview(token, PendingCellOutcome.Rejected);
            return null;
        }
        return outcome =>
        {
            if (editor.Visit != _materialsFeedVisit || editor.Contract != _contractId || editor.Nonce != _scopedReadNonce ||
                !_materialsSalePreviews.TryGetValue(row, out var current) || !ReferenceEquals(current, preview))
                return;
            if (outcome == PendingCellOutcome.Rejected) _materialsSalePreviews.Remove(row);
            else preview.SettledAfter = ++_materialsSalePreviewClock;
            row.CompleteSalePreview(token, outcome);
        };
    }

    // Only a new authoritative read started after a known SQL outcome may
    // remove that preview. The token comparison also fences re-entrant callbacks.
    private long CaptureMaterialsSalePreviewReadback() =>
        _materialsSalePreviews.Count != 0 && _scopedUnresolved is null &&
        !_scopedWritePending && Volatile.Read(ref _pendingWrites) == 0 ? _materialsSalePreviewClock : 0;

    private void SettleMaterialsSalePreviews(long readback)
    {
        if (readback == 0 || _scopedUnresolved is not null || _scopedWritePending ||
            Volatile.Read(ref _pendingWrites) != 0) return;
        foreach (var (row, preview) in _materialsSalePreviews.ToArray())
            if (preview.Visit == _materialsFeedVisit && preview.SettledAfter <= readback &&
                _materialsSalePreviews.TryGetValue(row, out var current) && ReferenceEquals(current, preview))
            {
                _materialsSalePreviews.Remove(row);
                row.CompleteSalePreview(preview.Token, PendingCellOutcome.Rejected);
            }
    }

    private void ClearMaterialsSalePreviews()
    {
        if (_materialsSalePreviews.Count == 0) return;
        var entries = _materialsSalePreviews.ToArray();
        _materialsSalePreviews.Clear();
        foreach (var (row, preview) in entries)
            row.CompleteSalePreview(preview.Token, PendingCellOutcome.Rejected);
    }
}
