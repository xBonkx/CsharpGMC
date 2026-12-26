using System.Collections.Concurrent;
using System.Data;
using System.Diagnostics;
using System.Text;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Conservative, process-local test tripwire, never SQL authorization.
/// Unknown metadata shapes fail closed. No SQL/values are included in errors.</summary>
internal sealed class SqlStrictMetaRevGuard : IObserver<DiagnosticListener>,
    IObserver<KeyValuePair<string, object?>>, IDisposable
{
    internal const string Switch = "GMC_S01_STRICT_META_REV";
    internal const string TargetError = "S01: only the pinned local synthetic SQL fixture is allowed.";
    private const string OpenBefore = "Microsoft.Data.SqlClient.WriteConnectionOpenBefore";
    private const string CommandBefore = "Microsoft.Data.SqlClient.WriteCommandBefore";
    internal const string Error = "S01_STRICT_META_REV: обращение к meta.rev или недоказанно безопасный SQL запрещён в тестовом режиме.";
    private readonly string connection;
    private readonly string nonce;
    private readonly ConcurrentBag<IDisposable> subscriptions = new();
    private readonly IDisposable all;
    private readonly object reportGate = new();
    private readonly Action<BlockReport>? notifyBlocked;
    internal string ReportPath { get; }

    private SqlStrictMetaRevGuard(string connection, string nonce, Action<BlockReport>? notifyBlocked)
    {
        this.connection = connection;
        this.nonce = nonce;
        this.notifyBlocked = notifyBlocked;
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GMC-Smeta-Demo", "CSharp", "owned-s01-reports", nonce);
        Directory.CreateDirectory(root);
        // A launcher-generated case ID correlates blocked SQL even if the
        // child crashes or is stopped before writing its final test evidence.
        // Never accept a path or a caller-supplied filename.
        var caseId = Environment.GetEnvironmentVariable("GMC_S01_DIAGNOSTIC_CASE_ID");
        var prefix = Guid.TryParseExact(caseId, "N", out var id) && id != Guid.Empty
            ? "case-" + id.ToString("N") + "-" : "";
        ReportPath = Path.Combine(root, prefix + DateTime.UtcNow.ToString("yyyyMMddTHHmmssfff") + "-" + Guid.NewGuid().ToString("N") + ".jsonl");
        all = DiagnosticListener.AllListeners.Subscribe(this);
    }

    internal static SqlStrictMetaRevGuard BeginOwned(string connection, string nonce, Action<BlockReport>? notifyBlocked = null)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(connection, nonce);
        return new SqlStrictMetaRevGuard(connection, nonce, notifyBlocked);
    }

    public void OnNext(DiagnosticListener listener)
    {
        if (listener.Name == "SqlClientDiagnosticListener")
            subscriptions.Add(listener.Subscribe(this, name => name is OpenBefore or CommandBefore));
    }

    public void OnNext(KeyValuePair<string, object?> item)
    {
        if (item.Key == OpenBefore)
        {
            if (item.Value?.GetType().GetProperty("Connection")?.GetValue(item.Value) is not SqlConnection opening)
                throw new InvalidOperationException(TargetError);
            RequirePinnedTarget(opening);
            return;
        }
        if (item.Key != CommandBefore) return;
        if (item.Value?.GetType().GetProperty("Command")?.GetValue(item.Value) is not SqlCommand command)
            throw new InvalidOperationException(Error);
        // Never allow an inherited/secondary office connection in this process.
        var target = command.Connection ?? throw new InvalidOperationException(Error);
        RequirePinnedTarget(target);
        // Also refuse a connection switched after opening.
        if (target.State != ConnectionState.Open ||
            !string.Equals(target.Database, new SqlConnectionStringBuilder(connection).InitialCatalog, StringComparison.Ordinal))
            throw new InvalidOperationException(TargetError);
        try { RequireAllowed(command); }
        catch (InvalidOperationException ex) when (ex.Message == Error)
        {
            var report = CaptureReport(ex.Data["S01Reason"] as string ?? "unclassified-sql");
            lock (reportGate) File.AppendAllText(ReportPath, JsonSerializer.Serialize(report) + Environment.NewLine);
            // UI notification is best effort; never turn a blocked SQL command into an allowed one.
            try { notifyBlocked?.Invoke(report); }
            catch (Exception) { }
            throw new InvalidOperationException(Error + " ID=" + report.Id + "; " + report.Site + "; отчёт: " + ReportPath);
        }
    }

    private void RequirePinnedTarget(SqlConnection target)
    {
        try
        {
            SqlWriteClientAdmission.RequireOwnedFixtureTarget(target.ConnectionString, nonce);
            var expected = new SqlConnectionStringBuilder(connection);
            var actual = new SqlConnectionStringBuilder(target.ConnectionString);
            if (!string.Equals(actual.DataSource, expected.DataSource, StringComparison.Ordinal) ||
                !string.Equals(actual.InitialCatalog, expected.InitialCatalog, StringComparison.Ordinal))
                throw new InvalidOperationException(TargetError);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            // Do not leak credentials, endpoints or connection strings in diagnostics.
            throw new InvalidOperationException(TargetError);
        }
    }

    public void OnError(Exception error) => throw new InvalidOperationException(Error);
    public void OnCompleted() { }
    public void Dispose()
    {
        all.Dispose();
        foreach (var subscription in subscriptions) subscription.Dispose();
    }

    private sealed record Token(string Text, char Kind, int Depth);
    internal sealed record BlockReport(DateTime TimeUtc, string Id, string Site, string[] Stack, string Reason);
    internal static BlockReport CaptureReport(string reason = "unproved-meta-access")
    {
        var frames = new StackTrace(true).GetFrames().Where(f =>
            f.GetMethod()?.DeclaringType is { } t && t != typeof(SqlStrictMetaRevGuard) && t != typeof(SqlReadCancellation) &&
            !t.FullName!.StartsWith(typeof(SqlStrictMetaRevGuard).FullName!, StringComparison.Ordinal) &&
            t.Assembly.GetName().Name?.StartsWith("GmcSmeta", StringComparison.Ordinal) == true)
            .Select(f => f.GetMethod()!.DeclaringType!.FullName + "." + f.GetMethod()!.Name +
                " (" + Path.GetFileName(f.GetFileName() ?? "no-pdb") + ":" + f.GetFileLineNumber() + ")")
            .Take(16).ToArray();
        var site = frames.FirstOrDefault() ?? "unknown-project-caller";
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(site + reason)))[..12];
        return new(DateTime.UtcNow, id, site, frames, reason);
    }
    internal static void RequireAllowed(SqlCommand command)
    {
        if (command.CommandType != CommandType.Text) Reject("unreviewed-procedure");
        var tokens = Lex(command.CommandText);
        if (tokens.Any(t => t.Kind == 'i' && t.Text == "meta") &&
            (tokens.Any(t => t.Kind == 's' && t.Text.TrimEnd(' ') == "rev") ||
             command.Parameters.Cast<SqlParameter>().Any(p => p.Value is string text &&
                 text.TrimEnd(' ').Equals("rev", StringComparison.OrdinalIgnoreCase)))) Reject("literal-or-parameter-rev");
        // The two native marker INSERTs have no WHERE. Only the exact command of the
        // typed writer, including SqlDmlCount's appended SELECT, can take this path.
        if (SqlServerWorkspace.IsExactMarkerInsert(command) is bool validInsert)
        {
            if (!validInsert) Reject("unproved-native-marker-insert");
            return;
        }
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Kind != 'i') continue;
            // Dynamic batches/procedures can hide a revision access. Only the
            // three existing protocol plumbing calls have no business reads.
            if (token.Text is "exec" or "execute")
            {
                var p = i + 1;
                if (p + 1 < tokens.Count && tokens[p].Kind == 'p' && tokens[p + 1].Text == "=") p += 2;
                if (p + 1 < tokens.Count && tokens[p].Text == "sys" && tokens[p + 1].Text == ".") p += 2;
                if (p >= tokens.Count || tokens[p].Text is not ("sp_getapplock" or "sp_releaseapplock" or "sp_set_session_context")) Reject("dynamic-or-unreviewed-exec");
            }
            if (token.Text != "meta") continue;
            var depth = token.Depth;
            var end = i + 1;
            while (end < tokens.Count && tokens[end].Depth >= depth && tokens[end].Text != ";" &&
                !(tokens[end].Depth == depth && tokens[end].Text is "select" or "update" or "insert" or "delete" or "merge")) end++;
            var where = i + 1;
            while (where < end && !(tokens[where].Depth == depth && tokens[where].Text == "where")) where++;
            if (where == end) Reject("unbounded-meta-access");
            // Renaming another metadata key into rev is also a revision write.
            for (var k = i + 1; k + 1 < where; k++)
                if (tokens[k].Text == "key" && tokens[k + 1].Text == "=") Reject("metadata-key-rename");
            var alias = "meta";
            if (i + 1 < where && tokens[i + 1].Kind == 'i' && tokens[i + 1].Text != "with")
                alias = tokens[i + 1].Text == "as" && i + 2 < where ? tokens[i + 2].Text : tokens[i + 1].Text;
            var proved = false;
            for (var k = where + 1; k < end; k++)
            {
                if (tokens[k].Depth != depth) continue;
                if (tokens[k].Text is "or" or "union" or "except" or "case") Reject("ambiguous-meta-predicate");
                if (tokens[k].Kind != 'i' || tokens[k].Text != "key" || k + 2 >= end) continue;
                var lhs = k >= 2 && tokens[k - 1].Text == "." ? k - 2 : k;
                if (tokens[lhs - 1].Text == "not") continue;
                if (k >= 2 && tokens[k - 1].Text == "." && tokens[k - 2].Text != alias) continue;
                var op = tokens[k + 1].Text;
                if (op == "=")
                {
                    var rhsEnd = k + 2;
                    while (rhsEnd < end && !(tokens[rhsEnd].Depth == depth && tokens[rhsEnd].Text is "and" or "or")) rhsEnd++;
                    proved |= SafeValue(tokens, k + 2, rhsEnd, command, like: false);
                }
                else if (op == "in" && tokens[k + 2].Text == "(")
                {
                    var start = k + 3;
                    var valuesSafe = true;
                    var closed = false;
                    for (var v = start; v < end; v++)
                    {
                        if (tokens[v].Depth == depth && tokens[v].Text == ")")
                        { valuesSafe &= SafeValue(tokens, start, v, command, false); closed = true; break; }
                        if (tokens[v].Depth == depth + 1 && tokens[v].Text == ",")
                        { valuesSafe &= SafeValue(tokens, start, v, command, false); start = v + 1; }
                    }
                    proved |= valuesSafe && closed;
                }
                else if (op == "like")
                    proved |= SafeValue(tokens, k + 2, k + 3, command, like: true);
            }
            if (!proved) Reject("unproved-meta-key");
        }
    }

    private static bool SafeValue(List<Token> tokens, int start, int end, SqlCommand command, bool like)
    {
        if (start >= end) return false;
        var first = tokens[start];
        string? value = first.Kind == 's' ? first.Text : first.Kind == 'p'
            ? command.Parameters.Cast<SqlParameter>().FirstOrDefault(p =>
                p.ParameterName.Equals(first.Text, StringComparison.OrdinalIgnoreCase))?.Value as string : null;
        if (value is null) return false;
        if (first.Kind == 'p' && tokens.Select((t, i) => (t, i)).Any(pair =>
                pair.t.Kind == 'p' && pair.t.Text == first.Text && pair.i + 1 < tokens.Count && tokens[pair.i + 1].Text == "=")) return false;
        value = value.TrimEnd(' ');
        if (like) value = value.Split('%', '_', '[')[0];
        // A concatenated positive prefix must itself exclude the entire word
        // rev; 'r'+'ev' and SQL patterns 'r%' cannot prove this.
        if (like || end != start + 1)
            return value.Length > 0 && !"rev".StartsWith(value, StringComparison.OrdinalIgnoreCase);
        return !value.Equals("rev", StringComparison.OrdinalIgnoreCase);
    }

    private static void Reject(string reason = "unclassified-sql-shape")
    {
        var error = new InvalidOperationException(Error);
        error.Data["S01Reason"] = reason;
        throw error;
    }

    private static List<Token> Lex(string sql)
    {
        var result = new List<Token>();
        var depth = 0;
        for (var i = 0; i < sql.Length;)
        {
            if (char.IsWhiteSpace(sql[i])) { i++; continue; }
            if (i + 1 < sql.Length && sql[i] == '-' && sql[i + 1] == '-')
            { while (i < sql.Length && sql[i] != '\n') i++; continue; }
            if (i + 1 < sql.Length && sql[i] == '/' && sql[i + 1] == '*')
            {
                i += 2; var nesting = 1;
                while (i < sql.Length && nesting > 0)
                {
                    if (i + 1 < sql.Length && sql[i] == '/' && sql[i + 1] == '*') { nesting++; i += 2; }
                    else if (i + 1 < sql.Length && sql[i] == '*' && sql[i + 1] == '/') { nesting--; i += 2; }
                    else i++;
                }
                if (nesting != 0) Reject();
                continue;
            }
            if ((sql[i] is 'N' or 'n') && i + 1 < sql.Length && sql[i + 1] == '\'') i++;
            var ch = sql[i++];
            if (ch is '\'' or '[' or '"')
            {
                var close = ch == '[' ? ']' : ch;
                var value = new StringBuilder(); var closed = false;
                while (i < sql.Length)
                {
                    var c = sql[i++];
                    if (c == close)
                    {
                        if (i < sql.Length && sql[i] == close) { value.Append(close); i++; }
                        else { closed = true; break; }
                    }
                    else value.Append(c);
                }
                if (!closed) Reject();
                result.Add(new(value.ToString().ToLowerInvariant(), ch == '\'' ? 's' : 'i', depth));
            }
            else if (char.IsLetter(ch) || ch is '_' or '@' or '#')
            {
                var start = i - 1;
                while (i < sql.Length && (char.IsLetterOrDigit(sql[i]) || sql[i] is '_' or '@' or '#' or '$')) i++;
                result.Add(new(sql[start..i].ToLowerInvariant(), ch == '@' ? 'p' : 'i', depth));
            }
            else
            {
                if (ch == ')') depth--;
                if (depth < 0) Reject();
                result.Add(new(ch.ToString(), 'o', depth));
                if (ch == '(') depth++;
            }
        }
        if (depth != 0) Reject();
        return result;
    }
}
