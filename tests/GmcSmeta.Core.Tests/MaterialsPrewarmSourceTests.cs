namespace GmcSmeta.Core.Tests;

public sealed class MaterialsPrewarmSourceTests
{
    [Fact]
    public void PreparedMaterialsAreScheduledOnlyForASettledScopedEstimate()
    {
        var prewarm = Source("EstimateView.Materials.Prewarm.cs");
        var schedule = prewarm[prewarm.IndexOf("private void ScheduleMaterialsPrewarm()", StringComparison.Ordinal)..
            prewarm.IndexOf("private bool CanPrewarmMaterials", StringComparison.Ordinal)];
        // The publication tail calls this while its own read is still active: only stable facts
        // are checked here and the settled gate in the idle callback, never synchronously.
        Assert.Contains("if (_materialsPrewarmScheduled || !_isKp || _detached || _scopedReadNonce is null ||", schedule);
        var hop = schedule.IndexOf("Dispatcher.InvokeAsync(", StringComparison.Ordinal);
        Assert.True(hop >= 0 && schedule[..hop].IndexOf("CanPrewarmMaterials", StringComparison.Ordinal) < 0,
            "The settled gate must not be evaluated at the schedule point");
        // The idle callback re-checks: user input always wins over the preparation.
        Assert.Contains("if (!CanPrewarmMaterials || _scopedCursor is not { } current) return;", schedule);
        Assert.True(schedule.IndexOf("_materialsPrewarmEpoch = current.ProtocolEpoch;", StringComparison.Ordinal) >
            schedule.IndexOf("if (!CanPrewarmMaterials", StringComparison.Ordinal));
        Assert.Contains("}, DispatcherPriority.ApplicationIdle);", schedule);
        Assert.Equal(1, prewarm.Split("LoadMaterialsAsync").Length - 1);

        var gate = prewarm[prewarm.IndexOf("private bool CanPrewarmMaterials", StringComparison.Ordinal)..
            prewarm.IndexOf("private bool MaterialsPreparedCurrent", StringComparison.Ordinal)];
        foreach (var guard in new[]
        {
            "_isKp && !_detached && IsLoaded && IsVisible && _scopedReadNonce is not null",
            "_visibleEstimateMode == \"estimate\" && EstimateTablePanel.IsVisible",
            "_scopedCursor is { IsPartial: false }", "!_inlineStagesOn",
            "!_materialsLoading && !_materialsBusy && _costTabSavingMode is null",
            "!_reloadTimer.IsEnabled && !_refreshing && !_reloadAfterAttach && !_serverConflict",
            "Volatile.Read(ref _pendingWrites) == 0 && !_saveAwaitingReadback && !_cellSaveQueue.Blocked",
            "CanReadSettledEstimate && !HasCellRecovery && !HasActiveCostGridEdit()", "!MaterialsPreparedCurrent"
        })
            Assert.Contains(guard, gate);

        var layout = prewarm[prewarm.IndexOf("private void LayoutPreparedMaterials()", StringComparison.Ordinal)..];
        Assert.Contains("!EstimateTablePanel.IsVisible || panel.Visibility != Visibility.Collapsed) return;", layout);
        Assert.Contains("panel.Visibility = Visibility.Hidden;", layout);
        Assert.DoesNotContain("UpdateLayout(", layout);
    }

    [Fact]
    public void ReadbackRevisionDoesNotScheduleAnotherHiddenReadButForegroundCanRefresh()
    {
        var prewarm = Source("EstimateView.Materials.Prewarm.cs");
        var idle = prewarm.IndexOf("Dispatcher.InvokeAsync(", StringComparison.Ordinal);
        Assert.Contains("!NeedsMaterialsPrewarm(owner.ProtocolEpoch)) return;", prewarm[..idle]);
        Assert.Contains("_materialsPrewarmEpoch != epoch", prewarm);
        Assert.Contains("shown.ProtocolEpoch != epoch", prewarm);
        var load = Source("EstimateView.Materials.cs");
        Assert.DoesNotContain("NeedsMaterialsPrewarm", load);
        Assert.Contains("_materialsRevision == _serverRevision && _materialsPendingOrder", load);
        Assert.Contains("!ReferenceEquals(displayed, _estimate) || !ReferenceEquals(owner, _scopedCursor)", load);
        var check = File("tests/GmcSmeta.App.Checks/MaterialsPrewarmChecks.cs");
        Assert.Contains("A new revision in the same epoch must not even schedule a hidden refresh", check);
        Assert.Contains("A visible open still reads fresh Materials after a new revision", check);
    }

