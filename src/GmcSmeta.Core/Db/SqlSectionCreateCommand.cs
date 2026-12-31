using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using Entry = GmcSmeta.Core.Db.SqlServerDatabase.SectionEntry;

namespace GmcSmeta.Core.Db;

// Both existing section creation actions use the same insertion kernel and protected receipt.
internal sealed class SqlSectionCreateCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_system_create";
    internal const string CreationField = "system_creation";
    internal sealed record DeletionDependent(long Id,bool Stage,bool Locked,bool ComputedRest=false,long? StageParentId=null);
    internal sealed record Original(SqlSectionIdentity Identity,
        SqlServerDatabase.SectionAuditTitleBasis Title, IReadOnlyList<Entry> Sections)
    {
        // Only the irreversible section-delete reader captures these actual
        // direct native dependents and the physical stages of retained DS. Creation and copy still require absence.
        internal IReadOnlyList<DeletionDependent> DeletionDependents { get; init; }=[];
    }
    // This witness stays on the read worker. Only its immutable Original is
    // published; neither a later Snapshot nor a writer may borrow these rows.
    internal sealed class SnapshotTree
    {
        private readonly SqlTransaction transaction;
        internal Original Tree { get; }
        private SnapshotTree(SqlTransaction tx, Original tree) => (transaction, Tree) = (tx, tree);
        internal static SnapshotTree Capture(SqlConnection conn, SqlTransaction tx, long contractId,
            SqlSectionIdentity owner, CancellationToken token)
        {
            SqlFeedSnapshot.RequireSnapshot(conn, tx);
            return new(tx, Read(conn, tx, contractId, token, owner));
        }
        internal IReadOnlyList<Entry>? RowsIn(SqlConnection conn, SqlTransaction tx, long contractId, long objectId) =>
            ReferenceEquals(transaction, tx) && ReferenceEquals(tx.Connection, conn) && tx.IsolationLevel == IsolationLevel.Snapshot &&
            Tree.Identity.ContractId == contractId && Tree.Identity.ObjectId == objectId ? Tree.Sections : null;
    }
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    internal long? CreatedParentId => plan.ParentId;
    internal long? FollowingSectionId => plan.InsertionIndex < plan.ExistingRows.Count ? plan.ExistingRows[plan.InsertionIndex].Id : null;
    public string Kind => FixtureKind;
    internal Original Before => original;
    internal long? Anchor { get; }
    internal string Name => name;
    internal long? ReplacesId { get; private init; }
    private readonly Original original;
    private readonly string name;
    private readonly SqlServerDatabase.SectionInsertionPlan plan;

    internal static bool Supports(SqlSectionIdentity owner) => owner is
        { Schema32Fixture: true, Locked: false, Kind: "kp", StageOf: null, AgreementId: null,
          BaseContractId: null, Form: "", AnnexNumber: "" };

    internal static bool SameSections(Original current,Original expected) =>
        current.Identity==expected.Identity && current.Title==expected.Title && current.Sections.SequenceEqual(expected.Sections) &&
        current.DeletionDependents.SequenceEqual(expected.DeletionDependents);

    internal SqlSectionCreateCommand(string nonce, Original baseline, Guid operation, Guid session,
        string name, long? anchor, bool subsection = false)
    {
        if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || !Supports(baseline.Identity) ||
            baseline.Sections.Count >= SqlSectionOrderOriginal.MaxSections)
            throw new SqlWriteDependencyException("Недоступен точный исходный снимок систем.");
        FixtureNonce = nonce;
        original = baseline with { Sections = Array.AsReadOnly(baseline.Sections.ToArray()) };
        this.name = name.Trim();
        if (this.name.Length is < 1 or > 255) throw new ArgumentException("Название системы: от 1 до 255 символов.");
        if (!SqlServerDatabase.TryPlanSectionInsertion(original.Sections, subsection, anchor, out var planned, out var error))
            throw new SqlWriteDependencyException(error);
        Anchor = anchor;
        plan = planned;
        var owner = original.Identity;
        var byId = original.Sections.ToDictionary(row => row.Id);
        var order = plan.ExistingRows.Select((row, i) => new SqlWriteChange(
            new(SqlWriteEntity.System, row.Id, "order"), SqlWriteValue.From(byId[row.Id].Order),
            SqlWriteValue.From(i + (i >= plan.InsertionIndex ? 1 : 0)))).Where(c => !c.Expected.Equals(c.Desired));
        SqlWriteExpectation Contract(string field, object? value) =>
            new(new(SqlWriteEntity.Contract, owner.ContractId, field), SqlWriteValue.From(value));
        Intent = new(operation, session, Kind, new[] {
            new SqlWriteChange(new(SqlWriteEntity.Contract, owner.ContractId, CreationField),
                SqlWriteValue.From(null), SqlWriteValue.From(operation.ToString("N")))
        }.Concat(order), owner.Dependencies().Concat([
            Contract("system_create_anchor", anchor), Contract("system_create_title_kind", original.Title.Kind),
            Contract("system_create_title_number", original.Title.Number), Contract("system_create_title_date", original.Title.Date),
            Contract("system_create_title_name", original.Title.Name),
            Contract("system_create_name", this.name), Contract("system_create_count", original.Sections.Count)
        ]).Concat(subsection ? new[] { Contract("system_create_parent", plan.ParentId) } :
            Array.Empty<SqlWriteExpectation>()).Concat(original.Sections.SelectMany(row =>
        {
            var n = row.Native ?? throw new SqlWriteDependencyException("Отсутствуют исходные поля системы.");
            SqlWriteExpectation Field(string field, object? value) =>
                new(new(SqlWriteEntity.System, row.Id, field), SqlWriteValue.From(value));
            return new[] { Field("order", row.Order), Field("parent_id", row.ParentId), Field("name", n.Name),
                Field("heading", n.Heading), Field("source_num", n.SourceNumber),
                Field("stage_sys_src", n.StageSource), Field("smr_bits", n.SmrBits) };
        })), protocolEpoch: owner.ProtocolEpoch);
    }

    internal SqlSectionCreateCommand Replay(Original displayed, long retiredId, IReadOnlyDictionary<long,long> systems)
    {
        long Map(long id) => systems.GetValueOrDefault(id,id);
        long? Optional(long? id) => id is long value ? Map(value) : null;
        var mapped=original with { Sections=original.Sections.Select(row=>row with
            { Id=Map(row.Id), ParentId=Optional(row.ParentId) }).ToArray() };
        if (retiredId<=0 || displayed.Sections.Any(s=>s.Id==retiredId) || !SameSections(displayed,mapped))
            throw new SqlWriteDependencyException("Перед повтором изменился состав систем.");
        return new(FixtureNonce,displayed,Guid.NewGuid(),Intent.ClientSessionId,name,Optional(Anchor),plan.ParentId.HasValue)
            { ReplacesId=retiredId };
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if (Intent.RequestFingerprint != intent.RequestFingerprint)
            throw new ArgumentException("Exact system creation intent required.");
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireIntent(intent);
        return new(original.Identity.IdentityScopes().Concat([
            new(new(SqlWriteEntity.Contract, original.Identity.ContractId, SqlWriteScopeRole.Aggregate),
                SqlWriteLockMode.Exclusive)]));
    }

    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);

    internal static Original Read(SqlConnection conn, SqlTransaction tx, long contract,
        CancellationToken token, SqlSectionIdentity? snapshotIdentity = null, bool systemCopy = false,bool sectionDelete = false)
    {
        SqlTotalsArticleOriginal.RequireReadTransaction(conn, tx, contract, token);
        if(systemCopy && sectionDelete) throw new ArgumentException("Expected one native section operation.");
        var writing = snapshotIdentity is null;
        var readIdentity=writing || sectionDelete;
        if (!writing && (tx.IsolationLevel != IsolationLevel.Snapshot || snapshotIdentity!.ContractId != contract))
            throw new InvalidOperationException("The exact displayed snapshot identity is required.");
        var locks = writing ? "WITH (UPDLOCK,HOLDLOCK)" : "";
        var linkedLocks = writing ? "WITH (HOLDLOCK)" : "";
        // Keep the original creation/copy gate intact. Only a section-delete
        // read replaces the absence gate with an exact owner set including retained DS stages.
        var dependentGuard=sectionDelete?"":$" AND NOT EXISTS(SELECT 1 FROM dbo.contracts d {linkedLocks} "+
            $"WHERE {(systemCopy ? "" : "d.stage_of=@id OR ")}d.base_contract_id=@id)";
        var dependentSql=sectionDelete?$"""
            SELECT TOP(@peerLimit) id,object_id,kind,agreement_id,company_id,base_contract_id,stage_of,stage_rest,locked,annex_number,form,number
            FROM dbo.contracts {linkedLocks} WHERE stage_of=@id OR base_contract_id=@id
              OR stage_of IN (SELECT d.id FROM dbo.contracts d {linkedLocks}
                  WHERE d.base_contract_id=@id AND d.kind=N'dop' AND d.stage_of IS NULL) ORDER BY id;
            """:"";
        using var cmd = new SqlCommand((writing ? SqlWriteGeneratedIds.RequireFixtureColumnSql : "") +
            (readIdentity ? sectionDelete ? SqlSectionOrderOriginal.SectionDeletionIdentitySql :
                SqlSectionOrderOriginal.OwnedIdentitySql : "") + $"""
            SELECT c.kind,c.number,c.[date],c.name FROM dbo.contracts c {locks}
            WHERE c.id=@id{dependentGuard};
            SELECT TOP(@limit) id,parent_id,[order],name,smr_amount,heading,source_num,stage_sys_src
            FROM dbo.systems {locks} WHERE contract_id=@id ORDER BY [order],id;
            """+"\n"+dependentSql, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contract;
        cmd.Parameters.Add("@limit", SqlDbType.Int).Value = SqlSectionOrderOriginal.MaxSections + 1;
        if(sectionDelete) cmd.Parameters.Add("@peerLimit",SqlDbType.Int).Value=SqlActChargeOriginal.MaxNativePeerActs+1;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var r = (SqlDataReader)SqlReadCancellation.ExecuteReader(cmd, token);
        var owner = readIdentity ? SqlSectionIdentity.ReadOwned(r,contract,token) : snapshotIdentity!;
        if ((snapshotIdentity is not null && owner!=snapshotIdentity) ||
            !(sectionDelete ? SqlEstimateIdentityCommand.SupportsSectionDeletion(owner) : Supports(owner)) ||
            (readIdentity && !r.NextResult()) || !r.Read())
            throw new SqlWriteDependencyException(sectionDelete ?
                "Удаление раздела не допущено для связанного или защищённого документа." :
                "Создание системы не допущено для связанного документа.");
        var title = SqlServerDatabase.SectionAuditTitleBasis.Read(r);
        if (r.Read() || !r.NextResult()) throw new InvalidDataException("Ambiguous system creation owner.");
        var rows = new List<Entry>();
        while (r.Read())
        {
            token.ThrowIfCancellationRequested();
            var row = SqlServerDatabase.ReadNativeSectionEntry(r);
            if (rows.Count == SqlSectionOrderOriginal.MaxSections || row.Native?.StageSource is not null)
                throw new SqlWriteDependencyException("Исходный состав систем неполон или связан с этапами.");
            rows.Add(row);
        }
        var dependents=new List<DeletionDependent>();
        if(sectionDelete)
        {
            if(!r.NextResult()) throw new InvalidDataException("Missing section deletion dependents.");
            while(r.Read())
            {
                token.ThrowIfCancellationRequested();
                if(dependents.Count==SqlActChargeOriginal.MaxNativePeerActs)
                    throw new SqlWriteDependencyException("Состав связанных документов слишком велик.");
                dependents.Add(ReadDeletionDependent(r,owner,allowNestedStage:true));
            }
            RequireDeletionDependents(owner,dependents);
        }
        if (r.NextResult()) throw new InvalidDataException("Unexpected system creation original.");
        return dependents.Count==0 ? new(owner,title,rows.AsReadOnly()) :
            new Original(owner,title,rows.AsReadOnly()) { DeletionDependents=dependents.AsReadOnly() };
    }

    internal static DeletionDependent ReadDeletionDependent(IDataRecord r,SqlSectionIdentity owner,bool allowNestedStage=false)
    {
        if(r.FieldCount!=12) throw new InvalidDataException("Unexpected retained section owner.");
        long? Id(int i)=>r.IsDBNull(i)?null:SqlInteger.ReadInt64(r,i);
        string? Text(int i)=>r.IsDBNull(i)?null:r.GetString(i);
        var id=Id(0);var stageParent=Id(6);
        var stage=stageParent==owner.ContractId || allowNestedStage && owner.Kind=="main" && stageParent is >0;
        if(r.IsDBNull(7) || r.IsDBNull(8))throw new SqlWriteDependencyException("Нет исходного состояния зависимого документа.");
        var rest=SqlFlag.Read(r,7);var locked=SqlFlag.Read(r,8);
        if(id is not >0 || id==owner.ContractId || id==stageParent || Id(1)!=owner.ObjectId ||
            Id(3)!=owner.AgreementId || Id(4)!=owner.CompanyId || rest && (!stage || locked) ||
            Text(9) is null || Text(10) is null ||
            !(stage ? Text(2)=="kp" && Id(5) is null && Text(9)=="" :
                owner.Kind=="main" && owner.AgreementId is (null or >0) && owner.CompanyId is (null or >0) && Text(2)=="dop" &&
                Id(5)==owner.ContractId && Id(6) is null && (owner.AgreementId is null || !string.IsNullOrWhiteSpace(Text(11)))))
            throw new SqlWriteDependencyException("Не подтверждён сохраняемый зависимый документ.");
        return new(id.Value,stage,locked,rest,stage && stageParent!=owner.ContractId?stageParent:null);
    }

    internal static void RequireDeletionDependents(SqlSectionIdentity owner,IReadOnlyList<DeletionDependent> dependents)
    {
        var ds=dependents.Where(d=>!d.Stage && d.StageParentId is null).Select(d=>d.Id).ToHashSet();
        if(dependents.Select(d=>d.Id).Distinct().Count()!=dependents.Count ||
            dependents.Any(d=>d.StageParentId is long parent && (!d.Stage || owner.Kind!="main" || parent==d.Id || !ds.Contains(parent))) ||
            dependents.Where(d=>d.ComputedRest).GroupBy(d=>d.StageParentId).Any(g=>g.Count()>1))
            throw new SqlWriteDependencyException("Неоднозначные связанные документы или владелец сохраняемого этапа ДС.");
    }

    internal static bool MatchesDisplayed(Original basis, EstimateDocument document)
    {
        if (basis.Identity.ContractId != document.ContractId || document.Locked ||
            document.NativeSectionOrders is not { } native || native.Count != basis.Sections.Count)
            return false;
        var displayed = document.Rows.Where(row => row.IsSystem)
            .Select(row => ((long)row.SystemId, (long?)row.ParentSystemId)).ToArray();
        return basis.Sections.All(row => row.Id <= int.MaxValue && native.TryGetValue((int)row.Id, out var order) && order == row.Order) &&
            SqlSectionOrderOriginal.MatchesDisplayedTree(basis.Sections.Select(row =>
                new SqlSectionOrderOriginal.Entry(row.Id, row.ParentId, row.Order)).ToArray(), displayed, minEntries: 0);
    }

    // A SQL receipt is not a displayed tree. Check every section and its native rank
    // without materializing another tree or accepting a matching ID alone.
    internal bool MatchesCreatedProjection(EstimateDocument document, long id)
    {
        if (document.ContractId != original.Identity.ContractId || document.Locked ||
            id is <= 0 or > int.MaxValue || original.Sections.Any(row => row.Id == id) ||
            document.NativeSectionOrders is not { } native || native.Count != plan.ExistingRows.Count + 1)
            return false;
        var order = 0;
        foreach (var row in document.Rows)
        {
            if (!row.IsSystem)
            {
                if (row.SystemId == id && row.Id > 0) return false;
                continue;
            }
            if (order > plan.ExistingRows.Count) return false;
            var created = order == plan.InsertionIndex;
            var expected = created ? new SqlServerDatabase.SectionOrderRow(id, plan.ParentId) :
                plan.ExistingRows[order - (order > plan.InsertionIndex ? 1 : 0)];
            var expectedId = expected.Id;
            var expectedParent = expected.ParentId;
            if (expectedId is <= 0 or > int.MaxValue ||
                !native.TryGetValue((int)expectedId, out var rank) || rank != order ||
                row.SystemId != expectedId || row.ParentSystemId != expectedParent ||
                (created && row.Name != name))
                return false;
            order++;
        }
        return order == plan.ExistingRows.Count + 1;
    }

    SqlWriteReceipt ISqlWriteAdapter.Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        throw new InvalidOperationException("System creation requires the executor's terminal journal proof.");

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var contract = original.Identity.ContractId;
        var live = Read(conn, tx, contract, default);
        if (!SameSections(live, original))
            throw new SqlWriteDependencyException("Состав систем или документ изменился. Обновите смету.");
        var inserted = SqlServerDatabase.InsertSectionInTransaction(conn, tx, contract, name, plan);
        if (inserted.Id > int.MaxValue) throw new SqlWriteDependencyException("ID системы вне диапазона сметы.");
        var audit = SqlServerDatabase.InsertSectionAudit(conn, tx, contract, original.Identity.ObjectId, inserted.Id, Details);
        var receipt = new SqlWriteReceipt(intent, intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)))
        {
            GeneratedIdentity = SqlWriteGeneratedIds.Encode(intent, FixtureNonce, [inserted.Id])
        };
        SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
        if (ReadMarker(conn, tx, default) != (audit, inserted.Id) ||
            SqlSectionOrderOriginal.ReadOwnedIdentity(conn, tx, contract) != original.Identity)
            throw new SqlWriteDependencyException("Не подтверждён собственный ID новой системы.");
        SqlServerDatabase.VerifySectionInsertion(conn, tx, contract, original.Identity.ObjectId, name,
            original.Sections, inserted, audit, Details, titleBasis: original.Title, requireIndependentOwner: true);
        return receipt;
    }

    private string Details => (plan.ParentId.HasValue
        ? $"{original.Title.Display}: {plan.ParentName} › {name}" : $"{original.Title.Display}: {name}") +
        SqlActLifecycleCommand.CreationMarker(Intent.OperationId);

    private (long Audit, long System) ReadMarker(SqlConnection conn, SqlTransaction tx, CancellationToken token)
    {
        using var cmd = new SqlCommand("""
            SELECT TOP(2) id,entity_id,details FROM dbo.change_log
            WHERE contract_id=@contract AND object_id=@object
              AND DATALENGTH(entity)=DATALENGTH(N'system') AND CONVERT(varbinary(max),entity)=CONVERT(varbinary(max),N'system')
              AND DATALENGTH(action)=DATALENGTH(N'create') AND CONVERT(varbinary(max),action)=CONVERT(varbinary(max),N'create')
              AND CONVERT(varbinary(max),RIGHT(details,LEN(@marker)))=CONVERT(varbinary(max),@marker)
            ORDER BY id;
            """, conn, tx);
        cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = original.Identity.ContractId;
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = original.Identity.ObjectId;
        cmd.Parameters.Add("@marker", SqlDbType.NVarChar, 64).Value = SqlActLifecycleCommand.CreationMarker(Intent.OperationId);
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var r = (SqlDataReader)SqlReadCancellation.ExecuteReader(cmd, token);
        if (!r.Read() || r.IsDBNull(1) || r.IsDBNull(2) || r.GetString(2) != Details)
            throw new SqlWriteDependencyException("Не найдена точная запись создания системы.");
        var result = (SqlInteger.ReadInt64(r, 0), SqlInteger.ReadInt64(r, 1));
        if (result.Item1 <= 0 || result.Item2 <= 0 || r.Read() || r.NextResult())
            throw new SqlWriteDependencyException("Неоднозначный ID создания системы.");
        return result;
    }

    internal long ReadConfirmedSystem(SqlConnection conn, SqlTransaction tx, SqlSectionIdentity? identity,
        SqlWriteReceipt receipt, CancellationToken token, SnapshotTree? snapshotTree = null)
    {
        if (identity != original.Identity || receipt.OperationId != Intent.OperationId ||
            receipt.ClientSessionId != Intent.ClientSessionId || receipt.RequestFingerprint != Intent.RequestFingerprint)
            throw new SqlWriteDependencyException("Документ создания системы изменился.");
        var payload = SqlWriteGeneratedIds.ReadRequiredPayload(conn,tx,new(Intent),SqlWriteGeneratedIds.PayloadBytes(1),token);
        if (payload is null || receipt.GeneratedIdentity is { } emitted && !emitted.AsSpan().SequenceEqual(payload))
            throw new SqlWriteDependencyException("Журнал не подтвердил точный ID создания системы.");
        var protectedId = SqlWriteGeneratedIds.Decode(payload, Intent, FixtureNonce, expectedCount: 1)[0];
        var (audit, id) = ReadMarker(conn, tx, token);
        if (id != protectedId)
            throw new SqlWriteDependencyException("Аудит и защищённая квитанция создания системы расходятся.");
        if (original.Sections.Any(row => row.Id == id))
            throw new SqlWriteDependencyException("Запись создания указывает на старую систему.");
        var ordered = plan.ExistingRows.ToList();
        ordered.Insert(plan.InsertionIndex, new(id, plan.ParentId));
        SqlServerDatabase.VerifySectionInsertion(conn, tx, original.Identity.ContractId, original.Identity.ObjectId,
            name, original.Sections, new(id, ordered), audit, Details, token, original.Title, requireIndependentOwner: true,
            snapshotTree: snapshotTree?.Tree.Identity == identity ? snapshotTree : null);
        return id;
    }
}
