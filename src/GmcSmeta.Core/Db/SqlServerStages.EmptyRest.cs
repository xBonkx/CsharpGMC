using System.Data;
using System.Numerics;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerStages
{
    // Diagnostic only. Neither passing nor retaining this Snapshot grants write authority.
    public static (int Sources, int Allocations, string SourceDigest) InspectEmptyRest(
        string connection, string nonce, long fullId, long restId, CancellationToken token = default)
    {
        if (SqlRuntimeAdmission.Active || fullId <= 0 || restId <= 0 || fullId == restId)
            throw new ArgumentException("Укажите отдельную тестовую базу и разные ID полного КП и остатка.");
        return SqlFeedSnapshot.RunOwnedSchema32OnWorker(connection, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct);
            var proof = ReadEmptyRestProof(conn, tx, fullId, restId, present: true, ct);
            if (proof.Family.Epoch != cursor.ProtocolEpoch)
                throw new SqlWriteDependencyException("Изменилось поколение протокола этапов.");
            return (proof.Sources, proof.Allocations, proof.SourceDigest);
        }, token);
    }

    internal sealed record EmptyRestProof(SqlStageCreationCommand.Original Family,
        SqlStageTargetCommand.NativeMoney Money, int Sources, int Allocations, string SourceDigest);

    // present=false is not a wildcard: the old physical key must have retired,
    // the whole family must have NO remainder and the same exact source rows
    // must still be fully allocated. A newly generated key is checked separately.
    internal static EmptyRestProof ReadEmptyRestProof(SqlConnection conn, SqlTransaction tx, long fullId,
        long restId, bool present, CancellationToken token)
    {
        if (fullId <= 0 || restId <= 0 || fullId == restId)
            throw new SqlWriteDependencyException("Не подтверждены ID полного КП и остатка.");
        var family = SqlStageCreationCommand.Read(conn, tx, fullId, false, token, validateCreation: false);
        if (!family.Members.Where(s => s.Rest).Select(s => s.Id)
                .SequenceEqual(present ? new[] {restId} : Array.Empty<long>()) ||
            family.Members.Any(s => s.HasTarget || s.Rest != s.Locked))
            throw new SqlWriteDependencyException("Состав этапов изменён, подписан или заблокирован.");
        var money = SqlStageTargetCommand.ReadNative(conn, tx, fullId, restId, token, expectStage: present,
            protectWholeGroup: true);
        if (money.HasProtectedDocuments || money.Stages.Any(rest => rest.Id == restId &&
            (!rest.Smr.MatchesNative(0d) || !rest.Transport.MatchesNative(0d) || !rest.Pnr.MatchesNative(0d))))
            throw new SqlWriteDependencyException("Есть связанные документы или ненулевые/неизвестные суммы остатка.");
        SqlStageRestoreCommand.RequireNoStageLedger(conn, tx, family, restId, token);
        RequireEmptyRestHeader(conn, tx, fullId, restId, token, present);
        var tags = SqlStageTargetCommand.ReadContractMaterialTags(conn, tx, [fullId], token,
            exactNativeText: true, protectNativeKeys: tx.IsolationLevel == IsolationLevel.ReadCommitted);
        money = money with { MaterialTags = tags };
        var empty = new EmptyRestQuantities();
        var distribution = ReadExistingRestGraph(conn, tx, fullId, restId, [], token, empty);
        var source = SqlActSignatureCommand.Digest(new
        {
            family.Epoch, family.FullId, family.ObjectId, family.AgreementId, family.HeaderDigest,
            Members = family.Members.Where(s => !s.Rest), Money = money.Stages.Where(s => !s.Rest),
            money.Mode, money.Smr, money.Transport, money.ParentPercent, money.ParentPnr, distribution, tags
        });
        return new(family, money, empty.Sources, empty.Allocations, source);
    }

    internal static void RequireRetiredRestKey(SqlConnection conn, SqlTransaction tx, long fullId,
        long oldId, long restoredId, CancellationToken token) =>
        RequireEmptyRestHeader(conn, tx, fullId, oldId, token, present: false, restoredId: restoredId);

    private static void RequireEmptyRestHeader(SqlConnection conn, SqlTransaction tx, long fullId, long restId,
        CancellationToken token, bool present, long? restoredId = null)
    {
        var hold = tx.IsolationLevel == IsolationLevel.ReadCommitted ? " WITH(HOLDLOCK,FORCESEEK)" : "";
        var rootHold = hold.Length == 0 ? "" : " WITH(UPDLOCK,HOLDLOCK,FORCESEEK)";
        var ranges = " AND " + SqlServerWorkspace.SqlEmptyKpTrashCommand.SafeIncomingSchemaPredicate +
            SqlServerWorkspace.SqlEmptyKpTrashCommand.NoIncomingRanges(hold, "@stage");
        using var cmd = new SqlCommand((present ? $$"""
            SELECT s.locked_by,s.locked_at FROM dbo.contracts s{{rootHold}} JOIN dbo.contracts f{{hold}} ON f.id=s.stage_of
            WHERE s.id=@stage AND s.stage_of=@full AND s.stage_rest=1 AND s.locked=1 AND s.stage_sum IS NULL
              AND f.stage_sum IS NULL AND (f.stage_no IS NULL OR f.stage_no=0)
              AND s.discount_percent=0 AND s.declared_material IS NULL AND s.declared_total IS NULL
              AND (s.transport_cost IS NULL OR s.transport_cost=0) AND (s.pnr_cost IS NULL OR s.pnr_cost=0)
              AND (s.consumables_cost IS NULL OR s.consumables_cost=0) AND (s.other_cost IS NULL OR s.other_cost=0)
              AND (s.reserve_cost IS NULL OR s.reserve_cost=0)
              AND DATALENGTH(s.note)=0 AND DATALENGTH(s.transport_note)=0 AND DATALENGTH(s.ks_site_part)=0
              AND DATALENGTH(s.source_file)=0 AND DATALENGTH(s.source_sheet)=0 AND DATALENGTH(s.annex_number)=0
            """ : $$"""
            SELECT 1 FROM dbo.contracts f{{hold}} WHERE f.id=@full AND f.stage_sum IS NULL AND (f.stage_no IS NULL OR f.stage_no=0)
              AND NOT EXISTS(SELECT 1 FROM dbo.contracts other{{hold}} WHERE other.stage_of=@full AND other.stage_rest=1
                AND (@restored IS NULL OR other.id<>@restored))
              AND NOT EXISTS(SELECT 1 FROM dbo.contracts retired{{hold}} WHERE retired.id=@stage)
              AND NOT EXISTS(SELECT 1 FROM dbo.meta m{{hold}} WHERE m.[key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),@stage)
                AND m.[value] IS NOT NULL)
            """) + ranges, conn, tx);
        cmd.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
        cmd.Parameters.Add("@stage", SqlDbType.BigInt).Value = restId;
        if (!present) cmd.Parameters.Add("@restored", SqlDbType.BigInt).Value = (object?)restoredId ?? DBNull.Value;
        using var cancel = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        if (!reader.Read() || (present && (reader.IsDBNull(0) || reader.GetString(0) != RestAutomaticLockOwner ||
            reader.GetValue(1) is not DateTime)) || reader.Read() || reader.NextResult())
            throw new SqlWriteDependencyException("Не подтверждён пустой остаток: проверьте его разделы, связи, расходы, примечания и штатную блокировку.");
    }

    // One source followed by its allocations in stage order. Include all native rows in
    // the strict diagnostic, never silently filter away an unlinked, foreign or NULL quantity.
    private sealed class EmptyRestQuantities
    {
        internal const string Sql = """
            SELECT source, side, stage, physical, section, parent, qty, valid FROM (
                SELECT p.id source,0 side,@full stage,p.id physical,p.system_id section,p.parent_id parent,p.qty,
                    CASE WHEN p.out_of_kp=0 AND p.stage_src IS NULL AND (p.parent_id IS NULL OR
                        (pr.system_id=p.system_id AND pr.parent_id IS NULL AND pr.out_of_kp=0)) THEN 1 ELSE 0 END valid
                FROM dbo.systems sy JOIN dbo.positions p ON p.system_id=sy.id
                LEFT JOIN dbo.positions pr ON pr.id=p.parent_id WHERE sy.contract_id=@full
                UNION ALL
                SELECT p.stage_src,1,s.id,p.id,p.system_id,p.parent_id,p.qty,
                    CASE WHEN sy.stage_sys_src=src.system_id AND srcsy.contract_id=@full
                        AND p.out_of_kp=0 AND src.out_of_kp=0 AND p.source_row IS NULL
                        AND ((p.parent_id IS NULL AND src.parent_id IS NULL) OR
                            (pr.system_id=p.system_id AND pr.parent_id IS NULL AND pr.stage_src=src.parent_id))
                        THEN 1 ELSE 0 END
                FROM dbo.contracts s JOIN dbo.systems sy ON sy.contract_id=s.id
                JOIN dbo.positions p ON p.system_id=sy.id LEFT JOIN dbo.positions pr ON pr.id=p.parent_id
                LEFT JOIN dbo.positions src ON src.id=p.stage_src LEFT JOIN dbo.systems srcsy ON srcsy.id=src.system_id
                WHERE s.stage_of=@full AND s.stage_rest=0
            ) q ORDER BY source,side,stage,physical;
            """;
        private long source, lastStage;
        private BigInteger remaining;
        internal int Sources { get; private set; }
        internal int Allocations { get; private set; }

        internal void Observe(IDataRecord row)
        {
            if (row.FieldCount != 8 || row.GetInt32(7) != 1 || row.IsDBNull(0) ||
                row.GetValue(6) is not double qty || !double.IsFinite(qty) || qty < 0d)
                throw new SqlWriteDependencyException("Не подтверждены исходная позиция, связь или точный неотрицательный объём.");
            var id = SqlInteger.ReadInt64(row, 0);
            var stage = SqlInteger.ReadInt64(row, 2);
            if (id <= 0 || stage <= 0) throw new InvalidDataException("Некорректный ID количества.");
            // Every finite binary64 is an integer multiple of 2^-1074. An exact sum
            // cannot hide under-allocation, over-allocation or loss under a large operand.
            var bits = BitConverter.DoubleToUInt64Bits(qty);
            int exponent = (int)((bits >> 52) & 0x7ff);
            var significand = bits & ((1UL << 52) - 1);
            var units = exponent == 0 ? new BigInteger(significand) :
                new BigInteger(significand | (1UL << 52)) << (exponent - 1);
            if (row.GetInt32(1) == 0)
            {
                Complete();
                if (id <= source) throw new InvalidDataException("Неоднозначная исходная позиция.");
                source = id; lastStage = 0; remaining = units; Sources++;
            }
            else
            {
                if (id != source || stage <= lastStage)
                    throw new SqlWriteDependencyException("Чужая или повторная привязка позиции в распределении.");
                lastStage = stage; remaining -= units; Allocations++;
            }
        }

        internal void Complete()
        {
            if (!remaining.IsZero)
                throw new SqlWriteDependencyException($"Позиция {source}: исходный объём не совпадает с точной суммой по этапам.");
        }
    }
}
