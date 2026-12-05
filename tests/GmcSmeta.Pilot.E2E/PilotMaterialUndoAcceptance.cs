using GmcSmeta.Core.Db;

internal static class PilotMaterialUndoAcceptance
{
    internal static void Run(PilotRunner p)
    {
        var scenario = Environment.GetEnvironmentVariable("GMC_PILOT_E2E_CASE");
        using (var c = p.Conn())
        {
            PilotRunner.Execute(c, "UPDATE dbo.positions SET name=N'Клапан',unit=N'шт',qty=1,purchase_price=100,price=200 WHERE id=@id;" +
                "INSERT dbo.positions(system_id,name,unit,qty,purchase_price,price) SELECT TOP(2500) @sys,N'Материал '+CONVERT(nvarchar(20),ROW_NUMBER() OVER(ORDER BY (SELECT NULL))),N'шт',1,10,20 FROM sys.all_objects a CROSS JOIN sys.all_objects b;" +
                "INSERT dbo.suppliers(name,note) VALUES(N'123 Поставка',N'Из другого документа')", ("@id",p.FirstPosition),("@sys",p.SmallSystem));
            if (scenario is "cost-tabs-toolbar" or "estimate-toolbar" or "summary-sort")
                PilotRunner.Execute(c,
                    "UPDATE dbo.positions SET work_cost=50,work_sell=60 WHERE id=@id;" +
                    "INSERT dbo.catalog_items([key],name,unit) VALUES(N'qa-toolbar',N'Каталожная ставка',N'шт');" +
                    "DECLARE @catalog bigint=SCOPE_IDENTITY();" +
                    "INSERT dbo.positions(system_id,catalog_item_id,name,qty,price,purchase_price) VALUES" +
                    "(@sys,@catalog,N'Каталожная ставка (пустая строка)',1,0,NULL)," +
                    "(@sys,@catalog,N'Каталожная ставка (источник)',1,70,37);" +
                    "INSERT dbo.positions(system_id,name,price) VALUES(@sys,N'Без закупочной цены',45);" +
                    "INSERT dbo.positions(system_id,parent_id,name,purchase_price) VALUES(@sys,@id,N'Тестовый компонент',15);" +
                    "INSERT dbo.systems(contract_id,name,[order],heading,source_num) VALUES(@doc,N'Другая система',100,N'',N'');" +
                    "INSERT dbo.positions(system_id,name,price,purchase_price) VALUES(SCOPE_IDENTITY(),N'Другая позиция',500,150);",
                    ("@id",p.FirstPosition),("@sys",p.SmallSystem),("@doc",p.SmallContract));
            if (scenario == "estimate-toolbar")
                PilotRunner.Execute(c,
                    "INSERT dbo.positions(system_id,name,qty,price) VALUES(@sys,N'Тестовая группа',2,60),(@sys,N'Тестовая группа',3,90);",
                    ("@sys", p.SmallSystem));
            if (scenario is "director-home14" or "director-home18" or "director-home16" or "director-home-layout")
            {
                var directorContract = SqlServerWorkspace.CreateEmptyContract(p.PilotConnection, p.ObjectId,
                    new SqlServerWorkspace.NewContractData("main", "QA-DIRECTOR", "",
                        "HOME-14/18 director fixture", null, null), p.Revision());
                if (scenario is "director-home16" or "director-home18")
                    PilotRunner.Execute(c,
                        "INSERT dbo.systems(contract_id,name,[order],heading,source_num,smr_amount) " +
                        "VALUES(@doc,N'Раздел с длинными суммами',0,N'',N'',123456789.01);" +
                        "DECLARE @section bigint=SCOPE_IDENTITY();" +
                        "INSERT dbo.positions(system_id,name,unit,qty,price,purchase_price,work_sell,work_cost,out_of_kp) " +
                        "VALUES(@section,N'Длинная денежная позиция',N'шт',1,123456789012345.67,98765432109876.54," +
                        "8765432109.87,7654321098.76,1);",
                        ("@doc", directorContract));
            }
            if (scenario == "cost-tabs-toolbar")
                PilotRunner.Execute(c,
                    "ALTER TABLE dbo.companies ADD address nvarchar(max) NULL,inn_kpp nvarchar(255) NULL," +
                    "phone nvarchar(255) NULL,email nvarchar(255) NULL,logo varbinary(max) NULL;" +
                    "UPDATE dbo.contracts SET smr_mode=N'pos' WHERE id=@doc;" +
                    "UPDATE p SET qty=2,work_sell=12.34 FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id " +
                    "WHERE sy.contract_id=@doc AND p.name=N'Другая позиция';" +
                    "INSERT dbo.systems(contract_id,name,[order],heading,source_num,smr_amount) " +
                    "VALUES(@doc,N'Система без цен СМР',0,N'',N'',77);" +
                    "DECLARE @section bigint=SCOPE_IDENTITY();" +
                    "UPDATE dbo.systems SET parent_id=@section WHERE id=@sys;" +
                    "INSERT dbo.positions(system_id,name,qty,price,out_of_kp) " +
                    "VALUES(@section,N'Вне КП в родительском разделе',1,111,1);",
                    ("@doc",p.SmallContract),("@sys",p.SmallSystem));
        }
        PilotRunner.Check(SqlServerSuppliers.ReadNames(p.PilotConnection).Contains("123 Поставка"), "Shared supplier directory independent of current document");
        RunWpf(p, p.FirstPosition, scenario);
    }
    private static void RunWpf(PilotRunner p, long position, string? scenario)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        PilotRunner.Check(root is not null, "Repository root");
        var start = new System.Diagnostics.ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
        var mode = scenario ?? "material-undo";
        var checkMode = mode switch
        {
            "director-home14" => "--director-home14-check outputs/home14-live",
            "director-home18" => "--director-home18-check outputs/home18-live",
            "director-home16" => "--director-home16-check outputs/home16-live",
            "director-home-layout" => "--director-home-layout-check outputs/home-design/live",
            _ => "--" + mode + "-check",
        };
        foreach (var arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
            Path.Combine(root!.FullName, "tools/local-qa/Invoke-IsolatedWpf.ps1"), "-Mode", checkMode,
            "-Log", mode + "-wpf.log" })
            start.ArgumentList.Add(arg);
        start.Environment["GMC_MATERIAL_UNDO_CONNECTION"] = p.PilotConnection;
        start.Environment["GMC_MATERIAL_UNDO_NONCE"] = p.Token;
        start.Environment["GMC_MATERIAL_UNDO_DOCUMENT"] = p.SmallContract.ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.Environment["GMC_MATERIAL_UNDO_OTHER_DOCUMENT"] = p.LargeContract.ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.Environment["GMC_MATERIAL_UNDO_POSITION"] = position.ToString(System.Globalization.CultureInfo.InvariantCulture);
        using var process = System.Diagnostics.Process.Start(start)!;
        PilotRunner.Check(process.WaitForExit(180000) && process.ExitCode == 0, mode + " WPF acceptance");
    }
}
