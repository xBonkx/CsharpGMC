using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

internal static partial class SqlLinkedFinancialGraph
{
    // Plan from the projected immutable native graph BEFORE enqueue/Intent.
    // Uses the same material reader and allocation policies as the SQL core.
    // These plans provide desired values; the execution core still returns its
    // own deferred witness and VerifyLinkedPriceMoney verifies it after journal.
    internal static IReadOnlyList<SqlServerStages.StageMoneyRefresh> PlanMoney(Snapshot projected) =>
        PlanMoney(projected.OwnerId, projected.Cells);

    private static IReadOnlyList<SqlServerStages.StageMoneyRefresh> PlanMoney(long full,
        IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> cells)
    {
        object? V(SqlWriteEntity e, long id, string f) => cells[new(e,id,f)].Value;
        SqlWriteValue W(SqlWriteEntity e, long id, string f) => cells[new(e,id,f)];
        long[] Rows(SqlWriteEntity e, string f) => cells.Keys.Where(k=>k.Entity==e && k.Field==f).Select(k=>k.Id).Order().ToArray();
        var contracts=Rows(SqlWriteEntity.Contract,"object_id");
        var obj=Convert.ToInt64(V(SqlWriteEntity.Contract,full,"object_id"));
        bool IsFalse(SqlWriteEntity e,long id,string f)=>Equals(V(e,id,f),false);
        if (!Equals(V(SqlWriteEntity.Contract,full,"kind"),"kp") || V(SqlWriteEntity.Contract,full,"stage_of") is not null ||
            !IsFalse(SqlWriteEntity.Contract,full,"locked") || !IsFalse(SqlWriteEntity.Object,obj,"archived")) return [];
        // RefreshMoneyForStages excludes all proportional refresh when any
        // non-rest contractual target exists, as in StageMoneyRefreshFrom.
        if (contracts.Any(id=>id!=full && !Equals(V(SqlWriteEntity.Contract,id,"stage_rest"),true) &&
            V(SqlWriteEntity.Contract,id,"stage_sum") is not null)) return [];
        var acts=Rows(SqlWriteEntity.Act,"contract_id");
        var stages=contracts.Where(id=>id!=full && Equals(V(SqlWriteEntity.Contract,id,"stage_of"),full) &&
            Equals(V(SqlWriteEntity.Contract,id,"object_id"),obj) && Equals(V(SqlWriteEntity.Contract,id,"kind"),"kp") &&
            V(SqlWriteEntity.Contract,id,"stage_sum") is null &&
            (IsFalse(SqlWriteEntity.Contract,id,"stage_rest") && IsFalse(SqlWriteEntity.Contract,id,"locked") ||
             Equals(V(SqlWriteEntity.Contract,id,"stage_rest"),true) && !acts.Any(a=>Equals(V(SqlWriteEntity.Act,a,"contract_id"),id)))).ToArray();
        if (stages.Length==0) return [];
        var ids=stages.Prepend(full).ToArray();
        var systems=Rows(SqlWriteEntity.System,"contract_id").ToLookup(s=>V(SqlWriteEntity.System,s,"contract_id"));
        var positions=Rows(SqlWriteEntity.Position,"system_id");
        var material=ReadGraphMaterialBasis(cells,positions,ids,SqlServerStages.ReadPlannedMaterialBasis);
        decimal Amount(string field)=>V(SqlWriteEntity.Contract,full,field) is double d?Money.FromDouble(d):0m;
        var mode=V(SqlWriteEntity.Contract,full,"smr_mode") as string;
        decimal NativeDecimal(object? value)=>value is null?0m:decimal.Parse(((double)value).ToString("R",CultureInfo.InvariantCulture),NumberStyles.Float,CultureInfo.InvariantCulture);
        var sources=systems[full]
            .Select(s=>new StageSystemMoneyPolicy.Source(s,NativeDecimal(V(SqlWriteEntity.System,s,"smr_amount")))).ToArray();
        var rows=positions.Where(p=>V(SqlWriteEntity.Position,p,"parent_id") is null && IsFalse(SqlWriteEntity.Position,p,"out_of_kp"))
            .Select(p=>
            {
                var sy=Convert.ToInt64(V(SqlWriteEntity.Position,p,"system_id"));
                var owner=Convert.ToInt64(V(SqlWriteEntity.System,sy,"contract_id"));
                bool roundRows;
                if (material.TryGetValue(owner, out var basis)) roundRows = basis.RoundRows;
                else // A linked owner excluded from the material basis still validates its own native fields.
                {
                    _ = V(SqlWriteEntity.Contract,owner,"form");
                    var tag=V(SqlWriteEntity.Contract,owner,"material_tag_id") as long?;
                    var rules=tag is long key?V(SqlWriteEntity.Tag,key,"rules") as string:null;
                    roundRows=KsFinancialPolicy.HasRule(rules,"round_rows");
                }
                return new StageSystemMoneyPolicy.Row(sy,NativeDecimal(V(SqlWriteEntity.Position,p,"qty")),NativeDecimal(V(SqlWriteEntity.Position,p,"price")),roundRows);
            }).ToArray();
        // Unlike the document totals above, native system SMR uses its own decimal
        // conversion and row rounding. Only this exact system policy's result is shared.
        var systemMaterials=mode=="systems" ? StageSystemMoneyPolicy.MaterialsBySystem(rows) : null;
        return stages.Select(stage=>
        {
            var share=StageMoneyAllocation.Share(material[full].Amount,material[stage].Amount);
            var stageSystems=systems[stage];
            var amounts=systemMaterials is not null?StageSystemMoneyPolicy.CalculateFromMaterials(sources,stageSystems.Select(s=>
                new StageSystemMoneyPolicy.Destination(s,V(SqlWriteEntity.System,s,"stage_sys_src") as long?)).ToArray(),systemMaterials):null;
            var header=new SqlServerStages.StageMoneyRefreshHeader(obj,W(SqlWriteEntity.Contract,stage,"smr_mode"),W(SqlWriteEntity.Contract,stage,"smr_percent"),
                W(SqlWriteEntity.Contract,stage,"smr_amount"),W(SqlWriteEntity.Contract,stage,"locked"),W(SqlWriteEntity.Contract,stage,"stage_rest"),
                W(SqlWriteEntity.Contract,full,"smr_mode"),W(SqlWriteEntity.Contract,full,"smr_amount"),W(SqlWriteEntity.Contract,full,"transport_amount"),W(SqlWriteEntity.Contract,full,"pnr_amount"));
            return new SqlServerStages.StageMoneyRefresh(stage,mode=="sum"?(double?)StageMoneyAllocation.Proportional(Amount("smr_amount"),share):null,
                (double)StageMoneyAllocation.Proportional(Amount("transport_amount"),share),(double)StageMoneyAllocation.Proportional(Amount("pnr_amount"),share),amounts,header)
            {
                TerminalSystems=amounts is null?null:stageSystems.ToDictionary(s=>s,s=>SqlServerStages.ProjectStageSystemMoneyWitness(
                    new(V(SqlWriteEntity.System,s,"stage_sys_src") as long?,W(SqlWriteEntity.System,s,"smr_amount")),amounts.TryGetValue(s,out var amount)?amount:null))
            };
        }).ToArray();
    }

