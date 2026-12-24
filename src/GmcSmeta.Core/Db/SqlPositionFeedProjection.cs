using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Two-pass strict reads remain the default. Combined opening readers keep
// one eligibility query, with an explicit shape for each consumer.
internal enum OwnedRootProjection { Strict, Summary, Materials, Estimate }

/// <summary>One read of each changed plain position; shared formula value across selected numeric originals.</summary>
internal static class SqlPositionFeedProjection
{
    // Signed Summary may edit internal cost only. Ordinary unsigned Summary
    // also has quantity and sale originals, not estimate work_price or notes.
    internal const SqlPositionFeedFields SummaryPrivateCostFields =
        SqlPositionFeedFields.PurchasePrice | SqlPositionFeedFields.WorkCost;
    internal const SqlPositionFeedFields SummaryDraftFields = SummaryPrivateCostFields |
        SqlPositionFeedFields.Quantity | SqlPositionFeedFields.SalePrice | SqlPositionFeedFields.WorkSell;

    internal const SqlPositionFeedFields MaterialsDraftFields =
        SqlPositionFeedFields.PurchasePrice | SqlPositionFeedFields.Quantity | SqlPositionFeedFields.SalePrice;

    internal const SqlPositionFeedFields EstimateDraftFields =
        SqlPositionFeedFields.Note | SqlPositionFeedFields.FormulaNumeric;

    private static readonly (SqlPositionFeedFields Group, SqlPositionNumericField Field, int Ordinal)[] NumericFields =
    [
        (SqlPositionFeedFields.PurchasePrice, SqlPositionNumericField.PurchasePrice, 11),
        (SqlPositionFeedFields.Quantity, SqlPositionNumericField.Quantity, 12),
        (SqlPositionFeedFields.SalePrice, SqlPositionNumericField.SalePrice, 13),
        (SqlPositionFeedFields.WorkPrice, SqlPositionNumericField.WorkPrice, 14),
        (SqlPositionFeedFields.WorkCost, SqlPositionNumericField.WorkCost, 17),
        (SqlPositionFeedFields.WorkSell, SqlPositionNumericField.WorkSell, 18)
    ];

    private static SqlPurchasePriceOriginal Number(SqlNoteWriteBaseline identity, SqlPositionNumericField field,
        double? value, SqlWriteValue map) => new(identity, SqlWriteValue.From(value),
            SqlPositionNumericPolicy.HasFormula(field) ? map : SqlWriteValue.From(null), field);

    // Stream a full large opening in bounded pieces so raw formula maps are
    // discarded as early as on the keyed path. Never publish a partial match.
    internal static bool TryReadOpeningNumbers(SqlConnection conn, SqlTransaction tx, int contract,
        SqlPositionFeedFields fields, long[] ids, SqlServerCostSummary.PlainProbeExclusions? opening,
        CancellationToken token, Action<Result> copy,
        IReadOnlyList<(long ContractId,long PositionId)>? supplierTargets,
        IReadOnlyDictionary<long,SqlServerCostSummary.SupplierWorkInput>? supplierRaw,Guid epoch,int noFactCount,
        out IReadOnlyList<SqlPurchasePriceOriginal>? openedSupplier)
    {
        openedSupplier=null;
        if (fields is not (SummaryDraftFields or SummaryPrivateCostFields) ||
            opening?.For(conn, tx, contract, ids) is not { } raw) return false;
        SqlWriteClientAdmission.RequireScopedPilot(conn);
        using var command = new SqlCommand(SqlPlainPositionRead.SummaryRootProofSql, conn, tx);
        bool combined=fields==SummaryDraftFields && supplierTargets is { Count:>0 } && supplierRaw is not null;
        if(combined)SqlPlainPositionRead.AppendBorrowedSupplierOpening(command,supplierTargets!,contract,noFactCount);
        else command.Parameters.Add("@contract", SqlDbType.BigInt).Value = contract;
        command.Parameters.Add("@mask", SqlDbType.Int).Value = (int)fields;
        using var cancel = SqlReadCancellation.Register(command, token);
        using var r = (SqlDataReader)SqlReadCancellation.ExecuteReader(command, token);
        if(!DecodeOpeningNumbers(r,contract,fields,ids.ToHashSet(),raw,token,copy,expectSupplier:combined))return false;
        if(combined)
            try { openedSupplier=SqlPlainPositionRead.DecodeBorrowedSupplierOpening(r,supplierTargets!,supplierRaw!,epoch,token,noFactCount); }
            catch(Exception ex) when(ex is SqlWriteDependencyException or InvalidDataException)
            { /* retain exact ordinary originals; use the existing independent supplier reader */ }
        return true;
    }

