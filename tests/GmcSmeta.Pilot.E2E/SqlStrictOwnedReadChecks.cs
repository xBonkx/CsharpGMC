using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

/// <summary>Bounded differential check of the actual owned tab readers, not WPF acceptance.</summary>
internal static class SqlStrictOwnedReadChecks
{
    internal static int Run(bool strictCase = false)
    {
        var cs = Environment.GetEnvironmentVariable("GMC_S1_STRICT_CHECK_CS") ?? throw new InvalidOperationException("Explicit fixture required");
        var nonce = Environment.GetEnvironmentVariable("GMC_S1_STRICT_CHECK_NONCE") ?? "";
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs, nonce);
        using var caseGuard = strictCase ? SqlStrictMetaRevGuard.BeginOwned(cs, nonce) : null;
        var documents = SqlFeedSnapshot.RunOwnedSchema32OnWorker(cs, nonce, (conn, tx, ct) =>
        {
            using var command = new SqlCommand(strictCase ? "SELECT TOP(3) id FROM dbo.contracts WHERE kind=N'kp' AND stage_of IS NULL AND number IN (N'R66 isolated draft 0',N'R66 isolated draft 1') ORDER BY number,id" : "SELECT TOP(3) id FROM dbo.contracts ORDER BY id", conn, tx);
            using var reader = command.ExecuteReader();
            var ids = new List<int>();
            while (reader.Read()) ids.Add(checked((int)reader.GetInt64(0)));
            if (ids.Count != 2) throw new InvalidOperationException("Exact retained two-document fixture required");
            return ids.ToArray();
        }, default);
        string Read(int document, string phase) => SqlFeedSnapshot.RunOwnedSchema32OnWorker(cs, nonce, (conn, tx, ct) =>
        {
            var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct);
            object value;
            switch (phase)
            {
                case "estimate":
                    var estimate = EstimateReader.LoadSqlAsync(conn, document, ct, tx, includeDiscount: true,
                        captureNativeSectionOrders: true).GetAwaiter().GetResult();
                    if (estimate.Positions != 2500) throw new InvalidOperationException("Unexpected estimate size");
                    var metadata = Workspace.ReadDocumentMetadata(conn, document, ct, tx);
                    SqlContractDiscountCommand.Original? discount = null;
                    SqlSectionIdentity? structure = null;
                    // Same optional writer-admission handling as the actual
                    // EstimateView owned read, not a new edit capability.
                    try { discount = SqlContractDiscountCommand.CaptureInSnapshot(conn, tx, document, ct); }
                    catch (SqlWriteDependencyException) { }
                    try { structure = SqlSectionOrderOriginal.ReadOwnedIdentity(conn, tx, document, ct); }
                    catch (SqlWriteDependencyException) { }
                    value = new { estimate, metadata, discount = discount?.Rate, structure = structure?.ContractId };
                    break;
                case "materials":
                    var materials = SqlServerCostSummary.MaterialsDataInSnapshot(conn, tx, document, ct);
                    if (materials.Positions.Count != 2500) throw new InvalidOperationException("Unexpected materials size");
                    try { _ = SqlTotalsArticleOriginal.ReadDirectOwned(conn, tx, document, "kp", ct); }
                    catch (SqlWriteDependencyException) { }
                    value = materials;
                    break;
                case "summary":
                    value = SqlServerCostSummary.Summary(conn, document, out _, out _, ct, transaction: tx, rehearsalSchema: 32);
                    break;
                case "totals":
                    value = SqlServerCostTotals.CaptureOwnedTotalsAsync(cs, nonce, document, checkpoint.Cursor, ct)
                        .GetAwaiter().GetResult().Totals;
                    break;
                default: throw new InvalidOperationException("Unknown read phase");
            }
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value,
                new JsonSerializerOptions { IncludeFields = true }))));
        }, default);
        if (strictCase)
        {
            var phase = Environment.GetEnvironmentVariable("GMC_S01_SQL_PHASE");
            var documentIndex = Environment.GetEnvironmentVariable("GMC_S01_SQL_DOCUMENT_INDEX");
            if (phase is not ("estimate" or "materials" or "summary" or "totals") ||
                documentIndex is not ("0" or "1"))
                throw new InvalidOperationException("Explicit owned SQL case required.");
            return SqlStrictOwnedNoteChecks.Evidence(caseGuard!, () =>
            {
                _ = Read(documents[int.Parse(documentIndex)], phase);
            });
        }
        var expected = new Dictionary<(int, string), string>();
        string[] phases = ["estimate", "materials", "summary", "totals"];
        foreach (var doc in documents)
            foreach (var phase in phases) expected[(doc, phase)] = Read(doc, phase);
        var failures = 0;
        string reportPath;
        using (var guard = SqlStrictMetaRevGuard.BeginOwned(cs, nonce))
        {
            reportPath = guard.ReportPath;
            Task.WhenAll(documents.Select(doc => Task.Run(() =>
            {
                foreach (var phase in phases)
                {
                    try
                    {
                        if (Read(doc, phase) != expected[(doc, phase)]) throw new InvalidOperationException("Projection changed");
                        Console.WriteLine("PASS owned strict " + phase);
                    }
                    catch (Exception ex)
                    {
                        Interlocked.Increment(ref failures);
                        Console.WriteLine("FAIL owned strict " + phase + " " + ex.GetType().Name);
                    }
                }
            }))).GetAwaiter().GetResult();
            Console.WriteLine("Report: " + guard.ReportPath);
        }
        var blocked = File.Exists(reportPath) ? File.ReadAllLines(reportPath).Length : 0;
        if (blocked != 0) failures++;
        var output = Path.GetFullPath(Environment.GetEnvironmentVariable("GMC_S1_STRICT_READ_EVIDENCE")
            ?? Path.Combine("outputs", "S01-Test", "owned-read-evidence.json"));
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        File.WriteAllText(output, JsonSerializer.Serialize(new
        {
            Status = failures == 0 ? "PASS" : "FAIL", Documents = documents.Length,
            RowsPerDocument = 2500, Phases = phases, Blocked = blocked, Failures = failures,
            DifferentialProjectionHashes = expected.Select(pair => new { Document = pair.Key.Item1,
                Phase = pair.Key.Item2, Hash = pair.Value }).ToArray(),
            Scope = "Read-only owned SQL readers; not WPF, writer, or whole-program acceptance"
        }, new JsonSerializerOptions { WriteIndented = true }));
        return failures == 0 ? 0 : 1;
    }
}
