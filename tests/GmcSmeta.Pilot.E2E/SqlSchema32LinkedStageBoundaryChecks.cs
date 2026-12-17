using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class SqlSchema32LinkedStageBoundaryChecks
{
    internal static void Verify(string cs,string nonce,Guid session)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
        var setup=Fixture("""
            INSERT dbo.objects(name,customer,address,folder,note,created_at,customer_full,site_full,
                cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,work_title,
                archived,form,works_start)
                VALUES(N'S1 legal stage boundary',N'',N'',N'',N'',SYSUTCDATETIME(),N'',N'',N'',N'',N'',N'',N'',N'',N'',N'',0,N'',N'');
            DECLARE @obj bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.agreements(object_id,number) VALUES(@obj,N'S1-STAGE-BOUNDARY');
            DECLARE @agreement bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                pnr_amount,transport_note,locked,locked_by,agreement_id,annex_number)
                VALUES(@obj,N'main',N'S1 boundary base',N'',N'S1-STAGE-BOUNDARY',N'14.12.2026',22,0,0,N'',N'',0,
                SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',0,N'',@agreement,N'');
            DECLARE @base bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                pnr_amount,transport_note,locked,locked_by,agreement_id,annex_number,base_contract_id)
                VALUES(@obj,N'dop',N'S1 boundary annex',N'',N'1',N'14.12.2026',22,0,0,N'',N'',1,
                SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',0,N'',@agreement,N'1',@base);
            DECLARE @annex bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.acts(contract_id,number,[date],period_from,period_to,signed,pnr_amount)
                VALUES(@annex,N'1.1','20261214','20261201','20261214',0,20);
            DECLARE @act bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                VALUES(@annex,N'Stage-fence quantity system',0,N'',N'');
            DECLARE @sys bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.positions(system_id,name,qty,price,work_price,[order])
                VALUES(@sys,N'Stage-fence quantity row',10,20,0,0);
            DECLARE @pos bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.act_lines(act_id,position_id,qty,price,work_price) VALUES(@act,@pos,1,20,0);
            SELECT @base,@annex,@act,@pos;
            """, null, 4);
        var (baseId,annex,act,position)=(setup[0],setup[1],setup[2],setup[3]);
        SqlActChargeOriginal Read(bool unstaged)=>
            SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
                SqlActChargeOriginal.Read(conn,tx,annex,act,SqlActChargeField.Pnr,ct,requireUnstaged:unstaged),
                default).GetAwaiter().GetResult();

        var original=Read(true);
        if(original.Identity.BaseContractId!=baseId || original.Identity.Signed)
            throw new InvalidOperationException("Expected a valid independent legal draft.");
        var write=SqlActChargeCommand.CreateOwnedSchema32(nonce,original,Guid.NewGuid(),session,21m);
        var ack=SqlWriteExecutor.Execute(cs,write.Intent,write);
        var undo=write.CreateInverse(session,ack,Guid.NewGuid());
        if(!SqlWriteReceipt.IsConfirmed(session,undo.Intent,SqlWriteExecutor.Execute(cs,undo.Intent,undo)))
            throw new InvalidOperationException("Unstaged control inverse failed.");
        SqlActQuantityCommand Quantity(decimal value)
        {
            var basis=SqlActQuantityCommand.CaptureOwnedSchema32Async(cs,nonce,annex,act,[position])
                .GetAwaiter().GetResult();
            return SqlActQuantityCommand.CreateOwnedSchema32(nonce,basis,Guid.NewGuid(),session,
                new Dictionary<long,decimal> { [position]=value });
        }
        var quantity=Quantity(2m);
        var quantityAck=SqlWriteExecutor.Execute(cs,quantity.Intent,quantity);
        var quantityUndo=quantity.CreateInverse(session,quantityAck,Guid.NewGuid());
        if(!SqlWriteReceipt.IsConfirmed(session,quantityUndo.Intent,SqlWriteExecutor.Execute(cs,quantityUndo.Intent,quantityUndo)))
            throw new InvalidOperationException("Legal linked quantity control did not restore its own value.");
        VerifyOrdinaryRetainedQuantity();
        var preStage=Quantity(3m);
        var stage=Fixture("""
            IF EXISTS (SELECT 1 FROM dbo.contracts WHERE stage_of=@annex OR stage_of=@base)
                THROW 51007,'Unexpected pre-existing stage edge',1;
            INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                pnr_amount,transport_note,locked,locked_by,stage_of,stage_no)
            SELECT object_id,N'kp',N'S1 boundary stage',N'',N'',N'',22,0,0,N'',N'',2,
                SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',0,N'',id,1
            FROM dbo.contracts WHERE id=@annex;
            IF @@ROWCOUNT<>1 THROW 51007,'Stage edge not created',1;
            SELECT CONVERT(bigint,SCOPE_IDENTITY());
            """,cmd=>
            {
                cmd.Parameters.Add("@annex",SqlDbType.BigInt).Value=annex;
                cmd.Parameters.Add("@base",SqlDbType.BigInt).Value=baseId;
            },1)[0];
        try
        {
            var staged=Read(false);
            if(staged.Identity!=original.Identity || !staged.Value.Equals(original.Value))
                throw new InvalidOperationException("Only a stage edge may differ in the staged control.");
            var rejected=SqlWriteExecutor.Execute(cs,preStage.Intent,preStage);
            if(rejected.State!=SqlWriteExecutionState.Rejected || rejected.Receipt is not null ||
                SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,preStage.Intent).State!=SqlWriteExecutionState.ConfirmedFenced)
                throw new InvalidOperationException("Pre-stage quantity intent acquired a receipt after the stage boundary changed.");
            var native=SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
            {
                using var cmd=new SqlCommand("""
                    SELECT al.qty FROM dbo.act_lines al
                    JOIN dbo.acts a ON a.id=al.act_id
                    WHERE a.contract_id=@doc AND al.act_id=@act AND al.position_id=@position;
                    """,conn,tx);
                cmd.Parameters.Add("@doc",SqlDbType.BigInt).Value=annex;
                cmd.Parameters.Add("@act",SqlDbType.BigInt).Value=act;
                cmd.Parameters.Add("@position",SqlDbType.BigInt).Value=position;
                using var reader=cmd.ExecuteReader();
                if(!reader.Read()) throw new InvalidOperationException("Original quantity disappeared.");
                var qty=reader.GetDouble(0);
                if(reader.Read() || reader.NextResult()) throw new InvalidOperationException("Ambiguous native quantity.");
                return qty;
            },default).GetAwaiter().GetResult();
            if(native!=1d) throw new InvalidOperationException("Rejected quantity changed the native act line.");
            var before=ReadDependentAmounts();
            // The legal owner's full graph needs no artificial extra row.
            var graph=SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
                SqlActQuantityCommand.Read(conn,tx,annex,act,[position],ct,fullFormulaScope:true,
                    tryExtraFinancialMetadata:true),default).GetAwaiter().GetResult();
            if(!graph.AllowChildStage || graph.FixedExtras.Count!=0)
                throw new InvalidOperationException("Missing ordinary child-stage graph without extras.");
            var formula=SqlActQuantityCommand.CreateFormulaOwnedSchema32(nonce,graph,Guid.NewGuid(),session,
                [new(position,2m,"=2",false)],Guid.NewGuid());
            var formulaAck=SqlWriteExecutor.Execute(cs,formula.Intent,formula);
            if(!SqlWriteReceipt.IsConfirmed(session,formula.Intent,formulaAck) ||
                !before.ContractMoney.SequenceEqual(ReadDependentAmounts().ContractMoney))
                throw new InvalidOperationException("Child-stage formula changed owner or stage money.");
            var formulaUndo=formula.CreateInverse(session,formulaAck,Guid.NewGuid());
            if(!SqlWriteReceipt.IsConfirmed(session,formulaUndo.Intent,SqlWriteExecutor.Execute(cs,formulaUndo.Intent,formulaUndo)) ||
                ReadDependentAmounts().Act!=before.Act)
                throw new InvalidOperationException("Child-stage formula inverse did not restore act money.");
            const decimal stagedPnr=23.25m;
            var stageWrite=SqlActChargeCommand.CreateOwnedSchema32(nonce,staged,Guid.NewGuid(),session,stagedPnr);
            var stageAck=SqlWriteExecutor.Execute(cs,stageWrite.Intent,stageWrite);
            var field=stageAck.Receipt?.Changes.Single();
            var expected=GmcSmeta.Core.Domain.KsFinancialPolicy.Calculate(before.Act.Materials,before.Act.Smr,
                before.Act.Transport,stagedPnr,before.Act.VatRate,before.Act.VatOnTop,
                before.Act.GrossAdjustmentCents,before.Act.DiscountPercent,before.Act.ManualTotalCents);
            var after=ReadDependentAmounts();
            if(!SqlWriteReceipt.IsConfirmed(session,stageWrite.Intent,stageAck) ||
                field is null || field.Target!=SqlActChargeCommand.Target(staged) ||
                !field.Before.Equals(staged.Value) || !field.After.Equals(SqlWriteValue.From((double)stagedPnr)) ||
                after.Act.Pnr!=stagedPnr || after.Act.Total!=expected.Gross ||
                after.Act.Ks3Net!=expected.Ks3Net || after.Act.Vat!=expected.Vat ||
                !before.ContractMoney.SequenceEqual(after.ContractMoney) ||
                !SqlWriteExecutor.Execute(cs,stageWrite.Intent,stageWrite).AlreadyRecorded)
                throw new InvalidOperationException("Staged linked charge receipt or dependent sums diverged.");
            var stageUndo=stageWrite.CreateInverse(session,stageAck,Guid.NewGuid());
            if(!SqlWriteReceipt.IsConfirmed(session,stageUndo.Intent,SqlWriteExecutor.Execute(cs,stageUndo.Intent,stageUndo)))
                throw new InvalidOperationException("Staged linked own inverse was not confirmed.");
            var restored=ReadDependentAmounts();
            if(restored.Act!=before.Act || !restored.ContractMoney.SequenceEqual(before.ContractMoney))
                throw new InvalidOperationException("Staged linked own inverse did not restore canonical amounts.");
            VerifyStageRead();
            try { _=Read(true); }
            catch(SqlWriteDependencyException) { return; }
            throw new InvalidOperationException("Unstaged admission accepted a linked draft with a child stage.");
        }
        finally
        {
            _=Fixture("""
                DELETE dbo.contracts WHERE id=@stage AND stage_of=@annex AND name=N'S1 boundary stage';
                IF @@ROWCOUNT<>1 THROW 51007,'Unexpected stage cleanup count',1;
                SELECT @stage;
                """,cmd=>
                {
                    cmd.Parameters.Add("@stage",SqlDbType.BigInt).Value=stage;
                    cmd.Parameters.Add("@annex",SqlDbType.BigInt).Value=annex;
                },1);
            var unblocked=Read(true);
            if(unblocked.Identity!=original.Identity || !unblocked.Value.Equals(original.Value))
                throw new InvalidOperationException("Removing only the stage edge did not restore admission.");
        }

        void VerifyOrdinaryRetainedQuantity()
        {
            foreach(var shared in new[]{false,true})
            {
                var ids=Fixture("""
                    DECLARE @sys bigint=(SELECT system_id FROM dbo.positions WHERE id=@pos);
                    INSERT dbo.positions(system_id,name,unit,qty,price,work_price,[order],out_of_kp)
                        VALUES(@sys,N'R03 ordinary retained extra',N'шт',CASE WHEN @shared=1 THEN 5 ELSE 2 END,10,0,1,1);
                    DECLARE @extra bigint=CONVERT(bigint,SCOPE_IDENTITY());
                    INSERT dbo.act_lines(act_id,position_id,qty,price,work_price) VALUES(@act,@extra,2,10,0);
                    DECLARE @line bigint=CONVERT(bigint,SCOPE_IDENTITY()),@peer bigint=0;
                    IF @shared=1
                    BEGIN
                        INSERT dbo.acts(contract_id,number,[date],period_from,period_to,signed)
                            VALUES(@annex,N'R03 retained peer','20261214','20261201','20261214',1);
                        SET @peer=CONVERT(bigint,SCOPE_IDENTITY());
                        INSERT dbo.act_lines(act_id,position_id,qty,price,work_price) VALUES(@peer,@extra,3,11,0);
                    END;
                    INSERT dbo.procurement(position_id,note) VALUES(@extra,N'R03 ordinary retained purchase');
                    SELECT @sys,@extra,@line,@peer,CONVERT(bigint,SCOPE_IDENTITY());
                    """,cmd=>
                    {
                        cmd.Parameters.Add("@pos",SqlDbType.BigInt).Value=position;
                        cmd.Parameters.Add("@act",SqlDbType.BigInt).Value=act;
                        cmd.Parameters.Add("@annex",SqlDbType.BigInt).Value=annex;
                        cmd.Parameters.Add("@shared",SqlDbType.Bit).Value=shared;
                    },5);
                var (system,extra,line,peer,purchase)=(ids[0],ids[1],ids[2],ids[3],ids[4]);
                SqlActExtraCommand.Original Basis(bool proof=true)=>SqlActExtraCommand.CaptureOwnedSchema32Async(
                    cs,nonce,annex,act,system,positiveQuantityTarget:proof?extra:null).GetAwaiter().GetResult();
                SqlActExtraCommand Command(SqlActExtraCommand.Original basis,decimal value,Guid owner,string formula="")=>
                    SqlActExtraCommand.SetQuantity(nonce,basis,extra,value,Guid.NewGuid(),owner,formula);
                SqlWriteExecutionResult Apply(SqlActExtraCommand command)
                {
                    var result=SqlWriteExecutor.Execute(cs,command.Intent,command);
                    if(!SqlWriteReceipt.IsConfirmed(session,command.Intent,result))
                        throw new InvalidOperationException("Ordinary retained extra quantity not confirmed.");
                    return result;
                }
                void Refuse(Action attempt)
                {
                    try { attempt(); }
                    catch(SqlWriteDependencyException) { return; }
                    throw new InvalidOperationException("Unproved retained extra operation was admitted.");
                }
                void PurchaseNote(string note)=>_=Fixture("""
                    UPDATE dbo.procurement SET note=@note WHERE id=@purchase AND position_id=@extra;
                    IF @@ROWCOUNT<>1 THROW 51007,'Unexpected purchase update',1;
                    SELECT @purchase;
                    """,cmd=>
                    {
                        cmd.Parameters.Add("@purchase",SqlDbType.BigInt).Value=purchase;
                        cmd.Parameters.Add("@extra",SqlDbType.BigInt).Value=extra;
                        cmd.Parameters.Add("@note",SqlDbType.NVarChar,-1).Value=note;
                    },1);
                try
                {
                    var before=Basis();
                    if(before.Positions.Single(p=>p.Id==extra) is not {Unsafe:true,RetainOnDelete:true} ||
                        before.ProtectedDeletion is not {Count:1} || before.PeerLines.Count!= (shared?1:0))
                        throw new InvalidOperationException("Missing retained quantity native links or peer.");
                    Refuse(()=>Command(Basis(false),3m,session));
                    Refuse(()=>Command(before with {ProtectedDeletion=null},3m,session));
                    Refuse(()=>Command(before,0m,session));
                    Refuse(()=>SqlActExtraCommand.Delete(nonce,before,extra,Guid.NewGuid(),session));
                    Refuse(()=>SqlActExtraCommand.Edit(nonce,before,extra,"No edit","шт",10m,Guid.NewGuid(),session));
                    var pending=Command(before,3m,session,"=1+2");
                    PurchaseNote("R03 concurrent purchase");
                    var linkConflict=SqlWriteExecutor.Execute(cs,pending.Intent,pending);
                    if(linkConflict.State!=SqlWriteExecutionState.Rejected || linkConflict.Receipt is not null ||
                        Basis().Lines.Single(l=>l.Id==line).Qty!=2d)
                        throw new InvalidOperationException("A newer purchase link was overwritten.");
                    PurchaseNote("R03 ordinary retained purchase");
                    var edit=Command(Basis(),3m,session,"=1+2");
                    var stale=Command(Basis(),4m,Guid.NewGuid());
                    if(!edit.RequiresTerminalEditMove || edit.IsStructural)
                        throw new InvalidOperationException("Positive retained proof lost reversible terminal dispatch.");
                    var retainedAck=Apply(edit);
                    var after=Basis();
                    if(after.Lines.Single(l=>l.Id==line) is not {Qty:3d,Formula:"=1+2",Price:10d} ||
                        after.Positions.Single(p=>p.Id==extra).Qty!=(shared?6d:3d) ||
                        after.ProtectedDeletion!=before.ProtectedDeletion || !after.PeerLines.SequenceEqual(before.PeerLines))
                        throw new InvalidOperationException("Ordinary retained aggregate, formula or peer diverged.");
                    var conflict=SqlWriteExecutor.Execute(cs,stale.Intent,stale);
                    if(conflict.State!=SqlWriteExecutionState.Rejected || conflict.Receipt is not null)
                        throw new InvalidOperationException("Stale retained quantity was accepted.");
                    var retainedUndo=edit.CreateInverse(session,retainedAck,Guid.NewGuid());
                    var retainedUndoAck=Apply(retainedUndo);
                    if(Basis().Digest!=before.Digest)
                        throw new InvalidOperationException("Retained quantity inverse lost exact original.");
                    var retainedRedo=retainedUndo.CreateInverse(session,retainedUndoAck,Guid.NewGuid());
                    var retainedRedoAck=Apply(retainedRedo);
                    if(Basis().Digest!=after.Digest)
                        throw new InvalidOperationException("Retained quantity redo lost exact postimage.");
                    _=Apply(retainedRedo.CreateInverse(session,retainedRedoAck,Guid.NewGuid()));
                    if(Basis().Digest!=before.Digest)
                        throw new InvalidOperationException("Retained quantity redo inverse lost original.");

                    // The linked-formula path uses the same native evidence
                    // and terminal dispatch, rather than the narrow writer.
                    var graph=SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
                        SqlActQuantityCommand.Read(conn,tx,annex,act,[position],ct,fullFormulaScope:true,
                            extraTargets:[extra]),default).GetAwaiter().GetResult();
                    var formula=$"@{position}*3";
                    var graphEdit=SqlActQuantityCommand.CreateFormulaOwnedSchema32(nonce,graph,Guid.NewGuid(),session,
                        [new SqlServerActs.ActQuantityEdit(extra,3m,formula,false)],Guid.NewGuid());
                    if(!graphEdit.RequiresTerminalGraph || graphEdit.IsStructural)
                        throw new InvalidOperationException("Retained linked formula lost terminal graph dispatch.");
                    var graphAck=SqlWriteExecutor.Execute(cs,graphEdit.Intent,graphEdit);
                    if(!SqlWriteReceipt.IsConfirmed(session,graphEdit.Intent,graphAck))
                        throw new InvalidOperationException("Retained linked formula not confirmed.");
                    var graphAfter=Basis();
                    if(graphAfter.Lines.Single(l=>l.Id==line).Formula!=formula ||
                        graphAfter.Lines.Single(l=>l.Id==line).Qty!=3d ||
                        graphAfter.ProtectedDeletion!=before.ProtectedDeletion ||
                        !graphAfter.PeerLines.SequenceEqual(before.PeerLines))
                        throw new InvalidOperationException("Retained linked formula changed protected or peer rows.");
                    var graphUndo=graphEdit.CreateInverse(session,graphAck,Guid.NewGuid());
                    if(!SqlWriteReceipt.IsConfirmed(session,graphUndo.Intent,
                            SqlWriteExecutor.Execute(cs,graphUndo.Intent,graphUndo)) ||
                        Basis().Digest!=before.Digest)
                        throw new InvalidOperationException("Retained linked formula inverse lost original.");
                }
                finally
                {
                    _=Fixture("""
                        DELETE dbo.procurement WHERE id=@purchase AND position_id=@extra;
                        DELETE dbo.act_lines WHERE position_id=@extra AND act_id IN(@act,@peer);
                        DELETE dbo.acts WHERE id=@peer AND @peer<>0;
                        DELETE dbo.positions WHERE id=@extra AND system_id=@sys;
                        IF @@ROWCOUNT<>1 THROW 51007,'Unexpected retained quantity cleanup',1;
                        SELECT @extra;
                        """,cmd=>
                        {
                            cmd.Parameters.Add("@purchase",SqlDbType.BigInt).Value=purchase;
                            cmd.Parameters.Add("@extra",SqlDbType.BigInt).Value=extra;
                            cmd.Parameters.Add("@act",SqlDbType.BigInt).Value=act;
                            cmd.Parameters.Add("@peer",SqlDbType.BigInt).Value=peer;
                            cmd.Parameters.Add("@sys",SqlDbType.BigInt).Value=system;
                        },1);
                }
            }
        }

        void VerifyStageRead()
        {
            SqlServerActs.ActDetails Exact(long doc,long id)=>
                SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
                    SqlServerActs.ReadDetails(conn,id,ct,tx,32,expectedContractId:doc),
                    default).GetAwaiter().GetResult();
            void Reject(long doc,long id)
            {
                try { _=Exact(doc,id); }
                catch(SqlWriteDependencyException) { return; }
                throw new InvalidOperationException("Inexact scoped act read was admitted.");
            }
            if(Exact(annex,act).ContractId!=annex)
                throw new InvalidOperationException("Linked annex act read lost its owner.");
            Reject(stage,act);
            var ids=Fixture("""
                UPDATE dbo.contracts SET agreement_id=(SELECT agreement_id FROM dbo.contracts WHERE id=@annex)
                WHERE id=@stage AND stage_of=@annex;
                INSERT dbo.systems(contract_id,name,[order],heading,source_num,stage_sys_src)
                    SELECT @stage,N'S1 stage read system',0,N'',N'',system_id FROM dbo.positions WHERE id=@pos;
                DECLARE @sys bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,qty,price,work_price,[order],stage_src)
                    VALUES(@sys,N'S1 stage read row',1,20,0,0,@pos);
                DECLARE @row bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.acts(contract_id,number,[date],period_from,period_to,signed)
                    VALUES(@stage,N'S1-stage-read','2026-12-14','2026-12-01','2026-12-14',0);
                DECLARE @act bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.act_lines(act_id,position_id,qty,price,work_price) VALUES(@act,@row,1,20,0);
                SELECT @sys,@row,@act;
                """,cmd=>
                {
                    cmd.Parameters.Add("@stage",SqlDbType.BigInt).Value=stage;
                    cmd.Parameters.Add("@annex",SqlDbType.BigInt).Value=annex;
                    cmd.Parameters.Add("@pos",SqlDbType.BigInt).Value=position;
                },3);
            try
            {
                if(Exact(stage,ids[2]).ContractId!=stage)
                    throw new InvalidOperationException("Stage act read lost its owner.");
                Reject(annex,ids[2]);
                VerifyExtraEditMove(ids[0],ids[1],ids[2]);

                // A stage parent must itself be a full document, not another stage or its remainder.
                void ParentLink(long? parentId,bool rest) => _=Fixture("""
                    UPDATE dbo.contracts SET stage_of=@parent,stage_rest=@rest WHERE id=@annex;
                    SELECT @annex;
                    """,cmd=>
                    {
                        cmd.Parameters.Add("@annex",SqlDbType.BigInt).Value=annex;
                        cmd.Parameters.Add("@parent",SqlDbType.BigInt).Value=(object?)parentId??DBNull.Value;
                        cmd.Parameters.Add("@rest",SqlDbType.Bit).Value=rest;
                    },1);
                try
                {
                    ParentLink(baseId,false);
                    Reject(stage,ids[2]);
                    ParentLink(null,true);
                    Reject(stage,ids[2]);
                }
                finally { ParentLink(null,false); }

                // An unlinked/manual position is valid, but cannot hide a foreign system source.
                _=Fixture("""
                    UPDATE dbo.positions SET stage_src=NULL WHERE id=@row;
                    SELECT @row;
                    """,cmd=>cmd.Parameters.Add("@row",SqlDbType.BigInt).Value=ids[1],1);
                if(Exact(stage,ids[2]).ContractId!=stage)
                    throw new InvalidOperationException("Unlinked stage act row was rejected.");
                try
                {
                    _=Fixture("""
                        UPDATE dbo.systems SET stage_sys_src=id WHERE id=@sys;
                        SELECT @sys;
                        """,cmd=>cmd.Parameters.Add("@sys",SqlDbType.BigInt).Value=ids[0],1);
                    Reject(stage,ids[2]);
                }
                finally
                {
                    _=Fixture("""
                        UPDATE dbo.systems SET stage_sys_src=(SELECT system_id FROM dbo.positions WHERE id=@pos) WHERE id=@sys;
                        UPDATE dbo.positions SET stage_src=@pos WHERE id=@row;
                        SELECT @row;
                        """,cmd=>
                        {
                            cmd.Parameters.Add("@pos",SqlDbType.BigInt).Value=position;
                            cmd.Parameters.Add("@row",SqlDbType.BigInt).Value=ids[1];
                            cmd.Parameters.Add("@sys",SqlDbType.BigInt).Value=ids[0];
                        },1);
                }
                if(Exact(stage,ids[2]).ContractId!=stage)
                    throw new InvalidOperationException("Restored stage read was rejected.");
                _=Fixture("""
                    UPDATE dbo.positions SET stage_src=id WHERE id=@row;
                    SELECT @row;
                    """,cmd=>cmd.Parameters.Add("@row",SqlDbType.BigInt).Value=ids[1],1);
                Reject(stage,ids[2]);
            }
            finally
            {
                _=Fixture("""
                    DELETE dbo.act_lines WHERE act_id=@act;
                    DELETE dbo.acts WHERE id=@act AND contract_id=@stage;
                    DELETE dbo.positions WHERE id=@row AND system_id=@sys;
                    DELETE dbo.systems WHERE id=@sys AND contract_id=@stage;
                    UPDATE dbo.contracts SET agreement_id=NULL WHERE id=@stage AND stage_of=@annex;
                    SELECT @stage;
                    """,cmd=>
                    {
                        cmd.Parameters.Add("@act",SqlDbType.BigInt).Value=ids[2];
                        cmd.Parameters.Add("@row",SqlDbType.BigInt).Value=ids[1];
                        cmd.Parameters.Add("@sys",SqlDbType.BigInt).Value=ids[0];
                        cmd.Parameters.Add("@stage",SqlDbType.BigInt).Value=stage;
                        cmd.Parameters.Add("@annex",SqlDbType.BigInt).Value=annex;
                    },1);
            }
        }

        // The existing stage fixture has an actual copied ordinary row.
        // An independent extra uses the old edit/move DML and must not
        // change that row, its historical act line or contract charges.
        void VerifyExtraEditMove(long stageSystem,long stageRow,long stageAct)
        {
            var ids=Fixture("""
                DECLARE @sys bigint=(SELECT system_id FROM dbo.positions WHERE id=@pos);
                INSERT dbo.positions(system_id,name,unit,qty,price,work_price,[order],out_of_kp)
                    VALUES(@sys,N'S1 boundary extra',N'шт',2,10,0,1,1);
                DECLARE @extra bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.act_lines(act_id,position_id,qty,price,work_price) VALUES(@act,@extra,2,10,0);
                SELECT @sys,@extra,CONVERT(bigint,SCOPE_IDENTITY());
                """,cmd=>
                {
                    cmd.Parameters.Add("@pos",SqlDbType.BigInt).Value=position;
                    cmd.Parameters.Add("@act",SqlDbType.BigInt).Value=act;
                },3);
            var (system,extra,line)=(ids[0],ids[1],ids[2]);
            SqlActExtraCommand.Original Basis()=>SqlActExtraCommand.CaptureOwnedSchema32Async(
                cs,nonce,annex,act,system,protectedEditTarget:extra).GetAwaiter().GetResult();
            SqlActQuantityCommand QuantityCommand(decimal value,string formula="")
            {
                var graph=SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
                    SqlActQuantityCommand.Read(conn,tx,annex,act,[position],ct,fullFormulaScope:true,
                        extraTargets:[extra],tryExtraFinancialMetadata:true),default).GetAwaiter().GetResult();
                if(!graph.AllowChildStage || !graph.FullFormulaScope)
                    throw new InvalidOperationException("Expected the complete existing-extra child-stage graph.");
                return SqlActQuantityCommand.CreateFormulaOwnedSchema32(nonce,graph,Guid.NewGuid(),session,
                    [new SqlServerActs.ActQuantityEdit(extra,value,formula,false)],Guid.NewGuid());
            }
            SqlWriteExecutionResult ApplyQuantity(SqlActQuantityCommand command)
            {
                var result=SqlWriteExecutor.Execute(cs,command.Intent,command);
                if(!SqlWriteReceipt.IsConfirmed(session,command.Intent,result))
                    throw new InvalidOperationException("Child-stage graph quantity was not confirmed.");
                return result;
            }
            // Reuse the owned rollback-only Pilot transaction and terminal graph
            // dispatch. A positive source edit can compute an extra's quantity
            // to zero; known purchase references retain the position at zero.
            void VerifyClear(bool retained,bool source,bool fullRest=false)
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
                using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
                SqlActQuantityCommand.Original Graph()=>SqlActQuantityCommand.Read(conn,tx,annex,act,[position],
                    fullFormulaScope:true,extraTargets:[extra],tryExtraFinancialMetadata:true);
                SqlWriteReceipt ExecuteGraph(SqlActQuantityCommand command)
                {
                    var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
                    if(SqlWritePreparation.Read(conn,tx,prepared.ExecutionScope,prepared.Intent,
                        admitMissing:true,schema32FixtureNonce:nonce).State!=SqlWriteJournalState.NotRecorded ||
                        !command.RequiresTerminalGraph)
                        throw new InvalidOperationException("Expected exact terminal child-stage graph admission.");
                    return command.ApplyAndRecord(conn,tx,command.Intent);
                }
                try
                {
                    var stagePreimage=StageNativeIn(conn,tx);
                    if(source)
                    {
                        var linked=SqlActQuantityCommand.CreateFormulaOwnedSchema32(nonce,Graph(),Guid.NewGuid(),session,
                            [new SqlServerActs.ActQuantityEdit(extra,fullRest?9m:2m,
                                fullRest?$"10-@{position}":$"3-@{position}",false)],Guid.NewGuid());
                        _=ExecuteGraph(linked);
                    }
                    SqlActQuantityCommand clear;
                    if(fullRest)
                    {
                        var graph=Graph();
                        var (totals,_)=GmcSmeta.Core.Domain.Totals.ReadOneWithRules(conn,checked((int)annex),default,tx,32);
                        var acts=SqlServerActs.ActsOfVersion(conn,annex,tx,32);
                        var charges=SqlActChargeOriginal.ReadGroup(conn,tx,annex,act,
                            SqlActQuantityCommand.FullRestFields(graph),requireUnstaged:false,allowExtras:true,
                            allowSpecialForms:true,fullRestGraph:graph);
                        var balance=SqlActQuantityCommand.CaptureFullRest(graph,totals!,acts,charges);
                        clear=SqlActQuantityCommand.CreateFullRestOwnedSchema32(nonce,graph,balance,
                            Guid.NewGuid(),session,Guid.NewGuid());
                    }
                    else clear=SqlActQuantityCommand.CreateFormulaOwnedSchema32(nonce,Graph(),Guid.NewGuid(),session,
                        [new SqlServerActs.ActQuantityEdit(source?position:extra,source?3m:0m,"",false)],Guid.NewGuid());
                    if(!clear.IsStructural)
                        throw new InvalidOperationException("Dependent zero lost structural history barrier.");
                    var receipt=ExecuteGraph(clear);
                    if(!stagePreimage.SequenceEqual(StageNativeIn(conn,tx)) ||
                        fullRest && !clear.Intent.Changes.All(change=>receipt.Changes.Any(actual=>
                            actual.Target==change.Target && actual.After.Equals(change.Desired))))
                        throw new InvalidOperationException("Child-stage full-rest changed stage data or omitted a receipt target.");
                    if(!receipt.Changes.Any(change=>change.Target.Entity==SqlWriteEntity.ActLine &&
                        change.Target.Id==line && change.Target.Field=="line_exists" &&
                        change.After.Equals(SqlWriteValue.From(false))))
                        throw new InvalidOperationException("Child-stage clear omitted the deleted line.");
                    using var read=new SqlCommand("""
                        SELECT (SELECT COUNT_BIG(*) FROM dbo.act_lines WHERE id=@line),
                               (SELECT COUNT_BIG(*) FROM dbo.positions WHERE id=@extra),
                               (SELECT COUNT_BIG(*) FROM dbo.positions WHERE id=@extra AND qty=0),
                               (SELECT COUNT_BIG(*) FROM dbo.procurement WHERE position_id=@extra),
                               (SELECT qty FROM dbo.act_lines WHERE act_id=@act AND position_id=@source);
                        """,conn,tx);
                    read.Parameters.Add("@line",SqlDbType.BigInt).Value=line;
                    read.Parameters.Add("@extra",SqlDbType.BigInt).Value=extra;
                    read.Parameters.Add("@act",SqlDbType.BigInt).Value=act;
                    read.Parameters.Add("@source",SqlDbType.BigInt).Value=position;
                    using var reader=read.ExecuteReader();
                    var expected=retained?1L:0L;
                    if(!reader.Read() || SqlInteger.ReadInt64(reader,0)!=0L ||
                        SqlInteger.ReadInt64(reader,1)!=expected || SqlInteger.ReadInt64(reader,2)!=expected ||
                        SqlInteger.ReadInt64(reader,3)!=expected || reader.GetDouble(4)!=(fullRest?10d:source?3d:1d) ||
                        reader.Read() || reader.NextResult())
                        throw new InvalidOperationException("Child-stage clear diverged from native cascade.");
                }
                finally { tx.Rollback(); }
            }
            void Refuse(Action attempt)
            {
                try { attempt(); }
                catch(SqlWriteDependencyException) { return; }
                throw new InvalidOperationException("Unsupported extra stage route was admitted.");
            }
            SqlWriteExecutionResult Apply(SqlActExtraCommand command)
            {
                var ack=SqlWriteExecutor.Execute(cs,command.Intent,command);
                if(!SqlWriteReceipt.IsConfirmed(session,command.Intent,ack))
                    throw new InvalidOperationException("Legal staged extra operation was not confirmed.");
                return ack;
            }
            SqlWriteValue[] StageNative()=>SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
                (conn,tx,ct)=>StageNativeIn(conn,tx),default).GetAwaiter().GetResult();
            SqlWriteValue[] StageNativeIn(SqlConnection conn,SqlTransaction tx)
            {
                using var cmd=new SqlCommand("""
                    SELECT p.stage_src,p.qty,p.price,p.[order],l.qty,l.price,l.qty_formula,l.work_price,
                        a.smr_amount,a.transport_amount,a.pnr_amount,c.smr_amount,c.transport_amount,c.pnr_amount
                    FROM dbo.positions p JOIN dbo.act_lines l ON l.position_id=p.id
                    JOIN dbo.acts a ON a.id=l.act_id JOIN dbo.contracts c ON c.id=a.contract_id
                    WHERE p.id=@row AND l.act_id=@act;
                    """,conn,tx);
                cmd.Parameters.Add("@row",SqlDbType.BigInt).Value=stageRow;
                cmd.Parameters.Add("@act",SqlDbType.BigInt).Value=stageAct;
                using var reader=cmd.ExecuteReader();
                if(!reader.Read()) throw new InvalidOperationException("Stage line disappeared.");
                var result=Enumerable.Range(0,reader.FieldCount)
                    .Select(i=>SqlWriteValue.From(reader.IsDBNull(i)?null:reader.GetValue(i))).ToArray();
                if(reader.Read() || reader.NextResult()) throw new InvalidOperationException("Ambiguous stage line.");
                return result;
            }
            try
            {
                var basis=Basis();
                var stageBefore=StageNative();
                var moneyBefore=ReadDependentAmounts();
                Refuse(()=>SqlActExtraCommand.CaptureOwnedSchema32Async(cs,nonce,annex,act,system)
                    .GetAwaiter().GetResult());
                Refuse(()=>SqlActExtraCommand.CaptureOwnedSchema32Async(cs,nonce,stage,stageAct,stageSystem,
                    protectedEditTarget:stageRow).GetAwaiter().GetResult());
                Refuse(()=>SqlActExtraCommand.Add(nonce,basis,"No add","шт",1m,1m,Guid.NewGuid(),session));
                Refuse(()=>SqlActExtraCommand.Delete(nonce,basis,extra,Guid.NewGuid(),session));
                Refuse(()=>SqlActExtraCommand.SetQuantity(nonce,basis,extra,3m,Guid.NewGuid(),session));
                var edit=SqlActExtraCommand.Edit(nonce,basis,extra,"S1 boundary edited","шт",12.5m,Guid.NewGuid(),session);
                var stale=SqlActExtraCommand.Edit(nonce,basis,extra,"S1 boundary stale","шт",99m,Guid.NewGuid(),Guid.NewGuid());
                var ack=Apply(edit);
                var edited=Basis();
                var moneyAfter=ReadDependentAmounts();
                var expected=GmcSmeta.Core.Domain.KsFinancialPolicy.Calculate(moneyBefore.Act.Materials+5m,
                    moneyBefore.Act.Smr,moneyBefore.Act.Transport,moneyBefore.Act.Pnr,moneyBefore.Act.VatRate,
                    moneyBefore.Act.VatOnTop,moneyBefore.Act.GrossAdjustmentCents,moneyBefore.Act.DiscountPercent,
                    moneyBefore.Act.ManualTotalCents);
                if(edited.Lines.Single(l=>l.Id==line).Price!=12.5d ||
                    edited.Positions.Single(p=>p.Id==extra).Name!="S1 boundary edited" ||
                    moneyAfter.Act.Total!=expected.Gross || moneyAfter.Act.Ks3Net!=expected.Ks3Net ||
                    moneyAfter.Act.Vat!=expected.Vat || !moneyBefore.ContractMoney.SequenceEqual(moneyAfter.ContractMoney) ||
                    !stageBefore.SequenceEqual(StageNative()) || !SqlWriteExecutor.Execute(cs,edit.Intent,edit).AlreadyRecorded)
                    throw new InvalidOperationException("Extra edit changed a stage copy or diverged from canonical amounts.");
                var staleAck=SqlWriteExecutor.Execute(cs,stale.Intent,stale);
                if(staleAck.State!=SqlWriteExecutionState.Rejected || staleAck.Receipt is not null)
                    throw new InvalidOperationException("Stale staged extra edit was accepted.");
                var move=SqlActExtraCommand.Move(nonce,edited,extra,-1,null,false,Guid.NewGuid(),session);
                var moveAck=Apply(move);
                if(Basis().Positions.Single(p=>p.Id==extra).Order!=0 ||
                    !stageBefore.SequenceEqual(StageNative()) || ReadDependentAmounts().Act!=moneyAfter.Act)
                    throw new InvalidOperationException("Extra move altered the stage or act money.");
                _=Apply(move.CreateInverse(session,moveAck,Guid.NewGuid()));
                if(Basis().Digest!=edited.Digest) throw new InvalidOperationException("Extra move inverse diverged.");
                var inverse=edit.CreateInverse(session,ack,Guid.NewGuid());
                var inverseAck=Apply(inverse);
                if(Basis().Digest!=basis.Digest || ReadDependentAmounts().Act!=moneyBefore.Act ||
                    !stageBefore.SequenceEqual(StageNative()))
                    throw new InvalidOperationException("Extra edit inverse diverged.");
                var redo=inverse.CreateInverse(session,inverseAck,Guid.NewGuid());
                var redoAck=Apply(redo);
                if(Basis().Digest!=edited.Digest) throw new InvalidOperationException("Extra edit redo diverged.");
                _=Apply(redo.CreateInverse(session,redoAck,Guid.NewGuid()));
                if(Basis().Digest!=basis.Digest || !stageBefore.SequenceEqual(StageNative()))
                    throw new InvalidOperationException("Extra redo inverse diverged.");

                // Same independent extra, with the real stage row still
                // attached to the ordinary source. Quantity uses the full
                // planner, terminal receipt and only the confirmed own inverse.
                foreach(var formula in new[]{"",$"@{position}*3"})
                {
                    var editQty=QuantityCommand(3m,formula);
                    var staleQty=QuantityCommand(4m);
                    var qtyAck=ApplyQuantity(editQty);
                    var changed=Basis();
                    var qtyMoney=ReadDependentAmounts();
                    if(changed.Lines.Single(l=>l.Id==line).Qty!=3d ||
                        changed.Lines.Single(l=>l.Id==line).Formula!=formula ||
                        changed.Positions.Single(p=>p.Id==extra).Qty!=3d ||
                        qtyMoney.Act.Materials!=moneyBefore.Act.Materials+10m ||
                        !qtyMoney.ContractMoney.SequenceEqual(moneyBefore.ContractMoney) ||
                        !stageBefore.SequenceEqual(StageNative()))
                        throw new InvalidOperationException("Child-stage extra quantity changed unrelated native values.");
                    var qtyConflict=SqlWriteExecutor.Execute(cs,staleQty.Intent,staleQty);
                    if(qtyConflict.State!=SqlWriteExecutionState.Rejected || qtyConflict.Receipt is not null)
                        throw new InvalidOperationException("Stale child-stage extra quantity was accepted.");
                    var qtyInverse=editQty.CreateInverse(session,qtyAck,Guid.NewGuid());
                    var inverseQtyAck=ApplyQuantity(qtyInverse);
                    if(Basis().Digest!=basis.Digest || ReadDependentAmounts().Act!=moneyBefore.Act ||
                        !stageBefore.SequenceEqual(StageNative()))
                        throw new InvalidOperationException("Child-stage extra quantity inverse diverged.");
                    var qtyRedo=qtyInverse.CreateInverse(session,inverseQtyAck,Guid.NewGuid());
                    var qtyRedoAck=ApplyQuantity(qtyRedo);
                    if(Basis().Digest!=changed.Digest)
                        throw new InvalidOperationException("Child-stage extra quantity redo diverged.");
                    _=ApplyQuantity(qtyRedo.CreateInverse(session,qtyRedoAck,Guid.NewGuid()));
                    if(Basis().Digest!=basis.Digest || !stageBefore.SequenceEqual(StageNative()))
                        throw new InvalidOperationException("Child-stage extra quantity redo inverse diverged.");
                }
                VerifyClear(retained:false,source:false);
                VerifyClear(retained:false,source:true);
                VerifyClear(retained:false,source:true,fullRest:true);
                if(Basis().Digest!=basis.Digest || !stageBefore.SequenceEqual(StageNative()))
                    throw new InvalidOperationException("Child-stage clear rehearsal escaped rollback.");

                // A retained purchase is not a stage allocation. Reuse the
                // exact native witness and require its survival through undo.
                var purchase=Fixture("""
                    INSERT dbo.procurement(position_id,note) VALUES(@extra,N'R03 retained purchase');
                    SELECT CONVERT(bigint,SCOPE_IDENTITY());
                    """,cmd=>cmd.Parameters.Add("@extra",SqlDbType.BigInt).Value=extra,1)[0];
                try
                {
                    var retained=Basis();
                    if(retained.Positions.Single(p=>p.Id==extra) is not {Unsafe:true,RetainOnDelete:true} ||
                        retained.ProtectedDeletion is not {Count:1})
                        throw new InvalidOperationException("Missing exact retained purchase evidence.");
                    var retainedQty=QuantityCommand(3m);
                    var retainedStale=QuantityCommand(4m);
                    var retainedAck=ApplyQuantity(retainedQty);
                    var retainedAfter=Basis();
                    if(retainedAfter.Lines.Single(l=>l.Id==line).Qty!=3d ||
                        retainedAfter.Positions.Single(p=>p.Id==extra).Qty!=3d ||
                        retainedAfter.ProtectedDeletion!=retained.ProtectedDeletion ||
                        !stageBefore.SequenceEqual(StageNative()))
                        throw new InvalidOperationException("Retained purchase or stage changed during quantity edit.");
                    var retainedConflict=SqlWriteExecutor.Execute(cs,retainedStale.Intent,retainedStale);
                    if(retainedConflict.State!=SqlWriteExecutionState.Rejected || retainedConflict.Receipt is not null)
                        throw new InvalidOperationException("Stale retained extra quantity was accepted.");
                    var retainedInverse=retainedQty.CreateInverse(session,retainedAck,Guid.NewGuid());
                    var retainedInverseAck=ApplyQuantity(retainedInverse);
                    if(Basis().Digest!=retained.Digest || !stageBefore.SequenceEqual(StageNative()))
                        throw new InvalidOperationException("Retained purchase quantity inverse diverged.");
                    var retainedRedo=retainedInverse.CreateInverse(session,retainedInverseAck,Guid.NewGuid());
                    var retainedRedoAck=ApplyQuantity(retainedRedo);
                    if(Basis().Digest!=retainedAfter.Digest)
                        throw new InvalidOperationException("Retained purchase quantity redo diverged.");
                    _=ApplyQuantity(retainedRedo.CreateInverse(session,retainedRedoAck,Guid.NewGuid()));
                    if(Basis().Digest!=retained.Digest)
                        throw new InvalidOperationException("Retained purchase quantity redo inverse diverged.");
                    VerifyClear(retained:true,source:false);
                    VerifyClear(retained:true,source:true);
                    VerifyClear(retained:true,source:true,fullRest:true);
                    if(Basis().Digest!=retained.Digest || !stageBefore.SequenceEqual(StageNative()))
                        throw new InvalidOperationException("Retained child-stage clear rehearsal escaped rollback.");
                    // A true stage reference remains unsafe even with a purchase.
                    try
                    {
                        SetStageSource(extra);
                        Refuse(()=>QuantityCommand(3m));
                        Refuse(()=>QuantityCommand(0m));
                    }
                    finally { SetStageSource(position); }
                }
                finally
                {
                    _=Fixture("""
                        DELETE dbo.procurement WHERE id=@purchase AND position_id=@extra;
                        IF @@ROWCOUNT<>1 THROW 51007,'Unexpected retained purchase cleanup',1;
                        SELECT @purchase;
                        """,cmd=>
                        {
                            cmd.Parameters.Add("@purchase",SqlDbType.BigInt).Value=purchase;
                            cmd.Parameters.Add("@extra",SqlDbType.BigInt).Value=extra;
                        },1);
                }
                if(Basis().Digest!=basis.Digest || !stageBefore.SequenceEqual(StageNative()))
                    throw new InvalidOperationException("Retained purchase fixture changed original extra or stage.");

                // A new physical reference changes the exact original.
                var pending=SqlActExtraCommand.Edit(nonce,Basis(),extra,"Blocked source","шт",15m,Guid.NewGuid(),session);
                var pendingQty=QuantityCommand(3m);
                try
                {
                    SetStageSource(extra);
                    var conflict=SqlWriteExecutor.Execute(cs,pending.Intent,pending);
                    if(conflict.State!=SqlWriteExecutionState.Rejected || conflict.Receipt is not null)
                        throw new InvalidOperationException("New stage reference did not reject pending extra.");
                    Refuse(()=>SqlActExtraCommand.Edit(nonce,Basis(),extra,"Blocked source","шт",15m,Guid.NewGuid(),session));
                    var qtyConflict=SqlWriteExecutor.Execute(cs,pendingQty.Intent,pendingQty);
                    if(qtyConflict.State!=SqlWriteExecutionState.Rejected || qtyConflict.Receipt is not null)
                        throw new InvalidOperationException("New stage reference did not reject pending extra quantity.");
                    Refuse(()=>QuantityCommand(3m));
                }
                finally { SetStageSource(position); }
                if(Basis().Digest!=basis.Digest || !stageBefore.SequenceEqual(StageNative()))
                    throw new InvalidOperationException("Rejected stage dependency changed native originals.");
            }
            finally
            {
                _=Fixture("""
                    DELETE dbo.act_lines WHERE id=@line AND act_id=@act AND position_id=@extra;
                    IF @@ROWCOUNT<>1 THROW 51007,'Unexpected extra line cleanup',1;
                    DELETE dbo.positions WHERE id=@extra AND system_id=@sys;
                    IF @@ROWCOUNT<>1 THROW 51007,'Unexpected extra cleanup',1;
                    SELECT @extra;
                    """,cmd=>
                    {
                        cmd.Parameters.Add("@line",SqlDbType.BigInt).Value=line;
                        cmd.Parameters.Add("@act",SqlDbType.BigInt).Value=act;
                        cmd.Parameters.Add("@extra",SqlDbType.BigInt).Value=extra;
                        cmd.Parameters.Add("@sys",SqlDbType.BigInt).Value=system;
                    },1);
            }
            void SetStageSource(long source)=>_=Fixture("""
                UPDATE dbo.positions SET stage_src=@source WHERE id=@row AND system_id=@sys;
                IF @@ROWCOUNT<>1 THROW 51007,'Unexpected stage source update',1;
                SELECT @row;
                """,cmd=>
                {
                    cmd.Parameters.Add("@source",SqlDbType.BigInt).Value=source;
                    cmd.Parameters.Add("@row",SqlDbType.BigInt).Value=stageRow;
                    cmd.Parameters.Add("@sys",SqlDbType.BigInt).Value=stageSystem;
                },1);
        }

        (SqlServerActs.ActInfo Act,SqlWriteValue[] ContractMoney) ReadDependentAmounts()=>
            SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
            {
                var current=SqlServerActs.ActsOfVersion(conn,checked((int)annex),tx,32,ct).Single(a=>a.Id==act);
                using var query=new SqlCommand("""
                    SELECT id,smr_amount,transport_amount,pnr_amount
                    FROM dbo.contracts WHERE id IN (@base,@annex,@stage) ORDER BY id;
                    """,conn,tx);
                query.Parameters.Add("@base",SqlDbType.BigInt).Value=baseId;
                query.Parameters.Add("@annex",SqlDbType.BigInt).Value=annex;
                query.Parameters.Add("@stage",SqlDbType.BigInt).Value=stage;
                using var reader=query.ExecuteReader();
                var money=new List<SqlWriteValue>(12);
                while(reader.Read())
                    for(var index=0;index<4;index++)
                        money.Add(SqlWriteValue.From(reader.IsDBNull(index)?null:reader.GetValue(index)));
                if(money.Count!=12 || reader.NextResult()) throw new InvalidOperationException("Missing linked or stage amounts.");
                return (current,money.ToArray());
            },default).GetAwaiter().GetResult();

        long[] Fixture(string sql,Action<SqlCommand>? bind,int columns)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var cmd=new SqlCommand(sql,conn,tx);
            bind?.Invoke(cmd);
            long[] values;
            using(var reader=cmd.ExecuteReader())
            {
                if(!reader.Read() || reader.FieldCount!=columns) throw new InvalidOperationException("Missing legal fixture.");
                values=Enumerable.Range(0,columns).Select(i=>SqlInteger.ReadInt64(reader,i)).ToArray();
                if(reader.Read() || reader.NextResult()) throw new InvalidOperationException("Ambiguous legal fixture.");
            }
            tx.Commit();
            return values;
        }
    }
}
