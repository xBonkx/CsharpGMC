// TraceSlices: CPU-sample slices of an EventPipe .nettrace for one process, thread and time window.
// Read-only analysis for the F61 lab. Whole-process topN mixes idle waits and every thread; this tool
// shows what actually ran on one thread inside one phase window.
//
//   list     <trace>                                   processes and CPU sample counts
//   timeline <trace> <pid> <bucketMs> <spanMs>         samples per thread per bucket after process start
//   slice    <trace> <pid> <threadId> <fromMs> <toMs> [top]
//                                                    exclusive/inclusive samples in the window (ms after process start)
//   callers  <trace> <pid> <threadId> <fromMs> <toMs> <methodNameSubstring> [chainLength]
//                                                    who calls the matched frame: caller chains below it, with counts
using System.Globalization;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.EventPipe;

var tracePath = args.Length > 0 ? args[0] : throw new ArgumentException("trace path required");
var command = args.Length > 1 ? args[1] : throw new ArgumentException("command required");
// OpenOrConvert only handles ETL files. An EventPipe .nettrace is converted first; the converted
// copy goes to Results\GLM\_trace so nothing next to the original trace is overwritten.
var extension = Path.GetExtension(tracePath);
if (!extension.Equals(".etlx", StringComparison.OrdinalIgnoreCase))
{
    var labRoot = new DirectoryInfo(AppContext.BaseDirectory);
    while (labRoot is not null && !File.Exists(Path.Combine(labRoot.FullName, "GLM_TASK.md"))) labRoot = labRoot.Parent;
    if (labRoot is null) throw new ArgumentException("lab root not found");
    var converted = Path.Combine(labRoot.FullName, "Results", "GLM", "_trace",
        Path.GetFileNameWithoutExtension(tracePath) + ".glm.etlx");
    Directory.CreateDirectory(Path.GetDirectoryName(converted)!);
    var convertedPath = extension.Equals(".nettrace", StringComparison.OrdinalIgnoreCase)
        ? TraceLog.CreateFromEventPipeDataFile(tracePath, converted, null)
        : TraceLog.CreateFromEventTraceLogFile(tracePath, converted, null, null);
    Console.WriteLine($"converted trace: {convertedPath}");
    tracePath = convertedPath;
}
using var log = TraceLog.OpenOrConvert(tracePath);
Console.WriteLine($"trace: {Path.GetFileName(tracePath)}");
Console.WriteLine($"session start: {log.SessionStartTime:o} ({log.SessionStartTime.Kind}), events: {log.EventCount}, " +
    $"sample interval: {log.SampleProfileInterval.TotalMilliseconds:F3} ms");

TraceProcess ProcessOf(int pid) =>
    log.Processes.FirstOrDefault(p => p.ProcessID == pid) ?? throw new ArgumentException("no such pid " + pid);

// EventPipe thread sample. ClrThreadSampleType: Error = managed stack, External = native/external, Thread = no stack.
static bool IsSample(TraceEvent ev) => ev is ClrThreadSampleTraceData;

// Compact frame name: method without return type/parameter signature, with the module.
static string Short(TraceCodeAddress address)
{
    var name = address.FullMethodName;
    if (string.IsNullOrEmpty(name)) return $"0x{address.Address:x}";
    var cut = name.IndexOf("(", StringComparison.Ordinal);
    if (cut > 0) name = name[..cut];
    var space = name.IndexOf(' ');
    if (space > 0 && space < name.IndexOf("..", StringComparison.Ordinal) is var _ && space >= 0 && name.IndexOf("..", StringComparison.Ordinal) > space) name = name[(space + 1)..];
    return $"{name} [{address.ModuleName}]";
}

