using System.Data;
using System.Xml.Linq;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using Entry=GmcSmeta.Core.Db.SqlServerDatabase.SectionEntry;
using Row=GmcSmeta.Core.Db.SqlPositionTransferOriginal.Row;

namespace GmcSmeta.Core.Db;

// Each selected root position and its direct components move to their own new section.
// No new position IDs and no intermediate published empty sections.
internal sealed class SqlPositionToSectionCommand : ISqlWriteAdapter
{
    internal const string FixtureKind="fixture32_position_to_section";
    internal const string Field="position_to_section";
    internal string FixtureNonce {get;}
    internal SqlWriteIntent Intent {get;}
    internal bool IsUndo => undoSections is not null;
    public string Kind=>FixtureKind;
    internal sealed record Pick(Row Position,SqlWriteValue[] Image)
    {
        internal string? Name=>Image.FirstOrDefault()?.Value as string;
    }
    private readonly SqlSectionCreateCommand.Original sections;
    private readonly Row[] positions;
    private readonly Pick[] picks;
    private readonly Dictionary<long,int> ordinals;
    private readonly (Row Row,int RootOrdinal)[] members;
    private readonly Dictionary<long,SqlWriteValue[]> componentImages;
    private readonly long[]? undoSections;
    private readonly SqlWriteGeneratedIds.RequestIdentity? sourceReceipt;
    private readonly long maxOldSectionId;
    private readonly int[] pickOrders;
    private readonly int[] sectionOrders;

    // Forward locks each distinct source section, every member and the contract;
    // Undo also locks every created section. FitsMemberScope reserves both the
    // source and created-section identities so multi-section picks stay bounded.
    internal static int MaxSelection(SqlSectionCreateCommand.Original original) =>
        Math.Min(SqlSectionOrderOriginal.MaxSections-original.Sections.Count,
            ScopeCapacity(original)/4);
    private static int ScopeCapacity(SqlSectionCreateCommand.Original original) =>
        Math.Max(0,SqlWriteScopeLocks.MaxDomainRequests-original.Identity.IdentityScopes().Count()-1);
    internal static bool FitsMemberScope(SqlSectionCreateCommand.Original original,int roots,int members) =>
        2L*members+2L*roots<=ScopeCapacity(original);

    private static (Row Row,int RootOrdinal)[] CollectMembers(SqlSectionCreateCommand.Original sections,
        IReadOnlyList<Row> positions,IReadOnlyList<Row> roots)
    {
        var indices=roots.Select((row,i)=>(row.Id,i)).ToDictionary(x=>x.Id,x=>x.i);
        var members=positions.Where(p=>indices.ContainsKey(p.Id) || p.ParentId is long parent && indices.ContainsKey(parent))
            .Select(p=>(Row:p,RootOrdinal:indices[p.ParentId??p.Id])).ToArray();
        var ids=members.Select(p=>p.Row.Id).ToHashSet();
        if(!FitsMemberScope(sections,roots.Count,members.Length) ||
            members.Any(p=>p.Row.SystemId!=roots[p.RootOrdinal].SystemId || p.Row.Outside!=false || p.Row.StageSource is not null) ||
            positions.Any(p=>!ids.Contains(p.Id) && p.ParentId is long parent && ids.Contains(parent) ||
                p.StageSource is long stage && ids.Contains(stage)))
            throw new SqlWriteDependencyException("Выделение имеет вложенные, чужие или этапные связи либо превышает предел одного пакета.");
        return members;
    }

    // Every legacy INSERT uses source.Order+1 before renumbering by (order,id).
    // New identities follow the old successor (if any), in selection order.
    internal static long? LegacySectionAnchor(IReadOnlyList<Entry> layout,long source)
    {
        if(layout.Count>=SqlSectionOrderOriginal.MaxSections ||
            layout.Where((e,i)=>e.ParentId is not null || e.Order!=i).Any()) return null;
        for(var i=0;i<layout.Count;i++)
            if(layout[i].Id==source) return layout[Math.Min(i+1,layout.Count-1)].Id;
        return null;
    }

    // Each pick is placed after the old successor of its own source section;
    // picks sharing an insertion point keep the client selection order.
    internal static bool TryPlanSections(IReadOnlyList<Entry> layout,IReadOnlyList<long> pickSources,
        out int[] pickOrders,out int[] sectionOrders)
    {
        pickOrders=[]; sectionOrders=[];
        if(layout.Count==0 || layout.Count>=SqlSectionOrderOriginal.MaxSections) return false;
        var byId=new Dictionary<long,int>(layout.Count);
        for(var i=0;i<layout.Count;i++)
            if(layout[i].ParentId is not null || layout[i].Order!=i || !byId.TryAdd(layout[i].Id,i)) return false;
        var insertion=new int[pickSources.Count];
        for(var i=0;i<pickSources.Count;i++)
        {
            if(!byId.TryGetValue(pickSources[i],out var source)) return false;
            insertion[i]=Math.Min(source+1,layout.Count-1)+1;
        }
        var newOrders=new int[pickSources.Count];
        var orders=new int[layout.Count];
        var order=0;
        for(var position=0;position<=layout.Count;position++)
        {
            for(var i=0;i<pickSources.Count;i++)
                if(insertion[i]==position) newOrders[i]=order++;
            if(position<layout.Count) orders[position]=order++;
        }
        pickOrders=newOrders; sectionOrders=orders;
        return true;
    }

