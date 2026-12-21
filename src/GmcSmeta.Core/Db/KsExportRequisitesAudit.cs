namespace GmcSmeta.Core.Db;

/// <summary>Read-only checks on the same legal print snapshot used by KS-2/KS-3.
/// Optional DS and a wholly absent second signatory are never required.</summary>
public static class KsExportRequisitesAudit
{
    // A report can include linked documents even when it opens inside one editor.
    // Offer editing only for the exact standalone document and legal card.
    internal static long? OwnedSignerFillObject(IReadOnlyList<SqlServerKsPrintData.Package> packages,
        long documentId, long agreementId, SqlWriteFeedCursor floor)
    {
        if (documentId <= 0 || agreementId <= 0 || floor.IsPartial || packages.Count == 0) return null;
        var first = packages[0];
        var objectId = first.Requisites.ObjectId;
        if (objectId <= 0 || first.ReadCursor is not { IsPartial: false } cursor ||
            !cursor.IsCompletedContinuationOf(floor) ||
            first.ReadKinds?.Contains(SqlKsCustomerSignerCommand.FixtureKind) != true) return null;
        foreach (var package in packages)
        {
            if (!ReferenceEquals(package.ReadCursor, cursor) || !ReferenceEquals(package.ReadKinds, first.ReadKinds) ||
                package.Requisites != first.Requisites || !SameStandaloneSignerOwner(package, documentId, agreementId, objectId))
                return null;
        }
        return HasMissingSigner(first.Requisites) ? objectId : null;
    }

    private static bool SameStandaloneSignerOwner(SqlServerKsPrintData.Package package,
        long documentId, long agreementId, long objectId) =>
        package.Scope.SelectedDocumentId == documentId && package.Scope.LegalAgreementId == agreementId &&
        package.Scope.Documents is [{ Kind: "main", BaseContractId: null } document] &&
        document.Id == documentId && document.ObjectId == objectId &&
        package.Requisites.ObjectId == objectId &&
        package.LegalAgreements.TryGetValue(documentId, out var agreement) && agreement.SourceId == agreementId &&
        package.Scope.Acts.All(a => a.ContractId == documentId && !a.Signed) &&
        package.Report.Acts.Count > 0 && package.Report.Acts.All(a => a.ContractId == documentId && !a.Signed);

    // Re-read the same report, not a different result with the same group
    // label. Corrected requisite values need not still be blank.
    internal static bool CanRefreshOwnedSingleActAfterSignerEdit(SqlServerKsPrintData.Package original,
        SqlServerKsPrintData.Package fresh, SqlWriteFeedCursor editFloor) =>
        !ReferenceEquals(original, fresh) &&
        original.ReadCursor is { } before && editFloor.IsCompletedContinuationOf(before) &&
        fresh.ReadCursor is { } cursor && cursor.IsCompletedContinuationOf(editFloor) && fresh.ReadKinds is not null &&
        original.Report.Key == fresh.Report.Key &&
        original.Report.Acts is [{ Id: > 0, Signed: false } act] &&
        fresh.Report.Acts is [{ Signed: false } next] && next.Id == act.Id &&
        original.Scope.LegalAgreementId is long legal && legal > 0 && original.Requisites.ObjectId > 0 &&
        SameStandaloneSignerOwner(original, act.ContractId, legal, original.Requisites.ObjectId) &&
        SameStandaloneSignerOwner(fresh, act.ContractId, legal, original.Requisites.ObjectId);

    private static bool HasMissingSigner(SqlServerKsRequisites.Values values) =>
        string.IsNullOrWhiteSpace(values.CustomerName) || string.IsNullOrWhiteSpace(values.CustomerPosition) ||
        string.IsNullOrWhiteSpace(values.CustomerOrganization);

    internal static bool CanFillOwnedSigner(SqlKsCustomerSignerCommand.Basis? basis,
        SqlServerKsRequisites.Values shown, SqlServerKsRequisites.Values fresh) =>
        basis is not null && basis.ObjectId == shown.ObjectId && fresh.ObjectId == shown.ObjectId &&
        fresh.CustomerName == shown.CustomerName && fresh.CustomerPosition == shown.CustomerPosition &&
        fresh.CustomerOrganization == shown.CustomerOrganization &&
        (string.IsNullOrWhiteSpace(fresh.CustomerName) ||
            basis.Position is not null && string.IsNullOrWhiteSpace(fresh.CustomerPosition) ||
            basis.Organization is not null && string.IsNullOrWhiteSpace(fresh.CustomerOrganization));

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
