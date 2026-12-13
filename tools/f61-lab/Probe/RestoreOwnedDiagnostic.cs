using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

internal static partial class Probe
{
    // Explicit recovery for this bounded two-client experiment only. Never called automatically.
    static void RestoreOwnedDiagnostic(DirectoryInfo root,DbConnection owned,Assembly sql,string master,string db,string statePath,string run)
    {
        run=Path.GetFullPath(run);
        if(!run.StartsWith(root.FullName+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new Exception("Recovery path outside lab");
        var metadata=JsonNode.Parse(File.ReadAllText(statePath))!.AsObject();
        var report=JsonNode.Parse(File.ReadAllText(Path.Combine(run,"result.json")))!;
        if(metadata["Role"]!.GetValue<string>()!="Write" || !metadata["Dirty"]!.GetValue<bool>() ||
            report["Database"]!.GetValue<string>()!=db || !report["Check"]!.GetValue<string>().StartsWith("TwoClient"))throw new Exception("Not the retained interrupted two-client diagnostic");
        var core=Assembly.Load("GmcSmeta.Core");var database=core.GetType("GmcSmeta.Core.Db.SqlServerDatabase")!;
        var snapshot=core.GetType("GmcSmeta.Core.Db.SqlServerUndo")!.GetMethods(All).Single(m=>m.Name=="Snapshot");
        string Snapshot(int doc){var a=snapshot.GetParameters().Select(p=>p.HasDefaultValue?p.DefaultValue:null).ToArray();a[0]=owned;a[1]=null;a[2]=doc;return (string)Get(snapshot.Invoke(null,a),"Canonical")!;}
        var builder=Activator.CreateInstance(sql.GetType("Microsoft.Data.SqlClient.SqlConnectionStringBuilder")!,master)!;
        builder.GetType().GetProperty("InitialCatalog")!.SetValue(builder,db);var cs=(string)Get(builder,"ConnectionString")!;
        var audits=new List<object>();
        for(var doc=1;doc<=2;doc++)
        {
            var file=doc==1?"snapshot-before.json":"snapshot-before-doc2.json";
            var expected=JsonNode.Parse(File.ReadAllText(Path.Combine(run,file)))!;var current=JsonNode.Parse(Snapshot(doc))!;
            if(expected["contract"]![0]!["id"]!.GetValue<int>()!=doc)throw new Exception("Recovery document mismatch");
            var count=report["Check"]!.GetValue<string>().StartsWith("TwoClientBurst")?30:2;
            var targetRows=expected["positions"]!.AsArray().Take(count).ToArray();var edits=new List<(long,string)>();
            foreach(var row in current["positions"]!.AsArray())
            {
                var id=row!["id"]!.GetValue<long>();var original=targetRows.SingleOrDefault(r=>r!["id"]!.GetValue<long>()==id);
                if(original is null || JsonNode.DeepEquals(original["purchase_price"],row["purchase_price"]))continue;
                var index=Array.IndexOf(targetRows,original);var allowed=(doc==1?410m:510m)+index;
                if(row["purchase_price"]?.GetValue<decimal>()!=allowed)throw new Exception("Cell is not the known synthetic diagnostic input");
                edits.Add((id,original["purchase_price"] is null?"":original["purchase_price"]!.GetValue<decimal>().ToString(CultureInfo.InvariantCulture)));
                row["purchase_price"]=original["purchase_price"]?.DeepClone();
            }
            if(!JsonNode.DeepEquals(expected,current))throw new Exception("Unexpected document differences; recovery refused");
            if(edits.Count>0)
            {
                var revision=database.GetMethod("Revision",All)!;var head=(string)revision.Invoke(null,new object[]{owned})!;
                var baseline=database.GetMethod("ReadCellWriteBaseline",All)!.Invoke(null,new object?[]{owned,null,doc,CancellationToken.None});
                if(head!=(string)revision.Invoke(null,new object[]{owned})!)throw new Exception("Recovery revision changed; no retry");
                var save=core.GetType("GmcSmeta.Core.Db.SqlServerCostSummary")!.GetMethods(All).Single(m=>m.Name=="SaveSummaryCells");
                var args=save.GetParameters().Select(p=>p.HasDefaultValue?p.DefaultValue:null).ToArray();
                args[0]=cs;args[1]=doc;args[2]=edits;args[3]="purchase_price";args[4]=head;
                args[Array.FindIndex(save.GetParameters(),p=>p.Name=="purchaseBaseline")]=baseline;
                var result=save.Invoke(null,args)!;if(!Equals(Get(result,"Saved"),true))throw new Exception("Owned recovery CAS rejected");
            }
            if(!JsonNode.DeepEquals(expected,JsonNode.Parse(Snapshot(doc))))throw new Exception("Recovery snapshot not restored");
            audits.Add(new{Document=doc,Targets=edits.Select(e=>e.Item1).ToArray(),Restored=true,Writer="existing SaveSummaryCells CAS"});
        }
        metadata["Dirty"]=false;metadata["DataRestored"]=true;metadata["LastRecovery"]=run;
        File.WriteAllText(Path.Combine(run,"explicit-recovery.json"),JsonSerializer.Serialize(audits));
        File.WriteAllText(statePath,metadata.ToJsonString(new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine("PASS: owned two-client diagnostic data restored exactly; database preserved");
    }
}
