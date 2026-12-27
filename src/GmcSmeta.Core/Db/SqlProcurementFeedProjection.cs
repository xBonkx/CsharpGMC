using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>One targeted read of existing procurement fields. This is not
/// a complete Materials/BuyRow projection or a financial total.</summary>
internal static class SqlProcurementFeedProjection
{
    private static readonly (SqlPositionFeedFields Group, SqlProcurementField Field, int Ordinal, int Companion)[] Fields =
    [
        (SqlPositionFeedFields.FactCost, SqlProcurementField.FactCost, 13, -1),
        (SqlPositionFeedFields.ProcurementNote, SqlProcurementField.Note, 14, -1),
        (SqlPositionFeedFields.OrderRef, SqlProcurementField.OrderRef, 15, 18),
        (SqlPositionFeedFields.InvoiceRef, SqlProcurementField.InvoiceRef, 16, -1),
        (SqlPositionFeedFields.DueDate, SqlProcurementField.DueDate, 17, -1),
        (SqlPositionFeedFields.ProcurementStage, SqlProcurementField.Stage, 18, 19),
        (SqlPositionFeedFields.Supplier, SqlProcurementField.Supplier, 20, 19),
        (SqlPositionFeedFields.ProcurementReplacement, SqlProcurementField.Replacement, 32, -1),
        (SqlPositionFeedFields.ProcurementResponsible, SqlProcurementField.Responsible, 33, -1),
        (SqlPositionFeedFields.ProcurementDirectToSite, SqlProcurementField.DirectToSite, 34, -1),
        (SqlPositionFeedFields.ProcurementPaidDate, SqlProcurementField.PaidDate, 35, -1)
    ];

    internal static IReadOnlyList<SqlPositionFeedFields> FieldGroups { get; } =
        Array.AsReadOnly(Fields.Select(f => f.Group).ToArray());

    internal static SqlPositionFeedFields ProjectionGroup(SqlProcurementField field)
    {
        foreach (var item in Fields)
            if (item.Field == field) return item.Group;
        throw new ArgumentOutOfRangeException(nameof(field));
    }

    // Protection includes dependent projected fields; invalidation uses only
    // ProjectionGroup intersected with the actual changed target groups.
    internal static SqlPositionFeedFields PendingMask(SqlProcurementField field)
    {
        var mask = GroupFor(SqlProcurementFieldPolicy.Column(field));
        if (SqlProcurementFieldPolicy.CompanionColumn(field) is { } companion)
            mask |= GroupFor(companion);
        return mask;
    }

    internal static SqlPositionFeedFields GroupFor(string field) => field switch
    {
        "cost_price" => SqlPositionFeedFields.FactCost,
        "note" => SqlPositionFeedFields.ProcurementNote,
        "order_ref" => SqlPositionFeedFields.OrderRef,
        "invoice_ref" => SqlPositionFeedFields.InvoiceRef,
        "due_date" => SqlPositionFeedFields.DueDate,
        "paid_date" => SqlPositionFeedFields.ProcurementPaidDate,
        "stage" => SqlPositionFeedFields.ProcurementStage | SqlPositionFeedFields.OrderRef,
        "source" => SqlPositionFeedFields.ProcurementStage | SqlPositionFeedFields.Supplier,
        "supplier_id" => SqlPositionFeedFields.Supplier,
        "replacement" => SqlPositionFeedFields.ProcurementReplacement,
        "responsible" => SqlPositionFeedFields.ProcurementResponsible,
        "direct_to_site" => SqlPositionFeedFields.ProcurementDirectToSite,
        _ => 0
    };

    internal static IReadOnlyList<SqlProcurementFieldOriginal> Read(SqlConnection conn, SqlTransaction tx,
        SqlNoteFeedView view, IReadOnlyList<(long Id, SqlPositionFeedFields Fields)> targets, CancellationToken token = default,
        bool schema32Fixture = false)
    {
        var map = view.ProcurementPositions ?? throw new InvalidOperationException("No captured procurement map.");
        var reverse = targets.ToDictionary(t => map[t.Id], t => t.Id);
        return ReadCore(conn, tx, view.ContractId, targets.Select(t => (map[t.Id], t.Fields)).ToArray(), reverse, token, schema32Fixture: schema32Fixture);
    }

    internal static IReadOnlyList<SqlProcurementFieldOriginal> Capture(SqlConnection conn, SqlTransaction tx,
        long contractId, IReadOnlyList<long> positionIds, SqlPositionFeedFields fields, CancellationToken token = default, SqlFeedProjectionBudget? budget = null,
        bool schema32Fixture = false) =>
        ReadCore(conn, tx, contractId, positionIds.Select(id => (id, fields)).ToArray(), null, token, budget, schema32Fixture);

