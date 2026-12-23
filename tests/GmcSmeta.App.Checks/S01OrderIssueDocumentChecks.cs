using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using GmcSmeta.App;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

/// <summary>Offline DOCX publication checks for the S-01 order issue route.</summary>
internal static class S01OrderIssueDocumentChecks
{
    internal static int Run()
    {
        var root = Directory.CreateTempSubdirectory("gmc-order-docx-");
        try
        {
            var templates = Path.Combine(root.FullName, "templates");
            var output = Path.Combine(root.FullName, "output");
            Directory.CreateDirectory(templates);
            Directory.CreateDirectory(output);
            var firstTemplate = Path.Combine(templates, "01 Прораб.docx");
            var secondTemplate = Path.Combine(templates, "02 Общий.docx");
            WriteTemplate(firstTemplate, "Приказ № {НОМЕР} от {ДАТА_ЦИФРЫ} г. Назначить {ДОЛЖНОСТЬ_КОГО} {ФИО_КОГО} по объекту {ОБЪЕКТ} ({ДОГОВОР}).");
            WriteTemplate(secondTemplate, "Общий приказ № {НОМЕР} от {ДАТА} г., {ФИО}, подписант {ДИРЕКТОР}.");
            var foreign = Path.Combine(output, "Приказ №01-01-01 Прораб.docx");
            File.WriteAllText(foreign, "foreign");
            var operation = Guid.NewGuid();
            var request = new ScopedOrderIssueService.Request(7, 11, Site(), Company(), Person(),
                new DateTime(2026, 12, 23), "01/01-01", "01/01-01", "№ Д-01 от 01.02.2026", "Объект",
                output, [
                    new OrderIssueService.Template(firstTemplate, PeopleDocuments.TemplateTitle(firstTemplate)),
                    new OrderIssueService.Template(secondTemplate, PeopleDocuments.TemplateTitle(secondTemplate))
                ], operation);
            var generated = ScopedOrderIssueService.Generate(request);
            Check(generated.Files.Count == 2, "two_documents_published");
            Check(generated.Files.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 2 && generated.Files.All(File.Exists),
                "unique_documents_exist");
            Check(Path.GetFileName(generated.Files[0]) == "Приказ №01-01-01 Прораб (2).docx",
                "existing_name_gets_unique_suffix");
            Check(File.ReadAllText(foreign) == "foreign", "foreign_file_preserved");
            Check(generated.Files[1].Contains("02", StringComparison.Ordinal) ||
                generated.Files[1].Contains("Общий", StringComparison.Ordinal), "second_template_named");
            var firstXml = ReadDocumentXml(generated.Files[0]);
            Check(firstXml.Contains("Иванова Ивана Ивановича", StringComparison.Ordinal) &&
                firstXml.Contains("23.12.2026", StringComparison.Ordinal) &&
                firstXml.Contains("Объект", StringComparison.Ordinal) &&
                !firstXml.Contains('{'), "first_document_fields_replaced");
            var secondXml = ReadDocumentXml(generated.Files[1]);
            Check(secondXml.Contains("Петров Пётр", StringComparison.Ordinal) &&
                !secondXml.Contains('{'), "second_document_fields_replaced");
            var snapshot = generated.Snapshot;
            Check(snapshot.PersonId == 3 && snapshot.DocumentId == 11 && snapshot.AgreementId == 21 &&
                snapshot.AgreementCompanyId == 1 && snapshot.OperationId == operation &&
                snapshot.Files.SequenceEqual(generated.Files), "snapshot_matches_generated_files");
            var roundTrip = JsonSerializer.Deserialize<OrderSnapshot>(generated.Payload)!;
            Check(roundTrip.OperationId == operation && roundTrip.Files.SequenceEqual(generated.Files) &&
                roundTrip.Person == "Иванов Иван Иванович", "payload_is_exact_order_snapshot");

            // Failure on the second template removes only the first file of this attempt.
            var failedOutput = Path.Combine(root.FullName, "failed-output");
            Directory.CreateDirectory(failedOutput);
            var kept = Path.Combine(failedOutput, "Чужой.docx");
            File.WriteAllText(kept, "keep");
            var badTemplate = Path.Combine(templates, "03 Плохой.docx");
            WriteTemplate(badTemplate, "Приказ {НЕИЗВЕСТНОЕ_ПОЛЕ}.");
            var failedRequest = request with
            {
                Folder = failedOutput,
                Templates = [
                    new OrderIssueService.Template(firstTemplate, "Прораб"),
                    new OrderIssueService.Template(badTemplate, "Плохой")
                ]
            };
            var failed = false;
            try { ScopedOrderIssueService.Generate(failedRequest); }
            catch (InvalidDataException) { failed = true; }
            Check(failed, "bad_template_fails");
            Check(File.ReadAllText(kept) == "keep" &&
                Directory.EnumerateFiles(failedOutput).Select(Path.GetFileName).SequenceEqual(["Чужой.docx"]),
                "failed_generation_removes_only_own_files");

            // Missing template fails before publishing anything.
            var missingOutput = Path.Combine(root.FullName, "missing-output");
            Directory.CreateDirectory(missingOutput);
            var missing = false;
            try
            {
                ScopedOrderIssueService.Generate(request with
                {
                    Folder = missingOutput,
                    Templates = [new OrderIssueService.Template(Path.Combine(templates, "нет.docx"), "Нет")]
                });
            }
            catch (FileNotFoundException) { missing = true; }
            Check(missing && !Directory.EnumerateFileSystemEntries(missingOutput).Any(),
                "missing_template_leaves_output_empty");

            // Explicit cleanup removes only the supplied own files.
            ScopedOrderIssueService.DeleteOwnedFiles(generated.Files);
            Check(generated.Files.All(path => !File.Exists(path)) && File.ReadAllText(foreign) == "foreign",
                "owned_cleanup_leaves_foreign_file");
            Console.WriteLine("PASS order_issue_document_checks");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FAIL " + ex.GetType().Name + ": " + ex.Message);
            return 1;
        }
        finally
        {
            try { root.Delete(true); } catch { }
        }
    }

    private static AccessSite Site() => new(7, "Объект", "Адрес объекта", "Объект", "Работы", "C:\\docs",
        "ООО Заказчик", "№ Д-01 от 01.02.2026", "01.02.2026")
    {
        LegalAgreementRequired = true, AgreementId = 21, AgreementCompanyId = 1
    };

    private static AccessCompany Company() =>
        new(1, "ООО Ромашка", "Адрес", "ИНН", "Генеральный директор", "Петров Пётр");

    private static PeoplePerson Person() =>
        new(3, "Иванов Иван Иванович", "Производитель работ", "", "", "Иванова Ивана Ивановича",
            "производителя работ", true, 1);

    private static void WriteTemplate(string path, string paragraph)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        var entry = archive.CreateEntry("word/document.xml");
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write("""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
              <w:body><w:p><w:r><w:t>
            """);
        writer.Write(paragraph);
        writer.Write("""
            </w:t></w:r></w:p></w:body>
            </w:document>
            """);
    }

    private static string ReadDocumentXml(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        using var reader = new StreamReader(archive.GetEntry("word/document.xml")!.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("Check failed: " + name);
        Console.WriteLine("PASS " + name);
    }
}
