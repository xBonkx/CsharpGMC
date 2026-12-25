using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial record SqlFinancialGraphOriginal
{
    // The existing ordinary warm paths can also use an exactly advanced
    // literal source. Linked/legal extensions require the complete native
    // Snapshot itself, not a projected graph or an unrelated role.
    internal static bool SupportsWarmNativeSummary(SqlFinancialGraphOriginal original)
    {
        var owner=original.Identity;var graph=original.Graph;
        bool Header(string field,object? v)=>graph.Cells.TryGetValue(new(SqlWriteEntity.Contract,owner.ContractId,field),out var cell) && cell.MatchesNative(v);
        return original.EstimateCells && original.SummaryLink is null && original.HistoricalSale is null &&
        original.Identity is {Schema32Fixture:true,Locked:false,Kind:"kp" or "main" or "dop"} &&
        original.Graph.OwnerId==original.Identity.ContractId && original.Graph.HasCompleteNativeSnapshot &&
        original.Graph.Cells.TryGetValue(new(SqlWriteEntity.Object,original.Identity.ObjectId,"archived"),out var archived) &&
        archived.MatchesNative(false) && Header("object_id",owner.ObjectId) && Header("kind",owner.Kind) &&
        Header("form",owner.Form) && Header("locked",false) && Header("stage_of",owner.StageOf) && Header("stage_rest",false);
    }

    internal static bool MatchesWarmNativeSummary(UnchangedSummarySource source,string nonce,long contract,
        SqlFeedSnapshot.OwnedProjectionCheckpoint current) =>
        current.MatchesDisplayFloor(source.Cursor,source.EnabledKinds) &&
        current.EnabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind) &&
        SupportsWarmNativeSummary(source.Original) && source.Original.FixtureNonce==nonce &&
        SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) &&
        source.Original.Identity.ContractId==contract && source.Original.Identity.ProtocolEpoch==source.Cursor.ProtocolEpoch;

    internal sealed record WarmSummaryRoles(SqlFinancialGraphOriginal? Financial,SqlFinancialGraphOriginal? Plan,bool PlanRead);

    private static bool NarrowWarmTerms(SqlFinancialGraphOriginal original) => !original.Graph.HasLinkedWarmTerms;

    internal static bool CanTryWarmNativeSummary(UnchangedSummarySource source,string nonce,long contract,
        SqlFeedSnapshot.OwnedProjectionCheckpoint current,bool planRequired) =>
        MatchesWarmNativeSummary(source,nonce,contract,current) &&
        // Preserve the existing efficient independent-company route below.
        (planRequired || !NarrowWarmTerms(source.Original) || source.Original.Identity.Kind!="kp" ||
            source.Original.Identity.CompanyId is not >0 || source.Original.IndependentCompanyQuantities is null);

    internal static string WarmSummaryRolesSql(bool general,bool plan,bool narrow)
    {
        const string eligible="IF @@ROWCOUNT=1 SET @warmEligible=1;\n";
        // Missing general admission does NOT prevent proving the separate
        // plan owner (numbered MAIN/DS base, linked child, etc.). Both are
        // the same fresh native statements as the ordinary cold paths.
        return "DECLARE @warmEligible bit=0;\n"+
            (general?IdentitySql+"\n"+eligible:"")+
            (plan?SummaryPlanIdentityAtEpochSql+"\n"+eligible:"")+
            "IF @warmEligible=0 RETURN;\nDECLARE @owner bigint=@id;\n"+
            (narrow?SqlLinkedFinancialGraph.LiteralTermsSql:SqlLinkedFinancialGraph.WarmLinkedTermsSql);
    }

    internal static WarmSummaryRoles? TryCaptureUnchangedNativeSummary(SqlConnection conn,SqlTransaction tx,string nonce,
        long contract,SqlFeedSnapshot.OwnedProjectionCheckpoint current,UnchangedSummarySource source,
        bool planRequired,SqlMaterialMarkupOriginal.SummarySelection? summaryPlans,CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        if(!CanTryWarmNativeSummary(source,nonce,contract,current,planRequired)) return null;
        var retained=source.Original;
        var general=!retained.IsNumberedMain;
        var plan=planRequired || retained.IsNumberedMain;
        var narrow=NarrowWarmTerms(retained);
        WarmSummaryRoles? roles;
        using(var cmd=new SqlCommand(WarmSummaryRolesSql(general,plan,narrow),conn,tx))
        {
            cmd.Parameters.Add("@id",System.Data.SqlDbType.BigInt).Value=contract;
            if(plan) cmd.Parameters.Add("@epoch",System.Data.SqlDbType.UniqueIdentifier).Value=current.Cursor.ProtocolEpoch;
            using var cancel=SqlReadCancellation.Register(cmd,token);
            using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
            roles=DecodeWarmSummaryRoles(reader,retained,general,plan,narrow,token);
        }
        if(roles?.Financial is { } financial)
        {
            // The complete graph never proves procurement/plain company
            // privileges by itself. Replay the existing independent capture.
            var quantities=SqlFinancialGraphCommand.ReadIndependentCompanyQuantities(conn,tx,financial.Identity,summaryPlans,token);
            roles=roles with {Financial=financial with {IndependentCompanyQuantities=quantities}};
        }
        return roles;
    }

    internal static WarmSummaryRoles? DecodeWarmSummaryRoles(System.Data.Common.DbDataReader reader,
        SqlFinancialGraphOriginal retained,bool general,bool plan,bool narrow,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        SqlSectionIdentity? financial=null;
        (SqlSectionIdentity Identity,PlanLink Link)? planned=null;
        if(general)
        {
            if(reader.Read())
            {
                financial=SqlSectionIdentity.ReadOwnedRow(reader,retained.Identity.ContractId,0);
                if(financial!=retained.Identity || reader.Read()) return null;
            }
            if(!reader.NextResult()) return null;
        }
        if(plan)
        {
            if(reader.Read())
            {
                var captured=DecodeSummaryPlanOwnerRow(reader,retained.Identity.ContractId);
                if(captured.Identity!=retained.Identity) return null;
                planned=captured;
            }
            if(!reader.NextResult()) return null;
        }
        if(financial is null && planned is null) return null;
        var exact=narrow?SqlLinkedFinancialGraph.DecodeLiteralTermsCurrent(reader,retained.Graph,token):
            SqlLinkedFinancialGraph.DecodeWarmLinkedTermsCurrent(reader,retained.Graph,token);
        if(!exact) return null;
        // Never set EstimateCells on the generic financial reader.
        // Never recertify Graph.IsOrdinaryReadIn to this transaction.
        return new(financial is null?null:new(retained.FixtureNonce,financial,retained.Graph),
            planned is { } p ? new(retained.FixtureNonce,p.Identity,retained.Graph){EstimateCells=true,SummaryLink=p.Link}:null,plan);
    }
}
