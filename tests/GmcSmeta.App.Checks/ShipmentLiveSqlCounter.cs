using System.Collections.Concurrent;
using System.Diagnostics;
using System.Data.Common;
using Microsoft.Data.SqlClient;

/// <summary>
/// Live shipment acceptance: SQL commands this process sends to one pilot
/// database, attributed to the UI step that issued them and to the production
/// read they belong to. Provider events only; no SQL text, parameters or
/// connection strings are stored.
/// </summary>
internal sealed class ShipmentLiveSqlCounter : IObserver<DiagnosticListener>,
    IObserver<KeyValuePair<string, object?>>, IDisposable
{
    internal sealed record Sample(string Phase, string Read, double Ms, bool Failed, int Thread, long Started);

    private readonly string _database;
    private readonly ConcurrentDictionary<Guid, (long Started, string Phase, string Read)> _pending = new();
    private readonly List<IDisposable> _subscriptions = [];
    private readonly List<Sample> _samples = [];
    private readonly object _gate = new();
    private readonly IDisposable _listeners;
    private string _phase = "idle";

    /// <summary>Every finished command of the run, for the raw evidence file.</summary>
    internal List<Sample> Taken { get; } = [];

    internal ShipmentLiveSqlCounter(string database)
    {
        _database = database;
        _listeners = DiagnosticListener.AllListeners.Subscribe(this);
    }

    /// <summary>UI step that owns every command issued from now on.</summary>
    internal string Phase { set => _phase = value; }

    public void OnNext(DiagnosticListener listener)
    {
        if (!listener.Name.Contains("SqlClient", StringComparison.Ordinal)) return;
        var subscription = listener.Subscribe(this,
            name => name.Contains("WriteCommand", StringComparison.Ordinal));
        lock (_gate) _subscriptions.Add(subscription);
    }

    public void OnNext(KeyValuePair<string, object?> item)
    {
        var data = item.Value;
        if (data is null) return;
        object? Property(string name) => data.GetType().GetProperty(name)?.GetValue(data);
        if (Property("OperationId") is not Guid id) return;
        if (item.Key.EndsWith("Before", StringComparison.Ordinal))
        {
            var command = Property("Command") as DbCommand;
            var connection = command?.Connection ?? Property("Connection") as SqlConnection;
            if (connection is null ||
                !string.Equals(connection.Database, _database, StringComparison.OrdinalIgnoreCase)) return;
            _pending[id] = (Stopwatch.GetTimestamp(), _phase, Read(command?.CommandText));
        }
        else if (_pending.TryRemove(id, out var before))
        {
            var sample = new Sample(before.Phase, before.Read,
                Stopwatch.GetElapsedTime(before.Started).TotalMilliseconds,
                item.Key.EndsWith("Error", StringComparison.Ordinal), Environment.CurrentManagedThreadId, before.Started);
            lock (_gate) _samples.Add(sample);
        }
    }

    public void OnError(Exception error) { }
    public void OnCompleted() { }

    /// <summary>Commands of one step that were sent to the server and have not answered yet.</summary>
    internal int Pending(string phase, string read)
    {
        lock (_gate) return _pending.Count(p => p.Value.Phase == phase && p.Value.Read == read);
    }

    /// <summary>Commands of one step still on the server apart from the guarded open and the revision.</summary>
    internal int PendingOther(string phase)
    {
        lock (_gate) return _pending.Count(p => p.Value.Phase == phase &&
            p.Value.Read is not ("OpenValidate" or "Revision"));
    }

    /// <summary>Finished commands of one step that ended with an error or were cancelled.</summary>
    internal int Failures(string phase)
    {
        lock (_gate) return _samples.Count(s => s.Phase == phase && s.Failed);
    }

    /// <summary>Removes and returns the finished commands of one UI step.</summary>
    internal Sample[] Take(string phase)
    {
        lock (_gate)
        {
            var taken = _samples.Where(s => s.Phase == phase).ToArray();
            _samples.RemoveAll(s => s.Phase == phase);
            Taken.AddRange(taken);
            return taken;
        }
    }

    public void Dispose()
    {
        _listeners.Dispose();
        lock (_gate)
        {
            foreach (var subscription in _subscriptions) subscription.Dispose();
            _subscriptions.Clear();
        }
    }

    // Names follow SqlServerShipments. The guarded open validates the schema
    // before the first read; everything else is one known shipment read.
    private static string Read(string? text)
    {
        if (text is null) return "unknown";
        if (text.Contains("FROM dbo.shipments sh WHERE object_id", StringComparison.Ordinal)) return "ShipmentsOf";
        if (text.Contains("WITH selected_lines", StringComparison.Ordinal)) return "LinesOf";
        if (text.Contains("WITH selected_positions", StringComparison.Ordinal)) return "IssuableRows";
        if (text.Contains("kind IN (N'main',N'dop') ORDER BY id", StringComparison.Ordinal)) return "DocumentsOf";
        if (text.Contains("FROM dbo.objects WHERE id=@id", StringComparison.Ordinal)) return "CanWriteObject";
        if (text.Contains("SELECT id,name FROM dbo.objects WHERE archived=0", StringComparison.Ordinal)) return "DirectorRows";
        if (text.Contains("N'rev'", StringComparison.Ordinal)) return "Revision";
        if (text.Contains("N'schema_version'", StringComparison.Ordinal)) return "OpenValidate";
        return "other";
    }
}
