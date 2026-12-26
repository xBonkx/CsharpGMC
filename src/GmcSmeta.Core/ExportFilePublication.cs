namespace GmcSmeta.Core;

/// <summary>Publish complete export data from a uniquely owned sibling file.
/// The destination is never opened for writing by the renderer.</summary>
public static class ExportFilePublication
{
    // Separate preparation from publication so UI callers can verify their
    // document context after rendering, without holding the output in memory.
    public static PreparedExport Stage(string path, Action<Stream> render) =>
        StageCore(path, render, Demo.DemoMode.Active
            ? new DemoExportScope(Demo.DemoMode.ProfileRoot, Demo.DemoMode.ProtectedExportRoots)
            : null);

    // Explicit profile argument also supports filesystem-only regression tests.
    public static PreparedExport StageForDemoProfile(string profileRoot, string path, Action<Stream> render,
        params string[] protectedDataRoots)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileRoot);
        Demo.DemoWindowsPaths.Validate(profileRoot);
        return StageCore(path, render, new DemoExportScope(Path.GetFullPath(profileRoot), protectedDataRoots));
    }

    internal sealed class DemoExportScope
    {
        internal string ProfileRoot { get; }
        private readonly string[] _protectedRoots;

        internal DemoExportScope(string profileRoot, IEnumerable<string> protectedRoots)
        {
            ProfileRoot = profileRoot;
            _protectedRoots = protectedRoots.Select(root =>
            {
                if (!Path.IsPathFullyQualified(root))
                    throw new ArgumentException("Protected data root must be absolute.", nameof(protectedRoots));
                return Path.GetFullPath(root);
            }).ToArray();
        }

        internal bool Owns(string path) => Demo.DemoMode.IsWithin(ProfileRoot, path);

        internal void RejectProtectedExternalPath(string path)
        {
            if (!Owns(path) && _protectedRoots.Any(root => Demo.DemoMode.IsWithin(root, path)))
                throw new InvalidOperationException("Тестовая выгрузка запрещена в рабочий профиль или другой тестовый профиль.");
        }
    }

    private static PreparedExport StageCore(string path, Action<Stream> render, DemoExportScope? demoScope)
    {
        ArgumentNullException.ThrowIfNull(render);
        if (demoScope is not null) Demo.DemoWindowsPaths.Validate(path);
        var destination = Path.GetFullPath(path);
        if (demoScope is not null)
        {
            ValidateDemoPath(demoScope, destination);
            if (!demoScope.Owns(destination) && File.Exists(destination))
                throw new IOException("Тестовая выгрузка не может заменять существующий файл вне тестового профиля.");
        }
        var directory = Path.GetDirectoryName(destination)
            ?? throw new ArgumentException("Не указана папка выгрузки.", nameof(path));
        var temporary = Path.Combine(directory, ".gmc-export-" + Guid.NewGuid().ToString("N") +
            Path.GetExtension(destination));
        if (demoScope is not null) ValidateDemoPath(demoScope, temporary);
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
            return new PreparedExport(temporary, destination, demoScope);
        }
        catch
        {
            if (owned) DeleteOwned(temporary, demoScope);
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

    private static void ValidateDemoPath(DemoExportScope demoScope, string path)
    {
        // No new file (including a temporary render) may be created in the
        // original application data roots or in a different DEMO profile.
        demoScope.RejectProtectedExternalPath(path);
        // Explicit outside destinations are allowed only on local, unredirected
        // paths. The immediate parent is a containment root for the same guard,
        // which also checks every existing ancestor.
        if (demoScope.Owns(path))
            Demo.DemoMode.RequireUnredirectedProfilePath(demoScope.ProfileRoot, path);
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
            Demo.DemoMode.RequireUnredirectedProfilePath(containmentRoot, path);
        }
    }

    private static void DeleteOwned(string temporary, DemoExportScope? demoScope)
    {
        try
        {
            if (demoScope is not null) ValidateDemoPath(demoScope, temporary);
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
        private readonly DemoExportScope? _demoScope;

        internal PreparedExport(string temporary, string destination, DemoExportScope? demoScope)
        {
            _temporary = temporary;
            _destination = destination;
            _demoScope = demoScope;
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
            if (_demoScope is not null)
            {
                ValidateDemoPath(_demoScope, temporary);
                ValidateDemoPath(_demoScope, _destination);
                // Even if a file appears after Stage, Move must not overwrite
                // an external document. This is enforced by the filesystem.
                overwrite = overwrite && _demoScope.Owns(_destination);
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
            DeleteOwned(temporary, _demoScope);
        }
    }
}
