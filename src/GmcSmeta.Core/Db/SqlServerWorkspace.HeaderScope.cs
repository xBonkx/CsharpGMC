using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerWorkspace
{
    public sealed record ObjectHeaderScope(long ObjectId, string Revision,
        ObjectProperties Properties, IReadOnlyList<ObjectTag> Tags);

    public sealed record ContractHeaderScope(string Revision, ContractInfo Info, DocRow Document,
        IReadOnlyList<ObjectTag> Tags, long? AgreementId, string AnnexNumber);

    public sealed record KpArchiveScope(string Revision, DocRow Document);

    private static void LockHeaderRevision(SqlConnection conn, SqlTransaction tx,
        string expected, string original)
    {
        if (string.IsNullOrWhiteSpace(expected) || expected != original ||
            string.IsNullOrWhiteSpace(SqlServerDatabase.LockRevision(conn, tx)))
            throw new DBConcurrencyException("Нет корректного исходного снимка реквизитов.");
    }

    private static void RequireOriginalTags(SqlConnection conn, SqlTransaction tx,
        string before, string after, IReadOnlyList<ObjectTag> original)
    {
        var current = ObjectTags(conn, before, tx);
        foreach (var key in new[] { before, after }.Distinct(StringComparer.Ordinal))
        {
            var was = original.SingleOrDefault(t => t.Key == key);
            var now = current.SingleOrDefault(t => t.Key == key);
            if (was is null || now is null || was != now)
                throw new DBConcurrencyException("Изменился выбранный тег. Откройте свойства заново.");
        }
    }

    // These are the fields written by the ordinary properties dialog.
    // Other operations have dependencies outside this small scope.
    private static bool IsOrdinaryContractHeaderEdit(ContractHeaderScope original, ContractProperties value)
    {
        var old = original.Info;
        return old.Kind == value.Kind && old.BaseContractId == value.BaseContractId &&
            old.Number == value.Number && old.Date == value.Date && old.CompanyId == value.CompanyId &&
            (value.VatRate is null || (double)value.VatRate.Value == old.VatRate) &&
            (old.Kind != "main" || value.AgreementId == original.AgreementId) &&
            (value.AnnexNumber is null || value.AnnexNumber.Trim() == original.AnnexNumber);
    }

    private static DocRow HeaderMetadata(DocRow row) =>
        row with { Materials = 0m, Smr = 0m, Total = 0m, Positions = 0 };

    private static void RequireOriginalDocumentMetadata(SqlConnection conn, SqlTransaction tx, DocRow original)
    {
        var current = Workspace.ReadDocumentMetadata(conn, original.Id, transaction: tx);
        if (current is null || HeaderMetadata(current) != HeaderMetadata(original))
            throw new DBConcurrencyException("Изменились реквизиты или состояние этого документа. Обновите список.");
    }
}