    [Fact]
    public void OpeningMaterialsAdoptsOnlyTheInFlightPrewarmForTheNextVisit()
    {
        var prewarm = Source("EstimateView.Materials.Prewarm.cs");
        Assert.Contains("startedVisit == currentVisit ||", prewarm);
        Assert.Contains("prewarm && materialsVisible && currentVisit == unchecked(startedVisit + 1)", prewarm);
        var source = Source("EstimateView.Materials.cs");
        var gate = source.IndexOf("!MaterialsLoadVisitMatches(visit, _materialsFeedVisit, prewarm,", StringComparison.Ordinal);
        Assert.True(gate >= 0);
        var publish = source.IndexOf("PublishScopedMaterialsSnapshot(scoped, prepared, expected", gate, StringComparison.Ordinal);
        Assert.True(publish > gate);
        Assert.Contains("""_visibleEstimateMode == "materials" && MaterialsPanel.IsVisible""", source[gate..publish]);
        Assert.Contains("!ReferenceEquals(owner, _scopedCursor)", source[gate..publish]);
        Assert.Contains("HasGridEdit(MaterialsGrid)", source[gate..publish]);
        Assert.Contains("_materialsFeedVisit == visit && _materialsLoadVersion == load",
            Source("EstimateView.ScopedMaterialsFeed.cs"));
    }

    [Fact]
    public void PrewarmReadsTheSameOwnedSnapshotAndLaysOutOnlyWhileTheEstimateIsShown()
    {
        var materials = Source("EstimateView.Materials.cs");
        var load = materials[materials.IndexOf("private async Task LoadMaterialsAsync(bool force = false", StringComparison.Ordinal)..
            materials.IndexOf("private void MaterialsPrepareCache()", StringComparison.Ordinal)];
        // A prepared tab is left to the explicit open; the legacy route never prepares one.
        Assert.Contains("if (prewarm && MaterialsPreparedCurrent) return;", load);
        Assert.Contains("if (prewarm && readNonce is null) return;", load);
        Assert.Contains("bool OwnerMode() => _visibleEstimateMode == \"materials\" || prewarm && _visibleEstimateMode == \"estimate\";",
            load);
        // One owned read for the explicit open and the preparation alike.
        Assert.Equal(1, load.Split("RunOwnedSchema32Async").Length - 1);
        Assert.Equal(1, load.Split("ReadScopedMaterialsSnapshot(").Length - 1);
        var idle = load.IndexOf("await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);", StringComparison.Ordinal);
        var publish = load.IndexOf("PublishScopedMaterialsSnapshot(scoped, prepared, expected,", StringComparison.Ordinal);
        Assert.True(idle >= 0 && publish > idle);
        var guard = load.IndexOf("bool ScopedLoadInvalid() =>", StringComparison.Ordinal);
        Assert.True(guard >= 0 && guard < idle);
        Assert.Contains("_detached || !OwnerMode() || expected != _serverRevision", load[guard..idle]);
        Assert.Contains("!ReferenceEquals(displayed, _estimate) || !ReferenceEquals(owner, _scopedCursor)", load[guard..idle]);
        Assert.Contains("Volatile.Read(ref _pendingWrites) != 0 || HasGridEdit(MaterialsGrid);", load[guard..idle]);
        Assert.Contains("if (ScopedLoadInvalid()) return;", load[(idle + 1)..publish]);
        var tail = load[(publish + 1)..];
        Assert.Contains("if (prewarm && _visibleEstimateMode == \"estimate\") LayoutPreparedMaterials();", tail);

        var feed = Source("EstimateView.ScopedMaterialsFeed.cs");
        Assert.Contains("long pricePreviewReadback = 0, bool prewarm = false", feed);
        Assert.Contains("(_visibleEstimateMode == \"materials\" || prewarm && _visibleEstimateMode == \"estimate\") &&", feed);

        var view = Source("EstimateView.xaml.cs");
        // Natural wake points only: publication, return to the estimate,
        // or completion of its editor when the first idle was blocked.
        Assert.Equal(3, view.Split("ScheduleMaterialsPrewarm();").Length - 1);
        Assert.Contains("if (ReferenceEquals(grid, EstimateGrid)) ScheduleMaterialsPrewarm();", view);
        var modeSwitch = view.IndexOf("if (_visibleEstimateMode == \"estimate\") ScheduleMaterialsPrewarm();", StringComparison.Ordinal);
        var published = view.LastIndexOf("ScheduleMaterialsPrewarm();", StringComparison.Ordinal);
        Assert.True(modeSwitch >= 0 && published > modeSwitch, "The publication tail schedules after the mode switch");
        Assert.Contains("ScheduleCellRecoveryReport();", view[(published - 160)..published]);
        Assert.Contains("UpdateUndoButtons();", view[(published - 80)..published]);
        // Leaving the tab still collapses it; the hidden layout is never shown by the mode switch.
        var selectedMode = view.IndexOf("_visibleEstimateMode = mode;", StringComparison.Ordinal);
        var visibility = view.IndexOf("MaterialsPanel.Visibility = mode == \"materials\" ? Visibility.Visible : Visibility.Collapsed;", StringComparison.Ordinal);
        Assert.True(selectedMode >= 0 && visibility > selectedMode, "The selected mode is published before its exact visibility mapping");
    }

