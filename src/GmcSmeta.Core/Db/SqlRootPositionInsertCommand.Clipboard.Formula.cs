using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlRootPositionInsertCommand
{
    // One frozen Ctrl+C root. The displayed decimal alone cannot distinguish adjacent SQL
    // FLOATs; each scalar and logical map key must agree with the same native publication.
    // Do not retain the entire opened estimate just to compare Ctrl+C witnesses after switching documents.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<EstimateReader.OpeningPositions,object> ClipboardImages=new();
    private sealed record SourceFamily(long Contract,int System,int[] Ids,object Image,int At,int? SectionOrder,int? SectionParent,int? ParentOrder,bool ExactHeader,bool Plain,int PartialParent=0,int ParentCount=0,long? LinkedFull=null,long[]? LinkedSources=null);
    internal sealed partial class FirstFormulaOriginal
    {
        private readonly CopiedRow Copy;
        private readonly string Nonce;
        private readonly SqlSectionIdentity Source;
        private readonly (SqlScopedNumericCell Qty,SqlScopedNumericCell Sale,SqlScopedNumericCell Purchase,SqlScopedNumericCell Work)? Cells;
        private readonly SourceFamily? Family;
        internal int? ParentOrder => Family?.ParentOrder;
        private FirstFormulaOriginal(CopiedRow copy,string nonce,SqlSectionIdentity source,
            (SqlScopedNumericCell,SqlScopedNumericCell,SqlScopedNumericCell,SqlScopedNumericCell)? cells, SourceFamily? family=null) =>
            (Copy,Nonce,Source,Cells,Family)=(copy,nonce,source,cells,family);

        internal CopiedRow Verify(string nonce,SqlSectionIdentity target,bool bindPlainFamily=false)
        {
            bool linked=Family is {LinkedFull:long full,LinkedSources:{Length:>0}} && Source.StageOf==full && SqlSystemCopyCommand.Supports(Source);
            if (nonce!=Nonce || Source.ProtocolEpoch!=target.ProtocolEpoch || (!Admitted(Source) && !linked) || !Admitted(target) ||
                !SqlSystemCopyCommand.CopyFormulaValuesMatch(Copy.Formulas,true,(double)Copy.Qty,(double)Copy.Price,(double?)Copy.PurchasePrice,(double?)Copy.WorkPrice))
                throw new SqlWriteDependencyException("Исходные значения формул не совпадают со скопированными строками.");
            var keys=SqlFormulaKeyEvidence.ReadSelected(SqlWriteValue.From(Copy.Formulas),["qty","price","purchase_price","work_price"]);
            if(Family is {PartialParent:>0} && (keys["price"].Value is not null || keys["work_price"].Value is not null))
                throw new SqlWriteDependencyException("Продажа и СМР не являются формулами комплектующей.");
            bool childFormula=false;
            foreach (var child in Copy.Children??[])
            {
                if (child.Formulas.Length==0 && !child.FormulaPurchasePrice.HasValue) continue;
                // Native component editors admit quantity and planned purchase, never sale or SMR.
                if (child.Formulas.Length>10_000 || !SqlSystemCopyCommand.CopyFormulaValuesMatch(child.Formulas,true,(double)child.Qty,null,(double?)child.FormulaPurchasePrice) ||
                    SqlFormulaKeyEvidence.ReadSelected(SqlWriteValue.From(child.Formulas),["qty","purchase_price"]).Values.All(v=>v.Value is null))
                    throw new SqlWriteDependencyException("Исходная формула количества или закупочной цены комплектующей не подтверждена.");
                childFormula=true;
            }
            if(!childFormula && keys.Values.All(e=>e.Value is null))
            {
                if(Family is not {Plain:true} || !PlainDisplayRoot(Copy)) throw new SqlWriteDependencyException("В строке нет исходной формулы.");
                if(!bindPlainFamily) return Copy; // unchanged ordinary payload for the independent first-section route
            }
            if(Cells is { } c)
            {
                if(!c.Qty.FormulaEvidence.Equals(keys["qty"]) ||
                    !c.Sale.FormulaEvidence.Equals(keys["price"]) || !c.Purchase.FormulaEvidence.Equals(keys["purchase_price"]) ||
                    !c.Work.FormulaEvidence.Equals(keys["work_price"]) || !c.Qty.Value.MatchesNative((double)Copy.Qty) ||
                    !c.Sale.Value.MatchesNative((double)Copy.Price) || !c.Purchase.Value.MatchesNative((double?)Copy.PurchasePrice) ||
                    !c.Work.Value.MatchesNative((double?)Copy.WorkPrice)) throw new SqlWriteDependencyException("Исходная формула строки изменилась.");
            }
            return new FirstFormulaCopy(Copy,Nonce,Source.ProtocolEpoch,Family){WorkPrice=Copy.WorkPrice};
        }

        // A selected component is copied as an independent line (the legacy
        // Ctrl+C projection). Its old parent is evidence, never a new parent ID.
        // Capture every selected child from the same complete native publication
        // and prove the ORIGINAL whole direct family once per parent.
        internal static IReadOnlyDictionary<CopiedRow,FirstFormulaOriginal>? CapturePartial(
            string nonce,SqlSectionIdentity owner,EstimateDocument source,
            IReadOnlyList<(EstimateRow Row,CopiedRow Copy)> selected)
        {
            if(!Admitted(owner) || !SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) ||
                source is not {Locked:false,MoneyFromStages:false,PositionsInOrder:EstimateReader.OpeningPositions pub} ||
                source.ContractId!=owner.ContractId || source.Form!=owner.Form || source.NativePositionOrders is not {} native ||
                native.Count!=source.Positions || pub.Count!=source.Positions || source.NativeSectionSources is not {} systems)
                return null;
            var at=pub.Select((r,i)=>(r.Id,i)).ToDictionary(x=>x.Id,x=>x.i);
            var children=native.Where(x=>x.Value.ParentId.HasValue).ToLookup(x=>x.Value.ParentId!.Value);
            var result=new Dictionary<CopiedRow,FirstFormulaOriginal>(ReferenceEqualityComparer.Instance);
            var parents=new Dictionary<int,int>();
            var chosen=new HashSet<int>();
            foreach(var (row,copy) in selected)
            {
                if(row.ParentPositionId is not int parent || row.Id<=0 || !chosen.Add(row.Id) ||
                    !at.TryGetValue(row.Id,out var index) || !ReferenceEquals(pub[index],row) ||
                    !at.TryGetValue(parent,out var rootIndex) || !systems.TryGetValue(row.SystemId,out var stage) || stage.HasValue ||
                    copy.GetType()!=typeof(CopiedRow) || copy.Children is {Count:>0} || copy.Name!=row.Name ||
                    copy.Unit!=row.Unit || copy.Qty!=row.Qty || copy.Note!=row.Note || copy.Price!=0 || copy.WorkPrice.HasValue ||
                    copy.PurchasePrice.HasValue || copy.Formulas!=row.Formulas) return null;
                if(!parents.TryGetValue(parent,out int count))
                {
                    var root=pub[rootIndex];
                    var parts=children[parent].OrderBy(x=>x.Value.Order).ThenBy(x=>x.Key).ToArray();
                    count=parts.Length;
                    if(root.Id!=parent || root.IsSub || root.IsAreaSummary || root.OutOfKp || root.SystemId!=row.SystemId ||
                        !native.TryGetValue(parent,out var head) || head.ParentId.HasValue || head.StageSource.HasValue ||
                        head.SystemId!=row.SystemId || head.Outside!=false || !head.Order.HasValue ||
                        !ExactPublishedFamily(pub,rootIndex,count) ||
                        parts.Where((p,i)=>p.Key!=pub[rootIndex+i+1].Id || p.Value.SystemId!=root.SystemId ||
                            p.Value.Outside!=false || p.Value.StageSource.HasValue || !p.Value.Order.HasValue ||
                            children.Contains(p.Key)).Any()) return null;
                    parents.Add(parent,count);
                }
                if(index<=rootIndex || index>rootIndex+count) return null;
                // The old standalone component DTO omits purchase; an admitted
                // local purchase expression must keep its exact planned value.
                var map=EstimateClipboardProjection.ComponentFormulaMap(row.Formulas);
                var frozen=copy with {Children=null,Formulas=map,PurchasePrice=row.PurchasePrice};
                if(!MatchesPublishedSourceRow(source,row,frozen,row.SystemId,parent,projectEmptyComponentMap:true)) return null;
                result.Add(copy,new(frozen,nonce,owner,null,
                    new(owner.ContractId,row.SystemId,[row.Id],ClipboardImages.GetOrCreateValue(pub),index,null,null,null,false,
                        PlainDisplayRoot(frozen),parent,count)));
            }
            return result;
        }

        internal static FirstFormulaOriginal? Capture(string nonce,SqlSectionIdentity owner,
            int id,int system,CopiedRow row,IReadOnlyDictionary<(long Id,string Field),SqlScopedNumericCell> numbers,
            EstimateDocument? source=null,EstimateRow? root=null,Original? liveSection=null,bool bindPlainFamily=false)
        {
            bool plain=PlainDisplayRoot(row);
            if (row.GetType()!=typeof(CopiedRow) || plain && !bindPlainFamily ||
                !Admitted(owner) || !SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || id<=0 || system<=0) return null;
            // A mixed stamped paste can include a complete leaf in the same
            // native publication. Its zero-child proof is issued by the same
            // opening reader, not inferred from a missing clipboard DTO.
            if(row.Children is {Count:>0} || bindPlainFamily && source is not null)
            {
                var parts=row.Children??[];
                if(source is not {Locked:false,MoneyFromStages:false,PositionsInOrder:EstimateReader.OpeningPositions pub} ||
                    source.ContractId!=owner.ContractId || source.Form!=owner.Form || source.NativePositionOrders?.Count!=source.Positions || root is null || root.Id!=id || root.SystemId!=system ||
                    root.SortKey<0 || parts.Count>=source.Rows.Count-root.SortKey ||
                    !ReferenceEquals(root,source.Rows[root.SortKey]) || root.Name!=row.Name || root.Unit!=row.Unit || root.Note!=row.Note ||
                    root.Qty!=row.Qty || root.Price!=row.Price || root.PurchasePrice!=row.PurchasePrice || root.WorkPrice!=row.WorkPrice ||
                    root.Formulas!=row.Formulas) return null;
                var start=pub.ExactFamilyIndex(root,parts.Count,plain); if(start<0) return null;
                for(int i=0;i<parts.Count;i++)
                {
                    var child=source.Rows[root.SortKey+1+i]; var copy=parts[i];
                    if(!ReferenceEquals(pub[start+i+1],child) || child.ParentPositionId!=id || child.SystemId!=system || child.Name!=copy.Name || child.Unit!=copy.Unit ||
                        child.Qty!=copy.Qty || child.Price!=0 || child.WorkPrice.HasValue || child.PurchasePrice!=copy.FormulaPurchasePrice || child.Note!=copy.Note ||
                        EstimateClipboardProjection.ComponentFormulaMap(child.Formulas)!=copy.Formulas) return null;
                }
                if(plain || parts.Count==0)
                {
                    int n=0;
                    foreach(var (input,parentOrdinal) in FlattenClipboardFamilies([row]))
                    {
                        if(!MatchesPublishedSourceRow(source,pub[start+n++],input,system,parentOrdinal.HasValue?id:null,
                            projectEmptyComponentMap:true)) return null;
                    }
                }
                int? sectionParent=null;
                if(liveSection is not null)
                {
                    var parent=liveSection.ParentSystemId;
                    if(liveSection.Identity!=owner || liveSection.SystemId!=system || !liveSection.RequiresProtectedIdentity ||
                        parent is <=0 or >int.MaxValue || source.NativeSectionSources is not { } systems ||
                        !systems.TryGetValue(system,out var stage) || stage.HasValue ||
                        parent.HasValue && (!systems.TryGetValue((int)parent.Value,out var parentStage) || parentStage.HasValue)) return null;
                    bool HeaderAt(int i) => i>=0 && i<root.SortKey && source.Rows[i] is {IsSystem:true} section &&
                        section.SortKey==i && section.SystemId==system && section.ParentSystemId==parent && section.Name==liveSection.Name;
                    // In a dense section native order locates the actual published header directly.
                    // Otherwise find the first position of this section in the same immutable list.
                    if(source.NativePositionOrders is not { } native || !native.TryGetValue(id,out var n) || n.Order is not int order ||
                        order<0 || order>=root.SortKey || !HeaderAt(root.SortKey-1-order))
                    {
                        int lo=0,hi=start;
                        while(lo<hi)
                        {
                            int mid=lo+(hi-lo)/2;
                            if(pub[mid].SystemId==system) hi=mid; else lo=mid+1;
                        }
                        int at=pub[lo].SortKey;
                        if(at<=0 || at>=source.Rows.Count || !ReferenceEquals(pub[lo],source.Rows[at]) || !HeaderAt(at-1)) return null;
                    }
                    sectionParent=(int?)parent;
                }
                return new(row with {Children=parts.Count==0 ? null : Array.AsReadOnly(parts.ToArray())},nonce,owner,null,
                    new(owner.ContractId,system,Enumerable.Range(start,1+parts.Count).Select(i=>pub[i].Id).ToArray(),ClipboardImages.GetOrCreateValue(pub),start,source.NativeSectionOrders?.GetValueOrDefault(system),sectionParent,
                        sectionParent is int p ? source.NativeSectionOrders?.GetValueOrDefault(p) : null,liveSection is not null,plain));
            }
            if (plain || bindPlainFamily) return null;
            if (!numbers.TryGetValue((id,"qty"),out var qty) || !numbers.TryGetValue((id,"price"),out var sale) ||
                !numbers.TryGetValue((id,"purchase_price"),out var purchase) || !numbers.TryGetValue((id,"work_price"),out var work))
                return null;
            var basis=qty.Identity;
            if (!basis.Schema32Fixture || basis.EstimateScalarOnly || basis.ComponentNumeric || basis.ParentId is not null ||
                basis.StageSourceId is not null || basis.ProtocolEpoch!=owner.ProtocolEpoch || basis.ContractId!=owner.ContractId ||
                basis.ObjectId!=owner.ObjectId || basis.PositionId!=id || basis.SystemId!=system ||
                !basis.Form.MatchesNative(owner.Form) || !basis.Name.MatchesNative(row.Name) || !basis.Unit.MatchesNative(row.Unit) ||
                qty.Field!=SqlPositionNumericField.Quantity || sale.Field!=SqlPositionNumericField.SalePrice ||
                purchase.Field!=SqlPositionNumericField.PurchasePrice || work.Field!=SqlPositionNumericField.WorkPrice ||
                !SqlPlainPositionRead.SameIdentity(basis,sale.Identity) || !SqlPlainPositionRead.SameIdentity(basis,purchase.Identity) ||
                !SqlPlainPositionRead.SameIdentity(basis,work.Identity))
                return null;
            return new(row with {Children=null},nonce,owner,(qty,sale,purchase,work));
        }
    }

    private static bool ExactPublishedFamily(EstimateReader.OpeningPositions pub,int at,int count) =>
        at>=0 && count>=0 && count<pub.Count-at &&
        (pub.ExactFamilyIndex(pub[at],count,at:at)==at || pub.ExactFamilyIndex(pub[at],count,plain:true,at:at)==at);

    internal static bool VerifiedFirstChildMaps(CopiedRow row) => row is FirstFormulaCopy f && f.Unchanged;

    private static bool MatchesPublishedSourceRow(EstimateDocument document,EstimateRow row,CopiedRow input,int system,long? parent,
        bool projectEmptyComponentMap=false) =>
        document.NativePositionOrders is { } native && native.TryGetValue(row.Id,out var pos) && pos.SystemId==system &&
        pos.Outside==false && !pos.StageSource.HasValue && pos.Order.HasValue && pos.ParentId==row.ParentPositionId &&
        row.SortKey>=0 && row.SortKey<document.Rows.Count && ReferenceEquals(row,document.Rows[row.SortKey]) &&
        // Only at Ctrl+C the legacy projection maps a native "{}" to "".
        // Live donor/readback checks still require the exact unmodified map,
        // including a change from empty to whitespace in the current source.
        MatchesDisplayRow(projectEmptyComponentMap && parent.HasValue && EstimateClipboardProjection.ComponentFormulaMap(row.Formulas)!=row.Formulas
            ? row with {Formulas=EstimateClipboardProjection.ComponentFormulaMap(row.Formulas)} : row,input,system,parent);

    // A copy in the same document may itself still be visible. Admit its maps only when the
    // current SQL publication proves the same complete ordered family and bit-exact cells.
    internal static bool PastedFamilyMoneyBasis(EstimateDocument document,IReadOnlyList<CopiedRow> roots,bool liveDuplicate=false) =>
        PastedFamilyMoneyBasis(document,roots,null,liveDuplicate);
    private static bool PastedFamilyMoneyBasis(EstimateDocument document,IReadOnlyList<CopiedRow> roots,long[]? created,bool liveDuplicate=false)
    {
        if(!roots.Any(r=>r is FirstFormulaCopy)) return !liveDuplicate && BatchMoneyBasis(document);
        var donors=new HashSet<long>();
        if(!ProvenComponentFormulaFamilies(roots,donors:donors) || created is not null &&
            (created.Length!=donors.Count || created.Any(donors.Contains))) return false;
        var maps=new Dictionary<long,string>();
        // Index only the requested roots, in one pass over the fresh publication. Inserting a
        // block before a donor can move its index, but cannot reorder the original families.
        var copies=roots.Cast<FirstFormulaCopy>();
        var pub=document.PositionsInOrder as EstimateReader.OpeningPositions;
        Dictionary<int,int>? starts=null;
        var first=((FirstFormulaCopy)roots[0]).Origin!;
        if(liveDuplicate && (first.Contract!=document.ContractId || pub is null ||
            !ClipboardImages.TryGetValue(pub,out var image) || !ReferenceEquals(image,first.Image))) return false;
        if(first.Contract==document.ContractId)
        {
            if(pub is null) return false;
            starts=copies.SelectMany(f=>f.Origin!.PartialParent>0 ?
                new[]{f.Origin.Ids[0],f.Origin.PartialParent} : new[]{f.Origin.Ids[0]}).Distinct().ToDictionary(id=>id,_=>-1);
            var missing=starts.Count;
            for(int i=0;i<pub.Count && missing>0;i++)
                if(starts.TryGetValue(pub[i].Id,out var found) && found<0) {starts[pub[i].Id]=i; missing--;}
            if(missing!=0) return false;
        }
        int nextCreated=0,previousEnd=0;
        foreach(var copy in copies)
        {
            var origin=copy.Origin!;
            var at=-1;
            if(starts is not null)
            {
                at=starts[origin.Ids[0]];
                if(pub is null || at<previousEnd || origin.Ids.Length>pub.Count-at) return false;
                if(origin.PartialParent>0)
                {
                    var parentAt=starts[origin.PartialParent];
                    if(pub[parentAt].SystemId!=origin.System || at<=parentAt || at>parentAt+origin.ParentCount ||
                        !ExactPublishedFamily(pub,parentAt,origin.ParentCount)) return false;
                }
                else if(pub.ExactFamilyIndex(pub[at],origin.Ids.Length-1,origin.Plain,at)!=at) return false;
                previousEnd=at+origin.Ids.Length;
            }
            int n=0;
            // Relative parent ordinals for the source, absolute ordinals for the receipt.
            foreach(var (input,parent) in FlattenClipboardFamilies([copy]))
            {
                if(at>=0)
                {
                    var row=document.PositionsInOrder[at+n];
                    if(row.Id!=origin.Ids[n] || !MatchesPublishedSourceRow(document,row,input,origin.System,origin.PartialParent>0 ? origin.PartialParent :
                        parent is int p ? origin.Ids[p] : null,projectEmptyComponentMap:origin.PartialParent>0) ||
                        !maps.TryAdd(row.Id,input.Formulas)) return false;
                }
                if(created is not null && !maps.TryAdd(created[nextCreated],input.Formulas)) return false;
                nextCreated++; n++;
            }
        }
        return BatchMoneyBasis(document,maps);
    }

    // Flatten only behind a stamped family: this cannot be submitted independently as a root.
    private sealed record FirstChildFormulaCopy(CopiedChild Child)
        : CopiedRow(Child.Name,Child.Unit,Child.Qty,0m,Child.FormulaPurchasePrice,Child.Note,Child.Formulas,null);

    private sealed record FirstFormulaCopy(CopiedRow Source,string Nonce,Guid Epoch,SourceFamily? Origin)
        : CopiedRow(Source.Name,Source.Unit,Source.Qty,Source.Price,Source.PurchasePrice,Source.Note,Source.Formulas,Source.Children)
    {
        // With-expressions on CopiedRow retain its runtime type. Altering any proved field
        // or changing the frozen direct children invalidates the proof.
        internal bool Unchanged => (ReferenceEquals(Children,Source.Children) || Children is not null && Source.Children is not null && Children.SequenceEqual(Source.Children)) && Name==Source.Name && Unit==Source.Unit &&
            Qty==Source.Qty && Price==Source.Price && PurchasePrice==Source.PurchasePrice && Note==Source.Note &&
            Formulas==Source.Formulas && WorkPrice==Source.WorkPrice;
    }
}
