using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// A mounted WPF ComboBox and the real admission/receipt/history path. Only SQL and its
// already decoded input publication are controlled. Not a SQL, timing or physical input test.
internal static class ScopedSmrModeFooterChecks
{
    private const BindingFlags Private=BindingFlags.Instance | BindingFlags.NonPublic;
    private static void Require(bool ok,string detail) { if(!ok) throw new InvalidOperationException(detail); }
    private static T Control<T>(ScopedEnterHarness h,string name) where T:FrameworkElement => (T)h.Page.FindName(name);
    private static object? Call(ScopedEnterHarness h,string name,params object?[] args) =>
        typeof(EstimateView).GetMethod(name,Private)!.Invoke(h.Page,args);
    private static List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)> History(ScopedEnterHarness h,bool undo) =>
        (List<(SqlWritePreparedCommand,SqlWriteExecutionResult)>)h.Get(undo?"_scopedUndo":"_scopedRedo")!;

    private static EstimateDocument Document(string mode)
    {
        EstimateRow[] rows=[new(RowKind.Position,1,1,501,false,"1","Component","ea",2,100,200,null,false,""){WorkPrice=10}];
        return new(41,"Mode test","KP","","","",0,false,false,"",1,1,rows,rows,
            new(41,"kp","",0,200,20,220,220,0,1)){SmrMode=mode,RoundRows=false,Statistics=new(200,20,0)};
    }

    private static SqlSmrModeOriginal Native(ScopedEnterHarness h,string mode)
    {
        SqlSectionIdentity legal=new(41,14,h.Cursor.ProtocolEpoch,"","kp",null,null,null,"",null,"12",null,false,true);
        var values=SqlTotalsArticlePolicy.Articles.Select(a=>SqlWriteValue.From(
            a==SqlTotalsArticle.SmrAmount ? 20d : (double?)null)).ToArray();
        var articles=(SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal).GetConstructors(Private).Single().Invoke(
            [41L,14L,h.Cursor.ProtocolEpoch,SqlWriteValue.From(""),values,SqlWriteValue.From(false),
                SqlWriteValue.From(mode),true,null,legal,false,false,false,false]);
        SqlServerSmrMode.ModeEvidence evidence=new(14,SqlWriteValue.From(mode),SqlWriteValue.From(20d),
            new(mode,"",false,false,false,false,false,20,20,0,0),20,"controlled-root");
        var original=(SqlSmrModeOriginal)typeof(SqlSmrModeOriginal).GetConstructors(Private).Single().Invoke([articles,evidence,null]);
        if(mode=="sum")
        {
            var direct=articles.DirectOrdinarySumFromMode(evidence) ?? throw new Exception("Controlled direct sum publication missing.");
            typeof(SqlSmrModeOriginal).GetProperty("OrdinaryDirectArticle",Private)!.SetValue(original,direct);
        }
        return original;
    }

    private static SqlSmrModeOriginal Mount(ScopedEnterHarness h,EstimateDocument doc)
    {
        var native=Native(h,doc.SmrMode);
        h.Set("_estimate",doc); h.Set("_scopedModeOriginal",native);
        h.Set("_scopedArticleOriginal",native.OrdinaryDirectArticle??native.Identity);
        h.Set("_scopedFeedKinds",new HashSet<string>{SqlSmrModeCommand.FixtureKind});
        Call(h,"SetSmrControls",doc);Call(h,"PublishEstimateMoney",doc,false,false,false,null);
        h.Window.UpdateLayout();
        Require(Control<FrameworkElement>(h,"TotalsFooterPanel").IsVisible &&
            Control<ComboBox>(h,"SmrModeCombo").IsEnabled,"Owned SAFE footer not ready.");
        return native;
    }

    private static void CheckMoney(ScopedEnterHarness h,EstimateDocument source,string visibleMode,bool pending,string total,string smr)
    {
        var combo=Control<ComboBox>(h,"SmrModeCombo");
        Require(ReferenceEquals(source,h.Get("_estimate")) && (string?)((ComboBoxItem?)combo.SelectedItem)?.Tag==visibleMode &&
            Control<TextBlock>(h,"TotalText").Text==total && Control<TextBox>(h,"SmrEdit").Text==smr &&
            Control<FrameworkElement>(h,"PnrCard").Visibility==(visibleMode=="pos" ? Visibility.Visible : Visibility.Collapsed) &&
            Control<TextBlock>(h,"TotalCaption").Text=="ИТОГО с НДС",
            "Mode, PNR, SMR and monetary frame must move together, without replacing the input document.");
        if(pending)
            Require(!combo.IsEnabled && Control<TextBox>(h,"SmrEdit").IsReadOnly,"Provisional mode granted editing rights.");
    }

    private static void Forward(string scenario)
    {
        var doc=Document("sum");using var h=new ScopedEnterHarness(doc);
        try
        {
            Mount(h,doc);
            var total=Control<TextBlock>(h,"TotalText").Text;var smr=Control<TextBox>(h,"SmrEdit").Text;
            var combo=Control<ComboBox>(h,"SmrModeCombo");
            combo.SelectedItem=combo.Items.OfType<ComboBoxItem>().Single(x=>Equals(x.Tag,"pos"));
            ScopedEnterHarness.Wait(()=>h.Submitted.Length==1,"real mode selection dispatched");
            CheckMoney(h,doc,"pos",true,total,smr);
            var command=h.Submitted.Single();
            if(scenario=="confirm")
            {
                h.AckNext();
                ScopedEnterHarness.Wait(()=>History(h,true).Count!=0,"own receipt in WPF history");
                var step=History(h,true).Single();
                Require(ReferenceEquals(step.Command,command) && SqlWriteReceipt.IsConfirmed(h.Session,command.Intent,step.Result),
                    "Held confirmation lost the exact command or own receipt.");
            }
            else
            {
                if(scenario=="displaced")
                {
                    var next=Document("sum") with {Title="Next visit"};
                    Mount(h,next);
                    Control<TextBlock>(h,"TotalCaption").Text="new owner";
                }
                h.RejectNext(unknown:scenario=="unknown");
                ScopedEnterHarness.Wait(()=>h.Get("_scopedWritePending") is false,"collect mode refusal/unknown");
                if(scenario=="displaced") Require(Control<TextBlock>(h,"TotalCaption").Text=="new owner","Old completion repainted the next owner.");
                else CheckMoney(h,doc,"sum",false,total,smr);
                Require(History(h,true).Count==0 && h.Submitted.Length==1,"Rejected/unknown gained an inverse or retried.");
            }
        }
        finally {h.FinishLinkedQuantityFixture();}
    }

    private static SqlWriteExecutionResult Confirm(SqlSmrModeCommand command) => new(SqlWriteExecutionState.ConfirmedApplied,
        new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(d=>new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired))));

    private static void OwnHistory(bool undo)
    {
        var doc=Document(undo?"pos":"sum");using var h=new ScopedEnterHarness(doc);
        try
        {
            var current=Mount(h,doc);
            var source=SqlSmrModeCommand.CreateOwnedSchema32(h.Nonce,Native(h,"sum"),Guid.NewGuid(),h.Session,"pos");
            if(!undo) source=source.CreateInverse(h.Session,Confirm(source),Guid.NewGuid());
            var result=Confirm(source);var delta=result.Receipt!.Changes.Single();
            var articles=current.OrdinaryDirectArticle??current.Identity;
            Require(source.MatchesPublishedMode(current,articles,delta) &&
                !source.MatchesPublishedMode(current,articles,delta with {After=delta.Before}) &&
                !source.MatchesPublishedMode(current,Native(h,doc.SmrMode).Identity,delta),
                "Only the exact receipt postimage and same read's article can authorize a visible inverse.");
            History(h,undo).Add((SqlWriteExecutor.Prepare(source.Intent,source),result));
            var total=Control<TextBlock>(h,"TotalText").Text;var smr=Control<TextBox>(h,"SmrEdit").Text;
            var task=(Task)Call(h,"ScopedUndoRedoAsync",undo)!;
            ScopedEnterHarness.Wait(()=>task.IsCompleted || h.Submitted.Length==1,"real own mode inverse admitted");
            Require(h.Submitted.Length==1,"Exact visible postimage failed idle/reserved admission.");
            var inverse=h.Submitted.Single().Intent;
            Require(inverse.OperationId!=source.Intent.OperationId && inverse.Changes is [var change] &&
                change.Target==delta.Target && change.Expected.Equals(delta.After) && change.Desired.Equals(delta.Before),
                "Incorrect native inverse.");
            CheckMoney(h,doc,undo?"sum":"pos",true,total,smr);
            h.RejectNext();
            ScopedEnterHarness.Wait(()=>task.IsCompleted,"mode inverse rejection collected");
            task.GetAwaiter().GetResult();
            CheckMoney(h,doc,doc.SmrMode,false,total,smr);
        }
        finally {h.FinishLinkedQuantityFixture();}
    }

    private static void StableInput()
    {
        var doc=Document("sum") with { Statistics=new(200,0,0) };
        using var h=new ScopedEnterHarness(doc);
        try
        {
            Mount(h,doc);
            var footer=Control<FrameworkElement>(h,"TotalsFooterPanel");
            var height=footer.ActualHeight;
            Call(h,"PublishCellMoneyTotals",doc,true,true);
            h.Window.UpdateLayout();
            Require(height>0 && height==footer.ActualHeight &&
                Control<TextBlock>(h,"SmrHintText").Visibility==Visibility.Collapsed,
                "Zero SMR must not add a preview line.");
            h.Set("_pendingWrites",1);
            var export=Control<Button>(h,"ExportButton");
            export.ApplyTemplate();
            export.IsEnabled=false;
            var chrome=(Border)export.Template.FindName("PrimaryChrome",export);
            Require(!export.IsEnabled && chrome.Background==export.Background,
                "Blocked export must retain its primary background without a command requery.");

            var phase=Control<Button>(h,"PhaseButton");
            phase.ApplyTemplate();
            phase.IsEnabled=false;
            var border=(Border)phase.Template.FindName("ButtonBorder",phase);
            Call(h,"KeepInputColor",phase,false);
            Require(!phase.IsEnabled && border.Background==phase.Background,
                "Phase must retain its normal brush while input is pending.");
            Call(h,"KeepInputColor",phase,true);
            Require(border.Background!=phase.Background,"Phase must restore ordinary disabled styling.");
        }
        finally {h.Set("_pendingWrites",0);h.FinishLinkedQuantityFixture();}
    }

    internal static void Run()
    {
        StableInput();
        foreach(var scenario in new[]{"reject","unknown","displaced","confirm"}) Forward(scenario);
        OwnHistory(true);OwnHistory(false);
        Console.WriteLine("PASS SAFE mode: mounted ComboBox, held native FIFO, owner displacement, confirmed/rejected/unknown, own Undo and Redo.");
    }
}