    internal SqlPositionToSectionCommand(string nonce,SqlSectionCreateCommand.Original sections,Row[] positions,
        IReadOnlyList<Pick> selected,Guid operation,Guid session,IReadOnlyList<long>? undoSections=null,
        SqlWriteGeneratedIds.RequestIdentity? sourceReceipt=null,IReadOnlyDictionary<long,SqlWriteValue[]>? componentImages=null)
    {
        if(!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || !SqlSectionCreateCommand.Supports(sections.Identity) ||
            selected.Count<1 || selected.Count>MaxSelection(sections) || (undoSections is null)!=(sourceReceipt is null))
            throw new SqlWriteDependencyException("Требуется полное допустимое выделение обычных позиций.");
        FixtureNonce=nonce; this.sections=sections with {Sections=Array.AsReadOnly(sections.Sections.ToArray())};
        this.positions=positions.ToArray(); picks=selected.Select(c=>c with {Image=c.Image.ToArray()}).ToArray();
        this.undoSections=undoSections?.ToArray(); this.sourceReceipt=sourceReceipt;
        var ids=picks.Select(c=>c.Position.Id).ToHashSet();
        var rowsById=positions.ToDictionary(p=>p.Id);
        if(ids.Count!=picks.Length || picks.Any(p=>p.Position.Id<=0 ||
            p.Position.ParentId is not null || p.Position.StageSource is not null || p.Position.Outside!=false ||
            p.Name is not {Length: <=255} || string.IsNullOrWhiteSpace(p.Name) ||
            !rowsById.TryGetValue(p.Position.Id,out var row) || row!=p.Position) ||
            !TryPlanSections(sections.Sections,picks.Select(p=>p.Position.SystemId).ToArray(),
                out var plannedPickOrders,out var plannedSectionOrders))
            throw new SqlWriteDependencyException("Выберите обычные позиции с названиями из корневых разделов КП.");
        pickOrders=plannedPickOrders; sectionOrders=plannedSectionOrders;
        members=CollectMembers(sections,this.positions,picks.Select(p=>p.Position).ToArray());
        var children=members.Where(p=>p.Row.ParentId is not null).Select(p=>p.Row.Id).ToArray();
        if(children.Length!=(componentImages?.Count??0) || children.Any(id=>componentImages?.ContainsKey(id)!=true))
            throw new SqlWriteDependencyException("Не подтверждены исходные значения всех комплектующих.");
        this.componentImages=children.ToDictionary(id=>id,id=>componentImages![id].ToArray());
        maxOldSectionId=sections.Sections.Max(e=>e.Id);
        if(this.undoSections is { } own) RequireGeneratedIds(own);
        ordinals=members.ToDictionary(p=>p.Row.Id,p=>p.RootOrdinal);
        var created=picks.Select(p=>new SqlWriteChange(new(SqlWriteEntity.Position,p.Position.Id,Field),
            SqlWriteValue.From(IsUndo?sourceReceipt!.Value.OperationId.ToString("N"):null),
            SqlWriteValue.From(IsUndo?null:operation.ToString("N"))));
        var ranks=sections.Sections.Select((e,i)=>(Entry:e,NewOrder:sectionOrders[i]))
            .Where(x=>x.NewOrder!=x.Entry.Order).Select(x=>new SqlWriteChange(new(SqlWriteEntity.System,x.Entry.Id,"order"),
                SqlWriteValue.From(IsUndo?x.NewOrder:x.Entry.Order),
                SqlWriteValue.From(IsUndo?x.Entry.Order:x.NewOrder))).ToArray();
        var witness=positions.SelectMany(p=>new SqlWriteExpectation[]{
            new(new(SqlWriteEntity.Position,p.Id,"promotion_system"),SqlWriteValue.From(p.SystemId)),
            new(new(SqlWriteEntity.Position,p.Id,"promotion_parent"),SqlWriteValue.From(p.ParentId)),
            new(new(SqlWriteEntity.Position,p.Id,"promotion_order"),SqlWriteValue.From(p.Order)),
            new(new(SqlWriteEntity.Position,p.Id,"promotion_stage"),SqlWriteValue.From(p.StageSource)),
            new(new(SqlWriteEntity.Position,p.Id,"promotion_outside"),SqlWriteValue.From(p.Outside))});
        var sectionsExpected=sections.Sections.SelectMany(e=>new SqlWriteExpectation[]{
            new(new(SqlWriteEntity.System,e.Id,"promotion_name"),SqlWriteValue.From(e.Name)),
            new(new(SqlWriteEntity.System,e.Id,"promotion_order"),SqlWriteValue.From(e.Order)),
            new(new(SqlWriteEntity.System,e.Id,"promotion_smr_bits"),SqlWriteValue.From(e.Native?.SmrBits)),
            new(new(SqlWriteEntity.System,e.Id,"promotion_heading"),SqlWriteValue.From(e.Native?.Heading)),
            new(new(SqlWriteEntity.System,e.Id,"promotion_source_number"),SqlWriteValue.From(e.Native?.SourceNumber))});
        var cells=picks.Select(p=>(Id:p.Position.Id,Image:p.Image))
            .Concat(this.componentImages.Select(p=>(Id:p.Key,Image:p.Value)))
            .SelectMany(p=>p.Image.Select((value,i)=>new SqlWriteExpectation(
                new(SqlWriteEntity.Position,p.Id,"promotion_value_"+i),value)));
        // Intent sorts targets by ID; bind each selection ordinal separately,
        // so receipt ID[i] can never authorize a different position's inverse.
        var order=picks.Select((p,i)=>new SqlWriteExpectation(
            new(SqlWriteEntity.Position,p.Position.Id,"promotion_ordinal"),SqlWriteValue.From(i)));
        var inverse=this.undoSections is { } ownIds ? picks.SelectMany((p,i)=>new SqlWriteExpectation[]{
            new(new(SqlWriteEntity.Position,p.Position.Id,"promotion_parent_receipt"),SqlWriteValue.From(sourceReceipt!.Value.RequestFingerprint)),
            new(new(SqlWriteEntity.Position,p.Position.Id,"promotion_created_id"),SqlWriteValue.From(ownIds[i]))}) : [];
        Intent=new(operation,session,Kind,created.Concat(ranks),
            sections.Identity.Dependencies().Concat(witness).Concat(cells).Concat(order).Concat(sectionsExpected).Concat(inverse),
            protocolEpoch:sections.Identity.ProtocolEpoch);
    }

