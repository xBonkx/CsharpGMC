using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

/// <summary>First narrow WPF adapter for an explicitly admitted S-1 fixture.
/// Not installed in EstimateView or regular application startup. No SQL,
/// worker queue or full-document undo image in this control.</summary>
internal sealed class S1ScopedNoteEditor : StackPanel
{
    private readonly SqlScopedNoteOwner _owner;
    private readonly long _id;
    private SqlScopedNoteOwner.EditTicket? _edit;
    private SqlNoteWriteBaseline _shown;
    private bool _saving;
    private bool _retained;
    private readonly TextBlock _status = new();
    internal TextBox Input { get; } = new() { MinWidth = 240, IsReadOnly = true };
    internal Button EditButton { get; } = new() { Content = "Изменить" };
    internal Button SaveButton { get; } = new() { Content = "Сохранить" };
    internal Button CancelButton { get; } = new() { Content = "Отмена ввода" };
    internal Task<SqlScopedNoteOwner.SaveOutcome>? LastSave { get; private set; }
    internal bool IsSaving => _saving;

    internal S1ScopedNoteEditor(SqlScopedNoteOwner owner, SqlNoteWriteBaseline original)
    {
        _owner = owner;
        _shown = original;
        _id = original.PositionId;
        Input.Text = Text(original);
        Children.Add(new TextBlock { Text = $"Примечание позиции {_id}" });
        Children.Add(Input);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(EditButton);
        buttons.Children.Add(SaveButton);
        buttons.Children.Add(CancelButton);
        Children.Add(buttons);
        Children.Add(_status);
        EditButton.Click += (_, _) => Begin();
        SaveButton.Click += async (_, _) => await CommitAsync();
        CancelButton.Click += (_, _) => Cancel();
        UpdateControls();
    }

    private static string Text(SqlNoteWriteBaseline note) => (string?)note.OriginalNote.Value ?? "";

    private void Begin()
    {
        if (_edit is not null || _saving || _retained || !_owner.CanEdit(_id)) return;
        try
        {
            _edit = _owner.BeginEdit(_id);
            Input.IsReadOnly = false;
            Input.Focus();
            _status.Text = "Ввод не подтверждён SQL.";
        }
        catch (Exception ex) { _status.Text = ex.Message; }
        UpdateControls();
    }

    private void Cancel()
    {
        if (_edit is null || _saving) return;
        _owner.CancelEdit(_edit);
        _edit = null;
        Input.Text = Text(_shown);
        _status.Text = "Локальный ввод отменён.";
        UpdateControls();
    }

    private async Task CommitAsync()
    {
        if (_edit is null || _saving) return;
        _saving = true;
        LastSave = null;
        _status.Text = "Сохранение…";
        UpdateControls();
        try
        {
            LastSave = _owner.SaveAsync(_edit, Input.Text, PublishConfirmed);
            _edit = null; // owner transferred the protection to its FIFO
            var result = await LastSave;
            _retained = !result.Published;
            _status.Text = result.Published ? "Подтверждено SQL." :
                result.UnknownCommit ? "Исход COMMIT неизвестен. Ввод сохранён для сверки." :
                "Требуется сверка. Ввод сохранён.";
        }
        catch (Exception ex)
        {
            // Preparation failure leaves the live edit ticket and exact text.
            // No retry and no replacement of the user's text on an exception.
            _status.Text = ex.Message;
            if (_edit is null) _retained = true;
        }
        finally
        {
            _saving = false;
            UpdateControls();
        }
    }

    private void PublishConfirmed(SqlNoteWriteBaseline original)
    {
        if (original.PositionId != _id) throw new InvalidOperationException("Wrong note receipt.");
        _shown = original;
        Input.Text = Text(original);
    }

    internal void PublishObserved(SqlNoteWriteBaseline original)
    {
        if (_edit is not null || _saving || _retained)
            throw new InvalidOperationException("Readback must not replace protected input.");
        PublishConfirmed(original);
        UpdateControls();
    }

    internal void UpdateControls()
    {
        Input.IsReadOnly = _edit is null || _saving || _retained;
        EditButton.IsEnabled = _edit is null && !_saving && !_retained && _owner.CanEdit(_id);
        SaveButton.IsEnabled = _edit is not null && !_saving;
        CancelButton.IsEnabled = _edit is not null && !_saving;
    }
}