    // Initial full screen only: rows outside the existing adapter's proven
    // eligibility remain in the display, but never acquire a write original.
    // Feed refresh/CAS must continue to require every requested original.
    internal static IReadOnlyList<SqlProcurementFieldOriginal> CaptureEligibleOwned(SqlConnection conn, SqlTransaction tx,
        long contractId, IReadOnlyList<long> positionIds, CancellationToken token, SqlFeedProjectionBudget budget,
        SqlPositionFeedFields fields = SqlPositionFeedFields.ProcurementScreen, bool materialSupplier = false,
        (Dictionary<long, SqlScopedNumericCell> Sales, SqlFeedProjectionBudget Budget, Dictionary<long, SqlScopedNumericCell>? Plans, SqlFeedProjectionBudget? PlanBudget, SqlFeedProjectionBudget DirectBudget, HashSet<long> DirectRoots)? materialMarkup = null) =>
        ReadCore(conn, tx, contractId, positionIds.Select(id => (id, fields)).ToArray(),
            null, token, budget, schema32Fixture: true, allowIneligible: true, materialSupplier: materialSupplier, materialMarkup: materialMarkup);

    // Only the explicit full company Materials opening may request the
    // bounded JSON packet. Its masks and decoded roles remain the original
    // supplier/optional invoice-fact projection (including markup evidence).
    internal static IReadOnlyList<SqlProcurementFieldOriginal> CaptureCompanyMaterialsOpening(SqlConnection conn,SqlTransaction tx,
        long contractId,IReadOnlyList<long> fullPositionIds,CancellationToken token,SqlFeedProjectionBudget budget,
        SqlPositionFeedFields fields,SqlPlainPositionRead.CompanyRootExclusion company,Guid? expectedEpoch,
        (Dictionary<long,SqlScopedNumericCell> Sales,SqlFeedProjectionBudget Budget,Dictionary<long,SqlScopedNumericCell>? Plans,
            SqlFeedProjectionBudget? PlanBudget,SqlFeedProjectionBudget DirectBudget,HashSet<long> DirectRoots)? materialMarkup=null)
    {
        var ids=fullPositionIds.Select(id=>(ContractId:contractId,PositionId:id)).ToArray();
        if(!SqlPlainPositionRead.CanReadCompanyMaterialsProcurement(conn,tx,expectedEpoch,ids,fields,company))
            throw new ArgumentException("Exact full company Materials procurement Snapshot required.");
        token.ThrowIfCancellationRequested();
        bool large=ids.Length>SqlNoteWriteBaseline.MaxRefreshPositions;
        int packetSize=large?SqlPlainPositionRead.EstimatePaletteLargePacket:SqlNoteWriteBaseline.MaxRefreshPositions;
        var originals=new List<SqlProcurementFieldOriginal>();
        foreach(var chunk in ids.Chunk(packetSize))
            originals.AddRange(ReadCore(conn,tx,contractId,chunk.Select(id=>(id.PositionId,fields)).ToArray(),null,token,budget,
                schema32Fixture:true,allowIneligible:true,materialSupplier:true,materialMarkup:materialMarkup,
                companyOpening:large?company:null,expectedEpoch:expectedEpoch));
        return originals.AsReadOnly();
    }

