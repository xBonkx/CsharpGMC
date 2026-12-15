using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class KsRequisitesAdmissionSourceTests
{
    [Fact]
    public void RetainedRequisitesChecksItsActualDatabaseBeforeLegacyRevision()
    {
        const string relative = "src/GmcSmeta.Core/Db/SqlServerKsRequisites.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var read = source.IndexOf("public static (Values Data, string Revision) ReadSnapshot", StringComparison.Ordinal);
        Assert.True(read >= 0);
        var start = source.IndexOf("public static (DateTime? Start, string Revision) ReadCreationStartSnapshot", read, StringComparison.Ordinal);
        Assert.True(start > read);
        var snapshot = source[read..start];
        Assert.Equal(2, snapshot.Split("SqlWriteClientAdmission.ReadLegacyRevision(conn, token)", StringSplitOptions.None).Length - 1);
        Assert.DoesNotContain("SqlReadCancellation.Revision(conn, token)", snapshot);
        Assert.DoesNotContain("RequireLegacyWorkspace(conn, token)", snapshot);
        var creation = source[start..source.IndexOf("internal static DateTime? ReadCreationStart", start, StringComparison.Ordinal)];
        Assert.Equal(3, creation.Split("SqlWriteClientAdmission.ReadLegacyRevision(conn)", StringSplitOptions.None).Length - 1);
        Assert.DoesNotContain("SqlServerDatabase.Revision(conn)", creation);
        var save = source.IndexOf("public static SqlServerDatabase.SaveResult Save(", StringComparison.Ordinal);
        Assert.True(save >= 0);
        var begin = source.IndexOf("BeginTransaction(IsolationLevel.Serializable)", save, StringComparison.Ordinal);
        var legacyLock = source.IndexOf("SqlServerDatabase.LockRevision(conn, tx)", save, StringComparison.Ordinal);
        Assert.True(begin > save && legacyLock > begin);
        Assert.DoesNotContain("SqlWriteClientAdmission.ProtocolFootprintSql, conn, tx", source);
        var dialog = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "KsRequisitesWindow.xaml.cs"));
        Assert.Contains("LegacyAdmissionCurrent => _legacyAdmission?.Invoke() ?? true", dialog);
        Assert.Contains("if (_closed || !IsLoaded || !LegacyAdmissionCurrent) return;", dialog);
        var saveUi = dialog.IndexOf("private async void Save_Click", StringComparison.Ordinal);
        var liveGuard = dialog.IndexOf("if (!LegacyAdmissionCurrent)", saveUi, StringComparison.Ordinal);
        var dispatch = dialog.IndexOf("SqlServerKsRequisites.Save(", saveUi, StringComparison.Ordinal);
        Assert.True(saveUi >= 0 && liveGuard > saveUi && dispatch > liveGuard);
        Assert.Contains("RequisitesFields.IsEnabled = SaveButton.IsEnabled = false;", dialog[liveGuard..dispatch]);
        Assert.Contains("RequisitesFields.IsEnabled = LegacyAdmissionCurrent && !string.IsNullOrWhiteSpace(_revision);", dialog);
        Assert.Contains("SqlWriteClientAdmission.LockLegacyRevision(conn, tx)",
            File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerPositions.cs")));
    }

    [Fact]
    public void OnlyProvenLegacyMetadataPassesRequisitesAdmissionPolicy()
    {
        SqlWriteClientAdmission.RequireLegacyFootprint(0);
        Assert.Throws<InvalidOperationException>(() => SqlWriteClientAdmission.RequireLegacyFootprint(1));
        Assert.Throws<InvalidOperationException>(() => SqlWriteClientAdmission.RequireLegacyFootprint(-1));
        Assert.Throws<InvalidOperationException>(() => SqlWriteClientAdmission.RequireLegacyFootprint(DBNull.Value));
    }
}
