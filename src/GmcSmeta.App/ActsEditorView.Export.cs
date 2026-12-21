using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Data;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class ActsEditorView
{
    private CancellationTokenSource? _actExportCancellation;

    // Separate read-only target. Never hand a scoped target to a legacy writer.
    private ActCommandTarget? CaptureScopedReadTarget()
    {
        if(_scopedReadNonce is not { } nonce || ScopedReadCursor is not { IsPartial:false } cursor ||
            _scopedActFeedCursor is not { IsPartial:false } observed || !observed.IsCompletedContinuationOf(cursor) ||
            Current is not { } act || !IsLoaded || _building || _loadingAct || _loadFailed ||
            ActWritePending || _scopedPending is not null || _actId<=0 ||
            GridEditInteraction.HasLayoutBlockingEdit(ActGrid) || ScopedChargeHasPendingInput()) return null;
        return new(_connectionString,_contractId,_actId,"",_actLoadGeneration,
            _exportAttachmentGeneration,ScopedNonce:nonce,ScopedCursor:cursor,
            ActNumber:act.Number,ActDate:act.Date);
    }

    private bool IsCurrentReadCommand(ActCommandTarget target) =>
        target.ScopedNonce is null ? IsCurrentActCommand(target) :
            CaptureScopedReadTarget()==target;

    private ActCommandTarget? CaptureReadCommand(object sender,bool selectionRequired=false)
    {
        if(_scopedReadNonce is null) return CaptureMoreCommand(sender,selectionRequired);
        var target=CaptureScopedReadTarget();
        if(sender is MenuItem item && (!item.IsEnabled || item.Tag is not ActMoreSnapshot snapshot ||
            target!=snapshot.Target || !ReferenceEquals(snapshot.Sheet,_sheet) ||
            selectionRequired && !GridSelectionScope.Rows(ActGrid).OfType<KsRowVm>().SequenceEqual(snapshot.Selection))) return null;
        return target;
    }

    private SqlServerKsPrintData.EditorExportReadCheck CaptureEditorExportProof(
        ActCommandTarget target, SqlServerKsPrintData.EditorExport route)
    {
        var active = Current ?? throw new SqlWriteDependencyException("Нет отображённого акта.");
        var sheet = _sheet ?? throw new SqlWriteDependencyException("Нет отображённого листа КС.");
        var details = _details ?? throw new SqlWriteDependencyException("Нет отображённых реквизитов КС.");
        var totals = _totals ?? throw new SqlWriteDependencyException("Нет отображённых итогов КС.");
        var observed = _scopedActFeedCursor ?? throw new SqlWriteDependencyException("Нет журнала КС.");
        var kinds = _scopedActFeedKinds ?? throw new SqlWriteDependencyException("Нет допуска чтения КС.");
        var linked = _ownedLinkedAct;
        var appliedOptions = (_dsPerAct, _roundRows, _vatTop);
        // Customer forms also include earlier acts in the cumulative KS-3.
        // VOR is only the selected act; do not make it depend on the rest of the local list.
        var reportActs = route != SqlServerKsPrintData.EditorExport.Vor ? _acts.ToArray() : null;
        return (conn, tx, cursor, enabled, token) =>
        {
            if (!cursor.IsCompletedContinuationOf(observed) || !kinds.SetEquals(enabled))
                throw new SqlWriteDependencyException("Изменилась история или допуск КС. Обновите редактор.");
            if (cursor.Version == observed.Version) return;

            // A newer watermark is not evidence that the displayed act was
            // unchanged. Read the actual editor projection in the same print Snapshot.
            var acts = SqlServerActs.ActsOfVersion(conn, target.ContractId, tx, 32, token);
            var (currentTotals, rules) = Totals.ReadOneWithRules(conn, target.ContractId, token, tx, 32);
            if (acts.SingleOrDefault(a => a.Id == target.ActId) != active ||
                reportActs is not null && !reportActs.SequenceEqual(acts) || currentTotals != totals ||
                appliedOptions != (rules.Has(sheet.Form, "ds_per_act"), rules.Has(sheet.Form, "round_rows"),
                    rules.Has(sheet.Form, "vat_top") || sheet.Form == "dns"))
                throw new SqlWriteDependencyException("Данные КС изменились. Обновите редактор перед экспортом.");
            var (freshSheet, freshDetails, _) = ReadActProjection(conn, target.ContractId, target.ActId,
                currentTotals, rules, token, tx, 32);
            if (freshDetails != details || freshSheet is null || !SqlServerKsPrintData.SameEditorSheet(sheet, freshSheet))
                throw new SqlWriteDependencyException("Лист КС изменился. Обновите редактор перед экспортом.");
            if (linked is { } source)
            {
                var scope = SqlServerKsContractScope.Read(conn, source.OverviewDocumentId, 32, token, tx,
                    requireOverview: true, membershipOnly: true);
                if (scope.LegalAgreementId != source.AgreementId ||
                    !scope.Documents.Any(d => d.Id == source.SourceDocumentId) ||
                    scope.Acts.SingleOrDefault(a => a.Id == source.ActId && a.ContractId == source.SourceDocumentId) is not { } member ||
                    (member.ExplicitKs3Group, member.ExplicitKs3Date) != source.ExpectedGroup)
                    throw new SqlWriteDependencyException("Изменилась связь КС-2 с открытой КС-3.");
            }
        };
    }

    // -------------------------------------------------------------- выгрузки (меню «Ещё»)

    private static string SafeName(string name)
    {
        foreach (var c in "\\/:?*[]\"<>|")
            name = name.Replace(c, ' ');
        return name.Trim();
    }

    /// <summary>«Сохранить КС-2 и КС-3» — Excel (форма заказчика) или PDF этого акта.</summary>
    private async void ExportAct_Click(object sender, RoutedEventArgs e)
    {
        var target = CaptureReadCommand(sender);
        var act = Current;
        if (_exportInProgress || target is null || act is null) return;
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Сохранить КС-2 и КС-3",
            FileName = SafeName($"КС-2, КС-3 №{act.Number} от {act.Date:dd.MM.yyyy} {_title}"),
            Filter = "Excel (*.xlsx)|*.xlsx|PDF (*.pdf)|*.pdf",
        };
        if (dlg.ShowDialog() != true) return;
        var isPdf = dlg.FileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
        await ExportActFileAsync(target, dlg.FileName, "КС-2 и КС-3", SqlServerKsPrintData.EditorExport.Customer,
            (token, proof) => target.ScopedNonce is { } nonce
                ? SqlServerKsPrintData.ReadOwnedActAsync(target.ConnectionString,nonce,target.ScopedCursor!,
                    target.ContractId,target.ActId,target.ActNumber!,target.ActDate,single:false,token:token,requiredEditorDisplay: proof)
                : Task.Run(()=>SqlServerKsPrintData.ReadForAct(target.ConnectionString,target.ContractId,
                    target.ActId,target.Revision,token),token),
            (package, stream, token) => isPdf
                ? SaveKsPdf(stream, () => KsPdfForms.Create(package), token)
                : SaveKsWorkbook(stream, () => KsCustomerForms.Create(package), token), checkRequisites: true);
    }

    /// <summary>«Ведомость объёмов работ (ВОР) по этому акту…».</summary>
    private async void ExportVor_Click(object sender, RoutedEventArgs e)
    {
        var target = CaptureReadCommand(sender);
        var act = Current;
        if (_exportInProgress || target is null || act is null) return;
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Ведомость объёмов работ",
            FileName = SafeName($"ВОР №{act.Number} от {act.Date:dd.MM.yyyy} {_title}"),
            Filter = "Excel (*.xlsx)|*.xlsx",
        };
        if (dlg.ShowDialog() != true) return;
        await ExportActFileAsync(target, dlg.FileName, "ВОР", SqlServerKsPrintData.EditorExport.Vor,
            (token, proof) => target.ScopedNonce is { } nonce
                ? SqlServerKsPrintData.ReadOwnedActAsync(target.ConnectionString,nonce,target.ScopedCursor!,
                    target.ContractId,target.ActId,target.ActNumber!,target.ActDate,single:true,token:token,requiredEditorDisplay: proof)
                : Task.Run(()=>SqlServerKsPrintData.ReadSingle(target.ConnectionString,target.ContractId,
                    target.ActId,target.Revision,token),token),
            (package, stream, token) => SaveKsWorkbook(stream, () => KsVorForms.Create(package, target.ActId), token));
    }

    /// <summary>All acts of this document, in one workbook (Python export_all).</summary>
    private async void ExportAll_Click(object sender, RoutedEventArgs e)
    {
        var target = CaptureReadCommand(sender);
        if (_exportInProgress || target is null) return;
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Все акты в Excel",
            FileName = SafeName($"КС-2, КС-3 все акты {_title} {DateTime.Today:dd.MM.yyyy}"),
            Filter = "Excel (*.xlsx)|*.xlsx",
        };
        if (dlg.ShowDialog() != true) return;
        await ExportActFileAsync(target, dlg.FileName, "всех актов", SqlServerKsPrintData.EditorExport.All,
            (token, proof) => target.ScopedNonce is { } nonce
                ? SqlServerKsPrintData.ReadOwnedAllAsync(target.ConnectionString,nonce,target.ScopedCursor!,
                    target.ContractId,target.ActId,target.ActNumber!,target.ActDate,token,requiredEditorDisplay: proof)
                : Task.Run(()=>SqlServerKsPrintData.ReadAll(target.ConnectionString,target.ContractId,
                    target.Revision,token),token),
            (packages, stream, token) => SaveKsWorkbook(stream, () => KsCustomerForms.CreateAll(packages), token),
            checkRequisites: true);
    }

    private static (long BuildMs, long SaveMs) SaveKsWorkbook(Stream stream,
        Func<ClosedXML.Excel.XLWorkbook> create, CancellationToken token) =>
        KsExportRendering.SaveWorkbook(stream, create, book => book.Worksheets.Count != 0,
            (book, output) => book.SaveAs(output), token);

    private static (long BuildMs, long SaveMs) SaveKsPdf(Stream stream, Func<byte[]> create,
        CancellationToken token) => KsExportRendering.SavePdf(stream, create, token);

    // The snapshot and output are independent of the live UI. Recheck the
    // editor context after each await and publish only a complete staged file.
    private async Task ExportActFileAsync<T>(ActCommandTarget target, string destination,
        string label, SqlServerKsPrintData.EditorExport route,
        Func<CancellationToken, SqlServerKsPrintData.EditorExportReadCheck?, Task<T>> read,
        Func<T, Stream, CancellationToken, (long BuildMs, long SaveMs)> render, bool checkRequisites = false)
    {
        if (_exportInProgress) return;
        // The SaveFileDialog pumps the dispatcher; reject the target captured before it.
        if (!IsVisible || !IsCurrentReadCommand(target))
        {
            SetStatus("Акт или данные изменились. Повторите экспорт.", true);
            return;
        }
        _exportInProgress = true;
        using var cancellation = new CancellationTokenSource();
        _actExportCancellation = cancellation;
        var token = cancellation.Token;
        SaveButton.IsEnabled = false;
        var generation = target.ReadGeneration;
        var attachment = target.AttachmentGeneration;
        bool IsSameView() => IsLoaded && IsVisible &&
            generation == _actLoadGeneration && attachment == _exportAttachmentGeneration;
        var expectedAgreementId = _scopedActAgreementId;
        SqlWriteFeedCursor? exportCursor = null;
        IReadOnlySet<string>? exportKinds = null;
        SqlWriteFeedCursor? validatedCursor = null;
        void RequireExportContext(bool allowObservedAdvance = false)
        {
            token.ThrowIfCancellationRequested();
            if (!IsSameView()) throw new OperationCanceledException();
            if(target.ScopedNonce is null) RequireCurrentActCommand(target);
            else if(!IsCurrentReadCommand(target) || expectedAgreementId != _scopedActAgreementId ||
                _scopedActFeedCursor is not { IsPartial:false } observed ||
                !observed.IsCompletedContinuationOf(target.ScopedCursor) ||
                validatedCursor is not null && !validatedCursor.IsCompletedContinuationOf(observed) ||
                validatedCursor is null && exportCursor is not null && !exportCursor.IsCompletedContinuationOf(observed) &&
                    (!allowObservedAdvance || !observed.IsCompletedContinuationOf(exportCursor)))
                throw new OperationCanceledException();
        }

        ExportFilePublication.PreparedExport? prepared = null;
        var timings = new System.Diagnostics.Stopwatch();
        try
        {
            RequireExportContext();
            SetStatus("Подготовка " + label + "…");
            timings.Start();
            RequireExportContext();
            var proof = target.ScopedNonce is null ? null : CaptureEditorExportProof(target, route);
            var snapshot = await read(token, proof);
            IReadOnlyList<SqlServerKsPrintData.Package>? rendered = null;
            var sqlMs = timings.ElapsedMilliseconds;
            if (target.ScopedNonce is not null)
            {
                // Every package in an owned export must come from the same complete SQL Snapshot.
                (exportCursor, exportKinds) = snapshot switch
                {
                    SqlServerKsPrintData.Package { ReadCursor: { IsPartial:false } singleCursor, ReadKinds: { } singleKinds }
                        => (singleCursor, singleKinds),
                    IReadOnlyList<SqlServerKsPrintData.Package> { Count: > 0 } many
                        when many[0].ReadCursor is { IsPartial:false } batchCursor &&
                            many[0].ReadKinds is { } batchKinds &&
                            many.All(p => ReferenceEquals(p.ReadCursor, batchCursor) &&
                                ReferenceEquals(p.ReadKinds, batchKinds)) => (batchCursor, batchKinds),
                    _ => throw new InvalidOperationException("Нет подтверждённого снимка экспорта КС S-01.")
                };
                rendered = snapshot switch
                {
                    SqlServerKsPrintData.Package only => [only],
                    IReadOnlyList<SqlServerKsPrintData.Package> ordered => ordered,
                    _ => throw new InvalidOperationException("Не найден пакет экспорта КС.")
                };
                if (expectedAgreementId is long agreement && rendered.Any(p => p.Scope.LegalAgreementId != agreement))
                    throw new SqlWriteDependencyException("Изменилась юридическая принадлежность КС-2. Откройте договор заново.");
            }
            RequireExportContext();
            if (checkRequisites)
            {
                IReadOnlyList<SqlServerKsPrintData.Package> packages = snapshot switch
                {
                    SqlServerKsPrintData.Package single => new[] { single },
                    IReadOnlyList<SqlServerKsPrintData.Package> many => many,
                    _ => throw new InvalidOperationException("Не найден снимок реквизитов КС.")
                };
                bool CurrentWarning() => IsSameView() && !token.IsCancellationRequested && IsCurrentReadCommand(target);
                SqlWriteFeedCursor? CurrentFillFloor() => CurrentWarning() && _scopedEditable &&
                    _ownedLinkedAct is null && _details is { Signed: false, ContractLocked: false } &&
                    expectedAgreementId == _scopedActAgreementId ? _scopedActFeedCursor : null;
                var openOwnedFill = target.ScopedNonce is { } editNonce && expectedAgreementId is long legalId
                    ? await KsExportRequisitesDialog.PrepareOwnedFillAsync(this, target.ConnectionString, editNonce,
                        target.ContractId, legalId, packages, CurrentFillFloor, token)
                    : null;
                RequireExportContext();
                if (!KsExportRequisitesDialog.Confirm(this, target.ConnectionString, packages,
                    CurrentWarning, allowFill:target.ScopedNonce is null, openOwnedFill: openOwnedFill))
                {
                    if (IsSameView()) SetStatus("Экспорт отменён. После заполнения реквизитов повторите выгрузку.");
                    return;
                }
                RequireExportContext();
            }

            timings.Restart();
            var phases = (BuildMs: 0L, SaveMs: 0L);
            prepared = await Task.Run(() => ExportFilePublication.Stage(destination,
                stream =>
                {
                    token.ThrowIfCancellationRequested();
                    phases = render(snapshot, stream, token);
                    token.ThrowIfCancellationRequested();
                }), token);
            var renderMs = timings.ElapsedMilliseconds;
            // The owned check and final sibling rename share one Dispatcher
            // turn. Legacy publication keeps its existing worker behavior.
            RequireExportContext(allowObservedAdvance: true);
            if (target.ScopedNonce is { } exportNonce)
            {
                validatedCursor = await SqlServerKsPrintData.ProveOwnedEditorExportAsync(target.ConnectionString,
                    exportNonce, target.ContractId, target.ActId, target.ActNumber!, target.ActDate, route,
                    rendered!, exportCursor, exportKinds, token);
                RequireExportContext();
            }
            timings.Restart();
            if (target.ScopedNonce is null)
                await Task.Run(prepared.Publish);
            else
                prepared.Publish();
            System.Diagnostics.Trace.WriteLine($"KS export: SQL={sqlMs}ms; build={phases.BuildMs}ms; save={phases.SaveMs}ms; render+stage={renderMs}ms; publish={timings.ElapsedMilliseconds}ms");
            if (IsSameView() && IsCurrentReadCommand(target))
                SetStatus("Сохранено: " + Path.GetFileName(destination));
        }
        catch (OperationCanceledException)
        {
            if (IsSameView()) SetStatus("Экспорт отменён.");
        }
        catch (Exception ex)
        {
            if (IsSameView() && token.IsCancellationRequested) SetStatus("Экспорт отменён.");
            else if (IsSameView()) SetStatus("Ошибка сохранения: " + ex.Message, true);
            else System.Diagnostics.Trace.WriteLine("KS export failed after navigation: " + ex.GetType().Name);
        }
        finally
        {
            if (prepared is not null)
                await Task.Run(prepared.Dispose);
            if (ReferenceEquals(_actExportCancellation, cancellation)) _actExportCancellation = null;
            _exportInProgress = false;
            SaveButton.IsEnabled = true;
        }
    }

    /// <summary>«Общая КС-3 на несколько КС-2 (№1.1 + №1.2 → КС-3 №1)…».</summary>
    private void ExportGroup_Click(object sender, RoutedEventArgs e)
    {
        var target = CaptureReadCommand(sender);
        var current = Current;
        if (target is null || current is null || _exportInProgress) return;
        if(target.ScopedNonce is not null)
        {
            if(GroupReportRequested is not { } open) return;
            var report=KsGroupReportWindow.CreateOwnedSchema32(target.ConnectionString,target.ScopedNonce,
                target.ScopedCursor!,target.ContractId,KsWorkspaceProjection.GroupKey(current),member:current,
                expectedAgreementId: _scopedActAgreementId,
                liveCursor: () => IsCurrentReadCommand(target) ? _scopedActFeedCursor : null);
            try { open(this,report); }
            catch(Exception ex) { report.Dispose(); SetStatus("Ошибка расчёта КС-3: "+ex.Message,true); }
            return;
        }
        OpenGroupReport(KsWorkspaceProjection.GroupKey(current), target.Revision, current.Id, () => IsCurrentReadCommand(target));
    }

    private void OpenGroupReport(string key, string expectedRevision, long memberActId, Func<bool> sourceCurrent)
    {
        if (GroupReportRequested is not { } open)
        {
            SetStatus("Откройте КС-3 во вкладке договора.", true);
            return;
        }
        KsGroupReportWindow? report = null;
        try
        {
            report = new KsGroupReportWindow(_connectionString, _contractId, key, expectedRevision, memberActId: memberActId);
            report.EmbeddedSourceCurrent = sourceCurrent;
            open(this, report);
        }
        catch (Exception ex)
        {
            report?.Dispose();
            SetStatus("Ошибка расчёта КС-3: " + ex.Message, true);
        }
    }
}
