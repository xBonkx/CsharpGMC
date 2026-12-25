using System.Data;
using System.Globalization;
using System.Xml.Linq;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Compare the exact confirmed KS-2 targets in the same Snapshot
/// as publication. This is observation of current state, not COMMIT proof.
/// A peer may have changed a target since COMMIT; never replay the write.</summary>
internal static class SqlActReceiptReadback
{
    internal static bool Matches(SqlConnection conn, SqlTransaction tx, long contractId, long actId,
        SqlWritePreparedCommand command, SqlWriteReceipt receipt, long createdActId, long createdPositionId,
        CancellationToken token,IReadOnlyDictionary<long,SqlActQuantityCommand.Original>? freshQuantities=null,
        IReadOnlyCollection<SqlActChargeOriginal>? freshCharges=null,SqlActQuantityCommand.Original? freshGraph=null,
        SqlActPropertiesCommand.Native? freshProperties=null,SqlActAdjustmentCommand.Original? freshAdjustment=null,
        SqlActSignatureCommand.Original? freshSignature=null)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        if (receipt.OperationId != command.Intent.OperationId ||
            receipt.ClientSessionId != command.Intent.ClientSessionId ||
            receipt.RequestFingerprint != command.Intent.RequestFingerprint ||
            receipt.Changes.Count != command.Intent.Changes.Count ||
            !command.DomainScope.TryGetMode(new(SqlWriteEntity.Contract,contractId,SqlWriteScopeRole.State),out _))
            return false;
        SqlActQuantityCommand.FormulaReadbackCoverage? formulaCoverage=null;
        if(createdActId==0 && createdPositionId==0)
        {
            if(freshGraph is {FullFormulaScope:true} native &&
                command.DomainScope.TryGetMode(new(SqlWriteEntity.Object,native.Header.Identity.ObjectId,SqlWriteScopeRole.State),out _) &&
                command.DomainScope.TryGetMode(new(SqlWriteEntity.Agreement,native.Header.Identity.AgreementId,SqlWriteScopeRole.State),out _) &&
                command.DomainScope.TryGetMode(new(SqlWriteEntity.Act,actId,SqlWriteScopeRole.State),out _))
                formulaCoverage=command.Adapter switch
                {
                    SqlActQuantityCommand quantityReadback=>quantityReadback.ReuseFormulaReadback(contractId,actId,receipt,native),
                    SqlActExtraCommand extraReadback=>extraReadback.ReuseFormulaReadback(contractId,actId,receipt,native),
                    _=>null
                };
            if(command.Adapter is SqlActQuantityCommand plain &&
                (formulaCoverage is { } covered && plain.CanReuseEntireFormulaReceipt(covered,receipt) ||
                 formulaCoverage is null && freshQuantities is not null &&
                 plain.ProvesPlainQuantityReadback(contractId,actId,receipt,freshQuantities))) return true;
        }
        if(createdActId==0 && createdPositionId==0 && command.Adapter is SqlActSignatureCommand signatureReadback &&
            signatureReadback.MatchLinkedSignatureReadback(contractId,actId,command.DomainScope,receipt,freshSignature) is bool signatureMatch)
            return signatureMatch;
        if(createdActId==0 && createdPositionId==0 && command.Adapter is SqlActChargeCommand chargeReadback &&
            (chargeReadback.MatchPlainChargeReadback(contractId,actId,receipt,freshCharges,freshQuantities?.Values.FirstOrDefault()?.Header) ??
             chargeReadback.MatchLinkedChargeReadback(contractId,actId,command.DomainScope,receipt,freshCharges)) is bool match)
            return match;
        if(createdActId==0 && createdPositionId==0 && command.Adapter is SqlActPropertiesCommand properties &&
            freshProperties is { } currentProperties &&
            command.DomainScope.TryGetMode(new(SqlWriteEntity.Object,currentProperties.Identity.ObjectId,SqlWriteScopeRole.State),out _) &&
            command.DomainScope.TryGetMode(new(SqlWriteEntity.Agreement,currentProperties.Identity.AgreementId,SqlWriteScopeRole.State),out _) &&
            (properties.MatchPlainPropertiesReadback(contractId,actId,receipt,currentProperties,freshCharges) ??
             properties.MatchLinkedPropertiesReadback(contractId,actId,receipt,currentProperties,freshSignature)) is bool propertyMatch)
            return propertyMatch;
        if(createdActId==0 && createdPositionId==0 && command.Adapter is SqlActAdjustmentCommand adjustmentReadback &&
            freshAdjustment is { } currentAdjustment &&
            command.DomainScope.TryGetMode(new(SqlWriteEntity.Object,currentAdjustment.Identity.ObjectId,SqlWriteScopeRole.State),out _) &&
            command.DomainScope.TryGetMode(new(SqlWriteEntity.Agreement,currentAdjustment.Identity.AgreementId,SqlWriteScopeRole.State),out _) &&
            (currentAdjustment.Identity.BaseContractId is not long adjustmentParent ||
                command.DomainScope.TryGetMode(new(SqlWriteEntity.Contract,adjustmentParent,SqlWriteScopeRole.State),out _)) &&
            command.DomainScope.TryGetMode(new(SqlWriteEntity.Act,actId,SqlWriteScopeRole.State),out _) &&
            (adjustmentReadback.ProvesPlainAdjustmentReadback(contractId,actId,receipt,currentAdjustment,freshCharges,freshGraph)
                ? true : adjustmentReadback.MatchLinkedAdjustmentReadback(contractId,actId,command.DomainScope,receipt,currentAdjustment,freshCharges))
                is bool adjustmentMatch)
            return adjustmentMatch;
        if(command.Adapter is SqlActLifecycleCommand membership && membership.ReceiptContractId!=contractId)
            return false;
        // A linked charge can still match its exact amount after the annex is
        // detached or moved. Confirm the parent from the prepared write, not
        // an owner inferred from the current amount or group.
        var parentTarget=new SqlWriteTarget(SqlWriteEntity.Contract,contractId,"base_contract_id");
        var expectedParent=command.Adapter is SqlActChargeCommand &&
            command.Intent.Expectations.SingleOrDefault(e=>e.Target==parentTarget)?.Expected is { Value:long } parent
            ? parent : null;
        var positions = new Dictionary<long,List<(SqlWriteAppliedChange Change,string Field)>>();
        var lines = new Dictionary<long,List<SqlWriteAppliedChange>>();
        var header = new List<SqlWriteAppliedChange>();
        var storage = new List<SqlWriteAppliedChange>();
        var creation = false;
        var effectiveAct = createdActId > 0 ? createdActId : actId;
        if (effectiveAct <= 0) return false;
        foreach (var change in receipt.Changes)
        {
            token.ThrowIfCancellationRequested();
            var target = change.Target;
            switch (target.Entity)
            {
                case SqlWriteEntity.Contract when target.Id == contractId && target.Field == "act_creation":
                    if (createdActId <= 0 || !change.After.MatchesNative(receipt.OperationId.ToString("N"))) return false;
                    creation = true;
                    break;
                case SqlWriteEntity.Act when target.Id == actId:
                    if (TryLogicalField(target.Field,out var positionId,out var field))
                    {
                        if(formulaCoverage?.OrdinaryPositions.Contains(positionId)!=true) AddPosition(positionId,change,field);
                    }
                    else if(target.Field=="smr_amount" && formulaCoverage?.PositionalSmr==true) break;
                    else if (target.Field is "extra_create" or "extra_name" or "extra_unit" or "extra_qty" or "extra_price" or "extra_number")
                    {
                        if (createdPositionId <= 0) return false;
                        AddPosition(createdPositionId,change,target.Field);
                    }
                    else header.Add(change);
                    break;
                case SqlWriteEntity.Position:
                    if(formulaCoverage?.ExtraPositions.Contains(target.Id)!=true) AddPosition(target.Id,change,target.Field);
                    break;
                case SqlWriteEntity.ActLine:
                    if(formulaCoverage?.ExtraLines.Contains(target.Id)==true) break;
                    if (!lines.TryGetValue(target.Id,out var list)) lines.Add(target.Id,list=new());
                    list.Add(change);
                    break;
                case SqlWriteEntity.Agreement when target.Field is "ks3_explicit" or "ks3_act_order" or "ks3_optional_deductions":
                    storage.Add(change);
                    break;
                default: return false;
            }
        }
        if(command.Adapter is SqlActLifecycleCommand lifecycleReadback &&
            lifecycleReadback.ProvesLinkedStorageReadback(contractId,actId,createdActId,receipt,freshSignature,storage))
            storage.Clear();
        // Reuse the journal marker in this very Snapshot, not merely an
        // earlier candidate ID belonging to the same act or document.
        try
        {
            if (creation && (command.Adapter is not SqlActLifecycleCommand lifecycle ||
                lifecycle.ReadReceiptCreatedId(conn,tx,token)!=createdActId)) return false;
            if (createdPositionId>0 && (command.Adapter is not SqlActExtraCommand extra ||
                !extra.IsCreation || extra.CreatedId(conn,tx,token)!=createdPositionId)) return false;
        }
        catch(SqlWriteDependencyException) { return false; }
        catch(InvalidDataException) { return false; }

