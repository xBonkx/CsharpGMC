using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// This capability is created only from the actual typed native calculator,
// its exact header snapshot, and the independently admitted legal terms
// reader. It is not a caller-supplied graph overlay.
internal sealed class SqlSummaryWorkbookLegalTransportLink
{
    internal SqlTotalsArticleCommand NativeTransport {get;}
    internal SqlSectionIdentity Owner {get;}
    internal string Nonce=>NativeTransport.FixtureNonce!;
    internal SqlTotalsArticleCommand.StageTransportPostimage Before {get;}
    internal SqlTotalsArticleCommand.StageTransportPostimage After {get;}
    internal SqlWriteChange Amount=>NativeTransport.Intent.Changes.Single(c=>c.Target.Field=="transport_amount");
    internal string MaskedPeerDigest {get;}
    internal string Digest {get;}
    private WeakReference<SqlTransaction>? captureTransaction;

    // A prepared identity part can consume the retained masked proof only
    // from the same read snapshot; recovered/inverse links have no such marker.
    internal bool CapturedIn(SqlTransaction tx)=>
        captureTransaction is not null && captureTransaction.TryGetTarget(out var captured) && ReferenceEquals(captured,tx);

    private SqlSummaryWorkbookLegalTransportLink(SqlTotalsArticleCommand transport,SqlSectionIdentity owner,
        SqlTotalsArticleCommand.StageTransportPostimage before,string maskedPeerDigest)
    {
        if(!transport.CanUseDirectLegalWorkbookTransport(owner,before) ||
            maskedPeerDigest.Length!=64 || !maskedPeerDigest.All(char.IsAsciiHexDigit))throw Invalid();
        NativeTransport=transport;Owner=owner;Before=before;MaskedPeerDigest=maskedPeerDigest;
        After=transport.ProjectLegalMixedTransport(before);
        Digest=SqlActSignatureCommand.Digest(new
        {
            Owner,Nonce,transport.Intent.OperationId,transport.Intent.ClientSessionId,transport.Intent.ProtocolEpoch,
            transport.Intent.RequestFingerprint,
            Before=SqlTotalsArticleCommand.LegalMixedTransportDigest(Before),
            After=SqlTotalsArticleCommand.LegalMixedTransportDigest(After),
            MaskedPeerDigest
        });
    }

    internal static SqlSummaryWorkbookLegalTransportLink Capture(SqlConnection conn,SqlTransaction tx,
        SqlTotalsArticleCommand transport,SqlTotalsArticleOriginal displayed,SqlFinancialGraphOriginal basis,CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        if(transport.FixtureNonce!=basis.FixtureNonce || basis.HistoricalSale is not null || !basis.EstimateCells ||
            basis.Graph.Cells.Keys.Any(k=>k.Entity is SqlWriteEntity.Act or SqlWriteEntity.ActLine) ||
            displayed.LegalHasActs || !SqlTotalsArticleCommand.SupportsDirectLegalWorkbookTransport(displayed,basis))throw Invalid();
        var before=SqlTotalsArticleCommand.CaptureLegalMixedTransportHeader(conn,tx,displayed,token);
        if(!transport.CanUseDirectLegalWorkbookTransport(basis.Identity,before) ||
            SqlFinancialGraphOriginal.ReadEstimateCellIdentity(conn,tx,basis.Identity.ContractId,token)!=basis.Identity)
            throw Invalid();
        // Reuse the identity writer's native term/absence and peer reader.
        // The exact mask derives from this already reviewed transport intent,
        // never from workbook fields or an arbitrary list supplied by callers.
        var masked=SqlEstimateIdentityCommand.ReadExcelReplacementTermsForLegalTransport(conn,tx,basis.Identity,
            basis.Graph,transport,token);
        return new(transport,basis.Identity,before,masked){captureTransaction=new(tx)};
    }

    internal bool Matches(SqlSummaryWorkbookPart part)=>
        part is ISqlSummaryWorkbookLegalTransportPart legal && ReferenceEquals(legal.LegalTransportLink,this) &&
        part.PartKind==SqlSummaryWorkbookPartKind.Transport && ReferenceEquals(part.NativeAdapter,NativeTransport) &&
        ReferenceEquals(part.Intent,NativeTransport.Intent) && part.Nonce==Nonce && part.ContractId==Owner.ContractId &&
        part.PositionIds.Count==0 && part.ArtifactBytes==0;

    // Only the confirmed child's exact inverse command is accepted; the
    // old masked peer evidence stays valid because only these header fields
    // and independently protected identity fields have been changed.
    internal SqlSummaryWorkbookLegalTransportLink Reverse(Guid session,SqlWriteExecutionResult confirmedPart,Guid operation)
    {
        // This method itself demands the exact child confirmation derived
        // from the outer receipt; a value-equal replacement intent isn't proof.
        var inverse=NativeTransport.CreateInverse(session,confirmedPart,operation);
        if(inverse.Intent.OperationId==NativeTransport.Intent.OperationId ||
            inverse.Intent.ClientSessionId!=NativeTransport.Intent.ClientSessionId || inverse.FixtureNonce!=Nonce ||
            !NativeTransport.Intent.Changes.All(c=>inverse.Intent.Changes.Any(n=>n.Target==c.Target &&
                n.Expected.Equals(c.Desired) && n.Desired.Equals(c.Expected))))throw Invalid();
        var reversed=new SqlSummaryWorkbookLegalTransportLink(inverse,Owner,After,MaskedPeerDigest);
        if(!SqlTotalsArticleCommand.SameLegalMixedTransportHeader(Before,reversed.After))throw Invalid();
        return reversed;
    }

    private static SqlWriteDependencyException Invalid()=>new("Не подтверждён общий нативный транспорт и независимый юридический документ.");
}

internal interface ISqlSummaryWorkbookLegalTransportPart
{
    SqlSummaryWorkbookLegalTransportLink LegalTransportLink {get;}
}

internal interface ISqlSummaryWorkbookLegalIdentityPart
{
    SqlSummaryWorkbookLegalTransportLink LegalTransportLink {get;}
    bool MatchesLegalTransport(SqlSummaryWorkbookLegalTransportLink link);
    SqlSummaryWorkbookPart CreateLegalTransportInverse(Guid session,SqlWriteExecutionResult confirmedIdentity,Guid operation,
        SqlSummaryWorkbookLegalTransportLink reversedLink);
}
