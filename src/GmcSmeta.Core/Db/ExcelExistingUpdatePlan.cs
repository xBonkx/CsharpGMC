using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

public enum ExcelExistingChangeKind { Added, Changed, Unchanged, DeletedInSource, Ambiguous, Conflict }
public enum ExcelExistingAction { Skip, ApplyQuantity, AddPosition }

/// <summary>Read-only SQL snapshot. Values are rechecked under a write lock before committing.</summary>
public sealed record ExcelExistingDbRow(
    long Id, long SystemId, long? ParentId, string SectionPath, string ParentName,
    string Number, string Name, string Unit, decimal Quantity, decimal Price,
    decimal? PurchasePrice, decimal? WorkPrice, string Note, string Formulas,
    int? SourceRow, string ExtraJson, bool HasDependencies, bool HasSignedAct,
    bool IsImported)
{
    public bool HasChildren { get; init; }
    // Read-side only: native direct child count for a safe imported root, 0 for a safe
    // imported leaf, null when unproved. Every member remains HasDependencies to writers.
    internal int? OrdinaryFamilyChildCount { get; init; }
    public bool AreaMember { get; init; }
}

// Preserve native identity even for empty or ambiguous sections, which have no projected rows.
internal readonly record struct ExcelExistingSectionIdentity(long Id, long? ParentId, string Name, string? ParentName);

public sealed class ExcelExistingComposition
{
    internal long ContractId { get; }
    private long ObjectId { get; }
    private string AreaMode { get; }
    private readonly Dictionary<long, ExcelExistingSectionIdentity> _sections;

    internal ExcelExistingComposition(long contractId, long objectId, string areaMode,
        IEnumerable<ExcelExistingSectionIdentity> sections)
    {
        ContractId = contractId;
        ObjectId = objectId;
        AreaMode = areaMode;
        _sections = sections.ToDictionary(section => section.Id);
    }

    internal bool BelongsToOrdinaryOwner(SqlSectionIdentity owner) =>
        ContractId == owner.ContractId && ObjectId == owner.ObjectId && AreaMode.Length == 0;

    internal long? SingleScopedRoot(string path)
    {
        var key=ExcelExistingUpdatePlan.Normalize(path);
        var matches=_sections.Values.Where(s=>ExcelExistingUpdatePlan.Normalize(
            s.ParentId.HasValue ? s.ParentName+" / "+s.Name : s.Name)==key).Take(2).ToArray();
        return matches is [{Id:>0,ParentId:null} root] && root.Name==path ? root.Id : null;
    }

    internal bool Matches(ExcelExistingComposition? current, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (current is null || ContractId != current.ContractId || ObjectId != current.ObjectId ||
            AreaMode != current.AreaMode || _sections.Count != current._sections.Count)
            return false;
        foreach (var (id, original) in _sections)
        {
            token.ThrowIfCancellationRequested();
            if (!current._sections.TryGetValue(id, out var actual) || actual != original)
                return false;
        }
        return true;
    }

    internal void AppendFingerprint(StringBuilder serial, CancellationToken token)
    {
        serial.Append("|native-composition-v1:").Append(JsonSerializer.Serialize(new { ContractId, ObjectId, AreaMode }));
        foreach (var section in _sections.Values.OrderBy(section => section.Id))
        {
            token.ThrowIfCancellationRequested();
            serial.Append('|').Append(JsonSerializer.Serialize(section));
        }
    }
}

public sealed record ExcelExistingSourceRow(
    int Ordinal, int? ParentOrdinal, string SectionPath, string ParentName,
    string Number, string Name, string Unit, decimal Quantity, decimal Price,
    decimal? PurchasePrice, decimal? WorkPrice, string Note, int SourceRow,
    long? StableId, string Basis = "", string ExtraJson = "");

public sealed class ExcelExistingDifference
{
    public required ExcelExistingChangeKind Kind { get; init; }
    public required ExcelExistingSourceRow? Source { get; init; }
    public required ExcelExistingDbRow? Existing { get; init; }
    public required string Explanation { get; init; }
    public bool SafeToApply { get; init; }
    public bool CanConfirmLegacySource { get; init; }
    internal bool ReferenceOnlyPriceNoteDifference { get; init; }
    internal bool ExplicitlySkipped { get; init; }
    internal bool ReviewedRetained { get; init; }
    internal bool ReviewedRename { get; init; }
    internal bool ReviewedNewChild { get; init; }
    public bool CanMap => !ExplicitlySkipped && !ReviewedRetained && !ReviewedNewChild && Source is not null &&
        (Kind is ExcelExistingChangeKind.Ambiguous or ExcelExistingChangeKind.Added ||
         Kind == ExcelExistingChangeKind.Conflict && Existing is null || CanConfirmLegacySource);
    /// <summary>Only proven, unmodified source quantities may be selected in bulk.</summary>
    public bool SafeForBulk { get; init; }
    public bool ScopedApplyAllowed { get; internal set; }
    public ExcelExistingAction Action { get; set; } = ExcelExistingAction.Skip;
    public bool Apply
    {
        get => Action != ExcelExistingAction.Skip;
        set => Action = value && SafeToApply
            ? Kind == ExcelExistingChangeKind.Added
                ? ExcelExistingAction.AddPosition : ExcelExistingAction.ApplyQuantity
            : ExcelExistingAction.Skip;
    }
    public string DisplayName
    {
        get
        {
            if (Source is null) return Existing?.Name ?? "";
            if (Existing is null || Source.Name == Existing.Name) return Source.Name;
            return "Excel: " + Source.Name + "\nКП: " + Existing.Name;
        }
    }
    public string DisplayIdentity => "Excel row " + (Source?.SourceRow.ToString(CultureInfo.InvariantCulture) ?? "—") +
        " / stable " + (Source?.StableId?.ToString(CultureInfo.InvariantCulture) ?? "—") +
        " → SQL " + (Existing?.Id.ToString(CultureInfo.InvariantCulture) ?? "—");
    public string DisplaySystem => Source?.SectionPath ?? Existing?.SectionPath ?? "";
    public string DisplayQuantity => (Existing?.Quantity.ToString(CultureInfo.InvariantCulture) ?? "—") +
        " → " + (Source?.Quantity.ToString(CultureInfo.InvariantCulture) ?? "—");
    public string DisplayPrice => (Existing?.Price.ToString(CultureInfo.InvariantCulture) ?? "—") +
        " / Excel: " + (Source?.Price.ToString(CultureInfo.InvariantCulture) ?? "—");
}

/// <summary>
/// Deterministic and fail-closed matcher: no fuzzy matches, duplicate collapsing, or deletion.
/// Existing prices, formulas and notes cannot be chosen for replacement.
/// </summary>
public sealed class ExcelExistingUpdatePlan
{
    public long ContractId { get; }
    public string Revision { get; }
    public string FileSha256 { get; }
    public string ScopeKey { get; }
    public string PlanId { get; private set; }
    public IReadOnlyList<ExcelExistingDifference> Differences { get; private set; }
    public CellWriteBaseline? DocumentBaseline { get; private init; }

    // Only for rebuilding independently reviewed mappings; SQL always validates live state.
    private IReadOnlyList<ExcelExistingDbRow> _originalRows = Array.Empty<ExcelExistingDbRow>();
    private IReadOnlyList<ExcelExistingSourceRow> _sourceRows = Array.Empty<ExcelExistingSourceRow>();
    private IReadOnlyCollection<string> _availableSystems = Array.Empty<string>();
    private ExcelExistingComposition? _composition;
    private IReadOnlyDictionary<int, long> _manualMappings = new Dictionary<int, long>();
    // Build already resolved these normalized keys. Retain only ambiguous, exact groups
    // of this plan; a fresh snapshot or explicit replan builds its own groups.
    private Dictionary<int,(ExcelExistingSourceRow Source,ExcelExistingDbRow[] Rows)>? _ambiguousExact;
    private SqlSectionIdentity? _reviewedQuantityOwner;
    private HashSet<int> _reviewedChildAppends = new();
    private bool _contractLocked;
    private string _originalScope = "";
    private Func<ExcelExistingSourceRow, string?>? _additionBlocker;

    private ExcelExistingUpdatePlan(long contractId, string revision, string fileSha256,
        string scopeKey, string planId, List<ExcelExistingDifference> differences)
    {
        ContractId = contractId;
        Revision = revision;
        FileSha256 = fileSha256;
        ScopeKey = scopeKey;
        PlanId = planId;
        Differences = differences;
    }

    internal bool HasScopedOrdinaryQuantitySource(SqlSectionIdentity owner) =>
        !_contractLocked && DocumentBaseline is null && _composition?.BelongsToOrdinaryOwner(owner)==true &&
        (_reviewedQuantityOwner is { } reviewed ? reviewed==owner : _manualMappings.Count==0);

    // Only the fresh 1:1 review may disambiguate duplicate source/native keys in
    // an append packet. A legacy WithExplicitMapping plan cannot claim this proof.
    internal bool IsReviewedMapping(SqlSectionIdentity owner,ExcelExistingDifference difference) =>
        _reviewedQuantityOwner==owner && difference is {Source:{} source,Existing:{} existing,CanConfirmLegacySource:false} &&
        (difference.ReviewedRetained || difference is {Kind:ExcelExistingChangeKind.Changed,SafeForBulk:true,SafeToApply:true}) &&
        _manualMappings.TryGetValue(source.Ordinal,out var id) && id==existing.Id;

    internal bool IsReviewedChildAppend(SqlSectionIdentity owner,ExcelExistingDifference difference) =>
        _reviewedQuantityOwner==owner && difference is {ReviewedNewChild:true,Existing:null,
            Source:{ParentOrdinal:not null,StableId:null} source,Kind:ExcelExistingChangeKind.Added,Action:ExcelExistingAction.Skip} &&
        _reviewedChildAppends.Contains(source.Ordinal);

    internal string? ReviewedNoWriteProof(SqlSectionIdentity owner) =>
        _reviewedQuantityOwner==owner && Differences.Any(d=>d.ExplicitlySkipped || d.ReviewedRetained) ? PlanId : null;

