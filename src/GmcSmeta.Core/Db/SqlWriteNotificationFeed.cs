using System.Data;
using System.Data.SqlTypes;
using GmcSmeta.Core.Isolation;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Version is a completed commit watermark. Partial pages retain a fixed upper commit watermark.</summary>
public sealed class SqlWriteFeedCursor
{
    public Guid ProtocolEpoch { get; }
    public long Version { get; }
    public long TrackingStartVersion { get; }
    public int JournalTableObjectId { get; }
    public bool IsPartial => WindowUpper is not null;
    internal long? WindowUpper { get; }
    internal long AfterVersion { get; }
    internal Guid? AfterOperation { get; }

    // Full snapshots may replace their data after a discontinuity, but must
    // not inherit Undo/receipt evidence from a different journal generation.
    internal bool IsCompletedContinuationOf(SqlWriteFeedCursor? previous) =>
        previous is not null && !previous.IsPartial && !IsPartial &&
        SameGeneration(previous) && Version >= previous.Version;

    // A display loan may reuse exactly the verified complete checkpoint, not
    // a later cursor which is only suitable for a new authoritative read.
    internal bool IsSameCompletedCheckpoint(SqlWriteFeedCursor? previous) =>
        previous is not null && Version == previous.Version && IsCompletedContinuationOf(previous);

    private bool SameGeneration(SqlWriteFeedCursor previous) =>
        ProtocolEpoch == previous.ProtocolEpoch &&
        TrackingStartVersion == previous.TrackingStartVersion &&
        JournalTableObjectId == previous.JournalTableObjectId;

    // A paged feed cannot jump to a new window before completing the frozen
    // one. Same-version operation keys use SQL uniqueidentifier ordering.
    internal bool IsPageContinuationOf(SqlWriteFeedCursor previous)
    {
        if (!SameGeneration(previous)) return false;
        if (!previous.IsPartial)
            return IsPartial ? Version == previous.Version : Version >= previous.Version;
        if (!IsPartial) return Version == previous.WindowUpper;
        return Version == previous.Version && WindowUpper == previous.WindowUpper &&
            IsAfter(previous, AfterVersion, AfterOperation!.Value);
    }

    internal static bool IsAfter(SqlWriteFeedCursor cursor, long version, Guid operation) =>
        IsAfter(cursor.AfterVersion, cursor.AfterOperation, version, operation);

    internal static bool IsAfter(long afterVersion, Guid? afterOperation, long version, Guid operation) =>
        operation != Guid.Empty && (version > afterVersion || (version == afterVersion &&
            afterOperation is Guid previous &&
            new SqlGuid(operation).CompareTo(new SqlGuid(previous)) > 0));

    public SqlWriteFeedCursor(Guid protocolEpoch, long version, long trackingStartVersion, int journalTableObjectId)
        : this(protocolEpoch, version, trackingStartVersion, journalTableObjectId, null, version, null) { }
    internal SqlWriteFeedCursor(Guid epoch, long version, long trackingStartVersion, int tableObjectId, long? upper, long after, Guid? operation)
    {
        // A completed watermark cannot predate the journal generation it identifies.
        if (epoch == Guid.Empty || trackingStartVersion < 0 || version < trackingStartVersion || tableObjectId <= 0)
            throw new ArgumentException("A protocol epoch and a commit version at or after tracking start are required.");
        if (upper is long end)
        {
            if (end <= version || after <= version || after > end || operation is null || operation == Guid.Empty)
                throw new ArgumentException("Invalid partial feed cursor.");
        }
        else if (after != version || operation is not null)
            throw new ArgumentException("Invalid completed feed cursor.");
        ProtocolEpoch = epoch; Version = version; TrackingStartVersion = trackingStartVersion; JournalTableObjectId = tableObjectId;
        WindowUpper = upper; AfterVersion = after; AfterOperation = operation;
    }
}

public sealed record SqlWriteFeedPage
{
    public SqlWriteFeedCursor Cursor { get; }
    public IReadOnlyList<SqlWriteNotification> Notifications { get; }
    public bool MoreInWindow { get; }
    public bool RequiresResync { get; }
    public string? Reason { get; }

