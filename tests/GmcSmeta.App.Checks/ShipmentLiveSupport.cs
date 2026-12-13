using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GmcSmeta.App;
using Microsoft.Data.SqlClient;

/// <summary>Shared pieces of the live shipment acceptance (PERF-027/028).</summary>
internal static class ShipmentLiveSupport
{
    internal const string LoadingStatus = "Загрузка ведомости из SQL Server…";
    private const int TimerMs = 10;
    private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static T Named<T>(ShipmentsPane pane, string name) where T : class =>
        pane.FindName(name) as T ?? throw new InvalidOperationException("ShipmentsPane." + name + " was not found.");

    internal static bool Building(ShipmentsPane pane) => Field<bool>(pane, "_building");
    internal static object? ObjectSnapshot(ShipmentsPane pane) => Field<object?>(pane, "_objectSnapshot");
    internal static ShipmentPreviewRow[] Rows(ShipmentsPane pane) =>
        Field<ObservableCollection<ShipmentPreviewRow>>(pane, "_rows").ToArray();

    private static T Field<T>(ShipmentsPane pane, string name) =>
        (T)(typeof(ShipmentsPane).GetField(name, Private)
            ?? throw new InvalidOperationException("ShipmentsPane." + name + " was renamed.")).GetValue(pane)!;

    /// <summary>Input-priority timer: the longest gap between ticks is the UI stall.</summary>
    internal sealed class Heartbeat : IDisposable
    {
        private readonly DispatcherTimer _timer;
        private long _last = Stopwatch.GetTimestamp();
        internal double MaxStallMs { get; private set; }
        internal int Ticks { get; private set; }

        internal Heartbeat()
        {
            _timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(TimerMs) };
            _timer.Tick += (_, _) =>
            {
                var now = Stopwatch.GetTimestamp();
                MaxStallMs = Math.Max(MaxStallMs,
                    Math.Max(0, Stopwatch.GetElapsedTime(_last, now).TotalMilliseconds - TimerMs));
                _last = now;
                Ticks++;
            };
            _timer.Start();
        }

        internal void Reset()
        {
            _last = Stopwatch.GetTimestamp();
            MaxStallMs = 0;
            Ticks = 0;
        }

