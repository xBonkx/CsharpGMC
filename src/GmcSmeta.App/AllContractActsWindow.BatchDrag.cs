using System.Windows;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class AllContractActsWindow
{
    // In-process payload: never accept a bare ID, a stale scope or another tree.
    private sealed record TreeTransferPayload(AllContractActsWindow Owner,
        SqlServerKsContractScope.Scope Scope, string From, long[] Ids, bool Marked);

    private TreeTransferPayload? CaptureTreeDrag(long id)
    {
        if (!CanUseTree || _scope is not { LegalAgreementId: not null } scope ||
            string.IsNullOrWhiteSpace(scope.Revision) ||
            !_visibleRows.TryGetValue(id, out var row) || !row.CanMark) return null;
        var marked = MarkedActs();
        var batch = marked.Length >= 2 && marked.Any(r => r.Id == id);
        var rows = batch ? marked : new[] { row };
        var from = KsWorkspaceProjection.GroupKey(row.Info);
        if (rows.Any(r => !r.CanMark || KsWorkspaceProjection.GroupKey(r.Info) != from))
        {
            OverviewStatus.Text = "Для пакетного переноса отметьте КС-2 из одной КС-3.";
            return null;
        }
        return new TreeTransferPayload(this, scope, from, rows.Select(r => r.Id).ToArray(), batch);
    }

    private bool CanDropTreePayload(TreeTransferPayload payload, string to) =>
        ReferenceEquals(payload.Owner, this) && ReferenceEquals(payload.Scope, _scope) &&
        CanUseTree && payload.Ids.Length > 0 &&
        (!payload.Marked || MarkedActs().Select(r => r.Id).ToHashSet().SetEquals(payload.Ids)) &&
        payload.Ids.All(id => _visibleRows.TryGetValue(id, out var row) &&
            row.CanMark && KsWorkspaceProjection.GroupKey(row.Info) == payload.From && CanTransfer(id, to));

    private async Task ConfirmMarkedTransferAsync(string from, string to, long[] ids, Func<bool> canMove)
    {
        if (ids.Length < 2 || !canMove()) return;
        var date = RequiredTransferDate(to, ids);
        var notice = date is DateTime newDate ? "\n\n" + TransferDateNotice(to, newDate) : "";
        if (MessageBox.Show(Window.GetWindow(this),
                $"Перенести {ids.Length} отмеченных КС-2 из КС-3 № {from} в КС-3 № {to}? Номера КС-2 сохранятся." + notice,
                "Пакетный перенос КС-2", MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes || !canMove() || RequiredTransferDate(to, ids) != date) return;
        // The existing group mutation validates every member atomically.
        await ReassignAsync(from, to, ids, false, date);
    }
}