        var lineOwners=(command.Adapter switch
        {
            SqlActQuantityCommand q=>q.ReceiptLineOwners,
            SqlActExtraCommand e=>e.ReceiptLineOwners,
            _=>Enumerable.Empty<(long LineId,long PositionId)>()
        }).Where(x=>lines.ContainsKey(x.LineId)).Distinct().ToDictionary(x=>x.LineId,x=>x.PositionId);
        var linePositions=lineOwners.Values.ToHashSet();
        var positionOwners=(command.Adapter switch
        {
            SqlActQuantityCommand q=>q.ReceiptPositionOwners,
            SqlActExtraCommand e=>e.ReceiptPositionOwners,
            SqlActLifecycleCommand l=>l.ReceiptPositionOwners,
            _=>Enumerable.Empty<(long PositionId,long SystemId)>()
        }).Where(x=>positions.ContainsKey(x.PositionId) || linePositions.Contains(x.PositionId)).Distinct().ToDictionary(x=>x.PositionId,x=>x.SystemId);
        if(createdPositionId>0 && command.Adapter is SqlActExtraCommand extraOwner)
            positionOwners[createdPositionId]=extraOwner.ReceiptSystemId;
        if(lines.Keys.Any(id=>!lineOwners.ContainsKey(id)) || positions.Keys.Any(id=>!positionOwners.ContainsKey(id))) return false;

