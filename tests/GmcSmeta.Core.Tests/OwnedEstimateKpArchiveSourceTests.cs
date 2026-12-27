namespace GmcSmeta.Core.Tests;

public sealed class OwnedEstimateKpArchiveSourceTests
{
    private static string Source(string relative)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, relative));
    }

    [Fact]
    public void OpenEstimateOffersScopedArchiveFromItsOwnReadySnapshot()
    {
        var menu = Source("src/GmcSmeta.App/EstimateView.DocumentActions.cs");
        Assert.Contains("if (kp && _scopedReadNonce is { } archiveNonce)", menu);
        Assert.Contains("ArchiveOwnedKpFromEstimate(document, this, archiveNonce)", menu);
        Assert.Contains("Current() && main.CanOfferOwnedEstimateKpArchive(document, this, archiveNonce)", menu);
        Assert.Contains("Contains(SqlServerWorkspace.SqlKpArchiveCommand.FixtureKind) == true", menu);
        var shell = Source("src/GmcSmeta.App/MainWindow.KpArchive.cs");
        var gate = shell[shell.IndexOf("internal bool CanOfferOwnedEstimateKpArchive(", StringComparison.Ordinal)..
            shell.IndexOf("private async void RunOwnedKpArchive(", StringComparison.Ordinal)];
        Assert.Contains("Locked: false, IsStage: false, StageRest: false, IsKpArchived: false, BaseContractId: null", gate);
        Assert.Contains("doc.LegalIdentity?.AgreementId is null", gate);
        Assert.Contains("CanOfferOwnedKpArchive(doc, nonce)", gate);
        Assert.Contains("estimate.OffersOwnedKpArchive(connection, nonce, floor)", gate);
        Assert.Contains("IsCurrentEstimatePage(doc.Id, doc.ObjectId, estimate)", gate);
        var common = shell[shell.IndexOf("private (DocRow[] Stages, DocRow? RetainedBase)? SelectOwnedKpArchiveMembers(", StringComparison.Ordinal)..
            shell.IndexOf("internal bool CanOfferOwnedEstimateKpArchive(", StringComparison.Ordinal)];
        Assert.Contains("!_kpArchiveBusy && _kpArchivePending is null && SelectOwnedKpArchiveMembers(doc, nonce) is not null", common);
        Assert.Contains("!o.Archived", common);
        Assert.Contains("CanStartDocumentMutation(doc)", common);
        Assert.Contains("DocumentLocallyCurrent(doc)", common);
        Assert.Contains("SqlKpArchiveCommand.SelectDisplayedStages(doc, _docs)", common);
        Assert.Contains("stages.All(CanStartDocumentMutation)", common);
        Assert.Contains("SelectOwnedKpArchiveMembers(doc, nonce) is not { } membersForArchive", shell);
        Assert.Contains("SelectOwnedKpArchiveMembers(doc, nonce) is { } currentMembers", shell);
        var adapter = Source("src/GmcSmeta.Core/Db/SqlKpArchiveCommand.cs");
        var stages = adapter[adapter.IndexOf("internal static DocRow[]? SelectDisplayedStages(", StringComparison.Ordinal)..
            adapter.IndexOf("internal static Task<SqlKpArchiveCommand> CaptureAsync(", StringComparison.Ordinal)];
        Assert.Contains("var historical = root.IsKpArchived && stages.All(d => !d.IsKpArchived);", stages);
        Assert.Contains("!documents.Any(d => (!historical || stages.Length != 0) && d.BaseContractId == root.Id ||", stages);
        Assert.Contains("stages.Any(stage => d.StageOf == stage.Id || d.BaseContractId == stage.Id)", stages);
        Assert.Contains("if (CanOfferOwnedEstimateKpArchive(doc, estimate, nonce))", gate);
        Assert.Contains("RunOwnedKpArchive(doc, nonce);", gate);
        Assert.DoesNotContain("ToggleKpArchive", gate);
        Assert.DoesNotContain("SqlWriteExecutor.ExecutePrepared", gate);
    }

    [Fact]
    public void ArchiveOfRemainderPinsTheExistingDistributionAndNativeDigestWithoutUnlocking()
    {
        var archive = Source("src/GmcSmeta.Core/Db/SqlKpArchiveCommand.cs");
        Assert.Contains("s.Locked != s.StageRest", archive);
        Assert.Contains("rest.Header[28].MatchesNative(SqlServerStages.RestAutomaticLockOwner)", archive);
        Assert.Contains("s.Header[20].Value is not null", archive);
        Assert.Contains("!StringComparer.Ordinal.Equals(originalRestProof, beforeRestProof)", archive);
        Assert.Contains("!StringComparer.Ordinal.Equals(beforeRestProof, afterRestProof)", archive);
        var journal = archive.IndexOf("SqlWriteReceiptStore.Record(", StringComparison.Ordinal);
        Assert.True(journal >= 0 && archive.IndexOf("out var afterRestProof", StringComparison.Ordinal) > journal);
        var verifier = Source("src/GmcSmeta.Core/Db/SqlServerStages.CreatedReadback.cs");
        var helper = verifier[verifier.IndexOf("internal static string ReadRestArchiveProof(", StringComparison.Ordinal)..
            verifier.IndexOf("private const string StageGraphSql", StringComparison.Ordinal)];
        Assert.Contains("ReadStageDistributionCore(conn, fullId, tx, token)", helper);
        Assert.Contains("distribution.Remaining?.Id != restId", helper);
        Assert.Contains("return ReadExistingRestGraph(conn, tx, fullId, restId, distribution.Rows, token)", helper);
        Assert.Contains("SqlStageCreationCommand.AppendRestDigestRead(cmd, includeExistingRest: empty is null", helper);
        Assert.Contains("VerifyStageGraph(reader, true, rows, existingCopy: true, token)", helper);
        Assert.Contains("SqlStageCreationCommand.ReadRestDigestResults(reader, token,", helper);
        Assert.DoesNotContain("KpArchiveExists", helper);
        Assert.DoesNotContain("UPDATE ", helper);
        var creator = Source("src/GmcSmeta.Core/Db/SqlServerStages.cs");
        Assert.Contains("""update.Parameters.Add("@by", SqlDbType.NVarChar, 64).Value = RestAutomaticLockOwner;""", creator);
    }

    [Fact]
    public void EstimateAndArchivedPreviewUseTheExistingConfirmedReversibleArchiveRoute()
    {
        var shell = Source("src/GmcSmeta.App/MainWindow.KpArchive.cs");
        var start = shell.IndexOf("private async void RunOwnedKpArchive(", StringComparison.Ordinal);
        var captured = shell.IndexOf("SqlKpArchiveCommand.CaptureAsync", start, StringComparison.Ordinal);
        var confirmed = shell.IndexOf("MessageBoxResult.No) != MessageBoxResult.Yes", captured, StringComparison.Ordinal);
        var dispatch = shell.IndexOf("queue.EnqueueScoped(prepared, ticket)", confirmed, StringComparison.Ordinal);
        Assert.True(start >= 0 && captured > start && confirmed > captured && dispatch > confirmed);
        Assert.Contains("!Current() || !command.Cursor.IsCompletedContinuationOf(ScopedShellCursor)", shell[confirmed..dispatch]);
        Assert.Contains("_shellTrashOrder.Reserve();", shell[confirmed..dispatch]);
        Assert.Contains("ReconcileOwnedSchema32(pending.Connection, pending.Nonce, command.Intent)", shell);
        Assert.Contains("else RunOwnedKpArchive(doc, nonce);", shell);
        var adapter = Source("src/GmcSmeta.Core/Db/SqlKpArchiveCommand.cs");
        Assert.Contains("var archive = !doc.IsKpArchived;", adapter);
        Assert.Contains("if (!SameNativeState(originals[id], native))", adapter);
        Assert.Contains("MarkerExists = Archive, Marker = marker", adapter);
        Assert.Contains("if (!reader.Read()) return !reader.NextResult() && !archive;", adapter);
    }
}
