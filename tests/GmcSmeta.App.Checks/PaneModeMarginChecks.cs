using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using Microsoft.Data.SqlClient;

/// <summary>
/// SPACE-05 acceptance: the same live pane is reused embedded and inside a
/// standalone compatibility window, and only the host owns the outer margin.
///
/// The pane root Grid resolves its margin through a DynamicResource key
/// (LayoutCostPaneMargin / LayoutProcurementPaneMargin / LayoutShipmentsPaneMargin).
/// Embedded hosts get the shared LayoutMetrics value (24,6,24,14); the three
/// standalone windows override the same key locally to the dialog margin
/// (22,18,22,16). Because the lookup is dynamic the override reaches the pane,
/// and the pane itself never adds a second inset.
///
/// The compiled panes are constructed with a throwaway connection string and
/// measured offline in a Border; no Loaded event fires, so no SQL is opened.
/// </summary>
internal static class PaneModeMarginChecks
{
    private static readonly Thickness EmbeddedMargin = new(24, 6, 24, 14);
    private static readonly Thickness StandaloneMargin = new(22, 18, 22, 16);
    private const double HostWidth = 900;
    private const double HostHeight = 640;
    private const double Tolerance = 0.6;

    internal static void Run(string? outputDirectory = null, bool writeEvidence = true)
    {
        var output = Path.GetFullPath(outputDirectory ?? Path.Combine("outputs", "space05"));
        if (writeEvidence) Directory.CreateDirectory(output);
        var report = new List<string>
        {
            "mode\tpane\tresourceKey\texpected\tresolved\trootMargin\trootWidth\trootHeight",
        };

        var connection = new SqlConnectionStringBuilder
        {
            DataSource = ".",
            InitialCatalog = "GmcSmetaPilot_E2E_Space05",
            IntegratedSecurity = true,
            TrustServerCertificate = true,
        }.ConnectionString;

        foreach (var spec in Specs(connection))
        {
            // Embedded: the pane is taken straight from the shared control, the
            // host adds no local override, so it must see the embedded default.
            var pane = spec.CreatePane();
            var embeddedRoot = RootGrid(pane, spec.Key);
            var embeddedResolved = (Thickness)embeddedRoot.FindResource(spec.Key);
            Require(embeddedResolved == EmbeddedMargin,
                $"embedded/{spec.Pane}: {spec.Key} resolved to {embeddedResolved}, expected {EmbeddedMargin}.");

            var embeddedHost = new Border { Child = pane };
            try
            {
                Layout(embeddedHost);
                MeasuredMargin(embeddedHost, embeddedRoot, embeddedResolved);
                report.Add(Row("embedded", spec.Pane, spec.Key, EmbeddedMargin,
                    embeddedResolved, embeddedRoot.Margin, embeddedRoot.ActualWidth, embeddedRoot.ActualHeight));
            }
            finally
            {
                embeddedHost.Child = null;
            }

            // Standalone: the real compatibility window owns the override. Prove
            // the pane inside that window resolves the dialog margin from the
            // Window.Resources dictionary, without showing the window.
            var window = spec.CreateWindow();
            try
            {
                var host = window.Content as ContentControl
                    ?? throw new InvalidOperationException($"{spec.Pane}: standalone host is not a ContentControl.");
                var paneInWindow = host.Content as UserControl
                    ?? throw new InvalidOperationException($"{spec.Pane}: standalone host has no pane content.");
                var standaloneRoot = RootGrid(paneInWindow, spec.Key);
                var standaloneResolved = (Thickness)standaloneRoot.FindResource(spec.Key);
                Require(standaloneResolved == StandaloneMargin,
                    $"standalone/{spec.Pane}: {spec.Key} resolved to {standaloneResolved}, expected {StandaloneMargin} " +
                    "from Window.Resources.");
                Require(window.Resources.Contains(spec.Key),
                    $"standalone/{spec.Pane}: Window.Resources does not override {spec.Key}.");
                Require((Thickness)window.Resources[spec.Key] == StandaloneMargin,
                    $"standalone/{spec.Pane}: Window.Resources {spec.Key} is {window.Resources[spec.Key]}, " +
                    $"expected {StandaloneMargin}.");

                // Measure offline with the window's own override copied onto a
                // plain host, so the dynamic key resolves without a live window.
                var measuredPane = spec.CreatePane();
                var measuredHost = new Border { Child = measuredPane };
                measuredHost.Resources[spec.Key] = window.Resources[spec.Key];
                try
                {
                    Layout(measuredHost);
                    var measuredRoot = RootGrid(measuredPane, spec.Key);
                    MeasuredMargin(measuredHost, measuredRoot, StandaloneMargin);
                    report.Add(Row("standalone", spec.Pane, spec.Key, StandaloneMargin,
                        standaloneResolved, measuredRoot.Margin,
                        measuredRoot.ActualWidth, measuredRoot.ActualHeight));
                }
                finally
                {
                    measuredHost.Child = null;
                }
            }
            finally
            {
                window.Content = null;
            }
        }

        if (writeEvidence)
            File.WriteAllLines(Path.Combine(output, "space05-pane-margins.txt"), report);

        Console.WriteLine("PASS SPACE-05 pane mode: shared panes resolve the embedded margin {0} from LayoutMetrics, " +
            "the standalone cost/procurement/shipments windows override the same key to {1}, and the pane root " +
            "consumes it exactly once at 900x640 DIP.", EmbeddedMargin, StandaloneMargin);
        if (writeEvidence) Console.WriteLine("SPACE-05 evidence: " + output);
    }

