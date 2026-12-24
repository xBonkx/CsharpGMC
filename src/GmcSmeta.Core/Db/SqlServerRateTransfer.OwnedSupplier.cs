using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerRateTransfer
{
    private const string TransferSupplierSet="supplier_id=@supplier,updated_at=SYSDATETIME(),updated_by=@user";
    internal sealed record SupplierSwitch(long Position,long Donor);
    internal sealed record ProcurementTouch(DateTime At,string By);

    internal sealed partial class OwnedCommand
    {
        private readonly SupplierSwitch? supplierSwitch;
        private readonly SqlWriteChange? supplierChange;
        private readonly SqlWriteGeneratedIds.RequestIdentity? priorSupplierTouch;
        private static readonly int TouchHeaderBytes=SqlWriteGeneratedIds.PayloadBytes(1);
        private static readonly int TouchProofBytes=TouchHeaderBytes+SqlMaterialSupplierCreateCommand.NativeTouchBytes;

        private static bool ValidSupplierSwitch(OwnedOriginal original,SqlWriteIntent intent,SupplierSwitch? selected,
            SqlWriteGeneratedIds.RequestIdentity? prior,SqlWriteChange[] other,SqlWriteChange[] rates,bool history,bool redo)
        {
            if(selected is null) return other.Length==0 && prior is null;
            if(!original.SupplierTouchSlot || history!=prior.HasValue || other is not [var change] ||
                !original.Rows.TryGetValue(selected.Position,out var recipient) || !original.Rows.TryGetValue(selected.Donor,out var donor) ||
                !original.HasOwnedPurchaseRatePair(checked((int)selected.Donor),checked((int)selected.Position)) ||
                !original.NeedsSupplierSwitch(checked((int)selected.Donor),checked((int)selected.Position)) || recipient.ProcurementId is not >0 ||
                change.Target!=new SqlWriteTarget(SqlWriteEntity.Procurement,recipient.ProcurementId.Value,"supplier_id") ||
                !change.Expected.MatchesNative(history&&!redo?donor.Supplier:recipient.Supplier) ||
                !change.Desired.MatchesNative(history&&!redo?recipient.Supplier:donor.Supplier) ||
                !rates.Any(c=>c.Target.Field=="purchase_price") || rates.Any(c=>c.Target.Id!=selected.Position || c.Target.Field is not ("purchase_price" or "formula_purchase_price"))) return false;
            bool Has(string field,object value)=>intent.Expectations.Any(e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Procurement,recipient.ProcurementId.Value,field) && e.Expected.MatchesNative(value));
            return Has("transfer_supplier_donor",selected.Donor) && (prior is null ||
                Has("transfer_touch_operation",prior.Value.OperationId.ToString("N")) && Has("transfer_touch_hash",prior.Value.RequestFingerprint));
        }

        private SqlWriteIntent BindPriorSupplierProof(SqlWriteIntent inverse,SqlWriteGeneratedIds.RequestIdentity prior)
        {
            var target=supplierChange!.Target;
            var keys=inverse.Changes.Select(c=>c.Target).ToHashSet();
            SqlWriteTarget Proof(string field)=>new(target.Entity,target.Id,field);
            var operation=Proof("transfer_touch_operation");
            var hash=Proof("transfer_touch_hash");
            var dependencies=inverse.Expectations.Where(e=>!keys.Contains(e.Target) && e.Target!=operation && e.Target!=hash)
                .Append(new(operation,SqlWriteValue.From(prior.OperationId.ToString("N"))))
                .Append(new(hash,SqlWriteValue.From(prior.RequestFingerprint)));
            return new(inverse.OperationId,inverse.ClientSessionId,inverse.Kind,inverse.Changes,dependencies,inverse.AtomicGroupId,inverse.ProtocolEpoch);
        }

        private long ReceiptPosition(SqlWriteTarget target)=>target.Entity==SqlWriteEntity.Procurement?supplierSwitch!.Position:target.Id;
        private NativeRateRow WithSupplier(NativeRateRow row,SqlWriteValue supplier,ProcurementTouch touch)
        {
            var id=(long?)supplier.Value;
            var source=original.Rows[supplierSwitch!.Donor];
            var previous=original.Rows[supplierSwitch.Position];
            var name=id==source.Supplier?source.RetainedPlan!.SupplierName:previous.RetainedPlan!.SupplierName;
            return row with { Supplier=id,UpdatedAt=touch.At,UpdatedBy=touch.By,
                RetainedPlan=row.RetainedPlan! with { SupplierName=name } };
        }

        private NativeRateRow ExpectedSupplierOriginal(NativeRateRow row,ProcurementTouch? prior)
        {
            if(supplierSwitch?.Position!=row.Id || !history) return row;
            if(prior is null) throw new SqlWriteDependencyException("Нет подтверждённой отметки закупки.");
            var expected=WithSupplier(row,supplierChange!.Expected,prior);
            if(redo && !SameCoordinates(row,expected)) throw new SqlWriteDependencyException("История закупки изменилась.");
            return expected;
        }

        private NativeRateRow ExpectedSupplierResult(NativeRateRow row,ProcurementTouch? touch)
        {
            if(supplierSwitch?.Position!=row.Id) return row;
            if(touch is null) throw new SqlWriteDependencyException("Нет подтверждения изменения закупки.");
            return WithSupplier(row,supplierChange!.Desired,touch);
        }

        internal byte[] EncodeSupplierTouch(ProcurementTouch touch)
        {
            var bytes=new byte[TouchProofBytes];
            SqlWriteGeneratedIds.Encode(Intent,FixtureNonce,[supplierChange!.Target.Id]).CopyTo(bytes,0);
            using var stream=new MemoryStream(bytes,writable:true){Position=TouchHeaderBytes};
            using var writer=new BinaryWriter(stream);
            SqlMaterialSupplierCreateCommand.WriteTouch(writer,touch.At,touch.By);
            return bytes;
        }

        internal ProcurementTouch DecodeSupplierTouch(byte[] bytes,SqlWriteGeneratedIds.RequestIdentity identity)
        {
            if(bytes.Length!=TouchProofBytes || SqlWriteGeneratedIds.Decode(bytes[..TouchHeaderBytes],identity,FixtureNonce,1).Single()!=supplierChange!.Target.Id)
                throw new InvalidDataException("Квитанция относится к другой закупке.");
            using var stream=new MemoryStream(bytes,writable:false){Position=TouchHeaderBytes};
            using var reader=new BinaryReader(stream);
            var (at,by)=SqlMaterialSupplierCreateCommand.ReadTouch(reader);
            if(by.Length==0 || stream.Position!=stream.Length) throw new InvalidDataException("Неверная отметка закупки.");
            return new(at,by);
        }

        private ProcurementTouch ReadSupplierTouch(SqlConnection conn,SqlTransaction tx,SqlWriteGeneratedIds.RequestIdentity identity,
            CancellationToken token,byte[]? emitted=null)
        {
            var bytes=SqlWriteGeneratedIds.ReadPayload(conn,tx,identity,TouchProofBytes,token)??
                throw new SqlWriteDependencyException("Нет защищённой квитанции изменения закупки.");
            if(emitted is not null && !emitted.AsSpan().SequenceEqual(bytes)) throw new InvalidDataException("Отметка закупки не соответствует журналу.");
            return DecodeSupplierTouch(bytes,identity);
        }

        private ProcurementTouch UpdateSupplier(SqlConnection conn,SqlTransaction tx)
        {
            // Legacy transfer updates an existing procurement's supplier and
            // server touch; its own Undo restored the native snapshot. Do not
            // manufacture a timestamp in advance or insert a missing plan.
            var restore=history&&!redo;
            var originalRow=original.Rows[supplierSwitch!.Position];
            var set=restore?"supplier_id=@supplier,updated_at=@oldAt,updated_by=@user":TransferSupplierSet;
            using var cmd=new SqlCommand($"""
                DECLARE @touch TABLE(id bigint NOT NULL,updated_at datetime2(7) NOT NULL,updated_by nvarchar(64) NOT NULL);
                UPDATE dbo.procurement SET {set}
                OUTPUT inserted.id,inserted.updated_at,inserted.updated_by INTO @touch
                WHERE id=@procurement AND position_id=@position;
                SELECT id,updated_at,updated_by FROM @touch;
                """,conn,tx);
            cmd.Parameters.Add("@supplier",SqlDbType.BigInt).Value=supplierChange!.Desired.Value??DBNull.Value;
            cmd.Parameters.Add("@procurement",SqlDbType.BigInt).Value=supplierChange.Target.Id;
            cmd.Parameters.Add("@position",SqlDbType.BigInt).Value=supplierSwitch.Position;
            var user=restore?originalRow.UpdatedBy!:Environment.UserName;
            if(user.Length is <1 or >64) throw new SqlWriteDependencyException("Неверная отметка пользователя закупки.");
            cmd.Parameters.Add("@user",SqlDbType.NVarChar,64).Value=user;
            if(restore)
            {
                var at=cmd.Parameters.Add("@oldAt",SqlDbType.DateTime2);
                at.Scale=7;
                at.Value=originalRow.UpdatedAt!.Value;
            }
            using var reader=cmd.ExecuteReader();
            if(!reader.Read() || SqlInteger.ReadInt64(reader,0)!=supplierChange.Target.Id)
                throw new SqlWriteDependencyException("Закупка изменилась во время переноса.");
            var actual=new ProcurementTouch(reader.GetDateTime(1),reader.GetString(2));
            if(reader.Read() || reader.NextResult() || actual.By!=user || restore && actual.At!=originalRow.UpdatedAt)
                throw new SqlWriteDependencyException("Не подтверждена отметка изменения закупки.");
            return actual;
        }
    }
}
