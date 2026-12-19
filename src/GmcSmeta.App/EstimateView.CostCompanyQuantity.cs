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
            !ScopedSummaryInputReady(estimate) || _scopedSummaryCursor is not { IsPartial:false } cursor ||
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
        return SubmitScopedCostCompanyQuantityAsync(basis,editor.Ids,"Материалы: "+row.Name,input,
            preserveEmptyAsZero:true,ownerCurrent:Current);
    }

    private Task SubmitScopedSummaryCompanyQuantityAsync(ScopedSummaryInlineEdit edit,string input)
    {
        var basis=edit.CompanyQuantityBasis!;
        bool Current()=>edit.Field=="qty" && ReferenceEquals(basis,_scopedSummaryFinancial) &&
            FinancialBasisCurrent(basis,_scopedSummaryCursor) && ScopedSummaryInlineAdmissionCurrent(edit);
        return SubmitScopedCostCompanyQuantityAsync(basis,edit.MemberIds,"Сводная: "+edit.Row.Name,input,
            preserveEmptyAsZero:false,ownerCurrent:Current);
    }

    private async Task SubmitScopedCostCompanyQuantityAsync(ScopedFinancialBasis basis,long[] ids,string name,string input,
        bool preserveEmptyAsZero,Func<bool> ownerCurrent)
    {
        var session=_scopedSession;
        var connection=_sqlConnectionString;
        var recovery=_cellRecovery.Begin(ids,"qty",input,name);
        var preparing=false;
        bool Current()=>session==_scopedSession && connection==_sqlConnectionString && ownerCurrent();
        try
        {
            if(!Current()) throw new SqlWriteDependencyException("Изменился исходный снимок количества.");
            _scopedWritePending=true;
            preparing=true;
            SetStatus("Подготовка изменения количества…",false);
            var position=ids.Single();
            var value=preserveEmptyAsZero && string.IsNullOrWhiteSpace(input) ? "0" : input;
            var prepared=await Task.Run(()=>
            {
                var command=SqlFinancialGraphCommand.CreateDirectCompanyQuantity(basis.Original,position,value,Guid.NewGuid(),session);
                return SqlWriteExecutor.Prepare(command.Intent,command);
            });
            _scopedWritePending=false;
            preparing=false;
            if(!Current()) throw new SqlWriteDependencyException("Исходная строка изменилась. Ввод сохранён для восстановления.");
            await SubmitScopedCellAsync(prepared,ids,name,"qty",input,ownerBeforeAdmission:Current);
        }
        catch(Exception ex)
        {
            _cellRecovery.RecordFailure(recovery,false,ex.Message);
            SetStatus(ex.Message,true);
            ScheduleCellRecoveryReport();
        }
        finally { if(preparing) _scopedWritePending=false; }
    }
}