    // Every visible change must belong to this editor's confirmed receipts.
    // Unchanged formula witnesses are omitted by SqlWriteNotificationCodec.
    internal bool ProvesCellWrites(SqlWriteFeedCursor basis, IReadOnlyList<SqlWriteReceipt> receipts,
        bool singleMaterialNote = false, IReadOnlyList<SqlTotalsArticle>? articles = null, bool percentHeader = false,
        bool exactFifo = false,IReadOnlySet<SqlWriteTarget>? ownedQtyMaps=null,IReadOnlySet<SqlWriteTarget>? ownedPriceMaps=null,
        IReadOnlyList<SqlWriteReceipt>? ownedMaterialNoteReceipts=null,IReadOnlyList<SqlWriteReceipt>? ownedIdentityTextReceipts=null,
        bool sameRootIdentityPair=false,IReadOnlyList<SqlWriteReceipt>? ownedEstimateColorReceipts=null,
        IReadOnlySet<SqlWriteTarget>? ownedWorkPriceMaps=null,
        IReadOnlyList<(SqlWriteIntent Intent,SqlWriteReceipt Receipt)>? ownedRateFormulaReceipts=null,
        (SqlSchema32NoteCommand Command,SqlWriteReceipt Receipt)? ownedEstimatePalette=null,
        IReadOnlyList<(SqlPurchasePriceKeyCommand Command,SqlWriteReceipt Receipt)>? ownedMaterialGroupReceipts=null,
        (SqlMaterialSupplierCreateCommand.CompanyFirstMaterial Supplier,SqlFinancialGraphCommand.FinancialRootSeries.Reservation Number,
            SqlFinancialGraphCommand Command)? ownedCompanyFirstMaterial=null,
        (SqlEstimateIdentityCommand Command,SqlWriteReceipt Receipt)? ownedIdentityLabelGroup=null,
        (SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)? sameRootWork=null)
    {
        if(sameRootWork is not null && !sameRootIdentityPair)return false;
        if (basis.IsPartial || MoreInWindow || !HasValidContinuationFrom(basis) ||
            receipts.Count == 0 || Notifications.Count != receipts.Count ||
            exactFifo && (HasSilentJournalEntries || receipts.Select((r,i) => Notifications[i].OperationId == r.OperationId &&
                (i==0 || Notifications[i].CommitVersion > Notifications[i-1].CommitVersion)).Any(ok=>!ok))) return false;
        // Only typed root verifiers provide these exact raw-map addresses after
        // proving the entire paired receipt and its native before/postimage.
        // Never allow an arbitrary formula target in the ordinary cell lane.
        bool PairedMaps(IReadOnlySet<SqlWriteTarget>? maps,string scalar)=>maps is null ||
            exactFifo && articles is null && !singleMaterialNote && maps.All(t=>
                t.Entity==SqlWriteEntity.Position && t.Field=="formulas" &&
                receipts.Any(r=>r.Changes.Count==2 && r.Changes.Any(c=>c.Target==t) &&
                    r.Changes.Any(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,t.Id,scalar))));
        if(ownedPriceMaps is not null && (ownedQtyMaps is not null || ownedWorkPriceMaps is not null) ||
            !PairedMaps(ownedQtyMaps,"qty") || !PairedMaps(ownedPriceMaps,"price") ||
            !PairedMaps(ownedWorkPriceMaps,"work_price"))return false;
        // The parent financial-root verifier supplies the actual own paired
        // receipts, not an address-wide permission for another formula write.
        HashSet<SqlWriteReceipt>? rateMaps=null;
        if(ownedRateFormulaReceipts is {Count:>0})
        {
            if(!exactFifo || articles is not null || singleMaterialNote || ownedPriceMaps is not null)return false;
            rateMaps=new();
            foreach(var (intent,receipt) in ownedRateFormulaReceipts)
            {
                if(receipt.GeneratedIdentity is not null || intent.AtomicGroupId is not null ||
                    receipt.OperationId!=intent.OperationId || receipt.ClientSessionId!=intent.ClientSessionId ||
                    receipt.RequestFingerprint!=intent.RequestFingerprint || intent.Changes.Count!=2 ||
                    !rateMaps.Add(receipt) || !receipts.Contains(receipt) || receipt.Changes.Count!=2 ||
                    receipt.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.Position && c.Target.Field=="formulas").ToArray() is not [var map] ||
                    !receipt.Changes.Any(c=>c.Target.Entity==SqlWriteEntity.Position && c.Target.Id==map.Target.Id &&
                        c.Target.Field is "price" or "purchase_price" or "work_price"))return false;
            }
        }
        var costNote = singleMaterialNote && receipts is [{ Changes: [{ Target: { Entity: SqlWriteEntity.Position, Field: "cost_note" } }] }];
        // A mixed material-note slot requires a typed singleton receipt from
        // the exact FIFO, not just a recognized field name in the journal.
        if(sameRootIdentityPair && (ownedIdentityTextReceipts is not {Count:1} || ownedEstimateColorReceipts is not null || ownedEstimatePalette is not null))return false;
        HashSet<SqlWriteReceipt>? typedText=null;
        if(ownedMaterialNoteReceipts is not null || ownedIdentityTextReceipts is not null || ownedEstimateColorReceipts is not null ||
            ownedEstimatePalette is not null || ownedIdentityLabelGroup is not null)
        {
            if(!exactFifo || articles is not null || singleMaterialNote)return false;
            typedText=new();var textRoots=new HashSet<long>();
            bool AddTyped(IReadOnlyList<SqlWriteReceipt>? values,bool identity,string? scalar=null)
            {
                if(values is null)return true;
                if(values.Count==0)return false;
                foreach(var text in values)
                {
                    if((text.GeneratedIdentity is not null)!=identity || text.Changes is not [var delta] ||
                        delta.Target.Entity!=SqlWriteEntity.Position ||
                        (identity?delta.Target.Field is not ("name" or "unit"):delta.Target.Field!=scalar) ||
                        delta.Before.Equals(delta.After) || !typedText!.Add(text) || !receipts.Contains(text) ||
                        !textRoots.Add(delta.Target.Id) && !sameRootIdentityPair)return false;
                }
                return true;
            }
            // Each color grant is the exact typed receipt, never arbitrary
            // journal target names. The bounded palette owns ALL native
            // members, including unchanged colors absent from notifications.
            if(!AddTyped(ownedIdentityTextReceipts,true) || !AddTyped(ownedMaterialNoteReceipts,false,"cost_note") ||
                !AddTyped(ownedEstimateColorReceipts,false,"cost_color"))return false;
            if(ownedIdentityLabelGroup is {} labelGroup)
            {
                // The exact typed atomic command owns the complete cohort,
                // including unchanged members omitted from the notification.
                // This guard is deliberately the one standalone group receipt.
                if(receipts.Count!=1 || !ReferenceEquals(receipts[0],labelGroup.Receipt) ||
                    typedText.Count!=0 || sameRootIdentityPair || ownedEstimatePalette is not null ||
                    labelGroup.Command.Intent.ProtocolEpoch!=basis.ProtocolEpoch ||
                    !labelGroup.Command.MatchesCompanyFinancialGroupLabelReceipt(labelGroup.Receipt,receipts[0].ClientSessionId) ||
                    !typedText.Add(labelGroup.Receipt) || labelGroup.Receipt.Changes.Any(d=>!textRoots.Add(d.Target.Id)))return false;
            }
            if(ownedEstimatePalette is {} palette)
            {
                var command=palette.Command;var receipt=palette.Receipt;var intent=command.Intent;
                if(!command.IsIndependentEstimatePalette || intent.AtomicGroupId is null || intent.ProtocolEpoch!=basis.ProtocolEpoch ||
                    receipt.GeneratedIdentity is not null || receipt.OperationId!=intent.OperationId || receipt.ClientSessionId!=intent.ClientSessionId ||
                    receipt.RequestFingerprint!=intent.RequestFingerprint || !ReferenceEquals(receipts[0],receipt) ||
                    receipts.Any(r=>r.ClientSessionId!=receipt.ClientSessionId) || !typedText.Add(receipt) ||
                    receipt.Changes.Count!=intent.Changes.Count || receipt.Changes.Count is <2 or >SqlNoteWriteBatchAdapter.MaxIndependentPalettePositions ||
                    !receipt.Changes.Any(d=>!d.Before.Equals(d.After)))return false;
                for(int i=0;i<receipt.Changes.Count;i++)
                {
                    var delta=receipt.Changes[i];var requested=intent.Changes[i];
                    if(delta.Target is not {Entity:SqlWriteEntity.Position,Field:"cost_color"} ||
                        delta.Target!=requested.Target || !delta.Before.Equals(requested.Expected) || !delta.After.Equals(requested.Desired) ||
                        !textRoots.Add(delta.Target.Id))return false;
                }
            }
            if(sameRootIdentityPair)
            {
                // A verified, isolated two-receipt pair, never arbitrary
                // same-row text overlap. The caller proves both native
                // postimages and the already confirmed intermediate owner.
                if(receipts.Count!=2 || textRoots.Count!=1)return false;
                var label=ownedIdentityTextReceipts![0];
                if(receipts.Count(r=>ReferenceEquals(r,label))!=1)return false;
                var other=receipts.Single(r=>!ReferenceEquals(r,label));
                bool note=other.GeneratedIdentity is null && other.Changes is [var change] &&
                    change.Target.Entity==SqlWriteEntity.Position && textRoots.Contains(change.Target.Id) &&
                    (change.Target.Field=="note" || change.Target.Field=="cost_note" && typedText.Contains(other)) && !change.Before.Equals(change.After);
                bool numeric=other.GeneratedIdentity is null && other.Changes.Count==2 &&
                    other.Changes.Count(c=>c.Target.Entity==SqlWriteEntity.Position && textRoots.Contains(c.Target.Id) &&
                        c.Target.Field is ("qty" or "price" or "purchase_price"))==1 &&
                    other.Changes.Count(c=>c.Target.Entity==SqlWriteEntity.Position && textRoots.Contains(c.Target.Id) && c.Target.Field=="formulas")==1;
                // WorkCost/WorkSell have no formula delta. Unlike an arbitrary scalar,
                // only the typed, forward, same-session physical reservation can grant the work slot.
                if(sameRootWork is {} work)
                {
                    if(note || numeric || !ReferenceEquals(other,work.Receipt) || other.ClientSessionId!=label.ClientSessionId ||
                        work.Command.OwnSameRootIdentityWork(other,label.ClientSessionId) is not {} value ||
                        !textRoots.Contains(value.Target.Id))return false;
                }
                else if(!note && !numeric)return false;
            }
            else if(receipts.Any(r=>!typedText.Contains(r) && r.Changes.Any(c=>c.Target.Entity==SqlWriteEntity.Position && textRoots.Contains(c.Target.Id))))return false;
        }
        if (articles is not null)
        {
            if (singleMaterialNote || articles.Count != receipts.Count) return false;
            var latest = new Dictionary<SqlTotalsArticle,SqlWriteAppliedChange>();
            long? contract = null;
            for (var i = 0; i < articles.Count; i++)
            {
                var a = articles[i]; var r = receipts[i];
                if (i > 0 && Notifications[i].CommitVersion <= Notifications[i-1].CommitVersion ||
                    (percentHeader ? a is not (SqlTotalsArticle.SmrPercent or SqlTotalsArticle.PnrAmount or SqlTotalsArticle.TransportAmount) :
                        !SqlTotalsArticlePolicy.IsOwnReadbackArticle(a, receipts.Count)) ||
                    r.Changes is not [{ Target: { Entity: SqlWriteEntity.Contract } target } delta] ||
                    latest.TryGetValue(a,out var prior) && (SqlTotalsArticlePolicy.RepeatLink(a) is null ||
                        prior.Target != target || !prior.After.Equals(delta.Before)) ||
                    target.Field != SqlTotalsArticlePolicy.Column(a) || (contract ??= target.Id) != target.Id ||
                    r.ClientSessionId != receipts[0].ClientSessionId || Notifications[i].OperationId != r.OperationId)
                    return false;
                latest[a]=delta;
            }
        }
        // A group writes logical formula keys, not raw-map scalar receipts.
        // Accept their actual changed targets only from the typed atomic
        // command after its complete receipt has matched the original intent.
        HashSet<SqlWriteReceipt>? nativeGroups=null;
        if(ownedMaterialGroupReceipts is not null)
        {
            if(!exactFifo || articles is not null || singleMaterialNote || typedText is not null ||
                ownedPriceMaps is not null || ownedWorkPriceMaps is not null ||
                ownedMaterialGroupReceipts.Count is <1 || ownedMaterialGroupReceipts.Count>receipts.Count)return false;
            nativeGroups=new();var roots=new HashSet<long>();
            foreach(var (group,receipt) in ownedMaterialGroupReceipts)
                if(!group.MatchesCompanyMaterialGroupSparseReceipt(receipt,receipts[0].ClientSessionId) ||
                    !receipts.Contains(receipt) || !nativeGroups.Add(receipt))return false;
            if(!ownedMaterialGroupReceipts.Select(w=>w.Receipt).SequenceEqual(receipts.Where(nativeGroups.Contains)))return false;
            var groups=ownedMaterialGroupReceipts.Select(w=>w.Command).ToArray();
            // Only the exact ordered complete same-field company cohort
            // may repeat members. Every actual receipt remains in the full
            // page order, regardless of tab; no synthetic folded notification.
            if(SqlPurchasePriceKeyCommand.IndependentCompanyMaterialGroupSparseCohorts(groups) is not {} cohorts ||
                groups.Length!=receipts.Count && !groups[0].IsCompanyEstimateMaterialGroup && cohorts.Any(c=>c.Length>1) ||
                cohorts.Any(c=>c[0].PositionIds.Any(id=>!roots.Add(id))))return false;
            // Mixed numeric roots have their independent actual scalar chain
            // proved by the caller. Even the feed must exclude a second
            // writer of any member and all unrelated note/identity receipts.
            foreach(var scalar in receipts.Where(r=>!nativeGroups.Contains(r)))
            {
                if(scalar.ClientSessionId!=receipts[0].ClientSessionId || scalar.GeneratedIdentity is not null ||
                    scalar.Changes.Count is <1 or >2 || scalar.Changes.Any(c=>c.Target.Entity!=SqlWriteEntity.Position ||
                        c.Target.Id!=scalar.Changes[0].Target.Id) || !roots.Add(scalar.Changes[0].Target.Id))return false;
                if(scalar.Changes.Count==1 ? scalar.Changes[0].Target.Field is not ("work_cost" or "work_sell") :
                    scalar.Changes.Count(c=>c.Target.Field=="formulas")!=1 ||
                    scalar.Changes.Count(c=>c.Target.Field is "qty" or "price" or "purchase_price" or "work_price")!=1)return false;
            }
        }
        // A genuine first company supplier belongs to one exact known native
        // creation and one independent following rate, never an arbitrary
        // material_supplier_creation target or any generic mixed slot.
        SqlWriteReceipt? firstSupplier=null;
        if(ownedCompanyFirstMaterial is {} supplier)
        {
            if(!exactFifo || articles is not null || singleMaterialNote || typedText is not null || nativeGroups is not null ||
                ownedQtyMaps is {Count:>0} || ownedPriceMaps is not null || ownedWorkPriceMaps is not null ||
                supplier.Supplier.Prepared.Intent.ProtocolEpoch!=basis.ProtocolEpoch ||
                !supplier.Supplier.MatchesPair(supplier.Number,supplier.Command,receipts))return false;
            firstSupplier=receipts[0];
        }
        bool AcceptedTarget(SqlWriteTarget t,SqlWriteReceipt receipt) => articles is not null
            ? t.Entity == SqlWriteEntity.Contract // one exact distinct field per direct FIFO receipt
            : t.Entity == SqlWriteEntity.Position && (t.Field is "price" or "qty" or "purchase_price" or
              "work_price" or "work_cost" or "work_sell" or "note" || costNote && t.Field == "cost_note" || typedText?.Contains(receipt)==true ||
                nativeGroups?.Contains(receipt)==true ||
                ReferenceEquals(firstSupplier,receipt) && t.Field=="material_supplier_creation" ||
                t.Field=="formulas" && rateMaps?.Contains(receipt)==true ||
                ownedQtyMaps?.Contains(t)==true || ownedPriceMaps?.Contains(t)==true ||
                ownedWorkPriceMaps?.Contains(t)==true && receipt.Changes.Count==2 &&
                    receipt.Changes.Any(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,t.Id,"work_price")));
        var pending = new Dictionary<Guid, SqlWriteReceipt>();
        foreach (var receipt in receipts)
            if (!pending.TryAdd(receipt.OperationId, receipt)) return false;
        foreach (var change in Notifications)
        {
            if (!ContainsNotificationAfter(basis, change) || !pending.Remove(change.OperationId, out var receipt) ||
                change.ClientSessionId != receipt.ClientSessionId || change.RequestFingerprint != receipt.RequestFingerprint ||
                change.Targets.Count == 0 || change.Targets.Any(t => !AcceptedTarget(t,receipt)) ||
                !receipt.Changes.Where(c => !c.Before.Equals(c.After)).Select(c => c.Target).SequenceEqual(change.Targets))
                return false;
        }
        return true;
    }

    // One root and either one article (both orders) or two distinct direct
    // articles at their exact accepted FIFO indices. Reject every intervening peer/fence/no-op.
    internal bool ProvesMixedRootWrites(SqlWriteFeedCursor basis,Guid session,long contractId,long positionId,
        SqlWriteReceipt article,SqlWriteReceipt root,SqlPositionNumericField field,SqlTotalsArticle articleKind,bool articleFirst=true) =>
        ProvesMixedRootWrites(basis,session,contractId,positionId,[(articleKind,article)],root,field,articleFirst ? 1 : 0);

    internal bool ProvesMixedRootWrites(SqlWriteFeedCursor basis,Guid session,long contractId,long positionId,
        IReadOnlyList<(SqlTotalsArticle Kind,SqlWriteReceipt Receipt)> articles,SqlWriteReceipt root,SqlPositionNumericField field,bool articleFirst) =>
        ProvesMixedRootWrites(basis,session,contractId,positionId,articles,root,field,articleFirst ? 1 : 0);

    internal bool ProvesMixedRootWrites(SqlWriteFeedCursor basis,Guid session,long contractId,long positionId,
        IReadOnlyList<(SqlTotalsArticle Kind,SqlWriteReceipt Receipt)> articles,SqlWriteReceipt root,SqlPositionNumericField field,int rootIndex) =>
        ProvesMixedRootWrites(basis,session,contractId,articles,[(positionId,field,root)],rootIndex);

    // Existing contiguous routes use the same explicit slot verifier.
    internal bool ProvesMixedRootWrites(SqlWriteFeedCursor basis,Guid session,long contractId,
        IReadOnlyList<(SqlTotalsArticle Kind,SqlWriteReceipt Receipt)> articles,
        IReadOnlyList<(long Position,SqlPositionNumericField Field,SqlWriteReceipt Receipt)> roots,int rootIndex) =>
        rootIndex>=0 && rootIndex<=articles.Count && roots.Count is (1 or 2) &&
        ProvesMixedRootWrites(basis,session,contractId,articles,roots,Enumerable.Range(rootIndex,roots.Count).ToArray());

    // One bounded mixed series; require the actual FIFO slot of
    // every root, including the case of a header between two roots.
    internal bool ProvesMixedRootWrites(SqlWriteFeedCursor basis,Guid session,long contractId,
        IReadOnlyList<(SqlTotalsArticle Kind,SqlWriteReceipt Receipt)> articles,
        IReadOnlyList<(long Position,SqlPositionNumericField Field,SqlWriteReceipt Receipt)> roots,IReadOnlyList<int> rootSlots)
    {
        if (!SqlTotalsArticlePolicy.FitsMixedRootSeries(roots.Count,articles.Count) ||
            rootSlots.Count!=roots.Count || rootSlots.Any(i=>i<0 || i>=articles.Count+roots.Count) ||
            rootSlots.Count==2 && rootSlots[0]>=rootSlots[1] ||
            session==Guid.Empty || contractId<=0 || basis.IsPartial || MoreInWindow ||
            HasSilentJournalEntries || !HasValidContinuationFrom(basis) || Notifications.Count!=articles.Count+roots.Count) return false;
        var articleSlots=Enumerable.Range(0,Notifications.Count).Where(i=>!rootSlots.Contains(i)).ToArray();
        bool Exact(SqlWriteNotification n,SqlWriteReceipt r,SqlWriteTarget changed) =>
            ContainsNotificationAfter(basis,n) && n.OperationId==r.OperationId && n.ClientSessionId==session &&
            n.RequestFingerprint==r.RequestFingerprint && n.Targets is [var target] && target==changed;
        for(var i=1;i<Notifications.Count;i++)
            if(Notifications[i-1].CommitVersion>=Notifications[i].CommitVersion) return false;
        var ids=new HashSet<Guid>();
        var positions=new HashSet<long>();
        for(var i=0;i<roots.Count;i++)
        {
            var (positionId,field,root)=roots[i];
            if (field is not (SqlPositionNumericField.Quantity or SqlPositionNumericField.SalePrice) ||
                positionId<=0 || !positions.Add(positionId) || !ids.Add(root.OperationId) ||
                root.GeneratedIdentity is not null || root.ClientSessionId!=session ||
                root.Changes is not [{ Target:{ Entity:SqlWriteEntity.Position } f,Before.Value:null,After.Value:null },
                    { Target:{ Entity:SqlWriteEntity.Position } q,Before.Value:null or double,After.Value:double } number] ||
                f.Field!=SqlPositionNumericPolicy.FormulaTarget(field) || q.Field!=SqlPositionNumericPolicy.Column(field) ||
                f.Id!=positionId || q.Id!=positionId || number.Before.Equals(number.After) ||
                !Exact(Notifications[rootSlots[i]],root,q)) return false;
        }
        var kinds=new HashSet<SqlTotalsArticle>();
        for(var i=0;i<articles.Count;i++)
        {
            var (kind,article)=articles[i];
            if (!kinds.Add(kind) || !ids.Add(article.OperationId) || !SqlTotalsArticlePolicy.IsMixedRootArticle(kind) ||
                articles.Count+roots.Count>2 && kind==SqlTotalsArticle.SmrPercent ||
                article.GeneratedIdentity is not null || article.ClientSessionId!=session ||
                article.Changes is not [{Target:{Entity:SqlWriteEntity.Contract} p,Before.Value:null or double} amount] ||
                p.Id!=contractId || p.Field!=SqlTotalsArticlePolicy.Column(kind) || amount.Before.Equals(amount.After) ||
                !SqlTotalsArticlePolicy.IsMixedRootPostimage(kind,amount.After) || !Exact(Notifications[articleSlots[i]],article,p)) return false;
        }
        return true;
    }

    internal bool HasSilentJournalEntries { get; }

    internal bool HasValidContinuationFrom(SqlWriteFeedCursor basis) =>
        !RequiresResync && MoreInWindow == Cursor.IsPartial && Cursor.IsPageContinuationOf(basis);

    // Check bounds once in planning (not for every UI publication mutation).
    // No-op/fenced journal rows may advance the key without a notification.
    internal bool ContainsNotificationAfter(SqlWriteFeedCursor basis, SqlWriteNotification notification) =>
        notification.ProtocolEpoch == basis.ProtocolEpoch &&
        SqlWriteFeedCursor.IsAfter(basis, notification.CommitVersion, notification.OperationId) &&
        (Cursor.IsPartial
            ? !SqlWriteFeedCursor.IsAfter(Cursor, notification.CommitVersion, notification.OperationId)
            : notification.CommitVersion <= Cursor.Version);

    internal SqlWriteFeedPage(SqlWriteFeedCursor cursor, IEnumerable<SqlWriteNotification> notifications,
        bool more = false, string? reason = null, bool silentJournalEntries = false)
    { HasSilentJournalEntries = silentJournalEntries; Cursor = cursor; Notifications = Array.AsReadOnly(notifications.ToArray()); MoreInWindow = more; RequiresResync = reason is not null; Reason = reason; }
}

