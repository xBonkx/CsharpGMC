using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using Entry=GmcSmeta.Core.Db.SqlServerDatabase.SectionEntry;
using Row=GmcSmeta.Core.Db.SqlPositionTransferOriginal.Row;

namespace GmcSmeta.Core.Db;

// One ordinary position becomes the only position of a new root section.
// No new position ID and no intermediate published empty section.
internal sealed class SqlPositionToSectionCommand : ISqlWriteAdapter
{
    internal const string FixtureKind="fixture32_position_to_section";
    internal const string Field="position_to_section";
    internal string FixtureNonce {get;}
    internal SqlWriteIntent Intent {get;}
    internal bool IsUndo => undoSection.HasValue;
    public string Kind=>FixtureKind;
    private readonly SqlSectionCreateCommand.Original sections;
    private readonly Row[] positions;
    private readonly Row row;
    private readonly SqlWriteValue[] values;
    private readonly string name;
    private readonly long? undoSection;
    private readonly SqlWriteGeneratedIds.RequestIdentity? sourceReceipt;
    private readonly SqlServerDatabase.SectionInsertionPlan plan;

    // Legacy creates at source rank+1 and renumbers by (rank,id).
    // For ordinary dense root sections the new identity follows the old
    // successor at that rank; reject an identity that doesn't confirm it.
    internal static long? LegacySectionAnchor(IReadOnlyList<Entry> layout,long source)
    {
        if(layout.Count>=SqlSectionOrderOriginal.MaxSections || !layout.Any(e=>e.Id==source) ||
            layout.Where((e,i)=>e.ParentId is not null || e.Order!=i).Any()) return null;
        var index=layout.Select((e,i)=>(e,i)).Single(x=>x.e.Id==source).i;
        return layout[Math.Min(index+1,layout.Count-1)].Id;
    }

    internal SqlPositionToSectionCommand(string nonce,SqlSectionCreateCommand.Original sections,Row[] positions,Row row,
        SqlWriteValue[] values,Guid operation,Guid session,long? undoSection=null,SqlWriteGeneratedIds.RequestIdentity? sourceReceipt=null)
    {
        if(!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || !SqlSectionCreateCommand.Supports(sections.Identity) ||
            positions.Count(p=>p.Id==row.Id)!=1 || row.ParentId is not null || row.StageSource is not null || row.Outside!=false ||
            positions.Any(p=>p.ParentId==row.Id || p.StageSource==row.Id) || values.Length==0)
            throw new SqlWriteDependencyException("Требуется исходная обычная позиция без комплектующих.");
        FixtureNonce=nonce; this.sections=sections with {Sections=Array.AsReadOnly(sections.Sections.ToArray())};
        this.positions=positions.ToArray(); this.row=row; this.values=values.ToArray();
        this.undoSection=undoSection; this.sourceReceipt=sourceReceipt;
        name=values[0].Value as string??"";
        if(name.Length is <1 or >255 || string.IsNullOrWhiteSpace(name) ||
            LegacySectionAnchor(sections.Sections,row.SystemId) is not long anchor ||
            !SqlServerDatabase.TryPlanSectionInsertion(sections.Sections,false,anchor,out var insertion,out _))
            throw new SqlWriteDependencyException("Выберите обычную позицию с названием в корневом разделе.");
        plan=insertion;
        var rank=plan.InsertionIndex;
        var created=new SqlWriteChange(new(SqlWriteEntity.Position,row.Id,Field),
            SqlWriteValue.From(IsUndo?sourceReceipt!.Value.OperationId.ToString("N"):null),
            SqlWriteValue.From(IsUndo?null:operation.ToString("N")));
        var ranks=sections.Sections.Where(e=>e.Order>=rank).Select(e=>new SqlWriteChange(new(SqlWriteEntity.System,e.Id,"order"),
            SqlWriteValue.From(IsUndo?e.Order+1:e.Order),SqlWriteValue.From(IsUndo?e.Order:e.Order+1)));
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
        var cells=values.Select((value,i)=>new SqlWriteExpectation(new(SqlWriteEntity.Position,row.Id,"promotion_value_"+i),value));
        var inverse=sourceReceipt is { } source ? new SqlWriteExpectation[]{
            new(new(SqlWriteEntity.Position,row.Id,"promotion_parent_receipt"),SqlWriteValue.From(source.RequestFingerprint)),
            new(new(SqlWriteEntity.Position,row.Id,"promotion_created_id"),SqlWriteValue.From(undoSection))} : [];
        Intent=new(operation,session,Kind,new[]{created}.Concat(ranks),
            sections.Identity.Dependencies().Concat(witness).Concat(cells).Concat(sectionsExpected).Concat(inverse),
            protocolEpoch:sections.Identity.ProtocolEpoch);
    }

