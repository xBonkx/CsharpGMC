using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace GmcSmeta.DevIndex;

/// <summary>Synthetic two-assembly equality and proof-gate checks; no product source/build/SQL.</summary>
internal static class CoreWalkReuseTests
{
    private const string CorePath="src/GmcSmeta.Core/Test.cs";
    private const string AppPath="src/GmcSmeta.App/Test.cs";
    private const string CallerPath="src/GmcSmeta.App/Caller.cs";

    private static GraphProject[] Fixture(bool updated,bool coreEdit=false,bool retainedWitness=false)
    {
        var framework=MetadataReference.CreateFromFile(typeof(object).Assembly.Location);
        var core=CSharpSyntaxTree.ParseText("""
            namespace Core;
            public interface I<T> { T Apply(T x); T Prop {get;} event System.Action Changed; }
            public class Base
            {
                public virtual int Apply(int x) => x;
                public virtual int Prop => 1;
                public virtual event System.Action Changed { add {} remove {} }
                public int Read()=>Apply(1);
                public static int Broken()=>Missing();
            }
            """+(coreEdit?"\n// independent Core byte change":""),path:CorePath);
        var first=CSharpCompilation.Create("CoreFixture",[core],[framework],new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var app=CSharpSyntaxTree.ParseText("""
            using Core;
            namespace App;
            public class Derived : Base
            {
                public override int Apply(int x)=>x+1;
                public override int Prop=>2;
                public override event System.Action Changed {add {} remove {}}
            }
            public class Explicit : I<int>
            {
                int I<int>.Apply(int x)=>x;
                int I<int>.Prop=>1;
                event System.Action I<int>.Changed {add {} remove {}}
            }
            public static partial class Lib { public static int Select(object x)=>1; }
            public record Item(int Value);
            """+(updated?"\npublic static partial class Lib { public static int Select(int x)=>2; }":
                "\npublic class Inherited : Base, I<int> {}")+(retainedWitness?"\npublic class Another : Base,I<int> {}":""),path:AppPath);
        var caller=CSharpSyntaxTree.ParseText("namespace App; public static class Caller { public static int Read()=>Lib.Select(1); }",path:CallerPath);
        var second=CSharpCompilation.Create("AppFixture",[caller,app],[framework,first.ToMetadataReference()],new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        return [new(first,[core],"net10.0",[],[]),new(second,[caller,app],"net10.0",[],[])];
    }

    private static void Equal(SemanticIndex cold,SemanticIndex reused)
    {
        string Json<T>(T value)=>JsonSerializer.Serialize(value,CacheProof.Json);
        Check(Json(cold.Definitions)==Json(reused.Definitions),"definitions equal");
        Check(Json(cold.References)==Json(reused.References),"references equal");
        Check(Json(cold.Calls)==Json(reused.Calls),"calls equal");
        Check(Json(cold.Relations)==Json(reused.Relations),"relations equal");
        Check(Json(cold.ProjectDiagnostics)==Json(reused.ProjectDiagnostics),"project diagnostics equal");
        Check(cold.Statistics==reused.Statistics,"all Walker counters equal");
        Check(cold.UnresolvedInterfaceMembers==reused.UnresolvedInterfaceMembers,"fresh relation counters equal");
        Check(cold.CoreWalkPartition==reused.CoreWalkPartition,"partition metadata equal");
    }

    private static ProjectPlan[] Plans()=>[
        new("CoreFixture","net10.0",null,[CorePath],[],"",[],[],[],[],[]),
        new("AppFixture","net10.0","CoreFixture",[CallerPath,AppPath],[],"",[],[],[],[],[])];

    private static GraphManifest Manifest(GraphProject[] graph,string sha,string worktree="same-worktree",string dependency="same")
    {
        var inputs=graph.SelectMany(p=>p.SourceTrees.Select(t=>new GraphInput("source",t.FilePath,
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(t.GetText().ToString()))))))
            .Concat(new[]{new GraphInput("plan","CoreFixture",CacheProof.HashWords("core-plan")),
                new GraphInput("plan","AppFixture",CacheProof.HashWords("app-plan")),
                new GraphInput("reference","reference.dll",CacheProof.HashWords(dependency)),
                new GraphInput("engineBinary","engine.dll",CacheProof.HashWords("engine"))})
            .OrderBy(x=>x.Kind,StringComparer.Ordinal).ThenBy(x=>x.Path,StringComparer.Ordinal).ToArray();
        using var fingerprint=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach(var f in inputs.Where(x=>x.Kind=="source").OrderBy(x=>x.Path,StringComparer.Ordinal))
            fingerprint.AppendData(Encoding.UTF8.GetBytes(f.Path+"\0"+f.Sha256+"\n"));
        var fp=Convert.ToHexStringLower(fingerprint.GetHashAndReset());
        return new(1,sha,CacheProof.Key(worktree,fp,inputs),worktree,fp,inputs);
    }

