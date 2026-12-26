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
            !LegalTransportOwnership(transport,basis))return null;
        // Reconfirm the original unmasked legal price/plan sources under this
        // same Snapshot, before creating the new composed native witness.
        SqlFinancialGraphCommand.RequireMixedExchangeSources(conn,tx,prices,token);
        var header=SqlTotalsArticleCommand.CaptureLegalMixedTransportHeader(conn,tx,articles,token);
        var parent=ReadMixedParentTransport(conn,tx,transport,header,basis,token);
        if(parent is not null)transport=transport with{TransportGroup=new(null,parent)};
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

    private static bool LegalTransportOwnership(Source source,SqlFinancialGraphOriginal basis)
    {
        if(source.Transport is not {} articles)return false;
        return source.TransportGroup switch
        {
            null=>SqlTotalsArticleCommand.SupportsDirectLegalMixedTransport(articles,basis),
            {Parent:{} parent,Stage:null}=>SqlTotalsArticleCommand.SupportsParentLegalMixedTransport(articles,basis) &&
                SqlTotalsArticleCommand.SameLegalMixedHeader(parent.Articles,articles) &&
                SqlStageTargetCommand.MatchesMixedParentGraph(parent,basis.Graph),
            _=>false
        };
    }

    internal static SqlStageTargetCommand.ParentArticleOriginal? ReadMixedParentTransport(SqlConnection conn,SqlTransaction tx,
        Source source,SqlTotalsArticleCommand.StageTransportPostimage header,SqlFinancialGraphOriginal basis,CancellationToken token)
    {
        if(source.TransportGroup?.Parent is not {} before)return null;
        var current=SqlStageTargetCommand.ReadParentArticleOriginal(conn,tx,header.Articles.ContractId,
            SqlTotalsArticle.TransportAmount,token,header.Articles);
        if(!SqlStageTargetCommand.SameMixedParentTransport(before,current) ||
            !SqlStageTargetCommand.MatchesMixedParentGraph(current,basis.Graph))
            throw new SqlWriteDependencyException("Изменились исходные пропорциональные суммы транспорта.");
        return current;
    }

    internal static bool LegalMixedTransportSource(MixedSource mixed)
    {
        if(mixed.Transport is not {} source || mixed.TransportBefore is not {} before ||
            mixed.Sale.LinkedSale is not {DirectTransportMasked:true} || mixed.Plan.PlanBasis is not {} basis ||
            source.Transport is not {} original || source.IsPlan || source.LinkedSale is not null ||
            source.Contract!=mixed.Sale.Contract || source.Object!=mixed.Sale.Object || source.Form!=mixed.Sale.Form ||
            !mixed.Sale.Owner.StartsWith("mixed-sale:",StringComparison.Ordinal) || mixed.Sale.Owner.Length!=75 ||
            source.Owner!="mixed-transport:"+mixed.Sale.Owner["mixed-sale:".Length..] ||
            !LegalTransportOwnership(source,basis) ||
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
        if(changes.Count!=0)
        {
            if(source.TransportGroup?.Parent is null)return TransportCommand(source,changes,basis.FixtureNonce,session,operation,operation);
            var (articles,desiredCost,desiredSale)=TransportAmounts(source,changes);
            var parent=SqlTotalsArticleCommand.CreateParentTransportPart(basis.FixtureNonce,articles,operation,session,
                desiredCost,desiredSale??0m,"",[],operation,preserveCalculationNote:!changes.ContainsKey((long)SqlTotalsArticle.TransportCost));
            RequireTransportChanges(parent.Intent,articles,desiredCost,desiredSale);
            return parent;
        }
        // No transport edit in the third sheet: preserve its exact native
        // headers and note and retain the same protective no-op witnesses.
        var original=source.Transport!;
        var cost=source.Rows.Single(r=>r.Id==(long)SqlTotalsArticle.TransportCost).Price;
        var sale=source.Rows.Single(r=>r.Id==(long)SqlTotalsArticle.TransportAmount).Price;
        var command=source.TransportGroup?.Parent is null?
            SqlTotalsArticleCommand.CreateOwnedTransport(basis.FixtureNonce,original,operation,session,cost,sale??0m,"",[],operation,
                preserveCalculationNote:true):
            SqlTotalsArticleCommand.CreateParentTransportPart(basis.FixtureNonce,original,operation,session,cost,sale??0m,"",[],operation,
                preserveCalculationNote:true);
        if(command.Intent.Changes.Any(c=>!c.Expected.Equals(c.Desired)))throw new SqlWriteDependencyException("Не подтверждены неизменённые суммы транспорта.");
        return command;
    }
}
