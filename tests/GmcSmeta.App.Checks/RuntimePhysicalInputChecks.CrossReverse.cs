using System.Data;
using System.Diagnostics;
using System.Globalization;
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
    private static string[] CrossCostPaint(object? row)=>row switch
    {
        EstimateView.MaterialsRow material=>MaterialPaint(material),
        EstimateView.SummaryRow summary=>SummaryPaint(summary),
        _=>[]
    };

    private static string[] CrossCostExpected(string tab,object? row,CostSummaryData? summary,Sample sample)
    {
        var amount=Money.FromDouble(double.Parse(sample.Input,CultureInfo.InvariantCulture));
        if(row is EstimateView.MaterialsRow {Source:{} cost})
        {
            var post=sample.Slot.Field switch {"qty"=>cost with{Qty=amount},"price"=>cost with{Price=amount},_=>cost with{Plan=amount}};
            return MaterialPaint(MaterialOracle(post));
        }
        if(tab=="Summary"&&summary?.Rows.SingleOrDefault(r=>r.Id==sample.Slot.Id) is {} native)
        {
            var delta=new SqlWriteChange(new(SqlWriteEntity.Position,sample.Slot.Id,sample.Slot.Field),
                SqlWriteValue.From(sample.NativeBefore),SqlWriteValue.From(double.Parse(sample.Input,CultureInfo.InvariantCulture)));
            var projected=SqlServerCostSummary.PreparedMoneyRows(summary with{Rows=[native]},[sample.Slot.Id],[delta]).GetValueOrDefault(sample.Slot.Id);
            if(projected is not null)return [SumText(projected.MCost),SumText(projected.MSell),SumText(projected.MCost+projected.WCost),
                SumText(projected.MSell+projected.WSell),SummaryMoneyDisplay.Margin(projected.MCost,projected.MSell).Text];
        }
        return [];
    }

    // Explicit diagnostic for the CURRENT unsupported reverse edge. One real
    // cost editor is committed, its native SQL held, then one normal KP tab
    // request. No second editor/write, no fake activation, and no retry.
    // Always restore a confirmed A through its own real Undo.
    private static int RunReverseRefusalDiagnostic(EstimateView page,string connection,string nonce,int document,
        Func<string,object?> state,Func<bool> idle,Func<bool> unsafeState)
    {
        if(document is not (37 or 38))throw new InvalidOperationException("Reverse absence diagnostic requires reviewed disposable KP 37/38.");
        string firstField=Environment.GetEnvironmentVariable("GMC_INPUT_CROSS_SOURCE_FIELD")??"qty";
        string? onlySource=Environment.GetEnvironmentVariable("GMC_INPUT_CROSS_SOURCE_TAB");
        if(firstField is not ("qty" or "price") || onlySource is not (null or "Materials" or "Summary"))
            throw new InvalidOperationException("Use reverse source qty/price and source tab Materials/Summary.");
        string otherField=firstField=="qty"?"price":"qty";
        FrameworkElement Panel(string tab)=>(FrameworkElement)((Border)page.FindName(tab+"Panel")).Child;
        DataGrid Grid(string tab)=>tab=="Estimate"?(DataGrid)page.FindName("EstimateGrid"):(DataGrid)Panel(tab).FindName(tab+"Grid");
        RadioButton Radio(string tab)=>(RadioButton)page.FindName(tab+"ModeTab");
        DataGridColumn? Column(DataGrid grid,string tab,string field)=>grid.Columns.FirstOrDefault(c=>
            c.Visibility==Visibility.Visible&&!c.IsReadOnly&&(RuntimeInputBurstChecks.NativeField(tab,c.SortMemberPath)==field||
                RuntimeInputBurstChecks.NativeField(tab,c.Header?.ToString()??"")==field));
        Dictionary<long,object> Rows(DataGrid grid)=>grid.Items.Cast<object>().Select(r=>(Id:PhysicalId(r),Row:r))
            .Where(x=>x.Id>0).GroupBy(x=>x.Id).Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.Single().Row);
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History()=>
            state("_scopedUndo") is IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)> entries?entries.ToArray():[];
        int Fail(string reason){Console.WriteLine("PHYSICAL_CROSS_REVERSE_DIAGNOSTIC_BLOCKED "+reason);return 1;}
        foreach(string sourceTab in onlySource is not null?new[]{onlySource}:new[]{"Materials","Summary"})
        {
            string mode=sourceTab.ToLowerInvariant();
            if(unsafeState())return 1;
            Radio("Estimate").IsChecked=true;
            Program.PumpUntil(()=>idle()&&Equals(state("_visibleEstimateMode"),"estimate"),sourceTab+" reverse diagnostic warm KP");
            page.UpdateLayout();
            var kp=Grid("Estimate");
            var kpColumn=Column(kp,"Estimate",otherField);
            if(state("_estimate") is not EstimateDocument {Locked:false} parent || parent.ContractId!=document ||
                state("_scopedEstimateFinancial") is not {} parentBasis ||
                Member(parentBasis,"Original") is not SqlFinancialGraphOriginal parentGraph ||
                Member(parentBasis,"FinancialRoots") is not SqlFinancialGraphCommand.FinancialRootSeries parentRoots ||
                Member(parentBasis,"Cursor") is not SqlWriteFeedCursor {IsPartial:false} parentCursor ||
                kpColumn is null)return Fail("exact parent native opening");
            var kpRows=Rows(kp);
            var kpVisible=kpRows.Where(p=>ScopedEnterHarness.VisibleCell(kp,p.Value,kpColumn) is not null).Select(p=>p.Key).ToHashSet();
            Radio(sourceTab).IsChecked=true;
            string costBasisKey=sourceTab=="Materials"?"_scopedMaterialsFinancial":"_scopedSummaryFinancial";
            Program.PumpUntil(()=>idle()&&Equals(state("_visibleEstimateMode"),mode)&&state(costBasisKey) is not null,sourceTab+" reverse diagnostic warm source");
            page.UpdateLayout();
            var cost=Grid(sourceTab);
            var costColumn=Column(cost,sourceTab,firstField);
            if(!ReferenceEquals(parent,state("_estimate")) || !ReferenceEquals(parentBasis,state("_scopedEstimateFinancial")) ||
                state(costBasisKey) is not {} costBasis ||
                Member(costBasis,"Original") is not SqlFinancialGraphOriginal costGraph ||
                Member(costBasis,"FinancialRoots") is not SqlFinancialGraphCommand.FinancialRootSeries costRoots ||
                Member(costBasis,"Cursor") is not SqlWriteFeedCursor {IsPartial:false} costCursor ||
                parentGraph.Identity!=costGraph.Identity||parentGraph.Identity.ContractId!=document||
                costCursor.ProtocolEpoch!=parentCursor.ProtocolEpoch||costCursor.Version!=parentCursor.Version||
                costColumn is null||state("_scopedSession") is not Guid session)return Fail("exact joined warm owner/checkpoint");
            var costRows=Rows(cost);
            bool Eligible(long id,string field)=>kpRows.ContainsKey(id)&&costRows.ContainsKey(id)&&
                parentRoots.CanReserve(parentGraph,id,field)&&costRoots.CanReserve(costGraph,id,field)&&
                parentRoots.Operands.TryGetValue(id,out var a)&&costRoots.Operands.TryGetValue(id,out var b)&&
                a.ProcurementId is null&&b.ProcurementId is null&&a.Fact.Value is null&&b.Fact.Value is null&&
                SqlFinancialGraphCommand.SameFinancialRootOperands(a,b)&&SqlFormulaKeyEvidence.Read(a.Sale.Formulas,field).Value is null&&
                (field=="qty"?a.Sale.Price.Value is double sale&&sale>0:a.Quantity?.Value is double qty&&qty>0);
            long a=costRows.Keys.FirstOrDefault(id=>Eligible(id,firstField)&&ScopedEnterHarness.VisibleCell(cost,costRows[id],costColumn) is not null);
            // B is an independently eligible visible KP control, never edited.
            long b=kpRows.Keys.FirstOrDefault(id=>id!=a&&Eligible(id,otherField)&&kpVisible.Contains(id));
            if(a<=0||b<=0)return Fail(sourceTab+" no pair of visible native roots");
            var ids=new[]{a,b};
            var procurement=ClickCommitProcurement(connection,nonce,document,ids);
            if(procurement.Length!=0)return Fail("absent SQL procurement witness");
            var prior=ReadNative(connection,nonce,document,ids);
            var first=new Sample(new(1,firstField,a,true)){NativeBefore=prior[(a,firstField)]};
            first.Input=InputFor(first.Slot,first.NativeBefore,"reverse");
            var expectedSource=CrossCostExpected(sourceTab,costRows[a],state("_costSummaryData") as CostSummaryData,first);
            if(expectedSource.Length==0)return Fail("independent canonical source oracle");
            int historyCount=History().Length;
            bool prepared=false,sourceMoney=false,active=false,opened=false,sourcePending=false,attempted=false;
            object? burst=null,queue=null;
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
            using(var tx=conn.BeginTransaction(IsolationLevel.Serializable))
            {
                try
                {
                    using(var cmd=new SqlCommand("SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK) "+
                        "JOIN dbo.systems s ON s.id=p.system_id WHERE p.id=@id AND s.contract_id=@doc AND p.parent_id IS NULL",conn,tx))
                    {
                        cmd.CommandTimeout=5;cmd.Parameters.AddWithValue("@id",a);cmd.Parameters.AddWithValue("@doc",document);
                        if(Convert.ToInt64(cmd.ExecuteScalar())!=a)throw new InvalidOperationException("Cannot hold reviewed native A row.");
                    }
                    if(!Gesture(cost,costRows[a],costColumn,first))throw new InvalidOperationException("Cost source refused actual first edit; no replay: "+first.Reason);
                    sourceMoney=MatchesText(firstField,Displayed(costRows[a],firstField),first.Input)&&CrossCostPaint(costRows[a]).SequenceEqual(expectedSource);
                    first.FinancialMoney=sourceMoney;
                    burst=state("_scopedCellBurst");queue=state("_scopedQueue");
                    first.FinancialLane=burst is not null&&ReferenceEquals(Member(burst,"FinancialRootBasis"),costBasis)&&
                        Member(burst,"CompanyRows") is HashSet<long> roots&&roots.SetEquals([a])&&queue is ContractCellSaveQueue {Blocked:false};
                    bool Pending()=>burst is not null&&ReferenceEquals(burst,state("_scopedCellBurst"))&&ReferenceEquals(queue,state("_scopedQueue"))&&
                        Member(burst,"Accepted") is System.Collections.IList {Count:1} entries&&
                        entries.Cast<object>().All(e=>Member(e,"Completion") is Task {IsCompleted:false});
                    if(first.FinancialLane&&sourceMoney&&!unsafeState())
                    {
                        var preparing=Stopwatch.StartNew();
                        Program.PumpUntil(()=>Pending()||unsafeState()||preparing.Elapsed>=TimeSpan.FromSeconds(3),sourceTab+" reverse diagnostic prepared head");
                        prepared=Pending()&&queue is ContractCellSaveQueue {PendingCount:>0};
                        if(prepared&&!unsafeState())
                        {
                            attempted=true;
                            Radio("Estimate").IsChecked=true;
                            // One normal Input dispatcher turn observes the actual
                            // selection; no second gesture even if KP is selected.
                            kp.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Input,new Action(()=>
                            {
                                opened=Equals(state("_visibleEstimateMode"),"estimate")&&Radio("Estimate").IsChecked==true&&kp.IsVisible;
                                active=state("_financialRootPassive") is {} lease&&Member(lease,"Active") is true&&state("_financialRootPassiveCover") is null;
                                sourcePending=Pending()&&History().Length==historyCount;
                            }));
                        }
                    }
                    Console.WriteLine($"PHYSICAL_CROSS_REVERSE_REFUSAL source={sourceTab} a={a} a_field={firstField} control_not_edited={b} held=True prepared={prepared} source_money={sourceMoney} attempted={attempted} opened={opened} active={active} source_pending={sourcePending} second_mutation=False");
                }
                finally{tx.Rollback();}
            }
            Program.PumpUntil(()=>unsafeState()||idle()&&state("_financialRootPassive") is null&&
                state("_financialRootPassiveCover") is not Border {Visibility:Visibility.Visible},sourceTab+" reverse diagnostic actual first ACK");
            if(unsafeState())return 1;
            var final=ReadNative(connection,nonce,document,ids);
            first.Verified=SqlWriteValue.From(double.Parse(first.Input,CultureInfo.InvariantCulture)).MatchesNative(final.GetValueOrDefault((a,firstField)));
            if(burst is not null)VerifyFinancialReceipts("ReverseRefusal"+sourceTab,[first],new HashSet<object>(ReferenceEqualityComparer.Instance){burst},1,connection,nonce,prior,final,session);
            var own=History();
            if(!first.FinancialReceipt||own.Length!=historyCount+1||own[^1].Command.Intent.OperationId!=first.OperationId||
                !SqlWriteReceipt.IsConfirmed(session,own[^1].Command.Intent,own[^1].Result)||own[^1].Result.Receipt is not {} receipt)
                return Fail("cannot prove the sole actual own A receipt; do not guess an inverse");
            var expected=prior.ToDictionary(p=>p.Key,p=>p.Value);
            foreach(var c in receipt.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.Position))
                if(expected.ContainsKey((c.Target.Id,c.Target.Field)))expected[(c.Target.Id,c.Target.Field)]=c.After.Value;
            bool Exact(Dictionary<(long Id,string Field),object?> observed,Dictionary<(long Id,string Field),object?> desired)=>
                observed.Count==desired.Count&&desired.All(p=>observed.TryGetValue(p.Key,out var value)&&SqlWriteValue.From(p.Value).MatchesNative(value))&&
                SameClickProcurement(procurement,ClickCommitProcurement(connection,nonce,document,ids));
            bool sole=first.Verified&&Exact(final,expected)&&receipt.Changes.All(c=>c.Target.Entity!=SqlWriteEntity.Position||c.Target.Id==a);
            if(page.FindName("UndoButton") is not Button {IsEnabled:true} undo)return Fail("actual own Undo unavailable");
            undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.PumpUntil(()=>unsafeState()||idle()&&History().Length==historyCount,sourceTab+" reverse diagnostic restore A");
            bool restored=!unsafeState()&&History().Length==historyCount&&Exact(ReadNative(connection,nonce,document,ids),prior);
            bool refusalProved=prepared&&sourceMoney&&attempted&&!opened&&!active&&sourcePending&&sole&&restored;
            Console.WriteLine($"PHYSICAL_CROSS_REVERSE_DIAGNOSTIC_RESULT source={sourceTab} refusal_proved={refusalProved} sole_own_a_exact={sole} restored_exact={restored} source_pending={sourcePending} second_mutation=False feature_pass=False");
            if(!refusalProved)return 1;
        }
        // Diagnostic evidence of a refusal never passes the reverse feature.
        return 1;
    }

}