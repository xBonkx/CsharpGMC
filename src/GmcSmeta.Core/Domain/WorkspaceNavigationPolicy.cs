namespace GmcSmeta.Core.Domain;

/// <summary>Navigation routing and publication decisions, independent of WPF and SQL.</summary>
public static class WorkspaceNavigationPolicy
{
    public static NavigationMode ForDocument(bool archived, string kind) =>
        archived ? NavigationMode.Archive : kind == "kp" ? NavigationMode.Kp : NavigationMode.Contracts;

    public static NavigationMode ForObject(bool archived, NavigationMode current, IEnumerable<string> documentKinds, NavigationMode emptyMode = NavigationMode.Kp)
    {
        if (archived) return NavigationMode.Archive;
        bool any = false, hasKp = false, hasContract = false;
        foreach (var kind in documentKinds)
        {
            any = true;
            hasKp |= kind == "kp";
            hasContract |= kind is "main" or "dop";
        }
        if (!any) return emptyMode == NavigationMode.Contracts ? NavigationMode.Contracts : NavigationMode.Kp;
        return current == NavigationMode.Kp && hasKp ? NavigationMode.Kp
            : current == NavigationMode.Contracts && hasContract ? NavigationMode.Contracts
            : hasKp ? NavigationMode.Kp : NavigationMode.Contracts;
    }

    // A renderer can briefly report a destination before the old editor
    // permits leaving. Only the exact blocked selection may be restored.
    internal readonly record struct TreeSelectionOwner(long SelectionVersion, long Visit, long DataGeneration,
        NavigationMode Mode, int? DocumentId, object? Page, object? Node, string? Nonce, string? Connection)
    {
        internal bool Matches(TreeSelectionOwner current) =>
            SelectionVersion == current.SelectionVersion && Visit == current.Visit &&
            DataGeneration == current.DataGeneration && Mode == current.Mode && DocumentId == current.DocumentId &&
            ReferenceEquals(Page, current.Page) && ReferenceEquals(Node, current.Node) &&
            Nonce == current.Nonce && Connection == current.Connection;
    }

    public static bool CanPublishData(long capturedGeneration, long currentGeneration,
        string capturedConnection, string? currentConnection, bool closed) =>
        !closed && capturedGeneration == currentGeneration &&
        string.Equals(capturedConnection, currentConnection, StringComparison.Ordinal);

    public static bool CanContinueCommand(long capturedNavigation, long currentNavigation,
        string capturedConnection, string? currentConnection, bool closed, bool ready) =>
        ready && CanPublishData(capturedNavigation, currentNavigation, capturedConnection, currentConnection, closed);

    public static bool CanReplaceCachedEstimate(bool canTransfer, bool unsettledWrites, bool readingOrWriting) =>
        canTransfer && !unsettledWrites && !readingOrWriting;
}
