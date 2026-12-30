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
        Console.WriteLine("PASS: cache identity framing/order, docs-only SHA, changed source/plan/reference/engine, worktree mismatch, publication HEAD drift, missing input, tampered key and proof roundtrip.");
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