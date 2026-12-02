using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

internal static class PilotSupplierTransferAcceptance
{
    internal static void Run(PilotRunner p)
    {
        var cs = p.PilotConnection;
        var source = checked((int)p.SmallContract);
        var target = checked((int)p.LargeContract);
        using (var c = p.Conn())
        {
            PilotRunner.Execute(c, "UPDATE dbo.systems SET name=N'Вентиляция' WHERE id IN (@a,@b);" +
                "UPDATE dbo.positions SET name=N'Клапан',unit=N'шт',qty=1,purchase_price=100,price=200 WHERE system_id=@a;" +
                "INSERT dbo.positions(system_id,name,unit,qty,purchase_price,price) VALUES(@b,N'Клапан',N'шт',1,NULL,200);" +
                "INSERT dbo.positions(system_id,name,unit,qty,purchase_price,price) SELECT TOP(2500) @a,N'Клапан '+CONVERT(nvarchar(20),ROW_NUMBER() OVER(ORDER BY (SELECT NULL))),N'шт',1,100,200 FROM sys.all_objects a CROSS JOIN sys.all_objects b;" +
                "INSERT dbo.positions(system_id,name,unit,qty,purchase_price,price) SELECT @b,name,unit,qty,NULL,price FROM dbo.positions WHERE system_id=@a AND name<>N'Клапан';" +
                "INSERT dbo.suppliers(name,note) VALUES(N'ВентСнаб',N'');" +
                "INSERT dbo.procurement(position_id,supplier_id,source,stage) SELECT id,(SELECT TOP(1) id FROM dbo.suppliers),N'buy',N'plan' FROM dbo.positions WHERE system_id=@a",
                ("@a",p.SmallSystem),("@b",p.LargeSystem));
        }
        SqlServerRateTransfer.Receipt Transfer() => SqlServerRateTransfer.ApplyTransferWithReceipt(cs,
            SqlServerRateTransfer.ReadTransfer(cs,source,target,true), RateFields.Material,false,
            new Dictionary<int,int>(),new HashSet<int>(),new HashSet<int>(),p.Revision());
        void Verify(bool filled)
        {
            using var c = p.Conn();
            var count = PilotRunner.Long(c,"SELECT COUNT_BIG(*) FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id JOIN dbo.suppliers s ON s.id=pr.supplier_id WHERE p.system_id=@sys AND s.name=N'ВентСнаб'",("@sys",p.LargeSystem));
            PilotRunner.Check(count == (filled ? 2501 : 0), "Supplier readback");
            if (filled) PilotRunner.Check(PilotRunner.Double(c,"SELECT purchase_price FROM dbo.positions WHERE system_id=@sys",("@sys",p.LargeSystem))==100,"Purchase readback");
        }
        var receipt = Transfer(); Verify(true);
        PilotRunner.Check(receipt.Prices==2501 && receipt.Positions==2501,"Transfer counts");
        var undo = SqlServerUndo.Apply(cs,target,receipt.Before,receipt.After,true);
        PilotRunner.Check(undo.Status==UndoApplyStatus.Applied,"Supplier+price undo: "+undo.Error); Verify(false);
        UndoSnapshot undone;
        using (var c=p.Conn()) undone=SqlServerUndo.Snapshot(c,null,target)!;
        var redo=SqlServerUndo.Apply(cs,target,receipt.After,undone,false);
        PilotRunner.Check(redo.Status==UndoApplyStatus.Applied,"Supplier+price redo: "+redo.Error); Verify(true);
        using (var c=p.Conn()) PilotRunner.Execute(c,"DELETE dbo.procurement WHERE position_id IN(SELECT id FROM dbo.positions WHERE system_id=@sys)",("@sys",p.LargeSystem));
        receipt=Transfer(); Verify(true);
        PilotRunner.Check(receipt.Prices==0 && receipt.Positions==2501,"Supplier-only equal-price transfer");
        var stale=SqlServerRateTransfer.ReadTransfer(cs,source,target,true);
        using (var c=p.Conn()) PilotRunner.Execute(c,"UPDATE dbo.suppliers SET name=N'Изменённый' WHERE name=N'ВентСнаб'");
        var rejected=false;
        try { SqlServerRateTransfer.ApplyTransferWithReceipt(cs,stale,RateFields.Material,true,new Dictionary<int,int>(),new HashSet<int>(),new HashSet<int>(),p.Revision()); }
        catch(InvalidOperationException) { rejected=true; }
        PilotRunner.Check(rejected,"Supplier change must invalidate preview");
    }
}