    private static IEnumerable<PaneSpec> Specs(string connection) =>
    [
        new("cost", "LayoutCostPaneMargin",
            () => new CostSummaryPane(connection, 1, "SPACE-05", readOnly: true),
            () => new CostSummaryWindow(connection, 1, "SPACE-05", readOnly: true)),
        new("procurement", "LayoutProcurementPaneMargin",
            () => new ProcurementPane(connection, 1, "SPACE-05"),
            () => new ProcurementWindow(connection, 1, "SPACE-05")),
        new("shipments", "LayoutShipmentsPaneMargin",
            () => new ShipmentsPane(connection, 1, "SPACE-05"),
            () => new ShipmentsWindow(connection, 1, "SPACE-05")),
    ];

    /// <summary>The pane's root Grid is its direct content; it carries the mode-scoped margin.</summary>
    private static Grid RootGrid(UserControl pane, string key)
    {
        var grid = pane.Content as Grid
            ?? throw new InvalidOperationException($"{pane.GetType().Name}: root content is not a Grid.");
        // The DynamicResource key is set as a local resource reference on the root.
        Require(grid.ReadLocalValue(FrameworkElement.MarginProperty) != DependencyProperty.UnsetValue,
            $"{pane.GetType().Name}: root Grid has no local Margin; expected {{DynamicResource {key}}}.");
        return grid;
    }

    /// <summary>Assert the margin is applied once: the root is inset by exactly one copy.</summary>
    private static Thickness MeasuredMargin(Border host, Grid root, Thickness expected)
    {
        var offset = root.TransformToAncestor(host).Transform(new Point(0, 0));
        Require(Math.Abs(offset.X - expected.Left) <= Tolerance,
            $"pane root left inset is {offset.X:0.#} DIP, expected one {expected.Left:0.#}-DIP copy.");
        Require(Math.Abs(offset.Y - expected.Top) <= Tolerance,
            $"pane root top inset is {offset.Y:0.#} DIP, expected one {expected.Top:0.#}-DIP copy.");
        Require(Math.Abs(host.ActualWidth - offset.X - root.ActualWidth - expected.Right) <= Tolerance,
            $"pane root right inset is {host.ActualWidth - offset.X - root.ActualWidth:0.#} DIP, " +
            $"expected one {expected.Right:0.#}-DIP copy.");
        Require(Math.Abs(host.ActualHeight - offset.Y - root.ActualHeight - expected.Bottom) <= Tolerance,
            $"pane root bottom inset is {host.ActualHeight - offset.Y - root.ActualHeight:0.#} DIP, " +
            $"expected one {expected.Bottom:0.#}-DIP copy.");
        Require(root.Margin == expected,
            $"pane root Margin is {root.Margin}, expected {expected}.");
        return root.Margin;
    }

    private static void Layout(Border host)
    {
        for (var pass = 0; pass < 3; pass++)
        {
            host.Measure(new Size(HostWidth, HostHeight));
            host.Arrange(new Rect(0, 0, HostWidth, HostHeight));
            host.UpdateLayout();
        }
    }

    private static string Row(string mode, string pane, string key, Thickness expected,
        Thickness resolved, Thickness rootMargin, double width, double height) =>
        string.Join('\t', mode, pane, key, expected, resolved, rootMargin,
            width.ToString("0.##"), height.ToString("0.##"));

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed record PaneSpec(
        string Pane,
        string Key,
        Func<UserControl> CreatePane,
        Func<Window> CreateWindow);
}
