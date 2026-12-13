using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

/// <summary>Two real processes over a nonce-owned fixture; no WPF or external SQL endpoint.</summary>
internal static class SqlSeparateProcessChecks
{
    private sealed record ChildOutcome(int ProcessId, Guid Operation, Guid Session, string State,
        string? ErrorType, int? SqlError, bool Isolated, string? Expected, string? Current, string? Entered);

    internal static string[] Run(string cs, Guid nonce, int contract, long row)
    {
        var outcomes = new List<string>();
        foreach (var scenario in new[] { "different_documents", "different_rows", "same_row_independent_fields", "same_cell_conflict" })
        {
            var parentRow = row + 190;
            var childRow = scenario == "different_rows" ? parentRow + 1 : parentRow;
            var childContract = (long)contract;
            if (scenario == "different_documents")
            {
                using var scope = SqlServerDatabase.Open(cs);
                using var target = new SqlCommand("SELECT TOP(1) c.id,p.id FROM dbo.contracts c JOIN dbo.systems sy ON sy.contract_id=c.id " +
                    "JOIN dbo.positions p ON p.system_id=sy.id WHERE c.id<>@parent AND c.kind=N'kp' AND c.stage_of IS NULL " +
                    "AND c.base_contract_id IS NULL AND p.parent_id IS NULL ORDER BY c.id,p.id", scope);
                target.Parameters.AddWithValue("@parent", contract);
                using var targetReader = target.ExecuteReader();
                if (!targetReader.Read()) throw new InvalidOperationException("Independent-document fixture missing.");
                childContract = SqlInteger.ReadInt64(targetReader, 0); childRow = SqlInteger.ReadInt64(targetReader, 1);
            }
            var field = scenario == "same_row_independent_fields" ? "purchase_price" : "note";
            var parentOriginal = SqlNoteWriteBaseline.ReadOriginal(cs, contract, parentRow);
            var parentValue = "parent process " + scenario;
            var childValue = field == "purchase_price" ? "617.25" : "child process " + scenario;
            var parentIntent = parentOriginal.CreateIntent(Guid.NewGuid(), Guid.NewGuid(), parentValue);
            var childOperation = Guid.NewGuid(); var childSession = Guid.NewGuid();
            var output = Path.GetFullPath(Environment.GetEnvironmentVariable("GMC_SQL_CONCUR_OUT")
                ?? throw new InvalidOperationException("Owned process evidence directory required."));
            var readyFile = Path.Combine(output, childOperation.ToString("N") + ".ready");
            var resultFile = Path.Combine(output, childOperation.ToString("N") + ".json");
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var parent = Task.Run(() => SqlWriteExecutor.Execute(cs, parentIntent,
                new SqlWriteAdmissionChecks.HeldProbeAdapter(new SqlNoteWriteAdapter(parentOriginal), entered, release)));
            Process? child = null;
            ChildOutcome? observed = null;
            try
            {
                if (!entered.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Parent process did not acquire its scopes.");
                var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true };
                start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
                start.ArgumentList.Add("--sql-concurrency-peer-write");
                foreach (var (key, value) in new Dictionary<string, string> {
                    ["GMC_S1_PEER_CS"] = cs, ["GMC_S1_PEER_NONCE"] = nonce.ToString("N"),
                    ["GMC_S1_PEER_CONTRACT"] = childContract.ToString(CultureInfo.InvariantCulture),
                    ["GMC_S1_PEER_ROW"] = childRow.ToString(CultureInfo.InvariantCulture), ["GMC_S1_PEER_FIELD"] = field,
                    ["GMC_S1_PEER_INPUT"] = childValue, ["GMC_S1_PEER_OPERATION"] = childOperation.ToString("N"),
                    ["GMC_S1_PEER_SESSION"] = childSession.ToString("N"), ["GMC_S1_PEER_READY"] = readyFile,
                    ["GMC_S1_PEER_RESULT"] = resultFile }) start.Environment[key] = value;
                child = Process.Start(start) ?? throw new InvalidOperationException("Peer process did not start.");
                var deadline = Stopwatch.StartNew();
                while (!File.Exists(readyFile) && !child.HasExited && deadline.Elapsed < TimeSpan.FromSeconds(10))
                    child.WaitForExit(20);
                if (!File.Exists(readyFile)) throw new InvalidOperationException("Peer did not freeze its displayed original.");
                if (scenario != "same_cell_conflict")
                {
                    if (!child.WaitForExit(5000) || child.ExitCode != 0)
                        throw new InvalidOperationException("Independent peer process did not commit while parent retained its scopes.");
                    observed = JsonSerializer.Deserialize<ChildOutcome>(File.ReadAllText(resultFile));
                    if (observed?.State != nameof(SqlWriteExecutionState.ConfirmedApplied))
                        throw new InvalidOperationException("Independent peer process returned no confirmed receipt.");
                }
            }
            finally
            {
                release.Set();
                var parentFinished = parent.Wait(TimeSpan.FromSeconds(10));
                if (child is not null && !child.WaitForExit(10000))
                { child.Kill(entireProcessTree: true); child.Dispose(); throw new TimeoutException("Owned peer process did not drain."); }
                if (child is not null)
                {
                    try
                    {
                        if (child.ExitCode != 0) throw new InvalidOperationException("Owned peer process failed.");
                        observed ??= JsonSerializer.Deserialize<ChildOutcome>(File.ReadAllText(resultFile));
                    }
                    finally { child.Dispose(); }
                }
                if (!parentFinished) throw new TimeoutException("Parent SQL writer did not finish.");
            }
            if (parent.Result.State != SqlWriteExecutionState.ConfirmedApplied || observed is null ||
                observed.ProcessId == Environment.ProcessId || observed.Operation != childOperation || observed.Session != childSession)
                throw new InvalidOperationException("Separate-process identities or parent receipt do not match.");
            if (scenario == "same_cell_conflict" && (observed.State != nameof(SqlWriteExecutionState.Rejected) || !observed.Isolated ||
                observed.Expected != parentOriginal.OriginalNote.Value as string || observed.Current != parentValue || observed.Entered != childValue))
                throw new InvalidOperationException("Peer conflict lost the frozen original/current/entered values.");
            using var verify = SqlServerDatabase.Open(cs);
            using var query = new SqlCommand("SELECT note FROM dbo.positions WHERE id=@parent; SELECT [" + field + "] FROM dbo.positions WHERE id=@child", verify);
            query.Parameters.AddWithValue("@parent", parentRow); query.Parameters.AddWithValue("@child", childRow);
            using var reader = query.ExecuteReader();
            if (!reader.Read() || !Equals(reader.GetValue(0), parentValue) || !reader.NextResult() || !reader.Read())
                throw new InvalidOperationException("Parent process data disappeared.");
            var expectedChild = scenario == "same_cell_conflict" ? parentValue : childValue;
            if (field == "purchase_price" ? reader.GetDouble(0) != 617.25d : !Equals(reader.GetValue(0), expectedChild))
                throw new InvalidOperationException("Separate-process final SQL values differ.");
            var name = "separate_process_" + scenario;
            outcomes.Add(name); Console.WriteLine("PASS " + name);
        }
        return outcomes.ToArray();
    }

