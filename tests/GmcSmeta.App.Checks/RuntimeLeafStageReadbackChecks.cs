using System.Data;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// The restored test copy already has this nonfixed inherited stage and both
// reviewed source rows. No synthetic document, scope change, or direct DML.
internal static class RuntimeLeafStageReadbackChecks
{
    internal const int Stage=40,Parent=13;
    private static readonly long[] Rows=[51445,51446];
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;

    internal static void RequireTarget(string database,Guid guid,int document)
    {
        if(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")!="YES" ||
            Environment.GetEnvironmentVariable("GMC_INPUT_LEAF_STAGE_ONLY")!="1" || document!=Stage ||
            !((database=="GmcSmetaPilot_Test_Dot_20261225_1057" && guid==Guid.Parse("17cc2a26-0c3b-4aec-a729-45a71e4b0884")) ||
                (database=="GmcSmetaPilot_Test_Dot_CacheA_20261225" && guid==Guid.Parse("d5a62e53-a783-4d9d-8327-7015872b66cf"))))
            throw new InvalidOperationException("Exact approved disposable stage40/parent13 required.");
    }

    private static object? Get(object o,string key)=>o.GetType().GetField(key,Members)?.GetValue(o) ??
        o.GetType().GetProperty(key,Members)?.GetValue(o);
    private static void Require(bool pass,string message)
    { if(!pass)throw new InvalidOperationException(message); }
    private static SqlWriteTarget Price(long id)=>new(SqlWriteEntity.Position,id,"price");
    private static SqlWriteTarget Formula(long id)=>new(SqlWriteEntity.Position,id,"formulas");

