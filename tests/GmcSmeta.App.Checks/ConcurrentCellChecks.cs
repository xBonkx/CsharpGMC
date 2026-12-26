using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

/// <summary>One of two actual WPF processes; file barriers never send desktop input.</summary>
internal static class ConcurrentCellChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run()
    {
        Require(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") == "1", "Separate desktop");
        var cs = Environment.GetEnvironmentVariable("GMC_F61_CONNECTION") ?? throw new Exception("Owned fixture required");
        var nonce = Environment.GetEnvironmentVariable("GMC_F61_NONCE") ?? "";
        var role = Environment.GetEnvironmentVariable("GMC_F61_ROLE") ?? "";
        var b = new SqlConnectionStringBuilder(cs);
        Require(nonce.Length == 32 && b.InitialCatalog == "GmcSmetaPilot_E2E_" + nonce[..12] && role is "a" or "b", "Owned fixture/role");
        var doc = int.Parse(Environment.GetEnvironmentVariable("GMC_F61_DOCUMENT")!);
        var position = int.Parse(Environment.GetEnvironmentVariable("GMC_F61_POSITION")!);
        var otherDoc = int.Parse(Environment.GetEnvironmentVariable("GMC_F61_OTHER_DOCUMENT")!);
        var otherPosition = int.Parse(Environment.GetEnvironmentVariable("GMC_F61_OTHER_POSITION")!);
        using var c = SqlServerDatabase.Open(cs);
        using (var guard = new SqlCommand("SELECT COUNT(*) FROM dbo.__pilot_provenance WHERE token=@token AND database_name=DB_NAME() AND server_name=@@SERVERNAME", c))
        {
            guard.Parameters.AddWithValue("@token", nonce);
            Require(Convert.ToInt32(guard.ExecuteScalar()) == 1, "Nonce/server/catalog");
        }
        var directory = Path.Combine(AppContext.BaseDirectory, "f61-" + nonce);
        Directory.CreateDirectory(directory);
        string Marker(string peer, string phase) => Path.Combine(directory, peer + "-" + phase);
        void Mark(string phase) => File.WriteAllText(Marker(role, phase), "ok");
        void Wait(string peer, string phase)
        {
            Program.PumpUntil(() => File.Exists(Marker(peer, phase)) || File.Exists(Marker(peer,"failed")), peer + " " + phase);
            Require(!File.Exists(Marker(peer,"failed")), "Peer failed before phase " + phase);
        }
        void Barrier(string phase) { Mark(phase); Wait(role == "a" ? "b" : "a", phase); }

        Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION", cs);
        var previousProfile=EstimateUiSettings.CheckProfileDirectory;
        string profile=Path.Combine(directory,"profile-"+role);
        Directory.CreateDirectory(profile);
        EstimateUiSettings.CheckProfileDirectory=profile;
        var host = new MainWindow { WindowState = WindowState.Normal, ShowActivated = false, ShowInTaskbar = false, Width=1200, Height=800 };
        typeof(MainWindow).GetField("_navigationSettings",Private)!.SetValue(host,
            new GmcSmeta.Core.WpfSettingsStore(Path.Combine(profile,"settings.json")));
        EstimateView page=null!;
        object? Field(string name) => typeof(EstimateView).GetField(name, Private)!.GetValue(page);
        bool Idle() => (int)Field("_pendingWrites")! == 0 && !(bool)Field("_refreshing")! && !(bool)Field("_saveAwaitingReadback")!;
        bool WriterReady()=>(bool)typeof(EstimateView).GetMethod("ActiveEstimateDeleteWriter",Private)!.Invoke(page,null)!;
        void StopTimer() => ((EstimateRefreshScheduler)Field("_reloadTimer")!).Stop();
        void Open(int document)
        {
            // QueueSaveAsync deliberately refuses detached/test-only Window hosts.
            // Use the real owning shell and let its actual navigation/cache fence
            // finish; only the refresh scheduler is paused for the stale barrier.
            host.RetentionOpen(document);
            Program.PumpUntil(() =>
            {
                if(((ContentControl)host.FindName("PageHost")).Content is not EstimateView target || !target.IsEnabled ||
                    (int)typeof(EstimateView).GetField("_contractId",Private)!.GetValue(target)!=document)return false;
                page=target;
                return page.IsLoaded && Field("_estimate") is not null && Idle() && WriterReady();
            },"load current owned shell editor");
            StopTimer();
            Require(ReferenceEquals(Window.GetWindow(page),host) && WriterReady() && Field("_scopedReadNonce") is null,
                "Actual current legacy pilot writer (not detached/scoped fixture)");
            // Suppress only the automatic recovery-report modal. The ledger,
            // server conflict and literal rejected input remain test assertions.
            typeof(EstimateView).GetField("_lastPresentedCellRecovery",Private)!.SetValue(page,long.MaxValue);
            Console.WriteLine("F61 "+role+" mounted current writable pilot document");
        }
        bool Save(int row, string field, string input)
        {
            Require(WriterReady(),"Current shell writer before edit");
            var task = (Task<bool>)typeof(EstimateView).GetMethod("QueueSaveAsync", Private)!
                .Invoke(page, new object?[] { row, field, input, null })!;
            Program.PumpUntil(() => task.IsCompleted, "cell receipt");
            StopTimer(); var accepted=task.GetAwaiter().GetResult();
            Console.WriteLine($"F61 {role} field={field} accepted={accepted} conflict={Field("_serverConflict")} recovery={((CellEditRecoveryLedger)Field("_cellRecovery")!).Snapshot().Count()}");
            return accepted;
        }
        void Reload()
        {
            var task = (Task)typeof(EstimateView).GetMethod("ReloadDocumentAsync", Private)!
                .Invoke(page, new object?[] { false, false, null, System.Threading.CancellationToken.None, null })!;
            Program.PumpUntil(() => task.IsCompleted && Idle(), "authoritative readback");
            task.GetAwaiter().GetResult(); StopTimer();
        }
        void Check(decimal qty, decimal price)
        {
            var row = ((EstimateDocument)Field("_estimate")!).Rows.Single(row => row.Id == position && !row.IsSystem);
            Require(row.Qty == qty && row.Price == price && row.Amount == qty * price, "Model row and exact amount");
            var view=((DataGrid)page.FindName("EstimateGrid")).Items.OfType<EditableEstimateRow>().Single(r=>r.Id==position&&!r.IsSystem);
            Require(GmcSmeta.Core.NumberText.Parse(view.QtyText)==qty && GmcSmeta.Core.NumberText.Parse(view.PriceText)==price &&
                view.DisplayAmount==qty*price,"Visible bound cell values and amount");
        }
        void Native(int document,int row,decimal quantity,decimal? price=null)
        {
            using var cmd=new SqlCommand("SELECT p.qty,p.price FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE p.id=@position AND s.contract_id=@doc",c){CommandTimeout=15};
            cmd.Parameters.AddWithValue("@position",row);cmd.Parameters.AddWithValue("@doc",document);
            using var read=cmd.ExecuteReader();
            Require(read.Read() && Convert.ToDecimal(read.GetValue(0))==quantity &&
                (!price.HasValue || Convert.ToDecimal(read.GetValue(1))==price.Value) && !read.Read(),
                "Exact native SQL row/owner/value");
        }
        void CloseEditor()
        {
            if(page is null)return;
            Program.PumpUntil(Idle,"settled editor before navigation");
            StopTimer();
            // The test already asserted and acknowledged any known rejected
            // input below. Do not detach to make an unsettled write disappear.
            Require(!(bool)typeof(EstimateView).GetProperty("HasCellRecovery",Private)!.GetValue(page)!,
                "No unacknowledged recovery before navigation");
            host.RetentionClose();
            page=null!;
        }
        try
        {
            host.InitializeWorkspaceNavigation();
            var startup=host.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>startup.IsCompleted,"initialize synthetic workspace");
            Require(startup.GetAwaiter().GetResult(),"Workspace initialization");
            host.Show();
            Open(doc); Barrier("loaded");

            Require(Save(position, role == "a" ? "qty" : "price", role == "a" ? "25" : "75"), "Concurrent independent cells");
            Barrier("independent-written"); Reload(); Check(25, 75); Native(doc,position,25,75);
            Require(!(bool)Field("_serverConflict")! && !(bool)typeof(EstimateView).GetProperty("HasCellRecovery", Private)!.GetValue(page)!, "No false recovery");
            Barrier("independent-readback");
            Console.WriteLine("PASS " + role + ": independent qty/price, visible readback, sums, no recovery");

            // The B editor still displays 25 when A commits 26. Suppress only
            // automatic presentation of a modal recovery dialog in this harness.
            typeof(EstimateView).GetField("_lastPresentedCellRecovery", Private)!.SetValue(page, long.MaxValue);
            if (role == "a") { Require(Save(position, "qty", "26"), "First same-cell write"); Mark("same-cell-written"); Wait("b", "conflict-rejected"); }
            else
            {
                Wait("a", "same-cell-written"); Check(25,75); // the second editor must retain its stale baseline
                Require(!Save(position, "qty", "27"), "Stale same-cell write must reject");
                Require((bool)Field("_serverConflict")! && (string)Field("_saveError")! is { } error &&
                    error.Contains("25") && error.Contains("26") && error.Contains("27"), "Three-way conflict reaches WPF");
                var ledger = (CellEditRecoveryLedger)Field("_cellRecovery")!;
                Require(ledger.Snapshot() is [{UnknownCommit:false,Edit:{Input:"27",Field:"qty"}}] &&
                    ledger.Snapshot()[0].Edit.PositionIds.SequenceEqual(new long[]{position}), "Exact definitively rejected input retained");
                Mark("conflict-rejected");
            }
            Reload(); Check(26, 75); Native(doc,position,26,75);
            if(role=="b")
            {
                var ledger=(CellEditRecoveryLedger)Field("_cellRecovery")!;
                var failures=ledger.Snapshot();
                Require(failures.All(f=>!f.UnknownCommit && f.Edit.Input=="27"),"Only verified definitive rejected input acknowledged");
                ledger.Acknowledge(failures); // only after exact conflict and input evidence
            }
            Barrier("conflict-readback");
            Console.WriteLine("PASS " + role + ": same-cell conflict, original/current/input, readback without replay");

            // Closing/reopening starts a new baseline. B opens the independent
            // document, A reopens the original, in separate Windows processes.
            CloseEditor();
            var selected = role == "a" ? doc : otherDoc;
            Open(selected); Barrier("documents-loaded");
            Require(Save(role == "a" ? position : otherPosition, "qty", role == "a" ? "28" : "8"), "Independent documents");
            Barrier("documents-written"); Reload(); Native(selected,role=="a"?position:otherPosition,role=="a"?28:8);
            Require(!(bool)Field("_serverConflict")!, "Independent documents have no conflict");
            Console.WriteLine("PASS " + role + ": fresh WPF open, independent documents");
            Barrier("documents-readback");
            if (role == "a")
            {
                CloseEditor(); Open(doc);
                var grid = (DataGrid)page.FindName("EstimateGrid");
                var anchor = grid.Items.OfType<EditableEstimateRow>().First(row => row.Id == position && !row.IsSystem);
                grid.SelectedItem = anchor; grid.CurrentCell = new DataGridCellInfo(anchor, grid.Columns[0]);
                var add = (Task)typeof(EstimateView).GetMethod("AddPositionAsync", Private)!.Invoke(page, new object[] { false })!;
                var draft = grid.Items.OfType<EditableEstimateRow>().Single(row => row.IsPendingInsert);
                Require((bool)typeof(EstimateView).GetMethod("CommitPendingInsertCell", Private)!
                    .Invoke(page, new object[] { draft, "qty", "41" })!, "Buffer quantity during actual WPF insertion");
                Program.PumpUntil(() => add.IsCompleted, "insert and buffered cell receipt"); add.GetAwaiter().GetResult();
                StopTimer(); Require(Field("_saveError") is null, "Old baseline must not reject own inserted row");
                // Add intentionally leaves the new row's editor open. End that
                // UI edit before requesting the authoritative reload it protects.
                grid.CommitEdit(DataGridEditingUnit.Cell, true);
                grid.CommitEdit(DataGridEditingUnit.Row, true);
                System.Windows.Input.Keyboard.ClearFocus();
                Reload();
                Require(((EstimateDocument)Field("_estimate")!).Rows.Any(row => !row.IsSystem && row.Id != position && row.Qty == 41),
                    "Buffered input saved to new SQL row");
                var inserted=((EstimateDocument)Field("_estimate")!).Rows.Single(row => !row.IsSystem && row.Id != position && row.Qty == 41); Native(doc,inserted.Id,41);
                Console.WriteLine("PASS a: actual WPF insert and buffered input use committed insertion revision");
                if (Environment.GetEnvironmentVariable("GMC_F61_RELEASE_SUMMARY") == "1")
                    SummaryReleaseChecks.Run(page, c, doc, position);
                Mark("insert-done");
            }
            else Wait("a", "insert-done");
            Barrier("complete");
        }
        catch
        {
            Mark("failed"); throw;
        }
        finally
        {
            // Stop only this test shell. Never replay a receipt or force SQL
            // cleanup; the isolated runner owns its disposable database.
            if(page is not null && Idle() && !(bool)typeof(EstimateView).GetProperty("HasCellRecovery",Private)!.GetValue(page)!)
                CloseEditor();
            if(page is null)host.Close();
            EstimateUiSettings.CheckProfileDirectory=previousProfile;
        }
    }

    private static void Require(bool ok, string error) { if (!ok) throw new Exception(error); }
}
