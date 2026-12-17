namespace GmcSmeta.Core.Db;

internal static partial class SqlLinkedFinancialGraph
{
    private static void ProjectWork(Snapshot before, Dictionary<SqlWriteTarget, SqlWriteValue> result,
        IReadOnlyList<SqlWriteChange> direct,bool nullActPriceIsZero)
    {
        var edits=direct.Where(c=>c.Target.Entity==SqlWriteEntity.Position && c.Target.Field=="work_price").ToArray();
        if(edits.Length==0) return;
        object? V(SqlWriteEntity e,long id,string f)=>before.Cells[new(e,id,f)].Value;
        var lines=before.Cells.Keys.Where(k=>k.Entity==SqlWriteEntity.ActLine && k.Field=="act_id").Select(k=>k.Id).ToArray();
        var byPosition=lines.Where(l=>V(SqlWriteEntity.ActLine,l,"position_id") is long)
            .GroupBy(l=>(long)V(SqlWriteEntity.ActLine,l,"position_id")!).ToDictionary(g=>g.Key,g=>g.ToArray());
        var byAct=lines.GroupBy(l=>Convert.ToInt64(V(SqlWriteEntity.ActLine,l,"act_id"))).ToDictionary(g=>g.Key,g=>g.ToArray());
        var touched=new HashSet<long>();
        foreach(var edit in edits)
            foreach(var line in byPosition.GetValueOrDefault(edit.Target.Id)??[])
            {
                var act=Convert.ToInt64(V(SqlWriteEntity.ActLine,line,"act_id"));
                if(!Equals(V(SqlWriteEntity.Act,act,"signed"),false)) continue;
                if(!Equals(V(SqlWriteEntity.Act,act,"contract_id"),before.OwnerId))
                    throw new SqlWriteDependencyException("Строка СМР принадлежит другому договору.");
                result[new(SqlWriteEntity.ActLine,line,"work_price")]=nullActPriceIsZero && edit.Desired.Value is null?SqlWriteValue.From(0d):edit.Desired;
                touched.Add(act);
            }
        if(!Equals(V(SqlWriteEntity.Contract,before.OwnerId,"smr_mode"),"pos")) return;
        foreach(var act in touched)
        {
            var rows=byAct[act]
                .OrderBy(l=>V(SqlWriteEntity.ActLine,l,"position_id") as long?).ThenBy(l=>l)
                .Select(l=>(Qty:V(SqlWriteEntity.ActLine,l,"qty") is double qty?qty:0d,
                    WorkPrice:result[new(SqlWriteEntity.ActLine,l,"work_price")].Value is double work?work:0d));
            result[new(SqlWriteEntity.Act,act,"smr_amount")]=SqlWriteValue.From(SqlServerDatabase.CalculateActWork(rows));
        }
    }

    internal static (Snapshot Graph, long[] ActIds) ProjectMarkupActs(Snapshot before,IReadOnlyCollection<long> positions)
    {
        object? V(SqlWriteEntity e,long id,string f)=>before.Cells[new(e,id,f)].Value;
        if(positions.Count==0 || !Equals(V(SqlWriteEntity.Contract,before.OwnerId,"smr_mode"),"pos")) return (before,[]);
        var lines=before.Cells.Keys.Where(k=>k.Entity==SqlWriteEntity.ActLine && k.Field=="act_id").Select(k=>k.Id).ToArray();
        var selected=positions.ToHashSet();
        var acts=lines.Where(l=>V(SqlWriteEntity.ActLine,l,"position_id") is long p && selected.Contains(p))
            .Select(l=>Convert.ToInt64(V(SqlWriteEntity.ActLine,l,"act_id"))).Distinct()
            .Where(a=>Equals(V(SqlWriteEntity.Act,a,"signed"),false) && Equals(V(SqlWriteEntity.Act,a,"contract_id"),before.OwnerId))
            .Order().ToArray();
        if(acts.Length==0) return (before,acts);
        var result=before.Cells.ToDictionary(p=>p.Key,p=>p.Value);
        var byAct=lines.GroupBy(l=>Convert.ToInt64(V(SqlWriteEntity.ActLine,l,"act_id"))).ToDictionary(g=>g.Key,g=>g.ToArray());
        foreach(var act in acts)
        {
            var rows=byAct[act]
                .OrderBy(l=>V(SqlWriteEntity.ActLine,l,"position_id") as long?).ThenBy(l=>l)
                .Select(l=>(Qty:V(SqlWriteEntity.ActLine,l,"qty") is double qty?qty:0d,
                    WorkPrice:V(SqlWriteEntity.ActLine,l,"work_price") is double work?work:0d));
            result[new(SqlWriteEntity.Act,act,"smr_amount")]=SqlWriteValue.From(SqlServerDatabase.CalculateActWork(rows));
        }
        return (new(before.OwnerId,result),acts);
    }
}
