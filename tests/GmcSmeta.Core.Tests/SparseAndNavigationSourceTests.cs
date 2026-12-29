using System.Text.RegularExpressions;

namespace GmcSmeta.Core.Tests;

// PERF-007.03 + PERF-014: структурные гарантии. Каждая структурная мутация
// сметы обязана отключать sparse readback; навигация не читает SQL на UI-потоке;
// очередь записи сохраняет single-funnel sparse-регистрацию.
public sealed class SparseAndNavigationSourceTests
{
    private static string RepoRoot()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx")))
            root = root.Parent;
        Assert.NotNull(root);
        return root!.FullName;
    }

    [Fact]
    public void StructuralEstimateWritesInvalidateSparseReadback()
    {
        // Все partial-файлы EstimateView, кроме воронки одиночных ячеек.
        var files = Directory.GetFiles(Path.Combine(RepoRoot(), "src", "GmcSmeta.App"), "EstimateView*.cs");
        Assert.Contains(files, f => f.EndsWith("EstimateView.QueueSave.cs"));
        foreach (var file in files)
        {
            var text = File.ReadAllText(file).Replace("\r\n", "\n");
            var lines = text.Split('\n');
            var isQueue = file.EndsWith("EstimateView.QueueSave.cs");
            // All exemptions refer to one exact existing preparation/receipt handoff,
            // not a file or a generic pending flag. Unknown increments still fail below.
            var preparationGuards = new HashSet<int>();
            void Preparation(string method, string work, string recheck, string submit)
            {
                var first = Array.FindIndex(lines, line => line.Contains(method, StringComparison.Ordinal));
                Assert.True(first >= 0, method);
                var pending = Array.FindIndex(lines, first, line => line.Trim() == "Interlocked.Increment(ref _pendingWrites);");
                Assert.True(pending > first, method);
                var offset = Array.FindIndex(lines, pending + 1, line => line.Contains(submit, StringComparison.Ordinal));
                Assert.True(offset > pending, method);
                var body = string.Join("\n", lines[pending..(offset + 1)]);
                AssertOrderedPreparation(body, work, "Interlocked.Decrement(ref _pendingWrites);", recheck, submit);
                Assert.DoesNotContain("EnqueueScoped(", body);
                Assert.DoesNotContain(".ExecuteNonQuery(", body);
                Assert.True(preparationGuards.Add(pending));
            }
            switch (Path.GetFileName(file))
            {
                case "EstimateView.ScopedCells.cs":
                    Preparation("private async Task RunScopedPalettePreparationAsync(", "prepared = await Task.Run(prepare)",
                        "if (!current()) throw", "await submit(prepared);");
                    break;
                case "EstimateView.CostSummary.cs":
                    Preparation("private async Task SubmitScopedSummarySinglePriceAsync(", "await Task.Run(async () =>",
                        "if (!Current()) throw", "await SubmitScopedCellAsync(prepared, ids, name, field, input, ownerBeforeAdmission: Current,");
                    Preparation("private async Task ApplyScopedSummaryMarkupAsync(", "prepared = await Task.Run(() =>",
                        "if (!Ready())", "await SubmitPreparedSummaryMarkupAsync(prepared, planIds, caption, input, OwnerCurrent,");
                    Preparation("private async Task ApplyScopedSummaryTransferAsync(", "prepared = await Task.Run(() =>",
                        "if (!Ready())", "await SubmitScopedEstimateAsync(prepared,");
                    break;
                case "EstimateView.CostSummary.WorkClear.cs":
                    Preparation("async Task ClearAsync(", "await Task.Run(() =>", "if (!Ready()) throw",
                        "await SubmitScopedEstimateAsync(prepared, caption, field, string.Empty,");
                    break;
                case "EstimateView.Materials.DragDrop.cs":
                    Preparation("private async Task PrepareReleasedMaterialsTransferAsync(", "prepared = await Task.Run(() =>",
                        "if (!ReleasedOwnerCurrent())", "await SubmitScopedEstimateAsync(prepared,");
                    break;
                case "EstimateView.Materials.cs":
                    var tail = text[text.IndexOf("private bool EnqueueStandaloneMaterialTail(", StringComparison.Ordinal)
                        ..text.IndexOf("private bool TrySubmitScopedMaterialsCell(", StringComparison.Ordinal)];
                    AssertOrderedPreparation(tail, "offer.Queue.EnqueueScoped(note,ticket)", "tail.Accepted.Add(entry);",
                        "offer.Tail=tail; _submittedMaterialTail=offer;", "private bool CollectDiscountNoteAfter(",
                        "!ReferenceEquals(offer.Prefix.Command,graph)", "_submittedMaterialTail=null;",
                        "Interlocked.Increment(ref _pendingWrites);", "CollectScopedCellReceiptsAsync(tail,offer.Queue)");
                    var collector = Array.FindIndex(lines, line => line.Contains("private bool CollectDiscountNoteAfter(", StringComparison.Ordinal));
                    Assert.True(collector >= 0);
                    var pending = Array.FindIndex(lines, collector,
                        line => line.Trim() == "Interlocked.Increment(ref _pendingWrites);");
                    Assert.True(preparationGuards.Add(pending));
                    break;
            }
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i].TrimEnd();
                if (!line.EndsWith("Interlocked.Increment(ref _pendingWrites);") &&
                    !line.EndsWith("System.Threading.Interlocked.Increment(ref _pendingWrites);")) continue;
                if (isQueue)
                {
                    // Воронка ячеек регистрирует sparse-правку после подтверждения.
                    Assert.Contains("NoteSparseCellWrite", text);
                    continue;
                }
                // Pure command preparation temporarily owns the UI, not SQL. The
                // actual palette dispatch is still checked below in ScopedDiscount.
                if (preparationGuards.Remove(i)) continue;
                // Структурный маршрут обязан инвалидировать в пределах двух строк.
                var around = string.Join("\n", lines.Skip(Math.Max(0, i - 1)).Take(4));
                Assert.Matches(@"InvalidateSparseReadback\(\)", around);
            }
            Assert.Empty(preparationGuards);
        }
        var app = Path.Combine(RepoRoot(), "src", "GmcSmeta.App");
        string Read(string name) => File.ReadAllText(Path.Combine(app, name));
        var financial = Read("EstimateView.FinancialGraph.cs");
        var rest = financial[financial.IndexOf("private static async Task<SqlFinancialGraphCommand?> TryPrepareRestCopyPriceAsync(", StringComparison.Ordinal)
            ..financial.IndexOf("private async Task SubmitFinancialInputAsync(", StringComparison.Ordinal)];
        AssertOrderedPreparation(rest, "basis.Cursor.IsSameCompletedCheckpoint(cursor)", "SqlFeedSnapshot.RunOwnedSchema32Async",
            "CaptureOwnedProjectionCheckpoint", "checkpoint.Cursor.IsSameCompletedCheckpoint(cursor)", "TryPrepareAddressedRestCopySale");
        Assert.DoesNotContain("ExecuteNonQuery(", rest);
        Assert.DoesNotContain("EnqueueScoped(", rest);
        var submit = Read("EstimateView.ScopedDiscount.cs");
        AssertOrderedPreparation(submit[submit.IndexOf("private async Task SubmitScopedEstimateAsync(", StringComparison.Ordinal)..],
            "InvalidateSparseReadback();", "await DispatchScopedEstimateAsync(");
        Assert.Contains("await SubmitScopedEstimateAsync(prepared, name, field, input", Read("EstimateView.ScopedCells.cs"));
        Assert.Contains("return SubmitScopedCellAsync(prepared, ids, caption, \"markup\", input, ownerBeforeAdmission: current,",
            Read("EstimateView.CostSummary.Markup.cs"));
        var receipt = Read("EstimateView.ScopedCells.cs");
        AssertOrderedPreparation(receipt[receipt.IndexOf("private async Task CollectScopedCellReceiptsAsync(", StringComparison.Ordinal)..],
            "var item = burst.Accepted[burst.Next++];", "var receipt = await item.Completion;",
            "receipt.RequiresScopedReconciliation(_scopedSession, item.Command.Intent)",
            "await queue.SealScopedAndDrainAsync();", "SqlWriteExecutor.ReconcileOwnedSchema32(");
    }

    private static void AssertOrderedPreparation(string source, params string[] fragments)
    {
        foreach (var fragment in fragments)
        {
            var index = source.IndexOf(fragment, StringComparison.Ordinal);
            Assert.True(index >= 0, $"Expected protected preparation fragment: {fragment}");
            source = source[(index + fragment.Length)..];
        }
    }

    private static string PalettePreparation(string scopedCells) =>
        scopedCells[scopedCells.IndexOf("private async Task RunScopedPalettePreparationAsync(", StringComparison.Ordinal)
            ..scopedCells.IndexOf("private async Task SubmitScopedCellAsync(", StringComparison.Ordinal)];

    [Fact]
    public void PalettePreparationAndReadbackKeepExactColorAndActiveEditorOwnership()
    {
        string ReadApp(string name) => File.ReadAllText(Path.Combine(RepoRoot(), "src", "GmcSmeta.App", name));
        var cells = ReadApp("EstimateView.ScopedCells.cs");
        var preparation = PalettePreparation(cells);
        Assert.Matches(@"(?s)Interlocked.Increment\(ref _pendingWrites\);.*prepared = await Task.Run\(prepare\);.*finally.*Interlocked.Decrement\(ref _pendingWrites\);", preparation);
        Assert.Matches(@"(?s)if \(!current\(\)\) throw [^;]+;\s*(?://[^\n]*\n\s*)?if \(GridEditInteraction.EditingCellContent\(EstimateGrid\) is not null\)\s*throw [^;]+;\s*await submit\(prepared\);", preparation);
        AssertOrderedPreparation(preparation, "beforePreparation?.Invoke();", "prepared = await Task.Run(prepare)", "await submit(prepared);");
        Assert.Contains("beforePreparation: () => settle = BeginScopedColorPreview(targets, mark)", cells);
        var preview = ReadApp("EstimateView.PricePreview.cs");
        Assert.Contains("targets.SetEquals(changes.Select(c => c.Target.Id))", cells);
        Assert.Contains("SubmitScopedCellAsync(prepared, ids, \"Цвет строк\", \"cost_color\", color,", cells);
        Assert.Contains("row.GroupMemberIds.All(targets.Contains)", preview);
        Assert.Contains("NotifyPendingCellOutcome(settle, PendingCellOutcome.Rejected)", cells);
        Assert.Contains("AdditionalText.TryGetValue((target.Id, target.Field), out var text)", cells);
        Assert.Contains("change.After.Equals(text.OriginalNote)", cells);
        var submit = ReadApp("EstimateView.ScopedDiscount.cs");
        Assert.Contains("SubmitScopedEstimateAsync(prepared", cells);
        Assert.Contains("palette.CreateInverse(session, previous.Result, paletteOperation)", submit);
        Assert.Contains("includeEstimateColor: !metadata.IsStage && !cursor.IsPartial", submit);
        Assert.Contains("return loaded.Cells?.Matches(change) == true;", submit);
        Assert.Contains("pending.Receipt.Changes.All(Matches)", submit);
        var reload = ReadApp("EstimateView.xaml.cs");
        Assert.Matches(@"(?s)await pause\(this\);.*?if \(HasActiveEstimateEdit\(\) \|\| HasActiveCostGridEdit\(\)\)\s*\{[^}]*return;[^}]*\}\s*var canApply", reload);
    }

    [Fact]
    public void NavigationReadsNeverRunOnUiThread()
    {
        var appDir = Path.Combine(RepoRoot(), "src", "GmcSmeta.App");
        foreach (var file in Directory.GetFiles(appDir, "MainWindow*.cs"))
        {
            var text = File.ReadAllText(file).Replace("\r\n", "\n");
            // Тяжёлое чтение навигации — только через revision-fenced API на worker.
            Assert.DoesNotContain("Workspace.ReadNavigation(", text);
            if (file.EndsWith("MainWindow.Navigation.cs"))
            {
                Assert.Contains("Workspace.ReadConsistentNavigation(read", text);
                Assert.Contains("Task.Run(() =>", text);
                // Синхронного post-write reload больше нет.
                Assert.DoesNotContain("private void ReloadNavigationData()", text);
                Assert.Contains("private async Task ReloadNavigationDataAsync(", text);
            }
        }
    }

    [Fact]
    public void SidebarModeAndYearKeepScopedOwnerAccessibleForPendingReceiptRecovery()
    {
        var shell = File.ReadAllText(Path.Combine(RepoRoot(), "src", "GmcSmeta.App", "MainWindow.xaml.cs"));
        string Between(string start, string end) => shell[shell.IndexOf(start, StringComparison.Ordinal)
            ..shell.IndexOf(end, shell.IndexOf(start, StringComparison.Ordinal), StringComparison.Ordinal)];
        var mode = Between("private void Navigation_Checked(", "private void ObjectSearch_TextChanged(");
        Assert.Matches(@"(?s)if \(!_ready\) return;\s*if \(!CanLeaveScopedEstimate\(\)\).*?_shownMode.*?_ready = false;.*?\.IsChecked = true;.*?finally \{ _ready = true; \}\s*return;\s*\}\s*RememberNavigationMode\(\);\s*RefreshNavigation\(\);\s*ShowEmptyPage\(\);", mode);
        var tree = Between("private void NavigationTree_SelectedItemChanged(", "private DirectorView CreateDirectorView(");
        Assert.Contains("&& !CanLeaveScopedEstimate())", tree);
        Assert.Contains("QueueBlockedNavigationSelection(owner);", tree);
        Assert.True(tree.IndexOf("QueueBlockedNavigationSelection(owner);", StringComparison.Ordinal) <
            tree.IndexOf("OpenEstimate(doc.Id);", StringComparison.Ordinal));
        Assert.DoesNotContain("previous.IsSelected = true", tree);
        Assert.Contains("else if (node.Tag is ObjectRow obj) ShowObject(obj);", tree);
        Assert.Contains("else ShowEmptyPage();", tree);
        var guard = Between("private bool CanLeaveScopedEstimate()", "private void ShowHome(");
        Assert.Contains("ScopedShellNonce is null || PageHost.Content is not EstimateView editing ||", guard);
        Assert.Contains("editing.CanTransferDocument || editing.CanLeaveCleanOpening",guard);
        Assert.Contains("return false;", guard);
        Assert.Contains("!CanLeaveScopedEstimate()", Between("private void ShowHome(", "private void ShowEmptyPage("));
    }

    [Fact]
    public void F5ChecksRetainedEditorAgainstUnpublishedRowsBeforeAdvancingNavigation()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "src", "GmcSmeta.App", "MainWindow.Navigation.cs"));
        var refresh = source[source.IndexOf("private async void RefreshWorkspaceNavigation()", StringComparison.Ordinal)
            ..source.IndexOf("private async Task ReloadNavigationDataAsync(", StringComparison.Ordinal)];
        var guarded = refresh[..refresh.IndexOf("RetainScopedNavigationCursor(loaded.Cursor)", StringComparison.Ordinal)];
        Assert.Contains("loaded.Documents.FirstOrDefault(d => d.Id == _openDocumentId)", guarded);
        Assert.Contains("loaded.Objects.Any(o => o.Id == candidate.ObjectId)", guarded);
        Assert.Matches(@"!editing.CanTransferDocument\s*&&\s*\(doc is null \|\| !editing.MatchesDocumentIdentity\(doc\)\)", guarded);
        Assert.DoesNotContain("ApplyNavigationData(loaded.Objects, loaded.Documents)", guarded);
        Assert.Contains("return;", guarded[guarded.IndexOf("!editing.CanTransferDocument", StringComparison.Ordinal)..]);
    }

    [Fact]
    public void EstimateReloadWorkerKeepsSparsePathAndFullFallback()
    {
        var text = File.ReadAllText(Path.Combine(RepoRoot(), "src", "GmcSmeta.App", "EstimateView.xaml.cs"))
            .Replace("\r\n", "\n");
        Assert.Contains("EstimateReader.ReadSparseSqlAsync(read, _contractId, sparseBase,", text);
        Assert.Contains("StartupTrace.Mark(\"estimate_sparse_fallback\");", text);
        Assert.Contains("EstimateReader.LoadSqlAsync(read, _contractId, token, snapshotTx)", text);
        // Ревизионная ограда и гейт публикации не тронуты.
        Assert.Contains("estimate_revision_before_end", text);
        Assert.Contains("_reloadGate.CanApply(request,", text);
        Assert.Contains("AnySparseEditsSinceDrain()", text);
    }

    [Fact]
    public void SaveCellFieldSetMatchesSparseWhitelist()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "src", "GmcSmeta.Core", "Db", "SqlServerDatabase.cs"))
            .Replace("\r\n", "\n");
        var numeric = Regex.Match(source, @"numeric = field is ([^;]+);").Groups[1].Value;
        var textual = Regex.Match(source, @"textual = field is ([^;]+);").Groups[1].Value;
        var fields = Regex.Matches(numeric + " " + textual, @"""([a-z_]+)""")
            .Select(m => m.Groups[1].Value).Distinct().OrderBy(f => f, StringComparer.Ordinal).ToList();
        // Whitelist sparse — ровно множество полей SaveCell (не меньше, не больше).
        Assert.Equal(new[] { "name", "note", "price", "purchase_price", "qty", "unit", "work_price" }, fields);
        Assert.All(fields, f => Assert.True(GmcSmeta.Core.Domain.EstimateReader.IsSparseReadbackSafe(f), f));
        var special = Regex.Match(source, @"field is ""area_manual"" or ""basis""").Success;
        Assert.True(special); // специальные колонки существуют и обходятся отдельным маршрутом
        Assert.False(GmcSmeta.Core.Domain.EstimateReader.IsSparseReadbackSafe("area_manual"));
        Assert.False(GmcSmeta.Core.Domain.EstimateReader.IsSparseReadbackSafe("basis"));
    }
}
