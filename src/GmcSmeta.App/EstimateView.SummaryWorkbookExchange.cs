using System.IO;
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
    // A view-local origin marker only. Undo still requires the exact confirmed receipt,
    // command, current owner and SQL domain; an estimate-origin operation stays on its route.
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<SqlEstimateIdentityCommand,object> _summaryWorkbookRows=new();

    // One explicit workbook operation. It is never split into separate SQL saves.
    private void AddSummaryWorkbookExchange(Button button,Func<bool> menuOwner)
    {
        if(button.ContextMenu is not {IsOpen:true} menu || _scopedReadNonce is not {} nonce ||
            _scopedCursor is not {IsPartial:false} parent || _scopedSummaryCursor is not {IsPartial:false} cursor ||
            _summaryFeedObserved is not {IsPartial:false} shown || !shown.IsCompletedContinuationOf(cursor) ||
            _summaryFeedKinds is not {} kinds || _estimate is not {Locked:false} estimate ||
            _doc is not {IsKpArchived:false,StageRest:false} doc || _costSummaryData is not {} data)return;
        var identity=_scopedEstimateIdentity; var graph=_scopedEstimateFinancial;
        var articles=_scopedSummaryArticles;var suppliers=_scopedSummarySuppliers;var numbers=_scopedSummaryNumbers;
        var priceBasis=doc.Kind is "main" or "dop"?_scopedSummaryNumberedPlan:_scopedSummaryFinancial;
        var linkBasis=_scopedSummaryNumberedPlan??_scopedSummaryFinancial;
        bool PricesReady()=>kinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind) &&
            (!doc.IsStage && !estimate.MoneyFromStages && FinancialBasisCurrent(priceBasis,cursor) &&
                 priceBasis!.Original.FixtureNonce==nonce && priceBasis.Original.Identity.ObjectId==_objectId ||
             FinancialBasisCurrent(linkBasis,cursor) && linkBasis!.Original.FixtureNonce==nonce && linkBasis.Original.Identity.ObjectId==_objectId &&
                SqlSummaryPriceExchange.SupportsLinkedSaleWorkbook(linkBasis.Original,data));
        var connection=_sqlConnectionString;var contract=_contractId;var obj=_objectId;
        var session=_scopedSession;var visit=_summaryFeedVisit;var load=_summaryLoadVersion;
        var window=Window.GetWindow(this);
        bool RowsReady()=>identity is not null && graph is not null && estimate.NativePositionOrders is not null &&
            ReferenceEquals(_scopedIdentityCursor,parent) && parent.Version==cursor.Version &&
            identity.Nonce==nonce && identity.Owner.ContractId==contract && identity.Owner.ObjectId==obj &&
            identity.Owner.ProtocolEpoch==cursor.ProtocolEpoch && graph.Original.Identity==identity.Owner &&
            graph.Original.FixtureNonce==nonce && FinancialBasisCurrent(graph,parent) &&
            kinds.Contains(SqlSchema32NoteCommand.CommandKind) && SqlEstimateIdentityCommand.SupportsExcelReplacementOwner(identity) &&
            SqlEstimateIdentityCommand.SupportsExcelReplacementFinancial(identity,graph.Original);
        bool TransportReady()=>articles is not null && kinds.Contains(SqlTotalsArticleCommand.FixtureKind) &&
            articles.ContractId==contract && articles.ObjectId==obj && articles.ProtocolEpoch==cursor.ProtocolEpoch &&
            SqlSummaryPriceExchange.SupportsTransportExchangeOwner(articles) && (!articles.StageGroup || kinds.Contains(SqlStageTargetCommand.FixtureKind));
        bool SupplierReady()=>SummarySupplierSelectionDocument && suppliers is {Count:>0} &&
            kinds.Contains(SqlProcurementFieldCommand.FixtureKind);
        bool MixedExistingReady()=>SupplierReady() && numbers is not null &&
            kinds.Contains(SqlMixedCellWriteCommand.FixtureKind);
        bool OwnerCurrent()=>menuOwner() && _visibleEstimateMode=="summary" && _summaryMode=="kp" && SummaryPanel.IsVisible &&
            ScopedSummaryUnfiltered && !HasActiveEstimateEdit() && !HasGridEdit(SummaryGrid) &&
            !HasNestedCacheActivity && !_summaryCellWorkerActive && !_summaryReadOnlyShape && SummaryDisplayCurrent &&
            !_summaryProjection.IsPending && !_summarySearchProjection.IsPending && _summaryDeferredRows is null && visit==_summaryFeedVisit && load==_summaryLoadVersion &&
            IsLoaded && IsVisible && IsEnabled && window is { IsLoaded:true,IsVisible:true } && ReferenceEquals(window,Window.GetWindow(this)) &&
            nonce==_scopedReadNonce && session==_scopedSession && connection==_sqlConnectionString &&
            ReferenceEquals(parent,_scopedCursor) && ReferenceEquals(cursor,_scopedSummaryCursor) && ReferenceEquals(shown,_summaryFeedObserved) &&
            ReferenceEquals(kinds,_summaryFeedKinds) && ReferenceEquals(estimate,_estimate) && ReferenceEquals(data,_costSummaryData) &&
            ReferenceEquals(identity,_scopedEstimateIdentity) && ReferenceEquals(graph,_scopedEstimateFinancial) &&
            ReferenceEquals(articles,_scopedSummaryArticles) && ReferenceEquals(suppliers,_scopedSummarySuppliers) &&
            ReferenceEquals(numbers,_scopedSummaryNumbers) && ReferenceEquals(priceBasis,doc.Kind is "main" or "dop"?_scopedSummaryNumberedPlan:_scopedSummaryFinancial) &&
            ReferenceEquals(linkBasis,_scopedSummaryNumberedPlan??_scopedSummaryFinancial);
        bool Current()=>OwnerCurrent() && !_scopedWritePending && ScopedSummaryInputReady(estimate);
        if(!Current() || !RowsReady() && !TransportReady() && !SupplierReady() && !PricesReady())return;
        var group=new MenuItem{Header="Расчётная сводная с обратной загрузкой…",
            ToolTip="Допустимые правки строк, поставщиков и транспорта применяются одним подтверждённым сохранением. Неподтверждённый состав изменений отменяется целиком."};
        var download=new MenuItem{Header="Выгрузить книгу для правки…"};
        var upload=new MenuItem{Header="Загрузить изменения и проверить…"};
        download.Click+=(_,_)=>_=Run(false);
        upload.Click+=(_,_)=>_=Run(true);
        group.Items.Add(download);group.Items.Add(upload);menu.Items.Insert(1,group);

        async Task Run(bool importing)
        {
            if(!Current() || _summaryExcelCancellation is not null)return;
            using var cancel=new CancellationTokenSource();
            _summaryExcelCancellation=cancel;
            var ct=cancel.Token;
            var settings=new SqlConnectionStringBuilder(connection);
            try
            {
                string? path=null;
                if(importing)
                {
                    var pick=new OpenFileDialog{Title="Загрузить изменения расчётной сводной",Filter="Excel (*.xlsx)|*.xlsx",CheckFileExists=true};
                    IsolatedFileDialogPolicy.Apply(pick);
                    if(pick.ShowDialog(window)!=true || !Current())return;
                    path=pick.FileName;
                }
                var capture=await SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,t)=>
                {
                    var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,t,displayed:shown);
                    if(!cp.MatchesDisplayFloor(shown,kinds))throw Changed();
                    var snap=SqlServerSummaryExcel.CaptureForCalculation(conn,tx,contract,data.Rows.FirstOrDefault()?.ProcurementIdentityKnown==true,t);
                    if(!SqlKpExportProjection.SameSummary(data,snap.Financial) || snap.Export.Document.Identity.ObjectId!=obj)throw Changed();
                    return (snap.Export,cp.Cursor);
                },ct);
                if(!Current())return;
                var stamp=SqlActSignatureCommand.Digest(new {nonce,settings.DataSource,settings.InitialCatalog,cursor.ProtocolEpoch,
                    cursor.TrackingStartVersion,cursor.JournalTableObjectId,capture.Cursor.Version,contract,obj});
                async Task Fresh(CancellationToken t)
                {
                    // The scope proof inside the writer remains mandatory; this check also
                    // prevents approving a view that changed while the modal dialog was open.
                    await SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,inner)=>
                    {
                        var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,inner,displayed:capture.Cursor);
                        if(!cp.MatchesDisplayFloor(capture.Cursor,kinds) || cp.Cursor.Version!=capture.Cursor.Version)throw Changed();
                        return true;
                    },t);
                }
                if(!importing)
                {
                    await ContractDocumentSave.XlsxAsync(window,$"Сводная для правки — {contract}",
                        ()=>SummaryScopedRoundTripWorkbook.Create(capture.Export,stamp,ct),ct,Current,Fresh);
                    return;
                }
                var file=await Task.Run(()=>SummaryPriceExchangeWorkbook.ReadFile(path!,book=>
                    SummaryScopedRoundTripWorkbook.Read(book,capture.Export,stamp,ct)),ct);
                if(!Current())return;
                if(file.Edits.Count==0){SetStatus("В книге нет изменений.",false);return;}
                // Some native amount adapters accept six fractional places and store FLOAT.
                // Never round a workbook total/derived unit silently before preparing its receipt.
                if(file.Edits.Any(e=>e.New is decimal n && (n<0 || n>NumberText.MaxNumber ||
                    decimal.Round(n,6)!=n || (decimal)(double)n!=n)))
                    throw new InvalidDataException("Число нельзя записать без изменения точности. Вся загрузка отменена.");
                var ids=file.Edits.Where(e=>e.PositionId.HasValue).Select(e=>e.PositionId!.Value).Distinct().ToArray();
                var change=new List<SummaryRoundTripPlan.Change>(file.Edits.Count);
                var actual=capture.Export.Summary.Rows.ToDictionary(r=>r.Id);
                foreach(var e in file.Edits)
                    change.Add(new(e,e.PositionId is long id?actual[id].Name:"Транспорт",e.Old,SummaryRoundTripPlan.Status.Apply));
                var preview=new SummaryRoundTripPlan.Preview(file.Document,stamp,change);
                var displayedRows=data.Rows.ToDictionary(r=>r.Id);
                var supplierEdits=file.Edits.Where(e=>e.Field=="supplier").ToArray();
                var supplierIds=supplierEdits.Select(e=>e.PositionId).ToHashSet();
                var identityIds=file.Edits.Where(e=>e.Field is "name" or "unit" or "qty" or "price" or "purchase_price" ||
                    // Work-only edits on the same independently writable
                    // root as supplier assignment/retained plan use the SAME
                    // native replacement proof. No artificial identity change.
                    SummarySupplierSelectionDocument && e.Field is ("work_cost" or "work_sell") &&
                    (supplierIds.Contains(e.PositionId) || e.PositionId is long id &&
                        displayedRows.TryGetValue(id,out var row) && row.NativeProcurementId is >0))
                    .Select(e=>e.PositionId).ToHashSet();
                var rowEdits=file.Edits.Where(e=>e.Field is "name" or "unit" or "qty" or "price" or "purchase_price" ||
                    e.Field is ("work_cost" or "work_sell") && identityIds.Contains(e.PositionId)).ToArray();
                var workEdits=file.Edits.Where(e=>e.Field is ("work_cost" or "work_sell") && !identityIds.Contains(e.PositionId)).ToArray();
                var transportEdits=file.Edits.Where(e=>e.Field is "transport_cost" or "transport_amount").ToArray();
                var domains=new[]{rowEdits.Length,supplierEdits.Length,workEdits.Length,transportEdits.Length}.Count(n=>n>0);
                var retainedIds=rowEdits.Select(e=>e.PositionId!.Value).Distinct().Where(id=>
                    displayedRows.TryGetValue(id,out var row) && row.NativeProcurementId is >0).ToArray();
                var stagedProfile=(domains>1 || supplierEdits.Select(e=>e.New).Distinct().Count()>1 || workEdits.Length>0 || retainedIds.Length!=0) &&
                    rowEdits.Length+supplierEdits.Length+workEdits.Length+transportEdits.Length==file.Edits.Count &&
                    SummarySupplierSelectionDocument && !estimate.MoneyFromStages && kinds.Contains(SqlMixedCellWriteCommand.FixtureKind) &&
                    (rowEdits.Length==0 || RowsReady()) && (supplierEdits.Length==0 || SupplierReady()) &&
                    (transportEdits.Length==0 || TransportReady()) && (workEdits.Length==0 || numbers is not null);
                // The exact independent legal owner may combine catalog/row
                // edits and direct transport in one receipt. Price-only legal
                // workbooks keep the existing full-graph mixed writer below.
                var independentCompany=graph?.Original.Identity is {Kind:"kp",CompanyId:>0,AgreementId:null,BaseContractId:null,
                    Locked:false,StageOf:null,AnnexNumber:"",ParentKind:null,ParentBaseId:null};
                var legalCatalogTransport=rowEdits.Length>0 && transportEdits.Length>0 &&
                    rowEdits.Length+transportEdits.Length==file.Edits.Count &&
                    (independentCompany || rowEdits.Any(e=>e.Field is "name" or "unit" or "qty")) &&
                    rowEdits.All(e=>e.Field is "name" or "unit" or "qty" or "price" or "purchase_price") &&
                    !doc.IsStage && !estimate.MoneyFromStages && RowsReady() && TransportReady() &&
                    (independentCompany || graph!.Original.Identity is {Kind:"main" or "dop",AgreementId:>0,Locked:false,StageOf:null}) &&
                    !graph.Original.Graph.HasOtherContract && !graph.Original.Graph.Cells.Keys.Any(k=>k.Entity is SqlWriteEntity.Act or SqlWriteEntity.ActLine) &&
                    kinds.Contains(SqlMixedCellWriteCommand.FixtureKind);
                SqlWritePreparedCommand prepared;
                if(legalCatalogTransport)
                {
                    prepared=await SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,t)=>
                    {
                        var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,t,displayed:capture.Cursor);
                        if(!cp.MatchesDisplayFloor(capture.Cursor,kinds) || !SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,t))throw Changed();
                        var operation=Guid.NewGuid();var group=Guid.NewGuid();
                        var proof=SqlSummaryPriceExchange.ReadTransportProof(conn,tx,articles!,t);
                        var source=SqlSummaryPriceExchange.CaptureTransport(articles!,data,cursor,settings.DataSource,settings.InitialCatalog,nonce,proof.Group)
                            ??throw Changed();
                        var values=transportEdits.ToDictionary(e=>(long)(e.Field=="transport_cost"?SqlTotalsArticle.TransportCost:SqlTotalsArticle.TransportAmount),
                            e=>e.New is decimal v?SqlSummaryPriceExchange.PriceText(v):"");
                        // Both child intents consume this one exact native header
                        // witness and the same owner/checkpoint. The outer orders
                        // identity then transport, and commits neither separately.
                        var transport=SqlSummaryPriceExchange.PrepareLegalTransportWorkbookPart(conn,tx,source,graph!.Original,values,
                            nonce,operation,session,group,t);
                        var link=(transport as ISqlSummaryWorkbookLegalTransportPart)?.LegalTransportLink??throw Changed();
                        var updates=SummaryReplacementInputs(file with {Edits=rowEdits},estimate,identity!,graph.Original);
                        var sections=updates.Select(r=>identity!.Rows[r.Input.PositionId].System).Distinct().Skip(1).Any()
                            ?SqlSectionOrderOriginal.FromDisplayed(identity!.Owner,estimate):null;
                        var replacement=SqlEstimateIdentityCommand.PrepareExcelReplacementInSnapshot(conn,tx,identity!,graph.Original,
                            updates,capture.Cursor,cp,session,operation,sections,t,legalTransport:link).AsLegalTransportWorkbookPart(link);
                        var outer=SqlMixedCellWriteCommand.CreateStagedSummaryWorkbook(nonce,operation,session,group,[replacement,transport]);
                        if(!outer.RequiredKinds.All(kinds.Contains))throw Changed();
                        return SqlWriteExecutor.Prepare(outer.Intent,outer);
                    },ct);
                }
                else if(stagedProfile)
                {
                    // Freeze all parts from this exact Snapshot and prepare
                    // one outer operation. Do not submit a child from here.
                    prepared=await SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,t)=>
                    {
                        var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,t,displayed:capture.Cursor);
                        if(!cp.MatchesDisplayFloor(capture.Cursor,kinds) || !SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,t))throw Changed();
                        var operation=Guid.NewGuid();var group=Guid.NewGuid();
                        var parts=new List<SqlSummaryWorkbookPart>();
                        var capturedSuppliers=supplierEdits.Length==0?null:SqlServerSummaryExcel.CaptureWorkbookSupplierParts(
                            conn,tx,contract,capture.Cursor,kinds,data,suppliers!,supplierEdits,t);
                        var rootBefore=new Dictionary<long,SqlSummaryWorkbookRootBefore>();
                        var retainedProofs=new Dictionary<long,SqlSummaryWorkbookRetainedProcurement>();
                        if(rowEdits.Length!=0)
                        {
                            var updates=SummaryReplacementInputs(file with {Edits=rowEdits},estimate,identity!,graph!.Original);
                            var sections=updates.Select(r=>identity!.Rows[r.Input.PositionId].System).Distinct().Skip(1).Any()
                                ?SqlSectionOrderOriginal.FromDisplayed(identity!.Owner,estimate):null;
                            var supplierNative=capturedSuppliers?.Native.ToDictionary(n=>n.PositionId)??new();
                            var retainedWithoutSupplierEdit=retainedIds.Where(id=>!supplierNative.ContainsKey(id)).ToArray();
                            if(retainedWithoutSupplierEdit.Length!=0)
                            {
                                var loaded=SqlProcurementFieldOriginal.ReadCurrent(conn,tx,retainedWithoutSupplierEdit.Select(id=>((long)contract,id)).ToArray(),
                                    SqlProcurementField.Supplier,schema32Fixture:true,materialSupplier:true);
                                foreach(var row in loaded)supplierNative.Add(row.PositionId,row);
                            }
                            foreach(var id in retainedIds)
                            {
                                var before=identity!.Rows[id];
                                var displayed=displayedRows[id];
                                var retained=SqlMaterialSupplierCreateCommand.ReadWorkbookRetainedProcurement(conn,tx,id,t)
                                    ??throw Changed();
                                if(!supplierNative.TryGetValue(id,out var old) || displayed.NativeProcurementId!=retained.ProcurementId ||
                                    old.ProcurementId!=retained.ProcurementId || retained.Supplier?.Name!=old.SupplierName ||
                                    retained.Supplier?.Id!=(long?)old.Value.Value ||
                                    (retained.Supplier?.Name??"")!=displayed.Supplier ||
                                    old.Identity.SystemId!=before.System || !old.Identity.Name.Equals(before.Name) ||
                                    !old.Identity.Unit.Equals(before.Unit) || !old.Identity.CatalogId.Equals(before.Catalog) ||
                                    old.DocumentLocked || old.Identity.ObjectId!=obj)throw Changed();
                                var descriptor=new SqlMaterialSupplierAbsence(contract,id,cursor.ProtocolEpoch,before.System,obj,null,
                                    (string?)before.Name.Value??"",(string?)before.Unit.Value??"",old.DocumentLocked,old.DocumentLockedBy,old.DocumentLockedAt)
                                    {OrdinaryRootForm=(string?)old.Identity.Form.Value};
                                retainedProofs.Add(id,retained);
                                rootBefore.Add(id,new(descriptor,(long?)before.Catalog.Value,retained));
                            }
                            var absences=capturedSuppliers?.Absences.ToDictionary(n=>n.PositionId)??new();
                            foreach(var id in updates.Select(r=>r.Input.PositionId).Intersect(supplierEdits.Select(e=>e.PositionId!.Value)))
                            {
                                if(rootBefore.ContainsKey(id))continue;
                                if(!absences.TryGetValue(id,out var absence) || !suppliers!.TryGetValue(id,out var supplier) ||
                                    !supplier.IsProcurementAbsent || !identity!.Rows.TryGetValue(id,out var native) ||
                                    supplier.CatalogId!=(long?)native.Catalog.Value)throw Changed();
                                rootBefore.Add(id,new(absence,supplier.CatalogId,null));
                            }
                            var command=SqlEstimateIdentityCommand.PrepareExcelReplacementInSnapshot(conn,tx,identity!,graph!.Original,
                                updates,capture.Cursor,cp,session,operation,sections,t,retainedProcurements:retainedProofs.Count==0?null:retainedProofs);
                            parts.Add(rootBefore.Count==0?command.AsWorkbookPart():command.AsGroupedWorkbookPart());
                        }
                        IReadOnlyDictionary<long,SqlSummaryWorkbookRootLink>? groupLinks=null;
                        if(rootBefore.Count!=0)
                        {
                            var identityPart=parts.Single() as ISqlSummaryWorkbookGroupedIdentityPart??throw Changed();
                            groupLinks=identityPart.CreateRootLinks(rootBefore);
                        }
                        if(supplierEdits.Length!=0)
                        {
                            var assignment=SqlServerSummaryExcel.PrepareWorkbookSupplierParts(conn,tx,nonce,contract,session,operation,group,
                                capture.Cursor,kinds,data,suppliers!,supplierEdits,t,rootLinks:groupLinks,capture:capturedSuppliers);
                            parts.AddRange(assignment.Select(a=>a.Part));
                        }
                        foreach(var work in workEdits.GroupBy(e=>e.Field))
                        {
                            if(!kinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind))throw Changed();
                            var field=work.Key=="work_cost"?SqlPositionNumericField.WorkCost:SqlPositionNumericField.WorkSell;
                            var originals=new List<SqlScopedNumericCell>();
                            var inputs=new Dictionary<long,string>();
                            foreach(var e in work)
                            {
                                if(e.PositionId is not long id || !numbers!.Numbers.TryGetValue((id,e.Field),out var n) ||
                                    !displayedRows.TryGetValue(id,out var row) || row is not {Kids:false,Fact:false,ProcurementIdentityKnown:true,
                                        NativeCostValues:not null,NativeProcurementId:null} ||
                                    row.SystemId!=e.SystemId || row.Name!=e.OriginalName || row.Unit!=e.OriginalUnit ||
                                    !n.Identity.Name.MatchesNative(row.Name) || !n.Identity.Unit.MatchesNative(row.Unit) ||
                                    n.Identity.SystemId!=row.SystemId || n.Identity.ObjectId!=obj || n.Identity.ProtocolEpoch!=cursor.ProtocolEpoch ||
                                    !row.MatchesNativeNumber(e.Field,n.Value) ||
                                    (n.Value.Value is double raw?Convert.ToDecimal(raw):(decimal?)null)!=(decimal?)e.Old ||
                                    e.QuantityBasis is decimal qty && qty!=row.Qty)throw Changed();
                                originals.Add(n);inputs.Add(id,e.New is decimal amt?SqlSummaryPriceExchange.PriceText(amt):"");
                            }
                            parts.Add(SqlServerSummaryExcel.PrepareWorkbookWorkPart(nonce,contract,operation,session,group,field,originals,inputs));
                        }
                        if(transportEdits.Length!=0)
                        {
                            var proof=SqlSummaryPriceExchange.ReadTransportProof(conn,tx,articles!,t);
                            var source=SqlSummaryPriceExchange.CaptureTransport(articles!,data,cursor,settings.DataSource,settings.InitialCatalog,nonce,proof.Group)
                                ??throw Changed();
                            var values=transportEdits.ToDictionary(e=>(long)(e.Field=="transport_cost"?SqlTotalsArticle.TransportCost:SqlTotalsArticle.TransportAmount),
                                e=>e.New is decimal v?SqlSummaryPriceExchange.PriceText(v):"");
                            parts.Add(SqlSummaryPriceExchange.PrepareTransportWorkbookPart(source,values,nonce,operation,session,group));
                        }
                        var outer=SqlMixedCellWriteCommand.CreateStagedSummaryWorkbook(nonce,operation,session,group,parts,groupLinks:groupLinks);
                        if(!outer.RequiredKinds.All(kinds.Contains))throw Changed();
                        return SqlWriteExecutor.Prepare(outer.Intent,outer);
                    },ct);
                }
                else if(file.Edits.Any(e=>e.Field=="supplier") && file.Edits.Any(e=>e.Field!="supplier") && MixedExistingReady())
                {
                    prepared=await SqlServerSummaryExcel.PrepareMixedExistingAsync(connection,nonce,contract,session,capture.Cursor,
                        kinds,data,suppliers!,numbers!.Numbers,file.Edits,ct);
                }
                else if(file.Edits.All(e=>e.Field is "price" or "purchase_price" or "transport_cost" or "transport_amount") &&
                    rowEdits.Length>0 && PricesReady() && (transportEdits.Length==0 || TransportReady()))
                {
                    prepared=await SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,t)=>
                    {
                        var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,t,displayed:capture.Cursor);
                        if(!cp.MatchesDisplayFloor(capture.Cursor,kinds))throw Changed();
                        var sales=Values("price");var plans=Values("purchase_price");var op=Guid.NewGuid();
                        SqlFinancialGraphCommand? command=null;
                        SqlSummaryPriceExchange.Source? linkedSource=null;
                        if(linkBasis is not null && FinancialBasisCurrentAt(linkBasis) &&
                            SqlSummaryPriceExchange.SupportsLinkedSaleWorkbook(linkBasis.Original,data))
                        {
                            var proof=SqlFinancialGraphCommand.ReadLinkedSaleBasis(conn,tx,linkBasis.Original,t,
                                companyFamilyRoots:SqlSummaryPriceExchange.CompanyFamilySaleRoots(linkBasis.Original,data));
                            linkedSource=SqlSummaryPriceExchange.CaptureLinkedSale(proof,data,cursor,settings.DataSource,settings.InitialCatalog);
                            if(transportEdits.Length==0 && plans.Count==0 && linkedSource is not null && Matches(linkedSource,"price"))
                                command=SqlFinancialGraphCommand.CreateLinkedSummarySaleExchange(linkedSource,sales,op,session);
                        }
                        if(command is null && priceBasis is not null && FinancialBasisCurrentAt(priceBasis) && !doc.IsStage && !estimate.MoneyFromStages)
                        {
                            var offers=SqlSummaryPriceExchange.CapturePriceOffers(priceBasis.Original,data,cursor,
                                settings.DataSource,settings.InitialCatalog,numbers?.Numbers,suppliers);
                            if((offers.Mixed??SqlSummaryPriceExchange.CaptureLegalMixed(linkedSource,offers.Plan)??SqlSummaryPriceExchange.CaptureLinkedMixed(linkedSource,data)) is {} mixed &&
                                Matches(mixed.Sale,"price") && Matches(mixed.Plan,"purchase_price"))
                            {
                                command=PrepareMixed(mixed);
                            }
                            else if(transportEdits.Length==0 && sales.Count==0 && offers.Plan is {} plan && Matches(plan,"purchase_price"))
                            {
                                SqlFinancialGraphCommand.RequireSummaryPlanExchangeSources(conn,tx,plan,t);
                                command=SqlFinancialGraphCommand.CreateSummaryPlanExchange(plan,plans,op,session);
                            }
                            else if(transportEdits.Length==0 && plans.Count==0 && offers.Sale is {} sale && Matches(sale,"price"))
                            {
                                command=sale.CompanySaleBasis is not null
                                    ? SqlFinancialGraphCommand.CreateSummaryCompanySaleExchange(sale,sales,op,session)
                                    : SqlFinancialGraphCommand.CreateCells(priceBasis.Original,"price",sales,op,session);
                                SqlFinancialGraphCommand.RequireExchangeGraph(command,sale);
                            }
                        }
                        if(command is null && SqlSummaryPriceExchange.CaptureLinkedMixed(linkedSource,data) is {} linkedMixed &&
                            Matches(linkedMixed.Sale,"price") && Matches(linkedMixed.Plan,"purchase_price"))
                        {
                            command=PrepareMixed(linkedMixed);
                        }
                        if(command is null)throw new SqlWriteDependencyException("Цены и связи строк не подтверждены единым исходным снимком.");
                        return SqlWriteExecutor.Prepare(command.Intent,command);

                        SqlFinancialGraphCommand PrepareMixed(SqlSummaryPriceExchange.MixedSource prices)
                        {
                            if(transportEdits.Length==0)
                            {
                                SqlFinancialGraphCommand.RequireMixedExchangeSources(conn,tx,prices,t);
                                return SqlFinancialGraphCommand.CreateSummaryMixedExchange(prices,sales,plans,op,session);
                            }
                            var headerProof=SqlSummaryPriceExchange.ReadTransportProof(conn,tx,articles!,t);
                            var header=SqlSummaryPriceExchange.CaptureTransport(articles!,data,cursor,settings.DataSource,settings.InitialCatalog,nonce,headerProof.Group)
                                ??throw Changed();
                            var values=transportEdits.ToDictionary(e=>(long)(e.Field=="transport_cost"?SqlTotalsArticle.TransportCost:SqlTotalsArticle.TransportAmount),
                                e=>e.New is decimal n?SqlSummaryPriceExchange.PriceText(n):"");
                            var complete=SqlSummaryPriceExchange.CaptureLegalTransportMixed(conn,tx,prices,header,t)??throw Changed();
                            // CaptureLegalTransportMixed independently validates the exact native
                            // graph and both source proofs in this same Snapshot.
                            return SqlFinancialGraphCommand.CreateSummaryMixedExchange(complete,sales,plans,values,op,session);
                        }

                        bool FinancialBasisCurrentAt(ScopedFinancialBasis b)=>ReferenceEquals(b.Cursor,cursor) &&
                            b.Original.Identity.ContractId==contract && b.Original.Identity.ObjectId==obj && b.Original.FixtureNonce==nonce;
                        Dictionary<long,string> Values(string field)=>file.Edits.Where(e=>e.Field==field).ToDictionary(e=>e.PositionId!.Value,
                            e=>e.New is decimal n?SqlSummaryPriceExchange.PriceText(n):"");
                        bool Matches(SqlSummaryPriceExchange.Source source,string f)
                        {
                            var rows=source.Rows.ToDictionary(r=>r.Id);
                            return file.Edits.Where(e=>e.Field==f).All(e=>e.PositionId is long id && rows.TryGetValue(id,out var r) &&
                                r.System==e.SystemId && r.Name==e.OriginalName && r.Unit==e.OriginalUnit &&
                                (f=="price"?r.Price??0m:r.Price)==(decimal?)e.Old);
                        }
                    },ct);
                }
                else if(rowEdits.Length==file.Edits.Count && RowsReady())
                {
                    var updates=SummaryReplacementInputs(file,estimate,identity!,graph!.Original);
                    var sections=updates.Select(r=>identity!.Rows[r.Input.PositionId].System).Distinct().Skip(1).Any()
                        ? SqlSectionOrderOriginal.FromDisplayed(identity!.Owner,estimate):null;
                    prepared=await SqlEstimateIdentityCommand.PrepareExcelReplacementAsync(connection,identity!,graph.Original,
                        updates,capture.Cursor,session,sections);
                }
                else if(file.Edits.All(e=>e.Field=="supplier") && SupplierReady())
                    prepared=await SqlServerSummaryExcel.PrepareSuppliersAsync(connection,nonce,contract,session,capture.Cursor,
                        kinds,data,suppliers!,file.Edits,ct);
                else if(file.Edits.All(e=>e.Field is "transport_cost" or "transport_amount") && TransportReady())
                {
                    var source=await SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,t)=>
                    {
                        var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,t,displayed:capture.Cursor);
                        if(!cp.MatchesDisplayFloor(capture.Cursor,kinds) || cp.Cursor.Version!=capture.Cursor.Version)throw Changed();
                        var proof=SqlSummaryPriceExchange.ReadTransportProof(conn,tx,articles!,t);
                        return SqlSummaryPriceExchange.CaptureTransport(articles!,data,cursor,settings.DataSource,settings.InitialCatalog,nonce,proof.Group)
                            ??throw Changed();
                    },ct);
                    var values=file.Edits.ToDictionary(e=>(long)(e.Field=="transport_cost"?SqlTotalsArticle.TransportCost:SqlTotalsArticle.TransportAmount),
                        e=>e.New is decimal value?SqlSummaryPriceExchange.PriceText(value):"");
                    prepared=SqlSummaryPriceExchange.PrepareTransportCommand(source,values,nonce,session);
                    preview=SummaryPriceExchangeWorkbook.Preview(source,values);
                }
                else throw new InvalidDataException("Для этого сочетания полей и формы не подтверждена единая запись с отменой. Ни одно изменение не отправлено.");
                // The native transport writer clears its note with a cost change.
                // Include that actual dependent mutation in every profile, including
                // the staged ordinary workbook (not only the legal price sheets).
                var noteChange=prepared.Intent.Changes.SingleOrDefault(c=>c.Target.Entity==SqlWriteEntity.Contract &&
                    c.Target.Id==contract && c.Target.Field=="transport_note");
                if(noteChange is not null && !noteChange.Expected.Equals(noteChange.Desired) &&
                    !preview.Changes.Any(c=>c.Edit.Field=="transport_note"))
                    preview=preview with {Changes=preview.Changes.Append(new SummaryRoundTripPlan.Change(
                        new(null,null,null,null,"transport_note",noteChange.Expected.Value,"Очистить"),"Транспорт",
                        noteChange.Expected.Value,SummaryRoundTripPlan.Status.Apply)).ToArray()};
                if(!Current())return;
                await Fresh(ct);
                if(!Current() || !SummaryRoundTripUi.Confirm(window,preview))return;
                await Fresh(ct);
                if(!Current())throw Changed();
                if(prepared.Adapter is SqlEstimateIdentityCommand rowCommand)_summaryWorkbookRows.GetOrCreateValue(rowCommand);
                await SubmitScopedCellAsync(prepared,ids,"Импорт расчётной сводной","summary_workbook",$"Загружено полей: {file.Edits.Count}",OwnerCurrent);
            }
            catch(OperationCanceledException) when(ct.IsCancellationRequested){}
            catch(Exception e){if(!_detached)SetStatus("Excel: "+e.Message,true);}
            finally{if(ReferenceEquals(cancel,_summaryExcelCancellation))_summaryExcelCancellation=null;}
        }
        static SqlWriteDependencyException Changed()=>new("Снимок сводной изменился. Откройте обмен заново.");
    }

    private async Task<bool> TryRunScopedSummaryWorkbookHistoryAsync(bool undo,
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) previous)
    {
        if(previous.Command.Adapter is not SqlMixedCellWriteCommand {IsOwnedSummaryWorkbook:true} command)return false;
        if(_estimate is not {Locked:false} estimate || _scopedCursor is not {IsPartial:false} parent ||
            _scopedSummaryCursor is not {IsPartial:false} cursor || !cursor.IsCompletedContinuationOf(parent))
            throw new SqlWriteDependencyException("Дождитесь сверки исходной Сводной.");
        var doc=_doc;var data=_costSummaryData;var visit=_summaryFeedVisit;var session=_scopedSession;
        var nonce=_scopedReadNonce;var kinds=_summaryFeedKinds;var connection=_sqlConnectionString;var window=Window.GetWindow(this);
        var steps=undo?_scopedUndo:_scopedRedo;
        bool OwnerCurrent()=>steps.Count!=0 && ReferenceEquals(previous.Command,steps[^1].Command) &&
            ReferenceEquals(previous.Result,steps[^1].Result) && nonce==command.FixtureNonce && nonce==_scopedReadNonce &&
            command.Intent.ProtocolEpoch==cursor.ProtocolEpoch && session==_scopedSession && connection==_sqlConnectionString &&
            visit==_summaryFeedVisit && ReferenceEquals(estimate,_estimate) && ReferenceEquals(doc,_doc) &&
            ReferenceEquals(data,_costSummaryData) && ReferenceEquals(parent,_scopedCursor) && ReferenceEquals(cursor,_scopedSummaryCursor) &&
            _summaryFeedObserved?.IsCompletedContinuationOf(cursor)==true &&
            ReferenceEquals(kinds,_summaryFeedKinds) && kinds is not null && kinds.Contains(command.Kind) &&
            command.RequiredKinds.All(kinds.Contains) && _visibleEstimateMode=="summary" && _summaryMode=="kp" &&
            SummaryPanel.IsVisible && ScopedSummaryUnfiltered && !HasGridEdit(SummaryGrid) && !HasActiveEstimateEdit() &&
            !HasNestedCacheActivity && !_summaryCellWorkerActive && !_summaryReadOnlyShape && SummaryDisplayCurrent &&
            !_summaryProjection.IsPending && !_summarySearchProjection.IsPending && _summaryDeferredRows is null &&
            !_detached && IsLoaded && IsVisible && IsEnabled && ReferenceEquals(window,Window.GetWindow(this));
        bool Ready()=>OwnerCurrent() && ScopedHistoryReady(undo) && ScopedSummaryInputReady(estimate);
        if(!Ready())throw new SqlWriteDependencyException("Вернитесь в исходную сводную и дождитесь её сверки.");
        var inverse=await Task.Run(()=>command.CreateInverse(session,previous.Result,Guid.NewGuid()));
        if(!Ready())return true;
        await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(inverse.Intent,inverse),
            undo?"Отмена смешанного импорта Сводной":"Повтор смешанного импорта Сводной","summary_workbook","Одна операция истории",undo?-1:1,
            ownerBeforeAdmission:OwnerCurrent,recoveryPositions:inverse.OwnedLogicalKeys().Select(k=>k.Id).Distinct().ToArray());
        return true;
    }

    private static IReadOnlyList<SqlEstimateIdentityCommand.ExcelReplacement> SummaryReplacementInputs(
        SummaryRoundTrip.ReadResult file,EstimateDocument estimate,SqlEstimateIdentityOriginal identity,SqlFinancialGraphOriginal graph)
    {
        var groups=file.Edits.ToLookup(e=>e.PositionId);
        var orders=estimate.NativePositionOrders??throw Invalid();
        var result=new List<SqlEstimateIdentityCommand.ExcelReplacement>();
        foreach(var row in estimate.PositionsInOrder)
        {
            var fields=groups[(long)row.Id].ToDictionary(e=>e.Field);
            if(fields.Count==0)continue;
            if(!orders.TryGetValue(row.Id,out var native) || native.Order is not int order ||
                !identity.Rows.TryGetValue(row.Id,out var original) || native.SystemId!=original.System ||
                fields.Values.Any(e=>e.SystemId!=native.SystemId || e.OriginalName!=(original.Name.Value as string)?.Trim() ||
                    e.OriginalUnit!=(original.Unit.Value as string)?.Trim()))throw Invalid();
            foreach(var e in fields.Values)
            {
                if(!graph.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,row.Id,e.Field),out var raw) ||
                    e.Old is string old && !string.Equals((raw.Value as string)?.Trim(),old,StringComparison.Ordinal) ||
                    e.Old is not string && (raw.Value is double d?Convert.ToDecimal(d):e.Field is "qty" or "price"?0m:(decimal?)null)!=(decimal?)e.Old)
                    throw Invalid();
            }
            object? Value(string key)=>fields.GetValueOrDefault(key)?.New;
            if(fields.Values.Any(e=>e.QuantityBasis.HasValue))
            {
                if(!graph.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,row.Id,"qty"),out var rawQty))throw Invalid();
                var qty=Value("qty") is decimal q?q:rawQty.Value is double nativeQty?Convert.ToDecimal(nativeQty):0m;
                if(fields.Values.Any(e=>e.QuantityBasis is decimal basis && basis!=qty))throw Invalid();
            }
            result.Add(new SqlEstimateIdentityCommand.ExcelReplacement(new(row.Id,(string?)Value("name"),(string?)Value("unit"),(decimal?)Value("qty"),
                (decimal?)Value("price"),(decimal?)Value("purchase_price")),order)
                {
                    ClearPurchase=fields.TryGetValue("purchase_price",out var plan) && plan.New is null,
                    WorkCost=fields.TryGetValue("work_cost",out var wc)?SqlWriteValue.From(wc.New is decimal cv?(object)(double)cv:null):null,
                    WorkSell=fields.TryGetValue("work_sell",out var ws)?SqlWriteValue.From(ws.New is decimal sv?(object)(double)sv:null):null
                });
        }
        if(result.Count!=groups.Count || !SqlEstimateIdentityCommand.SupportsExcelReplacement(identity,result.Select(r=>r.Input.PositionId).ToArray()))throw Invalid();
        return result;
        static SqlWriteDependencyException Invalid()=>new("Не подтверждены исходные реквизиты, порядок, цены или связи строк. Вся загрузка отменена.");
    }
}
