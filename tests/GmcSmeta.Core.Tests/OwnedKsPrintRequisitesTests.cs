using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class OwnedKsPrintRequisitesTests
{
    [Fact]
    public void ReadOnlyPrintWindowUsesCompleteSameSnapshotAndHasNoLegacyFallback()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.Core/Db/SqlServerKsRequisites.cs"));
        const string signature = "internal static Task<(Values Data, SqlWriteFeedCursor Cursor)> ReadOwnedSnapshotAsync(";
        Assert.Contains(signature, source);
        var index = source.IndexOf(signature, StringComparison.Ordinal);
        var read = source[index..source.IndexOf("public static (DateTime? Start", index, StringComparison.Ordinal)];
        Assert.Contains("RunOwnedSchema32Async", read);
        Assert.Contains("CaptureSchema32ReadCursor(conn, tx, ct, floor)", read);
        Assert.Contains("Read(conn, contractId, ct, tx, (expectedObjectId, expectedAgreementId))", read);
        Assert.DoesNotContain("ReadLegacyRevision", read);
        Assert.DoesNotContain("Save(", read);
    }

    private static SqlServerKsRequisites.Values Print(long owner, string customer, string sitePart) =>
        new(owner, "Название объекта", customer, "Стройка", "Организация", "", "Подписант",
            "", "", "", "", "Вид работ", "12.12.2026", sitePart);

    [Fact]
    public void OwnLegalSignersKeepTheExactSelectedAnnexSitePart()
    {
        var currentAnnex = Print(8, "Устаревший заказчик объекта", "Паркинг");
        var right = new SqlServerAgreements.Values(13, 8, "", "", null, "", "", "", "", "", "",
            Print(8, "Заказчик юридического договора", ""));
        var displayed = SqlServerKsRequisites.ResolvePrintValues(currentAnnex, right, (8, 13));
        Assert.Equal("Заказчик юридического договора", displayed.CustomerFull);
        Assert.Equal("Паркинг", displayed.SitePart);
        Assert.Same(currentAnnex, SqlServerKsRequisites.ResolvePrintValues(currentAnnex, null, null));
        Assert.Throws<SqlWriteDependencyException>(() => SqlServerKsRequisites.ResolvePrintValues(currentAnnex, null, (8, 13)));
        Assert.Throws<SqlWriteDependencyException>(() => SqlServerKsRequisites.ResolvePrintValues(currentAnnex, right with { Id = 14 }, (8, 13)));
        Assert.Throws<SqlWriteDependencyException>(() => SqlServerKsRequisites.ResolvePrintValues(currentAnnex, right with { ObjectId = 9 }, (8, 13)));
        Assert.Throws<SqlWriteDependencyException>(() => SqlServerKsRequisites.ResolvePrintValues(currentAnnex with { ObjectId = 9 }, right, (8, 13)));
    }

    [Fact]
    public void InvalidOwnerOrIncompleteFloorIsRejectedBeforeOpeningSql()
    {
        var epoch = Guid.NewGuid();
        var complete = new SqlWriteFeedCursor(epoch, 10, 1, 21);
        var partial = new SqlWriteFeedCursor(epoch, 10, 1, 21, 12, 11, Guid.NewGuid());
        Assert.Throws<SqlWriteDependencyException>(() => { _ = SqlServerKsRequisites.ReadOwnedSnapshotAsync("", "", 15, 8, 13, partial); });
        Assert.Throws<SqlWriteDependencyException>(() => { _ = SqlServerKsRequisites.ReadOwnedSnapshotAsync("", "", 15, 0, 13, complete); });
        Assert.Throws<SqlWriteDependencyException>(() => { _ = SqlServerKsRequisites.ReadOwnedSnapshotAsync("", "", 15, 8, 0, complete); });
        Assert.Throws<SqlWriteDependencyException>(() => { _ = SqlServerKsRequisites.ReadOwnedSnapshotAsync("", "", 0, 8, 13, complete); });
    }
}