    [Fact]
    public void PendingAcceptedMaterialsBorrowsTheExistingTaskAndOnlyItsExactCompletedNativePacket()
    {
        var prewarm=Source("EstimateView.Materials.Prewarm.cs");
        var packet=prewarm.Split("private static SqlFeedSnapshot.OwnedProjectionCheckpoint? MatchAcceptedPrewarmPacket(")[1]
            .Split("private async Task<bool> TryAdoptMaterialsPrewarmAsync(")[0];
        foreach(var guard in new[]{"prewarm.Read.IsCompletedSuccessfully","ReferenceEquals(snapshot,prewarm.Read.Result)",
            "checkpoint.MatchesDisplayFloor(floor,kinds)","!snapshot.HistoryLost","ReferenceEquals(snapshot.Cursor,checkpoint.Cursor)",
            "snapshot.EnabledKinds.SetEquals(prewarm.Kinds)","!snapshot.Data.Locked"}) Assert.Contains(guard,packet);
        var loan=prewarm.Split("private async Task<bool> TryAdoptMaterialsPrewarmAsync(")[1].Split("private bool NeedsMaterialsPrewarm(")[0];
        foreach(var guard in new[]{"Accepted:[var input],FinancialRootBasis:null,LinkedPriceSeries:null,Arrival:null",
            "input.Field is not (\"qty\" or \"price\")","UnsignedMaterialOwner(input.Command,_contractId)",
            "ReferenceEquals(prewarm.Document,burst.Document)","ReferenceEquals(prewarm.Owner,_scopedCursor)",
            "prewarm.Nonce==burst.Nonce","prewarm.Connection==burst.Connection","prewarm.Session==tab.DisplaySession",
            "prewarm.Kinds.SetEquals(kinds) && kinds.SetEquals(live)","visit==unchecked(prewarm.Visit+1)",
            "ReferenceEquals(prewarm,_materialsAcceptedPrewarm)","prewarm.Version==_materialsLoadVersion",
            "MaterialsGrid is {ItemsSource:null}","_scopedMaterialsCursor is null","!prewarm.Read.IsCompleted)return",
            "snapshot=await prewarm.Read.WaitAsync(token)","if(ReferenceEquals(prewarm.AcceptedFormatterOwner,waitingOwner))prewarm.AcceptedFormatterOwner=null",
            "if(!OwnColdRead())return false;","MatchAcceptedPrewarmPacket(prewarm,snapshot,burst.Cursor,tab.DisplayKinds)",
            "tab.ColdMaterialsRead=(checkpoint,visit)","tab.ColdMaterials=snapshot.Data"}) Assert.Contains(guard,loan);
        Assert.DoesNotContain("RunOwnedSchema32Async",loan);
        Assert.DoesNotContain("Task.Run",loan);
        Assert.DoesNotContain("Delay(",loan);
        var awaitNative=loan.IndexOf("snapshot=await prewarm.Read.WaitAsync(token)",StringComparison.Ordinal);
        var checkedAgain=loan.IndexOf("if(!OwnColdRead())return false;",awaitNative,StringComparison.Ordinal);
        var publish=loan.IndexOf("tab.ColdMaterialsRead=(checkpoint,visit)",StringComparison.Ordinal);
        Assert.True(awaitNative>=0 && checkedAgain>awaitNative && publish>checkedAgain);
        var accepted=Source("EstimateView.AcceptedMoney.cs");
        var adopt=accepted.IndexOf("await TryAdoptMaterialsPrewarmAsync(tab,Current,token)",StringComparison.Ordinal);
        var cold=accepted.IndexOf("cold = tab.ColdDisplay = CaptureAcceptedColdTarget",adopt,StringComparison.Ordinal);
        Assert.True(adopt>=0 && cold>adopt);
        Assert.Contains("if(!Current())return;",accepted[adopt..cold]);
        Assert.Contains("ReuseAcceptedColdRead(tab.ColdMaterialsRead,burst.Cursor,kinds,visit)",accepted);
        var load=Source("EstimateView.Materials.cs");
        var obsolete=load.IndexOf("AcceptedFormatterOwner:{} waiting",StringComparison.Ordinal);
        var format=load.IndexOf("var (prepared, supplierMatches) =",obsolete,StringComparison.Ordinal);
        Assert.True(obsolete>=0 && format>obsolete);
        Assert.Contains("loanVersion==version && ReferenceEquals(loanRead,read) && read.IsCompletedSuccessfully && waiting(scoped)",load[obsolete..format]);
        Assert.Contains("earlyCancel?.Cancel();",load[obsolete..format]); // formatter, not shared SQL
        Assert.DoesNotContain("_materialsLoadRequest.Cancel()",load[obsolete..format]);
    }

