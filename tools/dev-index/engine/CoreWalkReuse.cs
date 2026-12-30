using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis;

namespace GmcSmeta.DevIndex;

internal sealed record CompilerError(string Code,int Count);
internal sealed record ProjectDiagnostic(string Assembly,string Tfm,int SourceFiles,int CompilerErrorCount,CompilerError[] CompilerErrors,string[] DeclaredPackages,string[] MissingPackages);
internal sealed record WalkStatistics(int UnresolvedNames,int UnresolvedCalls,int AmbiguousNames,int AmbiguousCalls,int UnattributedCalls)
{
    internal WalkStatistics Minus(WalkStatistics old)=>new(UnresolvedNames-old.UnresolvedNames,UnresolvedCalls-old.UnresolvedCalls,
        AmbiguousNames-old.AmbiguousNames,AmbiguousCalls-old.AmbiguousCalls,UnattributedCalls-old.UnattributedCalls);
    internal bool Valid=>UnresolvedNames>=0&&UnresolvedCalls>=0&&AmbiguousNames>=0&&AmbiguousCalls>=0&&UnattributedCalls>=0;
}
internal sealed record CoreWalkMetadata(int SchemaVersion,string Assembly,string SourceDigest,string DefinitionDigest,int DefinitionCount,
    int ReferenceCount,int CallCount,string ReferenceDigest,string CallDigest,string DiagnosticDigest,WalkStatistics Statistics);
internal sealed record CoreWalkPartition(CoreWalkMetadata Metadata,List<Ref> References,List<Call> Calls,ProjectDiagnostic Diagnostic);

/// <summary>App-only source-content edits can reuse immutable Core Walker rows, never Core/App relation edges.</summary>
internal static class CoreWalkReuse
{
    private const long MaxPriorGraph=512L*1024*1024;

