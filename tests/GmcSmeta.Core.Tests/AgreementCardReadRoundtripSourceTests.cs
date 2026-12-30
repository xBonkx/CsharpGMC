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
    public void OrdinaryLegalPickerReadsUseAcceptedAndLiveShellFloorBeforeAndAfterSql()
    {
        var shell = Source("MainWindow.AgreementCard.cs", "GmcSmeta.App");
        var card = Source("AgreementCardView.xaml.cs", "GmcSmeta.App");
        Assert.Contains("DocumentFileRouteCurrent(route) && ReferenceEquals(pageAtOpen, PageHost.Content)", shell);
        Assert.Contains("_objects.Any(current => Equals(current, target)) ? ScopedShellCursor : null", shell);
        Assert.Contains("SqlFeedSnapshot.RequireRecoveryBasis(_lastPublishedCardCursor ?? _scopedLaunchCursor, live)", card);
        Assert.Contains("snapshot.ScopedCursor", card);
        Assert.Contains("candidate.IsCompletedContinuationOf(live)", card);
        Assert.Contains("Equals(LegalSelector.SelectedValue, expectedSelection)", card);
        Assert.Contains("if (published && snapshot.ScopedCursor is { } accepted) _lastPublishedCardCursor = accepted;", card);
        var cleanup = card[card.IndexOf("if (!published)", StringComparison.Ordinal)..card.IndexOf("private bool CanEditOwnedSubject", StringComparison.Ordinal)];
        Assert.Contains("Fields.IsEnabled = SaveButton.IsEnabled = false;", cleanup);
        Assert.Contains("if (!bindingStarted && prior?.ScopedCursor is { } priorCursor", cleanup);
        Assert.Contains("(legalId is null || legalId == prior.SelectedLegal?.Id)", cleanup);
        Assert.Contains("Equals(LegalSelector.SelectedValue, prior.SelectedLegal?.Id)", cleanup);
        Assert.Contains("priorCursor.IsCompletedContinuationOf(_scopedShellFloor?.Invoke())", cleanup);
        Assert.DoesNotContain("IsEnabled = true", cleanup);
    }

    [Fact]
    public void ClosedModalCancelsOnlyOrdinaryScopedCardReads()
    {
        var card = Source("AgreementCardView.xaml.cs", "GmcSmeta.App");
        var closed = card.IndexOf("host.Closed += (_, _) =>", StringComparison.Ordinal);
        var cancel = card.IndexOf("page._ordinaryScopedCardRead?.Cancel();", StringComparison.Ordinal);
        Assert.True(closed >= 0 && cancel > closed);
        Assert.Contains("page._ownedModalClosed = true;", card[closed..cancel]);
        Assert.Contains("IsLoaded && !_ownedModalClosed", card);
        Assert.Contains("if (!CardVisitCurrent(visit) || _loadingCard", card);
        var load = card[card.IndexOf("private async Task<bool> LoadCard", StringComparison.Ordinal)..];
        Assert.True(load.IndexOf("try", StringComparison.Ordinal) < load.IndexOf("Fields.IsEnabled = SaveButton.IsEnabled = false;", StringComparison.Ordinal));
        Assert.Contains("_scopedNonce is not null && validateReadback is null && readScopedCard is null", card);
        Assert.Contains("token: readToken, displayed: readFloor", card);
        Assert.Contains("!readToken.IsCancellationRequested && CardVisitCurrent(visit)", card);
        Assert.Contains("catch (OperationCanceledException) when (readToken.IsCancellationRequested)", card);
        Assert.Contains("_ordinaryScopedCardRead = null;", card);
    }


    [Fact]
    public void CardPublicationPinsVisitAcrossAwaitAndReentrantBindingAndKeepsPendingReceipts()
    {
        var card = Source("AgreementCardView.xaml.cs", "GmcSmeta.App");
        Assert.Contains("Unloaded += (_, _) => ++_cardVisit;", card);
        Assert.Contains("_cardVisit == visit", card);
        var load = card[card.IndexOf("private async Task<bool> LoadCard", StringComparison.Ordinal)..
            card.IndexOf("private void SetSelectionOnly", StringComparison.Ordinal)];
        var stages = new[]
        {
            "var visit = _cardVisit;",
            "if (!CardVisitCurrent(visit)",
            "bool Current()",
            "Fields.IsEnabled = SaveButton.IsEnabled = false;",
            "if (!Current()) return false;",
            "await SqlServerWorkspace.ReadAgreementCardOwnedSchema32Async",
            "if (!Current()) return false;",
            "validateReadback?.Invoke(snapshot);",
            "if (!Current()) return false;",
            "_snapshot = snapshot;",
            "SourceGrid.ItemsSource = snapshot.Documents;",
            "if (!Current()) return false;",
            "TagBox.SelectedValue = p.Form;",
            "if (!Current()) return false;",
            "InitializeLegal(snapshot);",
            "if (!Current()) return false;",
            "SetSelectionOnly(snapshot.RequiresLegalSelection);",
            "if (!Current()) return false;",
            "Fields.IsEnabled = true;",
            "if (!Current()) return false;",
            "SaveButton.IsEnabled = CanSaveCard(snapshot);",
            "if (!Current()) return false;",
            "published = Current();",
            "if (!published)",
            "_snapshot = null;",
            "_ownedLegalCreateBasis = null;",
            "Fields.IsEnabled = SaveButton.IsEnabled = false;",
            "_loadingCard = false;"
        };
        var next = 0;
        foreach (var stage in stages)
        {
            var found = load.IndexOf(stage, next, StringComparison.Ordinal);
            Assert.True(found >= 0, stage);
            next = found + stage.Length;
        }
        Assert.DoesNotContain("ClearPendingPdf", load);
        Assert.DoesNotContain("_ownedLegalCreatePending = null", load);
        Assert.DoesNotContain("_pendingPdfResult = null", load);
    }

    [Fact]
    public void BothLegalCardRowActionsUseCurrentReferenceAndExactLegalMembership()
    {
        var card = Source("AgreementCardView.xaml.cs", "GmcSmeta.App");
        var guard = card[card.IndexOf("private bool IsCurrentCardDocument", StringComparison.Ordinal)..
            card.IndexOf("private void EditDocument_Click", StringComparison.Ordinal)];
        Assert.Contains("!snapshot.RequiresLegalSelection", guard);
        Assert.Contains("snapshot.Documents.Any(document => ReferenceEquals(document, source))", guard);
        Assert.Contains("SqlServerWorkspace.IsAgreementCardDocument(source.Document, _objectId, snapshot.LegalEnabled, snapshot.SelectedLegal?.Id)", guard);
        Assert.Contains("!snapshot.LegalEnabled || Equals(LegalSelector.SelectedValue, snapshot.SelectedLegal?.Id)", guard);
        var legacy = card[card.IndexOf("private void EditDocument_Click", StringComparison.Ordinal)..
            card.IndexOf("private void EditOwnedApplication_Click", StringComparison.Ordinal)];
        Assert.Contains("!LegacyCardCurrent() || _saving || _loadingCard", legacy);
        Assert.Contains("CanEdit: true", legacy);
        Assert.Contains("!IsCurrentCardDocument(snapshot, source)", legacy);
        Assert.Contains("HasUnsavedChanges()", legacy);
        Assert.Contains("EditDocumentRequested?.Invoke(source.Document)", legacy);
        var scoped = card[card.IndexOf("private void EditOwnedApplication_Click", StringComparison.Ordinal)..
            card.IndexOf("private void Back_Click", StringComparison.Ordinal)];
        Assert.Contains("CanEditOwnedApplication: true", scoped);
        Assert.Contains("!IsCurrentCardDocument(snapshot, source)", scoped);
        Assert.Contains("HasPendingOwnedCardOutcome", scoped);
        Assert.Contains("shown.IsCompletedContinuationOf(floor)", scoped);
        Assert.Contains("HasUnsavedOwnedSubject(snapshot)", scoped);
    }

    [Fact]
    public void LegacyCardDoesNotPublishSaveOrFolderFromAnEarlierVisit()
    {
        var card = Source("AgreementCardView.xaml.cs", "GmcSmeta.App");
        var save = card[card.IndexOf("private async void Save_Click", StringComparison.Ordinal)..
            card.IndexOf("private bool HasUnsavedChanges", StringComparison.Ordinal)];
        Assert.Contains("var visit = _cardVisit;", save);
        Assert.Contains("!CardVisitCurrent(visit) || !ReferenceEquals(snapshot, _snapshot)", save);
        var selection = card[card.IndexOf("private bool LegacyCardSelectionCurrent(", StringComparison.Ordinal)..
            card.IndexOf("private bool CanEditOwnedSubject(", StringComparison.Ordinal)];
        Assert.Contains("!snapshot.LegalEnabled || Equals(LegalSelector.SelectedValue, snapshot.SelectedLegal?.Id)", selection);
        Assert.Contains("(_scopedNonce is not null || LegacyCardSelectionCurrent(snapshot)) &&", selection);
        var beforeRead = save.IndexOf("if (!LegacyCardSelectionCurrent(snapshot))", StringComparison.Ordinal);
        var read = save.IndexOf("var properties = ReadProperties();", StringComparison.Ordinal);
        var disable = save.IndexOf("Fields.IsEnabled = SaveButton.IsEnabled = false;", StringComparison.Ordinal);
        var afterDisable = save.IndexOf("if (!LegacyCardSelectionCurrent(snapshot))", beforeRead + 1, StringComparison.Ordinal);
        var dispatch = save.IndexOf("savedLegalId = await Task.Run", StringComparison.Ordinal);
        Assert.True(beforeRead >= 0 && read > beforeRead && disable > read && afterDisable > disable && dispatch > afterDisable);
        Assert.Contains("Выбор договора изменился", save[beforeRead..read]);
        Assert.Contains("Выбор договора изменился", save[afterDisable..dispatch]);
        Assert.Contains("if (!CardVisitCurrent(visit)) return;\n        if (await LoadCard(savedLegalId))", save.Replace("\r\n", "\n"));
        Assert.Contains("if (CardVisitCurrent(visit)) Saved?.Invoke();", save);
        Assert.Contains("dialog.ShowDialog(Window.GetWindow(this)) == true && CardVisitCurrent(visit)", card);
        Assert.Contains("ReferenceEquals(snapshot, _snapshot) && !_saving && !_loadingCard", card);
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
        Assert.Contains("WHERE a.object_id=@id AND a.archived=0",code);
        Assert.Contains("(agreementId.HasValue ? \" AND a.id=@agreement\" : \"\") + \" ORDER BY a.id\"",code);
        Assert.Contains("if (agreementId is long legalId) cmd.Parameters.Add(\"@agreement\", SqlDbType.BigInt).Value = legalId;",code);
        Assert.Contains("cmd.Parameters.Add(\"@id\", SqlDbType.BigInt).Value = objectId;", code);
        Assert.Contains("SqlReadCancellation.Register(cmd, token)", code);
    }
}
