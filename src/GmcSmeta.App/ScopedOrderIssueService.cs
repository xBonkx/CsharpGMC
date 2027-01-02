using System.IO;
using System.IO.Compression;
using System.Text.Json;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>
/// Worker-only S-01 order publication. Reuses the existing DOCX templates,
/// mapping and unique file naming. Files are published before SQL submission.
/// Only files created by this attempt are removed on a pre-SQL failure.
/// </summary>
internal static class ScopedOrderIssueService
{
    internal sealed record Request(long ObjectId, long? DocumentId, AccessSite Site, AccessCompany? Company,
        PeoplePerson Person, DateTime Day, string Number, string OriginalNumber, string Contract,
        string SiteName, string Folder, IReadOnlyList<OrderIssueService.Template> Templates, Guid Operation);

    internal sealed record Generated(IReadOnlyList<string> Files, OrderSnapshot Snapshot, string Payload);

    internal static Generated Generate(Request request)
    {
        var generated = new List<string>();
        try
        {
            GmcSmeta.Core.Isolation.IsolatedProfile.EnsureProfileDirectory(request.Folder);
            var number = request.Number;
            foreach (var choice in request.Templates)
            {
                GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(choice.Path);
                if (!File.Exists(choice.Path))
                    throw new FileNotFoundException("Не найден Word-шаблон.", choice.Path);
                var name = PeopleRules.SafeFileName("Приказ №" +
                    number.Replace('/', '-') + " " + choice.Title);
                var current = PeopleDocuments.UniquePath(request.Folder, name, ".docx");
                var mapping = PeopleDocuments.OrderMapping(request.Site, request.Person, request.Company,
                    request.Day, number, request.Contract, request.SiteName);
                PeopleDocuments.FillDocx(choice.Path, current, mapping);
                generated.Add(current); // only files successfully published by this operation
                using (var docx = ZipFile.OpenRead(GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(current)))
                    if (docx.GetEntry("word/document.xml") is null)
                        throw new InvalidDataException("Word-документ повреждён.");
                number = PeopleRules.NextNumber(number);
            }
            if (generated.Count == 0)
                throw new ArgumentException("Отметьте хотя бы один шаблон приказа.");
            var snapshot = new OrderSnapshot(request.Person.Id, request.Person.Fio,
                generated, request.OriginalNumber, request.Operation)
            {
                DocumentId = request.DocumentId,
                AgreementId = request.Site.AgreementId,
                AgreementCompanyId = request.Site.AgreementCompanyId,
                ContractReference = request.Contract
            };
            return new Generated(generated.ToArray(), snapshot, JsonSerializer.Serialize(snapshot));
        }
        catch
        {
            // SQL registration has not started: clean up only our own published files.
            foreach (var path in generated)
            {
                try { GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(path); if (File.Exists(path)) File.Delete(path); }
                catch { /* preserve original failure */ }
            }
            throw;
        }
    }

    internal static void DeleteOwnedFiles(IEnumerable<string> files)
    {
        foreach (var path in files)
        {
            try { GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(path); if (File.Exists(path)) File.Delete(path); }
            catch { /* files are retained for manual inspection if cleanup failed */ }
        }
    }
}
