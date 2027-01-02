using System.Threading;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool _specificationUpdateOpening;

    private bool CanOpenSpecificationUpdate(bool forMenuNavigation = false) =>
        _isKp && !_doc.IsStage && !_doc.StageRest &&
        !_specificationUpdateOpening && CanTransferDocument &&
        (_scopedReadNonce is null ? CanAppendImport(_serverRevision) :
            _estimate is { } snapshot && CanCompareScopedSpecification(snapshot, forMenuNavigation));

    private string SpecificationUpdateCaption => _scopedReadNonce is null
        ? "Актуализировать из спецификации…" : "Сравнить КП со спецификацией Excel…";

    private string SpecificationUpdateUnavailableReason() => _scopedReadNonce is null
        ? "Завершите редактирование и обновите КП."
        : _scopedStructureIdentity is null
            ? "Сравнение доступно только для обычного открытого КП без этапов, связанных документов и блокировки."
            : "Завершите редактирование и дождитесь сверки КП, затем повторите сравнение.";

    private bool CanCompareScopedSpecification(EstimateDocument snapshot, bool forMenuNavigation = false) =>
        ScopedEstimateReady(snapshot) && EstimateActionSurface(forMenuNavigation) &&
        !_inlineStagesOn && EstimateWriteStateCurrent() && !HasActiveEstimateEdit() && !_doc.IsKpArchived &&
        _scopedStructureIdentity is { } identity && identity.ContractId == _contractId &&
        identity.ObjectId == _objectId && identity.CompanyId == _doc.CompanyId &&
        SqlServerExcelExistingUpdate.SupportsScopedSpecificationPreview(identity);

    // Independent of the selected row: reconciliation concerns the whole open KP.
    private void AddSpecificationUpdateCommand(ContextMenu menu)
    {
        if (!_isKp || _doc.IsStage || _doc.StageRest) return;
        var item = new MenuItem
        {
            Header = SpecificationUpdateCaption,
            IsEnabled = CanOpenSpecificationUpdate()
        };
        if (!item.IsEnabled)
        {
            item.ToolTip = SpecificationUpdateUnavailableReason();
            ToolTipService.SetShowOnDisabled(item, true);
        }
        item.Click += SpecificationUpdate_Click;
        menu.Items.Add(item);
    }

    private async void SpecificationUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (!CanOpenSpecificationUpdate() || _estimate is not { } snapshot ||
            Window.GetWindow(this) is not MainWindow owner) return;

        if (_scopedReadNonce is { } scopedNonce)
        {
            await OpenScopedSpecificationPreviewAsync(snapshot, owner, scopedNonce);
            return; // S-01 preview and typed apply never enter the legacy mutation path.
        }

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
            IsolatedFileDialogPolicy.Apply(dialog);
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

    private async Task OpenScopedSpecificationPreviewAsync(EstimateDocument snapshot, MainWindow owner, string nonce)
    {
        if (_scopedStructureIdentity is not { } identity || _scopedCursor is not { } displayed ||
            !CanCompareScopedSpecification(snapshot)) return;
        var document = _doc;
        var connection = _sqlConnectionString;
        var visit = _scopedEstimateVisit;
        var session = _scopedSession;
        bool OwnerCurrent() =>
            nonce == _scopedReadNonce && visit == _scopedEstimateVisit && session == _scopedSession &&
            connection == _sqlConnectionString && ReferenceEquals(document, _doc) &&
            ReferenceEquals(displayed, _scopedCursor) && ReferenceEquals(identity, _scopedStructureIdentity) &&
            ReferenceEquals(owner, Window.GetWindow(this)) && owner.IsCurrentEstimatePage(_contractId, _objectId, this) &&
            !_detached && IsLoaded && IsVisible && IsEnabled;
        bool Current(SqlWriteFeedCursor? result = null) =>
            OwnerCurrent() && CanCompareScopedSpecification(snapshot) &&
            (result is null || result.IsCompletedContinuationOf(displayed));

        _specificationUpdateOpening = true;
        var handedToWriter = false;
        try
        {
            if (!Current()) return;
            var picker = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Сравнить КП со спецификацией Excel",
                Filter = "Excel (*.xlsx;*.xlsm;*.xls)|*.xlsx;*.xlsm;*.xls",
                CheckFileExists = true
            };
            IsolatedFileDialogPolicy.Apply(picker);
            if (picker.ShowDialog(owner) != true || !Current()) return;
            var path = picker.FileName;
            SetStatus("Чтение спецификации…", false);
            var (fingerprint, imported) = await Task.Run(
                () => ExcelWorkbookReader.ReadWithFingerprint(path, CancellationToken.None));
            if (!Current()) return;
            if (imported.Blocks.Count == 0)
                throw new InvalidOperationException("В файле не найдено спецификаций. " + string.Join("; ", imported.Notes));
            var comparison = new ExcelExistingUpdatePreviewWindow.ScopedComparison(
                (block, token, match) => SqlServerExcelExistingUpdate.CompareOwnedSpecificationAsync(
                    connection, nonce, displayed, identity, path, fingerprint, block, token, match), Current);
            var preview = new ExcelExistingUpdatePreviewWindow(owner, imported, [document],
                document.ObjectId, connection, path, fingerprint, comparison);
            if (preview.ShowDialog() != true ||
                preview.ApprovedScopedRows is not { } approved ||
                approved.Comparison is { ApplyEvidence:null,NewSection:null } ||
                !Current(approved.Comparison.Cursor))
                return;
            var section=approved.Comparison.NewSection;
            var evidence=approved.Comparison.ApplyEvidence;
            SetStatus(section is not null ? "Проверка добавлений Excel…" : "Проверка выбранных объёмов Excel…", false);
            // Keep the checked workbook pinned until FIFO dispatch and exact
            // receipt handling return; a changed file can never be reused.
            using var input = await Task.Run(() => section is not null ?
                SqlServerExcelExistingUpdate.PrepareScopedSectionWriteAsync(connection,path,approved.Comparison,session,CancellationToken.None) :
                SqlServerExcelExistingUpdate.PrepareScopedSpecificationWriteAsync(connection, path, evidence!,
                    approved.SelectedOrdinals, session, CancellationToken.None));
            if (!Current(approved.Comparison.Cursor))
                throw new SqlWriteDependencyException("КП или сравнение изменились. Запись не отправлена.");
            bool HandoffCurrent() => OwnerCurrent() && ScopedIdentityHandoffReady() &&
                EstimateTablePanel.IsVisible && _visibleEstimateMode == "estimate" && !_inlineStagesOn &&
                !snapshot.Locked && EstimateWriteStateCurrent() && !HasActiveEstimateEdit() &&
                _publishedEstimateRevision == _serverRevision &&
                _scopedFeedKinds?.Contains(input.Command.Adapter.Kind) == true;
            handedToWriter = true;
            await SubmitScopedEstimateAsync(input.Command, section is not null ? "Добавления Excel" : "Объёмы из Excel",
                section is not null ? "excel_spec_section" : "excel_spec_quantity",
                System.IO.Path.GetFileName(path),
                recoveryPositions: evidence?.Edits.Where(edit => approved.SelectedOrdinals.Contains(edit.SourceOrdinal))
                    .Select(edit => edit.Existing.Id).ToArray(),
                ownerBeforeAdmission: HandoffCurrent);
        }
        catch (Exception ex)
        {
            if (handedToWriter)
            {
                if (OwnerCurrent())
                    SetStatus("Результат записи Excel не подтверждён. Сначала выполните сверку КП (F5).", true);
                return; // A possible COMMIT is never reported as a cancellation or retried.
            }
            if (Current())
            {
                SetStatus("Сравнение не выполнено: " + ex.Message, true);
                MessageBox.Show(owner, ex.Message, "Сравнение со спецификацией",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        finally { _specificationUpdateOpening = false; }
    }

    private async Task<bool> TryRunScopedExcelQuantityHistoryAsync(bool undo,
        (SqlWritePreparedCommand Command, SqlWriteExecutionResult Result) previous)
    {
        var command=previous.Command.Adapter as SqlEstimateIdentityCommand;
        var section=previous.Command.Adapter as SqlExcelAppendCommand;
        if (command is not { IsExcelQuantityBatch: true } && section is not { SupportsOwnHistory:true }) return false;
        // A subsequent Redo might still carry protected old generated IDs. Do not clear or
        // rewrite those receipts merely to let the import generate a different physical graph.
        if (section is not null && (section.RemovesSection==undo || undo && _scopedRedo.Count!=0))
            throw new SqlWriteDependencyException("Нельзя отменить добавление Excel, пока в истории повтора есть более поздние изменения: они могут ссылаться на исходные SQL ID.");
        if (_estimate is not { } snapshot || _scopedCursor is not { IsPartial: false } cursor ||
            Window.GetWindow(this) is not MainWindow owner || !CanCompareScopedSpecification(snapshot))
            throw new SqlWriteDependencyException("Вернитесь в исходное КП и дождитесь сверки, чтобы отменить или повторить импорт Excel.");

        var document = _doc;
        var visit = _scopedEstimateVisit;
        var stageVisit = _inlineStagesVersion;
        var session = _scopedSession;
        var nonce = _scopedReadNonce;
        var connection = _sqlConnectionString;
        var steps = undo ? _scopedUndo : _scopedRedo;
        bool OwnerCurrent() => (section is null || !undo || _scopedRedo.Count==0) && steps.Count != 0 && ReferenceEquals(steps[^1].Command, previous.Command) &&
            ReferenceEquals(steps[^1].Result, previous.Result) && visit == _scopedEstimateVisit &&
            stageVisit == _inlineStagesVersion && session == _scopedSession && nonce == _scopedReadNonce &&
            connection == _sqlConnectionString && ReferenceEquals(document, _doc) && ReferenceEquals(snapshot, _estimate) &&
            ReferenceEquals(cursor, _scopedCursor) && _scopedFeedCursor?.IsCompletedContinuationOf(cursor) == true &&
            ReferenceEquals(owner, Window.GetWindow(this)) && owner.IsCurrentEstimatePage(_contractId, _objectId, this);
        bool HandoffCurrent() => OwnerCurrent() && ScopedIdentityHandoffReady() && !_detached && IsLoaded && IsVisible &&
            IsEnabled && !_inlineStagesOn && EstimateTablePanel.IsVisible && _visibleEstimateMode == "estimate" &&
            !snapshot.Locked && !document.IsKpArchived && _publishedEstimateRevision == _serverRevision &&
            !HasActiveEstimateEdit() && !HasNestedCacheActivity && _scopedFeedKinds?.Contains(previous.Command.Adapter.Kind) == true;
        var prepared = await Task.Run(() =>
        {
            if (section is not null)
            {
                var appendInverse=section.InvertSpecification(session,previous.Result);
                return SqlWriteExecutor.Prepare(appendInverse.Intent,appendInverse);
            }
            var inverse = command!.CreateInverse(session, previous.Result, Guid.NewGuid());
            return SqlWriteExecutor.Prepare(inverse.Intent, inverse);
        });
        if (!OwnerCurrent() || !CanCompareScopedSpecification(snapshot))
            throw new SqlWriteDependencyException("КП или история Excel изменились. Команда не отправлена.");
        await SubmitScopedEstimateAsync(prepared, section is not null ? (undo ? "Отмена добавлений Excel" : "Повтор добавлений Excel")
            : undo ? "Отмена объёмов Excel" : "Повтор объёмов Excel",
            section is not null ? "excel_spec_section" : "excel_spec_quantity", "Подтверждённая операция Excel", undo ? -1 : 1,
            // Generated append IDs belong to the contract-level recovery,
            // exactly as on the original specification Apply. An empty list
            // would reject before FIFO because it is not a real row recovery.
            recoveryPositions: section is not null ? null : prepared.Intent.Changes.Select(change => change.Target.Id).Distinct().ToArray(),
            ownerBeforeAdmission: HandoffCurrent);
        return true;
    }
}
