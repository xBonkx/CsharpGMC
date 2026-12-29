using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // A standalone Materials group uses its real single-command completion/recovery. The shared
    // display context never becomes the writable _scopedCellBurst or authorizes another admission.
    private void CaptureAdmittedMaterialGroup(SqlWritePreparedCommand writer, Task<ContractCellSaveQueue.Receipt> completion,
        CellEditRecoveryLedger.Attempt recovery, Action<PendingCellOutcome> settled)
    {
        if (writer.Adapter is SqlProcurementFieldCommand { IsMaterialInvoiceFact: true })
        {
            CaptureAdmittedMaterialFacts(writer, completion, recovery, settled);
            return;
        }
        if (completion.IsCompleted || _scopedCellBurst is not null || _acceptedCellTab is not null || !OrdinaryEstimateMoneyOwner ||
            _visibleEstimateMode != "materials" || _materialsMode != "same" || !MaterialsPanel.IsVisible ||
            _estimate is not { } doc || _scopedCursor is not { IsPartial:false } owner || _scopedReadNonce is not { } nonce ||
            writer.Adapter is not SqlPurchasePriceKeyCommand { Field:SqlPositionNumericField.SalePrice, RequiresOwnedMaterialsJournalProof:true,
                HasDisplayedGroup:true } command || !ReferenceEquals(command.Intent,writer.Intent) || writer.Intent.AtomicGroupId is null ||
            !SqlServerCostSummary.UnsignedMaterialOwner(writer,_contractId) ||
            _scopedMaterialsEditor is not { Field:"price", Row:{ IsGroup:true, IsSystemHeader:false } row } editor ||
            editor.Ids.Length is < 2 or > SqlPurchasePriceKeyCommand.MaxInteractivePurchaseMembers ||
            !ReferenceEquals(row,MaterialsGrid.CurrentCell.Item) || !command.MatchesOwnedGroupComposition(editor.Ids) ||
            !recovery.PositionIds.SequenceEqual(editor.Ids) ||
            _materialsSalePreviews.Count != 1 || !_materialsSalePreviews.TryGetValue((row,null),out var paint) ||
            paint.Uncertain || paint.SupersededFinancial || !paint.Financial || paint.Batch is not { } batch ||
            !ReferenceEquals(batch.Inputs,writer.Intent.Changes) || batch.Before.Count != editor.Ids.Length ||
            batch.After.Count != editor.Ids.Length || !editor.Ids.All(id => batch.Before.TryGetValue(id,out var before) &&
                before is { ParentId:null, Fact:null, NativeProcurementId:null, Work:false, IsAreaSummary:false } &&
                batch.After.TryGetValue(id,out var after) && after == (before with { Price=after.Price })) ||
            writer.Intent.Changes.Any(c => c.Target.Field != "price" &&
                (c.Target.Field != "formula_price" || c.Expected.Value is not null || c.Desired.Value is not null))) return;
        var rows=MaterialsGrid.ItemsSource; var built=_materialsBuilt; var visit=_materialsFeedVisit;
        var cursor=_scopedMaterialsCursor; var observed=_materialsFeedObserved; var snapshot=_materialsData;
        bool Same(SqlWriteFeedCursor? c) => c?.IsSameCompletedCheckpoint(owner)==true;
        bool Owns() => !completion.IsCompleted && !_detached && OrdinaryEstimateMoneyOwner && _materialsMode == "same" &&
            visit == _materialsFeedVisit && _materialsRevision == _serverRevision && _publishedEstimateRevision == _serverRevision &&
            ReferenceEquals(snapshot,_materialsData) && ReferenceEquals(snapshot,editor.Snapshot) &&
            ReferenceEquals(built,_materialsBuilt) && ReferenceEquals(rows,MaterialsGrid.ItemsSource) &&
            ReferenceEquals(cursor,_scopedMaterialsCursor) && ReferenceEquals(cursor,_materialsFeedBasis) && Same(cursor) &&
            ReferenceEquals(observed,_materialsFeedObserved) && Same(observed) && Same(_scopedFeedCursor ?? owner) &&
            ReferenceEquals(paint,_materialsSalePreviews.GetValueOrDefault((row,null))) && !paint.Uncertain &&
            paint.SettledAfter == long.MaxValue && _materialsSalePreviews.Count == 1;
        StartStandaloneMoney(doc,owner,nonce,editor.Ids[0],writer,completion,recovery,settled,Owns);
    }

    private AcceptedCellTab? StartStandaloneMoney(EstimateDocument doc,SqlWriteFeedCursor owner,string nonce,long id,
        SqlWritePreparedCommand writer,Task<ContractCellSaveQueue.Receipt> completion,CellEditRecoveryLedger.Attempt recovery,
        Action<PendingCellOutcome> settled,Func<bool> owns,string field="price")
    {
        if (_scopedCellBurst is not null || _acceptedCellTab is not null || !owns()) return null;
        var display = new ScopedCellBurst(doc,owner,nonce,_sqlConnectionString,null) { Running=true };
        display.Accepted.Add(new(id, field,writer,recovery,completion) { PricePreview=settled });
        CaptureAcceptedCellTab(display);
        if (_acceptedCellTab is not { } tab || !ReferenceEquals(tab.Burst,display)) return null;
        tab.StandaloneCurrent=owns;
        return tab;
    }

    // Normal feed visits always advance, including during our own visibility setters.
    // The local display lease can follow only a synchronous, observed old→new transition.
    // Inside IsVisibleChanged the source may already be hidden while the target is still hidden.
    internal sealed class AcceptedCostVisits(Func<(long Estimate,long Materials,long Summary)> read,Func<string,bool> visible,
        Func<long>? totalsRead = null)
    {
        private (long Estimate,long Materials,long Summary) floor=read();
        private long totalsFloor=totalsRead?.Invoke() ?? 0;
        private (string From,string To)? move;
        private bool retired;

        private bool Cost(string page) => page is "estimate" or "materials" or "summary" || totalsRead is not null && page=="totals";
        private bool Only(string page) => visible("estimate")==(page=="estimate") &&
            visible("materials")==(page=="materials") && visible("summary")==(page=="summary") && (totalsRead is null || visible("totals")==(page=="totals"));
        private bool Observed(bool finished)
        {
            var now=read();
            if (move is not {} own) return now==floor && (totalsRead is null || totalsRead()==totalsFloor);
            bool Cell(string page,long before,long count)
            {
                var old=page==own.From; var next=page==own.To; var shown=visible(page);
                return old==next ? count==before && shown==old :
                    count==unchecked(before+1) && shown==next || !finished && count==before && shown==old;
            }
            return Cell("estimate",floor.Estimate,now.Estimate) && Cell("materials",floor.Materials,now.Materials) &&
                Cell("summary",floor.Summary,now.Summary) && (totalsRead is null || Cell("totals",totalsFloor,totalsRead()));
        }
        internal bool Current => !retired && Observed(false);
        internal Action? Begin(string from,string to,Func<bool> owner)
        {
            if (move is not null || from==to || !Cost(from) || !Cost(to) || !Current || !owner() || !Only(from)) return null;
            move=(from,to);
            var active=true;
            return () =>
            {
                if (!active) return;
                active=false;
                if (owner() && Observed(true)) { floor=read(); totalsFloor=totalsRead?.Invoke() ?? 0; }
                else retired=true;
                move=null;
            };
        }
    }

    // A genuinely empty sibling has no retained native data, cursor or active
    // read. It can borrow the checked accepted image but never an editor original.
    private bool ColdAcceptedBasis(string mode) => mode switch
    {
        "materials" => !_materialsBusy && !_materialsLoading && _materialsData is null && _materialsBuilt.Count==0 &&
            _materialsFeedBasis is null && _materialsFeedObserved is null && _scopedMaterialsCursor is null &&
            _scopedMaterialsCells is null && _scopedMaterialsInvoiceFact is null && _materialsSalePreviews.Count==0,
        "summary" => !_summaryBusy && !_summaryLoading && _costSummaryData is null && _summaryPublishedAmounts is null &&
            _summaryFeedBasis is null && _summaryFeedObserved is null && _scopedSummaryCursor is null && _scopedSummaryOwner is null &&
            _scopedSummaryNumbers is null && _scopedSummaryArticles is null && _summaryMoneyDrafts.Count==0 && !_summarySupplierReadPending,
        "totals" => !_totalsLoading && !_totalsBindingIncomplete && _costTotalsData is null && _totalsFeedOwner is null &&
            _totalsFeedObserved is null && _totalsPublishedCursor is null && _totalsPublishedRead is null &&
            _scopedTotalsGridOriginal is null && _totalsPendingDisplay is null,
        _ => false,
    };

    private bool ColdAcceptedAvailable(string mode, AcceptedCellTab? tab = null)
    {
        if (!ColdAcceptedBasis(mode)) return false;
        var grid=mode switch { "materials"=>MaterialsGrid, "summary"=>SummaryGrid, "totals"=>TotalsGrid, _=>null };
        return grid?.ItemsSource is null || tab?.ColdDisplay is { } loan && loan.Mode==mode &&
            ReferenceEquals(loan.Grid,grid) && loan.OwnsMountedSource;
    }

    private Func<bool> CaptureAcceptedWarmTotals(EstimateDocument doc, SqlWriteFeedCursor owner, string nonce, Func<bool> summaryCurrent)
    {
        var totals=_totalsPublishedRead; var totalRows=TotalsGrid?.ItemsSource; var kinds=_scopedFeedKinds;
        bool Same(SqlWriteFeedCursor? c) => c?.IsSameCompletedCheckpoint(owner)==true;
        return () => totals is { HistoryLost: false } && kinds is not null && _scopedFeedKinds is { } live && kinds.SetEquals(live) &&
            totals.EnabledKinds.SetEquals(kinds) && _totalsFeedKinds?.SetEquals(kinds)==true && totalRows is not null && !_totalsLoading && !_totalsBindingIncomplete &&
            _totalsPendingDisplay is null && !HasGridEdit(TotalsGrid) && _totalsRevision==_serverRevision &&
            ReferenceEquals(totals,_totalsPublishedRead) && ReferenceEquals(totalRows,TotalsGrid?.ItemsSource) &&
            ReferenceEquals(totals.Totals,_costTotalsData) && totals.Document==doc.Totals && ReferenceEquals(owner,_totalsFeedOwner) &&
            Same(totals.Cursor) && ReferenceEquals(totals.Cursor,_totalsPublishedCursor) && Same(_totalsFeedObserved) &&
            (summaryCurrent() || totals.Opening is { } opening && opening.Nonce==nonce &&
                opening.Data.Origin?.ContractId==doc.ContractId && ReferenceEquals(opening.Data.DocumentTotals,totals.Document));
    }

    // Only a canonical graph projection already painted by this exact standalone writer.
    // Validate the warm cost snapshots off-dispatcher after admission; no SQL or second contract calculation.
    private void CaptureAdmittedDiscount(SqlWritePreparedCommand writer,Task<ContractCellSaveQueue.Receipt> completion,
        CellEditRecoveryLedger.Attempt recovery,Action<PendingCellOutcome> settled,SqlFinancialGraphCommand.DiscountPriceDisplay projection,
        SqlFinancialGraphOriginal? checkedInverseBasis)
    {
        bool NativeOwner(SqlFinancialGraphCommand graph) => checkedInverseBasis is null
            ? ReferenceEquals(graph.Original,_scopedEstimateFinancial?.Original) : graph.PriceDiscountSmrMode is ("sum" or "pos" or "systems") &&
              ReferenceEquals(checkedInverseBasis,_scopedEstimateFinancial?.Original);
        if (completion.IsCompleted || !OrdinaryEstimateMoneyOwner || _visibleEstimateMode != "estimate" ||
            !EstimateTablePanel.IsVisible || _estimate is not {SmrMode:"sum" or "pos" or "systems" or "percent",RoundRows:true} doc ||
            _scopedCursor is not { IsPartial:false } owner || _scopedReadNonce is not {} nonce ||
            writer.Adapter is not SqlFinancialGraphCommand graph || doc.SmrMode!=graph.PriceDiscountSmrMode ||
            !ReferenceEquals(graph,projection.Command) || !ReferenceEquals(doc,projection.Source) ||
            !ReferenceEquals(writer.Intent,graph.Intent) || !NativeOwner(graph) ||
            !ReferenceEquals(projection.Money,_paintedDiscountMoney) ||
            AcceptedMoneyImage.DiscountAnchor(projection) is not int anchor ||
            projection.Money.ContractId != doc.ContractId) return;
        var mat=_materialsData; var matGrid=MaterialsGrid?.ItemsSource; var matBasis=_scopedMaterialsCursor; var matSeen=_materialsFeedObserved;
        var matRows=_materialsBuilt;
        var sum=_summaryPublishedAmounts; var sumGrid=SummaryGrid?.ItemsSource; var sumBasis=_scopedSummaryCursor; var sumSeen=_summaryFeedObserved;
        var sumBaseline=_summaryAggregateBaseline;
        var session=_scopedSession; var admittedKinds=_scopedFeedKinds;
        var visits=new AcceptedCostVisits(()=>(_scopedEstimateVisit,_materialsFeedVisit,_summaryFeedVisit),
            page => page switch { "estimate"=>EstimateTablePanel.IsVisible,"materials"=>MaterialsPanel.IsVisible,
                "summary"=>SummaryPanel.IsVisible,_=>TotalsPanel.IsVisible }, ()=>_totalsFeedVisit);
        bool Same(SqlWriteFeedCursor? c) => c?.IsSameCompletedCheckpoint(owner)==true;
        bool MaterialBasis() => mat is not null && matGrid is not null && _materialsMode=="kp" && !_materialsBusy && !_materialsLoading &&
            _materialsKpContract==doc.ContractId && _materialsRevision==_serverRevision &&
            visits.Current && ReferenceEquals(mat,_materialsData) && ReferenceEquals(mat,_materialsKpPublished) &&
            _materialsKpCounts is not null && ReferenceEquals(matRows,_materialsBuilt) && ReferenceEquals(matGrid,MaterialsGrid?.ItemsSource) &&
            ReferenceEquals(matBasis,_scopedMaterialsCursor) && ReferenceEquals(matBasis,_materialsFeedBasis) && Same(matBasis) &&
            ReferenceEquals(matSeen,_materialsFeedObserved) && Same(matSeen) && admittedKinds is not null && _materialsFeedKinds?.SetEquals(admittedKinds)==true;
        bool Mat() => _materialsSalePreviews.Count==0 && MaterialBasis() && !HasGridEdit(MaterialsGrid);
        bool Sum() => sum is not null && sumGrid is not null && _summaryMode=="kp" && !_summaryLoading && !_summaryBusy &&
            visits.Current && _summaryRevision==_serverRevision && _summaryMoneyDrafts.Count==0 &&
            ReferenceEquals(sumBaseline,_summaryAggregateBaseline) && ReferenceEquals(sum,sumBaseline?.AmountSnapshot) &&
            ReferenceEquals(sum,_summaryPublishedAmounts) && ReferenceEquals(sum.Data,_costSummaryData) && sum.Data.Origin?.ContractId==doc.ContractId &&
            ReferenceEquals(sumGrid,SummaryGrid?.ItemsSource) && !HasGridEdit(SummaryGrid) && ReferenceEquals(owner,_scopedSummaryOwner) &&
            ReferenceEquals(sumBasis,_scopedSummaryCursor) && Same(sumBasis) && ReferenceEquals(sumSeen,_summaryFeedObserved) && Same(sumSeen) &&
            admittedKinds is not null && _summaryFeedKinds?.SetEquals(admittedKinds)==true;
        bool Owner() => !completion.IsCompleted && !_detached && IsLoaded && IsVisible && IsEnabled && OrdinaryEstimateMoneyOwner &&
            session==_scopedSession && ReferenceEquals(doc,_estimate) && ReferenceEquals(owner,_scopedCursor) &&
            nonce==_scopedReadNonce && NativeOwner(graph) &&
            ReferenceEquals(projection.Money,_paintedDiscountMoney) && Same(_scopedFeedCursor ?? owner);
        bool Owns() => visits.Current && Owner();
        var Totals=CaptureAcceptedWarmTotals(doc,owner,nonce,Sum);
        var warmMat=Mat(); var warmSum=Sum(); var warmTotal=Totals();
        var cold=checkedInverseBasis is null && admittedKinds?.Contains(writer.Intent.Kind)==true;
        var coldMat=cold && ColdAcceptedAvailable("materials");
        var coldSum=cold && ColdAcceptedAvailable("summary");
        var coldTotal=cold && ColdAcceptedAvailable("totals");
        if (!warmMat && !warmSum && !warmTotal && !coldMat && !coldSum && !coldTotal ||
            StartStandaloneMoney(doc,owner,nonce,anchor,writer,completion,recovery,settled,Owns) is not {} tab) return;
        tab.BeginOwnMove=(from,to) => visits.Begin(from,to,()=>Owner() && ReferenceEquals(tab,_acceptedCellTab) &&
            tab.Burst.Connection==_sqlConnectionString && !_serverConflict && _scopedUnresolved is null);
        _=Prepare();
        async Task Prepare()
        {
            using var work=tab.DiscountPreparation=new CancellationTokenSource();
            var token=work.Token;
            try
            {
                var ready=await Task.Run(() =>
                {
                    var delta=AcceptedMoneyImage.FromSmrDiscount(doc,graph,projection,token);
                    var material=warmMat ? delta?.Materials(mat!,token) : null;
                    var summary=warmSum ? delta?.ProjectSummary(sum!.Data,sum,token) : null;
                    return (delta, material, summary);
                },token);
                if (ready.delta is null || !ReferenceEquals(tab,NavigableCellTab) || !Owns()) return;
                tab.DiscountMaterials=ready.material;
                tab.WarmDiscountTarget=mode => mode=="materials" && ready.material is not null && Mat() ||
                    mode=="summary" && ready.summary is not null && Sum() || mode=="totals" && warmTotal && Totals() ||
                    ReferenceEquals(admittedKinds,_scopedFeedKinds) && ColdAcceptedAvailable(mode,tab) &&
                    (mode=="materials" && coldMat || mode=="summary" && coldSum || mode=="totals" && coldTotal);
                tab.Delta=Task.FromResult<AcceptedMoneyImage?>(ready.delta);
                if (checkedInverseBasis is null && doc.SmrMode=="sum" && ready.material is not null && Mat() &&
                    tab.Burst.Accepted is [var first] && _scopedQueue is {Blocked:false} queue)
                    _discountNoteOffer=new(tab,first,queue,ready.delta,() => !_detached && IsLoaded && IsVisible && IsEnabled &&
                        session==_scopedSession && visits.Current && ReferenceEquals(doc,_estimate) &&
                        ReferenceEquals(owner,_scopedCursor) && NativeOwner(graph) && nonce==_scopedReadNonce &&
                        tab.Burst.Connection==_sqlConnectionString && _publishedEstimateRevision==_serverRevision &&
                        Same(_scopedFeedCursor ?? owner) && MaterialBasis());
                if (ready.summary is not null && Sum()) tab.AcceptedSummarySource=sum!.Data;
                KeepAcceptedMoney(tab,projection.Money,Owns,tab.AcceptedSummarySource is not null ? ready.summary : null);
            }
            catch(OperationCanceledException) when(token.IsCancellationRequested) { }
            catch(Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
            finally { tab.DiscountPreparation=null; }
        }
    }

    // The target is a warm published Materials snapshot, not another queue or a
    // supplier-name lookup. Both typed inputs describe the same physical procurement.
    private void CaptureAdmittedSupplier(SqlWritePreparedCommand writer, SupplierHandoff proof,
        Task<ContractCellSaveQueue.Receipt> completion, CellEditRecoveryLedger.Attempt recovery, Action<PendingCellOutcome> settled)
    {
        var choice=proof.Choice; var count=proof.Selected.Count;
        if(completion.IsCompleted || !SummarySupplierSelectionDocument || !OrdinaryEstimateMoneyOwner ||
            _estimate is not {} doc || _scopedCursor is not {IsPartial:false} owner || _scopedReadNonce is not {} nonce ||
            !ScopedSummaryUnfiltered || _summaryMode!="kp" || _summarySalePreviewOwner is not {} paint || paint.Cells.Count!=count ||
            !_summaryMoneyDrafts.TryGetValue(writer.Intent.OperationId,out var draft) || !ReferenceEquals(draft.DisplayWriter,writer) ||
            _summaryAggregateBaseline is not {} baseline || !ReferenceEquals(proof.Summary,baseline.AmountSnapshot.Data) ||
            writer.Adapter is not SqlProcurementFieldCommand {IsOwnedSummarySupplier:true} cmd || !ReferenceEquals(cmd.Intent,writer.Intent) ||
            recovery.PositionIds.Count!=count || _scopedSummarySuppliers is not {} supplies ||
            choice is not null && choice.ProtocolEpoch!=owner.ProtocolEpoch ||
            _scopedMaterialsSupplier is not {Locked:false} basis || _materialsData is not {Locked:false} data || !MaterialsRowsPublished(data) ||
            MaterialsGrid?.ItemsSource is not System.Collections.ObjectModel.ObservableCollection<MaterialsRow> initial)return;
        var sourceRows=_materialsById;
        var sumCursor=_scopedSummaryCursor; var sumSeen=_summaryFeedObserved; var matSeen=_materialsFeedObserved;
        var kinds=_scopedFeedKinds; var conn=_sqlConnectionString; var session=_scopedSession;
        var summaryRows=SummaryGrid.ItemsSource; var filter=_summaryTransportFilterVersion;
        var rev=_serverRevision;
        SupplierNotePrefix? noteOffer=null;
        bool Same(SqlWriteFeedCursor? c)=>c?.IsSameCompletedCheckpoint(owner)==true;
        bool Basis()=>!_detached && IsLoaded && IsVisible && IsEnabled && !_serverConflict && _scopedUnresolved is null &&
            _saveError is null && OrdinaryEstimateMoneyOwner && nonce==_scopedReadNonce && conn==_sqlConnectionString &&
            session==_scopedSession && ReferenceEquals(doc,_estimate) && ReferenceEquals(owner,_scopedCursor) &&
            Same(_scopedFeedCursor??owner) && rev==_serverRevision && rev==_publishedEstimateRevision &&
            rev==_materialsRevision && rev==_summaryRevision && !_materialsBusy && !_materialsLoading && !_refreshing &&
            !_summaryBusy && !_summaryLoading && _materialsPendingOrder is null && _materialsSupplierPublication is null &&
            (_materialsSalePreviews.Count==0 || _materialsSalePreviews.Count==1 && noteOffer?.Painted is {} tail &&
                noteOffer.NotePaint is {Financial:false,Uncertain:false} ownedNote && ReferenceEquals(ownedNote,_materialsSalePreviews.GetValueOrDefault((tail,null)))) &&
            ReferenceEquals(data,_materialsData) &&
            ReferenceEquals(basis,_scopedMaterialsSupplier) && ReferenceEquals(basis.Cursor,_scopedMaterialsCursor) &&
            ReferenceEquals(basis.Cursor,_materialsFeedBasis) && Same(basis.Cursor) && Same(matSeen) && ReferenceEquals(matSeen,_materialsFeedObserved) &&
            ReferenceEquals(proof.Summary,_costSummaryData) && ReferenceEquals(baseline,_summaryAggregateBaseline) &&
            ReferenceEquals(summaryRows,SummaryGrid.ItemsSource) && ReferenceEquals(supplies,_scopedSummarySuppliers) &&
            ReferenceEquals(paint,_summarySalePreviewOwner) && paint.Cells.Count==count &&
            ReferenceEquals(draft,_summaryMoneyDrafts.GetValueOrDefault(writer.Intent.OperationId)) && _summaryMoneyDrafts.Count==1 &&
            ReferenceEquals(owner,_scopedSummaryOwner) && ReferenceEquals(sumCursor,_scopedSummaryCursor) &&
            ReferenceEquals(sumCursor,_summaryFeedBasis) && Same(sumCursor) && ReferenceEquals(sumSeen,_summaryFeedObserved) && Same(sumSeen) &&
            _summaryMode=="kp" && ScopedSummaryUnfiltered && filter==_summaryTransportFilterVersion && !_summaryReadOnlyShape &&
            kinds is not null && kinds.Contains(writer.Intent.Kind) && _scopedFeedKinds?.SetEquals(kinds)==true &&
            _materialsFeedKinds?.SetEquals(kinds)==true && _summaryFeedKinds?.SetEquals(kinds)==true;
        var visits=new AcceptedCostVisits(()=> (_scopedEstimateVisit,_materialsFeedVisit,_summaryFeedVisit),
            page=>page switch {"estimate"=>EstimateTablePanel.IsVisible,"materials"=>MaterialsPanel.IsVisible,
                "summary"=>SummaryPanel.IsVisible,_=>TotalsPanel.IsVisible},()=>_totalsFeedVisit);
        bool Owns()=>!completion.IsCompleted && visits.Current && Basis();
        if(StartStandaloneMoney(doc,owner,nonce,recovery.PositionIds[0],writer,completion,recovery,settled,Owns,"supplier") is not {} tab)return;
        void WithdrawSource()
        {
            // The readback owner can already be invalid. Never clear a newer cell or
            // claim an unknown COMMIT was rejected; only retire this provisional display.
            if(!tab.Navigated || tab.Burst.Accepted is not [var own] ||
                PendingOrConfirmedPrice(own) && !_serverConflict && _scopedUnresolved is null)return;
            bool Mounted()=>ReferenceEquals(doc,_estimate) && ReferenceEquals(proof.Summary,_costSummaryData) &&
                ReferenceEquals(baseline,_summaryAggregateBaseline) && ReferenceEquals(summaryRows,SummaryGrid.ItemsSource) &&
                ReferenceEquals(paint,_summarySalePreviewOwner) && ReferenceEquals(draft,_summaryMoneyDrafts.GetValueOrDefault(writer.Intent.OperationId));
            if(!Mounted())return;
            ++_summaryDraftGeneration; _summaryMoneyRequest.Cancel(); _summaryRetryFrame=null;
            RestoreSummaryMoneyShape(Mounted);
            if(!Mounted())return;
            ClearSummaryAggregateLabels();
            if(Mounted())ClearSummarySalePreview(paint);
        }
        var display=tab.SupplierDisplay=new SupplierMaterialDisplay(this,data,p=>proof.Selected.ContainsKey(p.Id)?sourceRows[p.Id]:p,initial,
            ()=>ReferenceEquals(tab,NavigableCellTab),WithdrawSource);
        tab.BeginOwnMove=(from,to)=>from is ("summary" or "materials") && to is ("summary" or "materials") && display.Ready
            ? visits.Begin(from,to,Basis):null;
        tab.SummaryOriginReturn=()=>ReferenceEquals(tab,NavigableCellTab) && Owns();
        tab.RestoreSummaryAggregate=()=>RefreshSummaryMoneyDrafts(baseline);
        _=Prepare();
        async Task Prepare()
        {
            using var work=tab.DiscountPreparation=new CancellationTokenSource();
            var token=work.Token; var options=CaptureMaterialsProjectionOptions();
            try
            {
                var ready=await Task.Run(()=>
                {
                    var ids=recovery.PositionIds.ToHashSet();
                    if(ids.Count!=count || !ids.SetEquals(proof.Selected.Keys) ||
                        PreparedSupplierName(writer,choice?.Id)!=proof.Name)return null;
                    var keys=cmd.ReadbackKeys();
                    if(keys.Length!=count || !keys.ToHashSet().SetEquals(proof.Originals.Select(o=>(o.ProcurementId,o.PositionId))))return null;
                    foreach(var before in proof.Originals)
                    {
                        token.ThrowIfCancellationRequested();
                        if(before is not {DocumentLocked:false,LegalOwner:null,LegalBase:null,MaterialCompanyId:null,
                            NativeParentId:null,Identity:{Schema32Fixture:true,ParentId:null,StageSourceId:null}} ||
                            before.LegalOutOfKp==true || !proof.Selected.TryGetValue(before.PositionId,out var w) ||
                            !ReferenceEquals(w,supplies.GetValueOrDefault(before.PositionId)) ||
                            w.Form is not ("" or "kp") || !w.Matches(before,owner.ProtocolEpoch,doc.ContractId,before.PositionId) ||
                            !basis.Originals.TryGetValue(before.PositionId,out var native) || !before.SameEvidence(native))return null;
                    }
                    // Verify every selected physical row on both sides, including SQL
                    // NULL vs a real zero invoice. No per-ID scan of a large unindexed tab.
                    var selected=proof.Originals.Select(o=>(o.PositionId,o.ProcurementId,proof.Selected[o.PositionId].SupplierId,o.SupplierName));
                    if(SqlServerCostSummary.PreparedSummarySupplierRows(proof.Summary,writer.Intent.Changes,selected,choice?.Id,proof.Name,token,
                        r=>proof.Selected[r.Id].MatchesPublishedRow(r)) is null)return null;
                    var seen=new HashSet<long>(); var valid=true;
                    var image=MaterialsProjection.PreviewRows(data,ids,r=>
                    {
                        token.ThrowIfCancellationRequested();
                        var w=proof.Selected[r.Id];
                        if(!seen.Add(r.Id) || !ReferenceEquals(r,sourceRows.GetValueOrDefault(r.Id)) ||
                            r is not {ParentId:null,Work:false,IsAreaSummary:false,NativeSaleValues:not null,NativeCostValues:{SupplierKnown:true} costs} ||
                            r.NativeProcurementId!=w.ProcurementId || r.SystemId!=w.SystemId || r.Name!=(w.PositionName??"") ||
                            r.Unit!=(w.Unit??"") || r.Supplier!=(w.SupplierName??"") || costs.SupplierId!=w.SupplierId ||
                            !costs.MatchesBefore("cost_price",SqlWriteValue.From(w.NativeInvoiceFact)))
                        {valid=false;return r;}
                        return r.Supplier==proof.Name ? r : r with {Supplier=proof.Name};
                    });
                    return !valid || seen.Count!=count || ReferenceEquals(image,data)?null:display.Prepare(image,options,token);
                },token);
                if(ready is not null && Owns() && ReferenceEquals(tab,NavigableCellTab) && ReferenceEquals(initial,MaterialsGrid?.ItemsSource) &&
                    options.OrderVersion==_materialsOrderVersion && options.Mode==_materialsMode && options.Sort==_materialsSort)
                {
                    display.Install(ready);
                    if (proof.Originals is [{Value.Value:long oldId} before] && choice is {Id:>0} next && oldId>0 &&
                        next.Id!=oldId && tab.Burst.Accepted is [var first] && _scopedQueue is {Blocked:false} queue)
                        display.Note=noteOffer=new(tab,first,queue,before);
                }
            }
            catch(OperationCanceledException) when(token.IsCancellationRequested){}
            catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex);}
            finally{tab.DiscountPreparation=null;}
        }
    }

    private void RetireStandaloneMoney(SqlWritePreparedCommand writer)
    {
        if (_discountNoteOffer is {} offer && ReferenceEquals(offer.Prefix.Command,writer))
        {
            if (offer.Tail?.Accepted is [{Field:"cost_price"}]) ResetMaterialsAggregate(restoreTiles:true);
            _discountNoteOffer=null;
        }
        if (_acceptedCellTab is { StandaloneCurrent:not null, Burst.Accepted:[var own] } tab && ReferenceEquals(own.Command,writer))
        {
            // Dispatch retires the standalone context before any journal/drain wait.
            // The exact hidden original is still available even if task ownership ended.
            try { if(!PendingOrConfirmedPrice(own))tab.WithdrawSummaryGroup?.Invoke(); }
            finally { RetireAcceptedCellTab(); }
        }
    }

    private bool CanShowStandaloneMoney(AcceptedCellTab tab,string mode)
    {
        if (!ReferenceEquals(tab,NavigableCellTab)) return false;
        if (mode == tab.Mode) return true;
        if (tab.SupplierDisplay is {} supplier) return mode=="materials" && supplier.Ready;
        if(tab.Delta is {IsCompletedSuccessfully:true} system && system.Result?.SystemTransferWriter is not null)
            return tab.WarmDiscountTarget?.Invoke(mode)==true;
        if (tab.WithdrawSummaryGroup is not null) return mode=="totals" && tab.CompanySummaryTotals?.Current()==true;
        if (mode=="materials" && _submittedDiscountNote is {Tail.Accepted:[{Field:"cost_price"}]} invoice &&
            ReferenceEquals(invoice.Tab,tab) && invoice.Owner()) return true;
        if (tab.Mode=="estimate" || tab.Delta is { IsCompletedSuccessfully:true } material && material.Result?.HasMaterialFacts==true)
            return tab.WarmDiscountTarget?.Invoke(mode)==true;
        if (mode != "estimate" || tab.Delta is not { IsCompletedSuccessfully:true } ready || ready.Result is not { } delta ||
            !SharedSaleLayout || !PreparedGroupMoneyReady || _estimateProjectionPublishing || HasActiveEstimateEdit() ||
            _rowViewIndex is not { } index || !ReferenceEquals(index.Rows,_rows)) return false;
        return delta.Positions.Values.All(pair => index.MountedPosition(pair.Before.Id) is { IsVirtual:false, IsGroup:false } row &&
            row.Source == pair.Before && row.PreviewQtyText == row.QtyText && row.PreviewPriceText == row.DisplayPriceText &&
            row.PreviewPurchaseText == row.PurchaseText) && delta.Sections.All(pair => index.FindSection(pair.Before.SystemId)?.Source == pair.Before);
    }

    // One immutable calculation per admitted FIFO prefix. A new ticket gets another tab object.
    // These are display leases, never editor baselines or evidence for a write/Undo.
    private void KeepAcceptedMoney(AcceptedCellTab tab, EstimateDocument? image, Func<bool> current,
        CostSummaryAmounts.Snapshot? summary = null)
    {
        if (!ReferenceEquals(tab, NavigableCellTab) || !current() || !OrdinaryEstimateMoneyOwner) return;
        if (image is null && (tab.Burst.Accepted.All(a => a.Field == "purchase_price") ||
            ExactCrossNoteMoneyTail(tab.Burst)?.Adapter is SqlPurchasePriceKeyCommand {Field:SqlPositionNumericField.PurchasePrice})) image = tab.Burst.Document;
        if (image is null || tab.Image is not null) return;
        // Either direction may have left the source before its local worker
        // completed. Never replace that observed visit lease with a weaker guard.
        var carried=tab.WarmPairReturn?.Owner ?? tab.MaterialsOriginReturn ?? tab.SummaryOriginReturn;
        if(carried?.Invoke()==false) return;
        tab.Image = image;
        if (tab.Mode=="estimate" && tab.Burst.ArticlePrefix is {} article && tab.Burst.Accepted.Count==article.Count+(article.PriorRoot is null ? 1 : 2))
        {
            var terminal=image;
            var numbers=tab.Burst.Accepted.Where(a=>a.Command.Adapter is SqlPurchasePriceKeyCommand).Select(a=>a.Command).ToArray();
            if(article.Footer) tab.Burst.HeaderPreview=terminal;
            tab.Delta=Task.Run(()=>article.Articles.WithRootLiterals(terminal,numbers,CancellationToken.None,article.Read.MixedFinancial));
        }
        tab.ImageCurrent = carried ?? current;
        var firstImage=FirstWarmPairImage(tab);
        if(tab.Mode=="materials" && tab.Burst.AdoptedPrefix is {} warm)
            warm.Prepared=(tab.Burst.Accepted.Count,image,current);
        if(tab.Mode=="summary" && tab.Burst.Arrival is WarmSummaryRoot cost && summary is not null)
            cost.Prepared=(tab.Burst.Accepted.Count,tab.Burst.Accepted[^1],image,summary);
        tab.SummaryAmounts = summary;
        if(firstImage is not null && carried is null) CaptureWarmPairReturn(tab,firstImage);
        else if(tab.ReverseCost is {} returning && carried is null) ArmReverseCostReturn(tab,returning);
        if (tab.Navigated) ShowAcceptedMoney(tab);
    }

    private static EstimateDocument? FirstWarmPairImage(AcceptedCellTab tab) => tab.Burst.Arrival switch
    {
        WarmInputPrefix material=>material.CanonicalInitialImage,
        WarmSummaryRoot prior=>prior.Image,
        _=>null
    };

    // Arm after the actual FIFO admission and both native cost paints, not
    // after the local aggregate worker. Both directions use one visit lease.
    private void ArmAcceptedPairReturn(AcceptedCellTab tab)
    {
        if(tab.ReverseCost is {} reverse) ArmReverseCostReturn(tab,reverse);
        else if(FirstWarmPairImage(tab) is {} first) CaptureWarmPairReturn(tab,first);
    }

    private static bool CarriedWarmPair(AcceptedCellTab? tab,WarmRootArrival? prefix) =>
        tab is not null && prefix is not null && ReferenceEquals(tab.Burst.Arrival,prefix) &&
        tab.WarmPairReturn?.Owner()==true;

    // An already admitted literal series supplies its exact root after-image,
    // not formulas or a second calculator. Both navigation directions use it.
    private sealed record WarmLiteralRoot(EditableEstimateRow Row,decimal Qty,decimal Price,decimal? WorkPrice)
    {
        internal bool Matches(EstimateDocument image)
        {
            var at=Row.Source.SortKey;
            return at>=0 && at<image.Rows.Count && image.Rows[at] is {} next && next.Id==Row.Id && next.Qty==Qty && next.Price==Price && next.WorkPrice==WorkPrice;
        }
    }

    private Dictionary<long,WarmLiteralRoot>? CaptureWarmLiteralRoots(ScopedCellBurst burst,ScopedCellInput[] writes,
        EstimateRowViewIndex index,ScopedCells kp,ScopedCells? native)
    {
        var roots=new Dictionary<long,WarmLiteralRoot>();
        var fields=new HashSet<(long,string)>();
        foreach(var entry in writes)
        {
            var pair=ExactWarmPlanTail(burst) || ExactForwardPlanPair(burst);
            var plan=entry.Field=="purchase_price" && pair;
            var work=entry.Field=="work_price" && pair;
            if(entry.Id is <=0 or >int.MaxValue || (entry.Field is not ("qty" or "price") && !plan && !work) ||
                !fields.Add((entry.Id,entry.Field)) || entry.PricePreview is null ||
                entry.Command.Adapter is not SqlPurchasePriceKeyCommand {IsOrdinaryInputLiteral:true} ||
                entry.Command.Intent.Changes.SingleOrDefault(c=>c.Target.Entity==SqlWriteEntity.Position &&
                    c.Target.Id==entry.Id && c.Target.Field==entry.Field)?.Desired.Value is not double desired || !double.IsFinite(desired) ||
                index.MountedPosition((int)entry.Id) is not {} row || !HasPublishedIndependentLeaf(entry.Id,burst.Cursor,burst.Nonce) ||
                !CanProjectIndependentLeaf(row.Source,plan?"price":entry.Field,kp) || !SameWarmRootNumbers(kp,native,entry.Id,burst.Cursor.ProtocolEpoch) ||
                (plan || work) && (!_materialsById.TryGetValue(entry.Id,out var cost) || !SameWarmMaterialPlanNative(burst,row.Source,cost)) ||
                work && !ExactKpWorkValue(burst,entry,row.Source,kp,out _)) return null;
            var before=roots.GetValueOrDefault(entry.Id) ?? new(row,row.Source.Qty,row.Source.Price,row.Source.WorkPrice);
            var value=Money.FromDouble(desired);
            roots[entry.Id]=plan?before:work?before with {WorkPrice=value}:entry.Field=="qty"?before with {Qty=value}:before with {Price=value};
        }
        return roots;
    }

    // Only already painted, admitted ordinary roots can carry money back to
    // КП. The original КП token remains on A, all other changes are a loan.
    private void CaptureWarmPairReturn(AcceptedCellTab tab,EstimateDocument firstImage)
    {
        var burst=tab.Burst;
        if(tab.BeginOwnMove is not null || tab.StandaloneCurrent is not null || !tab.Navigated ||
            tab.Mode!=_visibleEstimateMode || tab.Mode is not ("materials" or "summary") ||
            burst.Accepted.Count<2 || !HasMixedRootDraft(burst.Accepted[0]) ||
            WarmPaintPrefix(tab,tab.Mode,_scopedCellReadbacks.Count) is not {} prefix || _scopedCells is not {} kp ||
            _rowViewIndex is not {} index || !ReferenceEquals(index.MountedPosition(prefix.Source.Id),prefix.Source)) return;
        var series=burst.Accepted.ToArray(); var first=series[0]; var second=series[1];
        var sameRootPair=series.Length==2 && first.Id==second.Id;
        // Summary's existing pair contract stays unchanged. Materials has the
        // complete native independent-sale tail proof in ExactWarmPaints.
        if(!sameRootPair && tab.Mode!="materials") return;
        if(first.Id==second.Id && (!ReferenceEquals(first.NumericSuccessor,second) || second.OtherFieldOriginal is not {} other ||
            first.Command.Adapter is not SqlPurchasePriceKeyCommand predecessor ||
            second.Command.Adapter is not SqlPurchasePriceKeyCommand successor || !successor.FollowsLiteralEstimateField(predecessor,other))) return;
        var cost=tab.Mode=="materials"?_scopedMaterialsCells:_scopedSummaryNumbers;
        if(CaptureWarmLiteralRoots(burst,series,index,kp,cost) is not {} expected) return;
        var row=prefix.Source; var at=row.Source.SortKey;
        if(at<0 || at>=firstImage.Rows.Count || firstImage.Rows[at].Id!=first.Id) return;
        var before=firstImage.Rows[at];
        var firstValue=first.Field=="work_price"?before.WorkPrice??0m:first.Field=="qty"?before.Qty:before.Price;
        bool Prepared()=>tab.Image is null || expected.Values.All(root=>root.Matches(tab.Image));
        var session=_scopedSession; var queue=_scopedQueue; var identity=_scopedEstimateIdentity;
        var mat=_materialsData; var built=_materialsBuilt; var matCursor=_scopedMaterialsCursor; var matSeen=_materialsFeedObserved;
        var matOrder=_materialsOrderVersion; var matSort=_materialsSort; var matFilter=ExportFilter();
        var sum=_costSummaryData; var sumBasis=_summaryAggregateBaseline; var amounts=_summaryPublishedAmounts;
        var sumCursor=_scopedSummaryCursor; var sumSeen=_summaryFeedObserved; var suppliers=_scopedSummarySuppliers;
        var sumFilter=_summaryTransportFilterVersion;
        bool Same(SqlWriteFeedCursor? c) => c?.IsSameCompletedCheckpoint(burst.Cursor)==true;
        bool CostSource() => tab.Mode=="materials"
            ? _materialsMode=="kp" && !_materialsBusy && !_materialsLoading && ReferenceEquals(cost,_scopedMaterialsCells) &&
                ReferenceEquals(mat,_materialsData) && ReferenceEquals(built,_materialsBuilt) && matOrder==_materialsOrderVersion && matSort==_materialsSort &&
                matFilter==ExportFilter() && ReferenceEquals(tab.Grid,MaterialsGrid) &&
                ReferenceEquals(matCursor,_scopedMaterialsCursor) && ReferenceEquals(matCursor,_materialsFeedBasis) && Same(matCursor) &&
                ReferenceEquals(matSeen,_materialsFeedObserved) && Same(matSeen) && _materialsRevision==_serverRevision
            : _summaryMode=="kp" && ScopedSummaryUnfiltered && !_summaryLoading && !_summaryBusy &&
                ReferenceEquals(cost,_scopedSummaryNumbers) && ReferenceEquals(sum,_costSummaryData) &&
                ReferenceEquals(sumBasis,_summaryAggregateBaseline) && ReferenceEquals(amounts,_summaryPublishedAmounts) &&
                ReferenceEquals(suppliers,_scopedSummarySuppliers) && sumFilter==_summaryTransportFilterVersion &&
                ReferenceEquals(burst.Cursor,_scopedSummaryOwner) && ReferenceEquals(sumCursor,_scopedSummaryCursor) && Same(sumCursor) &&
                ReferenceEquals(sumSeen,_summaryFeedObserved) && Same(sumSeen) && _summaryRevision==_serverRevision;
        bool Stable() => ReferenceEquals(tab,NavigableCellTab) && Prepared() &&
            session==_scopedSession && ReferenceEquals(queue,_scopedQueue) && ReferenceEquals(kp,_scopedCells) &&
            ReferenceEquals(identity,_scopedEstimateIdentity) && ReferenceEquals(burst.Cursor,_scopedIdentityCursor) &&
            ReferenceEquals(index,_rowViewIndex) && ReferenceEquals(index.Rows,_rows) &&
            expected.Values.All(root=>ReferenceEquals(index.MountedPosition(root.Row.Id),root.Row)) &&
            row.OwnsRootNumberPreview(first.Field,firstValue) && SharedSaleLayout && HasMixedRootDraft(first) && Same(_scopedFeedCursor ?? burst.Cursor) &&
            ReferenceEquals(tab.Rows,tab.Grid.ItemsSource) && CostSource() &&
            series.Length==burst.Accepted.Count && series.Select((entry,i)=>ReferenceEquals(entry,burst.Accepted[i])).All(own=>own) &&
            ExactWarmPaints(tab,prefix,_scopedCellReadbacks.Count,carried:true);
        // The third-page witness only proves one physical root. The series
        // can return to its two actual owners without lending the other page.
        var third=sameRootPair?CaptureWarmThird(tab,prefix.Source.Source,kp):null;
        ArmWarmPairVisits(tab,firstImage,tab.Mode,Stable,third);
    }

    private sealed record WarmThirdCost(string Mode,Func<bool> Owner);

    // In a reverse pair the current accepted tab is КП, but the original cost
    // slot is the real source. The unused warm sibling is the same in either direction.
    private static string WarmCostOrigin(AcceptedCellTab tab)=>tab.ReverseCost?.Mode ?? tab.Mode;
    private static bool WarmPairThirdOwner(AcceptedCellTab tab,string mode)=>
        mode is ("materials" or "summary") && WarmCostOrigin(tab) is ("materials" or "summary") &&
        WarmCostOrigin(tab)!=mode && tab.WarmPairReturn?.Owner()==true;

    private WarmThirdCost? CaptureWarmThird(AcceptedCellTab tab,EstimateRow root,ScopedCells kp)
    {
        var burst=tab.Burst;
        var origin=WarmCostOrigin(tab);
        if(origin is not ("materials" or "summary")) return null;
        var summary=origin=="materials";
        if((summary?SummaryGrid:MaterialsGrid) is not {} grid || grid.ItemsSource is not {} rows ||
            (summary?_scopedSummaryNumbers:_scopedMaterialsCells) is not {} numbers) return null;
        var cursor=summary?_scopedSummaryCursor:_scopedMaterialsCursor;
        var seen=summary?_summaryFeedObserved:_materialsFeedObserved;
        bool Same(SqlWriteFeedCursor? c)=>c?.IsSameCompletedCheckpoint(burst.Cursor)==true;
        bool Owner()=>!HasGridEdit(grid) && GridEditInteraction.EditingCellContent(grid) is null &&
            ReferenceEquals(grid,summary?SummaryGrid:MaterialsGrid) && ReferenceEquals(rows,grid.ItemsSource) &&
            ReferenceEquals(kp,_scopedCells) && ReferenceEquals(numbers,summary?_scopedSummaryNumbers:_scopedMaterialsCells) &&
            SameWarmRootNumbers(kp,numbers,root.Id,burst.Cursor.ProtocolEpoch) &&
            ReferenceEquals(cursor,summary?_scopedSummaryCursor:_scopedMaterialsCursor) &&
            ReferenceEquals(cursor,summary?_summaryFeedBasis:_materialsFeedBasis) && Same(cursor) &&
            ReferenceEquals(seen,summary?_summaryFeedObserved:_materialsFeedObserved) && Same(seen) &&
            (summary?_summaryRevision:_materialsRevision)==_serverRevision;
        if(!Owner()) return null;
        return summary?CaptureWarmThirdSummary(burst,root,kp,numbers,Owner):CaptureWarmThirdMaterials(burst,root,Owner);
    }

    private WarmThirdCost? CaptureWarmThirdSummary(ScopedCellBurst burst,EstimateRow root,ScopedCells kp,ScopedCells numbers,Func<bool> owner)
    {
        if(_costSummaryData is not {} data || _summaryPublishedAmounts is not {} amounts ||
            _summaryAggregateBaseline is not {} baseline || !ReferenceEquals(data,amounts.Data) ||
            !ReferenceEquals(baseline.AmountSnapshot,amounts) || data.DocumentTotals!=burst.Document.Totals ||
            data.SmrContract!=burst.Document.Totals.Smr || !SameSummarySalePeer(root,burst,numbers,kp)) return null;
        var supplies=_scopedSummarySuppliers; var filter=_summaryTransportFilterVersion;
        bool Owner()=>owner() && _summaryMode=="kp" && ScopedSummaryUnfiltered && !_summaryLoading && !_summaryBusy &&
            !_summarySearchDirty && !_summaryReadOnlyShape && _summaryDeferredRows is null && !_summarySupplierReadPending &&
            _summaryMoneyDrafts.Count==0 && filter==_summaryTransportFilterVersion &&
            ReferenceEquals(data,_costSummaryData) && ReferenceEquals(amounts,_summaryPublishedAmounts) &&
            ReferenceEquals(baseline,_summaryAggregateBaseline) && ReferenceEquals(supplies,_scopedSummarySuppliers) &&
            SameSummarySalePeer(root,burst,numbers,kp) && ReferenceEquals(burst.Cursor,_scopedSummaryOwner);
        return Owner()?new("summary",Owner):null;
    }

    private WarmThirdCost? CaptureWarmThirdMaterials(ScopedCellBurst burst,EstimateRow root,Func<bool> owner)
    {
        if(_materialsData is not {Locked:false} data || data.TransportAmount!=burst.Document.Totals.Transport ||
            MaterialsWarmNumericPublication(data) is not {} publication ||
            _materialsById.GetValueOrDefault(root.Id) is not {ParentId:null,NativeProcurementId:null,Fact:null,
                Work:false,IsAreaSummary:false} position || position.SystemId!=root.SystemId ||
            position.Name!=root.Name || position.Unit!=root.Unit || position.Qty!=root.Qty || position.Price!=root.Price ||
            position.Plan!=root.PurchasePrice) return null;
        var built=_materialsBuilt; var order=_materialsOrderVersion; var sort=_materialsSort;
        var filter=CaptureMaterialsFilter();
        if(filter is not {Query.Length:0,NoCost:false,NoPrice:false,SystemId:null}) return null;
        bool Owner()=>owner() && _materialsMode=="kp" &&
            !_materialsLoading && !_materialsBusy && !_materialsSearchDirty && !_materialsFilterDeferred &&
            !_materialsViewProjection.IsPending && !_materialsProjection.IsPending && !_materialsSearchProjection.IsPending &&
            !_materialsAggregatePainted && !_materialsAggregateQueued && _materialsSalePreviews.Count==0 &&
            order==_materialsOrderVersion && sort==_materialsSort && filter==CaptureMaterialsFilter() &&
            ReferenceEquals(data,_materialsData) && ReferenceEquals(publication,MaterialsWarmNumericPublication(data)) && ReferenceEquals(built,_materialsBuilt) &&
            ReferenceEquals(position,_materialsById.GetValueOrDefault(root.Id));
        return Owner()?new("materials",Owner):null;
    }

    private void ArmWarmPairVisits(AcceptedCellTab tab,EstimateDocument firstImage,string costMode,Func<bool> stable,WarmThirdCost? third=null)
    {
        if(ArmAcceptedCostVisits(tab,costMode,stable,third) is not {} Owner) return;
        tab.WarmPairReturn=(firstImage,Owner);
        tab.ImageCurrent=Owner;
    }

    private Func<bool>? ArmAcceptedCostVisits(AcceptedCellTab tab,string costMode,Func<bool> stable,WarmThirdCost? third=null,bool allCostPages=false)
    {
        if (tab.BeginOwnMove is not null || !stable()) return null;
        var visits=new AcceptedCostVisits(()=>(_scopedEstimateVisit,_materialsFeedVisit,_summaryFeedVisit),
            page=>page switch { "estimate"=>EstimateTablePanel.IsVisible,"materials"=>MaterialsPanel.IsVisible,
                "summary"=>SummaryPanel.IsVisible,_=>TotalsPanel.IsVisible },allCostPages?()=>_totalsFeedVisit:null);
        var retired=false; var thirdActive=false;
        bool OwnedVisit()=>stable() && (!thirdActive || third?.Owner()==true);
        bool Owner()=>!retired && visits.Current && OwnedVisit();
        tab.BeginOwnMove=(from,to)=>
        {
            // Unsupported and replaced targets remain navigable, but never
            // borrow this display. The extra witness only covers a warm tab.
            bool PairPage(string page)=>page=="estimate" || page==costMode;
            var thirdMove=third is not null && (PairPage(from) && to==third.Mode || from==third.Mode && PairPage(to));
            if(!retired && (allCostPages || PairPage(from) && PairPage(to) || thirdMove))
            {
                thirdActive=thirdMove;
                if(visits.Begin(from,to,OwnedVisit) is {} finish)
                    return ()=>{finish(); thirdActive=to==third?.Mode;};
            }
            retired=true;
            return static ()=>{};
        };
        return Owner;
    }

    private abstract record WarmCostReturn(string Mode,WarmEstimateNumber Prefix,Func<bool> Source);
    private sealed record WarmMaterialReturn(WarmEstimateNumber Prefix,MaterialsRow Row,MaterialAggregate? First,Func<bool> Source)
        :WarmCostReturn("materials",Prefix,Source);
    private sealed record WarmSummaryReturn(WarmEstimateNumber Prefix,SummaryRow Row,PreparedSummaryProjection First,Func<bool> Source)
        :WarmCostReturn("summary",Prefix,Source);

    private WarmEstimateNumber? CaptureForwardPlanReturn(AcceptedCellTab tab,MaterialsRow row,ScopedCellInput prior)
    {
        var burst=tab.Burst;
        if(tab.Image is {} image && !ReferenceEquals(image,burst.Document) || !ExactPendingMaterialPlan(tab,row,prior) ||
            prior.Id is <=0 or >int.MaxValue || RowViewIndex.MountedPosition((int)prior.Id) is not {} source ||
            _materialsSalePreviews.GetValueOrDefault((row,MaterialDisplayCell.Cost)) is not {} paint ||
            !CurrentMaterialMoneyPair(paint,row,prior,out var before,out var after,displayOnly:true) || after.Plan is not decimal value)return null;
        var kp=_scopedCells;var native=_scopedMaterialsCells;
        bool SamePlan()=>ReferenceEquals(kp,_scopedCells) && ReferenceEquals(native,_scopedMaterialsCells) &&
            SameWarmMaterialPlanNative(burst,source.Source,before);
        bool Basis()=>SamePlan() && ReferenceEquals(burst.Document,_estimate) && ReferenceEquals(burst.Cursor,_scopedCursor) &&
            ReferenceEquals(row.Source,before) && ReferenceEquals(paint,_materialsSalePreviews.GetValueOrDefault((row,MaterialDisplayCell.Cost)));
        bool SamePeer(EstimateRow peer)=>_materialsById.TryGetValue(peer.Id,out var p) && SameWarmMaterialPlanNative(burst,peer,p);
        return new(prior,source,value,burst.Document,source.Source with {PurchasePrice=value},SamePlan,Basis,
            ()=>Basis() && PendingOrConfirmedPrice(prior),SamePeer);
    }

    // Capture the original cost slot before replacing the one-command display
    // ticket with the accepted opposing КП command. No writer state is carried.
    private WarmCostReturn? CaptureReverseCost(AcceptedCellTab prior,WarmEstimateNumber prefix)
    {
        var burst=prior.Burst;
        var plan=prior.Mode=="materials" && ExactForwardPlanPair(burst);
        if(prior.Mode is not ("materials" or "summary") || _visibleEstimateMode!="estimate" || !ReferenceEquals(prior.InputPrefix,prefix) ||
            !ReferenceEquals(prior.Image,prefix.Image) || burst.Accepted is not [var first,var second] || !ReferenceEquals(first,prefix.Input) ||
            !plan && (first.Field is not ("qty" or "price") || second.Field is not ("qty" or "price")) ||
            first.Command.Adapter is not SqlPurchasePriceKeyCommand predecessor || second.Command.Adapter is not SqlPurchasePriceKeyCommand successor ||
            (prior.Mode=="materials"?_scopedMaterialsCells:_scopedSummaryNumbers) is not {} native || _scopedCells is not {} kp ||
            _rowViewIndex is not {} index || second.Id is <=0 or >int.MaxValue || index.MountedPosition((int)second.Id) is not {} target) return null;
        var sameRoot=first.Id==second.Id;
        if(sameRoot ? !ReferenceEquals(first.NumericSuccessor,second) || first.Field==second.Field ||
                second.OtherFieldOriginal is not {} other || !successor.FollowsLiteralEstimateField(predecessor,other) :
            prior.Mode!="materials" || !plan && (first.Field!="price" || !predecessor.IsDirectMaterialsSalePrice) ||
            first.NumericSuccessor is not null || second.OtherFieldOriginal is not null ||
            first.Command.DomainScope.ConflictsWith(second.Command.DomainScope) || !prefix.SamePeer(target.Source) ||
            (second.Field=="work_price" && plan ? !ExactKpWorkValue(burst,second,target.Source,kp,out _) :
                successor.ProjectLiteralEstimateNumber() is not {} literal || literal.PositionId!=second.Id) ||
            !SameWarmRootNumbers(kp,native,second.Id,burst.Cursor.ProtocolEpoch)) return null;
        var identity=_scopedEstimateIdentity; var session=_scopedSession; var queue=_scopedQueue;
        bool Same(SqlWriteFeedCursor? c)=>c?.IsSameCompletedCheckpoint(burst.Cursor)==true;
        bool Owner()=>!_serverConflict && _scopedUnresolved is null && _saveError is null &&
            session==_scopedSession && ReferenceEquals(queue,_scopedQueue) && ReferenceEquals(identity,_scopedEstimateIdentity) &&
            ReferenceEquals(burst.Cursor,_scopedIdentityCursor) && ReferenceEquals(kp,_scopedCells) &&
            ReferenceEquals(native,prior.Mode=="materials"?_scopedMaterialsCells:_scopedSummaryNumbers) &&
            SameWarmRootNumbers(kp,native,first.Id,burst.Cursor.ProtocolEpoch) && (!plan || prefix.SameRootNative()) &&
            Same(_scopedFeedCursor ?? burst.Cursor) && ReferenceEquals(prior.Rows,prior.Grid.ItemsSource) &&
            PendingOrConfirmedPrice(first) && (first.ConfirmedReceipt is null || OwnCellReceipt(burst,first));
        return prior.Mode=="materials"?CaptureReverseMaterials(prior,prefix,first,Same,Owner):
            CaptureReverseSummary(prior,prefix,first,Same,Owner,kp,native);
    }

    private WarmMaterialReturn? CaptureReverseMaterials(AcceptedCellTab prior,WarmEstimateNumber prefix,
        ScopedCellInput first,Func<SqlWriteFeedCursor?,bool> same,Func<bool> owner)
    {
        var plan=first.Field=="purchase_price";
        var aggregate=prior.MaterialsPrepared;
        var scalar=plan?(MaterialDisplayCell?)MaterialDisplayCell.Cost:first.Field=="price"?MaterialDisplayCell.Sale:null;
        if(!plan && aggregate is null ||
            prior.Row is not MaterialsRow row || row.PositionId!=first.Id || row.IsGroup || row.HasChildren || row.IsSub ||
            _materialsSalePreviews.Count!=1 || _materialsData is not {} data ||
            MaterialsWarmNumericPublication(data) is not {} publication ||
            _materialsSalePreviews.GetValueOrDefault((row,scalar)) is not {} paint ||
            paint.SettledAfter!=long.MaxValue || paint.Uncertain || paint.SupersededFinancial || !paint.Financial ||
            paint.Batch is not {} batch || !ReferenceEquals(batch.NativeWriter,first.Command) ||
            !ReferenceEquals(batch.Inputs,first.Command.Intent.Changes) ||
            batch.Before.Count!=1 || batch.After.Count!=1 || !ReferenceEquals(batch.Before.GetValueOrDefault(first.Id),row.Source) ||
            batch.After.GetValueOrDefault(first.Id) is not {} after || after.Qty!=prefix.After.Qty || after.Price!=prefix.After.Price ||
            plan && (after.Plan!=prefix.After.PurchasePrice || !SqlServerCostSummary.MatchesRootPriceSnapshot(first.Command,row.Source!,after))) return null;
        CostTabIdentityPreview? qty=null;
        if(first.Field=="qty")
        {
            if(!QuantityPreviews.TryGetValue(row,out var slot) || _costTabPreviews.GetValueOrDefault(slot) is not {} token ||
                !ReferenceEquals(token.Row,row) || token.Edit.Text!=row.PreviewQtyText || token.Settled ||
                !slot.OwnsPaint(token.Edit,false)) return null;
            qty=token;
        }
        else if(plan ? !row.OwnsLiteralPriceToken(MaterialDisplayCell.Cost,paint.Token,false) : !row.OwnsLiteralSaleToken(paint.Token,false)) return null;
        var cursor=_scopedMaterialsCursor; var seen=_materialsFeedObserved; var built=_materialsBuilt;
        var order=_materialsOrderVersion; var sort=_materialsSort; var filter=ExportFilter();
        bool Source()
        {
            var settled=first.ConfirmedReceipt is not null;
            return owner() && _materialsMode=="kp" && !_materialsBusy && !_materialsLoading && ReferenceEquals(data,_materialsData) &&
                ReferenceEquals(publication,MaterialsWarmNumericPublication(data)) && ReferenceEquals(data,paint.Snapshot) && ReferenceEquals(built,_materialsBuilt) &&
                order==_materialsOrderVersion && sort==_materialsSort && filter==ExportFilter() && ReferenceEquals(cursor,_scopedMaterialsCursor) &&
                ReferenceEquals(cursor,_materialsFeedBasis) && same(cursor) && ReferenceEquals(seen,_materialsFeedObserved) && same(seen) &&
                _materialsRevision==_serverRevision && ReferenceEquals(prior.Grid,MaterialsGrid) &&
                _materialsSalePreviews.Count==1 && ReferenceEquals(paint,_materialsSalePreviews.GetValueOrDefault((row,batch.Scalar))) &&
                !paint.Uncertain && WarmRootArrival.HoldsSettlement(paint.SettledAfter!=long.MaxValue,settled,carried:true) &&
                (qty is null ? row.OwnsLiteralPriceToken(scalar!.Value,paint.Token,settled) || settled && row.OwnsLiteralPriceToken(scalar.Value,paint.Token,false) :
                    ReferenceEquals(qty,_costTabPreviews.GetValueOrDefault(qty.Display)) && ReferenceEquals(qty.Edit,qty.Display.Current) &&
                    WarmRootArrival.HoldsSettlement(qty.Settled,settled,carried:true) && row.PreviewQtyText==qty.Edit.Text);
        }
        return Source()?new(prefix,row,aggregate,Source):null;
    }

    private WarmSummaryReturn? CaptureReverseSummary(AcceptedCellTab prior,WarmEstimateNumber prefix,
        ScopedCellInput first,Func<SqlWriteFeedCursor?,bool> same,Func<bool> owner,ScopedCells kp,ScopedCells native)
    {
        if(prior.SummaryPrepared is not {} aggregate || !ReferenceEquals(prior.SummaryAmounts,aggregate.Result.AmountSnapshot) ||
            prior.Row is not SummaryRow {IsPositionRow:true,HasKids:false,IsFact:false,IsWork:false,IsTransport:false,
                MemberIds:[var id]} row || id!=first.Id || !SummarySaleLineMatches(row,prefix.Source.Source) ||
            _summaryMoneyDrafts.Count!=1 || _summaryMoneyDrafts.GetValueOrDefault(first.Command.Intent.OperationId) is not {Complete:true} draft ||
            !ReferenceEquals(draft.RootWriter,first.Command) || !ReferenceEquals(draft.Inputs,first.Command.Intent.Changes) ||
            draft.Rows.GetValueOrDefault(id) is not {ProcurementIdentityKnown:true,NativeProcurementId:null,FactPrice:null,
                Fact:false,Kids:false,Work:false} post || post.Qty!=prefix.After.Qty || post.UPrice!=prefix.After.Price ||
            post.MSell!=prefix.After.Amount || _summaryAggregateBaseline is not {} baseline ||
            _summaryPublishedAmounts is not {} amounts || !ReferenceEquals(amounts,baseline.AmountSnapshot) ||
            !SameSummarySalePeer(prefix.Source.Source,prior.Burst,native,kp)) return null;
        var money=row.OwnMoney;
        if(ReferenceEquals(money,row) || money.MSellText!=SummaryExpectedSaleText(_costSummaryData,post.Id,post,first.Command)) return null;
        CostTabIdentityPreview? qty=null;
        PendingCellDisplay.Edit? sale=null;
        if(first.Field=="qty")
        {
            if(!QuantityPreviews.TryGetValue(row,out var slot) || _costTabPreviews.GetValueOrDefault(slot) is not {} token ||
                !ReferenceEquals(token.Row,row) || token.Settled || !slot.OwnsPaint(token.Edit,false) ||
                !SummaryQuantityMoney.TryGetValue(token.Edit,out var prepared) || !ReferenceEquals(money,prepared.Value)) return null;
            qty=token;
        }
        else if(!ReferenceEquals(draft.PriceOwner,row) || row.DisplayedPrice(true) is not {} edit || !row.OwnsSalePaint(edit,false)) return null;
        else sale=edit;
        var suppliers=_scopedSummarySuppliers; var cursor=_scopedSummaryCursor; var seen=_summaryFeedObserved;
        var data=_costSummaryData; var version=_summaryDraftGeneration; var filter=_summaryTransportFilterVersion;
        bool Source()
        {
            var settled=first.ConfirmedReceipt is not null;
            return owner() && _summaryMode=="kp" && ScopedSummaryUnfiltered && !_summaryLoading && !_summaryBusy &&
                !_summaryReadOnlyShape && _summaryDeferredRows is null && version==_summaryDraftGeneration &&
                filter==_summaryTransportFilterVersion && SameSummaryProjectionOptions(CaptureSummaryProjectionOptions(),aggregate.Options) &&
                ReferenceEquals(prior.Grid,SummaryGrid) && ReferenceEquals(baseline,_summaryAggregateBaseline) &&
                ReferenceEquals(amounts,_summaryPublishedAmounts) && ReferenceEquals(data,_costSummaryData) &&
                ReferenceEquals(data,amounts.Data) && ReferenceEquals(suppliers,_scopedSummarySuppliers) &&
                ReferenceEquals(prior.Burst.Cursor,_scopedSummaryOwner) && ReferenceEquals(cursor,_scopedSummaryCursor) && same(cursor) &&
                ReferenceEquals(seen,_summaryFeedObserved) && same(seen) && _summaryRevision==_serverRevision &&
                _summaryMoneyDrafts.Count==1 && ReferenceEquals(draft,_summaryMoneyDrafts.GetValueOrDefault(first.Command.Intent.OperationId)) &&
                ReferenceEquals(post,draft.Rows.GetValueOrDefault(first.Id)) && ReferenceEquals(money,row.OwnMoney) &&
                (qty is null ? sale is not null && (row.OwnsSalePaint(sale,settled) || settled && row.OwnsSalePaint(sale,false)) :
                    ReferenceEquals(qty,_costTabPreviews.GetValueOrDefault(qty.Display)) && ReferenceEquals(qty.Display.Current,qty.Edit) &&
                    WarmRootArrival.HoldsSettlement(qty.Settled,settled,carried:true) &&
                    (qty.Display.OwnsPaint(qty.Edit,settled) || settled && qty.Display.OwnsPaint(qty.Edit,false)) &&
                    row.PreviewQtyText==qty.Edit.Text);
        }
        return Source()?new(prefix,row,aggregate,Source):null;
    }

    // Arm the same display-only visit lease as soon as both real scalar
    // tokens are installed. The combined local calculation may still be
    // queued; until it arrives we leave the retained first cost frame intact.
    private void ArmReverseCostReturn(AcceptedCellTab tab,WarmCostReturn returning)
    {
        var burst=tab.Burst; var prefix=returning.Prefix;
        if(tab.Mode!="estimate" || _visibleEstimateMode!="estimate" || tab.BeginOwnMove is not null ||
            burst.Accepted is not [var first,var second] || !ReferenceEquals(first,prefix.Input) ||
            first.Id==second.Id && (!ReferenceEquals(first.NumericSuccessor,second) || first.Field==second.Field) ||
            first.PricePreview is null || second.PricePreview is null ||
            second.Command.Adapter is not SqlPurchasePriceKeyCommand number ||
            !ReferenceEquals(_bulkMoneyBasis,prefix.Image) || _rowViewIndex is not {} index || _scopedCells is not {} kp ||
            (second.Field=="work_price" && ExactForwardPlanPair(burst) ? second.Id is <=0 or >int.MaxValue ||
                index.MountedPosition((int)second.Id) is not {} workRoot || !ExactKpWorkValue(burst,second,workRoot.Source,kp,out _) :
                number.ProjectLiteralEstimateNumber() is not {} native || native.PositionId!=second.Id || SqlPositionNumericPolicy.Column(native.Field)!=second.Field) ||
            !ReferenceEquals(index.MountedPosition(prefix.Source.Id),prefix.Source) ||
            CaptureWarmLiteralRoots(burst,[first,second],index,kp,returning.Mode=="materials"?_scopedMaterialsCells:_scopedSummaryNumbers) is not {} expected) return;
        var generation=_cellMoneyGeneration;
        // Verify the exact current KPI projection for each affected root. The
        // image may be absent until the background worker has finished.
        bool Prepared()=>tab.Image is null || expected.Values.All(root=>root.Matches(tab.Image) &&
            root.Row.DisplayAmount==tab.Image.Rows[root.Row.Source.SortKey].DisplayAmount);
        bool RootPainted(ScopedCellInput input)=>expected.TryGetValue(input.Id,out var root) &&
            ReferenceEquals(index.MountedPosition(root.Row.Id),root.Row) &&
            (input.Field=="purchase_price" ? root.Row.OwnsRootNumberPreview(input.Field,prefix.Value) :
                input.Field=="work_price" ? root.Row.OwnsRootNumberPreview(input.Field,root.WorkPrice??0m) :
                root.Row.OwnsRootNumberPreview(input.Field,input.Field=="qty"?root.Qty:root.Price));
        bool Stable()=>ReferenceEquals(tab,NavigableCellTab) && generation==_cellMoneyGeneration && !_cellMoneyUnknown &&
            burst.Accepted is [var a,var b] && ReferenceEquals(a,first) && ReferenceEquals(b,second) &&
            PendingOrConfirmedPrice(first) && PendingOrConfirmedPrice(second) &&
            (second.ConfirmedReceipt is null || OwnCellReceipt(burst,second)) &&
            returning.Source() && SharedSaleLayout &&
            _cellMoneyPreviewActive && ReferenceEquals(_bulkMoneyBasis,prefix.Image) &&
            _cellMoneyEdits is [var edit] && edit.PositionId==second.Id && edit.Field==second.Field && edit.Input==second.Recovery.Input &&
            ReferenceEquals(index,_rowViewIndex) && ReferenceEquals(index.Rows,_rows) && RootPainted(first) && RootPainted(second) &&
            Prepared() && ReferenceEquals(tab.Rows,tab.Grid.ItemsSource);
        ArmWarmPairVisits(tab,prefix.Image,returning.Mode,Stable,first.Id==second.Id?CaptureWarmThird(tab,prefix.Source.Source,kp):null);
    }

    // The existing cell-money worker has already painted the accepted A/root
    // pair. Offer another disjoint literal only from that exact warm frame.
    private async Task OfferRetainedMixedRootAsync(AcceptedCellTab tab)
    {
        if (tab.Mode!="estimate" || tab.Burst.ArticlePrefix is not {Footer:false,PriorRoot:null} header ||
            !SqlTotalsArticlePolicy.FitsMixedRootSeries(2,header.Count) || tab.Burst.Accepted.Count!=header.Count+1 ||
            tab.Delta is not {} pending) return;
        try
        {
            if (await pending is {} delta)
                OfferMixedRootContinuation(tab,delta,()=>ReferenceEquals(tab,NavigableCellTab) && tab.ImageCurrent?.Invoke()==true);
        }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
    }

    private bool MixedEstimateFooter(EstimateDocument image,bool fixedSmr) =>
        PnrEdit.Text==(image.Totals.Pnr==0m ? "0" : N2(image.Totals.Pnr)) &&
        TransportEdit.Text==(image.Totals.Transport==0m ? "0" : N2(image.Totals.Transport)) &&
        (image.SmrMode switch
        {
            "percent"=>SmrEdit.Text==GmcSmeta.Core.NumberText.QtyText(image.SmrPercent),
            "pos" or "systems"=>SmrEdit.Text==N2(image.Totals.Smr),
            _=>!fixedSmr || SmrEdit.Text==N2(image.Statistics.Smr)
        }) && TotalText.Text==N2(image.Totals.Total);

    private void OfferMixedRootContinuation(AcceptedCellTab tab,AcceptedMoneyImage delta,Func<bool> owner)
    {
        var burst=tab.Burst;
        if (!owner() || _visibleEstimateMode!="estimate" || !EstimateTablePanel.IsVisible || !OrdinaryEstimateMoneyOwner ||
            !SharedSaleLayout || _estimateProjectionPublishing || burst.FooterMixed is not null ||
            !burst.Running || burst.Accepted.Count is <2 or >=SqlTotalsArticlePolicy.MaxMixedSeries ||
            burst.Accepted[0].Completion.IsCompleted || !burst.Accepted.All(PendingOrConfirmedPrice) || !delta.HasArticles || delta.Positions.Count!=1 ||
            burst.MixedArticleRead is not {Original:{} native,MixedFinancial:{HasExactClientBasis:true} financial} read ||
            !ReferenceEquals(read.Cursor,financial.Cursor) || !OwnsMixedArticlePublication(burst,read) ||
            _scopedCells is not {} kp || !ReferenceEquals(burst.ParentTotalsCells,kp) ||
            _scopedEstimateIdentity is not {EstimateCells:true} tree || !ReferenceEquals(_scopedIdentityCursor,burst.Cursor) ||
            tree.Owner!=_scopedStructureIdentity || tree.Owner.ObjectId!=_objectId || tree.Owner.ContractId!=_contractId || tree.Nonce!=burst.Nonce ||
            _rowViewIndex is not {} index || !ReferenceEquals(index.Rows,_rows)) return;
        var roots=burst.Accepted.Where(a=>a.Command.Adapter is SqlPurchasePriceKeyCommand).ToArray();
        var articles=burst.Accepted.Where(a=>a.Command.Adapter is SqlTotalsArticleCommand).ToArray();
        if (roots is not [var root] || !SqlTotalsArticlePolicy.FitsMixedRootSeries(2,articles.Length) ||
            roots.Length+articles.Length!=burst.Accepted.Count || articles.Select(a=>a.Field).Distinct().Count()!=articles.Length ||
            !articles.All(a=>a.Command.Adapter is SqlTotalsArticleCommand command &&
                SqlTotalsArticlePolicy.TryFindMixedRootArticle(a.Field,out var kind) && kind!=SqlTotalsArticle.SmrPercent &&
                command.CanPrecedeArticle(kind,native,_scopedSession,mixedRoot:true)) ||
            !HasMixedRootDraft(root) || !delta.Positions.TryGetValue(root.Id,out var pair) ||
            index.MountedPosition((int)root.Id) is not {} row || row.Source!=pair.Before ||
            !RootPaint(root,row,pair.After) || !financial.MatchesMixedRoot(row.Source)) return;
        // Reuse the exact earlier header basis whenever it contains all
        // accepted headers. A return from Totals may add a new independent
        // header; fold that header set with the same native reducer, while the
        // original A root draft remains intact.
        var headerIndex=burst.Accepted.IndexOf(articles[0]);
        var oldHeader=burst.ArticlePrefix?.Articles;
        if (!ReferenceEquals(_bulkMoneyBasis,oldHeader?.Document)) return;
        var inputs=articles.SelectMany(a=>a.Command.Intent.Changes).ToArray();
        if (oldHeader is not null && !oldHeader.Changes.SequenceEqual(inputs.Take(oldHeader.Changes.Length))) return;
        var header=oldHeader?.Changes.Length==inputs.Length ? oldHeader : AcceptedMoneyImage.FromArticles(burst.Document,native,inputs);
        if (header is null || header.Positions.Count!=0 || !ReferenceEquals(header.Basis,burst.Document)) return;
        var generation=_cellMoneyGeneration; var expectedBasis=_bulkMoneyBasis;
        bool Basis()=> ReferenceEquals(read,_totalsPublishedRead) && ReferenceEquals(kp,_scopedCells) &&
            ReferenceEquals(tree,_scopedEstimateIdentity) && tree.Owner==_scopedStructureIdentity &&
            ReferenceEquals(burst.Cursor,_scopedIdentityCursor) && ReferenceEquals(burst.Document,_estimate) &&
            ReferenceEquals(index,_rowViewIndex) && ReferenceEquals(index.Rows,_rows) &&
            generation==_cellMoneyGeneration && ReferenceEquals(expectedBasis,_bulkMoneyBasis) && HasMixedRootDraft(root) &&
            row.Source==pair.Before && RootPaint(root,row,pair.After) && OwnsMixedArticlePublication(burst,read);
        bool Owns()=> owner() && Basis() && MixedEstimateFooter(delta.Document,articles.Any(a=>a.Field=="smr_amount")) &&
            delta.Sections.All(p=>index.FindSection(p.Before.SystemId) is {} section &&
                section.Source==p.Before && section.OwnsSectionAmountPreview(p.After.Amount));
        if (Owns()) tab.InputPrefix=new WarmEstimateArticle(articles[0],header,read,Basis,Owns,financial.MatchesMixedRoot,
            Count:articles.Length,HeaderIndex:headerIndex,PriorRoot:root);
    }

    private void OfferMixedTotalsContinuation(AcceptedCellTab tab,AcceptedMoneyImage delta,SqlServerCostTotals.OwnedTotals read,
        CostTotalsData paint,Func<bool> stillOwned,Func<bool> owner)
    {
        var burst=tab.Burst;
        if (!owner() || !stillOwned() || burst.FooterMixed is not null || !burst.Running ||
            burst.Accepted.Count is <2 or >=SqlTotalsArticlePolicy.MaxMixedSeries || burst.Accepted[0].Completion.IsCompleted ||
            !burst.Accepted.All(PendingOrConfirmedPrice) || !delta.HasArticles ||
            !ReferenceEquals(burst.MixedArticleRead,read) || !OwnsMixedArticlePublication(burst,read) ||
            _scopedCells is not {} kp || !ReferenceEquals(burst.ParentTotalsCells,kp) ||
            _scopedEstimateIdentity is not {EstimateCells:true} tree || !ReferenceEquals(_scopedIdentityCursor,burst.Cursor) ||
            tree.Owner!=_scopedStructureIdentity || tree.Owner.ObjectId!=_objectId ||
            tree.Owner.ContractId!=_contractId || tree.Nonce!=burst.Nonce || TotalsGrid is not {} grid ||
            _totalsShownData is not {} confirmed || !confirmed.SameTotals(read.Totals) ||
            _rowViewIndex is not {} index || !ReferenceEquals(index.Rows,_rows)) return;
        var roots=burst.Accepted.Where(a=>a.Command.Adapter is SqlPurchasePriceKeyCommand).ToArray();
        if (roots.Length!=delta.Positions.Count || delta.MixedArticleCount!=burst.Accepted.Count-roots.Length ||
            !delta.OwnsMixedHeaderPrefix(burst.Accepted.Where(a=>a.Command.Adapter is SqlTotalsArticleCommand).Select(a=>a.Command)) ||
            !SqlTotalsArticlePolicy.FitsMixedRootSeries(roots.Length,delta.MixedArticleCount+1)) return;
        var sources=new (ScopedCellInput Input,EditableEstimateRow Source)[roots.Length];
        for(var i=0;i<roots.Length;i++)
        {
            var root=roots[i];
            if (index.MountedPosition((int)root.Id) is not {} row || !delta.Positions.TryGetValue(root.Id,out var pair) ||
                row.Source!=pair.Before || !RootPaint(root,row,pair.After)) return;
            sources[i]=(root,row);
        }
        var visit=_totalsFeedVisit; var items=grid.ItemsSource;
        bool Basis()=> ReferenceEquals(read,_totalsPublishedRead) && ReferenceEquals(read.Original,_scopedTotalsGridOriginal) &&
            ReferenceEquals(read.Cursor,_totalsPublishedCursor) && ReferenceEquals(burst.Cursor,_totalsFeedOwner) &&
            ReferenceEquals(read.Totals,_costTotalsData) && ReferenceEquals(confirmed,_totalsShownData) &&
            ReferenceEquals(tree,_scopedEstimateIdentity) && tree.Owner==_scopedStructureIdentity &&
            ReferenceEquals(kp,_scopedCells) && ReferenceEquals(burst.Cursor,_scopedIdentityCursor) &&
            ReferenceEquals(burst.Document,_estimate) && _totalsRevision==_serverRevision &&
            _totalsFeedObserved?.Version==burst.Cursor.Version && _totalsFeedObserved.IsCompletedContinuationOf(burst.Cursor) &&
            (_scopedFeedCursor ?? burst.Cursor).Version==burst.Cursor.Version &&
            (_scopedFeedCursor ?? burst.Cursor).IsCompletedContinuationOf(burst.Cursor) && stillOwned() &&
            ReferenceEquals(index,_rowViewIndex) && ReferenceEquals(index.Rows,_rows) &&
            sources.All(r=>delta.Positions.TryGetValue(r.Input.Id,out var pair) && r.Source.Source==pair.Before && RootPaint(r.Input,r.Source,pair.After)) &&
            delta.Sections.All(p=>index.FindSection(p.Before.SystemId) is {} section &&
                section.Source==p.Before && section.OwnsSectionAmountPreview(p.After.Amount)) &&
            ReferenceEquals(grid,TotalsGrid) && ReferenceEquals(items,grid.ItemsSource);
        if (!Basis()) return;
        tab.InputPrefix=new WarmTotalsRoot(sources,delta,read,paint,kp,Basis,()=>owner() && Basis() && visit==_totalsFeedVisit);
        SyncTotalsEditAvailability();
    }

    private async void ShowAcceptedMoney(AcceptedCellTab tab)
    {
        try { await ShowAcceptedMoneyAsync(tab); }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
    }

    private static bool RootPaint(ScopedCellInput input,EditableEstimateRow row,EstimateRow next) =>
        input.Id==row.Id && row.PreviewPurchaseText==row.PurchaseText && row.DisplayAmount==next.DisplayAmount &&
        row.OwnsRootNumberPreview(input.Field,input.Field=="qty" ? next.Qty : next.Price) &&
        row.PreviewQtyText==EstimateVisualPolicy.Quantity(next.Qty) &&
        (input.Field=="qty" ? row.PreviewPriceText==row.DisplayPriceText :
            input.Field=="price" && row.PreviewPriceText==(next.Price==0m ? "—" : EstimateVisualPolicy.Money(next.Price)));

    // A read-only Totals loan may display the whole disjoint ordinary root
    // prefix, including positive ACKs. It never grants the two-root article
    // editor's separate admission (RootSources / WithVerifiedMixedRoot).
    private bool OwnsAcceptedOrdinaryTotalsRoots(AcceptedCellTab tab,AcceptedMoneyImage delta)
    {
        var burst=tab.Burst;
        if(tab.Mode!="estimate" || tab.StandaloneCurrent is not null || !ReferenceEquals(tab,NavigableCellTab) ||
            _doc.CompanyId is not null || !OrdinaryEstimateMoneyOwner || !burst.CanProjectEstimateMoney ||
            burst is not {CostTabOwner:null,Arrival:null,PurchasePair:null,GroupLane:null,CompanyRows:null,StageSnapshot:null} ||
            !ReferenceEquals(delta.Basis,burst.Document) || !ReferenceEquals(delta.Document,tab.Image) ||
            burst.Accepted.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands || delta.Positions.Count!=burst.Accepted.Count ||
            delta.Changes.Length!=burst.Accepted.Count || _scopedCells is not {} cells || _scopedEstimateIdentity is not {} identity ||
            identity.Owner!=_scopedStructureIdentity || identity.Nonce!=burst.Nonce ||
            CurrentAcceptedRootProof(burst,identity,confirmed:false) is null)return false;
        var changes=delta.Changes.ToDictionary(c=>c.Target);
        foreach(var input in burst.Accepted)
        {
            if(input.Field is not ("qty" or "price") || input.Id is <=0 or >int.MaxValue || input.PricePreview is null ||
                input.Command.Adapter is not SqlPurchasePriceKeyCommand number || number.ProjectLiteralEstimateNumber() is not {} native ||
                native.PositionId!=input.Id || SqlPositionNumericPolicy.Column(native.Field)!=input.Field ||
                input.Command.Intent.Changes is not [_,var scalar] ||
                !changes.TryGetValue(scalar.Target,out var applied) || applied!=scalar ||
                !delta.Positions.TryGetValue(input.Id,out var pair) || RowViewIndex.MountedPosition((int)input.Id) is not {} row ||
                !ReferenceEquals(row.Source,pair.Before) || !HasPublishedIndependentLeaf(row.Id,burst.Cursor,burst.Nonce) ||
                !CanProjectIndependentLeaf(row.Source,input.Field,cells) || !RootPaint(input,row,pair.After))return false;
        }
        return true;
    }

    // A cold accepted-money table is only a display loan. Its originating FIFO
    // is not the destination's read owner: capture both before any worker await.
    private static bool ReuseAcceptedColdRead((SqlFeedSnapshot.OwnedProjectionCheckpoint Checkpoint,long Visit)? saved,
        SqlWriteFeedCursor floor,IReadOnlySet<string>? kinds,long visit) =>
        saved is { } own && own.Visit==visit && own.Checkpoint.MatchesDisplayFloor(floor,kinds);

    internal sealed class AcceptedColdTarget(string mode, DataGrid grid, Func<bool> basis, Func<bool> options)
    {
        private object? _source;
        private bool _retired, _basisLost, _bound;
        private bool SameBasis()
        {
            if (!_basisLost && (!basis() || grid.ItemsSource is not null &&
                !ReferenceEquals(grid.ItemsSource, _source))) _basisLost = true;
            return !_basisLost;
        }
        internal string Mode => mode;
        internal DataGrid Grid => grid;
        internal bool Current
        {
            get
            {
                // Once any target witness is lost a return to the same options
                // (or a synchronous ItemsSource notification) cannot revive this loan.
                if (!_retired && (!SameBasis() || !options() || _bound && !ReferenceEquals(grid.ItemsSource, _source))) _retired = true;
                if (_source is not null && ReferenceEquals(grid.ItemsSource, _source)) _bound = true;
                return !_retired;
            }
        }
        internal bool Empty => Current && grid.ItemsSource is null;
        internal bool Painted => Current && _source is not null && ReferenceEquals(grid.ItemsSource, _source);
        internal bool CanRestoreTiles => SameBasis() && grid.ItemsSource is null;
        internal bool CanReproject => SameBasis() && (!_bound || ReferenceEquals(grid.ItemsSource, _source));
        internal bool SameReadBasis => SameBasis();
        internal bool OwnsMountedSource => _source is not null && ReferenceEquals(grid.ItemsSource, _source);
        internal void Mount(object source) => _source = source;
    }

    private sealed record AcceptedColdView(string Mode, DataGrid Grid, string Nonce, SqlWriteFeedCursor Cursor,
        GridViewportOffsets.KeyedView View);
    private AcceptedColdView? _acceptedColdView;

    private static string? CostViewportKey(object item) => item switch
    {
        MaterialsRow => SupplierSelection.Key(item),
        SummaryRow summary => SummarySelectionKey(summary),
        TotalsRow totals => totals.Key,
        _ => null
    };

    private void KeepAcceptedColdView(AcceptedColdTarget target, ScopedCellBurst burst)
    {
        if (_detached || _visibleEstimateMode != target.Mode || !target.Grid.IsVisible || !target.OwnsMountedSource ||
            HasGridEdit(target.Grid) || burst.Nonce != _scopedReadNonce || burst.Connection != _sqlConnectionString || burst.Document.ContractId != _contractId ||
            _scopedCursor?.IsCompletedContinuationOf(burst.Cursor) != true) return;
        _acceptedColdView = new(target.Mode, target.Grid, burst.Nonce, burst.Cursor,
            GridViewportOffsets.KeyedView.Capture(target.Grid, CostViewportKey));
    }

    private void SupersedeAcceptedColdView(string mode, DataGrid grid)
    {
        if (_acceptedColdView is { } saved && saved.Mode == mode && ReferenceEquals(saved.Grid, grid)) _acceptedColdView = null;
    }

    private GridViewportOffsets.KeyedView? TakeAcceptedColdView(string mode, DataGrid grid)
    {
        if (_acceptedColdView is not { } saved || saved.Mode != mode || !ReferenceEquals(saved.Grid, grid)) return null;
        _acceptedColdView = null;
        return !_detached && grid.IsVisible && _visibleEstimateMode == mode && saved.Nonce == _scopedReadNonce &&
            _scopedCursor?.IsCompletedContinuationOf(saved.Cursor) == true ? saved.View : null;
    }

    private bool RetireChangedAcceptedColdTarget(string mode, bool changedOnly = true)
    {
        if (_acceptedCellTab is not { ColdDisplay: {} target } tab || target.Mode != mode || changedOnly && target.Current)
            return false;
        tab.RetireSharedPrice();
        return true;
    }

    // A changed view may retire its exact borrowed presentation without
    // retiring the accepted FIFO or its independently checked baseline.
    // Reproject only after the actual WPF filter/group command has completed.
    private bool ReprojectAcceptedColdTarget(string mode, bool changedOnly = true)
    {
        if (_acceptedCellTab is not { ColdDisplay: {} target } tab || target.Mode != mode) return false;
        var retry = target.CanReproject;
        if (!RetireChangedAcceptedColdTarget(mode, changedOnly)) return false;
        if (retry)
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.DataBind, new Action(() =>
            {
                if (ReferenceEquals(tab,NavigableCellTab) && _visibleEstimateMode==mode && target.SameReadBasis &&
                    ColdAcceptedAvailable(mode) && tab.ColdDisplay is null && tab.Display is null)
                    ShowAcceptedMoney(tab);
            }));
        return true;
    }

    private bool CanChangeAcceptedColdView(string mode) => NavigableCellTab is { ColdDisplay: {} target } &&
        target.Mode==mode && target.CanReproject && _visibleEstimateMode==mode && !HasGridEdit(target.Grid);

    private AcceptedColdTarget? CaptureAcceptedColdTarget(string mode, out MaterialsProjectionOptions? materials,
        out MaterialsFilterOptions? materialFilter, out SummaryProjectionOptions? summary)
    {
        materials = null; materialFilter = null; summary = null;
        if (mode == "materials" && MaterialsGrid is { ItemsSource: null } mat)
        {
            var load = _materialsLoadVersion; var visit = _materialsFeedVisit;
            var revision = _materialsRevision;
            bool Basis() => !_detached && _visibleEstimateMode == mode && mat.IsVisible && ReferenceEquals(mat, MaterialsGrid) &&
                load == _materialsLoadVersion && visit == _materialsFeedVisit && revision == _materialsRevision &&
                !_materialsLoading && !_materialsBusy && _materialsData is null && _scopedMaterialsCursor is null &&
                _materialsFeedBasis is null && _materialsFeedObserved is null;
            if (!Basis()) return null;
            var options = CaptureMaterialsProjectionOptions(); materials = options;
            var filter = CaptureMaterialsFilter(); materialFilter = filter;
            return new(mode, mat, Basis, () => options.OrderVersion == _materialsOrderVersion && options.Mode == _materialsMode &&
                options.Sort == _materialsSort && filter == ExportFilter());
        }
        if (mode == "summary" && SummaryGrid is { ItemsSource: null } sum)
        {
            var load = _summaryLoadVersion; var visit = _summaryFeedVisit;
            var revision = _summaryRevision; var viewGeneration = _summaryViewRestoreGeneration;
            bool Basis() => !_detached && _visibleEstimateMode == mode && sum.IsVisible && ReferenceEquals(sum, SummaryGrid) &&
                load == _summaryLoadVersion && visit == _summaryFeedVisit && revision == _summaryRevision &&
                viewGeneration == _summaryViewRestoreGeneration && !_summaryLoading && !_summaryBusy && _costSummaryData is null &&
                _scopedSummaryCursor is null && _scopedSummaryOwner is null && _summaryFeedBasis is null && _summaryFeedObserved is null;
            if (!Basis()) return null;
            var options = CaptureSummaryProjectionOptions(); summary = options;
            var filterVersion = _summaryTransportFilterVersion;
            // Compare the actual live sets without allocating a new projection
            // options snapshot for every CollectionChanged during the tail.
            return new(mode, sum, Basis, () => filterVersion == _summaryTransportFilterVersion &&
                SummaryOptionsStillCurrent(options));
        }
        if (mode == "totals" && TotalsGrid is { ItemsSource: null } total)
        {
            var load = _totalsLoadVersion; var visit = _totalsFeedVisit;
            var revision = _totalsRevision;
            bool Basis() => !_detached && _visibleEstimateMode == mode && total.IsVisible && ReferenceEquals(total, TotalsGrid) &&
                load == _totalsLoadVersion && visit == _totalsFeedVisit && revision == _totalsRevision &&
                !_totalsLoading && !_totalsBindingIncomplete && _costTotalsData is null && _totalsFeedOwner is null &&
                _totalsFeedObserved is null && _totalsPublishedCursor is null && _totalsPublishedRead is null;
            return Basis() ? new(mode, total, Basis, static () => true) : null;
        }
        return null;
    }

    // The warm seven-line display is shared by ordinary, mixed-root and
    // exact company Summary loans. Never replace the confirmed bound rows.
    private bool PaintAcceptedWarmTotals(CostTotalsData original,CostTotalsData next,Func<bool> current,Stack<Action> undo)
    {
        if(TotalsView is not {} view || HasGridEdit(view.TotalsGrid) || view.TotalsGrid.ItemsSource is not IEnumerable<TotalsRow> bound)return false;
        bool SameDisplay()=>ReferenceEquals(original,_costTotalsData) && ReferenceEquals(view,TotalsView) &&
            ReferenceEquals(bound,view.TotalsGrid.ItemsSource);
        bool Owns()=>current() && SameDisplay();
        var (cost,sell)=next.ArticleSubtotals();
        var rows=BuildTotalsRows(next,cost,sell);
        if(!rows.Select(r=>r.Key).SequenceEqual(bound.Select(r=>r.Key)))return false;
        foreach(var (row,figures) in bound.Zip(rows).ToArray())
        {
            if(!Owns())return false;
            undo.Push(()=>row.ClearPendingFigures(figures));
            row.SetPendingFigures(figures);
        }
        if(!Owns())return false;
        var (oldCost,oldSell)=original.ArticleSubtotals();
        undo.Push(()=>RenderTotalsTiles(original,view,oldCost,oldSell,SameDisplay));
        return RenderTotalsTiles(next,view,cost,sell,Owns);
    }

    private async Task<bool> PaintAcceptedColdTotals(AcceptedColdTarget cold,CostTotalsData original,CostTotalsData projected,
        Func<bool> current,Func<bool> restoreTiles,Stack<Action> undo,Action<object> mount,Action input)
    {
        if(TotalsView is not {} view || !ReferenceEquals(view.TotalsGrid,cold.Grid) || !cold.Empty || !current())return false;
        var (mc,ms)=projected.ArticleSubtotals();var rows=BuildTotalsRows(projected,mc,ms);
        // LIFO restores tiles only once our own exact bound rows are removed.
        var (bc,bs)=original.ArticleSubtotals();var tilesPainted=false;
        undo.Push(()=>{if(tilesPainted && restoreTiles())RenderTotalsTiles(original,view,bc,bs,restoreTiles);});
        if(!await BindOpeningRows(cold.Grid,rows,current,undo,mounted:mount,interacted:input) || !cold.Painted || !current())return false;
        tilesPainted=true;
        return RenderTotalsTiles(projected,view,mc,ms,current) && cold.Painted;
    }

    private async Task PaintCompanySummaryTotals(AcceptedCellTab tab,CompanySummaryTotalsPreview proof)
    {
        bool Current()=>_visibleEstimateMode=="totals" && ReferenceEquals(tab,CompanySummaryDisplayFor("totals"));
        if(!Current() || tab.SharedPrice is not null)return;
        var undo=new Stack<Action>();
        void Clear(){while(undo.TryPop(out var restore))try{restore();}catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex);}}
        Action clear=Clear;tab.SharedPrice=clear;
        var painted=false;
        try
        {
            if(proof.Read is not null)
            {
                painted=PaintAcceptedWarmTotals(proof.Read.Totals,proof.Paint,Current,undo);
                return;
            }
            var cold=tab.ColdDisplay=CaptureAcceptedColdTarget("totals",out _,out _,out _);
            if(cold is null)return;
            var lease=tab.Display=new CancellationTokenSource();var token=lease.Token;
            bool Owns()=>!token.IsCancellationRequested && ReferenceEquals(tab.Display,lease) && Current() && cold.Current;
            bool RestoreTiles()=>cold.CanRestoreTiles && (_acceptedCellTab is null || ReferenceEquals(_acceptedCellTab,tab)) &&
                (tab.ColdDisplay is null || ReferenceEquals(tab.ColdDisplay,cold));
            void Mount(object source){cold.Mount(source);undo.Push(()=>KeepAcceptedColdView(cold,tab.Burst));}
            painted=await PaintAcceptedColdTotals(cold,proof.Before,proof.Paint,Owns,RestoreTiles,undo,Mount,
                ()=>SupersedeAcceptedColdView("totals",cold.Grid));
            if(painted && Owns() && TakeAcceptedColdView("totals",cold.Grid) is {} saved)
                saved.Restore(cold.Grid,CostViewportKey,Owns);
        }
        finally
        {
            if(!painted && ReferenceEquals(tab.SharedPrice,clear))tab.RetireSharedPrice();
        }
    }

    // Work on an ordinary, native KP root does not change any Materials row.
    // Admit the independent native plan target from that retained snapshot now;
    // the existing KP worker will lend its real canonical image when ready.
    private WarmInputPrefix? CaptureNativeWarmWorkPlanPrefix(AcceptedCellTab tab)
    {
        var burst=tab.Burst;
        if(tab.Mode!="estimate" || _visibleEstimateMode!="materials" || !tab.Navigated ||
            burst is not {Running:true,CostTabOwner:null,Arrival:null,Accepted:[var first]} ||
            first.Completion.IsCompleted || first.ConfirmedReceipt is not null || first.Field!="work_price")return null;
        if(first.PricePreview is null || !HasMixedRootDraft(first,allowWaiting:true) ||
            !ReferenceEquals(burst.Document,_estimate) || !ReferenceEquals(tab,NavigableCellTab) ||
            !SqlServerCostSummary.UnsignedMaterialOwner(first.Command,_contractId) ||
            burst.Document.SmrMode!="pos" || !EstimateReader.SameFinancialReuseTerms(burst.Document,burst.Document) ||
            burst.Document.RoundRows is null || burst.Document.RowRounding?.Rule==TagRules.RoundRowsRule.Malformed ||
            _doc.CompanyId is not null || _scopedCursor is not {IsPartial:false} floor || !ReferenceEquals(floor,burst.Cursor) ||
            _scopedEstimateIdentity is not {Owner:{Schema32Fixture:true,Kind:"kp",Locked:false,CompanyId:null,
                AgreementId:null,BaseContractId:null,StageOf:null}} identity ||
            identity.Owner!=_scopedStructureIdentity || identity.Owner.ContractId!=_contractId ||
            identity.Owner.ObjectId!=_objectId || identity.Owner.ProtocolEpoch!=floor.ProtocolEpoch ||
            !ReferenceEquals(_scopedIdentityCursor,floor) || identity.Nonce!=burst.Nonce ||
            identity.Rows.GetValueOrDefault(first.Id) is not {Parent:null,StageSource:null,SourceOwner:null,Outside:not true})
        { StartupTrace.Mark("warm_work_plan_native_refused_owner"); return null; }
        if(first.Id is <=0 or >int.MaxValue || _scopedCells is not {} kp ||
            _rowViewIndex is not {} index || !ReferenceEquals(index.Rows,_rows) ||
            index.MountedPosition((int)first.Id) is not {IsVirtual:false,IsSystem:false,IsGroup:false,IsSub:false,IsAreaSummary:false,OutOfKp:false} source ||
            !ReferenceEquals(tab.Row,source) || !HasPublishedIndependentLeaf(first.Id,floor,burst.Nonce) ||
            !CanProjectIndependentLeaf(source.Source,"work_price",kp) || !ExactKpWorkValue(burst,first,source.Source,kp,out var desired) ||
            !source.OwnsRootNumberPreview("work_price",desired))
        { StartupTrace.Mark("warm_work_plan_native_refused_root"); return null; }

        if(_materialsData is not {Locked:false} data || MaterialsWarmNumericPublication(data) is not {} publication ||
            _materialsById.Count!=data.Positions.Count || _materialsById.GetValueOrDefault(first.Id) is not
                {ParentId:null,NativeProcurementId:null,Fact:null,Work:false,IsAreaSummary:false,Supplier.Length:0} cost ||
            !SameWarmMaterialPlanNative(burst,source.Source,cost) || MaterialsGrid is not {} grid ||
            _scopedMaterialsCursor is not {IsPartial:false} matFloor || !matFloor.IsSameCompletedCheckpoint(floor) ||
            _scopedMaterialsCells is not {} matCells || !ReferenceEquals(matFloor,_materialsFeedBasis) ||
            _materialsFeedObserved?.IsSameCompletedCheckpoint(floor)!=true || _materialsFeedKinds is not {} kinds ||
            _scopedFeedKinds?.SetEquals(kinds)!=true || HasGridEdit(grid) ||
            CaptureWarmThirdMaterials(burst,source.Source,()=>ReferenceEquals(tab,NavigableCellTab))?.Owner()!=true)
        { StartupTrace.Mark("warm_work_plan_native_refused_material"); return null; }

        var built=_materialsBuilt;
        if(_materialsKpRowIndex?.Matches(built)!=true)_materialsKpRowIndex=new MaterialsKpRowIndex(built);
        if(_materialsKpRowIndex.Position(first.Id) is not {IsGroup:false,IsSub:false,IsSystemHeader:false,HasChildren:false,HasFact:false} row ||
            !ReferenceEquals(row.Source,cost) || !grid.Items.Contains(row))
        { StartupTrace.Mark("warm_work_plan_native_refused_mount"); return null; }
        var items=grid.ItemsSource; var visit=_materialsFeedVisit; var order=_materialsOrderVersion; var sort=_materialsSort;
        var filter=ExportFilter(); var seen=_materialsFeedObserved; var generation=_cellMoneyGeneration;
        var session=_scopedSession; var queue=_scopedQueue; var original=source.Source;
        bool Basis()=>generation==_cellMoneyGeneration && HasMixedRootDraft(first,allowWaiting:true) &&
            OrdinaryEstimateMoneyOwner && _doc.CompanyId is null && ReferenceEquals(burst,_scopedCellBurst) &&
            burst.Nonce==_scopedReadNonce && burst.Connection==_sqlConnectionString && session==_scopedSession &&
            ReferenceEquals(queue,_scopedQueue) && _scopedQueue is {Blocked:false} && !_serverConflict && _scopedUnresolved is null &&
            _saveError is null && !_detached && PendingOrConfirmedPrice(first) &&
            ReferenceEquals(burst.Document,_estimate) && ReferenceEquals(burst.Cursor,_scopedCursor) &&
            ReferenceEquals(index,_rowViewIndex) && ReferenceEquals(index.Rows,_rows) &&
            ReferenceEquals(index.MountedPosition(source.Id),source) && ReferenceEquals(source.Source,original) &&
            source.OwnsRootNumberPreview("work_price",desired) &&
            ReferenceEquals(identity,_scopedEstimateIdentity) && ReferenceEquals(floor,_scopedIdentityCursor) &&
            ReferenceEquals(kp,_scopedCells) && ReferenceEquals(matCells,_scopedMaterialsCells) &&
            ReferenceEquals(tab.Grid.ItemsSource,tab.Rows) && _publishedEstimateRevision==_serverRevision &&
            _materialsRevision==_serverRevision && !_materialsLoading && !_materialsBusy && !_materialsSearchDirty &&
            !_materialsViewProjection.IsPending && !_materialsSearchProjection.IsPending && !_materialsProjection.IsPending &&
            _materialsMode=="kp" && sort==_materialsSort && order==_materialsOrderVersion && filter==ExportFilter() &&
            visit==_materialsFeedVisit && ReferenceEquals(data,_materialsData) && ReferenceEquals(publication,MaterialsWarmNumericPublication(data)) && ReferenceEquals(built,_materialsBuilt) &&
            ReferenceEquals(grid,MaterialsGrid) && ReferenceEquals(items,grid.ItemsSource) &&
            ReferenceEquals(matFloor,_scopedMaterialsCursor) && ReferenceEquals(matFloor,_materialsFeedBasis) &&
            ReferenceEquals(seen,_materialsFeedObserved) && (_scopedFeedCursor??floor).IsSameCompletedCheckpoint(floor) &&
            ReferenceEquals(kinds,_materialsFeedKinds) && _scopedFeedKinds?.SetEquals(kinds)==true &&
            ReferenceEquals(row.Source,cost) && ReferenceEquals(cost,_materialsById.GetValueOrDefault(first.Id));
        bool Owns()=>ReferenceEquals(tab,NavigableCellTab) && _visibleEstimateMode=="materials" && MaterialsPanel.IsVisible &&
            burst is {Running:true,CostTabOwner:null,Arrival:null,Accepted:[var sole]} && ReferenceEquals(sole,first) &&
            Basis() && _materialsSalePreviews.Count==0 && !first.Completion.IsCompleted;
        bool MatchesCanonical(EstimateDocument image)=>EstimateReader.SameFinancialReuseTerms(burst.Document,image) &&
            original.SortKey>=0 && original.SortKey<image.Rows.Count &&
            image.Rows[original.SortKey]==(original with {WorkPrice=desired});
        if(!Owns() || tab.Image is {} known && !MatchesCanonical(known))
        { StartupTrace.Mark("warm_work_plan_native_refused_lease"); return null; }
        var unchanged=new Dictionary<long,CostMaterialsPosition>{{first.Id,cost}};
        var batch=new MaterialMoneyBatch(unchanged,unchanged){Inputs=first.Command.Intent.Changes,NativeWriter=first.Command};
        return new WarmInputPrefix("materials",first,source,row,row,batch,data,null,Basis,Owns)
            {WorkPlan=new(MatchesCanonical)};
    }

    private bool BindNativeWarmWorkPlanImage(WarmInputPrefix prefix,EstimateDocument image,Func<bool> current)
    {
        if(prefix.WorkPlan is not {} plan || !current() || !prefix.Basis() || !plan.Matches(image))return false;
        if(plan.Image is {} known)return ReferenceEquals(known,image);
        plan.Image=image;
        prefix.Prepared=(1,image,()=>current() && prefix.Basis());
        StartupTrace.Mark("warm_work_plan_canonical_lent");
        return true;
    }

    private bool ShowNativeWarmWorkPlan(AcceptedCellTab tab)
    {
        var prefix=tab.InputPrefix as WarmInputPrefix;
        if(prefix?.WorkPlan is null || !prefix.Owns())
        {
            prefix=CaptureNativeWarmWorkPlanPrefix(tab);
            if(prefix is null)return false;
            tab.InputPrefix=prefix;
            StartupTrace.Mark("warm_work_plan_native_input_ready");
        }
        // While A's local calculation runs, there is no invented contract sum
        // or fabricated image. Only the exact native B editor is admitted.
        if(tab.Image is {} image && tab.ImageCurrent is {} current && BindNativeWarmWorkPlanImage(prefix,image,current))
        {
            tab.SharedPrice=()=>{if(ReferenceEquals(prefix.NativeImage,_materialsData))HideMaterialsContractPreview();};
            PaintMaterialsContractPreview(image.Totals,image,publicationCurrent:prefix.Owns);
        }
        return true;
    }

    // The original canonical worker is still the sole calculator after B
    // adopts the prefix (and thus replaces A's display tab object).
    private void CompleteNativeWarmWorkPlan(EstimateDocument image,Func<bool> current)
    {
        if(NavigableCellTab is not {Mode:"materials",Burst.AdoptedPrefix:{WorkPlan:{Image:null}} prefix} tab ||
            !ExactWarmPlanTail(tab.Burst))return;
        if(!BindNativeWarmWorkPlanImage(prefix,image,current))
        { StartupTrace.Mark("warm_work_plan_canonical_refused"); return; }
        ArmAcceptedPairReturn(tab);
        QueueMaterialsAggregate();
    }

    private async Task ShowAcceptedMoneyAsync(AcceptedCellTab tab)
    {
        var mode = _visibleEstimateMode;
        var burst = tab.Burst;
        var ordinaryHint=SqlOrdinarySaleOpening.MayProbe(_doc,burst.Document.ContractId,burst.Document.MoneyFromStages);
        if(tab.SupplierDisplay is {} supplier)
        {
            if(mode=="materials" && supplier.Ready) MaterialsApplyViewFilter();
            else if(mode=="summary" && tab.SummaryOriginReturn?.Invoke()==true) tab.RestoreSummaryAggregate?.Invoke();
            return;
        }
        if(tab.CompanySummaryTotals is {} company)
        {
            // Return uses the already mounted source frame. No numeric
            // editor or readback lease is transferred to the destination.
            if(mode=="totals")await PaintCompanySummaryTotals(tab,company);
            return;
        }
        if (burst.MixedArticleRead is not null && mode is not ("estimate" or "totals") ||
            tab.Delta is {IsCompletedSuccessfully:true} previous && previous.Result?.HasCompanyArticles==true && mode is not ("summary" or "totals")) return;
        if(mode==tab.Mode)
        {
            if(mode=="materials") RestoreOwnMaterialsAggregate(tab);
            else if(mode=="summary" && tab.SummaryOriginReturn?.Invoke()==true) tab.RestoreSummaryAggregate?.Invoke();
            return;
        }
        if (tab.Display is not null || tab.SharedPrice is not null ||
            !ReferenceEquals(tab, NavigableCellTab) || !OrdinaryEstimateMoneyOwner ||
            mode == "estimate" && tab.StandaloneCurrent is null && burst.Accepted is [{ Field: "price" or "purchase_price" }]) return;
        if (mode is ("summary" or "materials" or "totals") && _submittedDiscountNote is {Tail.Accepted:[{Field:"cost_price"}]} invoice &&
            ReferenceEquals(invoice.Tab,tab) && !MixedDiscountFacts(tab))
        {
            // The invoice is independently admitted: the first command's price image
            // alone is no longer the complete cost. Keep the actual grid, never replay either write.
            ResetMaterialsAggregate(restoreTiles:true);
            SetStatus("Идёт запись скидки и факта по счёту. Суммы вкладки обновятся после сверки.",false);
            return;
        }
        if(mode=="materials" && ShowNativeWarmWorkPlan(tab))return;
        if (tab.Image is null && tab.Mode == "estimate" && (burst.Accepted.All(a => a.Field == "purchase_price") ||
            ExactCrossNoteMoneyTail(burst)?.Adapter is SqlPurchasePriceKeyCommand {Field:SqlPositionNumericField.PurchasePrice}))
        {
            tab.Image = burst.Document;
            tab.ImageCurrent = () => ReferenceEquals(burst.Document, _estimate);
        }
        if (tab.Image is null && burst.Accepted.All(a => a.Command.Adapter is SqlTotalsArticleCommand) &&
            (burst.HeaderOriginal ?? _scopedTotalsGridOriginal) is { } articleBasis && articleBasis.ProtocolEpoch == burst.Cursor.ProtocolEpoch &&
            (tab.Mode == "estimate" && burst.HeaderPreview is not null || tab.Mode == "totals" &&
             ReferenceEquals(burst.TotalsBasis?.Original, articleBasis) && ReferenceEquals(burst.TotalsBasis, _totalsPublishedRead)))
        {
            var header = burst.HeaderPreview;
            var articles = AcceptedMoneyImage.FromArticles(burst.Document, articleBasis,
                burst.Accepted.SelectMany(a => a.Command.Intent.Changes), header,
                companyRead:tab.Mode=="totals" && mode=="summary"?burst.TotalsBasis:null,nonce:burst.Nonce);
            if (articles is null) return;
            tab.Image = articles.Document;
            tab.Delta = Task.FromResult<AcceptedMoneyImage?>(articles);
            tab.ImageCurrent = () => header is not null ? ReferenceEquals(header, burst.HeaderPreview) :
                ReferenceEquals(articleBasis, _scopedTotalsGridOriginal) && ReferenceEquals(_totalsPendingDisplay?.Writer, burst) &&
                ReferenceEquals(burst.TotalsBasis, _totalsPublishedRead) && _totalsRevision == _serverRevision &&
                _totalsFeedObserved?.Version == burst.Cursor.Version && _totalsFeedObserved.IsCompletedContinuationOf(burst.Cursor);
        }
        if (tab.Image is not { } image || tab.ImageCurrent is not { } stillOwned) return;
        var joinedMoney=ExactJoinedNoteMoneyInputs(burst);
        var joinedProof=joinedMoney is not null?CurrentKpMaterialNotePrefix(burst):null;
        var unitPlan=burst.CrossNoteSeries is {Origin.UnitOrigin:not null} && burst.Accepted is [_,{Field:"purchase_price"}];
        var planDisplay=unitPlan?CaptureCrossUnitPlanDisplay(tab,image):null;
        if(unitPlan && planDisplay is null)return; // only the exact, noncontractual return to KP
        var lease = tab.Display = new CancellationTokenSource();
        var token = lease.Token;
        var undo = new Stack<Action>();
        void Clear()
        {
            while (undo.TryPop(out var restore))
                try { restore(); } catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        }
        tab.SharedPrice = Clear;
        var kinds=tab.DisplayKinds; var session=tab.DisplaySession;
        bool Same(SqlWriteFeedCursor? c) => c?.IsSameCompletedCheckpoint(burst.Cursor)==true;
        bool SameKinds(IReadOnlySet<string>? other) => kinds is not null && other is not null && kinds.SetEquals(other);
        bool Current() => !token.IsCancellationRequested && ReferenceEquals(tab.Display, lease) &&
            ReferenceEquals(tab, NavigableCellTab) && mode == _visibleEstimateMode && OrdinaryEstimateMoneyOwner &&
            ReferenceEquals(tab.Grid.ItemsSource, tab.Rows) && _publishedEstimateRevision == _serverRevision &&
            Same(_scopedFeedCursor ?? burst.Cursor) && SameKinds(_scopedFeedKinds) && session==_scopedSession &&
            stillOwned() && (joinedMoney is null || joinedProof is not null && ReferenceEquals(joinedProof,CurrentKpMaterialNotePrefix(burst))) &&
            (planDisplay?.Current()??true) && tab.WarmDiscountTarget?.Invoke(mode) != false && burst.Accepted.All(a =>
                a.Command.Intent.ClientSessionId==session && a.Command.Intent.ProtocolEpoch==burst.Cursor.ProtocolEpoch &&
                a.Command.FixtureNonce==burst.Nonce && kinds!.Contains(a.Command.Intent.Kind) && PendingOrConfirmedPrice(a));
        bool SummaryCurrent() => _summaryRevision == _serverRevision && ReferenceEquals(_scopedSummaryOwner, burst.Cursor) &&
            ReferenceEquals(_scopedSummaryCursor,_summaryFeedBasis) && SameKinds(_summaryFeedKinds) &&
            Same(_scopedSummaryCursor) && Same(_summaryFeedObserved) && !_summaryBusy && !_summaryLoading;
        bool TotalsCurrent() => _totalsRevision == _serverRevision && ReferenceEquals(_totalsFeedOwner, burst.Cursor) &&
            Same(_totalsPublishedCursor) && Same(_totalsFeedObserved) && !_totalsLoading && !_totalsBindingIncomplete &&
            (_totalsPendingDisplay is null || burst.MixedArticleRead is {} mixedRead && OwnsMixedArticlePublication(burst,mixedRead)) &&
            _totalsPublishedRead is { HistoryLost: false } read && SameKinds(_totalsFeedKinds) && SameKinds(read.EnabledKinds) &&
            ReferenceEquals(read.Cursor, _totalsPublishedCursor) && ReferenceEquals(read.Totals, _costTotalsData) &&
            read.Document == burst.Document.Totals;
        AcceptedColdTarget? cold = null;
        SqlFinancialArticleSnapshot? companyCold = null;
        Func<bool>? prewarmMoneyOwner=null;
        bool ColdCurrent() => cold?.Current == true && Current() && (prewarmMoneyOwner?.Invoke()!=false) &&
            (companyCold is null || ReferenceEquals(companyCold,CompanyTotalsColdHeader(tab)));
        void MountCold(object source)
        {
            var target = cold!;
            target.Mount(source);
            // LIFO: take the exact read-only loan view before its rollback removes rows.
            undo.Push(() => KeepAcceptedColdView(target, burst));
        }
        void RestoreColdView()
        {
            if (cold is { Painted: true } target && ColdCurrent() && TakeAcceptedColdView(target.Mode,target.Grid) is { } saved)
                saved.Restore(target.Grid,CostViewportKey,ColdCurrent);
        }
        void ColdInput() { if (cold is { } target) SupersedeAcceptedColdView(target.Mode,target.Grid); }
        bool RestoreColdTiles() => cold?.CanRestoreTiles == true &&
            (_acceptedCellTab is null || ReferenceEquals(_acceptedCellTab, tab)) &&
            (tab.ColdDisplay is null || ReferenceEquals(tab.ColdDisplay, cold));
        var painted = false;
        try
        {
            var noteTail=ExactCrossNoteMoneyTail(burst);
            if (!Current() || (joinedMoney is not null ? joinedMoney.Any(a=>a.PricePreview is null) : noteTail is not null ? burst.Accepted.Single(a=>ReferenceEquals(a.Command,noteTail)).PricePreview is null : burst.Accepted.Any(a=>a.PricePreview is null))) return;
            // Noncontractual plan returns require their own exact display proof;
            // all existing monetary paths retain their unsigned writer checks.
            if(planDisplay is not null)
            {
                if(!ReferenceEquals(noteTail,planDisplay.Writer) || !planDisplay.Current())return;
            }
            else if(tab.Delta is null && (joinedMoney is not null ? joinedMoney.Any(a=>!SqlServerCostSummary.UnsignedMaterialOwner(a.Command,_contractId)) : noteTail is not null
                ? !SqlServerCostSummary.UnsignedMaterialOwner(noteTail,_contractId)
                : burst.Accepted.Any(a => a.Command.Adapter is not SqlPurchasePriceKeyCommand ||
                    !SqlServerCostSummary.UnsignedMaterialOwner(a.Command, _contractId)))) return;
            if(mode=="materials")await TryAdoptMaterialsPrewarmAsync(tab,Current,token);
            if(!Current())return;
            cold = tab.ColdDisplay = CaptureAcceptedColdTarget(mode, out var matOptions, out var matFilter, out var sumOptions);
            if (!Current()) return;
            if (tab.Delta is null)
            {
                // An unchanged native note has no contractual operand. Keep
                // both real FIFO receipts, but the verified money tail alone
                // supplies the existing immutable display calculation.
                IReadOnlyList<SqlWriteChange>[] operations = joinedMoney is not null ? joinedMoney.Select(a=>a.Command.Intent.Changes).ToArray() : noteTail is null?burst.Accepted.Select(a=>a.Command.Intent.Changes).ToArray():[noteTail.Intent.Changes];
                tab.Delta = Task.Run(() => AcceptedMoneyImage.Create(burst.Document, image, operations, CancellationToken.None));
            }
            if (await tab.Delta is not { } delta || !Current() || cold is not null && !ColdCurrent() ||
                planDisplay is not null && !planDisplay.Matches(delta,image)) return;
            var standalone=tab.StandaloneCurrent is not null && (tab.Mode=="estimate" || delta.HasMaterialFacts);
            var coldWriter=standalone && burst.Accepted is [var first] ? first.Command : null;
            bool Checked(SqlFeedSnapshot.OwnedProjectionCheckpoint ck) => ck.MatchesDisplayFloor(burst.Cursor,kinds) &&
                (!standalone || coldWriter is not null && delta.OwnsColdCheckpoint(coldWriter,burst.Document,burst.Nonce,session,burst.Cursor,kinds,ck));
            void PendingCold()
            {
                if (Current()) SetStatus("Снимок вкладки изменился. Данные появятся после сверки записи.",false);
            }
            if (mode == "materials" && cold is { Empty: true } && matOptions is not null && matFilter.HasValue)
            {
                var options = matOptions; var filter = matFilter.Value;
                var coldGrid = cold.Grid;
                var cached = tab.ColdMaterials; var visit = _materialsFeedVisit;
                var data = !standalone && ReuseAcceptedColdRead(tab.ColdMaterialsRead,burst.Cursor,kinds,visit) ? cached : null;
                if (data is null)
                {
                    // A distinct tab visit verifies the same completed SQL
                    // watermark again. Reuse its native data, not an old loan.
                    var oldSales=tab.ColdMaterialsOrdinarySales;
                    var read = await SqlFeedSnapshot.RunOwnedSchema32Async(burst.Connection, burst.Nonce, (conn, tx, ct) =>
                    {
                        var checkpoint = CaptureMaterialsRecoveryCheckpoint(conn, tx, ct, burst.Cursor, null, null);
                        if(!Checked(checkpoint))return null;
                        var native=cached ?? SqlMaterialsSnapshotRead.Read(conn, tx, image.ContractId, ct, true, false,
                            openingSales:SqlOrdinarySaleOpening.Begin(tx,image.ContractId,burst.Nonce,checkpoint.Cursor,ordinaryHint)).Data;
                        var sales=cached is not null ? oldSales?.Publication.RebindSameCompletedCheckpoint(cached,checkpoint.Cursor,burst.Nonce) :
                            OrdinarySalePublication<CostMaterialsPosition>.OpeningPublicationFor(native,checkpoint.Cursor);
                        return new { checkpoint, Data=native, ordinarySales=sales };
                    }, token);
                    if (!ColdCurrent()) return;
                    if (read is null) { PendingCold(); return; }
                    tab.ColdMaterialsRead = (read.checkpoint,visit);
                    tab.ColdMaterials = data = read.Data;
                    tab.ColdMaterialsOrdinarySales=read.ordinarySales is {} sales ? (sales,read.checkpoint.Cursor) : null;
                }
                var raw=tab.ColdMaterialsOrdinarySales;
                var rawCommands=raw is not null && Same(raw.Value.Cursor) ? burst.Accepted.ToLookup(a=>a.Id,a=>a.Command) : null;
                var prepared = await Task.Run(() =>
                {
                    var commands=rawCommands?.Where(g=>g.Any(c=>c.Intent.Changes.Any(change=>change.Target.Field is "qty" or "price"))).ToArray();
                    AcceptedMoneyImage.MaterialRows? selected=null;
                    if ((commands is {Length:>0} ? delta.Materials(data,token,out selected) : delta.Materials(data,token)) is not { } next) return null;
                    Func<CostMaterialsPosition,OrdinarySaleEvidence?>? originalSales=null;
                    Func<CostMaterialsPosition,OrdinarySaleForecast?>? projectedSales=null;
                    if(raw is {} held && commands is not null)
                    {
                        var forecasts=new Dictionary<CostMaterialsPosition,OrdinarySaleForecast>(ReferenceEqualityComparer.Instance);
                        foreach(var group in commands)
                        {
                            token.ThrowIfCancellationRequested();
                            // Direct projection already proved each unique old/new row. Composed
                            // images or untouched IDs keep the exact native lookup fallback.
                            var original=selected?.Before.GetValueOrDefault(group.Key);
                            var projected=selected?.After.GetValueOrDefault(group.Key);
                            if(original is null || projected is null)
                            {
                                if(!CostRowPreview.TryGetUniqueById(data.Positions,group.Key,MaterialsProjection.PreviewRowId,out original,token) ||
                                    !CostRowPreview.TryGetUniqueById(next.Positions,group.Key,MaterialsProjection.PreviewRowId,out projected,token))return null;
                            }
                            if(original is null || projected is null)return null;
                            if(held.Publication.For(data,held.Cursor,original) is null)continue;
                            if(held.Publication.Forecast(data,held.Cursor,original,group.ToArray()) is not {} forecast ||
                                projected.SystemId!=original.SystemId || projected.Qty!=Money.FromDouble(forecast.NativeQty) ||
                                projected.Price!=Money.FromDouble(forecast.NativePrice))return null;
                            forecasts.Add(projected,forecast);
                        }
                        originalSales=p=>held.Publication.For(data,held.Cursor,p);
                        projectedSales=p=>forecasts.GetValueOrDefault(p);
                    }
                    var result = PrepareMaterialsProjection(next, options, token, filter,ordinarySaleOverride:originalSales,ordinaryForecast:projectedSales);
                    var visible = result.InitialVisibility!.FilterCurrent(filter.Query, filter.NoCost, filter.NoPrice, filter.SystemId);
                    return new { visible, result.Counts, Data=next, original = MaterialsTileTotals.CountSnapshot(data.Positions, token).Total };
                }, token);
                if (prepared is null || !ColdCurrent() || !cold.Empty) return;
                undo.Push(() => { if (RestoreColdTiles()) MaterialsFillTiles(prepared.original, data, RestoreColdTiles); });
                if (!MaterialsFillTiles(prepared.Counts, prepared.Data, ColdCurrent)) return;
                painted = await BindOpeningRows(coldGrid, prepared.visible, ColdCurrent, undo, mounted: MountCold, interacted: ColdInput) && cold.Painted;
                if (painted) RestoreColdView();
                return;
            }
            // The cost-tab quantity handoff remains quantity-only. Warm Totals
            // also accepts the existing independent client-sale root image.
            ((ScopedCellInput Input,EditableEstimateRow Source)[] Roots,ScopedCells Cells)? RootSources(bool allowSale,int max=1,bool allowWork=false)
            {
                if (tab.Mode!="estimate" || tab.StandaloneCurrent is not null || burst.Document.RoundRows!=true ||
                    burst.Accepted.Count<1 || burst.Accepted.Count>max || burst.Accepted[0].Completion.IsCompleted &&
                        !ConfirmedWarmSummaryQuantity(burst,burst.Accepted[0]) ||
                    delta.Positions.Count!=burst.Accepted.Count || _scopedCells is not {} kp ||
                    burst.Accepted.Select(a=>a.Id).Distinct().Count()!=burst.Accepted.Count) return null;
                var roots=new (ScopedCellInput Input,EditableEstimateRow Source)[burst.Accepted.Count];
                for(var i=0;i<roots.Length;i++)
                {
                    var input=burst.Accepted[i];
                    var work=allowWork && input.Field=="work_price";
                    if (input.Field is not ("qty" or "price") && !work ||
                        input.Field=="price" && !allowSale || input.PricePreview is null ||
                        input.Command.Adapter is not SqlPurchasePriceKeyCommand number ||
                        !delta.Positions.TryGetValue(input.Id,out var pair) ||
                        (i==roots.Length-1 ? tab.Row as EditableEstimateRow : RowViewIndex.MountedPosition((int)input.Id)) is not {} source ||
                        source.Source!=pair.Before || source.Id!=input.Id ||
                        !HasPublishedIndependentLeaf(input.Id,burst.Cursor,burst.Nonce) ||
                        !CanProjectIndependentLeaf(source.Source,input.Field,kp) ||
                        (work ? !ExactKpWorkValue(burst,input,source.Source,kp,out var desired) || pair.After.WorkPrice!=desired ||
                            !source.OwnsRootNumberPreview("work_price",desired) :
                            number.ProjectLiteralEstimateNumber() is not {} edit || SqlPositionNumericPolicy.Column(edit.Field)!=input.Field || edit.PositionId!=input.Id)) return null;
                    roots[i]=(input,source);
                }
                return (roots,kp);
            }
            (ScopedCellInput Input,EditableEstimateRow Source,ScopedCells Cells)? RootSource(bool allowSale=false,bool allowWork=false) =>
                RootSources(allowSale,allowWork:allowWork) is {} source ? (source.Roots[0].Input,source.Roots[0].Source,source.Cells) : null;

            var adopted=burst.Arrival;
            var rootPrefix=burst.ArticleAfterRoot;
            if (mode == "estimate" && SharedSaleLayout && (PreparedGroupMoneyReady || adopted is not null || rootPrefix is not null) && !_estimateProjectionPublishing &&
                _rowViewIndex is { } index && ReferenceEquals(index.Rows, _rows) && !HasActiveEstimateEdit())
            {
                bool Owns() => Current() && ReferenceEquals(index, _rowViewIndex) && ReferenceEquals(index.Rows, _rows) && SharedSaleLayout;
                foreach (var (old, next) in delta.Positions.Values)
                {
                    if (!Owns() || index.MountedPosition(old.Id) is not { IsVirtual: false, IsGroup: false } row ||
                        row.Source != old || row.PreviewPurchaseText != row.PurchaseText) return;
                    // The retained original КП editor still paints precisely A. Only B
                    // and the combined header need borrowing on the trip back.
                    if (rootPrefix is not null && rootPrefix.Roots.Any(r=>ReferenceEquals(row,r.Source) && RootPaint(r.Input,row,next))) continue;
                    if (adopted is not null && ReferenceEquals(row,adopted.Source) && tab.WarmPairReturn is {} returning && returning.Owner())
                    {
                        // Only the original КП token may remain on this root;
                        // the other value and canonical sum are the borrowed pair.
                        var firstField=adopted.First.Field;
                        if(firstField=="work_price")
                        {
                            if(!ExactWarmPlanTail(burst) || !row.OwnsRootNumberPreview(firstField,next.WorkPrice??0m) ||
                                row.PreviewQtyText!=row.QtyText || row.PreviewPriceText!=row.DisplayPriceText)return;
                            continue; // work is a retained КП token; Materials has no work price cell
                        }
                        if(!row.OwnsRootNumberPreview(firstField,firstField=="qty"?next.Qty:next.Price) ||
                            (firstField=="qty" ? row.PreviewPriceText!=row.DisplayPriceText : row.PreviewQtyText!=row.QtyText)) return;
                        var retain=row.ShareCostPrice(null,Owns,next);
                        if(!Owns() || row.DisplayAmount!=next.DisplayAmount) { retain(); return; }
                        undo.Push(retain);
                        continue;
                    }
                    if (row.PreviewPriceText != row.DisplayPriceText) return;
                    if (adopted is not null && ReferenceEquals(row,adopted.Source) && adopted.First.Id==old.Id &&
                        row.PreviewQtyText==EstimateVisualPolicy.Quantity(next.Qty) && row.DisplayAmount==next.Amount) continue;
                    if (row.PreviewQtyText != row.QtyText) return;
                    var release = row.ShareCostPrice(null, Owns, next);
                    if (!Owns()) { release(); return; }
                    undo.Push(release);
                }
                foreach (var (old, next) in delta.Sections)
                {
                    if (!Owns() || index.FindSection(old.SystemId) is not { } section || section.Source != old) return;
                    if(delta.SystemTransferWriter is not null)
                    {
                        if(section.DisplayNote!=old.Note)return;
                        undo.Push(()=>section.SetSectionDiscountPreview(null,null));
                        section.SetSectionDiscountPreview(null,next.Note);
                        continue;
                    }
                    if(rootPrefix is not null)
                    {
                        if(!section.OwnsSectionAmountPreview(next.Amount)) return;
                        continue; // the original КП edit still owns the identical section amount
                    }
                    if(tab.WarmPairReturn is {} returnFrame && returnFrame.Owner())
                    {
                        if(old.SortKey<0 || old.SortKey>=returnFrame.First.Rows.Count ||
                            returnFrame.First.Rows[old.SortKey] is not {IsSystem:true} priorSection ||
                            priorSection.SystemId!=old.SystemId) return;
                        if(section.OwnsSectionAmountPreview(priorSection.Amount))
                            undo.Push(()=>section.SetEditAmountPreview(false,priorSection.Amount));
                        else if(priorSection.Amount==old.Amount && section.DisplayAmount==old.Amount)
                            undo.Push(()=>section.SetEditAmountPreview(false));
                        else return;
                    }
                    else undo.Push(() => section.SetEditAmountPreview(false));
                    section.SetEditAmountPreview(false, next.Amount);
                }
                if (!Owns()) return;
                var hint = (SmrHintText.Text, SmrHintText.Visibility);
                undo.Push(() =>
                {
                    if (!ReferenceEquals(delta.Basis, _estimate)) return;
                    if(_cellMoneyPreviewActive && adopted is not null && tab.WarmPairReturn is {} previousPair && HasMixedRootDraft(adopted.First))
                        PublishEstimateMoney(previousPair.First,preserveEditor:true);
                    else
                    {
                        if (_cellMoneyPreviewActive && (rootPrefix is null || !rootPrefix.Basis())) return;
                        PublishEstimateMoney(_cellMoneyPreviewActive ? rootPrefix!.Image.Document : delta.Basis, preserveEditor: true);
                    }
                    (SmrHintText.Text, SmrHintText.Visibility) = hint;
                });
                PublishCellMoneyTotals(image, preserveEditor: true);
                painted = Owns();
                if (painted) OfferWarmEstimateQuantity(tab,delta,index,Owns);
                if (painted && tab.Mode=="totals" && burst.Document.RoundRows==true && _doc.CompanyId is null &&
                    SqlTotalsArticlePolicy.FitsMixedRootSeries(1,burst.Accepted.Count) && burst.Accepted[0] is {} articleInput && !articleInput.Completion.IsCompleted &&
                    burst.TotalsBasis is {MixedFinancial:{HasExactClientBasis:true} financial,Original:{} native} read && ReferenceEquals(financial.Cursor,read.Cursor) &&
                    burst.Accepted.All(a=>a.Command.Adapter is SqlTotalsArticleCommand &&
                        SqlTotalsArticlePolicy.TryFindMixedRootArticle(a.Field,out var kind) &&
                        AcceptedMoneyImage.MatchesMixedMode(image,native,kind)) &&
                    delta.WarmArticleTotals(read,burst.Cursor) is not null && OwnsMixedArticlePublication(burst,read) &&
                    ReferenceEquals(_scopedIdentityCursor,burst.Cursor) && _scopedEstimateIdentity is {EstimateCells:true} tree &&
                    tree.Owner==_scopedStructureIdentity && tree.Owner.ContractId==_contractId && tree.Owner.ObjectId==_objectId && tree.Nonce==burst.Nonce &&
                    _scopedCells is {} kp && ReferenceEquals(burst.ParentTotalsCells,kp))
                {
                    bool Basis() => ReferenceEquals(read,_totalsPublishedRead) && ReferenceEquals(tree,_scopedEstimateIdentity) &&
                        ReferenceEquals(kp,_scopedCells) && tree.Owner==_scopedStructureIdentity &&
                        ReferenceEquals(burst.Cursor,_scopedIdentityCursor) && ReferenceEquals(burst.Document,_estimate) &&
                        OwnsMixedArticlePublication(burst,read);
                    tab.InputPrefix=new WarmEstimateArticle(articleInput,delta,read,Basis,()=>Owns() && Basis() &&
                        MixedEstimateFooter(image,burst.Accepted.Any(a=>a.Field=="smr_amount")),
                        financial.MatchesMixedRoot,Count:burst.Accepted.Count);
                }
                else if(painted && rootPrefix is not null) OfferMixedRootContinuation(tab,delta,Owns);
            }
            else if (mode == "materials" && _materialsData is { } materials &&
                (_materialsSalePreviews.Count==0 || tab.ReverseMaterials is not null && tab.WarmPairReturn?.Owner()==true ||
                 MixedDiscountFacts(tab) || WarmMaterialNoteReturnCurrent(tab)) &&
                MaterialsGrid is { } grid && !HasGridEdit(grid))
            {
                var built = _materialsBuilt;
                var order = _materialsOrderVersion;
                var grouping = _materialsMode;
                var grouped = ReferenceEquals(materials, _materialsKpPublished) ? _materialsKpCounts : null;
                var ordered = ReferenceEquals(materials, _materialsOrderedPublished?.Data) ? _materialsOrderedPublished?.Counts : null;
                var flatRows = _materialsOrderedPublished?.FlatRowsFor(materials, _contractId, grouping, _materialsSort, order, ordered);
                var baseline = grouped?.Total ?? ordered?.Total;
                bool MaterialBasis() => _materialsRevision == _serverRevision && !_materialsLoading && !_materialsBusy &&
                    ReferenceEquals(materials, _materialsData) && ReferenceEquals(built, _materialsBuilt) && order == _materialsOrderVersion &&
                    grouping == _materialsMode && ReferenceEquals(_scopedMaterialsCursor, _materialsFeedBasis) &&
                    SameKinds(_materialsFeedKinds) && Same(_scopedMaterialsCursor) && Same(_materialsFeedObserved);
                var noteReturn=WarmMaterialNoteReturnCurrent(tab);
                bool Owns() => Current() && MaterialBasis() && (!noteReturn || WarmMaterialNoteReturnCurrent(tab));
                if (!Owns() || baseline is null) return;
                if (delta.HasArticles)
                {
                    if (delta.Materials(materials, token) is not { } changed) return;
                    undo.Push(() => { if (ReferenceEquals(materials, _materialsData)) MaterialsFillTiles(baseline.Value); });
                    MaterialsFillTiles(baseline.Value, changed);
                    painted = Owns();
                    return;
                }
                if (delta.WorkUnitsOnly)
                {
                    // Nothing in Materials changes; validation ran against this exact warm snapshot.
                    painted=ReferenceEquals(tab.DiscountMaterials,materials) && Owns();
                    return;
                }
                var checkedMaterials=tab.DiscountMaterials;
                var returning=tab.WarmPairReturn?.Owner()==true ? tab.ReverseMaterials : null;
                var thirdPair=WarmPairThirdOwner(tab,mode);
                MaterialMoneyBatch? discountBatch=null;
                CostMaterialsData? nativeImage=null;
                var materialFloor=_scopedMaterialsCursor;
                var rawMaterials=materialFloor is not null ? OrdinarySalePublication<CostMaterialsPosition>.OpeningPublicationFor(materials,materialFloor) : null;
                var materialCommands=rawMaterials is null ? null : burst.Accepted.ToLookup(a=>a.Id,a=>a.Command);
                var patch = await Task.Run(() =>
                {
                    AcceptedMoneyImage.MaterialRows? selected=null;
                    if ((checkedMaterials ?? delta.Materials(materials,token,out selected)) is not { } updated) return null;
                    nativeImage=updated;
                    // The direct native projection just proved these exact
                    // selected references. Do not scan both immutable buffers again.
                    // Frozen/fact/composed images keep the existing fallback.
                    if (selected is null)
                    {
                        var touched=delta.AffectedMaterialIds.ToHashSet();
                        selected=new(materials.Positions.Where(p => touched.Contains(p.Id)).ToDictionary(p => p.Id),
                            updated.Positions.Where(p => touched.Contains(p.Id)).ToDictionary(p => p.Id));
                    }
                    var before=selected.Before;
                    var after=selected.After;
                    discountBatch=new(before,after);
                    var aggregate = ProjectMaterialsAggregate(materials, grouping, built, [discountBatch], grouped, ordered, token, flatRows:flatRows);
                    if (aggregate is null) return null;
                    foreach (var row in built)
                    {
                        token.ThrowIfCancellationRequested();
                        if (!row.IsGroup && !row.IsSystemHeader && after.TryGetValue(row.PositionId, out var value) &&
                            ReferenceEquals(row.Source, before[row.PositionId]))
                        {
                            var original=before[row.PositionId];
                            OrdinarySaleForecast? forecast=null;
                            if(rawMaterials is not null && materialFloor is not null && materialCommands is not null &&
                                rawMaterials.For(materials,materialFloor,original) is not null)
                            {
                                var commands=materialCommands[row.PositionId].ToArray();
                                if(commands.Any(c=>c.Intent.Changes.Any(change=>change.Target.Field is "qty" or "price")))
                                {
                                    forecast=rawMaterials.Forecast(materials,materialFloor,original,commands);
                                    if(forecast is null || value.Id!=original.Id || value.SystemId!=original.SystemId ||
                                        value.Qty!=Money.FromDouble(forecast.NativeQty) || value.Price!=Money.FromDouble(forecast.NativePrice))return null;
                                }
                            }
                            aggregate.Headers[row] = MaterialsPositionRow(value, row.Num,ordinaryForecast:forecast);
                        }
                    }
                    return aggregate;
                }, token);
                if (patch is null || !Owns() || HasGridEdit(grid)) return;
                if(returning is not null && (!returning.Source() ||
                    !patch.Headers.TryGetValue(returning.Row,out var exact) ||
                    exact.Source?.Qty!=image.Rows[returning.Prefix.Source.Source.SortKey].Qty ||
                    exact.Source?.Price!=image.Rows[returning.Prefix.Source.Source.SortKey].Price ||
                    returning.Prefix.Input.Field=="purchase_price" && exact.Source?.Plan!=returning.Prefix.After.PurchasePrice)) return;
                foreach (var (row, next) in patch.Headers)
                {
                    if (!Owns()) return;
                    if (delta.HasDiscountFacts && !row.IsSystemHeader && !row.IsGroup &&
                        _materialsSalePreviews.ContainsKey((row,null))) continue; // the admitted fact editor owns this row
                    undo.Push(() => row.LinkMoney(null));
                    row.LinkMoney(next);
                    if (returning is not null && row.AggregateMoney is {} priorAggregate)
                    {
                        undo.Push(()=>row.ShowAggregateMoney(returning.Source()?priorAggregate:null));
                        row.ShowAggregateMoney(next);
                    }
                }
                if (!Owns()) return;
                undo.Push(() =>
                {
                    if(!ReferenceEquals(materials,_materialsData)) return;
                    var retained=returning?.Source()==true ? returning : null;
                    MaterialsFillTiles(retained?.First?.Tiles ?? baseline.Value);
                    if(retained is not null) PaintMaterialsContractPreview(retained.Prefix.Image.Totals,retained.Prefix.Image);
                    else if(returning is not null || thirdPair || delta.HasDiscountFacts || noteReturn) HideMaterialsContractPreview();
                });
                MaterialsFillTiles(patch.Tiles);
                if(returning is not null || thirdPair || delta.HasDiscountFacts || noteReturn) PaintMaterialsContractPreview(image.Totals,image);
                painted = Owns();
                if (painted && grouping=="kp" && RootSource(allowSale:true,allowWork:true) is {} warm && discountBatch is {} firstBatch && nativeImage is {} firstImage &&
                    patch.Headers.FirstOrDefault(p=>!p.Key.IsGroup && !p.Key.IsSystemHeader && p.Key.PositionId==warm.Input.Id)
                        is {Key: {IsSub:false,HasChildren:false,HasFact:false,Source:{NativeProcurementId:null}} original, Value:{} money})
                {
                    var (input,source,kp)=warm;
                    if(input.Field=="work_price" && (original.Source is not {} workMaterial || !SameWarmMaterialPlanNative(burst,source.Source,workMaterial) ||
                        money.Source!=workMaterial))return;
                    var visit=_materialsFeedVisit; var items=grid.ItemsSource;
                    var batch=firstBatch with { Inputs=input.Command.Intent.Changes, NativeWriter=input.Command };
                    var identity=_scopedEstimateIdentity; var matCells=_scopedMaterialsCells;
                    bool Basis() => visit==_materialsFeedVisit && stillOwned() && MaterialBasis() && OrdinaryEstimateMoneyOwner &&
                        ReferenceEquals(kp,_scopedCells) && ReferenceEquals(identity,_scopedEstimateIdentity) && ReferenceEquals(matCells,_scopedMaterialsCells) &&
                        ReferenceEquals(burst.Document,_estimate) && ReferenceEquals(tab.Grid.ItemsSource,tab.Rows) &&
                        ReferenceEquals(grid,MaterialsGrid) && ReferenceEquals(items,grid.ItemsSource) &&
                        _publishedEstimateRevision==_serverRevision && Same(_scopedFeedCursor ?? burst.Cursor);
                    tab.InputPrefix=new WarmInputPrefix(mode,input,source,original,money,batch,firstImage,image,Basis,
                        ()=>Current() && _materialsSalePreviews.Count==0 && ReferenceEquals(original.LinkedSaleSource,money.Source))
                        {Prepared=(1,image,Basis)};
                }
                if (painted && !delta.HasDiscountFacts && _discountNoteOffer is {} offer && ReferenceEquals(tab,offer.Tab))
                { offer.Painted=lease; offer.Sales=discountBatch; }
            }
            else if (mode is "summary" or "totals")
            {
                bool PaintWarmTotals(CostTotalsData original,CostTotalsData next,Func<bool> sourceCurrent) =>
                    PaintAcceptedWarmTotals(original,next,()=>Current() && TotalsCurrent() && sourceCurrent(),undo);
                if (mode=="totals" && (burst.ArticlePrefix?.Read ?? burst.FooterMixed?.Read) is {} mixedRead)
                {
                    // Same frozen financial rows, same native client-article publication. Neither another
                    // SQL opening nor A's old seven-line forecast can represent B's costs.
                    if (!TotalsCurrent() || !OwnsMixedArticlePublication(burst,mixedRead) || mixedRead.MixedFinancial is not {} financial) return;
                    var sums = tab.SummaryAmounts ?? await Task.Run(() =>
                        delta.ProjectSummary(financial.Summary, financial.Amounts, token), token);
                    if (sums is null || !Current() || !TotalsCurrent() || !OwnsMixedArticlePublication(burst,mixedRead) ||
                        sums.Data.DocumentTotals != image.Totals) return;
                    tab.SummaryAmounts = sums;
                    var mixedPaint=delta.TotalsView(mixedRead.Totals,sums);
                    painted=PaintWarmTotals(mixedRead.Totals,mixedPaint,()=>OwnsMixedArticlePublication(burst,mixedRead));
                    if (painted) OfferMixedTotalsContinuation(tab,delta,mixedRead,mixedPaint,stillOwned,
                        ()=>Current() && TotalsCurrent());
                    return;
                }
                if (mode=="totals" && TotalsCurrent() && _doc.CompanyId is null && tab.Mode=="estimate" && burst.HeaderOriginal is {} header &&
                    _totalsPublishedRead is {} warmRead && _scopedFeedKinds is {} enabled && warmRead.EnabledKinds.SetEquals(enabled) &&
                    _totalsShownData is {} shownTotals && warmRead.Totals.SameTotals(shownTotals))
                {
                    bool ArticlesCurrent() => ReferenceEquals(header,_scopedArticleOriginal) &&
                        ReferenceEquals(warmRead,_totalsPublishedRead) && ReferenceEquals(warmRead.Original,_scopedTotalsGridOriginal) &&
                        ReferenceEquals(enabled,_scopedFeedKinds) && ReferenceEquals(shownTotals,_totalsShownData);
                    if (ArticlesCurrent() && delta.WarmArticleTotals(warmRead,burst.Cursor) is {} next)
                    {
                        painted=PaintWarmTotals(warmRead.Totals,next,ArticlesCurrent);
                        return;
                    }
                }
                bool OrdinaryTotalsRootsCurrent()=>Current() && mode=="totals" && OwnsAcceptedOrdinaryTotalsRoots(tab,delta);
                var ordinaryTotalsRoots=OrdinaryTotalsRootsCurrent();
                var oldTotalsRoots=mode=="totals" && TotalsCurrent() && RootSources(true,2) is not null;
                var ownFinancial = mode=="totals" && TotalsCurrent() && _totalsPublishedRead is {} readTotals &&
                    readTotals.MixedFinancial is {} nativeFinancial && (oldTotalsRoots || ordinaryTotalsRoots &&
                        nativeFinancial.HasExactClientBasis && ReferenceEquals(nativeFinancial.Cursor,readTotals.Cursor) &&
                        delta.Positions.Values.All(p=>nativeFinancial.MatchesMixedRoot(p.Before))) ? nativeFinancial : null;
                bool OwnedTotalsRootsCurrent()=>oldTotalsRoots || ownFinancial is null || OrdinaryTotalsRootsCurrent();
                // A previously visited, exact Summary also owns the article
                // metadata of a cold Totals page. No SQL or writer loan is
                // needed while that same complete native publication is held.
                var coldBasis=ordinaryTotalsRoots && cold is {Empty:true}?CaptureAcceptedColdTotalsBasis(burst,SummaryCurrent):null;
                var prewarmCold=coldBasis is null && cold is {Empty:true} && OwnsAcceptedOrdinaryTotalsRoots(tab,delta)
                    ? await AwaitCostOpeningPrewarmAsync(burst.Document,burst.Cursor,token):null;
                if(!Current() || cold is not null && !ColdCurrent())return;
                if(prewarmCold is {} loan && loan.Current() && OwnsAcceptedOrdinaryTotalsRoots(tab,delta))
                    prewarmMoneyOwner=loan.Current;
                else prewarmCold=null;
                if(ordinaryTotalsRoots && cold is {Empty:true} && (coldBasis is not null || prewarmCold is not null))
                {
                    var amounts=coldBasis?.Amounts??prewarmCold!.Value.Packet.Opening!.SameOpeningAmounts!;
                    bool ColdTotalsOwner()=>ColdCurrent() && OrdinaryTotalsRootsCurrent() && (coldBasis?.Current()??true);
                    var coldFrame=await Task.Run(()=>
                    {
                        var before=coldBasis is {} warm?SqlServerCostTotals.BuildTotalsFromMetadata(amounts.Data,burst.Document.Totals,
                            warm.Rules,warm.Metadata,token,amounts):prewarmCold!.Value.Packet.Totals;
                        var after=delta.ProjectSummary(amounts.Data,amounts,token);
                        return after is not null && after.Data.DocumentTotals==image.Totals
                            ? (Before:before,After:delta.TotalsView(before,after)) : ((CostTotalsData Before,CostTotalsData After)?)null;
                    },token);
                    if(!ColdTotalsOwner() || !cold.Empty)return;
                    if(coldFrame is {} frame)
                    {
                        painted=await PaintAcceptedColdTotals(cold,frame.Before,frame.After,ColdTotalsOwner,RestoreColdTiles,undo,MountCold,ColdInput);
                        if(painted)RestoreColdView();
                        return;
                    }
                    if(prewarmCold is not null)return; // exact source but unsupported projection: do not repeat the same SQL
                }
                if(mode=="summary" && prewarmCold is {} prewarmed)
                {
                    var openingBasis=prewarmed.Packet.Opening!;
                    if(!ReferenceEquals(tab.ColdSummary,openingBasis.Data)){tab.SummaryAmounts=null;tab.ColdSummaryRead=null;}
                    tab.ColdSummary=openingBasis.Data;tab.ColdRules=openingBasis.Rules;
                    tab.ColdSummaryOrdinarySales=openingBasis.OrdinarySales is {} sales?(sales,prewarmed.Packet.Cursor):null;
                }
                // A native retained company header is already the complete
                // Summary source. It is not a projected/foreign cold cache.
                if (delta.HasCompanyArticles && mode=="summary" && cold is {Empty:true})
                {
                    companyCold=CompanyTotalsColdHeader(tab);
                    if(companyCold is null)return;
                }
                var prior = companyCold?.Amounts ?? ownFinancial?.Amounts ?? (SummaryCurrent() ? _summaryPublishedAmounts : null) ?? prewarmCold?.Packet.Opening?.SameOpeningAmounts;
                var opening = TotalsCurrent() ? _totalsPublishedRead?.Opening : null;
                var source = prior?.Data ?? opening?.Data ?? tab.ColdSummary;
                SummaryRawProjection? RawSource(CostSummaryData? data)
                {
                    if(data is null)return null;
                    if(ReferenceEquals(data,_costSummaryData) && SummaryCurrent() && CaptureSummaryRawProjection(data) is {} live)return live;
                    if(ReferenceEquals(data,tab.ColdSummary) && tab.ColdSummaryOrdinarySales is {} coldSales && Same(coldSales.Cursor))
                        return new(data,data,coldSales.Cursor,coldSales.Publication);
                    if(ReferenceEquals(data,opening?.Data) && TotalsCurrent() && opening?.OrdinarySales is {} sales && _totalsPublishedCursor is {} floor)
                        return new(data,data,floor,sales);
                    return null;
                }
                if ((delta.HasMaterialFacts || delta.HasCompanyArticles) && !ReferenceEquals(tab.AcceptedSummarySource,source))
                {
                    tab.SummaryAmounts=null; // only the very same native source may retain derived costs
                    tab.AcceptedSummarySource=source;
                }
                var coldTotals = mode == "totals" && cold is { Empty: true };
                var coldSummary = mode == "summary" && cold is { Empty: true };
                var checkedCold=standalone && (coldSummary || coldTotals);
                var coldVisit = coldTotals ? _totalsFeedVisit : _summaryFeedVisit;
                var verifyCold = companyCold is null && prewarmMoneyOwner is null && (coldSummary || coldTotals) && !ReuseAcceptedColdRead(coldTotals ? tab.ColdTotalsRead : tab.ColdSummaryRead,
                    burst.Cursor,kinds,coldVisit);
                var retained=checkedCold && TotalsCurrent() ? _totalsPublishedRead : null;
                var borrowedWarm = checkedCold && coldTotals && prior is not null && SummaryCurrent() && _scopedSummaryTotalsRules is not null ? prior.Data : null;
                if (checkedCold) source=tab.ColdSummary ?? borrowedWarm; // every loan still rechecks the full checkpoint
                if (checkedCold || verifyCold || coldTotals && tab.ColdTotals is null || source is null && (coldSummary || mode == "totals" && TotalsCurrent()) && tab.SummaryAmounts is null)
                {
                    var rules = checkedCold ? tab.ColdRules ?? (borrowedWarm is not null ? _scopedSummaryTotalsRules : null) :
                        prior is not null ? _scopedSummaryTotalsRules : opening?.Rules ?? tab.ColdRules;
                    var retainedTotals = coldTotals && tab.ColdTotalsRead is { } savedTotals &&
                        savedTotals.Checkpoint.MatchesDisplayFloor(burst.Cursor,kinds) && ReferenceEquals(source,tab.ColdSummary)
                        ? tab.ColdTotals : null;
                    var retainedRaw=RawSource(source);
                    var read = await SqlFeedSnapshot.RunOwnedSchema32Async(burst.Connection, burst.Nonce, (conn, tx, ct) =>
                    {
                        var checkpoint = CaptureSummaryRecoveryCheckpoint(conn, tx, ct, burst.Cursor, null, null);
                        if (!Checked(checkpoint)) return null;
                        var borrowed=source is null ? retained?.BorrowSummary(conn,burst.Nonce,image.ContractId,burst.Document.Locked,checkpoint) : null;
                        var tags = borrowed?.Rules ?? rules;
                        var capture = source is null && coldTotals ? new SqlServerCostTotals.DisplayMetadataCapture() : null;
                        var baseline = source ?? borrowed?.Data ?? SqlServerCostSummary.Summary(conn, image.ContractId, out _, out tags, ct,
                            transaction: tx, rehearsalSchema: 32, totalsMetadata: capture, includeProcurementIdentity: true, openingSummary: true,
                            openingSales:SqlOrdinarySaleOpening.Begin(tx,image.ContractId,burst.Nonce,checkpoint.Cursor,ordinaryHint));
                        var ordinarySales=borrowed?.OrdinarySales ?? (source is not null
                            ? retainedRaw?.Publication.RebindSameCompletedCheckpoint(source,checkpoint.Cursor,burst.Nonce)
                            : OrdinarySalePublication<CostSummaryRow>.OpeningPublicationFor(baseline,checkpoint.Cursor));
                        if (tags is null || baseline.DocumentTotals != burst.Document.Totals ||
                            !CostSummaryOrigin.Matches(baseline,conn,image.ContractId)) return null;
                        var articles = retainedTotals ?? (capture?.Value is { } metadata ? SqlServerCostTotals.BuildTotalsFromMetadata(baseline, baseline.DocumentTotals, tags, metadata, ct) : coldTotals ? SqlServerCostTotals.BuildTotals(conn, image.ContractId, baseline,
                            baseline.DocumentTotals, tags, ct, tx, prior) : null);
                        return new { baseline, tags, articles, checkpoint, ordinarySales };
                    }, token);
                    if (!Current() || cold is not null && !ColdCurrent() || borrowedWarm is not null &&
                        (!SummaryCurrent() || !ReferenceEquals(borrowedWarm,_costSummaryData))) return;
                    if (read is null) { PendingCold(); return; }
                    tab.ColdSummary = source = read.baseline;
                    tab.ColdSummaryOrdinarySales=read.ordinarySales is {} sales ? (sales,read.checkpoint.Cursor) : null;
                    tab.ColdRules = read.tags;
                    if (coldSummary) tab.ColdSummaryRead = (read.checkpoint,coldVisit);
                    if (coldTotals)
                    {
                        tab.ColdTotalsRead = (read.checkpoint,coldVisit);
                        tab.ColdTotals = read.articles;
                    }
                }
                if (standalone && !ReferenceEquals(tab.AcceptedSummarySource,source))
                {
                    tab.SummaryAmounts=null;
                    tab.AcceptedSummarySource=source;
                }
                if (tab.SummaryAmounts is null)
                {
                    if (source is null) return;
                    var components = tab.Mode == "materials" || delta.HasMaterialFacts ? _materialsData : null;
                    var amounts = await Task.Run(() => delta.ProjectSummary(source, prior, token, components), token);
                    if (amounts is null || !Current() || cold is not null && !ColdCurrent() || !(SummaryCurrent() && ReferenceEquals(source, _costSummaryData) ||
                        TotalsCurrent() && (ReferenceEquals(source, _totalsPublishedRead?.Opening?.Data) ||
                            ownFinancial is not null && ReferenceEquals(ownFinancial,_totalsPublishedRead?.MixedFinancial) &&
                            ReferenceEquals(source,ownFinancial.Summary)) ||
                        ReferenceEquals(source, tab.ColdSummary) || companyCold is not null &&
                        ReferenceEquals(source,companyCold.Summary) && ReferenceEquals(companyCold,CompanyTotalsColdHeader(tab)))) return;
                    tab.SummaryAmounts = amounts;
                }
                var totals = tab.SummaryAmounts;
                if (totals.Data.DocumentTotals != image.Totals) return;
                if (coldSummary && cold is { Empty: true } && sumOptions is not null)
                {
                    var options = sumOptions;
                    var cache = CaptureSummaryPreparationCache() with { Amounts = totals };
                    var raw=RawSource(source);
                    var commands=raw is null ? null : burst.Accepted.Select(a=>a.Command).ToArray();
                    var projection = await Task.Run(() => PrepareSummaryProjection(totals.Data, options, token, cache,
                        rawSales:raw is not null && commands is not null ? SummaryRawForecastProjection(raw.Source,totals.Data,raw.Publication,raw.Cursor,commands,token) : null), token);
                    if (!ColdCurrent() || !cold.Empty) return;
                    if (source is null) return;
                    var before = ReferenceEquals(prior?.Data,source) ? prior! : await Task.Run(() => CostSummaryAmounts.PrepareSnapshot(source, token), token);
                    if (!ColdCurrent() || !cold.Empty) return;
                    undo.Push(() =>
                    {
                        if (!RestoreColdTiles()) return;
                        var a = before.Amounts;
                        SummaryFillTiles(a.MaterialCost, a.MaterialSell, a.WorkCost, a.WorkSell, source, a, false,
                            before.NoCost, source.Rows.Count, source.Rows.Count, publicationCurrent: RestoreColdTiles);
                    });
                    if (!PaintSummaryTileValues(projection.Result, projection.Missing, publicationCurrent: ColdCurrent)) return;
                    painted = await BindOpeningRows(cold.Grid, projection.Result.Rows, ColdCurrent, undo, mounted: MountCold, interacted: ColdInput) && cold.Painted;
                    if (painted) RestoreColdView();
                    return;
                }
                if (coldTotals && cold is { Empty: true } && tab.ColdTotals is { } originalTotals)
                {
                    var projected=delta.TotalsView(originalTotals,totals);
                    painted=await PaintAcceptedColdTotals(cold,originalTotals,projected,ColdCurrent,RestoreColdTiles,undo,MountCold,ColdInput);
                    if(painted)RestoreColdView();
                    return;
                }
                if (mode == "totals" && TotalsCurrent() && _costTotalsData is { } original)
                {
                    var projection=delta.TotalsView(original,totals);
                    painted=PaintWarmTotals(original,projection,OwnedTotalsRootsCurrent);
                    if (painted && RootSources(true,2) is {} warm && burst.Document.RoundRows==true && _doc.CompanyId is null &&
                        _totalsPublishedRead is {MixedFinancial:{HasExactClientBasis:true} financial,Original:{Locked.Value:false,StageGroup:false,LegalOwner:null} native} read &&
                        ReferenceEquals(financial.Cursor,read.Cursor) && native.ObjectId==_objectId &&
                        ReferenceEquals(native,_scopedTotalsGridOriginal) && _scopedFeedKinds is {} nativeKinds && read.EnabledKinds.SetEquals(nativeKinds) &&
                        read.EnabledKinds.Contains(SqlTotalsArticleCommand.FixtureKind) && warm.Roots.All(r=>financial.MatchesMixedRoot(r.Source.Source)) &&
                        ReferenceEquals(ownFinancial,financial) && ReferenceEquals(source,financial.Summary) && ReferenceEquals(_scopedIdentityCursor,burst.Cursor) &&
                        _scopedEstimateIdentity is {EstimateCells:true} tree && tree.Owner==_scopedStructureIdentity &&
                        tree.Owner.ContractId==_contractId && tree.Owner.ObjectId==_objectId && tree.Nonce==burst.Nonce &&
                        TotalsGrid is {} totalsGrid && _totalsShownData is {} confirmed && confirmed.SameTotals(original) &&
                        warm.Roots.All(r=>delta.Positions.TryGetValue(r.Input.Id,out var rootImage) && RootPaint(r.Input,r.Source,rootImage.After)) &&
                        SqlTotalsArticlePolicy.Articles.Any(a=>AcceptedMoneyImage.MatchesMixedMode(delta.Document,native,a) &&
                            PlainTotalsCell(SqlTotalsArticlePolicy.Column(a)) is {} cell &&
                            projection.MatchesShownArticle(cell.Key,cell.Column,native.Value(a))) &&
                        delta.WithVerifiedMixedRoot(financial,token) is {} verifiedRoot)
                    {
                        var visit=_totalsFeedVisit; var items=totalsGrid.ItemsSource;
                        bool Basis() => ReferenceEquals(read,_totalsPublishedRead) && ReferenceEquals(native,_scopedTotalsGridOriginal) &&
                            ReferenceEquals(original,_costTotalsData) && ReferenceEquals(confirmed,_totalsShownData) &&
                            ReferenceEquals(read.Cursor,_totalsPublishedCursor) && ReferenceEquals(burst.Cursor,_totalsFeedOwner) &&
                            ReferenceEquals(tree,_scopedEstimateIdentity) && tree.Owner==_scopedStructureIdentity &&
                            ReferenceEquals(warm.Cells,_scopedCells) && ReferenceEquals(burst.Cursor,_scopedIdentityCursor) &&
                            ReferenceEquals(burst.Document,_estimate) && _totalsRevision==_serverRevision &&
                            Same(_totalsFeedObserved) && Same(_scopedFeedCursor ?? burst.Cursor) && stillOwned() &&
                            warm.Roots.All(r=>delta.Positions.TryGetValue(r.Input.Id,out var pair) && r.Source.Source==pair.Before &&
                                RootPaint(r.Input,r.Source,pair.After)) &&
                            ReferenceEquals(totalsGrid,TotalsGrid) && ReferenceEquals(items,totalsGrid.ItemsSource);
                        tab.InputPrefix=new WarmTotalsRoot(warm.Roots,verifiedRoot,read,projection,warm.Cells,Basis,
                            ()=>Current() && Basis() && TotalsCurrent() && visit==_totalsFeedVisit);
                        SyncTotalsEditAvailability();
                    }
                }
                else if (mode == "summary" && SummaryCurrent() && _summaryAggregateBaseline is { } baselineView &&
                    ReferenceEquals(baselineView.AmountSnapshot, prior) &&
                    (_summaryMoneyDrafts.Count==0 || tab.ReverseSummary is not null && tab.WarmPairReturn?.Owner()==true) &&
                    SummaryGrid.ItemsSource is IEnumerable<SummaryRow> shown && !HasGridEdit(SummaryGrid))
                {
                    bool Owns() => Current() && SummaryCurrent() && ReferenceEquals(baselineView, _summaryAggregateBaseline) &&
                        ReferenceEquals(shown, SummaryGrid.ItemsSource);
                    if (delta.WorkUnitsOnly && prior is not null && ReferenceEquals(totals.Data.Rows,prior.Data.Rows) &&
                        ReferenceEquals(totals.Data.Extra,prior.Data.Extra))
                    {
                        // Only the contract SMR displayed on the tiles changed. The actual row
                        // totals and filtered/retail inputs stayed on their original snapshot.
                        if (!Owns() || HasGridEdit(SummaryGrid)) return;
                        undo.Push(() => { if (ReferenceEquals(baselineView,_summaryAggregateBaseline)) PaintSummaryTileValues(baselineView,_summaryMissingIndex); });
                        PaintSummaryTileValues(baselineView with {AmountSnapshot=totals},_summaryMissingIndex);
                        painted=Owns();
                        return;
                    }
                    var options = CaptureSummaryProjectionOptions();
                    var cache = CaptureSummaryPreparationCache() with { Amounts = totals };
                    var raw=RawSource(source);
                    var commands=raw is null ? null : burst.Accepted.Select(a=>a.Command).ToArray();
                    var projection = await Task.Run(() => PrepareSummaryProjection(totals.Data, options, token, cache,
                        rawSales:raw is not null && commands is not null ? SummaryRawForecastProjection(raw.Source,totals.Data,raw.Publication,raw.Cursor,commands,token) : null), token);
                    if (!Owns() || HasGridEdit(SummaryGrid) || !SameSummaryProjectionOptions(CaptureSummaryProjectionOptions(), options)) return;
                    if (delta.HasMaterialFacts)
                    {
                        painted=PaintAcceptedFactSummary(delta,baselineView,projection,options,Owns,undo);
                        return;
                    }
                    var labels = projection.Result.Rows.ToDictionary(SummaryRowSequence.Identity, StringComparer.Ordinal);
                    var touched = delta.AffectedSummaryIds.ToHashSet();
                    var targets = shown.Where(row => row.IsTotalRow || delta.HasArticles && row.Kind == "extra" || row.MemberIds.Any(touched.Contains)).ToArray();
                    if (targets.Any(row => !labels.ContainsKey(SummaryRowSequence.Identity(row)))) return;
                    var returning=tab.WarmPairReturn?.Owner()==true ? tab.ReverseSummary : null;
                    if(returning is not null && (!returning.Source() ||
                        !targets.Any(r=>ReferenceEquals(r,returning.Row)) ||
                        !SummarySaleLineMatches(labels[SummaryRowSequence.Identity(returning.Row)],
                            image.Rows[returning.Prefix.Source.Source.SortKey]))) return;
                    foreach (var row in targets)
                    {
                        if (!Owns()) return;
                        undo.Push(() => row.LinkMoney(null));
                        row.LinkMoney(labels[SummaryRowSequence.Identity(row)]);
                    }
                    if (!Owns()) return;
                    undo.Push(() =>
                    {
                        if (!ReferenceEquals(baselineView,_summaryAggregateBaseline)) return;
                        if(returning?.Source()==true)
                        {
                            PaintSummaryTileValues(returning.First.Result,returning.First.Missing);
                            PaintSummaryContractPreview(returning.Prefix.Image.Totals);
                        }
                        else PaintSummaryTileValues(baselineView,_summaryMissingIndex);
                    });
                    PaintSummaryTileValues(projection.Result, projection.Missing);
                    if(returning is not null || WarmPairThirdOwner(tab,mode))
                        PaintSummaryContractPreview(image.Totals);
                    painted = Owns();
                    if(painted && options.Mode=="kp" && ScopedSummaryUnfiltered && ReferenceEquals(prior?.Data,_costSummaryData) &&
                        RootSource(allowSale:true) is {} arrival && targets.FirstOrDefault(r=>r.IsPositionRow && r.PositionId==arrival.Input.Id) is
                            {MemberIds:[var root],IsWork:false,IsFact:false,HasKids:false} rowA && root==arrival.Input.Id && SummarySaleLineMatches(rowA,arrival.Source.Source) &&
                        SameSummarySalePeer(arrival.Source.Source,burst,_scopedSummaryNumbers,arrival.Cells))
                    {
                        var money=labels[SummaryRowSequence.Identity(rowA)];
                        var cells=_scopedSummaryNumbers; var suppliers=_scopedSummarySuppliers; var identity=_scopedEstimateIdentity;
                        var visit=_summaryFeedVisit; var filter=_summaryTransportFilterVersion;
                        bool Basis() => visit==_summaryFeedVisit && filter==_summaryTransportFilterVersion && ScopedSummaryUnfiltered && _summaryMode=="kp" &&
                            SummaryCurrent() && stillOwned() && OrdinaryEstimateMoneyOwner && ReferenceEquals(baselineView,_summaryAggregateBaseline) &&
                            ReferenceEquals(shown,SummaryGrid.ItemsSource) && ReferenceEquals(prior,_summaryPublishedAmounts) &&
                            ReferenceEquals(arrival.Cells,_scopedCells) && ReferenceEquals(identity,_scopedEstimateIdentity) &&
                            ReferenceEquals(cells,_scopedSummaryNumbers) && ReferenceEquals(suppliers,_scopedSummarySuppliers) &&
                            ReferenceEquals(burst.Document,_estimate) && ReferenceEquals(tab.Grid.ItemsSource,tab.Rows) && Same(_scopedFeedCursor ?? burst.Cursor);
                        tab.InputPrefix=new WarmSummaryRoot(arrival.Input,arrival.Source,Basis,()=>Current() && _summaryMoneyDrafts.Count==0 &&
                            ReferenceEquals(rowA.ShownMoney.Value,money) && rowA.PreviewQtyText==money.QtyText &&
                            rowA.PreviewSalePriceText==money.PriceUnitText,rowA,money,image,totals);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(tab.Display, lease) && (!painted || !Current() || cold is not null && !cold.Painted))
                tab.RetireSharedPrice();
        }
    }
}
