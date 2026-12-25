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

// Actual full linked company KP cell and own history. The root has an
// editable, nonfixed stage copy, deliberately outside the zero-copy lane.
internal static class RuntimeLinkedFullSaleReadbackChecks
{
    private const string Database="GmcSmetaPilot_Test_Dot_LinkedFullShapeCounts_20261226",Deployment="4ff2192dd2a04912b8efe4295dcf3bb8";
    private static readonly Guid DatabaseGuid=Guid.Parse("9d8a78eb-8bf2-46d1-bba9-9b29fed0390d"),Epoch=Guid.Parse("24f50ea1-656c-40a9-b1a0-d206eb238d7e");
    private const int Document=13,Stage=40,Root=4718,Copy=16880;
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static object? Get(object o,string name)=>o.GetType().GetField(name,Members)?.GetValue(o)??o.GetType().GetProperty(name,Members)?.GetValue(o);
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("LINKED_FULL_SALE: "+why);}
    private static SqlWriteTarget Price(long id)=>new(SqlWriteEntity.Position,id,"price");
    private static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
    private sealed record NativeImage(SqlWriteFeedCursor Cursor,SqlLinkedFinancialGraph.Snapshot Graph,EstimateDocument Parent,
        EstimateDocument StageDto,string Collateral,long Journal);

    private static NativeImage Read(string connection,string nonce)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        Need(cursor.ProtocolEpoch==Epoch&&!cursor.IsPartial,"native generation changed");
        var graph=SqlLinkedFinancialGraph.Read(conn,tx,Document);
        var parent=EstimateReader.LoadSqlAsync(conn,Document,default,tx,includeDiscount:true,captureNativeSectionOrders:true).GetAwaiter().GetResult();
        var stage=EstimateReader.LoadSqlAsync(conn,Stage,default,tx,includeDiscount:true,captureNativeSectionOrders:true).GetAwaiter().GetResult();
        using var cmd=new SqlCommand("""
            DECLARE @owners TABLE(id bigint PRIMARY KEY);
            INSERT @owners SELECT id FROM dbo.contracts WHERE id=@doc OR stage_of=@doc;
            SELECT c.* FROM dbo.contracts c JOIN @owners o ON o.id=c.id ORDER BY c.id;
            SELECT s.* FROM dbo.systems s JOIN @owners o ON o.id=s.contract_id ORDER BY s.id;
            SELECT p.* FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id JOIN @owners o ON o.id=s.contract_id ORDER BY p.id;
            SELECT a.* FROM dbo.acts a JOIN @owners o ON o.id=a.contract_id ORDER BY a.id;
            SELECT al.* FROM dbo.act_lines al WHERE EXISTS(SELECT 1 FROM dbo.acts a JOIN @owners o ON o.id=a.contract_id WHERE a.id=al.act_id)
              OR EXISTS(SELECT 1 FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id JOIN @owners o ON o.id=s.contract_id WHERE p.id=al.position_id) ORDER BY al.id;
            SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;
            """,conn,tx);
        cmd.Parameters.AddWithValue("@doc",Document);using var r=cmd.ExecuteReader();
        var collateral=SqlWriteFingerprint.ComputeEvidence(writer=>
        {
            for(int set=0;set<5;set++)
            {
                writer.Write(r.FieldCount);int idOrdinal=r.GetOrdinal("id");
                while(r.Read())
                {
                    writer.Write(true);long id=SqlInteger.ReadInt64(r,idOrdinal);
                    for(int i=0;i<r.FieldCount;i++)
                    {
                        string name=r.GetName(i);writer.Write(name);
                        if(set!=2||id is not (Root or Copy)||name!="price")SqlNativeValueWitness.WriteEvidence(writer,r,i);
                    }
                }
                writer.Write(false);Need(r.NextResult(),"missing native collateral result");
            }
        });
        Need(r.Read(),"journal count missing");long journal=r.GetInt64(0);Need(!r.Read()&&!r.NextResult(),"ambiguous native snapshot");
        r.Close();tx.Commit();return new(cursor,graph,parent,stage,collateral,journal);
    }

    internal static int Run(EstimateView page,string connection,string nonce,int document)
    {
        Need(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&
            Environment.GetEnvironmentVariable("GMC_INPUT_LINKED_FULL_SALE_READBACK_ONLY")=="1"&&StartupTrace.Enabled&&
            new SqlConnectionStringBuilder(connection).InitialCatalog==Database&&document==Document&&
            Guid.TryParse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID"),out var guid)&&guid==DatabaseGuid&&
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")==Deployment&&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"only exact disposable fixture with actual trace");
        object? S(string name)=>Get(page,name);
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Unsafe()=>S("_serverConflict") is true||S("_saveError") is not null||S("_scopedUnresolved") is not null;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo=true)=>
            ((IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)>)S(undo?"_scopedUndo":"_scopedRedo")!).ToArray();
        EstimateDocument Display()=>(EstimateDocument)S("_estimate")!;
        SqlFinancialGraphOriginal Published()
        {
            var basis=S("_scopedEstimateFinancial")??throw new InvalidOperationException("Missing actual financial publication");
            Need(ReferenceEquals(Get(basis,"Cursor"),S("_scopedCursor")),"financial publication not current");
            return (SqlFinancialGraphOriginal)Get(basis,"Original")!;
        }
        ((RadioButton)page.FindName("EstimateModeTab")).IsChecked=true;
        Program.PumpUntil(()=>Unsafe()||Idle(),"linked parent ready");
        var before=Read(connection,nonce);var origin=Published();var session=(Guid)S("_scopedSession")!;
        Need(!Unsafe()&&History().Length==0&&History(false).Length==0&&before.Journal==0&&
            origin.Identity is {ContractId:Document,CompanyId:2,StageOf:null,Locked:false}&&origin.IndependentCompanyQuantities is {Count:0}&&
            origin.Graph.HasOtherContract&&origin.Graph.HasCompleteNativeSnapshot&&origin.FixtureNonce==nonce&&SqlLinkedFinancialGraph.Same(origin.Graph,before.Graph)&&
            S("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(before.Cursor)&&
            Display() is {MoneyFromStages:true,SmrMode:"sum",Locked:false}&&Display().Totals==before.Parent.Totals,
            "fresh exact linked parent graph/readback required");
        SqlWriteValue Raw(SqlWriteEntity entity,long id,string field)=>before.Graph.Cells[new(entity,id,field)];
        Need(Raw(SqlWriteEntity.Contract,Stage,"stage_of").MatchesNative((long)Document)&&Raw(SqlWriteEntity.Contract,Stage,"locked").MatchesNative(false)&&
            Raw(SqlWriteEntity.Contract,Stage,"stage_sum").Value is null&&Raw(SqlWriteEntity.Position,Copy,"stage_src").MatchesNative((long)Root)&&
            before.Graph.Cells.Where(p=>p.Key is {Entity:SqlWriteEntity.Position,Field:"stage_src"}&&p.Value.MatchesNative((long)Root)).Select(p=>p.Key.Id).SequenceEqual(new[]{(long)Copy})&&
            new[]{Root,Copy}.All(id=>Raw(SqlWriteEntity.Position,id,"qty").MatchesNative(2d)&&Raw(SqlWriteEntity.Position,id,"price").MatchesNative(106d)&&
                Raw(SqlWriteEntity.Position,id,"formulas").MatchesNative("{}")),"exact mutable linked copy preimage changed");
        var expected=before.Graph.ProjectCells([new(Price(Root),V(106d),V(107.25d)),new(Price(Copy),V(106d),V(107.25d))]);
        var grid=(DataGrid)page.FindName("EstimateGrid");var column=grid.Columns.Single(c=>c.SortMemberPath=="price"&&c.Visibility==Visibility.Visible&&!c.IsReadOnly);
        EditableEstimateRow Row()=>grid.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==Root&&!r.IsSystem&&!r.IsVirtual&&!r.IsSub&&!r.IsGroup);
        var line=Row();var cell=ScopedEnterHarness.VisibleCell(grid,line,column);
        if(cell is null){grid.ScrollIntoView(line,column);grid.UpdateLayout();cell=ScopedEnterHarness.VisibleCell(grid,line,column);}
        Need(cell is not null&&line.Source.Price==106m,"actual parent root not visible");
        const string reuseMark="estimate_scoped_full_linked_company_quantity_absence_reused",graphMark="estimate_scoped_full_linked_sale_graph_retained";
        const string shapeReuseMark="linked_terminal_projected_shape_counts_reused",shapeScanMark="linked_terminal_projected_shape_count_scan",nativeShapeMark="linked_terminal_native_shape_counts";
        int Marks(string name)=>ShipmentLiveSupport.ShipmentMarks(name).GetValueOrDefault(name);
        int starts=Marks(reuseMark),graphStarts=Marks(graphMark),shapeStarts=Marks(shapeReuseMark),scanStarts=Marks(shapeScanMark),nativeShapeStarts=Marks(nativeShapeMark);
        int expectedProjected=0,expectedNative=0;bool traceExact=true;
        GridEditingChecks.Click(cell!,1);
        Need(!cell!.IsEditing&&ReferenceEquals(grid.CurrentCell.Item,line),"single click must only select");
        var typed=GridEditingChecks.TypeAtCell(cell,"1");var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
        Need(typed.Handled&&editor is {IsReadOnly:false,IsKeyboardFocusWithin:true}&&editor.Text=="1","first symbol not admitted");
        TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor!,"07.25"));
        Need(NumberText.Parse(editor!.Text)==107.25m,"actual editor input differs");ScopedEnterHarness.Enter(grid);

        var operations=new HashSet<Guid>();
        string N2(decimal n)=>n.ToString("N2",CultureInfo.GetCultureInfo("ru-RU"));
        void Verify(bool applied,int journal,(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step)
        {
            var cmd=step.Command;var receipt=step.Result.Receipt;var writer=cmd.Adapter as SqlFinancialGraphCommand;
            var old=applied?before.Graph:expected;var next=applied?expected:before.Graph;
            Need(writer is {IsAddressedLinkedSale:false,IsAddressedPurchase:false,IsAddressedFinancialRoot:false}&&
                SqlLinkedFinancialGraph.Same(writer.Original.Graph,old)&&SqlLinkedFinancialGraph.Same(writer.ExpectedGraph,next)&&
                SqlWriteReceipt.IsConfirmed(session,cmd.Intent,step.Result)&&receipt is not null&&operations.Add(cmd.Intent.OperationId)&&
                receipt.Changes.Where(c=>!c.Before.Equals(c.After)).Select(c=>c.Target).ToHashSet().SetEquals(new[]{Price(Root),Price(Copy)}),
                "actual full linked price writer/own exact two native changes absent");
            Need(receipt!.Changes.All(c=>old.Cells.TryGetValue(c.Target,out var b)&&next.Cells.TryGetValue(c.Target,out var a)&&b.Equals(c.Before)&&a.Equals(c.After)),"receipt raw postimages differ");
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
            using(var sql=new SqlCommand("SELECT request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations WHERE operation_id=@op AND client_session_id=@session",conn))
            {
                sql.Parameters.AddWithValue("@op",cmd.Intent.OperationId);sql.Parameters.AddWithValue("@session",session);using var r=sql.ExecuteReader();
                Need(r.Read()&&((byte[])r.GetValue(0)).SequenceEqual(Convert.FromHexString(cmd.Intent.RequestFingerprint))&&r.GetInt32(1)==SqlWriteReceiptCodec.Version&&r.GetByte(2)==1&&
                    SqlWriteReceiptCodec.Decode((byte[])r.GetValue(3),cmd.Intent).Changes.SequenceEqual(receipt.Changes)&&!r.Read(),"immutable journal differs");
            }
            var native=Read(connection,nonce);var published=Published();var shown=Display();var row=Row();decimal price=applied?107.25m:106m;
            Need(native.Journal==journal&&native.Collateral==before.Collateral&&SqlLinkedFinancialGraph.Same(native.Graph,next)&&
                S("_scopedCursor") is SqlWriteFeedCursor current&&current.IsSameCompletedCheckpoint(native.Cursor)&&
                SqlLinkedFinancialGraph.Same(published.Graph,native.Graph)&&published.IndependentCompanyQuantities is {Count:0}&&
                !SqlFinancialGraphCommand.SupportsDirectCompanyQuantity(published,Root)&&!SqlFinancialGraphCommand.SupportsCell(published,Root,"qty"),"native linked graph/collateral/denied quantity changed");
            Need(published.AddressedPurchases?.ContainsKey(Root)==true&&(origin.ClientStageMoney is null||published.ClientStageMoney?.Owns(published.Graph)==true),"fresh companion role or client-money witness lost");
            Need(shown.Totals==native.Parent.Totals&&shown.Statistics==native.Parent.Statistics&&row.Source.Price==price&&
                row.PreviewPriceText==EstimateVisualPolicy.Money(price)&&row.DisplayAmountText==EstimateVisualPolicy.AmountText(2m*price)&&
                ((TextBlock)page.FindName("MaterialsText")).Text==N2(shown.VatTop?shown.Totals.Materials:shown.Statistics.Materials)&&
                ((TextBlock)page.FindName("TotalText")).Text==N2(shown.Totals.Total)&&((TextBlock)page.FindName("VatText")).Text.EndsWith(N2(shown.Totals.Vat)+" \u20BD",StringComparison.Ordinal)&&
                native.StageDto.PositionsInOrder.Single(p=>p.Id==Copy).Price==price&&native.StageDto.Totals.Materials==before.StageDto.Totals.Materials+(applied?2.5m:0m),"canonical visible parent or active stage amount differs");
            int reused=Marks(reuseMark)-starts,graphs=Marks(graphMark)-graphStarts;
            var shape=writer!.ExpectedGraph;
            if(shape.HasCompleteNativeSnapshot)expectedNative++;else expectedProjected++;
            int shapeReused=Marks(shapeReuseMark)-shapeStarts,shapeScans=Marks(shapeScanMark)-scanStarts,nativeShapes=Marks(nativeShapeMark)-nativeShapeStarts;
            traceExact &= reused==journal&&graphs==journal&&ReferenceEquals(published.Graph,shape)&&
                shapeReused==expectedProjected&&nativeShapes==expectedNative&&shapeScans==0;
            Console.WriteLine($"LINKED_FULL_SALE_CUT journal={journal} quantity_absence_reused={reused} native_graph_retained={graphs} projected_shape_reused={shapeReused} projected_shape_scans={shapeScans} native_shape_counts={nativeShapes} projected_unsealed={(!shape.HasCompleteNativeSnapshot)} native_parent_total={native.Parent.Totals.Total} stage_materials={native.StageDto.Totals.Materials} exact_native=true");
        }
        Program.PumpUntil(()=>Unsafe()||Idle()&&History().Length==1,"actual full linked price confirmed");
        Need(!Unsafe()&&History().Length==1,"actual confirmation refused; no replay");Verify(true,1,History()[^1]);
        void Reverse(bool undo,int journal)
        {
            var button=(Button)page.FindName(undo?"UndoButton":"RedoButton");Need(button.IsEnabled&&button.IsVisible,"own history unavailable");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.PumpUntil(()=>Unsafe()||Idle()&&History(undo).Length==0,"own linked history");
            Need(!Unsafe()&&History(!undo).Length==1,"actual own history refused");Verify(!undo,journal,History(!undo)[^1]);
        }
        Reverse(true,2);Reverse(false,3);Reverse(true,4);
        Need(operations.Count==4&&traceExact&&History().Length==0&&expectedProjected>0&&expectedProjected+expectedNative==4,
            "expected four exact retained own graphs, native stage-proved empty company quantity role and actual projected cardinality reuse without native seal after restoration");
        Console.WriteLine($"LINKED_FULL_SALE_RESULT native_receipts=4 actual_parent_price=106->107.25->106 stage_copy=16880 exact_native_restore=true canonical_totals=true company_quantity_absence_queries_removed=4 independent_quantity_admission=false projected_shape_reused={expectedProjected} projected_shape_scans=0 native_shape_counts={expectedNative} graph_cells={before.Graph.Cells.Count} removed_key_checks={(long)before.Graph.Cells.Count*expectedProjected} sql_unchanged=true");
        return 0;
    }
}
