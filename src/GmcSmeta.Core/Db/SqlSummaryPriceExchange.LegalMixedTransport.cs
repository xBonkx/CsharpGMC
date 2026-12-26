using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal static partial class SqlSummaryPriceExchange
{
    // One new explicitly masked witness is captured only when the user has
    // requested this combined book. An existing unmasked sale digest cannot
    // be reconstructed with two fields removed.
    internal static MixedSource? CaptureLegalTransportMixed(SqlConnection conn,SqlTransaction tx,MixedSource prices,
        Source transport,CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        if(prices.Transport is not null || prices.TransportBefore is not null || prices.Sale.LinkedSale is not {} linked ||
            linked.DirectTransportMasked || prices.Plan.PlanBasis is not {} basis || transport.Transport is not {} articles ||
            transport.TransportGroup is not null || !SqlTotalsArticleCommand.SupportsDirectLegalMixedTransport(articles,basis))return null;
        // Reconfirm the original unmasked legal price/plan sources under this
        // same Snapshot, before creating the new composed native witness.
        SqlFinancialGraphCommand.RequireMixedExchangeSources(conn,tx,prices,token);
        var header=SqlTotalsArticleCommand.CaptureLegalMixedTransportHeader(conn,tx,articles,token);
        var masked=SqlFinancialGraphCommand.ReadLinkedSaleBasis(conn,tx,basis,token,directTransport:header.Articles);
        var stamp=SqlActSignatureCommand.Digest(new{Sale=prices.Sale.Owner,Plan=prices.Plan.Owner,Transport=transport.Owner,
            Mask=masked.Digest,Header=SqlTotalsArticleCommand.LegalMixedTransportDigest(header)});
        var mixed=prices with
        {
            Sale=prices.Sale with{Owner="mixed-sale:"+stamp,LinkedSale=masked},
            Plan=prices.Plan with{Owner="mixed-plan:"+stamp},
            Transport=transport with{Owner="mixed-transport:"+stamp},
            TransportBefore=header
        };
        return LegalMixedTransportSource(mixed)?mixed:null;
    }

    internal static bool LegalMixedTransportSource(MixedSource mixed)
    {
        if(mixed.Transport is not {} source || mixed.TransportBefore is not {} before ||
            mixed.Sale.LinkedSale is not {DirectTransportMasked:true} || mixed.Plan.PlanBasis is not {} basis ||
            source.Transport is not {} original || source.TransportGroup is not null || source.IsPlan || source.LinkedSale is not null ||
            source.Contract!=mixed.Sale.Contract || source.Object!=mixed.Sale.Object || source.Form!=mixed.Sale.Form ||
            !mixed.Sale.Owner.StartsWith("mixed-sale:",StringComparison.Ordinal) || mixed.Sale.Owner.Length!=75 ||
            source.Owner!="mixed-transport:"+mixed.Sale.Owner["mixed-sale:".Length..] ||
            !SqlTotalsArticleCommand.SupportsDirectLegalMixedTransport(original,basis) ||
            !SqlTotalsArticleCommand.SameLegalMixedHeader(original,before.Articles) ||
            source.Rows.Length!=TransportFields.Length)return false;
        foreach(var field in TransportFields)
        {
            var rows=source.Rows.Where(r=>r.Id==(long)field).Take(2).ToArray();
            if(rows.Length!=1 || !original.Value(field).MatchesNative(rows[0].Price is decimal d?(object)(double)d:null))
                return false;
        }
        return true;
    }

    internal static SqlTotalsArticleCommand LegalMixedTransportCommand(MixedSource mixed,IReadOnlyDictionary<long,string> changes,
        Guid operation,Guid session)
    {
        if(!LegalMixedTransportSource(mixed))throw new SqlWriteDependencyException("Не подтверждён транспорт общей книги.");
        var source=mixed.Transport!;var basis=mixed.Plan.PlanBasis!;
        if(changes.Count!=0)return TransportCommand(source,changes,basis.FixtureNonce,session,operation,operation);
        // No transport edit in the third sheet: preserve its exact native
        // headers and note and retain the same protective no-op witnesses.
        var original=source.Transport!;
        var cost=source.Rows.Single(r=>r.Id==(long)SqlTotalsArticle.TransportCost).Price;
        var sale=source.Rows.Single(r=>r.Id==(long)SqlTotalsArticle.TransportAmount).Price;
        var command=SqlTotalsArticleCommand.CreateOwnedTransport(basis.FixtureNonce,original,operation,session,cost,sale??0m,"",[],operation,
            preserveCalculationNote:true);
        if(command.Intent.Changes.Any(c=>!c.Expected.Equals(c.Desired)))throw new SqlWriteDependencyException("Не подтверждены неизменённые суммы транспорта.");
        return command;
    }
}
