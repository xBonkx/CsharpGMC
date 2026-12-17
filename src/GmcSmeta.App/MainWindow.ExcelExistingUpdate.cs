using System.Windows;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class MainWindow
{
    /// <summary>
    /// Narrow integration hook for the separate safe-update engine.
    /// No EstimateView or position editor methods are changed.
    /// </summary>
    private async Task UpdateExistingEstimateFromExcelAsync(
        string filePath, ExcelImportResult imported, string parsedFingerprint, int? preferredObjectId,
        IReadOnlyList<DocRow> documents, Func<bool> contextCurrent)
    {
        if (_sqlConnectionString is null || _serverConn is null || !SqlWritesEnabled)
        {
            MessageBox.Show(this, "Изменение доступно только в базе, разрешённой для штатной записи.",
                "Excel safe-update", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var connection = _sqlConnectionString;
        if (!contextCurrent()) return;
        var preview = new ExcelExistingUpdatePreviewWindow(this, imported, documents,
            preferredObjectId, connection, filePath, parsedFingerprint);
        if (preview.ShowDialog() != true || preview.Plan is not { } plan || !contextCurrent() ||
            !documents.Any(doc => doc.Id == plan.ContractId &&
                (preferredObjectId is null || doc.ObjectId == preferredObjectId))) return;

        using var cancel = new CancellationTokenSource();
        var progress = ImportProgressWindow("Безопасное обновление КП в одной SQL-транзакции…", cancel);
        progress.Show();
        try
        {
            var saved = await Task.Run(() =>
                SqlServerExcelExistingUpdate.Apply(connection, filePath, plan, cancel.Token));
            if (!saved.Saved)
                throw new InvalidOperationException(saved.Error ?? "SQL Server не подтвердил обновление.");
            var objectId = _docs.FirstOrDefault(x => x.Id == plan.ContractId)?.ObjectId;
            if (objectId is int id) ReloadAndSelect(id);
            StatusText.Text = "Операция Excel подтверждена. Ревизия операции: " + saved.Revision;
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Обновление отменено до COMMIT; SQL-транзакция не зафиксирована.";
        }
        catch (ExcelExistingCommitUncertainException ex)
        {
            try
            {
                // The two native audit identities confirm this attempt, not
                // the current state of the estimate (which may have changed).
                var committed = await Task.Run(() =>
                    SqlServerExcelExistingUpdate.TryReconcileCommit(connection, plan.ContractId, ex));
                if (committed is { Saved: true })
                {
                    var objectId = _docs.FirstOrDefault(x => x.Id == plan.ContractId)?.ObjectId;
                    if (objectId is int id) ReloadAndSelect(id);
                    StatusText.Text = "Исходный COMMIT подтверждён по SQL-журналу, повтор не требуется.";
                    MessageBox.Show(this, "Исходная операция подтверждена журналом SQL Server. Повтор не требуется.",
                        "Excel safe-update", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    StatusText.Text = "Исход COMMIT неизвестен; проверь журнал и сеть до повтора.";
                    MessageBox.Show(this, ex.Message + "\nЖурнал пока не подтверждает операцию. Не повторяй без проверки.",
                        "Excel safe-update", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception verificationError)
            {
                StatusText.Text = "Нет подтверждения COMMIT; автоматический повтор запрещён.";
                MessageBox.Show(this, ex.Message + "\nНе удалось прочитать журнал: " + verificationError.Message,
                    "Excel safe-update", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        catch (Exception ex)
        {
            // A read or connection error is not proof of rollback.
            StatusText.Text = "Обновление Excel не подтверждено: " + ex.Message;
            MessageBox.Show(this,
                ex.Message + "\n\nПри ошибке связи во время COMMIT не повторяй операцию вслепую.",
                "Excel safe-update", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { progress.Close(); }
    }
}
