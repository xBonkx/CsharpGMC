using System.Collections.ObjectModel;
using System.Data;
using System.Data.Common;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Native effect evidence only. Admission/queue/receipt belong to the caller.
// Capture in the displayed Snapshot and compare again under the write scope;
// never construct the expected terminal graph by reading after DML.
internal static partial class SqlLinkedFinancialGraph
{
    internal sealed partial class Snapshot
    {
        internal long OwnerId { get; }
        internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> Cells { get; }
        // Set only by decoding a native, fully independent graph inside its live SQL Snapshot.
        // Projected, detached and Undo graphs never gain this read-side provenance.
        private readonly WeakReference<SqlTransaction>? ordinaryRead;
        internal bool IsOrdinaryReadIn(SqlTransaction tx) => ordinaryRead is not null &&
            ordinaryRead.TryGetTarget(out var read) && ReferenceEquals(read, tx) && tx.Connection is not null;
        // Optional provenance for one explicitly requested, complete linked
        // estimate Snapshot. No projected/shared/caller-created graph inherits it.
        private WeakReference<SqlTransaction>? LinkedRead { get; init; }
        internal bool IsLinkedReadIn(SqlTransaction tx) => HasCompleteNativeSnapshot && HasLinkedWarmTerms && HasOtherContract &&
            LinkedRead is not null && LinkedRead.TryGetTarget(out var read) && ReferenceEquals(read,tx) && tx.Connection is not null;
        // A stage is never an ordinary independent writer. Bind only the
        // complete leaf's read-side membership to its actual opening transaction.
        private WeakReference<SqlTransaction>? LeafStageRead { get; init; }
        internal bool IsLeafStageReadIn(SqlTransaction tx) => LeafStageRead is not null &&
            LeafStageRead.TryGetTarget(out var read) && ReferenceEquals(read,tx) && tx.Connection is not null;
        // A missing projection is not an absent rule. The complete native
        // graph already carries the exact owner's tag id, key and raw JSON.
        internal TagRules.RoundRowsDecision? RowRounding(string form)
        {
            if (!Cells.TryGetValue(new(SqlWriteEntity.Contract,OwnerId,"form"),out var ownerForm) ||
                !(ownerForm.MatchesNative(form) || ownerForm.Value is null && form.Length==0) ||
                !Cells.TryGetValue(new(SqlWriteEntity.Contract,OwnerId,"material_tag_id"),out var tag)) return null;
            if (tag.Value is null) return TagRules.ParseRoundRows(null);
            if (tag.Value is not long id || id<=0 || !Cells.TryGetValue(new(SqlWriteEntity.Tag,id,"key"),out var key) ||
                !key.MatchesNative(form) || !Cells.TryGetValue(new(SqlWriteEntity.Tag,id,"rules"),out var rules)) return null;
            return rules.Value is null or string ? TagRules.ParseRoundRows(rules.Value as string) : null;
        }
        // Full canonical SQL Snapshot only. Unlike OrdinarySaleRows, this
        // does not imply independence or lend a writer any new admission.
        // Projected/inverse and caller-created maps never inherit this seal.
        internal bool HasCompleteNativeSnapshot => nativeCellCounts is not null;
        internal bool HasLinkedWarmTerms { get; }
        private readonly int[]? nativeCellCounts;
        // Cardinalities only: a full-keyset equality already checked by the
        // scalar Changes path can retain these immutable numbers. This is
        // deliberately separate from nativeCellCounts/ordinaryRead and does
        // not give a projected or inverse graph a native Snapshot seal.
        private int[]? checkedShapeCounts;
        private int[]? KnownShapeCounts=>nativeCellCounts??Volatile.Read(ref checkedShapeCounts);
        internal static bool SameMembership(Snapshot before,Snapshot after)
        {
            if(before.OwnerId!=after.OwnerId || before.Cells.Count!=after.Cells.Count ||
                before.Cells.Keys.Any(k=>!after.Cells.ContainsKey(k)))return false;
            var known=before.KnownShapeCounts;
            if(known is not null && after.nativeCellCounts is null)
                Interlocked.CompareExchange(ref after.checkedShapeCounts,known,null);
            return true;
        }
        // Native decoding emits exactly one of each canonical field per row.
        // Equal cardinality plus membership of EVERY returned id proves set
        // equality without enumerating the graph's unrelated position cells.
        internal bool MatchesMemberIds(SqlWriteEntity entity,string field,IReadOnlySet<long> ids)
        {
            int i=Array.IndexOf(Entities,entity);
            if(KnownShapeCounts is {} counts && i>=0 && Array.IndexOf(NativeColumns[i],field)>0)
                return counts[i]==(long)ids.Count*(NativeColumns[i].Length-1) &&
                    ids.All(id=>Cells.ContainsKey(new(entity,id,field)));
            return ids.SetEquals(Cells.Keys.Where(k=>k.Entity==entity && k.Field==field).Select(k=>k.Id));
        }
        internal bool TryCopyCheckedShapeCounts(int[] destination)
        {
            var known=Volatile.Read(ref checkedShapeCounts);
            if(known is null || destination.Length!=known.Length)return false;
            known.CopyTo(destination,0);
            return true;
        }
        internal int NativeCellCount(int index)=>nativeCellCounts?[index]??
            throw new InvalidOperationException("Не подтверждён полный native снимок.");
        private readonly bool? hasOtherContract;
        internal bool HasOtherContract => hasOtherContract ?? Cells.Keys.Any(k => k.Entity == SqlWriteEntity.Contract && k.Id != OwnerId);

        // All caller-supplied maps, including projected and inverse graphs, are defensively copied.
        internal Snapshot(long ownerId, IDictionary<SqlWriteTarget, SqlWriteValue> cells)
            : this(ownerId,new Dictionary<SqlWriteTarget,SqlWriteValue>(cells),null,null) { }
        private Snapshot(long ownerId, Dictionary<SqlWriteTarget, SqlWriteValue> owned, SqlTransaction? ordinaryReadIn, bool? other,
            int[]? completeNativeCounts=null,bool linkedWarmTerms=false)
        {
            OwnerId = ownerId;
            hasOtherContract = other;
            nativeCellCounts=completeNativeCounts;
            HasLinkedWarmTerms=completeNativeCounts is not null && linkedWarmTerms;
            if (ordinaryReadIn is not null) ordinaryRead = new(ordinaryReadIn);
            Cells = new ReadOnlyDictionary<SqlWriteTarget, SqlWriteValue>(owned);
        }

        internal static Snapshot? Decode(long owner, DbDataReader reader, SharedBatch? shared, SqlTransaction? transaction, bool sealLinkedRead=false)
        {
            // The decoder creates this map privately: shared callbacks receive reader rows, never
            // the dictionary. No outside caller can seal an aliased dictionary as a native read.
            var owned = ReadCells(owner, reader, shared, transaction, out var ordinary, out var other,out var completeNativeCounts,out var linkedWarmTerms);
            return owned is null ? null : new(owner,owned,ordinary ? transaction : null,other,completeNativeCounts,linkedWarmTerms)
            {
                LinkedRead=sealLinkedRead && completeNativeCounts is not null && other && linkedWarmTerms && transaction is not null
                    ? new(transaction) : null,
                LeafStageRead=completeNativeCounts is not null && !other && transaction is not null &&
                    owned.TryGetValue(new(SqlWriteEntity.Contract,owner,"stage_of"),out var parent) && parent.Value is long id && id>0 && id!=owner
                        ? new(transaction) : null
            };
        }
    }

