using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class EmptyKpFolderCaptureDiagnosticTests
{
    [Theory]
    [InlineData(true,"но SQL отклонил адресный план")]
    [InlineData(false,"нет подходящего индекса")]
    [InlineData(null,"не удалось подтвердить")]
    public void ReadOnlyStatusDistinguishesReviewedMissingAndUnobservable(bool? ready,string expected)
    {
        var message=SqlEmptyKpFolderIndex.Describe(@"SQLHOST\DEMO","GmcSmetaPilot_Demo",ready);
        Assert.Contains(@"SQLHOST\DEMO",message);
        Assert.Contains("GmcSmetaPilot_Demo",message);
        Assert.Contains("Создание КП не начиналось",message);
        Assert.Contains(expected,message);
        Assert.Contains("--empty-kp-folder-status",message);
        Assert.DoesNotContain("--prepare",message);
    }

    [Theory]
    [InlineData("Data Source=host;Password=secret","Demo")]
    [InlineData("SQLHOST","db\nPassword=secret")]
    [InlineData(null,"Demo")]
    public void NeverExposesUnverifiedTargetLabelsOrClaimsAMissingIndex(string? host,string db)
    {
        var message=SqlEmptyKpFolderIndex.Describe(host,db,false);
        Assert.DoesNotContain("secret",message);
        Assert.DoesNotContain("Сервер:",message);
        Assert.DoesNotContain("нет подходящего индекса",message);
    }

    [Fact]
    public void StatusUsesInstallerKeyShapeAndIsOnlyReachedBeforeWriteAdmission()
    {
        var status=SqlEmptyKpFolderIndex.StatusSql;
        var probe=SqlEmptyKpFolderIndex.ProbeSql;
        Assert.Contains(probe["SELECT CASE WHEN ".Length..^" THEN 1 ELSE 0 END;".Length],status);
        Assert.Contains("HAS_PERMS_BY_NAME",status);
        Assert.DoesNotContain("CREATE ",status);
        var shell=AppResourceSource.ReadSource("MainWindow.EmptyKp.cs");
        int capture=shell.IndexOf("await SqlEmptyKpCreateCommand.CaptureAsync",StringComparison.Ordinal);
        int check=shell.IndexOf("await capture.DescribeAsync(",StringComparison.Ordinal);
        int form=shell.IndexOf("new ContractDialog(basis.Name",StringComparison.Ordinal);
        int admission=shell.IndexOf("_emptyKpPending = pending;",StringComparison.Ordinal);
        Assert.True(capture>=0 && capture<check && check<form && form<admission);
        Assert.Contains("_emptyKpPending is null && Current() && ReferenceEquals(displayed,ScopedShellCursor)",shell[capture..check]);
        Assert.Contains("if (SameVisit()) ReportEmptyKp(diagnostic);",shell[check..form]);
        Assert.Single(shell.Split("await capture.DescribeAsync(",StringSplitOptions.None).Skip(1));
    }
}