    internal static bool IsReviewedRename(ExcelExistingSourceRow source,ExcelExistingDbRow row) =>
        source.Name!=ExcelSourceIdentity.MatchName(row.ExtraJson,row.Name) &&
        Normalize(source.Name)!=Normalize(ExcelSourceIdentity.MatchName(row.ExtraJson,row.Name));

    internal static bool RetainsReviewedQuantity(ExcelExistingSourceRow source,ExcelExistingDbRow row) =>
        !IsReviewedRename(source,row) && (row.Quantity==source.Quantity || !HasUnchangedImportQuantity(row));

    // Re-import of the same original ordinary row may keep operator-entered
    // values (including proved local arithmetic) while independently new
    // rows are added. This is not a quantity update: the workbook still has
    // the exact previous imported quantity.
    internal static bool IsExactOrdinaryPreservedSource(ExcelExistingDifference difference) =>
        difference is {Kind:ExcelExistingChangeKind.Changed or ExcelExistingChangeKind.Conflict or ExcelExistingChangeKind.Unchanged,
            Action:ExcelExistingAction.Skip,SafeForBulk:false,CanConfirmLegacySource:false,
            Source:{StableId:null,ParentOrdinal:null,ParentName:"",SourceRow:>0} source,
            Existing:{IsImported:true,SourceRow:>0,ParentId:null,ParentName:"",HasChildren:false,
                HasDependencies:false,HasSignedAct:false,AreaMember:false} old} &&
        old.SourceRow==source.SourceRow && old.SectionPath==source.SectionPath && old.Number==source.Number && old.Unit==source.Unit &&
        ExcelSourceIdentity.FirstName(old.ExtraJson)==source.Name && ExcelSourceIdentity.MatchName(old.ExtraJson,old.Name)==source.Name &&
        ReadImportedQuantity(old.ExtraJson,exactKeys:true)==source.Quantity &&
        old.Quantity is >=0 and <=NumberText.MaxNumber && source.Quantity is >=0 and <=NumberText.MaxNumber &&
        (old.Formulas is "" or "{}" ?
            difference.Kind is (ExcelExistingChangeKind.Changed or ExcelExistingChangeKind.Conflict) &&
            (old.Quantity!=source.Quantity || old.Name!=source.Name &&
                (old.Price!=source.Price || old.PurchasePrice!=source.PurchasePrice || old.WorkPrice!=source.WorkPrice || old.Note!=source.Note)) :
            !difference.SafeToApply && ExcelSourceIdentity.Valid(old.ExtraJson) && RetainedFamilyFormula(old));

    // null is an explicit new child in an expanded family, never a fake SQL
    // ID. Ordinary whole-row/family exclusion still uses the separate 0 choice.
    internal readonly record struct ScopedFamilyChoice(int Ordinal,long? ExistingId);
    internal sealed record ScopedMappingChoice(string PlanId,int Ordinal,long ExistingId,
        IReadOnlyList<ScopedFamilyChoice>? FamilyChoices=null)
    {
        internal bool Skipped => ExistingId==0;
    }
    internal sealed record ScopedFamilyMatch(ExcelExistingSourceRow Source,ExcelExistingDbRow? Existing);
    internal sealed record ScopedMappingRow(ExcelExistingSourceRow Source,IReadOnlyList<ExcelExistingDbRow> Candidates,
        IReadOnlyList<int>? CoveredFamily=null,IReadOnlyDictionary<long,IReadOnlyList<ScopedFamilyMatch>>? FamilyMatches=null,
        IReadOnlyDictionary<long,ScopedMappingOffer>? FamilyReviews=null)
    {
        internal IReadOnlyList<ScopedFamilyMatch>? FamilyFor(long id) => FamilyMatches?.GetValueOrDefault(id);
        internal ScopedMappingOffer? FamilyReviewFor(long id) => FamilyReviews?.GetValueOrDefault(id);

        internal IReadOnlyList<ScopedFamilyMatch>? ResolveFamily(ScopedMappingChoice parent)
        {
            if(parent.Skipped || parent.Ordinal!=Source.Ordinal || CoveredFamily is null)return null;
            if(FamilyFor(parent.ExistingId) is {} fixedPairs)
                return parent.FamilyChoices is null || parent.FamilyChoices.OrderBy(c=>c.Ordinal).SequenceEqual(
                    fixedPairs.Select(p=>new ScopedFamilyChoice(p.Source.Ordinal,p.Existing!.Id)).OrderBy(c=>c.Ordinal)) ? fixedPairs:null;
            if(FamilyReviewFor(parent.ExistingId) is not {} review || parent.FamilyChoices is not {} choices ||
                choices.Count!=review.Rows.Count || !review.CanCompleteFamily(choices))return null;
            return review.Rows.Select(row=>new ScopedFamilyMatch(row.Source,
                choices.Single(choice=>choice.Ordinal==row.Source.Ordinal).ExistingId is long id ?
                    row.Candidates.Single(c=>c.Id==id) : null)).ToArray();
        }
    }
    internal bool HasReviewedFamily => _reviewedChildAppends.Count!=0 ||
        Differences.Any(d=>d.ReviewedRetained && (d.Source?.ParentOrdinal is not null || d.Existing?.HasChildren==true));
    private HashSet<int> RequiredParentFamilyReviews(IReadOnlyDictionary<int,int[]>? familyChildren=null)
    {
        familyChildren??=_sourceRows.Where(row=>row.ParentOrdinal is not null).GroupBy(row=>row.ParentOrdinal!.Value)
            .ToDictionary(group=>group.Key,group=>group.Select(row=>row.Ordinal).ToArray());
        var repeated=_sourceRows.Where(row=>row.ParentOrdinal is null).GroupBy(row=>(Normalize(row.SectionPath),Normalize(row.Name)))
            .Where(group=>group.Skip(1).Any()).SelectMany(group=>group.Where(row=>familyChildren.ContainsKey(row.Ordinal)))
            .Select(row=>row.Ordinal);
        // Fewer Excel children than the exact ordinary native family is a
        // review of a retained subset, never an implicit deletion.
        var subset=Differences.Where(row=>row.Source is {} source && familyChildren.TryGetValue(source.Ordinal,out var children) &&
            row.Existing?.OrdinaryFamilyChildCount is int count && count>children.Length).Select(row=>row.Source!.Ordinal);
        // Zero incoming children is also an explicit retained subset, but only
        // for an already matched physical root in an independent qty-only plan.
        // No root inference, new source rows, or append becomes authorized here.
        var allOmitted=Array.Empty<int>();
        if(!Differences.Any(row=>row is {Source:not null,Existing:null}) &&
            Differences.Any(row=>row is {Kind:ExcelExistingChangeKind.Changed,SafeToApply:true,SafeForBulk:true,
                Source:{ParentOrdinal:null},Existing:{ParentId:null,HasChildren:false,HasDependencies:false,HasSignedAct:false,AreaMember:false}}))
            allOmitted=Differences.Where(row=>row is {Source:{StableId:null,ParentOrdinal:null,ParentName:""} source,
                    Existing:{HasChildren:true,OrdinaryFamilyChildCount:>0} parent,CanConfirmLegacySource:false} &&
                !familyChildren.ContainsKey(source.Ordinal) && source.SectionPath==parent.SectionPath &&
                source.Unit==parent.Unit && source.Name==ExcelSourceIdentity.MatchName(parent.ExtraJson,parent.Name) &&
                IsRetainableFamilyMember(parent,null,parent.OrdinaryFamilyChildCount!.Value))
                .Select(row=>row.Source!.Ordinal).ToArray();
        return repeated.Concat(subset).Concat(allOmitted).ToHashSet();
    }

    internal bool HasUnreviewedRequiredFamilyParents => _reviewedQuantityOwner is null && RequiredParentFamilyReviews().Count!=0;

    // Freeze the complete explicitly mapped direct family for a quantity-only
    // packet. Every source member remains read-only, including manual values.
    // Unlisted native children are a read-only guard, never a made-up source ordinal.
    // New Excel children still require the atomic append path.
    internal sealed class ReviewedQuantityFamily
    {
        internal IReadOnlyList<SqlExcelAppendCommand.KeptRow> Mapped {get;}
        internal IReadOnlyList<ExcelExistingDbRow> OmittedChildren {get;}
        internal IReadOnlyList<ExcelExistingDbRow> NativeRows {get;}
        internal ReviewedQuantityFamily(IEnumerable<SqlExcelAppendCommand.KeptRow> mapped,IEnumerable<ExcelExistingDbRow> omitted)
        {
            Mapped=Array.AsReadOnly(mapped.OrderBy(row=>row.Existing.Id).ToArray());
            OmittedChildren=Array.AsReadOnly(omitted.OrderBy(row=>row.Id).ToArray());
            NativeRows=Array.AsReadOnly(Mapped.Select(row=>row.Existing).Concat(OmittedChildren).OrderBy(row=>row.Id).ToArray());
        }
    }