    // One statement per result set, in decode order. BatchSql lets a caller supply
    // a wider positions statement and append its own result sets after the graph.
    private const string OwnersSql = """
        DECLARE @owners TABLE(id BIGINT PRIMARY KEY);
        INSERT @owners SELECT id FROM dbo.contracts WHERE id=@owner OR stage_of=@owner;
        """;
    private const string ContractColumns = """
        SELECT c.id,c.name,c.object_id,c.kind,c.stage_of,c.stage_rest,c.stage_sum,c.locked,c.form,
            c.smr_mode,c.smr_percent,c.smr_amount,c.transport_amount,c.pnr_amount,t.id AS material_tag_id
        """;
    private const string ContractFrom = " FROM dbo.contracts c JOIN @owners o ON o.id=c.id LEFT JOIN dbo.tags t ON t.[key]=c.form";
    private const string ContractOrder = " ORDER BY c.id;";
    private const string ContractsSql = ContractColumns + ContractFrom + ContractOrder;
    private const string SystemGraphColumns = "SELECT s.id,s.name,s.contract_id,s.stage_sys_src,s.smr_amount";
    private const string SystemsFrom = " FROM dbo.systems s JOIN @owners o ON o.id=s.contract_id ORDER BY s.id;";
    private const string ActsSql = """
        SELECT a.id,a.contract_id,a.signed,a.smr_amount FROM dbo.acts a
        WHERE a.contract_id IN (SELECT id FROM @owners)
            OR EXISTS (SELECT 1 FROM dbo.act_lines l JOIN dbo.positions p ON p.id=l.position_id
            JOIN dbo.systems s ON s.id=p.system_id JOIN @owners o ON o.id=s.contract_id WHERE l.act_id=a.id)
        ORDER BY a.id;
        """;
    private const string ActLinesSql = """
        SELECT l.id,l.act_id,l.position_id,l.price,l.qty,l.work_price
        FROM dbo.act_lines l WHERE l.act_id IN (SELECT id FROM dbo.acts WHERE contract_id IN (SELECT id FROM @owners))
            OR EXISTS (SELECT 1 FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
                JOIN @owners o ON o.id=s.contract_id WHERE p.id=l.position_id) ORDER BY l.id;
        """;
    // Estimate opening already has the exact owner closure in this Snapshot.
    // Build the two membership arms once instead of a correlated OR probe per
    // act/line. UNION deduplicates overlaps; the final join also excludes any
    // dangling act reference. Other graph readers and all writer checks retain
    // their established SQL and the native result columns/order are unchanged.
    private const string EstimateActsSql = """
        SELECT a.id,a.contract_id,a.signed,a.smr_amount FROM dbo.acts a
        JOIN (
            SELECT direct.id FROM dbo.acts direct JOIN @owners o ON o.id=direct.contract_id
            UNION
            SELECT l.act_id FROM dbo.act_lines l JOIN dbo.positions p ON p.id=l.position_id
            JOIN dbo.systems s ON s.id=p.system_id JOIN @owners o ON o.id=s.contract_id
        ) scope ON scope.id=a.id ORDER BY a.id;
        """;
    private const string EstimateActLinesSql = """
        SELECT l.id,l.act_id,l.position_id,l.price,l.qty,l.work_price FROM dbo.act_lines l
        JOIN (
            SELECT direct.id FROM dbo.act_lines direct JOIN dbo.acts a ON a.id=direct.act_id
            JOIN @owners o ON o.id=a.contract_id
            UNION
            SELECT linked.id FROM dbo.act_lines linked JOIN dbo.positions p ON p.id=linked.position_id
            JOIN dbo.systems s ON s.id=p.system_id JOIN @owners o ON o.id=s.contract_id
        ) scope ON scope.id=l.id ORDER BY l.id;
        """;
    private const string ObjectsSql = """
        SELECT o.id,o.archived FROM dbo.objects o WHERE o.id IN
            (SELECT c.object_id FROM dbo.contracts c JOIN @owners x ON x.id=c.id) ORDER BY o.id;
        """;
    private const string TagsSql = """
        SELECT t.id,t.[key],t.rules FROM dbo.tags t WHERE t.[key] IN
            (SELECT c.form FROM dbo.contracts c JOIN @owners x ON x.id=c.id) ORDER BY t.id;
        """;
    private static readonly SqlWriteEntity[] Entities = [SqlWriteEntity.Contract, SqlWriteEntity.System, SqlWriteEntity.Position,
        SqlWriteEntity.Act, SqlWriteEntity.ActLine, SqlWriteEntity.Object, SqlWriteEntity.Tag];

    // Canonical result shape also seals an immutable source for a later
    // equal-checkpoint Summary handoff. Custom/shared partial projections
    // are not allowed to gain that provenance merely by containing some cells.
    private static readonly string[][] NativeColumns =
    [
        ["id","name","object_id","kind","stage_of","stage_rest","stage_sum","locked","form","smr_mode",
            "smr_percent","smr_amount","transport_amount","pnr_amount","material_tag_id"],
        ["id","name","contract_id","stage_sys_src","smr_amount"],
        ["id","name","unit","system_id","stage_src","parent_id","out_of_kp","qty","price","purchase_price","formulas",
            "work_price","work_sell","work_cost"],
        ["id","contract_id","signed","smr_amount"],
        ["id","act_id","position_id","price","qty","work_price"],
        ["id","archived"],
        ["id","key","rules"]
    ];

    private static bool CanonicalShape(DbDataReader reader,SqlWriteEntity entity) =>
        Enumerable.Range(0,reader.FieldCount).Select(reader.GetName).SequenceEqual(NativeColumns[Array.IndexOf(Entities,entity)]);

    // The graph statements around a caller's positions statement. Every parameter is @owner.
    internal static string BatchSql(string positionsSql, string appended = "", bool materialSystems = false, bool estimateActScope = false) =>
        OwnersSql + "\n" + (materialSystems ? ContractColumns + SqlMaterialsSnapshotRead.HeaderColumns +
            ContractFrom + SqlMaterialsSnapshotRead.HeaderJoins + ContractOrder : ContractsSql) + "\n" + SystemGraphColumns +
        (materialSystems ? ",s.parent_id,s.[order]" : "") + SystemsFrom + "\n" + positionsSql + "\n" +
        (estimateActScope ? EstimateActsSql : ActsSql) + "\n" + (estimateActScope ? EstimateActLinesSql : ActLinesSql) + "\n" +
        (materialSystems ? "" : ObjectsSql + "\n" + TagsSql) + appended;

    private const string PositionGraphColumns = "SELECT p.id,p.name,p.unit,p.system_id,p.stage_src,p.parent_id,p.out_of_kp,p.qty,p.price,p.purchase_price,p.formulas,p.work_price,p.work_sell,p.work_cost";
    private const string PositionGraphFrom = """
        FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
        JOIN @owners o ON o.id=s.contract_id
        """;
    private const string PositionGraphSql = $$"""
        {{PositionGraphColumns}}
        {{PositionGraphFrom}}
        """;
    private const string FullPositionGraph = PositionGraphSql + " ORDER BY p.id;";
    internal static readonly string Sql = BatchSql(FullPositionGraph);

    // Only the read-side Estimate cell packet uses this split. The ordinary
    // graph, writer/Undo checks, Summary/Materials projections and all other
    // result sets keep their existing statements and ownership predicates.
    // Bound the probe to 4097 bigint keys, not display rows. At <=4096, the
    // canonical join proves complete membership for every owner in the same
    // Snapshot. Read native cells by clustered key order without sorting LOBs.
    // On overflow discard the prefix and use the unchanged full statement.
    private const string EstimatePositionGraph = $$"""
        DECLARE @smallGraphPositions TABLE (id bigint NOT NULL PRIMARY KEY CLUSTERED);
        INSERT INTO @smallGraphPositions (id)
            SELECT TOP (4097) p.id {{PositionGraphFrom}} OPTION (LOOP JOIN, MAXDOP 1);
        IF @@ROWCOUNT<4097
        BEGIN
            {{PositionGraphColumns}}
            FROM @smallGraphPositions k INNER LOOP JOIN dbo.positions p ON p.id=k.id
            ORDER BY k.id OPTION (FORCE ORDER, MAXDOP 1);
        END
        ELSE
        BEGIN
            {{FullPositionGraph}}
        END;
        """;
    internal static readonly string EstimateCellSql = BatchSql(EstimatePositionGraph, estimateActScope: true);

