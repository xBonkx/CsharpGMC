using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Diagnostics.Runtime;

// A separate test-only process. Never attach to the office application.
// Output only aggregate counters; no object contents, addresses or dump file.
try
{
    if (!OperatingSystem.IsWindows() ||
        Environment.GetEnvironmentVariable("GMC_SMETA_RETENTION_ISOLATED_ACCOUNT") != "1" ||
        args.Length < 4)
        throw new InvalidOperationException("Isolated Windows retention check required.");
    var pid = int.Parse(args[0], CultureInfo.InvariantCulture);
    using var process = Process.GetProcessById(pid);
    if (!string.Equals(process.ProcessName, "GmcSmeta.App.Checks", StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("Only the dedicated App.Checks process is supported.");
    if (!Guid.TryParseExact(args[1], "N", out _) || args[2].Length != 40 || !args[2].All(Uri.IsHexDigit))
        throw new InvalidOperationException("Invalid run identity.");
    var slots = args.Skip(4).Select(s => ulong.Parse(s, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture)).ToHashSet();
    if (slots.Count != args.Length - 4 || slots.Contains(0))
        throw new InvalidOperationException("Duplicate or invalid weak handle slots.");
    using var target = DataTarget.CreateSnapshotAndAttach(pid);
    using var runtime = target.ClrVersions.Single().CreateRuntime();
    var heap = runtime.Heap;
    if (!heap.CanWalkHeap) throw new InvalidOperationException("Managed heap is not walkable.");
    var targets = new HashSet<ulong>();
    foreach (var handle in runtime.EnumerateHandles())
    {
        if (!slots.Remove(handle.Address)) continue;
        var obj = handle.Object;
        if (handle.HandleKind.ToString() != "WeakShort" || !obj.IsValid || obj.IsFree ||
            obj.Type?.Name != "GmcSmeta.App.EstimateView" || !targets.Add(obj.Address))
            throw new InvalidOperationException("Weak target identity is missing or changed.");
    }
    if (slots.Count != 0 || targets.Count != args.Length - 4)
        throw new InvalidOperationException("Incomplete weak handle inventory.");

    var roots = heap.EnumerateRoots().Select(r => r.Object).ToArray();
    if (roots.Length == 0) throw new InvalidOperationException("No GC roots found.");
    var live = Walk(roots, []);
    if (!targets.IsSubsetOf(live.Seen))
        throw new InvalidOperationException("Detached target not rooted at snapshot; retry with a fresh run.");
    var without = Walk(roots, targets);
    if (!without.Seen.IsSubsetOf(live.Seen) || without.Bytes > live.Bytes)
        throw new InvalidOperationException("Inconsistent heap traversal.");
    ulong shallow = 0;
    foreach (var address in targets) shallow = checked(shallow + heap.GetObject(address).Size);
    var retained = live.Bytes - without.Bytes;
    if (retained < shallow || (targets.Count == 0 && retained != 0))
        throw new InvalidOperationException("Invalid attributed size.");
    using var output = new FileStream(args[3], FileMode.CreateNew);
    JsonSerializer.Serialize(output, new
    {
        run_id = args[1], sha = args[2], processId = pid, method = "managed-group-root-cut-v1",
        targetCount = targets.Count, rootedObjects = live.Seen.Count, remainingObjects = without.Seen.Count,
        rootedBytes = live.Bytes, remainingBytes = without.Bytes, shallowTargetBytes = shallow,
        retainedGroupBytes = retained
    });
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine("Heap attribution failed: " + error.GetType().Name);
    return 2;
}

static (HashSet<ulong> Seen, ulong Bytes) Walk(IEnumerable<ClrObject> roots, HashSet<ulong> excluded)
{
    var seen = new HashSet<ulong>();
    var pending = new Stack<ClrObject>(roots);
    ulong bytes = 0;
    while (pending.TryPop(out var obj))
    {
        if (obj.IsNull || excluded.Contains(obj.Address) || !seen.Add(obj.Address)) continue;
        if (!obj.IsValid || obj.IsFree || obj.Size == 0)
            throw new InvalidOperationException("Invalid managed graph reference.");
        bytes = checked(bytes + obj.Size);
        foreach (var child in obj.EnumerateReferences(carefully: false, considerDependantHandles: true))
            if (!seen.Contains(child.Address) && !excluded.Contains(child.Address))
                pending.Push(child);
    }
    return (seen, bytes);
}
