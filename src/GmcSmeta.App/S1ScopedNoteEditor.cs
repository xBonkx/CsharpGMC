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
    private readonly SqlProcurementField? _procurementField;
    private sealed record SupplierOption(SqlSupplierChoice? Choice)
    {
        public override string ToString() => Choice?.Name ?? "(без поставщика)";
    }
    private readonly ComboBox? _supplierBox;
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

    internal S1ScopedNoteEditor(SqlScopedNoteOwner owner, SqlProcurementFieldOriginal original,
        IReadOnlyList<SqlSupplierChoice>? supplierChoices = null)
        : this(owner, original.PositionId, null, original.InputText, original.Field, supplierChoices) { }

    private S1ScopedNoteEditor(SqlScopedNoteOwner owner, long id, SqlPositionNumericField? field, string text,
        SqlProcurementField? procurementField = null, IReadOnlyList<SqlSupplierChoice>? supplierChoices = null)
    {
        _owner = owner;
        _field = field;
        _procurementField = procurementField;
        _shownText = text;
        _id = id;
        Input.Text = text;
        Children.Add(new TextBlock { Text = $"{(procurementField is { } pf ? Caption(pf) : Caption(field))} позиции {_id}" });
        Children.Add(Input);
        if (procurementField == SqlProcurementField.Supplier)
        {
            _supplierBox = new ComboBox { IsEditable = false, IsEnabled = false };
            _supplierBox.Items.Add(new SupplierOption(null));
            foreach (var choice in supplierChoices ?? [])
                _supplierBox.Items.Add(new SupplierOption(choice));
            Children.Add(_supplierBox);
        }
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
        if (_supplierBox is not null) _supplierBox.SelectionChanged += (_, _) => UpdateControls();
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

    private static string Caption(SqlProcurementField field) => field switch
    {
        SqlProcurementField.FactCost => "Фактическая цена",
        SqlProcurementField.Note => "Примечание закупки",
        SqlProcurementField.OrderRef => "Номер заказа",
        SqlProcurementField.InvoiceRef => "Номер счёта",
        SqlProcurementField.DueDate => "Дата поставки",
        SqlProcurementField.Stage => "Этап закупки",
        SqlProcurementField.Supplier => "Поставщик",
        _ => throw new ArgumentOutOfRangeException(nameof(field))
    };

    internal void SelectSupplier(long? supplierId)
    {
        if (_supplierBox is null || _edit is null) throw new InvalidOperationException("Active supplier editor required.");
        _supplierBox.SelectedItem = _supplierBox.Items.Cast<SupplierOption>().Single(o => o.Choice?.Id == supplierId);
    }

    private bool CanEdit() => _procurementField is { } procurement ? _owner.CanEditProcurement(_id, procurement) :
        _field is { } field ? _owner.CanEditNumeric(_id, field) : _owner.CanEdit(_id);

    private void Begin()
    {
        if (_edit is not null || _saving || _retained || !CanEdit()) return;
        try
        {
            _edit = _procurementField is { } procurement ? _owner.BeginProcurementEdit(_id, procurement) :
                _field is { } field ? _owner.BeginNumericEdit(_id, field) : _owner.BeginEdit(_id);
            if (_supplierBox is not null)
            {
                var oldId = (long?)_edit.Procurement!.Value.Value;
                _supplierBox.SelectedItem = _supplierBox.Items.Cast<SupplierOption>().SingleOrDefault(o => o.Choice?.Id == oldId);
                _supplierBox.Focus();
            }
            else
            {
                Input.IsReadOnly = false;
                Input.Focus();
            }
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
            LastSave = _procurementField == SqlProcurementField.Supplier
                ? _owner.AssignSupplierAsync(_edit, (_supplierBox!.SelectedItem as SupplierOption ??
                    throw new InvalidOperationException("Выберите существующего поставщика.")).Choice, PublishConfirmed)
                : _procurementField is not null
                    ? _owner.SaveProcurementAsync(_edit, Input.Text, DateTime.Today, PublishConfirmed)
                    : _field is null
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
            LastSave = _procurementField is not null
                ? _owner.ApplyProcurementInverseAsync(_history, PublishConfirmed)
                : _field is null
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
        if (original.PositionId != _id || _field is not null || _procurementField is not null) throw new InvalidOperationException("Wrong note receipt.");
        PublishText(Text(original));
    }

    private void PublishConfirmed(SqlScopedNumericCell original)
    {
        if (original.PositionId != _id || original.Field != _field) throw new InvalidOperationException("Wrong numeric receipt.");
        PublishText(original.InputText);
    }

    private void PublishConfirmed(SqlProcurementFieldOriginal original)
    {
        if (original.PositionId != _id || original.Field != _procurementField)
            throw new InvalidOperationException("Wrong procurement receipt.");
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

    internal void PublishObserved(SqlProcurementFieldOriginal original)
    {
        if (_edit is not null || _saving || _retained)
            throw new InvalidOperationException("Readback must not replace protected input.");
        PublishConfirmed(original);
        UpdateControls();
    }

    internal void UpdateControls()
    {
        Input.IsReadOnly = _supplierBox is not null || _edit is null || _saving || _retained;
        if (_supplierBox is not null) _supplierBox.IsEnabled = _edit is not null && !_saving && !_retained;
        EditButton.IsEnabled = _edit is null && !_saving && !_retained && CanEdit();
        SaveButton.IsEnabled = _edit is not null && !_saving && (_supplierBox is null || _supplierBox.SelectedItem is SupplierOption);
        CancelButton.IsEnabled = _edit is not null && !_saving;
        HistoryButton.Content = _redo ? "Повторить правку" : "Отменить правку";
        HistoryButton.IsEnabled = _edit is null && !_saving && !_retained &&
            _history is not null && _owner.CanApplyInverse(_history);
    }
}
