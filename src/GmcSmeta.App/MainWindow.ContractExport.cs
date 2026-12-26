using System.Globalization;
using System.Threading;
using System.Windows;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

/// <summary>Contract print actions: isolated from the estimate editor and its SQL writes.</summary>
public partial class MainWindow
{
    private sealed record KpSnapshot(EstimateDocument Estimate, DocRow Header,
        IReadOnlyDictionary<int, decimal> SystemSmr, SqlServerKpRequisites.Values Requisites,
        decimal SmrPercent, bool ManualNumbering, SqlWriteFeedCursor? Cursor = null,
        IReadOnlySet<string>? ReadKinds = null);

    private bool _kpExportInProgress;

    private static KpSnapshot LoadKpPrintData(string connectionString, int contractId, string? expectedRevision)
    {
        using var conn = SqlServerDatabase.Open(connectionString);
        var startRevision = SqlWriteClientAdmission.ReadLegacyRevision(conn);
        if (string.IsNullOrWhiteSpace(startRevision))
            throw new InvalidOperationException("Не удалось прочитать ревизию SQL Server.");
        if (expectedRevision is not null && startRevision != expectedRevision)
            throw new InvalidOperationException("Смета изменилась. Обновите документ перед экспортом.");
        var snapshot = ReadKpPrintProjection(conn, contractId, null, default);
        if (startRevision != SqlWriteClientAdmission.ReadLegacyRevision(conn))
            throw new InvalidOperationException("Данные документа изменились во время выгрузки. Повторите экспорт.");
        return snapshot;
    }

