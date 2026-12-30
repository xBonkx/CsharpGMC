using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // The cost table owns only its editor and current projection. The native
    // linked reservation always belongs to the exact sealed parent publication.
    private sealed record LinkedCostQuantityOffer(object Row, DataGrid Grid, long Id, string Mode,
        string Name, string OpenText, ScopedFinancialBasis Parent, ScopedFinancialBasis Tab,
        SqlEstimateIdentityCommand.LinkedQuantitySeries Series, SqlEstimateIdentityOriginal Identity,
        EstimateDocument Document, SqlWriteFeedCursor Floor, EditableEstimateRow ParentRow,
        EstimateRow Source, Func<bool> Owner);

    private LinkedCostQuantityOffer? CaptureMaterialsLinkedQuantity(MaterialsRow row,string field,SqlWriteFeedCursor cursor)
    {
        if(field!="qty"||_materialsMode!="kp"||_materialsData is not {Locked:false} data||
            _materialsBusy||_materialsLoading||_materialsSearchDirty||_materialsViewProjection.IsPending||
            _materialsSearchProjection.IsPending||_materialsProjection.IsPending||
            row is not {IsGroup:false,IsSub:false,IsWork:false,IsSystemHeader:false,HasChildren:false,HasFact:false,
                Source:{ParentId:null,Work:false,IsAreaSummary:false,Fact:null,NativeProcurementId:null,Supplier.Length:0} source}||
            source.Id!=row.PositionId||!_materialsById.TryGetValue(source.Id,out var confirmed)||!ReferenceEquals(confirmed,source)||
            source.NativeReadValues is not {} native||row.Name!=source.Name||row.Unit!=source.Unit||
            row.QtyRaw!=source.Qty.ToString("0.############################",Ru)||row.Price!=source.Price||row.Plan!=source.Plan||
            _scopedMaterialsCells?.Numbers.ContainsKey((row.PositionId,"qty"))==true||
            MaterialsGrid is not {IsReadOnly:false} grid||!GridSelectionScope.IsCurrentRow(grid,row))return null;
        var items=grid.ItemsSource;var load=_materialsLoadVersion;var order=_materialsOrderVersion;var filter=ExportFilter();
        var paint=new MaterialPaintOwner(_materialsFeedVisit,_contractId,_scopedReadNonce,data);
        bool Owns()=>paint.Current(this)&&_materialsMode=="kp"&&_materialsRevision==_serverRevision&&
            !_materialsBusy&&!_materialsLoading&&!_materialsSearchDirty&&!_materialsViewProjection.IsPending&&
            !_materialsSearchProjection.IsPending&&!_materialsProjection.IsPending&&
            load==_materialsLoadVersion&&order==_materialsOrderVersion&&filter==ExportFilter()&&
            ReferenceEquals(source,row.Source)&&_materialsById.TryGetValue(source.Id,out var retained)&&ReferenceEquals(retained,source)&&
            row.PositionId==source.Id&&row.Name==source.Name&&row.Unit==source.Unit&&row.Price==source.Price&&row.Plan==source.Plan&&
            row.QtyRaw==source.Qty.ToString("0.############################",Ru)&&
            ReferenceEquals(grid,MaterialsGrid)&&ReferenceEquals(items,grid.ItemsSource)&&grid.Items.Contains(row);
        return CaptureLinkedCostQuantity(row,grid,"materials",source.Id,source.SystemId,source.Name,source.Unit,
            source.Qty,source.Price,source.Plan,row.QtyRaw,native,source.NativeCostValues,cursor,Owns);
    }

    private LinkedCostQuantityOffer? CaptureSummaryLinkedQuantity(SummaryRow row,string column,EstimateDocument estimate)
    {
        if(column!="qty"||_summaryMode!="kp"||!ScopedSummaryUnfiltered||estimate.Locked||
            _summaryReadOnlyShape||!SummaryDisplayOwnerCurrent||_summarySupplierDialogOpen||
            _summaryProjection.IsPending||_summarySearchProjection.IsPending||_summaryDeferredRows is not null||
            row is not {Kind:"pos",IsTransport:false,IsWork:false,HasKids:false,IsFact:false,SupplierMixed:false,
                SupplierGroupKey:null,SupplierRaw.Length:0,MemberIds:[var id]}||id!=row.PositionId||
            !SummaryCommandPolicy.CanEdit(row.Kind,column,false,false,1,id,false)||
            _scopedSummaryNumbers?.Numbers.ContainsKey((id,"qty"))==true||
            SummaryGrid is not {IsReadOnly:false} grid||!SummaryRowMounted(row)||
            _scopedSummaryCursor is not {IsPartial:false} cursor||
            _costSummaryData is not {} data||!CostRowPreview.TryGetUniqueById(data.Rows,id,SqlServerCostSummary.PreviewRowId,out var source)||
            source is not {ProcurementIdentityKnown:true,NativeProcurementId:null,FactPrice:null,Fact:false,Kids:false,Work:false,Supplier.Length:0}||
            source.NativeReadValues is not {} native||source.SystemId!=row.SystemId||source.Name!=row.Name||source.Unit!=row.Unit||
            row.QtyRaw!=NumberText.QtyText(source.Qty)||
            row.PriceUnitRaw!=SummaryMoneyDisplay.Unit(source.UPrice,false,true).Raw||
            row.CostUnitRaw!=SummaryMoneyDisplay.Unit(source.UCost,false,false,forceMissing:source.NoCost).Raw)return null;
        var visit=_summaryFeedVisit;var load=_summaryLoadVersion;var items=grid.ItemsSource;
        var owner=_scopedSummaryOwner;var filter=_summaryTransportFilterVersion;
        bool Owns()=>ReferenceEquals(owner,_scopedCursor)&&ReferenceEquals(owner,_scopedSummaryOwner)&&
            _visibleEstimateMode=="summary"&&_summaryMode=="kp"&&visit==_summaryFeedVisit&&load==_summaryLoadVersion&&
            _summaryRevision==_serverRevision&&filter==_summaryTransportFilterVersion&&ScopedSummaryUnfiltered&&
            SummaryDisplayOwnerCurrent&&!_summaryReadOnlyShape&&!_summarySupplierDialogOpen&&
            !_summaryProjection.IsPending&&!_summarySearchProjection.IsPending&&_summaryDeferredRows is null&&
            ReferenceEquals(data,_costSummaryData)&&ReferenceEquals(grid,SummaryGrid)&&ReferenceEquals(items,grid.ItemsSource)&&
            row.MemberIds is [var current]&&current==id&&row.PositionId==id&&row.Name==source.Name&&row.Unit==source.Unit&&
            row.QtyRaw==NumberText.QtyText(source.Qty)&&row.PriceUnitRaw==SummaryMoneyDisplay.Unit(source.UPrice,false,true).Raw&&
            row.CostUnitRaw==SummaryMoneyDisplay.Unit(source.UCost,false,false,forceMissing:source.NoCost).Raw&&SummaryRowMounted(row);
        return CaptureLinkedCostQuantity(row,grid,"summary",id,source.SystemId,source.Name,source.Unit,
            source.Qty,source.UPrice,source.Plan,row.QtyRaw,native,source.NativeCostValues,cursor,Owns);
    }

    private LinkedCostQuantityOffer? CaptureLinkedCostQuantity(object row,DataGrid grid,string mode,long id,long system,string name,string unit,
        decimal qty,decimal price,decimal? plan,string openText,Totals.NativeClientValues raw,NativeCostInputs? costs,
        SqlWriteFeedCursor cursor,Func<bool> tabOwner)
    {
        bool summary=mode=="summary";
        var tab=summary?_scopedSummaryFinancial:_scopedMaterialsFinancial;
        var seen=summary?_summaryFeedObserved:_materialsFeedObserved;
        var kinds=summary?_summaryFeedKinds:_materialsFeedKinds;
        var nonce=_scopedReadNonce;var session=_scopedSession;var connection=_sqlConnectionString;var contract=_contractId;
        if(_doc is not {Kind:"kp",IsStage:false,StageRest:false,IsKpArchived:false,Locked:false,BaseContractId:null,CompanyId:>0}||
            _estimate is not {MoneyFromStages:true,Locked:false} document||_inlineStagesOn||!PhysicalRootMoneyView||
            _scopedEstimateFinancial is not {LinkedQuantities:{} series} parent||
            tab is null||seen is null||_scopedCursor is not {IsPartial:false} floor||
            _scopedEstimateIdentity is not {} identity||!ReferenceEquals(_scopedIdentityCursor,floor)||
            !FinancialBasisCurrent(parent,floor)||!FinancialBasisCurrent(tab,cursor)||
            !cursor.IsSameCompletedCheckpoint(floor)||!seen.IsSameCompletedCheckpoint(cursor)||
            !ReferenceEquals(cursor,summary?_summaryFeedBasis:_materialsFeedBasis)||
            kinds is null||_scopedFeedKinds is not {} parentKinds||!kinds.SetEquals(parentKinds)||
            !kinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind)||
            identity.Nonce!=nonce||parent.Original.Identity!=identity.Owner||parent.Original.Identity!=tab.Original.Identity||
            tab.Original.Graph.OwnerId!=contract||parent.Original.FixtureNonce!=nonce||tab.Original.FixtureNonce!=nonce||
            id is <=0 or >int.MaxValue||!RowViewIndex.ByPositionId.TryGetValue((int)id,out var parentRow)||
            parentRow.Source is not {} root||root.Id!=id||root.SystemId!=system||root.Name!=name||root.Unit!=unit||
            root.Qty!=qty||root.Price!=price||!NeedsIdentityQuantity(id)||
            !series.CanReserve(identity,parent.Original,document,floor,root)||!CompanyRowAvailable(id,mode,false,linkedQty:series))return null;
        // The two publications can be different Snapshot transactions. Raw
        // equal operands and complete cursor identity precede the native
        // series reservation; equal formatted values alone are insufficient.
        var left=parent.Original.Graph.Cells;var right=tab.Original.Graph.Cells;
        bool Same(string field,out SqlWriteValue value)
        {
            var key=new SqlWriteTarget(SqlWriteEntity.Position,id,field);
            return left.TryGetValue(key,out value!)&&right.TryGetValue(key,out var local)&&value.Equals(local);
        }
        bool Number(string field,decimal? displayed,bool nullIsZero,out SqlWriteValue value)=>
            Same(field,out value)&&(value.Value switch {
                null=>nullIsZero?displayed==0m:displayed is null,
                double x when double.IsFinite(x)&&Math.Abs(x)<(double)decimal.MaxValue=>Money.FromDouble(x)==displayed,
                _=>false});
        if(!Same("system_id",out var nativeSystem)||!nativeSystem.MatchesNative(system)||
            !Same("name",out var nativeName)||!string.Equals(nativeName.Value as string??"",name,StringComparison.Ordinal)||
            !Same("unit",out var nativeUnit)||!string.Equals(nativeUnit.Value as string??"",unit,StringComparison.Ordinal)||
            !Same("parent_id",out var nativeParent)||!nativeParent.MatchesNative(null)||
            !Same("stage_src",out var nativeStage)||!nativeStage.MatchesNative(null)||
            !Same("out_of_kp",out var nativeOutside)||!nativeOutside.MatchesNative(false)||!Same("formulas",out _)||
            !Number("qty",qty,true,out var nativeQty)||!raw.MatchesSaleBefore("qty",nativeQty)||
            !Number("price",price,true,out var nativePrice)||!raw.MatchesSaleBefore("price",nativePrice)||
            !Number("purchase_price",plan,false,out var nativePlan)||
            costs is {} typedCosts&&!typedCosts.MatchesBefore("purchase_price",nativePlan))return null;
        var estimateVisit=_scopedEstimateVisit;
        bool Owner()=>!_detached&&!_serverConflict&&_scopedUnresolved is null&&_saveError is null&&
            session==_scopedSession&&connection==_sqlConnectionString&&contract==_contractId&&nonce==_scopedReadNonce&&
            ReferenceEquals(document,_estimate)&&ReferenceEquals(parent,_scopedEstimateFinancial)&&ReferenceEquals(floor,_scopedCursor)&&
            ReferenceEquals(identity,_scopedEstimateIdentity)&&ReferenceEquals(floor,_scopedIdentityCursor)&&estimateVisit==_scopedEstimateVisit&&
            ReferenceEquals(tab,summary?_scopedSummaryFinancial:_scopedMaterialsFinancial)&&
            ReferenceEquals(cursor,summary?_scopedSummaryCursor:_scopedMaterialsCursor)&&
            ReferenceEquals(cursor,summary?_summaryFeedBasis:_materialsFeedBasis)&&
            ReferenceEquals(seen,summary?_summaryFeedObserved:_materialsFeedObserved)&&
            ReferenceEquals(kinds,summary?_summaryFeedKinds:_materialsFeedKinds)&&ReferenceEquals(parentKinds,_scopedFeedKinds)&&
            ReferenceEquals(root,parentRow.Source)&&RowViewIndex.ByPositionId.TryGetValue((int)id,out var mounted)&&
            ReferenceEquals(mounted,parentRow)&&series.CanReserve(identity,parent.Original,document,floor,root)&&tabOwner();
        return Owner()?new(row,grid,id,mode,name,openText,parent,tab,series,identity,document,floor,parentRow,root,Owner):null;
    }

    private bool SubmitLinkedCostQuantity(LinkedCostQuantityOffer offer,string input,Func<bool>? editorCurrent=null)
    {
        if(!offer.Owner()||editorCurrent?.Invoke()==false||!CompanyRowAvailable(offer.Id,offer.Mode,false,linkedQty:offer.Series)||
            !offer.Series.TryLiteral(offer.Identity,offer.Parent.Original,offer.Document,offer.Floor,offer.Source,input,out var amount))return false;
        var literal=new EstimateEditPreview.LinkedPriceMoney(offer.Parent.Original,null,offer.Source,input,amount){QuantitySeries=offer.Series};
        // This is the existing common FIFO. The sole new argument is the
        // exact cost view lease the common queue must validate at preparation
        // and handoff. No new writer, no inferred financial graph.
        return QueueCompanyRow(offer.Row,offer.Id,offer.Name,input,offer.Parent,null,
            costOwner:offer.Owner,costPreview:()=>offer.Owner()&&amount?.Desired.Value is double native ?
                BeginCostTabIdentityPreview(offer.Row,"qty",NumberText.QtyText(Money.FromDouble(native))):null,
            costPreparedPreview:prepared=>offer.Owner()?BeginPreparedCostTabQuantityPreview(offer.Row,[offer.Id],prepared):null,
            linkedInput:literal,financialEditorCurrent:editorCurrent,linkedCost:offer);
    }
}
