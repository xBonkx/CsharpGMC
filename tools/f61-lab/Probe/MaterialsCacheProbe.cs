using System.Data.Common;
using System.Reflection;
using System.Text.Json;

internal static partial class Probe
{
    static int MaterialsCacheProbe()
    {
        void Require(bool ok,string text) { if(!ok) throw new Exception(text);Console.WriteLine("PASS: "+text); }
        var cs=Environment.GetEnvironmentVariable("GMC_MATERIAL_UNDO_CONNECTION") ?? throw new Exception("Owned fixture required");
        var nonce=Environment.GetEnvironmentVariable("GMC_MATERIAL_UNDO_NONCE") ?? "";
        var sql=Assembly.Load("Microsoft.Data.SqlClient");var core=Assembly.Load("GmcSmeta.Core");
        using var conn=(DbConnection)Activator.CreateInstance(sql.GetType("Microsoft.Data.SqlClient.SqlConnection")!,cs)!;
        conn.Open();
        using(var guard=conn.CreateCommand())
        {
            guard.CommandText="SELECT COUNT(*) FROM dbo.__pilot_provenance WHERE token=@token AND database_name=DB_NAME() AND server_name=@@SERVERNAME";
            var p=guard.CreateParameter();p.ParameterName="@token";p.Value=nonce;guard.Parameters.Add(p);
            Require(nonce.Length==32 && conn.Database=="GmcSmetaPilot_E2E_"+nonce[..12] && Convert.ToInt32(guard.ExecuteScalar())==1,"CACHE fixture ownership");
        }
        var database=core.GetType("GmcSmeta.Core.Db.SqlServerDatabase")!;
        var materials=core.GetType("GmcSmeta.Core.Db.SqlServerCostSummary")!;
        var revision=database.GetMethod("Revision",All)!;
        var before=(string)revision.Invoke(null,new object[]{conn})!;
        var read=database.GetMethod("ReadCellWriteBaseline",All)!;
        var baseline=read.Invoke(null,new object?[]{conn,null,1,CancellationToken.None})!;
        var project=materials.GetMethod("TryMaterialsFromPublishedBaseline",All)!;
        var value=project.Invoke(null,new object?[]{baseline,1,before,before,CancellationToken.None});
        Require(value is not null,"CACHE full SQL image projected");
        var original=materials.GetMethods(All).Single(m=>m.Name=="MaterialsData" && m.GetParameters().Length==3 && m.GetParameters()[0].ParameterType.Name=="SqlConnection");
        var fromSql=original.Invoke(null,new object?[]{conn,1,CancellationToken.None});
        var options=new JsonSerializerOptions{IncludeFields=true};
        Require(JsonSerializer.Serialize(value,options)==JsonSerializer.Serialize(fromSql,options),"CACHE every DTO field/order equals SQL reader (including tuple fields)");
        Require(project.Invoke(null,new object?[]{baseline,1,before,"not-the-revision",CancellationToken.None}) is null,"CACHE stale revision falls back");
        Require(project.Invoke(null,new object?[]{baseline,2,before,before,CancellationToken.None}) is null,"CACHE other document falls back");
        Require(before==(string)revision.Invoke(null,new object[]{conn})!,"CACHE SQL revision unchanged through comparison");
        Console.WriteLine("MATERIALS_CACHE_PARITY "+JsonSerializer.Serialize(new{Positions=((System.Collections.ICollection)Get(value,"Positions")!).Count,AllFieldsEqual=true,RevisionStable=true}));
        Console.WriteLine("PASS: MATERIALS_CACHE_PROBE_COMPLETE");return 0;
    }
}
