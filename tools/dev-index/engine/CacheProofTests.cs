using System.Text;
using System.Text.Json;

namespace GmcSmeta.DevIndex;

/// <summary>Pure small cache-proof behavior tests; no repo writes or index build.</summary>
internal static class CacheProofTests
{
    internal static void Run()
    {
        var manifestInputs=new GraphInput[]{
            new("source","src/GmcSmeta.Core/A.cs",CacheProof.HashWords("source-v1")),
            new("plan","Core",CacheProof.HashWords("options-v1")),
            new("reference","sdk/ref.dll",CacheProof.HashWords("binary-v1")),
            new("engineBinary","engine.dll",CacheProof.HashWords("engine-v1"))};
        manifestInputs=manifestInputs.OrderBy(x=>x.Kind,StringComparer.Ordinal).ThenBy(x=>x.Path,StringComparer.Ordinal).ToArray();
        GraphManifest Manifest(string head,string root,string fp,GraphInput[] inputs)=>new(1,head,CacheProof.Key(root,fp,inputs),root,fp,inputs);
        var original=Manifest("sha-a","worktree-a","fp-a",manifestInputs);
        var newHead=Manifest("sha-b","worktree-a","fp-a",manifestInputs);
        CacheProof.RequireMatch(original,newHead,sameHead:false);
        Check(original.IndexedAtSha=="sha-a" && newHead.IndexedAtSha=="sha-b","Original provenance was preserved.");
        Reject(()=>CacheProof.RequireMatch(original,newHead,sameHead:true),"mid-check HEAD drift");
        Reject(()=>CacheProof.RequireMatch(original,Manifest("sha-a","worktree-b","fp-a",manifestInputs),false),"foreign worktree");
        Reject(()=>CacheProof.RequireMatch(original,Manifest("sha-a","worktree-a","fp-b",manifestInputs),false),"changed source fingerprint");
        foreach(var i in Enumerable.Range(0,manifestInputs.Length))
        {
            var changed=manifestInputs.ToArray();
            changed[i]=changed[i] with {Sha256=CacheProof.HashWords("updated")};
            Reject(()=>CacheProof.RequireMatch(original,Manifest("sha-a","worktree-a","fp-a",changed),false),"changed "+changed[i].Kind);
        }
        Reject(()=>CacheProof.RequireMatch(original,Manifest("sha-a","worktree-a","fp-a",manifestInputs.Skip(1).ToArray()),false),"missing input");
        Reject(()=>CacheProof.RequireMatch(original,original with {GraphKey="altered"},false),"tampered key");
        Check(CacheProof.Key("worktree-a","fp-a",manifestInputs.Reverse())==original.GraphKey,"Stable ordered manifest key.");
        Check(CacheProof.HashWords("abc","d")!=CacheProof.HashWords("ab","cd"),"Unambiguous length framing.");
        var digest=CacheProof.HashWords("graph content");
        using var buffer=new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new GraphProof(1,digest,original),CacheProof.Json));
        var parsed=CacheProof.ReadProof(buffer);
        CacheProof.RequireMatch(original,parsed.Manifest,true);
        Check(parsed.GraphSha256==digest,"Original graph digest preserved.");
        using var header=new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new{schemaVersion=1,repoSha=original.IndexedAtSha,
            sourceFingerprint=original.SourceFingerprint,generatedAt="fixture",provenance=new{schemaVersion=1,indexedAtSha=original.IndexedAtSha,
                graphKey=original.GraphKey,worktreeId=original.WorktreeId},definitions=Array.Empty<object>()}));
        CacheProof.RequireGraphHeader(header,original);
        Reject(()=>CacheProof.RequireGraphHeader(header,newHead),"changed indexedAtSha in proof");
        using var bad=new MemoryStream(Encoding.UTF8.GetBytes("{}"));
        Reject(()=>CacheProof.ReadProof(bad),"missing proof");
        var oldRoot=Path.Combine(Path.GetTempPath(),"forge-transfer-old");var newRoot=Path.Combine(Path.GetTempPath(),"forge-transfer-new");
        GraphInput EngineSource(string root)=>new("engineSource",Path.Combine(root,"tools","dev-index","engine","CacheProof.cs"),CacheProof.HashWords("same engine source"));
        var oldInputs=manifestInputs.Append(EngineSource(oldRoot)).OrderBy(x=>x.Kind,StringComparer.Ordinal).ThenBy(x=>x.Path,StringComparer.Ordinal).ToArray();
        var newInputs=manifestInputs.Append(EngineSource(newRoot)).OrderBy(x=>x.Kind,StringComparer.Ordinal).ThenBy(x=>x.Path,StringComparer.Ordinal).ToArray();
        var oldTransfer=Manifest(new string('a',40),"old-worktree","same-fp",oldInputs);
        var newTransfer=Manifest(new string('b',40),"new-worktree","same-fp",newInputs);
        Check(CacheProof.IdenticalTransferInputs(oldTransfer,newTransfer,oldRoot,newRoot),"Only exact relative engine source path changed.");
        foreach(var i in Enumerable.Range(0,newInputs.Length))
        {
            var changed=newInputs.ToArray();changed[i]=changed[i] with {Sha256=CacheProof.HashWords("changed input")};
            Check(!CacheProof.IdenticalTransferInputs(oldTransfer,Manifest(newTransfer.IndexedAtSha,newTransfer.WorktreeId,newTransfer.SourceFingerprint,changed),oldRoot,newRoot),"Reject changed transfer input "+changed[i].Kind);
        }
        Check(!CacheProof.IdenticalTransferInputs(oldTransfer,Manifest(newTransfer.IndexedAtSha,newTransfer.WorktreeId,"changed source",newInputs),oldRoot,newRoot),"Reject transfer source fingerprint");
        Check(!CacheProof.IdenticalTransferInputs(oldTransfer,Manifest(newTransfer.IndexedAtSha,newTransfer.WorktreeId,newTransfer.SourceFingerprint,newInputs.Skip(1).ToArray()),oldRoot,newRoot),"Reject missing transfer input");
        Check(!CacheProof.IdenticalTransferInputs(oldTransfer,newTransfer with {GraphKey="tampered"},oldRoot,newRoot),"Reject tampered target key");
        Check(!CacheProof.IdenticalTransferInputs(oldTransfer,newTransfer,oldRoot,Path.Combine(newRoot,"foreign")),"Reject foreign root normalization");
        var oldBytes=JsonSerializer.SerializeToUtf8Bytes(new{schemaVersion=1,repoSha=oldTransfer.IndexedAtSha,sourceFingerprint=oldTransfer.SourceFingerprint,
            generatedAt="original",provenance=new{schemaVersion=1,indexedAtSha=oldTransfer.IndexedAtSha,graphKey=oldTransfer.GraphKey,worktreeId=oldTransfer.WorktreeId},
            diagnostics=new{completeness="partial"},definitions=new[]{new{id="M:A",line=1}},references=Array.Empty<object>(),calls=Array.Empty<object>(),relations=Array.Empty<object>(),files=Array.Empty<object>()});
        static string Hash(byte[] bytes)=>Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
        static ReadOnlySpan<byte> Suffix(byte[] bytes)=>bytes.AsSpan(bytes.AsSpan().IndexOf(",\"diagnostics\":"u8));
        using var priorGraph=new MemoryStream(oldBytes);using var transferred=new MemoryStream();var copied=CacheProof.WriteTransferredGraph(priorGraph,transferred,oldTransfer,newTransfer,Hash(oldBytes));
        var transferredBytes=transferred.ToArray();Check(copied==Suffix(oldBytes).Length&&Suffix(oldBytes).SequenceEqual(Suffix(transferredBytes)),"Exact semantic suffix bytes retained.");
        CacheProof.RequireGraphHeader(transferred,newTransfer);
        using(var transferDoc=JsonDocument.Parse(transferredBytes))Check(transferDoc.RootElement.GetProperty("graphTransfer").GetProperty("fromGraphSha256").GetString()==Hash(oldBytes),"Old graph digest recorded.");
        var changedGraph=oldBytes.ToArray();changedGraph[^2]^=1;
        using var altered=new MemoryStream(changedGraph);using var discard=new MemoryStream();
        Reject(()=>CacheProof.WriteTransferredGraph(altered,discard,oldTransfer,newTransfer,Hash(oldBytes)),"changed original semantic payload");
        // A chain of docs-only publications may reuse the latest transferred
        // graph, not its original old SHA. Only the transfer prefix changes.
        var third=Manifest(new string('c',40),"third-worktree",newTransfer.SourceFingerprint,newInputs);
        using var twice=new MemoryStream();CacheProof.WriteTransferredGraph(transferred,twice,newTransfer,third,Hash(transferredBytes));
        CacheProof.RequireGraphHeader(twice,third);Check(Suffix(twice.ToArray()).SequenceEqual(Suffix(oldBytes)),"Chained transfer preserves exact original semantic payload.");
        Console.WriteLine("PASS: cache identity framing/order, docs-only SHA, changed source/plan/reference/engine, worktree mismatch, publication HEAD drift, missing input, tampered key, proof roundtrip and exact identical-input transfer.");
    }

    private static void Reject(Action action,string name)
    {
        try{action();}catch(IOException){return;}
        throw new InvalidOperationException("Cache proof accepted "+name);
    }
    private static void Check(bool condition,string name)
    {
        if(!condition)throw new InvalidOperationException(name);
    }
}