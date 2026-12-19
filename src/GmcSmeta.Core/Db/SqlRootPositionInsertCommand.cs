using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// One blank position/component in an existing section of an independent draft.
// Reuses the existing insertion core and exact own creation/removal history.
internal sealed partial class SqlRootPositionInsertCommand : ISqlWriteAdapter
{
    // Keep the existing reviewed kind/creation target, including component creation.
    internal const string FixtureKind = "fixture32_root_position_insert";
    // FirstSection: the displayed empty document has no systems; SystemId is
    // 0 (never a fabricated native ID) and the generated section is proved by receipt.
    internal sealed record Original(SqlSectionIdentity Identity,long SystemId,string Name,string ContractName,
        SqlWriteValue Smr,SqlWriteValue Transport,SqlWriteValue Pnr,long? ParentSystemId=null,
        IReadOnlyList<SqlSectionOrderOriginal.Entry>? Members=null,bool RequiresProtectedIdentity=false,
        bool FirstSection=false);
    private bool CreatingFirstSection => original.FirstSection;
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;
    private readonly Original original;
    private readonly SqlWriteScopePlan scope;
    private readonly Reverse? reverse;
    private readonly long? afterId,parentPositionId;
    private readonly int insertionOrder;
    private sealed record Reverse(SqlWriteGeneratedIds.RequestIdentity ConfirmedIdentity,long PositionId,bool Delete,
        long SystemId=0)
    {
        internal Guid ConfirmedOperation => ConfirmedIdentity.OperationId;
    }

