using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace GmcSmeta.DevIndex;

/// <summary>In-memory semantic fixture; no product compilation, emitted assemblies or disk fixture.</summary>
internal static class RelationsTests
{
    internal static void Run()
    {
        var framework = MetadataReference.CreateFromFile(typeof(object).Assembly.Location);
        var core = CSharpSyntaxTree.ParseText("""
            namespace Core;
            public interface I<T> { T Apply(T x); T Prop { get; } event System.Action Changed; }
            public interface IInt : I<int> {}
            public class Base
            {
                public virtual int Apply(int x) => x;
                public virtual int Prop => 1;
                public virtual event System.Action Changed { add {} remove {} }
            }
            """,path:"src/Core/Test.cs");
        var first=CSharpCompilation.Create("CoreFixture",[core],[framework],new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var app=CSharpSyntaxTree.ParseText("""
            using Core;
            namespace App;
            public class Derived : Base, IInt
            {
                public override int Apply(int x) => x;
                public override int Prop => 2;
                public override event System.Action Changed { add {} remove {} }
                public int Apply(string x) => 0;
            }
            public class Inherited : Base, IInt {}
            public class Explicit : I<int>
            {
                int I<int>.Apply(int x) => x;
                int I<int>.Prop => 1;
                event System.Action I<int>.Changed { add {} remove {} }
            }
            public class NotAnImplementation { public int Apply(int x) => x; }
            """,path:"src/App/Test.cs");
        var second=CSharpCompilation.Create("AppFixture",[app],[framework,first.ToMetadataReference()],new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Check(!first.GetDiagnostics().Concat(second.GetDiagnostics()).Any(d=>d.Severity==DiagnosticSeverity.Error),"Fixture must bind cleanly.");
        var index = new SemanticIndex();
        index.Run([new(first,[core],"net10.0",[],[]),new(second,[app],"net10.0",[],[])]);
        var defs = index.Definitions.ToDictionary(x=>x.Id);
        Def Find(string container,string name) => defs.Values.Single(d=>d.Container==container&&
            (d.Name==name || (container=="App.Explicit" && d.Name.EndsWith("."+name,StringComparison.Ordinal))) &&
            (container!="App.Derived" || name!="Apply" || d.Signature.EndsWith("(int)",StringComparison.Ordinal)));
        void Edge(string kind,Def source,Def target)
        {
            var edge=index.Relations.SingleOrDefault(e=>e.Kind==kind&&e.SourceId==source.Id&&e.TargetId==target.Id);
            Check(edge is not null && edge.File==source.File && edge.Line==source.Line && edge.Column==source.Column,
                kind+" "+source.Signature+" → "+target.Signature);
        }
        foreach(var name in new[]{"Apply","Prop","Changed"})
        {
            var contract=Find("Core.I<T>",name);
            var parent=Find("Core.Base",name);
            var child=Find("App.Derived",name);
            Edge("implements",child,contract);
            Edge("implements",parent,contract); // Via Inherited : Base, IInt (actual compiler binding).
            Edge("implements",Find("App.Explicit",name),contract);
            Edge("overrides",child,parent);
        }
        Edge("inherits",Find("Core","IInt"),Find("Core","I"));
        Edge("implements",Find("App","Derived"),Find("Core","IInt"));
        Edge("inherits",Find("App","Derived"),Find("Core","Base"));
        Check(!index.Relations.Any(e=>defs[e.SourceId].Container=="App.NotAnImplementation"),"Unrelated same-named method is not an implementation.");
        Check(index.Relations.All(e=>e.SourceId!=e.TargetId&&defs.ContainsKey(e.SourceId)&&defs.ContainsKey(e.TargetId)),"Every endpoint is a distinct tracked definition.");
        Check(index.Relations.GroupBy(e=>(e.Kind,e.SourceId,e.TargetId)).All(g=>g.Count()==1),"No duplicate relations.");
        Check(index.UnresolvedInterfaceMembers==0,"Fixture resolves all interface members.");
        Console.WriteLine($"PASS: {index.Relations.Count} exact, deduplicated cross-assembly relations (interface method/property/event, implicit+explicit+inherited implementations, base/interface inheritance, member overrides, unrelated-name exclusion).");
    }

    private static void Check(bool condition,string context)
    {
        if(!condition) throw new InvalidOperationException("Relation test: "+context);
    }
}