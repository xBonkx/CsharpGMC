using System.Collections.Generic;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private readonly EstimateSparseReadbackTracker _sparseReadback = new();

    // Only confirmed single-cell writes enter the sparse tracker.
    private void NoteSparseCellWrite(long positionId, string field) =>
        _sparseReadback.Note(positionId, EstimateReader.IsSparseReadbackSafe(field));

    private void InvalidateSparseReadback() => _sparseReadback.Invalidate();

    private List<long>? TakeSparseEligibleEdits() => _sparseReadback.Drain();

    private bool AnySparseEditsSinceDrain() => _sparseReadback.HasChanges;
}
