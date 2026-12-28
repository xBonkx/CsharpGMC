using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public sealed partial class SqlServerPeopleAccess
{
    // Order issuance uses an owned Snapshot read and local CAS expectations.
    // No global revision, no legacy AppLock and no Bump in this route.
    internal static string OrderStateDigest(string kind, params string?[] values)
    {
        var text = new StringBuilder(kind);
        foreach (var value in values)
        {
            text.Append('|');
            if (value is null) text.Append("-1:");
            else text.Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(value);
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    internal static string OrderPersonDigest(PeoplePerson person) => OrderStateDigest("person",
        person.Id.ToString(CultureInfo.InvariantCulture), person.Fio, person.Post,
        person.FioGen, person.PostGen, person.Active ? "1" : "0");

    internal static string OrderCompanyDigest(AccessCompany company) => OrderStateDigest("company",
        company.Id.ToString(CultureInfo.InvariantCulture), company.Name, company.Address,
        company.InnKpp, company.SignerPost, company.SignerName);

    internal static string OrderSiteDigest(AccessSite site) => OrderStateDigest("site",
        site.Id.ToString(CultureInfo.InvariantCulture), site.Name, site.Address, site.SiteFull,
        site.WorkTitle, site.Folder, site.Customer, site.ContractNumber, site.ContractDate,
        site.LegalAgreementRequired ? "1" : "0",
        site.AgreementId?.ToString(CultureInfo.InvariantCulture), 
        site.AgreementCompanyId?.ToString(CultureInfo.InvariantCulture));

    private static string OrderSiteSql(bool lockRows) => """
        SELECT o.id,o.name,o.address,o.site_full,o.work_title,o.folder,
        COALESCE(NULLIF(o.cust_org,N''),o.customer),
        ISNULL((SELECT TOP(1) c.number FROM dbo.contracts c {{hint}}
            WHERE c.object_id=o.id AND c.kind IN (N'main',N'dop',N'kp')
            ORDER BY CASE c.kind WHEN N'main' THEN 0 WHEN N'dop' THEN 1 ELSE 2 END,c.id),N''),
        ISNULL((SELECT TOP(1) c.date FROM dbo.contracts c {{hint}}
            WHERE c.object_id=o.id AND c.kind IN (N'main',N'dop',N'kp')
            ORDER BY CASE c.kind WHEN N'main' THEN 0 WHEN N'dop' THEN 1 ELSE 2 END,c.id),N'')
        FROM dbo.objects o {{objectHint}} WHERE o.id=@id
        """.Replace("{{hint}}", lockRows ? "WITH (UPDLOCK,HOLDLOCK)" : "", StringComparison.Ordinal)
        .Replace("{{objectHint}}", lockRows ? "WITH (UPDLOCK,HOLDLOCK)" : "", StringComparison.Ordinal);

    // Exact same projection and agreement resolution as OrderSite, but inside
    // a caller-owned S-01 Snapshot or a guarded write transaction.
    internal static AccessSite ReadOrderSiteTx(SqlConnection conn, SqlTransaction tx, long objectId, long? documentId,
        bool lockRows, CancellationToken token, bool accessList = false)
    {
        // Access lists remain object-scoped (legacy Site projection), not
        // order-specific agreement documents. Never reopen an archived object.
        if (accessList && documentId is not null) throw new ArgumentException("Access list has object ownership.");
        using var cmd = Command(conn, tx, OrderSiteSql(lockRows) + (accessList ? " AND o.archived=0" : ""), ("@id", objectId));
        if (lockRows) cmd.CommandTimeout = 30;
        using var registration = SqlReadCancellation.Register(cmd, token);
        AccessSite site;
        using (var r = SqlReadCancellation.ExecuteReader(cmd, token))
        {
            var found = r.Read();
            token.ThrowIfCancellationRequested();
            if (!found) throw new InvalidOperationException("Объект не найден.");
            site = new AccessSite(Convert.ToInt64(r.GetValue(0)), r.GetString(1), r.GetString(2), r.GetString(3),
                r.GetString(4), r.GetString(5), r.GetString(6), r.GetString(7), r.GetString(8));
            if (r.Read()) throw new InvalidDataException("Неоднозначная запись объекта.");
        }
        if (accessList || !SqlServerAgreements.Enabled(conn, tx, token)) return site;
        var hint = lockRows ? "WITH (UPDLOCK,HOLDLOCK)" : "";
        using var agreements = Command(conn, tx, $"""
            SELECT a.id,a.number,a.agreement_date,a.company_id,a.customer_full,a.cust_org
            FROM dbo.agreements a {hint}
            WHERE a.object_id=@object AND a.archived=0
              AND (@document IS NULL OR EXISTS(
                  SELECT 1 FROM dbo.contracts c {hint}
                  WHERE c.id=@document AND c.object_id=a.object_id
                    AND c.agreement_id=a.id AND c.kind IN(N'main',N'dop')))
            ORDER BY a.id
            """, ("@object", objectId), ("@document", documentId is long id ? id : DBNull.Value));
        using var aRegistration = SqlReadCancellation.Register(agreements, token);
        var choices = new List<OrderAgreementPolicy.Agreement>();
        using (var r = SqlReadCancellation.ExecuteReader(agreements, token))
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                string S(int i) => r.IsDBNull(i) ? "" :
                    Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture) ?? "";
                choices.Add(new OrderAgreementPolicy.Agreement(
                    Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture), S(1),
                    r.IsDBNull(2) ? "" : Convert.ToDateTime(r.GetValue(2), CultureInfo.InvariantCulture)
                        .ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
                    r.IsDBNull(3) ? null : Convert.ToInt64(r.GetValue(3), CultureInfo.InvariantCulture),
                    S(4), S(5)));
                if (choices.Count == 2) break; // Enough to prove ambiguity.
            }
        token.ThrowIfCancellationRequested();
        return OrderAgreementPolicy.Resolve(site, choices);
    }

    internal static string ReadOrderDocumentStateTx(SqlConnection conn, SqlTransaction tx, long objectId, long? documentId,
        bool lockRows, CancellationToken token)
    {
        if (documentId is not long id) return "none";
        var hint = lockRows ? "WITH (UPDLOCK,HOLDLOCK)" : "";
        using var cmd = Command(conn, tx, $"""
            SELECT c.id,c.object_id,c.kind,c.number,c.date,c.agreement_id,c.stage_of
            FROM dbo.contracts c {hint} WHERE c.id=@id
            """, ("@id", id));
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        var found = r.Read();
        token.ThrowIfCancellationRequested();
        if (!found) throw new SqlWriteDependencyException("Документ для приказа не найден.");
        if (Convert.ToInt64(r.GetValue(1), CultureInfo.InvariantCulture) != objectId)
            throw new SqlWriteDependencyException("Документ относится к другому объекту.");
        var values = new string?[7];
        for (var i = 0; i < values.Length; i++) values[i] = r.IsDBNull(i) ? null :
            Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture);
        if (r.Read()) throw new InvalidDataException("Неоднозначная запись документа.");
        return OrderStateDigest("document", values);
    }

    internal static IReadOnlyList<AccessCompany> ReadOrderCompaniesTx(SqlConnection conn, SqlTransaction tx,
        CancellationToken token)
    {
        using var cmd = Command(conn, tx,
            "SELECT id,name,address,inn_kpp,signer_post,signer_name FROM dbo.companies ORDER BY [order],id");
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        var list = new List<AccessCompany>();
        while (r.Read())
        {
            token.ThrowIfCancellationRequested();
            list.Add(new AccessCompany(Convert.ToInt64(r.GetValue(0)), r.GetString(1), r.GetString(2),
                r.GetString(3), r.GetString(4), r.GetString(5)));
        }
        token.ThrowIfCancellationRequested();
        return list;
    }

    internal static IReadOnlyList<AccessHistory> ReadOrderHistoryTx(SqlConnection conn, SqlTransaction tx,
        long objectId, CancellationToken token)
    {
        using var cmd = Command(conn, tx, """
            SELECT a.id,a.object_id,a.kind,a.created_at,a.[file],a.[user],a.[data]
            FROM dbo.access_lists a INNER JOIN dbo.objects o ON o.id=a.object_id
            WHERE a.object_id=@oid AND a.kind=N'order' ORDER BY a.id DESC
            """, ("@oid", objectId));
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        var list = new List<AccessHistory>();
        while (r.Read())
        {
            token.ThrowIfCancellationRequested();
            list.Add(new AccessHistory(Convert.ToInt64(r.GetValue(0)), Convert.ToInt64(r.GetValue(1)), r.GetString(2),
                r.GetDateTime(3), r.GetString(4), r.GetString(5), r.GetString(6)));
        }
        token.ThrowIfCancellationRequested();
        return list;
    }

    internal static string ReadOrderPersonStateForUpdate(SqlConnection conn, SqlTransaction tx, long personId,
        CancellationToken token)
    {
        using var cmd = Command(conn, tx, """
            SELECT fio,post,fio_gen,post_gen,active FROM dbo.people WITH (UPDLOCK,HOLDLOCK) WHERE id=@id
            """, ("@id", personId));
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        if (!r.Read()) throw new SqlWriteDependencyException("Ответственное лицо изменено или удалено. Откройте окно заново.");
        var state = OrderStateDigest("person", personId.ToString(CultureInfo.InvariantCulture), r.GetString(0), r.GetString(1),
            r.GetString(2), r.GetString(3), SqlFlag.Read(r, 4) ? "1" : "0");
        if (r.Read()) throw new SqlWriteDependencyException("Ответственное лицо изменено или удалено. Откройте окно заново.");
        token.ThrowIfCancellationRequested();
        return state;
    }

    internal static string ReadOrderCompanyStateForUpdate(SqlConnection conn, SqlTransaction tx, long companyId,
        CancellationToken token) => OrderCompanyDigest(ReadOrderCompanyForUpdate(conn, tx, companyId, token));

    internal static AccessCompany ReadOrderCompanyForUpdate(SqlConnection conn, SqlTransaction tx, long companyId,
        CancellationToken token)
    {
        using var cmd = Command(conn, tx, """
            SELECT name,address,inn_kpp,signer_post,signer_name FROM dbo.companies WITH (UPDLOCK,HOLDLOCK) WHERE id=@id
            """, ("@id", companyId));
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        if (!r.Read()) throw new SqlWriteDependencyException("Организация изменена или удалена. Откройте окно заново.");
        var state = new AccessCompany(companyId, r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4));
        if (r.Read()) throw new SqlWriteDependencyException("Организация изменена или удалена. Откройте окно заново.");
        token.ThrowIfCancellationRequested();
        return state;
    }
}
