using System.Threading;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;
using Microsoft.Win32;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Do not delay the standard calculation/report menu to compute a native graph digest.
    private async Task AddScopedPriceExchangeAsync(Button button, Func<bool> menuOwner)
    {
        if (button.ContextMenu is not { IsOpen: true } menu || _estimate is not { Locked: false } estimate ||
            _doc is not { Kind: "kp", IsStage: false, StageRest: false, IsKpArchived: false } document ||
            _scopedSummaryFinancial is not { } basis || _costSummaryData is not { } data ||
            _scopedReadNonce is not { } nonce || basis.Original.FixtureNonce != nonce ||
            basis.Original.Identity.ObjectId != _objectId || estimate.MoneyFromStages ||
            _scopedSummaryCursor is not { IsPartial:false } cursor || !FinancialBasisCurrent(basis,cursor) ||
            _scopedCursor is not { IsPartial:false } owner || _summaryFeedObserved is not { IsPartial:false } observed ||
            !observed.IsCompletedContinuationOf(cursor) || _summaryFeedKinds is not { } kinds ||
            !kinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind)) return;
        var window = Window.GetWindow(this);
        var connection = _sqlConnectionString;
        var session = _scopedSession;
        var visit = _summaryFeedVisit;
        var load = _summaryLoadVersion;
        var filter = _summaryTransportFilterVersion;
        bool OwnerCurrent() => menuOwner() && SummaryDisplayCurrent && !_summaryReadOnlyShape &&
            window is { IsLoaded:true, IsVisible:true } && ReferenceEquals(window,Window.GetWindow(this)) &&
            IsLoaded && IsVisible && IsEnabled && SummaryPanel.IsVisible && _visibleEstimateMode == "summary" &&
            _summaryMode == "kp" && ScopedSummaryUnfiltered && !HasGridEdit(SummaryGrid) &&
            GridEditInteraction.EditingCellContent(SummaryGrid) is null && !_summaryCellWorkerActive &&
            !_summaryProjection.IsPending && !_summarySearchProjection.IsPending && _summaryDeferredRows is null &&
            !HasActiveEstimateEdit() && !HasNestedCacheActivity && visit == _summaryFeedVisit &&
            load == _summaryLoadVersion && filter == _summaryTransportFilterVersion &&
            nonce == _scopedReadNonce && session == _scopedSession && connection == _sqlConnectionString &&
            ReferenceEquals(estimate,_estimate) && ReferenceEquals(document,_doc) && ReferenceEquals(data,_costSummaryData) &&
            ReferenceEquals(basis,_scopedSummaryFinancial) && ReferenceEquals(cursor,_scopedSummaryCursor) &&
            ReferenceEquals(cursor,_summaryFeedBasis) && ReferenceEquals(owner,_scopedCursor) &&
            ReferenceEquals(kinds,_summaryFeedKinds) && _summaryFeedObserved is { } current &&
            current.Version == observed.Version && current.IsCompletedContinuationOf(observed);
        bool Ready() => OwnerCurrent() && !_scopedWritePending && ScopedSummaryInputReady(estimate);
        if (!Ready()) return;
        try
        {
            var settings = new SqlConnectionStringBuilder(connection);
            var source = await Task.Run(() => SqlSummaryPriceExchange.Capture(basis.Original,data,cursor,
                settings.DataSource,settings.InitialCatalog));
            if (source is null || !Ready() || !menu.IsOpen || !ReferenceEquals(menu,button.ContextMenu)) return;
            SummaryRoundTripUi.AddPriceExchange(menu,() => _ = Exchange(false),() => _ = Exchange(true));

            async Task Exchange(bool import)
            {
                if (_summaryExcelCancellation is not null || !Ready()) return;
                using var cancel = new CancellationTokenSource();
                _summaryExcelCancellation = cancel;
                var ct = cancel.Token;
                bool Current() => !ct.IsCancellationRequested && Ready();
                SqlWriteFeedCursor? verified = null;
                bool Verified() => Current() && (verified is null || verified.IsCompletedContinuationOf(_summaryFeedObserved) &&
                    verified.IsCompletedContinuationOf(_scopedCursor));
                async Task RequireFresh(CancellationToken token)
                {
                    verified = await SqlKpExportProjection.VerifyAsync(connection,nonce,observed,kinds,
                        (conn,tx,_) => SqlFinancialGraphOriginal.Capture(conn,tx,source.Contract,nonce),
                        fresh => fresh.Identity == basis.Original.Identity &&
                            SqlLinkedFinancialGraph.Digest(fresh.Graph) == source.Graph,token);
                }
                try
                {
                    if (!import)
                    {
                        await ContractDocumentSave.XlsxAsync(window,$"Цены материалов КП {source.Contract}",
                            () => SummaryPriceExchangeWorkbook.Create(source),ct,Verified,RequireFresh);
                        return;
                    }
                    var picker = new OpenFileDialog { Title = "Загрузить цены материалов КП (S-01)",
                        Filter = "Excel (*.xlsx)|*.xlsx", CheckFileExists = true, Multiselect = false };
                    if (picker.ShowDialog(window) != true || !Current()) return;
                    var path = picker.FileName;
                    var (prices,preview,prepared) = await Task.Run(() =>
                    {
                        var changes = SummaryPriceExchangeWorkbook.Read(path,source);
                        var display = SummaryPriceExchangeWorkbook.Preview(source,changes);
                        if (changes.Count == 0) return (changes,display,(SqlWritePreparedCommand?)null);
                        var command = SqlFinancialGraphCommand.CreateCells(basis.Original,"price",changes,Guid.NewGuid(),session);
                        return (changes,display,SqlWriteExecutor.Prepare(command.Intent,command));
                    },ct);
                    if (!Current()) throw new SqlWriteDependencyException("Снимок КП изменился. Откройте обмен заново.");
                    if (prepared is null) { SetStatus("В книге нет изменений цен.",false); return; }
                    await RequireFresh(ct);
                    if (!Verified()) throw new SqlWriteDependencyException("Изменились исходные цены КП; обновите Сводную.");
                    if (!SummaryRoundTripUi.Confirm(window,preview)) return;
                    if (!Current()) throw new SqlWriteDependencyException("КП изменилось после предпросмотра; цены не отправлены.");
                    await SubmitScopedCellAsync(prepared,prices.Keys.ToArray(),"Импорт цен материалов КП","price",
                        $"Изменено цен: {prices.Count}",ownerBeforeAdmission:OwnerCurrent);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
                catch (Exception ex) { if (!_detached) SetStatus("Обмен ценами: " + ex.Message,true); }
                finally { if (ReferenceEquals(_summaryExcelCancellation,cancel)) _summaryExcelCancellation = null; }
            }
        }
        catch (Exception ex) { if (Ready()) SetStatus("Обмен ценами: " + ex.Message,true); }
    }
}
