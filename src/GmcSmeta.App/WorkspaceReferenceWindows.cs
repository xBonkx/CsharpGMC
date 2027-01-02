using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>Own legal entities; edits do not rewrite historical contracts or replace their signatories.</summary>
public sealed partial class CompanyWindow : Window
{
    private readonly string _connectionString;
    private readonly Func<bool>? _legacyAdmission;
    internal sealed record OwnedCompanyRead(string Nonce, SqlWriteFeedCursor Displayed, Func<SqlWriteFeedCursor?> Current);
    private readonly OwnedCompanyRead? _ownedCompanies;
    private SqlWriteFeedCursor? _companiesCursor;
    private readonly ListBox _list = new() { Width = 220, DisplayMemberPath = "Name" };
    private readonly Dictionary<string, TextBox> _fields = [];
    private readonly Image _logoView = new() { Height = 86, Width = 250, Stretch = System.Windows.Media.Stretch.Uniform };
    private byte[]? _logo;
    private IReadOnlyList<SqlServerWorkspaceNavigation.CompanyEntry> _companies = [];
    private string _revision = "";
    private long _editingId;
    private bool _loading;
    private bool _dirty;
    private readonly ReferenceWindowOperation _operation = new();
    private CancellationTokenSource? _readCancellation;
    private bool _closed;

    private static readonly (string Id, string Title, bool Multiline)[] Columns =
    [
        ("Name","Название",false), ("Address","Адрес",true), ("InnKpp","ИНН / КПП",false),
        ("Phone","Телефон",false), ("Email","E-mail",false), ("Vat","НДС, %",false),
        ("LegalFull","Для КС: полное юр. наименование",true),
        ("SignerPost","Для КС: должность подписанта",false),
        ("SignerName","Для КС: ФИО подписанта",false)
    ];

    public CompanyWindow(string connectionString, Func<bool>? legacyAdmission = null)
        : this(connectionString, legacyAdmission, null) { }

    internal CompanyWindow(string connectionString, Func<bool>? legacyAdmission, OwnedCompanyRead? ownedCompanies)
    {
        _connectionString = connectionString;
        _legacyAdmission = legacyAdmission;
        _ownedCompanies = ownedCompanies;
        _companiesCursor = ownedCompanies?.Displayed;
        var readOnly = ownedCompanies is not null;
        Title = "Наши организации"; Width = 860; Height = 620;
        MinWidth = 750; MinHeight = 420; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        WorkspaceWindowUi.ApplyChrome(this);
        var root = new DockPanel { Margin = LayoutSpacing.Get("LayoutFormDialogMargin") };
        Content = root;
        var heading = WorkspaceWindowUi.Heading(Title);
        DockPanel.SetDock(heading, Dock.Top);
        root.Children.Add(heading);
        var hint = WorkspaceWindowUi.Hint(readOnly
            ? "Телефон и E-mail можно изменить при подтверждённых реквизитах. Остальные поля только для просмотра."
            : "Реквизиты выводятся в КП и КС. Существующие документы не переназначаются.");
        DockPanel.SetDock(hint, Dock.Top); root.Children.Add(hint);

        var refresh = WorkspaceWindowUi.Button("Обновить", async (_, _) => await LoadAsync());
        var close = WorkspaceWindowUi.Button("Закрыть", (_, _) => Close());
        var save = WorkspaceWindowUi.Button("Сохранить", async (_, _) => await SaveAsync());
        var footer = readOnly ? OwnedContactFooter(save,refresh,close,hint) : WorkspaceWindowUi.Buttons(save,refresh,close);
        footer.Margin = LayoutSpacing.Get("LayoutFormFooterGap");
        DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);

        var layout = new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(232) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var left = new DockPanel { Margin = LayoutSpacing.Get("LayoutFormPairGap") };
        Grid.SetColumn(left, 0); layout.Children.Add(left);
        var add=WorkspaceWindowUi.Button("Добавить",(_,_)=>New());
        var delete=WorkspaceWindowUi.Button("Удалить",async (_,_)=>await DeleteAsync());
        _newCompanyButton=readOnly?add:null;
        _deleteCompanyButton=readOnly?delete:null;
        if(readOnly) add.IsEnabled=delete.IsEnabled=false;
        var leftButtons=WorkspaceWindowUi.Buttons(add,delete);
        DockPanel.SetDock(leftButtons,Dock.Bottom); left.Children.Add(leftButtons);
        left.Children.Add(_list);

