using System.IO;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class MainWindow
{
    /// <summary>Импорт Excel из главного окна или карточки объекта.</summary>
    private async void ImportExcelFromObject_Click(object sender, RoutedEventArgs e) =>
        await ImportExcelForObjectAsync(CommandObject() is { Archived: false } obj ? obj.Id : null);

    private async Task ImportExcelForObjectAsync(int? preferredObjectId)
    {
        if (_sqlConnectionString is null || _serverConn is null || !SqlWritesEnabled) return;
        var preferred = preferredObjectId is int id ? _objects.FirstOrDefault(obj => obj.Id == id && !obj.Archived) : null;
        if (preferredObjectId is not null && preferred is null)
        {
            StatusText.Text = "Объект больше недоступен для импорта. Обновите список.";
            return;
        }
        var modeAtStart = CurrentMode;
        var connection = _sqlConnectionString;
        var server = _serverConn;
        var page = PageHost.Content;
        var visit = _estimateOpenGeneration;
        bool ContextCurrent() => !_startupClosed && SqlWritesEnabled && connection == _sqlConnectionString &&
            ReferenceEquals(server, _serverConn) && ReferenceEquals(page, PageHost.Content) &&
            visit == _estimateOpenGeneration && modeAtStart == CurrentMode &&
            (preferred is null || _objects.Any(obj => Equals(obj, preferred)));
        var fileDialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Импорт КП и смет из Excel",
            Filter = "Книги Excel (*.xlsx;*.xlsm;*.xls)|*.xlsx;*.xlsm;*.xls",
            CheckFileExists = true
        };
        if (fileDialog.ShowDialog(this) != true || !ContextCurrent()) return;

        // The digest belongs to the same locked file handle as the parsed rows.
        string parsedFingerprint;
        ExcelImportResult result;
        using (var cancel = new CancellationTokenSource())
        {
            var loading = ImportProgressWindow("Чтение и разбор Excel…", cancel);
            loading.Show();
            try
            {
                (parsedFingerprint, result) = await Task.Run(
                    () => ExcelWorkbookReader.ReadWithFingerprint(fileDialog.FileName, cancel.Token), cancel.Token);
            }
            catch (OperationCanceledException)
            {
                StatusText.Text = "Чтение Excel отменено.";
                return;
            }
            catch (Exception ex)
            {
                StatusText.Text = "Ошибка импорта: " + ex.Message;
                MessageBox.Show(this, ex.Message, "Импорт Excel", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            finally { loading.Close(); }
        }
        if (!ContextCurrent()) return;
        if (result.Blocks.Count == 0)
        {
            MessageBox.Show(this, "В книге не найдено таблиц КП.\n" + string.Join("\n", result.Notes),
                "Импорт Excel", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        bool FileCurrent()
        {
            try
            {
                if (SqlServerExcelExistingUpdate.FileFingerprint(fileDialog.FileName) == parsedFingerprint)
                    return true;
                StatusText.Text = "Файл изменился. Импорт отменён.";
            }
            catch (Exception ex) { StatusText.Text = "Не удалось проверить Excel: " + ex.Message; }
            return false;
        }
        if (!ContextCurrent() || !FileCurrent()) return;

        // Read only metadata once, not one network query for each preview block.
        Dictionary<long, IReadOnlySet<string>> existing;
        List<ObjectRow> objects;
        List<DocRow> documents;
        IReadOnlyList<CompanyInfo> companies;
        IReadOnlyList<ExcelImportLegalTarget>? legalTargets;
        string revision;
        try
        {
            (existing, objects, documents, companies, legalTargets, revision) = await Task.Run(() =>
            {
                using var conn = SqlServerDatabase.Open(connection);
                var before = SqlServerDatabase.Revision(conn);
                var freshObjects = Workspace.Objects(conn);
                var freshDocuments = Workspace.ReadAllDocumentMetadata(conn);
                var freshCompanies = SqlServerWorkspace.Companies(conn);
                var freshLegalTargets = SqlServerExcelImport.ReadLegalImportTargets(conn);
                using var query = new SqlCommand(
                    "SELECT object_id,source_file,source_sheet FROM dbo.contracts WHERE source_file<>N''", conn);
                using var reader = query.ExecuteReader();
                var keys = new Dictionary<long, HashSet<string>>();
                while (reader.Read())
                {
                    var id = SqlInteger.ReadInt64(reader, 0);
                    var file = reader.IsDBNull(1) ? "" : Path.GetFileName(reader.GetString(1).Replace('\\', '/'));
                    var sheet = reader.IsDBNull(2) ? "" : reader.GetString(2);
                    if (!keys.TryGetValue(id, out var set)) keys[id] = set = new(StringComparer.OrdinalIgnoreCase);
                    set.Add(file + "|" + sheet);
                }
                reader.Close();
                if (string.IsNullOrWhiteSpace(before) || before != SqlServerDatabase.Revision(conn))
                    throw new InvalidOperationException("Данные изменились во время чтения. Повторите импорт.");
                return (keys.ToDictionary(p => p.Key, p => (IReadOnlySet<string>)p.Value), freshObjects, freshDocuments, freshCompanies, freshLegalTargets, before);
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Не удалось проверить повторный импорт:\n" + ex.Message,
                "Импорт Excel", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        if (!ContextCurrent() || (preferred is not null && !objects.Any(obj => Equals(obj, preferred))))
        {
            StatusText.Text = "Исходная карточка изменилась или недоступна. Импорт отменён; выберите объект заново.";
            return;
        }

        // Python flow: a new-document preview immediately after reading the file.
        var preview = new ExcelImportPreviewWindow(this, result, objects, documents,
            preferredObjectId, existing, companies, legalTargets);
        if (preview.ShowDialog() != true || !ContextCurrent() || !FileCurrent()) return;
        var selections = preview.Choices;
        var target = preview.ObjectId;
        var name = preview.NewObjectName;
        using var writeCancellation = new CancellationTokenSource();
        var progress = ImportProgressWindow($"Запись {selections.Sum(s => s.Block.PositionCount)} строк в SQL Server…",
            writeCancellation);
        progress.Show();
        try
        {
            if (!ContextCurrent()) return;
            var saved = await Task.Run(() => SqlServerExcelImport.Import(
                connection, target, name, fileDialog.FileName, selections,
                revision, writeCancellation.Token), writeCancellation.Token);
            // A confirmed import is not permission to retarget a newer shell visit.
            if (!ContextCurrent()) return;
            ReloadAndSelect(checked((int)saved.ObjectId));
            StatusText.Text = $"Загружено документов: {saved.ContractIds.Count}, строк: " +
                selections.Sum(s => s.Block.PositionCount) + ".";
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Импорт отменён. SQL-транзакция откатилась.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Не удалось выполнить импорт Excel: " + ex.Message;
            MessageBox.Show(this, ex.Message + "\n\nИзменения одного импорта выполняются транзакционно.",
                "Ошибка импорта Excel", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { progress.Close(); }
    }

    private Window ImportProgressWindow(string message, CancellationTokenSource cancellation)
    {
        var progress = new Window
        {
            Title = "Импорт Excel", Width = 450, Height = 155,
            Owner = this, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var content = new StackPanel { Margin = LayoutSpacing.Get("LayoutComfortableDialogInset") };
        content.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap,
            Margin = LayoutSpacing.Get("LayoutDialogIntroGap") });
        content.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 8 });
        var cancel = new Button { Content = "Отмена", Width = 92,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = LayoutSpacing.Get("LayoutFormFooterGap") };
        cancel.Click += (_, _) => { cancellation.Cancel(); cancel.IsEnabled = false; };
        content.Children.Add(cancel);
        progress.Content = content;
        progress.Closing += (_, e) => { if (!cancellation.IsCancellationRequested) cancellation.Cancel(); };
        return progress;
    }
}
