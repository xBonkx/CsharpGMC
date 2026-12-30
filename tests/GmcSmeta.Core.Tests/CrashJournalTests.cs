using System.Text.Json;
using GmcSmeta.Core;

namespace GmcSmeta.Core.Tests;

public sealed class CrashJournalTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "gmc-crash-unit-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void ReportKeepsExceptionTypeAndFramesWithoutMessagesSqlOrData()
    {
        var journal = new CrashJournal("1.35.1", _root);
        Exception error;
        try { throw new InvalidOperationException("Password=TOP_SECRET; SELECT qty FROM private", new IOException("other secret")); }
        catch (Exception ex) { error = ex; }
        error.Data["secret"] = "financial input";
        var receipt = journal.Record(CrashOrigin.Dispatcher, error, true);
        Assert.True(receipt.Saved);
        var text = File.ReadAllText(receipt.FilePath!);
        Assert.Contains("InvalidOperationException", text);
        Assert.Contains("IOException", text);
        Assert.Contains(nameof(ReportKeepsExceptionTypeAndFramesWithoutMessagesSqlOrData), text);
        Assert.DoesNotContain("TOP_SECRET", text);
        Assert.DoesNotContain("SELECT qty", text);
        Assert.DoesNotContain("other secret", text);
        Assert.DoesNotContain("financial input", text);
        using var report = JsonDocument.Parse(text);
        Assert.True(report.RootElement.GetProperty("Terminating").GetBoolean());
        Assert.Equal("1.35.1", report.RootElement.GetProperty("Version").GetString());
    }

    [Fact]
    public void HandledKsReadRecordsFixedPhaseWithoutNativeData()
    {
        var journal = new CrashJournal("test", _root);
        Exception error;
        try { throw new ArgumentNullException("PRIVATE_PARAMETER", "PRIVATE_SQL_DATA"); }
        catch (Exception ex) { error = ex; }
        var receipt = journal.Record(CrashOrigin.Ks2ReadCharges, error, terminating: false);
        Assert.True(receipt.Saved);
        var text = File.ReadAllText(receipt.FilePath!);
        using var report = JsonDocument.Parse(text);
        Assert.Equal("Ks2ReadCharges", report.RootElement.GetProperty("Origin").GetString());
        Assert.False(report.RootElement.GetProperty("Terminating").GetBoolean());
        Assert.Contains("ArgumentNullException", text);
        Assert.Contains(nameof(HandledKsReadRecordsFixedPhaseWithoutNativeData), text);
        Assert.DoesNotContain("PRIVATE_PARAMETER", text);
        Assert.DoesNotContain("PRIVATE_SQL_DATA", text);
    }

    [Fact]
    public void DispatcherAndDomainDoNotWriteSameFailureTwice()
    {
        var journal = new CrashJournal("test", _root);
        var error = new Exception("not serialized");
        var dispatcher = journal.Record(CrashOrigin.Dispatcher, error, true);
        var domain = journal.Record(CrashOrigin.AppDomain, error, true);
        Assert.Equal(dispatcher.CorrelationId, domain.CorrelationId);
        Assert.Single(Directory.GetFiles(_root, "crash-*.json"));
    }

    [Fact]
    public void DiskFailureCannotReplaceOriginalFailure()
    {
        Directory.CreateDirectory(_root);
        var blocker = Path.Combine(_root, "file"); File.WriteAllText(blocker, "blocker");
        var result = new CrashJournal("test", Path.Combine(blocker, "child"))
            .Record(CrashOrigin.AppDomain, new IOException("original"), true);
        Assert.False(result.Saved);
        Assert.Null(result.FilePath);
    }

    [Fact]
    public void RetentionOnlyRemovesOwnedCrashFiles()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "keep.txt"), "not a report");
        var journal = new CrashJournal("test", _root);
        for (var i = 0; i < CrashJournal.RetainedReports + 3; i++)
            Assert.True(journal.Record(CrashOrigin.UnobservedTask, new Exception(), false).Saved);
        Assert.Equal(CrashJournal.RetainedReports, Directory.GetFiles(_root, "crash-*.json").Length);
        Assert.True(File.Exists(Path.Combine(_root, "keep.txt")));
    }

    [Fact]
    public void NativeReportCombinesHandledErrorsAndCrashFilesAndSurvivesCorruptEntry()
    {
        var errorFile = Path.Combine(_root, "errors.jsonl");
        var crashes = Path.Combine(_root, "crashes");
        var operation = new ErrorLog(errorFile).Record(ErrorCategory.SqlCommitUnknown);
        var crash = new CrashJournal("test", crashes).Record(CrashOrigin.AppDomain, new ArgumentException(), true);
        File.WriteAllText(Path.Combine(crashes, "crash-corrupt.json"), "not json");
        var report = ErrorJournalReport.Read(errorFile, crashes);
        Assert.Contains(operation.CorrelationId.ToString(), report);
        Assert.Contains(crash.CorrelationId.ToString(), report);
        Assert.Contains("SqlCommitUnknown", report);
        Assert.Contains("ArgumentException", report);
        Assert.Contains("повреждён", report);
    }

    [Fact]
    public void EmptyJournalExplainsThatAnOldCrashCannotBeRecreated() =>
        Assert.Contains("Сохранённых записей пока нет", ErrorJournalReport.Read(Path.Combine(_root, "none"), _root));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
