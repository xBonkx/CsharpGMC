using System.ComponentModel;
using System.Runtime.CompilerServices;
using GmcSmeta.Core;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>
/// Editable presentation of a read-only EstimateRow. Changes appear in the grid immediately;
/// EstimateView persists edits through the SQL Server write queue on a worker thread.
/// Never use the in-memory values as confirmation that the database commit succeeded.
/// </summary>
public sealed class EditableEstimateRow : INotifyPropertyChanged
{
    private string _name;
    private string _unit;
    private string _qty;
    private string _price;
    private string _purchase;
    private string _work;
    private string _note;
    private string _basis;
    // Cache the exact displayed/edited text, not the unrounded SQL decimal.
    // NumberText.Parse is invariant-culture and pure, including invalid input.
    private ParsedNumber _parsedQty, _parsedPrice, _parsedWork;

    private struct ParsedNumber
    {
        private string? _text;
        private decimal? _value;
        internal decimal? Get(string text)
        {
            if (!ReferenceEquals(_text, text))
            {
                _value = NumberText.Parse(text);
                _text = text;
            }
            return _value;
        }
    }
    private string _areaUnitEdit = "";
    private string _areaUnitDisplay = "";
    private string _areaTotalDisplay = "";
    private string _areaTip = "";
    private string _areaTotalTip = "";
    private bool _areaWarning;
    private bool _areaManualFlag;
    private bool _isCollapsed;
    private IReadOnlyList<string> _stageDisplay = Array.Empty<string>();
    private bool _stageOverrun;
    private int? _stagePresentationVersion;

    // Source is immutable for the lifetime of this view model. Only edited
    // numeric strings need to be formatted again after an equal SQL readback.
    [Flags]
    private enum DirtyText { None = 0, Qty = 1, Price = 2, Purchase = 4, Work = 8 }
    private DirtyText _dirtyText;
    private bool _areaInputsDirty = true;
    private string _authoritativeAreaEdit = "";

    private string? _displayNum;
    private int? _displayIndentLevel;

    private OrdinarySaleEvidence? _ordinarySaleDisplay;
    public EditableEstimateRow(EstimateRow row) : this(row,null) { }
    internal EditableEstimateRow(EstimateRow row,OrdinarySaleEvidence? ordinarySale)
    {
        Source = row;
        _ordinarySaleDisplay=ordinarySale;
        _name = row.Name;
        _unit = row.Unit;
        _qty = row.IsSystem ? "" : EstimateVisualPolicy.Quantity(row.Qty);
        _price = row.IsSystem || row.IsSub ? "" : EstimateVisualPolicy.Money(row.Price);
        _purchase = row.IsSystem || row.IsSub ? "" : EstimateVisualPolicy.Money(row.PurchasePrice);
        _work = row.IsSystem || row.IsSub ? "" : EstimateVisualPolicy.Money(row.WorkPrice);
        _note = row.Note;
        _basis = row.Basis;
    }

    // Reuse an unchanged authoritative row without retaining optimistic text
    // from a cancelled, rejected or no-op edit. Source equality includes all
    // structural fields, amounts and area metadata.
    internal bool TryReuseAuthoritative(EstimateRow row,OrdinarySaleEvidence? ordinarySale=null,PendingCellDisplay.Edit? retainedPrice=null,string retainedField="price",bool renumbered=false)
    {
        // An addressed authoritative read retains the same immutable source
        // for untouched rows. Do not recalculate their display amounts or
        // walk their preview slots again when there is nothing to reconcile.
        if (!IsVirtual && ReferenceEquals(Source,row) && retainedPrice is null &&
            ReferenceEquals(_ordinarySaleDisplay, ordinarySale) && UneditedRootMoney &&
            _manualAreaPreview?.Current is null && _colorPreview?.Current is null &&
            _name==row.Name && _unit==row.Unit && _note==row.Note && _basis==row.Basis) return true;
        if (IsVirtual || IsAmountPending ||
            (renumbered ? Source with { SortKey=row.SortKey, Num=row.Num } : Source) != row ||
            !Source.SameNativeSaleInputs(row) ||
            retainedPrice is not null&&!OwnsPendingNumericEdit(retainedField,retainedPrice)) return false;
        // Reuse the visual container, not the previous authoritative snapshot.
        var hadOrdinary=_ordinarySaleDisplay is not null;
        var numberChanged=Source.Num!=row.Num;
        Source=row;
        _ordinarySaleDisplay=ordinarySale;
        if (numberChanged)
        {
            OnPropertyChanged(nameof(Num));
            OnPropertyChanged(nameof(DisplayNum));
        }
        ClearPricePreview(retainedPrice,retainedField);
        ClearColorPreview();
        Name = row.Name;
        Unit = row.Unit;
        if ((_dirtyText & DirtyText.Qty) != 0)
            QtyText = row.IsSystem ? "" : EstimateVisualPolicy.Quantity(row.Qty);
        if ((_dirtyText & DirtyText.Price) != 0)
            PriceText = row.IsSystem || row.IsSub ? "" : EstimateVisualPolicy.Money(row.Price);
        if ((_dirtyText & DirtyText.Purchase) != 0)
            PurchaseText = row.IsSystem || row.IsSub ? "" : EstimateVisualPolicy.Money(row.PurchasePrice);
        if ((_dirtyText & DirtyText.Work) != 0)
            WorkText = row.IsSystem || row.IsSub ? "" : EstimateVisualPolicy.Money(row.WorkPrice);
        var workBeforeReset = DisplayWorkAmount;
        var amountBeforeReset = DisplayAmount;
        _dirtyText = DirtyText.None;
        if(hadOrdinary || ordinarySale is not null)OnPropertyChanged(nameof(DisplayAmountText));
        if (DisplayAmount != amountBeforeReset)
        {
            OnPropertyChanged(nameof(DisplayAmount));
            OnPropertyChanged(nameof(DisplayAmountText));
        }
        if (DisplayWorkAmount != workBeforeReset)
        {
            OnPropertyChanged(nameof(DisplayWorkAmount));
            OnPropertyChanged(nameof(DisplayWorkAmountText));
        }
        Note = row.Note;
        Basis = row.Basis;
        return true;
    }