    [Fact]
    public void OfflineHarnessRunsThePrewarmLayoutAndGateChecksWithoutSql()
    {
        const string directory = "tests/GmcSmeta.App.Checks/";
        var program = File(Path.Combine(directory, "Program.cs"));
        Assert.Contains("if (args is [\"--materials-prewarm-check\"])", program);
        var offline = program[program.IndexOf("private static void RunOfflineChecks()", StringComparison.Ordinal)..];
        Assert.Contains("MaterialsPrewarmChecks.Run();", offline);
        var check = File(Path.Combine(directory, "MaterialsPrewarmChecks.cs"));
        // The user profile and the server stay untouched: an isolated settings folder, and the
        // owned read stops at fixture admission for the imitated binding.
        Assert.Contains("EstimateUiSettings.CheckProfileDirectory = profile;", check);
        Assert.Contains("Initial Catalog=GmcSmeta_MaterialsPrewarm;", check);
        Assert.Contains("page.RetentionCostMode(\"materials\");", check);
        Assert.Contains("Call(\"LayoutPreparedMaterials\");", check);
        var noSynchronousLayout = check.IndexOf("Hidden prewarm must not realize rows synchronously", StringComparison.Ordinal);
        Assert.True(noSynchronousLayout >= 0);
        Assert.Contains("Settle(page);", check[noSynchronousLayout..]);
        Assert.Contains("ReferenceEquals(grid.ItemContainerGenerator.ContainerFromItem(pair.Item), pair.Row)", check);
        // The regression of the schedule point: the publication tail runs while its read is active.
        Assert.Contains("SetFlag(\"_refreshing\", true);", check);
        Assert.Contains("Call(\"ScheduleMaterialsPrewarm\");", check);
        Assert.Contains("\"The preparation scheduled by a publication must start once the estimate settles\"", check);
    }

