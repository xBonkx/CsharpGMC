using System.Threading;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool _specificationUpdateOpening;

    private bool CanOpenSpecificationUpdate() =>
        _isKp && !_doc.IsStage && !_doc.StageRest &&
        !_specificationUpdateOpening && CanTransferDocument &&
        CanAppendImport(_serverRevision);

    // Independent of the selected row: reconciliation concerns the whole open KP.
    private void AddSpecificationUpdateCommand(ContextMenu menu)
    {
        if (!_isKp || _doc.IsStage || _doc.StageRest) return;
        var item = new MenuItem
        {
            Header = "Актуализировать из спецификации…",
            IsEnabled = CanOpenSpecificationUpdate()
        };
        item.Click += SpecificationUpdate_Click;
        menu.Items.Add(item);
    }

    private async void SpecificationUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (!CanOpenSpecificationUpdate() || _estimate is not { } snapshot ||
            Window.GetWindow(this) is not MainWindow owner) return;

        var document = _doc;
        var connection = _sqlConnectionString;
        var contract = _contractId;
        var objectId = _objectId;
        var revision = _serverRevision;
        var baseline = MoveWriteBaseline(revision);
        if (baseline is null || baseline.ContractId != _contractId)
        { SetStatus("Дождись сверки сметы с SQL Server.", true); return; }
        bool TargetCurrent() => _isKp && !_doc.IsStage && !_doc.StageRest &&
            connection == _sqlConnectionString && contract == _contractId && objectId == _objectId &&
            ReferenceEquals(document, _doc) && CommandWriteCurrent(snapshot, revision);
        bool PreviewCurrent() => TargetCurrent() && CanTransferDocument && CanAppendImport(revision);

        _specificationUpdateOpening = true;
        try
        {
            // Same approved writable-target policy as ordinary КП editing, including before preview.
            SqlServerWorkspace.RequirePilotDatabase(connection);
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Актуализировать объёмы КП из спецификации",
                Filter = "Excel (*.xlsx;*.xlsm;*.xls)|*.xlsx;*.xlsm;*.xls",
                CheckFileExists = true
            };
            if (dialog.ShowDialog(owner) != true) return;
            if (!PreviewCurrent())
                throw new InvalidOperationException("КП изменилось. Обновите его и повторите актуализацию.");

            var path = dialog.FileName;
            SetStatus("Чтение спецификации…", false);
            var (fingerprint, imported) = await Task.Run(
                () => ExcelWorkbookReader.ReadWithFingerprint(path, CancellationToken.None));
            if (!PreviewCurrent())
                throw new InvalidOperationException("КП изменилось. Обновите его и повторите актуализацию.");
            if (imported.Blocks.Count == 0)
                throw new InvalidOperationException("В файле не найдено спецификаций. " + string.Join("; ", imported.Notes));

            // Only the captured document is offered in the dialog.
            var preview = new ExcelExistingUpdatePreviewWindow(owner, imported, new[] { document },
                objectId, connection, path, fingerprint);
            if (preview.ShowDialog() != true || preview.Plan is not { } plan)
            {
                SetStatus("Актуализация отменена.", false);
                return;
            }
            // The preview may have observed a newer global revision from an
            // unrelated estimate. Compare the actual original document off UI.
            var sameDocument = await Task.Run(() => baseline.MatchesDocument(plan.DocumentBaseline));
            if (!PreviewCurrent() || plan.ContractId != _contractId || !sameDocument)
                throw new InvalidOperationException("КП изменилось после сравнения. Обновите его и повторите актуализацию.");

            // Reuse the normal writer gate and authoritative document readback.
            // Apply revalidates the file, revision, row locks and plan inside SQL.
            await RunEstimateMutationAsync("Актуализация объёмов…",
                expected => expected == revision
                    ? ApplyAndReconcile()
                    : throw new InvalidOperationException("Ревизия КП изменилась."),
                "Актуализация подтверждена. Выполняется сверка…", TargetCurrent,
                invalidateLocalHistory: true);

            SqlServerDatabase.SaveResult ApplyAndReconcile()
            {
                try { return SqlServerExcelExistingUpdate.Apply(connection, path, plan, CancellationToken.None); }
                catch (ExcelExistingCommitUncertainException uncertain)
                {
                    try
                    {
                        if (SqlServerExcelExistingUpdate.TryReconcileCommit(connection, contract, uncertain) is { } confirmed)
                            return confirmed;
                    }
                    catch (Exception error)
                    {
                        throw new InvalidOperationException(uncertain.Message + " Сверка журнала не выполнена.", error);
                    }
                    throw; // Missing proof is still uncertain, never an attempted retry or known rollback.
                }
            }
        }
        catch (Exception ex)
        {
            SetStatus("Актуализация не выполнена: " + ex.Message, true);
            if (owner.IsLoaded)
                MessageBox.Show(owner, ex.Message, "Актуализация из спецификации",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _specificationUpdateOpening = false; }
    }
}
