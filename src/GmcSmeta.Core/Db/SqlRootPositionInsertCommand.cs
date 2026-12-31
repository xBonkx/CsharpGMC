using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// One blank position/component in an existing section of an independent draft.
// Reuses the existing insertion core and exact own creation/removal history.
internal sealed partial class SqlRootPositionInsertCommand : ISqlWriteAdapter
{
    // Keep the existing reviewed kind/creation target, including component creation.
    internal const string FixtureKind = "fixture32_root_position_insert";
    internal sealed record Original(SqlSectionIdentity Identity,long SystemId,string Name,string ContractName,
        SqlWriteValue Smr,SqlWriteValue Transport,SqlWriteValue Pnr,long? ParentSystemId=null,
        IReadOnlyList<SqlSectionOrderOriginal.Entry>? Members=null,bool RequiresProtectedIdentity=false);
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;
    private readonly Original original;
    private readonly SqlWriteScopePlan scope;
    private readonly Reverse? reverse;
    private readonly long? afterId,parentPositionId;
    private readonly int insertionOrder;
    private readonly IReadOnlyList<SqlCatalogRootInsert>? firstSectionCatalog;
    internal sealed record FirstSectionIds(long SectionId,IReadOnlyList<long> PositionIds,long[]? CatalogIds=null);
    private sealed record Reverse(SqlWriteGeneratedIds.RequestIdentity ConfirmedIdentity,long PositionId,bool Delete,
        long? SectionId=null,IReadOnlyList<long>? PositionIds=null)
    {
        internal Guid ConfirmedOperation => ConfirmedIdentity.OperationId;
    }

