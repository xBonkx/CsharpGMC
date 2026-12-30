using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Exact local metadata opt-in for both shipment lifecycle directions.
/// This helper is not a registry entry, installer, grant or UI enablement.</summary>
internal static class SqlShipmentFixAdmission
{
    internal const string FixKind=SqlServerShipments.OwnedShipmentFix.FixtureKind;
    internal const string UnfixKind=SqlServerShipments.OwnedShipmentUnfix.FixtureKind;
    internal const string EnableCommand="--enable-shipment-fix-pair";
    internal const string StatusCommand="--shipment-fix-pair-status";
    internal static bool IsKind(string kind)=>kind is FixKind or UnfixKind;

    internal static bool HasExactIntentShape(SqlWriteIntent intent)=>
        IsKind(intent.Kind)&&SqlServerShipments.HasExactFixIntentShape(intent,intent.Kind==UnfixKind);

    // One canonical count shared by both generated identity carriers. The
    // logical fixed flag alone cannot determine how many physical out IDs
    // must be decoded from the durable generated slot.
    internal static int? GeneratedMovementCount(SqlWriteIntent intent)=>
        HasExactIntentShape(intent)?(int)intent.Expectations.Single(x=>x.Target.Field=="lines").Expected.Value!:null;

    internal static string? FixtureNonce(string kind,ISqlWriteAdapter adapter)
    {
        if(adapter.Kind!=kind)return null;
        return adapter switch
        {
            SqlServerShipments.OwnedShipmentFix fix when kind==FixKind&&GeneratedMovementCount(fix.Intent)==fix.ProofCount&&
                SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(fix.FixtureNonce)=>fix.FixtureNonce,
            SqlServerShipments.OwnedShipmentUnfix inverse when kind==UnfixKind&&GeneratedMovementCount(inverse.Intent)==inverse.ProofCount&&
                SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(inverse.FixtureNonce)=>inverse.FixtureNonce,
            _=>null
        };
    }

    internal static bool MatchesBinding(SqlWriteIntent intent,ISqlWriteAdapter adapter,string? nonce)
    {
        if(!HasExactIntentShape(intent)||!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)||
            !string.Equals(FixtureNonce(intent.Kind,adapter),nonce,StringComparison.Ordinal))return false;
        return adapter switch
        {
            SqlServerShipments.OwnedShipmentFix fix=>ReferenceEquals(intent,fix.Intent),
            SqlServerShipments.OwnedShipmentUnfix inverse=>ReferenceEquals(intent,inverse.Intent),
            _=>false
        };
    }

    // Same exact enabled pair checked at all writer/readback entries. The
    // closed manifest must additionally count only complete ENABLED pairs,
    // so half-installed or disabled metadata cannot enable recovery fences.
    internal const string ExactEnabledPairSql="""
        SELECT COUNT_BIG(*) FROM dbo.gmc_write_adapters WHERE protocol_version=2 AND enabled=1
          AND ((DATALENGTH(kind)=DATALENGTH(@fix) AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@fix))
            OR (DATALENGTH(kind)=DATALENGTH(@unfix) AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@unfix)));
        """;
    internal static bool Enabled(SqlConnection conn,SqlTransaction tx)
    {
        using var cmd=new SqlCommand(ExactEnabledPairSql,conn,tx);
        cmd.Parameters.Add("@fix",SqlDbType.NVarChar,64).Value=FixKind;
        cmd.Parameters.Add("@unfix",SqlDbType.NVarChar,64).Value=UnfixKind;
        return SqlInteger.RequireInt64(cmd.ExecuteScalar())==2;
    }

    // Read-only. Existing reviewed ranges/shape and standard generated-ID
    // slot are required before the single atomic paired opt-in; no DDL.
    internal static bool ReviewedNativeShape(SqlConnection conn,SqlTransaction tx)
    {
        try{SqlServerShipments.RequireOwnedFixNativeRanges(conn,tx);return true;}
        catch(SqlWriteDependencyException){return false;}
    }

    // Additional pair-specific failure reason only. The existing optional
    // classifier still owns deployment, native row state, typed registry,
    // and generated-slot checks. No independent status algorithm.
    internal static string? PairFailureReason(int state,int partner,bool nativeShape)
    {
        if(state==0&&partner!=0||state==1&&partner!=1)return "SHIPMENT_FIX_PAIR_NOT_VERIFIED";
        if(state==1&&partner==1&&!nativeShape)return "SHIPMENT_FIX_NATIVE_RANGES_NOT_VERIFIED";
        return null;
    }
}
