namespace GmcSmeta.Core.Tests;

public sealed class AgreementCardReadRoundtripSourceTests
{
    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", name)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", name));
    }

    [Fact]
    public void CardReadsLegalSchemaAndCompanyListOncePerRevisionAttempt()
    {
        var code = Source("SqlServerWorkspace.AgreementCard.cs");
        Assert.Contains("var enabled = SqlServerAgreements.Enabled(conn);", code);
        Assert.Contains("enabled ? SqlServerAgreements.ReadEnabled(conn, objectId)", code);
        Assert.Contains("var legalCompanies = enabled ? SqlServerAgreements.Companies(conn)", code);
        Assert.Contains("legalCompanies.ToDictionary(c => c.Id, c => c.Name)", code);
        Assert.Contains(": Companies(conn).ToDictionary(c => c.Id, c => c.Name)", code);
        Assert.Contains("revision == SqlServerDatabase.Revision(conn)", code);
        Assert.Contains("ReadAgreementDocumentIds(conn, objectId, selected.Id)", code);
        Assert.DoesNotContain("SqlServerAgreements.Read(conn, objectId)", code);
        Assert.Single(code.Split("SqlServerAgreements.Companies(conn)").Skip(1));
    }

    [Fact]
    public void PublicReadRetainsSchemaGuardAndEnabledReadRetainsObjectScope()
    {
        var code = Source("SqlServerAgreements.cs");
        Assert.Contains("if (!Enabled(conn, tx, token)) return Array.Empty<Values>();", code);
        Assert.Contains("return ReadEnabled(conn, objectId, tx, token);", code);
        Assert.Contains("internal static IReadOnlyList<Values> ReadEnabled", code);
        Assert.Contains("WHERE a.object_id=@id AND a.archived=0 ORDER BY a.id", code);
        Assert.Contains("cmd.Parameters.Add(\"@id\", SqlDbType.BigInt).Value = objectId;", code);
        Assert.Contains("SqlReadCancellation.Register(cmd, token)", code);
    }
}
