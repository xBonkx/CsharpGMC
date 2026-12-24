using System.Data;
using System.Globalization;
using System.Xml.Linq;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>One native bulk-markup operand set, captured with the displayed snapshot.</summary>
internal sealed record SqlMaterialMarkupOriginal(SqlPurchasePriceOriginal Sale,
    SqlPurchasePriceOriginal Plan, long? ProcurementId, SqlWriteValue Fact)
{
    internal long PositionId => Sale.PositionId;
    internal SqlPurchasePriceOriginal Target(bool priceFromCost) => priceFromCost ? Sale : Plan;

    internal static long[] ReadRootMembership(SqlConnection connection, SqlTransaction transaction, long contractId)
        => ReadRootMembership(connection, transaction, contractId, out _);

    internal static long[] ReadRootMembership(SqlConnection connection, SqlTransaction transaction, long contractId,
        out string selectionDigest)
    {
        using var command = new SqlCommand("""
            SELECT TOP(10002) p.id,p.system_id,p.name,p.unit FROM dbo.positions p
            JOIN dbo.systems sy ON sy.id=p.system_id
            WHERE sy.contract_id=@contract AND p.parent_id IS NULL AND ISNULL(p.out_of_kp,0)=0
            ORDER BY p.id
            """, connection, transaction);
        command.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        using var reader = command.ExecuteReader();
        var roots = new List<RootCoordinate>();
        while (reader.Read())
            roots.Add(new(SqlInteger.ReadInt64(reader, 0), SqlInteger.ReadInt64(reader, 1),
                reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3)));
        return Membership(roots, out selectionDigest);
    }

    /// <summary>One native root coordinate; a SQL NULL name or unit stays null for the digest.</summary>
    internal readonly record struct RootCoordinate(long Id, long SystemId, string? Name, string? Unit);

    // The same bounded selection digest for a native membership query and for roots
    // already read inside the caller's Materials Snapshot batch.
    internal static long[] Membership(IReadOnlyList<RootCoordinate> roots, out string selectionDigest)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer, System.Text.Encoding.UTF8, leaveOpen: true);
        foreach (var root in roots)
        {
            writer.Write(root.Id); writer.Write(root.SystemId);
            writer.Write(root.Name is not null);
            if (root.Name is not null) writer.Write(root.Name);
            writer.Write(root.Unit is not null);
            if (root.Unit is not null) writer.Write(root.Unit);
            if (buffer.Length > SqlWriteBinaryCodec.MaxPayloadBytes)
                throw new SqlWriteDependencyException("Material selection coordinate budget exceeded.");
        }
        if (roots.Count > SqlPurchasePriceKeyCommand.MaxOwnedPositions) throw new SqlWriteDependencyException("Material membership exceeds the atomic budget.");
        writer.Flush();
        selectionDigest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(buffer.ToArray()));
        return roots.Select(root => root.Id).ToArray();
    }

    // Columns 0..OperandColumns-1 of the native operand statement. The shared Materials batch
    // (SqlMaterialsSnapshotRead) starts its positions row with exactly these columns.
    internal const int OperandColumns = 15;

    internal const string OperandFields =
        "p.system_id,c.object_id,p.name,p.unit,p.catalog_item_id,p.price,c.name,sy.name,c.form,p.purchase_price,p.formulas,";
    private const string MaterialOperandsCommand = "SELECT pm.epoch," + OperandFields + "pr.id,pr.cost_price,p.id " + """
            FROM @targets.nodes('/targets/t') x(t)
            JOIN dbo.positions p ON p.id=x.t.value('@id','bigint')
            JOIN dbo.systems sy ON sy.id=p.system_id
            JOIN dbo.contracts c ON c.id=sy.contract_id
            JOIN dbo.objects o ON o.id=c.object_id
            CROSS JOIN dbo.gmc_write_protocol pm
            LEFT JOIN dbo.procurement pr WITH (HOLDLOCK) ON pr.position_id=p.id
            WHERE c.id=@contract AND pm.id=1 AND pm.protocol_version=2
              AND EXISTS(SELECT 1 FROM dbo.meta WHERE [key]=N'schema_version' AND [value]=N'32')
              AND p.parent_id IS NULL AND ISNULL(p.out_of_kp,0)=0 AND o.archived=0
              AND NOT EXISTS(SELECT 1 FROM dbo.meta km WHERE km.[key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),c.id) AND km.[value] IS NOT NULL)
            ORDER BY x.t.value('@n','int')
            """;

    internal static string MaterialOperandSql(bool snapshotRead) => snapshotRead
        ? MaterialOperandsCommand.Replace("LEFT JOIN dbo.procurement pr WITH (HOLDLOCK)",
            "LEFT JOIN dbo.procurement pr", StringComparison.Ordinal)
        : MaterialOperandsCommand;

    internal static IReadOnlyList<SqlMaterialMarkupOriginal> ReadCurrent(SqlConnection connection,
        SqlTransaction transaction, long contractId, IReadOnlyList<long> ids, bool snapshotRead = false)
    {
        if (snapshotRead && (!ReferenceEquals(transaction.Connection, connection) || transaction.IsolationLevel != IsolationLevel.Snapshot))
            throw new InvalidOperationException("Снимок исходных закупок требует активный SNAPSHOT.");
        if (contractId <= 0 || ids.Count is < 1 or > SqlPurchasePriceKeyCommand.MaxOwnedPositions || ids.Any(id => id <= 0) || ids.Distinct().Count() != ids.Count)
            throw new ArgumentException("Exact bounded material selection required.");
        using var command = CreateOperandCommand(connection,transaction,contractId,ids,snapshotRead);
        using var reader = command.ExecuteReader();
        return ReadOperands(reader, ids, new OperandReader(contractId), default);
    }

    private static SqlCommand CreateOperandCommand(SqlConnection connection,SqlTransaction transaction,long contractId,
        IReadOnlyList<long> ids,bool snapshotRead)
    {
        var command=new SqlCommand(MaterialOperandSql(snapshotRead),connection,transaction);
        try { BindOperands(command,contractId,ids); return command; }
        catch { command.Dispose(); throw; }
    }

    private static void BindOperands(SqlCommand command, long contractId, IReadOnlyList<long> ids)
    {
        var xml = new XElement("targets", ids.Select((id, ordinal) =>
            new XElement("t", new XAttribute("id", id), new XAttribute("n", ordinal)))).ToString(SaveOptions.DisableFormatting);
        command.Parameters.Add("@targets", SqlDbType.Xml).Value = xml;
        command.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
    }

    private static IReadOnlyList<SqlMaterialMarkupOriginal> ReadOperands(System.Data.Common.DbDataReader reader,
        IReadOnlyList<long> ids, OperandReader operands, CancellationToken token)
    {
        var result = new List<SqlMaterialMarkupOriginal>(ids.Count);
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (result.Count >= ids.Count) throw new SqlWriteDependencyException("Duplicate material procurement membership.");
            if (SqlInteger.ReadInt64(reader, 14) != ids[result.Count])
                throw new SqlWriteDependencyException("Material selection changed order or membership.");
            result.Add(operands.Read(reader, ids[result.Count]));
        }
        if (result.Count != ids.Count) throw new SqlWriteDependencyException("Material selection changed ownership or membership.");
        return result;
    }

    // Cumulative text/formula budgets of one operand selection. The native operand
    // query above and the shared Materials batch (SqlMaterialsSnapshotRead) expose the
    // same fifteen columns, so both decode a row here with the same identity constructor.
    internal sealed class OperandReader(long contractId)
    {
        private long bytes;
        private readonly SqlFeedProjectionBudget textBudget = new();

        internal SqlMaterialMarkupOriginal Read(IDataRecord reader, long positionId)
        {
            textBudget.ChargeIdentity(reader);
            var formulaLength = reader.IsDBNull(11) ? 0 : reader.GetChars(11, 0, null, 0, 0);
            if (formulaLength > SqlWriteBinaryCodec.MaxTextLength || formulaLength * 2 > SqlWriteBinaryCodec.MaxPayloadBytes - bytes)
                throw new SqlWriteDependencyException("Material formula budget exceeded.");
            bytes += formulaLength * 2;
            textBudget.Charge(formulaLength);
            var identity = new SqlNoteWriteBaseline(reader, contractId, positionId, schema32Fixture: true);
            var formulas = SqlWriteValue.From(reader.IsDBNull(11) ? null : reader.GetString(11));
            SqlWriteValue Number(int ordinal) => SqlWriteValue.From(reader.IsDBNull(ordinal) ? null : reader.GetDouble(ordinal));
            return new(new(identity, Number(6), formulas, SqlPositionNumericField.SalePrice),
                new(identity, Number(10), formulas, SqlPositionNumericField.PurchasePrice),
                reader.IsDBNull(12) ? null : SqlInteger.ReadInt64(reader, 12), Number(13));
        }
    }

    // A one-call handoff, never a cross-transaction cache. An unproved or
    // incomplete selection falls back to ReadCurrent for the entire display order.
    internal sealed class SummarySelection(SqlTransaction tx, long contract, long[] ids, IReadOnlyDictionary<long, long>? procurements = null)
    {
        private readonly long[] purchased = ids.Where(id => procurements?.ContainsKey(id) == true).ToArray();
        private IReadOnlyDictionary<long,SqlMaterialMarkupOriginal>? partial;
        private OperandReader? partialOperands;
        private Guid captureEpoch;
        internal HashSet<long> Wanted { get; } = ids.ToHashSet();
        internal bool IncludesIndependent => purchased.Length < ids.Length;
        internal IReadOnlyList<SqlMaterialMarkupOriginal>? Complete { get; private set; }
        internal bool Matches(SqlTransaction current, long owner) =>
            owner == contract && ReferenceEquals(current, tx) && current.Connection is not null &&
            current.IsolationLevel == IsolationLevel.Snapshot && ids.Length is > 0 and <= SqlPurchasePriceKeyCommand.MaxOwnedPositions &&
            Wanted.Count == ids.Length && ids.All(id => id > 0) && (procurements is null || purchased.Length == procurements.Count &&
                procurements.Values.All(id => id > 0));

        // The independent quantity statement already decodes every eligible row
        // without procurement when the selection includes any. Only its disjoint,
        // displayed procurement IDs need the canonical plan SELECT, as a second
        // result set of the same command. All-purchased selections keep the first
        // statement narrow: no ordinary plan operands to decode there.
        internal void AppendPurchased(SqlCommand command)
        {
            if (purchased.Length == 0) return;
            command.CommandText += "\n" + MaterialOperandSql(snapshotRead: true);
            BindOperands(command, contract, purchased);
        }

        internal bool ReadPurchased(System.Data.Common.DbDataReader reader, Dictionary<long, SqlMaterialMarkupOriginal>? found,
            OperandReader operands, CancellationToken token)
        {
            if (purchased.Length == 0) return true;
            if (!reader.NextResult() || found is null) return false;
            foreach (var row in ReadOperands(reader, purchased, operands, token))
                if (!found.TryAdd(row.PositionId, row)) return false;
            return true;
        }

        internal void Reset()
        {
            Complete=null; partial=null; partialOperands=null; captureEpoch=Guid.Empty;
        }

        // A successful yet incomplete quantity result may omit roots eligible
        // for the plan editor. Retain only native, exact displayed coordinates;
        // the purchased suffix must already have been decoded completely.
        internal void Finish(IReadOnlyDictionary<long,SqlMaterialMarkupOriginal>? found,Guid epoch,OperandReader? operands=null)
        {
            Reset();
            if(found is null || epoch==Guid.Empty || found.Count==0 || found.Count>ids.Length ||
                !found.All(p=>Wanted.Contains(p.Key) && MatchesRow(p.Key,p.Value,procurements) &&
                    p.Value.Sale.ContractId==contract && p.Value.Plan.ContractId==contract &&
                    p.Value.Sale.ProtocolEpoch==epoch && p.Value.Plan.ProtocolEpoch==epoch)) return;
            captureEpoch=epoch;
            Complete=OrderComplete(ids,found,procurements);
            if(Complete is null && operands is not null && found.Count<ids.Length && purchased.All(found.ContainsKey))
            {
                partial=found;
                partialOperands=operands; // retain the SAME cumulative raw byte budget
            }
        }

        internal long[]? MissingPositions(Guid epoch) =>
            epoch==captureEpoch && partial is { } rows && partialOperands is not null
                ? ids.Where(id=>!rows.ContainsKey(id)).ToArray() : null;

        internal IReadOnlyList<SqlMaterialMarkupOriginal>? ReadComplete(SqlConnection connection,SqlTransaction current,
            long owner,Guid epoch,CancellationToken token)
        {
            if(!Matches(current,owner) || !ReferenceEquals(current.Connection,connection) || captureEpoch!=epoch) return null;
            if(Complete is not null) return Complete;
            if(MissingPositions(epoch) is not {Length:>0} missing) return null;
            // Do not read the successful original rows again. The exact same
            // canonical operands query reads just the missing positions.
            try
            {
                using var cmd=CreateOperandCommand(connection,current,owner,missing,snapshotRead:true);
                using var cancellation=SqlReadCancellation.Register(cmd,token);
                using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
                return DecodeMissing(reader,missing,epoch,token);
            }
            catch(Exception ex) when(ex is SqlWriteDependencyException or OverflowException or FormatException or InvalidDataException)
            { Reset(); return null; } // the caller retains the old complete fallback
        }

        internal IReadOnlyList<SqlMaterialMarkupOriginal>? DecodeMissing(System.Data.Common.DbDataReader reader,long[] missing,Guid epoch,CancellationToken token)
        {
            if(MissingPositions(epoch) is not { } expected || !expected.SequenceEqual(missing)) return null;
            var found=new Dictionary<long,SqlMaterialMarkupOriginal>(partial!);
            var operands=partialOperands!;
            // One-use handoff: a rejected suffix must not lend its budget again.
            partial=null; partialOperands=null;
            foreach(var row in ReadOperands(reader,missing,operands,token))
            {
                if(!MatchesRow(row.PositionId,row,procurements) || row.Sale.ContractId!=contract || row.Plan.ContractId!=contract ||
                    row.Sale.ProtocolEpoch!=epoch || row.Plan.ProtocolEpoch!=epoch || !found.TryAdd(row.PositionId,row)) return null;
            }
            if(reader.NextResult()) return null;
            return Complete=OrderComplete(ids,found,procurements);
        }
    }

    private static bool MatchesRow(long id,SqlMaterialMarkupOriginal row,IReadOnlyDictionary<long,long>? procurements) =>
        row.PositionId==id && row.ProcurementId==(procurements is not null && procurements.TryGetValue(id,out var expected) ? (long?)expected : null) &&
        row.Fact.Value is null;

    internal static IReadOnlyList<SqlMaterialMarkupOriginal>? OrderComplete(long[] ids,
        IReadOnlyDictionary<long, SqlMaterialMarkupOriginal>? rows, IReadOnlyDictionary<long, long>? procurements = null)
    {
        if (rows is null || rows.Count != ids.Length) return null;
        var ordered = new SqlMaterialMarkupOriginal[ids.Length];
        for (var i = 0; i < ids.Length; i++)
        {
            if (!rows.TryGetValue(ids[i], out var row) || !MatchesRow(ids[i],row,procurements)) return null;
            ordered[i] = row;
        }
        return ordered;
    }

    internal static decimal? Decimal(SqlWriteValue value) => value.Value switch
    {
        null => null,
        double number when double.IsFinite(number) => Convert.ToDecimal(number, CultureInfo.InvariantCulture),
        _ => throw new SqlWriteDependencyException("Finite native material price required.")
    };
}
