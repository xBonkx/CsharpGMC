using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

internal static class WorkspaceRetentionHeapProbe
{
    // Opt-in diagnostic only, after the last timed sample. Weak handles do
    // not root their targets; the allocator has returned before the snapshot.
    internal static JsonElement? Capture(string directory, string runId, string sha,
        int expectedTargets, Func<List<GCHandle>> allocate)
    {
        var executable = Environment.GetEnvironmentVariable("GMC_SMETA_RETENTION_HEAP_TOOL");
        if (string.IsNullOrWhiteSpace(executable)) return null;
        if (!OperatingSystem.IsWindows() || !Path.IsPathFullyQualified(executable) ||
            !File.Exists(executable) || Environment.GetEnvironmentVariable("GMC_SMETA_RETENTION_ISOLATED_ACCOUNT") != "1")
            throw new InvalidOperationException("Heap attribution requires the absolute test tool executable and isolated Windows account.");
        if (sha.Length != 40 || !sha.All(Uri.IsHexDigit))
            throw new InvalidOperationException("Heap attribution requires an exact source SHA.");
        var handles = allocate();
        try
        {
            if (handles.Count != expectedTargets)
                throw new InvalidOperationException("Evicted target set changed before heap snapshot.");
            var output = Path.GetFullPath(Path.Combine(directory, "workspace-heap-" + runId + ".json"));
            if (File.Exists(output)) throw new IOException("Heap evidence already exists.");
            var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
            start.Environment.Remove("GMC_SMETA_SQL_CONNECTION");
            foreach (var argument in new[] { Environment.ProcessId.ToString(CultureInfo.InvariantCulture), runId, sha, output })
                start.ArgumentList.Add(argument);
            foreach (var handle in handles)
                start.ArgumentList.Add(unchecked((ulong)GCHandle.ToIntPtr(handle).ToInt64()).ToString("x", CultureInfo.InvariantCulture));
            using var child = Process.Start(start) ?? throw new InvalidOperationException("Heap tool failed to start.");
            if (!child.WaitForExit(180_000))
            {
                child.Kill(entireProcessTree: true);
                child.WaitForExit();
                throw new TimeoutException("Heap attribution timed out.");
            }
            if (child.ExitCode != 0) throw new InvalidOperationException("Heap attribution rejected the snapshot.");
            using var result = JsonDocument.Parse(File.ReadAllText(output));
            var evidence = result.RootElement;
            if (evidence.GetProperty("run_id").GetString() != runId ||
                evidence.GetProperty("sha").GetString() != sha ||
                evidence.GetProperty("targetCount").GetInt32() != expectedTargets ||
                evidence.GetProperty("processId").GetInt32() != Environment.ProcessId ||
                evidence.GetProperty("method").GetString() != "managed-group-root-cut-v1")
                throw new InvalidDataException("Heap evidence identity mismatch.");
            return evidence.Clone();
        }
        finally
        {
            foreach (var handle in handles) handle.Free();
        }
    }
}
