using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

internal static partial class Probe
{
    static int SettingsJsonProbe(DirectoryInfo root, Assembly checks)
    {
        var product = Assembly.Load("GMC-Smeta-Next");
        var type = product.GetType("GmcSmeta.App.EstimateUiSettings")!;
        var load = type.GetMethod("LoadFromPath", All)!;
        var save = type.GetMethod("SaveToPath", All)!;
        var snapshot = type.GetMethod("Snapshot", All)!;
        var folder = Path.Combine(root.FullName, "Results", "GLM", "Step9", "settings-probes",
            DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffffffZ")+"-"+Environment.ProcessId);
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder,"estimate-ui.json");
        object Load(string p) => load.Invoke(null,new object[]{p})!;
        void Save(object value) => save.Invoke(value,new object[]{path});
        object? Property(object value,string name) => type.GetProperty(name)!.GetValue(value);
        void Set(object value,string name,object? v) => type.GetProperty(name)!.SetValue(value,v);
        int assertions = 0;
        void Require(bool ok,string message) { if(!ok) throw new Exception(message);assertions++; }
        // Fresh process, no serializer calls before this cold measurement.
        var clock=Stopwatch.StartNew();var cold=Load(path);var coldMs=clock.Elapsed.TotalMilliseconds;
        var properties=type.GetProperties(BindingFlags.Public|BindingFlags.Instance);
        foreach(var p in properties)
        {
            object? value = p.PropertyType == typeof(bool) ? !(bool)p.GetValue(cold)! :
                p.PropertyType == typeof(bool?) ? false :
                p.PropertyType == typeof(double) ? p.Name=="KsTreeWidth" ? 450d : 1.2d :
                p.PropertyType == typeof(List<int>) ? new List<int>{101,102} :
                p.PropertyType == typeof(List<string>) ? new List<string>{"Цена","Наименование"} :
                p.PropertyType == typeof(Dictionary<string,double>) ? new Dictionary<string,double>{{"Цена",147},{"Наименование",300}} :
                p.PropertyType == typeof(Dictionary<int,List<string>>) ? new Dictionary<int,List<string>>{{101,new(){"№","stage:42","Цена"}}} :
                throw new Exception("Uncovered setting type: "+p.Name);
            p.SetValue(cold,value);
        }
        void Parity(object settings)
        {
            var actual=(JsonObject)snapshot.Invoke(null,new[]{settings})!;
            var legacy=JsonSerializer.SerializeToNode(settings,type,new JsonSerializerOptions())!;
            Require(JsonNode.DeepEquals(actual,legacy),"Generated JSON differs from prior reflection serializer");
            Require(actual.Count==properties.Length,"Serialized settings schema changed");
        }
        Parity(cold);Set(cold,"PurchaseVisible",null);Parity(cold);
        var full=(JsonObject)snapshot.Invoke(null,new[]{cold})!;
        full["FutureUnknownField"]=true;File.WriteAllText(path,full.ToJsonString());
        var roundtrip=Load(path);Parity(roundtrip);
        Require(JsonNode.DeepEquals((JsonNode)snapshot.Invoke(null,new[]{cold})!,
            (JsonNode)snapshot.Invoke(null,new[]{roundtrip})!),"Nondefault collections/nullable roundtrip differs");
        var baseline=(JsonObject)type.GetField("_localBaseline",All)!.GetValue(roundtrip)!;
        ((Dictionary<string,double>)Property(roundtrip,"ColumnWidths")!)["Цена"]=151;
        Require(baseline["ColumnWidths"]!["Цена"]!.GetValue<double>()==147,"Baseline shares mutable settings collection");

        File.WriteAllText(path,"{}");var first=Load(path);var stale=Load(path);
        type.GetMethod("ChoosePurchaseVisibility",All)!.Invoke(first,new object[]{false});
        ((Dictionary<string,double>)Property(first,"ColumnWidths")!)["Цена"]=147;
        Set(first,"ColumnOrder",new List<string>{"№","Цена","Наименование"});
        Set(first,"HiddenColumns",new List<string>{"Примечание"});Save(first);
        Set(stale,"EstimateHintHidden",true);Save(stale);
        var merged=Load(path);
        Require(Equals(Property(merged,"PurchaseVisible"),false),"Stale save lost explicit purchase preference");
        Require(((Dictionary<string,double>)Property(merged,"ColumnWidths")!)["Цена"]==147 &&
            ((List<string>)Property(merged,"ColumnOrder")!).SequenceEqual(new[]{"№","Цена","Наименование"}) &&
            ((List<string>)Property(merged,"HiddenColumns")!).Contains("Примечание") &&
            Equals(Property(merged,"EstimateHintHidden"),true),"Stale settings instance lost unrelated edits");
        var a=Load(path);var b=Load(path);
        ((Dictionary<int,List<string>>)Property(a,"StageColumnOrders")!)[101]=new(){"№","stage:41"};Save(a);
        ((Dictionary<int,List<string>>)Property(b,"StageColumnOrders")!)[102]=new(){"Цена","stage:42"};Save(b);Save(a);
        var stages=(Dictionary<int,List<string>>)Property(Load(path),"StageColumnOrders")!;
        Require(stages.Count==2 && stages[101][1]=="stage:41" && stages[102][1]=="stage:42","Stale stage map lost independent document layout");
        type.GetMethod("ResetPurchaseVisibility",All)!.Invoke(a,null);Save(a);Save(b);
        Require(Property(Load(path),"PurchaseVisible") is null,"Stale save lost automatic purchase mode");

        File.WriteAllText(path,"{\"FontScale\":100,\"TableZoom\":-10,\"KsTreeWidth\":9000,\"ColumnWidths\":{\"Цена\":147,\"Bad\":90000},\"ColumnOrder\":null,\"StageColumnOrders\":null,\"StageModeKp\":null,\"HiddenColumns\":null}");
        var sanitized=Load(path);
        Require(Equals(Property(sanitized,"FontScale"),1d) && Equals(Property(sanitized,"TableZoom"),0.8d) &&
            Equals(Property(sanitized,"KsTreeWidth"),600d) && ((Dictionary<string,double>)Property(sanitized,"ColumnWidths")!).Count==1 &&
            Property(sanitized,"ColumnOrder") is List<string> && Property(sanitized,"StageColumnOrders") is Dictionary<int,List<string>> &&
            Property(sanitized,"StageModeKp") is List<int> && Property(sanitized,"HiddenColumns") is List<string>,"Normalization changed");
        File.WriteAllText(path,"null");Require(Equals(Property(Load(path),"FontScale"),1d),"Null root lost defaults");
        File.WriteAllText(path,"{invalid-json");Require(Equals(Property(Load(path),"FontScale"),1d) && !File.Exists(path) &&
            Directory.GetFiles(folder,"estimate-ui.json.corrupt-*").Length==1,"Corrupt file recovery changed");
        File.WriteAllText(path,"{\"TableZoom\":\"invalid-type\"}");Load(path);
        Require(!File.Exists(path) && Directory.GetFiles(folder,"estimate-ui.json.corrupt-*").Length==2,"Invalid property type recovery changed");
        var result=new {Status="PASS",ColdLoadMs=coldMs,Assertions=assertions,PublicProperties=properties.Length,
            App=Environment.GetEnvironmentVariable("GMC_F61_PROBE_APP"),FilesRetained=true};
        File.WriteAllText(Path.Combine(folder,"result.json"),JsonSerializer.Serialize(result));
        Console.WriteLine("SETTINGS_JSON_METRICS "+JsonSerializer.Serialize(result));
        Console.WriteLine("PASS: SETTINGS_JSON_PROBE_COMPLETE");return 0;
    }
}
