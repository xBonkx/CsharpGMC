namespace GmcSmeta.Core.Tests;

public sealed class ScopedMaterialsInvoiceFactSourceTests
{
    [Fact]
    public void InvoiceFactRetainsTheShownSnapshotAndDoesNotUseLegacySettlement()
    {
        var grid = Source("App/EstimateView.Materials.cs");
        var fact = Source("App/EstimateView.Materials.InvoiceFact.cs");
        var feed = Source("App/EstimateView.ScopedMaterialsFeed.cs");
        Assert.Contains("\"Факт по счёту\" => \"cost_price\"", grid);
        var submit = grid[grid.IndexOf("private bool TrySubmitScopedMaterialsCell(", StringComparison.Ordinal)..
            grid.IndexOf("if ((field==\"purchase_price\" && editor.FinancialRoot is {} planRoot", StringComparison.Ordinal)];
        Assert.Contains("editor.Visit != _materialsFeedVisit || !ReferenceEquals(editor.Snapshot, _materialsData) ||", submit);
        Assert.Contains("editor.Field is \"cost_price\" or \"material_fact_markup\"", submit);
        Assert.Contains("!ReferenceEquals(editor.InvoiceFactBasis, _scopedMaterialsInvoiceFact)", submit);
        Assert.Contains("!ReferenceEquals(editor.SupplierBasis, _scopedMaterialsSupplier)", submit);
        Assert.Contains("PrepareScopedMaterialsInvoiceFact(nonce, ids, value)", grid);
        Assert.Contains("\"unit\" or \"qty\" or \"purchase_price\" or \"cost_price\"", grid);
        Assert.DoesNotContain("if (row.IsSub || _scopedMaterialsInvoiceFact", fact);
        Assert.Contains("original.NativeParentId == source.ParentId", fact);
        Assert.Contains("IsMaterialComponentInvoiceFactOriginal(original)", Source("App/EstimateView.Materials.Supplier.cs"));
        var supplier = Source("App/EstimateView.Materials.Supplier.cs");
        Assert.Contains("ReadScopedMaterialsSuppliers(conn, tx, contract, data, cursor, enabledKinds, token, companyFirstHint,companyRootExclusion)", feed);
        Assert.Contains("_scopedMaterialsInvoiceFact = scoped.Suppliers?.InvoiceFact", feed);
        Assert.Single(supplier.Split("IsSchema32ProjectionAdmitted(", StringSplitOptions.None).Skip(1));
        var projections = supplier.Split("CaptureEligibleOwned(", StringSplitOptions.None).Skip(1).ToArray();
        Assert.Equal(2, projections.Length);
        // The extra projection admits only ordinary Work roots' supplier IDs,
        // not actual invoice prices nor material-markup sales/plan witnesses.
        Assert.Contains("budget, fields, materialSupplier: true, materialMarkup: markup", projections[0]);
        Assert.Contains("!invoiceFacts.TryAdd(original.PositionId, original)", projections[0]);
        Assert.Contains("workBudget, SqlPositionFeedFields.Supplier, materialSupplier: true)", projections[1]);
        var work = supplier[supplier.IndexOf("if (existingWork.Length != 0)", StringComparison.Ordinal)..
            supplier.IndexOf("if (originals.Count == 0", StringComparison.Ordinal)];
        Assert.Contains("data.Positions.Where(p => p is { ParentId: null, NativeProcurementId: > 0, Work: true, IsAreaSummary: false })", supplier);
        Assert.Contains("var workBudget = budget.Fork();", work);
        Assert.Contains("row.ProtocolEpoch != cursor.ProtocolEpoch || row.ContractId != contract", work);
        Assert.Contains("row.Field != SqlProcurementField.Supplier || row.NativeParentId is not null || originals.ContainsKey(row.PositionId)", work);
        Assert.Contains("work.Select(row => row.PositionId).Distinct().Count() != work.Length", work);
        Assert.Contains("foreach (var row in work) originals.Add(row.PositionId, row);", work);
        Assert.DoesNotContain("materialMarkup:", work);
        Assert.DoesNotContain("invoiceFacts", work);
        Assert.DoesNotContain("CaptureEligibleOwned(", fact);
        Assert.Contains("row.IsGroup || row.IsSub", fact);
        Assert.Contains("original.ProcurementId == source.NativeProcurementId", fact);
        Assert.Contains("null => source.Fact is null", fact);
        Assert.Contains("Money.FromDouble(native) == source.Fact", fact);
        Assert.DoesNotContain("SetProc(", fact);
        Assert.DoesNotContain("meta.rev", fact);
    }