        // The left pane already owns the 12-DIP inter-pane gap.
        var form = new Grid();
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(195) });
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < Columns.Length; i++)
        {
            var col = Columns[i];
            form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = col.Title, Margin = LayoutSpacing.Get("LayoutReferenceFormCaptionGap"),
                VerticalAlignment = VerticalAlignment.Top, TextWrapping = TextWrapping.Wrap };
            Grid.SetRow(label, i); Grid.SetColumn(label, 0); form.Children.Add(label);
            var entry = new TextBox { Margin = LayoutSpacing.Get("LayoutReferenceFormFieldGap"),
                IsReadOnly = readOnly, AcceptsReturn = col.Multiline, TextWrapping = col.Multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
                MinHeight = col.Multiline ? 60 : 32, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            _fields[col.Id] = entry;
            entry.TextChanged += (_, _) => { if (!_loading) { _dirty = true; UpdateContactActions(); } };
            Grid.SetRow(entry, i); Grid.SetColumn(entry, 1); form.Children.Add(entry);
        }
        form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var logoCaption = new TextBlock { Text = "Логотип КП", Margin = LayoutSpacing.Get("LayoutReferenceFormCaptionGap") };
        Grid.SetColumn(logoCaption, 0); Grid.SetRow(logoCaption, Columns.Length);
        form.Children.Add(logoCaption);
        var logoControls = new StackPanel { Margin = LayoutSpacing.Get("LayoutPreviewNoticeInset") };
        logoControls.Children.Add(ReferenceWindowUi.LogoPreview(_logoView));
        var chooseLogo=WorkspaceWindowUi.Button("Выбрать…",async (_,_)=>await PickLogoAsync());
        WorkspaceWindowUi.StyleButton(chooseLogo,icon:"IconLabelUpload");
        var clearLogo=WorkspaceWindowUi.Button("Убрать",(_,_) =>
        {
            if(!CanClearLogo()) { UpdateContactActions(); return; }
            _logo=null; _logoView.Source=null; _dirty=true; UpdateContactActions();
        });
        WorkspaceWindowUi.StyleButton(clearLogo,icon:"IconLabelX");
        var logoButtons=WorkspaceWindowUi.Buttons(chooseLogo,clearLogo);
        if(readOnly)
        {
            _chooseCompanyLogo=chooseLogo; _clearCompanyLogo=clearLogo;
            chooseLogo.IsEnabled=clearLogo.IsEnabled=false;
        }
        logoButtons.HorizontalAlignment=HorizontalAlignment.Left;logoButtons.Margin=LayoutSpacing.Get("LayoutCompactTopGap");
        logoControls.Children.Add(logoButtons);
        Grid.SetColumn(logoControls, 1); Grid.SetRow(logoControls, Columns.Length);
        form.Children.Add(logoControls);
        var scroll = new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetColumn(scroll, 1); layout.Children.Add(scroll);
        root.Children.Add(layout);

        _list.SelectionChanged += (_, _) =>
        {
            if (_loading || _operation.IsBusy || _list.SelectedItem is not SqlServerWorkspaceNavigation.CompanyEntry company) return;
            if (_ownedCompanies is { } owned && !OwnedCompanyOwnerCurrent(owned))
            {
                ClearOwnedCompanyDisplay();
                return;
            }
            if (_dirty)
            {
                MessageBox.Show(this, "Сначала сохраните изменения организации или отмените их кнопкой «Обновить».",
                    Title, MessageBoxButton.OK, MessageBoxImage.Information);
                _loading = true;
                _list.SelectedItem = _companies.FirstOrDefault(c => c.Id == _editingId);
                _loading = false;
                return;
            }
            Show(company);
        };
        Closing += (_, e) =>
        {
            if(_pendingContact is not null) { e.Cancel=true; return; }
            if (_operation.IsBusy && _readCancellation is null) { e.Cancel = true; return; }
            if (_dirty && MessageBox.Show(this, "Закрыть без сохранения изменённых реквизитов?",
                Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                e.Cancel = true;
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _readCancellation?.Cancel();
        };
        if(readOnly) ReferenceWindowOperation.ProtectOwnerCloseWhile(this,()=>_pendingContact is not null);
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync(long? selectId = null)
    {
        if (_closed) return;
        using var operation = _operation.TryEnter(this);
        if (operation is null) return;
        using var cancellation = new CancellationTokenSource();
        _readCancellation = cancellation;
        try
        {
            if (_ownedCompanies is { } owned)
            {
                if(_pendingContact is { } pending) await ResolveOwnedContactAsync(pending,cancellation.Token);
                else
                {
                    if(_dirty && MessageBox.Show(this,"Сбросить несохранённые контакты?",Title,
                        MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
                    await LoadOwnedCompaniesAsync(owned,cancellation.Token);
                }
            }
            else await LoadCoreAsync(selectId, cancellation.Token);
        }
        catch(Exception ex)
        {
            if(!_closed && !cancellation.IsCancellationRequested) WorkspaceWindowUi.Error(this,ex,"Организации");
        }
        finally { _readCancellation = null; UpdateContactActions(); }
    }

    private bool OwnedCompanyOwnerCurrent(OwnedCompanyRead owned) =>
        !_closed && ReferenceEquals(_ownedCompanies, owned) && _companiesCursor is { } displayed &&
        owned.Current() is { } live &&
        (live.IsCompletedContinuationOf(displayed) || displayed.IsCompletedContinuationOf(live));

    private SqlWriteFeedCursor RequireOwnedCompaniesFloor(OwnedCompanyRead owned, SqlWriteFeedCursor? retained)
    {
        if (_closed || retained is null || owned.Current() is not { } live)
            throw new System.Data.DBConcurrencyException("Снимок организаций недоступен. Откройте справочник заново.");
        return SqlFeedSnapshot.RequireRecoveryBasis(retained, live)!;
    }

    private async Task<SqlServerWorkspaceNavigation.OwnedCompanySnapshot>
        ReadOwnedCompaniesCurrentAsync(OwnedCompanyRead owned,CancellationToken token,bool verifyReceipt=false,
            SqlCompanyCreateCommand? creation=null,SqlWriteReceipt? creationReceipt=null)
    {
        var floor=RequireOwnedCompaniesFloor(owned,_companiesCursor);
        var result=await SqlServerWorkspaceNavigation.ReadOwnedCompaniesAsync(_connectionString,owned.Nonce,floor,token,verifyReceipt,creation,creationReceipt);
        token.ThrowIfCancellationRequested();
        if(_closed || !result.Cursor.IsCompletedContinuationOf(RequireOwnedCompaniesFloor(owned,floor)))
            throw new System.Data.DBConcurrencyException("Список обновился. Нажмите «Обновить».");
        return result;
    }

    private async Task LoadOwnedCompaniesAsync(OwnedCompanyRead owned,CancellationToken token)
    {
        try { PublishOwnedCompanies(owned,await ReadOwnedCompaniesCurrentAsync(owned,token)); }
        catch(Exception ex)
        {
            if (_closed || token.IsCancellationRequested) return;
            ClearOwnedCompanyDisplay();
            if (!_closed) WorkspaceWindowUi.Error(this,ex,"Организации");
        }
    }

    private void PublishOwnedCompanies(OwnedCompanyRead owned,
        SqlServerWorkspaceNavigation.OwnedCompanySnapshot result)
    {
        var selection=_editingId;
        _companiesCursor=result.Cursor;
        _contactCapability=result.ContactEditable;
        _createCapability=result.CreateEditable;
        _deleteCapability=result.DeleteEditable;
        _metadataCapability=result.MetadataEditable;
        _creatingCompany=false;
        _loading=true;
        _dirty=false;
        _companies=result.Rows;
        _list.ItemsSource=_companies;
        if(!OwnedCompanyOwnerCurrent(owned)) { ClearOwnedCompanyDisplay(); return; }
        _list.SelectedItem=_companies.FirstOrDefault(c=>c.Id==selection)??_companies.FirstOrDefault();
        _loading=false;
        if(!OwnedCompanyOwnerCurrent(owned)) ClearOwnedCompanyDisplay();
        else if(_list.SelectedItem is SqlServerWorkspaceNavigation.CompanyEntry item) Show(item);
        else if(_createCapability && _pendingContact is null) New();
        else
        {
            // Empty directory is still an authoritative snapshot, not an
            // unavailable owner. Retain the proven creation capability.
            _loading=true;
            _editingId=0;
            foreach(var field in _fields.Values) field.Clear();
            _logo=null; _logoView.Source=null;
            _loading=false;
            UpdateContactActions();
        }
    }

    private void ClearOwnedCompanyDisplay()
    {
        _loading = true;
        _companies = [];
        _contactCapability=false;
        _createCapability=false;
        _deleteCapability=false;
        _metadataCapability=false;
        _creatingCompany=false;
        _dirty=false;
        _editingId = 0;
        _list.ItemsSource = null;
        foreach (var field in _fields.Values) field.Clear();
        _logo = null;
        _logoView.Source = null;
        _loading = false;
        UpdateContactActions();
    }

    private bool LegacyAdmissionCurrent => _ownedCompanies is null && !_closed &&
        (_legacyAdmission?.Invoke() ?? MainWindow.LegacyServiceAdmissionCurrent(this, _connectionString));

    private async Task LoadCoreAsync(long? selectId = null, CancellationToken token = default)
    {
        if (!LegacyAdmissionCurrent) { _revision = ""; return; }
        if (_dirty)
        {
            if (MessageBox.Show(this, "Сбросить несохранённые изменения организации?",
                Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        }
        if (!LegacyAdmissionCurrent) { _revision = ""; return; }
        _revision = "";
        try
        {
            var tuple = await Task.Run(() =>
            {
                SqlServerWorkspace.RequirePilotDatabase(_connectionString);
                token.ThrowIfCancellationRequested();
                using var conn = token.CanBeCanceled
                    ? SqlServerDatabase.OpenAsync(_connectionString, token).GetAwaiter().GetResult()
                    : SqlServerDatabase.Open(_connectionString);
                string Revision() => token.CanBeCanceled
                    ? SqlServerDatabase.RevisionAsync(conn, token).GetAwaiter().GetResult()
                    : SqlServerDatabase.Revision(conn);
                var before = Revision();
                if (string.IsNullOrWhiteSpace(before))
                    throw new System.Data.DBConcurrencyException("Ревизия справочника отсутствует.");
                var rows = SqlServerWorkspaceNavigation.ReadCompanies(conn, token);
                if (before != Revision())
                    throw new System.Data.DBConcurrencyException("Организации изменены другим клиентом. Обновите список.");
                token.ThrowIfCancellationRequested();
                return (Rows: rows, Revision: before);
            }, token);
            if (_closed || token.IsCancellationRequested) return;
            if (!LegacyAdmissionCurrent) return;
            _loading = true;
            _dirty = false;
            _companies = tuple.Rows;
            _revision = tuple.Revision;
            _list.ItemsSource = _companies;
            _list.SelectedItem = _companies.FirstOrDefault(c => c.Id == (selectId ?? _editingId)) ??
                _companies.FirstOrDefault();
            _loading = false;
            if (_list.SelectedItem is SqlServerWorkspaceNavigation.CompanyEntry selected) Show(selected);
            else New();
        }
        catch (Exception ex)
        {
            _loading = false; _revision = "";
            if (!_closed && !token.IsCancellationRequested) WorkspaceWindowUi.Error(this, ex, "Организации");
        }
    }

    private void Show(SqlServerWorkspaceNavigation.CompanyEntry entry)
    {
        _loading = true;
        _editingId = entry.Id;
        _creatingCompany=false;
        _fields["Name"].Text = entry.Name; _fields["Address"].Text = entry.Address;
        _fields["InnKpp"].Text = entry.InnKpp; _fields["Phone"].Text = entry.Phone;
        _fields["Email"].Text = entry.Email; _fields["Vat"].Text = entry.VatRate.ToString("0.############################", CultureInfo.GetCultureInfo("ru-RU"));
        _fields["LegalFull"].Text = entry.LegalFull; _fields["SignerPost"].Text = entry.SignerPost;
        _fields["SignerName"].Text = entry.SignerName;
        _logo = entry.Logo?.ToArray();
        _ = RenderLogoAsync();
        _dirty = false;
        _loading = false;
        UpdateContactActions();
    }

    private void New()
    {
        if(_ownedCompanies is not null && !CanStartCompanyCreation()) return;
        if (_dirty)
        {
            MessageBox.Show(this, "Сначала сохраните изменения или нажмите «Обновить».",
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        _loading = true; _list.SelectedIndex = -1;
        _editingId = 0;
        _creatingCompany=_ownedCompanies is not null;
        foreach (var field in _fields.Values) field.Clear();
        _fields["Vat"].Text = "22";
        _logo = null; _logoView.Source = null;
        _dirty = false; _loading = false;
        UpdateContactActions();
        _fields["Name"].Focus();
    }

    private async Task RenderLogoAsync()
    {
        _logoView.Source = null;
        if (_closed || _logo is not { Length: > 0 } bytes) return;
        try
        {
            var preview = await Task.Run(() =>
            {
                using var stream = new MemoryStream(bytes, writable: false);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = 500; // Preview only; keep original bytes for documents.
                bitmap.StreamSource = stream;
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            });
            // A new selection, import, clear or close supersedes this preview.
            if (!_closed && ReferenceEquals(_logo, bytes) &&
                (_ownedCompanies is null || OwnedCompanyOwnerCurrent(_ownedCompanies)))
                _logoView.Source = preview;
        }
        catch (Exception)
        {
            // A malformed legacy logo is not a reason to destroy its original bytes.
            if (!_closed && ReferenceEquals(_logo, bytes))
                _logoView.Source = null;
        }
    }

    private async Task PickLogoAsync()
    {
        if(_ownedCompanies is not null && !CanEditCompanyLogo()) return;
        using var operation = _operation.TryEnter(this);
        if (operation is null) return;
        var dialog = CreateLogoPicker();
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var path = dialog.FileName;
            var imported = await Task.Run(() => ReadLogoImage(path));
            if(_ownedCompanies is not null && !CanEditCompanyLogo()) return;
            _logo = imported.Bytes;
            _logoView.Source = imported.Bitmap;
            _dirty = true;
            UpdateContactActions();
        }
        catch (Exception ex) { WorkspaceWindowUi.Error(this, ex, "Логотип"); }
    }

    internal static OpenFileDialog CreateLogoPicker() =>
        IsolatedFileDialogPolicy.Apply(new OpenFileDialog
        {
            Title = "Логотип для КП",
            Filter = "Изображения (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp"
        });

    internal static (byte[] Bytes, BitmapFrame Bitmap) ReadLogoImage(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length > 5_000_000)
            throw new ArgumentException("Выберите изображение размером не более 5 МБ.");
        var bytes = new byte[checked((int)file.Length)];
        file.ReadExactly(bytes);
        using var stream = new MemoryStream(bytes, writable: false);
        var bitmap = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        if (bitmap.PixelWidth == 0 || bitmap.PixelHeight == 0)
            throw new ArgumentException("Файл не является корректным изображением.");
        bitmap.Freeze();
        return (Bytes: bytes, Bitmap: bitmap);
    }

    private SqlServerWorkspaceNavigation.CompanyEntry? CaptureCompanyEditor(SqlServerWorkspaceNavigation.CompanyEntry? previous,bool preserveDisplayedName=false)
    {
        var rawVat = _fields["Vat"].Text.Trim().Replace('.', ',');
        if (!decimal.TryParse(rawVat, NumberStyles.Number, CultureInfo.GetCultureInfo("ru-RU"), out var vat))
        {
            MessageBox.Show(this, "Укажите корректный НДС, %.", Title);
            return null;
        }
        return new SqlServerWorkspaceNavigation.CompanyEntry(
            _editingId, preserveDisplayedName?_fields["Name"].Text:_fields["Name"].Text.Trim(), _fields["Address"].Text,
            _fields["InnKpp"].Text, _fields["Phone"].Text, _fields["Email"].Text, vat,
            _fields["LegalFull"].Text, _fields["SignerPost"].Text, _fields["SignerName"].Text,
            previous?.Order ?? _companies.Count, previous?.Uses ?? 0)
        { Logo = _logo?.ToArray() };
    }

    private async Task SaveAsync()
    {
        if(_ownedCompanies is not null) { await SaveOwnedContactsAsync(false); return; }
        using var operation = _operation.TryEnter(this);
        if (operation is null || !RequireRevision()) return;
        var revision = _revision;
        var previous = _companies.FirstOrDefault(c => c.Id == _editingId);
        if(CaptureCompanyEditor(previous) is not { } company) return;
        var vat=company.VatRate;
        // Preserve the actual SQL FLOAT (or NULL), not the decimal display projection.
        var originalVat = previous is not null && vat == previous.VatRate ? previous.NativeVatRate : null;
        if (!LegacyAdmissionCurrent) return;
        _revision = ""; // The displayed basis is consumed even if readback cannot start.
        try
        {
            var saved = await Task.Run(() =>
                SqlServerWorkspaceReferenceWrites.SaveCompany(_connectionString, company, revision, originalVat));
            _dirty = false;
            _editingId = saved;
            await LoadCoreAsync(saved);
        }
        catch (Exception ex)
        {
            _revision = "";
            WorkspaceWindowUi.Error(this, new InvalidOperationException(ex.Message +
                "\nЗапись не подтверждена. Перед повтором обновите список и проверьте данные.", ex), "Сохранение организации");
        }
    }

    private bool RequireRevision()
    {
        if (LegacyAdmissionCurrent && !string.IsNullOrWhiteSpace(_revision)) return true;
        _revision = "";
        MessageBox.Show(this, "Сначала обновите список и проверьте состояние записи на сервере.", Title);
        return false;
    }

    private bool ConfirmCompanyDeletion(SqlServerWorkspaceNavigation.CompanyEntry item)
    {
        if (item.Uses > 0 || item.AgreementUses > 0)
        {
            MessageBox.Show(this,
                $"«{item.Name}»: документов — {item.Uses}, юридических договоров — {item.AgreementUses}. Удаление запрещено.",
                "Организации", MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }
        return StyledMessageBox.ConfirmDelete(this, "Организации", $"Удалить «{item.Name}»?");
    }

    private async Task DeleteAsync()
    {
        if(_ownedCompanies is not null) { await SaveOwnedContactsAsync(false,delete:true); return; }
        using var operation = _operation.TryEnter(this);
        if (operation is null || !RequireRevision()) return;
        var revision = _revision;
        if (_dirty)
        {
            MessageBox.Show(this, "Сначала сохраните или отмените изменения.",
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (_editingId == 0) return;
        var item = _companies.FirstOrDefault(c => c.Id == _editingId);
        if (item is null) return;
        if(!ConfirmCompanyDeletion(item)) return;
        if (!LegacyAdmissionCurrent || revision != _revision || _editingId != item.Id) return;
        _revision = "";
        try
        {
            await Task.Run(() =>
                SqlServerWorkspaceReferenceWrites.DeleteCompany(_connectionString, item.Id, revision));
            _editingId = 0;
            await LoadCoreAsync();
        }
        catch (Exception ex)
        {
            _revision = "";
            WorkspaceWindowUi.Error(this, new InvalidOperationException(ex.Message +
                "\nУдаление не подтверждено. Перед повтором обновите список и проверьте данные.", ex), "Удаление организации");
        }
    }
}

/// <summary>Customer tags: immutable keys, editable names, six Python behaviour flags, usage checks.</summary>
public sealed class TagsWindow : Window
{
    private readonly string _connectionString;
    private readonly Func<bool>? _legacyAdmission;
    private readonly string? _scopedNonce;
    private readonly Func<SqlWriteFeedCursor?>? _liveTagCursor;
    private SqlWriteFeedCursor? _scopedObservedCursor;
    private SqlTagUpdateCommand.Snapshot? _scopedBasis;
    private readonly Guid _tagSession = Guid.NewGuid();
    private readonly OrderedWriteGate _tagOrder = new();
    private sealed record PendingTag(SqlTagUpdateCommand Command, SqlWriteFeedCursor Cursor,
        SqlWriteExecutionResult? Confirmed = null, bool UndoNote = false);
    private sealed record ConfirmedTagNote(SqlTagUpdateCommand Command, SqlWriteExecutionResult Result, long TagId);
    private PendingTag? _pendingTag;
    private ConfirmedTagNote? _tagNoteUndo, _tagNoteRedo;
    private readonly Button _saveButton;
    private readonly Button _undoNoteButton, _redoNoteButton;
    private readonly Button _refreshButton;
    private readonly Button _newButton;
    private readonly Button _deleteButton;
    private readonly ListBox _list = new() { Width = 230, DisplayMemberPath = "Name" };
    private readonly TextBox _name = new() { MinHeight = 32 };
    private readonly TextBox _note = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
        Height = 60, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBlock _usage = WorkspaceWindowUi.Hint("");
    private readonly Dictionary<string, CheckBox> _rules = [];
    private IReadOnlyList<SqlServerWorkspaceNavigation.TagEntry> _tags = [];
    private string _revision = "";
    private long _editingId;
    private bool _loading;
    private bool _dirty;
    private readonly ReferenceWindowOperation _operation = new();
    private CancellationTokenSource? _readCancellation;
    private bool _closed;

    private static readonly (string Key, string Caption)[] Rules =
    [
        ("vat_top", "НДС сверху — цены без НДС; внизу итог и НДС"),
        ("num_manual", "Нумерация по оригиналу заказчика"),
        ("basis", "Столбец «Обоснование»"),
        ("ks_dns", "Формы КС-2 / КС-3 ДНС"),
        ("ds_per_act", "Дополнительное соглашение в каждом акте"),
        ("round_rows", "Округлять строки до копеек (Excel)")
    ];

    public TagsWindow(string connectionString) : this(connectionString, null) { }

    internal TagsWindow(string connectionString, string? ownedSchema32Nonce, Func<bool>? legacyAdmission = null,
        SqlWriteFeedCursor? displayed = null, Func<SqlWriteFeedCursor?>? liveTagCursor = null)
    {
        if (ownedSchema32Nonce is not null)
        {
            SqlWriteClientAdmission.RequireOwnedFixtureTarget(connectionString, ownedSchema32Nonce);
            if (displayed is not { IsPartial: false } || liveTagCursor is null)
                throw new SqlWriteDependencyException("Нет полного исходного снимка тегов S-01.");
        }
        _scopedNonce = ownedSchema32Nonce;
        _scopedObservedCursor = displayed;
        _liveTagCursor = liveTagCursor;
        _connectionString = connectionString;
        _legacyAdmission = legacyAdmission;
        Title = "Теги заказчиков"; Width = 830; Height = 560;
        MinWidth = 700; MinHeight = 480; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        WorkspaceWindowUi.ApplyChrome(this);
        var root = new DockPanel { Margin = WorkspaceWindowUi.Pad };
        Content = root;
        var heading = WorkspaceWindowUi.Heading(Title);
        DockPanel.SetDock(heading, Dock.Top);
        root.Children.Add(heading);
        var hint = WorkspaceWindowUi.Hint(
            "Тег задаёт правила формы заказчика. На объекте он применяется к новым документам; уже созданные не меняются.");
        DockPanel.SetDock(hint, Dock.Top); root.Children.Add(hint);

        _saveButton = WorkspaceWindowUi.Button("Сохранить", async (_, _) => await SaveAsync());
        _refreshButton = WorkspaceWindowUi.Button("Обновить", async (_, _) => await LoadAsync());
        _undoNoteButton = WorkspaceWindowUi.Button("Отменить правку примечания", async (_, _) => await UndoScopedNoteAsync());
        _redoNoteButton = WorkspaceWindowUi.Button("Вернуть правку примечания", async (_, _) => await ChangeScopedNoteHistoryAsync(undo: false));
        _undoNoteButton.Visibility = _redoNoteButton.Visibility = Visibility.Collapsed;
        var buttons = WorkspaceWindowUi.Buttons(_saveButton, _undoNoteButton, _redoNoteButton, _refreshButton,
            WorkspaceWindowUi.Button("Закрыть", (_, _) => Close()));
        buttons.Margin = LayoutSpacing.Get("LayoutDialogFieldTopGap");
        DockPanel.SetDock(buttons, Dock.Bottom); root.Children.Add(buttons);
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(242) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var left = new DockPanel { Margin = LayoutSpacing.Get("LayoutFormPairGap") };
        Grid.SetColumn(left, 0); body.Children.Add(left);
        _newButton = WorkspaceWindowUi.Button("Новый тег", (_, _) => New());
        _deleteButton = WorkspaceWindowUi.Button("Удалить", async (_, _) => await DeleteAsync());
        var manage = WorkspaceWindowUi.Buttons(_newButton,_deleteButton);
        DockPanel.SetDock(manage, Dock.Bottom); left.Children.Add(manage);
        left.Children.Add(_list);

        var right = new StackPanel();
        right.Children.Add(DynamicFormLayout.Secondary("Название", "LayoutFormGroupHeadingGap"));
        right.Children.Add(_name);
        right.Children.Add(DynamicFormLayout.Secondary("Правила", "LayoutReferenceGroupHeadingGap"));
        foreach (var (key, caption) in Rules)
        {
            var cb = new CheckBox { Content = new TextBlock { Text=caption, TextWrapping=TextWrapping.Wrap }, Margin = LayoutSpacing.Get("LayoutFormGroupHeadingGap") };
            System.Windows.Automation.AutomationProperties.SetName(cb,caption);
            _rules[key] = cb; right.Children.Add(cb);
        }
        right.Children.Add(DynamicFormLayout.Secondary("Примечание", "LayoutReferenceNoteHeadingGap"));
        right.Children.Add(_note);
        _usage.Margin = LayoutSpacing.Get("LayoutCompactFooterGap");
        right.Children.Add(_usage);
        void MarkDirty()
        {
            if (_loading) return;
            _dirty = true;
            UpdateScopedControls();
        }
        _name.TextChanged += (_, _) => MarkDirty();
        _note.TextChanged += (_, _) => MarkDirty();
        foreach (var cb in _rules.Values)
        {
            cb.Checked += (_, _) => MarkDirty();
            cb.Unchecked += (_, _) => MarkDirty();
        }
        var scroll = new ScrollViewer { Content = right, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetColumn(scroll, 1); body.Children.Add(scroll);
        root.Children.Add(body);

        _list.SelectionChanged += (_, _) =>
        {
            if (_loading || _operation.IsBusy || _pendingTag is not null || _list.SelectedItem is not SqlServerWorkspaceNavigation.TagEntry tag) return;
            if (_dirty)
            {
                MessageBox.Show(this, "Сначала сохраните изменения тега или нажмите «Обновить».",
                    Title, MessageBoxButton.OK, MessageBoxImage.Information);
                _loading = true;
                _list.SelectedItem = _tags.FirstOrDefault(t => t.Id == _editingId);
                _loading = false;
                return;
            }
            Show(tag);
        };
        if (_scopedNonce is not null)
            ReferenceWindowOperation.ProtectOwnerCloseWhile(this,
                () => _pendingTag is not null || _operation.IsBusy && _readCancellation is null);
        Closing += (_, e) =>
        {
            if (_pendingTag is not null) { e.Cancel = true; return; }
            if (_operation.IsBusy && _readCancellation is null) { e.Cancel = true; return; }
            if (_dirty && MessageBox.Show(this, "Закрыть без сохранения изменений тега?",
                Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                e.Cancel = true;
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _readCancellation?.Cancel();
        };
        Loaded += async (_, _) => await LoadAsync();
        UpdateScopedControls();
    }

    private async Task LoadAsync(long? selectId = null)
    {
        if (_closed) return;
        using var operation = _operation.TryEnter(this);
        if (operation is null) return;
        if (_pendingTag is { } pending)
        {
            try { await ResolveScopedTagAsync(pending); }
            catch (Exception ex) { if (!_closed) WorkspaceWindowUi.Error(this, ex, "Сверка записи тега"); }
            finally { UpdateScopedControls(); }
            return;
        }
        using var cancellation = new CancellationTokenSource();
        _readCancellation = cancellation;
        try { await LoadCoreAsync(selectId, cancellation.Token); }
        finally { _readCancellation = null; }
    }

    private bool LegacyAdmissionCurrent => !_closed && _scopedNonce is null &&
        (_legacyAdmission?.Invoke() ?? MainWindow.LegacyServiceAdmissionCurrent(this, _connectionString));

    private SqlWriteFeedCursor RequireTagReadFloor()
    {
        var live = _liveTagCursor?.Invoke();
        if (_scopedObservedCursor is not { IsPartial: false } retained || live is not { IsPartial: false })
            throw new SqlWriteDependencyException("Контекст тегов изменился. Откройте окно заново.");
        return SqlFeedSnapshot.RequireRecoveryBasis(retained, live)!;
    }

    private async Task LoadCoreAsync(long? selectId = null, CancellationToken token = default)
    {
        if (_scopedNonce is null && !LegacyAdmissionCurrent) { _revision = ""; return; }
        if (_dirty)
        {
            if (MessageBox.Show(this, "Сбросить несохранённые изменения тега?",
                Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        }
        if (_scopedNonce is null && !LegacyAdmissionCurrent) { _revision = ""; return; }
        _revision = "";
        _scopedBasis = null;
        try
        {
            if (_scopedNonce is { } nonce)
            {
                // A failed refresh revokes the writable basis, not the last accepted cursor.
                var floor = RequireTagReadFloor();
                var scoped = await SqlTagUpdateCommand.CaptureOwnedSchema32Async(_connectionString, nonce, token, floor);
                if (_closed || token.IsCancellationRequested) return;
                if (!scoped.Cursor.IsCompletedContinuationOf(floor) ||
                    !scoped.Cursor.IsCompletedContinuationOf(RequireTagReadFloor()))
                    throw new SqlWriteDependencyException("Список тегов устарел. Повторите обновление.");
                _scopedBasis = scoped;
                // Refresh retains only an exact own confirmed postimage;
                // other employees' native name/rules/note cannot be overwritten.
                if (!IsCurrentTagHistory(_tagNoteUndo, scoped)) _tagNoteUndo = null;
                if (!IsCurrentTagHistory(_tagNoteRedo, scoped)) _tagNoteRedo = null;
                PublishTagRows(scoped.Rows, "", selectId);
                _scopedObservedCursor = scoped.Cursor;
                return;
            }
            var tuple = await Task.Run(() =>
            {
                SqlServerWorkspace.RequirePilotDatabase(_connectionString);
                token.ThrowIfCancellationRequested();
                using var conn = token.CanBeCanceled
                    ? SqlServerDatabase.OpenAsync(_connectionString, token).GetAwaiter().GetResult()
                    : SqlServerDatabase.Open(_connectionString);
                string Revision() => token.CanBeCanceled
                    ? SqlServerDatabase.RevisionAsync(conn, token).GetAwaiter().GetResult()
                    : SqlServerDatabase.Revision(conn);
                var before = Revision();
                if (string.IsNullOrWhiteSpace(before))
                    throw new System.Data.DBConcurrencyException("Ревизия справочника отсутствует.");
                var rows = SqlServerWorkspaceNavigation.ReadTags(conn, token);
                if (before != Revision())
                    throw new System.Data.DBConcurrencyException("Теги изменены другим клиентом. Обновите список.");
                token.ThrowIfCancellationRequested();
                return (Rows: rows, Revision: before);
            }, token);
            if (_closed || token.IsCancellationRequested) return;
            if (!LegacyAdmissionCurrent) return;
            PublishTagRows(tuple.Rows, tuple.Revision, selectId);
        }
        catch (Exception ex)
        {
            _loading = false; _revision = ""; _scopedBasis = null;
            if (!_closed && !token.IsCancellationRequested) WorkspaceWindowUi.Error(this, ex, "Теги");
        }
        finally { UpdateScopedControls(); }
    }

    private void PublishTagRows(IReadOnlyList<SqlServerWorkspaceNavigation.TagEntry> rows, string revision, long? selectId,
        Action? requireCurrent = null)
    {
        requireCurrent?.Invoke();
        _loading = true;
        try
        {
            _dirty = false;
            _tags = rows; _revision = revision;
            _list.ItemsSource = _tags;
            requireCurrent?.Invoke();
            _list.SelectedItem = _tags.FirstOrDefault(t => t.Id == (selectId ?? _editingId)) ??
                _tags.FirstOrDefault();
            requireCurrent?.Invoke();
        }
        finally { _loading = false; }
        if (_list.SelectedItem is SqlServerWorkspaceNavigation.TagEntry selected) Show(selected);
        else ResetTagDraft();
        requireCurrent?.Invoke();
        UpdateScopedControls();
    }

    private bool TagDraftTextValid() =>
        _editingId != 0 || WorkspaceReferencePolicy.HasValidTagText(_name.Text.Trim(), _note.Text);

    private void UpdateScopedControls()
    {
        if (_scopedNonce is null || _closed) return;
        var pending = _pendingTag is not null;
        var editable = !pending && _scopedBasis is not null;
        _saveButton.IsEnabled = editable && TagDraftTextValid();
        _undoNoteButton.Visibility = _tagNoteUndo?.TagId == _editingId ? Visibility.Visible : Visibility.Collapsed;
        _redoNoteButton.Visibility = _tagNoteRedo?.TagId == _editingId ? Visibility.Visible : Visibility.Collapsed;
        _undoNoteButton.IsEnabled = editable && !_dirty && _tagNoteUndo?.TagId == _editingId;
        _redoNoteButton.IsEnabled = editable && !_dirty && _tagNoteRedo?.TagId == _editingId;
        _newButton.IsEnabled = editable;
        _deleteButton.IsEnabled = editable && _editingId > 0;
        _refreshButton.Content = pending ? "Сверить запись…" : "Обновить";
        _list.IsEnabled = !pending && _scopedBasis is not null;
        _name.IsReadOnly = _note.IsReadOnly = !editable;
        foreach (var check in _rules.Values) check.IsEnabled = editable;
    }

    private void Show(SqlServerWorkspaceNavigation.TagEntry tag)
    {
        _loading = true;
        _editingId = tag.Id; _name.Text = tag.Name; _note.Text = tag.Note;
        using var json = JsonDocument.Parse(string.IsNullOrWhiteSpace(tag.Rules) ? "{}" : tag.Rules);
        foreach (var (key, check) in _rules)
            check.IsChecked = TagRuleChecked(json.RootElement, key);
        _usage.Text = $"Документов с тегом: {tag.Documents}; объектов: {tag.Objects}";
        _dirty = false;
        _loading = false;
        UpdateScopedControls();
    }

    private static bool TagRuleChecked(JsonElement rules, string key) =>
        rules.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;

    private bool KeepsVisibleTagRules(string original)
    {
        using var json = JsonDocument.Parse(string.IsNullOrWhiteSpace(original) ? "{}" : original);
        return _rules.All(rule => (rule.Value.IsChecked == true) == TagRuleChecked(json.RootElement, rule.Key));
    }

    private void New()
    {
        if (_scopedNonce is not null && (_pendingTag is not null || _scopedBasis is null)) return;
        if (_dirty)
        {
            MessageBox.Show(this, "Сначала сохраните изменения или нажмите «Обновить».",
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        ResetTagDraft();
        _name.Focus();
    }

    private void ResetTagDraft()
    {
        _loading = true; _list.SelectedIndex = -1;
        _editingId = 0; _name.Clear(); _note.Clear();
        foreach (var checkbox in _rules.Values) checkbox.IsChecked = false;
        _usage.Text = "Новый тег: сохраните, чтобы назначить его объекту или документу.";
        _dirty = false; _loading = false;
        UpdateScopedControls();
    }

    private async Task SaveAsync()
    {
        if (_scopedNonce is not null && !TagDraftTextValid())
        {
            UpdateScopedControls();
            return;
        }
        using var operation = _operation.TryEnter(this);
        if (operation is null || !RequireRevision()) return;
        var revision = _revision;
        var old = _tags.FirstOrDefault(t => t.Id == _editingId);
        var rules = JsonSerializer.Serialize(_rules.ToDictionary(pair => pair.Key,
            pair => pair.Value.IsChecked == true));
        var entry = new SqlServerWorkspaceNavigation.TagEntry(
            _editingId, old?.Key ?? "", _name.Text.Trim(), rules, _note.Text,
            old?.Documents ?? 0, old?.Objects ?? 0);
        try
        {
            if (_scopedNonce is { } nonce)
            {
                if (_scopedBasis is not { } basis)
                    throw new InvalidOperationException("Нет исходного снимка S-01.");
                SqlTagUpdateCommand command;
                if (old is not null && _name.Text == old.Name && KeepsVisibleTagRules(old.Rules))
                {
                    if (entry.Note == old.Note) { _dirty = false; return; }
                    command = SqlTagUpdateCommand.CreateNote(nonce, basis.Cursor, old, entry.Note, Guid.NewGuid(), _tagSession);
                }
                else
                    command = _editingId==0
                        ? SqlTagUpdateCommand.CreateNew(nonce,basis.Cursor,entry,Guid.NewGuid(),_tagSession)
                        : SqlTagUpdateCommand.Create(nonce, basis.Cursor,
                            old ?? throw new InvalidOperationException("Нет исходного тега S-01."), entry, Guid.NewGuid(), _tagSession);
                await SaveScopedTagAsync(command, basis.Cursor, basis);
                return;
            }
            if (!LegacyAdmissionCurrent) return;
            _revision = ""; // The displayed basis is consumed even if readback cannot start.
            var saved = await Task.Run(() =>
                SqlServerWorkspaceReferenceWrites.SaveTag(_connectionString, entry, revision));
            _dirty = false;
            _editingId = saved;
            await LoadCoreAsync(saved);
        }
        catch (Exception ex)
        {
            _revision = "";
            if (_pendingTag is null) _scopedBasis = null;
            if (!_closed) WorkspaceWindowUi.Error(this, new InvalidOperationException(ex.Message +
                (_pendingTag is not null ? "\nИспользуйте «Сверить запись…»; введённые данные сохранены на экране." :
                "\nЗапись не подтверждена. Перед повтором обновите список и проверьте данные."), ex), "Сохранение тега");
        }
        finally { UpdateScopedControls(); }
    }

    private async Task UndoScopedNoteAsync() => await ChangeScopedNoteHistoryAsync(undo: true);

    private bool IsCurrentTagHistory(ConfirmedTagNote? own, SqlTagUpdateCommand.Snapshot snapshot)
    {
        if (own is null || !SqlWriteReceipt.IsConfirmed(_tagSession, own.Command.Intent, own.Result)) return false;
        var proof = own.Command.AssessReadback(snapshot, own.Result);
        return proof.Matches && proof.SelectedId == own.TagId;
    }

    private async Task ChangeScopedNoteHistoryAsync(bool undo)
    {
        var own = undo ? _tagNoteUndo : _tagNoteRedo;
        if (_scopedNonce is null || _closed || _dirty || _pendingTag is not null ||
            _scopedBasis is not { } basis || own is null || own.TagId != _editingId) return;
        using var operation = _operation.TryEnter(this);
        if (operation is null) return;
        try
        {
            // Inverting the latest confirmed inverse is Redo; it has its own
            // operation/receipt and all the same dependency/owner checks.
            var command = own.Command.CreateNoteInverse(_tagSession, own.Result, basis, Guid.NewGuid());
            await SaveScopedTagAsync(command, basis.Cursor, basis, undoNote: undo);
        }
        catch (Exception ex)
        {
            if (_pendingTag is null && !_closed)
            {
                _scopedBasis = null;
                _tagNoteUndo = _tagNoteRedo = null;
                UpdateScopedControls();
                // Only a read: a stale own history cannot be submitted again.
                await LoadCoreAsync(own.TagId);
            }
            if (!_closed) WorkspaceWindowUi.Error(this, ex,
                undo ? "Отмена правки примечания" : "Возврат правки примечания");
        }
        finally { UpdateScopedControls(); }
    }

    private void RequireTagAttemptCurrent(PendingTag pending)
    {
        if (_closed || !IsLoaded || !ReferenceEquals(_pendingTag, pending))
            throw new SqlWriteDependencyException("Изменился владелец операции тега.");
    }

    private void RequireTagGeneration(SqlWriteFeedCursor cursor)
    {
        var floor = RequireTagReadFloor();
        // Another tag or document can advance the watermark. The writer's
        // existing native CAS protects its own fields; do not make that global.
        if (!cursor.IsCompletedContinuationOf(floor) && !floor.IsCompletedContinuationOf(cursor))
            throw new SqlWriteDependencyException("Изменилось поколение операции тега.");
    }

    private async Task SaveScopedTagAsync(SqlTagUpdateCommand command, SqlWriteFeedCursor cursor,
        SqlTagUpdateCommand.Snapshot displayed, bool undoNote = false)
    {
        if (!cursor.IsCompletedContinuationOf(displayed.Cursor))
            throw new SqlWriteDependencyException("Снимок выбора тега устарел.");
        var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(_tagSession, cursor.ProtocolEpoch,
            c => Task.FromResult(SqlWriteExecutor.ExecutePrepared(_connectionString,c))));
        var submitted = new PendingTag(command, cursor, UndoNote: undoNote);
        _pendingTag = submitted;
        ContractCellSaveQueue.Receipt ack;
        OrderedWriteGate.Ticket? reservation = null;
        try
        {
            UpdateScopedControls();
            RequireTagAttemptCurrent(submitted);
            if (!ReferenceEquals(_scopedBasis, displayed) || !ReferenceEquals(_list.ItemsSource, displayed.Rows))
                throw new SqlWriteDependencyException("Изменился показанный список тегов.");
            RequireTagGeneration(cursor);
            reservation = _tagOrder.Reserve();
            ack = await queue.EnqueueScoped(prepared, reservation);
        }
        catch
        {
            reservation?.DiscardIfUnused();
            if (reservation is null || !reservation.HasQueueAdmission) _pendingTag = null;
            throw;
        }
        finally { await queue.SealScopedAndDrainAsync(); }
        if (!ReferenceEquals(_pendingTag, submitted)) return;
        var result = ack.ScopedResult;
        var unknown = ack.RequiresScopedReconciliation(_tagSession, command.Intent);
        if (!unknown && !ack.Saved)
        {
            _pendingTag = null;
            throw new InvalidOperationException(ack.Error ?? (result is null ? "Запись не отправлена." : "Запись отклонена."));
        }
        if (!unknown && result is not null && SqlWriteReceipt.IsConfirmed(_tagSession, command.Intent, result))
            _pendingTag = submitted with { Confirmed = result };
        await ResolveScopedTagAsync(_pendingTag!);
    }

    private async Task ResolveScopedTagAsync(PendingTag pending)
    {
        RequireTagAttemptCurrent(pending);
        var nonce = _scopedNonce ?? throw new InvalidOperationException("Нет допуска S-01.");
        if (pending.Confirmed is null) RequireTagGeneration(pending.Cursor);
        var result = pending.Confirmed ?? await Task.Run(() =>
            SqlWriteExecutor.ReconcileOwnedSchema32(_connectionString, nonce, pending.Command.Intent));
        if (!ReferenceEquals(_pendingTag, pending)) return;
        // Do not settle or report a recovery result into another attempt or closed window.
        RequireTagAttemptCurrent(pending);
        if (SqlWriteReceipt.IsConfirmedNonApplication(_tagSession, pending.Command.Intent, result, journalOnly: true))
        {
            _pendingTag = null;
            _scopedBasis = null;
            throw new InvalidOperationException("Запись не выполнена. Введённые данные оставлены на экране.");
        }
        SqlWriteReceipt.RequireConfirmed(_tagSession,pending.Command.Intent,result);
        // Keep the confirmed receipt until readback succeeds. Refresh retries
        // only the read, never submits the command again.
        var accepted = pending with { Confirmed = result };
        _pendingTag = accepted;
        _scopedBasis = null;
        RequireTagAttemptCurrent(accepted);
        RequireTagGeneration(accepted.Cursor);
        var fresh = await pending.Command.CaptureReadbackAsync(_connectionString,result);
        void RequireReadbackCurrent()
        {
            RequireTagAttemptCurrent(accepted);
            if (!fresh.Cursor.IsCompletedContinuationOf(accepted.Cursor) ||
                !fresh.Cursor.IsCompletedContinuationOf(RequireTagReadFloor()))
                throw new SqlWriteDependencyException("Запись подтверждена SQL; список устарел. Повторите только сверку.");
        }
        RequireReadbackCurrent();
        var readback = pending.Command.AssessReadback(fresh, result);
        _editingId = readback.SelectedId ?? 0;
        try
        {
            PublishTagRows(fresh.Rows, "", readback.SelectedId, RequireReadbackCurrent);
            RequireReadbackCurrent();
            if (!ReferenceEquals(_list.ItemsSource, fresh.Rows))
                throw new SqlWriteDependencyException("Не подтверждён показанный список тегов.");
        }
        catch
        {
            if (!_closed && ReferenceEquals(_pendingTag, accepted) && ReferenceEquals(_tags, fresh.Rows))
            {
                _loading = true;
                try { _tags = []; _list.ItemsSource = null; }
                finally { _loading = false; }
            }
            throw;
        }
        _scopedBasis = fresh;
        _scopedObservedCursor = fresh.Cursor;
        _pendingTag = null;
        var own = pending.Command.IsNoteOnly && readback.Matches &&
            readback.SelectedId is long tagId ? new ConfirmedTagNote(pending.Command, result, tagId) : null;
        _tagNoteUndo = pending.UndoNote ? null : own;
        _tagNoteRedo = pending.UndoNote ? own : null;
        UpdateScopedControls();
        if (!readback.Matches)
            MessageBox.Show(this, "Запись тега подтверждена SQL, но текущие данные или история изменились. Показан актуальный список; не повторяйте операцию.",
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private bool RequireRevision()
    {
        if (_scopedNonce is not null)
            return _pendingTag is null && _scopedBasis is not null;
        if (LegacyAdmissionCurrent && !string.IsNullOrWhiteSpace(_revision)) return true;
        _revision = "";
        MessageBox.Show(this, "Сначала обновите список и проверьте состояние записи на сервере.", Title);
        return false;
    }

    private async Task DeleteAsync()
    {
        using var operation = _operation.TryEnter(this);
        if (operation is null || !RequireRevision()) return;
        var revision = _revision;
        if (_dirty)
        {
            MessageBox.Show(this, "Сначала сохраните или отмените изменения.",
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var item = _tags.FirstOrDefault(t => t.Id == _editingId);
        if (item is null) return;
        if (item.Documents > 0)
        {
            MessageBox.Show(this, $"Тег используется в {item.Documents} документах. Сначала уберите его в свойствах документов.",
                "Удаление тега", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try
        {
            if (_scopedNonce is { } nonce)
            {
                var basis=_scopedBasis ?? throw new InvalidOperationException("Нет исходного снимка S-01.");
                // Freeze the exact membership BEFORE the destructive confirmation.
                var confirmed=await SqlTagUpdateCommand.CaptureDeleteOwnedSchema32Async(_connectionString,nonce,basis.Cursor,item);
                if (!ConfirmTagDeletion(item, confirmed.Objects.Count)) return;
                var command=SqlTagUpdateCommand.CreateDelete(nonce,confirmed,Guid.NewGuid(),_tagSession);
                await SaveScopedTagAsync(command, confirmed.Cursor, basis);
                return;
            }
        }
        catch(Exception ex)
        {
            if(_pendingTag is null) _scopedBasis=null;
            if (!_closed) WorkspaceWindowUi.Error(this,ex,"Удаление тега");
            return;
        }
        finally { UpdateScopedControls(); }
        if (!ConfirmTagDeletion(item, item.Objects)) return;
        if (!LegacyAdmissionCurrent || revision != _revision || _editingId != item.Id) return;
        _revision = "";
        try
        {
            await Task.Run(() => SqlServerWorkspaceReferenceWrites.DeleteTag(
                _connectionString, item.Id, revision));
            _editingId = 0; await LoadCoreAsync();
        }
        catch (Exception ex)
        {
            _revision = "";
            WorkspaceWindowUi.Error(this, new InvalidOperationException(ex.Message +
                "\nУдаление не подтверждено. Перед повтором обновите список и проверьте данные.", ex), "Удаление тега");
        }
    }

    private bool ConfirmTagDeletion(SqlServerWorkspaceNavigation.TagEntry item, long objectCount) =>
        StyledMessageBox.ConfirmDelete(this, "Удаление тега",
            $"Удалить тег «{item.Name}»? У {objectCount} объектов будет снято наследование тега.");
}
