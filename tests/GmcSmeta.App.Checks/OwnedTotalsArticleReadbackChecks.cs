using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// S-01 acceptance 813: an actual owned Totals grid on the strict-expense-clear-v1
// fixture, with five separate edits and their five actual toolbar inverses.
// No replacement writer, fabricated timing, direct UPDATE, or synthetic window.
// Invoked only by a reviewed private STA test entry in this assembly.
internal static class OwnedTotalsArticleReadbackChecks
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly SqlTotalsArticle[] Expenses =
    [
        SqlTotalsArticle.PnrCost, SqlTotalsArticle.TransportCost, SqlTotalsArticle.ConsumablesCost,
        SqlTotalsArticle.OtherCost, SqlTotalsArticle.ReserveCost
    ];
    private static readonly HashSet<string> ExpenseColumns = Expenses.Select(SqlTotalsArticlePolicy.Column).ToHashSet(StringComparer.Ordinal);

    private sealed record Native(SqlTotalsArticleOriginal Original, SqlWriteFeedCursor Cursor, long Journal, string Collateral);
    private sealed record Publication(SqlServerCostTotals.OwnedTotals Read, object Parent, object Cells);
    private sealed record TraceFrame(int FullMetrics, int FullMarks)
    {
        internal bool NoFullReadSince(TraceFrame before) => FullMetrics == before.FullMetrics && FullMarks == before.FullMarks;
    }

    private static void Need(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException("ACCEPT813: " + reason);
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetThreadDesktop(uint threadId);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint desiredAccess);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUserObjectInformationW(IntPtr handle, int index, StringBuilder value, uint length, out uint required);

    private static string DesktopName(IntPtr desktop)
    {
        var name = new StringBuilder(256);
        Need(desktop != IntPtr.Zero && GetUserObjectInformationW(desktop, 2, name, (uint)(name.Capacity * sizeof(char)), out _) &&
            name.Length > 0, "native desktop name unreadable");
        return name.ToString();
    }

    private static void RequirePrivateDesktop()
    {
        Need(Thread.CurrentThread.GetApartmentState() == ApartmentState.STA &&
            Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") == "1",
            "explicit reviewed private STA desktop launch required");
        string actual = DesktopName(GetThreadDesktop(GetCurrentThreadId()));
        Need(System.Text.RegularExpressions.Regex.IsMatch(actual, @"\AGmcIsolatedQa_[0-9a-f]{32}\z",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant),
            "thread is not on the stock isolated QA native desktop");
        IntPtr input = OpenInputDesktop(0, false, 1); // DESKTOP_READOBJECTS, not SwitchDesktop
        Need(input != IntPtr.Zero, "cannot prove private desktop differs from input desktop");
        try { Need(!string.Equals(actual, DesktopName(input), StringComparison.OrdinalIgnoreCase), "test must not run on the interactive input desktop"); }
        finally { Need(CloseDesktop(input), "native input desktop handle did not close"); }
    }

    // expectedManifestSha is supplied by the reviewing coordinator, not derived
    // by the runner. Hold a no-write/no-delete share until the trial is finished.
    internal static int Run(string manifestPath, string expectedManifestSha) =>
        RunCore(manifestPath, expectedManifestSha, foreignWindow: false);

    // Independent one-use supplement to acceptance 843; does not replay the
    // five already proven own positive/inverse cases in acceptance 813.
    internal static int RunForeignWindow(string manifestPath, string expectedManifestSha) =>
        RunCore(manifestPath, expectedManifestSha, foreignWindow: true);

    private static int RunCore(string manifestPath, string expectedManifestSha, bool foreignWindow)
    {
        string acceptance = foreignWindow ? "843" : "813";
        if (Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY") != "YES" ||
            Environment.GetEnvironmentVariable($"GMC_ACCEPT{acceptance}_RUN_PRIVATE") != "YES")
            throw new InvalidOperationException($"ACCEPT{acceptance}: explicit disposable and private trial approval required");
        RequirePrivateDesktop();
        Need(Path.IsPathFullyQualified(manifestPath) && expectedManifestSha.Length == 64 &&
            expectedManifestSha.All(Uri.IsHexDigit), "exact reviewed manifest path/hash required");
        // Stage reservation is enforced separately before the reviewed build.
        // On the actual trial, refuse even the marker if the volume is below
        // the coordinator's protected 6.5e9-byte disk floor.
        if (foreignWindow)
            Need(new DriveInfo(Path.GetPathRoot(Path.GetFullPath(manifestPath))!).AvailableFreeSpace >= 6_500_000_000L,
                "843 protected disk floor not met");
        using var manifest = new FileStream(manifestPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var sha = Convert.ToHexString(SHA256.HashData(manifest));
        Need(string.Equals(sha, expectedManifestSha, StringComparison.OrdinalIgnoreCase), "manifest SHA256 differs");
        manifest.Position = 0;
        using (var json = JsonDocument.Parse(manifest))
            Need(json.RootElement.GetProperty("Status").GetString() == "PASS" &&
                json.RootElement.GetProperty("FixtureProfile").GetString() == "strict-expense-clear-v1",
                "exact strict-expense-clear-v1 reviewed profile required");

        var fixture = OwnedEstimateOpeningGrantChecks.ReadManifest(manifestPath);
        var dir = Path.GetDirectoryName(Path.GetFullPath(manifestPath))!;
        // One shot even if preflight, UI, native ACK or readback later fails.
        // Never replay an ambiguous submission by rerunning this manifest.
        using (var marker = new FileStream(Path.Combine(dir,
            $"accept{acceptance}-{fixture.DatabaseGuid:N}-{fixture.Epoch:N}.once"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            marker.Write(Encoding.UTF8.GetBytes($"ACCEPT{acceptance} strict-expense-clear-v1 " + sha));
            marker.Flush(true);
        }
        var initialProof = OwnedEstimateOpeningGrantChecks.ReadProof(fixture);
        Need(initialProof.JournalRows == 0 && initialProof.Cursor.ProtocolEpoch == fixture.Epoch &&
            !initialProof.Cursor.IsPartial, "fresh exact native owner/checkpoint/J0 required");

        var output = Directory.CreateDirectory(Path.Combine(dir, $"accept{acceptance}-wpf-" + Guid.NewGuid().ToString("N"))).FullName;
        var trace = Directory.CreateDirectory(Path.Combine(output, "trace")).FullName;
        var settings = EstimateUiSettings.CheckProfileDirectory;
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["GMC_SMETA_SQL_CONNECTION"] = fixture.Connection,
            ["GMC_S01_TAB_NONCE"] = fixture.Nonce,
            ["GMC_S01_TAB_EPOCH"] = fixture.Epoch.ToString("N"),
            ["GMC_S01_TAB_OUTPUT"] = output,
            ["GMC_S01_TAB_ONLY"] = "Totals",
            ["GMC_S01_TAB_DOCUMENT_INDEX"] = "0",
            ["GMC_S01_STRICT_META_REV"] = "1",
            ["GMC_SMETA_NO_UPDATE"] = "1",
            ["GMC_SMETA_AUTO_RESTART"] = "0",
            ["GMC_S01_DIAGNOSTIC_CASE_ID"] = Guid.NewGuid().ToString("N"),
            ["GMC_SMETA_STARTUP_TRACE_DIR"] = trace
        };
        var previous = environment.Keys.ToDictionary(k => k, k => Environment.GetEnvironmentVariable(k));
        try
        {
            foreach (var setting in environment) Environment.SetEnvironmentVariable(setting.Key, setting.Value);
            EstimateUiSettings.CheckProfileDirectory = output;
            Need(StartupTrace.Enabled, "genuine production trace was not enabled before startup");
            int calls = 0;
            int result = OwnedS01TabChecks.Run(page =>
            {
                Need(++calls == 1, "unexpected second owner/tab invocation");
                RequirePrivateDesktop();
                Exercise(page, fixture, initialProof, trace, foreignWindow);
            });
            Need(calls == 1, "actual mounted Totals owner was not exercised");
            return result;
        }
        finally
        {
            EstimateUiSettings.CheckProfileDirectory = settings;
            foreach (var setting in previous) Environment.SetEnvironmentVariable(setting.Key, setting.Value);
        }
    }

    private static object? Field(EstimateView page, string name) =>
        (typeof(EstimateView).GetField(name, Members) ??
            throw new InvalidOperationException("ACCEPT813 missing exact owner field: " + name)).GetValue(page);

    private static TraceFrame ReadTrace(string directory)
    {
        int metrics = 0, marks = 0;
        foreach (var path in Directory.EnumerateFiles(directory, $"performance-{Environment.ProcessId}-*.csv"))
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            _ = reader.ReadLine();
            while (reader.ReadLine() is { } line)
            {
                var parts = line.Split(',');
                if (parts.Length == 14 && parts[3] == "cost_totals_projection_and_metadata") metrics++;
            }
        }
        foreach (var path in Directory.EnumerateFiles(directory, $"startup-{Environment.ProcessId}-*.csv"))
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            _ = reader.ReadLine();
            while (reader.ReadLine() is { } line)
            {
                var parts = line.Split(',');
                if (parts.Length == 6 && parts[2] is ("totals_metadata_sql" or
                    "totals_native_article_read" or "totals_native_article_read_reused")) marks++;
            }
        }
        return new(metrics, marks);
    }

    private sealed record ForeignEditorGuard(
        bool Loaded, bool Visible, bool Enabled, bool Writable, bool GridWritable, bool ColumnWritable,
        bool ValidCell, bool SameItems, bool SameRow, bool SameColumn, bool EditingContent, bool SameEditor,
        bool ExactText, bool Focused, bool TotalsCursor, bool ParentCursor, bool ParentRef, bool CellsRef)
    {
        internal bool EditorReady => Loaded && Visible && Enabled && Writable && GridWritable && ColumnWritable &&
            ValidCell && SameItems && SameRow && SameColumn && EditingContent && SameEditor;
        internal bool OwnerCurrent => TotalsCursor && ParentCursor && ParentRef && CellsRef;
    }

    private sealed record ParentTrace(int FullBatch, int FullFallback, int SnapshotWorker, int RetainedGraph, int RetainedIdentity);

    // These are the existing production native timings, not probe-created
    // markers. In the exact parent reader, FullFallback unconditionally enters
    // ReadSqlDocumentAsync; the full batch is measured by EstimateReader itself.
    private static ParentTrace ReadParentTrace(string directory)
    {
        int fullBatch = 0, fallback = 0, worker = 0, retainedGraph = 0, retainedIdentity = 0;
        foreach (var path in Directory.EnumerateFiles(directory, $"performance-{Environment.ProcessId}-*.csv"))
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            _ = reader.ReadLine();
            while (reader.ReadLine() is { } line)
            {
                var parts = line.Split(',');
                if (parts.Length != 14) continue;
                if (parts[3] == "estimate_sql_batch") fullBatch++;
                else if (parts[3] == "p0_native_snapshot_worker") worker++;
            }
        }
        foreach (var path in Directory.EnumerateFiles(directory, $"startup-{Environment.ProcessId}-*.csv"))
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            _ = reader.ReadLine();
            while (reader.ReadLine() is { } line)
            {
                var parts = line.Split(',');
                if (parts.Length != 6) continue;
                switch (parts[2])
                {
                    case "p0_native_full_fallback_enter": fallback++; break;
                    case "estimate_scoped_header_graph_retained": retainedGraph++; break;
                    case "estimate_scoped_header_identity_retained": retainedIdentity++; break;
                }
            }
        }
        return new(fullBatch, fallback, worker, retainedGraph, retainedIdentity);
    }

    private static Native ReadNative(OwnedEstimateOpeningGrantChecks.Fixture fixture, int document)
    {
        var proof = OwnedEstimateOpeningGrantChecks.ReadProof(fixture);
        using var conn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(fixture.Connection, fixture.Nonce);
        using var tx = conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, fixture.Nonce);
        var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, default);
        Need(cursor.IsSameCompletedCheckpoint(proof.Cursor), "native checkpoint changed while taking witness");
        var original = SqlTotalsArticleOriginal.ReadDirectOwned(conn, tx, document, "kp", includeTransportNote: true);
        Need(original.ContractId == document && original.ProtocolEpoch == fixture.Epoch &&
            original.Locked.Value is false && original.SmrMode.Value is "sum", "exact unsigned sum owner required");

        using var cmd = new SqlCommand("""
            SELECT c.* FROM dbo.contracts c WHERE c.id=@doc AND c.kind=N'kp'
                AND c.number=N'R66 isolated draft 0' AND c.company_id IS NULL AND c.locked=0
                AND c.stage_of IS NULL AND c.stage_rest=0 AND c.agreement_id IS NULL AND c.base_contract_id IS NULL
                AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id OR d.base_contract_id=c.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=c.id);
            SELECT sy.* FROM dbo.systems sy WHERE sy.contract_id=@doc ORDER BY sy.id;
            SELECT p.* FROM dbo.positions p JOIN dbo.systems sy ON p.system_id=sy.id WHERE sy.contract_id=@doc ORDER BY p.id;
            SELECT q.* FROM dbo.procurement q JOIN dbo.positions p ON p.id=q.position_id JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@doc ORDER BY q.id;
            SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;
            """, conn, tx);
        cmd.Parameters.AddWithValue("@doc", document);
        using var r = cmd.ExecuteReader();
        var witness = SqlWriteFingerprint.ComputeEvidence(w =>
        {
            for (int set = 0; set < 4; set++)
            {
                int count = 0;
                w.Write(r.FieldCount);
                while (r.Read())
                {
                    w.Write(true); count++;
                    for (int i = 0; i < r.FieldCount; i++)
                    {
                        string name = r.GetName(i); w.Write(name);
                        // All nine native article values are compared independently,
                        // including the five explicitly editable cost columns.
                        if (set != 0 || !ExpenseColumns.Contains(name))
                            SqlNativeValueWitness.WriteEvidence(w, r, i);
                    }
                }
                w.Write(false);
                Need((set != 0 || count == 1) && (set != 1 || count > 0) &&
                    (set != 2 || count == 2500) && r.NextResult(), "exact standalone physical owner/rows differ");
            }
        });
        Need(r.Read(), "native receipt count unavailable");
        long journal = r.GetInt64(0);
        Need(journal == proof.JournalRows && !r.Read() && !r.NextResult(), "native journal changed while taking witness");
        r.Close(); tx.Commit();
        return new(original, cursor, journal, witness);
    }

    private static void NativeEquals(Native before, Native after, long journal, SqlTotalsArticle? changed = null, SqlWriteValue? changedValue = null)
    {
        Need(after.Journal == journal && after.Collateral == before.Collateral &&
            after.Original.ContractId == before.Original.ContractId && after.Original.ObjectId == before.Original.ObjectId &&
            after.Original.ProtocolEpoch == before.Original.ProtocolEpoch &&
            after.Cursor.IsCompletedContinuationOf(before.Cursor) &&
            Enum.GetValues<SqlTotalsArticle>().All(k => after.Original.Value(k).Equals(k == changed ? changedValue : before.Original.Value(k))),
            "native article vector, complete collateral or receipt count disagrees");
    }

    private static void Exercise(EstimateView page, OwnedEstimateOpeningGrantChecks.Fixture fixture,
        OwnedEstimateOpeningGrantChecks.Proof initialProof, string trace, bool foreignWindow)
    {
        var window = Window.GetWindow(page) ?? throw new InvalidOperationException("ACCEPT813: no mounted real window");
        window.Activate(); window.UpdateLayout();
        GridEditInteraction.Install();
        Need(window.IsActive, "actual owned private window has no focus");

        bool Unsafe() => Field(page, "_serverConflict") is true ||
            Field(page, "_saveError") is not null || Field(page, "_scopedUnresolved") is not null;
        bool Idle() => !page.CacheReadOrWriteInProgress && !page.HasUnsettledCacheWrites &&
            !page.NestedCacheAsyncInProgress && Field(page, "_totalsLoading") is false;
        void Wait(Func<bool> done, string operation)
        {
            Program.PumpUntil(() => Unsafe() || done(), operation);
            Need(!Unsafe(), "native authority refused/uncertain: " + operation);
        }
        (SqlWritePreparedCommand Command, SqlWriteExecutionResult Result)[] History(bool undo = true) =>
            ((IEnumerable<(SqlWritePreparedCommand, SqlWriteExecutionResult)>)
                (Field(page, undo ? "_scopedUndo" : "_scopedRedo") ?? throw new InvalidOperationException("Missing scoped history"))).ToArray();

        Publication Published()
        {
            var parent = Field(page, "_estimate") ?? throw new InvalidOperationException("Missing mounted parent");
            var cells = Field(page, "_scopedCells") ?? throw new InvalidOperationException("Missing scoped cells");
            return new((SqlServerCostTotals.OwnedTotals)Field(page, "_totalsPublishedRead")!, parent, cells);
        }

        bool HasPublication() => Idle() && Field(page, "_visibleEstimateMode") is "totals" &&
            Field(page, "_totalsPublishedRead") is SqlServerCostTotals.OwnedTotals {Original: not null, HistoryLost: false} read &&
            Field(page, "_totalsPublishedCursor") is SqlWriteFeedCursor cursor && cursor.IsSameCompletedCheckpoint(read.Cursor);
        Wait(HasPublication, "actual first Totals publication");
        var initial = Published();
        int doc = ((EstimateDocument)initial.Parent).ContractId;
        var session = (Guid)Field(page, "_scopedSession")!;
        var view = (EstimateTotalsPanel)((Border)page.FindName("TotalsPanel")).Child;
        var grid = view.TotalsGrid;
        Need(session != Guid.Empty && History().Length == 0 && History(false).Length == 0 &&
            doc > 0 && grid.IsLoaded && grid.IsVisible && grid.IsEnabled, "fresh actual Totals editor owner required");
        var baseline = ReadNative(fixture, doc);
        Need(baseline.Journal == 0 && baseline.Cursor.IsSameCompletedCheckpoint(initialProof.Cursor) &&
            initial.Read.Cursor.IsSameCompletedCheckpoint(baseline.Cursor), "the actual publication did not start at exact J0");
        for (int i = 0; i < Expenses.Length; i++)
            Need(baseline.Original.Value(Expenses[i]).Equals(SqlWriteValue.From((double)(11 + i))),
                "strict expense seed differs: " + Expenses[i]);

        bool Matches(Native state, Publication publication) =>
            publication.Read.Cursor.IsSameCompletedCheckpoint(state.Cursor) &&
            publication.Read.Original is { } original && original.ContractId == doc &&
            Enum.GetValues<SqlTotalsArticle>().All(k => original.Value(k).Equals(state.Original.Value(k))) &&
            publication.Read.Totals.SameTotals((CostTotalsData?)Field(page, "_totalsShownData"));

        Need(Matches(baseline, initial), "baseline published Totals/native values differ");
        var baselineTrace = ReadTrace(trace);
        Need(baselineTrace.FullMetrics > 0 || baselineTrace.FullMarks > 0,
            "no actual full projection timing witness at opening");

        // Explicit independent full native reader. No OwnExpense, borrowed
        // Summary/opening source, or displayed callback is passed. The own
        // production trace interval must end BEFORE this separate oracle.
        bool FullOracle(Native state, Publication publication, string phase)
        {
            var start = ReadTrace(trace);
            var task = SqlServerCostTotals.CaptureOwnedTotalsAsync(fixture.Connection, fixture.Nonce, doc, state.Cursor);
            Program.PumpUntil(() => task.IsCompleted, "independent canonical full calculation " + phase);
            var result = task.GetAwaiter().GetResult();
            var end = ReadTrace(trace);
            bool fullReadObserved = !end.NoFullReadSince(start);
            bool equal = fullReadObserved && result.Cursor.IsSameCompletedCheckpoint(state.Cursor) &&
                result.Totals.SameTotals(publication.Read.Totals) && result.Original is { } original &&
                Enum.GetValues<SqlTotalsArticle>().All(k => original.Value(k).Equals(state.Original.Value(k)));
            Console.WriteLine($"ACCEPT813_FULL_ORACLE phase={phase} completed_exact={equal} full_trace={fullReadObserved}");
            return equal;
        }

        void VerifyReceipt((SqlWritePreparedCommand Command, SqlWriteExecutionResult Result) step,
            Guid actor, SqlTotalsArticle article, SqlWriteValue expected, SqlWriteValue desired)
        {
            var (command, result) = step;
            Need(command.Adapter is SqlTotalsArticleCommand && !result.AlreadyRecorded && command.Intent.ClientSessionId == actor &&
                command.Intent.Changes.Count == 1, "receipt is not one real owned totals article");
            var receipt = SqlWriteReceipt.RequireConfirmed(actor, command.Intent, result);
            var change = command.Intent.Changes.Single();
            Need(change.Target == new SqlWriteTarget(SqlWriteEntity.Contract, doc, SqlTotalsArticlePolicy.Column(article)) &&
                change.Expected.Equals(expected) && change.Desired.Equals(desired) &&
                receipt.Changes.Count == 1, "typed own receipt target/values differ");
            using var conn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(fixture.Connection, fixture.Nonce);
            RuntimeInlineGroupedStageChecks.VerifyJournal(conn, null, actor, command.Intent, result);
        }

        void WaitPublishedAfter(SqlWriteFeedCursor floor, SqlTotalsArticle article, SqlWriteValue desired, int? ownHistory, string phase)
        {
            Wait(() => HasPublication() && (ownHistory is null || History().Length == ownHistory.Value) &&
                Published().Read.Cursor.Version > floor.Version &&
                Published().Read.Cursor.IsCompletedContinuationOf(floor) &&
                Published().Read.Original!.Value(article).Equals(desired), phase);
        }

        bool RetainsUnchangedLines(Publication before, Publication after, string key) =>
            before.Read.Totals.Lines.Count == after.Read.Totals.Lines.Count &&
            before.Read.Totals.Lines.Where(l => l.Key != key).All(old =>
                ReferenceEquals(old, after.Read.Totals.Lines.SingleOrDefault(l => l.Key == old.Key)));

        string ExpectedDisplay(SqlWriteValue value) => Money.Format(Money.FromDouble((double)value.Value!));
        var col = grid.Columns.Single(c => c.SortMemberPath == "cost");
        var undo = (Button)page.FindName("UndoButton");
        if (foreignWindow)
        {
            // An actual edited cell prevents the idle Totals poll from retiring
            // the old published cursor while this other native session changes
            // another article of the SAME ordinary document. No artificial
            // wait, injected publication, replacement writer, or raw UPDATE.
            var ownArticle = SqlTotalsArticle.PnrCost;
            var foreignArticle = SqlTotalsArticle.ReserveCost;
            string ownKey = SqlTotalsArticlePolicy.ExpenseLine(ownArticle)!;
            string peerKey = SqlTotalsArticlePolicy.ExpenseLine(foreignArticle)!;
            var owner = Published();
            var parentFloor = Field(page, "_scopedCursor") as SqlWriteFeedCursor ??
                throw new InvalidOperationException("ACCEPT843: exact parent cursor missing");
            Need(Matches(baseline, owner) && parentFloor.IsSameCompletedCheckpoint(baseline.Cursor),
                "843 exact matching parent and Totals published cursors required");

            baseline.Original.RequireEditable([ownArticle]);
            baseline.Original.RequireEditable([foreignArticle]);
            SqlWriteValue oldOwn = baseline.Original.Value(ownArticle);
            SqlWriteValue oldPeer = baseline.Original.Value(foreignArticle);
            decimal ownAmount = Money.FromDouble((double)oldOwn.Value!) + 1.25m;
            decimal foreignAmount = Money.FromDouble((double)oldPeer.Value!) + 2.5m;
            SqlWriteValue ownDesired = SqlWriteValue.From((double)ownAmount);
            SqlWriteValue foreignDesired = SqlWriteValue.From((double)foreignAmount);

            var row = grid.Items.OfType<EstimateView.TotalsRow>().Single(r => r.Key == ownKey && r.Kind == "line");
            Need(row.CanEdit("cost") && owner.Read.Totals.MatchesShownArticle(ownKey, "cost", oldOwn),
                "843 exact owned cost cell unavailable");
            var itemsSource = grid.ItemsSource;
            var editor = ScopedEnterHarness.Begin(grid, row, col) ??
                throw new InvalidOperationException("ACCEPT843: actual own editor refused");
            string typed = ownAmount.ToString(CultureInfo.CurrentCulture);

            // The product's actual editing-cell ownership is stronger than a
            // pointer hit-test of the viewport. The latter is diagnostic only:
            // a real accepted edit can exist before its viewport geometry settles.
            ForeignEditorGuard InspectEditor()
            {
                var cellContent = GridEditInteraction.EditingCellContent(grid);
                var actual = Field(page, "_totalsPublishedRead") as SqlServerCostTotals.OwnedTotals;
                return new(
                    editor.IsLoaded, editor.IsVisible, editor.IsEnabled, !editor.IsReadOnly,
                    grid.IsEnabled && !grid.IsReadOnly,
                    col.Visibility == Visibility.Visible && !col.IsReadOnly,
                    grid.CurrentCell.IsValid,
                    ReferenceEquals(grid.ItemsSource, itemsSource),
                    ReferenceEquals(grid.CurrentCell.Item, row),
                    ReferenceEquals(grid.CurrentCell.Column, col),
                    cellContent is not null,
                    ReferenceEquals(GridEditInteraction.FindTextEditor(cellContent), editor),
                    editor.Text == typed, editor.IsKeyboardFocusWithin,
                    actual?.Cursor.IsSameCompletedCheckpoint(baseline.Cursor) == true &&
                        Field(page, "_totalsPublishedCursor") is SqlWriteFeedCursor totalsCursor &&
                        totalsCursor.IsSameCompletedCheckpoint(baseline.Cursor),
                    Field(page, "_scopedCursor") is SqlWriteFeedCursor currentParent &&
                        currentParent.IsSameCompletedCheckpoint(parentFloor),
                    ReferenceEquals(owner.Parent, Field(page, "_estimate")),
                    ReferenceEquals(owner.Cells, Field(page, "_scopedCells")));
            }

            void LogEditorGuard(string phase, ForeignEditorGuard state)
            {
                string pointer;
                try
                {
                    pointer = ScopedEnterHarness.VisibleCell(grid, row, col) switch
                    {
                        { IsEditing: true } => "editing",
                        not null => "not_editing",
                        _ => "no_hit"
                    };
                }
                catch (Exception ex) { pointer = "unavailable_" + ex.GetType().Name; }
                Console.WriteLine($"ACCEPT843_EDITOR_GUARD phase={phase} loaded={state.Loaded} visible={state.Visible} " +
                    $"enabled={state.Enabled} writable={state.Writable} grid_writable={state.GridWritable} " +
                    $"column_writable={state.ColumnWritable} valid_cell={state.ValidCell} same_items={state.SameItems} " +
                    $"same_row={state.SameRow} same_column={state.SameColumn} editing_content={state.EditingContent} " +
                    $"same_editor={state.SameEditor} exact_intended_text={state.ExactText} keyboard_focus={state.Focused} " +
                    $"totals_cursor={state.TotalsCursor} parent_cursor={state.ParentCursor} " +
                    $"parent_ref={state.ParentRef} cells_ref={state.CellsRef} pointer_hit={pointer} unsafe={Unsafe()}");
            }

            // Do not open a second edit or write the intended text before the
            // one actual template editor is ready. Allow actual dispatcher
            // template/focus realization, bounded independently of SQL.
            var realize = Stopwatch.StartNew();
            Program.PumpUntil(() =>
            {
                var state = InspectEditor();
                return state.EditorReady || !state.OwnerCurrent || Unsafe() || realize.Elapsed >= TimeSpan.FromSeconds(5);
            }, "843 existing real editor realization");
            var editorReady = InspectEditor();
            LogEditorGuard("before_text", editorReady);
            Need(editorReady.EditorReady && editorReady.OwnerCurrent && !Unsafe(),
                "843 exact originally opened editor/owner not ready; no intended text or peer submitted");

            // Same input route as the accepted five-field WPF probe: write the
            // exact intended value once, in the existing real editing TextBox.
            // No retyping, second editor, synthetic owner, or binding bypass.
            editor.Text = typed;
            var typedState = InspectEditor();
            LogEditorGuard("after_text", typedState);
            Need(typedState.EditorReady && typedState.OwnerCurrent && typedState.ExactText && !Unsafe(),
                "843 intended text or original editor/owner not retained; no peer submitted");

            // Drain one real dispatcher-idle turn before the peer is allowed;
            // this detects deferred template/OneTime binding replacement rather
            // than silently typing again or claiming an artificial latency.
            bool inputIdle = false;
            grid.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle,
                new Action(() => inputIdle = true));
            var settle = Stopwatch.StartNew();
            Program.PumpUntil(() => inputIdle || !InspectEditor().OwnerCurrent || Unsafe() ||
                settle.Elapsed >= TimeSpan.FromSeconds(5), "843 retained actual editor after text");
            typedState = InspectEditor();
            LogEditorGuard("before_peer", typedState);
            Need(inputIdle && typedState.EditorReady && typedState.OwnerCurrent && typedState.ExactText && !Unsafe(),
                "843 actual editor/intended text or old owner changed before peer; no peer submitted");
            var parentBeforePeer = ReadParentTrace(trace);
            Need(parentBeforePeer.FullBatch > 0, "843 initial full parent timing unavailable");

            var peerActor = Guid.NewGuid();
            Need(peerActor != session, "843 true distinct native peer session required");
            var peerWrite = SqlTotalsArticleCommand.CreateOwnedSchema32(fixture.Nonce, baseline.Original,
                Guid.NewGuid(), peerActor, new Dictionary<SqlTotalsArticle, decimal?> { [foreignArticle] = foreignAmount });
            var peerPrepared = SqlWriteExecutor.Prepare(peerWrite.Intent, peerWrite);
            // Real SQL on a separate worker while the actual WPF editor
            // remains open; keep pumping the UI dispatcher, no timing claim.
            var peerTask = Task.Run(() => SqlWriteExecutor.ExecutePrepared(fixture.Connection, peerPrepared));
            Program.PumpUntil(() => peerTask.IsCompleted, "843 real native foreign session while editor open");
            var peerReceipt = peerTask.GetAwaiter().GetResult();
            VerifyReceipt((peerPrepared, peerReceipt), peerActor, foreignArticle, oldPeer, foreignDesired);
            var peerOnly = ReadNative(fixture, doc);
            NativeEquals(baseline, peerOnly, 1, foreignArticle, foreignDesired);
            var parentAfterPeer = ReadParentTrace(trace);
            var editorAfterPeer = InspectEditor();
            LogEditorGuard("after_peer", editorAfterPeer);
            bool parentTraceUnchanged = parentAfterPeer == parentBeforePeer;
            bool historyEmpty = History().Length == 0 && History(false).Length == 0;
            Console.WriteLine($"ACCEPT843_PEER_GUARD parent_trace_unchanged={parentTraceUnchanged} " +
                $"own_history_empty={historyEmpty} actual_peer_receipt_verified=true");
            Need(editorAfterPeer.EditorReady && editorAfterPeer.ExactText && editorAfterPeer.OwnerCurrent &&
                parentTraceUnchanged && historyEmpty && !Unsafe(),
                "843 peer event did not remain inside the old actual editor publication window");
            Console.WriteLine("ACCEPT843_PEER_BEFORE_ENTER distinct_native_session=true same_document=true " +
                "second_wpf=false actual_editor_open=true both_published_cursors_unchanged=true journal=1");

            // The own receipt is allowed only if its exact selected cost CAS
            // is still current. The complete window now contains the extra
            // real foreign receipt, which cannot qualify as an own-only feed.
            ScopedEnterHarness.Enter(grid);
            WaitPublishedAfter(baseline.Cursor, ownArticle, ownDesired, 1, "843 actual own ACK with prior foreign event");
            var parentAfterOwn = ReadParentTrace(trace); // stop production interval BEFORE independent oracle
            var applied = Published();
            var ownAfterPeer = ReadNative(fixture, doc);
            NativeEquals(peerOnly, ownAfterPeer, 2, ownArticle, ownDesired);
            VerifyReceipt(History().Single(), session, ownArticle, oldOwn, ownDesired);
            Need(Matches(ownAfterPeer, applied), "843 own authoritative publication did not preserve foreign native postimage");

            bool parentFull = parentAfterOwn.FullFallback == parentAfterPeer.FullFallback + 1 &&
                parentAfterOwn.FullBatch == parentAfterPeer.FullBatch + 1 &&
                parentAfterOwn.SnapshotWorker == parentAfterPeer.SnapshotWorker + 1 &&
                parentAfterOwn.RetainedGraph == parentAfterPeer.RetainedGraph &&
                parentAfterOwn.RetainedIdentity == parentAfterPeer.RetainedIdentity;
            bool replacedParent = !ReferenceEquals(owner.Parent, applied.Parent);
            bool replacedCells = !ReferenceEquals(owner.Cells, applied.Cells);
            var expected = owner.Read.Totals.PreviewLine(peerKey, "cost", foreignAmount)
                .PreviewLine(ownKey, "cost", ownAmount);
            bool visible = applied.Read.Totals.SameTotals(expected) &&
                grid.Items.OfType<EstimateView.TotalsRow>().Single(r => r.Key == ownKey && r.Kind == "line").CostDisplay ==
                    ExpectedDisplay(ownDesired) &&
                grid.Items.OfType<EstimateView.TotalsRow>().Single(r => r.Key == peerKey && r.Kind == "line").CostDisplay ==
                    ExpectedDisplay(foreignDesired) &&
                view.TotalsTileCostValue.Text == Money.Format(expected.ArticleSubtotals().Cost) &&
                view.TotalsTileSellValue.Text == Money.Format(expected.ArticleSubtotals().Sell);
            bool oracle;
            try { oracle = FullOracle(ownAfterPeer, applied, "843_foreign_own_window"); }
            catch (Exception ex)
            {
                oracle = false;
                Console.WriteLine($"ACCEPT843_ORACLE_REFUSED error_type={ex.GetType().Name}");
            }
            Console.WriteLine($"ACCEPT843_PARENT_FALLBACK actual_own_ack=true exact_foreign_window=true " +
                $"full_fallback_delta={parentAfterOwn.FullFallback-parentAfterPeer.FullFallback} " +
                $"full_batch_delta={parentAfterOwn.FullBatch-parentAfterPeer.FullBatch} " +
                $"snapshot_worker_delta={parentAfterOwn.SnapshotWorker-parentAfterPeer.SnapshotWorker} " +
                $"retained_graph_delta={parentAfterOwn.RetainedGraph-parentAfterPeer.RetainedGraph} " +
                $"parent_refs_replaced={replacedParent} cells_refs_replaced={replacedCells} " +
                $"terminal_visible={visible} full_oracle_exact={oracle} journal=2");

            // Only confirmed, matching own history may be undone; the peer
            // native postimage must survive the actual owning toolbar inverse.
            // If ownership/readback is uncertain, fail closed; never resend.
            Need(undo.IsVisible && undo.IsEnabled && History().Length == 1 && History(false).Length == 0 &&
                Published().Read.Cursor.IsSameCompletedCheckpoint(ownAfterPeer.Cursor),
                "843 actual own inverse unavailable or context changed");
            NativeEquals(ownAfterPeer, ReadNative(fixture, doc), 2);
            undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitPublishedAfter(ownAfterPeer.Cursor, ownArticle, oldOwn, 0, "843 actual owning toolbar Undo");
            var ownRestored = ReadNative(fixture, doc);
            NativeEquals(peerOnly, ownRestored, 3);
            VerifyReceipt(History(false).Single(), session, ownArticle, ownDesired, oldOwn);
            Need(Matches(ownRestored, Published()) &&
                Published().Read.Totals.SameTotals(owner.Read.Totals.PreviewLine(peerKey, "cost", foreignAmount)),
                "843 own Undo failed to preserve the peer's exact change");
            Console.WriteLine("ACCEPT843_OWN_UNDO actual_click=true native_exact=true peer_retained=true journal=3");

            // Now revert only the known native peer command with the peer's
            // own inverse. Never fabricate a second WPF client or undo by SQL.
            NativeEquals(ownRestored, ReadNative(fixture, doc), 3);
            var peerInverse = peerWrite.CreateInverse(peerActor, peerReceipt, Guid.NewGuid());
            var peerInversePrepared = SqlWriteExecutor.Prepare(peerInverse.Intent, peerInverse);
            var peerInverseReceipt = SqlWriteExecutor.ExecutePrepared(fixture.Connection, peerInversePrepared);
            VerifyReceipt((peerInversePrepared, peerInverseReceipt), peerActor, foreignArticle, foreignDesired, oldPeer);
            WaitPublishedAfter(ownRestored.Cursor, foreignArticle, oldPeer, null, "843 peer native own-session inverse");
            var final = ReadNative(fixture, doc);
            NativeEquals(baseline, final, 4);
            Need(Matches(final, Published()) && Published().Read.Totals.SameTotals(owner.Read.Totals),
                "843 complete exact native and canonical restoration failed");
            Console.WriteLine("ACCEPT843_PEER_INVERSE native_exact=true original_restored=true journal=4");

            Need(parentFull && replacedParent && replacedCells && visible && oracle,
                "843 foreign parent full fallback proof RED (confirmed inverses restored)");
            Console.WriteLine("ACCEPT843_FOREIGN_OWN_WINDOW_PASS actual prior peer event in own complete window, " +
                "genuine full parent read, retained peer postimage, own toolbar and peer native inverses; " +
                "one isolated WPF client; no unknown-COMMIT or replay claim");
            return;
        }

        long journal = 0;
        bool allExact = true;
        foreach (var article in Expenses)
        {
            string key = SqlTotalsArticlePolicy.ExpenseLine(article)!;
            var before = ReadNative(fixture, doc);
            NativeEquals(baseline, before, journal);
            var starting = Published();
            Need(Matches(before, starting) && History().Length == 0, "own edit did not start at a complete native publication");
            var original = before.Original.Value(article);
            before.Original.RequireEditable([article]);
            var row = grid.Items.OfType<EstimateView.TotalsRow>().Single(r => r.Key == key && r.Kind == "line");
            Need(row.CanEdit("cost") && starting.Read.Totals.MatchesShownArticle(key, "cost", original),
                "exact native cost editor unavailable " + article);
            decimal value = Money.FromDouble((double)original.Value!) + 1.25m;
            var desired = SqlWriteValue.From((double)value);
            var expected = starting.Read.Totals.PreviewLine(key, "cost", value);
            var editor = ScopedEnterHarness.Begin(grid, row, col);
            Need(editor is not null, "actual cost editor refused " + article);
            editor!.Text = value.ToString(CultureInfo.CurrentCulture);
            var traceBefore = ReadTrace(trace);
            var watch = Stopwatch.StartNew();
            ScopedEnterHarness.Enter(grid);
            double enter = watch.Elapsed.TotalMilliseconds;
            WaitPublishedAfter(before.Cursor, article, desired, 1, "confirmed publication " + article);
            watch.Stop();
            var traceAfter = ReadTrace(trace); // stop production interval before direct native oracle
            var applied = Published();
            var after = ReadNative(fixture, doc);
            NativeEquals(before, after, ++journal, article, desired);
            VerifyReceipt(History().Single(), session, article, original, desired);
            Need(Matches(after, applied), "terminal published article disagrees with native exact receipt");
            bool visible = grid.Items.OfType<EstimateView.TotalsRow>().Single(r => r.Key == key && r.Kind == "line").CostDisplay ==
                ExpectedDisplay(desired) && applied.Read.Totals.SameTotals(expected) &&
                view.TotalsTileCostValue.Text == Money.Format(expected.ArticleSubtotals().Cost) &&
                view.TotalsTileSellValue.Text == Money.Format(expected.ArticleSubtotals().Sell);
            bool unchangedLines = RetainsUnchangedLines(starting, applied, key);
            bool sparse = unchangedLines && traceAfter.NoFullReadSince(traceBefore);
            bool parentRetained = ReferenceEquals(starting.Parent, applied.Parent) && ReferenceEquals(starting.Cells, applied.Cells);

            // A failed sparse/display/full-oracle proof is recorded, but only
            // after exact native ACK/own history may we restore using real Undo.
            bool oracle;
            try { oracle = FullOracle(after, applied, article.ToString()); }
            catch (Exception ex) { oracle = false; Console.WriteLine($"ACCEPT813_ORACLE_REFUSED article={article} error_type={ex.GetType().Name}"); }
            Console.WriteLine($"ACCEPT813_FIELD article={article} receipt_exact=true terminal_visible={visible} " +
                $"unchanged_lines_retained={unchangedLines} no_full_production_read={sparse} parent_refs_retained={parentRetained} " +
                $"oracle_exact={oracle} enter_ms={enter:F2} settle_ms={watch.Elapsed.TotalMilliseconds:F2}");
            allExact &= visible && sparse && oracle;
            Need(undo.IsVisible && undo.IsEnabled && History().Length == 1 && History(false).Length == 0 &&
                Published().Read.Cursor.IsSameCompletedCheckpoint(after.Cursor), "real own inverse unavailable or context changed");
            NativeEquals(after, ReadNative(fixture, doc), after.Journal);
            undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitPublishedAfter(after.Cursor, article, original, 0, "actual native Undo " + article);
            var restored = ReadNative(fixture, doc);
            NativeEquals(baseline, restored, ++journal);
            VerifyReceipt(History(false).Single(), session, article, desired, original);
            Need(Matches(restored, Published()) &&
                initial.Read.Totals.SameTotals(Published().Read.Totals), "own inverse failed exact canonical restoration");
            Console.WriteLine($"ACCEPT813_UNDO article={article} actual_click=true native_exact=true journal={journal}");
        }

        Need(journal == 10, "five writes and five own inverse receipts required");

        // A genuine foreign session with a native adapter, not another WPF
        // client. This is an idle foreign-event/full-reader observation. It is
        // intentionally NOT proof of a foreign event inside an own ACK window.
        var peerSession = Guid.NewGuid();
        Need(peerSession != session, "distinct native peer session required");
        var peerArticle = SqlTotalsArticle.ReserveCost;
        var peerBefore = ReadNative(fixture, doc);
        NativeEquals(baseline, peerBefore, journal);
        var peerStart = Published();
        Need(Matches(peerBefore, peerStart), "peer requires exact published prior checkpoint");
        peerBefore.Original.RequireEditable([peerArticle]);
        decimal peerAmount = Money.FromDouble((double)peerBefore.Original.Value(peerArticle).Value!) + 2.5m;
        SqlWriteValue peerDesired = SqlWriteValue.From((double)peerAmount);
        var peerTrace = ReadTrace(trace);
        var peer = SqlTotalsArticleCommand.CreateOwnedSchema32(fixture.Nonce, peerBefore.Original, Guid.NewGuid(), peerSession,
            new Dictionary<SqlTotalsArticle, decimal?> { [peerArticle] = peerAmount });
        var prepared = SqlWriteExecutor.Prepare(peer.Intent, peer);
        var peerResult = SqlWriteExecutor.ExecutePrepared(fixture.Connection, prepared);
        VerifyReceipt((prepared, peerResult), peerSession, peerArticle, peerBefore.Original.Value(peerArticle), peerDesired);
        // No retries or synthetic poll/owner state. The mounted owner must
        // consume the real foreign change on its usual idle path.
        WaitPublishedAfter(peerBefore.Cursor, peerArticle, peerDesired, null, "actual native foreign event");
        bool foreignFull = !ReadTrace(trace).NoFullReadSince(peerTrace);
        var peerAfter = ReadNative(fixture, doc);
        NativeEquals(peerBefore, peerAfter, ++journal, peerArticle, peerDesired);
        Need(Matches(peerAfter, Published()), "actual owner did not display foreign native postimage");
        bool peerOracle;
        try { peerOracle = FullOracle(peerAfter, Published(), "foreign_idle"); }
        catch (Exception ex) { peerOracle = false; Console.WriteLine($"ACCEPT813_FOREIGN_ORACLE_REFUSED error_type={ex.GetType().Name}"); }
        NativeEquals(peerAfter, ReadNative(fixture, doc), peerAfter.Journal);

        var inverse = peer.CreateInverse(peerSession, peerResult, Guid.NewGuid());
        var inversePrepared = SqlWriteExecutor.Prepare(inverse.Intent, inverse);
        var inverseResult = SqlWriteExecutor.ExecutePrepared(fixture.Connection, inversePrepared);
        VerifyReceipt((inversePrepared, inverseResult), peerSession, peerArticle, peerDesired, peerBefore.Original.Value(peerArticle));
        WaitPublishedAfter(peerAfter.Cursor, peerArticle, peerBefore.Original.Value(peerArticle), null, "actual foreign adapter inverse");
        var peerRestored = ReadNative(fixture, doc);
        NativeEquals(baseline, peerRestored, ++journal);
        Need(Matches(peerRestored, Published()) && initial.Read.Totals.SameTotals(Published().Read.Totals),
            "foreign own-session inverse did not restore full native owner");
        Console.WriteLine($"ACCEPT813_FOREIGN_IDLE distinct_native_session=true second_wpf=false actual_full_trace={foreignFull} independent_full_oracle={peerOracle} native_inverse_exact=true journal={journal}");

        Need(allExact && foreignFull && peerOracle && journal == 12, "one or more measured positive/full/foreign observations failed (known exact own inverses completed)");
        Console.WriteLine("ACCEPT813_NARROW_PASS five real WPF cost fields, five real own Undo, independent canonical full calculation, " +
            "native idle peer event/inverse; no claim of overlapping foreign ACK, unknown COMMIT, or separate 843 acceptance");
    }
}
