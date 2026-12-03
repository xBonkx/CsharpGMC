using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

internal static class PilotKsPrintRequisitesCases
{
    internal static void Run(PilotRunner p, long main, long ds, long mainAct, long dsAct)
    {
        using var conn = p.Conn();
        long AddCompany(string name, string full) => PilotRunner.Long(conn,
            "INSERT dbo.companies(name,legal_full,signer_post,signer_name) OUTPUT INSERTED.id " +
            "VALUES(@name,@full,N'Должность в справочнике',N'Подписант в справочнике')",
            ("@name", name), ("@full", full));
        var first = AddCompany("Подрядчик А", "Подрядчик А, первый адрес");
        var second = AddCompany("Подрядчик Б", "Подрядчик Б, второй адрес");
        PilotRunner.Execute(conn, "UPDATE dbo.contracts SET company_id=@company, [date]=N'10.01.2026' WHERE id IN (@main,@ds)",
            ("@company", first), ("@main", main), ("@ds", ds));
        var rev = p.Revision();
        var legacy = SqlServerKsPrintData.ReadForAct(p.PilotConnection, main, mainAct, rev);
        PilotRunner.Check(KsLegalRequisites.ForSummary(legacy).Contractor.LegalName == "Подрядчик А, первый адрес",
            "Legacy print lost the document company");
        PilotRunner.Execute(conn, "ALTER TABLE dbo.contracts ADD agreement_id bigint NULL, " +
            "annex_number nvarchar(200) NULL");
        try
        {
            var legal = PilotRunner.Long(conn,
                "INSERT dbo.agreements(object_id,number,agreement_date,company_id,contractor_full,contractor_post,contractor_name," +
                "customer_full,cust_org,cust_post,cust_name) OUTPUT INSERTED.id " +
                "VALUES(@object,N'QA-LEGAL-101','20260110',@company,N'Устаревший текст',N'Директор',N'Подписант договора'," +
                "N'Заказчик, адрес',N'Заказчик',N'Руководитель',N'Подписант заказчика')",
                ("@object", p.ObjectId), ("@company", second));
            PilotRunner.Execute(conn, "UPDATE dbo.contracts SET agreement_id=@legal WHERE id IN (@main,@ds)",
                ("@legal", legal), ("@main", main), ("@ds", ds));

            var single = SqlServerKsPrintData.ReadForAct(p.PilotConnection, main, mainAct, rev);
            CheckCompany(single, "Подрядчик Б, второй адрес", legal);
            PilotRunner.Check(single.Report.PeriodGross == legacy.Report.PeriodGross &&
                KsExportRequisitesAudit.Missing(single).Count == 0, "Company selection changed totals or required optional fields");
            CheckCompany(SqlServerKsPrintData.ReadAll(p.PilotConnection, ds, rev).Single(),
                "Подрядчик Б, второй адрес", legal);

            var scope = SqlServerKsContractScope.Read(p.PilotConnection, ds);
            var key = KsWorkspaceProjection.GroupKey(scope.Acts.Single(a => a.Id == dsAct));
            CheckCompany(SqlServerKsPrintData.Read(p.PilotConnection, ds, key, expectedRevision: rev),
                "Подрядчик Б, второй адрес", legal);

            PilotRunner.Execute(conn, "UPDATE dbo.agreements SET company_id=@company WHERE id=@legal",
                ("@company", first), ("@legal", legal));
            CheckCompany(SqlServerKsPrintData.ReadForAct(p.PilotConnection, ds, dsAct, rev),
                "Подрядчик А, первый адрес", legal);
            PilotRunner.Execute(conn, "UPDATE dbo.agreements SET company_id=NULL WHERE id=@legal", ("@legal", legal));
            var missing = SqlServerKsPrintData.ReadForAct(p.PilotConnection, ds, dsAct, rev);
            PilotRunner.Check(KsLegalRequisites.ForSummary(missing).Contractor.LegalName == "" &&
                KsExportRequisitesAudit.Missing(missing).Contains("Подрядчик: организация"),
                "Missing company did not leave the contractor blank and warn before export");
            if (Environment.GetEnvironmentVariable("GMC_PILOT_E2E_CASE") == "ks-print-requisites")
            {
                PilotRunner.Execute(conn, "INSERT dbo.agreements(object_id,number) VALUES(@object,N'QA-OTHER-CARD')",
                    ("@object", p.ObjectId));
                RunWpf(p, ds, dsAct);
            }
        }
        finally
        {
            PilotRunner.Execute(conn, "ALTER TABLE dbo.contracts DROP COLUMN agreement_id, annex_number");
        }
    }

    private static void RunWpf(PilotRunner p, long doc, long act)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        PilotRunner.Check(root is not null, "Repository root");
        Directory.CreateDirectory(Path.Combine(root!.FullName, "outputs"));
        var start = new System.Diagnostics.ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
            Path.Combine(root.FullName, "tools/local-qa/Invoke-IsolatedWpf.ps1"), "-Mode", "--ks-print-requisites-check",
            "-Log", "ks-print-requisites-wpf.log" })
            start.ArgumentList.Add(arg);
        start.Environment["GMC_KS_PRINT_CONNECTION"] = p.PilotConnection;
        start.Environment["GMC_KS_PRINT_NONCE"] = p.Token;
        start.Environment["GMC_KS_PRINT_DOCUMENT"] = doc.ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.Environment["GMC_KS_PRINT_ACT"] = act.ToString(System.Globalization.CultureInfo.InvariantCulture);
        using var process = System.Diagnostics.Process.Start(start)!;
        PilotRunner.Check(process.WaitForExit(165000) && process.ExitCode == 0, "Isolated WPF requisites acceptance");
    }

    private static void CheckCompany(SqlServerKsPrintData.Package package, string full, long legal)
    {
        var requisites = KsLegalRequisites.ForSummary(package);
        PilotRunner.Check(requisites.SourceId == legal && requisites.Contractor.LegalName == full &&
            requisites.Contractor.SignerPosition == "Директор" && requisites.Contractor.SignerName == "Подписант договора",
            "Print snapshot did not use the linked legal company's identity and the agreement's signatory");
    }
}
