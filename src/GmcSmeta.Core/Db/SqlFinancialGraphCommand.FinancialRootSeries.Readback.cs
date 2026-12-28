using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    internal bool OwnsFinancialRateKey=>addressedFinancialRoot?.ExactRateKey==true;

    internal SqlWriteAppliedChange? OwnFinancialRootValue(SqlWriteReceipt receipt,Guid session)
    {
        if(addressedFinancialRoot is not { } proof || session==Guid.Empty ||
            receipt.ClientSessionId!=session || Intent.ClientSessionId!=session ||
            receipt.OperationId!=Intent.OperationId || receipt.RequestFingerprint!=Intent.RequestFingerprint ||
            receipt.GeneratedIdentity is not null || Intent.AtomicGroupId is not null ||
            receipt.Changes.Count!=(AddressedFinancialRoot.IsWorkField(proof.Field)?1:2) || Intent.Changes.Count!=receipt.Changes.Count)return null;
        for(int i=0;i<receipt.Changes.Count;i++)
        {
            var a=receipt.Changes[i];var w=Intent.Changes[i];
            if(a.Target!=w.Target || !a.Before.Equals(w.Expected) || !a.After.Equals(w.Desired))return null;
        }
        var target=new SqlWriteTarget(SqlWriteEntity.Position,proof.Position,proof.Field);
        var map=new SqlWriteTarget(SqlWriteEntity.Position,proof.Position,"formulas");
        var amount=receipt.Changes.SingleOrDefault(c=>c.Target==target);
        if(AddressedFinancialRoot.IsWorkField(proof.Field))return amount is not null && !amount.Before.Equals(amount.After)?amount:null;
        var formula=receipt.Changes.SingleOrDefault(c=>c.Target==map);
        return amount is not null && formula is not null &&
            (proof.Field=="qty" || proof.ExactRateKey ? !amount.Before.Equals(amount.After) || !formula.Before.Equals(formula.After) :
                !amount.Before.Equals(amount.After) && formula.Before.Equals(formula.After)) ? amount:null;
    }

    // Only the forward, literal work reservation may share the same-row text window.
    // The label owns its generated catalog separately; no numeric replay or guessed identity.
    internal SqlWriteAppliedChange? OwnSameRootIdentityWork(SqlWriteReceipt receipt,Guid session)=>
        !inverse && financialRootSeries is {} series &&
        financialRootReservation is {Previous:null,MarkupPercent:null,PriceFormulaKey:false} ticket &&
        ticket.Field is ("work_cost" or "work_sell") && series.OwnsToken(ticket,null) &&
        addressedFinancialRoot is {MarkupPercent:null,Row:{ProcurementId:null,Fact.Value:null,Quantity:not null,WorkCost:not null,WorkSell:not null}} proof &&
        proof.Position==ticket.Position && proof.Field==ticket.Field &&
        OwnFinancialRootValue(receipt,session) is {} actual && actual.Target==ticket.Change.Target &&
        actual.Before.Equals(ticket.Change.Expected) && actual.After.Equals(ticket.Change.Desired)?actual:null;

    // A selected scalar plan clear owns its actual nullable rate and raw
    // removed formula key. Only the exact forward native writer/receipt may
    // grant this identity reducer case; inverse history has its own proof.
    internal bool OwnsFinancialPlanClear(SqlWriteReceipt receipt,Guid session)
    {
        if(inverse || addressedFinancialRoot is not {Field:"purchase_price",ExactRateKey:true,Row.Fact.Value:null} ||
            OwnFinancialRootValue(receipt,session) is not {After.Value:null} ||
            receipt.Changes.SingleOrDefault(c=>c.Target.Field=="formulas") is not {} map)return false;
        try{return SqlFormulaKeyEvidence.Read(map.After,"purchase_price").Value is null;}
        catch(Exception ex) when(ex is InvalidDataException or ArgumentException or FormatException){return false;}
    }

    // History owns a different proof from a forward reservation. Only a
    // real inverse/redo of the guarded, single physical work field can use
    // the current mounted graph. Its historical graph is NEVER substituted.
    internal SqlWriteAppliedChange? OwnFinancialWorkHistoryValue(SqlWriteReceipt receipt,Guid session) =>
        inverse && OwnFinancialRootValue(receipt,session) is {} change &&
        change.Target.Field is ("work_cost" or "work_sell") ? change:null;

    // A literal plan inverse/redo owns the exact raw map too. No formula
    // evaluation, markup or quantity history is admitted here.
    internal SqlWriteAppliedChange? OwnFinancialPlanHistoryValue(SqlWriteReceipt receipt,Guid session)=>
        OwnFinancialLiteralHistoryValue(receipt,session,"purchase_price",allowNull:true);

    // Literal sale history is limited to the exact guarded previously
    // captured existing procurement row with exact fact and native quantity.
    // The existing current range/identity checks still reject area/links;
    // no absence, markup or inferred visible amount is admitted here.
    internal SqlWriteAppliedChange? OwnFinancialSaleHistoryValue(SqlWriteReceipt receipt,Guid session)=>
        addressedFinancialRoot is {Row:{ProcurementId:>0,Quantity:not null,
            Sale.MarkupCost:null,Plan.MarkupCost:null}} proof &&
            (proof.Row.Fact.Value is null || AddressedFinancialRoot.HasRetainedFact(proof.Row))
            ? OwnFinancialLiteralHistoryValue(receipt,session,"price",allowNull:false):null;

    private SqlWriteAppliedChange? OwnFinancialLiteralHistoryValue(SqlWriteReceipt receipt,Guid session,string field,bool allowNull)
    {
        if(!inverse || addressedFinancialRoot is not {MarkupPercent:null} ||
            OwnFinancialRootValue(receipt,session) is not {} change || change.Target.Field!=field ||
            receipt.Changes.SingleOrDefault(c=>c.Target.Field=="formulas") is not {} map ||
            !map.Before.Equals(map.After) || !LiteralHistoryScalar(change.Before,allowNull) ||
            !LiteralHistoryScalar(change.After,allowNull))return null;
        try {return SqlFormulaKeyEvidence.Read(map.Before,field).Value is null?change:null;}
        catch(Exception ex) when(ex is InvalidDataException or ArgumentException or FormatException){return null;}
    }

    private static bool LiteralHistoryScalar(SqlWriteValue value,bool allowNull)=>
        allowNull && value.Value is null || value.Value is double d && double.IsFinite(d) && d>=0;

    internal SqlWriteAppliedChange? OwnFinancialSelectedHistoryValue(SqlWriteReceipt receipt,Guid session)=>
        OwnFinancialWorkHistoryValue(receipt,session) ?? OwnFinancialPlanHistoryValue(receipt,session) ??
        OwnFinancialSaleHistoryValue(receipt,session);

    // Selected Same history is a different proof from a forward reservation.
    // Do NOT add qty to the generic selected-history allowlist. Only an actual
    // inverse/redo of the guarded literal retained row can enter this reader.
    internal SqlWriteAppliedChange? OwnFinancialSummarySameQuantityHistoryValue(SqlWriteReceipt receipt,Guid session)
    {
        if(original.EstimateCells || addressedFinancialRoot is not {Field:"qty",ExactRateKey:false,
            Row:{ProcurementId:>0,Fact.Value:null,Quantity:not null,Sale.MarkupCost:null,Plan.MarkupCost:null}} proof ||
            original.IndependentCompanyQuantities?.Contains(proof.Position)!=false ||
            Intent.ProtocolEpoch!=original.Identity.ProtocolEpoch ||
            OwnFinancialLiteralHistoryValue(receipt,session,"qty",allowNull:false) is not {} change ||
            !proof.Row.Quantity.Equals(change.Before) || !AddressedFinancialRoot.MatchesGraph(original,proof.Row))return null;
        return change;
    }

    internal bool MatchesSummarySameQuantityHistoryOperand(SqlWriteReceipt receipt,Guid session,
        SqlFinancialGraphOriginal current,SqlMaterialMarkupOriginal row) =>
        OwnFinancialSummarySameQuantityHistoryValue(receipt,session) is not null &&
        addressedFinancialRoot is {} proof && current.Identity==original.Identity && current.FixtureNonce==FixtureNonce &&
        current.IndependentCompanyQuantities?.Contains(row.PositionId)==false &&
        SameFinancialRootOperands(proof.Row,row) && Equals(proof.Row.WorkPrice,row.WorkPrice) &&
        AddressedFinancialRoot.MatchesGraph(current,row);

    // The historical src seal is retained by CreateInverse/Advance. It cannot
    // borrow a new owner's metadata or admit a source-only row without that
    // actual guard. A completed ACK replaces the identity map, so compare the
    // stored complete native row (except the own qty edge), not its old weak
    // source reference. The current row itself MUST be the actual pinned row.
    // The same Snapshot sparse client reader supplies the observed row later;
    // no new point metadata read or normalization of JSON bytes.
    internal bool MatchesSummarySameQuantityHistoryIdentity(SqlWriteReceipt receipt,Guid session,
        SqlEstimateIdentityOriginal source,SqlEstimateIdentityOriginal.Row prior,SqlEstimateIdentityOriginal.Row? observed=null)
    {
        if(OwnFinancialSummarySameQuantityHistoryValue(receipt,session) is not {} change ||
            addressedFinancialRoot is not {} proof || !source.EstimateCells ||
            source.Owner!=original.Identity || source.Nonce!=FixtureNonce ||
            prior.Id!=change.Target.Id || !source.Rows.TryGetValue(prior.Id,out var held) || !ReferenceEquals(held,prior) ||
            prior is not {Parent:null,StageSource:null,SourceOwner:null,Outside:false,Manual.Value:null} ||
            source.HasChildren(prior.Id) || SqlEstimateIdentityOriginal.Summary(prior) ||
            prior.Name.Value is not string name || prior.Unit.Value is not string unit ||
            EstimateStatistics.IsWorkName(name) || Area.AutoArea(name,unit).Value is not null ||
            !source.SummaryGroup(MaterialsMerge.IdentityKey(name,unit)).SequenceEqual([prior.Id]) ||
            prior.System!=proof.Row.Plan.Identity.SystemId || !prior.Name.Equals(proof.Row.Plan.Identity.Name) ||
            !prior.Unit.Equals(proof.Row.Plan.Identity.Unit) || !prior.Catalog.Equals(proof.Row.Plan.Identity.CatalogId) ||
            !prior.Quantity.Equals(change.Before) || !prior.Formulas.Equals(proof.Row.Plan.Formulas) ||
            receipt.Changes.SingleOrDefault(c=>c.Target.Field=="formulas") is not {} map ||
            !prior.Formulas.Equals(map.Before) || observed is not null && !Equals(prior with {Quantity=change.After},observed))return false;
        var extra=new SqlWriteTarget(SqlWriteEntity.Position,prior.Id,"extra_json");
        var manual=new SqlWriteTarget(SqlWriteEntity.Position,prior.Id,"area_manual");
        if(proof.SameSourceQuantity is not {} metadata)
            return prior.Extra.Value is null or string && Area.EmptyExtra(prior.Extra.Value as string) &&
                !Intent.Expectations.Any(e=>e.Target==extra || e.Target==manual);
        return metadata.Owner==source.Owner && metadata.Nonce==source.Nonce &&
            SqlSummarySameNumericSelection.SourceOnlyQuantityExtra(metadata.Row.Extra) &&
            Equals(metadata.Row with {Quantity=change.Before},prior) &&
            Intent.Expectations.SingleOrDefault(e=>e.Target==extra)?.Expected.Equals(metadata.Row.Extra)==true &&
            Intent.Expectations.SingleOrDefault(e=>e.Target==manual) is {Expected.Value:null};
    }

    // The existing one-row selected native adapter owns the range and exact
    // terminal operand. The client projection must additionally compare the
    // actual whole native identity row before either view can publish.
    internal static SqlFinancialGraphOriginal? AfterOwnSummarySameQuantityHistory(SqlFinancialGraphOriginal displayed,
        SqlFinancialGraphCommand command,SqlWriteReceipt receipt,SqlMaterialMarkupOriginal actual,
        SqlEstimateIdentityOriginal identity,Guid session,SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteFeedCursor cursor,
        Func<bool> termsCurrent,Func<IReadOnlyList<(long Position,long? Procurement)>,bool> currentRoots)
    {
        if(!displayed.EstimateCells || displayed.SummaryLink is not null || displayed.Graph.HasOtherContract ||
            !IsIndependentCompanyQuantityOwner(displayed.Identity) || command.Original.Identity!=displayed.Identity ||
            command.FixtureNonce!=displayed.FixtureNonce || floor.ProtocolEpoch!=displayed.Identity.ProtocolEpoch ||
            command.Intent.ProtocolEpoch!=floor.ProtocolEpoch || !cursor.IsSameCompletedCheckpoint(page.Cursor) ||
            !page.ProvesCellWrites(floor,[receipt],exactFifo:true) ||
            command.OwnFinancialSummarySameQuantityHistoryValue(receipt,session) is not {} change ||
            actual.PositionId!=change.Target.Id || actual.ProcurementId is not >0 || actual.Fact.Value is not null ||
            displayed.IndependentCompanyQuantities?.Contains(actual.PositionId)!=false ||
            !identity.Rows.TryGetValue(actual.PositionId,out var prior) ||
            !command.MatchesSummarySameQuantityHistoryIdentity(receipt,session,identity,prior) ||
            !displayed.Graph.Cells.TryGetValue(change.Target,out var before) || !before.Equals(change.Before) ||
            receipt.Changes.Single(c=>c.Target.Field=="formulas") is not {} map ||
            !displayed.Graph.Cells.TryGetValue(map.Target,out var raw) || !raw.Equals(map.Before))return null;
        try
        {
            // Quantity's actual receipt owns BOTH the literal amount and the
            // unchanged raw map. Keep that structural two-cell edge, not a
            // single-cell value projection or the command's historical graph.
            var terminal=displayed with {Graph=displayed.Graph.ProjectCells(command.Intent.Changes)};
            if(command.addressedFinancialRoot is not {} ownProof)return null;
            var expectedOperand=ownProof.Advance(command.expected).Row;
            if(!SameFinancialRootOperands(expectedOperand,actual) || !Equals(expectedOperand.WorkPrice,actual.WorkPrice) ||
                !termsCurrent() || !VerifyAddressedFinancialRootReceipts(terminal,
                new Dictionary<long,SqlMaterialMarkupOriginal>{{actual.PositionId,actual}},
                new Dictionary<long,(SqlFinancialGraphCommand,SqlWriteReceipt)>{{actual.PositionId,(command,receipt)}},
                session,currentRoots))return null;
            return terminal;
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or InvalidDataException or ArgumentException or OverflowException)
        {return null;}
    }

    internal static SqlFinancialGraphOriginal? ReadOwnSummarySameQuantityHistory(SqlConnection conn,SqlTransaction tx,
        SqlFinancialGraphOriginal displayed,SqlFinancialGraphCommand command,SqlWriteReceipt receipt,SqlMaterialMarkupOriginal actual,
        SqlEstimateIdentityOriginal identity,Guid session,SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteFeedCursor cursor,CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        return AfterOwnSummarySameQuantityHistory(displayed,command,receipt,actual,identity,session,floor,page,cursor,
            ()=>CurrentFinancialRootTerms(conn,tx,displayed.Graph,token),
            roots=>RequireCurrentFinancialRootRanges(conn,tx,displayed,
                new Dictionary<long,SqlMaterialMarkupOriginal>{{actual.PositionId,actual}},roots,token));
    }

    internal static SqlFinancialGraphOriginal? AfterOwnFinancialWorkHistory(SqlFinancialGraphOriginal displayed,
        SqlFinancialGraphCommand command,SqlWriteReceipt receipt,SqlMaterialMarkupOriginal actual,
        Guid session,SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteFeedCursor cursor,
        Func<bool> termsCurrent,Func<IReadOnlyList<(long Position,long? Procurement)>,bool> currentRoots)=>
        command.OwnFinancialWorkHistoryValue(receipt,session) is not null?
            AfterOwnFinancialSelectedHistory(displayed,command,receipt,actual,session,floor,page,cursor,termsCurrent,currentRoots):null;

    internal static SqlFinancialGraphOriginal? AfterOwnFinancialSelectedHistory(SqlFinancialGraphOriginal displayed,
        SqlFinancialGraphCommand command,SqlWriteReceipt receipt,SqlMaterialMarkupOriginal actual,
        Guid session,SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteFeedCursor cursor,
        Func<bool> termsCurrent,Func<IReadOnlyList<(long Position,long? Procurement)>,bool> currentRoots)
    {
        if(!displayed.EstimateCells || displayed.SummaryLink is not null || displayed.Graph.HasOtherContract ||
            !IsIndependentCompanyQuantityOwner(displayed.Identity) || command.Original.Identity!=displayed.Identity ||
            command.FixtureNonce!=displayed.FixtureNonce || floor.ProtocolEpoch!=displayed.Identity.ProtocolEpoch ||
            command.Intent.ProtocolEpoch!=floor.ProtocolEpoch || !cursor.IsSameCompletedCheckpoint(page.Cursor) ||
            !page.ProvesCellWrites(floor,[receipt],exactFifo:true) ||
            command.OwnFinancialSelectedHistoryValue(receipt,session) is not {} change || actual.PositionId!=change.Target.Id ||
            (AddressedFinancialRoot.IsWorkField(change.Target.Field) ?
                actual.ProcurementId is not null || actual.WorkCost is null || actual.WorkSell is null :
                actual.ProcurementId is <=0 || change.Target.Field=="price" && actual.ProcurementId is not >0 ||
                change.Target.Field!="price" && actual.Fact.Value is not null || actual.Quantity is null ||
                receipt.Changes.Single(c=>c.Target.Field=="formulas") is not {} map ||
                !displayed.Graph.Cells.TryGetValue(map.Target,out var raw) || !raw.Equals(map.Before)) ||
            !displayed.Graph.Cells.TryGetValue(change.Target,out var before) || !before.Equals(change.Before))return null;
        try
        {
            var terminal=displayed with {Graph=displayed.Graph.ProjectCell(new(change.Target,change.Before,change.After))};
            if(!termsCurrent() || !VerifyAddressedFinancialRootReceipts(terminal,
                new Dictionary<long,SqlMaterialMarkupOriginal>{{actual.PositionId,actual}},
                new Dictionary<long,(SqlFinancialGraphCommand,SqlWriteReceipt)>{{actual.PositionId,(command,receipt)}},
                session,currentRoots))return null;
            return terminal;
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or InvalidDataException or ArgumentException or OverflowException)
        {return null;}
    }

    internal static SqlFinancialGraphOriginal? ReadOwnFinancialSelectedHistory(SqlConnection conn,SqlTransaction tx,
        SqlFinancialGraphOriginal displayed,SqlFinancialGraphCommand command,SqlWriteReceipt receipt,SqlMaterialMarkupOriginal actual,
        Guid session,SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteFeedCursor cursor,CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        return AfterOwnFinancialSelectedHistory(displayed,command,receipt,actual,session,floor,page,cursor,
            ()=>command.OwnFinancialSaleHistoryValue(receipt,session) is not null
                ? CurrentFinancialRootTerms(conn,tx,displayed.Graph,token)
                : SqlLinkedFinancialGraph.LiteralTermsCurrent(conn,tx,displayed.Graph,token),
            roots=>RequireCurrentFinancialRootRanges(conn,tx,displayed,
                new Dictionary<long,SqlMaterialMarkupOriginal>{{actual.PositionId,actual}},roots,token));
    }

    private static bool ExactFinancialRootLink(FinancialRootSeries series,SqlFinancialGraphOriginal displayed,
        SqlFinancialGraphCommand command,SqlLinkedFinancialGraph.Snapshot graph,
        ImmutableDictionary<long,FinancialRootSeries.Reservation> latest,ImmutableHashSet<Guid> operations,
        Guid? previous,Guid session)
    {
        if(session==Guid.Empty || operations.Count>=SqlWriteQueueMode.MaxPendingCommands || command.inverse ||
            !ReferenceEquals(command.financialRootSeries,series) ||
            command.financialRootReservation is not { } reservation || command.addressedFinancialRoot is not { } proof ||
            command.financialRootLatest is not { } roots || command.financialRootOperations is not { } accepted ||
            command.financialRootPrevious!=previous || proof.Position!=reservation.Position || proof.Field!=reservation.Field ||
            !series.OwnsToken(reservation,latest.GetValueOrDefault(proof.Position)) ||
            !SameFinancialRootOperands(proof.Row,reservation.Before) ||
            !ReferenceEquals(proof.SameSourceQuantity,reservation.SameSourceQuantity) ||
            operations.Contains(command.Intent.OperationId) || command.Intent.ClientSessionId!=session ||
            command.original.Identity!=displayed.Identity || command.FixtureNonce!=displayed.FixtureNonce ||
            command.Intent.ProtocolEpoch!=displayed.Identity.ProtocolEpoch || !ReferenceEquals(command.original.Graph,graph) ||
            !accepted.SetEquals(operations.Add(command.Intent.OperationId)))return false;
        var expected=latest.SetItem(proof.Position,reservation);
        return roots.Count==expected.Count && expected.All(p=>ReferenceEquals(roots.GetValueOrDefault(p.Key),p.Value));
    }

    private static bool ExactFinancialRootChain(SqlFinancialGraphOriginal displayed,
        IReadOnlyList<(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)> writes,Guid session,
        [NotNullWhen(true)] out SqlFinancialGraphCommand? last)
    {
        last=null;
        if(writes.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands || session==Guid.Empty)return false;
        var first=writes[0].Command;
        if(first.financialRootSeries is not { } series || first.original.Identity!=displayed.Identity ||
            first.FixtureNonce!=displayed.FixtureNonce || !SqlLinkedFinancialGraph.Same(first.original.Graph,displayed.Graph))return false;
        var latest=ImmutableDictionary<long,FinancialRootSeries.Reservation>.Empty;
        var operations=ImmutableHashSet<Guid>.Empty;
        var graph=first.original.Graph;Guid? previous=null;
        foreach(var (command,receipt) in writes)
        {
            if(!ExactFinancialRootLink(series,displayed,command,graph,latest,operations,previous,session) ||
                command.OwnFinancialRootValue(receipt,session) is null)return false;
            latest=command.financialRootLatest!;operations=command.financialRootOperations!;
            graph=command.expected;previous=command.Intent.OperationId;last=command;
        }
        return last is not null;
    }

    // Final native operands are unique per root, not unique per command.
    // The exact receipt sequence above has already proved all intermediate
    // scalar and raw-map transitions. Compare the LAST complete row to SQL.
    private static bool FinancialRootTerminalMatches(SqlFinancialGraphCommand last,
        IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> currentOperands)
    {
        if(last.financialRootLatest is not { } latest || currentOperands.Count!=latest.Count)return false;
        var terminal=last.Original with {Graph=last.ExpectedGraph};
        foreach(var (id,reservation) in latest)
            if(!currentOperands.TryGetValue(id,out var row) ||
                !SameFinancialRootOperands(reservation.After,row,allowAdditionalQuantity:true,allowAdditionalWork:true) ||
                !AddressedFinancialRoot.MatchesGraph(terminal,row,allowSaleFact:reservation.Field is "price" or "work_price") ||
                !WorkPriceChainCurrent(reservation,row))return false;
        return true;

        static bool WorkPriceChainCurrent(FinancialRootSeries.Reservation reservation,SqlMaterialMarkupOriginal row)
        {
            for(var prior=reservation;prior is not null;prior=prior.Previous)
                if(prior.Field=="work_price")return reservation.After.WorkPrice is {} work && work.Equals(row.WorkPrice);
            return true;
        }
    }

    private static bool OwnPage(SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteFeedCursor currentCursor,
        IReadOnlyList<(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)> writes,IReadOnlyList<SqlWriteReceipt>? window=null,IReadOnlyList<SqlWriteReceipt>? materialNotes=null,IReadOnlyList<SqlWriteReceipt>? identityTexts=null,
        bool sameRootIdentityPair=false,IReadOnlyList<SqlWriteReceipt>? estimateColors=null,
        IReadOnlyList<(SqlPurchasePriceKeyCommand Command,SqlWriteReceipt Receipt)>? materialGroups=null,
        (SqlEstimateIdentityCommand Command,SqlWriteReceipt Receipt)? identityLabelGroup=null)=>
        currentCursor.Version==page.Cursor.Version && currentCursor.IsCompletedContinuationOf(page.Cursor) &&
        page.ProvesCellWrites(floor,window??writes.Select(w=>w.Receipt).ToArray(),exactFifo:true,
            ownedQtyMaps:writes.Where(w=>w.Command.addressedFinancialRoot?.Field=="qty")
                .Select(w=>new SqlWriteTarget(SqlWriteEntity.Position,w.Command.addressedFinancialRoot!.Position,"formulas")).ToHashSet(),
            ownedRateFormulaReceipts:writes.Where(w=>w.Command.OwnsFinancialRateKey).Select(w=>(w.Command.Intent,w.Receipt)).ToArray(),
            ownedMaterialNoteReceipts:materialNotes,ownedIdentityTextReceipts:identityTexts,sameRootIdentityPair:sameRootIdentityPair,
            ownedEstimateColorReceipts:estimateColors,ownedMaterialGroupReceipts:materialGroups,ownedIdentityLabelGroup:identityLabelGroup,
            sameRootWork:sameRootIdentityPair && writes is [var work] &&
                work.Command.addressedFinancialRoot?.Field is ("work_cost" or "work_sell")?work:null);

    internal static SqlFinancialGraphOriginal? AfterOwnFinancialRootSeries(SqlFinancialGraphOriginal displayed,
        IReadOnlyList<(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)> writes,
        IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> currentOperands,Guid session,SqlWriteFeedCursor floor,
        SqlWriteFeedPage page,SqlWriteFeedCursor currentCursor,Func<bool> termsCurrent,
        Func<IReadOnlyList<(long Position,long? Procurement)>,bool> currentRoots)
    {
        if(floor.ProtocolEpoch!=displayed.Identity.ProtocolEpoch || !ExactFinancialRootChain(displayed,writes,session,out var last))return null;
        return AfterVerifiedFinancialRootChain(displayed,writes,currentOperands,last,floor,page,currentCursor,termsCurrent,currentRoots,null);
    }

    // Both numeric-only and mixed windows enter here only after proving the
    // exact FIFO of immutable commands/receipts. Native membership, operands,
    // terms and the complete ordered journal are independent proofs.
    private static SqlFinancialGraphOriginal? AfterVerifiedFinancialRootChain(SqlFinancialGraphOriginal displayed,
        IReadOnlyList<(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)> writes,
        IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> currentOperands,SqlFinancialGraphCommand? last,SqlWriteFeedCursor floor,
        SqlWriteFeedPage page,SqlWriteFeedCursor currentCursor,Func<bool> termsCurrent,
        Func<IReadOnlyList<(long Position,long? Procurement)>,bool> currentRoots,IReadOnlyList<SqlWriteReceipt>? verifiedWindow,IReadOnlyList<SqlWriteReceipt>? materialNotes=null)
    {
        if(writes.Count==0)
            return last is null && verifiedWindow is {Count:>0} && currentOperands.Count==0 && floor.ProtocolEpoch==displayed.Identity.ProtocolEpoch &&
                OwnPage(floor,page,currentCursor,writes,verifiedWindow,materialNotes) && termsCurrent()?displayed:null;
        if(floor.ProtocolEpoch!=displayed.Identity.ProtocolEpoch || last is null ||
            !OwnPage(floor,page,currentCursor,writes,verifiedWindow,materialNotes) || !FinancialRootTerminalMatches(last,currentOperands))return null;
        // The native guard needs each touched root once. Derive first-occurrence
        // order from the already verified FIFO; never use dictionary order
        // to infer receipt order or accept a missing/reordered operation.
        var roots=writes.Select(w=>w.Command.addressedFinancialRoot!.Position).Distinct()
            .Select(id=>(Position:id,Procurement:currentOperands[id].ProcurementId)).ToArray();
        if(!termsCurrent() || !currentRoots(roots))return null;
        // Exact full calculation is already owned by the command chain; the
        // display reader still owns actual rows and visible canonical totals.
        return displayed with {Graph=last.ExpectedGraph};
    }

    // Same native Snapshot as the single batched operand reader. Reuse the
    // existing batched retained-procurement independent-root guard (including
    // no stages/children/acts/shipments/movements and ordinary area).
    internal static bool FinancialRootHasSystemTerms(SqlLinkedFinancialGraph.Snapshot graph) =>
        graph.Cells.TryGetValue(new(SqlWriteEntity.Contract,graph.OwnerId,"smr_mode"),out var mode) && mode.MatchesNative("systems");

    internal static bool FinancialRootHasPositionWorkPrices(SqlFinancialGraphOriginal original) =>
        original.EstimateCells && original.Graph.Cells.TryGetValue(
            new(SqlWriteEntity.Contract,original.Identity.ContractId,"smr_mode"),out var mode) && mode.MatchesNative("pos");

    // Same transaction as the receipt and addressed row proofs. Section-based
    // SMR needs the complete native section membership and exact amount bits,
    // not equal rounded totals, but no second financial graph/position scan.
    private static bool CurrentFinancialRootTerms(SqlConnection conn,SqlTransaction tx,SqlLinkedFinancialGraph.Snapshot graph,CancellationToken token) =>
        FinancialRootHasSystemTerms(graph)?SqlLinkedFinancialGraph.LiteralSystemTermsCurrent(conn,tx,graph,token):
            SqlLinkedFinancialGraph.LiteralTermsCurrent(conn,tx,graph,token);

    internal static SqlFinancialGraphOriginal? ReadOwnFinancialRootSeries(SqlConnection conn,SqlTransaction tx,
        SqlFinancialGraphOriginal displayed,IReadOnlyList<(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)> writes,
        IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> currentOperands,Guid session,SqlWriteFeedCursor floor,
        SqlWriteFeedPage page,SqlWriteFeedCursor currentCursor,CancellationToken token=default)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        try
        {
            return AfterOwnFinancialRootSeries(displayed,writes,currentOperands,session,floor,page,currentCursor,
                ()=>CurrentFinancialRootTerms(conn,tx,displayed.Graph,token),
                roots=>RequireCurrentFinancialRootRanges(conn,tx,displayed,currentOperands,roots,token));
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or InvalidDataException or ArgumentException or OverflowException)
        {return null;}
    }

    private static bool RequireCurrentFinancialRootRanges(SqlConnection conn,SqlTransaction tx,SqlFinancialGraphOriginal displayed,
        IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> currentOperands,IReadOnlyList<(long Position,long? Procurement)> roots,CancellationToken token)
    {
        if(roots.Count is <1 or >SqlSummaryPriceExchange.MaxRows)return false;
        var targets=new List<SummaryPlanClearTarget>(roots.Count);
        var purchasedSales=new Dictionary<long,long>();
        foreach(var root in roots)
        {
            if(!currentOperands.TryGetValue(root.Position,out var operand) ||
                operand.ProcurementId!=root.Procurement)return false;
            if(operand.Fact.Value is not null)
            {
                // Only a contractual sale/rate can reach the terminal checks with a non-NULL
                // fact. Its receipt already compared that exact native fact.
                // Verify the same retained procurement and all root ranges,
                // without the unrelated NULL-fact requirement of plan clear.
                if(!AddressedFinancialRoot.HasRetainedFact(operand) ||
                    !purchasedSales.TryAdd(root.Position,operand.ProcurementId!.Value))return false;
                continue;
            }
            var id=operand.Sale.Identity;
            targets.Add(new(new(root.Position,id.SystemId,id.Name.Value as string??"",id.Unit.Value as string??""),root.Procurement));
        }
        if(targets.Count!=0)
            RequireIndependentExchangeRows(conn,tx,displayed.Identity,targets.Select(r=>r.Row.Position).ToArray(),
                standalone:false,token:token,snapshot:true,planFacts:targets);
        return purchasedSales.Count==0 || IndependentCompanyRowsCurrent(conn,tx,displayed.Identity,
            purchasedSales.Keys.ToArray(),token,confirmedSupplierRoots:purchasedSales);
    }

    // Bind the nonfinancial note slots separately, while the actual ordered
    // feed still includes every numeric and note receipt in submission order.
    internal sealed record FinancialRootNoteRead(SqlFinancialGraphOriginal Original,IReadOnlyDictionary<long,SqlNoteWriteBaseline> Notes,
        IReadOnlySet<Guid> Operations,IReadOnlyDictionary<long,SqlMaterialMarkupOriginal>? NoteOperands=null);

    internal static FinancialRootNoteRead? ReadOwnFinancialRootMixedSeries(SqlConnection conn,SqlTransaction tx,
        SqlFinancialGraphOriginal displayed,FinancialRootSeries series,IReadOnlyList<(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)> window,
        IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> currentOperands,IReadOnlyDictionary<long,SqlNoteWriteBaseline> originals,
        Guid session,SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteFeedCursor cursor,CancellationToken token,SqlFinancialGraphOriginal? proofBasis=null,IReadOnlyDictionary<long,SqlMaterialMarkupOriginal>? noteOperands=null)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        try
        {
            return AfterOwnFinancialRootMixedSeries(displayed,series,window,currentOperands,originals,session,floor,page,cursor,
                ids=>SqlPlainPositionRead.ReadSchema32Notes(conn,tx,ids.Select(id=>(displayed.Identity.ContractId,id)).ToArray(),
                    token:token,field:window.Any(w=>w.Adapter is SqlSchema32NoteCommand {IsSingleMaterialNote:true})?"cost_note":"note",estimateScalarOnly:true).ToDictionary(n=>n.PositionId),
                ()=>CurrentFinancialRootTerms(conn,tx,displayed.Graph,token),
                roots=>RequireCurrentFinancialRootRanges(conn,tx,displayed,currentOperands,roots,token),proofBasis,noteOperands);
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or InvalidDataException or ArgumentException or OverflowException){return null;}
    }

    internal static FinancialRootNoteRead? AfterOwnFinancialRootMixedSeries(SqlFinancialGraphOriginal displayed,FinancialRootSeries series,
        IReadOnlyList<(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)> window,IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> currentOperands,
        IReadOnlyDictionary<long,SqlNoteWriteBaseline> originals,Guid session,SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteFeedCursor cursor,
        Func<IReadOnlyList<long>,IReadOnlyDictionary<long,SqlNoteWriteBaseline>> readNotes,Func<bool> termsCurrent,
        Func<IReadOnlyList<(long Position,long? Procurement)>,bool> currentRoots,SqlFinancialGraphOriginal? proofBasis=null,IReadOnlyDictionary<long,SqlMaterialMarkupOriginal>? noteOperands=null)
    {
        proofBasis??=displayed;
        if(proofBasis.Identity!=displayed.Identity || proofBasis.FixtureNonce!=displayed.FixtureNonce ||
            !SqlLinkedFinancialGraph.Same(proofBasis.Graph,displayed.Graph))return null;
        var noteWrites=CaptureFinancialRootNotes(proofBasis,series,window,originals,session,out var numbers,out var last);
        if(noteWrites is null)return null;
        var noteIds=noteWrites.Keys.ToArray();
        if((noteOperands is not null || noteWrites.Values.Any(n=>n.Command.IsSingleMaterialNote)) &&
            !MatchesFinancialRootNoteOperands(proofBasis,series,noteIds,noteOperands))return null;
        var receipts=window.Select(w=>w.Receipt).ToArray();
        var current=readNotes(noteIds);
        if(current.Count!=noteWrites.Count || !MatchesFinancialRootNotes(proofBasis,series,noteWrites,current))return null;
        var materialNotes=noteWrites.Values.Where(w=>w.Command.IsSingleMaterialNote).Select(w=>w.Receipt).ToArray();
        var terminal=AfterVerifiedFinancialRootChain(displayed,numbers,currentOperands,last,floor,page,cursor,termsCurrent,currentRoots,
            receipts,materialNotes.Length==0?null:materialNotes);
        return terminal is null?null:new(terminal,current,receipts.Select(r=>r.OperationId).ToHashSet(),noteOperands);
    }

    internal static Dictionary<long,(SqlSchema32NoteCommand Command,SqlWriteReceipt Receipt)>? CaptureFinancialRootNotes(
        SqlFinancialGraphOriginal displayed,FinancialRootSeries series,IReadOnlyList<(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)> window,
        IReadOnlyDictionary<long,SqlNoteWriteBaseline> originals,Guid session,out (SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)[] numbers,
        bool allowMixedEstimateColor=false)=>
        CaptureFinancialRootNotes(displayed,series,window,originals,session,out numbers,out _,allowMixedEstimateColor);

    private static Dictionary<long,(SqlSchema32NoteCommand Command,SqlWriteReceipt Receipt)>? CaptureFinancialRootNotes(
        SqlFinancialGraphOriginal displayed,FinancialRootSeries series,IReadOnlyList<(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)> window,
        IReadOnlyDictionary<long,SqlNoteWriteBaseline> originals,Guid session,out (SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)[] numbers,
        out SqlFinancialGraphCommand? last,bool allowMixedEstimateColor=false)
    {
        numbers=[];last=null;
        if(window.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands || session==Guid.Empty)return null;
        var notes=new Dictionary<long,(SqlSchema32NoteCommand,SqlWriteReceipt)>();var financial=new List<(SqlFinancialGraphCommand,SqlWriteReceipt)>();
        var roots=new HashSet<long>();var operations=new HashSet<Guid>();
        foreach(var (adapter,receipt) in window)
        {
            if(!operations.Add(receipt.OperationId))return null;
            if(adapter is SqlFinancialGraphCommand graph && ReferenceEquals(graph.financialRootSeries,series) && graph.OwnFinancialRootValue(receipt,session) is {} scalar)
            {
                if(notes.ContainsKey(scalar.Target.Id))return null;
                roots.Add(scalar.Target.Id);financial.Add((graph,receipt));
            }
            else if(adapter is SqlSchema32NoteCommand note && series.OwnNote(displayed,note,receipt,session,originals) is {} value)
            {
                if(roots.Contains(value.Target.Id) || !notes.TryAdd(value.Target.Id,(note,receipt)))return null;
            }
            else return null;
        }
        bool mixedFields=notes.Values.Select(n=>n.Item1.Intent.Changes[0].Target.Field).Distinct().Count()!=1;
        if(notes.Count==0 || mixedFields && !(allowMixedEstimateColor && notes.Values.Count(n=>n.Item1.IsDirectEstimateColor)==1 &&
            notes.Values.All(n=>n.Item1.IsDirectEstimateColor || n.Item1.IsDirectEstimateTextReadback &&
                n.Item1.Intent.Changes[0].Target.Field=="note")) ||
            financial.Count!=0 && !ExactFinancialRootChain(displayed,financial,session,out last))return null;
        numbers=financial.ToArray();return notes;
    }

    internal static bool MatchesFinancialRootNoteOperands(SqlFinancialGraphOriginal proofBasis,FinancialRootSeries series,
        IReadOnlyCollection<long> ids,IReadOnlyDictionary<long,SqlMaterialMarkupOriginal>? operands) =>
        operands is not null && operands.Count==ids.Count && ids.All(id=>series.Operands.TryGetValue(id,out var before) &&
            operands.TryGetValue(id,out var current) && SameFinancialRootOperands(before,current,allowAdditionalQuantity:true,allowAdditionalWork:true) &&
            AddressedFinancialRoot.MatchesGraph(proofBasis,current));

    // A full native Snapshot includes unrelated roots. Select by the proved
    // receipt addresses, never by scanning that whole map. A missing operand
    // stays missing: the caller's exact-count and per-root checks must fail.
    internal static Dictionary<long,SqlMaterialMarkupOriginal> SelectFinancialRootOperands(
        IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> all,IEnumerable<long> ids)
    {
        var selected=new Dictionary<long,SqlMaterialMarkupOriginal>();
        foreach(var id in ids)
            if(all.TryGetValue(id,out var row))selected[id]=row;
        return selected;
    }

    internal static bool MatchesFinancialRootNotes(SqlFinancialGraphOriginal displayed,FinancialRootSeries series,
        IReadOnlyDictionary<long,(SqlSchema32NoteCommand Command,SqlWriteReceipt Receipt)> writes,
        IReadOnlyDictionary<long,SqlNoteWriteBaseline> observed) => writes.All(w=>observed.TryGetValue(w.Key,out var note) &&
            series.MatchesNoteNative(displayed,w.Key,note) && MatchesRootNoteReadback(w.Value.Command,w.Value.Receipt,note));

    // One exact reverse pair can advance the previously confirmed label's
    // raw formula witness in VerifyRootTextBatch. No inferred catalog, no
    // arbitrary later edit: the typed numeric reservation owns this label.
    internal sealed record FinancialIdentityPairReadback(SqlFinancialGraphOriginal Basis,FinancialRootSeries Series,
        SqlEstimateIdentityOriginal Source,SqlEstimateIdentityCommand Text,SqlWriteReceipt TextReceipt,
        SqlFinancialGraphCommand Number,SqlWriteReceipt NumberReceipt,Guid Session)
    {
        internal SqlWriteValue? TerminalMap(SqlEstimateIdentityOriginal observed)
        {
            if(Number.financialRootReservation is not {} token || token.Label is not {} label ||
                !ReferenceEquals(label.Source,Source) || !ReferenceEquals(label.Command,Text) || !ReferenceEquals(label.Receipt,TextReceipt) ||
                !ReferenceEquals(Number.financialRootSeries,Series) || !Series.OwnsCommand(Number,Basis,token.Position,token.Field,token) ||
                !Series.MatchesIdentityCommandRole(Basis,token.Position,Text) ||
                !Series.OwnsReceipt(Number,NumberReceipt,Session) ||
                !ExactFinancialRootChain(label.Original,[(Number,NumberReceipt)],Session,out _) ||
                Text.CompanyFinancialRootTextAfter(Source,TextReceipt,Session) is not {} after ||
                !observed.EstimateCells || observed.Owner!=Source.Owner || observed.Nonce!=Source.Nonce ||
                observed.HasChildren(after.Id) || !observed.Rows.TryGetValue(after.Id,out var row) ||
                row!=(after with {Quantity=token.After.Quantity??after.Quantity,Formulas=token.After.Plan.Formulas}))return null;
            return row.Formulas;
        }
    }

    private static IReadOnlySet<Guid>? MatchSameRowFinancialIdentityPair(SqlFinancialGraphOriginal displayed,FinancialRootSeries series,
        SqlEstimateIdentityOriginal source,SqlEstimateIdentityOriginal observed,SqlFinancialGraphOriginal current,
        IReadOnlyList<(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)> window,
        IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> operands,IReadOnlySet<Guid> persistedTextOperations,
        Guid session,SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteFeedCursor cursor)
    {
        bool textFirst=window[0].Adapter is SqlEstimateIdentityCommand;
        var label=window[textFirst?0:1];var amount=window[textFirst?1:0];
        if(label.Adapter is not SqlEstimateIdentityCommand text || amount.Adapter is not SqlFinancialGraphCommand number ||
            number.financialRootReservation is not {} token || !series.OwnsCommand(number,displayed,token.Position,token.Field,token) ||
            !series.MatchesIdentityCommandRole(displayed,token.Position,text) ||
            !series.OwnsReceipt(number,amount.Receipt,session) || !operands.TryGetValue(token.Position,out var actual) ||
            !persistedTextOperations.SetEquals([label.Receipt.OperationId]) ||
            !OwnPage(floor,page,cursor,[(number,amount.Receipt)],window.Select(w=>w.Receipt).ToArray(),
                identityTexts:[label.Receipt],sameRootIdentityPair:true))return null;
        try
        {
            SqlLinkedFinancialGraph.Snapshot graph;
            SqlMaterialMarkupOriginal terminal;
            if(textFirst)
            {
                var proof=new FinancialIdentityPairReadback(displayed,series,source,text,label.Receipt,number,amount.Receipt,session);
                if(proof.TerminalMap(observed) is null)return null;
                graph=number.ExpectedGraph;terminal=token.After;
            }
            else
            {
                if(series.ConfirmedIdentityAfterNumber(displayed,source,token.Position,number,amount.Receipt,session) is not {} beforeText ||
                    text.CompanyFinancialRootTextAfter(source,label.Receipt,session,beforeText) is not {} after ||
                    observed.HasChildren(after.Id) || !observed.Rows.TryGetValue(after.Id,out var native) || native!=after ||
                    !ExactFinancialRootChain(displayed,[(number,amount.Receipt)],session,out _))return null;
                terminal=RebaseOperandIdentity(token.After,beforeText,after);
                var delta=label.Receipt.Changes[0];graph=number.ExpectedGraph.ProjectCell(new(delta.Target,delta.Before,delta.After));
            }
            return SameFinancialRootOperands(terminal,actual,allowAdditionalQuantity:true,allowAdditionalWork:true) && AddressedFinancialRoot.MatchesGraph(current,actual) &&
                SqlLinkedFinancialGraph.Same(graph,current.Graph)?window.Select(w=>w.Receipt.OperationId).ToHashSet():null;
        }
        catch(Exception ex) when(ex is ArgumentException or SqlWriteDependencyException or InvalidDataException or OverflowException){return null;}
    }

    // Identity text changes the financial graph's name/unit, unlike a note.
    // Reconcile only the actual complete native publication, with the
    // persisted catalog proof from VerifyRootTextBatch; do not retain an
    // optimistic graph as native evidence or infer a catalog from display.
    internal static IReadOnlySet<Guid>? MatchFinancialRootIdentitySeries(SqlFinancialGraphOriginal displayed,FinancialRootSeries series,
        SqlEstimateIdentityOriginal source,SqlEstimateIdentityOriginal observed,SqlFinancialGraphOriginal current,
        IReadOnlyList<(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)> window,
        IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> operands,IReadOnlySet<Guid> persistedTextOperations,
        Guid session,SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteFeedCursor cursor,
        IReadOnlyDictionary<long,SqlNoteWriteBaseline>? originalNotes=null,IReadOnlyDictionary<long,SqlNoteWriteBaseline>? observedNotes=null)
    {
        if(window.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands || session==Guid.Empty ||
            floor.ProtocolEpoch!=displayed.Identity.ProtocolEpoch || current.Identity!=displayed.Identity ||
            current.FixtureNonce!=displayed.FixtureNonce || observed.Owner!=source.Owner || observed.Nonce!=source.Nonce ||
            !observed.EstimateCells || observed.Owner!=current.Identity)return null;
        bool sameRowPair=window.Count==2 && window.All(w=>w.Receipt.Changes.Count>0) &&
            window[0].Receipt.Changes[0].Target.Id==window[1].Receipt.Changes[0].Target.Id;
        bool notePair=sameRowPair && window.Count(w=>w.Adapter is SqlSchema32NoteCommand)==1 &&
            window.Count(w=>w.Adapter is SqlEstimateIdentityCommand)==1;
        if(sameRowPair && !notePair)
            return MatchSameRowFinancialIdentityPair(displayed,series,source,observed,current,window,operands,persistedTextOperations,
                session,floor,page,cursor);
        var ids=new HashSet<long>();var operations=new HashSet<Guid>();
        var numbers=new List<(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)>();
        var texts=new List<(SqlWriteReceipt Receipt,SqlEstimateIdentityOriginal.Row After)>();
        var notes=new Dictionary<long,(SqlSchema32NoteCommand Command,SqlWriteReceipt Receipt)>();
        bool noteFirst=notePair && window[0].Adapter is SqlSchema32NoteCommand;
        SqlEstimateIdentityCommand? pairLabel=notePair?(SqlEstimateIdentityCommand)window[noteFirst?1:0].Adapter:null;
        var pairReceipt=notePair?window[noteFirst?1:0].Receipt:null;
        foreach(var (adapter,receipt) in window)
        {
            if(!operations.Add(receipt.OperationId) || receipt.Changes.Count==0)return null;
            if(adapter is SqlFinancialGraphCommand number && ReferenceEquals(number.financialRootSeries,series) &&
                number.OwnFinancialRootValue(receipt,session) is {} scalar && ids.Add(scalar.Target.Id))
                numbers.Add((number,receipt));
            else if(adapter is SqlEstimateIdentityCommand text && text.CompanyFinancialRootTextAfter(source,receipt,session) is {} terminal &&
                (ids.Add(terminal.Id) || notePair && noteFirst) && series.MatchesIdentityCommandRole(displayed,terminal.Id,text) &&
                series.MatchesIdentityOriginal(displayed,source,terminal.Id,receipt.Changes[0].Target.Field))
                texts.Add((receipt,terminal));
            else if(adapter is SqlSchema32NoteCommand note && originalNotes?.GetValueOrDefault(receipt.Changes[0].Target.Id) is {} prior &&
                (ids.Add(prior.PositionId) || notePair && !noteFirst) &&
                (notePair && !noteFirst?series.OwnNoteAfterLabel(displayed,source,note,receipt,prior,pairLabel!,pairReceipt!,session):
                    series.OwnNote(displayed,note,receipt,session,originalNotes))?.Target.Id==prior.PositionId &&
                notes.TryAdd(prior.PositionId,(note,receipt))) { }
            else return null;
        }
        var materialNotes=notes.Values.Where(w=>w.Command.IsSingleMaterialNote).Select(w=>w.Receipt).ToArray();
        var estimateColors=notes.Values.Where(w=>w.Command.IsDirectEstimateColor).Select(w=>w.Receipt).ToArray();
        if(estimateColors.Length>1 || texts.Count==0 || !persistedTextOperations.SetEquals(texts.Select(t=>t.Receipt.OperationId)) ||
            notes.Count!=0 && (originalNotes?.Count!=notes.Count || observedNotes?.Count!=notes.Count) ||
            !OwnPage(floor,page,cursor,numbers,window.Select(w=>w.Receipt).ToArray(),
                materialNotes:materialNotes.Length==0?null:materialNotes,identityTexts:texts.Select(t=>t.Receipt).ToArray(),sameRootIdentityPair:notePair,
                estimateColors:estimateColors.Length==0?null:estimateColors))return null;
        if(notePair)
        {
            var (id,write)=notes.Single();var before=originalNotes![id];
            if(!observedNotes!.TryGetValue(id,out var terminalNote))return null;
            var rebased=series.NoteAfterLabel(displayed,source,before,pairLabel!,pairReceipt!,session);
            if(rebased is null || terminalNote.Field!=rebased.Field || !SqlPlainPositionRead.SameIdentity(rebased,terminalNote) ||
                !terminalNote.OriginalNote.Equals(write.Receipt.Changes[0].After))return null;
        }
        else if(notes.Count!=0 && (!MatchesFinancialRootNotes(displayed,series,notes,observedNotes!) ||
            !MatchesFinancialRootNoteOperands(displayed,series,notes.Keys,SelectFinancialRootOperands(operands,notes.Keys))))return null;
        var graph=displayed.Graph;
        if(numbers.Count!=0)
        {
            if(!ExactFinancialRootChain(displayed,numbers,session,out var last) ||
                !FinancialRootTerminalMatches(last,SelectFinancialRootOperands(operands,numbers.Select(n=>n.Command.addressedFinancialRoot!.Position))))return null;
            graph=last.ExpectedGraph;
        }
        foreach(var (receipt,after) in texts)
        {
            if(!MatchesFinancialRootIdentityLabelOperand(source,observed,current,series,after,operands))return null;
            try
            {
                var delta=receipt.Changes[0];
                graph=graph.ProjectCell(new(delta.Target,delta.Before,delta.After));
            }
            catch(Exception ex) when(ex is ArgumentException or SqlWriteDependencyException or InvalidDataException or OverflowException){return null;}
        }
        return SqlLinkedFinancialGraph.Same(graph,current.Graph)?operations:null;
    }

    // The complete reader and the addressed label-only reader use the same
    // native row/operand postimage check. Only the text and actual generated
    // catalog identity may differ; raw monetary inputs absolutely must not.
    private static bool MatchesFinancialRootIdentityLabelOperand(SqlEstimateIdentityOriginal source,SqlEstimateIdentityOriginal observed,
        SqlFinancialGraphOriginal terminal,FinancialRootSeries series,SqlEstimateIdentityOriginal.Row after,
        IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> operands,bool requireWorkPrice=false)
    {
        var id=after.Id;
        if(!observed.Rows.TryGetValue(id,out var native) || native!=after || observed.HasChildren(id) ||
            !source.Rows.TryGetValue(id,out var old) || !series.Operands.TryGetValue(id,out var prior) ||
            !operands.TryGetValue(id,out var actual))return false;
        try
        {
            var rebased=RebaseOperandIdentity(prior,old,after);
            return SameFinancialRootOperands(rebased,actual,allowAdditionalQuantity:true,allowAdditionalWork:true,requireWorkPrice:requireWorkPrice) &&
                AddressedFinancialRoot.MatchesGraph(terminal,actual);
        }
        catch(Exception ex) when(ex is ArgumentException or SqlWriteDependencyException or InvalidDataException or OverflowException){return false;}
    }

    internal sealed record FinancialIdentityLabelsRead(SqlFinancialGraphOriginal Original,SqlEstimateIdentityOriginal Identity,
        FinancialRootSeries Roots,IReadOnlySet<Guid> Operations,SqlFinancialGraphOriginal ParentOriginal,FinancialRootSeries ParentRoots)
    {
        // Exact separately guarded material-group-only opening operands. No
        // scalar authority is added to either retained root series.
        internal IReadOnlyDictionary<long,SqlMaterialMarkupOriginal>? GroupOnlyOpening {get;init;}
    }

    // Label windows do not require a second whole financial graph. A
    // disjoint addressed numeric chain may share the same actual receipt
    // window, but never a same-root or unverified intermediate postimage.
    // Reuse the existing native identity quantity/rate reducers.
    private static SqlEstimateIdentityOriginal? AdvanceIdentityRootNumbers(SqlEstimateIdentityOriginal identity,
        IReadOnlyList<(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)> numbers,
        IReadOnlyDictionary<long,SqlEstimateIdentityOriginal.Row> actualRows,IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> operands,Guid session)
    {
        var quantities=new List<(SqlEstimateIdentityOriginal.Row Native,SqlWriteAppliedChange Quantity,SqlWriteAppliedChange Formulas)>();
        var rates=new List<(SqlEstimateIdentityOriginal.Row Native,SqlWriteAppliedChange? Quantity,
            SqlMaterialMarkupOriginal Operand,IReadOnlyList<SqlWriteAppliedChange> Rates,SqlWriteAppliedChange Formulas)>();
        var planClears=new HashSet<long>();
        foreach(var (command,receipt) in numbers)
        {
            if(command.OwnFinancialRootValue(receipt,session) is not {} delta ||
                !actualRows.TryGetValue(delta.Target.Id,out var row) || row.Id!=delta.Target.Id ||
                !identity.Rows.TryGetValue(row.Id,out var old) ||
                !operands.TryGetValue(row.Id,out var operand) || operand.PositionId!=row.Id || operand.Sale.Identity.SystemId!=row.System ||
                operand.Quantity is not {} quantity || !quantity.Equals(row.Quantity) ||
                !operand.Sale.Identity.Name.Equals(row.Name) || !operand.Sale.Identity.Unit.Equals(row.Unit) ||
                !operand.Sale.Identity.CatalogId.Equals(row.Catalog) || !operand.Plan.Formulas.Equals(row.Formulas))return null;
            if(AddressedFinancialRoot.IsWorkField(delta.Target.Field))
            {
                if(row!=old)return null;
                continue;
            }
            if(receipt.Changes.SingleOrDefault(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,row.Id,"formulas")) is not {} formulas)return null;
            if(delta.Target.Field=="qty")quantities.Add((row,delta,formulas));
            else
            {
                rates.Add((row,null,operand,[delta],formulas));
                if(command.OwnsFinancialPlanClear(receipt,session))planClears.Add(row.Id);
            }
        }
        var result=quantities.Count==0?identity:identity.AfterOwnFinancialRootQuantities(identity.Nonce,identity.Owner,quantities);
        return result is null || rates.Count==0?result:result.AfterOwnFinancialRootRates(result.Nonce,result.Owner,rates,ownedPlanClears:planClears);
    }

    // Exact ordered own feed and persisted catalog artifacts, current native
    // rows/operands and the existing terms/range checks jointly authorize a
    // bounded projection. Materials/Summary and parent can share that graph.
    internal static FinancialIdentityLabelsRead? AfterOwnFinancialRootIdentityLabels(SqlFinancialGraphOriginal displayed,
        FinancialRootSeries series,SqlEstimateIdentityOriginal source,IReadOnlyList<(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)> window,
        IReadOnlyDictionary<long,SqlEstimateIdentityOriginal.Row> actualRows,IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> operands,
        Guid session,SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteFeedCursor cursor,
        Func<SqlEstimateIdentityOriginal,(SqlEstimateIdentityCommand Command,SqlWriteReceipt Receipt)[],SqlFinancialGraphOriginal,IReadOnlySet<Guid>> persistedText,
        Func<SqlLinkedFinancialGraph.Snapshot,bool> termsCurrent,Func<IReadOnlyList<(long Position,long? Procurement)>,bool> currentRoots,
        SqlFinancialGraphOriginal? parentOriginal=null,FinancialRootSeries? parentSeries=null,bool allowNumbers=false)
    {
        var groupIds=window.Count==1 && window[0].Adapter is SqlEstimateIdentityCommand group &&
            group.IsSummaryGroupText!=displayed.EstimateCells && (!group.IsSummaryGroupText || parentOriginal is {EstimateCells:true})
            ?group.CompanyFinancialGroupLabelIds(source):null;
        int selectedCount=groupIds?.Count??window.Count;
        if(session==Guid.Empty || window.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands ||
            actualRows.Count!=selectedCount || operands.Count!=selectedCount || displayed.Identity!=source.Owner ||
            displayed.FixtureNonce!=source.Nonce || !source.EstimateCells || !IsIndependentCompanyQuantityOwner(displayed.Identity) ||
            displayed.SummaryLink is not null || displayed.Graph.HasOtherContract ||
            floor.ProtocolEpoch!=displayed.Identity.ProtocolEpoch || (parentOriginal is null)!=(parentSeries is null))return null;
        var writes=new List<(SqlEstimateIdentityCommand Command,SqlWriteReceipt Receipt)>(window.Count);
        var numbers=new List<(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)>();
        var ids=new HashSet<long>();var operations=new HashSet<Guid>();
        var numericIds=new List<long>();
        foreach(var (adapter,receipt) in window)
        {
            if(!operations.Add(receipt.OperationId))return null;
            if(groupIds is not null && adapter is SqlEstimateIdentityCommand groupCommand)
            {
                if(!groupCommand.MatchesCompanyFinancialGroupLabelReceipt(receipt,session) ||
                    groupIds.Any(id=>!ids.Add(id) || !series.MatchesIdentityOriginal(displayed,source,id,receipt.Changes[0].Target.Field) ||
                        groupCommand.IsSummaryGroupText && (displayed.IndependentCompanyQuantities?.Contains(id)!=true ||
                            series.Operands[id].ProcurementId is not null || !operands.TryGetValue(id,out var actual) || actual.ProcurementId is not null)))return null;
                writes.Add((groupCommand,receipt));
            }
            else if(adapter is SqlEstimateIdentityCommand command &&
                receipt.Changes is [{Target:{Entity:SqlWriteEntity.Position,Field:"name" or "unit"}} delta] &&
                !delta.Before.Equals(delta.After) && ids.Add(delta.Target.Id) &&
                series.MatchesIdentityOriginal(displayed,source,delta.Target.Id,delta.Target.Field) &&
                series.MatchesIdentityCommandRole(displayed,delta.Target.Id,command))
                writes.Add((command,receipt));
            else if(allowNumbers && adapter is SqlFinancialGraphCommand number && ReferenceEquals(number.financialRootSeries,series) &&
                number.OwnFinancialRootValue(receipt,session) is {} scalar && ids.Add(scalar.Target.Id))
            {numbers.Add((number,receipt));numericIds.Add(scalar.Target.Id);}
            else return null;
        }
        var labelIds=groupIds?.ToArray()??writes.Select(w=>w.Receipt.Changes[0].Target.Id).ToArray();
        if(writes.Count==0 || !ids.SetEquals(actualRows.Keys) || !ids.SetEquals(operands.Keys) ||
            !OwnPage(floor,page,cursor,numbers,window.Select(w=>w.Receipt).ToArray(),
                identityTexts:groupIds is null?writes.Select(w=>w.Receipt).ToArray():null,
                identityLabelGroup:groupIds is null?null:writes.Single()) ||
            source.AfterOwnFinancialRootLabels(writes,labelIds.Where(actualRows.ContainsKey).ToDictionary(id=>id,id=>actualRows[id]),session)
                is not {} labelIdentity)return null;
        var identity=labelIdentity;
        var numericGraph=displayed.Graph;
        var numericOperands=SelectFinancialRootOperands(operands,numericIds);
        var labelOperands=SelectFinancialRootOperands(operands,labelIds);
        if(numbers.Count!=0)
        {
            if(!ExactFinancialRootChain(displayed,numbers,session,out var last) ||
                !FinancialRootTerminalMatches(last,numericOperands) ||
                AdvanceIdentityRootNumbers(labelIdentity,numbers,actualRows,numericOperands,session) is not {} advanced)return null;
            numericGraph=last.ExpectedGraph;identity=advanced;
        }
        var graph=numericGraph;
        foreach(var (_,receipt) in writes)
            foreach(var delta in receipt.Changes)
            {
                if(!graph.Cells.TryGetValue(delta.Target,out var before) || !before.Equals(delta.Before))return null;
                if(!delta.Before.Equals(delta.After))graph=graph.ProjectCell(new(delta.Target,delta.Before,delta.After));
            }

        // The numeric chain's actual terminal is preserved first, and
        // only disjoint label edges are added. Never split the own page.
        FinancialRootSeries? Advance(FinancialRootSeries retained,SqlFinancialGraphOriginal original,SqlFinancialGraphOriginal terminal)
        {
            var beforeLabels=original;
            if(numbers.Count!=0)
            {
                foreach(var (id,actual) in numericOperands)
                    if(!retained.Operands.TryGetValue(id,out var prior) ||
                        prior.Quantity is not null && actual.Quantity is null ||
                        prior.WorkCost is not null && actual.WorkCost is null ||
                        prior.WorkSell is not null && actual.WorkSell is null ||
                        prior.WorkPrice is not null && actual.WorkPrice is null)return null;
                beforeLabels=original with {Graph=numericGraph};
                if(retained.AdvanceOwn(beforeLabels,numbers,numericOperands,session) is not {} advanced)return null;
                retained=advanced;
            }
            return retained.AdvanceOwnIdentityLabels(beforeLabels,terminal,source,identity,writes,labelOperands,session);
        }
        var terminal=displayed with {Graph=graph};
        var roots=Advance(series,displayed,terminal);
        if(roots is null)return null;
        var parentTerminal=terminal;var parentRoots=roots;
        if(parentOriginal is not null && (!ReferenceEquals(parentOriginal,displayed) || !ReferenceEquals(parentSeries,series)))
        {
            if(parentOriginal.Identity!=displayed.Identity || parentOriginal.FixtureNonce!=displayed.FixtureNonce ||
                parentOriginal.SummaryLink is not null || parentOriginal.Graph.HasOtherContract ||
                !SqlLinkedFinancialGraph.Same(parentOriginal.Graph,displayed.Graph))return null;
            parentTerminal=parentOriginal with {Graph=graph};
            parentRoots=Advance(parentSeries!,parentOriginal,parentTerminal);
            if(parentRoots is null)return null;
        }
        var selected=ids.Select(id=>(Position:id,Procurement:operands[id].ProcurementId)).ToArray();
        return persistedText(identity,writes.ToArray(),terminal).SetEquals(writes.Select(w=>w.Receipt.OperationId)) &&
            termsCurrent(terminal.Graph) && currentRoots(selected)
            ? new(terminal,identity,roots,operations,parentTerminal,parentRoots):null;
    }

    internal static FinancialIdentityLabelsRead? ReadOwnFinancialRootIdentityLabels(SqlConnection conn,SqlTransaction tx,
        SqlFinancialGraphOriginal displayed,FinancialRootSeries series,SqlEstimateIdentityOriginal source,
        IReadOnlyList<(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)> window,
        IReadOnlyDictionary<long,SqlEstimateIdentityOriginal.Row> actualRows,IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> operands,
        Guid session,SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteFeedCursor cursor,CancellationToken token,
        SqlFinancialGraphOriginal? parentOriginal=null,FinancialRootSeries? parentSeries=null,bool allowNumbers=false)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        try
        {
            return AfterOwnFinancialRootIdentityLabels(displayed,series,source,window,actualRows,operands,session,floor,page,cursor,
                (identity,writes,terminal)=>writes is [var group] && group.Command.CompanyFinancialGroupLabelIds(source) is not null
                    ?group.Command.VerifyCompanyFinancialGroupLabelReceipt(conn,tx,identity,group.Receipt,token)
                    :SqlEstimateIdentityCommand.VerifyRootTextBatch(conn,tx,identity,writes,token,terminal),
                graph=>CurrentFinancialRootTerms(conn,tx,graph,token),
                roots=>RequireCurrentFinancialRootRanges(conn,tx,displayed,operands,roots,token),parentOriginal,parentSeries,allowNumbers);
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or InvalidDataException or ArgumentException or OverflowException){return null;}
    }

    internal static IReadOnlySet<Guid>? ReadFinancialRootIdentitySeries(SqlConnection conn,SqlTransaction tx,
        SqlFinancialGraphOriginal displayed,FinancialRootSeries series,SqlEstimateIdentityOriginal source,
        SqlEstimateIdentityOriginal observed,SqlFinancialGraphOriginal current,
        IReadOnlyList<(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)> window,
        IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> operands,IReadOnlySet<Guid> persistedTextOperations,
        Guid session,SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteFeedCursor cursor,CancellationToken token,
        IReadOnlyDictionary<long,SqlNoteWriteBaseline>? originalNotes=null,IReadOnlyDictionary<long,SqlNoteWriteBaseline>? observedNotes=null)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        try
        {
            if(MatchFinancialRootIdentitySeries(displayed,series,source,observed,current,window,operands,persistedTextOperations,
                session,floor,page,cursor,originalNotes,observedNotes) is not {} operations)return null;
            var ids=window.Select(w=>w.Receipt.Changes.First(c=>c.Target.Field!="formulas").Target.Id).Distinct().ToArray();
            return SqlLinkedFinancialGraph.LiteralTermsCurrent(conn,tx,current.Graph,token) &&
                RequireCurrentFinancialRootRanges(conn,tx,current,operands,ids.Select(id=>(id,operands[id].ProcurementId)).ToArray(),token)?operations:null;
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or InvalidDataException or ArgumentException or OverflowException){return null;}
    }

    // Full native fallback after the same separately verified operands and
    // range/term proof. Never use an equal terminal graph alone as a receipt.
    // The full parent may have lost the optional grid projection. Only the
    // original ordered, sealed work series can substitute for that projection.
    // The caller must still verify native operands and membership ranges.
    internal static bool MatchesFullWorkSeries(SqlFinancialGraphOriginal displayed,
        IReadOnlyList<(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)> writes,
        SqlFinancialGraphOriginal current,Guid session,SqlWriteFeedCursor floor,
        SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint,SqlWriteFeedPage page) =>
        !checkpoint.HistoryLost && checkpoint.MinimumValidVersion<=floor.Version &&
        displayed.Identity.CompanyId is >0 && writes.Count is >0 and <=SqlWriteQueueMode.MaxPendingCommands &&
        writes.All(w=>w.Receipt.Changes is [{Target.Field:"work_cost" or "work_sell"}]) &&
        MatchesFinancialRootSeries(displayed,writes,current,session,floor,page,checkpoint.Cursor);

    internal static bool MatchesFinancialRootSeries(SqlFinancialGraphOriginal displayed,
        IReadOnlyList<(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)> writes,SqlFinancialGraphOriginal current,
        Guid session,SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteFeedCursor currentCursor)=>
        floor.ProtocolEpoch==displayed.Identity.ProtocolEpoch &&
        ExactFinancialRootChain(displayed,writes,session,out var last) && OwnPage(floor,page,currentCursor,writes) &&
        current.Identity==displayed.Identity && current.FixtureNonce==displayed.FixtureNonce &&
        SqlLinkedFinancialGraph.Same(last.ExpectedGraph,current.Graph);

    // The full canonical read may include another user's unrelated roots.
    // Retain every existing terminal receipt/native operand check, then use
    // the same selected native range as the sparse mixed FIFO. Never reread
    // an owner or procurement range once per confirmed physical root.
    internal static bool MatchesAddressedFinancialRootReceipts(SqlConnection conn,SqlTransaction tx,
        SqlFinancialGraphOriginal current,IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> operands,
        IReadOnlyDictionary<long,(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)> latest,Guid session,
        CancellationToken token=default)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        try
        {
            return VerifyAddressedFinancialRootReceipts(current,operands,latest,session,
                roots=>RequireCurrentFinancialRootRanges(conn,tx,current,operands,roots,token),token);
        }
        catch(SqlWriteDependencyException){return false;}
    }

    // Existing individual/concurrent differential check uses the same range
    // verifier with one physical root, not a second point SQL implementation.
    internal bool MatchesAddressedFinancialRootReceipt(SqlConnection conn,SqlTransaction tx,
        SqlFinancialGraphOriginal current,SqlMaterialMarkupOriginal operand,SqlWriteReceipt receipt,Guid session,
        CancellationToken token=default)=>MatchesAddressedFinancialRootReceipts(conn,tx,current,
            new Dictionary<long,SqlMaterialMarkupOriginal>{{operand.PositionId,operand}},
            new Dictionary<long,(SqlFinancialGraphCommand,SqlWriteReceipt)>{{operand.PositionId,(this,receipt)}},session,token);

    // Only the actual last receipt of each root is compared to the full
    // native row. The caller has already checked ALL intermediate receipts,
    // their ordered journal window and the net terminal values. A retained
    // full native operand map may have additional unrelated roots; never
    // include them in this bounded, exact membership request.
    internal static bool VerifyAddressedFinancialRootReceipts(SqlFinancialGraphOriginal current,
        IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> operands,
        IReadOnlyDictionary<long,(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)> latest,Guid session,
        Func<IReadOnlyList<(long Position,long? Procurement)>,bool> currentRoots,CancellationToken token=default)
    {
        if(latest.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands || session==Guid.Empty)return false;
        var roots=new List<(long Position,long? Procurement)>(latest.Count);
        var operations=new HashSet<Guid>();
        foreach(var (id,last) in latest)
        {
            token.ThrowIfCancellationRequested();
            var (command,receipt)=last;
            if(command.addressedFinancialRoot is not { } proof || proof.Position!=id ||
                !operations.Add(receipt.OperationId) || command.OwnFinancialRootValue(receipt,session) is null ||
                current.Identity!=command.original.Identity || current.FixtureNonce!=command.FixtureNonce ||
                !operands.TryGetValue(id,out var operand) || operand.ProcurementId is <=0 ||
                !proof.Advance(command.expected).MatchesNative(operand) ||
                !AddressedFinancialRoot.MatchesGraph(current,operand,allowSaleFact:proof.Field is "price" or "work_price") ||
                proof.Field=="work_price" && !AddressedFinancialRoot.SupportsWorkPrice(current,operand))return false;
            roots.Add((id,operand.ProcurementId));
        }
        return currentRoots(roots);
    }


    // The existing addressed work writer guards qty/sale/plan/map/identity
    // and procurement absence, but deliberately does not depend on the
    // opposite work column. No other physical-row overlap is admitted.
    internal bool AllowsOppositeWorkPeerAcknowledgement(SqlWriteReceipt receipt,Guid session,SqlWriteTarget peerTarget) =>
        OwnFinancialRootValue(receipt,session) is {} own && receipt.Changes.Count==1 &&
        own.Target.Entity==SqlWriteEntity.Position && peerTarget.Entity==SqlWriteEntity.Position &&
        own.Target.Id==peerTarget.Id && own.Target!=peerTarget &&
        AddressedFinancialRoot.IsWorkField(own.Target.Field) && AddressedFinancialRoot.IsWorkField(peerTarget.Field) &&
        !Intent.Changes.Any(c=>c.Target==peerTarget) && !Intent.Expectations.Any(e=>e.Target==peerTarget) &&
        !PrepareScope(Intent).TryGetMode(SqlWriteScopeKey.ForField(peerTarget),out _);

    // Full mixed acknowledgement only. Notifications are addresses, not
    // command kinds or our local history. Verify real immutable receipt(s),
    // exact current raw operands and the complete native Snapshot. History
    // may include only a proved two-step net-zero peer cycle or one opposite
    // work-field edge on the same physical root.
    internal static bool MatchesAddressedFinancialRootAndDistinctPeerWork(SqlConnection conn,SqlTransaction tx,
        SqlFinancialGraphOriginal before,SqlFinancialGraphOriginal current,
        IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> operands,
        IReadOnlyDictionary<long,(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)> latest,Guid session,
        SqlWriteNotification peer,CancellationToken token=default)=>
        MatchesAddressedFinancialRootWithObservedPeerWork(conn,tx,before,current,operands,latest,session,[peer],history:false,token);

    internal static bool MatchesAddressedFinancialRootAndNetZeroPeerWorkHistory(SqlConnection conn,SqlTransaction tx,
        SqlFinancialGraphOriginal before,SqlFinancialGraphOriginal current,
        IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> operands,
        IReadOnlyDictionary<long,(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)> latest,Guid session,
        IReadOnlyList<SqlWriteNotification> peers,CancellationToken token=default)=>
        peers.Count==2 && MatchesAddressedFinancialRootWithObservedPeerWork(conn,tx,before,current,operands,latest,session,peers,history:true,token);

    internal static bool MatchesAddressedFinancialRootAndOppositePeerWorkHistory(SqlConnection conn,SqlTransaction tx,
        SqlFinancialGraphOriginal before,SqlFinancialGraphOriginal current,
        IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> operands,
        IReadOnlyDictionary<long,(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)> latest,Guid session,
        SqlWriteNotification peer,CancellationToken token=default)=>
        MatchesAddressedFinancialRootWithObservedPeerWork(conn,tx,before,current,operands,latest,session,[peer],history:true,token);

    private static bool MatchesAddressedFinancialRootWithObservedPeerWork(SqlConnection conn,SqlTransaction tx,
        SqlFinancialGraphOriginal before,SqlFinancialGraphOriginal current,
        IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> operands,
        IReadOnlyDictionary<long,(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)> latest,Guid session,
        IReadOnlyList<SqlWriteNotification> peers,bool history,CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        bool netZeroHistory=history&&peers.Count==2;
        if(latest.Count!=1 || session==Guid.Empty || peers.Count is not (1 or 2) || !history&&peers.Count!=1 ||
            before.Identity!=current.Identity || before.FixtureNonce!=current.FixtureNonce ||
            !IsIndependentCompanyQuantityOwner(current.Identity) || before.SummaryLink is not null || current.SummaryLink is not null ||
            before.Graph.HasOtherContract || current.Graph.HasOtherContract || before.Graph.OwnerId!=current.Identity.ContractId ||
            current.Graph.OwnerId!=current.Identity.ContractId || !current.Graph.IsOrdinaryReadIn(tx) ||
            peers[0].Targets is not [var target] || target.Entity!=SqlWriteEntity.Position || !AddressedFinancialRoot.IsWorkField(target.Field) ||
            peers.Any(p=>p.ClientSessionId==Guid.Empty || p.ClientSessionId==session || p.OperationId==Guid.Empty ||
                p.ProtocolEpoch!=before.Identity.ProtocolEpoch || p.ClientSessionId!=peers[0].ClientSessionId ||
                p.Targets is not [var t] || t!=target) ||
            netZeroHistory && (peers[0].OperationId==peers[1].OperationId || peers[0].CommitVersion>=peers[1].CommitVersion) ||
            !SupportsSummaryWork(before,target.Id,target.Field) || !SupportsSummaryWork(current,target.Id,target.Field) ||
            !operands.TryGetValue(target.Id,out var row) || row.ProcurementId is not null || row.Fact.Value is not null ||
            row.Quantity is null || row.WorkCost is null || row.WorkSell is null ||
            !AddressedFinancialRoot.MatchesGraph(current,row) ||
            !before.Graph.Cells.TryGetValue(target,out var oldValue) || !current.Graph.Cells.TryGetValue(target,out var newValue) ||
            !WorkScalar(oldValue) || !WorkScalar(newValue) || oldValue.Equals(newValue)!=netZeroHistory)return false;

        var own=latest.Single().Value;
        var ownDelta=history?own.Command.OwnFinancialWorkHistoryValue(own.Receipt,session):own.Command.OwnFinancialRootValue(own.Receipt,session);
        if(peers.Any(p=>p.OperationId==own.Receipt.OperationId) || own.Command.Original.Identity!=before.Identity ||
            own.Command.FixtureNonce!=before.FixtureNonce || !history&&!ReferenceEquals(own.Command.Original.Graph,before.Graph) ||
            ownDelta is not {} ownChange || !AddressedFinancialRoot.IsWorkField(ownChange.Target.Field) ||
            own.Receipt.Changes.Count!=1 ||
            !before.Graph.Cells.TryGetValue(ownChange.Target,out var ownBefore) || !ownBefore.Equals(ownChange.Before))return false;
        bool sameRoot=latest.ContainsKey(target.Id);
        if(sameRoot!= (ownChange.Target.Id==target.Id) || history&&!netZeroHistory&&!sameRoot ||
            sameRoot&&!own.Command.AllowsOppositeWorkPeerAcknowledgement(own.Receipt,session,target))return false;
        // Rebase only the proved raw work edges backwards for comparison with
        // the retained graph. Never a writer or publishable source. On the
        // same physical root require BOTH known scalar preimages; all other
        // native qty/sale/plan/map/identity/absence operands remain exact.
        var oldRow=target.Field=="work_cost"?row with{WorkCost=oldValue}:row with{WorkSell=oldValue};
        if(sameRoot)oldRow=ownChange.Target.Field=="work_cost"?oldRow with{WorkCost=ownChange.Before}:oldRow with{WorkSell=ownChange.Before};
        if(!AddressedFinancialRoot.MatchesGraph(before,oldRow) ||
            !Equals(AddressedFinancialRoot.Operand(row,target.Field),newValue))return false;
        var peerChange=new SqlWriteAppliedChange(target,oldValue,newValue);
        try
        {
            // History may lag a separately refreshed Summary. Compare its
            // actual parent graph and own inverse, NEVER the obsolete command
            // graph. A two-edge cycle must be exactly zero-net; otherwise
            // compare the actual opposite-field edge on the same native root.
            // These expected edges are a comparison, never publication.
            var expected=history?before.Graph.ProjectCell(new(ownChange.Target,ownChange.Before,ownChange.After)):
                own.Command.ExpectedGraph;
            if(!netZeroHistory)expected=expected.ProjectCell(new(target,oldValue,newValue));
            if(!SqlLinkedFinancialGraph.Same(expected,current.Graph) ||
                !(netZeroHistory?ReadNetZeroPeerWorkReceipts(conn,tx,peers,oldValue,token):
                    ReadDistinctPeerWorkReceipt(conn,tx,peers[0],peerChange,token)))return false;
            return VerifyAddressedFinancialRootReceipts(current,operands,latest,session,
                roots=>RequireCurrentFinancialRootRanges(conn,tx,current,operands,
                    sameRoot?roots:roots.Append((target.Id,(long?)null)).ToArray(),token),token);
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or InvalidDataException or ArgumentException or OverflowException)
        {return false;}
    }

    private static bool WorkScalar(SqlWriteValue value)=>value.Value is null || value.Value is double raw && double.IsFinite(raw);

    private static int PeerWorkReceiptBytes(SqlWriteTarget target,SqlWriteValue before,SqlWriteValue after)=>
        SqlWriteBinaryCodec.JournalHeaderSize(includesEpoch:false)+SqlWriteBinaryCodec.TargetSize(target)+
        SqlWriteBinaryCodec.ScalarSize(before)+SqlWriteBinaryCodec.ScalarSize(after);

    private static bool ReadDistinctPeerWorkReceipt(SqlConnection conn,SqlTransaction tx,SqlWriteNotification peer,
        SqlWriteAppliedChange expected,CancellationToken token)=>
        ReadPeerWorkReceiptPayloads(conn,tx,[peer],PeerWorkReceiptBytes(expected.Target,expected.Before,expected.After),token)
            is [var payload] && MatchesDistinctPeerWorkReceiptPayload(payload,peer,expected);

    private static bool ReadNetZeroPeerWorkReceipts(SqlConnection conn,SqlTransaction tx,IReadOnlyList<SqlWriteNotification> peers,
        SqlWriteValue original,CancellationToken token)
    {
        int max=PeerWorkReceiptBytes(peers[0].Targets[0],SqlWriteValue.From(0d),SqlWriteValue.From(0d));
        return ReadPeerWorkReceiptPayloads(conn,tx,peers,max,token) is {} payloads &&
            MatchesNetZeroPeerWorkReceiptPayloads(payloads,peers,original);
    }

    // One bounded journal command for one/two exact receipt identities. A
    // notification does not encode a writer kind. Read the protected receipt
    // payload with the same codec, including unchanged-looking witnesses
    // (omitted by notifications), and reject generated identity artifacts.
    private static byte[][]? ReadPeerWorkReceiptPayloads(SqlConnection conn,SqlTransaction tx,
        IReadOnlyList<SqlWriteNotification> peers,int maxBytes,CancellationToken token)
    {
        if(peers.Count is not (1 or 2))return null;
        using var cmd=new SqlCommand("""
            DECLARE @peerSql nvarchar(max)=N'SELECT p.ordinal,CASE WHEN DATALENGTH(j.receipt)<=@bytes THEN j.receipt END
                FROM (VALUES(0,@operation0,@session0,@hash0),(1,@operation1,@session1,@hash1)) p(ordinal,operation_id,client_session_id,request_hash)
                JOIN dbo.gmc_write_operations j ON j.operation_id=p.operation_id AND j.client_session_id=p.client_session_id AND j.request_hash=p.request_hash
                WHERE p.ordinal<@count AND j.receipt_version=@version AND j.outcome=1';
            IF EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.gmc_write_operations',N'U')
                AND name COLLATE Latin1_General_100_CI_AS=N'generated_identity')
            BEGIN
                IF NOT
            """+" "+SqlWriteGeneratedIds.StandardGeneratedIdentitySlotPredicate+" "+"""
                    RETURN;
                SET @peerSql+=N' AND j.generated_identity IS NULL';
            END;
            SET @peerSql+=N' ORDER BY p.ordinal';
            EXEC sys.sp_executesql @peerSql,N'@operation0 uniqueidentifier,@session0 uniqueidentifier,@hash0 binary(32),
                @operation1 uniqueidentifier,@session1 uniqueidentifier,@hash1 binary(32),@count int,@version int,@bytes int',
                @operation0=@op0,@session0=@owner0,@hash0=@fingerprint0,@operation1=@op1,@session1=@owner1,@hash1=@fingerprint1,
                @count=@receiptCount,@version=@receiptVersion,@bytes=@receiptBytes;
            """,conn,tx);
        for(int i=0;i<2;i++)
        {
            var peer=i<peers.Count?peers[i]:null;
            cmd.Parameters.Add("@op"+i,System.Data.SqlDbType.UniqueIdentifier).Value=peer?.OperationId??Guid.Empty;
            cmd.Parameters.Add("@owner"+i,System.Data.SqlDbType.UniqueIdentifier).Value=peer?.ClientSessionId??Guid.Empty;
            cmd.Parameters.Add("@fingerprint"+i,System.Data.SqlDbType.Binary,32).Value=peer is null?new byte[32]:Convert.FromHexString(peer.RequestFingerprint);
        }
        cmd.Parameters.Add("@receiptCount",System.Data.SqlDbType.Int).Value=peers.Count;
        cmd.Parameters.Add("@receiptVersion",System.Data.SqlDbType.Int).Value=SqlWriteReceiptCodec.Version;
        cmd.Parameters.Add("@receiptBytes",System.Data.SqlDbType.Int).Value=maxBytes;
        using var cancel=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        var payloads=new byte[peers.Count][];
        for(int i=0;i<peers.Count;i++)
        {
            if(!reader.Read() || reader.GetInt32(0)!=i || reader.IsDBNull(1) ||
                reader.GetValue(1) is not byte[] payload || payload.Length>maxBytes)return null;
            payloads[i]=payload;
        }
        return !reader.Read()&&!reader.NextResult()?payloads:null;
    }

    // The existing receipt codec is the authority for raw values. Never
    // reconstruct a peer intent or mint an own receipt from its notification.
    private static SqlWriteAppliedChange? DecodePeerWorkReceipt(byte[] payload,SqlWriteNotification peer)
    {
        if(peer.OperationId==Guid.Empty || peer.ClientSessionId==Guid.Empty || peer.ProtocolEpoch==Guid.Empty ||
            peer.Targets is not [var target] || target.Entity!=SqlWriteEntity.Position ||
            !AddressedFinancialRoot.IsWorkField(target.Field) ||
            payload.Length>PeerWorkReceiptBytes(target,SqlWriteValue.From(0d),SqlWriteValue.From(0d)))return null;
        try
        {
            using var stream=new MemoryStream(payload,writable:false);
            using var reader=new BinaryReader(stream);
            if(!SqlWriteBinaryCodec.MatchesJournalIdentity(reader,SqlWriteReceiptCodec.Version,peer.OperationId,peer.ClientSessionId,null,peer.RequestFingerprint) ||
                SqlWriteBinaryCodec.ReadJournalCount(reader,SqlWriteBinaryCodec.MinTargetSize+2,expectedCount:1)!=1 ||
                SqlWriteBinaryCodec.Target(reader)!=target)return null;
            var before=SqlWriteBinaryCodec.Scalar(reader);var after=SqlWriteBinaryCodec.Scalar(reader);
            return stream.Position==stream.Length&&WorkScalar(before)&&WorkScalar(after)&&!before.Equals(after)?new(target,before,after):null;
        }
        catch(Exception ex) when(ex is InvalidDataException or EndOfStreamException or ArgumentException or OverflowException)
        {return null;}
    }

    internal static bool MatchesDistinctPeerWorkReceiptPayload(byte[] payload,SqlWriteNotification peer,SqlWriteAppliedChange expected)=>
        DecodePeerWorkReceipt(payload,peer) is {} actual && actual.Target==expected.Target &&
        actual.Before.Equals(expected.Before)&&actual.After.Equals(expected.After);

    internal static bool MatchesNetZeroPeerWorkReceiptPayloads(IReadOnlyList<byte[]> payloads,IReadOnlyList<SqlWriteNotification> peers,SqlWriteValue original)=>
        payloads.Count==2 && peers.Count==2 && peers[0].OperationId!=peers[1].OperationId &&
        peers[0].ClientSessionId==peers[1].ClientSessionId && peers[0].ProtocolEpoch==peers[1].ProtocolEpoch &&
        peers[0].CommitVersion<peers[1].CommitVersion &&
        DecodePeerWorkReceipt(payloads[0],peers[0]) is {} first && DecodePeerWorkReceipt(payloads[1],peers[1]) is {} second &&
        first.Target==second.Target && first.Before.Equals(original) && first.After.Equals(second.Before) && second.After.Equals(original);

}
