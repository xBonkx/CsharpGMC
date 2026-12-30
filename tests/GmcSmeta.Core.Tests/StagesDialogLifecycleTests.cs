namespace GmcSmeta.Core.Tests;

public sealed class StagesDialogLifecycleTests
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
    public void InitialAndPostWriteReadbacksUseWorkerAndPublishOnlyConfirmedRevision()
    {
        // The separate stages window was removed; the same distribution now owns
        // the embedded EstimateView and must fence every asynchronous publication.
        var code = Source("GmcSmeta.App/EstimateView.InlineStages.cs");
        Assert.Contains("await Task.Run(async () =>", code);
        Assert.Contains("revisionBefore != await SqlServerDatabase.RevisionAsync(conn, token)", code);
        Assert.Contains("if (!ReadOwnerCurrent()) return false;", code);
        Assert.Contains("published = _inlineStagesData = data", code);
        Assert.Contains("bool Current() => ReadOwnerCurrent() && data.Revision == _serverRevision", code);
        Assert.Contains("version == _inlineStagesVersion", code);
        Assert.Contains("ReferenceEquals(estimate, _estimate) && nonce == _scopedReadNonce", code);
        var inline = Source("GmcSmeta.App/EstimateView.InlineStages.cs");
        Assert.DoesNotContain("new StagesDialog(", inline);
        var commands = Source("GmcSmeta.App/EstimateView.InlineStages.Commands.cs");
        Assert.Contains("ReferenceEquals(snapshot, _inlineStagesData)", commands);
        // Факт и rev сверяются внутри worker-записи на сервере.
        Assert.Contains("SqlServerStages.CheckStageReadRevision(conn, _contractId,", commands);
        Assert.Contains("revision, snapshot.WriteBaseline", commands);
        Assert.Contains("SqlServerDatabase.Revision(conn) != head", commands);
        Assert.Contains("if (!InlineStageWriteContextCurrent(snapshot))", commands);
        var stageSql = Source("GmcSmeta.Core/Db/SqlServerStages.cs");
        Assert.Contains("baseline?.MatchesDocument(current) != true || SqlServerDatabase.Revision(conn) != head", stageSql);
        Assert.Contains("RequireStageDocumentBaseline(conn, tx, fullId, expectedRevision, rev, baseline)", stageSql);
        Assert.Contains("SqlServerWorkspace.CheckRevision(conn, tx, expectedRevision)", stageSql);
        Assert.Contains("await Task.Run(write)", commands);
        Assert.Contains("_inlineStagesData = null", commands);
    }

    [Fact]
    public void InlineStageFastInputCachesOnlyTheImmutablePilotTargetClassification()
    {
        var editor = Source("GmcSmeta.App/EstimateView.xaml.cs");
        Assert.Contains("private readonly string _sqlConnectionString;", editor);
        var batch = Source("GmcSmeta.App/EstimateView.InlineStages.Batch.cs");
        var classify = batch.Split("private bool IsInlineStagePilotTarget()")[1]
            .Split("private bool InlineStageParentEditable(")[0];
        Assert.Matches(@"if \(_inlineStagePilotTarget is bool known\) return known;\s*var result = new SqlConnectionStringBuilder\(_sqlConnectionString\)\.InitialCatalog\s*\.StartsWith\(""GmcSmetaPilot_"", StringComparison\.OrdinalIgnoreCase\);\s*_inlineStagePilotTarget = result;\s*return result;", classify);
        Assert.DoesNotContain("catch", classify); // Invalid connection syntax still fails; no cached positive authority.
        Assert.DoesNotContain("_estimate", classify);
        Assert.DoesNotContain("_scopedReadNonce", classify);
        Assert.Equal(1, batch.Split("new SqlConnectionStringBuilder(_sqlConnectionString)").Length - 1);
        Assert.Contains("InlineStagesSelectionInfo.Text = !IsInlineStagePilotTarget()", batch);
        var permission = batch.Split("private bool InlineStageParentEditable(")[1]
            .Split("private bool InlineStageWriteContextCurrent(")[0];
        Assert.Matches(@"snapshot\.FullMutationProblem is null && _estimate is \{ Locked: false \} && !_doc\.StageRest &&\s*IsInlineStagePilotTarget\(\);", permission);
    }

    [Fact]
    public void StageEntryPointsStayInsideEstimateAndUseDirectCommands()
    {
        var xaml = Source("GmcSmeta.App/EstimateView.xaml");
        Assert.Contains("Click=\"InlineNewStage_Click\"", xaml);
        Assert.Contains("Click=\"InlineCreateRest_Click\"", xaml);
        Assert.DoesNotContain("OpenStagesDialog_Click", xaml);
        var main = Source("GmcSmeta.App/MainWindow.SqlServer.cs");
        Assert.Contains("showStages: true", main);
        Assert.DoesNotContain("new StagesDialog(", main);
        var commands = Source("GmcSmeta.App/EstimateView.InlineStages.Commands.cs");
        Assert.DoesNotContain("new StagesDialog(", commands);
        foreach (var method in new[] { "CreateStage", "CreateRest", "RenameStage", "SaveStageMoney",
            "SaveStageSystems", "PutRest", "ClearStage", "DeleteStage" })
            Assert.Contains("SqlServerStages." + method + "(", commands);
    }

    [Fact]
    public void InlineColumnsAreVisibleAndAppendedAfterCoherentDocumentLoad()
    {
        var code = Source("GmcSmeta.App/EstimateView.InlineStages.cs");
        Assert.Contains("if (!_isKp || _inlineStagesOn || _estimate is null || _detached || _scopedCellBurst is not null) return;", code);
        Assert.Contains("data.Revision != _serverRevision", code);
        Assert.Contains("i <= data.Stages.Count", code);
        Assert.Contains("Visibility = Visibility.Visible", code);
        Assert.Contains("EstimateGrid.Columns.Add(column);", code);
        Assert.Contains("column.DisplayIndex = EstimateGrid.Columns.Count - 1;", code);
        Assert.Contains("IsReadOnly = rest || keys[i].Locked", code);
        Assert.Contains("!InlineStageParentEditable(data) || s.Rest || s.Locked || s.StageSum is not null", code);
        Assert.Contains("new DataGridTemplateColumn", code);
        Assert.Contains("CellEditingTemplate = new DataTemplate", code);
        Assert.DoesNotContain("new DataGridTextColumn", code);
        var cells = Source("GmcSmeta.App/EstimateView.Cells.cs");
        Assert.Contains("SaveInlineStageCell(row, e.Column, stageEditor.Text)", cells);
        Assert.Contains("RevealInlineStageColumns(data)", code);
        Assert.Contains("scroll.ScrollToHorizontalOffset", code);
        Assert.Contains("EstimateGrid.Columns.Remove(column)", code);
        Assert.DoesNotContain("if (!loaded)", code);
        var xaml = Source("GmcSmeta.App/EstimateView.xaml");
        Assert.DoesNotContain("Loaded=\"EstimateView_Loaded\"", xaml);
        var estimate = Source("GmcSmeta.App/EstimateView.xaml.cs");
        Assert.Contains("ApplyRequestedInlineStages();", estimate);
    }

    [Fact]
    public void StageColumnsParticipateInVisibilityMenuWithoutChangingBasePreferences()
    {
        var code = Source("GmcSmeta.App/EstimateView.InlineStages.cs");
        Assert.Contains("_inlineStageIds.Add(column, id)", code);
        Assert.Contains("_hiddenInlineStageIds.Contains(id)", code);
        Assert.Contains("_hiddenInlineStageIds.Clear()", code);
        Assert.Contains("FirstOrDefault(c => c.Visibility == Visibility.Visible)", code);
        var menu = Source("GmcSmeta.App/EstimateView.xaml.cs");
        Assert.Contains("_inlineStageIds.ContainsKey(c)", menu);
        Assert.Contains("SetInlineStageColumnVisibility(column, visible)", menu);
        Assert.Contains("SetInlineStageColumnVisibility(column, true)", menu);
        // CTX-022: предпочтения базовых колонок снимает CaptureEstimateVisibilityPreferences,
        // stage-колонки проходят через SetInlineStageColumnVisibility и не попадают в _uiSettings.
        Assert.Contains("private void CaptureEstimateVisibilityPreferences()", menu);
        Assert.Contains("_uiSettings.HiddenColumns = _defaultEstimateColumns.Where(c => c != PurchaseColumn &&", menu);
    }

    [Fact]
    public void InlineStagesPanelCollapseIsPresentationOnlyAndRemembered()
    {
        var xaml = Source("GmcSmeta.App/EstimateView.xaml");
        var document = System.Xml.Linq.XDocument.Parse(xaml);
        System.Xml.Linq.XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        System.Xml.Linq.XElement Named(string name) =>
            document.Descendants().Single(e => (string?)e.Attribute(x + "Name") == name);
        var body = Named("InlineStagesPanelBody");
        foreach (var name in new[] { "InlineStagesCards", "InlineStagesFilter", "InlineStagesSummary",
            "InlineStagesSelectionButtons" })
            Assert.Contains(Named(name), body.Descendants());
        Assert.DoesNotContain(Named("InlineStagesCollapseButton"), body.Descendants());
        Assert.DoesNotContain(Named("EstimateGrid"), body.Descendants());
        Assert.DoesNotContain(Named("InlineNewStageButton"), body.Descendants());
        var visual = Source("GmcSmeta.App/EstimateView.InlineStages.Visual.cs");
        Assert.Contains("InlineStagesPanelBody.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible", visual);
        Assert.Contains("InlineStagesCollapseRotation.Angle = hidden ? 0 : 180", visual);
        Assert.Contains("_uiSettings.InlineStagesPanelHidden = hidden", visual);
        Assert.DoesNotContain("DisableInlineStages()", visual);
        Assert.Contains("SetInlineStagesPanelHidden(_uiSettings.InlineStagesPanelHidden)",
            Source("GmcSmeta.App/EstimateView.xaml.cs"));
        Assert.Contains("public bool InlineStagesPanelHidden", Source("GmcSmeta.App/EstimateUiSettings.cs"));
    }

    [Fact]
    public void InlineStagesUseCompactCardsAndSharedZoomedHeaders()
    {
        var visual = Source("GmcSmeta.App/EstimateView.InlineStages.Visual.cs");
        Assert.Contains("BasedOn = EstimateGrid.ColumnHeaderStyle", visual);
        Assert.Contains("TextWrapping.Wrap", visual);
        Assert.Contains("TextAlignment.Center", visual);
        Assert.Contains("Width = 218", visual);
        Assert.Contains("PythonToolbarButton", visual);
        var zoom = Source("GmcSmeta.App/EstimateView.TemporaryView.cs");
        Assert.Contains("column.HeaderStyle = CreateInlineStageHeaderStyle(stageIndex", zoom);
        var batch = Source("GmcSmeta.App/EstimateView.InlineStages.Batch.cs");
        Assert.Contains("if (ids.Count == 0)", batch);
        Assert.Contains("if (stage.Locked || stage.Rest || stage.StageSum is not null) continue;", batch);
        var xaml = Source("GmcSmeta.App/EstimateView.xaml");
        Assert.Contains("MaxHeight=\"144\"", xaml);
        Assert.Contains("x:Name=\"InlineStagesSelectionButtons\"", xaml);
    }

    [Fact]
    public void NavigationSelectionDoesNotChangeFontWeightOrSize()
    {
        var xaml = Source("GmcSmeta.App/MainWindow.xaml");
        var start = xaml.IndexOf("<Style TargetType=\"TreeViewItem\">", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var selected = xaml.IndexOf("<Trigger Property=\"IsSelected\" Value=\"True\">", start, StringComparison.Ordinal);
        Assert.True(selected >= 0);
        var end = xaml.IndexOf("</Trigger>", selected, StringComparison.Ordinal);
        Assert.True(end > selected);
        var trigger = xaml[selected..end];
        Assert.Contains("HeaderBorder", trigger);
        Assert.Contains("Foreground", trigger);
        // NAV acceptance: only accent/selection changes; existing per-row weight remains.
        Assert.DoesNotContain("FontWeight", trigger);
        Assert.DoesNotContain("FontSize", trigger);
    }

    [Fact]
    public void SearchUsesLocalViewAndRetainsExactValues()
    {
        var code = Source("GmcSmeta.App/EstimateView.InlineStages.cs");
        var filter = code[code.IndexOf("private List<EditableEstimateRow> ApplyInlineStagesFilter", StringComparison.Ordinal)..];
        Assert.Contains("StageFilterAncestors.Mark", filter);
        Assert.Contains("source.Rest, source.PerStage, _inlineStagesFilter", filter);
        Assert.Contains("row.GroupMemberIds.Any(Matches)", filter);
        Assert.Contains("FillInlineStageCells(rows[i]);", filter);
        Assert.DoesNotContain("SqlServerDatabase.Open", filter);
        var queue = Source("GmcSmeta.App/EstimateView.InlineStages.Queue.cs");
        Assert.Contains("session.Rows.TryGetValue(id, out row!)", queue);
        Assert.Contains("data.Rows.TryGetValue(id, out row!)", queue);
        Assert.Contains("StageAllocationPresentation.CellLabels(source.PerStage, source.Rest)", code);
        Assert.Contains("var projection = new StageQuantityPreview.GroupProjection(data.Stages.Count);", code);
        Assert.Contains("foreach (var id in row.GroupMemberIds)", code);
        Assert.Contains("projection.Add(found);", code);
        Assert.Contains("projection.HasMember ? projection.Labels() : _blankStageLabels, projection.Overrun", code);
        var projection = Source("GmcSmeta.Core/Domain/StageQuantityPreview.cs");
        var add=projection[projection.IndexOf("public void Add(SqlServerStages.StageTableRow source)", StringComparison.Ordinal)..
            projection.IndexOf("public bool TryAdvance", StringComparison.Ordinal)];
        Assert.Contains("var value = source.PerStage[i];", add);
        Assert.Contains("_values[i] += value;", add);
        Assert.Contains("_remaining += source.Rest;", add);
        Assert.Contains("if (_exact) _exact = Track(value, ref _absoluteBudget);", add);
        Assert.Contains("if (_exact) _exact = Track(source.Rest, ref _absoluteBudget);", add);
    }

    [Fact]
    public void DistributionAndMutationShareBatchWithCallerTransaction()
    {
        var sql = Source("GmcSmeta.Core/Db/SqlServerStages.cs");
        Assert.Contains("ReadStageTableRows(conn, fullId, stages, tx)", sql);
        Assert.Contains("ReadStageDistributionCore(conn, fullId, null, token)", sql);
        Assert.Contains("ReadStageTableRows(conn, fullId, stages, transaction, token: token,", sql);
        Assert.Contains("requireCompleteMembership: transaction is not null", sql);
        Assert.Contains("WHERE c.stage_of=@full AND ISNULL(c.stage_rest,0)=0", sql);
        Assert.Contains("!map.TryAdd(srcId, qty)", sql);
        Assert.Contains("p.parent_id IS NULL AND p.out_of_kp=0", sql);
    }

    [Fact]
    public void InlineTotalsAreLimitedToStagesAndRemainderWithinRevisionFence()
    {
        var code = Source("GmcSmeta.App/EstimateView.InlineStages.cs");
        Assert.Contains("Totals.ReadSelected(conn, stageIds, token)", code);
        Assert.Contains("stageIds.Append(checked((int)rest.Id))", code);
        Assert.DoesNotContain("Totals.ReadAll(conn)", code);
        Assert.Contains("revisionBefore != await SqlServerDatabase.RevisionAsync(conn, token)", code);
        var sql = Source("GmcSmeta.Core/Domain/Totals.cs");
        Assert.Contains("ids.Chunk(ContractReadScope.BatchSize)", sql);
        Assert.Contains("ReadSqlBatch(conn, new ContractReadScope(batch), out var rules, token: token,", sql);
        Assert.Contains("transaction?.IsolationLevel == System.Data.IsolationLevel.Snapshot", sql);
        Assert.Contains("if (reuseRules) snapshotRules = rules;", sql);
        Assert.Contains("knownSnapshotRules: snapshotRules", sql);
        Assert.Contains("knownSnapshotRules is null ? OwnedTagsSql : \"\"", sql);
        Assert.Contains("OwnedTagsSql = \"SELECT [key], rules FROM tags;\"", sql);
        Assert.Contains("if (knownSnapshotRules is null) Next();", sql);
        var finance = Source("GmcSmeta.Core/Domain/Finance.cs");
        Assert.Contains("transaction?.IsolationLevel == System.Data.IsolationLevel.Snapshot", finance);
        Assert.Contains("knownSnapshotRules: snapshotRules", finance);
        Assert.Contains("if (reuseRules) snapshotRules = rules;", finance);
    }

    [Fact]
    public void StageMoneyReadsReuseRevisionFenceConnection()
    {
        var inline = Source("GmcSmeta.App/EstimateView.InlineStages.Commands.cs");
        Assert.Contains("SqlServerStages.ReadStageMoney(conn, id)", inline);
        Assert.Contains("SqlServerStages.ReadStageSystems(conn, id)", inline);
        Assert.DoesNotContain("ReadStageMoney(_sqlConnectionString", inline);
        Assert.Contains("var head = SqlServerStages.CheckStageReadRevision(conn, _contractId,", inline);
        Assert.Contains("if (SqlServerDatabase.Revision(conn) != head)", inline);
        Assert.Contains("!CanRunInlineStageCommand(snapshot)", inline);
        var sql = Source("GmcSmeta.Core/Db/SqlServerStages.Money.cs");
        Assert.Contains("return ReadStageMoney(conn, stageId);", sql);
        Assert.Contains("return ReadStageSystems(conn, stageId);", sql);
        Assert.Contains("conn.BeginTransaction(IsolationLevel.ReadCommitted)", sql);
    }

    [Fact]
    public void StageFormulaArrayUsesSameStageOrderAsQuantities()
    {
        // Сборка формул перенесена в чистую проекцию (ARCH-SIZE-07.01); порядок
        // этапов сохраняется в _formulas, массив строится на каждый источник.
        var proj = Source("GmcSmeta.Core/Db/StageDistributionProjection.cs");
        Assert.Contains("_formulas = stages.Select(stage => formulas[stage.Id]).ToArray();", proj);
        Assert.Contains("stageFormulas[i] = _formulas[i].GetValueOrDefault(sourceId, \"\");", proj);
        Assert.Contains("StageFormulas = stageFormulas", proj);
    }

    [Fact]
    public void InlineStageReadCancelsSupersededWorkAndSerializesSqlPhases()
    {
        var code = Source("GmcSmeta.App/EstimateView.InlineStages.cs");
        Assert.Contains("_inlineStagesReadCancellation?.Cancel();", code);
        Assert.Contains("await _inlineStagesReadGate.WaitAsync(token)", code);
        Assert.Contains("finally { _inlineStagesReadGate.Release(); }", code);
        Assert.Contains("!token.IsCancellationRequested && version == _inlineStagesVersion", code);
        Assert.Contains("ReferenceEquals(_inlineStagesReadCancellation, cancellation)", code);
        Assert.Contains("var metrics = data.Metrics;", code);
        var estimate = Source("GmcSmeta.App/EstimateView.xaml.cs");
        Assert.Contains("_reloadAfterAttach |= _inlineStagesLoading;", estimate);
        Assert.Contains("_inlineStagesReadCancellation?.Cancel();", estimate);
    }

    [Fact]
    public void SelectionReusesIndexedSourcesAndButtonsButCommandsReadLiveSelection()
    {
        var code = Source("GmcSmeta.App/EstimateView.InlineStages.Batch.cs");
        Assert.Contains("ids.UnionWith(data.SourcesBySystem[row.Source.SystemId]);", code);
        Assert.DoesNotContain("foreach (var p in data.Rows.Values)", code);
        Assert.Contains("SelectedStageSourceSet().OrderBy(id => id).ToArray()", code);
        Assert.Contains("ReferenceEquals(_selectionButtonsSnapshot, data)", code);
        Assert.Contains("child.IsEnabled = editable;", code);
        Assert.Contains("var selected = SelectedStageSourceIds();", code);
        Assert.Contains("!SelectedStageSourceIds().SequenceEqual(selected)", code);
        Assert.Contains("_selectionButtonsSnapshot = null;", code);
    }

    [Fact]
    public void DistributionCancellationReachesSqlCommandsAndDialogProjection()
    {
        var sql = Source("GmcSmeta.Core/Db/SqlServerStages.cs");
        Assert.Contains("ReadStageDistributionCore(conn, fullId, null, token)", sql);
        Assert.Contains("ReadStagesOf(conn, fullId, true, transaction, token)", sql);
        Assert.Contains("ReadStageTableRows(conn, fullId, selected, transaction, token,", sql);
        Assert.Contains("ReadStageHeaders(r, snapshotHeaders, token, scoped: true);", sql);
        Assert.Contains("SqlReadCancellation.Register(cmd, token)", sql);
        Assert.Contains("SqlReadCancellation.ExecuteReader(cmd, token)", sql);
        Assert.Contains("SqlReadCancellation.Register(read, token)", sql);
        Assert.Contains("SqlReadCancellation.ExecuteReader(read, token)", sql);
        Assert.Contains("await cmd.ExecuteScalarAsync(token)", sql);
        var inline = Source("GmcSmeta.App/EstimateView.InlineStages.cs");
        Assert.Contains("SqlServerDatabase.OpenAsync(_sqlConnectionString, token)", inline);
        Assert.Contains("SqlServerStages.FullOfAsync(conn, _contractId, token)", inline);
        Assert.Contains("ReadStageDistribution(conn, full, token)", inline);
        Assert.Contains("_inlineStagesReadCancellation?.Cancel();", inline);
        Assert.Contains("!token.IsCancellationRequested && version == _inlineStagesVersion", inline);
        Assert.Contains("token.ThrowIfCancellationRequested();", inline);
        Assert.Contains("if (!ReadOwnerCurrent()) return false;", inline);
    }
}