    internal static Task<SqlPositionToSectionCommand> CaptureAsync(string cs,string nonce,SqlWriteFeedCursor shown,
        SqlSectionCreateCommand.Original sections,EstimateDocument document,IReadOnlyList<(long Id,string Name)> selected,
        Guid owner,Guid operation)
    {
        if(selected.Count<1 || selected.Count>MaxSelection(sections) ||
            selected.Select(p=>p.Id).Distinct().Count()!=selected.Count)
            throw new SqlWriteDependencyException("Неверное или слишком большое выделение.");
        var requested=selected.ToArray();
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:shown);
            if(!checkpoint.Cursor.IsCompletedContinuationOf(shown) || !checkpoint.EnabledKinds.Contains(FixtureKind) ||
                !SqlSectionCreateCommand.Supports(sections.Identity) || sections.Identity.ProtocolEpoch!=shown.ProtocolEpoch)
                throw new SqlWriteDependencyException("Изменился исходный снимок сметы.");
            RequireSchema(conn,tx,ct);
            var layout=SqlSectionCreateCommand.Read(conn,tx,sections.Identity.ContractId,ct,sections.Identity);
            var positions=ReadRows(conn,tx,sections.Identity.ContractId,ct);
            if(!SqlSectionCreateCommand.SameSections(layout,sections) || document.NativePositionOrders is not { } native || native.Count!=positions.Length ||
                !positions.All(p=>p.Id<=int.MaxValue && native.TryGetValue((int)p.Id,out var displayed) &&
                    displayed.SystemId==p.SystemId && displayed.ParentId==p.ParentId && displayed.Order==p.Order &&
                    displayed.StageSource==p.StageSource && displayed.Outside==p.Outside))
                throw new SqlWriteDependencyException("Изменились состав или порядок сметы.");
            var rowsById=positions.ToDictionary(p=>p.Id);
            var rows=requested.Select(p=>rowsById.GetValueOrDefault(p.Id) ??
                throw new SqlWriteDependencyException("Выбранная позиция больше не в смете.")).ToArray();
            if(rows.Any(p=>p.ParentId is not null || p.Outside!=false || p.StageSource is not null))
                throw new SqlWriteDependencyException("Выберите обычные верхние позиции КП.");
            var members=CollectMembers(sections,positions,rows);
            if(members.Length!=rows.Length && checkpoint.Cursor.Version!=shown.Version)
                throw new SqlWriteDependencyException("Изменился исходный снимок комплектующих. Повторите преобразование.");
            var images=ReadImages(conn,tx,members.Select(p=>new MemberTarget(p.Row.Id,p.Row.SystemId,p.Row.ParentId,p.RootOrdinal,p.Row.SystemId)),ct);
            var picks=rows.Select(row=>new Pick(row,images[row.Id])).ToArray();
            foreach(var row in rows) images.Remove(row.Id);
            if(picks.Where((p,i)=>p.Name!=requested[i].Name).Any())
                throw new SqlWriteDependencyException("Изменилось название выбранной позиции.");
            return new SqlPositionToSectionCommand(nonce,sections,positions,picks,operation,owner,componentImages:images);
        },CancellationToken.None);
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        Validate(null!,null!,intent);
        var root=sections.Identity.ContractId;
        return new(sections.Identity.IdentityScopes().Concat([
            new SqlWriteScopeRequest(new(SqlWriteEntity.Contract,root,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive)
        ]).Concat(picks.Select(p=>p.Position.SystemId).Distinct().Select(id=>new SqlWriteScopeRequest(
            new(SqlWriteEntity.System,id,SqlWriteScopeRole.Structure),SqlWriteLockMode.Exclusive))
        ).Concat(members.SelectMany(p=>new SqlWriteScopeRequest[]{
            new(new(SqlWriteEntity.Position,p.Row.Id,SqlWriteScopeRole.Identity),SqlWriteLockMode.Exclusive),
            new(new(SqlWriteEntity.Position,p.Row.Id,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive)
        })).Concat((undoSections??[]).Select(id=>new SqlWriteScopeRequest(
            new(SqlWriteEntity.System,id,SqlWriteScopeRole.Structure),SqlWriteLockMode.Exclusive))));
    }
    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        if(intent.RequestFingerprint!=Intent.RequestFingerprint) throw new ArgumentException("Неверная команда преобразования.");
    }
    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent) =>
        throw new InvalidOperationException("Преобразование требует защищённой квитанции.");

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        Validate(conn,tx,intent);
        RequireSchema(conn,tx,default);
        long[] ids;
        if(undoSections is { } own)
        {
            if(!ReadProtected(conn,tx,sourceReceipt!.Value,default).SequenceEqual(own))
                throw new SqlWriteDependencyException("Не подтверждён весь пакет своих разделов.");
            RequireState(conn,tx,own,default);
            SqlKpCopyUndoSql.RequireSemanticDeletionEdges(conn,tx,sections.Identity.ContractId,[],own,
                allowOwnedAreaOrigins:false,requireSchema:false,token:default);
            RestoreBatch(conn,tx,own);
            ApplyRanks(conn,tx,intent);
            ids=own;
        }
        else
        {
            RequireState(conn,tx,null,default);
            ApplyRanks(conn,tx,intent);
            ids=CreateAndMoveBatch(conn,tx);
        }
        WriteAudit(conn,tx,ids);
        var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
            {GeneratedIdentity=SqlWriteGeneratedIds.Encode(intent,FixtureNonce,ids)};
        SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        if(!RequireTerminal(conn,tx,receipt.GeneratedIdentity,default).SequenceEqual(ids))
            throw new SqlWriteDependencyException("Неверная квитанция преобразования.");
        if(IsUndo) SqlKpCopyUndoSql.RequireSemanticDeletionEdges(conn,tx,sections.Identity.ContractId,[],ids,
            allowOwnedAreaOrigins:false,requireSchema:false,token:default);
        return receipt;
    }

    private void ApplyRanks(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        var ranks=intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.System).ToArray();
        if(ranks.Length>0) SqlScopedOrderWrite.Apply(conn,tx,new(intent.OperationId,intent.ClientSessionId,
            intent.Kind,ranks,protocolEpoch:intent.ProtocolEpoch),SqlWriteEntity.System,sections.Identity.ContractId,
            sections.Identity.ContractId,sections.Identity.ObjectId);
    }

    private static void RequireSchema(SqlConnection conn,SqlTransaction tx,CancellationToken token)
    {
        // The same reviewed system-only FK/index surface as own system copy
        // removal; the protocol coverage additionally excludes extra triggers.
        if(!SqlKpCopyUndoSql.IsSystemSchemaEligible(conn,tx,token))
            throw new SqlWriteDependencyException("Для преобразования не подтверждены таблицы, индексы и входящие связи раздела.");
        using var guard=new SqlCommand("SELECT CONVERT(bit,CASE WHEN ("+
            SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate+") THEN 1 ELSE 0 END);",conn,tx);
        using var cancel=SqlReadCancellation.Register(guard,token);
        if(!SqlFlag.Require(SqlReadCancellation.Scalar(guard,token)))
            throw new SqlWriteDependencyException("Для преобразования не подтверждена штатная защита записи.");
    }

    private static Row[] ReadRows(SqlConnection conn,SqlTransaction tx,long contract,CancellationToken token)
    {
        using var cmd=new SqlCommand("""
            SELECT TOP(10001) p.id,p.system_id,p.parent_id,p.[order],p.stage_src,p.out_of_kp
            FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@contract ORDER BY p.id;
            """,conn,tx);
        cmd.Parameters.Add("@contract",SqlDbType.BigInt).Value=contract;
        using var cancel=SqlReadCancellation.Register(cmd,token);
        using var r=SqlReadCancellation.ExecuteReader(cmd,token);
        var rows=new List<Row>();
        while(r.Read())
        {
            if(rows.Count==10000 || r.IsDBNull(3)) throw new SqlWriteDependencyException("Состав позиций сметы не подтверждён.");
            rows.Add(new(SqlInteger.ReadInt64(r,0),SqlInteger.ReadInt64(r,1),r.IsDBNull(2)?null:SqlInteger.ReadInt64(r,2),
                SqlInteger.ReadInt32(r,3),r.IsDBNull(4)?null:SqlInteger.ReadInt64(r,4),r.IsDBNull(5)?null:SqlFlag.Read(r,5)));
        }
        if(r.NextResult()) throw new InvalidDataException("Неоднозначный состав позиций.");
        return rows.ToArray();
    }

    // XML carries only typed numeric IDs/order, not strings or executable SQL.
    private const string TargetsSql="""
        SELECT n.value('@i','int') ord,n.value('@p','bigint') position_id,n.value('@s','bigint') system_id
        FROM @targets.nodes('/rows/r') x(n)
        """;
    private static void BindTargets(SqlCommand cmd,IEnumerable<(long Position,long System)> targets)
    {
        cmd.Parameters.Add("@targets",SqlDbType.Xml).Value=new XElement("rows",targets.Select((p,i)=>
            new XElement("r",new XAttribute("i",i),new XAttribute("p",p.Position),new XAttribute("s",p.System))))
            .ToString(SaveOptions.DisableFormatting);
    }
    private IEnumerable<(long Position,long System)> Targets(long[]? ids) =>
        picks.Select((p,i)=>(p.Position.Id,ids?[i]??p.Position.SystemId));

    private readonly record struct MemberTarget(long Position,long System,long? Parent,int RootOrdinal,long OriginalSystem);
    private const string MemberTargetsSql="""
        SELECT n.value('@i','int') ord,n.value('@p','bigint') position_id,n.value('@s','bigint') system_id,
            NULLIF(n.value('@parent','bigint'),0) parent_id,n.value('@root','int') root_ord,
            n.value('@orig','bigint') original_system
        FROM @members.nodes('/rows/r') x(n)
        """;
    private static void BindMembers(SqlCommand cmd,IEnumerable<MemberTarget> targets)
    {
        cmd.Parameters.Add("@members",SqlDbType.Xml).Value=new XElement("rows",targets.Select((p,i)=>
            new XElement("r",new XAttribute("i",i),new XAttribute("p",p.Position),new XAttribute("s",p.System),
                new XAttribute("parent",p.Parent??0),new XAttribute("root",p.RootOrdinal),
                new XAttribute("orig",p.OriginalSystem)))).ToString(SaveOptions.DisableFormatting);
    }
    private IEnumerable<MemberTarget> MemberTargets(long[]? ids,bool restore=false) =>
        members.Select(p=>new MemberTarget(p.Row.Id,ids?[p.RootOrdinal]??p.Row.SystemId,
            ids is null || restore?p.Row.ParentId:null,p.RootOrdinal,p.Row.SystemId));

    private static Dictionary<long,SqlWriteValue[]> ReadImages(SqlConnection conn,SqlTransaction tx,
        IEnumerable<MemberTarget> targets,CancellationToken token)
    {
        var requested=targets.ToArray();
        var hint=tx.IsolationLevel==IsolationLevel.Snapshot?"":"WITH (UPDLOCK,HOLDLOCK)";
        using var cmd=new SqlCommand($"""
            SET NOCOUNT ON;
            DECLARE @expected TABLE(ord int PRIMARY KEY, position_id bigint UNIQUE,system_id bigint,parent_id bigint,root_ord int,original_system bigint);
            INSERT @expected {MemberTargetsSql};
            SELECT k.ord,p.name,p.unit,p.num,p.basis,p.qty,p.price,p.purchase_price,p.work_price,p.work_sell,p.work_cost,
              p.note,p.formulas,p.extra_json,p.area_manual,p.cost_note,p.cost_color,p.catalog_item_id,p.source_row
            FROM @expected k JOIN dbo.positions p {hint} ON p.id=k.position_id AND p.system_id=k.system_id
            WHERE (p.parent_id=k.parent_id OR (p.parent_id IS NULL AND k.parent_id IS NULL))
              AND p.stage_src IS NULL AND p.out_of_kp=0
              AND NOT EXISTS(SELECT 1 FROM dbo.positions child {hint} WHERE child.parent_id=p.id
                AND NOT EXISTS(SELECT 1 FROM @expected e WHERE e.position_id=child.id AND e.parent_id=p.id AND e.system_id=child.system_id))
              AND NOT EXISTS(SELECT 1 FROM dbo.positions child {hint} WHERE child.stage_src=p.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.act_lines a {hint} WHERE a.position_id=p.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.procurement q {hint} WHERE q.position_id=p.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.movements m {hint} WHERE m.position_id=p.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines s {hint} WHERE s.position_id=p.id)
            ORDER BY k.ord;
            """,conn,tx);
        BindMembers(cmd,requested);
        using var cancel=SqlReadCancellation.Register(cmd,token);
        using var r=SqlReadCancellation.ExecuteReader(cmd,token);
        var extra=r.GetOrdinal("extra_json");
        var result=new Dictionary<long,SqlWriteValue[]>(requested.Length);
        for(var i=0;i<requested.Length;i++)
        {
            if(!r.Read() || SqlInteger.ReadInt32(r,0)!=i || !r.IsDBNull(extra) && Area.IsSummary(r.GetString(extra)))
                throw new SqlWriteDependencyException("Позиции или комплектующие изменились, связаны с другими записями или относятся к свёртке м².");
            result.Add(requested[i].Position,
                Enumerable.Range(1,r.FieldCount-1).Select(c=>SqlWriteValue.From(r.IsDBNull(c)?null:r.GetValue(c))).ToArray());
        }
        if(r.Read() || r.NextResult()) throw new InvalidDataException("Неоднозначный состав исходных позиций.");
        return result;
    }

    internal IReadOnlyList<Entry> ExpectedSections(long[]? ids)
    {
        if(ids is null) return sections.Sections;
        RequireGeneratedIds(ids);
        var expected=new Entry[sections.Sections.Count+picks.Length];
        for(var i=0;i<sections.Sections.Count;i++)
            expected[sectionOrders[i]]=sections.Sections[i] with {Order=sectionOrders[i]};
        for(var i=0;i<picks.Length;i++)
            expected[pickOrders[i]]=new Entry(ids[i],null,pickOrders[i],picks[i].Name!)
                {Native=new SqlServerDatabase.SectionNativeFields(picks[i].Name!,null,"","",null)};
        return expected;
    }

    internal IEnumerable<Row> ExpectedRows(long[]? created) => positions.Select(p=>
        created is not null && ordinals.TryGetValue(p.Id,out var i)
            ?p with {SystemId=created[i],ParentId=null}:p);

    private bool ImagesMatch(Dictionary<long,SqlWriteValue[]> images) =>
        picks.All(p=>images[p.Position.Id].SequenceEqual(p.Image)) &&
        componentImages.All(p=>images[p.Key].SequenceEqual(p.Value));

    private void RequireState(SqlConnection conn,SqlTransaction tx,long[]? created,CancellationToken token)
    {
        var identity=sections.Identity;
        var reading=tx.IsolationLevel==IsolationLevel.Snapshot?SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,identity.ContractId,token):null;
        var actual=SqlSectionCreateCommand.Read(conn,tx,identity.ContractId,token,reading);
        var rows=ReadRows(conn,tx,identity.ContractId,token);
        if(actual.Identity!=identity || actual.Title!=sections.Title || !actual.Sections.SequenceEqual(ExpectedSections(created)) ||
            !rows.SequenceEqual(ExpectedRows(created)) ||
            !ImagesMatch(ReadImages(conn,tx,MemberTargets(created),token)))
            throw new SqlWriteDependencyException("Не подтверждены точные исходные позиции и разделы.");
        if(created is not null) RequireNoLinkedSection(conn,tx,created,token);
    }

    private SqlCommand TargetCommand(SqlConnection conn,SqlTransaction tx,long[]? ids)
    {
        var cmd=new SqlCommand {Connection=conn,Transaction=tx};
        cmd.Parameters.Add("@contract",SqlDbType.BigInt).Value=sections.Identity.ContractId;
        cmd.Parameters.Add("@count",SqlDbType.Int).Value=picks.Length;
        BindTargets(cmd,Targets(ids));
        return cmd;
    }

    private long[] CreateAndMoveBatch(SqlConnection conn,SqlTransaction tx)
    {
        using var cmd=TargetCommand(conn,tx,null);
        cmd.Parameters.Add("@memberCount",SqlDbType.Int).Value=members.Length;
        cmd.Parameters.Add("@orders",SqlDbType.Xml).Value=new XElement("rows",pickOrders.Select((order,i)=>
            new XElement("r",new XAttribute("i",i),new XAttribute("o",order)))).ToString(SaveOptions.DisableFormatting);
        BindMembers(cmd,MemberTargets(null));
        cmd.CommandText="SET NOCOUNT ON; DECLARE @selected TABLE(ord int PRIMARY KEY, position_id bigint UNIQUE, system_id bigint); "+
            "INSERT @selected "+TargetsSql+"; "+$"""
            IF @@ROWCOUNT<>@count THROW 51007,'Incomplete position promotion input',1;
            DECLARE @newOrders TABLE(ord int PRIMARY KEY,new_order int);
            INSERT @newOrders SELECT n.value('@i','int'),n.value('@o','int') FROM @orders.nodes('/rows/r') x(n);
            IF @@ROWCOUNT<>@count THROW 51007,'Incomplete position order input',1;
            DECLARE @made TABLE(ord int PRIMARY KEY,section_id bigint UNIQUE);
            DECLARE @ordinal int=0;
            WHILE @ordinal<@count
            BEGIN
                INSERT dbo.systems(contract_id,name,[order],parent_id,smr_amount,heading,source_num,stage_sys_src)
                OUTPUT @ordinal,inserted.id INTO @made
                SELECT @contract,p.name,no.new_order,NULL,NULL,N'',N'',NULL
                FROM @selected v JOIN dbo.positions p ON p.id=v.position_id AND p.system_id=v.system_id
                  JOIN @newOrders no ON no.ord=v.ord
                WHERE v.ord=@ordinal AND p.parent_id IS NULL;
                IF @@ROWCOUNT<>1 THROW 51007,'Incomplete section creation',1;
                SET @ordinal=@ordinal+1;
            END;
            UPDATE p SET system_id=m.section_id,parent_id=NULL FROM dbo.positions p
              JOIN ({MemberTargetsSql}) v ON v.position_id=p.id AND v.system_id=p.system_id
               JOIN @made m ON m.ord=v.root_ord
            WHERE p.parent_id=v.parent_id OR (p.parent_id IS NULL AND v.parent_id IS NULL);
            IF @@ROWCOUNT<>@memberCount THROW 51007,'Incomplete position promotion',1;
            SELECT ord,section_id FROM @made ORDER BY ord;
            """;
        using var r=cmd.ExecuteReader();
        var ids=new long[picks.Length];
        for(var i=0;i<ids.Length;i++)
        {
            if(!r.Read() || SqlInteger.ReadInt32(r,0)!=i)
                throw new SqlWriteDependencyException("Не подтверждён порядок всех новых разделов.");
            ids[i]=SqlInteger.ReadInt64(r,1);
        }
        if(r.Read() || r.NextResult()) throw new InvalidDataException("Неоднозначный пакет новых разделов.");
        RequireGeneratedIds(ids);
        return ids;
    }

    private void RestoreBatch(SqlConnection conn,SqlTransaction tx,long[] ids)
    {
        using var cmd=TargetCommand(conn,tx,ids);
        cmd.Parameters.Add("@memberCount",SqlDbType.Int).Value=members.Length;
        BindMembers(cmd,MemberTargets(ids,restore:true));
        cmd.CommandText="SET NOCOUNT ON; DECLARE @selected TABLE(ord int PRIMARY KEY, position_id bigint UNIQUE, system_id bigint UNIQUE); "+
            "INSERT @selected "+TargetsSql+"; "+$"""
            IF @@ROWCOUNT<>@count THROW 51007,'Incomplete position promotion inverse',1;
            UPDATE p SET system_id=v.original_system,parent_id=v.parent_id FROM dbo.positions p
              JOIN ({MemberTargetsSql}) v ON v.position_id=p.id AND p.system_id=v.system_id
            WHERE p.parent_id IS NULL;
            IF @@ROWCOUNT<>@memberCount THROW 51007,'Incomplete position restore',1;
            DELETE sy FROM dbo.systems sy JOIN @selected v ON v.system_id=sy.id
            WHERE sy.contract_id=@contract AND sy.parent_id IS NULL
              AND NOT EXISTS(SELECT 1 FROM dbo.systems x WITH (UPDLOCK,HOLDLOCK) WHERE x.parent_id=sy.id OR x.stage_sys_src=sy.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.positions p WITH (UPDLOCK,HOLDLOCK) WHERE p.system_id=sy.id)
            """;
        if(SqlDmlCount.Execute(cmd)!=ids.Length) throw new SqlWriteDependencyException("Не все свои разделы остались пустыми.");
    }

    private void RequireNoLinkedSection(SqlConnection conn,SqlTransaction tx,long[] ids,CancellationToken token,bool removed=false)
    {
        using var cmd=TargetCommand(conn,tx,ids);
        cmd.CommandText="SELECT TOP(1) sy.id FROM dbo.systems sy JOIN ("+TargetsSql+
            ") v ON sy.parent_id=v.system_id OR sy.stage_sys_src=v.system_id"+(removed?" OR sy.id=v.system_id;":";");
        using var cancel=SqlReadCancellation.Register(cmd,token);
        if(SqlReadCancellation.Scalar(cmd,token) is not null)
            throw new SqlWriteDependencyException("Один из своих разделов сохранился после отмены или получил связанные разделы.");
    }

    private SqlCommand AuditCommand(SqlConnection conn,SqlTransaction tx,long[] ids)
    {
        var cmd=TargetCommand(conn,tx,ids);
        cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=sections.Identity.ObjectId;
        cmd.Parameters.Add("@detail",SqlDbType.NVarChar,64).Value=SqlActLifecycleCommand.CreationMarker(Intent.OperationId);
        cmd.Parameters.Add("@action",SqlDbType.NVarChar,16).Value=IsUndo?"delete":"create";
        return cmd;
    }

    private void WriteAudit(SqlConnection conn,SqlTransaction tx,long[] ids)
    {
        using var cmd=AuditCommand(conn,tx,ids);
        cmd.Parameters.Add("@time",SqlDbType.DateTime2).Value=DateTime.Now;
        cmd.Parameters.Add("@user",SqlDbType.NVarChar,64).Value=Environment.UserName;
        cmd.CommandText="INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id) "+
            "SELECT @time,@user,N'system',v.system_id,@action,@detail,@contract,@object FROM ("+TargetsSql+") v";
        if(SqlDmlCount.Execute(cmd)!=ids.Length) throw new SqlWriteDependencyException("Аудит всего преобразования не записан.");
    }

    private void RequireGeneratedIds(IReadOnlyList<long> ids)
    {
        if(ids.Count!=picks.Length) throw new SqlWriteDependencyException("Неполный пакет ID разделов.");
        var last=maxOldSectionId;
        foreach(var id in ids)
        {
            if(id<=last || id>int.MaxValue) throw new SqlWriteDependencyException("Не подтверждён порядок новых разделов.");
            last=id;
        }
    }

    private long[] ReadProtected(SqlConnection conn,SqlTransaction tx,SqlWriteGeneratedIds.RequestIdentity request,CancellationToken token,byte[]? emitted=null)
    {
        var payload=SqlWriteGeneratedIds.ReadPayload(conn,tx,request,SqlWriteGeneratedIds.PayloadBytes(picks.Length),token);
        if(payload is null || emitted is not null && !payload.AsSpan().SequenceEqual(emitted))
            throw new SqlWriteDependencyException("Нет полного защищённого пакета ID своих разделов.");
        var ids=SqlWriteGeneratedIds.Decode(payload,request,FixtureNonce,picks.Length);
        RequireGeneratedIds(ids);
        return ids;
    }

    private long[] RequireTerminal(SqlConnection conn,SqlTransaction tx,byte[]? emitted,CancellationToken token)
    {
        RequireSchema(conn,tx,token);
        var ids=ReadProtected(conn,tx,new(Intent),token,emitted);
        if(undoSections is { } own && !own.SequenceEqual(ids)) throw new SqlWriteDependencyException("Подтверждена чужая отмена.");
        using var cmd=AuditCommand(conn,tx,ids);
        cmd.CommandText="SELECT TOP(1) v.system_id FROM ("+TargetsSql+") v LEFT JOIN dbo.change_log l ON "+"""
            l.contract_id=@contract AND l.object_id=@object AND l.entity=N'system' AND l.entity_id=v.system_id AND l.action=@action
            AND DATALENGTH(l.details)=DATALENGTH(@detail) AND CONVERT(varbinary(max),l.details)=CONVERT(varbinary(max),@detail)
            GROUP BY v.system_id HAVING COUNT_BIG(l.entity_id)<>1;
            """;
        using(var cancel=SqlReadCancellation.Register(cmd,token))
            if(SqlReadCancellation.Scalar(cmd,token) is not null)
                throw new SqlWriteDependencyException("Аудит каждого раздела операции не подтверждён.");
        RequireState(conn,tx,IsUndo?null:ids,token);
        if(IsUndo) RequireNoLinkedSection(conn,tx,ids,token,removed:true);
        return ids;
    }

    internal IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> ReadReceiptValues(SqlConnection conn,SqlTransaction tx,
        byte[]? emitted,CancellationToken token)
    {
        RequireTerminal(conn,tx,emitted,token);
        return Intent.Changes.ToDictionary(c=>c.Target,c=>c.Desired);
    }

    internal Task<long[]> ResolveAsync(string cs,Guid owner,SqlWriteExecutionResult result,SqlWriteFeedCursor shown)
    {
        var receipt=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs,FixtureNonce,(conn,tx,ct)=>
        {
            var current=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,shown);
            if(current.ProtocolEpoch!=Intent.ProtocolEpoch) throw new SqlWriteDependencyException("Изменился журнал сметы.");
            return RequireTerminal(conn,tx,receipt.GeneratedIdentity,ct);
        },CancellationToken.None);
    }

    internal SqlPositionToSectionCommand CreateInverse(Guid owner,SqlWriteExecutionResult result,Guid operation,IReadOnlyList<long> ids)
    {
        var receipt=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
        var exact=ids.ToArray();
        RequireGeneratedIds(exact);
        // The recovered generic receipt may not carry the auxiliary bytes.
        // ResolveAsync reads them; Undo independently re-reads the immutable
        // source receipt again inside the same transaction before any DML.
        if(operation==Intent.OperationId || receipt.GeneratedIdentity is { } payload &&
            !SqlWriteGeneratedIds.Decode(payload,Intent,FixtureNonce,picks.Length).SequenceEqual(exact))
            throw new SqlWriteDependencyException("Не подтверждена история всего пакета своих разделов.");
        return new(FixtureNonce,sections,positions,picks,operation,owner,
            IsUndo?null:exact,IsUndo?null:new SqlWriteGeneratedIds.RequestIdentity(Intent),componentImages);
    }
}
