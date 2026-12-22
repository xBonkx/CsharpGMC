using GmcSmeta.Core;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    internal enum MaterialDisplayCell { Sale, Cost, Fact, Note, Supplier, Markup }

    public sealed partial class MaterialsRow
    {
        private PendingCellDisplay? _salePreview;
        private MaterialDisplayCell _displayCell;
        private string Display(MaterialDisplayCell cell, string original) =>
            _displayCell == cell ? _salePreview?.Text ?? original : original;
        private MaterialsRow? _markupDisplay;
        private MaterialsRow? VisibleMarkup => _displayCell == MaterialDisplayCell.Markup && _salePreview?.Text is not null ? _markupDisplay : null;
        public string PendingSaleText => VisibleMarkup?.PriceText ?? Display(MaterialDisplayCell.Sale, PriceText);
        public string PendingMarkupText => Display(MaterialDisplayCell.Markup, MarkupText);
        public bool PendingMarkupWarn => VisibleMarkup?.MarkupWarn ?? MarkupWarn;
        public string PendingCostText => Display(MaterialDisplayCell.Cost, CostText);
        public string PendingFactText => Display(MaterialDisplayCell.Fact, FactText);
        public string PendingSupplier => Display(MaterialDisplayCell.Supplier, Supplier);
        public string PendingNoteText => Display(MaterialDisplayCell.Note, NoteText);
        public bool PendingCostMissing => _displayCell == MaterialDisplayCell.Cost && _salePreview?.Text is { } pending
            ? pending == "—" || IsGroup && pending.Length == 0 : CostMissing;
        public string PendingCostTooltip => _displayCell == MaterialDisplayCell.Cost && _salePreview?.Text is not null ? "" : CostTooltip;
        public string PendingSaleStatus => _salePreview?.Status ?? "";
        public string PendingSaleMarker => PendingSaleStatus switch
        {
            "" => "",
            "Исход неизвестен" => "?",
            _ => "…"
        };
        public string PriceTooltip => _displayCell == MaterialDisplayCell.Sale ? PendingSaleStatus : "";

        internal PendingCellDisplay.Edit BeginSalePreview(string text, MaterialDisplayCell cell, MaterialsRow? markup = null)
        {
            _displayCell = cell;
            _markupDisplay = markup;
            return (_salePreview ??= new()).Begin(text);
        }

        internal void CompleteSalePreview(PendingCellDisplay.Edit edit, PendingCellOutcome outcome)
        {
            if (_salePreview?.Complete(edit, outcome) != true) return;
            if (outcome == PendingCellOutcome.Rejected) _markupDisplay = null;
            NotifySalePreview();
        }

        internal void NotifySalePreview()
        {
            try
            {
                PropertyChanged?.Invoke(this, new(nameof(PendingSupplier)));
                PropertyChanged?.Invoke(this, new(nameof(PendingNoteText)));
                PropertyChanged?.Invoke(this, new(nameof(NoteTooltip)));
                PropertyChanged?.Invoke(this, new(nameof(PendingMarkupText)));
                PropertyChanged?.Invoke(this, new(nameof(PendingMarkupWarn)));
                PropertyChanged?.Invoke(this, new(nameof(MarkupTooltip)));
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
            editor.Row.Source is not { IsAreaSummary: false, Work: false, NativeProcurementId: long procurement } ||
            prepared.Adapter is not SqlProcurementFieldCommand { IsMaterialInvoiceFact: true } ||
            prepared.Intent.Changes.Count != 1 ||
            prepared.Intent.Changes[0].Target != new SqlWriteTarget(SqlWriteEntity.Procurement, procurement, "cost_price"))
            return null;

        // Show only the edited invoice field. Effective cost, sums and margin
        // still belong to the authoritative projection. SQL NULL is not zero.
        var text = PreparedMaterialUnitText(prepared.Intent.Changes[0].Desired.Value);
        return text is null ? null : editor.Row.IsSub
            ? BeginMaterialsCellDisplay(editor, text, MaterialDisplayCell.Fact)
            : BeginMaterialsPricePreview(editor, text, fact: true);
    }

    private static string? PreparedMaterialUnitText(object? value) => value switch
    {
        null => "",
        double native when native >= 0d && native < (double)decimal.MaxValue => MatMoney(Money.FromDouble(native)),
        _ => null
    };

    private Action<PendingCellOutcome>? BeginMaterialsSupplierPreview(ScopedMaterialsEditor editor, SqlWritePreparedCommand prepared)
    {
        if (_materialsMode is not ("kp" or "same") || editor.Row.IsSystemHeader || editor.SupplierBasis is not { } basis ||
            !ReferenceEquals(basis, _scopedMaterialsSupplier)) return null;
        object? supplier;
        if (prepared.Adapter is SqlMaterialSupplierCreateCommand && editor.Row.IsSub &&
            editor.Ids is [var position] && editor.Row.Source is { NativeProcurementId: null } source && source.Id == position)
        {
            // A new/free-form name can resolve to a differently spelled existing SQL name.
            // Only a directory ID has an exact pre-commit display.
            if (prepared.Intent.Changes is not [{ Target: { Entity: SqlWriteEntity.Position, Field: "material_supplier_creation" } target,
                    Desired.Value: long selected }] || target.Id != position) return null;
            supplier = selected;
        }
        else if (prepared.Adapter is SqlProcurementFieldCommand { IsMaterialSupplier: true, Field: SqlProcurementField.Supplier })
        {
            var ids = new HashSet<long>();
            foreach (var id in editor.Ids)
                if (!basis.Originals.TryGetValue(id, out var original) || !ids.Add(original.ProcurementId)) return null;
            var choices = prepared.Intent.Changes.Where(c => c.Target is { Entity: SqlWriteEntity.Procurement, Field: "supplier_id" }).ToArray();
            if (choices.Length != ids.Count || choices.Length == 0 ||
                choices.Any(c => !ids.Remove(c.Target.Id) || !c.Desired.Equals(choices[0].Desired))) return null;
            supplier = choices[0].Desired.Value;
        }
        else return null;
        var text = supplier switch
        {
            null => "",
            long id => prepared.Intent.Expectations.SingleOrDefault(e =>
                e.Target is { Entity: SqlWriteEntity.Supplier, Field: "name" } && e.Target.Id == id)?.Expected.Value as string,
            _ => null
        };
        return text is null ? null : BeginMaterialsCellDisplay(editor, text, MaterialDisplayCell.Supplier);
    }

    private Action<PendingCellOutcome>? BeginMaterialMarkupPreview(ScopedMaterialsEditor editor, SqlWritePreparedCommand prepared)
    {
        if (editor.Row.IsGroup || editor.Row.Source is not { ParentId: null, Work: false, IsAreaSummary: false } source ||
            prepared.Adapter is not SqlPurchasePriceKeyCommand || editor.Ids is not [var id] || source.Id != id)
            return null;
        var change = prepared.Intent.Changes.SingleOrDefault(c =>
            c.Target is { Entity: SqlWriteEntity.Position, Field: "price" } && c.Target.Id == id);
        if (change?.Desired.Value is not double price || price < 0d || price >= (double)decimal.MaxValue) return null;
        var display = MaterialsPositionRow(source with { Price = Money.FromDouble(price) }, editor.Row.Num);
        return BeginMaterialsCellDisplay(editor, display.MarkupText, MaterialDisplayCell.Markup, display);
    }

    private Action<PendingCellOutcome>? BeginMaterialsPricePreview(ScopedMaterialsEditor editor, string text,
        bool cost = false, bool fact = false)
    {
        var row = editor.Row;
        return row.IsGroup || row.IsSub || row.IsSystemHeader ? null : BeginMaterialsCellDisplay(editor, text,
            fact ? MaterialDisplayCell.Fact : cost ? MaterialDisplayCell.Cost : MaterialDisplayCell.Sale);
    }

    private Action<PendingCellOutcome>? BeginMaterialsPreparedPreview(ScopedMaterialsEditor editor, string input,
        SqlWritePreparedCommand prepared)
    {
        // A component shows its unit purchase without the merged-header rounding.
        if (editor.Row.IsSub && editor.Field == "purchase_price" &&
            editor.Row.Source is { ParentId: not null, Work: false, IsAreaSummary: false, Fact: null } source &&
            prepared.Adapter is SqlPurchasePriceKeyCommand)
        {
            var change = prepared.Intent.Changes.SingleOrDefault(c =>
                c.Target is { Entity: SqlWriteEntity.Position, Field: "purchase_price" } && c.Target.Id == source.Id);
            if (change is null) return null;
            var price = PreparedMaterialUnitText(change.Desired.Value);
            return price is null ? null : BeginMaterialsCellDisplay(editor, price, MaterialDisplayCell.Cost);
        }
        if (!editor.Row.IsGroup && editor.Field != "cost_note") return BeginMaterialsSalePreview(editor, input);
        var cell = editor.Field switch
        {
            "cost_note" when prepared.Adapter is SqlSchema32NoteCommand { IsMaterialNote: true } => MaterialDisplayCell.Note,
            "price" when prepared.Adapter is SqlPurchasePriceKeyCommand => MaterialDisplayCell.Sale,
            "purchase_price" when prepared.Adapter is SqlPurchasePriceKeyCommand &&
                editor.Ids.All(id => _materialsById.TryGetValue(id, out var p) && p.Fact is null) => MaterialDisplayCell.Cost,
            _ => (MaterialDisplayCell?)null
        };
        if (cell is null) return null;
        var text = GmcSmeta.Core.Domain.MaterialsMerge.PreparedCellText(prepared.Intent.Changes, editor.Ids, editor.Field);
        return text is null ? null : BeginMaterialsCellDisplay(editor, text, cell.Value);
    }

    private Action<PendingCellOutcome>? BeginMaterialsCellDisplay(ScopedMaterialsEditor editor, string text, MaterialDisplayCell cell, MaterialsRow? markup = null)
    {
        var row = editor.Row;
        if (row.IsSystemHeader || (row.IsGroup ? !row.MemberIds.Order().SequenceEqual(editor.Ids) :
            editor.Ids.Length != 1 || editor.Ids[0] != row.PositionId) ||
            editor.Visit != _materialsFeedVisit || editor.Contract != _contractId ||
            editor.Nonce != _scopedReadNonce || !ReferenceEquals(editor.Snapshot, _materialsData) ||
            _detached || _visibleEstimateMode != "materials" || !MaterialsPanel.IsVisible ||
            !GridSelectionScope.IsCurrentRow(MaterialsGrid, row))
            return null;

        var token = row.BeginSalePreview(text, cell, markup);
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
