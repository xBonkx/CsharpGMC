using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerRateTransfer
{
    private static string TransferSupplierAssignment(string supplier,string stamp,string actor)=>
        $"supplier_id={supplier},updated_at={stamp},updated_by={actor}";
    private static readonly string TransferSupplierSet=TransferSupplierAssignment("@supplier","SYSDATETIME()","@user");
    internal sealed record SupplierSwitch(long Position,long Donor);
    internal sealed record ProcurementTouch(DateTime At,string By,long? Id=null);
    internal static SqlWriteTarget SupplierTarget(NativeRateRow row)=>row.ProcurementId is long procurement
        ? new(SqlWriteEntity.Procurement,procurement,"supplier_id") : new(SqlWriteEntity.Position,row.Id,"material_supplier_creation");

    internal sealed partial class OwnedCommand
    {
        private readonly SupplierSwitch[] supplierSwitches;
        private readonly IReadOnlyDictionary<long,SqlWriteChange> supplierChanges;
        private readonly IReadOnlyDictionary<SqlWriteTarget,long> supplierPositions;
        private readonly SqlWriteGeneratedIds.RequestIdentity? priorSupplierTouch;
        private bool CreatesSupplierPlan=>supplierSwitches.Length==1 && original.Rows[supplierSwitches[0].Position].ProcurementId is null;
        private SupplierSwitch CreatedSwitch=>supplierSwitches.Single();
        private long? CreatedPlanResultId(IReadOnlyDictionary<long,ProcurementTouch>? touches)=>
            CreatesSupplierPlan && !(history&&!redo)?touches?.GetValueOrDefault(CreatedSwitch.Position)?.Id:null;
        private int TouchHeaderBytes=>SqlWriteGeneratedIds.PayloadBytes(supplierSwitches.Length);
        private int TouchProofBytes=>TouchHeaderBytes+supplierSwitches.Length*SqlMaterialSupplierCreateCommand.NativeTouchBytes;

        private static bool ValidSupplierSwitches(OwnedOriginal original,SqlWriteIntent intent,SupplierSwitch[] selected,
            SqlWriteGeneratedIds.RequestIdentity? prior,SqlWriteChange[] other,SqlWriteChange[] rates,bool history,bool redo)
        {
            if(selected.Length==0) return other.Length==0 && prior is null;
            if(!original.SupplierTouchSlot || history!=prior.HasValue || selected.Length!=other.Length ||
                selected.Select(s=>s.Position).Distinct().Count()!=selected.Length || selected.Select(s=>s.Donor).Distinct().Count()!=selected.Length ||
                rates.Any(c=>c.Target.Field is not ("purchase_price" or "formula_purchase_price"))) return false;
            var changes=other.ToDictionary(c=>c.Target);
            foreach(var pair in selected)
            {
                if(!original.Rows.TryGetValue(pair.Position,out var recipient) || !original.Rows.TryGetValue(pair.Donor,out var donor) ||
                    !original.HasOwnedPurchaseRatePair(checked((int)pair.Donor),checked((int)pair.Position)) ||
                    !original.NeedsSupplierSwitch(checked((int)pair.Donor),checked((int)pair.Position)) ||
                    (recipient.ProcurementId is not >0 && (!recipient.CanCreatePurchase || selected.Length!=1 || rates.Any(c=>c.Target.Id!=pair.Position))) ||
                    !changes.TryGetValue(SupplierTarget(recipient),out var change) ||
                    !change.Expected.MatchesNative(history&&!redo?donor.Supplier:recipient.Supplier) ||
                    !change.Desired.MatchesNative(history&&!redo?recipient.Supplier:donor.Supplier) ||
                    !rates.Any(c=>c.Target.Id==pair.Position && c.Target.Field=="purchase_price")) return false;
                bool Has(string field,object value)=>intent.Expectations.Any(e=>e.Target==new SqlWriteTarget(change.Target.Entity,change.Target.Id,field) && e.Expected.MatchesNative(value));
                if(!Has("transfer_supplier_donor",pair.Donor) || prior is not null &&
                    !(Has("transfer_touch_operation",prior.Value.OperationId.ToString("N")) && Has("transfer_touch_hash",prior.Value.RequestFingerprint))) return false;
            }
            return true;
        }

        private SqlWriteIntent BindPriorSupplierProof(SqlWriteIntent inverse,SqlWriteGeneratedIds.RequestIdentity prior)
        {
            var keys=inverse.Changes.Select(c=>c.Target).ToHashSet();
            var dependencies=inverse.Expectations.Where(e=>!keys.Contains(e.Target)).ToDictionary(e=>e.Target);
            foreach(var change in supplierChanges.Values)
            {
                SqlWriteTarget Proof(string field)=>new(change.Target.Entity,change.Target.Id,field);
                var operation=Proof("transfer_touch_operation");
                var hash=Proof("transfer_touch_hash");
                dependencies[operation]=new(operation,SqlWriteValue.From(prior.OperationId.ToString("N")));
                dependencies[hash]=new(hash,SqlWriteValue.From(prior.RequestFingerprint));
            }
            return new(inverse.OperationId,inverse.ClientSessionId,inverse.Kind,inverse.Changes,dependencies.Values,inverse.AtomicGroupId,inverse.ProtocolEpoch);
        }

        private long ReceiptPosition(SqlWriteTarget target)=>supplierPositions.TryGetValue(target,out var position)?position:target.Id;
        private NativeRateRow WithSupplier(NativeRateRow row,SqlWriteValue supplier,ProcurementTouch touch)
        {
            var id=(long?)supplier.Value;
            var source=original.Rows[supplierSwitches.Single(s=>s.Position==row.Id).Donor];
            var previous=original.Rows[row.Id];
            var name=id==source.Supplier?source.RetainedPlan!.SupplierName:previous.RetainedPlan?.SupplierName;
            if(CreatesSupplierPlan)
            {
                if(touch.Id is not >0) throw new SqlWriteDependencyException("Нет подтверждённого ID созданной закупки.");
                var itemName=original.Data.Target.Rows.Single(r=>r.Id==row.Id).Name;
                return row with { ProcurementId=touch.Id,Supplier=id,UpdatedAt=touch.At,UpdatedBy=touch.By,RetainedPlan=new(itemName,name) };
            }
            return row with { Supplier=id,UpdatedAt=touch.At,UpdatedBy=touch.By,
                RetainedPlan=row.RetainedPlan! with { SupplierName=name } };
        }

        private NativeRateRow ExpectedSupplierOriginal(NativeRateRow row,ProcurementTouch? prior)
        {
            if(!supplierChanges.TryGetValue(row.Id,out var change) || !history) return row;
            if(prior is null) throw new SqlWriteDependencyException("Нет подтверждённой отметки закупки.");
            if(CreatesSupplierPlan && redo)
                return prior.Id is >0?row:throw new SqlWriteDependencyException("Нет подтверждения удалённой закупки.");
            var expected=WithSupplier(row,change.Expected,prior);
            if(redo && !SameCoordinates(row,expected)) throw new SqlWriteDependencyException("История закупки изменилась.");
            return expected;
        }

        private NativeRateRow ExpectedSupplierResult(NativeRateRow row,ProcurementTouch? touch)
        {
            if(!supplierChanges.TryGetValue(row.Id,out var change)) return row;
            if(touch is null) throw new SqlWriteDependencyException("Нет подтверждения изменения закупки.");
            if(CreatesSupplierPlan && history&&!redo)
            {
                if(touch.Id is not >0) throw new SqlWriteDependencyException("Нет подтверждения удалённой закупки.");
                return row with { ProcurementId=null,Supplier=null,UpdatedAt=null,UpdatedBy=null,RetainedPlan=null };
            }
            if(history&&!redo && (touch.At!=original.Rows[row.Id].UpdatedAt || touch.By!=original.Rows[row.Id].UpdatedBy))
                throw new SqlWriteDependencyException("Отмена должна восстановить исходную отметку закупки.");
            return WithSupplier(row,change.Desired,touch);
        }

        private bool HasCompleteTouches(IReadOnlyDictionary<long,ProcurementTouch>? touches)=>touches is not null &&
            touches.Count==supplierSwitches.Length && supplierSwitches.All(pair=>touches.TryGetValue(pair.Position,out var touch) &&
                touch.By.Length is >0 and <=64 && (CreatesSupplierPlan?touch.Id is >0:touch.Id is null));

        // One ordered, operation-bound native artifact for the entire transfer.
        // Same single-row binary format; each slot owns a different procurement.
        internal byte[] EncodeSupplierTouches(IReadOnlyDictionary<long,ProcurementTouch> touches)
        {
            if(!HasCompleteTouches(touches)) throw new InvalidDataException("Нет полного подтверждения закупок.");
            var bytes=new byte[TouchProofBytes];
            var ids=supplierSwitches.Select(pair=>CreatesSupplierPlan?touches[pair.Position].Id!.Value:supplierChanges[pair.Position].Target.Id).ToArray();
            SqlWriteGeneratedIds.Encode(Intent,FixtureNonce,ids).CopyTo(bytes,0);
            using var stream=new MemoryStream(bytes,writable:true){Position=TouchHeaderBytes};
            using var writer=new BinaryWriter(stream);
            for(var i=0;i<supplierSwitches.Length;i++)
            {
                // Shared WriteTouch writes only the used UTF-16 characters.
                // Keep its existing fixed-width zero padding between slots.
                stream.Position=TouchHeaderBytes+i*SqlMaterialSupplierCreateCommand.NativeTouchBytes;
                var touch=touches[supplierSwitches[i].Position];
                SqlMaterialSupplierCreateCommand.WriteTouch(writer,touch.At,touch.By);
            }
            return bytes;
        }

        internal IReadOnlyDictionary<long,ProcurementTouch> DecodeSupplierTouches(byte[] bytes,SqlWriteGeneratedIds.RequestIdentity identity)
        {
            if(bytes.Length!=TouchProofBytes) throw new InvalidDataException("Неверный размер подтверждения закупок.");
            var ids=SqlWriteGeneratedIds.Decode(bytes[..TouchHeaderBytes],identity,FixtureNonce,supplierSwitches.Length);
            using var stream=new MemoryStream(bytes,writable:false){Position=TouchHeaderBytes};
            using var reader=new BinaryReader(stream);
            var result=new Dictionary<long,ProcurementTouch>(ids.Length);
            for(var i=0;i<ids.Length;i++)
            {
                var position=supplierSwitches[i].Position;
                if(!CreatesSupplierPlan && ids[i]!=supplierChanges[position].Target.Id)
                    throw new InvalidDataException("Квитанция относится к другой закупке.");
                var (at,by)=SqlMaterialSupplierCreateCommand.ReadTouch(reader);
                if(by.Length==0) throw new InvalidDataException("Неверная отметка закупки.");
                result.Add(position,new(at,by,CreatesSupplierPlan?ids[i]:null));
            }
            if(stream.Position!=stream.Length) throw new InvalidDataException("Неверная длина подтверждения закупок.");
            return result;
        }

        private IReadOnlyDictionary<long,ProcurementTouch> ReadSupplierTouches(SqlConnection conn,SqlTransaction tx,SqlWriteGeneratedIds.RequestIdentity identity,
            CancellationToken token,byte[]? emitted=null)
        {
            var bytes=SqlWriteGeneratedIds.ReadPayload(conn,tx,identity,TouchProofBytes,token)??
                throw new SqlWriteDependencyException("Нет защищённой квитанции изменения закупок.");
            if(emitted is not null && !emitted.AsSpan().SequenceEqual(bytes)) throw new InvalidDataException("Отметки закупок не соответствуют журналу.");
            return DecodeSupplierTouches(bytes,identity);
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
            var root=original.Rows[CreatedSwitch.Position];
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
            cmd.Parameters.Add("@position",SqlDbType.BigInt).Value=CreatedSwitch.Position;
            if(deletion)
            {
                if(prior?.Id is not >0) throw new SqlWriteDependencyException("Нет квитанции созданной закупки.");
                cmd.Parameters.Add("@procurement",SqlDbType.BigInt).Value=prior.Id.Value;
                cmd.ExecuteNonQuery();
                return prior;
            }
            cmd.Parameters.Add("@cid",SqlDbType.BigInt).Value=original.Data.Target.Id;
            cmd.Parameters.Add("@supplier",SqlDbType.BigInt).Value=supplierChanges[CreatedSwitch.Position].Desired.Value!;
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

        private IReadOnlyDictionary<long,ProcurementTouch> UpdateSuppliers(SqlConnection conn,SqlTransaction tx,
            IReadOnlyDictionary<long,ProcurementTouch>? prior)
        {
            if(CreatesSupplierPlan)
                return new Dictionary<long,ProcurementTouch>{{CreatedSwitch.Position,UpdateCreatedPlan(conn,tx,prior?.GetValueOrDefault(CreatedSwitch.Position))}};
            // The same server touch and native Undo as the single-row route.
            // One bounded set-based UPDATE, one OUTPUT, no individual commits.
            var restore=history&&!redo;
            using var cmd=new SqlCommand { Connection=conn,Transaction=tx };
            var values=new List<string>(supplierSwitches.Length);
            var wanted=new Dictionary<long,(long Position,string Actor,DateTime? Stamp)>();
            foreach(var pair in supplierSwitches)
            {
                var change=supplierChanges[pair.Position];
                var row=original.Rows[pair.Position];
                var actor=restore?row.UpdatedBy!:Environment.UserName;
                if(actor.Length is <1 or >64) throw new SqlWriteDependencyException("Неверная отметка пользователя закупки.");
                var i=values.Count;
                cmd.Parameters.Add("@proc"+i,SqlDbType.BigInt).Value=change.Target.Id;
                cmd.Parameters.Add("@pos"+i,SqlDbType.BigInt).Value=pair.Position;
                cmd.Parameters.Add("@supplier"+i,SqlDbType.BigInt).Value=change.Desired.Value??DBNull.Value;
                cmd.Parameters.Add("@actor"+i,SqlDbType.NVarChar,64).Value=actor;
                var stamp=cmd.Parameters.Add("@stamp"+i,SqlDbType.DateTime2);
                stamp.Scale=7;
                stamp.Value=restore?row.UpdatedAt!.Value:DBNull.Value;
                values.Add($"(@proc{i},@pos{i},@supplier{i},@actor{i},@stamp{i})");
                wanted.Add(change.Target.Id,(pair.Position,actor,restore?row.UpdatedAt:null));
            }
            if(cmd.Parameters.Count>=2100) throw new SqlWriteDependencyException("Слишком много закупок для одного переноса.");
            var set=TransferSupplierAssignment("v.supplier_id",restore?"v.stamp":"SYSDATETIME()","v.actor");
            cmd.CommandText=$"""
                DECLARE @touch TABLE(id bigint NOT NULL PRIMARY KEY,updated_at datetime2(7) NOT NULL,updated_by nvarchar(64) NOT NULL);
                UPDATE p SET {set}
                OUTPUT inserted.id,inserted.updated_at,inserted.updated_by INTO @touch
                FROM dbo.procurement p
                JOIN (VALUES {string.Join(",",values)}) v(id,position_id,supplier_id,actor,stamp) ON p.id=v.id AND p.position_id=v.position_id;
                SELECT id,updated_at,updated_by FROM @touch;
                """;
            using var reader=cmd.ExecuteReader();
            var result=new Dictionary<long,ProcurementTouch>(wanted.Count);
            while(reader.Read())
            {
                var id=SqlInteger.ReadInt64(reader,0);
                if(!wanted.TryGetValue(id,out var expected) || reader.IsDBNull(1) || reader.IsDBNull(2))
                    throw new SqlWriteDependencyException("Закупка изменилась во время переноса.");
                var actual=new ProcurementTouch(reader.GetDateTime(1),reader.GetString(2));
                if(actual.By!=expected.Actor || restore && actual.At!=expected.Stamp || !result.TryAdd(expected.Position,actual))
                    throw new SqlWriteDependencyException("Не подтверждена отметка изменения закупки.");
            }
            if(result.Count!=wanted.Count || reader.NextResult()) throw new SqlWriteDependencyException("Не подтверждён весь набор закупок.");
            return result;
        }
    }
}