    [Fact]
    public void InvoiceFactUsesTheOwnedReceiptAndInverseWithoutInventingACompanion()
    {
        var command = Source("Core/Db/SqlProcurementFieldCommand.cs");
        Assert.Contains("CreateOwnedMaterialInvoiceFact(", command);
        Assert.Contains("reverse, materialInvoiceFact", command);
        Assert.Contains("if (SqlProcurementFieldPolicy.CompanionColumn(Field) is { } companion)", command);
        Assert.Contains("if (materialInvoiceFact)", command);
        Assert.Contains("after-image", command);
        Assert.Contains("!before.SameOwnership(now)", command);
    }

    [Fact]
    public void InvoiceFactRequiresTerminalJournalProofOnTheStandaloneExecutor()
    {
        var executor = Source("Core/Db/SqlWriteExecutor.cs");
        Assert.Contains("adapter is SqlProcurementFieldCommand { IsMaterialInvoiceFact: true } fact", executor);
        Assert.Contains("SqlWriteJournalResult.Recorded(fact.ApplyAndRecord(conn, tx, intent))", executor);
        var command = Source("Core/Db/SqlProcurementFieldCommand.cs");
        var direct = command[command.IndexOf("public SqlWriteReceipt Apply(", StringComparison.Ordinal)..];
        var terminal = direct.IndexOf("internal SqlWriteReceipt ApplyAndRecord(", StringComparison.Ordinal);
        Assert.True(terminal >= 0);
        Assert.Contains("if (materialInvoiceFact) throw", direct[..terminal]);
        var end = direct.IndexOf("private SqlWriteReceipt ApplyCore(", StringComparison.Ordinal);
        Assert.True(end > terminal);
        var route = direct[terminal..end];
        var apply = route.IndexOf("ApplyCore(connection, transaction, intent)", StringComparison.Ordinal);
        var record = route.IndexOf("SqlWriteReceiptStore.Record(connection, transaction, intent, receipt)", StringComparison.Ordinal);
        var verify = route.IndexOf("ReadRequestReceiptValues(connection, transaction, ContractId, default)", StringComparison.Ordinal);
        Assert.True(apply >= 0 && apply < record && record < verify);
        Assert.Single(route.Split("ReadRequestReceiptValues(", StringSplitOptions.None).Skip(1));
        Assert.Contains("!change.After.Equals(value)", route);
    }

    [Fact]
    public void SharedSqlProjectionKeepsTheWideSupplierRowButCannotReturnAnIneligibleFact()
    {
        var reader = Source("Core/Db/SqlPlainPositionRead.cs");
        var gate = reader[reader.IndexOf("private const string MaterialInvoiceFactEligibility", StringComparison.Ordinal)..];
        Assert.Contains("(!allowIneligible || t.Fields != supplierWithFact)", reader);
        Assert.Contains("if (materialInvoiceFact) template = WithScopedMaterialInvoiceFactMask(template);", reader);
        Assert.Contains("AND NOT EXISTS(SELECT 1 FROM dbo.positions fact_child WHERE fact_child.parent_id=p.id)", gate);
        Assert.Contains("c.kind=N'kp' AND c.stage_of IS NULL", gate);
        Assert.Contains("AND (p.parent_id IS NULL OR EXISTS(SELECT 1 FROM dbo.positions fact_parent", gate);
        Assert.Contains("fact_parent.id=p.parent_id",gate);
        Assert.Contains("MaterialSupplierHistoryAbsent",gate);
        Assert.Contains("fact_parent.system_id=p.system_id AND fact_parent.parent_id IS NULL", gate);
        Assert.Contains("fact_parent.stage_src IS NULL", gate);
        Assert.Contains("THEN requested.mask ELSE (requested.mask & ~128)", gate);
        Assert.Contains("(admitted.mask & 128)", gate);
        Assert.Contains(",pr.id,admitted.mask", gate);
        var decoder = Source("Core/Db/SqlProcurementFeedProjection.cs");
        Assert.Contains("materialSupplier && field == SqlProcurementField.Supplier", decoder);
    }

