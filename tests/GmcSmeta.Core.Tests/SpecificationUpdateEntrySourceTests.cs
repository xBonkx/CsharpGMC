namespace GmcSmeta.Core.Tests;

public sealed class SpecificationUpdateEntrySourceTests
{
    private static string Source(string project, string path)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.xaml.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", project, path));
    }

    [Fact]
    public void ExistingAreaAdditionsProveStagedOriginAndMovedRowsAfterTheFinalAudit()
    {
        var apply = Source("GmcSmeta.Core", Path.Combine("Db", "SqlServerExcelExistingUpdate.cs"));
        var area = Source("GmcSmeta.Core", Path.Combine("Db", "SqlServerExcelExistingUpdate.AreaAdditions.cs"));
        Assert.Contains("OUTPUT source.idx,INSERTED.id,INSERTED.[order],source.catalog_id", apply);
        Assert.Contains("SELECT n.idx,n.id,s.sy,n.source_order,s.extra_json", area);
        Assert.Contains("p.system_id=s.sy AND p.[order]=n.source_order", area);
        Assert.Contains("DATALENGTH(p.extra_json)=DATALENGTH(s.extra_json)", area);
        Assert.Contains("OUTPUT INSERTED.id,INSERTED.[order] INTO #excel_area_move_orders", area);
        Assert.Contains("OUTPUT INSERTED.id,@system,@qty INTO #excel_area_summary_after", area);

        AssertTerminalProofBeforeCommit(apply);
        var verify = area[area.IndexOf("private const string VerifyAreaAdditionsSql", StringComparison.Ordinal)..];
        Assert.Contains("p.system_id,p.parent_id,p.[order],p.catalog_item_id,p.source_row", verify);
        Assert.Contains("m.destination,m.parent,o.row_order,n.catalog_id,s.source_row", verify);
        Assert.Contains("CONVERT(binary(8),p.purchase_price)", verify);
        Assert.Contains("DATALENGTH(p.extra_json)", verify);
        Assert.Contains("p.parent_id IS NOT NULL", verify);
        Assert.Contains("CONVERT(binary(8),a.qty)", verify);
        Assert.Contains("THROW 51007", verify);
    }

    private static (int Terminal, int Commit) AssertTerminalProofBeforeCommit(string sql)
    {
        var finalAudit = sql.IndexOf("N'excel_snapshot_v1',@details", StringComparison.Ordinal);
        var choose = sql.IndexOf("var terminalProof = hasAreaMoves ? VerifyAreaAdditionsSql", StringComparison.Ordinal);
        var terminal = sql.IndexOf("SqlDmlCount.Execute(evidence, terminalProof + ExcelAuditProofSql(undo: false)) != 1", StringComparison.Ordinal);
        var commit = sql.IndexOf("try { tx.Commit(); }", StringComparison.Ordinal);
        Assert.True(finalAudit >= 0 && choose > finalAudit && terminal > choose && commit > terminal);
        Assert.Contains("areaMode.Length == 0 && adds.Length > 0 ? VerifyOrdinaryAdditionsSql : \"\"", sql[choose..terminal]);
        return (terminal, commit);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(51L)]
    public void ReadOnlyScopeAdmitsOnlyOrdinaryKpAndKeepsCompanyIdentity(long? company)
    {
        var owner = new GmcSmeta.Core.Db.SqlSectionIdentity(42, 8, Guid.NewGuid(), "", "kp", company,
            null, null, "", null, "", null, false, true);
        Assert.True(GmcSmeta.Core.Db.SqlServerExcelExistingUpdate.SupportsScopedSpecificationPreview(owner));
        Assert.False(GmcSmeta.Core.Db.SqlServerExcelExistingUpdate.SupportsScopedSpecificationPreview(owner with { StageOf = 44 }));
        Assert.False(GmcSmeta.Core.Db.SqlServerExcelExistingUpdate.SupportsScopedSpecificationPreview(owner with { Locked = true }));
        Assert.False(GmcSmeta.Core.Db.SqlServerExcelExistingUpdate.SupportsScopedSpecificationPreview(owner with { AgreementId = 4 }));
        Assert.False(GmcSmeta.Core.Db.SqlServerExcelExistingUpdate.SupportsScopedSpecificationPreview(owner with { BaseContractId = 7 }));
    }

    [Fact]
    public void ScopedSpecificationApprovalRechecksPinnedInputAndNeverReturnsALegacyWritePlan()
    {
        var entry = Source("GmcSmeta.App", "EstimateView.SpecificationUpdate.cs");
        Assert.Contains("await OpenScopedSpecificationPreviewAsync(snapshot, owner, scopedNonce);\n            return;", entry.ReplaceLineEndings("\n"));
        Assert.Contains("identity.CompanyId == _doc.CompanyId", entry);
        Assert.Contains("visit == _scopedEstimateVisit && session == _scopedSession", entry);
        Assert.Contains("result.IsCompletedContinuationOf(displayed)", entry);

        var window = Source("GmcSmeta.App", "ExcelExistingUpdatePreviewWindow.cs");
        var scoped = window.IndexOf("if (scopedComparison is { } preview)", StringComparison.Ordinal);
        var legacy = window.IndexOf("var result = await Task.Run", scoped, StringComparison.Ordinal);
        var readOnly = window[scoped..legacy];
        Assert.Contains("preview.Current(comparison.Cursor)", readOnly);
        Assert.Contains("token.IsCancellationRequested", readOnly);
        Assert.Contains("_grid.ItemsSource = comparison.Differences", readOnly);
        Assert.DoesNotContain("PublishPlan(", readOnly);
        Assert.DoesNotContain("DialogResult = true", readOnly);
        Assert.Contains("safe.Visibility = clear.Visibility = _resolve.Visibility = Visibility.Collapsed", window);
        Assert.Contains("nameof(ExcelExistingDifference.ScopedApplyAllowed)", window);
        var scopedConfirm = window[window.IndexOf("private void ConfirmScopedRows", StringComparison.Ordinal)..
            window.IndexOf("protected override void OnClosed", StringComparison.Ordinal)];
        Assert.Contains("MessageBoxResult.No", scopedConfirm);
        Assert.Contains("!ordinals.SequenceEqual(SelectedScopedOrdinals(result))", scopedConfirm);
        Assert.Contains("ApprovedScopedRows = new(result, Array.AsReadOnly(ordinals))", scopedConfirm);
        Assert.DoesNotContain("Plan =", scopedConfirm);

        var modal = entry.IndexOf("preview.ApprovedScopedRows is not", StringComparison.Ordinal);
        var lease = entry.IndexOf("using var input = await Task.Run", modal, StringComparison.Ordinal);
        var prepare = entry.IndexOf("PrepareScopedSpecificationWriteAsync(", lease, StringComparison.Ordinal);
        var wait = entry.IndexOf("await SubmitScopedEstimateAsync(input.Command", prepare, StringComparison.Ordinal);
        var handoff = entry.IndexOf("ownerBeforeAdmission: HandoffCurrent", wait, StringComparison.Ordinal);
        Assert.True(modal >= 0 && lease > modal && prepare > lease && wait > prepare && handoff > wait);
        Assert.Contains("OwnerCurrent() && ScopedIdentityHandoffReady()", entry[prepare..handoff]);
        Assert.Contains("if (handedToWriter)", entry[handoff..]);
        Assert.Contains("Результат записи Excel не подтверждён", entry[handoff..]);

        var sql = Source("GmcSmeta.Core", Path.Combine("Db", "SqlServerExcelExistingUpdate.ScopedPreview.cs"));
        Assert.Contains("SqlFeedSnapshot.RunOwnedSchema32Async", sql);
        Assert.Contains("FileFingerprint(workbook, ct), fingerprint", sql);
        Assert.Contains("if (actual != expected)", sql);
        Assert.Contains("parent_system.contract_id<>@id", sql);
        Assert.Contains("captureBaseline: false", sql);
        Assert.DoesNotContain("LockRevision", sql);
        Assert.DoesNotContain("BumpRevision", sql);
        var writer = sql.IndexOf("internal static async Task<ScopedSpecificationWriteInput> PrepareScopedSpecificationWriteAsync", StringComparison.Ordinal);
        Assert.DoesNotContain("SqlWriteExecutor", sql[..writer]);
        var file = sql.IndexOf("FileFingerprint(workbook, token), evidence.FileFingerprint", writer, StringComparison.Ordinal);
        var journal = sql.IndexOf("current.Version != evidence.Cursor.Version", file, StringComparison.Ordinal);
        var prepareCommand = sql.IndexOf("SqlWriteExecutor.Prepare(command.Intent, command)", journal, StringComparison.Ordinal);
        Assert.True(file >= 0 && journal > file && prepareCommand > journal);
        Assert.Contains("command.RequireExcelQuantitySnapshot(conn, tx, ct)", sql[journal..prepareCommand]);
        Assert.DoesNotContain("ExecutePrepared", sql);
    }

    [Fact]
    public void ExplicitTwinUsesTheDisplayedSqlIdWithNoAutoSelectionOrLegacyWritePlan()
    {
        var ui=Source("GmcSmeta.App","ExcelExistingUpdatePreviewWindow.cs");
        Assert.Contains("choices.SelectedIndex = -1;",ui);
        Assert.Contains("choices.SelectedItem is not MappingChoice chosen",ui);
        var scoped=ui.Split("if(shown?.Mapping",2)[1].Split("if(plan is null || old is null)return;",2)[0];
        Assert.Contains("int skippedChildren=offered?.CoveredFamily?.Count??0;",ui);
        Assert.Contains("if(shown is not null)options=options.Append(new MappingChoice(null,SkippedChildren:skippedChildren));",ui);
        Assert.Contains("Пропустить всю группу: родителя и {chosen.SkippedChildren} комплектующих?",ui);
        Assert.Contains("Пропустить эту входящую строку?",ui);
        Assert.Contains("ExcelExistingUpdatePlan.RetainsReviewedQuantity(source,row)",ui);
        Assert.Contains("Family:offered?.FamilyFor(row.Id)",ui);
        Assert.Contains("FamilyReview:offered?.FamilyReviewFor(row.Id)",ui);
        Assert.Contains("SelectedIndex=-1,HorizontalAlignment=HorizontalAlignment.Stretch",ui);
        Assert.Contains("pairs.Length==offer.Rows.Count && offer.CanComplete",ui);
        Assert.Contains("chosen=chosen with {Family=reviewed}",ui);
        Assert.Contains("chosen.FamilyText",ui);
        Assert.Contains("Подтвердить все перечисленные пары? Вся семья останется без записи",ui);
        Assert.Contains("выбранной позиции останутся без записи",ui);
        Assert.Contains("offer.Choose(_mappingChoices,source.Ordinal,old?.Id??0,chosen.Family)",scoped);
        var partial=scoped.IndexOf("if(pairs.Length!=offer.Rows.Count)",StringComparison.Ordinal);
        var noWrite=scoped.IndexOf("return;",partial,StringComparison.Ordinal);
        var verify=scoped.IndexOf("scope.Read(block.Block,token,pairs)",StringComparison.Ordinal);
        Assert.True(partial>=0 && noWrite>partial && verify>noWrite);
        Assert.Contains("!ReferenceEquals(_scopedResult,shown)",scoped);
        Assert.Contains("!scope.Current(reviewed.Cursor)",scoped);
        Assert.Contains("reviewed.NewSection is not null",scoped);
        Assert.Contains("Подтвердите пакет целиком",scoped);
        var compare=Source("GmcSmeta.Core", Path.Combine("Db","SqlServerExcelExistingUpdate.ScopedPreview.cs"));
        var resolve=compare.IndexOf("plan=plan.ResolveScopedQuantityMapping(actual,choices,ct,capabilities.CanAppend)",StringComparison.Ordinal);
        var append=compare.IndexOf("SelectNewSections(block,plan,origin.Projection.NativeSections,actual,includeQuantity:true)",StringComparison.Ordinal);
        Assert.True(resolve>=0 && append>resolve);
        Assert.Contains("if(combined && section is null)",compare);
        Assert.Contains("plan.Differences.Select(row => row.ExplicitlySkipped || row.ReviewedRetained ? row",compare);
        var spec=Source("GmcSmeta.Core", Path.Combine("Db","SqlExcelAppendCommand.Specification.cs"));
        Assert.Contains("ReviewProof:selection.ReviewProof",spec);
        Assert.Contains("plan.ScopedQuantityMapping(actual,ct,capabilities.CanAppend)",compare);
        Assert.Contains("ExcelExistingUpdatePlan.MatchesRetainedFamilyMember(member,old,parent,0,allowReviewedRename:true)",spec);
        Assert.Contains("keep.Add(new(member,old,RetainsOrdinaryValues:true))",spec);
        Assert.Contains("repeatedParentLabels.Contains(Normal(p.Name))",spec);
        Assert.Contains("actualChildren.Length!=nativeCount",spec);
        Assert.Contains("ExcelExistingUpdatePlan.IsRetainableFamilyMember(row.Existing!,parent,0)",spec);
        Assert.Contains("row is not {Kind:ExcelExistingChangeKind.DeletedInSource,Source:null,Action:ExcelExistingAction.Skip}",spec);
        Assert.Contains("OriginalWithDigest(conn,tx,owner,protectedGraph,ct)",spec);
        Assert.Contains("ExistingDigest(conn,tx,doc,false,ct,absent ? null",spec);
        Assert.Contains("комплектующих КП отсутствуют в Excel и останутся без изменений",ui);
        Assert.Contains("Добавить новую комплектующую к выбранному родителю (новый SQL ID)",ui);
        Assert.Contains("offer.CanCompleteFamily(pairs.Select",ui);
        Assert.Contains("new ExcelExistingUpdatePlan.ScopedFamilyChoice(pair.Source.Ordinal,pair.Existing?.Id)",ui);
        Assert.Contains("reviewedChildAppend?.Invoke(childDiff)!=true",spec);
        Assert.Contains("members.Count!=nativeCount || newChildren.Count!=p.Children.Count-nativeCount",spec);
        Assert.Contains("childParents.Add(new(parent.Id,parent.Name,nativeCount,Span:new(owner!.Value.Id,newChildren.Count)))",spec);
        Assert.Contains("ReadChildMixedTargets(conn,tx,owner.ContractId,sections,grouped,selection.Added,ct)",spec);


        Assert.Contains("spec.ChildParents,spec.ReviewProof),quantityEvidence)",spec);
        Assert.DoesNotContain("PublishPlan(",scoped);
        Assert.DoesNotContain("ApprovedScopedRows",scoped);
    }

    [Fact]
    public void BrokenFormulaReferenceOrErrorCacheCannotProduceScopedWriteEvidence()
    {
        var reader=Source("GmcSmeta.App","ExcelWorkbookReader.cs");
        Assert.Contains("formula ? cell.CachedValue : cell.Value",reader);
        Assert.Contains("value.IsBlank || value.IsError || cell.NeedsRecalculation",reader);
        Assert.Contains("ExcelLegacyFormulas.Read(stream,ct)",reader);
        Assert.Contains("cell.FormulaA1.Contains(\"#REF!\",StringComparison.OrdinalIgnoreCase)",reader);
        Assert.Contains("rows.Any(row => row >= block.FirstRow && row <= block.LastRow)",reader);
        Assert.Contains("block.HasUnusableFormulaCache=true",reader);
        Assert.Contains("values[c] = reader.GetValue(c);",reader);
        Assert.Contains("values[c] is null && reader.GetCellError(c) is not null",reader);
        Assert.Contains("issues.Record(reader.Name,count)",reader);
        Assert.Equal(2,reader.Split("issues.Annotate(ExcelImportParser.ParseWorkbook(",StringSplitOptions.None).Length-1);
        var compare=Source("GmcSmeta.Core", Path.Combine("Db","SqlServerExcelExistingUpdate.ScopedPreview.cs"));
        int gate=compare.IndexOf("if(block.HasUnusableFormulaCache)",StringComparison.Ordinal);
        int resolve=compare.IndexOf("plan=plan.ResolveScopedQuantityMapping(actual,choices,ct,capabilities.CanAppend)",StringComparison.Ordinal);
        int prepare=compare.IndexOf("PrepareSpecificationPreviewApply(",StringComparison.Ordinal);
        Assert.True(gate>=0 && resolve>gate && prepare>resolve);
        Assert.Contains("return new ScopedSpecificationPreview",compare[gate..resolve]);
        Assert.Contains("cursor,null,",compare[gate..resolve]);
    }

    [Fact]
    public void ScopedExcelHistoryRevalidatesItsExactOwnedStepBeforeFifoAndUsesCanonicalReadback()
    {
        var entry = Source("GmcSmeta.App", "EstimateView.SpecificationUpdate.cs");
        var route = Source("GmcSmeta.App", "EstimateView.ScopedDiscount.cs");
        Assert.Contains("if (await TryRunScopedExcelQuantityHistoryAsync(undo, previous)) return;", route);
        var history = entry[entry.IndexOf("private async Task<bool> TryRunScopedExcelQuantityHistoryAsync", StringComparison.Ordinal)..];
        Assert.Contains("IsExcelQuantityBatch: true", history);
        Assert.Contains("ReferenceEquals(steps[^1].Command, previous.Command)", history);
        Assert.Contains("ReferenceEquals(steps[^1].Result, previous.Result)", history);
        Assert.Contains("ReferenceEquals(cursor, _scopedCursor)", history);
        Assert.Contains("CanCompareScopedSpecification(snapshot)", history);
        Assert.Contains("await Task.Run", history);
        Assert.Contains("ownerBeforeAdmission: HandoffCurrent", history);
        Assert.Contains("await SubmitScopedEstimateAsync(prepared", history);
        var readback = Source("GmcSmeta.Core", Path.Combine("Db", "SqlEstimateIdentityCommand.Sql.cs"));
        var first = readback.IndexOf("internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue>? ReadReceiptValues(", StringComparison.Ordinal);
        var end = readback.IndexOf("internal byte[] EncodeProof(", first, StringComparison.Ordinal);
        Assert.True(first >= 0 && end > first);
        var readReceipt = readback[first..end];
        Assert.Contains("RequireCurrent(conn, tx, after", readReceipt);
        Assert.Contains("RequireExcelQuantityTargets(conn, tx, token)", readReceipt);
        Assert.Contains("VerifyExcelQuantityAudit(conn, tx, token)", readReceipt);
        // Shared readback now treats the same superseded receipt as unavailable
        // for multiple protected write kinds, not only Excel quantity batches.
        Assert.Contains("RequireReviewedExcelFamily(conn,tx,token)", readReceipt);
        Assert.Matches(@"catch \(SqlWriteDependencyException\) when \([^\r\n]*\|\| IsExcelQuantityBatch \|\|[^\r\n]*\)\s*\{[^}]*return null;\s*\}", readReceipt);
        Assert.Matches(@"catch \(SqlException error\) when \(\(\([^\r\n]*\|\| IsExcelQuantityBatch \|\|[^\r\n]*\|\| IsLinkedNewKeyText\) && error.Number is 51007 or 8622\) \|\| IsLinkedNewKeyText && error.Number==51006\)\s*\{[^}]*return null;\s*\}", readReceipt);
    }

    [Fact]
    public void UnsupportedIndexedExecutionPlanRetainsReadOnlyComparison()
    {
        var sql = Source("GmcSmeta.Core", Path.Combine("Db", "SqlServerExcelExistingUpdate.ScopedPreview.cs"));
        var failure = sql.IndexOf("error.Number == 8622", StringComparison.Ordinal);
        Assert.True(failure >= 0);
        Assert.Contains("return (null,", sql[failure..]);
        Assert.Contains("Сравнение доступно.", sql[failure..]);
    }

    [Fact]
    public void ReconciliationIsSeparateAndScopedToTheOpenKp()
    {
        string Read(string name) => Source("GmcSmeta.App", name);
        var entry = Read("EstimateView.SpecificationUpdate.cs");
        Assert.Contains("AddSpecificationUpdateCommand(menu);", Read("EstimateView.xaml.cs"));
        var actions = Read("EstimateView.DocumentActions.cs");
        Assert.Contains("AddEstimateAction(SpecificationUpdateCaption, SpecificationUpdate_Click, \"Upload\"", actions);
        Assert.Contains("nav => CanOpenSpecificationUpdate(nav), SpecificationUpdateUnavailableReason, kp", actions);
        Assert.Contains("legacyReady: () => SameVisit() && CanOpenSpecificationUpdate()", actions);
        Assert.Contains("actionConnection == _sqlConnectionString && ReferenceEquals(actionCursor, _scopedCursor)", actions);
        Assert.Contains("ActionDocumentCurrent() && visit == _scopedEstimateVisit && actionMode == _visibleEstimateMode", actions);
        Assert.Contains("ReferenceEquals(actionPanel, ScopedContractHeaderPanel())", actions);
        var common = actions[actions.IndexOf("void AddEstimateAction(",StringComparison.Ordinal)..
            actions.IndexOf("Group(\"Документ\");",StringComparison.Ordinal)];
        Assert.Contains("ActionOriginCurrent() && scopedReady(actionMode != \"estimate\")", common);
        var sourceReady=common.IndexOf("if (!SourceReady()) return;",StringComparison.Ordinal);
        var navigate=common.IndexOf("EstimateModeTab.IsChecked = true;",StringComparison.Ordinal);
        var ownerRecheck=common.IndexOf("if (!ActionDocumentCurrent() || _visibleEstimateMode != \"estimate\" ||",StringComparison.Ordinal);
        var invoke=common.IndexOf("handler(s, args);",StringComparison.Ordinal);
        Assert.True(sourceReady>=0&&navigate>sourceReady&&ownerRecheck>navigate&&invoke>ownerRecheck);
        Assert.Contains("!EstimateTablePanel.IsVisible || !CanTransferDocument || !scopedReady(false)", common);
        Assert.DoesNotContain(", UpdateSpec_Click,", actions);
        var legacy = Read("EstimateView.SpecUpdate.cs");
        Assert.DoesNotContain("UpdateSpec_Click(", legacy);
        Assert.DoesNotContain("SqlServerSpecUpdate.Apply(", legacy);
        Assert.Contains("SqlServerSpecUpdate.ReadHistory(", legacy);
        Assert.Contains("_isKp && !_doc.IsStage && !_doc.StageRest", entry);
        var captured = entry.IndexOf("var connection = _sqlConnectionString;", StringComparison.Ordinal);
        var pilot = entry.IndexOf("SqlServerWorkspace.RequirePilotDatabase(connection);", StringComparison.Ordinal);
        var openFile = entry.IndexOf("dialog.ShowDialog(owner)", StringComparison.Ordinal);
        var parse = entry.IndexOf("ExcelWorkbookReader.ReadWithFingerprint(path", StringComparison.Ordinal);
        var preview = entry.IndexOf("new ExcelExistingUpdatePreviewWindow(owner, imported, new[] { document },", StringComparison.Ordinal);
        var compare = entry.IndexOf("baseline.MatchesDocument(plan.DocumentBaseline)", StringComparison.Ordinal);
        var recheck = entry.IndexOf("if (!PreviewCurrent() || plan.ContractId != _contractId || !sameDocument)", StringComparison.Ordinal);
        var enqueue = entry.IndexOf("await RunEstimateMutationAsync(", StringComparison.Ordinal);
        Assert.True(captured >= 0 && pilot > captured && openFile > pilot && parse > openFile &&
            preview > parse && compare > preview && recheck > compare && enqueue > recheck);
        Assert.Contains("connection == _sqlConnectionString && contract == _contractId && objectId == _objectId", entry);
        Assert.Contains("ReferenceEquals(document, _doc) && CommandWriteCurrent(snapshot, revision)", entry);
        Assert.Contains("preview.ShowDialog() != true || preview.Plan is not { } plan", entry);
        Assert.Contains("expected => expected == revision", entry[enqueue..]);
        Assert.Contains("SqlServerExcelExistingUpdate.Apply(connection, path, plan,", entry[enqueue..]);
        Assert.Contains("TargetCurrent,", entry[enqueue..]);

        var writer = Read("EstimateView.CommandSelection.cs");
        Assert.Contains("EstimateWriteStateCurrent() && ActiveEstimateDeleteWriter()", writer);
        Assert.Contains("ActiveEstimateDeleteWriter() => _scopedReadNonce is null", writer);
        Assert.Contains("main.IsCurrentEstimatePage(_contractId, _objectId, this)", writer);
        var queue = Read("EstimateView.MutationQueue.cs");
        var wait = queue.IndexOf("await _writeLock.WaitAsync()", StringComparison.Ordinal);
        var owner = queue.IndexOf("if (!CommandWriteCurrent(snapshot, revision) || !targetCurrent())", StringComparison.Ordinal);
        var write = queue.IndexOf("await Task.Run(() => writer(revision))", StringComparison.Ordinal);
        var confirmed = queue.IndexOf("_saveAwaitingReadback = true;", StringComparison.Ordinal);
        var reload = queue.IndexOf("await ReloadDocumentAsync();", StringComparison.Ordinal);
        Assert.True(wait >= 0 && owner > wait && write > owner && confirmed > write && reload > confirmed);
        Assert.Contains("if (!result.Saved)", queue[write..confirmed]);

        var sql = Source("GmcSmeta.Core", Path.Combine("Db", "SqlServerExcelExistingUpdate.cs"));
        Assert.Contains("SqlWriteClientAdmission.ReadLegacyRevision(conn, token, tx)", sql);
        var apply = sql[sql.IndexOf("public static SqlServerDatabase.SaveResult Apply(", StringComparison.Ordinal)..];
        var actualTarget = apply.IndexOf("VerifyConnectedWritableTarget(conn, connectionString);", StringComparison.Ordinal);
        var legacyLock = apply.IndexOf("SqlServerDatabase.LockRevision(conn, tx)", StringComparison.Ordinal);
        var baseline = apply.IndexOf("SqlServerDatabase.RequireDocumentBaseline(conn, tx", StringComparison.Ordinal);
        Assert.True(actualTarget >= 0 && legacyLock > actualTarget && baseline > legacyLock);
        Assert.Contains("SqlServerWorkspace.RequireKpActive(conn, tx, plan.ContractId)", apply);
        Assert.DoesNotContain("SqlServerExcelImport.Import(", entry);
        Assert.DoesNotContain("SqlServerExcelExistingUpdate.Apply(", Read("MainWindow.ExcelImport.cs"));
    }

    [Fact]
    public void OwnedSpecHistoryUsesCurrentOwnerAndOneSnapshotWithoutLegacyFallback()
    {
        var entry = Source("GmcSmeta.App", "EstimateView.SpecUpdate.cs");
        Assert.Contains("ReferenceEquals(document, _doc)", entry);
        Assert.Contains("ReferenceEquals(displayed, _scopedCursor)", entry);
        Assert.Contains("Unloaded += detached;", entry);
        var floor = entry.IndexOf("var floor = SqlFeedSnapshot.RequireRecoveryBasis(displayed, _scopedFeedCursor)", StringComparison.Ordinal);
        var selected = entry.IndexOf("await SqlServerSpecUpdate.ReadOwnedHistoryAsync", StringComparison.Ordinal);
        var owner = entry.IndexOf("if (!Current()) return;", selected, StringComparison.Ordinal);
        var latest = entry.IndexOf("var latest = SqlFeedSnapshot.RequireRecoveryBasis(floor, _scopedFeedCursor)", StringComparison.Ordinal);
        var proof = entry.IndexOf("!result.Cursor.IsCompletedContinuationOf(latest)", StringComparison.Ordinal);
        var rows = entry.IndexOf("revisions = result.Rows;", StringComparison.Ordinal);
        var legacy = entry.IndexOf("await Task.Run(() => SqlServerSpecUpdate.ReadHistory", selected, StringComparison.Ordinal);
        var check = entry.IndexOf("if (!Current()) return;", legacy, StringComparison.Ordinal);
        var show = entry.IndexOf("new SpecUpdateHistoryWindow", check, StringComparison.Ordinal);
        Assert.True(floor >= 0 && selected > floor && owner > selected && latest > owner &&
            proof > latest && rows > proof && legacy > rows && check > legacy && show > check);
        var sql = Source("GmcSmeta.Core", Path.Combine("Db", "SqlServerSpecUpdate.cs"));
        var scoped = sql.IndexOf("internal static Task<(IReadOnlyList<SpecSqlHistory> Rows, SqlWriteFeedCursor Cursor)> ReadOwnedHistoryAsync", StringComparison.Ordinal);
        var core = sql.IndexOf("private static IReadOnlyList<SpecSqlHistory> ReadHistoryInSnapshot", scoped, StringComparison.Ordinal);
        Assert.Contains("RunOwnedSchema32Async", sql[scoped..core]);
        Assert.Contains("CaptureSchema32ReadCursor(conn, tx, ct, displayed)", sql[scoped..core]);
        Assert.Contains("return (ReadHistoryInSnapshot(conn, tx, contractId, ct), cursor);", sql[scoped..core]);
        Assert.DoesNotContain("SqlServerDatabase.Open", sql[scoped..core]);
    }

    [Fact]
    public void ApprovedOrdinaryTargetAllowedWithoutBroadeningSqlPolicy()
    {
        Assert.True(GmcSmeta.Core.Db.SqlSchemaCompatibility.IsWritablePilot(
            GmcSmeta.Core.Db.SqlSchemaCompatibility.ApprovedCutoverDatabase,
            GmcSmeta.Core.Db.SqlSchemaCompatibility.ApprovedCutoverNetworkSource));
        Assert.False(GmcSmeta.Core.Db.SqlSchemaCompatibility.IsWritablePilot(
            GmcSmeta.Core.Db.SqlSchemaCompatibility.ApprovedCutoverDatabase, "other-server"));
        Assert.False(GmcSmeta.Core.Db.SqlSchemaCompatibility.IsWritablePilot("Production", "other-server"));
        var sql = Source("GmcSmeta.Core", Path.Combine("Db", "SqlServerExcelExistingUpdate.cs"));
        Assert.Contains("SqlSchemaCompatibility.IsWritablePilot(actual, builder.DataSource)", sql);
        Assert.Contains("DATABASEPROPERTYEX(DB_NAME(),'Updateability')", sql);
        Assert.Contains("string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase)", sql);
        Assert.DoesNotContain("actual.StartsWith(\"GmcSmetaPilot_\"", sql);
        var copy = Source("GmcSmeta.Core", Path.Combine("Db", "SqlServerWorkspace.cs"));
        Assert.Contains("SqlPositionCopy.CopyContract(conn, tx, sourceId, made", copy);
        Assert.Contains("AreaCollapsePlan.RemapOriginalLocation(extra, made)", copy);
    }

    [Fact]
    public void CollapsedAreaDocumentsMatchOriginalRowsAndKeepSummaryPricing()
    {
        var sql = Source("GmcSmeta.Core", Path.Combine("Db", "SqlServerExcelExistingUpdate.cs"));
        var area = Source("GmcSmeta.Core", Path.Combine("Db", "SqlServerExcelExistingUpdate.Area.cs"));
        var projection = Source("GmcSmeta.Core", Path.Combine("Db", "ExcelExistingAreaProjection.cs"));
        Assert.Contains("areaMode = ReadSpecificationAreaMode(r, 4);", sql);
        Assert.Contains("PrepareAreaEdits(conn, tx", sql);
        Assert.Contains("area_role", sql);
        Assert.Contains("AreaCollapsePlan.OriginalLocation(child.ExtraJson)", projection);
        Assert.Contains("AreaCellPresentation.SummaryQuantity(values)", projection);
        Assert.Contains("deltas.Add(Edit(group.Summary, quantity))", projection);
        Assert.Contains("public IReadOnlyList<string> InsertionSystems { get; }", projection);
        Assert.Contains("InsertionSystems = mode == \"\" ? unique : unique.Where", projection);
        Assert.Contains("ResolveAddition(ExcelExistingSourceRow source)", projection);
        Assert.Contains("groups[0].Protected", projection);
        Assert.Contains("AttachNewAreaRows(conn, tx", sql);
        Assert.Contains("checked(location.Order + 1)", sql);
        Assert.Contains("minOrders.GetValueOrDefault(sy)", sql);
        Assert.Contains("ord.physical_order>n.min_order", sql);
        var adds = Source("GmcSmeta.Core", Path.Combine("Db", "SqlServerExcelExistingUpdate.AreaAdditions.cs"));
        Assert.Contains("JOIN #excel_new_ids n ON n.id=p.id", adds);
        Assert.Contains("AreaCollapsePlan.CollapsedMetadata(row.Extra, row.Home, order)", adds);
        Assert.Contains("UPDATE p SET qty=@qty", adds);
        Assert.DoesNotContain("SET price=", adds);
        Assert.DoesNotContain("UPDATE dbo.procurement", adds);
        Assert.Contains("current != d.Existing", area);
        var undo = Source("GmcSmeta.Core", Path.Combine("Db", "SqlServerExcelExistingUpdate.Undo.cs"));
        Assert.Contains("ValidateAreaUndo(conn, tx", undo);
    }

    [Fact]
    public void ClipboardNameReplacementCannotEraseOriginalSourceIdentity()
    {
        var sql = Source("GmcSmeta.Core", Path.Combine("Db", "SqlServerPaste.cs"));
        Assert.DoesNotContain("Remove(\"src\")", sql);
        Assert.DoesNotContain("extra_json=@extra", sql);
    }

    [Fact]
    public void StandardPreviewReusesTheSameTransactionForNativeCompositionAndBaseline()
    {
        var sql = Source("GmcSmeta.Core", Path.Combine("Db", "SqlServerExcelExistingUpdate.cs"));
        var entry = sql.IndexOf("public static ExcelExistingSnapshot Read(", StringComparison.Ordinal);
        var core = sql.IndexOf("internal static PreviewPayload ReadPreviewInTransaction(", StringComparison.Ordinal);
        var prepare = sql.IndexOf("public static ExcelExistingUpdatePlan Prepare(", StringComparison.Ordinal);
        Assert.True(entry >= 0 && core > entry && prepare > core);

        var wrapper = sql[entry..core];
        int At(string text) => wrapper.IndexOf(text, StringComparison.Ordinal);
        var validate = At("SqlServerWorkspace.RequirePilotDatabase(connectionString)");
        var target = At("VerifyConnectedWritableTarget(conn, connectionString, token)");
        var begin = At("conn.BeginTransaction(IsolationLevel.Serializable)");
        var revision = At("SqlWriteClientAdmission.ReadLegacyRevision(conn, token, tx)");
        var payload = At("ReadPreviewInTransaction(conn, tx, contractId, captureBaseline, token)");
        var commit = At("tx.Commit()");
        Assert.True(validate >= 0 && target > validate && begin > target && revision > begin &&
            payload > revision && commit > payload);
        Assert.Contains("if (string.IsNullOrWhiteSpace(revision))", wrapper[revision..payload]);
        Assert.Contains("DocumentBaseline = baseline", wrapper[commit..]);
        Assert.Contains("areaMode, projection.NativeSections", wrapper[commit..]);

        var shared = sql[core..prepare];
        int Find(string text) => shared.IndexOf(text, StringComparison.Ordinal);
        var active = Find("!ReferenceEquals(tx.Connection, conn)");
        var isolate = Find("var isolation = tx.IsolationLevel;");
        var owner = Find("new SqlCommand(PreviewHeaderSql(isolation), conn, tx)");
        var archived = Find("if (!versionedSnapshot) protection |= SqlServerWorkspace.IsKpArchived(conn, tx, contractId)");
        var rows = Find("ReadSpecificationRows(conn, tx, contractId, areaMode, token)");
        var baseline = Find("SqlServerDatabase.ReadCellWriteBaseline(conn, tx, (int)contractId, token)");
        Assert.True(active >= 0 && isolate > active && owner > isolate && archived > owner &&
            rows > archived && baseline > rows);
        Assert.Contains("versionedSnapshot && SqlFlag.Read(r, 5)", shared[owner..archived]);
        Assert.Contains("var baseline = captureBaseline", shared[rows..baseline]);
        Assert.DoesNotContain("ReadLegacyRevision", shared);
        Assert.DoesNotContain("SqlReadCancellation.Open(", shared);
        Assert.DoesNotContain("BeginTransaction(", shared);
        Assert.DoesNotContain("Commit(", shared);
    }

    [Fact]
    public void VersionedPreviewReadsArchiveMarkerInTheHeaderWithoutLockHints()
    {
        var legacy = GmcSmeta.Core.Db.SqlServerExcelExistingUpdate.PreviewHeaderSql(System.Data.IsolationLevel.Serializable);
        var snapshot = GmcSmeta.Core.Db.SqlServerExcelExistingUpdate.PreviewHeaderSql(System.Data.IsolationLevel.Snapshot);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            GmcSmeta.Core.Db.SqlServerExcelExistingUpdate.PreviewHeaderSql(System.Data.IsolationLevel.ReadCommitted));
        const string archive = ",CASE WHEN EXISTS (SELECT 1 FROM dbo.meta AS km " +
            "WHERE km.[key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),c.id) AND km.[value] IS NOT NULL) THEN 1 ELSE 0 END";
        Assert.Contains("FROM dbo.contracts c WITH (HOLDLOCK)", legacy);
        Assert.DoesNotContain("HOLDLOCK", snapshot);
        Assert.Contains(archive, snapshot);
        Assert.Equal(legacy.Replace(" WITH (HOLDLOCK)", "", StringComparison.Ordinal),
            snapshot.Replace(archive, "", StringComparison.Ordinal));
    }

    [Fact]
    public void ExistingApplyReusesMatchedPositionCoreInItsOriginalTransaction()
    {
        var sql = Source("GmcSmeta.Core", Path.Combine("Db", "SqlServerExcelExistingUpdate.cs"));
        var apply = sql.IndexOf("public static SqlServerDatabase.SaveResult Apply(", StringComparison.Ordinal);
        var core = sql.IndexOf("internal static void ApplyMatchedRowsInTransaction(", StringComparison.Ordinal);
        var insertCore = sql.IndexOf("internal static void InsertAdditionsInTransaction(", StringComparison.Ordinal);
        Assert.True(apply >= 0 && core > apply && insertCore > core);

        var writer = sql[apply..core];
        var stage = writer.IndexOf("MatchedChangesStagingSql + InsertAdditionStagingSql + ExcelAuditStagingSql, conn, tx", StringComparison.Ordinal);
        var composition = writer.IndexOf("plan.MatchesSourceComposition(", StringComparison.Ordinal);
        var matched = writer.IndexOf("ApplyMatchedRowsInTransaction(conn, tx, plan.ContractId, objectId, plan.PlanId,", StringComparison.Ordinal);
        var additions = writer.IndexOf("InsertAdditionsInTransaction(conn, tx", StringComparison.Ordinal);
        var finalAudit = writer.IndexOf("N'excel_snapshot_v1',@details", StringComparison.Ordinal);
        var verify = writer.IndexOf("VerifyExistingPreserved(conn, tx, verifyMatched: true, hasAreaMoves: hasAreaMoves)", StringComparison.Ordinal);
        var commit = writer.IndexOf("try { tx.Commit(); }", StringComparison.Ordinal);
        Assert.True(composition >= 0 && stage > composition && matched > stage && additions > matched &&
            finalAudit > additions && verify > finalAudit && commit > verify);
        Assert.Contains("if (quantitySnapshot.Length == 0 && additionalPreservedIds.Length > 0)", writer[matched..additions]);
        Assert.DoesNotContain("UPDATE p SET qty=e.new_qty", writer);

        var matchedRows = sql[core..insertCore];
        Assert.Contains("if (quantitySnapshot.Length > 0)", matchedRows);
        var bulk = matchedRows.IndexOf("BulkCopy(conn, tx, \"#excel_changes\", table);", StringComparison.Ordinal);
        var cas = matchedRows.IndexOf("SqlInteger.RequireInt64(validate.ExecuteScalar()) != 0", StringComparison.Ordinal);
        var preserve = matchedRows.IndexOf("CaptureExistingPreserved(conn, tx, undo: false", StringComparison.Ordinal);
        var dml = matchedRows.IndexOf("UPDATE p SET qty=e.new_qty,extra_json=e.new_extra", StringComparison.Ordinal);
        var audit = matchedRows.IndexOf("N'excel_qty'", StringComparison.Ordinal);
        Assert.True(bulk >= 0 && cas > bulk && preserve > cas && dml > preserve && audit > dml);
        Assert.Contains("CommonParams(log, contractId, objectId, planId);", matchedRows);
        Assert.Contains("SqlDmlCount.Execute(update) != quantitySnapshot.Length", matchedRows);
        Assert.Contains("SqlDmlCount.Execute(log) != quantitySnapshot.Length", matchedRows);
        Assert.DoesNotContain("BeginTransaction", matchedRows);
        Assert.DoesNotContain("BumpRevision", matchedRows);
        Assert.DoesNotContain("Commit(", matchedRows);
        Assert.DoesNotContain("VerifyExistingPreserved(", matchedRows);
    }

    [Fact]
    public void MatchedExcelUndoReusesStagedInverseWithoutTakingOverProofOrCommit()
    {
        var sql = Source("GmcSmeta.Core", Path.Combine("Db", "SqlServerExcelExistingUpdate.Undo.cs"));
        var entry = sql.IndexOf("public static SqlServerDatabase.SaveResult UndoQuantities(", StringComparison.Ordinal);
        var core = sql.IndexOf("internal static void UndoStagedMatchedRowsInTransaction(", StringComparison.Ordinal);
        var read = sql.IndexOf("private static ExcelExistingUndoSnapshot LoadUndoSnapshot(", StringComparison.Ordinal);
        Assert.True(entry >= 0 && core > entry && read > core);

        var wrapper = sql[entry..core];
        int At(string token) => wrapper.IndexOf(token, StringComparison.Ordinal);
        var lockRevision = At("SqlServerDatabase.LockRevision(conn, tx)");
        var scopeProof = At("now.DocumentFingerprintV1()");
        var stage = At("""BulkCopy(conn, tx, "#excel_undo_qty", table)""");
        var undo = At("UndoStagedMatchedRowsInTransaction(conn, tx, contractId, snapshot.QuantityEdits.Count, cancellationToken)");
        var audit = At("N'excel_undo_v1',@details");
        var revision = At("SqlServerWorkspace.BumpRevision(conn, tx)");
        var afterValues = At("THROW 51007,'Excel Undo values differ after DML',1");
        var preserved = At("VerifyExistingPreserved(conn, tx)");
        var commit = At("try { tx.Commit(); }");
        Assert.True(lockRevision >= 0 && scopeProof > lockRevision && stage > scopeProof && undo > stage &&
            audit > undo && revision > audit && afterValues > revision && preserved > afterValues && commit > preserved);
        Assert.DoesNotContain("UPDATE p SET qty=e.old_qty", wrapper);

        var inverse = sql[core..read];
        var cas = inverse.IndexOf("SqlInteger.RequireInt64(validate.ExecuteScalar()) != 0", StringComparison.Ordinal);
        var capture = inverse.IndexOf("CaptureExistingPreserved(conn, tx, undo: true)", StringComparison.Ordinal);
        var dml = inverse.IndexOf("UPDATE p SET qty=e.old_qty,extra_json=e.old_extra", StringComparison.Ordinal);
        Assert.True(cas >= 0 && capture > cas && dml > capture);
        Assert.Contains("update.ExecuteNonQuery() != expectedRows", inverse);
        Assert.DoesNotContain("BumpRevision(", inverse);
        Assert.DoesNotContain("BeginTransaction(", inverse);
        Assert.DoesNotContain("Commit(", inverse);
        Assert.DoesNotContain("VerifyExistingPreserved(", inverse);
    }

    [Fact]
    public void MatchedExcelTerminalProofChecksNativeSectionOwnerAndHierarchy()
    {
        var sql = Source("GmcSmeta.Core", Path.Combine("Db", "SqlServerExcelExistingUpdate.cs"));
        var projection = sql.IndexOf("private const string ExistingPreservedProjection", StringComparison.Ordinal);
        var joins = sql.IndexOf("private const string ExistingPreservedSectionJoins", StringComparison.Ordinal);
        var capture = sql.IndexOf("private static void CaptureExistingPreserved(", StringComparison.Ordinal);
        var terminal = sql.IndexOf("private static void VerifyExistingPreserved(", StringComparison.Ordinal);
        var end = sql.IndexOf("internal const string ProtectedProcurement", StringComparison.Ordinal);
        Assert.True(projection >= 0 && joins > projection && capture > joins && terminal > capture && end > terminal);
        var values = sql[projection..joins];
        Assert.Contains("sy.id AS physical_system_id,sy.contract_id AS system_contract_id,sy.parent_id AS system_parent_id", values);
        Assert.Contains("ps.id AS physical_parent_system_id,ps.contract_id AS parent_system_contract_id", values);
        Assert.Contains("CONVERT(varbinary(max),sy.name) AS system_name,DATALENGTH(sy.name) AS system_name_len", values);
        Assert.Contains("CONVERT(varbinary(max),ps.name) AS parent_system_name,DATALENGTH(ps.name) AS parent_system_name_len", values);
        Assert.DoesNotContain("ISNULL(sy.", values);
        Assert.DoesNotContain("ISNULL(ps.", values);

        var membership = sql[joins..capture];
        Assert.Contains("LEFT JOIN dbo.systems sy WITH (HOLDLOCK) ON sy.id=p.system_id", membership);
        Assert.Contains("LEFT JOIN dbo.systems ps WITH (HOLDLOCK) ON ps.id=sy.parent_id", membership);
        foreach (var query in new[] { sql[capture..terminal], sql[terminal..end] })
        {
            Assert.Contains("ExistingPreservedProjection", query);
            Assert.Contains("ExistingPreservedSectionJoins", query);
            Assert.Contains("conn, tx)", query);
            Assert.Single(query.Split("new SqlCommand(", StringSplitOptions.None).Skip(1));
        }

        // Area import relocates new details only. Existing summaries keep their
        // physical section; their intended quantity is checked separately.
        var area = Source("GmcSmeta.Core", Path.Combine("Db", "SqlServerExcelExistingUpdate.AreaAdditions.cs"));
        Assert.Contains("JOIN #excel_new_ids n ON n.id=p.id", area);
        Assert.Contains("OUTPUT INSERTED.id,@system,@qty INTO #excel_area_summary_after", area);
        Assert.Contains("a.id=e.id AND e.area_role=2", sql[terminal..end]);
    }

    [Fact]
    public void ExistingPositionsUpdateOnlyQuantityAndProcurementRemainsProtected()
    {
        var sql = Source("GmcSmeta.Core", Path.Combine("Db", "SqlServerExcelExistingUpdate.cs"));
        var writes = System.Text.RegularExpressions.Regex.Matches(sql, @"\bUPDATE\s+\w+\s+SET\s+[^\r\n]+");
        var update = Assert.Single(writes.Cast<System.Text.RegularExpressions.Match>());
        Assert.Equal("UPDATE p SET qty=e.new_qty,extra_json=e.new_extra", update.Value);
        Assert.Contains("OR p.qty<>e.old_qty OR p.price<>e.old_price", sql);
        Assert.Contains("EXCEPT SELECT e.old_purchase_price,e.old_work_price", sql);
        Assert.Contains("WHERE q.position_id=e.id AND ", sql);
        Assert.Contains("WHERE q.position_id=p.id AND ", Source("GmcSmeta.Core", Path.Combine("Db", "SqlServerExcelExistingUpdate.Area.cs")));
        Assert.Contains("q.source=N'buy'", sql);
        Assert.Contains("q.stage IN (N'',N'none',N'plan')", sql);
        Assert.Contains("q.order_ref=N'' AND q.invoice_ref=N''", sql);
        Assert.Contains("q.paid_date IS NULL AND q.due_date IS NULL AND q.cost_price IS NULL", sql);
        Assert.Contains("q.direct_to_site=0 AND q.replacement=N''", sql);
        Assert.Contains("THEN 0 ELSE 1 END=1", sql);
        var undo = Source("GmcSmeta.Core", Path.Combine("Db", "SqlServerExcelExistingUpdate.Undo.cs"));
        Assert.Contains("WHERE q.position_id=e.id AND ", undo);
        Assert.Contains("ProtectedProcurement", undo);
        Assert.Contains("DATALENGTH(ISNULL(p.extra_json,N''))<>DATALENGTH(", sql);
        Assert.Contains("CONVERT(varbinary(max),ISNULL(p.extra_json,N''))<>CONVERT(varbinary(max),", sql);
        Assert.Contains("ExistingMetadataDiffers(\"e.old_extra\")", sql);
        Assert.Contains("ExistingMetadataDiffers(\"e.new_extra\")", sql);
        var preserved = sql[sql.IndexOf("private static void VerifyExistingPreserved(", StringComparison.Ordinal)..
            sql.IndexOf("internal const string ProtectedProcurement", StringComparison.Ordinal)];
        Assert.Contains("LEFT JOIN dbo.positions p ON p.id=e.id", preserved);
        Assert.Contains("WHERE p.id IS NULL OR p.extra_json IS NULL", preserved);
        Assert.Contains("OR p.qty IS NULL", preserved);
        Assert.Contains("CONVERT(binary(8),p.qty)<>CONVERT(binary(8),\" + expectedQuantity", preserved);
        Assert.Contains("var expectedQuantity = hasAreaMoves", preserved);
        Assert.Contains("ISNULL((SELECT a.qty FROM #excel_area_summary_after a WHERE a.id=e.id AND e.area_role=2),e.new_qty)", preserved);
        Assert.Contains(": \"e.new_qty\";", preserved);
        Assert.Contains("SELECT * FROM #excel_preserved EXCEPT SELECT * FROM actual", preserved);
        Assert.Contains("SELECT * FROM actual EXCEPT SELECT * FROM #excel_preserved", preserved);
        Assert.Contains("SqlDmlCount.Execute(update) != quantitySnapshot.Length", sql);
        Assert.Contains("SqlDmlCount.Execute(log) != quantitySnapshot.Length", sql);
        Assert.Contains("SqlDmlCount.Execute(journal) != 1", sql);
        var (terminal, commit) = AssertTerminalProofBeforeCommit(sql);
        var verify = sql.IndexOf("VerifyExistingPreserved(conn, tx, verifyMatched: true, hasAreaMoves: hasAreaMoves)", StringComparison.Ordinal);
        Assert.True(verify > terminal && commit > verify);
        Assert.Contains("ExistingMetadataDiffers(\"e.applied_extra\")", undo);
        Assert.DoesNotContain("ISNULL(p.extra_json,N'')<>e.old_extra", sql);
        Assert.DoesNotContain("ISNULL(p.extra_json,N'')<>e.applied_extra", undo);
        Assert.Contains("WHEN NOT MATCHED THEN INSERT", sql);
        Assert.DoesNotContain("DELETE FROM dbo.positions", sql);
        Assert.DoesNotContain("INSERT dbo.procurement", sql);
        Assert.DoesNotContain("UPDATE dbo.procurement", sql);
        Assert.DoesNotContain("DELETE FROM dbo.procurement", sql);
    }
}