    [Fact]
    public void CompanyPaletteLoanBelongsOnlyToSettledFirstParentPublicationAndExactNativeFloor()
    {
        var palette=Source("EstimateView.Materials.Palette.cs");
        var gate=palette.Split("private MaterialsPaletteLoan? CaptureMaterialsPaletteLoan()")[1]
            .Split("private static bool MatchesMaterialsPaletteRoot(")[0];
        foreach(var guard in new[]{"_materialsData is not null","_materialsFeedBasis is not null",
            "_materialsFeedObserved is not null","_scopedMaterialsPalette is not null",
            "_materialsSupplierPublication is not null","_scopedCursor is not { IsPartial:false } owner","_scopedFeedKinds",
            "_scopedCells is not { } cells","!ScopedEstimateReady(document)","!CanTransferDocument",
            "HasScopedCloseBarrier","_reloadAfterAttach","_reloadTimer.IsEnabled",
            "_scopedWritePending","_scopedCellBurst is not null","_scopedConfirmedReadback is not null",
            "_scopedUnresolved is not null","HasActiveCostGridEdit()",
            "main.IsCurrentEstimatePage(_contractId,_objectId,this)","CleanCompanyMaterialsPrewarmOwner(document,owner,nonce)"})
            Assert.Contains(guard,gate);
        Assert.DoesNotContain("ToDictionary",gate);
        Assert.DoesNotContain("RunOwnedSchema32",gate);
        var load=Source("EstimateView.Materials.cs");
        Assert.Contains("cleanPrewarm is null && !force && supplierRetry is null ? CaptureMaterialsPaletteLoan() : null",load);
        Assert.Contains("_scopedReadNonce != nonce || session != _scopedSession",load);
        Assert.Contains("!ReferenceEquals(paletteLoan.Cells,_scopedCells)",load);
        var feed=Source("EstimateView.ScopedMaterialsFeed.cs");
        Assert.Contains("checkpoint.MatchesDisplayFloor(held.Cursor,held.Kinds)",feed);
        Assert.Contains("articles?.LegalOwner==held.Identity && held.Identity.ContractId==contract",feed);
        Assert.Contains("common.Graph is {HasOtherContract:false} paletteGraph && paletteGraph.OwnerId==contract",feed);
        Assert.Contains("stageGroupHint.IsPhysicalStage,reusePalette,common.Graph,companyRootExclusion)",feed);
        // Existing poll/readback routes never pass a palette loan; the separate composed-plan operand carries no palette.
        Assert.Contains("companyFirstHint:companyFirstHint,derivedParent:derivedParent) : null",feed);
        Assert.DoesNotContain("MaterialsPaletteLoan",Source("EstimateView.ScopedMaterialsAckReadback.cs"));
    }

