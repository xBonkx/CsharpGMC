using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace GmcSmeta.App;

/// <summary>
/// Explicit, local snapshot of already-realized WPF DataGrid containers.
/// Never enumerates model items, reads captions/cell values, or forces layout.
/// </summary>
internal static class PerformanceLayoutSnapshot
{
    internal const int MaxNodes = 25_000;
    internal const int MaxGrids = 16;

    internal enum Limit { None, Nodes, Grids }

    internal sealed record GridMetrics(int Number, int VisualNodes, int RealizedRows, int RealizedCells,
        double WidthDip, double HeightDip, double DpiX, double DpiY, bool RowVirtualization,
        bool ColumnVirtualization, double? ViewportWidth, double? ViewportHeight, bool? LogicalScroll);

    internal sealed record Result(IReadOnlyList<GridMetrics> Grids, int VisitedNodes, Limit ReachedLimit)
    {
        internal bool Complete => ReachedLimit == Limit.None;

        internal string ToReport()
        {
            var text = new StringBuilder("Снимок производительности таблиц\n");
            text.AppendLine("Только уже созданные визуальные контейнеры, а не все позиции сметы.");
            text.AppendLine("Названия, значения ячеек и данные базы не считываются; снимок не записывается в журнал.");
            text.AppendLine(FormattableString.Invariant($"Посещено визуальных узлов: {VisitedNodes}; таблиц: {Grids.Count}."));
            text.AppendLine(ReachedLimit switch
            {
                Limit.Nodes => "Неполный снимок: достигнут лимит визуальных узлов. Числа могут быть неполными.",
                Limit.Grids => "Неполный снимок: достигнут лимит таблиц. Числа могут быть неполными.",
                _ => "Обход завершён."
            });
            if (Grids.Count == 0)
                text.AppendLine(Complete ? "В основном окне нет видимых таблиц." : "До лимита видимые таблицы не найдены.");

            foreach (var grid in Grids)
            {
                text.AppendLine();
                text.AppendLine(FormattableString.Invariant($"Таблица {grid.Number}"));
                text.AppendLine(FormattableString.Invariant(
                    $"Создано строк: {grid.RealizedRows}; ячеек: {grid.RealizedCells}; визуальных узлов: {grid.VisualNodes}."));
                text.AppendLine(FormattableString.Invariant(
                    $"Размер таблицы: {grid.WidthDip:F1} × {grid.HeightDip:F1} DIP; DPI: {grid.DpiX:F1} × {grid.DpiY:F1}."));
                if (grid.ViewportWidth is double width && grid.ViewportHeight is double height)
                {
                    var units = grid.LogicalScroll == true ? "ед. ScrollViewer (логическая прокрутка возможна)" : "DIP";
                    text.AppendLine(FormattableString.Invariant($"Область прокрутки: {width:F1} × {height:F1} {units}."));
                }
                else
                    text.AppendLine("Область прокрутки: не определена по текущему шаблону.");
                text.AppendLine($"Флаги виртуализации: строки — {YesNo(grid.RowVirtualization)}, столбцы — {YesNo(grid.ColumnVirtualization)}.");
            }
            return text.ToString();
        }

        private static string YesNo(bool value) => value ? "да" : "нет";
    }

    private sealed class Counter
    {
        private readonly DataGrid _owner;
        private readonly DpiScale _dpi;
        private readonly double _width, _height;
        private readonly bool _rowsVirtual, _columnsVirtual;
        private int _nodes, _rows, _cells;
        private double? _viewportWidth, _viewportHeight;
        private bool? _logicalScroll;

        internal Counter(DataGrid owner)
        {
            _owner = owner;
            _dpi = VisualTreeHelper.GetDpi(owner);
            _width = owner.ActualWidth;
            _height = owner.ActualHeight;
            _rowsVirtual = owner.EnableRowVirtualization;
            _columnsVirtual = owner.EnableColumnVirtualization;
        }

        internal void Visit(DependencyObject node)
        {
            _nodes++;
            if (node is DataGridRow) _rows++;
            if (node is DataGridCell) _cells++;
            // A cell editor can contain its own ScrollViewer. Only the grid's
            // already-realized template viewer describes the table viewport.
            if (!_logicalScroll.HasValue && node is ScrollViewer viewer && ReferenceEquals(viewer.TemplatedParent, _owner))
            {
                _viewportWidth = viewer.ViewportWidth;
                _viewportHeight = viewer.ViewportHeight;
                _logicalScroll = viewer.CanContentScroll;
            }
        }

        internal GridMetrics Freeze(int number) => new(number, _nodes, _rows, _cells, _width, _height,
            _dpi.PixelsPerInchX, _dpi.PixelsPerInchY, _rowsVirtual, _columnsVirtual,
            _viewportWidth, _viewportHeight, _logicalScroll);
    }

    // Only one next-child cursor per ancestor: even a nonvirtualized panel
    // with an enormous child count cannot fill the stack in one operation.
    private readonly record struct Frame(DependencyObject Parent, int NextChild, int ChildCount, int GridIndex);

    internal static Result Capture(Visual root, int nodeLimit = MaxNodes, int gridLimit = MaxGrids)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (nodeLimit < 1 || nodeLimit > MaxNodes) throw new ArgumentOutOfRangeException(nameof(nodeLimit));
        if (gridLimit < 1 || gridLimit > MaxGrids) throw new ArgumentOutOfRangeException(nameof(gridLimit));
        root.Dispatcher.VerifyAccess();

        var counters = new List<Counter>();
        var ancestors = new Stack<Frame>();
        DependencyObject? node = root;
        int gridIndex = -1, visited = 0;
        var limit = Limit.None;
        while (node is not null)
        {
            if (visited == nodeLimit) { limit = Limit.Nodes; break; }
            visited++;

            // Outside a table, ignore hidden tab/page trees. Inside a visible
            // table, include cached/collapsed realized containers as well.
            // Nested visible tables receive their own counters, never their parent's.
            bool descend = true;
            if (node is DataGrid grid)
            {
                if (!grid.IsVisible) descend = false;
                else
                {
                    if (counters.Count == gridLimit) { limit = Limit.Grids; break; }
                    gridIndex = counters.Count;
                    counters.Add(new Counter(grid));
                }
            }
            else if (gridIndex < 0 && node is UIElement element && !element.IsVisible)
                descend = false;

            if (descend)
            {
                if (gridIndex >= 0) counters[gridIndex].Visit(node);
                var children = VisualTreeHelper.GetChildrenCount(node);
                if (children > 0)
                {
                    ancestors.Push(new Frame(node, 1, children, gridIndex));
                    node = VisualTreeHelper.GetChild(node, 0);
                    continue;
                }
            }

            node = null;
            while (ancestors.TryPop(out var parent))
            {
                if (parent.NextChild >= parent.ChildCount) continue;
                ancestors.Push(parent with { NextChild = parent.NextChild + 1 });
                node = VisualTreeHelper.GetChild(parent.Parent, parent.NextChild);
                gridIndex = parent.GridIndex;
                break;
            }
        }

        // Do not keep a window, control, item or visual alive after the click.
        var metrics = new GridMetrics[counters.Count];
        for (var i = 0; i < metrics.Length; i++) metrics[i] = counters[i].Freeze(i + 1);
        return new Result(metrics, visited, limit);
    }
}
