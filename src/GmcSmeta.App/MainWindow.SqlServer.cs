using System.Windows;
using ClosedXML.Excel;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class MainWindow
{
    // Until the SQL Server integration suite is ready, all C# workspace writes are pilot-only.
    private bool SqlWritesEnabled => ScopedShellNonce is null && _serverConn is not null &&
        SqlSchemaCompatibility.IsWritablePilot(_serverConn.Database, _serverConn.DataSource);

    // Modal and compatibility service hosts use the same live shell admission.
    // Call only on the owning Dispatcher, before handing work to a worker.
    internal static bool LegacyServiceAdmissionCurrent(Window window, string? connection)
    {
        window.Dispatcher.VerifyAccess();
        for (Window? owner = window; owner is not null; owner = owner.Owner)
            if (owner is MainWindow shell)
                return shell.LegacyServiceConnectionCurrent(connection);
        var application = Application.Current;
        return application is null || application.Dispatcher.CheckAccess() &&
            (application.MainWindow is not MainWindow main || main.LegacyServiceConnectionCurrent(connection));
    }

    private bool LegacyServiceConnectionCurrent(string? connection) =>
        connection is not null && Dispatcher.CheckAccess() && !_startupClosed &&
        SqlWritesEnabled && connection == _sqlConnectionString;

    // Inherit only an explicitly admitted owned editor. Once inherited, the
    // shell cannot silently route subsequent object/document actions to legacy.
    // R62/R63 will supply the initial binding at application startup.
    private string? _ownedShellNonce;
    private SqlWriteFeedCursor? _ownedShellCursor;
    private bool _ownedShellBindingInvalid;
    // Observation itself is irreversible for this shell. Even a failed or
    // incomplete owned read must not permit a later legacy page or relaunch.
    private string? ScopedShellNonce => _ownedShellNonce ??= (PageHost?.Content as EstimateView)?.ScopedNonce;

    // A shell may outlive its editor. Preserve the journal generation, not
    // merely the fixture nonce. A cached older editor is not a new protocol.
    private SqlWriteFeedCursor? ScopedShellCursor
    {
        get
        {
            if (_ownedShellBindingInvalid) return null;
            var owner = PageHost?.Content as EstimateView;
            if (owner?.ScopedNonce is not { } nonce) return _ownedShellCursor;
            if (_ownedShellNonce is not null && nonce != _ownedShellNonce)
            {
                _ownedShellBindingInvalid = true;
                return null;
            }

            // Pin the first observed owner and advance only within its completed
            // journal history. Leaving a rejected page must not revive an old cursor.
            _ownedShellNonce = nonce;
            var current = owner.ScopedCursor;
            if (current is null) return _ownedShellCursor;
            if (current.IsPartial) return null;
            if (_ownedShellCursor is null || current.IsCompletedContinuationOf(_ownedShellCursor))
                return _ownedShellCursor = current;
            if (_ownedShellCursor.IsCompletedContinuationOf(current)) return _ownedShellCursor;

            _ownedShellBindingInvalid = true;
            return null;
        }
    }

    private SqlWriteFeedCursor RequireScopedShellCursor() =>
        ScopedShellCursor ?? throw new InvalidOperationException("S-01: допуск не подтверждён или поколение протокола изменилось. Откройте исходную тестовую сессию заново.");

    private void RetainScopedShellBinding()
    {
        if (PageHost.Content is EstimateView { ScopedNonce: { } nonce })
        {
            _ = ScopedShellCursor; // Retain the binding (including a rejected history) before detach.
            if (_ownedShellNonce != nonce)
                throw new InvalidOperationException("Изменился допуск S-01.");
        }
    }

    private void RetainScopedNavigationCursor(SqlWriteFeedCursor? cursor)
    {
        if (cursor is null || !cursor.IsCompletedContinuationOf(RequireScopedShellCursor()))
            throw new SqlWriteDependencyException("Изменился снимок навигации S-01. Повторите обновление.");
        _ownedShellCursor = cursor;
    }

    private void PublishScopedObjectRows(Workspace.ScopedObjectNavigation navigation)
    {
        RetainScopedNavigationCursor(navigation.Cursor);
        ++_navigationDataGeneration;
        CancelNavigationRefresh();
        // An ordinary object-card read must update its existing slot,
        // not append the selected folder to the end of the year's list.
        var index = _objects.FindIndex(o => o.Id == navigation.Object.Id);
        if (index >= 0) _objects[index] = navigation.Object;
        else _objects.Add(navigation.Object);
        _docs.RemoveAll(d => d.ObjectId == navigation.Object.Id);
        _docs.AddRange(navigation.Documents);
    }

    private void EditSqlServerObjectProperties(int? id)
    {
        if (_serverConn is null || _sqlConnectionString is null) return;
        if (!SqlWritesEnabled)
            throw new InvalidOperationException("Изменения разрешены только в GmcSmetaPilot_*.");

        if (id is int cardId && CurrentMode != NavigationMode.Kp)
        {
            if (_objects.FirstOrDefault(o => o.Id == cardId && !o.Archived) is not { } target)
                throw new InvalidOperationException("Карточка недоступна для редактирования.");
            OpenAgreementCard(target);
            return;
        }

        // Read revision before opening the dialog to detect concurrent writes during editing.
        var mode = CurrentMode;
        var connection = _sqlConnectionString;
        var targetObject = id is int targetId ? _objects.FirstOrDefault(o => o.Id == targetId) : null;
        var captured = targetObject is not null ? CaptureObjectMutation(targetObject) : null;
        if (id is not null && (targetObject is null || targetObject.Archived || captured is null))
            throw new InvalidOperationException("Карточка изменилась или недоступна.");
        var revision = captured?.Revision ?? SqlServerDatabase.Revision(_serverConn);
        var previous = id is int objectId
            ? SqlServerWorkspace.ReadObject(_serverConn, objectId) : null;
        if (id is int existing && _objects.Any(o => o.Id == existing && o.Archived))
            throw new InvalidOperationException("Архивный объект нельзя изменять.");

        var agreement = id is int groupId
            ? AgreementPresentation.Resolve(Workspace.ReadObjectDocumentMetadata(_serverConn, groupId)) : null;
        var originalTags = SqlServerWorkspace.ObjectTags(_serverConn, previous?.Form ?? "");
        var original = id is int originalId && previous is not null
            ? new SqlServerWorkspace.ObjectHeaderScope(originalId, revision, previous, originalTags) : null;
        var dialog = new ObjectDialog(
            originalTags, previous, agreement, CurrentMode)
            { Owner = this };
        if (string.IsNullOrWhiteSpace(revision) || revision != SqlServerDatabase.Revision(_serverConn))
            throw new InvalidOperationException("Данные изменились во время чтения свойств.");
        // The modal dispatcher can navigate away and return to the same cached page.
        var sourcePage = PageHost.Content;
        var navigationGeneration = _estimateOpenGeneration;
        var sourceConnection = _serverConn;
        if (dialog.ShowDialog() != true || dialog.Values is not { } values) return;
        if (id is not null && !LegacyObjectPropertiesOwnerCurrent(_startupClosed,
            navigationGeneration, _estimateOpenGeneration, sourcePage, PageHost.Content, sourceConnection, _serverConn)) return;
        if (!SqlWritesEnabled || connection != _sqlConnectionString || mode != CurrentMode ||
            (targetObject is not null && !_objects.Any(o => Equals(o, targetObject)))) return;

        var saved = SaveSqlServerObjectProperties(values, id, revision, original);
        ReloadAndSelect(saved);
    }

    internal static bool LegacyObjectPropertiesOwnerCurrent(bool startupClosed, long sourceGeneration,
        long currentGeneration, object? sourcePage, object? currentPage,
        SqlConnection? sourceConnection, SqlConnection? currentConnection) =>
        !startupClosed && sourceGeneration == currentGeneration && ReferenceEquals(sourcePage, currentPage) &&
        ReferenceEquals(sourceConnection, currentConnection);

    private int SaveSqlServerObjectProperties(ObjectProperties values, int? id,
        string? expectedRevision = null, SqlServerWorkspace.ObjectHeaderScope? original = null)
    {
        if (_serverConn is null || _sqlConnectionString is null || !SqlWritesEnabled)
            throw new InvalidOperationException("Доступна только тестовая SQL Server база GmcSmetaPilot_*.");
        var revision = expectedRevision ?? SqlServerDatabase.Revision(_serverConn);
        if (id is int existing)
        {
            SqlServerWorkspace.UpdateObject(_sqlConnectionString, existing, values, revision, original);
            return existing;
        }
        return checked((int)SqlServerWorkspace.CreateObject(_sqlConnectionString, values, revision));
    }

    // The modal may replace the initially selected parent; validate the confirmed ID,
    // not the entry-point source or an inferred legal card.
    internal static bool LegacyNewContractBaseCurrent(ContractDialogResult value, IReadOnlyList<DocRow> metadata,
        int objectId, Func<DocRow, bool> current) => value.BaseContractId is not long id ||
        metadata.Any(d => d.Id == id && d.ObjectId == objectId && !d.IsKpArchived && !d.IsStage && !d.StageRest &&
            (d.Kind is "main" or "kp") && current(d));

    // Existing legacy links may be left untouched even when their base isn't locally editable.
    // Only a newly confirmed positive base of an effective additional agreement needs this gate.
    internal static bool LegacyChangedContractBaseCurrent(ContractInfo original, ContractDialogResult value,
        string effectiveKind, IReadOnlyList<DocRow> metadata, int objectId, Func<DocRow, bool> current) =>
        effectiveKind != "dop" || value.BaseContractId is not > 0 ||
        (original.Kind == effectiveKind && original.BaseContractId == value.BaseContractId) ||
        LegacyNewContractBaseCurrent(value, metadata, objectId, current);

    private async void NewSqlServerContractFlow(int objectId, string kind, long? baseId, long? copyFrom,
        string? expectedRevision = null)
    {
        if (_serverConn is null || _sqlConnectionString is null) return;
        var obj = _objects.FirstOrDefault(o => o.Id == objectId);
        if (obj is null) return;
        try
        {
            if (!SqlWritesEnabled)
                throw new InvalidOperationException("Изменения разрешены только в GmcSmetaPilot_*.");
            if (obj.Archived)
                throw new InvalidOperationException("Архивный объект нельзя изменять.");

            if (CaptureObjectMutation(obj) is not { } captured) return;
            var revision = captured.Revision;
            if (expectedRevision is not null && revision != expectedRevision)
                throw new InvalidOperationException("Документ изменился. Обновите смету.");
            var metadata = Workspace.ReadObjectDocumentMetadata(_serverConn, objectId);
            var contracts = metadata.Where(d => !d.IsKpArchived).Select(d => (Id: (long)d.Id,
                Title: d.Kind == "main" ? AgreementPresentation.FullAnnexTitle(d) : d.Title, d.Kind)).ToList();
            var agreement = baseId is null && copyFrom is null ? AgreementPresentation.Resolve(metadata) : null;
            var sourceIdForCompany = baseId ?? copyFrom;
            var source = sourceIdForCompany is long id ? metadata.FirstOrDefault(d => d.Id == id && (baseId is null || !d.IsStage)) : null;
            if (sourceIdForCompany is not null && (source is null || source.IsKpArchived ||
                !_docs.Any(d => Equals(DocumentMetadata(d), DocumentMetadata(source))) ||
                (source.StageRest && (copyFrom is null || baseId is not null || kind != "kp")) ||
                (baseId is not null && source.Kind != "main") ||
                !CanStartDocumentMutation(source)))
                throw new InvalidOperationException("Исходный документ изменился или больше недоступен. Обновите список.");
            var defaultCompany = sourceIdForCompany is not null ? source?.CompanyId ?? 0L : SqlServerWorkspace.LastCompanyId(_serverConn, objectId);
            var baseCompanies = metadata.Where(d => !d.IsStage && (d.Kind is "main" or "kp"))
                .ToDictionary(d => (long)d.Id, d => d.CompanyId);
            var companies = SqlServerWorkspace.Companies(_serverConn);
            var tags = SqlServerWorkspace.ObjectTags(_serverConn);
            if (string.IsNullOrWhiteSpace(revision) || revision != SqlServerDatabase.Revision(_serverConn))
                throw new InvalidOperationException("Данные изменились. Обновите список и повторите создание.");
            var dialog = new ContractDialog(obj.Name, contracts,
                companies, tags, kind, baseId, copyFrom,
                defaultCompany, allowCopy: true,
                allowExcelImport: kind == "kp" && baseId is null && copyFrom is null,
                agreement: agreement, baseCompanies: baseCompanies)
                { Owner = this };
            dialog.ConfigureAgreements(SqlServerAgreements.Read(_serverConn, objectId));
            if (revision != SqlServerDatabase.Revision(_serverConn))
                throw new InvalidOperationException("Данные изменились во время чтения договоров.");
            // The modal dispatcher can navigate away and return to the same cached page.
            var sourcePage = PageHost.Content;
            var navigationGeneration = _estimateOpenGeneration;
            var sourceConnection = _serverConn;
            if (dialog.ShowDialog() != true || !LegacyObjectPropertiesOwnerCurrent(_startupClosed,
                    navigationGeneration, _estimateOpenGeneration, sourcePage, PageHost.Content, sourceConnection, _serverConn) ||
                !ObjectMutationCurrent(obj, captured)) return;
            if (dialog.ImportExcelRequested)
            {
                await ImportExcelForObjectAsync(objectId);
                return;
            }
            if (dialog.Result is not { } value) return;

            var data = new SqlServerWorkspace.NewContractData(value.Kind, value.Number, value.Date,
                value.Name, value.CompanyId, value.BaseContractId) { AgreementId = value.AgreementId, AnnexNumber = value.AnnexNumber };
            if (source is not null && (!DocumentLocallyCurrent(source) || !CanStartDocumentMutation(source)))
                throw new InvalidOperationException("Исходный документ изменился или занят сохранением.");
            if (value.CopyFrom is long chosen && !metadata.Any(d => d.Id == chosen && !d.IsKpArchived && (!d.StageRest || value.Kind == "kp") &&
                    DocumentLocallyCurrent(d) && CanStartDocumentMutation(d)))
                throw new InvalidOperationException("Источник копии изменился или не принадлежит выбранной карточке.");
            if (!LegacyNewContractBaseCurrent(value, metadata, objectId,
                    d => DocumentLocallyCurrent(d) && CanStartDocumentMutation(d)))
                throw new InvalidOperationException("Выбранное основание ДС изменилось или ещё сохраняется. Обновите список.");
            var created = value.CopyFrom is long sourceId
                ? SqlServerWorkspace.CopyContract(captured.Connection, sourceId, data, revision)
                : SqlServerWorkspace.CreateEmptyContract(captured.Connection, objectId, data, revision);
            ReloadAndSelect(objectId);
            OpenEstimate(checked((int)created));
        }
        catch (Exception ex)
        {
            LogError(ex);
            MessageBox.Show(this, ex.Message, "Не удалось создать документ",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void SaveSqlServerObjectRename(int objectId, string name, string expectedRevision)
    {
        if (_serverConn is null || _sqlConnectionString is null || !SqlWritesEnabled)
            throw new InvalidOperationException("Доступна только тестовая SQL Server база GmcSmetaPilot_*.");
        if (_objects.Any(o => o.Id == objectId && o.Archived))
            throw new InvalidOperationException("Архивный объект нельзя переименовать.");
        if (string.IsNullOrWhiteSpace(expectedRevision) ||
            SqlServerDatabase.Revision(_serverConn) != expectedRevision)
            throw new InvalidOperationException("Объект изменился во время переименования. Обновите список.");
        var current = SqlServerWorkspace.ReadObject(_serverConn, objectId);
        SqlServerWorkspace.UpdateObject(_sqlConnectionString, objectId,
            current with { Name = name }, expectedRevision);
    }

    /// <summary>Смета документа в Excel (kp_export): разделы, строки, количества, цены, суммы.</summary>
    private async void ExportEstimate(DocRow doc)
    {
        if (_kpExportInProgress) return;
        _kpExportInProgress = true;
        try
        {
            if (_serverConn is null || _sqlConnectionString is not { } connection) return;
            if (!CanStartDocumentMutation(doc))
                throw new InvalidOperationException("Сначала завершите сохранение сметы.");
            var route = CaptureDocumentFileRoute(connection);
            if (route is null || !DocumentFileRouteCurrent(route)) return;
            if (route.Nonce is { } nonce)
            {
                var displayed = route.Cursor;
                (DocRow Header, EstimateDocument Estimate)? rendered = null;
                SqlWriteFeedCursor? renderedCursor = null;
                SqlWriteFeedCursor? validatedCursor = null;
                IReadOnlySet<string>? renderedKinds = null;
                (DocRow Header, EstimateDocument Estimate) ReadProjection(SqlConnection conn, SqlTransaction tx,
                    System.Threading.CancellationToken token)
                {
                    var metadata = Workspace.ReadDocumentMetadata(conn, doc.Id, token, tx);
                    if (metadata is null || !Equals(DocumentMetadata(doc), DocumentMetadata(metadata)))
                        throw new InvalidOperationException("Документ изменился. Обновите список перед экспортом.");
                    return (metadata, EstimateReader.LoadSqlAsync(conn, doc.Id, token, tx, includeDiscount: true)
                        .GetAwaiter().GetResult());
                }
                async Task RequireFresh(System.Threading.CancellationToken token)
                {
                    var expected = rendered ?? throw new SqlWriteDependencyException("Экспорт сметы не сформирован.");
                    validatedCursor = await RequireOwnedKpExportCurrentAsync(connection, nonce, renderedCursor,
                        renderedKinds, (conn, tx, ct) =>
                        {
                            var fresh = ReadProjection(conn, tx, ct);
                            return expected.Header == fresh.Header &&
                                SqlKpExportProjection.SameEstimate(expected.Estimate, fresh.Estimate);
                        }, token);
                }
                var page = PageHost.Content;
                var mode = CurrentMode;
                bool IsCurrent()
                {
                    if (!DocumentFileRouteCurrent(route) || !ReferenceEquals(page, PageHost.Content) ||
                        mode != CurrentMode || !CanStartDocumentMutation(doc) || !DocumentLocallyCurrent(doc))
                        return false;
                    var live = ScopedShellCursor;
                    if (validatedCursor is not null) return validatedCursor.IsCompletedContinuationOf(live);
                    if (renderedCursor is not null)
                        return live is not null && (renderedCursor.IsCompletedContinuationOf(live) ||
                            live.IsCompletedContinuationOf(renderedCursor));
                    if (live?.IsCompletedContinuationOf(displayed) != true) return false;
                    displayed = live;
                    return true;
                }

                await ContractDocumentSave.XlsxAsync(this, $"Смета — {doc.Title}", () =>
                {
                    var snapshot = SqlFeedSnapshot.RunOwnedSchema32OnWorker(connection, nonce, (conn, tx, token) =>
                    {
                        var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, token, displayed);
                        return (Projection: ReadProjection(conn, tx, token), Cursor: cursor,
                            ReadKinds: SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn, tx, token));
                    }, System.Threading.CancellationToken.None);
                    rendered = snapshot.Projection;
                    renderedCursor = snapshot.Cursor;
                    renderedKinds = snapshot.ReadKinds;
                    var workbook = new XLWorkbook();
                    try
                    {
                        var sheet = workbook.Worksheets.Add("Лист1");
                        FillEstimateExport(sheet, snapshot.Projection.Estimate);
                        sheet.Columns().AdjustToContents(1, Math.Min(sheet.LastRowUsed()?.RowNumber() ?? 1, 200));
                        return workbook;
                    }
                    catch
                    {
                        workbook.Dispose();
                        throw;
                    }
                }, System.Threading.CancellationToken.None, IsCurrent, RequireFresh);
                return;
            }

            var revision = SqlServerDatabase.Revision(_serverConn);
            if (!DocumentMatchesServer(doc, revision))
                throw new InvalidOperationException("Документ изменился. Обновите список перед экспортом.");
            var legacyEstimate = EstimateReader.Load(_serverConn, doc.Id);
            if (revision != SqlServerDatabase.Revision(_serverConn))
                throw new InvalidOperationException("Данные изменились во время чтения сметы. Повторите экспорт.");
            XlsxExport.Save(this, $"Смета — {legacyEstimate.Title}", sheet => FillEstimateExport(sheet, legacyEstimate));
        }
        catch (Exception ex)
        {
            LogError(ex);
            MessageBox.Show(this, ex.Message, "Экспорт сметы", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _kpExportInProgress = false; }
    }

    private static void FillEstimateExport(IXLWorksheet sheet, EstimateDocument estimate)
    {
        var title = estimate.Title;
        sheet.Cell(1, 1).Value = title;
        sheet.Cell(1, 1).Style.Font.Bold = true;
        if (!string.IsNullOrWhiteSpace(estimate.Company))
        {
            sheet.Cell(2, 1).Value = estimate.Company;
            sheet.Cell(2, 1).Style.Font.Italic = true;
        }
        XlsxExport.Header(sheet, 4, new[] { "№", "Наименование", "Ед.", "Кол-во", "Цена", "Сумма" });
        var row = 5;
        foreach (var r in estimate.Rows)
        {
            if (r.IsSystem)
            {
                var cell = sheet.Cell(row, 2);
                cell.Value = r.Name;
                cell.Style.Font.Bold = true;
                cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#F1F6FD");
                row++;
                continue;
            }
            sheet.Cell(row, 1).Value = r.Num;
            sheet.Cell(row, 2).Value = r.Name;
            sheet.Cell(row, 3).Value = r.Unit;
            sheet.Cell(row, 4).Value = (double)r.Qty;
            if (r.Price != 0m) sheet.Cell(row, 5).Value = (double)r.Price;
            if (r.Amount != 0m) sheet.Cell(row, 6).Value = (double)r.Amount;
            sheet.Range(row, 5, row, 6).Style.NumberFormat.Format = "#,##0.00";
            row++;
        }
        var totals = estimate.Totals;
        row++;
        foreach (var (label, value, bold) in new[]
        {
            ("Материалы", totals.Materials, true),
            ("СМР", totals.Smr, false),
            ("ИТОГО", totals.Total, true),
        })
        {
            sheet.Cell(row, 5).Value = label;
            sheet.Cell(row, 5).Style.Font.Bold = bold;
            sheet.Cell(row, 6).Value = (double)value;
            sheet.Cell(row, 6).Style.NumberFormat.Format = "#,##0.00";
            sheet.Cell(row, 6).Style.Font.Bold = bold;
            row++;
        }
        sheet.Columns(1, 6).AdjustToContents();
        sheet.Column(2).Width = 55;
    }

    /// <summary>Закупки — контроль оборудования по документу (proc_view).</summary>
    private void OpenProcurement(DocRow doc)
    {
        try
        {
            if (_serverConn is null || _sqlConnectionString is null) return;
            var connection = _sqlConnectionString;
            var route = CaptureDocumentFileRoute(connection);
            if (route is null || !DocumentFileRouteCurrent(route)) return;
            if (route.Nonce is not null)
            {
                OpenOwnedTreeWorkspace(doc, "procurement");
                return;
            }
            if (!CanOpenContractWorkspace(doc)) return;
            new ProcurementWindow(connection, doc.Id, doc.Title, null, legacyAdmission:
                () => ScopedShellNonce is null && connection == _sqlConnectionString && !_startupClosed)
                { Owner = this }.Show();
        }
        catch (Exception ex)
        {
            LogError(ex);
            MessageBox.Show(this, ex.Message, "Закупки", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>Выдача на объект — окно ведомостей (ship_view).</summary>
    private void OpenShipments(DocRow doc)
    {
        try
        {
            if (_serverConn is null || _sqlConnectionString is null) return;
            var connection = _sqlConnectionString;
            var route = CaptureDocumentFileRoute(connection);
            if (route is null || !DocumentFileRouteCurrent(route)) return;
            if (route.Nonce is not null)
            {
                OpenOwnedTreeWorkspace(doc, "shipments");
                return;
            }
            if (!CanOpenContractWorkspace(doc)) return;
            new ShipmentsWindow(connection, doc.ObjectId, doc.Title,
                () => ScopedShellNonce is null && connection == _sqlConnectionString && !_startupClosed)
                { Owner = this }.Show();
        }
        catch (Exception ex)
        {
            LogError(ex);
            MessageBox.Show(this, ex.Message, "Выдача на объект", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>КС-2/КС-3 — существующая встроенная вкладка документа.</summary>
    private void OpenActs(DocRow doc)
    {
        try
        {
            if (_serverConn is null || _sqlConnectionString is null) return;
            if (ScopedShellNonce is not null)
            {
                OpenOwnedTreeWorkspace(doc, "acts");
                return;
            }
            if (!CanOpenContractWorkspace(doc)) return;
            OpenEstimate(doc.Id, showActs: true);
        }
        catch (Exception ex)
        {
            LogError(ex);
            MessageBox.Show(this, ex.Message, "КС-2", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private bool _ownedTreeWorkspaceOpening;
    private CancellationTokenSource? _ownedTreeWorkspaceRead;

    // Both the tree command and the admitted editor use the same canonical
    // document identity. Do not open a cached stage parent or a stale card.
    private async void OpenOwnedTreeWorkspace(DocRow doc, string workspace)
    {
        if (_ownedTreeWorkspaceOpening || _sqlConnectionString is not { } connection ||
            CaptureDocumentFileRoute(connection) is not { Nonce: { } nonce } route ||
            !DocumentFileRouteCurrent(route) || !DocumentLocallyCurrent(doc) ||
            !CanStartDocumentMutation(doc) || doc.IsKpArchived ||
            _objects.FirstOrDefault(o => o.Id == doc.ObjectId && !o.Archived) is not { } parent) return;
        var stages = workspace == "stages";
        if (stages ? doc.Kind != "kp" :
            workspace is not ("acts" or "procurement" or "shipments") || doc.Kind is not ("main" or "dop") ||
            doc.IsStage || doc.StageRest) return;
        var fullId = stages ? doc.StageOf ?? doc.Id : (int?)null;
        var full = fullId is int id ? _docs.FirstOrDefault(d => d.Id == id && d.ObjectId == doc.ObjectId &&
            d.Kind == "kp" && !d.IsStage && !d.StageRest && !d.IsKpArchived) : null;
        if (stages && (full is null || !CanStartDocumentMutation(full))) return;
        var cursor = route.Cursor;
        var ownerCursor = route.ScopedOwner?.ScopedCursor;
        var mode = CurrentMode;
        var page = PageHost.Content;
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        bool Current() => !token.IsCancellationRequested && DocumentFileRouteCurrent(route) && CurrentMode == mode &&
            IsEnabled && RootLayout.IsEnabled && !System.Windows.Interop.ComponentDispatcher.IsThreadModal &&
            ObjectRenameBox.Visibility != Visibility.Visible &&
            ReferenceEquals(page, PageHost.Content) && DocumentLocallyCurrent(doc) &&
            CanStartDocumentMutation(doc) && _objects.Any(o => Equals(o, parent)) &&
            (full is null || DocumentLocallyCurrent(full) && CanStartDocumentMutation(full)) &&
            (route.ScopedOwner is null || ReferenceEquals(ownerCursor, route.ScopedOwner.ScopedCursor));
        if (!Current()) return;
        _ownedTreeWorkspaceOpening = true;
        _ownedTreeWorkspaceRead = cancellation;
        try
        {
            var snapshot = await Workspace.ReadOwnedDocumentLinkMetadataAsync(connection, nonce, doc.ObjectId,
                doc.Id, cursor, fullId, token);
            if (!Current()) return;
            // Matching local rows do not prove this Snapshot covers commits the shell observed while opening.
            if (!snapshot.Cursor.IsCompletedContinuationOf(ScopedShellCursor))
                throw new SqlWriteDependencyException("Снимок входа в рабочую вкладку устарел. Повторите открытие.");
            if (!Equals(snapshot.Object, parent) || snapshot.Document is not { } actual ||
                !Equals(DocumentMetadata(actual), DocumentMetadata(doc)) ||
                (full is not null && (snapshot.FullDocument is not { } actualFull ||
                    !Equals(DocumentMetadata(actualFull), DocumentMetadata(full)))))
                throw new SqlWriteDependencyException("Документ или принадлежность этапа изменились. Обновите список.");
            if (workspace == "procurement")
                new ProcurementWindow(connection, doc.Id, doc.Title, nonce, snapshot.Cursor, reportObjectId: doc.ObjectId,
                    scopedReportOwner: () => nonce == ScopedShellNonce && connection == _sqlConnectionString && !_startupClosed
                        ? ScopedShellCursor : null) { Owner = this }.ShowDialog();
            else if (workspace == "shipments")
                new ShipmentsWindow(connection, doc.ObjectId, doc.Title,
                    () => false, nonce, () => nonce == ScopedShellNonce &&
                        connection == _sqlConnectionString && !_startupClosed, snapshot.Cursor,
                    scopedLiveCursor: () => ScopedShellCursor) { Owner = this }.Show();
            else
                OpenEstimate(fullId ?? doc.Id, showStages: stages, showActs: !stages);
        }
        catch (Exception ex)
        {
            if (Current())
            {
                LogError(ex);
                StatusText.Text = "Не удалось открыть рабочую вкладку: " + ex.Message;
            }
        }
        finally
        {
            if (ReferenceEquals(_ownedTreeWorkspaceRead, cancellation)) _ownedTreeWorkspaceRead = null;
            _ownedTreeWorkspaceOpening = false;
        }
    }

    internal bool CanOfferOwnedEstimateComparison(DocRow doc, EstimateView page) =>
        ScopedShellNonce is not null && CurrentMode != NavigationMode.Archive &&
        IsCurrentEstimatePage(doc.Id, doc.ObjectId, page) && DocumentLocallyCurrent(doc) &&
        (SqlServerCompare.IsOrdinaryKp(doc) || SqlServerCompare.IsOwnedApplication(doc)) &&
        _objects.Any(o => o.Id == doc.ObjectId && !o.Archived) &&
        _docs.Any(d => d.Id != doc.Id && SqlServerCompare.IsOwnedComparisonCandidate(doc, d));

    /// <summary>Сравнить документ с другим КП/договором объекта (compare_view).</summary>
    private void OpenCompare(DocRow doc, string? expectedRevision = null, Func<bool>? actionOwnerCurrent = null)
    {
        try
        {
            if (_serverConn is null || _sqlConnectionString is not { } connection) return;
            var route = CaptureDocumentFileRoute(connection);
            if (route is null || !DocumentFileRouteCurrent(route)) return;
            var ordinaryKpOnly = route.Nonce is not null && actionOwnerCurrent is not null;
            var applicationOrigin = ordinaryKpOnly && SqlServerCompare.IsOwnedApplication(doc) ? doc : null;
            var mode = CurrentMode;
            bool OwnerCurrent() => DocumentFileRouteCurrent(route) && (!ordinaryKpOnly ||
                mode == CurrentMode && actionOwnerCurrent?.Invoke() == true && route.ScopedOwner is { } page &&
                CanOfferOwnedEstimateComparison(doc, page));
            if (!OwnerCurrent()) return;
            if (route.Nonce is not null)
            {
                if (!DocumentLocallyCurrent(doc) || !ordinaryKpOnly && !CanStartDocumentMutation(doc)) return;
            }
            else if (expectedRevision is not null && !DocumentMatchesServer(doc, expectedRevision))
                throw new InvalidOperationException("Документ изменился. Обновите смету.");
            bool AllowedDocument(DocRow candidate) => candidate.ObjectId == doc.ObjectId &&
                (!ordinaryKpOnly || SqlServerCompare.IsOwnedComparisonCandidate(doc, candidate));
            var docs = _docs.Where(AllowedDocument)
                .OrderBy(d => d.Order).ThenBy(d => d.Id)
                .Select(d => (Id: (int)d.Id, d.Title)).ToList();
            if (docs.Count < 2)
            {
                StatusText.Text = "В объекте один документ — сравнивать не с чем.";
                return;
            }
            bool SelectionCurrent(int a, int b) => OwnerCurrent() && a != b &&
                docs.Any(d => d.Id == a) && docs.Any(d => d.Id == b) &&
                _docs.Any(d => d.Id == a && AllowedDocument(d) && (ordinaryKpOnly || CanStartDocumentMutation(d))) &&
                _docs.Any(d => d.Id == b && AllowedDocument(d) && (ordinaryKpOnly || CanStartDocumentMutation(d)));
            var dialog = new CompareDialog(connection, doc.Id, docs, route.Nonce, doc.ObjectId,
                route.Cursor, route.Nonce is null ? null : SelectionCurrent,
                route.Nonce is null ? null : () => ScopedShellCursor, ordinaryKpOnly, applicationOrigin) { Owner = this };
            if (ordinaryKpOnly && route.ScopedOwner is { } scopedOwner)
            {
                void RetireComparison(object sender, RoutedEventArgs args) => dialog.Close();
                scopedOwner.Unloaded += RetireComparison;
                try { if (OwnerCurrent()) dialog.ShowDialog(); }
                finally { scopedOwner.Unloaded -= RetireComparison; }
            }
            else dialog.ShowDialog();
        }
        catch (Exception ex)
        {
            LogError(ex);
            MessageBox.Show(this, ex.Message, "Сравнение", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>Открыть режим этапов внутри полного КП, без отдельной матрицы.</summary>
    private void OpenStages(DocRow doc)
    {
        try
        {
            if (_serverConn is null || _sqlConnectionString is null) return;
            if (ScopedShellNonce is not null)
            {
                OpenOwnedTreeWorkspace(doc, "stages");
                return;
            }
            if (doc.Kind != "kp" || doc.IsKpArchived ||
                _objects.FirstOrDefault(o => o.Id == doc.ObjectId && !o.Archived) is not { } parent ||
                CaptureObjectMutation(parent) is not { } captured ||
                !DocumentMatchesServer(doc, captured.Revision) || !CanStartDocumentMutation(doc)) return;
            var fullId = SqlServerStages.FullOf(_serverConn, doc.Id);
            if (fullId != (doc.StageOf ?? doc.Id) ||
                _docs.FirstOrDefault(d => d.Id == fullId && d.ObjectId == doc.ObjectId &&
                    d.Kind == "kp" && !d.IsStage && !d.StageRest) is not { } full ||
                !DocumentMatchesServer(full, captured.Revision) || !CanStartDocumentMutation(full))
                throw new InvalidOperationException("Полное КП изменилось или ещё сохраняется. Обновите список.");
            OpenEstimate(checked((int)fullId), showStages: true);
        }
        catch (Exception ex)
        {
            LogError(ex);
            MessageBox.Show(this, ex.Message, "Этапы", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    internal async void RefreshStageNavigation(EstimateView page, int contractId)
    {
        if (_serverConn is null || !ReferenceEquals(PageHost.Content, page)) return;
        try
        {
            await ReloadNavigationDataAsync();
        }
        catch (Exception ex)
        {
            LogError(ex);
            StatusText.Text = "Не удалось обновить список: " + ex.Message + " · Повторите F5.";
            return;
        }
        if (_startupClosed || !ReferenceEquals(PageHost.Content, page)) return;
        if (_docs.FirstOrDefault(d => d.Id == contractId) is { } doc)
            SynchronizeNavigation(doc, rebuildTree: true);
    }

    // The source is still the exact owner of the verified restoration.
    // Patch only its affected object, not unrelated cached navigation rows.
    // A restored document must open through the same admitted protocol.
    internal long ScopedTrashNavigationGeneration => _navigationDataGeneration;

    internal void PublishScopedTrashNavigation(EstimateView source, Workspace.ScopedObjectNavigation navigation)
    {
        if (_startupClosed || _serverConn is null || _sqlConnectionString is not { } connection ||
            source.ScopedNonce is not { } nonce || source.ScopedCursor != navigation.Cursor ||
            !ReferenceEquals(PageHost.Content, source) || !source.CanOpenOwnedFiles(connection, nonce)) return;
        RetainScopedShellBinding();
        PublishScopedTrashNavigation(nonce, navigation);
    }

    private void PublishScopedTrashNavigation(string nonce, Workspace.ScopedObjectNavigation navigation)
    {
        if (_startupClosed || _serverConn is null || _sqlConnectionString is not { } connection ||
            ScopedShellNonce != nonce) return;
        try
        {
            var obj = navigation.Object;
            var restored = navigation.RestoredDocumentId is int target
                ? navigation.Documents.Single(d => d.Id == target && d.ObjectId == obj.Id) : null;
            if (restored is not null && _estimateCache.TryGetValue(restored.Id, out var cached) &&
                !cached.CanTransferDocument)
                throw new InvalidOperationException("Восстановленный документ уже содержит незавершённые локальные операции.");
            PublishScopedObjectRows(navigation);
            if (restored is null)
            {
                SelectObjectFromNavigation(obj, scopedNavigation: navigation);
                return;
            }
            OpenScopedEstimate(restored, connection, nonce, rebuildTree: true);
        }
        catch (Exception ex)
        {
            LogError(ex);
            StatusText.Text = "Восстановление подтверждено; не удалось открыть результат: " + ex.Message;
        }
    }

    private void OpenScopedEstimate(DocRow restored, string connection, string nonce,
        int? focusPosition = null, bool showStages = false, bool showActs = false, bool rebuildTree = false,
        ContractActsWorkspace.OwnedDraftTarget? draftAct=null)
    {
        if (_serverConn is null || ScopedShellNonce != nonce || _sqlConnectionString != connection ||
            _startupClosed) return;
        if (!CanLeaveScopedEstimate())
            throw new InvalidOperationException("Сначала завершите текущие правки и сверку.");
        if (KpCopyUndoAffects(restored.Id))
            throw new InvalidOperationException("Сначала сверьте отмену копии КП через F5.");
        if (EmptyKpTrashAffects(restored.Id))
            throw new InvalidOperationException("Сначала сверьте перенос документа в корзину через F5.");
        if (LegalTransferAffects(restored.Id))
            throw new InvalidOperationException("Сначала сверьте перенос приложения через F5.");
        if (_shellTrashPending is { } pending && TrashAffectsContract(pending.Command.Adapter, restored.Id))
            throw new InvalidOperationException("Сначала сверьте операцию корзины через F5.");
        if (_estimateCache.TryGetValue(restored.Id, out var cached) && !cached.CanTransferDocument)
            throw new InvalidOperationException("Документ содержит незавершённые локальные операции.");
        RetainScopedShellBinding();
        var cursor = RequireScopedShellCursor();
        var linkedOpening=restored is {Kind:"kp",StageOf:int full,StageRest:false,Locked:false} &&
            _estimateCache.TryGetValue(full,out var parentPage)?parentPage.CaptureLinkedMoneySource(connection,nonce,cursor,navigation:true):null;
        _pendingEstimateFocus = focusPosition;
        _pendingEstimateActs = showActs && draftAct is null;
        ActivateDocumentsWorkspace();
        EstimateView page;
        if (cached is not null && cached.ScopedNonce == nonce && cached.ScopedCursor is { } cachedCursor &&
            (cursor.IsCompletedContinuationOf(cachedCursor) || cachedCursor.IsCompletedContinuationOf(cursor)) &&
            cached.MatchesDocumentIdentity(restored))
        {
            page = cached;
            page.RequireScopedRefreshOnAttach(cursor,linkedOpening);
        }
        else
        {
            _estimateCache.Remove(restored.Id);
            _estimateCacheOrder.Remove(restored.Id);
            page = new EstimateView(_serverConn, restored, connection, nonce, cursor,linkedOpening);
            CacheEstimate(restored.Id, page);
        }
        if(draftAct is not null)page.RequestOwnedContractAct(draftAct);
        ShowPage(page);
        _selectedObject = null;
        _openDocumentId = restored.Id;
        SynchronizeNavigation(restored, rebuildTree);
        CompleteEstimateOpen(restored, page, loading: true);
        if (showStages) page.RequestInlineStages();
    }

    private static bool OwnedKs2DraftDocument(DocRow? document,int id,int objectId,long agreement) =>
        document is {Kind:"main" or "dop",IsStage:false,StageRest:false,IsKpArchived:false,LegalIdentity:{ActiveCard:true}} &&
        document.Id==id && document.ObjectId==objectId && document.LegalIdentity.AgreementId==agreement &&
        document.LegalIdentity.CompanyId==document.CompanyId;

    private static bool OwnedKs2DraftMember(AllContractActsWindow.OwnedReadOnlyActTarget target,SqlServerKsContractScope.Scope scope) =>
        target.FromTree && target.ReportLines is null && !target.Act.Signed && target.Act.Id>0 && target.AgreementId>0 &&
        target.Act.ContractId!=target.OverviewDocumentId && scope.SelectedDocumentId==target.OverviewDocumentId &&
        scope.LegalAgreementId==target.AgreementId && scope.Documents.Any(d=>d.Id==target.OverviewDocumentId) &&
        scope.Documents.Any(d=>d.Id==target.Act.ContractId) &&
        scope.Acts.SingleOrDefault(a=>a.Id==target.Act.Id && a.ContractId==target.Act.ContractId) is {Signed:false} actual &&
        actual.Number==target.Act.Number && actual.Date==target.Act.Date && actual.PeriodFrom==target.Act.PeriodFrom &&
        actual.PeriodTo==target.Act.PeriodTo;

    // A direct tree draft in another appendix navigates to its actual owner.
    // Use the ordinary document navigation and editor, not an editable clone
    // embedded under the other document's current write/session context.
    internal bool TryNavigateToOwnedKs2Draft(AllContractActsWindow.OwnedReadOnlyActTarget target,
        SqlWriteFeedCursor readFloor,Func<bool> sourceCurrent)
    {
        if(!target.FromTree || target.ReportLines is not null || target.Act.Signed || target.Act.Id<=0 ||
            target.Act.ContractId is <=0 or >int.MaxValue || target.Act.ContractId==target.OverviewDocumentId ||
            !readFloor.IsCompletedContinuationOf(target.Cursor) || !sourceCurrent() || _startupClosed || !_ready ||
            _openDocumentId!=target.OverviewDocumentId || PageHost.Content is not EstimateView source ||
            _docs.SingleOrDefault(d=>d.Id==target.OverviewDocumentId) is not {} host ||
            target.Nonce!=ScopedShellNonce || target.Connection!=_sqlConnectionString ||
            !source.CanOpenOwnedFiles(target.Connection,target.Nonce) || !OwnedKs2DraftDocument(host,host.Id,host.ObjectId,target.AgreementId))return false;
        var navigation=_estimateOpenGeneration;var dataGeneration=_navigationDataGeneration;var sourceCursor=source.ScopedCursor;
        if(ScopedShellCursor is not {IsPartial:false} shellFloor)return false;
        var destination=checked((int)target.Act.ContractId);
        bool Current()=>!_startupClosed && _ready && navigation==_estimateOpenGeneration && dataGeneration==_navigationDataGeneration &&
            ReferenceEquals(PageHost.Content,source) && _openDocumentId==host.Id && target.Nonce==ScopedShellNonce &&
            target.Connection==_sqlConnectionString && ReferenceEquals(sourceCursor,source.ScopedCursor) && sourceCurrent() &&
            source.CanOpenOwnedFiles(target.Connection,target.Nonce);
        async Task OpenAsync()
        {
            bool publishing=false;
            try
            {
                var floor=SqlFeedSnapshot.RequireRecoveryBasis(readFloor,shellFloor);
                var fresh=await SqlFeedSnapshot.RunOwnedSchema32Async(target.Connection,target.Nonce,(conn,tx,ct)=>
                {
                    var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,floor);
                    // The existing lightweight legal membership read detects
                    // deleted/moved/signed acts without recalculating KS sums.
                    var scope=SqlServerKsContractScope.Read(conn,host.Id,32,ct,tx,requireOverview:true,membershipOnly:true);
                    if(!OwnedKs2DraftMember(target,scope))throw new SqlWriteDependencyException("Выбранная КС-2 изменилась. Обновите список актов.");
                    return Workspace.ReadScopedObjectNavigation(conn,tx,host.ObjectId,destination,cursor,ct);
                },default);
                if(!Current())return;
                if(fresh.Object.Id!=host.ObjectId || fresh.Object.Archived ||
                    !fresh.Cursor.IsCompletedContinuationOf(ScopedShellCursor) ||
                    !fresh.Documents.Any(d=>OwnedKs2DraftDocument(d,host.Id,host.ObjectId,target.AgreementId)) ||
                    fresh.Documents.SingleOrDefault(d=>OwnedKs2DraftDocument(d,destination,host.ObjectId,target.AgreementId)) is not {} owner)
                    throw new SqlWriteDependencyException("Приложение выбранной КС-2 больше не принадлежит этому договору.");
                if(!CanLeaveScopedEstimate())return;
                if(_estimateCache.TryGetValue(destination,out var cached) && !cached.CanTransferDocument)
                    throw new SqlWriteDependencyException("Приложение содержит незавершённые локальные операции.");
                RetainScopedShellBinding();
                publishing=true;
                PublishScopedObjectRows(fresh);
                OpenScopedEstimate(owner,target.Connection,target.Nonce,showActs:true,rebuildTree:true,
                    draftAct:new(destination,target.AgreementId,target.Act.Id,fresh.Cursor));
            }
            catch(Exception ex)
            {
                if(Current() || publishing && (ReferenceEquals(PageHost.Content,source) && _openDocumentId==host.Id && sourceCurrent() ||
                    _openDocumentId==destination && target.Nonce==ScopedShellNonce && target.Connection==_sqlConnectionString))
                { LogError(ex); StatusText.Text="Не удалось открыть приложение КС-2: "+ex.Message; }
            }
        }
        _=OpenAsync();
        return true;
    }

    /// <summary>
    /// Open a stage from the embedded estimate stage card. The existing main
    /// window remains the sole owner of navigation and document selection.
    /// </summary>
    private long _stageNavigationRequest;
    private CancellationTokenSource? _stageNavigationCancellation;

    internal async void NavigateToStageEstimate(EstimateView source, int stageId, int objectId,
        int fullId, bool isRest, string expectedRevision, SqlWriteFeedCursor? stageCursor, Func<bool> sourceCurrent)
    {
        if (_startupClosed || !_ready || _serverConn is null || _sqlConnectionString is not { } connection ||
            string.IsNullOrWhiteSpace(expectedRevision) || !sourceCurrent() ||
            !ReferenceEquals(PageHost.Content, source)) return;
        var nonce = source.ScopedNonce;
        if (nonce != ScopedShellNonce) return;
        var sourceCursor = source.ScopedCursor;
        if (nonce is not null && (stageCursor?.IsCompletedContinuationOf(sourceCursor) != true ||
            !source.CanOpenOwnedFiles(connection, nonce))) return;
        var request = ++_stageNavigationRequest;
        var navigation = _estimateOpenGeneration;
        var dataGeneration = _navigationDataGeneration;
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        var previous = _stageNavigationCancellation;
        _stageNavigationCancellation = cancellation;
        bool Current() => !token.IsCancellationRequested && !_startupClosed && _ready && request == _stageNavigationRequest &&
            navigation == _estimateOpenGeneration && dataGeneration == _navigationDataGeneration &&
            connection == _sqlConnectionString && ReferenceEquals(PageHost.Content, source) &&
            nonce == ScopedShellNonce && source.ScopedNonce == nonce && source.ScopedCursor == sourceCursor && sourceCurrent();
        try
        {
            // Only a new admitted stage request supersedes this route's read.
            previous?.Cancel();
            if (!Current()) return;
            if (nonce is not null)
            {
                // Inherit only the active editor's owned binding. The same
                // object-local projection used for verified restoration
                // avoids a database-wide navigation read or meta.rev.
                var owned = await SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
                {
                    if (stageCursor?.IsCompletedContinuationOf(sourceCursor) != true)
                        throw new SqlWriteDependencyException("Нет согласованного снимка этапов S-01.");
                    var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, stageCursor);
                    return Workspace.ReadScopedObjectNavigation(conn, tx, objectId, stageId, cursor, ct);
                }, token);
                if (!Current()) return;
                var target = owned.Documents.SingleOrDefault(d => d.Id == stageId &&
                    d.ObjectId == objectId && d.Kind == "kp" && d.StageOf == fullId &&
                    d.StageRest == isRest && !d.IsKpArchived);
                if (target is null || owned.Object.Id != objectId ||
                    !owned.Documents.Any(d => d.Id == fullId && d.ObjectId == objectId &&
                        d.Kind == "kp" && !d.IsStage && !d.StageRest && !d.IsKpArchived))
                    throw new SqlWriteDependencyException("КП больше не принадлежит выбранному распределению.");
                if (_estimateCache.TryGetValue(stageId, out var cached) && !cached.CanTransferDocument)
                    throw new InvalidOperationException("КП этапа содержит незавершённые правки.");
                RetainScopedShellBinding();
                PublishScopedObjectRows(owned);
                OpenScopedEstimate(target, connection, nonce, rebuildTree: true);
                return;
            }

            // Do not call async-void ReloadAndSelect: its late completion used to
            // replace the opened stage with the object page. Fence the metadata
            // against the same revision as the clicked distribution snapshot.
            var loaded = await Task.Run(async () =>
            {
                using var conn = await SqlServerDatabase.OpenAsync(connection, token).ConfigureAwait(false);
                if (await SqlServerDatabase.RevisionAsync(conn, token).ConfigureAwait(false) != expectedRevision)
                    throw new InvalidOperationException("Распределение изменилось. Обновите смету.");
                var data = Workspace.ReadConsistentNavigation(conn, token);
                if (await SqlServerDatabase.RevisionAsync(conn, token).ConfigureAwait(false) != expectedRevision)
                    throw new InvalidOperationException("Распределение изменилось. Обновите смету.");
                return data;
            }, token);
            if (!Current()) return;
            var doc = loaded.Documents.FirstOrDefault(d => d.Id == stageId &&
                d.ObjectId == objectId && d.Kind == "kp" && d.StageOf == fullId &&
                d.StageRest == isRest);
            if (doc is null || !loaded.Objects.Any(o => o.Id == objectId) ||
                !loaded.Documents.Any(d => d.Id == fullId && d.ObjectId == objectId &&
                    d.Kind == "kp" && !d.IsStage && !d.StageRest))
                throw new InvalidOperationException("КП больше не принадлежит выбранному распределению.");
            ++_navigationDataGeneration;
            CancelNavigationRefresh();
            ApplyNavigationData(loaded.Objects, loaded.Documents);
            SynchronizeNavigation(doc, rebuildTree: true);
            OpenEstimate(stageId);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!Current()) return;
            LogError(ex);
            StatusText.Text = "Не удалось открыть КП этапа: " + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_stageNavigationCancellation, cancellation)) _stageNavigationCancellation = null;
        }
    }

    /// <summary>
    /// Свойства документа в SQL Server-режиме — эталон _edit_document_properties:
    /// подписанные документы и этапы не открываются, НДС меняется вместе с организацией.
    /// </summary>
    private void EditSqlServerContractProperties(DocRow doc, bool makeContract, string? expectedRevision = null)
    {
        if (_serverConn is null || _sqlConnectionString is null) return;
        try
        {
            if (!SqlWritesEnabled)
                throw new InvalidOperationException("Изменения разрешены только в GmcSmetaPilot_*.");
            if (_objects.Any(o => o.Id == doc.ObjectId && o.Archived))
                throw new InvalidOperationException("Архивный объект нельзя изменять.");

            // Ревизия читается до диалога: правка другим сотрудником во время набора отвергается.
            if (_objects.FirstOrDefault(o => o.Id == doc.ObjectId && !o.Archived) is not { } parent ||
                CaptureObjectMutation(parent) is not { } captured || !CanStartDocumentMutation(doc)) return;
            var revision = captured.Revision;
            if (!DocumentMatchesServer(doc, revision) ||
                (expectedRevision is not null && revision != expectedRevision))
                throw new InvalidOperationException("Документ изменился. Обновите список.");
            var info = SqlServerWorkspace.ReadContract(_serverConn, doc.Id);
            if (info.Locked || info.StageOf is not null)
            {
                // Python в этом случае просто не открывает свойства.
                StatusText.Text = info.Locked
                    ? "Документ подписан — свойства недоступны."
                    : "Это этап другого документа — реквизиты меняются у полного КП.";
                return;
            }

            var objectName = _objects.FirstOrDefault(o => o.Id == doc.ObjectId)?.Name ?? "";
            var metadata = Workspace.ReadObjectDocumentMetadata(_serverConn, doc.ObjectId);
            var mains = metadata.Where(d => !d.IsStage && (d.Kind is "main" or "kp"))
                .Select(d => ((long)d.Id, d.Kind == "main" ? AgreementPresentation.FullAnnexTitle(d) : d.Title)).ToList();
            var companies = SqlServerWorkspace.Companies(_serverConn);
            var tags = SqlServerWorkspace.ObjectTags(_serverConn, info.Form);
            var agreement = makeContract && info.Kind == "kp" ? AgreementPresentation.Resolve(metadata) : null;
            if (string.IsNullOrWhiteSpace(revision) || revision != SqlServerDatabase.Revision(_serverConn))
                throw new InvalidOperationException("Данные изменились. Обновите список и повторите открытие свойств.");
            var dialog = new ContractDialog(objectName, info, companies,
                tags, mains, makeContract, agreement,
                metadata.Where(d => !d.IsStage && (d.Kind is "main" or "kp"))
                    .ToDictionary(d => (long)d.Id, d => d.CompanyId)) { Owner = this };
            var legalCards = SqlServerAgreements.Read(_serverConn, doc.ObjectId);
            // DocumentMatchesServer already confirmed this metadata at the dialog revision.
            var legalId = doc.LegalIdentity?.AgreementId;
            var annexNumber = doc.LegalIdentity?.AnnexNumber ?? "";
            dialog.ConfigureAgreements(legalCards, legalId, annexNumber);
            var original = new SqlServerWorkspace.ContractHeaderScope(revision, info, doc, tags, legalId, annexNumber);
            if (revision != SqlServerDatabase.Revision(_serverConn))
                throw new InvalidOperationException("Данные изменились во время чтения договоров.");
            // The modal dispatcher can navigate away and return to the same cached page.
            var sourcePage = PageHost.Content;
            var navigationGeneration = _estimateOpenGeneration;
            var sourceConnection = _serverConn;
            if (dialog.ShowDialog() != true || dialog.Result is not { } value || _startupClosed) return;
            if (navigationGeneration != _estimateOpenGeneration ||
                !ReferenceEquals(sourcePage, PageHost.Content) ||
                !ReferenceEquals(sourceConnection, _serverConn))
            {
                StatusText.Text = "Рабочая вкладка изменилась. Откройте свойства документа заново.";
                return;
            }
            if (!ObjectMutationCurrent(parent, captured) || !DocumentLocallyCurrent(doc) ||
                !CanStartDocumentMutation(doc)) return;

            // Python: make_contract при выборе «КП» превращает документ в договор.
            var kind = makeContract && value.Kind == "kp" ? "main" : value.Kind;
            if (!LegacyChangedContractBaseCurrent(info, value, kind, metadata, doc.ObjectId,
                    d => DocumentLocallyCurrent(d) && CanStartDocumentMutation(d)))
                throw new InvalidOperationException("Выбранное основание ДС изменилось или ещё сохраняется. Обновите список.");
            var changed = SqlServerWorkspace.UpdateContract(captured.Connection, doc.Id,
                new ContractProperties(kind, value.Number, value.Date, value.Name, value.CompanyId,
                    value.BaseContractId, value.VatRate, value.Note, value.Form) { AgreementId = value.AgreementId, AnnexNumber = value.AnnexNumber }, revision, original);

            if (!changed) return;      // как в эталоне: без изменений страница не перечитывается
            ReloadAndSelect(doc.ObjectId);
            OpenEstimate(doc.Id);
        }
        catch (Exception ex)
        {
            LogError(ex);
            MessageBox.Show(this, ex.Message, "Не удалось сохранить документ",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
