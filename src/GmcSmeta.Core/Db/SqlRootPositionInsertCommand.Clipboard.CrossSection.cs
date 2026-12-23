using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlRootPositionInsertCommand
{
    internal readonly record struct ClipboardDuplicateRoot(int Id,int SystemId);
    private sealed record ClipboardSource(Original Section,(long Id,int Ordinal)[] Roots,SqlSectionOrderOriginal.Entry[] Family);
    private readonly ClipboardSource[]? clipboardSources;

    internal static bool SupportsClipboardCrossSectionDuplicate(Original target,IReadOnlyDictionary<long,Original> sections,
        IReadOnlyList<CopiedRow> rows,IReadOnlyList<ClipboardDuplicateRoot> roots,long anchor,
        ILookup<int,int>? displayedChildren=null) =>
        TryClipboardCrossSectionSources(target,sections,rows,roots,anchor,displayedChildren,out _);

    private static bool TryClipboardCrossSectionSources(Original target,IReadOnlyDictionary<long,Original> sections,
        IReadOnlyList<CopiedRow> rows,IReadOnlyList<ClipboardDuplicateRoot> roots,long anchor,
        ILookup<int,int>? displayedChildren,out ClipboardSource[] sources)
    {
        sources=[];
        if(roots.Count<2 || roots.Count!=rows.Count || roots[^1].Id!=anchor || roots[^1].SystemId!=target.SystemId ||
            roots.Select(r=>r.Id).Distinct().Count()!=roots.Count || roots.All(r=>r.SystemId==target.SystemId) ||
            !(rows.Any(r=>r.Children is {Count:>0}) ? SupportsClipboardFamiliesTarget(target,rows,anchor) :
                SupportsClipboardBatch(target,rows,anchor))) return false;

        var result=new List<ClipboardSource>();
        var ordinalGroups=roots.Select((row,ordinal)=>(row,ordinal)).GroupBy(x=>x.row.SystemId);
        foreach(var group in ordinalGroups)
        {
            if(!sections.TryGetValue(group.Key,out var section) || section.SystemId!=group.Key ||
                section.Identity!=target.Identity || !section.RequiresProtectedIdentity) return false;
            if(group.Key==target.SystemId && !SameOriginal(section,target)) return false;
            var members=Members(section).ToDictionary(e=>e.Id);
            var children=members.Values.ToLookup(e=>e.ParentId);
            var family=new List<SqlSectionOrderOriginal.Entry>();
            var prior=-1;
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
                family.Add(expected);
                family.AddRange(direct);
            }
            if(group.Key!=target.SystemId)
                result.Add(new(section with {Members=null},group.Select(x=>((long)x.row.Id,x.ordinal)).ToArray(),family.OrderBy(e=>e.Id).ToArray()));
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
            return CreateOwnedClipboardGraph(nonce,target,rows,catalog,anchor,operation,owner,sources);
        return new(nonce,target with {Members=Array.AsReadOnly(Members(target).ToArray())},operation,owner,
            afterId:anchor,batch:rows.Select((r,i)=>new ClipboardRoot(r with {Children=null},catalog[i])).ToArray(),
            clipboardSources:sources);
    }

    private IEnumerable<SqlWriteScopeRequest> ClipboardSourceScopes() =>
        (clipboardSources??[]).SelectMany(s=>new SqlWriteScopeRequest[] {
            new(new(SqlWriteEntity.System,s.Section.SystemId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.System,s.Section.SystemId,SqlWriteScopeRole.Structure),SqlWriteLockMode.Shared)
        });

    private IEnumerable<SqlWriteExpectation> ClipboardSourceDependencies()
    {
        foreach(var source in clipboardSources??[])
        {
            yield return new(new(SqlWriteEntity.System,source.Section.SystemId,"clipboard_source_name"),SqlWriteValue.From(source.Section.Name));
            yield return new(new(SqlWriteEntity.System,source.Section.SystemId,"clipboard_source_parent"),SqlWriteValue.From(source.Section.ParentSystemId));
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
            // Same-section live formula Ctrl+D: SameOriginal already checked the complete
            // target/donor tree. Recheck and pin the selected native cells before shifting or inserting.
            if(source.Section.SystemId==original.SystemId)
            {
                var members=source.Family;
                var ids=members.Select(e=>e.Id).ToArray();
                if(batch is null || members.Length==0 || members.Length!=batch.Length || source.Roots.Length==0 ||
                    members[^1].Order!=insertionOrder-1 ||
                    !batch.Where(r=>r.ParentOrdinal is null).SelectMany(r=>(r.Row as FirstFormulaCopy)?.Origin?.Ids??[]).Select(id=>(long)id).SequenceEqual(ids) ||
                    members.Where((e,i)=>e.ParentId!=ExpectedClipboardParent(ids,i) || i>0 &&
                        (e.Order<=members[i-1].Order || e.ParentId.HasValue && e.Order!=members[i-1].Order+1)).Any())
                    throw new SqlWriteDependencyException("Изменился исходный состав дублирования.");
                RequireBatchRowValues(conn,tx,Intent.OperationId,ids,null,true,default,donors:members);
                continue;
            }
            // Read() rejects foreign or deeper parent edges. Only selected
            // source families are bound; an unrelated edit is not this copy.
            var current=Read(conn,tx,source.Section.Identity.ContractId,source.Section.SystemId,false);
            var roots=source.Roots.Select(r=>r.Id).ToHashSet();
            var family=Members(current).Where(e=>roots.Contains(e.Id) || e.ParentId is long parent && roots.Contains(parent));
            if(!SameOwner(current,source.Section) || !family.SequenceEqual(source.Family))
                throw new SqlWriteDependencyException("В исходном разделе изменился состав или порядок выбранных позиций. Копирование отменено.");
        }
    }
}
