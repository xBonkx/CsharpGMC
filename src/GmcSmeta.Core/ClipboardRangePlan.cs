namespace GmcSmeta.Core;

/// <summary>Validates an entire rectangular clipboard range before publishing any write plan.</summary>
public static class ClipboardRangePlan
{
    public readonly record struct Cell(int Row, int Column, string Text);
    public delegate bool ResolveCell<T>(Cell cell, out T target, out string error);

    public static bool TryCreate<T>(IReadOnlyList<IReadOnlyList<string>> values,
        int row, int column, int rowCount, int columnCount, ResolveCell<T> resolve,
        out IReadOnlyList<T> targets, out string error)
    {
        targets = Array.Empty<T>();
        error = "Диапазон выходит за пределы таблицы.";
        if (row < 0 || column < 0 || row >= rowCount || column >= columnCount ||
            values.Count == 0 || values.Count > rowCount - row)
            return false;
        int width = values[0].Count;
        if (width == 0 || width > columnCount - column || values.Any(line => line.Count != width))
            return false;

        var planned = new List<T>();
        for (int y = 0; y < values.Count; y++)
            for (int x = 0; x < width; x++)
            {
                if (!resolve(new Cell(row + y, column + x, values[y][x]), out var target, out error))
                    return false;
                planned.Add(target);
            }
        targets = planned;
        error = "";
        return true;
    }
}