    internal static Snapshot Read(SqlConnection conn, SqlTransaction tx, long ownerId)
    {
        using var cmd = new SqlCommand(Sql, conn, tx);
        cmd.Parameters.Add("@owner", SqlDbType.BigInt).Value = ownerId;
        using var reader = cmd.ExecuteReader();
        return Read(ownerId, reader, null, tx) ?? throw new SqlWriteDependencyException("Владелец финансового графа удалён.");
    }

    /// <summary>
    /// A caller-owned batch from <see cref="BatchSql"/>. Its positions result set carries
    /// the caller's own columns; <see cref="PositionCellOrdinals"/> names the native graph
    /// columns among them (id first, plain statement order), or is null when the caller takes
    /// only the rows and no graph. <see cref="PositionRow"/> receives every position row.
    /// </summary>
    internal sealed class SharedBatch(Action<DbDataReader>? positionRow, int[]? positionCellOrdinals, Action? positionsReady = null)
    {
        internal Action<DbDataReader>? PositionRow { get; } = positionRow;
        internal Action? PositionsReady { get; } = positionsReady;
        internal int[]? PositionCellOrdinals { get; } = positionCellOrdinals;
        internal Action<DbDataReader, SqlWriteValue?>? MaterialContractRow { get; init; }
        // Only the Materials batch appends two display-only columns to the System result.
        internal Action<DbDataReader>? MaterialSystemRow { get; init; }
    }

    internal sealed class IncompleteMaterialSystems() : InvalidOperationException("Неполный состав разделов Материалов.");

    /// <summary>
    /// Decodes the graph result sets of an open batch and leaves the reader on its last
    /// graph result set. Alone, every graph limit still fails the caller. Inside a shared
    /// batch an exhausted graph limit only withholds the graph: the caller's rows, which do
    /// not depend on it, are still delivered in full.
    /// </summary>
    internal static Snapshot? Read(long ownerId, DbDataReader reader, SharedBatch? shared, SqlTransaction? transaction = null, bool sealLinkedRead=false) =>
        Snapshot.Decode(ownerId,reader,shared,transaction,sealLinkedRead);

    private static Dictionary<SqlWriteTarget, SqlWriteValue>? ReadCells(long ownerId, DbDataReader reader,
        SharedBatch? shared, SqlTransaction? transaction, out bool ordinary, out bool other,out int[]? completeNativeCounts,out bool linkedWarmTerms)
    {
        // A shared batch without position ordinals wants only its rows: never return a
        // graph that would silently lack every position cell.
        var capture = shared is null || shared.PositionCellOrdinals is not null;
        var cells = new Dictionary<SqlWriteTarget, SqlWriteValue>();
        other = false;
        long nativeBytes = 0;
        var lost = false;
        var joinedObjects = shared?.MaterialContractRow is null ? null : new SortedDictionary<long,SqlWriteValue?>();
        var joinedTags = joinedObjects is null ? null : new SqlMaterialsSnapshotRead.HeaderTags();
        void CheckRow()
        {
            if (cells.Count > 250000) throw new SqlWriteDependencyException("Связанный финансовый граф слишком велик.");
        }
        void AddCell(SqlWriteTarget target, SqlWriteValue value)
        {
            nativeBytes += SqlWriteBinaryCodec.TargetSize(target) + SqlWriteBinaryCodec.ScalarSize(value);
            if (nativeBytes > SqlWriteBinaryCodec.MaxPayloadBytes)
                throw new SqlWriteDependencyException("Связанный финансовый граф превышает допустимый размер.");
            cells.Add(target, value);
        }
        ordinary = reader is SqlDataReader && transaction?.Connection is not null && transaction.IsolationLevel == IsolationLevel.Snapshot;
        completeNativeCounts=ordinary && shared is null ? new int[Entities.Length] : null;
        linkedWarmTerms=false;
        foreach (var entity in Entities)
        {
            if(completeNativeCounts is not null && !CanonicalShape(reader,entity)) completeNativeCounts=null;
            var entityIndex=Array.IndexOf(Entities,entity);
            if (entity == SqlWriteEntity.Tag && joinedTags is not null)
            {
                if (capture && !lost)
                    try { joinedTags.AddToGraph(CheckRow,AddCell); }
                    catch (SqlWriteDependencyException) { lost = true; }
                continue;
            }
            if (entity == SqlWriteEntity.Object && joinedObjects is not null)
            {
                // Preserve the plain graph's set order, per-row limit and native byte charge.
                // The material batch ends at ActLines; a missing join contributes no object cell.
                if (capture && !lost)
                    try
                    {
                        foreach (var (id,archived) in joinedObjects)
                            if (archived is not null) { CheckRow(); AddCell(new(entity,id,"archived"),archived); }
                    }
                    catch (SqlWriteDependencyException) { lost = true; }
                continue;
            }
            var ordinals = entity == SqlWriteEntity.Position ? shared?.PositionCellOrdinals : null;
            var systemRow = entity == SqlWriteEntity.System ? shared?.MaterialSystemRow : null;
            var contractRow = entity == SqlWriteEntity.Contract ? shared?.MaterialContractRow : null;
            if (contractRow is not null) SqlMaterialsSnapshotRead.RequireHeaderShape(reader);
            else if (entity == SqlWriteEntity.Contract && reader.FieldCount > SqlMaterialsSnapshotRead.NativeContractColumns &&
                reader.GetName(SqlMaterialsSnapshotRead.NativeContractColumns).Equals("material_transport_cost", StringComparison.OrdinalIgnoreCase))
                throw new SqlMaterialsSnapshotRead.IncompleteHeader(); // display columns must never enter a plain native graph
            // Do not truncate native evidence if a caller accidentally supplies a plain
            // systems set. Check the two trailing display-only columns once, even if empty.
            if (systemRow is not null && (reader.FieldCount != 7 ||
                !reader.GetName(5).Equals("parent_id", StringComparison.OrdinalIgnoreCase) ||
                !reader.GetName(6).Equals("order", StringComparison.OrdinalIgnoreCase)))
                throw new IncompleteMaterialSystems();
            while (reader.Read())
            {
                if (contractRow is not null)
                {
                    var (fk,archive) = SqlMaterialsSnapshotRead.HeaderObject(reader);
                    if (capture && !lost && fk.HasValue)
                    {
                        if (joinedObjects!.TryGetValue(fk.Value,out var prior) && !Equals(prior,archive))
                            throw new SqlMaterialsSnapshotRead.IncompleteHeader();
                        joinedObjects[fk.Value] = archive;
                    }
                    if (capture && !lost)
                        try { joinedTags!.Capture(reader,ownerId); }
                        catch (SqlWriteDependencyException) { lost = true; }
                    contractRow(reader,archive);
                }
                systemRow?.Invoke(reader); // independent of graph byte limits
                if (entity == SqlWriteEntity.Position && shared?.PositionRow is { } row) row(reader);
                if (!capture) continue;
                if (lost) continue;
                try
                {
                    var id = SqlInteger.ReadInt64(reader, ordinals?[0] ?? 0);
                    if (entity == SqlWriteEntity.Contract && id != ownerId) other = true;
                    if (ordinary) ordinary = OrdinarySaleRows.IndependentMember(entity, ownerId, id, reader, ordinals);
                    // Bound native evidence, including dependencies, before allocating a receipt.
                    CheckRow();
                    var count = ordinals?.Length ?? (contractRow is not null ? SqlMaterialsSnapshotRead.NativeContractColumns :
                        systemRow is null ? reader.FieldCount : reader.FieldCount - 2);
                    for (var k = 1; k < count; k++)
                    {
                        var i = ordinals?[k] ?? k;
                        var target = new SqlWriteTarget(entity, id, reader.GetName(i));
                        // Reject an oversized native LOB before allocating it. The
                        // cumulative bound counts the actual canonical evidence,
                        // rather than an estimate that rejects 10,001 ordinary rows.
                        if (!reader.IsDBNull(i) && reader.GetFieldType(i) == typeof(string))
                        {
                            var length = reader.GetChars(i, 0, null, 0, 0);
                            if (length > SqlWriteBinaryCodec.MaxTextLength || length * 2 > SqlWriteBinaryCodec.MaxPayloadBytes - nativeBytes)
                                throw new SqlWriteDependencyException("Связанный финансовый текст превышает допустимый размер.");
                        }
                        var value = SqlWriteValue.From(reader.IsDBNull(i) ? null : reader.GetValue(i));
                        AddCell(target, value);
                    }
                    if(completeNativeCounts is not null)
                    {
                        completeNativeCounts[entityIndex]+=count-1;
                        linkedWarmTerms |= entity is SqlWriteEntity.Act or SqlWriteEntity.ActLine ||
                            entity==SqlWriteEntity.Contract && (id!=ownerId || !reader.IsDBNull(4)) ||
                            entity==SqlWriteEntity.System && !reader.IsDBNull(3) ||
                            entity==SqlWriteEntity.Position && !reader.IsDBNull(4);
                    }
                }
                catch (SqlWriteDependencyException) when (shared is not null)
                {
                    lost = true;
                }
            }
            if (entity == SqlWriteEntity.Position) shared?.PositionsReady?.Invoke();
            if (entity != (joinedTags is null ? Entities[^1] : SqlWriteEntity.ActLine) && !reader.NextResult()) throw new InvalidDataException("Неполный финансовый граф.");
        }
        if (!capture || lost || !cells.ContainsKey(new(SqlWriteEntity.Contract, ownerId, "object_id"))) return null;
        return cells;
    }

