using System.Data;
using System.Data.Common;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public enum SqlCostGroupMode { System, Same, Supplier, SupplierSame, EstimateSame, EstimateCatalog, SummaryAll }

/// <summary>Frozen top-row group membership. An owned filtered Summary selector
/// keeps its displayed write subset separate from the complete group evidence.
/// Never infer full membership from just the selected IDs; compare with the caller-owned Snapshot.
/// Current v2 candidate still excludes linked/child/procurement targets.
/// All future identity, membership and supplier writers MUST take the contract
/// Membership scope exclusively before a change that can alter these groups.</summary>
public sealed class SqlCostGroupOriginal
{
    private const int MaxKeyChars = 4096;
    private const int MaxScannedRows = 100_000;
    public long ContractId { get; }
    public Guid ProtocolEpoch { get; private set; }
    public SqlCostGroupMode Mode { get; }
    public long? SystemId { get; }
    public string Name { get; }
    public string Unit { get; }
    public string Supplier { get; }
    public IReadOnlyList<long> PositionIds { get; }
    internal SqlWriteExpectation Evidence { get; }
    private readonly string? estimateKey;
    private readonly bool ownedMaterials;
    private readonly bool ownedMaterialsUnsigned;
    internal bool IsOwnedMaterials => ownedMaterials;
    internal bool IsOwnedSummary { get; }
    internal bool IsCompleteOwnedSummarySystem => IsOwnedSummary && Mode==SqlCostGroupMode.System &&
        summaryFullGroupIds is null && !IsOwnedSummarySupplierWorkCost;
    // Filtered members and the full physical group have distinct immutable
    // meanings. Match both against the same captured selector (never derive
    // full membership from the displayed subset).
    internal bool MatchesOwnedSummarySystemSelection(long system,IEnumerable<long> displayedIds,IEnumerable<long> fullIds) =>
        IsOwnedSummary && Mode==SqlCostGroupMode.System && SystemId==system && !IsOwnedSummarySupplierWorkCost &&
        displayedIds.Order().SequenceEqual(PositionIds) &&
        fullIds.Order().SequenceEqual(summaryFullGroupIds??PositionIds);
    internal bool MatchesOwnedSummaryNumericSelection(SqlCostGroupMode mode,long system,string name,string unit,
        IEnumerable<long> displayedIds,IEnumerable<long> fullIds,string? supplier=null)=>
        mode==SqlCostGroupMode.System ? MatchesOwnedSummarySystemSelection(system,displayedIds,fullIds) :
        mode==SqlCostGroupMode.Supplier ? IsOwnedSummary && IsOwnedSummarySupplierWorkCost &&
            string.Equals(supplier,Supplier,StringComparison.Ordinal) && displayedIds.Order().SequenceEqual(PositionIds) &&
            fullIds.Order().SequenceEqual(summaryFullGroupIds??PositionIds) :
        (mode==SqlCostGroupMode.Same || mode==SqlCostGroupMode.SupplierSame && IsOwnedMaterialSupplierSame &&
            string.Equals(supplier,Supplier,StringComparison.Ordinal)) && IsOwnedSummary && Mode==mode && materialKeys is null &&
        !IsOwnedSummarySupplierWorkCost && MaterialsMerge.IdentityKey(name,unit)==(Name,Unit) &&
        displayedIds.Order().SequenceEqual(PositionIds) && fullIds.Order().SequenceEqual(summaryFullGroupIds??PositionIds);
    // Display-only consumer of the already captured full native selector.
    internal bool MatchesFilteredOwnedSummarySystem(long system,IEnumerable<long> displayedIds) =>
        IsOwnedSummary && Mode==SqlCostGroupMode.System && SystemId==system &&
        summaryFullGroupIds is not null && !IsOwnedSummarySupplierWorkCost &&
        displayedIds.Order().SequenceEqual(PositionIds);
    private readonly bool ownedSummaryUnsigned;
    private readonly HashSet<(string Name, string Unit)>? materialKeys;
    private readonly IReadOnlyList<long>? materialGroupIds;
    private readonly IReadOnlyList<long>? summaryFullGroupIds;
    // Historical constructor still accepts source/fact for old callers; group
    // membership depends only on the physical procurement/supplier identity.
    internal sealed record SummarySupplierMember(long? ProcurementId, long? SupplierId, string Source = "", double? InvoiceFact = null);
    private readonly IReadOnlyDictionary<long, SummarySupplierMember>? summarySupplierMembers;
    internal bool IsOwnedSummarySupplierWorkCost => Mode==SqlCostGroupMode.Supplier && summarySupplierMembers is not null;
    // The complete native supplier map owns even an undisplayed member.
    // A named work selector may share a true vacant physical material leaf
    // only after excluding its ID from that map, not from its caption.
    internal bool ExcludesOwnedSummarySupplierLeaf(long positionId)=>IsOwnedSummary && IsOwnedSummarySupplierWorkCost &&
        Supplier.Length>0 && summaryFullGroupIds is null && positionId>0 && !summarySupplierMembers!.ContainsKey(positionId);
    internal bool IsOwnedMaterialSupplierSame => IsOwnedSummary && Mode==SqlCostGroupMode.SupplierSame && summarySupplierMembers is not null;
    internal bool IsCompleteOwnedMaterialsSelector => IsOwnedSummary && summaryFullGroupIds is null && materialKeys is null &&
        (Mode==SqlCostGroupMode.Same || IsOwnedMaterialSupplierSame);
    internal bool SupportsOwnedSummaryNumericPrice(SqlPositionNumericField field) => IsOwnedSummary &&
        field is (SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice or SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell) &&
        (Mode is SqlCostGroupMode.Same or SqlCostGroupMode.System || IsOwnedMaterialSupplierSame &&
            field is (SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice));
    private readonly HashSet<string>? estimateColorKeys;
    private readonly HashSet<long>? estimateColorSystems;
    private readonly IReadOnlyList<long>? estimateColorGroupIds;
    internal bool IsOwnedEstimateColor => estimateColorKeys is not null;
    internal bool RequiresUnsigned => Mode == SqlCostGroupMode.EstimateCatalog || ownedMaterials && ownedMaterialsUnsigned ||
        IsOwnedSummary && ownedSummaryUnsigned || IsOwnedEstimateColor;