    [Fact]
    public void StandaloneMaterialMarkupBindsTheShownActualWithoutWritingIt()
    {
        var grid = Source("App/EstimateView.Materials.cs");
        Assert.Contains("ScopedMaterialFactMarkupTarget(row, cursor)", grid);
        Assert.Contains("factBasis.MarkupSales is not { } sales", grid);
        var shown = Source("App/EstimateView.Materials.InvoiceFact.cs");
        Assert.Contains("ScopedMaterialsInvoiceFactTarget(row, cursor) is not { } target", shown);
        Assert.Contains("_scopedMaterialsInvoiceFact?.MarkupSales is not { } sales", shown);
        var supplier = Source("App/EstimateView.Materials.Supplier.cs");
        Assert.Contains("materialSupplier: true, materialMarkup: markup", supplier);
        Assert.Contains("MarkupSales = markup?.Sales", supplier);
        var procurement = Source("Core/Db/SqlProcurementFeedProjection.cs");
        Assert.Contains("materialMarkup: materialMarkup is not null", procurement);
        Assert.Contains("markup.Sales.Add(position, saleCell)", procurement);
        Assert.DoesNotContain("ReadScopedMaterialFactMarkupSales", Source("App/EstimateView.ScopedMaterialsFeed.cs"));
        Assert.Contains("CreateOwnedMaterialFactMarkup(nonce,", grid);
        var adapter = Source("Core/Db/SqlPurchasePriceKeyCommand.cs");
        Assert.Contains("SqlPlainPositionRead.SameIdentity(sale.Identity, fact.Identity)", adapter);
        Assert.Contains("Money.FromDouble(raw)", adapter);
        Assert.Contains("materialFact.Target(\"cost_price\"), materialFact.Value", adapter);
        Assert.Contains("current.Actual.Equals(expected.Expected)", adapter);
        Assert.Contains("? [ReadCurrentMaterialFactMarkup(connection, transaction).Sale]", adapter);
        var reader = Source("Core/Db/SqlPlainPositionRead.cs");
        Assert.Contains("NoProcurement, \"AND mf.cost_price IS NOT NULL\"", reader);
        Assert.Contains("JOIN dbo.procurement mf ON mf.position_id=p.id", reader);
        Assert.Contains("IsPlainManualArea(reader, 15, budget)", reader);
        var readback = Source("App/EstimateView.ScopedDiscount.cs");
        Assert.Contains("markup.MatchesMaterialFactMarkupReadback(conn, tx, confirmedMarkup.Receipt, ct)", readback);
        Assert.Contains("loaded.MaterialFactMarkupReadbackOperation == pending.Receipt.OperationId", readback);
        Assert.Contains("HasMaterialFactMarkupDependency || MaterialPlan is not null || Intent.AtomicGroupId", adapter);
        var physical = Source("Core/Db/SqlPurchasePriceWriteSql.cs");
        Assert.Contains("mf.id=@mf_id AND mf.position_id=p.id", physical);
        Assert.Contains("CONVERT(binary(8),mf.cost_price)=CONVERT(binary(8),@mf_cost)", physical);
        Assert.Contains("!witness.Matches(reader, 5, materialFact.Expected)", physical);
        Assert.Contains("SqlPlainPositionRead.MaterialFactMarkupReceiptEligibility", physical);
        Assert.Contains("IsPlainManualArea(reader, 6, areaBudget!)", physical);
        var preimage = physical.IndexOf("SELECT id,bp,bf FROM @actual;", StringComparison.Ordinal);
        var exactFormula = physical.IndexOf("!witness.Matches(reader, 2, edit.Formulas.Expected)", StringComparison.Ordinal);
        var journal = physical.IndexOf("SqlWriteReceiptStore.Record(", StringComparison.Ordinal);
        var after = physical.IndexOf("replay + finalRead", StringComparison.Ordinal);
        Assert.True(preimage > 0 && exactFormula > preimage && journal > exactFormula && after > journal);
        Assert.Contains("materialFact is not null || directFormulaJournalProof", physical[physical.IndexOf("var terminalInput", StringComparison.Ordinal)..preimage]);
        Assert.Contains("!witness.Matches(reader, 5, materialFact.Expected)", physical[after..]);
        Assert.DoesNotContain("UPDATE mf", physical);
    }

    [Fact]
    public void InvoiceFactClearRetainsOneShownRowOrGroupAcrossMenuAndConfirmation()
    {
        var grid = Source("App/EstimateView.Materials.cs");
        var clear = grid[grid.IndexOf("private void MaterialsGrid_ContextMenuOpening", StringComparison.Ordinal)..
            grid.IndexOf("if (!MaterialsSnapshotReady || revision != _materialsRevision", StringComparison.Ordinal)];
        Assert.Contains("or \"supplier\" or \"cost_price\"", clear);
        Assert.Contains("invoiceClearCurrent?.Invoke() != false", clear);
        Assert.Contains("ReferenceEquals(basis, _scopedMaterialsInvoiceFact)", clear);
        Assert.Contains("ReferenceEquals(basis.Cursor, _scopedMaterialsCursor)", clear);
        Assert.Contains("field == \"cost_price\" && rows.Length != 1", grid);
        Assert.DoesNotContain("field == \"cost_price\" && (ids.Length != 1", grid);
        Assert.Contains("ScopedMaterialsTargets(row, field, visibleRows: visible,", grid);
        Assert.Contains("clearExistingPlan: ExistingMaterialsPlanClear(field, ids, rows)",grid);
        Assert.Contains("supplierGroupCreation: firstGroups || supplierGroupCreation && rows.Length == 1,",grid);
        Assert.Contains("companySupplierBatch: companyBatch) is not { } exact) return null;",grid);
        Assert.Contains("targets.SetEquals(ids)", grid);
        Assert.Contains("selection.Where(row => row.IsGroup).ToArray()", grid);
        Assert.Contains("MessageBoxResult.No", clear);
        Assert.Contains("invoiceContextCurrent?.Invoke() == false", clear);
        Assert.Contains("!current.SequenceEqual(selection, ReferenceEqualityComparer.Instance)", clear);
        Assert.Contains("field == \"price\" ? \"0\" : \"\"", clear);
    }

