namespace GmcSmeta.Core.Tests;

public sealed class AtomicPasteEvidenceSourceTests
{
    [Fact]
    public void AtomicPasteProducerChecksExactRowsAndSignedPricesOnFreshOwnedConnection()
    {
        const string relative = "tests/GmcSmeta.Pilot.E2E/PilotAtomicNumericPasteCases.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        Assert.Contains("private const int Rows = 2500", source);
        Assert.Contains("private const int Runs = 30", source);
        Assert.Contains("i <= Runs", source);
        Assert.Contains("Pooling = false", source);
        Assert.Contains("p.RequireOwned(independent)", source);
        Assert.Contains("current.JournalCount == pair.Value.JournalCount + 1", source);
        Assert.Contains("OnlyPriceFormulaRemoved(pair.Value.Formulas, current.Formulas)", source);
        Assert.Contains("pair.Value.Signed ? pair.Value.Price : value", source);
        Assert.Contains("readRevision == saved.Revision", source);
        Assert.Contains("SqlServerDatabase.Revision(independent) == saved.Revision", source);
        Assert.Contains("p.RecordWriteEvidence(Operation, i", source);
        Assert.Contains("acknowledged, verified, ex.GetType().Name, Rows", source);
        // The atomic SQL producer must receive exactly the owner/range approved by the UI.
        var paste = File.ReadAllText(Path.Combine(root!.FullName, "src/GmcSmeta.App/EstimateView.Work.cs"));
        var start = paste.IndexOf("private async void PasteNumbers", StringComparison.Ordinal);
        var end = paste.IndexOf("private async void FillWork_Click", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        paste = paste[start..end];
        Assert.Contains("var contractId = _contractId;", paste);
        Assert.Contains("var connection = _sqlConnectionString;", paste);
        Assert.Contains("var session = _scopedSession;", paste);
        Assert.Contains("contractId == _contractId && connection == _sqlConnectionString", paste);
        Assert.Contains("session == _scopedSession && mode == _visibleEstimateMode", paste);
        Assert.Contains("inlineStages == _inlineStagesOn && !HasActiveEstimateEdit()", paste);
        Assert.Contains("!ReferenceEquals(EstimateGrid.CurrentItem, current)", paste);
        Assert.Contains("Field(EstimateGrid.CurrentColumn) != field", paste);
        Assert.Contains(".SequenceEqual(targets, ReferenceEqualityComparer.Instance)", paste);
        Assert.Contains("IReadOnlyList<EditableEstimateRow> ordered && source is IList<EditableEstimateRow> indexed", paste);
        Assert.Contains("ReferenceEquals(EstimateGrid.ItemsSource, source) && ordered.Count == count ? planned", paste);
        Assert.Contains("(source as IEnumerable<EditableEstimateRow>)?.ToList() ?? _rows", paste);
        Assert.Contains("PlanCurrentTargets().SequenceEqual(targets, ReferenceEqualityComparer.Instance)", paste);
        var confirm = paste.IndexOf("MessageBox.Show", StringComparison.Ordinal);
        var guard = paste.IndexOf("scopedNonce != _scopedReadNonce || !OwnerCurrent()", StringComparison.Ordinal);
        var scopedDispatch = paste.IndexOf("PrepareScopedNumeric(field, inputs, scopedOriginals!, scopedNonce!, session)", StringComparison.Ordinal);
        Assert.True(confirm >= 0 && confirm < guard && guard < scopedDispatch);
        var range = paste.IndexOf("bool RangeCurrent() => OwnerCurrent() && TargetsCurrent()", scopedDispatch, StringComparison.Ordinal);
        var check = paste.IndexOf("if (!RangeCurrent())", StringComparison.Ordinal);
        var submit = paste.IndexOf("ownerBeforeAdmission: RangeCurrent", StringComparison.Ordinal);
        Assert.True(range > scopedDispatch && check > range && submit > check);
        var gate = paste.IndexOf("await _writeLock.WaitWithoutBaselineAsync()", StringComparison.Ordinal);
        var legacyGuard = paste.IndexOf("!OwnerCurrent() || !CommandWriteCurrent(snapshot, revision) || !TargetsCurrent()", StringComparison.Ordinal);
        var legacyDispatch = paste.IndexOf("SqlServerDatabase.SaveNumericPasteAtomic", StringComparison.Ordinal);
        Assert.True(gate > scopedDispatch && gate < legacyGuard && legacyGuard < legacyDispatch);
        Assert.Contains("connection, contractId, field, edits, revision, baseline", paste);
        Assert.Contains("MainWindow.Undo?.Forget(contractId)", paste);
    }
}
