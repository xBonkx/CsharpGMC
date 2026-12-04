using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class AllContractActsWindow
{
    internal enum ActAction { Properties, Delete }
    internal sealed record TreeActCommand(SqlServerKsContractScope.Scope Scope,
        SqlServerActs.ActInfo Act, ActAction Action);

    internal bool IsCurrentTreeActCommand(TreeActCommand command) =>
        !_closed && !_loading && !_mutating && ReferenceEquals(_scope, command.Scope) &&
        !string.IsNullOrWhiteSpace(command.Scope.Revision) &&
        command.Scope.Documents.Any(d => d.Id == command.Act.ContractId) &&
        _acts.Any(a => a.Id == command.Act.Id && a.ContractId == command.Act.ContractId && !a.Signed);

    private void ShowActActionsMenu(Ks2RowVm row, FrameworkElement anchor)
    {
        if (!CanUseTree || _scope is not { } scope || string.IsNullOrWhiteSpace(scope.Revision) ||
            !_visibleRows.TryGetValue(row.Id, out var current) || !ReferenceEquals(row, current) ||
            _acts.SingleOrDefault(a => a.Id == row.Id && a.ContractId == row.Info.ContractId) is not { } act ||
            !scope.Documents.Any(d => d.Id == act.ContractId)) return;

        bool StillCurrent() => anchor.IsLoaded && anchor.IsVisible && CanUseTree &&
            ReferenceEquals(scope, _scope) && _visibleRows.TryGetValue(row.Id, out var visible) &&
            ReferenceEquals(row, visible);
        var menu = new ContextMenu { PlacementTarget = anchor,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        void Add(string title, string glyph, bool enabled, Action action, bool danger = false)
        {
            var entry = ContextMenuIcons.Create(title, glyph, danger: danger);
            entry.IsEnabled = enabled;
            entry.Click += (_, _) => { if (StillCurrent()) action(); };
            menu.Items.Add(entry);
        }
        void Request(ActAction action)
        {
            var command = new TreeActCommand(scope, act, action);
            if (IsCurrentTreeActCommand(command)) ActCommandRequested?.Invoke(this, command);
        }
        Add("Открыть КС-2", "File", true, () => OpenSelected(act));
        Add("Свойства акта…", "Edit", !act.Signed, () => Request(ActAction.Properties));
        var from = KsWorkspaceProjection.GroupKey(act);
        var group = _groups.SingleOrDefault(g => g.Key == from);
        var move = new MenuItem { Header = "Перенести в КС-3" };
        foreach (var target in _groups.Where(g => g.Key != from))
        {
            var to = target.Key;
            var reason = TransferBlockReason(act.Id, to);
            var destination = new MenuItem { Header = "КС-3 № " + to,
                IsEnabled = reason is null, ToolTip = reason };
            ToolTipService.SetShowOnDisabled(destination, true);
            destination.Click += async (_, _) => { if (StillCurrent()) await TransferAsync(act.Id, to); };
            move.Items.Add(destination);
        }
        if (scope.LegalAgreementId is not null && group is not null && group.Acts.All(a => !a.Signed))
        {
            var separate = new MenuItem { Header = "Исключить в отдельную КС-3…" };
            separate.Click += (_, _) => { if (StillCurrent()) EditGroupNumber(group, act.Id); };
            move.Items.Add(separate);
        }
        move.IsEnabled = move.Items.Count > 0;
        menu.Items.Add(move);
        AppendMarkedMergeCommand(menu, StillCurrent);
        menu.Items.Add(new Separator());
        Add("Удалить акт…", "Trash", !act.Signed, () => Request(ActAction.Delete), danger: true);
        menu.IsOpen = true;
    }

    internal SqlServerKsContractScope.Scope? CaptureInitialCostsScope() =>
        CanUseTree && _scope is { LegalAgreementId: not null } scope &&
        !string.IsNullOrWhiteSpace(scope.Revision) ? scope : null;

    internal void RequestInitialCosts(SqlServerKsContractScope.Scope scope)
    {
        if (ReferenceEquals(scope, CaptureInitialCostsScope())) EditInitialCosts();
    }
}
