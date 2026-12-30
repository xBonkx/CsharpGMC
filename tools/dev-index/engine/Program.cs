using System.Text.Json;

namespace GmcSmeta.DevIndex;

internal static class Program
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy=JsonNamingPolicy.CamelCase, DefaultIgnoreCondition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
    private static int Main(string[] args)
    {
        try
        {
            if (args.SequenceEqual(new[]{"self-test-relations"})) { RelationsTests.Run(); return 0; }
            if (args.Length != 5 || args[0] != "build" || !args.Contains("--repo") || !args.Contains("--out"))
                throw new ArgumentException("Usage: GmcSmeta.DevIndex.dll build --repo <checkoutRoot> --out <indexJson>");
            var output = Path.GetFullPath(args[Array.IndexOf(args,"--out")+1]);
            PathSafety.RequireLocalPath(output,allowMissing:true);
            var repo = RepoSnapshot.Capture(args[Array.IndexOf(args,"--repo")+1],true);
            var rel = Path.GetRelativePath(repo.Root,output).Replace('\\','/');
            if (!output.EndsWith(".json",StringComparison.OrdinalIgnoreCase) || new[]{"src/","docs/","tests/",".git/"}.Any(p => rel.StartsWith(p,StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("Use an index JSON path outside product, test, documentation and Git internals.");
            if (!Path.IsPathRooted(rel) && !rel.StartsWith("../",StringComparison.Ordinal) &&
                RepoSnapshot.Git(repo.Root,"--literal-pathspecs","ls-files","-z","--",rel).Length != 0)
                throw new IOException("Refusing to overwrite a tracked file.");
            if (File.Exists(output))
            {
                using var existing = File.OpenRead(output);
                var prefix = new byte[128];
                var bytes = existing.Read(prefix);
                var reader = new Utf8JsonReader(prefix.AsSpan(0,bytes),false,default);
                if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject || !reader.Read() || !reader.ValueTextEquals("schemaVersion") || !reader.Read() || reader.TokenType != JsonTokenType.Number || reader.GetInt32() != 1 || !reader.Read() || !reader.ValueTextEquals("repoSha"))
                    throw new IOException("Not an existing dev-index v1 file; choose a different output.");
            }
            Console.Error.WriteLine($"Indexing {repo.Sources.Count} tracked C# files: {repo.Sha}");
            var result = new SemanticIndex();
            var projects = Projects.Load(repo);
            result.Run(projects);
            var data = new{
                schemaVersion=1, repoSha=repo.Sha, sourceFingerprint=repo.Fingerprint, generatedAt=DateTimeOffset.UtcNow.ToString("O"),
                diagnostics=new{
                    completeness="partial",
                    configuration="Release/default with no S01StrictTest or S01OfficeRelease",
                    scope="Tracked Core and App C#; exact in-project named symbols, explicit invocation and construction calls. No WPF-generated members, dynamic dispatch, external targets, implicit operator calls, complete transitive package resolution or local/anonymous function caller attribution.",
                    relationScope="Direct tracked base/interface types, declared method/property/event overrides, and exact implementing members from Roslyn FindImplementationForInterfaceMember on tracked classes/structs. Inherited member implementations can be discovered on a derived class; IDs normalize generic constructions to their declarations. No default-interface bodies, generated members or runtime dispatch. Location is the first tracked source declaration; absence does not prove a lack of implementation.",
                    unresolvedInterfaceMembers=result.UnresolvedInterfaceMembers,
                    projects=result.ProjectDiagnostics,
                    unresolvedNames=result.UnresolvedNames,ambiguousNames=result.AmbiguousNames,unresolvedCalls=result.UnresolvedCalls,ambiguousCalls=result.AmbiguousCalls,unattributedSourceCalls=result.UnattributedCalls
                },
                definitions=result.Definitions.Distinct().OrderBy(x=>x.File,StringComparer.Ordinal).ThenBy(x=>x.Line).ThenBy(x=>x.Column).ThenBy(x=>x.Id,StringComparer.Ordinal),
                references=result.References,calls=result.Calls,relations=result.Relations,files=repo.Files
            };
            var directory = Path.GetDirectoryName(output)!;
            PathSafety.RequireLocalPath(output,allowMissing:true);
            Directory.CreateDirectory(directory);
            PathSafety.RequireLocalPath(directory);
            var staging = Path.Combine(directory,".dev-index-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    JsonSerializer.Serialize(stream,data,Json);
                    stream.Flush(true);
                }
                var now = RepoSnapshot.Capture(repo.Root,false);
                if (now.Sha != repo.Sha || now.Fingerprint != repo.Fingerprint) throw new IOException("Source changed during indexing: previous index retained. Retry on a stable checkout.");
                PathSafety.RequireLocalPath(staging);
                PathSafety.RequireLocalPath(output,allowMissing:true);
                File.Move(staging,output,true);
            }
            finally { if (File.Exists(staging)) File.Delete(staging); }
            Console.WriteLine(JsonSerializer.Serialize(new{repoSha=repo.Sha,sourceFingerprint=repo.Fingerprint,definitions=result.Definitions.Count,references=result.References.Count,calls=result.Calls.Count,relations=result.Relations.Count,completeness="partial"},Json));
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine("dev-index: " + e.Message); return 1; }
    }
}