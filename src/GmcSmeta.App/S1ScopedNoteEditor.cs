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
    private readonly SqlPositionNumericField? _field;
    private string _shownText;
    private bool _saving;
    private bool _retained;
    private SqlScopedNoteOwner.SaveOutcome? _history;
    private bool _redo;
    private readonly TextBlock _status = new();
    internal TextBox Input { get; } = new() { MinWidth = 240, IsReadOnly = true };
    internal Button EditButton { get; } = new() { Content = "Изменить" };
    internal Button SaveButton { get; } = new() { Content = "Сохранить" };
    internal Button CancelButton { get; } = new() { Content = "Отмена ввода" };
    internal Button HistoryButton { get; } = new() { Content = "Отменить правку" };
    internal Task<SqlScopedNoteOwner.SaveOutcome>? LastSave { get; private set; }
    internal bool IsSaving => _saving;

    internal S1ScopedNoteEditor(SqlScopedNoteOwner owner, SqlNoteWriteBaseline original)
        : this(owner, original.PositionId, null, Text(original)) { }

    internal S1ScopedNoteEditor(SqlScopedNoteOwner owner, SqlScopedNumericCell original)
        : this(owner, original.PositionId, original.Field, original.InputText) { }

    private S1ScopedNoteEditor(SqlScopedNoteOwner owner, long id, SqlPositionNumericField? field, string text)
    {
        _owner = owner;
        _field = field;
        _shownText = text;
        _id = id;
        Input.Text = text;
        Children.Add(new TextBlock { Text = $"{Caption(field)} позиции {_id}" });
        Children.Add(Input);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(EditButton);
        buttons.Children.Add(SaveButton);
        buttons.Children.Add(CancelButton);
        buttons.Children.Add(HistoryButton);
        Children.Add(buttons);
        Children.Add(_status);
        EditButton.Click += (_, _) => Begin();
        SaveButton.Click += async (_, _) => await CommitAsync();
        CancelButton.Click += (_, _) => Cancel();
        HistoryButton.Click += async (_, _) => await HistoryAsync();
        UpdateControls();
    }

    private static string Text(SqlNoteWriteBaseline note) => (string?)note.OriginalNote.Value ?? "";

    private static string Caption(SqlPositionNumericField? field) => field switch
    {
        null => "Примечание",
        SqlPositionNumericField.Quantity => "Количество",
        SqlPositionNumericField.SalePrice => "Цена",
        SqlPositionNumericField.PurchasePrice => "Закупочная цена",
        SqlPositionNumericField.WorkPrice => "Цена работ",
        SqlPositionNumericField.WorkCost => "Себестоимость СМР",
        SqlPositionNumericField.WorkSell => "Продажа СМР",
        _ => throw new ArgumentOutOfRangeException(nameof(field))
    };

    private bool CanEdit() => _field is { } field ? _owner.CanEditNumeric(_id, field) : _owner.CanEdit(_id);

    private void Begin()
    {
        if (_edit is not null || _saving || _retained || !CanEdit()) return;
        try
        {
            _edit = _field is { } field ? _owner.BeginNumericEdit(_id, field) : _owner.BeginEdit(_id);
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
        Input.Text = _shownText;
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
            LastSave = _field is null
                ? _owner.SaveAsync(_edit, Input.Text, PublishConfirmed)
                : _owner.SaveNumericAsync(_edit, Input.Text, PublishConfirmed);
            _edit = null; // owner transferred the protection to its FIFO
            var result = await LastSave;
            _retained = !result.Published;
            _history = result.Published && result.HasExactInverse ? result : null;
            _redo = false;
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

    private async Task HistoryAsync()
    {
        if (_edit is not null || _saving || _retained || _history is null ||
            !_owner.CanApplyInverse(_history)) return;
        _saving = true;
        LastSave = null;
        _status.Text = "Сохранение отмены/повтора…";
        UpdateControls();
        try
        {
            LastSave = _field is null
                ? _owner.ApplyInverseAsync(_history, PublishConfirmed)
                : _owner.ApplyNumericInverseAsync(_history, PublishConfirmed);
            var result = await LastSave;
            _retained = !result.Published;
            _history = result.Published && result.HasExactInverse ? result : null;
            if (result.Published) _redo = !_redo;
            _status.Text = result.Published ? "Подтверждено SQL." :
                result.UnknownCommit ? "Исход COMMIT неизвестен. Требуется сверка." :
                "Отмена/повтор не применены. Требуется сверка.";
        }
        catch (Exception ex) { _status.Text = ex.Message; }
        finally { _saving = false; UpdateControls(); }
    }

    private void PublishConfirmed(SqlNoteWriteBaseline original)
    {
        if (original.PositionId != _id || _field is not null) throw new InvalidOperationException("Wrong note receipt.");
        PublishText(Text(original));
    }

    private void PublishConfirmed(SqlScopedNumericCell original)
    {
        if (original.PositionId != _id || original.Field != _field) throw new InvalidOperationException("Wrong numeric receipt.");
        PublishText(original.InputText);
    }

    private void PublishText(string text)
    {
        _shownText = text;
        Input.Text = text;
    }

    internal void PublishObserved(SqlNoteWriteBaseline original)
    {
        if (_edit is not null || _saving || _retained)
            throw new InvalidOperationException("Readback must not replace protected input.");
        PublishConfirmed(original);
        UpdateControls();
    }

    internal void PublishObserved(SqlScopedNumericCell original)
    {
        if (_edit is not null || _saving || _retained)
            throw new InvalidOperationException("Readback must not replace protected input.");
        PublishConfirmed(original);
        UpdateControls();
    }

    internal void UpdateControls()
    {
        Input.IsReadOnly = _edit is null || _saving || _retained;
        EditButton.IsEnabled = _edit is null && !_saving && !_retained && CanEdit();
        SaveButton.IsEnabled = _edit is not null && !_saving;
        CancelButton.IsEnabled = _edit is not null && !_saving;
        HistoryButton.Content = _redo ? "Повторить правку" : "Отменить правку";
        HistoryButton.IsEnabled = _edit is null && !_saving && !_retained &&
            _history is not null && _owner.CanApplyInverse(_history);
    }
}
