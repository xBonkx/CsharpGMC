using GmcSmeta.Core.Db;

internal static class PilotMaterialUndoAcceptance
{
    internal static void Run(PilotRunner p)
    {
        using (var c = p.Conn())
        {
            PilotRunner.Execute(c, "UPDATE dbo.positions SET name=N'Клапан',unit=N'шт',qty=1,purchase_price=100,price=200 WHERE id=@id;" +
                "INSERT dbo.positions(system_id,name,unit,qty,purchase_price,price) SELECT TOP(2500) @sys,N'Материал '+CONVERT(nvarchar(20),ROW_NUMBER() OVER(ORDER BY (SELECT NULL))),N'шт',1,10,20 FROM sys.all_objects a CROSS JOIN sys.all_objects b;" +
                "INSERT dbo.suppliers(name,note) VALUES(N'123 Поставка',N'Из другого документа')", ("@id",p.FirstPosition),("@sys",p.SmallSystem));
        }
        PilotRunner.Check(SqlServerSuppliers.ReadNames(p.PilotConnection).Contains("123 Поставка"), "Shared supplier directory independent of current document");
        RunWpf(p, p.FirstPosition);
    }
    private static void RunWpf(PilotRunner p, long position)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        PilotRunner.Check(root is not null, "Repository root");
        var start = new System.Diagnostics.ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
            Path.Combine(root!.FullName, "tools/local-qa/Invoke-IsolatedWpf.ps1"), "-Mode", "--material-undo-check", "-Log", "material-undo-wpf.log" })
            start.ArgumentList.Add(arg);
        start.Environment["GMC_MATERIAL_UNDO_CONNECTION"] = p.PilotConnection;
        start.Environment["GMC_MATERIAL_UNDO_NONCE"] = p.Token;
        start.Environment["GMC_MATERIAL_UNDO_DOCUMENT"] = p.SmallContract.ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.Environment["GMC_MATERIAL_UNDO_OTHER_DOCUMENT"] = p.LargeContract.ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.Environment["GMC_MATERIAL_UNDO_POSITION"] = position.ToString(System.Globalization.CultureInfo.InvariantCulture);
        using var process = System.Diagnostics.Process.Start(start)!;
        PilotRunner.Check(process.WaitForExit(180000) && process.ExitCode == 0, "Loaded material Undo/Redo acceptance");
    }
}
