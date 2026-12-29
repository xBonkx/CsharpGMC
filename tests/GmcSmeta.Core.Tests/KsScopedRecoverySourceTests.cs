using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class KsScopedRecoverySourceTests
{
    private static string Read(string file)=>AppResourceSource.ReadSource(file);

    [Fact]
    public void UnknownReceiptRevokesQuantitySectionAndFinancialForecastBeforeJournalOnlyRead()
    {
        var write=Read("ActsEditorView.ScopedWrites.cs");
        var recovery=Read("ActsEditorView.ScopedRecovery.cs");
        var ack=write.IndexOf("unknown=receipt.RequiresScopedReconciliation",StringComparison.Ordinal);
        var withdraw=write.IndexOf("WithdrawScopedActPreview(pending,cell?.Burst,restorePayable,unknown)",ack,StringComparison.Ordinal);
        var drain=write.IndexOf("await queue!.SealScopedAndDrainAsync()",withdraw,StringComparison.Ordinal);
        var journal=write.IndexOf("result=await _reconcileScopedAct(pending)",drain,StringComparison.Ordinal);
        Assert.True(ack>=0 && ack<withdraw && withdraw<drain && drain<journal);
        Assert.Contains("SqlWriteExecutor.ReconcileOwnedSchema32(pending.ConnectionString,pending.Nonce,pending.Command.Intent)",write);
        Assert.DoesNotContain("EnqueueScoped",write[journal..]);
        Assert.Contains("burst.Closing=burst.Failed=true",recovery);
        Assert.Contains("PreserveRetiredActDrafts();",recovery);
        Assert.Contains("row.WithdrawQuantityPreview()",recovery);
        Assert.Contains("burst.SectionBefore",recovery);
        Assert.Contains("FillTiles();",recovery);
        Assert.Contains("EditorRoot.IsEnabled=false",recovery);
        Assert.Contains("!ActInputOwnerCurrent(owner,exactAttachment:false)",recovery);
        Assert.Contains("if(!burst.Failed && !ReferenceEquals(cell,burst.Entries[^1])) return;",write[journal..]);
        Assert.Contains("bool? confirmedTargetsMatch=confirmedReadback is { } proof ? Matches(proof) && proof.Earlier.All(Matches)",Read("ActsEditorView.Loading.cs"));
    }

    [Fact]
    public void RetiredEditorIsBoundToOriginalOwnerAndNeverBecomesLegacyWrite()
    {
        var recovery=Read("ActsEditorView.ScopedRecovery.cs");
        var view=Read("ActsEditorView.xaml.cs");
        var charge=Read("ActsEditorView.ChargeQueue.cs");
        Assert.Contains("ReferenceEquals(owner.Cursor,ScopedReadCursor)",recovery);
        Assert.Contains("ReferenceEquals(owner.Observed,_scopedActFeedCursor)",recovery);
        Assert.Contains("owner.Session==_scopedSession",recovery);
        Assert.Contains("ReferenceEquals(owner.Source,ActGrid.ItemsSource)",recovery);
        Assert.Contains("owner.Attachment==_exportAttachmentGeneration",recovery);
        Assert.Contains("GridEditInteraction.EditorOrigins<ActBoundDraft> _ownedQuantityOrigins",recovery);
        Assert.Contains("_ownedQuantityOrigins.Remember(_ownedQuantityDraft,row,e.Column,e)",recovery);
        Assert.Contains("ReferenceEquals(_ownedQuantityOrigins.Original(e,editor),draft)",recovery);
        Assert.Contains("_ownedQuantityOrigins.Contains(GridEditInteraction.FindTextEditor(e.EditingElement))",recovery);
        Assert.Contains("ReferenceEquals(draft,_ownedQuantityDraft)",recovery);
        Assert.Contains("ReferenceEquals(draft.Row,row) && ReferenceEquals(draft.Editor,editor) && ActInputOwnerCurrent(draft.Owner)",recovery);
        var common=Read("GridEditInteraction.cs");
        var origins=common[common.IndexOf("internal sealed class EditorOrigins<T>",StringComparison.Ordinal)..
            common.IndexOf("private sealed class NativeEditor",StringComparison.Ordinal)];
        Assert.Contains("ConditionalWeakTable<TextBox, Origin>",origins);
        Assert.Contains("_origins.TryGetValue(editor,out var origin)",origins);
        Assert.Contains("ReferenceEquals(origin.Element,element)",origins);
        Assert.Contains("ReferenceEquals(origin.Row,row) && ReferenceEquals(origin.Row,editor.DataContext)",origins);
        Assert.Contains("ReferenceEquals(origin.Column,column) ? origin.Context : null",origins);
        // The extracted matcher still gets all original edit-event identities.
        Assert.Contains("Original(e.Row.Item,e.Column,e.EditingElement,editor)",origins);
        Assert.Contains("Contains(TextBox? editor) => editor is not null && _origins.TryGetValue(editor,out _)",origins);
        Assert.Contains("_scopedReadNonce is not null || IsOwnedQuantityOrigin(e)",view);
        Assert.Contains("_scopedReadNonce is not null || draft is not null",charge);
        Assert.Contains("draft is {Retired:false} && ActInputOwnerCurrent(draft.Owner)",charge);
        Assert.Contains("PreserveRetiredActDrafts();\n            _exportAttachmentGeneration++",view.Replace("\r\n","\n"));
        Assert.Contains("RememberActRecoveryText",recovery);
        Assert.DoesNotContain("EnqueueScoped",recovery);
    }

    [Fact]
    public void EmbeddedKsTabCanLeaveDuringRequiredReadButDetachedLinkedEditorStaysProtected()
    {
        var workspace=Read("ContractActsWorkspace.xaml.cs");
        var tabs=Read("EstimateView.xaml.cs");
        var load=Read("ActsEditorView.Loading.cs");
        Assert.Contains("HasDetachedActTabWrite => EditorGroupHost.Content is ActsEditorView",workspace);
        Assert.Contains("_visibleEstimateMode == \"acts\" && target != ContractActsTab && ContractActsControl?.HasDetachedActTabWrite == true",tabs);
        Assert.Contains("if (_actLoadRequired || ActWritePending",load);
        Assert.Contains("await WaitForConfirmedActAttachmentAsync(confirmed.Pending.Owner, SameReadbackSelection)",load);
        Assert.Contains("if (IsLoaded && IsVisible && owner.IsLoaded && ReferenceEquals(Window.GetWindow(this), owner)) return true",load);
    }
}
