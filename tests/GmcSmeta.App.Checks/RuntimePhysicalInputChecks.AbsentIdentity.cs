using System.Collections;
using System.Data;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimePhysicalInputChecks
{
    private const string AbsentIdentityFlag="GMC_INPUT_FINANCIAL_ROOT_ABSENT_IDENTITY";
    private const string AbsentIdentityManifest="GMC_INPUT_ABSENT_IDENTITY_MANIFEST";

    // FQA-37: exact ordinary leaf 68663 in real Twin Summary, with no
    // procurement relation. Separate pristine idle/held runs, one gesture
    // per target. The test never invokes an admission method to submit text.
    private static int RunAbsentIdentity(EstimateView page,string connection,string nonce,int document)
    {
        const long sourceId=57957,targetId=68663;
        long[] ids=[sourceId,targetId];
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
        var mode=Env(AbsentIdentityFlag);
        var expectedDb=mode switch
        {
            "idle"=>"GmcSmetaPilot_TxMeasure_20261228AbsentIdle1",
            "held" when new SqlConnectionStringBuilder(connection).InitialCatalog=="GmcSmetaPilot_TxMeasure_20261228AbsentHeld2"=>"GmcSmetaPilot_TxMeasure_20261228AbsentHeld2",
            "held"=>"GmcSmetaPilot_TxMeasure_20261228AbsentHeld1",
            _=>throw new InvalidOperationException("Absent identity mode must be idle or held.")
        };
        bool held=mode=="held";
        var manifestPath=Path.GetFullPath(Env(AbsentIdentityManifest));
        using var manifest=JsonDocument.Parse(File.ReadAllText(manifestPath));
        string M(string key)=>manifest.RootElement.GetProperty(key).GetString()??"";
        var guid=Guid.Parse(M("DatabaseGuid"));var epoch=Guid.Parse(M("Epoch"));
        var builder=new SqlConnectionStringBuilder(connection);
        string phase="manifest";
        void Need(bool condition,string message){if(!condition){Console.WriteLine("ABSENT_IDENTITY_ASSERT "+message);throw new InvalidOperationException(message);}}
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){AbsentIdentityFlag,AbsentIdentityManifest,
            "GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_MIXED",
            "GMC_INPUT_PHYSICAL_NATIVE_PHASES","GMC_INPUT_PHYSICAL_DISPATCHER_PHASES"};
        Need(M("Mode")==mode&&M("Database")==expectedDb&&builder.InitialCatalog==expectedDb&&M("DataSource")==builder.DataSource&&
            guid!=Guid.Empty&&epoch!=Guid.Empty&&M("Deployment").Length==32&&Env("GMC_COST_DEPLOYMENT")==M("Deployment")&&
            Guid.TryParse(Env("GMC_INPUT_DATABASE_GUID"),out var actualGuid)&&actualGuid==guid&&
            Guid.TryParse(Env("GMC_COST_EPOCH"),out var actualEpoch)&&actualEpoch==epoch&&
            Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Env("GMC_INPUT_PHYSICAL_MIXED")=="1"&&
            document==20066&&Env("GMC_COST_DOCUMENT")=="20066"&&SqlRuntimeAdmission.Active&&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(k)&&Env(k)!=""),
            "Exact dedicated fresh Twin manifest required.");
        object? State(string key)=>Member(page,key);
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Unsafe()=>State("_scopedUnresolved") is not null||State("_saveError") is not null||State("_serverConflict") is true;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string stack="_scopedUndo")=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)State(stack)!).ToArray();
        void Wait(Func<bool> done,string name)
        {
            Program.PumpUntil(()=>Unsafe()||done(),name);
            Need(!Unsafe()&&done(),"Unresolved/unsafe result; no replay.");
        }
        long JournalCount()
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var q=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",conn);
            return Convert.ToInt64(q.ExecuteScalar(),CultureInfo.InvariantCulture);
        }
        try
        {
            phase="native fresh gate";
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
            using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
            {
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
                var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default);
                Need(cp.Cursor.ProtocolEpoch==epoch&&!cp.Cursor.IsPartial&&!cp.HistoryLost,"Native fresh epoch/checkpoint mismatch.");
                using var q=new SqlCommand("SELECT CASE WHEN (SELECT database_guid FROM sys.database_recovery_status WHERE database_id=DB_ID())=@guid AND NOT EXISTS(SELECT 1 FROM dbo.gmc_write_operations) THEN 1 ELSE 0 END",conn,tx);
                q.Parameters.Add("@guid",SqlDbType.UniqueIdentifier).Value=guid;
                Need(Equals(q.ExecuteScalar(),1),"Fresh GUID/journal gate refused.");
                tx.Commit();
            }
            Need(State("_scopedSession") is Guid sessionValue&&sessionValue!=Guid.Empty,"Missing actual UI session.");
            var session=(Guid)State("_scopedSession")!;
            Need(History().Length==0&&History("_scopedRedo").Length==0,"Initial history not empty.");
            ((RadioButton)page.FindName("SummaryModeTab")).IsChecked=true;
            Wait(()=>Idle()&&State("_costSummaryData") is CostSummaryData,"Absent identity actual Summary open");
            var grid=(DataGrid)((FrameworkElement)((Border)page.FindName("SummaryPanel")).Child).FindName("SummaryGrid");
            var data=(CostSummaryData)State("_costSummaryData")!;
            var identity=(SqlEstimateIdentityOriginal)State("_scopedEstimateIdentity")!;
            var basis=State("_scopedSummaryFinancial")??throw new InvalidOperationException("No actual Summary basis");
            var graph=(SqlFinancialGraphOriginal)Member(basis,"Original")!;
            var series=(SqlFinancialGraphCommand.FinancialRootSeries)Member(basis,"FinancialRoots")!;
            var cursor=State("_scopedCursor") as SqlWriteFeedCursor;
            var summaryCursor=State("_scopedSummaryCursor") as SqlWriteFeedCursor;
            Need(identity.Nonce==nonce&&identity.Owner==graph.Identity&&identity.Owner is
                {ContractId:20066,ObjectId:10016,Kind:"kp",CompanyId:2,Schema32Fixture:true,Locked:false,StageOf:null,
                    AgreementId:null,BaseContractId:null}&&identity.Owner.ProtocolEpoch==epoch&&!graph.Graph.HasOtherContract&&
                cursor is {IsPartial:false}&&cursor.ProtocolEpoch==epoch&&
                ReferenceEquals(State("_scopedIdentityCursor"),cursor)&&summaryCursor is {IsPartial:false}&&
                summaryCursor.IsSameCompletedCheckpoint(cursor)&&grid.IsVisible,"Exact actual Summary owner/checkpoint refused.");
            EstimateView.SummaryRow Row(long id)=>grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.PositionId==id&&r.MemberIds.SequenceEqual([id]));
            var source=Row(sourceId);var target=Row(targetId);
            var before=ReadNative(connection,nonce,document,ids,includeNotes:true,includeCatalog:true);
            var procurement=ClickCommitProcurement(connection,nonce,document,ids);
            Need(before.Count==ids.Length*9&&procurement.Length==1&&Convert.ToInt64(procurement[0][0],CultureInfo.InvariantCulture)==sourceId,"Exact native two rows and absent target procurement required.");
            bool Leaf(long id,long system,long catalog,double qty,double sale,double plan,bool hasProcurement)
            {
                if(!identity.Rows.TryGetValue(id,out var native)||identity.HasChildren(id)||
                    native is not {Parent:null,StageSource:null,SourceOwner:null,Outside:false}||native.System!=system||
                    native.Manual.Value is not null||SqlEstimateIdentityOriginal.Summary(native)||
                    EstimateStatistics.IsWorkName(native.Name.Value as string??"")||
                    !native.Catalog.MatchesNative(catalog)||!native.Quantity.MatchesNative(qty)||
                    !SqlWriteValue.From(sale).MatchesNative(before[(id,"price")])||!SqlWriteValue.From(plan).MatchesNative(before[(id,"purchase_price")])||
                    !SqlWriteValue.From(catalog).MatchesNative(before[(id,"catalog_item_id")])||
                    SqlFormulaKeyEvidence.ReadSelected(native.Formulas,["qty","price","purchase_price","work_price"]).Values.Any(v=>v.Value is not null)||
                    !series.Operands.TryGetValue(id,out var operand)||operand.Fact.Value is not null||
                    (hasProcurement?operand.ProcurementId is not >0:operand.ProcurementId is not null))return false;
                var row=data.Rows.SingleOrDefault(r=>r.Id==id);
                return row is {Kids:false,Work:false,Fact:false,FactPrice:null,ProcurementIdentityKnown:true}&&
                    row.NativeProcurementId==operand.ProcurementId&&row.SystemId==system;
            }
            Need(Leaf(sourceId,32560,34791,2,115059,69035.4,true)&&Leaf(targetId,32647,161,1,0,1000000,false)&&
                series.CanReserve(graph,sourceId,"price"),"Exact reviewed independent native roots not present.");
            var unitSlot=new Slot(2,"unit",targetId,true);
            var unit=new Sample(unitSlot){NativeBefore=before[(targetId,"unit")],Input=InputFor(unitSlot,before[(targetId,"unit")],"absent-identity")};
            var price=new Sample(new Slot(1,"price",sourceId,true)){NativeBefore=before[(sourceId,"price")],Input="115060.25"};
            var name=before[(targetId,"name")] as string;var oldUnit=before[(targetId,"unit")] as string;
            Need(unit.Input!=oldUnit&&Area.AutoArea(name,oldUnit).Value==Area.AutoArea(name,unit.Input).Value,"Target unit input must preserve derived area.");
            DataGridColumn Column(string key)=>grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&c.SortMemberPath==key);
            var unitCol=Column("unit");var priceCol=Column("m_uprice");
            object? Invoke(string method,params object?[] args)=>typeof(EstimateView).GetMethod(method,BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(page,args);
            void Diagnose(string stage)
            {
                var burst=State("_scopedCellBurst");
                var reservations=burst is null?Array.Empty<SqlFinancialGraphCommand.FinancialRootSeries.Reservation>():
                    ((IEnumerable)Member(burst,"FinancialReservations")!).Cast<SqlFinancialGraphCommand.FinancialRootSeries.Reservation>().ToArray();
                var row=Row(targetId);
                Console.WriteLine($"ABSENT_IDENTITY_GATE stage={stage} row={targetId} procurement_absent={series.Operands[targetId].ProcurementId is null} exact_identity={series.MatchesIdentityOriginal(graph,identity,targetId,"unit")} independent_identity={series.CanReserveIndependentIdentity(graph,identity,targetId,"unit",reservations)} tab_identity={ReferenceEquals(Invoke("SummaryCostTabIdentity",row,"unit"),identity)} identity_available={Invoke("FinancialRootIdentityAvailable",targetId,"summary",basis,identity,"unit")} financial_offer={Invoke("SummaryFinancialRoot",row,"unit",State("_estimate")) is not null} burst_ready={Invoke("SummaryBurstScalarReady",row,"unit",false)} same_basis={ReferenceEquals(State("_scopedSummaryFinancial"),basis)} burst={(burst is not null)} reservation_count={reservations.Length} pending={State("_scopedWritePending")} awaiting_readback={State("_saveAwaitingReadback")} display_owner={State("SummaryDisplayOwnerCurrent")} observed_current={State("_summaryFeedObserved") is SqlWriteFeedCursor seen&&summaryCursor is not null&&seen.IsCompletedContinuationOf(summaryCursor)}");
            }
            Diagnose("idle");
            var marker=Path.Combine(Path.GetDirectoryName(manifestPath)!,guid.ToString("N")+".consumed");
            using(var file=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                using var writer=new StreamWriter(file,leaveOpen:true);writer.WriteLine($"mode={mode} session={session:D} root={targetId}");writer.Flush();file.Flush(true);
            }
            bool unitCommitted=false;DataGridBeginningEditEventArgs? unitBegin=null;int unitBegins=0;
            void Observe(object? _,DataGridBeginningEditEventArgs e){if(ReferenceEquals(e.Column,unitCol)&&PhysicalId(e.Row.Item)==targetId){unitBegin=e;unitBegins++;}}
            bool AttemptUnit()
            {
                grid.BeginningEdit+=Observe;
                try{return Gesture(grid,Row(targetId),unitCol,unit,editorReady:()=>{});}
                finally{grid.BeginningEdit-=Observe;}
            }
            phase="actual unit gesture";
            if(held)
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
                using var tx=conn.BeginTransaction(IsolationLevel.Serializable);
                try
                {
                    using(var lockRow=new SqlCommand("SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK) JOIN dbo.systems s ON s.id=p.system_id WHERE p.id=@id AND s.contract_id=@doc AND p.parent_id IS NULL",conn,tx))
                    {
                        lockRow.CommandTimeout=5;lockRow.Parameters.Add("@id",SqlDbType.BigInt).Value=sourceId;lockRow.Parameters.Add("@doc",SqlDbType.Int).Value=document;
                        Need(Convert.ToInt64(lockRow.ExecuteScalar(),CultureInfo.InvariantCulture)==sourceId,"Exact held root missing.");
                    }
                    Need(Gesture(grid,source,priceCol,price,editorReady:()=>{}),"First real price edit refused; no replay.");
                    var burst=State("_scopedCellBurst")??throw new InvalidOperationException("No native first burst");
                    Wait(()=>Member(burst,"Accepted") is IList {Count:1},"First exact price writer held");
                    var queue=State("_scopedQueue") as ContractCellSaveQueue;
                    Need(ReferenceEquals(Member(burst,"FinancialRootBasis"),basis)&&Member(burst,"CompanyRows") is HashSet<long> roots&&roots.SetEquals([sourceId])&&
                        queue is {PendingCount:>0,Blocked:false}&&
                        ((IList)Member(burst,"Accepted")!).Cast<object>().All(e=>Member(e,"Completion") is Task {IsCompleted:false})&&History().Length==0,"First exact unacknowledged company FIFO missing.");
                    Diagnose("held_first_price");
                    unitCommitted=AttemptUnit();
                    Need(ReferenceEquals(State("_scopedCellBurst"),burst)&&ReferenceEquals(State("_scopedQueue"),queue)&&History().Length==0&&
                        Member(burst,"CompanyRows") is HashSet<long> afterRoots&&afterRoots.SetEquals(unitCommitted?ids:[sourceId])&&
                        ((IList)Member(burst,"Accepted")!).Cast<object>().All(e=>Member(e,"Completion") is Task {IsCompleted:false}),"Actual held prefix or target reservation changed unexpectedly.");
                }
                finally{tx.Rollback();}
            }
            else unitCommitted=AttemptUnit();
            Console.WriteLine($"ABSENT_IDENTITY_GESTURE mode={mode} row={targetId} begin_events={unitBegins} canceled={unitBegin?.Cancel} ready={unit.Ready} commits={unit.CommitEvents} admitted={unitCommitted} reason={unit.Reason}");
            Need(unitBegins==1&&(unitCommitted?unit.CommitEvents==1:unitBegin?.Cancel==true&&unit.CommitEvents==0),"Not an exact native refusal or single accepted gesture.");
            phase="terminal receipts/native";
            Wait(Idle,"Absent identity authoritative terminal");
            var history=History();var count=(held?1:0)+(unitCommitted?1:0);
            Need(history.Length==count&&History("_scopedRedo").Length==0,"Unexpected own history length.");
            var operations=new HashSet<Guid>();
            void Receipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,long row,string field,object? oldValue,object? newValue)
            {
                var receipt=SqlWriteReceipt.RequireConfirmed(session,step.Command.Intent,step.Result);
                var targetField=new SqlWriteTarget(SqlWriteEntity.Position,row,field);
                Need(operations.Add(step.Command.Intent.OperationId)&&receipt.Changes.Count(c=>c.Target==targetField&&
                    c.Before.MatchesNative(oldValue)&&c.After.MatchesNative(newValue))==1,"Exact own native receipt missing.");
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
                RuntimeInlineGroupedStageChecks.VerifyJournal(conn,null,session,step.Command.Intent,step.Result);
                using var q=new SqlCommand("SELECT generated_identity FROM dbo.gmc_write_operations WHERE operation_id=@id AND client_session_id=@session",conn);
                q.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=step.Command.Intent.OperationId;
                q.Parameters.Add("@session",SqlDbType.UniqueIdentifier).Value=session;
                var stored=q.ExecuteScalar();var payload=receipt.GeneratedIdentity;
                Need(payload is null?stored is DBNull:stored is byte[] bytes&&bytes.SequenceEqual(payload),"Exact generated identity payload missing.");
            }
            var newPrice=double.Parse(price.Input,CultureInfo.InvariantCulture);object? targetCatalog=before[(targetId,"catalog_item_id")];
            if(held)Receipt(history[0],sourceId,"price",price.NativeBefore,newPrice);
            if(unitCommitted)
            {
                var step=history[^1];Receipt(step,targetId,"unit",unit.NativeBefore,unit.Input);
                Need(step.Command.Adapter is SqlEstimateIdentityCommand text&&
                    text.CompanyFinancialRootTextAfter(identity,step.Result.Receipt!,session) is {} afterLabel&&afterLabel.Id==targetId,"Exact typed label/catalog proof missing.");
                targetCatalog=((SqlEstimateIdentityCommand)step.Command.Adapter).CompanyFinancialRootTextAfter(identity,step.Result.Receipt!,session)!.Catalog.Value;
            }
            bool Native(bool sourceChanged,bool unitChanged)
            {
                var actual=ReadNative(connection,nonce,document,ids,includeNotes:true,includeCatalog:true);
                return actual.Count==before.Count&&before.All(p=>actual.TryGetValue(p.Key,out var value)&&SqlWriteValue.From(
                    sourceChanged&&p.Key==(sourceId,"price")?newPrice:unitChanged&&p.Key==(targetId,"unit")?unit.Input:
                    unitChanged&&p.Key==(targetId,"catalog_item_id")?targetCatalog:p.Value).MatchesNative(value))&&
                    SameClickProcurement(procurement,ClickCommitProcurement(connection,nonce,document,ids))&&
                    JournalCount()==operations.Count&&ChaosJournal(connection,nonce,session).SetEquals(operations);
            }
            Need(Native(held,unitCommitted),"Exact native/absence/journal proof failed; no Undo.");
            Console.WriteLine($"ABSENT_IDENTITY_TERMINAL mode={mode} admitted={unitCommitted} receipts={count} journal={operations.Count} exact=True target_procurement_absent=True");
            phase="own actual Undo";
            for(int i=history.Length-1;i>=0;i--)
            {
                Need(!Unsafe()&&page.FindName("UndoButton") is Button {IsEnabled:true,IsVisible:true},"Own Undo unavailable.");
                CostTabToolbarChecks.Click((Button)page.FindName("UndoButton"));
                Wait(()=>Idle()&&History().Length==i,"Absent identity own Undo terminal");
                var redo=History("_scopedRedo");Need(redo.Length==history.Length-i,"Exact inverse history missing.");
                var inverse=redo[^1];
                if(unitCommitted&&i==history.Length-1)Receipt(inverse,targetId,"unit",unit.Input,unit.NativeBefore);
                else Receipt(inverse,sourceId,"price",newPrice,price.NativeBefore);
                Need(Native(held&&i>0,false),"Exact inverse native/absence/journal mismatch.");
            }
            Need(Native(false,false),"Original native fields not restored.");
            Console.WriteLine($"ABSENT_IDENTITY_RESULT mode={mode} row={targetId} admitted={unitCommitted} own_undo={count} journal={operations.Count} exact_original=True target_procurement_absent=True no_replay=True pass={unitCommitted}");
            return unitCommitted?0:1;
        }
        catch(Exception ex){Console.WriteLine($"ABSENT_IDENTITY_FAILURE mode={mode} phase={phase} error={ex.GetType().Name} no_replay=True");return 1;}
    }
}
