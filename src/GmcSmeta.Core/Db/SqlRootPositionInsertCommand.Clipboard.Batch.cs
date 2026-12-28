using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlRootPositionInsertCommand
{
    // One command, one write transaction and one journal payload for the ordered
    // bundle. Batching *parameters* avoids the SQL Server 2,100-parameter limit.
    private readonly ClipboardRoot[]? batch;
    private const int ParameterChunk=96;

    // Display only; the transaction continues to prove the whole durable position/catalog payload.
    // Cross-section Ctrl+D inserts into one target. Its inverse removes only the target receipt IDs, never the donors.
    internal int? DisplayBatchSection => batch is { Length: > 0 } &&
        original.RequiresProtectedIdentity && original.SystemId is > 0 and <= int.MaxValue
        ? (int)original.SystemId : null;

    internal static bool PlainDisplayRows(IReadOnlyList<CopiedRow> rows) => rows.Count > 0 &&
        (rows.Count != 1 || !EstimateStatistics.IsWorkName(rows[0].Name) ||
            rows[0] is FirstFormulaCopy {Origin:{PartialParent:>0}}) &&
        rows.All(r => r.Children is not { Count: > 0 }) &&
        (rows.All(PlainDisplayRoot) || ProvenComponentFormulaFamilies(rows));

    // No component sale/SMR. A proved internal family may carry the native planned purchase.
    internal static bool DisplayFamilies(IReadOnlyList<CopiedRow> rows) =>
        rows.Count is > 0 and <= PastedPositions.MaxRows && rows.Any(r => r.Children is { Count: > 0 }) &&
        // The estimate reader and the generic draft projection do not classify named work alike.
        (rows.All(r => PlainDisplayRoot(r) && !EstimateStatistics.IsWorkName(r.Name)) || ProvenComponentFormulaFamilies(rows));

    // Shape only: the worker still verifies the local map and all native source cells for every root.
    internal static bool HasMaterialClipboardRootShape(CopiedRow row) =>
        !EstimateStatistics.IsWorkName(row.Name);

    internal static bool NeedsNativeFamilyProof(IReadOnlyList<CopiedRow> rows)
    {
        bool map=false,plain=false,hasFamily=false,hasLeaf=false;
        foreach(var row in rows)
        {
            if(row.Children?.Any(c=>c.Formulas.Length!=0)==true) return true;
            if(row.Children is {Count:>0}) hasFamily=true; else hasLeaf=true;
            if(string.IsNullOrWhiteSpace(row.Formulas) || row.Formulas.Trim()=="{}") plain=true; else map=true;
        }
        return map && (hasFamily ? plain || hasLeaf : rows.Count>1);
    }

    private static bool ProvenComponentFormulaFamilies(IReadOnlyList<CopiedRow> rows,string? nonce=null,Guid? epoch=null,HashSet<long>? donors=null,bool firstSection=false)
    {
        if(rows.Count is 0 or > PastedPositions.MaxRows) return false;
        donors??=[];
        SourceFamily? previous=null;
        bool hasComponentMap=false,hasPlain=false,hasFormula=false,hasFamily=false,hasLeaf=false,hasPartial=false,hasLinked=false;
        foreach(var row in rows)
        {
            var parts=row.Children??[];
            if(row is not FirstFormulaCopy {Origin:{ } origin} proof ||
                !proof.Unchanged || !firstSection && origin.PartialParent==0 && !HasMaterialClipboardRootShape(proof) ||
                origin.PartialParent>0 && (parts.Count!=0 || row.Price!=0m || row.WorkPrice.HasValue) ||
                origin.LinkedFull.HasValue && (origin.LinkedFull<=0 || origin.LinkedSources?.Length!=origin.Ids.Length ||
                    origin.LinkedSources.Any(id=>id<=0)) ||
                origin.Ids.Length!=parts.Count+1 || origin.Ids.Length>PastedPositions.MaxRows-donors.Count ||
                nonce is not null && proof.Nonce!=nonce || epoch.HasValue && proof.Epoch!=epoch ||
                previous is not null && (!ReferenceEquals(previous.Image,origin.Image) || previous.Contract!=origin.Contract ||
                    origin.At<previous.At+previous.Ids.Length)) return false;
            // Ordinary and formula stamps are both issued only from the same native publication.
            hasPartial|=origin.PartialParent>0;
            hasLinked|=origin.LinkedFull.HasValue;
            if(parts.Count>0) hasFamily=true; else hasLeaf=true;
            if(origin.Plain) hasPlain=true;
            else {hasFormula=true; hasComponentMap=hasComponentMap || parts.Any(c=>c.Formulas.Length!=0);}

            foreach(var id in origin.Ids) if(id<=0 || !donors.Add(id)) return false;
            previous=origin; nonce??=proof.Nonce; epoch??=proof.Epoch;
        }
        return firstSection || hasPartial || hasLinked || (hasFamily ? hasComponentMap || hasFormula && (hasPlain || hasLeaf) : rows.Count>1 && hasFormula);
    }

    private static bool PlainDisplayRoot(CopiedRow r) => r is not SqlCatalogCopiedRow &&
        (string.IsNullOrWhiteSpace(r.Formulas) || r.Formulas.Trim() == "{}") &&
        r.Children?.Any(c=>c.Formulas.Length!=0)!=true;

    internal static bool BatchMoneyBasis(EstimateDocument d) => BatchMoneyBasis(d,null);

    private static bool BatchMoneyBasis(EstimateDocument d,IReadOnlyDictionary<long,string>? ownFirstFormulas) =>
        !d.Locked && !d.MoneyFromStages && d.RoundRows.HasValue && d.Totals.Id == d.ContractId &&
        d.Totals.Kind == "kp" && d.NativePositionOrders is { } native && native.Count == d.Positions &&
        d.NativeSectionOrders is { } systems && systems.Count == d.Systems && d.NativeSectionSources is { } sources &&
        sources.Count == systems.Count && d.Rows.Count(r => r.IsSystem) == d.Systems &&
        d.Rows.Where(r => r.IsSystem).All(r => systems.ContainsKey(r.SystemId) && sources.TryGetValue(r.SystemId,out var stage) && stage is null &&
            (r.ParentSystemId is not int parent || parent != r.SystemId && systems.ContainsKey(parent))) &&
        d.Totals.Positions == d.Positions &&
        d.PositionsInOrder.Count == d.Positions && d.Rows.Where(r => !r.IsSystem).SequenceEqual(d.PositionsInOrder) &&
        d.PositionsInOrder.All(r => !r.IsAreaSummary && native.TryGetValue(r.Id, out var n) &&
            n.SystemId == r.SystemId && n.ParentId == r.ParentPositionId && n.StageSource is null &&
            r.OutOfKp == (n.Outside == true) && (string.IsNullOrWhiteSpace(r.Formulas) || r.Formulas.Trim() == "{}" ||
                ownFirstFormulas is not null && ownFirstFormulas.TryGetValue(r.Id,out var own) && r.Formulas==own));

    private static bool MatchesDisplayRow(EstimateRow r,CopiedRow input,int system,long? parent)
    {
        static decimal? Native(decimal? value) => value.HasValue ? Money.FromDouble((double)value.Value) : null;
        return !r.IsSystem && r.SystemId == system && r.IsSub == parent.HasValue && !r.IsAreaSummary && !r.OutOfKp &&
            r.ParentPositionId == parent && r.Name == input.Name && r.Unit == input.Unit && r.Note == input.Note &&
            r.Basis == "" && r.CostColor == "" && !r.AreaManual.HasValue && r.Formulas == input.Formulas &&
            r.Qty == Money.FromDouble((double)input.Qty) && r.Price == Money.FromDouble((double)input.Price) &&
            r.PurchasePrice == Native(input.PurchasePrice) && r.WorkPrice == Native(input.WorkPrice);
    }

    internal static EstimateDocument? PreviewBatchMoney(EstimateDocument document,int system,
        IReadOnlyList<CopiedRow> roots,IReadOnlyList<EstimateRow> drafts)
    {
        if (system<=0 || !PastedFamilyMoneyBasis(document,roots) || drafts.Count is 0 or > PastedPositions.MaxRows ||
            !PlainDisplayRows(roots) && !DisplayFamilies(roots)) return null;
        try
        {
            int i=0;
            foreach (var (row,parent) in FlattenClipboardFamilies(roots))
            {
                if (i>=drafts.Count || drafts[i].Id>=0 ||
                    !MatchesDisplayRow(drafts[i],row,system,parent is int p ? drafts[p].Id : null)) return null;
                i++;
            }
            if (i!=drafts.Count) return null;
            var result=EstimateEditPreview.TryCreate(document,drafts,[]);
            // The common calculator round-trips drafts to SQL FLOAT. Only publish if
            // these are the same reader values proved against the ordered clipboard.
            if (result is null || result.PositionsInOrder.Count != document.Positions + drafts.Count ||
                result.Statistics != new EstimateStatistics(result.Totals.Materials,result.Totals.Smr,0m)) return null;
            for (int j=0;j<drafts.Count;j++)
            {
                var computed=result.PositionsInOrder[document.Positions+j];
                if (computed.Qty!=drafts[j].Qty || computed.Price!=drafts[j].Price || computed.PurchasePrice!=drafts[j].PurchasePrice || computed.WorkPrice!=drafts[j].WorkPrice) return null;
            }
            return result;
        }
        catch (OverflowException) { return null; }
    }

    internal sealed record BatchHistoryDisplay(long[] Ids, CopiedRow[] Rows, bool FamilyMoneyVerified=false);

    internal static async Task<long> JoinBatchHistoryAsync(Task<long> native,Task<long?> projection)
    {
        await Task.WhenAll(native,projection).ConfigureAwait(false);
        var id=await native.ConfigureAwait(false);
        if (await projection.ConfigureAwait(false) is long first && first!=id)
            throw new SqlWriteDependencyException("Квитанция вставки не соответствует журналу. Обновите смету.");
        return id;
    }

    internal BatchHistoryDisplay? DisplayPlainBatchHistory(EstimateDocument document, Original shown, Guid session,
        SqlWriteExecutionResult result, long? resolvedFirstId)
    {
        if (DisplayBatchSection is not int system || !SameOwner(shown, original) || document.Locked ||
            document.ContractId != original.Identity.ContractId ||
            document.Rows.Count(r => r.IsSystem && r.SystemId == system) != 1 ||
            !SqlWriteReceipt.IsConfirmed(session, Intent, result) || result.Receipt?.GeneratedIdentity is not { } payload)
            return null;
        var entries = batch!;
        var rows = entries.Where(r => r.ParentOrdinal is null).Select(r => r.Row).ToArray();
        if (entries.Length == rows.Length)
        {
            if (!PlainDisplayRows(rows)) return null;
        }
        // Recreate the writer's exact flat ordinals from the frozen grouped roots.
        // Neither shared names/catalog IDs nor a count of children proves a parent.
        else if (!DisplayFamilies(rows) ||
            !FlattenClipboardFamilies(rows).SequenceEqual(entries.Select(e => (e.Row,e.ParentOrdinal))))
            return null;
        try
        {
            var ids = DecodeClipboardBatchIdentity(payload, new(Intent)).Ids;
            bool verifiedMoney=IsClipboardFamily || rows[0] is FirstFormulaCopy;
            if(verifiedMoney && !PastedFamilyMoneyBasis(document,rows,RemovesRoot ? null : ids)) return null;
            // A null native result permits preparation only. The caller must join the SQL journal
            // and compare this protected first ID before publishing or admitting the inverse.
            if (resolvedFirstId.HasValue && ids[0] != resolvedFirstId.Value) return null;
            var live = SqlPositionOrderOriginal.FromDisplayed(shown.Identity, document, system, minEntries: 0);
            if (live.SystemStageSource is not null || live.SystemParent != shown.ParentSystemId ||
                !live.Entries.SequenceEqual(Members(shown)) ||
                !document.Rows.Any(r => r.IsSystem && r.SystemId == system && r.Name == shown.Name)) return null;
            var idSet = ids.ToHashSet();
            // The generic delete projection includes children; incoming edges outside the
            // operation must not disappear. Redo also needs their absence, not just free IDs.
            if (clipboardSources?.Any(s => s.Family.Any(r => idSet.Contains(r.Id))) == true ||
                document.Rows.Any(r => !r.IsSystem && r.ParentPositionId is int parent && idSet.Contains(parent) && !idSet.Contains(r.Id)) ||
                document.NativePositionOrders!.Any(n => n.Value.ParentId is int p && idSet.Contains(p) && !idSet.Contains(n.Key) ||
                    n.Value.StageSource is long link && idSet.Contains(link))) return null;
            if (RemovesRoot)
                return SameOriginal(shown, original) && ids.All(id => !document.NativePositionOrders!.ContainsKey((int)id)) &&
                    !document.Rows.Any(r => !r.IsSystem && idSet.Contains(r.Id)) ? new(ids, rows) : null;
            if (!Members(shown).SequenceEqual(InsertedMembers(ids))) return null;
            var displayed = document.Rows.Where(r => !r.IsSystem && idSet.Contains(r.Id)).ToArray();
            if (displayed.Length != ids.Length) return null;
            for (int i=0; i<ids.Length; i++)
                if (displayed[i].Id!=ids[i] || !MatchesDisplayRow(displayed[i],entries[i].Row,system,ExpectedClipboardParent(ids,i)))
                    return null;
            return new(ids, rows,FamilyMoneyVerified:verifiedMoney);
        }
        catch (InvalidDataException) { return null; }
        catch (SqlWriteDependencyException) { return null; }
        catch (OverflowException) { return null; }
    }

    internal static bool SupportsClipboardBatch(Original section,IReadOnlyList<CopiedRow> rows,long anchor) =>
        rows.Count>=2 && rows.Count<=SqlPositionOrderOriginal.MaxPositions-Members(section).Count &&
        !NeedsNativeFamilyProof(rows) && rows.All(row=>row.Children is not {Count:>0}) && SqlServerDatabase.ValidateCopiedRows(rows) is null &&
        SupportsClipboardRoot(section,rows[0],anchor);

    internal static SqlRootPositionInsertCommand CreateOwnedClipboardBatch(string nonce,Original section,
        IReadOnlyList<CopiedRow> rows,IReadOnlyList<long> catalog,long anchor,Guid operation,Guid owner)
    {
        if (!Guid.TryParseExact(nonce,"N",out _) || rows.Count!=catalog.Count || catalog.Any(id=>id<=0) ||
            !SupportsClipboardBatch(section,rows,anchor))
            throw new SqlWriteDependencyException("Изменились состав строк, раздел или справочник. Вставка отменена.");
        return new(nonce,section with { Members=Array.AsReadOnly(Members(section).ToArray()) },operation,owner,
            afterId:anchor,batch:rows.Select((r,i)=>new ClipboardRoot(r with {Children=null},catalog[i])).ToArray());
    }

    private bool IsClipboardFamily => batch is not null && batch.Any(r=>r.ParentOrdinal.HasValue);

    internal static bool SupportsClipboardFamilyTarget(Original section,CopiedRow row,long anchor) =>
        SupportsClipboardFamiliesTarget(section,[row],anchor);

    internal static bool SupportsClipboardFamiliesTarget(Original section,IReadOnlyList<CopiedRow> rows,long anchor) =>
        !NeedsNativeFamilyProof(rows) && rows.Any(r=>r.Children is {Count:>0}) && ClipboardGraphTarget(section,rows,anchor);

    internal static bool SupportsPastedClipboardFamilies(string nonce,Original section,IReadOnlyList<CopiedRow> rows,long anchor) =>
        !rows.Any(r=>r is FirstFormulaCopy) ? SupportsClipboardFamiliesTarget(section,rows,anchor) :
        ProvenComponentFormulaFamilies(rows,nonce,section.Identity.ProtocolEpoch) &&
        ClipboardGraphTarget(section,rows,anchor);

    private static bool ClipboardGraphTarget(Original section,IReadOnlyList<CopiedRow> rows,long anchor) =>
        SqlServerDatabase.ValidateCopiedRows(rows) is null &&
        rows.Sum(r=>1+(r.Children?.Count??0))<=SqlPositionOrderOriginal.MaxPositions-Members(section).Count &&
        SupportsClipboardRoot(section,rows[0] with {Children=null},anchor);

    private static bool MatchesFormulaDonor(SourceFamily origin,Original section,SqlSectionOrderOriginal.Entry root,
        SqlSectionOrderOriginal.Entry[] exact,int end,int imageEnd) =>
        origin.PartialParent==0 && !origin.LinkedFull.HasValue && origin.Contract==section.Identity.ContractId && origin.System==section.SystemId && origin.Ids[0]==root.Id &&
        root.Order<=int.MaxValue-1-exact.Length && (end<0 || root.Order>=end && root.Order-end==origin.At-imageEnd) &&
        exact.Select(m=>m.Id).SequenceEqual(origin.Ids.Skip(1).Select(id=>(long)id)) &&
        !exact.Where((m,i)=>m.Order!=root.Order+i+1).Any();

    internal static bool SupportsClipboardDuplicateFamilies(Original section,IReadOnlyList<CopiedRow> rows,
        IReadOnlyList<int> sourceRoots,long anchor,ILookup<int,int>? displayedChildren=null)
    {
        bool formula=rows.Any(r=>r is FirstFormulaCopy);
        if(sourceRoots.Count<2 || sourceRoots.Count!=rows.Count || anchor!=sourceRoots[^1] ||
            !(formula ? rows[0] is FirstFormulaCopy f && SupportsPastedClipboardFamilies(f.Nonce,section,rows,anchor) :
                SupportsClipboardFamiliesTarget(section,rows,anchor))) return false;
        var native=Members(section).ToDictionary(m=>m.Id);
        var children=Members(section).ToLookup(m=>m.ParentId);
        int previous=-1,end=-1,imageEnd=-1;
        for(var i=0;i<sourceRoots.Count;i++)
        {
            var id=sourceRoots[i];
            if(!native.TryGetValue(id,out var root) || root.ParentId is not null || root.Outside!=false || root.Order<=previous)
                return false;
            previous=root.Order;
            var exact=children[id].OrderBy(m=>m.Order).ToArray();
            if(formula)
            {
                var origin=((FirstFormulaCopy)rows[i]).Origin!;
                if(!MatchesFormulaDonor(origin,section,root,exact,end,imageEnd)) return false;
                end=root.Order+1+exact.Length; imageEnd=origin.At+origin.Ids.Length;
            }
            if(exact.Length!=(rows[i].Children?.Count??0) || exact.Any(m=>m.Outside!=false || m.StageSource is not null) ||
                displayedChildren is not null && !exact.Select(m=>m.Id).SequenceEqual(displayedChildren[id].Select(x=>(long)x))) return false;
        }
        return true;
    }

    internal static bool SupportsClipboardFamily(Original section,CopiedRow row,long anchor,IReadOnlyList<int>? displayedChildren=null)
    {
        if(row is not FirstFormulaCopy && !SupportsClipboardFamilyTarget(section,row,anchor)) return false;
        var native=Members(section).Where(m=>m.ParentId==anchor).OrderBy(m=>m.Order).ToArray();
        if(row is FirstFormulaCopy f)
        {
            if(f.Origin is not { } origin || origin.Contract!=section.Identity.ContractId || origin.System!=section.SystemId ||
                origin.Ids[0]!=anchor || !SupportsPastedClipboardFamilies(f.Nonce,section,[f],anchor) ||
                !native.Select(m=>m.Id).SequenceEqual(origin.Ids.Skip(1).Select(id=>(long)id))) return false;
            var at=Members(section).Single(m=>m.Id==anchor).Order;
            if(native.Where((m,i)=>m.Order!=at+1+i).Any()) return false;
        }
        return native.Length==row.Children!.Count && native.All(m=>m.StageSource is null && m.Outside==false) &&
            (displayedChildren is null || native.Select(m=>m.Id).SequenceEqual(displayedChildren.Select(id=>(long)id)));
    }

    private static IEnumerable<(CopiedRow Row,int? Parent)> FlattenClipboardFamilies(IReadOnlyList<CopiedRow> rows)
    {
        var next=0;
        foreach(var root in rows)
        {
            int parent=next++;
            yield return (root,null);
            foreach(var child in root.Children??[])
            {
                next++;
                yield return (root is FirstFormulaCopy && child.Formulas.Length!=0 ? new FirstChildFormulaCopy(child) :
                    new CopiedRow(child.Name,child.Unit,child.Qty,0m,null,child.Note,"",null),parent);
            }
        }
    }

    internal static CopiedRow[] FlattenClipboardFamily(CopiedRow row) => FlattenClipboardFamilies([row]).Select(r=>r.Row).ToArray();
    internal static CopiedRow[] FlattenClipboardGraph(IReadOnlyList<CopiedRow> rows) =>
        FlattenClipboardFamilies(rows).Select(r=>r.Row).ToArray();

    internal static SqlRootPositionInsertCommand CreateOwnedClipboardFamily(string nonce,Original section,CopiedRow row,
        IReadOnlyList<long> catalog,long anchor,Guid operation,Guid owner)
    {
        if(!SupportsClipboardFamily(section,row,anchor))
            throw new SqlWriteDependencyException("Изменился исходный состав комплектующих. Копирование отменено.");
        if(row is FirstFormulaCopy)
        {
            // Ctrl+D binds the live source, unlike immutable Ctrl+V. Target membership
            // already protects the section; use the established native donor declarations.
            return CreateLiveFormulaFamilies(nonce,section,[row],[(int)anchor],catalog,anchor,operation,owner);
        }
        return CreateOwnedPastedClipboardFamily(nonce,section,row,catalog,anchor,operation,owner);
    }

    internal static SqlRootPositionInsertCommand CreateOwnedClipboardDuplicateFamilies(string nonce,Original section,
        IReadOnlyList<CopiedRow> rows,IReadOnlyList<int> sourceRoots,IReadOnlyList<long> catalog,long anchor,Guid operation,Guid owner)
    {
        if(!SupportsClipboardDuplicateFamilies(section,rows,sourceRoots,anchor))
            throw new SqlWriteDependencyException("Не подтверждён полный состав выбранных позиций. Копирование отменено.");
        return rows[0] is FirstFormulaCopy ? CreateLiveFormulaFamilies(nonce,section,rows,sourceRoots,catalog,anchor,operation,owner) :
            CreateOwnedClipboardGraph(nonce,section,rows,catalog,anchor,operation,owner);
    }

    private static SqlRootPositionInsertCommand CreateLiveFormulaFamilies(string nonce,Original section,IReadOnlyList<CopiedRow> rows,
        IReadOnlyList<int> sourceRoots,IReadOnlyList<long> catalog,long anchor,Guid operation,Guid owner)
    {
        var roots=sourceRoots.Select((id,i)=>((long)id,i)).ToArray();
        var ids=sourceRoots.Select(id=>(long)id).ToHashSet();
        var members=Members(section).Where(m=>ids.Contains(m.Id) || m.ParentId is long p && ids.Contains(p)).OrderBy(m=>m.Order).ToArray();
        return CreateOwnedClipboardGraph(nonce,section,rows,catalog,anchor,operation,owner,
            [new(section with {Members=null},roots,members)],pasted:true);
    }

    // Paste checks the completed Ctrl+C snapshot at the app's clipboard
    // boundary. The destination anchor need not have the same children.
    internal static SqlRootPositionInsertCommand CreateOwnedPastedClipboardFamily(string nonce,Original section,CopiedRow row,
        IReadOnlyList<long> catalog,long anchor,Guid operation,Guid owner) =>
        CreateOwnedPastedClipboardFamilies(nonce,section,[row],catalog,anchor,operation,owner);

    internal static SqlRootPositionInsertCommand CreateOwnedPastedClipboardFamilies(string nonce,Original section,
        IReadOnlyList<CopiedRow> roots,IReadOnlyList<long> catalog,long anchor,Guid operation,Guid owner) =>
        CreateOwnedClipboardGraph(nonce,section,roots,catalog,anchor,operation,owner,pasted:true);

    private static SqlRootPositionInsertCommand CreateOwnedClipboardGraph(string nonce,Original section,IReadOnlyList<CopiedRow> roots,
        IReadOnlyList<long> catalog,long anchor,Guid operation,Guid owner,ClipboardSource[]? clipboardSources=null,bool pasted=false)
    {
        if (!Guid.TryParseExact(nonce,"N",out _) || !(pasted ? SupportsPastedClipboardFamilies(nonce,section,roots,anchor) : SupportsClipboardFamiliesTarget(section,roots,anchor)) ||
            catalog.Count!=roots.Sum(r=>1+(r.Children?.Count??0)) || catalog.Any(id=>id<=0))
            throw new SqlWriteDependencyException("Раздел или справочник не позволяют вставить все комплектующие.");
        // The DML receives the original grouped shape; protected identity and
        // native proof use its exact flattened parent and child ordinals.
        return new(nonce,section with {Members=Array.AsReadOnly(Members(section).ToArray())},operation,owner,
            afterId:anchor,batch:FreezeClipboardGraph(roots,catalog),clipboardSources:clipboardSources);
    }

    private static ClipboardRoot[] FreezeClipboardGraph(IReadOnlyList<CopiedRow> roots,IReadOnlyList<long> catalog)
    {
        var frozen=roots.Select(row=>row with {Children=row.Children is { } parts?Array.AsReadOnly(parts.ToArray()):null}).ToArray();
        return FlattenClipboardFamilies(frozen).Select((r,i)=>new ClipboardRoot(r.Row,catalog[i],r.Parent)).ToArray();
    }

    private long? ExpectedClipboardParent(IReadOnlyList<long> ids,int ordinal,int first=0) =>
        batch?[first+ordinal].ParentOrdinal is int parent ? ids[parent-first] : parentPositionId;

    internal static Task<long[]> CaptureClipboardBatchCatalogAsync(string cs,string nonce,IReadOnlyList<CopiedRow> rows,SqlWriteFeedCursor shown,bool allowMissing=false) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:shown);
            if(!checkpoint.Cursor.IsCompletedContinuationOf(shown) || !checkpoint.EnabledKinds.Contains(FixtureKind))
                throw new SqlWriteDependencyException("Допуск вставки или снимок КП изменился.");
            var result=ReadBatchCatalog(conn,tx,rows,false,ct,allowMissing);
            if(result.Contains(0)) _=ExcelCatalogKeySeek(conn,tx);
            return result;
        },CancellationToken.None);

    private static long[] ReadBatchCatalog(SqlConnection conn,SqlTransaction tx,IReadOnlyList<CopiedRow> rows,bool pin,CancellationToken ct,bool allowMissing=false,string? pinnedKeySeek=null)
    {
        var hint=pin ? allowMissing ? pinnedKeySeek??ExcelCatalogKeySeek(conn,tx) : "WITH(UPDLOCK,HOLDLOCK) " : "";
        var ids=new long[rows.Count];
        for(var offset=0;offset<ids.Length;offset+=ParameterChunk)
        {
            using var cmd=new SqlCommand { Connection=conn,Transaction=tx };
            var count=Math.Min(ParameterChunk,ids.Length-offset);
            var tuples=new string[count];
            for(var i=0;i<count;i++)
            {
                var row=rows[offset+i]; var n=i.ToString(CultureInfo.InvariantCulture);
                cmd.Parameters.Add("@k"+n,SqlDbType.NVarChar,600).Value=SqlCatalogCopiedRow.KeyOf(row);
                tuples[i]="("+n+",@k"+n+")";
            }
            cmd.CommandText="SELECT e.i, c.id FROM (VALUES "+string.Join(",",tuples)+") e(i,k) "+
                (allowMissing?"LEFT JOIN ":"JOIN ")+"dbo.catalog_items c "+hint+"ON c.[key]=e.k ORDER BY e.i";
            using var cancel=SqlReadCancellation.Register(cmd,ct);
            using var reader=SqlReadCancellation.ExecuteReader(cmd,ct);
            for(var i=0;i<count;i++)
            {
                if(!reader.Read() || SqlInteger.ReadInt32(reader,0)!=i)
                    throw new SqlWriteDependencyException("Позиции в справочнике отсутствуют или неоднозначны. Ничего не вставлено.");
                if(reader.IsDBNull(1) && allowMissing) continue;
                if((ids[offset+i]=SqlInteger.ReadInt64(reader,1))<=0)
                    throw new SqlWriteDependencyException("Неверная запись справочника. Ничего не вставлено.");
            }
            if(reader.Read() || reader.NextResult()) throw new SqlWriteDependencyException("Неоднозначная номенклатура.");
        }
        return ids;
    }

    private SqlWriteReceipt ApplyClipboardBatch(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        long[] ids;
        long[]? catalog;
        var removing=reverse is {Delete:true};
        var createsCatalog=AddsExcelCatalogKeys && reverse is null;
        if(removing)
        {
            (ids,catalog)=ReadBatchCreated(conn,tx,reverse!.ConfirmedIdentity,null,true,default);
            if(ids[0]!=reverse.PositionId) throw new SqlWriteDependencyException("Изменился исходный пакет отмены.");
            SqlKpCopyUndoSql.RequireSemanticDeletionEdges(conn,tx,original.Identity.ContractId,ids,[],
                allowOwnedAreaOrigins:false,requireSchema:true,token:default);
            ChangeBatchRows(conn,tx,intent,ids,remove:true);
            ApplyExactOrders(conn,tx,intent);
        }
        else
        {
            if(!SameOriginal(Read(conn,tx,original.Identity.ContractId,original.SystemId,false),original))
                throw new SqlWriteDependencyException("Порядок раздела изменился.");
            var expectedCatalog=batch!.Select(c=>c.CatalogId).ToArray();
            if(reverse is { } redo)
            {
                var old=ReadBatchRemoved(conn,tx,redo.ConfirmedIdentity,default);
                if(old.Ids[0]!=redo.PositionId)
                    throw new SqlWriteDependencyException("Исходный пакет повтора изменился.");
                // Legacy Ctrl+Z removes positions, not shared catalog entries.
                // Reuse only the exact retained registrations on redo.
                if(old.Catalog is not null) expectedCatalog=old.Catalog;
            }
            RequireClipboardSourceFamilies(conn,tx);
            RequireCatalogBatchPicks(conn,tx,null);
            var rows=batch!.Select(c=>c.Row).ToArray();
            var seek=AddsExcelCatalogKeys?ExcelCatalogKeySeek(conn,tx):null;
            if(!ReadBatchCatalog(conn,tx,rows,true,default,AddsExcelCatalogKeys,pinnedKeySeek:seek).SequenceEqual(expectedCatalog))
                throw new SqlWriteDependencyException("Связь со справочником изменилась. Вставка отменена.");
            ApplyExactOrders(conn,tx,intent);
            catalog=AddsExcelCatalogKeys?new long[rows.Length]:null;
            ids=SqlServerDatabase.InsertCopiedRootsInScopedTransaction(conn,tx,original.Identity.ContractId,original.SystemId,
                insertionOrder,batch!.Where(r=>r.ParentOrdinal is null).Select(r=>r.Row).ToArray(),catalog,createsCatalog,seek).ToArray();
            if(catalog is not null && !createsCatalog && !catalog.SequenceEqual(expectedCatalog))
                throw new SqlWriteDependencyException("Идентификаторы справочника изменились при повторе.");
            ChangeBatchRows(conn,tx,intent,ids,remove:false);
        }
        var receipt=ExactReceipt(intent,EncodeClipboardBatchIdentity(intent,ids,catalog));
        SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        var identity=new SqlWriteGeneratedIds.RequestIdentity(intent);
        var actual=removing?ReadBatchRemoved(conn,tx,identity,default):
            ReadBatchCreated(conn,tx,identity,receipt.GeneratedIdentity,false,default);
        if(!actual.Ids.SequenceEqual(ids) || catalog is not null &&
            (actual.Catalog is null || !actual.Catalog.SequenceEqual(catalog)))
            throw new InvalidDataException("Состав записанного пакета изменился.");
        if(removing) SqlKpCopyUndoSql.RequireSemanticDeletionEdges(conn,tx,original.Identity.ContractId,ids,[],
            allowOwnedAreaOrigins:false,requireSchema:true,token:default);
        if(createsCatalog) VerifyNewExcelCatalogRows(conn,tx,catalog!);
        if(!removing) RequireCatalogBatchPicks(conn,tx,ids);
        // The copy's triggers must not have changed its live Ctrl+D donor either.
        if(clipboardSources?.Any(s=>s.Section.SystemId==original.SystemId)==true)
            RequireClipboardSourceFamilies(conn,tx);
        return receipt;
    }

    private static readonly string[] CopyFields=["order","copyCatalog","copyKey","copyQty","copyPrice","copyPurchase",
        "copyWork","copyName","copyUnit","copyNote","copyFormulas"];
    private static readonly string BatchPositionMatchesSql=System.Text.RegularExpressions.Regex.Replace(
        ClipboardPositionMatchesSql,@"@(\w+)",m=>"e.["+m.Groups[1].Value+"]");

    private static readonly string[] FamilyCopyFields=[..CopyFields,"expectedParent"];
    private static readonly string FamilyPositionMatchesSql=BatchPositionMatchesSql
        .Replace("p.parent_id IS NULL AND p.stage_src", "(p.parent_id=e.[expectedParent] OR (p.parent_id IS NULL AND e.[expectedParent] IS NULL)) AND p.stage_src",StringComparison.Ordinal)
        // The exact tree read below checks the only admitted parent-child edges;
        // it also rejects incoming children from other sections. Stage links
        // and non-tree dependents remain independent refusals for every row.
        .Replace("linked.parent_id=p.id OR linked.stage_src=p.id","linked.stage_src=p.id",StringComparison.Ordinal);

    private (long[] Ids,long[]? Catalog) ReadClipboardBatchIdentity(SqlConnection conn,SqlTransaction tx,
        SqlWriteGeneratedIds.RequestIdentity source,byte[]? emitted,CancellationToken ct)
    {
        var payload=SqlWriteGeneratedIds.ReadPayload(conn,tx,source,ClipboardBatchPayloadBytes,ct)
            ?? throw new InvalidDataException("Нет защищённой квитанции пакета.");
        if(emitted is not null && !payload.AsSpan().SequenceEqual(emitted))
            throw new InvalidDataException("Квитанции пакета не совпадают.");
        return DecodeClipboardBatchIdentity(payload,source);
    }

    private SqlCommand BatchCommand(SqlConnection conn,SqlTransaction tx,Guid op,long? targetSystem=null)
    {
        var cmd=new SqlCommand {Connection=conn,Transaction=tx};
        cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=original.Identity.ObjectId;
        cmd.Parameters.Add("@contract",SqlDbType.BigInt).Value=original.Identity.ContractId;
        cmd.Parameters.Add("@system",SqlDbType.BigInt).Value=targetSystem??original.SystemId;
        cmd.Parameters.Add("@marker",SqlDbType.NVarChar,64).Value=SqlActLifecycleCommand.CreationMarker(op);
        return cmd;
    }

    private const string MarkerRows=" FROM dbo.change_log l WHERE l.contract_id=@contract AND l.object_id=@object "+
        "AND l.entity=N'position' AND l.action=@action AND RIGHT(l.details,LEN(@marker)) COLLATE Latin1_General_100_BIN2=@marker";
    private void RequireBatchMarkers(SqlConnection conn,SqlTransaction tx,Guid operation,bool removing,long[] ids,CancellationToken ct)
    {
        using var cmd=BatchCommand(conn,tx,operation);
        cmd.Parameters.Add("@action",SqlDbType.NVarChar,12).Value=removing?"delete":"create";
        cmd.Parameters.Add("@lim",SqlDbType.Int).Value=ids.Length+1;
        cmd.CommandText="SELECT TOP(@lim) l.entity_id"+MarkerRows+" ORDER BY l.entity_id";
        using var cancel=SqlReadCancellation.Register(cmd,ct);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,ct);
        foreach(var id in ids.Order())
            if(!reader.Read() || SqlInteger.ReadInt64(reader,0)!=id)
                throw new SqlWriteDependencyException("Состав записей журнала не совпал с пакетом.");
        if(reader.Read() || reader.NextResult()) throw new SqlWriteDependencyException("Лишняя запись журнала пакета.");
    }

    private (long[] Ids,long[]? Catalog) ReadBatchCreated(SqlConnection conn,SqlTransaction tx,
        SqlWriteGeneratedIds.RequestIdentity source,byte[]? emitted,bool pin,CancellationToken ct)
    {
        var (ids,catalog)=ReadClipboardBatchIdentity(conn,tx,source,emitted,ct);
        RequireRetainedExcelCatalog(conn,tx,catalog,pin,ct);
        RequireBatchMarkers(conn,tx,source.OperationId,false,ids,ct);
        RequireBatchRowValues(conn,tx,source.OperationId,ids,catalog,pin,ct);
        RequireInsertedTree(conn,tx,ids,ct);
        return (ids,catalog);
    }

    // One exact native predicate for receipt-owned copies and the limited live Ctrl+D
    // donor. Only created rows require this operation's creation journal markers.
    private void RequireBatchRowValues(SqlConnection conn,SqlTransaction tx,Guid operation,long[] ids,long[]? catalog,
        bool pin,CancellationToken ct,SqlSectionOrderOriginal.Entry[]? donors=null,int first=0,long? donorSystem=null,int? sectionOrder=null,long? sectionParent=null,int? parentOrder=null)
    {
        var family=IsClipboardFamily;
        var fields=family?FamilyCopyFields:CopyFields;
        for(var offset=0;offset<ids.Length;offset+=ParameterChunk)
        {
            using var cmd=BatchCommand(conn,tx,operation,donorSystem);
            if(sectionOrder.HasValue)
            {
                cmd.Parameters.Add("@sectionOrder",SqlDbType.Int).Value=sectionOrder.Value;
                if(sectionParent.HasValue) cmd.Parameters.Add("@sectionParent",SqlDbType.BigInt).Value=sectionParent.Value;
                if(parentOrder.HasValue) cmd.Parameters.Add("@parentOrder",SqlDbType.Int).Value=parentOrder.Value;
            }
            cmd.Parameters.Add("@action",SqlDbType.NVarChar,12).Value="create";
            var size=Math.Min(ParameterChunk,ids.Length-offset);
            var tuples=new string[size];
            for(var j=0;j<size;j++)
            {
                int i=offset+j; var suffix=j.ToString(CultureInfo.InvariantCulture);
                using var row=new SqlCommand();
                row.Parameters.Add("@order",SqlDbType.Int).Value=donors?[i].Order??(insertionOrder+i);
                BindClipboardRoot(row,catalog is null?batch![first+i]:batch![first+i] with { CatalogId=catalog[i] });
                if(family)
                    row.Parameters.Add("@expectedParent",SqlDbType.BigInt).Value=(object?)ExpectedClipboardParent(ids,i,first)??DBNull.Value;
                cmd.Parameters.Add("@id"+suffix,SqlDbType.BigInt).Value=ids[i];
                foreach(SqlParameter input in row.Parameters)
                {
                    var p=(SqlParameter)((ICloneable)input).Clone();
                    p.ParameterName+=suffix; cmd.Parameters.Add(p);
                }
                tuples[j]="(@id"+suffix+","+string.Join(",",fields.Select(f=>"@"+f+suffix))+")";
            }
            cmd.CommandText="WITH expected AS (SELECT * FROM (VALUES "+string.Join(",",tuples)+") x(id,"+
                string.Join(",",fields.Select(f=>"["+f+"]"))+"))"+
                (donors is not null ? "" : ", marks AS (SELECT l.id,l.entity_id"+MarkerRows+")")+
                " SELECT COUNT_BIG(*) FROM expected e JOIN dbo.positions p "+(pin?"WITH(UPDLOCK,HOLDLOCK) ":"")+
                "ON p.id=e.id AND p.system_id=@system "+(donors is not null ? "" : "JOIN marks m ON m.entity_id=p.id ")+
                "WHERE "+(family?FamilyPositionMatchesSql:BatchPositionMatchesSql)+
                (sectionOrder.HasValue ? " AND EXISTS(SELECT 1 FROM dbo.systems s WITH(UPDLOCK,HOLDLOCK) WHERE s.id=@system AND s.contract_id=@contract AND s.stage_sys_src IS NULL AND s.[order]=@sectionOrder AND "+
                    (sectionParent.HasValue ? "s.parent_id=@sectionParent AND EXISTS(SELECT 1 FROM dbo.systems root WITH(HOLDLOCK) WHERE root.id=@sectionParent AND root.contract_id=@contract AND root.parent_id IS NULL AND root.stage_sys_src IS NULL"+
                        (parentOrder.HasValue ? " AND root.[order]=@parentOrder)" : ")") : "s.parent_id IS NULL")+")" : "")+
                (donors is not null ? "" : " AND NOT EXISTS(SELECT 1 FROM dbo.change_log peer WHERE peer.entity=N'position' AND peer.entity_id=p.id AND peer.id>m.id)");
            using var cancel=SqlReadCancellation.Register(cmd,ct);
            if(SqlInteger.RequireInt64(SqlReadCancellation.Scalar(cmd,ct))!=size) throw new SqlWriteDependencyException("Скопированные строки были изменены.");
        }
    }

    private const string NoReferences="""
        NOT EXISTS(SELECT 1 FROM dbo.positions q WITH(UPDLOCK,HOLDLOCK) WHERE q.parent_id=e.id OR q.stage_src=e.id)
        AND NOT EXISTS(SELECT 1 FROM dbo.act_lines q WITH(UPDLOCK,HOLDLOCK) WHERE q.position_id=e.id)
        AND NOT EXISTS(SELECT 1 FROM dbo.procurement q WITH(UPDLOCK,HOLDLOCK) WHERE q.position_id=e.id)
        AND NOT EXISTS(SELECT 1 FROM dbo.movements q WITH(UPDLOCK,HOLDLOCK) WHERE q.position_id=e.id)
        AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines q WITH(UPDLOCK,HOLDLOCK) WHERE q.position_id=e.id)
        """;
    private static string BatchIdTable(SqlCommand cmd,long[] group)
    {
        var names=new List<string>(group.Length);
        for(var i=0;i<group.Length;i++)
        {
            var p="@i"+i.ToString(CultureInfo.InvariantCulture); cmd.Parameters.Add(p,SqlDbType.BigInt).Value=group[i]; names.Add("("+p+")");
        }
        return "(VALUES "+string.Join(",",names)+") e(id)";
    }

    private void ChangeBatchRows(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent,long[] ids,bool remove,long? targetSystem=null)
    {
        if(remove && IsClipboardFamily)
        {
            // One statement owns the complete family; giving an external row
            // the same parent never entitles this operation to delete it.
            // A parameterized CREATE executes in sp_executesql scope and the
            // local table disappears before SqlBulkCopy. Keep creation on the
            // same connection/transaction, but without BatchCommand parameters.
            using(var stage=new SqlCommand("CREATE TABLE #gmc_owned_clipboard_undo (id bigint PRIMARY KEY,parent_id bigint NULL);",conn,tx))
                stage.ExecuteNonQuery();
            using var cmd=BatchCommand(conn,tx,intent.OperationId,targetSystem);
            cmd.Parameters.Add("@n",SqlDbType.Int).Value=ids.Length;
            using var map=new DataTable();
            map.Columns.Add("id",typeof(long));
            map.Columns.Add("parent_id",typeof(long));
            for(var i=0;i<ids.Length;i++) map.Rows.Add(ids[i],(object?)ExpectedClipboardParent(ids,i)??DBNull.Value);
            using(var bulk=new SqlBulkCopy(conn,SqlBulkCopyOptions.Default,tx))
            {
                bulk.DestinationTableName="#gmc_owned_clipboard_undo";
                bulk.WriteToServer(map);
            }
            var noForeign=NoReferences.Replace("q.parent_id=e.id OR",
                "(q.parent_id=e.id AND NOT EXISTS(SELECT 1 FROM own k WHERE k.id=q.id AND k.parent_id=e.id)) OR",
                StringComparison.Ordinal);
            cmd.CommandText=";WITH own AS (SELECT id,parent_id FROM #gmc_owned_clipboard_undo) "+
                "DELETE p FROM dbo.positions p JOIN own e ON e.id=p.id WHERE p.system_id=@system "+
                "AND (p.parent_id=e.parent_id OR (p.parent_id IS NULL AND e.parent_id IS NULL)) AND "+
                noForeign+"; IF @@ROWCOUNT<>@n THROW 51007,'Incomplete clipboard family removal',1; "+
                "DROP TABLE #gmc_owned_clipboard_undo;";
            cmd.ExecuteNonQuery();
        }
        else if(remove)
            foreach(var group in ids.Chunk(ParameterChunk))
            {
                using var cmd=BatchCommand(conn,tx,intent.OperationId,targetSystem);
                cmd.Parameters.Add("@n",SqlDbType.Int).Value=group.Length;
                cmd.CommandText="DELETE p FROM dbo.positions p JOIN "+BatchIdTable(cmd,group)+
                    " ON e.id=p.id WHERE p.system_id=@system AND p.parent_id IS NULL AND "+NoReferences+
                    "; IF @@ROWCOUNT<>@n THROW 51007,'Incomplete clipboard group removal',1;";
                cmd.ExecuteNonQuery();
            }
        var marker=SqlActLifecycleCommand.CreationMarker(intent.OperationId);
        SqlServerDatabase.LogPositionChanges(conn,tx,original.Identity.ContractId,original.Identity.ObjectId,
            remove?"delete":"create",ids.Select(id=>(id,marker)));
    }

    private (long[] Ids,long[]? Catalog) ReadBatchRemoved(SqlConnection conn,SqlTransaction tx,
        SqlWriteGeneratedIds.RequestIdentity source,CancellationToken ct,byte[]? emitted=null)
    {
        var (ids,catalog)=ReadClipboardBatchIdentity(conn,tx,source,emitted,ct);
        RequireRetainedExcelCatalog(conn,tx,catalog,false,ct);
        if(!SameOriginal(Read(conn,tx,original.Identity.ContractId,original.SystemId,false,ct),original))
            throw new SqlWriteDependencyException("После отмены изменился состав раздела.");
        RequireBatchMarkers(conn,tx,source.OperationId,true,ids,ct);
        foreach(var group in ids.Chunk(ParameterChunk))
        {
            using var cmd=BatchCommand(conn,tx,source.OperationId);
            // Recovery may use snapshot/read-only authority. The delete rechecks under locks.
            cmd.CommandText="SELECT COUNT_BIG(*) FROM "+BatchIdTable(cmd,group)+" WHERE NOT EXISTS(SELECT 1 FROM dbo.positions p WHERE p.id=e.id) AND "+
                NoReferences.Replace(" WITH(UPDLOCK,HOLDLOCK)","");
            using var cancel=SqlReadCancellation.Register(cmd,ct);
            if(SqlInteger.RequireInt64(SqlReadCancellation.Scalar(cmd,ct))!=group.Length) throw new SqlWriteDependencyException("Не подтверждена отмена пакета.");
        }
        return (ids,catalog);
    }
}
