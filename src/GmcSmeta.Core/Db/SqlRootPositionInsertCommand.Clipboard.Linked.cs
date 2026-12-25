using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlRootPositionInsertCommand
{
    internal sealed partial class FirstFormulaOriginal
    {
        // The legacy row clipboard copies VALUES, not a financial allocation:
        // stage_src is never a destination parent or a new allocation. Obtain
        // exact native selected source rows once when Ctrl+C is requested.
        internal static Task<IReadOnlyDictionary<CopiedRow,FirstFormulaOriginal>> CaptureLinkedAsync(string connection,
            string nonce,SqlSectionIdentity owner,EstimateDocument document,
            IReadOnlyList<(EstimateRow Root,CopiedRow Copy)> selected,SqlWriteFeedCursor shown) =>
            SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
            {
                var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:shown);
                if(owner.StageOf is not long full || !SqlSystemCopyCommand.Supports(owner) || owner.Form!="" ||
                    owner.ContractId!=document.ContractId || document.Locked || document.MoneyFromStages ||
                    !checkpoint.Cursor.IsCompletedContinuationOf(shown) || checkpoint.Cursor.Version!=shown.Version ||
                    !checkpoint.EnabledKinds.Contains(FixtureKind) ||
                    SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,owner.ContractId,ct)!=owner ||
                    SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,full,ct) is not {} parent ||
                    !SqlSectionCreateCommand.Supports(parent) || parent.ObjectId!=owner.ObjectId ||
                    parent.ProtocolEpoch!=owner.ProtocolEpoch || parent.CompanyId!=owner.CompanyId)
                    throw LinkedClipboardChanged();
                var (pub,families,positions,rows)=LinkedClipboardShape(document,selected);
                // Same bounded ordinal/native position shape as section copying;
                // include the ORIGINAL full-system and parent links in the read.
                using var cmd=new SqlCommand(SqlSystemCopyCommand.PositionShapeSql+"""
                    SELECT p.id,p.name,p.unit,p.qty,p.price,p.purchase_price,p.work_price,
                        p.note,p.formulas,p.extra_json,p.area_manual,p.basis,p.cost_color
                    FROM @expectedPositions e JOIN dbo.positions p ON p.id=e.id AND p.system_id=e.system_id
                    JOIN dbo.systems sy ON sy.id=p.system_id AND sy.contract_id=@doc
                    JOIN dbo.positions src ON src.id=p.stage_src AND src.id=e.stage_src
                    JOIN dbo.systems srcsy ON srcsy.id=src.system_id AND srcsy.contract_id=@full AND sy.stage_sys_src=srcsy.id
                    LEFT JOIN @expectedPositions parent ON parent.id=e.parent_id
                    WHERE p.[order]=e.ord AND p.out_of_kp=0 AND src.out_of_kp=0 AND src.stage_src IS NULL
                    AND ((p.parent_id IS NULL AND e.parent_id IS NULL AND src.parent_id IS NULL)
                        OR (p.parent_id=e.parent_id AND src.parent_id=parent.stage_src AND parent.system_id=e.system_id))
                    AND NOT EXISTS(SELECT 1 FROM dbo.positions q WHERE q.parent_id=p.id
                        AND NOT EXISTS(SELECT 1 FROM @expectedPositions child WHERE child.id=q.id AND child.parent_id=e.id AND child.system_id=q.system_id AND child.system_id=e.system_id))
                    ORDER BY e.id;
                    """,conn,tx);
                SqlSystemCopyCommand.BindPositionShape(cmd,positions);
                cmd.Parameters.Add("@doc",SqlDbType.BigInt).Value=owner.ContractId;
                cmd.Parameters.Add("@full",SqlDbType.BigInt).Value=full;
                using var cancel=SqlReadCancellation.Register(cmd,ct);
                using var reader=SqlReadCancellation.ExecuteReader(cmd,ct);
                var budget=new SqlFeedProjectionBudget();
                foreach(var id in rows.Keys.Order())
                {
                    if(!reader.Read() || SqlInteger.ReadInt64(reader,0)!=id) throw LinkedClipboardChanged();
                    foreach(var text in new[]{1,2,7,8,9,11,12}) budget.Charge(reader,text);
                    var row=rows[id];
                    string Txt(int i)=>reader.IsDBNull(i)?"":reader.GetString(i);
                    if(row.Name!=Txt(1) || row.Unit!=Txt(2) || row.Note!=Txt(7) || row.Formulas!=Txt(8) ||
                        !EstimateReader.ExactClipboardFloat(reader,3,row.Qty) || !EstimateReader.ExactClipboardFloat(reader,4,row.Price) ||
                        !EstimateReader.ExactClipboardFloat(reader,5,row.PurchasePrice) || !EstimateReader.ExactClipboardFloat(reader,6,row.WorkPrice) ||
                        !Area.EmptyExtra(Txt(9)) || !reader.IsDBNull(10) || Txt(11)!="" || Txt(12)!="" ||
                        !SqlSystemCopyCommand.CopyFormulaValuesMatch(row.Formulas,true,(double)row.Qty,(double)row.Price,
                            (double?)row.PurchasePrice,(double?)row.WorkPrice)) throw LinkedClipboardChanged();
                }
                if(reader.Read() || reader.NextResult()) throw LinkedClipboardChanged();
                var result=new Dictionary<CopiedRow,FirstFormulaOriginal>(ReferenceEqualityComparer.Instance);
                foreach(var (input,rootAt,ids,links) in families)
                    result.Add(input,new(input with {Children=input.Children is {} children?Array.AsReadOnly(children.ToArray()):null},
                        nonce,owner,null,new(owner.ContractId,pub[rootAt].SystemId,ids,ClipboardImages.GetOrCreateValue(pub),rootAt,
                            null,null,null,false,PlainDisplayRoot(input),LinkedFull:full,LinkedSources:links)));
                return (IReadOnlyDictionary<CopiedRow,FirstFormulaOriginal>)result;
            },CancellationToken.None);

        private static SqlWriteDependencyException LinkedClipboardChanged() =>
            new("Не подтверждены исходные строки этапа, их родительское КП и полный состав комплектующих.");

        internal sealed record LinkedFamily(CopiedRow Input,int RootAt,int[] Ids,long[] Links);
        internal static (EstimateReader.OpeningPositions Pub,LinkedFamily[] Families,SqlSystemCopyCommand.Position[] Positions,
            Dictionary<int,EstimateRow> Rows) LinkedClipboardShape(EstimateDocument source,
            IReadOnlyList<(EstimateRow Root,CopiedRow Copy)> selected)
        {
            if(selected.Count is <2 or >PastedPositions.MaxRows || source.PositionsInOrder is not EstimateReader.OpeningPositions pub ||
                pub.Count!=source.Positions || source.NativePositionOrders is not {} native || native.Count!=source.Positions ||
                source.NativeSectionSources is not {} systems) throw LinkedClipboardChanged();
            var children=native.Where(kv=>kv.Value.ParentId.HasValue).ToLookup(kv=>kv.Value.ParentId!.Value);
            var starts=pub.Select((r,i)=>(r.Id,i)).ToDictionary(x=>x.Id,x=>x.i);
            var families=new List<LinkedFamily>();
            var positions=new List<SqlSystemCopyCommand.Position>();
            var rows=new Dictionary<int,EstimateRow>();
            var allLinks=new HashSet<long>();
            int last=0;
            foreach(var (root,copy) in selected)
            {
                var parts=copy.Children??[];
                if(root.ParentPositionId.HasValue || root.IsAreaSummary || root.OutOfKp || parts.Count>=PastedPositions.MaxRows-rows.Count ||
                    !starts.TryGetValue(root.Id,out var at) || at<last || parts.Count>=pub.Count-at ||
                    !ReferenceEquals(root,pub[at]) || !systems.TryGetValue(root.SystemId,out var stageSystem) || stageSystem is not >0 ||
                    children[root.Id].Count()!=parts.Count || copy.GetType()!=typeof(CopiedRow) ||
                    copy.Name!=root.Name || copy.Unit!=root.Unit || copy.Qty!=root.Qty || copy.Price!=root.Price ||
                    copy.PurchasePrice!=root.PurchasePrice || copy.WorkPrice!=root.WorkPrice ||
                    copy.Note!=root.Note || copy.Formulas!=root.Formulas) throw LinkedClipboardChanged();
                var ids=new int[parts.Count+1]; var links=new long[ids.Length];
                foreach(var (entry,i) in Enumerable.Range(at,ids.Length).Select((index,i)=>(pub[index],i)))
                {
                    var expectedParent=i==0?(int?)null:root.Id;
                    if(entry.SystemId!=root.SystemId || entry.ParentPositionId!=expectedParent || entry.OutOfKp ||
                        entry.IsAreaSummary || !native.TryGetValue(entry.Id,out var n) || n.SystemId!=root.SystemId ||
                        n.ParentId!=expectedParent || n.Outside!=false || n.Order is not int order || n.StageSource is not long link ||
                        link<=0 || !rows.TryAdd(entry.Id,entry) || !allLinks.Add(link) ||
                        i>0 && (children.Contains(entry.Id) || entry.Name!=parts[i-1].Name || entry.Unit!=parts[i-1].Unit ||
                            entry.Note!=parts[i-1].Note || entry.Qty!=parts[i-1].Qty || entry.Price!=0m || entry.WorkPrice.HasValue ||
                            entry.PurchasePrice!=parts[i-1].FormulaPurchasePrice ||
                            EstimateClipboardProjection.ComponentFormulaMap(entry.Formulas)!=parts[i-1].Formulas)) throw LinkedClipboardChanged();
                    ids[i]=entry.Id; links[i]=link;
                    positions.Add(new(entry.Id,expectedParent,order,root.SystemId,link));
                }
                families.Add(new(copy,at,ids,links)); last=at+ids.Length;
            }
            return (pub,families.ToArray(),positions.OrderBy(p=>p.Id).ToArray(),rows);
        }
    }
}
