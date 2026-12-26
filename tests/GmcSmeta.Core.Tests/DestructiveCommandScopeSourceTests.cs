namespace GmcSmeta.Core.Tests;

public sealed class DestructiveCommandScopeSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", file));
    }

    [Fact]
    public void ShipmentWritesCheckExactSnapshotBeforeAndAfterConfirmation()
    {
        var ui = Source("GmcSmeta.App/ShipmentsPane.xaml.cs");
        Assert.Contains("attachment == _attachmentGeneration && load == _loadGeneration", ui);
        Assert.Contains("_shipmentId == captured.Id && Equals(Current, captured)", ui);
        Assert.Contains("_editingFixedId == editingFixed && _revision == revision", ui);
        Assert.Equal(2, ui.Split("if (!CurrentTarget()) return new OperationOutcome").Length - 1);
        Assert.Contains("selected.Any(row => !row.InShipment || !row.CanChange)", ui);
        Assert.Contains("!GridSelectionScope.HasSelection(LinesGrid) && CurrentShipmentFilterEntries(onlyStock, entries)", ui);
        Assert.Contains("targetCurrent: () => CurrentShipmentSelection(selected)", ui);
        Assert.Contains("MessageBoxImage.Question, MessageBoxResult.No", ui);
        Assert.Contains("_connectionString, current.Id, revision, _objectId", ui);
        var sql = Source("GmcSmeta.Core/Db/SqlServerShipments.cs");
        Assert.Equal(7, sql.Split("if (!IsActiveShipment(conn, tx, shipmentId,").Length - 1);
        Assert.Contains("ISNULL(o.archived,0)=0 AND (@object IS NULL OR sh.object_id=@object)", sql);
        Assert.Contains("if (delete.ExecuteNonQuery() != 1)", sql);
    }

    [Fact]
    public void ScopedActDeletionChecksNativePeerHeadersBeforeAndAfterDmlAndAudit()
    {
        var source = Source("GmcSmeta.Core/Db/SqlActLifecycleCommand.cs");
        // Note is not part of ActInfo. A trigger can change it without changing
        // rounded overview totals or the native line witness.
        Assert.Contains("a.rows_exact,a.gross_adjustment_cents,a.note", source);
        var deletion = source[source.IndexOf("var h=deletion!.Header;", StringComparison.Ordinal)..];
        var before = deletion.IndexOf("RequireDeletionOriginal(deletion,current);", StringComparison.Ordinal);
        var write = deletion.IndexOf("SqlServerActs.ApplyDelete", StringComparison.Ordinal);
        var record = deletion.IndexOf("SqlWriteReceiptStore.Record", StringComparison.Ordinal);
        var after = deletion.IndexOf("RequireDeletionStorage(conn,tx,deletion,holdLock:false);", StringComparison.Ordinal);
        var receipt = deletion.IndexOf("return new(intent,applied);", StringComparison.Ordinal);
        Assert.True(before >= 0 && before < write && write < record && record < after && after < receipt);
        Assert.Contains("displayed.LegalNativeGraph!=current.LegalNativeGraph", source);
        Assert.Contains("(original.LegalNativeGraph! with { SelectedHeader=null })!=", source);
        Assert.Contains("SqlActChargeCommand.ReadLegalNativeGraph(conn,tx,legal,h.ActId)", source);
        var charge = Source("GmcSmeta.Core/Db/SqlActChargeCommand.cs");
        Assert.Contains("completeLifecycle:true,preserveSelectedHeader:signature", charge);
        Assert.Contains("agreementId:agreement,expectedPeerActs:acts,boundByCapturedCount:boundOrdinaryLinkedPnr", charge);
    }

    [Fact]
    public void ActDeletionAndSigningRetainContractAndSheetIdentity()
    {
        var ui = Source("GmcSmeta.App/ActsEditorView.xaml.cs");
        Assert.Contains("target.ConnectionString, target.ActId, target.Revision, target.ContractId", ui);
        Assert.Contains("target.ConnectionString, actId, signed, expectedRevision, target.ContractId, target.WriteBaseline", ui);
        Assert.Contains("documentBaseline: target.WriteBaseline, originalScope: deletionScope", ui);
        Assert.Contains("ReadOverviewForAct(target)", ui);
        Assert.Contains("ReadPreSignAuditAsync(actId, target.ContractId, expectedRevision, target.WriteBaseline)", ui);
        Assert.Contains("!ReferenceEquals(sheet, _sheet) || !Equals(Current, current)", ui);
        Assert.Contains("if (!CurrentSigningTarget()) return;", ui);
        Assert.Contains("DeleteActMenuItem.IsEnabled = editable || ScopedDeleteCanSubmit", ui);
        var scopedUi = Source("GmcSmeta.App/ActsEditorView.CreateAct.cs");
        var cascade = scopedUi.IndexOf("await SqlActLifecycleCommand.CaptureDeletionExtrasAsync", StringComparison.Ordinal);
        var confirmDelete = scopedUi.IndexOf("StyledMessageBox.ConfirmDelete", cascade, StringComparison.Ordinal);
        var submitDelete = scopedUi.IndexOf("await BeginScopedActWrite", confirmDelete, StringComparison.Ordinal);
        Assert.True(cascade >= 0 && confirmDelete > cascade && submitDelete > confirmDelete);
        var lifecycle = Source("GmcSmeta.Core/Db/SqlActLifecycleCommand.cs");
        var write = lifecycle.IndexOf("SqlServerActs.ApplyDelete", StringComparison.Ordinal);
        var verify = lifecycle.IndexOf("extraCascade.VerifyAfter(extrasAfter)", StringComparison.Ordinal);
        Assert.True(write >= 0 && verify > write);
        Assert.Contains("displayedCursor:target.ScopedCursor", scopedUi);
        Assert.Contains("finally { _openingScopedDeletion=false; }", scopedUi);
        Assert.Contains("ReferenceEquals(basis,_scopedInputs?.Deletion)", scopedUi);
        var capture=Source("GmcSmeta.App/ActsEditorView.ScopedWrites.cs");
        Assert.Contains("captureDeletion:false",capture);
        Assert.Contains("SqlActLifecycleCommand.CaptureDeletionEvidence(conn,tx,original,token)",capture);
        Assert.Contains("DeletionLinesDigest=original.NativeLinesDigest ?? ReadNativeDeletionLines",lifecycle);
        Assert.DoesNotContain("original.Header.Identity.Form.Length==0",capture);
        Assert.Contains("RequireDeletionEligibility(original)",lifecycle);
        Assert.Contains("Dependencies(bindGrossAdjustment:true)",lifecycle);
        Assert.Contains("current.Header.Identity.SameNative(h.Identity)",lifecycle);
        var specialReadback=lifecycle.IndexOf("RequireSurvivingSpecialForm(conn,tx,h.Identity,special)",StringComparison.Ordinal);
        Assert.True(specialReadback>write);
        Assert.Contains("reader.GetDouble(4),expected.RowsExact)!=expected",lifecycle);
        Assert.Contains("current.Header.UnselectedAmounts.SequenceEqual(h.UnselectedAmounts)",lifecycle);
        Assert.Contains("SELECT id,position_id,qty,qty_formula,price,work_price",lifecycle);
        Assert.Contains("SqlNativeValueWitness.WriteEvidence(writer,reader,column,token)",lifecycle);
        var nativeWitness=Source("GmcSmeta.Core/Db/SqlNativeValueWitness.cs");
        Assert.Contains("SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(reader.IsDBNull(ordinal)?null:reader.GetValue(ordinal)))",nativeWitness);
        Assert.Contains("reader.GetTextReader(ordinal)",nativeWitness);
        Assert.Contains("BinaryPrimitives.WriteUInt16LittleEndian",nativeWitness);
        Assert.Contains("writer.Write(length);",nativeWitness);
        Assert.Contains("writer.Write(hash.GetHashAndReset());",nativeWitness);
        var native=lifecycle.IndexOf("deletion.DeletionLinesDigest!=ReadNativeDeletionLines",StringComparison.Ordinal);
        var final=lifecycle.IndexOf("VerifyDraftDeletion(plan,h.ActId,after)",write,StringComparison.Ordinal);
        var receipt=lifecycle.IndexOf("return new(intent,applied);",final,StringComparison.Ordinal);
        Assert.True(native>=0 && write>native && final>write && receipt>final);
        Assert.Contains("after.Acts.Select(NativeAct)",lifecycle);
        Assert.Contains("item.Target.Field==\"ks3_explicit\"",lifecycle);
        Assert.Contains("after.Storage!.Ledger : item.Target.Field==\"ks3_optional_deductions\"",lifecycle);
        Assert.Contains("? after.Storage!.OptionalDeductions : after.Storage!.Order",lifecycle);
        Assert.Contains("if(!actual.Equals(item.Desired))",lifecycle);
        Assert.Contains("p.Shared || p.RetainOnDelete",lifecycle);
        Assert.Contains("current.LegalNativeGraph!=SqlActChargeCommand.ReadLegalNativeGraph(conn,tx,after,id)",lifecycle);
        Assert.Contains("(original.LegalNativeGraph! with { SelectedHeader=null })!=",lifecycle);
        Assert.Contains("SqlActChargeCommand.ReadLegalNativeGraph(conn,tx,legal,h.ActId)",lifecycle);
        Assert.True(lifecycle.IndexOf("RequireDeletionStorage(conn,tx,deletion,holdLock:false)",write,StringComparison.Ordinal)>write);
        var peers=Source("GmcSmeta.Core/Db/SqlActChargeCommand.cs");
        Assert.Contains("string OwnLines,string PeerLinesAndHeaders",peers);
        Assert.Contains("scope.Documents.Single(d=>d.Id==scope.SelectedDocumentId)",peers);
        Assert.Contains("doc.BaseContractId,excludedAct,SqlActChargeField.Pnr,true,token,true,\"\",completeLifecycle:true",peers);
        var extra=Source("GmcSmeta.Core/Db/SqlActExtraCommand.cs");
        Assert.Contains("ProtectedDeletionQueries(keys)",extra);
        Assert.Contains("ReadProtectedDeletion(r,positions.ToDictionary",extra);
        Assert.Contains("after.ProtectedLinks!=ProtectedLinks",extra);
        Assert.Contains("Positions.Where(p=>p.Shared || p.RetainOnDelete)",extra);
        Assert.Contains("ActQuantityFormulas.RequireAllowedStoredReferences(line.Formula,sources)",extra);
        Assert.Contains("nativeLinesVerified:true",extra);
        var group=Source("GmcSmeta.Core/Db/SqlServerKsExplicitGroups.cs");
        Assert.Contains("RemoveMembership:false",group);
        Assert.Contains("if(plan.RemoveMembership) WriteMeta",group);
        Assert.Contains("if(verifyAfter)",group);
        var sql = Source("GmcSmeta.Core/Db/SqlServerActs.cs");
        Assert.Contains("verifyAfter:expectedLines is null",sql);
        // Check the specific routes rather than counting unrelated guards added to other writers.
        var delete = sql.IndexOf("public static SqlServerDatabase.SaveResult Delete(", StringComparison.Ordinal);
        var setQty = sql.IndexOf("public static SqlServerDatabase.SaveResult SetQty(", delete, StringComparison.Ordinal);
        var toggle = sql.IndexOf("private static SqlServerDatabase.SaveResult ToggleSignedCore(", StringComparison.Ordinal);
        var add = sql.IndexOf("public static long AddExtraLine(", toggle, StringComparison.Ordinal);
        Assert.True(delete >= 0 && setQty > delete && toggle >= 0 && add > toggle);
        Assert.Contains("if (expectedContractId is long expected && expected != contractId)", sql[delete..setQty]);
        Assert.Contains("RequireLifecycleScope(conn, tx, originalScope.SelectedDocumentId, originalScope)", sql[delete..setQty]);
        Assert.Contains("CheckQuantityDocument(conn, tx, expectedContractId, expectedRevision, rev, documentBaseline)", sql[delete..setQty]);
        Assert.Contains("if (expectedContractId is long expected && expected != contractId)", sql[toggle..add]);
        Assert.Contains("CheckQuantityDocument(conn, tx, expectedContractId, expectedRevision, rev, documentBaseline)", sql[toggle..add]);
        Assert.Contains("WHERE a.id=@id AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0", sql);
    }

    [Fact]
    public void StageQuantityAndDeleteCannotAdoptRevisionAfterConfirmation()
    {
        var ui = Source("GmcSmeta.App/EstimateView.InlineStages.cs");
        var captured = ui.IndexOf("var inputDocument = _estimate;", StringComparison.Ordinal);
        var confirm = ui.IndexOf("StageAllocationPresentation.NeedsOverrunConfirmation(", captured, StringComparison.Ordinal);
        var recheck = ui.IndexOf("!ReferenceEquals(snapshot, _inlineStagesData) || inputNonce != _scopedReadNonce", confirm, StringComparison.Ordinal);
        var submit = ui.IndexOf("return AcceptStageCell(snapshot, row, index, source, change, input, graph);", recheck, StringComparison.Ordinal);
        Assert.True(captured >= 0 && confirm > captured && recheck > confirm && submit > recheck);
        Assert.Contains("!ReferenceEquals(source, current)", ui[recheck..submit]);
        var inline = Source("GmcSmeta.App/EstimateView.InlineStages.Commands.cs");
        var revision = inline.IndexOf("var revision = snapshot.Revision;", StringComparison.Ordinal);
        var delete = inline.IndexOf("case \"delete\":", StringComparison.Ordinal);
        var deleteConfirm = inline.IndexOf("if (!ConfirmStageCommand(", delete, StringComparison.Ordinal);
        var writer = inline.IndexOf("SqlServerStages.DeleteStage(_sqlConnectionString, id, revision, _contractId, snapshot.WriteBaseline)", StringComparison.Ordinal);
        Assert.True(revision >= 0 && delete > revision && deleteConfirm > delete && writer > deleteConfirm);
        Assert.Contains("!CanRunInlineStageCommand(snapshot)", inline);
        Assert.Contains("!InlineStageWriteContextCurrent(snapshot)", inline);
        var sql = Source("GmcSmeta.Core/Db/SqlServerStages.cs");
        Assert.Equal(2, sql.Split("expectedFullId is long expected && expected != fullId)").Length - 1);
        Assert.Contains("SqlServerTrash.KeepContract(conn, tx, stageId, allowStage: true)", sql);
        Assert.Contains("documentBaseline.ContractId != fullId", sql);
        Assert.Contains("CheckStageRevision(conn, tx, expectedFullId", sql);
        Assert.Contains("RequireStageDocumentBaseline(conn, tx, fullId", sql);
        Assert.Contains("CheckStageReadRevision", inline);
    }
}
