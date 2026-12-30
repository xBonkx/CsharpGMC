using GmcSmeta.Core.Domain;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateEditorPolicyTests
{
    [Theory]
    [InlineData("price", false, false, false, false, false, false, true, true, false, 0, true)]
    [InlineData("price", false, false, true, false, false, false, true, true, false, 0, false)]
    [InlineData("price", false, false, false, false, false, true, true, true, false, 0, false)]
    [InlineData("purchase_price", false, false, false, true, false, true, true, true, false, 0, true)]
    [InlineData("work_price", false, false, false, true, false, false, false, true, false, 0, false)]
    [InlineData("qty", false, false, false, true, false, false, true, true, false, 0, false)]
    [InlineData("basis", false, false, false, false, false, false, true, false, false, 0, false)]
    [InlineData("basis", false, false, false, false, false, false, true, true, false, 1, false)]
    [InlineData("area_manual", false, false, false, false, true, false, true, true, false, 0, false)]
    [InlineData("area_manual", false, false, false, false, false, false, true, true, false, 0, true)]
    [InlineData("name", true, false, false, false, false, false, true, true, false, 0, false)]
    [InlineData("note", false, false, false, false, false, false, true, true, true, 0, false)]
    public void CellPermissionPreservesRowLockAndSpecialColumnRules(string field, bool virtualRow, bool system,
        bool sub, bool group, bool areaSummary, bool locked, bool positionSmr, bool basisAllowed,
        bool conflict, int pending, bool expected) =>
        Assert.Equal(expected, EstimateEditorPolicy.CellAllowed(field, virtualRow, system, sub, group,
            areaSummary, locked, positionSmr, basisAllowed, conflict, pending));

    [Theory]
    [InlineData(true, "price", "разные", true)]
    [InlineData(true, "name", "разные", false)]
    [InlineData(false, "price", "разные", false)]
    public void MixedGroupDisplayValueIsNotAWrite(bool group, string field, string input, bool expected) =>
        Assert.Equal(expected, EstimateEditorPolicy.IsMixedPricePlaceholder(group, field, input));

    [Theory]
    [InlineData(0, 0, false, false, false, false, EstimateEditorPolicy.CloseAction.Allow)]
    [InlineData(1, 0, true, true, true, true, EstimateEditorPolicy.CloseAction.Wait)]
    [InlineData(0, 1, false, false, false, false, EstimateEditorPolicy.CloseAction.Wait)]
    [InlineData(0, 0, true, false, false, false, EstimateEditorPolicy.CloseAction.ConfirmWithoutReplay)]
    [InlineData(0, 0, false, true, false, false, EstimateEditorPolicy.CloseAction.ConfirmWithoutReplay)]
    [InlineData(0, 0, false, false, true, false, EstimateEditorPolicy.CloseAction.ConfirmWithoutReplay)]
    [InlineData(0, 0, false, false, false, true, EstimateEditorPolicy.CloseAction.ConfirmWithoutReplay)]
    public void CloseCannotDiscardPendingOrUnconfirmedWrites(int pending, int queued, bool blocked,
        bool readback, bool error, bool conflict, EstimateEditorPolicy.CloseAction expected) =>
        Assert.Equal(expected, EstimateEditorPolicy.CloseDisposition(pending, queued, blocked, readback, error, conflict));

    [Theory]
    [InlineData("summary", true, false, false, true, true, "summary")]
    [InlineData("materials", true, false, true, false, true, "materials")]
    [InlineData("totals", true, false, true, true, false, "totals")]
    [InlineData("summary", true, true, false, false, false, null)]
    [InlineData("materials", true, false, false, true, false, null)]
    [InlineData("totals", false, false, false, false, false, null)]
    [InlineData("estimate", true, false, false, false, false, null)]
    public void OnlyActiveCleanCostTabMayReadOnAttach(string mode, bool loaded, bool unsettled,
        bool summary, bool materials, bool totals, string? expected) =>
        Assert.Equal(expected, EstimateEditorPolicy.CostReadOnAttach(mode, loaded, unsettled, summary, materials, totals));

    [Fact]
    public void CellCommitRechecksPermissionBeforeQueueing()
    {
        var code = Source("EstimateView.Cells.cs");
        var start = code.IndexOf("private void EstimateGrid_CellEditEnding", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var admission = code.IndexOf("admitted=CanEditEstimateCell(row,field,formulaCommit?.GroupFifo);", start, StringComparison.Ordinal);
        var guard = code.IndexOf("if (!admitted)", admission, StringComparison.Ordinal);
        var scoped = code.IndexOf("e.Cancel = !TrySubmitScopedCell", guard, StringComparison.Ordinal);
        Assert.True(admission > start && guard > admission && scoped > guard);
        Assert.Contains("e.Cancel = true;", code[guard..scoped]);
        Assert.Contains("return;", code[guard..scoped]);
        var write = code.IndexOf("QueueGroupSave(row, field, input)", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && guard > start && write > guard);
    }

    [Theory]
    [InlineData("price","12,,3",false,null)]
    [InlineData("price","-1",false,null)]
    [InlineData("price","0",true,"0")]
    [InlineData("purchase_price","=5-5",true,"0")]
    [InlineData("qty","12x3",false,null)]
    [InlineData("purchase_price","-1",false,null)]
    [InlineData("work_price","=1/0",false,null)]
    [InlineData("qty","12,34",true,"12.34")]
    [InlineData("price","56.78",true,"56.78")]
    [InlineData("purchase_price","1 234,56",true,"1234.56")]
    [InlineData("price","=7777+0",true,"7777")]
    [InlineData("qty","",true,"0")]
    [InlineData("purchase_price","",true,null)]
    public void CanonicalPhysicalNumericValidationRejectsInvalidButRetainsWriterSemantics(
        string field,string input,bool accepted,string? expected)
    {
        var problem=SqlServerDatabase.ValidateCellInput(field,input,out var numeric,out _,out var value);
        Assert.True(numeric);
        Assert.Equal(accepted,problem is null);
        if(accepted)Assert.Equal(expected is null?(decimal?)null:
            decimal.Parse(expected,System.Globalization.CultureInfo.InvariantCulture),value);
    }

    [Fact]
    public void ScopedPhysicalNumericValidationPrecedesEveryEstimateWriterRoute()
    {
        var code=Source("EstimateView.ScopedCells.cs");
        var start=code.IndexOf("private bool TrySubmitScopedCell(",StringComparison.Ordinal);
        var end=code.IndexOf("private bool ScopedColorReady(",start,StringComparison.Ordinal);
        Assert.True(start>=0&&end>start);
        var route=code[start..end];
        var owner=route.IndexOf("if (!CanEditScopedCell(row, field,_scopedFormulaEdit?.GroupFifo) || _scopedReadNonce is not { } nonce) return false;",StringComparison.Ordinal);
        var validation=route.IndexOf("SqlServerDatabase.ValidateCellInput(field,input,out _,out _,out _) is {} invalid",StringComparison.Ordinal);
        var next=route.IndexOf("CrossTabNoteEditor(",StringComparison.Ordinal);
        var financial=route.IndexOf("TrySubmitFinancialRoot(",StringComparison.Ordinal);
        var fallback=route.IndexOf("SubmitFinancialInputAsync(",StringComparison.Ordinal);
        Assert.True(owner>=0&&validation>owner&&next>validation&&financial>validation&&fallback>financial);
        Assert.Contains("!row.IsGroup && field is (\"qty\" or \"price\" or \"purchase_price\" or \"work_price\")",route[owner..validation]);
        Assert.Contains("SetStatus(invalid,true);",route[validation..next]);
        Assert.Contains("return false;",route[validation..next]);
        // Physical rows inside a held group lane are admitted earlier, but
        // the actual typed reservation must first validate/project the input.
        var companyScalar=route.IndexOf("TryQueueCompanyEstimateGroupScalar(",StringComparison.Ordinal);
        var ordinaryScalar=route.IndexOf("TryQueueEstimateGroupScalar(",StringComparison.Ordinal);
        Assert.True(companyScalar>owner && ordinaryScalar>companyScalar && validation>ordinaryScalar);
        var grouped=Source("EstimateView.CostSummary.GroupWorkQueue.cs");
        var scalar=grouped[grouped.IndexOf("private bool TryQueueEstimateGroupScalar(",StringComparison.Ordinal)..];
        var scalarValidation=scalar.IndexOf("SqlServerDatabase.ValidateCellInput(field,input,out _,out _,out var value) is not null",StringComparison.Ordinal);
        Assert.True(scalarValidation>=0 && scalarValidation<scalar.IndexOf("new CostGroupReservation",StringComparison.Ordinal));
        var company=Source("EstimateView.CompanyGroupedScalar.cs");
        var companyRoute=company[company.IndexOf("private bool? TryQueueCompanyEstimateGroupScalar(",StringComparison.Ordinal)..];
        var project=companyRoute.IndexOf("series.TryProject(financial.Original,id,field,input,null,out var ticket)",StringComparison.Ordinal);
        Assert.True(project>=0 && project<companyRoute.IndexOf("new CostGroupReservation",StringComparison.Ordinal));
        Assert.Contains("SetStatus(SqlServerDatabase.ValidateCellInput(field,input,out _,out _,out _)",companyRoute[project..]);
        Assert.Contains("return false;",companyRoute[project..companyRoute.IndexOf("new CostGroupReservation",StringComparison.Ordinal)]);
        Assert.Contains("EstimateEditorPolicy.IsMixedPricePlaceholder",route);
        Assert.Contains("e.Cancel = !TrySubmitScopedCell(row, field, input,",Source("EstimateView.Cells.cs"));
    }
    [Theory]
    [InlineData("-1","-1")]
    [InlineData("=1-3","-2")]
    [InlineData("0","0")]
    [InlineData("",null)]
    public void WorkPlanningKeepsNegativeZeroAndNullNativeValues(string input,string? expected)
    {
        Assert.Null(SqlServerCostSummary.ValidatePlanningInput(input,out _,out var value));
        decimal? wanted=expected is null?null:decimal.Parse(expected,System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(wanted,value);
        foreach(var field in new[]{SqlPositionNumericField.WorkCost,SqlPositionNumericField.WorkSell})
        {
            var prepared=SqlPositionNumericPolicy.Prepare(field,SqlWriteValue.From(null),SqlWriteValue.From(null),input);
            Assert.True(prepared.Value.MatchesNative(wanted is decimal amount?(object)(double)amount:null));
            Assert.Null(prepared.Formula.Value);
        }
    }

    [Fact]
    public void OrdinaryCostRateValidationPrecedesBothAsyncFallbacksAndExcludesPlanningRows()
    {
        var materials=Source("EstimateView.Materials.cs");
        int begin=materials.IndexOf("private bool TrySubmitScopedMaterialsCell(",StringComparison.Ordinal);
        int canonical=materials.IndexOf("SqlServerDatabase.ValidateCellInput(field,input,out _,out _,out _) is {} invalid",begin,StringComparison.Ordinal);
        int originalPolicy=materials.IndexOf("MaterialsEditPolicy.Validate(",canonical,StringComparison.Ordinal);
        int queue=materials.IndexOf("TryQueueMaterialsFinancialRoot(",originalPolicy,StringComparison.Ordinal);
        int fallback=materials.IndexOf("SubmitScopedMaterialsFinancialPriceAsync(",queue,StringComparison.Ordinal);
        Assert.True(begin>=0&&canonical>begin&&originalPolicy>canonical&&queue>originalPolicy&&fallback>queue);
        var guard=materials[begin..canonical];
        Assert.Contains("MaterialsEditorUnchanged(editor,input)",guard);
        Assert.Contains("FinancialRootInputUnchanged(planRoot.Financial,row.PositionId,field,input)",guard);
        Assert.Contains("CostEditorUnchanged(editor.NativeLiteral,editor.Input,input)",materials);
        Assert.Contains("OrdinaryEstimateMoneyOwner && field is (\"price\" or \"purchase_price\")",guard);
        Assert.Contains("IsGroup:false, IsSub:false, IsWork:false, Source:{ParentId:null,Work:false,IsAreaSummary:false}",guard);
        Assert.Contains("SetStatus(invalid,true);",materials[canonical..originalPolicy]);
        Assert.Contains("return false;",materials[canonical..originalPolicy]);
        Assert.Contains("else",materials[canonical..originalPolicy]);

        var summary=Source("EstimateView.CostSummary.cs");
        begin=summary.IndexOf("internal void SummaryGrid_CellEditEnding(",StringComparison.Ordinal);
        int qty=summary.IndexOf("case \"qty\":",begin,StringComparison.Ordinal);
        int rates=summary.IndexOf("case \"m_ucost\":",qty,StringComparison.Ordinal);
        canonical=summary.IndexOf("SqlServerDatabase.ValidateCellInput(ordinaryField,text,out _,out _,out _) is {} invalid",rates,StringComparison.Ordinal);
        int work=summary.IndexOf("case \"w_ucost\":",canonical,StringComparison.Ordinal);
        fallback=summary.IndexOf("SubmitScopedSummarySinglePriceAsync(",work,StringComparison.Ordinal);
        Assert.True(begin>=0&&qty>begin&&rates>qty&&canonical>rates&&work>canonical&&fallback>work);
        Assert.Contains("text.Trim().Length == 0 || NumberText.Parse(text) is null",summary[qty..rates]);
        Assert.Contains("_scopedReadNonce is not null && OrdinaryEstimateMoneyOwner",summary[rates..canonical]);
        Assert.Contains("Kind:\"pos\", IsWork:false, IsTransport:false, HasKids:false, MemberIds:[var physical]",summary[rates..canonical]);
        Assert.Contains("SetStatus(invalid,true);",summary[canonical..work]);
        Assert.Contains("e.Cancel=true;",summary[canonical..work]);
        Assert.Contains("return;",summary[canonical..work]);
        Assert.Contains("goto case \"w_ucost\";",summary[canonical..work]);
        Assert.Contains("NumberText.Parse(text) is null",summary[work..fallback]);
    }
    [Fact]
    public void DirectEstimateTextUsesTheExactOwnerForBurstAndHistoryReadback()
    {
        var proof=Source("EstimateView.ScopedDiscount.cs");
        var burst=proof[proof.IndexOf("private bool VerifyScopedFinancialReadback",StringComparison.Ordinal)..];
        var clear=burst.IndexOf("_scopedCellReadbacks.Clear();",StringComparison.Ordinal);
        Assert.Contains("burstCells.MatchesReceipt(cell.Adapter, cell.Receipt)",burst[..clear]);
        var cells=Source("EstimateView.ScopedCells.cs");
        Assert.Contains("SqlSchema32NoteCommand text when text.IsDirectEstimateTextReadback || text.IsDirectEstimateColor =>",cells);
        Assert.Contains("MatchesEstimateTextReceipt(text, receipt)",cells);
        Assert.Contains("return current is not null && text.MatchesEstimateTextReadback(receipt, current);",cells);
        Assert.Contains("(text.IsDirectEstimateTextReadback || text.IsDirectEstimateColor)",burst[clear..]);
        Assert.Contains("loaded.Cells?.MatchesEstimateTextReceipt(text, pending.Receipt) == true",burst[clear..]);
        Assert.Contains("loaded.MaterialNoteReadbackOperation == pending.Command.Intent.OperationId",burst);
        Assert.Contains("receipt.Changes.All(Matches)", Source("EstimateView.ScopedCells.cs"));
    }

    [Fact]
    public void ScopedCellBurstSchedulesReadbackWithoutWaitingForRetryTimer()
    {
        var owner = Source("EstimateView.ScopedCells.cs");
        var receipts = owner[owner.IndexOf("private async Task CollectScopedCellReceiptsAsync(", StringComparison.Ordinal)..];
        receipts = receipts[..receipts.IndexOf("// WPF can retain a row transaction", StringComparison.Ordinal)];
        var drained = receipts.IndexOf("await queue.WhenIdleAsync();", StringComparison.Ordinal);
        var released = receipts.IndexOf("Interlocked.Decrement(ref _pendingWrites);", StringComparison.Ordinal);
        var guardedRefresh = receipts.IndexOf("Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(RunRequestedRefreshNow))", StringComparison.Ordinal);
        Assert.True(drained >= 0 && released > drained && guardedRefresh > released);
        Assert.Contains("_reloadTimer.Start();", receipts);
        var shell = Source("EstimateView.xaml.cs");
        var refresh = shell[shell.IndexOf("private async void RefreshAfterSave(", StringComparison.Ordinal)..
            shell.IndexOf("private async Task ReloadDocumentAsync(", StringComparison.Ordinal)];
        Assert.Contains("Volatile.Read(ref _pendingWrites) > 0", refresh);
        Assert.Contains("!TryFinishScopedCostEditorForReadback()", refresh);
        Assert.Contains("TryFinishScopedEstimateEditorForReadback()", refresh);
    }

    [Fact]
    public void ScopedGridCellsUseExistingQueueAndNeverFallThroughToLegacy()
    {
        var grid = Source("EstimateView.Cells.cs");
        Assert.Contains("return CanEditScopedCell(row, field,groupFifo)", grid);
        var scoped = grid.IndexOf("!TrySubmitScopedCell(row, field, input,", StringComparison.Ordinal);
        Assert.True(scoped >= 0 && scoped < grid.IndexOf("QueueGroupSave(row, field, input)", StringComparison.Ordinal));
        var owner = Source("EstimateView.ScopedCells.cs");
        Assert.Contains("SqlPositionFeedProjection.Read", owner);
        Assert.Contains("includeEstimateFields: !document.Locked", owner);
        Assert.Contains("maxRows: EstimateDragPlan.MaxPositions", owner);
        Assert.Contains("document.Locked ? SqlPositionFeedFields.PurchasePrice", owner);
        Assert.Contains("estimate.Locked && field != \"purchase_price\"", owner);
        Assert.Contains("requireInEstimate: true", owner);
        Assert.Contains("if (_serverConflict) RunRequestedRefreshNow();", owner);
        Assert.Contains("originals!.AdditionalText[(row.Id, field)]", owner);
        Assert.Contains("SqlSchema32NoteCommand.CreateEstimateColor", owner);
        Assert.Contains("() => TargetsCurrent() && CanWriteColor(), TargetsCurrent", Source("EstimateView.TemporaryView.cs"));
        Assert.Contains("requireUnsignedColor: true", owner);
        Assert.Contains("estimateColorIds: !includeEstimateColor || document.Locked ? null", owner);
        Assert.Contains("colorIds.Where(id => !additionalText.ContainsKey((id, \"cost_color\")))", owner);
        Assert.Contains("field: \"cost_color\", allowIneligible: true", owner);
        Assert.Contains("originals.Numbers.ContainsKey((row.Id, field))", owner);
        Assert.Contains("SqlSchema32NoteCommand.Create", owner);
        Assert.Contains("SqlPurchasePriceKeyCommand.CreateOwnedLogical", owner);
        Assert.Contains("SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup", owner);
        Assert.Contains("SqlCostGroupOriginal.FromOwnedEstimate(rows, groupKey)", owner);
        Assert.Contains("SqlPurchasePriceKeyCommand.CreateOwnedLogicalPriceLike", owner);
        Assert.Contains("await SaveScopedPriceLikeAsync(sourceId, field, expectedPlan, snapshot, selectionCurrent)", grid);
        Assert.Contains("ScopedPriceLikeReady(preview, field)", Source("EstimateView.TemporaryView.cs"));
        Assert.Contains("CanPasteScopedNumber", Source("EstimateView.Undo.cs"));
        Assert.Contains("ScopedPasteReady()", Source("EstimateView.TemporaryView.cs"));
        var paste = Source("EstimateView.Work.cs");
        Assert.Contains("var scopedNonce = _scopedReadNonce;", paste);
        Assert.Contains("var scopedCursor = _scopedCursor;", paste);
        Assert.Contains("scopedNonce != _scopedReadNonce", paste);
        Assert.Contains("ReferenceEquals(scopedCursor, _scopedCursor)", paste);
        Assert.Contains("ReferenceEquals(scopedOriginals, _scopedCells)", paste);
        Assert.Contains("await SubmitScopedCellAsync(prepared", paste);
        var prepare = paste.IndexOf("PrepareScopedNumeric(field, inputs, scopedOriginals!, scopedNonce!, session)", StringComparison.Ordinal);
        Assert.True(prepare >= 0 && prepare <
            paste.IndexOf("SqlServerDatabase.SaveNumericPasteAtomic(", StringComparison.Ordinal));
        Assert.Contains("SubmitScopedEstimateAsync(prepared", owner);
        Assert.DoesNotContain("new ContractCellSaveQueue", owner);
        Assert.Contains("reservation = _scopedOrder.Reserve();", owner);
        Assert.Contains("queue.EnqueueScoped(prepared, reservation)", owner);
        Assert.Contains("reservation?.DiscardIfUnused();", owner);
        Assert.Contains("!reservation.HasQueueAdmission", owner);
        Assert.Contains("SqlWriteQueueMode.MaxPendingCommands", owner);
        Assert.Contains("SqlWriteBinaryCodec.MaxPayloadBytes - burst.Bytes", owner);
        Assert.Contains("!burst.Pending.Contains((row.Id, field))", owner);
        Assert.Contains("number.AdvanceOwnedLogical(_scopedSession, confirmed)", owner);
        Assert.Contains("burst.Text[(item.Id, item.Field)] = note.AdvanceConfirmed(confirmed).Single()", owner);
        Assert.Contains("_scopedCellBurst?.Text.GetValueOrDefault((row.Id, field))", owner);
        Assert.Contains("field is \"note\" or \"basis\" or \"qty\"", owner);
        Assert.Contains("field == \"basis\" && _scopedCellBurst is not null ? 0 :", owner);
        Assert.Contains("estimate.BasisAllowed", owner);
        Assert.Contains("await queue.WhenIdleAsync()", owner);
        Assert.Contains("CellBurst: true", owner);
        Assert.Contains("receipt.RequiresScopedReconciliation(_scopedSession, item.Command.Intent)", owner);
        Assert.Contains("SqlWriteReceipt.IsConfirmedNonApplication(_scopedSession, item.Command.Intent, confirmed, journalOnly: true)", owner);
        Assert.Contains("await queue.SealScopedAndDrainAsync()", owner);
        var financial = Source("EstimateView.ScopedDiscount.cs");
        Assert.Contains("_scopedCellReadbacks.Values.All", financial);
        // Keep only the latest confirmed logical cell, not two independent
        // scalar/formula values that could match a different row identity.
        Assert.Contains("_scopedCellReadbacks[receipt.Changes[0].Target] = (prepared.Adapter, receipt);", financial);
        Assert.Contains("burstCells.MatchesReceipt(cell.Adapter, cell.Receipt)", financial);
        Assert.Contains("number.MatchesOwnedReadback(receipt, Numbers)", owner);
        Assert.Contains("receipt.Changes.All(Matches)", owner);
        Assert.DoesNotContain("_scopedCellReadbacks[change.Target] = change", financial);
        Assert.Contains("pending.CellBurst", financial);
        Assert.Contains("GetOrCreateScopedQueue", financial);
        Assert.Contains("!ScopedQueueIntentCurrent(prepared, _sqlConnectionString, nonce, cursor.ProtocolEpoch)", owner);
        Assert.Contains("!ScopedQueueIntentCurrent(prepared, _sqlConnectionString, nonce, cursor.ProtocolEpoch)", financial);
        Assert.Contains("_scopedReadNonce == nonce && _sqlConnectionString == connectionString", financial);
        Assert.Contains("_scopedCursor is { IsPartial: false } cursor && cursor.ProtocolEpoch == epoch", financial);
        Assert.Contains("prepared.Intent.ClientSessionId == _scopedSession && prepared.Intent.ProtocolEpoch == epoch", financial);
        Assert.Contains("Volatile.Read(ref _pendingWrites) == 0 && ScopedQueuePending == 0", financial);
        Assert.Contains("TryGetConfirmedBurstNumber", Source("EstimateView.Formulas.cs"));
        Assert.Contains("loaded.Cells?.Matches(change)", Source("EstimateView.ScopedDiscount.cs"));
        // A cell-only WPF commit can retain an idle row transaction.
        // Mandatory scoped readback must settle it, not poll forever.
        Assert.Contains("TryFinishScopedEstimateEditorForReadback()", owner);
        Assert.Contains("GridEditInteraction.FinishIdleRowEdit(EstimateGrid)", owner);
        Assert.Contains("GridEditInteraction.EditingCellContent(EstimateGrid)", owner);
        var failed=owner.IndexOf("private bool FailedScopedBurstOwnsReadback",StringComparison.Ordinal);
        var retain=owner.IndexOf("private void PreserveFailedScopedEditor",failed,StringComparison.Ordinal);
        var cost=owner.IndexOf("private bool TryFinishScopedCostEditorForReadback()",retain,StringComparison.Ordinal);
        var recovery=owner.IndexOf("private bool TryFinishScopedEstimateEditorForReadback()",cost,StringComparison.Ordinal);
        Assert.True(failed>=0 && retain>failed && cost>retain && recovery>cost);
        Assert.Contains("ReferenceEquals(burst.Document,_estimate)",owner[failed..retain]);
        Assert.Contains("ReferenceEquals(burst.Cursor,_scopedCursor)",owner[failed..retain]);
        Assert.Contains("burst.Accepted.LastOrDefault(a=>SameTarget(a.Recovery))",owner[retain..cost]);
        Assert.Contains("burst.UnfinishedRecovery",owner[retain..cost]);
        Assert.Contains("_cellRecovery.RecordFailure(attempt,false",owner[retain..cost]);
        var costCancel=owner.IndexOf("grid.CancelEdit(DataGridEditingUnit.Cell)",cost,StringComparison.Ordinal);
        Assert.Contains("PreserveFailedScopedEditor(burst",owner[cost..costCancel]);
        Assert.Contains("!FailedScopedBurstOwnsReadback(burst)",owner[cost..costCancel]);
        Assert.Contains("ReferenceEquals(material.Column,column)",owner[cost..costCancel]);
        Assert.Contains("ReferenceEquals(summary.Owner,burst.Cursor)",owner[cost..costCancel]);
        Assert.Contains("ReferenceEquals(content.Tag,totals)",owner[cost..costCancel]);
        var preserve=owner.IndexOf("PreserveFailedScopedEditor(burst,[(long)row.Id]",recovery,StringComparison.Ordinal);
        Assert.True(preserve>recovery);
        var cancel=owner.IndexOf("EstimateGrid.CancelEdit(DataGridEditingUnit.Cell)",preserve,StringComparison.Ordinal);
        Assert.True(cancel>preserve);
        Assert.Contains("PreserveFailedScopedEditor(burst,[(long)row.Id],field,editor.Text,row.Source.Name)",owner[recovery..cancel]);
        Assert.DoesNotContain("EnqueueScoped",owner[retain..cancel]);
        var reload = Source("EstimateView.xaml.cs");
        Assert.Contains("ScopedEstimateEditorReadbackPending", reload);
        Assert.Contains("!TryFinishScopedEstimateEditorForReadback()", reload);
        Assert.Contains("!TryFinishScopedCostEditorForReadback()", reload);
        Assert.Contains("estimateNoteIds: document.Locked ? null", owner);
        Assert.Contains("noteIds.Where(id => !notes.ContainsKey(id)).Chunk(SqlNoteWriteBaseline.MaxRefreshPositions)", owner);
        Assert.Contains("estimateScalarOnly: true, allowIneligible: true", owner);
        Assert.Contains("note.ProtocolEpoch != expectedEpoch", owner);
        Assert.Contains("(row.IsSub && field is not (\"note\" or \"area_manual\" or \"basis\" or \"qty\" or \"purchase_price\"))", owner);
        Assert.Contains("(row.IsAreaSummary && field is not (\"note\" or \"basis\"))", owner);
        // Additional note originals must enter only the note dictionary;
        // the wider customer-note scope cannot authorize a price or formula.
        var noteOnly = owner.IndexOf("if (noteAdmitted)", StringComparison.Ordinal);
        var endNote = owner.IndexOf("if (includeEstimateBasis && noteAdmitted)", noteOnly, StringComparison.Ordinal);
        Assert.True(noteOnly >= 0 && endNote > noteOnly);
        Assert.Contains("notes.Add(note.PositionId, note)", owner[noteOnly..endNote]);
        Assert.DoesNotContain("numbers.Add", owner[noteOnly..endNote]);
        Assert.DoesNotContain("additionalText.Add", owner[noteOnly..endNote]);
        var endBasis = owner.IndexOf("// Same bounded component projection", endNote, StringComparison.Ordinal);
        Assert.True(endBasis > endNote);
        Assert.Contains("field: \"basis\", estimateScalarOnly: true, allowIneligible: true", owner[endNote..endBasis]);
        Assert.Contains("basis.ProtocolEpoch != expectedEpoch", owner[endNote..endBasis]);
        Assert.Contains("additionalText.Add((basis.PositionId, basis.Field), basis)", owner[endNote..endBasis]);
        Assert.DoesNotContain("numbers.Add", owner[endNote..endBasis]);
        Assert.Contains("noteOnly: metadata.Kind != \"kp\" || metadata.IsStage", financial);
        Assert.Contains("includeEstimateColor: !metadata.IsStage && !cursor.IsPartial", financial);
        Assert.Contains("ReadSchema32EstimateColors(conn, tx,", owner);
        Assert.Contains("var pairedBudget = budget.Fork()", owner);
        Assert.Contains("foreach (var note in pairedNotes.Values) notes.Add(note.PositionId, note)", owner);
        Assert.Contains("budget = pairedBudget;", owner);
        Assert.Contains("_scopedCursor is { IsPartial: false }", owner);
        Assert.Contains("includeCostNote: pending?.Intent.Changes.Any(c => c.Target.Field == \"cost_note\" ||", financial);
        Assert.Contains("foreach (var id in colorIds) additionalText.Remove((id, \"cost_color\"));", owner);
        Assert.Contains("noteOnly ? Array.Empty<long>()", owner);
        Assert.Contains("noteOnly ? SqlPositionFeedFields.Note", owner);
        Assert.Contains("(!_inlineStagesOn || field is (\"note\" or \"basis\") && ScopedInlineNoteReady)", owner);
        Assert.Contains("ReferenceEquals(burst.StageSnapshot, _inlineStagesOn ? _inlineStagesData : null)", owner);
        Assert.Contains("ScopedInlineNoteReady && _scopedCells is { } originals", owner);
        Assert.Contains("prepared.Adapter is SqlSchema32NoteCommand color && (color.IsEstimateColorSelection || color.IsDirectEstimateColor)) &&", financial);
        Assert.Contains("if (adapter is SqlSchema32NoteCommand color && (color.IsEstimateColorSelection || color.IsDirectEstimateColor) &&",financial);
        Assert.Contains("!ScopedInlineNoteReady) return false;",financial);
        Assert.Contains("_stageEditSession is null", owner);
        Assert.Contains("_scopedCellBurst is { Running: false, StageSnapshot: not null }", owner);
        var stageMode = Source("EstimateView.InlineStages.cs");
        Assert.Contains("_scopedCellBurst is not null || _stageReadbackRequired", stageMode);
        Assert.Contains("_scopedCellBurst is null && !_stageReadbackRequired", stageMode);
        Assert.Contains("_scopedCellBurst is { Running: true } || (_scopedCellBurst is not null && !_refreshing)", stageMode);
    }

    [Fact]
    public void OptionalPaletteFallbackPublishesOnlyCompleteSameEpochCapture()
    {
        var owner = Source("EstimateView.ScopedCells.cs");
        var start = owner.IndexOf("if (colorAdmitted && !pairedPalette)", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = owner.IndexOf("// Manual m²", start, StringComparison.Ordinal);
        Assert.True(end > start);
        var fallback = owner[start..end];
        var fork = fallback.IndexOf("var colorBudget = budget.Fork();", StringComparison.Ordinal);
        var read = fallback.IndexOf("token, colorBudget,", StringComparison.Ordinal);
        var epoch = fallback.IndexOf("color.ProtocolEpoch != expectedEpoch", StringComparison.Ordinal);
        var stage = fallback.IndexOf("missingColors.Add(color);", StringComparison.Ordinal);
        var publish = fallback.IndexOf("foreach (var color in missingColors)", StringComparison.Ordinal);
        var charge = fallback.IndexOf("budget = colorBudget;", StringComparison.Ordinal);
        var reject = fallback.IndexOf("catch (SqlWriteDependencyException)", StringComparison.Ordinal);
        Assert.True(fork >= 0 && read > fork && epoch > read && stage > epoch &&
            publish > stage && charge > publish && reject > charge);
        Assert.DoesNotContain("additionalText.Add", fallback[..publish]);
        Assert.Contains("requireUnsignedColor: true", fallback);
        Assert.Contains("token.ThrowIfCancellationRequested()", fallback);
        Assert.Contains("original.EstimateScalarOnly == first.EstimateScalarOnly", owner);
    }

    [Fact]
    public void ExpandedPeerLeafCanResumeOnlyItsExactOwnGroupReadback()
    {
        // Integration fencing only: the existing writer/reader must still
        // prove each native position and the actual preceding receipt.
        var grid = Source("EstimateView.Cells.cs");
        var start = grid.IndexOf("private void EstimateGrid_BeginningEdit", StringComparison.Ordinal);
        var resume = grid.IndexOf("TryContinueEstimateGroupFifoReadback(row,field);", start, StringComparison.Ordinal);
        var admission = grid.IndexOf("e.Cancel = !CanEditEstimateCell(row, field);", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && resume > start && admission > resume);
        var dispatch = grid[start..resume];
        Assert.Contains("if (_refreshing && (row.IsGroup || _scopedCellBurst?.GroupLane is {Mode:\"estimate\"} ||", dispatch);
        Assert.Contains("row.DisplayIndentLevel==1 && _doc.CompanyId is null &&", dispatch);
        Assert.Contains("_scopedCellBurst is {PurchasePair:not null,GroupLane:null}", dispatch);
        Assert.Contains("field is (\"qty\" or \"price\" or \"purchase_price\")", dispatch);
        // Reuse the same one-position native proof and disjoint group key,
        // never admit a filtered-out/virtual/source-moved/equal-key row.
        var group = Source("EstimateView.CostSummary.GroupWorkQueue.cs");
        Assert.Contains("if(!EstimateGroupPhysicalSource(row,field,cells,identity))return false;", group);
        Assert.Contains("!EstimateGroupPhysicalMounted(row)", group);
        Assert.Contains("!GridSelectionScope.IsCurrentRow(EstimateGrid,row)", group);
        Assert.Contains("first.Pair.Key==key || first.Pair.Contains(row.Id)", group);
        Assert.Contains("InputVisitCurrent(lease) && CanContinueInputReadback(lease.Request,lease.Read,burst) && ExactEstimateGroupPromotionPrefix(burst)", group);
        Assert.Contains("EstimateGroupFifoAnchor(burst) is {} anchor && OwnCellReceipt(burst,anchor.Input)", group);
        Assert.Contains("EstimateGroupFifoEditorReady(row,field,readingOwn:true)", group);
        // A missing/stale/uncertain receipt still cannot retire the reader.
        var owner = Source("EstimateView.ScopedCells.cs");
        Assert.Contains("!CanContinueInputReadback(lease.Request,lease.Read,lease.Burst))return false;", owner);
        Assert.Contains("lease.Count==lease.Burst.Accepted.Count && (companyEstimatePromotion || ExactEstimateGroupPromotionPrefix(lease.Burst))", owner);
        Assert.Contains("lease.Burst.PurchasePair is not null && !estimateGroupPromotion", owner);
    }

    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", name)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name));
    }
}
