using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace GmcSmeta.App;

/// <summary>One UI for explicit sort choices, keeping each projection's sort keys
/// and re-sort behavior in its adapter. Never invokes a hidden/stale tab.</summary>
internal static class GridSortMenu
{
    internal static void Show(Button owner, IReadOnlyList<(string Key, string Title)> choices,
        string current, string resetKey, Func<bool> isCurrent, Action<string> apply, bool frozenOrder = false,
        Action<ContextMenu>? additionalCommands = null)
    {
        if (!CanInvoke(owner, isCurrent)) return;
        var menu = new ContextMenu { PlacementTarget = owner, Placement = PlacementMode.Bottom };
        menu.Items.Add(new MenuItem { Header = "Как сортировать", IsEnabled = false });
        void Select(string key)
        {
            if (CanInvoke(owner, isCurrent)) apply(key);
        }
        AddChoices(menu, choices, current, Select);
        menu.Items.Add(new Separator());
        var reset = new MenuItem { Header = "Сбросить сортировку" };
        reset.Click += (_, _) => Select(resetKey);
        menu.Items.Add(reset);
        additionalCommands?.Invoke(menu);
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

    internal static void ShowGrouping(Button owner, IReadOnlyList<(string Key, string Title)> choices,
        string current, Func<bool> isCurrent, Action<string> apply,
        Action? reset = null, Action? collapse = null, Action? expand = null, bool nameWrap = false)
    {
        if (!CanInvoke(owner, isCurrent)) return;
        var menu = new ContextMenu { PlacementTarget = owner, Placement = PlacementMode.Bottom };
        menu.Items.Add(new MenuItem { Header = "Как группировать", IsEnabled = false });
        AddChoices(menu, choices, current, key =>
        {
            if (CanInvoke(owner, isCurrent)) apply(key);
        });
        void AddCommand(string title, string glyph, Action action)
        {
            var item = ContextMenuIcons.Create(title, glyph);
            item.Click += (_, _) =>
            {
                if (CanInvoke(owner, isCurrent)) action();
            };
            menu.Items.Add(item);
        }
        if (reset is not null)
        {
            menu.Items.Add(new Separator());
            AddCommand("Вернуть как в КП", "X", reset);
        }
        if (collapse is not null || expand is not null)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Header = "Свёрнутые строки", IsEnabled = false });
            if (collapse is not null)
                AddCommand("Свернуть все вложенные строки (м², комплектующие)", "Outdent", collapse);
            if (expand is not null)
                AddCommand("Развернуть всё", "Indent", expand);
        }
        if (nameWrap || collapse is not null || expand is not null)
            NameWrapPreference.AddMenuItem(menu, () => CanInvoke(owner, isCurrent));
        menu.IsOpen = true;
    }

    private static void AddChoices(ContextMenu menu, IReadOnlyList<(string Key, string Title)> choices,
        string current, Action<string> select)
    {
        foreach (var (key, title) in choices)
        {
            var item = new MenuItem { Header = title, IsCheckable = true, IsChecked = current == key };
            item.Click += (_, _) => select(key);
            menu.Items.Add(item);
        }
    }

    private static bool CanInvoke(Button owner, Func<bool> isCurrent) =>
        owner.IsLoaded && owner.IsVisible && owner.IsEnabled && isCurrent();
}
