using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public sealed partial class SqlTotalsArticleCommand
{
    internal static bool SupportsDirectLegalMixedTransport(SqlTotalsArticleOriginal source,SqlFinancialGraphOriginal basis)=>
        source is {Schema32Fixture:true,StageGroup:false,StageGroupAllocated:false,StageHasTarget:false,Locked.Value:false,TransportNote:not null} &&
        source.LegalOwner==basis.Identity && basis.Identity is {Kind:"main" or "dop",StageOf:null,Locked:false,AgreementId:>0} &&
        source.Form.MatchesNative(basis.Identity.Form) && source.ContractId==basis.Identity.ContractId &&
        source.ObjectId==basis.Identity.ObjectId && source.ProtocolEpoch==basis.Identity.ProtocolEpoch &&
        !basis.Graph.HasOtherContract && basis.Graph.OwnerId==source.ContractId &&
        basis.Graph.Cells.TryGetValue(source.Target(SqlTotalsArticle.TransportAmount),out var sale) &&
        sale.Equals(source.Value(SqlTotalsArticle.TransportAmount));

    private static bool IndependentCompanyWorkbookTransport(SqlTotalsArticleOriginal source,SqlSectionIdentity owner)=>
        CompanyArticle(source,SqlTotalsArticle.TransportAmount) && source.LegalOwner==owner &&
        owner is {Kind:"kp",CompanyId:>0,Schema32Fixture:true,Locked:false,StageOf:null,AgreementId:null,BaseContractId:null,
            ParentKind:null,ParentBaseId:null,AnnexNumber:"",AgreementVersion:null,BaseNumber:null} &&
        !source.LegalHasActs && !source.StageGroupAllocated && !source.StageHasTarget && source.TransportNote is not null;

    // Only the independently admitted identity+transport workbook acquires
    // this company capability; the full MAIN/DS sale graph stays unchanged.
    internal static bool SupportsDirectLegalWorkbookTransport(SqlTotalsArticleOriginal source,SqlFinancialGraphOriginal basis)=>
        SupportsDirectLegalMixedTransport(source,basis) ||
        IndependentCompanyWorkbookTransport(source,basis.Identity) &&
        source.ContractId==basis.Identity.ContractId && source.ObjectId==basis.Identity.ObjectId &&
        source.ProtocolEpoch==basis.Identity.ProtocolEpoch && source.Form.MatchesNative(basis.Identity.Form) &&
        !basis.Graph.HasOtherContract && basis.Graph.OwnerId==source.ContractId &&
        basis.Graph.Cells.TryGetValue(source.Target(SqlTotalsArticle.TransportAmount),out var sale) &&
        sale.Equals(source.Value(SqlTotalsArticle.TransportAmount));

    // Before the first approved target a legal MAIN/DS parent owns the
    // proportional source. Allocated physical stages use a different model.
    internal static bool SupportsParentLegalMixedTransport(SqlTotalsArticleOriginal source,SqlFinancialGraphOriginal basis)=>
        source.CanUseParentMoneyArticle(SqlTotalsArticle.TransportAmount) && source.TransportNote is not null &&
        source.LegalOwner==basis.Identity && basis.Identity is {Kind:"main" or "dop",StageOf:null,Locked:false,AgreementId:>0} &&
        source.ContractId==basis.Identity.ContractId && source.ObjectId==basis.Identity.ObjectId &&
        source.ProtocolEpoch==basis.Identity.ProtocolEpoch && source.Form.MatchesNative(basis.Identity.Form) &&
        basis.Graph.HasOtherContract && basis.Graph.OwnerId==source.ContractId &&
        basis.Graph.Cells.TryGetValue(source.Target(SqlTotalsArticle.TransportAmount),out var sale) &&
        sale.Equals(source.Value(SqlTotalsArticle.TransportAmount));

    internal static bool SupportsLegalMixedTransport(SqlTotalsArticleOriginal source,SqlFinancialGraphOriginal basis)=>
        SupportsDirectLegalMixedTransport(source,basis) || SupportsParentLegalMixedTransport(source,basis);

    internal static void RequireLegalMixedTransportKind(SqlConnection conn,SqlTransaction tx,CancellationToken token=default)
    {
        // The financial constituent is admitted by the outer executor. The
        // transport constituent must ALSO be enabled under the same protocol fence.
        using var sql=new SqlCommand("IF NOT EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE kind=N'"+
            FixtureKind+"' AND protocol_version=2 AND enabled=1) THROW 51006,'Constituent write adapter is not admitted',1;",conn,tx);
        using var cancel=SqlReadCancellation.Register(sql,token);sql.ExecuteNonQuery();
    }

    internal static bool SameLegalMixedHeader(SqlTotalsArticleOriginal expected,SqlTotalsArticleOriginal actual)=>
        expected.SameTransportEvidence(actual) && expected.SameStageEditability(actual) && expected.SmrMode.Equals(actual.SmrMode) &&
        SqlTotalsArticlePolicy.Articles.All(a=>expected.Value(a).Equals(actual.Value(a)));

    internal static StageTransportPostimage CaptureLegalMixedTransportHeader(SqlConnection conn,SqlTransaction tx,
        SqlTotalsArticleOriginal displayed,CancellationToken token)
    {
        RequireLegalMixedTransportKind(conn,tx,token);
        var actual=ReadTransportPostimage(conn,tx,displayed,token);
        if(!SameLegalMixedHeader(displayed,actual.Articles))throw new SqlWriteDependencyException("Изменились исходные суммы транспорта.");
        return actual;
    }

    internal static bool SameLegalMixedTransportHeader(StageTransportPostimage before,StageTransportPostimage after)=>
        before.Discount.Equals(after.Discount) && SameLegalMixedHeader(before.Articles,after.Articles);

    internal static string LegalMixedTransportDigest(StageTransportPostimage source)=>
        SqlWriteFingerprint.ComputeEvidence(writer=>
        {
            foreach(var article in SqlTotalsArticlePolicy.Articles) SqlWriteBinaryCodec.Scalar(writer,source.Articles.Value(article));
            SqlWriteBinaryCodec.Scalar(writer,source.Articles.TransportNote!);
            SqlWriteBinaryCodec.Scalar(writer,source.Articles.Locked);
            SqlWriteBinaryCodec.Scalar(writer,source.Articles.SmrMode);
            SqlWriteBinaryCodec.Scalar(writer,source.Discount);
            writer.Write(source.Articles.LegalHasActs);
        });

    // The existing ApplyCore participates in the financial transaction. Its
    // real native receipt is checked against the one outer intent.
    internal bool OwnsLegalMixedTransport(SqlFinancialGraphOriginal basis,StageTransportPostimage before)=>
        FixtureNonce==basis.FixtureNonce && Predecessor is null &&
        (RequiresLegalTransportJournalProof && SupportsDirectLegalMixedTransport(original,basis) ||
            parentArticlePart && SupportsParentLegalMixedTransport(original,basis)) &&
        SameLegalMixedHeader(before.Articles,original) &&
        !Intent.Expectations.Any(e=>e.Target==original.TransportSupplierBasisTarget);

    // A standalone staged identity+transport book is intentionally narrower
    // than the linked sale graph. It admits no acts or physical stage groups.
    internal bool IsDirectLegalWorkbookTransportOwner(SqlSectionIdentity owner)=>
        IsDirectTransportCalculator && FixtureNonce is not null && Predecessor is null &&
        (RequiresLegalTransportJournalProof && owner is {Kind:"main" or "dop",AgreementId:>0,Schema32Fixture:true,Locked:false,StageOf:null} ||
         IndependentCompanyWorkbookTransport(original,owner)) &&
        original is {Schema32Fixture:true,LegalHasActs:false,StageGroup:false,StageGroupAllocated:false,StageHasTarget:false,Locked.Value:false,TransportNote:not null} &&
        original.LegalOwner==owner && original.ContractId==owner.ContractId && original.ObjectId==owner.ObjectId &&
        original.ProtocolEpoch==owner.ProtocolEpoch && Intent.ProtocolEpoch==owner.ProtocolEpoch && original.Form.MatchesNative(owner.Form) &&
        !Intent.Expectations.Any(e=>e.Target==original.TransportSupplierBasisTarget);

    internal bool CanUseDirectLegalWorkbookTransport(SqlSectionIdentity owner,StageTransportPostimage before)=>
        IsDirectLegalWorkbookTransportOwner(owner) && SameLegalMixedHeader(before.Articles,original);

    internal StageTransportPostimage ProjectLegalMixedTransport(StageTransportPostimage before)=>
        new(before.Articles.ProjectExpected(Intent),before.Discount);

    internal SqlWriteReceipt ApplyLegalMixedTransport(SqlConnection conn,SqlTransaction tx,StageTransportPostimage before,
        StageTransportPostimage expected)
    {
        // The enclosing graph transaction has checked the exact full header
        // before any DML. ApplyCore still repeats the actual native CAS.
        var receipt=ApplyCore(conn,tx,Intent,out var actual,
            captureTransportPostimage:before.Articles.LegalOwner is {} owner && IndependentCompanyWorkbookTransport(original,owner));
        if(actual is null || !SameLegalMixedTransportHeader(expected,actual))
            throw new SqlWriteDependencyException("Не подтверждён общий нативный результат транспорта.");
        return receipt;
    }

    internal SqlTotalsArticleOriginal RequireLegalMixedTransportCurrent(SqlConnection conn,SqlTransaction tx,StageTransportPostimage expected)
    {
        RequireLegalMixedTransportKind(conn,tx);
        return RequireTransportPostimage(conn,tx,expected);
    }

    internal bool MatchesLegalMixedTransportReadback(SqlConnection conn,SqlTransaction tx,StageTransportPostimage expected,
        CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        try
        {
            var actual=CaptureLegalMixedTransportHeader(conn,tx,expected.Articles,token);
            return SameLegalMixedTransportHeader(expected,actual);
        }
        catch(SqlWriteDependencyException){return false;}
    }
}
