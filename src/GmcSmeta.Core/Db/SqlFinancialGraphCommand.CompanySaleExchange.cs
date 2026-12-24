using System.Globalization;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    internal static SqlFinancialGraphCommand CreateSummaryCompanySaleExchange(SqlSummaryPriceExchange.Source source,
        IReadOnlyDictionary<long,string> changes,Guid operation,Guid session)
    {
        if (source.CompanySaleBasis is not { } basis || source.IsPlan || source.Transport is not null ||
            source.Owner.StartsWith("mixed-sale:",StringComparison.Ordinal) ||
            basis.Identity.ContractId!=source.Contract || basis.Identity.ObjectId!=source.Object ||
            basis.Identity.Form!=source.Form || source.Rows.Length is <1 or >SqlSummaryPriceExchange.MaxRows ||
            changes.Count<1 || changes.Count>source.ChangeLimit ||
            !SqlSummaryPriceExchange.MatchesCompanySaleSource(source,basis))
            throw InvalidSaleExchange();

        var rows=RequireSaleExchangeRows(source,basis,changes);
        // One former Summary numeric DML, one graph receipt and its exact
        // inverse. Only the missing company's native independent-root guard
        // is supplied, covering every workbook original, not just edits.
        var command=CreateCellsCore(basis,"price",changes,operation,session,nullActPriceIsZero:true,companySaleRows:rows);
        // Reuse the digest already prepared for the typed financial intent.
        RequireExchangeGraph(command,source);
        return command;
    }

    internal static void RequireExchangeGraph(SqlFinancialGraphCommand command,SqlSummaryPriceExchange.Source source)
    {
        if (!command.Intent.Expectations.Any(e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Contract,source.Contract,"financial_graph") &&
            e.Expected.MatchesNative(source.Graph))) throw InvalidSaleExchange();
        // The inverse also retains every changed target as an expectation.
        // Its exact bytes differ by the before/after scalar-size delta.
        RequireWorkbookUndoBudget(command.Intent);
        _=SqlLinkedFinancialGraph.Digest(command.ExpectedGraph); // same bounded native graph encoding used by Undo
    }

    internal static void RequireWorkbookUndoBudget(SqlWriteIntent intent)
    {
        long inverseBytes=intent.EncodedPayloadBytes;
        foreach(var change in intent.Changes)
            inverseBytes+=SqlWriteBinaryCodec.ScalarSize(change.Desired)-SqlWriteBinaryCodec.ScalarSize(change.Expected);
        if(inverseBytes>SqlWriteBinaryCodec.MaxPayloadBytes)
            throw new SqlWriteDependencyException("Книга превышает размер одной защищённой отмены. Ничего не изменено.");
    }

    private static long[] RequireSaleExchangeRows(SqlSummaryPriceExchange.Source source,SqlFinancialGraphOriginal basis,
        IReadOnlyDictionary<long,string> changes)
    {
        var rows=new long[source.Rows.Length];
        var seen=0;
        var graph=basis.Graph.Cells;
        for(var i=0;i<rows.Length;i++)
        {
            var row=source.Rows[i];
            rows[i]=row.Id;
            bool Is(SqlWriteEntity entity,long id,string field,object? value) =>
                graph.TryGetValue(new(entity,id,field),out var cell) && cell.MatchesNative(value);
            if (row.Id <= (i==0 ? 0 : rows[i-1]) || row.ProcurementId.HasValue || row.System<=0 ||
                !Is(SqlWriteEntity.Position,row.Id,"system_id",row.System) ||
                !Is(SqlWriteEntity.Position,row.Id,"name",row.Name) ||
                !(Is(SqlWriteEntity.Position,row.Id,"unit",row.Unit) ||
                    row.Unit.Length==0 && Is(SqlWriteEntity.Position,row.Id,"unit",null)) ||
                !Is(SqlWriteEntity.System,row.System,"name",row.Section) ||
                EstimateStatistics.IsWorkName(row.Name) || string.IsNullOrWhiteSpace(row.Name) ||
                !TryGetEditorEvidence(basis,row.Id,"price",out var prior,out var formula) || formula.Value is not null ||
                row.Price is decimal originalPrice && (originalPrice<0 || originalPrice>NumberText.MaxNumber ||
                    decimal.Round(originalPrice,6)!=originalPrice) ||
                !prior.MatchesNative(row.Price is decimal price ? (object)(double)price : null))
                throw InvalidSaleExchange();
            if (!changes.TryGetValue(row.Id,out var input)) continue;
            if (!decimal.TryParse(input,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var amount) ||
                amount<0 || amount>NumberText.MaxNumber || decimal.Round(amount,6)!=amount || (decimal)(double)amount!=amount ||
                SqlSummaryPriceExchange.PriceText(amount)!=input || row.Price==amount)
                throw InvalidSaleExchange();
            seen++;
        }
        if (seen!=changes.Count) throw InvalidSaleExchange();
        return rows;
    }

    private static SqlWriteDependencyException InvalidSaleExchange() =>
        new("Не подтверждены все обычные цены клиенту КП. Ничего не изменено.");

    private static SqlWriteExpectation CompanySaleExchangeProof(long contract,IReadOnlyList<long> rows) =>
        new(new(SqlWriteEntity.Contract,contract,"company_sale_exchange_roots"),
            SqlWriteValue.From(SqlWriteFingerprint.ComputeEvidence(w=>
            {
                w.Write(rows.Count);
                foreach(var id in rows) w.Write(id);
            })));
}
