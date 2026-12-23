using System.Data;
using System.Collections.ObjectModel;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Capture alongside the displayed document, never at save time. The command
// selects just its own identity and actual area dependencies from this map.
internal sealed class SqlEstimateIdentityOriginal
{
    internal sealed record Row(long Id, long System, long? Parent, long? StageSource,
        bool? Outside, SqlWriteValue Name, SqlWriteValue Unit, SqlWriteValue Catalog,
        SqlWriteValue Quantity, SqlWriteValue Manual, SqlWriteValue Extra, SqlWriteValue Formulas, long? SourceOwner = null)
    {
        internal SqlWriteValue Price { get; init; } = SqlWriteValue.From(null);
        internal SqlWriteValue Purchase { get; init; } = SqlWriteValue.From(null);
        internal SqlWriteValue Order { get; init; } = SqlWriteValue.From(null);
    }
    private readonly HashSet<long> parents;
    internal bool HasChildren(long position) => parents.Contains(position);
    internal bool EstimateCells { get; init; }
    internal string Nonce { get; }
    internal SqlSectionIdentity Owner { get; }
    internal IReadOnlyDictionary<long, Row> Rows { get; }

    internal SqlEstimateIdentityOriginal(string nonce, SqlSectionIdentity owner, IEnumerable<Row> rows)
    {
        if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || !owner.Schema32Fixture)
            throw new ArgumentException("Exact displayed estimate owner required.");
        Nonce = nonce; Owner = owner;
        var bounded = rows.Take(EstimateDragPlan.MaxPositions + 1).ToArray();
        if (bounded.Length > EstimateDragPlan.MaxPositions)
            throw new SqlWriteDependencyException("Превышен размер исходного состава КП.");
        parents = bounded.Where(r => r.Parent.HasValue).Select(r => r.Parent!.Value).ToHashSet();
        Rows = new ReadOnlyDictionary<long, Row>(bounded.ToDictionary(r => r.Id));
    }

    // Called after complete own-only feed and terminal native cell + visible row verification.
    // The full identity capture never reads the price column. A direct unformulated
    // price does not change it; quantity changes just this row's native FLOAT.
    internal SqlEstimateIdentityOriginal? AfterOwnLiteral(string nonce, SqlSectionIdentity current,
        SqlPurchasePriceOriginal native, SqlWriteReceipt own)
    {
        if (!EstimateCells || nonce != Nonce || current != Owner ||
            current is not { Kind:"kp", Locked:false, StageOf:null, BaseContractId:null, CompanyId:null, AgreementId:null } ||
            native.ContractId != current.ContractId || native.Identity.ObjectId != current.ObjectId ||
            native.ProtocolEpoch != current.ProtocolEpoch || native.Field is not (SqlPositionNumericField.Quantity or SqlPositionNumericField.SalePrice) ||
            native.Identity is not { Schema32Fixture:true, ComponentNumeric:false, ParentId:null, StageSourceId:null } ||
            !Rows.TryGetValue(native.PositionId,out var row) || row.System != native.Identity.SystemId ||
            row is not { Parent:null, StageSource:null, Outside:not true } || HasChildren(row.Id) ||
            !row.Name.Equals(native.Identity.Name) || !row.Unit.Equals(native.Identity.Unit) || !native.Identity.Form.MatchesNative(current.Form) ||
            !row.Formulas.Equals(native.Formulas) || row.Price.Value is not null ||
            own.Changes is not [var formula,var value] || value.Target != native.Target(SqlPositionNumericPolicy.Column(native.Field)) ||
            formula.Target != native.Target("formula_" + value.Target.Field) || formula.Before.Value is not null || formula.After.Value is not null ||
            !value.After.Equals(native.Price) || value.Before.Equals(value.After)) return null;
        if (native.Field == SqlPositionNumericField.SalePrice) return this;
        return row.Quantity.Equals(value.Before) ? new(this, row with { Quantity = native.Price }) : null;
    }

    private SqlEstimateIdentityOriginal(SqlEstimateIdentityOriginal source, Row replaced)
    {
        Nonce = source.Nonce; Owner = source.Owner; EstimateCells = source.EstimateCells; parents = source.parents;
        Rows = new ReadOnlyDictionary<long,Row>(new Dictionary<long,Row>(source.Rows) { [replaced.Id] = replaced });
    }

    internal static SqlEstimateIdentityOriginal Capture(SqlConnection conn, SqlTransaction tx,
        string nonce, SqlSectionIdentity owner, CancellationToken token, bool estimateCells = false)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        using var cmd = new SqlCommand("""
            SELECT TOP(@limit) p.id,p.system_id,p.parent_id,p.stage_src,p.out_of_kp,
                p.name,p.unit,p.catalog_item_id,p.qty,p.area_manual,p.extra_json,p.formulas,
                (SELECT sy.contract_id FROM dbo.positions src JOIN dbo.systems sy ON sy.id=src.system_id WHERE src.id=p.stage_src)
            FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
            WHERE sy.contract_id=@owner ORDER BY p.id;
            """, conn, tx);
        cmd.Parameters.Add("@owner", SqlDbType.BigInt).Value = owner.ContractId;
        cmd.Parameters.Add("@limit", SqlDbType.Int).Value = EstimateDragPlan.MaxPositions + 1;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        var rows = new List<Row>(); var budget = new SqlFeedProjectionBudget();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (rows.Count == EstimateDragPlan.MaxPositions)
                throw new SqlWriteDependencyException("Неполный исходный состав КП.");
            rows.Add(ReadRow(reader, budget));
        }
        if (reader.NextResult()) throw new InvalidDataException("Unexpected estimate identity result.");
        return new(nonce, owner, rows) { EstimateCells = estimateCells };
    }

    internal static Row ReadRow(System.Data.Common.DbDataReader reader, SqlFeedProjectionBudget budget)
    {
        long? Id(int i) => reader.IsDBNull(i) ? null : SqlInteger.ReadInt64(reader, i);
        SqlWriteValue Value(int i)
        {
            if (i is 5 or 6 or 10 or 11) budget.Charge(reader, i);
            return SqlWriteValue.From(reader.IsDBNull(i) ? null : reader.GetValue(i));
        }
        return new(SqlInteger.ReadInt64(reader, 0), SqlInteger.ReadInt64(reader, 1), Id(2), Id(3),
            reader.IsDBNull(4) ? null : SqlFlag.Read(reader, 4), Value(5), Value(6),
            Value(7), Value(8), Value(9), Value(10), Value(11), Id(12));
    }

    internal static bool Summary(Row row) => Area.IsSummary(row.Extra.Value as string);

    internal bool Supports(long id, string field)
    {
        if (Owner.Locked || field is not ("name" or "unit" or "area_manual" or "qty") ||
            !Rows.TryGetValue(id, out var row) || row.Outside == true ||
            row.StageSource is not null && (Owner.StageOf is null || row.SourceOwner != Owner.StageOf) ||
            field is ("area_manual" or "qty") && Summary(row) ||
            row.Parent is long parentId && (!Rows.TryGetValue(parentId, out var parent) ||
                parent.Parent is not null || parent.System != row.System || parent.Outside == true)) return false;
        if (field == "qty")
            try { _ = SqlFormulaKeyEvidence.Read(row.Formulas, field); }
            catch (InvalidDataException) { return false; }
        return true;
    }

    internal long[] Group(string key) => Rows.Values.Where(r => r.Parent is null && r.Outside != true &&
        EstimateGroups.Key(r.Name.Value as string, r.Unit.Value as string) == key).Select(r => r.Id).Order().ToArray();
}
