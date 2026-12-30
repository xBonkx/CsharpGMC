using System.Collections.ObjectModel;
using System.Text.Json.Serialization;

namespace GmcSmeta.Core.Db;

/// <summary>Addresses data, not SQL identifiers. Domain adapters must still whitelist their columns.</summary>
public enum SqlWriteEntity
{
    // Values are part of the v1 durable encoding; append new entries without renumbering existing ones.
    Object = 0, Contract = 1, System = 2, Position = 3, Act = 4, ActLine = 5,
    Procurement = 6, Supplier = 7, CatalogItem = 8, Agreement = 9, Attachment = 10, Trash = 11, Tag = 12,
    Car = 13, Shipment = 14, Company = 15,
    // Reserved native GUID domains. Keeping tags disjoint is essential even
    // when the same GUID is both a letter PK and a sending row's letter_id.
    // These are not admitted durable v2 writers.
    Letter = 16, LetterFile = 17, LetterSending = 18,
    // Optional bounded soft-toggle domain; old numeric identities stay unchanged.
    Person = 19
}

public sealed record SqlWriteTarget
{
    public SqlWriteEntity Entity { get; }
    private readonly long numericId;
    public long Id => GuidId is null ? numericId :
        throw new InvalidOperationException("The target has a native GUID identity, not an Int64 ID.");
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? GuidId { get; }
    public string Field { get; }

    [JsonConstructor]
    public SqlWriteTarget(SqlWriteEntity entity, long id, string field)
    {
        RequireLongIdentity(entity, id);
        Entity = entity;
        numericId = id;
        Field = Identifier(field);
    }

    public SqlWriteTarget(SqlWriteEntity entity, Guid id, string field)
    {
        RequireGuidIdentity(entity, id);
        Entity = entity;
        GuidId = id;
        Field = Identifier(field);
    }

    internal static bool UsesGuid(SqlWriteEntity entity) =>
        entity is SqlWriteEntity.Letter or SqlWriteEntity.LetterFile or SqlWriteEntity.LetterSending;

    internal static void RequireLongIdentity(SqlWriteEntity entity, long id)
    {
        if (!Enum.IsDefined(entity) || UsesGuid(entity)) throw new ArgumentOutOfRangeException(nameof(entity));
        if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id));
    }

    internal static void RequireGuidIdentity(SqlWriteEntity entity, Guid id)
    {
        if (!UsesGuid(entity)) throw new ArgumentOutOfRangeException(nameof(entity));
        if (id == Guid.Empty) throw new ArgumentOutOfRangeException(nameof(id));
    }

    // One order for canonical intents and the receipt's binary search.
    // For historical targets this is exactly entity, Int64, ordinal field.
    internal static int CompareCanonical(SqlWriteTarget a, SqlWriteTarget b)
    {
        var order = ((int)a.Entity).CompareTo((int)b.Entity);
        if (order != 0) return order;
        order = a.GuidId is Guid guid ? guid.CompareTo(b.GuidId!.Value) : a.numericId.CompareTo(b.numericId);
        return order == 0 ? StringComparer.Ordinal.Compare(a.Field,b.Field) : order;
    }

    internal static IComparer<SqlWriteTarget> CanonicalOrder { get; } =
        Comparer<SqlWriteTarget>.Create(CompareCanonical);

    public override string ToString() =>
        $"SqlWriteTarget {{ Entity = {Entity}, Id = {GuidId?.ToString() ?? numericId.ToString()}, Field = {Field} }}";

    internal static string Identifier(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length is < 1 or > 64 || !char.IsAsciiLetter(value[0]) ||
            value.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
            throw new ArgumentException("Expected a code identifier, not SQL text.", nameof(value));
        return value.ToLowerInvariant();
    }
}

public sealed record SqlWriteChange(SqlWriteTarget Target, SqlWriteValue Expected, SqlWriteValue Desired);
public sealed record SqlWriteExpectation(SqlWriteTarget Target, SqlWriteValue Expected);

/// <summary>
/// Immutable submitted intent: originals survive later readback and cannot be replaced by a global revision.
/// This object alone grants no permission, lock, retry or database access.
/// </summary>
public sealed partial class SqlWriteIntent
{
    public Guid OperationId { get; }
    public Guid ClientSessionId { get; }
    public Guid? ProtocolEpoch { get; }
    public Guid? AtomicGroupId { get; }
    public string Kind { get; }
    public string RequestFingerprint { get; }
    internal int EncodedPayloadBytes { get; }
    internal bool HasGuidTargets { get; }
    private bool HasPersonTargets { get; }
    internal bool NativeLetterDraft { get; }
    public ReadOnlyCollection<SqlWriteChange> Changes { get; }
    public ReadOnlyCollection<SqlWriteExpectation> Expectations { get; }

