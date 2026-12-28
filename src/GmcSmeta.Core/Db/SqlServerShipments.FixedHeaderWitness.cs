using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerShipments
{
    internal const int MaxOwnedFixedHeaderLines = MaxIncrementalRows;
    private const string FixedHeaderMismatch = "Реквизиты или точный состав проведённой ведомости изменились. Обновите выдачу.";

    private static ShipmentRemovalWitness ReadFixedHeaderWitness(SqlConnection conn, SqlTransaction tx,
        long objectId, ShipmentInfo shipment, SqlShipmentDraftRemovalRanges.Indexes indexes, bool hold,
        IReadOnlyList<ShipmentLineSnapshot>? displayed = null)
    {
        if (!shipment.Fixed || shipment.Lines is <= 0 or > MaxOwnedFixedHeaderLines)
            throw new SqlWriteDependencyException("Изменение реквизитов доступно для проведённой ведомости от 1 до 256 строк.");
        var sql = OwnedShipmentWitnessSql(indexes, hold, MaxOwnedFixedHeaderLines + 1);
        var witness = ReadShipmentRemovalWitness(conn, tx, shipment.Id, objectId, fixedList: true,
            removedPositions: new HashSet<long>(), displayedLines: displayed, scopedSql: sql, retainWholeFixed: true);
        RequireFixedHeaderWitnessShape(witness, objectId, shipment);
        return witness;
    }

    // One fixed shipment: exact native line/ledger identities and FLOAT bits,
    // not the dependency's decimal display or a tolerance on net stock.
    internal static void RequireFixedHeaderWitnessShape(ShipmentRemovalWitness witness, long objectId, ShipmentInfo shipment)
    {
        if (!shipment.Fixed || shipment.Lines is <= 0 or > MaxOwnedFixedHeaderLines ||
            witness.Header.Length != ShipmentHeaderCount || !witness.Header[0].MatchesNative(objectId) ||
            !witness.Header[1].MatchesNative(true) || witness.Lines.Count != shipment.Lines ||
            witness.Movements.Count != shipment.Lines || witness.RemovedLineIds.Count != 0 || witness.RemovedMovementIds.Count != 0)
            throw new DBConcurrencyException(FixedHeaderMismatch);
        var quantities = new Dictionary<long, long>();
        foreach (var line in witness.Lines)
        {
            if (line.Length != 8 || line[0].Value is not long position || position <= 0 ||
                line[1].Value is not long id || id <= 0 || line[2].Value is not double qty ||
                !double.IsFinite(qty) || qty <= 0.000001 || line[4].Value is not long system || system <= 0 ||
                line[5].Value is not long contract || contract <= 0 || !line[6].MatchesNative(objectId) ||
                line[7].Value is not ("main" or "dop") ||
                !quantities.TryAdd(position, BitConverter.DoubleToInt64Bits(qty)))
                throw new DBConcurrencyException(FixedHeaderMismatch);
        }
        foreach (var movement in witness.Movements)
        {
            if (movement.Length != 9 || movement[0].Value is not long position ||
                movement[1].Value is not long id || id <= 0 || !movement[2].MatchesNative("out") ||
                movement[3].Value is not double qty || !double.IsFinite(qty) || movement[8].Value is not DateTime ||
                !quantities.Remove(position, out var bits) || bits != BitConverter.DoubleToInt64Bits(qty))
                throw new DBConcurrencyException(FixedHeaderMismatch);
        }
        if (quantities.Count != 0) throw new DBConcurrencyException(FixedHeaderMismatch);
    }

    private static ShipmentRemovalWitness FreezeFixedHeaderWitness(ShipmentRemovalWitness witness) =>
        new(witness.Header.ToArray(), witness.Lines.Select(row=>row.ToArray()).ToArray(),
            witness.Movements.Select(row=>row.ToArray()).ToArray(), [], []);

    internal static string FixedHeaderWitnessDigest(ShipmentRemovalWitness witness) =>
        SqlWriteFingerprint.ComputeEvidence(writer =>
        {
            void Row(SqlWriteValue[] values)
            {
                writer.Write(values.Length);
                foreach(var value in values) SqlWriteBinaryCodec.Scalar(writer,value);
            }
            Row(witness.Header);
            writer.Write(witness.Lines.Count);
            foreach(var line in witness.Lines) Row(line);
            writer.Write(witness.Movements.Count);
            foreach(var movement in witness.Movements) Row(movement);
        });

    // The historical header writer updates these four header columns and the
    // same outgoing movements' date, document title and recipient note only.
    internal static ShipmentRemovalWitness FixedHeaderExpected(ShipmentRemovalWitness basis,
        string number, DateTime date, string recipient, string issuedBy)
    {
        var expected=FreezeFixedHeaderWitness(basis);
        var sqlDate=SqlWriteValue.From(DateTime.SpecifyKind(date.Date,DateTimeKind.Unspecified));
        expected.Header[4]=SqlWriteValue.From(number);
        expected.Header[5]=sqlDate;
        expected.Header[6]=SqlWriteValue.From(recipient);
        expected.Header[7]=SqlWriteValue.From(issuedBy);
        foreach(var movement in expected.Movements)
        {
            movement[4]=sqlDate;
            movement[5]=SqlWriteValue.From(TitleOf(number));
            movement[6]=SqlWriteValue.From(recipient);
        }
        return expected;
    }

    private static void RequireFixedHeaderTerminal(SqlConnection conn, SqlTransaction tx, long shipmentId,
        ShipmentRemovalWitness expected, SqlShipmentDraftRemovalRanges.Indexes indexes)
    {
        using var cmd=new SqlCommand(OwnedShipmentWitnessSql(indexes,hold:true,MaxOwnedFixedHeaderLines+1),conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=shipmentId;
        using var reader=cmd.ExecuteReader(CommandBehavior.SequentialAccess);
        RequireFixedHeaderTerminal(reader,expected);
    }

    internal static void RequireFixedHeaderTerminal(System.Data.Common.DbDataReader reader, ShipmentRemovalWitness expected)
    {
        RequireNativeShipmentGraph(reader,expected,FixedHeaderMismatch);
        if(reader.NextResult()) throw new DBConcurrencyException(FixedHeaderMismatch);
    }
}