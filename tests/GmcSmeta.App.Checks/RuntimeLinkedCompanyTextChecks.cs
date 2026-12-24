using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// The caller already proved the exact disposable runtime database and owned
// transport. This test drives the real WPF editor, not a substitute writer.
internal static class RuntimeLinkedCompanyTextChecks
{
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private const int Count=30;
    private const double BudgetMs=50;
    private sealed record Candidate(EditableEstimateRow Row,string Field,string Input,SqlEstimateIdentityOriginal.Row Before)
    {
        internal long Id=>Row.Id;
        internal SqlWriteValue Name=>Field=="name"?SqlWriteValue.From(Input):Before.Name;
        internal SqlWriteValue Unit=>Field=="unit"?SqlWriteValue.From(Input):Before.Unit;
        internal string Key=>Catalog.Key(Name.Value as string,Unit.Value as string);
        internal bool Paint(EditableEstimateRow visible,bool undo=false) =>
            visible.Name==((undo?Before.Name:Name).Value as string??"") &&
            visible.Unit==((undo?Before.Unit:Unit).Value as string??"");
    }
    private static object? Get(object o,string key)=>o.GetType().GetField(key,Members)?.GetValue(o) ??
        o.GetType().GetProperty(key,Members)?.GetValue(o);
    private static object[] Accepted(object burst)=>((System.Collections.IEnumerable)
        (Get(burst,"Accepted")??throw new InvalidOperationException("Missing actual FIFO entries"))).Cast<object>().ToArray();

