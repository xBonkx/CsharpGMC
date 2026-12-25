using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal static partial class SqlSummaryPriceExchange
{
    internal static bool SupportsLinkedSaleWorkbook(SqlFinancialGraphOriginal original,CostSummaryData data)
    {
        var owner=original.Identity;
        // The extra workbook role is issued only to the same legal/stage
        // owner already admitted by its native identity reader.
        return owner is {Schema32Fixture:true,Locked:false,Kind:"kp" or "main" or "dop"} &&
            original.HistoricalSale is null && original.Graph.OwnerId==owner.ContractId &&
            (owner.Kind=="kp" && owner.StageOf is null && !original.Graph.HasOtherContract && !data.Rows.Any(r=>r.Kids) ||
                original.SummaryLink is not null) &&
            !(owner.Kind=="kp" && owner.CompanyId is >0 && owner.StageOf is null && !original.Graph.HasOtherContract) &&
            (owner.Kind is "main" or "dop" || owner.StageOf is not null || original.Graph.HasOtherContract ||
                owner.Form is not ("" or "kp") || data.Rows.Any(r=>r.Kids) ||
                original.Graph.Cells.Keys.Any(k=>k.Entity is SqlWriteEntity.Act or SqlWriteEntity.ActLine)) &&
            data.Rows.Count is >0 and <=MaxRows;
    }

    private static bool LinkedSaleRow(SqlFinancialGraphOriginal original,Row row)
    {
        var cells=original.Graph.Cells;
        bool Is(SqlWriteEntity entity,long id,string field,object? v)=>cells.TryGetValue(new(entity,id,field),out var value) && value.MatchesNative(v);
        bool P(string field,object? v)=>Is(SqlWriteEntity.Position,row.Id,field,v);
        return row.Id>0 && row.System>0 && !string.IsNullOrWhiteSpace(row.Name) && !EstimateStatistics.IsWorkName(row.Name) &&
            P("system_id",row.System) && P("parent_id",null) && P("stage_src",null) && P("out_of_kp",false) &&
            P("name",row.Name) && (P("unit",row.Unit) || row.Unit.Length==0 && P("unit",null)) &&
            Is(SqlWriteEntity.System,row.System,"contract_id",original.Identity.ContractId) &&
            Is(SqlWriteEntity.System,row.System,"name",row.Section) &&
            SqlFinancialGraphCommand.TryGetEditorEvidence(original,row.Id,"price",out var prior,out var formula) && formula.Value is null &&
            row.Price is null or >=0m && row.Price is not >NumberText.MaxNumber &&
            prior.MatchesNative(row.Price is decimal price?(object)(double)price:null) &&
            (row.Price is not decimal d || decimal.Round(d,6)==d);
    }

    internal static Source? CaptureLinkedSale(SqlFinancialGraphCommand.LinkedSaleBasis basis,CostSummaryData data,
        SqlWriteFeedCursor cursor,string server,string database)
    {
        var original=basis.Original;var owner=original.Identity;
        if(!SupportsLinkedSaleWorkbook(original,data) || cursor.IsPartial || cursor.ProtocolEpoch!=owner.ProtocolEpoch ||
            data.Origin is not { } origin || origin.ContractId!=owner.ContractId ||
            !string.Equals(origin.Server,server,StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(origin.Database,database,StringComparison.OrdinalIgnoreCase)) return null;
        var cells=original.Graph.Cells;
        var parents=cells.Where(p=>p.Key is {Entity:SqlWriteEntity.Position,Field:"parent_id"} && p.Value.Value is long)
            .Select(p=>(long)p.Value.Value!).ToHashSet();
        var incoming=cells.Where(p=>p.Key is {Entity:SqlWriteEntity.Position,Field:"stage_src"} && p.Value.Value is long)
            .Select(p=>(long)p.Value.Value!).ToHashSet();
        bool Match(long id,string field,object? v)=>cells.TryGetValue(new(SqlWriteEntity.Position,id,field),out var n) && n.MatchesNative(v);
        var rows=new List<Row>();var seen=new HashSet<long>();
        foreach(var r in data.Rows)
        {
            if(r.Id<=0 || !seen.Add(r.Id) || r.Work!=EstimateStatistics.IsWorkName(r.Name) ||
                !Match(r.Id,"system_id",r.SystemId) || !Match(r.Id,"parent_id",null) ||
                !Match(r.Id,"name",r.Name) || !(Match(r.Id,"unit",r.Unit) || r.Unit.Length==0 && Match(r.Id,"unit",null))) return null;
            if(r.Work) continue;
            // Direct edits to inherited physical copies remain protected.
            // A component parent's sale is its own native price; components'
            // quantities/costs/prices remain part of the untouched full graph.
            if(!cells.TryGetValue(new(SqlWriteEntity.Position,r.Id,"stage_src"),out var stageSource)) return null;
            if(stageSource.Value is long || incoming.Contains(r.Id) && (owner.Kind!="kp" || owner.StageOf is not null)) continue;
            if(r.Kids!=parents.Contains(r.Id) || !cells.TryGetValue(new(SqlWriteEntity.System,r.SystemId,"name"),out var section) ||
                section.Value is not string label) return null;
            if(!SqlFinancialGraphCommand.TryGetEditorEvidence(original,r.Id,"price",out var native,out var formula) || formula.Value is not null) continue;
            if(native.Value is not (null or double) || native.Value is double n &&
                (!double.IsFinite(n) || n<0 || n>(double)NumberText.MaxNumber)) return null;
            decimal? price=native.Value is double raw ? Money.FromDouble(raw) : null;
            var row=new Row(r.Id,r.SystemId,label,r.Name,r.Unit,price);
            if(!LinkedSaleRow(original,row) || (price??0m)!=r.UPrice) return null;
            rows.Add(row);
        }
        if(rows.Count==0) return null;
        var stamp=OwnerStamp("s01-summary-linked-sale-1",server,database,original.FixtureNonce,cursor,
            owner.Dependencies().Append(new(new(SqlWriteEntity.Contract,owner.ContractId,"linked_sale_source"),SqlWriteValue.From(basis.Digest))));
        return new(owner.ContractId,owner.ObjectId,owner.Form,stamp,SqlLinkedFinancialGraph.Digest(original.Graph),
            rows.OrderBy(r=>r.Id).ToArray()){LinkedSale=basis};
    }

    internal static bool MatchesLinkedSaleRows(Source source,SqlFinancialGraphOriginal original,IReadOnlyDictionary<long,string> inputs)
    {
        if(source.Contract!=original.Identity.ContractId || source.Object!=original.Identity.ObjectId || source.Form!=original.Identity.Form ||
            source.Rows.Length is <1 or >MaxRows || inputs.Count is <1 || inputs.Count>source.Rows.Length) return false;
        var incoming=original.Identity.Kind=="kp" && original.Identity.StageOf is null?null:
            original.Graph.Cells.Where(c=>c.Key is {Entity:SqlWriteEntity.Position,Field:"stage_src"} && c.Value.Value is long)
                .Select(c=>(long)c.Value.Value!).ToHashSet();
        long previous=0;var edited=0;
        foreach(var row in source.Rows)
        {
            if(row.Id<=previous || incoming?.Contains(row.Id)==true || !LinkedSaleRow(original,row)) return false;
            previous=row.Id;
            if(!inputs.TryGetValue(row.Id,out var input)) continue;
            if(!decimal.TryParse(input,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var amount) ||
                amount<0 || amount>NumberText.MaxNumber || decimal.Round(amount,6)!=amount || (decimal)(double)amount!=amount ||
                PriceText(amount)!=input || row.Price==amount) return false;
            edited++;
        }
        return edited==inputs.Count;
    }

    internal static SqlFinancialGraphCommand.LinkedSaleBasis ReadLinkedSaleSource(SqlConnection conn,SqlTransaction tx,
        Source source,CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        var original=source.LinkedSale?.Original??throw new InvalidDataException("Нет исходных связанных цен книги.");
        var fresh=original.SummaryLink is not null
            ? SqlFinancialGraphCommand.ReadSummaryPlanBasis(conn,tx,original.FixtureNonce,source.Contract,
                original.Identity.ProtocolEpoch,null,token)
            : SqlFinancialGraphOriginal.Capture(conn,tx,source.Contract,original.FixtureNonce,allowNumberedMainPrice:original.IsNumberedMain,
                estimateCells:original.EstimateCells,token:token);
        return SqlFinancialGraphCommand.ReadLinkedSaleBasis(conn,tx,fresh,token);
    }

    internal static bool MatchesLinkedSaleSource(Source source,SqlFinancialGraphCommand.LinkedSaleBasis fresh) =>
        source.LinkedSale is { } original && fresh.Original.Identity==original.Original.Identity &&
        fresh.Original.SummaryLink==original.Original.SummaryLink && fresh.Original.FixtureNonce==original.Original.FixtureNonce &&
        SqlLinkedFinancialGraph.Digest(fresh.Original.Graph)==source.Graph && original.Same(fresh);
}
