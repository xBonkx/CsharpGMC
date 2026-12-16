using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

/// <summary>Actual application SQL readers on nonempty synthetic scenarios.
/// No legacy fallback, writes, or disabling the diagnostic guard.</summary>
internal static class SqlStrictOwnedExtendedReadChecks
{
    internal static int Run()
    {
        var cs = Environment.GetEnvironmentVariable("GMC_S1_STRICT_CHECK_CS")
            ?? throw new InvalidOperationException("Explicit fixture required.");
        var nonce = Environment.GetEnvironmentVariable("GMC_S1_STRICT_CHECK_NONCE") ?? "";
        var phase = Environment.GetEnvironmentVariable("GMC_S01_SQL_PHASE");
        using var guard = SqlStrictMetaRevGuard.BeginOwned(cs, nonce);
        return SqlStrictOwnedNoteChecks.Evidence(guard, () =>
        {
            if (phase is not ("procurement" or "shipment" or "stages" or "ks-summary" or "ks-groups"))
                throw new InvalidOperationException("Unknown extended strict read case.");
            var target = SqlFeedSnapshot.RunOwnedSchema32OnWorker(cs, nonce, (conn, tx, ct) =>
            {
                using var command = new SqlCommand("""
                    SELECT id,object_id FROM dbo.contracts
                    WHERE number=@number AND kind=@kind AND stage_of IS NULL AND stage_rest=0
                    """, conn, tx);
                command.Parameters.Add("@number", SqlDbType.NVarChar, 64).Value =
                    phase == "stages" ? "S01-DIAG-3" : "S01-DIAG-1";
                command.Parameters.Add("@kind", SqlDbType.NVarChar, 16).Value =
                    phase == "stages" ? "kp" : "main";
                using var reader = command.ExecuteReader();
                Require(reader.Read(), "Missing diagnostic document; fresh fixture required.");
                var result = (Document: checked((int)SqlInteger.ReadInt64(reader, 0)),
                    Object: SqlInteger.ReadInt64(reader, 1));
                Require(!reader.Read(), "Ambiguous diagnostic document.");
                return result;
            }, default);
            switch (phase)
            {
                case "procurement":
                    var buy = SqlServerProcurement.ReadBuySnapshotOwnedSchema32Async(cs, nonce, target.Document)
                        .GetAwaiter().GetResult();
                    Require(buy.ContractId == target.Document && !buy.Cursor.IsPartial, "Incomplete procurement scope.");
                    Require(buy.Snapshot.Rows.Where(row => !row.Work).Select(row => row.PositionId).Distinct().Count() == 3,
                        "Expected all three material positions in procurement.");
                    if (!buy.ProjectionAdmitted || !buy.Snapshot.CanWrite || buy.Originals.Count == 0)
                        throw new StrictFunctionUnavailableException("Procurement loaded but owned editing is not admitted.");
                    break;
                case "stages":
                    var stages = SqlServerStages.CaptureOwnedStageDistributionAsync(cs, nonce, target.Document)
                        .GetAwaiter().GetResult();
                    Require(!stages.Cursor.IsPartial && stages.Stages.Count == 1 && stages.Rows.Count == 3,
                        "Incomplete stage distribution.");
                    Require(stages.Rows.All(row => row.PerStage.Length == 1 && row.PerStage[0] == row.Qty / 2 &&
                        row.Rest == row.Qty - row.PerStage[0]), "Stage quantities or balances differ.");
                    break;
                case "shipment":
                    SqlFeedSnapshot.RunOwnedSchema32OnWorker(cs, nonce, (conn, tx, ct) =>
                    {
                        var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct);
                        var shipment = SqlServerShipments.ShipmentsOf(conn, target.Object, token: ct, transaction: tx)
                            .Single(row => row.Number == "S01-ISSUE-1");
                        var (docs, candidates) = SqlServerShipments.ReadObjectCandidates(conn, target.Object, ct, tx);
                        var lines = SqlServerShipments.LinesOf(conn, shipment.Id, token: ct, transaction: tx);
                        Require(!checkpoint.Cursor.IsPartial && docs.Any(doc => doc.Id == target.Document),
                            "Shipment owner not proved.");
                        Require(lines.Count == 3 && lines.All(row => row.Qty == 1 && row.ContractId == target.Document) &&
                            lines.All(row => candidates.Any(candidate => candidate.PositionId == row.PositionId)),
                            "Shipment rows or candidate identities differ.");
                        return true;
                    }, default);
                    break;
                case "ks-summary":
                    SqlFeedSnapshot.RunOwnedSchema32OnWorker(cs, nonce, (conn, tx, ct) =>
                    {
                        var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct);
                        var (totals, rules) = Totals.ReadOneWithRules(conn, target.Document, ct, tx, rehearsalSchema: 32);
                        Require(totals is not null && totals.Id == target.Document, "Missing contract totals.");
                        var (summary, _) = SqlServerActs.SummaryWithExtras(conn, target.Document, ct,
                            snapshotRules: rules, snapshotForm: totals!.Form, transaction: tx, rehearsalSchema: 32);
                        Require(!checkpoint.Cursor.IsPartial && summary.Acts.Count == 2 && summary.Positions.Count == 3,
                            "Incomplete KS summary.");
                        Require(summary.Positions.All(row => row.PerAct.Count == 2 && row.PerAct.Values.All(qty => qty == 1)),
                            "KS quantities differ from seeded acts.");
                        return true;
                    }, default);
                    break;
                case "ks-groups":
                    var groups = SqlKsGroupCommand.CaptureOwnedSchema32Async(cs, nonce, target.Document)
                        .GetAwaiter().GetResult();
                    Require(groups.AgreementId > 0 && groups.Scope.SelectedDocumentId == target.Document &&
                        groups.Scope.Acts.Count == 2, "Incomplete legal KS group scope.");
                    break;
            }
            Console.WriteLine("PASS owned strict " + phase);
        });
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