    private SqlRootPositionInsertCommand(string nonce,Original original,Guid operation,Guid session,Reverse? reverse=null,
        long? afterId=null,long? parentPositionId=null)
    {
        FixtureNonce=nonce; this.original=original; this.reverse=reverse;
        this.afterId=afterId; this.parentPositionId=parentPositionId;
        var members=Members(original);
        SqlSectionOrderOriginal.RequireTree(members,SqlPositionOrderOriginal.MaxPositions,minEntries:0);
        var plan=SqlServerDatabase.PlanAddPosition(members.OrderBy(e=>e.Order).ThenBy(e=>e.Id)
            .Select(e=>(e.Id,e.ParentId,e.Order,e.Outside==true)).ToList(),afterId,parentPositionId);
        if(plan.Error is not null) throw new SqlWriteDependencyException(plan.Error);
        insertionOrder=plan.Order;
        var first=original.FirstSection;
        // An empty document has no system address; the same reviewed operation
        // is anchored on the owned contract, like SqlSectionCreateCommand.
        var target=first
            ? new SqlWriteTarget(SqlWriteEntity.Contract,original.Identity.ContractId,"root_position_creation")
            : new SqlWriteTarget(SqlWriteEntity.System,original.SystemId,"root_position_creation");
        var change=reverse is { Delete:true }
            ? new SqlWriteChange(target,SqlWriteValue.From(reverse.ConfirmedOperation.ToString("N")),SqlWriteValue.From(null))
            : new SqlWriteChange(target,SqlWriteValue.From(null),SqlWriteValue.From(operation.ToString("N")));
        // First-section evidence is contract-anchored: the synthetic
        // SystemId is 0 and must never become a SqlWriteTarget id.
        var rootEntity=first?SqlWriteEntity.Contract:SqlWriteEntity.System;
        var rootId=first?original.Identity.ContractId:original.SystemId;
        SqlWriteTarget RootTarget(string field)=>new(rootEntity,rootId,field);
        var reverseEvidence=reverse is null ? Array.Empty<SqlWriteExpectation>() : new[] {
            new SqlWriteExpectation(RootTarget("root_history_operation"),
                SqlWriteValue.From(reverse.ConfirmedOperation.ToString("N"))),
            new SqlWriteExpectation(RootTarget("root_history_position"),
                SqlWriteValue.From(reverse.PositionId))
        };
        // Preserve the historical fixture's exact intent bytes. The explicitly
        // installed protected slot is a capability of the displayed snapshot.
        IEnumerable<SqlWriteExpectation> protectedEvidence=original.RequiresProtectedIdentity
            ? [new SqlWriteExpectation(RootTarget("root_protected_identity"),SqlWriteValue.From(true))] : [];
        if(original.RequiresProtectedIdentity && reverse is { Delete:true } own)
            protectedEvidence=protectedEvidence.Append(new SqlWriteExpectation(RootTarget("root_history_fingerprint"),
                SqlWriteValue.From(own.ConfirmedIdentity.RequestFingerprint)));
        var orderChanges=members.Where(e=>e.Order>=insertionOrder).Select(e=>new SqlWriteChange(new(SqlWriteEntity.Position,e.Id,"order"),
            SqlWriteValue.From(reverse is { Delete:true }?ShiftedOrder(e):e.Order),
            SqlWriteValue.From(reverse is { Delete:true }?e.Order:ShiftedOrder(e))));
        var systemEvidence=first
            ? [new(new(SqlWriteEntity.Contract,original.Identity.ContractId,"root_first_section"),SqlWriteValue.From(true))]
            : new SqlWriteExpectation[] {
                new(new(SqlWriteEntity.System,original.SystemId,"contract_id"),SqlWriteValue.From(original.Identity.ContractId)),
                new(new(SqlWriteEntity.System,original.SystemId,"parent_id"),SqlWriteValue.From(original.ParentSystemId)),
                new(new(SqlWriteEntity.System,original.SystemId,"stage_sys_src"),SqlWriteValue.From(null)),
                new(new(SqlWriteEntity.System,original.SystemId,"name"),SqlWriteValue.From(original.Name))
            };
        var baseDependencies=original.Identity.Dependencies().Concat(new SqlWriteExpectation[] {
            new(new(SqlWriteEntity.Contract,original.Identity.ContractId,"name"),SqlWriteValue.From(original.ContractName)),
            new(new(SqlWriteEntity.Contract,original.Identity.ContractId,"smr_amount"),original.Smr),
            new(new(SqlWriteEntity.Contract,original.Identity.ContractId,"transport_amount"),original.Transport),
            new(new(SqlWriteEntity.Contract,original.Identity.ContractId,"pnr_amount"),original.Pnr)
        }).Concat(systemEvidence).Concat(reverseEvidence).Concat(protectedEvidence);
        // A first-section root has no anchor/parent inside the empty
        // document, so those system fields are not part of the intent.
        var creationAnchor=first ? Array.Empty<SqlWriteExpectation>() : new SqlWriteExpectation[] {
            new(new(SqlWriteEntity.System,original.SystemId,"root_creation_after"),SqlWriteValue.From(afterId)),
            new(new(SqlWriteEntity.System,original.SystemId,"root_creation_parent"),SqlWriteValue.From(parentPositionId))
        };
        var memberExpectations=members.SelectMany(e=>new SqlWriteExpectation[] {
            new(new(SqlWriteEntity.Position,e.Id,"system_id"),SqlWriteValue.From(original.SystemId)),
            new(new(SqlWriteEntity.Position,e.Id,"parent_id"),SqlWriteValue.From(e.ParentId)),
            new(new(SqlWriteEntity.Position,e.Id,"stage_src"),SqlWriteValue.From(e.StageSource)),
            new(new(SqlWriteEntity.Position,e.Id,"out_of_kp"),SqlWriteValue.From(e.Outside)),
            new(new(SqlWriteEntity.Position,e.Id,"order"),SqlWriteValue.From(reverse is { Delete:true }?ShiftedOrder(e):e.Order)) });
        Intent=new(operation,session,FixtureKind,new[] { change }.Concat(orderChanges),
            baseDependencies.Concat(creationAnchor).Concat(memberExpectations),
            protocolEpoch:original.Identity.ProtocolEpoch);
        var contractScope=new SqlWriteScopeRequest(
            new SqlWriteScopeKey(SqlWriteEntity.Contract,original.Identity.ContractId,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive);
        // The generated section does not exist yet; the contract aggregate
        // fence serializes the empty-document decision and section creation.
        scope=new(original.Identity.IdentityScopes().Concat(first
            ? new[] { contractScope }
            : new[] { contractScope,
                new(new(SqlWriteEntity.System,original.SystemId,SqlWriteScopeRole.Structure),SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.System,original.SystemId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared) }));
    }

    internal static Task<Original> CaptureOwnedSchema32Async(string cs,string nonce,long contract,long system,
        CancellationToken token=default) => SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>Read(conn,tx,contract,system,expectEmpty:true,token:ct),token);