    // The common binary codecs can represent GUID identities in memory.
    // Old v2 readers reject the reserved new domains. Until a reviewed
    // adapter and compatible-reader rollout are admitted, no actual SQL
    // operation or terminal journal row may carry these targets.
    internal void RequireDurableTargets()
    {
        if (HasGuidTargets && !(NativeLetterDraft && SqlRuntimeAdmission.GuidReaderReady))
            throw new SqlWriteDependencyException("Native GUID addresses are not admitted by the durable v2 protocol.");
        // Person remains a closed domain: only the existing active toggle or
        // exact standalone creation, bounded physical reorder or positively
        // unreferenced single-employee deletion is durable.
        var personKind=Kind is SqlCarActiveCommand.PersonFixtureKind or SqlPersonCreateCommand.FixtureKind or SqlDirectoryReorderCommand.PersonFixtureKind or SqlPersonDeleteCommand.FixtureKind;
        if (HasPersonTargets!=personKind || HasPersonTargets &&
            !SqlCarActiveCommand.HasExactPersonIntentShape(this) && !SqlPersonCreateCommand.HasExactIntentShape(this) &&
            !SqlDirectoryReorderCommand.HasExactIntentShape(this) && !SqlPersonDeleteCommand.HasExactIntentShape(this))
            throw new SqlWriteDependencyException("Employee addresses require an exact reviewed directory command.");
        if (Kind==SqlCarCreateCommand.FixtureKind && !SqlCarCreateCommand.HasExactIntentShape(this))
            throw new SqlWriteDependencyException("Car creation requires its exact creation intent.");
        if (Kind==SqlCarDeleteCommand.FixtureKind && !SqlCarDeleteCommand.HasExactIntentShape(this))
            throw new SqlWriteDependencyException("Car deletion requires its exact native absence intent.");
        if ((Kind is SqlDirectoryReorderCommand.FixtureKind or SqlDirectoryReorderCommand.PersonFixtureKind) &&
            !SqlDirectoryReorderCommand.HasExactIntentShape(this))
            throw new SqlWriteDependencyException("Directory reorder requires its exact reviewed native rank intent.");
        if(Kind==SqlServerShipments.OwnedShipmentDraftQuantity.FixtureKind &&
            !SqlServerShipments.OwnedShipmentDraftQuantity.HasExactIntentShape(this))
            throw new SqlWriteDependencyException("Shipment quantity requires its exact reviewed native line intent.");
        if(SqlShipmentFixAdmission.IsKind(Kind)&&!SqlShipmentFixAdmission.HasExactIntentShape(this))
            throw new SqlWriteDependencyException("Shipment fixation requires its exact reviewed paired lifecycle intent.");
        if(Kind==SqlServerProcurement.OwnedFirstReceipt.ObjectReturnFixtureKind&&
            !SqlServerProcurement.OwnedFirstReceipt.HasExactObjectReturnIntentShape(this))
            throw new SqlWriteDependencyException("Object return requires its exact independent procurement movement intent.");
    }

    public SqlWriteIntent(Guid operationId, Guid clientSessionId, string kind, IEnumerable<SqlWriteChange> changes,
        IEnumerable<SqlWriteExpectation>? dependencies = null, Guid? atomicGroupId = null, Guid? protocolEpoch = null)
        :this(operationId,clientSessionId,kind,changes,dependencies,atomicGroupId,protocolEpoch,false) { }

    internal static SqlWriteIntent CreateLetterDraft(Guid operation,Guid session,Guid epoch,Guid letter,
        string before,string after,long revision,string history,DateTime created,DateTime updated,
        IReadOnlyList<SqlWriteChange>? fileChanges=null)
    {
        SqlWriteTarget Target(string name)=>new(SqlWriteEntity.Letter,letter,name);
        var changes=new List<SqlWriteChange>
        {
            new(Target("payload_digest"),SqlWriteValue.From(before),SqlWriteValue.From(after)),
            new(Target("revision"),SqlWriteValue.From(revision),SqlWriteValue.From(checked(revision+1)))
        };
        var expectations=new List<SqlWriteExpectation>
        {
            new(Target("history_digest"),SqlWriteValue.From(history)),
            new(Target("created_utc"),SqlWriteValue.From(created)),new(Target("updated_utc"),SqlWriteValue.From(updated))
        };
        if(fileChanges is {Count:>0})
        {
            // The registered draft adapter only adds its reviewed immutable
            // one/two-file metadata delta. No new writer kind or GUID gate.
            if(fileChanges.Count>2 || fileChanges.Any(c=>c.Target.Entity!=SqlWriteEntity.LetterFile ||
                c.Target.GuidId is null || (c.Target.Field switch
                {
                    "title"=>c.Expected.Value is not string || c.Desired.Value is not string,
                    "included"=>c.Expected.Value is not bool || c.Desired.Value is not bool,
                    "position"=>c.Expected.Value is not int || c.Desired.Value is not int,
                    _=>true
                })))throw new ArgumentException("Exact letter file metadata changes required.",nameof(fileChanges));
            changes.AddRange(fileChanges);
            foreach(var file in fileChanges.Select(c=>c.Target.GuidId!.Value).Distinct())
                expectations.Add(new(new(SqlWriteEntity.LetterFile,file,"letter_id"),SqlWriteValue.From(letter)));
        }
        return new(operation,session,SqlServerLetters.DraftCommand.FixtureKind,changes,expectations,null,epoch,true);
    }

