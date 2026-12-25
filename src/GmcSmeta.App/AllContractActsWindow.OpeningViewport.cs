using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;

namespace GmcSmeta.App;

public partial class AllContractActsWindow
{
    private sealed class CheckedTreeOpening
    {
        internal readonly OpeningTree Image;
        internal readonly ObservableCollection<Ks3GroupVm> Groups = new();
        internal readonly TreeRows Display;
        internal bool Complete, Retain;
        internal object? Requested;
        internal CheckedTreeOpening(OpeningTree image)
        {
            Image = image;
            Display = new(Groups, image.Views.ById);
        }
    }

    private CheckedTreeOpening? _openingTree;
    private long _openingTreeVisit;
    private bool MountedOpeningTree => _openingTree is { } held && ReferenceEquals(ActsTree.ItemsSource, held.Groups);

    private int OpeningTreeBudget()
    {
        var viewport = GridViewportOffsets.FindViewport(GridViewportOffsets.FindScrollViewer(ActsTree));
        // Both actual TreeView header templates have MinHeight=31.
        return viewport is { ActualHeight: > 0 }
            ? EstimateRowViewIndex.OpeningViewportRowBudget(viewport.ActualHeight, chrome: 0, rowHeight: 31)
            : 0;
    }

    // The full read-only group memberships and amounts have already been
    // calculated on the worker. Mount a genuine hierarchical TreeView, not
    // a flattened preview overlay. Its child VMs and group identities survive
    // the complete authoritative publication.
    private async Task OfferOpeningTreeAsync(OpeningTree image, Func<bool> owner, CancellationToken token)
    {
        if (!owner() || _openingTree is not null || ActsTree.ItemsSource is not null) return;
        if (OpeningTreeBudget() == 0)
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Loaded, token);
        var budget = OpeningTreeBudget();
        var total = image.Views.Groups.Count + image.Views.ById.Count;
        if (!owner() || ActsTree.ItemsSource is not null || budget <= 0 || total == 0) return;
        var opening = _openingTree = new(image);
        bool Active() => ReferenceEquals(opening, _openingTree) && owner() && !token.IsCancellationRequested;
        bool Owns() => Active() && ReferenceEquals(ActsTree.ItemsSource, opening.Groups);
        var groupIndex = 0;
        var childIndex = -1;
        var emitted = 0;
        ObservableCollection<Ks2RowVm>? children = null;
        void Append()
        {
            var group = image.Views.Groups[groupIndex];
            if (childIndex < 0)
            {
                children = new();
                opening.Groups.Add(new(group.Info, children));
                childIndex = 0;
            }
            else children!.Add(group.Acts[childIndex++]);
            emitted++;
            if (childIndex == group.Acts.Count)
            {
                groupIndex++;
                childIndex = -1;
            }
        }
        try
        {
            while (emitted < Math.Min(budget, total) && Active()) Append();
            if (!Active() || ActsTree.ItemsSource is not null) return;
            _updatingSelection = true;
            try { ActsTree.ItemsSource = opening.Groups; }
            finally { _updatingSelection = false; }
            if (!Owns()) return;
            // NavigateTreeNode holds any actual selection; CanUseTree and all
            // mutation/export guards still require the completely published scope.
            TreePanel.IsEnabled = true;
            opening.Complete = await OpeningGridRows.AppendPortions(total, () => emitted, Owns, Owns, Append);
        }
        finally
        {
            if (!opening.Complete && ReferenceEquals(opening, _openingTree)) ClearOpeningTree();
        }
    }

    private void ClearOpeningTree()
    {
        ++_openingTreeVisit;
        if (_openingTree is not { } opening) return;
        _openingTree = null;
        if (!opening.Retain && ReferenceEquals(ActsTree.ItemsSource, opening.Groups))
        {
            var previous = _updatingSelection;
            _updatingSelection = true;
            try { ActsTree.ItemsSource = null; }
            finally { _updatingSelection = previous; }
        }
        if (!opening.Retain)
            TreePanel.IsEnabled = !_loading && !IsMutating && _confirmedGroupReadback is null;
    }
}
