using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerRateTransfer
{
    private const string TransferSupplierSet="supplier_id=@supplier,updated_at=SYSDATETIME(),updated_by=@user";
    internal sealed record SupplierSwitch(long Position,long Donor);
    internal sealed record ProcurementTouch(DateTime At,string By,long? Id=null);
    internal static SqlWriteTarget SupplierTarget(NativeRateRow row)=>row.ProcurementId is long procurement
        ? new(SqlWriteEntity.Procurement,procurement,"supplier_id") : new(SqlWriteEntity.Position,row.Id,"material_supplier_creation");

    internal sealed partial class OwnedCommand
    {
        private readonly SupplierSwitch? supplierSwitch;
        private readonly SqlWriteChange? supplierChange;
        private readonly SqlWriteGeneratedIds.RequestIdentity? priorSupplierTouch;
        private bool CreatesSupplierPlan=>supplierSwitch is { } selected && original.Rows[selected.Position].ProcurementId is null;
        private long? CreatedPlanResultId(ProcurementTouch? touch)=>CreatesSupplierPlan && !(history&&!redo)?touch?.Id:null;
        private static readonly int TouchHeaderBytes=SqlWriteGeneratedIds.PayloadBytes(1);
        private static readonly int TouchProofBytes=TouchHeaderBytes+SqlMaterialSupplierCreateCommand.NativeTouchBytes;

        private static bool ValidSupplierSwitch(OwnedOriginal original,SqlWriteIntent intent,SupplierSwitch? selected,
            SqlWriteGeneratedIds.RequestIdentity? prior,SqlWriteChange[] other,SqlWriteChange[] rates,bool history,bool redo)
        {
            if(selected is null) return other.Length==0 && prior is null;
            if(!original.SupplierTouchSlot || history!=prior.HasValue || other is not [var change] ||
                !original.Rows.TryGetValue(selected.Position,out var recipient) || !original.Rows.TryGetValue(selected.Donor,out var donor) ||
                !original.HasOwnedPurchaseRatePair(checked((int)selected.Donor),checked((int)selected.Position)) ||
                !original.NeedsSupplierSwitch(checked((int)selected.Donor),checked((int)selected.Position)) ||
                !(recipient.ProcurementId is >0 || recipient.CanCreatePurchase) || change.Target!=SupplierTarget(recipient) ||
                !change.Expected.MatchesNative(history&&!redo?donor.Supplier:recipient.Supplier) ||
                !change.Desired.MatchesNative(history&&!redo?recipient.Supplier:donor.Supplier) ||
                !rates.Any(c=>c.Target.Field=="purchase_price") || rates.Any(c=>c.Target.Id!=selected.Position || c.Target.Field is not ("purchase_price" or "formula_purchase_price"))) return false;
            bool Has(string field,object value)=>intent.Expectations.Any(e=>e.Target==new SqlWriteTarget(change.Target.Entity,change.Target.Id,field) && e.Expected.MatchesNative(value));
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
            var name=id==source.Supplier?source.RetainedPlan!.SupplierName:previous.RetainedPlan?.SupplierName;
            if(CreatesSupplierPlan)
            {
                if(touch.Id is not >0) throw new SqlWriteDependencyException("Нет подтверждённого ID созданной закупки.");
                var itemName=original.Data.Target.Rows.Single(r=>r.Id==supplierSwitch.Position).Name;
                return row with { ProcurementId=touch.Id,Supplier=id,UpdatedAt=touch.At,UpdatedBy=touch.By,RetainedPlan=new(itemName,name) };
            }
            return row with { Supplier=id,UpdatedAt=touch.At,UpdatedBy=touch.By,
                RetainedPlan=row.RetainedPlan! with { SupplierName=name } };
        }

        private NativeRateRow ExpectedSupplierOriginal(NativeRateRow row,ProcurementTouch? prior)
        {
            if(supplierSwitch?.Position!=row.Id || !history) return row;
            if(prior is null) throw new SqlWriteDependencyException("Нет подтверждённой отметки закупки.");
            if(CreatesSupplierPlan && redo)
                return prior.Id is >0?row:throw new SqlWriteDependencyException("Нет подтверждения удалённой закупки.");
            var expected=WithSupplier(row,supplierChange!.Expected,prior);
            if(redo && !SameCoordinates(row,expected)) throw new SqlWriteDependencyException("История закупки изменилась.");
            return expected;
        }

        private NativeRateRow ExpectedSupplierResult(NativeRateRow row,ProcurementTouch? touch)
        {
            if(supplierSwitch?.Position!=row.Id) return row;
            if(touch is null) throw new SqlWriteDependencyException("Нет подтверждения изменения закупки.");
            if(CreatesSupplierPlan && history&&!redo)
            {
                if(touch.Id is not >0) throw new SqlWriteDependencyException("Нет подтверждения удалённой закупки.");
                return row with { ProcurementId=null,Supplier=null,UpdatedAt=null,UpdatedBy=null,RetainedPlan=null };
            }
            return WithSupplier(row,supplierChange!.Desired,touch);
        }

        internal byte[] EncodeSupplierTouch(ProcurementTouch touch)
        {
            var bytes=new byte[TouchProofBytes];
            SqlWriteGeneratedIds.Encode(Intent,FixtureNonce,[CreatesSupplierPlan?touch.Id??throw new InvalidDataException("Нет ID созданной закупки."):supplierChange!.Target.Id]).CopyTo(bytes,0);
            using var stream=new MemoryStream(bytes,writable:true){Position=TouchHeaderBytes};
            using var writer=new BinaryWriter(stream);
            SqlMaterialSupplierCreateCommand.WriteTouch(writer,touch.At,touch.By);
            return bytes;
        }

        internal ProcurementTouch DecodeSupplierTouch(byte[] bytes,SqlWriteGeneratedIds.RequestIdentity identity)
        {
            if(bytes.Length!=TouchProofBytes) throw new InvalidDataException("Неверный размер подтверждения закупки.");
            var id=SqlWriteGeneratedIds.Decode(bytes[..TouchHeaderBytes],identity,FixtureNonce,1).Single();
            if(!CreatesSupplierPlan && id!=supplierChange!.Target.Id) throw new InvalidDataException("Квитанция относится к другой закупке.");
            using var stream=new MemoryStream(bytes,writable:false){Position=TouchHeaderBytes};
            using var reader=new BinaryReader(stream);
            var (at,by)=SqlMaterialSupplierCreateCommand.ReadTouch(reader);
            if(by.Length==0 || stream.Position!=stream.Length) throw new InvalidDataException("Неверная отметка закупки.");
            return new(at,by,CreatesSupplierPlan?id:null);
        }

        private ProcurementTouch ReadSupplierTouch(SqlConnection conn,SqlTransaction tx,SqlWriteGeneratedIds.RequestIdentity identity,
            CancellationToken token,byte[]? emitted=null)
        {
            var bytes=SqlWriteGeneratedIds.ReadPayload(conn,tx,identity,TouchProofBytes,token)??
                throw new SqlWriteDependencyException("Нет защищённой квитанции изменения закупки.");
            if(emitted is not null && !emitted.AsSpan().SequenceEqual(bytes)) throw new InvalidDataException("Отметка закупки не соответствует журналу.");
            return DecodeSupplierTouch(bytes,identity);
        }

        // A first assignment preserves the original plain-owner check.
        // Company KP reuse the independent root writer's exact native ranges,
        // with only the proven generated procurement ID excepted after create
        // or immediately before its own inverse. Price/receipt comparisons
        // separately verify that plan's complete tuple and touch.
        internal static string CreationRootSql(bool company,bool hold,bool retainedPlan)
        {
            if(company)
                return SqlFinancialGraphCommand.DirectCompanyQuantitySql(hold,exactPosition:true,
                    retainedRootPlan:retainedPlan,rootIdentity:true).TrimEnd().TrimEnd(';')+" AND "+PlanCreationShape+";";
            var hint=hold?" WITH(HOLDLOCK)":"";
            return $"""
                SELECT p.system_id,p.name,p.unit,c.form FROM dbo.positions p{hint}
                JOIN dbo.systems sy{hint} ON sy.id=p.system_id JOIN dbo.contracts c{hint} ON c.id=sy.contract_id
                JOIN dbo.objects o{hint} ON o.id=c.object_id WHERE p.id=@position AND c.id=@owner AND c.object_id=@object
                {SqlPlainPositionRead.MaterialSupplierCreateOwner} AND {PlanCreationShape};
                """;
        }

        private void RequireCreationRoot(SqlConnection conn,SqlTransaction tx,CancellationToken token,long? retainedPlan)
        {
            if(!CreatesSupplierPlan) return;
            var root=original.Rows[supplierSwitch!.Position];
            var shown=original.Data.Target.Rows.Single(r=>r.Id==root.Id);
            var company=original.TargetCompany;
            if(company is <=0 || retainedPlan is <=0) throw new SqlWriteDependencyException("Не подтверждён владелец закупки.");
            using var cmd=new SqlCommand(CreationRootSql(company.HasValue,tx.IsolationLevel!=IsolationLevel.Snapshot,retainedPlan.HasValue),conn,tx);
            cmd.Parameters.Add("@position",SqlDbType.BigInt).Value=root.Id;
            cmd.Parameters.Add("@owner",SqlDbType.BigInt).Value=root.Owner;
            cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=original.TargetObject;
            if(company is long companyId)
            {
                cmd.Parameters.Add("@company",SqlDbType.BigInt).Value=companyId;
                if(retainedPlan is long retainedId) cmd.Parameters.Add("@retainedRootPlan",SqlDbType.BigInt).Value=retainedId;
            }
            using var cancellation=SqlReadCancellation.Register(cmd,token);
            using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
            if(!reader.Read() || SqlInteger.ReadInt64(reader,0)!=root.System || reader.IsDBNull(1) || reader.GetString(1)!=shown.Name ||
                reader.IsDBNull(2) || reader.GetString(2)!=shown.Unit || reader.IsDBNull(3) || reader.GetString(3)!=root.PlanCreationForm || reader.Read() || reader.NextResult())
                throw new SqlWriteDependencyException("Не подтверждён исходный владелец назначения закупки.");
        }

        private ProcurementTouch UpdateCreatedPlan(SqlConnection conn,SqlTransaction tx,ProcurementTouch? prior)
        {
            var deletion=history&&!redo;
            using var cmd=new SqlCommand(deletion?SqlMaterialSupplierCreateCommand.ExactOwnProcurementDeleteSql:
                "DECLARE @created TABLE(id bigint NOT NULL PRIMARY KEY,updated_at datetime2(7) NOT NULL,updated_by nvarchar(64) NOT NULL); "+
                SqlServerCostOperations.MaterialSupplierInsertSql("@position","OUTPUT inserted.id,inserted.updated_at,inserted.updated_by INTO @created ")+
                " SELECT id,updated_at,updated_by FROM @created;",conn,tx);
            cmd.Parameters.Add("@position",SqlDbType.BigInt).Value=supplierSwitch!.Position;
            if(deletion)
            {
                if(prior?.Id is not >0) throw new SqlWriteDependencyException("Нет квитанции созданной закупки.");
                cmd.Parameters.Add("@procurement",SqlDbType.BigInt).Value=prior.Id.Value;
                cmd.ExecuteNonQuery();
                return prior;
            }
            cmd.Parameters.Add("@cid",SqlDbType.BigInt).Value=original.Data.Target.Id;
            cmd.Parameters.Add("@supplier",SqlDbType.BigInt).Value=supplierChange!.Desired.Value!;
            var user=Environment.UserName;
            if(user.Length is <1 or >64) throw new SqlWriteDependencyException("Неверная отметка пользователя закупки.");
            cmd.Parameters.Add("@user",SqlDbType.NVarChar,64).Value=user;
            using var reader=cmd.ExecuteReader();
            if(!reader.Read() || reader.IsDBNull(0) || reader.IsDBNull(1) || reader.IsDBNull(2))
                throw new SqlWriteDependencyException("Нет точного ID и отметки созданной закупки.");
            var result=new ProcurementTouch(reader.GetDateTime(1),reader.GetString(2),SqlInteger.ReadInt64(reader,0));
            if(result.Id is not >0 || result.By!=user || reader.Read() || reader.NextResult())
                throw new SqlWriteDependencyException("Не подтверждена созданная закупка.");
            return result;
        }

        private ProcurementTouch UpdateSupplier(SqlConnection conn,SqlTransaction tx,ProcurementTouch? prior)
        {
            if(CreatesSupplierPlan) return UpdateCreatedPlan(conn,tx,prior);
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
