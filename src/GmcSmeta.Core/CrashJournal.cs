using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace GmcSmeta.Core;

public enum CrashOrigin
{
    Dispatcher, AppDomain, UnobservedTask,
    Ks2ReadLegacy, Ks2ReadOwner, Ks2ReadActList, Ks2ReadTotals, Ks2ReadSheet,
    Ks2ReadSignature, Ks2ReadCharges, Ks2ReadQuantities, Ks2ReadFullRest,
    Ks2ReadProperties, Ks2ReadAdjustment, Ks2ReadExtras, Ks2ReadCreation,
    Ks2ReadReceipt, Ks2PrepareInput, Ks2PrepareRows, Ks2Publish
}
public sealed record CrashJournalReceipt(Guid CorrelationId, bool Saved, string? FilePath);

/// <summary>Local crash evidence, never exception messages, SQL, Data or document values.</summary>
public sealed class CrashJournal
{
    public const int RetainedReports = 20;
    private readonly object _gate = new();
    private readonly ConditionalWeakTable<Exception, CrashJournalReceipt> _written = new();
    private readonly string _version;
    public string DirectoryPath { get; }
    public static string DefaultDirectory => Path.Combine(Isolation.IsolatedProfile.ApplicationData,
        "GMC-Smeta-Next", "logs", "crashes");

    public CrashJournal(string version, string? directory = null)
    {
        _version = version;
        DirectoryPath = directory ?? DefaultDirectory;
    }

    // Fatal and unexpected handled-read boundaries: never mask the original exception.
    public CrashJournalReceipt Record(CrashOrigin origin, Exception error, bool terminating)
    {
        var id = Guid.NewGuid();
        try
        {
            lock (_gate)
            {
                if (_written.TryGetValue(error, out var previous)) return previous;
                var now = DateTimeOffset.UtcNow;
                var path = Path.Combine(DirectoryPath,
                    $"crash-{now:yyyyMMddTHHmmssfffffffZ}-{Environment.ProcessId}-{id:N}.json");
                var entry = new CrashEntry(now, id, _version, Environment.MachineName,
                    Environment.ProcessId, origin.ToString(), terminating, Evidence(error));
                Isolation.IsolatedProfile.EnsureProfileDirectory(DirectoryPath);
                using (var stream = new FileStream(Isolation.IsolatedProfile.ProfilePath(path), FileMode.CreateNew,
                    FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough))
                {
                    using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true);
                    writer.Write(JsonSerializer.Serialize(entry, new JsonSerializerOptions { WriteIndented = true }));
                    writer.Flush();
                    stream.Flush(flushToDisk: true);
                }
                var receipt = new CrashJournalReceipt(id, true, path);
                _written.Add(error, receipt);
                Trim();
                return receipt;
            }
        }
        catch (Exception)
        {
            // Permission, full disk, malformed environment or low memory must
            // never turn logging into a second fatal exception or a SQL retry.
            return new CrashJournalReceipt(id, false, null);
        }
    }

    private static IReadOnlyList<ExceptionEvidence> Evidence(Exception error)
    {
        var result = new List<ExceptionEvidence>();
        var pending = new Queue<Exception>();
        var seen = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        pending.Enqueue(error);
        while (pending.TryDequeue(out var current) && result.Count < 8)
        {
            if (!seen.Add(current)) continue;
            var frames = (new StackTrace(current, fNeedFileInfo: false).GetFrames() ?? [])
                .Take(48).Select(frame =>
                {
                    var method = frame.GetMethod();
                    return new FrameEvidence((method?.DeclaringType?.FullName ?? "") + "." + method?.Name,
                        frame.GetILOffset());
                }).ToArray();
            result.Add(new ExceptionEvidence(current.GetType().FullName ?? "Exception",
                $"0x{current.HResult:X8}", frames));
            if (current is AggregateException aggregate)
                foreach (var inner in aggregate.InnerExceptions.Take(8)) pending.Enqueue(inner);
            else if (current.InnerException is { } inner) pending.Enqueue(inner);
        }
        return result;
    }

    private void Trim()
    {
        try
        {
            foreach (var path in Directory.EnumerateFiles(DirectoryPath, "crash-*.json")
                .OrderByDescending(Path.GetFileName, StringComparer.Ordinal).Skip(RetainedReports))
            {
                try { File.Delete(Isolation.IsolatedProfile.ProfilePath(path)); }
                catch (Exception) { /* Another process may still be reading its report. */ }
            }
        }
        catch (Exception) { /* Retention cannot invalidate a successfully flushed report. */ }
    }

    private sealed record CrashEntry(DateTimeOffset TimestampUtc, Guid CorrelationId,
        string Version, string Machine, int ProcessId, string Origin, bool Terminating,
        IReadOnlyList<ExceptionEvidence> Exceptions);
    private sealed record ExceptionEvidence(string Type, string HResult, IReadOnlyList<FrameEvidence> Frames);
    private sealed record FrameEvidence(string Method, int IlOffset);
}
