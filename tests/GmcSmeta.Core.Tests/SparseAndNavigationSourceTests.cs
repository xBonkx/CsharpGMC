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
            var palettePreparation = file.EndsWith("EstimateView.ScopedCells.cs", StringComparison.Ordinal)
                ? PalettePreparation(text) : null;
            var palettePendingGuard = palettePreparation is null ? -1 : Array.FindIndex(lines,
                line => line.Contains("private async Task RunScopedPalettePreparationAsync(", StringComparison.Ordinal)) +
                Array.FindIndex(palettePreparation.Split('\n'),
                    line => line.Trim() == "Interlocked.Increment(ref _pendingWrites);");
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
                if (i == palettePendingGuard) continue;
                // Структурный маршрут обязан инвалидировать в пределах двух строк.
                var around = string.Join("\n", lines.Skip(Math.Max(0, i - 1)).Take(4));
                Assert.Matches(@"InvalidateSparseReadback\(\)", around);
            }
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
        Assert.Contains("prepared => SubmitScopedColorPreviewAsync(prepared, snapshot, ids, color)", cells);
        var preview = ReadApp("EstimateView.PricePreview.cs");
        Assert.Contains("targets.SetEquals(changes.Keys)", preview);
        Assert.Contains("SubmitScopedCellAsync(prepared, ids, \"Цвет строк\", \"cost_color\", color,", preview);
        Assert.Contains("displayAccepted: Paint", preview);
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
