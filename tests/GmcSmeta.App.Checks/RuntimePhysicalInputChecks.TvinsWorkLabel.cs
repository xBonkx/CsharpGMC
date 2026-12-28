using System.Collections;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Native physical label -> Work on one row before the first ACK. A7
// proves the submitted label while a real independent SQL row lock is held;
// A8 proves both local reservations before the label is submitted. B must
// bind the real generated catalog from A, never the displayed label. Native
// J2 and two own inverse J4 remain required.
internal static partial class RuntimePhysicalInputChecks
{
    internal const string TvinsWorkLabelFlag="GMC_INPUT_TVINS_WORK_LABEL";
    internal const string TvinsWorkLabelManifest="GMC_INPUT_TVINS_WORK_LABEL_MANIFEST";
    private const int WorkLabelDocument=20066;
    private const long WorkLabelRow=68663;
    private sealed record WorkLabelNative(SqlFinancialGraphOriginal Graph,SqlEstimateIdentityOriginal Identity,
        SqlWriteFeedCursor Cursor,long Journal,long Applied,int Unique,int Clients,string Procurement,
        IReadOnlyDictionary<Guid,Guid> Sessions);

    internal static int RunTvinsWorkLabel(EstimateView page,string connection,string nonce,int document)
    {
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
        var mode=Env(TvinsWorkLabelFlag);
        var db=mode switch
        {
            // All A/B through A6 were consumed; never reopen them.
            "label-first-held"=>"GmcSmetaPilot_TxMeasure_20261228WorkLabelA7",
            "label-first-unprepared"=>"GmcSmetaPilot_TxMeasure_20261228WorkLabelA8",
            _=>throw new InvalidOperationException("WORK_LABEL exact reviewed mode required.")
        };
        bool waitPrepared=mode=="label-first-held";
        string workField=waitPrepared?"work_cost":"work_sell",labelField=waitPrepared?"name":"unit";
        const long id=WorkLabelRow;
        string phase="manifest";
        void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("TVINS_WORK_LABEL "+why);}
        var manifestPath=Path.GetFullPath(Env(TvinsWorkLabelManifest));
        using var manifest=JsonDocument.Parse(File.ReadAllText(manifestPath));
        string M(string key)=>manifest.RootElement.GetProperty(key).GetString()??"";
        var guid=Guid.Parse(M("DatabaseGuid"));var epoch=Guid.Parse(M("Epoch"));
        var deployment=M("Deployment");var cs=new SqlConnectionStringBuilder(connection);
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){TvinsWorkLabelFlag,TvinsWorkLabelManifest,
            "GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_MIXED","GMC_INPUT_PHYSICAL_NATIVE_PHASES","GMC_INPUT_PHYSICAL_DISPATCHER_PHASES"};
        Need(guid!=Guid.Empty&&epoch!=Guid.Empty&&deployment.Length==32&&M("Mode")==mode&&M("Database")==db&&
            M("DataSource")==cs.DataSource&&cs.DataSource=="localhost"&&cs.InitialCatalog==db&&cs.IntegratedSecurity&&!cs.TrustServerCertificate&&
            Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Env("GMC_INPUT_PHYSICAL_MIXED")=="1"&&
            Env("GMC_COST_DOCUMENT")=="20066"&&document==WorkLabelDocument&&Env("GMC_COST_DEPLOYMENT")==deployment&&
            Guid.TryParse(Env("GMC_INPUT_DATABASE_GUID"),out var actualGuid)&&actualGuid==guid&&
            Guid.TryParse(Env("GMC_COST_EPOCH"),out var actualEpoch)&&actualEpoch==epoch&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(k)&&Env(k)!="")&&
            SqlRuntimeAdmission.Active&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"fresh owned fixture manifest required.");
        var marker=Path.Combine(Path.GetDirectoryName(manifestPath)!,guid.ToString("N")+".worklabel.consumed");
        Need(!File.Exists(marker),"never replay a consumed fixture.");
        object? S(string key)=>Member(page,key);
        bool Unsafe()=>S("_scopedUnresolved") is not null||S("_saveError") is not null||S("_serverConflict") is true||
            S("_scopedQueue") is ContractCellSaveQueue q&&(q.Blocked||q.FirstFailure is not null)||page.HasCellRecovery;
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo=true)=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)S(undo?"_scopedUndo":"_scopedRedo")!).ToArray();
        void Wait(Func<bool> done,string name)
        {Program.PumpUntil(()=>Unsafe()||done(),name);Need(!Unsafe()&&done(),name);}
        SqlWriteTarget Target(string field)=>new(SqlWriteEntity.Position,id,field);
        var session=S("_scopedSession") is Guid sid?sid:Guid.Empty;
        WorkLabelNative Read()
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default);
            var graph=SqlFinancialGraphOriginal.Capture(conn,tx,document,nonce,estimateCells:true);
            Need(cp.Cursor.ProtocolEpoch==epoch&&!cp.Cursor.IsPartial&&!cp.HistoryLost&&graph.Identity is
                {ContractId:20066,ObjectId:10016,Kind:"kp",CompanyId:2,Schema32Fixture:true,Locked:false,StageOf:null,
                    AgreementId:null,BaseContractId:null}&&graph.Identity.ProtocolEpoch==epoch&&!graph.Graph.HasOtherContract,
                "exact native graph/checkpoint owner missing");
            var identity=SqlEstimateIdentityOriginal.Capture(conn,tx,nonce,graph.Identity,default,estimateCells:true);
            using var cmd=new SqlCommand("""
                SELECT COUNT_BIG(*),COUNT_BIG(CASE WHEN outcome=1 THEN 1 END),COUNT(DISTINCT operation_id),COUNT(DISTINCT client_session_id)
                FROM dbo.gmc_write_operations;
                SELECT operation_id,client_session_id FROM dbo.gmc_write_operations;
                SELECT pr.* FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id
                    JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@doc ORDER BY pr.position_id,pr.id;
                SELECT CASE WHEN (SELECT database_guid FROM sys.database_recovery_status WHERE database_id=DB_ID())=@guid
                    AND NOT EXISTS(SELECT 1 FROM dbo.procurement WHERE position_id=@id)
                    AND NOT EXISTS(SELECT 1 FROM dbo.positions q WHERE q.parent_id=@id OR q.stage_src=@id)
                    AND NOT EXISTS(SELECT 1 FROM dbo.act_lines WHERE position_id=@id) THEN 1 ELSE 0 END;
                """,conn,tx);
            cmd.Parameters.AddWithValue("@doc",document);cmd.Parameters.AddWithValue("@id",id);
            cmd.Parameters.Add("@guid",SqlDbType.UniqueIdentifier).Value=guid;
            using var r=cmd.ExecuteReader();
            Need(r.Read(),"missing journal counts");
            long count=r.GetInt64(0),applied=r.GetInt64(1);int unique=r.GetInt32(2),clients=r.GetInt32(3);
            Need(!r.Read()&&r.NextResult(),"missing journal session identities");
            var operations=new Dictionary<Guid,Guid>();while(r.Read())operations.Add(r.GetGuid(0),r.GetGuid(1));
            Need(r.NextResult(),"missing procurement range");
            var digest=SqlWriteFingerprint.ComputeEvidence(w=>
            {
                w.Write(r.FieldCount);while(r.Read()){w.Write(true);for(int i=0;i<r.FieldCount;i++){w.Write(r.GetName(i));SqlNativeValueWitness.WriteEvidence(w,r,i);}}w.Write(false);
            });
            Need(r.NextResult()&&r.Read()&&r.GetInt32(0)==1&&!r.Read()&&!r.NextResult(),"exact target absence/range/GUID changed");
            r.Close();tx.Commit();return new(graph,identity,cp.Cursor,count,applied,unique,clients,digest,operations);
        }

        try
        {
            phase="actual Summary mount";
            _=RuntimeKpPhaseMenuChecks.ReadStandaloneNative(connection,nonce,db,guid,epoch,document:WorkLabelDocument,objectId:10016,positions:1248);
            Need(session!=Guid.Empty&&History().Length==0&&History(false).Length==0&&Idle()&&!Unsafe(),"fresh actual session");
            Need(page.FindName("SummaryModeTab") is RadioButton {IsVisible:true,IsEnabled:true},"actual Summary destination");
            ((RadioButton)page.FindName("SummaryModeTab")).IsChecked=true;
            Wait(()=>Idle()&&Equals(S("_visibleEstimateMode"),"summary")&&S("_costSummaryData") is CostSummaryData,"actual Summary ready");
            var panel=(FrameworkElement)((Border)page.FindName("SummaryPanel")).Child;
            var grid=(DataGrid)panel.FindName("SummaryGrid");
            var data=(CostSummaryData)S("_costSummaryData")!;
            EstimateView.SummaryRow Row()=>grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>
                r.Kind=="pos"&&r.PositionId==id&&r.MemberIds.SequenceEqual([id])&&!r.IsTransport&&!r.IsWork&&!r.HasKids&&!r.IsFact);
            DataGridColumn Col(string f)=>grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&RuntimeInputBurstChecks.NativeField("Summary",c.SortMemberPath)==f);
            var workCol=Col(workField);var labelCol=Col(labelField);
            phase="exact native absent owner";
            var opening=Read();var graph=opening.Graph.Graph;
            var stored=opening.Identity.Rows[id];
            Need(S("_scopedSummaryFinancial") is {}&&opening is {Journal:0,Applied:0,Unique:0,Clients:0}&&opening.Identity.Rows.Count==1248&&
                S("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(opening.Cursor)&&
                S("_scopedSummaryCursor") is SqlWriteFeedCursor summaryCursor&&summaryCursor.IsSameCompletedCheckpoint(floor)&&
                S("_scopedEstimateIdentity") is SqlEstimateIdentityOriginal source&&source.Owner==opening.Identity.Owner&&
                source.Rows.TryGetValue(id,out var mounted)&&stored==mounted&&
                stored is {Parent:null,StageSource:null,SourceOwner:null,Outside:false}&&stored.System==32647&&
                stored.Catalog.MatchesNative(161L)&&stored.Quantity.MatchesNative(1d)&&stored.Manual.Value is null&&
                !opening.Identity.HasChildren(id)&&!EstimateStatistics.IsWorkName(stored.Name.Value as string??"")&&
                graph.Cells[Target("price")].MatchesNative(0d)&&graph.Cells[Target("purchase_price")].MatchesNative(1000000d)&&
                SqlFormulaKeyEvidence.ReadSelected(stored.Formulas,["qty","price","purchase_price","work_price"]).Values.All(v=>v.Value is null),
                "reviewed 68663 native leaf missing");
            // Do not guess work operands. Require both raw members (including
            // typed NULL) and actual common financial role before attempting.
            var tabBasis=S("_scopedSummaryFinancial")!;
            var original=Member(tabBasis,"Original") as SqlFinancialGraphOriginal;
            var series=Member(tabBasis,"FinancialRoots") as SqlFinancialGraphCommand.FinancialRootSeries;
            var identity=(SqlEstimateIdentityOriginal)S("_scopedEstimateIdentity")!;
            var beforeWork=graph.Cells[Target(workField)];var otherWork=graph.Cells[Target(workField=="work_cost"?"work_sell":"work_cost")];
            Need(original is not null&&series is not null&&original.Identity==identity.Owner&&
                series.Operands.TryGetValue(id,out var operand)&&operand is {ProcurementId:null,Fact.Value:null,Quantity:not null,WorkCost:not null,WorkSell:not null}&&
                operand.Plan.Formulas.Equals(stored.Formulas)&&operand.WorkCost.Equals(graph.Cells[Target("work_cost")])&&
                operand.WorkSell.Equals(graph.Cells[Target("work_sell")])&&(beforeWork.Value is null or double)&&(otherWork.Value is null or double)&&
                series.CanReserve(original,id,workField)&&series.MatchesIdentityOriginal(original,identity,id,labelField)&&
                data.Rows.Single(r=>r.Id==id) is {Kids:false,Work:false,Fact:false,FactPrice:null,ProcurementIdentityKnown:true,NativeProcurementId:null},
                "fixture leaf has no exact typed work/label role; no gesture performed");
            var work=new Sample(new(1,workField,id,true)){NativeBefore=beforeWork.Value,Input=InputFor(new(1,workField,id,true),beforeWork.Value,"worklabel")};
            var labelBefore=labelField=="name"?stored.Name:stored.Unit;
            var label=new Sample(new(2,labelField,id,false)){NativeBefore=labelBefore.Value,
                Input=InputFor(new(2,labelField,id,false),labelBefore.Value,"worklabel-"+guid.ToString("N")[..8])};
            var labelAfter=SqlWriteValue.From(label.Input);
            var workAfter=SqlWriteValue.From(double.Parse(work.Input,CultureInfo.InvariantCulture));
            Need(!labelAfter.Equals(labelBefore)&&!workAfter.Equals(beforeWork)&&
                Area.AutoArea(stored.Name.Value as string,stored.Unit.Value as string).Value==
                    Area.AutoArea(labelField=="name"?label.Input:stored.Name.Value as string,labelField=="unit"?label.Input:stored.Unit.Value as string).Value,
                "proposed native change must preserve area/kind and actually differ");
            Need(S("_summaryMode") is "kp"&&S("_summarySort") is "kp"&&S("ScopedSummaryUnfiltered") is true&&
                S("_summaryMissingChecked") is HashSet<string>,"exact unfiltered actual Summary view");
            var marks=((HashSet<string>)S("_summaryMissingChecked")!).ToHashSet(StringComparer.Ordinal);
            // CaptureSummaryProjectionOptions intentionally supplies empty
            // MarkKinds when the missing-only view is off. Selected menu
            // entries alone are not painted marks on the ordinary full view.
            bool missingOn=S("_summaryMissingOn") is true;
            var preview=SqlServerCostSummary.PreviewCell(data,[id],workCol.SortMemberPath,work.Input);
            var originalRow=data.Rows.Single(r=>r.Id==id);
            var expectedRow=preview.Rows.Single(r=>r.Id==id);
            var nativeChange=new SqlWriteChange(Target(workField),beforeWork,workAfter);
            var byReceipt=SqlServerCostSummary.PreparedMoneyRows(data,[id],[nativeChange]).GetValueOrDefault(id);
            var desiredRate=Money.FromDouble((double)workAfter.Value!);
            // Verify the narrow display oracle BEFORE the first native gesture.
            // The authorized row has qty=1, unchanged plan, zero price and no
            // components/fact. Neither a stale graph nor a formatted value
            // becomes a writer original.
            Need(byReceipt is not null&&expectedRow.Id==byReceipt.Id&&expectedRow.Qty==byReceipt.Qty&&
                expectedRow.MCost==byReceipt.MCost&&expectedRow.MSell==byReceipt.MSell&&
                expectedRow.WCost==byReceipt.WCost&&expectedRow.WSell==byReceipt.WSell&&
                expectedRow.UWcost==byReceipt.UWcost&&expectedRow.UWsell==byReceipt.UWsell&&
                expectedRow.MCost==originalRow.MCost&&expectedRow.MSell==originalRow.MSell&&
                expectedRow.WCost==(workField=="work_cost"?Money.Amount(originalRow.Qty,desiredRate,MidpointRounding.ToEven):originalRow.WCost)&&
                expectedRow.WSell==(workField=="work_sell"?Money.Amount(originalRow.Qty,desiredRate,MidpointRounding.ToEven):originalRow.WSell),
                "independent row arithmetic/display oracle mismatch before gesture");
            var beforeAmounts=CostSummaryAmounts.Calculate(data);var afterAmounts=CostSummaryAmounts.Calculate(preview);
            string[] MoneyTexts(decimal mc,decimal ms,decimal wc,decimal ws,decimal otherCost=0m,decimal otherSell=0m)=>
                [SumText(mc),SumText(ms),SumText(wc),SumText(ws),SumText(mc+wc+otherCost),SumText(ms+ws+otherSell)];
            string[] GroupExpected(CostSummaryData sourceData)
            {
                var members=sourceData.Rows.Where(r=>r.SystemId==stored.System).ToArray();
                return MoneyTexts(members.Sum(r=>r.MCost),members.Sum(r=>r.MSell),members.Sum(r=>r.WCost),members.Sum(r=>r.WSell));
            }
            var beforeGroup=GroupExpected(data);var afterGroup=GroupExpected(preview);
            string[] MoneyFields=["material_cost","material_sell","work_cost","work_sell","total_cost","total_sell"];
            bool Paint(string stage,bool amount,bool text)
            {
                var timer=Stopwatch.StartNew();
                var comparisons=new List<(string Field,string Actual,string Expected)>();
                void Compare(string field,string? actual,string want)=>comparisons.Add((field,actual??"<missing>",want));
                void PaintMoney(string prefix,EstimateView.SummaryRow row,string[] want)
                {
                    var shown=row.ShownMoney.Value;
                    string[] actual=[shown.MCostText,shown.MSellText,shown.WCostText,shown.WSellText,row.PreviewTotalCostText,row.PreviewTotalSellText];
                    for(int i=0;i<MoneyFields.Length;i++)Compare(prefix+"."+MoneyFields[i],actual[i],want[i]);
                }
                try
                {
                    var row=Row();var expected=amount?expectedRow:originalRow;
                    var sums=amount?afterAmounts:beforeAmounts;
                    Compare("view_marks",S("_summaryMissingOn") is bool active&&active==missingOn&&
                        S("_summaryMissingChecked") is HashSet<string> now&&now.SetEquals(marks)?"same":"changed","same");
                    Compare("label.name",row.PreviewIdentityName,text&&labelField=="name"?label.Input:stored.Name.Value as string??"");
                    Compare("label.unit",row.PreviewIdentityUnit,text&&labelField=="unit"?label.Input:stored.Unit.Value as string??"");
                    Compare("rate.work_cost",row.PreviewWorkCostText,SummaryMoneyDisplay.Unit(expected.UWcost,false,false,
                        markMissing:missingOn&&marks.Contains("nowcost")&&expected.NowCost).Text);
                    Compare("rate.work_sell",row.PreviewWorkSellText,SummaryMoneyDisplay.Unit(expected.UWsell,false,false,
                        markMissing:missingOn&&marks.Contains("nowsell")&&expected.NowSell).Text);
                    PaintMoney("row",row,MoneyTexts(expected.MCost,expected.MSell,expected.WCost,expected.WSell));
                    PaintMoney("system",grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsSystemHeader&&r.SystemId==stored.System),
                        amount?afterGroup:beforeGroup);
                    PaintMoney("footer",grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsTotalRow),
                        MoneyTexts(sums.MaterialCost,sums.MaterialSell,sums.WorkCost,sums.WorkSell,sums.OtherCost,sums.OtherSell));
                    // Unfiltered tiles use the document material/SMR amounts
                    // and separate extras, not a row-price sum as payable total.
                    (string Id,decimal Expected)[] tiles=[("SummaryTileMatValue",sums.DocumentMaterialSell),
                        ("SummaryTileWorkValue",sums.WorkSell),("SummaryTileCostValue",sums.TotalCost),
                        ("SummaryTileSellValue",sums.DocumentSell),("SummaryTileMatMarginValue",sums.MaterialMargin),
                        ("SummaryTileWorkMarginValue",sums.WorkMargin)];
                    foreach(var (tile,want) in tiles)Compare("tile."+tile,
                        panel.FindName(tile) is TextBlock value&&value.IsVisible?value.Text:null,Money.Format(want));
                }
                catch(InvalidOperationException ex){Compare("mounted_shape",ex.GetType().Name,"unique mounted rows");}
                var result=comparisons.All(c=>c.Actual==c.Expected);
                Console.WriteLine($"TVINS_WORK_LABEL_PAINT stage={stage} expected_count={comparisons.Count} exact={comparisons.Count(c=>c.Actual==c.Expected)} elapsed_ms={timer.Elapsed.TotalMilliseconds:F2} checks="+
                    JsonSerializer.Serialize(comparisons.Select(c=>new{c.Field,c.Actual,c.Expected,Exact=c.Actual==c.Expected})));
                return result;
            }
            Need(Paint("opening",false,false),"exact opening mounted values");
            var expectedIdentity=stored;var values=new Dictionary<SqlWriteTarget,SqlWriteValue>();
            var operations=new HashSet<Guid>();
            SqlFinancialGraphCommand.FinancialRootSeries.Reservation? pendingWork=null;
            SqlWritePreparedCommand? heldLabel=null;
            void NativeImage()
            {
                var current=Read();
                Need(current.Journal==operations.Count&&current.Applied==operations.Count&&current.Unique==operations.Count&&
                    current.Clients==(operations.Count==0?0:1)&&current.Sessions.Count==operations.Count&&
                    current.Sessions.Keys.ToHashSet().SetEquals(operations)&&current.Sessions.Values.All(v=>v==session)&&
                    current.Graph.Graph.Cells.Count==graph.Cells.Count&&
                    graph.Cells.All(p=>current.Graph.Graph.Cells.TryGetValue(p.Key,out var value)&&value.Equals(values.GetValueOrDefault(p.Key,p.Value)))&&
                    current.Identity.Rows.Count==opening.Identity.Rows.Count&&opening.Identity.Rows.All(p=>
                        current.Identity.Rows.TryGetValue(p.Key,out var r)&&r==(p.Key==id?expectedIdentity:p.Value))&&
                    current.Procurement==opening.Procurement&&S("_scopedCursor") is SqlWriteFeedCursor shown&&shown.IsSameCompletedCheckpoint(current.Cursor),
                    "native graph/identity/raw formulas/procurement/receipt checkpoint differs; no further mutation");
                Console.WriteLine($"TVINS_WORK_LABEL_NATIVE journal={operations.Count} identity_exact={current.Identity.Rows.Count} graph_exact={graph.Cells.Count} procurement_exact=True");
            }
            void Receipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) entry,bool isWork,bool forward)
            {
                var receipt=SqlWriteReceipt.RequireConfirmed(session,entry.Command.Intent,entry.Result);
                var field=isWork?workField:labelField;var target=Target(field);
                var before=isWork?beforeWork:labelBefore;var after=isWork?workAfter:labelAfter;
                Need(!entry.Result.AlreadyRecorded&&operations.Add(receipt.OperationId)&&receipt.Changes is [var change]&&change.Target==target&&
                    change.Before.Equals(forward?before:after)&&change.After.Equals(forward?after:before),"one exact own receipt required");
                if(isWork)
                {
                    Need(entry.Command.Adapter is SqlFinancialGraphCommand number&&number.OwnFinancialRootValue(receipt,session)==receipt.Changes[0]&&receipt.GeneratedIdentity is null,
                        "actual typed work scalar missing");
                    if(forward)
                    {
                        var first=History()[0];
                        Need(pendingWork is not null&&heldLabel is not null&&ReferenceEquals(first.Command,heldLabel)&&
                            entry.Command.Adapter is SqlFinancialGraphCommand actual&&expectedIdentity.Catalog.Value is long generated&&generated>0&&
                            !expectedIdentity.Catalog.Equals(stored.Catalog)&&
                            entry.Command.Intent.Expectations.Any(e=>e.Target==Target("catalog_item_id")&&e.Expected.Equals(expectedIdentity.Catalog))&&
                            entry.Command.Intent.Expectations.Any(e=>e.Target==Target("name")&&e.Expected.Equals(expectedIdentity.Name))&&
                            entry.Command.Intent.Expectations.Any(e=>e.Target==Target("unit")&&e.Expected.Equals(expectedIdentity.Unit))&&
                            pendingWork.Before.Sale.Identity.CatalogId.Equals(stored.Catalog)&&
                            series!.OwnsBoundPendingLabelWorkDisplay(original!,pendingWork,actual)&&
                            series.CanSubmitBoundPendingLabelWork(original!,identity,pendingWork,heldLabel,first.Result,entry.Command,session),
                            "real generated catalog did not bind the exact immutable pending Work projection");
                        Console.WriteLine($"TVINS_WORK_LABEL_BOUND old_catalog={stored.Catalog.Value} generated_catalog={expectedIdentity.Catalog.Value} actual_scope=True pending_ui_unchanged=True");
                    }
                }
                else
                {
                    var text=entry.Command.Adapter as SqlEstimateIdentityCommand;
                    Need(text is {RequiresCompanyAbsentProcurement:true}&&receipt.GeneratedIdentity is not null,
                        "actual typed label/absent procurement receipt missing");
                    if(forward)
                    {
                        expectedIdentity=text!.CompanyFinancialRootTextAfter(identity,receipt,session)??throw new InvalidOperationException("native generated label proof missing");
                    }
                    else expectedIdentity=stored;
                }
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
                RuntimeInlineGroupedStageChecks.VerifyJournal(conn,null,session,entry.Command.Intent,entry.Result);
                using var q=new SqlCommand("SELECT generated_identity FROM dbo.gmc_write_operations WHERE operation_id=@id AND client_session_id=@session",conn);
                q.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=receipt.OperationId;
                q.Parameters.Add("@session",SqlDbType.UniqueIdentifier).Value=session;
                var persisted=q.ExecuteScalar();
                Need(receipt.GeneratedIdentity is null?persisted is DBNull:persisted is byte[] bytes&&bytes.SequenceEqual(receipt.GeneratedIdentity),"persisted generated identity differs");
                values[target]=forward?after:before;
            }

            // The same real routed single click, first symbol, exact text
            // composition and Enter for both fields. Commit-event acceptance
            // and immediate display are independent observations. A visibly
            // wrong postimage must NOT prevent waiting for the actual receipt.
            bool Edit(Sample sample,Action ready)
            {
                var column=ReferenceEquals(sample,label)?labelCol:workCol;
                var row=Row();var clock=Stopwatch.StartNew();
                var cell=ScopedEnterHarness.VisibleCell(grid,row,column);
                if(cell is null){grid.ScrollIntoView(row,column);grid.UpdateLayout();cell=ScopedEnterHarness.VisibleCell(grid,row,column);}
                sample.ScrollMs=clock.Elapsed.TotalMilliseconds;
                if(cell is null){sample.Reason="not_visible";return false;}
                bool Current()=>ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,column)&&ReferenceEquals(cell.DataContext,row);
                GridEditingChecks.Click(cell,1);
                if(!Current()||!cell.IsKeyboardFocusWithin||cell.IsEditing||GridEditInteraction.EditingCellContent(grid) is not null)
                {sample.Reason="single_click_selection_or_focus";return false;}
                var firstSymbol=GridEditingChecks.TypeAtCell(cell,sample.Input[..1]);
                var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
                sample.Ready=firstSymbol.Handled&&Current()&&editor is {IsKeyboardFocusWithin:true,IsReadOnly:false}&&editor.Text==sample.Input[..1];
                if(!sample.Ready){sample.Reason="first_symbol_not_ready";return false;}
                ready();
                if(sample.Input.Length>1)TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor!,sample.Input[1..]));
                if(!Current()||editor!.Text!=sample.Input){sample.Reason="composition_or_owner_lost";return false;}
                bool canceled=false;
                void Observe(object? _,DataGridCellEditEndingEventArgs e)
                {
                    if(ReferenceEquals(e.Row.Item,row)&&ReferenceEquals(e.Column,column)&&e.EditAction==DataGridEditAction.Commit)
                    {sample.CommitEvents++;canceled|=e.Cancel;}
                }
                grid.CellEditEnding+=Observe;clock.Restart();
                try{ScopedEnterHarness.Enter(grid);}
                finally{grid.CellEditEnding-=Observe;sample.EnterMs=clock.Elapsed.TotalMilliseconds;}
                sample.Committed=sample.CommitEvents==1&&!canceled&&!cell.IsEditing&&GridEditInteraction.EditingCellContent(grid) is null;
                sample.Reason=sample.Committed?"routed_commit_event_accepted":"commit_event_refused";
                return sample.Committed;
            }

            bool firstPaint=false,pairPaint=false,secondGesture=false,preAckAtEditor=false,exactHeldPrefix=false;
            double firstToNext=double.NaN,preparedWaitMs=double.NaN;
            phase="actual independent SQL row lock";
            using(var lockConn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
            using(var tx=lockConn.BeginTransaction(IsolationLevel.Serializable))
            {
                try
                {
                    using(var lockRow=new SqlCommand("""
                        SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK,ROWLOCK)
                        JOIN dbo.systems sy ON sy.id=p.system_id
                        WHERE p.id=@id AND sy.contract_id=@doc AND p.system_id=@sys
                        AND p.parent_id IS NULL AND p.stage_src IS NULL AND p.work_cost IS NULL AND p.work_sell IS NULL
                        AND NOT EXISTS(SELECT 1 FROM dbo.procurement WHERE position_id=@id);
                        """,lockConn,tx){CommandTimeout=5})
                    {
                        lockRow.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
                        lockRow.Parameters.Add("@doc",SqlDbType.Int).Value=document;
                        lockRow.Parameters.Add("@sys",SqlDbType.BigInt).Value=stored.System;
                        Need(Convert.ToInt64(lockRow.ExecuteScalar(),CultureInfo.InvariantCulture)==id,"reviewed root lock absent");
                    }
                    phase="consume on first real gesture";
                    using(var stream=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    {JsonSerializer.Serialize(stream,new{db,guid,epoch,deployment,document,id,mode,session,StartedUtc=DateTime.UtcNow});stream.Flush(true);}
                    Window.GetWindow(page)?.Activate();
                    phase="actual first label gesture";
                    Need(Edit(label,()=>{}),"first actual label gesture refused: "+label.Reason);
                    var timing=Stopwatch.StartNew();
                    firstPaint=Paint("first_before_ack",false,true);
                    var burst=S("_scopedCellBurst");var queue=S("_scopedQueue");
                    Need(burst is not null&&queue is ContractCellSaveQueue {Blocked:false}&&
                        Member(burst,"FinancialReservations") is List<SqlFinancialGraphCommand.FinancialRootSeries.Reservation> {Count:0}&&
                        Member(burst,"FinancialTextReservations") is Dictionary<(long Id,string Field),(SqlWritePreparedCommand Command,SqlNoteWriteBaseline? Original)> {Count:1} labels&&
                        labels.ContainsKey((id,labelField)),"first actual typed label reservation missing");
                    heldLabel=((Dictionary<(long Id,string Field),(SqlWritePreparedCommand Command,SqlNoteWriteBaseline? Original)>)Member(burst!,"FinancialTextReservations")!)[(id,labelField)].Command;
                    int AcceptedCount()=>Member(burst!,"Accepted") is IList list?list.Count:-1;
                    // The label may already have its typed prepared intent
                    // locally, but A8 proves it has not entered SQL FIFO.
                    bool Prefix(bool requirePrepared,bool workReserved)
                    {
                        if(Unsafe()||History().Length!=0||History(false).Length!=0||
                            !ReferenceEquals(burst,S("_scopedCellBurst"))||!ReferenceEquals(queue,S("_scopedQueue"))||
                            !ReferenceEquals(tabBasis,Member(burst!,"FinancialRootBasis"))||S("_scopedWritePending") is not true||
                            Member(burst!,"Running") is not true||
                            Member(burst!,"CompanyRows") is not HashSet<long> roots||!roots.SetEquals([id])||
                            Member(burst!,"FinancialTextReservations") is not Dictionary<(long Id,string Field),(SqlWritePreparedCommand Command,SqlNoteWriteBaseline? Original)> textSlots||
                            textSlots.Count!=1||!textSlots.TryGetValue((id,labelField),out var reserved)||reserved.Original is not null||
                            !ReferenceEquals(reserved.Command,heldLabel)||reserved.Command.Adapter is not SqlEstimateIdentityCommand text||
                            !text.RequiresCompanyAbsentProcurement||!ReferenceEquals(reserved.Command.Intent,text.Intent)||
                            !text.MatchesCompanyFinancialRootText(identity,id,labelField)||reserved.Command.Intent.ClientSessionId!=session||
                            reserved.Command.Intent.Changes is not [var delta]||delta.Target!=Target(labelField)||
                            !delta.Expected.Equals(labelBefore)||!delta.Desired.Equals(labelAfter)||
                            Member(burst!,"FinancialReservations") is not List<SqlFinancialGraphCommand.FinancialRootSeries.Reservation> money||
                            money.Count!=(workReserved?1:0)||Member(burst!,"Accepted") is not IList entries||
                            Member(burst!,"Pending") is not HashSet<(long Id,string Field)> pending)return false;
                        if(workReserved)
                        {
                            var projection=money[0];
                            if(projection.PendingLabel is null||projection.Label is not null||projection.PendingProjection is not null||
                                projection.Position!=id||projection.Field!=workField||projection.Change.Target!=Target(workField)||
                                !projection.Change.Expected.Equals(beforeWork)||!projection.Change.Desired.Equals(workAfter)||
                                !projection.Before.Sale.Identity.CatalogId.Equals(stored.Catalog)||!pending.Contains((id,workField))||
                                !series!.OwnsPendingLabelWork(original!,identity,projection,heldLabel!,session))return false;
                            pendingWork=projection;
                        }
                        if(!requirePrepared)return entries.Count==0&&pending.Contains((id,labelField));
                        return entries is [var first]&&first is not null&&Member(first,"Command") is SqlWritePreparedCommand command&&
                            ReferenceEquals(command,heldLabel)&&Member(first,"Completion") is Task<ContractCellSaveQueue.Receipt> {IsCompleted:false}&&
                            Member(first,"ConfirmedReceipt") is null&&queue is ContractCellSaveQueue {PendingCount:>0,Blocked:false};
                    }
                    if(waitPrepared)
                    {
                        phase="natural submitted label slot under held SQL";
                        var preparedTimer=Stopwatch.StartNew();
                        Program.PumpUntil(()=>Unsafe()||AcceptedCount()==1||preparedTimer.Elapsed>TimeSpan.FromSeconds(5),
                            "first real label command submitted while row locked");
                        preparedWaitMs=timing.Elapsed.TotalMilliseconds;
                    }
                    else preparedWaitMs=0;
                    bool atOffer=Prefix(waitPrepared,false);
                    // If the first prefix is already wrong, do not make a B
                    // gesture. Still release the test lock and settle A.
                    phase="actual pre-ACK Work gesture";
                    secondGesture=atOffer&&Edit(work,()=>{firstToNext=timing.Elapsed.TotalMilliseconds;
                        preAckAtEditor=Prefix(waitPrepared,false);});
                    pairPaint=secondGesture&&Paint("pair_before_first_ack",true,true);
                    exactHeldPrefix=secondGesture&&atOffer&&preAckAtEditor&&Prefix(waitPrepared,true);
                    Console.WriteLine($"TVINS_WORK_LABEL_PREACK mode={mode} first_enter_ms={label.EnterMs:F2} first_to_prepared_offer_ms={preparedWaitMs:F2} first_to_next_editor_ms={firstToNext:F2} second_enter_ms={work.EnterMs:F2} first_immediate={firstPaint} pair_immediate={pairPaint} pre_ack_at_editor={preAckAtEditor} held_prefix_exact={exactHeldPrefix} submitted={AcceptedCount()} confirmed={History().Length} second={secondGesture} reason={work.Reason}");
                }
                finally{tx.Rollback();} // release only test's exact independent lock
            }
            // Paint or observed timing mismatch must remain RED, but cannot
            // discard an accepted command or prevent safe own Undo.
            phase="authoritative terminal";
            Wait(Idle,"actual pair settled after independent SQL lock release");
            if(!secondGesture&&History().Length==1&&History(false).Length==0)
            {
                // A definite B refusal is RED. If A alone actually committed
                // and is safe, restore it once through its own genuine Undo.
                Receipt(History()[0],false,true);NativeImage();
                Need(!Unsafe()&&page.FindName("UndoButton") is Button {IsEnabled:true,IsVisible:true},"own label-only Undo unavailable");
                CostTabToolbarChecks.Click((Button)page.FindName("UndoButton"));
                Wait(()=>Idle()&&History().Length==0&&History(false).Length==1,"own label-only authoritative Undo");
                Receipt(History(false)[^1],false,false);NativeImage();
                bool restored=Paint("terminal_refused_undo",false,false);
                Console.WriteLine($"TVINS_WORK_LABEL_RESULT mode={mode} paired=false own_receipts={operations.Count} own_undo=1 exact_native_restore=true pre_ack_claim=false restored_paint={restored} pass=false");
                return 1;
            }
            Need(secondGesture&&History().Length==2&&History(false).Length==0,"exact two own forward receipts");
            Receipt(History()[0],false,true);Receipt(History()[1],true,true);
            NativeImage();bool forwardPaint=Paint("terminal_forward",true,true);
            bool undoPaint=true;
            phase="own actual Undo";
            for(int count=1;count>=0;count--)
            {
                Need(!Unsafe()&&page.FindName("UndoButton") is Button {IsEnabled:true,IsVisible:true},"own Undo unavailable");
                CostTabToolbarChecks.Click((Button)page.FindName("UndoButton"));
                Wait(()=>Idle()&&History().Length==count&&History(false).Length==2-count,"own authoritative Undo");
                Receipt(History(false)[^1],count==1,false);
                NativeImage();undoPaint&=Paint("terminal_undo_"+(2-count),false,count==1);
            }
            bool pass=exactHeldPrefix&&firstPaint&&pairPaint&&forwardPaint&&undoPaint&&operations.Count==4;
            Console.WriteLine($"TVINS_WORK_LABEL_RESULT mode={mode} paired=true own_receipts={operations.Count} own_undo=2 exact_native_restore=true first_paint={firstPaint} pair_paint={pairPaint} forward_paint={forwardPaint} undo_paint={undoPaint} pre_ack_claim={exactHeldPrefix} pass={pass}");
            return pass?0:1;
        }
        catch(Exception ex)
        {
            Console.WriteLine($"TVINS_WORK_LABEL_FAILURE mode={mode} phase={phase} consumed={File.Exists(marker)} error={ex.GetType().Name} reason={ex.Message} no_replay=True");
            return 1;
        }
    }
}
