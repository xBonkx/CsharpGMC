using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record CrossNoteOffer(AcceptedCellTab Tab,ScopedCellInput First,
        SqlEstimateIdentityOriginal Identity,SqlEstimateIdentityCommand.IndependentRootInput Native,Func<bool> Owner,Func<bool> FirstCurrent,
        Func<bool>? MaterialNoteReturn=null, KpUnitOrigin? UnitOrigin=null, SqlEstimateIdentityCommand.IndependentRootInput.Prefix? AcceptedPrefix=null);
    private sealed record KpUnitOrigin(SqlEstimateIdentityCommand.IndependentRootInput Native,EditableEstimateRow Row,
        MaterialsRow Peer,string Before,string After,Func<bool> Current)
    {
        internal Func<bool>? MirrorCurrent {get;set;}
        internal bool PaintCurrent()=>Current() && Row.Unit==After && MirrorCurrent?.Invoke()==true;
    }
    private sealed record CrossNoteAdmission(CrossNoteOffer Offer,long Position,string Field,SqlNoteWriteBaseline? Note,
        SqlScopedNumericCell? Number,Func<bool> Current);
    private sealed record CrossNoteSeries(CrossNoteOffer Origin,SqlEstimateIdentityCommand.IndependentRootInput Target,
        (long Estimate,long Materials,long Summary)? EstimateNoteVisit=null);

    // An actual unit command may have no monetary operand. Prove only the
    // exact ordinary KP -> warm Materials root, with unchanged kind/area and
    // the same native source on both tabs. Catalog assignment remains the
    // actual native identity writer's responsibility; never invent its new ID.
    private KpUnitOrigin? CaptureKpUnitOrigin(AcceptedCellTab tab,ScopedCellInput first,SqlEstimateIdentityOriginal identity,ScopedCells kp)
    {
        var burst=tab.Burst;
        if(tab.Mode!="estimate" || _visibleEstimateMode!="estimate" || first.Field!="unit" || burst.CostTabOwner is not null ||
            !PreparedGroupMoneyReady || !OrdinaryEstimateMoneyOwner || _doc.CompanyId is not null || !SharedSaleLayout ||
            _materialsMode!="kp" || _materialsSort!="kp" || ExportFilter() is not {NoCost:false,NoPrice:false,SystemId:null} filter ||
            !string.IsNullOrWhiteSpace(filter.Query) || _costTabPreviews.Count!=0 || _materialsSalePreviews.Count!=0 ||
            first.Command.Adapter is not SqlEstimateIdentityCommand {IsCostTabRootText:false} writer ||
            !writer.MatchesOrdinaryTextQueueOriginal(identity,first.Id,"unit") ||
            first.Command.Intent.Changes is not [{Target:{Entity:SqlWriteEntity.Position,Field:"unit",Id:var id},Expected.Value:string before,Desired.Value:string after}] ||
            id!=first.Id || id is <=0 or >int.MaxValue || string.IsNullOrWhiteSpace(after) || before==after ||
            identity.Rows.GetValueOrDefault(id) is not {Parent:null,StageSource:null,SourceOwner:null,Outside:not true} original ||
            !original.Unit.Equals(SqlWriteValue.From(before)) || original.Manual.Value is not null ||
            SqlEstimateIdentityCommand.IndependentRootInput.Capture(identity,first.Command,id) is not {} native || !native.IsIdentity ||
            tab.Row is not EditableEstimateRow row || row.Id!=id || row.IsVirtual || row.IsGroup || row.IsSystem || row.IsSub || row.IsAreaSummary || row.OutOfKp ||
            row.Source is not {} source || row.Name!=source.Name || source.Unit!=before || row.Unit!=before&&row.Unit!=after ||
            EstimateStatistics.IsWorkName(source.Name) || source.NativeReadValues is null ||
            Area.AutoArea(source.Name,before).Value is not null || Area.AutoArea(source.Name,after).Value is not null ||
            !HasPublishedIndependentLeaf(id,burst.Cursor,burst.Nonce) || !CanProjectIndependentLeaf(source,"qty",kp) ||
            _rowViewIndex is not {} index || !ReferenceEquals(index.MountedPosition(row.Id),row) ||
            _materialsById.GetValueOrDefault(id) is not {} material || material.NativeReadValues is null ||
            !SameWarmMaterialPlanNative(burst,source,material) || MaterialsGrid is not {ItemsSource:{} items} grid)return null;
        var built=_materialsBuilt;
        if(_materialsKpRowIndex?.Matches(built)!=true)_materialsKpRowIndex=new MaterialsKpRowIndex(built);
        var costIndex=_materialsKpRowIndex;
        if(costIndex.Position(id) is not {IsGroup:false,IsSub:false,IsSystemHeader:false,HasChildren:false,HasFact:false} peer ||
            !ReferenceEquals(peer.Source,material) || peer.Unit!=before || !grid.Items.Contains(peer))return null;
        bool Current()=>ReferenceEquals(burst,_scopedCellBurst) && ReferenceEquals(burst.Document,_estimate) && ReferenceEquals(burst.Cursor,_scopedCursor) &&
            ReferenceEquals(kp,_scopedCells) && ReferenceEquals(identity,_scopedEstimateIdentity) && ReferenceEquals(burst.Cursor,_scopedIdentityCursor) &&
            OrdinaryEstimateMoneyOwner && SharedSaleLayout && _doc.CompanyId is null && !_serverConflict && _scopedUnresolved is null && _saveError is null &&
            _materialsMode=="kp" && _materialsSort=="kp" && filter==ExportFilter() && ReferenceEquals(index,_rowViewIndex) && ReferenceEquals(index.Rows,_rows) &&
            ReferenceEquals(index.MountedPosition(row.Id),row) && ReferenceEquals(row.Source,source) && row.Name==source.Name && (row.Unit==before||row.Unit==after) &&
            ReferenceEquals(material,_materialsById.GetValueOrDefault(id)) && ReferenceEquals(peer.Source,material) && ReferenceEquals(built,_materialsBuilt) &&
            ReferenceEquals(costIndex,_materialsKpRowIndex) && ReferenceEquals(costIndex.Position(id),peer) && ReferenceEquals(items,grid.ItemsSource) &&
            SameWarmMaterialPlanNative(burst,source,material);
        return new(native,row,peer,before,after,Current);
    }

    private Action<PendingCellOutcome>? BeginCrossUnitMirror(KpUnitOrigin unit)
    {
        if(!unit.Current() || IdentityUnitPreviews.TryGetValue(unit.Peer,out var prior) && _costTabPreviews.ContainsKey(prior))return null;
        var settle=BeginCostTabIdentityPreview(unit.Peer,"unit",unit.After);
        if(!IdentityUnitPreviews.TryGetValue(unit.Peer,out var slot) || _costTabPreviews.GetValueOrDefault(slot) is not {} token ||
            !ReferenceEquals(token.Row,unit.Peer) || token.Edit.Text!=unit.After)
        { settle(PendingCellOutcome.Rejected);return null; }
        unit.MirrorCurrent=()=>ReferenceEquals(_costTabPreviews.GetValueOrDefault(slot),token) &&
            (slot.OwnsPaint(token.Edit,false)||slot.OwnsPaint(token.Edit,true)) && unit.Peer.PreviewIdentityUnit==unit.After;
        // Unknown A is never presented as a verified new unit on a sibling.
        return outcome=>settle(outcome==PendingCellOutcome.Uncertain?PendingCellOutcome.Rejected:outcome);
    }

    // One exact native ordinary root may lend a distinct-root editor on a
    // warm page. A note owns no contractual operand; numeric+numeric retains
    // the existing monetary pair route. The real origin proof stays frozen.
    private void ArmCrossTabNotes(AcceptedCellTab tab)
    {
        var burst=tab.Burst;
        if(burst.CrossNotesJoined){ArmJoinedCrossTabNotes(tab);ArmWarmMaterialNoteReturn(tab);return;}
        if(tab.CrossNote is not null || !ReferenceEquals(tab,NavigableCellTab) ||
            tab.Mode is not ("estimate" or "materials" or "summary") || burst.Accepted is not [var first] ||
            !OrdinaryEstimateMoneyOwner || _doc.CompanyId is not null || !SharedSaleLayout ||
            _materialsMode!="kp" || _materialsKpContract!=_contractId || _materialsData is not {Locked:false} data ||
            !ReferenceEquals(data,_materialsKpPublished) || _materialsById.Count!=data.Positions.Count ||
            _scopedMaterialsCursor is not {} materialCursor || !materialCursor.IsSameCompletedCheckpoint(burst.Cursor) ||
            !ReferenceEquals(materialCursor,_materialsFeedBasis) || _materialsFeedObserved?.IsSameCompletedCheckpoint(burst.Cursor)!=true ||
            (_scopedFeedCursor??burst.Cursor).IsSameCompletedCheckpoint(burst.Cursor)!=true ||
            _scopedCells is not {} kp || _scopedMaterialsCells is not {} materials || _scopedEstimateIdentity is not {EstimateCells:true} identity ||
            !ReferenceEquals(_scopedIdentityCursor,burst.Cursor) || identity.Owner.CompanyId is not null ||
            _scopedFeedKinds is not {} kinds || _materialsFeedKinds is not {} costKinds || !costKinds.SetEquals(kinds) ||
            !kinds.Contains(SqlSchema32NoteCommand.CommandKind) || _rowViewIndex is not {} index || !ReferenceEquals(index.Rows,_rows))return;
        var unit=first.Field=="unit"?CaptureKpUnitOrigin(tab,first,identity,kp):null;
        var baseline=first.Field==OrdinaryRootNoteField(tab.Mode)?MixedRootNote(tab.Mode,first.Id):null;
        var number=first.Field is ("qty" or "price" or "purchase_price" or "work_price")?MixedRootNumber(tab.Mode,first.Id,first.Field):null;
        if(unit is null && (baseline is not null && (first.Command.Adapter is not SqlSchema32NoteCommand note ||
            !(tab.Mode=="estimate"?note.IsDirectEstimateTextReadback:note.IsSingleMaterialNote)) ||
            baseline is null && (number is not {FormulaEvidence.Value:null} || first.PricePreview is null || !DirectInput(first.Command) ||
                first.Command.Adapter is not SqlPurchasePriceKeyCommand || first.Field=="work_price" && tab.Mode!="estimate")))return;
        if((unit?.Native??SqlEstimateIdentityCommand.IndependentRootInput.Capture(identity,first.Command,first.Id,number,baseline)) is not {} native)return;
        bool Numeric()=>number is not null;
        bool EstimateMoneyCurrent()=>Numeric() && tab.Mode=="estimate" ? burst.CanProjectEstimateMoney && HasMixedRootDraft(first,allowWaiting:true) : PreparedGroupMoneyReady;
        if(!EstimateMoneyCurrent())return;
        // If the existing aggregate worker already armed this actual first
        // numeric origin, reuse its visit lease; never replace it with a new one.
        var existingOwner=Numeric()?tab.Mode=="materials"?tab.MaterialsOriginReturn:tab.Mode=="summary"?tab.SummaryOriginReturn:null:null;
        if(tab.BeginOwnMove is not null && existingOwner?.Invoke()!=true)return;
        var estimateRows=EstimateGrid.ItemsSource;var materialRows=MaterialsGrid.ItemsSource;
        var load=_materialsLoadVersion;var order=_materialsOrderVersion;var session=_scopedSession;
        var materialIndex=_materialsById;
        var desired=first.Command.Intent.Changes.FirstOrDefault(c=>c.Target.Field==first.Field)?.Desired.Value as string??"";
        decimal amount=0;
        if(Numeric())
        {
            var change=first.Command.Intent.Changes.SingleOrDefault(c=>c.Target.Id==first.Id && c.Target.Field==first.Field);
            if(change?.Desired.Value is not double raw || !double.IsFinite(raw) || raw<0 || raw>(double)GmcSmeta.Core.NumberText.MaxNumber ||
                !number!.Value.Equals(change.Expected) || first.Id is <=0 or >int.MaxValue || index.MountedPosition((int)first.Id) is not {} parent ||
                !HasPublishedIndependentLeaf(first.Id,burst.Cursor,burst.Nonce) ||
                !CanProjectIndependentLeaf(parent.Source,first.Field=="purchase_price"?"price":first.Field,kp))return;
            amount=GmcSmeta.Core.Money.FromDouble(raw);
        }
        // All actual slots except the one proved note remain absent. A new
        // unrelated paint cannot extend the numerical origin's display lease.
        bool OwnNoteTail()=>burst.CrossNoteSeries is {} pair && ReferenceEquals(pair.Origin.First,first) &&
            pair.Target.Command.Adapter is SqlSchema32NoteCommand && ReferenceEquals(ExactCrossNoteMoneyTail(burst),first.Command);
        bool MaterialTargetNoteOnly()=>_materialsSalePreviews.Count==0 || OwnNoteTail() &&
            burst.Accepted is [_,var tail] && tail.Field=="cost_note" && _materialsSalePreviews.Count==1 &&
            _materialsSalePreviews.Single() is {Key.Row.PositionId:var position,Value:{Financial:false,Uncertain:false}} && position==tail.Id;
        bool QuantityPaint(object row,string text)=>QuantityPreviews.TryGetValue(row,out var slot) &&
            _costTabPreviews.GetValueOrDefault(slot) is {} token && ReferenceEquals(token.Row,row) &&
            ReferenceEquals(slot.Current,token.Edit) && token.Edit.Text==text && (slot.OwnsPaint(token.Edit,false)||slot.OwnsPaint(token.Edit,true));
        Func<bool> origin;Func<bool> paint;Func<bool>? retainedMaterialNote=null;
        if(tab.Mode=="estimate")
        {
            if(tab.Row is not EditableEstimateRow row || row.Id!=first.Id || !ReferenceEquals(index.MountedPosition(row.Id),row) ||
                row.IsVirtual || row.IsGroup || row.IsSystem || row.IsSub || row.IsAreaSummary || row.OutOfKp || !MaterialTargetNoteOnly())return;
            var source=row.Source;
            origin=()=>ReferenceEquals(index.MountedPosition(row.Id),row) && ReferenceEquals(row.Source,source) && MaterialTargetNoteOnly() &&
                (unit is null || unit.Current());
            paint=()=>unit is not null?unit.PaintCurrent():Numeric()?row.OwnsRootNumberPreview(first.Field,amount):string.Equals(row.Note,desired,StringComparison.Ordinal);
        }
        else if(tab.Mode=="materials")
        {
            if(tab.Row is not MaterialsRow row || row.PositionId!=first.Id || row.Source is not {ParentId:null,NativeProcurementId:null,Fact:null,Work:false,IsAreaSummary:false} source ||
                row.IsGroup || row.IsSub || row.IsSystemHeader || row.HasChildren || row.HasFact ||
                !materialIndex.TryGetValue(first.Id,out var own) || !ReferenceEquals(own,source) || _materialsSalePreviews.Count!=1 ||
                first.PricePreview is null)return;
            var scalar=first.Field=="price"?(MaterialDisplayCell?)MaterialDisplayCell.Sale:first.Field=="purchase_price"?MaterialDisplayCell.Cost:null;
            if(!_materialsSalePreviews.TryGetValue((row,scalar),out var token) || token.Financial!=Numeric() || token.Uncertain)return;
            origin=()=>ReferenceEquals(row.Source,source) && materialIndex.TryGetValue(first.Id,out var shown) && ReferenceEquals(shown,source) &&
                _materialsSalePreviews.Count==1 && ReferenceEquals(token,_materialsSalePreviews.GetValueOrDefault((row,scalar))) && !token.Uncertain;
            if(Numeric())
            {
                if(index.MountedPosition((int)first.Id) is not {} parent || !SameWarmMaterialPlanNative(burst,parent.Source,source))return;
                paint=()=>CurrentMaterialMoneyPair(token,row,first,out _,out var after,displayOnly:true) && (first.Field switch
                {
                    "qty"=>after.Qty==amount && QuantityPaint(row,GmcSmeta.Core.NumberText.QtyText(amount)),
                    "price"=>after.Price==amount && row.OwnsLiteralPriceToken(MaterialDisplayCell.Sale,token.Token,token.SettledAfter!=long.MaxValue),
                    "purchase_price"=>after.Plan==amount && row.OwnsLiteralPriceToken(MaterialDisplayCell.Cost,token.Token,token.SettledAfter!=long.MaxValue),
                    _=>false
                });
            }
            else
            {
                paint=()=>row.OwnsLiteralNoteToken(token.Token,token.SettledAfter!=long.MaxValue) && string.Equals(row.PendingNoteText,desired,StringComparison.Ordinal);
                // A sole nonfinancial note owns no amount. Retain its exact
                // source/token for the independent numeric destination's
                // eventual return, not as permission for another writer.
                var filter=ExportFilter();var built=_materialsBuilt;var sort=_materialsSort;
                if(first.Field=="cost_note" && first.Command.Adapter is SqlSchema32NoteCommand {IsSingleMaterialNote:true} &&
                    token is {Financial:false,Uncertain:false,SupersededFinancial:false} && ReferenceEquals(token.Snapshot,data) &&
                    token.Visit==_materialsFeedVisit && sort=="kp" &&
                    filter is {NoCost:false,NoPrice:false,SystemId:null} && string.IsNullOrWhiteSpace(filter.Query) &&
                    MaterialsView?.MatContractPreview.Visibility==System.Windows.Visibility.Collapsed)
                    retainedMaterialNote=()=>ReferenceEquals(built,_materialsBuilt) && sort==_materialsSort && filter==ExportFilter() &&
                        ReferenceEquals(token.Snapshot,data) && !token.Financial && !token.Uncertain && !token.SupersededFinancial &&
                        origin() && paint();
            }
        }
        else
        {
            if(!Numeric() || !MaterialTargetNoteOnly() || _summaryMode!="kp" || !ScopedSummaryUnfiltered || _summaryReadOnlyShape ||
                _costSummaryData is not {} summary || _summaryAggregateBaseline is not {} aggregate || !ReferenceEquals(aggregate.AmountSnapshot.Data,summary) ||
                _scopedSummaryNumbers is not {} numbers || _scopedSummaryCursor is not {} cursor || !cursor.IsSameCompletedCheckpoint(burst.Cursor) ||
                _summaryFeedObserved?.IsSameCompletedCheckpoint(burst.Cursor)!=true || _summaryFeedKinds?.SetEquals(kinds)!=true ||
                !ReferenceEquals(_scopedSummaryOwner,burst.Cursor) || _summaryMoneyDrafts.Count!=1 ||
                _summaryMoneyDrafts.GetValueOrDefault(first.Command.Intent.OperationId) is not {Complete:true} draft ||
                !ReferenceEquals(draft.Inputs,first.Command.Intent.Changes) || draft.Rows.Count!=1 ||
                !(first.Field=="purchase_price"?draft.FixedDocument:ReferenceEquals(draft.RootWriter,first.Command)) ||
                draft.Rows.GetValueOrDefault(first.Id) is not {ProcurementIdentityKnown:true,NativeProcurementId:null,FactPrice:null,Fact:false,Kids:false,Work:false} post ||
                tab.Row is not SummaryRow {Kind:"pos",IsTransport:false,IsWork:false,IsFact:false,HasKids:false,SupplierGroupKey:null,MemberIds:[var member]} row ||
                member!=first.Id || row.PositionId!=first.Id || index.MountedPosition((int)first.Id) is not {} parent ||
                !SameSummarySalePeer(parent.Source,burst,numbers,kp) || !SummarySaleLineMatches(row,parent.Source) ||
                !CostRowPreview.TryGetUniqueById(summary.Rows,first.Id,SqlServerCostSummary.PreviewRowId,out var before) ||
                before is not {ProcurementIdentityKnown:true,NativeProcurementId:null,NativeReadValues:not null,NativeCostValues:not null,Fact:false,Kids:false,Work:false} ||
                !before.MatchesNativeNumber(first.Field,number!.Value))return;
            var suppliers=_scopedSummarySuppliers;var summaryRows=SummaryGrid.ItemsSource;var filter=_summaryTransportFilterVersion;var version=_summaryDraftGeneration;
            var summaryKinds=_summaryFeedKinds;var summaryLoad=_summaryLoadVersion;
            origin=()=>_summaryMode=="kp" && ScopedSummaryUnfiltered && !_summaryLoading && !_summaryBusy && !_summarySearchDirty &&
                _summaryDeferredRows is null && filter==_summaryTransportFilterVersion && version==_summaryDraftGeneration && summaryLoad==_summaryLoadVersion &&
                ReferenceEquals(summaryRows,SummaryGrid.ItemsSource) && ReferenceEquals(summary,_costSummaryData) && ReferenceEquals(aggregate,_summaryAggregateBaseline) &&
                ReferenceEquals(suppliers,_scopedSummarySuppliers) && ReferenceEquals(numbers,_scopedSummaryNumbers) && ReferenceEquals(cursor,_scopedSummaryCursor) &&
                ReferenceEquals(summaryKinds,_summaryFeedKinds) && _summaryFeedObserved?.IsSameCompletedCheckpoint(burst.Cursor)==true &&
                _summaryMoneyDrafts.Count==1 && ReferenceEquals(draft,_summaryMoneyDrafts.GetValueOrDefault(first.Command.Intent.OperationId)) &&
                ReferenceEquals(post,draft.Rows.GetValueOrDefault(first.Id)) && MaterialTargetNoteOnly();
            if(first.Field=="qty")
            {
                if(!QuantityPreviews.TryGetValue(row,out var slot) || _costTabPreviews.GetValueOrDefault(slot) is not {} token ||
                    !SummaryQuantityMoney.TryGetValue(token.Edit,out var money))return;
                paint=()=>post.Qty==amount && QuantityPaint(row,GmcSmeta.Core.NumberText.QtyText(amount)) && ReferenceEquals(row.ShownMoney.Value,money.Value);
            }
            else
            {
                var sale=first.Field=="price";
                if(!ReferenceEquals(draft.PriceOwner,row) || row.DisplayedPrice(sale) is not {} edit)return;
                paint=()=>(sale?post.UPrice==amount:post.Plan==amount && post.UCost==amount) &&
                    ReferenceEquals(edit,row.DisplayedPrice(sale)) && (row.OwnsSalePaint(edit,false)||row.OwnsSalePaint(edit,true));
            }
        }
        bool OwnerCurrent()=>session==_scopedSession && OrdinaryEstimateMoneyOwner && SharedSaleLayout;
        bool FrozenSource()=>ReferenceEquals(kp,_scopedCells) && ReferenceEquals(materials,_scopedMaterialsCells) && ReferenceEquals(identity,_scopedEstimateIdentity) &&
            ReferenceEquals(burst.Cursor,_scopedIdentityCursor) && ReferenceEquals(data,_materialsData) && ReferenceEquals(data,_materialsKpPublished) &&
            ReferenceEquals(materialIndex,_materialsById) && ReferenceEquals(index,_rowViewIndex) && ReferenceEquals(index.Rows,_rows) &&
            ReferenceEquals(estimateRows,EstimateGrid.ItemsSource) && ReferenceEquals(materialRows,MaterialsGrid.ItemsSource) &&
            ReferenceEquals(materialCursor,_scopedMaterialsCursor) && ReferenceEquals(materialCursor,_materialsFeedBasis) &&
            _materialsFeedObserved?.IsSameCompletedCheckpoint(burst.Cursor)==true && (_scopedFeedCursor??burst.Cursor).IsSameCompletedCheckpoint(burst.Cursor) &&
            ReferenceEquals(kinds,_scopedFeedKinds) && ReferenceEquals(costKinds,_materialsFeedKinds) && _materialsMode=="kp" &&
            load==_materialsLoadVersion && order==_materialsOrderVersion && !_materialsLoading && !_materialsBusy && !_materialsSearchDirty &&
            !_materialsFilterDeferred && !_materialsProjection.IsPending && !_materialsViewProjection.IsPending && !_materialsSearchProjection.IsPending &&
            _materialsRevision==_serverRevision && _publishedEstimateRevision==_serverRevision;
        // An identity mirror is installed only after the actual FIFO slot and
        // visit owner exist. No editor offer is published during that setup.
        bool armingUnit=unit is not null;
        bool Stable()=>ReferenceEquals(tab,NavigableCellTab) && (burst.Accepted is [var current] && ReferenceEquals(current,first) || OwnNoteTail()) &&
            PendingOrConfirmedPrice(first) && OwnerCurrent() && EstimateMoneyCurrent() && FrozenSource() &&
            (unit is not null?unit.Current()&&(armingUnit||unit.MirrorCurrent?.Invoke()==true):
             Numeric()?ReferenceEquals(number,MixedRootNumber(tab.Mode,first.Id,first.Field)):ReferenceEquals(baseline,MixedRootNote(tab.Mode,first.Id))) && origin();
        var summaryNumbers=_scopedSummaryNumbers;var seenSummaryCursor=_scopedSummaryCursor;var seenSummaryKinds=_summaryFeedKinds;
        WarmThirdCost? third=null;
        if(unit is null && !Numeric() && summaryNumbers is not null && seenSummaryCursor?.IsSameCompletedCheckpoint(burst.Cursor)==true &&
            _summaryFeedObserved?.IsSameCompletedCheckpoint(burst.Cursor)==true && seenSummaryKinds?.SetEquals(kinds)==true &&
            first.Id is >0 and <=int.MaxValue && index.MountedPosition((int)first.Id) is {} parentForSummary &&
            SummaryView is { } summaryView)
        {
            // The optional third page is lazy. A cold/nonexistent Summary
            // cannot revoke the already exact KP/Materials pair and must not
            // mount another tab or launch its SQL just to acquire this lease.
            var seenSummaryGrid=summaryView.SummaryGrid;
            var seenSummaryRows=seenSummaryGrid.ItemsSource;var seenSummaryLoad=_summaryLoadVersion;
            third=CaptureWarmThirdSummary(burst,parentForSummary.Source,kp,summaryNumbers,()=>Stable() &&
                ReferenceEquals(summaryNumbers,_scopedSummaryNumbers) && ReferenceEquals(seenSummaryCursor,_scopedSummaryCursor) &&
                ReferenceEquals(seenSummaryKinds,_summaryFeedKinds) && _summaryFeedObserved?.IsSameCompletedCheckpoint(burst.Cursor)==true &&
                ReferenceEquals(summaryView,SummaryView) && ReferenceEquals(seenSummaryRows,seenSummaryGrid.ItemsSource) && seenSummaryLoad==_summaryLoadVersion);
        }
        var owner=existingOwner??ArmAcceptedCostVisits(tab,tab.Mode=="summary"?"summary":"materials",Stable,third,allCostPages:tab.Mode=="summary");
        if(owner is null)return;
        if(unit is not null)
        {
            var settle=BeginCrossUnitMirror(unit);
            armingUnit=false;
            if(settle is null || !owner())
            {
                settle?.Invoke(PendingCellOutcome.Rejected);
                tab.BeginOwnMove=null;return;
            }
            // Mirror is part of the actual first slot's outcome, not a second
            // edit. Keep the original estimate rollback as well.
            first.PricePreview+=settle;
        }
        if(Numeric() && tab.Mode=="materials")tab.MaterialsOriginReturn=owner;
        if(Numeric() && tab.Mode=="summary")tab.SummaryOriginReturn=owner;
        bool FirstReceiptCurrent()=>!first.Completion.IsCompleted ? first.ConfirmedReceipt is null :
            OwnCellReceipt(burst,first) && native.Confirmed(first.Completion.Result.ScopedResult,_scopedSession);
        bool FirstCurrent()=>owner() && Stable() && paint() && FirstReceiptCurrent();
        bool MaterialNoteReturn()=>retainedMaterialNote is not null && OwnerCurrent() && _doc.CompanyId is null && FrozenSource() &&
            ReferenceEquals(baseline,MixedRootNote("materials",first.Id)) && PendingOrConfirmedPrice(first) &&
            FirstReceiptCurrent() && retainedMaterialNote();
        tab.CrossNote=new(tab,first,identity,native,owner,FirstCurrent,retainedMaterialNote is null?null:MaterialNoteReturn,unit);
    }

    // Only the actual already admitted two-ticket native pair can acquire a
    // return display visit. A's old tab/admission is retired; B owns the
    // actual canonical estimate result through the existing common visit.
    private void ArmJoinedCrossTabNotes(AcceptedCellTab tab)
    {
        var burst=tab.Burst;
        if(tab.Mode!="materials" || tab.CrossNote is not null || !ReferenceEquals(tab,NavigableCellTab) ||
            !CrossNoteMaterialsPrefix(burst) || burst.SupersededOwnRead is not null || !PreparedGroupMoneyReady || !SharedSaleLayout ||
            KpMaterialNoteSeries(burst) is not {} pair || CurrentKpMaterialNotePrefix(burst) is not {} prefix ||
            burst.Accepted.Skip(1).Any(a=>a.Field!="cost_note" || a.Command.Adapter is not SqlSchema32NoteCommand {IsSingleMaterialNote:true}) ||
            _materialsMode!="kp" || _materialsSort!="kp" || _materialsData is not {Locked:false} data || !ReferenceEquals(data,_materialsKpPublished) ||
            _materialsKpContract!=_contractId || _materialsById.Count!=data.Positions.Count || _materialsSalePreviews.Count!=burst.Accepted.Count-1 ||
            _materialsAggregatePainted || _materialsAggregateQueued || _scopedCells is not {} kp || _scopedMaterialsCells is not {} cells ||
            _scopedMaterialsCursor is not {} materialCursor || !ReferenceEquals(materialCursor,_materialsFeedBasis) || !materialCursor.IsSameCompletedCheckpoint(burst.Cursor) ||
            _materialsFeedObserved?.IsSameCompletedCheckpoint(burst.Cursor)!=true || _scopedFeedKinds is not {} kinds || _materialsFeedKinds?.SetEquals(kinds)!=true ||
            !kinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind) || _rowViewIndex is not {} index || !ReferenceEquals(index.Rows,_rows) ||
            pair.Origin.Tab.Row is not EditableEstimateRow root || root.Id!=pair.Origin.First.Id || !ReferenceEquals(index.MountedPosition(root.Id),root))return;
        var notes=burst.Accepted.Skip(1).ToDictionary(a=>a.Id);
        var paints=_materialsSalePreviews.Select(p=>(p.Key,p.Value,Source:p.Key.Row.Source)).ToArray();
        var rootSource=root.Source;var indexRows=EstimateGrid.ItemsSource;var materialRows=MaterialsGrid.ItemsSource;
        var built=_materialsBuilt;var materialIndex=_materialsById;var order=_materialsOrderVersion;var load=_materialsLoadVersion;var visit=_materialsFeedVisit;
        var filter=ExportFilter();var materialKinds=_materialsFeedKinds;
        var rootText=(string?)pair.Origin.First.Command.Intent.Changes[0].Desired.Value??"";
        bool Paints()=>_materialsSalePreviews.Count==paints.Length && paints.All(p=>
            p.Key.Scalar is null && p.Source is {ParentId:null,NativeProcurementId:null,Fact:null,Work:false,IsAreaSummary:false} &&
            p.Value is {Financial:false,Uncertain:false,SupersededFinancial:false} && p.Value.Visit==visit && ReferenceEquals(p.Value.Snapshot,data) &&
            ReferenceEquals(p.Value,_materialsSalePreviews.GetValueOrDefault(p.Key)) && ReferenceEquals(p.Source,p.Key.Row.Source) &&
            ReferenceEquals(p.Source,materialIndex.GetValueOrDefault(p.Key.Row.PositionId)) && GridSelectionScope.IsCurrentRow(MaterialsGrid,p.Key.Row) &&
            notes.TryGetValue(p.Key.Row.PositionId,out var input) && input.Command.Intent.Changes is [var change] &&
            p.Source.CostNote==((string?)change.Expected.Value??"") && p.Key.Row.OwnsLiteralNoteToken(p.Value.Token,p.Value.SettledAfter!=long.MaxValue) &&
            p.Key.Row.PendingNoteText==((string?)change.Desired.Value??""));
        bool Stable()=>ReferenceEquals(tab,NavigableCellTab) && ReferenceEquals(prefix,CurrentKpMaterialNotePrefix(burst)) &&
            PreparedGroupMoneyReady && SharedSaleLayout && ReferenceEquals(kp,_scopedCells) && ReferenceEquals(cells,_scopedMaterialsCells) &&
            ReferenceEquals(index,_rowViewIndex) && ReferenceEquals(index.Rows,_rows) && ReferenceEquals(index.MountedPosition(root.Id),root) &&
            ReferenceEquals(rootSource,root.Source) && root.Note==rootText && ReferenceEquals(indexRows,EstimateGrid.ItemsSource) &&
            ReferenceEquals(materialRows,MaterialsGrid.ItemsSource) && ReferenceEquals(data,_materialsData) && ReferenceEquals(data,_materialsKpPublished) &&
            ReferenceEquals(materialIndex,_materialsById) && ReferenceEquals(built,_materialsBuilt) && ReferenceEquals(materialCursor,_scopedMaterialsCursor) &&
            ReferenceEquals(materialCursor,_materialsFeedBasis) && _materialsFeedObserved?.IsSameCompletedCheckpoint(burst.Cursor)==true &&
            (_scopedFeedCursor??burst.Cursor).IsSameCompletedCheckpoint(burst.Cursor) && ReferenceEquals(kinds,_scopedFeedKinds) &&
            ReferenceEquals(materialKinds,_materialsFeedKinds) && _materialsMode=="kp" && _materialsSort=="kp" && filter==ExportFilter() &&
            load==_materialsLoadVersion && order==_materialsOrderVersion && !_materialsLoading && !_materialsBusy && !_materialsSearchDirty &&
            !_materialsFilterDeferred && !_materialsProjection.IsPending && !_materialsViewProjection.IsPending && !_materialsSearchProjection.IsPending &&
            _materialsRevision==_serverRevision && _publishedEstimateRevision==_serverRevision && !_materialsAggregatePainted && !_materialsAggregateQueued && Paints();
        if(!paints.Any(p=>p.Key.Row.PositionId==burst.Accepted[^1].Id && ReferenceEquals(p.Key.Row,tab.Row)) || !Stable())return;
        WarmThirdCost? third=null;
        if(SummaryView is {} summaryView && _scopedSummaryNumbers is {} numbers && _scopedSummaryCursor is {} summaryCursor &&
            summaryCursor.IsSameCompletedCheckpoint(burst.Cursor) && ReferenceEquals(summaryCursor,_summaryFeedBasis) &&
            _summaryFeedObserved?.IsSameCompletedCheckpoint(burst.Cursor)==true && _summaryFeedKinds?.SetEquals(kinds)==true)
        {
            var summaryGrid=summaryView.SummaryGrid;var summaryRows=summaryGrid.ItemsSource;var summaryLoad=_summaryLoadVersion;var summaryKinds=_summaryFeedKinds;
            if(summaryRows is not null)third=CaptureWarmThirdSummary(burst,rootSource,kp,numbers,()=>Stable() &&
                ReferenceEquals(summaryView,SummaryView) && ReferenceEquals(summaryRows,summaryGrid.ItemsSource) && summaryLoad==_summaryLoadVersion &&
                ReferenceEquals(numbers,_scopedSummaryNumbers) && ReferenceEquals(summaryCursor,_scopedSummaryCursor) && ReferenceEquals(summaryCursor,_summaryFeedBasis) &&
                ReferenceEquals(summaryKinds,_summaryFeedKinds) && _summaryFeedObserved?.IsSameCompletedCheckpoint(burst.Cursor)==true);
        }
        if(ArmAcceptedCostVisits(tab,"materials",Stable,third) is not {} owner)return;
        tab.CrossNote=new(tab,pair.Origin.First,pair.Origin.Identity,pair.Origin.Native,owner,owner,AcceptedPrefix:prefix);
    }

    private void ArmWarmMaterialNoteReturn(AcceptedCellTab tab)
    {
        var burst=tab.Burst;
        if(tab.Mode!="estimate" || tab.PreviousMode!="materials" || !tab.Navigated ||
            !ReferenceEquals(tab,NavigableCellTab) || tab.BeginOwnMove is not null ||
            burst.CrossNoteSeries is not {Origin:{Tab.Mode:"materials",MaterialNoteReturn:{} source}} pair ||
            burst.Accepted is not [var first,var last] || !ReferenceEquals(pair.Origin.First,first) ||
            first.Field!="cost_note" || first.Command.Adapter is not SqlSchema32NoteCommand {IsSingleMaterialNote:true} ||
            last.Field is not ("qty" or "price") || last.Id==first.Id ||
            last.Command.Adapter is not SqlPurchasePriceKeyCommand {IsOrdinaryInputLiteral:true} writer ||
            (last.Field,writer.Field) is not (("qty",SqlPositionNumericField.Quantity) or ("price",SqlPositionNumericField.SalePrice)) ||
            last.Field=="price" && (_scopedCells is not {} cells || cells.Numbers.GetValueOrDefault((last.Id,"qty")) is not {} qty ||
                !writer.MatchesDirectSaleQuantity(qty,cells.Numbers)) ||
            !ReferenceEquals(ExactCrossNoteMoneyTail(burst),last.Command) || last.PricePreview is null ||
            last.Command.Intent.Changes.SingleOrDefault(c=>c.Target.Id==last.Id && c.Target.Field==last.Field)?.Desired.Value is not double raw ||
            raw<0 || raw>(double)GmcSmeta.Core.NumberText.MaxNumber ||
            tab.Row is not EditableEstimateRow row || row.Id!=last.Id || _rowViewIndex is not {} index ||
            !ReferenceEquals(index.MountedPosition(row.Id),row) || _materialsById.GetValueOrDefault(row.Id) is not {} material ||
            !SameWarmMaterialPlanNative(burst,row.Source,material))return;
        var before=row.Source;var generation=_cellMoneyGeneration;var amount=GmcSmeta.Core.Money.FromDouble(raw);
        bool Stable()=>ReferenceEquals(tab,NavigableCellTab) && ReferenceEquals(pair,burst.CrossNoteSeries) &&
            ReferenceEquals(ExactCrossNoteMoneyTail(burst),last.Command) && source() && generation==_cellMoneyGeneration &&
            !_cellMoneyUnknown && !_estimateProjectionPublishing && ReferenceEquals(index,_rowViewIndex) &&
            ReferenceEquals(index.MountedPosition(row.Id),row) && ReferenceEquals(before,row.Source) &&
            row.OwnsRootNumberPreview(last.Field,amount);
        // Existing shared owner, not a bespoke visit counter or new image.
        tab.MaterialsOriginReturn=ArmAcceptedCostVisits(tab,"materials",Stable);
    }

    private bool WarmMaterialNoteReturnCurrent(AcceptedCellTab tab) =>
        tab.Mode=="estimate" && tab.PreviousMode=="materials" && _visibleEstimateMode=="materials" &&
        ReferenceEquals(tab,NavigableCellTab) && tab.Burst.CrossNoteSeries is {Origin:{Tab.Mode:"materials",MaterialNoteReturn:not null}} &&
        tab.MaterialsOriginReturn?.Invoke()==true;

    // The exact same unit mirror may lend a distinct Materials quantity or
    // literal native plan. No fact-backed/markup/group/creation writer belongs
    // to this route; the existing peer/native-plan checks still apply to B.
    private static bool UnitMaterialNumber(string? field,SqlPositionNumericField? native) =>
        (field,native) is ("qty",SqlPositionNumericField.Quantity) or ("purchase_price",SqlPositionNumericField.PurchasePrice);

    private static bool UnitMaterialWriter(string field,SqlWritePreparedCommand command) =>
        command.Adapter is SqlPurchasePriceKeyCommand {IsOrdinaryInputLiteral:true} writer && UnitMaterialNumber(field,writer.Field) &&
        (field!="purchase_price" || writer.IsDirectMaterialsPurchasePrice && writer.IsIndependentLiteralPrice &&
            command.Intent.Changes is [_,{Target.Field:"purchase_price",Desired.Value:double raw}] &&
            double.IsFinite(raw) && raw>=0 && raw<=(double)GmcSmeta.Core.NumberText.MaxNumber);

    // Both edit start and commit use the same target. A cost note on a
    // different root needs its own native note, never a money forecast.
    private static bool UnitMaterialTarget(string mode,string field,SqlScopedNumericCell? number,SqlNoteWriteBaseline? note,
        SqlWritePreparedCommand? command=null) => mode=="materials" &&
        (note is not null ? field=="cost_note" && note.Field==field && number is null &&
            (command is null || command.Adapter is SqlSchema32NoteCommand {IsSingleMaterialNote:true}) :
            UnitMaterialNumber(field,number?.Field) && (command is null || UnitMaterialWriter(field,command)));

    // Only the already observed warm note-only prefix owns this read lease.
    private CrossNoteOffer? JoinedNoteReadOwner(ScopedCellBurst burst,bool requireTarget=false) =>
        NavigableCellTab is {Mode:"materials",CrossNote:{AcceptedPrefix:not null} offer} tab &&
        ReferenceEquals(tab.Burst,burst) && ReferenceEquals(tab,offer.Tab) &&
        (requireTarget?_visibleEstimateMode is ("estimate" or "summary"):_visibleEstimateMode is ("materials" or "estimate" or "summary")) &&
        ReferenceEquals(offer.AcceptedPrefix,CurrentKpMaterialNotePrefix(burst,confirmed:true)) && offer.Owner()?offer:null;

    private bool JoinedNoteReadbackAvailable(ScopedCellBurst burst,CrossNoteOffer offer) =>
        burst.SupersededOwnRead is null && _inputReadback is {JoinedTarget:null} lease &&
        ReferenceEquals(lease.JoinedNoteOffer,offer) && ReferenceEquals(lease.Burst,burst) && lease.Count==burst.Accepted.Count &&
        (lease.Mode==offer.Tab.Mode || lease.Mode==_visibleEstimateMode && lease.Visit==_scopedEstimateVisit) &&
        ReferenceEquals(lease.Cells,_scopedCells) && ReferenceEquals(lease.Queue,_scopedQueue) && ReferenceEquals(lease.Observed,_scopedFeedCursor) &&
        CanContinueInputReadback(lease.Request,lease.Read,burst,joinedRead:offer);

    private bool JoinedNoteReadbackRetired(ScopedCellBurst burst,CrossNoteOffer offer,object row,long id,string? field,string mode) =>
        field=="price" && burst.SupersededOwnRead is {JoinedTarget:{} target} lease &&
        ReferenceEquals(lease.JoinedNoteOffer,offer) && ReferenceEquals(lease.Burst,burst) && lease.Count==burst.Accepted.Count &&
        target.Mode==mode && ReferenceEquals(target.Row,row) && target.Position==id && InputVisitCurrent(lease) &&
        ReferenceEquals(target.Number,MixedRootNumber(mode,id,field)) && ReferenceEquals(offer,JoinedNoteReadOwner(burst,requireTarget:true));

    private bool TryContinueJoinedNoteReadback(object row,long id,string? field,string mode)
    {
        if(field!="price" || _scopedCellBurst is not {} burst ||
            CrossTabNoteEditor(burst,row,id,field,mode,readingOwn:true) is not {Number:{} native} admission ||
            _inputReadback is not {} lease || !JoinedNoteReadbackAvailable(burst,admission.Offer) || !admission.Current())return false;
        lease.JoinedTarget=(mode,_scopedEstimateVisit,row,id,native);
        return RetireScopedInputReadback(lease);
    }

    private CrossNoteAdmission? CrossTabNoteEditor(ScopedCellBurst burst,object row,long id,string? field,string mode,bool readingOwn=false)
    {
        if(NavigableCellTab is not {Navigated:true,CrossNote:{} offer} tab || !ReferenceEquals(tab.Burst,burst) ||
            !ReferenceEquals(offer.Tab,tab) || burst.CrossNotesJoined!=(offer.AcceptedPrefix is not null) ||
            offer.AcceptedPrefix is {} prefix && (field!="price" || prefix.Inputs.Any(p=>p.Position==id)) || tab.Mode==mode || mode!=_visibleEstimateMode || mode is not ("estimate" or "materials" or "summary") ||
            id==offer.First.Id || !offer.FirstCurrent() || field is null || mode=="estimate" && field=="purchase_price")return null;
        bool ReadState()=>readingOwn ? JoinedNoteReadbackAvailable(burst,offer) :
            !_refreshing && _reloadCancellation is null && (burst.SupersededOwnRead is null || JoinedNoteReadbackRetired(burst,offer,row,id,field,mode));
        if(!ReadState())return null;
        var note=field==OrdinaryRootNoteField(mode)?MixedRootNote(mode,id):null;
        var number=field is ("qty" or "price" or "purchase_price")?MixedRootNumber(mode,id,field):null;
        if(offer.Native.Command.Adapter is SqlPurchasePriceKeyCommand && note is null)return null;
        if(offer.UnitOrigin is not null && !UnitMaterialTarget(mode,field,number,note))return null;
        if(note is not null)
        {
            if(!SqlEstimateIdentityCommand.MatchesPlainRootNote(offer.Identity,note))return null;
        }
        else if(number is not {FormulaEvidence.Value:null} || !SqlEstimateIdentityCommand.SupportsIndependentRootNumber(offer.Identity,number) ||
            _scopedCells is not {} kp || id is <=0 or >int.MaxValue || RowViewIndex.MountedPosition((int)id) is not {} parent ||
            !HasPublishedIndependentLeaf(id,burst.Cursor,burst.Nonce) ||
            !CanProjectIndependentLeaf(parent.Source,field=="purchase_price"?"price":field,kp) ||
            field=="purchase_price" && !NativePlanMatches(parent.Source,number) ||
            mode=="estimate" && NeedsFinancialEditorGraph([id],field))return null;
        static bool NativePlanMatches(EstimateRow parent,SqlScopedNumericCell number)=>number.Value.Value switch
        {
            null=>parent.PurchasePrice is null,
            double value when double.IsFinite(value) && value>=0 && value<=(double)GmcSmeta.Core.NumberText.MaxNumber=>
                parent.PurchasePrice==GmcSmeta.Core.Money.FromDouble(value),
            _=>false
        };
        bool RowCurrent()
        {
            if(mode=="estimate")return EstimateTablePanel.IsVisible && row is EditableEstimateRow estimate && estimate.Id==id &&
                !estimate.IsVirtual && !estimate.IsGroup && !estimate.IsSystem && !estimate.IsSub && !estimate.IsAreaSummary && !estimate.OutOfKp &&
                ReferenceEquals(RowViewIndex.MountedPosition(estimate.Id),estimate) && ContainsEstimateRow(estimate) &&
                (note is null || estimate.Source.Note==((string?)note.OriginalNote.Value??""));
            if(mode=="materials")return MaterialsPanel.IsVisible && row is MaterialsRow material && material.PositionId==id &&
                !material.IsGroup && !material.IsSub && !material.IsSystemHeader && !material.HasChildren && !material.HasFact &&
                material.Source is {ParentId:null,NativeProcurementId:null,Fact:null,Work:false,IsAreaSummary:false} source &&
                _materialsById.TryGetValue(id,out var shown) && ReferenceEquals(source,shown) && MaterialsGrid.Items.Contains(material) &&
                (note is not null ? source.CostNote==((string?)note.OriginalNote.Value??"") :
                    RowViewIndex.MountedPosition((int)id) is {} materialPeer && SameWarmMaterialPlanNative(burst,materialPeer.Source,source));
            return number is not null && SummaryPanel.IsVisible && _summaryMode=="kp" && ScopedSummaryUnfiltered &&
                row is SummaryRow {Kind:"pos",IsTransport:false,IsWork:false,IsFact:false,HasKids:false,SupplierGroupKey:null,MemberIds:[var member]} summary &&
                member==id && summary.PositionId==id && SummaryGrid.Items.Contains(summary) &&
                RowViewIndex.MountedPosition((int)id) is {} peer && _scopedCells is {} summaryKp && _scopedSummaryNumbers is {} numbers &&
                SameSummarySalePeer(peer.Source,burst,numbers,summaryKp) && SummarySaleLineMatches(summary,peer.Source) &&
                _costSummaryData is {} data && CostRowPreview.TryGetUniqueById(data.Rows,id,SqlServerCostSummary.PreviewRowId,out var native) &&
                native is {ProcurementIdentityKnown:true,NativeProcurementId:null,NativeReadValues:not null,NativeCostValues:not null,
                    Work:false,Kids:false,Fact:false,FactPrice:null,Supplier.Length:0} && native.MatchesNativeNumber(field,number.Value) &&
                native.SystemId==summary.SystemId && native.Name==summary.Name && native.Unit==summary.Unit &&
                native.Qty==peer.Source.Qty && native.UPrice==peer.Source.Price && native.Plan==peer.Source.PurchasePrice &&
                summary.CostUnitRaw==SummaryMoneyDisplay.Unit(native.UCost,false,false,forceMissing:native.NoCost).Raw;
        }
        bool Current()=>ReadState() && mode==_visibleEstimateMode && ReferenceEquals(tab,NavigableCellTab) &&
            offer.FirstCurrent() && (note is not null?ReferenceEquals(note,MixedRootNote(mode,id)):ReferenceEquals(number,MixedRootNumber(mode,id,field))) && RowCurrent();
        return Current()?new(offer,id,field,note,number,Current):null;
    }

    private SqlEstimateIdentityCommand.IndependentRootInput? CanAppendCrossTabNote(CrossNoteAdmission admission,ScopedCellBurst burst,SqlWritePreparedCommand next)
    {
        if(!admission.Current() || !ReferenceEquals(admission.Offer.Tab.Burst,burst) ||
            !ScopedQueueIntentCurrent(next,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch) ||
            admission.Offer.UnitOrigin is not null && !UnitMaterialTarget(_visibleEstimateMode,admission.Field,admission.Number,admission.Note,next) ||
            (admission.Note is {} original ? next.Adapter is not SqlSchema32NoteCommand note ||
                !(original.Field=="note"?note.IsDirectEstimateTextReadback:note.IsSingleMaterialNote) :
                admission.Number is null || !DirectInput(next) || next.Adapter is not SqlPurchasePriceKeyCommand) ||
            SqlEstimateIdentityCommand.IndependentRootInput.Capture(admission.Offer.Identity,next,admission.Position,admission.Number,admission.Note) is not {} target)return null;
        return admission.Offer.AcceptedPrefix is {} prefix ?
            ReferenceEquals(prefix,CurrentKpMaterialNotePrefix(burst)) && prefix.Append(target) is not null ? target:null :
            admission.Offer.Native.CanPrecede(target)?target:null;
    }

    // After crossing, the destination mode is not the origin note's native
    // address. Keep the actual accepted tokens, and validate both exact ACKs
    // against their own originals. This only lends a monetary operand, never
    // a writer original or a receipt to another display.
    private SqlWritePreparedCommand? ExactCrossNoteMoneyTail(ScopedCellBurst burst)
    {
        if(!ReferenceEquals(burst,_scopedCellBurst) || _serverConflict || _scopedUnresolved is not null || _saveError is not null ||
            burst.CrossNoteSeries is not {} pair || burst.Accepted is not [var first,var last] ||
            !ReferenceEquals(pair.Origin.Identity,_scopedEstimateIdentity) || !ReferenceEquals(pair.Origin.First,first) ||
            !ReferenceEquals(pair.Target.Command,last.Command) ||
            !(first.Command.Adapter is SqlSchema32NoteCommand && last.Command.Adapter is SqlPurchasePriceKeyCommand ||
                first.Command.Adapter is SqlPurchasePriceKeyCommand && last.Command.Adapter is SqlSchema32NoteCommand ||
                pair.Origin.UnitOrigin is {} unit && ReferenceEquals(unit.Native,pair.Origin.Native) && unit.PaintCurrent() &&
                first.Field=="unit" && first.Command.Adapter is SqlEstimateIdentityCommand && first.Id!=last.Id && UnitMaterialWriter(last.Field,last.Command)) ||
            !ReferenceEquals(burst.Document,_estimate) || !ReferenceEquals(burst.Cursor,_scopedCursor) ||
            !ReferenceEquals(burst.Cursor,_scopedIdentityCursor) || !pair.Origin.Native.CanPrecede(pair.Target))return null;
        bool Current(ScopedCellInput a,SqlEstimateIdentityCommand.IndependentRootInput native)=>
            ScopedQueueIntentCurrent(a.Command,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch) && PendingOrConfirmedPrice(a) &&
            (!a.Completion.IsCompleted?a.ConfirmedReceipt is null:OwnCellReceipt(burst,a) && native.Confirmed(a.Completion.Result.ScopedResult,_scopedSession));
        return Current(first,pair.Origin.Native) && Current(last,pair.Target)
            ? (first.Command.Adapter is SqlPurchasePriceKeyCommand?first.Command:last.Command) : null;
    }
    // A literal plan is not a contractual money operand. Its writer keeps
    // its actual independent native protections (including its distinct
    // signed-document policy). Only a display return to the exact original
    // unsigned KP is possible here, not a financial writer/receipt loan.
    private sealed record CrossUnitPlanDisplay(SqlWritePreparedCommand Writer,EstimateRow Before,decimal Plan,Func<bool> Current)
    {
        internal bool Matches(AcceptedMoneyImage delta,EstimateDocument source) =>
            ReferenceEquals(delta.Basis,source) && ReferenceEquals(delta.Document,source) && delta.Sections.Count==0 &&
            delta.Positions.Count==1 && delta.Positions.TryGetValue(Before.Id,out var row) && ReferenceEquals(row.Before,Before) &&
            row.After==(Before with {PurchasePrice=Plan}) && delta.Changes is [var change] && ReferenceEquals(change,Writer.Intent.Changes[^1]);
    }

    private CrossUnitPlanDisplay? CaptureCrossUnitPlanDisplay(AcceptedCellTab tab,EstimateDocument image)
    {
        var burst=tab.Burst;
        if(tab.Mode!="materials" || tab.PreviousMode!="estimate" || _visibleEstimateMode!="estimate" || !tab.Navigated ||
            !ReferenceEquals(tab,NavigableCellTab) || !ReferenceEquals(image,burst.Document) || !OrdinaryEstimateMoneyOwner ||
            image.Locked || burst.CrossNoteSeries is not {Origin:{UnitOrigin:not null,Identity.Owner:{Locked:false,CompanyId:null}}} pair ||
            burst.Accepted is not [var first,var last] || first.Field!="unit" || last.Field!="purchase_price" ||
            !ReferenceEquals(ExactCrossNoteMoneyTail(burst),last.Command) || last.PricePreview is null ||
            tab.Row is not MaterialsRow {IsGroup:false,IsSub:false,HasChildren:false,HasFact:false,IsSystemHeader:false} row ||
            row.PositionId!=last.Id || _materialsSalePreviews.Count!=1 ||
            !_materialsSalePreviews.TryGetValue((row,MaterialDisplayCell.Cost),out var paint) ||
            paint.Batch?.Scalar!=MaterialDisplayCell.Cost ||
            !CurrentMaterialMoneyPair(paint,row,last,out var before,out var after,displayOnly:true) || after.Plan is not decimal plan ||
            !SqlServerCostSummary.MatchesRootPriceSnapshot(last.Command,before,after) ||
            last.Id is <=0 or >int.MaxValue || _rowViewIndex is not {} index ||
            index.MountedPosition((int)last.Id) is not {} kp || !SameWarmMaterialPlanNative(burst,kp.Source,before) ||
            _scopedMaterialsCursor is not {} cursor || !cursor.IsSameCompletedCheckpoint(burst.Cursor) ||
            !ReferenceEquals(cursor,_materialsFeedBasis) || _materialsFeedObserved?.IsSameCompletedCheckpoint(cursor)!=true)return null;
        var source=kp.Source;
        // A's exact current identity/receipt and B's actual plan token are
        // checked separately. Neither may confer a lock expectation on B.
        bool Current()=>ReferenceEquals(tab,NavigableCellTab) && _visibleEstimateMode=="estimate" && OrdinaryEstimateMoneyOwner &&
            ReferenceEquals(pair,burst.CrossNoteSeries) && ReferenceEquals(image,tab.Image) && ReferenceEquals(image,_estimate) &&
            ReferenceEquals(ExactCrossNoteMoneyTail(burst),last.Command) && ReferenceEquals(index,_rowViewIndex) &&
            ReferenceEquals(kp,index.MountedPosition((int)last.Id)) && ReferenceEquals(source,kp.Source) &&
            ReferenceEquals(cursor,_scopedMaterialsCursor) && ReferenceEquals(cursor,_materialsFeedBasis) &&
            _materialsFeedObserved?.IsSameCompletedCheckpoint(cursor)==true && ReferenceEquals(tab.Rows,tab.Grid.ItemsSource) &&
            _materialsSalePreviews.Count==1 && ReferenceEquals(paint,_materialsSalePreviews.GetValueOrDefault((row,MaterialDisplayCell.Cost))) &&
            CurrentMaterialMoneyPair(paint,row,last,out var old,out var next,displayOnly:true) && ReferenceEquals(old,before) && ReferenceEquals(next,after) &&
            row.OwnsLiteralPriceToken(MaterialDisplayCell.Cost,paint.Token,paint.SettledAfter!=long.MaxValue) && SameWarmMaterialPlanNative(burst,source,before);
        return Current()?new(last.Command,source,plan,Current):null;
    }

    // The published estimate normally retains the reader's row ordinals.
    // Check the actual object in the current list, not just its ID or sort key.
    private bool ContainsEstimateRow(EditableEstimateRow row)
    {
        var index=row.SortKey;
        return (uint)index<(uint)_rows.Count && ReferenceEquals(_rows[index],row) || _rows.Contains(row);
    }

    private Action<PendingCellOutcome>? BeginCrossTabEstimateNote(ScopedCellBurst burst,EditableEstimateRow row,
        SqlNoteWriteBaseline note,SqlWritePreparedCommand prepared)
    {
        if(note.Field!="note" || prepared.Adapter is not SqlSchema32NoteCommand ||
            prepared.Intent.Changes is not [var change] || change.Target.Id!=row.Id || change.Target.Field!="note" ||
            !change.Expected.Equals(note.OriginalNote) || !ReferenceEquals(burst.Document,_estimate) ||
            !ReferenceEquals(burst.Cursor,_scopedCursor) || !ContainsEstimateRow(row))return null;
        var source=row.Source;var before=(string?)note.OriginalNote.Value??"";var text=(string?)change.Desired.Value??"";
        if(source.Note!=before)return null;
        row.Note=text;
        return outcome=>
        {
            if(outcome!=PendingCellOutcome.Confirmed && ReferenceEquals(burst.Document,_estimate) && ReferenceEquals(burst.Cursor,_scopedCursor) &&
                ReferenceEquals(row.Source,source) && ContainsEstimateRow(row) && string.Equals(row.Note,text,StringComparison.Ordinal))row.Note=before;
        };
    }

    private bool RetainedCrossNoteEstimateNumber(EditableEstimateRow row,string field,EstimateRow source,EstimateDocument? document)=>
        _scopedCellBurst is {CrossNoteSeries:{} pair} burst && ReferenceEquals(burst.Document,document) && ReferenceEquals(document,_estimate) &&
        ReferenceEquals(burst.Cursor,_scopedCursor) && ReferenceEquals(pair.Origin.Identity,_scopedEstimateIdentity) &&
        pair.Origin.Tab.Mode=="estimate" && ReferenceEquals(pair.Origin.Tab.Row,row) && pair.Origin.First.Id==row.Id &&
        pair.Origin.First.Field==field && pair.Origin.First.Command.Adapter is SqlPurchasePriceKeyCommand &&
        pair.Target.Command.Adapter is SqlSchema32NoteCommand && ReferenceEquals(row.Source,source) &&
        ReferenceEquals(RowViewIndex.MountedPosition(row.Id),row);

    // The historical cross-tab pair is a visit marker, not a two-slot queue.
    // The actual slots and their retained native prefix remain the authority.
    private static CrossNoteSeries? JoinedNoteSeries(ScopedCellBurst burst,string originMode) =>
        burst.CrossNotesJoined && burst.CrossNoteSeries is {} pair && pair.Origin.Tab.Mode==originMode &&
        burst.Accepted.Count>=2 && ReferenceEquals(pair.Origin.First,burst.Accepted[0]) &&
        ReferenceEquals(pair.Origin.Native.Command,burst.Accepted[0].Command) &&
        ReferenceEquals(pair.Target.Command,burst.Accepted[1].Command) &&
        (originMode=="estimate" ?
            burst.Accepted[0] is {Field:"note",Command.Adapter:SqlSchema32NoteCommand {IsDirectEstimateTextReadback:true}} &&
            burst.Accepted[1] is {Field:"cost_note",Command.Adapter:SqlSchema32NoteCommand {IsSingleMaterialNote:true}} :
            originMode=="materials" && pair.EstimateNoteVisit is not null &&
            burst.Accepted[0] is {Field:"cost_note",Command.Adapter:SqlSchema32NoteCommand {IsSingleMaterialNote:true}} &&
            burst.Accepted[1] is {Field:"note",Command.Adapter:SqlSchema32NoteCommand {IsDirectEstimateTextReadback:true}}) ? pair:null;

    private static CrossNoteSeries? KpMaterialNoteSeries(ScopedCellBurst burst) => JoinedNoteSeries(burst,"estimate");

    private static CrossNoteSeries? MaterialKpNoteSeries(ScopedCellBurst burst) =>
        JoinedNoteSeries(burst,"materials") is {} pair && burst.Accepted.Skip(1).All(item=>
            item is {Field:"note",Command.Adapter:SqlSchema32NoteCommand {IsDirectEstimateTextReadback:true}} &&
            item.Command.Intent.Changes is [{Target:{Entity:SqlWriteEntity.Position,Field:"note",Id:var id}}] && id==item.Id) ? pair:null;

    private SqlEstimateIdentityCommand.IndependentRootInput.Prefix? CurrentKpMaterialNotePrefix(ScopedCellBurst burst,bool confirmed=false) =>
        KpMaterialNoteSeries(burst) is {} pair?CurrentJoinedNotePrefix(burst,pair,confirmed):null;

    private SqlEstimateIdentityCommand.IndependentRootInput.Prefix? CurrentJoinedNotePrefix(ScopedCellBurst burst,CrossNoteSeries pair,bool confirmed=false) =>
        burst.GroupLane is null && OrdinaryEstimateMoneyOwner && _doc.CompanyId is null &&
        ReferenceEquals(burst,_scopedCellBurst) && ReferenceEquals(burst.Document,_estimate) && ReferenceEquals(burst.Cursor,_scopedCursor) &&
        burst.Nonce==_scopedReadNonce && burst.Connection==_sqlConnectionString && !_detached && !_serverConflict && _scopedUnresolved is null &&
        _saveError is null && _scopedQueue?.Blocked!=true && CurrentAcceptedRootProof(burst,pair.Origin.Identity,confirmed) is {} prefix &&
        ReferenceEquals(prefix.Inputs[0].Command,pair.Origin.Native.Command) && ReferenceEquals(prefix.Inputs[1],pair.Target) ? prefix:null;

    // Materials A -> KP B may append distinct native KP notes while that
    // exact destination visit still owns the complete actual FIFO prefix.
    // A changed visit, peer checkpoint, overlapping root or retired reader
    // cannot lend this admission to another field, source or editor.
    private SqlNoteWriteBaseline? CrossNoteEstimateEditor(ScopedCellBurst burst,EditableEstimateRow row,string? field)
    {
        if(field!="note" || !burst.Running || burst.SupersededOwnRead is not null ||
            burst.Accepted.Count>=SqlWriteQueueMode.MaxPendingCommands || MaterialKpNoteSeries(burst) is not {} pair)return null;
        var last=burst.Accepted[^1];
        if(pair.EstimateNoteVisit!=(_scopedEstimateVisit,_materialsFeedVisit,_summaryFeedVisit) ||
            !OrdinaryMixedRootLane(burst,pair.Origin.Identity,"estimate") || !ScopedCellBurstCurrent(burst) ||
            (_scopedFeedCursor??burst.Cursor).IsSameCompletedCheckpoint(burst.Cursor)!=true ||
            _scopedMaterialsCursor?.IsSameCompletedCheckpoint(burst.Cursor)!=true ||
            !ReferenceEquals(_scopedMaterialsCursor,_materialsFeedBasis) ||
            _materialsFeedObserved?.IsSameCompletedCheckpoint(burst.Cursor)!=true ||
            NavigableCellTab is not {Mode:"estimate",PreviousMode:"materials",Row:EditableEstimateRow previous} tab ||
            !ReferenceEquals(tab.Burst,burst) || !ReferenceEquals(tab.Rows,EstimateGrid.ItemsSource) || !EstimateTablePanel.IsVisible ||
            previous.Id!=last.Id || !ReferenceEquals(RowViewIndex.MountedPosition(previous.Id),previous) || !ContainsEstimateRow(previous) ||
            last.Command.Intent.Changes is not [var before] || MixedRootNote("estimate",last.Id) is not {} opening ||
            !opening.OriginalNote.Equals(before.Expected) || previous.Source.Note!=((string?)before.Expected.Value??"") ||
            previous.Note!=((string?)before.Desired.Value??"") ||
            CurrentJoinedNotePrefix(burst,pair) is null ||
            row.IsVirtual || row.IsGroup || row.IsSystem || row.IsSub || row.IsAreaSummary || row.OutOfKp ||
            !ReferenceEquals(RowViewIndex.MountedPosition(row.Id),row) || !ContainsEstimateRow(row) ||
            !IndependentRootCandidate(burst,row.Id,field,"estimate") || MixedRootNote("estimate",row.Id) is not {} original ||
            row.Source.Note!=((string?)original.OriginalNote.Value??""))return null;
        return original;
    }

    private ScopedCellInput[]? ExactJoinedNoteMoneyInputs(ScopedCellBurst burst)
    {
        if(CurrentKpMaterialNotePrefix(burst) is null)return null;
        var money=new List<ScopedCellInput>();
        foreach(var item in burst.Accepted)
        {
            if(item.Field=="note" && item.Command.Adapter is SqlSchema32NoteCommand {IsDirectEstimateTextReadback:true} ||
                item.Field=="cost_note" && item.Command.Adapter is SqlSchema32NoteCommand {IsSingleMaterialNote:true})continue;
            if(item.Field is not ("qty" or "price" or "purchase_price") || item.Command.Adapter is not SqlPurchasePriceKeyCommand || !DirectInput(item.Command))return null;
            money.Add(item);
        }
        return money.Count==0?null:money.ToArray();
    }

    private bool CrossNoteMaterialsPrefix(ScopedCellBurst burst,bool readingOwn=false) =>
        KpMaterialNoteSeries(burst) is {} pair && burst.GroupLane is null &&
        OrdinaryMixedRootLane(burst,pair.Origin.Identity,"materials") &&
        ScopedCellBurstCurrent(burst,"materials",readingOwn:readingOwn) &&
        (burst.SupersededOwnRead is not {} lease || InputVisitCurrent(lease) && lease.Count>=2 && lease.Count<=burst.Accepted.Count) &&
        CurrentKpMaterialNotePrefix(burst,readingOwn) is not null;

    private void WithdrawSkippedCrossNote(ScopedCellBurst burst,ScopedCellInput failed)
    {
        if(KpMaterialNoteSeries(burst) is not null || burst.Accepted.Count>2 && MaterialKpNoteSeries(burst) is not null)
        {
            // A confirmed isolated rollback may still let a disjoint queued
            // edit drain. Withdraw only an exact already rejected suffix,
            // not a pending/positive/unknown receipt. The collector settles
            // all other actual tickets and retains their recovery input.
            var from=burst.Accepted.IndexOf(failed);
            if(from>=0)
                foreach(var skipped in burst.Accepted.Skip(from+1))
                    if(skipped.Completion.IsCompletedSuccessfully && !skipped.Completion.Result.Saved &&
                        !skipped.Completion.Result.RequiresScopedReconciliation(_scopedSession,skipped.Command.Intent))
                        NotifyPendingCellOutcome(skipped.PricePreview,PendingCellOutcome.Rejected);
            return;
        }
        if(burst.CrossNoteSeries is {Origin.First:var first} pair && ReferenceEquals(first,failed) &&
            burst.Accepted is [_,var tail] && (tail.Command.Adapter is SqlSchema32NoteCommand ||
                pair.Origin.UnitOrigin is not null && tail.Command.Adapter is SqlPurchasePriceKeyCommand && tail.Id!=first.Id) &&
            (!tail.Completion.IsCompletedSuccessfully || !tail.Completion.Result.Saved))
            NotifyPendingCellOutcome(tail.PricePreview,PendingCellOutcome.Rejected);
    }

}
