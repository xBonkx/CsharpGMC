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
            if (args.SequenceEqual(new[]{"self-test-cache"})) { CacheProofTests.Run(); return 0; }
            if (args.SequenceEqual(new[]{"self-test-incremental"})) { CoreWalkReuseTests.Run(); return 0; }
            if (args.Length==5 && args[0]=="verify-cache" && args[1]=="--repo" && args[3]=="--index")
            {
                CacheProof.Verify(args[2],args[4]);return 0;
            }
            if(args.Length==9 && args[0]=="transfer-identical" && args[1]=="--repo" && args[3]=="--out" && args[5]=="--from-repo" && args[7]=="--from-index")
            {
                Console.WriteLine(JsonSerializer.Serialize(CacheProof.TransferIdentical(args[6],args[8],args[2],args[4]),Json));return 0;
            }
            if(args.Length==3 && args[0]=="cache-key" && args[1]=="--repo")
            {
                var snapshot=RepoSnapshot.Capture(args[2],false);
                var m=CacheProof.Capture(snapshot,Projects.Plan(snapshot));
                var current=RepoSnapshot.Capture(snapshot.Root,false);
                CacheProof.RequireMatch(m,CacheProof.Capture(current,Projects.Plan(current)),sameHead:true);
                Console.WriteLine(JsonSerializer.Serialize(new{m.GraphKey,m.WorktreeId,m.SourceFingerprint,m.IndexedAtSha,inputs=m.Inputs.Length,features=new[]{"reuse-core","transfer-identical"}},Json));
                return 0;
            }
            if(args.Length is not (5 or 7)||args[0]!="build")
                throw new ArgumentException("Usage: GmcSmeta.DevIndex.dll build --repo <checkoutRoot> --out <indexJson> [--reuse-core <priorIndexJson>]");
            var flags=Enumerable.Range(0,(args.Length-1)/2).ToDictionary(i=>args[2*i+1],i=>args[2*i+2],StringComparer.Ordinal);
            if(!flags.ContainsKey("--repo")||!flags.ContainsKey("--out")||(flags.Count==3&&!flags.ContainsKey("--reuse-core")))
                throw new ArgumentException("Only --repo, --out and optional --reuse-core are supported.");
            var output=Path.GetFullPath(flags["--out"]);
            PathSafety.RequireLocalPath(output,allowMissing:true);
            var repo=RepoSnapshot.Capture(flags["--repo"],true);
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
            var plan=Projects.Plan(repo);
            GraphManifest? manifest=null;
            string? cacheBlocked=null;
            try {manifest=CacheProof.Capture(repo,plan);}
            catch(NotSupportedException e) {cacheBlocked=e.Message; Console.Error.WriteLine("Cache reuse unavailable: "+cacheBlocked);}
            var proofPath=CacheProof.ProofPath(output);
            if(manifest is not null)
            {
                PathSafety.RequireLocalPath(proofPath,allowMissing:true);
                var proofRelative=Path.GetRelativePath(repo.Root,proofPath).Replace(Path.DirectorySeparatorChar,'/');
                if(!Path.IsPathRooted(proofRelative)&&!proofRelative.StartsWith("../",StringComparison.Ordinal)&&
                    RepoSnapshot.Git(repo.Root,"--literal-pathspecs","ls-files","-z","--",proofRelative).Length!=0)
                    throw new IOException("Refusing to overwrite a tracked proof file.");
                if(File.Exists(proofPath))
                {
                    using var priorProof=File.OpenRead(proofPath);
                    CacheProof.ReadProof(priorProof);
                }
            }
            string reuseReason="not_requested";
            var reuseRequested=flags.TryGetValue("--reuse-core",out var prior);
            var reuse=reuseRequested?CoreWalkReuse.TryRead(prior!,repo,manifest,plan,out reuseReason):null;
            var projects = Projects.Load(repo,plan);
            result.Run(projects,reuse);
            if(result.CoreWalkReused)reuseReason="verified_core_walker";
            else if(reuse is not null)reuseReason="current_core_partition_validation_failed";
            var incremental=new{requested=reuseRequested,reused=result.CoreWalkReused,reason=reuseReason,
                reusedReferences=result.CoreWalkReused?result.CoreWalkPartition!.ReferenceCount:0,
                reusedCalls=result.CoreWalkReused?result.CoreWalkPartition!.CallCount:0};
            var data = new{
                schemaVersion=1, repoSha=repo.Sha, sourceFingerprint=repo.Fingerprint, generatedAt=DateTimeOffset.UtcNow.ToString("O"),
                provenance=manifest is null?null:new{schemaVersion=1,indexedAtSha=manifest.IndexedAtSha,graphKey=manifest.GraphKey,worktreeId=manifest.WorktreeId},
                diagnostics=new{
                    completeness="partial",
                    cacheProofBlocked=cacheBlocked,
                    configuration="Release/default with no S01StrictTest or S01OfficeRelease",
                    scope="Tracked Core and App C#; exact in-project named symbols, explicit invocation and construction calls. No WPF-generated members, dynamic dispatch, external targets, implicit operator calls, complete transitive package resolution or local/anonymous function caller attribution.",
                    relationScope="Direct tracked base/interface types, declared method/property/event overrides, and exact implementing members from Roslyn FindImplementationForInterfaceMember on tracked classes/structs. Inherited member implementations can be discovered on a derived class; IDs normalize generic constructions to their declarations. No default-interface bodies, generated members or runtime dispatch. Location is the first tracked source declaration; absence does not prove a lack of implementation.",
                    unresolvedInterfaceMembers=result.UnresolvedInterfaceMembers,
                    projects=result.ProjectDiagnostics,
                    unresolvedNames=result.UnresolvedNames,ambiguousNames=result.AmbiguousNames,unresolvedCalls=result.UnresolvedCalls,ambiguousCalls=result.AmbiguousCalls,unattributedSourceCalls=result.UnattributedCalls
                },
                coreWalkPartition=result.CoreWalkPartition,
                incremental,
                definitions=result.Definitions.Distinct().OrderBy(x=>x.File,StringComparer.Ordinal).ThenBy(x=>x.Line).ThenBy(x=>x.Column).ThenBy(x=>x.Id,StringComparer.Ordinal),
                references=result.References,calls=result.Calls,relations=result.Relations,files=repo.Files
            };
            var directory = Path.GetDirectoryName(output)!;
            PathSafety.RequireLocalPath(output,allowMissing:true);
            Directory.CreateDirectory(directory);
            PathSafety.RequireLocalPath(directory);
            var staging = Path.Combine(directory,".dev-index-" + Guid.NewGuid().ToString("N") + ".tmp");
            var proofStaging=staging+".proof";
            try
            {
                using (var stream = new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    JsonSerializer.Serialize(stream,data,Json);
                    stream.Flush(true);
                }
                if(manifest is not null)CacheProof.WriteStaging(staging,proofStaging,manifest);
                var now=RepoSnapshot.Capture(repo.Root,false);
                if(now.Sha!=repo.Sha||now.Fingerprint!=repo.Fingerprint)throw new IOException("Source changed during indexing: previous index retained.");
                if(manifest is not null)
                {
                    CacheProof.RequireMatch(manifest,CacheProof.Capture(now,Projects.Plan(now)),sameHead:true);
                    PathSafety.RequireLocalPath(proofStaging);
                    PathSafety.RequireLocalPath(proofPath,allowMissing:true);
                }
                PathSafety.RequireLocalPath(staging);
                PathSafety.RequireLocalPath(output,allowMissing:true);
                File.Move(staging,output,true);
                // Interrupted publication or unsupported cache scope is a cache miss: an old/missing
                // sidecar cannot verify the newly published graph bytes.
                if(manifest is not null)File.Move(proofStaging,proofPath,true);
            }
            finally
            {
                if(File.Exists(staging))File.Delete(staging);
                if(File.Exists(proofStaging))File.Delete(proofStaging);
            }
            Console.WriteLine(JsonSerializer.Serialize(new{repoSha=repo.Sha,sourceFingerprint=repo.Fingerprint,definitions=result.Definitions.Count,references=result.References.Count,calls=result.Calls.Count,relations=result.Relations.Count,graphKey=manifest?.GraphKey,cacheProofBlocked=cacheBlocked,incremental,completeness="partial"},Json));
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine("dev-index: " + e.Message); return 1; }
    }
}