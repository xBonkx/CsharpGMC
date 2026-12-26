using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal static partial class SqlSummaryPriceExchange
{
    internal static bool SupportsLinkedSaleWorkbook(SqlFinancialGraphOriginal original,CostSummaryData data)
    {
        var owner=original.Identity;
        if(OnlyIndependentCompanyOwner(original))
            return CompanyFamilySaleRoots(original,data) is {Length:>0};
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

    internal static long[]? CompanyFamilySaleRoots(SqlFinancialGraphOriginal original,CostSummaryData data)
    {
        if(original.HistoricalSale is not null || !OnlyIndependentCompanyOwner(original) || data.Rows.Count is <1 or >MaxRows || !data.Rows.Any(row=>row.Kids))return null;
        var cells=original.Graph.Cells;
        var descendants=cells.Where(p=>p.Key is {Entity:SqlWriteEntity.Position,Field:"parent_id"} && p.Value.Value is long)
            .ToLookup(p=>(long)p.Value.Value!,p=>p.Key.Id);
        var shown=data.PlanComponents.ToLookup(c=>c.Parent);
        var selected=new List<long>();
        var seen=new HashSet<long>();
        foreach(var row in data.Rows)
        {
            if(row.Id<=0 || !seen.Add(row.Id) || row.Work!=EstimateStatistics.IsWorkName(row.Name))return null;
            if(row.Work)continue;
            // Keep the entire previously admitted ordinary company workbook
            // and add only native families proved from its current displayed
            // source. An unsupported component is never guessed from Kids.
            if(!row.Kids && !original.IndependentCompanyQuantities!.Contains(row.Id))continue;
            if(row is not {ProcurementIdentityKnown:true,NativeProcurementId:null,Fact:false,FactPrice:null} ||
                row.Supplier.Length!=0 || !row.Kids && row.ComponentCost!=0m)continue;
            if(!cells.TryGetValue(new(SqlWriteEntity.System,row.SystemId,"name"),out var section) ||
                section.Value is not string label)return null;
            if(!SqlFinancialGraphCommand.TryGetEditorEvidence(original,row.Id,"price",out var raw,out var formula) ||
                formula.Value is not null || raw.Value is not (null or double))continue;
            if(raw.Value is double amount && (!double.IsFinite(amount) || amount<0 || amount>(double)NumberText.MaxNumber))continue;
            var price=raw.Value is double native ? Money.FromDouble(native):(decimal?)null;
            if(!LinkedSaleRow(original,new(row.Id,row.SystemId,label,row.Name,row.Unit,price)) ||
                (price??0m)!=row.UPrice)return null;
            if(row.Kids)
            {
                var physical=descendants[row.Id].Order().ToArray();
                var projected=shown[row.Id].OrderBy(c=>c.Id).ToArray();
                if(physical.Length==0 || !physical.SequenceEqual(projected.Select(c=>c.Id)) ||
                    projected.Any(c=>c.System!=row.SystemId || c.Procurement is not null || c.Fact))continue;
            }
            selected.Add(row.Id);
        }
        var roots=selected.Order().ToArray();
        return SqlFinancialGraphCommand.CompanyFamilySaleChildren(original,roots) is null?null:roots;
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
        var company=OnlyIndependentCompanyOwner(original);
        var companyRoots=company?CompanyFamilySaleRoots(original,data):null;
        if(company && (companyRoots is null || basis.CompanyFamily is not {} family || family.Owner!=owner ||
            basis.LegalOwner!=owner || !companyRoots.SequenceEqual(family.Roots) ||
            SqlFinancialGraphCommand.CompanyFamilySaleChildren(original,companyRoots) is not {} childIds ||
            !childIds.SequenceEqual(family.Children.Select(c=>c.Id))))return null;
        if(!company && basis.CompanyFamily is not null)return null;
        var allowed=companyRoots?.ToHashSet();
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
            if(r.Work || allowed is not null && !allowed.Contains(r.Id)) continue;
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
        if(rows.Count==0 || companyRoots is not null && !rows.Select(r=>r.Id).Order().SequenceEqual(companyRoots)) return null;
        var stamp=OwnerStamp("s01-summary-linked-sale-1",server,database,original.FixtureNonce,cursor,
            owner.Dependencies().Append(new(new(SqlWriteEntity.Contract,owner.ContractId,"linked_sale_source"),SqlWriteValue.From(basis.Digest))));
        return new(owner.ContractId,owner.ObjectId,owner.Form,stamp,SqlLinkedFinancialGraph.Digest(original.Graph),
            rows.OrderBy(r=>r.Id).ToArray()){LinkedSale=basis};
    }

    internal static bool MatchesLinkedSaleRows(Source source,SqlFinancialGraphOriginal original,IReadOnlyDictionary<long,string> inputs,bool allowEmptyInputs=false)
    {
        if(source.Contract!=original.Identity.ContractId || source.Object!=original.Identity.ObjectId || source.Form!=original.Identity.Form ||
            source.Rows.Length is <1 or >MaxRows || (!allowEmptyInputs && inputs.Count==0) || inputs.Count>source.Rows.Length) return false;
        if(OnlyIndependentCompanyOwner(original))
        {
            var roots=source.Rows.Select(r=>r.Id).ToArray();
            if(source.LinkedSale?.CompanyFamily is not {} family || family.Owner!=original.Identity ||
                source.LinkedSale.LegalOwner!=original.Identity || !roots.SequenceEqual(family.Roots) ||
                SqlFinancialGraphCommand.CompanyFamilySaleChildren(original,roots) is not {} children ||
                !children.SequenceEqual(family.Children.Select(c=>c.Id)))return false;
        }
        else if(source.LinkedSale?.CompanyFamily is not null)return false;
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
        Source source,CancellationToken token,SqlTotalsArticleOriginal? directTransport=null)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        if(source.LinkedSale?.DirectTransportMasked!=(directTransport is not null))
            throw new SqlWriteDependencyException("Не подтверждена совмещённая транспортная книга.");
        var original=source.LinkedSale?.Original??throw new InvalidDataException("Нет исходных связанных цен книги.");
        var fresh=original.SummaryLink is not null
            ? SqlFinancialGraphCommand.ReadSummaryPlanBasis(conn,tx,original.FixtureNonce,source.Contract,
                original.Identity.ProtocolEpoch,null,token)
            : SqlFinancialGraphOriginal.Capture(conn,tx,source.Contract,original.FixtureNonce,allowNumberedMainPrice:original.IsNumberedMain,
                estimateCells:original.EstimateCells,token:token);
        return SqlFinancialGraphCommand.ReadLinkedSaleBasis(conn,tx,fresh,token,
            retainedCompanyFamily:source.LinkedSale!.CompanyFamily,directTransport:directTransport);
    }

    internal static bool MatchesLinkedSaleSource(Source source,SqlFinancialGraphCommand.LinkedSaleBasis fresh) =>
        source.LinkedSale is { } original && fresh.Original.Identity==original.Original.Identity &&
        fresh.Original.SummaryLink==original.Original.SummaryLink && fresh.Original.FixtureNonce==original.Original.FixtureNonce &&
        SqlLinkedFinancialGraph.Digest(fresh.Original.Graph)==source.Graph && original.Same(fresh);
}
