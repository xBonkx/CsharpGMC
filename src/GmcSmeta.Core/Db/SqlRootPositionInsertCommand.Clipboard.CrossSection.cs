using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlRootPositionInsertCommand
{
    internal readonly record struct ClipboardDuplicateRoot(int Id,int SystemId);
    private sealed record ClipboardSource(Original Section,(long Id,int Ordinal)[] Roots,SqlSectionOrderOriginal.Entry[] Family,int FirstRow=0,int? SectionOrder=null,int? ParentOrder=null);
    private readonly ClipboardSource[]? clipboardSources;

    internal static bool SupportsClipboardCrossSectionDuplicate(Original target,IReadOnlyDictionary<long,Original> sections,
        IReadOnlyList<CopiedRow> rows,IReadOnlyList<ClipboardDuplicateRoot> roots,long anchor,
        ILookup<int,int>? displayedChildren=null) =>
        TryClipboardCrossSectionSources(target,sections,rows,roots,anchor,displayedChildren,out _);

    // Branch order matters only when the chosen subsections have different parents.
    // Within a single parent (including null), only the children need an exact native order.
    internal static bool OrderedFormulaSections(Original target,IReadOnlyDictionary<long,Original> sections,
        IReadOnlyList<ClipboardDuplicateRoot> roots,Func<int,int?> orderAt,Func<int,int?>? parentOrderAt=null) =>
        OrderedFormulaSections(target,sections,roots,orderAt,parentOrderAt,out _);

    private static bool OrderedFormulaSections(Original target,IReadOnlyDictionary<long,Original> sections,
        IReadOnlyList<ClipboardDuplicateRoot> roots,Func<int,int?> orderAt,Func<int,int?>? parentOrderAt,out bool across)
    {
        across=roots.Any(r=>sections.TryGetValue(r.SystemId,out var s) && s.ParentSystemId!=target.ParentSystemId);
        HashSet<long>? branches=across ? [] : null;
        long? priorBranch=null;
        int priorId=0,priorSlot=int.MinValue,priorRank=-1;
        for(int i=0;i<roots.Count;i++)
        {
            int id=roots[i].SystemId;
            if(orderAt(i) is not int order || order<0 || !sections.TryGetValue(id,out var section) || section.SystemId!=id ||
                section.Identity!=target.Identity || !section.RequiresProtectedIdentity) return false;
            if(section.ParentSystemId is long parent && (parent<=0 || !sections.TryGetValue(parent,out var enclosing) ||
                enclosing.SystemId!=parent || enclosing.ParentSystemId.HasValue || enclosing.Identity!=target.Identity ||
                !enclosing.RequiresProtectedIdentity)) return false;
            int slot=order;
            if(across)
            {
                long branch=section.ParentSystemId??id;
                if((section.ParentSystemId.HasValue ? parentOrderAt?.Invoke(i) : order) is not int rank ||
                    (branch==priorBranch ? rank!=priorRank : rank<=priorRank)) return false;
                if(branch!=priorBranch)
                {
                    if(!branches!.Add(branch)) return false;
                    priorSlot=int.MinValue;
                }
                // EstimateReader emits the branch's own positions before its first subsection.
                // -1 is an ordering slot only, never a native SQL order to write or compare.
                if(!section.ParentSystemId.HasValue) slot=-1;
                priorRank=rank; priorBranch=branch;
            }
            if(id==priorId ? slot!=priorSlot : slot<=priorSlot) return false;
            priorId=id; priorSlot=slot;
        }
        return true;
    }

    private static bool TryClipboardCrossSectionSources(Original target,IReadOnlyDictionary<long,Original> sections,
        IReadOnlyList<CopiedRow> rows,IReadOnlyList<ClipboardDuplicateRoot> roots,long anchor,
        ILookup<int,int>? displayedChildren,out ClipboardSource[] sources)
    {
        sources=[];
        bool formula=rows.Any(r=>r is FirstFormulaCopy),across=false;
        if (formula && !rows.All(HasMaterialFamilyShape)) return false;
        if(roots.Count<2 || roots.Count!=rows.Count || roots[^1].Id!=anchor || roots[^1].SystemId!=target.SystemId ||
            roots.Select(r=>r.Id).Distinct().Count()!=roots.Count || roots.All(r=>r.SystemId==target.SystemId) ||
            !(formula ? rows[0] is FirstFormulaCopy f && SupportsPastedClipboardFamilies(f.Nonce,target,rows,anchor) &&
                OrderedFormulaSections(target,sections,roots,i=>((FirstFormulaCopy)rows[i]).Origin!.SectionOrder,
                    i=>((FirstFormulaCopy)rows[i]).Origin!.ParentOrder,out across) :
                rows.Any(r=>r.Children is {Count:>0}) ? SupportsClipboardFamiliesTarget(target,rows,anchor) :
                SupportsClipboardBatch(target,rows,anchor))) return false;

        var result=new List<ClipboardSource>();
        var ordinalGroups=roots.Select((row,ordinal)=>(row,ordinal)).GroupBy(x=>x.row.SystemId);
        int firstRow=0;
        foreach(var group in ordinalGroups)
        {
            if(!sections.TryGetValue(group.Key,out var section) || section.SystemId!=group.Key ||
                section.Identity!=target.Identity || !section.RequiresProtectedIdentity) return false;
            if(group.Key==target.SystemId && !SameOriginal(section,target)) return false;
            var members=Members(section).ToDictionary(e=>e.Id);
            var children=members.Values.ToLookup(e=>e.ParentId);
            var family=new List<SqlSectionOrderOriginal.Entry>();
            int prior=-1,end=-1,imageEnd=-1;
            foreach(var (root,ordinal) in group)
            {
                if(!members.TryGetValue(root.Id,out var expected) || expected.ParentId is not null ||
                    expected.Outside!=false || expected.StageSource is not null || expected.Order<=prior) return false;
                prior=expected.Order;
                var direct=children[root.Id].OrderBy(e=>e.Order).ThenBy(e=>e.Id).ToArray();
                if(direct.Length!=(rows[ordinal].Children?.Count??0) ||
                    direct.Any(e=>e.Outside!=false || e.StageSource is not null || children.Contains(e.Id)) ||
                    displayedChildren is not null && !direct.Select(e=>e.Id).SequenceEqual(displayedChildren[root.Id].Select(id=>(long)id)))
                    return false;
                if(formula)
                {
                    var origin=((FirstFormulaCopy)rows[ordinal]).Origin!;
                    if(across && !origin.ExactHeader || origin.SectionParent!=section.ParentSystemId || !MatchesFormulaDonor(origin,section,expected,direct,end,imageEnd)) return false;
                    end=expected.Order+1+direct.Length; imageEnd=origin.At+origin.Ids.Length;
                }
                family.Add(expected);
                family.AddRange(direct);
            }
            if(formula || group.Key!=target.SystemId)
                result.Add(new(section with {Members=null},group.Select(x=>((long)x.row.Id,x.ordinal)).ToArray(),
                    formula?family.ToArray():family.OrderBy(e=>e.Id).ToArray(),firstRow,
                    formula ? ((FirstFormulaCopy)rows[group.First().ordinal]).Origin!.SectionOrder : null,
                    across ? ((FirstFormulaCopy)rows[group.First().ordinal]).Origin!.ParentOrder : null));
            firstRow+=family.Count;
        }
        sources=result.OrderBy(s=>s.Section.SystemId).ToArray();
        return true;
    }

    internal static SqlRootPositionInsertCommand CreateOwnedClipboardCrossSectionDuplicate(string nonce,Original target,
        IReadOnlyDictionary<long,Original> sections,IReadOnlyList<CopiedRow> rows,IReadOnlyList<ClipboardDuplicateRoot> roots,
        IReadOnlyList<long> catalog,long anchor,Guid operation,Guid owner)
    {
        if(!Guid.TryParseExact(nonce,"N",out _) ||
            !TryClipboardCrossSectionSources(target,sections,rows,roots,anchor,null,out var sources) ||
            catalog.Count!=rows.Sum(r=>1+(r.Children?.Count??0)) || catalog.Any(id=>id<=0))
            throw new SqlWriteDependencyException("Изменились исходные разделы или состав копии. Копирование отменено.");
        if(rows.Any(r=>r.Children is {Count:>0}))
            return CreateOwnedClipboardGraph(nonce,target,rows,catalog,anchor,operation,owner,sources,pasted:rows[0] is FirstFormulaCopy);
        return new(nonce,target with {Members=Array.AsReadOnly(Members(target).ToArray())},operation,owner,
            afterId:anchor,batch:rows.Select((r,i)=>new ClipboardRoot(r with {Children=null},catalog[i])).ToArray(),
            clipboardSources:sources);
    }

    private IEnumerable<long> EnclosingClipboardSections() => (clipboardSources??[])
        .Where(s=>s.SectionOrder.HasValue).Select(s=>s.Section.ParentSystemId).OfType<long>().Distinct();

    private IEnumerable<SqlWriteScopeRequest> ClipboardSourceScopes() =>
        (clipboardSources??[]).Select(s=>s.Section.SystemId).Concat(EnclosingClipboardSections()).Distinct().SelectMany(id=>
            new SqlWriteScopeRequest[] {
                new(new(SqlWriteEntity.System,id,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.System,id,SqlWriteScopeRole.Structure),SqlWriteLockMode.Shared)
            });

    private IEnumerable<SqlWriteExpectation> ClipboardSourceDependencies()
    {
        foreach(var parent in EnclosingClipboardSections())
            yield return new(new(SqlWriteEntity.System,parent,"clipboard_enclosing_contract"),SqlWriteValue.From(original.Identity.ContractId));
        foreach(var source in clipboardSources??[])
        {
            yield return new(new(SqlWriteEntity.System,source.Section.SystemId,"clipboard_source_name"),SqlWriteValue.From(source.Section.Name));
            yield return new(new(SqlWriteEntity.System,source.Section.SystemId,"clipboard_source_parent"),SqlWriteValue.From(source.Section.ParentSystemId));
            if(source.SectionOrder is int order)
                yield return new(new(SqlWriteEntity.System,source.Section.SystemId,"clipboard_source_section_order"),SqlWriteValue.From(order));
            if(source.ParentOrder is int branch)
                yield return new(new(SqlWriteEntity.System,source.Section.SystemId,"clipboard_source_parent_order"),SqlWriteValue.From(branch));
            foreach(var (id,ordinal) in source.Roots)
                yield return new(new(SqlWriteEntity.Position,id,"clipboard_source_ordinal"),SqlWriteValue.From(ordinal));
            foreach(var entry in source.Family)
            {
                yield return new(new(SqlWriteEntity.Position,entry.Id,"clipboard_source_system"),SqlWriteValue.From(source.Section.SystemId));
                yield return new(new(SqlWriteEntity.Position,entry.Id,"clipboard_source_parent"),SqlWriteValue.From(entry.ParentId));
                yield return new(new(SqlWriteEntity.Position,entry.Id,"clipboard_source_order"),SqlWriteValue.From(entry.Order));
            }
        }
    }

    private void RequireClipboardSourceFamilies(SqlConnection conn,SqlTransaction tx)
    {
        foreach(var source in clipboardSources??[])
        {
            bool target=source.Section.SystemId==original.SystemId;
            if(!target)
            {
                // Check incoming/deeper edges too, even though only selected families are bound.
                var current=Read(conn,tx,source.Section.Identity.ContractId,source.Section.SystemId,false);
                var roots=source.Roots.Select(r=>r.Id).ToHashSet();
                var family=Members(current).Where(e=>roots.Contains(e.Id) || e.ParentId is long parent && roots.Contains(parent));
                if(!SameOwner(current,source.Section) || !family.SequenceEqual(source.SectionOrder.HasValue ?
                    source.Family.OrderBy(e=>e.Id) : source.Family.AsEnumerable()))
                    throw new SqlWriteDependencyException("В исходном разделе изменился состав или порядок выбранных позиций. Копирование отменено.");
            }
            if(target || source.SectionOrder.HasValue)
            {
                // SameOriginal/RequireInsertedTree checks the full target; the native donor predicate
                // pins the declared section slice of the one ordered batch before and after INSERT.
                var members=source.Family;
                var ids=members.Select(e=>e.Id).ToArray();
                var first=source.FirstRow;
                if(batch is null || members.Length==0 || first<0 || first>batch.Length-members.Length || source.Roots.Length==0 ||
                    target && (first+members.Length!=batch.Length || members[^1].Order!=insertionOrder-1) ||
                    !new ArraySegment<ClipboardRoot>(batch,first,members.Length).Where(r=>r.ParentOrdinal is null)
                        .SelectMany(r=>(r.Row as FirstFormulaCopy)?.Origin?.Ids??[]).Select(id=>(long)id).SequenceEqual(ids) ||
                    members.Where((e,i)=>e.ParentId!=ExpectedClipboardParent(ids,i,first) || i>0 &&
                        (e.Order<=members[i-1].Order || e.ParentId.HasValue && e.Order!=members[i-1].Order+1)).Any())
                    throw new SqlWriteDependencyException("Изменился исходный состав дублирования.");
                RequireBatchRowValues(conn,tx,Intent.OperationId,ids,null,true,default,donors:members,first:first,
                    donorSystem:source.Section.SystemId,sectionOrder:source.SectionOrder,sectionParent:source.Section.ParentSystemId,parentOrder:source.ParentOrder);
            }
        }
    }
}
