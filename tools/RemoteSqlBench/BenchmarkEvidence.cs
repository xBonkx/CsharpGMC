using System.Diagnostics;
using System.Globalization;

namespace GmcSmeta.RemoteSqlBench;

internal sealed record BenchmarkOptions(int Runs, int? ContractId, string OutputDirectory,
    string SourceSha, string Topology, bool Diagnostics, string Dataset, string MachineProfile)
{
    internal static BenchmarkOptions Parse(string[] args)
    {
        int runs = 30;
        int? contract = null;
        var output = Path.Combine("tools", "RemoteSqlBench", "out");
        var sha = "UNSPECIFIED";
        var topology = "UNSPECIFIED";
        var diagnostics = false;
        var dataset = "UNSPECIFIED";
        var machineProfile = "UNSPECIFIED";
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i += 2)
        {
            if (i + 1 >= args.Length || !seen.Add(args[i]))
                throw new ArgumentException("Missing or repeated option.");
            var value = args[i + 1];
            switch (args[i])
            {
                case "--runs" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) &&
                    n is >= 30 and <= 300: runs = n; break;
                case "--contract-id" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) &&
                    id > 0: contract = id; break;
                case "--out" when !string.IsNullOrWhiteSpace(value): output = value; break;
                case "--sha" when value.Length is >= 7 and <= 64 && value.All(Uri.IsHexDigit): sha = value; break;
                case "--topology" when value is "LAN" or "WIFI" or "LOCAL" or "VPN" or "SLOW" or "OTHER": topology = value; break;
                case "--dataset" when ValidLabel(value): dataset = value; break;
                case "--machine-profile" when ValidLabel(value): machineProfile = value; break;
                case "--diagnostics" when value is "yes" or "no": diagnostics = value == "yes"; break;
                default: throw new ArgumentException("Invalid benchmark option.");
            }
        }
        return new BenchmarkOptions(runs, contract, output, sha, topology, diagnostics, dataset, machineProfile);
    }

    internal static bool ValidLabel(string? value) => value is { Length: >= 1 and <= 80 } &&
        value != "UNSPECIFIED" && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
}

internal sealed record BenchmarkSample(int Iteration, string Status, int? Rows,
    double ElapsedMs, long AllocatedBytes, string ErrorType)
{
    // Additive evidence v2 fields; old fixtures/reports may omit the raw clock values.
    public long? StartedTimestamp { get; init; }
    public long? FinishedTimestamp { get; init; }

    internal static BenchmarkSample FromMonotonic(int iteration, string status, int? rows,
        long started, long finished, long frequency, long allocatedBytes, string errorType)
    {
        if (frequency <= 0 || finished < started)
            throw new ArgumentOutOfRangeException(nameof(finished), "Invalid monotonic clock interval.");
        var ticks = checked(finished - started);
        return new BenchmarkSample(iteration, status, rows, ticks * 1000d / frequency,
            allocatedBytes, errorType)
        {
            StartedTimestamp = started,
            FinishedTimestamp = finished
        };
    }
}

internal sealed record BenchmarkSummary(int Count, int? Rows, bool RowsStable, double Min,
    double P50, double P95, double? P99, double Max, long MedianAllocatedBytes);

internal sealed record BenchmarkCase(string Name, int? SecondContractId, string Status, string Reason,
    IReadOnlyList<BenchmarkSample> Samples, BenchmarkSummary? Summary,
    BenchmarkResources? ResourcesBefore = null, BenchmarkResources? ResourcesAfter = null);

// Outside the timed iterations; these are snapshots, not peaks or retention measurements.
internal sealed record BenchmarkResources(double CpuMs, long PrivateBytes, long WorkingSetBytes, long ManagedBytes)
{
    internal static BenchmarkResources? Capture()
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            process.Refresh();
            return new(process.TotalProcessorTime.TotalMilliseconds, process.PrivateMemorySize64,
                process.WorkingSet64, GC.GetTotalMemory(false));
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}

internal static class BenchmarkStatistics
{
    internal static BenchmarkSummary Summarize(IEnumerable<BenchmarkSample> samples)
    {
        var completed = samples.Where(s => s.Iteration > 0 && s.Status == "OK").ToArray();
        if (completed.Length == 0) throw new ArgumentException("No completed measurements.");
        if (completed.Any(s => !double.IsFinite(s.ElapsedMs) || s.ElapsedMs < 0 || s.AllocatedBytes < 0 || s.Rows is not >= 0))
            throw new ArgumentException("Invalid completed measurement.");
        var times = completed.Select(s => s.ElapsedMs).Order().ToArray();
        var bytes = completed.Select(s => s.AllocatedBytes).Order().ToArray();
        var rows = completed[0].Rows;
        var stable = completed.All(s => s.Rows == rows);
        double Nearest(double fraction) => times[(int)Math.Ceiling(times.Length * fraction) - 1];
        var median = (times[(times.Length - 1) / 2] + times[times.Length / 2]) / 2d;
        return new BenchmarkSummary(times.Length, stable ? rows : null, stable,
            times[0], median, Nearest(.95), times.Length >= 100 ? Nearest(.99) : null,
            times[^1], bytes[(bytes.Length - 1) / 2] +
                (bytes[bytes.Length / 2] - bytes[(bytes.Length - 1) / 2]) / 2);
    }
}
