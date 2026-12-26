using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    internal sealed record SaleSection(long Id,long Contract,long? Parent,int Order);

    // Price DML, stage propagation, receipt and inverse are still the existing
    // complete graph command. This is the workbook's missing legal witness.
    internal sealed record LinkedSaleBasis(SqlFinancialGraphOriginal Original,SqlSectionIdentity LegalOwner,
        SqlServerKsContractScope.Scope? Legal,IReadOnlyList<SaleSection> Sections,string Native,
        IReadOnlyDictionary<long,(SqlWriteValue Smr,SqlWriteValue Transport)> AllocatedCharges)
    {
        internal CompanyFamilySaleBasis? CompanyFamily {get;init;}
        internal bool DirectTransportMasked {get;init;}
        private string LegalDigest=>SqlActSignatureCommand.Digest(new {LegalOwner,Legal,Sections,Native,Charges=AllocatedCharges.OrderBy(p=>p.Key).Select(p=>new {Act=p.Key,p.Value.Smr,p.Value.Transport})});
        internal string Digest=>DirectTransportMasked?SqlActSignatureCommand.Digest(new{LegalDigest,DirectTransportMasked}):
            CompanyFamily is null ? LegalDigest :
            SqlActSignatureCommand.Digest(new {LegalDigest,CompanyFamily.Owner,CompanyFamily.Roots,CompanyFamily.Digest});
        internal bool Same(LinkedSaleBasis other)=>DirectTransportMasked==other.DirectTransportMasked && LegalOwner==other.LegalOwner && Native==other.Native &&
            Sections.SequenceEqual(other.Sections) && SameCharges(other) && SameLegal(Legal,other.Legal) &&
            (CompanyFamily is null ? other.CompanyFamily is null : other.CompanyFamily is {} family &&
                CompanyFamily.Owner==family.Owner && CompanyFamily.Digest==family.Digest && CompanyFamily.Roots.SequenceEqual(family.Roots));
        internal bool SameCharges(LinkedSaleBasis other)=>AllocatedCharges.Count==other.AllocatedCharges.Count &&
            AllocatedCharges.All(p=>other.AllocatedCharges.TryGetValue(p.Key,out var value) && p.Value.Equals(value));
    }

    private sealed record LinkedSalePostimage(LinkedSaleBasis Before,SqlServerKsContractScope.Scope? After)
    {
        internal string Digest=>SqlActSignatureCommand.Digest(new {Original=Before.Digest,After});
        internal void RequireBefore(SqlConnection conn,SqlTransaction tx,SqlFinancialGraphOriginal original,SqlTotalsArticleOriginal? transport=null)
        {
            if(!Before.Same(ReadLinkedSaleBasis(conn,tx,original,default,retainedCompanyFamily:Before.CompanyFamily,directTransport:transport)))
                throw new SqlWriteDependencyException("Изменились связанные КС, разделы или финансовые реквизиты книги.");
        }
        internal void RequireAfter(SqlConnection conn,SqlTransaction tx,SqlFinancialGraphOriginal original,
            SqlLinkedFinancialGraph.Snapshot expected,SqlTotalsArticleOriginal? transport=null)
        {
            var actual=ReadLinkedSaleBasis(conn,tx,original with {Graph=expected},default,retainedCompanyFamily:Before.CompanyFamily,directTransport:transport);
            if(Before.DirectTransportMasked!=actual.DirectTransportMasked || Before.LegalOwner!=actual.LegalOwner || Before.Native!=actual.Native ||
                !Before.Sections.SequenceEqual(actual.Sections) || !Before.SameCharges(actual) || !SameLegal(After,actual.Legal))
                throw new SqlWriteDependencyException("Не подтверждён юридический финансовый результат книги после журнала.");
        }
        internal LinkedSalePostimage Reverse()=>new(Before with {Legal=After},Before.Legal);
    }

    private static bool SameLegal(SqlServerKsContractScope.Scope? a,SqlServerKsContractScope.Scope? b) =>
        a is null ? b is null : b is not null && a.Storage is not null && b.Storage is not null &&
            SqlServerKsContractScope.MatchesGroupWrite(a,b);

    internal static LinkedSaleBasis ReadLinkedSaleBasis(SqlConnection conn,SqlTransaction tx,SqlFinancialGraphOriginal original,
        CancellationToken token,IReadOnlyList<long>? companyFamilyRoots=null,CompanyFamilySaleBasis? retainedCompanyFamily=null,bool estimateReplacement=false,SqlTotalsArticleOriginal? directTransport=null)
    {
        var owner=original.Identity;
        // A company-backed standalone component book needs the same
        // protected native family/range proof on export, before and after
        // DML, and its own inverse. Never substitute a later chosen cohort.
        var company=retainedCompanyFamily;
        if(companyFamilyRoots is not null)
        {
            if(company is not null)throw InvalidSaleExchange();
            company=CaptureCompanyFamilySaleBasis(conn,tx,original,companyFamilyRoots,token);
        }
        else company?.RequireCurrent(conn,tx,owner,token);
        if(!estimateReplacement && SqlSummaryPriceExchange.OnlyIndependentCompanyOwner(original) && company is null)
            throw InvalidSaleExchange();
        // Exact current source/link reader, not the broad price editor.
        if(original.SummaryLink is { } link)
        {
            var fresh=SqlFinancialGraphOriginal.ReadSummaryPlanIdentity(conn,tx,owner.ContractId,token);
            if(fresh.Identity!=owner || fresh.Link!=link)
                throw new SqlWriteDependencyException("Изменилось юридическое основание цен книги.");
        }
        else if((estimateReplacement && original.EstimateCells?SqlFinancialGraphOriginal.ReadEstimateCellIdentity(conn,tx,owner.ContractId,token):
            SqlFinancialGraphOriginal.ReadIdentity(conn,tx,owner.ContractId))!=owner)
            throw new SqlWriteDependencyException("Изменился исходный владелец цен книги.");
        var legalOwner=owner.StageOf is long full && owner.ParentKind is "main" or "dop"
            ? SqlFinancialGraphOriginal.ReadEstimateCellIdentity(conn,tx,full,token) : owner;
        if(legalOwner.AgreementId is >0 && legalOwner.Kind is not ("main" or "dop"))
            throw new SqlWriteDependencyException("Нет точного юридического владельца связанных цен.");
        SqlServerKsContractScope.Scope? scope=null;
        if(legalOwner is {Kind:"main" or "dop",AgreementId:>0})
        {
            scope=SqlServerKsContractScope.Read(conn,legalOwner.ContractId,32,token,tx,requireOverview:true);
            if(scope.Storage is null || scope.LegalAgreementId!=legalOwner.AgreementId ||
                scope.AgreementNumber!=(legalOwner.BaseNumber??legalOwner.Number)?.Trim())
                throw new SqlWriteDependencyException("Не подтверждён юридический состав КС-3.");
        }
        else if(estimateReplacement)
        {
            // Legacy independent MAIN/DS and KP use their actual native act
            // document scope; do not infer a modern legal agreement.
            scope=SqlServerKsContractScope.Read(conn,owner.ContractId,32,token,tx);
            if(!scope.Documents.Any(d=>d.Id==owner.ContractId))throw InvalidSaleExchange();
        }
        var sections=ReadLinkedSaleSections(conn,tx,original.Graph,token);
        var absent=SqlWriteValue.From(null);
        var charges=(scope?.Acts??[]).Where(a=>!a.Signed && (a.SmrBySystem || a.SectionAmountsJson.Length!=0))
            .ToDictionary(a=>a.Id,_=>(Smr:absent,Transport:absent));
        if(directTransport is not null && (company is not null || estimateReplacement ||
            !SqlTotalsArticleCommand.SupportsDirectLegalMixedTransport(directTransport,original)))throw InvalidSaleExchange();
        // Existing legal SQL masks only these two exact owner header fields;
        // amount is already masked by the complete graph. The separate
        // typed native transport proof accounts for every value.
        var mask=directTransport is null?Array.Empty<SqlWriteChange>():
            new[]{new SqlWriteChange(directTransport.Target(SqlTotalsArticle.TransportCost),directTransport.Value(SqlTotalsArticle.TransportCost),directTransport.Value(SqlTotalsArticle.TransportCost)),
                new SqlWriteChange(directTransport.TransportNoteTarget,directTransport.TransportNote!,directTransport.TransportNote!)};
        var native=SqlStageTargetCommand.ReadArticleFinancialWitness(conn,tx,owner.StageOf??owner.ContractId,
            legalOwner,mask,token,saleGraph:original.Graph,saleCharges:charges.Count==0?null:charges);
        return new(original,legalOwner,scope,sections,native,
            new System.Collections.ObjectModel.ReadOnlyDictionary<long,(SqlWriteValue Smr,SqlWriteValue Transport)>(charges))
            {CompanyFamily=company,DirectTransportMasked=directTransport is not null};
    }

    private static IReadOnlyList<SaleSection> ReadLinkedSaleSections(SqlConnection conn,SqlTransaction tx,
        SqlLinkedFinancialGraph.Snapshot graph,CancellationToken token)
    {
        // Only the graph's exact system ranks are missing from the old
        // scalar graph. Reuse the native section validator, no row DML.
        using var cmd=new SqlCommand("""
            SELECT TOP(@limit) s.id,s.contract_id,s.parent_id,s.[order]
            FROM dbo.systems s JOIN dbo.contracts c ON c.id=s.contract_id
            WHERE c.id=@owner OR c.stage_of=@owner ORDER BY s.contract_id,s.[order],s.id;
            """,conn,tx);
        cmd.Parameters.Add("@limit",SqlDbType.Int).Value=EstimateDragPlan.MaxPositions+1;
        cmd.Parameters.Add("@owner",SqlDbType.BigInt).Value=graph.OwnerId;
        using var cancel=SqlReadCancellation.Register(cmd,token);
        using var r=SqlReadCancellation.ExecuteReader(cmd,token);
        var rows=new List<SaleSection>();
        var ids=graph.Cells.Keys.Where(k=>k is {Entity:SqlWriteEntity.System,Field:"contract_id"}).Select(k=>k.Id).ToHashSet();
        while(r.Read())
        {
            token.ThrowIfCancellationRequested();
            var id=SqlInteger.ReadInt64(r,0);var owner=SqlInteger.ReadInt64(r,1);
            if(rows.Count>=EstimateDragPlan.MaxPositions || !ids.Remove(id) || r.IsDBNull(3) ||
                !graph.Cells[new(SqlWriteEntity.System,id,"contract_id")].MatchesNative(owner))
                throw new SqlWriteDependencyException("Нет полного исходного порядка разделов книги.");
            rows.Add(new(id,owner,r.IsDBNull(2)?null:SqlInteger.ReadInt64(r,2),SqlInteger.ReadInt32(r,3)));
        }
        if(ids.Count!=0 || r.NextResult()) throw new SqlWriteDependencyException("Изменился состав разделов книги.");
        foreach(var group in rows.GroupBy(s=>s.Contract))
            _=SqlActExtraCommand.NativeDeletionHierarchyEvidence(group.Select(s=>new SqlActExtraCommand.DeletionSection(
                s.Id,s.Parent,s.Order)).ToArray(),group.Select(s=>s.Id).ToHashSet());
        return rows.AsReadOnly();
    }

    internal static SqlServerKsContractScope.Scope? ProjectLinkedSaleLegal(LinkedSaleBasis basis,SqlLinkedFinancialGraph.Snapshot after,
        bool allowReplacementSmrCorrection=false)
    {
        var before=basis.Original.Graph;
        var changes=SqlLinkedFinancialGraph.Changes(before,after);
        var acts=changes.Where(c=>c.Target is {Entity:SqlWriteEntity.ActLine,Field:"price"})
            .Select(c=>(long)before.Cells[new(SqlWriteEntity.ActLine,c.Target.Id,"act_id")].Value!).ToHashSet();
        var correctedSmr=allowReplacementSmrCorrection ? changes.Where(c=>c.Target is {Entity:SqlWriteEntity.Act,Field:"smr_amount"})
            .ToDictionary(c=>c.Target.Id) : new Dictionary<long,SqlWriteChange>();
        acts.UnionWith(correctedSmr.Keys);
        if(acts.Count==0) return basis.Legal;
        var scope=basis.Legal ?? throw new SqlWriteDependencyException("Нет юридического финансового состава изменяемых КС.");
        if(!acts.IsSubsetOf(scope.Acts.Select(a=>a.Id)) ||
            KsWorkspaceProjection.Build(scope.Acts).Any(g=>g.Acts.Any(a=>acts.Contains(a.Id)) && g.Acts.Any(a=>a.Signed)))
            throw new SqlWriteDependencyException("Книга затрагивает неподтверждённую или частично подписанную группу КС.");
        var ranks=basis.Sections.ToDictionary(s=>s.Id);
        var byAct=before.Cells.Where(p=>p.Key is {Entity:SqlWriteEntity.ActLine,Field:"act_id"})
            .ToLookup(p=>(long)p.Value.Value!,p=>p.Key.Id);
        SqlServerActs.ActInfo Project(SqlServerActs.ActInfo act)
        {
            if(!acts.Contains(act.Id)) return act;
            if(act.Signed) throw new SqlWriteDependencyException("Подписанная цена КС защищена.");
            var old=new List<SqlActExtraCommand.Line>();var next=new List<SqlActExtraCommand.Line>();
            var owners=new List<SqlActExtraCommand.AllocationOwner>();
            foreach(var id in byAct[act.Id])
            {
                SqlWriteValue V(SqlWriteEntity e,long i,string f)=>before.Cells.GetValueOrDefault(new(e,i,f))??
                    throw new SqlWriteDependencyException("Отсутствует исходная строка КС.");
                var pid=(long)V(SqlWriteEntity.ActLine,id,"position_id").Value!;
                var system=(long)V(SqlWriteEntity.Position,pid,"system_id").Value!;
                if(!ranks.TryGetValue(system,out var rank) || rank.Contract!=act.ContractId)
                    throw new SqlWriteDependencyException("Строка КС принадлежит другому договору.");
                var line=new SqlActExtraCommand.Line(id,pid,(double)V(SqlWriteEntity.ActLine,id,"qty").Value!,"",
                    (double)V(SqlWriteEntity.ActLine,id,"price").Value!,(double)V(SqlWriteEntity.ActLine,id,"work_price").Value!);
                old.Add(line);next.Add(line with {Price=(double)after.Cells[new(SqlWriteEntity.ActLine,id,"price")].Value!});
                owners.Add(new(pid,system,rank.Order));
            }
            if(old.Count!=act.Lines || old.Select(l=>l.PositionId).Distinct().Count()!=old.Count ||
                KsQuantityPreview.ReplaceMaterials(act,old.Select(l=>(l.Qty,l.Price)),next.Select(l=>(l.Qty,l.Price)),true) is not decimal materials)
                throw new SqlWriteDependencyException("Не подтверждён исходный материал КС для цены книги.");
            var smrAmount=act.Smr;
            if(correctedSmr.TryGetValue(act.Id,out var correction))
            {
                // Only plain positional draft charges were recalculated by
                // the old replacement. Allocated/header shares need a
                // different complete native write, not a scalar correction.
                decimal NativeSmr(SqlWriteValue value)=>value.Value switch
                {
                    null=>0m,
                    double amount when double.IsFinite(amount)=>Money.FromDouble(amount),
                    _=>throw InvalidSaleExchange()
                };
                if(act.ContractId!=before.OwnerId || act.SmrBySystem || act.SectionAmountsJson.Length!=0 ||
                    !before.Cells[new(SqlWriteEntity.Contract,act.ContractId,"smr_mode")].MatchesNative("pos") ||
                    NativeSmr(correction.Expected)!=act.Smr || correction.Desired.Value is not double)
                    throw new SqlWriteDependencyException("Не подтверждён собственный пересчёт позиционного СМР черновика.");
                smrAmount=NativeSmr(correction.Desired);
            }
            if(act.SmrBySystem || act.SectionAmountsJson.Length!=0)
            {
                var systems=basis.Sections.Where(s=>s.Contract==act.ContractId).Select(s=>s.Id).ToHashSet();
                var positional=before.Cells[new(SqlWriteEntity.Contract,act.ContractId,"smr_mode")].MatchesNative("pos");
                var mapped=owners.OrderBy(o=>o.PositionId).ToArray();
                if(!basis.AllocatedCharges.TryGetValue(act.Id,out var native) ||
                    native.Smr.Value is not double smr || native.Transport.Value is not double transport ||
                    KsFinancialPolicy.NativeDecimal(smr)!=act.Smr || KsFinancialPolicy.NativeDecimal(transport)!=act.Transport ||
                    !SqlActExtraCommand.ExactPayableAllocation(act.SectionAmountsJson,act.SmrBySystem,positional,systems,act.Smr,act.Transport) ||
                    SqlActExtraCommand.ResolvePayableShares(old.OrderBy(l=>l.PositionId).ToArray(),mapped,systems,act,null,positional) is null ||
                    SqlActExtraCommand.ResolvePayableShares(next.OrderBy(l=>l.PositionId).ToArray(),mapped,systems,act,null,positional) is null)
                    throw new SqlWriteDependencyException("Не подтверждено распределение начислений КС при изменении цены.");
            }
            var amounts=KsFinancialPolicy.Calculate(materials,smrAmount,act.Transport,act.Pnr,act.VatRate,act.VatOnTop,
                act.GrossAdjustmentCents,act.DiscountPercent,act.ManualTotalCents);
            return SqlActExtraCommand.PayableLegalProof.FinancialPostimage(act,act.Lines,amounts);
        }
        var result=scope with {Acts=scope.Acts.Select(Project).ToArray()};
        try { KsExplicitGroups.RequireSignedHistoryUnchanged(scope,result); }
        catch(InvalidOperationException ex) { throw new SqlWriteDependencyException(ex.Message); }
        return result;
    }

    internal static SqlFinancialGraphCommand CreateLinkedSummarySaleExchange(SqlSummaryPriceExchange.Source source,
        IReadOnlyDictionary<long,string> inputs,Guid operation,Guid session)
    {
        if(source.LinkedSale is not { } basis || source.IsPlan || source.Transport is not null ||
            !SqlSummaryPriceExchange.MatchesLinkedSaleRows(source,basis.Original,inputs))
            throw new SqlWriteDependencyException("Не подтверждён состав связанных цен книги.");
        var command=CreateCellsCore(basis.Original,"price",inputs,operation,session,nullActPriceIsZero:true,
            preserveLiteralFormulaMap:true,linkedSaleBasis:basis);
        RequireExchangeGraph(command,source);
        return command;
    }
}
