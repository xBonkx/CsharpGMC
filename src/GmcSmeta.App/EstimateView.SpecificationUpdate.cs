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
        (_scopedReadNonce is null ? CanAppendImport(_serverRevision) :
            _estimate is { } snapshot && CanStartScopedSpecificationUpdate(snapshot));

    private bool CanStartScopedSpecificationUpdate(EstimateDocument snapshot) =>
        _scopedCursor is { IsPartial: false } && _scopedFeedKinds?.Contains(SqlServerExcelExistingUpdate.OwnedExistingCommand.FixtureKind) == true &&
        ScopedStructureContextReady(snapshot);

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
        var nonce = _scopedReadNonce;
        var cursor = _scopedCursor;
        var identity = _scopedStructureIdentity;
        var session = _scopedSession;
        var baseline = nonce is null ? MoveWriteBaseline(revision) : null;
        if (nonce is null && (baseline is null || baseline.ContractId != _contractId))
        { SetStatus("Дождись сверки сметы с SQL Server.", true); return; }
        var observed = _scopedFeedCursor;
        bool ScopedPreviewOwnerCurrent() => !_detached && IsLoaded && IsVisible && IsEnabled &&
            ReferenceEquals(owner, Window.GetWindow(this)) && _isKp && !_doc.IsStage && !_doc.StageRest &&
            connection == _sqlConnectionString && contract == _contractId && objectId == _objectId &&
            ReferenceEquals(document, _doc) && ReferenceEquals(snapshot, _estimate) &&
            nonce == _scopedReadNonce && identity is not null && identity == _scopedStructureIdentity &&
            session == _scopedSession && ReferenceEquals(cursor, _scopedCursor) &&
            ReferenceEquals(observed, _scopedFeedCursor) &&
            (observed is null || cursor is not null && observed.IsCompletedContinuationOf(cursor)) &&
            _visibleEstimateMode == "estimate" && !_inlineStagesOn && EstimateWriteStateCurrent();
        bool TargetCurrent() => nonce is not null
            ? ScopedPreviewOwnerCurrent() && CanStartScopedSpecificationUpdate(snapshot)
            : _isKp && !_doc.IsStage && !_doc.StageRest &&
                connection == _sqlConnectionString && contract == _contractId && objectId == _objectId &&
                ReferenceEquals(document, _doc) && _scopedReadNonce is null && CommandWriteCurrent(snapshot, revision);
        bool PreviewCurrent() => TargetCurrent() && CanTransferDocument && (nonce is not null || CanAppendImport(revision));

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
                objectId, connection, path, fingerprint,
                nonce is null ? null : (target, block, token) => target == contract && identity is not null
                    ? SqlServerExcelExistingUpdate.PrepareOwnedOnWorker(connection, nonce, identity, path, block, token)
                    : throw new SqlWriteDependencyException("Изменился владелец спецификации."));
            if (preview.ShowDialog() != true || preview.Plan is not { } plan)
            {
                SetStatus("Актуализация отменена.", false);
                return;
            }
            if (nonce is not null)
            {
                if (!PreviewCurrent() || preview.OwnedPreview is not { } owned)
                    throw new InvalidOperationException("КП изменилось после сравнения.");
                var command = await Task.Run(() =>
                {
                    var currentHash = SqlServerExcelExistingUpdate.FileFingerprint(path, CancellationToken.None);
                    if (!string.Equals(currentHash, plan.FileSha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Файл спецификации изменился после сравнения.");
                    return SqlServerExcelExistingUpdate.OwnedExistingCommand.Create(nonce, owned, plan, Guid.NewGuid(), session);
                });
                if (!PreviewCurrent()) throw new InvalidOperationException("КП изменилось после сравнения.");
                await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(command.Intent, command),
                    "Актуализация из спецификации", "qty", plan.PlanId,
                    recoveryPosition: command.Intent.Changes.First().Target.Id, ownerBeforeAdmission: ScopedPreviewOwnerCurrent);
                return;
            }
            if (baseline is null) throw new InvalidOperationException("Нет исходного состояния КП.");
            // The preview may have observed a newer global revision from an
            // unrelated estimate. Compare the actual original document off UI.
            var sameDocument = await Task.Run(() => baseline.MatchesDocument(plan.DocumentBaseline));
            if (!PreviewCurrent() || plan.ContractId != _contractId || !sameDocument)
                throw new InvalidOperationException("КП изменилось после сравнения. Обновите его и повторите актуализацию.");

            // Reuse the normal writer gate and authoritative document readback.
            // Apply revalidates the file, revision, row locks and plan inside SQL.
            await RunEstimateMutationAsync("Актуализация объёмов…",
                expected => expected == revision
                    ? SqlServerExcelExistingUpdate.Apply(connection, path, plan, CancellationToken.None)
                    : throw new InvalidOperationException("Ревизия КП изменилась."),
                "Актуализация подтверждена. Выполняется сверка…", TargetCurrent,
                invalidateLocalHistory: true);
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
