using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

internal static class CustomerSignerEditor
{
    internal static void ApplyLimit(TextBox box, SqlKsCustomerSignerCommand.TextField? value) =>
        box.MaxLength = value?.MaxLength ?? 0;
}

public partial class KsRequisitesWindow
{
    private readonly OrderedWriteGate _order = new();
    private readonly Guid _session = Guid.NewGuid();
    private SqlKsSitePartCommand.Basis? _editable;
    private SqlKsCustomerSignerCommand.Basis? _signerEditable;
    private SqlWriteFeedCursor? _displayed;
    internal SqlWriteFeedCursor? ExportRefreshFloor => _displayed;

    private sealed record Command(ISqlWriteAdapter Adapter, SqlWriteIntent Intent, bool IsSigner,
        Func<SqlWriteExecutionResult, Command> Invert,
        Func<SqlWriteExecutionResult, (SqlKsSitePartCommand.Basis? SitePart,
            SqlKsCustomerSignerCommand.Basis? SignerEditable), bool> Matches);

    private sealed record Attempt(Command Command, SqlWriteFeedCursor Cursor, bool IsUndo,
        SqlWriteExecutionResult? Confirmed = null);
    private Attempt? _attempt, _last;

    private Command Bind(SqlKsSitePartCommand command) => new(command, command.Intent, false,
        result => Bind(command.CreateInverse(_session, result, Guid.NewGuid())),
        (result, snapshot) => command.MatchesReadback(_session, result, snapshot.SitePart));

    private Command Bind(SqlKsCustomerSignerCommand command) => new(command, command.Intent, true,
        result => Bind(command.CreateInverse(_session, result, Guid.NewGuid())),
        (result, snapshot) => command.MatchesReadback(_session, result, snapshot.SignerEditable));

    private (TextBox Box, SqlKsCustomerSignerCommand.Field Field, string Original)[] SignerFields() =>
    [
        (CustNameBox, SqlKsCustomerSignerCommand.Field.Name, _loaded?.CustomerName ?? CustNameBox.Text),
        (CustPostBox, SqlKsCustomerSignerCommand.Field.Position, _loaded?.CustomerPosition ?? CustPostBox.Text),
        (CustOrgBox, SqlKsCustomerSignerCommand.Field.Organization, _loaded?.CustomerOrganization ?? CustOrgBox.Text)
    ];

    // The signer is the same native field as in the agreement card: edge spaces are data.
    private static bool SignerEdited((TextBox Box, SqlKsCustomerSignerCommand.Field Field, string Original) entry) =>
        !StringComparer.Ordinal.Equals(entry.Box.Text, entry.Original);
    private bool SitePartDirty => _loaded is { } original && SitePartBox.Text != original.SitePart &&
        SitePartBox.Text.Trim() != original.SitePart;

    private void UpdateOwnedButtons()
    {
        if (_owned is null || _closed) return;
        var fields = SignerFields();
        var changed = fields.Where(SignerEdited).ToArray();
        var siteDirty = SitePartDirty;
        var locked = _saving || _attempt is not null;
        SitePartBox.IsReadOnly = locked || _editable is null || changed.Length != 0;
        foreach (var (box, field, _) in fields)
            box.IsReadOnly = locked || _signerEditable?.Get(field) is null || siteDirty ||
                changed.Any(change => change.Field != field);
        SaveButton.Visibility = _attempt is not null || _editable is not null || _signerEditable is not null
            ? Visibility.Visible : Visibility.Collapsed;
        SaveButton.Content = _attempt is null ? "Сохранить" : "Сверить запись";
        SaveButton.IsEnabled = !_saving && (_attempt is not null ||
            (siteDirty && changed.Length == 0 && _editable is not null) ||
            (!siteDirty && changed.Length == 1 && _signerEditable?.Get(changed[0].Field) is not null));
        UndoSitePartButton.Visibility = _last is null ? Visibility.Collapsed : Visibility.Visible;
        UndoSitePartButton.Content = _last?.IsUndo == true ? "Повторить правку" : "Отменить правку";
        UndoSitePartButton.IsEnabled = !locked && !siteDirty && changed.Length == 0 && _last is { } last &&
            (last.Command.IsSigner ? _signerEditable is not null : _editable is not null);
    }

