using System.Data;
using System.Data.Common;
using System.Xml.Linq;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlActExtraCommand
{
    // Only the changed dependent rows need the additional SQL witness.
    // The original graph already contains every native line of this act.
    private const int InlineFormulaEvidenceRows=128;
    private const int MaxFormulaDeletionRows=EstimateDragPlan.MaxPositions;

    internal sealed record FormulaDeletionEdit(Line Before,Position Position,decimal Quantity,Position? AfterPosition)
    {
        // Only explicit edits may replace the formula. Existing deletion
        // plans keep their previous serialized shape and exact native text.
        internal string? DesiredFormula {get;init;}
        internal double? RestoredPrivateAggregate {get;init;}
        internal Line? AfterLine=>Quantity<=0.000001m?null:
            Before with {Qty=(double)Quantity,Formula=DesiredFormula??Before.Formula};
    }

    internal sealed record FormulaDeletionEvidence(IReadOnlyList<Position> Positions,IReadOnlyList<PeerLine> Peers,
        IReadOnlyList<long> ExistingLineIds,ProtectedDeletionEvidence? ProtectedLinks)
    {
        // Already covered by the native protected hierarchy digest. Keep
        // raw ranks for the common financial projection, not a second journal field.
        [System.Text.Json.Serialization.JsonIgnore]
        internal IReadOnlyList<DeletionSection>? SectionRows {get;init;}
    }

    internal static bool SameFormulaEvidence(FormulaDeletionEvidence? left,FormulaDeletionEvidence? right) =>
        left is null ? right is null : right is not null &&
            SameNativeSequence(left.Positions,right.Positions,SameNative) &&
            SameNativeSequence(left.Peers,right.Peers,SameNative) &&
            left.ExistingLineIds.SequenceEqual(right.ExistingLineIds) &&
            left.ProtectedLinks==right.ProtectedLinks;

    internal sealed record FormulaDeletionPlan(IReadOnlyList<FormulaDeletionEdit> Edits,FormulaDeletionEvidence Evidence)
    {
        private readonly Dictionary<long,FormulaDeletionEdit> byPosition=Edits.ToDictionary(e=>e.Position.Id);
        private readonly Dictionary<long,FormulaDeletionEdit> byLine=Edits.ToDictionary(e=>e.Before.Id);

        internal Position? ExpectedPosition(Position position) =>
            byPosition.TryGetValue(position.Id,out var edit)?edit.AfterPosition:position;

        internal Line? ExpectedLine(Line line) =>
            byLine.TryGetValue(line.Id,out var edit)?edit.AfterLine:line;

        internal IEnumerable<SqlWriteScopeRequest> Scopes()=>Edits.Where(e=>e.Position.Extra)
            .Select(e=>new SqlWriteScopeRequest(new(SqlWriteEntity.System,e.Position.SystemId,SqlWriteScopeRole.Structure),
                SqlWriteLockMode.Exclusive));

        internal IEnumerable<SqlWriteChange> Changes()
        {
            foreach(var edit in Edits)
            {
                if(edit.AfterLine is { } line)
                {
                    yield return new(new(SqlWriteEntity.ActLine,line.Id,"qty"),SqlWriteValue.From(edit.Before.Qty),SqlWriteValue.From(line.Qty));
                    if(line.Formula!=edit.Before.Formula)
                        yield return new(new(SqlWriteEntity.ActLine,line.Id,"qty_formula"),
                            SqlWriteValue.From(edit.Before.Formula),SqlWriteValue.From(line.Formula));
                }
                else
                    yield return new(new(SqlWriteEntity.ActLine,edit.Before.Id,"line_exists"),SqlWriteValue.From(true),SqlWriteValue.From(false));
                if(edit.Position.Extra)
                    yield return edit.AfterPosition is { } position
                        ? new(new(SqlWriteEntity.Position,position.Id,"qty"),SqlWriteValue.From(edit.Position.Qty),SqlWriteValue.From(position.Qty))
                        : new(new(SqlWriteEntity.Position,edit.Position.Id,"extra_exists"),SqlWriteValue.From(true),SqlWriteValue.From(false));
            }
        }

        internal FormulaDeletionEvidence VerifyAfter(SqlConnection conn,SqlTransaction tx,SqlActChargeOriginal header)
        {
            var after=ReadFormulaEvidence(conn,tx,header,Edits.Select(e=>e.Before).ToArray(),
                Edits.Where(e=>e.Position.Extra).ToDictionary(e=>e.Position.Id,e=>e.Position.SystemId),default);
            RequireAfter(after);
            return after;
        }

        internal void RequireAfter(FormulaDeletionEvidence after)
        {
            var expectedPositions=Evidence.Positions.Select(ExpectedPosition).OfType<Position>();
            var expectedLineIds=Evidence.ExistingLineIds.Where(id=>!byLine.TryGetValue(id,out var edit) || edit.AfterLine is not null);
            if(!SameNativeSequence(after.Positions,expectedPositions,SameNative) ||
                !SameNativeSequence(after.Peers,Evidence.Peers,SameNative) ||
                !after.ExistingLineIds.SequenceEqual(expectedLineIds) || after.ProtectedLinks!=Evidence.ProtectedLinks)
                throw new InvalidDataException("Пересчёт формул изменил непредусмотренные строки или связи.");
        }
    }

    private const string ProtectedChildShape="""
        ,CASE WHEN EXISTS(SELECT 1 FROM dbo.positions nested WHERE nested.parent_id=child.id)
               OR EXISTS(SELECT 1 FROM dbo.positions linked WHERE linked.stage_src=child.id)
               OR EXISTS(SELECT 1 FROM dbo.act_lines al WHERE al.position_id=child.id)
              THEN 1 ELSE 0 END AS invalid_extra_child
        """;

    // Existing stable ID syntax permits leading zeroes and whitespace
    // anywhere before normalization. SQL only prefilters by "@" and target
    // digits in order; the shared editor token reader proves the exact ID.
    // Include foreign/old malformed act rows: a current writer's ordinary
    // source restriction does not prove that historical references are absent.
    private static readonly string IncomingExtraReferencePattern="N'%@%'"+
        string.Concat(Enumerable.Range(1,19).Select(i=>$"+SUBSTRING(d.digits,{i},1)+N'%'"));

    internal static string IncomingExtraReferencesQuery(string keys,bool sameAct=false)
    {
        // Both existing staging shapes are internal SQL: a bounded parameter
        // list or the already-proved SELECT of exact generated/source IDs.
        var ids=keys.StartsWith("SELECT ",StringComparison.Ordinal) ? keys :
            "SELECT id FROM (VALUES ("+keys.Replace(",", "),(",StringComparison.Ordinal)+")) AS k(id)";
        return $$"""
            ;WITH extra_reference_ids(id) AS ({{ids}})
            SELECT TOP(@maxOriginalRowsPlusOne) al.id,
                CASE WHEN DATALENGTH(al.qty_formula)<=2048 THEN al.qty_formula END
            FROM dbo.act_lines al
            WHERE {{(sameAct ? "al.act_id=@act AND " : "")}}CHARINDEX(N'@',al.qty_formula)>0 AND EXISTS(
                SELECT 1 FROM extra_reference_ids k
                CROSS APPLY (VALUES (CONVERT(nvarchar(20),k.id))) AS d(digits)
                WHERE al.qty_formula LIKE {{IncomingExtraReferencePattern}})
            ORDER BY al.id;
            """;
    }

    internal static void RequireNoIncomingExtraReferences(DbDataReader reader,IReadOnlySet<long> ids,CancellationToken token,
        int maxTargetCount=MaxOriginalRows,bool quantityEdit=false)
    {
        if(ids.Count<1 || ids.Count>maxTargetCount || ids.Any(id=>id<=0) || !reader.NextResult())
            throw new SqlWriteDependencyException(quantityEdit ? "Нет полного состава входящих ссылок КС-2." :
                "Нет полного состава входящих ссылок доппозиций КС-2.");
        var count=0;
        while(reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if(++count>MaxOriginalRows || reader.IsDBNull(1))
                throw new SqlWriteDependencyException("Входящие ссылки формул превышают проверенный пакет.");
            var formula=reader.GetString(1);
            if(formula.Length>1024)
                throw new SqlWriteDependencyException("Входящие ссылки формул превышают проверенный пакет.");
            if(ActQuantityFormulas.ReferencesAnyStoredId(formula,ids))
                throw new SqlWriteDependencyException(quantityEdit ? "Формула КС-2 ссылается на изменяемый объём. Требуется сверка графа." :
                    "Формула КС-2 ссылается на удаляемую доппозицию. Сначала исправьте ссылку.");
        }
    }

    private static string ProtectedDeletionQueries(string keys,bool validateChildHierarchy=true,bool readHierarchy=true)=>$$"""
        SELECT TOP(@maxOriginalRowsPlusOne) * FROM dbo.procurement WHERE position_id IN ({{keys}}) ORDER BY id;
        SELECT TOP(@maxOriginalRowsPlusOne) * FROM dbo.movements WHERE position_id IN ({{keys}}) ORDER BY id;
        SELECT TOP(@maxOriginalRowsPlusOne) * FROM dbo.shipment_lines WHERE position_id IN ({{keys}}) ORDER BY id;
        SELECT TOP(@maxOriginalRowsPlusOne) child.*{{(validateChildHierarchy ? ProtectedChildShape : "")}}
            FROM dbo.positions child WHERE child.parent_id IN ({{keys}}) ORDER BY child.id;
        SELECT TOP(@maxOriginalRowsPlusOne) sh.* FROM dbo.shipments sh
        WHERE EXISTS(SELECT 1 FROM dbo.shipment_lines sl WHERE sl.shipment_id=sh.id AND sl.position_id IN ({{keys}}))
           OR EXISTS(SELECT 1 FROM dbo.movements m WHERE m.shipment_id=sh.id AND m.position_id IN ({{keys}}))
        ORDER BY sh.id;
        """ + (validateChildHierarchy ? "\n"+IncomingExtraReferencesQuery(keys) : "") +
        (readHierarchy ? "\n"+DeletionHierarchyQuery : "");

    internal static FormulaDeletionEvidence ReadFormulaEvidence(SqlConnection conn,SqlTransaction tx,
        SqlActChargeOriginal header,IReadOnlyList<Line> lines,IReadOnlyDictionary<long,long>? extraSystems,
        CancellationToken token,IReadOnlySet<long>? ordinarySources=null)
    {
        if(lines.Count is <1 or >MaxFormulaDeletionRows || lines.Select(l=>l.PositionId).Distinct().Count()!=lines.Count ||
            lines.Select(l=>l.Id).Distinct().Count()!=lines.Count)
            throw new SqlWriteDependencyException("Состав зависимых формул превышает допустимый пакет.");
        var extraIds=lines.Where(line=>extraSystems?.ContainsKey(line.PositionId)??!ordinarySources!.Contains(line.PositionId))
            .Select(line=>line.PositionId).ToHashSet();
        var wide=lines.Count>InlineFormulaEvidenceRows;
        var keys=wide?"SELECT pos FROM @formulaIds":string.Join(",",lines.Select((_,i)=>"@p"+i));
        var lineKeys=wide?"SELECT line FROM @formulaIds":string.Join(",",lines.Select((_,i)=>"@l"+i));
        var extraKeys=extraIds.Count==0?"":wide?"SELECT pos FROM @formulaIds WHERE extra=1":
            string.Join(",",lines.Select((line,i)=>(line,i))
                .Where(item=>extraIds.Contains(item.line.PositionId)).Select(item=>"@p"+item.i));
        // Large explicit sets need a parameter-bounded witness too. SQL
        // Server 2012 XML + a local table variable avoid temp/schema DDL,
        // new connections and a separate transaction for each selection.
        var input=wide?"""
            SET NOCOUNT ON;
            DECLARE @formulaIds TABLE(pos bigint PRIMARY KEY,line bigint NOT NULL UNIQUE,extra bit NOT NULL);
            INSERT @formulaIds(pos,line,extra)
            SELECT n.value('(@p)[1]','bigint'),n.value('(@l)[1]','bigint'),n.value('(@e)[1]','bit')
            FROM @formulaKeys.nodes('/keys/k') AS k(n);
            IF @@ROWCOUNT<>@formulaCount THROW 51007,'Formula evidence selection incomplete',1;
            """:"";
        using var cmd=new SqlCommand(input+$$"""
            {{UnknownLinksSql}}
            SELECT @unknownLinks;
            WITH peerAmounts AS (
                SELECT l.position_id,ROUND(SUM(l.qty),6) AS qty,COUNT_BIG(*) AS count
                FROM dbo.act_lines l WHERE l.position_id IN ({{keys}}) AND l.act_id<>@act GROUP BY l.position_id
            )
            {{PositionProjection}}
            FROM dbo.positions p LEFT JOIN peerAmounts peers ON peers.position_id=p.id
            JOIN dbo.systems sy ON sy.id=p.system_id AND sy.contract_id=@cid
            WHERE p.id IN ({{keys}}) ORDER BY p.id;
            SELECT TOP(@maxOriginalRowsPlusOne) a.id,a.contract_id,a.signed,l.id,l.position_id,l.qty,l.qty_formula,l.price,l.work_price
            FROM dbo.act_lines l LEFT JOIN dbo.acts a ON a.id=l.act_id
            WHERE l.position_id IN ({{keys}}) AND l.act_id<>@act ORDER BY l.id;
            SELECT id FROM dbo.positions WHERE id IN ({{keys}}) ORDER BY id;
            SELECT id FROM dbo.act_lines WHERE id IN ({{lineKeys}}) ORDER BY id;
            """,conn,tx);
        if(extraKeys.Length!=0) cmd.CommandText+=ProtectedDeletionQueries(extraKeys);
        cmd.Parameters.Add("@act",SqlDbType.BigInt).Value=header.ActId;
        cmd.Parameters.Add("@cid",SqlDbType.BigInt).Value=header.Identity.ContractId;
        cmd.Parameters.Add("@maxOriginalRowsPlusOne",SqlDbType.Int).Value=MaxOriginalRows+1;
        if(wide)
        {
            var xml=new XElement("keys",lines.Select(line=>new XElement("k",
                new XAttribute("p",line.PositionId),new XAttribute("l",line.Id),
                new XAttribute("e",extraIds.Contains(line.PositionId)?1:0))));
            cmd.Parameters.Add("@formulaKeys",SqlDbType.Xml).Value=xml.ToString(SaveOptions.DisableFormatting);
            cmd.Parameters.Add("@formulaCount",SqlDbType.Int).Value=lines.Count;
        }
        else
            for(var i=0;i<lines.Count;i++)
            {
                cmd.Parameters.Add("@p"+i,SqlDbType.BigInt).Value=lines[i].PositionId;
                cmd.Parameters.Add("@l"+i,SqlDbType.BigInt).Value=lines[i].Id;
            }
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        if(!reader.Read() || reader.GetBoolean(0) || reader.Read() || !reader.NextResult())
            throw new SqlWriteDependencyException("Неподтверждённый каскад зависимых формул.");
        var positions=ReadPositions(reader,token);
        if(!reader.NextResult()) throw new InvalidDataException("Нет состава чужих строк формул.");
        var peers=ReadPeers(reader,header.Identity.ContractId,token,allowLinkedFormulas:true);
        if(!reader.NextResult()) throw new InvalidDataException("Нет глобальных ID позиций формул.");
        var globalPositions=new List<long>();
        while(reader.Read()) globalPositions.Add(SqlInteger.ReadInt64(reader,0));
        if(!globalPositions.SequenceEqual(positions.Select(p=>p.Id)) || !reader.NextResult())
            throw new SqlWriteDependencyException("Позиции формул изменили принадлежность.");
        var existingLines=new List<long>();
        while(reader.Read()) existingLines.Add(SqlInteger.ReadInt64(reader,0));
        var sectionRows=new List<DeletionSection>();
        var protectedLinks=extraKeys.Length==0?null:ReadProtectedDeletion(reader,
            extraSystems??positions.Where(p=>p.Extra).ToDictionary(p=>p.Id,p=>p.SystemId),header.Identity.ObjectId,token,positions,
            deletionIds:extraIds,sectionRows:sectionRows);
        if(reader.NextResult()) throw new InvalidDataException("Неоднозначный состав формул.");
        return new(positions,peers,existingLines.AsReadOnly(),protectedLinks) {SectionRows=sectionRows.AsReadOnly()};
    }

    private static FormulaDeletionPlan CaptureFormulaDeletion(SqlConnection conn,SqlTransaction tx,SqlActChargeOriginal header,
        IReadOnlyList<Line> lines,IReadOnlySet<long> sources,
        IReadOnlyList<(long PositionId,decimal Qty,string Formula,bool FromEdit)> updates,CancellationToken token)
    {
        if(updates.Count is <1 or >MaxFormulaDeletionRows)
            throw new SqlWriteDependencyException("Пересчёт превышает допустимый атомарный пакет.");
        var byPosition=lines.ToDictionary(l=>l.PositionId);
        var selected=updates.Select(u=>byPosition[u.PositionId]).ToArray();
        var evidence=ReadFormulaEvidence(conn,tx,header,selected,null,token,sources);
        if(evidence.Positions.Count!=selected.Length ||
            !evidence.ExistingLineIds.SequenceEqual(selected.Select(l=>l.Id).Order()))
            throw new SqlWriteDependencyException("Состав зависимых строк изменился.");
        return BuildFormulaPlan(lines,sources,updates,evidence,token);
    }

    // Both zero-input deletion and ordinary quantity graphs use the same
    // native aggregate, reference and protected-link validation.
    internal static FormulaDeletionPlan BuildFormulaPlan(IReadOnlyList<Line> lines,IReadOnlySet<long> sources,
        IReadOnlyList<(long PositionId,decimal Qty,string Formula,bool FromEdit)> updates,
        FormulaDeletionEvidence evidence,CancellationToken token=default,
        IReadOnlyDictionary<long,double>? restoredPrivateAggregates=null)
    {
        var byPosition=lines.ToDictionary(l=>l.PositionId);
        var positions=evidence.Positions.ToDictionary(p=>p.Id);
        var peers=evidence.Peers.ToLookup(p=>p.Line.PositionId);
        var edits=new List<FormulaDeletionEdit>(updates.Count);
        foreach(var update in updates)
        {
            token.ThrowIfCancellationRequested();
            var own=byPosition[update.PositionId];
            var position=positions[own.PositionId];
            var others=peers[own.PositionId].ToArray();
            if(!position.Root || position.Extra==sources.Contains(position.Id) ||
                (own.Formula!=update.Formula && (!update.FromEdit || !position.Extra)) ||
                update.Formula.Length>1024 || !double.IsFinite(position.Qty) || !double.IsFinite(own.Qty) || own.Qty<0d ||
                !double.IsFinite(own.Price) || !double.IsFinite(own.WorkPrice) ||
                update.Qty<0m || update.Qty>NumberText.MaxNumber ||
                others.Any(p=>!double.IsFinite(p.Line.Qty)||p.Line.Qty<0d||!double.IsFinite(p.Line.Price)||!double.IsFinite(p.Line.WorkPrice)))
                throw new SqlWriteDependencyException("Неподтверждённый исходный объём формулы.");
            try
            {
                if(update.FromEdit && update.Qty>0.000001m)
                {
                    if(update.Formula.Contains('@'))
                        ActQuantityFormulas.RequireAllowedStoredReferences(update.Formula,sources);
                    else if(!ActQuantityInput.MatchesIndependentFormula(update.Formula,(double)update.Qty))
                        throw new SqlWriteDependencyException("Неточная формула доппозиции.");
                }
                foreach(var peer in others.Where(p=>p.Line.Formula.Contains('@')))
                    ActQuantityFormulas.RequireAllowedStoredReferences(peer.Line.Formula,sources);
            }
            catch(Exception ex) when(ex is InvalidOperationException or FormatException or OverflowException)
            { throw new SqlWriteDependencyException("Неподтверждённая формула строки другого акта."); }
            Position? afterPosition=position;
            double? restoredAggregate=null;
            var remaining=others.Sum(p=>Money.FromDouble(p.Line.Qty));
            if(position.Extra)
            {
                RequireExactDeletionQuantity(position,own,others,linkedReferencesVerified:true,
                    retainProtectedReferences:position.RetainOnDelete);
                var afterTotal=update.Qty<=0.000001m
                    ? Money.FromDouble(position.RemainingQty)
                    : RoundNativeTotal(others.Select(p=>p.Line.Qty).Append((double)update.Qty));
                if(afterTotal>NumberText.MaxNumber)
                    throw new SqlWriteDependencyException("Общий объём доппозиции превышает предел.");
                afterPosition=update.Qty<=0.000001m && !position.Shared && !position.RetainOnDelete
                    ? null:position with {Qty=(double)afterTotal};
                // A private extra created by the legacy Add route can have
                // an exact unrounded native position quantity. Only its own
                // inverse may restore that value, never a shared aggregate.
                if(restoredPrivateAggregates?.TryGetValue(position.Id,out var native)==true &&
                    afterPosition is not null && native!=afterPosition.Qty)
                {
                    if(position.Shared || others.Length!=0 || update.Qty<=0.000001m ||
                        native!=(double)update.Qty)
                        throw new SqlWriteDependencyException("Исходный частный агрегат не подтверждён.");
                    restoredAggregate=native;
                    afterPosition=afterPosition with {Qty=native};
                }
            }
            else if(ActQuantityPolicy.ExceedsKp(update.Qty,Money.FromDouble(position.Qty),remaining,Money.FromDouble(own.Qty)))
                throw new SqlWriteDependencyException("Пересчёт формулы превышает остаток КП.");
            edits.Add(new(own,position,update.Qty,afterPosition)
                {DesiredFormula=update.FromEdit && update.Formula!=own.Formula ? update.Formula : null,
                    RestoredPrivateAggregate=restoredAggregate});
        }
        return new(edits.AsReadOnly(),evidence);
    }
}
