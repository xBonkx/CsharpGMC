using System.ComponentModel;
using System.Globalization;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

/// <summary>SQL Server KS print requisites: legacy edit or an exact owned projection with field-specific edits.</summary>
public partial class KsRequisitesWindow : Window
{
    private readonly string _connectionString;
    private readonly long _contractId;
    private readonly Func<bool>? _legacyAdmission;
    private readonly bool _reportSnapshotOnly;
    private sealed record OwnedRead(string Nonce, AllContractActsWindow.OwnedPrintRequisitesTarget Print,
        Func<SqlWriteFeedCursor?> CurrentFloor);
    private readonly OwnedRead? _owned;
    private bool LegacyAdmissionCurrent => _legacyAdmission?.Invoke() ?? true;
    private string _revision = "";
    private SqlServerKsRequisites.Values? _loaded;
    private bool _saving;
    private bool _closed;
    private readonly CancellationTokenSource _readLifetime = new();

    public KsRequisitesWindow(string connectionString, long contractId, Func<bool>? legacyAdmission = null)
    {
        _connectionString = connectionString;
        _contractId = contractId;
        _legacyAdmission = legacyAdmission;
        InitializeComponent();
        Loaded += OnLoaded;
    }

    internal KsRequisitesWindow(string connectionString, long contractId, string nonce,
        AllContractActsWindow.OwnedPrintRequisitesTarget print, Func<SqlWriteFeedCursor?> currentFloor)
        : this(connectionString, contractId)
    {
        _owned = new(nonce, print, currentFloor);
        SaveButton.Visibility = Visibility.Collapsed;
        SitePartBox.MaxLength = 255;
        CustNameBox.MaxLength = SqlKsCustomerSignerCommand.MaxNameLength;
        SitePartBox.TextChanged += (_, _) => UpdateOwnedButtons();
        CustNameBox.TextChanged += (_, _) => UpdateOwnedButtons();
        CustPostBox.TextChanged += (_, _) => UpdateOwnedButtons();
        CustOrgBox.TextChanged += (_, _) => UpdateOwnedButtons();
        ReferenceWindowOperation.ProtectOwnerCloseWhile(this, () => _saving || _attempt is { Confirmed: null });
        RequisitesNote.Text = "Печатные данные выбранного договора. Значения можно выделить и скопировать.";
    }

    internal static KsRequisitesWindow FromReportSnapshot(SqlServerKsRequisites.Values report) => new(report);

    private KsRequisitesWindow(SqlServerKsRequisites.Values report)
    {
        _connectionString = string.Empty;
        _contractId = 0;
        _reportSnapshotOnly = true;
        InitializeComponent();
        SetFieldsReadOnly();
        DisplayValues(report);
        RequisitesFields.IsEnabled = true;
        SaveButton.IsEnabled = false;
        SaveButton.Visibility = UndoSitePartButton.Visibility = Visibility.Collapsed;
        RequisitesNote.Text = "Реквизиты из снимка открытой КС-3. Только просмотр; не все поля используются в каждом шаблоне.";
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        if (_owned is { } owned) { await LoadOwnedAsync(owned); return; }
        if (!LegacyAdmissionCurrent) { StatusText.Text = "Контекст КС изменился. Откройте окно заново."; return; }
        StatusText.Text = "Чтение реквизитов SQL Server…";
        try
        {
            var token = _readLifetime.Token;
            var (values, revision) = await Task.Run(() =>
                SqlServerKsRequisites.ReadSnapshot(_connectionString, _contractId, token), token);
            if (_closed || !IsLoaded || !LegacyAdmissionCurrent) return;
            _loaded = values;
            _revision = revision;
            DisplayValues(values);
            RequisitesFields.IsEnabled = !string.IsNullOrWhiteSpace(_revision);
            SaveButton.IsEnabled = RequisitesFields.IsEnabled;
            StatusText.Text = string.Empty;
        }
        catch (Exception ex)
        {
            if (!_closed) StatusText.Text = "Ошибка загрузки: " + ex.Message;
        }
    }

    private void DisplayValues(SqlServerKsRequisites.Values values)
    {
        ObjectTitle.Text = values.ObjectName;
        CustomerFullBox.Text = values.CustomerFull;
        SiteFullBox.Text = values.SiteFull;
        SitePartBox.Text = values.SitePart;
        CustOrgBox.Text = values.CustomerOrganization;
        CustPostBox.Text = values.CustomerPosition;
        CustNameBox.Text = values.CustomerName;
        SecondRoleBox.Text = values.SecondRole;
        SecondOrgBox.Text = values.SecondOrganization;
        SecondPostBox.Text = values.SecondPosition;
        SecondNameBox.Text = values.SecondName;
        WorkTitleBox.Text = values.WorkTitle;
        WorksStartBox.Text = values.WorksStart;
    }