/// <summary>
/// Read-only, bounded change feed over immutable journal inserts. Never updates a global revision or opens a writer.
/// Capture the initial cursor FIRST, then read the displayed data in that same caller-owned Snapshot transaction.
/// Publish a returned cursor only with its successfully published data; do not let polling overwrite pending input.
/// </summary>
public static class SqlWriteNotificationFeed
{
    public static SqlWriteFeedCursor CaptureCursor(SqlConnection connection, SqlTransaction transaction, CancellationToken token = default, bool requireCompleteGuardCoverage = false) =>
        CaptureCursor(connection, transaction, out _, token, requireCompleteGuardCoverage);

    // Keep retention evidence from the very same metadata query. A full
    // projection can replace expired data, but cannot prove retained history.
    internal static SqlWriteFeedCursor CaptureCursor(SqlConnection connection, SqlTransaction transaction,
        out long minimum, CancellationToken token, bool requireCompleteGuardCoverage)
    {
        var metadata = ReadMetadata(connection, transaction, token, requireCompleteGuardCoverage);
        if (!metadata.Ready) throw new InvalidOperationException("Notification tracking or immutable journal admission is unavailable.");
        minimum = metadata.Minimum;
        return new(metadata.Epoch, metadata.Current, metadata.Begin, metadata.Table);
    }

