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
            _doc is not { Kind: "kp" or "dop" or "main", StageRest: false, IsKpArchived: false } document ||
            _costSummaryData is not { } data || _scopedReadNonce is not { } nonce ||
            _scopedSummaryCursor is not { IsPartial:false } cursor || _scopedCursor is not { IsPartial:false } owner ||
            _summaryFeedObserved is not { IsPartial:false } observed || !observed.IsCompletedContinuationOf(cursor) ||
            _summaryFeedKinds is not { } kinds) return;
        var legalPlan=document.Kind is "dop" or "main";
        var basis = legalPlan ? _scopedSummaryNumberedPlan : _scopedSummaryFinancial;
        var linkedBasis=_scopedSummaryNumberedPlan??_scopedSummaryFinancial;
        var numbers = _scopedSummaryNumbers;
        var suppliers = _scopedSummarySuppliers;
        var articles = _scopedSummaryArticles;
        bool PricesAvailable() => !document.IsStage && !estimate.MoneyFromStages && kinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind) &&
            FinancialBasisCurrent(basis,cursor) && basis!.Original.Identity.ObjectId==_objectId && basis.Original.FixtureNonce==nonce &&
            (!legalPlan || SqlSummaryPriceExchange.OnlyLegalPlanWorkbookOwner(basis.Original));
        bool TransportAvailable() => kinds.Contains(SqlTotalsArticleCommand.FixtureKind) && articles is not null &&
            articles.ObjectId==_objectId && articles.ContractId==_contractId && articles.ProtocolEpoch==cursor.ProtocolEpoch &&
            SqlSummaryPriceExchange.SupportsTransportExchangeOwner(articles) &&
            (!articles.StageGroup || kinds.Contains(SqlStageTargetCommand.FixtureKind));
        bool LinkedSalesAvailable()=>kinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind) &&
            FinancialBasisCurrent(linkedBasis,cursor) && linkedBasis!.Original.Identity.ObjectId==_objectId &&
            linkedBasis.Original.FixtureNonce==nonce && SqlSummaryPriceExchange.SupportsLinkedSaleWorkbook(linkedBasis.Original,data);
        if (!PricesAvailable() && !TransportAvailable() && !LinkedSalesAvailable()) return;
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
            ReferenceEquals(basis,legalPlan ? _scopedSummaryNumberedPlan : _scopedSummaryFinancial) && ReferenceEquals(linkedBasis,_scopedSummaryNumberedPlan??_scopedSummaryFinancial) && ReferenceEquals(numbers,_scopedSummaryNumbers) && ReferenceEquals(suppliers,_scopedSummarySuppliers) && ReferenceEquals(articles,_scopedSummaryArticles) && ReferenceEquals(cursor,_scopedSummaryCursor) &&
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
                    SummaryRoundTripUi.AddPriceExchange(menu,() => _ = Exchange(s,false),() => _ = Exchange(s,true),s.Transport is not null,s.IsPlan,documentKind:document.Kind,changeLimit:s.ChangeLimit);
            }
            // Small contract-only evidence does not require the material graph or any positions.
            SqlSummaryPriceExchange.Source? transportSource=null;
            if (TransportAvailable())
            {
                SqlSummaryPriceExchange.TransportStageBasis? group=null;
                if(articles!.StageGroup)
                {
                    // Same exact checkpoint, not a freshly substituted
                    // stage graph behind the already displayed header.
                    group=await SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
                    {
                        var checkpoint=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,observed);
                        if(checkpoint.Version!=observed.Version || !checkpoint.IsCompletedContinuationOf(observed))
                            throw new SqlWriteDependencyException("Изменился исходный снимок этапов.");
                        return SqlSummaryPriceExchange.ReadTransportProof(conn,tx,articles,ct).Group;
                    },default);
                    if(!Ready()) return;
                }
                transportSource=SqlSummaryPriceExchange.CaptureTransport(articles,data,cursor,settings.DataSource,settings.InitialCatalog,nonce,group);
                Offer(transportSource);
            }
            SqlSummaryPriceExchange.Source? linkedSale=null;
            if(LinkedSalesAvailable())
                try
                {
                    linkedSale=await SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
                    {
                        var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:observed);
                        if(!checkpoint.MatchesDisplayFloor(observed,kinds))
                            throw new SqlWriteDependencyException("Изменился исходный снимок связанных цен.");
                        var proof=SqlFinancialGraphCommand.ReadLinkedSaleBasis(conn,tx,linkedBasis!.Original,ct,
                            companyFamilyRoots:SqlSummaryPriceExchange.CompanyFamilySaleRoots(linkedBasis.Original,data));
                        return SqlSummaryPriceExchange.CaptureLinkedSale(proof,data,cursor,settings.DataSource,settings.InitialCatalog);
                    },default);
                    if(!Ready()) return;
                    Offer(linkedSale);
                }
                catch(SqlWriteDependencyException) { /* independent workbook capabilities remain available */ }
            if (PricesAvailable())
            {
                var offers=await Task.Run(()=>SqlSummaryPriceExchange.CapturePriceOffers(basis!.Original,data,cursor,
                    settings.DataSource,settings.InitialCatalog,numbers?.Numbers,suppliers));
                if(linkedSale is null) Offer(offers.Sale);
                Offer(offers.Plan);
                await OfferMixed(offers.Mixed??SqlSummaryPriceExchange.CaptureLegalMixed(linkedSale,offers.Plan)??SqlSummaryPriceExchange.CaptureLinkedMixed(linkedSale,data));
            }
            else await OfferMixed(SqlSummaryPriceExchange.CaptureLinkedMixed(linkedSale,data));

            async Task OfferMixed(SqlSummaryPriceExchange.MixedSource? mixed)
            {
                if(mixed is null || !Ready() || !menu.IsOpen || !ReferenceEquals(menu,button.ContextMenu))return;
                Add(mixed);
                if(transportSource is not {} header || document.Kind is not ("main" or "dop") || document.IsStage || mixed.Sale.LinkedSale is null)return;
                try
                {
                    var all=await SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
                    {
                        var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:observed);
                        if(!cp.MatchesDisplayFloor(observed,kinds))throw new SqlWriteDependencyException("Изменился исходный снимок Сводной.");
                        return SqlSummaryPriceExchange.CaptureLegalTransportMixed(conn,tx,mixed,header,ct);
                    },default);
                    if(all is not null && Ready() && menu.IsOpen && ReferenceEquals(menu,button.ContextMenu))Add(all);
                }
                catch(SqlWriteDependencyException){ /* keep the separately confirmed price and transport books */ }

                void Add(SqlSummaryPriceExchange.MixedSource s)=>SummaryRoundTripUi.AddPriceExchange(menu,()=>_ = Exchange(s.Plan,false,s),
                    ()=>_ = Exchange(s.Plan,true,s),mixed:true,documentKind:document.Kind,changeLimit:s.ChangeLimit,combinedTransport:s.Transport is not null);
            }

            async Task Exchange(SqlSummaryPriceExchange.Source source,bool import,SqlSummaryPriceExchange.MixedSource? mixed=null)
            {
                if (_summaryExcelCancellation is not null || !Ready()) return;
                using var cancel = new CancellationTokenSource();
                _summaryExcelCancellation = cancel;
                var ct = cancel.Token;
                var caption = mixed is not null ? "Цены клиенту и план закупки "+SummaryRoundTripUi.PlanOwnerTitle(document.Kind)+(mixed.Transport is not null?" и транспорт":"") : source.IsPlan ? "План закупки материалов " + SummaryRoundTripUi.PlanOwnerTitle(document.Kind) : source.Transport is null ? "Цены материалов "+
                    (document.IsStage?"этапа":SummaryRoundTripUi.PlanOwnerTitle(document.Kind)) : "Транспорт " +
                    (document.IsStage ? "этапа" : SummaryRoundTripUi.PlanOwnerTitle(document.Kind));
                bool Current() => !ct.IsCancellationRequested && Ready();
                SqlWriteFeedCursor? verified = null;
                bool Verified() => Current() && (verified is null || verified.IsCompletedContinuationOf(_summaryFeedObserved) &&
                    verified.IsCompletedContinuationOf(_scopedCursor));
                async Task RequireFresh(CancellationToken token)
                {
                    if(mixed?.Sale.LinkedSale is not null)
                    {
                        verified=await SqlKpExportProjection.VerifyAsync(connection,nonce,observed,kinds,
                            (conn,tx,ct)=>{SqlFinancialGraphCommand.RequireMixedExchangeSources(conn,tx,mixed,ct);return mixed;},
                            valid=>ReferenceEquals(valid,mixed),token,alwaysRead:true);
                        return;
                    }
                    if (source.Transport is { } transport)
                    {
                        verified = await SqlKpExportProjection.VerifyAsync(connection,nonce,observed,kinds,
                            (conn,tx,ct) => SqlSummaryPriceExchange.ReadTransportProof(conn,tx,transport,ct),
                            fresh => SqlSummaryPriceExchange.MatchesTransportSource(transport,fresh.Articles) &&
                                SqlSummaryPriceExchange.MatchesTransportGroup(source.TransportGroup,fresh.Group),token,
                            alwaysRead:source.TransportGroup is not null);
                        return;
                    }
                    if(source.LinkedSale is not null)
                    {
                        verified=await SqlKpExportProjection.VerifyAsync(connection,nonce,observed,kinds,
                            (conn,tx,ct)=>SqlSummaryPriceExchange.ReadLinkedSaleSource(conn,tx,source,ct),
                            fresh=>SqlSummaryPriceExchange.MatchesLinkedSaleSource(source,fresh),token,alwaysRead:true);
                        return;
                    }
                    if (legalPlan)
                    {
                        verified=await SqlKpExportProjection.VerifyAsync(connection,nonce,observed,kinds,
                            (conn,tx,ct)=>
                            {
                                SqlFinancialGraphCommand.RequireSummaryPlanExchangeSources(conn,tx,source,ct);
                                return SqlFinancialGraphCommand.ReadSummaryPlanBasis(conn,tx,nonce,source.Contract,
                                    cursor.ProtocolEpoch,null,ct);
                            },
                            fresh=>SqlSummaryPriceExchange.OnlyLegalPlanWorkbookOwner(fresh) &&
                                fresh.Identity==basis!.Original.Identity && fresh.SummaryLink==basis.Original.SummaryLink &&
                                SqlLinkedFinancialGraph.Digest(fresh.Graph)==source.Graph,token,alwaysRead:true);
                        return;
                    }
                    verified = await SqlKpExportProjection.VerifyAsync(connection,nonce,observed,kinds,
                        (conn,tx,ct) =>
                        {
                            if (mixed is not null) SqlFinancialGraphCommand.RequireMixedExchangeSources(conn,tx,mixed,ct);
                            else if (source.IsPlan) SqlFinancialGraphCommand.RequireSummaryPlanExchangeSources(conn,tx,source,ct);
                            return SqlFinancialGraphOriginal.Capture(conn,tx,source.Contract,nonce);
                        },
                        fresh => fresh.Identity == basis!.Original.Identity &&
                            SqlLinkedFinancialGraph.Digest(fresh.Graph) == source.Graph &&
                            (source.CompanySaleBasis is null || SqlSummaryPriceExchange.MatchesCompanySaleSource(source,fresh)) &&
                            (mixed?.Sale.CompanySaleBasis is null || SqlSummaryPriceExchange.MatchesMixedCompanySource(mixed,fresh)),token,
                        alwaysRead:mixed is not null || source.ProtectWholePlan);
                }
                try
                {
                    if (!import)
                    {
                        await ContractDocumentSave.XlsxAsync(window,$"{caption} {source.Contract}",
                            () => mixed is null ? SummaryPriceExchangeWorkbook.Create(source) :
                                SummaryPriceExchangeWorkbook.CreateMixed(mixed),ct,Verified,RequireFresh);
                        return;
                    }
                    var picker = new OpenFileDialog { Title = caption + ": загрузить изменения (S-01)",
                        Filter = "Excel (*.xlsx)|*.xlsx", CheckFileExists = true, Multiselect = false };
                    IsolatedFileDialogPolicy.Apply(picker);
                    if (picker.ShowDialog(window) != true || !Current()) return;
                    var path = picker.FileName;
                    var (prices,sales,preview,prepared,transportCount) = await Task.Run(() =>
                    {
                        if (mixed is not null)
                        {
                            var (sell,plan,transport)=SummaryPriceExchangeWorkbook.ReadMixedAll(path,mixed);
                            var view=SummaryPriceExchangeWorkbook.MixedPreviewAll(mixed,sell,plan,transport);
                            if ((long)sell.Count+plan.Count+transport.Count==0)
                                return (plan,sell,view,(SqlWritePreparedCommand?)null,0);
                            var batch=mixed.Transport is null?SqlFinancialGraphCommand.CreateSummaryMixedExchange(mixed,sell,plan,Guid.NewGuid(),session):
                                SqlFinancialGraphCommand.CreateSummaryMixedExchange(mixed,sell,plan,transport,Guid.NewGuid(),session);
                            return (plan,sell,view,SqlWriteExecutor.Prepare(batch.Intent,batch),transport.Count);
                        }
                        var changes = SummaryPriceExchangeWorkbook.Read(path,source);
                        var display = SummaryPriceExchangeWorkbook.Preview(source,changes);
                        if (changes.Count == 0) return (changes,(IReadOnlyDictionary<long,string>?)null,display,(SqlWritePreparedCommand?)null,0);
                        if (source.Transport is not null)
                        {
                            var transport = SqlSummaryPriceExchange.PrepareTransportCommand(source,changes,nonce,session);
                            return (changes,(IReadOnlyDictionary<long,string>?)null,display,transport,0);
                        }
                        if (source.IsPlan)
                        {
                            var planned=SqlFinancialGraphCommand.CreateSummaryPlanExchange(source,changes,Guid.NewGuid(),session);
                            return (changes,(IReadOnlyDictionary<long,string>?)null,display,SqlWriteExecutor.Prepare(planned.Intent,planned),0);
                        }
                        var command = source.LinkedSale is not null
                            ? SqlFinancialGraphCommand.CreateLinkedSummarySaleExchange(source,changes,Guid.NewGuid(),session)
                            : source.CompanySaleBasis is not null
                                ? SqlFinancialGraphCommand.CreateSummaryCompanySaleExchange(source,changes,Guid.NewGuid(),session)
                                : SqlFinancialGraphCommand.CreateCells(basis!.Original,"price",changes,Guid.NewGuid(),session);
                        if (source.LinkedSale is null && source.CompanySaleBasis is null) SqlFinancialGraphCommand.RequireExchangeGraph(command,source);
                        return (changes,(IReadOnlyDictionary<long,string>?)null,display,SqlWriteExecutor.Prepare(command.Intent,command),0);
                    },ct);
                    if (!Current()) throw new SqlWriteDependencyException("Снимок КП изменился. Откройте обмен заново.");
                    if (prepared is null) { SetStatus("В книге нет изменений.",false); return; }
                    await RequireFresh(ct);
                    if (!Verified()) throw new SqlWriteDependencyException("Изменились исходные данные КП; обновите Сводную.");
                    IReadOnlyDictionary<long,CostSummaryRow>? money=null;
                    string? detail=null;
                    var ids=source.Transport is null ? prices.Keys.Union(sales?.Keys??[]).ToArray() : Array.Empty<long>();
                    if (source.Transport is null && ids.Length!=0)
                    {
                        var paint=await Task.Run(() =>
                        {
                            var images=SqlServerCostSummary.PreparedMoneyRows(data,ids,prepared.Intent.Changes);
                            if (!source.IsPlan) return (Images:images,Before:0m,After:0m);
                            if (mixed?.Sale.LinkedSale is null && images.Count!=ids.Length || prices.Any(pair=>!images.TryGetValue(pair.Key,out var next) ||
                                next.Plan.HasValue != (pair.Value.Length != 0)))
                                throw new SqlWriteDependencyException("План и суммы строк не совпадают с исходным снимком.");
                            return (Images:images,Before:data.Rows.Where(r=>images.ContainsKey(r.Id)).Sum(r=>r.MCost),
                                After:images.Values.Sum(r=>r.MCost));
                        },ct);
                        // A missing sale projection must not veto an already valid writer or
                        // publish a partial total. The plan confirmation still needs every row.
                        // A combined transport write changes header totals too.
                        // Do not publish a row-only aggregate as its full result.
                        if (paint.Images.Count==ids.Length && transportCount==0) money=paint.Images;
                        if (source.IsPlan)
                        {
                            detail=$"Закуп по изменённым строкам ({ids.Length}): {Money.Format(paint.Before)} → {Money.Format(paint.After)}.";
                            if (source.Rows.Any(r=>prices.ContainsKey(r.Id) && r.DisplayedFact.HasValue))
                                detail+=" Где есть факт по счёту, изменяется только план; фактическая цена остаётся прежней.";
                            if (source.Rows.Any(r=>prices.ContainsKey(r.Id) && r.PlanFormulaToken is not null))
                                detail+=" Формулы изменённых плановых цен заменяются введёнными числами или удаляются при очистке; остальные формулы сохраняются.";
                        }
                        if (!Verified()) throw new SqlWriteDependencyException("Изменился исходный снимок цен.");
                    }
                    if (!SummaryRoundTripUi.Confirm(window,preview,detail)) return;
                    if (!Current()) throw new SqlWriteDependencyException("КП изменилось после предпросмотра; запись не отправлена.");
                    Action<PendingCellOutcome>? pending=null;
                    void ShowPrices()
                    {
                        if (money is null || !OwnerCurrent()) return;
                        var label=mixed is null ? BeginSummaryExchangePreview(source.IsPlan,money,OwnerCurrent) :
                            BeginSummaryMixedExchangePreview(money,prices.Keys.ToHashSet(),sales!.Keys.ToHashSet(),OwnerCurrent);
                        if (!OwnerCurrent()) { NotifyPendingCellOutcome(label,PendingCellOutcome.Rejected); return; }
                        pending=WithSummaryAggregate(label,prepared,money);
                    }
                    await SubmitScopedCellAsync(prepared,ids,
                        caption,transportCount>0 && ids.Length==0?"transport_amount":source.IsPlan ? "purchase_price" : source.Transport is null ? "price" : "transport_amount",
                        $"Изменено значений: {prices.Count+(sales?.Count??0)+transportCount}",ownerBeforeAdmission:OwnerCurrent,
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

    internal Action<PendingCellOutcome>? BeginSummaryMixedExchangePreview(IReadOnlyDictionary<long,CostSummaryRow> images,
        IReadOnlySet<long> plans,IReadOnlySet<long> sales,Func<bool> current) =>
        BeginSummaryExchangePreviewCore(images,plans.Contains,sales.Contains,current);

    internal Action<PendingCellOutcome>? BeginSummaryExchangePreview(bool plan, IReadOnlyDictionary<long,CostSummaryRow> images, Func<bool> current) =>
        BeginSummaryExchangePreviewCore(images,_=>plan,_=>!plan,current);

    private Action<PendingCellOutcome>? BeginSummaryExchangePreviewCore(IReadOnlyDictionary<long,CostSummaryRow> images,
        Func<long,bool> plan,Func<long,bool> sale,Func<bool> current)
    {
        if (!current()) return null;
        var rows=GridViewportOffsets.VisibleItems(SummaryGrid).OfType<SummaryRow>().Where(r=>r.IsPositionRow &&
            r.MemberIds is [var id] && r.PositionId==id && images.ContainsKey(id)).ToArray();
        return BeginSummaryDisplay(rows,r=>
        {
            var next=images[r.PositionId];
            var money=SummaryMoneyForDisplay(r,images);
            Action<PendingCellOutcome>? Plan()
            {
                // This grid shows invoice-over-plan. Changing the hidden
                // plan must not replace the displayed actual price, even
                // provisionally; the shared money image retains it.
                if (!plan(r.PositionId) || next.Fact) return null;
                var unit=SummaryMoneyDisplay.Unit(next.UCost,false,isPrice:false);
                return r.BeginSalePricePreview(unit.Text,"m_ucost",marked:unit.Marked,money:money);
            }
            Action<PendingCellOutcome>? Sale()
            {
                if (!sale(r.PositionId)) return null;
                var unit=SummaryMoneyDisplay.Unit(next.UPrice,false,isPrice:true);
                return r.BeginSalePricePreview(unit.Text,"m_uprice",marked:unit.Marked,money:money);
            }
            var p=Plan();var s=current()?Sale():null;
            return outcome=>{p?.Invoke(outcome);s?.Invoke(outcome);};
        },current);
    }
}