    internal static void Run()
    {
        var old=Fixture(false);
        var start=new SemanticIndex();start.Run(old);
        Check(start.CoreWalkPartition!=null&&start.CoreWalkPartition.ReferenceCount>0&&start.CoreWalkPartition.CallCount>0,
            "nonempty cached partition");
        Check(start.ProjectDiagnostics[0].CompilerErrorCount>0&&start.CoreWalkPartition!.Statistics.UnresolvedCalls>0,"partial Core diagnostics/counters exercised");
        var oldManifest=Manifest(old,new string('a',40));
        var newManifest=Manifest(Fixture(true),new string('b',40));
        var plans=Plans();
        Check(CoreWalkReuse.Eligible(oldManifest,newManifest,plans[0],plans[1]),"App-only content edit eligible");
        Check(!CoreWalkReuse.Eligible(oldManifest,oldManifest,plans[0],plans[1]),"unchanged source uses existing whole graph cache, not partition");
        Check(!CoreWalkReuse.Eligible(oldManifest,Manifest(Fixture(true,true),new string('b',40)),plans[0],plans[1]),"changed Core rejected");
        Check(!CoreWalkReuse.Eligible(oldManifest,Manifest(Fixture(true),new string('b',40),"other-worktree"),plans[0],plans[1]),"different worktree rejected");
        Check(!CoreWalkReuse.Eligible(oldManifest,Manifest(Fixture(true),new string('b',40),dependency:"changed"),plans[0],plans[1]),"changed reference rejected");
        Check(!CoreWalkReuse.Eligible(oldManifest,newManifest with{GraphKey="tampered"},plans[0],plans[1]),"tampered proof rejected");

        // Synthetic fixture publication outside the dummy checkout exercises actual immutable prior graph/proof reading.
        var temp=Path.Combine(Path.GetTempPath(),"dev-index-incremental-test-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        var graphPath=Path.Combine(temp,"old.json");
        var fakeRepo=new RepoSnapshot{Root=Path.Combine(temp,"synthetic-repo"),Sha=newManifest.IndexedAtSha,Files=[]};
        CoreWalkPartition prior;
        try
        {
            var jsonOptions=new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase,DefaultIgnoreCondition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull};
            var graph=new{schemaVersion=1,repoSha=oldManifest.IndexedAtSha,sourceFingerprint=oldManifest.SourceFingerprint,generatedAt="fixture",
                provenance=new{schemaVersion=1,indexedAtSha=oldManifest.IndexedAtSha,graphKey=oldManifest.GraphKey,worktreeId=oldManifest.WorktreeId},
                diagnostics=new{projects=start.ProjectDiagnostics},coreWalkPartition=start.CoreWalkPartition,
                definitions=start.Definitions.Distinct().OrderBy(x=>x.File,StringComparer.Ordinal).ThenBy(x=>x.Line).ThenBy(x=>x.Column).ThenBy(x=>x.Id,StringComparer.Ordinal),
                references=start.References,calls=start.Calls,relations=start.Relations,
                files=oldManifest.Inputs.Where(x=>x.Kind=="source").Select(x=>new SourceFile(x.Path,x.Sha256)).OrderBy(x=>x.Path,StringComparer.Ordinal)};
            using(var output=File.OpenWrite(graphPath))JsonSerializer.Serialize(output,graph,jsonOptions);
            CacheProof.WriteStaging(graphPath,CacheProof.ProofPath(graphPath),oldManifest);
            prior=CoreWalkReuse.TryRead(graphPath,fakeRepo,newManifest,plans,out var reason)
                ??throw new InvalidOperationException("Synthetic prior load failed: "+reason);
            Check(reason=="eligible_app_only_content_delta","prior proof accepted");
            File.AppendAllText(graphPath," ");
            Check(CoreWalkReuse.TryRead(graphPath,fakeRepo,newManifest,plans,out _)==null,"tampered prior graph rejected");
        }
        finally
        {
            // Only our two explicitly-created files and empty unique test directory, never recursive deletion.
            if(File.Exists(graphPath))File.Delete(graphPath);
            if(File.Exists(CacheProof.ProofPath(graphPath)))File.Delete(CacheProof.ProofPath(graphPath));
            Directory.Delete(temp,false);
        }

        var cold=new SemanticIndex();cold.Run(Fixture(true));
        var reuse=new SemanticIndex();reuse.Run(Fixture(true),prior);
        Check(reuse.CoreWalkReused&&!cold.CoreWalkReused,"proved Core Walker actually reused");
        Equal(cold,reuse);
        bool CoreInheritedRelation(SemanticIndex x)=>x.Relations.Any(r=>r.Kind=="implements"&&r.SourceId.Contains("Core.Base.Apply",StringComparison.Ordinal)
            &&r.TargetId.Contains("Core.I",StringComparison.Ordinal));
        Check(CoreInheritedRelation(start)&&!CoreInheritedRelation(reuse),"App-only witness removal recomputed Core->Core relation");
        var retainedCold=new SemanticIndex();retainedCold.Run(Fixture(true,retainedWitness:true));
        var retainedReuse=new SemanticIndex();retainedReuse.Run(Fixture(true,retainedWitness:true),prior);
        Check(retainedReuse.CoreWalkReused&&CoreInheritedRelation(retainedReuse),"remaining App witness preserves Core-Core relation");
        Equal(retainedCold,retainedReuse);
        string Selected(SemanticIndex x)=>x.Calls.Single(c=>c.File==CallerPath&&c.CalleeId.Contains("Lib.Select",StringComparison.Ordinal)).CalleeId;
        Check(Selected(start)!=Selected(reuse)&&Selected(reuse).Contains("System.Int32",StringComparison.Ordinal),"unchanged App caller rebound to new overload");
        var changedCore=new SemanticIndex();changedCore.Run(Fixture(true,true),prior);
        Check(!changedCore.CoreWalkReused,"fresh Core source checksum defense refused stale partition");
        var coldChangedCore=new SemanticIndex();coldChangedCore.Run(Fixture(true,true));
        Equal(coldChangedCore,changedCore);
        var damaged=prior with{Calls=prior.Calls.Skip(1).ToList()};
        var fallback=new SemanticIndex();fallback.Run(Fixture(true),damaged);
        Check(!fallback.CoreWalkReused,"missing prior call refused");Equal(cold,fallback);
        Console.WriteLine("PASS: synthetic cold==incremental graph/diagnostics/counters, App-only Core-Core witness removal, unchanged App overload rebinding, exact prior proof, stale Core/ref/worktree/partition rejection and cold fallback.");
    }

    private static void Check(bool value,string name){if(!value)throw new InvalidOperationException("Incremental test: "+name);}
}