    public static SqlWriteFeedPage Read(SqlConnection connection, SqlTransaction transaction,
        SqlWriteFeedCursor cursor, int pageSize = 64, CancellationToken token = default, bool requireCompleteGuardCoverage = false)
    {
        if (pageSize is < 1 or > 256) throw new ArgumentOutOfRangeException(nameof(pageSize));
        return ReadCore(connection, transaction, cursor, pageSize, token, requireCompleteGuardCoverage,
            completeOnly: false, minimum: out _);
    }

    internal const int MaxCompleteOperations = 1024;

    // In-memory codec support alone is not durable reader admission.
    internal static bool SupportsAddressDomain(SqlWriteNotification notification,bool nativeGuidReader)=>
        nativeGuidReader || notification.Targets.All(t=>t.GuidId is null);

    // A projection may be retained only after the entire bounded window
    // has been examined. The caller supplies its reviewed dependency filter;
    // unknown targets must not silently advance the cursor.
    internal static bool CanReuseUnchangedProjection(SqlWriteFeedCursor basis, SqlWriteFeedPage page,
        Func<SqlWriteTarget, bool> canIgnore) =>
        page.HasValidContinuationFrom(basis) && !basis.IsPartial && !page.MoreInWindow &&
        page.Notifications.All(notification => page.ContainsNotificationAfter(basis, notification) &&
            notification.Targets.All(canIgnore));

