using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A real mounted Totals editor on the selected disposable Twin copy. No replacement writer,
// rendering callback, injected queue or replay of an uncertain submission.
internal static class RuntimeTwinTotalsInputChecks
{
    internal static bool RunRequested=>Environment.GetEnvironmentVariable("GMC_INPUT_TWIN_TOTALS_INPUT")=="1";
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    private const int Document=20066;
    private static void Need(bool ok,string reason){if(!ok)throw new InvalidOperationException("TWIN_TOTALS_INPUT: "+reason);}
    private static object? Get(object o,string name)=>o.GetType().GetField(name,Members)?.GetValue(o)??o.GetType().GetProperty(name,Members)?.GetValue(o);
    private sealed record Cell(string Key,string Column,SqlTotalsArticle Article,decimal Input);
    internal sealed record Native(SqlTotalsArticleOriginal Original,SqlWriteFeedCursor Cursor,string Collateral,long Journal);
    internal static Native Read(string cs,string nonce,IReadOnlySet<string> allowed,bool includeTransportNote=false)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        var original=SqlTotalsArticleOriginal.ReadDirectOwned(conn,tx,Document,"kp",includeTransportNote:includeTransportNote);
        using var cmd=new SqlCommand("""
            SELECT c.* FROM dbo.contracts c WHERE c.id=@doc AND c.kind=N'kp' AND c.company_id=2
                AND c.locked=0 AND c.stage_of IS NULL AND c.agreement_id IS NULL AND c.base_contract_id IS NULL
                AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id OR d.base_contract_id=c.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=c.id);
            SELECT sy.* FROM dbo.systems sy WHERE sy.contract_id=@doc ORDER BY sy.id;
            SELECT p.* FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@doc ORDER BY p.id;
            SELECT q.* FROM dbo.procurement q JOIN dbo.positions p ON p.id=q.position_id JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@doc ORDER BY q.id;
            SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;
            """,conn,tx);
        cmd.Parameters.AddWithValue("@doc",Document);
        using var r=cmd.ExecuteReader();
        var witness=SqlWriteFingerprint.ComputeEvidence(w=>
        {
            for(int set=0;set<4;set++)
            {
                int count=0;w.Write(r.FieldCount);
                while(r.Read())
                {
                    w.Write(true);count++;
                    for(int i=0;i<r.FieldCount;i++)
                    {
                        string name=r.GetName(i);w.Write(name);
                        if(set!=0||!allowed.Contains(name))SqlNativeValueWitness.WriteEvidence(w,r,i);
                    }
                }
                w.Write(false);
                Need((set!=0||count==1)&&(set!=2||count==1248)&&r.NextResult(),"exact unsigned standalone Twin or physical row count differs");
            }
        });
        Need(r.Read(),"journal count missing");long journal=r.GetInt64(0);r.Close();tx.Commit();
        return new(original,cursor,witness,journal);
    }
    internal static int Run(EstimateView page,string cs,string nonce,int document)
    {
        Need(RunRequested&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&document==Document&&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&
            new SqlConnectionStringBuilder(cs).InitialCatalog.StartsWith("GmcSmetaPilot_TxMeasure_",StringComparison.Ordinal)&&
            Guid.TryParse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID"),out _),
            "disposable exact Twin session required");
        if(!Guid.TryParse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID"),out var db)||db==Guid.Empty)
            throw new InvalidOperationException("TWIN_TOTALS_INPUT: exact nonempty database GUID required");
        object? S(string name)=>Get(page,name);
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Unsafe()=>S("_serverConflict") is true||S("_saveError") is not null||S("_scopedUnresolved") is not null;
        void Wait(Func<bool> done,string name)
        {
            Program.PumpUntil(()=>Unsafe()||done(),name);
            Need(!Unsafe(),"authoritative refusal/uncertain state: "+name);
        }
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo=true)=>
            ((IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)>)S(undo?"_scopedUndo":"_scopedRedo")!).ToArray();
        void Open(string control,string mode)
        {
            ((RadioButton)page.FindName(control)).IsChecked=true;
            Wait(()=>Idle()&&Equals(S("_visibleEstimateMode"),mode),"open "+mode);
        }
        void Totals()
        {
            Open("TotalsModeTab","totals");
            Wait(()=>S("_scopedTotalsGridOriginal") is SqlTotalsArticleOriginal&&S("_totalsShownData") is CostTotalsData,"native Totals basis");
        }
        var session=(Guid)S("_scopedSession")!;
        Need(Idle()&&!Unsafe()&&History().Length==0&&History(false).Length==0,"fresh owner and own history required");
        Totals();Window.GetWindow(page)!.Activate();
        var view=(EstimateTotalsPanel)((Border)page.FindName("TotalsPanel")).Child;
        var grid=view.TotalsGrid;
        var original=(SqlTotalsArticleOriginal)S("_scopedTotalsGridOriginal")!;
        var data=(CostTotalsData)S("_totalsShownData")!;
        var candidates=new (string Key,string Column,SqlTotalsArticle Article)[]
        {("pnr","sell",SqlTotalsArticle.PnrAmount),("trans","sell",SqlTotalsArticle.TransportAmount),
         ("smr","sell",SqlTotalsArticle.SmrAmount),("pnr","cost",SqlTotalsArticle.PnrCost),
         ("trans","cost",SqlTotalsArticle.TransportCost),("other","cost",SqlTotalsArticle.OtherCost)};
        var selected=new List<Cell>();
        foreach(var c in candidates)
        {
            var row=grid.Items.OfType<EstimateView.TotalsRow>().SingleOrDefault(r=>r.Key==c.Key&&r.Kind=="line");
            if(row is null||!row.CanEdit(c.Column)||!data.MatchesShownArticle(c.Key,c.Column,original.Value(c.Article)))continue;
            try{original.RequireEditable([c.Article]);}catch(SqlWriteDependencyException){continue;}
            if(selected.Any(x=>x.Key==c.Key))continue;
            var old=original.Value(c.Article).Value;
            if(old is not(null or double))continue;
            selected.Add(new(c.Key,c.Column,c.Article,old is double val?Money.FromDouble(val)+1.25m:13.25m));
            if(selected.Count==2)break;
        }
        if(selected.Count<2){Console.WriteLine("TWIN_TOTALS_INPUT BLOCKED: fewer than two independent editable exact-basis native articles");return 1;}
        var fields=selected.Select(c=>SqlTotalsArticlePolicy.Column(c.Article)).ToHashSet(StringComparer.Ordinal);
        var before=Read(cs,nonce,fields);
        Need(S("_scopedCursor") is SqlWriteFeedCursor owner&&owner.IsSameCompletedCheckpoint(before.Cursor)&&
            selected.All(c=>original.Value(c.Article).Equals(before.Original.Value(c.Article))),"native basis changed");
        // Fresh copy only; the original fixture identity cannot be consumed twice by this probe.
        var markerDir=Path.Combine(Path.GetTempPath(),"GmcSmeta-Twin-Totals-Consumed");
        Directory.CreateDirectory(markerDir);
        using(var marker=new FileStream(Path.Combine(markerDir,$"{db:N}-{before.Cursor.ProtocolEpoch:N}-{Document}.once"),FileMode.CreateNew)){}
        CostTotalsData expected=data;
        bool pendingSeen=false,switchImmediate=false,allImmediate=true;
        for(int i=0;i<selected.Count;i++)
        {
            var c=selected[i];var row=grid.Items.OfType<EstimateView.TotalsRow>().Single(r=>r.Key==c.Key&&r.Kind=="line");
            var editor=ScopedEnterHarness.Begin(grid,row,grid.Columns.Single(x=>x.SortMemberPath==c.Column));
            Need(editor is not null,"real editor refused "+c.Article);
            editor!.Text=c.Input.ToString(CultureInfo.CurrentCulture);
            expected=expected.PreviewLine(c.Key,c.Column,Money.FromDouble((double)c.Input));
            var watch=Stopwatch.StartNew();ScopedEnterHarness.Enter(grid);watch.Stop();
            var shown=grid.Items.OfType<EstimateView.TotalsRow>().Single(r=>r.Key==c.Key&&r.Kind=="line");
            bool immediate=(c.Column=="cost"?shown.CostDisplay:shown.SellDisplay)==Money.Format(c.Input)&&
                view.TotalsTileSellValue.Text==Money.Format(expected.ArticleSubtotals().Sell)&&
                view.TotalsTileCostValue.Text==Money.Format(expected.ArticleSubtotals().Cost);
            bool pending=page.HasUnsettledCacheWrites;
            Console.WriteLine($"TWIN_TOTALS_FIELD article={c.Article} enter_ms={watch.Elapsed.TotalMilliseconds:F2} immediate={immediate} pending={pending}");
            if(i==1&&pending)
            {
                pendingSeen=true;
                ((RadioButton)page.FindName("SummaryModeTab")).IsChecked=true;
                switchImmediate=Equals(S("_visibleEstimateMode"),"summary");
                Console.WriteLine($"TWIN_TOTALS_NAV pending_switch_immediate={switchImmediate}");
            }
            Wait(()=>Idle()&&History().Length==i+1,"confirmed actual "+c.Article);
            Totals();
            var native=Read(cs,nonce,fields);
            Need(native.Collateral==before.Collateral&&native.Journal==before.Journal+i+1&&
                selected.Take(i+1).All(x=>native.Original.Value(x.Article).Equals(SqlWriteValue.From((double)x.Input))),
                "actual persisted own fields/collateral/journal differs");
            var (command,result)=History()[^1];
            Need(command.Intent.Changes.Count==1&&command.Intent.Changes.All(ch=>ch.Target.Id==Document&&ch.Target.Field==SqlTotalsArticlePolicy.Column(c.Article)),"receipt not exact own field");
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
                RuntimeInlineGroupedStageChecks.VerifyJournal(conn,null,session,command.Intent,result);
            Need(expected.SameTotals((CostTotalsData)S("_totalsShownData")!),"terminal Totals differ from expected figures");
            allImmediate &= immediate;
        }
        for(int i=selected.Count-1;i>=0;i--)
        {
            var undo=(Button)page.FindName("UndoButton");
            Need(undo.IsEnabled,"actual own Undo unavailable");undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(()=>Idle()&&History().Length==i,"own Undo");
            Totals();
            var native=Read(cs,nonce,fields);
            Need(native.Collateral==before.Collateral&&native.Original.Value(selected[i].Article).Equals(before.Original.Value(selected[i].Article)),
                "Undo did not restore exact native own field");
        }
        var restored=Read(cs,nonce,fields);
        Need(restored.Journal==before.Journal+4&&restored.Collateral==before.Collateral&&
            selected.All(c=>restored.Original.Value(c.Article).Equals(before.Original.Value(c.Article)))&&data.SameTotals((CostTotalsData)S("_totalsShownData")!),
            "complete native own Undo and displayed Totals differ");
        Need(allImmediate,"visible dependent figures were delayed after Enter (native own Undo restored)");
        Console.WriteLine($"TWIN_TOTALS_INPUT PASS: two real routed independent fields, exact native deltas/own receipts/Undo, owner peers unchanged; pending_seen={pendingSeen}; pending_switch_immediate={switchImmediate}");
        return !pendingSeen||!switchImmediate?1:0;
    }
}
