namespace GmcSmeta.Core;

/// <summary>Publish complete export data from a uniquely owned sibling file.
/// The destination is never opened for writing by the renderer.</summary>
public static class ExportFilePublication
{
    // Separate preparation from publication so UI callers can verify their
    // document context after rendering, without holding the output in memory.
    public static PreparedExport Stage(string path, Action<Stream> render) =>
        StageCore(path, render, Isolation.IsolatedProfile.Active
            ? new IsolatedExportScope(Isolation.IsolatedProfile.ProfileRoot, Isolation.IsolatedProfile.ProtectedExportRoots)
            : null);

    // Explicit profile argument also supports filesystem-only regression tests.
    public static PreparedExport StageForIsolatedProfile(string profileRoot, string path, Action<Stream> render,
        params string[] protectedDataRoots)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileRoot);
        Isolation.IsolatedWindowsPaths.Validate(profileRoot);
        return StageCore(path, render, new IsolatedExportScope(Path.GetFullPath(profileRoot), protectedDataRoots));
    }

    internal sealed class IsolatedExportScope
    {
        internal string ProfileRoot { get; }
        private readonly string[] _protectedRoots;

        internal IsolatedExportScope(string profileRoot, IEnumerable<string> protectedRoots)
        {
            ProfileRoot = profileRoot;
            _protectedRoots = protectedRoots.Select(root =>
            {
                if (!Path.IsPathFullyQualified(root))
                    throw new ArgumentException("Protected data root must be absolute.", nameof(protectedRoots));
                return Path.GetFullPath(root);
            }).ToArray();
        }

        internal bool Owns(string path) => Isolation.IsolatedProfile.IsWithin(ProfileRoot, path);

        internal void RejectProtectedExternalPath(string path)
        {
            if (!Owns(path) && _protectedRoots.Any(root => Isolation.IsolatedProfile.IsWithin(root, path)))
                throw new InvalidOperationException("Тестовая выгрузка запрещена в рабочий профиль или другой тестовый профиль.");
        }
    }

    private static PreparedExport StageCore(string path, Action<Stream> render, IsolatedExportScope? scope)
    {
        ArgumentNullException.ThrowIfNull(render);
        if (scope is not null) Isolation.IsolatedWindowsPaths.Validate(path);
        var destination = Path.GetFullPath(path);
        if (scope is not null)
        {
            ValidateIsolatedPath(scope, destination);
            if (!scope.Owns(destination) && File.Exists(destination))
                throw new IOException("Тестовая выгрузка не может заменять существующий файл вне тестового профиля.");
        }
        var directory = Path.GetDirectoryName(destination)
            ?? throw new ArgumentException("Не указана папка выгрузки.", nameof(path));
        var temporary = Path.Combine(directory, ".gmc-export-" + Guid.NewGuid().ToString("N") +
            Path.GetExtension(destination));
        if (scope is not null) ValidateIsolatedPath(scope, temporary);
        bool owned = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew,
                FileAccess.ReadWrite, FileShare.None))
            {
                owned = true;
                render(stream);
                if (stream.Length == 0)
                    throw new InvalidDataException("Сформирован пустой файл выгрузки.");
                stream.Flush(flushToDisk: true);
            }
            return new PreparedExport(temporary, destination, scope);
        }
        catch
        {
            if (owned) DeleteOwned(temporary, scope);
            throw;
        }
    }

    public static void Write(string path, Action<Stream> render)
    {
        using var prepared = Stage(path, render);
        prepared.Publish();
    }

    public static void WriteBytes(string path, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        Write(path, stream => stream.Write(bytes));
    }

    private static void ValidateIsolatedPath(IsolatedExportScope scope, string path)
    {
        // No new file (including a temporary render) may be created in the
        // original application data roots or in a different isolated profile.
        scope.RejectProtectedExternalPath(path);
        // Explicit outside destinations are allowed only on local, unredirected
        // paths. The immediate parent is a containment root for the same guard,
        // which also checks every existing ancestor.
        if (scope.Owns(path))
            Isolation.IsolatedProfile.RequireUnredirectedProfilePath(scope.ProfileRoot, path);
        else
        {
            if (path.StartsWith(@"\\", StringComparison.Ordinal) ||
                path.StartsWith("//", StringComparison.Ordinal) ||
                (OperatingSystem.IsWindows() && path[Path.GetPathRoot(path)!.Length..].Contains(':')))
                throw new InvalidOperationException("Тестовая выгрузка разрешена только в локальный файл.");
            var parent = Path.GetDirectoryName(path)
                ?? throw new InvalidOperationException("Не указана папка тестовой выгрузки.");
            // The profile guard uses a separator boundary, so normalize the
            // volume-root case separately by checking the candidate itself.
            var containmentRoot = Path.GetPathRoot(parent) == parent ? path : parent;
            Isolation.IsolatedProfile.RequireUnredirectedProfilePath(containmentRoot, path);
        }
    }

    private static void DeleteOwned(string temporary, IsolatedExportScope? scope)
    {
        try
        {
            if (scope is not null) ValidateIsolatedPath(scope, temporary);
            File.Delete(temporary);
        }
        catch { /* Preserve the original rendering or publication error. */ }
    }

    // Single-owner, sequential use: Stage, then Publish or Dispose. After a
    // successful move Dispose cannot remove the published destination.
    public sealed class PreparedExport : IDisposable, IAsyncDisposable
    {
        private string? _temporary;
        private readonly string _destination;
        private readonly IsolatedExportScope? _scope;

        internal PreparedExport(string temporary, string destination, IsolatedExportScope? scope)
        {
            _temporary = temporary;
            _destination = destination;
            _scope = scope;
        }

        public void Publish() => Publish(overwrite: true);

        // The caller starts this on the Dispatcher that owns the staged
        // snapshot. Resume on the same context after the authoritative
        // read; no await or worker hop is allowed after the final guards.
        internal async Task<bool> PublishIfProvenAsync<TProof>(Func<bool> isCurrent,
            Func<CancellationToken, Task<TProof>> prove, Func<TProof, bool> proofIsCurrent,
            CancellationToken token = default, bool overwrite = true, Action? onPublished = null)
        {
            if (token.IsCancellationRequested || !isCurrent()) return false;
            var proof = await prove(token);
            if (token.IsCancellationRequested || !isCurrent() || !proofIsCurrent(proof)) return false;
            Publish(overwrite);
            onPublished?.Invoke(); // Keep any owner handoff on the same Dispatcher turn as the rename.
            return true;
        }

        public void Publish(bool overwrite)
        {
            var temporary = _temporary ?? throw new ObjectDisposedException(nameof(PreparedExport));
            if (_scope is not null)
            {
                ValidateIsolatedPath(_scope, temporary);
                ValidateIsolatedPath(_scope, _destination);
                // Even if a file appears after Stage, Move must not overwrite
                // an external document. This is enforced by the filesystem.
                overwrite = overwrite && _scope.Owns(_destination);
            }
            File.Move(temporary, _destination, overwrite: overwrite);
            _temporary = null;
        }

        // A refused export can still own a temporary file on a slow share.
        public ValueTask DisposeAsync() => _temporary is null ? default : new(Task.Run(Dispose));

        public void Dispose()
        {
            if (_temporary is not { } temporary) return;
            _temporary = null;
            DeleteOwned(temporary, _scope);
        }
    }
}
