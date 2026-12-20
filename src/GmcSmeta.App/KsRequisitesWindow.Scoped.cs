using System.Windows;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class KsRequisitesWindow
{
    private readonly OrderedWriteGate _order = new();
    private readonly Guid _session = Guid.NewGuid();
    private SqlKsSitePartCommand.Basis? _editable;
    private SqlWriteFeedCursor? _displayed;
    private sealed record Attempt(SqlKsSitePartCommand Command, SqlWriteFeedCursor Cursor, bool IsUndo,
        SqlWriteExecutionResult? Confirmed = null);
    private Attempt? _attempt, _last;

    private void UpdateOwnedButtons()
    {
        if (_owned is null || _closed) return;
        var dirty = _loaded is { } original && SitePartBox.Text != original.SitePart;
        SitePartBox.IsReadOnly = _saving || _attempt is not null || _editable is null;
        SaveButton.IsEnabled = !_saving && (_attempt is not null || _editable is not null && dirty);
        if (_attempt is not null)
        {
            SaveButton.Content = "Сверить запись";
            SaveButton.Visibility = Visibility.Visible;
        }
        UndoSitePartButton.Visibility = _last is null ? Visibility.Collapsed : Visibility.Visible;
        UndoSitePartButton.Content = _last?.IsUndo == true ? "Повторить правку" : "Отменить правку";
        UndoSitePartButton.IsEnabled = !_saving && _attempt is null && _editable is not null && !dirty && _last is not null;
    }

    private async void UndoOwned_Click(object sender, RoutedEventArgs e)
    {
        if (_owned is { } owned && UndoSitePartButton.IsEnabled)
            await SaveOwnedAsync(owned, invert: true);
    }

    private async Task SaveOwnedAsync(OwnedRead owned, bool invert = false)
    {
        if (_closed || !IsLoaded || _saving) return;
        _saving = true;
        try
        {
            UpdateOwnedButtons();
            if (_attempt is { } previous)
            {
                await ResolveOwnedAsync(owned, previous);
                return;
            }
            if (_editable is not { } basis || _displayed is not { } cursor || owned.CurrentFloor() is not { } floor)
                throw new SqlWriteDependencyException("Контекст приложения изменился. Откройте окно заново.");
            _ = SqlFeedSnapshot.RequireRecoveryBasis(cursor, floor);
            var cmd = invert && _last is { Confirmed: { } confirmed } last
                ? last.Command.CreateInverse(_session, confirmed, Guid.NewGuid())
                : !invert ? SqlKsSitePartCommand.Create(owned.Nonce, basis, SitePartBox.Text.Trim(), Guid.NewGuid(), _session)
                : null;
            if (cmd is null) return;
            var prepared = SqlWriteExecutor.Prepare(cmd.Intent, cmd);
            var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(_session, cursor.ProtocolEpoch,
                input => Task.FromResult(SqlWriteExecutor.ExecutePrepared(_connectionString, input))));
            var pending = new Attempt(cmd, cursor, invert && _last?.IsUndo != true);
            ContractCellSaveQueue.Receipt ack;
            OrderedWriteGate.Ticket? ticket = null;
            try
            {
                StatusText.Text = "Сохранение…";
                if (_closed || !IsLoaded || !ReferenceEquals(_editable, basis) || owned.CurrentFloor() is not { } current)
                    throw new SqlWriteDependencyException("Выбранное приложение изменилось.");
                _ = SqlFeedSnapshot.RequireRecoveryBasis(cursor, current);
                _attempt = pending;
                ticket = _order.Reserve();
                ack = await queue.EnqueueScoped(prepared, ticket);
            }
            catch
            {
                ticket?.DiscardIfUnused();
                if (ticket is null || !ticket.HasQueueAdmission) _attempt = null;
                throw;
            }
            finally { await queue.SealScopedAndDrainAsync(); }

            if (!ack.RequiresScopedReconciliation(_session, cmd.Intent))
            {
                if (!ack.Saved)
                {
                    _attempt = null;
                    _editable = null; // Previous basis cannot authorize a retry.
                    _last = null;
                    throw new SqlWriteDependencyException((ack.Error ?? "Запись отклонена.") + " Откройте окно заново.");
                }
                pending = _attempt = pending with { Confirmed = ack.ScopedResult };
            }
            await ResolveOwnedAsync(owned, pending);
        }
        catch (Exception ex)
        {
            if (!_closed) StatusText.Text = _attempt switch
            {
                { Confirmed: null } => "Исход неизвестен. Нажмите «Сверить запись»; повторной записи не будет.",
                { Confirmed: not null } => "SQL подтвердил запись. Данные не перечитаны: " + ex.Message,
                _ => ex.Message
            };
        }
        finally { _saving = false; UpdateOwnedButtons(); }
    }

    private async Task ResolveOwnedAsync(OwnedRead owned, Attempt pending)
    {
        var cmd = pending.Command;
        var result = pending.Confirmed ?? await Task.Run(() =>
            SqlWriteExecutor.ReconcileOwnedSchema32(_connectionString, owned.Nonce, cmd.Intent));
        if (_closed || !ReferenceEquals(_attempt, pending)) return;
        if (SqlWriteReceipt.IsConfirmedNonApplication(_session, cmd.Intent, result, journalOnly: true))
        {
            _attempt = null; _last = null; _editable = null;
            throw new SqlWriteDependencyException("Запись не выполнена. Откройте окно заново.");
        }
        SqlWriteReceipt.RequireConfirmed(_session, cmd.Intent, result);
        pending = _attempt = pending with { Confirmed = result };
        var current = owned.CurrentFloor() ?? throw new SqlWriteDependencyException("Изменился выбранный документ.");
        var floor = SqlFeedSnapshot.RequireRecoveryBasis(pending.Cursor, current)!;
        var (values, cursor, editable) = await SqlServerKsRequisites.ReadOwnedEditableSnapshotAsync(_connectionString,
            owned.Nonce, _contractId, owned.Print.ObjectId, owned.Print.AgreementId, floor, _readLifetime.Token);
        if (_closed || !ReferenceEquals(_attempt, pending)) return;
        if (values.ObjectId != owned.Print.ObjectId || !cursor.IsCompletedContinuationOf(floor) ||
            !cursor.IsCompletedContinuationOf(owned.CurrentFloor()))
            throw new SqlWriteDependencyException("Снимок обновился. Повторите только сверку.");
        var matches = cmd.MatchesReadback(_session, result, editable);
        _attempt = null;
        _last = matches ? pending : null;
        PublishOwned(values, cursor, editable);
        StatusText.Text = matches ? "Изменение сохранено." :
            "SQL подтвердил запись, но данные уже изменились. Показаны текущие значения.";
    }
}