    private SqlCostGroupOriginal(long contractId, SqlCostGroupMode mode, long? systemId,
        string? name, string? unit, string? supplier, IEnumerable<long> displayedIds, bool ownedMaterials = false, bool ownedMaterialsUnsigned = true,
        (string Name, string Unit)[]? selectedMaterialKeys = null, long[]? selectedGroupIds = null,
        bool ownedSummary = false, bool summaryUnsigned = true, IEnumerable<long>? fullSummaryIds = null,
        string[]? colorKeys = null, long[]? colorSystems = null, long[]? colorGroupIds = null,
        IReadOnlyDictionary<long, SummarySupplierMember>? supplierMembers = null, bool financialSelection = false)
    {
        this.ownedMaterials = ownedMaterials;
        this.ownedMaterialsUnsigned = ownedMaterialsUnsigned;
        IsOwnedSummary = ownedSummary;
        ownedSummaryUnsigned = summaryUnsigned;
        if (mode == SqlCostGroupMode.SummaryAll && !ownedSummary)
            throw new ArgumentException("Full Summary selection requires an owned display.");
        if (contractId <= 0 || !Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(contractId));
        ArgumentNullException.ThrowIfNull(displayedIds);
        if ((colorKeys is null) != (colorSystems is null) || (colorKeys is null) != (colorGroupIds is null) ||
            colorKeys is not null && (mode != SqlCostGroupMode.EstimateSame || ownedMaterials || ownedSummary))
            throw new ArgumentException("Exact estimate color selector required.");
        var limit = colorKeys is not null ? SqlNoteWriteBatchAdapter.MaxEstimateColorPositions : financialSelection
            ? SqlPurchasePriceKeyCommand.MaxOwnedPositions : SqlPurchasePriceWriteCommand.MaxPositions;
        var ids = displayedIds.Take(limit + 1).Order().ToArray();
        if (ids.Length < 1 || ids.Length > limit ||
            ids.Any(id => id <= 0) || ids.Distinct().Count() != ids.Length)
            throw new ArgumentException("Exact distinct group of 1–32 positions required.", nameof(displayedIds));
        if ((mode == SqlCostGroupMode.System) != (systemId is > 0) ||
            mode != SqlCostGroupMode.System && systemId is not null)
            throw new ArgumentException("System group requires its exact system ID.", nameof(systemId));
        if (mode is not (SqlCostGroupMode.Same or SqlCostGroupMode.SupplierSame or SqlCostGroupMode.EstimateSame or SqlCostGroupMode.EstimateCatalog) &&
            (name is not null || unit is not null) ||
            mode is not (SqlCostGroupMode.Supplier or SqlCostGroupMode.SupplierSame) && supplier is not null)
            throw new ArgumentException("Unexpected group key.");
        if (new[] { name, unit, supplier }.Any(s => s?.Length > MaxKeyChars))
            throw new ArgumentException("Group key budget exceeded.");
        ContractId = contractId; Mode = mode; SystemId = systemId;
        (Name, Unit) = mode is SqlCostGroupMode.EstimateSame or SqlCostGroupMode.EstimateCatalog
            ? (name ?? "", unit ?? "") : MaterialsMerge.IdentityKey(name, unit);
        estimateKey = mode switch
        {
            SqlCostGroupMode.EstimateSame => EstimateGroups.Key(Name, Unit),
            SqlCostGroupMode.EstimateCatalog => Catalog.Key(Name, Unit),
            _ => null
        };
        Supplier = supplier ?? "";
        PositionIds = Array.AsReadOnly(ids);
        if (fullSummaryIds is not null)
        {
            if (!ownedSummary || mode == SqlCostGroupMode.SummaryAll)
                throw new ArgumentException("Only a filtered Summary selector can carry separate full membership.");
            var full = fullSummaryIds.Take(MaxScannedRows + 1).Order().ToArray();
            if (full.Length is < 1 or > MaxScannedRows ||
                full.Any(id => id <= 0) || full.Distinct().Count() != full.Length ||
                ids.Any(id => Array.BinarySearch(full, id) < 0))
                throw new SqlWriteDependencyException("Displayed Summary targets are not an exact subset of the full group.");
            // Preserve the established evidence encoding for a complete group.
            if (!full.SequenceEqual(ids)) summaryFullGroupIds = Array.AsReadOnly(full);
        }
        // Bind the exact group selector and membership to the operation identity.
        // This is a logical dependency, never used as a dynamic SQL identifier.
        if (selectedMaterialKeys is not null)
        {
            materialKeys = selectedMaterialKeys.ToHashSet();
            materialGroupIds = Array.AsReadOnly(selectedGroupIds!);
        }
        if (colorKeys is not null)
        {
            estimateColorKeys = colorKeys.ToHashSet(StringComparer.Ordinal);
            estimateColorSystems = colorSystems!.ToHashSet();
            estimateColorGroupIds = Array.AsReadOnly(colorGroupIds!);
        }
        summarySupplierMembers = supplierMembers;
        var emptySupplierWork=IsOwnedSummarySupplierWorkCost && Supplier.Length==0;
        var evidence = supplierMembers is not null
            ? (IsOwnedMaterialSupplierSame ? "material_supplier_same_members_v1:" : emptySupplierWork
                ? "summary_supplier_work_empty_members_v1:" : "summary_supplier_work_members_v3:") + SqlWriteFingerprint.ComputeEvidence(writer =>
            {
                if(IsOwnedMaterialSupplierSame)
                {
                    writer.Write((int)Mode);
                    SqlWriteBinaryCodec.Text(writer, Name);
                    SqlWriteBinaryCodec.Text(writer, Unit);
                }
                SqlWriteBinaryCodec.Text(writer, Supplier);
                writer.Write(ids.Length);
                foreach (var id in ids) writer.Write(id);
                writer.Write(supplierMembers.Count);
                foreach (var (position, member) in supplierMembers.OrderBy(pair => pair.Key))
                {
                    writer.Write(position);
                    if(IsOwnedMaterialSupplierSame || emptySupplierWork)
                    {
                        writer.Write(member.ProcurementId.HasValue);
                        if(member.ProcurementId is long procurement)writer.Write(procurement);
                        writer.Write(member.SupplierId.HasValue);
                        if(member.SupplierId is long supplierId)writer.Write(supplierId);
                    }
                    else
                    {
                        // Keep the historical supplier-work journal evidence byte-for-byte.
                        writer.Write(member.ProcurementId!.Value);
                        writer.Write(member.SupplierId!.Value);
                    }
                }
            })
            : colorKeys is not null
            ? "estimate_color_v1:" + SqlWriteFingerprint.ComputeEvidence(writer =>
            {
                // Canonical, bounded binary proof avoids escaping/allocating
                // thousands of identity strings in a single JSON scalar.
                writer.Write(ids.Length);
                foreach (var id in ids) writer.Write(id);
                var selectedGroups = estimateColorGroupIds!;
                var selectedKeys = colorKeys!;
                var selectedSystems = colorSystems!;
                writer.Write(selectedGroups.Count);
                foreach (var id in selectedGroups) writer.Write(id);
                writer.Write(selectedKeys.Length);
                foreach (var key in selectedKeys) SqlWriteBinaryCodec.Text(writer, key);
                writer.Write(selectedSystems.Length);
                foreach (var system in selectedSystems) writer.Write(system);
            })
            : summaryFullGroupIds is not null
            ? JsonSerializer.Serialize(new
            {
                Mode, SystemId, Name, Unit, Supplier, Ids = ids, FullIds = summaryFullGroupIds,
                Keys = selectedMaterialKeys?.Select(key => new { key.Name, key.Unit })
            })
            : selectedMaterialKeys is null
                ? JsonSerializer.Serialize(new { Mode, SystemId, Name, Unit, Supplier, Ids = ids })
                : JsonSerializer.Serialize(new
                {
                    Mode, Ids = ids, GroupIds = materialGroupIds,
                    Keys = selectedMaterialKeys.Select(key => new { key.Name, key.Unit })
                });
        Evidence = new(new(SqlWriteEntity.Contract, contractId, "display_group"), SqlWriteValue.From(evidence));
    }

    /// <summary>Only full groups captured before input are supported. Filtered
    /// Summary groups cannot be passed as a full group; membership must match SQL.</summary>
    public static SqlCostGroupOriginal Capture(SqlConnection connection, SqlTransaction transaction,
        long contractId, SqlCostGroupMode mode, IEnumerable<long> displayedIds,
        long? systemId = null, string? name = null, string? unit = null, string? supplier = null)
    {
        if (!ReferenceEquals(transaction.Connection, connection) || transaction.IsolationLevel != IsolationLevel.Snapshot)
            throw new InvalidOperationException("Displayed group requires active Snapshot.");
        var result = new SqlCostGroupOriginal(contractId, mode, systemId, name, unit, supplier, displayedIds);
        result.ProtocolEpoch = result.RequireCurrent(connection, transaction);
        return result;
    }

    // The KP selector uses its own normalization and exact displayed members.
    // The existing transactional RequireCurrent rechecks full membership.
    internal static SqlCostGroupOriginal FromOwnedEstimate(IReadOnlyList<SqlScopedNumericCell> rows, string displayedKey,
        SqlCostGroupMode mode = SqlCostGroupMode.EstimateSame)
    {
        if (rows.Count < 2 || mode is not (SqlCostGroupMode.EstimateSame or SqlCostGroupMode.EstimateCatalog))
            throw new ArgumentException("Exact displayed KP group required.");
        var first = rows[0].Identity;
        var result = new SqlCostGroupOriginal(first.ContractId, mode, null,
            first.Name.Value as string, first.Unit.Value as string, null, rows.Select(row => row.PositionId), financialSelection: true)
        { ProtocolEpoch = first.ProtocolEpoch };
        if (result.estimateKey != displayedKey)
            throw new SqlWriteDependencyException("Displayed KP group key changed.");
        result.RequireOwnedEstimateTargets(rows);
        return result;
    }

    internal void RequireOwnedEstimateTargets(IReadOnlyList<SqlScopedNumericCell> rows)
    {
        if (IsOwnedEstimateColor || Mode is not (SqlCostGroupMode.EstimateSame or SqlCostGroupMode.EstimateCatalog) || ProtocolEpoch == Guid.Empty ||
            !rows.Select(row => row.PositionId).Order().SequenceEqual(PositionIds) ||
            rows.Any(row => !row.Identity.Schema32Fixture || row.ContractId != ContractId ||
                row.Identity.ProtocolEpoch != ProtocolEpoch ||
                !Matches(row.Identity.SystemId, row.Identity.Name.Value as string, row.Identity.Unit.Value as string, null)))
            throw new SqlWriteDependencyException("Numeric originals do not exactly cover the displayed KP group.");
    }

    // A Same group never owns a filtered subset or a catalog/color selector.
    // Use the exact persisted selector and its entire original membership.
    internal bool MatchesOwnedEstimateNumericSelection(string key,IEnumerable<long> displayedIds,IEnumerable<long> fullIds) =>
        Mode==SqlCostGroupMode.EstimateSame && !IsOwnedEstimateColor && !IsOwnedSummary && !IsOwnedMaterials &&
        ProtocolEpoch!=Guid.Empty && string.Equals(estimateKey,key,StringComparison.Ordinal) &&
        displayedIds.Order().SequenceEqual(PositionIds) && fullIds.Order().SequenceEqual(PositionIds);

    // Full unfiltered "same" group, using MaterialsMerge rather than the KP
    // normalizer. Displayed IDs and values are frozen before input is admitted;
    // RequireCurrent rechecks the full membership under the shared contract fence.
    internal static SqlCostGroupOriginal FromOwnedMaterials(IReadOnlyList<SqlScopedNumericCell> rows,
        string name, string unit)
    {
        var result = FromOwnedMaterialIdentities(rows.Select(row => row.Identity).ToArray(), name, unit,
            requiresUnsigned: rows.Any(row => row.Field != SqlPositionNumericField.PurchasePrice),
            maxPositions: SqlPurchasePriceKeyCommand.MaxOwnedPositions);
        result.RequireOwnedTargets(rows);
        return result;
    }