    // Only an entirely unchanged, clean synthetic Same header may keep
    // its container. Mixed-rate labels are intentional dirty text, so match
    // the freshly built header exactly rather than clearing their flags.
    // Never retain an old group preview token or an optimistic amount.
    internal bool CanReuseCleanGroupHeader(EditableEstimateRow next)=>
        IsGroup && next.IsGroup && !IsTypeHeader && !next.IsTypeHeader && !IsPendingInsert && !next.IsPendingInsert &&
        Source==next.Source && GroupKey==next.GroupKey && TypeKey==next.TypeKey && GroupMemberIds.SequenceEqual(next.GroupMemberIds) &&
        GroupHasNoPrice==next.GroupHasNoPrice && IsCollapsed==next.IsCollapsed && DisplayNum==next.DisplayNum && DisplayIndentLevel==next.DisplayIndentLevel &&
        !IsAmountPending && !next.IsAmountPending && !_editAmountPending && _editSectionAmount is null && _editDraftWorkAmount is null &&
        _sharedPrice is null && _pricePreview?.Current is null && _numericPreviews?.Values.Any(v=>v.Current is not null)!=true &&
        _manualAreaPreview?.Current is null && _colorPreview?.Current is null && _ordinarySaleDisplay is null && _sectionDiscountNote is null &&
        _stageDisplay.Count==0 && !_stageOverrun && _stagePresentationVersion is null &&
        _dirtyText==next._dirtyText && _name==next._name && _unit==next._unit && _qty==next._qty && _price==next._price &&
        _purchase==next._purchase && _work==next._work && _note==next._note && _basis==next._basis &&
        _areaUnitEdit==next._areaUnitEdit && _authoritativeAreaEdit==next._authoritativeAreaEdit && _areaUnitDisplay==next._areaUnitDisplay &&
        _areaTotalDisplay==next._areaTotalDisplay && _areaTip==next._areaTip && _areaTotalTip==next._areaTotalTip &&
        _areaWarning==next._areaWarning && _areaManualFlag==next._areaManualFlag;

    public EstimateRow Source { get; private set; }
    public int Id => Source.Id;
    public int SortKey => Source.SortKey;
    public int? ParentSystemId => Source.ParentSystemId;
    public RowKind Kind => Source.Kind;
    // Virtual rows created only for Python "Одинаковые вместе" / "По типу".
    // Never pass their synthetic negative IDs to the SQL single-cell editor.
    public IReadOnlyList<long> GroupMemberIds { get; init; } = Array.Empty<long>();
    public string GroupKey { get; init; } = "";
    public string TypeKey { get; init; } = "";
    public bool IsTypeHeader { get; init; }
    public bool GroupHasNoPrice { get; init; }
    public bool IsGroup => GroupMemberIds.Count > 1;
    internal bool IsPendingInsert { get; init; }
    public bool IsVirtual => IsGroup || IsTypeHeader || IsPendingInsert;
    public bool IsExpandable => Source.IsSystem || IsGroup || IsAreaSummary || IsTypeHeader;
    public bool IsSystem => Source.IsSystem;
    public bool IsSub => Source.IsSub;
    public bool OutOfKp => Source.OutOfKp;
    private PendingCellDisplay? _colorPreview;
    public string RowColor => _colorPreview?.Text ?? RowColorPalette.Normalize(Source.CostColor);
    public bool HasRowColor => RowColor.Length != 0;
    internal Action<PendingCellOutcome> BeginColorPreview(string? color)
    {
        var slot = _colorPreview ??= new();
        var token = slot.Begin(RowColorPalette.Normalize(color));
        NotifyColorPreview();
        return outcome =>
        {
            // Colour has no uncertainty badge. Restore the last known display
            // while the existing journal-only reconciliation remains pending.
            if (slot.Complete(token, outcome == PendingCellOutcome.Uncertain ? PendingCellOutcome.Rejected : outcome))
                NotifyColorPreview();
        };
    }

