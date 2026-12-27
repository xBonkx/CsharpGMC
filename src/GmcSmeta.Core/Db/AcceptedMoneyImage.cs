using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

// Immutable display delta. Never advance an editor original, cursor or receipt from this object.
internal sealed partial record AcceptedMoneyImage(EstimateDocument Basis, EstimateDocument Document,
    IReadOnlyDictionary<long, (EstimateRow Before, EstimateRow After)> Positions,
    IReadOnlyList<(EstimateRow Before, EstimateRow After)> Sections, SqlWriteChange[] Changes)
{
    // Composition retains the actual first postimage. Project the direct header fields once and
    // the addressed row once: do not infer a mixed change from equal display decimals.
    private AcceptedMoneyImage? Prefix { get; init; }

    // Display and native header must agree at the exact shared checkpoint.
    // Percent is a checked dependency of the projection, not a second write.
    internal static bool MatchesMixedMode(EstimateDocument source,SqlTotalsArticleOriginal native,SqlTotalsArticle kind) =>
        SqlTotalsArticlePolicy.AllowsMixedRootMode(kind,source.SmrMode) && native.SmrMode.MatchesNative(source.SmrMode) &&
        (source.SmrMode!="percent" || Decode(native.Value(SqlTotalsArticle.SmrPercent),out var percent) &&
            (percent ?? 0m)==source.SmrPercent && source.Totals.Smr==Totals.PercentSmr(source.Totals.Materials,source.SmrPercent));

    private bool MatchesMixedHeaderMode(SqlTotalsArticleOriginal native,SqlTotalsArticle kind) =>
        kind==SqlTotalsArticle.SmrPercent
            ? MatchesMixedMode(Basis,native,kind) && ArticleValues is {} values &&
                values[(int)kind] is decimal next && Document.SmrPercent==next &&
                Document.Totals.Smr==Totals.PercentSmr(Document.Totals.Materials,next)
            : MatchesMixedMode(Document,native,kind);

    // Only the exact immutable image may retain the sparse positional/system proof.
    // A header continuation must not calculate the same proof again or borrow a stale snapshot.
    private (SqlFinancialArticleSnapshot Source,EstimateDocument Basis,EstimateDocument Document,
        IReadOnlyDictionary<long,(EstimateRow Before,EstimateRow After)> Positions,SqlWriteChange[] Changes)? MixedRootProof { get; init; }
    private bool RequiresDerivedRootProof => Document.SmrMode is ("pos" or "systems");
    // A real warm native source is authoritative in ALL SMR modes. The
    // former sum/percent shortcut skipped exact expected FLOAT evidence.
    internal AcceptedMoneyImage? WithVerifiedMixedRoot(SqlFinancialArticleSnapshot? source,CancellationToken token) =>
        source is {} financial ? financial.MatchesRootImage(this,Prefix?.Document ?? Basis,token)
            ? this with {MixedRootProof=(financial,Basis,Document,Positions,Changes)} : null
            : RequiresDerivedRootProof ? null : this;
    private bool HasMixedRootProof(SqlTotalsArticleOriginal original) =>
        MixedRootProof is {} proof ? ReferenceEquals(proof.Source.Original,original) &&
            ReferenceEquals(proof.Basis,Basis) && ReferenceEquals(proof.Document,Document) &&
            ReferenceEquals(proof.Positions,Positions) && ReferenceEquals(proof.Changes,Changes)
            : !RequiresDerivedRootProof;

    internal AcceptedMoneyImage? WithRootLiteral(EstimateDocument result, SqlWritePreparedCommand input,CancellationToken token,
        SqlFinancialArticleSnapshot? financial=null) => WithRootLiterals(result,[input],token,financial);

    // Independent roots use the unchanged header image and the same ordinary
    // row-map reduction, whether their native receipts surround the article or not.
    internal AcceptedMoneyImage? WithRootLiterals(EstimateDocument result,IReadOnlyList<SqlWritePreparedCommand> inputs,CancellationToken token,
        SqlFinancialArticleSnapshot? financial=null)
    {
        if (!SqlTotalsArticlePolicy.FitsMixedRootSeries(inputs.Count,Changes.Length) ||
            ArticleSource is not {} native || !HasArticles ||
            Positions.Count!=0 || !ReferenceEquals(Basis.Rows,Document.Rows) ||
            Changes.Select(c=>c.Target).Distinct().Count()!=Changes.Length ||
            Changes.Any(c=>c.Target.Entity!=SqlWriteEntity.Contract ||
                !SqlTotalsArticlePolicy.TryFindMixedRootArticle(c.Target.Field,out var kind) ||
                inputs.Count+Changes.Length>2 && kind==SqlTotalsArticle.SmrPercent ||
                !SqlTotalsArticlePolicy.IsMixedRootPostimage(kind,c.Desired) ||
                c.Expected.Equals(c.Desired) || !MatchesMixedHeaderMode(native,kind)) ||
            result.Totals.Pnr!=Document.Totals.Pnr || result.Totals.Transport!=Document.Totals.Transport ||
            result.SmrMode!=Document.SmrMode || result.SmrPercent!=Document.SmrPercent ||
            (Document.SmrMode=="percent" && result.Totals.Smr!=Totals.PercentSmr(result.Totals.Materials,Document.SmrPercent) ||
                Document.SmrMode is ("sum" or "systems") && result.Totals.Smr!=Document.Totals.Smr)) return null;
        var ids=new HashSet<long>();
        foreach(var input in inputs)
        {
            if (input.Adapter is not SqlPurchasePriceKeyCommand number || !ReferenceEquals(number.Intent,input.Intent) ||
                number.ProjectLiteralEstimateNumber() is not {} scalar || input.Intent.Changes is not [_,{Target.Field:"qty" or "price"} change] ||
                change.Target.Field!=SqlPositionNumericPolicy.Column(scalar.Field) || !ids.Add(scalar.PositionId)) return null;
        }
        if (Create(Document,result,inputs.Select(i=>i.Intent.Changes).ToArray(),token) is not {} rows ||
            !ids.SetEquals(rows.Positions.Keys)) return null;
        var composed=rows with {Prefix=this,Basis=this.Basis};
        if (financial is not null && !ReferenceEquals(financial.Original,native)) return null;
        return composed.WithVerifiedMixedRoot(financial,token);
    }

    // The opposite arrival: the already prepared root image remains the first
    // postimage. Project only the independent article on its exact header.
    internal AcceptedMoneyImage? WithMixedArticle(SqlTotalsArticleOriginal native,SqlWritePreparedCommand input) =>
        WithMixedArticles(native,[input]);

    // Root first, then the bounded number of distinct direct article edits. Fold the actual
    // native intents into one immutable header; never seed B from A's formatted tile.
    private bool HasIndependentLiteralRoots => Positions.Count is (1 or 2) && Changes.Length==Positions.Count &&
        Changes.All(c=>c.Target.Entity==SqlWriteEntity.Position && c.Target.Field is ("qty" or "price")) &&
        Changes.Select(c=>c.Target.Id).Distinct().Count()==Positions.Count;

    internal int MixedArticleCount => ArticleValues is not null ? Changes.Length :
        Prefix is {ArticleValues:not null} header ? header.Changes.Length : 0;

    internal bool OwnsMixedHeaderPrefix(IEnumerable<SqlWritePreparedCommand> inputs)
    {
        var header=ArticleValues is not null ? this : Prefix is {ArticleValues:not null} prior ? prior : null;
        return header is null || header.Changes.SequenceEqual(inputs.Take(header.Changes.Length).SelectMany(a=>a.Intent.Changes));
    }

    // Fold only real direct header intents, with the exact native preimage.
    // Every order shares the same accumulator, including a returned prefix.
    private SqlWriteChange[]? ExtendMixedHeaders(SqlTotalsArticleOriginal native,IReadOnlyList<SqlWriteChange> prior,
        IReadOnlyList<SqlWritePreparedCommand> inputs)
    {
        if (inputs.Count==0 || !SqlTotalsArticlePolicy.FitsMixedRootSeries(Positions.Count,prior.Count+inputs.Count)) return null;
        var count=prior.Count+inputs.Count;
        var kinds=new HashSet<SqlTotalsArticle>();
        var changes=new List<SqlWriteChange>(count);
        bool Add(SqlWriteChange change)
        {
            if (!SqlTotalsArticlePolicy.TryFindMixedRootArticle(change.Target.Field,out var kind) ||
                native.Target(kind)!=change.Target || !native.Value(kind).Equals(change.Expected) ||
                !MatchesMixedMode(Document,native,kind) || !kinds.Add(kind) ||
                Positions.Count+count>2 && kind==SqlTotalsArticle.SmrPercent ||
                change.Expected.Equals(change.Desired) || !SqlTotalsArticlePolicy.IsMixedRootPostimage(kind,change.Desired)) return false;
            changes.Add(change); return true;
        }
        foreach(var change in prior) if(!Add(change)) return null;
        foreach(var input in inputs)
        {
            if (input.Adapter is not SqlTotalsArticleCommand article || !ReferenceEquals(article.Intent,input.Intent) ||
                input.Intent.Changes is not [var change] || !SqlTotalsArticlePolicy.TryFindMixedRootArticle(change.Target.Field,out var kind) ||
                !article.CanPrecedeArticle(kind,native,input.Intent.ClientSessionId,mixedRoot:true) || !Add(change)) return null;
        }
        return changes.ToArray();
    }

    internal AcceptedMoneyImage? WithMixedArticles(SqlTotalsArticleOriginal native,IReadOnlyList<SqlWritePreparedCommand> inputs)
    {
        if (HasArticles || !HasIndependentLiteralRoots || !HasMixedRootProof(native) ||
            ExtendMixedHeaders(native,[],inputs) is not {} changes) return null;
        var changesPercent=changes.Any(c=>c.Target.Field==SqlTotalsArticlePolicy.Column(SqlTotalsArticle.SmrPercent));
        var percentHeader=changesPercent ? native.ProjectPercentHeader(Document,changes) : null;
        if (changesPercent && percentHeader is null || FromArticles(Document,native,changes,percentHeader) is not {} header) return null;
        return header with {Prefix=this,Basis=Basis,Positions=Positions,Sections=Sections};
    }

    internal AcceptedMoneyImage? WithFollowingMixedArticle(SqlTotalsArticleOriginal native,SqlWritePreparedCommand input) =>
        WithFollowingMixedArticles(native,[input]);

    // A prepared root/header frame may come back to Totals with one/two roots
    // and one/two earlier headers. Preserve those exact root deltas and their
    // financial proof; all further headers again use the same common fold.
    internal AcceptedMoneyImage? WithFollowingMixedArticles(SqlTotalsArticleOriginal native,IReadOnlyList<SqlWritePreparedCommand> inputs)
    {
        if (Prefix is not {ArticleSource:{} source,ArticleValues:not null} prior || ArticleValues is not null ||
            !ReferenceEquals(source,native) || !HasIndependentLiteralRoots || !HasMixedRootProof(native) ||
            ExtendMixedHeaders(native,prior.Changes,inputs) is not {} changes ||
            FromArticles(prior.Basis,native,changes) is not {} header) return null;
        var totals=Totals.WithClientArticles(Document.Totals with {Smr=Document.SmrMode=="sum" ? header.Document.Totals.Smr : Document.Totals.Smr},
            Document.VatTop,header.Document.Totals.Transport,header.Document.Totals.Pnr);
        return this with {Prefix=header,Document=Document with {Totals=totals,Statistics=EstimateReader.Statistics(totals)},MixedRootProof=null};
    }

    private SqlTotalsArticleOriginal? ArticleSource { get; init; }
    private decimal?[]? ArticleValues { get; init; }
    private Dictionary<long,(string Name,int? Parent)>? SmrSections { get; init; }

    private bool MatchesSections<T>(IReadOnlyList<T> rows, Func<T,(long Id,string Name,bool IsSub,long? Parent)> identity,
        CancellationToken token)
    {
        if (SmrSections is not { } expected) return true;
        if (rows.Count!=expected.Count) return false;
        var seen=new HashSet<long>();
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            var (id,name,sub,parent)=identity(row);
            if (!expected.TryGetValue(id,out var section) || !seen.Add(id) || section.Name!=name ||
                sub!=section.Parent.HasValue || parent!=section.Parent) return false;
        }
        return true;
    }

    internal bool HasArticles => ArticleValues is not null || Prefix is not null;

    private SqlFinancialGraphCommand? DiscountWriter { get; init; }
    // A cold display is not a new edit basis. Even an unrelated commit at the same
    // site invalidates this exact version; a different server/database may have the same number.
    internal bool OwnsColdCheckpoint(SqlWritePreparedCommand writer,EstimateDocument source,string nonce,Guid session,
        SqlWriteFeedCursor floor,IReadOnlySet<string>? kinds,SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint) =>
        (DiscountWriter is {PriceDiscountSmrMode:"sum" or "pos" or "systems" or "percent"} graph && ReferenceEquals(writer.Adapter,graph) &&
            ReferenceEquals(writer.Intent,graph.Intent) && graph.Original.Identity.ContractId==source.ContractId &&
            graph.FixtureNonce==nonce && graph.Original.Identity.ProtocolEpoch==floor.ProtocolEpoch ||
            DiscountWriter is null && MaterialFactsWriter is { } fact && ReferenceEquals(writer,fact) && writer.FixtureNonce==nonce) &&
        ReferenceEquals(Basis,source) && !source.Locked && writer.Intent.ClientSessionId==session &&
        writer.Intent.ProtocolEpoch==floor.ProtocolEpoch &&
        checkpoint.MatchesDisplayFloor(floor,kinds) && kinds?.Contains(writer.Intent.Kind)==true && FactCheckpointMatches(nonce,session,floor,kinds);

    // The Materials row actually linked by the accepted fixed-discount frame. A cost_note
    // is not a price dependency; this does not authorize an edit to either monetary field.
    internal bool IsDiscountedMaterialSale(CostMaterialsPosition source,CostMaterialsPosition? shown)
    {
        if (shown is null || DiscountWriter is not {PriceDiscountSmrMode:"sum"} graph ||
            graph.Original.Identity is not {Kind:"kp",Schema32Fixture:true,Locked:false,StageOf:null,CompanyId:null,AgreementId:null,BaseContractId:null} ||
            source is not {ParentId:null,Work:false,IsAreaSummary:false,NativeSaleInputs:{} raw} ||
            !Positions.TryGetValue(source.Id,out var pos) || pos.Before.IsSub || pos.Before.OutOfKp ||
            pos.Before.ParentPositionId.HasValue || pos.Before.IsAreaSummary || pos.Before.SystemId!=source.SystemId ||
            pos.Before.Name!=source.Name || pos.Before.Unit!=source.Unit || pos.Before.Price!=source.Price ||
            pos.Before.Qty!=source.Qty || pos.Before.PurchasePrice!=source.Plan || pos.Before.Price==pos.After.Price ||
            pos.After!=(pos.Before with {Price=pos.After.Price,Amount=pos.After.Amount}) ||
            shown!=(source with {Price=pos.After.Price})) return false;
        var price=new SqlWriteTarget(SqlWriteEntity.Position,source.Id,"price");
        var qty=new SqlWriteTarget(SqlWriteEntity.Position,source.Id,"qty");
        return graph.Original.Graph.Cells.TryGetValue(qty,out var count) && count.MatchesNative(raw.Qty) &&
            graph.ExpectedGraph.Cells.TryGetValue(qty,out var terminal) && count.Equals(terminal) &&
            Changes.Any(c=>c.Target==price && c.Expected.MatchesNative(raw.Price) &&
                graph.ExpectedGraph.Cells.TryGetValue(price,out var actual) && actual.Equals(c.Desired) &&
                Decode(actual,out var value) && value==shown.Price);
    }

    // A price-discount digest contains every financial cell, not cost_note. Do not
    // grant the next admission by comparing displayed text or disjoint row numbers alone.
    internal bool AllowsMaterialNote(SqlWritePreparedCommand prefix,SqlWritePreparedCommand next,SqlNoteWriteBaseline original,
        CostMaterialsPosition? source=null,CostMaterialsPosition? shown=null)
    {
        if (DiscountWriter is not {PriceDiscountSmrMode:"sum"} graph || !ReferenceEquals(graph,prefix.Adapter) ||
            !ReferenceEquals(graph.Intent,prefix.Intent) || next.Adapter is not SqlSchema32NoteCommand {IsSingleMaterialNote:true} note ||
            !ReferenceEquals(note.Intent,next.Intent) || note.Nonce!=graph.FixtureNonce ||
            next.Intent.ClientSessionId!=prefix.Intent.ClientSessionId || next.Intent.ProtocolEpoch!=prefix.Intent.ProtocolEpoch ||
            original is not {Schema32Fixture:true,Field:"cost_note",NoteOwner:null,StageSourceId:null,ParentId:null,ComponentNumeric:false} ||
            original.ProtocolEpoch!=prefix.Intent.ProtocolEpoch || original.ContractId!=Basis.ContractId ||
            original.ObjectId!=graph.Original.Identity.ObjectId ||
            (Positions.ContainsKey(original.PositionId) ? source is null || source.Id!=original.PositionId ||
                source.CostNote!=(original.OriginalNote.Value as string ?? "") || !IsDiscountedMaterialSale(source,shown) : shown is not null) ||
            next.Intent.Changes is not [var change] || change.Target!=new SqlWriteTarget(SqlWriteEntity.Position,original.PositionId,"cost_note") ||
            !original.OriginalNote.Equals(change.Expected) || change.Expected.Equals(change.Desired) ||
            graph.Original.Graph.Cells.ContainsKey(change.Target) || graph.ExpectedGraph.Cells.ContainsKey(change.Target)) return false;
        // A shared owner is fine. No actual exclusive guard of the graph may intersect
        // the note (or vice versa). Probe from the small single-note plan, not the entire KP.
        if (shown is not null && next.DomainScope.Requests.Any(request=>prefix.DomainScope.TryGetMode(request.Key,out var mode) &&
            (request.Mode==SqlWriteLockMode.Exclusive || mode==SqlWriteLockMode.Exclusive))) return false;
        var before=graph.Original.Graph.Cells; var after=graph.ExpectedGraph.Cells;
        var fields=note.DirectInputDependencies(original).Append(new(change.Target,change.Expected)).ToArray();
        if (fields.Length!=next.Intent.Expectations.Count || !fields.All(f=>next.Intent.Expectations.Contains(f))) return false;
        // A physical note need not CAS its labels. Nevertheless this borrowed
        // financial display still proves all of its original shared graph fields.
        return before.ContainsKey(new(SqlWriteEntity.Position,original.PositionId,"system_id")) &&
            before.ContainsKey(new(SqlWriteEntity.Position,original.PositionId,"unit")) &&
            original.Dependencies(requireInEstimate:true).Append(new(change.Target,change.Expected))
                .All(f=>!before.TryGetValue(f.Target,out var value) ? !after.ContainsKey(f.Target) :
                value.Equals(f.Expected) && after.TryGetValue(f.Target,out var terminal) && terminal.Equals(value));
    }

    // A plan lives in the graph; an existing invoice cost does not. Admit only the
    // first actual invoice on an unchanged, ordinary leaf with matching native operands.
    internal bool AllowsFirstInvoice(SqlWritePreparedCommand prefix,SqlWritePreparedCommand next,
        SqlProcurementFieldOriginal fact,CostMaterialsPosition source,CostMaterialsPosition projected,SqlWriteValue nativePlan)
    {
        if (DiscountWriter is not {PriceDiscountSmrMode:"sum"} graph || !ReferenceEquals(graph,prefix.Adapter) ||
            !ReferenceEquals(graph.Intent,prefix.Intent) || graph.Original.Identity is not
                {Kind:"kp",Schema32Fixture:true,Locked:false,StageOf:null,CompanyId:null,AgreementId:null,BaseContractId:null} ||
            next.Adapter is not SqlProcurementFieldCommand {IsMaterialInvoiceFact:true,Field:SqlProcurementField.FactCost} writer ||
            !ReferenceEquals(writer.Intent,next.Intent) || writer.FixtureNonce!=graph.FixtureNonce ||
            next.Intent.ClientSessionId!=prefix.Intent.ClientSessionId || next.Intent.ProtocolEpoch!=prefix.Intent.ProtocolEpoch ||
            !SqlProcurementFieldCommand.IsMaterialInvoiceFactOriginal(fact) || fact.DocumentLocked || fact.Value.Value is not null ||
            fact.ProtocolEpoch!=prefix.Intent.ProtocolEpoch || fact.ContractId!=Basis.ContractId || fact.Identity.ObjectId!=graph.Original.Identity.ObjectId ||
            Positions.ContainsKey(source.Id) || source is not {ParentId:null,Work:false,IsAreaSummary:false,Fact:null,NativeSaleInputs:{} raw} ||
            fact.Identity.SystemId!=source.SystemId || fact.PositionId!=source.Id || fact.ProcurementId!=source.NativeProcurementId ||
            !fact.Identity.Name.MatchesNative(source.Name) || !fact.Identity.Unit.MatchesNative(source.Unit) ||
            next.Intent.AtomicGroupId is not null || next.Intent.Changes is not [var c] || c.Target!=fact.Target("cost_price") ||
            !c.Expected.Equals(fact.Value) || !Decode(c.Desired,out var amount) || amount is not >0 ||
            projected!=(source with {Fact=amount}) || graph.Original.Graph.Cells.ContainsKey(c.Target) || graph.ExpectedGraph.Cells.ContainsKey(c.Target) ||
            next.DomainScope.Requests.Any(req=>prefix.DomainScope.TryGetMode(req.Key,out var mode) &&
                (req.Mode==SqlWriteLockMode.Exclusive || mode==SqlWriteLockMode.Exclusive))) return false;
        var before=graph.Original.Graph.Cells; var after=graph.ExpectedGraph.Cells;
        var plan=new SqlWriteTarget(SqlWriteEntity.Position,source.Id,"purchase_price");
        bool Literal(SqlLinkedFinancialGraph.Snapshot snapshot) =>
            SqlLinkedFinancialGraph.OrdinarySaleRows.MatchesRow(snapshot,source.SystemId,source.Id,raw.Qty,raw.Price);
        var deps=fact.Dependencies().Append(new(c.Target,c.Expected)).Distinct().ToArray();
        return Literal(graph.Original.Graph) && Literal(graph.ExpectedGraph) &&
            before.TryGetValue(plan,out var oldPlan) && after.TryGetValue(plan,out var newPlan) && nativePlan.Equals(oldPlan) &&
            nativePlan.Equals(newPlan) && Decode(nativePlan,out var cost) && cost==source.Plan &&
            deps.Length==next.Intent.Expectations.Count && deps.All(d=>next.Intent.Expectations.Contains(d) &&
                (!before.TryGetValue(d.Target,out var v) ? !after.ContainsKey(d.Target) :
                    d.Expected.Equals(v) && after.TryGetValue(d.Target,out var end) && end.Equals(v)));
    }

    // Fold the FIFO in native order. Repeated articles must consume the exact prior desired value.
    internal static AcceptedMoneyImage? FromArticles(EstimateDocument basis, SqlTotalsArticleOriginal original,
        IEnumerable<SqlWriteChange> changes, EstimateDocument? preparedHeader = null,SqlServerCostTotals.OwnedTotals? companyRead=null,string? nonce=null)
    {
        if (basis.Locked || basis.MoneyFromStages || original.ContractId != basis.ContractId || original.Locked.Value is not false ||
            !original.Schema32Fixture || original.StageGroup ||
            original.LegalOwner is not null && (!SqlTotalsArticleCommand.CompanyClientReadback(original) || preparedHeader is not null ||
                companyRead?.HasOwnHeaderBasis(nonce)!=true || !ReferenceEquals(companyRead.Original,original) || companyRead.Document!=basis.Totals) ||
            !original.Form.MatchesNative(basis.Form) || original.SmrMode.Value as string != basis.SmrMode) return null;
        var native = SqlTotalsArticlePolicy.Articles.Select(original.Value).ToArray();
        var values = new decimal?[native.Length];
        foreach (var article in SqlTotalsArticlePolicy.Articles)
            if (!Decode(native[(int)article], out values[(int)article])) return null;
        decimal V(SqlTotalsArticle a) => values[(int)a] ?? 0m;
        var before = basis.Totals;
        if (before.Pnr != V(SqlTotalsArticle.PnrAmount) || before.Transport != V(SqlTotalsArticle.TransportAmount)) return null;
        var smr = before.Smr;
        var inputs = changes.ToArray();
        if (inputs.Length == 0) return null;
        foreach (var c in inputs)
        {
            if (!SqlTotalsArticlePolicy.TryFind(c.Target.Field, out var a) || c.Target != original.Target(a) ||
                !native[(int)a].Equals(c.Expected) || original.LegalOwner is not null && !SqlTotalsArticleCommand.CompanyArticle(original,a) || a == SqlTotalsArticle.SmrPercent && preparedHeader is null ||
                a == SqlTotalsArticle.SmrAmount && (basis.SmrMode != "sum" || V(a) != smr) ||
                !Decode(c.Desired, out values[(int)a])) return null;
            native[(int)a] = c.Desired;
            if (a == SqlTotalsArticle.SmrAmount) smr = V(a);
        }
        var totals = preparedHeader?.Totals ?? Totals.WithClientArticles(before with { Smr = smr }, basis.VatTop,
            V(SqlTotalsArticle.TransportAmount), V(SqlTotalsArticle.PnrAmount));
        if (totals.Id != basis.ContractId || totals.Transport != V(SqlTotalsArticle.TransportAmount) ||
            totals.Pnr != V(SqlTotalsArticle.PnrAmount) || totals.Materials != before.Materials ||
            original.LegalOwner is not null && companyRead?.HeaderBasis?.MatchesCompanyArticleDisplay(totals,totals.Transport,totals.Pnr)!=true) return null;
        var doc = preparedHeader ?? basis with { Totals = totals, Statistics = EstimateReader.Statistics(totals) };
        return new(basis, doc, new Dictionary<long, (EstimateRow, EstimateRow)>(), [], inputs) { ArticleValues = values, ArticleSource = original,CompanyArticleHeader=original.LegalOwner is null?null:companyRead!.HeaderBasis };
    }

    private SqlFinancialArticleSnapshot? CompanyArticleHeader { get; init; }
    internal bool HasCompanyArticles=>CompanyArticleHeader is not null;

    internal CostTotalsData TotalsView(CostTotalsData source, CostSummaryAmounts.Snapshot amounts) =>
        FinishTotals(SqlServerCostTotals.ApplyFinancialAmounts(source, amounts.Amounts, Document.Totals, amounts.NoCost));

    private bool ChangesArticle(SqlTotalsArticle article)
    {
        var field=SqlTotalsArticlePolicy.Column(article);
        return Changes.Any(c=>c.Target.Field==field);
    }

    private CostTotalsData FinishTotals(CostTotalsData next)
    {
        if (!HasArticles) return next;
        // The article may be before or after the root image. Its native
        // cost remains on that article image, not the derived material sum.
        var articles=ArticleValues is not null ? this : Prefix;
        if (articles is {ArticleValues:{} values})
            foreach (var a in SqlTotalsArticlePolicy.Articles)
                if (SqlTotalsArticlePolicy.ExpenseLine(a) is {} key && articles.ChangesArticle(a))
                    next=next.WithExpense(key,values[(int)a]);
        return next.WithClientLines(k => k switch
        {
            "pnr" => Document.Totals.Pnr, "trans" => Document.Totals.Transport, _ => null
        });
    }

    // Header edits cannot change membership, purchase costs or the missing-cost count. The
    // authoritative warm seven-line snapshot already holds those exact Summary aggregates.
    // Bind both native publications and the unchanged row collection; never lend an edit original.
    internal CostTotalsData? WarmArticleTotals(SqlServerCostTotals.OwnedTotals read,SqlWriteFeedCursor floor)
    {
        var before=Basis.Totals; var data=read.Totals;
        if (ArticleSource is not {} source || !HasArticles || Positions.Count!=0 || Sections.Count!=0 ||
            !ReferenceEquals(Basis.Rows,Document.Rows) || !ReferenceEquals(Basis.PositionsInOrder,Document.PositionsInOrder) ||
            Changes.Any(c=>c.Target.Entity!=SqlWriteEntity.Contract || c.Target.Id!=Basis.ContractId ||
                !SqlTotalsArticlePolicy.TryFind(c.Target.Field,out _)) ||
            read.HistoryLost || !read.Cursor.IsSameCompletedCheckpoint(floor) ||
            !read.EnabledKinds.Contains(SqlTotalsArticleCommand.FixtureKind) ||
            read.Original is not {Locked.Value:false,StageGroup:false,LegalOwner:null} native || !source.SameIdentity(native) ||
            source.ProtocolEpoch!=floor.ProtocolEpoch || !source.SmrMode.Equals(native.SmrMode) ||
            SqlTotalsArticlePolicy.Articles.Any(a=>!source.Value(a).Equals(native.Value(a))) ||
            read.Document!=before || data.Locked || data.VatTop!=Basis.VatTop || data.VatRate!=before.VatRate ||
            data.Vat!=SqlServerCostTotals.DisplayVat(before,data.VatTop) || data.Total!=before.Total || data.DiscountPercent!=before.DiscountPercent ||
            data.Lines is not [{Key:"mat",Cost:decimal material} m,{Key:"smr",Cost:decimal work} s,
                {Key:"pnr"} p,{Key:"trans"} t,{Key:"consumables"},{Key:"other"},{Key:"reserve"}] ||
            m.Sell!=before.Materials || s.Sell!=before.Smr || p.Sell!=before.Pnr || t.Sell!=before.Transport ||
            SqlTotalsArticlePolicy.Articles.Any(a=>SqlTotalsArticlePolicy.ExpenseLine(a) is {} key &&
                ChangesArticle(a) && !data.MatchesShownArticle(key,"cost",native.Value(a)))) return null;
        return FinishTotals(SqlServerCostTotals.ApplyFinancialAmounts(data,material,work,Document.Totals,data.NoCost));
    }

    // One bounded position family for both admission and reduction. A positional
    // discount can change only the work units when the material prices round back.
    internal static int? DiscountAnchor(SqlFinancialGraphCommand.DiscountPriceDisplay display)
    {
        const int limit=SqlPurchasePriceKeyCommand.MaxInteractivePurchaseMembers;
        var mode=display.Command.PriceDiscountSmrMode;
        if (display.Prices.Count>limit ||
            (mode=="pos" ? display.WorkPrices.Count is 0 or >limit ||
                display.Prices.Count!=0 && display.WorkPrices.Keys.Any(id=>!display.Prices.ContainsKey(id)) : display.WorkPrices.Count!=0) ||
            (mode=="systems" ? display.Sections is not {Count:>0 and <=limit} : display.Sections is not null)) return null;
        return display.Prices.Count>0 ? display.Prices.Keys.First() : mode=="pos" ? display.WorkPrices.Keys.First() : null;
    }

    // Display-only; never used to authorize a write to either the price or work-price field.
    internal bool WorkUnitsOnly { get; private init; }

    // Split only the exact prepared discount. Position price/work_price changes use the
    // ordinary reducer; contract/section SMR has already been calculated by its graph.
    internal static AcceptedMoneyImage? FromSmrDiscount(EstimateDocument basis,
        SqlFinancialGraphCommand command, SqlFinancialGraphCommand.DiscountPriceDisplay display, CancellationToken token)
    {
        var mode=command.PriceDiscountSmrMode;
        if (!ReferenceEquals(command,display.Command) || !ReferenceEquals(basis,display.Source) ||
            mode is not ("sum" or "pos" or "systems" or "percent") || mode!=basis.SmrMode || basis.RoundRows!=true ||
            DiscountAnchor(display) is null || command.Original.Identity.ContractId != basis.ContractId) return null;
        var positions=new List<SqlWriteChange>(display.Prices.Count+display.WorkPrices.Count);
        var header=new SqlWriteTarget(SqlWriteEntity.Contract,basis.ContractId,"smr_amount");
        bool sawHeader=false, sawSystem=false;
        foreach (var c in command.Intent.Changes)
        {
            token.ThrowIfCancellationRequested();
            if (c.Expected.Equals(c.Desired)) continue;
            if (!Decode(c.Expected,out var old) || !Decode(c.Desired,out var next) ||
                !command.Original.Graph.Cells.TryGetValue(c.Target,out var before) || !c.Expected.Equals(before) ||
                !command.ExpectedGraph.Cells.TryGetValue(c.Target,out var after) || !c.Desired.Equals(after)) return null;
            if (c.Target == header)
            {
                if (sawHeader || mode is "systems" or "percent" || old is null || next is null ||
                    mode=="sum" && (old!=basis.Totals.Smr || next!=display.Money.Totals.Smr)) return null;
                // pos also writes this hidden scalar; its value is NOT the displayed work total.
                sawHeader=true;
            }
            else if (mode=="systems" && c.Target is { Entity:SqlWriteEntity.System, Field:"smr_amount", Id:>0 and <=int.MaxValue } &&
                display.Sections!.TryGetValue((int)c.Target.Id,out var section) && old.HasValue && next==section.Amount)
                sawSystem=true;
            else if (c.Target is { Entity:SqlWriteEntity.Position, Id:>0 and <=int.MaxValue } pos && (pos.Field=="price" ||
                mode=="pos" && pos.Field=="work_price") && (pos.Field=="price" ? display.Prices : display.WorkPrices)
                .TryGetValue((int)pos.Id,out var planned) && next==planned)
            {
                positions.Add(c);
            }
            else return null;
        }
        return positions.Count==display.Prices.Count+display.WorkPrices.Count &&
            (mode!="sum" || sawHeader) && (mode!="systems" || sawSystem)
            && Create(basis,display.Money,[positions],token,display.Sections) is {} image ? image with {DiscountWriter=command, WorkUnitsOnly=mode=="pos" && display.Prices.Count==0} : null;
    }

    internal static AcceptedMoneyImage? Create(EstimateDocument basis, EstimateDocument image,
        IReadOnlyList<SqlWriteChange>[] operations, CancellationToken token) => Create(basis,image,operations,token,null);

    private static AcceptedMoneyImage? Create(EstimateDocument basis, EstimateDocument image,
        IReadOnlyList<SqlWriteChange>[] operations, CancellationToken token, IReadOnlyDictionary<int,(decimal Amount,string Note)>? sections)
    {
        if (basis.Locked || basis.MoneyFromStages || basis.ContractId != image.ContractId ||
            basis.Rows.Count != image.Rows.Count || operations.Length == 0) return null;
        var byTarget = new Dictionary<SqlWriteTarget, SqlWriteChange>();
        foreach (var operation in operations)
        {
            token.ThrowIfCancellationRequested();
            foreach (var c in operation)
            {
                if (c.Expected.Equals(c.Desired)) continue;
                if (c.Target.Entity != SqlWriteEntity.Position || c.Target.Id is <= 0 or > int.MaxValue) return null;
                if (c.Target.Field is "formula_qty" or "formula_price" or "formula_purchase_price" or "formula_work_price") continue;
                if (c.Target.Field is not ("qty" or "price" or "purchase_price" or "work_price")) return null;
                if (byTarget.TryGetValue(c.Target, out var previous))
                {
                    if (!previous.Desired.Equals(c.Expected)) return null;
                    byTarget[c.Target] = new(c.Target, previous.Expected, c.Desired);
                }
                else byTarget.Add(c.Target, c);
            }
        }
        if (byTarget.Count == 0) return null;
        var ids = byTarget.Keys.Select(k => k.Id).ToHashSet();
        var rows = new Dictionary<long, (EstimateRow, EstimateRow)>();
        var headers = new List<(EstimateRow, EstimateRow)>();
        var tree = sections is null ? null : new Dictionary<long,(string,int?)>();
        for (int i = 0; i < basis.Rows.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var old = basis.Rows[i]; var next = image.Rows[i];
            if (old.IsSystem)
            {
                if (tree is not null && !tree.TryAdd(old.SystemId,(old.Name,old.ParentSystemId))) return null;
                if (old == next) continue;
                var section=sections is not null && sections.TryGetValue(old.SystemId,out var own) ?
                    old with {Amount=next.Amount,SystemSmrBasis=(own.Amount,old.ParentSystemId),Note=own.Note} :
                    old with {Amount=next.Amount};
                if (section != next) return null;
                headers.Add((old, next));
                continue;
            }
            if (!ids.Contains(old.Id))
            {
                if (old != next) return null;
                continue;
            }
            if (old.OutOfKp || old.IsAreaSummary || old.IsSub && old.ParentPositionId is null ||
                old with { Qty = next.Qty, Price = next.Price, WorkPrice = next.WorkPrice, Amount = next.Amount } != next ||
                !Matches("qty", old.Qty, next.Qty) || !Matches("price", old.Price, next.Price) ||
                !Matches("work_price", old.WorkPrice, next.WorkPrice)) return null;
            if (byTarget.TryGetValue(new(SqlWriteEntity.Position, old.Id, "purchase_price"), out var plan))
            {
                if (!Decode(plan.Expected, out var before) || before != old.PurchasePrice ||
                    !Decode(plan.Desired, out var after)) return null;
                next = next with { PurchasePrice = after };
            }
            if (!rows.TryAdd(old.Id, (old, next))) return null;

            bool Matches(string field, decimal? before, decimal? after) =>
                !byTarget.TryGetValue(new(SqlWriteEntity.Position, old.Id, field), out var change)
                    ? before == after
                    : old.MatchesNativeNumber(field,change.Expected) &&
                      Decode(change.Expected, out var original) && Decode(change.Desired, out var desired) &&
                      (original ?? 0m) == (before ?? 0m) && (desired ?? 0m) == (after ?? 0m);
        }
        return rows.Count == ids.Count ? new(basis, image, rows, headers, byTarget.Values.ToArray()) {SmrSections=tree} : null;
    }

    private static bool Decode(SqlWriteValue value, out decimal? number)
    {
        number = null;
        if (value.Value is null) return true;
        if (value.Value is not double d || !double.IsFinite(d) || Math.Abs(d) > (double)NumberText.MaxNumber) return false;
        number = Money.FromDouble(d);
        return true;
    }

    internal sealed record MaterialRows(IReadOnlyDictionary<long,CostMaterialsPosition> Before,
        IReadOnlyDictionary<long,CostMaterialsPosition> After);

    internal CostMaterialsData? Materials(CostMaterialsData source, CancellationToken token) =>
        ProjectMaterials(source,token,false,out _);

    internal CostMaterialsData? Materials(CostMaterialsData source,CancellationToken token,out MaterialRows? selected) =>
        ProjectMaterials(source,token,true,out selected);

    private CostMaterialsData? ProjectMaterials(CostMaterialsData source,CancellationToken token,bool collectRows,out MaterialRows? selected)
    {
        selected=null;
        if (!source.MatchesRowRounding(Basis)) return null;
        if (MaterialFacts is not null)
        {
            var facts=ProjectMaterialFacts(source,token);
            return facts is not null && HasDiscountFacts ? WithoutFacts().Materials(facts,token) : facts;
        }
        if (Prefix is {} prefix)
            return prefix.Materials(source,token) is {} after ? (this with {Prefix=null,Basis=prefix.Document}).Materials(after,token) : null;
        if (source.Locked || source.TransportAmount != Basis.Totals.Transport ||
            !MatchesSections(source.Systems,static s=>s,token)) return null;
        if (ArticleValues is { } values)
            return source with { TransportAmount = Document.Totals.Transport, TransportCost = values[(int)SqlTotalsArticle.TransportCost] };
        var missing = Positions.Keys.ToHashSet();
        var valid = true;
        // Only the direct reducer has one exact before/after pair for each
        // selected member. Facts/header-prefix composition retains its existing path.
        Dictionary<long,CostMaterialsPosition>? before=collectRows && !WorkUnitsOnly ? new(Positions.Count) : null;
        Dictionary<long,CostMaterialsPosition>? afterRows=before is null ? null : new(Positions.Count);
        Action<CostMaterialsPosition,CostMaterialsPosition>? capture=before is null ? null : (old,next)=>
        {
            if (!before.TryAdd(old.Id,old) || !afterRows!.TryAdd(old.Id,next)) valid=false;
        };
        var rows = CostRowPreview.MapSelected(source.Positions, Positions.Keys.ToHashSet(), static p => p.Id, p =>
        {
            token.ThrowIfCancellationRequested();
            var (old, next) = Positions[p.Id];
            valid &= missing.Remove(p.Id) && p.SystemId == old.SystemId && p.ParentId == old.ParentPositionId &&
                p.Name == old.Name && p.Unit == old.Unit && !p.IsAreaSummary && !p.Work &&
                p.Qty == old.Qty && p.Price == old.Price && p.Plan == old.PurchasePrice &&
                Totals.NativeClientValues.CompatibleSale(p.NativeReadValues,old.NativeReadValues);
            return WorkUnitsOnly ? p : p with { Qty = next.Qty, Price = next.Price, Plan = next.PurchasePrice };
        },capture);
        if (!valid || missing.Count!=0) return null;
        if (before is not null && afterRows is not null) selected=new(before,afterRows);
        return WorkUnitsOnly ? source : source with { Positions = rows };
    }

    internal CostSummaryAmounts.Snapshot? ProjectSummary(CostSummaryData source, CostSummaryAmounts.Snapshot? prior,
        CancellationToken token, CostMaterialsData? materials = null)
    {
        if (Summary(source, token, materials) is not { } projected) return null;
        return (prior is not null && ReferenceEquals(prior.Data, source) ? CostSummaryAmounts.TryUpdateSnapshot(prior, projected, token) : null)
            ?? CostSummaryAmounts.PrepareSnapshot(projected, token);
    }

    internal CostSummaryData? Summary(CostSummaryData source, CancellationToken token, CostMaterialsData? materials = null)
    {
        if (MaterialFacts is not null)
        {
            var facts=ProjectMaterialFactsSummary(source,materials,token);
            return facts is not null && HasDiscountFacts ? WithoutFacts().Summary(facts,token,materials) : facts;
        }
        if (Prefix is {} prefix)
            return prefix.Summary(source,token) is {} after ? (this with {Prefix=null,Basis=prefix.Document}).Summary(after,token) : null;
        if (source.DocumentTotals != Basis.Totals || source.SmrContract != Basis.Totals.Smr ||
            source.RowRounding is {} rounding && (Basis.RowRounding!=rounding || source.RoundClientRows!=rounding.Effective) ||
            (SmrSections is { } tree && (source.SystemParents.Count!=tree.Values.Count(s=>s.Parent.HasValue) ||
                !MatchesSections(source.Systems,s=>(s.Id,s.Label,s.IsSub,source.SystemParents.TryGetValue(s.Id,out var p) ? p : null),token)))) return null;
        if (ArticleValues is { } values)
        {
            if(CompanyArticleHeader is {} company && !ReferenceEquals(company.Summary,source) &&
                SqlServerCostSummary.TryReuseEqualReadback(company.Summary,source,token) is null)return null;
            var extras = source.Extra.Where(e => e.Kind is "works" or "mat").ToList();
            var notes = source.Notes.Where(n => n != CostArticleProjection.MissingTransportNote).ToList();
            CostArticleProjection.Append(extras, notes, values[(int)SqlTotalsArticle.PnrCost], Document.Totals.Pnr,
                values[(int)SqlTotalsArticle.TransportCost], Document.Totals.Transport,
                values[(int)SqlTotalsArticle.ConsumablesCost], values[(int)SqlTotalsArticle.OtherCost], values[(int)SqlTotalsArticle.ReserveCost]);
            return source with { Extra = extras, Notes = notes, DocumentTotals = Document.Totals,
                SmrContract = Document.Totals.Smr, Origin = null };
        }
        if (WorkUnitsOnly)
        {
            // Summary.UWsell is procurement retail, NOT the estimate work unit. Check
            // membership of the touched ordinary leaves, then keep every retail row.
            var unseen=Positions.Keys.ToHashSet();
            foreach (var row in source.Rows)
            {
                token.ThrowIfCancellationRequested();
                if (!Positions.TryGetValue(row.Id,out var pos)) continue;
                if (!unseen.Remove(row.Id) || row.Work || row.Kids || row.SystemId!=pos.Before.SystemId ||
                    row.Name!=pos.Before.Name || row.Unit!=pos.Before.Unit || row.Qty!=pos.Before.Qty ||
                    row.UPrice!=pos.Before.Price || !Totals.NativeClientValues.CompatibleSale(row.NativeReadValues,pos.Before.NativeReadValues)) return null;
            }
            return unseen.Count==0 ? ApplyTotals(source) : null;
        }
        var children = Positions.Values.Where(p => p.Before.IsSub).Select(p => (long)p.Before.ParentPositionId!.Value).ToHashSet();
        var edits = Changes.Where(c => c.Target.Field != "work_price" && !Positions[c.Target.Id].Before.IsSub).ToArray();
        if (edits.Length != 0)
        {
            var ids = edits.Select(c => c.Target.Id).Distinct().ToArray();
            var rows = SqlServerCostSummary.PreparedMoneyRows(source, ids, edits,matchesSource:old=>
                Positions.TryGetValue(old.Id,out var pos) && old.SystemId==pos.Before.SystemId && old.Name==pos.Before.Name && old.Unit==pos.Before.Unit &&
                old.Qty==pos.Before.Qty && old.UPrice==pos.Before.Price && Totals.NativeClientValues.CompatibleSale(old.NativeReadValues,pos.Before.NativeReadValues));
            if (rows.Count != ids.Length || rows.Any(p => p.Value.Work || p.Value.SystemId != Positions[p.Key].Before.SystemId ||
                p.Value.Qty != Positions[p.Key].After.Qty || p.Value.UPrice != Positions[p.Key].After.Price) ||
                SqlServerCostSummary.OverlaySummaryMoney(source, [rows], CostMissingPrice.None, out _, token) is not { } next) return null;
            source = next;
        }
        if (children.Count > 0)
        {
            // Summary rounds after each component in SQL order. A subtotal delta would lose pennies.
            if (materials is null || Basis.RoundRows is not bool roundRows || source.RoundClientRows!=roundRows ||
                source.RowRounding is { } rule && Basis.RowRounding!=rule ||
                SqlServerCostSummary.ReadOrdinaryMaterialFamilies(Basis,materials,children,token) is not { } family ||
                Materials(materials, token) is not { } updated) return null;
            var ordered = updated.Positions.Where(p => p.ParentId is long parent && children.Contains(parent))
                .GroupBy(p=>p.ParentId!.Value).ToDictionary(g=>g.Key,g=>new Queue<CostMaterialsPosition>(g));
            var expected = new SqlServerCostSummary.SummaryComponentCosts();
            var projected = new SqlServerCostSummary.SummaryComponentCosts();
            foreach (var member in source.PlanComponents)
            {
                token.ThrowIfCancellationRequested();
                if (!children.Contains(member.Parent)) continue;
                // Both readers preserve p.[order],p.id within a physical parent.
                // Equal old subtotal alone cannot prove this non-associative fold.
                if (!ordered.TryGetValue(member.Parent,out var siblings) || !siblings.TryDequeue(out var leaf) ||
                    leaf.Id!=member.Id || leaf.SystemId != member.System ||
                    leaf.NativeProcurementId != member.Procurement || leaf.Fact.HasValue != member.Fact) return null;
                if (leaf.UnitCost is not decimal cost) continue;
                expected.Add(member.Parent, Positions.TryGetValue(member.Id, out var pair) ? pair.Before.Qty : leaf.Qty, cost);
                projected.Add(member.Parent, leaf.Qty, cost);
            }
            if (ordered.Values.Any(siblings=>siblings.Count!=0)) return null;
            var affected = new Dictionary<long, CostSummaryRow>();
            foreach (var root in source.Rows)
            {
                token.ThrowIfCancellationRequested();
                if (!children.Contains(root.Id)) continue;
                var parent=family[root.Id];
                var oldCost=expected.For(root.Id);
                if (root.Work || root.SystemId!=parent.SystemId || root.Name!=parent.Name || root.Unit!=parent.Unit ||
                    root.Qty!=parent.Qty || root.UPrice!=parent.Price || root.Plan!=parent.Plan || root.FactPrice!=parent.Fact ||
                    root.Fact!=parent.Fact.HasValue || root.UCost!=parent.UnitCost || root.NativeProcurementId!=parent.NativeProcurementId ||
                    parent.NativeProcurementId.HasValue && !root.ProcurementIdentityKnown ||
                    root!=SqlServerCostSummary.FinalizeRow(root with {MCost=0m,ComponentCost=0m,Kids=false},oldCost,roundRows) ||
                    !affected.TryAdd(root.Id, projected.For(root.Id) is decimal cost
                        ? SqlServerCostSummary.FinalizeRow(root, cost, roundRows) : root)) return null;
            }
            if (affected.Count != children.Count ||
                SqlServerCostSummary.OverlaySummaryMoney(source, [affected], CostMissingPrice.None, out _, token) is not { } withChildren) return null;
            source = withChildren;
        }
        return ApplyTotals(source);

        CostSummaryData ApplyTotals(CostSummaryData data) =>
            data with { DocumentTotals = Document.Totals, SmrContract = Document.Totals.Smr, Origin = null };
    }
}
