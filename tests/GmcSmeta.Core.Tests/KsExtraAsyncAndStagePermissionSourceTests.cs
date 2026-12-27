namespace GmcSmeta.Core.Tests;

public sealed class KsExtraAsyncAndStagePermissionSourceTests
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
    public void CreationDraftBeforeSourceReadNeverEntersGridAndIsRemovedOnOwnerChangeOrTerminalResult()
    {
        var more=Read("GmcSmeta.App/ActsEditorView.MoreCommands.cs");
        var confirmed=more.IndexOf("dialog.ShowDialog() != true || draft is not",StringComparison.Ordinal);
        var draft=more.IndexOf("ShowExtraCreationDraft(sheet,value.Name",confirmed,StringComparison.Ordinal);
        var proof=more.IndexOf("await ReadScopedExtraAsync(target,sheet,value.SystemId)",draft,StringComparison.Ordinal);
        var submit=more.IndexOf("await SubmitScopedExtraAsync",proof,StringComparison.Ordinal);
        Assert.True(confirmed>=0 && draft>confirmed && proof>draft && submit>proof);
        var scoped=Read("GmcSmeta.App/ActsEditorView.ScopedWrites.cs");
        var overlay=scoped[scoped.IndexOf("private Action? ShowExtraCreationDraft",StringComparison.Ordinal)..
            scoped.IndexOf("private async Task SubmitScopedExtraAsync",StringComparison.Ordinal)];
        Assert.Contains("IsHitTestVisible=false,Focusable=false",overlay);
        Assert.Contains("ReferenceEquals(ScopedReadCursor,cursor)",overlay);
        Assert.Contains("ReferenceEquals(_sheet,sheet)",overlay);
        Assert.Contains("EditorRoot.Children.Remove(label)",overlay);
        Assert.DoesNotContain("new KsRowVm",overlay);
        Assert.DoesNotContain("_rows.",overlay);
        Assert.DoesNotContain("BeginScopedActWrite",overlay);
        Assert.DoesNotContain("SqlWriteExecutor",overlay);
    }

    [Fact]
    public void ExtraEditDoesNotBlockDispatcherAndReloadsReturnedPositionId()
    {
        var code = Read("GmcSmeta.App/ActsEditorView.xaml.cs");
        var start = code.IndexOf("private async void EditExtraDialog(", StringComparison.Ordinal);
        var end = code.IndexOf("private async void Props_Click(", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var method = code[start..end];
        Assert.DoesNotContain("GetAwaiter().GetResult()", method);
        Assert.Contains("await RunActWriteAsync(() => SqlServerActs.UpdateExtraLine(", method);
        Assert.Contains("await ReloadAsync(target.ActId, reuseList: false);", method);
        Assert.Contains("candidate.PositionId == savedId && candidate.InAct", method);
        Assert.Contains("Результат сохранения не подтверждён", method);
        Assert.Contains("!GridEditInteraction.TryCommitEditor(ActGrid)", method);
        Assert.Contains("await ReadScopedExtraAsync(target,displayed,line.SystemId,protectedEditTarget:positionId)", method);
        Assert.Contains("protectedEditTarget:protectedEditTarget", Read("GmcSmeta.App/ActsEditorView.ScopedWrites.cs"));
        var extra = Read("GmcSmeta.Core/Db/SqlActExtraCommand.cs");
        Assert.Contains("var protectedTarget=linkedDeletionTarget??protectedEditTarget", extra);
        Assert.Contains("original.ProtectedEditTarget is long editTarget", extra);
        Assert.Contains("after.ProtectedDeletion!=current.ProtectedDeletion", extra);
        Assert.Contains("Unsafe=false,RetainOnDelete=false", extra);
        Assert.Contains("SubmitScopedExtraAsync(SqlActExtraCommand.Edit", method);
        var scoped = Read("GmcSmeta.App/ActsEditorView.ScopedWrites.cs");
        Assert.Contains("SqlActExtraCommand=>ScopedExtraCanSubmit", scoped);
        Assert.Contains("SqlActExtraCommand { IsMetadataEdit:true }=>ScopedExtraEditCanSubmit",scoped);
        Assert.Contains("protectedEditTarget.HasValue?ScopedExtraEditCanSubmit",scoped);
        Assert.Contains("CanRead() && CanOpenExtraEdit(hit)",code);
        Assert.Contains("CanOpenExtraEdit(row) && menuCurrent?.Invoke() != false",method);
        Assert.Contains("SqlActExtraCommand { IsDeletion:true }=>ScopedExtraDeleteCanSubmit",scoped);
        Assert.Contains("var extras=extraDeletion && extraFormulas && sheet.Form.Length==0 && ordinaryExtraScope;",scoped);
        Assert.Contains("var extraDeletion=extraAdapter && (extraGrossAdjustment==0 && sheet.Form.Length==0 && ordinaryExtraScope ||",scoped);
        Assert.Contains("graph is {SpecialWork:not null,Header.Identity.SpecialForm:not null}",scoped);
        Assert.Contains("var ordinaryExtraScope=!details.SmrBySystem && details.ManualTotalCents==-1 &&",scoped);
        Assert.Contains("var header=graph is { } captured",scoped);
        Assert.Contains("if(hasExistingExtra) extraEditHeader=header;",scoped);
        Assert.Contains("expectedGrossAdjustmentCents:displayedExtraHeader?.Identity.GrossAdjustmentCents??0L",scoped);
        Assert.Contains("!ReferenceEquals(_scopedInputs?.ExtraEditHeader,displayedExtraHeader)",scoped);
        Assert.Contains("!displayedExtraHeader.Identity.SameNative(basis.Header.Identity)",scoped);
        Assert.Contains("!displayedExtraHeader.Value.Equals(basis.Header.Value)",scoped);
        var clearAvailability=scoped[scoped.IndexOf("private bool CanClearScopedSelection(",StringComparison.Ordinal)..
            scoped.IndexOf("private async Task ClearScopedMixedAsync(",StringComparison.Ordinal)];
        Assert.Contains("Func<List<KsBatchPosition>>? resolve = null", clearAvailability);
        Assert.Contains("if(!ScopedCanSubmit || ScopedChargeHasPendingInput()) return false;", clearAvailability);
        Assert.Contains("var active=(resolve?.Invoke() ?? SelectedPositionStates(rows)).Where(row=>row.LineQty!=0m).ToArray();",clearAvailability);
        Assert.Contains("if(active.Length==0) return false;", clearAvailability);
        Assert.Contains("_scopedInputs!.Quantities.ContainsKey(row.PositionId)", clearAvailability);
        Assert.Contains("List<KsBatchPosition> ResolveOpeningStates() => openingStates ??= SelectedPositionStates(menuRows);",code);
        Assert.Contains("clear.IsEnabled = CanClear(ResolveOpeningStates) && menuRows.Length>0;",code);
        Assert.Contains("openingStates = null; // no retained opening projection on the menu",code);
        Assert.Contains("clear.Click += (_, _) => { if (CanClear()) ClearSelected_Click(sender, new RoutedEventArgs()); };",code);
        Assert.Contains("if(!CanClearScopedSelection(scopedSelection)) return;",code);
        Assert.Contains("CanClearScopedSelection(selection) && _scopedInputs?.FormulaGraph is not null",scoped);
        Assert.Contains("KsBatchQuantities.Clear(SelectedPositionStates(selection)).SequenceEqual(edits)",scoped);
        Assert.Contains("var scopedStates=SelectedPositionStates(scopedSelection)",code);
        Assert.Contains("if(extraIds.Count!=0)",code);
        Assert.Contains("linkedDeletionTarget.HasValue?ScopedExtraDeleteCanSubmit:ScopedExtraCanSubmit",scoped);
        Assert.Contains("CanExtraDelete()",code);
        Assert.Contains("DeleteScopedExtraAsync(hit,menuTarget,CanExtraDelete)",code);
        Assert.Contains("captureFormulaEffects:true",code);
        Assert.Contains("SqlActExtraCommand.SetQuantity(scopedTarget.ScopedNonce!",code);
        Assert.Contains("SqlActExtraCommand { IsStructural:true, SupportsStructuralHistory:false }", scoped);
        Assert.Contains("SqlActQuantityCommand { IsStructural:true }", scoped);
        Assert.Contains("SqlActQuantityCommand.CaptureForExtraSheetAsync", scoped);
        Assert.Contains("!ReferenceEquals(_scopedInputs?.FormulaGraph,displayedGraph)",scoped);
        var quantity=Read("GmcSmeta.Core/Db/SqlActQuantityCommand.cs");
        Assert.Contains("RequireDisplayedGraph(displayedGraph,current);",quantity);
        Assert.Contains("!displayed.OtherLines.SequenceEqual(current.OtherLines)",quantity);
        Assert.Contains("SqlActQuantityCommand.RequireDisplayedExtraLines(displayedGraph,sheet,basis)",scoped);
        Assert.Contains("extra.MatchesNativeLine(line)",quantity);
        Assert.Contains("ordinary.HistoricalWorkPrice??",quantity);
        Assert.Contains("SqlActQuantityCommand.CreateFormulaOwnedSchema32(target.ScopedNonce!,graph", scoped);
        Assert.Contains("extra.ReadConfirmedCreatedIdAsync", scoped);
        Assert.Contains("SqlActExtraCommand extra => PrepareInverse(extra.CreateInverse", scoped);
        Assert.Contains("SubmitScopedExtraAsync(SqlActExtraCommand.Add",
            Read("GmcSmeta.App/ActsEditorView.MoreCommands.cs"));
        var move = Read("GmcSmeta.App/ActsEditorView.ExtraMenu.cs");
        Assert.Contains("SubmitScopedExtraAsync(SqlActExtraCommand.Move", move);
        Assert.Contains("ReadScopedExtraAsync(scopedTarget,displayed,row.SystemId,protectedEditTarget:row.PositionId)", move);
        Assert.Contains("allowProtectedLinks:action is Action.Delete or Action.Edit or Action.Move", extra);
    }

    [Fact]
    public void SpecialExtraDeletionCapturesReadOnlyGraphWithoutOpeningQuantityWriter()
    {
        var scoped = Read("GmcSmeta.App/ActsEditorView.ScopedWrites.cs");
        Assert.Contains("quantityAdapter || extraAdapter && hasExistingExtra && sheet.Form.Length!=0", scoped);
        Assert.Contains("if(graph is not null && quantityAdapter)", scoped);
        Assert.Contains("else if(quantityAdapter && manualSmr && formulaSourcesComplete)", scoped);
        Assert.Contains("formulaSourcesComplete=false;return;", scoped);
        Assert.Contains("formulaSources.Add(id);", scoped);
        Assert.Contains("formulaSources.UnionWith(ActQuantityFormulas.StoredReferenceIds(formula))", scoped);
        Assert.Contains("var plainIds=hasFormula ? ids.Where(id=>!formulaSources.Contains(id)).ToArray() : ids;", scoped);
        Assert.Contains("allowUnrelatedFormulas:hasFormula", scoped);
        Assert.Contains("SqlActQuantityCommand.SupportsIndependentFormulaQuantityHeader(graph.Header)", scoped);
        Assert.Contains("AllowUnrelatedFormulas=independentFormulaRows && formulaSourcesComplete && !formulaSources.Contains(row.PositionId)", scoped);
        Assert.Contains("if(quantityAdapter && graph is {Rows.Length:>0}", scoped);
        Assert.Contains("quantityAdapter ? graph : null,fullRest", scoped);
        Assert.Contains("!quantityAdapter && extraDeletion ? graph : null", scoped);
        Assert.Contains("linkedDeletionTarget.HasValue ? _scopedInputs?.ExtraDeleteOnlyGraph : null", scoped);
        Assert.Contains("(_scopedInputs?.ExtraDeleteOnlyGraph is null && ScopedExtraRowAvailable(row))", scoped);
        Assert.Contains("graph.Header.Identity.GrossAdjustmentCents==extraGrossAdjustment", scoped);
        Assert.Contains("graph is {SpecialWork:not null,Header.Identity.SpecialForm:not null}", scoped);
        var editor = Read("GmcSmeta.App/ActsEditorView.xaml.cs");
        Assert.Contains("remove.IsEnabled=CanExtraDelete();", editor);
        Assert.Contains("ToolTipService.SetShowOnDisabled(remove,true);", editor);
        Assert.Contains("DeleteScopedExtraAsync(hit,menuTarget,CanExtraDelete)", editor);
    }

    [Fact]
    public void ExtraMetadataEditSelectsTheModeSpecificGateAtBothEntrypointsAndAcrossTheModal()
    {
        var editor = Read("GmcSmeta.App/ActsEditorView.xaml.cs");
        Assert.Contains("private bool CanOpenExtraEdit(", editor);
        var admission = editor.Split("private bool CanOpenExtraEdit(", StringSplitOptions.None)[1]
            .Split("private void ActGrid_DoubleClick(", StringSplitOptions.None)[0];
        Assert.Contains("_scopedReadNonce is null ? !_signed && !_contractLocked : ScopedExtraEditRowAvailable(row)", admission);
        Assert.Contains("!row.IsSection && !ActSameGroupRowCollapsed(row) && row.OutOfKp && row.InAct", admission);
        var doubleClick = editor.Split("private void ActGrid_DoubleClick(", StringSplitOptions.None)[1]
            .Split("private void ActGrid_ContextMenuOpening(", StringSplitOptions.None)[0];
        Assert.Contains("ContextMenuTarget.MouseCellAt(ActGrid, e.GetPosition(ActGrid))", doubleClick);
        Assert.Contains("ReferenceEquals(ActGrid.CurrentCell.Column, hit.Column)", doubleClick);
        Assert.Contains("ReferenceEquals(ActGrid.CurrentCell.Item, row)", doubleClick);
        Assert.Contains("CanOpenExtraEdit(row)", doubleClick);
        Assert.Contains("EditExtraDialog(row.PositionId, RowCurrent)", doubleClick);
        Assert.Contains("bool CanExtra() => CanRead() && CanOpenExtraEdit(hit);", editor);

        var modal = editor.Split("private async Task EditExtraDialogCoreAsync(", StringSplitOptions.None)[1]
            .Split("private async void Props_Click(", StringSplitOptions.None)[0];
        var read = modal.IndexOf("await ReadScopedExtraAsync(", StringComparison.Ordinal);
        var click = modal.IndexOf("dialog.ShowDialog()", StringComparison.Ordinal);
        var submit = modal.IndexOf("await SubmitScopedExtraAsync(SqlActExtraCommand.Edit", StringComparison.Ordinal);
        var legacy = modal.IndexOf("await RunActWriteAsync(() => SqlServerActs.UpdateExtraLine(", StringComparison.Ordinal);
        Assert.True(read >= 0 && click > read && submit > click && legacy > submit);
        Assert.Contains("CanOpenExtraEdit(row)", modal[..read]);
        Assert.Contains("ReferenceEquals(displayed, _sheet)", modal[..read]);
        Assert.Contains("ReferenceEquals(ActGrid.ItemsSource, rows)", modal[..read]);
        Assert.Contains("IsCurrentReadCommand(target)", modal[..read]);
        Assert.Contains("if (!CurrentExtra()) return;", modal[read..click]);
        Assert.Contains("!CurrentExtra() || !GridEditInteraction.TryCommitEditor(ActGrid) || !CurrentExtra()", modal[click..submit]);
        Assert.DoesNotContain("_contractLocked", modal);
    }

    [Fact]
    public void OwnedExtraMoveUsesTheSameMetadataAdmissionButNeverMovesSharedRows()
    {
        var source = Read("GmcSmeta.App/ActsEditorView.ExtraMenu.cs");
        var gate = source.Split("private bool CanMoveExtra(", StringSplitOptions.None)[1]
            .Split("private void AddExtraMoveCommands(", StringSplitOptions.None)[0];
        Assert.Contains("_actId == actId && CanOpenExtraEdit(row)", gate);
        Assert.Contains("_scopedReadNonce is not null || !string.IsNullOrWhiteSpace(revision) && _revision == revision", gate);
        Assert.Contains("_rows?.Contains(row) == true && !_sharedExtraIds.Contains(row.PositionId)", gate);
        Assert.DoesNotContain("_contractLocked", gate);
    }

    [Fact]
    public void Scoped_extra_move_changes_one_display_row_before_protected_read_and_fifo()
    {
        var code = Read("GmcSmeta.App/ActsEditorView.ExtraMenu.cs");
        var move = code[code.IndexOf("private async Task MoveExtraFromMenuAsync(", StringComparison.Ordinal)..];
        var accepted = move.IndexOf("anchorId = anchor.Id;", StringComparison.Ordinal);
        var preview = move.IndexOf("ShowScopedExtraMovePreview(", StringComparison.Ordinal);
        var read = move.IndexOf("await ReadScopedExtraAsync(", StringComparison.Ordinal);
        var submit = move.IndexOf("await SubmitScopedExtraAsync(SqlActExtraCommand.Move", StringComparison.Ordinal);
        Assert.True(accepted >= 0 && preview > accepted && read > preview && submit > read,
            "The move should paint the accepted position before the protected SQL read.");
        Assert.Contains("if (!CurrentMove())", move[read..submit]);
        Assert.Contains("if (!CurrentMove())", move[preview..read]);
        Assert.Contains("ReferenceEquals(owner, Window.GetWindow(this))", move);
        Assert.Contains("ReferenceEquals(ActGrid.ItemsSource, rows)", move);
        Assert.Contains("ReferenceEquals(_sheet, displayed)", move);
        Assert.Contains("KsExtraOrdering.Plan(", code);
        Assert.Contains("rows.Move(from, to)", code);
    }

    [Fact]
    public void Extra_move_preview_restoration_never_mutates_new_readback_or_a_different_act()
    {
        var code = Read("GmcSmeta.App/ActsEditorView.ExtraMenu.cs");
        var apply = code.IndexOf("private Action? ShowScopedExtraMovePreview", StringComparison.Ordinal);
        Assert.True(apply >= 0, "A temporary move must have an exact owner and reversible display.");
        var preview = code[apply..];
        Assert.Contains("ActGrid.Items.SortDescriptions.Count != 0", preview);
        Assert.Contains("!GridSelectionScope.MatchesRows(ActGrid, new[] { row })", preview);
        Assert.Contains("if (displayCurrent()", preview);
        Assert.Contains("rows.Move(to, from)", preview);
        Assert.Contains("ReferenceEquals(rows[to], row)", preview);
        Assert.DoesNotContain("_sheet =", preview);
        Assert.DoesNotContain(".Num =", preview);
    }

    [Fact]
    public void PrivateExtraQuantityAndFormulaRouteKeepsDisplayedOriginalPeerAndOwnInverse()
    {
        var scoped = Read("GmcSmeta.App/ActsEditorView.ScopedWrites.cs");
        var start = scoped.IndexOf("private async Task CommitScopedExtraQuantityAsync(", StringComparison.Ordinal);
        var end = scoped.IndexOf("private bool NeedsScopedQuantityGraph(", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var method = scoped[start..end];
        Assert.Contains("ActQuantityInput.Parse(input,RefNumbers())", method);
        Assert.Contains("sheet.Positions.Any(p=>p.LineFormula?.Contains('@')==true)", method);
        Assert.Contains("SqlActQuantityCommand.CaptureForExtraSheetAsync", method);
        Assert.Contains("[row.PositionId]", method);
        Assert.Contains("SqlActQuantityCommand.CreateFormulaOwnedSchema32", method);
        Assert.Contains("parsed.Quantity<=0.000001m ? row.PositionId : null", method);
        Assert.Contains("captureFormulaEffects:parsed.Quantity<=0.000001m", method);
        Assert.Contains("deletionInputFormula:parsed.Formula.Contains('@')?parsed.Formula:\"\"", method);
        Assert.Contains("SqlActExtraCommand.SetQuantity(target.ScopedNonce!,basis,row.PositionId", method);
        Assert.Contains("await SubmitScopedExtraQuantityInput(row,sheet,SqlWriteExecutor.Prepare(command.Intent,command),input)",method);
        Assert.Contains("BeginScopedActWrite(prepared,row.Name+\": \"+input,previewQuantities:true)",scoped);
        var extra = Read("GmcSmeta.Core/Db/SqlActExtraCommand.cs");
        Assert.Contains("if(formula.Contains('@'))", extra);
        Assert.Contains("original.LinkedDeletionTarget!=positionId || original.DeletionInputFormula!=formula", extra);
        Assert.Contains("ActQuantityInput.MatchesIndependentFormula(formula,(double)qty)", extra);
        Assert.Contains("ActQuantityInput.MatchesIndependentFormula(line.Formula,line.Qty)", extra);
        Assert.Contains("RequireExactDeletionQuantity(p,line,peers,linkedReferencesVerified:true,", extra);
        Assert.Contains("expectedPositionQty=(double)newTotal", extra);
        Assert.Contains("nativeInverseAggregate is double native && native!=expectedPositionQty", extra);
        Assert.Contains("SqlServerActs.SetExtraQuantityCore(conn,tx,h.ActId,id,h.Identity.ContractId,requestedQty,quantityFormula,", extra);
        Assert.Contains("oldLine with {Qty=qty,Formula=quantityFormula}", extra);
        Assert.Contains("nativeInverseAggregate:original.Positions.Single(p=>p.Id==positionId).Qty", extra);
        var quantity = Read("GmcSmeta.Core/Db/SqlActQuantityCommand.cs");
        Assert.Contains("SqlActExtraCommand.BuildFormulaPlan(original.EvidenceExtras.Select(l=>l.NativeLine).ToArray()", quantity);
        Assert.Contains("changes.AddRange(plannedExtras.Changes());", quantity);
        Assert.Contains("ExpectedExtras(original,plannedExtras)", quantity);
        Assert.Contains("edit.RestoredPrivateAggregate", quantity);
    }

    [Fact]
    public void SharedExtraQuantityAndFormulaRoutePreservesOtherActsAndUsesOwnInverse()
    {
        var scoped = Read("GmcSmeta.App/ActsEditorView.ScopedWrites.cs").Replace("\r\n", "\n");
        var start = scoped.IndexOf("private async Task CommitScopedExtraQuantityAsync(", StringComparison.Ordinal);
        var end = scoped.IndexOf("private bool NeedsScopedQuantityGraph(", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var method = scoped[start..end];
        Assert.Contains("var linked=parsed.Formula.Contains('@') ||", method);
        Assert.Contains("var graphOnly=!ScopedExtraRowAvailable(row) || sheet.Form.Length!=0 ||",method);
        Assert.Contains("if(graphOnly && formulaCommand.IsStructural && !ScopedExtraRowAvailable(row))",method);
        Assert.True(method.IndexOf("if(graphOnly && formulaCommand.IsStructural && !ScopedExtraRowAvailable(row))",StringComparison.Ordinal) <
            method.IndexOf("await SubmitScopedExtraQuantityInput(row,sheet,SqlWriteExecutor.Prepare(formulaCommand.Intent,formulaCommand),input)",StringComparison.Ordinal));
        Assert.Contains("if(graphOnly)\n                throw",method);
        Assert.Contains("if(!ScopedExtraQuantityRowAvailable(row) || !IsCurrentReadCommand(target)",method);
        Assert.Contains("CanOpenScopedQuantity(scopedRow)",Read("GmcSmeta.App/ActsEditorView.xaml.cs"));
        Assert.Contains("ScopedExtraQuantityRowAvailable(row)",Read("GmcSmeta.App/ActsEditorView.ScopedCells.cs"));
        Assert.Contains("!ScopedExtraQuantityRowAvailable(row) || !SameView() || CaptureScopedReadTarget()",method);
        Assert.Contains("(_scopedInputs?.ExtraDeleteOnlyGraph is null && ScopedExtraRowAvailable(row)) ||",scoped);
        Assert.Contains("FormulaGraph is {FullFormulaScope:true} graph",scoped);
        Assert.Contains("graph.Header.Identity.SpecialForm is not null ? graph.SpecialWork is not null :",scoped);
        Assert.Contains("graph.HasManualFinancialSettings || graph.AllowExtraFinancialMetadata",scoped);
        var quantityGate=scoped[scoped.IndexOf("private bool ScopedExtraQuantityRowAvailable",StringComparison.Ordinal)..
            scoped.IndexOf("private bool ScopedExtraEditRowAvailable",StringComparison.Ordinal)];
        Assert.DoesNotContain("SmrMode==\"pos\"",quantityGate);
        Assert.DoesNotContain("graph.Header.Identity.SectionJson.Length==0",quantityGate);
        Assert.DoesNotContain("graph.Header.Identity.ManualTotalCents==-1",quantityGate);
        Assert.Contains("graph.FixedExtras.Any(line=>line.PositionId==row.PositionId)",scoped);
        Assert.Contains("ScopedExtraRowAvailable(KsRowVm row) => ScopedExtraDeleteCanSubmit &&",scoped);
        Assert.Contains("sheet.Positions.Any(p=>p.LineFormula?.Contains('@')==true);", method);
        Assert.Contains("if((linked || graphOnly) && displayedGraph is not null)", method);
        Assert.Contains("target.ActId,sheet,displayedGraph,target.ScopedCursor!.ProtocolEpoch,[row.PositionId]);", method);
        Assert.Contains("SqlActQuantityCommand.CreateFormulaOwnedSchema32(target.ScopedNonce!,graph,", method);
        Assert.Contains("var basis=await ReadScopedExtraAsync(target,sheet,row.SystemId,", method);
        Assert.Contains("var command=SqlActExtraCommand.SetQuantity(target.ScopedNonce!,basis,row.PositionId,", method);
        var extra = Read("GmcSmeta.Core/Db/SqlActExtraCommand.cs");
        Assert.Contains("var peers=original.PeerLines.Where(peer=>peer.Line.PositionId==positionId).ToArray();", extra);
        Assert.Contains("RequireExactDeletionQuantity(p,line,peers,linkedReferencesVerified:true,", extra);
        Assert.Contains("retainProtectedReferences:p.RetainOnDelete",extra);
        Assert.Contains("var newTotal=RoundNativeTotal(peers.Select(peer=>peer.Line.Qty).Append(this.qty));", extra);
        Assert.Contains("if(shared || peers.Length!=0 || native!=this.qty)", extra);
        Assert.Contains("!SameNativeSequence(current.PeerLines,original.PeerLines,SameNative) ||", extra);
        Assert.Contains("!SameNativeSequence(after.PeerLines,current.PeerLines,SameNative) ||", extra);
        Assert.Contains("if(!SameNative(saved,old with {Qty=expectedPositionQty}) || !SameNative(line,oldLine with {Qty=qty,Formula=quantityFormula}))", extra);
        Assert.Contains("nativeInverseAggregate:original.Positions.Single(p=>p.Id==positionId).Qty", extra);
        var graph = Read("GmcSmeta.Core/Db/SqlActExtraCommand.FormulaDeletion.cs");
        Assert.Contains("RequireExactDeletionQuantity(position,own,others,linkedReferencesVerified:true,", graph);
        Assert.Contains("RoundNativeTotal(others.Select(p=>p.Line.Qty).Append((double)update.Qty))", graph);
        Assert.Contains("if(position.Shared || others.Length!=0 || update.Qty<=0.000001m ||", graph);
        Assert.Contains("!SameNativeSequence(after.Peers,Evidence.Peers,SameNative) ||", graph);
        var quantity = Read("GmcSmeta.Core/Db/SqlActQuantityCommand.cs");
        Assert.Contains("SqlActExtraCommand.ReadFormulaEvidence(conn,tx,header,linked,", quantity);
        Assert.Contains("SqlActExtraCommand.BuildFormulaPlan(original.EvidenceExtras.Select(l=>l.NativeLine).ToArray(),", quantity);
        Assert.Contains("SqlServerActs.ApplyExistingFormulaLineCore(conn,tx,header.ActId,edit.Before.Id,", quantity);
        Assert.Contains("extraPlan.RequireAfter(after.LinkedExtraEvidence??throw new InvalidDataException(\"Missing dependent extra readback.\"));", quantity);
        Assert.Contains("edit.RestoredPrivateAggregate);", quantity);
        var serverActs = Read("GmcSmeta.Core/Db/SqlServerActs.cs");
        Assert.Contains("restoredPrivateAggregate??(double)TotalLinesFor(conn,tx,positionId)", serverActs);
        Assert.Contains("AND (SELECT COUNT_BIG(*) FROM dbo.act_lines WHERE position_id=@id)=1", serverActs);
        Assert.Contains("AND EXISTS(SELECT 1 FROM dbo.act_lines WHERE position_id=@id AND qty=@q)", serverActs);
    }

    [Fact]
    public void ScopedExtraOriginalReadsUseOneOverflowRowAndRejectIncompleteEvidence()
    {
        var code = Read("GmcSmeta.Core/Db/SqlActExtraCommand.cs");
        Assert.Contains("internal const int MaxOriginalRows=10000;", code);
        Assert.Equal(8, code.Split("TOP(@maxOriginalRowsPlusOne)").Length - 1);
        Assert.Equal(2, code.Split("Value=MaxOriginalRows+1;").Length - 1);
        Assert.Contains("positions.Count>=MaxOriginalRows", code);
        Assert.Contains("peerLines.Count>=MaxOriginalRows", code);
        Assert.Contains("lines.Count>=MaxOriginalRows", code);
        Assert.Contains("sources.Count==MaxOriginalRows", code);
        Assert.Contains("var inSystems=positionSystems is not {Count:>1} ? \"=@system\" : \"IN(SELECT id FROM @payableSystems)\";", code);
        Assert.Contains("WHERE p.system_id {{inSystems}} ORDER BY p.id", code);
        Assert.Contains("WHERE al.act_id=@act ORDER BY al.position_id,al.id", code);
        Assert.Contains("AND l.act_id<>@act ORDER BY l.id", code);
        var graph=Read("GmcSmeta.Core/Db/SqlActExtraCommand.FormulaDeletion.cs");
        Assert.Contains("InlineFormulaEvidenceRows=128",graph);
        Assert.Contains("MaxFormulaDeletionRows=EstimateDragPlan.MaxPositions",graph);
        Assert.Contains("DECLARE @formulaIds TABLE",graph);
        Assert.Contains("SqlDbType.Xml",graph);
        Assert.Contains("IF @@ROWCOUNT<>@formulaCount",graph);
        Assert.Contains("SELECT pos FROM @formulaIds WHERE extra=1",graph);
        var quantity=Read("GmcSmeta.Core/Db/SqlActQuantityCommand.cs");
        Assert.Contains("MaxFormulaRows = EstimateDragPlan.MaxPositions",quantity);
        Assert.Contains("fullFormulaScope ? Array.Empty<string>()",quantity);
        Assert.Contains("wholeContractScope=original.FullFormulaScope",quantity);
        Assert.Equal(7,graph.Split("TOP(@maxOriginalRowsPlusOne)").Length-1);
        Assert.Contains("lines.Count is <1 or >MaxFormulaDeletionRows",graph);
        Assert.Contains("after.ExistingLineIds.SequenceEqual",graph);
        Assert.Contains("after.ProtectedLinks!=Evidence.ProtectedLinks",graph);
        Assert.Contains("if(++count>MaxOriginalRows",code);
        Assert.Contains("dependentUpdates is {Count:>0}",code);
    }

    [Fact]
    public void StageReceiptReadbackRetainsOriginalOwnerWithoutComparingUnrelatedValues()
    {
        var rename = Read("GmcSmeta.Core/Db/SqlStageRenameCommand.cs");
        Assert.Contains("if (!original.OwnsDocument(documentId))", rename);
        Assert.Contains("Read(conn,tx,original.FullId,original.StageId,token)", rename);
        Assert.Contains("current.Epoch!=original.Epoch || current.ObjectId!=original.ObjectId", rename);
        Assert.Contains("current.AgreementId!=original.AgreementId || current.CompanyId!=original.CompanyId", rename);
        var target = Read("GmcSmeta.Core/Db/SqlStageTargetCommand.cs");
        Assert.Contains("ReadNative(conn, tx, h.FullId, h.StageId, token, expectStage, h)", target);
        Assert.Contains("NullableId(6) != owner.ObjectId", target);
        Assert.Contains("NullableId(7) != owner.AgreementId || NullableId(8) != owner.CompanyId", target);
        var ui = Read("GmcSmeta.App/EstimateView.ScopedStages.cs");
        Assert.Contains("rename.ReadReceiptName(conn, tx, fullId, token)", ui);
        Assert.Contains("money.ReadReceiptValues(conn, tx, token)", ui);
    }

    [Fact]
    public void FullStagePermissionUsesSamePolicyForReadsAndTransactionalWrites()
    {
        var sql = Read("GmcSmeta.Core/Db/SqlServerStages.Safety.cs");
        Assert.Contains("FullMutationProblem(conn, null, fullId, token)", sql);
        Assert.Contains("FullMutationProblem(conn, tx, fullId, CancellationToken.None)", sql);
        Assert.Contains("WITH (UPDLOCK,HOLDLOCK)", sql);
        var code = Read("GmcSmeta.App/EstimateView.InlineStages.cs");
        Assert.Contains("ReadFullStageMutationProblem(conn, full, token)", code);
        var batch = Read("GmcSmeta.App/EstimateView.InlineStages.Batch.cs");
        Assert.Contains("snapshot.FullMutationProblem is null && _estimate is { Locked: false } && !_doc.StageRest", batch);
        Assert.Contains("InlineStageParentEditable(snapshot)", batch);
        Assert.Contains("!InlineStageParentEditable(data) || s.Rest || s.Locked || s.StageSum is not null", code);
        Assert.Contains("BulkStageAllowed && ReferenceEquals(snapshot, _inlineStagesData)", Read("GmcSmeta.App/EstimateView.InlineStages.Commands.cs"));
    }

    [Fact]
    public void ComputedRestIsNeverEditableEvenIfLegacyLockIsMissing()
    {
        var menu = Read("GmcSmeta.App/EstimateView.InlineStages.cs");
        Assert.Contains("!stage.Rest && !stage.Locked && stage.StageSum is null", menu);
        var commands = Read("GmcSmeta.App/EstimateView.InlineStages.Commands.cs");
        Assert.Contains("stage is null || stage.Rest || stage.Locked", commands);
        var policy = Read("GmcSmeta.Core/Domain/StageMutationPolicy.cs");
        Assert.Contains("if (stage.IsRest)", policy);
        Assert.Contains("ReadFullStageMutationProblem(conn, full, token)", menu);
        Assert.Contains("data.Stages[stageIndex].StageSum is null", menu);
        Assert.Contains("var stage = index == data.Stages.Count ? data.Rest", menu);
        var batch = Read("GmcSmeta.App/EstimateView.InlineStages.Batch.cs");
        Assert.Contains("snapshot.FullMutationProblem is null", batch);
        Assert.Contains("stage.Locked || stage.Rest || stage.StageSum is not null", batch);
        Assert.Contains("stage.Rest ? ReferenceEquals(snapshot.Rest, stage)", menu);
        Assert.Contains("snapshot.Stages.Any(item => ReferenceEquals(item, stage))", menu);
        Assert.Contains("main.NavigateToStageEstimate(this, checked((int)stage.Id)", menu);
    }

    [Fact]
    public void ExtraWritesRejectArchivedObjectsAndComputedRestInsideTransaction()
    {
        var extra = Read("GmcSmeta.Core/Db/SqlServerActs.Extras.cs");
        Assert.Contains("JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id", extra);
        Assert.Contains("AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0", extra);
        Assert.Equal(4, extra.Split("var row=LoadExtra(conn,tx,actId,positionId)").Length - 1);
        Assert.Contains("UpdateExtraLineCore(conn,tx", extra);
        Assert.Contains("cloneOperation.HasValue?row.NativeQuantity:(double)row.Quantity", extra);
        Assert.Contains("cloneOperation.HasValue?\" AND parent_id IS NULL\":\"\"", extra);
        var scopedExtra = Read("GmcSmeta.Core/Db/SqlActExtraCommand.cs");
        Assert.Contains("RequireExactDeletionQuantity(p,line,original.PeerLines,linkedReferencesVerified:true,", scopedExtra);
        Assert.Contains("retainProtectedReferences:p.RetainOnDelete", scopedExtra);
        Assert.Contains("q=>q.Root && q.Order>p.Order", scopedExtra);
        Assert.DoesNotContain("(double)Money.FromDouble(line.Qty)!=line.Qty", scopedExtra);
        Assert.Contains("DeleteExtraLineCore(conn,tx", extra);
        Assert.Contains("AddExtraLineCore(conn, tx", Read("GmcSmeta.Core/Db/SqlServerActs.cs"));
        var acts = Read("GmcSmeta.Core/Db/SqlServerActs.cs");
        var start = acts.IndexOf("public static long AddExtraLine(", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = acts.IndexOf("// ---------------------------------------------------------------- внутреннее", start, StringComparison.Ordinal);
        Assert.True(end > start);
        var add = acts[start..end];
        Assert.Contains("BeginTransaction(IsolationLevel.Serializable)", add);
        Assert.Contains("WHERE a.id=@id AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0", add);
        Assert.Contains("JOIN dbo.objects o WITH (HOLDLOCK)", add);
    }
    [Fact]
    public void ManualPayableDeletionUsesExactNativeGraphAndWholeActProof()
    {
        var scoped=AppResourceSource.ReadSource("ActsEditorView.ScopedWrites.cs");
        Assert.Contains("details.ManualTotalCents>=0 || details.SmrBySystem || !string.IsNullOrEmpty(details.SectionAmountsJson)",scoped);
        Assert.Contains("var payable=!legacyEmptyOnly",scoped);
        Assert.Contains("native.PayableLegal?.MatchesBasis(act)!=true",scoped);
        Assert.Contains("capturePayableTag:payable",scoped);
        Assert.Contains("RequireDisplayedExtraLines(null,sheet,native)",scoped);
        var core=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlActExtraCommand.cs");
        Assert.Contains("ActQuantityInput.MatchesIndependentFormula(formula,quantity)",core);
        Assert.Contains("if(capturePayableTag) payableFormulas=PayableFormulaProof.FromCalculated(nativeLines,calculated)",core);
        Assert.Contains("HasUnprovedPayableFormula(current)",core);
        Assert.Contains("HasUnprovedPayableFormula(after)",core);
        Assert.Contains("own.Id<=0 || own.Formula.Length!=0",core);
        Assert.Contains("extras.Any(row=>!IsManualPayableCandidate(row))",scoped);
        Assert.Contains("bits.Qty==0L || BitConverter.Int64BitsToDouble(bits.Qty)>0.000001d",scoped);
        Assert.Contains("!original.RemainingFormulaValuesExact || original.FormulaDeletion is not null",core);
        Assert.Contains("ExactPayableTarget(o,p,l,Peers[id].ToArray())",core);
        Assert.Contains("ProtectedDeletionQueries(\"SELECT id FROM @payableTargets\"",core);
        Assert.Contains("retained && original.PayableLegal is null",core);
        Assert.Contains("after.ProtectedDeletion!=current.ProtectedDeletion",core);
        Assert.Contains("special is null ? !RequiresPayableDeletion && ScopedExtraRowAvailable(row)",scoped);
        Assert.Contains("sheet.Positions.SingleOrDefault(p=>p.PositionId==Removed)==RetainedRow",scoped);
        Assert.Contains("SameNativeSequence(after.Lines.Where(l=>l.PositionId!=id)",core);
        Assert.Contains("original.PayableLegal is { } legal && !legal.Matches(current.PayableLegal)",core);
        Assert.Contains("priorLegal.MatchesAfter(after.PayableLegal,original.PayableAct,PayableAfter!)",core);
        var legal=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlActExtraCommand.PayableLegal.cs");
        Assert.Contains("requireOverview:true,readModel:readModel",legal);
        Assert.Contains("ReadLegalNativeGraph(conn,tx,legal,header.ActId,token)",legal);
        Assert.Contains("KsExplicitGroups.RequireSignedHistoryUnchanged(scope,Project(projected))",legal);
        Assert.Contains("foreach(var (row,_) in previous) row.Amount=next[row.SystemId]",scoped);
        var quantity=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlActQuantityCommand.cs");
        var financial=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlActQuantityCommand.FinancialDeletion.cs");
        Assert.Contains("CaptureStructuralLegal(conn,tx,selected,ct)",quantity);
        Assert.Contains("financialDeletion?.RequireBefore(current,original)",quantity);
        Assert.True(quantity.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent",StringComparison.Ordinal) <
            quantity.IndexOf("financialDeletion.RequireAfter(after",StringComparison.Ordinal));
        Assert.Contains("KsQuantityPreview.ReplaceMaterials(act,before.Materials,after.Materials,true)",financial);
        Assert.Contains("SqlActExtraCommand.ResolvePayableShares",financial);
        Assert.Contains("quantity.MatchesFinancialDeletionAfter(Current,_sheet)",scoped);
    }
}
