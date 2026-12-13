using System.Data;
using System.Text.Json;
using GmcSmeta.Core.Db;

internal static class PilotContractCopyBatchChecks
{
    internal static void Run(PilotRunner p)
    {
        var origin = SqlServerDatabase.AddSection(p.PilotConnection, p.LargeContract, "S1 m2 origin", false, null, p.Revision());
        PilotRunner.Check(origin.Saved && origin.SystemId.HasValue, "Contract copy origin system missing");
        using var conn = p.Conn();
        PilotRunner.Execute(conn, """
            ;WITH n AS(SELECT TOP(129) ROW_NUMBER() OVER(ORDER BY a.object_id,b.object_id) i
              FROM sys.all_objects a CROSS JOIN sys.all_objects b)
            INSERT dbo.positions(system_id,name,unit,qty,price,purchase_price,note,extra_json,source_row,[order],
              formulas,area_manual,work_price,cost_note,cost_color,work_sell,work_cost)
            SELECT @system,N'S1 root '+CONVERT(nvarchar(20),i),N'шт',2.125,3.12345678901234567,
              0.12345678901234567,N'  raw root  ',
              N'{"m2_sys":'+CONVERT(nvarchar(20),@origin)+N',"m2_order":'+CONVERT(nvarchar(20),i)+N',"custom":"keep"}',
              i,i,N'{"x":"1"}',1.125,2.25,N'cost note',N'#AABBCC',3.75,4.125 FROM n;
            INSERT dbo.positions(system_id,parent_id,name,unit,qty,price,[order])
              SELECT system_id,id,N'S1 child '+CONVERT(nvarchar(20),[order]),N'шт',4,5,0
              FROM dbo.positions WHERE system_id=@system;
            INSERT dbo.positions(system_id,name,unit,qty,extra_json,[order])
              VALUES(@origin,N'S1 origin row',N'шт',1,N'{"m2_sys":'+CONVERT(nvarchar(20),@system)+N',"m2_order":1}',1);
            INSERT dbo.positions(system_id,name,qty,out_of_kp,[order]) VALUES(@system,N'S1 extra root',1,1,1000);
            INSERT dbo.positions(system_id,parent_id,name,qty,[order])
              SELECT system_id,id,N'S1 extra child',1,0 FROM dbo.positions WHERE system_id=@system AND name=N'S1 extra root';
            """, ("@system", p.LargeSystem), ("@origin", origin.SystemId.Value));
        // Two existing sections plus 129 empty headers cross the 128-row boundary.
        // Section 126 is the last in the first batch; 127/128 refer to it.
        PilotRunner.Execute(conn, """
            ;WITH n AS(SELECT TOP(129) ROW_NUMBER() OVER(ORDER BY a.object_id,b.object_id) i
                FROM sys.all_objects a CROSS JOIN sys.all_objects b)
            INSERT dbo.systems(contract_id,name,[order],heading,smr_amount,source_num)
            SELECT @contract,N'S1 header '+CONVERT(nvarchar(20),i),100000+i,
                N'heading '+CONVERT(nvarchar(20),i),CASE WHEN i%2=0 THEN NULL ELSE 1.125 END,
                CONVERT(nvarchar(20),i) FROM n;
            UPDATE child SET parent_id=parent.id
                FROM dbo.systems child CROSS JOIN dbo.systems parent
                WHERE child.contract_id=@contract AND parent.contract_id=@contract
                    AND ((child.name=N'S1 header 125' AND parent.name=N'S1 header 124')
                        OR (child.name IN(N'S1 header 127',N'S1 header 128') AND parent.name=N'S1 header 126'));
            """, ("@contract", p.LargeContract));
        var data = new SqlServerWorkspace.NewContractData("kp", "S1COPY", "", "S1 contract copy", null, null);
        var expectedRevision = p.Revision();
        long copy;
        object[] samples;
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        using (var trace = new F61NetworkSqlTrace(conn.Database, () => "contract_copy259_131systems"))
        {
            copy = SqlServerWorkspace.CopyContract(p.PilotConnection, p.LargeContract, data, expectedRevision);
            samples = trace.Samples.ToArray();
        }
        var allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        var commandCount = samples.Count(sample => JsonSerializer.SerializeToElement(sample).GetProperty("Kind").GetString() == "command");
        PilotRunner.Check(commandCount < 40, "Contract copy reverted to individual INSERT calls: " + commandCount);
        var output = Environment.GetEnvironmentVariable("GMC_SQL_CONCUR_OUT");
        if (!string.IsNullOrWhiteSpace(output)) File.WriteAllText(Path.Combine(output, "contract-copy-provider.json"),
            JsonSerializer.Serialize(new { Rows = 259, Systems = 131, Commands = commandCount, AllocatedBytes = allocatedBytes, ProviderSamples = samples }));
        PilotRunner.Check(PilotRunner.Long(conn, "SELECT COUNT_BIG(*) FROM dbo.systems WHERE contract_id=@id", ("@id", copy)) == 131 &&
            PilotRunner.Long(conn, "SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@id", ("@id", copy)) == 259,
            "Contract copy lost a section/row or copied purchase-only extras");
        PilotRunner.Check(PilotRunner.Long(conn, """
            SELECT COUNT_BIG(*) FROM dbo.positions dst JOIN dbo.systems sy ON sy.id=dst.system_id
            JOIN dbo.positions src ON src.name=dst.name AND src.system_id=@source
            WHERE sy.contract_id=@copy AND dst.parent_id IS NULL AND src.parent_id IS NULL
              AND dst.num=src.num AND dst.basis=src.basis AND dst.unit=src.unit AND dst.qty=src.qty
              AND CONVERT(binary(8),dst.price)=CONVERT(binary(8),src.price)
              AND CONVERT(binary(8),dst.purchase_price)=CONVERT(binary(8),src.purchase_price)
              AND CONVERT(varbinary(max),dst.note)=CONVERT(varbinary(max),src.note)
              AND dst.source_row=src.source_row AND dst.[order]=src.[order] AND dst.formulas=src.formulas
              AND dst.area_manual=src.area_manual AND dst.work_price=src.work_price
              AND dst.cost_note=src.cost_note AND dst.cost_color=src.cost_color
              AND dst.work_sell=src.work_sell AND dst.work_cost=src.work_cost
              AND JSON_VALUE(CASE WHEN ISJSON(dst.extra_json)=1 THEN dst.extra_json ELSE N'{}' END,'$.custom')=N'keep'
              AND CONVERT(bigint,JSON_VALUE(CASE WHEN ISJSON(dst.extra_json)=1 THEN dst.extra_json ELSE N'{}' END,'$.m2_sys'))=(SELECT id FROM dbo.systems WHERE contract_id=@copy AND name=N'S1 m2 origin')
              AND CONVERT(int,JSON_VALUE(CASE WHEN ISJSON(dst.extra_json)=1 THEN dst.extra_json ELSE N'{}' END,'$.m2_order'))=src.[order]
            """, ("@source", p.LargeSystem), ("@copy", copy)) == 129, "Copied root fields or cross-system area metadata changed");
        PilotRunner.Check(PilotRunner.Long(conn, """
            SELECT COUNT_BIG(*) FROM dbo.positions dst JOIN dbo.systems sy ON sy.id=dst.system_id
            JOIN dbo.positions parent ON parent.id=dst.parent_id AND parent.system_id=dst.system_id
            JOIN dbo.positions src ON src.system_id=@source AND src.name=dst.name
            JOIN dbo.positions source_parent ON source_parent.id=src.parent_id AND source_parent.name=parent.name
            WHERE sy.contract_id=@copy AND parent.parent_id IS NULL
            """, ("@source", p.LargeSystem), ("@copy", copy)) == 129, "In-batch child OUTPUT did not bind the exact new parent");
        PilotRunner.Check(PilotRunner.Long(conn, """
            SELECT COUNT_BIG(*) FROM dbo.positions dst JOIN dbo.systems sy ON sy.id=dst.system_id
            WHERE sy.contract_id=@copy AND sy.name=N'S1 m2 origin' AND dst.name=N'S1 origin row'
              AND CONVERT(bigint,JSON_VALUE(CASE WHEN ISJSON(dst.extra_json)=1 THEN dst.extra_json ELSE N'{}' END,'$.m2_sys'))=
                (SELECT id FROM dbo.systems WHERE contract_id=@copy AND name=N'S-10000')
            """, ("@copy", copy)) == 1, "A second source system was omitted or mapped back to the original document");
        PilotRunner.Check(PilotRunner.Long(conn, """
            SELECT COUNT_BIG(*) FROM dbo.systems dst JOIN dbo.systems src ON src.name=dst.name
            WHERE dst.contract_id=@copy AND src.contract_id=@source AND src.name LIKE N'S1 header %'
                AND dst.[order]=src.[order] AND dst.heading=src.heading AND dst.source_num=src.source_num
                AND (dst.smr_amount=src.smr_amount OR (dst.smr_amount IS NULL AND src.smr_amount IS NULL))
                AND ((dst.parent_id IS NULL AND src.parent_id IS NULL) OR EXISTS(
                    SELECT 1 FROM dbo.systems dp JOIN dbo.systems sp ON sp.name=dp.name
                    WHERE dp.id=dst.parent_id AND sp.id=src.parent_id AND dp.contract_id=@copy AND sp.contract_id=@source))
            """, ("@source", p.LargeContract), ("@copy", copy)) == 129,
            "Section batch lost header fields, NULL amounts or same/cross-batch parent mapping");
        // A malformed source cannot silently detach a child. Contract creation, audit and
        // already inserted destination systems must roll back with the failed copy.
        PilotRunner.Execute(conn, """
            UPDATE p SET parent_id=(SELECT TOP(1) id FROM dbo.positions WHERE system_id=@source AND name LIKE N'S1 child %' ORDER BY id)
              FROM dbo.positions p WHERE p.system_id=@source AND p.name=N'S1 child 129';
            """, ("@source", p.LargeSystem));
        var revision = p.Revision();
        var count = PilotRunner.Long(conn, "SELECT COUNT_BIG(*) FROM dbo.contracts");
        var audits = PilotRunner.Long(conn, "SELECT COUNT_BIG(*) FROM dbo.change_log");
        var rejected = false;
        try { SqlServerWorkspace.CopyContract(p.PilotConnection, p.LargeContract, data with { Name = "Must roll back" }, revision); }
        catch (DBConcurrencyException) { rejected = true; }
        PilotRunner.Check(rejected && p.Revision() == revision && PilotRunner.Long(conn, "SELECT COUNT_BIG(*) FROM dbo.contracts") == count &&
            PilotRunner.Long(conn, "SELECT COUNT_BIG(*) FROM dbo.change_log") == audits, "Malformed source partially created a copied document/audit/revision");
        PilotRunner.Execute(conn, """
            UPDATE p SET parent_id=(SELECT id FROM dbo.positions WHERE system_id=@origin AND name=N'S1 origin row')
              FROM dbo.positions p WHERE p.system_id=@source AND p.name=N'S1 child 129';
            """, ("@source", p.LargeSystem), ("@origin", origin.SystemId.Value));
        rejected = false;
        try { SqlServerWorkspace.CopyContract(p.PilotConnection, p.LargeContract, data with { Name = "Foreign parent must roll back" }, revision); }
        catch (DBConcurrencyException) { rejected = true; }
        PilotRunner.Check(rejected && p.Revision() == revision && PilotRunner.Long(conn, "SELECT COUNT_BIG(*) FROM dbo.contracts") == count &&
            PilotRunner.Long(conn, "SELECT COUNT_BIG(*) FROM dbo.change_log") == audits, "Cross-system child parent was silently rebound in a whole-contract projection");
        var headerOnly = SqlServerWorkspace.CopyContract(p.PilotConnection, p.LargeContract, data with { Name = "Header only" }, p.Revision(), withPositions: false);
        PilotRunner.Check(PilotRunner.Long(conn, "SELECT COUNT_BIG(*) FROM dbo.systems WHERE contract_id=@id", ("@id", headerOnly)) == 0,
            "Header-only copy unexpectedly read/copied malformed source rows");
    }
}