    internal static SqlCostGroupOriginal FromOwnedMaterialNotes(IReadOnlyList<SqlNoteWriteBaseline> rows,
        string name, string unit)
    {
        var result = FromOwnedMaterialIdentities(rows, name, unit, requiresUnsigned: false);
        result.RequireOwnedMaterialNotes(rows);
        return result;
    }

    // One membership scan for a union of complete displayed groups, plus any
    // explicitly selected independent rows. The normal adapter still proves
    // every target's exact original and identity, including explicit rows.
    internal static SqlCostGroupOriginal FromOwnedMaterials(IReadOnlyList<SqlScopedNumericCell> rows,
        IEnumerable<(string Name, string Unit)> groups)
    {
        var result = FromOwnedMaterialSelection(rows.Select(row => row.Identity).ToArray(), groups,
            requiresUnsigned: rows.Any(row => row.Field != SqlPositionNumericField.PurchasePrice),
            maxPositions: SqlPurchasePriceKeyCommand.MaxOwnedPositions);
        result.RequireOwnedTargets(rows);
        return result;
    }

    internal static SqlCostGroupOriginal FromOwnedMaterialNotes(IReadOnlyList<SqlNoteWriteBaseline> rows,
        IEnumerable<(string Name, string Unit)> groups)
    {
        var result = FromOwnedMaterialSelection(rows, groups, requiresUnsigned: false);
        result.RequireOwnedMaterialNotes(rows);
        return result;
    }

    // Supplier-keyed regrouping is not an invariant selector: keep both
    // phases and the unchanged peers under the existing Membership fence.
    internal sealed class SupplierTransition
    {
        internal sealed record Member(long Id, long System, long? Procurement, string Name, string Unit,
            long? SupplierId, string Supplier);
        private readonly long contract, owner;
        private readonly Guid epoch;
        private readonly bool locked;
        private readonly bool history;
        internal sealed class BeforeInverseMembershipChangedException()
            : InvalidOperationException("Изменился точный состав групп поставщиков.");
        private readonly Dictionary<(string Name, string Unit), HashSet<string>> groups;
        private readonly HashSet<string> suppliers;
        private readonly Member[] before, after;
        private readonly HashSet<long> targets;
        internal SqlWriteExpectation Evidence { get; }

        private SupplierTransition(long contract, long owner, Guid epoch, bool locked,
            Dictionary<(string Name, string Unit), HashSet<string>> groups,
            Member[] before, Member[] after, HashSet<long> targets, bool history = false)
        {
            this.contract = contract; this.owner = owner; this.epoch = epoch; this.locked = locked; this.groups = groups;
            suppliers = groups.Values.SelectMany(values => values).ToHashSet(StringComparer.Ordinal);
            this.history = history;
            this.before = before; this.after = after; this.targets = targets;
            // Keep the existing single-key journal evidence shape. The multi-key
            // witness is canonical and includes all groups in one atomic intent.
            var evidence = groups.Count == 1
                ? JsonSerializer.Serialize(new { Name = groups.Keys.Single().Name, Unit = groups.Keys.Single().Unit, Before = before, After = after })
                : JsonSerializer.Serialize(new { Groups = groups.OrderBy(g => g.Key.Name, StringComparer.Ordinal)
                    .ThenBy(g => g.Key.Unit, StringComparer.Ordinal)
                    .Select(g => new { g.Key.Name, g.Key.Unit, Suppliers = g.Value.Order(StringComparer.Ordinal).ToArray() }).ToArray(),
                    Before = before, After = after });
            Evidence = new(new(SqlWriteEntity.Contract, contract, "display_group"), SqlWriteValue.From(evidence));
        }

        private bool Includes(string name, string unit, string supplier) =>
            groups.TryGetValue(MaterialsMerge.IdentityKey(name, unit), out var names) && names.Contains(supplier);

        internal static SupplierTransition Create(IReadOnlyList<SqlProcurementFieldOriginal> rows,
            IReadOnlySet<long> changed, string source, SqlSupplierChoice? desired, bool allowPartialSource = false)
        {
            if (rows.Count is < 1 or > SqlProcurementFieldCommand.MaxOwnedPositions ||
                changed.Count == 0 || rows.Select(r => r.PositionId).Distinct().Count() != rows.Count)
                throw new SqlWriteDependencyException("Недоступен полный исходный состав групп поставщиков.");
            var first = rows[0];
            var members = ReadMembers(rows);
            return Create(first.ContractId, first.Identity.ObjectId, first.ProtocolEpoch, members, changed, source, desired,
                allowPartialSource, first.DocumentLocked);
        }

        private static Member[] ReadMembers(IReadOnlyList<SqlProcurementFieldOriginal> rows)
        {
            var first = rows[0];
            return rows.Select(r =>
            {
                if (r.Field != SqlProcurementField.Supplier || r.ContractId != first.ContractId ||
                    r.Identity.ObjectId != first.Identity.ObjectId || r.ProtocolEpoch != first.ProtocolEpoch ||
                    r.NativeParentId is not null || r.LegalOutOfKp == true ||
                    r.Identity.Name.Value is not string name || r.Identity.Unit.Value is not string unit)
                    throw new SqlWriteDependencyException("Изменился исходный состав поставщиков.");
                return new Member(r.PositionId, r.Identity.SystemId, r.ProcurementId, name, unit,
                    r.Value.Value is long id ? id : null, r.SupplierName ?? "");
            }).ToArray();
        }

        internal static SupplierTransition CreateMultiple(IReadOnlyList<SqlProcurementFieldOriginal> rows,
            IReadOnlySet<long> changed, SqlSupplierChoice? desired, IReadOnlyList<SqlMaterialSupplierAbsence>? absent = null)
        {
            absent ??= [];
            if (rows.Count < 1 || (long)rows.Count + absent.Count > SqlProcurementFieldCommand.MaxOwnedPositions)
                throw new SqlWriteDependencyException("Недоступен полный исходный состав групп поставщиков.");
            var first = rows[0];
            if (rows.Any(r => r.DocumentLocked != first.DocumentLocked))
                throw new SqlWriteDependencyException("Неоднозначное состояние подписи группы поставщиков.");
            // The unassigned group can be the source as well as the destination.
            // CreateCore admits a missing procurement only as an untouched peer.
            if (absent.Count != 0 && (first.DocumentLocked || rows.Any(r => r.LegalOwner is not null) ||
                absent.Any(p => !ExactAbsentPeer(p, first.ContractId, first.Identity.ObjectId, first.ProtocolEpoch))))
                throw new SqlWriteDependencyException("Изменился владелец строк без закупки.");
            return CreateMultiple(first.ContractId, first.Identity.ObjectId, first.ProtocolEpoch,
                [.. ReadMembers(rows), .. absent.Select(p => new Member(p.PositionId, p.SystemId, null, p.Name, p.Unit, null, ""))],
                changed, desired, first.DocumentLocked);
        }

        private static bool ExactAbsentPeer(SqlMaterialSupplierAbsence peer, long contract, long owner, Guid epoch) =>
            peer.ContractId == contract && peer.ObjectId == owner && peer.ProtocolEpoch == epoch &&
            peer.ParentId is null && !peer.Locked;

        internal static SupplierTransition CreateMultiple(long contract, long owner, Guid epoch, Member[] rows,
            IReadOnlySet<long> changed, SqlSupplierChoice? desired, bool locked = false)
        {
            if (rows.Length is < 1 or > SqlProcurementFieldCommand.MaxOwnedPositions || changed.Count == 0)
                throw new SqlWriteDependencyException("Недоступен полный исходный состав групп поставщиков.");
            var target = desired?.Name ?? "";
            var groups = rows.Where(r => changed.Contains(r.Id))
                .GroupBy(r => MaterialsMerge.IdentityKey(r.Name, r.Unit))
                .ToDictionary(g => g.Key, g => g.Select(r => r.Supplier).Append(target).ToHashSet(StringComparer.Ordinal));
            return CreateCore(contract, owner, epoch, locked, rows, changed, desired, groups);
        }

        internal static SupplierTransition Create(long contract, long owner, Guid epoch, Member[] rows,
            IReadOnlySet<long> changed, string source, SqlSupplierChoice? desired, bool allowPartialSource = false, bool locked = false)
        {
            if (rows.Length is < 1 or > SqlProcurementFieldCommand.MaxOwnedPositions ||
                rows.Any(r => changed.Contains(r.Id) ? r.Supplier != source :
                    !allowPartialSource && changed.Count > 1 && r.Supplier == source))
                throw new SqlWriteDependencyException("Неоднозначная исходная группа поставщика.");
            var key = MaterialsMerge.IdentityKey(rows[0].Name, rows[0].Unit);
            var groups = new Dictionary<(string Name, string Unit), HashSet<string>>
            {
                [key] = new([source, desired?.Name ?? ""], StringComparer.Ordinal)
            };
            return CreateCore(contract, owner, epoch, locked, rows, changed, desired, groups);
        }

