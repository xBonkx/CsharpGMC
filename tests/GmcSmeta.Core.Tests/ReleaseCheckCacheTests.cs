using GmcSmeta.Launcher;

namespace GmcSmeta.Core.Tests;

public sealed class ReleaseCheckCacheTests
{
    private static readonly ReleaseCheckKey Key = new("owner/repo", "1.2.3", "fx",
        "app.exe", "2026-11-28", "1.2.3", "fx", false);

    [Theory]
    [InlineData("\"abc\"", true)]
    [InlineData("W/\"abc\"", true)]
    [InlineData("*", false)]
    [InlineData("not-an-etag", false)]
    [InlineData(null, false)]
    public void OnlySpecificValidEtagsAreSent(string? value, bool expected)
        => Assert.Equal(expected, ReleaseCheckCache.ParseETag(value) is not null);

    [Fact]
    public void CacheIsScopedToExactInstallationAndPolicy()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var now = DateTimeOffset.UtcNow.AddSeconds(-1);
            ReleaseCheckCache.Save(path, Key, "W/\"revision\"", now);
            var state = ReleaseCheckCache.Load(path, Key);
            Assert.NotNull(state);
            Assert.Equal("W/\"revision\"", state!.ETag);
            Assert.Equal(now, state.CheckedUtc);
            Assert.Null(ReleaseCheckCache.Load(path, Key with { Repository = "other/repo" }));
            Assert.Null(ReleaseCheckCache.Load(path, Key with { Version = "2.0.0" }));
            Assert.Null(ReleaseCheckCache.Load(path, Key with { Flavor = "sc" }));
            Assert.Null(ReleaseCheckCache.Load(path, Key with { Exe = "other.exe" }));
            Assert.Null(ReleaseCheckCache.Load(path, Key with { InstalledUtc = "later" }));
            Assert.Null(ReleaseCheckCache.Load(path, Key with { LauncherVersion = "1.0.0" }));
            Assert.Null(ReleaseCheckCache.Load(path, Key with { PreferredFlavor = "sc" }));
            Assert.Null(ReleaseCheckCache.Load(path, Key with { NoSelfUpdate = true }));
            ReleaseCheckCache.Save(path, Key, "*", now);
            Assert.Null(ReleaseCheckCache.Load(path, Key)!.ETag);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void CorruptOversizedAndFutureCacheAreIgnored()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            Assert.Null(ReleaseCheckCache.Load(path, Key));
            File.WriteAllText(path, "{broken");
            Assert.Null(ReleaseCheckCache.Load(path, Key));
            File.WriteAllText(path, new string('x', 17000));
            Assert.Null(ReleaseCheckCache.Load(path, Key));
            ReleaseCheckCache.Save(path, Key, null, DateTimeOffset.UtcNow.AddHours(1));
            Assert.Null(ReleaseCheckCache.Load(path, Key));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void UnwritableCacheIsNotAnUpdateFailure()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString(), "release.json");
        ReleaseCheckCache.Save(path, Key, null, DateTimeOffset.UtcNow);
        Assert.Null(ReleaseCheckCache.Load(path, Key));
    }

    [Fact]
    public void ConcurrentLauncherUpdateDoesNotFailOrdinaryStartup()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "tools/launcher/GmcSmeta.Launcher/Program.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        var program = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var lockStart = program.IndexOf("using var immediateLock", StringComparison.Ordinal);
        var lockEnd = program.IndexOf("// A detached updater is never responsible", StringComparison.Ordinal);
        Assert.True(lockStart >= 0 && lockEnd > lockStart);
        var contention = program[lockStart..lockEnd];
        Assert.Contains("if (immediateLock is null && options.BackgroundUpdate) return;", contention);
        Assert.Contains("LauncherUpdateLock.TryAcquire(TimeSpan.FromMinutes(2))", contention);
        Assert.Contains("installed = InstalledApp.Load(paths);", contention);
        Assert.Contains("if (!options.UpdateOnly && installed is not null)", contention);
        Assert.Contains("installed.Launch", contention);
        Assert.Contains("if (immediateLock is null && waitedLock is null)", contention);
        Assert.DoesNotContain("throw new", contention);
        Assert.DoesNotContain("Повторите --update-only позже", program);
        Assert.True(contention.IndexOf("installed = InstalledApp.Load(paths);", StringComparison.Ordinal) <
            contention.IndexOf("installed.Launch", StringComparison.Ordinal));
    }

    [Fact]
    public void EveryWorkerRevalidatesWithConditionalGetAndDoesNotSkipFreshCache()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "tools/launcher/GmcSmeta.Launcher/";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative, "Program.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var program = File.ReadAllText(Path.Combine(root!.FullName, relative, "Program.cs"));
        var http = File.ReadAllText(Path.Combine(root.FullName, relative, "GitHubReleases.cs"));
        Assert.Contains("options.BackgroundUpdate && installed is not null", program);
        Assert.Contains("TryGetLatest(cached?.ETag", program);
        Assert.Contains("if (launcherReady && installed is not null)", program);
        Assert.DoesNotContain("cached?.IsFresh", program);
        Assert.DoesNotContain("launcher_release_check_ttl_hit", program);
        Assert.True(program.IndexOf("installed.Launch", StringComparison.Ordinal) <
            program.IndexOf("TryGetLatest(cached?.ETag", StringComparison.Ordinal));
        var metadata = File.ReadAllText(Path.Combine(root.FullName, relative, "GitHubReleaseMetadata.cs"));
        Assert.Contains("GitHubReleaseMetadata.TryGetLatest(_http, _repository, CreateRequest", http);
        Assert.Contains("request.Headers.IfNoneMatch.Add(conditional)", metadata);
        Assert.Contains("HttpStatusCode.NotModified", metadata);
        Assert.Contains("headerTimeout.CancelAfter(TimeSpan.FromSeconds(30))", http);
        Assert.Contains("if (conditional is null) throw", metadata);
    }
}
