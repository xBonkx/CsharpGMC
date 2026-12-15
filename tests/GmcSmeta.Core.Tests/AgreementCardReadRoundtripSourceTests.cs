namespace GmcSmeta.Core.Tests;

public sealed class AgreementCardReadRoundtripSourceTests
{
    private static string Source(string name, string folder = "GmcSmeta.Core/Db")
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", folder, name)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", folder, name));
    }

    [Fact]
    public void ClosedModalCancelsOnlyOrdinaryScopedCardReads()
    {
        var card = Source("AgreementCardView.xaml.cs", "GmcSmeta.App");
        var closed = card.IndexOf("host.Closed += (_, _) =>", StringComparison.Ordinal);
        var cancel = card.IndexOf("page._ordinaryScopedCardRead?.Cancel();", StringComparison.Ordinal);
        Assert.True(closed >= 0 && cancel > closed);
        Assert.Contains("page._ownedModalClosed = true;", card[closed..cancel]);
        Assert.Contains("if (ordinaryScopedRead && _ownedModalClosed) return false;", card);
        var load = card[card.IndexOf("private async Task<bool> LoadCard", StringComparison.Ordinal)..];
        Assert.True(load.IndexOf("try", StringComparison.Ordinal) < load.IndexOf("Fields.IsEnabled = SaveButton.IsEnabled = false;", StringComparison.Ordinal));
        Assert.Contains("_scopedNonce is not null && validateReadback is null && readScopedCard is null", card);
        Assert.Contains("token: readToken, displayed: _scopedLaunchCursor", card);
        Assert.Contains("if (readToken.IsCancellationRequested || !IsLoaded", card);
        Assert.Contains("catch (OperationCanceledException) when (readToken.IsCancellationRequested)", card);
        Assert.Contains("_ordinaryScopedCardRead = null;", card);
    }

    [Fact]
    public void CardReadsLegalSchemaAndCompanyListOncePerRevisionAttempt()
    {
        var code = Source("SqlServerWorkspace.AgreementCard.cs");
        Assert.Contains("var enabled = SqlServerAgreements.Enabled(conn, tx, token);", code);
        Assert.Contains("enabled ? SqlServerAgreements.ReadEnabled(conn, objectId, tx, token)", code);
        Assert.Contains("var legalCompanies = enabled ? SqlServerAgreements.Companies(conn, tx, token)", code);
        Assert.Contains("legalCompanies.ToDictionary(c => c.Id, c => c.Name)", code);
        Assert.Contains(": Companies(conn, token).ToDictionary(c => c.Id, c => c.Name)", code);
        Assert.Contains("revision == SqlServerDatabase.Revision(conn)", code);
        Assert.Contains("IsAgreementCardDocument(d, objectId, enabled, selected?.Id)", code);
        Assert.DoesNotContain("ReadAgreementDocumentLinks(conn, objectId, selected.Id, tx, token)", code);
        Assert.DoesNotContain("SqlServerAgreements.Read(conn, objectId)", code);
        Assert.Single(code.Split("SqlServerAgreements.Companies(conn, tx, token)").Skip(1));
    }

    [Fact]
    public void CardWriterChecksOnlyOriginalEditableScopeInsideTransaction()
    {
        var card = Source("SqlServerWorkspace.AgreementCard.cs");
        Assert.Contains("if (original is null || legal?.Id == 0)", card);
        Assert.Contains("SqlServerDatabase.LockRevision(conn, tx)", card);
        Assert.True(card.IndexOf("RequireAgreementCardScope(conn, tx", StringComparison.Ordinal) <
            card.IndexOf("UPDATE dbo.objects SET", StringComparison.Ordinal));
        var scope = Source("SqlServerWorkspace.AgreementCardScope.cs");
        Assert.Contains("original.Print.ObjectId != objectId", scope);
        Assert.Contains("original.Revision != expectedRevision", scope);
        Assert.Contains("ReadObject(conn, objectId, tx) != original.Properties", scope);
        Assert.Contains("shared.SiteFull != original.Print.SiteFull", scope);
        Assert.Contains(".SingleOrDefault(a => a.Id == legal.Id) != original.SelectedLegal", scope);
        Assert.Contains("original.LegalCompanies.SingleOrDefault", scope);
        Assert.Contains("ObjectTags(conn, original.Properties.Form, tx)", scope);
    }

    [Fact]
    public void DisplayedLegalDocumentSetIsRecheckedBeforeEditsWithoutChangingCardSelection()
    {
        var card = Source("SqlServerWorkspace.AgreementCard.cs");
        Assert.Contains("ReadObjectDocumentMetadata(conn, objectId, tx, token)", card);
        Assert.Contains("d.LegalIdentity is null", card);
        Assert.Contains("IsAgreementCardDocument(d, objectId, enabled, selected?.Id)", card);
        Assert.Contains("c.agreement_id=a.id", card);
        Assert.Contains("DATALENGTH(CONVERT(nvarchar(max),c.kind))", card);
        var scope = Source("SqlServerWorkspace.AgreementCardScope.cs");
        Assert.Contains("RequireSameAgreementDocuments(original.Documents, ReadAgreementDocumentLinks(conn, objectId, legal.Id, original.Documents.Count, tx)",scope);
        Assert.Contains("!current.SetEquals(displayed.Select(d =>", scope);
    }

    [Fact]
    public void ExistingLegalCardRechecksOwnerAndMembershipAfterAllWritesBeforeCommit()
    {
        var card = Source("SqlServerWorkspace.AgreementCard.cs");
        Assert.Contains("JOIN dbo.objects o ON o.id=a.object_id AND o.archived=0", card);
        Assert.Contains("LEFT JOIN dbo.contracts c ON c.agreement_id=a.id", card);
        Assert.Contains("WHERE a.object_id=@object AND a.id=@legal AND a.archived=0", card);
        Assert.Contains("if (!reader.Read())", card);
        Assert.Contains("if (reader.IsDBNull(0)) continue;", card);
        const string terminal = "RequireSameAgreementDocuments(original.Documents, ReadAgreementDocumentLinks(conn, objectId, existing.Id, original.Documents.Count, tx))";
        var check = card.IndexOf(terminal, StringComparison.Ordinal);
        Assert.True(check > card.IndexOf("BumpRevision(conn, tx);", StringComparison.Ordinal));
        Assert.True(check < card.IndexOf("tx.Commit();", StringComparison.Ordinal));
        Assert.Contains("if (original is not null && legal is { Id: > 0 } existing)", card);
    }

    [Fact]
    public void LegalMembershipReadsAtMostExpectedPlusOneAndRejectsCrossOwnerRows()
    {
        var card = Source("SqlServerWorkspace.AgreementCard.cs");
        Assert.Contains("SELECT TOP (@limit) c.id,c.object_id", card);
        Assert.Contains("SqlDbType.BigInt).Value = (long)expectedCount + 1;", card);
        Assert.Contains("LEFT JOIN dbo.contracts c ON c.agreement_id=a.id ", card);
        Assert.DoesNotContain("c.agreement_id=a.id AND c.object_id=@object", card);
        Assert.Contains("DATALENGTH(CONVERT(nvarchar(max),c.kind))", card);
        Assert.Contains("CONVERT(varbinary(max),CONVERT(nvarchar(max),c.kind))", card);
        Assert.Contains("SqlInteger.ReadInt64(reader, 1) != objectId", card);
    }

    [Fact]
    public void MembershipProofReadsDocumentRoleInTheSameBoundedQuery()
    {
        var card = Source("SqlServerWorkspace.AgreementCard.cs");
        Assert.Contains("SELECT TOP (@limit) c.id,c.object_id,c.kind,c.base_contract_id,c.stage_of", card);
        Assert.Contains("links.Add((SqlInteger.ReadInt64(reader, 0), reader.GetString(2),", card);
        Assert.Contains("reader.IsDBNull(3) ? null : SqlInteger.ReadInt32(reader, 3)", card);
        Assert.Contains("reader.IsDBNull(4) ? null : SqlInteger.ReadInt32(reader, 4)", card);
        var scope = Source("SqlServerWorkspace.AgreementCardScope.cs");
        Assert.Contains("((long)d.Document.Id, d.Document.Kind, d.Document.BaseContractId, d.Document.StageOf)", scope);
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