    internal static int Run(EstimateView page,string connection,string nonce,int document)
    {
        RequireTarget(new SqlConnectionStringBuilder(connection).InitialCatalog,
            Guid.Parse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID")!),document);
        object? Field(string key)=>Get(page,key);
        bool Idle()=>!page.CacheReadOrWriteInProgress && !page.HasUnsettledCacheWrites && !page.NestedCacheAsyncInProgress;
        bool Failed()=>Field("_serverConflict") is true || Field("_saveError") is not null || Field("_scopedUnresolved") is not null;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo=true)=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)Field(undo?"_scopedUndo":"_scopedRedo")!).ToArray();
        EstimateDocument Display()=>Field("_estimate") as EstimateDocument??throw new InvalidOperationException("No mounted stage display.");
        SqlFinancialGraphOriginal Published()
        {
            var basis=Field("_scopedEstimateFinancial")??throw new InvalidOperationException("No mounted stage financial owner.");
            var value=Get(basis,"Original") as SqlFinancialGraphOriginal??throw new InvalidOperationException("No stage financial graph.");
            Require(ReferenceEquals(Get(basis,"Cursor"),Field("_scopedCursor")) &&
                SqlFinancialGraphCommand.HasLinkedRootPublicationGraph(value) &&
                value.Identity.StageOf==Parent && value.Identity.ContractId==Stage &&
                value.FixtureNonce==nonce && value.ClientStageMoney?.Owns(value.Graph)==true,
                "Stage owner/checkpoint/client money changed.");
            return value;
        }

        ((RadioButton)page.FindName("EstimateModeTab")).IsChecked=true;
        Program.PumpUntil(Idle,"real leaf stage first publication");
        Require(!Failed() && Display() is {ContractId:Stage,MoneyFromStages:false,Locked:false,RoundRows:not null},
            "Real unfixed stage not ready.");
        var original=Published();
        var session=(Guid)Field("_scopedSession")!;
        var grid=(DataGrid)page.FindName("EstimateGrid");
        var column=grid.Columns.Single(c=>c.SortMemberPath=="price" && c.Visibility==Visibility.Visible && !c.IsReadOnly);
        var historyStart=History().Length;
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
        SqlLinkedFinancialGraph.Snapshot expectedStage,expectedParent;
        using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            expectedStage=SqlLinkedFinancialGraph.Read(conn,tx,Stage);
            expectedParent=SqlLinkedFinancialGraph.Read(conn,tx,Parent);
            tx.Commit();
        }
        var originalStage=expectedStage;var originalParent=expectedParent;
        Require(SqlLinkedFinancialGraph.Same(expectedStage,original.Graph),"Initial stage graph mismatch.");
        var sources=new long[]{5103,5102};
        for(int i=0;i<Rows.Length;i++)
            Require(expectedStage.Cells[new(SqlWriteEntity.Position,Rows[i],"stage_src")].MatchesNative(sources[i]) &&
                expectedStage.Cells[Formula(Rows[i])].MatchesNative("{}") &&
                expectedStage.Cells[Price(Rows[i])].Value is double && expectedParent.Cells.ContainsKey(Price(sources[i])),
                "Reviewed native stage selection changed.");

        EditableEstimateRow Row(long id)=>grid.Items.OfType<EditableEstimateRow>()
            .Single(r=>r.Id==id&&!r.IsSystem&&!r.IsSub&&!r.IsGroup&&!r.IsVirtual&&!r.OutOfKp&&!r.IsAreaSummary);
        string N2(decimal n)=>n.ToString("N2",CultureInfo.GetCultureInfo("ru-RU"));
        bool Footer(EstimateDocument d)=>
            ((TextBlock)page.FindName("MaterialsText")).Text==N2(d.VatTop?d.Totals.Materials:d.Statistics.Materials) &&
            ((TextBlock)page.FindName("TotalText")).Text==N2(d.Totals.Total) &&
            ((TextBlock)page.FindName("VatText")).Text.EndsWith(N2(d.Totals.Vat)+" \u20BD",StringComparison.Ordinal);
        bool Line(long id,decimal price,decimal amount)=>
            Row(id).PreviewPriceText==(price==0m?"-":EstimateVisualPolicy.Money(price)) &&
            Row(id).DisplayAmountText==EstimateVisualPolicy.AmountText(amount);

        void Enter(long id,string input)
        {
            var row=Row(id);var cell=ScopedEnterHarness.VisibleCell(grid,row,column);
            if(cell is null){grid.ScrollIntoView(row,column);grid.UpdateLayout();cell=ScopedEnterHarness.VisibleCell(grid,row,column);}
            Require(cell is not null,"Real stage cell not realized.");
            GridEditingChecks.Click(cell!,1);
            Require(!cell!.IsEditing && ReferenceEquals(grid.CurrentCell.Item,row) && cell.IsKeyboardFocusWithin,
                "Single click must select the real stage cell.");
            var typed=GridEditingChecks.TypeAtCell(cell,input[..1]);
            var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
            Require(typed.Handled && editor is {IsKeyboardFocusWithin:true,IsReadOnly:false} && editor.Text==input[..1] &&
                ReferenceEquals(grid.CurrentCell.Item,row) && ReferenceEquals(grid.CurrentCell.Column,column),"Stage first symbol refused.");
            if(input.Length>1)TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor!,input[1..]));
            Require(NumberText.Parse(editor!.Text)==decimal.Parse(input,CultureInfo.InvariantCulture),"Stage numeric input differs.");
            ScopedEnterHarness.Enter(grid);
        }

        // Test the durable writer and its actual retained publication, not
        // just decimal UI values. The parent native graph includes ALL of its
        // fixed signed stages, source rows, acts and current editable stage.
        void Receipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,long id,SqlWriteValue desired,string phase)
        {
            var intent=step.Command.Intent;
            var writer=step.Command.Adapter as SqlFinancialGraphCommand??throw new InvalidOperationException("Not the existing graph writer.");
            var change=new SqlWriteChange(Price(id),expectedStage.Cells[Price(id)],desired);
            var map=expectedStage.Cells[Formula(id)];
            Require(!change.Expected.Equals(desired) && intent.Changes.Count==2 && intent.Changes.Contains(change) &&
                intent.Changes.Contains(new(Formula(id),map,map)) && SqlWriteReceipt.IsConfirmed(session,intent,step.Result) &&
                SqlLinkedFinancialGraph.Same(expectedStage,writer.Original.Graph),"Wrong own receipt or original.");
            expectedStage=expectedStage.ProjectCell(change);
            expectedParent=expectedParent.ProjectCell(change);
            Require(SqlLinkedFinancialGraph.Same(expectedStage,writer.ExpectedGraph) &&
                ReferenceEquals(Published().Graph,writer.ExpectedGraph),"Readback did not retain the exact typed terminal stage graph.");
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            using(var journal=new SqlCommand(
                "SELECT client_session_id,request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations WHERE operation_id=@id",conn,tx))
            {
                journal.Parameters.AddWithValue("@id",intent.OperationId);
                using var reader=journal.ExecuteReader();
                Require(reader.Read() && reader.GetGuid(0)==session &&
                    ((byte[])reader.GetValue(1)).SequenceEqual(Convert.FromHexString(intent.RequestFingerprint)) &&
                    reader.GetInt32(2)==SqlWriteReceiptCodec.Version && reader.GetByte(3)==1 && !reader.IsDBNull(4),"Missing own persisted receipt.");
                var persisted=SqlWriteReceiptCodec.Decode((byte[])reader.GetValue(4),intent);
                Require(persisted.Changes.SequenceEqual(step.Result.Receipt!.Changes)&&!reader.Read(),"Native journal receipt differs.");
            }
            Require(SqlLinkedFinancialGraph.Same(expectedStage,SqlLinkedFinancialGraph.Read(conn,tx,Stage)) &&
                SqlLinkedFinancialGraph.Same(expectedParent,SqlLinkedFinancialGraph.Read(conn,tx,Parent)),
                "Stage changed native siblings/parent/signed terms or failed to save.");
            var totals=Totals.ReadOneWithRules(conn,Stage,default,tx).Totals;
            tx.Commit();
            var shown=Display();var source=Row(id).Source;
            var sale=Money.FromDouble((double)desired.Value!);
            Require(!Failed() && totals is not null && totals==shown.Totals && Footer(shown) &&
                source.Price==sale && Line(id,sale,Money.Amount(source.Qty,sale)),"Native stage totals/row/footer differ.");
            Console.WriteLine($"LEAF_STAGE {phase} stage={Stage} row={id} graph_retained=true journal_exact=true parent_signed_exact=true footer_exact=true");
        }

        for(int i=0;i<Rows.Length;i++)
        {
            long id=Rows[i];var old=expectedStage.Cells[Price(id)];
            var next=SqlWriteValue.From((double)old.Value! + 1.25d);
            decimal price=Money.FromDouble((double)next.Value!);
            var displayed=Display();var row=Row(id).Source;var amount=Money.Amount(row.Qty,price);
            var oracle=EstimateDeletePreview.Calculate(displayed,displayed.Rows.Select(r=>r.Id==id&&!r.IsSystem?
                r with {Price=price,Amount=amount}:r).ToArray(),displayed.RoundRows!.Value);
            oracle=oracle with {Statistics=EstimateReader.Statistics(oracle.Totals)};
            // Deliberately hold only the selected real native row on this
            // approved test copy; verify pending display before COMMIT.
            using(var tx=conn.BeginTransaction(IsolationLevel.Serializable))
            {
                using var hold=new SqlCommand("SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK) "+
                    "JOIN dbo.systems sy ON sy.id=p.system_id WHERE p.id=@id AND sy.contract_id=@stage AND p.parent_id IS NULL AND p.stage_src=@source",conn,tx)
                    {CommandTimeout=5};
                hold.Parameters.AddWithValue("@id",id);hold.Parameters.AddWithValue("@stage",Stage);hold.Parameters.AddWithValue("@source",sources[i]);
                Require(Convert.ToInt64(hold.ExecuteScalar())==id,"Cannot hold exact inherited stage row.");
                Enter(id,price.ToString("0.00",CultureInfo.InvariantCulture));
                Program.PumpUntil(()=>Failed() || Footer(oracle)&&Line(id,price,amount),"pending leaf stage money before SQL");
                Require(!Failed() && History().Length==historyStart+i && Footer(oracle) && Line(id,price,amount),
                    "No exact pending stage row/footer before held SQL release.");
                Console.WriteLine($"LEAF_STAGE pending row={id} held_sql=true footer_exact=true");
                tx.Rollback();
            }
            int count=historyStart+i+1;
            Program.PumpUntil(()=>Failed()||Idle()&&History().Length==count,"leaf own confirmed write");
            Require(!Failed() && History().Length==count,"Leaf own confirmation refused; never replay.");
            Receipt(History()[^1],id,next,"forward");
        }

        void Reverse(bool undo,long id,SqlWriteValue desired)
        {
            string name=undo?"UndoButton":"RedoButton";int count=History().Length;
            Require(page.FindName(name) is Button {IsEnabled:true},"Missing own stage "+name);
            ((Button)page.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.PumpUntil(()=>Failed()||Idle()&&History().Length==count+(undo?-1:1),name);
            Require(!Failed() && History(!undo).Length>0,"Stage own history refused.");
            Receipt(History(!undo)[^1],id,desired,name);
        }
        long last=Rows[^1];
        var terminal=expectedStage.Cells[Price(last)];
        Reverse(true,last,originalStage.Cells[Price(last)]);
        Reverse(false,last,terminal);
        Reverse(true,last,originalStage.Cells[Price(last)]);
        Reverse(true,Rows[0],originalStage.Cells[Price(Rows[0])]);
        Require(History().Length==historyStart && SqlLinkedFinancialGraph.Same(originalStage,expectedStage) &&
            SqlLinkedFinancialGraph.Same(originalParent,expectedParent),"Native disposable stage baseline not restored.");
        Console.WriteLine("LEAF_STAGE PASS two actual held edits, own Undo/Redo, full native baseline restored; no cross-FIFO latency claim");
        return 0;
    }
}