    private async Task LoadOwnedAsync(OwnedRead owned)
    {
        const string changed = "Контекст КС изменился. Откройте окно заново.";
        if (owned.CurrentFloor() is not { } start || !start.IsCompletedContinuationOf(owned.Print.Cursor))
        {
            StatusText.Text = changed;
            return;
        }
        StatusText.Text = "Чтение печатных реквизитов…";
        try
        {
            var token = _readLifetime.Token;
            var (values, cursor, editable, signerEditable, signerStatus) = await SqlServerKsRequisites.ReadOwnedEditableSnapshotAsync(
                _connectionString, owned.Nonce, _contractId, owned.Print.ObjectId, owned.Print.AgreementId, start, token);
            if (_closed || !IsLoaded) return;
            if (values.ObjectId != owned.Print.ObjectId || !cursor.IsCompletedContinuationOf(start) ||
                !cursor.IsCompletedContinuationOf(owned.CurrentFloor()))
            {
                StatusText.Text = changed;
                return;
            }
            PublishOwned(values, cursor, editable, signerEditable, signerStatus);
        }
        catch (OperationCanceledException) when (_closed) { }
        catch (Exception ex)
        {
            if (!_closed) StatusText.Text = "Ошибка загрузки реквизитов: " + ex.Message;
        }
    }

    private void SetFieldsReadOnly()
    {
        foreach (var box in new TextBox[] { CustomerFullBox, SiteFullBox, SitePartBox, CustOrgBox, CustPostBox,
            CustNameBox, SecondRoleBox, SecondOrgBox, SecondPostBox, SecondNameBox, WorkTitleBox, WorksStartBox })
            box.IsReadOnly = true;
    }

    // The export warning has already read and admitted these fields in an
    // owned Snapshot. The normal save path still proves the cursor and rereads.
    internal void PublishPreparedOwned(SqlServerKsRequisites.Values values, SqlWriteFeedCursor cursor,
        SqlKsSitePartCommand.Basis? editable, SqlKsCustomerSignerCommand.Basis? signerEditable,
        SqlKsCustomerSignerCommand.ReadOnlyReason signerStatus)
    {
        if (_owned is not { } owned || values.ObjectId != owned.Print.ObjectId ||
            !cursor.IsCompletedContinuationOf(owned.Print.Cursor) ||
            !cursor.IsCompletedContinuationOf(owned.CurrentFloor()))
            throw new SqlWriteDependencyException("Изменился исходный документ для реквизитов КС.");
        Loaded -= OnLoaded;
        PublishOwned(values, cursor, editable, signerEditable, signerStatus);
    }

    private void PublishOwned(SqlServerKsRequisites.Values values, SqlWriteFeedCursor cursor,
        SqlKsSitePartCommand.Basis? editable, SqlKsCustomerSignerCommand.Basis? signerEditable,
        SqlKsCustomerSignerCommand.ReadOnlyReason signerStatus)
    {
        SetFieldsReadOnly();
        DisplayValues(values);
        _loaded = values;
        _displayed = cursor;
        _editable = editable;
        _signerEditable = signerEditable;
        RequisitesFields.IsEnabled = true;
        const string part = "Часть объекта относится только к этому приложению и не печатается в текущих шаблонах КС.";
        const string signer = "Реквизиты подписанта заказчика относятся ко всему договору, а не только к одному акту.";
        RequisitesNote.Text = (editable is not null, signerEditable is not null) switch
        {
            (true, true) => signer + " " + part + " Сохраняйте по одному полю.",
            (false, true) => signer + " Сохраняйте по одному полю.",
            (true, false) => part + " Реквизиты подписанта доступны только для просмотра.",
            _ => "Значения можно выделить и скопировать."
        };
        var signerExplanation = signerEditable is null ? SignerReadOnlyText(signerStatus) : null;
        foreach (var (box, field, _) in SignerFields())
        {
            var value = signerEditable?.Get(field);
            CustomerSignerEditor.ApplyLimit(box, value);
            box.ToolTip = value is not null ? null : signerExplanation ??
                "SQL Server не подтвердил структуру этого поля для записи.";
        }
        StatusText.Text = editable is null && signerEditable is null
            ? "Только просмотр. " + signerExplanation : string.Empty;
        UpdateOwnedButtons();
    }