        private static SupplierTransition CreateCore(long contract, long owner, Guid epoch, bool locked, Member[] rows,
            IReadOnlySet<long> changed, SqlSupplierChoice? desired,
            Dictionary<(string Name, string Unit), HashSet<string>> groups)
        {
            var target = desired?.Name ?? "";
            if (rows.Length is < 1 or > SqlProcurementFieldCommand.MaxOwnedPositions ||
                changed.Count == 0 || groups.Count == 0 || contract <= 0 || owner <= 0 || epoch == Guid.Empty ||
                desired is not null && desired.ProtocolEpoch != epoch ||
                rows.Select(r => r.Id).Distinct().Count() != rows.Length ||
                rows.Where(r => r.Procurement.HasValue).Select(r => r.Procurement).Distinct().Count() !=
                    rows.Count(r => r.Procurement.HasValue) ||
                rows.Any(r => r.Id <= 0 || r.System <= 0 || r.Procurement is <= 0 ||
                    (r.Procurement is null && (locked || changed.Contains(r.Id) || r.Supplier.Length != 0)) ||
                    r.Name.Length > MaxKeyChars || r.Unit.Length > MaxKeyChars || r.Supplier.Length > MaxKeyChars ||
                    (r.Supplier.Length == 0 ? r.SupplierId.HasValue : r.SupplierId is not > 0) ||
                    !groups.TryGetValue(MaterialsMerge.IdentityKey(r.Name, r.Unit), out var suppliers) ||
                    !suppliers.Contains(r.Supplier)) ||
                rows.Count(r => changed.Contains(r.Id)) != changed.Count ||
                rows.GroupBy(r => r.Supplier).Any(g => g.Select(r => r.SupplierId).Distinct().Count() != 1) ||
                rows.Any(r => r.Supplier == target && r.SupplierId != desired?.Id))
                throw new SqlWriteDependencyException("Неоднозначная исходная группа поставщика.");
            var before = rows.OrderBy(r => r.Id).ToArray();
            var after = before.Select(r => changed.Contains(r.Id)
                ? r with { SupplierId = desired?.Id, Supplier = target } : r).ToArray();
            return new(contract, owner, epoch, locked, groups, before, after, changed.ToHashSet());
        }

        internal SupplierTransition Reverse() => new(contract, owner, epoch, locked, groups, after, before, targets, history: true);

        // The projection and originals must have been read inside the same
        // admitted Snapshot. No separate SQL read can certify published rows.
        internal bool MatchesPublished(CostMaterialsData data,
            IReadOnlyDictionary<long, SqlProcurementFieldOriginal> originals,
            IReadOnlyDictionary<long, SqlMaterialSupplierAbsence> absent, Guid protocolEpoch,
            CancellationToken token) => MatchesPublished(data,originals,absent,protocolEpoch,token,after,requireNative:false);

        // A sparse ACK borrows the complete retained before-group from its
        // actual opening packet. Do not construct an inverse/second journal
        // digest for a read comparison; use the same matcher in both phases.
        internal bool MatchesPublishedBefore(CostMaterialsData data,
            IReadOnlyDictionary<long, SqlProcurementFieldOriginal> originals,
            IReadOnlyDictionary<long, SqlMaterialSupplierAbsence> absent, Guid protocolEpoch,
            CancellationToken token) => MatchesPublished(data,originals,absent,protocolEpoch,token,before,requireNative:true);

        private bool MatchesPublished(CostMaterialsData data,
            IReadOnlyDictionary<long, SqlProcurementFieldOriginal> originals,
            IReadOnlyDictionary<long, SqlMaterialSupplierAbsence> absent, Guid protocolEpoch,
            CancellationToken token,IReadOnlyList<Member> members,bool requireNative)
        {
            if (data.Locked != locked || protocolEpoch != epoch) return false;
            var seen = new HashSet<long>();
            var expected = members.ToDictionary(member => member.Id);
            foreach (var row in data.Positions)
            {
                token.ThrowIfCancellationRequested();
                if (row.ParentId is not null || !Includes(row.Name, row.Unit, row.Supplier))
                    continue;
                if (row.IsAreaSummary || !expected.TryGetValue(row.Id, out var member) || !seen.Add(row.Id))
                    return false;
                // The exact current supplier original and the displayed native
                // row must agree, not merely the supplier name. Older projections
                // without the raw row witness still require the existing full proof.
                if ((row.NativeCostValues is {} native ? !native.SupplierKnown || native.SupplierId!=member.SupplierId : requireNative) ||
                    requireNative && row.NativeReadValues is null) return false;
                if (member.Procurement is null)
                {
                    if (row.NativeProcurementId is not null || row.Supplier.Length != 0 || originals.ContainsKey(row.Id) ||
                        !absent.TryGetValue(row.Id, out var peer) || !ExactAbsentPeer(peer, contract, owner, epoch) ||
                        peer.PositionId != row.Id || peer.SystemId != row.SystemId || peer.Name != row.Name || peer.Unit != row.Unit ||
                        member != new Member(row.Id, row.SystemId, null, row.Name, row.Unit, null, ""))
                        return false;
                    continue;
                }
                if (!originals.TryGetValue(row.Id, out var original) ||
                    original.ContractId != contract || original.Identity.ObjectId != owner ||
                    original.ProtocolEpoch != epoch || original.LegalOutOfKp == true ||
                    original.NativeParentId is not null || original.ProcurementId != row.NativeProcurementId ||
                    original.Identity.SystemId != row.SystemId || original.Identity.Name.Value is not string name ||
                    original.Identity.Unit.Value is not string unit || name != row.Name || unit != row.Unit ||
                    (original.SupplierName ?? "") != row.Supplier ||
                    member != new Member(row.Id, row.SystemId, original.ProcurementId, name, unit,
                        original.Value.Value is long id ? id : null, row.Supplier))
                    return false;
            }
            return seen.Count == expected.Count;
        }

        internal void RequireTargets(IReadOnlyList<SqlProcurementFieldOriginal> rows, SqlSupplierChoice? desired)
        {
            var rootRows = rows.Where(r => r.NativeParentId is null).ToArray();
            if (rows.Any(r => r.ContractId != contract || r.Identity.ObjectId != owner || r.ProtocolEpoch != epoch ||
                    r.DocumentLocked != locked) ||
                rootRows.Length != targets.Count || !targets.SetEquals(rootRows.Select(r => r.PositionId)) ||
                rootRows.Any(r => !before.Contains(new Member(r.PositionId, r.Identity.SystemId, r.ProcurementId,
                    r.Identity.Name.Value as string ?? "", r.Identity.Unit.Value as string ?? "",
                    r.Value.Value is long id ? id : null, r.SupplierName ?? ""))) ||
                after.Where(r => targets.Contains(r.Id)).Any(r => r.SupplierId != desired?.Id || r.Supplier != (desired?.Name ?? "")))
                throw new SqlWriteDependencyException("Изменился исходный состав изменения поставщика.");
        }

        internal void RequireCurrent(SqlConnection conn, SqlTransaction tx, bool after, CancellationToken token)
        {
            SqlServerWorkspace.RequirePilotDatabase(conn.ConnectionString);
            if (!ReferenceEquals(tx.Connection, conn) ||
                tx.IsolationLevel is not (IsolationLevel.Snapshot or IsolationLevel.ReadCommitted))
                throw new InvalidOperationException("Active supplier transition transaction required.");
            var candidates = suppliers.Order(StringComparer.Ordinal).ToArray();
            var parameters = candidates.Select((_, index) => "@supplier" + index).ToArray();
            // SQL text contains only generated parameter identifiers, never names.
            using var cmd = new SqlCommand($"""
                SELECT TOP (@scanLimit) p.id,p.system_id,pr.id,
                    CASE WHEN DATALENGTH(p.name)<=@maxBytes THEN p.name END,
                    CASE WHEN DATALENGTH(p.unit)<=@maxBytes THEN p.unit END,
                    pr.supplier_id,CASE WHEN DATALENGTH(sup.name)<=@maxBytes THEN sup.name END,
                    pm.epoch,c.object_id,
                    CONVERT(bit,CASE WHEN DATALENGTH(p.name)>@maxBytes OR DATALENGTH(p.unit)>@maxBytes
                        OR DATALENGTH(sup.name)>@maxBytes THEN 1 ELSE 0 END)
                FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                JOIN dbo.contracts c ON c.id=sy.contract_id
                LEFT JOIN dbo.procurement pr ON pr.position_id=p.id
                LEFT JOIN dbo.suppliers sup ON sup.id=pr.supplier_id
                CROSS JOIN dbo.gmc_write_protocol pm
                WHERE pm.id=1 AND pm.protocol_version=2 AND c.id=@contract AND c.locked=@locked
                  AND p.parent_id IS NULL AND ISNULL(p.out_of_kp,0)=0
                  AND (sup.name IN ({string.Join(",", parameters)}) OR (@includeUnassigned=1 AND sup.name IS NULL))
                ORDER BY p.id;
                """, conn, tx);
            cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = contract;
            cmd.Parameters.Add("@locked", SqlDbType.Bit).Value = locked;
            cmd.Parameters.Add("@maxBytes", SqlDbType.Int).Value = MaxKeyChars * 2;
            cmd.Parameters.Add("@scanLimit", SqlDbType.Int).Value = MaxScannedRows + 1;
            for (var index = 0; index < candidates.Length; index++)
                cmd.Parameters.Add(parameters[index], SqlDbType.NVarChar, MaxKeyChars).Value = candidates[index];
            cmd.Parameters.Add("@includeUnassigned", SqlDbType.Bit).Value = suppliers.Contains("");
            using var cancellation = SqlReadCancellation.Register(cmd, token);
            using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
            RequireMembers(reader, after, token);
        }