    internal void ClearColorPreview()
    {
        if (_colorPreview?.Clear() == true) NotifyColorPreview();
    }

    private void NotifyColorPreview()
    {
        try
        {
            OnPropertyChanged(nameof(RowColor));
            OnPropertyChanged(nameof(HasRowColor));
        }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
    }
    public bool IsCollapsed
    {
        get => _isCollapsed;
        set
        {
            if (_isCollapsed == value) return;
            _isCollapsed = value;
            OnPropertyChanged();
        }
    }
    public int Level => Source.Level;
    public string Num => Source.Num;
    // View-only labels. "Одним списком" uses the owning system in the №
    // column, as Python kp_editor.pos_item(show_sys=True) does.
    public string DisplayNum
    {
        get => _displayNum ?? Source.Num;
        set
        {
            if (_displayNum == value) return;
            _displayNum = value;
            OnPropertyChanged();
        }
    }
    public int DisplayIndentLevel
    {
        get => _displayIndentLevel ?? Source.Level;
        set
        {
            if (_displayIndentLevel == value) return;
            _displayIndentLevel = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(NameIndentLevel));
        }
    }

    // Pure presentation. Keep DisplayIndentLevel unchanged: stage ancestor
    // discovery and folding use the original structural depth.
    public int NameIndentLevel => IsSystem ? DisplayIndentLevel :
        Math.Max(IsSub ? 1 : 0, DisplayIndentLevel - 1);

    public string Name { get => _name; set => ChangeAreaInput(ref _name, value); }
    public string Unit { get => _unit; set => ChangeAreaInput(ref _unit, value); }
    public string QtyText { get => _qty; set => ChangeNumeric(ref _qty, value, DirtyText.Qty); }
    public string PriceText { get => _price; set => ChangeNumeric(ref _price, value, DirtyText.Price); }
    public string PurchaseText { get => _purchase; set => ChangeNumeric(ref _purchase, value, DirtyText.Purchase); }
    public string WorkText { get => _work; set => ChangeNumeric(ref _work, value, DirtyText.Work); }

    // Only the rejected raw field is restored; its dirty bit must be cleared
    // before notifying amount bindings, so native precision, not rounded text,
    // feeds the existing calculation. Other pending edit tokens are untouched.
    internal void RestoreRejectedNumericText(string field, string input)
    {
        switch (field)
        {
            case "price" when _price == input:
                ChangeNumeric(ref _price, EstimateVisualPolicy.Money(Source.Price), DirtyText.Price, true, nameof(PriceText)); break;
            case "qty" when _qty == input:
                ChangeNumeric(ref _qty, EstimateVisualPolicy.Quantity(Source.Qty), DirtyText.Qty, true, nameof(QtyText)); break;
            case "purchase_price" when _purchase == input:
                ChangeNumeric(ref _purchase, EstimateVisualPolicy.Money(Source.PurchasePrice), DirtyText.Purchase, true, nameof(PurchaseText)); break;
            case "work_price" when _work == input:
                ChangeNumeric(ref _work, EstimateVisualPolicy.Money(Source.WorkPrice), DirtyText.Work, true, nameof(WorkText)); break;
        }
    }
    // Only the actual pending ordinary scalar may withdraw its committed WPF
    // raw text. A different token or a later dirty value is not ours to reset.
    internal bool RestoreRejectedOwnedNumericText(string field,string input,PendingCellDisplay.Edit token)
    {
        var flag=field=="qty"?DirtyText.Qty:field=="price"?DirtyText.Price:DirtyText.None;
        var slot=field=="price"?_pricePreview:_numericPreviews?.GetValueOrDefault(field);
        if(flag==DirtyText.None || slot?.OwnsPaint(token,false)!=true)return false;
        if((_dirtyText&flag)==0)return true;
        if((field=="qty"?_qty:_price)!=input)return false;
        RestoreRejectedNumericText(field,input);
        return true;
    }
    private string? _sectionDiscountNote;
    public string DisplayNote => _sectionDiscountNote ?? Note;
    public string Note { get => _note; set { if (Change(ref _note,value)) OnPropertyChanged(nameof(DisplayNote)); } }
    internal void SetSectionDiscountPreview(decimal? amount,string? note)
    {
        if (!IsSystem) return;
        bool changed=_sectionDiscountNote!=note;
        _sectionDiscountNote=note;
        SetEditAmountPreview(false,amount);
        if (changed) OnPropertyChanged(nameof(DisplayNote));
    }
    public string Basis { get => _basis; set => Change(ref _basis, value); }
    public string AreaUnitEditText { get => _areaUnitEdit; set => Change(ref _areaUnitEdit, value); }
    public string AreaUnitDisplay => _areaUnitDisplay;
    public string AreaTotalDisplay => _areaTotalDisplay;
    public string AreaUnitTip => _areaTip;
    public string AreaTotalTip => _areaTotalTip;
    public bool AreaWarning => _areaWarning;
    public bool AreaManualFlag => _areaManualFlag;
    public bool IsAreaSummary => Source.IsAreaSummary;
    public decimal? DisplayWorkAmount
    {
        get
        {
            if (IsSystem || IsSub || IsVirtual && !IsPendingInsert) return null;
            if (IsPendingInsert && (IsAmountPending || _editAmountPending || _editSectionAmount.HasValue))
                return _editAmountPending ? null : _editDraftWorkAmount;
            // Keep the exact SQL decimals for fields the user did not edit.
            // Rounded display text must not change an authoritative amount.
            decimal? confirmed = Source.WorkPrice is decimal prior && prior != 0m
                ? Source.Qty * prior : null;
            var qty = PendingNumber("qty") ?? ((_dirtyText & DirtyText.Qty) != 0 ? _parsedQty.Get(_qty) : Borrowed?.Sale?.Qty ?? Source.Qty);
            var work = PendingNumber("work_price") ?? ((_dirtyText & DirtyText.Work) != 0
                ? (string.IsNullOrWhiteSpace(_work) ? 0m : _parsedWork.Get(_work))
                : Source.WorkPrice);
            if (work == 0m || work is null && (_dirtyText & DirtyText.Work) == 0) return null;
            if (qty is null || work is null) return confirmed;
            try { return qty.Value * work.Value; }
            catch (OverflowException) { return confirmed; }
        }
    }

    private PendingCellDisplay? _manualAreaPreview;
    private double? _manualAreaPreviewValue;
    internal Action<PendingCellOutcome> BeginManualAreaPreview(double? value)
    {
        var slot=_manualAreaPreview??=new();
        var token=slot.Begin("");
        _manualAreaPreviewValue=value;
        _areaInputsDirty=true;
        FillArea();
        return outcome=>
        {
            if(slot.Complete(token,outcome==PendingCellOutcome.Uncertain?PendingCellOutcome.Rejected:outcome))
            {
                _areaInputsDirty=true;
                FillArea();
            }
        };
    }

    private void ClearManualAreaPreview()
    {
        if(_manualAreaPreview?.Clear()!=true)return;
        _areaInputsDirty=true;
        FillArea();
    }

    public void FillArea()
    {
        // Quantity, manual area and summary flag are immutable Source fields.
        // Name/Unit setters invalidate this presentation even for an optimistic edit.
        // An edited area text still has to be restored from the last computed value.
        if (!_areaInputsDirty)
        {
            AreaUnitEditText = _authoritativeAreaEdit;
            return;
        }

        var cell = IsSystem || IsVirtual
            ? new AreaCellPresentation.Cell("", "", "", "", "", false, false)
            : AreaCellPresentation.For(Name, Unit, Source.Qty,
                _manualAreaPreview?.Current is not null ? _manualAreaPreviewValue : Source.AreaManual, Source.IsAreaSummary);
        // As before, publish all fields before raising any binding notification.
        var editChanged = _areaUnitEdit != cell.UnitEditor;
        var unitChanged = _areaUnitDisplay != cell.Unit;
        var totalChanged = _areaTotalDisplay != cell.Total;
        var tipChanged = _areaTip != cell.UnitTip;
        var totalTipChanged = _areaTotalTip != cell.TotalTip;
        var warningChanged = _areaWarning != cell.Warning;
        var manualChanged = _areaManualFlag != cell.Manual;
        _authoritativeAreaEdit = _areaUnitEdit = cell.UnitEditor;
        _areaUnitDisplay = cell.Unit;
        _areaTotalDisplay = cell.Total;
        _areaTip = cell.UnitTip;
        _areaTotalTip = cell.TotalTip;
        _areaWarning = cell.Warning;
        _areaManualFlag = cell.Manual;
        _areaInputsDirty = false;
        if (editChanged) OnPropertyChanged(nameof(AreaUnitEditText));
        if (unitChanged) OnPropertyChanged(nameof(AreaUnitDisplay));
        if (totalChanged) OnPropertyChanged(nameof(AreaTotalDisplay));
        if (tipChanged) OnPropertyChanged(nameof(AreaUnitTip));
        if (totalTipChanged) OnPropertyChanged(nameof(AreaTotalTip));
        if (warningChanged) OnPropertyChanged(nameof(AreaWarning));
        if (manualChanged) OnPropertyChanged(nameof(AreaManualFlag));
    }

    // Inline Python «Этапы» columns are computed from SQL Server stage
    // documents, never stored as new fields in the full KP.
    public IReadOnlyList<string> StageDisplay
    {
        get => _stageDisplay;
        set
        {
            _stagePresentationVersion = null;
            var next = value ?? Array.Empty<string>();
            if (ReferenceEquals(_stageDisplay, next) || _stageDisplay.SequenceEqual(next)) return;
            _stageDisplay = next;
            OnPropertyChanged();
        }
    }
    internal bool HasStagePresentation(int version) => _stagePresentationVersion == version;

    internal void PublishStagePresentation(int version, IReadOnlyList<string> labels, bool overrun)
    {
        StageDisplay = labels;
        StageOverrun = overrun;
        _stagePresentationVersion = version;
    }

    public bool StageOverrun
    {
        get => _stageOverrun;
        set
        {
            if (_stageOverrun == value) return;
            _stagePresentationVersion = null;
            _stageOverrun = value;
            OnPropertyChanged();
        }
    }

    public decimal? DisplayAmount
    {
        get
        {
            if (IsGroup || IsSystem || IsSub) return Source.DisplayAmount;
            var amount = OptimisticAmount();
            return amount == 0m ? null : amount;
        }
    }

    private Dictionary<string, PendingCellDisplay>? _numericPreviews;
    public string PreviewQtyText => PreviewNumber("qty", Borrowed?.Sale is { } row && row.Qty != Source.Qty ? EstimateVisualPolicy.Quantity(row.Qty) : QtyText);
    private sealed record BorrowedPrice(PendingCellDisplay.Edit? Token, Func<bool> Current, EstimateRow? Sale, OrdinarySaleForecast? OrdinarySale);
    private BorrowedPrice? _sharedPrice;
    private BorrowedPrice? Borrowed => _sharedPrice is {} p && p.Current() ? p : null;
    public string PreviewPurchaseText => PreviewNumber("purchase_price", Borrowed is { Sale: null, Token: { } purchase } ? purchase.Text : Borrowed?.Sale is { } r && r.PurchasePrice != Source.PurchasePrice ? EstimateVisualPolicy.Money(r.PurchasePrice) : PurchaseText);

    // Share the already formatted source token, not another pending edit (or a writable value).
    internal Action ShareCostPrice(PendingCellDisplay.Edit? token, Func<bool> current, EstimateRow? sale = null, OrdinarySaleForecast? ordinarySale = null)
    {
        var display = _sharedPrice = new(token, current, sale, ordinarySale);
        NotifySharedPrice(display);
        return () =>
        {
            if (!ReferenceEquals(display, _sharedPrice)) return;
            _sharedPrice = null;
            NotifySharedPrice(display);
        };
    }
    internal bool UneditedRootMoney => _dirtyText==DirtyText.None && _sharedPrice is null &&
        _pricePreview?.Current is null && _numericPreviews?.Values.Any(v=>v.Current is not null)!=true &&
        !IsAmountPending && !_editAmountPending && !_editSectionAmount.HasValue;

    internal bool OwnsBorrowedPurchaseToken(PendingCellDisplay.Edit token) =>
        Borrowed is {Sale:null,Token:{} owned} && ReferenceEquals(token,owned);

    private void NotifySharedPrice(BorrowedPrice display)
    {
        if (display.Sale is null) OnPropertyChanged(nameof(PreviewPurchaseText));
        else
        {
            NotifyNumericPreviews();
            NotifyPricePreview();
            if (IsVirtual || IsSystem || IsSub || IsAreaSummary || OutOfKp || Source.ParentPositionId is not null)
                OnPropertyChanged(nameof(HasNoPrice));
        }
    }
    public string PreviewWorkText => PreviewNumber("work_price", WorkDisplayText);
    private string PreviewNumber(string field, string fallback) =>
        _numericPreviews?.TryGetValue(field, out var slot) == true ? slot.Text ?? fallback : fallback;
    private decimal? PendingNumber(string field) => field == "price" ? _pricePreview?.Current?.Number :
        _numericPreviews?.GetValueOrDefault(field)?.Current?.Number;

    // A cross-tab consumer can keep only the actual own pending/confirmed
    // scalar, never an equal formatted label or an uncertain overlay.
    internal bool OwnsRootNumberPreview(string field,decimal value)
    {
        if(field is not ("qty" or "price" or "purchase_price" or "work_price")) return false;
        var slot=field=="price" ? _pricePreview : _numericPreviews?.GetValueOrDefault(field);
        return slot?.Current is {} edit && edit.Number==value &&
            (slot.OwnsPaint(edit,false) || slot.OwnsPaint(edit,true));
    }

    // The row is also linked into the platform-neutral Core tests; only the
    // real WPF assembly has a routed-input observer.
    private static IDisposable? MeasureEstimateRowInputPhase(string phase)
    {
#if WINDOWS
        return GridEditInteraction.MeasureEstimateRowInputPhase(phase);
#else
        return null;
#endif
    }

    internal Action<PendingCellOutcome> BeginNumericPreview(string field, string text, decimal? number = null, OrdinarySaleForecast? ordinarySale = null,
        Action<PendingCellDisplay.Edit>? capturePriceEdit=null)
    {
        using var timing=MeasureEstimateRowInputPhase("estimate_row_numeric_preview");
        if (field == "price") return BeginPricePreview(text, number, ordinarySale,capturePriceEdit);
        _numericPreviews ??= new();
        if (!_numericPreviews.TryGetValue(field, out var slot)) _numericPreviews[field] = slot = new();
        var token = slot.Begin(text, number, ordinarySale);
        capturePriceEdit?.Invoke(token); // exact quantity token before WPF notifications too
        try
        {
            using var notify=MeasureEstimateRowInputPhase("estimate_row_numeric_notify");
            NotifyNumericPreviews(field);
        }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        return outcome => { if (slot.Complete(token, outcome)) NotifyNumericPreviews(field); };
    }
    private void NotifyNumericPreviews(string? field = null)
    {
        if (field is null or "qty")
        {
            OnPropertyChanged(nameof(PreviewQtyText));
            OnPropertyChanged(nameof(DisplayAmount));
            OnPropertyChanged(nameof(DisplayAmountText));
        }
        if (field is null or "purchase_price") OnPropertyChanged(nameof(PreviewPurchaseText));
        if (field is null or "work_price")
        {
            OnPropertyChanged(nameof(PreviewWorkText));
            if (!IsVirtual && !IsSystem && !IsSub && !OutOfKp &&
                (field == "work_price" || _numericPreviews?.ContainsKey("work_price") == true))
                OnPropertyChanged(nameof(HasNoWorkPrice));
        }
        if (field is null or "qty" or "work_price")
        {
            OnPropertyChanged(nameof(DisplayWorkAmount));
            OnPropertyChanged(nameof(DisplayWorkAmountText));
        }
    }
    private PendingCellDisplay? _pricePreview;
    public string PreviewPriceText
    {
        get
        {
            if (_pricePreview?.Text is { } own) return own;
            if (Borrowed is not { Sale: { } row } shared || row.Price == Source.Price) return DisplayPriceText;
            var text = shared.Token?.Text ?? EstimateVisualPolicy.Money(row.Price);
            return text == EstimateVisualPolicy.Money(0m) ? "—" : text;
        }
    }
    public string PreviewPriceStatus => IsGroup ? "" : _pricePreview?.Status ?? "";

    internal Action<PendingCellOutcome> BeginPricePreview(string text, decimal? number = null, OrdinarySaleForecast? ordinarySale = null,
        Action<PendingCellDisplay.Edit>? capturePriceEdit=null)
    {
        using var timing=MeasureEstimateRowInputPhase("estimate_row_price_preview");
        var preview = _pricePreview ??= new PendingCellDisplay();
        var edit = preview.Begin(text, number, ordinarySale);
        // Return the ACTUAL identity before any WPF notification, not an
        // equal-price lookup which could accidentally select a new editor.
        capturePriceEdit?.Invoke(edit);
        try
        {
            using var notify=MeasureEstimateRowInputPhase("estimate_row_price_notify");
            NotifyPricePreview();
        }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        return outcome =>
        {
            if (preview.Complete(edit, outcome)) NotifyPricePreview();
        };
    }

    internal bool OwnsPendingPriceEdit(PendingCellDisplay.Edit token)=>_pricePreview?.OwnsPaint(token,false)==true;

    internal bool OwnsPendingNumericEdit(string field,PendingCellDisplay.Edit token)=>field=="price" ?
        OwnsPendingPriceEdit(token) : _numericPreviews?.TryGetValue(field,out var slot)==true&&slot.OwnsPaint(token,false);

    internal void CompletePendingNumericEdit(string field,PendingCellDisplay.Edit token,PendingCellOutcome outcome)
    {
        if(field=="price"){CompletePendingPriceEdit(token,outcome);return;}
        if(_numericPreviews?.TryGetValue(field,out var slot)==true&&slot.Complete(token,outcome))NotifyNumericPreviews(field);
    }

    internal void CompletePendingPriceEdit(PendingCellDisplay.Edit token,PendingCellOutcome outcome)
    {
        if(_pricePreview?.Complete(token,outcome)==true)NotifyPricePreview();
    }

    internal void ClearPricePreview(PendingCellDisplay.Edit? retainedPrice=null,string retainedField="price")
    {
        if (_sharedPrice is {} previous) { _sharedPrice = null; NotifySharedPrice(previous); }
        if ((retainedField!="price"||retainedPrice is null||!OwnsPendingPriceEdit(retainedPrice))&&_pricePreview?.Clear() == true) NotifyPricePreview();
        ClearManualAreaPreview();
        if (_numericPreviews is null) return;
        var cleared = false;
        foreach (var (field,slot) in _numericPreviews)
            if(field!=retainedField||retainedPrice is null||!slot.OwnsPaint(retainedPrice,false))cleared |= slot.Clear();
        if (cleared) NotifyNumericPreviews();
    }

    private void NotifyPricePreview()
    {
        OnPropertyChanged(nameof(PreviewPriceText));
        OnPropertyChanged(nameof(PreviewPriceStatus));
        OnPropertyChanged(nameof(DisplayAmount));
        OnPropertyChanged(nameof(DisplayAmountText));
        if (!IsVirtual && !IsSystem && !IsSub && !IsAreaSummary && !OutOfKp && Source.ParentPositionId is null)
            OnPropertyChanged(nameof(HasNoPrice));
    }

    // Python kp_editor._fill_pos: money(p.price) if p.price else "—" — a missing price is a dash,
    // never "0,00"; the group label «разные» passes through untouched.
    public string DisplayPriceText => IsSystem || IsSub ? "" :
        string.IsNullOrWhiteSpace(_price) || _parsedPrice.Get(_price) == 0m ? "—" : _price;

    // Python: money(p.amount) — «0,00» is shown, only комплектующие stay empty.
    internal bool IsAmountPending { get; init; }
    private bool _editAmountPending;
    private decimal? _editSectionAmount;
    private decimal? _editDraftWorkAmount;
    internal bool OwnsSectionAmountPreview(decimal expected) =>
        IsSystem && !_editAmountPending && _editSectionAmount==expected;

    internal void SetEditAmountPreview(bool pending, decimal? sectionAmount = null, decimal? draftWorkAmount = null)
    {
        if (_editAmountPending == pending && _editSectionAmount == sectionAmount &&
            _editDraftWorkAmount == draftWorkAmount) return;
        _editAmountPending = pending;
        _editSectionAmount = sectionAmount;
        _editDraftWorkAmount = draftWorkAmount;
        OnPropertyChanged(nameof(DisplayAmountText));
        if (IsPendingInsert)
        {
            OnPropertyChanged(nameof(DisplayWorkAmount));
            OnPropertyChanged(nameof(DisplayWorkAmountText));
        }
    }

    public string DisplayAmountText => IsSub ? "" : _editAmountPending ? "…" :
        _editSectionAmount is decimal projected ? N2(projected) : IsAmountPending ? "…" :
        IsGroup || IsSystem ? N2(Source.Amount) : OrdinarySaleAmountText() ?? N2(OptimisticAmount());

    // Row presentation only. The canonical DisplayAmount, section sums and
    // contract totals continue to use their existing unrounded calculation.
    private string? OrdinarySaleAmountText()
    {
        if (_ordinarySaleDisplay is not {} ordinary || IsVirtual) return null;
        var qty = _numericPreviews?.GetValueOrDefault("qty");
        var price = _pricePreview;
        var qtyEdit = qty?.Current;
        var priceEdit = price?.Current;
        if (qtyEdit is null && priceEdit is null)
        {
            if ((_dirtyText & (DirtyText.Qty|DirtyText.Price))!=0) return null;
            if (Borrowed is {} active)
                return active.OrdinarySale is {} borrowed && ReferenceEquals(borrowed.Source,ordinary) ? N2(borrowed.Amount) : null;
            return N2(ordinary.Amount);
        }
        if (qtyEdit?.OrdinarySale is null && priceEdit?.OrdinarySale is null) return null;
        // Never reconstruct a pending amount from rounded text, an uncertain
        // token or a separately admitted operand without the same raw proof.
        if (Borrowed is not null ||
            (qtyEdit is null ? (_dirtyText & DirtyText.Qty)!=0 : qty!.ForecastOrdinarySale is null) ||
            (priceEdit is null ? (_dirtyText & DirtyText.Price)!=0 : price!.ForecastOrdinarySale is null)) return "…";
        var q = qty?.ForecastOrdinarySale;
        var p = price?.ForecastOrdinarySale;
        if (q is not null && !ReferenceEquals(q.Source,ordinary) || p is not null && !ReferenceEquals(p.Source,ordinary)) return "…";
        if (q is null) return BitConverter.DoubleToInt64Bits(p!.NativeQty)==BitConverter.DoubleToInt64Bits(ordinary.NativeQty) ? N2(p.Amount) : "…";
        if (p is null) return BitConverter.DoubleToInt64Bits(q.NativePrice)==BitConverter.DoubleToInt64Bits(ordinary.NativePrice) ? N2(q.Amount) : "…";
        // A later same-root command can carry the exact predecessor's other
        // operand. Use its already calculated pair, never multiply labels.
        if (BitConverter.DoubleToInt64Bits(q.NativePrice)==BitConverter.DoubleToInt64Bits(p.NativePrice)) return N2(q.Amount);
        if (BitConverter.DoubleToInt64Bits(p.NativeQty)==BitConverter.DoubleToInt64Bits(q.NativeQty)) return N2(p.Amount);
        return "…";
    }

    // Python: money(p.work_price) if p.work_price else "—" (СМР «по поз.»); subs stay empty.
    public bool HasNoWorkPrice => !IsSystem && !IsSub &&
        (IsGroup || (!IsVirtual && !OutOfKp)) &&
        // Only a proved numeric preview may remove or add the physical-row
        // missing-rate marker. An unknown COMMIT retains the prior marker.
        (!IsVirtual && _numericPreviews?.GetValueOrDefault("work_price") is
            { HasForecast: true, Current.Number: decimal work } ? work == 0m :
            string.IsNullOrWhiteSpace(_work) || _parsedWork.Get(_work) == 0m);

    public string WorkDisplayText => IsSystem || IsSub || IsTypeHeader ? "" :
        string.IsNullOrWhiteSpace(_work) || _parsedWork.Get(_work) == 0m ? "—" : _work;

    // Evidence only; no amount changes until all three grids can publish the native frame together.
    internal OrdinarySaleEvidence? ConfirmedSaleEvidence(EstimateDocument document, GmcSmeta.Core.Db.SqlWriteFeedCursor? cursor,
        OrdinarySalePublication<EstimateRow>? sales) => sales?.For(document,cursor,Source,
            IsVirtual || IsAmountPending || _editAmountPending || _editSectionAmount.HasValue ||
            (_dirtyText & (DirtyText.Qty | DirtyText.Price)) != 0 || _sharedPrice is not null ||
            _pricePreview?.Current is not null || _numericPreviews?.Values.Any(slot => slot.Current is not null) == true);

    private decimal OptimisticAmount()
    {
        // Unlike an admitted preview, an uncertain full-graph m² save
        // cannot supply a derived amount. Keep the last authoritative sum.
        if(IsAreaSummary && _pricePreview is {Current:{Number:not null},HasForecast:false})return Source.Amount;
        var pendingQty = PendingNumber("qty");
        var pendingPrice = PendingNumber("price");
        var preview = pendingQty.HasValue || pendingPrice.HasValue;
        // A retained cross-tab pair owns the canonical complete row amount.
        // The original КП token may still own one field; do not calculate it
        // again (or multiply it by the old other field) when both match.
        if (Borrowed?.Sale is {} joint &&
            (pendingQty.HasValue ? pendingQty==joint.Qty : (_dirtyText & DirtyText.Qty)==0) &&
            (pendingPrice.HasValue ? pendingPrice==joint.Price : (_dirtyText & DirtyText.Price)==0)) return joint.Amount;
        if (!preview && (_dirtyText & (DirtyText.Qty | DirtyText.Price)) == 0) return Source.Amount;
        var qty = pendingQty ?? ((_dirtyText & DirtyText.Qty) == 0 ? Source.Qty :
            string.IsNullOrWhiteSpace(_qty) ? 0m : _parsedQty.Get(_qty));
        var price = pendingPrice ?? ((_dirtyText & DirtyText.Price) == 0 ? Source.Price :
            string.IsNullOrWhiteSpace(_price) ? 0m : _parsedPrice.Get(_price));
        if (qty is null || price is null || qty < 0m || price < 0m) return Source.Amount;
        // Pending S-01 cells carry exact desired native values, not rounded labels.
        // Match EstimateReader.MakeRow; never mutate the acknowledged Source.
        try { return preview ? Money.Round2(qty.Value * price.Value) : qty.Value * price.Value; }
        catch (OverflowException) { return Source.Amount; }
    }

    private static string N2(decimal v) => EstimateVisualPolicy.AmountText(v);

    public string DisplayWorkAmountText => IsPendingInsert && !IsSub &&
        (_editAmountPending || IsAmountPending && !_editSectionAmount.HasValue) ? "…" :
        EstimateVisualPolicy.AmountText(DisplayWorkAmount);

    public bool HasNoPrice => IsGroup ? GroupHasNoPrice :
        // Match the exact own price shown before a retained cross-tab sale.
        // An unknown or unproved token keeps the existing marker instead.
        !IsVirtual && !IsSystem && !IsSub && !IsAreaSummary && !OutOfKp && Source.ParentPositionId is null &&
        _pricePreview is { HasForecast: true, Current.Number: decimal own } ? own == 0m :
        Borrowed?.Sale is {} sale ? sale.Price == 0m :
        !IsSystem && !IsSub &&
        (string.IsNullOrWhiteSpace(_price) || _parsedPrice.Get(_price) == 0m);

    public event PropertyChangedEventHandler? PropertyChanged;

    private void ChangeNumeric(ref string field, string? value, DirtyText flag, bool authoritative = false,
        [CallerMemberName] string? property = null)
    {
        value ??= "";
        if (field == value && (!authoritative || (_dirtyText & flag) == 0)) return;
        if (authoritative) _dirtyText &= ~flag;
        else _dirtyText |= flag;
        Change(ref field, value, property);
        switch (flag)
        {
            case DirtyText.Qty:
                OnPropertyChanged(nameof(PreviewQtyText));
                OnPropertyChanged(nameof(DisplayAmount));
                OnPropertyChanged(nameof(DisplayAmountText));
                OnPropertyChanged(nameof(DisplayWorkAmount));
                OnPropertyChanged(nameof(DisplayWorkAmountText));
                break;
            case DirtyText.Price:
                OnPropertyChanged(nameof(DisplayAmount));
                OnPropertyChanged(nameof(DisplayAmountText));
                OnPropertyChanged(nameof(HasNoPrice));
                OnPropertyChanged(nameof(DisplayPriceText));
                OnPropertyChanged(nameof(PreviewPriceText));
                break;
            case DirtyText.Purchase:
                OnPropertyChanged(nameof(PreviewPurchaseText));
                break;
            case DirtyText.Work:
                OnPropertyChanged(nameof(WorkDisplayText));
                OnPropertyChanged(nameof(PreviewWorkText));
                OnPropertyChanged(nameof(HasNoWorkPrice));
                OnPropertyChanged(nameof(DisplayWorkAmount));
                OnPropertyChanged(nameof(DisplayWorkAmountText));
                break;
        }
    }

    private void ChangeAreaInput(ref string field, string? value,
        [CallerMemberName] string? property = null)
    {
        value ??= "";
        if (field == value) return;
        _areaInputsDirty = true;
        Change(ref field, value, property);
    }

    private bool Change(ref string field, string? value, [CallerMemberName] string? property = null)
    {
        value ??= "";
        if (field == value) return false;
        field = value;
        OnPropertyChanged(property);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? property = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}