    // Read-side transport only: an explicit false tag and the two exact native operands.
    // VAT, discounts, area rows, publication and pending edits are NOT authorized by this source.
    internal static OrdinarySaleRows? OrdinarySaleSource(SqlTransaction tx, SqlFinancialGraphOriginal original) =>
        OrdinarySaleRows.Open(tx, original);

    internal sealed class OrdinarySaleRows
    {
        private readonly Snapshot graph;
        private OrdinarySaleRows(Snapshot graph) => this.graph = graph;
        internal static OrdinarySaleRows? Open(SqlTransaction tx, SqlFinancialGraphOriginal original) =>
            original.Graph.IsOrdinaryReadIn(tx) && MatchesOwner(original) ? new(original.Graph) : null;

        // Position ordinals refer to the unmodified graph projection even inside
        // the wider Materials read. Fold membership while decoding, not once per row at bind time.
        internal static bool IndependentMember(SqlWriteEntity entity,long contract,long id,DbDataReader r,int[]? ordinals) =>
            entity switch
            {
                SqlWriteEntity.Contract => id == contract,
                SqlWriteEntity.Position => (ordinals?.Length ?? r.FieldCount) > 5 &&
                    r.IsDBNull(ordinals?[4] ?? 4) && r.IsDBNull(ordinals?[5] ?? 5),
                SqlWriteEntity.System => r.FieldCount > 3 && r.IsDBNull(3),
                SqlWriteEntity.Act or SqlWriteEntity.ActLine => false,
                _ => true
            };

        internal static bool MatchesOwner(SqlFinancialGraphOriginal original)
        {
            var owner = original.Identity; var graph = original.Graph;
            bool Is(SqlWriteEntity e, long id, string f, object? value) =>
                graph.Cells.TryGetValue(new(e,id,f), out var old) && old.MatchesNative(value);
            return SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(original.FixtureNonce) &&
                owner is { Schema32Fixture:true, Kind:"kp", Locked:false, StageOf:null, CompanyId:null, AgreementId:null,
                    BaseContractId:null, AnnexNumber:"", Form.Length: > 0 } && owner.ProtocolEpoch != Guid.Empty &&
                original.SummaryLink is null && graph.OwnerId == owner.ContractId && owner.ObjectId > 0 &&
                Is(SqlWriteEntity.Object,owner.ObjectId,"archived",false) &&
                Is(SqlWriteEntity.Contract,graph.OwnerId,"object_id",owner.ObjectId) &&
                Is(SqlWriteEntity.Contract,graph.OwnerId,"kind","kp") && Is(SqlWriteEntity.Contract,graph.OwnerId,"locked",false) &&
                Is(SqlWriteEntity.Contract,graph.OwnerId,"stage_rest",false) && Is(SqlWriteEntity.Contract,graph.OwnerId,"stage_of",null) &&
                Is(SqlWriteEntity.Contract,graph.OwnerId,"stage_sum",null) && Is(SqlWriteEntity.Contract,graph.OwnerId,"form",owner.Form) &&
                Is(SqlWriteEntity.Contract,graph.OwnerId,"smr_mode","sum") &&
                graph.RowRounding(owner.Form) is { Explicit:false };
        }

        internal OrdinarySaleEvidence? Capture(SqlTransaction tx,long systemId,long positionId,object? rawQty,object? rawPrice) =>
            graph.IsOrdinaryReadIn(tx) && MatchesRow(graph,systemId,positionId,rawQty,rawPrice)
                ? OrdinarySaleEvidence.Capture(graph.OwnerId,systemId,positionId,false,rawQty,rawPrice) : null;

        internal static bool MatchesRow(Snapshot graph,long systemId,long positionId,object? qty,object? price)
        {
            if (systemId <= 0 || positionId <= 0 || qty is not double || price is not double) return false;
            bool Row(string field,object? expected) => graph.Cells.TryGetValue(new(SqlWriteEntity.Position,positionId,field),
                out var actual) && actual.MatchesNative(expected);
            // The common case needs no JSON parse. Reject any other raw formula map;
            // this immutable evidence describes only an ordinary literal material row.
            return graph.Cells.TryGetValue(new(SqlWriteEntity.System,systemId,"contract_id"),out var owner) &&
                owner.MatchesNative(graph.OwnerId) && Row("system_id",systemId) && Row("parent_id",null) &&
                Row("stage_src",null) && Row("out_of_kp",false) && (Row("formulas",null) || Row("formulas","{}")) &&
                graph.Cells.TryGetValue(new(SqlWriteEntity.Position,positionId,"name"),out var name) &&
                name.Value is string text && !EstimateStatistics.IsWorkName(text) && Row("qty",qty) && Row("price",price);
        }
    }

    internal static string Digest(Snapshot graph)=>SqlWriteFingerprint.ComputeEvidence(writer=>
    {
        writer.Write(graph.OwnerId);
        foreach(var p in graph.Cells.OrderBy(p=>p.Key.Entity).ThenBy(p=>p.Key.Id).ThenBy(p=>p.Key.Field,StringComparer.Ordinal))
        {
            SqlWriteBinaryCodec.Target(writer,p.Key);SqlWriteBinaryCodec.Scalar(writer,p.Value);
        }
    });

    internal static bool Same(Snapshot expected, Snapshot actual) => ReferenceEquals(expected,actual) ||
        (TryOverlayChanges(expected, actual, out var edge) ? edge.All(c=>c.Expected.Equals(c.Desired)) : expected.OwnerId == actual.OwnerId &&
        expected.Cells.Count == actual.Cells.Count && expected.Cells.All(p => actual.Cells.TryGetValue(p.Key, out var v) && p.Value.Equals(v)));

    private static bool OwnLeafGraphOwner(Snapshot graph, SqlSectionIdentity owner, SqlWriteFeedCursor floor, bool companyNote = false) =>
        owner is { Schema32Fixture: true, Kind: "kp", Locked: false, StageOf: null, AgreementId: null,
                BaseContractId: null } && (owner.CompanyId is null || companyNote && owner.CompanyId is > 0) &&
        owner.ProtocolEpoch == floor.ProtocolEpoch && graph.OwnerId == owner.ContractId;

    private static bool IsGraphValue(Snapshot graph, SqlWriteEntity entity, long id, string field, object? value) =>
        graph.Cells.TryGetValue(new(entity, id, field), out var old) && old.MatchesNative(value);

