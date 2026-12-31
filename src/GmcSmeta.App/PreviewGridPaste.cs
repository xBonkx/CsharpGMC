using System.Globalization;
using System.Reflection;
using GmcSmeta.Core;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;

namespace GmcSmeta.App;

/// <summary>Rectangular clipboard paste for detached procurement previews only.
/// No structural row creation, formula evaluation, SQL or partial validation writes.</summary>
internal static class PreviewGridPaste
{
    internal static void Install<T>(DataGrid grid, params string[] editableProperties) where T : class
    {
        grid.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.V || Keyboard.Modifiers != ModifierKeys.Control ||
                Keyboard.FocusedElement is TextBoxBase) return;
            if (GridEditInteraction.TryPasteInEditingCell(grid)) { e.Handled = true; return; }
            e.Handled = true;
            try
            {
                if (!Clipboard.ContainsText()) return;
                if (!TryApply<T>(grid, Clipboard.GetText(), editableProperties, out var error))
                    MessageBox.Show(Window.GetWindow(grid), error, "Вставка диапазона", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                MessageBox.Show(Window.GetWindow(grid), "Буфер обмена занят. Повторите вставку.",
                    "Вставка диапазона", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
    }

    internal static bool TryApply<T>(DataGrid grid, string text, IReadOnlyCollection<string> editableProperties,
        out string error) where T : class
    {
        error = "Выберите начальную ячейку диапазона.";
        if (!GridSelectionScope.IsCurrentVisibleCell(grid, grid.CurrentCell) || grid.IsReadOnly || !grid.IsEnabled ||
            grid.SelectionUnit != DataGridSelectionUnit.Cell) return false;
        if (!TryParse(text, out var values)) { error = "Нужен прямоугольный диапазон до 10 000 ячеек."; return false; }
        var anchor = grid.CurrentCell;
        var source = grid.ItemsSource;
        bool SameView() => ReferenceEquals(grid.ItemsSource, source) && grid.IsEnabled && !grid.IsReadOnly &&
            grid.SelectionUnit == DataGridSelectionUnit.Cell && !GridEditInteraction.HasPendingEdit(grid);
        if (!GridEditInteraction.TryCommitEditor(grid))
        { error = "Сначала исправьте текущую ячейку."; return false; }
        if (!SameView() || !ReferenceEquals(grid.CurrentCell.Item, anchor.Item) ||
            !ReferenceEquals(grid.CurrentCell.Column, anchor.Column) ||
            !GridSelectionScope.IsCurrentVisibleCell(grid, anchor))
        { error = "Начальная ячейка изменилась."; return false; }
        var columns = grid.Columns.Where(c => c.Visibility == Visibility.Visible).OrderBy(c => c.DisplayIndex).ToArray();
        int col = Array.IndexOf(columns, anchor.Column), row = grid.Items.IndexOf(anchor.Item);
        var plannedFields = new Dictionary<T, HashSet<string>>(ReferenceEqualityComparer.Instance);
        // Reflection metadata for this closed DTO type is immutable. Reuse it
        // only within this range; all live row/column/binding checks stay per cell.
        var properties = new Dictionary<string, PropertyInfo>(StringComparer.Ordinal);
        bool Resolve(ClipboardRangePlan.Cell cell, out (T Row, PropertyInfo Property, object? Value) target, out string error)
        {
            target = default;
            error = "Строка не поддерживает вставку.";
            if (grid.Items[cell.Row] is not T item) return false;
            if (columns[cell.Column] is not DataGridTextColumn column || column.IsReadOnly ||
                column.Binding is not Binding binding || binding.Mode is not (BindingMode.Default or BindingMode.TwoWay) ||
                // Direct setters implement the row binding only; a retargeted or
                // converted binding is not equivalent to this raw DTO write.
                binding.Source is not null || !string.IsNullOrEmpty(binding.ElementName) ||
                binding.RelativeSource is not null || binding.Converter is not null ||
                !string.IsNullOrEmpty(binding.XPath) ||
                binding.Path?.Path is not string propertyName || !editableProperties.Contains(propertyName))
            { error = "В диапазоне есть недоступная для редактирования колонка."; return false; }
            if (!properties.TryGetValue(propertyName, out var property))
            {
                property = typeof(T).GetProperty(propertyName);
                if (property?.SetMethod is not { IsPublic: true } || property.GetIndexParameters().Length != 0)
                { error = "Колонка не поддерживает вставку."; return false; }
                properties.Add(propertyName, property);
            }
            var input = cell.Text;
            object? value;
            if (property.PropertyType == typeof(string)) value = input;
            else if (property.PropertyType == typeof(decimal) || property.PropertyType == typeof(decimal?))
            {
                if (input.Trim().Length == 0 && property.PropertyType == typeof(decimal?)) value = null;
                else if (decimal.TryParse(input.Replace(" ", "").Replace("\u00a0", "").Replace("\u202f", "").Replace(',', '.'),
                    NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) &&
                    number >= 0m && number <= GmcSmeta.Core.NumberText.MaxNumber) value = number;
                else { error = $"Некорректное число: строка {cell.Row - row + 1}, колонка {cell.Column - col + 1}."; return false; }
            }
            else { error = "Колонка не поддерживает вставку."; return false; }
            if (!plannedFields.TryGetValue(item, out var seen))
                plannedFields.Add(item, seen = new(StringComparer.Ordinal));
            if (!seen.Add(propertyName))
            {
                error = "Одно поле попало в диапазон дважды. Выберите другой диапазон.";
                return false;
            }
            target = (item, property, value);
            error = "";
            return true;
        }

        // Every target and value is checked before modifying any detached model row.
        if (!ClipboardRangePlan.TryCreate<(T Row, PropertyInfo Property, object? Value)>(
            values, row, col, grid.Items.Count, columns.Length, Resolve, out var targets, out error))
            return false;
        if (!SameView() || !ReferenceEquals(grid.CurrentCell.Item, anchor.Item) ||
            !ReferenceEquals(grid.CurrentCell.Column, anchor.Column) ||
            !GridSelectionScope.IsCurrentVisibleCell(grid, anchor))
        { error = "Начальная ячейка изменилась."; return false; }

        // Only public auto-properties of the three detached preview DTOs are allowed.
        // Setters do not write to storage or invoke application commands.
        var affectedRows = targets.Select(t => t.Row).Distinct<T>(ReferenceEqualityComparer.Instance).ToArray();
        foreach (var target in targets) target.Property.SetValue(target.Row, target.Value);
        grid.Items.Refresh();
        var affectedColumns = columns.Skip(col).Take(values[0].Count);
        var cells = affectedRows.SelectMany(row => affectedColumns.Select(column => new DataGridCellInfo(row, column)));
        GridSelectionScope.ReplaceResolvedCellsAndCurrent(grid, cells, anchor, SameView);
        error = "";
        return true;
    }

    internal static bool TryParse(string text, out List<List<string>> rows) =>
        ClipboardTsv.TryParse(text, out rows);
}
