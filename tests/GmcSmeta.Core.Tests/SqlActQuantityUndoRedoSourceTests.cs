namespace GmcSmeta.Core.Tests;

public sealed class SqlActQuantityUndoRedoSourceTests
{
    private static string Read(string path)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", path)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", path));
    }

    [Fact]
    public void QuantityFormulaUndoRedoRebuildsExactInverseAndOwnHistory()
    {
        var quantity = Read("GmcSmeta.Core/Db/SqlActQuantityCommand.cs");
        Assert.Contains("if(IsStructural) throw new InvalidOperationException(", quantity);
        Assert.Contains("Quantity=postimage[row.Target],", quantity);
        Assert.Contains("Formula=original.FullFormulaScope", quantity);
        Assert.Contains("(string)postimage[row.FormulaTarget].Value!", quantity);
        Assert.Contains("HistoricalPrice=postimage.TryGetValue(row.HistoricalPriceTarget,out var price)", quantity);
        Assert.Contains("HistoricalWorkPrice=postimage.TryGetValue(row.HistoricalWorkTarget,out var work)", quantity);
        Assert.Contains("PositionalSmr=original.PositionalSmr is null ? null :", quantity);
        Assert.Contains("postimage[original.SmrTarget],", quantity);
        Assert.Contains("ExtraLines=original.FullFormulaScope ? ExpectedExtras(original,extraPlan) : null,", quantity);
        Assert.Contains("LinkedExtraEvidence=ExpectedExtraEvidence(original,extraPlan)", quantity);
        Assert.Contains("Charges=fullRest.Charges.Select(c=>c.Advance(", quantity);
        Assert.Contains("postimage[SqlActChargeCommand.Target(c)])).ToArray()", quantity);
        Assert.Contains("var inverse=SqlWriteUndoStep.FromConfirmed(owner,Intent,result).CreateInverse(operation,FixtureKind);", quantity);
        var inverseStart = quantity.IndexOf("internal SqlActQuantityCommand CreateInverse(", StringComparison.Ordinal);
        var inverseEnd = quantity.IndexOf("private void RequireIntent(", inverseStart, StringComparison.Ordinal);
        Assert.True(inverseStart >= 0 && inverseEnd > inverseStart);
        var inverseBody = quantity[inverseStart..inverseEnd];
        var confirm = inverseBody.IndexOf("SqlWriteUndoStep.FromConfirmed(owner,Intent,result).CreateInverse(operation,FixtureKind)", StringComparison.Ordinal);
        var reconstruct = inverseBody.IndexOf("var postimage=inverse.Changes.ToDictionary(change=>change.Target,change=>change.Expected);", StringComparison.Ordinal);
        var graph = inverseBody.IndexOf("var next=original with", StringComparison.Ordinal);
        Assert.True(confirm >= 0 && reconstruct > confirm && graph > reconstruct);
        Assert.DoesNotContain("SqlWriteReceipt.RequireConfirmed", inverseBody);
        Assert.Contains("!c.Identity.SameNative(h.Identity)", quantity);
        Assert.Contains("!displayed.Header.Identity.SameNative(current.Header.Identity)", quantity);
        Assert.Contains("!displayedGraph.Header.Identity.SameNative(current.Header.Identity)", quantity);
        Assert.Contains("!current.Header.Identity.SameNative(header.Identity)", quantity);
        Assert.Contains("!after.Header.Identity.SameNative(header.Identity)", quantity);
        Assert.Contains("? (double?)price.Value : row.HistoricalPrice,", inverseBody);
        Assert.Contains("? (double?)work.Value : row.HistoricalWorkPrice", inverseBody);
        Assert.Contains("var advanced=Dependencies(next).Where(e=>e.Target.Field is \"quantity_fixed_extras\" or \"quantity_linked_extra_evidence\");", quantity);
        Assert.Contains("inverse.Expectations.Where(e=>e.Target.Field is not (\"quantity_fixed_extras\" or \"quantity_linked_extra_evidence\"))", quantity);
        Assert.Contains("yield return new(row.Target,prior.Quantity,row.Quantity);", quantity);
        Assert.Contains("yield return new(row.FormulaTarget,SqlWriteValue.From(prior.Formula),SqlWriteValue.From(row.Formula));", quantity);
        Assert.Contains("yield return new(row.HistoricalPriceTarget,SqlWriteValue.From(prior.HistoricalPrice),SqlWriteValue.From(row.HistoricalPrice));", quantity);
        Assert.Contains("yield return new(row.HistoricalWorkTarget,SqlWriteValue.From(prior.HistoricalWorkPrice),SqlWriteValue.From(row.HistoricalWorkPrice));", quantity);
        Assert.Contains("changes=changes.Append(new(before.SmrTarget,before.PositionalSmr,", quantity);
        Assert.Contains("after.PositionalSmr ?? throw new InvalidDataException(", quantity);
        Assert.Contains("!current.OtherLines.SequenceEqual(original.OtherLines)", quantity);
        Assert.Contains("!current.FixedExtras.SequenceEqual(original.FixedExtras)", quantity);
        Assert.Contains("!SqlActExtraCommand.SameFormulaEvidence(displayed.LinkedExtraEvidence,current.LinkedExtraEvidence)", quantity);
        Assert.Contains("!SqlActExtraCommand.SameFormulaEvidence(current.LinkedExtraEvidence,original.LinkedExtraEvidence)", quantity);
        Assert.Contains("!SqlActExtraCommand.SameFormulaEvidence(after.LinkedExtraEvidence,current.LinkedExtraEvidence)", quantity);
        Assert.Contains("!Equals(current.PositionalSmr,original.PositionalSmr)", quantity);
        Assert.Contains("!after.FixedExtras.SequenceEqual(ExpectedExtras(current,extraPlan)) ||", quantity);
        Assert.Contains("after.Rows.Any(row=>!row.SameNative(expectedRows[row.PositionId]))", quantity);
        Assert.Contains("extraPlan.RequireAfter(after.LinkedExtraEvidence??throw new InvalidDataException(", quantity);
        // A native FLOAT volume keeps its exact bits; only the legacy next
        // input uses the six-decimal conversion.
        Assert.Contains("internal static decimal NativeAmount(SqlWriteValue value)", quantity);
        Assert.Contains("BitConverter.DoubleToInt64Bits", quantity);

        var undo = Read("GmcSmeta.Core/Db/SqlWriteUndoStep.cs");
        Assert.Contains("receipt.Changes.Select(c => new SqlWriteChange(c.Target, c.After, c.Before)),", undo);
        Assert.Contains("The confirmed receipt already holds exact before/after values and", undo);
        Assert.Contains("Retain only the non-written originals from the intent.", undo);

        var scoped = Read("GmcSmeta.App/ActsEditorView.ScopedWrites.cs");
        Assert.Contains("SqlActQuantityCommand quantity => PrepareInverse(quantity.CreateInverse(_scopedSession,step.Result,operation)),", scoped);
        Assert.Contains("redo ? \"Повтор своей правки\" : \"Отмена своей правки\",redo ? 1 : -1,step);", scoped);
        Assert.Contains("if(step.Command.Intent.ProtocolEpoch!=cursor.ProtocolEpoch ||", scoped);
        Assert.Contains("!SqlWriteReceipt.IsConfirmed(_scopedSession,step.Command.Intent,step.Result))", scoped);
        Assert.Contains("-1 => source is not null && _scopedUndo.Count!=0 && ReferenceEquals(_scopedUndo[^1],source),", scoped);
        Assert.Contains("1 => source is not null && _scopedRedo.Count!=0 && ReferenceEquals(_scopedRedo[^1],source),", scoped);
        Assert.Contains("if(pending.Direction<0) _scopedUndo.RemoveAt(_scopedUndo.Count-1);", scoped);
        Assert.Contains("else if(pending.Direction>0) _scopedRedo.RemoveAt(_scopedRedo.Count-1);", scoped);
        Assert.Contains("_scopedRedo.Clear();", scoped);
        Assert.Contains("var history=pending.Direction<0 ? _scopedRedo : _scopedUndo;", scoped);
        Assert.Contains("history.Add(new(pending.Command,result));", scoped);
    }

    [Fact]
    public void SpecialPositionalWorkRequiresCompleteNativeGraphAndTerminalReceiptProof()
    {
        var quantity=Read("GmcSmeta.Core/Db/SqlActQuantityCommand.cs");
        Assert.Contains("var specialGraph=fullFormulaScope && header.Identity.SpecialForm is not null;",quantity);
        Assert.Contains("(positional || specialGraph ? \" SELECT a.smr_amount\"+",quantity);
        Assert.Contains("reader.NextResult()!=(positional||specialGraph||captureRestMoney)",quantity);
        Assert.Contains("double? stored=positional ? reader.GetDouble(0) : null;",quantity);
        Assert.Contains("if(stored is double nativeSmr)",quantity);
        Assert.Contains("(original.Header.Identity.SmrMode==\"pos\" || original.LinkedExtraEvidence is not null ||",quantity);
        Assert.Contains("original.FullFormulaScope && original.Header.Identity.GrossAdjustmentCents!=0 || RequiresManualExtraProof",quantity);
        Assert.Contains("(!fullFormulaScope || header.Identity.SpecialForm is null))",quantity);
        Assert.Contains("Header.Identity.SmrBySystem || Header.Identity.ManualTotalCents!=-1",quantity);
        Assert.Contains("original.FixedExtras.Count!=0 && original.HasManualFinancialSettings",quantity);
        Assert.DoesNotContain("(graph.HasManualFinancialSettings && graph.LinkedExtraEvidence is not null)",quantity);
        Assert.Contains("!graph.FullFormulaScope || h.Identity.SectionJson.Length!=0",quantity);
        Assert.Contains("if(allowEmpty && original.Header.Identity.SectionJson.Length!=0 &&",quantity);
        Assert.DoesNotContain("Linked extra graph requires ordinary legal financial scope.",quantity);
        Assert.Contains("plannedExtras?.Edits.Any(edit=>edit.AfterLine is null)==true",quantity);
        var scoped=Read("GmcSmeta.App/ActsEditorView.ScopedWrites.cs");
        Assert.Contains("var adjustedExtraGraph=grossAdjustment!=0 && details.SmrMode!=\"pos\" && hasExistingExtra",scoped);
        Assert.Contains("expectedGrossAdjustmentCents:details.SmrMode==\"pos\" || adjustedExtraGraph ? grossAdjustment : 0L",scoped);
        Assert.Contains("if(quantityAdapter && graph is {Rows.Length:>0} && enabled.Contains(SqlActChargeCommand.FixtureKind))",scoped);
        Assert.DoesNotContain("charges.Count>0 && !adjustedExtraGraph",scoped);
        Assert.Contains("SqlActQuantityCommand.CaptureFullRest(graph,totals,acts,charges.Values)",scoped);
        Assert.Contains("if(graph.AllowExtraFinancialMetadata && graph.Header.Identity.SectionJson.Length==0)",scoped);
        Assert.Contains("fullRestGraph:graph",scoped);
        Assert.Contains("fullRestGraph:original.AllowExtraFinancialMetadata ? current : null",quantity);
        var charge=Read("GmcSmeta.Core/Db/SqlActChargeCommand.cs");
        Assert.Contains("!fullRestGraph.FullFormulaScope || !fullRestGraph.AllowExtraFinancialMetadata ||",charge);
        Assert.Contains("!selection.Order().SequenceEqual(SqlActQuantityCommand.FullRestFields(fullRestGraph))",charge);
        Assert.Contains("requireUnstaged==fullRestGraph.AllowChildStage",charge);
        Assert.Contains("requireUnstaged:fullRestGraph is null ? grossAdjustment!=0 : !fullRestGraph.AllowChildStage",charge);
        Assert.Contains("requireUnstaged:!graph.AllowChildStage,allowExtras:true,allowSpecialForms:true",scoped);
        Assert.Contains("graph.AllowChildStage && !graph.AllowExtraFinancialMetadata",quantity);
        Assert.Contains("e.Original.FullRestOnly || e.Original.Identity.Signed",charge);
        Assert.Contains("o.FullRestOnly!=(fullRestGraph is not null)",charge);
        Assert.Contains("{ FullRestOnly=FullRestOnly,DisplayedOpeningGraph=DisplayedOpeningGraph,SpecialFinancialCharge=SpecialFinancialCharge,",charge);
        Assert.Contains("ChargeFinancialStorageAbsent=ChargeFinancialStorageAbsent,ReviewedChargeReadbackGraph=ReviewedChargeReadbackGraph",charge);
        Assert.Contains("_scopedInputs?.FormulaGraph is {Header.Identity.GrossAdjustmentCents:not 0L}",scoped);
        Assert.Contains("_scopedInputs?.FormulaGraph is {HasManualFinancialSettings:true,FixedExtras.Count:>0}",scoped);
        Assert.Contains("!(positional && fullFormulaScope)",quantity);
        Assert.Contains("SELECT COUNT_BIG(*) FROM dbo.act_lines nl WHERE nl.act_id=a.id",quantity);
        Assert.Contains("SqlInteger.ReadInt64(reader,4)!=rows.Count(row=>row.Quantity.Value is not null)+extras.Count",quantity);
        Assert.Contains("AND p.parent_id IS NULL AND p.stage_src IS NULL AND EXISTS(",quantity);
        Assert.Contains("DATALENGTH(a.ds_extra)<=@specialTextBytes",quantity);
        Assert.Contains("specialWork=new(Ds(1),Ds(2),Ds(3));",quantity);
        var apply=quantity[quantity.IndexOf("private SqlWriteReceipt ApplyCore(",StringComparison.Ordinal)..];
        var audit=apply.IndexOf("SqlServerActs.LogQuantityBatch",StringComparison.Ordinal);
        var journal=apply.IndexOf("SqlWriteReceiptStore.Record",StringComparison.Ordinal);
        var read=apply.IndexOf("var afterHeader=initialOnly",StringComparison.Ordinal);
        var graph=apply.IndexOf("var after=ReadRows",StringComparison.Ordinal);
        var ds=apply.IndexOf("!current.SpecialWork.Equals(after.SpecialWork)",StringComparison.Ordinal);
        var actual=apply.IndexOf("return Receipt(intent,current,after,chargeChanges);",StringComparison.Ordinal);
        Assert.True(audit>=0 && journal>audit && read>journal && graph>read && ds>graph && actual>ds);
        Assert.Contains("wholeContractScope || RequiresTerminalGraph",apply);
        // R04 mixed deletion shares this terminal graph without requiring
        // special-form DS evidence for an ordinary act.
        Assert.Contains("internal bool RequiresTerminalGraph=>approvedOverrun is not null || IsStructural || RequiresSpecialWorkProof || RequiresManualExtraProof ||",quantity);
        Assert.Contains("internal bool AllowExtraFinancialMetadata { get; init; }",quantity);
        Assert.Contains("allowExtraFinancialMetadata:displayedGraph.AllowExtraFinancialMetadata",quantity);
        Assert.Contains("catch(SqlWriteDependencyException) when(tryExtraFinancialMetadata && !allowExtraFinancialMetadata && !allowChildStage)",quantity);
        Assert.Contains("if(header.ExtraFinancialStorageDigest is null) throw;",quantity);
        Assert.Contains("c.FullRestOnly!=graph.AllowExtraFinancialMetadata",quantity);
        Assert.Contains("if(allowEmpty && original.Header.Identity.SectionJson.Length!=0 &&",quantity);
        Assert.Contains("allowExtraFinancialMetadata:original.AllowExtraFinancialMetadata",apply);
        Assert.True(apply.IndexOf("afterHeader.ExtraFinancialStorageDigest!=current.Header.ExtraFinancialStorageDigest",StringComparison.Ordinal)>journal);
        Assert.DoesNotContain("ExtraFinancialStorageDigest",quantity[quantity.IndexOf("internal static void RequireDisplayedGraph",StringComparison.Ordinal)..quantity.IndexOf("private static Original CaptureExtraEvidence",StringComparison.Ordinal)]);
        Assert.Contains("tryExtraFinancialMetadata:true",scoped);
        Assert.Contains("graph?.AllowExtraFinancialMetadata!=true && graph?.AllowChildStage!=true;",scoped);
        Assert.Contains("_scopedInputs?.FormulaGraph is {AllowExtraFinancialMetadata:true}",scoped);
        Assert.Contains("!after.Header.Identity.SameNative(header.Identity)",apply);
        Assert.Contains("!afterHeader.UnselectedAmounts.SequenceEqual",apply);
        Assert.Contains("if(RequiresSpecialWorkProof && (current.SpecialWork is null",apply);
        Assert.Contains("extraPlan.RequireAfter(after.LinkedExtraEvidence",apply);
        Assert.Contains("&& !recordReceipt)",apply);
        var executor=Read("GmcSmeta.Core/Db/SqlWriteExecutor.cs");
        Assert.Contains("SqlActQuantityCommand { RequiresTerminalGraph: true } quantity",executor);
        Assert.Contains("quantity.ApplyAndRecord(conn, tx, intent)",executor);
    }

    [Fact]
    public void ExtendedFinancialClearUsesOnlyTheExistingTerminalQuantityGraph()
    {
        var scoped=Read("GmcSmeta.App/ActsEditorView.ScopedWrites.cs");
        var gate=scoped.IndexOf("var ordinaryExtraScope=",StringComparison.Ordinal);
        var add=scoped.IndexOf("var extras=extraDeletion && extraFormulas && sheet.Form.Length==0",gate,StringComparison.Ordinal);
        Assert.True(gate>=0 && add>gate);
        var predicate=scoped[gate..add];
        Assert.Contains("FullFormulaScope:true,FixedExtras.Count:>0",predicate);
        Assert.Contains("graph is {SpecialWork:not null,Header.Identity.SpecialForm:not null}",predicate);
        Assert.Contains("Header.Identity.SmrMode:\"pos\" or \"sum\" or \"percent\" or \"systems\"",predicate);
        Assert.Contains("graph.Header.Identity.GrossAdjustmentCents==extraGrossAdjustment",predicate);
        Assert.Contains("ordinaryExtraScope ||",predicate);
        Assert.Contains("completeExtraGraph",predicate);
        Assert.Contains("graph?.AllowExtraFinancialMetadata!=true && graph?.AllowChildStage!=true",predicate);
        var capture=scoped.IndexOf("SqlActQuantityCommand.CaptureForExtraSheetAsync",add,StringComparison.Ordinal);
        var plan=scoped.IndexOf("SqlActQuantityCommand.CreateFormulaOwnedSchema32",capture,StringComparison.Ordinal);
        var refusal=scoped.IndexOf("if(graphOnly && formulaCommand.IsStructural && !ScopedExtraRowAvailable(row))",plan,StringComparison.Ordinal);
        var submit=scoped.IndexOf("await SubmitScopedExtraQuantityInput(row,sheet,SqlWriteExecutor.Prepare(formulaCommand.Intent,formulaCommand)",refusal,StringComparison.Ordinal);
        Assert.True(capture>add && plan>capture && refusal>plan && submit>refusal);
        Assert.DoesNotContain("parsed.Quantity>0.000001m",scoped[refusal..submit]);
        Assert.Contains("linkedDeletionTarget.HasValue && displayedGraph is {Header.Identity.GrossAdjustmentCents:not 0L}",scoped);
        Assert.Contains("expectedGrossAdjustmentCents:displayedExtraHeader?.Identity.GrossAdjustmentCents??0L",scoped);
        var quantity=Read("GmcSmeta.Core/Db/SqlActQuantityCommand.cs");
        Assert.DoesNotContain("original.Header.Identity.GrossAdjustmentCents!=0 && original.Header.Identity.SmrMode!=\"pos\"",quantity);
        Assert.DoesNotContain("selectedClears",quantity);
        Assert.Contains("ActCommandPolicy.PlanFormulaUpdates(",quantity);
        Assert.Contains("SqlActExtraCommand.BuildFormulaPlan(",quantity);
        Assert.Contains("if(allowEmpty && original.Header.Identity.SectionJson.Length!=0 &&",quantity);
        Assert.Contains("plannedExtras?.Edits.Any(edit=>edit.AfterLine is null)==true",quantity);
        Assert.Contains("internal bool RequiresTerminalGraph=>approvedOverrun is not null || IsStructural || RequiresSpecialWorkProof",quantity);
    }

    [Fact]
    public void ExistingExtraChildStageUsesCompleteGraphAndExactProtectedLinks()
    {
        var quantity=Read("GmcSmeta.Core/Db/SqlActQuantityCommand.cs");
        Assert.Contains("header=ReadHeader(true,false);",quantity);
        Assert.Contains("header=ReadHeader(true,true);",quantity);
        Assert.Contains("requireUnstaged:!childStage",quantity);
        Assert.Contains("allowChildStage:displayedGraph.AllowChildStage",quantity);
        Assert.Contains("displayed.AllowChildStage!=current.AllowChildStage",quantity);
        Assert.Contains("allowChildStage:original.AllowChildStage",quantity);
        Assert.Contains("requireUnstaged:!original.AllowChildStage,currentInTransaction:current.Header",quantity);
        Assert.Contains("extraPlan is { } stagePlan && stagePlan.Edits.Any(edit=>",quantity);
        Assert.DoesNotContain("original.FullFormulaScope || original.FixedExtras.Count==0",quantity);
        Assert.DoesNotContain("child stage requires an existing extra",quantity);
        Assert.Contains("edit.Position.Unsafe &&",quantity);
        Assert.DoesNotContain("selectedClears",quantity);
        Assert.Contains("!edit.Position.RetainOnDelete || stagePlan.Evidence.ProtectedLinks is not {Count:>0}",quantity);
        var extra=Read("GmcSmeta.Core/Db/SqlActExtraCommand.cs");
        Assert.Contains("r.GetInt32(retainedExtra)==1 && r.GetInt32(unsafeExtra)==0",extra);
        Assert.Contains("original.AllowExtraFinancialMetadata || original.AllowChildStage ||",quantity);
        Assert.Contains("extraPlan?.Evidence.ProtectedLinks is {Count:>0};",quantity);
        Assert.Contains("AND p.out_of_kp=0 AND p.stage_src IS NULL",quantity);
        Assert.Contains("requireUnstaged:true,allowExtras:true,allowSpecialForms:true,readModel:readModel);",quantity);
        var header=Read("GmcSmeta.Core/Db/SqlActChargeCommand.cs");
        Assert.Contains("AND c.stage_of IS NULL AND c.stage_rest=0",header);
        Assert.Contains("OR p.stage_src IS NOT NULL))",header);
        var scoped=Read("GmcSmeta.App/ActsEditorView.ScopedWrites.cs");
        Assert.Contains("graph?.AllowExtraFinancialMetadata!=true && graph?.AllowChildStage!=true;",scoped);
        Assert.Contains("_scopedInputs?.FormulaGraph is {AllowChildStage:true}",scoped);
        Assert.Contains("graphOnly && formulaCommand.IsStructural",scoped);
    }

    [Fact]
    public void QuantityReceiptReadbackChecksBothRatesInTheExistingSnapshot()
    {
        var readback=Read("GmcSmeta.Core/Db/SqlActReceiptReadback.cs");
        Assert.Contains("SqlFeedSnapshot.RequireSnapshot(conn,tx)",readback);
        // Repeat SQL only for receipt IDs not already proved against both
        // physical historical rates in the current authoritative Snapshot.
        Assert.Contains("quantity?.ReceiptOrdinaryRates().Where(r=>formulaCoverage?.OrdinaryPositions.Contains(r.PositionId)!=true).ToDictionary(r=>r.PositionId)",readback);
        Assert.Contains("quantity?.ReceiptExtraRates().Where(r=>formulaCoverage?.ExtraLines.Contains(r.LineId)!=true).ToDictionary(r=>r.LineId)",readback);
        var quantity=Read("GmcSmeta.Core/Db/SqlActQuantityCommand.cs");
        Assert.Contains("rates.Price?.MatchesNative((object?)row.HistoricalPrice ?? row.Price.Value)==true",quantity);
        Assert.Contains("rates.WorkPrice?.MatchesNative((object?)row.HistoricalWorkPrice ?? row.WorkPrice.Value)==true",quantity);
        Assert.Contains("SameNativeAmount((double)Price.Value!,line.Price)",quantity);
        Assert.Contains("SameNativeAmount((double)WorkPrice.Value!,line.WorkPrice)",quantity);
        var formula=Read("GmcSmeta.Core/Db/SqlActQuantityCommand.FormulaReadback.cs");
        Assert.Contains("!MatchReadbackRates(before,row,after,false,ref witnessed)",formula);
        Assert.Contains("extra.MatchesNativeLine(line)",formula);
        Assert.Contains("SameNativeAmount(row.HistoricalPrice??(double)row.Price.Value!,line.Price)",formula);
        Assert.Contains("SameNativeAmount(row.HistoricalWorkPrice??(double)row.WorkPrice.Value!,line.WorkPrice)",formula);
        Assert.Contains("!physical.Matches(position,line)) continue;",formula);
        var extra=Read("GmcSmeta.Core/Db/SqlActExtraCommand.FormulaReadback.cs");
        Assert.Contains("physical.Matches(position,line)",extra);
        Assert.Contains("ordinaryRates?.Keys.Any(id=>!positions.ContainsKey(id))",readback);
        Assert.Contains("extraRates?.Keys.Any(id=>!lines.ContainsKey(id))",readback);
        Assert.Contains("al.qty,al.qty_formula,al.price,p.system_id,al.work_price",readback);
        Assert.Contains("rates.Price is null ? hasLine",readback);
        Assert.Contains("!witness.Matches(reader,14,rates.Price)",readback);
        Assert.Contains("!witness.Matches(reader,15,rates.WorkPrice!)",readback);
        Assert.Contains("!witness.Matches(reader,7,rates.Price)",readback);
        Assert.Contains("!witness.Matches(reader,9,rates.WorkPrice)",readback);
        Assert.Contains("ordinaryRates?.ContainsKey(id)!=true",readback);
    }

}
