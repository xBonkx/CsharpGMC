using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NuGet.Frameworks;

namespace GmcSmeta.DevIndex;

internal sealed record GraphInput(string Kind,string Path,string Sha256);
internal sealed record GraphManifest(int SchemaVersion,string IndexedAtSha,string GraphKey,string WorktreeId,string SourceFingerprint,GraphInput[] Inputs);
internal sealed record GraphProof(int SchemaVersion,string GraphSha256,GraphManifest Manifest);

/// <summary>Cache identity of the partial semantic model, not an MSBuild/acceptance cache.</summary>
internal static class CacheProof
{
    internal static readonly JsonSerializerOptions Json=new(){PropertyNamingPolicy=JsonNamingPolicy.CamelCase};

    internal static GraphManifest Capture(RepoSnapshot repo,ProjectPlan[] plans)
    {
        ValidateScope(repo);
        var worktree=HashWords(repo.Root,RepoSnapshot.Git(repo.Root,"rev-parse","--absolute-git-dir").Trim(),
            RepoSnapshot.Git(repo.Root,"rev-parse","--path-format=absolute","--git-common-dir").Trim());
        var inputs=new List<GraphInput>();
        var paths=new HashSet<(string Kind,string Path)>();
        void Add(string kind,string path,string sha)
        {
            if(paths.Add((kind,path))) inputs.Add(new(kind,path,sha));
        }
        void FileInput(string kind,string path)
        {
            path=Path.GetFullPath(path);
            PathSafety.RequireLocalPath(path);
            Add(kind,path,HashFile(path));
        }

        foreach(var f in repo.Files) Add("source",f.Path,f.Sha256);
        // File bytes, not timestamps/assembly versions, pin the actual running algorithm.
        foreach(var assembly in new[]{Assembly.GetExecutingAssembly(),typeof(Compilation).Assembly,typeof(CSharpCompilation).Assembly,typeof(NuGetFramework).Assembly})
            FileInput("engineBinary",assembly.Location);
        var entry=Assembly.GetExecutingAssembly().Location;
        FileInput("engineBinary",Path.ChangeExtension(entry,".deps.json"));
        FileInput("engineBinary",Path.ChangeExtension(entry,".runtimeconfig.json"));
        // Include actual runtime's binaries. No restore, execution or inspection of product assemblies.
        foreach(var file in Directory.GetFiles(RuntimeEnvironment.GetRuntimeDirectory(),"*.dll").Order(StringComparer.Ordinal))
            FileInput("runtime",file);
        Add("model","configuration",HashWords("partial-semantic-model-v1","CSharp14","Release","nullable-enable","WPF-generated-members-not-included",
            RuntimeInformation.FrameworkDescription,RuntimeInformation.ProcessArchitecture.ToString(),RuntimeInformation.OSArchitecture.ToString()));
        foreach(var plan in plans)
        {
            Add("plan",plan.Assembly,HashWords(JsonSerializer.Serialize(plan,Json)));
            foreach(var file in plan.References.Concat(plan.SelectionInputs).Distinct(StringComparer.OrdinalIgnoreCase))
                FileInput("reference",file);
        }
        // A modified engine checkout should not qualify as a cache hit merely because the old binary still exists.
        var engineSources=RepoSnapshot.Git(repo.Root,"ls-files","-z","--cached","--others","--exclude-standard","--","tools/dev-index/engine")
            .Split('\0',StringSplitOptions.RemoveEmptyEntries).Where(p=>p.EndsWith(".cs",StringComparison.OrdinalIgnoreCase)||p.EndsWith(".csproj",StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        foreach(var p in engineSources) FileInput("engineSource",Path.Combine(repo.Root,p));
        var ordered=inputs.OrderBy(x=>x.Kind,StringComparer.Ordinal).ThenBy(x=>x.Path,StringComparer.Ordinal).ToArray();
        return new(1,repo.Sha,Key(worktree,repo.Fingerprint,ordered),worktree,repo.Fingerprint,ordered);
    }

    private static void ValidateScope(RepoSnapshot repo)
    {
        // This explicitly modeled project graph does not interpret arbitrary MSBuild imports or
        // parent overrides. Fail closed rather than pretending those inputs were understood.
        foreach(var project in repo.Projects)
        {
            var xml=project.Value;
            if((string?)xml.Root?.Attribute("Sdk")!="Microsoft.NET.Sdk" || xml.Descendants("Import").Any() || xml.Descendants("Choose").Any())
                throw new NotSupportedException("Cache proof requires the explicitly modeled SDK project shape.");
            for(var directory=new DirectoryInfo(Path.GetDirectoryName(Path.Combine(repo.Root,project.Key))!);directory!=null;directory=directory.Parent)
            {
                foreach(var name in new[]{"Directory.Build.props","Directory.Build.targets","Directory.Packages.props","global.json","packages.lock.json","NuGet.Config"})
                {
                    var path=Path.Combine(directory.FullName,name);
                    if(!File.Exists(path))continue;
                    if(Path.GetFullPath(path).Equals(Path.GetFullPath(Path.Combine(repo.Root,RepoSnapshot.Targets)),OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal))continue;
                    throw new NotSupportedException("Cache proof cannot model extra project settings: "+name);
                }
            }
        }
    }

    internal static string HashFile(string path)
    {
        using var stream=File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    internal static string HashWords(params string[] values)
    {
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> length=stackalloc byte[4];
        foreach(var value in values)
        {
            var bytes=Encoding.UTF8.GetBytes(value);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(length,bytes.Length);
            hash.AppendData(length);hash.AppendData(bytes);
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    internal static string Key(string worktree,string sourceFingerprint,IEnumerable<GraphInput> inputs) =>
        HashWords(new[]{"dev-index-graph-key-v1",worktree,sourceFingerprint}.Concat(inputs.OrderBy(x=>x.Kind,StringComparer.Ordinal).ThenBy(x=>x.Path,StringComparer.Ordinal)
            .SelectMany(x=>new[]{x.Kind,x.Path,x.Sha256})).ToArray());

    internal static void RequireMatch(GraphManifest old,GraphManifest current,bool sameHead)
    {
        if(old.SchemaVersion!=1 || old.WorktreeId!=current.WorktreeId || old.SourceFingerprint!=current.SourceFingerprint || old.GraphKey!=current.GraphKey ||
            (sameHead && old.IndexedAtSha!=current.IndexedAtSha) ||
            old.GraphKey!=Key(old.WorktreeId,old.SourceFingerprint,old.Inputs) ||
            !old.Inputs.SequenceEqual(current.Inputs))
            throw new IOException("Cache proof mismatch: worktree, indexed source inventory, project plan or toolchain changed. Build a new graph.");
    }

    internal static string ProofPath(string graph)=>graph+".proof.json";

    internal static GraphProof ReadProof(Stream stream)
    {
        if(stream.Length>8*1024*1024)throw new IOException("Invalid cache proof size.");
        var proof=JsonSerializer.Deserialize<GraphProof>(stream,Json);
        if(proof is not {SchemaVersion:1,Manifest.SchemaVersion:1} || proof.Manifest.Inputs is null ||
            proof.GraphSha256 is not {Length:64})
            throw new IOException("Missing or unsupported cache proof; rebuild with the current engine.");
        return proof;
    }

    internal static void WriteStaging(string graphStage,string proofStage,GraphManifest manifest)
    {
        using var output=new FileStream(proofStage,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        JsonSerializer.Serialize(output,new GraphProof(1,HashFile(graphStage),manifest),Json);
        output.Flush(true);
    }

    internal static void RequireGraphHeader(Stream graph,GraphManifest manifest)
    {
        graph.Position=0;
        var prefix=new byte[4096];
        var bytes=graph.Read(prefix);
        var reader=new Utf8JsonReader(prefix.AsSpan(0,bytes),false,default);
        string? sha=null,fingerprint=null; bool proofMatches=false,schema=false;
        if(!reader.Read()||reader.TokenType!=JsonTokenType.StartObject)throw new IOException("Missing graph header.");
        while(reader.Read()&&reader.TokenType==JsonTokenType.PropertyName)
        {
            var name=reader.GetString();
            if(!reader.Read())break;
            switch(name)
            {
                case "schemaVersion": schema=reader.TokenType==JsonTokenType.Number&&reader.TryGetInt32(out int v)&&v==1;break;
                case "repoSha": sha=reader.GetString();break;
                case "sourceFingerprint": fingerprint=reader.GetString();break;
                case "generatedAt": break;
                case "provenance":
                    using(var header=JsonDocument.ParseValue(ref reader))
                    {
                        var root=header.RootElement;
                        proofMatches=root.GetProperty("schemaVersion").GetInt32()==1&&root.GetProperty("indexedAtSha").GetString()==manifest.IndexedAtSha&&
                            root.GetProperty("graphKey").GetString()==manifest.GraphKey&&root.GetProperty("worktreeId").GetString()==manifest.WorktreeId;
                    }
                    break;
                default: goto done;
            }
        }
        done:
        if(!schema||sha!=manifest.IndexedAtSha||fingerprint!=manifest.SourceFingerprint||!proofMatches)
            throw new IOException("Graph provenance does not match the proof.");
        graph.Position=0;
    }

    // A transfer is not the old worktree's cache proof under a different
    // path. Recompute the complete new manifest; only the physical root of
    // tracked engine sources may differ. All other semantic/toolchain input
    // keys and bytes must be exactly identical.
    internal static bool IdenticalTransferInputs(GraphManifest old,GraphManifest current,string oldRoot,string newRoot)
    {
        if(old.SchemaVersion!=1||current.SchemaVersion!=1||old.Inputs is null||current.Inputs is null||
            old.WorktreeId==current.WorktreeId||old.IndexedAtSha==current.IndexedAtSha||old.SourceFingerprint!=current.SourceFingerprint||
            old.GraphKey!=Key(old.WorktreeId,old.SourceFingerprint,old.Inputs)||current.GraphKey!=Key(current.WorktreeId,current.SourceFingerprint,current.Inputs))return false;
        static Dictionary<(string Kind,string Path),string>? Normalize(GraphInput[] inputs,string root)
        {
            var result=new Dictionary<(string,string),string>();
            foreach(var input in inputs)
            {
                if(input is null||string.IsNullOrEmpty(input.Path)||input.Sha256 is not {Length:64}||
                   input.Sha256.Any(c=>c is not (>= '0' and <= '9' or >= 'a' and <= 'f'))||
                   input.Kind is not ("source" or "engineBinary" or "runtime" or "model" or "plan" or "reference" or "engineSource"))return null;
                var path=input.Path;
                if(input.Kind=="engineSource")
                {
                    if(!Path.IsPathRooted(path))return null;
                    path=Path.GetRelativePath(root,Path.GetFullPath(path)).Replace('\\','/');
                    if(Path.IsPathRooted(path)||!path.StartsWith("tools/dev-index/engine/",StringComparison.Ordinal)||
                        path.Split('/').Any(p=>p is "." or ".." or "")||
                        !(path.EndsWith(".cs",StringComparison.OrdinalIgnoreCase)||path.EndsWith(".csproj",StringComparison.OrdinalIgnoreCase)))return null;
                }
                if(!result.TryAdd((input.Kind,path),input.Sha256))return null;
            }
            return result;
        }
        var a=Normalize(old.Inputs,oldRoot);var b=Normalize(current.Inputs,newRoot);
        return a is not null&&b is not null&&a.Count==b.Count&&a.All(x=>b.TryGetValue(x.Key,out var value)&&value==x.Value);
    }

    private static void ReadHeaderProperty(ref Utf8JsonReader reader,string name)
    {
        if(!reader.Read()||reader.TokenType!=JsonTokenType.PropertyName||reader.GetString()!=name||!reader.Read())
            throw new IOException("Unexpected original graph header layout.");
    }

    internal static long WriteTransferredGraph(Stream original,Stream output,GraphManifest old,GraphManifest current,string originalSha256)
    {
        original.Position=0;var prefix=new byte[4096];var size=0;
        while(size<prefix.Length){var count=original.Read(prefix,size,prefix.Length-size);if(count==0)break;size+=count;}
        var reader=new Utf8JsonReader(prefix.AsSpan(0,size),false,default);
        if(!reader.Read()||reader.TokenType!=JsonTokenType.StartObject)throw new IOException("Missing original graph header.");
        ReadHeaderProperty(ref reader,"schemaVersion");if(reader.TokenType!=JsonTokenType.Number||reader.GetInt32()!=1)throw new IOException("Original graph schema mismatch.");
        ReadHeaderProperty(ref reader,"repoSha");if(reader.TokenType!=JsonTokenType.String||reader.GetString()!=old.IndexedAtSha)throw new IOException("Original graph SHA mismatch.");
        ReadHeaderProperty(ref reader,"sourceFingerprint");if(reader.TokenType!=JsonTokenType.String||reader.GetString()!=old.SourceFingerprint)throw new IOException("Original source fingerprint mismatch.");
        ReadHeaderProperty(ref reader,"generatedAt");if(reader.TokenType!=JsonTokenType.String)throw new IOException("Original graph time mismatch.");
        var generated=reader.GetString();ReadHeaderProperty(ref reader,"provenance");
        using(var proof=JsonDocument.ParseValue(ref reader))
        {
            var value=proof.RootElement;
            if(value.ValueKind!=JsonValueKind.Object||value.EnumerateObject().Count()!=4||value.GetProperty("schemaVersion").GetInt32()!=1||
                value.GetProperty("indexedAtSha").GetString()!=old.IndexedAtSha||value.GetProperty("graphKey").GetString()!=old.GraphKey||
                value.GetProperty("worktreeId").GetString()!=old.WorktreeId)throw new IOException("Original graph provenance mismatch.");
        }
        // Every semantic payload byte from diagnostics onward is preserved.
        // A previously transferred graph has a small explicit transfer header;
        // skip/replace it only if its exact recognized shape is present.
        var cut=checked((int)reader.BytesConsumed);
        if(prefix.AsSpan(cut,size-cut).StartsWith(",\"graphTransfer\":"u8))
        {
            ReadHeaderProperty(ref reader,"graphTransfer");
            using var prior=JsonDocument.ParseValue(ref reader);var v=prior.RootElement;
            if(v.ValueKind!=JsonValueKind.Object||v.EnumerateObject().Count()!=4||v.GetProperty("kind").GetString()!="identical_inputs"||
                v.GetProperty("fromRepoSha").GetString() is not {Length:40}||v.GetProperty("fromGraphSha256").GetString() is not {Length:64}||
                v.GetProperty("transferredAtUtc").ValueKind!=JsonValueKind.String)throw new IOException("Original transfer provenance mismatch.");
            cut=checked((int)reader.BytesConsumed);
        }
        if(!prefix.AsSpan(cut,size-cut).StartsWith(",\"diagnostics\":"u8))throw new IOException("Original graph semantic boundary unavailable.");
        var header=JsonSerializer.SerializeToUtf8Bytes(new{schemaVersion=1,repoSha=current.IndexedAtSha,sourceFingerprint=current.SourceFingerprint,
            generatedAt=generated,provenance=new{schemaVersion=1,indexedAtSha=current.IndexedAtSha,graphKey=current.GraphKey,worktreeId=current.WorktreeId},
            graphTransfer=new{kind="identical_inputs",fromRepoSha=old.IndexedAtSha,fromGraphSha256=originalSha256,transferredAtUtc=DateTimeOffset.UtcNow.ToString("O")}},Json);
        output.Write(header,0,header.Length-1);
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);hash.AppendData(prefix.AsSpan(0,cut));
        original.Position=cut;var buffer=new byte[1024*1024];long transferred=0;int n;
        while((n=original.Read(buffer,0,buffer.Length))>0){hash.AppendData(buffer.AsSpan(0,n));output.Write(buffer,0,n);transferred+=n;}
        // Hash the *actual* copied bytes, not a separate earlier read: an
        // altered source graph can never produce a valid new proof.
        if(Convert.ToHexStringLower(hash.GetHashAndReset())!=originalSha256||transferred<=0)throw new IOException("Original graph changed during transfer.");
        return transferred;
    }

    private static void RequireTransferCheckout(RepoSnapshot repo)
    {
        if(RepoSnapshot.Git(repo.Root,"--no-replace-objects","rev-parse","--verify","HEAD").Trim()!=repo.Sha||
            RepoSnapshot.Git(repo.Root,"--no-replace-objects","rev-parse","--abbrev-ref","HEAD").Trim()!="HEAD"||
            RepoSnapshot.Git(repo.Root,"--no-replace-objects","status","--porcelain=v1","-z","--untracked-files=all").Length!=0||
            RepoSnapshot.Git(repo.Root,"--no-replace-objects","for-each-ref","--format=%(refname)","refs/replace/").Length!=0)
            throw new IOException("Transfer requires an exact clean detached checkout without replacement refs.");
        var graft=RepoSnapshot.Git(repo.Root,"rev-parse","--git-path","info/grafts").Trim();
        var common=RepoSnapshot.Git(repo.Root,"rev-parse","--path-format=absolute","--git-common-dir").Trim();
        if(File.Exists(Path.GetFullPath(graft,repo.Root))||File.Exists(Path.Combine(common,"info","grafts")))throw new IOException("Transfer rejects grafts.");
    }

    internal static object TransferIdentical(string oldRoot,string oldIndex,string newRoot,string output)
    {
        Environment.SetEnvironmentVariable("GIT_NO_REPLACE_OBJECTS","1");
        var oldRepo=RepoSnapshot.Capture(oldRoot,false);var newRepo=RepoSnapshot.Capture(newRoot,false);
        RequireTransferCheckout(oldRepo);RequireTransferCheckout(newRepo);
        if(RepoSnapshot.Git(newRepo.Root,"--no-replace-objects","merge-base",oldRepo.Sha,newRepo.Sha).Trim()!=oldRepo.Sha)
            throw new IOException("Transfer requires a verified forward ancestry.");
        var oldManifest=Capture(oldRepo,Projects.Plan(oldRepo));var newManifest=Capture(newRepo,Projects.Plan(newRepo));
        oldIndex=Path.GetFullPath(oldIndex);output=Path.GetFullPath(output);PathSafety.RequireLocalPath(oldIndex);PathSafety.RequireLocalPath(ProofPath(oldIndex));
        PathSafety.RequireLocalPath(output,allowMissing:true);PathSafety.RequireLocalPath(ProofPath(output),allowMissing:true);
        static bool Outside(string root,string p){var rel=Path.GetRelativePath(root,p).Replace('\\','/');return Path.IsPathRooted(rel)||rel.StartsWith("../",StringComparison.Ordinal);}
        if(oldIndex==output||!Outside(oldRepo.Root,oldIndex)||!Outside(newRepo.Root,oldIndex)||!Outside(oldRepo.Root,output)||!Outside(newRepo.Root,output)||
            Path.GetFileName(output)!="index.json"||File.Exists(output)||File.Exists(ProofPath(output)))throw new IOException("Transfer requires unoccupied exact external target and distinct prior graph.");
        using var graph=new FileStream(oldIndex,FileMode.Open,FileAccess.Read,FileShare.Read);
        using var sidecar=new FileStream(ProofPath(oldIndex),FileMode.Open,FileAccess.Read,FileShare.Read);
        var prior=ReadProof(sidecar);RequireMatch(prior.Manifest,oldManifest,sameHead:true);RequireGraphHeader(graph,oldManifest);
        if(!IdenticalTransferInputs(oldManifest,newManifest,oldRepo.Root,newRepo.Root))
        {
            graph.Position=0;
            if(Convert.ToHexStringLower(SHA256.HashData(graph))!=prior.GraphSha256)throw new IOException("Original graph content does not match proof.");
            return new{eligible=false,reason="different_verified_inputs"};
        }
        var directory=Path.GetDirectoryName(output)!;Directory.CreateDirectory(directory);PathSafety.RequireLocalPath(directory);
        var stage=Path.Combine(directory,".dev-index-transfer-"+Guid.NewGuid().ToString("N")+".tmp");var stageProof=stage+".proof";
        try
        {
            long copied;
            using(var target=new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {copied=WriteTransferredGraph(graph,target,oldManifest,newManifest,prior.GraphSha256);target.Flush(true);}
            WriteStaging(stage,stageProof,newManifest);
            var oldEnd=RepoSnapshot.Capture(oldRepo.Root,false);var newEnd=RepoSnapshot.Capture(newRepo.Root,false);
            RequireTransferCheckout(oldEnd);RequireTransferCheckout(newEnd);
            RequireMatch(oldManifest,Capture(oldEnd,Projects.Plan(oldEnd)),sameHead:true);
            RequireMatch(newManifest,Capture(newEnd,Projects.Plan(newEnd)),sameHead:true);
            PathSafety.RequireLocalPath(stage);PathSafety.RequireLocalPath(stageProof);PathSafety.RequireLocalPath(output,allowMissing:true);
            PathSafety.RequireLocalPath(ProofPath(output),allowMissing:true);
            File.Move(stage,output,false);File.Move(stageProof,ProofPath(output),false);
            return new{eligible=true,reason="verified_identical_inputs",repoSha=newManifest.IndexedAtSha,graphKey=newManifest.GraphKey,fromRepoSha=oldManifest.IndexedAtSha,transferredBytes=copied};
        }
        finally {if(File.Exists(stage))File.Delete(stage);if(File.Exists(stageProof))File.Delete(stageProof);}
    }

    internal static void Verify(string root,string graphPath)
    {
        graphPath=Path.GetFullPath(graphPath);
        PathSafety.RequireLocalPath(graphPath);
        PathSafety.RequireLocalPath(ProofPath(graphPath));
        // Windows file sharing prevents replacement/write while the digest and proof are verified.
        using var graph=new FileStream(graphPath,FileMode.Open,FileAccess.Read,FileShare.Read);
        using var sidecar=new FileStream(ProofPath(graphPath),FileMode.Open,FileAccess.Read,FileShare.Read);
        var proof=ReadProof(sidecar);
        RequireGraphHeader(graph,proof.Manifest);
        var actual=Convert.ToHexStringLower(SHA256.HashData(graph));
        if(actual!=proof.GraphSha256)throw new IOException("Graph content does not match its original proof.");
        var start=RepoSnapshot.Capture(root,false);
        var manifest=Capture(start,Projects.Plan(start));
        RequireMatch(proof.Manifest,manifest,sameHead:false);
        var end=RepoSnapshot.Capture(root,false);
        RequireMatch(manifest,Capture(end,Projects.Plan(end)),sameHead:true);
        // Non-Windows writers may replace a path while old descriptors remain open; callers
        // must still match this digest when they open/use the verified graph.
        Console.WriteLine(JsonSerializer.Serialize(new{verified=true,graphKey=manifest.GraphKey,worktreeId=manifest.WorktreeId,
            indexedAtSha=proof.Manifest.IndexedAtSha,verifiedRepoSha=end.Sha,sourceFingerprint=end.Fingerprint,graphSha256=actual,verifiedAt=DateTimeOffset.UtcNow.ToString("O")},Json));
    }
}