        internal void RequireMembers(System.Data.Common.DbDataReader reader, bool after, CancellationToken token = default)
        {
            var expected = after ? this.after : before;
            var index = 0;
            var scanned = 0;
            long previous = 0;
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                var id = SqlInteger.ReadInt64(reader, 0);
                if (++scanned > MaxScannedRows || id <= previous || reader.GetGuid(7) != epoch ||
                    SqlInteger.ReadInt64(reader, 8) != owner)
                    throw new SqlWriteDependencyException("Изменился владелец или состав групп поставщиков.");
                previous = id;
                if (reader.GetBoolean(9))
                    throw new SqlWriteDependencyException("Превышен размер полей группы поставщиков.");
                string Text(int ordinal) => reader.IsDBNull(ordinal) ? "" : reader.GetString(ordinal);
                var supplier = Text(6);
                if (!suppliers.Contains(supplier)) continue;
                var name = Text(3);
                var unit = Text(4);
                if (!Includes(name, unit, supplier)) continue;
                if (reader.IsDBNull(3) || reader.IsDBNull(4))
                    throw new SqlWriteDependencyException("Изменился точный состав групп поставщиков.");
                if (index >= expected.Length || expected[index++] != new Member(id, SqlInteger.ReadInt64(reader, 1),
                        reader.IsDBNull(2) ? null : SqlInteger.ReadInt64(reader, 2),
                        name, unit, reader.IsDBNull(5) ? null : SqlInteger.ReadInt64(reader, 5), supplier))
                    throw MembershipMismatch();
            }
            if (reader.NextResult())
                throw new SqlWriteDependencyException("Изменился точный состав групп поставщиков.");
            if (index != expected.Length)
                throw MembershipMismatch();

