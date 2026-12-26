using System.Data;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Actual Actions -> whole estimate discount, standalone final total only.
// No row price, work rate, supplier or procurement operation.
internal static class RuntimeStandaloneDiscountMenuChecks
{
    internal const string Flag="GMC_INPUT_STANDALONE_DISCOUNT_ONLY";
    internal static bool RunRequested=>Environment.GetEnvironmentVariable(Flag)=="1";
    private const string Database="GmcSmetaPilot_Test_Dot_StandaloneDiscount_20261227A",
        Deployment="5cb60097cc3540169295901c964e9379";
    private static readonly Guid DatabaseGuid=Guid.Parse("f2f1b842-5d87-4d73-8dcb-649963ce5499"),
        Epoch=Guid.Parse("4bb05c63-47d4-4217-b0c5-5eb7a4d3a078");
    private const int Document=39,ObjectId=13,Positions=16;
    private const decimal OriginalRate=0m,NewRate=5.25m;
    private static string AttemptPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "GMC_S01_Dot_20261225","standaloneDiscountA-attempt.json");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("STANDALONE_DISCOUNT: "+why);}
    internal static void RequireTarget(string catalog,Guid guid,string deployment,Guid epoch,int document)
    {
        Need(RunRequested&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&
            catalog==Database&&guid==DatabaseGuid&&deployment==Deployment&&epoch==Epoch&&document==Document&&!File.Exists(AttemptPath),
            "exact fresh reviewed standalone discount fixture required; never replay");
    }
    private static object? F(object o,string name)=>o.GetType().GetField(name,Members)?.GetValue(o)??o.GetType().GetProperty(name,Members)?.GetValue(o);
    private static void Click(Button button)
    {
        Need(button.IsVisible&&button.IsEnabled,"actual button inaccessible "+button.Name);
        ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();
    }
    private sealed record Native(RuntimeKpPhaseMenuChecks.Native Header,EstimateDocument Estimate,
        SqlContractDiscountCommand.Original Basis,IReadOnlySet<string> Kinds);
    private static Native Read(string cs,string nonce)
    {
        var header=RuntimeKpPhaseMenuChecks.ReadStandaloneNative(cs,nonce,Database,DatabaseGuid,Epoch,
            includeNumberAdmission:true,document:Document,objectId:ObjectId,positions:Positions);
        Need(header.IncomingBase==0&&header.Basis.Controls!.StageNo.Value is null&&header.Basis.Controls.StageSum.Value is null,
            "standalone native relation/stage boundary differs");
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        var kinds=SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,default);
        Need(cursor.IsSameCompletedCheckpoint(header.Cursor)&&kinds.Contains(SqlContractDiscountCommand.FixtureKind),
            "no exact admitted default total discount kind or native checkpoint differs");
        var d=EstimateReader.LoadSqlAsync(conn,Document,default,tx,includeDiscount:true).GetAwaiter().GetResult();
        var basis=SqlContractDiscountCommand.CaptureInSnapshot(conn,tx,Document,default,d.Totals);
        Need(basis is {Standalone:not null,AgreementId:0,BaseId:null,Acts.Length:0}&&basis.Epoch==Epoch&&
            basis.ContractId==Document&&basis.ObjectId==ObjectId&&basis.Standalone.Owner.CompanyId==2&&
            basis.Standalone.Totals==d.Totals&&header.Basis.Controls.Discount.MatchesNative(basis.Rate)&&
            d.ContractId==Document&&d.Positions==Positions&&!d.VatTop&&d.SupportsFinalDiscount&&!d.Locked&&!d.MoneyFromStages&&d.Totals.Net>0m,
            "native original is not exact supported standalone final discount");
        tx.Commit();return new(header,d,basis,kinds);
    }

    internal static int Run(EstimateView page,string cs,string nonce,int document)
    {
        RequireTarget(new SqlConnectionStringBuilder(cs).InitialCatalog,Guid.Parse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID")!),
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")!,Guid.Parse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH")!),document);
        var baseline=Read(cs,nonce);
        Need(baseline.Header.Journal==0&&baseline.Header.Basis.Controls!.Discount.MatchesNative((double)OriginalRate)&&
            baseline.Basis.Rate==(double)OriginalRate&&baseline.Estimate.Totals.DiscountPercent==OriginalRate&&OriginalRate!=NewRate,
            "exact original native non-NULL rate or journal differs");
        using(var marker=new FileStream(AttemptPath,FileMode.CreateNew,FileAccess.Write))
            JsonSerializer.Serialize(marker,new{Database,DatabaseGuid,Deployment,Epoch,Document,OriginalRate,NewRate,StartedUtc=DateTime.UtcNow});
        var main=Window.GetWindow(page) as MainWindow??throw new InvalidOperationException("actual main missing");
        object? M(string name)=>F(page,name);
        var session=(Guid)M("_scopedSession")!;
        var button=(Button)page.FindName("MoreActionsButton");
        bool Current()=>main.IsCurrentEstimatePage(Document,ObjectId,page)&&Equals(M("_scopedSession"),session)&&
            Equals(M("_scopedReadNonce"),nonce)&&Equals(M("_visibleEstimateMode"),"estimate");
        bool Failed()=>M("_serverConflict") is true||M("_saveError") is not null||M("_scopedUnresolved") is not null||page.HasCellRecovery;
        bool Guard()=>M("_estimate") is EstimateDocument d&&typeof(EstimateView).GetMethod("ScopedDiscountReady",Members)!.Invoke(page,[d]) is true;
        bool Ready()=>Current()&&!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!Failed()&&
            page.CanTransferDocument&&M("_materialsPrewarmScheduled") is false&&Guard();
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo=true)=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)M(undo?"_scopedUndo":"_scopedRedo")!).ToArray();
        void Wait(string phase,Func<bool> until)
        {
            try{Program.PumpUntil(()=>Failed()||until(),phase);}
            finally{if(Failed()||!until())Console.WriteLine($"STANDALONE_DISCOUNT_WAIT phase={phase} current={Current()} guard={Guard()} "+
                $"transfer={page.CanTransferDocument} prewarm={M("_materialsPrewarmScheduled")} busy={page.CacheReadOrWriteInProgress} "+
                $"unsettled={page.HasUnsettledCacheWrites} recovery={page.HasCellRecovery} "+
                $"status=<{((TextBlock)main.FindName("StatusText")).Text}>");}
            Need(!Failed()&&until(),phase+" failed; no replay");
        }
        ContractTotals Expected(decimal rate)
        {
            var t=baseline.Estimate.Totals;var payable=DiscountPolicy.Payable(t.Net,rate);
            return t with {Total=payable,Vat=Money.VatIncluded(payable,t.VatRate),
                DiscountAmount=DiscountPolicy.Amount(t.Net,rate),DiscountPercent=rate};
        }
        Native Frame(decimal rate,long journal)
        {
            var a=Read(cs,nonce);var wanted=Expected(rate);
            Need(a.Header.Journal==journal&&a.Header.Basis.Identity.SameNative(baseline.Header.Basis.Identity)&&
                a.Header.Basis.Controls==(baseline.Header.Basis.Controls! with {Discount=SqlWriteValue.From((double)rate)})&&
                a.Header.Basis.Row==baseline.Header.Basis.Row&&a.Header.Metadata==baseline.Header.Metadata&&
                a.Header.IncomingBase==0&&a.Kinds.SetEquals(baseline.Kinds)&&SqlLinkedFinancialGraph.Same(baseline.Header.Graph,a.Header.Graph)&&
                a.Basis.Rate==(double)rate&&a.Estimate.Totals==wanted&&a.Basis.Standalone!.Totals==wanted,
                "native rate, collateral, totals or row graph mismatch");
            SqlContractDiscountCommand.RequireStandalonePersisted(baseline.Basis,rate,a.Basis);
            Need(Current()&&M("_estimate") is EstimateDocument shown&&shown.ContractId==Document&&shown.Totals==wanted&&
                M("_scopedDiscountOriginal") is SqlContractDiscountCommand.Original original&&original.Rate==(double)rate&&
                original.Standalone!.Totals==wanted&&M("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(a.Header.Cursor),
                "visible exact discount basis/owner/totals/checkpoint differs");
            var labels=EstimateView.FormatEstimateMoneyLabels(a.Estimate,provisional:false);
            var discount=(TextBlock)page.FindName("DiscountTotalText");
            Need(((TextBlock)page.FindName("TotalText")).Text==labels.Total&&((TextBlock)page.FindName("MaterialsText")).Text==labels.Materials&&
                ((TextBlock)page.FindName("VatText")).Text==labels.Vat&&discount.Text==labels.Discount&&
                discount.Visibility==(labels.HasDiscount?Visibility.Visible:Visibility.Collapsed),"actual footer/discount presentation differs");
            Console.WriteLine($"STANDALONE_DISCOUNT_FRAME rate={rate} gross={wanted.Net} payable={wanted.Total} "+
                $"discount={wanted.DiscountAmount} vat={wanted.Vat} graph_cells={a.Header.Graph.Cells.Count} journal={journal}");
            return a;
        }
        Wait("current standalone total discount naturally ready",Ready);Frame(OriginalRate,0);
        Need(History().Length==0&&History(false).Length==0,"history not fresh");

        void Modal(bool changed,bool apply)
        {
            var shown=M("_estimate");var doc=M("_doc");var floor=M("_scopedCursor");var visit=M("_scopedEstimateVisit");
            var menu=CostTabToolbarChecks.OpenMenu(button,()=>Click(button));
            var item=menu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"Скидка на всю смету…"));
            Need(menu.IsOpen&&ReferenceEquals(menu.PlacementTarget,button)&&item.IsEnabled&&Current(),"actual discount command unavailable");
            bool opened=false;Exception? error=null;
            CostTabToolbarChecks.OpenModal<EstimateDiscountDialog>(()=>
                ((IInvokeProvider)new MenuItemAutomationPeer(item).GetPattern(PatternInterface.Invoke)!).Invoke(),dialog=>
            {
                try
                {
                    var mode=CostTabToolbarChecks.Walk<ComboBox>(dialog).Single();
                    var percent=(TextBox)F(dialog,"_percent")!;
                    var target=(TextBox)F(dialog,"_target")!;
                    var go=(Button)F(dialog,"_apply")!;
                    Need(dialog.Owner==main&&Current()&&ReferenceEquals(shown,M("_estimate"))&&ReferenceEquals(doc,M("_doc"))&&
                        ReferenceEquals(floor,M("_scopedCursor"))&&Equals(visit,M("_scopedEstimateVisit"))&&
                        F(dialog,"_onTotal") is true&&mode.SelectedIndex==0&&dialog.Result is {OnTotal:true,Changed:false} original&&
                        original.Percent==OriginalRate&&original.Total==baseline.Estimate.Totals.Total&&
                        EstimateDiscountInput.Parse(percent.Text)==OriginalRate&&!go.IsEnabled&&percent.IsVisible&&percent.IsEnabled&&target.IsVisible,
                        "actual default total-only state or unchanged Apply differs");
                    if(changed)
                    {
                        percent.Text=Money.EditorText(NewRate);
                        Need(dialog.Result is {OnTotal:true,Changed:true,Smr:false,WholeRubles:false} proposal&&
                            proposal.Percent==NewRate&&proposal.Total==Expected(NewRate).Total&&proposal.Adjustment==Expected(NewRate).DiscountAmount&&
                            EstimateDiscountInput.Parse(target.Text)==proposal.Total&&go.IsEnabled,
                            "edited actual total-only discount preview differs");
                    }
                    opened=true;
                    Click(apply?go:CostTabToolbarChecks.Walk<Button>(dialog).Single(b=>b.IsCancel));
                }
                catch(Exception ex){error=ex;if(dialog.Owner==main&&dialog.IsVisible)dialog.Close();}
            });
            Need(opened&&error is null,"actual discount modal failed: "+error?.Message);
        }
        Modal(changed:false,apply:false);
        Wait("unchanged dialog closed",Ready);Frame(OriginalRate,0);
        Modal(changed:true,apply:false);
        Wait("changed discount draft cancelled",Ready);Frame(OriginalRate,0);
        Need(History().Length==0&&History(false).Length==0,"Cancel/no-op created own history");
        Console.WriteLine("STANDALONE_DISCOUNT_CANCEL unchanged_apply_disabled=true changed_draft_cancel=true journal_delta=0");

        var operations=new HashSet<Guid>();
        void Verify((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,decimal before,decimal after,Native native)
        {
            var cmd=step.Command;
            Need(cmd.Adapter is SqlContractDiscountCommand {IsStandaloneKp:true}&&operations.Add(cmd.Intent.OperationId)&&
                cmd.Intent.Changes is [var change]&&change.Target==new SqlWriteTarget(SqlWriteEntity.Contract,Document,"discount_percent")&&
                change.Expected.MatchesNative((double)before)&&change.Desired.MatchesNative((double)after),"wrong exact discount intent");
            var receipt=SqlWriteReceipt.RequireConfirmed(session,cmd.Intent,step.Result);
            Need(((SqlContractDiscountCommand)cmd.Adapter).MatchesReadback(native.Basis,receipt),"native confirmed final rate receipt/readback differs");
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            RuntimeInlineGroupedStageChecks.VerifyJournal(conn,tx,session,cmd.Intent,step.Result);
            tx.Commit();
            Console.WriteLine($"STANDALONE_DISCOUNT_RECEIPT op={cmd.Intent.OperationId:D} before={before} after={after} native=true");
        }
        Modal(changed:true,apply:true);
        Wait("actual discount authoritative receipt",()=>Ready()&&History().Length==1&&History(false).Length==0&&
            M("_estimate") is EstimateDocument d&&d.Totals.DiscountPercent==NewRate);
        Verify(History()[^1],OriginalRate,NewRate,Frame(NewRate,1));
        var undo=(Button)page.FindName("UndoButton");
        Wait("actual own discount Undo available",()=>Ready()&&undo.IsVisible&&undo.IsEnabled);
        Click(undo);
        Wait("discount own Undo authoritative",()=>Ready()&&History().Length==0&&History(false).Length==1&&
            M("_estimate") is EstimateDocument d&&d.Totals.DiscountPercent==OriginalRate);
        Verify(History(false)[^1],NewRate,OriginalRate,Frame(OriginalRate,2));
        Need(operations.Count==2,"wrong history receipt count");
        Console.WriteLine("STANDALONE_DISCOUNT PASS: actual Actions total-only discount, unchanged Apply disabled and changed Cancel journal0; actual Apply + own Undo exact two native rate receipts, all row/SMR/formula graphs and original gross/payable restored.");
        return 0;
    }
}
