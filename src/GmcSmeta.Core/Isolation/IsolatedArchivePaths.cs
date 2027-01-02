namespace GmcSmeta.Core.Isolation;

/// <summary>Isolated archive traversal. Never descend into a redirected directory.</summary>
public static class IsolatedArchivePaths
{
    public static IEnumerable<string> EnumerateProfileFiles(string path) => IsolatedProfile.Active
        ? EnumerateUnredirectedFiles(IsolatedProfile.ProfileRoot, path)
        : Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories);

    public static IEnumerable<string> EnumerateUnredirectedFiles(string root, string path)
    {
        var pending = new Stack<string>();
        pending.Push(IsolatedProfile.RequireUnredirectedProfilePath(root, path));
        while (pending.TryPop(out var folder))
        {
            IsolatedProfile.RequireUnredirectedProfilePath(root, folder);
            foreach (var entry in Directory.EnumerateFileSystemEntries(folder))
            {
                var safe = IsolatedProfile.RequireUnredirectedProfilePath(root, entry);
                if ((File.GetAttributes(safe) & FileAttributes.Directory) != 0)
                    pending.Push(safe);
                else
                    yield return safe;
            }
        }
    }

    public static string CreateTemporaryDirectory(string prefix)
    {
        if (IsolatedProfile.Active)
            IsolatedProfile.ProfilePath(Path.GetTempPath());
        return IsolatedProfile.ProfilePath(Directory.CreateTempSubdirectory(prefix).FullName);
    }

    public static void DeleteProfileTree(string path)
    {
        if (IsolatedProfile.Active)
        {
            // Validate every directory and file before any recursive deletion.
            foreach (var _ in EnumerateProfileFiles(path)) { }
            IsolatedProfile.ProfilePath(path);
        }
        Directory.Delete(path, true);
    }
}
