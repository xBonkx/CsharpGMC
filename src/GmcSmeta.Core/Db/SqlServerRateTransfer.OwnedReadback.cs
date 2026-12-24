using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerRateTransfer
{
    internal sealed partial class OwnedCommand
    {
        // Published readback needs only the target of an already committed
        // operation. A peer may edit or remove the source after that COMMIT.
        internal bool MatchesTargetReadback(SqlConnection conn, SqlTransaction tx, int contract, Guid epoch,
            SqlWriteReceipt receipt, CancellationToken token)
        {
            if (tx.IsolationLevel != IsolationLevel.Snapshot || !ReferenceEquals(tx.Connection, conn) ||
                contract != original.Data.Target.Id || epoch != Intent.ProtocolEpoch ||
                receipt.OperationId != Intent.OperationId || receipt.ClientSessionId != Intent.ClientSessionId ||
                receipt.RequestFingerprint != Intent.RequestFingerprint || receipt.Changes.Count != Intent.Changes.Count)
                return false;
            IReadOnlyDictionary<long,ProcurementTouch>? touches=null;
            if(supplierSwitches.Length>0)
                try { touches=ReadSupplierTouches(conn,tx,new(Intent),token,receipt.GeneratedIdentity); }
                catch (Exception error) when(error is InvalidDataException or SqlWriteDependencyException) { return false; }
            try { RequireCreationRoots(conn,tx,token,history&&!redo?null:touches); }
            catch(SqlWriteDependencyException) { return false; }
            using var cmd = new SqlCommand { Connection = conn, Transaction = tx };
            cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = contract;
            cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = original.TargetObject;
            cmd.Parameters.Add("@company", SqlDbType.BigInt).Value = (object?)original.TargetCompany ?? DBNull.Value;
            // The scope budget already bounds this indexed ID list below 2100 SQL parameters.
            var targetParameters = new List<string>(positions.Count);
            foreach (var position in positions.Keys)
            {
                var name = "@pos" + targetParameters.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
                targetParameters.Add(name);
                cmd.Parameters.Add(name, SqlDbType.BigInt).Value = position;
            }
            cmd.CommandText = $"""
                SELECT p.id,p.work_cost,p.work_sell,p.purchase_price,p.price,p.formulas,pr.id,pr.supplier_id,
                    pr.updated_at,pr.updated_by,p.system_id,p.parent_id,p.stage_src{(purchase ? PlanNames : "")}
                FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                JOIN dbo.contracts c ON c.id=sy.contract_id AND c.object_id=@object
                JOIN dbo.objects o ON o.id=c.object_id
                LEFT JOIN dbo.procurement pr ON pr.position_id=p.id {(purchase ? PlanSupplierJoin : "")}
                WHERE sy.contract_id=@contract AND ISNULL(c.locked,0)=0
                    AND (c.company_id=@company OR (c.company_id IS NULL AND @company IS NULL))
                    AND
                """ + " " + OwnedOrdinaryRateDocumentPredicate(hold: false) + " AND p.id IN (" + string.Join(",", targetParameters) + ");";
            if (purchase) cmd.CommandText = cmd.CommandText.TrimEnd(';') + " AND " + TransferPurchaseEligibility + ";";
            var rows = new Dictionary<long, NativeRateRow>();
            using var cancel = SqlReadCancellation.Register(cmd, token);
            using var r = SqlReadCancellation.ExecuteReader(cmd, token);
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                double? Number(int i) => r.IsDBNull(i) ? null : r.GetDouble(i);
                long? Id(int i) => r.IsDBNull(i) ? null : SqlInteger.ReadInt64(r, i);
                string? Text(int i) => r.IsDBNull(i) ? null : r.GetString(i);
                var id = SqlInteger.ReadInt64(r, 0);
                if (!rows.TryAdd(id, new(contract, id, Number(1), Number(2), Number(3), Number(4), Text(5), Id(6), Id(7),
                        r.IsDBNull(8) ? null : r.GetDateTime(8), Text(9), SqlInteger.ReadInt64(r, 10), Id(11), Id(12),
                        purchase ? true : null, ReadRetainedPlan(r,13,purchase,Id(6)))))
                    return false;
            }
            return MatchesTargetReadbackRows(receipt, rows,touches);
        }

        internal bool MatchesTargetReadbackRows(SqlWriteReceipt receipt, IReadOnlyDictionary<long, NativeRateRow> rows,IReadOnlyDictionary<long,ProcurementTouch>? touches=null)
        {
            if (receipt.Changes.Count != Intent.Changes.Count || rows.Count != positions.Count) return false;
            try
            {
                if(supplierSwitches.Length>0 && touches is null)
                {
                    if(receipt.GeneratedIdentity is not { } payload) return false;
                    touches=DecodeSupplierTouches(payload,new(Intent));
                }
                if(supplierSwitches.Length>0 && !HasCompleteTouches(touches)) return false;
                if(positions.Any(pair=>!rows.TryGetValue(pair.Key,out var row) ||
                    !SameCoordinates(ExpectedSupplierResult(original.Rows[pair.Key],touches?.GetValueOrDefault(pair.Key)),row) ||
                    pair.Value.Count==0 && !MatchesSupplierOnlyPrice(row))) return false;
                return receipt.Changes.All(written => supplierPositions.TryGetValue(written.Target,out var position)
                    ? written.Before.Equals(supplierChanges[position].Expected) && written.After.Equals(supplierChanges[position].Desired) &&
                        written.After.MatchesNative(rows[position].Supplier)
                    : positions.TryGetValue(written.Target.Id, out var changes) &&
                    changes.TryGetValue(written.Target.Field, out var change) && written.Target == change.Target &&
                    written.Before.Equals(change.Expected) && written.After.Equals(change.Desired) &&
                    written.After.MatchesNative(rows[written.Target.Id].Value(written.Target.Field)) &&
                    MatchesUnchangedFormula(rows[written.Target.Id], written.Target.Field,changes));
            }
            catch (Exception error) when(error is InvalidDataException or SqlWriteDependencyException) { return false; }
        }
    }
}
