namespace GmcSmeta.Core.Tests;

public sealed class LinkedMixedHistoryIntegrationSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,file)))root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,file)).ReplaceLineEndings("\n");
    }

    [Fact]
    public void ConfirmedHistoryMetadataTransfersBeforePopAndTrimWithLegacyWeightIntact()
    {
        var app="src/GmcSmeta.App/";
        var source=Source(app+"EstimateView.ScopedDiscount.cs");
        var begin=source.IndexOf("private void RecordScopedFinancialHistory",StringComparison.Ordinal);
        var end=source.IndexOf("private bool IsScopedHistoryNeutral",begin,StringComparison.Ordinal);
        var route=source[begin..end];
        var confirmed=route.IndexOf("SqlWriteReceipt.RequireConfirmed",StringComparison.Ordinal);
        var neutral=route.IndexOf("IsScopedHistoryNeutral",StringComparison.Ordinal);
        var owner=route.IndexOf("if (!historyOwnerCurrent) return;",StringComparison.Ordinal);
        var reversible=route.IndexOf("CanReverseScopedConditionalHistory",StringComparison.Ordinal);
        var certificate=route.IndexOf("TryMixedHistoryCertificate",StringComparison.Ordinal);
        var pop=route.IndexOf("source.RemoveAt(source.Count - 1);",certificate,StringComparison.Ordinal);
        var insert=route.IndexOf("_linkedMixedHistory[prepared]=certificate",StringComparison.Ordinal);
        var legacy=route.IndexOf("int limit=UndoManager.MaxSteps;",StringComparison.Ordinal);
        var mixed=route.IndexOf("MixedLinkedHistorySuffixCount(history)",StringComparison.Ordinal);
        var trim=route.IndexOf("while(history.Count>limit)",StringComparison.Ordinal);
        var weight=route.IndexOf("256L*step.Command.ExecutionScope.Requests.Count)>SqlWriteBinaryCodec.MaxPayloadBytes",StringComparison.Ordinal);
        Assert.True(confirmed>=0&&neutral>confirmed&&owner>neutral&&reversible>owner&&certificate>reversible&&
            pop>certificate&&insert>pop&&legacy>insert&&mixed>legacy&&trim>mixed&&weight>trim);
        Assert.Contains("SqlFinancialGraphCommand {IsCompactAddressedRestCopyHistory:true}",route);
        Assert.Contains("SqlEstimateIdentityCommand {IsLinkedRestCopyQuantity:true}",route);
        Assert.Contains("SqlSchema32NoteCommand { IsEstimateColorSelection: true }",route);
        Assert.Contains("PruneMixedHistoryCertificates();",route);
        Assert.Contains("_linkedMixedHistory.Clear();",source[end..]);
        Assert.Contains("if (!scopedContinuation)\n                    { ClearScopedEstimateHistory(); }",Source(app+"EstimateView.xaml.cs"));
    }

    [Fact]
    public void CollectorAndTypedProofNeverCertifyGenericTextOrUnconfirmedRecovery()
    {
        var app="src/GmcSmeta.App/";
        var proof=Source(app+"EstimateView.LinkedMixedHistory.cs");
        var cells=Source(app+"EstimateView.ScopedCells.cs");
        var history=Source(app+"EstimateView.ScopedDiscount.cs");
        var native=Source("src/GmcSmeta.Core/Db/SqlLinkedMixedHistoryReceiptProof.cs");
        Assert.Contains("recovered:uncertainPaint,historyBurst:burst,historyItem:item",cells);
        Assert.Contains("totalsInput: totalsInput,recovered:uncertainPaint",history);
        Assert.Contains("historySource: pending.HistorySource,recovered:true",history);
        foreach(var guard in new[]{"SqlWriteReceipt.IsConfirmed(owner.Session,command.Intent,result)",
            "ReferenceEquals(burst.Accepted[burst.Next-1],item)","ReferenceEquals(item.Command,prepared)",
            "ReferenceEquals(item.Completion.Result.ScopedResult,confirmed)","item.ConfirmedReceipt is null",
            "DeferredLinkedNoteTransfer:{} transfer","transfer.Native.NoteOwner!=owner.Native",
            "AddressedInputTarget(basis,prepared)!=item.Id","copy!=transfer.Tail.Copy",
            "stageBurst||recovered||confirmed.AlreadyRecorded","if(recovered||confirmed.AlreadyRecorded)return null;",
            "ReferenceEquals(certificate.Receipt,previous.Result.Receipt)",
            "SqlWriteAppliedChange(c.Target,c.After,c.Before)","proof.CatalogBefore!=old.CatalogAfter","proof.PairDigest!=old.PairDigest"})
            Assert.Contains(guard,proof);
        foreach(var typed in new[]{"IsCompactAddressedRestCopyHistory","IsLinkedRestCopyQuantity","MatchesCompanyQuantityArtifact(receipt)",
            "OwnLiteralCompanyQuantity(receipt,Intent.ClientSessionId,displayed)==delta","MixedHistoryCopy(root)",
            "formula.Target==new SqlWriteTarget(SqlWriteEntity.Position,root,\"formula_qty\")",
            "formula.Before.Value is null&&formula.After.Value is null&&quantity==delta",
            "retained.Digest(),retained.Copy","existing.Digest(),existing.Copy","created.Digest(),created.Copy",
            "Expected.MatchesNative(digest)!=true","Copy:labelCopy","MatchesLinkedRetainedCatalogArtifact(receipt)",
            "MatchesLinkedExistingKeyArtifact(receipt)","MatchesLinkedNewKeyArtifact(receipt)","original.Owner!=owner","original.Identity!=owner"})
            Assert.Contains(typed,native);
        // A compact sale really has TWO effective prices (root and its exact
        // typed Rest copy) plus one logically unchanged formula witness. Purchase has
        // only its own root value and formula witness. Never "any multi-cell".
        foreach(var money in new[]{"!pair.CanApply(original,expected,Intent.Changes,inverse)",
            "receipt.GeneratedIdentity is not null","receipt.Changes.SequenceEqual(Intent.Changes.Select",
            "pair.Root,\"rest_sale_incoming\"","pair.Copy,\"rest_sale_incoming\"",
            "!SqlFormulaKeyEvidence.SameLiteralMap(formula.Before,formula.After,pair.Field)",
            "if(pair.Field==\"price\")","receipt.Changes.Count!=3","pair.Copy,\"price\"",
            "!copied.Before.Equals(delta.Before)","!copied.After.Equals(delta.After)",
            "else if(pair.Field==\"purchase_price\")","receipt.Changes.Count!=2"})
            Assert.Contains(money,native);
        Assert.DoesNotContain("ExecutePrepared",proof);
        Assert.DoesNotContain("CreateInverse",proof);
        Assert.DoesNotContain("new ContractCellSaveQueue",proof);
    }

    [Fact]
    public void ReturnedTerminalNoteUsesTheSameExactAdoptedTransferAndConfirmedCollector()
    {
        var app="src/GmcSmeta.App/";
        var terminal=Source(app+"EstimateView.ReturnedTerminalNote.cs");
        var queue=Source(app+"EstimateView.CompanyQuantityQueue.cs");
        var collector=Source(app+"EstimateView.ScopedCells.cs");
        var proof=Source(app+"EstimateView.LinkedMixedHistory.cs");
        var start=terminal.IndexOf("transfer=new(tail,native,Owner,ReturnedTerminal:true)",StringComparison.Ordinal);
        var adopt=terminal.IndexOf("QueueCompanyRow(row,row.Id",start,StringComparison.Ordinal);
        var exact=terminal.IndexOf("ReferenceEquals(adopted.DeferredLinkedNoteTransfer,transfer)",adopt,StringComparison.Ordinal);
        var release=terminal.IndexOf("_returnedTerminalNoteHandoff=null;",exact,StringComparison.Ordinal);
        Assert.True(start>=0&&adopt>start&&exact>adopt&&release>exact);
        Assert.Contains("burst.DeferredLinkedNoteTransfer=deferredNote;",queue);
        Assert.Contains("ReturnedTerminalNotePending",collector);
        Assert.Contains("recovered:uncertainPaint,historyBurst:burst,historyItem:item",collector);
        Assert.Contains("DeferredLinkedNoteTransfer:{} transfer",proof);
        Assert.Contains("!transfer.Owner()",proof);
        Assert.Contains("ReferenceEquals(item.Completion.Result.ScopedResult,confirmed)",proof);
        Assert.DoesNotContain("ReturnedTerminal:true",proof); // same exact transfer role, not a bypass for terminal text
    }
}