        public void Dispose() => _timer.Stop();
    }

    /// <summary>
    /// Holds an exclusive lock on dbo.shipments, so the pane's first object read
    /// waits on the server while the UI thread stays free. The caller releases
    /// the lock; the safety deadline releases it if the caller did not.
    /// </summary>
    internal sealed class SqlDelay : IDisposable
    {
        private readonly ManualResetEventSlim _acquired = new();
        private readonly ManualResetEventSlim _release = new();
        private readonly Task _worker;

        /// <param name="table">The table whose first read must wait; a name, never user input.</param>
        internal SqlDelay(string connection, string table = "dbo.shipments")
        {
            Require(table.Length is > 0 and < 64 &&
                table.All(c => char.IsLetterOrDigit(c) || c is '_' or '.' or '[' or ']'), "Not a table name: " + table);
            _worker = Task.Run(() =>
            {
                using var conn = new SqlConnection(connection);
                conn.Open();
                using var tx = conn.BeginTransaction();
                using (var cmd = new SqlCommand(
                    "SELECT TOP(1) 1 FROM " + table + " WITH (TABLOCKX, HOLDLOCK)", conn, tx))
                    cmd.ExecuteScalar();
                _acquired.Set();
                _release.Wait(TimeSpan.FromSeconds(30));
                tx.Rollback();
            });
        }

        internal void WaitAcquired() => Require(_acquired.Wait(TimeSpan.FromSeconds(10)),
            "The shipments lock was not acquired.");

        internal void Release() => _release.Set();

        public void Dispose()
        {
            _release.Set();
            if (!_worker.Wait(TimeSpan.FromSeconds(15))) return;
            _acquired.Dispose();
            _release.Dispose();
        }
    }

    internal sealed class PaneHost : IDisposable
    {
        private bool _loadedOnce;
        internal PaneHost(string connection, long objectId, string title)
        {
            Connection = connection;
            Pane = new ShipmentsPane(connection, checked((int)objectId), title);
            Window = new Window
            {
                Width = 1366, Height = 820, ShowInTaskbar = false, ShowActivated = false,
                WindowStyle = WindowStyle.None, WindowStartupLocation = WindowStartupLocation.Manual,
                Left = 0, Top = 0, Background = Brushes.White, Content = Pane,
            };
            Pane.Loaded += OnLoaded;
        }

        internal string Connection { get; }
        internal ShipmentsPane Pane { get; }
        internal Window Window { get; }

        // Loaded can be raised inside a window message, where a thrown exception
        // kills the process. The handler only records what it saw for the main flow.
        internal string? LoadingProblem { get; private set; } = "The pane was never loaded.";

        private void OnLoaded(object sender, RoutedEventArgs args)
        {
            if (_loadedOnce) return;
            _loadedOnce = true;
            LoadingProblem = !Building(Pane) ? "PERF-027: Loaded must start a background read."
                : Pane.IsEnabled ? "PERF-027: Loaded must disable the pane until the snapshot is published."
                : Named<TextBlock>(Pane, "FooterText").Text != LoadingStatus
                    ? "PERF-027: the loading status must be shown before SQL answers."
                    : null;
        }

        internal void Flush()
        {
            Window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Window.UpdateLayout();
            Window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }

        public void Dispose()
        {
            Window.Content = null;
            Window.Close();
        }
    }

    /// <summary>Counts how often a complete snapshot is bound to the lines grid.</summary>
    internal sealed class PublishCounter : IDisposable
    {
        private readonly DataGrid _grid;
        private readonly DependencyPropertyDescriptor _descriptor =
            DependencyPropertyDescriptor.FromProperty(ItemsControl.ItemsSourceProperty, typeof(DataGrid));
        internal int Count { get; private set; }

        internal PublishCounter(DataGrid grid)
        {
            _grid = grid;
            _descriptor.AddValueChanged(grid, Changed);
        }

        private void Changed(object? sender, EventArgs e) => Count++;

        public void Dispose() => _descriptor.RemoveValueChanged(_grid, Changed);
    }

    internal sealed record Step(string Name, double WallMs, double UiStallMs, int Heartbeats, int Commands,
        double SqlMs, int SlowestCommandMs, int UiThreadCommands, int FailedCommands,
        IReadOnlyDictionary<string, int> Reads, IReadOnlyDictionary<string, double> ReadMs);

    internal static Step Measure(this ShipmentLiveSqlCounter sql, string name, long started,
        Heartbeat heartbeat, int uiThread)
    {
        var samples = sql.Take(name);
        return new Step(name, Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            heartbeat.MaxStallMs, heartbeat.Ticks, samples.Length, samples.Sum(s => s.Ms),
            (int)Math.Ceiling(samples.Select(s => s.Ms).DefaultIfEmpty(0).Max()),
            samples.Count(s => s.Thread == uiThread), samples.Count(s => s.Failed),
            samples.GroupBy(s => s.Read).ToDictionary(g => g.Key, g => g.Count()),
            samples.GroupBy(s => s.Read).ToDictionary(g => g.Key, g => g.Sum(s => s.Ms)));
    }

    internal static (double P50, double P95, double P99) Percentiles(IReadOnlyList<double> values)
    {
        var sorted = values.Order().ToArray();
        double At(double p) => sorted[Math.Clamp((int)Math.Ceiling(sorted.Length * p) - 1, 0, sorted.Length - 1)];
        return (At(.5), At(.95), At(.99));
    }

    internal sealed class Report
    {
        private readonly StringBuilder _lines = new("step,metric,value\n");
        internal void Add(string step, string metric, string value) =>
            _lines.Append(step).Append(',').Append(metric).Append(',').Append(value).Append('\n');
        internal void Add(string step, string metric, double value) =>
            Add(step, metric, value.ToString("F2", CultureInfo.InvariantCulture));
        internal void Save(string path) => File.WriteAllText(path, _lines.ToString());
    }

    internal static void Render(FrameworkElement root, string path)
    {
        var bitmap = new RenderTargetBitmap(Math.Max(1, (int)Math.Ceiling(root.ActualWidth)),
            Math.Max(1, (int)Math.Ceiling(root.ActualHeight)), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
        Require(new FileInfo(path).Length > 2000, "The rendered pane is empty: " + path);
    }

    /// <summary>Phase marks of one prefix this process wrote to the startup trace, by name.</summary>
    internal static Dictionary<string, int> ShipmentMarks(string prefix = "shipment_")
    {
        var counts = new Dictionary<string, int>();
        var directory = Environment.GetEnvironmentVariable("GMC_SMETA_STARTUP_TRACE_DIR");
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return counts;
        foreach (var file in Directory.GetFiles(directory, $"startup-{Environment.ProcessId}-*.csv"))
            foreach (var line in File.ReadLines(file).Skip(1))
            {
                var phase = line.Split(',')[2];
                if (phase.StartsWith(prefix, StringComparison.Ordinal))
                    counts[phase] = counts.GetValueOrDefault(phase) + 1;
            }
        return counts;
    }

    internal static int Delta(Dictionary<string, int> before, Dictionary<string, int> after, string phase) =>
        after.GetValueOrDefault(phase) - before.GetValueOrDefault(phase);

    internal static decimal Number(string text) => text == "" ? 0m :
        decimal.Parse(text, NumberStyles.Number, CultureInfo.CurrentCulture);

    internal static int VisualElements(DependencyObject root)
    {
        var count = 1;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) count += VisualElements(VisualTreeHelper.GetChild(root, i));
        return count;
    }

    internal static int RealizedRows(DataGrid grid)
    {
        var realized = 0;
        for (var i = 0; i < grid.Items.Count && grid.ItemContainerGenerator.ContainerFromIndex(i) is not null; i++) realized++;
        return realized;
    }

    internal static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