    private static bool MatchesOwnLeaf(Snapshot graph, SqlSectionIdentity owner, SqlNoteWriteBaseline native)
    {
        bool Row(string field, object? value) => IsGraphValue(graph, SqlWriteEntity.Position, native.PositionId, field, value);
        return native is { Schema32Fixture: true, ParentId: null, StageSourceId: null, ComponentNumeric: false } &&
            native.ProtocolEpoch == owner.ProtocolEpoch && native.ContractId == graph.OwnerId &&
            native.ObjectId == owner.ObjectId && native.Form.MatchesNative(owner.Form) &&
            Row("system_id", native.SystemId) && Row("parent_id", null) && Row("stage_src", null) &&
            Row("out_of_kp", false) && Row("name", native.Name.Value) && Row("unit", native.Unit.Value) &&
            IsGraphValue(graph, SqlWriteEntity.System, native.SystemId, "contract_id", graph.OwnerId);
    }

    internal static bool HasOwnLeafTermsBasis(Snapshot graph,SqlSectionIdentity owner) =>
        HasOwnLeafTermsBasis(graph,owner,null);

    // A native system receipt changes only already present amounts/mode, never
    // membership. Collect the amount targets during the same leaf guard pass;
    // the projected graph can read those values directly without visiting all
    // position cells a second or third time. SQL still checks the exact set.
    internal static IReadOnlyList<SqlWriteTarget>? OwnUnlinkedSystemAmountTargets(Snapshot graph,SqlSectionIdentity owner)
    {
        var amounts=new List<SqlWriteTarget>();
        return HasOwnLeafTermsBasis(graph,owner,amounts)?amounts:null;
    }

    private static bool HasOwnLeafTermsBasis(Snapshot graph,SqlSectionIdentity owner,List<SqlWriteTarget>? systemAmounts)
    {
        if(!IsGraphValue(graph,SqlWriteEntity.Object,owner.ObjectId,"archived",false))return false;
        foreach(var key in graph.Cells.Keys)
        {
            if(key.Entity is SqlWriteEntity.Act or SqlWriteEntity.ActLine ||
                key.Entity==SqlWriteEntity.Contract && key.Id!=graph.OwnerId)return false;
            if(systemAmounts is null)continue;
            if((key.Entity,key.Field) is (SqlWriteEntity.Position,"stage_src") or (SqlWriteEntity.System,"stage_sys_src") &&
                graph.Cells[key].Value is not null)return false;
            if(key is {Entity:SqlWriteEntity.System,Field:"smr_amount"})systemAmounts.Add(key);
        }
        return true;
    }

    internal static bool OwnLeafTermsCurrent(Snapshot graph, SqlSectionIdentity owner, Func<bool> termsCurrent) =>
        HasOwnLeafTermsBasis(graph,owner) && termsCurrent();

    // A checked parent header publication changed no physical position. Reuse
    // its complete own-only receipt window, native nine-article pre/postimage
    // and existing terms reader; never turn this into a financial write proof
    // for a graph containing another contract, act or stage.
    internal static Snapshot? AfterOwnHeader(Snapshot graph, SqlSectionIdentity owner,
        SqlTotalsArticleOriginal before, SqlTotalsArticleOriginal fresh, SqlWriteFeedCursor floor,
        SqlWriteFeedPage page, IReadOnlyList<(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)> writes,
        string nonce, Guid session, bool percentHeader, Func<Snapshot,bool> termsCurrent)
    {
        if (!OwnLeafGraphOwner(graph,owner,floor,companyNote:owner.CompanyId is >0) ||
            !HasOwnLeafTermsBasis(graph,owner) || before.ContractId!=owner.ContractId || before.ObjectId!=owner.ObjectId ||
            before.ProtocolEpoch!=floor.ProtocolEpoch || !before.Schema32Fixture || before.StageGroup || before.Locked.Value is not false ||
            !before.Form.MatchesNative(owner.Form) || !before.SameIdentity(fresh) || !before.Locked.Equals(fresh.Locked) ||
            !before.SmrMode.Equals(fresh.SmrMode) || !before.SameStageEditability(fresh) || before.LegalHasActs || fresh.LegalHasActs ||
            (owner.CompanyId is null ? before.LegalOwner is not null : before.LegalOwner!=owner ||
                !SqlTotalsArticleCommand.CompanyClientReadback(before) || !SqlTotalsArticleCommand.CompanyClientReadback(fresh)) ||
            writes.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands || page.HasSilentJournalEntries ||
            !IsGraphValue(graph,SqlWriteEntity.Contract,owner.ContractId,"smr_mode",before.SmrMode.Value)) return null;
        var updated=before;
        var receipts=new SqlWriteReceipt[writes.Count]; var articles=new SqlTotalsArticle[writes.Count];
        for (var i=0;i<writes.Count;i++)
        {
            var (adapter,receipt)=writes[i];
            if (adapter is not SqlTotalsArticleCommand article || article.FixtureNonce!=nonce ||
                article.Intent.ProtocolEpoch!=floor.ProtocolEpoch || article.Intent.ClientSessionId!=session ||
                receipt.ClientSessionId!=session || article.Intent.OperationId!=receipt.OperationId ||
                article.Intent.RequestFingerprint!=receipt.RequestFingerprint || receipt.GeneratedIdentity is not null ||
                receipt.Changes is not [var delta] || !SqlTotalsArticlePolicy.TryFind(delta.Target.Field,out var kind) ||
                delta.Target!=before.Target(kind) || !article.CanReadOwnArticle(delta.Target.Field) ||
                !updated.Value(kind).Equals(delta.Before)) return null;
            // Same native advancement as the existing article writer/inverse.
            updated=updated.Advance(receipt); receipts[i]=receipt; articles[i]=kind;
        }
        if (!page.ProvesCellWrites(floor,receipts,articles:articles,percentHeader:percentHeader,exactFifo:true) ||
            SqlTotalsArticlePolicy.Articles.Any(kind=>!updated.Value(kind).Equals(fresh.Value(kind)))) return null;
        SqlTotalsArticle[] graphFields=[SqlTotalsArticle.PnrAmount,SqlTotalsArticle.TransportAmount,SqlTotalsArticle.SmrAmount,SqlTotalsArticle.SmrPercent];
        var changes=new List<SqlWriteChange>(graphFields.Length);
        foreach(var kind in graphFields)
        {
            var target=before.Target(kind); var old=before.Value(kind); var after=fresh.Value(kind);
            if (!graph.Cells.TryGetValue(target,out var previous) || !previous.Equals(old)) return null;
            if (!old.Equals(after)) changes.Add(new(target,old,after));
        }
        // Same immutable graph projector, with only direct header fields and
        // no linked refresh, money refresh, row edits or act writes.
        var retained=changes.Count==0 ? graph : Project(graph,changes,false,false,[]);
        return termsCurrent(retained) ? retained : null;
    }

    // A verified literal text change outside the financial graph cannot alter its
    // native cells. The caller already reread the exact own note/identity in this
    // Snapshot. Recheck the journal and the same terms as the quantity/price path;
    // keep the graph object (and its transaction provenance) unchanged.
    internal static Snapshot? AfterOwnNote(Snapshot graph, SqlSectionIdentity owner, SqlWriteFeedCursor floor,
        SqlWriteFeedPage page, SqlNoteWriteBaseline native, SqlWriteReceipt own, Func<bool> termsCurrent)
    {
        bool companyNote = native.IsIndependentCompanyRootNote && native.NoteOwner == owner;
        if (!OwnLeafGraphOwner(graph,owner,floor,companyNote) || native.Field is not ("note" or "cost_note") ||
            native.NoteOwner is { } noteOwner && noteOwner != owner || own.GeneratedIdentity is not null ||
            own.Changes is not [var delta] || delta.Target != new SqlWriteTarget(SqlWriteEntity.Position, native.PositionId, native.Field) ||
            delta.Before.Value is not (null or string) || delta.After.Value is not (null or string) ||
            delta.Before.Equals(delta.After) || !delta.After.Equals(native.OriginalNote) || graph.Cells.ContainsKey(delta.Target) ||
            !page.ProvesCellWrites(floor, [own], singleMaterialNote: native.Field == "cost_note") ||
            !MatchesOwnLeaf(graph, owner, native) || !OwnLeafTermsCurrent(graph, owner, termsCurrent)) return null;
        return graph;
    }