    internal static Task<SqlPositionToSectionCommand> CaptureAsync(string cs,string nonce,SqlWriteFeedCursor shown,
        SqlSectionCreateCommand.Original sections,EstimateDocument document,int position,string name,Guid owner,Guid operation) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:shown);
            if(!checkpoint.Cursor.IsCompletedContinuationOf(shown) || !checkpoint.EnabledKinds.Contains(FixtureKind) ||
                !SqlSectionCreateCommand.Supports(sections.Identity) || sections.Identity.ProtocolEpoch!=shown.ProtocolEpoch)
                throw new SqlWriteDependencyException("Изменился исходный снимок сметы.");
            RequireSchema(conn,tx,ct);
            var layout=SqlSectionCreateCommand.Read(conn,tx,sections.Identity.ContractId,ct,sections.Identity);
            var positions=ReadRows(conn,tx,sections.Identity.ContractId,ct);
            if(!SameSections(layout,sections) || document.NativePositionOrders is not { } native || native.Count!=positions.Length ||
                !positions.All(p=>p.Id<=int.MaxValue && native.TryGetValue((int)p.Id,out var displayed) &&
                    displayed.SystemId==p.SystemId && displayed.ParentId==p.ParentId && displayed.Order==p.Order &&
                    displayed.StageSource==p.StageSource && displayed.Outside==p.Outside))
                throw new SqlWriteDependencyException("Изменились состав или порядок сметы.");
            var row=positions.SingleOrDefault(p=>p.Id==position && p.ParentId is null && p.Outside==false && p.StageSource is null);
            if(row is null) throw new SqlWriteDependencyException("Выбрана не обычная позиция КП.");
            var values=ReadImage(conn,tx,position,row.SystemId,ct);
            if(values[0].Value as string!=name) throw new SqlWriteDependencyException("Изменилось название позиции.");
            return new SqlPositionToSectionCommand(nonce,sections,positions,row,values,operation,owner);
        },CancellationToken.None);

    private static bool SameSections(SqlSectionCreateCommand.Original current,SqlSectionCreateCommand.Original expected) =>
        current.Identity==expected.Identity && current.Title==expected.Title && current.Sections.SequenceEqual(expected.Sections);

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        Validate(null!,null!,intent);
        var root=sections.Identity.ContractId;
        return new(sections.Identity.IdentityScopes().Concat([
            new(new(SqlWriteEntity.Contract,root,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive),
            new(new(SqlWriteEntity.System,row.SystemId,SqlWriteScopeRole.Structure),SqlWriteLockMode.Exclusive),
            new(new(SqlWriteEntity.Position,row.Id,SqlWriteScopeRole.Identity),SqlWriteLockMode.Exclusive),
            new(new(SqlWriteEntity.Position,row.Id,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive)
        ]).Concat(undoSection is long id ? [new(new(SqlWriteEntity.System,id,SqlWriteScopeRole.Structure),SqlWriteLockMode.Exclusive)] : []));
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
        long id;
        if(undoSection is long own)
        {
            if(ReadProtected(conn,tx,sourceReceipt!.Value,default)!=own)
                throw new SqlWriteDependencyException("Не подтверждён свой созданный раздел.");
            RequireState(conn,tx,own,default);
            id=own;
            Move(conn,tx,own,row.SystemId);
            DeleteEmpty(conn,tx,own);
            var ranks=intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.System).ToArray();
            if(ranks.Length>0) SqlScopedOrderWrite.Apply(conn,tx,new(intent.OperationId,intent.ClientSessionId,
                intent.Kind,ranks,protocolEpoch:intent.ProtocolEpoch),SqlWriteEntity.System,sections.Identity.ContractId,
                sections.Identity.ContractId,sections.Identity.ObjectId);
        }
        else
        {
            RequireState(conn,tx,null,default);
            var created=SqlServerDatabase.InsertSectionInTransaction(conn,tx,sections.Identity.ContractId,name,plan);
            id=created.Id;
            if(id is <=0 or >int.MaxValue || sections.Sections.Any(e=>e.Id>=id))
                throw new SqlWriteDependencyException("Порядок нового раздела не подтверждён.");
            Move(conn,tx,row.SystemId,id);
        }
        WriteAudit(conn,tx,id);
        var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
            {GeneratedIdentity=SqlWriteGeneratedIds.Encode(intent,FixtureNonce,[id])};
        SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        if(RequireTerminal(conn,tx,receipt.GeneratedIdentity,default)!=id)
            throw new SqlWriteDependencyException("Неверная квитанция преобразования.");
        return receipt;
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

    private static SqlWriteValue[] ReadImage(SqlConnection conn,SqlTransaction tx,long position,long system,CancellationToken token)
    {
        var hint=tx.IsolationLevel==IsolationLevel.Snapshot?"":"WITH (UPDLOCK,HOLDLOCK)";
        using var cmd=new SqlCommand($"""
            SELECT p.name,p.unit,p.num,p.basis,p.qty,p.price,p.purchase_price,p.work_price,p.work_sell,p.work_cost,
              p.note,p.formulas,p.extra_json,p.area_manual,p.cost_note,p.cost_color,p.catalog_item_id,p.source_row
            FROM dbo.positions p {hint}
            WHERE p.id=@position AND p.system_id=@system AND p.parent_id IS NULL AND p.stage_src IS NULL AND p.out_of_kp=0
              AND NOT EXISTS(SELECT 1 FROM dbo.positions child {hint} WHERE child.parent_id=p.id OR child.stage_src=p.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.act_lines a {hint} WHERE a.position_id=p.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.procurement q {hint} WHERE q.position_id=p.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.movements m {hint} WHERE m.position_id=p.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines s {hint} WHERE s.position_id=p.id);
            """,conn,tx);
        cmd.Parameters.Add("@position",SqlDbType.BigInt).Value=position;
        cmd.Parameters.Add("@system",SqlDbType.BigInt).Value=system;
        using var cancel=SqlReadCancellation.Register(cmd,token);
        using var r=SqlReadCancellation.ExecuteReader(cmd,token);
        if(!r.Read()) throw new SqlWriteDependencyException("Позиция имеет комплектующие или связанные записи либо уже изменена.");
        var result=Enumerable.Range(0,r.FieldCount).Select(i=>SqlWriteValue.From(r.IsDBNull(i)?null:r.GetValue(i))).ToArray();
        if(r.Read() || r.NextResult()) throw new InvalidDataException("Неоднозначная исходная позиция.");
        return result;
    }

    private void RequireState(SqlConnection conn,SqlTransaction tx,long? created,CancellationToken token)
    {
        var identity=sections.Identity;
        var reading=tx.IsolationLevel==IsolationLevel.Snapshot?SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,identity.ContractId,token):null;
        var actual=SqlSectionCreateCommand.Read(conn,tx,identity.ContractId,token,reading);
        var expected=sections.Sections.Select(e=>created.HasValue && e.Order>=plan.InsertionIndex?e with {Order=e.Order+1}:e).ToList();
        if(created is long id)
            expected.Insert(plan.InsertionIndex,new Entry(id,null,plan.InsertionIndex,name)
                {Native=new SqlServerDatabase.SectionNativeFields(name,null,"","",null)});
        var rows=ReadRows(conn,tx,identity.ContractId,token);
        if(actual.Identity!=identity || actual.Title!=sections.Title || !actual.Sections.SequenceEqual(expected) ||
            !rows.SequenceEqual(positions.Select(p=>p.Id==row.Id && created.HasValue?p with {SystemId=created.Value}:p)) ||
            !ReadImage(conn,tx,row.Id,created??row.SystemId,token).SequenceEqual(values))
            throw new SqlWriteDependencyException("Не подтверждены точный раздел и исходная позиция.");
        if(created is long owned) RequireNoLinkedSection(conn,tx,owned,token);
    }

    private void Move(SqlConnection conn,SqlTransaction tx,long from,long to)
    {
        using var cmd=new SqlCommand("""
            UPDATE p SET system_id=@to FROM dbo.positions p
            JOIN dbo.systems dst ON dst.id=@to AND dst.contract_id=@contract
            WHERE p.id=@position AND p.system_id=@from AND p.parent_id IS NULL;
            """,conn,tx);
        cmd.Parameters.Add("@from",SqlDbType.BigInt).Value=from;
        cmd.Parameters.Add("@to",SqlDbType.BigInt).Value=to;
        cmd.Parameters.Add("@contract",SqlDbType.BigInt).Value=sections.Identity.ContractId;
        cmd.Parameters.Add("@position",SqlDbType.BigInt).Value=row.Id;
        if(SqlDmlCount.Execute(cmd)!=1) throw new SqlWriteDependencyException("Позиция не перемещена в точный раздел.");
    }

    private void RequireNoLinkedSection(SqlConnection conn,SqlTransaction tx,long id,CancellationToken token)
    {
        using var cmd=new SqlCommand("SELECT TOP(1) id FROM dbo.systems WHERE parent_id=@id OR stage_sys_src=@id;",conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
        using var cancel=SqlReadCancellation.Register(cmd,token);
        if(SqlReadCancellation.Scalar(cmd,token) is not null)
            throw new SqlWriteDependencyException("Созданный раздел получил связанные разделы.");
    }

    private void DeleteEmpty(SqlConnection conn,SqlTransaction tx,long id)
    {
        using var cmd=new SqlCommand("""
            DELETE sy FROM dbo.systems sy WHERE sy.id=@id AND sy.contract_id=@contract AND sy.parent_id IS NULL
              AND NOT EXISTS(SELECT 1 FROM dbo.systems x WITH (UPDLOCK,HOLDLOCK) WHERE x.parent_id=sy.id OR x.stage_sys_src=sy.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.positions p WITH (UPDLOCK,HOLDLOCK) WHERE p.system_id=sy.id);
            """,conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
        cmd.Parameters.Add("@contract",SqlDbType.BigInt).Value=sections.Identity.ContractId;
        if(SqlDmlCount.Execute(cmd)!=1) throw new SqlWriteDependencyException("Свой раздел больше не пуст.");
    }

    private SqlCommand AuditCommand(SqlConnection conn,SqlTransaction tx,long system)
    {
        var cmd=new SqlCommand {Connection=conn,Transaction=tx};
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=system;
        cmd.Parameters.Add("@contract",SqlDbType.BigInt).Value=sections.Identity.ContractId;
        cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=sections.Identity.ObjectId;
        cmd.Parameters.Add("@detail",SqlDbType.NVarChar,64).Value=SqlActLifecycleCommand.CreationMarker(Intent.OperationId);
        cmd.Parameters.Add("@action",SqlDbType.NVarChar,16).Value=IsUndo?"delete":"create";
        return cmd;
    }

    private void WriteAudit(SqlConnection conn,SqlTransaction tx,long system)
    {
        using var cmd=AuditCommand(conn,tx,system);
        cmd.Parameters.Add("@time",SqlDbType.DateTime2).Value=DateTime.Now;
        cmd.Parameters.Add("@user",SqlDbType.NVarChar,64).Value=Environment.UserName;
        cmd.CommandText="INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id) VALUES(@time,@user,N'system',@id,@action,@detail,@contract,@object);";
        if(SqlDmlCount.Execute(cmd)!=1) throw new SqlWriteDependencyException("Аудит преобразования не записан.");
    }

    private long ReadProtected(SqlConnection conn,SqlTransaction tx,SqlWriteGeneratedIds.RequestIdentity request,CancellationToken token,byte[]? emitted=null)
    {
        var payload=SqlWriteGeneratedIds.ReadPayload(conn,tx,request,SqlWriteGeneratedIds.PayloadBytes(1),token);
        if(payload is null || emitted is not null && !payload.AsSpan().SequenceEqual(emitted))
            throw new SqlWriteDependencyException("Нет защищённого ID своего раздела.");
        var id=SqlWriteGeneratedIds.Decode(payload,request,FixtureNonce,1)[0];
        if(id<=0 || id>int.MaxValue || sections.Sections.Any(e=>e.Id==id))
            throw new SqlWriteDependencyException("Квитанция не содержит нового ID раздела.");
        return id;
    }

    private long RequireTerminal(SqlConnection conn,SqlTransaction tx,byte[]? emitted,CancellationToken token)
    {
        RequireSchema(conn,tx,token);
        var id=ReadProtected(conn,tx,new(Intent),token,emitted);
        if(undoSection is long own && own!=id) throw new SqlWriteDependencyException("Подтверждена чужая отмена.");
        using var cmd=AuditCommand(conn,tx,id);
        cmd.CommandText="""
            SELECT COUNT_BIG(*) FROM dbo.change_log WHERE contract_id=@contract AND object_id=@object
              AND entity=N'system' AND entity_id=@id AND action=@action
              AND DATALENGTH(details)=DATALENGTH(@detail) AND CONVERT(varbinary(max),details)=CONVERT(varbinary(max),@detail);
            """;
        using(var cancel=SqlReadCancellation.Register(cmd,token))
            if(SqlInteger.RequireInt64(SqlReadCancellation.Scalar(cmd,token))!=1)
                throw new SqlWriteDependencyException("Аудит операции не подтверждён.");
        RequireState(conn,tx,IsUndo?null:id,token);
        if(IsUndo)
        {
            cmd.CommandText="SELECT TOP(1) id FROM dbo.systems WHERE id=@id OR parent_id=@id OR stage_sys_src=@id;";
            using var cancel=SqlReadCancellation.Register(cmd,token);
            if(SqlReadCancellation.Scalar(cmd,token) is not null)
                throw new SqlWriteDependencyException("Свой раздел сохранился после отмены.");
        }
        return id;
    }

    internal IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> ReadReceiptValues(SqlConnection conn,SqlTransaction tx,
        byte[]? emitted,CancellationToken token)
    {
        RequireTerminal(conn,tx,emitted,token);
        return Intent.Changes.ToDictionary(c=>c.Target,c=>c.Desired);
    }

    internal Task<long> ResolveAsync(string cs,Guid owner,SqlWriteExecutionResult result,SqlWriteFeedCursor shown)
    {
        var receipt=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs,FixtureNonce,(conn,tx,ct)=>
        {
            var current=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,shown);
            if(current.ProtocolEpoch!=Intent.ProtocolEpoch) throw new SqlWriteDependencyException("Изменился журнал сметы.");
            return RequireTerminal(conn,tx,receipt.GeneratedIdentity,ct);
        },CancellationToken.None);
    }

    internal SqlPositionToSectionCommand CreateInverse(Guid owner,SqlWriteExecutionResult result,Guid operation,long id)
    {
        var receipt=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
        if(operation==Intent.OperationId || id<=0 || id>int.MaxValue || sections.Sections.Any(e=>e.Id==id) ||
            receipt.GeneratedIdentity is { } payload && SqlWriteGeneratedIds.Decode(payload,Intent,FixtureNonce,1)[0]!=id)
            throw new SqlWriteDependencyException("Не подтверждена история своего раздела.");
        return new(FixtureNonce,sections,positions,row,values,operation,owner,
            IsUndo?null:id,IsUndo?null:new SqlWriteGeneratedIds.RequestIdentity(Intent));
    }
}
