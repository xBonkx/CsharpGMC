using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace GmcSmeta.App;

/// <summary>One UI for explicit sort choices, keeping each projection's sort keys
/// and re-sort behavior in its adapter. Never invokes a hidden/stale tab.</summary>
internal static class GridSortMenu
{
    internal static void Show(Button owner, IReadOnlyList<(string Key, string Title)> choices,
        string current, string resetKey, Func<bool> isCurrent, Action<string> apply, bool frozenOrder = false)
    {
        if (!CanInvoke(owner, isCurrent)) return;
        var menu = new ContextMenu { PlacementTarget = owner, Placement = PlacementMode.Bottom };
        menu.Items.Add(new MenuItem { Header = "Как сортировать", IsEnabled = false });
        void Select(string key)
        {
            if (CanInvoke(owner, isCurrent)) apply(key);
        }
        foreach (var (key, title) in choices)
        {
            var item = new MenuItem { Header = title, IsCheckable = true, IsChecked = current == key };
            item.Click += (_, _) => Select(key);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var reset = new MenuItem { Header = "Сбросить сортировку" };
        reset.Click += (_, _) => Select(resetKey);
        menu.Items.Add(reset);
        // Only KP/materials freeze sorted ranks. The summary has different
        // ordering semantics and must not advertise frozen positions.
        if (frozenOrder)
            menu.Items.Add(new MenuItem
            {
                Header = "Сортировка — один раз, как в Excel: поправленная строка остаётся на месте. Пересортировать — выбрать сортировку снова",
                IsEnabled = false
            });
        menu.IsOpen = true;
    }

    private static bool CanInvoke(Button owner, Func<bool> isCurrent) =>
        owner.IsLoaded && owner.IsVisible && owner.IsEnabled && isCurrent();
}