    internal ReviewedQuantityFamily? ReviewedQuantityOnlyFamily(SqlSectionIdentity owner)
    {
        if(!HasReviewedFamily || ReviewedNoWriteProof(owner) is null || _reviewedChildAppends.Count!=0 ||
            Differences.Any(d=>d.ReviewedNewChild || d is {Kind:ExcelExistingChangeKind.Added,Source:not null}))return null;
        var mapped=Differences.Where(d=>d.ReviewedRetained && d.Source is not null && d.Existing is not null &&
            (d.Source.ParentOrdinal is not null || d.Existing.HasChildren)).ToArray();
        if(mapped.Length is <1 or >SqlEstimateIdentityCommand.MaxExcelPreservedRows ||
            mapped.Any(d=>!IsReviewedMapping(owner,d) || d.Action!=ExcelExistingAction.Skip) ||
            mapped.Select(d=>d.Existing!.Id).Distinct().Count()!=mapped.Length ||
            mapped.Select(d=>d.Source!.Ordinal).Distinct().Count()!=mapped.Length)return null;
        var roots=mapped.Where(d=>d.Source!.ParentOrdinal is null).ToDictionary(d=>d.Source!.Ordinal);
        var children=mapped.Where(d=>d.Source!.ParentOrdinal is not null).ToLookup(d=>d.Source!.ParentOrdinal!.Value);
        if(roots.Count==0 || children.Any(group=>!roots.ContainsKey(group.Key)))return null;
        var nativeChildren=_originalRows.Where(row=>row.ParentId.HasValue).ToLookup(row=>row.ParentId!.Value);
        var sourceParents=_sourceRows.Where(row=>row.ParentOrdinal.HasValue).Select(row=>row.ParentOrdinal!.Value).ToHashSet();
        var mappedIds=mapped.Select(d=>d.Existing!.Id).ToHashSet();
        var differencesByNative=Differences.Where(d=>d.Existing is not null).ToLookup(d=>d.Existing!.Id);
        var omitted=new List<ExcelExistingDbRow>();var allIds=new HashSet<long>(mappedIds);
        foreach(var (ordinal,difference) in roots)
        {
            var parent=difference.Existing!;
            var members=children[ordinal].ToArray();
            var actual=nativeChildren[parent.Id].ToArray();
            var matched=members.Select(d=>d.Existing!.Id).ToHashSet();
            if(actual.Length==0 || members.Length==0 && sourceParents.Contains(ordinal) ||
                actual.Length<members.Length || !MatchesRetainedFamilyMember(difference.Source!,parent,null,actual.Length) ||
                actual.Select(row=>row.Id).Distinct().Count()!=actual.Length ||
                !matched.IsSubsetOf(actual.Select(row=>row.Id)) ||
                members.Any(child=>!MatchesRetainedFamilyMember(child.Source!,child.Existing!,parent,0,allowReviewedRename:true)) ||
                actual.Any(child=>!IsRetainableFamilyMember(child,parent,0)))return null;
            foreach(var child in actual.Where(row=>!matched.Contains(row.Id)))
            {
                // The exact original child must still be represented as a
                // native-only read-only omission. Never assign another source,
                // silently drop an ID or let the independent qty writer own it.
                if(!allIds.Add(child.Id) || differencesByNative[child.Id].Take(2).ToArray() is not
                    [{Source:null,Existing:{} retained,Kind:ExcelExistingChangeKind.DeletedInSource,Action:ExcelExistingAction.Skip,
                      SafeToApply:false,SafeForBulk:false}] || retained!=child)return null;
                omitted.Add(child);
            }
        }
        if(allIds.Count>SqlEstimateIdentityCommand.MaxExcelPreservedRows)return null;
        return new(mapped.Select(d=>new SqlExcelAppendCommand.KeptRow(d.Source!,d.Existing!,RetainsOrdinaryValues:true)),omitted);
    }

    internal sealed record ScopedMappingOffer(string PlanId,IReadOnlyList<ScopedMappingRow> Rows,
        IReadOnlyList<long>? RequiredNativeChildren=null)
    {
        internal bool AllowsNewChildren => RequiredNativeChildren is not null;

        // Only a genuinely expanded source family offers new children. Every
        // original physical child MUST have its own selected source row; a
        // null selection explicitly appends one surplus source row. A scratch
        // alternating match tests feasibility, never chooses a stored pairing.
        internal bool CanCompleteFamily(IReadOnlyCollection<ScopedFamilyChoice> choices)
        {
            if(RequiredNativeChildren is not {} required)
                return choices.All(c=>c.ExistingId is >0) &&
                    CanComplete(choices.Select(c=>new ScopedMappingChoice(PlanId,c.Ordinal,c.ExistingId!.Value)).ToArray());
            if(required.Count>=Rows.Count || required.Distinct().Count()!=required.Count || choices.Count>Rows.Count)
                return false;
            var ids=required.ToHashSet();
            var assigned=new HashSet<int>();var taken=new HashSet<long>();
            foreach(var choice in choices)
            {
                var row=Rows.SingleOrDefault(r=>r.Source.Ordinal==choice.Ordinal);
                if(row is null || !assigned.Add(choice.Ordinal) ||
                    choice.ExistingId is long id && (!ids.Contains(id) || !taken.Add(id) || !row.Candidates.Any(c=>c.Id==id)))
                    return false;
            }
            var trial=new Dictionary<int,long>();
            bool AssignNative(long id,HashSet<int> visited)
            {
                foreach(var row in Rows)
                    if(!assigned.Contains(row.Source.Ordinal) && row.Candidates.Any(c=>c.Id==id) &&
                        visited.Add(row.Source.Ordinal) &&
                        (!trial.TryGetValue(row.Source.Ordinal,out var previous) || AssignNative(previous,visited)))
                    {trial[row.Source.Ordinal]=id;return true;}
                return false;
            }
            return ids.All(id=>taken.Contains(id) || AssignNative(id,[]));
        }

        internal ScopedMappingRow? For(ExcelExistingSourceRow? source) =>
            source is null ? null : Rows.FirstOrDefault(r=>r.Source==source);

        internal IReadOnlyList<ExcelExistingDbRow> Available(ScopedMappingRow row,IReadOnlyList<ScopedMappingChoice> choices)
        {
            if (!Rows.Any(r=>ReferenceEquals(r,row)) || PairRemaining(choices,row.Source.Ordinal) is not { } pair) return [];
            // Other rows already have a trial match. A matched ID can be offered only
            // if its row has an alternating path to a spare ID, never through a pinned ID.
            var movable=new HashSet<long>();
            bool CanSpare(long id)=>!pair.Pinned.Contains(id) && (!pair.Trial.ContainsKey(id) || movable.Contains(id));
            int before;
            do
            {
                before=movable.Count;
                foreach(var (id,other) in pair.Trial)
                    if(!movable.Contains(id) && other.Candidates.Any(c=>CanSpare(c.Id))) movable.Add(id);
            } while(movable.Count!=before);
            return Array.AsReadOnly(row.Candidates.Where(c=>CanSpare(c.Id)).ToArray());
        }

        // Test whether the remaining candidates can be paired, not which ones to use.
        // Discard the scratch pairing: even the last possible target requires a user click.
        internal bool CanComplete(IReadOnlyCollection<ScopedMappingChoice> choices)=>PairRemaining(choices) is not null;

        private (HashSet<int> Assigned,HashSet<long> Pinned)? ValidateChoices(IReadOnlyCollection<ScopedMappingChoice> choices)
        {
            if(choices.Count>Rows.Count)return null;
            var assigned=new HashSet<int>();var taken=new HashSet<long>();
            foreach(var c in choices)
            {
                var row=Rows.FirstOrDefault(r=>r.Source.Ordinal==c.Ordinal);
                if(c.PlanId!=PlanId || !assigned.Add(c.Ordinal) || row is null ||
                    !c.Skipped && (!taken.Add(c.ExistingId) || !row.Candidates.Any(candidate=>candidate.Id==c.ExistingId)) ||
                    (c.Skipped || row.CoveredFamily is null ? c.FamilyChoices is {Count:>0} : row.ResolveFamily(c) is null))return null;
            }
            return (assigned,taken);
        }

        private (HashSet<long> Pinned,Dictionary<long,ScopedMappingRow> Trial)? PairRemaining(
            IReadOnlyCollection<ScopedMappingChoice> choices,int? choosing=null)
        {
            if(ValidateChoices(choices) is not { } valid)return null;
            var (assigned,taken)=valid;
            if(choosing is int ordinal)
            {
                assigned.Add(ordinal); // temporarily unpin ONLY the row the user is choosing again
                if(choices.FirstOrDefault(c=>c.Ordinal==ordinal) is { } own)taken.Remove(own.ExistingId);
            }
            var trial=new Dictionary<long,ScopedMappingRow>();
            bool FreeTarget(ScopedMappingRow row,HashSet<long> visited)
            {
                foreach(var candidate in row.Candidates)
                    if(!taken.Contains(candidate.Id) && visited.Add(candidate.Id) &&
                        (!trial.TryGetValue(candidate.Id,out var prior) || FreeTarget(prior,visited)))
                    { trial[candidate.Id]=row;return true; }
                return false;
            }
            return Rows.All(r=>assigned.Contains(r.Source.Ordinal) || FreeTarget(r,[])) ? (taken,trial) : null;
        }

        internal ScopedMappingChoice[] Choose(IReadOnlyList<ScopedMappingChoice> prior,int ordinal,long id,
            IReadOnlyList<ScopedFamilyMatch>? confirmedFamily=null)
        {
            var family=confirmedFamily?.Select(pair=>new ScopedFamilyChoice(pair.Source.Ordinal,pair.Existing?.Id)).ToArray();
            var next=prior.Where(c=>c.Ordinal!=ordinal).Append(new(PlanId,ordinal,id,
                family is null ? null : Array.AsReadOnly(family))).ToArray();
            // The operator may deliberately skip a row even if other rows still
            // require skipping. A physical assignment retains the no-dead-end guard.
            if(id==0 ? ValidateChoices(next) is null : !CanComplete(next))
                throw new SqlWriteDependencyException("Эта пара не оставляет разным строкам Excel собственные SQL ID. Выберите другую позицию или исключите строку.");
            return next;
        }
    }

