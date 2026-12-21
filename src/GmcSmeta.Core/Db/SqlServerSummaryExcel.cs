using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Revision-fenced whole-document editable summary input. The same
/// raw reader is used for preview and the serializable apply transaction.</summary>
public static partial class SqlServerSummaryExcel
{
    public static SummaryRoundTripPlan.Snapshot Capture(string connectionString, int contractId,
        string expectedRevision, CancellationToken token = default)
    {
        ValidateTarget(contractId, expectedRevision);
        using var conn = SqlReadCancellation.Open(connectionString, token);
        var before = SqlReadCancellation.Revision(conn, token);
        if (before != expectedRevision)
            throw new DBConcurrencyException("Сводная изменилась. Обновите документ.");
        var raw = ReadWriteInputs(conn, null, contractId, before, token);
        var financial = SqlServerCostSummary.Summary(conn, contractId, token);
        if (before != SqlReadCancellation.Revision(conn, token))
            throw new DBConcurrencyException("Данные изменились во время чтения сводной.");
        token.ThrowIfCancellationRequested();
        return SummaryRoundTripPlan.CombineExportInputs(raw, financial);
    }

    internal static (SummaryRoundTripPlan.Snapshot Export, CostSummaryData Financial) CaptureForCalculation(
        SqlConnection conn, SqlTransaction tx, int contractId, bool includeProcurementIdentity, CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        var raw = ReadWriteInputs(conn, tx, contractId, "", token);
        var financial = SqlServerCostSummary.Summary(conn, contractId, out var totals, out _, token,
            transaction: tx, rehearsalSchema: 32, includeProcurementIdentity: includeProcurementIdentity);
        if (totals is null || totals.Id != contractId || raw.Document.Identity.ContractId != contractId)
            throw new SqlWriteDependencyException("Документ сводной больше недоступен.");
        return (SummaryRoundTripPlan.CombineExportInputs(raw, financial), financial);
    }

    public static SummaryRoundTripPlan.Preview Preview(string connectionString, int contractId,
        string expectedRevision, SummaryRoundTrip.ReadResult file, CancellationToken token = default)
    {
        ValidateTarget(contractId, expectedRevision);
        using var conn = SqlReadCancellation.Open(connectionString, token);
        var before = SqlReadCancellation.Revision(conn, token);
        if (before != expectedRevision)
            throw new DBConcurrencyException("Сводная изменилась. Обновите документ.");
        var raw = ReadWriteInputs(conn, null, contractId, before, token);
        if (before != SqlReadCancellation.Revision(conn, token))
            throw new DBConcurrencyException("Данные изменились во время предпросмотра.");
        token.ThrowIfCancellationRequested();
        return SummaryRoundTripPlan.Build(raw, file);
    }

    private static void ValidateTarget(int contractId, string expectedRevision)
    {
        if (contractId <= 0 || string.IsNullOrWhiteSpace(expectedRevision))
            throw new ArgumentException("Нет актуального документа и ревизии.");
    }
}
