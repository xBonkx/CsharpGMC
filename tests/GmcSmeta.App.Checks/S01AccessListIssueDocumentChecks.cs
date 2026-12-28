using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using ClosedXML.Excel;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// Real XLSX publication/parsing using the exact typed plan, offline only.
// This does not claim WPF/SQL native issue acceptance.
internal static class S01AccessListIssueDocumentChecks
{
    private static void Need(bool condition, string why)
    {
        if (!condition) throw new InvalidOperationException("S01_ACCESS_XLSX: " + why);
    }

    internal static int Run()
    {
        var root = Directory.CreateTempSubdirectory("gmc-list-xlsx-");
        try
        {
            var cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 20, 1, 7);
            var site = new AccessSite(7, "Тестовый объект", "Адрес", "Стройка", "Работа", root.FullName, "Заказчик", "№1", "01.02.2026");
            var basis = new SqlAccessListIssueCommand.Snapshot(cursor, site,
                [new(11, "Тестовый Первый", "Монтажник", "1.2.1980", "", "", "", true, 1),
                 new(12, "Тестовый Второй", "Инженер", "проверить", "", "", "", false, 2)],
                [new(21, "Тестовая машина", "А123ВВ125", "", true, 1)],
                [new(31, "ООО Тест", "Адрес", "ИНН", "Директор", "Тестовый Подписант")], true);
            var plan = SqlAccessListIssueCommand.Prepare(basis, [12, 11], [21], 31, "  Тестовый текст  ", Guid.NewGuid());
            var path = Path.Combine(root.FullName, "list.xlsx");
            var foreign = Path.Combine(root.FullName, "foreign.xlsx"); File.WriteAllText(foreign, "foreign");
            var proof = PeopleDocuments.ExportAccessList(path, plan);
            Need(ReferenceEquals(proof.Plan, plan) && proof.Path == path && proof.Length == new FileInfo(path).Length &&
                proof.Sha256 == Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), "real published bytes and plan");
            using (var workbook = new XLWorkbook(path))
            {
                var sheet = workbook.Worksheet("Список");
                Need(sheet.Cell(3, 1).GetString() == "Тест" && sheet.Cell(4, 1).GetString() == plan.Document.Requisites &&
                    sheet.Cell(6, 1).GetString() == "   " + plan.Document.Intro.Trim(), "same company/requisites/intro");
                Need(sheet.Cell(10, 2).GetString() == plan.Document.People[0].Fio &&
                    sheet.Cell(10, 3).GetString() == plan.Document.People[0].Post &&
                    sheet.Cell(10, 4).GetString() == plan.Document.People[0].Birth &&
                    sheet.Cell(11, 2).GetString() == plan.Document.People[1].Fio &&
                    sheet.Cell(11, 3).GetString() == plan.Document.People[1].Post &&
                    sheet.Cell(11, 4).GetDateTime() == new DateTime(1980, 2, 1), "ordered printed people and native date");
                Need(sheet.Cell(14, 2).GetString() == plan.Document.Cars[0].Model &&
                    sheet.Cell(14, 4).GetString() == plan.Document.Cars[0].Plate &&
                    sheet.Cell(18, 1).GetString() == plan.Document.Signer, "printed car and signature");
            }
            var refused = false;
            try { _ = PeopleDocuments.ExportAccessList(foreign, plan); } catch (IOException) { refused = true; }
            Need(refused && File.ReadAllText(foreign) == "foreign", "existing foreign file remains exact");
            using (var command = SqlAccessListIssueCommand.OpenPublished(Guid.NewGuid().ToString("N"), plan, proof, Guid.NewGuid()))
            {
                var payload = JsonSerializer.Deserialize<AccessSnapshot>(command.Payload)!;
                Need(payload.OperationId == plan.Document.OperationId && payload.People.SequenceEqual(plan.Document.People) &&
                    payload.Cars.SequenceEqual(plan.Document.Cars) && payload.CompanyId == plan.Document.CompanyId &&
                    payload.Company == plan.Document.Company && payload.Requisites == plan.Document.Requisites &&
                    payload.Signer == plan.Document.Signer && payload.Intro == plan.Document.Intro, "exact native payload equals XLSX plan");
                Need(command.FilePath == path, "same unchanged published file");
            }
            Console.WriteLine("S01_ACCESS_XLSX PASS actual_workbook=true exact_plan=true selected_people=2 cars=1 no_overwrite=true no_sql=true");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
        finally { root.Delete(true); }
    }
}
