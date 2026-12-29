namespace GmcSmeta.Core.Tests;

public sealed class EmptyKpHiddenPrewarmDepartureSourceTests
{
    [Fact]
    public void HistoryRechecksItsExactStepAfterRetiringOnlyTheHiddenRead()
    {
        var history=AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs")
            .Split("private async Task ScopedUndoRedoAsync(bool undo)",2)[1]
            .Split("var previous = (undo ? _scopedUndo : _scopedRedo)[^1];",2)[0];
        var parts=history.Split("CancelMaterialsRead();",2);
        Assert.Equal(2,parts.Length);
        Assert.Contains("if (!ScopedHistoryReady(undo)) return;",parts[0]);
        Assert.Contains("CanRetireHiddenMaterialsPrewarm(_sqlConnectionString, prewarmNonce)",parts[0]);
        Assert.Contains("!CanTransferDocument",parts[1]);
        Assert.Contains("!ReferenceEquals(displayed, _estimate)",parts[1]);
        Assert.Contains("!ReferenceEquals(cursorBeforeCancel, _scopedCursor)",parts[1]);
        Assert.Contains("!ScopedHistoryReady(undo)",parts[1]);
        Assert.Contains("!ReferenceEquals(step, (undo ? _scopedUndo : _scopedRedo)[^1].Command)",parts[1]);
        Assert.Contains("HasActiveEstimateEdit() || HasNestedCacheActivity",parts[1]);
    }

