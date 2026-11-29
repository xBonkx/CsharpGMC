using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class AgreementDocumentProjectionTests
{
    private static DataTable Fixture()
    {
        var table = new DataTable();
        // Matches the exact common 22-column values projection plus c.object_id.
        for (var i = 0; i < 23; i++)
            table.Columns.Add("C" + i, i is 0 or 3 or 22 ? typeof(long) :
                i is 2 or 5 or 21 ? typeof(DateTime) : typeof(string));
        return table;
    }

    [Fact]
    public void LinkedRowKeepsEveryLegalAndConstructionField()
    {
        using var table = Fixture();
        table.Rows.Add(101L, "Д-77", new DateTime(2026, 3, 5), 7L, "Работы",
            new DateTime(2027, 1, 2), "Адрес заказчика", "Подрядчик", "Директор", "Подписант",
            "Полное имя заказчика", "Стройка", "Полная стройка", "Заказчик", "Должность", "ФИО",
            "Роль", "Вторая сторона", "Должность 2", "ФИО 2", "Монтаж", new DateTime(2026, 4, 6), 10L);
        using var reader = table.CreateDataReader();
        var result = SqlServerAgreements.ReadDocumentAgreementRow(reader, default)!;
        Assert.Equal(101L, result.Id);
        Assert.Equal(10L, result.ObjectId);
        Assert.Equal("Д-77", result.Number);
        Assert.Equal("05.03.2026", result.Date);
        Assert.Equal(7L, result.CompanyId);
        Assert.Equal("Работы", result.Subject);
        Assert.Equal("02.01.2027", result.WorksEnd);
        Assert.Equal("Адрес заказчика", result.CustomerAddress);
        Assert.Equal("Подрядчик", result.ContractorFull);
        Assert.Equal("Директор", result.ContractorPosition);
        Assert.Equal("Подписант", result.ContractorName);
        Assert.Equal(new SqlServerKsRequisites.Values(10L, "Стройка", "Полное имя заказчика", "Полная стройка",
            "Заказчик", "Должность", "ФИО", "Роль", "Вторая сторона", "Должность 2", "ФИО 2",
            "Монтаж", "06.04.2026", ""), result.Print);
    }

    [Fact]
    public void EmptyLinkDiffersFromMissingDocumentAndDuplicateIsRejected()
    {
        using var table = Fixture();
        using (var missing = table.CreateDataReader())
            Assert.Throws<InvalidOperationException>(() => SqlServerAgreements.ReadDocumentAgreementRow(missing, default));
        var row = table.NewRow();
        row[22] = 10L;
        table.Rows.Add(row);
        using (var unlinked = table.CreateDataReader())
            Assert.Null(SqlServerAgreements.ReadDocumentAgreementRow(unlinked, default));
        table.Rows.Add((object[])row.ItemArray.Clone());
        using var duplicate = table.CreateDataReader();
        Assert.Throws<InvalidOperationException>(() => SqlServerAgreements.ReadDocumentAgreementRow(duplicate, default));
    }

    [Fact]
    public void NullableLegalFieldsAndCancellationKeepPreviousSemantics()
    {
        using var table = Fixture();
        var row = table.NewRow();
        row[0] = 101L; row[22] = 10L;
        table.Rows.Add(row);
        using (var reader = table.CreateDataReader())
        {
            var result = SqlServerAgreements.ReadDocumentAgreementRow(reader, default)!;
            Assert.Null(result.CompanyId);
            Assert.Equal("", result.Date);
            Assert.Equal("", result.Print.WorksStart);
            Assert.Equal("", result.Print.CustomerFull);
        }
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        using var other = table.CreateDataReader();
        Assert.Throws<OperationCanceledException>(() => SqlServerAgreements.ReadDocumentAgreementRow(other, cancelled.Token));
    }

    [Fact]
    public void SqlUsesExactActiveSameObjectIdentityNotNumberOrFirstCard()
    {
        var sql = SqlServerAgreements.DocumentAgreementReadSql;
        Assert.Contains("LEFT JOIN dbo.objects o ON o.id=c.object_id", sql);
        Assert.Contains("LEFT JOIN dbo.agreements a ON a.id=c.agreement_id AND a.object_id=o.id AND a.archived=0", sql);
        Assert.EndsWith("WHERE c.id=@id", sql);
        Assert.DoesNotContain("SELECT *", sql);
        Assert.DoesNotContain("TOP", sql);
    }
}
