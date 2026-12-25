using System.ComponentModel;
using System.Windows.Controls;
using Microsoft.Data.SqlClient;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private static bool IsSummaryWorkReadback(SqlPurchasePriceKeyCommand writer) =>
        writer.Field is (SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell) &&
        (writer.IsOwnedSummarySupplierWorkCost || writer.RequiresOwnedSummaryWorkJournalProof || writer.RequiresOwnedSummarySaleJournalProof);

    private AddressedCostRead? CaptureConfirmedSummaryWorkRead(ScopedFinancialBasis? parent,SqlWriteFeedCursor? floor,
        (SqlWritePreparedCommand Command,SqlWriteReceipt Receipt,bool HistoryOwnerCurrent)? pending)
    {
        if(pending is not {HistoryOwnerCurrent:true,Command.Adapter:SqlPurchasePriceKeyCommand writer} own || !IsSummaryWorkReadback(writer) ||
            !OrdinaryEstimateMoneyOwner || _doc.CompanyId is not null || _visibleEstimateMode!="summary" ||
            !SummaryDisplayOwnerCurrent || _scopedCursor is null || floor is null || !ReferenceEquals(floor,_scopedCursor) ||
            parent is null || !ReferenceEquals(parent.Cursor,floor) || _scopedEstimateIdentity?.Owner!=parent.Original.Identity ||
            _scopedCells is not {} cells || _estimate is not {} document || _scopedSummaryFinancial is not {} financial ||
            _scopedSummaryCursor is not {} cursor || !ReferenceEquals(cursor,financial.Cursor) || !cursor.IsSameCompletedCheckpoint(floor) ||
            _summaryFeedObserved?.IsSameCompletedCheckpoint(floor)!=true || !ReferenceEquals(cursor,_summaryFeedBasis) ||
            _scopedFeedKinds is not {} kinds || _summaryFeedKinds?.SetEquals(kinds)!=true || !kinds.Contains(writer.Kind) ||
            !ReferenceEquals(_scopedSummaryOwner,floor) || !ReferenceEquals(writer.Intent,own.Command.Intent))return null;
        var nonce=_scopedReadNonce;var contract=_contractId;var connection=_sqlConnectionString;var session=_scopedSession;
        bool Owner()=>!_detached && nonce==_scopedReadNonce && contract==_contractId && connection==_sqlConnectionString &&
            session==_scopedSession && !_serverConflict && _scopedUnresolved is null;
        return CaptureAddressedSummaryRead(parent,new(document,cells,[(writer,own.Receipt)]),floor,session,Owner,work:true);
    }

    private static AddressedCostReadback? PrepareConfirmedSummaryWorkRead(SqlConnection conn,SqlTransaction tx,string nonce,
        AddressedCostRead source,ScopedFinancialBasis terminal,EstimateDocument document,SqlWriteFeedPage page,
        IReadOnlySet<string> kinds,IReadOnlyDictionary<(long,string),SqlScopedNumericCell>? native,CancellationToken token)
    {
        if(source.Summary is not {} summary || source.Readback.Writes is not [(SqlPurchasePriceKeyCommand writer,var receipt)] ||
            !IsSummaryWorkReadback(writer) || native is null || writer.FixtureNonce!=nonce || writer.Intent.ProtocolEpoch!=terminal.Cursor.ProtocolEpoch ||
            writer.Intent.ClientSessionId!=source.Session || receipt.ClientSessionId!=source.Session || receipt.GeneratedIdentity is not null ||
            !source.Kinds.SetEquals(kinds) || !page.Cursor.IsSameCompletedCheckpoint(terminal.Cursor) ||
            !page.ProvesCellWrites(source.Parent.Cursor,[receipt],exactFifo:true) || !writer.MatchesOwnedReadback(receipt,native))return null;
        if(!writer.IsOwnedSummarySupplierWorkCost && !writer.MatchesOrdinarySummaryWorkReadback(conn,tx,receipt,native,token))return null;
        var old=summary.Original;var before=source.Parent.Original;var after=terminal.Original;var tab=source.Tab.Original;
        if(old.Numbers is not {} numbers || !ReferenceEquals(old.Financial,source.Tab) || source.Tab.FinancialRoots is not null || source.Tab.EstimateSales is not null ||
            source.Tab.LinkedPriceSeries is not null || tab.SummaryLink is not null || tab.HistoricalSale is not null || tab.AddressedPurchases is not null ||
            tab.IndependentCompanyQuantities is not null || before.Identity is not {Kind:"kp",Schema32Fixture:true,Locked:false,CompanyId:null,StageOf:null,
                AgreementId:null,BaseContractId:null} owner || tab.Identity!=owner || after.Identity!=owner ||
            !before.EstimateCells || !after.EstimateCells || tab.EstimateCells || before.FixtureNonce!=nonce || after.FixtureNonce!=nonce || tab.FixtureNonce!=nonce ||
            !SqlLinkedFinancialGraph.HasOwnLeafTermsBasis(before.Graph,owner) || !SqlLinkedFinancialGraph.Same(before.Graph,tab.Graph) ||
            before.Graph.Cells.Count!=after.Graph.Cells.Count || source.Readback.Document.Totals!=document.Totals ||
            old.Data.DocumentTotals!=document.Totals || old.Data.SmrContract!=document.Totals.Smr ||
            old.Data.RoundClientRows!=document.RoundRows || old.Data.RowRounding!=document.RowRounding ||
            !EstimateReader.SameFinancialReuseTerms(source.Readback.Document,document) || !CostSummaryOrigin.Matches(old.Data,conn,document.ContractId))return null;
        var column=SqlPositionNumericPolicy.Column(writer.Field);var mask=SqlPositionFeedProjection.GroupFor(column);
        var changes=receipt.Changes.ToDictionary(c=>c.Target);var ids=writer.PositionIds.ToHashSet();
        if(ids.Count!=changes.Count || ids.Count is <1 or >SqlNoteWriteBaseline.MaxRefreshPositions ||
            changes.Keys.Any(t=>t.Entity!=SqlWriteEntity.Position || t.Field!=column || !ids.Contains(t.Id) || !before.Graph.Cells.ContainsKey(t)))return null;
        // Already-authoritative parent graph, exact affected scalar(s), every
        // remaining native field unchanged. No second full graph reader.
        foreach(var (target,raw) in before.Graph.Cells)
        {
            token.ThrowIfCancellationRequested();
            if(!after.Graph.Cells.TryGetValue(target,out var actual) ||
                (changes.TryGetValue(target,out var delta) ? !raw.Equals(delta.Before) || !actual.Equals(delta.After) : !raw.Equals(actual)))return null;
        }
        var procurement=new Dictionary<long,long>();
        var updatedNumbers=new Dictionary<(long,string),SqlScopedNumericCell>(numbers.Numbers);
        foreach(var id in ids)
        {
            var delta=changes[new(SqlWriteEntity.Position,id,column)];
            if(!CostRowPreview.TryGetUniqueById(old.Data.Rows,id,SqlServerCostSummary.PreviewRowId,out var row,token) ||
                row is not {ProcurementIdentityKnown:true,Work:false,Kids:false,NativeComponents:{Complete:true,Count:0},NativeCostValues:{} cost,NativeSaleValues:not null} ||
                !cost.SupplierKnown || !Totals.NativeClientValues.Bits(delta.Before.Value,out var raw) ||
                (column=="work_cost"?cost.WorkCost:cost.WorkSell)!=raw ||
                !numbers.Numbers.TryGetValue((id,column),out var cell) || !cell.Value.Equals(delta.Before) || cell.FormulaEvidence.Value is not null ||
                !native.TryGetValue((id,column),out var now) || !now.Value.Equals(delta.After) || now.FormulaEvidence.Value is not null ||
                !SqlPlainPositionRead.SameIdentity(cell.Identity,now.Identity))return null;
            if(row.NativeProcurementId is long key && (key<=0 || !procurement.TryAdd(key,id)))return null;
            updatedNumbers[(id,column)]=now;
        }
        var view=SqlNoteFeedView.ForFinancialRows(owner.ContractId,ids,procurement);
        var observed=SqlServerCostSummary.ReadFinancialRootRows(conn,tx,view,ids,token,roundClientRows:old.Data.RoundClientRows);
        foreach(var row in observed)
        {
            var delta=changes[new(SqlWriteEntity.Position,row.Id,column)];
            if(row.NativeCostValues is not {} cost || !Totals.NativeClientValues.Bits(delta.After.Value,out var raw) ||
                (column=="work_cost"?cost.WorkCost:cost.WorkSell)!=raw)return null;
        }
        if(SqlServerCostSummary.TryPatchPlanningRows(old.Data,ids.ToDictionary(id=>id,_=>mask),observed,out _,token) is not {} projected)return null;
        var financial=source.Tab with {Cursor=terminal.Cursor,Original=tab with {Graph=after.Graph}};
        var numbered=old.NumberedPlan is {} plan?AdvanceOrdinarySummaryPlanRole(plan,source.Tab,terminal):null;
        if(old.NumberedPlan is not null && numbered is null)return null;
        // Work fields do not change plan operands, supplier/procurement identity
        // or eligibility. But the SMR transfer source SHA includes work_sell.
        var transfer=old.Transfer;var articles=old.Articles;
        if(writer.Field==SqlPositionNumericField.WorkSell && kinds.Contains(SqlSystemSmrTransferCommand.FixtureKind))
        {
            transfer=SqlSystemSmrTransferOriginal.Read(conn,tx,owner.ContractId,token,schema32Fixture:true,
                includeTransportNote:kinds.Contains(SqlTotalsArticleCommand.FixtureKind));
            if(transfer.ProtocolEpoch!=terminal.Cursor.ProtocolEpoch || transfer.Identity.LegalOwner!=owner)return null;
            if(kinds.Contains(SqlTotalsArticleCommand.FixtureKind))articles=transfer.Identity;
        }
        (string,OrdinarySalePublication<CostSummaryRow>)? sales=null;
        if(old.OrdinarySales is {} proven)
        {
            var items=new List<(CostSummaryRow,OrdinarySaleEvidence)>();
            for(int i=0;i<old.Data.Rows.Count;i++)
                if(proven.Publication.For(old.Data,source.Tab.Cursor,old.Data.Rows[i]) is {} sale)items.Add((projected.Rows[i],sale));
            sales=(proven.Nonce,new(projected,terminal.Cursor,items));
        }
        var snapshot=old with {Data=projected,Numbers=numbers with {Numbers=updatedNumbers},Financial=financial,
            NumberedPlan=numbered,Transfer=transfer,Articles=articles,OrdinarySales=sales};
        var prepared=PrepareSummaryProjection(projected,summary.Options,token,summary.Cache);
        return new(source,terminal,Summary:snapshot,SummaryProjection:prepared);
    }

    // WPF's row transaction can outlive CellEditEnding. Remember only the row
    // whose exact positions were submitted; an idle retry must not commit a
    // row belonging to a later editor, visit, or selected document.
    private Action? CaptureScopedSummaryAckIdleRow(EstimateDocument document,
        SqlWriteFeedCursor cursor, IReadOnlyList<long>? positions)
    {
        if (_visibleEstimateMode != "summary" || positions is not { Count: > 0 } ||
            SummaryGrid is not { IsLoaded: true, IsVisible: true } grid ||
            grid.Items is not IEditableCollectionView
                { IsEditingItem: true, IsAddingNew: false, CurrentEditItem: SummaryRow row } ||
            !positions.SequenceEqual(row.MemberIds) ||
            _scopedSummaryCursor is not { IsPartial: false } summary ||
            _costSummaryData is not { } data)
            return null;

        var visit = _summaryFeedVisit;
        var load = _summaryLoadVersion;
        var session = _scopedSession;
        var nonce = _scopedReadNonce;
        var connection = _sqlConnectionString;
        return CaptureCostGridIdleRow(grid, row, () => !_detached && IsLoaded && _visibleEstimateMode == "summary" &&
            grid.IsLoaded && grid.IsVisible && ReferenceEquals(grid, SummaryGrid) &&
            session == _scopedSession && nonce == _scopedReadNonce && connection == _sqlConnectionString &&
            visit == _summaryFeedVisit && load == _summaryLoadVersion &&
            ReferenceEquals(document, _estimate) && ReferenceEquals(cursor, _scopedCursor) &&
            ReferenceEquals(summary, _scopedSummaryCursor) && ReferenceEquals(data, _costSummaryData));
    }

    private Action? CaptureCostGridIdleRow(DataGrid grid, object row, Func<bool> ownerCurrent)
    {
        if (grid.Items is not IEditableCollectionView { IsEditingItem: true, IsAddingNew: false } items ||
            !ReferenceEquals(items.CurrentEditItem, row)) return null;
        var source = grid.ItemsSource; var cell = grid.CurrentCell;
        bool SameOwner() => ownerCurrent() && ReferenceEquals(grid.ItemsSource, source) && ReferenceEquals(grid.Items, items) &&
            grid.CurrentCell.Equals(cell) && _saveAwaitingReadback && !_serverConflict &&
            _saveError is null && _scopedUnresolved is null && !_scopedWritePending &&
            Volatile.Read(ref _pendingWrites) == 0 && ScopedQueuePending == 0 &&
            !_refreshing && _reloadCancellation is null;
        return () =>
        {
            bool OwnsIdleRow() => SameOwner() &&
                (!items.IsEditingItem || ReferenceEquals(items.CurrentEditItem, row)) &&
                GridEditInteraction.EditingCellContent(grid) is null;
            // Another Loaded callback may already have completed this row.
            if (!items.IsEditingItem || !OwnsIdleRow()) return;
            try { GridEditInteraction.FinishIdleRowEdit(grid, OwnsIdleRow); }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        };
    }
}