    internal static int RunChild()
    {
        try
        {
            string Required(string key) => Environment.GetEnvironmentVariable("GMC_S1_PEER_" + key)
                ?? throw new InvalidOperationException("Missing owned peer argument.");
            var builder = new SqlConnectionStringBuilder(Required("CS"));
            var nonce = Guid.ParseExact(Required("NONCE"), "N").ToString("N");
            if (!Regex.IsMatch(builder.DataSource, @"\A\(localdb\)\\GmcSqlConcur_[0-9a-f]{8}\z", RegexOptions.IgnoreCase) ||
                builder.InitialCatalog != "GmcSmetaPilot_SqlConcur_" + nonce[..12] || !builder.IntegratedSecurity)
                throw new InvalidOperationException("Owned peer endpoint required.");
            using (var identity = new SqlConnection(builder.ConnectionString))
            {
                identity.Open();
                using var proof = new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.__pilot_provenance WHERE token=@token AND database_name=DB_NAME() AND server_name=@@SERVERNAME", identity);
                proof.Parameters.AddWithValue("@token", nonce);
                if (!Equals(proof.ExecuteScalar(), 1L)) throw new InvalidOperationException("Peer fixture nonce mismatch.");
            }
            var contract = long.Parse(Required("CONTRACT"), CultureInfo.InvariantCulture);
            var row = long.Parse(Required("ROW"), CultureInfo.InvariantCulture);
            var operation = Guid.ParseExact(Required("OPERATION"), "N");
            var session = Guid.ParseExact(Required("SESSION"), "N");
            SqlWriteIntent intent; ISqlWriteAdapter adapter;
            switch (Required("FIELD"))
            {
                case "note":
                    var original = SqlNoteWriteBaseline.ReadOriginal(builder.ConnectionString, contract, row);
                    intent = original.CreateIntent(operation, session, Required("INPUT")); adapter = new SqlNoteWriteAdapter(original); break;
                case "purchase_price":
                    var price = SqlPurchasePriceOriginal.ReadOriginal(builder.ConnectionString, contract, row);
                    var command = SqlPurchasePriceKeyCommand.Create(price, operation, session, Required("INPUT"));
                    intent = command.Intent; adapter = command; break;
                default: throw new InvalidOperationException("Unsupported peer field.");
            }
            File.WriteAllText(Required("READY"), "OriginalFrozen");
            var result = SqlWriteExecutor.Execute(builder.ConnectionString, intent, adapter);
            File.WriteAllText(Required("RESULT"), JsonSerializer.Serialize(new ChildOutcome(Environment.ProcessId, operation, session,
                result.State.ToString(), result.ErrorType, result.SqlErrorNumber, result.Conflict?.Isolated == true,
                result.Conflict?.Expected.Value as string, result.Conflict?.Current.Value as string, result.Conflict?.Entered.Value as string)));
            return result.State is SqlWriteExecutionState.ConfirmedApplied or SqlWriteExecutionState.Rejected ? 0 : 1;
        }
        catch (Exception ex) { Console.Error.WriteLine("Owned peer failed: " + ex.GetType().Name); return 1; }
    }
}
