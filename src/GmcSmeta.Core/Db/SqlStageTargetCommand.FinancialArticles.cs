using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlStageTargetCommand
{
    // Article editing has broader legacy ownership than the stage lifecycle
    // dialog. Reuse the direct-article owner, leaving rename/target policy intact.
    internal sealed record ArticleOwnerPair(SqlSectionIdentity Stage, SqlSectionIdentity Parent);

    private static (SqlStageRenameCommand.Original Identity, ArticleOwnerPair Owners) ReadArticleIdentity(
        SqlConnection conn, SqlTransaction tx, long fullId, long stageId, CancellationToken token)
    {
        var stage = SqlTotalsArticleOriginal.Read(conn, tx, stageId, token,
            schema32Fixture: true, stageGroup: true);
        var parent = SqlTotalsArticleOriginal.Read(conn, tx, fullId, token,
            schema32Fixture: true, stageGroup: true);
        if (stage.LegalOwner is not { StageOf: not null } child || parent.LegalOwner is not { StageOf: null } root ||
            child.StageOf != fullId || child.ObjectId != root.ObjectId || child.ProtocolEpoch != root.ProtocolEpoch ||
            child.AgreementId != root.AgreementId || child.CompanyId != root.CompanyId ||
            child.ParentKind != root.Kind || child.ParentBaseId != root.BaseContractId || child.Locked || root.Locked ||
            stage.StageHasTarget)
            throw new SqlWriteDependencyException("Изменилась принадлежность или подпись финансового этапа.");
        using var cmd = new SqlCommand("SELECT f.name,s.name FROM dbo.contracts f JOIN dbo.contracts s " +
            "ON s.stage_of=f.id WHERE f.id=@full AND s.id=@stage;", conn, tx);
        cmd.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
        cmd.Parameters.Add("@stage", SqlDbType.BigInt).Value = stageId;
        using var cancel = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        if (!reader.Read() || reader.IsDBNull(0) || reader.IsDBNull(1))
            throw new SqlWriteDependencyException("Нет исходного владельца финансового этапа.");
        var identity = new SqlStageRenameCommand.Original(root.ProtocolEpoch, root.ObjectId, fullId, stageId,
            reader.GetString(0), reader.GetString(1), root.AgreementId, root.AgreementVersion, root.CompanyId);
        if (reader.Read() || reader.NextResult()) throw new InvalidDataException("Неоднозначный владелец этапа.");
        return (identity, new(child, root));
    }

    private static Original WithArticleOwners(Original result, ArticleOwnerPair? owners) => owners is null ? result :
        result with { ArticleOwners = owners, Digest = SqlActSignatureCommand.Digest(new { result.Digest, owners }) };

    // A child or parent UPDATE (and the final journal INSERT) can fire a trigger
    // after the scalar article writer's own proof. Witness existing KS data once
    // around the entire group, not against an obsolete UI snapshot. Hash native
    // rows with the same streaming codec as lifecycle/charge preservation.
    internal static string ReadArticleFinancialWitness(SqlConnection conn, SqlTransaction tx, long fullId,
        SqlSectionIdentity owner, IReadOnlyList<SqlWriteChange> changes, CancellationToken token = default,
        bool preserveDirectTransportPeers=false,SqlLinkedFinancialGraph.Snapshot? saleGraph=null,
        IDictionary<long,(SqlWriteValue Smr,SqlWriteValue Transport)>? saleCharges=null,
        IReadOnlyList<SqlWriteChange>? replacementActChanges=null,bool retainDirectDopStages=false)
    {
        var writing = tx.IsolationLevel == IsolationLevel.ReadCommitted;
        var hint = writing ? " WITH (HOLDLOCK)" : "";
        // The compound stage writer already proves its full client money
        // group. A direct legal transport has no such projection; include
        // every other raw client field, form and tag, masking only its own sale.
        // A sale workbook's full graph already proves the exact postimage
        // of every graph-owned price and stage money value. Preserve ALL
        // other native legal/header/line fields, including foreign peers.
        var sale=saleGraph is not null;
        var replacement=replacementActChanges is {Count:>0};
        if(replacement && (sale || replacementActChanges!.Any(c=>!SqlEstimateIdentityCommand.IsReplacementActEffect(c))))
            throw new SqlWriteDependencyException("Недопустимый финансовый свидетель замены.");
        var saleInput=sale || replacement ? """
            DECLARE @saleLines TABLE(id bigint PRIMARY KEY);
            DECLARE @saleOwners TABLE(id bigint PRIMARY KEY);
            INSERT @saleLines SELECT n.value('(@id)[1]','bigint') FROM @saleLineIds.nodes('/ids/i') AS x(n);
            IF @@ROWCOUNT<>@saleLineCount THROW 51007,'Incomplete sale line witness',1;
            INSERT @saleOwners SELECT n.value('(@id)[1]','bigint') FROM @saleOwnerIds.nodes('/ids/i') AS x(n);
            IF @@ROWCOUNT<>@saleOwnerCount THROW 51007,'Incomplete sale owner witness',1;
            """ : "";
        if(replacement) saleInput+="""

            DECLARE @replacementSmrActs TABLE(id bigint PRIMARY KEY);
            INSERT @replacementSmrActs SELECT n.value('(@id)[1]','bigint') FROM @replacementSmrIds.nodes('/ids/i') AS x(n);
            IF @@ROWCOUNT<>@replacementSmrCount THROW 51007,'Incomplete replacement SMR witness',1;
            """;
        // Only exact own unsigned act header effects belong to the replacement
        // receipt; every other native charge and signed header remains hashed.
        var actSmr=replacement ? "CASE WHEN a.contract_id=@full AND a.signed=0 AND EXISTS(SELECT 1 FROM @replacementSmrActs x WHERE x.id=a.id) THEN NULL ELSE a.smr_amount END" : "a.smr_amount";
        var linePrice=sale || replacement ? "CASE WHEN EXISTS(SELECT 1 FROM @saleLines x WHERE x.id=l.id) THEN NULL ELSE l.price END" : "l.price";
        var directClientFields=sale ? """
            ,c.smr_mode,c.smr_percent,
            CASE WHEN EXISTS(SELECT 1 FROM @saleOwners x WHERE x.id=c.id) THEN NULL ELSE c.smr_amount END,
            CASE WHEN EXISTS(SELECT 1 FROM @saleOwners x WHERE x.id=c.id) THEN NULL ELSE c.transport_amount END,
            CASE WHEN EXISTS(SELECT 1 FROM @saleOwners x WHERE x.id=c.id) THEN NULL ELSE c.pnr_amount END,
            c.form,c.vat_rate,c.locked,c.kind,c.base_contract_id,c.stage_of,c.agreement_id
            """ : preserveDirectTransportPeers ? """
            ,c.smr_mode,c.smr_percent,c.smr_amount,
            CASE WHEN c.id=@transportAmount THEN NULL ELSE c.transport_amount END,
            c.pnr_amount,c.form,c.vat_rate,c.locked,c.kind,c.base_contract_id,c.stage_of,c.agreement_id
            """ : "";
        var directTags=preserveDirectTransportPeers || sale ? $$"""
            SELECT t.id,t.[key],t.rules FROM dbo.tags t{{hint}}
            WHERE EXISTS(SELECT 1 FROM dbo.contracts c JOIN @owners o ON o.id=c.id WHERE c.form=t.[key]) ORDER BY t.id;
            """ : "";
        // A retained unmapped DS stage is not discovered via @agreement.
        // Its full native KS/header witness must be part of the same selected
        // main section operation; no new writer or amount mask is introduced.
        var nestedDopStages=retainDirectDopStages ? $$"""
                OR EXISTS(SELECT 1 FROM dbo.contracts d{{hint}} WHERE d.id=c.stage_of
                    AND d.base_contract_id=@full AND d.kind=N'dop' AND d.stage_of IS NULL)
            """ : "";
        using var cmd = new SqlCommand($$"""
            {{saleInput}}
            DECLARE @owners TABLE(id bigint PRIMARY KEY);
            INSERT INTO @owners SELECT c.id FROM dbo.contracts c{{hint}}
            WHERE c.id=@full OR c.stage_of=@full OR c.base_contract_id=@full
                OR c.id=(SELECT base_contract_id FROM dbo.contracts WHERE id=@full)
                {{nestedDopStages}}
                OR (@agreement IS NOT NULL AND c.agreement_id=@agreement AND
                    (c.kind IN(N'main',N'dop') OR EXISTS(SELECT 1 FROM dbo.contracts f
                        WHERE f.id=c.stage_of AND f.agreement_id=@agreement AND f.kind IN(N'main',N'dop'))));
            SELECT a.id,a.contract_id,a.number,a.[date],a.period_from,a.period_to,a.signed,
                a.ds_no,a.ds_date,a.ds_extra,{{actSmr}},a.transport_amount,a.pnr_amount,
                a.rows_exact,a.gross_adjustment_cents,a.note,a.smr_by_system,a.created_at,
                a.discount_percent,a.discount_override,a.manual_total_cents,a.section_amounts_json
            FROM dbo.acts a{{hint}} JOIN @owners o ON o.id=a.contract_id ORDER BY a.id;
            WITH line_ids AS (
                SELECT l.id FROM @owners o JOIN dbo.acts a ON a.contract_id=o.id
                    JOIN dbo.act_lines l{{hint}} ON l.act_id=a.id
                UNION
                SELECT l.id FROM @owners o JOIN dbo.systems s ON s.contract_id=o.id
                    JOIN dbo.positions p ON p.system_id=s.id JOIN dbo.act_lines l{{hint}} ON l.position_id=p.id)
            SELECT l.id,l.act_id,l.position_id,l.qty,l.qty_formula,{{linePrice}},l.work_price,a.contract_id
            FROM line_ids ids JOIN dbo.act_lines l{{hint}} ON l.id=ids.id JOIN dbo.acts a ON a.id=l.act_id
            ORDER BY l.id;
            SELECT c.id,c.discount_percent,c.pnr_cost,
                CASE WHEN c.id=@transportCost THEN NULL ELSE c.transport_cost END,
                c.consumables_cost,c.other_cost,c.reserve_cost,
                CASE WHEN c.id=@transportNote THEN NULL ELSE c.transport_note END{{directClientFields}}
            FROM dbo.contracts c{{hint}} JOIN @owners o ON o.id=c.id ORDER BY c.id;
            {{directTags}}
            """ + (owner.AgreementId is null ? "" : SqlTotalsArticleCommand.LegalStorageSql(writing)), conn, tx);
        cmd.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
        cmd.Parameters.Add("@agreement", SqlDbType.BigInt).Value = (object?)owner.AgreementId ?? DBNull.Value;
        // Only the compound calculator's explicit targets are masked here;
        // its existing exact postimage proves their intended new values.
        foreach (var (parameter, field) in new[] { ("@transportCost", "transport_cost"), ("@transportNote", "transport_note") })
            cmd.Parameters.Add(parameter, SqlDbType.BigInt).Value = (object?)changes
                .Where(c => c.Target.Entity == SqlWriteEntity.Contract && c.Target.Field == field)
                .Select(c => (long?)c.Target.Id).SingleOrDefault() ?? DBNull.Value;
        if(preserveDirectTransportPeers && !sale)
            cmd.Parameters.Add("@transportAmount",SqlDbType.BigInt).Value=owner.ContractId;
        if(saleGraph is not null || replacement)
        {
            void Bind(string parameter,string count,IEnumerable<long> keys)
            {
                var ids=keys.Order().ToArray();
                var xml=new System.Xml.Linq.XElement("ids",ids.Select(id=>new System.Xml.Linq.XElement("i",new System.Xml.Linq.XAttribute("id",id))));
                cmd.Parameters.Add(parameter,SqlDbType.Xml).Value=xml.ToString(System.Xml.Linq.SaveOptions.DisableFormatting);
                cmd.Parameters.Add(count,SqlDbType.Int).Value=ids.Length;
            }
            // Only graph-owned native keys can be masked; signed act rows
            // and all foreign rows outside this complete graph remain raw.
            if(replacement)
            {
                Bind("@saleLineIds","@saleLineCount",replacementActChanges!.Where(c=>c.Target.Entity==SqlWriteEntity.ActLine).Select(c=>c.Target.Id));
                Bind("@saleOwnerIds","@saleOwnerCount",[]);
                Bind("@replacementSmrIds","@replacementSmrCount",replacementActChanges!.Where(c=>c.Target.Entity==SqlWriteEntity.Act).Select(c=>c.Target.Id));
            }
            else
            {
            var cells=saleGraph!.Cells;
            Bind("@saleLineIds","@saleLineCount",cells.Where(p=>p.Key is {Entity:SqlWriteEntity.ActLine,Field:"act_id"} &&
                p.Value.Value is long act && cells.GetValueOrDefault(new(SqlWriteEntity.Act,act,"signed"))?.MatchesNative(false)==true)
                .Select(p=>p.Key.Id));
            Bind("@saleOwnerIds","@saleOwnerCount",cells.Keys.Where(k=>k is {Entity:SqlWriteEntity.Contract,Field:"object_id"}).Select(k=>k.Id));
            }
        }
        if (owner.AgreementId is not null) SqlTotalsArticleCommand.BindLegalStorage(cmd, owner);
        using var cancel = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token, CommandBehavior.SequentialAccess);
        return ReadArticleFinancialWitness(reader, owner.AgreementId is not null, token,preserveDirectTransportPeers||sale,saleCharges);
    }

    internal static string ReadArticleFinancialWitness(System.Data.Common.DbDataReader reader,
        bool legalStorage, CancellationToken token = default,bool preserveDirectTransportPeers=false,
        IDictionary<long,(SqlWriteValue Smr,SqlWriteValue Transport)>? saleCharges=null) => SqlWriteFingerprint.ComputeEvidence(writer =>
    {
        token.ThrowIfCancellationRequested();
        SqlWriteBinaryCodec.Text(writer, "stage-article-native-peers-v1");
        var result = 0;
        var shape=preserveDirectTransportPeers ? new[]{22,8,20,3} : new[]{22,8,8};
        foreach (var columns in shape)
        {
            if (reader.FieldCount != columns) throw new InvalidDataException("Нет полного финансового свидетельства КС.");
            writer.Write(columns);
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                writer.Write(true);
                long actId=0;SqlWriteValue? smr=null;
                for (var col = 0; col < columns; col++)
                {
                    // Read selected native charges in the very same ordinal
                    // pass and scalar encoding, without buffering peer text.
                    if(result==0 && saleCharges is not null &&
                        (col==0 || (col is 9 or 10 && saleCharges.ContainsKey(actId))))
                    {
                        var scalar=SqlWriteValue.From(reader.IsDBNull(col)?null:reader.GetValue(col));
                        SqlWriteBinaryCodec.Scalar(writer,scalar);
                        if(col==0) actId=SqlInteger.RequireInt64(scalar.Value);
                        else if(col==9) smr=scalar;
                        else saleCharges[actId]=(smr!,scalar);
                    }
                    else SqlNativeValueWitness.WriteEvidence(writer, reader, col, token);
                }
            }
            writer.Write(false);
            if (reader.NextResult() != (++result != shape.Length || legalStorage))
                throw new InvalidDataException("Неоднозначное финансовое свидетельство КС.");
        }
        if (legalStorage) SqlWriteBinaryCodec.Text(writer, SqlTotalsArticleCommand.ReadLegalStorage(reader));
    });

    private static void RequireArticleFinancialWitness(SqlConnection conn, SqlTransaction tx, long fullId,
        SqlSectionIdentity owner, string before, IReadOnlyList<SqlWriteChange> changes)
    {
        if (before != ReadArticleFinancialWitness(conn, tx, fullId, owner, changes))
            throw new SqlWriteDependencyException("Связанные КС или их настройки изменились при сохранении статьи.");
    }
}