    internal static bool DecodeOpeningNumbers(IDataReader r, int contract, SqlPositionFeedFields fields,
        IReadOnlySet<long> wanted, IReadOnlyDictionary<long, SqlServerCostSummary.NativeRoot> raw,
        CancellationToken token, Action<Result> copy,bool expectSupplier=false)
    {
        if (fields is not (SummaryDraftFields or SummaryPrivateCostFields)) return false;
        var batch = new List<SqlPurchasePriceOriginal>();
        var budget = new SqlFeedProjectionBudget();
        var count = 0;
        long previous = 0;
        while (r.Read())
        {
            token.ThrowIfCancellationRequested();
            var id = SqlInteger.ReadInt64(r, 10);
            if (id <= previous || !wanted.Contains(id) || !raw.TryGetValue(id, out var values)) return false;
            previous = id;
            budget.ChargeIdentity(r);
            budget.Charge(r, 11);
            var identity = new SqlNoteWriteBaseline(r, contract, id, schema32Fixture: true);
            var formulas = SqlWriteValue.From(r.IsDBNull(11) ? null : r.GetString(11));
            foreach (var (group, field, _) in NumericFields)
                if ((fields & group) != 0) batch.Add(Number(identity, field, values.Value(field), formulas));
            if (++count % SqlNoteWriteBaseline.MaxRefreshPositions == 0) { copy(new([], batch)); batch.Clear(); }
        }
        token.ThrowIfCancellationRequested();
        if (r.NextResult()!=expectSupplier) return false;
        if (batch.Count != 0) copy(new([], batch));
        return true;
    }

    internal static IReadOnlyList<SqlPositionFeedFields> FieldGroups { get; } =
        Array.AsReadOnly(new[] { SqlPositionFeedFields.Note }.Concat(NumericFields.Select(f => f.Group)).ToArray());

    internal static SqlPositionFeedFields GroupFor(string field) => field switch
    {
        "note" => SqlPositionFeedFields.Note,
        // An identity change invalidates every group/field projection for this row.
        "name" or "unit" => SqlPositionFeedFields.All,
        "purchase_price" or "formula_purchase_price" => SqlPositionFeedFields.PurchasePrice,
        "qty" or "formula_qty" => SqlPositionFeedFields.Quantity,
        "price" or "formula_price" => SqlPositionFeedFields.SalePrice,
        "work_price" or "formula_work_price" => SqlPositionFeedFields.WorkPrice,
        // A raw-map notification cannot prove which keys changed.
        "work_cost" => SqlPositionFeedFields.WorkCost,
        "work_sell" => SqlPositionFeedFields.WorkSell,
        "formulas" => SqlPositionFeedFields.FormulaNumeric,
        _ => 0
    };

