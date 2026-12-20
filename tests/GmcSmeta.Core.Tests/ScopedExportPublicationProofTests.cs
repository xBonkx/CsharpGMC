using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedExportPublicationProofTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task SupersededVisitOrProofDuringAuthoritativeReadKeepsExistingDestination(bool viewChanges, bool proofChanges)
    {
        var directory = Directory.CreateTempSubdirectory("gmc-proof-export-");
        try
        {
            var path = Path.Combine(directory.FullName, "report.xlsx");
            File.WriteAllText(path, "original");
            using (var stage = ExportFilePublication.Stage(path, stream => stream.WriteByte(42)))
            {
                var pendingProof = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                var visit = 1;
                var currentFloor = 3;
                var result = stage.PublishIfProvenAsync(() => visit == 1, _ => pendingProof.Task,
                    proved => proved >= currentFloor);
                Assert.False(result.IsCompleted);
                if (viewChanges) visit++;
                if (proofChanges) currentFloor++;
                pendingProof.SetResult(3);
                Assert.False(await result);
                Assert.Equal("original", File.ReadAllText(path));
            }
            Assert.Empty(directory.GetFiles(".gmc-export-*"));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task CurrentProofNeverOverwritesWhenCallerProhibitsReplacement()
    {
        var directory = Directory.CreateTempSubdirectory("gmc-proof-export-");
        try
        {
            var path = Path.Combine(directory.FullName, "report.xlsx");
            using (var stage = ExportFilePublication.Stage(path, stream => stream.WriteByte(42)))
            {
                var pendingProof = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                var result = stage.PublishIfProvenAsync(() => true, _ => pendingProof.Task, proved => proved == 3,
                    overwrite: false);
                File.WriteAllText(path, "new destination from another writer");
                pendingProof.SetResult(3);
                await Assert.ThrowsAsync<IOException>(() => result);
                Assert.Equal("new destination from another writer", File.ReadAllText(path));
            }
            Assert.Empty(directory.GetFiles(".gmc-export-*"));
        }
        finally { directory.Delete(recursive: true); }
    }
}