    [Fact]
    public void ClearingAnInvoiceFactWritesNativeNullNotNumericZero()
    {
        Assert.Null(GmcSmeta.Core.Db.SqlProcurementFieldPolicy.Prepare(
            GmcSmeta.Core.Db.SqlProcurementField.FactCost, "", default).Value);
        Assert.Equal(0d, GmcSmeta.Core.Db.SqlProcurementFieldPolicy.Prepare(
            GmcSmeta.Core.Db.SqlProcurementField.FactCost, "0", default).Value);
    }

    [Fact]
    public void NullInvoiceFactUsesTheExistingPlanAndExactOriginalThroughAck()
    {
        var entry = Source("App/EstimateView.Materials.cs");
        var invoice = Source("App/EstimateView.Materials.InvoiceFact.cs");
        var snapshot = Source("Core/Db/SqlProcurementFeedProjection.cs");
        var adapter = Source("Core/Db/SqlPurchasePriceKeyCommand.cs");
        var physical = Source("Core/Db/SqlPurchasePriceWriteSql.cs");
        Assert.Contains("ScopedMaterialNullFactPlanMarkup(row, cursor)", entry);
        Assert.Contains("original.Value.Value is not null", invoice);
        Assert.Contains("plans.Add(position", snapshot);
        Assert.Contains("CreateOwnedMaterialPlanMarkup(nonce, nullFact.Sale, nullFact.Plan", entry);
        Assert.Contains("current.Plan", adapter);
        Assert.Contains("p.purchase_price)=CONVERT(binary(8),@mp_cost)", physical);
        Assert.Contains("mf.cost_price IS NULL", physical);
        Assert.Contains("!witness.Matches(reader, 7, materialPlan.Expected)", physical);
    }

    [Fact]
    public void DirectExistingPriceUsesOnlyItsLiteralInlineEditorAndPlainOwnerNotMenuOrMarkup()
    {
        var grid = Source("App/EstimateView.Materials.cs");
        Assert.Equal(2, grid.Split("inline: true").Length - 1);
        Assert.Contains("ScopedMaterialsTargets(scopedRow, field, inline: true,groupPrice:groupPrice)",grid);
        Assert.Contains("ScopedMaterialsTargets(row, editor.Field, inline: true,groupPrice:groupPrice)",grid);
        Assert.Contains("ScopedMaterialsTargets(row, field, visibleRows: visible,",grid);
        Assert.Contains("supplierGroupCreation: firstGroups || supplierGroupCreation && rows.Length == 1,",grid);
        Assert.Contains("companySupplierBatch: companyBatch) is not { } exact) return null;",grid);
        Assert.Contains("return targets.SetEquals(ids) ? rows : null;",grid);
        Assert.Contains("ReferenceEquals(editor.InvoiceFactBasis, _scopedMaterialsInvoiceFact)",grid);
        var read = Source("Core/Db/SqlPlainPositionRead.cs");
        Assert.Contains("CASE WHEN (admitted.mask & 128)<>0 THEN p.price END",read);
        Assert.Contains("AND pr.cost_price IS NULL THEN p.purchase_price END",read);
        Assert.Contains("MaterialSupplierCreateOwner +",read);
        var gate = Source("App/EstimateView.Materials.InvoiceFact.cs");
        Assert.Contains("DirectRoots?.Contains(row.PositionId) != true",gate);
        Assert.Contains("field != \"purchase_price\" || row.HasFact || fact.Value.Value is not null",gate);
        var writer=Source("Core/Db/SqlPurchasePriceWriteSql.cs");
        Assert.Contains("mf.id=@mf_id AND mf.position_id=p.id",writer);
        Assert.Contains("SqlPlainPositionRead.MaterialNullFactPlanReceiptEligibility",writer);
        Assert.Contains("!witness.Matches(reader, 5, materialFact.Expected)",writer);
        Assert.DoesNotContain("UPDATE mf",writer);
    }

    private static string Source(string file)
    {
        var path = "src/GmcSmeta." + file;
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App")))
            root = root.Parent;
        Assert.NotNull(root);
        var full = Path.Combine(root!.FullName, path);
        return File.Exists(full) ? File.ReadAllText(full) : "";
    }
}