            // Only a well-formed before-image mismatch in Undo/Redo can retire
            // that history step. After-image failures and unproved owners cannot.
            InvalidOperationException MembershipMismatch() => history && !after && scanned != 0
                ? new BeforeInverseMembershipChangedException()
                : new SqlWriteDependencyException("Изменился точный состав групп поставщиков.");
        }
    }

    internal static SqlCostGroupOriginal FromOwnedMaterialInvoiceFacts(
        IReadOnlyList<SqlProcurementFieldOriginal> rows, (string Name, string Unit) groupKey)
    {
        if (rows.Count is < 2 or > SqlPurchasePriceWriteCommand.MaxPositions ||
            rows.Any(row => !SqlProcurementFieldCommand.IsMaterialInvoiceFactOriginal(row)))
            throw new SqlWriteDependencyException("Material invoice-fact group requires existing independent root originals.");
        var identities = rows.Select(row => row.Identity).ToArray();
        var key = MaterialsMerge.IdentityKey(groupKey.Name, groupKey.Unit);
        var result = FromOwnedMaterialIdentities(identities, key.Name, key.Unit);
        result.RequireOwnedMaterialIdentities(identities);
        return result;
    }

    internal static SqlCostGroupOriginal FromOwnedMaterialSuppliers(
        IReadOnlyList<SqlProcurementFieldOriginal> rows, IEnumerable<(string Name, string Unit)> groups)
    {
        const int max = SqlProcurementFieldCommand.MaxOwnedPositions;
        if (rows.Any(row => row.Field != SqlProcurementField.Supplier || row.LegalOutOfKp == true))
            throw new SqlWriteDependencyException("Material supplier group requires in-estimate originals.");
        // The displayed group contains roots only. Explicit components have
        // their own native procurement CAS, never membership in a root group.
        var identities = rows.Where(row => row.NativeParentId is null).Select(row => row.Identity).ToArray();
        var requiresUnsigned = rows.Any(row => !row.DocumentLocked);
        var result = FromOwnedMaterialSelection(identities, groups, requiresUnsigned, max);
        result.RequireOwnedMaterialIdentities(identities);
        return result;
    }

    internal static SqlCostGroupOriginal FromOwnedMaterialSupplierRoots(
        IReadOnlyList<SqlMaterialSupplierAbsence> rows, (string Name, string Unit) displayedGroup,
        IReadOnlyList<SqlProcurementFieldOriginal>? existing = null) =>
        FromOwnedMaterialSupplierGroups(rows, [displayedGroup], existing);

    internal static SqlCostGroupOriginal FromOwnedMaterialSupplierGroups(
        IReadOnlyList<SqlMaterialSupplierAbsence> rows, IReadOnlyList<(string Name, string Unit)> groups,
        IReadOnlyList<SqlProcurementFieldOriginal>? existing = null)
    {
        existing ??= [];
        if (!SqlMaterialSupplierCreateCommand.FitsCreationScope(existing.Count, rows.Count) ||
            rows.Count + existing.Count < 2 || groups.Count == 0)
            throw new SqlWriteDependencyException("Недоступен полный состав группы закупок.");
        var first = rows[0];
        var keys = ExactMaterialSelectionKeys(groups, rows.Count + existing.Count);
        var ids = rows.Select(row => row.PositionId).Concat(existing.Select(row => row.PositionId)).Order().ToArray();
        // Keep the single-group identity/receipt unchanged. For multiple merged
        // groups use the same normalized multi-key selector as the Materials grid.
        var multiple = keys.Length > 1;
        if (multiple)
        {
            var members = rows.Select(row => MaterialsMerge.IdentityKey(row.Name, row.Unit))
                .Concat(existing.Select(row => MaterialsMerge.IdentityKey(row.Identity.Name.Value as string, row.Identity.Unit.Value as string)))
                .ToLookup(key => key);
            if (members.Count != keys.Length || keys.Any(key => members[key].Count() < 2))
                throw new SqlWriteDependencyException("Нет полного исходного состава выбранных групп.");
        }
        var result = new SqlCostGroupOriginal(first.ContractId, SqlCostGroupMode.Same, null,
            multiple ? null : keys[0].Name, multiple ? null : keys[0].Unit, null, ids, ownedMaterials: true,
            selectedMaterialKeys:multiple ? keys : null, selectedGroupIds:multiple ? ids : null,
            financialSelection: ids.Length > SqlPurchasePriceWriteCommand.MaxPositions)
        { ProtocolEpoch = first.ProtocolEpoch };
        if (result.ProtocolEpoch == Guid.Empty || rows.Any(row => row.ContractId != first.ContractId || row.ObjectId != first.ObjectId ||
            row.ProtocolEpoch != first.ProtocolEpoch || row.Locked || row.ParentId is not null ||
            !result.Matches(row.SystemId, row.Name, row.Unit, null)) ||
            existing.Any(row => row.Field != SqlProcurementField.Supplier || row.ContractId != first.ContractId ||
                row.Identity.ObjectId != first.ObjectId || row.ProtocolEpoch != first.ProtocolEpoch || row.DocumentLocked ||
                row.NativeParentId is not null || row.LegalOwner is not null || row.LegalOutOfKp == true ||
                !result.Matches(row.Identity.SystemId, row.Identity.Name.Value as string, row.Identity.Unit.Value as string, null)))
            throw new SqlWriteDependencyException("Изменился исходный состав группы закупок.");
        return result;
    }

    private static (string Name, string Unit)[] ExactMaterialSelectionKeys(IEnumerable<(string Name, string Unit)> groups, int count)
    {
        var keys = groups.Take(count / 2 + 1)
            .Select(key => MaterialsMerge.IdentityKey(key.Name, key.Unit))
            .OrderBy(key => key.Name, StringComparer.Ordinal).ThenBy(key => key.Unit, StringComparer.Ordinal).ToArray();
        if (keys.Length == 0 || keys.Length > count / 2 || keys.Distinct().Count() != keys.Length ||
            keys.Any(key => key.Name.Length > MaxKeyChars || key.Unit.Length > MaxKeyChars))
            throw new ArgumentException("Exact material group keys required.");
        return keys;
    }

    private static SqlCostGroupOriginal FromOwnedMaterialSelection(IReadOnlyList<SqlNoteWriteBaseline> rows,
        IEnumerable<(string Name, string Unit)> groups, bool requiresUnsigned,
        int maxPositions = SqlPurchasePriceWriteCommand.MaxPositions)
    {
        if (rows.Count is < 2 || rows.Count > maxPositions)
            throw new ArgumentException("Exact bounded material selection required.");
        var keys = ExactMaterialSelectionKeys(groups, rows.Count);
        // The displayed aggregate contains roots only. A component with
        // the same name/unit is an explicit target, never a group member.
        var byKey = rows.Where(row => row.ParentId is null)
            .ToLookup(row => MaterialsMerge.IdentityKey(row.Name.Value as string, row.Unit.Value as string));
        if (keys.Any(key => byKey[key].Count() < 2))
            throw new SqlWriteDependencyException("Displayed group is missing original members.");
        var groupIds = keys.SelectMany(key => byKey[key]).Select(row => row.PositionId).Order().ToArray();
        if (keys.Length == 1 && groupIds.Length == rows.Count)
            return FromOwnedMaterialIdentities(rows, keys[0].Name, keys[0].Unit, requiresUnsigned, maxPositions);
        return new SqlCostGroupOriginal(rows[0].ContractId, SqlCostGroupMode.Same, null,
            null, null, null, rows.Select(row => row.PositionId), ownedMaterials: true,
            ownedMaterialsUnsigned: requiresUnsigned, selectedMaterialKeys: keys, selectedGroupIds: groupIds,
            financialSelection: maxPositions > SqlPurchasePriceWriteCommand.MaxPositions)
        { ProtocolEpoch = rows[0].ProtocolEpoch };
    }

    private static SqlCostGroupOriginal FromOwnedMaterialIdentities(IReadOnlyList<SqlNoteWriteBaseline> rows,
        string name, string unit, bool requiresUnsigned = true, int maxPositions = SqlPurchasePriceWriteCommand.MaxPositions)
    {
        if (rows.Count is < 2 || rows.Count > maxPositions || rows.Any(row => row.ParentId is not null))
            throw new ArgumentException("Exact displayed root material group required.");
        return new SqlCostGroupOriginal(rows[0].ContractId, SqlCostGroupMode.Same, null,
            name, unit, null, rows.Select(row => row.PositionId), ownedMaterials: true, ownedMaterialsUnsigned: requiresUnsigned,
            financialSelection: maxPositions > SqlPurchasePriceWriteCommand.MaxPositions)
        { ProtocolEpoch = rows[0].ProtocolEpoch };
    }

    // Reuse the full-group selector and transactional membership scan.
    // Filtered Summary edits retain only displayed targets and carry the
    // complete original membership separately; no hidden row becomes a write target.
    // Plain numeric originals exclude procurement, hence only the empty
    // supplier group can be admitted by this existing narrow writer.
    internal static SqlCostGroupOriginal FromOwnedSummary(IReadOnlyList<SqlScopedNumericCell> rows,
        SqlCostGroupMode mode, long? systemId = null, string? name = null, string? unit = null, string? supplier = null,
        IEnumerable<long>? fullGroupIds = null)
    {
        if (rows.Count is < 1 or > SqlPurchasePriceKeyCommand.MaxOwnedPositions ||
            mode is not (SqlCostGroupMode.System or SqlCostGroupMode.Same or SqlCostGroupMode.Supplier or SqlCostGroupMode.SummaryAll))
            throw new ArgumentException("Exact displayed Summary selector required.");
        var first = rows[0].Identity;
        var result = new SqlCostGroupOriginal(first.ContractId, mode, systemId, name, unit, supplier,
            rows.Select(row => row.PositionId), ownedSummary: true,
            summaryUnsigned: rows.Any(row => SqlPositionNumericPolicy.RequiresUnsigned(row.Field)), fullSummaryIds: fullGroupIds, financialSelection: true)
        { ProtocolEpoch = first.ProtocolEpoch };
        result.RequireOwnedTargets(rows);
        return result;
    }

    internal static SqlCostGroupOriginal FromOwnedSummarySupplierWorkCost(
        IReadOnlyList<SqlScopedNumericCell> rows, string supplier,
        IReadOnlyDictionary<long, SummarySupplierMember> fullMembers)
    {
        const int max = SqlPurchasePriceKeyCommand.MaxOwnedPositions;
        if (rows.Count is < 1 or > max || fullMembers.Count is < 1 or > max ||
            supplier is null || fullMembers.Any(p => p.Key <= 0 || p.Value.ProcurementId is <=0 ||
                (supplier.Length==0 ? p.Value.SupplierId is not null : p.Value.ProcurementId is not >0 || p.Value.SupplierId is not >0)) ||
            fullMembers.Values.Where(v=>v.ProcurementId.HasValue).GroupBy(v=>v.ProcurementId).Any(g=>g.Count()!=1) ||
            fullMembers.Values.Select(v => v.SupplierId).Distinct().Count() != 1)
            throw new SqlWriteDependencyException("Exact bounded supplier group required.");
        var first = rows[0].Identity;
        var frozen = fullMembers.ToDictionary(p => p.Key, p => p.Value);
        var result = new SqlCostGroupOriginal(first.ContractId, SqlCostGroupMode.Supplier, null, null, null,
            supplier, rows.Select(row => row.PositionId), ownedSummary: true, summaryUnsigned: true,
            fullSummaryIds: frozen.Keys, supplierMembers: frozen, financialSelection: true) { ProtocolEpoch = first.ProtocolEpoch };
        result.RequireOwnedTargets(rows);
        return result;
    }

    // The full Materials group is selected by supplier AND the common name/unit
    // key. Native NULL supplier and absent procurement are distinct evidence.
    // Neither an invoice amount nor a procurement source owns an absolute price.
    internal static SqlCostGroupOriginal FromOwnedMaterialSupplierSame(IReadOnlyList<SqlScopedNumericCell> rows,
        string name,string unit,string supplier,IReadOnlyDictionary<long,SummarySupplierMember> members)
    {
        if(rows.Count is <1 or >SqlPurchasePriceKeyCommand.MaxOwnedPositions || members.Count!=rows.Count || supplier is null ||
            rows.Any(row=>row.Identity is not {ParentId:null,StageSourceId:null,ComponentNumeric:false}) ||
            members.Any(p=>p.Key<=0 || p.Value.ProcurementId is <=0 ||
                (supplier.Length==0 ? p.Value.SupplierId is not null : p.Value.SupplierId is not >0 || p.Value.ProcurementId is not >0)) ||
            members.Values.Where(m=>m.ProcurementId.HasValue).GroupBy(m=>m.ProcurementId).Any(g=>g.Count()!=1))
            throw new SqlWriteDependencyException("Exact full material supplier group required.");
        var first=rows[0].Identity;
        var result=new SqlCostGroupOriginal(first.ContractId,SqlCostGroupMode.SupplierSame,null,name,unit,supplier,
            rows.Select(row=>row.PositionId),ownedSummary:true,summaryUnsigned:true,
            supplierMembers:members.ToDictionary(p=>p.Key,p=>p.Value),financialSelection:true){ProtocolEpoch=first.ProtocolEpoch};
        result.RequireOwnedTargets(rows);
        return result;
    }

    // The toolbar and clear menu can select several "same" groups, including
    // singleton groups. The complete native membership is one shared witness.
    internal static SqlCostGroupOriginal FromOwnedSummarySameSelection(IReadOnlyList<SqlScopedNumericCell> rows,
        IEnumerable<(string Name, string Unit)> groups, IEnumerable<long>? fullGroupIds = null)
    {
        if (rows.Count is < 1 or > SqlPurchasePriceKeyCommand.MaxOwnedPositions ||
            rows[0].Field is not (SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell or
                SqlPositionNumericField.PurchasePrice or SqlPositionNumericField.SalePrice) ||
            rows.Any(row => row.Field != rows[0].Field))
            throw new ArgumentException("Exact bounded Summary price selection required.");
        var keys = groups.Take(rows.Count + 1).Select(key => MaterialsMerge.IdentityKey(key.Name, key.Unit))
            .OrderBy(key => key.Name, StringComparer.Ordinal).ThenBy(key => key.Unit, StringComparer.Ordinal).ToArray();
        if (keys.Length == 0 || keys.Length > rows.Count || keys.Distinct().Count() != keys.Length ||
            keys.Any(key => key.Name.Length > MaxKeyChars || key.Unit.Length > MaxKeyChars) ||
            !keys.ToHashSet().SetEquals(rows.Select(row =>
                MaterialsMerge.IdentityKey(row.Identity.Name.Value as string, row.Identity.Unit.Value as string))))
            throw new SqlWriteDependencyException("Displayed Summary group keys changed.");
        if (keys.Length == 1) return FromOwnedSummary(rows, SqlCostGroupMode.Same, name: keys[0].Name,
            unit: keys[0].Unit, fullGroupIds: fullGroupIds);
        var ids = rows.Select(row => row.PositionId).Order().ToArray();
        var result = new SqlCostGroupOriginal(rows[0].ContractId, SqlCostGroupMode.Same, null,
            null, null, null, ids, selectedMaterialKeys: keys, selectedGroupIds: ids, ownedSummary: true,
            summaryUnsigned: SqlPositionNumericPolicy.RequiresUnsigned(rows[0].Field),
            fullSummaryIds: fullGroupIds, financialSelection: true)
        { ProtocolEpoch = rows[0].Identity.ProtocolEpoch };
        result.RequireOwnedTargets(rows);
        return result;
    }

    internal void RequireOwnedTargets(IReadOnlyList<SqlScopedNumericCell> rows)
    {
        if (IsOwnedSummary)
        {
            if (ProtocolEpoch == Guid.Empty || rows.Count == 0 ||
                !rows.Select(row => row.PositionId).Order().SequenceEqual(PositionIds) ||
                rows.Select(row => row.Field).Distinct().Count() != 1 ||
                rows.Any(row => !row.Identity.Schema32Fixture || row.ContractId != ContractId ||
                    row.Identity.ProtocolEpoch != ProtocolEpoch ||
                    row.Field is not (SqlPositionNumericField.Quantity or SqlPositionNumericField.SalePrice or
                        SqlPositionNumericField.PurchasePrice or SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell) ||
                    !Matches(row.Identity.SystemId, row.Identity.Name.Value as string, row.Identity.Unit.Value as string,
                        summarySupplierMembers is not null ? Supplier : "") ||
                    summarySupplierMembers is not null && (!summarySupplierMembers.ContainsKey(row.PositionId) ||
                        IsOwnedSummarySupplierWorkCost && row.Field is not (SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell) ||
                        IsOwnedMaterialSupplierSame && row.Field is not (SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice))) ||
                (rows[0].Field == SqlPositionNumericField.Quantity && (Mode != SqlCostGroupMode.Same || rows.Count != 1)) ||
                RequiresUnsigned != (summarySupplierMembers is not null || rows.Any(row => SqlPositionNumericPolicy.RequiresUnsigned(row.Field))))
                throw new SqlWriteDependencyException("Originals do not exactly cover the displayed Summary selector.");
            return;
        }
        if (!ownedMaterials)
        {
            RequireOwnedEstimateTargets(rows);
            return;
        }
        if (rows.Any(row => row.Field is not (SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice)) ||
            RequiresUnsigned != rows.Any(row => row.Field != SqlPositionNumericField.PurchasePrice))
            throw new SqlWriteDependencyException("Material group requires exact price originals.");
        RequireOwnedMaterialIdentities(rows.Select(row => row.Identity).ToArray());
    }

    // KP color selection may combine full same-groups, sections and explicit
    // individual rows. Reuse the existing root membership scan once for the union.
    internal static SqlCostGroupOriginal FromOwnedEstimateColors(IReadOnlyList<SqlNoteWriteBaseline> rows,
        IEnumerable<string> groupKeys, IEnumerable<long> systemIds)
    {
        const int limit = SqlNoteWriteBatchAdapter.MaxPositions;
        var keys = groupKeys.Take(limit + 1).ToArray();
        var systems = systemIds.Take(limit + 1).ToArray();
        if (rows.Count is < 1 or > limit || keys.Length + systems.Length > limit)
            throw new ArgumentException("Exact bounded color selection required.");
        return FromOwnedEstimateColorSelection(rows, keys, systems);
    }

    // The KP palette can cover a union of whole systems and equal-name
    // groups, plus individual roots/components. Freeze the union, not the
    // currently visible/filter-matched subset. The existing root identity
    // scan and shared Membership fence protect it against entering/leaving
    // rows in both forward and inverse operations.
    internal static SqlCostGroupOriginal FromOwnedEstimateColorSelection(
        IReadOnlyList<SqlNoteWriteBaseline> rows, IEnumerable<string> groupKeys, IEnumerable<long> systemIds)
    {
        const int limit = SqlNoteWriteBatchAdapter.MaxEstimateColorPositions;
        if (rows.Count is < 1 or > limit) throw new ArgumentException("Exact estimate color targets required.");
        var keys = groupKeys.Take(limit + 1).Order(StringComparer.Ordinal).ToArray();
        var systems = systemIds.Take(limit + 1).Order().ToArray();
        if (keys.Length + systems.Length is < 1 or > limit ||
            keys.Any(key => string.IsNullOrEmpty(key) || key.Length > MaxKeyChars) ||
            keys.Distinct(StringComparer.Ordinal).Count() != keys.Length ||
            systems.Any(id => id <= 0) || systems.Distinct().Count() != systems.Length)
            throw new ArgumentException("Exact bounded estimate palette selectors required.");
        var keySet = keys.ToHashSet(StringComparer.Ordinal);
        var systemSet = systems.ToHashSet();
        var matchedKeys = new HashSet<string>(StringComparer.Ordinal);
        var groupedIds = new List<long>();
        foreach (var row in rows)
        {
            if (row.ParentId is not null) continue;
            var key = keySet.Count == 0 ? null : EstimateGroups.Key(row.Name.Value as string, row.Unit.Value as string);
            var keyMatched = key is not null && keySet.Contains(key);
            if (keyMatched) matchedKeys.Add(key!);
            if (keyMatched || systemSet.Contains(row.SystemId)) groupedIds.Add(row.PositionId);
        }
        groupedIds.Sort();
        if (!matchedKeys.SetEquals(keySet))
            throw new SqlWriteDependencyException("Displayed estimate color group is missing original members.");
        var result = new SqlCostGroupOriginal(rows[0].ContractId, SqlCostGroupMode.EstimateSame, null,
            null, null, null, rows.Select(row => row.PositionId), colorKeys: keys, colorSystems: systems, colorGroupIds: groupedIds.ToArray()) { ProtocolEpoch = rows[0].ProtocolEpoch };
        result.RequireOwnedEstimateColors(rows);
        return result;
    }

    internal void RequireOwnedEstimateColors(IReadOnlyList<SqlNoteWriteBaseline> rows)
    {
        if (!IsOwnedEstimateColor || ProtocolEpoch == Guid.Empty ||
            !rows.Select(row => row.PositionId).Order().SequenceEqual(PositionIds) ||
            rows.Any(row => !row.Schema32Fixture || row.Field != "cost_color" ||
                row.ContractId != ContractId || row.ProtocolEpoch != ProtocolEpoch) ||
            !rows.Where(row => row.ParentId is null &&
                Matches(row.SystemId, row.Name.Value as string, row.Unit.Value as string, null))
                .Select(row => row.PositionId).Order().SequenceEqual(estimateColorGroupIds!))
            throw new SqlWriteDependencyException("Originals do not exactly cover the displayed estimate color selection.");
    }

    internal void RequireOwnedMaterialNotes(IReadOnlyList<SqlNoteWriteBaseline> rows)
    {
        if (IsOwnedEstimateColor)
        {
            RequireOwnedEstimateColors(rows);
            return;
        }
        if (RequiresUnsigned || rows.Any(row => row.Field is not ("cost_note" or "cost_color")))
            throw new SqlWriteDependencyException("Material group requires exact cost formatting originals.");
        RequireOwnedMaterialIdentities(rows);
    }

    private void RequireOwnedMaterialIdentities(IReadOnlyList<SqlNoteWriteBaseline> rows)
    {
        if (!ownedMaterials || Mode != SqlCostGroupMode.Same || ProtocolEpoch == Guid.Empty ||
            rows.Count < 2 || !rows.Select(row => row.PositionId).Order().SequenceEqual(PositionIds) ||
            rows.Any(row => !row.Schema32Fixture || row.ContractId != ContractId ||
                row.ProtocolEpoch != ProtocolEpoch) ||
            !rows.Where(row => row.ParentId is null &&
                Matches(row.SystemId, row.Name.Value as string, row.Unit.Value as string, null))
                .Select(row => row.PositionId).Order().SequenceEqual(materialGroupIds ?? PositionIds))
            throw new SqlWriteDependencyException("Originals do not exactly cover the displayed materials group.");
    }

    internal bool Matches(long system, string? name, string? unit, string? supplier)
    {
        if (estimateColorKeys is not null)
            return estimateColorSystems!.Contains(system) ||
                estimateColorKeys.Count != 0 && estimateColorKeys.Contains(EstimateGroups.Key(name, unit));
        if (materialKeys is not null) return materialKeys.Contains(MaterialsMerge.IdentityKey(name, unit));
        if (Mode == SqlCostGroupMode.EstimateSame) return EstimateGroups.Key(name, unit) == estimateKey;
        if (Mode == SqlCostGroupMode.EstimateCatalog) return Catalog.Key(name, unit) == estimateKey;
        if (Mode == SqlCostGroupMode.SummaryAll) return IsOwnedSummary;
        if (Mode == SqlCostGroupMode.System) return system == SystemId;
        if (Mode is SqlCostGroupMode.Supplier or SqlCostGroupMode.SupplierSame &&
            !string.Equals(Supplier, supplier ?? "", StringComparison.Ordinal)) return false;
        return Mode == SqlCostGroupMode.Supplier || MaterialsMerge.IdentityKey(name, unit) == (Name, Unit);
    }

    internal void RequireTargets(IEnumerable<SqlPurchasePriceOriginal> originals)
    {
        var rows = originals.ToArray();
        if (IsOwnedEstimateColor || rows.Any(o => o.ContractId != ContractId || o.ProtocolEpoch != ProtocolEpoch) ||
            !rows.Select(o => o.PositionId).Order().SequenceEqual(PositionIds))
            throw new ArgumentException("Numeric originals do not exactly cover the captured group.");
    }

    internal IEnumerable<SqlWriteScopeRequest> SummarySupplierScopes()
    {
        if (summarySupplierMembers is null) yield break;
        foreach (var member in summarySupplierMembers.Values)
        {
            if(member.ProcurementId is not long procurement)continue;
            yield return new(new(SqlWriteEntity.Procurement, procurement, SqlWriteScopeRole.Membership), SqlWriteLockMode.Shared);
            yield return SqlPlainPositionRead.FieldScope(new(SqlWriteEntity.Procurement, procurement, "supplier_id"), SqlWriteLockMode.Shared);
        }
        foreach (var supplier in summarySupplierMembers.Values.Select(member => member.SupplierId).OfType<long>().Distinct())
        {
            yield return new(new(SqlWriteEntity.Supplier, supplier, SqlWriteScopeRole.Identity), SqlWriteLockMode.Shared);
            yield return SqlPlainPositionRead.FieldScope(new(SqlWriteEntity.Supplier, supplier, "name"), SqlWriteLockMode.Shared);
        }
    }

    internal Guid RequireCurrent(SqlConnection connection, SqlTransaction transaction)
    {
        using var cmd = new SqlCommand { Connection = connection, Transaction = transaction };
        cmd.CommandText = BindCurrent(cmd);
        using var reader = cmd.ExecuteReader();
        return ReadCurrentResult(reader);
    }

    // Reuse the same native membership query for pre-DML admission and the
    // terminal result of a grouped numeric mutation, under the caller's transaction.
    internal string BindCurrent(SqlCommand cmd)
    {
        var connection = cmd.Connection;
        var transaction = cmd.Transaction;
        if (connection is null || transaction is null || !ReferenceEquals(transaction.Connection, connection) ||
            transaction.IsolationLevel is not (IsolationLevel.Snapshot or IsolationLevel.ReadCommitted))
            throw new InvalidOperationException("Active group evidence transaction required.");
        SqlServerWorkspace.RequirePilotDatabase(connection.ConnectionString);
        if(HasBoundedOwnedSummarySystem) return BindOwnedSummarySystemMembership(cmd);
        // The UI's invariant .NET comparison is intentional. SQL collations
        // cannot be assumed equivalent (case, trailing spaces, Unicode).
        // A system-only palette does not depend on names or units of any
        // row to determine membership. Restrict a single-system selector in
        // SQL and avoid transferring text for any system-only selector.
        var colorSystemsOnly = IsOwnedEstimateColor && estimateColorKeys!.Count == 0;
        // With an empty selected system plus explicit rows, the original
        // scan still needs protocol evidence from the containing document.
        var scanSystem = colorSystemsOnly && estimateColorSystems!.Count == 1 && estimateColorGroupIds!.Count != 0
            ? estimateColorSystems!.Single() : SystemId;
        const string query = """
            SELECT TOP (@groupScanLimit) p.id,p.system_id,
                CASE WHEN @readNames=1 THEN p.name END,CASE WHEN @readNames=1 THEN p.unit END,sup.name,pm.epoch
            FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
            LEFT JOIN dbo.procurement pr ON @supplierDependent=1 AND pr.position_id=p.id
            LEFT JOIN dbo.suppliers sup ON sup.id=pr.supplier_id
            CROSS JOIN dbo.gmc_write_protocol pm
            WHERE pm.id=1 AND pm.protocol_version=2 AND sy.contract_id=@contract AND p.parent_id IS NULL AND ISNULL(p.out_of_kp,0)=0
              AND (@system IS NULL OR sy.id=@system)
              AND (@unsigned=0 OR EXISTS(SELECT 1 FROM dbo.contracts c WHERE c.id=sy.contract_id AND c.locked=0))
            ORDER BY p.id;
            """;
        // SummaryAll needs only IDs/epoch and can reject the first extra
        // member; other selectors retain the existing bounded identity scan.
        var allSummary = Mode == SqlCostGroupMode.SummaryAll;
        cmd.Parameters.Add("@groupScanLimit", SqlDbType.Int).Value = allSummary ? PositionIds.Count + 1 : MaxScannedRows + 1;
        cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = ContractId;
        cmd.Parameters.Add("@system", SqlDbType.BigInt).Value = (object?)scanSystem ?? DBNull.Value;
        cmd.Parameters.Add("@readNames", SqlDbType.Bit).Value = !colorSystemsOnly && !allSummary && !IsOwnedSummarySupplierWorkCost;
        cmd.Parameters.Add("@unsigned", SqlDbType.Bit).Value = RequiresUnsigned;
        cmd.Parameters.Add("@supplierDependent", SqlDbType.Bit).Value =
            Mode is SqlCostGroupMode.Supplier or SqlCostGroupMode.SupplierSame;
        return summarySupplierMembers is not null ? query.Replace("sup.name,pm.epoch",
            "sup.name,pm.epoch,pr.id,pr.supplier_id", StringComparison.Ordinal) : query;
    }

    private bool HasBoundedOwnedSummarySystem => IsOwnedSummary && Mode==SqlCostGroupMode.System &&
        SystemId is >0 && !IsOwnedSummarySupplierWorkCost && estimateColorKeys is null && materialKeys is null;

    // SQL binding only; BindCurrent still requires the caller's active
    // transaction and admitted database. A system selector ignores names,
    // units and suppliers for membership, but retains the old exact UTF-16
    // key-length refusal. No LOB values or irrelevant supplier joins in
    // the ordered result, and TOP must cover the WHOLE original group.
    internal string BindOwnedSummarySystemMembership(SqlCommand cmd)
    {
        if(!HasBoundedOwnedSummarySystem)throw new ArgumentException("Exact owned Summary system selector required.");
        cmd.Parameters.Add("@groupScanLimit",SqlDbType.Int).Value=checked((summaryFullGroupIds??PositionIds).Count+1);
        cmd.Parameters.Add("@contract",SqlDbType.BigInt).Value=ContractId;
        cmd.Parameters.Add("@system",SqlDbType.BigInt).Value=SystemId!.Value;
        cmd.Parameters.Add("@unsigned",SqlDbType.Bit).Value=RequiresUnsigned;
        cmd.Parameters.Add("@groupKeyBytes",SqlDbType.Int).Value=MaxKeyChars*2;
        return """
            SELECT TOP (@groupScanLimit) p.id,p.system_id,pm.epoch,
                CAST(CASE WHEN DATALENGTH(p.name)>@groupKeyBytes OR DATALENGTH(p.unit)>@groupKeyBytes
                    THEN 1 ELSE 0 END AS bit) AS oversized_key
            FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
            CROSS JOIN dbo.gmc_write_protocol pm
            WHERE pm.id=1 AND pm.protocol_version=2 AND sy.contract_id=@contract AND p.parent_id IS NULL AND ISNULL(p.out_of_kp,0)=0
              AND sy.id=@system
              AND (@unsigned=0 OR EXISTS(SELECT 1 FROM dbo.contracts c WHERE c.id=sy.contract_id AND c.locked=0))
            ORDER BY p.id;
            """;
    }

    internal Guid ReadCurrentResult(DbDataReader reader)
    {
        var bounded=HasBoundedOwnedSummarySystem;
        if (reader.FieldCount != (bounded ? 4 : summarySupplierMembers is not null ? 8 : 6))
            throw new InvalidDataException("Unexpected cost group result shape.");
        var colorSystemsOnly = IsOwnedEstimateColor && estimateColorKeys!.Count == 0;
        var expectedIds = estimateColorGroupIds ?? summaryFullGroupIds ?? materialGroupIds ?? PositionIds;
        var index = 0;
        var scanned = 0;
        long previous = 0;
        Guid? epoch = null;
        while (reader.Read())
        {
            var id = SqlInteger.ReadInt64(reader, 0);
            if (++scanned > MaxScannedRows || id <= previous)
                throw new SqlWriteDependencyException("Ambiguous or oversized group membership.");
            previous = id;
            var actualEpoch = reader.GetGuid(bounded?2:5);
            epoch ??= actualEpoch;
            if (actualEpoch == Guid.Empty || epoch != actualEpoch || ProtocolEpoch != Guid.Empty && ProtocolEpoch != actualEpoch)
                throw new SqlWriteDependencyException("Group protocol epoch changed.");
            string Text(int ordinal)
            {
                if (reader.IsDBNull(ordinal)) return "";
                if (reader.GetChars(ordinal, 0, null, 0, 0) > MaxKeyChars)
                    throw new SqlWriteDependencyException("Group identity text budget exceeded.");
                return reader.GetString(ordinal);
            }
            var system = SqlInteger.ReadInt64(reader, 1);
            if(bounded)
            {
                if(system!=SystemId)throw new SqlWriteDependencyException("Displayed cost group membership changed.");
                if(reader.IsDBNull(3) || reader.GetBoolean(3))
                    throw new SqlWriteDependencyException("Group identity text budget exceeded.");
            }
            else if (!(colorSystemsOnly ? estimateColorSystems!.Contains(system) : IsOwnedSummarySupplierWorkCost
                ? Matches(system,null,null,Text(4)) : Matches(system, Text(2), Text(3), Text(4)))) continue;
            long? NativeId(int ordinal)=>reader.IsDBNull(ordinal)?null:SqlInteger.ReadInt64(reader,ordinal);
            if (summarySupplierMembers is not null &&
                (!summarySupplierMembers.TryGetValue(id, out var member) ||
                 NativeId(6) != member.ProcurementId || NativeId(7) != member.SupplierId))
                throw new SqlWriteDependencyException("Displayed native supplier evidence changed.");
            if (index >= expectedIds.Count || expectedIds[index++] != id)
                throw new SqlWriteDependencyException("Displayed cost group membership changed.");
        }
        if (index != expectedIds.Count || epoch is null || reader.NextResult())
            throw new SqlWriteDependencyException("Displayed cost group membership changed.");
        return epoch.Value;
    }
}
