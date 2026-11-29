namespace GmcSmeta.Core;

/// <summary>Publish complete export data from a uniquely owned sibling file.
/// The destination is never opened for writing by the renderer.</summary>
public static class ExportFilePublication
{
    // Separate preparation from publication so UI callers can verify their
    // document context after rendering, without holding the output in memory.
    public static PreparedExport Stage(string path, Action<Stream> render) =>
        StageCore(path, render, Demo.DemoMode.Active ? Demo.DemoMode.ProfileRoot : null);

    // Explicit profile argument also supports filesystem-only regression tests.
    public static PreparedExport StageForDemoProfile(string profileRoot, string path, Action<Stream> render)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileRoot);
        Demo.DemoWindowsPaths.Validate(profileRoot);
        return StageCore(path, render, Path.GetFullPath(profileRoot));
    }

    private static PreparedExport StageCore(string path, Action<Stream> render, string? profileRoot)
    {
        ArgumentNullException.ThrowIfNull(render);
        if (profileRoot is not null) Demo.DemoWindowsPaths.Validate(path);
        var destination = Path.GetFullPath(path);
        if (profileRoot is not null)
        {
            ValidateDemoPath(profileRoot, destination);
            if (!Demo.DemoMode.IsWithin(profileRoot, destination) && File.Exists(destination))
                throw new IOException("Тестовая выгрузка не может заменять существующий файл вне тестового профиля.");
        }
        var directory = Path.GetDirectoryName(destination)
            ?? throw new ArgumentException("Не указана папка выгрузки.", nameof(path));
        var temporary = Path.Combine(directory, ".gmc-export-" + Guid.NewGuid().ToString("N") +
            Path.GetExtension(destination));
        if (profileRoot is not null) ValidateDemoPath(profileRoot, temporary);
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
            return new PreparedExport(temporary, destination, profileRoot);
        }
        catch
        {
            if (owned) DeleteOwned(temporary, profileRoot);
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

    private static void ValidateDemoPath(string profileRoot, string path)
    {
        // Explicit outside destinations are allowed only on local, unredirected
        // paths. The immediate parent is a containment root for the same guard,
        // which also checks every existing ancestor.
        if (Demo.DemoMode.IsWithin(profileRoot, path))
            Demo.DemoMode.RequireUnredirectedProfilePath(profileRoot, path);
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

    private static void DeleteOwned(string temporary, string? profileRoot)
    {
        try
        {
            if (profileRoot is not null) ValidateDemoPath(profileRoot, temporary);
            File.Delete(temporary);
        }
        catch { /* Preserve the original rendering or publication error. */ }
    }

    // Single-owner, sequential use: Stage, then Publish or Dispose. After a
    // successful move Dispose cannot remove the published destination.
    public sealed class PreparedExport : IDisposable
    {
        private string? _temporary;
        private readonly string _destination;
        private readonly string? _profileRoot;

        internal PreparedExport(string temporary, string destination, string? profileRoot)
        {
            _temporary = temporary;
            _destination = destination;
            _profileRoot = profileRoot;
        }

        public void Publish() => Publish(overwrite: true);

        public void Publish(bool overwrite)
        {
            var temporary = _temporary ?? throw new ObjectDisposedException(nameof(PreparedExport));
            if (_profileRoot is not null)
            {
                ValidateDemoPath(_profileRoot, temporary);
                ValidateDemoPath(_profileRoot, _destination);
                // Even if a file appears after Stage, Move must not overwrite
                // an external document. This is enforced by the filesystem.
                overwrite = overwrite && Demo.DemoMode.IsWithin(_profileRoot, _destination);
            }
            File.Move(temporary, _destination, overwrite: overwrite);
            _temporary = null;
        }

        public void Dispose()
        {
            if (_temporary is not { } temporary) return;
            _temporary = null;
            DeleteOwned(temporary, _profileRoot);
        }
    }
}
