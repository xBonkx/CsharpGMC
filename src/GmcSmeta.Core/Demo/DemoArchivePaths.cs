namespace GmcSmeta.Core.Demo;

/// <summary>DEMO-only archive traversal. Never descend into a redirected directory.</summary>
public static class DemoArchivePaths
{
    public static IEnumerable<string> EnumerateProfileFiles(string path) => DemoMode.Active
        ? EnumerateUnredirectedFiles(DemoMode.ProfileRoot, path)
        : Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories);

    public static IEnumerable<string> EnumerateUnredirectedFiles(string root, string path)
    {
        var pending = new Stack<string>();
        pending.Push(DemoMode.RequireUnredirectedProfilePath(root, path));
        while (pending.TryPop(out var folder))
        {
            DemoMode.RequireUnredirectedProfilePath(root, folder);
            foreach (var entry in Directory.EnumerateFileSystemEntries(folder))
            {
                var safe = DemoMode.RequireUnredirectedProfilePath(root, entry);
                if ((File.GetAttributes(safe) & FileAttributes.Directory) != 0)
                    pending.Push(safe);
                else
                    yield return safe;
            }
        }
    }

    public static string CreateTemporaryDirectory(string prefix)
    {
        if (DemoMode.Active)
            DemoMode.ProfilePath(Path.GetTempPath());
        return DemoMode.ProfilePath(Directory.CreateTempSubdirectory(prefix).FullName);
    }

    public static void DeleteProfileTree(string path)
    {
        if (DemoMode.Active)
        {
            // Validate every directory and file before any recursive deletion.
            foreach (var _ in EnumerateProfileFiles(path)) { }
            DemoMode.ProfilePath(path);
        }
        Directory.Delete(path, true);
    }
}