    private static KpSnapshot ReadKpPrintProjection(SqlConnection conn, int contractId,
        SqlTransaction? transaction, CancellationToken token)
    {
        static DocRow RequireHeader(DocRow? value) =>
            value ?? throw new InvalidOperationException("Документ для экспорта не найден.");
        DocRow header;
        EstimateDocument estimate;
        if (transaction is null)
        {
            header = RequireHeader(Workspace.ReadDocumentMetadata(conn, contractId, token));
            estimate = EstimateReader.Load(conn, contractId);
        }
        else
        {
            // The owned estimate batch can return the same legal header in its last result set.
            var read = EstimateReader.ReadSqlDocumentAsync(conn, contractId, token, transaction,
                includeDiscount: true, captureNativeSectionOrders: false, withMetadata: true).GetAwaiter().GetResult();
            header = RequireHeader(read.Metadata);
            estimate = read.Document;
        }

        // Python Position.cost_unit() prefers the factual procurement cost over
        // the KP's planned purchase_price. Never write either value during export.
        var factual = new Dictionary<int, decimal>();
        using (var command = new SqlCommand(
            "SELECT p.id,pr.cost_price FROM dbo.positions p " +
            "JOIN dbo.systems sy ON sy.id=p.system_id " +
            "JOIN dbo.procurement pr ON pr.position_id=p.id " +
            "WHERE sy.contract_id=@id AND pr.cost_price IS NOT NULL", conn, transaction))
        {
            command.Parameters.Add("@id", System.Data.SqlDbType.Int).Value = contractId;
            using var cancellation = SqlReadCancellation.Register(command, token);
            using var reader = SqlReadCancellation.ExecuteReader(command, token);
            while (reader.Read())
                factual[Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture)] =
                    Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture);
        }
        if (factual.Count > 0)
        {
            EstimateRow Resolve(EstimateRow row) =>
                !row.IsSystem && factual.TryGetValue(row.Id, out var cost)
                    ? row with { PurchasePrice = cost } : row;
            estimate = estimate with
            {
                Rows = estimate.Rows.Select(Resolve).ToArray(),
                PositionsInOrder = estimate.PositionsInOrder.Select(Resolve).ToArray()
            };
        }
        var systemSmr = new Dictionary<int, decimal>();
        using (var command = new SqlCommand(
            "SELECT id,smr_amount FROM dbo.systems WHERE contract_id=@id", conn, transaction))
        {
            command.Parameters.Add("@id", System.Data.SqlDbType.Int).Value = contractId;
            using var cancellation = SqlReadCancellation.Register(command, token);
            using var reader = SqlReadCancellation.ExecuteReader(command, token);
            while (reader.Read())
                systemSmr[Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture)] = reader.IsDBNull(1) ? 0m
                    : Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture);
        }
        var requisites = SqlServerKpRequisites.Read(conn, contractId, transaction, token);
        var percent = (decimal)(requisites.RawSmrPercent ??
            throw new InvalidOperationException("Не указан процент СМР."));
        var manualNumbering = estimate.PrintManualNumbering;
        token.ThrowIfCancellationRequested();
        return new KpSnapshot(estimate, header, systemSmr, requisites, percent, manualNumbering);
    }

    private static KpSnapshot LoadKpPrintData(string connectionString, DocRow expected, string? expectedRevision,
        string? nonce, SqlWriteFeedCursor? displayed)
    {
        var snapshot = nonce is null
            ? LoadKpPrintData(connectionString, expected.Id, expectedRevision)
            : SqlFeedSnapshot.RunOwnedSchema32OnWorker(connectionString, nonce, (conn, tx, token) =>
            {
                var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, token, displayed);
                return ReadKpPrintProjection(conn, expected.Id, tx, token) with
                { Cursor = cursor, ReadKinds = SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn, tx, token) };
            }, CancellationToken.None);
        if (!Equals(DocumentMetadata(expected), DocumentMetadata(snapshot.Header)))
            throw new InvalidOperationException("Реквизиты документа изменились. Обновите список перед экспортом.");
        return snapshot;
    }

    // Check the actual rendered report snapshot after the worker finishes,
    // not the shell cursor observed before the file dialog.
    private static Task<SqlWriteFeedCursor> RequireOwnedKpExportCurrentAsync(string connectionString, string nonce,
        SqlWriteFeedCursor? cursor, IReadOnlySet<string>? kinds,
        Func<SqlConnection, SqlTransaction, CancellationToken, bool> matches, CancellationToken token)
    {
        if (cursor is not { IsPartial: false } || kinds is null)
            throw new SqlWriteDependencyException("Нет полного снимка экспорта КП.");
        return SqlFeedSnapshot.RunOwnedSchema32Async(connectionString, nonce, (conn, tx, ct) =>
        {
            var page = SqlWriteNotificationFeed.ReadCompleteWindow(conn, tx, cursor, out var minimum, token: ct);
            if (!SqlFeedSnapshot.IsSchema32ReadAdmitted(conn, tx, ct))
                throw new SqlWriteDependencyException("Снимок экспорта КП больше недоступен. Повторите экспорт.");
            var enabled = SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn, tx, ct);
            return SqlKpExportProjection.Confirm(cursor, kinds, page, minimum, enabled, () => matches(conn, tx, ct));
        }, token);
    }

    private static bool SameKpPrintProjection(KpSnapshot expected, KpSnapshot fresh) =>
        expected.Header == fresh.Header && expected.SmrPercent == fresh.SmrPercent &&
        expected.ManualNumbering == fresh.ManualNumbering &&
        SqlKpExportProjection.SameEstimate(expected.Estimate, fresh.Estimate) &&
        SqlKpExportProjection.SameAmounts(expected.SystemSmr, fresh.SystemSmr) &&
        SqlKpExportProjection.SameRequisites(expected.Requisites, fresh.Requisites);

    /// <summary>Экспорт КП из редактора сметы (btn_export: «Сохранить в Excel / PDF»).</summary>
    internal void ExportKpDocument(DocRow doc, bool internalPrices = false,
        bool positional = false, bool pdf = false, bool vatLine = false, string? expectedRevision = null,
        Func<bool>? editorOwnerCurrent = null) =>
        ExportKpDocumentCore(doc, internalPrices, positional, pdf, vatLine, expectedRevision, editorOwnerCurrent);

    private async void ExportKpDocumentCore(DocRow doc, bool internalPrices = false,
        bool positional = false, bool pdf = false, bool vatLine = false, string? expectedRevision = null,
        Func<bool>? editorOwnerCurrent = null)
    {
        if (_kpExportInProgress || _sqlConnectionString is not { } connectionString) return;
        if (!CanStartDocumentMutation(doc) || !DocumentLocallyCurrent(doc))
        {
            StatusText.Text = "Сначала завершите сохранение и обновите документ перед экспортом.";
            return;
        }
        // Freeze the protocol on the Dispatcher before the save dialog/worker.
        // Never infer scoped admission from the database name or fall back.
        var route = CaptureDocumentFileRoute(connectionString);
        if (route is null || !DocumentFileRouteCurrent(route)) return;
        var nonce = route.Nonce;
        var displayed = route.Cursor;
        var mode = CurrentMode;
        var page = PageHost.Content;
        KpSnapshot? rendered = null;
        SqlWriteFeedCursor? validatedCursor = null;
        async Task RequireFresh(CancellationToken token)
        {
            var expected = rendered ?? throw new SqlWriteDependencyException("Экспорт КП не сформирован.");
            validatedCursor = await RequireOwnedKpExportCurrentAsync(connectionString, nonce!,
                expected.Cursor, expected.ReadKinds, (conn, tx, ct) =>
                    SameKpPrintProjection(expected, ReadKpPrintProjection(conn, expected.Header.Id, tx, ct)), token);
        }
        bool IsCurrent()
        {
            if (!DocumentFileRouteCurrent(route) || mode != CurrentMode ||
                !ReferenceEquals(page, PageHost.Content) || !CanStartDocumentMutation(doc) ||
                !DocumentLocallyCurrent(doc) || editorOwnerCurrent?.Invoke() == false) return false;
            if (nonce is null) return true;
            var live = ScopedShellCursor;
            if (validatedCursor is not null) return validatedCursor.IsCompletedContinuationOf(live);
            if (rendered?.Cursor is { } renderedCursor)
                return live is not null && (renderedCursor.IsCompletedContinuationOf(live) ||
                    live.IsCompletedContinuationOf(renderedCursor));
            if (live?.IsCompletedContinuationOf(displayed) != true) return false;
            displayed = live;
            return true;
        }
        // Python kp_export._default_file: object-based name, number and date.
        var prefix = doc.Kind switch
        {
            "main" => "Приложение к договору",
            "dop" => "Допсоглашение",
            _ => "КП"
        };
        var objectName = _objects.FirstOrDefault(x => x.Id == doc.ObjectId)?.Name ?? doc.Title;
        var fileName = prefix + " " + objectName
            + (string.IsNullOrWhiteSpace(doc.Name) ? "" : " — " + doc.Name)
            + (doc.Kind != "kp" && !string.IsNullOrWhiteSpace(doc.Number) ? " № " + doc.Number : "")
            + (string.IsNullOrWhiteSpace(doc.Date) ? "" : " " + doc.Date);
        if (internalPrices) fileName += " (закуп-розница)";
        _kpExportInProgress = true;
        try
        {
            if (pdf)
            {
                await ContractDocumentSave.PdfAsync(this, fileName, () =>
                {
                    var snapshot = LoadKpPrintData(connectionString, doc, expectedRevision, nonce, displayed);
                    rendered = snapshot;
                    var effectivePositional = positional ||
                        (!internalPrices && snapshot.Estimate.SmrMode == "pos");
                    if (positional && snapshot.Estimate.SmrMode != "pos")
                        throw new InvalidOperationException("Позиционная форма доступна для режима СМР по позициям.");
                    return KpPdfForms.Create(snapshot.Estimate, snapshot.Header,
                        internalPrices, effectivePositional, vatLine,
                        requisites: snapshot.Requisites, manualNumbering: snapshot.ManualNumbering,
                        smrBySystem: snapshot.SystemSmr);
                }, IsCurrent, nonce is null ? null : RequireFresh);
            }
            else
            {
                await ContractDocumentSave.XlsxAsync(this, fileName, () =>
                {
                    var snapshot = LoadKpPrintData(connectionString, doc, expectedRevision, nonce, displayed);
                    rendered = snapshot;
                    var effectivePositional = positional ||
                        (!internalPrices && snapshot.Estimate.SmrMode == "pos");
                    if (positional && snapshot.Estimate.SmrMode != "pos")
                        throw new InvalidOperationException("Позиционная форма доступна для режима СМР по позициям.");
                    return KpExcelForms.Create(snapshot.Estimate, snapshot.Header,
                        internalPrices, effectivePositional, snapshot.SystemSmr,
                        vatLine: vatLine, requisites: snapshot.Requisites,
                        smrPercent: snapshot.SmrPercent, manualNumbering: snapshot.ManualNumbering);
                }, CancellationToken.None, IsCurrent, nonce is null ? null : RequireFresh);
            }
        }
        catch (Exception ex)
        {
            LogError(ex);
            MessageBox.Show(this, ex.Message, "Экспорт КП",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _kpExportInProgress = false; }
    }
}