    // Exact ordinary native targets, including the legacy matcher's explicit
    // unoccupied same-section/unit rename. No auto-rename, manual quantity
    // overwrite, or signed/linked target. An exact whole direct family may
    // only be retained alongside an independently appendable row; otherwise
    // the operator can exclude it, never infer ambiguous member IDs.
    internal ScopedMappingOffer? ScopedQuantityMapping(SqlSectionIdentity owner,CancellationToken ct=default,bool allowFamilyAppend=true)
    {
        if(!HasScopedOrdinaryQuantitySource(owner) || _manualMappings.Count!=0 || _reviewedQuantityOwner is not null ||
            !SqlServerExcelExistingUpdate.SupportsScopedSpecificationPreview(owner))return null;
        var renames=Differences.Where(d=>d is {Source:{StableId:null,ParentOrdinal:null},Existing:null,CanMap:true} &&
            d.Kind!=ExcelExistingChangeKind.Ambiguous && !ScopedExcelQuantityBatchEvidence.IsReferenceOnlyNewRoot(d) &&
            (d.Kind is ExcelExistingChangeKind.Added or ExcelExistingChangeKind.Conflict))
            .Select(d=>d.Source!.Ordinal).ToHashSet();
        // The parser exposes direct children only. Resolve a complete family
        // against the candidate physical parent, not the comparison's labels.
        var familyChildren=_sourceRows.Where(row=>row.ParentOrdinal is not null)
            .GroupBy(row=>row.ParentOrdinal!.Value).ToDictionary(g=>g.Key,g=>g.Select(row=>row.Ordinal).ToArray());
        var requiredReviews=RequiredParentFamilyReviews(familyChildren);
        // Keep the actual source family empty; this is a reviewed root with
        // native-only children, never a synthesized source child.
        foreach(var ordinal in requiredReviews)
            familyChildren.TryAdd(ordinal,Array.Empty<int>());
        var disputedParents=Differences.Where(d=>d.Source is {} child && child.ParentOrdinal is not null &&
                !ScopedExcelQuantityBatchEvidence.SupportsDifference(d))
            .Select(d=>d.Source!.ParentOrdinal!.Value)
            .Concat(Differences.Where(d=>d.Source is {} root && familyChildren.ContainsKey(root.Ordinal) &&
                (d.Kind==ExcelExistingChangeKind.Ambiguous || renames.Contains(root.Ordinal)))
                .Select(d=>d.Source!.Ordinal)).Concat(requiredReviews).ToHashSet();
        var excludedChildren=disputedParents.SelectMany(parent=>familyChildren[parent]).ToHashSet();
        // Auto comparison is label-based, so its tentative children may
        // belong to another unresolved parent's actual native family.
        var reviewingFamilyOrdinals=disputedParents.Concat(excludedChildren).ToHashSet();
        var unresolved=Differences.Where(d=>d.Source is {} source && !excludedChildren.Contains(source.Ordinal) &&
            (d.Kind==ExcelExistingChangeKind.Ambiguous || renames.Contains(source.Ordinal) || disputedParents.Contains(source.Ordinal))).ToArray();
        var unresolvedOrdinals=unresolved.Select(d=>d.Source?.Ordinal).Concat(excludedChildren.Select(id=>(int?)id)).ToHashSet();
        if(unresolved.Length==0 || unresolved.Length+Differences.Count(d=>d.SafeForBulk && d.Kind==ExcelExistingChangeKind.Changed)>
            ScopedExcelQuantityBatchEvidence.MaxSelected)return null;
        var roots=new Dictionary<string,long?>(StringComparer.Ordinal);
        long? PhysicalRoot(string path)=>roots.TryGetValue(path,out var id) ? id : roots[path]=_composition!.SingleScopedRoot(path);
        // As for automatic quantity matches, an independent new row in an exact existing
        // root can be displayed, not inserted. An uncertain addition or a new section cannot.
        if(Differences.Any(d=>!unresolvedOrdinals.Contains(d.Source?.Ordinal) && (d is {Source:{} source,Existing:null} ?
            !ScopedExcelQuantityBatchEvidence.IsReferenceOnlyNewRoot(d) || PhysicalRoot(source.SectionPath) is null :
            !ScopedExcelQuantityBatchEvidence.SupportsDifference(d))))return null;
        var physicalRows=new HashSet<int>();
        if(_sourceRows.Any(r=>r.SourceRow<=0 || !physicalRows.Add(r.SourceRow)))return null;
        // An independent write justifies reviewing also no-write candidates
        // or explicit skips; manual quantities are NEVER eligible to change.
        bool independent=Differences.Any(d=>d.Source is {ParentOrdinal:null} source &&
            !disputedParents.Contains(source.Ordinal) && !familyChildren.ContainsKey(source.Ordinal) &&
            (ScopedExcelQuantityBatchEvidence.IsReferenceOnlyNewRoot(d) ||
                d is {Kind:ExcelExistingChangeKind.Changed,SafeForBulk:true}));
        bool independentAppend=allowFamilyAppend && Differences.Any(d=>d.Source is {ParentOrdinal:null} source &&
            !disputedParents.Contains(source.Ordinal) && !familyChildren.ContainsKey(source.Ordinal) &&
            ScopedExcelQuantityBatchEvidence.IsReferenceOnlyNewRoot(d) && PhysicalRoot(source.SectionPath) is not null);
        Dictionary<int,ExcelExistingSourceRow>? sourceByOrdinal=null;
        ILookup<long,ExcelExistingDbRow>? nativeChildren=null;
        var rows=new List<ScopedMappingRow>(unresolved.Length);
        bool hasExpansionOffer=false;
        foreach(var diff in unresolved)
        {
            if(diff.Source is not {StableId:null,ParentOrdinal:null,ParentName:""} source ||
                PhysicalRoot(source.SectionPath) is not long system)return null;
            if(disputedParents.Contains(source.Ordinal))
            {
                if(!independent && !allowFamilyAppend)return null;
                var covered=familyChildren[source.Ordinal];
                var families=new Dictionary<long,IReadOnlyList<ScopedFamilyMatch>>();
                var familyReviews=new Dictionary<long,ScopedMappingOffer>();
                var familyCandidates=new List<ExcelExistingDbRow>();
                if((allowFamilyAppend || independent) && covered.Length<ScopedExcelQuantityBatchEvidence.MaxSelected)
                {
                    // Stay within the existing review budget; no work for ordinary-only reviews.
                    sourceByOrdinal??=_sourceRows.ToDictionary(row=>row.Ordinal);
                    nativeChildren??=_originalRows.Where(row=>row.ParentId.HasValue).ToLookup(row=>row.ParentId!.Value);
                    var occupied=Differences.Where(d=>d.Source is {} row && !reviewingFamilyOrdinals.Contains(row.Ordinal) &&
                        d.Existing is not null && d.Kind!=ExcelExistingChangeKind.Ambiguous).Select(d=>d.Existing!.Id).ToHashSet();
                    foreach(var parent in MappingCandidatesCore(source.Ordinal,ct,reviewingFamilyOrdinals))
                    {
                        var children=nativeChildren[parent.Id].ToArray();
                        // An empty source family is offered only for its
                        // existing exact match, not for another plausible root.
                        if(covered.Length==0 && (diff.Existing!=parent || children.Length==0) ||
                            occupied.Contains(parent.Id) || parent.SystemId!=system ||
                            children.Length>=ScopedExcelQuantityBatchEvidence.MaxSelected ||
                            !MatchesRetainedFamilyMember(source,parent,null,children.Length) ||
                            children.Any(child=>occupied.Contains(child.Id) || !IsRetainableFamilyMember(child,parent,0)))continue;
                        bool expands=children.Length<covered.Length;
                        // The dedicated append payload only accepts ordinary
                        // direct new children with no stable ID or opaque metadata.
                        // Full parser/shape/number guards still run before writing.
                        if(expands && (!allowFamilyAppend || covered.Any(ordinal=>!CanReviewNewChild(sourceByOrdinal[ordinal]))))continue;
                        var used=new HashSet<long>();var pairs=new List<ScopedFamilyMatch>();
                        foreach(var ordinal in covered)
                        {
                            var member=sourceByOrdinal[ordinal];
                            // An explicit choice of parent is NOT a choice among
                            // indistinguishable children. Require one exact
                            // candidate within its native membership, never row order.
                            var matching=children.Where(child=>!occupied.Contains(child.Id) &&
                                MatchesRetainedFamilyMember(member,child,parent,0)).Take(2).ToArray();
                            if(matching.Length!=1 || !used.Add(matching[0].Id))break;
                            pairs.Add(new(member,matching[0]));
                        }
                        if(!expands && (pairs.Count==children.Length || covered.Length==0))
                            families.Add(parent.Id,pairs.AsReadOnly());
                        else
                        {
                            // A mismatched or duplicate child name is not an
                            // inferred mapping. Present all eligible physical
                            // IDs under this exact parent, then require a click
                            // for every source child, including the last one.
                            var childRows=covered.Select(ordinal=>new ScopedMappingRow(sourceByOrdinal[ordinal],
                                Array.AsReadOnly(children.Where(child=>!occupied.Contains(child.Id) &&
                                    MatchesRetainedFamilyMember(sourceByOrdinal[ordinal],child,parent,0,allowReviewedRename:true)).ToArray()))).ToArray();
                            var review=new ScopedMappingOffer(PlanId+"|family:"+parent.Id,Array.AsReadOnly(childRows),
                                expands ? Array.AsReadOnly(children.Select(child=>child.Id).ToArray()) : null);
                            if(!review.CanCompleteFamily([]))continue;
                            hasExpansionOffer|=expands;
                            familyReviews.Add(parent.Id,review);
                        }
                        familyCandidates.Add(parent);
                    }
                }
                rows.Add(new(source,familyCandidates.AsReadOnly(),covered,families,familyReviews));
                continue;
            }
            if(diff.Existing is not null)return null;
            var candidates=MappingCandidates(source.Ordinal,ct);
            var safe=candidates.Where(row=>row is {Id:>0,IsImported:true,SourceRow:>0,ParentId:null,ParentName:"",
                    HasDependencies:false,HasSignedAct:false,HasChildren:false,AreaMember:false,Formulas:"" or "{}"} &&
                row.SystemId==system && row.SectionPath==source.SectionPath && row.Unit==source.Unit &&
                (ExcelSourceIdentity.MatchName(row.ExtraJson,row.Name)==source.Name ||
                    renames.Contains(source.Ordinal) && IsReviewedRename(source,row)) && ExcelSourceIdentity.Valid(row.ExtraJson) &&
                ExcelSourceIdentity.FirstName(row.ExtraJson) is not null && ReadImportedQuantity(row.ExtraJson,exactKeys:true) is not null &&
                (independent || !RetainsReviewedQuantity(source,row))).ToArray();
            if(candidates.Count==0 || safe.Length==0 && !independent)return null;
            rows.Add(new(source,Array.AsReadOnly(safe)));
        }
        if(!independentAppend && !hasExpansionOffer && rows.Any(row=>row.CoveredFamily is not null))
        {
            if(!independent)return null;
            // Quantity-only review retains the complete native direct family,
            // even when Excel explicitly maps only a subset. Omitted children
            // have their own guarded native preimage, never fictitious Excel rows.
            // New child offers still need the append transaction.
            var needsAppend=Differences.Any(d=>d is {Kind:ExcelExistingChangeKind.Added,Source:not null});
            rows=rows.Select(row=>
            {
                if(row.CoveredFamily is not {} covered)return row;
                var candidates=row.Candidates.Where(parent=>!needsAppend &&
                    parent.OrdinaryFamilyChildCount>=covered.Count &&
                    (row.FamilyFor(parent.Id)?.Count==covered.Count ||
                        row.FamilyReviewFor(parent.Id) is {AllowsNewChildren:false} review && review.Rows.Count==covered.Count)).ToArray();
                var keys=candidates.Select(parent=>parent.Id).ToHashSet();
                return row with {Candidates=Array.AsReadOnly(candidates),
                    FamilyMatches=row.FamilyMatches?.Where(pair=>keys.Contains(pair.Key)).ToDictionary(pair=>pair.Key,pair=>pair.Value),
                    FamilyReviews=row.FamilyReviews?.Where(pair=>keys.Contains(pair.Key)).ToDictionary(pair=>pair.Key,pair=>pair.Value)};
            }).ToList();
        }
        var offer=new ScopedMappingOffer(PlanId,rows.AsReadOnly());
        return offer.CanComplete([]) || independent || hasExpansionOffer ? offer : null;
    }

