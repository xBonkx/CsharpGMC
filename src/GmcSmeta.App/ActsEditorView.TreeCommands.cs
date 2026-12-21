using System.Windows;

namespace GmcSmeta.App;

public partial class ActsEditorView
{
    private bool MatchesOwnedTreeActTarget(AllContractActsWindow.OwnedReadOnlyActTarget target) =>
        !target.Act.Signed && target.ReportLines is null && target.FromTree &&
        _ownedLinkedAct is null && _scopedActAgreementId == target.AgreementId &&
        CaptureScopedReadTarget() is { } shown && shown.ContractId == target.OverviewDocumentId &&
        shown.ActId == target.Act.Id && shown.ActNumber == target.Act.Number && shown.ActDate == target.Act.Date &&
        shown.ScopedNonce == target.Nonce && shown.ConnectionString == target.Connection &&
        shown.ScopedCursor?.IsCompletedContinuationOf(target.ReadFloor) == true;

    internal Task EditOwnedTreeActAsync(AllContractActsWindow.OwnedReadOnlyActTarget target, string expectedForm,
        Func<bool> workspaceCurrent)
    {
        if (!workspaceCurrent() || !MatchesOwnedTreeActTarget(target)) return Task.CompletedTask;
        if (_sheet?.Form != expectedForm || !ScopedPropertiesCanSubmit || _scopedInputs?.Properties is not { } native ||
            native.Identity.Form != expectedForm ||
            native.Identity.From != target.Act.PeriodFrom || native.Identity.To != target.Act.PeriodTo)
        {
            SetStatus("Реквизиты КС-2 изменились или недоступны. Обновите список актов.", true);
            return Task.CompletedTask;
        }
        return OpenScopedPropertiesAsync(workspaceCurrent);
    }

    internal void ExecuteTreeActCommand(string connectionString, int contractId, long actId,
        string expectedRevision, AllContractActsWindow.ActAction action)
    {
        var target = CaptureActCommand();
        if (!IsVisible || target is null || target.ConnectionString != connectionString ||
            target.ContractId != contractId || target.ActId != actId || target.Revision != expectedRevision ||
            _contractLocked || _signed || !IsCurrentActCommand(target))
        {
            SetStatus("КС-2 изменилась или недоступна для правки. Откройте меню заново.", true);
            return;
        }
        // Exactly the same handlers as the active editor, including confirmation,
        // revision guards, write permissions and mandatory post-write readback.
        if (action == AllContractActsWindow.ActAction.Properties) Props_Click(this, new RoutedEventArgs());
        else if (action == AllContractActsWindow.ActAction.Delete) DeleteAct_Click(this, new RoutedEventArgs());
    }
}