    private sealed class DigestStream : Stream
    {
        private readonly IncrementalHash hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        public override bool CanRead=>false;
        public override bool CanSeek=>false;
        public override bool CanWrite=>true;
        public override long Length=>throw new NotSupportedException();
        public override long Position {get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
        public override void Flush(){}
        public override void Write(byte[] buffer,int offset,int count)=>hash.AppendData(buffer,offset,count);
        public override void Write(ReadOnlySpan<byte> buffer)=>hash.AppendData(buffer);
        public override int Read(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
        public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
        public override void SetLength(long value)=>throw new NotSupportedException();
        internal string Finish()=>Convert.ToHexStringLower(hash.GetHashAndReset());
        protected override void Dispose(bool disposing){if(disposing)hash.Dispose();base.Dispose(disposing);}
    }

    private static string RowsDigest<T>(IEnumerable<T> rows)
    {
        using var stream=new DigestStream();
        JsonSerializer.Serialize(stream,rows,CacheProof.Json);
        return stream.Finish();
    }

    private static IEnumerable<Def> OrderDefinitions(IEnumerable<Def> defs)=>defs.Distinct().OrderBy(x=>x.File,StringComparer.Ordinal)
        .ThenBy(x=>x.Line).ThenBy(x=>x.Column).ThenBy(x=>x.Id,StringComparer.Ordinal);
    private static string SourceDigest(GraphProject project)=>CacheProof.HashWords(project.SourceTrees.SelectMany(t=>
        new[]{t.FilePath,Convert.ToHexStringLower(t.GetText().GetChecksum().AsSpan())}).ToArray());

    internal static CoreWalkMetadata Describe(GraphProject core,IEnumerable<Def> defs,List<Ref> refs,List<Call> calls,ProjectDiagnostic diag,WalkStatistics stats)
    {
        var ordered=OrderDefinitions(defs).ToArray();
        return new(1,core.Compilation.AssemblyName!,SourceDigest(core),RowsDigest(ordered),ordered.Length,refs.Count,calls.Count,
            RowsDigest(refs),RowsDigest(calls),RowsDigest(new[]{diag}),stats);
    }

    internal static bool MatchesCurrent(CoreWalkPartition part,GraphProject core,GraphProject app,IEnumerable<Def> definitions)
    {
        var metadata=part.Metadata;
        var asm=core.Compilation.AssemblyName!;
        var appAsm=app.Compilation.AssemblyName!;
        if(metadata.SchemaVersion!=1||metadata.Assembly!=asm||asm==appAsm||metadata.SourceDigest!=SourceDigest(core)||metadata.Statistics is null||!metadata.Statistics.Valid)
            return false;
        // Core must not resolve symbols from a separately loaded assembly masquerading as Core/App.
        if(core.Compilation.References.Any(r=>core.Compilation.GetAssemblyOrModuleSymbol(r) is IAssemblySymbol sym&&
            (sym.Identity.Name==asm||sym.Identity.Name==appAsm)))return false;
        var paths=core.SourceTrees.Select(t=>t.FilePath).ToHashSet(StringComparer.Ordinal);
        var defs=OrderDefinitions(definitions.Where(d=>d.Assembly==asm)).ToArray();
        if(defs.Length!=metadata.DefinitionCount||defs.Any(d=>!paths.Contains(d.File))||RowsDigest(defs)!=metadata.DefinitionDigest)return false;
        var ids=defs.Select(d=>d.Id).ToHashSet(StringComparer.Ordinal);
        bool Location(string f,int l,int c)=>paths.Contains(f)&&l>0&&c>0;
        if(part.References.Count!=metadata.ReferenceCount||part.Calls.Count!=metadata.CallCount||
            part.References.Any(r=>!Location(r.File,r.Line,r.Column)||!ids.Contains(r.SymbolId)||(r.CallerId!=null&&!ids.Contains(r.CallerId)))||
            part.Calls.Any(c=>!Location(c.File,c.Line,c.Column)||!ids.Contains(c.CallerId)||!ids.Contains(c.CalleeId)))return false;
        var diag=part.Diagnostic;
        return diag.Assembly==asm&&diag.Tfm==core.Target&&diag.SourceFiles==paths.Count&&
            diag.DeclaredPackages is not null&&diag.MissingPackages is not null&&diag.CompilerErrors is not null&&
            diag.DeclaredPackages.SequenceEqual(core.DeclaredPackages)&&diag.MissingPackages.SequenceEqual(core.MissingPackages)&&
            diag.CompilerErrors.All(e=>e!=null&&e.Count>0&&!string.IsNullOrEmpty(e.Code))&&
            diag.CompilerErrorCount==diag.CompilerErrors.Sum(e=>(long)e.Count)&&
            RowsDigest(new[]{diag})==metadata.DiagnosticDigest&&RowsDigest(part.References)==metadata.ReferenceDigest&&RowsDigest(part.Calls)==metadata.CallDigest;
    }

    private static string SourceFingerprint(IEnumerable<GraphInput> inputs)
    {
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach(var entry in inputs.Where(i=>i.Kind=="source").OrderBy(i=>i.Path,StringComparer.Ordinal))
            hash.AppendData(Encoding.UTF8.GetBytes(entry.Path+"\0"+entry.Sha256+"\n"));
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    internal static bool Eligible(GraphManifest old,GraphManifest current,ProjectPlan core,ProjectPlan app)
    {
        static bool ValidInput(GraphInput x)=>x!=null&&!string.IsNullOrEmpty(x.Kind)&&!string.IsNullOrEmpty(x.Path)&&
            x.Sha256 is {Length:64}&&x.Sha256.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f');
        if(old.SchemaVersion!=1||current.SchemaVersion!=1||old.Inputs is null||current.Inputs is null||
            !old.Inputs.All(ValidInput)||!current.Inputs.All(ValidInput)||old.WorktreeId!=current.WorktreeId||
            core.ProjectReference!=null||app.ProjectReference!=core.Assembly||core.Assembly==app.Assembly||
            old.GraphKey!=CacheProof.Key(old.WorktreeId,old.SourceFingerprint,old.Inputs)||
            current.GraphKey!=CacheProof.Key(current.WorktreeId,current.SourceFingerprint,current.Inputs)||
            old.SourceFingerprint!=SourceFingerprint(old.Inputs)||current.SourceFingerprint!=SourceFingerprint(current.Inputs))
            return false;
        var corePaths=core.SourcePaths.ToHashSet(StringComparer.Ordinal);
        var appPaths=app.SourcePaths.ToHashSet(StringComparer.Ordinal);
        if(corePaths.Overlaps(appPaths))return false;
        var oldInputs=new Dictionary<(string Kind,string Path),string>();
        foreach(var entry in old.Inputs)if(!oldInputs.TryAdd((entry.Kind,entry.Path),entry.Sha256))return false;
        var seen=new HashSet<(string Kind,string Path)>();
        var appEdits=0;
        foreach(var input in current.Inputs)
        {
            var key=(input.Kind,input.Path);
            if(!seen.Add(key)||!oldInputs.TryGetValue(key,out var prior))return false;
            if(input.Sha256==prior)continue;
            // Deliberately narrow: no source membership, configuration, selected-reference, toolchain,
            // or Core byte changes. The plan entries (including source paths) must themselves match.
            if(input.Kind!="source"||!appPaths.Contains(input.Path)||corePaths.Contains(input.Path))return false;
            appEdits++;
        }
        return appEdits>0&&seen.Count==oldInputs.Count&&old.SourceFingerprint!=current.SourceFingerprint;
    }

    internal static CoreWalkPartition? TryRead(string priorPath,RepoSnapshot repo,GraphManifest? manifest,ProjectPlan[] plans,out string reason)
    {
        reason="no_current_cache_proof";
        if(manifest is null||plans.Length!=2)return null;
        try
        {
            priorPath=Path.GetFullPath(priorPath);
            PathSafety.RequireLocalPath(priorPath);
            PathSafety.RequireLocalPath(CacheProof.ProofPath(priorPath));
            var relative=Path.GetRelativePath(repo.Root,priorPath).Replace('\\','/');
            if(!Path.IsPathRooted(relative)&&!relative.StartsWith("../",StringComparison.Ordinal)){reason="prior_graph_must_be_outside_checkout";return null;}
            using var graph=new FileStream(priorPath,FileMode.Open,FileAccess.Read,FileShare.Read);
            using var sidecar=new FileStream(CacheProof.ProofPath(priorPath),FileMode.Open,FileAccess.Read,FileShare.Read);
            if(graph.Length>MaxPriorGraph){reason="prior_graph_over_memory_bound";return null;}
            var proof=CacheProof.ReadProof(sidecar);
            if(!Eligible(proof.Manifest,manifest,plans[0],plans[1])){reason="not_exact_app_only_content_delta";return null;}
            CacheProof.RequireGraphHeader(graph,proof.Manifest);
            if(Convert.ToHexStringLower(SHA256.HashData(graph))!=proof.GraphSha256){reason="prior_graph_digest_mismatch";return null;}
            graph.Position=0;
            // Dispose the previous full JSON document before creating Roslyn compilations.
            // Retain only the Core rows, stats and digest; no second public graph is created.
            using var doc=JsonDocument.Parse(graph);
            var root=doc.RootElement;
            if(!root.TryGetProperty("coreWalkPartition",out var entry)){reason="prior_graph_missing_partition";return null;}
            var metadata=entry.Deserialize<CoreWalkMetadata>(CacheProof.Json);
            if(metadata is not {SchemaVersion:1}||metadata.Assembly!=plans[0].Assembly||metadata.Statistics is null||!metadata.Statistics.Valid)
            {reason="prior_partition_incompatible";return null;}
            var paths=plans[0].SourcePaths.ToHashSet(StringComparer.Ordinal);
            var defs=new List<Def>();
            foreach(var d in root.GetProperty("definitions").EnumerateArray())if(d.GetProperty("assembly").GetString()==metadata.Assembly)
                defs.Add(d.Deserialize<Def>(CacheProof.Json)??throw new InvalidDataException("Invalid Core definition."));
            var refs=new List<Ref>();
            foreach(var r in root.GetProperty("references").EnumerateArray())if(paths.Contains(r.GetProperty("file").GetString()!))
                refs.Add(r.Deserialize<Ref>(CacheProof.Json)??throw new InvalidDataException("Invalid Core reference."));
            var calls=new List<Call>();
            foreach(var c in root.GetProperty("calls").EnumerateArray())if(paths.Contains(c.GetProperty("file").GetString()!))
                calls.Add(c.Deserialize<Call>(CacheProof.Json)??throw new InvalidDataException("Invalid Core call."));
            var diagnostic=root.GetProperty("diagnostics").GetProperty("projects").EnumerateArray()
                .Single(x=>x.GetProperty("assembly").GetString()==metadata.Assembly).Deserialize<ProjectDiagnostic>(CacheProof.Json)
                ??throw new InvalidDataException("Invalid Core diagnostics.");
            // The old public manifest must also match its sidecar's source inputs exactly.
            var files=root.GetProperty("files").Deserialize<SourceFile[]>(CacheProof.Json)??throw new InvalidDataException("Missing old files.");
            var oldFiles=proof.Manifest.Inputs.Where(x=>x.Kind=="source").Select(x=>new SourceFile(x.Path,x.Sha256)).OrderBy(x=>x.Path,StringComparer.Ordinal);
            if(!files.SequenceEqual(oldFiles)||defs.Count!=metadata.DefinitionCount||defs.Any(d=>!paths.Contains(d.File))||
                RowsDigest(OrderDefinitions(defs))!=metadata.DefinitionDigest||
                refs.Count!=metadata.ReferenceCount||RowsDigest(refs)!=metadata.ReferenceDigest||
                calls.Count!=metadata.CallCount||RowsDigest(calls)!=metadata.CallDigest||
                RowsDigest(new[]{diagnostic})!=metadata.DiagnosticDigest)
            {reason="prior_partition_digest_or_inventory_mismatch";return null;}
            reason="eligible_app_only_content_delta";
            return new(metadata,refs,calls,diagnostic);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or JsonException or NotSupportedException or KeyNotFoundException or NullReferenceException or OverflowException)
        {reason="prior_cache_unavailable_or_invalid";return null;}
    }
}