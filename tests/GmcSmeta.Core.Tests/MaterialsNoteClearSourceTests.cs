namespace GmcSmeta.Core.Tests;

public sealed class MaterialsNoteClearSourceTests
{
    [Fact]
    public void ConfirmedNoteAndSaleClearStillOwnTheirOriginalColumnSelectionAtFifoAdmission()
    {
        const string relative = "src/GmcSmeta.App/EstimateView.Materials.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var app = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var menu = app[app.IndexOf("private void MaterialsGrid_ContextMenuOpening", StringComparison.Ordinal)..];
        Assert.Contains("clear.Field != \"price\" || priceMenuVisit == _materialsFeedVisit", menu[..menu.IndexOf("await ClearMaterialsAsync", StringComparison.Ordinal)]);
        var clear = app[app.IndexOf("private async Task ClearMaterialsAsync", StringComparison.Ordinal)..];
        var guard = clear[..clear.IndexOf("if (!MaterialsSnapshotReady", StringComparison.Ordinal)];
        Assert.Contains("ownerBeforeAdmission: exactClear ? ExactClearCurrent : null", guard);
        Assert.Contains("!ExactClearOwnerChanged()", guard);
        Assert.Contains("ReferenceEquals(clearRows, clearGrid.ItemsSource)", guard);
        Assert.Contains("GridSelectionScope.Rows(clearGrid, column).SequenceEqual(selection, ReferenceEqualityComparer.Instance)", guard);
        Assert.Contains("MaterialsEditPolicy.ClearIds(field, selection.Select(SelectionRow)).SequenceEqual(ids)", guard);
        var submit = app[app.IndexOf("private async Task SubmitScopedMaterialsSelectionAsync", StringComparison.Ordinal)..];
        Assert.Contains("await SubmitMaterialsMenuEditAsync(prepared, ids, caption, field, input, ownerBeforeAdmission)", submit[..submit.IndexOf("private static ScopedCells?", StringComparison.Ordinal)]);
    }

