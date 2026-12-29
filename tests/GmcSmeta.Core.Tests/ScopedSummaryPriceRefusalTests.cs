namespace GmcSmeta.Core.Tests;

public sealed class ScopedSummaryPriceRefusalTests
{
    [Fact]
    public void RejectedSummaryPriceExplainsActualInvoiceAndUnadmittedNativeEvidence()
    {
        var source = File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(), "EstimateView.CostSummary.cs"));
        var start = source.IndexOf("private string SummaryUnavailableEditReason", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = source.IndexOf("internal void SummaryGrid_BeginningEdit", start, StringComparison.Ordinal);
        Assert.True(end > start);
        var reason = source[start..end];
        Assert.Contains("_scopedReadNonce is not null", reason);
        Assert.Contains("column == \"m_ucost\" && row.IsFact", reason);
        Assert.Contains("плановый закуп здесь не меняется", reason);
        Assert.Contains("ScopedSummaryInputReady(estimate)", reason);
        Assert.Contains("FinancialBasisCurrent(basis, _scopedSummaryCursor)", reason);
        Assert.Contains("CompanyId: > 0", reason);
        Assert.Contains("column is (\"m_ucost\" or \"w_ucost\" or \"w_usell\")", reason);
        Assert.DoesNotContain("SqlWriteExecutor", reason);

        var begin = source[end..source.IndexOf("internal void SummaryGrid_PreparingCellForEdit", end, StringComparison.Ordinal)];
        Assert.Contains("!SummaryCellAllowed(row, column)", begin);
        Assert.Contains("e.Cancel = true;", begin);
        Assert.Contains("SummaryUnavailableEditReason(e.Row.Item as SummaryRow, column)", begin);
    }
    [Fact]
    public void ProtectedComposedQuantityExplainsRefusalWithoutChangingSingleRootAdmission()
    {
        var source = File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(), "EstimateView.CostSummary.cs"));
        var start=source.IndexOf("private string? SummaryFamilyQuantityRefusalReason",StringComparison.Ordinal);
        var reason=source[start..source.IndexOf("private string SummaryUnavailableEditReason",start,StringComparison.Ordinal)];
        Assert.Contains("_scopedReadNonce is null || (column!=\"qty\" && column!=\"m_ucost\")",reason);
        Assert.Contains("_summaryMode!=\"kp\"",reason);
        Assert.Contains("!_isKp || _doc.IsStage || _estimate is not {Locked:false}",reason);
        Assert.Contains("Kind:\"pos\",IsTransport:false,SupplierGroupKey:null,MemberIds:[var member]",reason);
        Assert.Contains("member<=0 || member!=row.PositionId",reason);
        Assert.Contains("!SummaryRowMounted(row) || !SummaryDisplayOwnerCurrent",reason);
        Assert.Contains("native.NativeComponents is not {Complete:true,Count:>0}",reason);
        var derived=reason.IndexOf("if(SummaryKnownDerivedArea(row,column))",StringComparison.Ordinal);
        Assert.True(derived>=0&&derived<reason.IndexOf("native.NativeComponents is not {Complete:true,Count:>0}",StringComparison.Ordinal));
        Assert.Contains("Площадь м² рассчитывается автоматически. В Смете раскройте строку стрелкой и измените количество или м² за ед. вложенных позиций.",reason);
        Assert.Contains("native.Kids!=row.HasKids",reason);
        Assert.Contains("if(column==\"m_ucost\")",reason);
        Assert.Contains("row.IsWork || row.IsFact || native is not { ProcurementIdentityKnown:true, NativeProcurementId:>0, FactPrice:null }",reason);
        Assert.Contains("!SummaryKnownDerivedArea(row,\"qty\")",reason);
        Assert.Contains("!DerivedPurchaseRoute(identity,root,member,row.SystemId,row.Name,row.Unit)",reason);
        Assert.Contains("return DerivedPurchaseRefusalMessage;",reason);
        Assert.DoesNotContain("HasKids:true",reason);
        Assert.Contains("SummaryDisplayLookup(data).Rows",reason);
        Assert.Contains("Количество составной позиции в Сводной пока нельзя изменить: требуется проверка дочерних строк.",reason);
        var admission=source[source.IndexOf("private bool SummaryCellAllowed",StringComparison.Ordinal)..
            source.IndexOf("internal readonly record struct SummaryEditSelector",StringComparison.Ordinal)];
        Assert.DoesNotContain("SummaryFamilyQuantityRefusalReason",admission);
        Assert.Contains("return ScopedSummaryNumericReady(row,column,estimate) || Refused(\"numeric_native_role\");",admission);
        Assert.True(GmcSmeta.Core.Domain.SummaryCommandPolicy.CanEdit("pos","qty",false,false,1,123,false));
        var begin=source[source.IndexOf("internal void SummaryGrid_BeginningEdit",StringComparison.Ordinal)..
            source.IndexOf("internal void SummaryGrid_PreparingCellForEdit",StringComparison.Ordinal)];
        Assert.Contains("ShowSummaryFamilyQuantityRefusal(e,familyReason)",begin);
        Assert.Contains("ShowSummaryFamilyQuantityRefusal(e,pendingFamilyReason)",begin);
        Assert.Contains("ShowSummaryFamilyQuantityRefusal(e,refusedFamilyReason)",begin);
        Assert.Contains("SummaryView?.ShowQuantityRefusal(e,reason)",reason);
        Assert.DoesNotContain("new ToolTip",reason);
        var panel=File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(),"EstimateSummaryPanel.xaml.cs"));
        var xaml=File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(),"EstimateSummaryPanel.xaml"));
        Assert.Contains("SummaryTitle.Visibility=Visibility.Hidden",panel);
        Assert.Contains("SummaryQuantityRefusal.Visibility=Visibility.Visible",panel);
        Assert.Contains("SummaryTitle.Visibility=Visibility.Visible",panel);
        Assert.Contains("SummaryGrid.CurrentCellChanged",panel);
        Assert.Contains("e.HorizontalChange!=0 || e.VerticalChange!=0",panel);
        Assert.Contains("SummaryGrid.UnloadingRow",panel);
        Assert.Contains("x:Name=\"SummaryQuantityRefusal\" Grid.Column=\"0\"",xaml);
        Assert.Contains("TextWrapping=\"Wrap\" LineHeight=\"16\" MaxHeight=\"34\"",xaml);
        Assert.Contains("SummaryUnavailableEditReason(e.Row.Item as SummaryRow, column)",begin);
        Assert.Contains("SummaryGroupWorkAvailable(quantity,SummaryColumnKey(e.Column))",begin);
    }

    [Fact]
    public void SinglePlanUsesTheSameSnapshotPinnedNativeEvidenceAndSharedCommandOffDispatcher()
    {
        var grid = File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(), "EstimateView.CostSummary.cs"));
        var summary = File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(), "EstimateView.ScopedSummaryFeed.cs"));
        Assert.Contains("var plans = ReadScopedSummaryPlans(conn, tx, planCandidates, financial, sharedPlans, cursor, token)", summary);
        Assert.Contains("candidates.Select(row => row.Id).ToArray(), snapshotRead: true", summary);
        var core = File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(), "..", "GmcSmeta.Core", "Db", "SqlMaterialMarkupOriginal.cs"));
        Assert.Contains("SqlMaterialMarkupOriginal.BindSummaryPlans(financial.Original,candidates,rows,token)",summary);
        Assert.Contains("shown.Fact || shown.FactPrice.HasValue || row.Fact.Value is not null",core);
        Assert.Contains("SummaryPlanDisplay(row.Plan.Price)!=shown.Plan) return null",core);
        Assert.Contains("shown.Plan==shown.UCost && supports(row)",core);
        Assert.Contains("row.Plan.PositionId!=shown.Id || row.Plan.ContractId!=owner.ContractId",core);
        Assert.Contains("_scopedSummaryPlans = owned?.Plans", summary);
        Assert.Contains("ReferenceEquals(edit.SinglePlanOriginal, plan)", grid);
        Assert.Contains("ReferenceEquals(edit.SingleSaleBasis, _scopedSummaryFinancial)", grid);
        Assert.Contains("ownerBeforeAdmission: Current", grid);
        var start = grid.IndexOf("private async Task SubmitScopedSummarySinglePriceAsync", StringComparison.Ordinal);
        var end = grid.IndexOf("private static string? SummaryInlineText", start, StringComparison.Ordinal);
        var submit = grid[start..end];
        var worker = submit.IndexOf("await Task.Run", StringComparison.Ordinal);
        var factory = submit.IndexOf("SqlFinancialGraphCommand.CreateMaterialsPlannedPurchase", StringComparison.Ordinal);
        var recheck = submit.IndexOf("Сводная изменилась во время подготовки цены", StringComparison.Ordinal);
        Assert.True(worker >= 0 && worker < factory && factory < recheck);
        Assert.Contains("""edit.SinglePlanOriginal is null ? "price" : "purchase_price";""", submit);
        Assert.Contains("SqlFinancialGraphCommand.CreateSummaryWork", submit);
    }
}
