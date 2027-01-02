using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using GmcSmeta.App;
using GmcSmeta.Core.Isolation;
using GmcSmeta.Core.Domain;

internal static class DocumentLinkExportChecks
{
    internal static void Run()
    {
        Require(!IsolatedProfile.Active, "Document link overwrite test must use OFFICE mode.");
        var pickerFactory = typeof(ContractDocumentSave).GetMethod("CreateDestinationDialog",
            BindingFlags.Static | BindingFlags.NonPublic) ?? throw new InvalidOperationException("Shared save dialog factory missing.");
        var dialog = (SaveFileDialog)(pickerFactory.Invoke(null,
            new object[] {"Создать ссылку .gmcs", "Ссылка GMC-Smeta (*.gmcs)|*.gmcs", ".gmcs", "А:Б.gmcs"})
            ?? throw new InvalidOperationException("No dialog created."));
        Require(dialog.FileName == "А_Б.gmcs" && dialog.DefaultExt.TrimStart('.') == "gmcs" &&
            dialog.Filter == "Ссылка GMC-Smeta (*.gmcs)|*.gmcs" && dialog.AddExtension && dialog.OverwritePrompt,
            "Common link dialog did not preserve extension, sanitizing and overwrite confirmation.");
        // Do not display a real dialog in this synthetic check.
        var publish = typeof(MainWindow).GetMethod("PublishDocumentLink", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Document link publication route unavailable.");
        var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), $"gmc-link-export-{Guid.NewGuid():N}"));
        Directory.CreateDirectory(root);
        try
        {
            var obj = new ObjectRow(1, "Учебный объект", "", "", false, "");
            var doc = new DocRow(10, obj.Id, "main", "Договор", "Первый расчёт", "", "1", "01.01.2026", false, 0, 0, 0, 0);
            var revised = doc with { Title = "Второй расчёт" };
            var date = new DateTime(2026, 12, 27, 8, 0, 0);
            var firstData = GmcsDocumentLink.Serialize(doc, obj.Name, "tester", date);
            var secondData = GmcsDocumentLink.Serialize(revised, obj.Name, "tester", date);
            string linkPath = Path.Combine(root, "reference.gmcs");
            Publish(linkPath, firstData);
            CheckLink(linkPath, firstData, doc, obj);
            string firstHash = Hash(linkPath);

            // Selecting a non-link extension must never write the selected
            // file or a different sibling manufactured after confirmation.
            string wrongPath = Path.Combine(root, "wrong.txt");
            string uncheckedSibling = wrongPath + ".gmcs";
            File.WriteAllText(wrongPath, "old selected file", Encoding.UTF8);
            File.WriteAllText(uncheckedSibling, "old unchecked sibling", Encoding.UTF8);
            string wrongHash = Hash(wrongPath), siblingHash = Hash(uncheckedSibling);
            bool wrongRefused = false;
            try { Publish(wrongPath, secondData); }
            catch (InvalidDataException ex) { wrongRefused = ex.Message.Contains(".gmcs"); }
            Require(wrongRefused && Hash(wrongPath) == wrongHash && Hash(uncheckedSibling) == siblingHash,
                "Invalid extension changed the selected or unchecked path.");

            using (var locked = File.Open(linkPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                bool refused = false;
                try { Publish(linkPath, secondData); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { refused = true; }
                Require(refused && Hash(linkPath) == firstHash, "Locked document link was overwritten or damaged.");
                Require(!Directory.EnumerateFiles(root, ".gmc-export-*").Any(), "Staged link leaked after refusal.");
            }
            Publish(linkPath, secondData);
            Require(Hash(linkPath) != firstHash, "Confirmed replacement was not published.");
            CheckLink(linkPath, secondData, revised, obj);
            Require(Hash(wrongPath) == wrongHash && Hash(uncheckedSibling) == siblingHash &&
                !Directory.EnumerateFiles(root, ".gmc-export-*").Any(), "Unexpected modification or staging residue.");
            Console.WriteLine("PASS GMCS link: common dialog settings; exact UTF-8 codec/no credentials; wrong extension and lock retain SHA; replacement and staging cleanup verified");
        }
        finally
        {
            foreach (var file in Directory.EnumerateFiles(root))
            {
                if (Path.GetDirectoryName(Path.GetFullPath(file)) != root)
                    throw new InvalidOperationException("Unexpected file outside isolated test directory.");
                File.Delete(file);
            }
            Directory.Delete(root);
        }

        void Publish(string path, string data)
        {
            try { publish.Invoke(null, new object[] {path, data}); }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            { ExceptionDispatchInfo.Capture(ex.InnerException).Throw(); }
        }
    }

    private static void CheckLink(string path, string expected, DocRow doc, ObjectRow obj)
    {
        byte[] bytes = File.ReadAllBytes(path);
        Require(bytes.AsSpan().StartsWith(Encoding.UTF8.GetPreamble()) &&
            File.ReadAllText(path, Encoding.UTF8) == expected, "Link UTF-8 codec changed.");
        using var parsed = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
        Require(parsed.RootElement.GetProperty("db").GetString() == "" &&
            parsed.RootElement.GetProperty("version").GetInt32() == 1, "Database credentials or format changed.");
        var link = GmcsDocumentLink.Parse(File.ReadAllText(path, Encoding.UTF8));
        Require(link is not null && link.ContractId == doc.Id && link.ObjectId == obj.Id &&
            link.Title == doc.Title && link.ObjectName == obj.Name &&
            link.Resolve([obj], [doc]) == doc.Id, "Serialized link target/title changed.");
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
