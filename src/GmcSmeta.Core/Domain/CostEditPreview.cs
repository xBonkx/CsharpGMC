namespace GmcSmeta.Core.Domain;

/// <summary>One deterministic preview on immutable financial data. The queue
/// can reuse it when its confirmed input is the identical object. Weak
/// references avoid retaining a full document per buffered edit. A different
/// authoritative snapshot (even value-equal) always runs the original transform.
/// This cache is Dispatcher-owned; it is not evidence of a SQL commit.</summary>
public sealed class CostEditPreview<T> where T : class
{
    private readonly Func<T, T> _project;
    private readonly WeakReference<T> _input;
    private readonly WeakReference<T> _output;

    public CostEditPreview(Func<T, T> project, T input, out T output)
    {
        _project = project;
        output = project(input);
        _input = new(input);
        _output = new(output);
    }

    // Replay only the still-pending local edits, in existing FIFO order,
    // on the accepted readback. This is display preparation, not a writer.
    public static T ApplyPending<TEdit>(T confirmed, IEnumerable<TEdit> pending,
        Func<TEdit, CostEditPreview<T>> preview)
    {
        foreach (var edit in pending) confirmed = preview(edit).Apply(confirmed);
        return confirmed;
    }

    public T Apply(T input) =>
        _input.TryGetTarget(out var original) && ReferenceEquals(original, input) &&
        _output.TryGetTarget(out var projected) ? projected : _project(input);
}