    private static string SignerReadOnlyText(SqlKsCustomerSignerCommand.ReadOnlyReason reason) => reason switch
    {
        SqlKsCustomerSignerCommand.ReadOnlyReason.AdapterNotEnabled =>
            "Сохранение реквизитов подписанта в этой установке не настроено.",
        SqlKsCustomerSignerCommand.ReadOnlyReason.DocumentIndexNotProved =>
            "Для сохранения реквизитов подписанта нужен индекс документов по договору. SQL Server его не подтвердил.",
        SqlKsCustomerSignerCommand.ReadOnlyReason.ActIndexNotProved =>
            "Для сохранения реквизитов подписанта нужен индекс актов по документу. SQL Server его не подтвердил.",
        SqlKsCustomerSignerCommand.ReadOnlyReason.ContractNotEligible =>
            "Редактирование реквизитов подписанта возможно в открытом основном договоре без приложений и подписанных КС.",
        _ => "SQL Server не подтвердил структуру базы для безопасного сохранения реквизитов подписанта."
    };

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_reportSnapshotOnly) return;
        if (_owned is { } owned) { await SaveOwnedAsync(owned); return; }
        if (_closed || _saving || _loaded is null || string.IsNullOrWhiteSpace(_revision) || !SaveButton.IsEnabled) return;
        if (!LegacyAdmissionCurrent)
        {
            _revision = "";
            RequisitesFields.IsEnabled = SaveButton.IsEnabled = false;
            StatusText.Text = "Контекст КС изменился. Откройте окно заново.";
            return;
        }
        var start = WorksStartBox.Text.Trim();
        if (start.Length > 0 && !DateTime.TryParseExact(start, "dd.MM.yyyy",
                CultureInfo.GetCultureInfo("ru-RU"), DateTimeStyles.None, out _))
        {
            StatusText.Text = "Дата начала работ должна быть в формате дд.мм.гггг.";
            return;
        }
        var values = _loaded with
        {
            CustomerFull = CustomerFullBox.Text.Trim(),
            SiteFull = SiteFullBox.Text.Trim(),
            SitePart = SitePartBox.Text.Trim(),
            CustomerOrganization = CustOrgBox.Text.Trim(),
            CustomerPosition = CustPostBox.Text.Trim(),
            CustomerName = CustNameBox.Text.Trim(),
            SecondRole = SecondRoleBox.Text.Trim(),
            SecondOrganization = SecondOrgBox.Text.Trim(),
            SecondPosition = SecondPostBox.Text.Trim(),
            SecondName = SecondNameBox.Text.Trim(),
            WorkTitle = WorkTitleBox.Text.Trim(),
            WorksStart = start
        };
        var revision = _revision;
        _saving = true;
        RequisitesFields.IsEnabled = false;
        SaveButton.IsEnabled = false;
        StatusText.Text = "Сохранение…";
        try
        {
            var result = await Task.Run(() =>
                SqlServerKsRequisites.Save(_connectionString, _contractId, values, revision));
            if (_closed) return;
            if (!result.Saved)
            {
                _revision = "";
                StatusText.Text = (result.Error ?? "Не удалось сохранить реквизиты.") +
                    " Откройте окно заново перед повторной записью.";
                return;
            }
            _revision = result.Revision;
            _loaded = values;
            StatusText.Text = "Реквизиты сохранены.";
        }
        catch (Exception ex)
        {
            _revision = "";
            if (_closed) return;
            StatusText.Text = "Сохранение не подтверждено: " + ex.Message +
                ". Откройте окно заново и проверьте данные.";
        }
        finally
        {
            _saving = false;
            if (!_closed)
            {
                RequisitesFields.IsEnabled = LegacyAdmissionCurrent && !string.IsNullOrWhiteSpace(_revision);
                SaveButton.IsEnabled = RequisitesFields.IsEnabled;
            }
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_saving)
        {
            e.Cancel = true;
            StatusText.Text = "Дождитесь подтверждения сохранения реквизитов.";
        }
        else if (_attempt is { Confirmed: null })
        {
            e.Cancel = true;
            StatusText.Text = "Сначала нажмите «Сверить запись».";
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _readLifetime.Cancel();
        _readLifetime.Dispose();
        base.OnClosed(e);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
