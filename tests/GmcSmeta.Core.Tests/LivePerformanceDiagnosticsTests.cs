using GmcSmeta.Core;

namespace GmcSmeta.Core.Tests;

[CollectionDefinition("Live performance diagnostics process", DisableParallelization = true)]
public sealed class LivePerformanceDiagnosticsCollection { }

[Collection("Live performance diagnostics process")]
public sealed class LivePerformanceDiagnosticsTests
{
    [Fact]
    public async Task SwitchesImmediatelyAndDoesNotCarryAnOldTimerIntoTheNewSession()
    {
        Assert.False(StartupTrace.LiveInputEnabled);
        var directory = Path.Combine(Path.GetTempPath(), "gmc-live-diag-test-" + Guid.NewGuid().ToString("N"));
        var first = Path.Combine(directory, "first");
        var second = Path.Combine(directory, "second");
        var sha = new string('a', 40);
        try
        {
            Assert.False(StartupTrace.EnableLiveInput(first, "bad"));
            Assert.False(StartupTrace.LiveInputEnabled);
            Assert.True(StartupTrace.EnableLiveInput(first, sha));
            Assert.True(StartupTrace.LiveInputEnabled);
            StartupTrace.LiveMark("live_ui_first_sample", 42, 12.5);
            StartupTrace.LiveMark("arbitrary sensitive payload", 42);
            var oldTimer = StartupTrace.LiveMeasure("live_ui_old_timer");
            Assert.NotNull(oldTimer);
            await StartupTrace.DisableLiveInput().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(StartupTrace.LiveInputEnabled);
            StartupTrace.LiveMark("live_ui_disabled_sample");
            Assert.True(StartupTrace.EnableLiveInput(second, sha));
            oldTimer!.Dispose();
            StartupTrace.LiveMark("live_ui_second_sample", 43, 7.5);
            await StartupTrace.DisableLiveInput().WaitAsync(TimeSpan.FromSeconds(5));
            var a = File.ReadAllText(Assert.Single(Directory.GetFiles(first, "*.csv")));
            var b = File.ReadAllText(Assert.Single(Directory.GetFiles(second, "*.csv")));
            Assert.Contains("SourceCommit,Sequence,Operation,Phase", a);
            Assert.Contains(",42,live_ui_first_sample,", a);
            Assert.Contains(",43,live_ui_second_sample,", b);
            Assert.Contains(sha, a);
            Assert.Contains(sha, b);
            Assert.DoesNotContain("arbitrary sensitive payload", a + b);
            Assert.DoesNotContain("live_ui_disabled_sample", a + b);
            Assert.DoesNotContain("live_ui_old_timer", a + b);
        }
        finally
        {
            await StartupTrace.DisableLiveInput().WaitAsync(TimeSpan.FromSeconds(5));
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task LocalRetentionDoesNotDeleteOtherFilesOrExternalTestTraces()
    {
        Assert.False(StartupTrace.LiveInputEnabled);
        var directory = Path.Combine(Path.GetTempPath(), "gmc-live-retention-test-" + Guid.NewGuid().ToString("N"));
        var builtin = Path.Combine(directory, "builtin");
        var external = Path.Combine(directory, "external");
        try
        {
            Directory.CreateDirectory(builtin);
            Directory.CreateDirectory(external);
            foreach (var target in new[] { builtin, external })
            {
                for (var i = 0; i < 65; i++)
                    File.WriteAllText(Path.Combine(target, $"input-performance-{Guid.NewGuid():N}-0.csv"), "old");
                File.WriteAllText(Path.Combine(target, "input-performance-user-notes.csv"), "keep");
            }
            var sha = new string('b', 40);
            Assert.True(StartupTrace.EnableLiveInput(builtin, sha, retainRecentFiles: true));
            StartupTrace.LiveMark("live_ui_retention_test");
            await StartupTrace.DisableLiveInput().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(62, Directory.GetFiles(builtin, "*.csv").Length); // 60 old + 1 current + user file.
            Assert.True(File.Exists(Path.Combine(builtin, "input-performance-user-notes.csv")));
            Assert.True(StartupTrace.EnableLiveInput(external, sha));
            StartupTrace.LiveMark("live_ui_retention_test");
            await StartupTrace.DisableLiveInput().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(67, Directory.GetFiles(external, "*.csv").Length);
        }
        finally
        {
            await StartupTrace.DisableLiveInput().WaitAsync(TimeSpan.FromSeconds(5));
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }
}