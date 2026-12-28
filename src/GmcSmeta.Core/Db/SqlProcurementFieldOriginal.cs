using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Exact displayed absence of a material supplier procurement row.
/// The position identity belongs to the same owned snapshot that omitted the row.</summary>
internal sealed record SqlMaterialSupplierAbsence(long ContractId, long PositionId, Guid ProtocolEpoch,
    long SystemId, long ObjectId, long? ParentId, string Name, string Unit,
    bool Locked, string? LockedBy, DateTime? LockedAt)
{
    // Also captures a reviewed direct child's ordinary KP form when the
    // Materials-only first-assignment projection explicitly includes it.
    internal string? OrdinaryRootForm { get; init; }
    // Present only in the opt-in independent company Materials creation projection.
    internal long? MaterialCompanyId { get; init; }
    // A SQL NULL catalog is captured as a value, distinct from no witness.
    // The existing absence SELECT already returns this native column.
    internal SqlWriteValue? CompanyCatalog { get; init; }
}

/// <summary>Exact displayed original of one field in an existing procurement row.
/// Does not create records, resolve suppliers or infer a missing row from a default.</summary>
public sealed class SqlProcurementFieldOriginal
{
    internal SqlNoteWriteBaseline Identity { get; }
    internal SqlSectionIdentity? LegalOwner { get; }
    internal long? MaterialCompanyId { get; init; }

    internal static long? ReadSupplierCompany(IDataRecord reader, int ownerOffset) =>
        reader.GetString(ownerOffset) == "kp" && !reader.IsDBNull(ownerOffset + 1)
            ? SqlInteger.ReadInt64(reader, ownerOffset + 1) : null;
    internal long? NativeParentId { get; }
    internal bool? LegalOutOfKp { get; }
    internal bool DocumentLocked { get; }
    internal string? DocumentLockedBy { get; }
    internal DateTime? DocumentLockedAt { get; }
    internal sealed record BaseEvidence(string Kind, long? AgreementId, long? CompanyId);
    internal BaseEvidence? LegalBase { get; }
    private readonly bool materialSupplier;
    public long PositionId => Identity.PositionId;
    public long ContractId => Identity.ContractId;
    public Guid ProtocolEpoch => Identity.ProtocolEpoch;
    public long ProcurementId { get; }
    public SqlProcurementField Field { get; }
    public SqlWriteValue Value { get; }
    public SqlWriteValue? Companion { get; }
    public SqlWriteValue? Stage => Field == SqlProcurementField.OrderRef ? Companion : null;
    public string? SupplierName { get; }
    public string InputText => FormatInput(Field, Value, SupplierName);

