using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlEstimateIdentityCommand
{
    private static bool LegacyExcelReplacementOwner(SqlSectionIdentity owner) => owner is
        {Kind:"kp",Locked:false,StageOf:null,AgreementId:null,BaseContractId:null,Form:""};

    // Only this operation uses the broader already-owned estimate-cell
    // identity. General section creation/deletion/financial admission remains
    // unchanged. Linked physical stages are not independent replacement roots.
    internal static bool SupportsExcelReplacementOwner(SqlEstimateIdentityOriginal original)
    {
        var owner=original.Owner;
        if(LegacyExcelReplacementOwner(owner))return true;
        if(!original.EstimateCells || owner is not {Schema32Fixture:true,Locked:false,StageOf:null,
            ParentKind:null,ParentBaseId:null,ContractId:>0,ObjectId:>0,CompanyId:null or >0})return false;
        if(owner.Kind=="kp")
            return owner.AgreementId is null && owner.BaseContractId is null && owner.AnnexNumber=="";
        if(owner.Kind is not ("main" or "dop"))return false;
        // The native estimate reader also supports ordinary independent
        // MAIN/DS. A legal DS must retain its actual base and agreement version.
        if(owner.AgreementId is null)return owner.BaseContractId is null;
        return owner.AgreementId>0 && !string.IsNullOrEmpty(owner.AgreementVersion) &&
            !string.IsNullOrWhiteSpace(owner.Number) && (owner.Kind=="main" ? owner.BaseContractId is null :
                owner.BaseContractId is >0 && !string.IsNullOrWhiteSpace(owner.BaseNumber));
    }

    private static bool DependentReplacement(SqlLinkedFinancialGraph.Snapshot graph) => graph.HasOtherContract ||
        graph.Cells.Keys.Any(k=>k.Entity is SqlWriteEntity.Act or SqlWriteEntity.ActLine);

    // The unrelated stages/acts case must have the complete actual native
    // graph. A partial/synthetic map or historical projected sale is not proof.
    internal static bool SupportsExcelReplacementFinancial(SqlEstimateIdentityOriginal original,SqlFinancialGraphOriginal financial) =>
        LegacyExcelReplacementOwner(original.Owner) && !DependentReplacement(financial.Graph) ||
        SupportsExcelReplacementOwner(original) && financial.HistoricalSale is null && financial.EstimateCells &&
        original.EstimateCells && financial.Identity==original.Owner && financial.FixtureNonce==original.Nonce &&
        financial.Graph.OwnerId==original.Owner.ContractId &&
        (!DependentReplacement(financial.Graph) || financial.Graph.HasCompleteNativeSnapshot);

    private sealed record ExcelReplacementTransportTerms(SqlLinkedFinancialGraph.Snapshot AfterGraph,
        SqlTotalsArticleCommand.StageTransportPostimage Before,SqlTotalsArticleCommand.StageTransportPostimage After,
        IReadOnlyList<SqlWriteChange> Changes,string MaskedPeerDigest,bool Reversing=false)
    {
        internal string Digest=>SqlActSignatureCommand.Digest(new {AfterGraph=SqlLinkedFinancialGraph.Digest(AfterGraph),
            Before=SqlTotalsArticleCommand.LegalMixedTransportDigest(Before),After=SqlTotalsArticleCommand.LegalMixedTransportDigest(After),Changes,MaskedPeerDigest,Reversing});
        internal ExcelReplacementTransportTerms Reverse(SqlLinkedFinancialGraph.Snapshot beforeGraph) =>
            new(beforeGraph,After,Before,Changes.Select(change=>new SqlWriteChange(change.Target,change.Desired,change.Expected)).ToArray(),
                MaskedPeerDigest,!Reversing);
    }

    private sealed record ExcelReplacementTerms(SqlLinkedFinancialGraph.Snapshot Graph,string PeerDigest,bool Dependent=false,
        SqlLinkedFinancialGraph.Snapshot? Terminal=null,long[]? RecalculateActs=null,
        SqlServerKsContractScope.Scope? LegalBefore=null,SqlServerKsContractScope.Scope? LegalAfter=null,
        ExcelReplacementTransportTerms? Transport=null)
    {
        internal string Digest=>Transport is {} transport ? SqlActSignatureCommand.Digest(new {
            Terms=SqlLinkedFinancialGraph.Digest(Graph),PeerDigest,Transport=transport.Digest}) :
            SqlActSignatureCommand.Digest(new {Terms=SqlLinkedFinancialGraph.Digest(Graph),PeerDigest,
                Terminal=Terminal is null?null:SqlLinkedFinancialGraph.Digest(Terminal),RecalculateActs,LegalBefore,LegalAfter});
        internal ExcelReplacementTerms Reverse()=>Transport is {} transport ? this with
            {Graph=transport.AfterGraph,Transport=transport.Reverse(Graph)} : Terminal is null?this:this with {Graph=Terminal,Terminal=Graph,
            LegalBefore=LegalAfter,LegalAfter=LegalBefore};
        // Transport belongs exclusively to its paired direct article writer.
        // Never project a transport delta into replacement's act changes.
        internal IReadOnlyList<SqlWriteChange> ActChanges=>Terminal is null?[]:SqlLinkedFinancialGraph.Changes(Graph,Terminal);
    }

    private static bool DirectLegalReplacementTransport(SqlSectionIdentity owner,SqlTotalsArticleCommand transport) =>
        transport.IsDirectLegalWorkbookTransportOwner(owner) &&
        SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(transport.FixtureNonce) &&
        transport.Intent.Changes.Count==3 &&
        transport.Intent.Changes.All(c=>c.Target.Entity==SqlWriteEntity.Contract && c.Target.Id==owner.ContractId) &&
        transport.Intent.Changes.Select(c=>c.Target.Field).ToHashSet(StringComparer.Ordinal)
            .SetEquals(["transport_cost","transport_amount","transport_note"]);

    private static bool ExactLegalTransportLink(SqlSectionIdentity owner,string nonce,Guid operation,Guid session,
        SqlSummaryWorkbookLegalTransportLink link)
    {
        var native=link.NativeTransport;
        if(!DirectLegalReplacementTransport(owner,native) || link.Owner!=owner || link.Nonce!=nonce ||
            native.FixtureNonce!=nonce || native.Intent.OperationId!=operation || native.Intent.ClientSessionId!=session ||
            link.MaskedPeerDigest is not {Length:64} || !link.MaskedPeerDigest.All(char.IsAsciiHexDigit) ||
            link.Amount!=native.Intent.Changes.Single(c=>c.Target.Field=="transport_amount"))return false;
        return native.CanUseDirectLegalWorkbookTransport(owner,link.Before) &&
            SqlTotalsArticleCommand.SameLegalMixedTransportHeader(native.ProjectLegalMixedTransport(link.Before),link.After) &&
            link.Before.Articles.Value(SqlTotalsArticle.TransportAmount).Equals(link.Amount.Expected) &&
            link.After.Articles.Value(SqlTotalsArticle.TransportAmount).Equals(link.Amount.Desired);
    }

    // Retain every canonical peer, stage allocation, signed act and amount.
    // Only the exact forest covered by its own row/ledger witness is omitted.
    internal static SqlLinkedFinancialGraph.Snapshot RetainReplacementPeers(SqlLinkedFinancialGraph.Snapshot graph,
        IReadOnlySet<long> physicalIds)=>new(graph.OwnerId,graph.Cells.Where(p=>
            p.Key.Entity!=SqlWriteEntity.Position || !physicalIds.Contains(p.Key.Id)).ToDictionary(p=>p.Key,p=>p.Value));

    private readonly ExcelReplacementTerms? excelReplacementTerms;
    private static SqlWriteDependencyException InvalidReplacementTerms() =>
        new("Не подтверждены независимый владелец, финансовые условия или связанные документы замены Excel.");

    private static ExcelReplacementTerms? CaptureExcelReplacementTerms(SqlConnection conn,SqlTransaction tx,
        SqlEstimateIdentityOriginal original,SqlFinancialGraphOriginal? financial,IReadOnlyList<long> ids,
        SqlWriteFeedCursor shown,SqlWriteFeedCursor current,CancellationToken token,
        IReadOnlyDictionary<long,SqlEstimateIdentityOriginal.Row>? before=null,
        IReadOnlyDictionary<long,SqlEstimateIdentityOriginal.Row>? after=null,SqlSummaryWorkbookLegalTransportLink? legalTransport=null)
    {
        if(legalTransport is not null && (financial is null || financial.HistoricalSale is not null ||
            !financial.EstimateCells || !original.EstimateCells || financial.Identity!=original.Owner || financial.FixtureNonce!=original.Nonce ||
            !DirectLegalReplacementTransport(original.Owner,legalTransport.NativeTransport) || DependentReplacement(financial.Graph)))
            throw InvalidReplacementTerms();
        // Keep the old independent ordinary route unchanged. Only the exact
        // typed direct company transport pair needs the shared peer terms.
        if(legalTransport is null && LegacyExcelReplacementOwner(original.Owner) &&
            (financial is null || !DependentReplacement(financial.Graph)))return null;
        if(financial is null || !SupportsExcelReplacementFinancial(original,financial) ||
            current.Version!=shown.Version)throw InvalidReplacementTerms();
        // Exact financial operands are from the same displayed canonical
        // snapshot, not from a freshly adopted price in the resized forest.
        var family=ReplacementFamily(original,ids)??throw InvalidReplacementTerms();
        var physicalIds=ids.Concat(family.Select(r=>r.Id)).ToHashSet();
        foreach(var id in physicalIds)
        {
            var row=original.Rows[id];
            bool Equal(string field,SqlWriteValue wanted)=>financial.Graph.Cells.TryGetValue(Target(id,field),out var actual) && actual.Equals(wanted);
            if(!Equal("system_id",SqlWriteValue.From(row.System)) || !Equal("parent_id",SqlWriteValue.From(row.Parent)) ||
                !Equal("stage_src",SqlWriteValue.From(row.StageSource)) || !Equal("out_of_kp",SqlWriteValue.From(row.Outside)) ||
                !Equal("name",row.Name) || !Equal("unit",row.Unit) || !Equal("qty",row.Quantity) || !Equal("formulas",row.Formulas))
                throw InvalidReplacementTerms();
        }
        if(DependentReplacement(financial.Graph))
        {
            // For a same-count replacement the exact selected position values
            // have their own proof. Resize also owns its generated/restored IDs.
            var retained=RetainReplacementPeers(financial.Graph,physicalIds);
            var terminal=before is null || after is null ? null : ProjectReplacementActs(financial.Graph,before,after,physicalIds);
            var acts=terminal?.Acts;
            var expected=terminal is null?null:RetainReplacementPeers(terminal.Graph,physicalIds);
            IReadOnlyList<SqlWriteChange> changes=expected is null?[]:SqlLinkedFinancialGraph.Changes(retained,expected);
            if(changes.Any(c=>!IsReplacementActEffect(c)))throw InvalidReplacementTerms();
            SqlServerKsContractScope.Scope? legalBefore=null,legalAfter=null;
            if(changes.Count!=0)
            {
                // The legacy positional recalculation can correct a stale
                // draft header even when its line already has the desired price.
                var basis=SqlFinancialGraphCommand.ReadLinkedSaleBasis(conn,tx,financial,token,estimateReplacement:true);
                legalBefore=basis.Legal??throw InvalidReplacementTerms();
                legalAfter=SqlFinancialGraphCommand.ProjectLinkedSaleLegal(basis,terminal!.Graph,allowReplacementSmrCorrection:true)??
                    throw InvalidReplacementTerms();
            }
            return new(retained,ReadDependentReplacementTerms(conn,tx,original.Owner,retained,physicalIds,token,
                exactActChanges:changes),true,expected,acts,legalBefore,legalAfter);
        }
        // Keep only native header/section/tag operands, unchanged by Replace.
        // The existing selected-row/family or resize witnesses own position
        // values; an unrelated legal peer is read-only, not a second writer.
        var graph=new SqlLinkedFinancialGraph.Snapshot(financial.Graph.OwnerId,financial.Graph.Cells.Where(p=>
            p.Key.Entity is SqlWriteEntity.Contract or SqlWriteEntity.System or SqlWriteEntity.Tag)
            .ToDictionary(p=>p.Key,p=>p.Value));
        var unmasked=ReadExcelReplacementTerms(conn,tx,original.Owner,graph,token);
        if(legalTransport is null)return new(graph,unmasked);
        if(!ExactLegalTransportLink(original.Owner,original.Nonce,
            legalTransport.NativeTransport.Intent.OperationId,legalTransport.NativeTransport.Intent.ClientSessionId,legalTransport))
            throw InvalidReplacementTerms();
        // Direct transport proves its native amount and the two other header
        // fields in a separate child. Project the known amount only; the
        // financial peer digest masks the exact cost and note targets.
        var amount=legalTransport.Amount;
        if(!graph.Cells.TryGetValue(amount.Target,out var shownAmount) || !shownAmount.Equals(amount.Expected))
            throw InvalidReplacementTerms();
        if(!legalTransport.CapturedIn(tx))throw InvalidReplacementTerms();
        // The exact transport capability captured the masked native peer
        // in this very Snapshot. A second read would prove the same version
        // again; the unmasked baseline above remains a separate proof.
        var masked=legalTransport.MaskedPeerDigest;
        var projected=graph.ProjectCell(amount);
        return new(graph,unmasked,Transport:new(projected,legalTransport.Before,legalTransport.After,
            Array.AsReadOnly(legalTransport.NativeTransport.Intent.Changes.ToArray()),masked));
    }

    internal static bool IsReplacementActEffect(SqlWriteChange change) => change.Target is
        {Entity:SqlWriteEntity.ActLine,Field:"price"} or {Entity:SqlWriteEntity.Act,Field:"smr_amount"};

    internal static (long Id,long Source)[] ReplacementIncomingStages(SqlLinkedFinancialGraph.Snapshot graph,
        IReadOnlySet<long> physicalIds) => graph.Cells.Where(p=>p.Key is {Entity:SqlWriteEntity.Position,Field:"stage_src"} &&
            p.Value.Value is long source && physicalIds.Contains(source)).Select(p=>(Id:p.Key.Id,Source:(long)p.Value.Value!))
            .OrderBy(p=>p.Id).ToArray();

    internal sealed record ReplacementActProjection(SqlLinkedFinancialGraph.Snapshot Graph,long[] Acts);
    internal static ReplacementActProjection ProjectReplacementActs(SqlLinkedFinancialGraph.Snapshot graph,
        IReadOnlyDictionary<long,SqlEstimateIdentityOriginal.Row> before,IReadOnlyDictionary<long,SqlEstimateIdentityOriginal.Row> after,
        IReadOnlySet<long> physicalIds)
    {
        var price=before.Values.Where(row=>!row.Price.Equals(after[row.Id].Price)).Select(row=>
            new SqlWriteChange(Target(row.Id,"price"),row.Price,after[row.Id].Price)).ToArray();
        var changed=price.Select(c=>c.Target.Id).ToHashSet();
        var cells=graph.Cells;
        SqlWriteValue Field(SqlWriteEntity entity,long id,string field)=>cells.GetValueOrDefault(new(entity,id,field))??throw InvalidReplacementTerms();
        // Unlike sale/quantity/identity, purchase_price does not propagate
        // to an allocated stage in the old same-count writer. Retain every
        // exact incoming stage row, but never admit an unowned/foreign edge.
        foreach(var (id,source) in ReplacementIncomingStages(graph,physicalIds))
        {
            if(!before.TryGetValue(source,out var old) || !after.TryGetValue(source,out var next) ||
                (old with {Purchase=next.Purchase,Formulas=next.Formulas})!=next ||
                old.Purchase.Equals(next.Purchase) && !old.Formulas.Equals(next.Formulas))throw InvalidReplacementTerms();
            var system=SqlInteger.RequireInt64(Field(SqlWriteEntity.Position,id,"system_id").Value);
            var owner=SqlInteger.RequireInt64(Field(SqlWriteEntity.System,system,"contract_id").Value);
            if(owner==graph.OwnerId || !Field(SqlWriteEntity.Contract,owner,"stage_of").MatchesNative(graph.OwnerId) ||
                !Field(SqlWriteEntity.Contract,owner,"object_id").Equals(Field(SqlWriteEntity.Contract,graph.OwnerId,"object_id")) ||
                !Field(SqlWriteEntity.Position,id,"parent_id").MatchesNative(null) ||
                !Field(SqlWriteEntity.Position,id,"out_of_kp").MatchesNative(false))throw InvalidReplacementTerms();
        }
        foreach(var edge in cells.Where(p=>p.Key is {Entity:SqlWriteEntity.ActLine,Field:"position_id"} &&
            p.Value.Value is long id && physicalIds.Contains(id)))
        {
            var position=(long)edge.Value.Value!;
            var act=SqlInteger.RequireInt64(Field(SqlWriteEntity.ActLine,edge.Key.Id,"act_id").Value);
            if(!before.ContainsKey(position) || changed.Contains(position) &&
                !Field(SqlWriteEntity.Act,act,"contract_id").MatchesNative(graph.OwnerId))throw InvalidReplacementTerms();
        }
        var projected=SqlLinkedFinancialGraph.Project(graph,price,true,false,[]);
        var (terminal,acts)=SqlLinkedFinancialGraph.ProjectMarkupActs(projected,changed);
        return new(terminal,acts);
    }

    private static string ReadExcelReplacementTerms(SqlConnection conn,SqlTransaction tx,SqlSectionIdentity owner,
        SqlLinkedFinancialGraph.Snapshot graph,CancellationToken token,IReadOnlyList<SqlWriteChange>? transportChanges=null)
    {
        if(tx.IsolationLevel is not (IsolationLevel.Snapshot or IsolationLevel.ReadCommitted))throw InvalidReplacementTerms();
        var hold=tx.IsolationLevel==IsolationLevel.ReadCommitted?" WITH(HOLDLOCK)":"";
        // Require independent document with no acts of its own or incoming
        // act lines. Unlike old ReplaceRows, this path never tries to update
        // another writer's legal/draft/signed act prices or allocation.
        using(var cmd=new SqlCommand($"""
            IF EXISTS(SELECT 1 FROM dbo.contracts c{hold} WHERE c.stage_of=@owner)
                OR EXISTS(SELECT 1 FROM dbo.acts a{hold} WHERE a.contract_id=@owner)
                OR EXISTS(SELECT 1 FROM dbo.systems sy{hold} JOIN dbo.positions p{hold} ON p.system_id=sy.id
                    JOIN dbo.act_lines al{hold} ON al.position_id=p.id WHERE sy.contract_id=@owner)
                THROW 51007, 'Replacement owner has acts or linked stages', 1;
            """+"\n"+SqlLinkedFinancialGraph.SystemLiteralTermsSql,conn,tx))
        {
            cmd.Parameters.Add("@owner",SqlDbType.BigInt).Value=owner.ContractId;
            using var cancel=SqlReadCancellation.Register(cmd,token);
            using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
            if(!SqlLinkedFinancialGraph.DecodeLiteralTermsCurrent(reader,graph,token,includeSystems:true,allowOtherModes:true))
                throw InvalidReplacementTerms();
        }
        // The existing legal financial witness preserves VAT, discount,
        // other amounts, signed peer act rows and legal storage. Its direct
        // transport mask is covered by the exact unmodified terms above.
        return transportChanges is null
            ? SqlStageTargetCommand.ReadArticleFinancialWitness(conn,tx,owner.ContractId,owner,[],token,preserveDirectTransportPeers:true)
            : SqlStageTargetCommand.ReadArticleFinancialWitness(conn,tx,owner.ContractId,owner,transportChanges,token,preserveDirectTransportPeers:true);
    }

    internal static string ReadExcelReplacementTermsForLegalTransport(SqlConnection conn,SqlTransaction tx,SqlSectionIdentity owner,
        SqlLinkedFinancialGraph.Snapshot graph,SqlTotalsArticleCommand transport,CancellationToken token)
    {
        if(!DirectLegalReplacementTransport(owner,transport) || graph.OwnerId!=owner.ContractId ||
            DependentReplacement(graph))throw InvalidReplacementTerms();
        return ReadExcelReplacementTerms(conn,tx,owner,graph,token,transport.Intent.Changes);
    }

    private static string ReadDependentReplacementTerms(SqlConnection conn,SqlTransaction tx,SqlSectionIdentity owner,
        SqlLinkedFinancialGraph.Snapshot graph,IReadOnlySet<long> physicalIds,CancellationToken token,
        IReadOnlyList<SqlWriteChange> exactActChanges)
    {
        if(tx.IsolationLevel is not (IsolationLevel.Snapshot or IsolationLevel.ReadCommitted) ||
            !SqlLinkedFinancialGraph.Same(graph,RetainReplacementPeers(SqlLinkedFinancialGraph.Read(conn,tx,owner.ContractId),physicalIds)))
            throw InvalidReplacementTerms();
        return SqlStageTargetCommand.ReadArticleFinancialWitness(conn,tx,owner.ContractId,owner,[],token,
            preserveDirectTransportPeers:true,replacementActChanges:exactActChanges);
    }

    private void RequireExcelReplacementTerms(SqlConnection conn,SqlTransaction tx,CancellationToken token,
        bool terminal=false,IReadOnlyList<long>? physicalIds=null)
    {
        if(excelReplacementTerms is {} terms)
        {
            if(terms.Transport is {} transport)
            {
                if(terms.Dependent || terms.Terminal is not null)throw InvalidReplacementTerms();
                // The original, unmasked header is still witnessed before
                // forward/Redo and after Undo. For the other exact image
                // the transport child alone owns cost/note; its complete
                // native receipt and masked legal peer witness are required.
                bool masked=terminal!=transport.Reversing;
                var graph=terminal?transport.AfterGraph:terms.Graph;
                var observed=ReadExcelReplacementTerms(conn,tx,original.Owner,graph,token,masked?transport.Changes:null);
                if(observed!=(masked?transport.MaskedPeerDigest:terms.PeerDigest))throw InvalidReplacementTerms();
                return;
            }
            var digest=terms.Dependent ? ReadDependentReplacementTerms(conn,tx,original.Owner,
                terminal?terms.Terminal??terms.Graph:terms.Graph,
                physicalIds?.ToHashSet()??selected.Concat(excelReplacementFamily?.Children.Select(r=>r.Id)??[]).ToHashSet(),
                token,terms.ActChanges) : ReadExcelReplacementTerms(conn,tx,original.Owner,terms.Graph,token);
            if(digest!=terms.PeerDigest)throw InvalidReplacementTerms();
            var legal=terminal?terms.LegalAfter:terms.LegalBefore;
            if(legal is not null && !SqlServerKsContractScope.MatchesGroupWrite(legal,SqlServerKsContractScope.Read(conn,
                original.Owner.ContractId,32,token,tx,requireOverview:original.Owner.AgreementId is not null)))throw InvalidReplacementTerms();
        }
        else if((IsExcelReplacement || resize is not null) && !LegacyExcelReplacementOwner(original.Owner))
            throw InvalidReplacementTerms();
    }

    private IEnumerable<SqlWriteScopeRequest> ExcelReplacementLegalScopes()
    {
        if(excelReplacementTerms is not {} terms)yield break;
        if(original.Owner.AgreementId is long agreement)
            yield return new(new(SqlWriteEntity.Agreement,agreement,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive);
        if(terms.Dependent)
            foreach(var stage in terms.Graph.Cells.Keys.Where(k=>k is {Entity:SqlWriteEntity.Contract,Field:"stage_of"} &&
                k.Id!=original.Owner.ContractId).Select(k=>k.Id))
                foreach(var role in new[]{SqlWriteScopeRole.State,SqlWriteScopeRole.Structure,SqlWriteScopeRole.Membership})
                    yield return new(new(SqlWriteEntity.Contract,stage,role),SqlWriteLockMode.Shared);
        foreach(var change in terms.ActChanges)
        {
            yield return SqlPlainPositionRead.FieldScope(change.Target,SqlWriteLockMode.Exclusive);
            foreach(var role in new[]{SqlWriteScopeRole.State,SqlWriteScopeRole.Identity,SqlWriteScopeRole.Structure,SqlWriteScopeRole.Membership})
                yield return new(new(change.Target.Entity,change.Target.Id,role),SqlWriteLockMode.Shared);
        }
        foreach(var act in terms.RecalculateActs??[])
            yield return SqlPlainPositionRead.FieldScope(new(SqlWriteEntity.Act,act,"smr_amount"),SqlWriteLockMode.Exclusive);
    }
}
