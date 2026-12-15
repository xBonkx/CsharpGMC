using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerWorkspace
{
    // Called only inside the writer transaction holding meta.rev and the
    // active object lock. Compare the fields the card can actually overwrite,
    // not unrelated estimate rows, acts, or other legal cards.
    private static void RequireAgreementCardScope(SqlConnection conn, SqlTransaction tx,
        int objectId, string expectedRevision, AgreementCardSnapshot original,
        ObjectProperties proposed, SqlServerAgreements.Values? legal)
    {
        const string changed = "Изменились реквизиты этой карточки. Сверьте свои правки с актуальными данными.";
        if (original.RequiresLegalSelection || original.Print.ObjectId != objectId ||
            original.Revision != expectedRevision || original.LegalEnabled != SqlServerAgreements.Enabled(conn, tx) ||
            original.LegalEnabled != (legal is not null) ||
            (original.SelectedLegal?.Id ?? 0) != (legal?.Id ?? 0) ||
            (original.SelectedLegal is { } selected && selected.ObjectId != objectId))
            throw new DBConcurrencyException(changed);

        if (ReadObject(conn, objectId, tx) != original.Properties)
            throw new DBConcurrencyException(changed);
        var shared = SqlServerKsRequisites.ReadShared(conn, objectId, tx);
        // Existing legal-card writes update only site_full on the shared print
        // row; object-level signatories belong to a separate fallback scope.
        if (legal is null ? shared != original.Print : shared.SiteFull != original.Print.SiteFull)
            throw new DBConcurrencyException(changed);

        var tags = ObjectTags(conn, original.Properties.Form, tx);
        foreach (var key in new[] { original.Properties.Form, proposed.Form }.Distinct(StringComparer.Ordinal))
        {
            var was = original.Tags.SingleOrDefault(t => t.Key == key);
            var now = tags.SingleOrDefault(t => t.Key == key);
            if (was is null || now is null || was != now)
                throw new DBConcurrencyException("Изменился выбранный тег карточки. Откройте реквизиты заново.");
        }

        if (legal is null) return;
        if (legal.Id != 0)
        {
            if (SqlServerAgreements.ReadEnabled(conn, objectId, tx)
                .SingleOrDefault(a => a.Id == legal.Id) != original.SelectedLegal)
                throw new DBConcurrencyException(changed);
            RequireSameAgreementDocuments(original.Documents, ReadAgreementDocumentLinks(conn, objectId, legal.Id, original.Documents.Count, tx));
        }

        // Signatory defaults are populated from the displayed company list.
        // Compare only the old and newly selected company, not other companies.
        var companies = SqlServerAgreements.Companies(conn, tx);
        foreach (var id in new[] { original.SelectedLegal?.CompanyId, legal.CompanyId }.OfType<long>().Distinct())
        {
            var was = original.LegalCompanies.SingleOrDefault(c => c.Id == id);
            var now = companies.SingleOrDefault(c => c.Id == id);
            if (was is null || now is null || was != now)
                throw new DBConcurrencyException("Изменились реквизиты выбранной организации. Откройте карточку заново.");
        }
    }

    internal static void RequireSameAgreementDocuments(IReadOnlyCollection<AgreementCardDocument> displayed,
        IReadOnlySet<(long Id, string Kind, int? BaseContractId, int? StageOf)> current)
    {
        if (current.Count != displayed.Count || !current.SetEquals(displayed.Select(d =>
            ((long)d.Document.Id, d.Document.Kind, d.Document.BaseContractId, d.Document.StageOf))))
            throw new DBConcurrencyException("Состав документов юридической карточки изменился. Откройте карточку заново.");
    }
}