    [Fact]
    public void PaletteReuseRetainsRawRootRoleBudgetAndOriginalReaderForEveryUnresolvedCandidate()
    {
        var palette=Source("EstimateView.Materials.Palette.cs");
        var match=palette.Split("private static bool MatchesMaterialsPaletteRoot(")[1]
            .Split("private static void ChargeBorrowedPaletteColor(")[0];
        foreach(var guard in new[]{"row.ParentId is null && !row.IsAreaSummary","original.IsIndependentCompanyRootColor",
            "original.NoteOwner==owner","original.ProtocolEpoch==owner.ProtocolEpoch",
            "original.ObjectId==owner.ObjectId","original.ContractId==owner.ContractId",
            "original.PositionId==row.Id","original.SystemId==row.SystemId","Raw(\"name\",original.Name)",
            "Raw(\"unit\",original.Unit)","Raw(\"system_id\",SqlWriteValue.From(row.SystemId))",
            "Raw(\"parent_id\",SqlWriteValue.From(null))","Raw(\"stage_src\",SqlWriteValue.From(null))",
            "Raw(\"out_of_kp\",SqlWriteValue.From(false))","row.CostColor,StringComparison.Ordinal"})
            Assert.Contains(guard,match);
        var read=palette.Split("private static MaterialsPalette? ReadMaterialsPalette(")[1]
            .Split("private bool MaterialsColorSelectionReady(")[0];
        Assert.Contains("SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn, tx, SqlPositionFeedFields.Note, token)",read);
        Assert.Contains("Read(candidates.Where(p => !p.Work),loan)",read);
        Assert.Contains("rows.Take(SqlFeedSnapshot.MaxLargeRows + 1)",read);
        Assert.Contains("ChargeBorrowedPaletteColor(budget,original)",read);
        Assert.Contains("originals.TryAdd(row.Id,original)",read);
        Assert.Contains("else unresolved.Add(row.Id)",read);
        Assert.Contains("unresolved.Select(id => ((long)contract, id)).ToArray(), missingNotes, budget, token",read);
        Assert.Contains("company, cursor.ProtocolEpoch, materialsPalette:true",read);
        Assert.Contains("SqlPlainPositionRead.ReadSchema32EstimateColors(conn, tx,",read);
        Assert.Equal(1,read.Split("ReadSchema32EstimateColors").Length-1);
        Assert.Contains("new(cursor, originals)",read);
    }

