using System.Windows.Controls;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class ActsEditorView
{
    internal bool CanOfferCreateActFor(long documentId) => documentId > 0 &&
        (documentId == _contractId ? CanCreateAct : CanNavigateWorkspace);

    // Navigate the existing editor to the selected source. Its normal load
    // verifies access and the current database revision, including empty documents.
    internal async Task CreateWorkspaceActAsync(string connectionString, int contractId, string title,
        string expectedRevision, Func<bool> stillCurrent)
    {
        if (!IsLoaded || !IsVisible || !stillCurrent() || !TryCommitWorkspaceNavigation()) return;
        var sameDocument = _connectionString == connectionString && _contractId == contractId;
        if (!sameDocument || _revision != expectedRevision || !CanCreateAct)
            await BindDocument(connectionString, contractId, title, sameDocument ? SelectedActId : 0, exactAct: false);

        if (!stillCurrent() || !IsLoaded || !IsVisible || _connectionString != connectionString ||
            _contractId != contractId || _revision != expectedRevision)
        {
            SetStatus("Состав договора или данные КС изменились. Обновите список перед созданием.", true);
            return;
        }

        await CreateActCoreAsync(expectedRevision, stillCurrent);
    }

    // Sole existing creation path: same SQL operation, access checks, commit
    // guard, captured revision and required post-write readback.
    private async Task CreateActCoreAsync(string expectedRevision, Func<bool> stillCurrent)
    {
        if (!CanCreateAct || !IsVisible || !stillCurrent() || _revision != expectedRevision)
        {
            SetStatus("Создание КС-2 недоступно: завершите загрузку или проверьте доступ к договору.", true);
            return;
        }
        var connectionString = _connectionString;
        var contractId = _contractId;
        var revision = _revision;
        var generation = _actLoadGeneration;
        if (!ActGrid.CommitEdit(DataGridEditingUnit.Cell, true) || !ActGrid.CommitEdit(DataGridEditingUnit.Row, true) ||
            !CanCreateAct || !IsVisible || !stillCurrent() || _connectionString != connectionString || _contractId != contractId ||
            _revision != revision || _actLoadGeneration != generation) return;
        DateTime? contractStart;
        try
        {
            var defaults = await Task.Run(() => SqlServerKsRequisites.ReadCreationStartSnapshot(
                connectionString, contractId));
            if (!CanCreateAct || !IsVisible || !stillCurrent() || _connectionString != connectionString ||
                _contractId != contractId || _revision != revision || _actLoadGeneration != generation ||
                defaults.Revision != revision) return;
            contractStart = defaults.Start;
        }
        catch (Exception ex)
        {
            if (_connectionString == connectionString && _contractId == contractId)
                SetStatus("Не удалось прочитать даты договора: " + ex.Message, true);
            return;
        }
        var period = KsCreateActDialog.Show(this, _title, _acts.ToArray(), contractStart);
        if (period is null) return;
        if (!CanCreateAct || !IsVisible || !stillCurrent() || _connectionString != connectionString ||
            _contractId != contractId || _revision != revision || _actLoadGeneration != generation) return;
        try
        {
            var createdId = await RunActWriteAsync(() => SqlServerActs.Create(connectionString, contractId, revision, period));
            if (_connectionString != connectionString || _contractId != contractId) return;
            _actId = createdId;
            _exactOverviewActId = createdId;
            _revision = string.Empty;
            SetStatus("Новый акт создан — отметьте, что сдаёте");
            await ReloadAsync(createdId, reuseList: false, requiredReadback: true);
        }
        catch (Exception ex)
        {
            if (_connectionString != connectionString || _contractId != contractId) return;
            _revision = "";
            SetStatus("Создание КС не подтверждено: " + ex.Message + ". Обновите список перед повтором.", true);
            await ReloadAsync(null, reuseList: false, requiredReadback: true);
        }
    }
}
