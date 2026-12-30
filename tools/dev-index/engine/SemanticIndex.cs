using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GmcSmeta.DevIndex;

internal sealed record Def(string Id,string Name,string Kind,string Container,string Signature,string File,int Line,int Column,string Assembly);
internal sealed record Ref(string SymbolId,string File,int Line,int Column,string Kind,string? CallerId);
internal sealed record Call(string CallerId,string CalleeId,string File,int Line,int Column,string Kind);

internal sealed partial class SemanticIndex
{
    internal List<Def> Definitions { get; } = [];
    internal List<Ref> References { get; } = [];
    internal List<Call> Calls { get; } = [];
    internal int UnresolvedNames, UnresolvedCalls, AmbiguousNames, AmbiguousCalls, UnattributedCalls;
    internal List<ProjectDiagnostic> ProjectDiagnostics { get; } = [];
    internal CoreWalkMetadata? CoreWalkPartition { get; private set; }
    internal bool CoreWalkReused { get; private set; }
    internal WalkStatistics Statistics=>new(UnresolvedNames,UnresolvedCalls,AmbiguousNames,AmbiguousCalls,UnattributedCalls);
    private void AddStatistics(WalkStatistics value)
    {
        UnresolvedNames+=value.UnresolvedNames;UnresolvedCalls+=value.UnresolvedCalls;
        AmbiguousNames+=value.AmbiguousNames;AmbiguousCalls+=value.AmbiguousCalls;UnattributedCalls+=value.UnattributedCalls;
    }
    private readonly Dictionary<string,string> ids = new(StringComparer.Ordinal);
    private readonly Dictionary<ISymbol,string?> lookup = new(SymbolEqualityComparer.Default);
    private readonly HashSet<string> assemblies = new(StringComparer.Ordinal);

    private static ISymbol Canonical(ISymbol s)
    {
        if (s is IMethodSymbol m)
        {
            m = (m.ReducedFrom ?? m).OriginalDefinition;
            return m.PartialDefinitionPart ?? m;
        }
        if (s is IPropertySymbol p) return p.OriginalDefinition.PartialDefinitionPart ?? p.OriginalDefinition;
        return s.OriginalDefinition;
    }

    private static bool Member(ISymbol s) => s is INamedTypeSymbol {TypeKind: not TypeKind.Error} or IPropertySymbol or IFieldSymbol or IEventSymbol ||
        s is IMethodSymbol {MethodKind: not (MethodKind.LocalFunction or MethodKind.AnonymousFunction)};
    private static string? RawId(ISymbol s) => s.GetDocumentationCommentId() is {} doc ? s.ContainingAssembly.Identity.Name + ":" + doc : null;
    private static bool DeclNode(SyntaxNode n) => n is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax or BaseMethodDeclarationSyntax or BasePropertyDeclarationSyntax or EnumMemberDeclarationSyntax ||
        n is VariableDeclaratorSyntax {Parent.Parent: BaseFieldDeclarationSyntax};

    private string? Id(ISymbol? s)
    {
        if (s is null || !Member(s) || s.ContainingAssembly == null || !assemblies.Contains(s.ContainingAssembly.Identity.Name)) return null;
        var canonical = Canonical(s);
        if (!lookup.TryGetValue(canonical, out var value))
        {
            var id = RawId(canonical);
            value = id != null && ids.TryGetValue(id, out var actual) ? actual : null;
            lookup[canonical] = value;
        }
        return value;
    }

