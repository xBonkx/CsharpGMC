using System.Data;
using System.Security.Cryptography;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using Row = GmcSmeta.Core.Db.SqlEstimateIdentityOriginal.Row;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlEstimateIdentityCommand
{
    private const string ExcelReplaceKind = "excel_replace";
    internal const int MaxProvenFamilyComponents = 128;
    private sealed record ExcelReplacementFamily(IReadOnlyList<Row> Children, string Digest,
        IReadOnlyDictionary<long,long>? RetainedPlans=null,IReadOnlySet<long>? RetainedFacts=null,
        decimal? RetainedRootFact=null);
    private static readonly string[] ExcelReplaceFields = ["name","unit","qty","price","purchase_price","formulas","catalog_item_id"];
    private static readonly string[] ExcelReplaceWorkFields = [..ExcelReplaceFields,"work_cost","work_sell"];
    private static IReadOnlyList<string> ReplacementFields(Row row) => row.WorkScalarsCaptured?ExcelReplaceWorkFields:ExcelReplaceFields;
    internal sealed record ExcelReplacement(SqlServerDatabase.ReplaceUpdate Input, int Order)
    {
        // Legacy replacement uses an omitted price as "keep". The reviewed
        // Summary roundtrip may explicitly own clearing the nullable plan.
        internal bool ClearPurchase {get;init;}
        // Omitted scalar means keep; an explicit SqlWriteValue.From(null)
        // means clear. These are native Summary work fields, not formulas.
        internal SqlWriteValue? WorkCost {get;init;}
        internal SqlWriteValue? WorkSell {get;init;}
    }

    internal static bool SupportsExcelReplacement(SqlEstimateIdentityOriginal original, IReadOnlyList<long> ids)
    {
        if (ids.Count is < 1 or > PastedPositions.MaxRows || ids.Distinct().Count()!=ids.Count ||
            !SupportsExcelReplacementOwner(original))
            return false;
        return ReplacementFamily(original,ids) is not null;
    }

    // Shared native membership gate. The callers retain their own document,
    // financial and operation admission; this only proves the family shape.
    private static Row[]? ReplacementFamily(SqlEstimateIdentityOriginal original,IReadOnlyList<long> ids)
    {
        var chosen=ids.ToHashSet();
        foreach(var id in ids)
        {
            if (!original.Rows.TryGetValue(id,out var row) ||
                row is not {Parent:null,StageSource:null,SourceOwner:null,Outside:false} ||
                SqlEstimateIdentityOriginal.Summary(row) || row.System<=0) return null;
        }
        var children=ExcelReplacementChildren(original,chosen);
        if(children.Length>MaxProvenFamilyComponents || children.Any(r=>r.Id<=0 || r.System!=original.Rows[r.Parent!.Value].System ||
            r.StageSource is not null || r.SourceOwner is not null || r.Outside!=false || SqlEstimateIdentityOriginal.Summary(r)))
            return null;
        chosen.UnionWith(children.Select(r=>r.Id));
        return original.Rows.Values.Any(r=>r.StageSource is long stage && chosen.Contains(stage)) ? null : children;
    }

    private static Row[] ExcelReplacementChildren(SqlEstimateIdentityOriginal original,IReadOnlySet<long> chosen)
    {
        // Each row has one parent and a unique ID. Only roots enter the queue initially.
        var byParent=original.Rows.Values.Where(r=>r.Parent.HasValue).ToLookup(r=>r.Parent!.Value);
        var pending=new Queue<long>(chosen);
        var result=new List<Row>();
        while(pending.TryDequeue(out var parent))
            foreach(var child in byParent[parent])
            {
                result.Add(child);
                if(result.Count>MaxProvenFamilyComponents) return result.ToArray();
                pending.Enqueue(child.Id);
            }
        return result.OrderBy(r=>r.Id).ToArray();
    }

    // Match the estimate projection: roots by order then ID; each root is
    // followed by its subsections, then the next root. Within one section the
    // ordinary rows keep their native order; click order never chooses a pair.
    internal static void RequireExcelReplacementOrder(SqlEstimateIdentityOriginal original,
        IReadOnlyList<ExcelReplacement> replacements, SqlSectionOrderOriginal? sections)
    {
        var input=replacements.Select(r=>(Id:r.Input.PositionId,System:original.Rows[r.Input.PositionId].System,r.Order)).ToArray();
        var systems=input.Select(row=>row.System).ToHashSet();
        var rank=new Dictionary<long,int>();
        if(systems.Count>1)
        {
            if(sections is null || sections.Identity!=original.Owner)
                throw new SqlWriteDependencyException("Изменился исходный порядок разделов сметы.");
            var children=sections.Entries.ToLookup(entry=>entry.ParentId);
            var byId=sections.Entries.ToDictionary(entry=>entry.Id);
            if(systems.Any(system=>!byId.TryGetValue(system,out var entry) || entry.StageSource is not null ||
                entry.ParentId is long parent && byId[parent].StageSource is not null))
                throw new SqlWriteDependencyException("Не подтверждён состав выбранных разделов сметы.");
            foreach(var root in children[null].OrderBy(entry=>entry.Order).ThenBy(entry=>entry.Id))
            {
                rank.Add(root.Id,rank.Count);
                foreach(var child in children[root.Id].OrderBy(entry=>entry.Order).ThenBy(entry=>entry.Id))
                    rank.Add(child.Id,rank.Count);
            }
        }
        if(!input.SequenceEqual(input.OrderBy(row=>rank.GetValueOrDefault(row.System)).ThenBy(row=>row.Order).ThenBy(row=>row.Id)))
            throw new SqlWriteDependencyException("Пары Excel не соответствуют отображённому порядку выбранных строк.");
    }

    private void RequireExcelReplacementSections(SqlConnection conn,SqlTransaction tx,CancellationToken ct)
    {
        if(excelReplacementSections is { } shown &&
            !shown.SameScope(SqlSectionOrderOriginal.Read(conn,tx,original.Owner.ContractId,ct,
                estimateCells:excelReplacementTerms is not null)))
            throw new SqlWriteDependencyException("Порядок разделов изменился. Замена не подтверждена.");
    }

    private static string Key(Row row) => Catalog.Key(row.Name.Value as string ?? "", row.Unit.Value as string ?? "");

    internal static Row PlanExcelReplacement(Row row, SqlServerDatabase.ReplaceUpdate input,bool clearPurchase=false,
        SqlWriteValue? workCost=null,SqlWriteValue? workSell=null)
    {
        static bool ValidWork(SqlWriteValue? value)=>value?.Value is null || value.Value is double number &&
            double.IsFinite(number) && number is >=0 and <=1_000_000_000_000d;
        if(!ValidWork(workCost) || !ValidWork(workSell) || (workCost is not null || workSell is not null) && !row.WorkScalarsCaptured)
            throw InvalidReplacementTerms();
        if (clearPurchase && input.PurchasePrice is not null || input.PositionId!=row.Id || input.Name is {Length:0 or >2000} || input.Unit is {Length:>32} ||
            input.Qty is <0 || input.Price is <0 || input.PurchasePrice is <0)
            throw new SqlWriteDependencyException("Данные замены не прошли проверку.");
        static SqlWriteValue Number(SqlWriteValue current, decimal? value, bool nullIsZero)
        {
            if(value is null) return current;
            var old=current.Value is double d?Convert.ToDecimal(d):nullIsZero?0m:(decimal?)null;
            return old==value?current:SqlWriteValue.From((double)value.Value);
        }
        var result=row with
        {
            Name=input.Name is null?row.Name:SqlWriteValue.From(input.Name),
            Unit=input.Unit is null?row.Unit:SqlWriteValue.From(input.Unit),
            Quantity=Number(row.Quantity,input.Qty,true),
            Price=Number(row.Price,input.Price,true),
            Purchase=clearPurchase?SqlWriteValue.From(null):Number(row.Purchase,input.PurchasePrice,false),
            WorkCost=workCost??row.WorkCost,WorkSell=workSell??row.WorkSell
        };
        if (result==row) return row;
        if (string.IsNullOrWhiteSpace(result.Name.Value as string) || Key(result).Length>600)
            throw new SqlWriteDependencyException("Не подтверждено наименование для справочника.");
        try
        {
            var text=row.Formulas.Value as string;
            var formulas=string.IsNullOrWhiteSpace(text)?new JsonObject():
                JsonNode.Parse(text) as JsonObject??throw new InvalidDataException("Формулы не являются объектом.");
            var numeric=false;
            foreach(var field in new[]{"qty","price","purchase_price"})
                if (!Value(row,field).Equals(Value(result,field))) { formulas.Remove(field); numeric=true; }
            return numeric?result with {Formulas=SqlWriteValue.From(formulas.ToJsonString())}:result;
        }
        catch(JsonException error) { throw new SqlWriteDependencyException("Нельзя безопасно заменить формулы: "+error.Message); }
    }

    internal static Task<SqlWritePreparedCommand> PrepareExcelReplacementAsync(string connection,
        SqlEstimateIdentityOriginal original, SqlFinancialGraphOriginal financial, IReadOnlyList<ExcelReplacement> replacements,
        SqlWriteFeedCursor shown, Guid session, SqlSectionOrderOriginal? sections = null,Guid? operation=null) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(connection,original.Nonce,(conn,tx,ct)=>
        {
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:shown);
            var command=PrepareExcelReplacementInSnapshot(conn,tx,original,financial,replacements,shown,checkpoint,session,
                operation??Guid.NewGuid(),sections,ct);
            return SqlWriteExecutor.Prepare(command.Intent,command);
        },CancellationToken.None);

    internal static SqlEstimateIdentityCommand PrepareExcelReplacementInSnapshot(SqlConnection conn,SqlTransaction tx,
        SqlEstimateIdentityOriginal original,SqlFinancialGraphOriginal financial,IReadOnlyList<ExcelReplacement> replacements,
        SqlWriteFeedCursor shown,SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint,Guid session,Guid operation,
        SqlSectionOrderOriginal? sections,CancellationToken ct,SqlSummaryWorkbookRetainedProcurement? retainedProcurement=null,
        IReadOnlyDictionary<long,SqlSummaryWorkbookRetainedProcurement>? retainedProcurements=null,
        SqlSummaryWorkbookLegalTransportLink? legalTransport=null)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        if(legalTransport is not null && (retainedProcurement is not null || retainedProcurements is {Count:>0} ||
            !ExactLegalTransportLink(original.Owner,original.Nonce,operation,session,legalTransport)))
            throw InvalidReplacementTerms();
        var ids=replacements.Select(r=>r.Input.PositionId).Order().ToArray();
        if (!checkpoint.Cursor.IsCompletedContinuationOf(shown) ||
            !checkpoint.EnabledKinds.Contains(SqlSchema32NoteCommand.CommandKind) ||
            original.Owner!=financial.Identity || original.Owner.ProtocolEpoch!=shown.ProtocolEpoch ||
            !SupportsExcelReplacement(original,ids))
            throw new SqlWriteDependencyException("Не подтверждён исходный состав выбранных строк сметы.");
        RequireExcelReplacementOrder(original,replacements,sections);
        SqlWriteValue Native(long id,string field) => financial.Graph.Cells.TryGetValue(Target(id,field),out var value)
            ?value:throw new SqlWriteDependencyException("Нет исходных финансовых значений выбранных строк.");
        var before=new Dictionary<long,Row>(); var after=new Dictionary<long,Row>();
        foreach(var replacement in replacements)
        {
            var (input,order)=replacement;
            var old=original.Rows[input.PositionId] with {Price=Native(input.PositionId,"price"),
                Purchase=Native(input.PositionId,"purchase_price"),Order=SqlWriteValue.From(order)};
            if(replacement.WorkCost is not null || replacement.WorkSell is not null)
            {
                if(!LegacyExcelReplacementOwner(original.Owner) || original.Owner.CompanyId is not null ||
                    original.HasChildren(old.Id) ||
                    replacement.WorkCost is not null && !SqlFinancialGraphCommand.SupportsSummaryWork(financial,old.Id,"work_cost") ||
                    replacement.WorkSell is not null && !SqlFinancialGraphCommand.SupportsSummaryWork(financial,old.Id,"work_sell"))
                    throw InvalidReplacementTerms();
                old=old with {WorkScalarsCaptured=true,WorkCost=Native(old.Id,"work_cost"),WorkSell=Native(old.Id,"work_sell")};
            }
            if (order<0 || !old.Quantity.Equals(Native(old.Id,"qty")) || !old.Formulas.Equals(Native(old.Id,"formulas")))
                throw new SqlWriteDependencyException("Порядок или снимок цен не соответствует смете.");
            before.Add(old.Id,old); after.Add(old.Id,PlanExcelReplacement(old,input,replacement.ClearPurchase,
                replacement.WorkCost,replacement.WorkSell));
        }
        var terms=CaptureExcelReplacementTerms(conn,tx,original,financial,ids,shown,checkpoint.Cursor,ct,before,after,legalTransport);
        // The reviewed work fields are direct native scalars for independent
        // ordinary roots. A legal/linked money calculation requires its own
        // complete graph instead of this replacement projection.
        if(terms is not null && before.Values.Any(row=>row.WorkScalarsCaptured))throw InvalidReplacementTerms();
        var retarget=after.Values.Where(row=>!row.Name.Equals(before[row.Id].Name) ||
            !row.Unit.Equals(before[row.Id].Unit)).ToArray();
        var keys=ReadExcelReplacementCatalog(conn,tx,retarget.Select(Key).Distinct(StringComparer.Ordinal).ToArray(),ct,pin:false,allowMissing:true);
        foreach(var row in retarget) after[row.Id]=row with {Catalog=SqlWriteValue.From(keys[Key(row)])};
        if (after.Values.All(row=>row==before[row.Id])) throw new SqlWriteDependencyException("Нет изменений для замены.");
        var children=ExcelReplacementChildren(original,ids.ToHashSet());
        if(children.Length!=0 && checkpoint.Cursor.Version!=shown.Version)
            throw new SqlWriteDependencyException("Изменился исходный снимок комплектующих. Откройте замену заново.");
        var family=children.Length==0?null:new ExcelReplacementFamily(Array.AsReadOnly(children),
            ReadExcelReplacementFamily(conn,tx,original.Owner,children,ct,pin:false));
        var command=new SqlEstimateIdentityCommand(original,ExcelReplaceKind,ids,before,after,null,operation,session,
            excelReplacementSections:sections,excelReplacementFamily:family,excelReplacementTerms:terms);
        command.RequireExcelReplacementSections(conn,tx,ct);
        if(retainedProcurement is not null && (!LegacyExcelReplacementOwner(original.Owner) || original.Owner.CompanyId is not null ||
            family is not null || terms is not null || ids.Length!=1 || ids[0]!=retainedProcurement.PositionId))
            throw InvalidReplacementTerms();
        if(retainedProcurements is {Count:>0})
        {
            if(retainedProcurement is not null || !LegacyExcelReplacementOwner(original.Owner) || original.Owner.CompanyId is not null ||
                terms is not null || retainedProcurements.Any(pair=>pair.Key!=pair.Value.PositionId || !before.ContainsKey(pair.Key) ||
                    original.HasChildren(pair.Key)))throw InvalidReplacementTerms();
            var reviewed=retainedProcurements.ToDictionary(pair=>pair.Key,pair=>new SqlSummaryWorkbookRootNative(
                (long?)before[pair.Key].Catalog.Value,null,pair.Value,null));
            _=command.ReadExcelReplacementLeafEvidence(conn,tx,ct,pin:false,grouped:reviewed);
        }
        else _=command.ReadExcelReplacementLeafEvidence(conn,tx,ct,pin:false,retainedProcurement:retainedProcurement);
        return command;
    }

    private IEnumerable<SqlWriteScopeRequest> ExcelReplacementCatalogScopes() =>
        before.Values.Concat(after.Values).Select(row=>row.Catalog.Value).OfType<long>().Where(id=>id>0).Distinct().Select(id=>
            new SqlWriteScopeRequest(new(SqlWriteEntity.CatalogItem,id,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared));

    private static Dictionary<string,long> ReadExcelReplacementCatalog(SqlConnection conn,SqlTransaction tx,
        string[] keys,CancellationToken ct,bool pin,bool allowMissing=false)
    {
        var result=new Dictionary<string,long>(StringComparer.Ordinal);
        foreach(var group in keys.Chunk(128))
        {
            using var cmd=new SqlCommand {Connection=conn,Transaction=tx};
            for(var i=0;i<group.Length;i++) cmd.Parameters.Add("@k"+i,SqlDbType.NVarChar,600).Value=group[i];
            cmd.CommandText="SELECT wanted.i,c.id FROM (VALUES "+string.Join(",",Enumerable.Range(0,group.Length).Select(i=>$"({i},@k{i})"))+
                ") wanted(i,k) LEFT JOIN dbo.catalog_items c "+(pin?"WITH(UPDLOCK,HOLDLOCK,FORCESEEK) ":"")+
                "ON c.[key]=wanted.k ORDER BY wanted.i;";
            using var cancellation=SqlReadCancellation.Register(cmd,ct);
            using var reader=SqlReadCancellation.ExecuteReader(cmd,ct);
            for(var i=0;i<group.Length;i++)
                if(!reader.Read() || reader.GetInt32(0)!=i || (reader.IsDBNull(1)?!allowMissing:SqlInteger.ReadInt64(reader,1)<=0))
                    throw new SqlWriteDependencyException("Не все наименования найдены однозначно в справочнике. Замена отменена.");
                else result.Add(group[i],reader.IsDBNull(1)?0L:SqlInteger.ReadInt64(reader,1));
            if(reader.Read() || reader.NextResult()) throw new SqlWriteDependencyException("Неоднозначная номенклатура.");
        }
        return result;
    }

    internal static string ReadUnlinkedSaleWorkbookChildren(SqlConnection conn,SqlTransaction tx,SqlSectionIdentity owner,
        IReadOnlyList<Row> children,CancellationToken ct,bool pin) =>
        ReadExcelReplacementFamily(conn,tx,owner,children,ct,pin,unlinked:true);

    private static string ReadExcelReplacementFamily(SqlConnection conn,SqlTransaction tx,SqlSectionIdentity owner,
        IReadOnlyList<Row> children,CancellationToken ct,bool pin,bool unlinked=false,IReadOnlyDictionary<long,long>? retainedPlans=null,
        IReadOnlySet<long>? retainedFacts=null,decimal? retainedRootFact=null)
    {
        using var cmd=new SqlCommand {Connection=conn,Transaction=tx};
        cmd.Parameters.Add("@contract",SqlDbType.BigInt).Value=owner.ContractId;
        cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=owner.ObjectId;
        var childIds=children.Select(r=>r.Id).ToArray();
        var ids=childIds.Length==0?"NULL":BindExcelReplacementIds(cmd,childIds);
        var rootPlans=retainedPlans?.Keys.Except(childIds).ToArray()??[];
        var procurementIds=ids;
        var planTuple=retainedFacts is {Count:>0} ? SqlServerRateTransfer.RetainedBuyPlanAmountTuple :
            SqlServerRateTransfer.RetainedBuyPlanTuple;
        var planEligibility=retainedFacts is {Count:>0} ? planTuple+" AND "+SqlServerRateTransfer.RetainedBuyPlanNameEquality :
            SqlServerRateTransfer.CanonicalRetainedBuyPlan;
        if(rootPlans.Length!=0)
        {
            var extra=BindExcelReplacementIds(cmd,rootPlans,prefix:"retainedRoot");
            procurementIds=childIds.Length==0?extra:ids+","+extra;
            // SaveCellCore changes only the root name/unit/catalog. buy_name
            // is an independent retained purchase label, not a propagated
            // position name; q.* proves its exact unchanged native bytes.
            // Unchanged descendants and rate transfer keep name equality.
            planEligibility=planTuple+" AND (p.id IN ("+extra+") OR ("+
                SqlServerRateTransfer.RetainedBuyPlanNameEquality+"))";
        }
        var hold=pin?" WITH(ROWLOCK,HOLDLOCK,FORCESEEK)":"";
        // A root-only unit edit still uses the shared result shapes. Empty
        // child ranges need no forced index; the strict root guard owns them.
        var childHold=childIds.Length==0?"":hold;
        // Identity-only edits do not mutate a descendant's procurement. For
        // retained plans, include the canonical plan predicate and the exact
        // supplier directory row in the same full native digest. Do not filter
        // dirty/extra procurements out: the reader must reject any such row.
        var procurement=retainedPlans is null ? $"SELECT q.* FROM dbo.procurement q{hold} WHERE q.position_id IN ({ids}) ORDER BY q.id;" : $"""
            SELECT pr.*,sp.name AS supplier_name,
                CASE WHEN {planEligibility} THEN 1 ELSE 0 END AS clean_plan
            FROM dbo.procurement pr{hold} JOIN dbo.positions p{hold} ON p.id=pr.position_id
            LEFT JOIN dbo.suppliers sp{hold} ON sp.id=pr.supplier_id
            WHERE pr.position_id IN ({procurementIds}) ORDER BY pr.id;
            """;
        cmd.CommandText=$"""
            SELECT p.* FROM dbo.positions p{childHold} JOIN dbo.systems sy{childHold} ON sy.id=p.system_id
            WHERE sy.contract_id=@contract AND p.id IN ({ids}) AND p.out_of_kp=0 AND p.stage_src IS NULL
              AND NOT EXISTS(SELECT 1 FROM dbo.positions c{childHold} WHERE c.parent_id=p.id AND c.id NOT IN ({ids}))
              AND NOT EXISTS(SELECT 1 FROM dbo.positions c{childHold} WHERE c.stage_src=p.id)
            ORDER BY p.id;
            {procurement}
            SELECT m.*,CASE WHEN m.shipment_id IS NULL OR (h.object_id=@object AND h.fixed=0) THEN 1 ELSE 0 END AS allowed
            FROM dbo.movements m{childHold} LEFT JOIN dbo.shipments h{childHold} ON h.id=m.shipment_id
            WHERE m.position_id IN ({ids}) ORDER BY m.id;
            SELECT s.*,CASE WHEN h.object_id=@object AND h.fixed=0 THEN 1 ELSE 0 END AS allowed
            FROM dbo.shipment_lines s{childHold} LEFT JOIN dbo.shipments h{childHold} ON h.id=s.shipment_id
            WHERE s.position_id IN ({ids}) ORDER BY s.id;
            SELECT a.*,CASE WHEN h.contract_id=@contract AND h.signed = 0 THEN 1 ELSE 0 END AS allowed
            FROM dbo.act_lines a{childHold} LEFT JOIN dbo.acts h{childHold} ON h.id=a.act_id
            WHERE a.position_id IN ({ids}) ORDER BY a.id;
            """;
        using var cancel=SqlReadCancellation.Register(cmd,ct);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,ct);
        return ExcelFamilyDigest(reader,children,ct,unlinked,retainedPlans,retainedFacts,retainedRootFact);
    }

    internal static string ExcelFamilyDigest(System.Data.Common.DbDataReader reader,
        IReadOnlyList<Row> children,CancellationToken ct,bool unlinked=false,IReadOnlyDictionary<long,long>? retainedPlans=null,
        IReadOnlySet<long>? retainedFacts=null,decimal? retainedRootFact=null)
    {
        if(retainedPlans is not null && !unlinked || retainedFacts is not null &&
            (retainedFacts.Count==0 || retainedPlans is null || retainedFacts.Any(id=>!retainedPlans.ContainsKey(id))))
            throw new ArgumentException("Retained clean plans require identity-only proof.");
        var rootFacts=retainedFacts?.Except(children.Select(c=>c.Id)).ToArray()??[];
        if(rootFacts.Length!=(retainedRootFact.HasValue?1:0) || retainedRootFact is <0m)
            throw new ArgumentException("Exact retained root fact required.");
        using var hash=SHA256.Create();
        using var stream=new CryptoStream(Stream.Null,hash,CryptoStreamMode.Write);
        using var writer=new BinaryWriter(stream);
        var id=reader.GetOrdinal("id");
        var system=reader.GetOrdinal("system_id");
        var parent=reader.GetOrdinal("parent_id");
        var budget=new SqlFeedProjectionBudget();
        void Header()
        {
            if(reader.FieldCount is <3 or >128) throw new SqlWriteDependencyException("Не подтверждена структура комплектующих.");
            writer.Write(reader.FieldCount);
            for(var i=0;i<reader.FieldCount;i++)
            {
                writer.Write(reader.GetName(i));
                writer.Write(reader.GetDataTypeName(i));
            }
        }
        void WriteRow()
        {
            for(var i=0;i<reader.FieldCount;i++)
            {
                if(reader.GetFieldType(i)==typeof(string)) budget.Charge(reader,i);
                SqlNativeValueWitness.WriteEvidence(writer,reader,i,ct);
            }
        }
        Header();
        foreach(var child in children)
        {
            ct.ThrowIfCancellationRequested();
            if(!reader.Read() || SqlInteger.ReadInt64(reader,id)!=child.Id ||
                SqlInteger.ReadInt64(reader,system)!=child.System || reader.IsDBNull(parent) ||
                SqlInteger.ReadInt64(reader,parent)!=child.Parent)
                throw new SqlWriteDependencyException("Изменились состав или связи комплектующих; замена отменена.");
            WriteRow();
        }
        if(reader.Read()) throw new SqlWriteDependencyException("Не подтверждён весь состав комплектующих.");
        for(var set=0;set<4;set++)
        {
            if(!reader.NextResult()) throw new SqlWriteDependencyException("Нет снимка связей комплектующих.");
            Header();
            var count=0;
            var plans=set==0 && retainedPlans is not null ? new HashSet<long>() : null;
            while(reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                if(unlinked && (plans is null ||
                    !retainedPlans!.TryGetValue(SqlInteger.ReadInt64(reader,reader.GetOrdinal("position_id")),out var expected) ||
                    SqlInteger.ReadInt64(reader,reader.GetOrdinal("id"))!=expected ||
                    !plans.Add(expected) || reader.GetInt32(reader.GetOrdinal("clean_plan"))!=1))
                    throw new SqlWriteDependencyException("Комплектующая связана с изменённой закупкой, движением, выдачей или актом.");
                if(plans is not null && retainedFacts is not null)
                {
                    var position=SqlInteger.ReadInt64(reader,reader.GetOrdinal("position_id"));
                    var column=reader.GetOrdinal("cost_price");
                    var fact=reader.IsDBNull(column)?(double?)null:reader.GetDouble(column);
                    if(retainedFacts.Contains(position)!=fact.HasValue ||
                        fact is double raw && (!double.IsFinite(raw)||raw<0d) ||
                        rootFacts.Contains(position) && Money.FromDouble(fact!.Value)!=retainedRootFact)
                        throw new SqlWriteDependencyException("Изменился исходный факт закупки.");
                }
                if(set!=0 && reader.GetInt32(reader.FieldCount-1)!=1)
                    throw new SqlWriteDependencyException("Комплектующая связана с чужим, подписанным или закреплённым документом.");
                writer.Write(++count);
                WriteRow();
            }
            if(plans is not null && plans.Count!=retainedPlans!.Count)
                throw new SqlWriteDependencyException("Изменился исходный состав закупок комплектующих.");
            writer.Write(0);
        }
        if(reader.NextResult()) throw new SqlWriteDependencyException("Лишний снимок связей комплектующих.");
        writer.Flush();
        stream.FlushFinalBlock();
        return Convert.ToHexString(hash.Hash!);
    }

    private void RequireExcelReplacementFamily(SqlConnection conn,SqlTransaction tx,CancellationToken ct,bool pin)
    {
        if(excelReplacementFamily is { } family &&
            ReadExcelReplacementFamily(conn,tx,original.Owner,family.Children,ct,pin,unlinked:IsCostTabFamilyText,retainedPlans:family.RetainedPlans,
                retainedFacts:family.RetainedFacts,retainedRootFact:family.RetainedRootFact)!=family.Digest)
            throw new SqlWriteDependencyException("Данные комплектующих изменились; замена отменена.");
    }

    private Dictionary<long,(SqlWriteValue Note,SqlWriteValue Source)> ReadExcelReplacementLeafEvidence(
        SqlConnection conn,SqlTransaction tx,CancellationToken ct,bool pin,SqlSummaryWorkbookCreatedProcurement? ownProcurement=null,
        SqlSummaryWorkbookRetainedProcurement? retainedProcurement=null,
        IReadOnlyDictionary<long,SqlSummaryWorkbookRootNative>? grouped=null)
    {
        if(grouped is not null && (ownProcurement is not null || retainedProcurement is not null))throw InvalidReplacementTerms();
        if(ownProcurement is not null && (retainedProcurement is not null || selected.Length!=1 || selected[0]!=ownProcurement.PositionId ||
            ownProcurement.ProcurementId<=0 || ownProcurement.SupplierId<=0))
            throw InvalidReplacementTerms();
        if(retainedProcurement is not null && (selected.Length!=1 || selected[0]!=retainedProcurement.PositionId ||
            retainedProcurement.ProcurementId<=0 || SqlMaterialSupplierCreateCommand.ReadWorkbookRetainedProcurement(conn,tx,
                retainedProcurement.PositionId,ct)!=retainedProcurement))
            throw InvalidReplacementTerms();
        // A grouped witness authorises only the exact physical procurement
        // of each reviewed root. All other selected roots still prove absence.
        if(grouped is not null)
            foreach(var (id,proof) in grouped)
            {
                if(!selectedIds.Contains(id) || proof.Created is not null && proof.Retained is not null ||
                    proof.Created is {} created && (created.PositionId!=id || created.ProcurementId<=0 || created.SupplierId<=0) ||
                    proof.Retained is {} retained && (retained.PositionId!=id || retained.ProcurementId<=0 ||
                        SqlMaterialSupplierCreateCommand.ReadWorkbookRetainedProcurement(conn,tx,id,ct)!=retained))
                    throw InvalidReplacementTerms();
            }
        var result=new Dictionary<long,(SqlWriteValue,SqlWriteValue)>();
        foreach(var chunk in selected.Chunk(128))
        {
            using var cmd=new SqlCommand {Connection=conn,Transaction=tx};
            var ids=BindExcelReplacementIds(cmd,chunk);
            var hold=pin?" WITH(HOLDLOCK)":"";
            // The matching family is checked separately, including the exact
            // parent, owner and all native values. Never ignore an extra edge.
            var knownChildren=excelReplacementFamily is not { } family?"":" AND q.id NOT IN ("+
                BindExcelReplacementIds(cmd,family.Children.Select(r=>r.Id).ToArray(),prefix:"child")+")";
            var incoming=excelReplacementTerms is {Dependent:true} terms
                ? ReplacementIncomingStages(terms.Graph,chunk.ToHashSet()) : [];
            // The default guard remains absolute. The linked workbook may
            // witness only one own created row and no other incoming procurement.
            var procurement="AND NOT EXISTS(SELECT 1 FROM dbo.procurement q"+hold+" WHERE q.position_id=p.id) ";
            if(ownProcurement is not null || retainedProcurement is not null)
            {
                long expectedId=ownProcurement?.ProcurementId??retainedProcurement!.ProcurementId;
                long? expectedSupplier=ownProcurement?.SupplierId??retainedProcurement?.Supplier?.Id;
                cmd.Parameters.Add("@ownProcurement",SqlDbType.BigInt).Value=expectedId;
                cmd.Parameters.Add("@ownSupplier",SqlDbType.BigInt).Value=(object?)expectedSupplier??DBNull.Value;
                procurement="AND EXISTS(SELECT 1 FROM dbo.procurement q"+hold+
                    " WHERE q.position_id=p.id AND q.id=@ownProcurement AND "+
                    (retainedProcurement is null ? "q.supplier_id=@ownSupplier" :
                        "(q.supplier_id=@ownSupplier OR (q.supplier_id IS NULL AND @ownSupplier IS NULL))")+") "+
                    "AND NOT EXISTS(SELECT 1 FROM dbo.procurement q"+hold+
                    " WHERE q.position_id=p.id AND q.id<>@ownProcurement) ";
            }
            if(grouped is not null)
            {
                var allowed=chunk.Where(id=>grouped.TryGetValue(id,out var proof) && (proof.Created is not null || proof.Retained is not null)).ToArray();
                if(allowed.Length>0)
                {
                    var tuples=new string[allowed.Length];
                    for(int i=0;i<allowed.Length;i++)
                    {
                        var id=allowed[i];var root=grouped[id];
                        cmd.Parameters.Add("@groupRoot"+i,SqlDbType.BigInt).Value=id;
                        cmd.Parameters.Add("@groupPurchase"+i,SqlDbType.BigInt).Value=root.Created?.ProcurementId??root.Retained!.ProcurementId;
                        cmd.Parameters.Add("@groupSupplier"+i,SqlDbType.BigInt).Value=(object?)(root.Created?.SupplierId??root.Retained?.Supplier?.Id)??DBNull.Value;
                        tuples[i]=$"(@groupRoot{i},@groupPurchase{i},@groupSupplier{i})";
                    }
                    var allowedRows="(VALUES "+string.Join(",",tuples)+") own(position_id,procurement_id,supplier_id)";
                    const string match="q.position_id=own.position_id AND q.id=own.procurement_id AND "+
                        "(q.supplier_id=own.supplier_id OR (q.supplier_id IS NULL AND own.supplier_id IS NULL))";
                    procurement="AND NOT EXISTS(SELECT 1 FROM dbo.procurement q"+hold+
                        " WHERE q.position_id=p.id AND NOT EXISTS(SELECT 1 FROM "+allowedRows+" WHERE "+match+")) "+
                        "AND NOT EXISTS(SELECT 1 FROM "+allowedRows+" WHERE own.position_id=p.id AND NOT EXISTS("+
                        "SELECT 1 FROM dbo.procurement q"+hold+" WHERE "+match+")) ";
                }
            }
            cmd.CommandText="SELECT p.id,p.note,p.source_row FROM dbo.positions p WHERE p.id IN ("+ids+") "+
                "AND NOT EXISTS(SELECT 1 FROM dbo.positions q"+hold+" WHERE (q.parent_id=p.id"+knownChildren+")"+
                (incoming.Length==0?" OR q.stage_src=p.id":"")+") "+
                (excelReplacementTerms is {Dependent:true}?"":"AND NOT EXISTS(SELECT 1 FROM dbo.act_lines a"+hold+" WHERE a.position_id=p.id) ")+
                procurement+
                "AND NOT EXISTS(SELECT 1 FROM dbo.movements m"+hold+" WHERE m.position_id=p.id) "+
                "AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines s"+hold+" WHERE s.position_id=p.id) ORDER BY p.id;"+
                (incoming.Length==0?"":" SELECT q.id,q.stage_src FROM dbo.positions q"+hold+
                    " WHERE q.stage_src IN ("+ids+") ORDER BY q.id;");
            using var cancellation=SqlReadCancellation.Register(cmd,ct);
            using var reader=SqlReadCancellation.ExecuteReader(cmd,ct);
            var budget=new SqlFeedProjectionBudget();
            foreach(var id in chunk)
            {
                if(!reader.Read() || SqlInteger.ReadInt64(reader,0)!=id)
                    throw new SqlWriteDependencyException("Выбранная строка исчезла либо связана с комплектующими, этапом, закупкой или актом.");
                budget.Charge(reader,1);
                result.Add(id,(SqlWriteValue.From(reader.IsDBNull(1)?null:reader.GetString(1)),
                    SqlWriteValue.From(reader.IsDBNull(2)?null:reader.GetValue(2))));
            }
            if(reader.Read() || reader.NextResult()!=(incoming.Length!=0))
                throw new InvalidDataException("Не подтверждён состав заменяемых строк.");
            // All incoming references, including those outside the owner's
            // graph, are matched to the retained stage rows; no broad exemption.
            if(incoming.Length!=0)RequireReplacementIncomingStages(reader,incoming,ct);
        }
        return result;
    }

    internal static void RequireReplacementIncomingStages(System.Data.Common.DbDataReader reader,
        IReadOnlyList<(long Id,long Source)> incoming,CancellationToken token)
    {
        foreach(var (id,source) in incoming)
        {
            token.ThrowIfCancellationRequested();
            if(!reader.Read() || SqlInteger.ReadInt64(reader,0)!=id || SqlInteger.ReadInt64(reader,1)!=source)
                throw new SqlWriteDependencyException("Изменился состав связанных этапов замены.");
        }
        if(reader.Read() || reader.NextResult())throw new SqlWriteDependencyException("Появилась лишняя связь этапа замены.");
    }

    private static string BindExcelReplacementIds(SqlCommand cmd,long[] ids,string prefix="i")
    {
        for(var i=0;i<ids.Length;i++) cmd.Parameters.Add("@"+prefix+i,SqlDbType.BigInt).Value=ids[i];
        return string.Join(",",Enumerable.Range(0,ids.Length).Select(i=>"@"+prefix+i));
    }

    private bool GeneratedExcelCatalog(long id) =>
        before[id].Catalog.Value is 0L || after[id].Catalog.Value is 0L;

    internal static CatalogDelta ReverseExcelCatalog(CatalogDelta plan,CatalogDelta witness)
    {
        static bool Matches(long? expected,long? actual) => expected==0 ? actual>0 : actual==expected;
        if(!Matches(plan.Before,witness.After) || !Matches(plan.After,witness.Before))
            throw new SqlWriteDependencyException("Изменилась привязка каталога в исходной замене.");
        return new(witness.After,witness.Before);
    }

    private sealed class ExcelReplacementExecution(SqlEstimateIdentityCommand command,SqlTransaction transaction,
        Dictionary<long,CatalogDelta> catalogs,IGrouping<string,Row>[] pending) : SqlSummaryWorkbookPart.Prepared
    {
        internal readonly SqlEstimateIdentityCommand Command=command;
        internal readonly SqlTransaction Transaction=transaction;
        internal readonly Dictionary<long,CatalogDelta> Catalogs=catalogs;
        internal readonly IGrouping<string,Row>[] Pending=pending;
        internal Dictionary<long,(SqlWriteValue Note,SqlWriteValue Source)> Leaves {get;set;}=null!;
        internal bool Applied {get;set;}
        internal SqlSummaryWorkbookSupplierLink? Link {get;set;}
        internal SqlSummaryWorkbookRetainedLink? RetainedLink {get;set;}
        internal SqlSummaryWorkbookRetainedNative? RetainedPreimage {get;set;}
        internal IReadOnlyDictionary<long,SqlSummaryWorkbookRootLink>? RootLinks {get;set;}
        internal IReadOnlyDictionary<long,SqlSummaryWorkbookRootNative>? RootPreimages {get;set;}
        internal bool Removing {get;set;}
    }

    private ExcelReplacementExecution PrepareExcelReplacementExecution(SqlConnection conn,SqlTransaction tx,
        byte[]? previousPartProof=null,SqlSummaryWorkbookCreatedProcurement? ownProcurement=null,
        SqlSummaryWorkbookRetainedProcurement? retainedProcurement=null,
        IReadOnlyDictionary<long,SqlSummaryWorkbookRootNative>? grouped=null)
    {
        if(!IsExcelReplacement || previous is null && previousPartProof is not null)
            throw InvalidReplacementTerms();
        using (var slot=new SqlCommand(SqlWriteGeneratedIds.RequireFixtureColumnSql,conn,tx)) slot.ExecuteNonQuery();
        long? CatalogId(Row row)=>(long?)row.Catalog.Value;
        var catalogs=selected.ToDictionary(id=>id,id=>new CatalogDelta(CatalogId(before[id]),CatalogId(after[id])));
        // A zero in the prepared plan denotes a key absent from the snapshot.
        // Generated IDs live in the receipt, never in the immutable input cells.
        if(previous is { } history)
        {
            var witness=previousPartProof is null ? ReadProof(conn,tx,history,default) :
                DecodeProof(previousPartProof,history);
            foreach(var id in selected)
                catalogs[id]=ReverseExcelCatalog(catalogs[id],witness[id]);
        }
        var pending=after.Values.Where(row=>catalogs[row.Id].After==0).GroupBy(Key,StringComparer.Ordinal)
            .OrderBy(group=>group.Key,StringComparer.Ordinal).ToArray();
        var state=new ExcelReplacementExecution(this,tx,catalogs,pending);
        RequireExcelReplacementSections(conn,tx,default);
        RequireExcelReplacementTerms(conn,tx,default);
        RequireCurrent(conn,tx,before,catalogs.ToDictionary(p=>p.Key,p=>p.Value.Before),default);
        state.Leaves=ReadExcelReplacementLeafEvidence(conn,tx,default,pin:true,ownProcurement,retainedProcurement,grouped);
        RequireExcelReplacementFamily(conn,tx,default,pin:true);
        RequireReplacementCatalog(conn,tx,state,default);
        return state;
    }

    private void RequireReplacementCatalog(SqlConnection conn,SqlTransaction tx,ExcelReplacementExecution state,CancellationToken token)
    {
        var catalogs=state.Catalogs;
        var known=selected.Where(id=>!before[id].Name.Equals(after[id].Name) ||
            !before[id].Unit.Equals(after[id].Unit)).SelectMany(id=>new[]{
                (Row:before[id],Id:catalogs[id].Before),(Row:after[id],Id:catalogs[id].After)})
            .Where(entry=>entry.Id.HasValue).ToArray();
        var keys=ReadExcelReplacementCatalog(conn,tx,known.Select(entry=>Key(entry.Row)).Distinct(StringComparer.Ordinal).ToArray(),
            token,pin:true,allowMissing:state.Pending.Length!=0);
        if(known.Any(entry=>entry.Id!=keys[Key(entry.Row)]))
            throw new SqlWriteDependencyException("Привязка справочника изменилась. Замена отменена.");
    }

    private void RequireReplacementPhase(SqlConnection conn,SqlTransaction tx,ExcelReplacementExecution state,bool applied)
    {
        if(!ReferenceEquals(state.Command,this) || !ReferenceEquals(state.Transaction,tx) ||
            !ReferenceEquals(tx.Connection,conn) || state.Applied!=applied)
            throw new InvalidOperationException("The exact prepared replacement phase is required.");
    }

    private SqlWriteReceipt ExecuteExcelReplacement(SqlConnection conn,SqlTransaction tx,ExcelReplacementExecution state)
    {
        RequireReplacementPhase(conn,tx,state,applied:false);
        state.Applied=true; // no retry with the old preparation, even after an error
        var catalogs=state.Catalogs;
        var pending=state.Pending;
        var intent=Intent;
        foreach(var group in pending)
        {
            var sample=group.First();
            var catalogId=SqlServerDatabase.ResolveCellCatalog(conn,tx,group.Key,(string)sample.Name.Value!,
                sample.Unit.Value as string??"",owned:true);
            foreach(var row in group) catalogs[row.Id]=catalogs[row.Id] with {After=catalogId};
        }
        var effects=intent.Changes.Where(change=>change.Target.Entity==SqlWriteEntity.Position && !change.Expected.Equals(change.Desired))
            .Concat(selected.Where(GeneratedExcelCatalog).Select(id=>new SqlWriteChange(Target(id,"catalog_item_id"),
                SqlWriteValue.From(catalogs[id].Before),SqlWriteValue.From(catalogs[id].After)))).ToArray();
        foreach(var group in effects.GroupBy(c=>c.Target.Id).GroupBy(row=>string.Join(",",row.Select(c=>c.Target.Field))))
        {
            var columns=group.First().Select(c=>c.Target.Field).ToArray();
            foreach(var rows in group.Chunk(128))
            {
                using var cmd=new SqlCommand {Connection=conn,Transaction=tx};
                var ids=BindExcelReplacementIds(cmd,rows.Select(row=>row.Key).ToArray());
                var tuples=new string[rows.Length];
                for(var i=0;i<rows.Length;i++)
                {
                    var fields=new List<string>();
                    foreach(var change in rows[i])
                    {
                        var field=change.Target.Field;
                        var name="@"+field+i;
                        var type=field is "name" or "unit" or "formulas" ? SqlDbType.NVarChar :
                            field=="catalog_item_id"?SqlDbType.BigInt:SqlDbType.Float;
                        cmd.Parameters.Add(name,type,type==SqlDbType.NVarChar?-1:0).Value=change.Desired.Value??DBNull.Value;
                        fields.Add(name);
                    }
                    tuples[i]="(@i"+i+","+string.Join(",",fields)+")";
                }
                cmd.CommandText="UPDATE p SET "+string.Join(",",columns.Select(f=>"["+f+"]=e.["+f+"]"))+
                    " FROM dbo.positions p JOIN (VALUES "+string.Join(",",tuples)+") e(id,"+
                    string.Join(",",columns.Select(f=>"["+f+"]"))+") ON e.id=p.id WHERE p.id IN ("+ids+");";
                if(SqlDmlCount.Execute(cmd)!=rows.Length) throw new SqlWriteDependencyException("Замена строк записана не полностью.");
            }
        }
        if(excelReplacementTerms is {Terminal:{} terminal} terms)
        {
            // Same typed raw price effect for forward/own inverse. Never
            // replay a displayed position price into historical draft lines.
            SqlLinkedFinancialGraph.RestoreChanges(conn,tx,terminal,terms.Graph);
            if(previous is null)SqlServerDatabase.SyncActWork(conn,tx,terms.RecalculateActs??[]);
        }
        SqlServerDatabase.LogPositionChanges(conn,tx,original.Owner.ContractId,original.Owner.ObjectId,"update",
            effects.GroupBy(c=>c.Target.Id).Select(row=>(row.Key,
                (previous is null?"Замена из Excel: ":"История замены из Excel: ")+string.Join("; ",row.Select(c=>
                    c.Target.Field+": «"+Convert.ToString(c.Expected.Value,CultureInfo.InvariantCulture)+"» → «"+
                    Convert.ToString(c.Desired.Value,CultureInfo.InvariantCulture)+"»")))));
        return new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
            {GeneratedIdentity=EncodeProof(catalogs)};
    }

    private void RequireWorkbookReplacementOwner()
    {
        // A composed ordinary workbook may not borrow the specialised
        // standalone legal/stage peer projection. Nor can an identity part
        // silently acquire a procurement on its own selected physical row.
        if(!IsExcelReplacement || resize is not null || !LegacyExcelReplacementOwner(original.Owner) ||
            original.Owner is not {Schema32Fixture:true,CompanyId:null,ParentKind:null,ParentBaseId:null,AnnexNumber:""} ||
            excelReplacementTerms is not null)
            throw InvalidReplacementTerms();
    }

    internal SqlSummaryWorkbookPart AsWorkbookPart()
    {
        RequireWorkbookReplacementOwner();
        return new WorkbookReplacementPart(this);
    }

    internal SqlSummaryWorkbookPart AsGroupedWorkbookPart()=>AsWorkbookPart();

    internal SqlSummaryWorkbookPart AsRetainedWorkbookPart(SqlMaterialSupplierAbsence identityBefore,long? beforeCatalogId,
        SqlSummaryWorkbookRetainedProcurement retained)
    {
        RequireWorkbookReplacementOwner(); // identical admission for both workbook identity parts
        if(previous is not null || selected.Length!=1 || excelReplacementFamily is not null)throw InvalidReplacementTerms();
        var old=before[selected[0]]; var next=after[selected[0]];
        var link=new SqlSummaryWorkbookRetainedLink(retained,identityBefore,old,beforeCatalogId,
            (string)next.Name.Value!, (string)next.Unit.Value!, (long?)next.Catalog.Value);
        var part=new RetainedWorkbookReplacementPart(this,link,reversing:false);
        if(!part.MatchesRetainedLink(link,false))throw InvalidReplacementTerms();
        return part;
    }

    private bool MatchesLegalWorkbookTransport(SqlSummaryWorkbookLegalTransportLink link)
    {
        if(!IsExcelReplacement || resize is not null ||
            excelReplacementTerms is not {Dependent:false,Terminal:null,Transport:{} transport} ||
            !ExactLegalTransportLink(original.Owner,Nonce,Intent.OperationId,Intent.ClientSessionId,link))return false;
        return transport.Changes.SequenceEqual(link.NativeTransport.Intent.Changes) &&
            transport.MaskedPeerDigest==link.MaskedPeerDigest &&
            SqlTotalsArticleCommand.SameLegalMixedTransportHeader(transport.Before,link.Before) &&
            SqlTotalsArticleCommand.SameLegalMixedTransportHeader(transport.After,link.After) &&
            excelReplacementTerms.Graph.Cells.TryGetValue(link.Amount.Target,out var beforeAmount) && beforeAmount.Equals(link.Amount.Expected) &&
            transport.AfterGraph.Cells.TryGetValue(link.Amount.Target,out var afterAmount) && afterAmount.Equals(link.Amount.Desired);
    }

    internal SqlSummaryWorkbookPart AsLegalTransportWorkbookPart(SqlSummaryWorkbookLegalTransportLink link)
    {
        if(!MatchesLegalWorkbookTransport(link))throw InvalidReplacementTerms();
        return new LegalTransportWorkbookReplacementPart(this,link);
    }

    private sealed class LegalTransportWorkbookReplacementPart(SqlEstimateIdentityCommand command,
        SqlSummaryWorkbookLegalTransportLink link) : WorkbookReplacementPart(command),ISqlSummaryWorkbookLegalIdentityPart
    {
        public SqlSummaryWorkbookLegalTransportLink LegalTransportLink=>link;
        public bool MatchesLegalTransport(SqlSummaryWorkbookLegalTransportLink other) =>
            ReferenceEquals(link,other) && command.MatchesLegalWorkbookTransport(other);

        internal override SqlSummaryWorkbookPart CreateInverse(Guid session,SqlWriteExecutionResult confirmedPart,Guid operation) =>
            throw InvalidReplacementTerms(); // requires the exact paired transport inverse

        public SqlSummaryWorkbookPart CreateLegalTransportInverse(Guid session,SqlWriteExecutionResult confirmedIdentity,
            Guid operation,SqlSummaryWorkbookLegalTransportLink reversedLink)
        {
            if(!MatchesLegalTransport(link))throw InvalidReplacementTerms();
            var receipt=SqlWriteReceipt.RequireConfirmed(session,Intent,confirmedIdentity);
            _=command.DecodeProof(receipt.GeneratedIdentity??throw new InvalidDataException("Нет подтверждения каталога замены."),new(Intent));
            return command.CreateInverse(session,confirmedIdentity,operation).AsLegalTransportWorkbookPart(reversedLink);
        }
    }

    private class WorkbookReplacementPart(SqlEstimateIdentityCommand command) : SqlSummaryWorkbookPart,
        ISqlSummaryWorkbookLinkedIdentityPart,ISqlSummaryWorkbookGroupedIdentityPart
    {
        internal override SqlSummaryWorkbookPartKind PartKind=>SqlSummaryWorkbookPartKind.Identity;
        internal override SqlWriteIntent Intent=>command.Intent;
        internal override ISqlWriteAdapter NativeAdapter=>command;
        internal override string Nonce=>command.Nonce;
        internal override long ContractId=>command.original.Owner.ContractId;
        internal override IReadOnlyCollection<long> PositionIds {get;}=Array.AsReadOnly(command.selected
            .Concat(command.excelReplacementFamily?.Children.Select(row=>row.Id)??[]).Distinct().Order().ToArray());
        internal override SqlWriteScopePlan Scope=>command.PrepareScope(Intent);
        internal override int ArtifactBytes=>command.ProofBytes;

        internal override Prepared ValidatePreimage(SqlConnection conn,SqlTransaction tx,byte[]? priorArtifact)
        {
            if((command.previous is null)!=(priorArtifact is null))
                throw new SqlWriteDependencyException("Нет точной собственной квитанции предыдущей замены.");
            return command.PrepareExcelReplacementExecution(conn,tx,priorArtifact);
        }

        internal override Staged ApplyStaged(SqlConnection conn,SqlTransaction tx,Prepared prepared)
        {
            var state=prepared as ExcelReplacementExecution ?? throw new InvalidOperationException("Expected exact replacement preparation.");
            if(state.Link is not null || state.RetainedLink is not null || state.RootLinks is not null)throw InvalidReplacementTerms();
            var receipt=command.ExecuteExcelReplacement(conn,tx,state);
            var artifact=receipt.GeneratedIdentity!.ToArray();
            return new(receipt,(c,t)=>command.VerifyExcelReplacementExecution(c,t,state,
                ()=>command.DecodeProof(artifact,new(Intent)),default));
        }

        internal override SqlSummaryWorkbookPart CreateInverse(Guid session,SqlWriteExecutionResult confirmedPart,Guid operation)
        {
            var receipt=SqlWriteReceipt.RequireConfirmed(session,Intent,confirmedPart);
            _=command.DecodeProof(receipt.GeneratedIdentity??throw new InvalidDataException("Нет подтверждения каталога замены."),new(Intent));
            return command.CreateInverse(session,confirmedPart,operation).AsWorkbookPart();
        }

        internal override IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>? ReadConfirmedReceiptValues(SqlConnection conn,
            SqlTransaction tx,SqlWriteReceipt childReceipt,CancellationToken token) =>
            ReadNativeReceipt(conn,tx,childReceipt,token,ownProcurement:null);

        protected bool ReceiptMatches(SqlWriteReceipt receipt) => receipt.OperationId==Intent.OperationId &&
            receipt.ClientSessionId==Intent.ClientSessionId && receipt.RequestFingerprint==Intent.RequestFingerprint &&
            receipt.GeneratedIdentity is not null &&
            receipt.Changes.SequenceEqual(Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));

        protected IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>? ReadNativeReceipt(SqlConnection conn,
            SqlTransaction tx,SqlWriteReceipt childReceipt,CancellationToken token,SqlSummaryWorkbookCreatedProcurement? ownProcurement,
            SqlSummaryWorkbookRetainedProcurement? retainedProcurement=null,
            IReadOnlyDictionary<long,SqlSummaryWorkbookRootNative>? grouped=null)
        {
            SqlFeedSnapshot.RequireSnapshot(conn,tx);
            if(!ReceiptMatches(childReceipt))return null;
            try
            {
                var proof=command.DecodeProof(childReceipt.GeneratedIdentity!,new(Intent));
                command.RequireCurrent(conn,tx,command.after,proof.ToDictionary(p=>p.Key,p=>p.Value.After),token);
                command.RequireExcelReplacementReceiptPostimage(conn,tx,proof,token,ownProcurement,retainedProcurement,grouped);
                return Intent.Changes.ToDictionary(c=>c.Target,c=>c.Desired);
            }
            catch(SqlWriteDependencyException){return null;}
            catch(SqlException error) when(error.Number is 51007 or 8622){return null;}
        }

        public SqlSummaryWorkbookSupplierLink CreateSupplierLink(SqlMaterialSupplierAbsence absence,long? catalogId)
        {
            if(command.previous is not null || command.selected.Length!=1)throw InvalidReplacementTerms();
            var next=command.after[command.selected[0]];
            var link=new SqlSummaryWorkbookSupplierLink(absence,catalogId,(string)next.Name.Value!, (string)next.Unit.Value!,
                (long?)next.Catalog.Value);
            if(!MatchesSupplierLink(link,removing:false))throw InvalidReplacementTerms();
            return link;
        }

        public bool MatchesSupplierLink(SqlSummaryWorkbookSupplierLink link,bool removing)
        {
            if(this is ISqlSummaryWorkbookRetainedIdentityPart || command.selected.Length!=1 || command.excelReplacementFamily is not null ||
                command.selected[0]!=link.Before.PositionId)return false;
            var id=command.selected[0];
            var old=removing?command.after[id]:command.before[id];
            var next=removing?command.before[id]:command.after[id];
            return MatchesSupplierTransitionNative(command.original.Owner,old,next,link);
        }

        public long? ResolveSupplierCatalog(SqlSummaryWorkbookSupplierLink link,bool removing,SqlWriteReceipt own)
        {
            if(!MatchesSupplierLink(link,removing) || !ReceiptMatches(own))throw InvalidReplacementTerms();
            var proof=command.DecodeProof(own.GeneratedIdentity!,new(Intent));
            return ResolveSupplierTransitionCatalog(link,removing,proof[link.Before.PositionId]);
        }

        public long? ResolvePriorSupplierCatalog(SqlSummaryWorkbookSupplierLink link,bool removing,byte[] previousArtifact)
        {
            if(!MatchesSupplierLink(link,removing) || command.previous is not {} prior)throw InvalidReplacementTerms();
            var proof=command.DecodeProof(previousArtifact,prior);
            return ResolveSupplierTransitionCatalog(link,!removing,proof[link.Before.PositionId]);
        }

        private SqlSummaryWorkbookCreatedProcurement? RequireOwnProcurement(SqlSummaryWorkbookSupplierLink link,
            SqlSummaryWorkbookCreatedProcurement? proof,bool required,Guid operation)
        {
            if(!required)
            {
                if(proof is not null)throw InvalidReplacementTerms();
                return null;
            }
            if(proof is null || proof.PositionId!=link.Before.PositionId || proof.ProcurementId<=0 || proof.SupplierId<=0 ||
                proof.OperationId!=operation || proof.Session!=Intent.ClientSessionId || proof.Epoch!=Intent.ProtocolEpoch ||
                proof.Fingerprint is not {Length:64} || !proof.Fingerprint.All(char.IsAsciiHexDigit))
                throw InvalidReplacementTerms();
            return proof;
        }

        public Prepared ValidateLinkedPreimage(SqlConnection conn,SqlTransaction tx,byte[]? priorArtifact,
            SqlSummaryWorkbookSupplierLink link,bool removing,SqlSummaryWorkbookCreatedProcurement? priorOwnProcurement)
        {
            if(!MatchesSupplierLink(link,removing) || (command.previous is null)!=(priorArtifact is null) ||
                removing && command.previous is null)throw InvalidReplacementTerms();
            // The outer already verified both previous child artifacts and
            // the supplier's own native preimage is checked separately.
            var own=RequireOwnProcurement(link,priorOwnProcurement,removing,command.previous?.OperationId??Guid.Empty);
            var state=command.PrepareExcelReplacementExecution(conn,tx,priorArtifact,own);
            state.Link=link; state.Removing=removing;
            return state;
        }

        public SqlSummaryWorkbookLinkedStaged ApplyLinked(SqlConnection conn,SqlTransaction tx,Prepared prepared,
            SqlSummaryWorkbookSupplierLink link,bool removing)
        {
            if(prepared is not ExcelReplacementExecution state || state.Link!=link || state.Removing!=removing ||
                !MatchesSupplierLink(link,removing))throw InvalidReplacementTerms();
            command.RequireReplacementPhase(conn,tx,state,applied:false);
            // Undo deleted the exact own procurement in the preceding phase.
            // Neither a new foreign row nor a new note can ride that change.
            if(removing && !command.ReadExcelReplacementLeafEvidence(conn,tx,default,pin:true).SequenceEqual(state.Leaves))
                throw InvalidReplacementTerms();
            var receipt=command.ExecuteExcelReplacement(conn,tx,state);
            var artifact=receipt.GeneratedIdentity!.ToArray();
            return new(receipt,(c,t,terminal)=>
            {
                var own=RequireTerminal(link,removing,receipt,terminal);
                command.VerifyExcelReplacementExecution(c,t,state,()=>command.DecodeProof(artifact,new(Intent)),default,own);
            });
        }

        private SqlSummaryWorkbookCreatedProcurement? RequireTerminal(SqlSummaryWorkbookSupplierLink link,bool removing,
            SqlWriteReceipt childReceipt,SqlSummaryWorkbookTransitionNative terminal)
        {
            if(terminal.CatalogId!=ResolveSupplierCatalog(link,removing,childReceipt))throw InvalidReplacementTerms();
            var own=RequireOwnProcurement(link,terminal.OwnProcurement,
                required:!removing || terminal.OwnProcurement is not null,Intent.OperationId);
            // During an inverse the child proof identifies the deleted own
            // row. The terminal native state must nonetheless be absent.
            return removing?null:own;
        }

        public IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>? ReadLinkedReceiptValues(SqlConnection conn,
            SqlTransaction tx,SqlWriteReceipt childReceipt,SqlSummaryWorkbookSupplierLink link,bool removing,
            SqlSummaryWorkbookTransitionNative terminal,CancellationToken token)
        {
            try
            {
                var own=RequireTerminal(link,removing,childReceipt,terminal);
                return ReadNativeReceipt(conn,tx,childReceipt,token,own);
            }
            catch(SqlWriteDependencyException){return null;}
        }
        private static SqlSummaryWorkbookSupplierLink RootDescription(SqlSummaryWorkbookRootLink link)
        {
            if(link.Missing is {} missing && link.Retained is null)return missing;
            if(link.Retained is {} retained && link.Missing is null)
                return new(retained.IdentityBefore,retained.BeforeCatalogId,retained.AfterName,retained.AfterUnit,retained.AfterCatalogId)
                    {PreserveIdentity=retained.PreserveIdentity};
            throw InvalidReplacementTerms();
        }

        public IReadOnlyDictionary<long,SqlSummaryWorkbookRootLink> CreateRootLinks(
            IReadOnlyDictionary<long,SqlSummaryWorkbookRootBefore> originals)
        {
            if(command.previous is not null || originals.Count==0 || originals.Count>command.selected.Length)throw InvalidReplacementTerms();
            var links=new Dictionary<long,SqlSummaryWorkbookRootLink>();
            foreach(var (id,source) in originals.OrderBy(pair=>pair.Key))
            {
                if(!command.selectedIds.Contains(id) || id!=source.Identity.PositionId || command.original.HasChildren(id))
                    throw InvalidReplacementTerms();
                var old=command.before[id];var next=command.after[id];
                var name=(string)next.Name.Value!;var unit=(string)next.Unit.Value!;var catalog=(long?)next.Catalog.Value;
                bool preserved=old.Name.Equals(next.Name) && old.Unit.Equals(next.Unit) && old.Catalog.Equals(next.Catalog);
                links.Add(id,source.Retained is {} retained
                    ? new(null,new SqlSummaryWorkbookRetainedLink(retained,source.Identity,old,source.CatalogId,name,unit,catalog)
                        {PreserveIdentity=preserved})
                    : new(new SqlSummaryWorkbookSupplierLink(source.Identity,source.CatalogId,name,unit,catalog)
                        {PreserveIdentity=preserved},null));
            }
            if(!MatchesRootLinks(links,false))throw InvalidReplacementTerms();
            return new System.Collections.ObjectModel.ReadOnlyDictionary<long,SqlSummaryWorkbookRootLink>(links);
        }

        public bool MatchesRootLinks(IReadOnlyDictionary<long,SqlSummaryWorkbookRootLink> links,bool reversing)
        {
            if(this is ISqlSummaryWorkbookRetainedIdentityPart || links.Count==0 || links.Count>command.selected.Length)return false;
            foreach(var (id,link) in links)
            {
                if(!command.selectedIds.Contains(id) || command.original.HasChildren(id) ||
                    (link.Missing is null)==(link.Retained is null))return false;
                var description=RootDescription(link);
                var old=reversing?command.after[id]:command.before[id];
                var next=reversing?command.before[id]:command.after[id];
                if(description.Before.PositionId!=id ||
                    !MatchesSupplierTransitionNative(command.original.Owner,old,next,description,
                        requireActualCatalogChange:link.Retained is null,allowPreserveIdentity:true))return false;
                if(link.Retained is {} retained && (retained.BeforeIdentity!=old || retained.Before.PositionId!=id ||
                    retained.Before.ProcurementId<=0 || !ValidRetainedDigest(retained.Before.NativeDigest)))return false;
            }
            return true;
        }

        private IReadOnlyDictionary<long,long?> ResolveGroupedCatalogs(IReadOnlyDictionary<long,SqlSummaryWorkbookRootLink> links,
            bool priorOrientation,IReadOnlyDictionary<long,CatalogDelta> proof)
        {
            var keys=new Dictionary<string,long?>(StringComparer.Ordinal);
            var resolved=new Dictionary<long,long?>();
            foreach(var pair in links)
            {
                var description=RootDescription(pair.Value);var delta=proof[pair.Key];
                if(description.PreserveIdentity)
                {
                    if(description.BeforeCatalogId!=description.AfterCatalogId || description.BeforeCatalogId is <=0 ||
                        delta.Before!=description.BeforeCatalogId || delta.After!=description.BeforeCatalogId)
                        throw InvalidReplacementTerms();
                    resolved.Add(pair.Key,description.BeforeCatalogId);
                    continue;
                }
                var actual=ResolveSupplierTransitionCatalog(description,
                    priorOrientation,delta,requireActualCatalogChange:pair.Value.Retained is null);
                var key=Catalog.Key(description.AfterName,description.AfterUnit);
                if(keys.TryGetValue(key,out var previousId) && previousId!=actual)throw InvalidReplacementTerms();
                keys[key]=actual;
                resolved.Add(pair.Key,actual);
            }
            return resolved;
        }

        public IReadOnlyDictionary<long,long?> ResolveRootCatalogs(IReadOnlyDictionary<long,SqlSummaryWorkbookRootLink> links,
            bool reversing,SqlWriteReceipt own)
        {
            if(!MatchesRootLinks(links,reversing) || !ReceiptMatches(own))throw InvalidReplacementTerms();
            return ResolveGroupedCatalogs(links,reversing,command.DecodeProof(own.GeneratedIdentity!,new(Intent)));
        }

        public IReadOnlyDictionary<long,long?> ResolvePriorRootCatalogs(IReadOnlyDictionary<long,SqlSummaryWorkbookRootLink> links,
            bool reversing,byte[] previousArtifact)
        {
            if(!MatchesRootLinks(links,reversing) || command.previous is not {} prior)throw InvalidReplacementTerms();
            return ResolveGroupedCatalogs(links,!reversing,command.DecodeProof(previousArtifact,prior));
        }

        protected SqlSummaryWorkbookRetainedProcurement RequireRetainedWitness(SqlSummaryWorkbookRetainedProcurement before,
            SqlSummaryWorkbookRetainedProcurement current,SqlSummaryWorkbookRetainedProof? own,Guid operation)
        {
            if(!MatchesRetainedProcurement(before,current,own is not null))throw InvalidReplacementTerms();
            if(own is not null && (own.Current!=current || own.OperationId!=operation ||
                own.Session!=Intent.ClientSessionId || own.Epoch!=Intent.ProtocolEpoch || !ValidRetainedDigest(own.Fingerprint)))
                throw InvalidReplacementTerms();
            return current;
        }

        private static bool SameRootMap<T>(IReadOnlyDictionary<long,T> first,IReadOnlyDictionary<long,T> second) =>
            first.Count==second.Count && first.All(pair=>second.TryGetValue(pair.Key,out var value) &&
                EqualityComparer<T>.Default.Equals(pair.Value,value));

        private static void RequireGroupedCatalogs(IReadOnlyDictionary<long,long?> catalogs,
            IReadOnlyDictionary<long,SqlSummaryWorkbookRootNative> native)
        {
            if(catalogs.Count!=native.Count || catalogs.Any(pair=>!native.TryGetValue(pair.Key,out var proof) ||
                proof.CatalogId!=pair.Value))throw InvalidReplacementTerms();
        }

        private IReadOnlyDictionary<long,SqlSummaryWorkbookRootNative> RequireGroupedNative(
            IReadOnlyDictionary<long,SqlSummaryWorkbookRootLink> links,bool reversing,
            IReadOnlyDictionary<long,SqlSummaryWorkbookRootNative> native,Guid operation,bool terminal,bool initial=false)
        {
            if(links.Count!=native.Count)throw InvalidReplacementTerms();
            var allowed=new Dictionary<long,SqlSummaryWorkbookRootNative>();
            foreach(var (id,link) in links)
            {
                if(!native.TryGetValue(id,out var proof))throw InvalidReplacementTerms();
                if(link.Missing is {} missing)
                {
                    if(proof.Retained is not null || proof.RetainedReceipt is not null)throw InvalidReplacementTerms();
                    bool exists=reversing!=terminal;
                    var own=RequireOwnProcurement(missing,proof.Created,
                        required:exists || terminal && reversing && proof.Created is not null,operation);
                    // The deleted own procurement can appear in the inverse
                    // artifact, but its final business row has to be absent.
                    allowed.Add(id,proof with {Created=exists?own:null});
                }
                else if(link.Retained is {} retained)
                {
                    if(proof.Created is not null || proof.Retained is not {} current ||
                        initial && proof.RetainedReceipt is not null)throw InvalidReplacementTerms();
                    _=RequireRetainedWitness(retained.Before,current,proof.RetainedReceipt,operation);
                    allowed.Add(id,proof);
                }
                else throw InvalidReplacementTerms();
            }
            return allowed;
        }

        public Prepared ValidateGroupedPreimage(SqlConnection conn,SqlTransaction tx,byte[]? priorArtifact,
            IReadOnlyDictionary<long,SqlSummaryWorkbookRootLink> links,bool reversing,
            IReadOnlyDictionary<long,SqlSummaryWorkbookRootNative> preimages)
        {
            if(!MatchesRootLinks(links,reversing) || (command.previous is null)!=(priorArtifact is null) ||
                reversing && command.previous is null)throw InvalidReplacementTerms();
            var catalogs=priorArtifact is null?links.ToDictionary(pair=>pair.Key,pair=>RootDescription(pair.Value).BeforeCatalogId):
                ResolvePriorRootCatalogs(links,reversing,priorArtifact);
            RequireGroupedCatalogs(catalogs,preimages);
            var expected=RequireGroupedNative(links,reversing,preimages,command.previous?.OperationId??Guid.Empty,
                terminal:false,initial:command.previous is null);
            var state=command.PrepareExcelReplacementExecution(conn,tx,priorArtifact,grouped:expected);
            state.RootLinks=links.ToDictionary(pair=>pair.Key,pair=>pair.Value);
            state.RootPreimages=preimages.ToDictionary(pair=>pair.Key,pair=>pair.Value);
            state.Removing=reversing;
            return state;
        }

        public SqlSummaryWorkbookGroupedStaged ApplyGrouped(SqlConnection conn,SqlTransaction tx,Prepared prepared,
            IReadOnlyDictionary<long,SqlSummaryWorkbookRootLink> links,bool reversing,
            IReadOnlyDictionary<long,SqlSummaryWorkbookRootNative> current)
        {
            if(prepared is not ExcelReplacementExecution state || state.RootLinks is not {} frozen ||
                state.RootPreimages is not {} preimages || state.Removing!=reversing || !SameRootMap(frozen,links) ||
                !MatchesRootLinks(links,reversing) || !reversing && !SameRootMap(preimages,current))
                throw InvalidReplacementTerms();
            command.RequireReplacementPhase(conn,tx,state,applied:false);
            RequireGroupedCatalogs(preimages.ToDictionary(pair=>pair.Key,pair=>pair.Value.CatalogId),current);
            if(reversing)
            {
                // All supplier inverses have completed before any replacement
                // DML. Validate the precise resulting absence/retained image.
                foreach(var (id,prior) in preimages)
                    if(prior.Created is {} before && current[id].Created is {} deleted &&
                        (before.ProcurementId!=deleted.ProcurementId || before.SupplierId!=deleted.SupplierId))
                        throw InvalidReplacementTerms();
                var expected=RequireGroupedNative(links,true,current,Intent.OperationId,terminal:true);
                if(!command.ReadExcelReplacementLeafEvidence(conn,tx,default,pin:true,grouped:expected).SequenceEqual(state.Leaves))
                    throw InvalidReplacementTerms();
            }
            else _=RequireGroupedNative(links,false,current,command.previous?.OperationId??Guid.Empty,
                terminal:false,initial:command.previous is null);
            var receipt=command.ExecuteExcelReplacement(conn,tx,state);
            var artifact=receipt.GeneratedIdentity!.ToArray();
            return new(receipt,(c,t,terminal)=>
            {
                var catalogs=ResolveRootCatalogs(frozen,reversing,receipt);
                RequireGroupedCatalogs(catalogs,terminal);
                var expected=RequireGroupedNative(frozen,reversing,terminal,Intent.OperationId,terminal:true);
                command.VerifyExcelReplacementExecution(c,t,state,()=>command.DecodeProof(artifact,new(Intent)),default,
                    grouped:expected);
            });
        }

        public IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>? ReadGroupedReceiptValues(SqlConnection conn,SqlTransaction tx,
            SqlWriteReceipt childReceipt,IReadOnlyDictionary<long,SqlSummaryWorkbookRootLink> links,bool reversing,
            IReadOnlyDictionary<long,SqlSummaryWorkbookRootNative> terminal,CancellationToken token)
        {
            try
            {
                RequireGroupedCatalogs(ResolveRootCatalogs(links,reversing,childReceipt),terminal);
                var expected=RequireGroupedNative(links,reversing,terminal,Intent.OperationId,terminal:true);
                return ReadNativeReceipt(conn,tx,childReceipt,token,ownProcurement:null,grouped:expected);
            }
            catch(SqlWriteDependencyException){return null;}
        }

    }

    private sealed class RetainedWorkbookReplacementPart(SqlEstimateIdentityCommand command,
        SqlSummaryWorkbookRetainedLink link,bool reversing) : WorkbookReplacementPart(command),ISqlSummaryWorkbookRetainedIdentityPart
    {
        public SqlSummaryWorkbookRetainedLink RetainedLink=>link;
        public bool IsReversing=>reversing;

        private static SqlSummaryWorkbookSupplierLink IdentityDescription(SqlSummaryWorkbookRetainedLink retained) =>
            new(retained.IdentityBefore,retained.BeforeCatalogId,retained.AfterName,retained.AfterUnit,retained.AfterCatalogId);

        public bool MatchesRetainedLink(SqlSummaryWorkbookRetainedLink retained,bool reverse)
        {
            if(retained!=link || reverse!=reversing || command.selected.Length!=1 || command.excelReplacementFamily is not null ||
                command.selected[0]!=retained.Before.PositionId)return false;
            var id=retained.Before.PositionId;
            var old=reverse?command.after[id]:command.before[id];
            var next=reverse?command.before[id]:command.after[id];
            return old==retained.BeforeIdentity && retained.Before.ProcurementId>0 &&
                ValidRetainedDigest(retained.Before.NativeDigest) &&
                MatchesSupplierTransitionNative(command.original.Owner,old,next,IdentityDescription(retained),requireActualCatalogChange:false);
        }

        public long? ResolveRetainedCatalog(SqlSummaryWorkbookRetainedLink retained,bool reverse,SqlWriteReceipt own)
        {
            if(!MatchesRetainedLink(retained,reverse) || !ReceiptMatches(own))throw InvalidReplacementTerms();
            var proof=command.DecodeProof(own.GeneratedIdentity!,new(Intent));
            return ResolveSupplierTransitionCatalog(IdentityDescription(retained),reverse,proof[retained.Before.PositionId],
                requireActualCatalogChange:false);
        }

        public long? ResolvePriorRetainedCatalog(SqlSummaryWorkbookRetainedLink retained,bool reverse,byte[] previousArtifact)
        {
            if(!MatchesRetainedLink(retained,reverse) || command.previous is not {} prior)throw InvalidReplacementTerms();
            var proof=command.DecodeProof(previousArtifact,prior);
            return ResolveSupplierTransitionCatalog(IdentityDescription(retained),!reverse,proof[retained.Before.PositionId],
                requireActualCatalogChange:false);
        }

        private SqlSummaryWorkbookRetainedProcurement RequireRetainedState(SqlSummaryWorkbookRetainedNative native,Guid operation)
        {
            return RequireRetainedWitness(link.Before,native.Current,native.OwnSupplierProof,operation);
        }

        public Prepared ValidateRetainedPreimage(SqlConnection conn,SqlTransaction tx,byte[]? priorArtifact,
            SqlSummaryWorkbookRetainedLink retained,bool reverse,SqlSummaryWorkbookRetainedNative preimage)
        {
            if(!MatchesRetainedLink(retained,reverse) || (command.previous is null)!=(priorArtifact is null) ||
                reverse && command.previous is null || command.previous is null && preimage.OwnSupplierProof is not null)
                throw InvalidReplacementTerms();
            if(priorArtifact is not null ? preimage.CatalogId!=ResolvePriorRetainedCatalog(retained,reverse,priorArtifact) :
                preimage.CatalogId!=retained.BeforeCatalogId)
                throw InvalidReplacementTerms();
            var current=RequireRetainedState(preimage,command.previous?.OperationId??Guid.Empty);
            var state=command.PrepareExcelReplacementExecution(conn,tx,priorArtifact,retainedProcurement:current);
            state.RetainedLink=retained; state.Removing=reverse;
            state.RetainedPreimage=preimage;
            return state;
        }

        public SqlSummaryWorkbookRetainedStaged ApplyRetained(SqlConnection conn,SqlTransaction tx,Prepared prepared,
            SqlSummaryWorkbookRetainedLink retained,bool reverse,SqlSummaryWorkbookRetainedNative current)
        {
            if(prepared is not ExcelReplacementExecution state || state.RetainedLink!=retained || state.Removing!=reverse ||
                state.RetainedPreimage is not {} preimage || preimage.CatalogId!=current.CatalogId ||
                !MatchesRetainedLink(retained,reverse) || !reverse && current!=preimage)
                throw InvalidReplacementTerms();
            command.RequireReplacementPhase(conn,tx,state,applied:false);
            if(reverse)
            {
                // A supplier Undo writes its own precise supplier/touch
                // postimage before identity changes. Recheck THAT native row,
                // not the old preimage and not an arbitrary new observation.
                var expected=RequireRetainedState(current,Intent.OperationId);
                if(!command.ReadExcelReplacementLeafEvidence(conn,tx,default,pin:true,
                    retainedProcurement:expected).SequenceEqual(state.Leaves))throw InvalidReplacementTerms();
            }
            else _=RequireRetainedState(current,command.previous?.OperationId??Guid.Empty);
            var receipt=command.ExecuteExcelReplacement(conn,tx,state);
            var artifact=receipt.GeneratedIdentity!.ToArray();
            return new(receipt,(c,t,terminal)=>
            {
                if(terminal.CatalogId!=ResolveRetainedCatalog(retained,reverse,receipt))throw InvalidReplacementTerms();
                var final=RequireRetainedState(terminal,Intent.OperationId);
                command.VerifyExcelReplacementExecution(c,t,state,()=>command.DecodeProof(artifact,new(Intent)),default,
                    retainedProcurement:final);
            });
        }

        public IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>? ReadRetainedReceiptValues(SqlConnection conn,SqlTransaction tx,
            SqlWriteReceipt childReceipt,SqlSummaryWorkbookRetainedLink retained,bool reverse,SqlSummaryWorkbookRetainedNative terminal,
            CancellationToken token)
        {
            try
            {
                if(terminal.CatalogId!=ResolveRetainedCatalog(retained,reverse,childReceipt))return null;
                var current=RequireRetainedState(terminal,Intent.OperationId);
                return ReadNativeReceipt(conn,tx,childReceipt,token,ownProcurement:null,retainedProcurement:current);
            }
            catch(SqlWriteDependencyException){return null;}
        }

        // Without a same-row supplier part there is no authorised change to
        // any native procurement field. The same full preimage lives in Undo.
        internal override Prepared ValidatePreimage(SqlConnection conn,SqlTransaction tx,byte[]? priorArtifact)
        {
            var catalog=priorArtifact is null?link.BeforeCatalogId:ResolvePriorRetainedCatalog(link,reversing,priorArtifact);
            return ValidateRetainedPreimage(conn,tx,priorArtifact,link,reversing,new(catalog,link.Before,null));
        }

        internal override Staged ApplyStaged(SqlConnection conn,SqlTransaction tx,Prepared prepared)
        {
            if(prepared is not ExcelReplacementExecution {RetainedPreimage:{} current})throw InvalidReplacementTerms();
            var staged=ApplyRetained(conn,tx,prepared,link,reversing,current);
            var terminal=new SqlSummaryWorkbookRetainedNative(ResolveRetainedCatalog(link,reversing,staged.Receipt),link.Before,null);
            return new(staged.Receipt,(c,t)=>staged.VerifyTerminal(c,t,terminal));
        }

        internal override IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>? ReadConfirmedReceiptValues(SqlConnection conn,
            SqlTransaction tx,SqlWriteReceipt childReceipt,CancellationToken token)
        {
            try
            {
                var terminal=new SqlSummaryWorkbookRetainedNative(ResolveRetainedCatalog(link,reversing,childReceipt),link.Before,null);
                return ReadRetainedReceiptValues(conn,tx,childReceipt,link,reversing,terminal,token);
            }
            catch(SqlWriteDependencyException){return null;}
        }

        internal override SqlSummaryWorkbookPart CreateInverse(Guid session,SqlWriteExecutionResult confirmedPart,Guid operation)
        {
            var receipt=SqlWriteReceipt.RequireConfirmed(session,Intent,confirmedPart);
            _=ResolveRetainedCatalog(link,reversing,receipt);
            var inverse=command.CreateInverse(session,confirmedPart,operation);
            return new RetainedWorkbookReplacementPart(inverse,link,!reversing);
        }
    }

    private static bool ValidRetainedDigest(string digest) => digest is {Length:64} && digest.All(char.IsAsciiHexDigit);

    internal static bool MatchesRetainedProcurement(SqlSummaryWorkbookRetainedProcurement original,
        SqlSummaryWorkbookRetainedProcurement current,bool confirmedSupplierChange) =>
        original.PositionId>0 && original.ProcurementId>0 && current.PositionId==original.PositionId &&
        current.ProcurementId==original.ProcurementId && ValidRetainedDigest(original.NativeDigest) &&
        current.NativeDigest==original.NativeDigest && (confirmedSupplierChange || current==original);

    internal static bool MatchesSupplierTransitionNative(SqlSectionIdentity owner,Row old,Row next,
        SqlSummaryWorkbookSupplierLink link,bool requireActualCatalogChange=true,bool allowPreserveIdentity=false)
    {
        var source=link.Before;
        bool numericChange=!old.Quantity.Equals(next.Quantity) || !old.Price.Equals(next.Price) ||
            !old.Purchase.Equals(next.Purchase) || old.WorkScalarsCaptured && next.WorkScalarsCaptured &&
            (!old.WorkCost.Equals(next.WorkCost) || !old.WorkSell.Equals(next.WorkSell));
        bool shape=link.PreserveIdentity
            ? allowPreserveIdentity && source.Name==link.AfterName && source.Unit==link.AfterUnit &&
                link.BeforeCatalogId==link.AfterCatalogId && link.BeforeCatalogId is not <=0 && numericChange
            : (source.Name!=link.AfterName || source.Unit!=link.AfterUnit) && link.BeforeCatalogId is not <=0 && link.AfterCatalogId is >=0 &&
                (link.BeforeCatalogId!=link.AfterCatalogId || !requireActualCatalogChange &&
                    Catalog.Key(source.Name,source.Unit)==Catalog.Key(link.AfterName,link.AfterUnit));
        return shape && LegacyExcelReplacementOwner(owner) && owner is {Schema32Fixture:true,CompanyId:null,
            ParentKind:null,ParentBaseId:null,AnnexNumber:""} && source is {ParentId:null,Locked:false} &&
            owner.ContractId>0 && owner.ObjectId>0 && source.PositionId>0 && source.SystemId>0 &&
            owner.ContractId==source.ContractId && owner.ObjectId==source.ObjectId && owner.ProtocolEpoch==source.ProtocolEpoch &&
            owner.Form==source.OrdinaryRootForm && old.Id==source.PositionId && old.Id==next.Id && old.System==source.SystemId &&
            old.System==next.System && old is {Parent:null,StageSource:null,SourceOwner:null,Outside:false} &&
            next is {Parent:null,StageSource:null,SourceOwner:null,Outside:false} &&
            !SqlEstimateIdentityOriginal.Summary(old) && !SqlEstimateIdentityOriginal.Summary(next) &&
            !EstimateStatistics.IsWorkName(source.Name) && !EstimateStatistics.IsWorkName(link.AfterName) &&
            old.Name.MatchesNative(source.Name) && old.Unit.MatchesNative(source.Unit) &&
            next.Name.MatchesNative(link.AfterName) && next.Unit.MatchesNative(link.AfterUnit) &&
            old.Catalog.MatchesNative(link.BeforeCatalogId) && next.Catalog.MatchesNative(link.AfterCatalogId);
    }

    internal static long ResolveSupplierTransitionCatalog(SqlSummaryWorkbookSupplierLink link,bool removing,CatalogDelta delta,
        bool requireActualCatalogChange=true)
    {
        var original=removing?delta.After:delta.Before;
        var renamed=removing?delta.Before:delta.After;
        if(link.PreserveIdentity || original!=link.BeforeCatalogId || renamed is not >0 ||
            link.AfterCatalogId is not >=0 || link.AfterCatalogId!=0 && renamed!=link.AfterCatalogId ||
            renamed==original && (requireActualCatalogChange || link.AfterCatalogId==0 ||
                Catalog.Key(link.Before.Name,link.Before.Unit)!=Catalog.Key(link.AfterName,link.AfterUnit)))throw InvalidReplacementTerms();
        return renamed.Value;
    }

    private void RequireExcelReplacementReceiptPostimage(SqlConnection conn,SqlTransaction tx,
        IReadOnlyDictionary<long,CatalogDelta> proof,CancellationToken token,SqlSummaryWorkbookCreatedProcurement? ownProcurement=null,
        SqlSummaryWorkbookRetainedProcurement? retainedProcurement=null,
        IReadOnlyDictionary<long,SqlSummaryWorkbookRootNative>? grouped=null)
    {
        if(proof.Any(pair=>after[pair.Key].Catalog.Value is 0L
            ? pair.Value.After is not >0 : !after[pair.Key].Catalog.MatchesNative(pair.Value.After)))
            throw InvalidReplacementTerms();
        var generated=selected.Where(GeneratedExcelCatalog).Select(id=>
            after[id].Catalog.Value is 0L ? (Key(after[id]),proof[id].After) : (Key(before[id]),proof[id].Before)).ToArray();
        var keys=ReadExcelReplacementCatalog(conn,tx,generated.Select(g=>g.Item1).Distinct(StringComparer.Ordinal).ToArray(),token,pin:false);
        if(generated.Any(g=>keys[g.Item1]!=g.Item2))throw InvalidReplacementTerms();
        RequireExcelReplacementSections(conn,tx,token);
        RequireExcelReplacementTerms(conn,tx,token,terminal:true);
        _=ReadExcelReplacementLeafEvidence(conn,tx,token,pin:false,ownProcurement,retainedProcurement,grouped);
        RequireExcelReplacementFamily(conn,tx,token,pin:false);
    }

    private SqlWriteReceipt ApplyExcelReplacementAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        if(excelReplacementTerms?.Transport is not null)throw InvalidReplacementTerms();
        var state=PrepareExcelReplacementExecution(conn,tx);
        var receipt=ExecuteExcelReplacement(conn,tx,state);
        SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        VerifyExcelReplacementExecution(conn,tx,state,()=>ReadProof(conn,tx,new(intent),default),default);
        return receipt;
    }

    private void VerifyExcelReplacementExecution(SqlConnection conn,SqlTransaction tx,ExcelReplacementExecution state,
        Func<IReadOnlyDictionary<long,CatalogDelta>> readProof,CancellationToken token,SqlSummaryWorkbookCreatedProcurement? ownProcurement=null,
        SqlSummaryWorkbookRetainedProcurement? retainedProcurement=null,
        IReadOnlyDictionary<long,SqlSummaryWorkbookRootNative>? grouped=null)
    {
        RequireReplacementPhase(conn,tx,state,applied:true);
        var catalogs=state.Catalogs;
        RequireExcelReplacementSections(conn,tx,token);
        RequireExcelReplacementTerms(conn,tx,token,terminal:true);
        RequireCurrent(conn,tx,after,catalogs.ToDictionary(p=>p.Key,p=>p.Value.After),token);
        RequireExcelReplacementFamily(conn,tx,token,pin:true);
        var proof=readProof();
        if(!ReadExcelReplacementLeafEvidence(conn,tx,token,pin:true,ownProcurement,retainedProcurement,grouped).SequenceEqual(state.Leaves) ||
            catalogs.Any(entry=>proof[entry.Key]!=entry.Value))
            throw new SqlWriteDependencyException("Не подтверждены примечания, история импорта или квитанция замены.");
        RequireReplacementCatalog(conn,tx,state,token);
    }
}
