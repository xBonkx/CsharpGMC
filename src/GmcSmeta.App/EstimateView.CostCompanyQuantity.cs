using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Do not infer native SQL values from formatted grid text. The display
    // comparison only establishes which Snapshot owns this editor.
    private static bool CostCompanyQuantityMatches(ScopedFinancialBasis basis,long id,long system,
        string name,string unit,decimal quantity)
    {
        if(!SqlFinancialGraphCommand.SupportsDirectCompanyQuantity(basis.Original,id)) return false;
        var cells=basis.Original.Graph.Cells;
        object? Native(string field)=>cells.TryGetValue(new(SqlWriteEntity.Position,id,field),out var value)
            ? value.Value : null;
        return Equals(Native("system_id"),system) && string.Equals((string?)Native("name") ?? "",name,StringComparison.Ordinal) &&
            string.Equals((string?)Native("unit") ?? "",unit,StringComparison.Ordinal) &&
            cells.TryGetValue(new(SqlWriteEntity.Position,id,"qty"),out var raw) &&
            (raw.Value switch
            {
                null=>quantity==0m,
                double value when double.IsFinite(value)=>Money.FromDouble(value)==quantity,
                _=>false
            });
    }

    private ScopedFinancialBasis? ScopedMaterialsCompanyQuantityBasis(MaterialsRow row,string field,SqlWriteFeedCursor cursor)
    {
        if(field!="qty" || _materialsMode!="kp" || row.IsGroup || row.IsSub ||
            row.Source is not { ParentId:null, Work:false, IsAreaSummary:false, Fact:null, NativeProcurementId:null } source ||
            row.PositionId<=0 || source.Id!=row.PositionId ||
            !_materialsById.TryGetValue(row.PositionId,out var projected) || !ReferenceEquals(source,projected) ||
            _scopedMaterialsCells?.Numbers.ContainsKey((row.PositionId,"qty"))==true ||
            _scopedMaterialsFinancial is not { } basis || !FinancialBasisCurrent(basis,cursor))
            return null;
        return string.Equals(row.QtyRaw,source.Qty.ToString("0.############################",Ru),StringComparison.Ordinal) &&
            CostCompanyQuantityMatches(basis,row.PositionId,source.SystemId,source.Name,source.Unit,source.Qty) ? basis : null;
    }

    private ScopedFinancialBasis? ScopedSummaryCompanyQuantityBasis(SummaryRow row,string column,EstimateDocument estimate)
    {
        if(column!="qty" || _summaryMode!="kp" || estimate.Locked || row.Kind!="pos" ||
            row.IsTransport || row.IsWork || row.HasKids || row.IsFact || row.SupplierGroupKey is not null ||
            row.PositionId<=0 || row.MemberIds.Length!=1 || row.MemberIds[0]!=row.PositionId ||
            !(ScopedSummaryInputReady(estimate) || _scopedCellBurst?.CompanyRows is not null &&
                CompanyQuantityAvailable(row.PositionId,"summary") && !_summaryReadOnlyShape && SummaryDisplayCurrent &&
                !_summaryProjection.IsPending && !_summarySearchProjection.IsPending && _summaryDeferredRows is null) ||
            _scopedSummaryCursor is not { IsPartial:false } cursor ||
            _summaryFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind)!=true ||
            _scopedSummaryNumbers?.Numbers.ContainsKey((row.PositionId,"qty"))==true ||
            _scopedSummaryFinancial is not { } basis || !FinancialBasisCurrent(basis,cursor))
            return null;
        var projected=SummaryRecs.FirstOrDefault(source=>source.Id==row.PositionId);
        return projected is { Fact:false, Kids:false, Work:false } && projected.SystemId==row.SystemId &&
            string.Equals(projected.Name,row.Name,StringComparison.Ordinal) &&
            string.Equals(projected.Unit,row.Unit,StringComparison.Ordinal) &&
            string.Equals(NumberText.QtyText(projected.Qty),row.QtyRaw,StringComparison.Ordinal) &&
            CostCompanyQuantityMatches(basis,row.PositionId,row.SystemId,row.Name,row.Unit,projected.Qty) ? basis : null;
    }

    private Task SubmitScopedMaterialsCompanyQuantityAsync(ScopedMaterialsEditor editor,string input)
    {
        var row=editor.Row;
        var basis=editor.CompanyQuantityBasis!;
        var source=row.Source;
        var grid=MaterialsGrid;
        var items=grid?.ItemsSource;
        var owner=_scopedCursor;
        var observed=_materialsFeedObserved;
        var kinds=_materialsFeedKinds;
        var order=_materialsOrderVersion;
        var load=_materialsLoadVersion;
        bool Current()=>grid is not null && !_detached && _visibleEstimateMode=="materials" && MaterialsPanel.IsVisible &&
            editor.Nonce==_scopedReadNonce && editor.Contract==_contractId && _materialsRevision==_serverRevision &&
            editor.Visit==_materialsFeedVisit && load==_materialsLoadVersion && order==_materialsOrderVersion &&
            ReferenceEquals(row.Source,source) && ReferenceEquals(editor.Snapshot,_materialsData) &&
            ReferenceEquals(editor.Originals,_scopedMaterialsCells) && ReferenceEquals(owner,_scopedCursor) &&
            ReferenceEquals(editor.Cursor,_scopedMaterialsCursor) && ReferenceEquals(observed,_materialsFeedObserved) &&
            ReferenceEquals(kinds,_materialsFeedKinds) && _materialsMode=="kp" &&
            ReferenceEquals(grid,MaterialsGrid) && ReferenceEquals(items,grid.ItemsSource) &&
            GridSelectionScope.IsCurrentRow(grid,row) && row.PositionId==editor.Ids[0] &&
            !_materialsSearchDirty && !_materialsViewProjection.IsPending &&
            !_materialsSearchProjection.IsPending && !_materialsProjection.IsPending &&
            ReferenceEquals(basis,ScopedMaterialsCompanyQuantityBasis(row,"qty",editor.Cursor));
        // Materials has historically treated an empty numeric edit as zero.
        return SubmitScopedCostCompanyQuantityAsync(row,basis,editor.Ids,"Материалы: "+row.Name,input,
            preserveEmptyAsZero:true,ownerCurrent:Current);
    }

    private Task SubmitScopedSummaryCompanyQuantityAsync(ScopedSummaryInlineEdit edit,string input)
    {
        var basis=edit.CompanyQuantityBasis!;
        bool Current()=>edit.Field=="qty" && ReferenceEquals(basis,_scopedSummaryFinancial) &&
            FinancialBasisCurrent(basis,_scopedSummaryCursor) && ScopedSummaryInlineAdmissionCurrent(edit);
        return SubmitScopedCostCompanyQuantityAsync(edit.Row,basis,edit.MemberIds,"Сводная: "+edit.Row.Name,input,
            preserveEmptyAsZero:false,ownerCurrent:Current);
    }

    private Action<PendingCellOutcome> BeginCostTabQuantityPreview(object row, string value)
    {
        if (SqlServerDatabase.ValidateCellInput("qty", value, out _, out _, out var quantity) is { } error)
            throw new ArgumentException(error);
        return BeginCostTabIdentityPreview(row, "qty", NumberText.QtyText(quantity ?? 0m));
    }

    private Action<PendingCellOutcome>? BeginPreparedCostTabQuantityPreview(object row, IReadOnlyList<long> ids,
        SqlWritePreparedCommand prepared)
    {
        if (ids is not [var id] || (prepared.Adapter is not SqlPurchasePriceKeyCommand { Field: SqlPositionNumericField.Quantity } &&
            !(prepared.Adapter is SqlEstimateIdentityCommand {IsLinkedIndependentQuantity:true} linked &&
                ReferenceEquals(prepared.Intent,linked.Intent) && prepared.Intent.Changes is [var change] &&
                change.Target==new SqlWriteTarget(SqlWriteEntity.Position,id,"qty") && change.Desired.Value is double) &&
            SqlServerCostSummary.IsolatedGraphMoneyField(prepared, prepared.Intent.Changes, id) != "qty") ||
            (row is MaterialsRow m ? m.PositionId : row is SummaryRow s ? s.PositionId : 0) != id)
            return null;
        var text = MaterialsMerge.PreparedCellText(prepared.Intent.Changes, ids, "qty");
        if (text is null) return null;
        if (row is SummaryRow summary && _costSummaryData is { } data)
        {
            var money = SqlServerCostSummary.PreparedMoneyRows(data, ids, prepared.Intent.Changes);
            return WithSummaryAggregate(BeginCostTabIdentityPreview(row, "qty", text, SummaryMoneyForDisplay(summary, money,prepared)), prepared, money);
        }
        var quantity = BeginCostTabIdentityPreview(row, "qty", text);
        if (row is not MaterialsRow material || BeginMaterialQuantityMoney(material, ids, prepared) is not { } moneyPreview) return quantity;
        return outcome => { quantity(outcome); moneyPreview(outcome); };
    }

    // A prepared scalar already has its original native value. Paint only when the
    // same editor reaches the FIFO, without waiting for SQL or changing that proof.
    private Task SubmitScalarCostTabQuantityAsync(SqlWritePreparedCommand prepared, IReadOnlyList<long> ids,
        string name, string input, object row, Func<bool> current)
    {
        Action<PendingCellOutcome>? preview = null;
        return SubmitScopedCellAsync(prepared, ids, name, "qty", input, ownerBeforeAdmission: current,
            cellOutcome: outcome => NotifyPendingCellOutcome(preview, outcome),
            displayAccepted: () => { if (current()) preview = BeginPreparedCostTabQuantityPreview(row, ids, prepared); });
    }

    private async Task SubmitScopedCostCompanyQuantityAsync(object row,ScopedFinancialBasis basis,long[] ids,string name,string input,
        bool preserveEmptyAsZero,Func<bool> ownerCurrent)
    {
        var session=_scopedSession;
        var connection=_sqlConnectionString;
        var recovery=_cellRecovery.Begin(ids,"qty",input,name);
        var preparing=false;
        Action<PendingCellOutcome>? preview=null;
        bool Current()=>session==_scopedSession && connection==_sqlConnectionString && ownerCurrent();
        try
        {
            if(!Current()) throw new SqlWriteDependencyException("Изменился исходный снимок количества.");
            if (OrdinaryEstimateMoneyOwner && ids is [var root])
            {
                var literal = preserveEmptyAsZero && string.IsNullOrWhiteSpace(input) ? "0" : input;
                if (!QueueCompanyQuantity(row, root, name, literal, basis))
                    throw new SqlWriteDependencyException("Изменился исходный снимок количества.");
                return;
            }
            _scopedWritePending=true;
            preparing=true;
            SetStatus("Подготовка изменения количества…",false);
            var position=ids.Single();
            var value=preserveEmptyAsZero && string.IsNullOrWhiteSpace(input) ? "0" : input;
            if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("Количество не может быть пустым.");
            preview=BeginCostTabQuantityPreview(row,value);
            var prepared=await Task.Run(()=>
            {
                var command=SqlFinancialGraphCommand.CreateDirectCompanyQuantity(basis.Original,position,value,Guid.NewGuid(),session);
                return SqlWriteExecutor.Prepare(command.Intent,command);
            });
            _scopedWritePending=false;
            preparing=false;
            if(!Current()) throw new SqlWriteDependencyException("Исходная строка изменилась. Ввод сохранён для восстановления.");
            // Keep the immediate text while preparing. Once accepted, its exact native projection
            // owns the same cell slot, dependent amounts and terminal outcome.
            var settle = preview;
            preview = outcome => settle(outcome);
            await SubmitScopedCellAsync(prepared,ids,name,"qty",input,ownerBeforeAdmission:Current,cellOutcome:preview,
                displayAccepted: () => { if (Current()) settle = BeginPreparedCostTabQuantityPreview(row, ids, prepared) ?? settle; });
        }
        catch(Exception ex)
        {
            NotifyPendingCellOutcome(preview,PendingCellOutcome.Rejected);
            _cellRecovery.RecordFailure(recovery,false,ex.Message);
            SetStatus(ex.Message,true);
            ScheduleCellRecoveryReport();
        }
        finally { if(preparing) _scopedWritePending=false; }
    }
}
