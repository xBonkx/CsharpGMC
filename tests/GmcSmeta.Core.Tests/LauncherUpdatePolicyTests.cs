using GmcSmeta.Launcher;

namespace GmcSmeta.Core.Tests;

public sealed class LauncherUpdatePolicyTests
{
    private static readonly string Hash = new('a', 64);
    private static string Manifest(string hash) => LauncherUpdatePolicy.SourceMarker + hash + "\n" + new string('b', 64) + "  GmcSmeta.Launcher.exe\n";

    [Fact] public void NewApplicationWithSameLauncherDoesNotDownloadExe() =>
        Assert.False(LauncherUpdatePolicy.NeedsDownload("1.26.0", Hash, "1.99.0", Manifest(Hash)));
    [Fact] public void ChangedLauncherOrRuntimeBuildDownloadsExe() =>
        Assert.True(LauncherUpdatePolicy.NeedsDownload("1.26.0", Hash, "1.27.0", Manifest(new string('b', 64))));
    [Fact] public void LegacyManifestKeepsVersionBasedUpdate() =>
        Assert.True(LauncherUpdatePolicy.NeedsDownload("1.26.0", Hash, "1.27.0", new string('b', 64) + "  GmcSmeta.Launcher.exe"));
    [Fact] public void LegacyLauncherWithoutStampAcquiresNewLauncher() =>
        Assert.True(LauncherUpdatePolicy.NeedsDownload("1.26.0", null, "1.27.0", Manifest(Hash)));
    [Theory] [InlineData("1.26.0")] [InlineData("1.25.0")] [InlineData("bad")]
    public void SameOlderOrInvalidReleaseNeverReplacesLauncher(string available) =>
        Assert.False(LauncherUpdatePolicy.NeedsDownload("1.26.0", null, available, Manifest(Hash)));
    [Theory] [InlineData(null)] [InlineData("")] [InlineData("bad")]
    public void MissingOrMalformedManifestRetainsLegacyDecision(string? manifest) =>
        Assert.True(LauncherUpdatePolicy.NeedsDownload("1.26.0", Hash, "1.27.0", manifest));
    [Fact] public void DuplicateIdentityIsNotTrusted() =>
        Assert.True(LauncherUpdatePolicy.NeedsDownload("1.26.0", Hash, "1.27.0", Manifest(Hash) + Manifest(Hash)));
    [Fact] public void HexCaseAndWindowsBomDoNotCauseExtraDownload() =>
        Assert.False(LauncherUpdatePolicy.NeedsDownload("1.26.0", Hash.ToUpperInvariant(), "1.27.0", "\uFEFF" + Manifest(Hash).Replace("\n", "\r\n")));
    [Fact] public void NonHexIdentityIsNotTrusted() =>
        Assert.Null(LauncherUpdatePolicy.SourceHash(Manifest(new string('z', 64))));
}
