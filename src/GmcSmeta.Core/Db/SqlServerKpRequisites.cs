using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Read-only contractual letterhead/signature values for KP printing.
///
/// Separates printable identities from the editable contract/workspace models.
/// </summary>
public static class SqlServerKpRequisites
{
    public sealed record LegalHeading(string Number, string Date, string AnnexNumber);

    public sealed record Values(
        IReadOnlyList<string> CompanyHeader, byte[]? CompanyLogo,
        string CompanyName, string CompanySignerPost, string CompanySignerName,
        string Customer, string CustomerPost, string CustomerName,
        string BaseContractNumber, string BaseContractDate)
    {
        // Preserve the print path's historical unrounded double conversion.
        // EstimateDocument.SmrPercent is intentionally rounded to six places.
        public double? RawSmrPercent { get; init; }
        public LegalHeading? Legal { get; init; }
    }

    public static Values Read(SqlConnection connection, long documentId) =>
        Read(connection, documentId, null, default);

    internal static Values Read(SqlConnection connection, long documentId, SqlTransaction? transaction,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(connection);
        token.ThrowIfCancellationRequested();
        var legalSchema = SqlServerAgreements.Enabled(connection, transaction, token);
        using var cmd = new SqlCommand(
            "SELECT co.name,co.address,co.inn_kpp,co.phone,co.email,co.logo," +
            "co.signer_post,co.signer_name,o.customer_full,o.customer,o.cust_org,o.cust_post," +
            "o.cust_name,base.number,base.[date],c.smr_percent " +
            (legalSchema ? ",c.kind,c.agreement_id,a.id,a.number,a.agreement_date,c.annex_number," +
                "a.contractor_full,a.contractor_post,a.contractor_name,a.customer_full,a.cust_org,a.cust_post,a.cust_name," +
                "c.base_contract_id,base.agreement_id,base.id " : "") +
            "FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id " +
            (legalSchema ? "LEFT JOIN dbo.agreements a ON a.id=c.agreement_id AND a.object_id=c.object_id AND a.archived=0 " +
                "LEFT JOIN dbo.companies co ON co.id=CASE WHEN c.agreement_id IS NULL THEN c.company_id ELSE a.company_id END " :
                "LEFT JOIN dbo.companies co ON co.id=c.company_id ") +
            "LEFT JOIN dbo.contracts base ON base.id=c.base_contract_id " +
            "AND base.object_id=c.object_id AND base.kind=N'main' " +
            "WHERE c.id=@id", connection, transaction);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = documentId;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        if (!r.Read()) throw new InvalidOperationException("Документ больше не существует.");
        string S(int i) => r.IsDBNull(i) ? "" :
            Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture)?.Trim() ?? "";
        var company = S(0);
        var header = new List<string>();
        if (company.Length > 0) header.Add(company);
        header.AddRange(S(1).Split(new[] { '\r', '\n' },
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        for (var i = 2; i <= 4; i++)
            if (S(i).Length > 0) header.Add(S(i));
        var customer = S(8);
        if (customer.Length == 0) customer = S(10);
        if (customer.Length == 0) customer = S(9);
        var legacy = new Values(header, r.IsDBNull(5) ? null : (byte[])r.GetValue(5),
            company, S(6), S(7), customer, S(11), S(12), S(13), S(14))
        {
            RawSmrPercent = r.IsDBNull(15) ? null : Convert.ToDouble(r.GetValue(15), CultureInfo.InvariantCulture)
        };
        if (!legalSchema) return legacy;
        var kind = S(16);
        if (r.IsDBNull(17))
        {
            if (kind is "main" or "dop")
                throw new InvalidOperationException("Для экспорта выберите юридический договор.");
            return legacy;
        }
        if (r.IsDBNull(18))
            throw new InvalidOperationException("Юридический договор не найден, архивирован или относится к другому объекту.");
        if (kind == "dop" && !r.IsDBNull(29) &&
            (r.IsDBNull(31) || r.IsDBNull(30) || SqlInteger.ReadInt64(r, 30) != SqlInteger.ReadInt64(r, 17)))
            throw new InvalidOperationException("Основание ДС относится к другому юридическому договору.");
        var date = r.IsDBNull(20) ? "" :
            r.GetDateTime(20).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        return ApplyLegal(legacy, new LegalHeading(S(19), date, S(21)),
            S(22), S(23), S(24), S(25), S(26), S(27), S(28));
    }

    // The company header/logo already belong to the selected legal company.
    // Do not fill blank legal signatory fields from object or company defaults.
    public static Values ApplyLegal(Values selectedCompany, LegalHeading legal,
        string contractorFull, string contractorPost, string contractorName,
        string customerFull, string customerOrganization, string customerPost, string customerName)
    {
        var contractor = contractorFull.Length > 0 ? contractorFull : selectedCompany.CompanyName;
        var header = selectedCompany.CompanyHeader.ToList();
        if (header.Count == 0 && contractor.Length > 0) header.Add(contractor);
        return selectedCompany with
        {
            CompanyHeader = header, CompanyName = contractor,
            CompanySignerPost = contractorPost, CompanySignerName = contractorName,
            Customer = customerFull.Length > 0 ? customerFull : customerOrganization,
            CustomerPost = customerPost, CustomerName = customerName,
            BaseContractNumber = legal.Number, BaseContractDate = legal.Date, Legal = legal
        };
    }

    public static string PrintTitle(string kind, string number, string date, Values? requisites)
    {
        string Suffix(string n, string d) =>
            (n.Length > 0 ? " № " + n : "") + (d.Length > 0 ? " от " + d + " г." : "");
        if (kind == "kp") return "Коммерческое предложение";
        if (requisites?.Legal is { } legal)
        {
            if (kind == "main")
                return "Приложение" + (legal.AnnexNumber.Length > 0 ? " № " + legal.AnnexNumber : "") +
                    " к Договору подряда" + Suffix(legal.Number, legal.Date);
            if (kind == "dop")
                return "Приложение к Дополнительному соглашению" + Suffix(number, date);
        }
        return (kind switch
        {
            "main" => "Приложение № 1 к Договору подряда",
            "dop" => "Приложение № 1 к Дополнительному соглашению",
            _ => "Коммерческое предложение"
        }) + Suffix(number, date);
    }
}