    internal static string FormatInput(SqlProcurementField field, SqlWriteValue value, string? supplierName = null) =>
        field == SqlProcurementField.Supplier ? supplierName ?? "" : value.Value switch
        {
            null => "",
            double number => number.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
            DateTime day => day.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture),
            string text => text,
            bool flag => flag ? "1" : "0",
            _ => throw new InvalidDataException("Unexpected procurement input evidence.")
        };

    internal bool SameOwnership(SqlProcurementFieldOriginal other) =>
        Field == other.Field && ProcurementId == other.ProcurementId &&
        SqlPlainPositionRead.SameIdentity(Identity, other.Identity) &&
        MaterialCompanyId == other.MaterialCompanyId && Equals(LegalOwner, other.LegalOwner) && Equals(LegalBase, other.LegalBase) &&
        NativeParentId == other.NativeParentId && LegalOutOfKp == other.LegalOutOfKp &&
        DocumentLocked == other.DocumentLocked && DocumentLockedBy == other.DocumentLockedBy &&
        DocumentLockedAt == other.DocumentLockedAt;

    // Existing typed material supplier/source originals carry MaterialCompanyId.
    // In particular, a fact or a generated supplier row cannot borrow its authority.
    internal bool IsStandaloneCompanySupplier(SqlSectionIdentity owner) =>
        materialSupplier && Field==SqlProcurementField.Supplier && MaterialCompanyId is >0 &&
        owner is {Kind:"kp",Schema32Fixture:true,Locked:false,StageOf:null,BaseContractId:null,
            AgreementId:null,AnnexNumber:"",Form:"" or "kp"} && owner.CompanyId==MaterialCompanyId &&
        owner.ContractId==ContractId && owner.ObjectId==Identity.ObjectId && owner.ProtocolEpoch==ProtocolEpoch &&
        Identity.Schema32Fixture && Identity.Form.MatchesNative(owner.Form) && Identity.StageSourceId is null &&
        Identity.ParentId is null && NativeParentId is null && LegalOwner is null && LegalBase is null &&
        LegalOutOfKp!=true && !DocumentLocked;

    internal bool SameEvidence(SqlProcurementFieldOriginal other) =>
        SameOwnership(other) && Value.Equals(other.Value) && Equals(Companion, other.Companion) &&
        string.Equals(SupplierName, other.SupplierName, StringComparison.Ordinal);

    // Compare every unchanged role and reject extra terminal peers. Only the
    // selected receipt IDs may be absent from one side; their own evidence is
    // checked by the creation/deletion reader. No filtered maps or sorting.
    internal static bool SamePeerRoles<T>(IReadOnlyDictionary<long,T>? before,
        IReadOnlyDictionary<long,T>? after,Func<T,T,bool> equal,IReadOnlySet<long>? selected=null)
    {
        int terminalPeers=after?.Count??0;
        if(selected is null && (before?.Count??0)!=terminalPeers)return false;
        if(selected is not null && after is not null)
            foreach(var id in selected)if(after.ContainsKey(id))terminalPeers--;
        if(before is not null)
            foreach(var (id,original) in before)
            {
                if(selected?.Contains(id)==true)continue;
                if(after is null || !after.TryGetValue(id,out var current) || !equal(original,current))return false;
                terminalPeers--;
            }
        return terminalPeers==0;
    }

    internal SqlProcurementFieldOriginal(SqlNoteWriteBaseline identity, long procurementId,
        SqlProcurementField field, SqlWriteValue value, SqlWriteValue? companion, string? supplierName = null,
        SqlSectionIdentity? legalOwner = null, long? nativeParentId = null, bool? legalOutOfKp = null,
        BaseEvidence? legalBase = null, bool materialSupplier = false,
        bool documentLocked = false, string? documentLockedBy = null, DateTime? documentLockedAt = null)
    {
        if (materialSupplier && (!identity.Schema32Fixture || field != SqlProcurementField.Supplier) ||
            legalOwner is null && (nativeParentId is not null && !materialSupplier &&
                !(identity.Schema32Fixture && field == SqlProcurementField.FactCost) || legalOutOfKp is not null) ||
            (legalOwner?.BaseContractId is not null) != (legalBase is not null) ||
            nativeParentId is <= 0 || nativeParentId == identity.PositionId)
            throw new InvalidDataException("Invalid legal procurement row ownership.");
        if (legalOwner is not null && (!identity.Schema32Fixture || legalOwner.ContractId != identity.ContractId ||
            legalOwner.ObjectId != identity.ObjectId || legalOwner.ProtocolEpoch != identity.ProtocolEpoch ||
            legalOwner.Locked && (!materialSupplier || !documentLocked) ||
            materialSupplier && legalOwner.Locked != documentLocked ||
            legalOwner.Kind is not ("kp" or "main" or "dop") ||
            legalOwner.Kind == "kp" && (materialSupplier || legalOwner.BaseContractId is not null || legalOwner.StageOf is not null) ||
            legalBase is not null && (legalBase.Kind is not ("main" or "kp") ||
                legalBase.AgreementId != legalOwner.AgreementId &&
                !(legalBase.Kind == "kp" && legalBase.AgreementId is null))))
            throw new InvalidDataException("Invalid legal procurement ownership.");
        LegalOwner = legalOwner; NativeParentId = nativeParentId; LegalOutOfKp = legalOutOfKp; LegalBase = legalBase;
        DocumentLocked = documentLocked; DocumentLockedBy = documentLockedBy; DocumentLockedAt = documentLockedAt;
        this.materialSupplier = materialSupplier;
        if (SqlProcurementFieldPolicy.IsScreenDetail(field) && !identity.Schema32Fixture)
            throw new InvalidDataException("Details require owned procurement admission.");
        if (procurementId <= 0) throw new InvalidDataException("Missing procurement identity.");
        Identity = identity; ProcurementId = procurementId; Field = field; Value = value; Companion = companion; SupplierName = supplierName;
        var valid = field switch
        {
            SqlProcurementField.FactCost => value.Value is null or double,
            SqlProcurementField.DueDate or SqlProcurementField.PaidDate => value.Value is null or DateTime,
            SqlProcurementField.OrderRef or SqlProcurementField.InvoiceRef or SqlProcurementField.Note or SqlProcurementField.Stage or
                SqlProcurementField.Replacement or SqlProcurementField.Responsible => value.Value is string,
            SqlProcurementField.DirectToSite => value.Value is bool,
            SqlProcurementField.Supplier => value.Value is null or long,
            _ => false
        };
        if (!valid || (SqlProcurementFieldPolicy.HasCompanion(field) ? companion?.Value is not string : companion is not null) ||
            (field == SqlProcurementField.Supplier && (value.Value is null) != (supplierName is null)))
            throw new InvalidDataException("Unexpected procurement field storage.");
    }

    public static IReadOnlyList<SqlProcurementFieldOriginal> ReadOriginals(string connectionString,
        IEnumerable<(long ContractId, long PositionId)> targets, SqlProcurementField field)
    {
        ArgumentNullException.ThrowIfNull(targets);
        SqlWriteClientAdmission.RequireScopedPilot(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Snapshot);
        var result = ReadOriginals(conn, tx, targets, field);
        tx.Commit();
        return result;
    }

    public static IReadOnlyList<SqlProcurementFieldOriginal> ReadOriginals(SqlConnection conn, SqlTransaction tx,
        IEnumerable<(long ContractId, long PositionId)> targets, SqlProcurementField field)
    {
        ArgumentNullException.ThrowIfNull(targets);
        if (!ReferenceEquals(tx.Connection, conn) || tx.IsolationLevel != IsolationLevel.Snapshot)
            throw new InvalidOperationException("Displayed procurement originals require active Snapshot.");
        return ReadCurrent(conn, tx, SqlNoteWriteBaseline.BoundedTargets(targets), field);
    }

    internal static IReadOnlyList<SqlProcurementFieldOriginal> CaptureOwnedSchema32(string cs, string nonce,
        IEnumerable<(long ContractId, long PositionId)> targets, SqlProcurementField field)
    {
        ArgumentNullException.ThrowIfNull(targets);
        _ = SqlProcurementFieldPolicy.Column(field);
        var ids = targets.Take(SqlProcurementFieldCommand.MaxOwnedPositions + 1).ToArray();
        if (ids.Length is < 1 or > SqlProcurementFieldCommand.MaxOwnedPositions ||
            ids.Any(t => t.ContractId <= 0 || t.PositionId <= 0) ||
            ids.Select(t => t.PositionId).Distinct().Count() != ids.Length)
            throw new ArgumentException("Exact bounded owned procurement targets required.", nameof(targets));
        using var conn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce);
        using var tx = conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
        var originals = ReadCurrent(conn, tx, ids, field, schema32Fixture: true);
        tx.Commit();
        return originals;
    }

    internal static IReadOnlyList<SqlProcurementFieldOriginal> ReadCurrent(SqlConnection conn, SqlTransaction tx,
        IReadOnlyList<(long ContractId, long PositionId)> targets, SqlProcurementField field, bool schema32Fixture = false,
        bool materialSupplier = false, bool materialInvoiceFact = false)
    {
        long bytes = 0;
        var budget = schema32Fixture ? new SqlFeedProjectionBudget() : null;
        if (targets.Count < 1 || targets.Count > SqlProcurementFieldCommand.PositionLimit(schema32Fixture))
            throw new ArgumentOutOfRangeException(nameof(targets));
        SqlProcurementFieldOriginal Project(SqlDataReader reader, long contract, long position)
        {
            if (SqlProcurementFieldPolicy.Storage(field).Type == SqlDbType.NVarChar && !reader.IsDBNull(12))
            {
                var length = reader.GetChars(12, 0, null, 0, 0);
                if (length > SqlWriteBinaryCodec.MaxTextLength || length * 2 > SqlWriteBinaryCodec.MaxPayloadBytes - bytes)
                    throw new SqlWriteDependencyException("Procurement original text budget exceeded.");
                bytes += length * 2;
            }
            if (budget is not null)
            {
                budget.ChargeIdentity(reader);
                if (SqlProcurementFieldPolicy.Storage(field).Type == SqlDbType.NVarChar) budget.Charge(reader, 12);
                if (SqlProcurementFieldPolicy.HasCompanion(field)) budget.Charge(reader, 13);
                if (field == SqlProcurementField.Supplier) budget.Charge(reader, 14);
                if (materialSupplier) budget.Charge(reader, 29);
            }
            var identity = new SqlNoteWriteBaseline(reader, contract, position, schema32Fixture);
            var documentLocked = materialSupplier && !reader.IsDBNull(28) && SqlFlag.Read(reader, 28);
            var documentLockedBy = materialSupplier && !reader.IsDBNull(29) ? reader.GetString(29) : null;
            DateTime? documentLockedAt = materialSupplier && !reader.IsDBNull(30) ? reader.GetDateTime(30) : null;
            var owner = schema32Fixture ? ReadLegalOwner(reader, identity, 15, budget, documentLocked,
                procurementOwner: !materialSupplier) : null;
            var (parent, outside) = ReadNativePosition(reader, 23, owner, materialSupplier);
            var baseOwner = ReadLegalBase(reader, 25, owner, budget);
            // Both fields read the Materials envelope, but only Supplier owns supplier/source evidence.
            var supplierRole = materialSupplier && field == SqlProcurementField.Supplier;
            return new(identity, SqlInteger.ReadInt64(reader, 11),
                field, SqlWriteValue.From(reader.IsDBNull(12) ? null : reader.GetValue(12)),
                SqlProcurementFieldPolicy.HasCompanion(field) ? SqlWriteValue.From(reader.GetString(13)) : null,
                field == SqlProcurementField.Supplier && !reader.IsDBNull(14) ? reader.GetString(14) : null, owner, parent, outside, baseOwner, supplierRole,
                documentLocked, documentLockedBy, documentLockedAt)
                { MaterialCompanyId = supplierRole ? ReadSupplierCompany(reader, 15) : null };
        }
        IReadOnlyList<SqlProcurementFieldOriginal> ReadBatch(IReadOnlyList<(long ContractId, long PositionId)> batch) =>
            SqlPlainPositionRead.ReadProcurement<SqlProcurementFieldOriginal>(conn, tx, batch, field, Project, schema32Fixture,
                materialSupplier, materialInvoiceFact);
        if (targets.Count <= SqlNoteWriteBaseline.MaxRefreshPositions) return ReadBatch(targets);
        // Both evidence budgets are shared across every chunk. No partial
        // result is exposed, and the same transaction protects the full read.
        var result = new List<SqlProcurementFieldOriginal>(targets.Count);
        foreach (var batch in targets.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions))
            result.AddRange(ReadBatch(batch));
        return result.AsReadOnly();
    }

    internal static IReadOnlyList<SqlMaterialSupplierAbsence> ReadMaterialSupplierAbsence(SqlConnection conn, SqlTransaction tx,
        long contractId, IReadOnlyList<long> positions, CancellationToken token = default,
        SqlFeedProjectionBudget? budget = null, bool projectFirstAssignment = false, bool projectFirstComponentAssignment = false,
        bool projectFirstCompanyAssignment = false) =>
        SqlPlainPositionRead.ReadMaterialSupplierAbsence(conn, tx, contractId, positions, token, budget,
            projectFirstAssignment, projectFirstComponentAssignment, projectFirstCompanyAssignment);

    internal static IEnumerable<SqlMaterialSupplierAbsence> ReadMaterialSupplierAbsenceOpening(SqlConnection conn,SqlTransaction tx,
        long contractId,IReadOnlyList<long> positions,CancellationToken token,SqlFeedProjectionBudget budget,
        bool projectFirstAssignment,bool projectFirstComponentAssignment,bool projectFirstCompanyAssignment,
        SqlPlainPositionRead.CompanyRootExclusion? company,Guid? expectedEpoch) =>
        SqlPlainPositionRead.ReadMaterialSupplierAbsenceOpening(conn,tx,contractId,positions,token,budget,
            projectFirstAssignment,projectFirstComponentAssignment,projectFirstCompanyAssignment,company,expectedEpoch);

    internal bool MatchesUnchangedAbsentMaterialSupplier(SqlProcurementFieldOriginal current) =>
        SameOwnership(current) && Value.Value is null && current.Value.Value is null &&
        Equals(Companion, current.Companion);

    // Read-only exact proof for an already-empty supplier clear: no procurement
    // row may appear, and an existing NULL row must keep its native ownership.
    internal static void RequireUnchangedAbsentMaterialSupplier(SqlConnection conn, SqlTransaction tx,
        int contractId, IReadOnlyList<SqlProcurementFieldOriginal> originals,
        IReadOnlyList<SqlMaterialSupplierAbsence> absent, CancellationToken token)
    {
        if (contractId <= 0 || originals.Count + absent.Count == 0 ||
            originals.Count > SqlProcurementFieldCommand.MaxOwnedPositions ||
            absent.Count > SqlProcurementFieldCommand.MaxOwnedPositions)
            throw new ArgumentException("Exact bounded absent supplier clear required.");
        var originalIds = originals.Select(o => o.PositionId).ToHashSet();
        var absentIds = absent.Select(a => a.PositionId).ToHashSet();
        if (originalIds.Count != originals.Count || absentIds.Count != absent.Count ||
            originalIds.Overlaps(absentIds) ||
            originals.Any(o => o.ContractId != contractId || o.Field != SqlProcurementField.Supplier ||
                o.Value.Value is not null || o.Identity.ParentId is not null) ||
            absent.Any(a => a.ContractId != contractId || a.PositionId <= 0))
            throw new ArgumentException("Exact unchanged absent supplier originals required.");
        if (!ReferenceEquals(tx.Connection, conn) || tx.IsolationLevel != IsolationLevel.Snapshot)
            throw new InvalidOperationException("Material supplier absence requires active Snapshot.");
        if (!SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn, tx, SqlPositionFeedFields.Supplier, token))
            throw new SqlWriteDependencyException("Изменился допуск поставщика S-01.");
        if (absent.Count > 0)
        {
            var expected = absent.ToDictionary(a => a.PositionId);
            var found = new Dictionary<long, SqlMaterialSupplierAbsence>();
            var budget = new SqlFeedProjectionBudget();
            foreach (var batch in absentIds.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions))
                foreach (var current in ReadMaterialSupplierAbsence(conn, tx, contractId, batch, token, budget))
                    if (!found.TryAdd(current.PositionId, current))
                        throw new SqlWriteDependencyException("Изменился исходный состав поставщиков.");
            if (found.Count != expected.Count ||
                expected.Any(pair => !found.TryGetValue(pair.Key, out var now) ||
                    !(pair.Value with { OrdinaryRootForm = null }).Equals(now)))
                throw new SqlWriteDependencyException("Строка закупки или поставщик изменились. Обновите «Материалы».");
        }
        if (originals.Count > 0)
        {
            var current = ReadCurrent(conn, tx, originals.Select(o => (o.ContractId, o.PositionId)).ToArray(),
                SqlProcurementField.Supplier, schema32Fixture: true, materialSupplier: true);
            if (current.Count != originals.Count ||
                Enumerable.Range(0, originals.Count).Any(index =>
                    !originals[index].MatchesUnchangedAbsentMaterialSupplier(current[index])))
                throw new SqlWriteDependencyException("Поставщик уже назначен или изменён. Обновите «Материалы».");
        }
    }

    // Reuse the already shared document identity/dependency/lock type, not
    // the structural writer's eligibility or its exclusive document lock.
    internal static SqlSectionIdentity? ReadLegalOwner(IDataRecord reader, SqlNoteWriteBaseline identity,
        int offset, SqlFeedProjectionBudget? budget, bool documentLocked = false, bool procurementOwner = false)
    {
        var kind = reader.GetString(offset);
        if (kind == "kp" && !procurementOwner) return null;
        if (kind is not ("kp" or "main" or "dop")) throw new SqlWriteDependencyException("Unsupported procurement document kind.");
        long? Id(int i) => reader.IsDBNull(offset+i) ? null : SqlInteger.ReadInt64(reader, offset+i);
        string? Text(int i)
        {
            budget?.Charge(reader, offset+i);
            return reader.IsDBNull(offset+i) ? null : reader.GetString(offset+i);
        }
        var owner = new SqlSectionIdentity(identity.ContractId, identity.ObjectId, identity.ProtocolEpoch,
            (string)identity.Form.Value!, kind, Id(1), Id(2), Id(3), Text(4)!, Text(5), Text(6), Text(7), documentLocked, true);
        if (kind == "kp")
        {
            if (owner.BaseContractId is not null || owner.AnnexNumber is null ||
                owner.AgreementId is not null && owner.AgreementVersion is null)
                throw new SqlWriteDependencyException("Incomplete procurement KP owner.");
            return owner;
        }
        if (owner.AgreementId is null || owner.AgreementVersion is null ||
            owner.AnnexNumber is null || owner.Number is null ||
            kind == "main" && owner.BaseContractId is not null ||
            owner.BaseContractId is not null && owner.BaseNumber is null)
            throw new SqlWriteDependencyException("Incomplete legal procurement owner.");
        return owner;
    }

    internal static (long? Parent, bool? OutOfKp) ReadNativePosition(IDataRecord reader, int offset,
        SqlSectionIdentity? owner, bool materialSupplier) => owner is null && !materialSupplier ? (null, null) :
        (reader.IsDBNull(offset) ? null : SqlInteger.ReadInt64(reader, offset),
            owner is null || reader.IsDBNull(offset+1) ? null : SqlFlag.Read(reader, offset+1));

    internal static BaseEvidence? ReadLegalBase(SqlDataReader reader, int offset,
        SqlSectionIdentity? owner, SqlFeedProjectionBudget? budget)
    {
        if (owner?.BaseContractId is null) return null;
        budget?.Charge(reader, offset);
        var kind = reader.GetString(offset);
        if (kind is not ("main" or "kp"))
            throw new SqlWriteDependencyException("Unsupported native procurement base kind.");
        long? Id(int i) => reader.IsDBNull(offset+i) ? null : SqlInteger.ReadInt64(reader, offset+i);
        return new(kind, Id(1), Id(2));
    }

    internal SqlWriteTarget Target(string column) => new(SqlWriteEntity.Procurement, ProcurementId, column);

    internal IEnumerable<SqlWriteExpectation> Dependencies()
    {
        foreach (var dependency in Identity.Dependencies())
            if (!(materialSupplier && dependency.Target == new SqlWriteTarget(SqlWriteEntity.Contract, ContractId, "locked")) &&
                (LegalOwner is null || dependency.Target.Entity is not (SqlWriteEntity.Contract or SqlWriteEntity.Object)) &&
                (LegalOwner is null && NativeParentId is null ||
                 !(dependency.Target.Entity == SqlWriteEntity.Position && dependency.Target.Field == "parent_id")))
                yield return MaterialCompanyId is long company && dependency.Target == new SqlWriteTarget(SqlWriteEntity.Contract, ContractId, "company_id")
                    ? dependency with { Expected = SqlWriteValue.From(company) } : dependency;
        if (LegalOwner is not null)
        {
            foreach (var dependency in LegalOwner.Dependencies())
                if (LegalBase is null || dependency.Target != new SqlWriteTarget(SqlWriteEntity.Contract,
                    LegalOwner.BaseContractId!.Value, "agreement_id"))
                    yield return dependency;
            if (LegalBase is { } baseOwner && LegalOwner.BaseContractId is long baseId)
            {
                // A migrated DS may refer to a standalone KP. Its actual
                // agreement (including NULL), not the DS agreement, is evidence.
                yield return new(new(SqlWriteEntity.Contract, baseId, "agreement_id"), SqlWriteValue.From(baseOwner.AgreementId));
                yield return new(new(SqlWriteEntity.Contract, baseId, "kind"), SqlWriteValue.From(baseOwner.Kind));
                yield return new(new(SqlWriteEntity.Contract, baseId, "company_id"), SqlWriteValue.From(baseOwner.CompanyId));
            }
            if (!materialSupplier)
                yield return new(new(SqlWriteEntity.Contract, ContractId, "locked"), SqlWriteValue.From(false));
        }
        if (materialSupplier)
        {
            yield return new(new(SqlWriteEntity.Contract, ContractId, "locked"), SqlWriteValue.From(DocumentLocked));
            yield return new(new(SqlWriteEntity.Contract, ContractId, "locked_by"), SqlWriteValue.From(DocumentLockedBy));
            yield return new(new(SqlWriteEntity.Contract, ContractId, "locked_at"), SqlWriteValue.From(DocumentLockedAt));
        }
        if (LegalOwner is not null || NativeParentId is not null)
            yield return new(new(SqlWriteEntity.Position, PositionId, "parent_id"), SqlWriteValue.From(NativeParentId));
        yield return new(new(SqlWriteEntity.Position, PositionId, "out_of_kp"),
            SqlWriteValue.From(LegalOwner is null ? false : LegalOutOfKp));
        yield return new(new(SqlWriteEntity.Position, PositionId, "procurement_id"), SqlWriteValue.From(ProcurementId));
        yield return new(Target("position_id"), SqlWriteValue.From(PositionId));
    }

    // Rebase the existing supplier/fact witness after an exact native label
    // receipt. Procurement identity and every other dependency stay unchanged.
    internal SqlProcurementFieldOriginal WithConfirmedRootIdentity(SqlEstimateIdentityOriginal.Row before,
        SqlEstimateIdentityOriginal.Row terminal) =>
        new(Identity.WithConfirmedRootIdentity(before,terminal),ProcurementId,Field,Value,Companion,SupplierName,
            LegalOwner,NativeParentId,LegalOutOfKp,LegalBase,materialSupplier,DocumentLocked,DocumentLockedBy,DocumentLockedAt)
            {MaterialCompanyId=MaterialCompanyId};

    internal SqlProcurementFieldOriginal WithConfirmed(SqlWriteValue value, SqlWriteValue? companion, string? supplierName = null) =>
        new(Identity, ProcurementId, Field, value, companion, supplierName, LegalOwner, NativeParentId, LegalOutOfKp, LegalBase,
            materialSupplier: materialSupplier,
            documentLocked: DocumentLocked, documentLockedBy: DocumentLockedBy, documentLockedAt: DocumentLockedAt) { MaterialCompanyId = MaterialCompanyId };
}