    private Command? PrepareOwnedEdit(OwnedRead owned, bool invert)
    {
        var changed = SignerFields().Where(SignerEdited).ToArray();
        var siteDirty = SitePartDirty;
        var dirtyCount = changed.Length + (siteDirty ? 1 : 0);
        if (dirtyCount > 1)
            throw new SqlWriteDependencyException("Изменения реквизитов сохраняются по одному полю.");
        if (invert)
            return _last is { Confirmed: { } confirmed } last && dirtyCount == 0
                ? last.Command.Invert(confirmed) : null;
        if (siteDirty && _editable is { } siteBasis &&
            SqlKsSitePartCommand.Create(owned.Nonce, siteBasis, SitePartBox.Text.Trim(), Guid.NewGuid(), _session) is { } site)
            return Bind(site);
        if (changed is [var change] && _signerEditable is { } signerBasis &&
            SqlKsCustomerSignerCommand.Create(owned.Nonce, signerBasis, change.Box.Text, Guid.NewGuid(), _session,
                change.Field) is { } signer)
            return Bind(signer);
        return null;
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
            var basis = _editable;
            var signerBasis = _signerEditable;
            if (_displayed is not { } cursor || owned.CurrentFloor() is not { } floor)
                throw new SqlWriteDependencyException("Контекст приложения изменился. Откройте окно заново.");
            _ = SqlFeedSnapshot.RequireRecoveryBasis(cursor, floor);
            var cmd = PrepareOwnedEdit(owned, invert);
            if (cmd is null) return;
            if (cmd.IsSigner ? signerBasis is null : basis is null)
                throw new SqlWriteDependencyException("Для этого поля больше нет допуска. Откройте окно заново.");
            var prepared = SqlWriteExecutor.Prepare(cmd.Intent, cmd.Adapter);
            var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(_session, cursor.ProtocolEpoch,
                input => Task.FromResult(SqlWriteExecutor.ExecutePrepared(_connectionString, input))));
            var pending = new Attempt(cmd, cursor, invert && _last?.IsUndo != true);
            ContractCellSaveQueue.Receipt ack;
            OrderedWriteGate.Ticket? ticket = null;
            try
            {
                StatusText.Text = "Сохранение…";
                if (_closed || !IsLoaded || !ReferenceEquals(_displayed, cursor) ||
                    !ReferenceEquals(_editable, basis) || !ReferenceEquals(_signerEditable, signerBasis) ||
                    owned.CurrentFloor() is not { } current)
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
                    InvalidateOwnedEdit();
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
            InvalidateOwnedEdit();
            throw new SqlWriteDependencyException("Запись не выполнена. Откройте окно заново.");
        }
        SqlWriteReceipt.RequireConfirmed(_session, cmd.Intent, result);
        pending = _attempt = pending with { Confirmed = result };
        var current = owned.CurrentFloor() ?? throw new SqlWriteDependencyException("Изменился выбранный документ.");
        var floor = SqlFeedSnapshot.RequireRecoveryBasis(pending.Cursor, current)!;
        var (values, cursor, editable, signerEditable, signerStatus) = await SqlServerKsRequisites.ReadOwnedEditableSnapshotAsync(_connectionString,
            owned.Nonce, _contractId, owned.Print.ObjectId, owned.Print.AgreementId, floor, _readLifetime.Token);
        if (_closed || !ReferenceEquals(_attempt, pending)) return;
        if (values.ObjectId != owned.Print.ObjectId || !cursor.IsCompletedContinuationOf(floor) ||
            !cursor.IsCompletedContinuationOf(owned.CurrentFloor()))
            throw new SqlWriteDependencyException("Снимок обновился. Повторите только сверку.");
        var matches = cmd.Matches(result, (editable, signerEditable));
        _attempt = null;
        _last = matches ? pending : null;
        PublishOwned(values, cursor, editable, signerEditable, signerStatus);
        StatusText.Text = matches ? "Изменение сохранено." :
            "SQL подтвердил запись, но её результат не удалось сверить. Показаны текущие значения.";
    }

    private void InvalidateOwnedEdit()
    {
        _attempt = _last = null;
        _editable = null;
        _signerEditable = null;
        RequisitesNote.Text = "Чтобы снова менять реквизиты, откройте окно заново.";
    }
}