    private static bool CanReviewNewChild(ExcelExistingSourceRow source) =>
        source is {StableId:null,ParentOrdinal:not null,SourceRow:>0} &&
        (source.ExtraJson.Length==0 || source.Basis is {Length:>0 and <=64} &&
            source.ExtraJson==JsonSerializer.Serialize(new Dictionary<string,string>{{"basis",source.Basis}}));

    // Shared proof for a retained, never-written family member. The unfiltered
    // projection exposes this count only for imported, otherwise unlinked rows.
    internal static bool MatchesRetainedFamilyMember(ExcelExistingSourceRow source,ExcelExistingDbRow row,
        ExcelExistingDbRow? parent,int children,bool allowReviewedRename=false) =>
        IsRetainableFamilyMember(row,parent,children) &&
        source.StableId is null && row.SectionPath==source.SectionPath && row.Unit==source.Unit &&
        (parent is null ? source.ParentOrdinal is null && source.ParentName=="" :
            source.ParentOrdinal is not null &&
            (allowReviewedRename || ExcelSourceIdentity.MatchName(row.ExtraJson,row.Name)==source.Name));

    // Unmatched native members may only be retained, never deleted, and
    // must meet the same physical family proof even without an Excel row.
    internal static bool IsRetainableFamilyMember(ExcelExistingDbRow row,ExcelExistingDbRow? parent,int children) =>
        row is {Id:>0,IsImported:true,SourceRow:>0,HasSignedAct:false,AreaMember:false} &&
        RetainedFamilyFormula(row) && row.ParentId==parent?.Id && row.ParentName==(parent?.Name??"") &&
        (parent is null || row.SystemId==parent.SystemId && row.SectionPath==parent.SectionPath) &&
        row.HasChildren==(children!=0) && row.OrdinaryFamilyChildCount==children &&
        row.HasDependencies==(parent is not null || children!=0) &&
        ExcelSourceIdentity.Valid(row.ExtraJson) && ExcelSourceIdentity.FirstName(row.ExtraJson) is not null &&
        ReadImportedQuantity(row.ExtraJson,exactKeys:true) is not null &&
        row.Quantity is >=0 and <=NumberText.MaxNumber;

    // A retained row is NEVER a quantity writer. Retain the
    // exact local arithmetic map with its existing value, using the same
    // formula policy as a native copy. A component only owns qty/purchase;
    // unsupported references, corrupt maps or mismatched values stay blocked.
    internal static bool RetainedFamilyFormula(ExcelExistingDbRow row) =>
        SqlSystemCopyCommand.CopyFormulaValuesMatch(row.Formulas,true,(double)row.Quantity,
            row.ParentId is null?(double?)row.Price:null,(double?)row.PurchasePrice,
            row.ParentId is null?(double?)row.WorkPrice:null);

