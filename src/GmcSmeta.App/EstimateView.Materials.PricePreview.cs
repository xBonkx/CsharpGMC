using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    internal enum MaterialDisplayCell { Sale, Cost, Fact, Note, Supplier, SupplierRequest, Markup, Color, Quantity }

    public sealed partial class MaterialsRow
    {
        private PendingCellDisplay? _salePreview;
        private MaterialDisplayCell _displayCell;
        private MaterialDisplayCell? _displacedCell;
        private string Display(MaterialDisplayCell cell, string original) =>
            _scalarSlots?.GetValueOrDefault(cell).State is {} scalar ? scalar.ForecastText ?? original :
                _displayCell == cell ? _salePreview?.ForecastText ?? original : original;
        private MaterialsRow? _markupDisplay;
        private bool _moneyChanged;
        private MaterialsRow? _linkedMoney;
        internal bool OwnsCrossFinancialMoney(MaterialsRow next)=>ReferenceEquals(_linkedMoney,next);

        internal void LinkMoney(MaterialsRow? next)
        {
            _linkedMoney = next;
            _moneyChanged = true;
            NotifySalePreview();
            NotifyIdentityPreview(nameof(PreviewQtyText));
        }
        private MaterialsRow? VisibleMoney => _linkedMoney ??
            (_scalarSlots?.Values.Any(slot => !slot.State.HasForecast) == true ? null : _scalarMoney) ??
            (_salePreview?.HasForecast == true ? _markupDisplay : null);
        private readonly record struct ScalarSlot(PendingCellDisplay State, MaterialsRow? Money, bool Group = false);
        private Dictionary<MaterialDisplayCell, ScalarSlot>? _scalarSlots;
        private MaterialsRow? _scalarMoney;

        internal MaterialsRow? ComposeScalarPrice(MaterialMoneyBatch first, MaterialMoneyBatch second)
        {
            if (MaterialMoneyBatch.Join(PositionId, first, second) is not {} joined) return null;
            try { return MaterialsPositionRow(joined, Num); }
            catch (OverflowException) { return null; }
        }

        internal PendingCellDisplay.Edit BeginScalarPrice(string text, MaterialDisplayCell cell, MaterialsRow? money,
            MaterialsRow? combined = null, bool group = false)
        {
            var state = new PendingCellDisplay();
            var token = state.Begin(text, ordinarySale:money?.OrdinarySaleForecast);
            (_scalarSlots ??= [])[cell] = new(state, money, group);
            _moneyChanged = true;
            _scalarMoney = _scalarSlots.Count == 1 ? money : combined;
            return token;
        }
        // A group has one pending token per edited field. Its joint money is a
        // display projection; an older preparation can never replace a newer token.
        internal bool PaintGroupScalarPrice(MaterialDisplayCell cell, PendingCellDisplay.Edit token, MaterialsRow money)
        {
            if (_scalarSlots?.GetValueOrDefault(cell) is not { Group:true } slot ||
                !ReferenceEquals(slot.State.Current,token) || !slot.State.HasForecast) return false;
            _scalarSlots[cell] = slot with { Money = money };
            _scalarMoney = _scalarSlots.Values.All(s=>s.Group && s.State.HasForecast && ReferenceEquals(s.Money,money)) ? money : null;
            _moneyChanged = true;
            return true;
        }
        internal void InvalidateGroupScalarMoney()
        {
            if (_scalarSlots is null) return;
            foreach(var cell in _scalarSlots.Keys.ToArray())
                if(_scalarSlots[cell] is {Group:true} slot)_scalarSlots[cell]=slot with {Money=null};
            _scalarMoney=null;
            _moneyChanged=true;
        }
        private string ConfirmedAmountText => OrdinarySaleDisplay is {} ordinary && !IsGroup && !IsSystemHeader && !IsSub
            ? MatMoney(ordinary.Amount) : AmountText;
        public string PendingAmountText => AggregateMoney?.AmountText ?? (VisibleMoney is {} visible
            ? visible.OrdinarySaleForecast is {} forecast
                ? ReferenceEquals(forecast.Source,OrdinarySaleDisplay) ? MatMoney(forecast.Amount) : ConfirmedAmountText
                : visible.AmountText
            // Cold accepted loans are privately projected rows, never SQL originals.
            : OrdinarySaleForecast is {} loan ? MatMoney(loan.Amount) : ConfirmedAmountText);
        public string PendingPurchaseAmount => AggregateMoney?.CostSumText ?? VisibleMoney?.CostSumText ?? CostSumText;
        public string PendingMarginText => AggregateMoney?.MarginText ?? VisibleMoney?.MarginText ?? MarginText;
        public bool PendingMarginNegative => AggregateMoney?.MarginNegative ?? VisibleMoney?.MarginNegative ?? MarginNegative;
        public string PendingSaleText => HistoryInputText(this,"price") ?? VisibleMoney?.PriceText ?? Display(MaterialDisplayCell.Sale, PriceText);
        public string PendingMarkupText => VisibleMoney?.MarkupText ?? Display(MaterialDisplayCell.Markup, MarkupText);
        public bool PendingMarkupWarn => VisibleMoney?.MarkupWarn ?? MarkupWarn;
        public string PendingCostText => HistoryInputText(this,"purchase_price") ?? VisibleMoney?.CostText ?? Display(MaterialDisplayCell.Cost, CostText);
        public string PendingFactText => VisibleMoney?.FactText ?? Display(MaterialDisplayCell.Fact, FactText);
        public string PendingSupplier => _displayCell == MaterialDisplayCell.SupplierRequest && _salePreview?.ForecastText is { } request
            ? request + (PendingSaleStatus == "Исход неизвестен" ? " ?" : " …") : Display(MaterialDisplayCell.Supplier, Supplier);
        public string PendingNoteText => Display(MaterialDisplayCell.Note, NoteText);
        public bool PendingCostMissing => VisibleMoney?.CostMissing ??
            ((_scalarSlots?.GetValueOrDefault(MaterialDisplayCell.Cost).State?.ForecastText ??
                (_displayCell == MaterialDisplayCell.Cost ? _salePreview?.ForecastText : null)) is {} pending
            ? pending == "—" || (IsGroup || _scalarSlots?.GetValueOrDefault(MaterialDisplayCell.Cost).Group==true) && pending.Length == 0 : CostMissing);
        public string PendingCostTooltip => VisibleMoney?.CostTooltip ?? (_displayCell == MaterialDisplayCell.Cost && _salePreview?.HasForecast == true ? "" : CostTooltip);
        public string PendingSaleStatus => _scalarSlots is { Count: > 0 } slots
            ? (slots.Values.Any(s => s.State.Status == "Исход неизвестен") ? "Исход неизвестен"
                : slots.Values.Any(s => s.State.Status == "Сохраняется") ? "Сохраняется" : slots.Values.First().State.Status)
            : _salePreview?.Status ?? "";
        public string PendingSaleMarker => PendingSaleStatus switch
        {
            "" => "",
            "Исход неизвестен" => "?",
            _ => "…"
        };
        public string PriceTooltip => _scalarSlots?.TryGetValue(MaterialDisplayCell.Sale, out var slot) == true
            ? slot.State.Status : _displayCell == MaterialDisplayCell.Sale ? _salePreview?.Status ?? "" : "";

        internal bool OwnsFinancialRootPaint(MaterialDisplayCell cell,PendingCellDisplay.Edit token,bool confirmed,MaterialsRow combined) =>
            _linkedMoney is null && ReferenceEquals(_scalarMoney,combined) &&
            _scalarSlots?.GetValueOrDefault(cell).State?.OwnsPaint(token,confirmed)==true;

        internal void InvalidateFinancialRootPaint()
        {
            _scalarMoney=null;
            _moneyChanged=true;
            NotifySalePreview();
        }

        internal bool OwnsQuantityMoneyToken(PendingCellDisplay.Edit edit,bool confirmed) =>
            _displayCell==MaterialDisplayCell.Markup && _salePreview?.OwnsPaint(edit,confirmed)==true;

        internal bool OwnsLiteralNoteToken(PendingCellDisplay.Edit edit,bool confirmed) =>
            _displayCell==MaterialDisplayCell.Note && _salePreview?.OwnsPaint(edit,confirmed)==true;

        internal bool OwnsLiteralSaleToken(PendingCellDisplay.Edit edit,bool confirmed) => OwnsLiteralPriceToken(MaterialDisplayCell.Sale,edit,confirmed);
        internal bool OwnsLiteralPriceToken(MaterialDisplayCell cell,PendingCellDisplay.Edit edit,bool confirmed) =>
            (cell is MaterialDisplayCell.Sale or MaterialDisplayCell.Cost) &&
            (_scalarSlots?.GetValueOrDefault(cell).State ?? (_displayCell==cell ? _salePreview : null))
                ?.OwnsPaint(edit,confirmed)==true;

        internal PendingCellDisplay.Edit BeginSalePreview(string text, MaterialDisplayCell cell, MaterialsRow? markup = null)
        {
            _displacedCell = _salePreview?.Text is not null && _displayCell != cell ? _displayCell : null;
            _displayCell = cell;
            _moneyChanged |= _markupDisplay is not null || markup is not null;
            _markupDisplay = markup;
            return (_salePreview ??= new()).Begin(text, ordinarySale:markup?.OrdinarySaleForecast);
        }

        internal void CompleteSalePreview(PendingCellDisplay.Edit edit, PendingCellOutcome outcome)
        {
            if (_scalarSlots is { Count: > 0 } slots)
            {
                foreach (var (cell, slot) in slots)
                    if (slot.State.Complete(edit, outcome))
                    {
                        if (outcome == PendingCellOutcome.Rejected)
                        {
                            slots.Remove(cell);
                            if(slot.Group)InvalidateGroupScalarMoney();
                            else _scalarMoney = slots.Count == 1 ? slots.Values.First().Money : null;
                        }
                        else if (outcome == PendingCellOutcome.Uncertain)
                        {
                            if(slot.Group)InvalidateGroupScalarMoney();
                            else if(slots.Count > 1)_scalarMoney = null; // No joint money until native readback.
                        }
                        _moneyChanged = true;
                        NotifySalePreview(); return;
                    }
            }
            if (_salePreview?.Complete(edit, outcome) != true) return;
            if (outcome != PendingCellOutcome.Confirmed) _moneyChanged |= _markupDisplay is not null;
            if (outcome == PendingCellOutcome.Rejected) _markupDisplay = null;
            NotifySalePreview();
        }

        internal void NotifySalePreview()
        {
            try
            {
                if (PropertyChanged is not { } notify) return;
                void Raise(string property) => notify(this, new(property));
                void Fields(MaterialDisplayCell cell)
                {
                    switch (cell)
                    {
                        case MaterialDisplayCell.Color: Raise(nameof(RowBackground)); break;
                        case MaterialDisplayCell.Note: Raise(nameof(PendingNoteText)); Raise(nameof(NoteTooltip)); break;
                        case MaterialDisplayCell.Cost: Raise(nameof(PendingCostText)); Raise(nameof(PendingCostMissing)); Raise(nameof(PendingCostTooltip)); break;
                        case MaterialDisplayCell.Fact: Raise(nameof(PendingFactText)); break;
                        case MaterialDisplayCell.SupplierRequest: case MaterialDisplayCell.Supplier: Raise(nameof(PendingSupplier)); break;
                        case MaterialDisplayCell.Markup: Raise(nameof(PendingMarkupText)); Raise(nameof(PendingMarkupWarn)); Raise(nameof(MarkupTooltip)); Raise(nameof(PendingSaleText));
                            Raise(nameof(PendingCostText)); Raise(nameof(PendingCostMissing)); Raise(nameof(PendingCostTooltip)); break;
                        case MaterialDisplayCell.Sale: Raise(nameof(PendingSaleText)); Raise(nameof(PriceTooltip)); break;
                    }
                }
                if (_moneyChanged)
                {
                    _moneyChanged = false;
                    Raise(nameof(PendingAmountText)); Raise(nameof(PendingPurchaseAmount)); Raise(nameof(PendingMarginText)); Raise(nameof(PendingMarginNegative));
                    Raise(nameof(PendingMarkupText)); Raise(nameof(PendingMarkupWarn)); Raise(nameof(MarkupTooltip));
                    Raise(nameof(PendingCostText)); Raise(nameof(PendingCostMissing)); Raise(nameof(PendingCostTooltip)); Raise(nameof(PendingSaleText)); Raise(nameof(PendingFactText)); Raise(nameof(PriceTooltip));
                }
                var displaced = _displacedCell;
                _displacedCell = null;
                if (displaced.HasValue) Fields(displaced.Value);
                Fields(_displayCell);
                Raise(nameof(PendingSaleStatus)); Raise(nameof(PendingSaleMarker));
            }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        }
    }

    private sealed class MaterialsSalePreview(PendingCellDisplay.Edit token, int visit)
    {
        internal PendingCellDisplay.Edit Token { get; } = token;
        internal int Visit { get; set; } = visit;
        internal CostMaterialsData? Snapshot { get; init; }
        internal bool Financial { get; init; }
        internal bool SupersededFinancial { get; init; }
        internal Task<SharedSaleFrame?>? EstimateSale { get; set; }
        internal bool Uncertain { get; set; }
        internal MaterialMoneyBatch? Batch { get; set; }
        internal MaterialsGroupDraft? GroupDraft { get; set; }
        internal long SettledAfter { get; set; } = long.MaxValue;
    }

    // A view lease over an existing common group reservation, not another queue.
    private sealed class MaterialsGroupDraft(EstimateView view, ScopedCellBurst burst, CostGroupReservation reservation,
        MaterialsRow row, MaterialDisplayCell cell, MaterialPaintOwner owner, MaterialsSalePreview preview)
    {
        internal ScopedCellBurst Burst { get; }=burst;
        internal CostGroupReservation Reservation { get; }=reservation;
        internal MaterialsRow Row { get; }=row;
        internal MaterialDisplayCell Cell { get; }=cell;
        internal MaterialPaintOwner Owner { get; }=owner;
        internal MaterialsSalePreview Preview { get; }=preview;
        internal bool Admitted { get; set; }
        internal Action<PendingCellOutcome>? QuantitySettlement { get; set; }
        internal bool Owns()=>ReferenceEquals(view._materialsSalePreviews.GetValueOrDefault((Row,Cell)),Preview);
        internal void RejectAdmission(PendingCellOutcome outcome)
        {
            if(!Admitted)view.SettleMaterialsGroupDraft(this,outcome);
        }
    }

    private CostGroupReservation[] MaterialsGroupPaintCohort(MaterialsGroupDraft draft) =>
        draft.Burst.GroupLane is {Mode:"materials"} lane
            ? lane.Reservations.Where(r=>r.Key==draft.Reservation.Key && ReferenceEquals(r.Row,draft.Row)).ToArray() : [];

    private bool MaterialsGroupPaintCurrent(MaterialsGroupDraft draft, IReadOnlyList<CostGroupReservation> cohort) =>
        draft.Owner.Current(this) && !_serverConflict && _scopedUnresolved is null && _saveError is null &&
        ReferenceEquals(_scopedCellBurst,draft.Burst) && draft.Burst.GroupLane is {Mode:"materials"} lane && lane.Owner() &&
        cohort.Count>0 && cohort.SequenceEqual(MaterialsGroupPaintCohort(draft),ReferenceEqualityComparer.Instance);

    private MaterialsGroupDraft? BeginMaterialsGroupDraft(ScopedMaterialsEditor edit, MaterialDisplayCell cell, decimal? value,
        CostGroupReservation reservation, ScopedCellBurst burst)
    {
        var owner=new MaterialPaintOwner(edit.Visit,edit.Contract,edit.Nonce,edit.Snapshot);
        var row=edit.Row;
        var typedQuantity=cell==MaterialDisplayCell.Quantity && reservation is
            {Key:null,FinancialReservation:{Field:"qty"},FinancialBasis:not null,Field:"qty"} &&
            !row.IsGroup && CompanyMaterialsGroupQuantityCandidate(row,edit.Field);
        if(!owner.Current(this) || !MaterialsGroupEditorCurrent(edit) || (reservation.Key is null)!=edit.GroupPhysicalScalar ||
            !ReferenceEquals(reservation.Row,row) || cell is not (MaterialDisplayCell.Sale or MaterialDisplayCell.Cost) && !typedQuantity ||
            !ReferenceEquals(_scopedCellBurst,burst) || burst.GroupLane is not {Mode:"materials"} lane ||
            !lane.Reservations.Contains(reservation))return null;
        var text=value is decimal number?(typedQuantity?NumberText.QtyText(number):MatMoney(number)):"";
        var token=row.BeginScalarPrice(text,cell,null,group:true);
        var preview=new MaterialsSalePreview(token,owner.Visit){Snapshot=owner.Snapshot,Financial=true};
        var draft=new MaterialsGroupDraft(this,burst,reservation,row,cell,owner,preview);
        preview.GroupDraft=draft;
        _materialsSalePreviews[(row,cell)]=preview;
        if(typedQuantity)
        {
            draft.QuantitySettlement=BeginCostTabIdentityPreview(row,"qty",text);
            if(!draft.Owns() || !owner.Current(this) || !MaterialsGroupEditorCurrent(edit))
            {
                draft.QuantitySettlement(PendingCellOutcome.Rejected);
                if(draft.Owns())
                {
                    _materialsSalePreviews.Remove((row,cell));
                    row.CompleteSalePreview(token,PendingCellOutcome.Rejected);
                }
                return null;
            }
        }
        // Only this header's older aggregate could override its newest raw
        // forecast. Other independent groups keep their existing paint.
        if(_materialsAggregateHeaders.Remove(row))row.ShowAggregateMoney(null);
        row.NotifySalePreview();
        QueueMaterialsAggregate();
        var cohort=MaterialsGroupPaintCohort(draft);
        // The first group keeps its existing single preparation. A successor
        // awaiting its predecessor's ACK can already calculate display-only
        // money from the frozen reservation, never as a writer or receipt.
        if(cohort.Length>1 && draft.Owns() && MaterialsGroupPaintCurrent(draft,cohort))
            PreviewReservedMaterialsGroup(draft,cohort,_materialsById);
        return draft;
    }

    private async void PreviewReservedMaterialsGroup(MaterialsGroupDraft draft, CostGroupReservation[] cohort,
        IReadOnlyDictionary<long,CostMaterialsPosition> snapshot)
    {
        var row=draft.Row;
        var labels=row.IsGroup?new MaterialsRow{IsGroup=true,MemberIds=draft.Reservation.MemberIds}
            :new MaterialsRow{PositionId=row.PositionId};
        try
        {
            var display=await Task.Run(()=>
            {
                var sources=new Dictionary<long,CostMaterialsPosition>();
                var changes=new Dictionary<SqlWriteTarget,SqlWriteChange>();
                foreach(var id in draft.Reservation.MemberIds)
                    if(!snapshot.TryGetValue(id,out var source) || !sources.TryAdd(id,source))return null;
                foreach(var slot in cohort)
                {
                    if(slot.Key!=draft.Reservation.Key || !slot.MemberIds.SequenceEqual(draft.Reservation.MemberIds) ||
                        !slot.OrderedMaterialRate || slot.Field is not ("price" or "purchase_price"))return null;
                    foreach(var id in slot.MemberIds)
                    {
                        if(!slot.Originals.Numbers.TryGetValue((id,slot.Field),out var native) ||
                            SqlPositionNumericPolicy.Column(native.Field)!=slot.Field)return null;
                        var target=new SqlWriteTarget(SqlWriteEntity.Position,id,slot.Field);
                        var formulaTarget=new SqlWriteTarget(SqlWriteEntity.Position,id,SqlPositionNumericPolicy.FormulaTarget(native.Field));
                        var first=changes.GetValueOrDefault(target);
                        var firstKey=changes.GetValueOrDefault(formulaTarget);
                        if((first is null)!=(firstKey is null) || first is not null &&
                            (!first.Expected.Equals(native.Value) || !firstKey!.Expected.Equals(native.FormulaEvidence)))return null;
                        // Same existing native policy as the writer, including
                        // preserved raw FLOAT and exact formula key mutations.
                        var (next,formula)=SqlPositionNumericPolicy.Prepare(native.Field,first?.Desired??native.Value,
                            firstKey?.Desired??native.FormulaEvidence,slot.Input);
                        changes[target]=new(target,native.Value,next);
                        changes[formulaTarget]=new(formulaTarget,native.FormulaEvidence,formula);
                    }
                }
                return ProjectMaterialsMoney(changes.Values.ToArray(),draft.Reservation.Field,sources,[labels],wholePriceGroup:true)
                    .GetValueOrDefault(labels);
            });
            // Never replace an actual prepared image with a provisional calculation.
            if(display is not null && !draft.Admitted && MaterialsGroupPaintCurrent(draft,cohort))
                PaintMaterialsGroupCohort(draft,cohort,display);
        }
        catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex);}
    }

    private void PaintMaterialsGroupCohort(MaterialsGroupDraft draft,IReadOnlyList<CostGroupReservation> cohort,MaterialsRow display)
    {
        if(!MaterialsGroupPaintCurrent(draft,cohort) || display.PreparedMoneyBatch is not {} batch)return;
        var latest=cohort.GroupBy(r=>r.Field).Select(g=>g.Last()).ToArray();
        var paints=latest.Select(r=>_materialsSalePreviews.GetValueOrDefault((draft.Row,MaterialsGroupScalarCell(r.Field))))
            .ToArray();
        if(paints.Any(p=>p?.GroupDraft is null || p.Uncertain) || latest.Where((r,i)=>!ReferenceEquals(r,paints[i]!.GroupDraft!.Reservation)).Any())return;
        foreach(var paint in paints)
        {
            var owned=paint!.GroupDraft!;
            if(!owned.Row.PaintGroupScalarPrice(owned.Cell,paint.Token,display))return;
            paint.Batch=batch;
        }
        draft.Row.NotifySalePreview();
        QueueMaterialsAggregate();
    }

    private Action<PendingCellOutcome>? CompleteMaterialsGroupDraft(MaterialsGroupDraft? draft,MaterialsRow? display,string text,
        SqlWritePreparedCommand prepared,ISqlWriteAdapter[] cohort)
    {
        if(draft is null)return null;
        draft.Admitted=true; // The common preparation finally must not reject an accepted token.
        var slots=MaterialsGroupPaintCohort(draft);
        if(display?.PreparedMoneyBatch is {} batch && slots.Length==cohort.Length &&
            slots.Select((r,i)=>ReferenceEquals(r.Prepared?.Adapter,cohort[i])).All(own=>own) &&
            ReferenceEquals(draft.Reservation.Prepared,prepared) && MaterialsGroupPaintCurrent(draft,slots))
        {
            batch.NativeWriter=prepared;
            PaintMaterialsGroupCohort(draft,slots,display);
        }
        return outcome=>SettleMaterialsGroupDraft(draft,outcome);
    }

    private void SettleMaterialsGroupDraft(MaterialsGroupDraft draft,PendingCellOutcome outcome)
    {
        if(draft.Owner.Contract!=_contractId || draft.Owner.Nonce!=_scopedReadNonce ||
            !ReferenceEquals(draft.Owner.Snapshot,_materialsData))return;
        // Same pending-token outcome as the scalar quantity editor. A
        // promoted existing scalar keeps its original callback instead.
        draft.QuantitySettlement?.Invoke(outcome==PendingCellOutcome.Uncertain?PendingCellOutcome.Rejected:outcome);
        // A failed predecessor invalidates every joint amount even if its own
        // field token was replaced. Do not clear the successor's raw input;
        // its own reservation/ticket will receive the definitive outcome.
        if(outcome!=PendingCellOutcome.Confirmed)
        {
            var held=_materialsSalePreviews.Where(p=>ReferenceEquals(p.Key.Row,draft.Row) &&
                ReferenceEquals(p.Value.GroupDraft?.Burst,draft.Burst)).ToArray();
            if(held.Length==0)return; // A late outcome must not touch a different burst's view.
            foreach(var p in held)p.Value.Batch=null;
            draft.Row.InvalidateGroupScalarMoney();
            ResetMaterialsAggregate(restoreTiles:true);
        }
        if(draft.Owns())
        {
            if(outcome==PendingCellOutcome.Rejected)_materialsSalePreviews.Remove((draft.Row,draft.Cell));
            else {draft.Preview.Uncertain=outcome==PendingCellOutcome.Uncertain;draft.Preview.SettledAfter=++_materialsSalePreviewClock;}
            draft.Row.CompleteSalePreview(draft.Preview.Token,outcome);
        }
        else if(outcome!=PendingCellOutcome.Confirmed)draft.Row.NotifySalePreview();
        if(outcome!=PendingCellOutcome.Confirmed)QueueMaterialsAggregate();
    }

    private readonly Dictionary<(MaterialsRow Row, MaterialDisplayCell? Scalar), MaterialsSalePreview> _materialsSalePreviews = new();
    private long _materialsSalePreviewClock;

    private Action<PendingCellOutcome>? BeginMaterialsSalePreview(ScopedMaterialsEditor editor, string input)
    {
        var row = editor.Row;
        var plannedPurchase = editor.Field == "purchase_price";
        if ((!plannedPurchase && editor.Field is not ("price" or "work_cost" or "work_sell")) ||
            (plannedPurchase && (row.IsWork || row.HasFact ||
                row.Source is not { ParentId: null, Fact: null, Work: false } ||
                row.Source.IsAreaSummary && editor.FinancialPlan?.Derived is null)) ||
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

        // NULL returns the display to the planned price; an actual zero remains a real price.
        var text = PreparedMaterialUnitText(prepared.Intent.Changes[0].Desired.Value);
        if (text is not null && PreparedMaterialMoneyRow(editor.Row, editor.Ids, prepared, "cost_price") is { } display)
            return BeginMaterialsCellDisplay(editor, text, MaterialDisplayCell.Fact, display);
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
        if (editor.Row.IsSystemHeader || editor.SupplierBasis is not { } basis || !ReferenceEquals(basis, _scopedMaterialsSupplier) ||
            prepared.Adapter is not SqlProcurementFieldCommand { IsMaterialSupplier: true, Field: SqlProcurementField.Supplier }) return null;
        if (_materialsMode is "sup" or "sup_same") return BeginMaterialSupplierTree(prepared, editor.Ids);
        var ids = new HashSet<long>();
        foreach (var id in editor.Ids)
            if (!basis.Originals.TryGetValue(id, out var original) || !ids.Add(original.ProcurementId)) return null;
        var choices = prepared.Intent.Changes.Where(c => c.Target is { Entity: SqlWriteEntity.Procurement, Field: "supplier_id" }).ToArray();
        if (choices.Length != ids.Count || choices.Length == 0 ||
            choices.Any(c => !ids.Remove(c.Target.Id) || !c.Desired.Equals(choices[0].Desired))) return null;
        var text = PreparedSupplierName(prepared, choices[0].Desired.Value);
        return text is null ? null : BeginMaterialsCellDisplay(editor, text, MaterialDisplayCell.Supplier);
    }

    private static string? PreparedSupplierName(SqlWritePreparedCommand prepared, object? supplier) => supplier switch
    {
        null => "",
        long id => prepared.Intent.Expectations.SingleOrDefault(e =>
            e.Target is { Entity: SqlWriteEntity.Supplier, Field: "name" } && e.Target.Id == id)?.Expected.Value as string,
        _ => null
    };

    private Action<PendingCellOutcome>? BeginMaterialMarkupPreview(ScopedMaterialsEditor editor, SqlWritePreparedCommand prepared)
    {
        if (editor.Row.IsGroup || editor.Row.Source is not { ParentId: null, Work: false, IsAreaSummary: false } source ||
            prepared.Adapter is not SqlPurchasePriceKeyCommand || editor.Ids is not [var id] || source.Id != id)
            return null;
        var change = prepared.Intent.Changes.SingleOrDefault(c =>
            c.Target is { Entity: SqlWriteEntity.Position, Field: "price" } && c.Target.Id == id);
        if (change?.Desired.Value is not double price || price < 0d || price >= (double)decimal.MaxValue) return null;
        var display = PreparedMaterialMoneyRow(editor.Row, editor.Ids, prepared, "price");
        if (display is null) return null;
        return BeginMaterialsCellDisplay(editor, display.MarkupText, MaterialDisplayCell.Markup, display);
    }

    private Action<PendingCellOutcome>? BeginMaterialsPricePreview(ScopedMaterialsEditor editor, string text,
        bool cost = false, bool fact = false)
    {
        var row = editor.Row;
        return row.IsGroup || row.IsSub || row.IsSystemHeader ? null : BeginMaterialsCellDisplay(editor, text,
            fact ? MaterialDisplayCell.Fact : cost ? MaterialDisplayCell.Cost : MaterialDisplayCell.Sale);
    }

    private static bool IsMaterialsLiteralPairCommand(SqlWritePreparedCommand cmd, long id, string field) =>
        field is ("price" or "purchase_price") && cmd.Adapter is SqlPurchasePriceKeyCommand { IsIndependentLiteralPrice: true } number &&
        SqlPositionNumericPolicy.Column(number.Field) == field && cmd.Intent.Changes.All(c => c.Target.Id == id);

    // Check both the admitted witness and the mounted row before reserving a second lane. A generic
    // pending input, a different visit, an invalid cross-field margin or a retired snapshot must wait.
    private Func<Action<PendingCellOutcome>?>? PrepareMaterialsPricePair(ScopedMaterialsEditor editor, SqlWritePreparedCommand next,
        ScopedCellBurst burst, Func<bool> owns)
    {
        var row = editor.Row;
        if (next.Adapter is not SqlPurchasePriceKeyCommand number || row.Source is not {} source ||
            row.HasChildren || _materialsData is null || _materialsSalePreviews.ContainsKey((row, null))) return null;
        var field = SqlPositionNumericPolicy.Column(number.Field);
        var cell = field == "price" ? MaterialDisplayCell.Sale : MaterialDisplayCell.Cost;
        var other = cell == MaterialDisplayCell.Sale ? MaterialDisplayCell.Cost : MaterialDisplayCell.Sale;
        if (!IsMaterialsLiteralPairCommand(next, source.Id, field) || _materialsSalePreviews.ContainsKey((row, cell)) ||
            !_materialsSalePreviews.TryGetValue((row, other), out var active) || active.Batch?.Scalar != other ||
            active.Uncertain || active.Batch.NativeWriter is not {} prior || active.Visit != _materialsFeedVisit ||
            !ReferenceEquals(active.Snapshot, _materialsData) ||
            PreparedMaterialMoneyRow(row, [source.Id], next, field) is not { PreparedMoneyBatch: { } incoming } display) return null;
        incoming.Scalar = cell;
        incoming.NativeWriter = next;
        if (row.ComposeScalarPrice(active.Batch, incoming) is not {} combined) return null;
        SqlWritePreparedCommand[] commands = [prior, next];
        return () => owns() && CostPricePaintCurrent(burst, "materials", source.Id, commands) &&
            !active.Uncertain && ReferenceEquals(active, _materialsSalePreviews.GetValueOrDefault((row, other))) &&
            !_materialsSalePreviews.ContainsKey((row, null)) && !_materialsSalePreviews.ContainsKey((row, cell))
            ? BeginMaterialsCellDisplay(editor, cell == MaterialDisplayCell.Sale ? display.PriceText : display.CostText, cell, display, combined)
            : null;
    }

    private Action<PendingCellOutcome>? BeginMaterialsPreparedPreview(ScopedMaterialsEditor editor, string input,
        SqlWritePreparedCommand prepared, bool scalarPair = false)
    {
        if (editor.Field is "price" or "purchase_price" && PreparedMaterialMoneyRow(editor.Row, editor.Ids, prepared, editor.Field) is { } display)
        {
            var sale = editor.Field == "price";
            if (scalarPair && display.PreparedMoneyBatch is {} batch && editor.Row.Source is
                { ParentId: null, NativeProcurementId: null, Fact: null, Work: false, IsAreaSummary: false } scalarSource &&
                !editor.Row.HasChildren && IsMaterialsLiteralPairCommand(prepared, scalarSource.Id, editor.Field))
            {
                batch.Scalar = sale ? MaterialDisplayCell.Sale : MaterialDisplayCell.Cost;
                batch.NativeWriter = prepared;
            }
            return BeginMaterialsCellDisplay(editor, sale ? display.PriceText : display.CostText,
                sale ? MaterialDisplayCell.Sale : MaterialDisplayCell.Cost, display);
        }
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

    private Action<PendingCellOutcome>? BeginMaterialsCellDisplay(ScopedMaterialsEditor editor, string text, MaterialDisplayCell cell, MaterialsRow? markup = null, MaterialsRow? combined = null,bool queueAggregate=true)
    {
        var row = editor.Row;
        var owner = new MaterialPaintOwner(editor.Visit, editor.Contract, editor.Nonce, editor.Snapshot);
        if (!owner.Current(this) || row.IsSystemHeader || (row.IsGroup ? !row.MemberIds.Order().SequenceEqual(editor.Ids) :
            editor.Ids.Length != 1 || editor.Ids[0] != row.PositionId) || !GridSelectionScope.IsCurrentRow(MaterialsGrid, row)) return null;
        return PaintMaterialsCell(row, text, cell, owner, markup, combined,queueAggregate);
    }

    private readonly record struct MaterialPaintOwner(int Visit, int Contract, string? Nonce, CostMaterialsData? Snapshot)
    {
        internal bool SameVisit(EstimateView v) => Visit == v._materialsFeedVisit && Contract == v._contractId && Nonce == v._scopedReadNonce;
        internal bool Current(EstimateView v) => SameVisit(v) && Snapshot is not null && ReferenceEquals(Snapshot, v._materialsData) &&
            !v._detached && v._visibleEstimateMode == "materials" && v.MaterialsPanel.IsVisible;
    }

    private Action<PendingCellOutcome>? PaintMaterialsCell(MaterialsRow row, string text, MaterialDisplayCell cell,
        MaterialPaintOwner owner, MaterialsRow? markup = null, MaterialsRow? combined = null,bool queueAggregate=true,
        MaterialsSalePreview? exactRepeat=null)
    {
        if (!owner.Current(this)) return null;
        var scalar = markup?.PreparedMoneyBatch?.Scalar;
        var key = (row, scalar);
        var token = scalar is not null ? row.BeginScalarPrice(text, cell, markup!, combined) : row.BeginSalePreview(text, cell, markup);
        var wasFinancial = _materialsSalePreviews.TryGetValue(key, out var previous) && previous.Financial;
        var ownReplacement=wasFinancial && previous is {Uncertain:false,SupersededFinancial:false,Batch.RootReservation:{} prior} &&
            markup?.PreparedMoneyBatch?.RootReservation is {} incoming && previous.Visit==owner.Visit &&
            ReferenceEquals(previous.Snapshot,owner.Snapshot) &&
            ReferenceEquals(PreviousFinancialRootField(incoming.Previous,incoming.Field),prior);
        ownReplacement |= wasFinancial && cell==MaterialDisplayCell.Markup && exactRepeat is not null &&
            ReferenceEquals(previous,exactRepeat) && !exactRepeat.Uncertain && !exactRepeat.SupersededFinancial &&
            exactRepeat.Visit==owner.Visit && ReferenceEquals(exactRepeat.Snapshot,owner.Snapshot) &&
            exactRepeat.Batch?.NativeWriter?.Adapter is SqlPurchasePriceKeyCommand repeatPrior &&
            markup?.PreparedMoneyBatch?.NativeWriter?.Adapter is SqlPurchasePriceKeyCommand repeatNext &&
            repeatNext.FollowsProjectedEstimateNumber(repeatPrior);
        var preview = new MaterialsSalePreview(token, owner.Visit) { Snapshot = owner.Snapshot, Batch = markup?.PreparedMoneyBatch,
            SupersededFinancial = wasFinancial && !ownReplacement, Financial = wasFinancial || cell is MaterialDisplayCell.Sale or MaterialDisplayCell.Cost or
                MaterialDisplayCell.Fact or MaterialDisplayCell.Markup or MaterialDisplayCell.Quantity };
        _materialsSalePreviews[key] = preview;
        if (queueAggregate && (wasFinancial || preview.Financial)) QueueMaterialsAggregate();
        row.NotifySalePreview();
        // PropertyChanged may retire this grid or start a newer token.
        if (!_materialsSalePreviews.TryGetValue(key, out var shown) || !ReferenceEquals(shown, preview))
            return null;
        if (!owner.Current(this))
        {
            _materialsSalePreviews.Remove(key);
            row.CompleteSalePreview(token, PendingCellOutcome.Rejected);
            return null;
        }
        return outcome =>
        {
            // A navigation lease is display-only, but the original exact
            // token must still receive its own receipt after a return. A new
            // native snapshot/different token must never receive this outcome.
            if (owner.Contract!=_contractId || owner.Nonce!=_scopedReadNonce || !ReferenceEquals(owner.Snapshot,_materialsData) ||
                !_materialsSalePreviews.TryGetValue(key, out var current) || !ReferenceEquals(current, preview))
                return;
            if (outcome == PendingCellOutcome.Rejected) _materialsSalePreviews.Remove(key);
            else
            {
                preview.Uncertain = outcome == PendingCellOutcome.Uncertain;
                preview.SettledAfter = ++_materialsSalePreviewClock;
            }
            row.CompleteSalePreview(token, outcome);
            // A receipt confirms the command, not the reloaded contract total.
            // Keep the already painted, explicitly provisional amount until
            // native publication retires it together with the material tiles.
            if (queueAggregate && preview.Financial && outcome!=PendingCellOutcome.Confirmed)
            {
                // A dispatcher/background projection is too late here: an
                // unknown receipt may wait indefinitely on journal lookup.
                if (ReferenceEquals(owner.Snapshot, _materialsData)) ResetMaterialsAggregate(restoreTiles: true);
                QueueMaterialsAggregate();
            }
        };
    }

    private MaterialsRow? PreparedMaterialMoneyRow(MaterialsRow row, IReadOnlyList<long> ids, SqlWritePreparedCommand prepared, string field)
    {
        if (row.IsSystemHeader || ids.Count == 0 || (row.IsGroup ? !row.MemberIds.Order().SequenceEqual(ids) :
            ids.Count != 1 || ids[0] != row.PositionId)) return null;
        var sources = new Dictionary<long, CostMaterialsPosition>(ids.Count);
        foreach (var id in ids)
            if (!_materialsById.TryGetValue(id, out var source) || !sources.TryAdd(id, source) ||
                !row.IsGroup && !ReferenceEquals(row.Source, source)) return null;
        // This is the actual prepared native intent, not formatted input or a later SQL read.
        OrdinarySaleForecast? forecast=null;
        if (field is ("qty" or "price") && !row.IsGroup && !row.IsSub && !row.HasChildren &&
            _materialsData is {} data && _scopedMaterialsCursor is {IsPartial:false} floor &&
            _scopedCursor is {} owner && floor.IsSameCompletedCheckpoint(owner) &&
            ReferenceEquals(floor,_materialsFeedBasis) && _materialsFeedObserved?.IsSameCompletedCheckpoint(floor)==true &&
            row.Source is {} native && OrdinarySalePublication<CostMaterialsPosition>.OpeningPublicationFor(data,floor) is {} publication &&
            ReferenceEquals(publication.For(data,floor,native),row.OrdinarySaleDisplay))
            forecast=publication.Forecast(data,floor,native,prepared);
        var result = ProjectMaterialsMoney(prepared.Intent.Changes, field, sources, [row], prepared, forecast).GetValueOrDefault(row);
        if (!row.IsGroup && !row.IsSub && (!row.HasChildren || prepared.Adapter is SqlFinancialGraphCommand) && result?.PreparedMoneyBatch is { } batch &&
            field is "qty" or "price") batch.NativeWriter = prepared;
        return result;
    }

    private SqlServerCostSummary.MaterialPlanLeaf? _materialsPlanLeaf;

    // Freeze the unsigned plan before its first FIFO ticket. An eligible native
    // component can be folded, filtered or outside the viewport. No scan on click.
    private bool MaterialsPlanSeriesOriginReady(MaterialsRow root) =>
        _scopedCellBurst is null && OrdinaryEstimateMoneyOwner && _materialsData is { Locked: false } data &&
        _materialsKpContract == _contractId && ReferenceEquals(data, _materialsKpPublished) &&
        _materialsById.Count == data.Positions.Count && _materialsPlanLeaf is { } leaf && _materialsLabels.ContainsKey(leaf.Parent.SystemId) &&
        _scopedMaterialsCells is { } basis && _scopedMaterialsCursor is { IsPartial: false } cursor &&
        ReferenceEquals(cursor, _materialsFeedBasis) && _materialsFeedObserved is { } observed &&
        observed.IsCompletedContinuationOf(cursor) && observed.Version == cursor.Version &&
        _scopedCursor is { IsPartial: false } owner && cursor.Version == owner.Version &&
        _materialsFeedKinds?.Contains(SqlSchema32NoteCommand.CommandKind) == true &&
        MaterialsBurstScalarReady(root, "purchase_price") &&
        leaf.IsCurrent(root.PositionId, _materialsById, basis.Numbers, _contractId, cursor.ProtocolEpoch);

    // The ordinary plan may be written without an unsigned expectation on
    // a signed document. Only an already mounted, exact warm KP root can
    // freeze the stronger expectation before the FIRST plan ticket. The
    // actual next independent KP editor still proves its own native scope.
    private bool WarmOrdinaryMaterialPlanOriginReady(MaterialsRow root) =>
        (_scopedCellBurst is null && PreparedGroupMoneyReady ||
         _scopedCellBurst is {Accepted:[{Field:"work_price"} first]} burst &&
         HasMixedRootDraft(first,allowWaiting:true) && WarmSiblingInput(burst,"materials") is WarmInputPrefix prefix &&
         root.Source is {} native && WarmMaterialPlanPeer(burst,prefix,native)) &&
        OrdinaryEstimateMoneyOwner && _doc.CompanyId is null &&
        !_refreshing && _reloadCancellation is null && !_estimateProjectionPublishing &&
        _publishedEstimateRevision == _serverRevision && _materialsRevision == _serverRevision &&
        _materialsData is { Locked:false } data && MaterialsWarmNumericPublication(data) is not null &&
        _materialsById.Count == data.Positions.Count &&
        _scopedCursor is { IsPartial:false } owner && _scopedMaterialsCursor is { IsPartial:false } cursor &&
        cursor.IsSameCompletedCheckpoint(owner) && ReferenceEquals(cursor,_materialsFeedBasis) &&
        _materialsFeedObserved?.IsSameCompletedCheckpoint(cursor)==true &&
        (_scopedFeedCursor??owner).IsSameCompletedCheckpoint(owner) &&
        _scopedReadNonce is {} nonce && _materialsFeedKinds is {} kinds &&
        _scopedFeedKinds is {} kpKinds && kinds.SetEquals(kpKinds) && kinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind) &&
        _scopedEstimateIdentity is {Owner:{Schema32Fixture:true,Kind:"kp",Locked:false,CompanyId:null,
            AgreementId:null,BaseContractId:null,StageOf:null}} identity &&
        identity.Owner==_scopedStructureIdentity && identity.Owner.ObjectId==_objectId &&
        identity.Owner.ContractId==_contractId && identity.Owner.ProtocolEpoch==owner.ProtocolEpoch &&
        identity.Rows.GetValueOrDefault(root.PositionId) is {Parent:null,StageSource:null,SourceOwner:null,Outside:not true} &&
        HasPublishedIndependentLeaf(root.PositionId,owner,nonce) &&
        root.Source is {ParentId:null,NativeProcurementId:null,Fact:null,Work:false,IsAreaSummary:false,Supplier.Length:0} cost &&
        !root.HasChildren && !root.HasFact && !root.IsGroup && !root.IsSub && !root.IsSystemHeader &&
        _materialsById.TryGetValue(root.PositionId,out var retained) && ReferenceEquals(retained,cost) &&
        root.PositionId is >0 and <=int.MaxValue && _rowViewIndex is {} index && ReferenceEquals(index.Rows,_rows) &&
        index.MountedPosition((int)root.PositionId) is {IsVirtual:false,IsGroup:false,IsSystem:false,IsSub:false,
            IsAreaSummary:false,OutOfKp:false} target && _scopedCells is {} kp &&
        target.PreviewPurchaseText==target.PurchaseText &&
        target.PurchaseText==EstimateVisualPolicy.Money(target.Source.PurchasePrice) &&
        CanProjectIndependentLeaf(target.Source,"price",kp) && SameWarmMaterialPlanNative(owner.ProtocolEpoch,target.Source,cost) &&
        MaterialsBurstScalarReady(root,"purchase_price");

    private bool MaterialsComponentBurstReady(MaterialsRow row)
    {
        if (_materialsMode != "kp" || _visibleEstimateMode != "materials" || !MaterialsPanel.IsVisible ||
            !OrdinaryEstimateMoneyOwner || _materialsFilterDeferred || row.IsGroup || !row.IsSub || row.HasChildren ||
            row.Source is not { IsAreaSummary: false, Work: false, ParentId: long parent } leaf ||
            row.Parent?.Source is not { ParentId: null, IsAreaSummary: false, Work: false } root ||
            row.PositionId != leaf.Id || root.Id != parent || root.SystemId != leaf.SystemId ||
            !_materialsById.TryGetValue(leaf.Id, out var shown) || !ReferenceEquals(shown, leaf) ||
            !_materialsById.TryGetValue(parent, out var shownRoot) || !ReferenceEquals(shownRoot, root) ||
            _scopedCursor is not { IsPartial: false } owner || _scopedMaterialsCursor is not { IsPartial: false } cursor ||
            !ReferenceEquals(cursor, _materialsFeedBasis) || !cursor.IsCompletedContinuationOf(owner) || cursor.Version != owner.Version ||
            _materialsFeedObserved is not { } observed || !observed.IsCompletedContinuationOf(cursor) || observed.Version != cursor.Version ||
            _scopedMaterialsCells is not { } basis || !basis.Numbers.TryGetValue((leaf.Id, "qty"), out var cell) ||
            cell.Identity is not { ComponentNumeric: true, StageSourceId: null } || cell.Identity.ParentId != parent ||
            cell.Identity.ProtocolEpoch != cursor.ProtocolEpoch || cell.ContractId != _contractId || cell.FormulaEvidence.Value is not null ||
            _materialsFeedKinds?.Contains(SqlSchema32NoteCommand.CommandKind) != true ||
            _materialsFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind) != true) return false;
        if (_scopedCellBurst is not { } burst) return ScopedEstimateReady(_estimate!);
        if (!ScopedCellBurstCurrent(burst, "materials") || burst.Accepted.Count is < 1 or >= SqlWriteQueueMode.MaxPendingCommands) return false;
        if (burst.Accepted is [var first] && first.Field is ("price" or "purchase_price"))
            return first.Id != leaf.Id && first.Id != parent && first.ConfirmedReceipt is null &&
                first.PricePreview is not null && burst.Pending.Contains((first.Id,first.Field)) &&
                MaterialsRootPricePaintCurrent(first);
        foreach (var prior in burst.Accepted)
        {
            if (prior.ConfirmedReceipt is not null || prior.PricePreview is null || !burst.Pending.Contains((prior.Id, "qty")) ||
                prior.Command.Adapter is not SqlPurchasePriceKeyCommand number || SqlServerCostSummary.LiteralMaterialComponent(number) is not { } key ||
                key.Child == leaf.Id || key.Parent == parent || key.Parent == leaf.Id || key.Child == parent) return false;
        }
        // Keep the established pair path. Further edits need every predecessor’s actual unretired
        // before/after, not merely its numeric ID in the pending FIFO.
        if (burst.Accepted.Count == 1) return true;
        return MaterialsComponentPaintsCurrent(burst);
    }

    private static bool ContainsMaterialComponent(ScopedCellBurst burst) => burst.Accepted.Any(a =>
        a.Command.Adapter is SqlPurchasePriceKeyCommand number && SqlServerCostSummary.LiteralMaterialComponent(number) is not null);

    private bool MaterialsMixedRootPriceSourceReady(ScopedCellBurst burst, MaterialsRow row) =>
        OrdinaryEstimateMoneyOwner && ScopedCellBurstCurrent(burst,"materials") && burst.Accepted is [var first] &&
        first.ConfirmedReceipt is null && first.PricePreview is not null && burst.Pending.Contains((first.Id,"qty")) &&
        first.Command.Adapter is SqlPurchasePriceKeyCommand number && SqlServerCostSummary.LiteralMaterialComponent(number) is { } part &&
        row.PositionId != part.Child && row.PositionId != part.Parent && !row.IsSub && !row.HasChildren &&
        _scopedCursor is { IsPartial:false } owner && _scopedMaterialsCursor is { IsPartial:false } cursor &&
        ReferenceEquals(cursor,_materialsFeedBasis) && cursor.IsCompletedContinuationOf(owner) && cursor.Version == owner.Version &&
        _materialsFeedObserved is { } observed && observed.IsCompletedContinuationOf(cursor) && observed.Version == cursor.Version &&
        MaterialsComponentPaintsCurrent(burst);

    // Scalar price and component quantity require the same unretired local paint,
    // command, native preimage and displayed snapshot before amounts may compose.
    private bool CurrentMaterialMoneyPair(MaterialsSalePreview paint, MaterialsRow row, ScopedCellInput prior,
        out CostMaterialsPosition shown, out CostMaterialsPosition after, bool displayOnly=false)
    {
        shown = after = null!;
        return row.PositionId == prior.Id && (displayOnly || paint.SettledAfter == long.MaxValue && paint.Visit == _materialsFeedVisit) &&
            !paint.Uncertain && paint.Financial && !paint.SupersededFinancial &&
            ReferenceEquals(paint.Snapshot, _materialsData) && paint.Batch is { NativeWriter: { } writer } batch &&
            ReferenceEquals(writer, prior.Command) && ReferenceEquals(batch.Inputs, writer.Intent.Changes) &&
            batch.Before.Count == 1 && batch.After.Count == 1 && batch.Before.TryGetValue(prior.Id, out var original) &&
            batch.After.TryGetValue(prior.Id, out after!) && _materialsById.TryGetValue(prior.Id, out shown!) &&
            ReferenceEquals(original, shown) && ReferenceEquals(row.Source, shown);
    }

    // A native root price can already own the FIFO before the user opens a component.
    // The slot alone doesn't prove the monetary predecessor: require the actual mounted,
    // unretired price postimage of exactly that unsigned writer and that snapshot.
    private bool MaterialsRootPricePaintCurrent(ScopedCellInput prior)
    {
        if (_materialsSalePreviews.Count != 1 || prior.Command.Adapter is not SqlPurchasePriceKeyCommand number ||
            SqlPositionNumericPolicy.Column(number.Field) != prior.Field || !SqlServerCostSummary.UnsignedMaterialOwner(prior.Command, _contractId)) return false;
        var scalar = prior.Field == "price" ? MaterialDisplayCell.Sale : MaterialDisplayCell.Cost;
        var (display, paint) = _materialsSalePreviews.Single();
        return display.Scalar == scalar && !display.Row.HasChildren && paint.Batch?.Scalar == scalar &&
            CurrentMaterialMoneyPair(paint, display.Row, prior, out var shown, out var after) &&
            SqlServerCostSummary.MatchesRootPriceSnapshot(prior.Command,shown,after);
    }

    private bool MaterialsComponentPaintsCurrent(ScopedCellBurst burst)
    {
        if (_materialsSalePreviews.Count != burst.Accepted.Count) return false;
        var sources = new Dictionary<long, ScopedCellInput>(burst.Accepted.Count);
        foreach (var prior in burst.Accepted) if (!sources.TryAdd(prior.Id, prior)) return false;
        foreach (var (display, paint) in _materialsSalePreviews)
        {
            if (display.Scalar is not null || !sources.Remove(display.Row.PositionId, out var prior) ||
                paint.Batch?.DirectComponent is not { } pair || pair.Child != prior.Id ||
                !CurrentMaterialMoneyPair(paint, display.Row, prior, out var current, out var after) ||
                !_materialsById.TryGetValue(pair.Parent, out var shownParent) || !ReferenceEquals(display.Row.Parent?.Source, shownParent) ||
                !SqlServerCostSummary.MatchesComponentSnapshot(prior.Command, current, after))
                return false;
        }
        return true;
    }

    private void InvalidateMaterialsComponentBurstMoney(ScopedCellBurst burst)
    {
        if (_visibleEstimateMode == "materials" && burst.CostTabOwner is not null &&
            ContainsMaterialComponent(burst))
            ResetMaterialsAggregate(restoreTiles: true);
    }

    private bool MaterialsComponentIntentReady(MaterialsRow row, SqlWritePreparedCommand prepared) =>
        prepared.Adapter is SqlPurchasePriceKeyCommand number && SqlServerCostSummary.LiteralMaterialComponent(number) is { } key &&
        key.Child == row.PositionId && key.Parent == row.Source?.ParentId &&
        (_scopedCellBurst is null || (_scopedCellBurst.Accepted switch
        {
            [var first] => SqlServerCostSummary.IndependentMaterialComponents(first.Command, prepared) ||
                first.Field is ("price" or "purchase_price") && row.Source is { } child && SqlServerCostSummary.MatchesComponentSnapshot(prepared,child) &&
                SqlServerCostSummary.IndependentMaterialComponentPrice(prepared,first.Command),
            var earlier when earlier.Count is >= 2 and < SqlWriteQueueMode.MaxPendingCommands =>
                row.Source is { } source && SqlServerCostSummary.MatchesComponentSnapshot(prepared, source) &&
                SqlServerCostSummary.IndependentMaterialFamilies([..earlier.Select(a => a.Command), prepared]),
            _ => false
        }));

    // The full estimate Snapshot normally has no component quantity originals. Request only
    // these exact confirmed children; VerifyScopedFinancialReadback still checks each receipt.
    private long[]? MaterialsComponentReadbackIds(IEnumerable<(ISqlWriteAdapter Adapter, SqlWriteReceipt Receipt)> receipts) =>
        SqlServerCostSummary.MaterialComponentReceiptIds(receipts,
            _scopedCellBurst is { Accepted.Count: >= 2 and <= SqlWriteQueueMode.MaxPendingCommands } burst &&
            ContainsMaterialComponent(burst) ? burst.Accepted.Select(a => a.Command).ToArray() : null);

    // Only the same ordinary physical quantity may reopen its live literal
    // token. All earlier entries must be this exact own predecessor chain.
    private ScopedCellInput? RepeatMaterialQuantity(ScopedCellBurst burst,MaterialsRow row,string field,bool readingOwn=false,bool fullPrefix=false)
    {
        if(field!="qty" || burst.GroupLane is not null || _scopedEstimateIdentity is not {} identity ||
            !OrdinaryMixedRootLane(burst,identity,"materials") || !ScopedCellBurstCurrent(burst,"materials",readingOwn:readingOwn) ||
            burst.Accepted.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands ||
            !fullPrefix && burst.Accepted.Count==SqlWriteQueueMode.MaxPendingCommands ||
            row is not {IsGroup:false,IsSub:false,HasChildren:false,Source:{ParentId:null,NativeProcurementId:null,Fact:null,Work:false,IsAreaSummary:false} source} ||
            row.PositionId!=source.Id || _scopedMaterialsCells?.Numbers.TryGetValue((source.Id,field),out var original)!=true ||
            !ProtectedOrdinaryCostQuantity(original,"materials") || original.FormulaEvidence.Value is not null ||
            readingOwn && !ExactDirectCostQuantityReceipts(burst))return null;
        SqlPurchasePriceKeyCommand? prior=null;
        ScopedCellInput? priorEntry=null;
        foreach(var entry in burst.Accepted)
        {
            if(entry.Id!=source.Id || entry.Field!=field || entry.PricePreview is null || !PendingOrConfirmedPrice(entry) ||
                !ScopedQueueIntentCurrent(entry.Command,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch) ||
                entry.Command.Adapter is not SqlPurchasePriceKeyCommand number || number.ProjectLiteralEstimateNumber() is not {} projected ||
                !SqlPlainPositionRead.SameIdentity(original.Identity,projected.Identity) ||
                (prior is null ? !number.Intent.Changes[1].Expected.Equals(original.Value) :
                    !ReferenceEquals(priorEntry?.NumericSuccessor,entry) || !number.FollowsProjectedEstimateNumber(prior)))return null;
            prior=number;priorEntry=entry;
        }
        var tail=burst.Accepted[^1];
        if(prior?.ProjectLiteralEstimateNumber() is not {} latest ||
            _materialsSalePreviews.GetValueOrDefault((row,null)) is not {} paint ||
            paint.Uncertain || paint.SupersededFinancial || paint.Visit!=_materialsFeedVisit ||
            !ReferenceEquals(paint.Snapshot,_materialsData) || paint.Batch is not {NativeWriter:{} writer} batch || !ReferenceEquals(writer,tail.Command) ||
            batch.Before.Count!=1 || batch.After.Count!=1 || !ReferenceEquals(batch.Before.GetValueOrDefault(source.Id),source) ||
            batch.After.GetValueOrDefault(source.Id) is not {} after || latest.Value.Value is not double qty || after.Qty!=Money.FromDouble(qty) ||
            !row.OwnsQuantityMoneyToken(paint.Token,paint.SettledAfter!=long.MaxValue) ||
            !QuantityPreviews.TryGetValue(row,out var slot) || !_costTabPreviews.TryGetValue(slot,out var quantity) ||
            !slot.OwnsPaint(quantity.Edit,quantity.Settled))return null;
        tail.ProjectedNumber??=latest;
        return tail;
    }

    private Func<Action<PendingCellOutcome>?>? PrepareMaterialQuantityRepeat(ScopedMaterialsEditor editor,ScopedCellBurst burst,
        SqlWritePreparedCommand next,Func<bool> owns)
    {
        var row=editor.Row;
        if(editor.RepeatQuantity is not {} prior || !ReferenceEquals(prior,RepeatMaterialQuantity(burst,row,"qty")) ||
            row.Source is not {} source || !owns() || prior.Command.Adapter is not SqlPurchasePriceKeyCommand previous ||
            next.Adapter is not SqlPurchasePriceKeyCommand number || !number.FollowsProjectedEstimateNumber(previous) ||
            _materialsSalePreviews.GetValueOrDefault((row,null)) is not {} previousPaint)return null;
        var first=burst.Accepted[0].Command.Intent.Changes;
        var scalar=next.Intent.Changes[1];
        // The display is a folded preimage/postimage, never a new write. The
        // actual immutable commands stay in their FIFO and keep their CAS.
        SqlWriteChange[] changes=[first[0],new(scalar.Target,first[1].Expected,scalar.Desired)];
        var writers=burst.Accepted.Select(a=>a.Command).Append(next).ToArray();
        OrdinarySaleForecast? forecast=null;
        if(_materialsData is {} data && _scopedMaterialsCursor is {IsPartial:false} floor &&
            OrdinarySalePublication<CostMaterialsPosition>.OpeningPublicationFor(data,floor) is {} publication &&
            ReferenceEquals(publication.For(data,floor,source),row.OrdinarySaleDisplay))
            forecast=publication.Forecast(data,floor,source,writers);
        var display=ProjectMaterialsMoney(changes,"qty",new Dictionary<long,CostMaterialsPosition>{{source.Id,source}},[row],ordinaryForecast:forecast)
            .GetValueOrDefault(row) ?? ProjectFinancialRootMaterialMoney(changes,"qty",source,row);
        var text=MaterialsMerge.PreparedCellText(next.Intent.Changes,[source.Id],"qty");
        if(display?.PreparedMoneyBatch is not {} batch || text is null)return null;
        batch.NativeWriter=next;
        var owner=new MaterialPaintOwner(_materialsFeedVisit,_contractId,_scopedReadNonce,_materialsData);
        return ()=>
        {
            if(!owns() || !CostPricePaintCurrent(burst,"materials",source.Id,writers) ||
                !ReferenceEquals(previousPaint,_materialsSalePreviews.GetValueOrDefault((row,null))))return null;
            var money=PaintMaterialsCell(row,display.MarkupText,MaterialDisplayCell.Markup,owner,display,exactRepeat:previousPaint);
            if(money is null)return null;
            var quantity=BeginCostTabIdentityPreview(row,"qty",text);
            return outcome=>{quantity(outcome);money(outcome);};
        };
    }

    private Action<PendingCellOutcome>? BeginMaterialQuantityMoney(MaterialsRow row, IReadOnlyList<long> ids, SqlWritePreparedCommand prepared)
    {
        if (PreparedMaterialMoneyRow(row, ids, prepared, "qty") is not { } display) return null;
        if (display.PreparedMoneyBatch is { } batch && row.IsSub && !row.HasChildren &&
            row.Source is { ParentId: long parent, IsAreaSummary: false, Work: false } child &&
            row.Parent?.Source is { ParentId: null, IsAreaSummary: false, Work: false } root &&
            root.Id == parent && root.SystemId == child.SystemId && ids is [var id] && id == child.Id &&
            prepared.Adapter is SqlPurchasePriceKeyCommand number && ReferenceEquals(prepared.Intent, number.Intent) &&
            SqlServerCostSummary.MaterialComponentOwner(number) is { } pair && pair.Child == child.Id && pair.Parent == parent)
        {
            batch.DirectComponent = pair;
            batch.NativeWriter = prepared;
        }
        var owner = new MaterialPaintOwner(_materialsFeedVisit, _contractId, _scopedReadNonce, _materialsData);
        return PaintMaterialsCell(row, display.MarkupText, MaterialDisplayCell.Markup, owner, display);
    }

    // Build display-only values on the same worker as the prepared financial command. Skipped
    // inputs remain original; group rounding, actual-vs-plan and effective markup use the normal renderer.
    internal static IReadOnlyDictionary<MaterialsRow, MaterialsRow> ProjectMaterialsMoney(
        IReadOnlyList<SqlWriteChange> changes, string column, IReadOnlyDictionary<long, CostMaterialsPosition> sources,
        IReadOnlyList<MaterialsRow> displayed, SqlWritePreparedCommand? writer = null, OrdinarySaleForecast? ordinaryForecast=null,
        bool wholePriceGroup=false)
    {
        var result = new Dictionary<MaterialsRow, MaterialsRow>();
        if (column is not ("qty" or "price" or "purchase_price" or "cost_price")) return result;
        var linked=writer?.Adapter is SqlFinancialGraphCommand graph && ReferenceEquals(writer.Intent,graph.Intent) &&
            ReferenceEquals(changes,writer.Intent.Changes) ? graph.LinkedParentChanges(sources.Keys.ToArray()) : null;
        var localChanges=linked??changes;
        var projected = new Dictionary<long, CostMaterialsPosition>();
        var modified = new HashSet<long>();
        var matched = new HashSet<long>();
        var groupMatched = wholePriceGroup ? new HashSet<(long,string)>() : null;
        var groupFormulaMatched = wholePriceGroup ? new HashSet<(long,string)>() : null;
        var groupFields = wholePriceGroup ? new HashSet<string>() : null;
        var complete = true;
        Dictionary<long, CostMaterialsPosition>? invoices = null;
        static bool Decode(object? raw, out decimal? value)
        {
            value = null;
            if (raw is null) return true;
            if (raw is not double d || !double.IsFinite(d) || Math.Abs(d) >= (double)decimal.MaxValue) return false;
            value = Money.FromDouble(d); return true;
        }
        foreach (var c in localChanges)
        {
            var key = c.Target.Field;
            CostMaterialsPosition? source;
            if (c.Target.Entity == SqlWriteEntity.Position && key is ("qty" or "price" or "purchase_price"))
            {
                if (!sources.TryGetValue(c.Target.Id, out source)) { complete &= c.Expected.Equals(c.Desired); continue; }
            }
            else if (c.Target.Entity == SqlWriteEntity.Procurement && key == "cost_price")
            {
                if (invoices is null)
                {
                    invoices = new();
                    foreach (var item in sources.Values)
                        if (item.NativeProcurementId is long buy && !invoices.TryAdd(buy, item)) return result;
                }
                if (!invoices.TryGetValue(c.Target.Id, out source)) { complete &= c.Expected.Equals(c.Desired); continue; }
            }
            else
            {
                if(groupFormulaMatched is not null)
                {
                    // The ordered actual writer net (or the same canonical
                    // provisional reservation policy) owns both exact keys.
                    // Require one matching logical key per selected scalar.
                    if(c.Target.Entity!=SqlWriteEntity.Position || key is not ("formula_price" or "formula_purchase_price") ||
                        !sources.ContainsKey(c.Target.Id) || !groupFormulaMatched.Add((c.Target.Id,key[8..])))return result;
                    continue;
                }
                // A formula accompanies its numeric postimage. Other changed amounts (transport,
                // discount, linked positions etc.) are not evidence for the full Materials total.
                complete &= c.Expected.Equals(c.Desired) || c.Target.Entity == SqlWriteEntity.Position &&
                    sources.ContainsKey(c.Target.Id) && (key == "formula_" + column || key == "formulas" &&
                        (column == SqlServerCostSummary.IsolatedGraphMoneyField(writer, changes, c.Target.Id) ||
                        linked is not null && linked.Any(v=>v.Target.Id==c.Target.Id && v.Target.Field==column)));
                continue;
            }
            if (wholePriceGroup && (key is not ("price" or "purchase_price") ||
                key=="purchase_price" && source.Fact is not null ||
                source.NativeCostValues is {} costs && !costs.MatchesBefore(key,c.Expected)) ||
                source.NativeReadValues is {} raw && !raw.MatchesSaleBefore(key,c.Expected) ||
                !Decode(c.Expected.Value, out var before) || !Decode(c.Desired.Value, out var value)) return result;
            var oldMatches = key switch { "qty" => source.Qty == (before ?? 0m), "price" => source.Price == (before ?? 0m),
                "purchase_price" => source.Plan == before, _ => source.Fact == before };
            if (!oldMatches || key == column && !matched.Add(source.Id) ||
                groupMatched is not null && !groupMatched.Add((source.Id,key))) return result;
            groupFields?.Add(key);
            var p = projected.GetValueOrDefault(source.Id) ?? source;
            var next = key switch { "qty" => p with { Qty = value ?? 0m }, "price" => p with { Price = value ?? 0m },
                "purchase_price" => p with { Plan = value }, _ => p with { Fact = value } };
            projected[source.Id] = next;
            // Equal six-decimal records can still be unequal native operands.
            if (source != next || key==column && ordinaryForecast is {} rawSale &&
                rawSale.Source.PositionId==source.Id && !c.Expected.Equals(c.Desired)) modified.Add(source.Id);
        }
        if ((!wholePriceGroup && modified.Count == 0) || sources.Count != matched.Count ||
            groupMatched is not null && (groupMatched.Count != sources.Count * groupFields!.Count ||
                !groupMatched.SetEquals(groupFormulaMatched!))) return result;
        // A preview cannot cancel an otherwise valid SQL operation on a rendering overflow.
        try
        {
            Dictionary<long, string> labels = [];
            foreach (var row in displayed)
            {
                if (row.IsSystemHeader) continue;
                if (row.IsGroup)
                {
                    if ((wholePriceGroup || row.MemberIds.Any(modified.Contains)) && row.MemberIds.All(projected.ContainsKey))
                        result[row] = MaterialsMergedHeader(row.MemberIds.Select(id => projected[id]).ToArray(), labels, parent: null);
                }
                else if (wholePriceGroup && projected.ContainsKey(row.PositionId) || modified.Contains(row.PositionId))
                    result[row] = MaterialsPositionRow(projected[row.PositionId], "", ordinaryForecast:
                        ordinaryForecast is {} rawSale && rawSale.Source.PositionId==row.PositionId ? rawSale : null);
            }
        }
        catch (OverflowException) { result.Clear(); }
        if (complete && result.Count != 0)
        {
            var batch = new MaterialMoneyBatch(sources, projected) { Inputs = changes, NativeWriter=linked is not null?writer:null };
            foreach (var shown in result.Values) shown.PreparedMoneyBatch = batch;
        }
        return result;
    }

    // Menu operations use the same per-row tokens as inline edits. Validate the entire prepared
    // target set before showing anything, including members hidden by a collapsed group.
    private async Task SubmitMaterialsMenuEditAsync(SqlWritePreparedCommand prepared, long[] ids, string caption, string field,
        string input, Func<bool>? ownerBeforeAdmission = null, IReadOnlyDictionary<MaterialsRow, MaterialsRow>? markup = null,
        Action? displayAccepted = null)
    {
        var owner = new MaterialPaintOwner(_materialsFeedVisit, _contractId, _scopedReadNonce, _materialsData);
        var grid = MaterialsGrid;
        var items = grid.ItemsSource;
        var mode = _materialsMode;
        List<Action<PendingCellOutcome>>? settle = null;
        bool Current() => owner.Current(this) && mode == _materialsMode && ReferenceEquals(grid, MaterialsGrid) &&
            ReferenceEquals(items, grid.ItemsSource);
        var clearMoney = markup is null && field is ("price" or "purchase_price" or "cost_price");
        if (clearMoney && Current())
        {
            var sources = new Dictionary<long, CostMaterialsPosition>(ids.Length);
            foreach (var id in ids)
                if (_materialsById.TryGetValue(id, out var p)) sources.TryAdd(id, p);
            if (sources.Count == ids.Length)
            {
                var shown = grid.Items.OfType<MaterialsRow>().ToArray();
                var projected = await Task.Run(() => ProjectMaterialsMoney(prepared.Intent.Changes, field, sources, shown,prepared));
                if (projected.Count != 0) markup = projected;
            }
        }
        void Paint()
        {
            if (!Current()) return;
            if (markup is not null)
            {
                settle = new(markup.Count);
                foreach (var row in grid.Items.OfType<MaterialsRow>().Where(markup.ContainsKey).ToArray())
                {
                    if (!Current()) break;
                    var next = markup[row];
                    if (PaintMaterialsCell(row, next.MarkupText, MaterialDisplayCell.Markup, owner, next) is { } finish)
                        settle.Add(finish);
                }
                return;
            }
            var targets = ids.ToHashSet();
            var physical = targets;
            if (field == "supplier" && mode is ("sup" or "sup_same"))
            {
                if (BeginMaterialSupplierTree(prepared, ids) is { } finish) { settle = [finish]; return; }
                if (prepared.Adapter is SqlProcurementFieldCommand) return; // a typed new name may still have a text-only preview
            }
            var creation = field == "supplier" && prepared.Adapter is SqlMaterialSupplierCreateCommand;
            var procurement = !creation && field is ("cost_price" or "supplier");
            if (procurement)
            {
                physical = new();
                foreach (var id in targets)
                    if (!_materialsById.TryGetValue(id, out var p) || p.NativeProcurementId is not long buy || !physical.Add(buy)) return;
            }
            var key = field == "supplier" ? "supplier_id" : field;
            var entity = procurement ? SqlWriteEntity.Procurement : SqlWriteEntity.Position;
            var changes = prepared.Intent.Changes.Where(c => c.Target.Entity == entity && (creation
                ? c.Target.Field is "material_supplier_creation" or "material_supplier_reassignment"
                : c.Target.Field == key)).ToArray();
            if (changes.Length == 0 || changes.Length != physical.Count || !physical.SetEquals(changes.Select(c => c.Target.Id))) return;
            var cell = field switch
            {
                "cost_color" when changes.All(c => Equals(c.Desired.Value, input)) => MaterialDisplayCell.Color,
                "cost_note" when changes.All(c => c.Desired.Value is null or "") => MaterialDisplayCell.Note,
                "price" when changes.All(c => c.Desired.Value is null or 0d) => MaterialDisplayCell.Sale,
                "purchase_price" when changes.All(c => c.Desired.Value is null) => MaterialDisplayCell.Cost,
                "cost_price" when changes.All(c => c.Desired.Value is null) => MaterialDisplayCell.Fact,
                "supplier" when changes.All(c => c.Desired.Equals(changes[0].Desired)) => MaterialDisplayCell.Supplier,
                _ => (MaterialDisplayCell?)null
            };
            if (cell is null) return;
            var request = creation ? changes[0].Desired.Value as string : null;
            if (request is not null) cell = MaterialDisplayCell.SupplierRequest;
            else if (creation && (changes[0].Desired.Value is not long || mode is not ("kp" or "same"))) return;
            var supplier = request ?? (cell == MaterialDisplayCell.Supplier ? PreparedSupplierName(prepared, changes[0].Desired.Value) : "");
            if (supplier is null) return;
            var normalColor = cell == MaterialDisplayCell.Color ? GmcSmeta.Core.Domain.RowColorPalette.Background(input) : "";
            var groupColor = cell == MaterialDisplayCell.Color ? GmcSmeta.Core.Domain.RowColorPalette.Background(input, "#E8F0FE") : "";
            var saleZero = cell == MaterialDisplayCell.Sale ? MatMoney(0m) : "";
            // Scan this publication once. Never call Grid.Items.IndexOf for each member.
            var rows = grid.Items.OfType<MaterialsRow>().Where(r => !r.IsSystemHeader && (r.IsGroup
                ? r.MemberIds.Length != 0 && r.MemberIds.All(targets.Contains) : targets.Contains(r.PositionId))).ToArray();
            settle = new(rows.Length);
            foreach (var row in rows)
            {
                if (!Current()) break;
                if (cell == MaterialDisplayCell.Cost && (row.IsGroup ? row.MemberIds.Any(id =>
                    !_materialsById.TryGetValue(id, out var p) || p.Fact.HasValue) : row.HasFact)) continue;
                if (cell == MaterialDisplayCell.Fact && row.IsGroup || cell == MaterialDisplayCell.Sale && row.IsSub) continue;
                var text = cell switch
                {
                    MaterialDisplayCell.Color => row.IsGroup ? groupColor : normalColor,
                    MaterialDisplayCell.Cost when !row.IsGroup && !row.IsSub => MissingMaterialPurchaseText(row.Price),
                    MaterialDisplayCell.Sale => saleZero,
                    MaterialDisplayCell.Supplier or MaterialDisplayCell.SupplierRequest => supplier,
                    _ => ""
                };
                if (PaintMaterialsCell(row, text, cell.Value, owner) is { } finish) settle.Add(finish);
            }
        }
        await SubmitScopedCellAsync(prepared, ids, caption, field, input, clearMoney
            ? () => Current() && (ownerBeforeAdmission?.Invoke() ?? true) : ownerBeforeAdmission,
            cellOutcome: result => { if (settle is not null) foreach (var finish in settle) finish(result); },
            displayAccepted: () => { displayAccepted?.Invoke(); Paint(); });
    }

    // Only a new authoritative read started after a known SQL outcome may
    // remove that preview. The token comparison also fences re-entrant callbacks.
    private long CaptureMaterialsSalePreviewReadback() =>
        _materialsSalePreviews.Count != 0 && _scopedUnresolved is null &&
        !_scopedWritePending && Volatile.Read(ref _pendingWrites) == 0 ? _materialsSalePreviewClock : 0;

    private void SettleMaterialsSalePreviews(long readback)
    {
        if (_materialsAggregatePainted || _materialsSalePreviews.Count != 0) QueueMaterialsAggregate();
        if (readback == 0 || _scopedUnresolved is not null || _scopedWritePending ||
            Volatile.Read(ref _pendingWrites) != 0) return;
        foreach (var (key, preview) in _materialsSalePreviews.ToArray())
            if (preview.Visit == _materialsFeedVisit && preview.SettledAfter <= readback &&
                _materialsSalePreviews.TryGetValue(key, out var current) && ReferenceEquals(current, preview))
            {
                _materialsSalePreviews.Remove(key);
                key.Row.CompleteSalePreview(preview.Token, PendingCellOutcome.Rejected);
            }
    }

    private void ClearMaterialsSalePreviews()
    {
        if (_acceptedCellTab is { Mode: "materials" } tab) tab.RetireSharedPrice();
        ResetMaterialsAggregate(restoreTiles: true);
        if (_materialsSalePreviews.Count == 0) return;
        var entries = _materialsSalePreviews.ToArray();
        _materialsSalePreviews.Clear();
        foreach (var (key, preview) in entries)
            key.Row.CompleteSalePreview(preview.Token, PendingCellOutcome.Rejected);
    }
}
