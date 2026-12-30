using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedChildStageRenameSourceTests
{
    [Fact]
    public void HeaderAndMoreMenuUseTheSameOwnedChildRouteOnlyInScopedMode()
    {
        var header = Read("EstimateView.Header.cs");
        Assert.Contains("if (_doc.IsStage) await RenameScopedChildKpAsync(owned);", header);
        Assert.Contains("await RenameChildKpAsync(snapshot, _serverRevision);", header);
        var menu = Read("EstimateView.DocumentActions.cs");
        Assert.Contains("EditTitle_Click, \"Edit\", () => _scopedReadNonce is null", menu);
        Assert.Contains("Current() && CanStartScopedChildStageRename(snapshot)", menu);
    }

    [Fact]
    public void CaptureChecksTheDisplayedChildAndUsesTheTypedWriterWithAPreAdmissionOwner()
    {
        var stages = Read("EstimateView.ScopedStages.cs");
        var at = stages.IndexOf("private async Task RenameScopedChildKpAsync(", StringComparison.Ordinal);
        Assert.True(at >= 0);
        var route = stages[at..stages.IndexOf("private async Task InvokeScopedStageActionAsync(", at, StringComparison.Ordinal)];
        var floor = route.IndexOf("CaptureOwnedProjectionCheckpoint(conn, tx, ct, displayed: displayed,", StringComparison.Ordinal);
        var read = route.IndexOf("SqlStageRenameCommand.Read(conn, tx, fullId, stageId, ct)", StringComparison.Ordinal);
        var match = route.IndexOf("original.MatchesDisplayedChild(document)", StringComparison.Ordinal);
        var prompt = route.IndexOf("PromptChildKpName", StringComparison.Ordinal);
        var queue = route.IndexOf("await SubmitScopedEstimateAsync", StringComparison.Ordinal);
        Assert.True(floor >= 0 && read > floor && match > read && prompt > match && queue > prompt);
        Assert.Contains("ownerBeforeAdmission: BeforeAdmission", route);
        Assert.Contains("CaptureScopedStageOwner(null, nonce, forOwnSubmission: true)", route);
        Assert.DoesNotContain("SqlServerDatabase.Revision(", route);
    }

    [Fact]
    public void ChildRenameAllowsOnlyTheExistingHiddenMaterialsReadExceptionThroughoutItsExactOwnerRoute()
    {
        var stages = Read("EstimateView.ScopedStages.cs");
        var at = stages.IndexOf("private bool ChildStageRenameReadSettled", StringComparison.Ordinal);
        Assert.True(at >= 0);
        var route = stages[at..stages.IndexOf("private async Task InvokeScopedStageActionAsync(", at, StringComparison.Ordinal)];
        Assert.Contains("IsSettledForRead(allowHiddenMaterialsPrewarm: true) && !HasCellRecovery", route);
        Assert.Contains("ScopedEstimateReady(snapshot) && ChildStageRenameReadSettled && !snapshot.Locked", route);
        Assert.Contains("SamePage() && owner() && ChildStageRenameReadSettled", route);
        Assert.Contains("SamePage() && admissionOwner() && !HasActiveEstimateEdit() &&", route);
        Assert.Contains("!HasNestedCacheActivityFor(allowHiddenMaterialsPrewarm: true) && !HasCellRecovery", route);
        Assert.Contains("!_serverConflict && _scopedUnresolved is null && _saveError is null && !_saveAwaitingReadback", route);
        Assert.Contains("ReferenceEquals(document, _doc) && visit == _scopedEstimateVisit", route);
        Assert.Contains("CaptureScopedStageOwner(null, nonce, forOwnSubmission: true)", route);
        Assert.Contains("original.MatchesDisplayedChild(document)", route);
        Assert.Contains("ownerBeforeAdmission: BeforeAdmission", route);
        Assert.DoesNotContain("CanTransferDocument", route);
        var cache = Read("EstimateView.xaml.cs");
        Assert.Contains("_materialsLoading && !(allowHiddenMaterialsPrewarm && _materialsLoadingAsPrewarm &&", cache);
        Assert.Contains("_visibleEstimateMode == \"estimate\" && EstimateTablePanel.IsVisible && !MaterialsPanel.IsVisible)", cache);
        Assert.Contains("!HasUnsettledCacheWrites && !HasActiveEstimateEdit() && !HasNestedCacheActivityFor(allowHiddenMaterialsPrewarm)", cache);
        Assert.Contains("internal bool CanTransferDocument => !HasHistoryInput && CanReadSettledEstimate && !HasCellRecovery", cache);
        Assert.Contains("CanReadSettledEstimate => IsSettledForRead(allowHiddenMaterialsPrewarm: false)", cache);
    }

    [Fact]
    public void ExactOwnerWitnessRejectsASiblingStaleNameAndAnotherAgreement()
    {
        var original = new SqlStageRenameCommand.Original(Guid.NewGuid(), 7, 17, 18, "Объект", "Объект — Монтаж", 3, "0000000000000001", 6);
        var displayed = new DocRow(18, 7, "kp", "", "", original.Name, "", "", false, 0, 0, 0, 0)
        {
            StageOf = 17, CompanyId = 6, LegalIdentity = new(3, true, "", "", 6, "")
        };
        Assert.True(original.OwnsDocument(17));
        Assert.True(original.OwnsDocument(18));
        Assert.False(original.OwnsDocument(19));
        bool Matches(DocRow child) => original.MatchesDisplayedChild(child);
        Assert.True(Matches(displayed));
        Assert.False(Matches(displayed with { Id = 19 }));
        Assert.False(Matches(displayed with { StageOf = 15 }));
        Assert.False(Matches(displayed with { ObjectId = 8 }));
        Assert.False(Matches(displayed with { Name = displayed.Name + " " }));
        Assert.False(Matches(displayed with { LegalIdentity = displayed.LegalIdentity! with { AgreementId = 5 } }));
        Assert.False(Matches(displayed with { LegalIdentity = displayed.LegalIdentity! with { ActiveCard = false } }));
        Assert.False(Matches(displayed with { LegalIdentity = null }));
        Assert.False(Matches(displayed with { CompanyId = 1 }));
        Assert.False(Matches(displayed with { Locked = true }));
        Assert.False(Matches(displayed with { StageRest = true }));
        Assert.False(Matches(displayed with { KpArchivedOn = "2026-12-20" }));
    }

    [Fact]
    public void ChildHeaderUsesItsParentFromTheSameAuthoritativeEstimateSnapshot()
    {
        var reader = Read("EstimateView.ScopedDiscount.cs");
        Assert.Contains("metadata is { Kind: \"kp\", StageOf: int parentId }", reader);
        Assert.Contains("Workspace.ReadDocumentMetadata(conn, parentId, ct, tx)", reader);
        Assert.Contains("parent.ObjectId == metadata.ObjectId", reader);
        Assert.Contains("null, null, metadata, stageParent, null, cursor", reader);
    }

    private static string Read(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", file));
    }
}
