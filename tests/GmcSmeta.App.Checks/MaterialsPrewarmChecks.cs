using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

/// <summary>
/// The prepared Materials tab is laid out once while hidden: the explicit open keeps the bound rows
/// and their containers and leaves the estimate frame in place. Only a settled scoped estimate
/// schedules the preparation. No SQL: the estimate is a synthetic document and the owned read
/// refuses the imitated binding at fixture admission, before any connection.
/// </summary>
internal static class MaterialsPrewarmChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run()
    {
        A1358FocusWitness.VerifyAdmission();
        using var strictProfile=A1358FocusWitness.EnterPrivateProfile();
        MaterialsCollapsedOpeningChecks.Run();
        Require(EstimateView.MaterialsLoadVisitMatches(7, 7, false, false), "The original visit remains valid");
        Require(EstimateView.MaterialsLoadVisitMatches(7, 8, true, true), "The first visible visit can take over its preparation");
        Require(!EstimateView.MaterialsLoadVisitMatches(7, 8, false, true), "A normal read cannot cross visits");
        Require(!EstimateView.MaterialsLoadVisitMatches(7, 8, true, false), "A hidden visit cannot take over a preparation");
        Require(!EstimateView.MaterialsLoadVisitMatches(7, 9, true, true), "A later visit cannot reuse an old preparation");

        // A shown editor reads and saves its WPF preferences: keep them out of the user profile
        // for this check only; the other checks keep their own settings source.
        var profile = Path.Combine(Path.GetTempPath(), "gmc-materials-prewarm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);
        var previousProfile = EstimateUiSettings.CheckProfileDirectory;
        EstimateUiSettings.CheckProfileDirectory = profile;
        var window = new Window
        {
            Width = 1280, Height = 800, ShowActivated = false, ShowInTaskbar = false,
            Left = -10000, Top = -10000, WindowStartupLocation = WindowStartupLocation.Manual
        };
        try
        {
            var connection = A1358FocusWitness.OfflineConnection();
            var page = new EstimateView(new SqlConnection(connection),
                new DocRow(1, 1, "kp", "КП", "", "", "", "", false, 0, 0, 0, 0), connection);
            MaterialsCheckedOpeningChecks.Run(page);
            SummaryCheckedOpeningChecks.Run(page);
            KpCheckedOpeningChecks.Run(page);
            window.Content = page;
            window.Show();
            Settle(page);
            window.UpdateLayout();

            var type = typeof(EstimateView);
            var panel = (Border)page.FindName("MaterialsPanel");
            var frame = (FrameworkElement)page.FindName("EstimateTablePanel");
            var estimate = (DataGrid)page.FindName("EstimateGrid");
            void Call(string method) => type.GetMethod(method, Private)!.Invoke(page, null);
            var realized = 0;

            MaterialsEarlyNativeOpeningChecks.Run(page, panel);
            if (Environment.GetEnvironmentVariable("GMC_794_COLLAPSED_OPENING") == "1")
            {
                MaterialsEarlyNativeOpeningChecks.RunCollapsedFamily794(page, panel);
                return;
            }
            type.GetMethod("EnsureMaterialsView", Private)!.Invoke(page, null);
            MaterialsTransportPreviewChecks.Run(page);
            var grid = (DataGrid)((EstimateMaterialsPanel)panel.Child).FindName("MaterialsGrid");
            int Rows() => GridViewportOffsets.RealizedRows(grid).Count();
            CostMaterialsPosition Position(long id, long system, long? parent) =>
                new(id, system, parent, "Позиция " + id, "шт", 2, 150.50m, 120m, null, "Север", "", "", false);
            var positions = (from system in Enumerable.Range(1, 4)
                             from index in Enumerable.Range(1, 40)
                             from parent in new long?[] { null, system * 1000L + index }
                             select Position(parent is null ? system * 1000L + index : system * 1000L + 500 + index,
                                 system, parent)).ToArray();
            var systems = Enumerable.Range(1, 4).Select(system => ((long)system, "Система " + system, false, (long?)null)).ToArray();
            type.GetField("_materialsData", Private)!.SetValue(page, new CostMaterialsData(systems, positions, 0m, null, false));
            Call("MaterialsPrepareCache");
            type.GetMethod("MaterialsRebuild", Private)!.Invoke(page, [false,false]);
            var rows = (System.Collections.ObjectModel.ObservableCollection<EstimateView.MaterialsRow>)grid.ItemsSource;
            Require(rows.Count == positions.Length + systems.Length, "The same «как в КП» rows must be bound as at an explicit open");
            Require(panel.Visibility == Visibility.Collapsed && !panel.IsVisible && (realized = Rows()) == 0 && grid.ActualHeight == 0,
                "A collapsed tab must not measure the grid or realize a row");

            // The hidden layout belongs to the estimate tab only.
            page.RetentionCostMode("summary");
            Call("LayoutPreparedMaterials");
            Require(panel.Visibility == Visibility.Collapsed && Rows() == 0, "Another tab must not lay out the Materials rows");
            page.RetentionCostMode("estimate");
            window.UpdateLayout();
            var frameHeight = frame.ActualHeight;
            var estimateHeight = estimate.ActualHeight;

            Call("LayoutPreparedMaterials");
            // This grid has never been visible. Publishing the hidden tab must return
            // without realizing its rows, then ordinary Dispatcher layout warms it.
            Require(panel.Visibility == Visibility.Hidden && !panel.IsVisible && Rows() == 0,
                "Hidden prewarm must not realize rows synchronously");
            Settle(page);
            Require(panel.Visibility == Visibility.Hidden && !panel.IsVisible && grid.ActualHeight > 0,
                "The prepared tab must be laid out but stay hidden");
            Require(frame.IsVisible && estimate.IsVisible && frame.ActualHeight == frameHeight && estimate.ActualHeight == estimateHeight,
                "The hidden tab must not change the estimate frame");
            realized = Rows();
            var hiddenHeight = grid.ActualHeight;
            Require(realized > 0 && realized < rows.Count, $"Only the viewport rows are realized ({Rows()} of {rows.Count})");
            var containers = GridViewportOffsets.RealizedRows(grid).Select(row => (row.Item, Row: row)).ToArray();

            // The explicit open: no read, no rebuild, no new container for the prepared rows.
            page.RetentionCostMode("materials");
            window.UpdateLayout();
            Require(panel.Visibility == Visibility.Visible && panel.IsVisible && !frame.IsVisible,
                "The open must only switch the tab visibility");
            Require(ReferenceEquals(grid.ItemsSource, rows) && grid.Items.Count == rows.Count,
                "The open must keep the prepared rows");
            // The open tab has no estimate tools or footer, so its frame is taller: only the rows
            // of that difference are realized on the click, in the same frame as the rest.
            var opened = Rows();
            Require(opened >= realized && containers.All(pair => ReferenceEquals(grid.ItemContainerGenerator.ContainerFromItem(pair.Item), pair.Row)),
                $"The open must keep the containers realized by the hidden layout (rows {opened} after vs {realized} before; " +
                $"grid height {grid.ActualHeight:0} after vs {hiddenHeight:0} before)");
            page.RetentionCostMode("summary");
            Require(panel.Visibility == Visibility.Collapsed && ReferenceEquals(grid.ItemsSource, rows),
                "Leaving the tab collapses it and keeps the rows bound");
            page.RetentionCostMode("estimate");

            // The preparation gate. A started preparation shows only as its load version: the
            // owned read refuses the imitated binding at fixture admission, before any connection.
            int Version() => (int)type.GetField("_materialsLoadVersion", Private)!.GetValue(page)!;
            bool Flag(string name) => (bool)type.GetField(name, Private)!.GetValue(page)!;
            void SetFlag(string name, bool value) => type.GetField(name, Private)!.SetValue(page, value);
            bool Settled() => !Flag("_refreshing") && !Flag("_reloadAfterAttach") && !Flag("_materialsLoading") &&
                !((EstimateRefreshScheduler)type.GetField("_reloadTimer", Private)!.GetValue(page)!).IsEnabled &&
                type.GetField("_reloadCancellation", Private)!.GetValue(page) is null;
            var document = new EstimateDocument(1, "КП", "", "", "", "", 22m, false, false, "", 0, 0, [], [],
                new ContractTotals(1, "kp", "", 22m, 0m, 0m, 0m, 0m, 0m, 0));
            type.GetField("_estimate", Private)!.SetValue(page, document);
            Program.PumpUntil(Settled, "the editor read without a server to settle");

            var version = Version();
            Call("ScheduleMaterialsPrewarm");
            Settle(page);
            Require(Version() == version, "A legacy editor must not prepare the Materials tab");

            type.GetField("_scopedReadNonce", Private)!.SetValue(page, "0123456789abcdef0123456789abcdef");
            var epoch = Guid.NewGuid();
            void SetCursor(Guid current, int version) =>
                type.GetField("_scopedCursor", Private)!.SetValue(page, new SqlWriteFeedCursor(current, version, 1, 1));
            SetCursor(epoch, 1);
            var gate = type.GetProperty("CanPrewarmMaterials", Private)!;
            Require((bool)gate.GetValue(page)!, "A settled scoped estimate must allow the preparation");

            // A temporary block at idle does not consume the first preparation.
            SetFlag("_serverConflict", true);
            Call("ScheduleMaterialsPrewarm");
            Settle(page);
            Require(Version() == version, "A server conflict must not consume the prewarm");
            SetFlag("_serverConflict", false);

            // The publication tail schedules while its own read is still counted as active.
            SetFlag("_refreshing", true);
            Require(!(bool)gate.GetValue(page)!, "A publishing read must not allow the preparation");
            Call("ScheduleMaterialsPrewarm");
            SetFlag("_refreshing", false);
            Settle(page);
            Require(Version() == version + 1 && Settled(), "The preparation scheduled by a publication must start once the estimate settles");

            version = Version();
            SetCursor(epoch, 2);
            type.GetField("_materialsRevision", Private)!.SetValue(page, "rev-before-edit");
            type.GetField("_serverRevision", Private)!.SetValue(page, "rev-after-edit");
            Call("ScheduleMaterialsPrewarm");
            Call("ScheduleMaterialsPrewarm");
            Require(!Flag("_materialsPrewarmScheduled"), "A new revision in the same epoch must not even schedule a hidden refresh");
            Settle(page);
            Require(Version() == version, "A new revision must not start another hidden read");
            page.RetentionCostMode("materials");
            Settle(page);
            Require(Version() == version + 1, "A visible open still reads fresh Materials after a new revision");

            // A genuinely new epoch can still get its first prewarm, but
            // only while the estimate is visible.
            version = Version();
            SetCursor(Guid.NewGuid(), 1);
            type.GetField("_estimate", Private)!.SetValue(page, null);
            page.RetentionCostMode("summary");
            type.GetField("_estimate", Private)!.SetValue(page, document);
            Call("ScheduleMaterialsPrewarm");
            Settle(page);
            Require(Version() == version, "Another tab must not prepare the Materials rows");
            page.RetentionCostMode("estimate");
            Settle(page);
            Require(Version() == version + 1, "Returning to the estimate can first prewarm a new epoch");

            // The last published foreground snapshot is not fresh after an
            // edit; it still means there is no need to reopen a hidden tab.
            version = Version();
            var alreadyOpened = Guid.NewGuid();
            SetCursor(alreadyOpened, 2);
            type.GetField("_materialsFeedBasis", Private)!.SetValue(page, new SqlWriteFeedCursor(alreadyOpened, 1, 1, 1));
            Call("ScheduleMaterialsPrewarm");
            Require(!Flag("_materialsPrewarmScheduled"), "A foreground snapshot in the current epoch skips hidden scheduling");
            Settle(page);
            Require(Version() == version, "An already opened tab refreshes on its next visible open only");

            Console.WriteLine($"PASS Materials prewarm: hidden layout of {realized} of {rows.Count} rows keeps the estimate frame; " +
                $"the open keeps their containers and realizes {opened - realized} more for its taller frame; " +
                "first preparation survives a blocked idle callback; revised Materials refresh only on open; no SQL");
        }
        finally
        {
            window.Close();
            EstimateUiSettings.CheckProfileDirectory = previousProfile;
            Directory.Delete(profile, recursive: true);
        }
    }

    private static void Settle(FrameworkElement element) => element.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
