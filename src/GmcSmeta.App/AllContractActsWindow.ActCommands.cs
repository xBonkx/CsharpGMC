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

    internal sealed record OwnedTreeActCommand(OwnedReadOnlyActTarget Target,
        SqlServerKsContractScope.Scope Scope, ActAction Action);
    internal Func<OwnedTreeActCommand, Task>? ExecuteOwnedTreeAct { get; set; }

    internal bool IsCurrentOwnedTreeActCommand(OwnedTreeActCommand command)
    {
        var target = command.Target;
        var kind = command.Action switch
        {
            ActAction.Delete => SqlActLifecycleCommand.FixtureKind,
            ActAction.Properties when command.Scope.Documents.Any(d => d.Id == target.Act.ContractId) =>
                SqlActPropertiesCommand.FixtureKind,
            _ => null
        };
        return !_closed && !_loading && !IsMutating && _confirmedGroupReadback is null &&
            target.Nonce == _scopedNonce && target.Connection == _connectionString &&
            target.OverviewDocumentId == _contractId && target.Act.ContractId == _contractId && !target.Act.Signed &&
            target.Cursor is { IsPartial:false } && ReferenceEquals(target.Cursor, _scopedCursor) &&
            target.ReadFloor is { IsPartial:false } floor && floor.IsCompletedContinuationOf(target.Cursor) &&
            (_scopedOverviewFeedCursor is null || floor.IsCompletedContinuationOf(_scopedOverviewFeedCursor)) &&
            CoversOwnedLaunch(target.Cursor) && ReferenceEquals(command.Scope, _scope) &&
            ReferenceEquals(command.Scope, _scopedBasis?.Scope) && command.Scope.LegalAgreementId == target.AgreementId &&
            command.Scope.Acts.Contains(target.Act) &&
            kind is not null && _scopedOverviewFeedKinds?.Contains(kind) == true;
    }

    private void ShowOwnedActActionsMenu(Ks2RowVm row, FrameworkElement anchor)
    {
        if (!CanUseTree || _scope is not { LegalAgreementId: long agreement } scope ||
            _scopedCursor is not { IsPartial:false } cursor || _scopedNonce is not { } nonce ||
            !_visibleRows.TryGetValue(row.Id, out var current) || !ReferenceEquals(row, current) ||
            scope.Acts.SingleOrDefault(a => a.Id == row.Id && a.ContractId == row.Info.ContractId) is not { } act)
            return;
        var floor = RequiredOverviewCursor(cursor, _scopedOverviewFeedCursor, null);
        var target = new OwnedReadOnlyActTarget(_connectionString, nonce, agreement, _contractId,
            cursor, act, ReadFloor:floor, FromTree:true);
        var menu = new ContextMenu { PlacementTarget = anchor,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        bool StillCurrent() => anchor.IsLoaded && anchor.IsVisible && CanUseTree &&
            ReferenceEquals(scope, _scope) && ReferenceEquals(cursor, _scopedCursor) &&
            _visibleRows.TryGetValue(row.Id, out var visible) && ReferenceEquals(row, visible);
        void Add(ActAction action, string title, string glyph, string disabled, bool danger = false)
        {
            var command = new OwnedTreeActCommand(target, scope, action);
            var entry = ContextMenuIcons.Create(title, glyph, danger: danger);
            entry.IsEnabled = ExecuteOwnedTreeAct is not null && IsCurrentOwnedTreeActCommand(command);
            ToolTipService.SetShowOnDisabled(entry, true);
            entry.ToolTip = act.Signed ? (danger ? "Подписанный акт защищён от удаления." :
                "Реквизиты подписанного акта защищены от изменения.") :
                act.ContractId != _contractId ? "Откройте приложение, которому принадлежит этот акт." :
                !entry.IsEnabled ? disabled : null;
            entry.Click += async (_, _) =>
            {
                if (StillCurrent() && IsCurrentOwnedTreeActCommand(command) && ExecuteOwnedTreeAct is { } execute)
                    await execute(command);
            };
            menu.Items.Add(entry);
        }
        Add(ActAction.Properties, "Свойства акта…", "Edit", "Свойства этого акта недоступны в текущем снимке.");
        var group = _groups.SingleOrDefault(g => g.Key == KsWorkspaceProjection.GroupKey(act));
        var transfer = new MenuItem { Header = "Перенести КС-2…" };
        bool CanTransferHere() => StillCurrent() && act.ContractId == _contractId &&
            group is not null && _groups.Any(g => ReferenceEquals(g, group)) &&
            group.Acts.Any(a => ReferenceEquals(a, act)) && group.Acts.All(a => !a.Signed) &&
            HasGroupWriteSnapshot(scope) && !HasGroupDeductions(scope, group.Key);
        transfer.IsEnabled = group is not null && CanTransferHere();
        if (group is not null)
            DeferTransferChoices(transfer, CanTransferHere, () =>
                AddSingleActTransferDestinations(transfer, group, act, canCreate: true, stillCurrent: CanTransferHere, confirm: true));
        menu.Items.Add(transfer);
        bool CanMergeHere() => StillCurrent() && row.Marked && HasGroupWriteSnapshot(scope);
        if (CanMergeHere()) AppendMarkedMergeCommand(menu, CanMergeHere, CanMergeHere);
        menu.Items.Add(new Separator());
        Add(ActAction.Delete, "Удалить акт…", "Trash", "Удаление этого акта недоступно в текущем снимке.", danger: true);
        OpenOverviewMenu(menu);
    }

    private void ShowActActionsMenu(Ks2RowVm row, FrameworkElement anchor)
    {
        if (_scopedNonce is not null) { ShowOwnedActActionsMenu(row, anchor); return; }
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
        Add("Свойства акта…", "Edit", !act.Signed, () => Request(ActAction.Properties));
        AppendMarkedMergeCommand(menu, StillCurrent);
        menu.Items.Add(new Separator());
        Add("Удалить акт…", "Trash", !act.Signed, () => Request(ActAction.Delete), danger: true);
        OpenOverviewMenu(menu);
    }

    internal sealed record OwnedPrintRequisitesTarget(long ObjectId, long AgreementId, SqlWriteFeedCursor Cursor);

    internal OwnedPrintRequisitesTarget? CaptureOwnedPrintRequisitesTarget(long documentId)
    {
        if (_scopedNonce is null || !CanUseTree || documentId != _contractId ||
            _scope is not { LegalAgreementId: long agreement } scope || agreement <= 0 ||
            scope.SelectedDocumentId != documentId ||
            _scopedCursor is not { IsPartial: false } shown ||
            scope.Documents.SingleOrDefault(d => d.Id == documentId) is not { ObjectId: > 0 } document)
            return null;
        var current = _scopedOverviewFeedCursor ?? shown;
        return current.IsCompletedContinuationOf(shown) && CoversOwnedLaunch(current)
            ? new(document.ObjectId, agreement, current) : null;
    }

    internal SqlServerKsContractScope.Scope? CaptureInitialCostsScope() =>
        CanUseTree && _scope is { LegalAgreementId: not null } scope &&
        _groups.Count != 0 && HasGroupWriteSnapshot(scope) ? scope : null;

    internal void RequestInitialCosts(SqlServerKsContractScope.Scope scope, Func<bool>? hostCurrent = null)
    {
        if (hostCurrent?.Invoke() != false && ReferenceEquals(scope, CaptureInitialCostsScope()))
            EditInitialCosts(hostCurrent);
    }
}