    private void AddDef(ISymbol? s, SyntaxNode n)
    {
        if (s == null || !Member(s)) return;
        var normalized = Canonical(s);
        if (RawId(normalized) is not {} id) return;
        var loc = s.Locations.FirstOrDefault(l => l.IsInSource && l.SourceTree == n.SyntaxTree && n.Span.Contains(l.SourceSpan));
        if (loc == null) return;
        var pos = n.SyntaxTree.GetLineSpan(loc.SourceSpan).StartLinePosition;
        if (!ids.TryGetValue(id, out var stable)) ids[stable = id] = stable;
        declared.TryAdd(stable,normalized);
        var owner = (ISymbol?)s.ContainingType ?? s.ContainingNamespace;
        var container = owner is INamespaceSymbol { IsGlobalNamespace: true } ? "" : owner?.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat) ?? "";
        var display = s.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
        Definitions.Add(new(stable,s.Name,s.Kind.ToString(),container,display,n.SyntaxTree.FilePath,pos.Line+1,pos.Character+1,s.ContainingAssembly.Identity.Name));
    }

    internal void Run(GraphProject[] projects,CoreWalkPartition? reusableCore=null)
    {
        foreach (var p in projects)
        {
            assemblies.Add(p.Compilation.AssemblyName!);
            foreach (var tree in p.SourceTrees)
            {
                var m = p.Compilation.GetSemanticModel(tree);
                foreach (var n in tree.GetRoot().DescendantNodes().Where(DeclNode))
                {
                    var s = m.GetDeclaredSymbol(n);
                    AddDef(s,n);
                    if (s is INamedTypeSymbol type && n is TypeDeclarationSyntax {ParameterList: not null} decl)
                    {
                        foreach (var ctor in type.InstanceConstructors.Where(c => c.DeclaringSyntaxReferences.Any(r => r.SyntaxTree == tree && r.Span == decl.Span))) AddDef(ctor,decl);
                        if (n is RecordDeclarationSyntax) foreach (var param in decl.ParameterList.Parameters)
                            foreach (var prop in type.GetMembers(param.Identifier.ValueText).OfType<IPropertySymbol>().Where(prop => prop.DeclaringSyntaxReferences.Any(r => r.SyntaxTree == tree && r.Span == param.Span))) AddDef(prop,param);
                    }
                }
            }
        }
        // Always gather current declarations and recompute ALL relations, including Core->Core
        // implementations whose witness exists only on a changed App-derived type.
        BuildRelations();
        for(var i=0;i<projects.Length;i++)
        {
            var p=projects[i];
            var assembly=p.Compilation.AssemblyName!;
            var before=Statistics;
            ProjectDiagnostic diag;
            if(i==0&&projects.Length==2&&reusableCore is not null&&CoreWalkReuse.MatchesCurrent(reusableCore,p,projects[1],Definitions))
            {
                References.AddRange(reusableCore.References);
                Calls.AddRange(reusableCore.Calls);
                AddStatistics(reusableCore.Metadata.Statistics);
                diag=reusableCore.Diagnostic;
                CoreWalkReused=true;
                CoreWalkPartition=reusableCore.Metadata;
                Console.Error.WriteLine("Reusing verified Core source references/calls/diagnostics: "+assembly);
            }
            else
            {
                Console.Error.WriteLine("Resolving source references: "+assembly);
                foreach(var tree in p.SourceTrees)
                {
                    var walker=new Walker(this,p.Compilation.GetSemanticModel(tree));
                    walker.Visit(tree.GetRoot());
                    References.AddRange(walker.Refs.OrderBy(x=>x.Line).ThenBy(x=>x.Column).ThenBy(x=>x.Kind,StringComparer.Ordinal).ThenBy(x=>x.SymbolId,StringComparer.Ordinal));
                    Calls.AddRange(walker.Edges.OrderBy(x=>x.Line).ThenBy(x=>x.Column).ThenBy(x=>x.Kind,StringComparer.Ordinal).ThenBy(x=>x.CalleeId,StringComparer.Ordinal));
                }
                var diagnostics=p.Compilation.GetDiagnostics().Where(d=>d.Severity==DiagnosticSeverity.Error)
                    .GroupBy(d=>d.Id).OrderBy(g=>g.Key,StringComparer.Ordinal).Select(g=>new CompilerError(g.Key,g.Count())).ToArray();
                diag=new(assembly,p.Target,p.SourceTrees.Count,diagnostics.Sum(e=>e.Count),diagnostics,p.DeclaredPackages,p.MissingPackages);
                if(i==0&&projects.Length==2)
                    CoreWalkPartition=CoreWalkReuse.Describe(p,Definitions.Where(d=>d.Assembly==assembly),References,Calls,diag,Statistics.Minus(before));
            }
            ProjectDiagnostics.Add(diag);
        }
    }

    private sealed class Walker(SemanticIndex index, SemanticModel model) : CSharpSyntaxWalker
    {
        internal readonly HashSet<Ref> Refs = [];
        internal readonly HashSet<Call> Edges = [];
        private string? caller;
        public override void Visit(SyntaxNode? n)
        {
            if (n == null) return;
            var old = caller;
            if (n is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or BaseTypeDeclarationSyntax or DelegateDeclarationSyntax) caller = null;
            else if (DeclNode(n)) caller = index.Id(model.GetDeclaredSymbol(n));
            if (n is SimpleNameSyntax name)
            {
                var info = model.GetSymbolInfo(name);
                if (info.Symbol == null)
                {
                    index.UnresolvedNames++;
                    if (info.CandidateReason == CandidateReason.Ambiguous) index.AmbiguousNames++;
                }
                else if (index.Id(info.Symbol) is {} id) AddReference(id,name.Identifier.SpanStart,"name");
            }
            string? kind = n switch { InvocationExpressionSyntax => "invocation", BaseObjectCreationExpressionSyntax => "construction", ConstructorInitializerSyntax => "constructor-initializer", _ => null };
            if (kind != null)
            {
                var info = model.GetSymbolInfo(n);
                if (info.Symbol is not IMethodSymbol)
                {
                    index.UnresolvedCalls++;
                    if (info.CandidateReason == CandidateReason.Ambiguous) index.AmbiguousCalls++;
                }
                else if (index.Id(info.Symbol) is {} target)
                {
                    var start = n switch
                    {
                        InvocationExpressionSyntax {Expression: MemberAccessExpressionSyntax x} => x.Name.SpanStart,
                        InvocationExpressionSyntax {Expression: MemberBindingExpressionSyntax x} => x.Name.SpanStart,
                        InvocationExpressionSyntax {Expression: var x} => x.SpanStart,
                        ObjectCreationExpressionSyntax x => x.NewKeyword.SpanStart,
                        ImplicitObjectCreationExpressionSyntax x => x.NewKeyword.SpanStart,
                        ConstructorInitializerSyntax x => x.ThisOrBaseKeyword.SpanStart,
                        _ => n.SpanStart
                    };
                    var pos = model.SyntaxTree.GetText().Lines.GetLinePosition(start);
                    // Use the ordinary resolved name reference at method identifiers, not a second hit.
                    if (kind != "invocation") AddReference(target,start,kind);
                    if (caller != null) Edges.Add(new(caller,target,model.SyntaxTree.FilePath,pos.Line+1,pos.Character+1,kind));
                    else index.UnattributedCalls++;
                }
            }
            base.Visit(n);
            caller = old;
        }

        private void AddReference(string id, int start, string kind)
        {
            var pos = model.SyntaxTree.GetText().Lines.GetLinePosition(start);
            Refs.Add(new(id,model.SyntaxTree.FilePath,pos.Line+1,pos.Character+1,kind,caller));
        }
    }
}