    private SqlRootPositionInsertCommand(string nonce,Original original,Guid operation,Guid session,Reverse? reverse=null,
        long? afterId=null,long? parentPositionId=null,SqlCatalogRootInsert? catalog=null,ClipboardRoot? clipboard=null,ClipboardRoot[]? batch=null,ClipboardSource[]? clipboardSources=null,
        IReadOnlyList<SqlCatalogRootInsert>? firstSectionCatalog=null)
    {
        FixtureNonce=nonce; this.original=original; this.reverse=reverse; this.clipboard=clipboard; this.batch=batch; this.clipboardSources=clipboardSources;
        this.afterId=afterId; this.parentPositionId=parentPositionId;
        var firstSection=firstSectionCatalog is not null || original.SystemId==0 && catalog is not null;
        this.firstSectionCatalog=firstSection ? (firstSectionCatalog ?? new[] { catalog! }) : null;
        this.catalog=firstSection ? null : catalog;
        if(CreatesFirstSection)
        {
            if(!Guid.TryParseExact(nonce,"N",out _) || original.SystemId!=0 || !original.RequiresProtectedIdentity ||
                !Admitted(original.Identity) || afterId is not null || parentPositionId is not null)
                throw new SqlWriteDependencyException("Не подтверждён пустой документ для создания первого раздела.");
            if (this.firstSectionCatalog is { } picks) ValidateFirstSectionCatalog(picks,original.Identity);
            else if (batch is null || clipboardSources is not null || clipboard is not null || catalog is not null ||
                !ValidFirstClipboardBatch())
                throw new SqlWriteDependencyException("Нет полного состава обычных строк для первого раздела.");
            ValidateFirstSectionReverse(FirstSectionCount,reverse);
            insertionOrder=0;
            var contractTarget=new SqlWriteTarget(SqlWriteEntity.Contract,original.Identity.ContractId,"root_position_creation");
            var contractChange=reverse is { Delete:true }
                ? new SqlWriteChange(contractTarget,SqlWriteValue.From(reverse.ConfirmedOperation.ToString("N")),SqlWriteValue.From(null))
                : new SqlWriteChange(contractTarget,SqlWriteValue.From(null),SqlWriteValue.From(operation.ToString("N")));
            var firstReverseEvidence=reverse is null ? Array.Empty<SqlWriteExpectation>() : FirstSectionReverseEvidence(reverse);
            IEnumerable<SqlWriteExpectation> firstProtectedEvidence=[
                new(new(SqlWriteEntity.Contract,original.Identity.ContractId,"root_protected_identity"),SqlWriteValue.From(true))];
            if(reverse is { Delete:true } firstRemoval)
                firstProtectedEvidence=firstProtectedEvidence.Append(new(new(SqlWriteEntity.Contract,original.Identity.ContractId,
                    "root_history_fingerprint"),SqlWriteValue.From(firstRemoval.ConfirmedIdentity.RequestFingerprint)));
            Intent=new(operation,session,FixtureKind,new[] { contractChange },
                original.Identity.Dependencies().Concat([
                    new(new(SqlWriteEntity.Contract,original.Identity.ContractId,"name"),SqlWriteValue.From(original.ContractName)),
                    new(new(SqlWriteEntity.Contract,original.Identity.ContractId,"smr_amount"),original.Smr),
                    new(new(SqlWriteEntity.Contract,original.Identity.ContractId,"transport_amount"),original.Transport),
                    new(new(SqlWriteEntity.Contract,original.Identity.ContractId,"pnr_amount"),original.Pnr),
                    new(new(SqlWriteEntity.Contract,original.Identity.ContractId,"root_section_count"),SqlWriteValue.From(0L)),
                    new(new(SqlWriteEntity.Contract,original.Identity.ContractId,"root_section_name"),
                        SqlWriteValue.From(SqlServerDatabase.FirstSectionName))
                ]).Concat(firstReverseEvidence).Concat(firstProtectedEvidence)
                  .Concat(this.firstSectionCatalog is { } entries ? FirstSectionCatalogDependencies(entries) : ClipboardDependencies()),
                protocolEpoch:original.Identity.ProtocolEpoch);
            scope=new(original.Identity.IdentityScopes().Concat([
                new(new(SqlWriteEntity.Contract,original.Identity.ContractId,SqlWriteScopeRole.Aggregate),
                    SqlWriteLockMode.Exclusive)]).Concat(this.firstSectionCatalog is { } items ? FirstSectionCatalogScopes(items) : ClipboardScopes()));
            return;
        }
        var members=Members(original);
        insertionOrder=PlanPlacement(members,afterId,parentPositionId);
        var target=new SqlWriteTarget(SqlWriteEntity.System,original.SystemId,"root_position_creation");
        var change=reverse is { Delete:true }
            ? new SqlWriteChange(target,SqlWriteValue.From(reverse.ConfirmedOperation.ToString("N")),SqlWriteValue.From(null))
            : new SqlWriteChange(target,SqlWriteValue.From(null),SqlWriteValue.From(operation.ToString("N")));
        var reverseEvidence=reverse is null ? Array.Empty<SqlWriteExpectation>() : new[] {
            new SqlWriteExpectation(new(SqlWriteEntity.System,original.SystemId,"root_history_operation"),
                SqlWriteValue.From(reverse.ConfirmedOperation.ToString("N"))),
            new SqlWriteExpectation(new(SqlWriteEntity.System,original.SystemId,"root_history_position"),
                SqlWriteValue.From(reverse.PositionId))
        };
        // Preserve the historical fixture's exact intent bytes. The explicitly
        // installed protected slot is a capability of the displayed snapshot.
        IEnumerable<SqlWriteExpectation> protectedEvidence=original.RequiresProtectedIdentity
            ? [new(new(SqlWriteEntity.System,original.SystemId,"root_protected_identity"),SqlWriteValue.From(true))] : [];
        if(original.RequiresProtectedIdentity && reverse is { Delete:true } own)
            protectedEvidence=protectedEvidence.Append(new(new(SqlWriteEntity.System,original.SystemId,"root_history_fingerprint"),
                SqlWriteValue.From(own.ConfirmedIdentity.RequestFingerprint)));
        var orderChanges=members.Where(e=>e.Order>=insertionOrder).Select(e=>new SqlWriteChange(new(SqlWriteEntity.Position,e.Id,"order"),
            SqlWriteValue.From(reverse is { Delete:true }?ShiftedOrder(e):e.Order),
            SqlWriteValue.From(reverse is { Delete:true }?e.Order:ShiftedOrder(e))));
        Intent=new(operation,session,FixtureKind,new[] { change }.Concat(orderChanges),
            original.Identity.Dependencies().Concat([
                new(new(SqlWriteEntity.Contract,original.Identity.ContractId,"name"),SqlWriteValue.From(original.ContractName)),
                new(new(SqlWriteEntity.Contract,original.Identity.ContractId,"smr_amount"),original.Smr),
                new(new(SqlWriteEntity.Contract,original.Identity.ContractId,"transport_amount"),original.Transport),
                new(new(SqlWriteEntity.Contract,original.Identity.ContractId,"pnr_amount"),original.Pnr),
                new(new(SqlWriteEntity.System,original.SystemId,"contract_id"),SqlWriteValue.From(original.Identity.ContractId)),
                new(new(SqlWriteEntity.System,original.SystemId,"parent_id"),SqlWriteValue.From(original.ParentSystemId)),
                new(new(SqlWriteEntity.System,original.SystemId,"stage_sys_src"),SqlWriteValue.From(null)),
                new(new(SqlWriteEntity.System,original.SystemId,"name"),SqlWriteValue.From(original.Name)),
                new(new(SqlWriteEntity.System,original.SystemId,"root_creation_after"),SqlWriteValue.From(afterId)),
                new(new(SqlWriteEntity.System,original.SystemId,"root_creation_parent"),SqlWriteValue.From(parentPositionId))
            ]).Concat(reverseEvidence).Concat(protectedEvidence).Concat(CatalogDependencies()).Concat(ClipboardDependencies()).Concat(ClipboardSourceDependencies()).Concat(members.SelectMany(e=>new SqlWriteExpectation[] {
                new(new(SqlWriteEntity.Position,e.Id,"system_id"),SqlWriteValue.From(original.SystemId)),
                new(new(SqlWriteEntity.Position,e.Id,"parent_id"),SqlWriteValue.From(e.ParentId)),
                new(new(SqlWriteEntity.Position,e.Id,"stage_src"),SqlWriteValue.From(e.StageSource)),
                new(new(SqlWriteEntity.Position,e.Id,"out_of_kp"),SqlWriteValue.From(e.Outside)),
                new(new(SqlWriteEntity.Position,e.Id,"order"),SqlWriteValue.From(reverse is { Delete:true }?ShiftedOrder(e):e.Order)) })),
            protocolEpoch:original.Identity.ProtocolEpoch);
        scope=new(original.Identity.IdentityScopes().Concat([
            new(new(SqlWriteEntity.Contract,original.Identity.ContractId,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive),
            new(new(SqlWriteEntity.System,original.SystemId,SqlWriteScopeRole.Structure),SqlWriteLockMode.Exclusive),
            new(new(SqlWriteEntity.System,original.SystemId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared)]).Concat(CatalogScopes()).Concat(ClipboardScopes()).Concat(ClipboardSourceScopes()));
    }

    internal static Task<Original> CaptureOwnedSchema32Async(string cs,string nonce,long contract,long system,
        CancellationToken token=default) => SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>Read(conn,tx,contract,system,expectEmpty:true,token:ct),token);

    internal static SqlRootPositionInsertCommand CreateOwnedSchema32(string nonce,Original original,
        Guid operation,Guid session,long? afterId=null,long? parentPositionId=null,bool sectionStep=false)
    {
        ArgumentNullException.ThrowIfNull(original);
        if(!Guid.TryParseExact(nonce,"N",out _) || !Admitted(original.Identity) || original.SystemId<=0 ||
            Members(original).Count>=SqlPositionOrderOriginal.MaxPositions || Members(original).Any(e=>e.StageSource is not null))
            throw new SqlWriteDependencyException("Exact owned blank root insertion required.");
        return new(nonce,original,operation,session,afterId:afterId,parentPositionId:parentPositionId) { SectionStep=sectionStep };
    }

    private static bool Admitted(SqlSectionIdentity i) => i.Schema32Fixture && !i.Locked && i.Kind=="kp" &&
        i.StageOf is null && i.AgreementId is null && i.BaseContractId is null && i.Form.Length==0;

    private static Original Read(SqlConnection conn,SqlTransaction tx,long contract,long system,bool expectEmpty,
        CancellationToken token=default,bool readMembers=true)
    {
        var sections=ReadSections(conn,tx,contract,system,expectEmpty,token,out _,readMembers:readMembers);
        return sections.TryGetValue(system,out var original) && sections.Count==1 ? original :
            throw new SqlWriteDependencyException("The selected insertion section changed.");
    }

    private static Original ReadEmptyContract(SqlConnection conn,SqlTransaction tx,long contract,
        CancellationToken token=default)
    {
        var sections=ReadSections(conn,tx,contract,null,false,token,out var empty);
        return sections.Count==0 && empty is not null ? empty :
            throw new SqlWriteDependencyException("Документ уже содержит раздел. Обнови смету.");
    }

    private static IReadOnlyDictionary<long,Original> ReadSections(SqlConnection conn,SqlTransaction tx,
        long contract,long? system,bool expectEmpty,CancellationToken token,out Original? emptyContract,
        OpeningSlotProof? openingSlot=null,bool readMembers=true)
    {
        SqlTotalsArticleOriginal.RequireReadTransaction(conn,tx,contract,token);
        // Only a proved current opening may spare this one metadata SELECT.
        // Never skip the stricter owned identity, financial header or range.
        var knownSlot=system is null ? openingSlot?.In(conn,tx) : null;
        // Select the fixed query shape instead of optional-parameter OR predicates.
        var sectionFilter=system is null?"":"AND sy.id=@system";
        var emptyFilter=expectEmpty?"AND NOT EXISTS(SELECT 1 FROM dbo.positions p WHERE p.system_id=sy.id)":"";
        using var cmd=new SqlCommand(SqlSectionOrderOriginal.OwnedIdentitySql+"\n"+
            (knownSlot.HasValue ? "" : SqlWriteGeneratedIds.FixtureColumnProbeSql+"\n")+$"""
            SELECT name,smr_amount,transport_amount,pnr_amount FROM dbo.contracts WHERE id=@id;
            SELECT TOP(@limit) sy.name,sy.id,sy.parent_id
            FROM dbo.systems sy
            WHERE sy.contract_id=@id AND sy.stage_sys_src IS NULL
              {sectionFilter}
              AND (sy.parent_id IS NULL OR EXISTS(SELECT 1 FROM dbo.systems root
                  WHERE root.id=sy.parent_id AND root.contract_id=@id AND root.parent_id IS NULL))
              AND NOT EXISTS(SELECT 1 FROM dbo.contracts child WHERE child.stage_of=@id OR child.base_contract_id=@id)
              {emptyFilter}
            ORDER BY sy.id;
            """ + (system is null?"":MemberHierarchyGuardSql+(readMembers?MemberReadSql:"")),conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=contract;
        if(system is long selectedSystem) cmd.Parameters.Add("@system",SqlDbType.BigInt).Value=selectedSystem;
        cmd.Parameters.Add("@limit",SqlDbType.Int).Value=SqlSectionOrderOriginal.MaxSections+1;
        if(system is not null && readMembers) cmd.Parameters.Add("@membersLimit",SqlDbType.Int).Value=SqlPositionOrderOriginal.MaxPositions+1;
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(cmd,token);
        var owner=SqlSectionIdentity.ReadOwned(reader,contract,token);
        if(!Admitted(owner) || !reader.NextResult())
            throw new SqlWriteDependencyException("The section is no longer in an independent draft.");
        bool requiresProtectedIdentity;
        if(knownSlot is bool installed) requiresProtectedIdentity=installed;
        else
        {
            if(reader.FieldCount!=1 || reader.GetFieldType(0)!=typeof(int) || !reader.Read())
                throw new SqlWriteDependencyException("The section is no longer in an independent draft.");
            requiresProtectedIdentity=SqlWriteGeneratedIds.DecodeFixtureColumnState(reader.GetValue(0));
            if(reader.Read() || !reader.NextResult())
                throw new InvalidDataException("Missing exact root owner or protected identity capability.");
        }
        if(!reader.Read())
            throw new InvalidDataException("Missing exact root owner or protected identity capability.");
        SqlWriteValue Field(int index)=>SqlWriteValue.From(reader.IsDBNull(index)?null:reader.GetValue(index));
        var contractName=reader.GetString(0);
        var smr=Field(1); var transport=Field(2); var pnr=Field(3);
        if(reader.Read() || !reader.NextResult()) throw new InvalidDataException("Ambiguous root owner.");
        var images=new Dictionary<long,Original>();
        while(reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if(images.Count==SqlSectionOrderOriginal.MaxSections || reader.IsDBNull(0))
                throw new SqlWriteDependencyException("Complete insertion section capture exceeds its bound or is invalid.");
            var id=SqlInteger.ReadInt64(reader,1);
            if(!images.TryAdd(id,new(owner,id,reader.GetString(0),contractName,smr,transport,pnr,
                reader.IsDBNull(2)?null:SqlInteger.ReadInt64(reader,2),RequiresProtectedIdentity:requiresProtectedIdentity)))
                throw new InvalidDataException("Ambiguous insertion section.");
        }
        if(system is not null && readMembers)
        {
            if(!reader.NextResult()) throw new InvalidDataException("Position insertion membership is missing.");
            ReadMembers(reader,images,token);
        }
        if(reader.NextResult()) throw new InvalidDataException("Unexpected insertion section result.");
        emptyContract=images.Count==0 && system is null
            ? new Original(owner,0,"",contractName,smr,transport,pnr,null,null,requiresProtectedIdentity)
            : null;
        return images;
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if(intent.RequestFingerprint!=Intent.RequestFingerprint) throw new ArgumentException("Exact root insertion intent required.");
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent) =>
        ApplyCore(conn,tx,intent,record:false);

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent) =>
        ApplyCore(conn,tx,intent,record:true);

    private SqlWriteReceipt ApplyCore(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent,bool record)
    {
        RequireIntent(intent);
        if(CreatesFirstSection) return ApplyFirstSectionCore(conn,tx,intent,record);
        if((catalog is not null || IsClipboardInsert) && !record)
            throw new InvalidOperationException("Populated insertion requires its protected journal receipt.");
        if(batch is not null) return ApplyClipboardBatch(conn,tx,intent);
        if(reverse is { Delete:true } removal) return RemoveExactOwnRoot(conn,tx,intent,removal,record);
        // The ordinary protected forward blank can compare its complete
        // membership in the existing locked placement read instead of
        // transferring the same section twice before any writes. Owner,
        // foreign hierarchy, protected slot and terminal proofs stay fresh.
        var lockedMembership=record && original.RequiresProtectedIdentity && reverse is null &&
            catalog is null && clipboard is null && parentPositionId is null;
        var current=Read(conn,tx,original.Identity.ContractId,original.SystemId,expectEmpty:false,
            readMembers:!lockedMembership);
        if(!(lockedMembership?SameOwner(current,original):SameOriginal(current,original)))
            throw new SqlWriteDependencyException("The displayed section membership or native order changed.");
        if(reverse is { } redo && ReadRemovedId(conn,tx,redo.ConfirmedOperation)!=redo.PositionId)
            throw new SqlWriteDependencyException("The own removal witness changed.");
        RequireCurrentCatalogPick(conn,tx,exclude:null);
        var item=clipboard is { } copy
            ? ApplyClipboardRoot(conn,tx,intent,copy)
            : SqlServerDatabase.ApplyAddPosition(conn,tx,original.Identity.ContractId,
                original.SystemId,afterId,parentPositionId,false,intent.OperationId,catalog,
                expectedMembers:lockedMembership?Members(original):null);
        if(item.Error is not null) throw new SqlWriteDependencyException(item.Error);
        if(item.SystemId!=original.SystemId || item.Order!=insertionOrder || item.PositionId is <=0 or >int.MaxValue)
            throw new InvalidDataException("Inserted root did not match its own native receipt.");
        var receipt=ExactReceipt(intent,original.RequiresProtectedIdentity
            ? SqlWriteGeneratedIds.Encode(intent,FixtureNonce,[item.PositionId]) : null);
        // The real executor verifies the same native graph after the journal
        // INSERT, before COMMIT. Direct rollback-only Apply still verifies it.
        if(record) SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        if(ReadCreatedId(conn,tx,new SqlWriteGeneratedIds.RequestIdentity(intent),requireProtected:record && original.RequiresProtectedIdentity,
            emitted:record?receipt.GeneratedIdentity:null)!=item.PositionId)
            throw new InvalidDataException("Inserted root did not match its own native receipt.");
        RequireCurrentCatalogPick(conn,tx,exclude:item.PositionId);
        return receipt;
    }

    internal const string BlankPositionMatchesSql = """
        (p.parent_id=@parent OR (p.parent_id IS NULL AND @parent IS NULL))
        AND p.stage_src IS NULL AND p.catalog_item_id IS NULL
        AND p.[order]=@order AND p.out_of_kp=0 AND p.qty=1 AND p.price=0
        AND DATALENGTH(p.name)=0
        AND p.unit COLLATE Latin1_General_100_BIN2=N'шт' AND DATALENGTH(p.unit)=DATALENGTH(N'шт')
        AND p.purchase_price IS NULL
        """ + "\n" + NewPositionDefaultsSql + "\n" + """
        -- A blank insertion owns exactly the new position and its audit.
        -- No dependent business row may be introduced by DML/audit triggers.
        AND NOT EXISTS(SELECT 1 FROM dbo.positions linked WHERE linked.parent_id=p.id OR linked.stage_src=p.id)
        AND NOT EXISTS(SELECT 1 FROM dbo.act_lines a WHERE a.position_id=p.id)
        AND NOT EXISTS(SELECT 1 FROM dbo.procurement q WHERE q.position_id=p.id)
        AND NOT EXISTS(SELECT 1 FROM dbo.movements m WHERE m.position_id=p.id)
        AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines s WHERE s.position_id=p.id)
        """;

    private const string NewPositionDefaultsSql = """
        AND DATALENGTH(p.num)=0 AND DATALENGTH(p.basis)=0
        AND DATALENGTH(p.note)=0 AND DATALENGTH(p.formulas)=0 AND DATALENGTH(p.extra_json)=0
        AND p.work_price IS NULL AND p.work_sell IS NULL AND p.work_cost IS NULL
        AND p.source_row IS NULL AND p.area_manual IS NULL
        AND DATALENGTH(p.cost_note)=0 AND DATALENGTH(p.cost_color)=0
        """;

    internal long ReadCreatedId(SqlConnection conn,SqlTransaction tx,CancellationToken token=default) =>
        ReadCreatedId(conn,tx,new SqlWriteGeneratedIds.RequestIdentity(Intent),token,requireProtected:original.RequiresProtectedIdentity);

    private long ReadCreatedId(SqlConnection conn,SqlTransaction tx,SqlWriteGeneratedIds.RequestIdentity source,CancellationToken token=default,
        bool lockForRemoval=false,bool requireProtected=false,byte[]? emitted=null)
    {
        if(batch is not null) return ReadBatchCreated(conn,tx,source,emitted,lockForRemoval,token).Ids[0];
        var readProtected=requireProtected || emitted is not null;
        // The inverse must pin the verified physical row until DELETE; an
        // uncommitted item edit isn't covered just by the section's address.
        using var cmd=new SqlCommand($"""
            WITH raw_marker AS (
                SELECT TOP(2) l.id,l.entity_id FROM dbo.change_log l
                WHERE l.contract_id=@contract AND l.object_id=@object AND l.entity=N'position' AND l.action=N'create'
                  AND RIGHT(l.details,LEN(@marker)) COLLATE Latin1_General_100_BIN2=@marker
                ORDER BY l.id
            ), exact_marker AS (
                SELECT id,entity_id,COUNT_BIG(*) OVER() AS witnesses FROM raw_marker
            )
            SELECT TOP(2) p.id,l.witnesses FROM exact_marker l
            JOIN dbo.positions p {(lockForRemoval ? "WITH (UPDLOCK,HOLDLOCK)" : "")}
              ON p.id=l.entity_id AND p.system_id=@system
            WHERE
            """ + " " + (clipboard is not null ? ClipboardPositionMatchesSql : catalog is null ? BlankPositionMatchesSql : CatalogPositionMatchesSql) + "\n" + """
              AND NOT EXISTS(SELECT 1 FROM dbo.change_log peer
                    WHERE peer.entity=N'position' AND peer.entity_id=p.id AND peer.id>l.id);
            """ + (readProtected?"\n"+SqlWriteGeneratedIds.ReadRequiredPayloadSql:""),conn,tx);
        cmd.Parameters.Add("@contract",SqlDbType.BigInt).Value=original.Identity.ContractId;
        cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=original.Identity.ObjectId;
        cmd.Parameters.Add("@system",SqlDbType.BigInt).Value=original.SystemId;
        cmd.Parameters.Add("@parent",SqlDbType.BigInt).Value=(object?)parentPositionId??DBNull.Value;
        cmd.Parameters.Add("@order",SqlDbType.Int).Value=insertionOrder;
        cmd.Parameters.Add("@marker",SqlDbType.NVarChar,64).Value=SqlActLifecycleCommand.CreationMarker(source.OperationId);
        if(catalog is not null) BindCatalogInsert(cmd,catalog);
        if(clipboard is not null) BindClipboardRoot(cmd,clipboard);
        if(readProtected) SqlWriteGeneratedIds.BindPayloadRead(cmd,source,SqlWriteGeneratedIds.PayloadBytes(1));
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        long id;
        using(var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(cmd,token))
        {
            if(!reader.Read()) throw new SqlWriteDependencyException("Missing exact created position ID.");
            id=SqlInteger.ReadInt64(reader,0);
            if(id is <=0 or >int.MaxValue || SqlInteger.ReadInt64(reader,1)!=1 || reader.Read())
                throw new InvalidDataException("Ambiguous position insertion ID.");
            if(readProtected)
            {
                if(!reader.NextResult()) throw new InvalidDataException("Missing protected root creation result.");
                VerifyProtectedCreatedId(source,SqlWriteGeneratedIds.DecodePayloadRow(reader,SqlWriteGeneratedIds.PayloadBytes(1)),emitted,id);
            }
            if(reader.NextResult()) throw new InvalidDataException("Ambiguous position insertion ID.");
        }
        RequireInsertedTree(conn,tx,id,token);
        return id;
    }

    internal long VerifyProtectedCreatedId(SqlWriteGeneratedIds.RequestIdentity source,byte[]? payload,byte[]? emitted,long id)
    {
        if(id is <=0 or >int.MaxValue || payload is null || emitted is not null && !emitted.AsSpan().SequenceEqual(payload) ||
            (batch is null ? SqlWriteGeneratedIds.Decode(payload,source,FixtureNonce,1) : DecodeClipboardBatchIdentity(payload,source).Ids)[0]!=id)
            throw new InvalidDataException("Root creation marker differs from its protected operation ID.");
        return id;
    }

    internal SqlRootPositionInsertCommand CreateUndo(Guid owner,SqlWriteExecutionResult result,Guid operation,long createdId)
    {
        if(CreatesFirstSection)
            throw new ArgumentException("Для первого раздела требуется точный идентификатор раздела и позиций.");
        if(reverse is { Delete:true } || createdId<=0 || operation==Intent.OperationId)
            throw new ArgumentException("Expected a confirmed new own root and a fresh operation.");
        var receipt=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
        var identity=new SqlWriteGeneratedIds.RequestIdentity(Intent);
        // Direct ACK carries the generated ID. A journal-only ACK omits the
        // separate payload; native recovery and the locked inverse recheck it.
        if(receipt.GeneratedIdentity is { } payload)
            VerifyProtectedCreatedId(identity,payload,null,createdId);
        return new(FixtureNonce,original,operation,owner,new(identity,createdId,Delete:true),afterId,parentPositionId,catalog,clipboard,batch) { SectionStep=SectionStep };
    }

    internal SqlRootPositionInsertCommand CreateUndo(Guid owner,SqlWriteExecutionResult result,Guid operation,
        FirstSectionIds created)
    {
        if(!CreatesFirstSection || reverse is { Delete:true } || created.SectionId<=0 ||
            created.PositionIds is null || created.PositionIds.Count!=FirstSectionCount ||
            created.PositionIds.Any(id=>id<=0) || operation==Intent.OperationId)
            throw new ArgumentException("Ожидалась подтверждённая первая вставка и новая операция отмены.");
        var receipt=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
        var identity=new SqlWriteGeneratedIds.RequestIdentity(Intent);
        if(receipt.GeneratedIdentity is { } payload)
            VerifyProtectedFirstSectionIds(identity,payload,null,created);
        return new(FixtureNonce,original,operation,owner,
            new(identity,created.PositionIds[0],Delete:true,created.SectionId,created.PositionIds.ToArray()),
            afterId,parentPositionId,null,clipboard,batch,firstSectionCatalog:firstSectionCatalog);
    }

    internal SqlRootPositionInsertCommand CreateRedo(Guid owner,SqlWriteExecutionResult result,Guid operation)
    {
        if(CreatesFirstSection)
        {
            if(reverse is not { Delete:true } firstRemoval || operation==Intent.OperationId ||
                operation==firstRemoval.ConfirmedOperation)
                throw new ArgumentException("Ожидалась подтверждённая отмена первого раздела и новая операция повтора.");
            var receipt=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
            if (batch is not null && receipt.GeneratedIdentity is { } emitted)
                VerifyProtectedFirstSectionIds(new(Intent),emitted,null,new(firstRemoval.SectionId!.Value,firstRemoval.PositionIds!));
            return new(FixtureNonce,original,operation,owner,
                new(new SqlWriteGeneratedIds.RequestIdentity(Intent),firstRemoval.PositionIds![0],Delete:false,
                    firstRemoval.SectionId,firstRemoval.PositionIds),
                afterId,parentPositionId,null,clipboard,batch,firstSectionCatalog:firstSectionCatalog);
        }
        if(reverse is not { Delete:true } removal || operation==Intent.OperationId ||
            operation==removal.ConfirmedOperation)
            throw new ArgumentException("Expected a confirmed own root removal and a fresh operation.");
        _=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
        return new(FixtureNonce,original,operation,owner,new(new SqlWriteGeneratedIds.RequestIdentity(Intent),removal.PositionId,Delete:false),afterId,parentPositionId,catalog,clipboard,batch) { SectionStep=SectionStep };
    }

    private SqlWriteReceipt RemoveExactOwnRoot(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent,Reverse removal,bool record)
    {
        if(ReadCreatedId(conn,tx,removal.ConfirmedIdentity,lockForRemoval:true,
            requireProtected:original.RequiresProtectedIdentity)!=removal.PositionId)
            throw new SqlWriteDependencyException("The own created root was replaced.");
        SqlKpCopyUndoSql.RequireSemanticDeletionEdges(conn,tx,original.Identity.ContractId,[removal.PositionId],[],
            allowOwnedAreaOrigins:false,requireSchema:true,token:default);
        using var cmd=new SqlCommand("""
            SET NOCOUNT ON;
            IF EXISTS (SELECT 1 FROM dbo.positions WITH (UPDLOCK,HOLDLOCK) WHERE parent_id=@id OR stage_src=@id)
              OR EXISTS (SELECT 1 FROM dbo.act_lines WITH (UPDLOCK,HOLDLOCK) WHERE position_id=@id)
              OR EXISTS (SELECT 1 FROM dbo.procurement WITH (UPDLOCK,HOLDLOCK) WHERE position_id=@id)
              OR EXISTS (SELECT 1 FROM dbo.movements WITH (UPDLOCK,HOLDLOCK) WHERE position_id=@id)
              OR EXISTS (SELECT 1 FROM dbo.shipment_lines WITH (UPDLOCK,HOLDLOCK) WHERE position_id=@id)
              THROW 51007,'Own root has acquired dependent rows',1;
            DELETE p FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
            WHERE p.id=@id AND p.system_id=@system AND sy.contract_id=@contract
              AND (p.parent_id=@parent OR (p.parent_id IS NULL AND @parent IS NULL));
            IF @@ROWCOUNT<>1 THROW 51007,'Own root removal CAS incomplete',1;
            INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id)
              VALUES(@time,@user,N'position',@id,N'delete',@marker,@contract,@object);
            IF @@ROWCOUNT<>1 THROW 51007,'Own root removal audit missing',1;
            """,conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=removal.PositionId;
        cmd.Parameters.Add("@system",SqlDbType.BigInt).Value=original.SystemId;
        cmd.Parameters.Add("@parent",SqlDbType.BigInt).Value=(object?)parentPositionId??DBNull.Value;
        cmd.Parameters.Add("@contract",SqlDbType.BigInt).Value=original.Identity.ContractId;
        cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=original.Identity.ObjectId;
        cmd.Parameters.Add("@time",SqlDbType.DateTime2).Value=DateTime.Now;
        cmd.Parameters.Add("@user",SqlDbType.NVarChar,64).Value=Environment.UserName;
        cmd.Parameters.Add("@marker",SqlDbType.NVarChar,64).Value=SqlActLifecycleCommand.CreationMarker(intent.OperationId);
        cmd.ExecuteNonQuery();
        ApplyExactOrders(conn,tx,intent);
        var receipt=ExactReceipt(intent);
        if(record) SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        if(ReadRemovedId(conn,tx,intent.OperationId)!=removal.PositionId)
            throw new InvalidDataException("Removed root did not match its own native receipt.");
        SqlKpCopyUndoSql.RequireSemanticDeletionEdges(conn,tx,original.Identity.ContractId,[removal.PositionId],[],
            allowOwnedAreaOrigins:false,requireSchema:true,token:default);
        return receipt;
    }

    internal long ReadRemovedId(SqlConnection conn,SqlTransaction tx,CancellationToken token=default,byte[]? emitted=null)
    {
        if(reverse is not { Delete:true } removal) throw new InvalidOperationException("Not a root removal receipt.");
        var id=batch is not null ? ReadBatchRemoved(conn,tx,new(Intent),token,emitted).Ids[0] : ReadRemovedId(conn,tx,Intent.OperationId,token);
        // Recovery must prove the same physical ID as the immutable removal
        // intent, not just an absent row named by a surviving audit marker.
        if(id!=removal.PositionId)
            throw new SqlWriteDependencyException("Removed position identity differs from the confirmed intent.");
        return id;
    }

    private long ReadRemovedId(SqlConnection conn,SqlTransaction tx,Guid operation,CancellationToken token=default)
    {
        if(!SameOriginal(Read(conn,tx,original.Identity.ContractId,original.SystemId,expectEmpty:false,token:token),original))
            throw new SqlWriteDependencyException("The root owner changed after removal.");
        using var cmd=new SqlCommand("""
            WITH raw_marker AS (
                SELECT TOP(2) l.entity_id FROM dbo.change_log l
                WHERE l.contract_id=@contract AND l.object_id=@object AND l.entity=N'position' AND l.action=N'delete'
                  AND RIGHT(l.details,LEN(@marker)) COLLATE Latin1_General_100_BIN2=@marker
                ORDER BY l.id
            ), exact_marker AS (
                SELECT entity_id,COUNT_BIG(*) OVER() AS witnesses FROM raw_marker
            )
            SELECT l.entity_id,l.witnesses FROM exact_marker l
            WHERE NOT EXISTS(SELECT 1 FROM dbo.positions p WHERE p.id=l.entity_id OR p.parent_id=l.entity_id OR p.stage_src=l.entity_id)
              AND NOT EXISTS(SELECT 1 FROM dbo.act_lines a WHERE a.position_id=l.entity_id)
              AND NOT EXISTS(SELECT 1 FROM dbo.procurement q WHERE q.position_id=l.entity_id)
              AND NOT EXISTS(SELECT 1 FROM dbo.movements m WHERE m.position_id=l.entity_id)
              AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines s WHERE s.position_id=l.entity_id);
            """,conn,tx);
        cmd.Parameters.Add("@contract",SqlDbType.BigInt).Value=original.Identity.ContractId;
        cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=original.Identity.ObjectId;
        cmd.Parameters.Add("@marker",SqlDbType.NVarChar,64).Value=SqlActLifecycleCommand.CreationMarker(operation);
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(cmd,token);
        if(!reader.Read()) throw new SqlWriteDependencyException("Missing exact removed root ID.");
        var id=SqlInteger.ReadInt64(reader,0);
        if(id<=0 || SqlInteger.ReadInt64(reader,1)!=1 || reader.Read() || reader.NextResult()) throw new InvalidDataException("Ambiguous removed root ID.");
        return id;
    }
    internal bool RemovesRoot => reverse is { Delete:true };
    internal long? RetiredBlank => RemovesRoot && IsPlainAppend ? reverse!.PositionId : null;
    private bool SectionStep { get; init; }
    internal bool IsPlainAppend => SectionStep && !CreatesFirstSection && original.RequiresProtectedIdentity &&
        afterId is null && parentPositionId is null && catalog is null && clipboard is null && batch is null;
    internal long? ReplacesBlank => IsPlainAppend && reverse is { Delete:false } redo ? redo.PositionId : null;

    // A replayed parent or an earlier sibling has a new physical key. Only
    // substitute proven IDs, retaining the exact original order and all fields.
    internal SqlRootPositionInsertCommand? RemapBlankRedo(Guid session,SqlWriteExecutionResult result,
        IReadOnlyDictionary<long,long> systems,IReadOnlyDictionary<long,long> positions,
        IReadOnlyDictionary<long,Original>? displayed)
    {
        if (!IsPlainAppend || reverse is not { Delete:true } removal) return null;
        long SystemKey(long id)=>systems.GetValueOrDefault(id,id);
        var expected=original with
        {
            SystemId=SystemKey(original.SystemId),
            ParentSystemId=original.ParentSystemId is long p ? SystemKey(p) : null,
            Members=Members(original).Select(m=>m with { Id=positions.GetValueOrDefault(m.Id,m.Id),
                ParentId=m.ParentId is long parent ? positions.GetValueOrDefault(parent,parent) : null }).ToArray()
        };
        if (SameOriginal(original,expected)) return null;
        if (displayed?.GetValueOrDefault(expected.SystemId) is not {} actual || !SameOriginal(actual,expected))
            throw new SqlWriteDependencyException("Перед повтором изменились позиции или раздел.");
        SqlWriteReceipt.RequireConfirmed(session,Intent,result);
        // Apply rechecks the exact removal marker, retired ID, absence of
        // incoming references and complete remapped membership under locks.
        return new(FixtureNonce,expected,Guid.NewGuid(),session,new(new(Intent),removal.PositionId,Delete:false)) { SectionStep=true };
    }

    internal static Task<Original> CaptureForDisplayedAsync(string cs,string nonce,long contract,long system,
        SqlWriteFeedCursor displayed,CancellationToken token=default) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:displayed);
            // The common checkpoint checks complete continuity from the
            // displayed feed. A commit to another document isn't a conflict;
            // this command still rereads the exact empty section below.
            if(!checkpoint.Cursor.IsCompletedContinuationOf(displayed) || !checkpoint.EnabledKinds.Contains(FixtureKind))
                throw new SqlWriteDependencyException("The displayed empty section or its writer admission changed.");
            return Read(conn,tx,contract,system,expectEmpty:true,token:ct);
        },token);

    internal async Task<long> ResolveConfirmedNativeIdAsync(string cs,Guid owner,SqlWriteExecutionResult result,
        SqlWriteFeedCursor displayed,CancellationToken token=default)
    {
        if(CreatesFirstSection)
        {
            var ids=await ResolveConfirmedFirstSectionAsync(cs,owner,result,displayed,token);
            return RemovesRoot?ids.SectionId:ids.PositionIds[0];
        }
        var receipt=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
        return await SqlFeedSnapshot.RunOwnedSchema32Async(cs,FixtureNonce,(conn,tx,ct)=>
        {
            var current=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,displayed);
            if(current.ProtocolEpoch!=Intent.ProtocolEpoch)
                throw new SqlWriteDependencyException("The historical root journal generation changed.");
            return RemovesRoot?ReadRemovedId(conn,tx,ct,receipt.GeneratedIdentity):ReadCreatedId(conn,tx,new SqlWriteGeneratedIds.RequestIdentity(Intent),ct,
                requireProtected:original.RequiresProtectedIdentity,emitted:receipt.GeneratedIdentity);
        },token);
    }

    internal IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> ReadReceiptValues(
        SqlConnection conn,SqlTransaction tx,CancellationToken token,out long positionId)
    {
        if(CreatesFirstSection)
        {
            var ids=RemovesRoot
                ? ReadRemovedFirstSection(conn,tx,new SqlWriteGeneratedIds.RequestIdentity(Intent),
                    reverse?.SectionId,reverse?.PositionIds,token)
                : ReadCreatedFirstSection(conn,tx,new SqlWriteGeneratedIds.RequestIdentity(Intent),
                    requireProtected:original.RequiresProtectedIdentity,emitted:null,lockForRemoval:false,token);
            positionId=ids.PositionIds.Count>0?ids.PositionIds[0]:0;
            return Intent.Changes.ToDictionary(change=>change.Target,change=>change.Desired);
        }
        positionId=RemovesRoot?ReadRemovedId(conn,tx,token):ReadCreatedId(conn,tx,token);
        // The native row, complete membership and all changed orders were proved above.
        return Intent.Changes.ToDictionary(change=>change.Target,change=>change.Desired);
    }

}
