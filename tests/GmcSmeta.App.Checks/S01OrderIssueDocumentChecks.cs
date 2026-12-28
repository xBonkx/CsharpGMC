using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Media;
using GmcSmeta.Core.Db;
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

            // Use the actual embedded Word templates without extracting them into
            // the user's profile or overwriting a user-edited template.
            var assembly = typeof(ScopedOrderIssueService).Assembly;
            var resources = assembly.GetManifestResourceNames()
                .Where(name => name.StartsWith("GmcSmeta.App.OrderTemplates.", StringComparison.Ordinal) &&
                    name.EndsWith(".docx", StringComparison.OrdinalIgnoreCase))
                .OrderBy(name => name, StringComparer.Ordinal).ToArray();
            Check(resources.Length >= 3, "embedded_templates_present");
            var realFolder = Path.Combine(root.FullName, "real-templates");
            var realOutput = Path.Combine(root.FullName, "real-output");
            Directory.CreateDirectory(realFolder);
            Directory.CreateDirectory(realOutput);
            var realTemplates = resources.Select(name =>
            {
                var path = Path.Combine(realFolder, name["GmcSmeta.App.OrderTemplates.".Length..]);
                using var input = assembly.GetManifestResourceStream(name)!;
                using var output = File.Create(path);
                input.CopyTo(output);
                return path;
            }).ToArray();
            var realGenerated = ScopedOrderIssueService.Generate(request with
            {
                Folder = realOutput,
                Templates = realTemplates.Select(path =>
                    new OrderIssueService.Template(path, PeopleDocuments.TemplateTitle(path))).ToArray()
            });
            Check(realGenerated.Files.Count == resources.Length &&
                realGenerated.Files.All(File.Exists) &&
                realGenerated.Files.All(path => Path.GetFileName(path).StartsWith("Приказ №", StringComparison.Ordinal)),
                "real_templates_publish_every_order");
            foreach (var path in realGenerated.Files)
            {
                var xml = ReadDocumentXml(path);
                Check(!xml.Contains('{') &&
                    (xml.Contains("Иванов Иван Иванович", StringComparison.Ordinal) ||
                     xml.Contains("Иванова Ивана Ивановича", StringComparison.Ordinal)) &&
                    xml.Contains("01/01-", StringComparison.Ordinal) &&
                    xml.Contains(PeopleRules.DateLong(new DateTime(2026, 12, 23)), StringComparison.Ordinal),
                    "real_template_fields_replaced_" + Path.GetFileNameWithoutExtension(path));
            }
            CheckScopedOrderControls();
            Console.WriteLine("PASS all_order_issue_document_checks");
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

    // Materialize the real OrdersWindow and mount its controls without
    // showing the OrdersWindow or opening SQL. The same binding and callbacks are
    // used after real snapshot/readback; native writing has separate checks.
    private static void CheckScopedOrderControls()
    {
        var app = Program.CreateApplication();
        OrdersWindow? window = null;
        Window? host = null;
        try
        {
            window = new OrdersWindow("", 7, 11);
            var target = window;
            const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
            void Set(string name, object? value) => RuntimeArchivedAttachmentMenuChecks.Set(target, name, value);
            void Call(string method, params object?[] values) => target.GetType().GetMethod(method, members)!.Invoke(target, values);
            var personBox = (ComboBox)target.FindName("PersonBox");
            var make = (Button)target.FindName("MakeButton");
            var templates = (ItemsControl)target.FindName("TemplateList");
            var preview = (TextBlock)target.FindName("InflectionPreview");
            var contractBox = (TextBox)target.FindName("ContractBox");
            var siteBox = (TextBox)target.FindName("SiteBox");
            var content = (UIElement)target.FindName("OrderContent");
            var nonce = Guid.NewGuid().ToString("N");
            var epoch = Guid.NewGuid();
            var site = Site();
            var company = Company();
            var person = Person();
            var another = person with { Id = 4, Fio = "Другой сотрудник" };
            SqlOrderIssueCommand.Snapshot Basis(long version, params PeoplePerson[] people) =>
                new(new SqlWriteFeedCursor(epoch, version, 1, 7), 7, 11, site, people, [company], [],
                    SqlServerPeopleAccess.OrderSiteDigest(site), "test-document",
                    people.ToDictionary(p => p.Id, SqlServerPeopleAccess.OrderPersonDigest),
                    new Dictionary<long, string> { [company.Id] = SqlServerPeopleAccess.OrderCompanyDigest(company) });
            Set("_scopedNonce", nonce);
            Set("_scopedAdmission", (Func<bool>)(() => true));
            Call("BindScopedSite", site, true);
            Set("_companies", new List<AccessCompany> { company });
            Set("_scopedBasis", Basis(1, person, another));
            Call("BindScopedPeople", new[] { person, another }, person.Id, true);
            var first = new OrdersWindow.OrderTemplateChoice { Title = "Один", Checked = false };
            var second = new OrdersWindow.OrderTemplateChoice { Title = "Два", Checked = false };
            Call("BindScopedTemplates", (object)new[] { first, second });
            Set("_initializing", false);
            Call("UpdateScopedControls");
            Check(!make.IsEnabled && ReferenceEquals(personBox.SelectedItem, person), "all_saved_templates_off_disables_make");

            // First distinguish actual model notification from binding behavior.
            first.Checked = true;
            Check(make.IsEnabled, "template_model_change_enables_issue");
            first.Checked = false;
            Check(!make.IsEnabled, "last_template_model_change_disables_issue");

            // Mount the original WPF content (including its original ItemsControl,
            // CheckBox DataTemplate and Make button) in a harmless test window.
            // The OrdersWindow itself never loads, so its SQL startup and file
            // publication handlers are not called. Exercise the real Toggle peer,
            // not a detached control's programmatic dependency-property update.
            var layout = target.Content;
            target.Content = null;
            content.IsEnabled = true;
            host = new Window { Content = layout, ShowInTaskbar = false, ShowActivated = false,
                Width = 820, Height = 790 };
            host.Show();
            static IEnumerable<CheckBox> VisualChecks(DependencyObject node)
            {
                if (node is CheckBox found) yield return found;
                for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                    foreach (var nested in VisualChecks(VisualTreeHelper.GetChild(node, i))) yield return nested;
            }
            CheckBox? check = null;
            Program.PumpUntil(() =>
            {
                // ItemsControl's data objects are logical children; the actual
                // CheckBox lives under the generated container's visual tree.
                if (templates.ItemContainerGenerator.ContainerFromItem(first) is not DependencyObject container) return false;
                check = VisualChecks(container).SingleOrDefault(box => ReferenceEquals(box.DataContext, first));
                return check is { IsLoaded: true, IsEnabled: true, IsVisible: true };
            }, "real order checkbox template mounted");
            Check(check!.GetBindingExpression(CheckBox.IsCheckedProperty) is not null && check.IsChecked == false,
                "actual_template_binding_reads_disabled_preference");
            var toggle = (IToggleProvider)new CheckBoxAutomationPeer(check).GetPattern(PatternInterface.Toggle)!;
            void SelectTemplate(bool selected, bool issueEnabled)
            {
                toggle.Toggle();
                Program.PumpUntil(() => first.Checked == selected && check.IsChecked == selected,
                    "actual order template source changes to " + selected);
                Check(make.IsEnabled == issueEnabled, "template_selection_immediately_controls_issue_" + selected + "_" + issueEnabled);
            }
            SelectTemplate(true, true);
            SelectTemplate(false, false);
            SelectTemplate(true, true);
            using (var historyRead = new CancellationTokenSource())
            {
                Set("_historyOpenCancellation", historyRead);
                SelectTemplate(false, false);
                SelectTemplate(true, false);
                Check(!make.IsEnabled, "template_change_cannot_enable_during_history_probe");
                Set("_historyOpenCancellation", null);
                Call("UpdateScopedControls");
            }

            contractBox.Text = "Мой текст договора";
            siteBox.Text = "Мой текст объекта";
            Call("BindScopedSite", site, false);
            Check(contractBox.Text == "Мой текст договора" && siteBox.Text == "Мой текст объекта", "same_owner_preserves_intentional_text");
            var changedSite = site with { AgreementId = 22, ContractNumber = "Н-22", SiteFull = "Новый объект" };
            Call("BindScopedSite", changedSite, false);
            Check(contractBox.Text.Contains("Н-22", StringComparison.Ordinal) && siteBox.Text == "Новый объект", "changed_legal_owner_and_site_defaults_refresh");
            Call("BindScopedSite", site, false);
            // Real WPF ComboBox may retain the prior reference when a fresh
            // SQL row has exactly the same record values. After a successful
            // issue the selected responsible must still be the current row.
            var equalCurrent = person with { };
            Check(equalCurrent.Equals(person) && !ReferenceEquals(equalCurrent,person), "equal_value_distinct_current_person");
            Set("_scopedBasis", Basis(2, equalCurrent, another));
            Call("BindScopedPeople", new[] { equalCurrent, another }, person.Id, false);
            Check(ReferenceEquals(personBox.SelectedItem,equalCurrent) && make.IsEnabled,
                "confirmed_equal_value_person_rebind_uses_new_reference_and_enables_issue");
            var current = person with { FioGen = "Новый склонённый текст" };
            Set("_scopedBasis", Basis(3, current, another));
            Call("BindScopedPeople", new[] { current, another }, person.Id, false);
            Check(ReferenceEquals(personBox.SelectedItem, current) && make.IsEnabled &&
                preview.Text.Contains(current.FioGen, StringComparison.Ordinal), "confirmed_readback_uses_current_person_record");
            Set("_scopedBasis", Basis(4, another));
            Call("BindScopedPeople", (object)new[] { another }, person.Id, false);
            Check(personBox.SelectedItem is null && !make.IsEnabled, "removed_person_never_substituted_automatically");
            personBox.SelectedItem = another;
            Check(make.IsEnabled, "explicit_current_person_selection_restores_issue");
            Set("_scopedBasis", Basis(5, another with { Post = "Изменённая должность" }));
            Call("UpdateScopedControls");
            Check(!make.IsEnabled, "same_id_stale_person_cannot_issue_again");
        }
        finally
        {
            host?.Close();
            window?.Close();
            app.Shutdown();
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