    // Aggregate views cannot publish a partial window. Read a bounded larger
    // window in one journal command, not N polls/metadata checks. Never expose
    // a partial cursor, even when the byte limit rather than row limit is hit.
    internal static SqlWriteFeedPage ReadCompleteWindow(SqlConnection connection, SqlTransaction transaction,
        SqlWriteFeedCursor cursor, int maxOperations = MaxCompleteOperations, CancellationToken token = default) =>
        ReadCompleteWindow(connection, transaction, cursor, out _, maxOperations, token);

    // Reuse the retention evidence from the very same feed metadata read.
    internal static SqlWriteFeedPage ReadCompleteWindow(SqlConnection connection, SqlTransaction transaction,
        SqlWriteFeedCursor cursor, out long minimum, int maxOperations = MaxCompleteOperations, CancellationToken token = default)
    {
        if (maxOperations is < 1 or > MaxCompleteOperations)
            throw new ArgumentOutOfRangeException(nameof(maxOperations));
        return ReadCore(connection, transaction, cursor, maxOperations, token,
            requireCompleteGuardCoverage: true, completeOnly: true, minimum: out minimum);
    }

    private static SqlWriteFeedPage ReadCore(SqlConnection connection, SqlTransaction transaction,
        SqlWriteFeedCursor cursor, int pageSize, CancellationToken token,
        bool requireCompleteGuardCoverage, bool completeOnly, out long minimum)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        token.ThrowIfCancellationRequested();
        if (!IsolatedProfile.OwnedProcessCursorAllowed(cursor))
        {
            minimum = 0;
            return new(cursor, [], reason: "StartupGenerationChanged");
        }
        var metadata = ReadMetadata(connection, transaction, token, requireCompleteGuardCoverage);
        minimum = metadata.Minimum;
        if (!metadata.Ready) return new(cursor, [], reason: "TrackingOrJournalAdmissionUnavailable");
        if (completeOnly && cursor.IsPartial) return new(cursor, [], reason: "CompleteWindowRequiresCompletedCursor");
        if (cursor.ProtocolEpoch != metadata.Epoch) return new(cursor, [], reason: "ProtocolEpochChanged");
        if (cursor.TrackingStartVersion != metadata.Begin || cursor.JournalTableObjectId != metadata.Table)
            return new(cursor, [], reason: "TrackingGenerationChanged");
        if (cursor.Version < metadata.Minimum) return new(cursor, [], reason: "CursorExpired");
        if (cursor.Version > metadata.Current || cursor.WindowUpper > metadata.Current)
            return new(cursor, [], reason: "CursorFromFuture");
        var upper = cursor.WindowUpper ?? metadata.Current;
        // A validated completed watermark equal to the snapshot's current version has
        // no possible changes. Keep metadata/admission checks; skip only CHANGETABLE.
        if (!cursor.IsPartial && upper == cursor.Version) return new(cursor, []);
        // SqlDataReader.Close can drain unread data. Bound the LOBs on the server
        // too, including the lookahead row, without hiding native lengths or IDs.
        // Window functions run over at most pageSize+1 ordered change keys.
        using var command = new SqlCommand("""
            WITH page_keys AS (
              SELECT TOP(@take) c.SYS_CHANGE_VERSION,c.operation_id,c.SYS_CHANGE_OPERATION
              FROM CHANGETABLE(CHANGES dbo.gmc_write_operations,@base) c
              WHERE c.SYS_CHANGE_VERSION<=@upper AND
                (c.SYS_CHANGE_VERSION>@after OR (c.SYS_CHANGE_VERSION=@after AND c.operation_id>@operation))
              ORDER BY c.SYS_CHANGE_VERSION,c.operation_id
            )
            SELECT c.SYS_CHANGE_VERSION,c.operation_id,c.SYS_CHANGE_OPERATION,
              j.client_session_id,j.request_hash,j.receipt_version,j.outcome,DATALENGTH(j.notification),
              CASE WHEN ROW_NUMBER() OVER (ORDER BY c.SYS_CHANGE_VERSION,c.operation_id)<=@pageSize
                AND j.outcome=1 AND DATALENGTH(j.notification) BETWEEN 1 AND @maxBytes
                AND SUM(COALESCE(DATALENGTH(j.notification),CONVERT(bigint,0))) OVER
                  (ORDER BY c.SYS_CHANGE_VERSION,c.operation_id ROWS UNBOUNDED PRECEDING)<=@maxBytes
                THEN j.notification END
            FROM page_keys c
            LEFT JOIN dbo.gmc_write_operations j ON j.operation_id=c.operation_id
            ORDER BY c.SYS_CHANGE_VERSION,c.operation_id;
            """, connection, transaction);
        command.Parameters.Add("@take", SqlDbType.Int).Value = pageSize + 1;
        command.Parameters.Add("@pageSize", SqlDbType.Int).Value = pageSize;
        command.Parameters.Add("@maxBytes", SqlDbType.Int).Value = SqlWriteBinaryCodec.MaxPayloadBytes;
        command.Parameters.Add("@base", SqlDbType.BigInt).Value = cursor.Version;
        command.Parameters.Add("@upper", SqlDbType.BigInt).Value = upper;
        command.Parameters.Add("@after", SqlDbType.BigInt).Value = cursor.AfterVersion;
        command.Parameters.Add("@operation", SqlDbType.UniqueIdentifier).Value = (object?)cursor.AfterOperation ?? DBNull.Value;
        token.ThrowIfCancellationRequested();
        using var registration = SqlReadCancellation.Register(command, token);
        using var reader = token.CanBeCanceled
            ? command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, token).GetAwaiter().GetResult()
            : command.ExecuteReader(CommandBehavior.SequentialAccess);
        var events = new List<SqlWriteNotification>();
        // Reuse only within this bounded page; decoded events own their
        // immutable targets and never retain the SQL payload buffer.
        byte[] payload = [];
        var processed = 0;
        long bytes = 0, afterVersion = cursor.AfterVersion;
        Guid? afterOperation = cursor.AfterOperation;
        var more = false;
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (processed == pageSize) { more = true; break; }
            var version = reader.GetInt64(0);
            var operation = reader.GetGuid(1);
            // Validate every consumed journal key, including fenced/no-op rows
            // that will not appear in the published notification collection.
            if (version > upper || !SqlWriteFeedCursor.IsAfter(afterVersion, afterOperation, version, operation))
                return new(cursor, [], reason: "InvalidFeedContinuation");
            if (reader.GetString(2) != "I" || reader.IsDBNull(3)) return new(cursor, [], reason: "JournalHistoryChanged");
            var session = reader.GetGuid(3);
            var hash = (byte[])reader.GetValue(4);
            // Fences have no notification to decode, but must obey the same
            // terminal identity/version contract as recorded operations.
            if (session == Guid.Empty || hash.Length != 32 ||
                reader.GetInt32(5) != SqlWriteReceiptCodec.Version)
                return new(cursor, [], reason: "InvalidTerminalEvidence");
            var outcome = reader.GetByte(6);
            if (outcome == 1)
            {
                if (reader.IsDBNull(7)) return new(cursor, [], reason: "MissingNotificationPayload");
                var length = reader.GetInt64(7);
                if (length is < 1 or > SqlWriteBinaryCodec.MaxPayloadBytes) return new(cursor, [], reason: "InvalidNotificationBudget");
                if (bytes + length > SqlWriteBinaryCodec.MaxPayloadBytes) { more = true; break; }
                if (reader.IsDBNull(8)) return new(cursor, [], reason: "MissingNotificationPayload");
                var payloadLength = checked((int)length);
                if (payload.Length < payloadLength) payload = new byte[payloadLength];
                if (reader.GetBytes(8, 0, payload, 0, payloadLength) != length) throw new EndOfStreamException("Truncated SQL notification.");
                SqlWriteNotification notification;
                try
                {
                    notification = SqlWriteNotificationCodec.Decode(payload, payloadLength, operation, session, metadata.Epoch, Convert.ToHexString(hash), version);
                }
                catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or ArgumentException)
                {
                    // Only the in-memory decoder is covered by this catch. SQL,
                    // cancellation and transport failures retain their usual handling.
                    // A corrupt durable event invalidates the entire unpublished page.
                    return new(cursor, [], reason: "InvalidNotificationPayload");
                }
                if(!SupportsAddressDomain(notification,SqlRuntimeAdmission.GuidReaderReady))
                    return new(cursor,[],reason:"NativeGuidReaderNotAdmitted");
                if (notification.Targets.Count > 0) events.Add(notification);
                bytes += length;
            }
            else if (outcome != 2 || !reader.IsDBNull(7) || !reader.IsDBNull(8))
                return new(cursor, [], reason: "InvalidTerminalEvidence");
            processed++;
            afterVersion = version;
            afterOperation = operation;
        }
        // Drain the bounded metadata tail and surface late SQL errors before
        // returning any publishable cursor; no ignored LOB lies beyond the budget.
        if (reader.NextResult()) throw new InvalidDataException("Unexpected notification feed result.");
        token.ThrowIfCancellationRequested();
        if (completeOnly && more) return new(cursor, [], reason: "CompleteWindowBudgetExceeded");
        // Never advance to a partially consumed commit version: SQL may commit many journal rows together.
        var next = more ? new SqlWriteFeedCursor(metadata.Epoch, cursor.Version, metadata.Begin, metadata.Table, upper, afterVersion, afterOperation)
            : new SqlWriteFeedCursor(metadata.Epoch, upper, metadata.Begin, metadata.Table);
        var page = new SqlWriteFeedPage(next, events, more, silentJournalEntries: processed != events.Count);
        if (!page.HasValidContinuationFrom(cursor) || events.Any(e => !page.ContainsNotificationAfter(cursor, e)))
            return new(cursor, [], reason: "InvalidFeedContinuation");
        return page;
    }

    private sealed record Metadata(Guid Epoch, long Minimum, long Current, bool Ready, long Begin = 0, int Table = 0);

    private static Metadata ReadMetadata(SqlConnection connection, SqlTransaction transaction, CancellationToken token, bool requireCompleteGuardCoverage)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        if (!ReferenceEquals(transaction.Connection, connection) || transaction.IsolationLevel != IsolationLevel.Snapshot)
            throw new InvalidOperationException("Feed reads require the caller's active Snapshot transaction.");
        SqlWriteClientAdmission.RequireScopedPilot(connection);
        var guardPredicate = requireCompleteGuardCoverage
            ? " AND " + SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate : "";
        using var command = new SqlCommand {Connection=connection,Transaction=transaction};
        var runtimePredicate=SqlRuntimeAdmission.BindFeedAdmission(command);
        command.CommandText=$$"""
            SELECT p.epoch,CHANGE_TRACKING_MIN_VALID_VERSION(OBJECT_ID(N'dbo.gmc_write_operations')),
              CHANGE_TRACKING_CURRENT_VERSION(),CASE WHEN EXISTS(
                SELECT 1 FROM dbo.gmc_write_guard_manifest m JOIN sys.triggers tr ON tr.object_id=m.trigger_object_id
                WHERE m.table_object_id=OBJECT_ID(N'dbo.gmc_write_operations') AND tr.parent_id=m.table_object_id
                  AND tr.name=N'gmc_v2_guard_'+CONVERT(nvarchar(16),m.table_object_id) AND tr.is_disabled=0
                  AND HASHBYTES('SHA2_256',CONVERT(varbinary(max),OBJECT_DEFINITION(tr.object_id)))=m.definition_hash
              ) AND {{SqlWriteProtocolSchema.ActiveTrackingPredicate}}{{guardPredicate}}{{runtimePredicate}}
               THEN 1 ELSE 0 END,ct.begin_version,ct.object_id
            FROM dbo.gmc_write_protocol p LEFT JOIN sys.change_tracking_tables ct
              ON ct.object_id=OBJECT_ID(N'dbo.gmc_write_operations') WHERE p.id=1 AND p.protocol_version=2;
            """;
        token.ThrowIfCancellationRequested();
        using var registration = SqlReadCancellation.Register(command, token);
        using var reader = (SqlDataReader)SqlReadCancellation.ExecuteReader(command, token);
        token.ThrowIfCancellationRequested();
        var metadata = new Metadata(Guid.Empty, 0, 0, false);
        if (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            var epoch = reader.GetGuid(0);
            var ready = epoch != Guid.Empty && !reader.IsDBNull(1) && !reader.IsDBNull(2) &&
                reader.GetInt32(3) == 1 && !reader.IsDBNull(4) && !reader.IsDBNull(5);
            if (ready)
            {
                var minimum = reader.GetInt64(1);
                var current = reader.GetInt64(2);
                var begin = reader.GetInt64(4);
                var table = reader.GetInt32(5);
                if (minimum >= 0 && current >= minimum && begin >= 0 && current >= begin && table > 0)
                    metadata = new(epoch, minimum, current, true, begin, table);
            }
            if (reader.Read()) throw new InvalidDataException("Unexpected notification metadata row.");
        }
        // Surface a late SQL failure before accepting a new watermark, even
        // on the empty-window/initial-bootstrap shortcut.
        if (reader.NextResult()) throw new InvalidDataException("Unexpected notification metadata result.");
        token.ThrowIfCancellationRequested();
        if (metadata.Ready && IsolatedProfile.OwnedShellActive && !IsolatedProfile.OwnedProcessCursorAllowed(
                new SqlWriteFeedCursor(metadata.Epoch, metadata.Current, metadata.Begin, metadata.Table)))
            return metadata with { Ready = false };
        return metadata;
    }
}
