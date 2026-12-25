using System.Collections.ObjectModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

internal static class KsTreeOpeningChecks
{
    internal static void Run()
    {
        foreach (var mode in new[] { "confirm", "cancel", "replace" })
            Check(mode);
    }

    private static void Check(string mode)
    {
        const BindingFlags privateFields = BindingFlags.Instance | BindingFlags.NonPublic;
        var date = new DateTime(2026, 12, 4);
        var acts = Enumerable.Range(1, 2601).Select(i => new SqlServerActs.ActInfo(
            i, i <= 2301 ? $"1.{i}" : $"2.{i}", date.AddDays(-i), null, date.AddDays(-i),
            i == 2601, 1, 100m, 1)).ToArray();
        var scope = new SqlServerKsContractScope.Scope(1, "Тест",
            [new(1, 7, "main", "Тест", "Приложение", null, "", 0, "")], acts) { LegalAgreementId = 7 };
        var full = AllContractActsWindow.TreeRows.Prepare(KsWorkspaceProjection.Build(acts), default);
        using var view = new AllContractActsWindow("", 1, "Синтетика") { CanReadOverview = () => false, CanNavigate = () => true };
        var type = typeof(AllContractActsWindow);
        object? Call(string name, params object?[] args) => type.GetMethod(name, privateFields)!.Invoke(view, args);
        object? Get(string name) => type.GetField(name, privateFields)!.GetValue(view);
        void Set(string name, object value) => type.GetField(name, privateFields)!.SetValue(view, value);
        void Require(bool good, string description)
        {
            if (!good) throw new Exception($"KS tree {mode}: {description}");
        }
        var imageType = type.GetNestedType("OpeningTree", BindingFlags.NonPublic)!;
        var image = Activator.CreateInstance(imageType, privateFields | BindingFlags.Public, null,
            [scope, new SqlWriteFeedCursor(Guid.NewGuid(), 5, 1, 2), full], null)!;
        var host = new Window { Content = view, Width = 350, Height = 410, ShowInTaskbar = false, Left = -20000, Top = -20000 };
        var context = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(view.Dispatcher));
        try
        {
            host.Show();
            host.UpdateLayout();
            Set("_loading", true);
            Call("UpdateSelectedButtons");
            var tree = (TreeView)view.FindName("ActsTree");
            var budget = (int)Call("OpeningTreeBudget")!;
            Require(budget > 4, "actual viewport not measured");
            var active = true;
            var paint = (Task)Call("OfferOpeningTreeAsync", image, (Func<bool>)(() => active), CancellationToken.None)!;
            Require(tree.ItemsSource is ObservableCollection<Ks3GroupVm>, "real tree not staged");
            var source = (ObservableCollection<Ks3GroupVm>)tree.ItemsSource;
            Require(source.Count == 1 && source[0].Acts.Count == budget - 1 &&
                ReferenceEquals(source[0].Acts[0], full.Groups[0].Acts[0]) &&
                source[0].Amount == full.Groups[0].Amount && !paint.IsCompleted &&
                !(bool)type.GetProperty("CanUseTree", privateFields)!.GetValue(view)! && Get("_scope") is null,
                "prefix was not the actual read-only group and viewport children");
            var first = source[0];
            host.UpdateLayout();
            var groupNode = (TreeViewItem)tree.ItemContainerGenerator.ContainerFromItem(first);
            var held = first.Acts[2];
            var node = (TreeViewItem)groupNode.ItemContainerGenerator.ContainerFromItem(held);
            node.IsSelected = true;
            var scroll = GridViewportOffsets.FindScrollViewer(tree)!;
            scroll.ScrollToVerticalOffset(31);
            host.UpdateLayout();
            var offset = scroll.VerticalOffset;
            Require(ReferenceEquals(tree.SelectedItem, held), "cold selection was reset");

            var replacement = new[] { full.Groups[^1] };
            if (mode == "replace") tree.ItemsSource = replacement;
            if (mode == "cancel") active = false;
            Program.PumpUntil(() => paint.IsCompleted, "KS tree tail");
            paint.GetAwaiter().GetResult();
            if (mode != "confirm")
            {
                Require(mode == "replace" ? ReferenceEquals(tree.ItemsSource, replacement) : tree.ItemsSource is null,
                    "obsolete cascade removed a new tree or retained incomplete rows");
                return;
            }
            Require(ReferenceEquals(tree.ItemsSource, source) && ReferenceEquals(source[0], first) &&
                ReferenceEquals(tree.SelectedItem, held) && source.Sum(g => g.Acts.Count) == full.ById.Count &&
                source.SelectMany(g => g.Acts).SequenceEqual(full.Groups.SelectMany(g => g.Acts), ReferenceEqualityComparer.Instance),
                "complete cascade replaced live headers/children or lost current selection");
            host.UpdateLayout();
            Require(Math.Abs(scroll.VerticalOffset - offset) < 1, "append lost tree scroll");
            var opening = Get("_openingTree")!;
            var display = (AllContractActsWindow.TreeRows)opening.GetType().GetField("Display", privateFields)!.GetValue(opening)!;
            Set("_treeRows", display); Set("_groups", KsWorkspaceProjection.Build(acts)); Set("_acts", acts);
            Call("PublishTreeRows", Type.Missing);
            opening.GetType().GetField("Retain", privateFields)!.SetValue(opening, true);
            Call("ClearOpeningTree");
            Require(ReferenceEquals(source, tree.ItemsSource) && ReferenceEquals(tree.SelectedItem, held) &&
                Get("_scope") is null, "same-data handoff replaced source or published legal evidence");
        }
        finally
        {
            host.Close();
            SynchronizationContext.SetSynchronizationContext(context);
        }
    }
}
