using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static partial class SqlSchema32StructuralChecks
{
    // Prepared for the separately scheduled owned-Pilot acceptance. Every
    // altered fixture, successful DML and trigger fault is rolled back.
    private static void RunGroupArticleCoverage(string cs,string nonce,Guid epoch,Guid session,long full,long stage,
        Action<SqlConnection,SqlTransaction,string,long> drift,Action<bool,string> check,Action<string> pass)
    {
        foreach(var kind in new[]{"kp","main","dop"})
        foreach(var form in new[]{"","dns","r4"})
        foreach(var mode in new[]{"sum","percent","pos","systems"})
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            drift(conn,tx,SqlStageTargetCommand.FixtureKind,full);
            using var seed=new SqlCommand("""
                DECLARE @object bigint=(SELECT object_id FROM dbo.contracts WHERE id=@full);
                INSERT dbo.agreements(object_id,number) VALUES(@object,N'R09-article');
                DECLARE @agreement bigint=CONVERT(bigint,SCOPE_IDENTITY()),@base bigint=NULL;
                IF @kind=N'dop' BEGIN
                    INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                        source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                        pnr_amount,transport_note,locked,locked_by,agreement_id,annex_number)
                    SELECT object_id,N'main',N'R09 base',N'',N'R09-base',N'',22,0,0,N'',N'',0,
                        SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',0,N'',@agreement,N'' FROM dbo.contracts WHERE id=@full;
                    SET @base=CONVERT(bigint,SCOPE_IDENTITY());
                END;
                UPDATE dbo.contracts SET agreement_id=@agreement,company_id=NULL,locked=0,stage_sum=NULL,
                    smr_mode=N'sum',smr_amount=10,transport_amount=2,pnr_amount=1,form=@form
                    WHERE id=@full OR stage_of=@full;
                UPDATE dbo.contracts SET kind=@kind,number=CASE WHEN @kind=N'kp' THEN N'' ELSE N'R09-article' END,
                    base_contract_id=@base,annex_number=CASE WHEN @kind=N'dop' THEN N'1' ELSE N'' END WHERE id=@full;
                DELETE dbo.agreement_migration_links WHERE document_id=@full OR document_id IN
                    (SELECT id FROM dbo.contracts WHERE stage_of=@full);
                IF DATALENGTH(@form)>0 AND NOT EXISTS(SELECT 1 FROM dbo.tags WHERE [key]=@form)
                    INSERT dbo.tags([key],name,rules,note) VALUES(@form,@form,N'{}',N'');
                INSERT dbo.acts(contract_id,number,signed,smr_amount,transport_amount,pnr_amount,note)
                    VALUES(@full,N'R09-peer',1,12,NULL,0,REPLICATE(CONVERT(nvarchar(max),N'n'),40000));
                DECLARE @act bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.act_lines(act_id,position_id,qty,qty_formula,price,work_price)
                    SELECT TOP(1) @act,p.id,1,N'=1',2,3 FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
                    WHERE s.contract_id=@full AND p.parent_id IS NULL ORDER BY p.id;
                SELECT @agreement,@act;
                """,conn,tx);
            seed.Parameters.Add("@full",SqlDbType.BigInt).Value=full;
            seed.Parameters.Add("@kind",SqlDbType.NVarChar,8).Value=kind;
            seed.Parameters.Add("@form",SqlDbType.NVarChar,32).Value=form;
            long agreement,act;
            using(var reader=seed.ExecuteReader())
            {
                check(reader.Read(),"Missing group article fixture.");
                agreement=SqlInteger.ReadInt64(reader,0); act=SqlInteger.ReadInt64(reader,1);
            }
            if (mode == "systems") RunSmrCoverage(conn, tx, nonce, session, full, stage, act, check);
            var parentBasis=SqlStageTargetCommand.ReadParentArticleOriginal(conn,tx,full,SqlTotalsArticle.TransportAmount,default);
            var parent=SqlStageTargetCommand.CreateParentArticleOwnedSchema32(nonce,parentBasis,parentBasis.Articles,
                SqlTotalsArticle.TransportAmount,31.25m,Guid.NewGuid(),session);
            void Prepare(SqlStageTargetCommand command)
            {
                var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
                check(SqlWritePreparation.Read(conn,tx,prepared.ExecutionScope,prepared.Intent,
                    admitMissing:true,schema32FixtureNonce:nonce).State==SqlWriteJournalState.NotRecorded,
                    "Group article fixture requires a fresh intent.");
            }
            Prepare(parent);
            var parentReceipt=parent.ApplyAndRecord(conn,tx,parent.Intent);
            check(parentReceipt.Changes.Count==parent.Intent.Changes.Count,"Missing exact parent shares.");
            using(var independent=new SqlCommand("""
                UPDATE dbo.contracts SET stage_sum=123 WHERE id=(SELECT MIN(id) FROM dbo.contracts
                    WHERE stage_of=@full AND id<>@stage AND stage_rest=0);
                UPDATE dbo.contracts SET smr_mode=@mode,smr_percent=20 WHERE id=@stage;
                """,conn,tx))
            {
                independent.Parameters.Add("@full",SqlDbType.BigInt).Value=full;
                independent.Parameters.Add("@stage",SqlDbType.BigInt).Value=stage;
                independent.Parameters.Add("@mode",SqlDbType.NVarChar,16).Value=mode;
                independent.ExecuteNonQuery();
            }
            var money=SqlServerStages.ReadParentMoney(conn,tx,full)!.Value;
            SqlServerStages.WriteParentMoney(conn,tx,full,money.Smr,money.Transport);
            SqlStageTargetCommand StageArticle()
            {
                var group=SqlStageTargetCommand.Read(conn,tx,full,stage,includeMoney:true,financialArticles:true);
                var displayed=SqlTotalsArticleOriginal.Read(conn,tx,stage,schema32Fixture:true,stageGroup:true);
                return SqlStageTargetCommand.CreateDirectArticleOwnedSchema32(nonce,group,displayed,
                    mode=="percent" ? SqlTotalsArticle.SmrPercent : SqlTotalsArticle.TransportAmount,
                    7.123456m,Guid.NewGuid(),session);
            }
            var article=StageArticle(); Prepare(article);
            var receipt=article.ApplyAndRecord(conn,tx,article.Intent);
            var observed=article.ReadReceiptValues(conn,tx,default);
            check(receipt.Changes.All(c=>observed[c.Target].Equals(c.After)),"Legal stage receipt lost native values.");
            var fault=StageArticle(); Prepare(fault);
            // Same-value/no-op is also journaled by the group route; a final
            // journal trigger must not corrupt historical peer operands.
            using var trigger=new SqlCommand($$"""
                CREATE TRIGGER dbo.qa_s01_r09_group_journal ON dbo.gmc_write_operations AFTER INSERT AS
                BEGIN SET NOCOUNT ON;
                    IF EXISTS(SELECT 1 FROM inserted WHERE operation_id='{{fault.Intent.OperationId:D}}')
                        UPDATE dbo.acts SET note=note+N' ' WHERE id={{act}};
                END;
                """,conn,tx);
            trigger.ExecuteNonQuery();
            var denied=false;
            try { _=fault.ApplyAndRecord(conn,tx,fault.Intent); }
            catch(SqlWriteDependencyException) { denied=true; }
            check(denied,"Group article accepted peer act mutation after the journal.");
            tx.Rollback();
        }
        pass("s1_schema32_group_articles_legal_forms_calculated_modes_and_post_journal_peer_rollback");
    }
}