    internal ExcelExistingUpdatePlan ResolveScopedQuantityMapping(SqlSectionIdentity owner,IReadOnlyList<ScopedMappingChoice> choices,CancellationToken ct=default,
        bool allowFamilyAppend=true)
    {
        var approved=choices.Take(ScopedExcelQuantityBatchEvidence.MaxSelected+1).ToArray();
        var offer=ScopedQuantityMapping(owner,ct,allowFamilyAppend);
        if(offer is null || offer.Rows.Count!=approved.Length || !offer.CanComplete(approved))
            throw new SqlWriteDependencyException("Не подтверждён весь набор пар Excel → SQL. Сравните заново.");
        var mappings=approved.Where(c=>!c.Skipped).ToDictionary(c=>c.Ordinal,c=>c.ExistingId);
        var skipped=approved.Where(c=>c.Skipped).SelectMany(c=>
            (offer.Rows.Single(row=>row.Source.Ordinal==c.Ordinal).CoveredFamily??[]).Prepend(c.Ordinal)).ToHashSet();
        // The user can confirm an exact native target without authorizing any
        // change to its quantity/provenance (including both manually changed and
        // already equal quantities). The same rule is presented in the dialog.
        var familyPairs=offer.Rows.Where(r=>r.CoveredFamily is not null && mappings.ContainsKey(r.Source.Ordinal))
            .SelectMany(r=>r.ResolveFamily(approved.Single(c=>c.Ordinal==r.Source.Ordinal))!.Prepend(
                new ScopedFamilyMatch(r.Source,r.Candidates.Single(c=>c.Id==mappings[r.Source.Ordinal]))))
            .ToArray();
        var families=familyPairs.Where(pair=>pair.Existing is not null).ToDictionary(pair=>pair.Source.Ordinal,pair=>pair.Existing!);
        var familyAdditions=familyPairs.Where(pair=>pair.Existing is null).Select(pair=>pair.Source.Ordinal).ToHashSet();
        var retained=offer.Rows.Where(r=>r.CoveredFamily is null && mappings.ContainsKey(r.Source.Ordinal))
            .Select(r=>(r.Source,Row:r.Candidates.Single(c=>c.Id==mappings[r.Source.Ordinal])))
            .Where(pair=>RetainsReviewedQuantity(pair.Source,pair.Row))
            .ToDictionary(pair=>pair.Source.Ordinal,pair=>pair.Row);
        var aliases=offer.Rows.Where(r=>r.CoveredFamily is null && mappings.ContainsKey(r.Source.Ordinal))
            .Select(r=>(r.Source,Row:r.Candidates.Single(c=>c.Id==mappings[r.Source.Ordinal])))
            .Where(pair=>IsReviewedRename(pair.Source,pair.Row))
            .ToDictionary(pair=>pair.Source.Ordinal,pair=>pair.Row);
        // The legacy flat matcher cannot express duplicate renamed roots or
        // native child membership. Its rebuild is only for the ordinary
        // reviewed rows; the fresh exact family map below owns all families.
        var mapped=RebuildMappings(mappings.Where(pair=>!families.ContainsKey(pair.Key)).ToDictionary(pair=>pair.Key,pair=>pair.Value),ct);

        var reviewedOrdinals=approved.Select(c=>c.Ordinal).ToHashSet();
        var proven=mapped.Differences.Where(d=>d.Source is {} source && reviewedOrdinals.Contains(source.Ordinal)).ToDictionary(d=>d.Source!.Ordinal);
        if(!offer.Rows.All(r=>proven.TryGetValue(r.Source.Ordinal,out var d) && r.Source==d.Source &&
            (skipped.Contains(r.Source.Ordinal) ?
                r.CoveredFamily is not null ||
                d is {Existing:null,Kind:ExcelExistingChangeKind.Ambiguous or ExcelExistingChangeKind.Added or ExcelExistingChangeKind.Conflict} :
            families.ContainsKey(r.Source.Ordinal) ? r.CoveredFamily is not null :
            aliases.TryGetValue(r.Source.Ordinal,out var alias) ?
                d.Existing==alias && d.Kind==ExcelExistingChangeKind.Changed && d.SafeToApply && !d.CanConfirmLegacySource :
            retained.TryGetValue(r.Source.Ordinal,out var keep) ?
                d.Existing==keep && !d.CanConfirmLegacySource &&
                d.Kind is ExcelExistingChangeKind.Changed or ExcelExistingChangeKind.Unchanged or ExcelExistingChangeKind.Conflict :
                d is {Existing:not null,Kind:ExcelExistingChangeKind.Changed,SafeToApply:true,SafeForBulk:true,CanConfirmLegacySource:false} &&
                mappings[r.Source.Ordinal]==d.Existing.Id)))
            throw new SqlWriteDependencyException("Выбранные пары не подтверждают безопасное изменение исходных объёмов.");
        if(skipped.Count!=0 || retained.Count!=0 || aliases.Count!=0 || families.Count!=0)
        {
            // Neither exclusion nor a reviewed retained match is a quantity write.
            // PlanId already binds each chosen ID; add explicit unassigned ordinals.
            mapped.Differences=Array.AsReadOnly(mapped.Differences.Select(d=>d.Source is {} source && skipped.Contains(source.Ordinal) ?
                new ExcelExistingDifference{Kind=ExcelExistingChangeKind.Ambiguous,Source=source,Existing=null,ExplicitlySkipped=true,
                    Explanation="По вашему выбору пропущена строка Excel. Все возможные позиции КП останутся без изменений."} :
                d.Source is {} added && familyAdditions.Contains(added.Ordinal) ?
                new ExcelExistingDifference{Kind=ExcelExistingChangeKind.Added,Source=added,Existing=null,ReviewedNewChild=true,
                    Explanation="По вашему выбору будет добавлена новая комплектующая к подтверждённому SQL-родителю. Существующие комплектующие останутся без изменения."} :
                d.Source is {} member && families.TryGetValue(member.Ordinal,out var familyRow) ?
                new ExcelExistingDifference{Kind=ExcelExistingChangeKind.Conflict,Source=member,Existing=familyRow,
                    ReviewedRetained=true,Explanation="Подтверждена вся семья с физическими SQL ID. Объём, имя, происхождение, цены и прочие поля КП не изменятся."} :
                d.Source is {} kept && retained.ContainsKey(kept.Ordinal) ?
                new ExcelExistingDifference{Kind=d.Kind==ExcelExistingChangeKind.Changed ? ExcelExistingChangeKind.Conflict : d.Kind,
                    Source=kept,Existing=d.Existing,ReviewedRetained=true,
                    Explanation="Соответствие подтверждено. Текущий объём, происхождение, цены и прочие поля КП останутся без записи."} :
                d.Source is {} renamed && aliases.ContainsKey(renamed.Ordinal) ?
                new ExcelExistingDifference {Kind=ExcelExistingChangeKind.Changed,Source=renamed,Existing=d.Existing,
                    SafeToApply=true,SafeForBulk=true,ReviewedRename=true,
                    Explanation=HasUnchangedImportQuantity(aliases[renamed.Ordinal]) ?
                        "Подтверждена смена маркировки Excel. Имя КП и ручные расценки сохраняются; исходная метка и объём изменятся только по вашему выбору." :
                        "Подтверждена смена маркировки Excel. Изменится только исходное имя Excel, ручной объём и его прежняя исходная метка количества останутся без изменений."} :
                d).ToArray());
            if(families.Count!=0)
            {
                var ids=families.Values.Select(row=>row.Id).ToHashSet();
                if(ids.Count!=families.Count || mapped.Differences.Any(d=>d.Source is {} source &&
                    !families.ContainsKey(source.Ordinal) && d.Existing is {} old && ids.Contains(old.Id)))
                    throw new SqlWriteDependencyException("Одна позиция КП не может входить в две семьи Excel.");
                // The old comparison may have found a child under another equal
                // parent label. Preserve those unmatched native rows in the plan.
                var rows=mapped.Differences.Where(d=>d.Source is not null || !ids.Contains(d.Existing!.Id)).ToList();
                var represented=rows.Where(d=>d.Existing is not null).Select(d=>d.Existing!.Id).ToHashSet();
                rows.AddRange(_originalRows.Where(row=>!represented.Contains(row.Id)).Select(row=>new ExcelExistingDifference
                {Kind=ExcelExistingChangeKind.DeletedInSource,Source=null,Existing=row,
                    Explanation="Нет в Excel. Позиция будет сохранена; автоматическое удаление запрещено."}));
                mapped.Differences=rows.AsReadOnly();
                foreach(var pair in families)mappings[pair.Key]=pair.Value.Id;
                mapped._manualMappings=mappings;
                mapped.PlanId=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(mapped.PlanId+"|family:"+
                    string.Join(",",families.OrderBy(pair=>pair.Key).Select(pair=>$"{pair.Key}->{pair.Value.Id}")))));
                if(familyAdditions.Count!=0)
                    mapped.PlanId=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(mapped.PlanId+"|new-child:"+
                        string.Join(",",familyAdditions.Order()))));
                mapped._reviewedChildAppends=familyAdditions;
            }
            if(skipped.Count!=0)
                mapped.PlanId=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(mapped.PlanId+"|skip:"+string.Join(",",skipped.Order()))));
        }
        mapped._reviewedQuantityOwner=owner; // private snapshot of the validated plan; legacy replans cannot inherit approval
        return mapped;
    }

    internal bool MatchesSourceComposition(IReadOnlyList<ExcelExistingDbRow> rows,
        IReadOnlyCollection<string> insertionSystems, CancellationToken token,
        ExcelExistingComposition? composition = null)
    {
        token.ThrowIfCancellationRequested();
        if ((_composition is null) != (composition is null) ||
            _composition is not null && !_composition.Matches(composition, token))
            return false;
        if (_originalRows.Count != rows.Count || _availableSystems.Count != insertionSystems.Count ||
            !_availableSystems.ToHashSet(StringComparer.Ordinal).SetEquals(insertionSystems))
            return false;

        // Match exact identity in either order; selected-row SQL CAS still checks payload.
        var remaining = new Dictionary<long, ExcelExistingDbRow>(_originalRows.Count);
        foreach (var row in _originalRows)
        {
            token.ThrowIfCancellationRequested();
            if (!remaining.TryAdd(row.Id, row)) return false;
        }
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            if (!remaining.Remove(row.Id, out var old) ||
                old.SystemId != row.SystemId || old.ParentId != row.ParentId ||
                old.SectionPath != row.SectionPath || old.ParentName != row.ParentName ||
                old.Number != row.Number || old.Name != row.Name || old.Unit != row.Unit ||
                old.SourceRow != row.SourceRow || old.IsImported != row.IsImported ||
                old.AreaMember != row.AreaMember)
                return false;

            // Unchanged metadata needs no JSON parsing. Changed metadata matters only
            // when the matcher sees a different source name or native area origin.
            if (old.ExtraJson != row.ExtraJson &&
                (MatchName(old) != MatchName(row) ||
                 ExcelSourceIdentity.FirstName(old.ExtraJson) != ExcelSourceIdentity.FirstName(row.ExtraJson) ||
                 row.AreaMember && AreaCollapsePlan.OriginalLocation(old.ExtraJson)?.System !=
                     AreaCollapsePlan.OriginalLocation(row.ExtraJson)?.System))
                return false;
        }
        return remaining.Count == 0;
    }

    public static string Normalize(string? value, bool unit = false)
    {
        var s = (value ?? "").Replace('\u00a0', ' ').Replace('ё', 'е').Replace('Ё', 'Е');
        s = string.Join(" ", s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .ToLowerInvariant();
        return unit ? s.TrimEnd('.').Replace("²", "2").Replace("³", "3") : s;
    }

    internal static bool HasUnchangedImportQuantity(ExcelExistingDbRow row,bool exactKeys=false) =>
        ReadImportedQuantity(row.ExtraJson,exactKeys)==row.Quantity;

    internal static bool MatchesParentImportQuantity(ExcelExistingDbRow row,decimal sourceQuantity)
    {
        var imported=ReadImportedQuantity(row.ExtraJson,exactKeys:true);
        return imported==row.Quantity || imported==sourceQuantity;
    }

    private static decimal? ReadImportedQuantity(string? extra,bool exactKeys)
    {
        if (string.IsNullOrWhiteSpace(extra)) return null;
        try
        {
            using var json = JsonDocument.Parse(extra);
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                !json.RootElement.TryGetProperty("excel_imported_qty", out var item) ||
                item.ValueKind != JsonValueKind.String ||
                !decimal.TryParse(item.GetString(), NumberStyles.Number,
                    CultureInfo.InvariantCulture, out var imported))
                return null;
            if(exactKeys)
            {
                var keys=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if(!json.RootElement.EnumerateObject().All(property=>keys.Add(property.Name)))return null;
            }
            return imported;
        }
        catch (JsonException) { return null; }
    }

    private static string MatchName(ExcelExistingDbRow row)
    {
        return ExcelSourceIdentity.MatchName(row.ExtraJson, row.Name);
    }

    private static string Key(string system, string parent, string name, string unit) =>
        Normalize(system) + "\u001f" + Normalize(parent) + "\u001f" +
        Normalize(name) + "\u001f" + Normalize(unit, true);

    private static bool SameScope(ExcelExistingSourceRow source, ExcelExistingDbRow old) =>
        source.ParentOrdinal is null && (old.ParentId is null || old.AreaMember) &&
        Normalize(source.SectionPath) == Normalize(old.SectionPath) &&
        Normalize(source.ParentName) == Normalize(old.ParentName) &&
        Normalize(source.Unit, true) == Normalize(old.Unit, true);

    // Renaming a grouped detail must not silently change its area/material.
    private static bool CompatibleArea(ExcelExistingSourceRow source, ExcelExistingDbRow old)
    {
        if (!old.AreaMember) return true;
        var before = Area.Material(old.Name, old.Unit);
        var after = Area.Material(source.Name, source.Unit);
        var a = Area.RowArea(old.Name, old.Unit, 1, null);
        var b = Area.RowArea(source.Name, source.Unit, 1, null);
        return before is not null && after is not null && before.Value.Key == after.Value.Key &&
            a is double av && b is double bv && double.IsFinite(av) && double.IsFinite(bv) &&
            Math.Abs(av - bv) < 1e-9 &&
            Area.Sections(old.Name).SequenceEqual(Area.Sections(source.Name)) &&
            Area.KeepSeparateInRectangularMode(old.Name, old.Unit) ==
                Area.KeepSeparateInRectangularMode(source.Name, source.Unit);
    }

    /// <summary>
    /// Exact matches retain precedence. An explicit rename may bind an otherwise
    /// unmatched imported row in the same section and unit, never an occupied ID.
    /// </summary>
    public IReadOnlyList<ExcelExistingDbRow> MappingCandidates(int sourceOrdinal, CancellationToken token = default) =>
        MappingCandidatesCore(sourceOrdinal,token);

    private IReadOnlyList<ExcelExistingDbRow> MappingCandidatesCore(int sourceOrdinal,CancellationToken token,
        IReadOnlySet<int>? reviewingFamilyOrdinals=null)
    {
        token.ThrowIfCancellationRequested();
        var prepared = _ambiguousExact?.GetValueOrDefault(sourceOrdinal);
        var source = prepared?.Source ?? _sourceRows.SingleOrDefault(r => r.Ordinal == sourceOrdinal);
        if (source is null || source.ParentOrdinal is not null) return Array.Empty<ExcelExistingDbRow>();
        var key = Key(source.SectionPath, source.ParentName, source.Name, source.Unit);
        var reserved = _manualMappings.Where(m => m.Key != sourceOrdinal)
            .Select(m => m.Value).ToHashSet();
        var exact = prepared?.Rows ?? _originalRows.Where(old =>
            Key(old.SectionPath, old.ParentName, MatchName(old), old.Unit) == key).ToArray();
        var occupied = Differences.Where(d => d.Source is not null && d.Source.Ordinal != sourceOrdinal &&
            reviewingFamilyOrdinals?.Contains(d.Source.Ordinal)!=true &&
            d.Existing is not null && d.Kind != ExcelExistingChangeKind.Ambiguous)
            .Select(d => d.Existing!.Id).ToHashSet();
        var allowRename = exact.Length == 0 && source.StableId is null &&
            (_sourceRows.Count(r => Key(r.SectionPath, r.ParentName, r.Name, r.Unit) == key) == 1 ||
                reviewingFamilyOrdinals is not null && _sourceRows.Where(r=>Key(r.SectionPath,r.ParentName,r.Name,r.Unit)==key)
                    .All(row=>reviewingFamilyOrdinals.Contains(row.Ordinal)));
        var incomingKeys = allowRename ? _sourceRows.Select(r => Key(r.SectionPath, r.ParentName, r.Name, r.Unit)).ToHashSet() : null;
        var result = (allowRename ? _originalRows : exact).Where(old =>
            {
                token.ThrowIfCancellationRequested();
                return (source.StableId is null || source.StableId == old.Id) &&
                    !reserved.Contains(old.Id) && !occupied.Contains(old.Id) &&
                    (incomingKeys is null || (old.IsImported && SameScope(source, old) &&
                        !incomingKeys.Contains(Key(old.SectionPath, old.ParentName, MatchName(old), old.Unit)) &&
                        CompatibleArea(source, old)));
            }).OrderBy(old => old.Id).ToArray();
        token.ThrowIfCancellationRequested();
        return result;
    }

    /// <summary>
    /// Explicit one-to-one assignment. Replanning discards checkbox selections.
    /// </summary>
    public ExcelExistingUpdatePlan WithExplicitMapping(int sourceOrdinal, long existingId,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!Differences.Any(d => d.Source?.Ordinal == sourceOrdinal && d.CanMap))
            throw new InvalidOperationException("Выберите новую, неоднозначную или старую строку без исходной маркировки.");
        if (!MappingCandidates(sourceOrdinal, token).Any(row => row.Id == existingId))
            throw new InvalidOperationException("ID не является безопасным кандидатом этого договора.");
        var mappings = new Dictionary<int, long>(_manualMappings) { [sourceOrdinal] = existingId };
        return RebuildMappings(mappings,token);
    }

    private ExcelExistingUpdatePlan RebuildMappings(IReadOnlyDictionary<int,long> mappings,CancellationToken token) =>
        Build(ContractId, Revision, FileSha256, _originalRows,
            _sourceRows, _availableSystems, _contractLocked, _originalScope, mappings, token, _additionBlocker, DocumentBaseline, _composition);

    public static IReadOnlyList<ExcelExistingSourceRow> Flatten(IReadOnlyList<ExcelImportBlock> blocks,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var result = new List<ExcelExistingSourceRow>();
        var ordinal = 0;
        foreach (var block in blocks)
        foreach (var section in block.Sections)
        {
            var path = string.IsNullOrWhiteSpace(section.Parent)
                ? section.Name : section.Parent + " / " + section.Name;
            foreach (var position in section.Positions)
            {
                token.ThrowIfCancellationRequested();
                var top = ++ordinal;
                result.Add(NewRow(position, top, null, path, ""));
                foreach (var child in position.Children)
                {
                    token.ThrowIfCancellationRequested();
                    result.Add(NewRow(child, ++ordinal, top, path, position.Name));
                }
            }
        }
        return result;
    }

    private static ExcelExistingSourceRow NewRow(ExcelImportPosition p, int ordinal,
        int? parent, string system, string parentName)
    {
        long? stable = null;
        foreach (var key in new[] { "gmc_position_id", "position_id" })
            if (p.Extra.TryGetValue(key, out var id) &&
                long.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) &&
                parsed > 0)
            {
                stable = parsed;
                break;
            }
        var basis = p.Extra.TryGetValue("basis", out var b) ? b : "";
        var extra = p.Extra.Count == 0 ? "" : JsonSerializer.Serialize(p.Extra);
        return new(ordinal, parent, system, parentName, p.Number, p.Name, p.Unit,
            p.Quantity, p.Price, p.PurchasePrice, p.WorkPrice, p.Note, p.SourceRow,
            stable, basis, extra);
    }

    public static ExcelExistingUpdatePlan Build(long contractId, string revision, string fileSha256,
        IReadOnlyList<ExcelExistingDbRow> existing,
        IReadOnlyList<ExcelExistingSourceRow> incoming,
        IReadOnlyCollection<string> availableSystems, bool contractLocked = false,
        string scopeKey = "", IReadOnlyDictionary<int, long>? explicitMappings = null,
        CancellationToken token = default, Func<ExcelExistingSourceRow, string?>? additionBlocker = null,
        CellWriteBaseline? documentBaseline = null, ExcelExistingComposition? composition = null)
    {
        token.ThrowIfCancellationRequested();
        if (contractId <= 0 || string.IsNullOrWhiteSpace(revision) ||
            fileSha256.Length != 64 || !fileSha256.All(Uri.IsHexDigit))
            throw new ArgumentException("Нет корректного договора, ревизии или SHA-256 Excel.");
        if (documentBaseline is not null && documentBaseline.ContractId != contractId)
            throw new ArgumentException("Снимок относится к другому договору.", nameof(documentBaseline));
        if (composition is not null && composition.ContractId != contractId)
            throw new ArgumentException("Состав относится к другому договору.", nameof(composition));
        if (incoming.Count > 100_000 || incoming.Count == 0)
            throw new ArgumentException("Выбери непустой Excel до 100 000 позиций.");
        var sourceByOrdinal = new Dictionary<int, ExcelExistingSourceRow>(incoming.Count);
        foreach (var source in incoming)
        {
            token.ThrowIfCancellationRequested();
            if (!sourceByOrdinal.TryAdd(source.Ordinal, source))
                throw new ArgumentException("Повторяющиеся идентификаторы исходных строк.");
        }
        var mappings = explicitMappings is null
            ? new Dictionary<int, long>() : new Dictionary<int, long>(explicitMappings);
        if (mappings.Values.Distinct().Count() != mappings.Count)
            throw new InvalidOperationException("Несколько Excel-строк нельзя сопоставить одной SQL-позиции.");
        var byId = existing.ToDictionary(r => r.Id);
        var originalNames = existing.ToDictionary(r => r.Id, MatchName);
        var byKey = existing.GroupBy(r => Key(r.SectionPath, r.ParentName, originalNames[r.Id], r.Unit))
            .ToDictionary(g => g.Key, g => g.ToArray());
        var incomingGroups = incoming.GroupBy(r => Key(r.SectionPath, r.ParentName, r.Name, r.Unit))
            .ToDictionary(g => g.Key, g => g.Count());
        foreach (var mapping in mappings)
        {
            token.ThrowIfCancellationRequested();
            var source = sourceByOrdinal.GetValueOrDefault(mapping.Key);
            if (source is null || source.ParentOrdinal is not null ||
                !byId.TryGetValue(mapping.Value, out var current) ||
                source.StableId is long stable && stable != current.Id)
                throw new InvalidOperationException("Ручное сопоставление нарушает ID или область договора.");
            var incomingKey = Key(source.SectionPath, source.ParentName, source.Name, source.Unit);
            var oldKey = Key(current.SectionPath, current.ParentName, originalNames[current.Id], current.Unit);
            if (incomingKey != oldKey &&
                (source.StableId is not null || !current.IsImported || !SameScope(source, current) ||
                 byKey.ContainsKey(incomingKey) || incomingGroups[incomingKey] != 1 ||
                 incomingGroups.ContainsKey(oldKey) || !CompatibleArea(source, current)))
                throw new InvalidOperationException("Нельзя менять соответствие занятой позиции, раздел, единицу или геометрию свёртки.");
        }
        var reservedIds = mappings.Values.ToHashSet();
        // A visible manual name or historical first name is evidence of a
        // possible duplicate, but never a second automatic matching key.
        var nearNames = new HashSet<string>(existing.SelectMany(r =>
            new[] { originalNames[r.Id], r.Name, ExcelSourceIdentity.FirstName(r.ExtraJson) ?? "" }
                .Where(n => n.Length > 0)
                .Select(n => Normalize(r.SectionPath) + "\u001f" + Normalize(r.ParentName) + "\u001f" + Normalize(n))),
            StringComparer.Ordinal);
        var duplicateStableIds = incoming.Where(r => r.StableId is not null)
            .GroupBy(r => r.StableId!.Value).Where(g => g.Count() > 1)
            .Select(g => g.Key).ToHashSet();
        var nearNumbers = new HashSet<string>(existing.Where(r => !string.IsNullOrWhiteSpace(r.Number))
            .Select(r => Normalize(r.SectionPath) + "\u001f" + Normalize(r.ParentName) +
                "\u001f" + Normalize(r.Number) + "\u001f" + Normalize(r.Unit, true)), StringComparer.Ordinal);
        // If an old imported row disappeared from the new list, a new name
        // in that same scope might be its replacement. Do not bulk-add it.
        static string Scope(string system, string parent, string unit) =>
            Key(system, parent, "", unit);
        var unmatchedScopes = existing.Where(r => r.IsImported && (r.ParentId is null || r.AreaMember) &&
                !incomingGroups.ContainsKey(Key(r.SectionPath, r.ParentName, originalNames[r.Id], r.Unit)) &&
                !reservedIds.Contains(r.Id))
            .Select(r => Scope(r.SectionPath, r.ParentName, r.Unit)).ToHashSet();
        var available = new HashSet<string>(availableSystems.Select(x => Normalize(x)), StringComparer.Ordinal);
        token.ThrowIfCancellationRequested();
        Dictionary<int,(ExcelExistingSourceRow Source,ExcelExistingDbRow[] Rows)>? ambiguousExact = null;
        var matched = new HashSet<long>();
        var diffs = new List<ExcelExistingDifference>(incoming.Count + existing.Count);

        foreach (var source in incoming.OrderBy(x => x.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(source.Name) || source.Name.Length > 2000 ||
                source.Unit.Length > 32 || source.Number.Length > 32 ||
                source.Note.Length > 10_000 || source.Basis.Length > 64 ||
                source.Quantity < 0 || source.Price < 0 ||
                source.PurchasePrice < 0 || source.WorkPrice < 0)
                throw new ArgumentException("Неверные значения Excel, строка " + source.SourceRow);
            var key = Key(source.SectionPath, source.ParentName, source.Name, source.Unit);
            var candidates = byKey.GetValueOrDefault(key) ?? Array.Empty<ExcelExistingDbRow>();
            ExcelExistingDbRow? row = null;
            string? issue = null;
            if (mappings.TryGetValue(source.Ordinal, out var explicitlyChosenId))
            {
                row = byId[explicitlyChosenId]; // validated 1:1 contract-scoped mapping
            }
            else if (source.StableId is long stableId)
            {
                if (duplicateStableIds.Contains(stableId))
                    issue = "Один ID указан в нескольких строках Excel. Требуется явное сопоставление 1:1.";
                else if (!byId.TryGetValue(stableId, out row))
                    issue = "Указанный устойчивый ID отсутствует в выбранном договоре.";
                else if (Key(row.SectionPath, row.ParentName, originalNames[row.Id], row.Unit) != key)
                    issue = "Устойчивый ID указывает на строку с другой системой, родителем, именем или единицей.";
            }
            else if (incomingGroups[key] > 1 || candidates.Length > 1)
                issue = "Повторяющиеся строки Excel или несколько одинаковых позиций в смете. Автовыбор запрещён.";
            else if (candidates.Length == 1)
                row = candidates[0];
            if (!mappings.ContainsKey(source.Ordinal) && row is not null &&
                reservedIds.Contains(row.Id))
                issue = "SQL-позиция закреплена за другой Excel-строкой вручную.";

            if (issue is not null || (row is not null && !matched.Add(row.Id)))
            {
                if (source.StableId is null && source.ParentOrdinal is null && candidates.Length != 0)
                    (ambiguousExact ??= new()).Add(source.Ordinal,(source,candidates));
                diffs.Add(new ExcelExistingDifference
                {
                    Kind = ExcelExistingChangeKind.Ambiguous, Source = source, Existing = row,
                    Explanation = issue ?? "Несколько строк Excel претендуют на одну позицию."
                });
                continue;
            }

            if (row is null)
            {
                // Similar old rows with a manually edited name/unit are conflicts,
                // not automatic additions. Never silently create a duplicate.
                var nearName = Normalize(source.SectionPath) + "\u001f" +
                    Normalize(source.ParentName) + "\u001f" + Normalize(source.Name);
                var nearNumber = Normalize(source.SectionPath) + "\u001f" +
                    Normalize(source.ParentName) + "\u001f" + Normalize(source.Number) +
                    "\u001f" + Normalize(source.Unit, true);
                var near = nearNames.Contains(nearName) ||
                    source.Number.Length > 0 && nearNumbers.Contains(nearNumber);
                var canAdd = !near && !contractLocked && source.ParentOrdinal is null &&
                    available.Contains(Normalize(source.SectionPath)) && incomingGroups[key] == 1;
                var additionIssue = canAdd ? additionBlocker?.Invoke(source) : null;
                canAdd &= additionIssue is null;
                var possibleRename = unmatchedScopes.Contains(Scope(source.SectionPath, source.ParentName, source.Unit));
                diffs.Add(new ExcelExistingDifference
                {
                    Kind = canAdd ? ExcelExistingChangeKind.Added : ExcelExistingChangeKind.Conflict,
                    Source = source, Existing = null, SafeToApply = canAdd,
                    SafeForBulk = canAdd && !possibleRename,
                    Explanation = canAdd ? (possibleRename
                        ? "В разделе есть отсутствующая в Excel позиция той же единицы. Проверьте сопоставление 1:1 или подтвердите добавление отдельно."
                        : "Новая позиция в существующем разделе. При подходящем режиме попадёт в группу м²; действующие расценки сохраняются.") :
                    additionIssue ?? "Похожая существующая строка, новый/неоднозначный раздел, новый компонент либо заблокированный договор. Добавление требует проверки."
                });
                continue;
            }

            var quantityChanged = row.Quantity != source.Quantity;
            var rememberRename = mappings.ContainsKey(source.Ordinal) &&
                Normalize(originalNames[row.Id]) != Normalize(source.Name);
            var missingLegacySource = incomingGroups[key] == 1 && candidates.Length == 1 &&
                ExcelSourceIdentity.FirstName(row.ExtraJson) is null;
            var confirmLegacySource = mappings.ContainsKey(source.Ordinal) && missingLegacySource;
            var selectedChange = quantityChanged || rememberRename || confirmLegacySource;
            var priceChanged = row.Price != source.Price ||
                row.PurchasePrice != source.PurchasePrice || row.WorkPrice != source.WorkPrice;
            var noteChanged = !string.Equals(row.Note, source.Note, StringComparison.Ordinal);
            var restricted = contractLocked || !row.IsImported || row.HasDependencies ||
                row.HasSignedAct || !ExcelSourceIdentity.Valid(row.ExtraJson) ||
                !string.IsNullOrWhiteSpace(row.Formulas) &&
                row.Formulas != "{}";
            var hasBaseline = HasUnchangedImportQuantity(row);
            var canConfirmLegacySource = missingLegacySource && !mappings.ContainsKey(source.Ordinal) &&
                !restricted && SameScope(source, row);
            var warning = restricted
                ? "Изменение объёма защищено: ручная строка, формула, связь с КС/ДС/этапами/закупками либо блокировка."
                : hasBaseline
                    ? "Исходный объём соответствует зафиксированному значению Excel."
                    : "Исходный объём не подтверждён: возможно ручное изменение. Только индивидуальное подтверждение; массовый выбор запрещён.";
            if (canConfirmLegacySource) warning += " Первая маркировка не сохранена. Можно подтвердить соответствие 1:1 даже без изменения объёма.";
            if (rememberRename || confirmLegacySource) warning += " Подтверждённое исходное имя будет запомнено после применения; маркировка КП не изменится.";
            if (row.AreaMember) warning += " Исходная деталь свёртки м²: пересчитается площадь сводной строки без изменения её расценок и поставщика.";
            if (priceChanged) warning += " Цены Excel отличаются; сохранены ручные цены сметы.";
            if (noteChanged) warning += " Примечание отличается; исходное примечание сохранено.";
            diffs.Add(new ExcelExistingDifference
            {
                Kind = selectedChange ? (restricted ? ExcelExistingChangeKind.Conflict : ExcelExistingChangeKind.Changed)
                    : priceChanged || noteChanged ? ExcelExistingChangeKind.Conflict : ExcelExistingChangeKind.Unchanged,
                Source = source, Existing = row,
                SafeToApply = selectedChange && !restricted,
                CanConfirmLegacySource = canConfirmLegacySource,
                SafeForBulk = quantityChanged && !rememberRename && !confirmLegacySource && !restricted && hasBaseline,
                // On an exact ordinary match, differing prices or notes
                // without a quantity change are not a competing edit.
                ReferenceOnlyPriceNoteDifference = !selectedChange && (priceChanged || noteChanged) &&
                    !restricted && !missingLegacySource && !mappings.ContainsKey(source.Ordinal) &&
                    incomingGroups[key] == 1 && candidates.Length == 1 && !row.AreaMember &&
                    source.ParentOrdinal is null && row.ParentId is null &&
                    source.ParentName.Length == 0 && row.ParentName.Length == 0 &&
                    source.SectionPath == row.SectionPath && source.Unit == row.Unit &&
                    source.Name == originalNames[row.Id],
                Explanation = warning
            });
        }

        foreach (var old in existing)
        {
            token.ThrowIfCancellationRequested();
            if (!matched.Contains(old.Id))
                diffs.Add(new ExcelExistingDifference
                {
                    Kind = ExcelExistingChangeKind.DeletedInSource, Source = null,
                    Existing = old, Explanation = "Нет в Excel. Позиция будет сохранена; автоматическое удаление запрещено."
                });
        }

        // PlanId binds one reviewed source to one revision and the exact read snapshot.
        var serial = new StringBuilder();
        var scopeHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scopeKey))).ToLowerInvariant();
        serial.Append(contractId).Append('|').Append(revision).Append('|')
            .Append(fileSha256.ToLowerInvariant()).Append('|').Append(scopeHash);
        composition?.AppendFingerprint(serial, token);
        foreach (var old in existing.OrderBy(x => x.Id))
        {
            token.ThrowIfCancellationRequested();
            serial.Append('|').Append(JsonSerializer.Serialize(old));
        }
        foreach (var row in incoming.OrderBy(x => x.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            serial.Append('|').Append(JsonSerializer.Serialize(row));
        }
        foreach (var mapping in mappings.OrderBy(m => m.Key))
        {
            token.ThrowIfCancellationRequested();
            serial.Append("|manual:").Append(mapping.Key).Append("->").Append(mapping.Value);
        }
        token.ThrowIfCancellationRequested();
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(serial.ToString())));
        var plan = new ExcelExistingUpdatePlan(contractId, revision, fileSha256.ToLowerInvariant(),
            scopeHash, id, diffs)
        {
            DocumentBaseline = documentBaseline,
            _originalRows = existing.ToArray(),
            _sourceRows = incoming.ToArray(),
            _availableSystems = availableSystems.ToArray(),
            _composition = composition,
            _contractLocked = contractLocked,
            _originalScope = scopeKey,
            _additionBlocker = additionBlocker,
            _manualMappings = mappings,
            _ambiguousExact = ambiguousExact
        };
        token.ThrowIfCancellationRequested();
        return plan;
    }

    public string OperationId()
    {
        var actions = string.Join("|", Differences
            .Where(d => d.Action != ExcelExistingAction.Skip)
            .OrderBy(d => d.Source?.Ordinal ?? int.MaxValue)
            .Select(d => (d.Source?.Ordinal.ToString(CultureInfo.InvariantCulture) ?? "") +
                ":" + d.Action + ":" + (d.Existing?.Id.ToString(CultureInfo.InvariantCulture) ?? "")));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(PlanId + "|" + actions)));
    }

    public IReadOnlyList<ExcelExistingDifference> Selected()
    {
        var selected = Differences.Where(d => d.Action != ExcelExistingAction.Skip).ToArray();
        if (selected.Length == 0) throw new InvalidOperationException("Нет выбранных безопасных изменений.");
        if (selected.Any(d => !d.SafeToApply ||
            d.Action != (d.Kind == ExcelExistingChangeKind.Added
                ? ExcelExistingAction.AddPosition : ExcelExistingAction.ApplyQuantity)))
            throw new InvalidOperationException("Запрещено применять неоднозначные или защищённые изменения.");
        return selected;
    }
}
