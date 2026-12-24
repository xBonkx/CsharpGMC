using System.Threading;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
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
            _costSummaryData is not { } data || _scopedReadNonce is not { } nonce || estimate.MoneyFromStages ||
            _scopedSummaryCursor is not { IsPartial:false } cursor || _scopedCursor is not { IsPartial:false } owner ||
            _summaryFeedObserved is not { IsPartial:false } observed || !observed.IsCompletedContinuationOf(cursor) ||
            _summaryFeedKinds is not { } kinds) return;
        var basis = _scopedSummaryFinancial;
        var articles = _scopedSummaryArticles;
        bool SaleAvailable() => kinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind) &&
            FinancialBasisCurrent(basis,cursor) && basis!.Original.Identity.ObjectId==_objectId && basis.Original.FixtureNonce==nonce;
        bool TransportAvailable() => kinds.Contains(SqlTotalsArticleCommand.FixtureKind) && articles is not null &&
            articles.ObjectId==_objectId && articles.ContractId==_contractId && articles.ProtocolEpoch==cursor.ProtocolEpoch;
        if (!SaleAvailable() && !TransportAvailable()) return;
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
            ReferenceEquals(basis,_scopedSummaryFinancial) && ReferenceEquals(articles,_scopedSummaryArticles) && ReferenceEquals(cursor,_scopedSummaryCursor) &&
            ReferenceEquals(cursor,_summaryFeedBasis) && ReferenceEquals(owner,_scopedCursor) &&
            ReferenceEquals(kinds,_summaryFeedKinds) && _summaryFeedObserved is { } current &&
            current.Version == observed.Version && current.IsCompletedContinuationOf(observed);
        bool Ready() => OwnerCurrent() && !_scopedWritePending && ScopedSummaryInputReady(estimate);
        if (!Ready()) return;
        try
        {
            var settings = new SqlConnectionStringBuilder(connection);
            void Offer(SqlSummaryPriceExchange.Source? s)
            {
                if (s is not null && Ready() && menu.IsOpen && ReferenceEquals(menu,button.ContextMenu))
                    SummaryRoundTripUi.AddPriceExchange(menu,() => _ = Exchange(s,false),() => _ = Exchange(s,true),s.Transport is not null,s.IsPlan);
            }
            // Small contract-only evidence does not require the material graph or any positions.
            if (TransportAvailable())
                Offer(SqlSummaryPriceExchange.CaptureTransport(articles!,data,cursor,settings.DataSource,settings.InitialCatalog,nonce));
            if (SaleAvailable())
            {
                var offers=await Task.Run(() => SqlSummaryPriceExchange.CapturePrices(basis!.Original,data,cursor,settings.DataSource,settings.InitialCatalog));
                Offer(offers.Sale); Offer(offers.Plan);
            }

            async Task Exchange(SqlSummaryPriceExchange.Source source,bool import)
            {
                if (_summaryExcelCancellation is not null || !Ready()) return;
                using var cancel = new CancellationTokenSource();
                _summaryExcelCancellation = cancel;
                var ct = cancel.Token;
                var caption = source.IsPlan ? "План закупки материалов КП" : source.Transport is null ? "Цены материалов КП" : "Транспорт КП";
                bool Current() => !ct.IsCancellationRequested && Ready();
                SqlWriteFeedCursor? verified = null;
                bool Verified() => Current() && (verified is null || verified.IsCompletedContinuationOf(_summaryFeedObserved) &&
                    verified.IsCompletedContinuationOf(_scopedCursor));
                async Task RequireFresh(CancellationToken token)
                {
                    if (source.Transport is { } transport)
                    {
                        verified = await SqlKpExportProjection.VerifyAsync(connection,nonce,observed,kinds,
                            (conn,tx,ct) => SqlTotalsArticleOriginal.ReadDirectOwned(conn,tx,source.Contract,"kp",ct,includeTransportNote:true),
                            fresh => SqlSummaryPriceExchange.MatchesTransportSource(transport,fresh),token);
                        return;
                    }
                    verified = await SqlKpExportProjection.VerifyAsync(connection,nonce,observed,kinds,
                        (conn,tx,ct) =>
                        {
                            if (source.IsPlan) SqlFinancialGraphCommand.RequireSummaryPlanExchangeSources(conn,tx,source,ct);
                            return SqlFinancialGraphOriginal.Capture(conn,tx,source.Contract,nonce);
                        },
                        fresh => fresh.Identity == basis!.Original.Identity &&
                            SqlLinkedFinancialGraph.Digest(fresh.Graph) == source.Graph &&
                            (source.CompanySaleBasis is null || SqlSummaryPriceExchange.MatchesCompanySaleSource(source,fresh)),token);
                }
                try
                {
                    if (!import)
                    {
                        await ContractDocumentSave.XlsxAsync(window,$"{caption} {source.Contract}",
                            () => SummaryPriceExchangeWorkbook.Create(source),ct,Verified,RequireFresh);
                        return;
                    }
                    var picker = new OpenFileDialog { Title = caption + ": загрузить изменения (S-01)",
                        Filter = "Excel (*.xlsx)|*.xlsx", CheckFileExists = true, Multiselect = false };
                    if (picker.ShowDialog(window) != true || !Current()) return;
                    var path = picker.FileName;
                    var (prices,preview,prepared) = await Task.Run(() =>
                    {
                        var changes = SummaryPriceExchangeWorkbook.Read(path,source);
                        var display = SummaryPriceExchangeWorkbook.Preview(source,changes);
                        if (changes.Count == 0) return (changes,display,(SqlWritePreparedCommand?)null);
                        if (source.Transport is not null)
                        {
                            var transport = SqlSummaryPriceExchange.TransportCommand(source,changes,nonce,session);
                            return (changes,display,SqlWriteExecutor.Prepare(transport.Intent,transport));
                        }
                        if (source.IsPlan)
                        {
                            var planned=SqlFinancialGraphCommand.CreateSummaryPlanExchange(source,changes,Guid.NewGuid(),session);
                            return (changes,display,SqlWriteExecutor.Prepare(planned.Intent,planned));
                        }
                        var command = source.CompanySaleBasis is not null
                            ? SqlFinancialGraphCommand.CreateSummaryCompanySaleExchange(source,changes,Guid.NewGuid(),session)
                            : SqlFinancialGraphCommand.CreateCells(basis!.Original,"price",changes,Guid.NewGuid(),session);
                        return (changes,display,SqlWriteExecutor.Prepare(command.Intent,command));
                    },ct);
                    if (!Current()) throw new SqlWriteDependencyException("Снимок КП изменился. Откройте обмен заново.");
                    if (prepared is null) { SetStatus("В книге нет изменений.",false); return; }
                    await RequireFresh(ct);
                    if (!Verified()) throw new SqlWriteDependencyException("Изменились исходные данные КП; обновите Сводную.");
                    IReadOnlyDictionary<long,CostSummaryRow>? money=null;
                    string? detail=null;
                    var ids=source.Transport is null ? prices.Keys.ToArray() : Array.Empty<long>();
                    if (source.Transport is null)
                    {
                        var paint=await Task.Run(() =>
                        {
                            var images=SqlServerCostSummary.PreparedMoneyRows(data,ids,prepared.Intent.Changes);
                            if (!source.IsPlan) return (Images:images,Before:0m,After:0m);
                            if (images.Count!=ids.Length || ids.Any(id=>!images.TryGetValue(id,out var next) || next.Plan.HasValue != (prices[id].Length != 0)))
                                throw new SqlWriteDependencyException("План и суммы строк не совпадают с исходным снимком.");
                            return (Images:images,Before:data.Rows.Where(r=>images.ContainsKey(r.Id)).Sum(r=>r.MCost),
                                After:images.Values.Sum(r=>r.MCost));
                        },ct);
                        // A missing sale projection must not veto an already valid writer or
                        // publish a partial total. The plan confirmation still needs every row.
                        if (paint.Images.Count==ids.Length) money=paint.Images;
                        if (source.IsPlan) detail=$"Закуп по изменённым строкам ({ids.Length}): {Money.Format(paint.Before)} → {Money.Format(paint.After)}.";
                        if (!Verified()) throw new SqlWriteDependencyException("Изменился исходный снимок цен.");
                    }
                    if (!SummaryRoundTripUi.Confirm(window,preview,detail)) return;
                    if (!Current()) throw new SqlWriteDependencyException("КП изменилось после предпросмотра; запись не отправлена.");
                    Action<PendingCellOutcome>? pending=null;
                    void ShowPrices()
                    {
                        if (money is null || !OwnerCurrent()) return;
                        var label=BeginSummaryExchangePreview(source.IsPlan,money,OwnerCurrent);
                        if (!OwnerCurrent()) { NotifyPendingCellOutcome(label,PendingCellOutcome.Rejected); return; }
                        pending=WithSummaryAggregate(label,prepared,money);
                    }
                    await SubmitScopedCellAsync(prepared,ids,
                        caption,source.IsPlan ? "purchase_price" : source.Transport is null ? "price" : "transport_amount",
                        $"Изменено значений: {prices.Count}",ownerBeforeAdmission:OwnerCurrent,
                        cellOutcome:money is not null ? outcome=>NotifyPendingCellOutcome(pending,outcome) : null,
                        displayAccepted:money is not null ? ShowPrices : null);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
                catch (Exception ex) { if (!_detached) SetStatus("Обмен ценами: " + ex.Message,true); }
                finally { if (ReferenceEquals(_summaryExcelCancellation,cancel)) _summaryExcelCancellation = null; }
            }
        }
        catch (Exception ex) { if (Ready()) SetStatus("Обмен ценами: " + ex.Message,true); }
    }

    internal Action<PendingCellOutcome>? BeginSummaryExchangePreview(bool plan, IReadOnlyDictionary<long,CostSummaryRow> images, Func<bool> current)
    {
        if (!current()) return null;
        var rows=GridViewportOffsets.VisibleItems(SummaryGrid).OfType<SummaryRow>().Where(r=>r.IsPositionRow &&
            r.MemberIds is [var id] && r.PositionId==id && images.ContainsKey(id)).ToArray();
        return BeginSummaryDisplay(rows,r=>
        {
            var next=images[r.PositionId];
            var unit=SummaryMoneyDisplay.Unit(plan ? next.Plan : next.UPrice,false,isPrice:!plan);
            return r.BeginSalePricePreview(unit.Text,plan ? "m_ucost" : "m_uprice",marked:unit.Marked,money:SummaryMoneyForDisplay(r,images));
        },current);
    }
}