    [Fact]
    public void PaletteAndCompleteCompanyPrewarmShareExactUnlinkedAgreementAndNativeOwnerProof()
    {
        var prewarm=Source("EstimateView.Materials.Prewarm.cs");
        var legal=prewarm.Split("private static bool CompanyMaterialsLegalMetadataMatches(DocRow doc)")[1]
            .Split("private SqlSectionIdentity? CleanCompanyMaterialsPrewarmOwner(")[0];
        foreach(var guard in new[]{"CompanyId:>0,Locked:false,IsKpArchived:false,StageOf:null",
            "StageRest:false,BaseContractId:null","doc.LegalIdentity is null","AgreementId:null,ActiveCard:false",
            "Number:\"\",Date:\"\",CompanyId:null,AnnexNumber:\"\""})
            Assert.Contains(guard,legal);
        var prior=prewarm.Split("private SqlSectionIdentity? CleanCompanyMaterialsPrewarmOwner(")[1]
            .Split("private SqlSectionIdentity? CleanCompanyMaterialsNativeOwner(")[0];
        Assert.Contains("CompanyMaterialsLegalMetadataMatches(_doc) && _doc.Id==_contractId && _doc.ObjectId==_objectId",prior);
        Assert.Contains("? CleanCompanyMaterialsNativeOwner(document,cursor,nonce):null",prior);
        Assert.DoesNotContain("legal.CompanyId==_doc.CompanyId",prewarm);
        Assert.DoesNotContain("CompanyMaterialsLegalMetadataMatches(DocRow doc)",Source("EstimateView.Materials.Palette.cs"));
        var native=prewarm.Split("private SqlSectionIdentity? CleanCompanyMaterialsNativeOwner(")[1]
            .Split("private bool CleanMaterialsPrewarmOwner(")[0];
        foreach(var guard in new[]{"ReferenceEquals(document,_estimate)","ReferenceEquals(cursor,_scopedCursor)",
            "_scopedReadNonce==nonce","OrdinaryEstimateMoneyOwner","_doc.CompanyId is >0",
            "SqlNoteWriteBaseline.IsIndependentNumericOwner(native)","native.CompanyId==_doc.CompanyId",
            "native.ContractId==_contractId","native.ObjectId==_objectId","native.ProtocolEpoch==cursor.ProtocolEpoch",
            "FinancialBasisCurrent(_scopedEstimateFinancial,cursor)","EstimateCells:true,SummaryLink:null",
            "HasCompleteNativeSnapshot:true,HasOtherContract:false,HasLinkedWarmTerms:false",
            "parent.Identity==native","parent.FixtureNonce==nonce","graph.OwnerId==native.ContractId"})
            Assert.Contains(guard,native);
        var retained=prewarm.Split("private bool CleanMaterialsPrewarmOwner(")[1]
            .Split("private MaterialsAcceptedPrewarm? CaptureCompletedCleanMaterialsPrewarm()")[0];
        // Noncompany clean packet semantics stay unchanged. A company packet
        // must have already captured its exact positive native owner.
        Assert.Contains("_doc.CompanyId is null",retained);
        Assert.Contains("? _doc.LegalIdentity is {AgreementId:null,AnnexNumber:\"\"} && held.CompanyOwner is null",retained);
        Assert.Contains(": held.CompanyOwner is {} company && company==CleanCompanyMaterialsPrewarmOwner(held.Document,held.Owner,held.Nonce)",retained);
        foreach(var guard in new[]{"ReferenceEquals(held.Document,document)","ReferenceEquals(held.Owner,_scopedCursor)",
            "held.Connection==_sqlConnectionString","held.Nonce==_scopedReadNonce","held.Session==_scopedSession",
            "held.Kinds.SetEquals(kinds)","!_scopedWritePending","_scopedConfirmedReadback is null","_scopedUnresolved is null",
            "!HasCellRecovery","!HasUnsettledCacheWrites","!HasActiveEstimateEdit()","!HasActiveCostGridEdit()",
            "_materialsData is null","_scopedMaterialsCursor is null","main.IsCurrentEstimatePage(_contractId,_objectId,this)"})
            Assert.Contains(guard,retained);
        var worker=prewarm.Split("private static ScopedMaterialsSnapshot? ReuseCompletedCleanMaterialsPrewarm(")[1]
            .Split("private static SqlFeedSnapshot.OwnedProjectionCheckpoint? MatchAcceptedPrewarmPacket(")[0];
        foreach(var guard in new[]{"current.MatchesDisplayFloor(held.Owner,held.Kinds)",
            "current.MatchesDisplayFloor(saved.Cursor,packet.EnabledKinds)","packet.Cells is null ? !packet.CellsRootBudgetExceeded",
            "ReferenceEquals(finance.Cursor,packet.Cursor)","native.FixtureNonce!=held.Nonce","native.SummaryLink is not null",
            "identity!=held.CompanyOwner","p.Value.NoteOwner!=identity","SqlLinkedFinancialGraph.HasOwnLeafTermsBasis(graph,identity)",
            "SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn,tx,fields,token)",
            "SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,held.Contract,token)!=identity",
            "SqlLinkedFinancialGraph.LiteralTermsCurrent(conn,tx,graph,token)","return packet;"})
            Assert.Contains(guard,worker);
        var workspace=File("src/GmcSmeta.Core/Domain/Workspace.cs");
        Assert.Contains("a.agreement_date,a.company_id,c.annex_number",workspace);
        Assert.Contains("LEFT JOIN dbo.agreements a ON a.id=c.agreement_id",workspace);
        Assert.Contains("CompanyId = reader.IsDBNull(13) ? null : SqlInteger.ReadInt64(reader, 13)",workspace);
        Assert.Contains("reader.IsDBNull(18) ? null : SqlInteger.ReadInt64(reader, 18)",workspace);
    }

    private static string File(string path)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Path.Exists(Path.Combine(root.FullName, path))) root = root.Parent;
        Assert.NotNull(root);
        return System.IO.File.ReadAllText(Path.Combine(root!.FullName, path));
    }

    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Path.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", name))) root = root.Parent;
        Assert.NotNull(root);
        return System.IO.File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name));
    }
}