    internal sealed record Result(IReadOnlyList<SqlNoteWriteBaseline> Notes, IReadOnlyList<SqlPurchasePriceOriginal> Numbers)
    {
        internal IReadOnlyList<SqlNoteWriteBaseline> AdditionalText { get; init; } = [];
        internal int ProjectedRows { get; init; }
        internal IReadOnlyDictionary<long,EstimateReader.LiteralDisplayRow>? LiteralDisplays { get; init; }
    }
    internal static Result Read(SqlConnection conn, SqlTransaction tx, long contractId,
        IReadOnlyList<(long Id, SqlPositionFeedFields Fields)> targets, CancellationToken token = default, SqlFeedProjectionBudget? budget = null,
        bool schema32Fixture = false, bool includeEstimateFields = false, bool includeCostNote = false,
        IReadOnlySet<long>? manualAreaIds = null, OwnedRootProjection ownedRoots = OwnedRootProjection.Strict, bool literalDisplay = false, bool literalFinancial = false)
    {
        var notes = new List<SqlNoteWriteBaseline>();
        var numbers = new List<SqlPurchasePriceOriginal>();
        var additionalText = new List<SqlNoteWriteBaseline>();
        var textBudget = budget ?? new SqlFeedProjectionBudget();
        var displays=literalDisplay ? new Dictionary<long,EstimateReader.LiteralDisplayRow>() : null;
        int projectedRows = 0;
        _ = SqlPlainPositionRead.ReadProjection(conn, tx,
            targets.Select(t => (contractId, t.Id, t.Fields)).ToArray(), Project, token,
            schema32Fixture, includeEstimateFields, includeCostNote, manualAreaIds, ownedRoots, literalDisplay, literalFinancial);
        return new(notes.AsReadOnly(), numbers.AsReadOnly()) { AdditionalText = additionalText.AsReadOnly(), LiteralDisplays = displays, ProjectedRows = projectedRows };

        bool Project(SqlDataReader reader, long contract, long position)
        {
            projectedRows++;
            var mask = reader.GetInt32(16);
            var fields = (SqlPositionFeedFields)(mask & ~SqlPlainPositionRead.ManualAreaProjectionMask);
            textBudget.ChargeIdentity(reader);
            textBudget.Charge(reader, 6);
            textBudget.Charge(reader, 15);
            if (literalDisplay)
            {
                textBudget.Charge(reader,21); textBudget.Charge(reader,25);
                textBudget.Charge(reader,26); textBudget.Charge(reader,27);
                if (literalFinancial) textBudget.Charge(reader,28);
                displays!.Add(position,new(reader,contract,position,tx));
            }
            var identity = new SqlNoteWriteBaseline(reader, contract, position, schema32Fixture);
            if ((fields & SqlPositionFeedFields.Note) != 0) notes.Add(identity);
            if ((fields & SqlPositionFeedFields.Numeric) == 0 && !includeEstimateFields && !includeCostNote) return true;
            // Do not keep a potentially large note in the numeric command/history.
            identity = identity.WithConfirmedValue(SqlWriteValue.From(null));
            var map = SqlWriteValue.From(reader.IsDBNull(15) ? null : reader.GetString(15));
            foreach (var (group, field, ordinal) in NumericFields)
                if ((fields & group) != 0)
                    numbers.Add(Number(identity, field, reader.IsDBNull(ordinal) ? null : reader.GetDouble(ordinal), map));
            if ((mask & SqlPlainPositionRead.ManualAreaProjectionMask) != 0 ||
                includeEstimateFields && SqlPurchasePriceOriginal.IsPlainManualArea(reader, 20, textBudget))
                numbers.Add(new(identity, SqlWriteValue.From(reader.IsDBNull(19) ? null : reader.GetDouble(19)),
                    SqlWriteValue.From(null), SqlPositionNumericField.ManualArea));
            if (includeEstimateFields)
            {
                additionalText.Add(identity.WithProjectedIdentityText("name"));
                additionalText.Add(identity.WithProjectedIdentityText("unit"));
                textBudget.Charge(reader, 21);
                additionalText.Add(identity.WithProjectedText(reader, "cost_color", 21));
                if (SqlPlainPositionRead.BasisAllowed(reader, 23, textBudget))
                {
                    textBudget.Charge(reader, 22);
                    additionalText.Add(identity.WithProjectedText(reader, "basis", 22));
                }
            }
            if (includeCostNote)
            {
                var ordinal = includeEstimateFields ? 24 : 19;
                textBudget.Charge(reader, ordinal);
                additionalText.Add(identity.WithProjectedText(reader, "cost_note", ordinal));
                if (!includeEstimateFields)
                {
                    textBudget.Charge(reader, ordinal + 1);
                    additionalText.Add(identity.WithProjectedText(reader, "cost_color", ordinal + 1));
                }
            }
            return true;
        }
    }
}
