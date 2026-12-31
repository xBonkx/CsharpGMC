namespace GmcSmeta.Core.Tests;

public sealed class DocumentMenuMutationSourceTests
{
    private static string Source(string project, string path)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", project, path)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", project, path));
    }

    [Fact]
    public void DocumentMutationUsesConfirmedMetadataAndPendingEditGuard()
    {
        var helper = Source("GmcSmeta.App", "MainWindow.DocumentMutation.cs");
        Assert.Contains("Workspace.ReadDocumentMetadata(_serverConn, expected.Id)", helper);
        Assert.Contains("cached.CanTransferDocument", helper);
        // 32324fdf: поток удаления вынесен в MainWindow.Deletion.cs, ревизия фиксируется до подтверждения.
        var deletion = Source("GmcSmeta.App", "MainWindow.Deletion.cs");
        Assert.Contains("!DocumentMatchesServer(doc, captured.Revision)", deletion);
        Assert.Contains("captured.Connection, doc.Id, captured.Revision", deletion);
        Assert.Contains("doc.IsStage || doc.StageRest", deletion);
        var sql = Source("GmcSmeta.App", "MainWindow.SqlServer.cs");
        Assert.Contains("!ObjectMutationCurrent(obj, captured)", sql);
        Assert.Contains("!DocumentMatchesServer(doc, revision)", sql);
        Assert.Contains("captured.Connection, sourceId, data, revision", sql);
    }

    [Fact]
    public void HeaderAndArchiveWritersUseOriginalScopesWithoutRemovingLegacyGuard()
    {
        var scope = Source("GmcSmeta.Core", "Db/SqlServerWorkspace.HeaderScope.cs");
        Assert.Contains("expected != original", scope);
        Assert.Contains("Workspace.ReadDocumentMetadata(conn, original.Id, transaction: tx)", scope);
        Assert.Contains("old.Number == value.Number", scope);
        Assert.Contains("old.CompanyId == value.CompanyId", scope);
        Assert.Contains("old.BaseContractId == value.BaseContractId", scope);
        var writer = Source("GmcSmeta.Core", "Db/SqlServerWorkspace.cs");
        Assert.Contains("original.Properties != old", writer);
        Assert.Contains("original.Info != old", writer);
        Assert.Contains("else CheckRevision(conn, tx, expectedRevision)", writer);
        var archive = Source("GmcSmeta.Core", "Db/SqlServerWorkspace.KpArchive.cs");
        Assert.Contains("RequireOriginalDocumentMetadata(conn, tx, original.Document)", archive);
        Assert.Contains("WHERE d.stage_of=@id OR d.base_contract_id=@id", archive);
        var ui = Source("GmcSmeta.App", "MainWindow.SqlServer.cs");
        Assert.Contains("new SqlServerWorkspace.ContractHeaderScope(revision, info, doc, tags, legalId, annexNumber)", ui);
        Assert.Contains("SaveSqlServerObjectProperties(values, id, revision, original)", ui);
    }

    [Fact]
    public void ExistingLegacyObjectPropertiesRejectsAStaleModalOwnerBeforeWriting()
    {
        var source = Source("GmcSmeta.App", "MainWindow.SqlServer.cs");
        var route = source.Split("private void EditSqlServerObjectProperties(", StringSplitOptions.None)[1]
            .Split("internal static bool LegacyObjectPropertiesOwnerCurrent(", StringSplitOptions.None)[0];
        var capture = route[..route.IndexOf("dialog.ShowDialog()", StringComparison.Ordinal)];
        Assert.Contains("var sourcePage = PageHost.Content;", capture);
        Assert.Contains("var navigationGeneration = _estimateOpenGeneration;", capture);
        Assert.Contains("var sourceConnection = _serverConn;", capture);
        Assert.Contains("new SqlServerWorkspace.ObjectHeaderScope(originalId, revision, previous, originalTags)", capture);
        Assert.Contains("revision != SqlServerDatabase.Revision(_serverConn)", capture);
        var guard = route[route.IndexOf("dialog.ShowDialog()", StringComparison.Ordinal)..
            route.IndexOf("SaveSqlServerObjectProperties(values, id, revision, original)", StringComparison.Ordinal)];
        Assert.Contains("if (id is not null && !LegacyObjectPropertiesOwnerCurrent(_startupClosed,", guard);
        Assert.Contains("navigationGeneration, _estimateOpenGeneration, sourcePage, PageHost.Content, sourceConnection, _serverConn)) return;", guard);
        Assert.Contains("!SqlWritesEnabled || connection != _sqlConnectionString || mode != CurrentMode", guard);
        Assert.Contains("targetObject is not null && !_objects.Any(o => Equals(o, targetObject))", guard);
        Assert.DoesNotContain("SqlServerDatabase.Revision(", guard);
        var helper = source.Split("internal static bool LegacyObjectPropertiesOwnerCurrent(", StringSplitOptions.None)[1]
            .Split("private int SaveSqlServerObjectProperties(", StringSplitOptions.None)[0];
        Assert.Contains("!startupClosed && sourceGeneration == currentGeneration", helper);
        Assert.Contains("ReferenceEquals(sourcePage, currentPage)", helper);
        Assert.Contains("ReferenceEquals(sourceConnection, currentConnection)", helper);
    }

    [Fact]
    public void NewLegacyContractModalRechecksExactShellVisitBeforeAnyConfirmedOutcome()
    {
        var route = Source("GmcSmeta.App", "MainWindow.SqlServer.cs").Split(
            "private async void NewSqlServerContractFlow(", StringSplitOptions.None)[1]
            .Split("private void SaveSqlServerObjectRename(", StringSplitOptions.None)[0];
        var show = route.IndexOf("dialog.ShowDialog()", StringComparison.Ordinal);
        var capture = route[..show];
        Assert.Contains("var sourcePage = PageHost.Content;", capture);
        Assert.Contains("var navigationGeneration = _estimateOpenGeneration;", capture);
        Assert.Contains("var sourceConnection = _serverConn;", capture);
        Assert.Contains("revision != SqlServerDatabase.Revision(_serverConn)", capture);
        var excel = route.IndexOf("if (dialog.ImportExcelRequested)", StringComparison.Ordinal);
        Assert.True(excel > show);
        var guard = route[show..excel];
        Assert.Contains("!LegacyObjectPropertiesOwnerCurrent(_startupClosed,", guard);
        Assert.Contains("navigationGeneration, _estimateOpenGeneration, sourcePage, PageHost.Content, sourceConnection, _serverConn)", guard);
        Assert.Contains("!ObjectMutationCurrent(obj, captured)) return;", guard);
        Assert.DoesNotContain("SqlServerDatabase.Revision(", guard);
        var outcomes = route[excel..];
        Assert.Contains("await ImportExcelForObjectAsync(objectId);", outcomes);
        Assert.Contains("if (dialog.Result is not { } value) return;", outcomes);
        Assert.Contains("!DocumentLocallyCurrent(source) || !CanStartDocumentMutation(source)", outcomes);
        Assert.Contains("!LegacyNewContractBaseCurrent(value, metadata, objectId,", outcomes);
        Assert.Contains("SqlServerWorkspace.CopyContract(captured.Connection, sourceId, data, revision)", outcomes);
        Assert.Contains("SqlServerWorkspace.CreateEmptyContract(captured.Connection, objectId, data, revision)", outcomes);
    }

    [Fact]
    public void ContractPropertiesUsesTheSameConfirmedDocumentForLegalBaselineAndDialog()
    {
        var ui = Source("GmcSmeta.App", "MainWindow.SqlServer.cs").Split(
            "private void EditSqlServerContractProperties(", StringSplitOptions.None)[1];
        Assert.Contains("var legalId = doc.LegalIdentity?.AgreementId;", ui);
        Assert.Contains("var annexNumber = doc.LegalIdentity?.AnnexNumber ?? \"\";", ui);
        Assert.DoesNotContain("SqlServerAgreements.DocumentAgreementId(", ui);
        Assert.DoesNotContain("SqlServerAgreements.AnnexNumber(", ui);
        Assert.Contains("dialog.ConfigureAgreements(legalCards, legalId, annexNumber)", ui);
        Assert.Contains("new SqlServerWorkspace.ContractHeaderScope(revision, info, doc, tags, legalId, annexNumber)", ui);
    }

    [Fact]
    public void ContractPropertiesRejectsAStaleModalOwnerBeforeWriting()
    {
        var route = Source("GmcSmeta.App", "MainWindow.SqlServer.cs").Split(
            "private void EditSqlServerContractProperties(", StringSplitOptions.None)[1];
        var capture = route[..route.IndexOf("dialog.ShowDialog()", StringComparison.Ordinal)];
        Assert.Contains("var sourcePage = PageHost.Content;", capture);
        Assert.Contains("var navigationGeneration = _estimateOpenGeneration;", capture);
        Assert.Contains("var sourceConnection = _serverConn;", capture);
        var applyGuard = route[route.IndexOf("dialog.ShowDialog()", StringComparison.Ordinal)..
            route.IndexOf("SqlServerWorkspace.UpdateContract(", StringComparison.Ordinal)];
        Assert.Contains("_startupClosed", applyGuard);
        Assert.Contains("navigationGeneration != _estimateOpenGeneration", applyGuard);
        Assert.Contains("!ReferenceEquals(sourcePage, PageHost.Content)", applyGuard);
        Assert.Contains("!ReferenceEquals(sourceConnection, _serverConn)", applyGuard);
        Assert.Contains("!ObjectMutationCurrent(parent, captured)", applyGuard);
        Assert.Contains("!DocumentLocallyCurrent(doc)", applyGuard);
        Assert.Contains("!CanStartDocumentMutation(doc)", applyGuard);
        Assert.DoesNotContain("SqlServerDatabase.Revision(", applyGuard);
    }

    [Fact]
    public void ContractPropertiesRechecksOnlyNewlyConfirmedPositiveLegacyBaseBeforeWriting()
    {
        var source = Source("GmcSmeta.App", "MainWindow.SqlServer.cs");
        var helper = source.Split("internal static bool LegacyChangedContractBaseCurrent(", StringSplitOptions.None)[1]
            .Split("private async void NewSqlServerContractFlow(", StringSplitOptions.None)[0];
        Assert.Contains("effectiveKind != \"dop\" || value.BaseContractId is not > 0", helper);
        Assert.Contains("original.Kind == effectiveKind && original.BaseContractId == value.BaseContractId", helper);
        Assert.Contains("LegacyNewContractBaseCurrent(value, metadata, objectId, current)", helper);
        var route = source.Split("private void EditSqlServerContractProperties(", StringSplitOptions.None)[1];
        var guard = route[route.IndexOf("dialog.ShowDialog()", StringComparison.Ordinal)..
            route.IndexOf("SqlServerWorkspace.UpdateContract(", StringComparison.Ordinal)];
        var previouslyConfirmedOwner = guard.IndexOf("!CanStartDocumentMutation(doc)", StringComparison.Ordinal);
        var confirmedBase = guard.IndexOf("!LegacyChangedContractBaseCurrent(info, value, kind, metadata, doc.ObjectId,", StringComparison.Ordinal);
        Assert.True(previouslyConfirmedOwner >= 0 && confirmedBase > previouslyConfirmedOwner);
        Assert.Contains("d => DocumentLocallyCurrent(d) && CanStartDocumentMutation(d)", guard[confirmedBase..]);
        Assert.Contains("throw new InvalidOperationException(", guard[confirmedBase..]);
    }

    [Fact]
    public void ContractPropertiesUsesOneCallerOwnedTransactionKernel()
    {
        var route = Source("GmcSmeta.Core", "Db/SqlServerWorkspace.cs").Split(
            "public static bool UpdateContract(", StringSplitOptions.None)[1].Split(
            "public static bool SetKpPhase(", StringSplitOptions.None)[0];
        var boundary = route.IndexOf("private static bool ApplyContractProperties(", StringComparison.Ordinal);
        Assert.True(boundary >= 0);
        var wrapper = route[..boundary];
        var kernel = route[boundary..];
        Assert.Contains("BeginTransaction(IsolationLevel.Serializable)", wrapper);
        Assert.Contains("LockHeaderRevision(conn, tx, expectedRevision", wrapper);
        Assert.Contains("CheckRevision(conn, tx, expectedRevision)", wrapper);
        Assert.Contains("if (!ApplyContractProperties(conn, tx, id, value, original, out _)) return false;", wrapper);
        Assert.Contains("BumpRevision(conn, tx);", wrapper);
        Assert.Contains("tx.Commit();", wrapper);
        Assert.DoesNotContain("UPDATE dbo.contracts", wrapper);
        Assert.Contains("RequireKpActive(conn, tx, id)", kernel);
        Assert.Contains("ReadContractPropertiesRow(conn, tx, id, lockForWrite: true)", kernel);
        Assert.Contains("original.Info != old", kernel);
        Assert.Contains("RequireOriginalDocumentMetadata(conn, tx, original.Document)", kernel);
        Assert.Contains("RequireOriginalTags(conn, tx, old.Form, value.Form, original.Tags)", kernel);
        Assert.Contains("CompanyVat(conn, tx, newCompany)", kernel);
        Assert.Contains("SqlServerKsExplicitGroups.Read(conn, tx", kernel);
        Assert.Contains("SqlServerAgreements.AttachNewDocument(conn, tx", kernel);
        Assert.Contains("if (changes.Count == 0) return false;", kernel);
        Assert.Contains("UPDATE dbo.contracts", kernel);
        Assert.DoesNotContain("BeginTransaction", kernel);
        Assert.DoesNotContain("expectedRevision", kernel);
        Assert.DoesNotContain("BumpRevision", kernel);
        Assert.DoesNotContain("Commit()", kernel);
    }

    [Fact]
    public void ContractHeaderDisplayAndWriteUseOneNativeProjectionWithTheOriginalLock()
    {
        var route = Source("GmcSmeta.Core", "Db/SqlServerWorkspace.cs").Split(
            "public static ContractInfo ReadContract(", StringSplitOptions.None)[1].Split(
            "public static bool SetKpPhase(", StringSplitOptions.None)[0];
        Assert.Contains("ReadContractPropertiesRow(conn, null, id).Display", route);
        Assert.Contains("ReadContractPropertiesRow(conn, tx, id, lockForWrite: true)", route);
        Assert.Single(route.Split("SELECT id,object_id,kind,number,[date],name", StringSplitOptions.None).Skip(1));
        Assert.Contains("lockForWrite ? \"WITH (UPDLOCK,HOLDLOCK) \" : \"\"", route);
        Assert.Contains("return DecodeContractPropertiesRow(reader);", route);
    }

    [Fact]
    public void OnlyTheConfirmedOrdinaryContractPathPreservesTheNativeRoundTripName()
    {
        var route = Source("GmcSmeta.Core", "Db/SqlServerWorkspace.cs").Split(
            "private static bool ApplyContractProperties(", StringSplitOptions.None)[1].Split(
            "public static bool SetKpPhase(", StringSplitOptions.None)[0];
        var guard = route.IndexOf("original.Info != old", StringComparison.Ordinal);
        var decision = route.IndexOf("if (original is not null && IsOrdinaryContractHeaderEdit(original, value))", StringComparison.Ordinal);
        Assert.True(guard >= 0 && decision > guard);
        Assert.Contains("Compare(\"name\", current.Name, ResolveOrdinaryContractName(current.Name, value.Name))", route);
        Assert.Contains("else Compare(\"name\", old.Name, value.Name);", route);
    }

    [Fact]
    public void RatePreviewDoesNotReadNewRevisionAtApply()
    {
        var code = Source("GmcSmeta.App", "RateTransferDialog.xaml.cs");
        Assert.DoesNotContain("ServerRevision()", code);
        Assert.DoesNotContain("_revision = null", code);
        Assert.Contains("revision != SqlServerDatabase.Revision(conn)", code);
        Assert.Contains("_revision = revision", code);
        Assert.Contains("allowZero, revision)", code);
        Assert.Contains("ResultData = await _execute", code);
        Assert.Contains("Closing += (_, args) => { if (_applying) args.Cancel = true; };", code);
        var sql = Source("GmcSmeta.Core", "Db/SqlServerRateTransfer.cs");
        Assert.Contains("SqlServerWorkspace.RequirePilotDatabase(connectionString)", sql);
        Assert.Contains("ISNULL(o.archived,0)=0", sql);
        Assert.Contains("WHERE contract_id=@target", sql);
        Assert.Contains("var before = SqlServerUndo.Snapshot(conn, tx, data.Target.Id)", sql);
        Assert.Contains("var after = SqlServerUndo.Snapshot(conn, tx, data.Target.Id)", sql);
        Assert.Contains("return new Receipt(count, rows.Count, workTotal, updated, before, after)", sql);
        var header = Source("GmcSmeta.App", "EstimateView.Header.cs");
        Assert.Contains("revision, () => CanChangeHeader(snapshot, revision, false)", header);
        Assert.Contains("writer => ApplyRateTransferAsync(snapshot, revision, writer)", header);
        var main = Source("GmcSmeta.App", "EstimateView.RateTransfer.cs");
        var gate = main.IndexOf("await _writeLock.WaitWithoutBaselineAsync()", StringComparison.Ordinal);
        var owner = main.IndexOf("revision != _serverRevision || revision != _publishedEstimateRevision", StringComparison.Ordinal);
        var apply = main.IndexOf("var receipt = await Task.Run(writer)", StringComparison.Ordinal);
        var undo = main.IndexOf("MainWindow.Undo?.RecordChange(_contractId, receipt.Before, receipt.After)", StringComparison.Ordinal);
        Assert.True(gate >= 0 && owner > gate && apply > owner && undo > apply);
        Assert.Contains("!main.IsCurrentEstimatePage(_contractId, _objectId, this)", main[owner..apply]);
        Assert.Contains("!main.CanEditEstimateHeader(_contractId, _objectId)", main[owner..apply]);
    }
}
