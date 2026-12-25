using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimePhysicalInputChecks
{
    // Hold the first physical SQL row lock while every distinct real editor
    // is opened and committed. No test-generated writer or synthetic ACK.
    private static int RunMixedIndependentSeries(EstimateView page,string connection,string nonce,int document,
        Func<string,object?> state,Func<bool> idle,Func<bool> unsafeState,string tab,bool financialRootNotes=false,bool financialRootIdentity=false,bool clickCommit=false,bool clickIncludePlan=false)
    {
        bool company=financialRootNotes || financialRootIdentity || clickCommit &&
            state("_scopedEstimateIdentity") is SqlEstimateIdentityOriginal clickIdentity && clickIdentity.Owner.CompanyId.HasValue;
        if((!clickCommit && document!=(company?20066:30072)) ||
            Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")!="YES" || tab is not ("Estimate" or "Materials" or "Summary"))
            throw new InvalidOperationException(clickCommit?"Click-commit requires an exact disposable KP and supported tab.":"Only the reviewed disposable documents 20066/30072 are supported.");
        int Fail(string reason){Console.WriteLine((clickCommit?"CLICK_COMMIT_BLOCKED ":"MIXED_INDEPENDENT_BLOCKED ")+tab+" "+reason);return 1;}
        ((RadioButton)page.FindName(tab+"ModeTab")).IsChecked=true;
        Program.PumpUntil(()=>idle()&&(tab=="Estimate" || (tab=="Materials"?state("_materialsData"):state("_costSummaryData")) is not null),"independent mixed open");
        if((!clickCommit||clickIncludePlan) && tab=="Estimate" && page.FindName("PurchaseToggle") is CheckBox purchase && purchase.IsEnabled)purchase.IsChecked=true;
        var grid=tab=="Estimate"?(DataGrid)page.FindName("EstimateGrid"):
            (DataGrid)((FrameworkElement)((Border)page.FindName(tab+"Panel")).Child).FindName(tab+"Grid");
        DataGridColumn? Col(string f)=>grid.Columns.FirstOrDefault(c=>!c.IsReadOnly&&c.Visibility==Visibility.Visible&&
            (RuntimeInputBurstChecks.NativeField(tab,c.SortMemberPath)==f||RuntimeInputBurstChecks.NativeField(tab,c.Header?.ToString()??"")==f));
        var noteField=tab=="Materials"?"cost_note":"note";
        var fields=financialRootNotes && financialRootIdentity?new List<string>{"qty",noteField,"name","price","unit","purchase_price"}:
            financialRootNotes?new List<string>{"qty",noteField,"price","purchase_price"}:new List<string>{"qty","name","price","unit","purchase_price"};
        bool reverse=Environment.GetEnvironmentVariable("GMC_INPUT_MIXED_REVERSE")=="1";
        bool beforePrepare=company && Environment.GetEnvironmentVariable(financialRootIdentity?"GMC_INPUT_FINANCIAL_ROOT_IDENTITY_UNPREPARED":"GMC_INPUT_FINANCIAL_ROOT_NOTE_UNPREPARED")=="1";
        if(beforePrepare && reverse)throw new InvalidOperationException("The unprepared-head check requires numeric before text.");
        if(company && reverse) (fields[0],fields[1])=(fields[1],fields[0]);
        if(!company && tab!="Summary")fields.Insert(2,tab=="Estimate"?"note":"cost_note");
        if(clickCommit)fields=clickIncludePlan?["qty","price","purchase_price","qty"]:["qty","price","qty","price"];
        string? procurementMode=clickCommit?Environment.GetEnvironmentVariable("GMC_INPUT_CLICK_PROCUREMENT"):null;
        if(procurementMode is not (null or "absent" or "retained"))return Fail("invalid procurement mode (absent or retained)");
        bool ProcurementEligible(long? id)=>clickCommit?procurementMode switch
        {"absent"=>id is null,"retained"=>id is >0,_=>id is null or >0}:company?id is >0:id is null;
        if(fields.Any(f=>Col(f) is null) || state("_scopedEstimateIdentity") is not SqlEstimateIdentityOriginal identity ||
            state("_scopedSession") is not Guid session)return Fail("native owner/columns");
        if(clickCommit && (identity.Nonce!=nonce || identity.Owner is not {Kind:"kp",Schema32Fixture:true,Locked:false,StageOf:null,
            AgreementId:null,BaseContractId:null} owner || owner.ContractId!=document || owner.CompanyId.HasValue!=company))
            return Fail("exact ordinary standalone native owner");
        if(clickCommit)grid.UpdateLayout();
        bool Leaf(object row)
        {
            var id=PhysicalId(row);
            return id>0 && identity.Rows.TryGetValue(id,out var native) &&
                !identity.HasChildren(id) && native is {Parent:null,StageSource:null,SourceOwner:null,Outside:not true} &&
                !EstimateStatistics.IsWorkName(native.Name.Value as string??"") && (row switch
                {
                    EstimateView.MaterialsRow {HasFact:false,HasChildren:false,Source:{Fact:null} material}=>ProcurementEligible(material.NativeProcurementId),
                    EstimateView.SummaryRow=>state("_costSummaryData") is CostSummaryData data && data.Rows.Any(r=>r.Id==id && !r.Kids && !r.Fact && r.FactPrice is null && ProcurementEligible(r.NativeProcurementId)),
                    EditableEstimateRow=>true,_=>false
                });
        }
        // The click-commit scenario is a visible-cell test, not a scroll test.
        // Never realize/scroll the destination while its predecessor is editing.
        bool Visible(object row)=>!clickCommit || fields.Distinct().All(f=>ScopedEnterHarness.VisibleCell(grid,row,Col(f)!) is not null);
        var roots=grid.Items.Cast<object>().Where(row=>Leaf(row)&&Visible(row)).Take(fields.Count+1).ToArray();
        if(company)
        {
            if(state(tab=="Materials"?"_scopedMaterialsFinancial":tab=="Summary"?"_scopedSummaryFinancial":"_scopedEstimateFinancial") is not {} basis ||
                Member(basis,"FinancialRoots") is not SqlFinancialGraphCommand.FinancialRootSeries series ||
                Member(basis,"Original") is not SqlFinancialGraphOriginal graph || state(tab=="Materials"?"_scopedMaterialsCells":"_scopedCells") is not {} cells)return Fail("financial native roots");
            var notes=tab=="Materials" && Member(cells,"AdditionalText") is IReadOnlyDictionary<(long Id,string Field),SqlNoteWriteBaseline> text?
                text.Where(p=>p.Key.Field==noteField).ToDictionary(p=>p.Key.Id,p=>p.Value):
                Member(cells,"Notes") as IReadOnlyDictionary<long,SqlNoteWriteBaseline>;
            if(financialRootNotes && notes is null)return Fail("financial note originals");
            var candidates=grid.Items.Cast<object>().Where(row=>Leaf(row)&&Visible(row) && (!clickCommit ||
                series.Operands.TryGetValue(PhysicalId(row),out var operand) && ProcurementEligible(operand.ProcurementId))).ToArray();
            var selected=new List<object>();
            foreach(var field in fields)
            {
                bool IdentityCandidate(long id)
                {
                    if(!series.MatchesIdentityOriginal(graph,identity,id,field))return false;
                    var native=identity.Rows[id];
                    var input=InputFor(new(selected.Count+1,field,id,true),field=="name"?native.Name.Value:native.Unit.Value,"independent");
                    return Area.AutoArea(native.Name.Value as string,native.Unit.Value as string).Value==
                        Area.AutoArea(field=="name"?input:native.Name.Value as string,field=="unit"?input:native.Unit.Value as string).Value;
                }
                var target=candidates.FirstOrDefault(row=>!selected.Contains(row) && (field==noteField?
                    notes?.TryGetValue(PhysicalId(row),out var n)==true&&series.MatchesNoteNative(graph,PhysicalId(row),n):
                    field is ("name" or "unit")?IdentityCandidate(PhysicalId(row)):series.CanReserve(graph,PhysicalId(row),field)));
                if(target is null)return Fail("financial native root "+field);selected.Add(target);
            }
            var control=candidates.FirstOrDefault(row=>!selected.Contains(row));if(control is null)return Fail("control");selected.Add(control);roots=selected.ToArray();
        }
        if(roots.Length!=fields.Count+1)return Fail(clickCommit?"five actually visible independent roots":"ordinary roots");
        if(clickCommit && roots.Select(PhysicalId).Distinct().Count()!=roots.Length)return Fail("distinct native visible roots");
        var ids=roots.Select(PhysicalId).ToArray();var before=ReadNative(connection,nonce,document,ids,includeNotes:true,includeCatalog:financialRootIdentity);
        var samples=fields.Select((f,i)=>new Sample(new(i+1,f,ids[i],true)){Input=InputFor(new(i+1,f,ids[i],true),before[(ids[i],f)],"independent")}).ToArray();
        if(!company && !clickCommit)samples[0].Input="="+samples[0].Input+"+0";
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History()=>((IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)>)state("_scopedUndo")!).ToArray();
        int count=History().Length;object? burst=null,queue=null;
        var currentOwner=state("_estimate");var currentCursor=state("_scopedCursor");
        if(clickCommit && (currentOwner is not EstimateDocument {Locked:false} shown || shown.ContractId!=document ||
            currentCursor is not SqlWriteFeedCursor {IsPartial:false} cursor || cursor.ProtocolEpoch!=identity.Owner.ProtocolEpoch))
            return Fail("exact displayed owner/checkpoint");
        var procBefore=clickCommit?ClickCommitProcurement(connection,nonce,document,ids):null;
        if(clickCommit && (procurementMode=="absent" && procBefore!.Length!=0 || procurementMode=="retained" && !procBefore!.Select(row=>Convert.ToInt64(row[0],CultureInfo.InvariantCulture)).Order().SequenceEqual(ids.Order())))
            return Fail("SQL procurement identity does not match the requested mode");
        if(clickCommit)Console.WriteLine($"CLICK_COMMIT_FIXTURE tab={tab} document={document} fields={string.Join(',',fields)} procurement_mode={procurementMode??"proved_native"} procurement_rows_before={procBefore!.Length} targets={ids.Length}");
        bool withinBudget=true;
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=conn.BeginTransaction(System.Data.IsolationLevel.Serializable))
        {
            using var cmd=new SqlCommand("SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK) JOIN dbo.systems s ON s.id=p.system_id WHERE p.id=@id AND s.contract_id=@doc AND p.parent_id IS NULL",conn,tx);
            cmd.CommandTimeout=5;cmd.Parameters.AddWithValue("@id",ids[0]);cmd.Parameters.AddWithValue("@doc",document);
            if(Convert.ToInt64(cmd.ExecuteScalar())!=ids[0])return Fail("held native root");
            try
            {
                if(clickCommit)
                {
                    bool Pending(int accepted)
                    {
                        burst??=state("_scopedCellBurst");queue??=state("_scopedQueue");
                        return burst is not null && queue is ContractCellSaveQueue {Blocked:false} &&
                            ReferenceEquals(burst,state("_scopedCellBurst")) && ReferenceEquals(queue,state("_scopedQueue")) &&
                            ReferenceEquals(currentOwner,state("_estimate")) && ReferenceEquals(currentCursor,state("_scopedCursor")) &&
                            ReferenceEquals(currentOwner,Member(burst,"Document")) && ReferenceEquals(currentCursor,Member(burst,"Cursor")) &&
                            History().Length==count && !unsafeState() && Member(burst,"Accepted") is IList entries &&
                            entries.Cast<object>().All(e=>Member(e,"Completion") is Task {IsCompleted:false}) &&
                            (!company?entries.Count==accepted:Member(burst,"CompanyRows") is HashSet<long> reserved &&
                             reserved.SetEquals(samples.Take(accepted).Select(s=>s.Slot.Id)) &&
                             Member(burst,"FinancialReservations") is IList reservations && reservations.Count==accepted);
                    }
                    if(!ClickCommitGestures(tab,grid,roots,fields.Select(f=>Col(f)!).Append(Col("qty")!).ToArray(),samples,Pending,out withinBudget))
                        return Fail("visible click/commit/editor/FIFO before ACK");
                    Program.PumpUntil(()=>unsafeState()||burst is not null && Member(burst,"Accepted") is IList {Count:>0},
                        "actual first native writer while click series lock held");
                    if(!Pending(samples.Length) || queue is not ContractCellSaveQueue {PendingCount:>0})return Fail("held actual writer/FIFO");
                }
                else for(int i=0;i<samples.Length;i++)
                {
                    if(!Gesture(grid,roots[i],Col(fields[i])!,samples[i]))return Fail("pre-ACK editor "+fields[i]);
                    burst??=state("_scopedCellBurst");queue??=state("_scopedQueue");
                    if(company && i==0 && burst is not null && !beforePrepare)
                        Program.PumpUntil(()=>Member(burst,"Accepted") is IList {Count:1},"first native writer while lock held");
                    if(burst is null || queue is null || !ReferenceEquals(burst,state("_scopedCellBurst")) || !ReferenceEquals(queue,state("_scopedQueue")) ||
                        Member(burst,"Accepted") is not IList entries || History().Length!=count ||
                        beforePrepare && i<=1 && (entries.Count!=0 || Member(burst,"Preparation") is not Task {IsCompleted:false}) ||
                        entries.Cast<object>().Any(e=>Member(e,"Completion") is not Task {IsCompleted:false}) ||
                        (!company?entries.Count!=i+1:Member(burst,"CompanyRows") is not HashSet<long> reserved || reserved.Count!=i+1 ||
                            Member(burst,"FinancialTextReservations") is not IDictionary noteSlots || noteSlots.Count!=fields.Take(i+1).Count(f=>f==noteField || financialRootIdentity && f is ("name" or "unit"))))return Fail("pre-ACK FIFO "+fields[i]);
                }
            }
            finally {tx.Rollback();}
        }
        Program.PumpUntil(()=>idle()||unsafeState(),"independent mixed terminal");
        var catalogs=new Dictionary<long,object?>();
        if(financialRootIdentity)
        {
            foreach(var step in History().Skip(count).Where(s=>s.Command.Adapter is SqlEstimateIdentityCommand))
            {
                if(step.Command.Adapter is not SqlEstimateIdentityCommand text || step.Result.Receipt is not {} receipt ||
                    text.CompanyFinancialRootTextAfter(identity,receipt,session) is not {} native)return Fail("catalog receipt");
                catalogs.Add(native.Id,native.Catalog.Value);
            }
            if(catalogs.Count!=fields.Count(f=>f is "name" or "unit"))return Fail("catalog count");
        }
        bool Native(IReadOnlyCollection<Sample> changes)
        {
            var after=ReadNative(connection,nonce,document,ids,includeNotes:true,includeCatalog:financialRootIdentity);
            bool Map(KeyValuePair<(long Id,string Field),object?> p,object? value,Sample numeric)
            {
                var map=SqlWriteValue.From(p.Value);var field=numeric.Slot.Field;
                var key=SqlFormulaKeyEvidence.Read(map,field);var desired=SqlFormulaKeyEvidence.FromInput(field,numeric.Input);
                var next=SqlFormulaKeyEvidence.Patch(map,field,key,desired);
                return (changes.Contains(numeric)?next:SqlFormulaKeyEvidence.Patch(next,field,desired,key)).MatchesNative(value);
            }
            if(clickCommit && (procBefore is null || !SameClickProcurement(procBefore,ClickCommitProcurement(connection,nonce,document,ids))))
                return false;
            return after.Count==before.Count && before.All(p=>after.TryGetValue(p.Key,out var value) &&
                (p.Key.Field=="catalog_item_id"?
                    SqlWriteValue.From(changes.Any(sample=>sample.Slot.Id==p.Key.Id && sample.Slot.Field is ("name" or "unit"))?catalogs[p.Key.Id]:p.Value).MatchesNative(value):
                p.Key.Field=="formulas" && samples.SingleOrDefault(sample=>sample.Slot.Id==p.Key.Id && sample.Slot.Field is ("qty" or "price" or "purchase_price")) is {} numeric?
                    Map(p,value,numeric): changes.SingleOrDefault(sample=>p.Key==(sample.Slot.Id,sample.Slot.Field)) is {} changed?
                        (clickCommit?SqlWriteValue.From(double.Parse(changed.Input,CultureInfo.InvariantCulture)).MatchesNative(value):
                            MatchesNative(changed.Slot.Field,value,NumberText.FormulaText(changed.Input) is not null && changed.Slot.Field is ("qty" or "price" or "purchase_price")?NumberText.Parse(changed.Input)!.Value.ToString(CultureInfo.InvariantCulture):changed.Input)):
                            clickCommit?SqlWriteValue.From(p.Value).MatchesNative(value):Equals(value,p.Value)));
        }
        if(unsafeState() || History().Length!=count+samples.Length || !Native(samples) || !History().Skip(count).Zip(samples).All(pair=>
            SqlWriteReceipt.IsConfirmed(session,pair.First.Command.Intent,pair.First.Result) && pair.First.Command.Intent.Changes.Any(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,pair.Second.Slot.Id,pair.Second.Slot.Field))))return Fail("terminal receipts/native");
        for(int i=samples.Length-1;i>=0;i--)
        {
            if(page.FindName("UndoButton") is not Button {IsEnabled:true} button)return Fail("own undo");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Program.PumpUntil(()=>idle()||unsafeState(),"independent undo");
            if(unsafeState() || clickCommit && History().Length!=count+i || !Native(samples.Take(i).ToArray()))return Fail("undo native");
        }
        for(int i=1;i<=samples.Length;i++)
        {
            if(page.FindName("RedoButton") is not Button {IsEnabled:true} button)return Fail("own redo");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Program.PumpUntil(()=>idle()||unsafeState(),"independent redo");
            if(unsafeState() || clickCommit && History().Length!=count+i || !Native(samples.Take(i).ToArray()))return Fail("redo native");
        }
        if(clickCommit)
        {
            Console.WriteLine($"CLICK_COMMIT_RESULT {tab} document={document} company={company} native_receipts_undo_redo=True budget={withinBudget} held_writer=True edits={samples.Length} independent_next={samples.Length-1}");
            return withinBudget?0:1;
        }
        Console.WriteLine($"PASS MIXED_INDEPENDENT {tab} {samples.Length} distinct real editors before first ACK, one FIFO, native control/receipt/Undo/Redo exact"+(beforePrepare?", text reserved before first writer preparation":""));return 0;
    }

    // Real held acknowledged reader, real routed edits, independent native
    // fields and two own inverse/redo tickets. Only reviewed disposable KP.
    private static int RunMixedIdentityMatrix(EstimateView page,string connection,string nonce,int document,
        Func<string,object?> state,Func<bool> idle,Func<bool> unsafeState,string tab,bool company=false)
    {
        if(document!=(company?20066:30072) || Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")!="YES" || tab is not ("Estimate" or "Materials" or "Summary"))
            throw new InvalidOperationException("Only the reviewed disposable documents 20066/30072 are supported.");
        string number=Environment.GetEnvironmentVariable("GMC_INPUT_MIXED_NUMBER")??"qty";
        string text=Environment.GetEnvironmentVariable("GMC_INPUT_MIXED_TEXT")??"name";
        bool reverse=Environment.GetEnvironmentVariable("GMC_INPUT_MIXED_REVERSE")=="1";
        bool same=company || Environment.GetEnvironmentVariable("GMC_INPUT_MIXED_SAME_ROW")=="1";
        bool formula=Environment.GetEnvironmentVariable("GMC_INPUT_MIXED_FORMULA")=="1";
        bool note=text=="note"&&tab=="Estimate" || text=="cost_note"&&tab=="Materials";
        if(number is not ("qty" or "price" or "purchase_price") || !note&&text is not ("name" or "unit") || !company&&!reverse&&tab=="Estimate"&&number=="purchase_price" || company && (note || formula))
            throw new InvalidOperationException("Only native literal roots in the proven mixed directions.");
        long a=71124,b=same?a:71125;long control=71126;
        long[] ids=[71124,71125,control];
        int Fail(string reason){Console.WriteLine("MIXED_IDENTITY_BLOCKED "+tab+" "+reason);return 1;}
        ((RadioButton)page.FindName(tab+"ModeTab")).IsChecked=true;
        Program.PumpUntil(()=>idle()&&(tab=="Estimate" || (tab=="Materials"?state("_materialsData"):state("_costSummaryData")) is not null),"mixed identity open "+tab);
        if(tab=="Estimate" && number=="purchase_price" && page.FindName("PurchaseToggle") is CheckBox purchase && purchase.IsEnabled)purchase.IsChecked=true;
        var grid=tab=="Estimate"?(DataGrid)page.FindName("EstimateGrid"):
            (DataGrid)((FrameworkElement)((Border)page.FindName(tab+"Panel")).Child).FindName(tab+"Grid");
        var stamp=Guid.NewGuid().ToString("N")[..8];
        SqlEstimateIdentityOriginal? companySource=null;SqlFinancialGraphOriginal? companyBasis=null;
        SqlFinancialGraphCommand.FinancialRootSeries? companySeries=null;
        if(company)
        {
            if(state("_scopedEstimateIdentity") is not SqlEstimateIdentityOriginal original ||
                state(tab=="Materials"?"_scopedMaterialsFinancial":tab=="Summary"?"_scopedSummaryFinancial":"_scopedEstimateFinancial") is not {} basis ||
                Member(basis,"Original") is not SqlFinancialGraphOriginal graph ||
                Member(basis,"FinancialRoots") is not SqlFinancialGraphCommand.FinancialRootSeries series)return Fail("company source");
            companySource=original;companyBasis=graph;companySeries=series;
            bool Target(long id)
            {
                if(!series.CanReserve(graph,id,number) || !series.MatchesIdentityOriginal(graph,original,id,text))return false;
                var row=original.Rows[id];var proposed=InputFor(new(2,text,id,true),text=="name"?row.Name.Value:row.Unit.Value,stamp);
                return Area.AutoArea(row.Name.Value as string,row.Unit.Value as string).Value==
                    Area.AutoArea(text=="name"?proposed:row.Name.Value as string,text=="unit"?proposed:row.Unit.Value as string).Value;
            }
            var shown=grid.Items.Cast<object>().Select(PhysicalId).Where(id=>id>0).Distinct().ToArray();
            a=shown.FirstOrDefault(Target);b=a;
            control=shown.FirstOrDefault(id=>id!=a && series.Operands.ContainsKey(id));
            if(a<=0 || control<=0)return Fail("same company root/control");
            ids=[a,control];
        }
        object Row(long id)=>grid.Items.Cast<object>().Single(r=>PhysicalId(r)==id);
        DataGridColumn Col(string f)=>grid.Columns.Single(c=>!c.IsReadOnly&&c.Visibility==Visibility.Visible&&
            (RuntimeInputBurstChecks.NativeField(tab,c.SortMemberPath)==f||RuntimeInputBurstChecks.NativeField(tab,c.Header?.ToString()??"")==f));
        var before=ReadNative(connection,nonce,document,ids,includeNotes:note,includeCatalog:company);
        if(before.Count!=ids.Length*(NativeFields.Length+(note?2:0)+(company?1:0)) || state("_scopedSession") is not Guid session)return Fail("native owner");
        var scalar=new Sample(new(1,number,a,true)){Input=InputFor(new(1,number,a,true),before[(a,number)],"mixed")};
        if(formula)scalar.Input="="+scalar.Input+"+0";
        var label=new Sample(new(2,text,b,true)){Input=InputFor(new(2,text,b,true),before[(b,text)],stamp)};
        var first=reverse?label:scalar;var second=reverse?scalar:label;
        var nativeNumber=(double)NumberText.Parse(scalar.Input)!.Value;
        var rowA=Row(a);var rowB=Row(b);
        string[] wanted=rowA switch
        {
            EditableEstimateRow kp=>[EstimateVisualPolicy.AmountText(Money.Amount(number=="qty"?Money.FromDouble(nativeNumber):kp.Source.Qty,
                number=="price"?Money.FromDouble(nativeNumber):kp.Source.Price))],
            EstimateView.MaterialsRow {Source:{} source}=>MaterialPaint(MaterialOracle(number=="qty"?source with {Qty=Money.FromDouble(nativeNumber)}:
                number=="price"?source with {Price=Money.FromDouble(nativeNumber)}:source with {Plan=Money.FromDouble(nativeNumber)})),
            EstimateView.SummaryRow when state("_costSummaryData") is CostSummaryData data=>ExpectedSummary(data),
            _=>[]
        };
        string[] ExpectedSummary(CostSummaryData data)
        {
            var delta=new SqlWriteChange(new(SqlWriteEntity.Position,a,number),SqlWriteValue.From(before[(a,number)]),SqlWriteValue.From(nativeNumber));
            var result=SqlServerCostSummary.PreparedMoneyRows(data,[a],[delta]).GetValueOrDefault(a);
            return result is null?[]:[SumText(result.MCost),SumText(result.MSell),SumText(result.MCost+result.WCost),
                SumText(result.MSell+result.WSell),SummaryMoneyDisplay.Margin(result.MCost,result.MSell).Text];
        }
        string[] Paint()=>rowA switch
        {
            EditableEstimateRow kp=>[kp.DisplayAmountText],EstimateView.MaterialsRow material=>MaterialPaint(material),
            EstimateView.SummaryRow summary=>SummaryPaint(summary),_=>[]
        };
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History()=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)state("_scopedUndo")!).ToArray();
        int count=History().Length;
        if(!Gesture(grid,reverse?rowB:rowA,Col(first.Slot.Field),first))return Fail("first editor");
        var (read,reload)=ScopedEnterHarness.HoldConfirmedReadback(page);
        var fifo=state("_scopedCellBurst");var queue=state("_scopedQueue");
        if(History().Length!=count+1 || fifo is null || queue is null)return Fail("first receipt");
        if(!Gesture(grid,reverse?rowA:rowB,Col(second.Slot.Field),second) || !read.IsCancellationRequested ||
            !ReferenceEquals(fifo,state("_scopedCellBurst")) || !ReferenceEquals(queue,state("_scopedQueue")) || Member(fifo,"Accepted") is not IList entries ||
            (company?Member(fifo,"FinancialReservations") is not IList {Count:1} || Member(fifo,"FinancialTextReservations") is not IDictionary {Count:1}:entries.Count!=2))
            return Fail("second editor/FIFO");
        bool money=wanted.Length>0&&Paint().SequenceEqual(wanted);
        Program.PumpUntil(()=>reload.IsCompleted,"obsolete mixed identity read");reload.GetAwaiter().GetResult();
        Program.PumpUntil(()=>idle()||unsafeState(),"mixed identity terminal");
        var after=ReadNative(connection,nonce,document,ids,includeNotes:note,includeCatalog:company);
        var rawMap=SqlWriteValue.From(before[(a,"formulas")]);
        var beforeKey=SqlFormulaKeyEvidence.Read(rawMap,number);var afterKey=SqlFormulaKeyEvidence.FromInput(number,scalar.Input);
        var expectedMap=SqlFormulaKeyEvidence.Patch(rawMap,number,beforeKey,afterKey);
        // The existing logical-key inverse intentionally preserves unrelated
        // current tokens, not the formatting of the original JSON container.
        var undoMap=company?rawMap:SqlFormulaKeyEvidence.Patch(expectedMap,number,afterKey,beforeKey);
        SqlWriteValue? assignedCatalog=null;
        if(company)
        {
            var steps=History().Skip(count).ToArray();
            if(steps.Length!=2 || companySource is null || companyBasis is null || companySeries is null ||
                steps[reverse?0:1].Command.Adapter is not SqlEstimateIdentityCommand actualText ||
                steps[reverse?0:1].Result.Receipt is not {} ownLabel || steps[reverse?1:0].Command.Adapter is not SqlFinancialGraphCommand actualNumber ||
                steps[reverse?1:0].Result.Receipt is not {} ownNumber)return Fail("company receipts");
            var detached=reverse?null:companySeries.ConfirmedIdentityAfterNumber(companyBasis,companySource,a,actualNumber,ownNumber,session);
            if(!reverse && detached is null || actualText.CompanyFinancialRootTextAfter(companySource,ownLabel,session,detached) is not {} assigned)
                return Fail("company catalog/identity");
            assignedCatalog=assigned.Catalog;
        }
        bool Native(IReadOnlyCollection<Sample> changes,Dictionary<(long Id,string Field),object?> observed)=>
            observed.Count==before.Count && before.All(p=>observed.TryGetValue(p.Key,out var value) &&
                (company && p.Key==(a,"catalog_item_id")?
                    (changes.Contains(label)?assignedCatalog!:SqlWriteValue.From(p.Value)).MatchesNative(value):
                p.Key==(a,"formulas")?(changes.Contains(scalar)?expectedMap:undoMap).MatchesNative(value):
                    changes.SingleOrDefault(sample=>p.Key==(sample.Slot.Id,sample.Slot.Field)) is {} changed?
                        MatchesNative(changed.Slot.Field,value,ReferenceEquals(changed,scalar)?nativeNumber.ToString("R",CultureInfo.InvariantCulture):changed.Input):Equals(value,p.Value)));
        bool receipts=!unsafeState()&&History().Length==count+2&&History().Skip(count).Zip(new[]{first,second}).All(pair=>
            SqlWriteReceipt.IsConfirmed(session,pair.First.Command.Intent,pair.First.Result)&&pair.First.Command.Intent.Changes.Any(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,pair.Second.Slot.Id,pair.Second.Slot.Field)));
        if(!receipts || !Native([first,second],after) || !money)return Fail("money/receipts/native");
        foreach(var (undo,expected) in new (bool,Sample[])[]{(true,[first]),(true,[]),(false,[first]),(false,[first,second])})
        {
            if(page.FindName(undo?"UndoButton":"RedoButton") is not Button {IsEnabled:true} button)return Fail("history unavailable");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.PumpUntil(()=>idle()||unsafeState(),"mixed identity history");
            if(unsafeState()||!Native(expected,ReadNative(connection,nonce,document,ids,includeNotes:note,includeCatalog:company)))return Fail("history native");
        }
        Console.WriteLine($"PASS MIXED_IDENTITY {tab} {number}/{text} reverse={reverse} same={same} formula={formula} company={company} two exact receipts+four history; immediate row money and control exact");
        return 0;
    }

    // Observe the actual reload lease in this test window's dispatcher. Never
    // manufacture a lease or call private admission; input is real routed WPF.
    private static int RunMaterialQuantityText(EstimateView page,string connection,string nonce,int document,
        Func<string,object?> state,Func<bool> idle,Func<bool> unsafeState)
    {
        if(document!=30072 || Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")!="YES")
            throw new InvalidOperationException("Only the reviewed disposable document 30072 is supported.");
        const long a=71124,other=71125,control=71126;
        long b=Environment.GetEnvironmentVariable("GMC_INPUT_MATERIAL_QTY_TEXT_SAME_ROW")=="1"?a:other;
        var ids=new[]{a,other,control};
        int Fail(string reason){Console.WriteLine("MATERIAL_MIXED_BLOCKED "+reason);return 1;}
        ((RadioButton)page.FindName("MaterialsModeTab")).IsChecked=true;
        Program.PumpUntil(()=>idle()&&state("_materialsData") is CostMaterialsData,"mixed open Materials");
        var panel=(FrameworkElement)((Border)page.FindName("MaterialsPanel")).Child;
        var grid=(DataGrid)panel.FindName("MaterialsGrid");
        EstimateView.MaterialsRow? Row(long id)=>grid.Items.Cast<object>().OfType<EstimateView.MaterialsRow>().SingleOrDefault(r=>PhysicalId(r)==id);
        DataGridColumn? Col(string field)=>grid.Columns.SingleOrDefault(c=>!c.IsReadOnly&&c.Visibility==Visibility.Visible&&
            (RuntimeInputBurstChecks.NativeField("Materials",c.SortMemberPath)==field||RuntimeInputBurstChecks.NativeField("Materials",c.Header?.ToString()??"")==field));
        if(Row(a) is not {Source:{} sourceA,Parent:{} header} rowA || Row(b) is not {} rowB ||
            state("_materialsData") is not CostMaterialsData data || Col("qty") is not {} quantity || Col("name") is not {} name ||
            state("_scopedSession") is not Guid session)return Fail("mount_or_native");
        var before=ReadNative(connection,nonce,document,ids);
        if(before.Count!=3*NativeFields.Length || before[(a,"qty")] is not double old || before[(b,"name")] is not string)
            return Fail("incomplete_native");
        var first=new Sample(new(1,"qty",a,true)){Input=(old+1.25).ToString("R",CultureInfo.InvariantCulture)};
        var second=new Sample(new(2,"name",b,true)){Input="S01 material "+Guid.NewGuid().ToString("N")[..8]};
        var post=sourceA with {Qty=Money.FromDouble(old+1.25)};
        var counts=MaterialsTileTotals.CountBySystem(data.Positions.Select(p=>p.Id==a?post:p));
        if(!counts.BySystem.TryGetValue(sourceA.SystemId,out var g))return Fail("system_totals");
        var expected=MaterialsTileTotals.IncludeTransport(counts.Total,data.TransportAmount,data.TransportCost);
        var render=MaterialOracle(post);
        bool MoneyExact()=>rowA.PendingAmountText==render.PendingAmountText && rowA.PendingPurchaseAmount==render.PendingPurchaseAmount &&
            header.PendingAmountText==Money.Format(g.Rev) &&
            (panel.FindName("MatTileRevValue") as TextBlock)?.Text==Money.Format(expected.Rev);
        grid.ScrollIntoView(rowA,quantity);grid.UpdateLayout();
        var dispatcher=grid.Dispatcher;
        object? lease=null;
        var frame=new DispatcherFrame();
        void Observe(object? _,DispatcherHookEventArgs e)
        {
            if(state("_inputReadback") is {} own){lease=own;frame.Continue=false;}
        }
        dispatcher.Hooks.OperationCompleted+=Observe;
        try
        {
            if(!Gesture(grid,rowA,quantity,first)||state("_scopedCellBurst") is null)return Fail("quantity_enter");
            var timeout=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromSeconds(6)};
            timeout.Tick+=(_,_)=>frame.Continue=false;
            try{timeout.Start();Dispatcher.PushFrame(frame);}finally{timeout.Stop();}
        }
        finally{dispatcher.Hooks.OperationCompleted-=Observe;}
        if(lease is null || state("_scopedCellBurst") is not {} burst || !ReferenceEquals(state("_inputReadback"),lease) ||
            Member(burst,"Accepted") is not IList entries || entries.Count!=1 || state("_scopedQueue") is not {} queue ||
            Member(entries[0]!,"ConfirmedReceipt") is not SqlWriteReceipt qtyReceipt)return Fail("actual_ack_read_lease");
        bool beforeMoney=MoneyExact();
        bool typed=Gesture(grid,rowB,name,second);
        bool ordered=typed && ReferenceEquals(burst,state("_scopedCellBurst")) && ReferenceEquals(queue,state("_scopedQueue")) &&
            entries.Count==2 && ReferenceEquals(Member(burst,"SupersededOwnRead"),lease);
        bool immediateMoney=MoneyExact();
        Program.PumpUntil(()=>idle()||unsafeState(),"mixed quantity/text settle");
        var actual=ReadNative(connection,nonce,document,ids);
        bool native=actual.Count==before.Count && before.All(p=>actual.TryGetValue(p.Key,out var value) &&
            (p.Key==(a,"qty")?MatchesNative("qty",value,first.Input):p.Key==(b,"name")?Equals(value,second.Input):Equals(value,p.Value)));
        bool receipts=ordered && !unsafeState() && Journal(entries[0]!,a,"qty") && Journal(entries[1]!,b,"name") &&
            ReferenceEquals(Member(entries[0]!,"ConfirmedReceipt"),qtyReceipt);
        Console.WriteLine($"MATERIAL_MIXED_QTY_TEXT first={a} second={b} control={control} actual_owned_read={lease is not null} first_attempt={typed} same_fifo={ordered} money_before={beforeMoney} money_after={immediateMoney} native_and_control={native} own_receipts={receipts}");
        if(!receipts||!native)return 1;
        var last=Member(entries[1]!,"Command") as SqlWritePreparedCommand;
        if(last is null)return Fail("identity_command");
        foreach(bool undo in new[]{true,false})
        {
            string key=undo?"_scopedUndo":"_scopedRedo",buttonName=undo?"UndoButton":"RedoButton";
            var history=state(key) as IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>;
            if(history is null || !history.Any() || (undo && history.Last().Command.Intent.OperationId!=last.Intent.OperationId) ||
                page.FindName(buttonName) is not Button {IsEnabled:true} button)return Fail(buttonName+"_not_ready");
            int count=history.Count();button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.PumpUntil(()=>idle()&&state(key) is IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)> h&&h.Count()==count-1,
                "mixed history "+buttonName);
            var observed=ReadNative(connection,nonce,document,ids);
            bool exact=observed.Count==actual.Count && actual.All(p=>observed.TryGetValue(p.Key,out var value) &&
                Equals(value,p.Key==(b,"name")&&undo?before[p.Key]:p.Value));
            Console.WriteLine($"MATERIAL_MIXED_HISTORY route={buttonName} all_native_exact={exact}");
            if(!exact||unsafeState())return 1;
        }
        return beforeMoney&&immediateMoney?0:1;

        bool Journal(object entry,long id,string field)
        {
            if(Member(entry,"Command") is not SqlWritePreparedCommand cmd || Member(entry,"ConfirmedReceipt") is not SqlWriteReceipt own ||
                Member(entry,"Completion") is not Task<ContractCellSaveQueue.Receipt>{IsCompletedSuccessfully:true} task ||
                task.Result.ScopedResult is not {} result || !ReferenceEquals(result.Receipt,own) ||
                !SqlWriteReceipt.IsConfirmed(session,cmd.Intent,result) ||
                !cmd.Intent.Changes.Any(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,id,field)))return false;
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var sql=new SqlCommand("SELECT request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations WHERE client_session_id=@session AND operation_id=@op",conn);
            sql.Parameters.AddWithValue("@session",session);sql.Parameters.AddWithValue("@op",cmd.Intent.OperationId);
            using var rd=sql.ExecuteReader();
            return rd.Read()&&rd.GetFieldValue<byte[]>(0).SequenceEqual(Convert.FromHexString(cmd.Intent.RequestFingerprint))&&
                rd.GetInt32(1)==SqlWriteReceiptCodec.Version&&rd.GetByte(2)==1&&
                SqlWriteReceiptCodec.Decode(rd.GetFieldValue<byte[]>(3),cmd.Intent).Changes.SequenceEqual(own.Changes)&&!rd.Read();
        }
    }
}
