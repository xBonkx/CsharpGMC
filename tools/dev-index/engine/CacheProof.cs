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