    // Direct unformulated native scalar on a leaf, not a financial graph writer.
    // The full guarded journal fences every other cell, but neither a cursor nor
    // a rounded display value is a native pre/postimage. Keep the old snapshot immutable.
    internal static Snapshot? AfterOwnLiteral(Snapshot graph, SqlSectionIdentity owner, SqlWriteFeedCursor floor,
        SqlWriteFeedPage page, SqlPurchasePriceOriginal native, SqlWriteReceipt own, Func<bool> termsCurrent) =>
        AfterOwnLiterals(graph, owner, floor, page, [(native, own)], termsCurrent);

    internal static Snapshot? AfterOwnLiterals(Snapshot graph, SqlSectionIdentity owner, SqlWriteFeedCursor floor,
        SqlWriteFeedPage page, (SqlPurchasePriceOriginal Native, SqlWriteReceipt Own)[] edits, Func<bool> termsCurrent)
    {
        if (!OwnLeafGraphOwner(graph,owner,floor) || edits.Length is < 1 or > SqlWriteQueueMode.MaxPendingCommands ||
            !page.ProvesCellWrites(floor, Array.ConvertAll(edits, e => e.Own))) return null;

        var changes = new SqlWriteChange[edits.Length];
        var roots = edits.Length > 1 ? new HashSet<long>() : null;
        for (var i = 0; i < edits.Length; i++)
        {
            var (native, own) = edits[i];
            bool Row(string field, object? value) => IsGraphValue(graph, SqlWriteEntity.Position, native.PositionId, field, value);
            if (roots is not null && (!roots.Add(native.PositionId) || own.ClientSessionId != edits[0].Own.ClientSessionId ||
                    page.Notifications[i].OperationId != own.OperationId ||
                    i > 0 && page.Notifications[i-1].CommitVersion >= page.Notifications[i].CommitVersion) ||
                !MatchesOwnLeaf(graph,owner,native.Identity) ||
                native.Field is not (SqlPositionNumericField.SalePrice or SqlPositionNumericField.Quantity) ||
                own.Changes is not [var formula, var amount] || amount.Target != native.Target(SqlPositionNumericPolicy.Column(native.Field)) ||
                formula.Target != native.Target("formula_" + amount.Target.Field) || formula.Before.Value is not null ||
                formula.After.Value is not null || amount.Before.Value is not double || amount.After.Value is not double ||
                amount.Before.Equals(amount.After) || !amount.After.Equals(native.Price) ||
                !Row(amount.Target.Field, amount.Before.Value) || !Row("formulas", native.Formulas.Value)) return null;
            changes[i] = new(amount.Target, amount.Before, amount.After);
        }
        if (!OwnLeafTermsCurrent(graph,owner,termsCurrent)) return null;

        return Project(graph, changes, false, false, []);
    }

    // Reuse the canonical native contract/tag projections, including the raw rules
    // and exact tag identity. Never query positions here. A changed term, extra
    // owner/tag or a missing row returns to the ordinary full reader.
    internal static readonly string LiteralTermsSql = OwnersSql + "\n" + ContractsSql + "\n" + TagsSql;
    // System-mode SMR is the sum of the native section amounts, not a row
    // price or contract scalar. Reuse the canonical graph's exact system
    // projection instead of rereading all positions, acts and act lines.
    internal static readonly string SystemLiteralTermsSql = LiteralTermsSql + "\n" + SystemGraphColumns + SystemsFrom;

    internal static bool LiteralTermsCurrent(SqlConnection conn, SqlTransaction tx, Snapshot graph, CancellationToken token) =>
        ReadLiteralTerms(conn,tx,graph,token,includeSystems:false);

    internal static bool LiteralSystemTermsCurrent(SqlConnection conn, SqlTransaction tx, Snapshot graph, CancellationToken token,
        bool allowOtherModes=false) => ReadLiteralTerms(conn,tx,graph,token,includeSystems:true,allowOtherModes:allowOtherModes);

