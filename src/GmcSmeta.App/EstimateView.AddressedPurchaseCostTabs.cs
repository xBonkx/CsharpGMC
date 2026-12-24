using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // A view lease, not an SQL original. Only the parent's captured native proof can write.
    private sealed record CostPurchasePaint(Func<Action<PendingCellOutcome>?> Begin,
        Func<SqlWritePreparedCommand, Action<PendingCellOutcome>?>? Prepared = null);
    private sealed record CostPurchaseEdit(object Row, DataGridColumn Column, long Id, string Name, string OpenText,
        ScopedFinancialBasis Parent, SqlFinancialGraphCommand.AddressedPurchase Proof, Func<bool> Owner,
        Func<SqlWriteChange, CostPurchasePaint?> Project);
    private CostPurchaseEdit? _addressedMaterialsPurchase, _addressedSummaryPurchase;

    private CostPurchaseEdit? CaptureCostPurchase(object row, DataGridColumn column, long id, long system,
        string name, string unit, decimal qty, decimal sale, decimal? plan, string openText, string mode,
        Func<bool> tabOwner, Func<SqlWriteChange, CostPurchasePaint?> project)
    {
        bool summary = mode == "summary";
        var tab = summary ? _scopedSummaryFinancial : _scopedMaterialsFinancial;
        var cursor = summary ? _scopedSummaryCursor : _scopedMaterialsCursor;
        var seen = summary ? _summaryFeedObserved : _materialsFeedObserved;
        var kinds = summary ? _summaryFeedKinds : _materialsFeedKinds;
        var parent = _scopedEstimateFinancial;
        var owner = _scopedCursor;
        var nonce = _scopedReadNonce;
        var session = _scopedSession;
        var connection = _sqlConnectionString;
        var contract = _contractId;
        if (column.IsReadOnly || tab is null || parent is null || owner is null || cursor is null || seen is null ||
            !FinancialBasisCurrent(parent,owner) || !FinancialBasisCurrent(tab,cursor) ||
            !cursor.IsCompletedContinuationOf(owner) || cursor.Version != owner.Version ||
            !seen.IsCompletedContinuationOf(cursor) || seen.Version != cursor.Version ||
            kinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind) != true ||
            parent.Original.Identity != tab.Original.Identity || tab.Original.Graph.OwnerId != contract ||
            parent.Original.FixtureNonce != nonce || tab.Original.FixtureNonce != nonce ||
            parent.Original.AddressedPurchases?.TryGetValue(id,out var proof) != true ||
            proof is null || !proof.MatchesDisplay(parent.Original,id,system,name,unit) || !CompanyRowAvailable(id,mode,addressed:true))
            return null;
        // The two publications may be different Snapshot transactions. Compare the native
        // operands actually used by this row; same generation AND watermark are required.
        var left = parent.Original.Graph.Cells;
        var right = tab.Original.Graph.Cells;
        bool Same(string field, out SqlWriteValue value)
        {
            var key = new SqlWriteTarget(SqlWriteEntity.Position,id,field);
            return left.TryGetValue(key,out value!) && right.TryGetValue(key,out var other) && value.Equals(other);
        }
        bool Number(string field, decimal? display, bool nullIsZero) =>
            Same(field,out var native) && (native.Value switch {
                null => nullIsZero ? display == 0m : display is null,
                double raw when double.IsFinite(raw) && Math.Abs(raw) < (double)decimal.MaxValue => Money.FromDouble(raw) == display,
                _ => false
            });
        if (!Same("formulas",out _) || !Number("purchase_price",plan,false) || !Number("qty",qty,true) || !Number("price",sale,true))
            return null;
        bool Owns() => !_detached && !_serverConflict && _scopedUnresolved is null && _saveError is null &&
            session == _scopedSession && connection == _sqlConnectionString && contract == _contractId && nonce == _scopedReadNonce &&
            ReferenceEquals(parent,_scopedEstimateFinancial) && ReferenceEquals(owner,_scopedCursor) &&
            ReferenceEquals(tab,summary ? _scopedSummaryFinancial : _scopedMaterialsFinancial) &&
            ReferenceEquals(cursor,summary ? _scopedSummaryCursor : _scopedMaterialsCursor) &&
            ReferenceEquals(cursor,summary ? _summaryFeedBasis : _materialsFeedBasis) &&
            ReferenceEquals(seen,summary ? _summaryFeedObserved : _materialsFeedObserved) &&
            ReferenceEquals(kinds,summary ? _summaryFeedKinds : _materialsFeedKinds) && tabOwner();
        return Owns() ? new(row,column,id,name,openText,parent,proof,Owns,project) : null;
    }

    private CostPurchaseEdit? CaptureMaterialsPurchase(DataGridBeginningEditEventArgs e)
    {
        if (ScopedMaterialsField(e.Column.Header?.ToString() ?? "") != "purchase_price" || _materialsMode != "kp" ||
            e.Row.Item is not MaterialsRow { IsGroup:false, IsSub:false, IsWork:false, IsSystemHeader:false, HasChildren:false,
                HasFact:false, Source:{ ParentId:null, Work:false, IsAreaSummary:false, Fact:null, NativeProcurementId:null, Supplier.Length:0 } source } row ||
            !MaterialsEditPolicy.CellAllowed(e.Column.Header!.ToString()!,false,MaterialsLocked,false) ||
            _materialsData is not {Locked:false} data || _materialsBusy || _materialsLoading ||
            _materialsSearchDirty || _materialsViewProjection.IsPending || _materialsSearchProjection.IsPending || _materialsProjection.IsPending ||
            !_materialsById.TryGetValue(row.PositionId,out var confirmed) || !ReferenceEquals(confirmed,source) ||
            source.Id!=row.PositionId || row.Name!=source.Name || row.Unit!=source.Unit ||
            row.QtyRaw!=source.Qty.ToString("0.############################",Ru) || row.Price!=source.Price ||
            row.Plan!=source.Plan || row.UnitCost!=source.UnitCost || row.CostRaw!=MaterialsPlanInput(source) ||
            _scopedMaterialsCells?.Numbers.ContainsKey((row.PositionId,"purchase_price")) == true ||
            MaterialsGrid is not {IsReadOnly:false} grid || !GridSelectionScope.IsCurrentRow(grid,row)) return null;
        var items=grid.ItemsSource; var load=_materialsLoadVersion; var order=_materialsOrderVersion;
        var paintOwner=new MaterialPaintOwner(_materialsFeedVisit,_contractId,_scopedReadNonce,data);
        bool Owns() => paintOwner.Current(this) && _materialsMode=="kp" && _materialsRevision==_serverRevision &&
            load==_materialsLoadVersion && order==_materialsOrderVersion && ReferenceEquals(source,row.Source) &&
            row.PositionId==source.Id && row.Name==source.Name && row.Unit==source.Unit && row.Plan==source.Plan &&
            row.UnitCost==source.UnitCost && row.Price==source.Price && row.CostRaw==MaterialsPlanInput(source) &&
            row.QtyRaw==source.Qty.ToString("0.############################",Ru) &&
            ReferenceEquals(items,grid.ItemsSource) && GridSelectionScope.IsCurrentRow(grid,row);
        CostPurchasePaint? Project(SqlWriteChange change)
        {
            var display=ProjectMaterialsMoney([change],"purchase_price",new Dictionary<long,CostMaterialsPosition>{{source.Id,source}},[row]).GetValueOrDefault(row);
            return display?.PreparedMoneyBatch is null ? null : new(() => Owns() ?
                PaintMaterialsCell(row,display.CostText,MaterialDisplayCell.Cost,paintOwner,display) : null);
        }
        return CaptureCostPurchase(row,e.Column,source.Id,source.SystemId,source.Name,source.Unit,source.Qty,source.Price,
            source.Plan,row.CostRaw,"materials",Owns,Project);
    }

    private CostPurchaseEdit? CaptureSummaryPurchase(DataGridBeginningEditEventArgs e)
    {
        if (SummaryColumnKey(e.Column)!="m_ucost" || _summaryMode!="kp" || !ScopedSummaryUnfiltered ||
            _estimate is not {Locked:false} || _summaryReadOnlyShape || !SummaryDisplayCurrent || _summarySupplierDialogOpen ||
            _summaryProjection.IsPending || _summarySearchProjection.IsPending || _summaryDeferredRows is not null ||
            e.Row.Item is not SummaryRow {Kind:"pos",IsTransport:false,IsWork:false,HasKids:false,IsFact:false,
                SupplierMixed:false,SupplierGroupKey:null,SupplierRaw.Length:0,MemberIds:[var id]} row ||
            id!=row.PositionId || !SummaryCommandPolicy.CanEdit(row.Kind,"m_ucost",false,false,1,id,false) ||
            _scopedSummaryNumbers?.Numbers.ContainsKey((id,"purchase_price")) == true ||
            SummaryGrid is not {IsReadOnly:false} grid || !GridSelectionScope.IsCurrentRow(grid,row) ||
            _costSummaryData is not {} data || !CostRowPreview.TryGetUniqueById(data.Rows,id,SqlServerCostSummary.PreviewRowId,out var native) ||
            native is not {ProcurementIdentityKnown:true, NativeProcurementId:null, FactPrice:null,Fact:false,Kids:false,Work:false,Supplier.Length:0} ||
            native.SystemId!=row.SystemId || native.Name!=row.Name || native.Unit!=row.Unit || row.QtyRaw!=NumberText.QtyText(native.Qty) ||
            row.PriceUnitRaw!=SummaryMoneyDisplay.Unit(native.UPrice,false,true).Raw ||
            row.CostUnitRaw!=SummaryMoneyDisplay.Unit(native.UCost,false,false,forceMissing:native.NoCost).Raw) return null;
        var visit=_summaryFeedVisit; var load=_summaryLoadVersion; var items=grid.ItemsSource;
        var owner=_scopedSummaryOwner; var filter=_summaryTransportFilterVersion;
        var qtyRaw=row.QtyRaw; var costRaw=row.CostUnitRaw; var saleRaw=row.PriceUnitRaw;
        bool Owns() => ReferenceEquals(owner,_scopedCursor) && ReferenceEquals(owner,_scopedSummaryOwner) &&
            _visibleEstimateMode=="summary" && _summaryMode=="kp" && visit==_summaryFeedVisit && load==_summaryLoadVersion &&
            _summaryRevision==_serverRevision && filter==_summaryTransportFilterVersion && ScopedSummaryUnfiltered &&
            ReferenceEquals(data,_costSummaryData) && ReferenceEquals(items,grid.ItemsSource) &&
            row.MemberIds is [var current] && current==id && row.PositionId==id && row.Name==native.Name && row.Unit==native.Unit &&
            row.QtyRaw==qtyRaw && row.PriceUnitRaw==saleRaw && row.CostUnitRaw==costRaw && GridSelectionScope.IsCurrentRow(grid,row);
        CostPurchasePaint? Project(SqlWriteChange change)
        {
            // Use the reader's rounding and fact/plan rules, on one already proven row.
            var money=SqlServerCostSummary.PreparedMoneyRows(data with {Rows=[native]},[id],[change]);
            if (money.GetValueOrDefault(id) is not {} post) return null;
            var shown=SummaryRowFromRec(ToRec(post),SummaryMissingSelected(),row.IsOdd,row.IsIndented);
            Action<PendingCellOutcome>? Begin()
            {
                if (!Owns()) return null;
                if (_scopedCellBurst is null) ClearSummarySalePreview(_summarySalePreviewOwner);
                if (!Owns()) return null;
                var token=_summarySalePreviewOwner ??= new([]);
                var complete=row.BeginSalePricePreview(shown.CostUnitText,"m_ucost",marked:shown.CostMark,money:new(()=>shown));
                if (!Owns() || !ReferenceEquals(token,_summarySalePreviewOwner)) { complete(PendingCellOutcome.Rejected); return null; }
                token.Cells.Add(complete);
                return complete; // only this row's callback consumes its receipt
            }
            return new(Begin, prepared => Owns() && prepared.Adapter is SqlFinancialGraphCommand {IsAddressedPurchase:true} &&
                prepared.Intent.Changes.Contains(change) ? WithSummaryAggregate(null,prepared,money) : null);
        }
        return CaptureCostPurchase(row,e.Column,id,row.SystemId,row.Name,row.Unit,native.Qty,native.UPrice,native.Plan,
            row.CostUnitRaw,"summary",Owns,Project);
    }

    // Null means the independently admitted old editor handles this input (e.g. formula).
    // Stale or refused proof is never replaced with a fresh original on commit.
    private bool? EndCostPurchase(CostPurchaseEdit edit, DataGridCellEditEndingEventArgs e)
    {
        if (!ReferenceEquals(edit.Row,e.Row.Item) || !ReferenceEquals(edit.Column,e.Column) || !edit.Owner() ||
            GridEditInteraction.FindTextEditor(e.EditingElement) is not {} editor) return false;
        var input=editor.Text;
        if (input==edit.OpenText) return true;
        if (!edit.Proof.TryLiteral(edit.Parent.Original,input,out var price) || price is null) return null;
        if (edit.Project(price) is not {} paint) return false;
        return QueueCompanyRow(edit.Row,edit.Id,edit.Name,input,edit.Parent,edit.Proof,edit.Owner,paint.Begin,paint.Prepared);
    }
}
