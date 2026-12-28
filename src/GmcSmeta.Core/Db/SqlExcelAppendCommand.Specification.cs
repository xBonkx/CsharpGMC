using System.Buffers.Binary;
using System.Data;
using System.Text.Json;
using System.Text.Json.Serialization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using RootTarget = GmcSmeta.Core.Db.SqlKpCopyUndoSql.RootAppendTarget;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlExcelAppendCommand
{
    private sealed record KeptEvidence(int Count, string Identity);
    private sealed record SpecStep(string FileHash, string Catalog, bool Removing,
        SqlWriteGeneratedIds.RequestIdentity? Previous, string? PreviousArtifact=null,
        [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] KeptEvidence? Kept=null,
        [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] CatalogInput[]? Created=null,
        [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] long? ExistingSection=null,
        [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] int? ExistingOrder=null,
        [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] RootTarget[]? ExistingTargets=null,
        [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] ChildAppendTarget? ChildParent=null,
        [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? QuantityProof=null,
        [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] ChildAppendTarget[]? ChildParents=null,
        [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? ReviewProof=null);
    internal sealed record SectionProof(long[] Ids, int Order, long Audit, string Graph, string AuditDigest);
    private readonly SpecStep? spec;
    private readonly string sourceFile;
    internal bool SupportsOwnHistory => spec is not null;
    internal string SpecFileHash => spec!.FileHash;
    internal string NewCatalogNotice => spec?.Created is {Length:>0} additions ?
        $" Новых наименований в общем справочнике: {additions.Length}. После отмены импорта они останутся в справочнике." : "";
    internal bool RemovesSection => spec is { Removing:true };
    internal bool AddsExistingRoot => spec?.ExistingSection is not null || spec?.ExistingTargets is not null;
    private RootTarget[] RootTargets => spec!.ExistingTargets ?? [new(spec.ExistingSection!.Value,spec.ExistingOrder!.Value)];
    private bool MixedAppend => spec?.ExistingTargets is { } targets && targets.Any(t=>t.Id==0);
    private bool HasExternalChildren => spec?.ChildParent is not null || spec?.ChildParents is {Length:>0};
    private bool ChildOnly => HasExternalChildren && ChildTargetsWithSpans.Sum(p=>p.Span!.Count)==SectionRows;
    private ChildAppendTarget[] ChildTargets => spec?.ChildParents ?? (spec?.ChildParent is { } parent ? [parent] : []);
    private ChildOrderShift[]? ChildShifts => spec?.ChildParents is { } parents && parents.Any(p=>p.Shifts is {Length:>0})
        ? parents.SelectMany(p=>p.Shifts??[]).ToArray() : spec?.ChildParent?.Shifts;
    private ChildAppendTarget[] ChildTargetsWithSpans => WithChildSpans(RootTargets.Select(t=>t.Id).ToArray(),RowCounts,ChildTargets,RootTargets.Select(t=>t.Order).ToArray());
    private SqlServerExcelPositionBatch.ExternalParent[]? ExternalParents
    {
        get
        {
            if(!HasExternalChildren)return null;
            var groups=ChildTargetsWithSpans.ToLookup(parent=>parent.Span!.SectionId);
            var map=new List<SqlServerExcelPositionBatch.ExternalParent>();int index=0;
            var targets=RootTargets;var counts=RowCounts;
            for(int section=0;section<targets.Length;section++)
            {
                int next=checked(index+counts[section]);
                foreach(var parent in groups[targets[section].Id])
                {
                    var span=parent.Span!;
                    map.Add(new(span.SectionId,parent.Id,index,span.Count,span.Order!.Value));
                    index=checked(index+span.Count);
                }
                index=next;
            }
            return map.ToArray();
        }
    }
    private bool StagedExistingAppend => AddsExistingRoot && (MixedAppend || Layout.Components!=0 || HasExternalChildren);
    private HashSet<string>? existingPaths;
    internal bool AddsToExistingSection(string name) => AddsExistingRoot && (!MixedAppend ||
        LazyInitializer.EnsureInitialized(ref existingPaths,()=>blocks.Single().Sections.Zip(RootTargets)
            .Where(pair=>pair.Second.Id>0).Select(pair=>pair.First.Name).ToHashSet(StringComparer.Ordinal)).Contains(name));
    internal string SectionDescription => HasExternalChildren ? (ChildOnly ? (spec!.ChildParent is { } parent ? $"комплектующие ({SectionRows}) к позиции «{parent.Name}»" : $"комплектующие ({SectionRows}) к позициям ({ChildTargets.Length}) в существующих разделах") :
        $"комплектующие к существующим позициям и новые позиции ({SectionRows}) в {(MixedAppend ? "новых и существующих" : "существующих")} разделах ({sectionCount})") : MixedAppend ? $"позиции ({SectionRows}) в новые и существующие разделы ({sectionCount})" : AddsExistingRoot
        ? (SectionRows==1 ? $"позицию «{blocks[0].Sections[0].Positions[0].Name}»" : $"позиции ({SectionRows})")+
            (sectionCount==1 ? $" в раздел «{blocks[0].Sections[0].Name}»" : $" в существующие разделы ({sectionCount})") : sectionCount == 1
        ? $"раздел «{blocks[0].Sections[0].Name}»" : $"разделы ({sectionCount})";
    internal int UnchangedRows => spec?.Kept?.Count ?? 0;
    internal int ChangedQuantities => quantityEvidence?.Edits.Count??0;
    internal bool ChangesQuantity(int ordinal) => quantityEvidence?.Edits.Any(edit=>edit.SourceOrdinal==ordinal)==true;
    internal bool KeepsReceivingParent(long id) => ChildTargets.Any(parent=>parent.Id==id);
    internal sealed record FamilyLayout(int[] RowsPerSection, int[]? ParentOrdinals, int Rows,int Components);
    private FamilyLayout? familyLayout;
    private FamilyLayout Layout => LazyInitializer.EnsureInitialized(ref familyLayout,()=>DescribeFamilies(blocks[0]));
    internal static FamilyLayout DescribeFamilies(ExcelImportBlock b)
    {
        var counts=b.Sections.Select(s=>s.Positions.Sum(p=>checked(1+p.Children.Count))).ToArray();
        int rows=counts.Sum(),children=rows-b.Sections.Sum(s=>s.Positions.Count);
        if (children==0)return new(counts,null,rows,0);
        var parents=new int[rows];int index=0;
        foreach (var section in b.Sections)
        foreach (var p in section.Positions)
        {
            int root=++index;
            foreach (var _ in p.Children) parents[index++]=root;
        }
        return new(counts,parents,rows,children);
    }
    internal int ComponentRows => Layout.Components+(ExternalParents?.Sum(p=>p.Count)??0);
    internal int SectionRows => Layout.Rows;
    private int[] RowCounts => Layout.RowsPerSection;
    private int IdCount => SectionRows + sectionCount;
    private static int SectionBytes(int count,int sections,int edges=0) => checked(SqlWriteGeneratedIds.PayloadBytes(count) +
        sizeof(int) + sizeof(long) + 2 * Sha256Bytes + (sections > 1 ? sections * sizeof(int) : 0) + edges * sizeof(int));
    private int ProofBytes => SectionBytes(IdCount, sectionCount,Layout.ParentOrdinals?.Length ?? 0);
    private string MarkerSections(SectionProof p) => JsonSerializer.Serialize((AddsExistingRoot ? p.Ids.Skip(sectionCount) : p.Ids.Take(sectionCount)).Order());
    private static SqlWriteDependencyException Stale() => new("Не подтверждены исходный состав КП, каталог или собственная квитанция Excel. Обновите КП.");

    internal sealed record KeptRow(ExcelExistingSourceRow Source, ExcelExistingDbRow Existing,bool PreserveParentQuantity=false,bool RetainsOrdinaryValues=false);
    internal sealed record ChildOrderShift(long Id,int Before,int After);
    internal sealed record ChildAppendSpan(long SectionId,int Count,int? Order=null);
    internal sealed record ChildAppendTarget(long Id,string Name,int ExistingChildren,
        [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] ChildOrderShift[]? Shifts=null,
        [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] ChildAppendSpan? Span=null);
    internal sealed record ChildOrderPlan(int Order,ChildOrderShift[] Shifts);
    internal sealed record SectionSelection(ExcelImportBlock Added,IReadOnlyList<KeptRow> Kept,long[] ExistingSections,
        ChildAppendTarget? ChildParent=null,int[]? ChangedOrdinals=null,IReadOnlyList<ExcelExistingSourceRow>? Appended=null,
        ChildAppendTarget[]? ChildParents=null,string? ReviewProof=null)
    {
        internal ChildAppendTarget[] ParentTargets => ChildParents ?? (ChildParent is { } parent ? [parent] : []);
    }

    internal static bool IsNewOrdinarySection(ExcelImportBlock block,IReadOnlyList<ExcelExistingDifference> differences,
        IReadOnlyList<ExcelExistingSectionIdentity> native) => SelectNewSections(block,differences,native) is not null;

    internal static SectionSelection? SelectNewSections(ExcelImportBlock block,ExcelExistingUpdatePlan plan,
        IReadOnlyList<ExcelExistingSectionIdentity> native,SqlSectionIdentity owner,bool includeQuantity) =>
        SelectNewSections(block,plan.Differences,native,includeQuantity,diff=>plan.IsReviewedMapping(owner,diff),
            plan.ReviewedNoWriteProof(owner),diff=>plan.IsReviewedChildAppend(owner,diff));

    internal static SectionSelection? SelectNewSections(ExcelImportBlock block,IReadOnlyList<ExcelExistingDifference> differences,
        IReadOnlyList<ExcelExistingSectionIdentity> native,bool includeQuantity=false) =>
        SelectNewSections(block,differences,native,includeQuantity,null,null,null);

    private static SectionSelection? SelectNewSections(ExcelImportBlock block,IReadOnlyList<ExcelExistingDifference> differences,
        IReadOnlyList<ExcelExistingSectionIdentity> native,bool includeQuantity,Func<ExcelExistingDifference,bool>? reviewedMapping,string? reviewProof,
        Func<ExcelExistingDifference,bool>? reviewedChildAppend)
    {
        static string Normal(string? value)=>ExcelExistingUpdatePlan.Normalize(value);
        // The parser keeps the dedicated native "Обоснование" column in Extra too.
        // Never admit arbitrary metadata or a value the NVARCHAR(64) writer would truncate.
        static bool PlainOrBasis(ExcelImportPosition p)=>p.Extra.Count==0 ||
            p.Extra.Count==1 && p.Extra.TryGetValue("basis",out var basis) && basis is { Length: >0 and <=64 };
        static (string,string,string) Key(string section,string name,string unit)=>
            (Normal(section),Normal(name),ExcelExistingUpdatePlan.Normalize(unit,true));
        if (block.HasUnusableFormulaCache || block.Sections.Count is 0 or > MaxSections || block.Warnings.Count != 0 || block.Checks.Any(x=>!x.Passed) ||
            block.Sections.Any(s=>s.Parent.Length!=0 || s.Smr.HasValue || s.Positions.Count==0 || string.IsNullOrWhiteSpace(s.Name)) ||
            block.Sections.Sum(s=>s.Positions.Sum(p=>1L+p.Children.Count)) + block.Sections.Count > SqlWriteGeneratedIds.MaxCount) return null;
        var rooms=new Dictionary<string,ExcelExistingSectionIdentity?>(StringComparer.Ordinal);
        void Register(string name,ExcelExistingSectionIdentity section)
        {
            if (!rooms.TryAdd(name,section) && rooms[name]?.Id!=section.Id)rooms[name]=null;
        }
        foreach(var s in native)
        {
            Register(Normal(s.Name),s);
            if(s.ParentName is {Length:>0} parent)Register(Normal(parent+" / "+s.Name),s);
        }
        var keptPaths=block.Sections.Select(s=>Normal(s.Name)).Where(rooms.ContainsKey).ToHashSet(StringComparer.Ordinal);
        var flat=ExcelExistingUpdatePlan.Flatten([block]);
        var at=new ExcelExistingDifference?[flat.Count];
        var oldKeys=new HashSet<(string,string,string)>();
        var duplicateKeys=new HashSet<(string,string,string)>();
        var oldIds=new HashSet<long>();
        var hasKeptFamily=block.Sections.Any(s=>keptPaths.Contains(Normal(s.Name)) && s.Positions.Any(p=>p.Children.Count!=0));
        Dictionary<(string,string),int>? rootLabels=hasKeptFamily ? new() : null;
        foreach(var diff in differences)
        {
            if (keptPaths.Count!=0 && diff.Existing is { } old && keptPaths.Contains(Normal(old.SectionPath)))
            {
                if (old.Id<=0 || !oldIds.Add(old.Id))return null;
                if (old.ParentId is null && old.ParentName=="")
                {
                    var visible=Key(old.SectionPath,old.Name,old.Unit);
                    var matched=Key(old.SectionPath,ExcelSourceIdentity.MatchName(old.ExtraJson,old.Name),old.Unit);
                    if(rootLabels is not null)
                    {
                        var label=(visible.Item1,visible.Item2);
                        rootLabels[label]=1+rootLabels.GetValueOrDefault(label);
                        if(matched.Item2!=visible.Item2)
                            rootLabels[(matched.Item1,matched.Item2)]=1+rootLabels.GetValueOrDefault((matched.Item1,matched.Item2));
                    }
                    if (!oldKeys.Add(visible))duplicateKeys.Add(visible);
                    if (matched!=visible && !oldKeys.Add(matched))duplicateKeys.Add(matched);
                }
            }
            if(diff.Source is not { } source)
            {
                if(diff is not { Kind:ExcelExistingChangeKind.DeletedInSource, Existing:not null,
                    Action:ExcelExistingAction.Skip })return null;
                continue;
            }
            var ordinal=source.Ordinal-1;
            if ((uint)ordinal>=(uint)flat.Count || at[ordinal] is not null || source!=flat[ordinal])return null;
            at[ordinal]=diff;
        }
        var names=new HashSet<string>(StringComparer.Ordinal);
        var sourceRows=new HashSet<int>();
        // Repeated incoming keys are permitted only when EVERY occurrence
        // belongs to its own explicitly reviewed physical quantity target.
        var keys=new Dictionary<(string,string,string),bool>();
        var keep=new List<KeptRow>();
        ILookup<long,ExcelExistingDifference>? reviewedNativeChildren=null;
        // Audit key still denotes the entire reviewed worksheet span. Do not mask a
        // previous import by minting a shorter range for the selected sections.
        var added=new ExcelImportBlock { Sheet=block.Sheet, FirstRow=block.FirstRow, LastRow=block.LastRow };
        var existingSections=new List<long>();
        var seenExistingSections=new HashSet<long>();
        var childParents=new List<ChildAppendTarget>();
        var changed=new List<int>();
        var appended=new List<ExcelExistingSourceRow>();
        int index=0;
        foreach(var section in block.Sections)
        {
            string path=Normal(section.Name);
            if (!names.Add(path))return null;
            bool exists=rooms.TryGetValue(path,out var owner);
            if(exists && (owner is not { Id:>0,ParentId:null,ParentName:null or "" } || owner.Value.Name!=section.Name))
                return null;
            // Duplicate parent labels remain forbidden for automatic append
            // and matching. Only the complete fresh ordinal->native family
            // review (or explicit whole-family skip) may disambiguate them.
            var repeatedParentLabels=section.Positions.GroupBy(p=>Normal(p.Name))
                .Where(group=>group.Skip(1).Any() && group.Any(p=>p.Children.Count!=0))
                .Select(group=>group.Key).ToHashSet(StringComparer.Ordinal);
            ExcelImportSection? selected=null;
            var ordinaryTail=new List<ExcelImportPosition>();
            foreach(var p in section.Positions)
            {
                if (p.SourceRow<=0 || !sourceRows.Add(p.SourceRow) ||
                    at[index++] is not { Source:{ ParentOrdinal:null, ParentName:"" } source, Action:ExcelExistingAction.Skip } diff) return null;
                var family=p.Children.Count!=0;
                if(diff.ExplicitlySkipped)
                {
                    if(!exists || reviewProof is null || !ScopedExcelQuantityBatchEvidence.SupportsDifference(diff))return null;
                    // Whole direct family skip: consume every exact ordinal
                    // without creating reservations for parent or child.
                    foreach(var child in p.Children)
                        if(child.Children.Count!=0 || child.SourceRow<=0 || !sourceRows.Add(child.SourceRow) ||
                            at[index++] is not {ExplicitlySkipped:true,Existing:null,Source:{} member} childDiff ||
                            member.ParentOrdinal!=source.Ordinal || !ScopedExcelQuantityBatchEvidence.SupportsDifference(childDiff))
                            return null;
                    continue; // neither stage nor reserve native IDs for these Excel rows
                }
                var key=Key(section.Name,p.Name,p.Unit);
                bool reviewed=exists && reviewedMapping?.Invoke(diff)==true;
                if(repeatedParentLabels.Contains(Normal(p.Name)) &&
                    (!exists || family && (!diff.ReviewedRetained || !reviewed || reviewProof is null)))return null;
                if(!keys.TryAdd(key,reviewed) && (!reviewed || !keys[key]))return null;
                if(family && diff.ReviewedRetained)
                {
                    if(!reviewed || reviewProof is null || !PlainOrBasis(p) ||
                        diff.Existing is not {} parent || parent.SystemId!=owner!.Value.Id ||
                        parent.OrdinaryFamilyChildCount is not int nativeCount || nativeCount<0 ||
                        !ExcelExistingUpdatePlan.MatchesRetainedFamilyMember(source,parent,null,nativeCount))
                        return null;
                    reviewedNativeChildren??=differences.Where(row=>row.Existing?.ParentId is not null)
                        .ToLookup(row=>row.Existing!.ParentId!.Value);
                    var actualChildren=reviewedNativeChildren[parent.Id].ToArray();
                    if(actualChildren.Length!=nativeCount || actualChildren.Any(row=>
                        !ExcelExistingUpdatePlan.IsRetainableFamilyMember(row.Existing!,parent,0)))return null;
                    keep.Add(new(source,parent,RetainsOrdinaryValues:true));
                    var members=new HashSet<long>();
                    var newChildren=new List<ExcelImportPosition>();
                    foreach(var child in p.Children)
                    {
                        if(child.Children.Count!=0 || !PlainOrBasis(child) || child.SourceRow<=0 ||
                            !sourceRows.Add(child.SourceRow) ||
                            at[index++] is not {Source:{StableId:null} member,Action:ExcelExistingAction.Skip} childDiff ||
                            member.ParentOrdinal!=source.Ordinal || member.ParentName!=source.Name)return null;
                        if(childDiff is {ReviewedNewChild:true,Existing:null,Kind:ExcelExistingChangeKind.Added})
                        {
                            if(reviewedChildAppend?.Invoke(childDiff)!=true)return null;
                            newChildren.Add(child);
                            appended.Add(member);
                            continue;
                        }
                        if(childDiff is not {ReviewedRetained:true,Existing:{} old} ||
                            !members.Add(old.Id) || reviewedMapping?.Invoke(childDiff)!=true ||
                            !ExcelExistingUpdatePlan.MatchesRetainedFamilyMember(member,old,parent,0,allowReviewedRename:true))
                            return null;
                        keep.Add(new(member,old,RetainsOrdinaryValues:true));
                    }
                    if(newChildren.Count!=0)
                    {
                        // Only the explicit source surplus is inserted. All
                        // original physical children were mapped exactly once.
                        // Reuse the same native parent-ID, span and order proof
                        // used for ordinary append; no inferred label or second writer.
                        if(members.Count!=nativeCount || newChildren.Count!=p.Children.Count-nativeCount)return null;
                        childParents.Add(new(parent.Id,parent.Name,nativeCount,Span:new(owner!.Value.Id,newChildren.Count)));
                        if(selected is null)
                        {
                            if(!seenExistingSections.Add(owner.Value.Id))return null;
                            existingSections.Add(owner.Value.Id);
                            selected=new(){Name=section.Name};added.Sections.Add(selected);
                        }
                        selected.Positions.AddRange(newChildren);
                    }
                    // An explicitly mapped subset may leave extra ordinary
                    // physical children in the immutable native graph. None
                    // may be claimed by any other source row or append target.
                    if(members.Count+newChildren.Count!=p.Children.Count ||
                        actualChildren.Any(row=>!members.Contains(row.Existing!.Id) &&
                        row is not {Kind:ExcelExistingChangeKind.DeletedInSource,Source:null,Action:ExcelExistingAction.Skip}))
                        return null;
                    continue; // complete native family is covered by the same kept-row attestation
                }
                bool originalPreserved=exists && !family && ExcelExistingUpdatePlan.IsExactOrdinaryPreservedSource(diff);
                if(diff.ReviewedRetained || originalPreserved)
                {
                    if(!PlainOrBasis(p) || source.StableId is not null || diff.Existing is not {} kept ||
                        kept.SystemId!=owner!.Value.Id ||
                        (diff.ReviewedRetained ? !reviewed || reviewProof is null || !ScopedExcelQuantityBatchEvidence.SupportsDifference(diff) :
                         duplicateKeys.Contains(key) || duplicateKeys.Contains(Key(section.Name,kept.Name,kept.Unit))))return null;
                    keep.Add(new(source,kept,RetainsOrdinaryValues:true));
                    continue;
                }
                if(includeQuantity && exists && !family && diff is {Kind:ExcelExistingChangeKind.Changed,SafeToApply:true,
                    SafeForBulk:true,CanConfirmLegacySource:false,Existing:{IsImported:true,ParentId:null,HasChildren:false,HasDependencies:false,HasSignedAct:false,AreaMember:false} oldQuantity} &&
                    oldQuantity.SystemId==owner!.Value.Id && source.SectionPath==oldQuantity.SectionPath &&
                    source.StableId is null && PlainOrBasis(p) && (oldQuantity.Quantity!=source.Quantity || diff.ReviewedRename) &&
                    (reviewed || !duplicateKeys.Contains(key)))
                {
                    changed.Add(source.Ordinal);
                    continue;
                }
                bool adding=exists && PlainOrBasis(p) && ScopedExcelQuantityBatchEvidence.IsReferenceOnlyNewRoot(diff);
                int keptChildren=0;
                bool addingChildren=exists && !adding && family && diff.Existing is {ParentId:null,OrdinaryFamilyChildCount:>=0} familyOwner &&
                    familyOwner.OrdinaryFamilyChildCount<p.Children.Count;
                if (exists)
                {
                    if(addingChildren)
                    {
                        var parent=diff.Existing!;
                        int expected=parent.OrdinaryFamilyChildCount!.Value;
                        if(!Keep(p,diff,source,null,true,expected) || rootLabels!.GetValueOrDefault((path,Normal(parent.Name)))!=1)
                            return null;
                        childParents.Add(new(parent.Id,parent.Name,expected,Span:new(owner!.Value.Id,p.Children.Count-expected)));
                        if(selected is null)
                        {
                            if(!seenExistingSections.Add(owner.Value.Id))return null;
                            existingSections.Add(owner.Value.Id);
                            selected=new(){Name=section.Name};added.Sections.Add(selected);
                        }
                    }
                    else if (adding)
                    {
                        // A new family must have a genuinely new parent label, including
                        // any original Excel alias of an existing parent with another unit.
                        if (duplicateKeys.Contains(Key(section.Name,p.Name,p.Unit)) || oldKeys.Contains(Key(section.Name,p.Name,p.Unit)) ||
                            family && rootLabels!.GetValueOrDefault((path,Normal(p.Name)))!=0)return null;
                        if(selected is null)
                        {
                            if(!seenExistingSections.Add(owner!.Value.Id))return null;
                            existingSections.Add(owner.Value.Id);
                            selected=new(){Name=section.Name};
                            added.Sections.Add(selected);
                        }
                        ordinaryTail.Add(p);
                        appended.Add(source);
                    }
                    else if (!Keep(p,diff,source,null,family) ||
                        family && rootLabels!.GetValueOrDefault((path,Normal(diff.Existing!.Name)))!=1)return null;
                }
                else if (!PlainOrBasis(p) || source.StableId is not null || diff.Existing is not null ||
                    diff.Kind is not (ExcelExistingChangeKind.Conflict or ExcelExistingChangeKind.Added))return null;
                else appended.Add(source);

                if (!family)continue;
                // The native child count checked by Keep(root), globally unique physical IDs
                // and exact parent_id for EVERY leaf prove set equality, independent of SQL order.
                var siblings=new HashSet<(string,string,string)>();
                foreach(var child in p.Children)
                {
                    if (child.Children.Count!=0 || !PlainOrBasis(child) || child.SourceRow<=0 ||
                        !sourceRows.Add(child.SourceRow) || !siblings.Add(Key(section.Name,child.Name,child.Unit)) ||
                        at[index++] is not { Source:{StableId:null} member, Action:ExcelExistingAction.Skip } childDiff ||
                        member.ParentOrdinal!=source.Ordinal || member.ParentName!=source.Name)return null;
                    if(addingChildren && childDiff.Existing is null)
                    {
                        if(childDiff.Kind is not (ExcelExistingChangeKind.Conflict or ExcelExistingChangeKind.Added))return null;
                        selected!.Positions.Add(child);
                        appended.Add(member);
                    }
                    else if (exists && !adding)
                    {
                        if (!Keep(child,childDiff,member,diff.Existing,true))return null;
                        if(addingChildren)keptChildren++;
                    }
                    else if (childDiff.Existing is not null ||
                        childDiff.Kind is not (ExcelExistingChangeKind.Conflict or ExcelExistingChangeKind.Added))return null;
                    else appended.Add(member);
                }
                if(addingChildren && (keptChildren!=childParents[^1].ExistingChildren || selected!.Positions.Count==0))return null;
            }

            // Preserve a price/note-only difference only for the exact original ordinary row.
            // The comparison remains visible; the append and its inverse never own this row.
            bool Keep(ExcelImportPosition p,ExcelExistingDifference diff,ExcelExistingSourceRow source,
                ExcelExistingDbRow? parent,bool family,int? expectedChildren=null)
            {
                if (diff is not { Action:ExcelExistingAction.Skip, CanConfirmLegacySource:false,
                    Existing:{ HasSignedAct:false, AreaMember:false } old } ||
                    old.Formulas is not ("" or "{}") && (!family || diff.Kind!=ExcelExistingChangeKind.Unchanged ||
                        !ExcelExistingUpdatePlan.RetainedFamilyFormula(old)))return false;
                // On an exactly identified receiving parent retain the SQL quantity,
                // even if the original import marker proves a later manual edit or a
                // changed source quantity. Never infer a baseline if BOTH differ.
                bool preserveParent=family && parent is null && expectedChildren is not null && old.Quantity!=source.Quantity &&
                    old.Quantity is >=0 and <=NumberText.MaxNumber && source.Quantity is >=0 and <=NumberText.MaxNumber &&
                    diff.Kind is (ExcelExistingChangeKind.Changed or ExcelExistingChangeKind.Conflict) && !diff.ReferenceOnlyPriceNoteDifference &&
                    ExcelExistingUpdatePlan.MatchesParentImportQuantity(old,source.Quantity);
                if(!preserveParent && (diff.SafeToApply || diff.SafeForBulk))return false;
                var keepCommercial=!family && diff is { Kind:ExcelExistingChangeKind.Conflict, ReferenceOnlyPriceNoteDifference:true } &&
                    source.StableId is null && old.IsImported && old.SourceRow==source.SourceRow && old.Name==source.Name &&
                    ExcelSourceIdentity.FirstName(old.ExtraJson)==source.Name && ExcelExistingUpdatePlan.HasUnchangedImportQuantity(old);
                int nativeChildren=expectedChildren??p.Children.Count;
                if (!keepCommercial && (!preserveParent && diff.Kind!=ExcelExistingChangeKind.Unchanged || diff.ReferenceOnlyPriceNoteDifference ||
                        old.Price!=source.Price || old.PurchasePrice!=source.PurchasePrice || old.WorkPrice!=source.WorkPrice || old.Note!=source.Note) ||
                    old.ParentId!=parent?.Id || old.ParentName!=(parent?.Name??"") || old.HasChildren!=(nativeChildren!=0) ||
                    old.SystemId!=owner!.Value.Id || old.SectionPath!=section.Name || old.Number!=source.Number || old.Unit!=source.Unit ||
                    (family ? old.OrdinaryFamilyChildCount!=nativeChildren || old.HasDependencies!=(parent is not null || nativeChildren!=0) || !old.IsImported || old.SourceRow!=source.SourceRow ||
                        old.Name!=source.Name || !PlainOrBasis(p) || source.StableId is not null ||
                        ExcelSourceIdentity.FirstName(old.ExtraJson)!=source.Name || !preserveParent && !ExcelExistingUpdatePlan.HasUnchangedImportQuantity(old)
                        : old.HasDependencies) ||
                    old.Name!=source.Name && (!old.IsImported || old.SourceRow is not >0 ||
                        ExcelSourceIdentity.FirstName(old.ExtraJson)!=source.Name ||
                        duplicateKeys.Contains(Key(section.Name,old.Name,old.Unit))) ||
                    !preserveParent && old.Quantity!=source.Quantity ||
                    (!PlainOrBasis(p) && (p.Extra.Count!=1 || !p.Extra.ContainsKey("position_id") && !p.Extra.ContainsKey("gmc_position_id") ||
                        source.StableId!=old.Id)) ||
                    source.StableId is long stable && stable!=old.Id ||
                    !ExcelSourceIdentity.Valid(old.ExtraJson) || ExcelSourceIdentity.MatchName(old.ExtraJson,old.Name)!=source.Name ||
                    parent is null && duplicateKeys.Contains(Key(section.Name,source.Name,source.Unit)))return false;
                keep.Add(new(source,old,preserveParent));
                return true;
            }
            if(selected is not null && ordinaryTail.Count!=0)
            {
                // The exact external child spans enter first (legacy slots);
                // every newly unmatched root/family is appended after the shifted suffix.
                selected.Positions.AddRange(ordinaryTail);
            }
            if (!exists)
            {
                existingSections.Add(0);
                added.Sections.Add(section);
            }
        }
        if(added.Sections.Count==0)return null;
        bool existing=existingSections.Any(id=>id>0);
        if(appended.Count!=added.PositionCount)return null;
        // An existing single family per section retains its old wire representation.
        if(childParents.Count==existingSections.Count && childParents.Sum(p=>p.Span!.Count)==added.PositionCount &&
            childParents.Select(p=>p.Span!.SectionId).Distinct().Count()==existingSections.Count)
            for(int i=0;i<childParents.Count;i++)childParents[i]=childParents[i] with {Span=null};
        return new(CopyBlock(added),keep.AsReadOnly(),existing ? existingSections.ToArray() : [],childParents.Count==1 ? childParents[0] : null,
            changed.Count==0 ? null : changed.ToArray(),appended.AsReadOnly(),childParents.Count>1 ? childParents.ToArray() : null,reviewProof);
    }

    // The matcher's decimal projection can hide a one-bit difference in SQL FLOAT.
    // Use the physical values, not the displayed price and not a tolerance.
    internal static bool ExactSpecNumber(object? native,decimal? value)
    {
        if(value is null)return native is null;
        double submitted=(double)value.Value;
        return value is >=0 and <=NumberText.MaxNumber && (decimal)submitted==value.Value &&
            SqlWriteValue.From(submitted).MatchesNative(native);
    }

    internal static bool MatchesKeptBasis(KeptRow match,string? native)
    {
        var source=match.Source;
        if ((native??"")==source.Basis) return true;
        // A manual basis edit changes positions.basis alone. Accept the old Excel value
        // only for a standalone root with the exact provenance our one-basis importer wrote.
        // Do not infer the original from an empty, legacy, amended or arbitrary JSON key.
        var old=match.Existing;
        return native is {Length:>0 and <=64} && source is {Basis.Length:>0 and <=64,SourceRow:>0,
                ParentOrdinal:null,ParentName:"",StableId:null} &&
            old is {IsImported:true,ParentId:null,ParentName:"",HasChildren:false,AreaMember:false,
                HasSignedAct:false,HasDependencies:false,Formulas:"" or "{}"} &&
            old.SourceRow==source.SourceRow && old.Name==source.Name && old.Quantity==source.Quantity &&
            old.ExtraJson==ExcelSourceIdentity.InitialFromCells(new() { ["basis"]=source.Basis },source.Name,source.Quantity);
    }

    internal static void AttestReviewedQuantityFamily(SqlConnection conn,SqlTransaction tx,long doc,
        ExcelExistingUpdatePlan.ReviewedQuantityFamily family,CancellationToken ct)
    {
        if(family.Mapped.Count==0 || family.Mapped.Any(match=>!match.RetainsOrdinaryValues) ||
            family.OmittedChildren.Any(row=>row.ParentId is null) ||
            AttestKeptRows(conn,tx,doc,family.Mapped,ct,family.OmittedChildren) is null)throw Stale();
    }

    private static KeptEvidence? AttestKeptRows(SqlConnection conn,SqlTransaction tx,long doc,
        IReadOnlyList<KeptRow> kept,CancellationToken ct,IReadOnlyList<ExcelExistingDbRow>? omitted=null)
    {
        if(kept.Count==0)return null;
        // A missing Match denotes an omitted native child, not a fictional
        // workbook row. Reuse the same bounded native SELECT for all members.
        var sorted=kept.Select(m=>(m.Existing,Match:(KeptRow?)m))
            .Concat((omitted??Array.Empty<ExcelExistingDbRow>()).Select(row=>(Existing:row,Match:(KeptRow?)null)))
            .OrderBy(row=>row.Existing.Id).ToArray();
        if(sorted.Select(row=>row.Existing.Id).Distinct().Count()!=sorted.Length)throw Stale();
        using var cmd=new SqlCommand("""
            SELECT p.id,p.system_id,p.qty,p.price,p.purchase_price,p.work_price,p.basis,p.formulas
            FROM OPENJSON(@ids) WITH(id bigint '$.id', parent bigint '$.parent') wanted JOIN dbo.positions p ON p.id=wanted.id
              AND (p.parent_id=wanted.parent OR p.parent_id IS NULL AND wanted.parent IS NULL)
            JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc AND s.parent_id IS NULL
              AND p.stage_src IS NULL AND p.area_manual IS NULL AND ISNULL(p.out_of_kp,0)=0
            ORDER BY p.id;
            """,conn,tx);
        cmd.Parameters.Add("@doc",SqlDbType.BigInt).Value=doc;
        cmd.Parameters.Add("@ids",SqlDbType.NVarChar,-1).Value=JsonSerializer.Serialize(sorted.Select(x=>new {id=x.Existing.Id,parent=x.Existing.ParentId}));
        using var cancel=SqlReadCancellation.Register(cmd,ct);
        using var rd=SqlReadCancellation.ExecuteReader(cmd,ct);
        object? Value(int i)=>rd.IsDBNull(i)?null:rd.GetValue(i);
        foreach(var row in sorted)
        {
            ct.ThrowIfCancellationRequested();
            var old=row.Existing;var match=row.Match;
            if(!rd.Read() || SqlInteger.ReadInt64(rd,0)!=old.Id || SqlInteger.ReadInt64(rd,1)!=old.SystemId ||
                (match is null ? !ExactSpecNumber(Value(2),old.Quantity) :
                    !ExactSpecNumber(Value(2),match.PreserveParentQuantity || match.RetainsOrdinaryValues ? old.Quantity : match.Source.Quantity)) ||
                !ExactSpecNumber(Value(3),old.Price) ||
                !ExactSpecNumber(Value(4),old.PurchasePrice) || !ExactSpecNumber(Value(5),old.WorkPrice) ||
                // The native map is not reconstructed from evaluated amounts.
                old.Formulas is not ("" or "{}") && !string.Equals(Value(7) as string,old.Formulas,StringComparison.Ordinal) ||
                // Exact retained ordinary source/mapping keeps native basis too. Original.Digest binds
                // its exact original value instead of comparing it with the workbook's basis.
                match is not null && !match.RetainsOrdinaryValues && !MatchesKeptBasis(match,rd.IsDBNull(6)?null:rd.GetString(6)))throw Stale();
        }
        if(rd.Read() || rd.NextResult())throw Stale();
        // ExistingDigest in the SAME snapshot binds every native original (including
        // notes, NULLs, links and untouched rows); the file hash binds the original ordinals.
        // Only real workbook mappings enter the pre-existing source-identity digest.
        // Omitted children are sealed by the full native family digest instead.
        return new(kept.Count,SqlActSignatureCommand.Digest(sorted.Where(m=>m.Match is not null).Select(m=>
            new { Ordinal=m.Match!.Source.Ordinal,SourceRow=m.Match.Source.SourceRow,Id=m.Existing.Id,SystemId=m.Existing.SystemId })));
    }

    internal static SqlExcelAppendCommand? SpecificationPreview(SqlConnection conn,SqlTransaction tx,string nonce,
        SqlServerExcelExistingUpdate.ComparisonSnapshot sameSnapshot,string file,string hash,SectionSelection selection,
        CancellationToken ct,ScopedExcelQuantityBatchEvidence? quantity=null)
    {
        int newSections=selection.ExistingSections.Length==0 ? selection.Added.Sections.Count : selection.ExistingSections.Count(id=>id==0);
        if((quantity is not null)!=(selection.ChangedOrdinals is {Length:>0}))return null;
        if(quantity is not null && (selection.ChangedOrdinals is not {Length:>0} changed ||
            selection.ReviewProof is { } reviewed && reviewed!=quantity.PlanId ||
            !changed.Order().SequenceEqual(quantity.Edits.Select(edit=>edit.SourceOrdinal).Order()) ||
            quantity.Edits.Any(edit=>selection.ParentTargets.Any(parent=>parent.Id==edit.Existing.Id)) ||
            !sameSnapshot.WithinQuantityLimit || 1L+sameSnapshot.Origin.Projection.NativeSections.Count+
                sameSnapshot.Origin.Projection.Rows.Count+selection.Added.PositionCount+newSections>SqlEstimateIdentityCommand.MaxExcelPreservedRows))
            return null;
        var owner=ReadIndependentIdentity(conn,tx,sameSnapshot.Identity.ContractId,ct,out var protectedGraph,comparison:sameSnapshot,nonce:nonce);
        if(quantity is not null && (quantity.Owner!=owner || quantity.Nonce!=nonce ||
            !string.Equals(quantity.FileFingerprint,hash,StringComparison.OrdinalIgnoreCase)))throw Stale();
        var original=OriginalWithDigest(conn,tx,owner,protectedGraph,ct);
        if (!original.RequiresProtectedGraph || !SqlKpCopyUndoSql.IsSystemSchemaEligible(conn,tx,ct))
            throw Stale();
        var kept=AttestKeptRows(conn,tx,owner.ContractId,selection.Kept,ct);
        var keys=SpecificationCatalogKeys(selection.Added);
        var absent=ReadMissingKeys(conn,tx,keys,ct,null);
        var created=PlanCatalogCreations(selection.Added,absent);
        if(created is not null)_=SqlRootPositionInsertCommand.ExcelCatalogKeySeek(conn,tx);
        var catalog=CatalogWitness(conn,tx,keys.Except(absent,StringComparer.Ordinal),ct);
        RootTarget[] targets;
        var children=selection.ParentTargets.ToArray();
        if(children.Length!=0)
        {
            var sections=selection.ExistingSections;
            var grouped=WithChildSpans(sections,DescribeFamilies(selection.Added).RowsPerSection,children);
            var (mixedTargets,plans)=ReadChildMixedTargets(conn,tx,owner.ContractId,sections,grouped,selection.Added,ct);
            for(int i=0;i<children.Length;i++)
                children[i]=children[i] with {Shifts=plans[i].Shifts.Length==0 ? null : plans[i].Shifts,
                    Span=children[i].Span is { } span ? span with {Order=plans[i].Order} : null};
            targets=mixedTargets;
        }
        else targets=selection.ExistingSections.Length==0 ? [] :
            ReadRootTargets(conn,tx,owner.ContractId,selection.ExistingSections,selection.Added,ct);
        // Keep the historical single-target intent/receipt byte-compatible.
        var command=new SqlExcelAppendCommand(nonce,original,file,[selection.Added],Guid.NewGuid(),Guid.NewGuid(),new(hash,catalog,false,null,Kept:kept,Created:created,
            ExistingSection:targets.Length==1 ? targets[0].Id : null,ExistingOrder:targets.Length==1 ? targets[0].Order : null,
            ExistingTargets:targets.Length>1 ? targets : null,ChildParent:children.Length==1 ? children[0] : null,
            QuantityProof:quantity is null ? null : QuantityProof(quantity),ChildParents:children.Length>1 ? children : null,
            ReviewProof:selection.ReviewProof),quantity);
        SqlServerExcelAppend.RequireAudit(conn,tx,owner.ContractId,owner.ObjectId,command.keys,null,ct);
        return command;
    }

    private static string QuantityProof(ScopedExcelQuantityBatchEvidence quantity) =>
        SqlActSignatureCommand.Digest(new{quantity.PlanId,quantity.FileFingerprint,Changes=quantity.Edits.SelectMany(edit=>edit.Changes)});

    internal SqlExcelAppendCommand PrepareSpecification(Guid session) =>
        spec is { Previous:null,Removing:false } ? new(FixtureNonce,original,sourceFile,blocks,Guid.NewGuid(),session,spec,quantityEvidence) : throw Stale();

    internal SqlExcelAppendCommand InvertSpecification(Guid session,SqlWriteExecutionResult previous)
    {
        if (spec is null) throw Stale();
        var acknowledgement=SqlWriteReceipt.RequireConfirmed(session,Intent,previous); // stored artifact remains mandatory under the writer fence
        return new(FixtureNonce,original,sourceFile,blocks,Guid.NewGuid(),session,
            new(spec.FileHash,spec.Catalog,!spec.Removing,new SqlWriteGeneratedIds.RequestIdentity(Intent),
                acknowledgement.GeneratedIdentity is { } bytes ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)) : null,spec.Kept,spec.Created,spec.ExistingSection,spec.ExistingOrder,spec.ExistingTargets,spec.ChildParent,spec.QuantityProof,spec.ChildParents,spec.ReviewProof),quantityEvidence);
    }

    internal sealed record CatalogInput(string Key,string Name,string Unit);
    private static IEnumerable<ExcelImportPosition> SpecificationItems(ExcelImportBlock block) =>
        block.Sections.SelectMany(s=>s.Positions).SelectMany(p=>p.Children.Prepend(p));

    internal static string[] SpecificationCatalogKeys(ExcelImportBlock block) =>
        SpecificationItems(block).Select(p=>Catalog.Key(p.Name,p.Unit)).Distinct(StringComparer.Ordinal).ToArray();

    // GROUP BY chooses one catalog label. A new key may repeat across components/sections
    // but no spelling or unit is chosen on the user's behalf. Existing shared labels stay as-is.
    internal static CatalogInput[]? PlanCatalogCreations(ExcelImportBlock block,IReadOnlyCollection<string> absent)
    {
        if(absent.Count==0)return null;
        var missing=absent.ToHashSet(StringComparer.Ordinal);
        var inputs=new Dictionary<string,CatalogInput>(StringComparer.Ordinal);
        foreach(var p in SpecificationItems(block))
        {
            var key=Catalog.Key(p.Name,p.Unit);
            if(!missing.Contains(key))continue;
            var input=new CatalogInput(key,p.Name,p.Unit);
            if(!inputs.TryAdd(key,input) && inputs[key]!=input)
                throw new SqlWriteDependencyException("В Excel одному новому ключу справочника соответствуют разные наименования или единицы.");
        }
        if(inputs.Count!=absent.Count)throw Stale();
        return inputs.Values.OrderBy(x=>x.Key,StringComparer.Ordinal).ToArray();
    }

    private static string[] ReadMissingKeys(SqlConnection conn,SqlTransaction tx,string[] keys,CancellationToken ct,string? seek)
    {
        // At admission use the same validated unique-index gap as Excel clipboard.
        // Another writer that got here first invalidates preview rather than becoming our output.
        using var cmd=new SqlCommand($"""
            DECLARE @k table(k nvarchar(600) COLLATE DATABASE_DEFAULT NOT NULL);
            INSERT @k SELECT value FROM OPENJSON(@keys);
            IF EXISTS (SELECT k FROM @k GROUP BY k HAVING COUNT_BIG(*)>1)
              THROW 51007,N'Ключи справочника Excel неоднозначны в этой базе',1;
            SELECT k.k FROM @k k WHERE NOT EXISTS (SELECT 1 FROM dbo.catalog_items c {seek} WHERE c.[key]=k.k);
            """,conn,tx);
        cmd.Parameters.Add("@keys",SqlDbType.NVarChar,-1).Value=JsonSerializer.Serialize(keys);
        using var cancel=SqlReadCancellation.Register(cmd,ct);
        using var rd=SqlReadCancellation.ExecuteReader(cmd,ct);
        var absent=new List<string>();
        while(rd.Read()) {ct.ThrowIfCancellationRequested();absent.Add(rd.GetString(0));}
        if(rd.NextResult())throw Stale();
        return absent.Order(StringComparer.Ordinal).ToArray();
    }

    private IEnumerable<string> ExistingCatalogKeys() => SpecificationCatalogKeys(blocks.Single())
        .Except(spec!.Created?.Select(x=>x.Key) ?? [],StringComparer.Ordinal);

    private static string CatalogWitness(SqlConnection conn,SqlTransaction tx,IEnumerable<string> keys,CancellationToken ct)
    {
        using var cmd=new SqlCommand("""
            DECLARE @k table(k nvarchar(600) NOT NULL);
            INSERT @k SELECT value FROM OPENJSON(@keys);
            IF EXISTS (SELECT 1 FROM @k k WHERE
               (SELECT COUNT_BIG(*) FROM dbo.catalog_items c WITH (HOLDLOCK) WHERE c.[key]=k.k)<>1 OR
               NOT EXISTS (SELECT 1 FROM dbo.catalog_items c WITH (HOLDLOCK) WHERE
               CONVERT(varbinary(max),c.[key])=CONVERT(varbinary(max),k.k) AND c.[key]=k.k))
              THROW 51007,N'Отсутствует точное соответствие в каталоге',1;
            SELECT c.* FROM dbo.catalog_items c WITH (HOLDLOCK)
              JOIN @k k ON c.[key]=k.k ORDER BY c.id;
            """,conn,tx);
        cmd.Parameters.Add("@keys",SqlDbType.NVarChar,-1).Value=JsonSerializer.Serialize(keys);
        return DigestRows(cmd,ct);
    }

    private string AuditWitness(SqlConnection conn,SqlTransaction tx,long audit,CancellationToken ct)
    {
        using var cmd=new SqlCommand("""
            IF NOT EXISTS(SELECT 1 FROM dbo.change_log WITH(HOLDLOCK) WHERE id=@audit AND entity_id=@doc
              AND contract_id=@doc AND object_id=@obj AND entity=N'contract' AND action=N'excel_append'
              AND CONVERT(varbinary(max),details)=CONVERT(varbinary(max),@key))
              THROW 51007,N'Не подтверждена исходная запись истории Excel',1;
            SELECT * FROM dbo.change_log WITH(HOLDLOCK) WHERE id=@audit;
            """,conn,tx);
        cmd.Parameters.Add("@audit",SqlDbType.BigInt).Value=audit;
        cmd.Parameters.Add("@doc",SqlDbType.BigInt).Value=original.Identity.ContractId;
        cmd.Parameters.Add("@obj",SqlDbType.BigInt).Value=original.Identity.ObjectId;
        cmd.Parameters.Add("@key",SqlDbType.NVarChar,-1).Value=keys.Single();
        return DigestRows(cmd,ct);
    }

    // Bind retained IDs and their complete native rows even while the imported positions
    // are absent after Undo. The earlier, existing-key-only receipt stays byte-compatible.
    private string RetainedAudit(SqlConnection conn,SqlTransaction tx,long audit,CancellationToken ct)
    {
        var originalAudit=AuditWitness(conn,tx,audit,ct);
        return BindRetainedAudit(originalAudit,spec?.Created is { } created ?
            CatalogWitness(conn,tx,created.Select(x=>x.Key),ct) : null);
    }

    internal static string BindRetainedAudit(string audit,string? catalog) => catalog is null ? audit :
        SqlActSignatureCommand.Digest(new { Audit=audit,Catalog=catalog });

    internal static long[] ReadCreatedCatalog(System.Data.Common.DbDataReader rd,IReadOnlyCollection<CatalogInput> created)
    {
        var pending=created.ToDictionary(x=>x.Key,StringComparer.Ordinal);
        var ids=new long[created.Count];
        for(int i=0;i<ids.Length;i++)
        {
            if(!rd.Read() || rd.IsDBNull(0) || rd.IsDBNull(1) || rd.IsDBNull(2) || rd.IsDBNull(3) ||
                !pending.Remove(rd.GetString(1),out var input) || rd.GetString(2)!=input.Name ||
                rd.GetString(3)!=input.Unit || (ids[i]=SqlInteger.ReadInt64(rd,0))<=(i==0 ? 0 : ids[i-1]))throw Stale();
        }
        if(pending.Count!=0 || rd.Read() || rd.NextResult())throw Stale();
        return ids;
    }

    private void VerifyCreatedCatalog(SqlConnection conn,SqlTransaction tx,CatalogInput[] created)
    {
        using var cmd=new SqlCommand("SELECT id,[key],name,unit FROM #copy_new_catalog ORDER BY id;",conn,tx);
        long[] ids;
        using(var rd=cmd.ExecuteReader())ids=ReadCreatedCatalog(rd,created);
        SqlRootPositionInsertCommand.VerifyCreatedExcelCatalog(conn,tx,ids);
    }

    internal static bool MatchesGeneratedParent(int parentOrdinal,long? expectedId,int? stagedIndex,int outputKind,long? nativeId) =>
        parentOrdinal==0 ? expectedId is null && stagedIndex is null && outputKind==0 && nativeId is null :
        parentOrdinal>0 && expectedId is >0 && stagedIndex==parentOrdinal-1 && outputKind==1 && nativeId==expectedId;

    private static string GeneratedAuditSql(bool retained) => (retained ? "SELECT @audit;" : """
                SELECT a.id FROM #excel_append_audit a JOIN dbo.change_log l ON l.id=a.id
                WHERE NOT EXISTS (SELECT a.ts,CONVERT(varbinary(max),a.[user]),CONVERT(varbinary(max),a.entity),
                    a.entity_id,CONVERT(varbinary(max),a.action),CONVERT(varbinary(max),a.details),a.contract_id,a.object_id
                    EXCEPT SELECT l.ts,CONVERT(varbinary(max),l.[user]),CONVERT(varbinary(max),l.entity),
                    l.entity_id,CONVERT(varbinary(max),l.action),CONVERT(varbinary(max),l.details),l.contract_id,l.object_id);
                """);

    private string RootDigest(SqlConnection conn,SqlTransaction tx,string positions,CancellationToken ct)
    {
        using var cmd=new SqlCommand("""
            SELECT p.* FROM OPENJSON(@positions) WITH(id bigint '$') n JOIN dbo.positions p ON p.id=n.id
            ORDER BY p.id;
            """,conn,tx);
        cmd.Parameters.Add("@positions",SqlDbType.NVarChar,-1).Value=positions;
        return DigestRows(cmd,ct);
    }

    private static ChildAppendTarget[] WithChildSpans(long[] sections,int[] counts,ChildAppendTarget[] parents,int[]? orders=null)
    {
        if(sections.Length==0 || sections.Length!=counts.Length || sections.Any(id=>id<0) ||
            sections.Where(id=>id>0).Distinct().Count()!=sections.Count(id=>id>0) ||
            parents.Length==0 || parents.Select(p=>p.Id).Distinct().Count()!=parents.Length || orders is not null && orders.Length!=sections.Length)throw Stale();
        if(parents.All(p=>p.Span is null))
        {
            if(parents.Length!=sections.Length || sections.Any(id=>id<=0))throw Stale();
            return parents.Select((parent,i)=>parent with {Span=new(sections[i],counts[i],orders?[i])}).ToArray();
        }
        if(parents.Any(p=>p.Span is not {SectionId:>0,Count:>0} || orders is not null && p.Span.Order is null))throw Stale();
        var domains=parents.GroupBy(p=>p.Span!.SectionId).ToArray();
        var keys=domains.Select(g=>g.Key).ToHashSet();
        if(!parents.SequenceEqual(domains.SelectMany(g=>g)) || !sections.Where(keys.Contains).SequenceEqual(domains.Select(g=>g.Key)))throw Stale();
        foreach(var domain in domains)
        {
            int i=Array.IndexOf(sections,domain.Key);
            long count=domain.Sum(p=>(long)p.Span!.Count);
            if(i<0 || count>counts[i] || orders is not null && count==counts[i] && domain.First().Span!.Order!=orders[i])throw Stale();
        }
        return parents;
    }

    // Child-only sections and newly appended root sections are disjoint native
    // rank domains. Both use the same staged input and final generated receipt.
    private static (RootTarget[] Targets,ChildOrderPlan[] Plans) ReadChildMixedTargets(SqlConnection conn,SqlTransaction tx,long doc,long[] sections,
        ChildAppendTarget[] children,ExcelImportBlock block,CancellationToken ct,bool writing=false)
    {
        if(sections.Length!=block.Sections.Count || sections.Any(id=>id<0))throw Stale();
        var childSections=children.Select(p=>p.Span!.SectionId).Distinct().ToArray();
        var (plans,lastOrders)=ReadChildPlans(conn,tx,doc,childSections,children,ct);
        var childTargets=new Dictionary<long,RootTarget>();
        var domains=children.Select((parent,i)=>(parent,i)).GroupBy(p=>p.parent.Span!.SectionId).ToArray();
        for(int i=0;i<domains.Length;i++)
        {
            var domain=domains[i];int slot=Array.IndexOf(sections,domain.Key);
            if(slot<0)throw Stale();
            int externalRows=domain.Sum(p=>p.parent.Span!.Count);
            int ordinaryRows=block.Sections[slot].Positions.Sum(p=>checked(1+p.Children.Count))-externalRows;
            if(ordinaryRows<0)throw Stale();
            int order=ordinaryRows==0 ? plans[domain.First().i].Order : ChildTailOrder(lastOrders[i],externalRows,ordinaryRows);
            childTargets.Add(domain.Key,new(domain.Key,order));
        }
        var targets=new RootTarget[sections.Length];
        var ordinary=new ExcelImportBlock();var ordinaryIds=new List<long>();var ordinarySlots=new List<int>();
        for(int i=0;i<sections.Length;i++)
        {
            if(childTargets.TryGetValue(sections[i],out var target))targets[i]=target;
            else {ordinarySlots.Add(i);ordinaryIds.Add(sections[i]);ordinary.Sections.Add(block.Sections[i]);}
        }
        if(ordinaryIds.Count!=0)
        {
            // Newly created systems share the zero sentinel, not one existing ID.
            // Keep their source slots and read their exact contiguous native ranks.
            var rest=ReadRootTargets(conn,tx,doc,ordinaryIds.ToArray(),ordinary,ct,writing);
            for(int i=0;i<rest.Length;i++)targets[ordinarySlots[i]]=rest[i];
        }
        return (targets,plans);
    }

    private static (ChildOrderPlan[] Plans,int[] LastOrders) ReadChildPlans(SqlConnection conn,SqlTransaction tx,long doc,long[] sections,ChildAppendTarget[] parents,CancellationToken ct)
    {
        var domains=parents.Select((parent,index)=>(parent,index)).GroupBy(pair=>pair.parent.Span!.SectionId).ToArray();
        if(!domains.Select(g=>g.Key).SequenceEqual(sections))throw Stale();
        var names=parents.ToDictionary(p=>p.Id,p=>p.Name);
        using var cmd=new SqlCommand("""
            SELECT n.ord,p.id,p.parent_id,p.[order],p.out_of_kp,p.name FROM OPENJSON(@sections) WITH(id bigint '$.id',ord int '$.ord') n
            JOIN dbo.systems sy ON sy.id=n.id AND sy.contract_id=@doc AND sy.parent_id IS NULL AND sy.stage_sys_src IS NULL
            JOIN dbo.positions p ON p.system_id=sy.id ORDER BY n.ord,p.[order],p.id;
            """,conn,tx);
        cmd.Parameters.Add("@doc",SqlDbType.BigInt).Value=doc;
        cmd.Parameters.Add("@sections",SqlDbType.NVarChar,-1).Value=JsonSerializer.Serialize(sections.Select((id,ord)=>new{id,ord}));
        using var cancel=SqlReadCancellation.Register(cmd,ct);
        using var rd=SqlReadCancellation.ExecuteReader(cmd,ct);
        var rows=sections.Select(_=>new List<(long Id,long? Parent,int Order,bool OutOfKp)>()).ToArray();
        var nativeOrder=Enumerable.Repeat(true,sections.Length).ToArray();
        while(rd.Read())
        {
            ct.ThrowIfCancellationRequested();
            int slot=SqlInteger.ReadInt32(rd,0);
            if((uint)slot>=(uint)sections.Length)throw Stale();
            long id=SqlInteger.ReadInt64(rd,1);
            nativeOrder[slot] &= rd.GetValue(3) is int;
            if(names.TryGetValue(id,out var name) && rd.GetString(5)!=name)throw Stale();
            rows[slot].Add((id,rd.IsDBNull(2)?null:SqlInteger.ReadInt64(rd,2),SqlInteger.ReadInt32(rd,3),!rd.IsDBNull(4)&&SqlFlag.Read(rd,4)));
        }
        if(rd.NextResult())throw Stale();
        var plans=new ChildOrderPlan[parents.Length];
        for(int i=0;i<domains.Length;i++)
        {
            var domain=domains[i].ToArray();
            var local=PlanChildOrders(rows[i],domain.Select(p=>(p.parent,p.parent.Span!.Count)).ToArray());
            if(local.Any(p=>p.Shifts.Length!=0) && !nativeOrder[i])throw Stale();
            for(int j=0;j<domain.Length;j++)plans[domain[j].index]=local[j];
        }
        return (plans,rows.Select(domain=>domain[^1].Order).ToArray());
    }

    internal static int ChildTailOrder(int nativeLastOrder,int addedChildren,int ordinaryRows)
    {
        // Every proved insertion either shifts the native suffix or occupies
        // the next rank after its last row. Hence the final maximum grows by
        // exactly the number of inserted direct children, even across gaps.
        long tail=(long)nativeLastOrder+addedChildren+1;
        if(addedChildren<1 || ordinaryRows<1 || tail<0 || tail+ordinaryRows-1>int.MaxValue)throw Stale();
        return (int)tail;
    }

    // Prove all existing direct families in the same original rank domain,
    // then compose their slots and shift each native row once. The existing
    // PlanAddPosition primitive still chooses the insertion slot from the exact family.
    internal static ChildOrderPlan PlanChildOrder(List<(long Id,long? Parent,int Order,bool OutOfKp)> rows,ChildAppendTarget parent,int count) =>
        PlanChildOrders(rows,[(parent,count)])[0];

    internal static ChildOrderPlan[] PlanChildOrders(List<(long Id,long? Parent,int Order,bool OutOfKp)> rows,(ChildAppendTarget Parent,int Count)[] requests)
    {
        if(requests.Length==0 || rows.Count==0 || rows[^1].Order==int.MaxValue ||
            requests.Select(r=>r.Parent.Id).Distinct().Count()!=requests.Length || rows.Select(r=>r.Id).Distinct().Count()!=rows.Count ||
            rows.Zip(rows.Skip(1)).Any(pair=>pair.First.Order>pair.Second.Order ||
                pair.First.Order==pair.Second.Order && (requests.Length>1 || pair.First.Id>=pair.Second.Id)))throw Stale();
        var indices=rows.Select((row,i)=>(row.Id,i)).ToDictionary(p=>p.Id,p=>p.i);
        var counts=rows.Where(r=>r.Parent.HasValue).GroupBy(r=>r.Parent!.Value).ToDictionary(g=>g.Key,g=>g.Count());
        var slots=new int[requests.Length];
        for(int i=0;i<requests.Length;i++)
        {
            var (parent,count)=requests[i];
            if(!indices.TryGetValue(parent.Id,out int start) || parent.ExistingChildren<0 || count<1 ||
                counts.GetValueOrDefault(parent.Id)!=parent.ExistingChildren || (long)start+parent.ExistingChildren>=rows.Count)throw Stale();
            var family=rows.GetRange(start,checked(1+parent.ExistingChildren));
            if(family.Skip(1).Any(p=>p.Parent!=parent.Id || p.OutOfKp))throw Stale();
            // Every native direct child is in this contiguous range; the legacy
            // slot helper sees exactly the same parent and last child as before.
            var (order,error)=SqlServerDatabase.PlanAddPosition(family,null,parent.Id);
            int next=start+family.Count;
            if(error is not null || order<0 || next<rows.Count && rows[next].Order<order)throw Stale();
            slots[i]=order;
        }
        if(slots.Distinct().Count()!=slots.Length)throw Stale();
        var byOrder=Enumerable.Range(0,slots.Length).OrderBy(i=>slots[i]).ToArray();
        var result=new ChildOrderPlan[slots.Length];long preceding=0;
        foreach(int i in byOrder)
        {
            if(slots[i]+preceding+requests[i].Count-1>int.MaxValue)throw Stale();
            result[i]=new(checked((int)(slots[i]+preceding)),[]);
            preceding+=requests[i].Count;
        }
        var shifts=new List<ChildOrderShift>();int nextSlot=0;long delta=0;
        foreach(var row in rows)
        {
            while(nextSlot<byOrder.Length && slots[byOrder[nextSlot]]<=row.Order)delta+=requests[byOrder[nextSlot++]].Count;
            if(delta==0)continue;
            if(row.Id<=0 || row.Order+delta>int.MaxValue)throw Stale();
            shifts.Add(new(row.Id,row.Order,checked((int)(row.Order+delta))));
        }
        result[0]=result[0] with {Shifts=shifts.OrderBy(p=>p.Id).ToArray()};
        return result;
    }

    private static RootTarget[] ReadRootTargets(SqlConnection conn,SqlTransaction tx,long doc,long[] sections,
        ExcelImportBlock block,CancellationToken ct,bool writing=false)
    {
        if(!sections.Contains(0))return ReadExistingRootTargets(conn,tx,doc,sections,block,ct);
        if(sections.Length!=block.Sections.Count || sections.Any(id=>id<0))throw Stale();
        var kept=new ExcelImportBlock();
        for(int i=0;i<sections.Length;i++)if(sections[i]>0)kept.Sections.Add(block.Sections[i]);
        var existing=kept.Sections.Count==0 ? Array.Empty<RootTarget>() : ReadExistingRootTargets(conn,tx,doc,sections.Where(id=>id>0).ToArray(),kept,ct);
        var order=SqlServerExcelAppend.ReadNextSectionOrder(conn,tx,doc,writing);
        if(order<0 || (long)order+sections.Count(id=>id==0)-1>int.MaxValue)throw Stale();
        int index=0,created=0;
        return sections.Select(id=>id>0 ? existing[index++] : new RootTarget(0,checked(order+created++))).ToArray();
    }

    private static RootTarget[] ReadExistingRootTargets(SqlConnection conn,SqlTransaction tx,long doc,
        long[] sections,ExcelImportBlock block,CancellationToken ct)
    {
        if(sections.Length==0 || sections.Length!=block.Sections.Count || sections.Distinct().Count()!=sections.Length)throw Stale();
        using var cmd=new SqlCommand("""
            SELECT n.ord,sy.id,sy.name,(SELECT COALESCE(MAX(CONVERT(bigint,p.[order])),-1)+1 FROM dbo.positions p WHERE p.system_id=sy.id)
            FROM OPENJSON(@sections) WITH(id bigint '$.id',ord int '$.ord') n JOIN dbo.systems sy ON sy.id=n.id
            WHERE sy.contract_id=@doc AND sy.parent_id IS NULL AND sy.stage_sys_src IS NULL ORDER BY n.ord;
            """,conn,tx);
        cmd.Parameters.Add("@doc",SqlDbType.BigInt).Value=doc;
        cmd.Parameters.Add("@sections",SqlDbType.NVarChar,-1).Value=JsonSerializer.Serialize(sections.Select((id,ord)=>new{id,ord}));
        using var cancel=SqlReadCancellation.Register(cmd,ct);
        using var rd=SqlReadCancellation.ExecuteReader(cmd,ct);
        var targets=new RootTarget[sections.Length];
        for(int i=0;i<sections.Length;i++)
        {
            if(!rd.Read() || SqlInteger.ReadInt32(rd,0)!=i || SqlInteger.ReadInt64(rd,1)!=sections[i] ||
                rd.GetString(2)!=block.Sections[i].Name)throw Stale();
            long order=SqlInteger.ReadInt64(rd,3);
            int count=block.Sections[i].Positions.Sum(p=>checked(1+p.Children.Count));
            if(count<1 || order<0 || order+count-1>int.MaxValue)throw Stale();
            targets[i]=new(sections[i],(int)order);
        }
        if(rd.Read() || rd.NextResult())throw Stale();
        return targets;
    }

    private SectionProof InsertExistingRoots(SqlConnection conn,SqlTransaction tx,long? ownAudit,string? newCatalogSeek)
    {
        long doc=original.Identity.ContractId, obj=original.Identity.ObjectId;
        var targets=RootTargets;
        SqlServerExcelAppend.RequireAudit(conn,tx,doc,obj,keys,ownAudit,default);
        using(var setup=new SqlCommand(SqlServerExcelExistingUpdate.InsertAdditionStagingSql,conn,tx))setup.ExecuteNonQuery();
        var source=ExcelExistingUpdatePlan.Flatten(blocks);
        SqlServerExcelExistingUpdate.InsertAdditionsInTransaction(conn,tx,doc,spec!.FileHash,source.Select(row=>
            new ExcelExistingDifference{Source=row,Existing=null,Kind=ExcelExistingChangeKind.Added,Explanation="",Action=ExcelExistingAction.AddPosition}
        ).ToArray(),null,default,protectedCatalog:true,newCatalogSeek:newCatalogSeek);
        SqlServerExcelAppend.RecordAudit(conn,tx,doc,obj,keys,default,ownAudit,captureAudit:ownAudit is null);
        long audit;int order=targets[0].Order;
        var ids=new long[source.Count+targets.Length];
        for(int i=0;i<targets.Length;i++)ids[i]=targets[i].Id;
        using(var cmd=new SqlCommand("SELECT n.sy,i.id,i.source_order,i.idx FROM #excel_new_ids i JOIN #excel_new n ON n.idx=i.idx ORDER BY i.idx; "+
            GeneratedAuditSql(ownAudit.HasValue),conn,tx))
        {
            if(ownAudit.HasValue)cmd.Parameters.Add("@audit",SqlDbType.BigInt).Value=ownAudit.Value;
            using var rd=cmd.ExecuteReader();
            var counts=RowCounts;
            for(int section=0,index=0;section<targets.Length;section++)
            for(int row=0;row<counts[section];row++,index++)
            {
                if(!rd.Read() || SqlInteger.ReadInt64(rd,0)!=targets[section].Id || SqlInteger.ReadInt32(rd,3)!=source[index].Ordinal ||
                    SqlInteger.ReadInt32(rd,2)!=(long)targets[section].Order+row ||
                    (ids[targets.Length+index]=SqlInteger.ReadInt64(rd,1))<=0)throw Stale();
            }
            if(rd.Read() || !rd.NextResult() || !rd.Read())throw Stale();
            audit=SqlInteger.ReadInt64(rd,0);
            if(audit<=0 || rd.Read() || rd.NextResult())throw Stale();
        }
        var positions=JsonSerializer.Serialize(ids.Skip(targets.Length).Order());
        return new(ids,order,audit,RootDigest(conn,tx,positions,default),RetainedAudit(conn,tx,audit,default));
    }

    private SectionProof GeneratedSection(SqlConnection conn,SqlTransaction tx,long? ownAudit)
    {
        var parents=Layout.ParentOrdinals;
        var targets=StagedExistingAppend ? RootTargets : null;
        var children=ExternalParents;
        var externalCounts=children?.GroupBy(p=>p.SystemId).ToDictionary(g=>g.Key,g=>g.Sum(p=>p.Count));
        bool extended=parents is not null || targets is not null;
        var rows=!extended ?
            "SELECT i.idx,i.id,r.system_id,r.row_order FROM #excel_ids i JOIN #excel_rows r ON r.idx=i.idx ORDER BY i.idx;" :
            """
            SELECT i.idx,i.id,r.system_id,r.row_order,r.parent_idx,i.child,p.parent_id FROM
              (SELECT idx,id,0 AS child FROM #excel_ids UNION ALL SELECT idx,id,1 FROM #excel_child_ids) i
              JOIN #excel_rows r ON r.idx=i.idx JOIN dbo.positions p ON p.id=i.id
              WHERE NOT EXISTS (SELECT CONVERT(binary(8),p.qty),CONVERT(binary(8),p.price),
                CONVERT(binary(8),p.purchase_price),CONVERT(binary(8),p.work_price)
                EXCEPT SELECT CONVERT(binary(8),r.qty),CONVERT(binary(8),r.price),
                CONVERT(binary(8),r.purchase_price),CONVERT(binary(8),r.work_price))
              ORDER BY i.idx;
            """;
        using var cmd=new SqlCommand("SELECT id,row_order FROM #excel_sections ORDER BY row_order; "+rows+" "+
            GeneratedAuditSql(ownAudit.HasValue),conn,tx);
        if (ownAudit.HasValue)cmd.Parameters.Add("@audit",SqlDbType.BigInt).Value=ownAudit.Value;
        int order=targets?[0].Order??0; long audit; var counts=RowCounts; var ids=new long[IdCount];
        using (var rd=cmd.ExecuteReader())
        {
            for (int section=0; section<sectionCount; section++)
            {
                if(targets?[section] is {Id:>0} existing) {ids[section]=existing.Id;continue;}
                if (!rd.Read())throw Stale();
                ids[section]=SqlInteger.ReadInt64(rd,0);
                var rank=SqlInteger.ReadInt32(rd,1);
                if (targets is null && section==0)order=rank;
                if (rank<0 || rank!=(targets is null ? (long)order+section : targets[section].Order))throw Stale();
            }
            if (rd.Read() || !rd.NextResult()) throw Stale();
            int spanIndex=0;
            for (int section=0,index=0; section<sectionCount; section++)
                for (int row=0;row<counts[section];row++,index++)
                {
                    if(children is not null && spanIndex<children.Length && index>=children[spanIndex].FirstIndex+children[spanIndex].Count)spanIndex++;
                    SqlServerExcelPositionBatch.ExternalParent? external=children is not null && spanIndex<children.Length && index>=children[spanIndex].FirstIndex ? children[spanIndex] : null;
                    var rank=external is { } span ? (long)span.Order+index-span.FirstIndex :
                        targets?[section] is {Id:>0} existing ? (long)existing.Order+row-(externalCounts?.GetValueOrDefault(existing.Id)??0) : row;
                    if (!rd.Read() || SqlInteger.ReadInt32(rd,0)!=index ||
                        SqlInteger.ReadInt64(rd,2)!=ids[section] || SqlInteger.ReadInt32(rd,3)!=rank)throw Stale();
                    if (extended)
                    {
                        int parent=parents?[index]??0;
                        if(external is { } parentSpan)
                        {
                            if(rd.IsDBNull(4) || SqlInteger.ReadInt32(rd,4)!=-1 || SqlInteger.ReadInt32(rd,5)!=1 ||
                                rd.IsDBNull(6) || SqlInteger.ReadInt64(rd,6)!=parentSpan.ParentId)throw Stale();
                        }
                        else if (!MatchesGeneratedParent(parent,parent==0 ? null : ids[sectionCount+parent-1],
                            rd.IsDBNull(4) ? null : SqlInteger.ReadInt32(rd,4),SqlInteger.ReadInt32(rd,5),
                            rd.IsDBNull(6) ? null : SqlInteger.ReadInt64(rd,6)))throw Stale();
                    }
                    ids[sectionCount+index]=SqlInteger.ReadInt64(rd,1);
                }
            if (rd.Read() || !rd.NextResult() || !rd.Read()) throw Stale();
            audit=SqlInteger.ReadInt64(rd,0);
            if (audit<=0 || rd.Read() || rd.NextResult())throw Stale();
        }
        var proof=new SectionProof(ids,order,audit,"",RetainedAudit(conn,tx,audit,default));
        var graph=MixedAppend ? MixedGraph(conn,tx,proof,default) :
            AddsExistingRoot ? RootDigest(conn,tx,MarkerSections(proof),default) :
            ImportedDigest(conn,tx,original.Identity.ContractId,MarkerSections(proof),default);
        return proof with {Graph=graph};
    }

    private static int CheckedPartition(int idCount,int[]? rows,int[]? parents)
    {
        if(idCount<2 || rows is not null && (rows.Length==0 || rows.Length>MaxSections || rows.Any(n=>n<1) ||
            rows.Sum(n=>(long)n)+rows.Length!=idCount) || parents is not null &&
            !SqlKpCopyUndoSql.IsAppendedFamilyLayout(rows ?? [idCount-1],parents))throw new InvalidDataException("Invalid Excel section boundaries.");
        return rows?.Length ?? 1;
    }

    internal static byte[] PackSection(SqlWriteIntent intent,string nonce,SectionProof p,int[]? rowCounts=null,int[]? parents=null,bool independentOrders=false)
    {
        if (p.Ids.Length<2 || p.Ids.Any(id=>id is <=0 or >int.MaxValue) || p.Order<0 || p.Audit<=0 ||
            p.Graph.Length!=2*Sha256Bytes || p.AuditDigest.Length!=2*Sha256Bytes)
            throw new InvalidDataException("Invalid generated Excel section proof.");
        int sections=CheckedPartition(p.Ids.Length,rowCounts,parents);
        if (!independentOrders && (long)p.Order+sections-1>int.MaxValue)throw new InvalidDataException("Invalid Excel section ranks.");
        var bytes=SqlWriteGeneratedIds.Encode(intent,nonce,p.Ids,firstNamespaceCount:sections);
        int start=bytes.Length;
        Array.Resize(ref bytes,SectionBytes(p.Ids.Length,sections,parents?.Length ?? 0));
        var tail=bytes.AsSpan(start);
        BinaryPrimitives.WriteInt32LittleEndian(tail,p.Order);
        BinaryPrimitives.WriteInt64LittleEndian(tail[4..],p.Audit);
        Convert.FromHexString(p.Graph).CopyTo(tail[12..]);
        Convert.FromHexString(p.AuditDigest).CopyTo(tail[(12+Sha256Bytes)..]);
        // Preserve the single-root artifact exactly. Multi-root artifacts also
        // bind each worksheet boundary; a differently grouped input cannot decode them.
        if (sections>1)
            for(int i=0;i<sections;i++)
                BinaryPrimitives.WriteInt32LittleEndian(tail[(12+2*Sha256Bytes+i*sizeof(int))..],rowCounts![i]);
        if (parents is not null)
        {
            var family=tail[(12+2*Sha256Bytes+(sections>1 ? sections*sizeof(int) : 0))..];
            for(int i=0;i<parents.Length;i++)BinaryPrimitives.WriteInt32LittleEndian(family[(i*sizeof(int))..],parents[i]);
        }
        return bytes;
    }

    private SectionProof StoredSection(SqlConnection conn,SqlTransaction tx,SqlWriteGeneratedIds.RequestIdentity identity,CancellationToken ct,byte[]? acknowledged=null,string? sourceHash=null)
    {
        var bytes=SqlWriteGeneratedIds.ReadPayload(conn,tx,identity,ProofBytes,ct);
        if (bytes is null || acknowledged is not null && !bytes.AsSpan().SequenceEqual(acknowledged) ||
            sourceHash is not null && Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))!=sourceHash)throw Stale();
        return UnpackSection(bytes,identity,FixtureNonce,IdCount,RowCounts,Layout.ParentOrdinals,independentOrders:AddsExistingRoot);
    }

    internal static SectionProof UnpackSection(byte[] bytes,SqlWriteGeneratedIds.RequestIdentity identity,string nonce,int count,int[]? rowCounts=null,int[]? parents=null,bool independentOrders=false)
    {
        int sections=CheckedPartition(count,rowCounts,parents);
        if (bytes.Length!=SectionBytes(count,sections,parents?.Length ?? 0))throw new InvalidDataException("Invalid generated Excel section proof.");

        int n=SqlWriteGeneratedIds.PayloadBytes(count);
        var ids=SqlWriteGeneratedIds.Decode(bytes[..n],identity,nonce,count,firstNamespaceCount:sections);
        var tail=bytes.AsSpan(n);
        var p=new SectionProof(ids,BinaryPrimitives.ReadInt32LittleEndian(tail),
            BinaryPrimitives.ReadInt64LittleEndian(tail[4..]),Convert.ToHexString(tail.Slice(12,Sha256Bytes)),
            Convert.ToHexString(tail.Slice(12+Sha256Bytes,Sha256Bytes)));
        if (sections>1)
            for(int i=0;i<sections;i++)
                if (BinaryPrimitives.ReadInt32LittleEndian(tail[(12+2*Sha256Bytes+i*sizeof(int))..])!=rowCounts![i])
                    throw new InvalidDataException("Excel section membership differs from protected input.");
        if (parents is not null)
        {
            var family=tail[(12+2*Sha256Bytes+(sections>1 ? sections*sizeof(int) : 0))..];
            for(int i=0;i<parents.Length;i++)
                if(BinaryPrimitives.ReadInt32LittleEndian(family[(i*sizeof(int))..])!=parents[i])
                    throw new InvalidDataException("Excel component ownership differs from protected input.");
        }
        if (p.Order<0 || !independentOrders && (long)p.Order+sections-1>int.MaxValue || p.Audit<=0 || p.Ids.Any(id=>id>int.MaxValue))throw new InvalidDataException("Invalid generated Excel section proof.");
        return p;
    }

    internal sealed record MixedShape(long[] NewIds,int[] NewCounts,int NewOrder,RootTarget[] ExistingTargets,long[] ExistingRows,int[] ExistingCounts,int[]? NewParents,int[]? ExistingParents,
        SqlServerExcelPositionBatch.ExternalParent[]? ExistingExternalParents=null)
    {
        internal string NewSections => JsonSerializer.Serialize(NewIds.Take(NewCounts.Length).Order());
        internal string ExistingPositions => JsonSerializer.Serialize(ExistingRows.Order());
    }

    internal static MixedShape DescribeMixed(RootTarget[] targets,SectionProof proof,int[] counts,int[]? parents=null,
        SqlServerExcelPositionBatch.ExternalParent[]? externalParents=null)
    {
        if(targets.Length!=counts.Length || !targets.Any(t=>t.Id==0) || !targets.Any(t=>t.Id>0) ||
            counts.Any(n=>n<1) || counts.Sum(n=>(long)n)+targets.Length!=proof.Ids.Length || proof.Order!=targets[0].Order ||
            targets.Any(t=>t.Id<0 || t.Order<0) || proof.Ids.Any(id=>id is <=0 or >int.MaxValue) ||
            !SqlKpCopyUndoSql.IsAppendedFamilyLayout(counts,parents) || externalParents is not null &&
            (!SqlServerExcelPositionBatch.ValidExternalParents(externalParents,targets.Select(t=>t.Id).ToArray(),allowGaps:true) ||
             proof.Ids.Skip(targets.Length).Intersect(externalParents.Select(p=>p.ParentId)).Any()))
            throw Stale();
        var externalBySection=externalParents?.ToLookup(p=>p.SystemId);
        List<SqlServerExcelPositionBatch.ExternalParent>? projected=externalParents is null ? null : new();
        var newSections=new List<long>();var newRows=new List<long>();var newCounts=new List<int>();
        List<int>? newParents=parents is null ? null : new();
        var existing=new List<RootTarget>();var existingRows=new List<long>();var existingCounts=new List<int>();
        List<int>? existingParents=parents is null ? null : new();
        int order=0;
        for(int section=0,index=targets.Length;section<targets.Length;section++)
        {
            var target=targets[section];
            var rows=proof.Ids.AsSpan(index,counts[section]).ToArray();
            if(target.Id==0)
            {
                if(newSections.Count==0)order=target.Order;
                if(target.Order!=(long)order+newSections.Count)throw Stale();
                // Protected family ordinals are global across the whole packet.
                // Rebase them only after the parent has been proved in this same
                // new section, using the existing direct-family layout validator.
                if(newParents is not null)
                    foreach(var parent in parents!.AsSpan(index-targets.Length,rows.Length))
                        newParents.Add(parent==0 ? 0 : checked(newRows.Count+parent-(index-targets.Length)));
                newSections.Add(proof.Ids[section]);newRows.AddRange(rows);newCounts.Add(rows.Length);
            }
            else
            {
                if(target.Id!=proof.Ids[section])throw Stale();
                if(externalBySection?.Contains(target.Id)==true)
                {
                    var domain=externalBySection[target.Id];int offset=0;
                    foreach(var span in domain)
                    {
                        if(span.FirstIndex!=index-targets.Length+offset || (long)offset+span.Count>rows.Length)throw Stale();
                        if(parents is not null)
                            foreach(int owner in parents.AsSpan(span.FirstIndex,span.Count))if(owner!=0)throw Stale();
                        // New section rows disappear from the existing-only inverse.
                        // Rebase ONLY this proved source span, never a native parent ID.
                        projected!.Add(span with {FirstIndex=existingRows.Count+offset});
                        offset+=span.Count;
                    }
                    if(offset==rows.Length ? domain.First().Order!=target.Order : domain.Any(span=>(long)span.Order+span.Count>target.Order))throw Stale();
                    if(parents is not null && offset<rows.Length)
                    {
                        int prefixEnd=index-targets.Length+offset;
                        foreach(var parent in parents.AsSpan(prefixEnd,rows.Length-offset))if(parent>0 && parent<=prefixEnd)throw Stale();
                    }
                }
                if(existingParents is not null)
                    foreach(var parent in parents!.AsSpan(index-targets.Length,rows.Length))
                        existingParents.Add(parent==0 ? 0 : checked(existingRows.Count+parent-(index-targets.Length)));
                existing.Add(target);existingRows.AddRange(rows);existingCounts.Add(rows.Length);
            }
            index+=rows.Length;
        }
        // Both existing shape validators also protect the range, namespace and rank maps.
        if(proof.Ids.Take(targets.Length).Distinct().Count()!=targets.Length ||
            proof.Ids.Skip(targets.Length).Distinct().Count()!=proof.Ids.Length-targets.Length)throw Stale();
        return new(newSections.Concat(newRows).ToArray(),newCounts.ToArray(),order,existing.ToArray(),existingRows.ToArray(),existingCounts.ToArray(),
            newParents?.Any(parent=>parent!=0)==true ? newParents.ToArray() : null,
            existingParents?.Any(parent=>parent!=0)==true ? existingParents.ToArray() : null,projected?.ToArray());
    }

    private string MixedGraph(SqlConnection conn,SqlTransaction tx,SectionProof p,CancellationToken ct)
    {
        var shape=DescribeMixed(RootTargets,p,RowCounts,Layout.ParentOrdinals,ExternalParents);
        return ImportedDigest(conn,tx,original.Identity.ContractId,shape.NewSections,ct,shape.ExistingPositions);
    }

    private void ProveEdges(SqlConnection conn,SqlTransaction tx,SectionProof p,bool absent,bool remove,CancellationToken ct)
    {
        var mixed=MixedAppend ? DescribeMixed(RootTargets,p,RowCounts,Layout.ParentOrdinals,ExternalParents) : null;
        if(remove || absent && tx.IsolationLevel is (IsolationLevel.ReadCommitted or IsolationLevel.Serializable))
        {
            // Only physically removed sections belong in the section namespace;
            // append-to-existing targets must not be mistaken for retired sections.
            long[] removedSections=mixed is null ? (AddsExistingRoot ? [] : p.Ids[..sectionCount]) :
                mixed.NewIds[..mixed.NewCounts.Length];
            SqlKpCopyUndoSql.RequireSemanticDeletionEdges(conn,tx,original.Identity.ContractId,p.Ids[sectionCount..],
                removedSections,allowOwnedAreaOrigins:!absent,requireSchema:false,ct);
        }
        if(mixed is { } shape)
        {
            if(shape.ExistingExternalParents is { } spans)
                SqlKpCopyUndoSql.ProveAppendedChildren(conn,tx,original.Identity.ContractId,shape.ExistingTargets,shape.ExistingRows,shape.ExistingCounts,shape.ExistingParents,spans,absent,remove,ct);
            else SqlKpCopyUndoSql.ProveAppendedRoots(conn,tx,original.Identity.ContractId,shape.ExistingTargets,shape.ExistingRows,shape.ExistingCounts,absent,remove,ct,shape.ExistingParents);
            SqlKpCopyUndoSql.ProveAppendedSections(conn,tx,original.Identity.ContractId,shape.NewIds,shape.NewOrder,shape.NewCounts,absent,remove,ct,shape.NewParents);
        }
        else if(AddsExistingRoot)
        {
            var targets=RootTargets;
            if(p.Ids.Length!=IdCount || targets.Length!=sectionCount || p.Order!=targets[0].Order ||
                !p.Ids.Take(sectionCount).SequenceEqual(targets.Select(t=>t.Id)))throw Stale();
            if(HasExternalChildren)
                SqlKpCopyUndoSql.ProveAppendedChildren(conn,tx,original.Identity.ContractId,targets,p.Ids[sectionCount..],RowCounts,Layout.ParentOrdinals,ExternalParents!,absent,remove,ct);
            else SqlKpCopyUndoSql.ProveAppendedRoots(conn,tx,original.Identity.ContractId,targets,p.Ids[sectionCount..],RowCounts,absent,remove,ct,Layout.ParentOrdinals);
        }
        else SqlKpCopyUndoSql.ProveAppendedSections(conn,tx,original.Identity.ContractId,p.Ids,p.Order,RowCounts,absent,remove,ct,Layout.ParentOrdinals);

    }

    private void VerifySectionContents(SqlConnection conn,SqlTransaction tx,Guid marker,SectionProof p,bool absent,CancellationToken ct)
    {
        long doc=original.Identity.ContractId;
        var json=MarkerSections(p);
        var mixed=MixedAppend ? DescribeMixed(RootTargets,p,RowCounts,Layout.ParentOrdinals,ExternalParents) : null;
        if (ReadIndependentIdentity(conn,tx,doc,ct,out var protectedGraph)!=original.Identity || !protectedGraph ||
            CatalogWitness(conn,tx,ExistingCatalogKeys(),ct)!=spec!.Catalog ||
            ReadMarker(conn,tx,ct,false,marker)!=(json,p.Graph) || RetainedAudit(conn,tx,p.Audit,ct)!=p.AuditDigest ||
            ExistingDigest(conn,tx,doc,false,ct,absent ? null : mixed?.NewSections ?? (AddsExistingRoot ? null : json),
                absent ? null : mixed?.ExistingPositions ?? (AddsExistingRoot ? json : null),
                ChildShifts,restored:absent,quantity:quantityEvidence?.Edits)!=original.Digest ||
            !absent && (mixed is not null ? ImportedDigest(conn,tx,doc,mixed.NewSections,ct,mixed.ExistingPositions) :
                AddsExistingRoot ? RootDigest(conn,tx,json,ct) : ImportedDigest(conn,tx,doc,json,ct))!=p.Graph)throw Stale();
        quantityCommand?.VerifyCombinedQuantity(conn,tx,marker,beforeState:marker!=Intent.OperationId,ct);
    }

    internal string? RequireSpecOriginal(SqlConnection conn,SqlTransaction tx,CancellationToken ct,bool writing=false)
    {
        if (spec is not { Previous:null,Removing:false } || ReadOriginal(conn,tx,original.Identity.ContractId,ct)!=original ||
            !SqlKpCopyUndoSql.IsSystemSchemaEligible(conn,tx,ct) || CatalogWitness(conn,tx,ExistingCatalogKeys(),ct)!=spec.Catalog) throw Stale();
        if(AddsExistingRoot)
        {
            var targets=RootTargets;
            if(HasExternalChildren)
            {
                var children=ChildTargetsWithSpans;
                var (current,plans)=ReadChildMixedTargets(conn,tx,original.Identity.ContractId,targets.Select(t=>t.Id).ToArray(),children,blocks.Single(),ct,writing);
                if(!targets.SequenceEqual(current))throw Stale();
                for(int i=0;i<plans.Length;i++)
                    if(plans[i].Order!=children[i].Span!.Order || !plans[i].Shifts.SequenceEqual(children[i].Shifts??[]))throw Stale();
            }
            else if(!ReadRootTargets(conn,tx,original.Identity.ContractId,targets.Select(t=>t.Id).ToArray(),
                blocks.Single(),ct,writing).SequenceEqual(targets))throw Stale();
        }
        if(quantityCommand is not null)
        {
            quantityCommand.RequireCombinedQuantityAdmission(conn,tx,ct);
            if(!writing)quantityCommand.RequireExcelQuantitySnapshot(conn,tx,ct);
        }
        if(spec.Created is not { } created)return null;
        var all=SpecificationCatalogKeys(blocks.Single());
        var seek=SqlRootPositionInsertCommand.ExcelCatalogKeySeek(conn,tx);
        if(!ReadMissingKeys(conn,tx,all,ct,writing ? seek : null).SequenceEqual(created.Select(x=>x.Key)))
            throw Stale();
        return seek;
    }

    internal IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> ReadSpecReceiptValues(SqlConnection conn,SqlTransaction tx,
        int contract,Guid epoch,byte[]? acknowledged,CancellationToken ct)
    {
        if (spec is null || contract!=original.Identity.ContractId || epoch!=Intent.ProtocolEpoch)throw Stale();
        var p=StoredSection(conn,tx,new(Intent),ct,acknowledged);
        VerifySectionContents(conn,tx,Intent.OperationId,p,spec.Removing,ct);
        ProveEdges(conn,tx,p,spec.Removing,false,ct);
        if (!spec.Removing && spec.Previous is { } undo)
        {
            var retired=StoredSection(conn,tx,undo,ct,sourceHash:spec.PreviousArtifact);
            RequirePriorMarker(conn,tx,undo,retired,p,ct);
            ProveEdges(conn,tx,retired,true,false,ct);
        }
        return Intent.Changes.ToDictionary(change=>change.Target,change=>change.Desired);
    }

    private void RequirePriorMarker(SqlConnection conn,SqlTransaction tx,SqlWriteGeneratedIds.RequestIdentity source,
        SectionProof previous,SectionProof current,CancellationToken ct)
    {
        if (previous.Audit!=current.Audit || previous.AuditDigest!=current.AuditDigest || previous.Order!=current.Order ||
            ReadMarker(conn,tx,ct,false,source.OperationId)!=(MarkerSections(previous),previous.Graph))throw Stale();
    }

    private SqlWriteReceipt ApplySpecification(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        var step=spec!; long doc=original.Identity.ContractId;
        SectionProof? prior=null;
        string? seek=null;
        if(step.Previous is { } source)
        {
            if(source.ClientSessionId!=intent.ClientSessionId || source.ProtocolEpoch!=intent.ProtocolEpoch)throw Stale();
            prior=StoredSection(conn,tx,source,default,sourceHash:step.PreviousArtifact);
            VerifySectionContents(conn,tx,source.OperationId,prior,!step.Removing,default);
            // Once per set: lock every incoming edge, then remove only on a proved own Undo.
            ProveEdges(conn,tx,prior,!step.Removing,step.Removing,default);
        }
        else seek=RequireSpecOriginal(conn,tx,default,writing:true);
        var orderChanges=intent.Changes.Where(change=>change.Target.Entity==SqlWriteEntity.Position && change.Target.Field=="order").ToDictionary(change=>change.Target.Id);
        var orderActual=new List<SqlWriteAppliedChange>(orderChanges.Count);
        if(orderChanges.Count!=0)
        {
            foreach(var domain in ChildTargetsWithSpans.GroupBy(child=>child.Span!.SectionId))
            {
                var shifts=domain.SelectMany(child=>child.Shifts??[]).ToArray();
                if(shifts.Length==0)continue;
                var orderIntent=new SqlWriteIntent(intent.OperationId,intent.ClientSessionId,intent.Kind,shifts.Select(shift=>orderChanges[shift.Id]),
                    atomicGroupId:intent.AtomicGroupId,protocolEpoch:intent.ProtocolEpoch);
                orderActual.AddRange(SqlScopedOrderWrite.Apply(conn,tx,orderIntent,SqlWriteEntity.Position,domain.Key,
                    doc,original.Identity.ObjectId).Changes);
            }
            if(orderActual.Count!=orderChanges.Count)throw Stale();
        }
        quantityCommand?.ApplyCombinedQuantity(conn,tx);
        SectionProof p;
        if(step.Removing)
        {
            p=prior ?? throw Stale();
        }
        else if(AddsExistingRoot && !StagedExistingAppend)p=InsertExistingRoots(conn,tx,prior?.Audit,seek);
        else
        {
            SqlServerExcelAppend.ApplyInTransaction(conn,tx,doc,blocks,keys,default,prior?.Audit,captureAudit:prior is null,newCatalogSeek:seek,targets:StagedExistingAppend ? RootTargets : null,
                existingSourceHash:StagedExistingAppend ? step.FileHash : null,externalParents:ExternalParents);
            p=GeneratedSection(conn,tx,prior?.Audit);
        }
        WriteMarker(conn,tx,MarkerSections(p),p.Graph);
        var c=intent.Changes.Single(change=>change.Target.Entity==SqlWriteEntity.Contract);
        var bytes=PackSection(Intent,FixtureNonce,p,RowCounts,Layout.ParentOrdinals,independentOrders:AddsExistingRoot);
        var receipt=new SqlWriteReceipt(intent,new[]{new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)}.Concat(orderActual)
            .Concat(quantityCommand?.Intent.Changes.Select(change=>new SqlWriteAppliedChange(change.Target,change.Expected,change.Desired))??[]))
            { GeneratedIdentity=bytes };
        SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        if (!step.Removing)
        {
            if(AddsExistingRoot && !StagedExistingAppend)
            {
                using var verify=new SqlCommand(SqlServerExcelExistingUpdate.VerifyOrdinaryAdditionsSql,conn,tx);
                verify.Parameters.Add("@contract",SqlDbType.BigInt).Value=doc;
                verify.ExecuteNonQuery();
            }
            else SqlServerExcelPositionBatch.Verify(conn,tx,default,existingSections:StagedExistingAppend ? RootTargets.Where(t=>t.Id>0).Select(t=>t.Id).ToArray() : null,
                owner:StagedExistingAppend ? doc : null,externalParents:ExternalParents);
        }
        if(seek is not null)VerifyCreatedCatalog(conn,tx,step.Created!);
        var stored=SqlWriteGeneratedIds.ReadPayload(conn,tx,intent,ProofBytes,default);
        if(stored is null || !bytes.AsSpan().SequenceEqual(stored))throw Stale();
        if (step.Previous is { } previous && prior is not null)
        {
            RequirePriorMarker(conn,tx,previous,prior,p,default);
            // Redo allocates fresh IDs. A trigger/reseed must not resurrect any old
            // section, position or incoming link, even under a different owner.
            if (!step.Removing)ProveEdges(conn,tx,prior,true,false,default);
        }
        VerifySectionContents(conn,tx,intent.OperationId,p,step.Removing,default);
        ProveEdges(conn,tx,p,step.Removing,false,default);
        return receipt;
    }
}