    // The parent transport composition needs the complete native operands
    // and their existing evidence, not merely the rounded planned totals.
    internal static Dictionary<long,(decimal Amount,string Evidence)> ProjectExactMaterialBasis(Snapshot projected,long[] ids)
    {
        var positions=projected.Cells.Keys.Where(k=>k is {Entity:SqlWriteEntity.Position,Field:"system_id"})
            .Select(k=>k.Id).Order().ToArray();
        return ReadGraphMaterialBasis(projected.Cells,positions,ids,(reader,documents)=>
            SqlServerStages.ReadExactMaterialBasis(reader,documents,calculate:true));
    }

    private static T ReadGraphMaterialBasis<T>(IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> cells,
        long[] positions,long[] ids,Func<System.Data.Common.DbDataReader,long[],T> read)
    {
        object? V(SqlWriteEntity e,long id,string f)=>cells[new(e,id,f)].Value;
        bool IsFalse(SqlWriteEntity e,long id,string f)=>Equals(V(e,id,f),false);
        // Adapter for the existing streaming material calculator. Preserve the
        // native text/float values and ordering; never recalculate its rules.
        using var tagTable=new DataTable();
        tagTable.Columns.Add("id",typeof(long));
        tagTable.Columns.Add("form",typeof(byte[]));
        tagTable.Columns.Add("tag",typeof(long));
        tagTable.Columns.Add("key",typeof(byte[]));
        tagTable.Columns.Add("rules",typeof(byte[]));
        tagTable.Columns.Add("oversize",typeof(int));
        object Raw(object? value)
        {
            if(value is not string text) return DBNull.Value;
            var bytes=new byte[text.Length*2];
            for(var i=0;i<text.Length;i++) System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i*2,2),text[i]);
            return bytes;
        }
        foreach(var id in ids.Order())
        {
            var form=V(SqlWriteEntity.Contract,id,"form");
            var tag=V(SqlWriteEntity.Contract,id,"material_tag_id") as long?;
            var rules=tag is long t ? V(SqlWriteEntity.Tag,t,"rules") as string : null;
            tagTable.Rows.Add(id,Raw(form),tag is null?DBNull.Value:tag.Value,tag is long key?Raw(V(SqlWriteEntity.Tag,key,"key")):DBNull.Value,
                Raw(rules),rules?.Length>16000?1:0);
        }
        using var materialTable=new DataTable();
        materialTable.Columns.Add("owner",typeof(long)); materialTable.Columns.Add("position",typeof(long));
        materialTable.Columns.Add("system",typeof(long)); materialTable.Columns.Add("qty",typeof(double)); materialTable.Columns.Add("price",typeof(double));
        // Preserve the material reader's exact (owner, position-id) order. The
        // groups retain the original ascending ids, without rescanning all owners' rows.
        var byOwner=positions.Select(p=>(Id:p,System:Convert.ToInt64(V(SqlWriteEntity.Position,p,"system_id"))))
            .ToLookup(p=>V(SqlWriteEntity.System,p.System,"contract_id"));
        foreach(var id in ids.Order())
            foreach(var (p,sy) in byOwner[id])
            {
                if(V(SqlWriteEntity.Position,p,"parent_id") is not null || !IsFalse(SqlWriteEntity.Position,p,"out_of_kp")) continue;
                materialTable.Rows.Add(id,p,sy,V(SqlWriteEntity.Position,p,"qty")??DBNull.Value,V(SqlWriteEntity.Position,p,"price")??DBNull.Value);
            }
        using var reader=new DataTableReader([tagTable,materialTable]);
        return read(reader,ids);
    }

}