    private static IReadOnlyList<SqlProcurementFieldOriginal> ReadCore(SqlConnection conn, SqlTransaction tx,
        long contractId, IReadOnlyList<(long PositionId, SqlPositionFeedFields Fields)> targets,
        IReadOnlyDictionary<long, long>? expectedIds, CancellationToken token, SqlFeedProjectionBudget? budget = null,
        bool schema32Fixture = false, bool allowIneligible = false, bool materialSupplier = false,
        (Dictionary<long, SqlScopedNumericCell> Sales, SqlFeedProjectionBudget Budget, Dictionary<long, SqlScopedNumericCell>? Plans, SqlFeedProjectionBudget? PlanBudget, SqlFeedProjectionBudget DirectBudget, HashSet<long> DirectRoots)? materialMarkup = null,
        SqlPlainPositionRead.CompanyRootExclusion? companyOpening=null,Guid? expectedEpoch=null)
    {
        token.ThrowIfCancellationRequested();
        if (targets.Count == 0) return [];
        var originals = new List<SqlProcurementFieldOriginal>();
        var textBudget = budget ?? new SqlFeedProjectionBudget();
        _ = SqlPlainPositionRead.ReadProcurementProjection(conn, tx,
            targets.Select(t => (contractId, t.PositionId, t.Fields)).ToArray(), Project, token, schema32Fixture, allowIneligible, materialSupplier, materialMarkup: materialMarkup is not null, materialPlanMarkup: materialMarkup?.Plans is not null,
            companyOpening:companyOpening,expectedEpoch:expectedEpoch);
        return originals.AsReadOnly();

        bool Project(SqlDataReader reader, long contract, long position)
        {
            var id = SqlInteger.ReadInt64(reader, 11);
            if (expectedIds is not null && id != expectedIds[position])
                throw new SqlWriteDependencyException("Displayed procurement identity changed.");
            var fields = (SqlPositionFeedFields)reader.GetInt32(12);
            textBudget.ChargeIdentity(reader);
            // Charge each SQL string once; stage/source may serve two groups.
            textBudget.Charge(reader, 14);
            textBudget.Charge(reader, 15);
            textBudget.Charge(reader, 16);
            textBudget.Charge(reader, 18);
            textBudget.Charge(reader, 19);
            textBudget.Charge(reader, 21);
            if (allowIneligible)
            {
                textBudget.Charge(reader, 32);
                textBudget.Charge(reader, 33);
            }
            var lockedOrdinal = (allowIneligible ? 36 : 32) + (schema32Fixture ? 3 : 0) + (materialMarkup is not null ? 2 : 0) + (materialMarkup?.Plans is not null ? 1 : 0);
            var documentLocked = false;
            string? documentLockedBy = null;
            DateTime? documentLockedAt = null;
            if (materialSupplier)
            {
                textBudget.Charge(reader, lockedOrdinal + 1);
                documentLocked = !reader.IsDBNull(lockedOrdinal) && SqlFlag.Read(reader, lockedOrdinal);
                documentLockedBy = reader.IsDBNull(lockedOrdinal + 1) ? null : reader.GetString(lockedOrdinal + 1);
                documentLockedAt = reader.IsDBNull(lockedOrdinal + 2) ? null : reader.GetDateTime(lockedOrdinal + 2);
            }
            var identity = new SqlNoteWriteBaseline(reader, contract, position, schema32Fixture);
            var owner = schema32Fixture ? SqlProcurementFieldOriginal.ReadLegalOwner(reader, identity, 22, textBudget, documentLocked,
                procurementOwner: !materialSupplier) : null;
            var (parent, outside) = SqlProcurementFieldOriginal.ReadNativePosition(reader, 30, owner, materialSupplier);
            var baseOwner = SqlProcurementFieldOriginal.ReadLegalBase(reader, allowIneligible ? 36 : 32, owner, textBudget);
            SqlWriteValue? stage = null, source = null;
            SqlWriteValue Value(int ordinal) => ordinal switch
            {
                18 => stage ??= ReadValue(18),
                19 => source ??= ReadValue(19),
                _ => ReadValue(ordinal)
            };
            SqlWriteValue ReadValue(int ordinal) => SqlWriteValue.From(reader.IsDBNull(ordinal) ? null : reader.GetValue(ordinal));
            foreach (var (group, field, ordinal, companion) in Fields)
                if ((fields & group) != 0)
                    originals.Add(new(identity, id, field, Value(ordinal), companion < 0 ? null : Value(companion),
                        field == SqlProcurementField.Supplier && !reader.IsDBNull(21) ? reader.GetString(21) : null,
                        owner, parent, outside, baseOwner, materialSupplier && field == SqlProcurementField.Supplier,
                        documentLocked, documentLockedBy, documentLockedAt)
                        { MaterialCompanyId = materialSupplier && field == SqlProcurementField.Supplier
                            ? SqlProcurementFieldOriginal.ReadSupplierCompany(reader, 22) : null });
            // The invoice-fact mask already proves the standalone Materials
            // owner; sale/formula and the optional NULL-fact plan are tail columns of the same row.
            var nullFactPlan = materialMarkup?.Plans is not null && reader.IsDBNull(13);
            if (materialMarkup is { } markup && (fields & SqlPositionFeedFields.FactCost) != 0 &&
                owner is null && baseOwner is null && parent is null && outside is not true &&
                (nullFactPlan || !reader.IsDBNull(13) && double.IsFinite(reader.GetDouble(13))))
            {
                try
                {
                    // Optional NULL-fact operands cannot consume the existing nonzero-fact proof budget.
                    var legacyOperand = nullFactPlan ? 41 : 13;
                    var retainedMarkup = !reader.IsDBNull(legacyOperand) && Money.FromDouble(reader.GetDouble(legacyOperand)) != 0m;
                    (retainedMarkup ? (nullFactPlan ? markup.PlanBudget! : markup.Budget) : markup.DirectBudget).Charge(reader, 40);
                    var sale = new SqlPurchasePriceOriginal(identity, ReadValue(39), ReadValue(40), SqlPositionNumericField.SalePrice);
                    var saleCell = SqlScopedNumericCell.From(sale);
                    if (nullFactPlan && markup.Plans is { } plans)
                    {
                        var cost = new SqlPurchasePriceOriginal(identity, ReadValue(41), sale.Formulas, SqlPositionNumericField.PurchasePrice);
                        plans.Add(position, SqlScopedNumericCell.From(cost));
                    }
                    markup.Sales.Add(position, saleCell);
                    if (reader.GetBoolean(lockedOrdinal + 3)) markup.DirectRoots.Add(position);
                }
                catch (Exception ex) when (ex is SqlWriteDependencyException or InvalidDataException)
                {
                    // Optional markup cannot deny existing supplier/fact edits.
                }
            }
            return true;
        }
    }
}