    private SqlWriteIntent(Guid operationId,Guid clientSessionId,string kind,IEnumerable<SqlWriteChange> changes,
        IEnumerable<SqlWriteExpectation>? dependencies,Guid? atomicGroupId,Guid? protocolEpoch,bool nativeLetterDraft)
    {
        NativeLetterDraft=nativeLetterDraft;
        if (operationId == Guid.Empty) throw new ArgumentException("Operation identity required.", nameof(operationId));
        if (clientSessionId == Guid.Empty) throw new ArgumentException("Client session identity required.", nameof(clientSessionId));
        if (atomicGroupId == Guid.Empty) throw new ArgumentException("Empty atomic group identity.", nameof(atomicGroupId));
        if (protocolEpoch == Guid.Empty) throw new ArgumentException("Empty protocol epoch.", nameof(protocolEpoch));
        ArgumentNullException.ThrowIfNull(changes);
        OperationId = operationId;
        ClientSessionId = clientSessionId;
        ProtocolEpoch = protocolEpoch;
        AtomicGroupId = atomicGroupId;
        Kind = SqlWriteTarget.Identifier(kind);
        // Match the existing v1/v2 fingerprint header and charge each canonical
        // change plus its original before retaining it. The streaming hash still
        // independently enforces the same wire budget.
        var payloadBytes = 1 + 16 + 16 + (ProtocolEpoch.HasValue ? 16 : 0) +
            1 + (AtomicGroupId.HasValue ? 16 : 0) + SqlWriteBinaryCodec.TextSize(Kind) + 4 + 4;
        var hasGuidTargets = false;
        var hasPersonTargets = false;
        var submitted = new List<SqlWriteChange>();
        var originals = new Dictionary<SqlWriteTarget, SqlWriteValue>();
        foreach (var change in changes)
        {
            if (submitted.Count == SqlWriteBinaryCodec.MaxItems)
                throw new ArgumentException("Command target budget exceeded.", nameof(changes));
            if (change is null || change.Target is null || change.Expected is null || change.Desired is null)
                throw new ArgumentException("Incomplete field change.", nameof(changes));
            hasGuidTargets |= change.Target.GuidId.HasValue;
            hasPersonTargets |= change.Target.Entity == SqlWriteEntity.Person;
            var originalSize = SqlWriteBinaryCodec.TargetSize(change.Target) + SqlWriteBinaryCodec.ScalarSize(change.Expected);
            Charge(2 * originalSize + SqlWriteBinaryCodec.ScalarSize(change.Desired));
            if (!originals.TryAdd(change.Target, change.Expected))
                throw new ArgumentException("Duplicate write target; preserve sequential commands separately.", nameof(changes));
            submitted.Add(change);
        }
        if (submitted.Count == 0) throw new ArgumentException("At least one exact target required.", nameof(changes));
        var suppliedDependencies = 0;
        foreach (var dependency in dependencies ?? [])
        {
            // Unique-target count alone cannot bound an enumerable that repeats
            // the same dependency indefinitely. Keep the existing canonical
            // deduplication but also bound the amount of supplied evidence.
            if (++suppliedDependencies > SqlWriteBinaryCodec.MaxItems)
                throw new ArgumentException("Supplied dependency budget exceeded.", nameof(dependencies));
            if (dependency is null || dependency.Target is null || dependency.Expected is null)
                throw new ArgumentException("Incomplete dependency.", nameof(dependencies));
            hasGuidTargets |= dependency.Target.GuidId.HasValue;
            hasPersonTargets |= dependency.Target.Entity == SqlWriteEntity.Person;
            if (originals.TryGetValue(dependency.Target, out var original))
            {
                if (!original.Equals(dependency.Expected))
                    throw new ArgumentException("Contradictory original values for one target.", nameof(dependencies));
            }
            else
            {
                if (originals.Count == SqlWriteBinaryCodec.MaxItems)
                    throw new ArgumentException("Dependency budget exceeded.", nameof(dependencies));
                Charge(SqlWriteBinaryCodec.TargetSize(dependency.Target) + SqlWriteBinaryCodec.ScalarSize(dependency.Expected));
            }
            originals[dependency.Target] = dependency.Expected;
        }
        HasGuidTargets = hasGuidTargets;
        HasPersonTargets = hasPersonTargets;
        Changes = Array.AsReadOnly(submitted.OrderBy(c => c.Target, SqlWriteTarget.CanonicalOrder).ToArray());
        Expectations = Array.AsReadOnly(originals.OrderBy(p => p.Key, SqlWriteTarget.CanonicalOrder)
            .Select(p => new SqlWriteExpectation(p.Key, p.Value)).ToArray());
        RequestFingerprint = SqlWriteFingerprint.Compute(this, out var encodedBytes);
        EncodedPayloadBytes = encodedBytes;

        void Charge(int bytes)
        {
            if (bytes > SqlWriteBinaryCodec.MaxPayloadBytes - payloadBytes)
                throw new ArgumentException("Submitted command payload budget exceeded; prepare a bounded operation before SQL.");
            payloadBytes += bytes;
        }
    }
}