    // The displayed empty estimate has no section; nothing is captured except
    // the exact owned contract identity and its empty-system proof.
    internal static Task<Original> CaptureFirstSectionAsync(string cs,string nonce,long contract,
        CancellationToken token=default) => SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>ReadFirstSection(conn,tx,contract,token:ct),token);

    internal static SqlRootPositionInsertCommand CreateOwnedSchema32(string nonce,Original original,
        Guid operation,Guid session,long? afterId=null,long? parentPositionId=null)
    {
        ArgumentNullException.ThrowIfNull(original);
        var members=Members(original);
        if(!Guid.TryParseExact(nonce,"N",out _) || !Admitted(original.Identity) || !FirstSectionShape(original) ||
            members.Count>=SqlPositionOrderOriginal.MaxPositions || members.Any(e=>e.StageSource is not null) ||
            original.FirstSection && (afterId is not null || parentPositionId is not null || original.ParentSystemId is not null))
            throw new SqlWriteDependencyException("Exact owned blank root insertion required.");
        return new(nonce,original,operation,session,afterId:afterId,parentPositionId:parentPositionId);
    }

    private static bool FirstSectionShape(Original original) => original.FirstSection
        ? original.SystemId==0 && original.Members is null or { Count:0 }
        : original.SystemId>0;

    private static bool Admitted(SqlSectionIdentity i) => i.Schema32Fixture && !i.Locked && i.Kind=="kp" &&
        i.StageOf is null && i.AgreementId is null && i.BaseContractId is null && i.Form.Length==0;

    private static Original Read(SqlConnection conn,SqlTransaction tx,long contract,long system,bool expectEmpty,
        CancellationToken token=default)
    {
        var sections=ReadSections(conn,tx,contract,system,expectEmpty,token);
        return sections.TryGetValue(system,out var original) && sections.Count==1 ? original :
            throw new SqlWriteDependencyException("The selected insertion section changed.");
    }

    // The empty document has no section image; one owned read proves the
    // contract identity, its protected capability and exactly zero systems.
    internal static Original ReadFirstSection(SqlConnection conn,SqlTransaction tx,long contract,
        CancellationToken token=default)
    {
        var sections=ReadSections(conn,tx,contract,null,true,token);
        if(sections.Count!=0) throw new SqlWriteDependencyException("The document already has a section.");
        return ReadEmptyOwner(conn,tx,contract,token);
    }

    private static Original ReadEmptyOwner(SqlConnection conn,SqlTransaction tx,long contract,
        CancellationToken token)
    {
        using var cmd=new SqlCommand(SqlSectionOrderOriginal.OwnedIdentitySql+"\n"+
            SqlWriteGeneratedIds.FixtureColumnProbeSql+"\n"+"""
            SELECT name,smr_amount,transport_amount,pnr_amount FROM dbo.contracts WHERE id=@id;
            SELECT COUNT_BIG(*) FROM dbo.systems WITH (HOLDLOCK) WHERE contract_id=@id;
            """,conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=contract;
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(cmd,token);
        var owner=SqlSectionIdentity.ReadOwned(reader,contract,token);
        if(!Admitted(owner) || !reader.NextResult() || reader.FieldCount!=1 ||
            reader.GetFieldType(0)!=typeof(int) || !reader.Read())
            throw new SqlWriteDependencyException("The section is no longer in an independent draft.");
        var requiresProtectedIdentity=SqlWriteGeneratedIds.DecodeFixtureColumnState(reader.GetValue(0));
        if(reader.Read() || !reader.NextResult() || !reader.Read())
            throw new InvalidDataException("Missing exact root owner or protected identity capability.");
        SqlWriteValue Field(int index)=>SqlWriteValue.From(reader.IsDBNull(index)?null:reader.GetValue(index));
        var contractName=reader.GetString(0);
        var smr=Field(1); var transport=Field(2); var pnr=Field(3);
        if(reader.Read() || !reader.NextResult() || !reader.Read() || reader.IsDBNull(0) ||
            SqlInteger.ReadInt64(reader,0)!=0 || reader.Read() || reader.NextResult())
            throw new SqlWriteDependencyException("The empty document changed.");
        return new(owner,0,"",contractName,smr,transport,pnr,RequiresProtectedIdentity:requiresProtectedIdentity,
            FirstSection:true);
    }

    // The empty estimate after its own undo: exactly the generated section
    // without the removed root position, matching the forward receipt.
    private static Original ReadFirstSectionAfterRemoval(SqlConnection conn,SqlTransaction tx,long contract,
        long system,CancellationToken token)
    {
        if(ReadSections(conn,tx,contract,null,true,token).Count!=1)
            throw new SqlWriteDependencyException("The first section was changed after removal.");
        var current=ReadSections(conn,tx,contract,system,false,token);
        return current.TryGetValue(system,out var image) && current.Count==1 && Members(image).Count==0 &&
            image.ParentSystemId is null && image.Name==SqlServerDatabase.FirstSectionName
            ? image with { FirstSection=true } :
            throw new SqlWriteDependencyException("The first section was changed after removal.");
    }

    // Post-insert image of the generated section: the first operation's own
    // receipt system, no siblings and exactly the inserted root.
    private Original ReadAfterFirstInsert(SqlConnection conn,SqlTransaction tx,long system,CancellationToken token)
    {
        var sections=ReadSections(conn,tx,original.Identity.ContractId,system,false,token);
        if(sections.Count!=1 || !sections.TryGetValue(system,out var image) || image.ParentSystemId is not null ||
            image.Name!=SqlServerDatabase.FirstSectionName)
            throw new SqlWriteDependencyException("The generated first section changed.");
        return image with { FirstSection=true };
    }

    private static IReadOnlyDictionary<long,Original> ReadSections(SqlConnection conn,SqlTransaction tx,
        long contract,long? system,bool expectEmpty,CancellationToken token)
    {
        SqlTotalsArticleOriginal.RequireReadTransaction(conn,tx,contract,token);
        // Select the fixed query shape instead of optional-parameter OR predicates.
        var sectionFilter=system is null?"":"AND sy.id=@system";
        var emptyFilter=expectEmpty?"AND NOT EXISTS(SELECT 1 FROM dbo.positions p WHERE p.system_id=sy.id)":"";
        using var cmd=new SqlCommand(SqlSectionOrderOriginal.OwnedIdentitySql+"\n"+SqlWriteGeneratedIds.FixtureColumnProbeSql+"\n"+$"""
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
            """ + (system is null?"":MemberReadSql),conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=contract;
        if(system is long selectedSystem) cmd.Parameters.Add("@system",SqlDbType.BigInt).Value=selectedSystem;
        cmd.Parameters.Add("@limit",SqlDbType.Int).Value=SqlSectionOrderOriginal.MaxSections+1;
        if(system is not null) cmd.Parameters.Add("@membersLimit",SqlDbType.Int).Value=SqlPositionOrderOriginal.MaxPositions+1;
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(cmd,token);
        var owner=SqlSectionIdentity.ReadOwned(reader,contract,token);
        if(!Admitted(owner) || !reader.NextResult() || reader.FieldCount!=1 ||
            reader.GetFieldType(0)!=typeof(int) || !reader.Read())
            throw new SqlWriteDependencyException("The section is no longer in an independent draft.");
        var requiresProtectedIdentity=SqlWriteGeneratedIds.DecodeFixtureColumnState(reader.GetValue(0));
        if(reader.Read() || !reader.NextResult() || !reader.Read())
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
        if(system is not null)
        {
            if(!reader.NextResult()) throw new InvalidDataException("Position insertion membership is missing.");
            ReadMembers(reader,images,token);
        }
        if(reader.NextResult()) throw new InvalidDataException("Unexpected insertion section result.");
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
        if(reverse is { Delete:true } removal) return RemoveExactOwnRoot(conn,tx,intent,removal,record);
        // A redo of the first insertion reuses the surviving generated
        // section instead of requiring the empty document state.
        Original? currentOriginal=null;
        if(original.FirstSection && reverse is { } redoCandidate)
        {
            if(reverse.SystemId<=0) throw new SqlWriteDependencyException("The generated first section identity is missing.");
            currentOriginal=RequireOriginalAfterRemoval(conn,tx,reverse.SystemId,default);
        }
        if(!SameOriginal(RequireOriginal(conn,tx,currentOriginal),original))
            throw new SqlWriteDependencyException("The displayed section membership or native order changed.");
        if(reverse is { } redo && ReadRemovedId(conn,tx,redo.ConfirmedOperation,default,redo.SystemId)!=redo.PositionId)
            throw new SqlWriteDependencyException("The own removal witness changed.");
        // The same reviewed insertion core; a first-section command generates
        // the empty document's section in the caller's transaction. A redo
        // of a first insertion only inserts the root position into the
        // surviving generated section.
        var redoReverse=reverse;
        var item=SqlServerDatabase.ApplyAddPosition(conn,tx,original.Identity.ContractId,
            original.FirstSection ? (redoReverse is null ? 0 : redoReverse.SystemId) : original.SystemId,
            afterId,parentPositionId,original.FirstSection && redoReverse is null,intent.OperationId);
        if(item.Error is not null) throw new SqlWriteDependencyException(item.Error);
        var expectedSystem=original.FirstSection?item.SystemId:original.SystemId;
        if(item.SystemId<=0 || item.Order!=insertionOrder || item.PositionId is <=0 or >int.MaxValue)
            throw new InvalidDataException("Inserted root did not match its own native receipt.");
        var receipt=ExactReceipt(intent,original.RequiresProtectedIdentity
            ? SqlWriteGeneratedIds.Encode(intent,FixtureNonce,
                original.FirstSection?[item.SystemId,item.PositionId]:[item.PositionId]) : null);
        // The real executor verifies the same native graph after the journal
        // INSERT, before COMMIT. Direct rollback-only Apply still verifies it.
        if(record) SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        if(ReadCreatedId(conn,tx,new SqlWriteGeneratedIds.RequestIdentity(intent),expectedSystem,
                requireProtected:record && original.RequiresProtectedIdentity,
                emitted:record?receipt.GeneratedIdentity:null)!=item.PositionId)
            throw new InvalidDataException("Inserted root did not match its own native receipt.");
        return receipt;
    }

    private Original RequireOriginal(SqlConnection conn,SqlTransaction tx,Original? overrideCurrent=null)
    {
        if(overrideCurrent is not null) return overrideCurrent;
        return original.FirstSection
            ? ReadFirstSection(conn,tx,original.Identity.ContractId)
            : Read(conn,tx,original.Identity.ContractId,original.SystemId,expectEmpty:false);
    }

    private Original RequireOriginalAfterRemoval(SqlConnection conn,SqlTransaction tx,long system,
        CancellationToken token)=>original.FirstSection && system>0
        ? ReadFirstSectionAfterRemoval(conn,tx,original.Identity.ContractId,system,token)
        : Read(conn,tx,original.Identity.ContractId,system,expectEmpty:false,token);

    internal const string BlankPositionMatchesSql = """
        (p.parent_id=@parent OR (p.parent_id IS NULL AND @parent IS NULL))
        AND p.stage_src IS NULL AND p.catalog_item_id IS NULL
        AND p.[order]=@order AND p.out_of_kp=0 AND p.qty=1 AND p.price=0
        AND DATALENGTH(p.name)=0 AND DATALENGTH(p.num)=0 AND DATALENGTH(p.basis)=0
        AND p.unit COLLATE Latin1_General_100_BIN2=N'шт' AND DATALENGTH(p.unit)=DATALENGTH(N'шт')
        AND DATALENGTH(p.note)=0 AND DATALENGTH(p.formulas)=0 AND DATALENGTH(p.extra_json)=0
        AND p.purchase_price IS NULL AND p.work_price IS NULL AND p.work_sell IS NULL
        AND p.work_cost IS NULL AND p.source_row IS NULL AND p.area_manual IS NULL
        AND DATALENGTH(p.cost_note)=0 AND DATALENGTH(p.cost_color)=0
        -- A blank insertion owns exactly the new position and its audit.
        -- No dependent business row may be introduced by DML/audit triggers.
        AND NOT EXISTS(SELECT 1 FROM dbo.positions linked WHERE linked.parent_id=p.id OR linked.stage_src=p.id)
        AND NOT EXISTS(SELECT 1 FROM dbo.act_lines a WHERE a.position_id=p.id)
        AND NOT EXISTS(SELECT 1 FROM dbo.procurement q WHERE q.position_id=p.id)
        AND NOT EXISTS(SELECT 1 FROM dbo.movements m WHERE m.position_id=p.id)
        AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines s WHERE s.position_id=p.id)
        """;

    internal long ReadCreatedId(SqlConnection conn,SqlTransaction tx,CancellationToken token=default)
    {
        var source=new SqlWriteGeneratedIds.RequestIdentity(Intent);
        return original.FirstSection
            ? ReadCreatedId(conn,tx,source,ReadConfirmedSection(conn,tx,source,token),token,
                requireProtected:original.RequiresProtectedIdentity)
            : ReadCreatedId(conn,tx,source,original.SystemId,token,requireProtected:original.RequiresProtectedIdentity);
    }

    // Re-resolve the generated first section from the immutable receipt payload
    // and re-prove its native image; recovery never guesses a new system ID.
    private long ReadConfirmedSection(SqlConnection conn,SqlTransaction tx,SqlWriteGeneratedIds.RequestIdentity source,
        CancellationToken token)
    {
        var payload=SqlWriteGeneratedIds.ReadPayload(conn,tx,Intent,SqlWriteGeneratedIds.PayloadBytes(2),token);
        long system;
        if(payload is not null)
        {
            var ids=SqlWriteGeneratedIds.Decode(payload,source,FixtureNonce,2);
            if(ids.Length!=2 || ids[0]<=0 || ids[1]<=0)
                throw new InvalidDataException("Invalid first section generation payload.");
            system=ids[0];
        }
        else
        {
            if(original.RequiresProtectedIdentity)
                throw new SqlWriteDependencyException("Missing the confirmed first section ID.");
            // Unprotected recovery: the first-section command is the only
            // operation that can introduce the sole section of an otherwise
            // empty contract, so the exact sole section is the generated one.
            var sections=ReadSections(conn,tx,original.Identity.ContractId,null,false,token);
            if(sections.Count!=1 || !sections.TryGetValue(sections.Keys.First(),out var image) ||
                image.Name!=SqlServerDatabase.FirstSectionName || image.ParentSystemId is not null)
                throw new SqlWriteDependencyException("The generated first section changed.");
            system=sections.Keys.First();
        }
        if(ReadSections(conn,tx,original.Identity.ContractId,system,false,token) is not { Count:1 })
            throw new SqlWriteDependencyException("The generated first section changed.");
        return system;
    }

    // The removal/recovery path pins the generated section from the confirmed
    // intent; ordinary empty-section insertions use the original SystemId.
    private long ReadCreatedId(SqlConnection conn,SqlTransaction tx,SqlWriteGeneratedIds.RequestIdentity source,
        long system,CancellationToken token=default,bool lockForRemoval=false,bool requireProtected=false,byte[]? emitted=null)
    {
        var expectedSystem=system;
        var count=original.FirstSection?2:1;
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
            """ + " " + BlankPositionMatchesSql + "\n" + """
              AND NOT EXISTS(SELECT 1 FROM dbo.change_log peer
                    WHERE peer.entity=N'position' AND peer.entity_id=p.id AND peer.id>l.id);
            """ + (readProtected?"\n"+SqlWriteGeneratedIds.ReadPayloadSql:""),conn,tx);
        cmd.Parameters.Add("@contract",SqlDbType.BigInt).Value=original.Identity.ContractId;
        cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=original.Identity.ObjectId;
        cmd.Parameters.Add("@system",SqlDbType.BigInt).Value=expectedSystem;
        cmd.Parameters.Add("@parent",SqlDbType.BigInt).Value=(object?)parentPositionId??DBNull.Value;
        cmd.Parameters.Add("@order",SqlDbType.Int).Value=insertionOrder;
        cmd.Parameters.Add("@marker",SqlDbType.NVarChar,64).Value=SqlActLifecycleCommand.CreationMarker(source.OperationId);
        if(readProtected) SqlWriteGeneratedIds.BindPayloadRead(cmd,source,SqlWriteGeneratedIds.PayloadBytes(count));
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
                VerifyProtectedCreatedId(source,SqlWriteGeneratedIds.DecodePayloadRow(reader,SqlWriteGeneratedIds.PayloadBytes(count)),emitted,id);
            }
            if(reader.NextResult()) throw new InvalidDataException("Ambiguous position insertion ID.");
        }
        RequireInsertedTree(conn,tx,expectedSystem,id,token);
        return id;
    }

    internal long VerifyProtectedCreatedId(SqlWriteGeneratedIds.RequestIdentity source,byte[]? payload,byte[]? emitted,long id)
    {
        // A first-section receipt carries [section, position]; the position is
        // proved here and the section by the exact creation marker.
        if(id is <=0 or >int.MaxValue || payload is null ||
            emitted is not null && !emitted.AsSpan().SequenceEqual(payload))
            throw new InvalidDataException("Root creation marker differs from its protected operation ID.");
        var ids=SqlWriteGeneratedIds.Decode(payload,source,FixtureNonce,original.FirstSection?2:1);
        if(!(original.FirstSection ? ids.Length==2 && ids[0]>0 && ids[1]==id : ids[0]==id))
            throw new InvalidDataException("Root creation marker differs from its protected operation ID.");
        return id;
    }

    internal SqlRootPositionInsertCommand CreateUndo(Guid owner,SqlWriteExecutionResult result,Guid operation,
        long createdId,long? system=null)
    {
        if(reverse is { Delete:true } || createdId<=0 || operation==Intent.OperationId)
            throw new ArgumentException("Expected a confirmed new own root and a fresh operation.");
        var receipt=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
        var identity=new SqlWriteGeneratedIds.RequestIdentity(Intent);
        // Direct ACK carries the generated ID. A journal-only ACK omits the
        // separate payload; native recovery and the locked inverse recheck it.
        if(receipt.GeneratedIdentity is { } payload)
            VerifyProtectedCreatedId(identity,payload,null,createdId);
        // The first section identity comes from the confirmed payload; a
        // journal-only unprotected ACK resolves it from native readback.
        long systemId=original.SystemId;
        if(original.FirstSection)
        {
            if(system is not null && system<=0)
                throw new SqlWriteDependencyException("The first section identity is missing.");
            systemId = system ?? CreatedSection(receipt.GeneratedIdentity,identity,createdId);
        }
        return new(FixtureNonce,original,operation,owner,new(identity,createdId,Delete:true,systemId),afterId,parentPositionId);
    }

    // The generated section is read back from the confirmed payload, never
    // guessed: it must be the first id whose position is the created root.
    private long CreatedSection(byte[]? payload,SqlWriteGeneratedIds.RequestIdentity identity,long positionId)
    {
        if(payload is null) throw new SqlWriteDependencyException("Missing the confirmed first section ID.");
        var ids=SqlWriteGeneratedIds.Decode(payload,identity,FixtureNonce,2);
        if(ids[0]<=0 || ids[1]!=positionId)
            throw new InvalidDataException("Root creation marker differs from its protected operation ID.");
        return ids[0];
    }

    internal SqlRootPositionInsertCommand CreateRedo(Guid owner,SqlWriteExecutionResult result,Guid operation)
    {
        if(reverse is not { Delete:true } removal || operation==Intent.OperationId ||
            operation==removal.ConfirmedOperation)
            throw new ArgumentException("Expected a confirmed own root removal and a fresh operation.");
        _=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
        return new(FixtureNonce,original,operation,owner,new(new SqlWriteGeneratedIds.RequestIdentity(Intent),removal.PositionId,Delete:false,removal.SystemId),afterId,parentPositionId);
    }

    private SqlWriteReceipt RemoveExactOwnRoot(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent,Reverse removal,bool record)
    {
        if(ReadCreatedId(conn,tx,removal.ConfirmedIdentity,removal.SystemId,lockForRemoval:true,
            requireProtected:original.RequiresProtectedIdentity)!=removal.PositionId)
            throw new SqlWriteDependencyException("The own created root was replaced.");
        // The created root is the only row of the generated first section; a
        // foreign row or dependency blocks the removal instead of orphaning it.
        if(original.FirstSection) RequireEmptyOwnedSection(conn,tx,removal);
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
        cmd.Parameters.Add("@system",SqlDbType.BigInt).Value=removal.SystemId;
        cmd.Parameters.Add("@parent",SqlDbType.BigInt).Value=(object?)parentPositionId??DBNull.Value;
        cmd.Parameters.Add("@contract",SqlDbType.BigInt).Value=original.Identity.ContractId;
        cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=original.Identity.ObjectId;
        cmd.Parameters.Add("@time",SqlDbType.DateTime2).Value=DateTime.Now;
        cmd.Parameters.Add("@user",SqlDbType.NVarChar,64).Value=Environment.UserName;
        cmd.Parameters.Add("@marker",SqlDbType.NVarChar,64).Value=SqlActLifecycleCommand.CreationMarker(intent.OperationId);
        cmd.ExecuteNonQuery();
        RestoreOriginalOrders(conn,tx,intent);
        var receipt=ExactReceipt(intent);
        if(record) SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        if(ReadRemovedId(conn,tx,intent.OperationId,default,removal.SystemId)!=removal.PositionId)
            throw new InvalidDataException("Removed root did not match its own native receipt.");
        return receipt;
    }

    // Undo of the first insertion removes only the created position; the
    // auto-created empty first section stays, matching the legacy forward
    // section audit and keeping the document's system tree stable.
    private void RequireEmptyOwnedSection(SqlConnection conn,SqlTransaction tx,Reverse removal)
    {
        using var cmd=new SqlCommand("""
            IF (SELECT COUNT_BIG(*) FROM dbo.positions WITH (UPDLOCK,HOLDLOCK)
                  WHERE system_id=@system AND id<>@id)<>0
              OR (SELECT COUNT_BIG(*) FROM dbo.systems WITH (UPDLOCK,HOLDLOCK)
                  WHERE id=@system AND contract_id=@contract AND parent_id IS NULL AND stage_sys_src IS NULL)<>1
              OR EXISTS(SELECT 1 FROM dbo.systems WHERE parent_id=@system OR stage_sys_src=@system)
              THROW 51007,'Own first section acquired foreign rows',1;
            """,conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=removal.PositionId;
        cmd.Parameters.Add("@system",SqlDbType.BigInt).Value=removal.SystemId;
        cmd.Parameters.Add("@contract",SqlDbType.BigInt).Value=original.Identity.ContractId;
        cmd.ExecuteNonQuery();
    }

    internal long ReadRemovedId(SqlConnection conn,SqlTransaction tx,CancellationToken token=default)
    {
        if(reverse is not { Delete:true } removal) throw new InvalidOperationException("Not a root removal receipt.");
        var id=ReadRemovedId(conn,tx,Intent.OperationId,token);
        // Recovery must prove the same physical ID as the immutable removal
        // intent, not just an absent row named by a surviving audit marker.
        if(id!=removal.PositionId)
            throw new SqlWriteDependencyException("Removed position identity differs from the confirmed intent.");
        return id;
    }

    private long ReadRemovedId(SqlConnection conn,SqlTransaction tx,Guid operation,CancellationToken token=default,
        long system=0)
    {
        if(!SameOriginal(RequireOriginalAfterRemoval(conn,tx,system>0?system:reverse?.SystemId??original.SystemId,token),original))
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
    internal bool IsFirstSection => original.FirstSection;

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

    internal Task<long> ResolveConfirmedFirstSectionIdAsync(string cs,Guid owner,SqlWriteExecutionResult result,
        SqlWriteFeedCursor displayed,CancellationToken token=default)
    {
        if(!original.FirstSection) throw new SqlWriteDependencyException("Not a first-section command.");
        var receipt=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs,FixtureNonce,(conn,tx,ct)=>
        {
            var current=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,displayed);
            if(current.ProtocolEpoch!=Intent.ProtocolEpoch)
                throw new SqlWriteDependencyException("The historical root journal generation changed.");
            return ReadConfirmedSection(conn,tx,new SqlWriteGeneratedIds.RequestIdentity(Intent),ct);
        },token);
    }

    internal Task<long> ResolveConfirmedNativeIdAsync(string cs,Guid owner,SqlWriteExecutionResult result,
        SqlWriteFeedCursor displayed,CancellationToken token=default)
    {
        var receipt=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs,FixtureNonce,(conn,tx,ct)=>
        {
            var current=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,displayed);
            if(current.ProtocolEpoch!=Intent.ProtocolEpoch)
                throw new SqlWriteDependencyException("The historical root journal generation changed.");
            return RemovesRoot?ReadRemovedId(conn,tx,ct):ReadCreatedId(conn,tx,
                new SqlWriteGeneratedIds.RequestIdentity(Intent),
                original.FirstSection?ReadConfirmedSection(conn,tx,new SqlWriteGeneratedIds.RequestIdentity(Intent),ct):original.SystemId,
                ct,requireProtected:original.RequiresProtectedIdentity,emitted:receipt.GeneratedIdentity);
        },token);
    }

    internal IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> ReadReceiptValues(
        SqlConnection conn,SqlTransaction tx,CancellationToken token,out long positionId)
    {
        positionId=RemovesRoot?ReadRemovedId(conn,tx,token):ReadCreatedId(conn,tx,token);
        // The native row, complete membership and all changed orders were proved above.
        return Intent.Changes.ToDictionary(change=>change.Target,change=>change.Desired);
    }

}