    [Fact]
    public void EmptyKpRetiresOnlyItsExactUnborrowedPassiveReadAndStillUsesStrictAdmission()
    {
        var materials=AppResourceSource.ReadSource("EstimateView.Materials.Prewarm.cs");
        var retirement=materials.Split("private bool CanRetireHiddenMaterialsPrewarm",2)[1]
            .Split("private bool NeedsMaterialsPrewarm",2)[0];
        var guard=retirement.IndexOf("return false;",StringComparison.Ordinal);
        var cancel=retirement.IndexOf("CancelMaterialsRead();",StringComparison.Ordinal);
        Assert.True(guard>=0&&cancel>guard);
        var before=retirement[..guard];
        Assert.Contains("!IsSettledForRead(allowHiddenMaterialsPrewarm: true)",before);
        Assert.Contains("HasCellRecovery || HasActiveCostGridEdit()",before);
        Assert.Contains("_scopedCellBurst is not null || _scopedConfirmedReadback is not null",before);
        Assert.Contains("_scopedUnresolved is not null || _scopedWritePending",before);
        Assert.Contains("!EstimateTablePanel.IsVisible || MaterialsPanel.IsVisible || !_materialsLoading || !_materialsLoadingAsPrewarm",before);
        Assert.Contains("!_materialsLoadRequest.IsPending",before);
        Assert.Contains("_materialsExcelCancellation is not null || _materialsSupplierPublication is not null",before);
        Assert.Contains("_materialsAcceptedPrewarm is not {AcceptedFormatterOwner:null} prewarm",before);
        Assert.Contains("prewarm.Version!=_materialsLoadVersion || prewarm.Visit!=_materialsFeedVisit",before);
        Assert.Contains("!ReferenceEquals(prewarm.Document,document) || !ReferenceEquals(prewarm.Owner,owner)",before);
        Assert.Contains("prewarm.Contract!=_contractId || prewarm.Session!=_scopedSession || prewarm.Revision!=_serverRevision",before);
        Assert.Contains("prewarm.Nonce!=nonce || _scopedReadNonce!=nonce || prewarm.Connection!=connection",before);
        Assert.Contains("!prewarm.Kinds.SetEquals(kinds)",before);
        Assert.Contains("main.IsCurrentEstimatePage(_contractId,_objectId,this)",before);
        Assert.Contains("bool settled=CanTransferDocument && ReferenceEquals(document,_estimate) && ReferenceEquals(owner,_scopedCursor)",retirement[cancel..]);
        Assert.Contains("return settled;",retirement[cancel..]);
        var companyBoundary=retirement[guard..cancel];
        Assert.Contains("internal bool TryRetireHiddenMaterialsPrewarmForDocumentDeparture",companyBoundary);
        Assert.Contains("!CanRetireHiddenMaterialsPrewarm(connection,nonce)",companyBoundary);
        Assert.Contains("CompanyId:null or >0",before);
        Assert.DoesNotContain("_scopedEstimateIdentity is not",before); // prior company-null route unchanged
        Assert.Contains("_doc.CompanyId is long company",companyBoundary);
        Assert.Contains("!main.IsCurrentUnlinkedEmptyKpSource(_contractId,_objectId,company,this)",companyBoundary);
        Assert.Contains("previousCompany is null || main.IsCurrentUnlinkedEmptyKpSource",retirement[cancel..]);
        Assert.Contains("AgreementId:null,BaseContractId:null,AnnexNumber:\"\",Form:\"\" or \"kp\"",companyBoundary);
        Assert.Contains("!ReferenceEquals(_scopedIdentityCursor,owner) || native.Nonce!=nonce || nativeOwner.CompanyId!=company",companyBoundary);
        Assert.Contains("nativeOwner.ContractId!=_contractId || nativeOwner.ObjectId!=_objectId || nativeOwner.ProtocolEpoch!=owner.ProtocolEpoch",companyBoundary);
        Assert.Contains("!FinancialBasisCurrent(financial,owner)",companyBoundary);
        Assert.Contains("financial.Original.Identity!=nativeOwner || financial.Original.FixtureNonce!=nonce || financial.Original.SummaryLink is not null",companyBoundary);
        Assert.Contains("HasCompleteNativeSnapshot:true,HasOtherContract:false,HasLinkedWarmTerms:false",companyBoundary);
        Assert.DoesNotContain("SqlWriteExecutor",retirement);
        var shell=AppResourceSource.ReadSource("MainWindow.EmptyKp.cs");
        var sourceGuard=shell.Split("internal bool IsCurrentUnlinkedEmptyKpSource",2)[1].Split("private async Task RunOwnedPrimaryEmptyKpAsync",2)[0];
        Assert.Contains("IsCurrentEstimatePage(contract,owner,page)",sourceGuard);
        Assert.Contains("current.ObjectId==owner && current.CompanyId==company",sourceGuard);
        Assert.Contains("!_docs.Any(d=>d.BaseContractId==contract || d.StageOf==contract)",sourceGuard);
        var entry=shell.Split("if (closeRecovery) return;",2)[1].Split("var visit = _emptyKpPageVisit;",2)[0];
        Assert.Contains("CanOfferEmptyKp(obj, CurrentMode) && _objects.Any(o => ReferenceEquals(o, obj))",entry);
        var retire=entry.IndexOf("TryRetireHiddenMaterialsPrewarmForDocumentDeparture",StringComparison.Ordinal);
        var leave=entry.IndexOf("if (!CanLeaveScopedEstimate())",StringComparison.Ordinal);
        var capture=entry.IndexOf("CaptureOwnedObjectHeaderContext(obj, nonce, page: !fromTree)",StringComparison.Ordinal);
        Assert.True(retire>=0&&leave>retire&&capture>leave);
        var recheck=shell.Split("private bool EmptyKpPageCurrent",2)[1].Split("private void ReportEmptyKp",2)[0];
        Assert.Contains("route.ScopedOwner is { } source && ReferenceEquals(PageHost.Content, source)",recheck);
        Assert.Contains("route.Connection == _sqlConnectionString && route.Nonce is { } nonce && nonce == ScopedShellNonce",recheck);
        Assert.Contains("route.NavigationGeneration == _estimateOpenGeneration",recheck);
        Assert.Contains("_navigationDataGeneration == generation",recheck);
        Assert.True(recheck.IndexOf("TryRetireHiddenMaterialsPrewarmForDocumentDeparture",StringComparison.Ordinal)<
            recheck.IndexOf("return DocumentFileRouteCurrent(origin.Route)",StringComparison.Ordinal));
        Assert.Contains("PageHost.Content is not EstimateView editor || editor.CanTransferDocument",recheck);
        var actualFiles=AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs");
        Assert.Contains("_scopedCursor is { IsPartial: false } && IsLoaded && !_detached && CanTransferDocument",actualFiles);
    }
}
