namespace GmcSmeta.Core.Domain;

/// <summary>Confirmed cell IDs for one sparse readback. Structural writes invalidate the batch;
/// the caller retains ownership of revision checking and full readback.</summary>
public sealed class EstimateSparseReadbackTracker
{
    private readonly object _sync = new();
    private readonly List<long> _ids = new();
    private bool _ineligible;

    public void Note(long positionId, bool safeField)
    {
        lock (_sync)
        {
            if (!safeField || positionId is < 1 or > int.MaxValue)
            {
                _ids.Clear();
                _ineligible = true;
            }
            else _ids.Add(positionId);
        }
    }

    public void Invalidate()
    {
        lock (_sync)
        {
            _ids.Clear();
            _ineligible = true;
        }
    }

    public List<long>? Drain()
    {
        lock (_sync)
        {
            if (_ineligible)
            {
                _ineligible = false;
                _ids.Clear();
                return null;
            }
            if (_ids.Count == 0) return null;
            var ids = new List<long>(_ids);
            _ids.Clear();
            return ids;
        }
    }

    public bool HasChanges
    {
        get { lock (_sync) return _ineligible || _ids.Count > 0; }
    }
}