    private static bool ReadLiteralTerms(SqlConnection conn,SqlTransaction tx,Snapshot graph,CancellationToken token,bool includeSystems,
        bool allowOtherModes=false)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        using var cmd = new SqlCommand(includeSystems ? SystemLiteralTermsSql : LiteralTermsSql, conn, tx);
        cmd.Parameters.Add("@owner", SqlDbType.BigInt).Value = graph.OwnerId;
        using var cancel = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        return DecodeLiteralTermsCurrent(r,graph,token,includeSystems,allowOtherModes);
    }

    internal static bool DecodeLiteralTermsCurrent(System.Data.Common.DbDataReader r,Snapshot graph,CancellationToken token,
        bool includeSystems=false,bool allowOtherModes=false)
    {
        bool MatchesRow(SqlWriteEntity entity,long id) =>
            r.Read() && SqlInteger.ReadInt64(r,0)==id && MatchesTermCells(r,graph,entity,id) && !r.Read();

        token.ThrowIfCancellationRequested();
        if (!MatchesRow(SqlWriteEntity.Contract, graph.OwnerId) || !r.NextResult() ||
            !graph.Cells.TryGetValue(new(SqlWriteEntity.Contract, graph.OwnerId, "material_tag_id"), out var tag) ||
            !(tag.Value is null ? !r.Read() : tag.Value is long id && MatchesRow(SqlWriteEntity.Tag,id))) return false;
        if(!includeSystems) return !r.NextResult();
        if (!(IsGraphValue(graph,SqlWriteEntity.Contract,graph.OwnerId,"smr_mode","systems") || allowOtherModes &&
            graph.Cells.GetValueOrDefault(new(SqlWriteEntity.Contract,graph.OwnerId,"smr_mode"))?.Value is ("sum" or "pos" or "percent")) ||
            !r.NextResult() || r.FieldCount!=5 ||
            !Enumerable.Range(0,5).Select(r.GetName).SequenceEqual(new[]{"id","name","contract_id","stage_sys_src","smr_amount"}))
            return false;
        // Exact full native membership, never just the rounded SUM. Reject
        // missing/extra systems, peer edits, NULL/zero and adjacent FLOAT bits.
        var remaining=graph.Cells.Keys.Where(key=>key.Entity==SqlWriteEntity.System).Select(key=>key.Id).ToHashSet();
        while(r.Read())
        {
            token.ThrowIfCancellationRequested();
            if(r.IsDBNull(0))return false;
            long system=SqlInteger.ReadInt64(r,0);
            if(system<=0 || !remaining.Remove(system) ||
                !IsGraphValue(graph,SqlWriteEntity.System,system,"contract_id",graph.OwnerId) ||
                !IsGraphValue(graph,SqlWriteEntity.System,system,"stage_sys_src",null) ||
                !MatchesTermCells(r,graph,SqlWriteEntity.System,system))return false;
        }
        return remaining.Count==0 && !r.NextResult();
    }

    private static bool MatchesTermCells(DbDataReader r,Snapshot graph,SqlWriteEntity entity,long id)
    {
        for(var i=1;i<r.FieldCount;i++)
        {
            if(!graph.Cells.TryGetValue(new(entity,id,r.GetName(i)),out var old)) return false;
            if(!r.IsDBNull(i) && r.GetFieldType(i)==typeof(string) &&
                (old.Value is not string text || r.GetChars(i,0,null,0,0)!=text.Length)) return false;
            if(!old.MatchesNative(r.IsDBNull(i)?null:r.GetValue(i))) return false;
        }
        return true;
    }

    // Same native terms and ownership as the complete financial graph,
    // but no second position SELECT, mapping or allocation of its cells.
    // The caller must separately prove the original native graph and the
    // unchanged completed owner checkpoint before invoking this decoder.
    internal static readonly string WarmLinkedTermsSql=OwnersSql+"\n"+ContractsSql+"\n"+SystemGraphColumns+SystemsFrom+
        "\n"+ActsSql+"\n"+ActLinesSql+"\n"+ObjectsSql+"\n"+TagsSql;

    internal static bool WarmLinkedTermsCurrent(SqlConnection conn,SqlTransaction tx,Snapshot graph,CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        using var cmd=new SqlCommand(WarmLinkedTermsSql,conn,tx);
        cmd.Parameters.Add("@owner",SqlDbType.BigInt).Value=graph.OwnerId;
        using var cancel=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        return DecodeWarmLinkedTermsCurrent(reader,graph,token);
    }

    internal static bool DecodeWarmLinkedTermsCurrent(DbDataReader reader,Snapshot graph,CancellationToken token,bool positionTail=false)
    {
        // A genuine native decoder already counted the exact membership
        // while reading it; do not rescan all position cells at opening.
        var counts=new int[Entities.Length];
        if(graph.HasCompleteNativeSnapshot)
        {
            for(var i=0;i<Entities.Length;i++) counts[i]=graph.NativeCellCount(i);
            if(positionTail)StartupTrace.Mark("linked_terminal_native_shape_counts");
        }
        else if(graph.TryCopyCheckedShapeCounts(counts))
        {
            // Every current native row/field below is still independently
            // matched; only this redundant full projected key recount is gone.
            if(positionTail)StartupTrace.Mark("linked_terminal_projected_shape_counts_reused");
        }
        else
        {
            if(positionTail)StartupTrace.Mark("linked_terminal_projected_shape_count_scan");
            foreach(var key in graph.Cells.Keys)
            {
                token.ThrowIfCancellationRequested();
                if(key.Entity!=SqlWriteEntity.Position)
                {
                    var index=Array.IndexOf(Entities,key.Entity);
                    if(index<0) return false;
                    counts[index]++;
                }
            }
        }
        for(var i=0;i<Entities.Length;i++)
        {
            var entity=Entities[i];
            if(entity==SqlWriteEntity.Position) continue;
            if(i!=0 && !reader.NextResult() || !CanonicalShape(reader,entity)) return false;
            var ids=new HashSet<long>();var count=0;
            while(reader.Read())
            {
                token.ThrowIfCancellationRequested();
                if(reader.IsDBNull(0)) return false;
                var id=SqlInteger.ReadInt64(reader,0);
                if(id<=0 || !ids.Add(id) || !MatchesTermCells(reader,graph,entity,id)) return false;
                count+=reader.FieldCount-1;
                if(count>counts[i]) return false;
            }
            if(count!=counts[i]) return false;
        }
        return reader.NextResult()==positionTail;
    }

    // Full existing linked native terms, then ONLY the actual affected
    // positions of the confirmed graph (same columns and exact raw decoder).
    internal const int MaxLinkedTerminalPositions=64;
    internal static bool LinkedTerminalCurrent(SqlConnection conn,SqlTransaction tx,Snapshot graph,
        IReadOnlySet<long> ids,CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        if(ids.Count is <1 or >MaxLinkedTerminalPositions || ids.Any(id=>id<=0))return false;
        using var cmd=new SqlCommand {Connection=conn,Transaction=tx};
        cmd.Parameters.Add("@owner",SqlDbType.BigInt).Value=graph.OwnerId;
        var names=ids.Order().Select((id,i)=>
        {
            var name="@changed"+i;cmd.Parameters.Add(name,SqlDbType.BigInt).Value=id;return name;
        });
        cmd.CommandText=WarmLinkedTermsSql+"\n"+PositionGraphSql+" WHERE p.id IN ("+string.Join(",",names)+") ORDER BY p.id;";
        using var cancel=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        return DecodeLinkedTerminalCurrent(reader,graph,ids,token);
    }

    internal static bool DecodeLinkedTerminalCurrent(DbDataReader reader,Snapshot graph,
        IReadOnlySet<long> ids,CancellationToken token)
    {
        if(!DecodeWarmLinkedTermsCurrent(reader,graph,token,positionTail:true) ||
            !CanonicalShape(reader,SqlWriteEntity.Position))return false;
        var remaining=ids.ToHashSet();
        while(reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if(reader.IsDBNull(0))return false;
            var id=SqlInteger.ReadInt64(reader,0);
            if(!remaining.Remove(id) || !MatchesTermCells(reader,graph,SqlWriteEntity.Position,id))return false;
        }
        return remaining.Count==0 && !reader.NextResult();
    }

    // Direct changes include the caller's exact formulas. Single-cell null price
    // writes 0 to acts; price-like mass copy writes SQL NULL. Keep that distinction.
    internal static Snapshot Project(Snapshot before, IReadOnlyList<SqlWriteChange> direct,
        bool nullActPriceIsZero, bool refreshLinked,
        IReadOnlyList<SqlServerStages.StageMoneyRefresh> money, IReadOnlySet<long>? linkedSourceIds=null) =>
        ProjectCore(before,direct,nullActPriceIsZero,refreshLinked,linkedSourceIds,money);

    // In command preparation the money planner must see the exact postimage of the direct
    // and linked writes. Those writes need run only once, in this call's private map.
    internal static Snapshot ProjectPlanned(Snapshot before, IReadOnlyList<SqlWriteChange> direct,
        bool nullActPriceIsZero, bool refreshLinked, IReadOnlySet<long>? linkedSourceIds=null) =>
        ProjectCore(before,direct,nullActPriceIsZero,refreshLinked,linkedSourceIds,refreshLinked ? null : []);

    private static Snapshot ProjectCore(Snapshot before, IReadOnlyList<SqlWriteChange> direct,
        bool nullActPriceIsZero, bool refreshLinked, IReadOnlySet<long>? linkedSourceIds,
        IReadOnlyList<SqlServerStages.StageMoneyRefresh>? money)
    {
        var result = before.Cells.ToDictionary(p => p.Key, p => p.Value);
        object? Value(SqlWriteEntity e, long id, string f) => before.Cells[new(e, id, f)].Value;
        IEnumerable<long> Rows(SqlWriteEntity e, string field) => before.Cells.Keys.Where(k => k.Entity == e && k.Field == field).Select(k => k.Id);
        var linesByPosition=Rows(SqlWriteEntity.ActLine,"position_id")
            .Where(id=>Value(SqlWriteEntity.ActLine,id,"position_id") is long)
            .GroupBy(id=>(long)Value(SqlWriteEntity.ActLine,id,"position_id")!)
            .ToDictionary(g=>g.Key,g=>g.ToArray());
        foreach (var change in direct)
        {
            if (!before.Cells.TryGetValue(change.Target, out var old) || !old.Equals(change.Expected))
                throw new SqlWriteDependencyException("Исходные финансовые значения изменились.");
            result[change.Target] = change.Desired;
        }
        var prices = direct.Where(c => c.Target.Entity == SqlWriteEntity.Position && c.Target.Field == "price")
            .ToDictionary(c => c.Target.Id, c => c.Desired);
        void Lines(long position, SqlWriteValue amount, long owner)
        {
            if(!linesByPosition.TryGetValue(position,out var positionLines)) return;
            foreach (var line in positionLines)
            {
                var act = Convert.ToInt64(Value(SqlWriteEntity.ActLine, line, "act_id"));
                // Legacy source UPDATE has no owner filter: reject a foreign
                // line instead of silently excluding it from receipt/inverse.
                if (!Equals(Value(SqlWriteEntity.Act, act, "signed"), false)) continue;
                if (Convert.ToInt64(Value(SqlWriteEntity.Act, act, "contract_id")) != owner)
                    throw new SqlWriteDependencyException("Строка КС принадлежит другому договору.");
                result[new(SqlWriteEntity.ActLine, line, "price")] = amount;
            }
        }
        foreach (var p in prices) Lines(p.Key,
            nullActPriceIsZero && p.Value.Value is null ? SqlWriteValue.From(0d) : p.Value, before.OwnerId);
        ProjectWork(before, result, direct, nullActPriceIsZero);
        if (refreshLinked)
        {
            foreach (var position in Rows(SqlWriteEntity.Position, "stage_src"))
            {
                if (Value(SqlWriteEntity.Position, position, "stage_src") is not long source || !prices.TryGetValue(source, out var price) ||
                    linkedSourceIds is not null && !linkedSourceIds.Contains(source)) continue;
                var system = Convert.ToInt64(Value(SqlWriteEntity.Position, position, "system_id"));
                var stage = Convert.ToInt64(Value(SqlWriteEntity.System, system, "contract_id"));
                var full = before.OwnerId;
                bool False(SqlWriteEntity e, long id, string f) => Equals(Value(e, id, f), false);
                var obj = Convert.ToInt64(Value(SqlWriteEntity.Contract, full, "object_id"));
                if (!Equals(Value(SqlWriteEntity.Contract, full, "kind"), "kp") || Value(SqlWriteEntity.Contract, full, "stage_of") is not null ||
                    !False(SqlWriteEntity.Contract, full, "locked") || !False(SqlWriteEntity.Object, obj, "archived") ||
                    !Equals(Value(SqlWriteEntity.Contract, stage, "stage_of"), full) ||
                    !Equals(Value(SqlWriteEntity.Contract, stage, "object_id"), obj) ||
                    !Equals(Value(SqlWriteEntity.Contract, stage, "kind"), "kp") || Value(SqlWriteEntity.Contract, stage, "stage_sum") is not null) continue;
                var rest = Value(SqlWriteEntity.Contract, stage, "stage_rest");
                if (!(Equals(rest, false) && False(SqlWriteEntity.Contract, stage, "locked") || Equals(rest, true) &&
                    !Rows(SqlWriteEntity.Act, "contract_id").Any(id => Equals(Value(SqlWriteEntity.Act, id, "contract_id"), stage)))) continue;
                var old = Value(SqlWriteEntity.Position, position, "price");
                // SQL <> is UNKNOWN when either operand is NULL.
                if (old is not double oldPrice || price.Value is not double newPrice || oldPrice == newPrice ||
                    Value(SqlWriteEntity.Position, source, "stage_src") is not null) continue;
                result[new(SqlWriteEntity.Position, position, "price")] = price;
                Lines(position, price, stage);
            }
        }
        if (money is null)
        {
            RequireSameMembershipCount(); // same check as the former intermediate projection
            money = PlanMoney(before.OwnerId,result); // fully materialized before touching any planned amount
        }
        foreach (var plan in money)
        {
            if (plan.Smr is double smr) result[new(SqlWriteEntity.Contract, plan.StageId, "smr_amount")] = SqlWriteValue.From(smr);
            result[new(SqlWriteEntity.Contract, plan.StageId, "transport_amount")] = SqlWriteValue.From(plan.Transport);
            result[new(SqlWriteEntity.Contract, plan.StageId, "pnr_amount")] = SqlWriteValue.From(plan.Pnr);
            if (plan.TerminalSystems is not null)
                foreach (var s in plan.TerminalSystems) result[new(SqlWriteEntity.System, s.Key, "smr_amount")] = s.Value.Amount;
        }
        RequireSameMembershipCount();
        return new(before.OwnerId, result);

        void RequireSameMembershipCount()
        {
            if (result.Count != before.Cells.Count) throw new SqlWriteDependencyException("Изменился состав финансового графа.");
        }
    }

    internal static IReadOnlyList<SqlWriteChange> Changes(Snapshot before, Snapshot after)
    {
        if (ReferenceEquals(before, after)) return [];
        if (TryOverlayChanges(before, after, out var edge)) return edge.Where(c=>!c.Expected.Equals(c.Desired)).ToArray();
        if (!Snapshot.SameMembership(before,after))
            throw new SqlWriteDependencyException("Изменился состав финансового графа.");
        return before.Cells.Where(p => !p.Value.Equals(after.Cells[p.Key]))
            .Select(p => new SqlWriteChange(p.Key, p.Value, after.Cells[p.Key])).ToArray();
    }

    // Call before inverse journal; call VerifyRestored after inverse journal.
    internal static void Restore(SqlConnection conn, SqlTransaction tx, Snapshot before, Snapshot terminal,
        long? estimateRootQuantity = null)
    {
        if (!Same(terminal, Read(conn, tx, before.OwnerId))) throw new SqlWriteDependencyException("Связанные суммы изменились после записи.");
        RestoreChanges(conn,tx,before,terminal,estimateRootQuantity);
    }

    // The full writer checks its graph before calling this existing DML; the
    // addressed purchase has independently checked its exact native proof.
    internal static void RestoreChanges(SqlConnection conn, SqlTransaction tx, Snapshot before, Snapshot terminal,
        long? estimateRootQuantity = null)
    {
        var changes=Changes(before, terminal);
        if (estimateRootQuantity is long root)
        {
            if (changes.Any(c=>c.Target.Entity!=SqlWriteEntity.Position || c.Target.Id!=root ||
                c.Target.Field is not ("qty" or "formulas")))
                throw new SqlWriteDependencyException("Изменения вне исходной строки количества.");
            // Restore the exact raw pair in one mutation, like SaveCellCore.
            // Replaying the input text would normalize historical NULL/JSON.
            if (changes.Count==0) return;
            using var restore=new SqlCommand("UPDATE dbo.positions SET qty=@qty,formulas=@map WHERE id=@root",conn,tx);
            restore.Parameters.Add("@root",SqlDbType.BigInt).Value=root;
            restore.Parameters.Add("@qty",SqlDbType.Float).Value=before.Cells[new(SqlWriteEntity.Position,root,"qty")].Value??DBNull.Value;
            restore.Parameters.Add("@map",SqlDbType.NVarChar,-1).Value=before.Cells[new(SqlWriteEntity.Position,root,"formulas")].Value??DBNull.Value;
            if (SqlDmlCount.Execute(restore)!=1) throw new DBConcurrencyException("Исчезла исходная строка количества.");
            return;
        }
        foreach (var group in changes.GroupBy(c=>(c.Target.Entity,c.Target.Field)))
        {
            var table = group.Key switch
            {
                (SqlWriteEntity.Position, "price" or "purchase_price" or "formulas" or "work_price" or "work_sell" or "work_cost") => "positions",
                (SqlWriteEntity.ActLine, "price" or "work_price") => "act_lines",
                (SqlWriteEntity.Act, "smr_amount") => "acts",
                (SqlWriteEntity.Contract, "smr_amount" or "transport_amount" or "pnr_amount") => "contracts",
                (SqlWriteEntity.System, "smr_amount") => "systems",
                _ => throw new SqlWriteDependencyException("Недопустимый финансовый inverse.")
            };
            foreach(var chunk in group.Chunk(500))
            {
                using var cmd=new SqlCommand {Connection=conn,Transaction=tx};
                var values=new string[chunk.Length];
                for(var i=0;i<chunk.Length;i++)
                {
                    values[i]=$"(@id{i},@v{i})";
                    cmd.Parameters.Add("@id"+i,SqlDbType.BigInt).Value=chunk[i].Target.Id;
                    cmd.Parameters.Add("@v"+i,group.Key.Field=="formulas"?SqlDbType.NVarChar:SqlDbType.Float).Value=chunk[i].Expected.Value??DBNull.Value;
                }
                cmd.CommandText=$"UPDATE t SET [{group.Key.Field}]=v.amount FROM dbo.{table} t JOIN (VALUES "+string.Join(",",values)+") v(id,amount) ON v.id=t.id";
                if(SqlDmlCount.Execute(cmd)!=chunk.Length) throw new DBConcurrencyException("Исчезла строка финансового inverse.");
            }
        }
    }

    internal static void VerifyRestored(SqlConnection conn, SqlTransaction tx, Snapshot before)
    {
        if (!Same(before, Read(conn, tx, before.OwnerId))) throw new SqlWriteDependencyException("Не подтверждено точное восстановление финансового графа.");
    }
}
