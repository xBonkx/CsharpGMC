using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialsSupplierActionSourceTests
{
    [Fact]
    public void BulkSameSupplierMembershipUsesOneNativeLookupPerSynchronousProof()
    {
        var supplier = AppResourceSource.ReadSource("EstimateView.Materials.Supplier.cs");
        var view = AppResourceSource.ReadSource("EstimateView.Materials.cs");
        var start = supplier.IndexOf("ScopedMaterialsSupplierGroupMembership(IReadOnlyCollection<MaterialsRow> rows)", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var helper = supplier[start..supplier.IndexOf("private long[]? ScopedMaterialsSupplierTargets(", start, StringComparison.Ordinal)];
        Assert.Contains("rows.Count < 8", helper);
        Assert.Contains("row.IsGroup && !row.IsSystemHeader && !row.IsSub", helper);
        Assert.Contains(".Skip(7).Any()", helper);
        Assert.Contains("var dependent = _materialsMode is \"sup\" or \"sup_same\";", helper);
        Assert.Contains("lookup ??= _materialsTop.ToLookup(", helper);
        Assert.Contains("MaterialsMerge.IdentityKey(p.Name, p.Unit), dependent ? p.Supplier : null", helper);
        Assert.Contains("p => p.Id))[(key, dependent ? supplier : null)]", helper);
        Assert.DoesNotContain("Distinct(", helper);
        Assert.DoesNotContain("_materialsVisibleRows", helper);

        var target = supplier[supplier.IndexOf("private long[]? ScopedMaterialsSupplierTargets(", StringComparison.Ordinal)..
            supplier.IndexOf("private SqlProcurementFieldCommand.SummaryFactWitness[]? MaterialSupplierFacts(", StringComparison.Ordinal)];
        Assert.Contains("groupMembership?.Invoke(key, row.Supplier) ?? _materialsTop.Where", target);
        Assert.Contains("string.Equals(p.Supplier, row.Supplier, StringComparison.Ordinal)", target);
        Assert.Contains("if (!peers.Order().SequenceEqual(ids)) return null;", target);
        Assert.Contains("original.ContractId == _contractId && original.ProtocolEpoch == cursor.ProtocolEpoch", target);
        Assert.Contains("row.MemberIds.All(id => Eligible(id) && _materialsById[id].ParentId is null)", target);

        var initial = view[view.IndexOf("private MaterialsRow[]? ScopedMaterialsSelection(", StringComparison.Ordinal)..
            view.IndexOf("private async Task SubmitScopedMaterialsSelectionAsync(", StringComparison.Ordinal)];
        Assert.Contains("field == \"supplier\" ? ScopedMaterialsSupplierGroupMembership(rows) : null", initial);
        Assert.Contains("supplierGroupMembership: groupMembership", initial);
        Assert.Contains("return targets.SetEquals(ids) ? rows : null;", initial);
        Assert.Contains("ScopedMaterialsSupplierTargets(row, cursor, supplierGroupCreation, companySupplierBatch, supplierGroupMembership)", view);

        var prepare = supplier[supplier.IndexOf("private SqlWritePreparedCommand PrepareScopedMaterialSupplier(", StringComparison.Ordinal)..
            supplier.IndexOf("private bool MultipleMaterialsSupplierGroups(", StringComparison.Ordinal)];
        Assert.Contains("var groupMembership = ScopedMaterialsSupplierGroupMembership(groups);", prepare);
        Assert.Contains("ScopedMaterialsSupplierTargets(group, basis.Cursor, groupMembership: groupMembership)", prepare);
        var dialog = supplier[supplier.IndexOf("bool GroupsCurrent()", StringComparison.Ordinal)..];
        Assert.Contains("if (!MultipleMaterialsSupplierGroups(selection, ids) || !ScopedMaterialsSupplierSelectedIds().SequenceEqual(ids)", dialog);
        Assert.Contains("!selection.Select(row => (row.Name, row.Unit)).SequenceEqual(groupKeys)) return false;", dialog);
        Assert.Contains("var groupMembership = ScopedMaterialsSupplierGroupMembership(selection);", dialog);
        Assert.Contains("groupMembership: groupMembership, companyBatch: companyGroup", dialog);
        Assert.Contains("GroupsCurrent() &&", dialog);
    }

    [Fact]
    public void BulkSupplierMembershipLookupMatchesOrdinalNativeScanWithHiddenAndDuplicateRoots()
    {
        var regular = Enumerable.Range(1, 10000).Select(i =>
            (Id: (long)i, Name: (string?)$"item {i % 1000}", Unit: (string?)"ea",
                Supplier: (string?)(i % 2 == 0 ? "A" : "a"), Parent: (long?)null));
        (long Id, string? Name, string? Unit, string? Supplier, long? Parent)[] special =
        [
            (31001, " Valve ", " EA ", "A", null),
            (31001, "valve", "ea", "A", null),
            (31002, "VALVE", "EA", "A", null),
            (31003, "valve", "ea", "a", null),
            (31004, "valve", "ea", null, null),
            (31005, "valve", "ea", "", null),
            (31006, "valve", "ea", "A", 31002),
            (31007, " valve  x ", "ea", "A", null),
            (31008, "valve x", "ea", "A", null),
            (31009, null, null, null, null)
        ];
        var frame = regular.Concat(special).Reverse().ToArray();
        (string? Name, string? Unit, string? Supplier)[] focused =
        [
            ("Valve", "ea", "A"), ("Valve", "ea", "a"), ("Valve", "ea", null),
            ("Valve", "ea", ""), ("Valve", "ea", " A "), ("Valve  X", "ea", "A"),
            ("Valve X", "ea", "A"), (" ", "", null), ("missing", "ea", "A")
        ];
        var queries = Enumerable.Range(0, 128).Select(i =>
            (Name: (string?)$" ITEM {i} ", Unit: (string?)" EA ", Supplier: (string?)(i % 2 == 0 ? "A" : "a")))
            .Concat(focused).ToArray();
        // Recreate membership after a modal: a previously hidden native peer
        // now makes the former exact selection incomplete. The child is not a root.
        var laterFrame = frame.Append((Id: 31010L, Name: (string?)"valve", Unit: (string?)"EA", Supplier: (string?)"A", Parent: (long?)null)).ToArray();
        foreach (var phase in new[] { frame, laterFrame })
        foreach (var dependent in new[] { false, true })
        {
            var roots = phase.Where(p => p.Parent is null).ToArray();
            int indexed = 0, scanned = 0;
            var lookup = roots.ToLookup(p =>
            {
                indexed++;
                return (MaterialsMerge.IdentityKey(p.Name, p.Unit), dependent ? p.Supplier : null);
            }, p => p.Id);
            foreach (var query in queries)
            {
                var key = MaterialsMerge.IdentityKey(query.Name, query.Unit);
                var expected = roots.Where(p =>
                {
                    scanned++;
                    return MaterialsMerge.IdentityKey(p.Name, p.Unit) == key &&
                        (!dependent || string.Equals(p.Supplier, query.Supplier, StringComparison.Ordinal));
                }).Select(p => p.Id).Order().ToArray();
                var actual = lookup[(key, dependent ? query.Supplier : null)].Order().ToArray();
                Assert.Equal(expected, actual);
                if (query == focused[0])
                {
                    Assert.Equal(2, actual.Count(id => id == 31001));
                    Assert.DoesNotContain(31006L, actual);
                    Assert.Equal(ReferenceEquals(phase, laterFrame), actual.Contains(31010L));
                    if (dependent)
                        Assert.Equal(ReferenceEquals(phase, laterFrame) ? new long[] { 31001L, 31001L, 31002L, 31010L } :
                            new long[] { 31001L, 31001L, 31002L }, actual);
                }
            }
            Assert.Equal(roots.Length, indexed);
            Assert.Equal(roots.Length * queries.Length, scanned);
        }
    }

    [Fact]
    public void CompanyFirstSupplierUsesExactOrdinaryRootsOrCompleteSameGroups()
    {
        var supplier = AppResourceSource.ReadSource("EstimateView.Materials.Supplier.cs");
        var view = AppResourceSource.ReadSource("EstimateView.Materials.cs");
        Assert.Contains("projectFirstCompanyAssignment: projectFirstAssignment && companyFirstHint", supplier);
        var selector = supplier[supplier.IndexOf("private bool ScopedMaterialsCompanyFirstBatch(", StringComparison.Ordinal)..
            supplier.IndexOf("private static bool ScopedMaterialsIndependentComponent(", StringComparison.Ordinal)];
        Assert.Contains("_doc is not { Kind: \"kp\", CompanyId: > 0, Locked: false, IsStage: false, StageRest: false, BaseContractId: null }", selector);
        Assert.Contains("Directory: not null", selector);
        Assert.Contains("source is { ParentId: null, IsAreaSummary: false }", selector);
        Assert.Contains("absent.MaterialCompanyId == company", selector);
        Assert.Contains("existing.MaterialCompanyId == company", selector);
        Assert.Contains("rows.Length == ids.Length && rows.All", selector);
        Assert.Contains("HasChildren: false", selector);
        Assert.Contains("row.PositionId == source.Id && Eligible(source)", selector);
        Assert.Contains("if (_materialsMode == \"same\" && rows.All", selector);
        Assert.Contains("members.Length == ids.Length && selected.SetEquals(members)", selector);
        Assert.Contains("!_materialsById.Values.Any(p => p.ParentId is long parent && selected.Contains(parent))", selector);
        Assert.Contains("members.All(id => _materialsById.TryGetValue(id, out var source) && Eligible(source))", selector);
        Assert.Contains("if (mixed && _materialsMode != \"kp\") return false;", selector);
        Assert.Contains("FitsCreationScope(0, ids.Length, companyOwner: true)", selector);
        Assert.Contains("absent.MaterialCompanyId is null || companyBatch && _doc?.CompanyId == absent.MaterialCompanyId", supplier);
        var offer = supplier[supplier.IndexOf("private SupplierNameOffer MaterialsSupplierNameOffer(", StringComparison.Ordinal)..
            supplier.IndexOf("private SqlWritePreparedCommand? PrepareSupplierNameOffer(", StringComparison.Ordinal)];
        Assert.Contains("firstBatch?.Any(absence => absence.MaterialCompanyId is not null) == true", offer);
        Assert.Contains("if (companyFirst && !ScopedMaterialsCompanyFirstBatch(basis, selection, ids)) firstBatch = null;", offer);
        Assert.Contains("return new(first, groupKey, mixed, groupKeys, firstBatch, existing, existingComponent);", offer);
        var writer = File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(), "..", "GmcSmeta.Core", "Db", "SqlMaterialSupplierCreateCommand.cs"));
        Assert.Contains("companyBatch && !FitsCreationScope(0, targets.Length, companyOwner: true)", writer);
        Assert.Contains("row.MaterialCompanyId != first.MaterialCompanyId", writer);
        Assert.Contains("RequireOriginal(nonce, target, companyBatch: companyBatch,", writer);
        Assert.Contains("SqlCostGroupOriginal.FromOwnedMaterialSupplierGroups(targets, sameGroups)", writer);
        var prepare = supplier[supplier.IndexOf("private SqlWritePreparedCommand? PrepareSupplierNameOffer(", StringComparison.Ordinal)..
            supplier.IndexOf("private long[]? ScopedInlineMaterialSupplierTargets(", StringComparison.Ordinal)];
        Assert.Contains("if (!resolved && directory.Any(s => string.Equals(s.Name.Trim(), input, StringComparison.OrdinalIgnoreCase)))", prepare);
        Assert.Contains("throw new SqlWriteDependencyException", prepare);
        Assert.Contains("if (first.MaterialCompanyId is not null && !ScopedMaterialsCompanyFirstBatch(basis, selection, ids))", prepare);
        Assert.Contains("var (first, group, mixed, groups, batch, existing, component) = offer;", prepare);
        Assert.Contains("else if (batch is not null)", prepare);
        Assert.Contains("SqlMaterialSupplierCreateCommand.CreateBatchByName(nonce, batch, input, operation, _scopedSession, group, groups)", prepare);
        Assert.Contains("var offer = MaterialsSupplierNameOffer(basis, selection, ids);", supplier);
        Assert.Contains("PrepareSupplierNameOffer(writeNonce, basis, selection, ids, offer, dialog.Value)", supplier);
        // An invalid company offer cannot fall back to creating an absent
        // procurement through the existing-field adapter.
        var existingWriter = supplier[supplier.IndexOf("private SqlWritePreparedCommand PrepareScopedMaterialSupplier(", StringComparison.Ordinal)..];
        Assert.Contains("if (ids.Any(id => !basis.Originals.ContainsKey(id)))", existingWriter);
        Assert.Contains("throw new SqlWriteDependencyException(ids.Any(basis.Absent.ContainsKey)", existingWriter);
        Assert.Contains("companySupplierBatch: companyBatch", view);
        Assert.Contains("if (companyBatch) rows = physicalRows", view);
        Assert.Contains("MenuSelectionCurrent()", supplier);
    }

    [Fact]
    public void SupplierRangeIgnoresOnlyDecorativeHeadersAndRetainsRawModalScope()
    {
        var view = AppResourceSource.ReadSource("EstimateView.Materials.cs");
        var supplier = AppResourceSource.ReadSource("EstimateView.Materials.Supplier.cs");
        var selection = view[view.IndexOf("private MaterialsRow[]? ScopedMaterialsSelection", StringComparison.Ordinal)..];
        var guard = selection[..selection.IndexOf("// A merged row keeps its whole-group proof", StringComparison.Ordinal)];
        Assert.Contains("field == \"supplier\" && supplierGroupCreation && _materialsMode == \"kp\"", guard);
        Assert.Contains("Kind: \"kp\", Locked: false, IsStage: false, StageRest: false, BaseContractId: null", guard);
        Assert.Contains("headerBasis.CanCreateSupplierRow && _doc.CompanyId is null", guard);
        Assert.Contains("ids.All(id => headerBasis.Absent.TryGetValue(id, out var missing)", guard);
        Assert.Contains("var physicalRows = hasSupplierHeading ? rows.Where(row => !row.IsSystemHeader).ToArray() : rows;", guard);
        Assert.Contains("physicalRows.All(row => !row.IsGroup && !row.IsSub)", guard);
        Assert.Contains("ScopedMaterialsCompanyFirstBatch(companyBasis, physicalRows, ids)", guard);
        var targets = selection[..selection.IndexOf("private async Task SubmitScopedMaterialsSelectionAsync", StringComparison.Ordinal)];
        Assert.Contains("if (ScopedMaterialsTargets(row, field, visibleRows: visible,", targets);
        Assert.Contains("return targets.SetEquals(ids) ? rows : null;", targets);
        Assert.Contains("(!source.Work || source.ParentId is null) && !source.IsAreaSummary", supplier);
        Assert.Contains("original.ProcurementId == source.NativeProcurementId", supplier);
        Assert.Contains("original.NativeParentId == source.ParentId && original.LegalOutOfKp != true", supplier);
        Assert.Contains("physicalRows.Length == ids.Length", guard);
        Assert.Contains("ids.All(id => headerBasis.Originals.TryGetValue(id, out var existing)", guard);
        Assert.Contains("NativeParentId: null, LegalOwner: null, LegalBase: null, DocumentLocked: false", guard);
        Assert.Contains("existing.MaterialCompanyId == _doc.CompanyId", guard);
        Assert.Contains("rows = physicalRows", guard);
        Assert.Contains("var menuSelection = GridSelectionScope.Rows(MaterialsGrid)", supplier);
        Assert.Contains("GridSelectionScope.MatchesRows(MaterialsGrid, menuSelection)", supplier);
        Assert.Contains("!current.SequenceEqual(selection, ReferenceEqualityComparer.Instance)", supplier);
    }

    [Fact]
    public void SupplierDialogRequiresExactDisplayedGroupAfterConfirmation()
    {
        const string relative = "src/GmcSmeta.App/EstimateView.Materials.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var start = source.IndexOf("private async void MaterialsSupplier_Click", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var dialog = source.IndexOf("dialog.ShowDialog()", start, StringComparison.Ordinal);
        var dispatch = source.IndexOf("await QueueMaterialsCells(\"Поставщик\"", start, StringComparison.Ordinal);
        Assert.True(dialog > start && dispatch > dialog);
        var capture = source[start..dialog];
        var guard = source[dialog..dispatch];
        Assert.Contains("if (_scopedReadNonce is not null)", capture);
        Assert.Contains("var displayedRows = _materialsVisibleRows;", capture);
        Assert.Contains("GridSelectionScope.Rows(grid).OfType<MaterialsRow>().ToArray()", capture);
        Assert.Contains("_scopedReadNonce is not null || !CanContinueMaterialsWrite", guard);
        Assert.Contains("!ReferenceEquals(displayedRows, _materialsVisibleRows)", guard);
        Assert.Contains("!ReferenceEquals(displayedData, _materialsData)", guard);
        Assert.Contains("displayedMode != _materialsMode", guard);
        Assert.Contains("displayedOrder != _materialsOrderVersion", guard);
        Assert.Contains(".SequenceEqual(selectedRows, ReferenceEqualityComparer.Instance)", guard);
        Assert.Contains("MaterialsSelectedIds().OrderBy", guard);

        var owned = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.App/EstimateView.Materials.Supplier.cs"));
        var feed = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.App/EstimateView.ScopedMaterialsFeed.cs"));
        Assert.Contains("ReadScopedMaterialsSuppliers(conn, tx, contract, data, cursor, enabledKinds, token, companyFirstHint,companyRootExclusion)", feed);
        Assert.Contains("_scopedMaterialsSupplier = scoped.Suppliers", feed);
        Assert.Contains("SqlProcurementFeedProjection.CaptureEligibleOwned", owned);
        Assert.Contains("existingIds.Length>SqlNoteWriteBaseline.MaxRefreshPositions", owned);
        Assert.Contains("!data.Locked && !cursor.IsPartial && companyFirstHint && companyRootExclusion is {} company", owned);
        Assert.Contains("company.ExcludesMaterials(conn,tx,cursor.ProtocolEpoch,existingIds.Select(id=>((long)contract,id)).ToArray())", owned);
        Assert.Contains("CaptureCompanyMaterialsOpening(conn,tx,contract,existingIds,token,budget,fields,", owned);
        Assert.Contains("companyRootExclusion!,cursor.ProtocolEpoch,materialMarkup:markup", owned);
        Assert.Contains("existingIds.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions).SelectMany", owned);
        Assert.Contains("foreach(var original in materialOriginals)", owned);
        Assert.Contains("original.ProtocolEpoch != cursor.ProtocolEpoch || original.ContractId != contract", owned);
        Assert.Contains("ReferenceEquals(basis.Cursor, cursor)", owned);
        Assert.Contains("original.SupplierName ?? \"\", source.Supplier", owned);
        Assert.Contains("original.ProcurementId == source.NativeProcurementId", owned);
        Assert.Contains("p.NativeProcurementId is > 0", owned);
        Assert.Contains("SqlPositionFeedFields.Supplier | SqlPositionFeedFields.FactCost", owned);
        Assert.Contains("token, budget, fields, materialSupplier: true", owned);
        Assert.Contains("original.Field == SqlProcurementField.Supplier", owned);
        Assert.Contains("original.NativeParentId == source.ParentId", owned);
        Assert.Contains("root.ParentId is null && root.SystemId == source.SystemId", owned);
        Assert.Contains("row.IsSub == (_materialsById[row.PositionId].ParentId is not null)", owned);
        Assert.Contains("!row.MemberIds.All(id => Eligible(id) && _materialsById[id].ParentId is null)", owned);
        Assert.Contains("row.IsSub && field is not (\"unit\" or \"qty\" or \"purchase_price\" or \"cost_price\" or \"cost_note\" or \"cost_color\" or \"supplier\")", source);
        Assert.Contains("captureProcurementIdentity: financial || enabledKinds.Contains(SqlProcurementFieldCommand.FixtureKind)", feed);
        Assert.Contains("_materialsMode != \"same\"", owned);
        Assert.Contains("SequenceEqual(ids)", owned);
        Assert.Contains("AssignOwnedMaterialSupplier(nonce", owned);
        Assert.Contains("SqlSupplierChoice.TryResolveDirectoryName", owned);
        Assert.DoesNotContain("SetSupplierBatch", owned);
        Assert.Contains("await AssignScopedMaterialsSupplierAsync()", capture);
        Assert.Contains("editor.Field == \"supplier\" && !ReferenceEquals(editor.SupplierBasis", source);
        var clearStart = source.IndexOf("private async Task ClearMaterialsAsync", StringComparison.Ordinal);
        var clearCapture = source.IndexOf("var supplierContextCurrent = field == \"supplier\" ? CaptureScopedMaterialsSupplierContext() : null", clearStart, StringComparison.Ordinal);
        var clearConfirm = source.IndexOf("MessageBox.Show", clearStart, StringComparison.Ordinal);
        var clearGuard = source.IndexOf("supplierContextCurrent?.Invoke() == false", clearConfirm, StringComparison.Ordinal);
        var clearDispatch = source.IndexOf("await SubmitScopedMaterialsSelectionAsync", clearConfirm, StringComparison.Ordinal);
        Assert.True(clearStart >= 0 && clearStart < clearCapture && clearCapture < clearConfirm &&
            clearConfirm < clearGuard && clearGuard < clearDispatch);
        Assert.Contains("!current.SequenceEqual(selection, ReferenceEqualityComparer.Instance)", source[clearGuard..clearDispatch]);
        Assert.Contains("MessageBoxResult.No", source[clearConfirm..clearGuard]);
        Assert.Contains("var contextCurrent = CaptureScopedMaterialsSupplierContext()", owned);
        Assert.Contains("if (!contextCurrent()", owned);
        Assert.Contains("ReferenceEquals(owner, Window.GetWindow(this))", owned);
        Assert.Contains("ReferenceEquals(basis, _scopedMaterialsSupplier)", owned);
        Assert.Contains("ReferenceEquals(data, _materialsData)", owned);
        Assert.Contains("ReferenceEquals(visible, _materialsVisibleRows)", owned);
        Assert.Contains("ReferenceEquals(grid, MaterialsGrid)", owned);
        Assert.Contains("nonce == _scopedReadNonce", owned);
        Assert.Contains("revision == _materialsRevision", owned);
        Assert.Contains("mode == _materialsMode", owned);
        Assert.Contains("order == _materialsOrderVersion", owned);
        Assert.Contains("visit == _materialsFeedVisit", owned);
        Assert.Contains("generation == _materialsLoadVersion", owned);
        Assert.Contains("contract == _contractId", owned);
        Assert.Contains("connection == _sqlConnectionString", owned);
        Assert.Contains("!current.SequenceEqual(selection, ReferenceEqualityComparer.Instance)", owned);
        Assert.Contains("await SubmitScopedMaterialsSelectionAsync(\"supplier\"", owned);
    }
    [Fact]
    public void SupplierDialogAndScopedMenuUseExactSupplierSelectionIncludingComponents()
    {
        const string app = "src/GmcSmeta.App";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, app))) root = root.Parent;
        Assert.NotNull(root);
        string Read(string file) => File.ReadAllText(Path.Combine(root!.FullName, app, file));
        var owned = Read("EstimateView.Materials.Supplier.cs");
        var view = Read("EstimateView.Materials.cs");
        Assert.Contains("ScopedMaterialsSupplierSelectedIds() => MaterialsClearIds(\"supplier\", null)", owned);
        Assert.Contains("var ids = ScopedMaterialsSupplierSelectedIds()", owned);
        Assert.Contains("!ScopedMaterialsSupplierSelectedIds().SequenceEqual(ids)", owned);
        Assert.Contains("scoped ? MaterialsEditPolicy.ClearIds(\"supplier\", selection.Select(SelectionRow)) : []", view);
        Assert.Contains("ScopedMaterialsSupplierActionSelection(supplierIds)", view);
        Assert.Contains("ScopedMaterialsSupplierActionSelection(ids) is not { } current", owned);
        Assert.Contains("rows.Length != 1 && rows.Any(row => row.IsSub)", owned);
        Assert.Contains("_materialsMode == \"sup_same\" && rows.Any(row => row.IsGroup || !row.IsSub) &&", owned);
        Assert.Contains("ScopedMaterialsClearableComponent(basis, row.PositionId)", owned);
        Assert.Contains("ScopedMaterialsSupplierClearOnly(menuSupplierBasis, supplierIds)", view);
        Assert.Contains("ReadOrdinaryComponentSupplierEligibility", owned);
        Assert.Contains("ids.All(basis.OrdinaryComponentSupplierEligibility.Contains)", owned);
        Assert.Contains("CanAssignOrdinaryExistingComponentBatch", owned);
        Assert.Contains("!ScopedMaterialsOrdinaryComponentBatch(menuSupplierBasis, supplierIds, supplierSelection)", view);
        Assert.Contains("ordinaryComponentBatch: true", owned);
        Assert.Contains("MaterialsSupplier_Click, \"Building\", supplierCurrent", view);
        Assert.Contains("await ClearMaterialsAsync(\"supplier\", \"поставщика\", ids, _materialsRevision, null)", owned);
        var choose = owned.IndexOf("if (ScopedMaterialsSupplierClearOnly(basis, ids) && !ordinaryComponentBatch)", StringComparison.Ordinal);
        var prompt = owned.IndexOf("var dialog = new PromptDialog", StringComparison.Ordinal);
        Assert.True(choose >= 0 && choose < prompt);
        Assert.Contains("NativeParentId: not null, LegalOwner: not null", owned[owned.IndexOf("private static bool ScopedMaterialsSupplierClearOnly",
            StringComparison.Ordinal)..choose]);
    }

    [Fact]
    public void SupplierOnlyViewUsesTheSameExactTransitionForExplicitExistingRoots()
    {
        const string relative = "src/GmcSmeta.App/EstimateView.Materials.Supplier.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root.FullName, relative));
        var prepare = source[source.IndexOf("private SqlWritePreparedCommand PrepareScopedMaterialSupplier", StringComparison.Ordinal)..
            source.IndexOf("private Func<bool> CaptureScopedMaterialsSupplierContext", StringComparison.Ordinal)];
        var admission = prepare.IndexOf("if (ids.Any(id => !basis.Originals.ContainsKey(id)))", StringComparison.Ordinal);
        var mode = prepare.IndexOf("var supplierGroupedRoots = _materialsMode == \"sup_same\" || _materialsMode == \"kp\" || _materialsMode == \"sup\" && !basis.Locked;", StringComparison.Ordinal);
        var arm = prepare.IndexOf("if (explicitRoots || (_materialsMode is \"sup\" or \"sup_same\" && groups.Count != 0))", StringComparison.Ordinal);
        var snapshot = prepare.IndexOf("var peers = _materialsTop.Where", StringComparison.Ordinal);
        var transition = prepare.IndexOf("SupplierTransition.CreateMultiple(peers, rootTargets, choice, absentPeers)", StringComparison.Ordinal);
        Assert.True(admission >= 0 && mode > admission && arm > mode && snapshot > arm && transition > snapshot);
        Assert.Contains("supplierGroupedRoots && groups.Count == 0 && ids.Length > 0", prepare);
        Assert.Contains("explicitRootIds.Length > 0", prepare);
        Assert.Contains("explicitRootIds.Length > 0 &&", prepare);
        Assert.Contains("explicitRootIds.Contains(id)", prepare);
        Assert.Contains(".Select(row => row.Supplier).Append(target)", prepare);
        Assert.Contains("selectedOriginals = ids.Select(id => basis.Originals[id]).ToArray()", prepare);
        Assert.Contains("MaterialSupplierFacts(basis, selectedOriginals)", prepare);
        Assert.Contains("selectedOriginals, Guid.NewGuid(), _scopedSession, choice, Guid.NewGuid(), keys, transition, exactFacts: facts", prepare);
    }

    [Fact]
    public void SupplierOnlyReparentingChangesBothHeaderTotalsWithoutChangingFactOrPlan()
    {
        static CostMaterialsPosition Row(long id, string supplier, decimal? fact, decimal? plan) =>
            new(id, 10, null, "Одинаковый материал", "шт", 2m, 0m, plan, fact, supplier, "", "", false);
        var selected = Row(1, "A", fact: 2m, plan: 100m);
        var oldPeer = Row(2, "A", fact: null, plan: 4m);
        var newPeer = Row(3, "B", fact: 0m, plan: 200m);
        var moved = selected with { Supplier = "B" };
        var before = GmcSmeta.Core.Domain.MaterialsProjection.SupplierGroups([selected, oldPeer, newPeer]).ToArray();
        var after = GmcSmeta.Core.Domain.MaterialsProjection.SupplierGroups([moved, oldPeer, newPeer]).ToArray();
        Assert.Equal(new[] { "A", "B" }, after.Select(g => g.Supplier).ToArray());
        Assert.Equal(new[] { 12m, 0m }, before.Select(g => g.Cost).ToArray());
        Assert.Equal(new[] { 8m, 4m }, after.Select(g => g.Cost).ToArray());
        Assert.Equal(new[] { 2L }, after[0].Members.Select(row => row.Id).ToArray());
        Assert.Equal(new[] { 1L, 3L }, after[1].Members.Select(row => row.Id).ToArray());
        Assert.Same(oldPeer, Assert.Single(after[0].Members));
        Assert.Same(newPeer, after[1].Members[1]);
        Assert.Equal(selected, moved with { Supplier = selected.Supplier });
    }

    [Fact]
    public void SupplierSameTransitionCarriesDistinctProofsIntoApplyReadbackAndInverse()
    {
        const string relative = "src/GmcSmeta.Core/Db/SqlProcurementFieldCommand.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var writer = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var owned = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.App/EstimateView.Materials.Supplier.cs"));
        Assert.Contains("supplierTransition?.RequireCurrent(connection, transaction, after: false", writer);
        Assert.Contains("supplierTransition?.RequireCurrent(connection, transaction, after: true", writer);
        Assert.Contains("supplierTransition?.Reverse()", writer);
        Assert.Contains("_materialsTop.Where", owned);
        Assert.Contains("SqlCostGroupOriginal.SupplierTransition.CreateMultiple(peers, rootTargets, choice, absentPeers)", owned);
        Assert.Contains("var rootTargets = targets.Where(id => _materialsById[id].ParentId is null).ToHashSet()", owned);
        Assert.Contains("explicitRoots", owned);
        Assert.Contains("NativeParentId: null, LegalOutOfKp: not true", owned);
        Assert.Contains("explicitRootIds.Contains(id)", owned);
        Assert.Contains("ScopedMaterialsSupplierTargets(group, basis.Cursor, groupMembership: groupMembership) is not { } selected", owned);
        Assert.Contains("!selected.All(targets.Contains)", owned);
        Assert.Contains("groupIds.UnionWith(selected)", owned);
        Assert.Contains("sourceGroup.Any(row => !Equals(basis.Originals[row.Id].Value.Value, from.Id))", owned);
        Assert.Contains("affected.TryGetValue(MaterialsMerge.IdentityKey(p.Name, p.Unit)", owned);
        Assert.Contains("suppliers.Contains(p.Supplier)", owned);
        Assert.Contains("if (!basis.Locked && !targets.Contains(p.Id) && p.NativeProcurementId is null", owned);
        Assert.Contains("basis.Absent.TryGetValue(p.Id, out var absent)", owned);
        Assert.Contains("absentPeers.Add(absent);", owned);
        var core = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.Core/Db/SqlCostGroupOriginal.cs"));
        Assert.Contains("!Includes(row.Name, row.Unit, row.Supplier)", core);
        Assert.Contains("!Includes(name, unit, supplier)", core);
        Assert.Contains("cmd.Parameters.Add(parameters[index], SqlDbType.NVarChar, MaxKeyChars).Value = candidates[index]", core);
        Assert.Contains("new(contract, owner, epoch, locked, groups, after, before, targets, history: true)", core);
        var history = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.App/EstimateView.ScopedDiscount.cs"));
        var scopedRefusal = history.IndexOf("directConflict |= !unknown && execution is { State: SqlWriteExecutionState.Rejected, Conflict: null }", StringComparison.Ordinal);
        Assert.True(scopedRefusal >= 0);
        var predicate = history[scopedRefusal..history.IndexOf(';', scopedRefusal)];
        Assert.Contains("prepared.Adapter is SqlProcurementFieldCommand { MaterialSupplierTransition: not null }", predicate);
        Assert.Contains("BeforeInverseMembershipChangedException", predicate);
        Assert.Contains("journalOnly: false", predicate);
    }
    [Fact]
    public void SupplierSameTransitionUsesThePublishedMaterialsSnapshotNotAnEstimateSideRead()
    {
        const string app = "src/GmcSmeta.App";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, app))) root = root.Parent;
        Assert.NotNull(root);
        string Read(string file) => File.ReadAllText(Path.Combine(root!.FullName, app, file));
        var load = Read("EstimateView.Materials.cs");
        var feed = Read("EstimateView.ScopedMaterialsFeed.cs");
        var history = Read("EstimateView.ScopedDiscount.cs");

        Assert.Contains("MatchesMaterialSupplierPublication(scoped.Data, suppliers.Originals, suppliers.Absent", load);
        Assert.Contains("ReferenceEquals(supplierPublication, _materialsSupplierPublication)", load);
        Assert.Contains("PublishScopedMaterialsSnapshot(scoped, prepared, expected, supplierPublication, supplierMatches,", load);
        Assert.Contains("MaterialSupplierTransition: not null } } ? null", history);
        Assert.Contains("_materialsSupplierPublication = new(procurement, receipt)", history);
        Assert.Contains($"_materialsSupplierPublication is not null &&{Environment.NewLine}            adapter is SqlProcurementFieldCommand {{ MaterialSupplierTransition: not null }}", history);
        var idle = feed[feed.IndexOf("if (_materialsSupplierPublication is { } pending)", StringComparison.Ordinal)..
            feed.IndexOf("if (!CanPollScopedMaterials(foreground)", StringComparison.Ordinal)];
        Assert.Contains("!_materialsLoading && !_materialsBusy && _costTabSavingMode is null", idle);
        Assert.Contains("_scopedConfirmedReadback is null && !_saveAwaitingReadback", idle);
        Assert.Contains("await LoadMaterialsAsync(force: true, supplierRetry: pending)", idle);
        var settle = load[load.IndexOf("var retrySettled", StringComparison.Ordinal)..];
        Assert.Contains("ReferenceEquals(supplierRetry, _materialsSupplierPublication)", settle);
        Assert.Contains("retryVisit == _materialsFeedVisit", settle);
        Assert.Contains("ReferenceEquals(retryOwner, _scopedCursor)", settle);
        Assert.True(settle.IndexOf("request.Dispose();", StringComparison.Ordinal) <
            settle.IndexOf("if (retrySettled)", StringComparison.Ordinal));
        var retry = settle[settle.IndexOf("if (retrySettled)", StringComparison.Ordinal)..];
        Assert.Contains("_materialsSupplierPublication = null;", retry);
        Assert.Contains("ClearScopedEstimateHistory();", retry);
        var apply = feed.IndexOf("MaterialsRebuild(preserveRows: true,preferAddressedGroupPatch:preferAddressedGroupPatch)", StringComparison.Ordinal);
        Assert.True(apply >= 0);
        var recheck = feed.IndexOf("if (!PublicationCurrent()) return;", apply, StringComparison.Ordinal);
        Assert.True(apply < recheck);
        var evidence = feed.IndexOf("PublishScopedMaterialsEvidence(scoped);", recheck, StringComparison.Ordinal);
        Assert.True(recheck < evidence);
        var unlock = feed.IndexOf("_materialsSupplierPublication = null", evidence, StringComparison.Ordinal);
        Assert.True(evidence < unlock);
        Assert.Contains("if (!supplierMatches || scoped.HistoryLost)", feed);
    }

    [Theory]
    [InlineData("clear")]
    [InlineData("clear-no-op")]
    [InlineData("clear-peer-moved")]
    [InlineData("clear-peer-missing-procurement")]
    [InlineData("clear-with-absent-peer")]
    [InlineData("clear-absent-peer-created")]
    [InlineData("clear-absent-target")]
    [InlineData("ordinary")]
    [InlineData("explicit-root")]
    [InlineData("explicit-alone")]
    [InlineData("explicit-peer-moved")]
    [InlineData("explicit-subset")]
    [InlineData("explicit-subset-peer-moved")]
    [InlineData("clear-explicit-subset")]
    [InlineData("foreign-switch")]
    [InlineData("replaced-pk")]
    [InlineData("missing-row")]
    [InlineData("unexpected-row")]
    public void SupplierSameTransitionProvesBothGroupsAndReversesOnlyItsMembers(string shape)
    {
        var epoch = Guid.NewGuid();
        var members = new[]
        {
            new GmcSmeta.Core.Db.SqlCostGroupOriginal.SupplierTransition.Member(1, 10, 21, "Material", "ea", 31, "A"),
            new GmcSmeta.Core.Db.SqlCostGroupOriginal.SupplierTransition.Member(2, 20, 22, "Material", "ea", 31, "A"),
            new GmcSmeta.Core.Db.SqlCostGroupOriginal.SupplierTransition.Member(3, 10, 23, "Material", "ea", 32, "B")
        };
        var clear = shape.StartsWith("clear", StringComparison.Ordinal);
        if (clear) members[2] = members[2] with { Supplier = "", SupplierId = null };
        if (shape is "clear-with-absent-peer" or "clear-absent-peer-created" or "clear-absent-target")
            members[2] = members[2] with { Procurement = null };
        if (shape == "clear-no-op")
            members = members.Select(m => m with { Supplier = "", SupplierId = null }).Take(2).ToArray();
        if (shape == "explicit-alone") members = members.Take(1).ToArray();
        var explicitSubset = shape is "explicit-subset" or "explicit-subset-peer-moved" or "clear-explicit-subset";
        if (explicitSubset) members = [.. members, members[0] with { Id = 4, Procurement = 24 }];
        var targets = !explicitSubset && shape.StartsWith("explicit-", StringComparison.Ordinal)
            ? new HashSet<long> { 1 } : new HashSet<long> { 1, 2 };
        var sourceSupplier = shape == "clear-no-op" ? "" : "A";
        var desired = clear ? null : new GmcSmeta.Core.Db.SqlSupplierChoice(32, "B", epoch);
        // A grouped selection must still contain the whole source group.
        if (explicitSubset)
            Assert.Throws<GmcSmeta.Core.Db.SqlWriteDependencyException>(() =>
                GmcSmeta.Core.Db.SqlCostGroupOriginal.SupplierTransition.Create(5, 6, epoch, members,
                    targets, sourceSupplier, desired));
        if (shape == "clear-absent-target")
        {
            Assert.Throws<GmcSmeta.Core.Db.SqlWriteDependencyException>(() =>
                GmcSmeta.Core.Db.SqlCostGroupOriginal.SupplierTransition.CreateMultiple(5, 6, epoch,
                    members, new HashSet<long> { 1, 2, 3 }, desired));
            return;
        }
        var transition = shape is "clear-with-absent-peer" or "clear-absent-peer-created"
            ? GmcSmeta.Core.Db.SqlCostGroupOriginal.SupplierTransition.CreateMultiple(5, 6, epoch, members, targets, desired)
            : GmcSmeta.Core.Db.SqlCostGroupOriginal.SupplierTransition.Create(5, 6, epoch, members,
                targets, sourceSupplier, desired, allowPartialSource: explicitSubset);
        var after = members.Select(m => targets.Contains(m.Id) ? m with { Supplier = clear ? "" : "B", SupplierId = clear ? null : 32 } : m).ToList();
        if (shape == "explicit-peer-moved") after[1] = after[1] with { Supplier = "B", SupplierId = 32 };
        if (shape == "explicit-subset-peer-moved") after[3] = after[3] with { Supplier = "B", SupplierId = 32 };
        if (shape == "clear-absent-peer-created") after[2] = after[2] with { Procurement = 23 };
        if (shape == "clear-peer-moved") after[2] = after[2] with { Supplier = "A", SupplierId = 31 };
        if (shape == "foreign-switch") after[2] = after[2] with { Supplier = "A", SupplierId = 31 };
        if (shape == "replaced-pk") after[2] = after[2] with { Procurement = 24 };
        if (shape == "missing-row") after.RemoveAt(2);
        if (shape == "unexpected-row") after.Add(after[2] with { Id = 4, Procurement = 24 });
        System.Data.DataTable Table(IEnumerable<GmcSmeta.Core.Db.SqlCostGroupOriginal.SupplierTransition.Member> source, bool omitPeerProcurement = false)
        {
            var data = new System.Data.DataTable();
            foreach (var type in new[] { typeof(long), typeof(long), typeof(long), typeof(string), typeof(string),
                         typeof(long), typeof(string), typeof(Guid), typeof(long), typeof(bool) })
                data.Columns.Add(null, type);
            foreach (var row in source)
                data.Rows.Add(row.Id, row.System, omitPeerProcurement && row.Id == 3 ? null : row.Procurement,
                    row.Name, row.Unit, row.SupplierId, row.Supplier.Length == 0 ? null : row.Supplier, epoch, 6L, false);
            return data;
        }
        using var old = Table(members);
        using var oldReader = old.CreateDataReader();
        transition.RequireMembers(oldReader, after: false);
        using var current = Table(after, shape == "clear-peer-missing-procurement");
        using var currentReader = current.CreateDataReader();
        if (shape is not ("ordinary" or "explicit-root" or "explicit-alone" or "clear" or "clear-no-op" or
            "explicit-subset" or "clear-explicit-subset" or "clear-with-absent-peer"))
        {
            Assert.Throws<GmcSmeta.Core.Db.SqlWriteDependencyException>(() => transition.RequireMembers(currentReader, after: true));
            using var staleBefore = current.CreateDataReader();
            Assert.Throws<GmcSmeta.Core.Db.SqlCostGroupOriginal.SupplierTransition.BeforeInverseMembershipChangedException>(() =>
                transition.Reverse().RequireMembers(staleBefore, after: false));
            using var empty = current.Clone();
            using var cannotProveOwner = empty.CreateDataReader();
            Assert.Throws<GmcSmeta.Core.Db.SqlWriteDependencyException>(() =>
                transition.Reverse().RequireMembers(cannotProveOwner, after: false));
            return;
        }
        transition.RequireMembers(currentReader, after: true);
        if (shape == "clear-no-op")
            Assert.Equal(transition.Evidence.Expected, transition.Reverse().Evidence.Expected);
        else
            Assert.NotEqual(transition.Evidence.Expected, transition.Reverse().Evidence.Expected);
        Assert.Equal(transition.Evidence.Expected, transition.Reverse().Reverse().Evidence.Expected);
        using var undoBefore = current.CreateDataReader();
        transition.Reverse().RequireMembers(undoBefore, after: false);
        using var undoAfter = old.CreateDataReader();
        transition.Reverse().RequireMembers(undoAfter, after: true);
    }

    [Theory]
    [InlineData(false, "unchanged")]
    [InlineData(true, "unchanged")]
    [InlineData(false, "peer-moved")]
    [InlineData(true, "peer-moved")]
    [InlineData(false, "replaced-pk")]
    [InlineData(false, "missing")]
    [InlineData(false, "new-peer")]
    public void MultipleSupplierGroupsPreserveUnselectedPeersAndReverseAtomically(bool clear, string shape)
    {
        var epoch = Guid.NewGuid();
        var desired = clear ? null : new GmcSmeta.Core.Db.SqlSupplierChoice(33, "C", epoch);
        var members = new[]
        {
            new GmcSmeta.Core.Db.SqlCostGroupOriginal.SupplierTransition.Member(1, 10, 21, "Material", "ea", 31, "A"),
            new GmcSmeta.Core.Db.SqlCostGroupOriginal.SupplierTransition.Member(2, 20, 22, "Material", "ea", 31, "A"),
            new GmcSmeta.Core.Db.SqlCostGroupOriginal.SupplierTransition.Member(3, 10, 23, "Material", "ea", 32, "B"),
            new GmcSmeta.Core.Db.SqlCostGroupOriginal.SupplierTransition.Member(4, 10, 24, "Material", "ea", desired?.Id, desired?.Name ?? ""),
            new GmcSmeta.Core.Db.SqlCostGroupOriginal.SupplierTransition.Member(5, 20, 25, "Other", "m", 31, "A"),
            new GmcSmeta.Core.Db.SqlCostGroupOriginal.SupplierTransition.Member(6, 20, 26, "Other", "m", desired?.Id, desired?.Name ?? "")
        };
        var targets = new HashSet<long> { 1, 3, 5 };
        var transition = GmcSmeta.Core.Db.SqlCostGroupOriginal.SupplierTransition.CreateMultiple(5, 6, epoch, members, targets, desired);
        var reordered = GmcSmeta.Core.Db.SqlCostGroupOriginal.SupplierTransition.CreateMultiple(5, 6, epoch,
            members.Reverse().ToArray(), targets, desired);
        Assert.Equal(transition.Evidence.Expected, reordered.Evidence.Expected);
        var after = members.Select(m => targets.Contains(m.Id)
            ? m with { Supplier = desired?.Name ?? "", SupplierId = desired?.Id } : m).ToList();
        if (shape == "peer-moved") after[1] = after[1] with { Supplier = desired?.Name ?? "", SupplierId = desired?.Id };
        if (shape == "replaced-pk") after[3] = after[3] with { Procurement = 50 };
        if (shape == "missing") after.RemoveAt(5);
        if (shape == "new-peer") after.Add(after[3] with { Id = 10, Procurement = 30 });
        System.Data.DataTable Table(IEnumerable<GmcSmeta.Core.Db.SqlCostGroupOriginal.SupplierTransition.Member> source)
        {
            var data = new System.Data.DataTable();
            foreach (var type in new[] { typeof(long), typeof(long), typeof(long), typeof(string), typeof(string),
                         typeof(long), typeof(string), typeof(Guid), typeof(long), typeof(bool) })
                data.Columns.Add(null, type);
            // B is affected for Material, not for Other; A is not affected for a third key.
            foreach (var row in source.Concat(new[]
                {
                    members[2] with { Id = 7, Procurement = 27, Name = "Other", Unit = "m" },
                    members[0] with { Id = 8, Procurement = 28, Name = "Unrelated" }
                }).OrderBy(m => m.Id))
                data.Rows.Add(row.Id, row.System, row.Procurement, row.Name, row.Unit, row.SupplierId,
                    row.Supplier.Length == 0 ? null : row.Supplier, epoch, 6L, false);
            return data;
        }
        using var old = Table(members);
        using var oldReader = old.CreateDataReader();
        transition.RequireMembers(oldReader, after: false);
        using var current = Table(after);
        using var currentReader = current.CreateDataReader();
        if (shape != "unchanged")
        {
            Assert.Throws<GmcSmeta.Core.Db.SqlWriteDependencyException>(() => transition.RequireMembers(currentReader, after: true));
            using var staleBefore = current.CreateDataReader();
            Assert.Throws<GmcSmeta.Core.Db.SqlCostGroupOriginal.SupplierTransition.BeforeInverseMembershipChangedException>(() =>
                transition.Reverse().RequireMembers(staleBefore, after: false));
            using var empty = current.Clone();
            using var cannotProveOwner = empty.CreateDataReader();
            Assert.Throws<GmcSmeta.Core.Db.SqlWriteDependencyException>(() =>
                transition.Reverse().RequireMembers(cannotProveOwner, after: false));
            return;
        }
        transition.RequireMembers(currentReader, after: true);
        Assert.NotEqual(transition.Evidence.Expected, transition.Reverse().Evidence.Expected);
        Assert.Equal(transition.Evidence.Expected, transition.Reverse().Reverse().Evidence.Expected);
        using var undoBefore = current.CreateDataReader();
        transition.Reverse().RequireMembers(undoBefore, after: false);
        using var undoAfter = old.CreateDataReader();
        transition.Reverse().RequireMembers(undoAfter, after: true);
    }

    [Fact]
    public void AssignFromUnassignedGroupKeepsTheUntargetedMissingProcurementInTheExactCohort()
    {
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var choice = new SqlSupplierChoice(32, "B", epoch);
        var selected = Root(1, 21, null, null);
        var destination = Root(3, 23, 32, "B");
        var absent = new SqlMaterialSupplierAbsence(5, 2, epoch, 10, 6, null, "Material", "ea",
            false, null, null);
        var absentById = new Dictionary<long, SqlMaterialSupplierAbsence> { [2] = absent };
        var targets = new HashSet<long> { 1 };
        var transition = SqlCostGroupOriginal.SupplierTransition.CreateMultiple(
            [selected, destination], targets, choice, [absent]);
        Assert.Throws<SqlWriteDependencyException>(() => SqlCostGroupOriginal.SupplierTransition.CreateMultiple(
            [selected, destination], new HashSet<long> { 1, 2 }, choice, [absent]));
        Assert.Throws<SqlWriteDependencyException>(() => SqlCostGroupOriginal.SupplierTransition.CreateMultiple(
            [selected, destination], targets, choice, [absent with { ObjectId = 9 }]));

        var command = SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(Guid.NewGuid().ToString("N"),
            [selected], Guid.NewGuid(), session, choice, Guid.NewGuid(), [], transition);
        var expectedScope = new SqlWriteScopeKey(SqlWriteEntity.Contract, 5, SqlWriteScopeRole.Membership);
        Assert.Contains(command.PrepareScope(command.Intent).Requests,
            lockRequest => lockRequest.Key == expectedScope && lockRequest.Mode == SqlWriteLockMode.Exclusive);
        Assert.All(command.Intent.Changes, change =>
        {
            Assert.Equal(21L, change.Target.Id);
            if (change.Target.Field == "source") Assert.Equal(change.Expected, change.Desired);
        });
        var receipt = Confirm(command);
        var inverse = command.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        Assert.All(inverse.Intent.Changes, change => Assert.Equal(21L, change.Target.Id));
        Assert.Null(Assert.Single(inverse.Intent.Changes, change => change.Target.Field == "supplier_id").Desired.Value);
        var reverse = inverse.MaterialSupplierTransition!;
        Assert.NotEqual(transition.Evidence.Expected, reverse.Evidence.Expected);
        using var nativeBefore = MembershipRows(null);
        using var nativeAfter = MembershipRows(32);
        using (var preimage = nativeBefore.CreateDataReader()) transition.RequireMembers(preimage, after: false);
        using (var terminal = nativeAfter.CreateDataReader()) transition.RequireMembers(terminal, after: true);
        using (var inversePreimage = nativeAfter.CreateDataReader()) reverse.RequireMembers(inversePreimage, after: false);
        using (var inverseTerminal = nativeBefore.CreateDataReader()) reverse.RequireMembers(inverseTerminal, after: true);
        using var replaced = MembershipRows(32, peerProcurement: 22);
        using (var readsAsSameDisplay = replaced.CreateDataReader())
            Assert.Throws<SqlWriteDependencyException>(() => transition.RequireMembers(readsAsSameDisplay, after: true));
        using (var foreignHistory = replaced.CreateDataReader())
            Assert.Throws<SqlCostGroupOriginal.SupplierTransition.BeforeInverseMembershipChangedException>(
                () => reverse.RequireMembers(foreignHistory, after: false));

        var assigned = selected.WithConfirmed(SqlWriteValue.From(choice.Id), selected.Companion, choice.Name);
        var published = ToData(assigned, destination);
        Assert.True(command.MatchesMaterialSupplierPublication(published, ById(assigned, destination), absentById,
            epoch, receipt, CancellationToken.None));
        var wrongNative=Material(1,assigned,99);
        Assert.Equal(published.Positions[0],wrongNative); // same displayed supplier is not the same native group
        Assert.False(command.MatchesMaterialSupplierPublication(published with
            {Positions=[wrongNative,published.Positions[1],published.Positions[2]]},ById(assigned,destination),absentById,
            epoch,receipt,CancellationToken.None));
        Assert.True(inverse.MatchesMaterialSupplierPublication(ToData(selected, destination), ById(selected, destination),
            absentById, epoch, Confirm(inverse), CancellationToken.None));
        // A peer can acquire a physical row while displaying the same blank supplier.
        var lateInsert = Root(2, 22, null, null);
        Assert.False(command.MatchesMaterialSupplierPublication(ToData(assigned, destination, lateInsert),
            ById(assigned, lateInsert, destination), absentById, epoch, receipt, CancellationToken.None));
        var replacedDestination = Root(3, 99, 32, "B");
        Assert.False(command.MatchesMaterialSupplierPublication(ToData(assigned, replacedDestination),
            ById(assigned, replacedDestination), absentById, epoch, receipt, CancellationToken.None));

        DataTable MembershipRows(long? supplier, long? peerProcurement = null)
        {
            var data = new DataTable();
            foreach (var type in new[] { typeof(long), typeof(long), typeof(long), typeof(string), typeof(string),
                         typeof(long), typeof(string), typeof(Guid), typeof(long), typeof(bool) })
                data.Columns.Add(null, type);
            data.Rows.Add(1L, 10L, 21L, "Material", "ea", supplier, supplier.HasValue ? "B" : null, epoch, 6L, false);
            data.Rows.Add(2L, 10L, peerProcurement, "Material", "ea", null, null, epoch, 6L, false);
            data.Rows.Add(3L, 10L, 23L, "Material", "ea", 32L, "B", epoch, 6L, false);
            return data;
        }

        SqlProcurementFieldOriginal Root(long id, long procurement, long? supplier, string? name)
        {
            // Frozen native view shape, no provider and no real database.
            var identity = (SqlNoteWriteBaseline)System.Runtime.CompilerServices.RuntimeHelpers
                .GetUninitializedObject(typeof(SqlNoteWriteBaseline));
            void Set(string property, object value) => typeof(SqlNoteWriteBaseline)
                .GetField($"<{property}>k__BackingField",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .SetValue(identity, value);
            Set("Field", "note");
            Set("ProtocolEpoch", epoch);
            Set("Schema32Fixture", true);
            Set("ContractId", 5L);
            Set("PositionId", id);
            Set("SystemId", 10L);
            Set("ObjectId", 6L);
            Set("Name", SqlWriteValue.From("Material"));
            Set("Unit", SqlWriteValue.From("ea"));
            Set("CatalogId", SqlWriteValue.From(null));
            Set("Form", SqlWriteValue.From("kp"));
            return new(identity, procurement, SqlProcurementField.Supplier, SqlWriteValue.From(supplier),
                SqlWriteValue.From("shop"), name, materialSupplier: true);
        }
        static SqlWriteReceipt Confirm(SqlProcurementFieldCommand cmd) => new(cmd.Intent,
            cmd.Intent.Changes.Select(change => new SqlWriteAppliedChange(change.Target, change.Expected, change.Desired)));
        static IReadOnlyDictionary<long, SqlProcurementFieldOriginal> ById(params SqlProcurementFieldOriginal[] rows) =>
            rows.ToDictionary(row => row.PositionId);
        static CostMaterialsData ToData(SqlProcurementFieldOriginal picked, SqlProcurementFieldOriginal dest,
            SqlProcurementFieldOriginal? alternate = null) =>
            new([], [Material(1, picked), Material(2, alternate), Material(3, dest)], 0, null, false);
        static CostMaterialsPosition Material(long id, SqlProcurementFieldOriginal? row,long? overrideSupplier = null) =>
            new CostMaterialsPosition(id, 10, null, "Material", "ea", 1, 0, null, null, row?.SupplierName ?? "", "", "", false)
            { NativeProcurementId = row?.ProcurementId }.CaptureNativeCostInputs(null,null,true,
                overrideSupplier ?? (row?.Value.Value is long supplierId ? supplierId : null));
    }

    [Fact]
    public void MaterialSupplierClearWithoutProcurementRowUsesExactAbsenceAndNoOpVerification()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src/GmcSmeta.App/EstimateView.Materials.Supplier.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        string Read(params string[] parts) => File.ReadAllText(Path.Combine(root!.FullName, Path.Combine(parts)));
        var plain = Read("src", "GmcSmeta.Core", "Db", "SqlPlainPositionRead.cs");
        var original = Read("src", "GmcSmeta.Core", "Db", "SqlProcurementFieldOriginal.cs");
        var supplier = Read("src", "GmcSmeta.App", "EstimateView.Materials.Supplier.cs");
        var view = Read("src", "GmcSmeta.App", "EstimateView.Materials.cs");

        Assert.Contains("OwnedMaterialSupplierAbsenceTemplate = OwnedMaterialSupplierTemplate", plain);
        Assert.Contains("LEFT JOIN dbo.procurement pr ON pr.position_id=p.id", plain);
        Assert.Contains("WHERE pr.id IS NULL AND c.id=requested.contract_id", plain);
        Assert.Contains("ReadMaterialSupplierAbsence(SqlConnection conn, SqlTransaction tx,", plain);
        Assert.Contains("allowIneligible: true", plain);
        Assert.Contains("RequireUnchangedAbsentMaterialSupplier(SqlConnection conn, SqlTransaction tx,", original);
        Assert.Contains("MatchesUnchangedAbsentMaterialSupplier(SqlProcurementFieldOriginal current)", original);
        Assert.Contains("SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn, tx, SqlPositionFeedFields.Supplier, token)", original);
        Assert.Contains("Строка закупки или поставщик изменились. Обновите «Материалы».", original);
        Assert.Contains("Поставщик уже назначен или изменён. Обновите «Материалы».", original);
        Assert.DoesNotContain("meta.rev", plain);
        Assert.DoesNotContain("meta.rev", original);

        Assert.Contains("IReadOnlyDictionary<long, SqlMaterialSupplierAbsence> Absent", supplier);
        Assert.Contains("p.NativeProcurementId is null", supplier);
        Assert.Contains("p.Supplier.Length == 0", supplier);
        Assert.Contains("SqlProcurementFieldOriginal.ReadMaterialSupplierAbsence(", supplier);
        Assert.Contains("basis.Absent.ContainsKey(ids[0])", supplier);
        Assert.Contains("RequireUnchangedAbsentMaterialSupplier(", supplier);
        Assert.Contains("Поставщик уже отсутствует.", supplier);
        Assert.Contains("Назначение поставщика строке без закупки недоступно. Используйте очистку.", supplier);
        Assert.DoesNotContain("meta.rev", supplier);

        var submit = view[view.IndexOf("private async Task SubmitScopedMaterialsSelectionAsync", StringComparison.Ordinal)..
            view.IndexOf("private static ScopedCells? ReadScopedMaterialsCells", StringComparison.Ordinal)];
        var noOp = submit.IndexOf("SubmitScopedMaterialSupplierAbsentClearAsync(supplierBasis, ids)", StringComparison.Ordinal);
        var prepare = submit.IndexOf("PrepareScopedMaterialsEdit(_scopedMaterialsCells, nonce, field, ids, input,", StringComparison.Ordinal);
        Assert.True(noOp >= 0 && prepare > noOp);
        Assert.Contains("input.Trim().Length == 0", submit[..noOp]);
        Assert.DoesNotContain("meta.rev", submit);
        Assert.Contains("field == \"supplier\" && input.Trim().Length == 0 && editor.Input.Trim().Length == 0", view);
    }

    [Fact]
    public void MaterialSupplierLockedClearUsesExactLifecycleAndRefusesAssignment()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src/GmcSmeta.App/EstimateView.Materials.Supplier.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        string Read(params string[] parts) => File.ReadAllText(Path.Combine(root!.FullName, Path.Combine(parts)));
        var plain = Read("src", "GmcSmeta.Core", "Db", "SqlPlainPositionRead.cs");
        var original = Read("src", "GmcSmeta.Core", "Db", "SqlProcurementFieldOriginal.cs");
        var projection = Read("src", "GmcSmeta.Core", "Db", "SqlProcurementFeedProjection.cs");
        var command = Read("src", "GmcSmeta.Core", "Db", "SqlProcurementFieldCommand.cs");
        var group = Read("src", "GmcSmeta.Core", "Db", "SqlCostGroupOriginal.cs");
        var supplier = Read("src", "GmcSmeta.App", "EstimateView.Materials.Supplier.cs");
        var view = Read("src", "GmcSmeta.App", "EstimateView.Materials.cs");

        Assert.Contains("AND c.locked IN (0,1) AND p.stage_src IS NULL", plain);
        Assert.Contains("materialSupplier ? \"AND ISNULL(p.out_of_kp,0)=0\" :", plain);
        Assert.Contains(",c.locked,c.locked_by,c.locked_at", plain);
        Assert.Contains("bool Locked, string? LockedBy, DateTime? LockedAt", original);
        Assert.Contains("DocumentLockedBy", original);
        Assert.Contains("SqlWriteEntity.Contract, ContractId, \"locked_by\"", original);
        Assert.Contains("SqlWriteEntity.Contract, ContractId, \"locked_at\"", original);
        Assert.Contains("documentLocked = !reader.IsDBNull(lockedOrdinal) && SqlFlag.Read(reader, lockedOrdinal)", projection);
        Assert.Contains("materialSupplier && desiredSupplier is not null && rows.Any(o => o.DocumentLocked)", command);
        Assert.Contains("Подписанный документ: назначение поставщика недоступно, только очистка.", command);
        Assert.Contains("private readonly bool locked;", group);
        Assert.Contains("c.locked=@locked", group);
        Assert.Contains("data.Locked != locked", group);
        Assert.Contains("var rootRows = rows.Where(r => r.NativeParentId is null).ToArray()", group);
        Assert.Contains("bool Locked)", supplier);
        Assert.Contains("basis.Locked || ids.Length == 1", supplier);
        Assert.Contains("basis.Locked && input.Trim().Length != 0", supplier);
        Assert.Contains("var fields = data.Locked ? SqlPositionFeedFields.Supplier : SqlPositionFeedFields.Supplier | SqlPositionFeedFields.FactCost", supplier);
        Assert.Contains("var rootTargets = targets.Where(id => _materialsById[id].ParentId is null).ToHashSet()", supplier);
        Assert.Contains("_scopedMaterialsSupplier?.Locked != true", supplier);
        Assert.Contains("\"purchase_price\" or \"cost_note\" or \"cost_color\" or \"supplier\"", view);
    }

    [Fact]
    public void SupplierMixedRootGroupAndIndependentComponentClearUsesRootTransitionOnly()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src/GmcSmeta.App/EstimateView.Materials.Supplier.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        string Read(params string[] parts) => File.ReadAllText(Path.Combine(root!.FullName, Path.Combine(parts)));
        var owned = Read("src", "GmcSmeta.App", "EstimateView.Materials.Supplier.cs");
        var group = Read("src", "GmcSmeta.Core", "Db", "SqlCostGroupOriginal.cs");
        var command = Read("src", "GmcSmeta.Core", "Db", "SqlProcurementFieldCommand.cs");

        // The ordinary unsigned surface admits one root supplier group plus
        // independent components as clear only; assignment stays refused.
        Assert.Contains("ScopedMaterialsIndependentComponent(ScopedMaterialsSupplierBasis basis, long id)", owned);
        Assert.Contains("original is { NativeParentId: not null, LegalOwner: null, LegalOutOfKp: not true }", owned);
        Assert.Contains("var mixedClear = _scopedMaterialsSupplier is { Locked: false } basis", owned);
        Assert.Contains("_materialsMode == \"sup_same\" && rows.Any(row => row.IsGroup || !row.IsSub)", owned);
        Assert.Contains("source.ParentId is not null", owned);
        Assert.Contains("basis.Originals[row.PositionId].NativeParentId == source.ParentId", owned);
        Assert.Contains("var mixedComponentClear = componentIds.Length != 0 && choice is null && _materialsMode == \"sup_same\" &&", owned);
        Assert.Contains("(groups.Count != 0 || explicitRootIds.Length != 0)", owned);
        Assert.Contains("Назначение поставщика смешанной выборке с комплектующей недоступно.", owned);
        Assert.Contains("Смешанная очистка требует полную группу поставщика.", owned);
        Assert.Contains("ScopedMaterialsClearableComponent(ScopedMaterialsSupplierBasis basis, long id)", owned);
        Assert.Contains("!ScopedMaterialsClearableComponent(basis, id))", owned);
        Assert.Contains("selectedRows.Where(row => row.ParentId is null)", owned);
        Assert.Contains("component.NativeParentId is not null", owned);
        Assert.Contains("SqlCostGroupOriginal.SupplierTransition.CreateMultiple(peers, rootTargets, choice, absentPeers)", owned);
        Assert.DoesNotContain("SetSupplierBatch", owned);
        // The existing SQL transition keeps proving roots only.
        Assert.Contains("var rootRows = rows.Where(r => r.NativeParentId is null).ToArray()", group);
        Assert.Contains("rootRows.Length != targets.Count", group);
        Assert.Contains("desired is not null && rows.Any(o => o.NativeParentId is not null)", command);
    }

    [Fact]
    public void SupplierSystemAndLegalFormsReuseExactRootTransitionAndClearOnlyComponents()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src/GmcSmeta.App/EstimateView.Materials.Supplier.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var owned = File.ReadAllText(Path.Combine(root!.FullName, "src/GmcSmeta.App/EstimateView.Materials.Supplier.cs"));
        var view = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.App/EstimateView.Materials.cs"));
        var group = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.Core/Db/SqlCostGroupOriginal.cs"));
        var command = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.Core/Db/SqlProcurementFieldCommand.cs"));

        Assert.Contains("if (row.IsSystemHeader)", owned);
        Assert.Contains("_materialsMode is not (\"sup\" or \"sup_same\") && row.SystemId > 0", owned);
        Assert.Contains("var headerIds = _materialsTop.Where(p => string.Equals(p.Supplier, supplier, StringComparison.Ordinal))", owned);
        Assert.Contains("row.MemberIds.Order().SequenceEqual(headerIds)", owned);
        Assert.Contains("var systemIds = _materialsTop.Where(p => p.SystemId == row.SystemId)", owned);
        Assert.Contains("\"sup\" or \"sup_same\" && groups.Count != 0", owned);
        Assert.Contains("row.MemberIds.Length is < 2 or > SqlProcurementFieldCommand.MaxOwnedPositions", owned);
        Assert.Contains(".Take(SqlProcurementFieldCommand.MaxOwnedPositions + 1)", owned);
        Assert.Contains("ScopedMaterialsClearableComponent(basis, row.PositionId)", owned);
        Assert.Contains("\"supplier\" => SqlProcurementFieldCommand.MaxOwnedPositions", view);
        Assert.Contains("SqlProcurementFieldCommand.MaxOwnedPositions", group);
        Assert.Contains("expanded", command);
    }

    [Fact]
    public void SupplierLargeGroupUsesOwnedBudgetAndExpandedScope()
    {
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        const string nonce = "abcdef0123456789abcdef0123456789";
        var identity = (SqlNoteWriteBaseline)System.Runtime.CompilerServices.RuntimeHelpers
            .GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string property, object value) => typeof(SqlNoteWriteBaseline)
            .GetField($"<{property}>k__BackingField",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(identity, value);
        Set("Field", "note");
        Set("ProtocolEpoch", epoch);
        Set("Schema32Fixture", true);
        Set("ContractId", 5L);
        Set("SystemId", 10L);
        Set("ObjectId", 6L);
        Set("Name", SqlWriteValue.From("Material"));
        Set("Unit", SqlWriteValue.From("ea"));
        Set("CatalogId", SqlWriteValue.From(null));
        Set("Form", SqlWriteValue.From("kp"));
        SqlProcurementFieldOriginal Root(long id)
        {
            var rowIdentity = (SqlNoteWriteBaseline)System.Runtime.CompilerServices.RuntimeHelpers
                .GetUninitializedObject(typeof(SqlNoteWriteBaseline));
            foreach (var field in typeof(SqlNoteWriteBaseline).GetFields(
                         System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic))
                if (field.Name.StartsWith("<", StringComparison.Ordinal) && field.Name.EndsWith(">k__BackingField", StringComparison.Ordinal))
                    field.SetValue(rowIdentity, field.GetValue(identity));
            typeof(SqlNoteWriteBaseline).GetField("<PositionId>k__BackingField",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(rowIdentity, id);
            return new(rowIdentity, 100 + id, SqlProcurementField.Supplier, SqlWriteValue.From(31L),
                SqlWriteValue.From("shop"), "A", materialSupplier: true);
        }
        var rows = Enumerable.Range(1, 200).Select(i => Root(i)).ToArray();
        var transition = SqlCostGroupOriginal.SupplierTransition.CreateMultiple(rows,
            rows.Select(row => row.PositionId).ToHashSet(), null);
        var command = SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce, rows,
            Guid.NewGuid(), session, null, Guid.NewGuid(), [], transition);
        Assert.True(command.IsOwnedLargeMaterialSupplier);
        var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
        Assert.True(prepared.Intent.Changes.Count == 400);
        Assert.True(command.PrepareScope(command.Intent).Requests.Count > SqlWriteScopeLocks.MaxRequests);
    }

    [Fact]
    public void SupplierNewNameAndAbsentFirstAssignmentKeepIndependentRowRoutes()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src/GmcSmeta.App/EstimateView.Materials.Supplier.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var owned = File.ReadAllText(Path.Combine(root!.FullName, "src/GmcSmeta.App/EstimateView.Materials.Supplier.cs"));
        var create = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.Core/Db/SqlMaterialSupplierCreateCommand.cs"));
        // A new typed supplier works on ordinary independent existing rows in
        // KP and same views; supplier cohorts still go through the transition.
        Assert.Contains("_materialsMode is \"kp\" or \"same\" or \"sup\" && selection.All(r => !r.IsGroup && !r.IsSub)", owned);
        Assert.Contains("SqlMaterialSupplierCreateCommand.ReassignByName(", owned);
        Assert.Contains("SqlMaterialSupplierCreateCommand.ReassignComponentByName(", owned);
        Assert.Contains("selection is [{ IsGroup: false, IsSub: true }]", owned);
        Assert.Contains("SqlMaterialSupplierCreateCommand.CanReassignComponent", owned);
        Assert.Contains("SqlMaterialSupplierCreateCommand.CreateBatchByName(", owned);
        Assert.Contains("SqlMaterialSupplierCreateCommand.CreateComponentByName(", owned);
        Assert.Contains("rows.All(r => r.IsGroup && !r.IsSub && !r.IsSystemHeader)", owned);
        Assert.Contains("rows.Sum(r => r.MemberIds.Length) == ids.Length", owned);
        var groups = owned[owned.IndexOf("bool GroupsCurrent()", StringComparison.Ordinal)..];
        Assert.Contains("var companyGroup = ScopedMaterialsCompanyFirstBatch(basis, selection, ids);", groups);
        Assert.Contains("!MultipleMaterialsSupplierGroups(selection, ids) || !ScopedMaterialsSupplierSelectedIds().SequenceEqual(ids)", groups);
        Assert.Contains("!selection.Select(row => (row.Name, row.Unit)).SequenceEqual(groupKeys)) return false;", groups);
        Assert.Contains("selection.All(row => ScopedMaterialsSupplierTargets(row, basis.Cursor, firstGroup: true,", groups);
        Assert.Contains("groupMembership: groupMembership, companyBatch: companyGroup) is not null)", groups);
        var prepare = owned[owned.IndexOf("private SqlWritePreparedCommand? PrepareSupplierNameOffer(", StringComparison.Ordinal)..
            owned.IndexOf("private long[]? ScopedInlineMaterialSupplierTargets(", StringComparison.Ordinal)];
        Assert.Contains("var resolved = SqlSupplierChoice.TryResolveDirectoryName(directory, input, out var choice);", prepare);
        Assert.Contains("else if (batch is not null)", prepare);
        Assert.Contains("CreateBatch(nonce, batch, choice, operation, _scopedSession, group, groups)", prepare);
        Assert.Contains("CreateBatchByName(nonce, batch, input, operation, _scopedSession, group, groups)", prepare);
        Assert.Contains("return command is null ? null : SqlWriteExecutor.Prepare(command.Intent, command);", prepare);
        Assert.Contains("var offer = MaterialsSupplierNameOffer(basis, selection, ids);", owned);
        Assert.Contains("PrepareSupplierNameOffer(writeNonce, basis, selection, ids, offer, dialog.Value)", owned);
        Assert.Contains("PrepareSupplierNameOffer(nonce, basis, [inlineRow], ids, MaterialsSupplierNameOffer(basis, [inlineRow], ids), input)", owned);
        Assert.Contains("var firstBatch = basis.CanCreateSupplierRow && !basis.Locked && basis.Directory is not null &&", owned);
        Assert.Contains("ids.Length > 1 && SqlMaterialSupplierCreateCommand.FitsCreationScope(0, ids.Length) &&", owned);
        Assert.Contains("(groupKeys is not null || groupKey.HasValue || selection.All(row => !row.IsGroup && !row.IsSub)) &&", owned);
        Assert.Contains("item is { ParentId: null, OrdinaryRootForm: not null }", owned);
        Assert.DoesNotContain("_materialsMode == \"kp\" && ids.Length is > 1", owned);
        Assert.Contains("CreateBatchByName(string nonce, SqlMaterialSupplierAbsence[] selection", create);
        Assert.Contains("RequireOriginal(nonce, original, component: true)", create);
    }

    [Fact]
    public void MaterialSupplierClearAdmitsOnlyGenuineStageCopiesAndKeepsRowsLocal()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src/GmcSmeta.Core/Db/SqlPlainPositionRead.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var plain = File.ReadAllText(Path.Combine(root!.FullName, "src/GmcSmeta.Core/Db/SqlPlainPositionRead.cs"));
        Assert.Contains("GenuineLinkedStageCopiesSql", plain);
        Assert.Contains("MaterialSupplierKpSourcePosition", plain);
        Assert.Contains("MaterialSupplierDerivedOwner", plain);
        Assert.Contains("MaterialSupplierDerivedPosition", plain);
        Assert.Contains("MaterialSupplierDerivedOwner + \" \" + MaterialSupplierDerivedPosition", plain);
        Assert.Contains("d.stage_of=c.id AND d.object_id=c.object_id AND d.kind=N'kp'", plain);
        Assert.Contains("sy.stage_sys_src=ss.id AND ss.stage_sys_src IS NULL", plain);
        Assert.Contains("sc.id=c.stage_of AND sc.object_id=c.object_id AND sc.stage_of IS NULL", plain);
        Assert.Contains("c.locked IN (0,1) AND ISNULL(c.stage_rest,0)=0 AND o.archived=0", plain);
        Assert.DoesNotContain("meta.rev", plain);
    }
}