    [Fact]
    public void OrdinaryRootNoteAcceptsShipmentHistoryWithoutAdmittingComponentsOrPalette()
    {
        const string shipment = "NOT EXISTS(SELECT 1 FROM dbo.shipment_lines sl WHERE sl.position_id=p.id)";
        const string movement = "NOT EXISTS(SELECT 1 FROM dbo.movements m WHERE m.position_id=p.id)";
        var note = GmcSmeta.Core.Db.SqlPlainPositionRead.MaterialNoteReceiptEligibility;
        Assert.Contains("AND (p.parent_id IS NULL OR " + shipment + ")", note);
        Assert.Contains("AND (p.parent_id IS NULL OR " + movement + ")", note);
        Assert.Contains("p.stage_src IS NULL", note);
        Assert.Contains("d.stage_of=c.id OR d.base_contract_id=c.id", note);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.act_lines al WHERE al.position_id=p.id)", note);
        foreach (var other in new[] { GmcSmeta.Core.Db.SqlPlainPositionRead.EstimateColorReceiptEligibility,
                                     GmcSmeta.Core.Db.SqlPlainPositionRead.CostTextReceiptEligibility })
        {
            Assert.Contains("AND " + shipment, other);
            Assert.Contains("AND " + movement, other);
            Assert.DoesNotContain("p.parent_id IS NULL OR " + shipment, other);
        }
    }

    [Fact]
    public void InlineNoteEditRequiresSameVisitAndSnapshotBeforeEvenTreatingTheEditAsNoOp()
    {
        const string relative = "src/GmcSmeta.App/EstimateView.Materials.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var wrapper = source.Split("private void MaterialsGrid_BeginningEdit(", StringSplitOptions.None)[1]
            .Split("private void MaterialsGrid_BeginningEditCore(", StringSplitOptions.None)[0];
        Assert.Contains("MaterialsGrid_BeginningEditCore(sender, e);", wrapper);
        Assert.Contains("if (e.Cancel) ExplainDerivedCostRefusal(sender, e);", wrapper);
        Assert.True(wrapper.IndexOf("MaterialsGrid_BeginningEditCore(sender, e);", StringComparison.Ordinal) <
            wrapper.IndexOf("if (e.Cancel) ExplainDerivedCostRefusal(sender, e);", StringComparison.Ordinal));
        var begin = source.Split("private void MaterialsGrid_BeginningEditCore(", StringSplitOptions.None)[1]
            .Split("if (!MaterialsCellReady", StringSplitOptions.None)[0];
        var commit = source.Split("private bool TrySubmitScopedMaterialsCell", StringSplitOptions.None)[1]
            .Split("if (CostEditorUnchanged(editor.NativeLiteral,editor.Input,input)", StringSplitOptions.None)[0];

        Assert.Contains("_scopedMaterialsEditor=CaptureMaterialsEdit(scopedRow,e.Column,field,cursor,nonce,ids,groupPrice);",begin);
        Assert.Contains("if(_scopedMaterialsEditor is null){e.Cancel=true;return;}",begin);
        var capture=source.Split("private ScopedMaterialsEditor? CaptureMaterialsEdit(",StringSplitOptions.None)[1]
            .Split("private ScopedFormulaOriginal? MaterialRetailEditorOriginal(",StringSplitOptions.None)[0];
        Assert.Contains("return new(scopedRow, column, field, _scopedMaterialsCells, cursor, nonce, _contractId,",capture);
        Assert.Contains("_materialsFeedVisit, _materialsData!, ScopedMaterialsFinancialSale(scopedRow, field, cursor),", capture);
        Assert.Contains("editor.Visit != _materialsFeedVisit || !ReferenceEquals(editor.Snapshot, _materialsData) ||", commit);
        Assert.Contains("editor.Cursor != _scopedMaterialsCursor", commit);
    }

    [Fact]
    public void NoteAndSalePriceClearRequireSameVisitCursorAndDisplayedRowsAfterConfirmation()
    {
        const string relative = "src/GmcSmeta.App/EstimateView.Materials.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var start = source.IndexOf("private async Task ClearMaterialsAsync", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var dialog = source.IndexOf("MessageBox.Show", start, StringComparison.Ordinal);
        var submit = source.IndexOf("await SubmitScopedMaterialsSelectionAsync", dialog, StringComparison.Ordinal);
        Assert.True(dialog > start && submit > dialog);
        var capture = source[start..dialog];
        var guard = source[dialog..submit];
        Assert.Contains("var exactClear = field is \"cost_note\" or \"price\" or \"purchase_price\" ||", capture);
        Assert.Contains("var clearVisit = _materialsFeedVisit;", capture);
        Assert.Contains("var clearCursor = _scopedMaterialsCursor;", capture);
        Assert.Contains("var clearNonce = _scopedReadNonce;", capture);
        Assert.Contains("exactClear && ExactClearOwnerChanged()", guard);
        Assert.Contains("bool ExactClearOwnerChanged() => clearVisit != _materialsFeedVisit", capture);
        Assert.Contains("!ReferenceEquals(clearCursor, _scopedMaterialsCursor)", capture);
        Assert.Contains("clearNonce != _scopedReadNonce", capture);
        Assert.Contains("clearSession != _scopedSession || !ReferenceEquals(clearSnapshot, _materialsData)", capture);
        Assert.Contains("|| exactClear", guard);
        Assert.Contains("!current.SequenceEqual(selection, ReferenceEqualityComparer.Instance)", guard);
    }
    [Fact]
    public void ProcurementMaterialNotesUseScalarOnlyFallbackAndExactReadback()
    {
        static string Read(string relative)
        {
            DirectoryInfo? root = new(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
            Assert.NotNull(root);
            return File.ReadAllText(Path.Combine(root!.FullName, relative));
        }

        var original = Read("src/GmcSmeta.Core/Db/SqlPlainPositionRead.cs");
        Assert.DoesNotContain("dbo.procurement", GmcSmeta.Core.Db.SqlPlainPositionRead.MaterialNoteReceiptEligibility);
        Assert.Contains("includeColor ? MaterialNoteComponentEligibility", original);
        Assert.Contains("field == \"cost_note\" ? MaterialNotePositionEligibility : CostTextPositionEligibility", original);
        var cells = Read("src/GmcSmeta.App/EstimateView.ScopedCells.cs");
        var fallback = cells[cells.IndexOf("if (materialNoteAdmitted)", StringComparison.Ordinal)..];
        fallback = fallback[..fallback.IndexOf("return new(notes, numbers, additionalText);", StringComparison.Ordinal)];
        Assert.Contains("materialIds.Where(id => !additionalText.ContainsKey((id, \"cost_note\")))", fallback);
        Assert.Contains("field: \"cost_note\", estimateScalarOnly:legalOnly, allowIneligible: true", fallback);
        Assert.Contains("bool legalOnly=companyMaterials &&", fallback);
        Assert.Contains("companyRootExclusion?.ExcludesMaterials(conn,tx,expectedEpoch,targets)==true", fallback);
        Assert.Contains("var materialBudget = budget.Fork();", fallback);
        Assert.Contains("companyMaterials && companyRootExclusion is {} company &&", fallback);
        Assert.Contains("CanReadCompanyMaterialNotes(conn,tx,expectedEpoch,missingTargets,company)", fallback);
        Assert.Contains("ReadSchema32CompanyMaterialNotes(conn,tx,missingTargets,", fallback);
        Assert.Contains("materialBudget,token,company,expectedEpoch", fallback);
        Assert.Contains("missingTargets.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions)", fallback);
        Assert.Contains("foreach(var note in ReadMaterialNotes())", fallback);
        Assert.True(fallback.IndexOf("note.ProtocolEpoch != expectedEpoch", StringComparison.Ordinal) <
            fallback.IndexOf("additionalText.Add((note.PositionId, note.Field), note)", StringComparison.Ordinal));
        Assert.Contains("note.ProtocolEpoch != expectedEpoch", fallback);
        Assert.DoesNotContain("numbers.Add", fallback);
        Assert.DoesNotContain("cost_color", fallback);
        var materials = Read("src/GmcSmeta.App/EstimateView.Materials.cs");
        Assert.Contains("materialNoteIds: materialNoteFallback ? data.Positions.Select(p => p.Id) : null", materials);
        Assert.Contains("row.IsWork && field is not (\"cost_note\" or \"supplier\")", materials);
        Assert.Contains("if (field == \"supplier\") return inline ? ScopedInlineMaterialSupplierTargets(row, cursor)", materials);
        Assert.Contains(": ScopedMaterialsSupplierTargets(row, cursor, supplierGroupCreation, companySupplierBatch, supplierGroupMembership);", materials);
        var supplier = Read("src/GmcSmeta.App/EstimateView.Materials.Supplier.cs");
        Assert.Contains("(!source.Work || source.ParentId is null) && !source.IsAreaSummary", supplier);
        Assert.Contains("original.ContractId == _contractId && original.ProtocolEpoch == cursor.ProtocolEpoch", supplier);
        Assert.Contains("original.ProcurementId == source.NativeProcurementId", supplier);
        Assert.Contains("(source.Work || source.IsAreaSummary) && field != \"cost_note\"", materials);
        Assert.Contains("enabledKinds.Contains(SqlSchema32NoteCommand.CommandKind)",
            Read("src/GmcSmeta.App/EstimateView.ScopedMaterialsFeed.cs"));
        Assert.Contains("materialNoteReadbackIds: pending?.Adapter is SqlSchema32NoteCommand",
            Read("src/GmcSmeta.App/EstimateView.ScopedDiscount.cs"));
    }

    [Fact]
    public void MaterialNoteReadbackChecksNativeIdentityAfterJournalAndBeforePublication()
    {
        static string Read(string relative)
        {
            DirectoryInfo? root = new(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
            Assert.NotNull(root);
            return File.ReadAllText(Path.Combine(root!.FullName, relative));
        }

        var adapter = Read("src/GmcSmeta.Core/Db/SqlNoteWriteBatchAdapter.cs");
        Assert.Contains("receipt.RequestFingerprint != intent.RequestFingerprint", adapter);
        Assert.Contains("!SameNoteIdentity(intent, original, after)", adapter);
        Assert.Contains("atomicGroupId is null && DisplayGroup is null && originals is [{ IsPhysicalMaterialRoot: true }]", adapter);
        Assert.Contains("now.IsPhysicalMaterialRoot && SqlPlainPositionRead.SameIdentityOwner(before, now)", adapter);
        Assert.Contains(": SqlPlainPositionRead.SameIdentity(before, now)", adapter);
        var original=Read("src/GmcSmeta.Core/Db/SqlNoteWriteBaseline.cs");
        Assert.Contains("Schema32Fixture: true, Field: \"cost_note\",", original);
        Assert.Contains("EstimateScalarOnly: false, ComponentNumeric: false, ParentId: null, StageSourceId: null, NoteOwner: null", original);
        Assert.Contains("!change.After.Equals(after.OriginalNote)", adapter);
        var terminal = adapter[adapter.IndexOf("internal void VerifyTerminalMaterialNote", StringComparison.Ordinal)..];
        // The atomic terminal proof now bounds each read, not the operation.
        Assert.Contains("originals.Select(o=>(o.ContractId,o.PositionId)).Chunk(SqlNoteWriteBaseline.MaxRefreshPositions)", terminal);
        Assert.Contains("SqlPlainPositionRead.ReadSchema32Notes(connection,transaction,packet,budget:budget,", terminal);
        Assert.Contains(".ToDictionary(o=>(o.PositionId,o.Field))", terminal);
        Assert.Contains("MatchesMaterialNoteReadback(intent,receipt,current)", terminal);
        Assert.True(terminal.IndexOf("MatchesMaterialNoteReadback(intent,receipt,current)", StringComparison.Ordinal) <
            terminal.IndexOf("DisplayGroup?.RequireCurrent(connection, transaction)", StringComparison.Ordinal));
        var executor = Read("src/GmcSmeta.Core/Db/SqlWriteExecutor.cs");
        var journal = executor.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt);", StringComparison.Ordinal);
        var verify = executor.IndexOf("materialNote.VerifyTerminalMaterialNote(conn, tx, receipt);", journal, StringComparison.Ordinal);
        Assert.True(journal >= 0 && verify > journal);
        var readback = Read("src/GmcSmeta.App/EstimateView.ScopedDiscount.cs");
        Assert.Contains("materialNote.MatchesMaterialNoteReadback(conn, tx, confirmedNote.Receipt, cells.AdditionalText, ct)", readback);
        Assert.Contains("loaded.MaterialNoteReadbackOperation == pending.Command.Intent.OperationId", readback);
        Assert.Contains("DisplayGroup?.RequireCurrent(conn, tx)", Read("src/GmcSmeta.Core/Db/SqlSchema32NoteCommand.cs"));
    }

    [Fact]
    public void ParentMaterialNotesUseSameScopedEligibilityFromDisplayThroughReceipt()
    {
        static string Read(string relative)
        {
            DirectoryInfo? root = new(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
            Assert.NotNull(root);
            return File.ReadAllText(Path.Combine(root!.FullName, relative));
        }

        var materials = Read("src/GmcSmeta.App/EstimateView.Materials.cs");
        var cells = Read("src/GmcSmeta.App/EstimateView.ScopedCells.cs");
        var original = Read("src/GmcSmeta.Core/Db/SqlPlainPositionRead.cs");
        var receipt = Read("src/GmcSmeta.Core/Db/SqlNoteWriteSql.cs");

        Assert.Contains("Concat(materialParentIds)", materials);
        Assert.Contains("Concat(materialParentIds)", cells);
        Assert.Contains("if (pair.Color is { } componentColor", cells);
        Assert.Contains("SqlNoteWriteBaseline? color = null;", original);
        Assert.Contains("if (note.ParentId is not null)", original);
        Assert.Contains("field == \"cost_note\" ? MaterialNotePositionEligibility", original);
        Assert.Contains("MaterialNotePositionEligibility +", original);
        Assert.Contains("ch.system_id<>p.system_id OR ch.stage_src IS NOT NULL", original);
        Assert.Contains("field == \"cost_note\" ? SqlPlainPositionRead.MaterialNoteReceiptEligibility", receipt);
    }

    [Fact]
    public void LinkedLegalNotesUseOwnedScalarProofWithoutAdmittingOtherFieldsOrStages()
    {
        static string Read(string relative)
        {
            DirectoryInfo? root = new(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
            Assert.NotNull(root);
            return File.ReadAllText(Path.Combine(root!.FullName, relative));
        }

        var read = Read("src/GmcSmeta.Core/Db/SqlPlainPositionRead.cs");
        Assert.Contains("field == \"cost_note\" ? LegalMaterialNotePositionEligibility", read);
        Assert.Contains("allowIneligible && field == \"cost_note\"", read);
        var cells = Read("src/GmcSmeta.App/EstimateView.ScopedCells.cs");
        Assert.Contains("materialNoteReadbackIds is not { Count: > 0 }", cells);
        Assert.Contains("materialNoteIds: includeCostNote ? materialNoteReadbackIds : null", cells);
        var feed = Read("src/GmcSmeta.App/EstimateView.ScopedMaterialsFeed.cs");
        Assert.Contains("MaterialsEditPolicy.AllowsOwnedNoteSnapshot(kind, stageGroupHint.IsPhysicalStage, stageGroupHint.MoneyFromStages)", feed);
        Assert.Contains("!cursor.IsPartial", feed);
        Assert.Contains("includeTransportNote: true, stageGroupHint: stageGroupHint.IsPhysicalStage || stageGroupHint.MoneyFromStages", feed);
        Assert.Contains("var stageGroupHint = (IsPhysicalStage: _doc.IsStage, MoneyFromStages: _estimate?.MoneyFromStages == true);", feed);
        Assert.Contains("ct, stageGroupHint,ordinaryHint:ordinaryHint,companyFirstHint:companyFirstHint,derivedParent:derivedParent)", feed);
        var materials = Read("src/GmcSmeta.App/EstimateView.Materials.cs");
        Assert.Contains("var stageGroupHint = (IsPhysicalStage: _doc.IsStage, MoneyFromStages: displayed.MoneyFromStages);", materials);
        Assert.Contains("ReadScopedMaterialsSnapshot(conn, tx, nonce, contract, kind, checkpoint, ct, stageGroupHint,", materials);
        Assert.Contains("ordinaryHint && !omitSale, companyFirstHint, paletteLoan,derivedParent)",materials);
        var baseline = Read("src/GmcSmeta.Core/Db/SqlNoteWriteBaseline.cs");
        Assert.Contains("Field == \"cost_note\" && owner.Locked", baseline);
        var adapter = Read("src/GmcSmeta.Core/Db/SqlNoteWriteBatchAdapter.cs");
        var terminal = adapter[adapter.IndexOf("internal void VerifyTerminalMaterialNote", StringComparison.Ordinal)..];
        Assert.Contains("field:field,estimateScalarOnly:originals[0].EstimateScalarOnly,", terminal);
        Assert.Contains("MatchesMaterialNoteReadback(intent,receipt,current)", terminal);
        Assert.Contains("field == \"cost_note\" && displayGroup.IsOwnedMaterials", adapter);
    }

    [Theory]
    [InlineData("main", false, false, true)]
    [InlineData("main", false, true, true)]
    [InlineData("dop", false, false, true)]
    [InlineData("dop", false, true, true)]
    [InlineData("kp", false, false, true)]
    [InlineData("kp", false, true, false)]
    [InlineData("kp", true, false, false)]
    [InlineData("kp", true, true, false)]
    [InlineData("main", true, false, false)]
    [InlineData("dop", true, true, false)]
    [InlineData("unknown", false, false, false)]
    public void OwnedNoteSnapshotDoesNotMistakeFullLegalStageMoneyForAPhysicalStage(
        string kind, bool physicalStage, bool moneyFromStages, bool expected) =>
        Assert.Equal(expected, GmcSmeta.Core.Domain.MaterialsEditPolicy.AllowsOwnedNoteSnapshot(kind, physicalStage, moneyFromStages));

    [Fact]
    public void LinkedMaterialNoteReceiptHasItsOwnEligibilityAndDoesNotGrantOtherFields()
    {
        const string legal = "c.kind IN (N'main',N'dop') AND c.stage_of IS NULL AND p.stage_src IS NULL";
        const string company = "c.kind=N'kp' AND c.company_id>0";
        var note = GmcSmeta.Core.Db.SqlPlainPositionRead.EstimateScalarReceiptSql("cost_note");
        Assert.Contains("p.[cost_note]", note);
        Assert.Contains("AND (("+legal, note);
        Assert.Contains(") OR ("+company, note);
        Assert.DoesNotContain("AND c.locked=0 AND ISNULL(p.out_of_kp,0)=0", note);
        Assert.Contains("cp.id=p.parent_id AND cp.system_id=p.system_id", note);
        foreach (var field in new[] { "note", "basis", "cost_color" })
        {
            var sql = GmcSmeta.Core.Db.SqlPlainPositionRead.EstimateScalarReceiptSql(field);
            Assert.DoesNotContain(legal, sql);
            Assert.DoesNotContain(company, sql);
            Assert.Contains("AND c.locked=0 AND ISNULL(p.out_of_kp,0)=0", sql);
        }
        foreach (var field in new[] { "name", "unit", "qty", "purchase_price" })
            Assert.Throws<ArgumentException>(() => GmcSmeta.Core.Db.SqlPlainPositionRead.EstimateScalarReceiptSql(field));
    }
}
