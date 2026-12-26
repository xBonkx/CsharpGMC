using System.Data;
using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimeLinkedHeldInputChecks
{
    private const string RestWpfDatabase="GmcSmetaPilot_Test_Dot_LinkedRestWpfProofNight_20261227",RestWpfDeployment="415eacf7611e48feb504a40ef5815257";
    private static readonly Guid RestWpfGuid=Guid.Parse("a357b0c7-72c2-45a9-bac6-63315d0ada88"), RestWpfEpoch=Guid.Parse("49003a30-71c6-427f-a302-f3f1d9fe84f3");
    private static readonly (long Root,long Copy,double Quantity,double Price)[] RestWpfPairs=[(4496,7852,1d,1325d),(4489,7849,2d,533d)];

    internal static int RunQuantities(EstimateView page,string connection,string nonce,int document,bool restCopy=false)
    {
        var expectedEpoch=restCopy?RestWpfEpoch:Epoch;
        Need(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES" &&
            Environment.GetEnvironmentVariable(restCopy?"GMC_INPUT_LINKED_REST_COPY_HELD_ONLY":"GMC_INPUT_LINKED_QTY_HELD_ONLY")=="1" && document==Document &&
            new SqlConnectionStringBuilder(connection).InitialCatalog==(restCopy?RestWpfDatabase:Database) &&
            Guid.TryParse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID"),out var guid) && guid==(restCopy?RestWpfGuid:DatabaseGuid) &&
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")== (restCopy?RestWpfDeployment:Deployment) &&
            Environment.GetEnvironmentVariable("GMC_COST_EPOCH")==expectedEpoch.ToString("D") &&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"only the pinned, separately restored test database");
        object? S(string name)=>Get(page,name);
        bool Idle()=>!page.CacheReadOrWriteInProgress && !page.HasUnsettledCacheWrites && !page.NestedCacheAsyncInProgress;
        bool Failed()=>S("_serverConflict") is true || S("_saveError") is not null || S("_scopedUnresolved") is not null;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History()=>
            ((IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)>)S("_scopedUndo")!).ToArray();
        void Until(Func<bool> done,string name){Program.PumpUntil(()=>done()||Failed(),name);Need(!Failed(),name+" conflict/unknown; do not retry");}
        ((RadioButton)page.FindName("EstimateModeTab")).IsChecked=true;Until(Idle,"real linked KP ready");
        var before=Read(connection,nonce,expectedEpoch,restCopy?17:Stage);var basis=S("_scopedEstimateFinancial");
        var graph=Get(basis,"Original") as SqlFinancialGraphOriginal;var series=Get(basis,"LinkedQuantities") as SqlEstimateIdentityCommand.LinkedQuantitySeries;
        var tree=S("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal;var shown=S("_estimate") as EstimateDocument;
        var cursor=S("_scopedCursor") as SqlWriteFeedCursor;var session=(Guid)S("_scopedSession")!;
        Need(series is not null && graph is not null && tree is not null && shown is {MoneyFromStages:true} &&
            cursor is not null && cursor.IsSameCompletedCheckpoint(before.Cursor) && ReferenceEquals(Get(basis,"Cursor"),cursor) &&
            SqlLinkedFinancialGraph.Same(graph.Graph,before.Graph) && History().Length==0 && (!restCopy||before.Journal==0&&series.HasRestCopies),"no verified independent roots on exact native snapshot");
        var grid=(DataGrid)page.FindName("EstimateGrid");var col=grid.Columns.Single(c=>c.SortMemberPath=="qty"&&!c.IsReadOnly&&c.Visibility==Visibility.Visible);
        var ready=grid.Items.OfType<EditableEstimateRow>().Where(r=>!r.IsSystem&&!r.IsVirtual&&!r.IsSub&&!r.IsGroup && r.Source.Price>0 &&
            series!.CanReserve(tree!,graph!,shown!,cursor!,r.Source)).ToArray();
        var candidates=restCopy?RestWpfPairs.Select(p=>ready.SingleOrDefault(r=>r.Id==p.Root)).OfType<EditableEstimateRow>().ToArray():ready.Take(2).ToArray();
        Need(candidates.Length==2&&candidates.All(r=>r.Id is not (4485 or 4486)),"requires two exact approved independent roots; no fixture seeding");
        if(restCopy)
        {
            bool Raw(long id,string field,object value)=>before.Graph.Cells.TryGetValue(P(id,field),out var raw)&&raw.MatchesNative(value);
            Need(RestWpfPairs.All(p=>Raw(p.Root,"qty",p.Quantity)&&Raw(p.Copy,"qty",p.Quantity)&&Raw(p.Root,"price",p.Price)&&
                Raw(p.Copy,"price",p.Price)&&Raw(p.Copy,"stage_src",p.Root)),"fresh copied roots differ from reviewed native image");
            Console.WriteLine($"LINKED_COPY_OPEN native_candidates={ready.Length} graph_cells={before.Graph.Cells.Count} roots={string.Join(",",candidates.Select(r=>r.Id))} journal={before.Journal}");
        }
        var expected=new List<SqlWriteChange>();
        foreach(var r in candidates)
        {
            string input=(r.Source.Qty+1m).ToString("0.################",CultureInfo.InvariantCulture);
            Need(series!.TryLiteral(tree!,graph!,shown!,cursor!,r.Source,input,out var delta),"candidate literal refused");
            expected.Add(delta!);
        }
        Exception? gestures=null;bool groupsAndFooter=false,held=false,addresses=false;
        var seen=new HashSet<Guid>();
        if(restCopy)
        {
            var directory=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"GMC_S01_Dot_20261225","smr062-night","linked-rest-wpf-proof-stage");
            var marker=Path.Combine(directory,$"{RestWpfGuid:N}-{RestWpfEpoch:N}-{Document}-copy-wpf.consumed");
            using var stream=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.Read);
            stream.Write(System.Text.Encoding.UTF8.GetBytes($"{DateTime.UtcNow:O} session={session:D} roots=4496,4489 copies=7852,7849"));stream.Flush(true);
        }
        EstimateDocument? heldProjection=null;
        int[] affectedSections=[];
        var frame=Stopwatch.StartNew();double previousEnter=0;
        try
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Serializable);
            try
            {
                using var hold=new SqlCommand("SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK) JOIN dbo.systems s ON s.id=p.system_id WHERE p.id=@id AND s.contract_id=@doc",conn,tx);
                hold.Parameters.AddWithValue("@id",candidates[0].Id);hold.Parameters.AddWithValue("@doc",Document);hold.CommandTimeout=5;
                Need(Convert.ToInt32(hold.ExecuteScalar(),CultureInfo.InvariantCulture)==candidates[0].Id,"missing held root");
                for(int i=0;i<2;i++)
                {
                    var r=candidates[i];var qty=Money.FromDouble((double)expected[i].Desired.Value!);
                    var text=qty.ToString("0.################",CultureInfo.InvariantCulture);
                    var gesture=Stopwatch.StartNew();
                    var cell=ScopedEnterHarness.VisibleCell(grid,r,col);
                    if(cell is null){grid.ScrollIntoView(r,col);grid.UpdateLayout();cell=ScopedEnterHarness.VisibleCell(grid,r,col);}
                    Need(cell is not null,"physical cell missing");
                    double realized=gesture.Elapsed.TotalMilliseconds;
                    GridEditingChecks.Click(cell!,1);
                    if(restCopy)Need(!cell!.IsEditing&&ReferenceEquals(grid.CurrentCell.Item,r),"single click must only select copied root");
                    var input=GridEditingChecks.TypeAtCell(cell!,text[..1]);
                    var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
                    Need(input.Handled&&editor is {IsReadOnly:false,IsKeyboardFocusWithin:true} && editor.Text==text[..1],"no actual first-key editor");
                    double typed=gesture.Elapsed.TotalMilliseconds-realized;
                    double nextEditor=i==0?0:frame.Elapsed.TotalMilliseconds-previousEnter;
                    if(text.Length>1)TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor!,text[1..]));
                    var entered=Stopwatch.StartNew();ScopedEnterHarness.Enter(grid);double enterMs=entered.Elapsed.TotalMilliseconds;
                    previousEnter=frame.Elapsed.TotalMilliseconds;
                    Need(r.PreviewQtyText==EstimateVisualPolicy.Quantity(qty) && r.DisplayAmount==Money.Amount(qty,r.Source.Price),"immediate quantity or root amount missing");
                    if(i==0){Until(()=>S("_scopedQueue") is ContractCellSaveQueue {PendingCount:>0},"first real pending ACK");held=History().Length==0;}
                    if(restCopy)
                    {
                        Need(History().Length==0,"unexpected ACK while first copied root locked");
                        Console.WriteLine($"LINKED_COPY_GESTURE root={r.Id} realize_ms={realized:F2} first_key_ms={typed:F2} enter_ms={enterMs:F2} next_editor_ms={nextEditor:F2} immediate_root=true history=0 frame_ms={frame.Elapsed.TotalMilliseconds:F2}");
                    }
                }
                Until(()=>Get(S("_rootSaleMoney"),"Applied") is 2 && S("_rootSalePublished") is 2,"both canonical parent projections before ACK");
                var predicted=Get(S("_rootSaleMoney"),"Document") as EstimateDocument;
                if(restCopy)Need(History().Length==0,"visible projections must precede all ACKs");
                Need(predicted is not null,"missing exact held projection");
                heldProjection=predicted;
                string Actual(string control)=>((TextBlock)page.FindName(control)).Text;
                var labels=EstimateView.FormatEstimateMoneyLabels(predicted!,provisional:true);
                bool footer=Actual("TotalText")==N2(predicted!.Totals.Total)&&Actual("MaterialsText")==labels.Materials&&Actual("VatText")==labels.Vat;
                affectedSections=candidates.SelectMany(r=>
                {
                    var direct=predicted.Rows.Single(h=>h.IsSystem&&h.SystemId==r.Source.SystemId);
                    return direct.ParentSystemId is int parent?new[]{direct.SystemId,parent}:new[]{direct.SystemId};
                }).Distinct().ToArray();
                // The grid uses the shared ASCII-space formatter, whereas the
                // footer deliberately uses ru-RU (NBSP). Both are independently
                // exact; comparing the grid with footer's N2 is a false failure.
                bool groups=true;
                foreach(var id in affectedSections)
                {
                    var section=grid.Items.OfType<EditableEstimateRow>().Single(h=>h.IsSystem&&h.Source.SystemId==id);
                    var expectedAmount=predicted.Rows.Single(h=>h.IsSystem&&h.SystemId==id).Amount;
                    var expectedText=EstimateVisualPolicy.AmountText(expectedAmount);
                    bool raw=section.OwnsSectionAmountPreview(expectedAmount),text=section.DisplayAmountText==expectedText;
                    groups&=raw&&text;
                    if(restCopy)Console.WriteLine($"LINKED_COPY_GROUP id={id} raw={raw} text={text} actual=[{section.DisplayAmountText}] expected=[{expectedText}] amount={expectedAmount.ToString(CultureInfo.InvariantCulture)}");
                }
                groupsAndFooter=footer&&groups;
                if(restCopy)Console.WriteLine($"LINKED_COPY_VISIBLE both_projections=true groups={groups} footer={footer} total_actual=[{Actual("TotalText")}] total_expected=[{labels.Total}] materials_actual=[{Actual("MaterialsText")}] materials_expected=[{labels.Materials}] vat_actual=[{Actual("VatText")}] vat_expected=[{labels.Vat}] groups_footer={groupsAndFooter} before_ack=true frame_ms={frame.Elapsed.TotalMilliseconds:F2}");
            }
            finally{tx.Rollback();}
        }
        catch(Exception ex){gestures=ex;}
        Until(Idle,"confirmed real journal and terminal snapshot");
        var history=History();var terminal=Read(connection,nonce,expectedEpoch,restCopy?17:Stage);var image=before.Graph;
        for(int i=0;i<history.Length;i++)
        {
            var (cmd,res)=history[i];
            Need(i<2 && cmd.Adapter is SqlEstimateIdentityCommand writer && (!restCopy||writer.IsLinkedRestCopyQuantity) && res.Receipt is {} own && seen.Add(own.OperationId) &&
                series!.OwnReceipt(writer,own,session,tree!) is {} delta && delta.Target==expected[i].Target &&
                delta.Before.Equals(expected[i].Expected) && delta.After.Equals(expected[i].Desired),"unrecognised receipt; do not guess an inverse");
            image=image.ProjectCell(expected[i]);
        }
        Need(SqlLinkedFinancialGraph.Same(terminal.Graph,image) && terminal.StageDto.Totals==before.StageDto.Totals &&
            terminal.Journal-before.Journal==history.Length,"actual change extends beyond exact receipts; do not guess an inverse");
        addresses=Get(S("_scopedEstimateFinancial"),"LinkedQuantities") is SqlEstimateIdentityCommand.LinkedQuantitySeries {FromOwnReadback:true} &&
            S("_estimate") is EstimateDocument published && published.Totals==terminal.Parent.Totals;
        bool heldMatchesNative=heldProjection is not null&&heldProjection.Totals==terminal.Parent.Totals&&affectedSections.All(id=>
            heldProjection.Rows.Single(h=>h.IsSystem&&h.SystemId==id).Amount==terminal.Parent.Rows.Single(h=>h.IsSystem&&h.SystemId==id).Amount);
        if(restCopy)Console.WriteLine($"LINKED_COPY_TERMINAL receipts={history.Length} targeted={addresses} held_matches_native={heldMatchesNative} raw_graph={terminal.Graph.Cells.Count}");
        for(int i=history.Length-1;i>=0;i--)
        {
            var undo=(Button)page.FindName("UndoButton");Need(undo.IsEnabled,"real own Undo unavailable");
            undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));int remaining=i;
            Until(()=>Idle()&&History().Length==remaining,"known own inverse");
        }
        var restored=Read(connection,nonce,expectedEpoch,restCopy?17:Stage);
        Need(SqlLinkedFinancialGraph.Same(restored.Graph,before.Graph)&&restored.Parent.Totals==before.Parent.Totals &&
            restored.StageDto.Totals==before.StageDto.Totals && restored.Journal-before.Journal==history.Length*2,"real Undo restore not proven");
        if(gestures is not null)throw new InvalidOperationException("Held WPF quantity input failed; known receipts restored",gestures);
        Need(history.Length==2&&seen.Count==2&&held&&groupsAndFooter&&addresses&&(!restCopy||heldMatchesNative),"incomplete held WPF / targeted SQL criterion");
        Console.WriteLine($"LINKED_QTY_HELD_NATIVE roots={string.Join(",",candidates.Select(r=>r.Id))} rest_copy={restCopy} receipts=2 own_undo=2 exact_stage=true targeted=true restored=true raw_graph={before.Graph.Cells.Count} journal_delta={restored.Journal-before.Journal}");return 0;
    }
}
