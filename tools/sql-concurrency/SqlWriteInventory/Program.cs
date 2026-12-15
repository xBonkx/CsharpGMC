using System.Text.Json;
using Microsoft.CodeAnalysis;
using SqlWriteInventory;

if (args is ["--self-test"])
{
    InventoryChecks.Run();
    return 0;
}
if (args.Length != 2 && !(args.Length >= 4 && args[2] == "--core-references"))
{
    Console.Error.WriteLine("Usage: SqlWriteInventory <checkout-root> <output.json> [--core-references <reference.dll> ...] | --self-test");
    return 2;
}
var root = Path.GetFullPath(args[0]);
if (!File.Exists(Path.Combine(root, "AGENTS.md")) || !Directory.Exists(Path.Combine(root, "src")))
    throw new ArgumentException("Expected the CsharpGMC checkout root.");
var files = new[] { "src", "tools", ".github" }.SelectMany(dir => Walk(Path.Combine(root, dir)))
    .Concat(Directory.EnumerateFiles(root).Where(f => IsScriptExtension(Path.GetExtension(f).ToLowerInvariant())))
    .Order(StringComparer.Ordinal).ToArray();
var methods = new List<MethodInventory>();
var callOwners = new List<CallOwner>();
var diagnostics = new List<FileDiagnostic>();
var scripts = new List<object>();
var csharpFiles = 0;
var coreSources = new List<(string File, string Text)>();
foreach (var file in files)
{
    var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
    // Exclude the analyzer's own SQL-pattern fixtures and executable, not application writers.
    if (relative.StartsWith("tools/sql-concurrency/SqlWriteInventory/", StringComparison.Ordinal)) continue;
    var extension = Path.GetExtension(file).ToLowerInvariant();
    if (extension == ".cs")
    {
        csharpFiles++;
        var source = File.ReadAllText(file);
        var result = Inventory.Analyze(relative, source);
        if (args.Length > 2 && relative.StartsWith("src/GmcSmeta.Core/", StringComparison.Ordinal))
            coreSources.Add((relative, source));
        methods.AddRange(result.Methods);
        callOwners.AddRange(result.CallOwners);
        diagnostics.AddRange(result.Diagnostics);
    }
    else if (IsScriptExtension(extension))
    {
        // Script matches are a review list, not asserted SQL execution. Do not output script contents.
        var lines = File.ReadAllLines(file);
        var sites = lines.Select((line, i) => (line, number: i + 1))
            .Where(x => Inventory.IsScriptCandidate(x.line))
            .Select(x => x.number).ToArray();
        if (extension == ".sql" || sites.Length > 0)
            scripts.Add(new { File = relative, Lines = sites, Status = "manual-review-required" });
    }
}
var transitive = Inventory.FindTransitiveCandidates(methods, callOwners);
var output = Path.GetFullPath(args[1]);
if (args.Length > 2)
{
    var peopleBulkArguments = new List<Inventory.PeopleBulkTableArgument>();
    var bound = Inventory.FindCoreHelperCandidates(coreSources,
        args.Skip(3).Select(reference => MetadataReference.CreateFromFile(Path.GetFullPath(reference))),
        peopleBulkArguments);
    var previousOwners = transitive.Select(x => (x.File, x.Owner, x.Line)).ToHashSet();
    var supplemental = new
    {
        Scope = "Opt-in source-only Core binding with supplied reference metadata and default preprocessing. Unresolved, dynamic or omitted calls are not covered; no actual write evidence.",
        BoundHelperCalls = bound,
        PeopleBulkScope = "Only constant reviewed table arguments of the exact source-owned PeopleAccess.Bulk overload. Empty can indicate missing bindings. No destination dataflow or execution proof.",
        BoundPeopleBulkTableArguments = peopleBulkArguments.OrderBy(x => x.CallLine).ToArray(),
        UpstreamSyntacticReview = Inventory.FindTransitiveCandidates(methods, callOwners, bound)
            .Where(x => !previousOwners.Contains((x.File, x.Owner, x.Line))).ToArray()
    };
    var supplementalPath = output + ".core-review.json";
    Directory.CreateDirectory(Path.GetDirectoryName(supplementalPath)!);
    File.WriteAllText(supplementalPath,
        JsonSerializer.Serialize(supplemental, new JsonSerializerOptions { WriteIndented = true }) + "\n");
    Console.WriteLine($"Own Core DML-helper call candidates={bound.Length}; additional syntactic review candidates={supplemental.UpstreamSyntacticReview.Length}");
}
var report = new
{
    FormatVersion = 1,
    Scope = "C# and script candidates under src, tools and .github; scripts also at repository root; excludes bin/obj/publish/artifacts and analyzer itself; no tests",
    Limitations = new[]
    {
        "Syntax-only candidates; generic APIs and SQL-like literals may be false positives.",
        "TransitiveCallCandidates is a review-only syntactic path to direct SQL/CLI evidence; not symbol binding, runtime reachability or an exhaustive call graph.",
        "No semantic overload/receiver resolution, local-function graph, method-group/delegate, SQL parsing, dynamic/reflection or external client discovery.",
        "DirectTables is a lower bound, not a read/write dependency set; aliases/dynamic identifiers require review.",
        "Category is a path hint, not proof of reachability or a disabled entry point.",
        "Script matching is line-based; multiline commands, indirect launches and scripts outside the stated scope require manual review.",
        "Parse errors and inactive preprocessor branches require manual review; no SQL is executed."
    },
    CSharpFiles = csharpFiles,
    Methods = methods.OrderBy(m => m.File, StringComparer.Ordinal).ThenBy(m => m.Line).ToArray(),
    TransitiveCallCandidates = transitive,
    Diagnostics = diagnostics,
    ScriptCandidates = scripts
};
Directory.CreateDirectory(Path.GetDirectoryName(output)!);
File.WriteAllText(output, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }) + "\n");
var csv = new List<string> { "File,Owner,Line,Access,Category,DirectTables,Evidence" };
csv.AddRange(report.Methods.Select(m => string.Join(",", new[]
{
    m.File, m.Owner, m.Line.ToString(System.Globalization.CultureInfo.InvariantCulture), m.Access,
    m.Category, string.Join(";", m.DirectTables),
    string.Join(";", m.Evidence.Select(e => $"{e.Line}:{e.Kind}:{e.Name}"))
}.Select(value => "\"" + value.Replace("\"", "\"\"") + "\""))));
File.WriteAllText(Path.ChangeExtension(output, ".csv"), string.Join("\n", csv) + "\n");
Console.WriteLine($"C# files={csharpFiles}; candidate owners={methods.Count}; files with candidates={methods.Select(m => m.File).Distinct().Count()}; diagnostics={diagnostics.Count}; script candidates={scripts.Count}; transitive review candidates={transitive.Length}");
return diagnostics.Any(d => d.Kind != "DisabledPreprocessorText") ? 1 : 0;

static bool IsScriptExtension(string extension) => extension is
    ".sql" or ".ps1" or ".psm1" or ".psd1" or ".py" or ".sh" or ".bat" or ".cmd" or ".yml" or ".yaml";

static IEnumerable<string> Walk(string directory)
{
    if (!Directory.Exists(directory)) yield break;
    foreach (var file in Directory.EnumerateFiles(directory)) yield return file;
    foreach (var child in Directory.EnumerateDirectories(directory))
    {
        if (Path.GetFileName(child) is "bin" or "obj" or "publish" or "artifacts" or ".packages" or
            "node_modules" or "__pycache__" or ".vs") continue;
        if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0) continue;
        foreach (var file in Walk(child)) yield return file;
    }
}
