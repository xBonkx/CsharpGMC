using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Data.SqlClient;

/// <summary>Provider event durations; never stores SQL text, parameters or connection strings.</summary>
internal sealed class F61NetworkSqlTrace : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
{
    private readonly string _application;
    private readonly Func<string> _phase;
    private readonly object _captureGate = new();
    private readonly ConcurrentDictionary<Guid, (long Start, string Phase, string Kind)> _pending = new();
    private readonly ConcurrentBag<IDisposable> _listeners = new();
    private readonly IDisposable _all;
    internal sealed record Sample(string Phase,string Kind,long StartedTimestamp,long FinishedTimestamp,
        double Ms,bool Failed,int Thread);
    internal readonly ConcurrentBag<Sample> Samples = new();
    internal F61NetworkSqlTrace(string application, Func<string> phase)
    { _application = application; _phase = phase; _all = DiagnosticListener.AllListeners.Subscribe(this); }
    public void OnNext(DiagnosticListener listener)
    {
        if (listener.Name.Contains("SqlClient", StringComparison.Ordinal))
            _listeners.Add(listener.Subscribe(this, name => name.Contains("WriteCommand", StringComparison.Ordinal) || name.Contains("WriteTransactionCommit", StringComparison.Ordinal)));
    }
    public void OnNext(KeyValuePair<string, object?> item)
    {
        var data = item.Value;
        if (data is null) return;
        object? Property(string name) => data.GetType().GetProperty(name)?.GetValue(data);
        if (Property("OperationId") is not Guid id) return;
        if (item.Key.EndsWith("Before", StringComparison.Ordinal))
        {
            var command = Property("Command") as SqlCommand;
            var connection = command?.Connection ?? Property("Connection") as SqlConnection;
            if (connection is null || new SqlConnectionStringBuilder(connection.ConnectionString).InitialCatalog != _application) return;
            lock (_captureGate)
                _pending[id] = (Stopwatch.GetTimestamp(), _phase(), command is null ? "commit" : "command");
        }
        else if (item.Key.EndsWith("After",StringComparison.Ordinal) || item.Key.EndsWith("Error",StringComparison.Ordinal))
        {
            lock (_captureGate)
            {
                if (_pending.TryRemove(id,out var before))
                    Samples.Add(new(before.Phase,before.Kind,before.Start,Stopwatch.GetTimestamp(),
                        Stopwatch.GetElapsedTime(before.Start).TotalMilliseconds,
                        item.Key.EndsWith("Error",StringComparison.Ordinal),Environment.CurrentManagedThreadId));
            }
        }
    }

    internal (Sample[] Completed,string[] UnfinishedPhases) CaptureEvidence()
    {
        lock (_captureGate)
            return (Samples.ToArray(),_pending.Values.Select(x=>x.Phase).ToArray());
    }
    public void OnError(Exception error) { }
    public void OnCompleted() { }
    public void Dispose() { _all.Dispose(); foreach (var l in _listeners) l.Dispose(); }
}
