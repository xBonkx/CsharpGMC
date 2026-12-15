using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SqlWriteInventory;

public sealed record Evidence(int Line, string Kind, string Name);
public sealed record MethodInventory(string File, string Owner, int Line, string Access,
    string Category, string[] DirectTables, string[] Calls, Evidence[] Evidence);
public sealed record FileDiagnostic(string File, int Line, string Kind);
public sealed record CallSite(int Line, string? Receiver, string Name);
public sealed record CallOwner(string File, string Owner, int Line, string TypeKey, string TypeName,
    string Name, bool IsStatic, CallSite[] Calls);
public sealed record TransitiveCallCandidate(string File, string Owner, int Line, int CallLine,
    string? Receiver, string Name, string TargetFile, string TargetOwner, int TargetLine, bool Ambiguous);
public sealed record SourceInventory(MethodInventory[] Methods, FileDiagnostic[] Diagnostics, CallOwner[] CallOwners);

/// <summary>
/// Conservative syntax inventory, not semantic SQL analysis or a proof of runtime reachability.
/// SQL-like literals and generic execution APIs intentionally remain review candidates.
/// No source values, connection strings or SQL text are included in output.
/// </summary>
public static class Inventory
{
    private const RegexOptions SqlOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Identifier = @"(?:\[[#@]?[A-Za-z_][A-Za-z_0-9]*\]|[#@]?[A-Za-z_][A-Za-z_0-9]*)";
    private const string Target = @"(?!(?:INTO|FROM|SET)\b)(?<table>(?:" + Identifier + @"\s*\.\s*){0,3}" + Identifier + @")(?![A-Za-z_0-9]|\s*\.)";
    private const string DmlVerb = @"\b(?:INSERT\s+(?:INTO\s+)?|UPDATE\s+|DELETE\s+(?:FROM\s+)?|MERGE\s+(?:INTO\s+)?|TRUNCATE\s+TABLE\s+|BULK\s+INSERT\s+)";
    private static readonly Regex SqlWrite = new(DmlVerb + Target, SqlOptions);
    private static readonly Regex SqlInto = new(@"\b(?:SELECT|OUTPUT)\b[^;]*?\bINTO\s+" + Target, SqlOptions);
    private static readonly Regex DynamicWrite = new(
        DmlVerb + @"(?:" + Identifier + @"\s*\.\s*){0,3}\s*\?|\b(?:SELECT|OUTPUT)\b[^;]*?\bINTO\s+(?:" + Identifier + @"\s*\.\s*){0,3}\s*\?",
        SqlOptions);
    private static readonly Regex SqlDdl = new(
        @"\b(?:(?:CREATE(?:\s+OR\s+ALTER)?|ALTER|DROP)\s+(?:TABLE|INDEX|PROC(?:EDURE)?|TRIGGER|VIEW|DATABASE|SCHEMA|FUNCTION|SEQUENCE|SYNONYM|USER|ROLE)|(?:ENABLE|DISABLE)\s+TRIGGER)\b",
        SqlOptions);
    private static readonly Regex SqlExecution = new(
        @"\bEXEC(?:UTE)?(?:\s*\(|\s+[@\[\w])|\bsp_executesql\b|\b(?:GRANT|DENY|REVOKE)\s+\w+",
        SqlOptions);
    private static readonly Regex RawRevisionLock = new(
        @"\bmeta\b[\s\S]*\bUPDLOCK\b[\s\S]*\brev\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static SourceInventory Analyze(string file, string source)
    {
        var tree = CSharpSyntaxTree.ParseText(source, path: file);
        var root = tree.GetRoot();
        var diagnostics = tree.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => new FileDiagnostic(file, Line(d.Location), d.Id)).ToList();
        // Default preprocessing cannot establish the set of supported build configurations.
        diagnostics.AddRange(root.DescendantTrivia(descendIntoTrivia: true)
            .Where(t => t.IsKind(SyntaxKind.DisabledTextTrivia))
            .Select(t => new FileDiagnostic(file, Line(t.GetLocation()), "DisabledPreprocessorText")));
        var groups = new Dictionary<SyntaxNode, List<Evidence>>();
        var tables = new Dictionary<SyntaxNode, HashSet<string>>();
        var callOwners = new Dictionary<MethodDeclarationSyntax, List<CallSite>>();

        void Add(SyntaxNode site, string kind, string name)
        {
            var owner = Owner(site, root);
            if (!groups.TryGetValue(owner, out var evidence)) groups[owner] = evidence = [];
            evidence.Add(new Evidence(Line(site.GetLocation()), kind, name));
        }

        foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var name = CallName(call.Expression);
            // Keep syntactic method-to-method candidates even when the caller owns no SQL.
            // A receiver identifier is not proof of a type: the graph below is review-only.
            if (Owner(call, root) is MethodDeclarationSyntax caller)
            {
                CallSite? site = call.Expression switch
                {
                    SimpleNameSyntax simple => new(Line(call.GetLocation()), null, simple.Identifier.ValueText),
                    MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } member =>
                        new(Line(call.GetLocation()), null, member.Name.Identifier.ValueText),
                    MemberAccessExpressionSyntax member when CandidateReceiver(member.Expression) is { } receiver =>
                        new(Line(call.GetLocation()), receiver, member.Name.Identifier.ValueText),
                    _ => null
                };
                if (site is not null)
                {
                    if (!callOwners.TryGetValue(caller, out var sites)) callOwners[caller] = sites = [];
                    sites.Add(site);
                }
            }
            if (name.StartsWith("ExecuteNonQuery", StringComparison.Ordinal))
                Add(call, "ExecuteNonQuery", name);
            else if (name.StartsWith("ExecuteScalar", StringComparison.Ordinal) ||
                     name.StartsWith("ExecuteReader", StringComparison.Ordinal))
                Add(call, "ExecuteScalarOrReader", name);
            else if (name.StartsWith("WriteToServer", StringComparison.Ordinal))
                Add(call, "BulkWrite", name);
            else if (name.StartsWith("BeginTransaction", StringComparison.Ordinal))
                Add(call, "BeginTransaction", name);
            else if (name is "LockRevision" or "BumpRevision" or "BumpPositionRevision")
                Add(call, "RevisionHelper", name);
            else if (name is "Execute" or "ExecuteAsync" or "ExecuteSqlRaw" or "ExecuteSqlRawAsync" or
                     "ExecuteUpdate" or "ExecuteUpdateAsync" or "ExecuteDelete" or "ExecuteDeleteAsync" or
                     "ExecuteSql" or "ExecuteSqlAsync" or "ExecuteSqlInterpolated" or "ExecuteSqlInterpolatedAsync" or
                     "ExecuteSqlCommand" or "ExecuteSqlCommandAsync" or "SaveChanges" or "SaveChangesAsync")
                Add(call, "GenericExecutionCandidate", name);
            if (name == "CreateCommand") Add(call, "CommandFactoryCandidate", name);
            // External CLI uses these source-reviewed static Core calls without owning SQL.
            // Retain the owner even when it has no other evidence (e.g. RestoreOnly).
            if (ReviewedCliWriterCall(file, call.Expression) is { } delegated)
                Add(call, "ReviewedCliWriterCall", delegated);
        }
        foreach (var creation in root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>())
        {
            var name = creation.Type.ToString().Split('.').Last();
            if (name is "SqlCommand" or "SqlBulkCopy") Add(creation, "CommandConstruction", name);
        }
        foreach (var assignment in root.DescendantNodes().OfType<AssignmentExpressionSyntax>())
            if (assignment.Left is MemberAccessExpressionSyntax member &&
                member.Name.Identifier.ValueText == "CommandText")
                Add(assignment, "CommandTextAssignment", "CommandText");

        foreach (var literal in root.DescendantNodes().OfType<LiteralExpressionSyntax>()
                     .Where(l => l.IsKind(SyntaxKind.StringLiteralExpression)))
            InspectSql(literal, literal.Token.ValueText);
        foreach (var interpolated in root.DescendantNodes().OfType<InterpolatedStringExpressionSyntax>())
        {
            // A sentinel prevents inventing a table name across a dynamic SQL identifier.
            var text = string.Concat(interpolated.Contents.Select(c =>
                c is InterpolatedStringTextSyntax t ? t.TextToken.ValueText : " ? "));
            InspectSql(interpolated, text);
        }

        void InspectSql(SyntaxNode site, string text)
        {
            var matches = SqlWrite.Matches(text).Cast<Match>().Concat(SqlInto.Matches(text).Cast<Match>()).ToArray();
            if (matches.Length > 0)
            {
                Add(site, "SqlWriteLiteralCandidate", "DML");
                var owner = Owner(site, root);
                if (!tables.TryGetValue(owner, out var direct)) tables[owner] = direct = [];
                foreach (Match match in matches)
                    direct.Add(Regex.Replace(match.Groups["table"].Value.Replace("[", "").Replace("]", ""), @"\s+", ""));
            }
            // A batch can contain both static and dynamic targets; do not hide the latter.
            if (DynamicWrite.IsMatch(text)) Add(site, "DynamicSqlWriteCandidate", "DML");
            if (SqlDdl.IsMatch(text)) Add(site, "SchemaLiteralCandidate", "DDL");
            if (SqlExecution.IsMatch(text)) Add(site, "SqlExecutionCandidate", "EXEC/permissions");
            if (RawRevisionLock.IsMatch(text)) Add(site, "RawRevisionLockCandidate", "meta.rev");
        }

        var methods = groups.Select(pair =>
        {
            var owner = pair.Key;
            var calls = owner.DescendantNodes().OfType<InvocationExpressionSyntax>()
                .Where(n => Owner(n, root) == owner)
                .Select(n => CallName(n.Expression)).Distinct().Order(StringComparer.Ordinal).ToArray();
            return new MethodInventory(file, OwnerName(owner), Line(owner.GetLocation()), Access(owner),
                Category(file), tables.GetValueOrDefault(owner)?.Order(StringComparer.Ordinal).ToArray() ?? [],
                calls, pair.Value.Distinct().OrderBy(e => e.Line).ThenBy(e => e.Kind, StringComparer.Ordinal).ToArray());
        }).OrderBy(m => m.Line).ToArray();
        // Include leaf declarations too, so direct writer seeds can be matched across files.
        var owners = root.DescendantNodes().OfType<MethodDeclarationSyntax>().Select(method =>
        {
            var types = method.Ancestors().OfType<BaseTypeDeclarationSyntax>().Reverse().ToArray();
            var namespaces = method.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse().Select(n => n.Name.ToString());
            return new CallOwner(file, OwnerName(method), Line(method.GetLocation()),
                string.Join(".", namespaces) + "/" + string.Join("/", types.Select(t => t.Identifier.ValueText)),
                types.LastOrDefault()?.Identifier.ValueText ?? "", method.Identifier.ValueText,
                method.Modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword)),
                callOwners.GetValueOrDefault(method)?.Distinct().ToArray() ?? []);
        }).ToArray();
        return new SourceInventory(methods, diagnostics.OrderBy(d => d.Line).ToArray(), owners);
    }

    // Bind only the reviewed Core helper, with caller-supplied build reference metadata.
    // The target is a method declaration, not evidence that a command ran or changed rows.
    internal sealed record PeopleBulkTableArgument(string File, string Owner, int CallLine,
        string TargetFile, int TargetLine, string TableArgument);

    internal static TransitiveCallCandidate[] FindCoreHelperCandidates(
        IEnumerable<(string File, string Text)> sources, IEnumerable<MetadataReference> references,
        List<PeopleBulkTableArgument>? peopleBulkArguments = null)
    {
        const string helperFile = "src/GmcSmeta.Core/Db/SqlDmlCount.cs";
        const string peopleFile = "src/GmcSmeta.Core/Db/SqlServerPeopleAccess.cs";
        var trees = sources.Select(x => CSharpSyntaxTree.ParseText(x.Text, path: x.File)).ToArray();
        if (!trees.Any(t => t.FilePath == helperFile || peopleBulkArguments is not null && t.FilePath == peopleFile)) return [];
        var compilation = CSharpCompilation.Create("GmcSmeta.Core", trees.Append(CSharpSyntaxTree.ParseText(
            "global using System; global using System.IO; global using System.Linq; " +
            "global using System.Collections.Generic; global using System.Net.Http; " +
            "global using System.Threading; global using System.Threading.Tasks;")), references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var helper = compilation.GetTypeByMetadataName("GmcSmeta.Core.Db.SqlDmlCount");
        var people = peopleBulkArguments is null ? null :
            compilation.GetTypeByMetadataName("GmcSmeta.Core.Db.SqlServerPeopleAccess");

        var candidates = new List<TransitiveCallCandidate>();
        foreach (var tree in trees)
        {
            var root = tree.GetRoot();
            var model = compilation.GetSemanticModel(tree);
            foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                var name = CallName(call.Expression);
                if (name is not ("Execute" or "ExecuteBatch") &&
                    !(name == "Bulk" && people is not null && tree.FilePath == peopleFile))
                    continue;
                if (Owner(call, root) is not (MethodDeclarationSyntax or LocalFunctionStatementSyntax) ||
                    model.GetOperation(call) is not Microsoft.CodeAnalysis.Operations.IInvocationOperation invocation ||
                    model.GetSymbolInfo(call).Symbol is not IMethodSymbol { IsStatic: true } target ||
                    target.Parameters.Any(x => x.Type.TypeKind == TypeKind.Error) ||
                    target.DeclaringSyntaxReferences.Length != 1 ||
                    target.DeclaringSyntaxReferences[0].GetSyntax() is not MethodDeclarationSyntax callee ||
                    callee.SyntaxTree.FilePath is not (helperFile or peopleFile))
                    continue;

                var caller = Owner(call, root);
                if (name == "Bulk")
                {
                    // Report only the call-site argument of the manually reviewed PeopleAccess
                    // overload, not a general destination/dataflow or execution claim.
                    if (callee.SyntaxTree.FilePath == peopleFile &&
                        SymbolEqualityComparer.Default.Equals(target.ContainingType, people) &&
                        target.DeclaredAccessibility == Accessibility.Private &&
                        target.Parameters.Length == 4 &&
                        target.Parameters[0].Type.ToDisplayString() == "Microsoft.Data.SqlClient.SqlConnection" &&
                        target.Parameters[0].Type.ContainingAssembly.Name == "Microsoft.Data.SqlClient" &&
                        target.Parameters[1].Type.ToDisplayString() == "Microsoft.Data.SqlClient.SqlTransaction" &&
                        target.Parameters[2].Type.SpecialType == SpecialType.System_String &&
                        target.Parameters[3].Type.ToDisplayString() == "System.Data.DataTable" &&
                        invocation.Arguments.SingleOrDefault(a => a.Parameter is { Ordinal: 2, Name: "table" })
                            ?.Value.ConstantValue is { HasValue: true, Value: string table } &&
                        table is "dbo.people" or "dbo.cars")
                        peopleBulkArguments!.Add(new(tree.FilePath, OwnerName(caller),
                            Line(call.GetLocation()), peopleFile, Line(callee.GetLocation()), table));
                    continue;
                }
                if (callee.SyntaxTree.FilePath != helperFile ||
                    !SymbolEqualityComparer.Default.Equals(target.ContainingType, helper)) continue;
                var receiver = call.Expression is MemberAccessExpressionSyntax member
                    ? CandidateReceiver(member.Expression) : null;
                candidates.Add(new(tree.FilePath, OwnerName(caller), Line(caller.GetLocation()),
                    Line(call.GetLocation()), receiver, name, helperFile, OwnerName(callee),
                    Line(callee.GetLocation()), false));
            }
        }
        return candidates.Distinct().OrderBy(c => c.File, StringComparer.Ordinal).ThenBy(c => c.CallLine).ToArray();
    }

    // Reverse reachability over syntactic candidates, not a semantic graph. Preserve the
    // authoritative direct evidence/CSV: this separate list also finds owners absent from it.
    public static TransitiveCallCandidate[] FindTransitiveCandidates(
        IEnumerable<MethodInventory> direct, IEnumerable<CallOwner> declarations,
        IEnumerable<TransitiveCallCandidate>? resolvedCoreHelpers = null)
    {
        var owners = declarations.OrderBy(o => o.File, StringComparer.Ordinal).ThenBy(o => o.Line).ToArray();
        var seeds = direct.Where(m => m.Evidence.Any(e => e.Kind is "ExecuteNonQuery" or "BulkWrite" or
            "SqlWriteLiteralCandidate" or "DynamicSqlWriteCandidate" or "SchemaLiteralCandidate" or
            "SqlExecutionCandidate" or "ReviewedCliWriterCall"))
            .Select(m => (m.File, m.Owner, m.Line)).ToHashSet();
        if (resolvedCoreHelpers is not null)
            seeds.UnionWith(resolvedCoreHelpers.Select(x => (x.File, x.Owner, x.Line)));
        var sameType = owners.Select((o, i) => (o, i)).ToLookup(x => (x.o.TypeKey, x.o.Name), x => x.i);
        var staticType = owners.Select((o, i) => (o, i)).Where(x => x.o.IsStatic)
            .ToLookup(x => (x.o.TypeName, x.o.Name), x => x.i);
        var qualifiedStaticType = owners.Select((o, i) => (o, i)).Where(x => x.o.IsStatic)
            .ToLookup(x => (x.o.TypeKey.Replace('/', '.').TrimStart('.'), x.o.Name), x => x.i);
        var reverse = new Dictionary<int, List<(int Caller, CallSite Site, bool Ambiguous)>>();
        for (var i = 0; i < owners.Length; i++)
        {
            var caller = owners[i];
            foreach (var call in caller.Calls)
            {
                // Generic names are deliberately not inferred as writer sinks.
                if (call.Name is "Execute" or "Add" or "Register") continue;
                var targets = (call.Receiver is null
                    ? sameType[(caller.TypeKey, call.Name)]
                    : call.Receiver.StartsWith("global::", StringComparison.Ordinal)
                        ? qualifiedStaticType[(call.Receiver["global::".Length..], call.Name)]
                        : call.Receiver.Contains('.')
                            ? qualifiedStaticType[(call.Receiver, call.Name)]
                            : staticType[(call.Receiver, call.Name)]).ToArray();
                foreach (var target in targets)
                {
                    if (!reverse.TryGetValue(target, out var edges)) reverse[target] = edges = [];
                    edges.Add((i, call, targets.Length > 1));
                }
            }
        }
        var reached = new HashSet<int>();
        var pending = new Queue<int>();
        for (var i = 0; i < owners.Length; i++)
            if (seeds.Contains((owners[i].File, owners[i].Owner, owners[i].Line)))
            {
                reached.Add(i);
                pending.Enqueue(i);
            }
        var candidates = new List<TransitiveCallCandidate>();
        while (pending.TryDequeue(out var target))
        {
            if (!reverse.TryGetValue(target, out var edges)) continue;
            foreach (var edge in edges)
            {
                if (!reached.Add(edge.Caller)) continue;
                pending.Enqueue(edge.Caller);
                var caller = owners[edge.Caller];
                var callee = owners[target];
                candidates.Add(new(caller.File, caller.Owner, caller.Line, edge.Site.Line,
                    edge.Site.Receiver, edge.Site.Name, callee.File, callee.Owner, callee.Line, edge.Ambiguous));
            }
        }
        return candidates.OrderBy(c => c.File, StringComparer.Ordinal).ThenBy(c => c.Line).ToArray();
    }

    // Keep dotted receivers only as exact declared type-path candidates. Never fall
    // back to the last identifier (e.g. another namespace or an instance property).
    private static string? CandidateReceiver(ExpressionSyntax receiver) => receiver switch
    {
        SimpleNameSyntax name => name.Identifier.ValueText,
        AliasQualifiedNameSyntax alias when alias.Alias.Identifier.Text == "global" =>
            "global::" + alias.Name.Identifier.ValueText,
        MemberAccessExpressionSyntax member when member.IsKind(SyntaxKind.SimpleMemberAccessExpression) &&
            CandidateReceiver(member.Expression) is { } prefix => prefix + "." + member.Name.Identifier.ValueText,
        _ => null
    };

    internal static bool IsScriptCandidate(string line) =>
        SqlWrite.IsMatch(line) || SqlInto.IsMatch(line) || SqlDdl.IsMatch(line) || SqlExecution.IsMatch(line) ||
        Regex.IsMatch(line, @"\b(?:sqlcmd|Invoke-Sqlcmd|Invoke-DbaQuery|ExecuteNonQuery|SqlBulkCopy|WriteToServer|pyodbc|pymssql|bcp|sqlpackage)\b", SqlOptions);

    private static SyntaxNode Owner(SyntaxNode node, SyntaxNode root) =>
        node.Ancestors().FirstOrDefault(n => n is BaseMethodDeclarationSyntax or
            LocalFunctionStatementSyntax or AccessorDeclarationSyntax or PropertyDeclarationSyntax or
            FieldDeclarationSyntax or GlobalStatementSyntax) ?? root;

    private static string OwnerName(SyntaxNode node)
    {
        var types = node.Ancestors().OfType<BaseTypeDeclarationSyntax>()
            .Reverse().Select(t => t.Identifier.ValueText);
        var member = node switch
        {
            MethodDeclarationSyntax m => m.Identifier.ValueText + m.ParameterList,
            ConstructorDeclarationSyntax c => c.Identifier.ValueText + c.ParameterList,
            LocalFunctionStatementSyntax l => "local:" + l.Identifier.ValueText + l.ParameterList,
            AccessorDeclarationSyntax a => "accessor:" + a.Keyword.ValueText,
            PropertyDeclarationSyntax p => "property:" + p.Identifier.ValueText,
            FieldDeclarationSyntax f => "field:" + string.Join(",", f.Declaration.Variables.Select(v => v.Identifier.ValueText)),
            GlobalStatementSyntax => "<top-level>",
            _ => "<unattributed>"
        };
        // Parameter defaults/attributes could contain source values: output only parameter types/names.
        if (node is BaseMethodDeclarationSyntax method)
            member = (node is MethodDeclarationSyntax m ? m.Identifier.ValueText :
                node is ConstructorDeclarationSyntax c ? c.Identifier.ValueText : node.Kind().ToString()) +
                "(" + string.Join(",", method.ParameterList.Parameters.Select(p => $"{p.Type} {p.Identifier.ValueText}")) + ")";
        if (node is LocalFunctionStatementSyntax local)
            member = "local:" + local.Identifier.ValueText + "(" +
                string.Join(",", local.ParameterList.Parameters.Select(p => $"{p.Type} {p.Identifier.ValueText}")) + ")";
        return string.Join("/", types.Append(member));
    }

    private static string Access(SyntaxNode node) => node switch
    {
        BaseMethodDeclarationSyntax m => string.Join(" ", m.Modifiers.Select(t => t.ValueText)),
        LocalFunctionStatementSyntax => "local",
        _ => "review"
    };

    private static string? ReviewedCliWriterCall(string file, ExpressionSyntax expression)
    {
        if (file is not ("src/GmcSmeta.Cli/SqlLive.cs" or "src/GmcSmeta.Cli/Bench.cs") ||
            expression is not MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax receiver } member)
            return null;

        var type = receiver.Identifier.ValueText;
        var method = member.Name.Identifier.ValueText;
        // Exact qualified names from the reviewed CLI source. This is intentionally not
        // a generic name-based cross-type inference or a semantic call graph.
        return (type, method) switch
        {
            ("SqlServerActs", "SaveContractDiscount" or "Create" or "SaveDiscount" or "SaveSections" or "ToggleSigned" or "Delete")
                or ("SqlServerUndo", "Apply")
                or ("SqlServerWorkspace", "DeleteContract" or "DeleteObject")
                or ("SqlServerTrash", "Restore")
                or ("SqlServerDatabase", "SaveCell" or "AddPosition" or "AddSection")
                => type + "." + method,
            _ => null
        };
    }

    private static string CallName(ExpressionSyntax expression) => expression switch
    {
        MemberAccessExpressionSyntax m => m.Name.Identifier.ValueText,
        MemberBindingExpressionSyntax m => m.Name.Identifier.ValueText,
        IdentifierNameSyntax i => i.Identifier.ValueText,
        GenericNameSyntax g => g.Identifier.ValueText,
        _ => "<dynamic>"
    };

    private static int Line(Location location) => location.GetLineSpan().StartLinePosition.Line + 1;

    private static string Category(string file)
    {
        if (file.StartsWith("tools/", StringComparison.Ordinal)) return "tool-review";
        if (file.StartsWith("src/GmcSmeta.Cli/", StringComparison.Ordinal)) return "cli-review";
        if (file.Contains("/SqlServerSchema", StringComparison.Ordinal) ||
            file.Contains("/SqlServerMigration", StringComparison.Ordinal)) return "schema-review";
        if (file.Contains("Pto", StringComparison.Ordinal) || file.Contains("Passport", StringComparison.Ordinal) ||
            file.Contains("Metal", StringComparison.Ordinal)) return "deferred-name-hint-review";
        return "application-review";
    }
}
