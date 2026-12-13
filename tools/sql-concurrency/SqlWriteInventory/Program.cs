using System.Text.Json;
using System.Text.RegularExpressions;
using SqlWriteInventory;

if (args is ["--self-test"])
{
    InventoryChecks.Run();
    return 0;
}
if (args.Length != 2)
{
    Console.Error.WriteLine("Usage: SqlWriteInventory <checkout-root> <output.json> | --self-test");
    return 2;
}
var root = Path.GetFullPath(args[0]);
if (!File.Exists(Path.Combine(root, "AGENTS.md")) || !Directory.Exists(Path.Combine(root, "src")))
    throw new ArgumentException("Expected the CsharpGMC checkout root.");
var files = new[] { "src", "tools" }.SelectMany(dir => Walk(Path.Combine(root, dir)))
    .Concat(Directory.EnumerateFiles(root).Where(f => Path.GetExtension(f) is ".sql" or ".ps1" or ".sh" or ".py"))
    .Order(StringComparer.Ordinal).ToArray();
var methods = new List<MethodInventory>();
var diagnostics = new List<FileDiagnostic>();
var scripts = new List<object>();
var csharpFiles = 0;
foreach (var file in files)
{
    var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
    // Exclude the analyzer's own SQL-pattern fixtures and executable, not application writers.
    if (relative.StartsWith("tools/sql-concurrency/SqlWriteInventory/", StringComparison.Ordinal)) continue;
    var extension = Path.GetExtension(file);
    if (extension == ".cs")
    {
        csharpFiles++;
        var result = Inventory.Analyze(relative, File.ReadAllText(file));
        methods.AddRange(result.Methods);
        diagnostics.AddRange(result.Diagnostics);
    }
    else if (extension is ".sql" or ".ps1" or ".py" or ".sh")
    {
        // Script matches are a review list, not asserted SQL execution. Do not output script contents.
        var lines = File.ReadAllLines(file);
        var sites = lines.Select((line, i) => (line, number: i + 1))
            .Where(x => Regex.IsMatch(x.line,
                @"\b(?:sqlcmd|Invoke-Sqlcmd|ExecuteNonQuery|SqlBulkCopy|WriteToServer|pyodbc|pymssql|INSERT\s+INTO|UPDATE\s+dbo\.|DELETE\s+FROM|CREATE\s+TABLE|ALTER\s+TABLE)\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            .Select(x => x.number).ToArray();
        if (extension == ".sql" || sites.Length > 0)
            scripts.Add(new { File = relative, Lines = sites, Status = "manual-review-required" });
    }
}
var output = Path.GetFullPath(args[1]);
var report = new
{
    FormatVersion = 1,
    Scope = "C# under src and tools; script candidates also at repository root; excludes bin/obj/publish/artifacts and analyzer itself; no tests",
    Limitations = new[]
    {
        "Syntax-only candidates; generic APIs and SQL-like literals may be false positives.",
        "No helper call graph, SQL parsing, dynamic/reflection resolution or external client discovery.",
        "DirectTables is a lower bound, not a read/write dependency set; aliases/dynamic identifiers require review.",
        "Category is a path hint, not proof of reachability or a disabled entry point.",
        "Parse errors and inactive preprocessor branches require manual review; no SQL is executed."
    },
    CSharpFiles = csharpFiles,
    Methods = methods.OrderBy(m => m.File, StringComparer.Ordinal).ThenBy(m => m.Line).ToArray(),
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
Console.WriteLine($"C# files={csharpFiles}; candidate owners={methods.Count}; files with candidates={methods.Select(m => m.File).Distinct().Count()}; diagnostics={diagnostics.Count}; script candidates={scripts.Count}");
return diagnostics.Any(d => d.Kind != "DisabledPreprocessorText") ? 1 : 0;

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
