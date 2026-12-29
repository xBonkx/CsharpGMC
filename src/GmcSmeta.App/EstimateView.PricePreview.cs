using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private EditableEstimateRow? _scopedGroupPricePreview;
    private readonly HashSet<EditableEstimateRow> _scopedEstimateGroupPreviewRows = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<EditableEstimateRow> _scopedColorPreviewRows = new(ReferenceEqualityComparer.Instance);

    // A formatted row is not the original SQL FLOAT. Only open a native literal for an
    // admitted scalar when this tab and КП own the same exact cell at the same checkpoint.
    private void OpenCostLiteral(DataGridPreparingCellForEditEventArgs e, ScopedCells? cells,
        SqlWriteFeedCursor floor, long id, long system, SqlPositionNumericField field, string? shown,
        Func<decimal,string> display, Action<string> remember,ScopedFinancialBasis? companyBasis=null)
    {
        var key=(id,SqlPositionNumericPolicy.Column(field));
        bool companyQuantity=companyBasis is not null && field==SqlPositionNumericField.Quantity;
        bool companyQueue=companyQuantity && _scopedCellBurst is {CompanyRows:not null};
        if (!OrdinaryEstimateMoneyOwner || _serverConflict ||
            (!companyQueue && (_scopedWritePending || _scopedCellBurst is not null || _saveAwaitingReadback)) ||
            floor.IsPartial || _scopedCursor is not {} owner || floor.Version!=owner.Version || !floor.IsCompletedContinuationOf(owner)) return;
        string? literal;
        if(_doc.CompanyId is >0)
        {
            if(companyBasis is null || !FinancialBasisCurrent(companyBasis,floor) ||
                _scopedEstimateFinancial is not { } parent || !FinancialBasisCurrent(parent,owner) ||
                !ReferenceEquals(_scopedIdentityCursor,owner) || _scopedEstimateIdentity is not {} identity ||
                companyBasis.Original.Identity.ObjectId!=_objectId || companyBasis.Original.FixtureNonce!=_scopedReadNonce ||
                companyQuantity && !CompanyQuantityAvailable(id,_visibleEstimateMode)) return;
            literal=SqlScopedNumericCell.ExactCompanyEditorLiteral(companyBasis.Original,parent.Original,identity,id,system,field,shown,display);
        }
        else
        {
            if(_doc.CompanyId is not null || companyBasis is not null || cells?.Numbers.GetValueOrDefault(key) is not {} cell ||
                cell.Identity is not {Schema32Fixture:true,ParentId:null,StageSourceId:null,ComponentNumeric:false} ||
                cell.ContractId!=_contractId || cell.Identity.ObjectId!=_objectId || cell.Identity.SystemId!=system ||
                cell.PositionId!=id || cell.Identity.ProtocolEpoch!=floor.ProtocolEpoch || cell.Field!=field) return;
            literal=cell.ExactEditorLiteral(_scopedCells?.Numbers.GetValueOrDefault(key),shown,display);
        }
        if(literal is null || GridEditInteraction.FindTextEditor(e.EditingElement) is not {} box)return;
        remember(literal); // pin the exact comparison BEFORE a TextChanged callback can commit.
        OpenNativeNumericEditor(e,box,literal);
    }

    // One raw editor-opening gesture for all cost pages and КП. Typed
    // activation is the user's replacement, not a request for the old text.
    private static bool OpenNativeNumericEditor(DataGridPreparingCellForEditEventArgs e,TextBox box,
        string literal,Func<bool>? current=null)
    {
        bool Owns()=>ReferenceEquals(GridEditInteraction.FindTextEditor(e.EditingElement),box) && (current?.Invoke()??true);
        if(!Owns())return false;
        if(e.EditingEventArgs is System.Windows.Input.TextCompositionEventArgs)return true;
        box.SetCurrentValue(TextBox.TextProperty,literal);
        if(!Owns())return false;
        box.SelectAll();
        return Owns();
    }

    // Same exact native sale text in КП and Materials. Reformatting a plain
    // FLOAT is not an edit; replacing a formula's value with a number IS.
    private static bool NativeSaleEditorUnchanged(ScopedFormulaOriginal original,string input)
    {
        var native=original.InputText;
        return string.Equals(native,input,StringComparison.Ordinal) ||
            original.Formula.Value is null && original.Value.Value is double value &&
            value>=0d && value<=(double)NumberText.MaxNumber && NumberText.SamePlainLiteral(native,input);
    }

    private static bool CostEditorUnchanged(string? literal,string? displayed,string input) =>
        literal is null ? input==displayed : literal.Length==0 ? string.IsNullOrWhiteSpace(input) :
        NumberText.FormulaText(literal) is {} formula && NumberText.Parse(literal) is not null
            ? NumberText.Parse(input) is not null && string.Equals(formula,NumberText.FormulaText(input),StringComparison.Ordinal)
            : NumberText.SamePlainLiteral(literal,input);

    private static bool IsScopedGroupPreviewPrice(string field) => field is "price" or "purchase_price" or "work_price";

    private static string GroupRateDisplayText(string field,decimal? value) =>
        field is ("price" or "work_price") && value == 0m ? "—" : EstimateVisualPolicy.Money(value);

    // Like the cost-tab reservation, paint only the resolved numeric input on
    // the group header while the existing native writer prepares in the worker.
    // No member/amount/frame or admitted group pointer exists at this point.
    private Action<PendingCellOutcome>? BeginEnteredGroupPricePreview(EditableEstimateRow row,string field,string input)
    {
        if(!row.IsGroup || !IsScopedGroupPreviewPrice(field) ||
            !EstimateGrid.Items.Contains(row) || SqlServerDatabase.ValidateCellInput(field,input,out _,out _,out var value) is not null)
            return null;
        return row.BeginNumericPreview(field,GroupRateDisplayText(field,value));
    }

    // The existing group renderer is also the renderer for each disjoint
    // admitted group. The first legacy pair's own header/token stays intact.
    private Action<PendingCellOutcome>? BeginQueuedEstimateGroupPricePreview(EditableEstimateRow row,string field,string input,
        long[] ids,decimal? price,decimal? groupAmount,SqlPurchasePriceKeyCommand command,Func<bool> current,
        EstimateDocument? firstMoney=null)
    {
        if(!current() || !row.IsGroup || !row.GroupMemberIds.SequenceEqual(ids) ||
            field is not ("price" or "purchase_price") || SqlPositionNumericPolicy.Column(command.Field)!=field ||
            _scopedCellBurst is not {GroupLane:{Mode:"estimate"}} burst ||
            !ReferenceEquals(burst.Accepted.LastOrDefault()?.Command.Adapter,command))return null;
        if(field=="price" && (price is null || groupAmount is null) ||
            price is null && (field!="purchase_price" || !string.IsNullOrWhiteSpace(input)))return null;
        // A newly reserved first group can already own an exact worker
        // image, even while B is only a reservation. Reuse it for that sole
        // actual accepted prefix; a later group's isolated image must never
        // replace cumulative money.
        var firstImage=field=="price" && firstMoney is not null && burst.Accepted.Count==1 &&
            burst.GroupLane is {StartsPreparedEstimate:true} lane && lane.Reservations[0] is {} first &&
            ReferenceEquals(first.Row,row) && ReferenceEquals(first.Prepared?.Adapter,command) && PreparedGroupMoneyReady?firstMoney:null;
        TrackGroupMoneyEdit(ids,field,input,preparedMoney:firstImage,command:command,strictPrepared:true);
        return current()?BeginScopedPricePreview(row,field,input,preparedPrice:price,groupAmount:groupAmount,groupFifo:(ids,current)):null;
    }

    private Action<PendingCellOutcome>? BeginQueuedEstimateGroupScalarPreview(EditableEstimateRow row,string field,string input,
        SqlPurchasePriceKeyCommand command,SqlWriteChange native,Func<bool> current)
    {
        if(!current() || row.IsGroup || _scopedCellBurst is not {GroupLane:{Mode:"estimate"}} burst ||
            burst.Accepted.LastOrDefault() is not {} accepted || accepted.Id!=row.Id ||
            accepted.Field!=field || !ReferenceEquals(accepted.Command.Adapter,command) ||
            !command.IsIndependentEstimateLaneScalar)return null;
        TrackGroupMoneyEdit([row.Id],field,input,command:command,strictPrepared:true);
        return current()?BeginScopedPricePreview(row,field,input,nativeChange:native,
            ordinarySale:AcceptedEstimateOrdinaryForecast(burst,accepted,row)):null;
    }

    // The ordinary KP writer remains document-owned during tab navigation.
    // Keep only enough of its actual initial frame to settle the same paint
    // after a verified return and its exact terminal native result.
    private Func<PendingCellOutcome,bool>? CaptureReturnedEstimateScalarPaint(ScopedCellBurst burst,ScopedCellInput input,
        EditableEstimateRow row,EstimateEditPreview.PreparedNumberMoney native)
    {
        if(input.Field is not ("qty" or "price") || input.Id!=row.Id || _doc.CompanyId is not null || !OrdinaryEstimateMoneyOwner ||
            !SharedSaleLayout || row.IsVirtual || row.IsSystem || row.IsSub || row.IsGroup || row.IsAreaSummary || row.OutOfKp ||
            burst is not {CostTabOwner:null,Arrival:null,AdoptedPrefix:null,GroupLane:null,CompanyRows:null,PurchasePair:null,
                FinancialRootBasis:null,LinkedPriceSeries:null,LinkedQuantities:null,AddressedPurchaseLane:false,CrossNotesJoined:false,
                Accepted:[var initial]} || !ReferenceEquals(initial,input) ||
            input.Command.Adapter is not SqlPurchasePriceKeyCommand number ||
            _acceptedCellTab is not {Mode:"estimate",Row:EditableEstimateRow selected} tab || !ReferenceEquals(tab.Burst,burst) ||
            !ReferenceEquals(selected,row) || !ReferenceEquals(tab.Grid,EstimateGrid) || !ReferenceEquals(tab.Rows,EstimateGrid.ItemsSource) ||
            _scopedCells is not {} cells || _scopedEstimateIdentity is not {} identity || _rowViewIndex is not {} index)return null;
        var source=row.Source;var rows=_rows;var seen=_scopedFeedCursor;var visit=_scopedEstimateVisit;var session=_scopedSession;
        bool FrameCurrent()=>_visibleEstimateMode=="estimate" && EstimateTablePanel.IsVisible && tab.Navigated &&
            tab.EstimateOriginReturnVisit==_scopedEstimateVisit && _scopedEstimateVisit!=visit && ReferenceEquals(tab,_acceptedCellTab) &&
            ReferenceEquals(burst,_scopedCellBurst) &&
            burst.Accepted is [var first] && ReferenceEquals(first,input) && OrdinaryEstimateMoneyOwner && _doc.CompanyId is null && SharedSaleLayout &&
            session==_scopedSession && ReferenceEquals(burst.Document,_estimate) && ReferenceEquals(burst.Cursor,_scopedCursor) &&
            ReferenceEquals(cells,_scopedCells) && ReferenceEquals(identity,_scopedEstimateIdentity) && ReferenceEquals(burst.Cursor,_scopedIdentityCursor) &&
            ReferenceEquals(seen,_scopedFeedCursor) && (seen??burst.Cursor).IsSameCompletedCheckpoint(burst.Cursor) &&
            ReferenceEquals(tab.Grid,EstimateGrid) && ReferenceEquals(tab.Rows,EstimateGrid.ItemsSource) && ReferenceEquals(row.Source,source) &&
            ReferenceEquals(rows,_rows) && ReferenceEquals(index,_rowViewIndex) && ReferenceEquals(index.Rows,rows) &&
            ReferenceEquals(index.MountedPosition(row.Id),row) && GridSelectionScope.IsCurrentRow(EstimateGrid,row) &&
            HasPublishedIndependentLeaf(row.Id,burst.Cursor,burst.Nonce) && CanProjectIndependentLeaf(source,input.Field,cells) &&
            number.ProjectLiteralEstimateNumber() is {Value.Value:double raw} post && post.PositionId==row.Id &&
            SqlPositionNumericPolicy.Column(post.Field)==input.Field && double.IsFinite(raw) && raw>=0 && raw<=(double)NumberText.MaxNumber &&
            native.Identity is {} original && SqlPlainPositionRead.SameIdentity(post.Identity,original) &&
            ReferenceEquals(input.Command.Intent,number.Intent) && number.Intent.Changes is [var formula,var change] &&
            ReferenceEquals(native.Formula,formula) && ReferenceEquals(native.Change,change) &&
            post.Value.Equals(change.Desired) && post.FormulaEvidence.Equals(formula.Desired);
        bool OwnRejectedResult()=>!_detached && IsLoaded && IsVisible && IsEnabled && _serverConflict && _saveError is not null &&
            !_refreshing && _reloadCancellation is null && !_estimateReadbackPublicationPending && !_stageReadbackRequired &&
            _scopedStageReadbacks.Count==0 && _scopedConfirmedReadback is null && _scopedUnresolved is null &&
            burst.Running && _scopedWritePending && Volatile.Read(ref _pendingWrites)==1 && input.ConfirmedReceipt is null && _scopedCellReadbacks.Count==0 &&
            _publishedEstimateRevision==_serverRevision && tab.DisplaySession==session && tab.DisplayKinds is {} kinds &&
            _scopedFeedKinds is {} liveKinds && kinds.SetEquals(liveKinds) &&
            ScopedQueueIntentCurrent(input.Command,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch) && !HasActiveEstimateEdit() &&
            input.Completion.IsCompletedSuccessfully && input.Completion.Result is {Saved:false,UnknownCommit:false,
                ScopedResult:{State:SqlWriteExecutionState.Rejected,Conflict:null} result} ack &&
            ReferenceEquals(ack.ScopedIntent,input.Command.Intent) && !ack.RequiresScopedReconciliation(session,input.Command.Intent) &&
            SqlWriteReceipt.IsConfirmedNonApplication(session,input.Command.Intent,result,journalOnly:false) &&
            IndependentRootInput(identity,"estimate",input.Command,input.Id,input.Field) is {} proof &&
            ReferenceEquals(proof.Command,input.Command) && proof.Position==input.Id;
        return outcome=>FrameCurrent() && (outcome==PendingCellOutcome.Confirmed ?
            ReferenceEquals(tab,NavigableCellTab) && ExactInputReceipt(burst,input) &&
                IndependentRootPrefix(burst,"estimate",confirmed:true) is [var proof] && ReferenceEquals(proof.Command,input.Command) && proof.Position==input.Id :
            outcome==PendingCellOutcome.Rejected && OwnRejectedResult());
    }

    private Action<PendingCellOutcome>? BeginScopedPricePreview(EditableEstimateRow row, string field, string input,
        decimal? preparedPrice = null, decimal? groupAmount = null, SqlWriteChange? nativeChange=null, OrdinarySaleForecast? ordinarySale=null,
        Action<PendingCellDisplay.Edit>? capturePriceEdit=null,(IReadOnlyList<long> Members,Func<bool> Current)? groupFifo=null,bool legacyAreaSale=false,
        Func<PendingCellOutcome,bool>? returnedOwner=null)
    {
        using var overlayTiming=GridEditInteraction.MeasureInputPhase(EstimateGrid,"estimate_scoped_row_overlay");
        bool RowCurrent() => row.IsGroup ? EstimateGrid.Items.Contains(row) : ContainsEstimateRow(row);
        if (field is not ("price" or "purchase_price" or "work_price" or "qty") ||
            row.IsVirtual && !row.IsGroup || row.IsGroup && !IsScopedGroupPreviewPrice(field) || row.IsSystem ||
            row.IsSub && (field!="qty" || nativeChange is null) ||
            _detached || !EstimateTablePanel.IsVisible || !RowCurrent())return null;
        decimal? value;
        if(nativeChange is not null)
        {
            if(nativeChange.Target!=new SqlWriteTarget(SqlWriteEntity.Position,row.Id,field) ||
                nativeChange.Desired.Value is not (null or double))return null;
            value=nativeChange.Desired.Value is double desired ? Money.FromDouble(desired) : null;
        }
        else if(preparedPrice.HasValue || groupFifo is not null)value=preparedPrice;
        else if(SqlServerDatabase.ValidateCellInput(field,input,out _,out _,out value) is not null)return null;

        var visit = _scopedEstimateVisit;
        var document = _estimate;
        var source=row.Source;
        var rows = _rows;
        // Freeze the admitted physical models before any property notification
        // can reenter WPF. A rebuilt header may not retarget this group's paint.
        var groupMembers = (preparedPrice.HasValue || groupFifo is not null) && row.IsGroup && field is ("purchase_price" or "price")
            ? (groupFifo?.Members ?? row.GroupMemberIds).Select(id => RowViewIndex.ByPositionId[(int)id]).ToArray()
            : null;
        bool GroupCurrent()=>groupFifo is not {} own || own.Current() && ReferenceEquals(rows,_rows) &&
            row.GroupMemberIds.SequenceEqual(own.Members);
        if(!GroupCurrent())return null;
        if (row.IsGroup)
        {
            _scopedEstimateGroupPreviewRows.Add(row);
            if(groupFifo is null)_scopedGroupPricePreview = row;
        }
        // The SQL writer uses FLOAT; project the same native round trip as
        // the reader for ordinary roots or the exact legacy m² sale proof.
        // That one display never changes the derived quantity or admits a writer.
        decimal? native = !row.IsGroup && (!row.IsAreaSummary || legacyAreaSale && field=="price" && nativeChange is not null)
            ? nativeChange is not null ? value ?? 0m : preparedPrice ?? (value.HasValue ? Money.FromDouble((double)value.Value) : null)
            : null;
        var text = field == "qty" ? EstimateVisualPolicy.Quantity(preparedPrice ?? value ?? 0m) :
            groupFifo is not null ? GroupRateDisplayText(field,preparedPrice) :
            preparedPrice is decimal common ? EstimateVisualPolicy.Money(common)
            : value is > 0m ? EstimateVisualPolicy.Money(value) : "—";
        // The authoritative sale column renders its formatted zero as a dash;
        // keep the unrounded native decimal for the independent row amount below.
        if (field is ("price" or "work_price") && preparedPrice.HasValue && text == EstimateVisualPolicy.Money(0m)) text = "—";
        PendingCellDisplay.Edit? returnedToken=null;
        var complete = row.BeginNumericPreview(field,text,native,ordinarySale,returnedOwner is null?capturePriceEdit:
            edit=>{returnedToken=edit;capturePriceEdit?.Invoke(edit);});
        // Expanded members bind their own rows. Mark those same bounded originals
        // too, without enumerating the grid or treating a preview as a receipt.
        var members = groupMembers is null ? null : new List<Action<PendingCellOutcome>>(groupMembers.Length);
        if(groupMembers is not null)
            foreach(var member in groupMembers)
            {
                if(!GroupCurrent())break;
                members!.Add(member.BeginNumericPreview(field,text,preparedPrice));
            }
        if(!GroupCurrent())
        {
            NotifyPendingCellOutcome(complete,PendingCellOutcome.Rejected);
            if(members is not null)foreach(var settle in members)NotifyPendingCellOutcome(settle,PendingCellOutcome.Rejected);
            return null;
        }
        if (groupAmount.HasValue) row.SetEditAmountPreview(false, groupAmount);
        return outcome =>
        {
            var retained=RetainedCrossNoteEstimateNumber(row,field,source,document);
            bool returned=visit!=_scopedEstimateVisit && outcome!=PendingCellOutcome.Uncertain && returnedOwner?.Invoke(outcome)==true;
            if (visit != _scopedEstimateVisit && !retained && !returned || !ReferenceEquals(document, _estimate)) return;
            var paintOutcome = (row.IsGroup || retained) && outcome == PendingCellOutcome.Uncertain ? PendingCellOutcome.Rejected : outcome;
            if (RowCurrent())
            {
                if(returned && outcome==PendingCellOutcome.Rejected && (returnedToken is not {} token || HasActiveEstimateEdit() ||
                    !row.RestoreRejectedOwnedNumericText(field,input,token)))return;
                complete(paintOutcome);
                if (groupAmount.HasValue && outcome != PendingCellOutcome.Confirmed)
                    row.SetEditAmountPreview(false);
            }
            if (members is not null && ReferenceEquals(rows, _rows))
                foreach (var settle in members) NotifyPendingCellOutcome(settle, paintOutcome);
        };
    }

    // Sorting, search and "Без цены" still display the same physical
    // models; neither the temporary list nor those projections create groups.
    private bool UngroupedEstimateLayout =>
        _temporaryGroupMode == EstimateViewProjection.DocumentOrder && !_flatTemporaryView ||
        _temporaryGroupMode == "list" && _flatTemporaryView;

    // A cross-tab borrowed display still requires the exact original ordering.
    private bool SharedSaleLayout => UngroupedEstimateLayout && !_flatTemporaryView &&
        _temporarySort == EstimateViewProjection.DocumentOrder &&
        !_noPriceTemporaryView && string.IsNullOrWhiteSpace(EstimateSearch.Text);

    private SaleCalculation? BeginSaleCalculation(EstimateDocument basis, long id, SqlWritePreparedCommand? command = null) =>
        id is > 0 and <= int.MaxValue && _rowViewIndex is { } index && ReferenceEquals(index.Rows, _rows) &&
        index.MountedPosition((int)id)?.Source is { } row && index.FindSection(row.SystemId)?.Source is { } section
            ? new(basis, row, section, command is not null && ReferenceEquals(basis,_estimate) && _scopedCursor is {} floor
                ? OrdinarySalePublication<EstimateRow>.OpeningPublicationFor(basis,floor)?.Forecast(basis,floor,row,command) : null) : null;

    private OrdinarySaleForecast? AcceptedEstimateOrdinaryForecast(ScopedCellBurst burst,ScopedCellInput accepted,EditableEstimateRow row)
    {
        if (accepted.Field is not ("qty" or "price") || accepted.Id!=row.Id ||
            !ReferenceEquals(burst.Document,_estimate) || !ReferenceEquals(burst.Cursor,_scopedCursor) ||
            OrdinarySalePublication<EstimateRow>.OpeningPublicationFor(burst.Document,burst.Cursor) is not {} publication)
            return null;
        // Same raw prepared command(s) already accepted by the single SQL FIFO.
        // Only this particular physical row needs a display forecast.
        return burst.Accepted.Count==1 ? publication.Forecast(burst.Document,burst.Cursor,row.Source,accepted.Command) :
            publication.Forecast(burst.Document,burst.Cursor,row.Source,burst.Accepted.Where(a=>a.Id==row.Id).Select(a=>a.Command).ToArray());
    }

    private (long Estimate,int Source) CostToEstimateVisit(string source) =>
        (_scopedEstimateVisit,source=="materials" ? _materialsFeedVisit : _summaryFeedVisit);

    // Reuse the accepted cost token; a sale additionally needs its exact line, section and contract. No SQL or writer.
    private void ShareCostPriceWithEstimate(AcceptedCellTab tab)
    {
        var burst = tab.Burst;
        var retained=tab.Mode=="materials" && tab.MaterialsOriginReturn?.Invoke()==true;
        // Opt-in phase-only diagnostics; these are the existing guards in
        // their original order, with no different admission or fallback.
        static void TraceShare(string phase)
        {
            if(StartupTrace.Enabled)StartupTrace.Mark("warm_cost_share_"+phase);
        }
        TraceShare("begin");
        if (!OrdinaryEstimateMoneyOwner || tab.Mode != _visibleEstimateMode || tab.Mode is not ("materials" or "summary"))
        { TraceShare("refused_owner"); return; }
        if (burst.Accepted is not [{ Field: "purchase_price" or "price", PricePreview: not null } item] ||
            item.Id is <= 0 or > int.MaxValue)
        { TraceShare("refused_pending_preview"); return; }
        if (!CostPricePaintCurrent(burst, tab.Mode, item.Id, [item.Command]) &&
                !(retained && PendingOrConfirmedPrice(item)))
        { TraceShare("refused_fifo_owner"); return; }
        if (!SqlServerCostSummary.UnsignedMaterialOwner(item.Command, _contractId))
        { TraceShare("refused_unsigned"); return; }
        if (!HasPublishedIndependentLeaf(item.Id, burst.Cursor, burst.Nonce))
        { TraceShare("refused_leaf_identity"); return; }
        if (_scopedCells is not { } cells || !cells.Numbers.TryGetValue((item.Id, item.Field), out var basis))
        { TraceShare("refused_kp_number"); return; }
        if (basis.ContractId != _contractId || basis.Identity.ProtocolEpoch != burst.Cursor.ProtocolEpoch ||
            basis.FormulaEvidence.Value is not null)
        { TraceShare("refused_kp_number_owner"); return; }
        if (_rowViewIndex is not { } index || !ReferenceEquals(index.Rows, _rows) ||
            index.MountedPosition((int)item.Id) is not { IsVirtual: false, IsGroup: false, IsSystem: false, IsSub: false,
                IsAreaSummary: false, OutOfKp: false } target)
        { TraceShare("refused_kp_mounted_row"); return; }
        var sale = item.Field == "price";
        var scalar = sale ? MaterialDisplayCell.Sale : MaterialDisplayCell.Cost;
        var change = SqlServerCostSummary.LiteralRootPrice(item.Command);
        if (change?.Desired.Value is not double desired || change.Target.Id != item.Id || change.Target.Field != item.Field ||
            desired is not (>= 0 and <= (double)NumberText.MaxNumber) || !basis.Value.Equals(change.Expected) ||
            change.Expected.Value is not (null or (double and >= 0 and <= (double)NumberText.MaxNumber)))
        { TraceShare("refused_literal_native"); return; }
        if (sale ? !SharedSaleLayout || !PreparedGroupMoneyReady || _estimateProjectionPublishing ||
                target.PreviewPriceText != target.DisplayPriceText || target.PriceText != EstimateVisualPolicy.Money(target.Source.Price) ||
                target.QtyText != EstimateVisualPolicy.Quantity(target.Source.Qty) :
                target.PreviewPurchaseText != target.PurchaseText || target.PurchaseText != EstimateVisualPolicy.Money(target.Source.PurchasePrice))
        { TraceShare("refused_kp_display_before"); return; }
        if ((change.Expected.Value is double old ? Money.FromDouble(old) : (decimal?)null) !=
                (sale ? target.Source.Price : target.Source.PurchasePrice))
        { TraceShare("refused_kp_source_before"); return; }
        var value = Money.FromDouble(desired);
        PendingCellDisplay.Edit token;
        Func<bool> sourceCurrent;
        Func<EstimateRow,bool> samePeer;
        Func<bool> sameRootNative;
        SqlWriteFeedCursor? sourceCursor;
        Task<SharedSaleFrame?>? calculation = null;
        decimal? summaryAmount = null;
        var mayOfferInput=true;
        EditableEstimateRow? section = null;
        if (tab.Row is MaterialsRow m && tab.Mode == "materials")
        {
            if (!_materialsSalePreviews.TryGetValue((m, scalar), out var material))
            { TraceShare("refused_material_token"); return; }
            if (!CurrentMaterialMoneyPair(material, m, item, out var before, out var after,displayOnly:retained))
            { TraceShare("refused_material_pair"); return; }
            if ((sale ? after.Price : after.Plan) != value ||
                !SqlServerCostSummary.MatchesRootPriceSnapshot(item.Command, before, after))
            { TraceShare("refused_material_native_postimage"); return; }
            if (sale && ((calculation = material.EstimateSale) is null || before.Qty != target.Source.Qty ||
                before.SystemId != target.Source.SystemId || (section = index.FindSection(target.Source.SystemId)) is null))
            { TraceShare("refused_material_sale_basis"); return; }
            samePeer = row => _materialsById.TryGetValue(row.Id,out var cost) &&
                cost is {ParentId:null,NativeProcurementId:null,Fact:null,Work:false,IsAreaSummary:false} &&
                cost.SystemId==row.SystemId && cost.Qty==row.Qty && cost.Price==row.Price && cost.Name==row.Name && cost.Unit==row.Unit;
            var originals = _scopedMaterialsCells;
            sameRootNative = () => ReferenceEquals(originals,_scopedMaterialsCells) && SameNativeRoot(originals);
            mayOfferInput=material.Visit==_materialsFeedVisit && material.SettledAfter==long.MaxValue && !item.Completion.IsCompleted;
            token = material.Token;
            sourceCursor = _scopedMaterialsCursor;
            sourceCurrent = () => (!retained || tab.MaterialsOriginReturn?.Invoke()==true) && !material.Uncertain && (!sale || ReferenceEquals(calculation, material.EstimateSale)) && ReferenceEquals(material.Snapshot, _materialsData) &&
                ReferenceEquals(sourceCursor, _scopedMaterialsCursor) && SameFloor(_materialsFeedObserved) &&
                ReferenceEquals(material, _materialsSalePreviews.GetValueOrDefault((m, scalar)));
        }
        else if (tab.Row is SummaryRow s && tab.Mode == "summary" && s.MemberIds is [var id] && id == item.Id &&
            s.DisplayedPrice(sale) is {} shown && _summaryMoneyDrafts.TryGetValue(item.Command.Intent.OperationId, out var draft) &&
            draft.Complete && ReferenceEquals(draft.RootWriter, item.Command) && ReferenceEquals(draft.PriceOwner, s) && ReferenceEquals(draft.Inputs, item.Command.Intent.Changes) &&
            draft.Rows.GetValueOrDefault(id) is { ProcurementIdentityKnown: true, NativeProcurementId: null,
                Fact: false, Kids: false, Work: false, FactPrice: null } summary &&
            (sale ? summary.UPrice == value && summary.Qty == target.Source.Qty && summary.SystemId == target.Source.SystemId :
                summary.Plan == value && summary.UCost == value))
        {
            if (sale && ((calculation = draft.EstimateSale) is null ||
                (section = index.FindSection(target.Source.SystemId)) is null)) return;
            if (sale) summaryAmount = summary.MSell;
            token = shown;
            sourceCursor = _scopedSummaryCursor;
            var data = _costSummaryData;
            var numbers = _scopedSummaryNumbers;
            var suppliers = _scopedSummarySuppliers;
            samePeer = row => ReferenceEquals(numbers,_scopedSummaryNumbers) && ReferenceEquals(suppliers,_scopedSummarySuppliers) &&
                SameSummarySalePeer(row,burst,numbers,cells);
            sameRootNative = () => ReferenceEquals(numbers,_scopedSummaryNumbers) && SameNativeRoot(numbers);
            sourceCurrent = () => ReferenceEquals(sourceCursor, _scopedSummaryCursor) && SameFloor(_summaryFeedObserved) &&
                ReferenceEquals(data, _costSummaryData) && (!sale || ReferenceEquals(calculation, draft.EstimateSale)) &&
                ReferenceEquals(token, s.DisplayedPrice(sale)) &&
                ReferenceEquals(draft, _summaryMoneyDrafts.GetValueOrDefault(item.Command.Intent.OperationId));
        }
        else return;

        // Both editors must retain the exact two native scalars, not just
        // equal formatted quantity/price labels on the same position.
        bool SameNativeRoot(ScopedCells? native) => SameWarmRootNumbers(cells,native,item.Id,burst.Cursor.ProtocolEpoch);

        bool SameFloor(SqlWriteFeedCursor? cursor) => cursor is not null && cursor.Version == burst.Cursor.Version &&
            cursor.IsCompletedContinuationOf(burst.Cursor);
        bool SourceBasis() => ReferenceEquals(tab.Rows, tab.Grid.ItemsSource) && ReferenceEquals(_scopedCells, cells) && ReferenceEquals(_rowViewIndex, index) &&
            ReferenceEquals(index.Rows, _rows) && ReferenceEquals(index.MountedPosition((int)item.Id), target) && SameFloor(_scopedFeedCursor ?? burst.Cursor) && sourceCurrent();
        bool Current() => ReferenceEquals(tab,NavigableCellTab) &&
            (burst.Accepted.Count==1 || ReferenceEquals(ExactCrossNoteMoneyTail(burst),item.Command)) && PendingOrConfirmedPrice(item) && SourceBasis();
        if (!SameFloor(sourceCursor)) { TraceShare("refused_source_checkpoint"); return; }
        if (token.Text != EstimateVisualPolicy.Money(value)) { TraceShare("refused_token_text"); return; }
        if (!Current()) { TraceShare("refused_source_current"); return; }
        if (calculation is null || calculation.IsCompletedSuccessfully) Paint(calculation?.Result);
        else
        {
            bool left = false;
            tab.SharedPrice = () => left = true;
            _ = Finish();
            async Task Finish()
            {
                try
                {
                    var image = await calculation;
                    if (!left && Current() && SharedSaleLayout && PreparedGroupMoneyReady && _visibleEstimateMode == "estimate") Paint(image);
                }
                catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
            }
        }

        void Paint(SharedSaleFrame? frame)
        {
            if (sale && (frame is null || !ReferenceEquals(frame.Basis, burst.Document) || frame.Before != target.Source ||
                frame.After.Price != value || summaryAmount.HasValue && frame.After.Amount != summaryAmount ||
                section?.Source != frame.SectionBefore)) return;
            var release = target.ShareCostPrice(token, Current, frame?.After, frame?.OrdinarySale);
            if (!Current()) { TraceShare("retired_during_paint"); release(); return; }
            if (frame is not null && section is not null)
            {
                var hint = (SmrHintText.Text, SmrHintText.Visibility);
                var releaseRow = release;
                release = () =>
                {
                    releaseRow();
                    section.SetEditAmountPreview(false);
                    if (ReferenceEquals(frame.Basis, _estimate) && !_cellMoneyPreviewActive)
                    {
                        PublishEstimateMoney(frame.Basis, preserveEditor: true);
                        (SmrHintText.Text, SmrHintText.Visibility) = hint;
                    }
                };
                tab.SharedPrice = release;
                section.SetEditAmountPreview(false, frame.SectionAfter.Amount);
                if (Current() && ReferenceEquals(tab.SharedPrice, release)) PublishCellMoneyTotals(frame.Header, preserveEditor: true);
                if (mayOfferInput && burst.Document.RoundRows==true && tab.Image is {} full &&
                    full.Rows.Count==frame.Basis.Rows.Count && full.Totals==frame.Header.Totals && full.Statistics==frame.Header.Statistics &&
                    full.Rows[frame.Before.SortKey]==frame.After && full.Rows[frame.SectionBefore.SortKey]==frame.SectionAfter)
                {
                    bool Basis() => SourceBasis() && SharedSaleLayout && tab.EstimateArrival==CostToEstimateVisit(tab.Mode) &&
                        ReferenceEquals(tab.Image,full) && tab.ImageCurrent?.Invoke()==true && ReferenceEquals(target.Source,frame.Before);
                    tab.InputPrefix=new WarmEstimateNumber(item,target,value,full,frame.After,sameRootNative,Basis,()=>Current() && ReferenceEquals(tab.SharedPrice,release) &&
                        target.PreviewPriceText==token.Text && target.DisplayAmount==frame.After.Amount,samePeer);
                }
            }
            else tab.SharedPrice = release;
            if (!Current() && ReferenceEquals(tab.SharedPrice, release))
            { TraceShare("retired_after_paint"); tab.RetireSharedPrice(); }
            else TraceShare("paint_returned");
        }
    }

    // The common accepted-money frame has already painted the quantity in
    // КП. Offer the other native field only if its real cost editor still
    // owns both the exact quantity token and the same two immutable originals.
    private void OfferWarmEstimateQuantity(AcceptedCellTab tab,AcceptedMoneyImage delta,EstimateRowViewIndex index,Func<bool> current)
    {
        var burst=tab.Burst;
        if (!PreparedGroupMoneyReady || _doc.CompanyId is not null || burst.Document.RoundRows!=true ||
            tab.Mode is not ("materials" or "summary") || tab.StandaloneCurrent is not null ||
            burst.Accepted is not [{ Field:"qty",PricePreview:not null } first] || first.Completion.IsCompleted ||
            first.Command.Adapter is not SqlPurchasePriceKeyCommand quantity || quantity.ProjectLiteralEstimateNumber() is not {} native ||
            native.Value.Value is not double desired || first.Id!=native.PositionId || first.Id is <=0 or >int.MaxValue ||
            delta.Positions.Count!=1 || !delta.Positions.TryGetValue(first.Id,out var pair) ||
            index.MountedPosition((int)first.Id) is not {IsVirtual:false,IsGroup:false,IsSystem:false,IsSub:false,IsAreaSummary:false,OutOfKp:false} target ||
            target.Source!=pair.Before || pair.After.Qty!=Money.FromDouble(desired) || pair.After.Price!=pair.Before.Price ||
            !HasPublishedIndependentLeaf(first.Id,burst.Cursor,burst.Nonce) || _scopedCells is not {} cells ||
            !CanProjectIndependentLeaf(target.Source,"qty",cells) || !cells.Numbers.TryGetValue((first.Id,"price"),out var price) ||
            !quantity.CanFollowLiteralEstimateField(price) ||
            tab.Row is not {} costRow || !QuantityPreviews.TryGetValue(costRow,out var slot) ||
            _costTabPreviews.GetValueOrDefault(slot) is not {} token || !ReferenceEquals(token.Row,costRow) || token.Settled ||
            token.Edit.Text!=NumberText.QtyText(pair.After.Qty) || !slot.OwnsPaint(token.Edit,false) ||
            !SqlServerCostSummary.UnsignedMaterialOwner(first.Command,_contractId) ||
            !current()) return;

        Func<bool> sourceCurrent;
        ScopedCells? costCells;
        bool SameFloor(SqlWriteFeedCursor? c) => c is not null && c.Version==burst.Cursor.Version && c.IsCompletedContinuationOf(burst.Cursor);

        // An actual observed own move increments the Materials visit. It may
        // carry the exact still-pending source token, not another native writer.
        var retained=tab.Mode=="materials" && tab.MaterialsOriginReturn?.Invoke()==true;
        if (tab.Mode=="materials" && costRow is MaterialsRow m && m.PositionId==first.Id && !m.IsSub && !m.HasChildren && !m.HasFact &&
            _materialsSalePreviews.TryGetValue((m,null),out var material) && material.SettledAfter==long.MaxValue &&
            CurrentMaterialMoneyPair(material,m,first,out var before,out var after,displayOnly:retained) &&
            before is {ParentId:null,NativeProcurementId:null,Fact:null,Work:false,IsAreaSummary:false} &&
            before.SystemId==pair.Before.SystemId && before.Name==pair.Before.Name && before.Unit==pair.Before.Unit &&
            before.Qty==pair.Before.Qty && before.Price==pair.Before.Price && after==(before with {Qty=pair.After.Qty}) &&
            m.PreviewQtyText==token.Edit.Text)
        {
            costCells=_scopedMaterialsCells; var snapshot=_materialsData; var cursor=_scopedMaterialsCursor;
            sourceCurrent=()=>_materialsMode=="kp" && ReferenceEquals(costCells,_scopedMaterialsCells) &&
                ReferenceEquals(snapshot,_materialsData) && ReferenceEquals(cursor,_scopedMaterialsCursor) &&
                ReferenceEquals(cursor,_materialsFeedBasis) && SameFloor(cursor) && SameFloor(_materialsFeedObserved) &&
                (!retained || tab.MaterialsOriginReturn?.Invoke()==true) && material.SettledAfter==long.MaxValue &&
                ReferenceEquals(material,_materialsSalePreviews.GetValueOrDefault((m,null))) && CurrentMaterialMoneyPair(material,m,first,out _,out _,displayOnly:retained);
        }
        else if(tab.Mode=="summary" && costRow is SummaryRow s && s.MemberIds is [var id] && id==first.Id &&
            !s.IsWork && !s.IsFact && !s.HasKids && SummarySaleLineMatches(s,pair.Before) &&
            _summaryMoneyDrafts.GetValueOrDefault(first.Command.Intent.OperationId) is {} draft && draft.Complete &&
            ReferenceEquals(draft.RootWriter,first.Command) && ReferenceEquals(draft.Inputs,first.Command.Intent.Changes) &&
            draft.Rows.GetValueOrDefault(id) is { ProcurementIdentityKnown:true,NativeProcurementId:null,FactPrice:null,Fact:false,Kids:false,Work:false } post &&
            post.Qty==pair.After.Qty && post.UPrice==pair.Before.Price && post.MSell==pair.After.Amount &&
            SummaryQuantityMoney.TryGetValue(token.Edit,out var money) && ReferenceEquals(s.ShownMoney.Value,money.Value))
        {
            costCells=_scopedSummaryNumbers; var suppliers=_scopedSummarySuppliers; var summary=_costSummaryData; var cursor=_scopedSummaryCursor;
            sourceCurrent=()=>ReferenceEquals(costCells,_scopedSummaryNumbers) && ReferenceEquals(suppliers,_scopedSummarySuppliers) &&
                ReferenceEquals(summary,_costSummaryData) && ReferenceEquals(cursor,_scopedSummaryCursor) && SameFloor(cursor) && SameFloor(_summaryFeedObserved) &&
                SameSummarySalePeer(pair.Before,burst,costCells,cells) &&
                ReferenceEquals(draft,_summaryMoneyDrafts.GetValueOrDefault(first.Command.Intent.OperationId)) &&
                ReferenceEquals(s.ShownMoney.Value,money.Value);
        }
        else return;

        bool SameNative() => SameWarmRootNumbers(cells,costCells,first.Id,burst.Cursor.ProtocolEpoch);
        bool Basis() => tab.EstimateArrival==CostToEstimateVisit(tab.Mode) && SharedSaleLayout &&
            ReferenceEquals(burst.Document,_estimate) && ReferenceEquals(burst.Cursor,_scopedCursor) && ReferenceEquals(_scopedCells,cells) &&
            ReferenceEquals(index,_rowViewIndex) && ReferenceEquals(index.Rows,_rows) && ReferenceEquals(index.MountedPosition(target.Id),target) &&
            ReferenceEquals(tab.Rows,tab.Grid.ItemsSource) && ReferenceEquals(tab.Image,delta.Document) && tab.ImageCurrent?.Invoke()==true &&
            SameFloor(_scopedFeedCursor ?? burst.Cursor) && sourceCurrent() && SameNative() &&
            ReferenceEquals(token,_costTabPreviews.GetValueOrDefault(slot)) && ReferenceEquals(slot.Current,token.Edit) &&
            !token.Settled && slot.OwnsPaint(token.Edit,false);
        bool Owns() => current() && target.PreviewQtyText==EstimateVisualPolicy.Quantity(pair.After.Qty) &&
            target.PreviewPriceText==target.DisplayPriceText && target.DisplayAmount==pair.After.DisplayAmount;
        if(Basis() && Owns())
        {
            var identity=_scopedEstimateIdentity;var materialData=_materialsData;
            bool SamePeer(EstimateRow row)=>row.Id==first.Id ? row==pair.Before && SameNative() :
                tab.Mode=="materials" && ReferenceEquals(identity,_scopedEstimateIdentity) && identity is not null &&
                ReferenceEquals(burst.Cursor,_scopedIdentityCursor) && ReferenceEquals(materialData,_materialsData) &&
                ReferenceEquals(materialData,_materialsKpPublished) && _materialsById.TryGetValue(row.Id,out var cost) &&
                SameWarmMaterialPlanNative(burst,row,cost) && cells.Numbers.GetValueOrDefault((row.Id,"price")) is {} priceBasis &&
                SqlEstimateIdentityCommand.SupportsIndependentRootNumber(identity,priceBasis);
            tab.InputPrefix=new WarmEstimateNumber(first,target,pair.After.Qty,delta.Document,pair.After,SameNative,Basis,Owns,SamePeer);
        }
    }

    private Action? _clearPreparedGroupPricePreview;
    private Action? _promotePreparedGroupPricePreview;
    private void PromotePreparedEstimateGroupPreview(ScopedCellBurst burst)
    {
        if(!ReferenceEquals(burst,_scopedCellBurst) || !_preparedSaleViewportOnly ||
            burst.GroupLane is not {Mode:"estimate"} lane || lane.Reservations.Count<2 || !lane.Owner() ||
            lane.Reservations[0] is not {Field:"price",Row:EditableEstimateRow first} ||
            !ReferenceEquals(first,_scopedGroupPricePreview))return;
        _promotePreparedGroupPricePreview?.Invoke();
    }
    private Action<PendingCellOutcome> BeginPreparedGroupPricePreview(EditableEstimateRow header, ScopedCellBurst burst, string field, SqlPurchasePriceKeyCommand.PreparedEstimateGroup witness)
    {
        var pair = burst.PurchasePair!;
        return BeginAdmittedGroupPricePreview(header, field, pair.Members, pair.Key, witness.IsBulk, witness.Amount,
            witness.Price, pair.Contains, _ => witness.Price,
            () => ReferenceEquals(burst, _scopedCellBurst) && ReferenceEquals(burst.Document, _estimate) &&
                ReferenceEquals(burst.Cursor, _scopedCursor),
            sameQuantity:()=>burst.PurchasePair?.Projection?.MemberQuantity,
            exactNullPlan:field=="purchase_price" && witness.Price is null && !witness.IsBulk);
    }

    // Both the prepared FIFO group and an exclusively admitted group share
    // the same real viewport tokens, including recycled/expanded members.
    private Action<PendingCellOutcome> BeginAdmittedGroupPricePreview(EditableEstimateRow header, string field,
        IReadOnlyList<long> members, string key, bool bulk, decimal? groupAmount, decimal? uniform,
        Func<long, bool> contains, Func<long, decimal?> rate, Func<bool> ownerCurrent,
        Func<SqlPurchasePriceKeyCommand.PreparedEstimateGroup.ConfirmedMemberQuantity?>? sameQuantity=null,bool exactNullPlan=false)
    {
        _clearPreparedGroupPricePreview?.Invoke();
        var visit = _scopedEstimateVisit;
        var rows = _rows;
        var active = true;
        var confirmed = false;
        var promoted = false;
        var painted = new Dictionary<DataGridRow,(EditableEstimateRow Item, Action<PendingCellOutcome> Settle)>();
        bool Current() => active && visit == _scopedEstimateVisit && !_detached && !_serverConflict &&
            ReferenceEquals(rows,_rows) && ownerCurrent() && (_temporaryGroupMode is EstimateGroups.Same or EstimateGroups.Type || groupAmount.HasValue) && EstimateTablePanel.IsVisible;
        void Remove(DataGridRow container)
        {
            if (!painted.Remove(container,out var old)) return;
            NotifyPendingCellOutcome(old.Settle,PendingCellOutcome.Rejected);
            if (old.Item.IsGroup && groupAmount.HasValue) old.Item.SetEditAmountPreview(false);
        }
        void Promote()
        {
            if(!Current() || groupAmount is null || promoted)return;
            promoted=true;
            _scopedEstimateGroupPreviewRows.Add(header);
            if(_scopedGroupPricePreview is {} mounted)_scopedEstimateGroupPreviewRows.Add(mounted);
            // Passive A markers are old, unchanged amounts. Retain the
            // digits until ordinary publication, but retire A's ownership:
            // a later unload must not clear B's independently painted sum.
            foreach(var container in painted.Where(p=>p.Value.Item.IsGroup && p.Value.Item.GroupKey!=key).Select(p=>p.Key).ToArray())
                if(painted.Remove(container,out var old))_scopedEstimateGroupPreviewRows.Add(old.Item);
        }
        // Filter/expand can rebuild a header over the same document. Never
        // trust a key or count alone. Prove its immutable member list off the
        // Dispatcher, then recheck the recycled container before painting.
        var verified = header.GroupMemberIds;
        var checking = new HashSet<DataGridRow>();
        async void CheckRebuilt(DataGridRow container,EditableEstimateRow candidate)
        {
            if (!checking.Add(container)) return;
            var candidateMembers = candidate.GroupMemberIds;
            bool exact;
            try { exact = await Task.Run(() => candidateMembers.SequenceEqual(members)); }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); return; }
            finally { checking.Remove(container); }
            if (!Current() || container.Item is not EditableEstimateRow current ||
                !ReferenceEquals(EstimateGrid.ItemContainerGenerator.ContainerFromItem(current),container)) return;
            if (!ReferenceEquals(current,candidate)) { Paint(container); return; }
            if (exact) { verified = candidateMembers; Paint(container); }
        }
        void Paint(DataGridRow container)
        {
            if (Current() && _preparedSaleViewportOnly && (_temporaryGroupMode != EstimateGroups.Same || promoted && !PreparedSaleRowsCurrent))
            {
                // A different grouping may expose sections. Rejoin the normal
                // complete money projection; never leave their old sums visible.
                _preparedSaleViewportOnly = _cellMoneyWaiting = false;
                RequestCellMoneyPreview();
            }
            if (painted.TryGetValue(container,out var old) && ReferenceEquals(old.Item,container.Item)) return;
            Remove(container);
            if (!Current() || container.Item is not EditableEstimateRow item) return;
            if (item.IsGroup)
            {
                if (item.GroupKey != key)
                {
                    // A filter/expand can rebuild hidden headers with an unknown-amount flag.
                    // Independent tails are singletons: every other group retains its published amount.
                    if (item.IsAmountPending && groupAmount.HasValue && PreparedSaleRowsCurrent &&
                        (!promoted || _scopedCellBurst?.GroupLane is {} lane && !lane.Reservations.Any(r=>r.Key?.Name==item.GroupKey)))
                    {
                        item.SetEditAmountPreview(false,item.Source.Amount);
                        if(promoted)_scopedEstimateGroupPreviewRows.Add(item);
                        else painted[container] = (item,_ => { });
                    }
                    return;
                }
                if (bulk && !ReferenceEquals(verified,item.GroupMemberIds))
                {
                    if (item.GroupMemberIds.Count == members.Count) CheckRebuilt(container,item);
                    return;
                }
                if (!bulk && !item.GroupMemberIds.SequenceEqual(members)) return;
                _scopedGroupPricePreview = item;
                if(promoted)_scopedEstimateGroupPreviewRows.Add(item);
            }
            else if (item.IsVirtual || item.IsSub || item.IsSystem || item.IsAreaSummary || item.OutOfKp ||
                !contains(item.Id) || !RowViewIndex.ByPositionId.TryGetValue(item.Id,out var own) ||
                !ReferenceEquals(own,item)) return;
            var value = item.IsGroup ? uniform : rate(item.Id);
            // Native NULL is still retained in the prepared intent. The zero
            // below is only the existing display number for a cleared amount.
            var settle = item.BeginNumericPreview(field, GroupRateDisplayText(field,value), item.IsGroup || exactNullPlan && value is null ? null : value ?? 0m);
            if (item.IsGroup && sameQuantity?.Invoke() is {} member)
            {
                // Recycled header uses the same admitted native aggregate; its
                // qty token is never settled merely by the previous price ACK.
                var quantitySettle=item.BeginNumericPreview("qty",EstimateVisualPolicy.Quantity(member.Quantity),member.Quantity);
                var priceSettle=settle;
                settle=outcome=>{priceSettle(outcome);if(outcome!=PendingCellOutcome.Confirmed)quantitySettle(outcome);};
                item.SetEditAmountPreview(false,member.Amount);
            }
            else if (item.IsGroup && groupAmount is decimal amount) item.SetEditAmountPreview(false,amount);
            if (!Current() || !ReferenceEquals(container.Item,item) || !painted.TryAdd(container,(item,settle)))
                NotifyPendingCellOutcome(settle,PendingCellOutcome.Rejected);
            else if (confirmed) NotifyPendingCellOutcome(settle,PendingCellOutcome.Confirmed);
        }
        void Loading(object? sender, DataGridRowEventArgs e) => Paint(e.Row);
        void Unloading(object? sender, DataGridRowEventArgs e) => Remove(e.Row);
        void Clear()
        {
            if (!active) return;
            active = false;
            _clearPreparedGroupPricePreview = null;
            _promotePreparedGroupPricePreview = null;
            var group = _scopedGroupPricePreview;
            _scopedGroupPricePreview = null;
            EstimateGrid.LoadingRow -= Loading;
            EstimateGrid.UnloadingRow -= Unloading;
            foreach (var container in painted.Keys.ToArray()) Remove(container);
            group?.SetEditAmountPreview(false);
        }
        _promotePreparedGroupPricePreview = Promote;
        _clearPreparedGroupPricePreview = Clear;
        _scopedGroupPricePreview = header;
        EstimateGrid.LoadingRow += Loading;
        EstimateGrid.UnloadingRow += Unloading;
        foreach (var container in GridViewportOffsets.RealizedRows(EstimateGrid).ToArray()) Paint(container);
        return outcome =>
        {
            if (outcome != PendingCellOutcome.Confirmed || !Current()) { Clear(); return; }
            confirmed = true;
            foreach (var old in painted.Values.ToArray()) NotifyPendingCellOutcome(old.Settle,outcome);
        };
    }

    // Shared scalar/group provisional footer. Only called in displayAccepted
    // with an exact prepared image; never claims native receipt authority.
    private Action<PendingCellOutcome>? BeginAdmittedFinancialFooterPreview(EstimateDocument? document,
        EstimateDocument image,Func<bool> sourceCurrent)
    {
        if(document is null || !sourceCurrent())return null;
        PublishCellMoneyTotals(image,preserveEditor:true);
        var painted=true;
        return outcome=>
        {
            if(outcome==PendingCellOutcome.Confirmed || !painted || !sourceCurrent())return;
            painted=false;
            PublishEstimateMoney(document,preserveEditor:true);
        };
    }

    private Task SubmitScopedGroupedPriceAsync(SqlWritePreparedCommand prepared, EditableEstimateRow row,
        IReadOnlyList<long> ids, string field, string input, Func<bool>? ownerBeforeAdmission, decimal? groupAmount = null,
        EstimateGroups.PreparedRateFrame? groupRates = null, AcceptedMoneyImage? groupMoney = null,EstimateDocument? linkedGroupMoney=null,
        CellEditRecoveryLedger.Attempt? preparedRecovery=null)
    {
        var document = _estimate;
        var metadata = _doc;
        var cursor = _scopedCursor;
        var nonce = _scopedReadNonce;
        var connection = _sqlConnectionString;
        var session = _scopedSession;
        var visit = _scopedEstimateVisit;
        var key = row.GroupKey;
        bool SourceCurrent() => !_detached && IsLoaded && IsVisible && IsEnabled && EstimateTablePanel.IsVisible &&
            _visibleEstimateMode == "estimate" && visit == _scopedEstimateVisit && session == _scopedSession &&
            nonce == _scopedReadNonce && connection == _sqlConnectionString && ReferenceEquals(cursor, _scopedCursor) &&
            ReferenceEquals(document, _estimate) && ReferenceEquals(metadata, _doc);
        bool OwnerCurrent() => SourceCurrent() && EstimateGrid.Items.Contains(row) && row.GroupKey == key && row.GroupMemberIds.SequenceEqual(ids);
        Action<PendingCellOutcome>? preview = null;
        Action<PendingCellOutcome>? moneyPreview=null;
        return SubmitScopedCellAsync(prepared, ids, row.Source.Name, field, input,
            ownerBeforeAdmission: () => (ownerBeforeAdmission?.Invoke() ?? true) && OwnerCurrent() && ScopedIdentityHandoffReady(),
            cellOutcome: outcome =>
            {
                NotifyPendingCellOutcome(preview, outcome);
                if (outcome != PendingCellOutcome.Confirmed && SourceCurrent() &&
                    groupAmount.HasValue && EstimateGrid.Items.Contains(row))row.SetEditAmountPreview(false);
                NotifyPendingCellOutcome(moneyPreview,outcome);
            },
            displayAccepted: () =>
            {
                if (!OwnerCurrent()) return;
                if (groupRates is not null)
                {
                    preview = BeginAdmittedGroupPricePreview(row, field, ids, key,
                        ids.Count > SqlPurchasePriceKeyCommand.MaxInteractivePurchaseMembers, groupAmount,
                        groupRates.Uniform, groupRates.Rates.ContainsKey, id => groupRates.Rates[id], SourceCurrent);
                }
                // Only an exact canonical postimage can cover dependent KP
                // totals. Linked owners without that proof retain full readback.
                if (groupMoney is not null && ReferenceEquals(groupMoney.Basis, document))
                    moneyPreview=BeginAdmittedFinancialFooterPreview(document,groupMoney.Document,SourceCurrent);
                else if(linkedGroupMoney is {} linked && document is {MoneyFromStages:false})
                    moneyPreview=BeginAdmittedFinancialFooterPreview(document,linked,SourceCurrent);
            },preparedRecovery:preparedRecovery);
    }

    // The click owns these physical IDs. A later selection never retargets
    // either the local paint or the prepared command.
    private Action<PendingCellOutcome> BeginScopedColorPreview(IReadOnlySet<long> targets, string color,
        EditableEstimateRow? physical = null, IReadOnlyList<EditableEstimateRow>? physicalRows = null)
    {
        ClearScopedColorPreviews();
        var settle = new List<Action<PendingCellOutcome>>();
        void Complete(PendingCellOutcome outcome)
        {
            foreach (var finish in settle) NotifyPendingCellOutcome(finish, outcome);
        }
        try
        {
            IEnumerable<EditableEstimateRow> rows=physicalRows is not null ? physicalRows :
                physical is null ? EstimateGrid.Items.OfType<EditableEstimateRow>() : [physical];
            foreach (var row in rows)
            {
                if (row.IsTypeHeader || row.IsPendingInsert) continue;
                if (row.IsGroup ? !row.GroupMemberIds.All(targets.Contains)
                    : row.IsSystem || !targets.Contains(row.Id)) continue;
                _scopedColorPreviewRows.Add(row);
                settle.Add(row.BeginColorPreview(color));
            }
            return Complete;
        }
        catch
        {
            Complete(PendingCellOutcome.Rejected);
            throw;
        }
    }

    private void ClearScopedEstimatePricePreviews()
    {
        _clearPreparedGroupPricePreview?.Invoke();
        var group = _scopedGroupPricePreview;
        _scopedGroupPricePreview = null;
        var groups=_scopedEstimateGroupPreviewRows.ToArray();
        _scopedEstimateGroupPreviewRows.Clear();
        if(group is not null && !groups.Contains(group,ReferenceEqualityComparer.Instance))ClearGroup(group);
        foreach(var header in groups) ClearGroup(header);
        foreach (var row in _rows) row.ClearPricePreview();
        ClearScopedColorPreviews();

        static void ClearGroup(EditableEstimateRow header)
        {
            header.ClearPricePreview();
            header.SetEditAmountPreview(false);
        }
    }

    private void ClearScopedColorPreviews()
    {
        var rows = _scopedColorPreviewRows.ToArray();
        _scopedColorPreviewRows.Clear();
        foreach (var row in rows) row.ClearColorPreview();
    }

    // Status publication cannot turn a successfully committed operation into a rejected write.
    private static void NotifyPendingCellOutcome(Action<PendingCellOutcome>? callback, PendingCellOutcome outcome)
    {
        try { callback?.Invoke(outcome); }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
    }
}