        // Rates belong to the prepared postimage, not the current estimate.
        // Confirm even unchanged historical rates before publishing the receipt.
        var quantity=command.Adapter as SqlActQuantityCommand;
        var ordinaryRates=quantity?.ReceiptOrdinaryRates().Where(r=>formulaCoverage?.OrdinaryPositions.Contains(r.PositionId)!=true).ToDictionary(r=>r.PositionId);
        var extraRates=quantity?.ReceiptExtraRates().Where(r=>formulaCoverage?.ExtraLines.Contains(r.LineId)!=true).ToDictionary(r=>r.LineId);
        if(ordinaryRates?.Keys.Any(id=>!positions.ContainsKey(id))==true ||
            extraRates?.Keys.Any(id=>!lines.ContainsKey(id))==true) return false;

        // One bounded batch. Physical IDs are looked up without an owner
        // filter first; moving a row to another document is not deletion.
        using var sql = new SqlCommand("""
            SELECT c.object_id,c.agreement_id,CONVERT(bigint,b.id) FROM dbo.contracts c
            JOIN dbo.objects o ON o.id=c.object_id
            JOIN dbo.agreements g ON g.id=c.agreement_id AND g.object_id=c.object_id
            LEFT JOIN dbo.contracts b ON b.id=c.base_contract_id AND b.agreement_id=c.agreement_id
                AND b.object_id=c.object_id AND b.kind=N'main' AND b.base_contract_id IS NULL
                AND b.stage_of IS NULL AND b.stage_rest=0 AND c.kind=N'dop' AND c.stage_of IS NULL AND c.stage_rest=0
            WHERE c.id=@contract;
            SELECT a.id,a.contract_id,a.signed,a.number,a.[date],a.period_from,a.period_to,
                a.ds_no,a.ds_date,CASE WHEN @dsExtra=1 THEN a.ds_extra END,a.smr_amount,a.transport_amount,a.pnr_amount,
                a.discount_override,CONVERT(bigint,a.manual_total_cents),a.discount_percent,
                a.smr_by_system,CASE WHEN @sections=1 THEN a.section_amounts_json END,
                CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.act_lines al WHERE al.act_id=@act) THEN 1 ELSE 0 END),a.gross_adjustment_cents
            FROM (VALUES(1)) k(n) LEFT JOIN dbo.acts a ON a.id=@act;
            """,conn,tx);
        sql.Parameters.Add("@contract",SqlDbType.BigInt).Value=contractId;
        sql.Parameters.Add("@act",SqlDbType.BigInt).Value=effectiveAct;
        sql.Parameters.Add("@dsExtra",SqlDbType.Bit).Value=header.Any(c=>c.Target.Field=="ds_extra");
        sql.Parameters.Add("@sections",SqlDbType.Bit).Value=header.Any(c=>c.Target.Field=="section_amounts_json");
        var initialNet=(command.Adapter as SqlActChargeCommand)?.ReceiptLinkedInitialNet;
        if(initialNet is not null)
        {
            // Validate the same legal opening operand as the prepared edit,
            // not a newly looked-up agreement inferred from the current row.
            if(command.Intent.Expectations.SingleOrDefault(e=>e.Target.Entity==SqlWriteEntity.Agreement &&
                e.Target.Field=="ks3_initial_net") is not { } expectedInitial) return false;
            sql.CommandText += """
                SELECT CASE WHEN DATALENGTH(m.[value])<=@initialMaxBytes THEN m.[value] END
                FROM dbo.meta m WHERE m.[key]=@initialKey;
                """;
            sql.Parameters.Add("@initialKey",SqlDbType.NVarChar,512).Value=SqlServerKsInitialCosts.Key(expectedInitial.Target.Id);
            sql.Parameters.Add("@initialMaxBytes",SqlDbType.Int).Value=SqlWriteBinaryCodec.MaxTextLength*sizeof(char);
        }
        if (positions.Count != 0)
        {
            BindKeys(sql,"@positions",positions.Keys);
            var fields=positions.Values.SelectMany(c=>c.Select(x=>x.Field)).ToHashSet(StringComparer.Ordinal);
            sql.Parameters.Add("@names",SqlDbType.Bit).Value=fields.Contains("name") || fields.Contains("extra_name");
            sql.Parameters.Add("@units",SqlDbType.Bit).Value=fields.Contains("unit") || fields.Contains("extra_unit");
            sql.Parameters.Add("@numbers",SqlDbType.Bit).Value=fields.Contains("extra_number");
            sql.Parameters.Add("@formulas",SqlDbType.Bit).Value=fields.Contains("logical_formula");
            sql.CommandText += """
                SELECT k.id,p.id,sy.contract_id,p.parent_id,p.out_of_kp,CASE WHEN @names=1 THEN p.name END,CASE WHEN @units=1 THEN p.unit END,p.qty,p.price,
                    CONVERT(int,p.[order]),CASE WHEN @numbers=1 THEN p.num END,al.id,al.qty,
                    CASE WHEN @formulas=1 THEN al.qty_formula END,al.price,al.work_price,ISNULL(p.work_price,0),p.system_id
                FROM (SELECT x.n.value('@id','bigint') AS id FROM @positions.nodes('/ids/i') x(n)) k
                LEFT JOIN dbo.positions p ON p.id=k.id LEFT JOIN dbo.systems sy ON sy.id=p.system_id
                LEFT JOIN dbo.act_lines al ON al.position_id=p.id AND al.act_id=@act;
                """;
        }
        if (lines.Count != 0)
        {
            BindKeys(sql,"@lines",lines.Keys);
            sql.CommandText += """
                SELECT k.id,al.id,al.act_id,sy.contract_id,al.position_id,al.qty,al.qty_formula,al.price,p.system_id,al.work_price
                FROM (SELECT x.n.value('@id','bigint') AS id FROM @lines.nodes('/ids/i') x(n)) k
                LEFT JOIN dbo.act_lines al ON al.id=k.id LEFT JOIN dbo.positions p ON p.id=al.position_id
                LEFT JOIN dbo.systems sy ON sy.id=p.system_id;
                """;
        }
        if (storage.Count != 0)
        {
            sql.CommandText += "SELECT [key],[value] FROM dbo.meta WHERE [key] IN (@ledger,@order,@deductions);";
            var agreement=storage[0].Target.Id;
            sql.Parameters.Add("@ledger",SqlDbType.NVarChar,512).Value=SqlServerKsExplicitGroups.Key(agreement);
            sql.Parameters.Add("@order",SqlDbType.NVarChar,512).Value=SqlServerKsExplicitGroups.OrderKey(agreement);
            sql.Parameters.Add("@deductions",SqlDbType.NVarChar,512).Value=SqlServerKsExplicitGroups.OptionalDeductionsKey(agreement);
        }
        using var registration=SqlReadCancellation.Register(sql,token);
        using var reader=SqlReadCancellation.ExecuteReader(sql,token);
        var witness=new SqlNativeValueWitness();
        if (!reader.Read() || reader.IsDBNull(0) || reader.IsDBNull(1)) return false;
        var objectId=SqlInteger.ReadInt64(reader,0);
        var agreementId=SqlInteger.ReadInt64(reader,1);
        if (!command.DomainScope.TryGetMode(new(SqlWriteEntity.Object,objectId,SqlWriteScopeRole.State),out _) ||
            !command.DomainScope.TryGetMode(new(SqlWriteEntity.Agreement,agreementId,SqlWriteScopeRole.State),out _) ||
            (expectedParent is not null && !witness.Matches(reader,2,expectedParent)) ||
            storage.Any(c=>c.Target.Id!=agreementId) || reader.Read() || !reader.NextResult() || !reader.Read()) return false;
        var exists=!reader.IsDBNull(0);
        var deleting=header.Any(c=>c.Target.Field=="exists" && c.After.MatchesNative(false));
        if (exists && (reader.IsDBNull(1) || SqlInteger.ReadInt64(reader,1)!=contractId) ||
            deleting && (exists || reader.GetBoolean(18)) || !deleting && !exists ||
            createdActId>0 && !creation) return false;
        long? expectedGrossAdjustment=command.Adapter switch
        {
            SqlActSignatureCommand signature=>signature.ReceiptGrossAdjustmentCents,
            SqlActAdjustmentCommand adjustment=>adjustment.ReceiptGrossAdjustmentCents,
            SqlActChargeCommand charge=>charge.ReceiptGrossAdjustmentCents,
            SqlActQuantityCommand quantityCommand=>quantityCommand.ReceiptGrossAdjustmentCents,
            SqlActExtraCommand extraCommand=>extraCommand.ReceiptGrossAdjustmentCents,
            _=>null
        };
        if (expectedGrossAdjustment is long grossAdjustment &&
            !witness.Matches(reader,19,SqlWriteValue.From(grossAdjustment))) return false;
        foreach (var change in header)
        {
            var field=change.Target.Field;
            if (field=="exists")
            {
                if (!change.After.MatchesNative(exists)) return false;
                continue;
            }
            var ordinal=field switch
            {
                "signed"=>2,"number"=>3,"date"=>4,"period_from"=>5,"period_to"=>6,
                "ds_no"=>7,"ds_date"=>8,"ds_extra"=>9,"smr_amount"=>10,"transport_amount"=>11,
                "pnr_amount"=>12,"discount_override"=>13,"manual_total_cents"=>14,
                "discount_percent"=>15,"smr_by_system"=>16,"section_amounts_json"=>17,_=>-1
            };
            if (!exists || ordinal<0 || !witness.Matches(reader,ordinal,change.After)) return false;
        }
        if (reader.Read()) return false;
        if(initialNet is not null && (!reader.NextResult() || !reader.Read() ||
            !witness.Matches(reader,0,SqlWriteValue.From(initialNet)) || reader.Read())) return false;
        if (positions.Count!=0)
        {
            if (!reader.NextResult()) return false;
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                var id=SqlInteger.ReadInt64(reader,0);
                if (!positions.Remove(id,out var changes)) return false;
                var present=!reader.IsDBNull(1);
                var hasLine=!reader.IsDBNull(11);
                if (present && (reader.IsDBNull(2) || SqlInteger.ReadInt64(reader,2)!=contractId)) return false;
                if(present && positionOwners.TryGetValue(id,out var expectedSystem) &&
                    (reader.IsDBNull(17) || SqlInteger.ReadInt64(reader,17)!=expectedSystem)) return false;
                if(ordinaryRates?.TryGetValue(id,out var rates)==true &&
                    (rates.Price is null ? hasLine :
                        !hasLine || !witness.Matches(reader,14,rates.Price) ||
                        !witness.Matches(reader,15,rates.WorkPrice!))) return false;
                foreach(var (change,field) in changes)
                {
                    if (field=="extra_exists")
                    {
                        if(!change.After.MatchesNative(present)) return false;
                        continue;
                    }
                    if (!present) return false;
                    if (field.StartsWith("extra_",StringComparison.Ordinal) &&
                        (!hasLine || !reader.IsDBNull(3) || reader.IsDBNull(4) || !SqlFlag.Read(reader,4))) return false;
                    if (field.StartsWith("logical_",StringComparison.Ordinal) &&
                        (!reader.IsDBNull(3) || reader.IsDBNull(4) || SqlFlag.Read(reader,4))) return false;
                    if (field=="extra_create")
                    {
                        if(!change.After.MatchesNative(receipt.OperationId.ToString("N"))) return false;
                        continue;
                    }
                    if (field=="logical_formula" && !hasLine)
                    {
                        if(!change.After.MatchesNative("")) return false;
                        continue;
                    }
                    // Historical values are optional only when there is no
                    // line or the native rate is equal to the current source.
                    // Preserve the writer's logical NULL convention.
                    if ((field is "logical_historical_price" or "logical_historical_work_price") &&
                        change.After.Value is null)
                    {
                        var historical=field=="logical_historical_price" ? 14 : 15;
                        var source=historical==14 ? 8 : 16;
                        if(hasLine && ordinaryRates?.ContainsKey(id)!=true && (reader.IsDBNull(historical) || reader.IsDBNull(source) ||
                            !SqlWriteValue.From(reader.GetDouble(source)).MatchesNative(reader.GetDouble(historical))))
                            return false;
                        continue;
                    }
                    var ordinal=field switch
                    {
                        "name" or "extra_name"=>5,"unit" or "extra_unit"=>6,"qty" or "extra_qty"=>7,
                        "price" or "extra_price"=>8,"order"=>9,"extra_number"=>10,
                        "logical_qty"=>12,"logical_formula"=>13,"logical_historical_price"=>14,
                        "logical_historical_work_price"=>15,_=>-1
                    };
                    if(ordinal<0 || !witness.Matches(reader,ordinal,change.After) ||
                        field=="extra_qty" && !witness.Matches(reader,12,change.After) ||
                        field=="extra_price" && !witness.Matches(reader,14,change.After)) return false;
                }
            }
            if (positions.Count!=0) return false;
        }
        if (lines.Count!=0)
        {
            if (!reader.NextResult()) return false;
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                var lineId=SqlInteger.ReadInt64(reader,0);
                if(!lines.Remove(lineId,out var changes)) return false;
                var expectedPosition=changes.Any(c=>c.Target.Field=="extra_clone") ? createdPositionId : lineOwners[lineId];
                var present=!reader.IsDBNull(1);
                if(present && (reader.IsDBNull(2) || SqlInteger.ReadInt64(reader,2)!=effectiveAct ||
                    reader.IsDBNull(3) || SqlInteger.ReadInt64(reader,3)!=contractId ||
                    reader.IsDBNull(4) || SqlInteger.ReadInt64(reader,4)!=expectedPosition ||
                    !positionOwners.TryGetValue(expectedPosition,out var systemId) || reader.IsDBNull(8) ||
                    SqlInteger.ReadInt64(reader,8)!=systemId)) return false;
                if(extraRates?.TryGetValue(lineId,out var rates)==true &&
                    (!present || !witness.Matches(reader,7,rates.Price) ||
                        !witness.Matches(reader,9,rates.WorkPrice))) return false;
                foreach(var change in changes)
                {
                    var field=change.Target.Field;
                    if(field is "line_exists" or "extra_exists")
                    {
                        if(!change.After.MatchesNative(present)) return false;
                        continue;
                    }
                    if(!present) return false;
                    if(field=="extra_clone")
                    {
                        if(createdPositionId<=0 || SqlInteger.ReadInt64(reader,4)!=createdPositionId ||
                            !change.After.MatchesNative(receipt.OperationId.ToString("N"))) return false;
                        continue;
                    }
                    var ordinal=field switch { "qty"=>5,"qty_formula"=>6,"price"=>7,
                        "position_id" when command.Adapter is SqlActExtraCommand { IsCloneUndo:true }=>4,_=>-1 };
                    if(ordinal<0 || !witness.Matches(reader,ordinal,change.After)) return false;
                }
            }
            if(lines.Count!=0) return false;
        }
        if (storage.Count!=0)
        {
            if(!reader.NextResult()) return false;
            var values=SqlServerKsContractScope.ReadStorageValues(reader,token);
            var ledgerKey=SqlServerKsExplicitGroups.Key(agreementId);
            var orderKey=SqlServerKsExplicitGroups.OrderKey(agreementId);
            var deductionsKey=SqlServerKsExplicitGroups.OptionalDeductionsKey(agreementId);
            if(values.Keys.Any(k=>k!=ledgerKey && k!=orderKey && k!=deductionsKey)) return false;
            foreach(var change in storage)
            {
                var key=change.Target.Field=="ks3_explicit" ? ledgerKey :
                    change.Target.Field=="ks3_optional_deductions" ? deductionsKey : orderKey;
                if(!change.After.MatchesNative(values.GetValueOrDefault(key))) return false;
            }
        }
        if(reader.NextResult()) return false;
        reader.Close();
        return command.Adapter is not SqlActChargeCommand financialCharge || financialCharge.MatchesFinancialReadback(conn,tx,token);

        void AddPosition(long id,SqlWriteAppliedChange change,string field)
        {
            if(!positions.TryGetValue(id,out var list)) positions.Add(id,list=new());
            list.Add((change,field));
        }
    }

    private static void BindKeys(SqlCommand command,string parameter,IEnumerable<long> keys) =>
        command.Parameters.Add(parameter,SqlDbType.Xml).Value=new XElement("ids",
            keys.Select(id=>new XElement("i",new XAttribute("id",id)))).ToString(SaveOptions.DisableFormatting);

    internal static bool TryLogicalField(string field,out long positionId,out string nativeField)
    {
        positionId=0; nativeField="";
        if(!field.StartsWith("position_",StringComparison.Ordinal)) return false;
        var separator=field.IndexOf('_',9);
        if(separator<0 || !long.TryParse(field.AsSpan(9,separator-9),NumberStyles.None,CultureInfo.InvariantCulture,out positionId) ||
            positionId<=0 || field[9..separator]!=positionId.ToString(CultureInfo.InvariantCulture)) return false;
        var suffix=field[(separator+1)..];
        if(suffix is not ("qty" or "formula" or "historical_price" or "historical_work_price")) return false;
        nativeField="logical_"+suffix;
        return true;
    }
}
