using System.Text.Json;

namespace GmcSmeta.Core.Domain;

// Physical deletion requires positive proof that the entire historical payload
// uses a reviewed list/order shape. Unknown fields or nested reference shapes
// cannot silently become "unreferenced". Shared history parser still owns IDs.
internal static class AccessDirectoryDeleteHistoryShape
{
    private static InvalidDataException Bad()=>new("Unreviewed directory history payload; directory deletion refused.");
    private static void Fields(JsonElement item,Action<string,JsonElement> check)
    {
        if(item.ValueKind!=JsonValueKind.Object)throw Bad();
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var p in item.EnumerateObject())
        {
            if(!names.Add(p.Name))throw Bad();
            check(p.Name.ToLowerInvariant(),p.Value);
        }
    }
    private static void Text(JsonElement value){if(value.ValueKind!=JsonValueKind.String)throw Bad();}
    private static void Id(JsonElement value,bool optional=false)
    {if(optional&&value.ValueKind==JsonValueKind.Null)return;if(value.ValueKind!=JsonValueKind.Number||!value.TryGetInt64(out var id)||id<=0)throw Bad();}
    private static void GuidValue(JsonElement value)
    {if(value.ValueKind!=JsonValueKind.String||!Guid.TryParse(value.GetString(),out var id)||id==Guid.Empty)throw Bad();}
    private static void Rows(JsonElement value,bool person)
    {
        if(value.ValueKind!=JsonValueKind.Array)throw Bad();
        foreach(var row in value.EnumerateArray())Fields(row,(name,field)=>
        {
            if(name=="id"){Id(field);return;}
            if(person?(name is "fio" or "post" or "birth"):(name is "model" or "plate")){Text(field);return;}
            throw Bad();
        });
    }
    internal static void RequireList(JsonElement root)=>Fields(root,(name,value)=>
    {
        switch(name)
        {
            case "people":Rows(value,true);break;
            case "cars":Rows(value,false);break;
            case "intro":case "requisites":case "company":case "signer":Text(value);break;
            case "companyid":Id(value,optional:true);break;
            case "operationid":GuidValue(value);break;
            default:throw Bad();
        }
    });
    internal static void RequireOrder(JsonElement root)=>Fields(root,(name,value)=>
    {
        switch(name)
        {
            case "personid":case "person_id":Id(value);break;
            case "people":case "cars":if(value.ValueKind!=JsonValueKind.Array||value.GetArrayLength()!=0)throw Bad();break;
            case "person":case "number":case "intro":case "requisites":case "contractreference":Text(value);break;
            case "documentid":case "agreementid":case "agreementcompanyid":Id(value,optional:true);break;
            case "operationid":GuidValue(value);break;
            case "files":if(value.ValueKind!=JsonValueKind.Array)throw Bad();foreach(var file in value.EnumerateArray())Text(file);break;
            default:throw Bad();
        }
    });
}
