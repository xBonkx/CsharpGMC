using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SqlWriteInventory;

public sealed record Evidence(int Line, string Kind, string Name);
public sealed record MethodInventory(string File, string Owner, int Line, string Access,
    string Category, string[] DirectTables, string[] Calls, Evidence[] Evidence);
public sealed record FileDiagnostic(string File, int Line, string Kind);
public sealed record SourceInventory(MethodInventory[] Methods, FileDiagnostic[] Diagnostics);

/// <summary>
/// Conservative syntax inventory, not semantic SQL analysis or a proof of runtime reachability.
/// SQL-like literals and generic execution APIs intentionally remain review candidates.
/// No source values, connection strings or SQL text are included in output.
/// </summary>
public static class Inventory
{
    private static readonly Regex SqlWrite = new(
        @"\b(?:INSERT\s+(?:INTO\s+)?|UPDATE\s+|DELETE\s+(?:FROM\s+)?|MERGE\s+(?:INTO\s+)?|TRUNCATE\s+TABLE\s+)(?<table>(?:\[?dbo\]?\.)?\[?[A-Za-z_][A-Za-z_0-9]*\]?)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex SqlDdl = new(
        @"\b(?:CREATE|ALTER|DROP)\s+(?:TABLE|INDEX|PROCEDURE|TRIGGER|VIEW|DATABASE|SCHEMA)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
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

        void Add(SyntaxNode site, string kind, string name)
        {
            var owner = Owner(site, root);
            if (!groups.TryGetValue(owner, out var evidence)) groups[owner] = evidence = [];
            evidence.Add(new Evidence(Line(site.GetLocation()), kind, name));
        }

        foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var name = CallName(call.Expression);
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
                     "SaveChanges" or "SaveChangesAsync")
                Add(call, "GenericExecutionCandidate", name);
            if (name == "CreateCommand") Add(call, "CommandFactoryCandidate", name);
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
            var matches = SqlWrite.Matches(text);
            if (matches.Count > 0)
            {
                Add(site, "SqlWriteLiteralCandidate", "DML");
                var owner = Owner(site, root);
                if (!tables.TryGetValue(owner, out var direct)) tables[owner] = direct = [];
                foreach (Match match in matches)
                    direct.Add(match.Groups["table"].Value.Replace("[", "").Replace("]", ""));
            }
            // Dynamic identifiers may prevent table extraction; retain an explicit candidate.
            else if (Regex.IsMatch(text, @"\b(?:INSERT\s+INTO|UPDATE|DELETE\s+FROM|MERGE\s+INTO|TRUNCATE\s+TABLE)\s+\?",
                         RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                Add(site, "DynamicSqlWriteCandidate", "DML");
            if (SqlDdl.IsMatch(text)) Add(site, "SchemaLiteralCandidate", "DDL");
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
        return new SourceInventory(methods, diagnostics.OrderBy(d => d.Line).ToArray());
    }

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