    internal static int Run(EstimateView page,string connection,string nonce)
    {
        if(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")!="YES" ||
            Environment.GetEnvironmentVariable("GMC_COST_DOCUMENT")!="13" ||
            Environment.GetEnvironmentVariable("GMC_INPUT_LINKED_COMPANY_TEXT_ONLY")!="1")
            throw new InvalidOperationException("Linked text diagnostic requires the authorized disposable real KP 13");
        object? Field(string key)=>Get(page,key);
        bool Idle()=>!page.CacheReadOrWriteInProgress && !page.HasUnsettledCacheWrites && !page.NestedCacheAsyncInProgress;
        bool Failed()=>Field("_serverConflict") is true || Field("_saveError") is not null || Field("_scopedUnresolved") is not null;
        string State()=> $"idle={Idle()} conflict={Failed()} pending={Field("_pendingWrites")} readback={Field("_saveAwaitingReadback")} reader={Field("_reloadCancellation") is not null}";
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string stack="_scopedUndo")=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)
                (Field(stack)??throw new InvalidOperationException("Missing own history"))).ToArray();

        ((RadioButton)page.FindName("EstimateModeTab")).IsChecked=true;
        Program.PumpUntil(Idle,"linked text authoritative KP");
        if(Failed())throw new InvalidOperationException("Unresolved preceding edit; never replay: "+State());
        var document=Field("_estimate") as EstimateDocument??throw new InvalidOperationException("Missing real KP");
        var identity=Field("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal??throw new InvalidOperationException("Missing exact native identity");
        var financial=Field("_scopedEstimateFinancial")??throw new InvalidOperationException("Missing financial original");
        var graph=Get(financial,"Original") as SqlFinancialGraphOriginal??throw new InvalidOperationException("Missing financial graph");
        if(identity.Owner.ContractId!=13 || identity.Owner.CompanyId is not >0 || identity.Owner.Locked ||
            !identity.EstimateCells || document.Locked || document.ContractId!=13 || !document.MoneyFromStages ||
            graph.Identity!=identity.Owner || !graph.Graph.HasOtherContract || identity.Nonce!=nonce ||
            graph.FixtureNonce!=nonce || page.CacheRowWeight<2500)
            throw new InvalidOperationException("Expected actual large unsigned linked company KP 13");

        var grid=(DataGrid)page.FindName("EstimateGrid");page.UpdateLayout();
        var columns=grid.Columns.Where(c=>!c.IsReadOnly && c.Visibility==Visibility.Visible &&
            c.SortMemberPath is "name" or "unit").ToDictionary(c=>c.SortMemberPath);
        if(columns.Count!=2){Console.WriteLine("LINKED_TEXT_BLOCKER actual name/unit column hidden or read-only");return 1;}
        var readyMethod=typeof(EstimateView).GetMethod("IdentityBurstReady",Members)!;
        var editorMethod=typeof(EstimateView).GetMethod("CanEditScopedCell",Members)!;
        bool Ready(long id,string field,bool readingOwn=false)=>readyMethod.Invoke(page,[identity,id,field,"estimate",readingOwn]) is true;
        var units=identity.Rows.Values.Select(r=>r.Unit.Value as string).Where(u=>!string.IsNullOrWhiteSpace(u) && u==u.Trim() &&
            u.Length<=32).OfType<string>().Distinct(StringComparer.Ordinal)
            .OrderBy(u=>u is "шт" or "м" or "кг" or "компл" ? 0 : 1).ThenBy(u=>u,StringComparer.Ordinal).ToArray();
        var tag=" [S01-text-"+Guid.NewGuid().ToString("N")[..10]+"]";
        var seen=new HashSet<long>();var candidates=new List<Candidate>();
        int displayed=0,nativeLeaves=0,ready=0;
        foreach(var row in grid.Items.OfType<EditableEstimateRow>())
        {
            if(row.IsSystem||row.IsGroup||row.IsSub||row.IsVirtual||row.IsAreaSummary||row.OutOfKp||!seen.Add(row.Id))continue;
            displayed++;
            if(!identity.Rows.TryGetValue(row.Id,out var native) || native is not {Parent:null,StageSource:null,SourceOwner:null,Outside:false} ||
                identity.HasChildren(row.Id) || SqlEstimateIdentityOriginal.Summary(native) || native.System!=row.Source.SystemId ||
                native.Name.Value is not string oldName || string.IsNullOrWhiteSpace(oldName) ||
                oldName!=row.Source.Name || (native.Unit.Value as string??"")!=row.Source.Unit)continue;
            nativeLeaves++;
            var field=candidates.Count%2==0?"name":"unit";
            if(!Ready(row.Id,field) || editorMethod.Invoke(page,[row,field]) is not true)continue;
            ready++;
            // Unique name retains the existing classifying prefix; unit is a
            // different normalized unit already present in this real document.
            string? input=field=="name"?oldName.TrimEnd()+tag+"-"+row.Id.ToString(CultureInfo.InvariantCulture):
                units.FirstOrDefault(u=>Catalog.Key(oldName,u)!=Catalog.Key(oldName,native.Unit.Value as string));
            if(input is null || string.IsNullOrWhiteSpace(input) ||
                Catalog.Key(field=="name"?input:oldName,field=="unit"?input:native.Unit.Value as string).Length>600)continue;
            if(candidates.Count<Count)candidates.Add(new(row,field,input,native));
        }
        Console.WriteLine($"LINKED_TEXT_CANDIDATES money_from_stages={document.MoneyFromStages} displayed_roots={displayed} native_leaves={nativeLeaves} ready={ready} selected={candidates.Count}/{Count} "+
            $"group={Field("_temporaryGroupMode")} sort={Field("_temporarySort")} flat={Field("_flatTemporaryView")} no_price={Field("_noPriceTemporaryView")}");
        if(candidates.Count<2){Console.WriteLine("LINKED_TEXT_BLOCKER fewer than two actual eligible distinct roots");return 1;}

        bool failed=candidates.Count!=Count,latency=true,leaseConsumed=false;
        var session=(Guid)Field("_scopedSession")!;var priorHistory=History();
        var actual=new List<Candidate>();var phases=new List<(string Name,double Ms)>();
        var timings=new List<(string Target,double Enter,double Next,bool Transition)>();
        var messages=new List<string>();
        object? burst=null,lease=null;
        Stopwatch? previousEnter=null;
        foreach(var c in candidates)
        {
            bool transition=previousEnter is not null;
            string target="unknown";var begin=Stopwatch.StartNew();
            var editor=ScopedEnterHarness.Begin(grid,c.Row,columns[c.Field],(name,ms)=>
            {
                phases.Add((name,ms));
                if(name is "target_visible" or "target_scroll")target=name;
            });
            double beginMs=begin.Elapsed.TotalMilliseconds;
            double nextMs=previousEnter?.Elapsed.TotalMilliseconds??beginMs;
            if(editor is null)
            {
                messages.Add($"LINKED_TEXT_BLOCKED row={c.Id} field={c.Field} target={target} first_attempt=true begin_ms={beginMs:F1} {State()}");
                if(GridEditInteraction.EditingCellContent(grid) is not null)
                {grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);}
                failed=true;break; // never retry, fall back or replay
            }
            if(actual.Count==1)
            {
                leaseConsumed=burst is not null && lease is not null &&
                    ReferenceEquals(Get(burst,"SupersededOwnRead"),lease) && Field("_inputReadback") is null &&
                    ReferenceEquals(Field("_scopedCellBurst"),burst);
                if(!leaseConsumed){grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);failed=true;break;}
            }
            editor.Text=c.Input;
            var enter=Stopwatch.StartNew();previousEnter=enter;ScopedEnterHarness.Enter(grid);
            double enterMs=enter.Elapsed.TotalMilliseconds;
            var current=Field("_scopedCellBurst");
            var entries=current is null?Array.Empty<object>():Accepted(current);
            var expected=new SqlWriteChange(new(SqlWriteEntity.Position,c.Id,c.Field),
                c.Field=="name"?c.Before.Name:c.Before.Unit,SqlWriteValue.From(c.Input));
            bool exact=current is not null && (burst is null || ReferenceEquals(current,burst)) &&
                Get(current,"CompanyRows") is null && Get(current,"AddressedPurchaseLane") is false &&
                Get(current,"CostTabOwner") is null && entries.Length==actual.Count+1 &&
                entries.All(e=>Get(e,"Command") is SqlWritePreparedCommand {Adapter:SqlEstimateIdentityCommand}) &&
                Get(entries[^1],"Command") is SqlWritePreparedCommand cmd && cmd.Adapter is SqlEstimateIdentityCommand text &&
                text.MatchesOrdinaryTextQueueOriginal(identity,c.Id,c.Field) &&
                cmd.Intent.Changes.SequenceEqual(new[]{expected});
            if(!exact)
            {
                messages.Add($"LINKED_TEXT_FALLBACK row={c.Id} field={c.Field} exact_pure_fifo=false; no replay {State()}");
                if(GridEditInteraction.EditingCellContent(grid) is not null)
                {grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);}
                failed=true;break;
            }
            burst=current;actual.Add(c);
            bool immediate=c.Paint(c.Row);
            timings.Add((target,enterMs,nextMs,transition));
            messages.Add($"LINKED_TEXT_ENTER row={c.Id} field={c.Field} first_attempt=true target={target} enter_ms={enterMs:F1} next_ms={nextMs:F1} begin_ms={beginMs:F1} immediate={immediate}");
            if(!immediate || target=="unknown")failed=true;
            if(enterMs>BudgetMs || transition && nextMs>BudgetMs)latency=false;
            if(actual.Count==1)
            {
                Program.PumpUntil(()=>Field("_inputReadback") is not null || Idle() || Failed(),"actual first text SQL ACK and own read lease");
                lease=Field("_inputReadback");
                bool ownLease=lease is not null && ReferenceEquals(Get(lease,"Burst"),burst) &&
                    Get(lease,"Count") is 1 && Field("_refreshing") is true &&
                    Field("_saveAwaitingReadback") is true && Get(entries[0],"ConfirmedReceipt") is SqlWriteReceipt;
                bool sameDenied=ownLease && !Ready(c.Id,c.Field,true) && !Ready(c.Id,c.Field=="name"?"unit":"name",true);
                Console.WriteLine($"LINKED_TEXT_OWN_READBACK actual_lease={ownLease} same_row_denied={sameDenied}");
                if(!sameDenied){failed=true;break;}
                previousEnter=null; // deliberately waited for ACK, not an ordinary latency transition
            }
        }
        foreach(var message in messages)Console.WriteLine(message);
        foreach(var group in phases.GroupBy(x=>x.Name))
        {
            var values=group.Select(x=>x.Ms).Order().ToArray();
            Console.WriteLine($"BEGIN_PHASE LinkedText {group.Key} n={values.Length} p95_ms={P95(values):F1} max_ms={values[^1]:F1}");
        }
        foreach(var target in new[]{"target_visible","target_scroll"})
        {
            var group=timings.Where(t=>t.Transition && t.Target==target).ToArray();
            var next=group.Select(t=>t.Next).Order().ToArray();
            Console.WriteLine($"TARGET LinkedText {target} n={next.Length} next_p95_ms={P95(next):F1} next_max_ms={Max(next):F1} enter_max_ms={Max(group.Select(t=>t.Enter).ToArray()):F1}");
        }
        var settle=Stopwatch.StartNew();Program.PumpUntil(Idle,"linked text complete real readback");
        Console.WriteLine($"LINKED_TEXT_SETTLED submitted={actual.Count}/{Count} lease_consumed={leaseConsumed} ms={settle.Elapsed.TotalMilliseconds:F1} {State()}");
        if(Failed() || actual.Count!=Count || !leaseConsumed)failed=true;

        var accepted=burst is null?Array.Empty<object>():Accepted(burst);
        var history=History();
        bool historyExact=history.Length==priorHistory.Length+actual.Count &&
            history.Take(priorHistory.Length).Select(h=>h.Command.Intent.OperationId).SequenceEqual(priorHistory.Select(h=>h.Command.Intent.OperationId));
        bool receiptChain=accepted.Length==actual.Count;
        var nativeCatalog=new Dictionary<long,long?>();int confirmed=0;
        static object? Raw(SqlDataReader reader,int ordinal)=>reader.IsDBNull(ordinal)?null:reader.GetValue(ordinal);
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            for(int i=0;i<Math.Min(accepted.Length,actual.Count);i++)
            {
                var c=actual[i];var entry=accepted[i];var cmd=(SqlWritePreparedCommand)Get(entry,"Command")!;
                var receipt=Get(entry,"ConfirmedReceipt") as SqlWriteReceipt;
                var task=(Task<ContractCellSaveQueue.Receipt>)Get(entry,"Completion")!;
                bool exact=Equals(Get(entry,"Id"),c.Id) && Equals(Get(entry,"Field"),c.Field) &&
                    cmd.Adapter is SqlEstimateIdentityCommand identityCommand &&
                    identityCommand.MatchesOrdinaryTextQueueOriginal(identity,c.Id,c.Field) &&
                    receipt is not null && task.IsCompletedSuccessfully && task.Result.ScopedResult is { } result &&
                    SqlWriteReceipt.IsConfirmed(session,cmd.Intent,result) && ReferenceEquals(receipt,result.Receipt);
                receiptChain &= exact;
                int index=priorHistory.Length+i;
                bool ownHistory=index<history.Length && ReferenceEquals(history[index].Command,cmd) &&
                    SqlWriteReceipt.IsConfirmed(session,cmd.Intent,history[index].Result) &&
                    ReferenceEquals(receipt,history[index].Result.Receipt);
                historyExact &= ownHistory;
                bool committed=false;
                using(var journal=new SqlCommand("SELECT client_session_id,request_hash,receipt_version,outcome,receipt,generated_identity FROM dbo.gmc_write_operations WHERE operation_id=@id",conn,tx))
                {
                    journal.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=cmd.Intent.OperationId;
                    using var reader=journal.ExecuteReader();
                    if(reader.Read() && reader.GetGuid(0)==session &&
                        ((byte[])reader.GetValue(1)).SequenceEqual(Convert.FromHexString(cmd.Intent.RequestFingerprint)) &&
                        reader.GetInt32(2)==SqlWriteReceiptCodec.Version && reader.GetByte(3)==1 && !reader.IsDBNull(4) &&
                        !reader.IsDBNull(5) && receipt?.GeneratedIdentity is {} artifact &&
                        ((byte[])reader.GetValue(5)).SequenceEqual(artifact) && cmd.Adapter is SqlEstimateIdentityCommand command)
                    {
                        var persisted=SqlWriteReceiptCodec.Decode((byte[])reader.GetValue(4),cmd.Intent);
                        var proof=command.DecodeProof((byte[])reader.GetValue(5),new SqlWriteGeneratedIds.RequestIdentity(cmd.Intent));
                        committed=persisted.Changes.SequenceEqual(receipt.Changes) && proof.Count==1 &&
                            proof.TryGetValue(c.Id,out var delta) && c.Before.Catalog.MatchesNative(delta.Before) && !reader.Read();
                        if(committed)nativeCatalog.Add(c.Id,proof[c.Id].After);
                    }
                }
                Console.WriteLine($"LINKED_TEXT_RECEIPT row={c.Id} exact_ack={exact} own_history={ownHistory} exact_journal_catalog={committed}");
                if(exact&&ownHistory&&committed)confirmed++;else failed=true;
            }
            tx.Commit();
        }
        bool NativeRows(bool undo)
        {
            if(nativeCatalog.Count!=actual.Count)return false;
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            bool all=true;
            foreach(var c in actual)
            {
                bool reversed=undo && ReferenceEquals(c,actual[^1]);
                var n=reversed?c.Before.Name:c.Name;var u=reversed?c.Before.Unit:c.Unit;
                long? catalog=reversed?(long?)c.Before.Catalog.Value:nativeCatalog[c.Id];
                using var query=new SqlCommand("""
                    SELECT p.name,p.unit,p.catalog_item_id,p.system_id,sy.contract_id,p.parent_id,p.stage_src,p.out_of_kp,
                        CASE WHEN k.[key]=@key THEN 1 ELSE 0 END
                    FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                    LEFT JOIN dbo.catalog_items k ON k.id=p.catalog_item_id WHERE p.id=@id
                    """,conn,tx);
                query.Parameters.Add("@id",SqlDbType.BigInt).Value=c.Id;
                query.Parameters.Add("@key",SqlDbType.NVarChar,600).Value=Catalog.Key(n.Value as string,u.Value as string);
                using var reader=query.ExecuteReader();
                bool ok=reader.Read() && n.MatchesNative(Raw(reader,0)) && u.MatchesNative(Raw(reader,1)) &&
                    SqlWriteValue.From(catalog).MatchesNative(Raw(reader,2)) && SqlInteger.ReadInt64(reader,3)==c.Before.System &&
                    SqlInteger.ReadInt64(reader,4)==identity.Owner.ContractId && reader.IsDBNull(5) && reader.IsDBNull(6) &&
                    !reader.IsDBNull(7) && !Convert.ToBoolean(reader.GetValue(7),CultureInfo.InvariantCulture) &&
                    (reversed || catalog is >0 && reader.GetInt32(8)==1) && !reader.Read();
                all &= ok;
                if(!ok)Console.WriteLine($"LINKED_TEXT_NATIVE_MISMATCH row={c.Id} undo={undo}");
            }
            tx.Commit();return all;
        }
        bool Display(bool undo)
        {
            var visible=grid.Items.OfType<EditableEstimateRow>().Where(r=>!r.IsSystem&&!r.IsVirtual&&!r.IsSub).ToLookup(r=>(long)r.Id);
            var current=Field("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal;
            return current is not null && current.Owner==identity.Owner && current.Nonce==nonce &&
                actual.All(c=>visible[c.Id].Take(2).ToArray() is [var row] &&
                    c.Paint(row,undo && ReferenceEquals(c,actual[^1])) &&
                    current.Rows.TryGetValue(c.Id,out var raw) && raw.Name.Equals(undo&&ReferenceEquals(c,actual[^1])?c.Before.Name:c.Name) &&
                    raw.Unit.Equals(undo&&ReferenceEquals(c,actual[^1])?c.Before.Unit:c.Unit) &&
                    raw.Catalog.MatchesNative(undo&&ReferenceEquals(c,actual[^1])?(long?)c.Before.Catalog.Value:nativeCatalog.GetValueOrDefault(c.Id)));
        }
        bool nativeExact=NativeRows(false),displayExact=Display(false);
        if(!receiptChain || !historyExact || !nativeExact || !displayExact || confirmed!=Count)failed=true;
        bool historyRoundtrip=false;
        if(!failed)
        {
            historyRoundtrip=true;
            foreach(bool undo in new[]{true,false})
            {
                string stack=undo?"_scopedUndo":"_scopedRedo";
                int prior=History(stack).Length;
                if(page.FindName(undo?"UndoButton":"RedoButton") is not Button {IsEnabled:true} button || prior<1)
                {historyRoundtrip=false;break;}
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Program.PumpUntil(()=>Idle() && (History(stack).Length==prior-1 || Failed()),undo?"actual own text Undo":"actual own text Redo");
                bool verified=!Failed() && NativeRows(undo) && Display(undo);
                Console.WriteLine($"LINKED_TEXT_HISTORY {(undo?"UNDO":"REDO")} exact_native_catalog_display={verified} preserves_other_roots={verified}");
                if(!verified){historyRoundtrip=false;break;} // no uncertain history replay
            }
            if(!historyRoundtrip)failed=true;
        }
        var allNext=timings.Where(t=>t.Transition).Select(t=>t.Next).Order().ToArray();
        Console.WriteLine($"RESULT LinkedText confirmed={confirmed}/{Count} name={actual.Count(c=>c.Field=="name")} unit={actual.Count(c=>c.Field=="unit")} "+
            $"native_exact={nativeExact} display_exact={displayExact} history_exact={historyExact} undo_redo={historyRoundtrip} own_readback={leaseConsumed} "+
            $"functional_pass={!failed} latency_budget_pass={latency} p95_next_ms={P95(allNext):F1} max_next_ms={Max(allNext):F1} max_enter_ms={Max(timings.Select(t=>t.Enter).ToArray()):F1} budget_ms={BudgetMs}");
        return failed||!latency?1:0;
    }

    private static double P95(double[] sorted)=>sorted.Length==0?double.NaN:sorted[(int)Math.Ceiling(sorted.Length*.95)-1];
    private static double Max(double[] values)=>values.Length==0?double.NaN:values.Max();
}