switch (command)
{
    case "list":
        foreach (var process in log.Processes)
        {
            var samples = 0;
            foreach (var thread in process.Threads)
                foreach (var ev in thread.EventsInThread)
                    if (IsSample(ev)) samples++;
            if (samples == 0) continue;
            Console.WriteLine($"pid={process.ProcessID,-7} threads={process.Threads.Count(),3} samples={samples,7} " +
                $"start=+{process.StartTimeRelativeMsec,9:F1} ms  {process.Name}");
        }
        break;

    case "timeline":
    {
        var process = ProcessOf(int.Parse(args[2]));
        var bucketMs = double.Parse(args[3], CultureInfo.InvariantCulture);
        var spanMs = double.Parse(args[4], CultureInfo.InvariantCulture);
        var buckets = (int)(spanMs / bucketMs);
        var perThread = new Dictionary<int, int[]>();
        foreach (var thread in process.Threads)
        {
            var counts = new int[buckets];
            foreach (var ev in thread.EventsInThread)
            {
                if (!IsSample(ev)) continue;
                var at = ev.TimeStampRelativeMSec - process.StartTimeRelativeMsec;
                if (at >= 0 && at < spanMs) counts[(int)(at / bucketMs)]++;
            }
            if (counts.Sum() > 0) perThread[thread.ThreadID] = counts;
        }
        var keys = perThread.Keys.OrderBy(k => k).ToArray();
        Console.WriteLine($"process {process.ProcessID} starts +{process.StartTimeRelativeMsec:F1} ms after session start; " +
            $"{perThread.Count} threads with samples; bucket {bucketMs} ms; columns are thread ids");
        Console.WriteLine("  t(ms) " + string.Join(" ", keys.Select(k => k.ToString().PadLeft(6))));
        for (var i = 0; i < buckets; i++)
        {
            var row = keys.Select(k => perThread[k][i]).ToArray();
            if (row.Sum() == 0) continue;
            Console.WriteLine($"  {i * bucketMs,5:0} " + string.Join(" ", row.Select(v => v == 0 ? "     ." : v.ToString().PadLeft(6))));
        }
        break;
    }

    case "slice":
    {
        var process = ProcessOf(int.Parse(args[2]));
        var threadId = int.Parse(args[3]);
        var fromMs = double.Parse(args[4], CultureInfo.InvariantCulture);
        var toMs = double.Parse(args[5], CultureInfo.InvariantCulture);
        var top = args.Length > 6 ? int.Parse(args[6]) : 20;
        var from = process.StartTimeRelativeMsec + fromMs;
        var to = process.StartTimeRelativeMsec + toMs;
        var exclusive = new Dictionary<TraceCodeAddress, int>();
        var inclusive = new Dictionary<TraceCodeAddress, int>();
        var inProcess = 0; var inThread = 0; var withStack = 0;
        var kinds = new Dictionary<ClrThreadSampleType, int>();
        foreach (var ev in process.EventsInProcess)
        {
            if (!IsSample(ev)) continue;
            if (ev.TimeStampRelativeMSec < from) continue;
            if (ev.TimeStampRelativeMSec > to) break;
            inProcess++;
            if (ev.ThreadID != threadId) continue;
            inThread++;
            kinds[((ClrThreadSampleTraceData)ev).Type] = kinds.GetValueOrDefault(((ClrThreadSampleTraceData)ev).Type) + 1;
            var frame = ev.CallStack();
            if (frame == null) continue;
            withStack++;
            var seen = new HashSet<TraceCodeAddress>();
            for (var f = frame; f != null; f = f.Caller)
                if (seen.Add(f.CodeAddress))
                    inclusive[f.CodeAddress] = inclusive.GetValueOrDefault(f.CodeAddress) + 1;
            exclusive[frame.CodeAddress] = exclusive.GetValueOrDefault(frame.CodeAddress) + 1;
        }
        static string Name(TraceCodeAddress address) =>
            string.IsNullOrEmpty(address.FullMethodName) ? $"0x{address.Address:x}" : $"{address.FullMethodName} [{address.ModuleName}]";
        Console.WriteLine($"pid {process.ProcessID} thread {threadId} window +{fromMs:F0}..{toMs:F0} ms after process start ({toMs - fromMs:F0} ms): " +
            $"samples on this thread {inThread} (with stack {withStack}), whole process {inProcess}; " +
            $"kinds: {string.Join(", ", kinds.Select(k => $"{k.Key}={k.Value}"))}");
        void Dump(string title, Dictionary<TraceCodeAddress, int> table)
        {
            Console.WriteLine($"--- {title}");
            foreach (var pair in table.OrderByDescending(p => p.Value).Take(top))
                Console.WriteLine($"{pair.Value,6} {100.0 * pair.Value / Math.Max(1, withStack),6:F1}%  {Name(pair.Key)}");
        }
        Dump("exclusive (top of stack)", exclusive);
        Dump("inclusive (anywhere on stack, once per stack)", inclusive);
        break;
    }

    case "callers":
    {
        var process = ProcessOf(int.Parse(args[2]));
        var threadId = int.Parse(args[3]);
        var from = process.StartTimeRelativeMsec + double.Parse(args[4], CultureInfo.InvariantCulture);
        var to = process.StartTimeRelativeMsec + double.Parse(args[5], CultureInfo.InvariantCulture);
        var needle = args[6];
        var chainLength = args.Length > 7 ? int.Parse(args[7]) : 6;
        var chains = new Dictionary<string, int>();
        var matched = 0; var total = 0;
        foreach (var ev in process.EventsInProcess)
        {
            if (!IsSample(ev)) continue;
            if (ev.TimeStampRelativeMSec < from) continue;
            if (ev.TimeStampRelativeMSec > to) break;
            if (ev.ThreadID != threadId) continue;
            total++;
            var frame = ev.CallStack();
            TraceCodeAddress? hit = null;
            for (var f = frame; f != null; f = f.Caller)
                if ((f.CodeAddress.FullMethodName ?? "").Contains(needle, StringComparison.OrdinalIgnoreCase)) { hit = f.CodeAddress; break; }
            if (hit is null) continue;
            matched++;
            var parts = new List<string>();
            // The hit frame itself and its callers (frames below it in the stack listing).
            for (var f = frame; f != null && parts.Count <= chainLength; f = f.Caller)
                parts.Add(Short(f.CodeAddress));
            chains[string.Join(" <- ", parts)] = chains.GetValueOrDefault(string.Join(" <- ", parts)) + 1;
        }
        Console.WriteLine($"pid {process.ProcessID} thread {threadId} window +{args[4]}..{args[5]} ms: {matched} of {total} samples contain '{needle}'");
        foreach (var pair in chains.OrderByDescending(p => p.Value).Take(12))
            Console.WriteLine($"{pair.Value,6} {100.0 * pair.Value / Math.Max(1, matched),6:F1}%  {pair.Key}");
        break;
    }

    case "seq":
    {
        // Consecutive samples of one thread in a window: time, kind and the top three frames.
        var process = ProcessOf(int.Parse(args[2]));
        var threadId = int.Parse(args[3]);
        var from = process.StartTimeRelativeMsec + double.Parse(args[4], CultureInfo.InvariantCulture);
        var to = process.StartTimeRelativeMsec + double.Parse(args[5], CultureInfo.InvariantCulture);
        var depth = args.Length > 6 ? int.Parse(args[6]) : 3;
        foreach (var ev in process.EventsInProcess)
        {
            if (!IsSample(ev)) continue;
            if (ev.TimeStampRelativeMSec < from) continue;
            if (ev.TimeStampRelativeMSec > to) break;
            if (ev.ThreadID != threadId) continue;
            var parts = new List<string>();
            for (var f = ev.CallStack(); f != null && parts.Count < depth; f = f.Caller) parts.Add(Short(f.CodeAddress));
            Console.WriteLine($"{ev.TimeStampRelativeMSec - process.StartTimeRelativeMsec,8:F1}  {((ClrThreadSampleTraceData)ev).Type,-8} " +
                string.Join(" <- ", parts));
        }
        break;
    }

    default:
        throw new ArgumentException("unknown command " + command);
}
