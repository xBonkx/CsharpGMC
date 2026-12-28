namespace GmcSmeta.Core.Db;

/// <summary>Extract exact literal inputs for provisional Same aggregate money only.
/// Does not create, prepare, admit or rebase a native operation.</summary>
internal static class SqlSummarySamePendingMoney
{
    private static bool Literal(SqlWriteChange change,long id,string field) =>
        change.Target==new SqlWriteTarget(SqlWriteEntity.Position,id,field) &&
        change.Expected.Value is null or double && (change.Expected.Value is not double old || Valid(old)) &&
        change.Desired.Value is double next && Valid(next);
    private static bool Valid(double n)=>double.IsFinite(n)&&n>=0d&&n<=(double)NumberText.MaxNumber;

    internal static SqlWriteChange[]? SaleGroupLiterals(SqlFinancialGraphOriginal basis,IReadOnlyList<long> ids,
        IReadOnlyList<SqlWriteChange> changes)
    {
        if(ids.Count is <2 or >SqlPurchasePriceKeyCommand.MaxPreparedEstimateFifoMembers ||
            ids.Any(id=>id<=0)||ids.Distinct().Count()!=ids.Count||changes.Count!=ids.Count*2)return null;
        var result=new List<SqlWriteChange>(ids.Count);
        foreach(var id in ids)
        {
            var cells=basis.Graph.Cells;
            if(changes.Where(c=>c.Target.Id==id).ToArray() is not [_,_] ||
                changes.Where(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,id,"price")).ToArray() is not [var price] ||
                !Literal(price,id,"price") || !cells.TryGetValue(price.Target,out var before)||!before.Equals(price.Expected)||
                changes.Where(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,id,"formula_price")).ToArray() is not [var key] ||
                key.Expected.Value is not null || key.Desired.Value is not null ||
                !cells.TryGetValue(new(SqlWriteEntity.Position,id,"formulas"),out var map)||!AbsentFormula(map,"price"))return null;
            result.Add(price);
        }
        return result.Any(c=>!c.Expected.Equals(c.Desired))?result.ToArray():null;
    }

    private static bool AbsentFormula(SqlWriteValue map,string field)
    {
        try{return SqlFormulaKeyEvidence.Read(map,field).Value is null;}
        catch(Exception ex) when(ex is ArgumentException or InvalidDataException){return false;}
    }

    // The vacant incomplete-tail projector retains its former role. Both
    // callers share exact literal token evidence; neither creates a writer.
    internal static SqlWriteChange? QuantityLiteral(SqlFinancialGraphOriginal basis,
        SqlFinancialGraphCommand.FinancialRootSeries series,SqlFinancialGraphCommand.FinancialRootSeries.Reservation token,bool allowFormula=false) =>
        basis.IndependentCompanyQuantities?.Contains(token.Position)==true && token.Before.ProcurementId is null &&
        token.After.ProcurementId is null ? OpeningQuantityLiteral(basis,series,token,allowFormula):null;

    // Actual issued retained qty token plus the separately proved current
    // physical row and native supplier witness. Reverse promotion and the
    // precise forward display lane use this same literal proof; neither
    // obtains native writer, receipt or navigation authority from it.
    internal static SqlWriteChange? RetainedQuantityLiteral(SqlFinancialGraphOriginal basis,
        SqlFinancialGraphCommand.FinancialRootSeries series,SqlFinancialGraphCommand.FinancialRootSeries.Reservation token,
        CostSummaryRow native,SqlServerCostSummary.SummarySupplierWitness witness,bool allowFormula=false)
    {
        var id=token.Position;var operand=token.Before.Plan.Identity;
        if(basis.IndependentCompanyQuantities?.Contains(id)!=false ||
            token.Before.ProcurementId is not >0 || token.After.ProcurementId!=token.Before.ProcurementId ||
            native.Id!=id || witness is not {ProcurementId:>0,SupplierId:>0,SupplierName:{Length:>0},Source.Length:>0,NativeInvoiceFact:null} ||
            witness.ProcurementId!=token.Before.ProcurementId || witness.ObjectId!=basis.Identity.ObjectId ||
            witness.SystemId!=operand.SystemId || witness.Form!=basis.Identity.Form ||
            !operand.Name.MatchesNative(witness.PositionName) || !operand.Unit.MatchesNative(witness.Unit) ||
            !operand.CatalogId.MatchesNative(witness.CatalogId) || !witness.MatchesPublishedRow(native) ||
            native.NativeSaleValues is not {} sale || !sale.MatchesSaleBefore("qty",token.Change.Expected) ||
            !sale.MatchesSaleBefore("price",token.Before.Sale.Price) ||
            native.NativeCostValues is not {} costs || !costs.MatchesBefore("purchase_price",token.Before.Plan.Price))return null;
        return OpeningQuantityLiteral(basis,series,token,allowFormula);
    }

    private static SqlWriteChange? OpeningQuantityLiteral(SqlFinancialGraphOriginal basis,
        SqlFinancialGraphCommand.FinancialRootSeries series,SqlFinancialGraphCommand.FinancialRootSeries.Reservation token,bool allowFormula)
    {
        var id=token.Position;var change=token.Change;
        if(token is not {Field:"qty",Previous:null,Label:null,PendingLabel:null,PendingProjection:null,MarkupPercent:null,PriceFormulaKey:false} ||
            !series.OwnsReservation(basis,token,null)|| !Literal(change,id,"qty")||
            change.Expected.Equals(change.Desired) && token.Before.Plan.Formulas.Equals(token.After.Plan.Formulas) ||
            token.Before.Fact.Value is not null || token.After.Fact.Value is not null ||
            token.Before.Quantity?.Equals(change.Expected)!=true || token.After.Quantity?.Equals(change.Desired)!=true ||
            !basis.Graph.Cells.TryGetValue(change.Target,out var before)||!before.Equals(change.Expected)||
            !basis.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,id,"formulas"),out var map)||
            !token.Before.Plan.Formulas.Equals(map) ||
            !allowFormula && (!token.After.Plan.Formulas.Equals(map) || !AbsentFormula(map,"qty")))return null;
        return change;
    }
}