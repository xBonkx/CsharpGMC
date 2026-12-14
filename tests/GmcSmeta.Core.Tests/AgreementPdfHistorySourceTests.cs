namespace GmcSmeta.Core.Tests;

public sealed class AgreementPdfHistorySourceTests
{
    private static string ReadSource(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName,"GmcSmeta.slnx"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(dir!.FullName,relative));
    }

    [Fact]
    public void HistoryReadAndSelectedOpenStayWithinSameLegalObjectAndRevision()
    {
        var sql = ReadSource("src/GmcSmeta.Core/Db/SqlServerAgreementFiles.cs");
        Assert.Contains("a.id=@id AND a.object_id=@object AND a.archived=0 AND o.archived=0",sql);
        Assert.Contains("AND f.role=N'signed_contract' AND f.signed=1 AND (@file IS NULL OR f.id=@file)",sql);
        Assert.Contains("AgreementPdfIntegrity.Verify(path,hash);",sql);
        Assert.Contains("before != SqlServerDatabase.Revision(conn)",sql);
        var card = ReadSource("src/GmcSmeta.Core/Db/SqlServerWorkspace.AgreementCard.cs");
        Assert.Contains("ReadSigned(conn, objectId, selected.Id)",card);
        Assert.Contains("SignedLegalFiles = signedFiles",card);
        var ui = ReadSource("src/GmcSmeta.App/AgreementCardView.Legal.cs");
        Assert.Contains("AgreementPdfVersionDialog.Choose",ui);
        Assert.Contains("VerifySelected(_connection",ui);
        Assert.Contains("selected is null || !IsLoaded || !ReferenceEquals(snapshot, _snapshot)",ui);
    }

    [Fact]
    public void MultipleFileSelectionHasNoImplicitOpenOrWrites()
    {
        var dialog = ReadSource("src/GmcSmeta.App/AgreementPdfVersionDialog.cs");
        Assert.Contains("IsCancel = true",dialog);
        Assert.Contains("IsEnabled = false",dialog);
        Assert.DoesNotContain("SelectedIndex = 0",dialog);
        Assert.DoesNotContain("IsDefault = true",dialog);
        Assert.DoesNotContain("SqlServerDatabase.Open",dialog);
        Assert.DoesNotContain("Process.Start",dialog);
    }

    [Fact]
    public void DemoSignedPdfUsesPrivateAgreementFolder()
    {
        var root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        var first=GmcSmeta.Core.Db.SqlServerAgreementFiles.DemoSignedFolder(root,12);
        Assert.Equal(Path.Combine(root,"workspace","signed-agreements","12"),first);
        Assert.NotEqual(first,GmcSmeta.Core.Db.SqlServerAgreementFiles.DemoSignedFolder(root,13));
        Assert.Throws<ArgumentOutOfRangeException>(()=>
            GmcSmeta.Core.Db.SqlServerAgreementFiles.DemoSignedFolder(root,0));
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void DemoAuxiliaryWritersUseProfileGuardAtPublication()
    {
        var agreement=ReadSource("src/GmcSmeta.Core/Db/SqlServerAgreementFiles.cs");
        Assert.Contains("DemoMode.ProfilePath(path);",agreement);
        Assert.Contains("DemoMode.ProfilePath(destination)",agreement);
        Assert.Contains("DemoSignedFolder(",agreement);
        var registration=agreement[agreement.IndexOf("public static void AddSignedPdf",StringComparison.Ordinal)..]
            .Replace("\r\n","\n");
        Assert.Contains("using(var conn=SqlServerDatabase.Open(connection))",registration);
        Assert.Contains("objectFolder=SqlServerWorkspace.ReadObject(conn,objectId).Folder;\n        }",registration);
        Assert.True(registration.IndexOf("objectFolder=SqlServerWorkspace.ReadObject",StringComparison.Ordinal) <
            registration.IndexOf("input.CopyTo(output);",StringComparison.Ordinal));
        Assert.Contains("using var conn=SqlServerDatabase.Open(connection);\n            using var tx=conn.BeginTransaction",registration);
        Assert.True(registration.IndexOf("input.CopyTo(output);",StringComparison.Ordinal) <
            registration.IndexOf("using var conn=SqlServerDatabase.Open(connection);",StringComparison.Ordinal));
        Assert.True(registration.IndexOf("using var conn=SqlServerDatabase.Open(connection);",StringComparison.Ordinal) <
            registration.IndexOf("catch(Exception error)",StringComparison.Ordinal));
        Assert.Contains("SqlServerWorkspace.CheckRevision(conn,tx,expectedRevision);",registration);
        Assert.Contains("check.Parameters.Add(\"@folder\",SqlDbType.NVarChar,-1).Value=objectFolder;",registration);
        Assert.Contains("commitAttempted=true;\n            tx.Commit();",registration);
        Assert.True(registration.IndexOf("if(commitAttempted)",StringComparison.Ordinal) <
            registration.IndexOf("if(ownedFile)",StringComparison.Ordinal));
        var docx=ReadSource("src/GmcSmeta.App/DocxTemplateParity.cs");
        Assert.Contains("DemoMode.ProfilePath(candidate)",docx);
        var backup=ReadSource("src/GmcSmeta.Core/Db/BackupPilotPackage.cs");
        Assert.Contains("DemoArchivePaths.EnumerateProfileFiles(source)",backup);
        Assert.Contains("DemoMode.ProfilePath(target)",backup);
        Assert.Contains("DemoArchivePaths.DeleteProfileTree(staging)",backup);
    }

}
