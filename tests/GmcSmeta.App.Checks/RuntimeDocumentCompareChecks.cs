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

// Actual Actions -> Compare: ordinary same-object documents, no optional writer.
internal static class RuntimeDocumentCompareChecks
{
    internal const string Flag="GMC_INPUT_DOCUMENT_COMPARE_ONLY";
    internal static bool RunRequested=>Environment.GetEnvironmentVariable(Flag)=="1";
    private const string Database="GmcSmetaPilot_Test_Dot_DocumentCompare_20261227A",
        Deployment="93b4550dee194ecaac28c6ec05df22db";
    private static readonly Guid DatabaseGuid=Guid.Parse("224ae323-a795-42b0-a912-01bc44d7ea7f"),
        Epoch=Guid.Parse("2c34a4cd-25f6-497b-b6ca-36d83d4da49c");
    private const int Source=6,Target=7,ObjectId=3;
    private static readonly int[] Candidates=[6,7,29];
    private static string AttemptPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "GMC_S01_Dot_20261225","documentCompareA-attempt.json");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("DOCUMENT_COMPARE: "+why);}
    internal static void RequireTarget(string catalog,Guid guid,string deployment,Guid epoch,int document)
    {
        Need(RunRequested&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&
            catalog==Database&&guid==DatabaseGuid&&deployment==Deployment&&epoch==Epoch&&document==Target&&!File.Exists(AttemptPath),
            "exact fresh reviewed two-document comparison fixture required; never replay");
    }
    private static object? F(object o,string name)=>o.GetType().GetField(name,Members)?.GetValue(o)??o.GetType().GetProperty(name,Members)?.GetValue(o);
    private static void Click(Button button)
    {
        Need(button.IsVisible&&button.IsEnabled,"actual button inaccessible "+button.Name);
        ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();
    }

    private sealed record Native(DocRow A,DocRow B,EstimateDocument DA,EstimateDocument DB,
        SqlLinkedFinancialGraph.Snapshot GraphA,SqlLinkedFinancialGraph.Snapshot GraphB,SqlWriteFeedCursor Cursor,
        IReadOnlySet<string> Kinds,long Journal);
    private static Native Read(string cs,string nonce)
    {
        SqlRuntimeAdmission.RequireEpoch(Epoch);
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        using(var verify=new SqlCommand("""
            SELECT CONVERT(bit,CASE WHEN DB_NAME()=@db AND @@SERVERNAME=@server AND
                EXISTS(SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid)
                AND (SELECT COUNT_BIG(*) FROM dbo.contracts WHERE id IN (6,7) AND company_id=2 AND locked=0 AND object_id=3
                    AND kind=N'kp' AND stage_of IS NULL AND stage_rest=0 AND agreement_id IS NULL AND base_contract_id IS NULL
                    AND DATALENGTH(annex_number)=0)=2
                AND NOT EXISTS(SELECT 1 FROM dbo.contracts WHERE stage_of IN (6,7))
                AND NOT EXISTS(SELECT 1 FROM dbo.acts WHERE contract_id IN (6,7))
                AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links WHERE document_id IN (6,7))
                AND EXISTS(SELECT 1 FROM dbo.objects WHERE id=3 AND archived=0)
                AND NOT EXISTS(SELECT 1 FROM dbo.meta WHERE [key] IN (N'gmc_kp_archived:6',N'gmc_kp_archived:7') AND [value] IS NOT NULL)
                AND (SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=6)=30
                AND (SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=7)=18
                THEN 1 ELSE 0 END);
            """,conn,tx))
        {
            verify.Parameters.AddWithValue("@db",Database);verify.Parameters.AddWithValue("@server",Environment.MachineName);
            verify.Parameters.AddWithValue("@guid",DatabaseGuid);
            Need(verify.ExecuteScalar() is true,"wrong native identity or pair");
        }
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        Need(cursor.ProtocolEpoch==Epoch&&!cursor.IsPartial,"wrong native checkpoint");
        var kinds=SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,default);
        Need(kinds.Count>0,"no admitted runtime feed kinds");
        DocRow Meta(int id)=>Workspace.ReadDocumentMetadata(conn,id,default,tx)??throw new InvalidOperationException("missing metadata");
        var a=Meta(Source);var b=Meta(Target);
        Need(a.Id==Source&&b.Id==Target&&a.ObjectId==ObjectId&&b.ObjectId==ObjectId&&a.CompanyId==2&&b.CompanyId==2&&
            SqlServerCompare.IsOrdinaryKp(a)&&SqlServerCompare.IsOrdinaryKp(b)&&SqlServerCompare.IsOwnedComparisonCandidate(b,a),
            "native ordinary comparison is not eligible");
        var da=EstimateReader.LoadSqlAsync(conn,Source,default,tx,includeDiscount:true).GetAwaiter().GetResult();
        var db=EstimateReader.LoadSqlAsync(conn,Target,default,tx,includeDiscount:true).GetAwaiter().GetResult();
        var ga=SqlLinkedFinancialGraph.Read(conn,tx,Source);var gb=SqlLinkedFinancialGraph.Read(conn,tx,Target);
        Need(da.ContractId==Source&&db.ContractId==Target&&da.Positions==30&&db.Positions==18&&
            ga.HasCompleteNativeSnapshot&&!ga.HasOtherContract&&gb.HasCompleteNativeSnapshot&&!gb.HasOtherContract,
            "native independent DTO or graph differs");
        using var count=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",conn,tx);
        long journal=(long)count.ExecuteScalar()!;
        tx.Commit();return new(a,b,da,db,ga,gb,cursor,kinds,journal);
    }
    private static object Row(ComparePreviewRow row)=>new{row.Sys,row.Name,row.Unit,row.Qty,row.Price,row.SumA,row.SumB,row.Diff,row.RowBackground};

    internal static int Run(EstimateView page,string cs,string nonce,int document)
    {
        RequireTarget(new SqlConnectionStringBuilder(cs).InitialCatalog,Guid.Parse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID")!),
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")!,Guid.Parse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH")!),document);
        var baseline=Read(cs,nonce);
        Need(baseline.Journal==0,"fixture no longer fresh");
        using(var marker=new FileStream(AttemptPath,FileMode.CreateNew,FileAccess.Write))
            JsonSerializer.Serialize(marker,new{Database,DatabaseGuid,Deployment,Epoch,Source,Target,StartedUtc=DateTime.UtcNow});
        var forward=DocumentCompare.CompareDocuments(baseline.DA,baseline.DB);
        var reverse=DocumentCompare.CompareDocuments(baseline.DB,baseline.DA);
        Need(forward.Rows.Count>0&&forward.TotalA!=forward.TotalB&&forward.Added+forward.Removed+forward.ChangedCount>0&&
            forward.TotalA==reverse.TotalB&&forward.TotalB==reverse.TotalA&&forward.Added==reverse.Removed&&
            forward.Removed==reverse.Added,"fixture lacks a meaningful exact comparison direction");

        var main=Window.GetWindow(page) as MainWindow??throw new InvalidOperationException("actual main missing");
        object? M(string name)=>F(page,name);
        var session=(Guid)M("_scopedSession")!;
        var button=(Button)page.FindName("MoreActionsButton");
        bool Current()=>main.IsCurrentEstimatePage(Target,ObjectId,page)&&Equals(M("_scopedSession"),session)&&
            Equals(M("_scopedReadNonce"),nonce)&&Equals(M("_visibleEstimateMode"),"estimate");
        bool Failed()=>M("_serverConflict") is true||M("_saveError") is not null||M("_scopedUnresolved") is not null||page.HasCellRecovery;
        bool Ready()=>Current()&&!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!Failed()&&
            page.CanTransferDocument&&M("_materialsPrewarmScheduled") is false&&M("_doc") is DocRow doc&&
            main.CanOfferOwnedEstimateComparison(doc,page)&&!string.IsNullOrEmpty(page.ServerRevision);
        void Wait(string phase,Func<bool> until)
        {
            try{Program.PumpUntil(()=>Failed()||until(),phase);}
            finally{if(Failed()||!until())Console.WriteLine($"DOCUMENT_COMPARE_WAIT phase={phase} current={Current()} ready={Ready()} "+
                $"transfer={page.CanTransferDocument} prewarm={M("_materialsPrewarmScheduled")} busy={page.CacheReadOrWriteInProgress} "+
                $"unsettled={page.HasUnsettledCacheWrites} recovery={page.HasCellRecovery} "+
                $"status=<{((TextBlock)main.FindName("StatusText")).Text}>");}
            Need(!Failed()&&until(),phase+" failed; no replay");
        }
        Wait("current target naturally settled",Ready);
        var shown=M("_estimate");var docBefore=M("_doc");var floor=M("_scopedCursor");var visit=M("_scopedEstimateVisit");
        var grid=(DataGrid)page.FindName("EstimateGrid");var items=grid.ItemsSource;
        var selection=grid.SelectedItem;var cell=grid.CurrentCell;
        bool SamePage()=>Current()&&ReferenceEquals(shown,M("_estimate"))&&ReferenceEquals(docBefore,M("_doc"))&&
            ReferenceEquals(floor,M("_scopedCursor"))&&Equals(visit,M("_scopedEstimateVisit"))&&
            ReferenceEquals(items,grid.ItemsSource)&&ReferenceEquals(selection,grid.SelectedItem)&&cell.Equals(grid.CurrentCell);
        int History(string name)=>((System.Collections.ICollection)M(name)!).Count;
        Need(SamePage()&&shown is EstimateDocument d&&d.Totals==baseline.DB.Totals&&
            floor is SqlWriteFeedCursor cursor&&cursor.IsSameCompletedCheckpoint(baseline.Cursor)&&
            History("_scopedUndo")==0&&History("_scopedRedo")==0,"initial displayed exact owner/cursor/history differs");
        var menu=CostTabToolbarChecks.OpenMenu(button,()=>Click(button));
        var item=menu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"Сравнить с другим документом…"));
        Need(menu.IsOpen&&ReferenceEquals(menu.PlacementTarget,button)&&item.IsEnabled&&SamePage(),"actual comparison menu unavailable");
        bool passed=false;Exception? error=null;
        CostTabToolbarChecks.OpenModal<CompareDialog>(()=>
            ((IInvokeProvider)new MenuItemAutomationPeer(item).GetPattern(PatternInterface.Invoke)!).Invoke(),dialog=>
        {
            try
            {
                Need(dialog.Owner==main&&SamePage()&&Equals(F(dialog,"_scopedNonce"),nonce)&&
                    Equals(F(dialog,"_objectId"),ObjectId)&&Equals(F(dialog,"_currentId"),Target)&&
                    F(dialog,"_ordinaryOwnedKpOnly") is true&&F(dialog,"_applicationOrigin") is null&&dialog.CompareGrid.IsReadOnly,
                    "actual comparison owner or read-only scope differs");
                int Id(ComboBox box)=>F(box.SelectedItem,"Id") is int id?id:0;
                foreach(var box in new[]{dialog.ComboA,dialog.ComboB})
                    Need(box.Items.Cast<object>().Select(o=>(int)F(o,"Id")!).OrderBy(id=>id).SequenceEqual(Candidates),
                        "actual chooser has unexpected or missing owner candidates");
                void Select(ComboBox box,int id)=>box.SelectedItem=box.Items.Cast<object>().Single(o=>F(o,"Id") is int key&&key==id);
                void Frame(int a,int b,CompareResult expected,bool all)
                {
                    Need(SamePage()&&Id(dialog.ComboA)==a&&Id(dialog.ComboB)==b&&
                        F(dialog,"_displayedPair") is ValueTuple<int,int> pair&&pair==(a,b)&&
                        F(dialog,"_displayReady") is true&&F(dialog,"_result") is CompareResult result&&
                        SqlKpExportProjection.SameComparison(expected,result)&&F(dialog,"_display") is CompareDisplaySnapshot display&&
                        F(dialog,"_displayedCursor") is SqlWriteFeedCursor live&&live.IsSameCompletedCheckpoint(baseline.Cursor)&&
                        F(dialog,"_displayedKinds") is IReadOnlySet<string> kinds&&kinds.SetEquals(baseline.Kinds)&&
                        dialog.CompareGrid.IsReadOnly&&dialog.ExportButton.IsEnabled,"native comparison result/scope differs");
                    var actual=(CompareDisplaySnapshot)F(dialog,"_display")!;
                    var wanted=CompareDisplayProjection.Build(expected);
                    var rows=all?actual.AllRows:actual.ChangedRows;
                    Need(ReferenceEquals(dialog.CompareGrid.ItemsSource,rows)&&
                        dialog.CompareGrid.Items.Cast<ComparePreviewRow>().Select(Row).SequenceEqual((all?wanted.AllRows:wanted.ChangedRows).Select(Row))&&
                        dialog.TileCountValue.Text==wanted.Count&&dialog.TileMatValue.Text==wanted.Materials&&
                        dialog.TileSmrValue.Text==wanted.Smr&&dialog.TileTotalValue.Text==wanted.Total&&dialog.InfoText.Text==wanted.Info,
                        "actual preview grid/tile projection differs");
                    Console.WriteLine($"DOCUMENT_COMPARE_FRAME a={a} b={b} all={all} rows={rows.Count} added={expected.Added} "+
                        $"removed={expected.Removed} changed={expected.ChangedCount} same={expected.Same} totals={expected.TotalA}->{expected.TotalB}");
                }
                Select(dialog.ComboA,Source);Select(dialog.ComboB,Target);
                Program.PumpUntil(()=>F(dialog,"_displayReady") is true,"actual exact comparison publication");
                dialog.ShowSameCheck.IsChecked=false;Frame(Source,Target,forward,false);
                var captured=F(dialog,"_result");var displayBefore=F(dialog,"_display");var generation=F(dialog,"_requestGeneration");
                dialog.ShowSameCheck.IsChecked=true;Frame(Source,Target,forward,true);
                dialog.ShowSameCheck.IsChecked=false;Frame(Source,Target,forward,false);
                Need(ReferenceEquals(captured,F(dialog,"_result"))&&ReferenceEquals(displayBefore,F(dialog,"_display"))&&
                    Equals(generation,F(dialog,"_requestGeneration"))&&F(dialog,"_loadCancellation") is null,
                    "ShowSame presentation filter re-read or replaced native comparison");
                // Actual invalid same document selection clears old rows before any new read.
                Select(dialog.ComboA,Target);
                Need(Id(dialog.ComboA)==Target&&Id(dialog.ComboB)==Target&&F(dialog,"_displayReady") is false&&
                    F(dialog,"_result") is null&&F(dialog,"_displayedPair") is null&&dialog.CompareGrid.ItemsSource is null&&
                    !dialog.ExportButton.IsEnabled,"same document must not retain stale displayed rows");
                Select(dialog.ComboA,Source);
                Program.PumpUntil(()=>F(dialog,"_displayReady") is true,"restored actual distinct comparison");
                Frame(Source,Target,forward,false);
                Click(dialog.SwapButton);
                Program.PumpUntil(()=>F(dialog,"_displayReady") is true&&Id(dialog.ComboA)==Target&&Id(dialog.ComboB)==Source,"actual swap publication");
                Frame(Target,Source,reverse,false);
                passed=true;
                Click(CostTabToolbarChecks.Walk<Button>(dialog).Single(b=>b.IsCancel));
            }
            catch(Exception ex){error=ex;if(dialog.Owner==main&&dialog.IsVisible)dialog.Close();}
        });
        Need(passed&&error is null,"actual comparison dialog failed: "+error?.Message);
        Wait("actual comparison closed",Ready);
        var final=Read(cs,nonce);
        Need(SamePage()&&History("_scopedUndo")==0&&History("_scopedRedo")==0&&final.Journal==0&&
            final.A==baseline.A&&final.B==baseline.B&&final.Cursor.IsSameCompletedCheckpoint(baseline.Cursor)&&
            final.Kinds.SetEquals(baseline.Kinds)&&SqlKpExportProjection.SameEstimate(baseline.DA,final.DA)&&
            SqlKpExportProjection.SameEstimate(baseline.DB,final.DB)&&SqlLinkedFinancialGraph.Same(baseline.GraphA,final.GraphA)&&
            SqlLinkedFinancialGraph.Same(baseline.GraphB,final.GraphB),"closing comparison altered native graph/cursor/current displayed owner");
        Console.WriteLine($"DOCUMENT_COMPARE PASS: actual Actions comparison, native ordinary pair+chooser exact; ShowSame reuses result; same-document clears; Swap reverses native comparison; Close preserves page/history and two complete native graphs cells={final.GraphA.Cells.Count}+{final.GraphB.Cells.Count}; journal0.");
        return 0;
    }
}
