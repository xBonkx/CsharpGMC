using Microsoft.CodeAnalysis;

namespace GmcSmeta.DevIndex;

internal sealed record Relation(string Kind,string SourceId,string TargetId,string File,int Line,int Column);

internal sealed partial class SemanticIndex
{
    internal List<Relation> Relations { get; } = [];
    internal int UnresolvedInterfaceMembers;
    private readonly Dictionary<string,ISymbol> declared = new(StringComparer.Ordinal);

    private void BuildRelations()
    {
        // IDs are known for BOTH projects before we resolve any edges, including App -> Core.
        var locations = Definitions.OrderBy(d => d.File,StringComparer.Ordinal).ThenBy(d => d.Line).ThenBy(d => d.Column)
            .GroupBy(d => d.Id,StringComparer.Ordinal).ToDictionary(g => g.Key,g => g.First(),StringComparer.Ordinal);
        var edges = new HashSet<Relation>();
        void Add(string kind, ISymbol? source, ISymbol? target)
        {
            if (Id(source) is not {} from || Id(target) is not {} to || from == to) return;
            var location = locations[from];
            edges.Add(new(kind,from,to,location.File,location.Line,location.Column));
        }

        foreach (var symbol in declared.Values)
        {
            switch (symbol)
            {
                case INamedTypeSymbol type:
                    Add("inherits",type,type.BaseType);
                    foreach (var iface in type.Interfaces)
                        Add(type.TypeKind == TypeKind.Interface ? "inherits" : "implements",type,iface);
                    if (type.TypeKind is not (TypeKind.Class or TypeKind.Struct)) break;
                    foreach (var iface in type.AllInterfaces)
                    {
                        if (Id(iface) is null) continue;
                        foreach (var member in iface.GetMembers())
                        {
                            if (member is not (IMethodSymbol or IPropertySymbol or IEventSymbol) || Id(member) is null) continue;
                            // Roslyn resolves implicit/explicit, generic, inherited and reimplemented contracts.
                            // No matching by text, member name or signature guesses.
                            var implementation = type.FindImplementationForInterfaceMember(member);
                            if (implementation is null) { UnresolvedInterfaceMembers++; continue; }
                            if (implementation.ContainingType?.TypeKind != TypeKind.Interface)
                                Add("implements",implementation,member);
                        }
                    }
                    break;
                case IMethodSymbol method:
                    Add("overrides",method,method.OverriddenMethod);
                    break;
                case IPropertySymbol property:
                    Add("overrides",property,property.OverriddenProperty);
                    break;
                case IEventSymbol @event:
                    Add("overrides",@event,@event.OverriddenEvent);
                    break;
            }
        }
        Relations.AddRange(edges.OrderBy(x => x.Kind,StringComparer.Ordinal).ThenBy(x => x.SourceId,StringComparer.Ordinal).ThenBy(x => x.TargetId,StringComparer.Ordinal));
    }
}