namespace GmcSmeta.Core.Domain;

/// <summary>Startup command parsing and ownership of a connection until its read succeeds.</summary>
public static class WorkspaceStartupPolicy
{
    public readonly record struct Intent(int DocumentId, string? LinkPath);

    // Keep the existing first --open and first .gmcs precedence. The shell
    // opens the document first and then the portable link, if both are present.
    public static Intent ParseIntent(string[] arguments)
    {
        var at = Array.IndexOf(arguments, "--open");
        var id = at >= 0 && at + 1 < arguments.Length &&
            int.TryParse(arguments[at + 1], out var parsed) ? parsed : 0;
        var link = arguments.FirstOrDefault(a => a.EndsWith(".gmcs", StringComparison.OrdinalIgnoreCase));
        return new(id, link);
    }

    // The successful read transfers responsibility to its caller. Exceptions
    // (including cancellation) must dispose the unpublished connection once.
    public static T ReadOwned<T>(IDisposable resource, Func<T> read)
    {
        try { return read(); }
        catch
        {
            resource.Dispose();
            throw;
        }
    }
}
