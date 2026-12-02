namespace GmcSmeta.Core.Db;

/// <summary>Read-only checks on the same legal print snapshot used by KS-2/KS-3.
/// Optional DS and a wholly absent second signatory are never required.</summary>
public static class KsExportRequisitesAudit
{
    public static IReadOnlyList<string> Missing(SqlServerKsPrintData.Package package)
    {
        var r = package.Requisites;
        var missing = new List<string>();
        void Require(string value, string label)
        {
            if (string.IsNullOrWhiteSpace(value)) missing.Add(label);
        }

        Require(r.CustomerFull, "Заказчик: полное наименование и адрес");
        Require(r.CustomerOrganization, "Заказчик: организация подписанта");
        Require(r.CustomerPosition, "Заказчик: должность подписанта");
        Require(r.CustomerName, "Заказчик: ФИО подписанта");
        if (string.IsNullOrWhiteSpace(r.SiteFull))
            Require(r.ObjectName, "Стройка / объект");
        if (new[] { r.SecondRole, r.SecondOrganization, r.SecondPosition, r.SecondName }
            .Any(s => !string.IsNullOrWhiteSpace(s)))
        {
            Require(r.SecondRole, "Второй подписант: роль");
            Require(r.SecondOrganization, "Второй подписант: организация");
            Require(r.SecondPosition, "Второй подписант: должность");
            Require(r.SecondName, "Второй подписант: ФИО");
        }

        foreach (var legal in package.Report.Acts.Select(a => a.ContractId).Distinct()
            .Select(id => KsLegalRequisites.ForDocument(package, id)).DistinctBy(a => a.SourceId))
        {
            Require(legal.Number, "Основной договор: номер");
            Require(legal.Date, "Основной договор: дата");
            var co = legal.Contractor;
            if (string.IsNullOrWhiteSpace(co.LegalName))
                Require(co.CompanyName, "Подрядчик: организация");
            Require(co.SignerPosition, "Подрядчик: должность подписанта");
            Require(co.SignerName, "Подрядчик: ФИО подписанта");
        }
        return missing.Distinct().ToArray();
    }
}
