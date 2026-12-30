using System.ComponentModel;
using System.Data;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.Win32;

namespace GmcSmeta.App;

public partial class LetterEditorWindow : Window
{
    private readonly LettersArchive? _legacyArchive;
    private LettersArchive _archive => _legacyArchive ?? throw new InvalidOperationException("Доступен только просмотр.");
    private bool SnapshotOnly => _legacyArchive is null && _scopedDraft is null;
    private readonly string _connectionString;
    private LetterDocument _letter;
    private bool _loading;
    private bool _commitUncertain, _busy, _closed, _closeApproved, _revisionConflict;
    private long _numberRequest;
    private LetterSaveAttempt? _pendingSaveAttempt;
    private bool LegacyAdmissionCurrent => !SnapshotOnly && !_closed && MainWindow.LegacyServiceAdmissionCurrent(this, _connectionString);
    private void RequireLegacyAdmission()
    {
        if (!LegacyAdmissionCurrent)
            throw new DBConcurrencyException("Допуск к записи письма изменился. Откройте окно заново.");
    }

    private void MarkCommitUncertain(LetterCommitUncertainException ex, string? recovery = null)
    {
        _commitUncertain = true;
        _pendingSaveAttempt ??= ex.SaveAttempt;
        var historyHint = _pendingSaveAttempt is null
            ? "Закройте письмо и проверьте историю перед повторным открытием."
            : "Откройте «История…», чтобы сверить именно эту запись, не повторяя её.";
        MessageBox.Show(this, ex.Message + "\n" + historyHint +
            (recovery is null ? "" : "\n" + recovery),
            "Запись не подтверждена", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    public LetterEditorWindow(LettersArchive archive, LetterDocument letter, string connectionString)
        : this(archive, letter, connectionString, null) { }

    internal static LetterEditorWindow ViewSnapshot(LetterDocument letter, string plainBody) => new(null, letter, "", plainBody);

    private LetterEditorWindow(LettersArchive? archive, LetterDocument letter, string connectionString, string? plainBody,
        ScopedDraftEditor? scopedDraft=null,ScopedHistoryViewer? scopedHistory=null)
    {
        _scopedDraft=scopedDraft;
        _scopedHistoryOnly=scopedHistory;
        _legacyArchive = archive;
        _letter = letter;
        _loading = true;
        InitializeComponent();
        _connectionString = connectionString;
        LoadLetter(plainBody);
        if (SnapshotOnly)
        {
            foreach (UIElement action in EditorActions.Children)
            {
                if(action==CloseButton)continue;
                bool history=action==HistoryButton && ScopedHistoryCurrent;
                action.Visibility=history?Visibility.Visible:Visibility.Collapsed;
                action.IsEnabled=history;
            }
            NumberButton.Visibility = FormattingBar.Visibility = CompanyButton.Visibility = ObjectButton.Visibility =
                FileCommands.Visibility = CombineBox.Visibility = Visibility.Collapsed;
            NumberButton.IsEnabled=FormattingBar.IsEnabled=CompanyButton.IsEnabled=ObjectButton.IsEnabled=
                FileCommands.IsEnabled=CombineBox.IsEnabled=false;
            ReleasesLabel.Text = "Зарегистрированные выпуски:";
            Title += " · просмотр";
            StatusText.Text = $"Сохранённая версия {letter.Revision} · только просмотр. " +
                (letter.Sent is { } sent ? $"Отправлено {sent.Date} · {sent.Channel} · {sent.Destination}" : "Черновик.");
        }
        if(_scopedDraft is not null)ConfigureScopedDraftEditor();
        else if(_scopedHistoryOnly is not null)
        {
            ConfigureReadOnlyAttachmentOpen();ConfigureReadOnlyPreview();
        }
        Closed += (_, _) => { _closed = true; _numberRequest++; _scopedDraft?.Pending?.Command.ReleaseFileAppendLease(); };
        ReferenceWindowOperation.ProtectOwnerCloseWhile(this, () => _busy);
        PreviewKeyDown += async (_, args) =>
        {
            if (args.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
            { args.Handled = true; await RunAsync(async () => { await TrySaveAsync(); }); }
            if (args.Key == Key.Escape) { Close(); args.Handled = true; }
        };
    }

    private void LoadLetter(string? plainBody = null)
    {
        _loading = true;
        try
        {
            Title = "Письмо — " + (_letter.Number.Length > 0 ? _letter.Number : "новое");
            NumberBox.Text = _letter.Number;
            DateBox.Text = _letter.Date;
            ObjectBox.Text = _letter.Object;
            SubjectBox.Text = _letter.Subject;
            SenderBox.Text = _letter.Sender;
            RecipientBox.Text = _letter.Recipient;
            GreetingBox.Text = _letter.Greeting;
            SignerBox.Text = _letter.Signer;
            ScanMode.IsChecked = _letter.UseScan;
            BodyBox.Document = SnapshotOnly ? LettersPdf.PlainBody(plainBody ?? "") :
                _scopedDraft is not null ? ScopedDraftBody(plainBody) : LettersPdf.ReadBody(_letter.Body);
            ContextNote.Text = _letter.ContractId is not null ? "Привязка: " + _letter.ContractLabel : "";
            StatusText.Text = _letter.Sent is { } s
                ? $"Отправлено {s.Date} · {s.Channel} · {s.Destination}"
                : "Черновик · отправка учитывается вручную, программа ничего не отправляет";
            var sent = SnapshotOnly || _letter.Sent is not null;
            foreach (var box in new[] { NumberBox, DateBox, ObjectBox, SubjectBox,
                         SenderBox, RecipientBox, GreetingBox, SignerBox })
                box.IsReadOnly = sent;
            BodyBox.IsReadOnly = sent;
            ScanMode.IsEnabled = !sent;
            CompanyButton.IsEnabled = !sent;
            ObjectButton.IsEnabled = !sent && _letter.ObjectId is null && _letter.ContractId is null;
            BuildButton.IsEnabled = SendButton.IsEnabled = !sent;
            if (sent)
            {
                RoleBox.SelectedIndex = 2;
                RoleBox.IsEnabled = false;
            }
            RefreshFiles();
            if(_scopedDraft is not null)RefreshScopedDraftFields();
        }
        finally { _loading = false; }
    }

    private void RefreshFiles()
    {
        var selected = (FilesGrid.SelectedItem as LetterAttachment)?.Id;
        FilesGrid.ItemsSource = null;
        FilesGrid.ItemsSource = _letter.Files.ToArray();
        if (selected is not null) FilesGrid.SelectedItem = _letter.Files.FirstOrDefault(x => x.Id == selected);
        ReleasesBox.ItemsSource = null;
        ReleasesBox.ItemsSource = _letter.Releases.Select(x => x.Split('/').Last()).ToArray();
    }

    private async Task<bool> TrySaveAsync()
    {
        if(_scopedDraft is not null)return await TrySaveScopedDraftAsync();
        if (_commitUncertain || _revisionConflict) return false;
        try
        {
            RequireLegacyAdmission();
            if (_letter.Sent is null)
            {
                _letter.Date = DateBox.Text.Trim();
                _letter.Number = NumberBox.Text.Trim();
                _letter.Object = ObjectBox.Text.Trim();
                _letter.Subject = SubjectBox.Text.Trim();
                _letter.Sender = SenderBox.Text.Trim();
                _letter.Recipient = RecipientBox.Text.Trim();
                _letter.Greeting = GreetingBox.Text.Trim();
                _letter.Signer = SignerBox.Text.Trim();
                _letter.UseScan = ScanMode.IsChecked == true;
                _letter.Body = LettersPdf.SaveBody(BodyBox.Document);
            }
            RequireLegacyAdmission();
            await Task.Run(() => _archive.Sql.Save(_letter));
            _loading = true;
            NumberBox.Text = _letter.Number;
            Title = "Письмо — " + _letter.Number;
            _loading = false;
            return true;
        }
        catch (LetterCommitUncertainException ex)
        {
            _loading = false;
            MarkCommitUncertain(ex);
            return false;
        }
        catch (Exception exception)
        {
            if (exception is DBConcurrencyException) _revisionConflict = true;
            _loading = false;
            MessageBox.Show(this, exception.Message, "Письмо", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    private void Number_Changed(object sender, TextChangedEventArgs e)
    {
        if (!SnapshotOnly && !_loading && _letter.Sent is null &&
            (_scopedDraft is null || _scopedDraft.Basis.NumberingReady))
        {
            _numberRequest++; _letter.NumberAuto = false;
            if(_scopedDraft is {} draft)draft.NumberPreview=null;
        }
    }

    private void Date_LostFocus(object sender, RoutedEventArgs e)
    {
        if (SnapshotOnly || _loading || _busy || _closed || _letter.Sent is not null || !_letter.NumberAuto || _letter.Date == DateBox.Text.Trim()) return;
        AutoNumber_Click(sender, e);
    }

    private async void AutoNumber_Click(object sender, RoutedEventArgs e)
    {
        if (SnapshotOnly || _loading || _busy || _closed || _letter.Sent is not null || _commitUncertain || _revisionConflict) return;
        var draft=_scopedDraft;
        if(draft is not null && !ScopedNumberingCurrent)return;
        var basis=draft?.Basis;
        var date = DateBox.Text.Trim();
        var id = _letter.Id;
        var request = ++_numberRequest;
        try
        {
            var value = draft is null
                ?await Task.Run(() => _archive.Sql.SuggestNumber(date, id))
                :await SqlServerLetters.SuggestScopedDraftNumberAsync(_connectionString,basis!,date);
            if (_closed || _busy || request != _numberRequest || DateBox.Text.Trim() != date ||
                draft is not null && (!ScopedNumberingCurrent || !ReferenceEquals(draft.Basis,basis))) return;
            _loading = true;
            try
            {
                NumberBox.Text = value;
                _letter.NumberAuto = true;
                if(draft is not null)draft.NumberPreview=(basis!,date,value);
            }
            finally { _loading = false; }
        }
        catch (Exception ex)
        {
            if (!_closed && !_busy && request == _numberRequest && DateBox.Text.Trim() == date)
                MessageBox.Show(this, ex.Message, "Номер по дате", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static (long Id, string Name)? Select(Window owner, string title, IReadOnlyList<(long Id, string Name)> items)
    {
        if (items.Count == 0)
        {
            MessageBox.Show(owner, "В справочнике пока нет записей.", title);
            return null;
        }
        var dlg = new Window
        {
            Title = title, Owner = owner, Width = 520, Height = 410,
            MinWidth = 400, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = System.Windows.Media.Brushes.White
        };
        var root = new DockPanel { Margin = LayoutSpacing.Get("LayoutPreviewInset") };
        var ok = new Button { Content = "Выбрать", Padding = LayoutSpacing.Get("LayoutLetterPickerActionPadding"),
            HorizontalAlignment = HorizontalAlignment.Right, Margin = LayoutSpacing.Get("LayoutFormFooterGap") };
        var cancel = ModalFormKeyboard.Cancel();
        var footer = ModalFormKeyboard.Footer(ok, cancel);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        var list = new ListBox { ItemsSource = items.Select(x => $"{x.Id}: {x.Name}").ToArray() };
        list.SelectedIndex = 0;
        root.Children.Add(list);
        ok.Click += (_, _) => { if (list.SelectedIndex >= 0) dlg.DialogResult = true; };
        list.MouseDoubleClick += (_, _) => { if (list.SelectedIndex >= 0) dlg.DialogResult = true; };
        dlg.Content = root;
        ModalFormKeyboard.Configure(dlg, list, cancel, list, ok, cancel);
        return dlg.ShowDialog() == true ? items[list.SelectedIndex] : null;
    }

    private async void Company_Click(object sender, RoutedEventArgs e)
    => await RunAsync(async () =>
    {
        if (_letter.Sent is not null) return;
        try
        {
            var draft=_scopedDraft;
            var basis=draft?.Basis;
            bool Current()=>EditorWriteAdmissionCurrent && (draft is null || ReferenceEquals(draft.Basis,basis));
            var values=draft is not null
                ?await SqlServerLetters.ReadScopedDraftCompaniesAsync(_connectionString,basis!)
                :await Task.Run(() =>
                {
                    using var conn = SqlServerDatabase.Open(_connectionString);
                    SqlWriteClientAdmission.RequireLegacyWorkspace(conn);
                    return SqlServerAgreements.Companies(conn,sortByName:true);
                });
            if (!Current()) return;
            var choice = Select(this, "Наши организации", values.Select(v => (v.Id, v.Name)).ToArray());
            if (choice is null || !Current()) return;
            var co = values.First(v => v.Id == choice.Value.Id);
            SenderBox.Text = string.IsNullOrWhiteSpace(co.FullName) ? co.Name : co.FullName;
            SignerBox.Text = string.Join(' ', new[] { co.Position, co.Signer }.Where(s => !string.IsNullOrWhiteSpace(s)));
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Организация"); }
    });

    private async void Object_Click(object sender, RoutedEventArgs e)
    => await RunAsync(async () =>
    {
        if (_letter.Sent is not null || _letter.ObjectId is not null || _letter.ContractId is not null) return;
        try
        {
            var values = await Task.Run(() =>
            {
                using var conn = SqlServerDatabase.Open(_connectionString);
                SqlWriteClientAdmission.RequireLegacyWorkspace(conn);
                using var cmd = new SqlCommand(
                    "SELECT id,name,customer,customer_full,cust_post,cust_name FROM dbo.objects " +
                    "WHERE archived=0 ORDER BY name,id", conn);
                using var r = cmd.ExecuteReader();
                var rows = new List<(long Id, string Name, string Customer, string Full, string Post, string Person)>();
                while (r.Read())
                    rows.Add((SqlInteger.ReadInt64(r, 0), r.GetString(1),
                        r.IsDBNull(2) ? "" : r.GetString(2),
                        r.IsDBNull(3) ? "" : r.GetString(3),
                        r.IsDBNull(4) ? "" : r.GetString(4),
                        r.IsDBNull(5) ? "" : r.GetString(5)));
                return rows;
            });
            if (!LegacyAdmissionCurrent) return;
            var choice = Select(this, "Выбрать объект", values.Select(v => (v.Id, v.Name)).ToArray());
            if (choice is null || !LegacyAdmissionCurrent) return;
            var obj = values.First(v => v.Id == choice.Value.Id);
            ObjectBox.Text = obj.Name;
            _letter.ObjectId = obj.Id;
            if (string.IsNullOrWhiteSpace(RecipientBox.Text))
                RecipientBox.Text = string.Join("\n", new[] {
                    string.IsNullOrWhiteSpace(obj.Full) ? obj.Customer : obj.Full,
                    obj.Post, obj.Person }.Where(s => !string.IsNullOrWhiteSpace(s)));
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Объект"); }
    });

    private void Bold_Click(object sender, RoutedEventArgs e) =>
        EditingCommands.ToggleBold.Execute(null, BodyBox);
    private void Italic_Click(object sender, RoutedEventArgs e) =>
        EditingCommands.ToggleItalic.Execute(null, BodyBox);
    private void List_Click(object sender, RoutedEventArgs e) =>
        EditingCommands.ToggleNumbering.Execute(null, BodyBox);
    private void AlignLeft_Click(object sender, RoutedEventArgs e) =>
        EditingCommands.AlignLeft.Execute(null, BodyBox);
    private void AlignCenter_Click(object sender, RoutedEventArgs e) =>
        EditingCommands.AlignCenter.Execute(null, BodyBox);
    private void AlignJustify_Click(object sender, RoutedEventArgs e) =>
        EditingCommands.AlignJustify.Execute(null, BodyBox);

    private static void OpenPath(string path)
    {
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private LetterAttachment? SelectedFile => FilesGrid.SelectedItem as LetterAttachment;

    private async void FileAdd_Click(object sender, RoutedEventArgs e)
    => await RunAsync(async () =>
    {
        if (_scopedDraft is not null){await AddScopedDraftPdfAsync();return;}
        if (!await TrySaveAsync()) return;
        var kind = (RoleBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Приложение";
        if (_letter.Sent is not null) kind = "Подтверждение отправки";
        var dlg = new OpenFileDialog
        {
            Title = "Добавить PDF / изображения", Filter = "PDF и фото|*.pdf;*.png;*.jpg;*.jpeg",
            Multiselect = true
        };
        if (dlg.ShowDialog(this) != true) return;
        foreach (var path in dlg.FileNames)
        {
            try
            {
                RequireLegacyAdmission();
                await RunStaAsync(() => _archive.AddFile(_letter, path, kind));
            }
            catch (LetterCommitUncertainException ex) { MarkCommitUncertain(ex); break; }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Вложение"); if (ex is DBConcurrencyException) { _revisionConflict = true; break; } }
        }
        RefreshFiles();
    });

    private async void FileOpen_Click(object sender, RoutedEventArgs e)
    => await RunAsync(async () =>
    {
        if (SelectedFile is not { } f) return;
        if(_scopedDraft is not null || _scopedHistoryOnly is not null){await OpenScopedFileAsync(f);return;}
        try { OpenPath(await Task.Run(() => _archive.FilePath(f))); }
        catch (Exception ex) { if (ex is DBConcurrencyException) _revisionConflict = true; MessageBox.Show(this, ex.Message, "Вложение"); }
    }, allowReadOnly: true,allowHistorySnapshot:true);

    private async void FileRename_Click(object sender, RoutedEventArgs e)
    => await RunAsync(async () =>
    {
        if (_letter.Sent is not null || SelectedFile is not { } file) return;
        var draft=_scopedDraft;
        var basis=draft?.Basis;
        if(draft is not null && !ScopedFilesCurrent)return;
        var dialog = new PromptDialog("Название файла", "Название в письме и выдаче", file.Title) { Owner = this };
        var initialDisplay=dialog.RawValue;
        if (dialog.ShowDialog() != true || dialog.Value.Length == 0) return;
        if(draft is not null)
        {
            if(!ScopedFilesCurrent || !ReferenceEquals(draft.Basis,basis) || SelectedFile?.Id!=file.Id)return;
            var title=ScopedFileTitleInput(file.Title,initialDisplay,dialog.RawValue,dialog.Value);
            await TrySaveScopedDraftAsync(proposed=>ScopedFile(proposed,file.Id).Title=title);
            return;
        }
        var before = file.Title;
        file.Title = dialog.Value;
        if (!await TrySaveAsync()) file.Title = before;
        RefreshFiles();
    });

    private async void FileToggle_Click(object sender, RoutedEventArgs e)
    => await RunAsync(async () =>
    {
        if (_letter.Sent is not null || SelectedFile is not { } file) return;
        if(_scopedDraft is not null)
        {
            if(!ScopedFilesCurrent)return;
            await TrySaveScopedDraftAsync(proposed=>
            {
                var target=ScopedFile(proposed,file.Id);
                target.Included=!target.Included;
            });
            return;
        }
        file.Included = !file.Included;
        if (!await TrySaveAsync()) file.Included = !file.Included;
        RefreshFiles();
    });

    private async void FileUp_Click(object sender, RoutedEventArgs e) => await MoveAsync(-1);
    private async void FileDown_Click(object sender, RoutedEventArgs e) => await MoveAsync(1);
    private Task MoveAsync(int offset)
    => RunAsync(async () =>
    {
        if(_scopedDraft is {} draft)
        {
            if(!ScopedFilesCurrent || !draft.Basis.FileOrderReady || SelectedFile is not {} selected || offset is not (-1 or 1))return;
            var from=_letter.Files.FindIndex(f=>f.Id==selected.Id);
            var to=from+offset;
            if(from<0 || to<0 || to>=_letter.Files.Count)return;
            var neighbor=_letter.Files[to].Id;
            var moved=await TrySaveScopedDraftAsync(proposed=>
            {
                if(from>=proposed.Files.Count || to>=proposed.Files.Count ||
                    proposed.Files[from].Id!=selected.Id || proposed.Files[to].Id!=neighbor)
                    throw new SqlWriteDependencyException("Original file order changed.");
                (proposed.Files[from],proposed.Files[to])=(proposed.Files[to],proposed.Files[from]);
            });
            if(moved)FilesGrid.SelectedIndex=to;
            return;
        }
        var letter = _letter;
        var legacyFile = SelectedFile;
        if (letter.Sent is not null || !LegacyAdmissionCurrent ||
            LettersRules.FindAttachmentMove(letter.Files, legacyFile, offset) is not { } move) return;
        var (i, j) = move;
        var first = letter.Files[i];
        var adjacent = letter.Files[j];
        (letter.Files[i], letter.Files[j]) = (adjacent, first);
        var saved = await TrySaveAsync();
        if (!saved) (letter.Files[i], letter.Files[j]) = (first, adjacent);
        if (_closed || !ReferenceEquals(letter, _letter)) return;
        RefreshFiles();
        FilesGrid.SelectedItem = first;
    });

    private async void Releases_DoubleClick(object sender, MouseButtonEventArgs e)
    => await RunAsync(async () =>
    {
        var index = ReleasesBox.SelectedIndex;
        if (index < 0 || index >= _letter.Releases.Count) return;
        var relative = _letter.Releases[index];
        try { OpenPath(await Task.Run(() => _archive.ReleasePath(relative))); }
        catch (Exception ex) { if (ex is DBConcurrencyException) _revisionConflict = true; MessageBox.Show(this, ex.Message, "Архивный выпуск"); }
    }, allowReadOnly: true);

    private async void Save_Click(object sender, RoutedEventArgs e) => await RunAsync(async () => { await TrySaveAsync(); });

    private async void Preview_Click(object sender, RoutedEventArgs e)
    => await RunAsync(async () =>
    {
        if(_scopedDraft is not null || _scopedHistoryOnly is not null)
        {
            if(await PrepareScopedPreviewAsync() is {} preview)
                await Task.Run(()=>OpenPath(preview));
            return;
        }
        if (!await TrySaveAsync()) return;
        try
        {
            RequireLegacyAdmission();
            OpenPath(await RunStaAsync(() => _archive.Preview(_letter)));
        }
        catch (LetterCommitUncertainException ex) { MarkCommitUncertain(ex); }
        catch (Exception ex) { if (ex is DBConcurrencyException) _revisionConflict = true; MessageBox.Show(this, ex.Message, "Предпросмотр PDF"); }
    },allowReadOnly:SnapshotOnly,allowHistorySnapshot:true);

    private async Task<string?> BuildAsync()
    {
        if (!await TrySaveAsync()) return null;
        try
        {
            var combine = CombineBox.IsChecked == true;
            RequireLegacyAdmission();
            var folder = await RunStaAsync(() => _archive.Build(_letter, combine));
            RefreshFiles();
            OpenPath(folder);
            return _letter.Releases.Last();
        }
        catch (LetterCommitUncertainException ex)
        {
            MarkCommitUncertain(ex);
            return null;
        }
        catch (Exception ex)
        {
            if (ex is DBConcurrencyException) _revisionConflict = true;
            MessageBox.Show(this, ex.Message, "Собрать выдачу");
            return null;
        }
    }

    private async void Build_Click(object sender, RoutedEventArgs e) => await RunAsync(async () => { await BuildAsync(); });

    private async void Sent_Click(object sender, RoutedEventArgs e)
    => await RunAsync(async () =>
    {
        if (_letter.Sent is not null) return;
        // A fresh immutable release prevents sending a stale snapshot.
        var release = await BuildAsync();
        if (release is null) return;
        var (dialog, accepted) = CreateSendingDialog(this, _letter.Date, _letter.Recipient);
        if (dialog.ShowDialog() != true || accepted() is not { } sending) return;
        try
        {
            var sentDate = sending.Date;
            var sentChannel = sending.Channel;
            var sentDestination = sending.Destination;
            RequireLegacyAdmission();
            await Task.Run(() => _archive.Sql.MarkSent(_letter, sentDate, sentChannel, sentDestination, release));
            LoadLetter();
        }
        catch (LetterCommitUncertainException ex)
        {
            MarkCommitUncertain(ex,
                "Закройте письмо, заново откройте его и проверьте статус, дату, способ и получателя. " +
                "Не отмечайте отправку повторно, пока не сверите историю и выпуск.");
        }
        catch (Exception ex) { if (ex is DBConcurrencyException) _revisionConflict = true; MessageBox.Show(this, ex.Message, "Учёт отправки"); }
    });


    internal sealed record SendingMetadata(string Date, string Channel, string Destination);

    internal static (Window Dialog, Func<SendingMetadata?> Accepted) CreateSendingDialog(
        Window owner, string initialDate, string recipient)
    {
        SendingMetadata? accepted = null;
        var dialog = new Window
        {
            Owner = owner, Title = "Учёт отправки", Width = 540, SizeToContent = SizeToContent.Height, MinHeight = 315,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var panel = new StackPanel { Margin = LayoutSpacing.Get("LayoutReviewInset") };
        panel.Children.Add(new TextBlock { Text = "Дата отправки" });
        var date = new TextBox { Text = initialDate, Margin = LayoutSpacing.Get("LayoutLetterSendFieldGap") };
        panel.Children.Add(date);
        panel.Children.Add(new TextBlock { Text = "Способ" });
        var channel = new ComboBox { Margin = LayoutSpacing.Get("LayoutLetterSendFieldGap") };
        foreach (var item in new[] { "Электронная почта", "ЭДО", "Бумажное письмо", "Мессенджер", "Иное" })
            channel.Items.Add(item);
        channel.SelectedIndex = 0;
        panel.Children.Add(channel);
        panel.Children.Add(new TextBlock { Text = "Получатель / адрес отправки" });
        var destination = new TextBox { Text = recipient, Margin = LayoutSpacing.Get("LayoutLetterRecipientFieldGap") };
        panel.Children.Add(destination);
        var confirm = new Button { Content = "Отметить отправленным", Padding = LayoutSpacing.Get("LayoutLetterSendActionPadding"),
            HorizontalAlignment = HorizontalAlignment.Right };
        confirm.Click += (_, _) =>
        {
            var sentDate = date.Text.Trim();
            var sentChannel = channel.SelectedItem?.ToString()?.Trim() ?? "";
            var sentDestination = destination.Text.Trim();
            try
            {
                // Match the native metadata validator before losing the draft.
                LettersRules.ParseDate(sentDate);
                if (string.IsNullOrWhiteSpace(sentChannel) || string.IsNullOrWhiteSpace(sentDestination))
                    throw new ArgumentException("Укажите способ отправки и получателя.");
            }
            catch (ArgumentException ex)
            {
                MessageBox.Show(dialog, ex.Message, dialog.Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            accepted = new SendingMetadata(sentDate, sentChannel, sentDestination);
            dialog.DialogResult = true;
        };
        var cancel = ModalFormKeyboard.Cancel();
        panel.Children.Add(ModalFormKeyboard.Footer(confirm, cancel));
        dialog.Content = panel;
        ModalFormKeyboard.Configure(dialog, date, cancel, date, channel, destination, confirm, cancel);
        return (dialog, () => accepted);
    }

    private async void History_Click(object sender, RoutedEventArgs e)
    => await RunAsync(allowHistorySnapshot:true,action:async () =>
    {
        try
        {
            var attempt = _pendingSaveAttempt;
            var draft=_scopedDraft;
            var basis=draft?.Basis;
            var historyOnly=_scopedHistoryOnly;
            IReadOnlyList<(long Revision,DateTime SavedUtc)> versions;
            Func<int,CancellationToken,Task<SqlServerLetters.HistoricalVersion>> readVersion;
            bool matchedAttempt=false;
            bool Current()=>historyOnly is not null?
                ReferenceEquals(historyOnly,_scopedHistoryOnly) && ScopedHistoryCurrent:
                EditorWriteAdmissionCurrent && (draft is null || ReferenceEquals(draft.Basis,basis));
            if(draft is not null || historyOnly is not null)
            {
                if(!Current())return;
                // Both authorized views use the exact same native witnesses;
                // the read-only capability cannot become an editable basis,
                // allocate a writer or recover pending mutations.
                var witnessed=(basis?.History??historyOnly!.View.History)
                    .OrderByDescending(h=>h.Revision).ThenByDescending(h=>h.Id).ToArray();
                versions=witnessed.Select(h=>(h.Revision,h.SavedUtc)).ToArray();
                readVersion=basis is {} retained?
                    (index,token)=>SqlServerLetters.ReadScopedDraftHistoryVersionAsync(_connectionString,retained,witnessed[index],token):
                    (index,token)=>historyOnly!.View.ReadVersionAsync(_connectionString,witnessed[index],token);
            }
            else
            {
                if (!LegacyAdmissionCurrent) return;
                if (attempt is not null) RequireLegacyAdmission();
                var (history, matched) = await Task.Run(() => _archive.Sql.ReadHistory(_letter.Id, attempt));
                if (attempt is not null) RequireLegacyAdmission();
                matchedAttempt=matched;
                versions=history.Select(h=>(h.Revision,h.SavedUtc)).ToArray();
                readVersion=(index,token)=>Task.FromResult(history[index]);
            }
            if(!Current())return;
            var dialog = new Window
            {
                Owner = this, Title = "История изменений — " + _letter.Number,
                Width = 870, Height = 570, MinWidth = 650, MinHeight = 380,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = System.Windows.Media.Brushes.White
            };
            var dock = new DockPanel { Margin = LayoutSpacing.Get("LayoutCompactDialogInset") };
            var heading = new TextBlock
            {
                Text = draft?.Pending is not null ?
                    "Последние подтверждённые версии. Просмотр не подтверждает неизвестную запись." :
                    attempt is null ? "Сохранённые версии · только для просмотра · время UTC" :
                    matchedAttempt ? "Эта запись найдена в журнале. Закройте и заново откройте письмо, чтобы увидеть актуальные данные." :
                    "Эта запись не подтверждена журналом. Не повторяйте запись.",
                TextWrapping = TextWrapping.Wrap,
                Margin = LayoutSpacing.Get("LayoutFormGroupSeparatorGap")
            };
            DockPanel.SetDock(heading, Dock.Top);
            dock.Children.Add(heading);
            var list = new ListBox
            {
                Width = 245, Margin = LayoutSpacing.Get("LayoutFormPairGap"),
                ItemsSource = versions.Select(h => $"Версия {h.Revision} — {h.SavedUtc:dd.MM.yyyy HH:mm:ss}").ToArray()
            };
            var close = ModalFormKeyboard.Cancel("Закрыть");
            DockPanel.SetDock(close, Dock.Bottom);
            dock.Children.Add(close);
            DockPanel.SetDock(list, Dock.Left);
            dock.Children.Add(list);
            var details = new TextBox
            {
                IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                
            };
            WorkspaceWindowUi.ApplyChrome(dialog);
            details.SetResourceReference(Control.FontFamilyProperty, "UiFontFamily");
            details.SetResourceReference(Control.FontSizeProperty, "UiBodySize");
            CancellationTokenSource? active=null;
            bool ended=false;
            dialog.Closed+=(_,_)=>{ended=true;active?.Cancel();};
            list.SelectionChanged += async (_, _) =>
            {
                active?.Cancel();
                details.Text="";
                int index=list.SelectedIndex;
                if(ended || !Current() || index<0 || index>=versions.Count)return;
                using var request=new CancellationTokenSource();
                active=request;
                bool Selected()=>!ended && Current() && ReferenceEquals(active,request) &&
                    list.SelectedIndex==index && !request.IsCancellationRequested;
                try
                {
                    var history=await readVersion(index,request.Token);
                    if(!Selected())return;
                    // XML text extraction can be expensive for an old body;
                    // do it off the editor; no generic XAML load or file read.
                    var text=await Task.Run(()=>HistoryDetails(history),request.Token);
                    if(Selected())details.Text=text;
                }
                catch(OperationCanceledException) when(request.IsCancellationRequested) { }
                catch(Exception ex)
                {
                    if(Selected())details.Text=ex.Message;
                }
                finally{if(ReferenceEquals(active,request))active=null;}
            };
            dock.Children.Add(details);
            dialog.Content = dock;
            if (versions.Count > 0) list.SelectedIndex = 0;
            ModalFormKeyboard.Configure(dialog, list, close, list, details, close);
            dialog.ShowDialog();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "История писем", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }, allowReadOnly: true);

    internal static string HistoryDetails(SqlServerLetters.HistoricalVersion h)
    {
        var d=h.Snapshot;
        return $"Версия: {h.Revision} · {h.SavedUtc:dd.MM.yyyy HH:mm:ss} UTC\n" +
                    $"Исходящий: {d.Number} от {d.Date}\nСтатус: {d.Status}\n" +
                    $"Объект: {d.Object}\nТема: {d.Subject}\nКому: {d.Recipient}\n" +
                    $"Отправитель: {d.Sender}\nПодписант: {d.Signer}\n\n" +
                    $"Текст письма:\n{LettersPdf.SnapshotBodyText(d.Body).Trim()}\n\n" +
                    "Файлы:\n" + string.Join("\n", d.Files.Select(file =>
                        $"{file.Kind}: {file.Title} ({file.Pages} стр., {(file.Included?"включён":"исключён")}, SHA-256 {file.Sha256})")) +
                    "\n\nВыпуски:\n" + string.Join("\n", d.Releases);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private async void Editor_Closing(object? sender, CancelEventArgs e)
    {
        if (_busy) { e.Cancel = true; return; }
        if (SnapshotOnly || _closeApproved) return;
        e.Cancel = true;
        if (_commitUncertain || _revisionConflict || !EditorWriteAdmissionCurrent)
        {
            if (MessageBox.Show(this, "Закрыть без повторной записи? Проверьте историю письма.",
                "Письмо", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        }
        else
        {
            var saved = false;
            await RunAsync(async () => { saved = await TrySaveAsync(); });
            if (!saved) return;
        }
        _closeApproved = true;
        Dispatcher.BeginInvoke(new Action(Close));
    }

    private async Task RunAsync(Func<Task> action, bool allowReadOnly = false,bool allowHistorySnapshot=false)
    {
        if (_busy || _closed || SnapshotOnly && !(allowReadOnly && allowHistorySnapshot && ScopedHistoryCurrent)) return;
        if (!allowReadOnly && (_commitUncertain || _revisionConflict || !EditorWriteAdmissionCurrent))
        {
            MessageBox.Show(this, "Запись заблокирована. Откройте письмо заново после проверки истории.", "Письмо");
            return;
        }
        _numberRequest++;
        _busy = true;
        LetterTabs.IsEnabled = EditorActions.IsEnabled = false;
        try { await action(); }
        catch (LetterCommitUncertainException ex) { MarkCommitUncertain(ex); }
        catch (DBConcurrencyException ex)
        {
            _revisionConflict = true;
            MessageBox.Show(this, ex.Message, "Письмо", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Письмо", MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally
        {
            _busy = false;
            if (!_closed)
            {
                // A later click on Save may only reconcile the outstanding
                // draft. Do not let that readback discard a second edit.
                LetterTabs.IsEnabled = _scopedDraft is null || _scopedDraft.Pending is null && !_revisionConflict;
                EditorActions.IsEnabled = true;
            }
        }
    }

    // PDF rendering and image decoding construct WPF objects on a private
    // STA thread. The live RichTextBox document is never passed to it.
    private static Task<T> RunStaAsync<T>(Func<T> work)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { completion.SetResult(work()); }
            catch (Exception ex) { completion.SetException(ex); }
            finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }
}