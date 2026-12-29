using System.ComponentModel;
using System.Data;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class ActsEditorView
{
    // Keep the normal editor read-only for legacy commands. Only exact displayed
    // originals from the same owned Snapshot authorize these narrow inputs.
    private sealed record ScopedActInputs(
        Dictionary<ActChargeKind,SqlActChargeOriginal> Charges,
        Dictionary<long,SqlActQuantityCommand.Original> Quantities,
        SqlActQuantityCommand.Original? FormulaGraph,SqlActQuantityCommand.FullRestOriginal? FullRest,
        SqlActSignatureCommand.Original? Signature,SqlActSignatureCommand.Original? Deletion,
        SqlActPropertiesCommand.Native? Properties,SqlActAdjustmentCommand.Original? Adjustment,bool ExtrasEnabled,bool ExtraDeletionEnabled,bool ExtraEditEnabled,
        SqlActChargeOriginal? ExtraEditHeader,string? DeletionUnavailable,bool HasStoredFormula,
        SqlActQuantityCommand.Original? ExtraDeleteOnlyGraph,
        (long PositionId,SqlActChargeOriginal Header)? SpecialEmptyDelete,
        IReadOnlyDictionary<long,SqlActExtraCommand.Original>? ManualDeletes = null);
    private bool _scopedEditable;
    private ScopedActInputs? _scopedInputs;
    private readonly Guid _scopedSession=Guid.NewGuid();
    private SqlWriteFeedCursor? _scopedHistoryCursor;
    private long _scopedHistoryActId;
    private ContractCellSaveQueue? _scopedQueue;
    private readonly OrderedWriteGate _scopedOrder=new();
    private sealed record ScopedHistory(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result);
    private readonly List<ScopedHistory> _scopedUndo=new(), _scopedRedo=new();
    private sealed record ScopedPending(SqlWritePreparedCommand Command,string Input,int Direction,SqlWriteFeedCursor Cursor,
        string ConnectionString,string Nonce,int ContractId,long ActId,Window Owner,bool OrdinaryHistoryReadback,
        ScopedHistory? HistorySource,SqlWriteFeedCursor? HistoryCursor,PayableRemoval? Removal=null)
    {
        internal ActInputOwner? DisplayOwner {get;init;}
        internal Task<ContractCellSaveQueue.Receipt>? PreviewReceipt {get;set;}
        internal IReadOnlyDictionary<long,(double Qty,double Price)>? PreviewRows {get;set;}
    }
    private sealed record ScopedConfirmedAct(ScopedPending Pending,SqlWriteReceipt Receipt,
        long CreatedActId,long CreatedPositionId)
    {
        public ScopedConfirmedAct[] Earlier { get; init; }=[];
    }
    private ScopedPending? _scopedPending;
    private readonly Func<ScopedPending,Task<SqlWriteExecutionResult>> _reconcileScopedAct;
    private static Task<SqlWriteExecutionResult> ReconcileScopedActAsync(ScopedPending pending) =>
        Task.Run(()=>SqlWriteExecutor.ReconcileOwnedSchema32(pending.ConnectionString,pending.Nonce,pending.Command.Intent));
    private bool _scopedExtraQuantityPreparing;
    private object? _scopedFormulaQuantityPreparation;
    // Confirmed SQL, unverified local history. This is read evidence, never a write to replay.
    private ScopedConfirmedAct? _scopedHistoryReadback;
    private ScopedConfirmedAct? ScopedHistoryReadbackFor(long requested) =>
        _scopedHistoryReadback is { } own && own.Pending.ActId==requested &&
        own.Pending.ContractId==_contractId && own.Pending.Nonce==_scopedReadNonce &&
        own.Pending.ConnectionString==_connectionString ? own : null;
    private ReferenceWindowOperation.AncestorCloseLease? _scopedWriteCloseGuard;
    internal Task? ScopedWriteCompletion { get; private set; }

    private bool ScopedCommandReady => IsVisible && ScopedCommandContextReady;
    private bool ScopedCommandContextReady => _scopedFormulaQuantityPreparation is null && _actCells is null && _scopedEditable && _scopedReadNonce is not null &&
        ScopedReadCursor is { IsPartial:false } cursor && _scopedActFeedCursor is { IsPartial:false } observed &&
        observed.IsCompletedContinuationOf(cursor) &&
        (_scopedActLaunchCursor is null || cursor.IsCompletedContinuationOf(_scopedActLaunchCursor)) &&
        _scopedHistoryReadback is null && _scopedPending is null && (_scopedQueue?.PendingCount ?? 0)==0 &&
        IsLoaded && !_building && !_loadingAct && !_actLoadRequired && !_loadFailed &&
        !ActWritePending && !_exportInProgress;
    private bool ScopedCanSubmit => ScopedCommandReady && _scopedInputs is not null && !_signed;
    private bool ScopedSignatureCanSubmit => ScopedCommandReady && _scopedInputs?.Signature is not null;
    private bool ScopedCreateCanSubmit => ScopedCommandReady && _scopedCreationEnabled;
    private bool ScopedDeleteCanSubmit => ScopedCanSubmit && _scopedInputs?.Deletion is not null;
    private bool ScopedPropertiesCanSubmit => ScopedCanSubmit && _scopedInputs?.Properties is not null;
    private bool ScopedAdjustmentCanSubmit => ScopedCanSubmit && _scopedInputs?.Adjustment is not null;
    private bool ScopedExtraCanSubmit => ScopedCanSubmit && _scopedInputs?.ExtrasEnabled==true &&
        !ScopedChargeHasPendingInput();

    private bool ScopedExtraEditCanSubmit => ScopedCanSubmit && _scopedInputs?.ExtraEditEnabled==true &&
        !ScopedChargeHasPendingInput();

    private bool ScopedExtraDeleteCanSubmit => ScopedCanSubmit && _scopedInputs?.ExtraDeletionEnabled==true &&
        !ScopedChargeHasPendingInput();

    private bool ScopedExtraRowAvailable(KsRowVm row) => ScopedExtraDeleteCanSubmit &&
        row.OutOfKp && row.InAct && !row.IsSection;

    private bool RequiresPayableDeletion => _details is { } details &&
        (details.ManualTotalCents>=0 || details.SmrBySystem || !string.IsNullOrEmpty(details.SectionAmountsJson));

    private bool SupportsSavedEmptyExtras => _sheet is {Form.Length:0} && Current is {GrossAdjustmentCents:0} &&
        _details is {Signed:false,ContractLocked:false,ManualTotalCents:-1,SmrBySystem:false} details &&
        string.IsNullOrEmpty(details.SectionAmountsJson);

    private static bool IsSavedEmptyExtra(SqlServerActs.ActSheetRow row) =>
        row is {OutOfKp:true,LineId:>0,NativeLineBits:(0L,_,0L),QtyByKp:0m,ClosedByOthers:0m,LineFormula.Length:0};

    private static bool NestedPayableGroup(SqlServerActs.ActSheetData sheet,SqlServerActs.ActSheetRow[] rows) =>
        // The label is presentation-only here. Reuse the native shape/order
        // validator; the Snapshot reader still proves raw names and membership.
        SqlActExtraCommand.ValidPayableHierarchy(
            sheet.Systems.Select(s=>(s.SystemId,s.Label,s.ParentId)).ToArray(),
            sheet.Systems.Select(s=>s.SystemId).ToHashSet(),rows.Select(r=>r.SystemId).ToHashSet());

    private static bool IsManualPayableCandidate(SqlServerActs.ActSheetRow row) =>
        row is {OutOfKp:true,LineId:>0,NativeLineBits:{ } bits} && bits.WorkPrice==0 &&
        (bits.Qty==0L || BitConverter.Int64BitsToDouble(bits.Qty)>0.000001d) &&
        SqlActExtraCommand.IsPrivateRemovalPrice(BitConverter.Int64BitsToDouble(bits.Price));

    private static SqlServerActs.ActSheetRow[] ManualDeleteCandidates(SqlServerActs.ActSheetData sheet)
    {
        var empty=sheet.Positions.Where(IsSavedEmptyExtra).Take(2).ToArray();
        var legacy=empty.Length==1 ? empty : [];
        var extras=sheet.Positions.Where(p=>p.OutOfKp && p.LineId.HasValue)
            .Take(SqlActExtraCommand.MaxOriginalRows+1).ToArray();
        if(extras.Length is 0 or >SqlActExtraCommand.MaxOriginalRows ||
            extras.Length>1 && sheet.Systems.Any(s=>s.IsSub || s.ParentId!=0) && !NestedPayableGroup(sheet,extras) ||
            extras.Any(row=>!IsManualPayableCandidate(row))) return legacy;
        return extras;
    }

    private bool CanDeleteSavedEmptyExtra(KsRowVm row) =>
        !row.IsSection && row.OutOfKp && row.InAct &&
        (SpecialEmptyDeleteHeader(row.PositionId) is not null &&
            (!_sharedExtraIds.Contains(row.PositionId) || _scopedInputs?.ManualDeletes?.ContainsKey(row.PositionId)==true) ||
            !_sharedExtraIds.Contains(row.PositionId) && ScopedExtraDeleteCanSubmit && SupportsSavedEmptyExtras && _sheet!.Positions.Any(position=>
                position.PositionId==row.PositionId && position.SystemId==row.SystemId && IsSavedEmptyExtra(position)));

    private SqlActChargeOriginal? SpecialEmptyDeleteHeader(long positionId) =>
        !ScopedCanSubmit || ScopedChargeHasPendingInput() ? null :
        _scopedInputs?.ManualDeletes?.GetValueOrDefault(positionId)?.Header ??
            (_scopedInputs?.SpecialEmptyDelete is { } special && special.PositionId==positionId ? special.Header : null);

    // The full special-form graph owns exact extra quantities, peer lines,
    // the financial header and terminal DS/charge proof. Do not
    // grant the narrow extra add/delete writer merely to edit a quantity.
    private bool ScopedExtraQuantityRowAvailable(KsRowVm row) =>
        (_scopedInputs?.ExtraDeleteOnlyGraph is null && ScopedExtraRowAvailable(row)) ||
        ScopedExtraEditCanSubmit && row.OutOfKp && row.InAct && !row.IsSection &&
        _scopedInputs?.FormulaGraph is {FullFormulaScope:true} graph &&
        (graph.Header.Identity.SpecialForm is not null ? graph.SpecialWork is not null :
            graph.HasManualFinancialSettings || graph.AllowExtraFinancialMetadata || graph.AllowChildStage) &&
        graph.FixedExtras.Any(line=>line.PositionId==row.PositionId);

    private bool ScopedExtraEditRowAvailable(KsRowVm row) => ScopedExtraEditCanSubmit &&
        row.OutOfKp && row.InAct && !row.IsSection;

    private async Task<SqlActExtraCommand.Original> ReadScopedExtraAsync(ActCommandTarget target,
        SqlServerActs.ActSheetData sheet,long systemId,long? linkedDeletionTarget=null,bool captureFormulaEffects=false,
        string deletionInputFormula="",long? protectedEditTarget=null,long? positiveQuantityTarget=null)
    {
        bool Ready()=>protectedEditTarget.HasValue?ScopedExtraEditCanSubmit:
            linkedDeletionTarget.HasValue?ScopedExtraDeleteCanSubmit:ScopedExtraCanSubmit;
        if(!Ready() || !IsCurrentReadCommand(target) || !ReferenceEquals(_sheet,sheet))
            throw new InvalidOperationException("Контекст доппозиции изменился. Обновите КС.");
        var expectedAgreementId = _scopedActAgreementId;
        SqlActQuantityCommand.Original? DisplayedGraph()=>_scopedInputs?.FormulaGraph ??
            (linkedDeletionTarget.HasValue ? _scopedInputs?.ExtraDeleteOnlyGraph : null);
        var displayedGraph=DisplayedGraph();
        var displayedExtraHeader=protectedEditTarget.HasValue?_scopedInputs?.ExtraEditHeader:
            linkedDeletionTarget.HasValue && displayedGraph is {Header.Identity.GrossAdjustmentCents:not 0L}
                ? displayedGraph.Header : null;
        var basis=await SqlActExtraCommand.CaptureForSheetAsync(target.ConnectionString,target.ScopedNonce!,
            target.ContractId,target.ActId,systemId,sheet,target.ScopedCursor!.ProtocolEpoch,
            linkedDeletionTarget:linkedDeletionTarget,captureFormulaEffects:captureFormulaEffects,
            deletionInputFormula:deletionInputFormula,protectedEditTarget:protectedEditTarget,
            expectedGrossAdjustmentCents:displayedExtraHeader?.Identity.GrossAdjustmentCents??0L,
            positiveQuantityTarget:positiveQuantityTarget,
            allowDeletionFinancialMetadata:linkedDeletionTarget.HasValue && displayedGraph?.AllowExtraFinancialMetadata==true,
            allowDeletionChildStage:linkedDeletionTarget.HasValue && displayedGraph?.AllowChildStage==true);
        if(!Ready() || !IsCurrentReadCommand(target) || !ReferenceEquals(_sheet,sheet) ||
            expectedAgreementId != _scopedActAgreementId ||
            !ReferenceEquals(DisplayedGraph(),displayedGraph) ||
            protectedEditTarget.HasValue && !ReferenceEquals(_scopedInputs?.ExtraEditHeader,displayedExtraHeader))
            throw new InvalidOperationException("Контекст доппозиции изменился. Обновите КС.");
        if (expectedAgreementId is long agreement && basis.Header.Identity.AgreementId != agreement)
            throw new SqlWriteDependencyException("Изменилась юридическая принадлежность КС-2. Откройте договор заново.");
        if(displayedExtraHeader is not null &&
            (!displayedExtraHeader.Identity.SameNative(basis.Header.Identity) ||
                !displayedExtraHeader.Value.Equals(basis.Header.Value)))
            throw new SqlWriteDependencyException("Изменились финансовые реквизиты КС. Обновите КС перед правкой.");
        SqlActQuantityCommand.RequireDisplayedExtraLines(displayedGraph,sheet,basis);
        return basis;
    }

    private Action? _removeExtraCreationDraft;

    // A passive overlay, not a row: it has no position ID, editor, selection, print or undo route.
    private Action? ShowExtraCreationDraft(SqlServerActs.ActSheetData sheet,string name,string unit,
        decimal qty,decimal price,bool copy)
    {
        if(Current is not { Signed:false } act || _scopedReadNonce is null ||
            sheet.NativeOwner!=(_contractId,act.Id) || Window.GetWindow(this) is not {IsLoaded:true} owner) return null;
        var source=ActGrid.ItemsSource; var cursor=ScopedReadCursor;
        bool CurrentView()=>IsVisible && EditorRoot.IsVisible && ReferenceEquals(Window.GetWindow(this),owner) &&
            ReferenceEquals(Current,act) && ReferenceEquals(_sheet,sheet) && ReferenceEquals(ScopedReadCursor,cursor) &&
            ReferenceEquals(ActGrid.ItemsSource,source);
        if(!CurrentView()) return null;

        _removeExtraCreationDraft?.Invoke();
        var label=new TextBlock {
            Text=(copy ? "Черновик копии: " : "Черновик доппозиции: ")+name+" · "+Qty(qty)+" "+unit+" · "+Money.Format(price)+" ₽/ед.",
            TextTrimming=TextTrimming.CharacterEllipsis, Padding=LayoutSpacing.Get("LayoutActExtraDraftLabelPadding"),
            VerticalAlignment=VerticalAlignment.Bottom, HorizontalAlignment=HorizontalAlignment.Left,
            Margin=new Thickness(6,0,SystemParameters.VerticalScrollBarWidth+5,SystemParameters.HorizontalScrollBarHeight+3),
            IsHitTestVisible=false,Focusable=false };
        label.SetResourceReference(TextBlock.BackgroundProperty,SystemColors.InfoBrushKey);
        label.SetResourceReference(TextBlock.ForegroundProperty,SystemColors.InfoTextBrushKey);
        Grid.SetRow(label,Grid.GetRow(ActGrid));
        Panel.SetZIndex(label,1);
        void Clear()
        {
            label.LayoutUpdated-=Check;
            label.IsVisibleChanged-=VisibilityChanged;
            label.Unloaded-=UnloadedDraft;
            if(_removeExtraCreationDraft==Clear) _removeExtraCreationDraft=null;
            EditorRoot.Children.Remove(label);
        }
        void Check(object? sender,EventArgs e) { if(!CurrentView()) Clear(); }
        void VisibilityChanged(object sender,DependencyPropertyChangedEventArgs e) { if(!label.IsVisible) Clear(); }
        void UnloadedDraft(object sender,RoutedEventArgs e)=>Clear();
        _removeExtraCreationDraft=Clear;
        label.LayoutUpdated+=Check;
        label.IsVisibleChanged+=VisibilityChanged;
        label.Unloaded+=UnloadedDraft;
        EditorRoot.Children.Add(label);
        return Clear;
    }

    private async Task SubmitScopedExtraAsync(SqlActExtraCommand command,string input,PayableRemoval? removal=null)
    {
        var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
        Action? clear=null;
        try
        {
            if(command.CreationDraft is { } draft && _sheet is { } sheet)
                clear=ShowExtraCreationDraft(sheet,draft.Name,draft.Unit,Money.FromDouble(draft.Qty),
                    Money.FromDouble(draft.Price),command.RequiresTerminalClone);
            await BeginScopedActWrite(prepared,input,previewQuantities:true,removal:removal);
        }
        finally { clear?.Invoke(); }
    }

    private async Task DeleteScopedExtraAsync(KsRowVm row,ActCommandTarget target,Func<bool> current)
    {
        try
        {
            var special=SpecialEmptyDeleteHeader(row.PositionId);
            bool CurrentTarget()=>current() && (special is null ? !RequiresPayableDeletion && ScopedExtraRowAvailable(row) :
                CanDeleteSavedEmptyExtra(row) && ReferenceEquals(SpecialEmptyDeleteHeader(row.PositionId),special));
            if(!CurrentTarget() || _sheet is not { } sheet) return;
            var manual=_scopedInputs?.ManualDeletes?.GetValueOrDefault(row.PositionId);
            if(manual is not null && (manual.LinkedDeletionTarget!=row.PositionId || !ReferenceEquals(manual.Header,special)))
                manual=null;
            var basis=manual ?? (special is null ? await ReadScopedExtraAsync(target,sheet,row.SystemId,row.PositionId) :
                await SqlActExtraCommand.CaptureForSheetAsync(target.ConnectionString,target.ScopedNonce!,
                    target.ContractId,target.ActId,row.SystemId,sheet,target.ScopedCursor!.ProtocolEpoch,
                    linkedDeletionTarget:row.PositionId,captureSpecialEmptyHeader:true));
            if(!CurrentTarget() || !IsCurrentReadCommand(target) || !ReferenceEquals(_sheet,sheet)) return;
            if(_scopedActAgreementId is long agreement && basis.Header.Identity.AgreementId!=agreement)
                throw new SqlWriteDependencyException("Изменилась юридическая принадлежность КС-2. Откройте договор заново.");
            if(special is not null && manual is null)
            {
                if(!SqlActExtraCommand.SameSpecialEmptyHeader(special,basis.Header))
                    throw new SqlWriteDependencyException("Изменились реквизиты или суммы особой формы. Обновите КС-2.");
                SqlActQuantityCommand.RequireDisplayedExtraLines(null,sheet,basis);
            }
            var id=row.PositionId;
            var details=_details;
            var (command,removal)=await Task.Run(()=>
            {
                var delete=SqlActExtraCommand.Delete(target.ScopedNonce!,basis,id,Guid.NewGuid(),_scopedSession);
                return (delete,delete.PayableAfter is null ? null : PlanPayableRemoval(sheet,details,basis,delete,id));
            });
            if(!CurrentTarget() || !IsCurrentReadCommand(target) || !ReferenceEquals(_sheet,sheet)) return;
            var warning=manual is not null || basis.Lines.Any(line=>line.PositionId==id && line.Qty==0d)
                ? "\n\nУдаление нельзя отменить." : "";
            if(command.PayableAfter is { } money)
                warning="\nМатериалы после удаления: "+Money.Format(money.Materials)+
                    (basis.Header.Identity.ManualTotalCents>=0 ? ". Ручной итог к оплате: " : ". Итог к оплате: ")+
                    Money.Format(money.Gross)+"."+warning;
            if(!Confirm("Удаление доппозиции","Удалить из КС-2 позицию «"+row.Name+"»?"+warning)) return;
            if(!CurrentTarget() || !GridEditInteraction.TryCommitEditor(ActGrid) || !CurrentTarget()) return;
            await SubmitScopedExtraAsync(command,"Удаление доппозиции: "+row.Name,removal);
        }
        catch(Exception ex) { SetStatus("Доппозиция: "+ex.Message,true); }
    }

    private static ScopedActInputs ReadScopedActInputs(SqlConnection conn,SqlTransaction tx,int contractId,long actId,
        SqlServerActs.ActSheetData sheet,SqlServerActs.ActDetails details,ContractTotals totals,
        IReadOnlyList<SqlServerActs.ActInfo> acts,CancellationToken token,IReadOnlySet<string> enabled,
        Action<CrashOrigin>? readPhase=null)
    {
        readPhase?.Invoke(CrashOrigin.Ks2ReadSignature);
        // The act list already came from the same owned Snapshot. Seed one
        // read-only native model; the legal readers resolve membership again
        // only until they possess a complete financial authority.
        var readModel=new SqlKsReadModel(conn,tx,contractId,acts);
        var extraGrossAdjustment=acts.Single(a=>a.Id==actId).GrossAdjustmentCents;
        var grossAdjustment=sheet.Form.Length!=0 ? extraGrossAdjustment : 0L;
        var charges=new Dictionary<ActChargeKind,SqlActChargeOriginal>();
        var quantities=new Dictionary<long,SqlActQuantityCommand.Original>();
        SqlActSignatureCommand.Original? signature=null,deletion=null;
        string? deletionUnavailable=null;
        if(enabled.Contains(SqlActSignatureCommand.FixtureKind) ||
            !details.Signed && enabled.Contains(SqlActLifecycleCommand.FixtureKind))
            try
            {
                var original=SqlActSignatureCommand.FromProjection(conn,tx,contractId,actId,
                    acts.Single(a=>a.Id==actId),details,sheet,token,captureDeletion:false,captureSignatureLinkedFinancial:true,readModel:readModel);
                if(enabled.Contains(SqlActSignatureCommand.FixtureKind) &&
                    original is { SignatureLegalScope:not null, LegalNativeGraph:not null } &&
                    (!original.RequiresEditableSpecialDraft ||
                        enabled.Contains(SqlActAdjustmentCommand.FixtureKind)))
                    signature=original;
                if(!details.Signed && enabled.Contains(SqlActLifecycleCommand.FixtureKind))
                    try
                    {
                        var captured=SqlActLifecycleCommand.CaptureDeletionEvidence(conn,tx,original,token);
                        if(captured.Header.Identity.ExplicitGroup is not null || captured.LegalScope is not null)
                            _=SqlServerKsExplicitGroups.PlanDraftDeletion(captured.LegalScope ??
                                throw new SqlWriteDependencyException("Нет проверенного состава КС-3."),contractId,actId);
                        deletion=captured;
                    }
                    catch(InvalidOperationException ex) { deletionUnavailable=ex.Message; }
            }
            catch(SqlWriteDependencyException)
            {
                // The exact signature projection already refused this Snapshot. Do not retry
                // the same reader or treat the separate deletion projection as permission to sign.
                if(!details.Signed && enabled.Contains(SqlActLifecycleCommand.FixtureKind))
                    try
                    {
                        deletion=SqlActLifecycleCommand.CaptureLinkedDeletionEvidence(conn,tx,contractId,actId,
                            acts.Single(a=>a.Id==actId),details,sheet,token,readModel);
                    }
                    catch(Exception ex) when(ex is InvalidOperationException or System.IO.InvalidDataException or
                        FormatException or OverflowException or System.Text.Json.JsonException or ArgumentException)
                    { deletionUnavailable=ex is SqlWriteDependencyException ? ex.Message : null; }
            }
        readPhase?.Invoke(CrashOrigin.Ks2ReadCharges);
        if(!details.Signed && enabled.Contains(SqlActChargeCommand.FixtureKind))
        {
            var fields=Enum.GetValues<SqlActChargeField>()
                .Where(field=>SqlActChargeOriginal.SupportsMode(field,details.SmrMode,
                    !string.IsNullOrEmpty(details.SectionAmountsJson))).ToArray();
            if(fields.Length>0)
                try
                {
                    foreach(var original in SqlActChargeOriginal.ReadEditable(conn,tx,contractId,actId,fields,token,
                        expectedGrossAdjustmentCents:grossAdjustment,freshLines:signature??deletion,readModel:readModel))
                        charges.Add(Enum.Parse<ActChargeKind>(original.Field.ToString()),original);
                }
                catch(SqlWriteDependencyException) { charges.Clear(); } // unsupported legal scope: view only
        }
        readPhase?.Invoke(CrashOrigin.Ks2ReadQuantities);
        SqlActQuantityCommand.Original? graph=null;
        var hasExistingExtra=sheet.Positions.Any(row=>row.OutOfKp && row.LineId.HasValue);
        var hasFormula=sheet.Positions.Any(row=>!string.IsNullOrEmpty(row.LineFormula));
        var formulaSources=new HashSet<long>();
        var formulaSourcesComplete=true;
        void ExcludeFormula(long id,string? formula)
        {
            if(string.IsNullOrEmpty(formula))return;
            if(formula.Length>SqlActQuantityCommand.MaxFormulaCharacters)
            { formulaSourcesComplete=false;return; }
            // An expression owner needs the graph even for a constant.
            // Every transitive dependency on a literal starts at a direct
            // native incoming reference to its stable position ID.
            formulaSources.Add(id);
            formulaSources.UnionWith(ActQuantityFormulas.StoredReferenceIds(formula));
        }
        if(hasFormula)
            foreach(var row in sheet.Positions)ExcludeFormula(row.PositionId,row.LineFormula);
        // Only extend the complete graph for existing extras in a reviewed
        // adjusted special form. Full-rest separately requires an exact charge balance.
        var adjustedExtraGraph=grossAdjustment!=0 && details.SmrMode!="pos" && hasExistingExtra;
        var manualSmr=SqlActChargeOriginal.SupportsMode(SqlActChargeField.Smr,details.SmrMode);
        var quantityAdapter=enabled.Contains(SqlActQuantityCommand.FixtureKind);
        var extraAdapter=!details.Signed && enabled.Contains(SqlActExtraCommand.FixtureKind);
        // Special-form deletion needs the exact graph as read evidence even
        // when this installation uses only the existing extra writer.
        if(!details.Signed && (quantityAdapter || extraAdapter && hasExistingExtra && sheet.Form.Length!=0) &&
            (manualSmr || details.SmrMode=="pos"))
        {
            var ids=sheet.Positions.Where(row=>!row.OutOfKp).Select(row=>row.PositionId).ToArray();
            if(ids.Length<=SqlActQuantityCommand.MaxFormulaRows &&
                (ids.Length!=0 || sheet.Positions.Any(row=>row.OutOfKp && row.LineQty>0)))
                try
                {
                    graph=SqlActQuantityCommand.Read(conn,tx,contractId,actId,ids,token,fullFormulaScope:true,
                        expectedGrossAdjustmentCents:details.SmrMode=="pos" || adjustedExtraGraph ? grossAdjustment : 0L,
                        tryExtraFinancialMetadata:true,
                        tryOrdinaryInitialOnly:!hasExistingExtra && details.SmrMode=="sum",readModel:readModel);
                }
                catch(SqlWriteDependencyException) { /* incomplete graph stays unsupported */ }

            // Reuse the full native capture for narrow plain edits. Larger
            // formula-free sheets keep the existing bounded batch capture.
            if(graph is not null && quantityAdapter)
            {
                var otherByPosition=graph.OtherLines.ToLookup(other=>other.PositionId);
                var independentFormulaRows=hasFormula && formulaSourcesComplete && !graph.AllowExtraFinancialMetadata && !graph.AllowChildStage &&
                    SqlActQuantityCommand.SupportsIndependentFormulaQuantityHeader(graph.Header);
                if(independentFormulaRows)
                {
                    foreach(var row in graph.Rows)ExcludeFormula(row.PositionId,row.Formula);
                    foreach(var row in graph.FixedExtras)ExcludeFormula(row.PositionId,row.Formula);
                }
                foreach(var row in graph.Rows)
                    quantities.Add(row.PositionId,new(graph.Header,[row],otherByPosition[row.PositionId].ToArray())
                    {
                        AllowUnrelatedFormulas=independentFormulaRows && formulaSourcesComplete && !formulaSources.Contains(row.PositionId)
                    });
            }
            else if(quantityAdapter && manualSmr && formulaSourcesComplete)
                try
                {
                    var plainIds=hasFormula ? ids.Where(id=>!formulaSources.Contains(id)).ToArray() : ids;
                    foreach(var basis in SqlActQuantityCommand.ReadPlainBatches(conn,tx,contractId,actId,plainIds,token,
                        tryOrdinaryInitialOnly:!hasExistingExtra && details.SmrMode=="sum",readModel:readModel,
                        allowUnrelatedFormulas:hasFormula))
                    {
                        var otherByPosition=basis.OtherLines.ToLookup(other=>other.PositionId);
                        foreach(var row in basis.Rows)
                            quantities.Add(row.PositionId,new(basis.Header,[row],otherByPosition[row.PositionId].ToArray())
                                {AllowUnrelatedFormulas=basis.AllowUnrelatedFormulas});
                    }
                }
                catch(SqlWriteDependencyException) { /* unsupported header stays read-only */ }
        }
        readPhase?.Invoke(CrashOrigin.Ks2ReadFullRest);
        SqlActQuantityCommand.FullRestOriginal? fullRest=null;
        if(quantityAdapter && graph is {Rows.Length:>0} && enabled.Contains(SqlActChargeCommand.FixtureKind))
            try
            {
                // The grouped metadata originals never enable individual charge inputs.
                if(graph.AllowExtraFinancialMetadata && graph.Header.Identity.SectionJson.Length==0)
                    fullRest=SqlActQuantityCommand.CaptureFullRest(graph,totals,acts,
                        SqlActChargeOriginal.ReadGroup(conn,tx,contractId,actId,SqlActQuantityCommand.FullRestFields(graph),token,
                            requireUnstaged:!graph.AllowChildStage,allowExtras:true,allowSpecialForms:true,
                            expectedGrossAdjustmentCents:grossAdjustment,allowAdjustedSpecialForms:grossAdjustment!=0,fullRestGraph:graph,readModel:readModel));
                else if(charges.Count>0)
                    fullRest=SqlActQuantityCommand.CaptureFullRest(graph,totals,acts,charges.Values);
            }
            catch(SqlWriteDependencyException) { /* incomplete balance: do not enable full-rest */ }
        readPhase?.Invoke(CrashOrigin.Ks2ReadProperties);
        SqlActPropertiesCommand.Native? properties=null;
        if(!details.Signed && enabled.Contains(SqlActPropertiesCommand.FixtureKind) &&
            acts.SingleOrDefault(a=>a.Id==actId) is { } propertiesAct)
            try { properties=SqlActPropertiesCommand.ReadNative(conn,tx,contractId,actId,token,propertiesAct,sheet.Form,signature??deletion,readModel); }
            catch(SqlWriteDependencyException) { /* unsupported properties scope */ }
        readPhase?.Invoke(CrashOrigin.Ks2ReadAdjustment);
        SqlActAdjustmentCommand.Original? adjustment=null;
        if(!details.Signed && enabled.Contains(SqlActAdjustmentCommand.FixtureKind))
            try { adjustment=SqlActAdjustmentCommand.FromProjection(conn,tx,contractId,actId,
                acts.Single(a=>a.Id==actId),details,sheet,token,charges.Values,graph,signature??deletion,properties,readModel); }
            catch(SqlWriteDependencyException) { /* unsupported financial shape */ }
        // No per-section SQL reads in the ordinary load. Capture the selected
        // section only when the corresponding modal command is requested.
        // Extended deletion needs the exact displayed financial and line
        // graph, not the header-only metadata edit capability. Add keeps
        // the original ordinary admission independently of deletion.
        readPhase?.Invoke(CrashOrigin.Ks2ReadExtras);
        var ordinaryExtraScope=!details.SmrBySystem && details.ManualTotalCents==-1 &&
            string.IsNullOrEmpty(details.SectionAmountsJson) &&
            graph?.AllowExtraFinancialMetadata!=true && graph?.AllowChildStage!=true;
        var completeExtraGraph=graph is {FullFormulaScope:true,FixedExtras.Count:>0,
            Header.Identity.SmrMode:"pos" or "sum" or "percent" or "systems"} &&
            graph.Header.Identity.GrossAdjustmentCents==extraGrossAdjustment &&
            (sheet.Form.Length==0 ? extraGrossAdjustment==0 :
                graph is {SpecialWork:not null,Header.Identity.SpecialForm:not null});
        var extraDeletion=extraAdapter && (extraGrossAdjustment==0 && sheet.Form.Length==0 && ordinaryExtraScope ||
            completeExtraGraph);
        // Keep the existing linked-formula graph admission for ordinary
        // extra operations. Metadata-only edit never grants Add or Delete.
        var extraFormulas=graph is not null ||
            !sheet.Positions.Any(row=>row.OutOfKp && row.LineFormula?.Contains('@')==true);
        var extras=extraDeletion && extraFormulas && sheet.Form.Length==0 && ordinaryExtraScope;
        SqlActChargeOriginal? extraEditHeader=null;
        (long PositionId,SqlActChargeOriginal Header)? specialEmptyDelete=null;
        var specialEmptyCandidate=graph is null && extraAdapter && sheet.Form.Length!=0 && extraGrossAdjustment==0 &&
            ordinaryExtraScope && (details.SmrMode=="pos" || manualSmr) && !hasFormula &&
            sheet.Positions.Where(IsSavedEmptyExtra).Take(2).ToArray() is [var candidate] &&
            sheet.Positions.Any(p=>p.SystemId==candidate.SystemId && !p.OutOfKp && p.LineId>0 &&
                p.LineQty>0m && p.LinePrice>0m) ? candidate : null;
        // Name/price/order never rewrite the quantity graph. The selected
        // section reader validates stored references and every native act
        // line, even when the full quantity writer is not available.
        if(extraAdapter && (extraGrossAdjustment==0 || sheet.Form.Length!=0) &&
            (!extras && hasExistingExtra || graph is null && (extraDeletion || hasExistingExtra)))
            try
            {
                // Capture the exact financial header in the displayed
                // Snapshot, not for the first time after the user's click.
                // Reuse a complete unstaged graph's header when available.
                var header=graph is { } captured &&
                    captured.Header.Identity.GrossAdjustmentCents==extraGrossAdjustment ? captured.Header :
                    SqlActChargeOriginal.ReadGroup(conn,tx,contractId,actId,[SqlActChargeField.Pnr],token,
                        requireUnstaged:false,allowExtras:true,allowSpecialForms:true,
                        expectedGrossAdjustmentCents:extraGrossAdjustment,
                        allowAdjustedSpecialForms:extraGrossAdjustment!=0,
                        allowExtraFinancialMetadata:true,captureUnselected:specialEmptyCandidate is not null,
                        captureNativeRequisites:specialEmptyCandidate is not null,readModel:readModel).Single();
                if(specialEmptyCandidate is not null && SqlActExtraCommand.CanDeleteSpecialEmpty(header))
                    specialEmptyDelete=(specialEmptyCandidate.PositionId,header);
                if(header.ExtraFinancialStorageDigest is not null)
                {
                    extras=false;
                    if(!completeExtraGraph || graph?.AllowExtraFinancialMetadata!=true) extraDeletion=false;
                }
                if(hasExistingExtra) extraEditHeader=header;
            }
            catch(SqlWriteDependencyException)
            { extras=extraDeletion=false; /* unsupported financial owner stays read-only */ }
        // A bounded group of extra roots shares one native Snapshot read. No SQL per row;
        // the selected row's numbering and section preview are prepared only on its click.
        Dictionary<long,SqlActExtraCommand.Original>? manualDeletes=null;
        if(extraAdapter && details is { Signed:false,ContractLocked:false,SmrMode:"sum" or "percent" or "systems" or "pos" } &&
            details.Id==actId && details.ContractId==contractId && (extraGrossAdjustment==0 || sheet.Form.Length!=0) &&
            (details.ManualTotalCents>=0 || details.SmrBySystem || !string.IsNullOrEmpty(details.SectionAmountsJson)) &&
            ManualDeleteCandidates(sheet) is {Length:>0} selected)
        {
            Dictionary<long,SqlActExtraCommand.Original>? Capture(SqlServerActs.ActSheetRow[] rows,bool legacyEmptyOnly=false)
            {
                var first=rows[0];
                var act=acts.Single(a=>a.Id==actId);
                // Before removing the last line, the native reader must prove
                // the entire material sum and the existing manual payable.
                var hierarchical=NestedPayableGroup(sheet,rows);
                var lastPrivateLine=rows.Length==1 && first.NativeLineBits is { } bits &&
                    act is {Signed:false,Lines:1} &&
                    SqlActExtraCommand.IsLastPrivateMaterialValue(BitConverter.Int64BitsToDouble(bits.Qty),
                        BitConverter.Int64BitsToDouble(bits.Price),act.Materials) &&
                    (hierarchical || sheet.Systems.Any(s=>s.SystemId==first.SystemId && !s.IsSub && s.ParentId==0));

                try
                {
                    // Even a zero-volume row needs the whole financial proof if
                    // the selected or surviving line has a stored expression.
                    var payable=!legacyEmptyOnly;
                    if(!payable && (extraGrossAdjustment!=0 || lastPrivateLine || rows.Length!=1 || !IsSavedEmptyExtra(first) || hasFormula ||
                        details.SmrBySystem || !string.IsNullOrEmpty(details.SectionAmountsJson))) return null;
                    if(payable && sheet.NativeOwner!=(contractId,actId))
                        throw new SqlWriteDependencyException("Владелец показанного листа КС изменился.");
                    var nested=hierarchical && (rows.Length>1 || lastPrivateLine);
                    var native=SqlActExtraCommand.Read(conn,tx,contractId,actId,first.SystemId,token,
                        linkedDeletionTarget:first.PositionId,allowDeletionFinancialMetadata:true,captureSpecialEmptyHeader:true,
                        expectedGrossAdjustmentCents:extraGrossAdjustment,
                        capturePayableTag:payable,privatePayableOwners:rows.Length>1 ? rows.ToDictionary(r=>r.PositionId,r=>r.SystemId) : null,
                        payableSystems:nested ? sheet.Systems.Select(s=>s.SystemId).ToHashSet() : null,capturePayableHierarchy:nested,
                        payablePositionSystems:nested && rows.Length==1 ? new HashSet<long>{first.SystemId} : null,readModel:readModel);
                    if(payable)
                    {
                        if(native.PayableLegal?.MatchesBasis(act)!=true) return null;
                        native=native with {PayableAct=act};
                    }
                    if(!native.MatchesPayableHierarchy(sheet) || native.Header.Identity.Form!=sheet.Form || native.Header.Identity.ActNumber!=details.Number ||
                        native.Header.Identity.ManualTotalCents!=details.ManualTotalCents || native.Header.Identity.SmrBySystem!=details.SmrBySystem ||
                        native.Header.Identity.SectionJson!=details.SectionAmountsJson || native.AllocationSystems is not null &&
                        (details.Smr!=act.Smr || details.Transport!=act.Transport)) return null;
                    SqlActQuantityCommand.RequireDisplayedExtraLines(null,sheet,native);
                    if(!payable) return SqlActExtraCommand.CanDeleteSavedManualEmpty(native,first.PositionId)
                        ? new Dictionary<long,SqlActExtraCommand.Original>{{first.PositionId,native}} : null;
                    return SqlActExtraCommand.AdmitPrivatePayables(native,rows.Select(row=>row.PositionId),token);
                }
                catch(Exception ex) when(ex is System.IO.InvalidDataException or FormatException or OverflowException or InvalidOperationException or System.Text.Json.JsonException)
                { return null; } // an unproven optional deletion never blocks viewing the act
            }
            manualDeletes=Capture(selected);
            // Preserve the narrower existing unique-empty route when the otherwise independent
            // paid group cannot be proved (e.g. another extra has a procurement reference).
            if(manualDeletes is not {Count:>0} &&
                selected.Where(IsSavedEmptyExtra).Take(2).ToArray() is [var legacyEmpty])
                manualDeletes=Capture([legacyEmpty],legacyEmptyOnly:true);
        }
        return new(charges,quantities,quantityAdapter ? graph : null,fullRest,signature,deletion,properties,adjustment,
            extras,extraDeletion,extras || extraEditHeader is not null,extraEditHeader,deletionUnavailable,hasFormula,
            !quantityAdapter && extraDeletion ? graph : null,specialEmptyDelete,manualDeletes);
    }

    private string ScopedDeleteUnavailableReason()
    {
        if(Current is { Signed:true }) return "Подписанный акт защищён от удаления.";
        if(!_scopedEditable || _ownedLinkedAct is not null)
            return "Откройте приложение, которому принадлежит КС-2.";
        if(_scopedActFeedKinds is { } kinds && !kinds.Contains(SqlActLifecycleCommand.FixtureKind))
            return "Удаление КС-2 недоступно для текущего подключения.";
        if(_scopedInputs is { Deletion:null } inputs)
            return inputs.DeletionUnavailable ?? "Не удалось подтвердить состав акта и связанные записи. Обновите КС-2.";
        return "Завершите ввод или обновите КС-2 перед удалением.";
    }

    private bool CanToggleScopedSmrBySystem =>
        _details is { } details && string.IsNullOrEmpty(details.SectionAmountsJson) &&
        _scopedInputs?.Adjustment is { } basis && basis.Identity.SectionJson.Length == 0 &&
        SqlActAdjustmentCommand.SupportsBySystemForm(basis.Identity);

    private void ApplyScopedInputAccess()
    {
        if(_scopedReadNonce is null) return;
        var admitted=_scopedEditable && _actCells is null && _scopedPending is null && ScopedReadCursor is { } cursor &&
            (_scopedActLaunchCursor is null || cursor.IsCompletedContinuationOf(_scopedActLaunchCursor));
        var available=admitted && !_signed;
        SignedCheck.IsEnabled=admitted && _scopedInputs?.Signature is not null;
        PropsButton.IsEnabled=available && _scopedInputs?.Properties is not null;
        SmrBySystemCheck.IsEnabled=available && CanToggleScopedSmrBySystem;
        ExtraMenuItem.IsEnabled=available && _scopedInputs?.ExtrasEnabled==true;
        ActDiscountMenuItem.Visibility=SectionAmountsMenuItem.Visibility=
            _scopedInputs?.Adjustment is not null ? Visibility.Visible : Visibility.Collapsed;
        ActDiscountMenuItem.IsEnabled=SectionAmountsMenuItem.IsEnabled=available && _scopedInputs?.Adjustment is not null;
        foreach(var kind in Enum.GetValues<ActChargeKind>())
            ChargeEditor(kind).IsEnabled=_scopedInputs?.Charges.TryGetValue(kind,out var basis)==true &&
                (available || CanAdmitActCell(basis,SqlActChargeCommand.Target(basis)));
        CloseVolumesButton.IsEnabled=available && (_scopedInputs?.Quantities.Count>0 ||
            _scopedInputs?.ExtraDeletionEnabled==true && _sheet is { } sheet &&
            (sheet.Positions.Any(row=>row.OutOfKp && row.LineQty>0) ||
                SupportsSavedEmptyExtras && sheet.Positions.Any(IsSavedEmptyExtra)) ||
            _scopedInputs?.SpecialEmptyDelete is { } special && !_sharedExtraIds.Contains(special.PositionId) ||
            _scopedInputs?.ManualDeletes?.Count>0);
        var hasWriteAction=admitted && _scopedInputs is { } inputs &&
            (inputs.Signature is not null || available && (inputs.Deletion is not null || inputs.Properties is not null || inputs.Adjustment is not null ||
                inputs.Charges.Count>0 || inputs.Quantities.Count>0 || inputs.ExtrasEnabled || inputs.ExtraDeletionEnabled || inputs.ExtraEditEnabled ||
                inputs.SpecialEmptyDelete is not null || inputs.ManualDeletes?.Count>0));
        var notice=_scopedPending is not null ? null : _signed ? "Акт подписан. Данные акта не редактируются." :
            hasWriteAction ? null : "Только просмотр: изменение этого акта недоступно.";
        WriteAccessText.Text=notice ?? "";
        WriteAccessHint.Visibility=notice is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string FormatChargeInput(decimal value) => value == 0m ? "0" : Money.Format(value);

    private bool ScopedChargeHasPendingInput()
    {
        if(_scopedReadNonce is null || _details is null || _scopedInputs is null || _building) return false;
        return _scopedInputs.Charges.Keys.Any(kind=>
        {
            var box=ChargeEditor(kind);
            if(!box.IsKeyboardFocusWithin || !box.IsEnabled) return false;
            var old=ChargeValue(_details,kind);
            return box.Text!=FormatChargeInput(old);
        });
    }

    private void CommitScopedCharge(ActChargeKind kind)
    {
        if(_scopedInputs?.Charges.TryGetValue(kind,out var basis)!=true || _details is null ||
            !ScopedCanSubmit && !CanAdmitActCell(basis,SqlActChargeCommand.Target(basis)))
            return;
        var box=ChargeEditor(kind);
        var raw=box.Text;
        try
        {
            var value=string.IsNullOrWhiteSpace(raw) ? 0m :
                NumberText.Parse(raw) ?? throw new InvalidOperationException("Некорректная сумма.");
            var old=ChargeValue(_details,kind);
            if(Math.Abs(value-old)<0.005m) { box.Text=FormatChargeInput(old); return; }
            var command=SqlActChargeCommand.CreateOwnedSchema32(_scopedReadNonce!,basis,Guid.NewGuid(),_scopedSession,value);
            var direct=PlainActCellHeader(basis) && !command.RequiresTerminalGraph ? SqlActChargeCommand.Target(basis) : null;
            BeginScopedActWrite(SqlWriteExecutor.Prepare(command.Intent,command),ChargeLabel(kind)+": "+raw,directCell:direct);
            // Only normalize the admitted input; signed totals and SQL originals remain authoritative.
            box.Text=FormatChargeInput(value);
        }
        catch(Exception ex)
        {
            SetStatus("Сумма не сохранена: "+ex.Message,true);
            // Preserve invalid raw input before permitting a reload/navigation.
            box.Text=FormatChargeInput(ChargeValue(_details,kind));
            var recovery=ChargeLabel(kind)+": "+raw+"\n"+ex.Message;
            RememberActRecoveryText(recovery);
            ShowActRecoveryText(recovery);
        }
    }


    private (SqlActQuantityCommand.Original Basis, string Text)? _scopedQuantityLiteral;
    private string? OpenScopedQuantityLiteral(KsRowVm row)
    {
        if (_scopedReadNonce is null || row.OutOfKp || row.IsSection || !row.InAct || !CanOpenScopedQuantity(row) ||
            NeedsScopedQuantityGraph([row.PositionId],false) || _ownedLinkedAct is not null ||
            _sheet?.NativeOwner != ((long)_contractId,_actId) || ScopedReadCursor is not {IsPartial:false} cursor ||
            _scopedInputs?.Quantities.TryGetValue(row.PositionId,out var basis)!=true || basis is null ||
            !PlainActCellHeader(basis.Header) || basis.HasManualFinancialSettings ||
            basis.Header.Identity.ContractId!=_contractId || basis.Header.Identity.Epoch!=cursor.ProtocolEpoch ||
            basis.Header.ActId!=_actId || basis.Rows is not [var native] || native.ActId!=_actId ||
            native.SystemId!=row.SystemId || native.PositionId!=row.PositionId ||
            native.ExactEditorLiteral(row.NowValue) is not { } text) return null;
        _scopedQuantityLiteral=(basis,text);
        return NumberText.SamePlainLiteral(text,row.NowRaw) ? row.NowRaw : text;
    }

    private void CommitScopedQuantity(DataGridCellEditEndingEventArgs e,ActBoundDraft? draft)
    {
        if(e.Row.Item is not KsRowVm row || GridEditInteraction.FindTextEditor(e.EditingElement) is not { } box ||
            e.Column.Header?.ToString()!="В этом акте" || draft is null || !RequireOwnedQuantityDraft(e,row,box,draft) || !CanOpenScopedQuantity(row))
        { PreserveActDraft(draft); e.Cancel=true; return; }
        if(row.OutOfKp)
        {
            if(_scopedExtraQuantityPreparing || !ScopedExtraQuantityRowAvailable(row) || _sheet is not { } sheet ||
                Window.GetWindow(this) is not {IsLoaded:true} owner)
            { e.Cancel=true; return; }
            // CellEditEnding still owns the WPF edit. Pin the displayed context
            // here, then obtain the normal guarded read target after the commit.
            var input=box.Text;
            var generation=_actLoadGeneration;
            var attachment=_exportAttachmentGeneration;
            var cursor=ScopedReadCursor;
            var inputs=_scopedInputs;
            var source=ActGrid.ItemsSource;
            bool SameView()=>owner.IsLoaded && ReferenceEquals(Window.GetWindow(this),owner) &&
                KsReadRevisionPolicy.IsSameGeneration(generation,attachment,_actLoadGeneration,_exportAttachmentGeneration) &&
                ReferenceEquals(_sheet,sheet) && ReferenceEquals(ScopedReadCursor,cursor) &&
                ReferenceEquals(_scopedInputs,inputs) && ReferenceEquals(ActGrid.ItemsSource,source);
            box.Text=row.Now;
            DetachQuantityEditor();
            _moveAfter=0;
            ScopedWriteCompletion=CommitScopedExtraQuantityAsync(sheet,row,input,SameView);
            return;
        }
        if(_scopedInputs?.Quantities.TryGetValue(row.PositionId,out var basis)!=true || basis is null)
        { e.Cancel=true; return; }
        var raw=box.Text;
        try
        {
            var literal=_scopedQuantityLiteral;
            if(literal is { } opened && (!ReferenceEquals(opened.Basis,basis) || !ReferenceEquals(_qtyEditor,box)))
                throw new SqlWriteDependencyException("Исходный объём КС-2 изменился. Откройте ячейку заново.");
            var parsed=ActQuantityInput.Parse(raw,RefNumbers());
            if(literal is { } exact ? NumberText.SamePlainLiteral(exact.Text,raw) :
                parsed.Quantity==row.NowValue && parsed.Formula==basis.Rows.Single().Formula)
            {
                var advance=_moveAfter;
                box.Text=row.Now; DetachQuantityEditor(); _moveAfter=0;
                if(advance!=0 && _actCells is { } b)
                    Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input,new Action(()=>
                    {
                        if(ReferenceEquals(_actCells,b) && !b.Closing && ReferenceEquals(ActGrid.CurrentCell.Item,row))
                            StepRow(row.PositionId,advance,[],queued:true);
                    }));
                return;
            }
            SqlServerActs.ActQuantityEdit[] edits=[new(row.PositionId,parsed.Quantity,parsed.Formula,false)];
            var needsGraph=NeedsScopedQuantityGraph(edits);
            if(_actCells is not null && (needsGraph ||
                SqlActQuantityCommand.TryGetConfirmedOverrun(basis,row.PositionId,parsed.Quantity,out _)))
                throw new InvalidOperationException("Для формулы или превышения остатка дождитесь сверки предыдущих правок.");
            if(!needsGraph &&
                SqlActQuantityCommand.TryGetConfirmedOverrun(basis,row.PositionId,parsed.Quantity,out var remaining) &&
                Window.GetWindow(this) is {IsLoaded:true} owner)
            {
                box.Text=row.Now;
                DetachQuantityEditor();
                _moveAfter=0;
                ScopedWriteCompletion=ConfirmScopedQuantityOverrunAsync(owner,row,basis,parsed.Quantity,remaining,raw);
                return;
            }
            if(needsGraph)
            {
                if(_scopedInputs!.FormulaGraph is not { } graph)
                    throw new InvalidOperationException("S-01: для формул нужен полный проверенный состав акта; ничего не сохранено.");
                if(_scopedExtraQuantityPreparing || Window.GetWindow(this) is not {IsLoaded:true} graphOwner)
                    throw new InvalidOperationException("Контекст КС-2 изменился; объём не отправлен.");
                box.Text=row.Now;
                DetachQuantityEditor();
                _moveAfter=0;
                ScopedWriteCompletion=CommitScopedFormulaQuantityAsync(graphOwner,row,basis,graph,edits[0],raw);
                return;
            }
            var prepared=_actCells is null ? PrepareScopedQuantityEdits(edits) :
                PrepareScopedQuantityEdits(_scopedReadNonce!,_scopedSession,_scopedInputs!,false,edits);
            var displayed=PreparedQuantityText(prepared,basis.Rows.Single().Target,row.Now);
            var step=_moveAfter;
            _moveAfter=0;
            var direct=PlainActCellHeader(basis.Header) && prepared.Adapter is SqlActQuantityCommand
                {RequiresTerminalGraph:false,IsStructural:false} ? basis.Rows[0].Target : null;
            if(direct is null)
            {
                // Standalone formula/financial path retains its existing ownership.
                box.Text=row.Now;
                DetachQuantityEditor();
            }
            // Until the direct reservation exists a reentrant native event may
            // not re-submit this draft. The reservation callback owns retirement.
            draft.Committing=direct is not null;
            var completion=BeginScopedActWrite(prepared,row.Name+": "+raw,directCell:direct,
                onDirectRegistered:direct is null ? null : ()=>AcceptNativeQuantityEditor(e,draft,row,raw));
            ScopedWriteCompletion=ShowScopedQuantityInputAsync(row,displayed,completion);
            if(_actCells is not null) ShowSectionCellDelta(row,basis,prepared);
            if(step!=0 && _actCells is { } burst)
            {
                var source=ActGrid.ItemsSource;
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input,new Action(()=>
                {
                    if(ReferenceEquals(_actCells,burst) && !burst.Closing && ReferenceEquals(ActGrid.ItemsSource,source) &&
                        ReferenceEquals(ActGrid.CurrentCell.Item,row) && (ActGrid.IsKeyboardFocusWithin ||
                            Keyboard.FocusedElement is null or Window))
                        StepRow(row.PositionId,step,[],queued:true);
                }));
            }
        }
        catch(Exception ex)
        {
            if(draft.AcceptedEditorText is not null)
            {
                // The exact FIFO reservation is already authoritative. A failed
                // optional editor/preview callback must not report it unsent.
                System.Diagnostics.Trace.WriteLine(ex);
                return;
            }
            // Do not leave a rejected value painted as a second editor when the
            // user tabs or clicks another row. The original input remains copyable.
            var recovery=$"Договор ID {draft.Owner.Contract}, КС-2 ID {draft.Owner.Act}, строка {row.Num} «{row.Name}»\nВведено: {raw}\n{ex.Message}";
            RememberActRecoveryText(recovery);
            if(ReferenceEquals(_ownedQuantityDraft,draft))
            {
                box.Text=row.Now;
                DetachQuantityEditor();
                _moveAfter=0;
            }
            SetStatus("Объём не сохранён: "+ex.Message,true);
            // No write was admitted. Keep the text copyable from «Ещё» without a recovery dialog.
        }
        finally { draft.Committing=false; }
    }

    private async Task CommitScopedFormulaQuantityAsync(Window owner,KsRowVm row,SqlActQuantityCommand.Original basis,
        SqlActQuantityCommand.Original graph,SqlServerActs.ActQuantityEdit edit,string raw)
    {
        var connection=_connectionString;
        var nonce=_scopedReadNonce!;
        var session=_scopedSession;
        var contractId=_contractId;
        var actId=_actId;
        var agreementId=_scopedActAgreementId;
        var generation=_actLoadGeneration;
        var attachment=_exportAttachmentGeneration;
        var cursor=ScopedReadCursor;
        var observed=_scopedActFeedCursor;
        var sheet=_sheet;
        var inputs=_scopedInputs!;
        var source=ActGrid.ItemsSource;
        var recovery=$"КС-2 ID {actId}, строка {row.Num} «{row.Name}»\nВведено: {raw}";
        bool SameView()=>IsLoaded && IsVisible && owner.IsLoaded && owner.IsVisible &&
            ReferenceEquals(Window.GetWindow(this),owner) && _contractId==contractId && _actId==actId &&
            session==_scopedSession && _connectionString==connection && _scopedReadNonce==nonce && _scopedActAgreementId==agreementId &&
            KsReadRevisionPolicy.IsSameGeneration(generation,attachment,_actLoadGeneration,_exportAttachmentGeneration) &&
            ReferenceEquals(ScopedReadCursor,cursor) && ReferenceEquals(_scopedActFeedCursor,observed) &&
            ReferenceEquals(_sheet,sheet) && ReferenceEquals(_scopedInputs,inputs) &&
            ReferenceEquals(ActGrid.ItemsSource,source) &&
            inputs.Quantities.TryGetValue(edit.PositionId,out var current) && ReferenceEquals(current,basis);
        var preparation=new object();
        bool OwnView()=>ReferenceEquals(_scopedFormulaQuantityPreparation,preparation) && SameView();
        bool NoOtherInput()=>!GridEditInteraction.HasLayoutBlockingEdit(ActGrid) && !ScopedChargeHasPendingInput();
        _scopedFormulaQuantityPreparation=preparation;
        PendingCellDisplay.Edit? preview=null;
        var admitted=false;
        try
        {
            AttachScopedWriteCloseGuards(owner);
            // The linked parser's zero is a placeholder, not a calculated value.
            if(!edit.Formula.Contains('@'))
                preview=row.BeginQuantityPreview(edit.Qty<=0.000001m ? "" : Qty(Money.FromDouble((double)edit.Qty)));
            await Task.Yield();
            if(!OwnView() || (ActGrid.Items is IEditableCollectionView {IsEditingItem:true} gridEdit &&
                (!ReferenceEquals(gridEdit.CurrentEditItem,row) || !GridEditInteraction.FinishIdleRowEdit(ActGrid,OwnView))) ||
                !NoOtherInput())
                throw new InvalidOperationException("Контекст КС-2 изменился; объём не отправлен.");
            var frozen=CaptureFormulaPreparationInput(graph);
            var prepared=await Task.Run(() => PrepareScopedFormulaQuantity(nonce,session,frozen,[edit]));
            if(!OwnView() || !NoOtherInput())
                throw new InvalidOperationException("Контекст КС-2 изменился; объём не отправлен.");
            var displayed=PreparedQuantityText(prepared,basis.Rows.Single().Target,row.Now);
            // Release only our gate and enter the existing FIFO without yielding.
            _scopedFormulaQuantityPreparation=null;
            var completion=BeginScopedActWrite(prepared,row.Name+": "+raw);
            admitted=true;
            await ShowScopedQuantityInputAsync(row,displayed,completion);
        }
        catch(Exception ex)
        {
            if(!admitted) RememberActRecoveryText(recovery+"\n"+ex.Message);
            if(SameView()) SetStatus((admitted ? "Не удалось сверить объём: " : "Объём не сохранён: ")+ex.Message,true);
        }
        finally
        {
            if(ReferenceEquals(_scopedFormulaQuantityPreparation,preparation))
                _scopedFormulaQuantityPreparation=null;
            if(_scopedPending is null && _scopedFormulaQuantityPreparation is null)
                DetachScopedWriteCloseGuards();
            if(preview is not null) row.CompleteQuantityPreview(preview,PendingCellOutcome.Rejected);
        }
    }

    private static SqlActQuantityCommand.Original CaptureFormulaPreparationInput(SqlActQuantityCommand.Original graph) =>
        graph with
        {
            // Header is populated before snapshot publication. The remaining records contain native scalar evidence only.
            Rows=graph.Rows.ToArray(),
            OtherLines=graph.OtherLines.ToArray(),
            ExtraLines=graph.ExtraLines?.ToArray(),
            LinkedExtraEvidence=graph.LinkedExtraEvidence is { } evidence ? evidence with
            {
                Positions=evidence.Positions.ToArray(),
                Peers=evidence.Peers.ToArray(),
                ExistingLineIds=evidence.ExistingLineIds.ToArray()
            } : null
        };

    private static SqlWritePreparedCommand PrepareScopedFormulaQuantity(string nonce,Guid session,
        SqlActQuantityCommand.Original graph,IReadOnlyList<SqlServerActs.ActQuantityEdit> edits)
    {
        var command=SqlActQuantityCommand.CreateFormulaOwnedSchema32(nonce,graph,Guid.NewGuid(),session,edits,Guid.NewGuid());
        return SqlWriteExecutor.Prepare(command.Intent,command);
    }

    private bool _scopedQuantityConfirmationOpen;

    private async Task ConfirmScopedQuantityOverrunAsync(Window owner,KsRowVm row,
        SqlActQuantityCommand.Original basis,decimal quantity,decimal remaining,string raw)
    {
        if(_scopedQuantityConfirmationOpen) return;
        var sheet=_sheet;
        var cursor=ScopedReadCursor;
        var inputs=_scopedInputs;
        var source=ActGrid.ItemsSource;
        var generation=_actLoadGeneration;
        var attachment=_exportAttachmentGeneration;
        var actId=_actId;
        var contractId=_contractId;
        var nonce=_scopedReadNonce;
        var position=row.PositionId;
        bool Current()=>ScopedCanSubmit && owner.IsLoaded && owner.IsVisible &&
            ReferenceEquals(Window.GetWindow(this),owner) && _contractId==contractId && _actId==actId &&
            KsReadRevisionPolicy.IsSameGeneration(generation,attachment,_actLoadGeneration,_exportAttachmentGeneration) &&
            _scopedReadNonce==nonce && ReferenceEquals(_sheet,sheet) && ReferenceEquals(ScopedReadCursor,cursor) &&
            ReferenceEquals(_scopedInputs,inputs) && ReferenceEquals(ActGrid.ItemsSource,source) &&
            !GridEditInteraction.HasPendingEdit(ActGrid) &&
            inputs?.Quantities.TryGetValue(position,out var current)==true && ReferenceEquals(current,basis);
        void Preserve()=>RememberActRecoveryText($"Договор ID {contractId}, КС-2 ID {actId}, позиция ID {position} «{row.Name}»\nВведено (не отправлено): {raw}");
        var submitted=false;
        _scopedQuantityConfirmationOpen=true;
        try
        {
            // The original cell commit and navigation events must finish before asking.
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            if(!Current()) { Preserve(); return; }
            if(MessageBox.Show(owner,
                $"{row.Name}\nПо смете осталось {Qty(remaining)}. Вписать {Qty(quantity)}?",
                "Больше, чем по смете",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)
                return;
            if(!Current()) { Preserve(); return; }
            var command=SqlActQuantityCommand.CreateOwnedSchema32(nonce!,basis,Guid.NewGuid(),_scopedSession,
                new Dictionary<long,decimal>{{position,quantity}},allowConfirmedOverrun: true);
            var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
            if(!Current()) { Preserve(); return; }
            var displayed=PreparedQuantityText(prepared,basis.Rows.Single().Target,row.Now);
            var completion=BeginScopedActWrite(prepared,row.Name+": "+raw);
            submitted=true;
            await ShowScopedQuantityInputAsync(row,displayed,completion);
        }
        catch(Exception ex)
        {
            if(!submitted) Preserve();
            if(Current()) SetStatus("Объём не сохранён: "+ex.Message,true);
        }
        finally { _scopedQuantityConfirmationOpen=false; }
    }

    private void LastRejectedQuantity_Click(object sender,RoutedEventArgs e)
    {
        if(LastRejectedQuantity.Tag is string text && IsLoaded && IsVisible &&
            Window.GetWindow(this) is {IsLoaded:true,IsVisible:true})
            ShowActRecoveryText(text);
    }

    private static string PreparedQuantityText(SqlWritePreparedCommand prepared,SqlWriteTarget target,string unchangedText)
    {
        var index=SqlWriteReceipt.FindTarget(prepared.Intent,target);
        // A formula-only change can leave its evaluated quantity unchanged.
        if(index<0) return unchangedText;
        return prepared.Intent.Changes[index].Desired.Value switch
        {
            double value => Qty(Money.FromDouble(value)),
            null => "",
            _ => unchangedText
        };
    }

    private (decimal Qty,decimal Amount)? PreparedLinePreview(ScopedPending? pending,KsRowVm row)
    {
        if(pending?.DisplayOwner is not {} owner || !ActInputOwnerCurrent(owner) || row.OutOfKp || row.IsSection ||
            pending.Command.Adapter is not SqlActQuantityCommand ||
            !owner.Inputs.Quantities.TryGetValue(row.PositionId,out var own) || own.Rows is not [var basis] || basis.SystemId!=row.SystemId ||
            (basis.Quantity.Value is double old ? Money.FromDouble(old)!=row.NowValue : basis.Quantity.Value is not null || row.NowValue!=0m))return null;
        try
        {
            // Same actual prepared native rate and existing row rounding as the individual amount.
            // Capture the command's native row map once, not once per realized/collapsed member.
            pending.PreviewRows??=KsQuantityPreview.PreparedOrdinaryCells(pending.Command,owner.Inputs.Quantities);
            if(!pending.PreviewRows.TryGetValue(row.PositionId,out var cell))return null;
            var qty=Money.FromDouble(cell.Qty);
            return (qty,LineAmount(qty,Money.FromDouble(cell.Price)));
        }
        catch(Exception ex) when(ex is ArgumentException or InvalidOperationException or OverflowException or SqlWriteDependencyException)
        { return null; } // invalid optional preview cannot change the actual FIFO outcome
    }

    private bool OwnAcceptedQuantityPreview(ScopedPending? pending) => pending?.PreviewReceipt is {} completion &&
        pending.DisplayOwner is {} owner && ActInputOwnerCurrent(owner,exactAttachment:false) &&
        (!completion.IsCompleted || completion.IsCompletedSuccessfully && completion.Result.Saved &&
            !completion.Result.RequiresScopedReconciliation(_scopedSession,pending.Command.Intent));

    private string? PreviewLineAmount(double qty,decimal price)
    {
        // An optional projection cannot affect the already admitted SQL operation.
        try { return Money.Format(LineAmount(Money.FromDouble(qty),price)); }
        catch(OverflowException) { return null; }
    }

    private async Task ShowScopedQuantityInputAsync(KsRowVm row,string input,Task completion,string? extraAmount=null)
    {
        var pending=_actCells?.Entries[^1].Pending ?? _scopedPending;
        var projected=PreparedLinePreview(pending,row);
        var accepted=projected is {} actual && IsActSameGrouped(row) && OwnAcceptedQuantityPreview(pending)
            ? ((decimal Now,decimal Left,decimal Amount)?)(actual.Qty,row.RestRaw-actual.Qty,actual.Amount) : null;
        var preview=row.BeginQuantityPreview(input,extraAmount ?? (projected is {} money ? money.Qty==0m ? "" : Money.Format(money.Amount) : null),accepted);
        RefreshActSameGroupQuantity(row);
        try { await completion; }
        finally
        {
            // A direct own ACK may retain this token while its source is still
            // awaiting readback. A later source or token and unknown COMMIT
            // cannot be repainted; the existing authoritative Now setter clears it.
            var confirmed=accepted is not null && pending?.PreviewReceipt is {IsCompletedSuccessfully:true} ack &&
                ack.Result.Saved && OwnAcceptedQuantityPreview(pending);
            row.CompleteQuantityPreview(preview,confirmed?PendingCellOutcome.Confirmed:PendingCellOutcome.Rejected);
            RefreshActSameGroupQuantity(row);
        }
    }

    private Task SubmitScopedExtraQuantityInput(KsRowVm row,SqlServerActs.ActSheetData sheet,SqlWritePreparedCommand prepared,string input) =>
        ReferenceEquals(sheet,_sheet) ? BeginScopedActWrite(prepared,row.Name+": "+input,previewQuantities:true) :
            throw new InvalidOperationException("Контекст доппозиции изменился. Обновите КС.");

    private async Task CommitScopedExtraQuantityAsync(SqlServerActs.ActSheetData sheet,KsRowVm row,string input,Func<bool> SameView)
    {
        PendingCellDisplay.Edit? draft=null;
        _scopedExtraQuantityPreparing=true;
        try
        {
            await Task.Yield();
            // A cell-only commit can leave this same row's WPF transaction
            // open. Never complete another row or re-commit an active cell.
            if(!SameView() || (ActGrid.Items is IEditableCollectionView {IsEditingItem:true} edit &&
                (!ReferenceEquals(edit.CurrentEditItem,row) || !GridEditInteraction.FinishIdleRowEdit(ActGrid))) ||
                !ScopedExtraQuantityRowAvailable(row) || !SameView() || CaptureScopedReadTarget() is not { } target)
                throw new InvalidOperationException("Контекст доппозиции изменился. Обновите КС.");
            var parsed=ActQuantityInput.Parse(input,RefNumbers());
            var saved=sheet.Positions.Single(p=>p.PositionId==row.PositionId);
            if(parsed.Quantity==row.NowValue && parsed.Formula==(saved.LineFormula??"")) return;
            // A linked expression parses to a placeholder zero; wait for its prepared graph.
            if(!parsed.Formula.Contains('@') && sheet.NativeOwner==(target.ContractId,target.ActId) &&
                saved is {OutOfKp:true,LineId:>0,NativeLineBits:{ } native} && saved.SystemId==row.SystemId)
            {
                var qty=(double)parsed.Quantity;
                draft=row.BeginQuantityPreview(qty<=0.000001d ? "" : Qty(Money.FromDouble(qty)),
                    qty<=0.000001d ? "" : PreviewLineAmount(qty,Money.FromDouble(BitConverter.Int64BitsToDouble(native.Price))));
            }
            var displayedGraph=_scopedInputs?.FormulaGraph;
            var graphOnly=!ScopedExtraRowAvailable(row) || sheet.Form.Length!=0 || RequiresPayableDeletion ||
                displayedGraph is {HasManualFinancialSettings:true} or {AllowExtraFinancialMetadata:true} or {AllowChildStage:true};
            // A linked input (or any existing linked extra) needs the same
            // complete graph as an ordinary source edit. Capture only the
            // explicit extra witness not already present in the ordinary load.
            var linked=parsed.Formula.Contains('@') ||
                sheet.Positions.Any(p=>p.LineFormula?.Contains('@')==true);
            if((linked || graphOnly) && displayedGraph is not null)
            {
                if(!ScopedExtraQuantityRowAvailable(row) || !IsCurrentReadCommand(target) || !SameView() ||
                    !ReferenceEquals(_scopedInputs?.FormulaGraph,displayedGraph))
                    throw new InvalidOperationException("Контекст доппозиции изменился. Обновите КС.");
                var graph=await SqlActQuantityCommand.CaptureForExtraSheetAsync(target.ConnectionString,target.ScopedNonce!,
                    target.ContractId,target.ActId,sheet,displayedGraph,target.ScopedCursor!.ProtocolEpoch,[row.PositionId]);
                if(!ScopedExtraQuantityRowAvailable(row) || !IsCurrentReadCommand(target) || !SameView() ||
                    !ReferenceEquals(_scopedInputs?.FormulaGraph,displayedGraph) ||
                    GridEditInteraction.HasPendingEdit(ActGrid) || ScopedChargeHasPendingInput())
                    throw new InvalidOperationException("Появился новый ввод или изменился контекст; объём доппозиции не отправлен.");
                var formulaCommand=SqlActQuantityCommand.CreateFormulaOwnedSchema32(target.ScopedNonce!,graph,
                    Guid.NewGuid(),_scopedSession,[new(row.PositionId,parsed.Quantity,parsed.Formula,false)],Guid.NewGuid());
                // A zero computed by the existing formula graph is a structural
                // change even when the edited cell has a positive input.
                if(graphOnly && formulaCommand.IsStructural && !ScopedExtraRowAvailable(row))
                    throw new InvalidOperationException("Удаление доппозиции в этой финансовой форме пока недоступно.");
                await SubmitScopedExtraQuantityInput(row,sheet,SqlWriteExecutor.Prepare(formulaCommand.Intent,formulaCommand),input);
                return;
            }
            if(graphOnly)
                throw new InvalidOperationException("Точный граф доппозиции недоступен. Обновите КС.");
            // Keep the existing protected zero route for larger graphs until
            // their ordinary complete graph is admitted (R05.06).
            var basis=await ReadScopedExtraAsync(target,sheet,row.SystemId,
                parsed.Quantity<=0.000001m ? row.PositionId : null,captureFormulaEffects:parsed.Quantity<=0.000001m,
                deletionInputFormula:parsed.Formula.Contains('@')?parsed.Formula:"",
                positiveQuantityTarget:parsed.Quantity>0.000001m ? row.PositionId : null);
            if(!ScopedExtraRowAvailable(row) || !IsCurrentReadCommand(target) || !SameView() ||
                GridEditInteraction.HasPendingEdit(ActGrid) ||
                ScopedChargeHasPendingInput())
                throw new InvalidOperationException("Появился новый ввод; объём доппозиции не отправлен.");
            var command=SqlActExtraCommand.SetQuantity(target.ScopedNonce!,basis,row.PositionId,
                parsed.Quantity,Guid.NewGuid(),_scopedSession,parsed.Formula);
            await SubmitScopedExtraQuantityInput(row,sheet,SqlWriteExecutor.Prepare(command.Intent,command),input);
        }
        catch(Exception ex)
        {
            var recovery=$"КС-2 ID {sheet.NativeOwner?.Item2}, позиция ID {row.PositionId} «{row.Name}»\nВведено: {input}\n{ex.Message}";
            RememberActRecoveryText(recovery);
            if(SameView())
            {
                SetStatus("Объём доппозиции не сохранён: "+ex.Message,true);
                ShowActRecoveryText(recovery);
            }
        }
        finally
        {
            if(draft is not null) row.CompleteQuantityPreview(draft,PendingCellOutcome.Rejected);
            _scopedExtraQuantityPreparing=false;
        }
    }

    private bool NeedsScopedQuantityGraph(IReadOnlyList<SqlServerActs.ActQuantityEdit> edits) =>
        NeedsScopedQuantityGraph(edits.Select(edit=>edit.PositionId).ToArray(), edits.Any(edit=>edit.Formula.Length!=0));

    private bool NeedsScopedQuantityGraph(IReadOnlyCollection<long> ids,bool newFormula) =>
        _details?.SmrMode=="pos" || _scopedInputs?.FormulaGraph is {Header.Identity.GrossAdjustmentCents:not 0L} ||
            _scopedInputs?.FormulaGraph is {HasManualFinancialSettings:true,FixedExtras.Count:>0} ||
            _scopedInputs?.FormulaGraph is {AllowExtraFinancialMetadata:true} ||
            _scopedInputs?.FormulaGraph is {AllowChildStage:true} ||
            ids.Count>SqlActQuantityCommand.MaxSelectionRows || newFormula ||
            _scopedInputs is {HasStoredFormula:true} inputs &&
                ids.Any(id=>inputs.Quantities.GetValueOrDefault(id)?.AllowUnrelatedFormulas!=true);

    private SqlWritePreparedCommand PrepareScopedQuantityEdits(IReadOnlyList<SqlServerActs.ActQuantityEdit> edits)
    {
        if(!ScopedCanSubmit || edits.Count==0)
            throw new InvalidOperationException("S-01: контекст изменился; ничего не сохранено.");
        return PrepareScopedQuantityEdits(_scopedReadNonce!,_scopedSession,_scopedInputs!,NeedsScopedQuantityGraph(edits),edits);
    }

    private static SqlWritePreparedCommand PrepareScopedQuantityEdits(string nonce,Guid session,ScopedActInputs inputs,
        bool useGraph,IReadOnlyList<SqlServerActs.ActQuantityEdit> edits)
    {
        if(useGraph)
        {
            var graph=inputs.FormulaGraph ??
                throw new InvalidOperationException("S-01: для формул нужен полный проверенный состав акта; ничего не сохранено.");
            return PrepareScopedFormulaQuantity(nonce,session,graph,edits);
        }
        if(edits.Select(edit=>edit.PositionId).Distinct().Count()!=edits.Count)
            throw new InvalidOperationException("S-01: недопустимый размер или состав пакета; ничего не сохранено.");
        var originals=edits.Select(edit=>inputs.Quantities.TryGetValue(edit.PositionId,out var basis)
            ? basis : throw new InvalidOperationException("S-01: пакет содержит неподдерживаемую строку; ничего не сохранено.")).ToArray();
        if(inputs.HasStoredFormula && originals.Any(b=>!b.AllowUnrelatedFormulas))
            throw new SqlWriteDependencyException("Изменяемые объёмы требуют полного проверенного графа КС-2.");
        var header=originals[0].Header;
        if(originals.Any(b=>b.Header.Identity!=header.Identity || b.Header.ActId!=header.ActId))
            throw new InvalidOperationException("S-01: исходные данные относятся к разным актам.");
        var combined=new SqlActQuantityCommand.Original(header,originals.SelectMany(b=>b.Rows).ToArray(),
            originals.SelectMany(b=>b.OtherLines).OrderBy(line=>line.LineId).ToArray())
            {AllowUnrelatedFormulas=originals.All(b=>b.AllowUnrelatedFormulas)};
        var command=SqlActQuantityCommand.CreateOwnedSchema32(nonce,combined,Guid.NewGuid(),session,
            edits.ToDictionary(edit=>edit.PositionId,edit=>edit.Qty),edits.Count>1 ? Guid.NewGuid() : null);
        return SqlWriteExecutor.Prepare(command.Intent,command);
    }

    // Mixed clear must be a single graph operation, not a series of
    // individual extra deletions followed by ordinary quantity saves.
    private bool CanClearScopedSelection(IReadOnlyCollection<KsRowVm> rows, Func<List<KsBatchPosition>>? resolve = null)
    {
        if(!ScopedCanSubmit || ScopedChargeHasPendingInput()) return false;
        if(rows.Count==1 && CanDeleteSavedEmptyExtra(rows.First())) return true;
        var active=(resolve?.Invoke() ?? SelectedPositionStates(rows)).Where(row=>row.LineQty!=0m).ToArray();
        if(active.Length==0) return false;
        if(active.Length==1 && active[0].OutOfKp) return ScopedExtraDeleteCanSubmit &&
            (!RequiresPayableDeletion || _scopedInputs!.FormulaGraph is not null);
        return active.All(row=>row.OutOfKp ? ScopedExtraDeleteCanSubmit && _scopedInputs!.FormulaGraph is not null :
            _scopedInputs!.Quantities.ContainsKey(row.PositionId));
    }

    private async Task ClearScopedMixedAsync(ActCommandTarget target,SqlServerActs.ActSheetData sheet,
        KsRowVm[] selection,List<(long PositionId,decimal Qty)> edits)
    {
        bool Current()=>IsCurrentReadCommand(target) && ReferenceEquals(_sheet,sheet) &&
            ActSelectedRows().SequenceEqual(selection) &&
            CanClearScopedSelection(selection) && _scopedInputs?.FormulaGraph is not null &&
            KsBatchQuantities.Clear(SelectedPositionStates(selection)).SequenceEqual(edits);
        if(!Current() || !GridEditInteraction.TryCommitEditor(ActGrid) || !Current() ||
            _scopedInputs is not { FormulaGraph:{ } displayedGraph } inputs ||
            !Confirm("Удаление строк из КС-2","Убрать выделенные строки из КС-2?") ||
            !Current() || !ReferenceEquals(_scopedInputs,inputs)) return;
        var requests = edits.ToArray();
        var ids=SelectedPositionStates(selection).Where(row=>row.OutOfKp && row.LineQty!=0m)
            .Select(row=>row.PositionId).ToArray();
        if(ids.Length==0) return;
        var nonce = target.ScopedNonce!;
        var session = _scopedSession;
        await RunScopedQuantityBatchAsync(target,sheet,inputs,selection,async own =>
        {
            var graph=await SqlActQuantityCommand.CaptureForExtraSheetAsync(target.ConnectionString,nonce,
                target.ContractId,target.ActId,sheet,displayedGraph,target.ScopedCursor!.ProtocolEpoch,ids);
            if(!own()) return null;
            var command=await Task.Run(() => PrepareScopedFormulaQuantity(nonce,session,graph,QuantityBatchEdits(requests)));
            return (command,"Удаление выделенных строк: "+requests.Length);
        },requests);
    }

    private async Task SaveScopedBatchAsync(ActCommandTarget target,List<(long PositionId,decimal Qty)> edits,
        KsRowVm[]? selection=null)
    {
        if(!ScopedCanSubmit || ScopedChargeHasPendingInput() ||
            !GridEditInteraction.TryCommitEditor(ActGrid) || !ScopedCanSubmit ||
            _sheet is not { } sheet || _scopedInputs is not { } inputs) return;
        if(edits.Count==0) { SetStatus("Нет объёмов для изменения."); return; }
        var requests = edits.ToArray();
        var needsGraph = NeedsScopedQuantityGraph(requests.Select(edit=>edit.PositionId).ToArray(),false);
        var nonce = target.ScopedNonce!;
        var session = _scopedSession;
        await RunScopedQuantityBatchAsync(target,sheet,inputs,selection,async _ =>
        {
            // Only the published SQL originals and the captured numeric intents cross the dispatcher boundary.
            var frozen = needsGraph && inputs.FormulaGraph is { } graph
                ? inputs with { FormulaGraph=CaptureFormulaPreparationInput(graph) } : inputs;
            return await Task.Run(() => (PrepareScopedQuantityEdits(nonce,session,frozen,needsGraph,QuantityBatchEdits(requests)),
                string.Join("\n",requests.Select(edit=>$"{edit.PositionId}: {edit.Qty}"))));
        },requests);
    }

    private static SqlServerActs.ActQuantityEdit[] QuantityBatchEdits((long PositionId,decimal Qty)[] requests) =>
        requests.Select(edit=>new SqlServerActs.ActQuantityEdit(edit.PositionId,edit.Qty,"",false)).ToArray();

    private async Task RunScopedQuantityBatchAsync(ActCommandTarget target,SqlServerActs.ActSheetData sheet,
        ScopedActInputs inputs,KsRowVm[]? selection,
        Func<Func<bool>,Task<(SqlWritePreparedCommand Command,string Input)?>> build,
        IReadOnlyList<(long PositionId,decimal Qty)>? requested=null)
    {
        if(!ScopedCanSubmit || Window.GetWindow(this) is not { IsLoaded:true } owner) return;
        var observed = _scopedActFeedCursor;
        var source = ActGrid.ItemsSource;
        var agreementId = _scopedActAgreementId;
        bool SameView() => owner.IsLoaded && IsVisible && ReferenceEquals(owner,Window.GetWindow(this)) &&
            IsCurrentReadCommand(target) && ReferenceEquals(ScopedReadCursor, target.ScopedCursor) &&
            ReferenceEquals(_scopedActFeedCursor, observed) && _scopedActAgreementId==agreementId &&
            ReferenceEquals(_scopedInputs,inputs) && ReferenceEquals(_sheet,sheet) &&
            ReferenceEquals(ActGrid.ItemsSource, source) &&
            (selection is null || GridSelectionScope.MatchesRows(ActGrid, selection)) &&
            !GridEditInteraction.HasPendingEdit(ActGrid);
        if(!SameView()) return;

        var preparation = new object();
        bool OwnView() => ReferenceEquals(_scopedFormulaQuantityPreparation,preparation) && SameView();
        _scopedFormulaQuantityPreparation = preparation;
        Action? clearDraft=null;
        try
        {
            AttachScopedWriteCloseGuards(owner);
            if(requested is not null) clearDraft=PaintScopedRequestedVolumes(requested);
            var prepared = await build(OwnView);
            if(!OwnView() || prepared is not { } batch) return;
            // Release our exact reservation and enter the existing FIFO on the same dispatcher turn.
            clearDraft?.Invoke();
            _scopedFormulaQuantityPreparation = null;
            await BeginScopedActWrite(batch.Command,batch.Input,previewQuantities:true);
        }
        catch(Exception ex) { if(SameView()) ShowActBatchWarning(ex.Message); }
        finally
        {
            clearDraft?.Invoke();
            if(ReferenceEquals(_scopedFormulaQuantityPreparation,preparation))
                _scopedFormulaQuantityPreparation = null;
            if(_scopedPending is null && _scopedFormulaQuantityPreparation is null)
                DetachScopedWriteCloseGuards();
        }
    }

    // Presentation only; retain confirmed fields, selection, print data and undo. A late
    // preparation cannot clear a successor's token, even when both edits display the same number.
    private Action PaintScopedRequestedVolumes(IReadOnlyList<(long PositionId,decimal Qty)> edits)
    {
        var visible=GridViewportOffsets.RealizedRows(ActGrid).Select(c=>c.Item).OfType<KsRowVm>()
            .Where(r=>!r.IsSection).ToDictionary(r=>r.PositionId);
        var tokens=new List<(KsRowVm Row,PendingCellDisplay.Edit Token)>();
        foreach(var (id,qty) in edits)
            if(visible.TryGetValue(id,out var row))
                tokens.Add((row,row.BeginQuantityPreview(qty<=0.000001m ? "" : Qty(Money.FromDouble((double)qty)),
                    qty<=0.000001m ? "" : null)));
        return () => { foreach(var (row,token) in tokens) row.CompleteQuantityPreview(token,PendingCellOutcome.Rejected); };
    }

    private bool _issuedPreparing;
    private bool CanFillScopedIssued() => ScopedCanSubmit && !_issuedPreparing && !ScopedChargeHasPendingInput() &&
        _details is { Signed:false,ContractLocked:false } && _scopedInputs?.FormulaGraph is {FullFormulaScope:true};

    private async Task FillScopedIssuedAsync(object sender)
    {
        if(!CanFillScopedIssued() || CaptureReadCommand(sender,selectionRequired:true) is not { } target ||
            _scopedInputs?.FormulaGraph is not { } graph || _sheet is not { } sheet) return;
        var selection=ActSelectedRows().ToArray();
        var ids=SelectedPositionStates(selection).Where(row=>!row.OutOfKp && !row.Linked).Select(row=>row.PositionId).ToHashSet();
        if(ids.Count==0) { SetStatus("Выделите обычные строки или систему."); return; }
        var shown=sheet.Positions.Where(p=>ids.Contains(p.PositionId)).ToDictionary(p=>p.PositionId,p=>p.Issued);
        bool CurrentSelection()=>ScopedCanSubmit && IsCurrentReadCommand(target) && ReferenceEquals(graph,_scopedInputs?.FormulaGraph) &&
            ReferenceEquals(sheet,_sheet) && _details is {Signed:false,ContractLocked:false} &&
            ActSelectedRows().SequenceEqual(selection) &&
            !GridEditInteraction.HasPendingEdit(ActGrid) && !ScopedChargeHasPendingInput();
        Action? clearDraft=null;
        _issuedPreparing=true;
        try
        {
            var command=await SqlActQuantityCommand.PrepareIssuedAsync(target.ConnectionString,target.ScopedNonce!,
                graph,shown,target.ScopedCursor!,_scopedSession,present:edits=>
                {
                    if(!CurrentSelection()) return false;
                    clearDraft=PaintScopedRequestedVolumes(edits);
                    return true;
                });
            if(!CurrentSelection()) return;
            clearDraft?.Invoke();
            if(command is null) { SetStatus("Нечего добавлять: всё уже сдано или не выдано."); return; }
            await BeginScopedActWrite(SqlWriteExecutor.Prepare(command.Intent,command),"Сдать выданное на объект",previewQuantities:true);
        }
        catch(Exception ex) { if(IsVisible && IsCurrentReadCommand(target)) ShowActBatchWarning(ex.Message); }
        finally { clearDraft?.Invoke(); _issuedPreparing=false; }
    }

    private async Task FillScopedAllRestAsync()
    {
        if(!ScopedCanSubmit || ScopedChargeHasPendingInput() ||
            !GridEditInteraction.TryCommitEditor(ActGrid) || !ScopedCanSubmit ||
            _scopedInputs is not { FormulaGraph: { } graph,FullRest: { } balance } inputs ||
            _sheet is not { } sheet || Current is not { } act) return;
        var plan=KsClosePlan.AllRemaining(sheet.Positions);
        if(!Confirm("Сдать весь остаток",
            $"Вписать в КС-2 №{act.Number} весь остаток по договору?\n\n"+
            $"Строк с остатком: {plan.Edits.Count}, примерно {Money.Format(plan.Amount)} ₽ по ценам сметы "+
            "(+ СМР, транспорт и ПНР, если остались)."+
            (plan.HasLinked ? "\nСтроки со ссылками пересчитаются по формулам." : ""))) return;
        if(!ScopedCanSubmit || !ReferenceEquals(_scopedInputs,inputs) || !ReferenceEquals(_sheet,sheet) ||
            !Equals(Current,act) || CaptureScopedReadTarget() is not { } target) return;
        var session=_scopedSession;
        await RunScopedQuantityBatchAsync(target,sheet,inputs,null,async _ =>
        {
            var frozen=CaptureFormulaPreparationInput(graph);
            var amounts=balance with { OtherActs=balance.OtherActs.ToArray(),Charges=balance.Charges.ToArray() };
            return await Task.Run(() =>
            {
                var command=SqlActQuantityCommand.CreateFullRestOwnedSchema32(target.ScopedNonce!,frozen,amounts,
                    Guid.NewGuid(),session,Guid.NewGuid());
                return (SqlWriteExecutor.Prepare(command.Intent,command),"Сдать весь остаток по договору (объёмы и суммы)");
            });
        });
    }

    private void ResetScopedActHistory()
    {
        if(_scopedQueue is { } queue) _=queue.SealScopedAndDrainAsync();
        _scopedQueue=null;
        _scopedUndo.Clear(); _scopedRedo.Clear();
        _scopedHistoryReadback=null;
        _scopedHistoryCursor=null;
        _scopedHistoryActId=0;
        _scopedActFeedCursor=null;
        _scopedActFeedKinds=null;
    }

    private void ScopedActHistoryKeyDown(object sender,KeyEventArgs e)
    {
        // Leave the native TextBox editing undo intact until SQL submission.
        if(_scopedReadNonce is null || Keyboard.Modifiers!=ModifierKeys.Control ||
            e.Key is not (Key.Z or Key.Y) || e.OriginalSource is TextBox) return;
        e.Handled=true;
        if(e.IsRepeat) return;
        try { _=ApplyScopedHistoryAsync(e.Key==Key.Y); }
        catch(Exception ex) { SetStatus("История S-01: "+ex.Message,true); }
    }

    internal Task ApplyScopedHistoryAsync(bool redo)
    {
        var source=redo ? _scopedRedo : _scopedUndo;
        if(!ScopedCanSubmit || source.Count==0 || GridEditInteraction.HasPendingEdit(ActGrid) ||
            ScopedChargeHasPendingInput() || _scopedHistoryActId!=_actId ||
            ScopedReadCursor is not { IsPartial:false } cursor ||
            !cursor.IsCompletedContinuationOf(_scopedHistoryCursor) ||
            (_scopedActFeedCursor is not null && !_scopedActFeedCursor.IsCompletedContinuationOf(cursor)))
            return Task.CompletedTask;
        var step=source[^1];
        if(step.Command.Intent.ProtocolEpoch!=cursor.ProtocolEpoch ||
            !SqlWriteReceipt.IsConfirmed(_scopedSession,step.Command.Intent,step.Result))
            return Task.CompletedTask;
        var operation=Guid.NewGuid();
        var prepared=step.Command.Adapter switch
        {
            SqlActAdjustmentCommand adjustment => PrepareInverse(adjustment.CreateInverse(_scopedSession,step.Result,operation)),
            SqlActChargeCommand charge => PrepareInverse(charge.CreateInverse(_scopedSession,step.Result,operation)),
            SqlActQuantityCommand quantity => PrepareInverse(quantity.CreateInverse(_scopedSession,step.Result,operation)),
            SqlActPropertiesCommand properties => PrepareInverse(properties.CreateInverse(_scopedSession,step.Result,operation)),
            SqlActExtraCommand extra => PrepareInverse(extra.CreateInverse(_scopedSession,step.Result,operation)),
            _ => throw new InvalidOperationException("Unsupported KS history command.")
        };
        return BeginScopedActWrite(prepared,redo ? "Повтор своей правки" : "Отмена своей правки",redo ? 1 : -1,step);

        static SqlWritePreparedCommand PrepareInverse(ISqlWriteAdapter adapter) =>
            SqlWriteExecutor.Prepare(adapter switch
            {
                SqlActAdjustmentCommand a=>a.Intent, SqlActChargeCommand c=>c.Intent, SqlActQuantityCommand q=>q.Intent,
                SqlActPropertiesCommand p=>p.Intent, SqlActExtraCommand e=>e.Intent,
                _=>throw new InvalidOperationException("Unsupported KS inverse.")
            },adapter);
    }

    private bool CanRetainScopedDiscountHistory(SqlActAdjustmentCommand command,SqlWriteExecutionResult result)
    {
        try
        {
            _=command.CreateInverse(_scopedSession,result,Guid.NewGuid());
            return true;
        }
        catch(InvalidOperationException) { return false; }
        catch(ArgumentException) { return false; }
        catch(OverflowException) { return false; }
    }

    // Extra metadata/order/quantity inverses require the command's exact
    // transaction-local postimage, which may be absent on journal-only replay.
    // Do not put an unusable entry above earlier local history. No SQL read or
    // fresh baseline: use the same inverse factory as the keyboard route.
    private bool CanRetainScopedActExtraHistory(SqlActExtraCommand extra,SqlWriteExecutionResult result)
    {
        try
        {
            _=extra.CreateInverse(_scopedSession,result,Guid.NewGuid());
            return true;
        }
        catch(InvalidOperationException) { return false; }
        catch(ArgumentException) { return false; }
        catch(OverflowException) { return false; }
    }

    private bool ScopedHistorySourceCurrent(int direction,ScopedHistory? source) =>
        direction switch
        {
            0 => source is null,
            -1 => source is not null && _scopedUndo.Count!=0 && ReferenceEquals(_scopedUndo[^1],source),
            1 => source is not null && _scopedRedo.Count!=0 && ReferenceEquals(_scopedRedo[^1],source),
            _ => false
        };

    private Task BeginScopedActWrite(SqlWritePreparedCommand command,string input,int direction=0,ScopedHistory? historySource=null,
        bool previewQuantities=false,PayableRemoval? removal=null,SqlWriteTarget? directCell=null,Action? onDirectRegistered=null)
    {
        var ready=command.Adapter switch
        {
            SqlActSignatureCommand=>ScopedSignatureCanSubmit,
            SqlActPropertiesCommand=>ScopedPropertiesCanSubmit,
            SqlActAdjustmentCommand=>ScopedAdjustmentCanSubmit,
            SqlActExtraCommand { SpecialEmptyDeletionPositionId:long id }=>SpecialEmptyDeleteHeader(id) is not null,
            SqlActExtraCommand { IsDeletion:true }=>ScopedExtraDeleteCanSubmit,
            SqlActExtraCommand { IsMetadataEdit:true }=>ScopedExtraEditCanSubmit,
            SqlActExtraCommand=>ScopedExtraCanSubmit,
            SqlActLifecycleCommand lifecycle=>lifecycle.IsCreation ? ScopedCreateCanSubmit : ScopedDeleteCanSubmit,
            _=>ScopedCanSubmit
        };
        if(!ready && (directCell is null || direction!=0 || !CanContinueActCells(directCell)) || !ScopedHistorySourceCurrent(direction,historySource) ||
            ScopedReadCursor is not { IsPartial:false } cursor ||
            _scopedReadNonce is not { } nonce || _contractId<=0 ||
            command.Intent.ProtocolEpoch!=cursor.ProtocolEpoch ||
            command.Intent.ClientSessionId!=_scopedSession ||
            Window.GetWindow(this) is not { IsLoaded:true } owner)
            throw new InvalidOperationException("Контекст S-01 изменился. Обновите КС.");
        // Every KS-2 adapter derives its one Agreement/Identity key from the
        // same exact legal original it validates in its transaction. A fresh
        // recapture cannot enqueue a different agreement in this editor.
        if (_scopedActAgreementId is long agreement &&
            !command.DomainScope.TryGetMode(new(SqlWriteEntity.Agreement, agreement, SqlWriteScopeRole.Identity), out _))
            throw new SqlWriteDependencyException("Изменилась юридическая принадлежность КС-2. Откройте договор заново.");
        var pending=new ScopedPending(command,input,direction,cursor,_connectionString,nonce,_contractId,_actId,owner,
            _ownedLinkedAct is null && _sheet is { Form:"" } && command.Adapter is
                (SqlActQuantityCommand { RequiresTerminalGraph:false } or SqlActChargeCommand { RequiresTerminalGraph:false }),
            historySource,_scopedHistoryCursor,removal) {DisplayOwner=CaptureActInputOwner()};
        // Preview the prepared numbers, never recalculate a formula from the raw menu input.
        // Only realized ordinary lines need painting while this protected command owns the editor.
        var previews=previewQuantities && _scopedInputs is { } inputs
            ? (from row in GridViewportOffsets.RealizedRows(ActGrid).Select(c=>c.Item).OfType<KsRowVm>()
                   .Concat(ActSameGroupPreviewRows()).Distinct()
               where !row.IsSection && !row.OutOfKp && inputs.Quantities.ContainsKey(row.PositionId)
               let value=PreparedQuantityText(command,inputs.Quantities[row.PositionId].Rows[0].Target,row.Now)
               let slot=SqlWriteReceipt.FindTarget(command.Intent,inputs.Quantities[row.PositionId].Rows[0].Target)
               where value!=row.Now || IsActSameGrouped(row) && slot>=0 && !command.Intent.Changes[slot].Expected.Equals(command.Intent.Changes[slot].Desired)
               select (Row:row,Value:value)).ToArray() : [];
        var extras=new List<(KsRowVm Row,string Value,string? Amount)>();
        if(previewQuantities && Current is {Signed:false} act && _sheet is { } sheet &&
            sheet.NativeOwner==(act.ContractId,act.Id) && command.Intent.Changes.Any(c=>c.Target.Entity==SqlWriteEntity.ActLine))
        {
            var visible=GridViewportOffsets.RealizedRows(ActGrid).Select(c=>c.Item).OfType<KsRowVm>()
                .Where(r=>r.OutOfKp && !r.IsSection).ToDictionary(r=>r.PositionId);
            if(visible.Count>0)
                foreach(var saved in sheet.Positions)
                    if(visible.TryGetValue(saved.PositionId,out var row) && row.SystemId==saved.SystemId &&
                        KsQuantityPreview.PreparedExtraCell(act,saved,command) is { } cell)
                        extras.Add((row,cell.Qty==0d ? "" : Qty(Money.FromDouble(cell.Qty)),
                            cell.Qty==0d ? "" : PreviewLineAmount(cell.Qty,Money.FromDouble(cell.Price))));
        }
        var entry=directCell is null ? null : RegisterActCell(pending,directCell);
        if(entry is null || entry.Prior.IsCompleted && _scopedPending is null) _scopedPending=pending;
        if(entry is not null) onDirectRegistered?.Invoke();
        var completion=RunScopedActWriteAsync(pending,reconcileOnly:false);
        if(entry is not null)
        {
            completion=entry.Burst.Settled.Task;
            ShowActCellTotals(entry);
        }
        if(previewQuantities && _scopedInputs is { } shown)
            foreach(var (kind,basis) in shown.Charges)
            {
                var index=SqlWriteReceipt.FindTarget(command.Intent,SqlActChargeCommand.Target(basis));
                if(index>=0 && command.Intent.Changes[index].Desired.Value is double amount)
                    ChargeEditor(kind).Text=FormatChargeInput(Money.FromDouble(amount));
            }
        return ScopedWriteCompletion=previews.Length==0 && extras.Count==0 ? completion : Task.WhenAll(previews.Select(
            p=>ShowScopedQuantityInputAsync(p.Row,p.Value,completion)).Concat(extras.Select(
            p=>ShowScopedQuantityInputAsync(p.Row,p.Value,completion,p.Amount))));
    }

    // An owned window cannot cancel an ancestor's close by cancelling its
    // own Closing event. Retain the same guard through journal-only recovery
    // and required readback, not just while the worker is running.
    private void AttachScopedWriteCloseGuards(Window window) =>
        (_scopedWriteCloseGuard ??= new(ScopedWriteClosing)).Include(window);

    private void DetachScopedWriteCloseGuards()
    {
        if(_actCells is not null) return;
        _scopedWriteCloseGuard?.Dispose();
        _scopedWriteCloseGuard = null;
    }

    private void ScopedWriteClosing(object? sender,CancelEventArgs e)
    {
        // The SQL intent is already confirmed when readback is parked.
        // Closing the original window now abandons display, not SQL recovery.
        if (_confirmedActAttachmentWait is not null) return;
        e.Cancel=true;
        SetStatus(_scopedPending is not null && !_inSave
            ? "Сначала нажмите «Обновить» для сверки операции S-01."
            : "Дождитесь подтверждения и перечитывания операции S-01.",true);
    }

    private bool ScopedPendingDocumentCurrent(ScopedPending pending) =>
        pending.ConnectionString==_connectionString && pending.Nonce==_scopedReadNonce &&
        pending.ContractId==_contractId && pending.ActId==_actId &&
        pending.Command.Intent.ClientSessionId==_scopedSession && pending.Command.Intent.ProtocolEpoch==pending.Cursor.ProtocolEpoch;

    private bool ScopedPendingOwnerCurrent(ScopedPending pending) =>
        ScopedPendingDocumentCurrent(pending) && IsLoaded && pending.Owner.IsLoaded && ReferenceEquals(pending.Owner,Window.GetWindow(this));

    private async Task RunScopedActWriteAsync(ScopedPending pending,bool reconcileOnly)
    {
        var entry=reconcileOnly ? null : _actCells?.Entries.LastOrDefault(x=>ReferenceEquals(x.Pending,pending));
        if(entry is null && (!ReferenceEquals(_scopedPending,pending) || _inSave)) return;
        if(!ScopedPendingOwnerCurrent(pending))
        {
            SetStatus("Изменился исходный владелец операции S-01. Не повторяйте ввод.",true);
            return;
        }
        AttachScopedWriteCloseGuards(pending.Owner);
        try { await RunScopedActWriteCoreAsync(pending,reconcileOnly); }
        finally
        {
            // Unknown outcome still owns the original editor even when idle.
            if(entry is not null)
            {
                entry.Done.TrySetResult();
                if(ReferenceEquals(entry,entry.Burst.Entries[^1]))
                {
                    if(ReferenceEquals(_actCells,entry.Burst))
                    {
                        _actCells=null;
                        ApplyScopedInputAccess();
                        RestoreActCellCaret(entry.Burst);
                    }
                    entry.Burst.Settled.TrySetResult();
                }
            }
            if(_scopedPending is null) DetachScopedWriteCloseGuards();
        }
    }

    private sealed record PayableRemoval(long Removed,long System,string? Section,
        IReadOnlyList<long> BeforeSections,IReadOnlyList<long> AfterSections,
        IReadOnlyDictionary<long,(long LineId,long SystemId,string Before,string After)> Extras)
    {
        internal required IReadOnlyList<KsActSheetProjection.SectionDisplay> ExpectedSections {get;init;}
        internal bool RoundRows {get;init;}
        internal bool Positional {get;init;}
        internal SqlServerActs.ActSheetRow? RetainedRow {get;init;}

        public bool Matches(SqlServerActs.ActSheetData? sheet,SqlServerActs.ActDetails? details) =>
            sheet is not null && details is not null &&
            sheet.Positions.SingleOrDefault(p=>p.PositionId==Removed)==RetainedRow &&
            Positional==(details.SmrMode=="pos") &&
            ExpectedSections.SequenceEqual(ProjectActSections(sheet,details,Positional,RoundRows)) &&
            sheet.Positions.Where(p=>p.OutOfKp && p.LineId.HasValue).Count()==Extras.Count &&
            sheet.Positions.Where(p=>p.OutOfKp && p.LineId.HasValue).All(p=>
                Extras.TryGetValue(p.PositionId,out var row) && p.LineId==row.LineId && p.SystemId==row.SystemId && p.NumText==row.After);
    }

    private static PayableRemoval PlanPayableRemoval(SqlServerActs.ActSheetData sheet,SqlServerActs.ActDetails? details,
        SqlActExtraCommand.Original basis,SqlActExtraCommand delete,long id)
    {
        var after=delete.PrivatePayableSheetAfter(sheet);
        var original=sheet.Positions.Where(p=>p.OutOfKp && p.LineId.HasValue).ToDictionary(p=>p.PositionId);
        var positional=basis.Header.Identity.SmrMode=="pos";
        var sections=ProjectActSections(after,details,positional,basis.PayableAct!.RoundRows);
        var section=sections.SingleOrDefault(s=>s.SystemId==basis.SystemId);
        return new(id,basis.SystemId,section is null ? null : SectionAmountText(section),
            ProjectActSections(sheet,details,positional,basis.PayableAct.RoundRows).Select(s=>s.SystemId).ToArray(),sections.Select(s=>s.SystemId).ToArray(),
            after.Positions.Where(p=>p.LineId.HasValue && original.ContainsKey(p.PositionId))
                .ToDictionary(p=>p.PositionId,p=>(p.LineId!.Value,p.SystemId,original[p.PositionId].NumText,p.NumText)))
            {ExpectedSections=sections,RoundRows=basis.PayableAct.RoundRows,Positional=positional,
                RetainedRow=after.Positions.SingleOrDefault(p=>p.PositionId==id)};
    }

    private Action? ShowPayableRemoval(PayableRemoval change)
    {
        // A shared/protected extra remains an actual position without an
        // own act line. The native postimage supplies its new row during
        // readback; never preview it as a removed physical position.
        if(change.RetainedRow is not null || _rows is not { } rows || !ReferenceEquals(ActGrid.ItemsSource,rows) ||
            ActGrid.SelectedItem is not KsRowVm selected || selected.PositionId!=change.Removed) return null;
        var index=rows.IndexOf(selected);
        var sections=rows.Select((row,i)=>(Row:row,Index:i)).Where(item=>item.Row.IsSection).ToArray();
        if(!sections.Select(item=>item.Row.SystemId).SequenceEqual(change.BeforeSections) ||
            index<0 || selected.SystemId!=change.System) return null;
        var section=sections.SingleOrDefault(item=>item.Row.SystemId==change.System);
        var gone=change.BeforeSections.Except(change.AfterSections).ToHashSet();
        if(section.Row is null || section.Index>=index ||
            !change.AfterSections.SequenceEqual(change.BeforeSections.Where(id=>!gone.Contains(id))) ||
            gone.Contains(change.System)!=(change.Section is null) ||
            rows.Any(row=>!row.IsSection && gone.Contains(row.SystemId) && !ReferenceEquals(row,selected))) return null;
        var numbers=rows.Where(r=>!r.IsSection && change.Extras.ContainsKey(r.PositionId))
            .Select(r=>(Row:r,N:change.Extras[r.PositionId])).ToArray();
        if(numbers.Any(x=>x.Row.Num!=x.N.Before || x.Row.SystemId!=x.N.SystemId)) return null;
        var previous=sections.Where(item=>!gone.Contains(item.Row.SystemId))
            .Select(item=>(item.Row,Amount:item.Row.Amount)).ToArray();
        var next=change.ExpectedSections.ToDictionary(s=>s.SystemId,SectionAmountText);
        var removed=sections.Where(item=>gone.Contains(item.Row.SystemId)).Append((Row:selected,Index:index))
            .OrderBy(item=>item.Index).ToArray();
        void Restore()
        {
            if(!ReferenceEquals(_rows,rows) || !ReferenceEquals(ActGrid.ItemsSource,rows)) return;
            foreach(var (row,n) in numbers) row.Num=n.Before;
            foreach(var item in removed)
                if(!rows.Contains(item.Row)) rows.Insert(Math.Min(item.Index,rows.Count),item.Row);
            foreach(var (row,amount) in previous) row.Amount=amount;
        }
        try
        {
            // Remove only the selected row and headers that became empty
            // along its confirmed ancestor chain. In the unchanged collection
            // the reverse-order indices are exact; notifications may move rows.
            foreach(var item in removed.Reverse())
            {
                if(item.Index<rows.Count && ReferenceEquals(rows[item.Index],item.Row)) rows.RemoveAt(item.Index);
                else if(!rows.Remove(item.Row)) { Restore(); return null; }
            }
            foreach(var (row,n) in numbers) row.Num=n.After;
            foreach(var (row,_) in previous) row.Amount=next[row.SystemId];
            return Restore;
        }
        catch { Restore(); throw; }
    }

    private async Task RunScopedActWriteCoreAsync(ScopedPending pending,bool reconcileOnly)
    {
        var cs=pending.ConnectionString;
        var nonce=pending.Nonce;
        var actId=pending.ActId;
        // Freeze the source history at dispatch, not at a later journal-only retry.
        var previousHistory=pending.HistoryCursor;
        var cell=reconcileOnly ? null : _actCells?.Entries.LastOrDefault(x=>ReferenceEquals(x.Pending,pending));
        var reloadId=actId;
        long selectPosition=0;
        _inSave=true;
        string? failure=null;
        var unknown=reconcileOnly;
        var applied=false;
        var historyUnavailable=false;
        var historyAdded=false;
        var previewedTotals=false;
        Action? restorePayable=null;
        SqlWriteReceipt? confirmedReceipt=null;
        ContractCellSaveQueue? queue=null;
        try
        {
            // The input action owns the reservation synchronously. SQL runs
            // on the existing FIFO worker; only visual disabling is deferred
            // until the WPF cell has finished committing.
            Task<ContractCellSaveQueue.Receipt>? completion=null;
            Exception? dispatchError=null;
            if(!reconcileOnly)
            {
                OrderedWriteGate.Ticket? reservation=null;
                try
                {
                    var epoch=pending.Cursor.ProtocolEpoch;
                    queue=_scopedQueue ??=new ContractCellSaveQueue(new SqlWriteQueueMode(_scopedSession,epoch,
                        command=>Task.FromResult(SqlWriteExecutor.ExecutePrepared(cs,command))));
                    reservation=_scopedOrder.Reserve();
                    completion=queue.EnqueueScoped(pending.Command,reservation);
                    if(reservation.HasQueueAdmission)pending.PreviewReceipt=completion;
                    unknown=reservation.HasQueueAdmission;
                    // A synchronous refusal without a SQL result never crossed
                    // the transport, even if the FIFO already owns the ticket.
                    if(completion.IsCompletedSuccessfully &&
                        completion.Result is { Saved:false,UnknownCommit:false,ScopedResult:null } refusal &&
                        !refusal.RequiresScopedReconciliation(_scopedSession,pending.Command.Intent))
                        unknown=false;
                }
                catch(Exception ex)
                {
                    reservation?.DiscardIfUnused();
                    unknown=reservation?.HasQueueAdmission==true;
                    dispatchError=ex;
                }
            }
            await Task.Yield();
            if(cell is not null)
            {
                await cell.Prior;
                if(cell.Burst.Failed)
                {
                    // The single FIFO stops on an uncertain or rejected act command. Its exact
                    // pending owner and the full raw input list are retained by the first failure.
                    if(completion is not null) await completion;
                    return;
                }
                _scopedPending=pending;
                _inSave=true;
            }
            // Even pre-admission failure must not reload the grid reentrantly
            // inside CellEditEnding. Retain the captured raw input for recovery.
            if(dispatchError is not null)
                throw new InvalidOperationException(unknown ? "Исход отправки не подтверждён." : "Правка не отправлена.",
                    dispatchError);
            if(cell is null) EditorRoot.IsEnabled=false;
            else ApplyScopedInputAccess();
            if(cell is null && !reconcileOnly && completion is not null && (!completion.IsCompleted || completion.IsCompletedSuccessfully && completion.Result.Saved) &&
                Current is { } displayedAct && ScopedPendingOwnerCurrent(pending) && ReferenceEquals(ScopedReadCursor,pending.Cursor))
            {
                // Optional presentation must never change the commit/reconciliation outcome.
                try
                {
                    var shownSheet=_sheet;
                    KsFinancialPolicy.Amounts? Project()
                    {
                        try { return KsQuantityPreview.PendingTotals(displayedAct,pending.Command,shownSheet); }
                        catch(Exception) { return null; } // A discarded draft must not fault an unobserved task.
                    }
                    // The native graph can contain thousands of lines. Let the receipt win
                    // without waiting for a draft, and never repaint a newer or detached editor.
                    var payable=pending.Command.Adapter as SqlActExtraCommand;
                    var preset=payable?.MatchesPayableBasis(displayedAct)==true ? payable.PayableAfter :
                        (pending.Command.Adapter as SqlActQuantityCommand)?.FinancialDeletionPreview(displayedAct);
                    var projection=preset is not null ? Task.FromResult<KsFinancialPolicy.Amounts?>(preset) :
                        pending.Command.Adapter is SqlActQuantityCommand or SqlActExtraCommand
                        ? Task.Run(Project) : Task.FromResult(Project());
                    if((projection.IsCompleted || await Task.WhenAny(projection,completion)==projection) &&
                        (!completion.IsCompleted || completion.IsCompletedSuccessfully && completion.Result.Saved) &&
                        ReferenceEquals(_scopedPending,pending) && ScopedPendingOwnerCurrent(pending) &&
                        ReferenceEquals(ScopedReadCursor,pending.Cursor) && ReferenceEquals(Current,displayedAct) && ReferenceEquals(_sheet,shownSheet) &&
                        await projection is { } amounts)
                    {
                        if(amounts.Materials!=displayedAct.Materials || amounts.Smr!=displayedAct.Smr ||
                            amounts.Gross!=displayedAct.Total || amounts.Vat!=displayedAct.Vat)
                        {
                            previewedTotals=true;
                            ShowProvisionalTotals(amounts,_isPosSmr);
                        }
                        // Zero removes a real row and can renumber a different section, even with no money delta.
                        if(preset is not null && pending.Removal is { } removal && payable?.SpecialEmptyDeletionPositionId==removal.Removed)
                            restorePayable=ShowPayableRemoval(removal);
                    }
                }
                catch(Exception) { /* An optional UI preview must never detach an admitted write from its receipt. */ }
            }
            SetStatus(reconcileOnly ? "Сверка SQL COMMIT…" : "Сохранение КС-2 · S-01…");
            SqlWriteExecutionResult? result=null;
            var directInverseConflict=false;
            if(!reconcileOnly)
            {
                var receipt=await completion!;
                result=receipt.ScopedResult;
                unknown=receipt.RequiresScopedReconciliation(_scopedSession,pending.Command.Intent);
                // The exact FIFO ACK already checks owner, intent and terminal conflict evidence.
                // A journal response cannot stand in for that direct refusal.
                // Move history also has a graph CAS: its predecessor can become
                // invalid without any submitted order value changing.
                directInverseConflict=pending.Direction!=0 && !unknown && !receipt.Saved &&
                    result is { State:SqlWriteExecutionState.Rejected } &&
                    (result is { Conflict:not null } ||
                     (pending.Command.Adapter is SqlActExtraCommand { IsMoveInverse:true } ||
                      pending.Command.Adapter is SqlActAdjustmentCommand { IsDiscountInverse:true }) &&
                     result.ErrorType==nameof(SqlWriteDependencyException));
                applied=receipt.Saved && !unknown;
                if(!receipt.Saved || unknown)
                {
                    WithdrawScopedActPreview(pending,cell?.Burst,restorePayable,unknown);
                    restorePayable=null;
                    await queue!.SealScopedAndDrainAsync();
                    if(ReferenceEquals(_scopedQueue,queue)) _scopedQueue=null;
                    failure=receipt.Error;
                }
                else if(cell is null) await queue!.WhenIdleAsync();
            }
            if(reconcileOnly || unknown)
            {
                if(reconcileOnly) WithdrawScopedActPreview(pending,null,restorePayable,true);
                // Journal read/fence only. Never replay a possibly committed edit.
                result=await _reconcileScopedAct(pending);
                unknown=!SqlWriteReceipt.IsConfirmedNonApplication(_scopedSession,pending.Command.Intent,result,journalOnly:true) &&
                    !SqlWriteReceipt.IsConfirmed(_scopedSession,pending.Command.Intent,result);
            }
            // The async terminal result may retire only its own pending intent.
            if(!ReferenceEquals(_scopedPending,pending)) return;
            if(result is not null && SqlWriteReceipt.IsConfirmed(_scopedSession,pending.Command.Intent,result))
            {
                // Retire the exact intent before local history/selection work.
                // A failed UI projection must not make a confirmed SQL write
                // eligible for another reconciliation or another submission.
                applied=true;
                unknown=false;
                confirmedReceipt=result.Receipt!;
                _scopedPending=null;
                // Attachment is not SQL ownership. Keep the exact inverse on
                // the original document; publication waits for its window.
                if(!ScopedPendingDocumentCurrent(pending))
                {
                    RememberActRecoveryText($"Договор ID {pending.ContractId}, КС-2 ID {pending.ActId}\nОперация {pending.Command.Intent.OperationId:N} подтверждена SQL. Не повторять.\n{pending.Input}");
                    return;
                }
                failure=null;
                // Signing is an explicit lifecycle barrier, not a cell undo.
                // Reopen only through the confirmed checkbox, with fresh evidence.
                if(pending.Command.Adapter is SqlActSignatureCommand or SqlActLifecycleCommand or
                    SqlActPropertiesCommand { IsStructural:true } or SqlActAdjustmentCommand { IsDiscount:false } or
                    SqlActExtraCommand { IsStructural:true, SupportsStructuralHistory:false } or
                    SqlActQuantityCommand { IsStructural:true })
                {
                    _scopedUndo.Clear(); _scopedRedo.Clear();
                    if(pending.Command.Adapter is SqlActLifecycleCommand lifecycle)
                    {
                        // Deletion reloads the surviving list; creation resolves
                        // its own generated ID, never a later peer's latest act.
                        reloadId=0;
                        if(lifecycle.IsCreation)
                        {
                            try
                            {
                                reloadId=await lifecycle.ReadConfirmedCreatedIdAsync(cs,_scopedSession,result);
                            }
                            catch(Exception ex)
                            {
                                failure="SQL подтвердил создание; ID не прочитан. Обновите список, не создавайте повторно: "+ex.Message;
                            }
                        }
                    }
                }
                else if(pending.Direction!=0 || result.Receipt!.Changes.Any(change=>!change.Before.Equals(change.After)))
                {
                    // A confirmed no-op inverse or a lost source stack cannot become a new history step.
                    if(!result.Receipt!.Changes.Any(change=>!change.Before.Equals(change.After)) ||
                        !ScopedHistorySourceCurrent(pending.Direction,pending.HistorySource) ||
                        _scopedHistoryActId!=actId || !pending.Cursor.IsCompletedContinuationOf(previousHistory) ||
                        !ReferenceEquals(previousHistory,_scopedHistoryCursor) ||
                        (pending.Command.Adapter is not (SqlActChargeCommand or SqlActQuantityCommand or SqlActPropertiesCommand or SqlActExtraCommand) &&
                         pending.Command.Adapter is not SqlActAdjustmentCommand) ||
                        pending.Command.Adapter is SqlActAdjustmentCommand adjustment && !CanRetainScopedDiscountHistory(adjustment,result) ||
                        pending.Command.Adapter is SqlActExtraCommand candidateExtra && !CanRetainScopedActExtraHistory(candidateExtra,result))
                    {
                        _scopedUndo.Clear(); _scopedRedo.Clear();
                        historyUnavailable=true;
                    }
                    else
                    {
                        if(pending.Direction<0) _scopedUndo.RemoveAt(_scopedUndo.Count-1);
                        else if(pending.Direction>0) _scopedRedo.RemoveAt(_scopedRedo.Count-1);
                        else _scopedRedo.Clear();
                        var history=pending.Direction<0 ? _scopedRedo : _scopedUndo;
                        history.Add(new(pending.Command,result));
                        historyAdded=true;
                        if(history.Count>128) history.RemoveAt(0);
                    }
                }
                if(pending.Command.Adapter is SqlActExtraCommand extra)
                {
                    selectPosition=extra.SelectionId;
                    if(extra.IsCreation)
                        try { selectPosition=await extra.ReadConfirmedCreatedIdAsync(cs,_scopedSession,result); }
                        catch(Exception ex)
                        {
                            failure="SQL подтвердил создание доппозиции; ID не прочитан. Не создавайте повторно: "+ex.Message;
                        }
                }
            }
            else
            {
                if(result?.State==SqlWriteExecutionState.ConfirmedApplied) unknown=true;
                failure=unknown ? "Исход COMMIT не подтверждён. Нажмите «Обновить» для сверки." :
                    failure ?? "Правка отклонена. Проверьте актуальные данные.";
                if(!unknown)
                {
                    _scopedPending=null;
                    if(directInverseConflict && ScopedPendingOwnerCurrent(pending) &&
                        ScopedHistorySourceCurrent(pending.Direction,pending.HistorySource) &&
                        _scopedHistoryActId==pending.ActId &&
                        ReferenceEquals(ScopedReadCursor,pending.Cursor) &&
                        _scopedActFeedCursor is { } observed && observed.IsCompletedContinuationOf(pending.Cursor) &&
                        ReferenceEquals(previousHistory,_scopedHistoryCursor) &&
                        pending.Cursor.IsCompletedContinuationOf(previousHistory))
                    {
                        _scopedUndo.Clear(); _scopedRedo.Clear();
                        failure="Данные КС-2 изменились. Отмена или повтор не выполнены, история сброшена.";
                    }
                }
            }
        }
        catch(Exception ex)
        {
            // An error before submission is not an unknown COMMIT. An
            // error after confirmed SQL is a local readback/history problem,
            // not a failed save. Only unresolved dispatch retains the intent.
            if(applied)
            {
                unknown=false;
                if(ReferenceEquals(_scopedPending,pending)) _scopedPending=null;
                if(ScopedPendingOwnerCurrent(pending))
                {
                    _scopedUndo.Clear(); _scopedRedo.Clear();
                    failure="SQL подтвердил запись; требуется обновление данных, не повторяйте ввод: "+ex.Message;
                }
            }
            else
            {
                if(!unknown && ReferenceEquals(_scopedPending,pending)) _scopedPending=null;
                failure=ex.Message;
            }
            if(!applied)
            {
                WithdrawScopedActPreview(pending,cell?.Burst,restorePayable,unknown);
                restorePayable=null;
            }
            if(queue is not null) await queue.SealScopedAndDrainAsync();
            if(ReferenceEquals(_scopedQueue,queue)) _scopedQueue=null;
        }
        finally
        {
            if(!applied) restorePayable?.Invoke();
            _inSave=false;
        }
        // Do not publish a new selection for an unresolved creation or
        // deletion: the original pending owner must remain recoverable.
        // RetryAct_Click uses the same journal-only RefreshFromServer path.
        if(confirmedReceipt is null && !ScopedPendingOwnerCurrent(pending))
        {
            RememberActRecoveryText($"Договор ID {pending.ContractId}, КС-2 ID {actId}\nОперация {pending.Command.Intent.OperationId:N}\n"+
                (unknown ? "Не повторяйте до сверки COMMIT.\n" : "Операция не подтверждена.\n")+(cell?.Burst.Recovery??pending.Input));
            return;
        }
        if(confirmedReceipt is not null && !ScopedPendingDocumentCurrent(pending)) return;
        if(cell is not null && (!applied || failure is not null))
        {
            cell.Burst.Closing=cell.Burst.Failed=true;
            if(cell.Burst.Recovery is null) CaptureActCellRecovery(cell.Burst);
            if(cell.Burst.Entries.Count>1) { _scopedUndo.Clear(); _scopedRedo.Clear(); }
        }
        if(unknown)
        {
            _loadFailed=true;
            _contractLocked=true;
            ScopedReadCursor=null;
            _scopedInputs=null;
            _scopedCreationEnabled=false;
            ShowActUnavailable(failure ?? "Исход COMMIT не подтверждён. Повторите сверку SQL.");
        }
        else
        {
            if(previewedTotals && !applied) FillTiles();
            var confirmed=confirmedReceipt is null ? null : new ScopedConfirmedAct(pending,confirmedReceipt,
                pending.Command.Adapter is SqlActLifecycleCommand { IsCreation:true } ? reloadId : 0,
                pending.Command.Adapter is SqlActExtraCommand { IsCreation:true } ? selectPosition : 0);
            ActLoadSnapshot? ready=null;
            if(cell is not null && confirmed is not null)
            {
                confirmed=confirmed with { Earlier=cell.Burst.Proofs.ToArray() };
                cell.Burst.Proofs.Add(confirmed with { Earlier=[] });
                // A failed prefix owns the one required full readback, even
                // if journal reconciliation confirms it and a refused tail
                // still awaits this entry. No tail may skip that publication.
                if(cell.Burst.Failed && !ReferenceEquals(cell,cell.Burst.Entries[^1]))
                    failure??="SQL подтвердил запись; оставшиеся правки остановлены. Сверьте их с текущим актом, не повторяйте автоматически.";
            }
            if(cell is not null && confirmed is not null && (failure is null || cell.Burst.Failed))
            {
                var burst=cell.Burst;
                if(!burst.Failed && !ReferenceEquals(cell,burst.Entries[^1])) return;
                using var read=new CancellationTokenSource();
                burst.Reading=read;
                try
                {
                    ready=await _readActCellSnapshot(pending,confirmed,read.Token);
                }
                catch(Exception) { /* Required readback below handles real read failures. */ }
                finally { if(ReferenceEquals(burst.Reading,read)) burst.Reading=null; }
                if(!burst.Failed && !ReferenceEquals(cell,burst.Entries[^1])) return;
                if(!ScopedPendingOwnerCurrent(pending) || !IsVisible || burst.Attachment!=_exportAttachmentGeneration ||
                    burst.Generation!=_actLoadGeneration || !ReferenceEquals(burst.Observed,_scopedActFeedCursor))
                {
                    ready=null;
                    PreserveRetiredActDrafts();
                }
                if(!burst.Failed) ParkUntouchedActEditor(burst);
                while(!burst.Failed && ScopedPendingOwnerCurrent(pending) && IsVisible)
                {
                    if(ScopedActCellDraftActive())
                    {
                        var changed=burst.NextInput;
                        await changed.Task;
                        if(!ReferenceEquals(cell,burst.Entries[^1])) return;
                        continue;
                    }
                    // A detached application draft is not proof that WPF has
                    // released its row/template. Give its exact registered
                    // accepted editor the normal native idle finalization.
                    if(pending.DisplayOwner is { } display && ActInputOwnerCurrent(display) &&
                        burst.Entries.Any(x=>x.Pending.Command.Adapter is SqlActQuantityCommand) &&
                        GridEditInteraction.HasLayoutBlockingEdit(ActGrid))
                    {
                        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Loaded);
                        if(!burst.Failed && !ReferenceEquals(cell,burst.Entries[^1]))return;
                        if(ScopedActCellDraftActive())continue;
                        bool SameIdleOwner()=>ReferenceEquals(_actCells,burst) && !burst.Failed &&
                            ReferenceEquals(cell,burst.Entries[^1]) && IsVisible && ActInputOwnerCurrent(display) &&
                            !ScopedActCellDraftActive();
                        if(SameIdleOwner())GridEditInteraction.FinishIdleRowEdit(ActGrid,SameIdleOwner);
                        if(!burst.Failed && !ReferenceEquals(cell,burst.Entries[^1]))return;
                        if(ScopedActCellDraftActive())continue;
                        if(!ActInputOwnerCurrent(display))ready=null;
                    }
                    break;
                }
                if(ScopedActCellDraftActive()) PreserveRetiredActDrafts();
                burst.Closing=true;
            }
            if(cell is not null) cell.Burst.Publishing=true;
            if(historyAdded && pending.OrdinaryHistoryReadback)
                _scopedHistoryReadback=confirmed;
            var readbackGeneration=_actLoadGeneration+1;
            var matches=await ReloadAsync(reloadId,reuseList:false,requiredReadback:true,confirmedReadback:confirmed,prefetched:ready);
            if(_actLoadGeneration!=readbackGeneration || pending.ConnectionString!=_connectionString ||
                pending.Nonce!=_scopedReadNonce || pending.ContractId!=_contractId ||
                !ReferenceEquals(pending.Owner,Window.GetWindow(this)) ||
                confirmed is not null && matches is null && !_loadFailed) return;
            // Historical COMMIT evidence survives supersession. Do not retain
            // an inverse whose actual targets are no longer the own postimage.
            if(matches==true && pending.Command.Adapter is SqlActExtraCommand { PayableAfter:not null } payable &&
                (!payable.MatchesPayableAfter(Current) || pending.Removal?.Matches(_sheet,_details)!=true)) matches=false;
            if(matches==true && pending.Command.Adapter is SqlActQuantityCommand quantity &&
                !quantity.MatchesFinancialDeletionAfter(Current,_sheet)) matches=false;
            if(applied && matches==false)
            {
                _scopedUndo.Clear(); _scopedRedo.Clear();
                selectPosition=0;
                if(!_loadFailed)
                    failure??="SQL подтвердил запись, но её точные значения уже не совпадают с текущим снимком. История сброшена; не повторяйте ввод.";
            }
        }
        var readbackContinuous=ScopedReadCursor is { } current && current.IsCompletedContinuationOf(pending.Cursor) &&
            current.IsCompletedContinuationOf(previousHistory);
        if(failure is null && !_loadFailed && !readbackContinuous)
            failure="SQL подтвердил операцию в прежней истории. Загружено текущее состояние; не повторяйте запись автоматически.";
        if(selectPosition>0 && readbackContinuous && !_loadFailed && _actId==actId && _connectionString==cs &&
            _rows?.FirstOrDefault(row=>!row.IsSection && row.PositionId==selectPosition && row.InAct) is { } restored)
        {
            GridSelectionScope.SelectRows(ActGrid,new[]{restored});
            ActGrid.ScrollIntoView(restored);
        }
        if(failure is null)
        {
            SetStatus(_loadFailed ? "SQL подтвердил правку; требуется повторная загрузка." :
                historyUnavailable ? "КС-2 сохранена · точная отмена недоступна, история сброшена." :
                "КС-2 сохранена · S-01",_loadFailed || historyUnavailable);
            return;
        }
        SetStatus("S-01: "+failure,true);
        if(cell is not null && cell.Burst.Recovery is null) CaptureActCellRecovery(cell.Burst);
        var recoveryText=$"Договор ID {pending.ContractId}, КС-2 ID {actId}\n"+
            $"Операция {pending.Command.Intent.OperationId:N}\n{failure}\n"+
            (applied ? "Запись подтверждена SQL. Не повторяйте ввод; обновите данные.\n" :
                unknown ? "Не повторяйте ввод до сверки COMMIT.\n" : "Сравните с серверными данными перед повторным вводом.\n")+
            (cell is null ? pending.Input : cell.Burst.Recovery);
        RememberActRecoveryText(recoveryText);
        if(ScopedPendingOwnerCurrent(pending) && IsVisible) ShowActRecoveryText(recoveryText);
    }
}
