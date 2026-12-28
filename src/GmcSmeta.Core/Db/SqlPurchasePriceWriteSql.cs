using System.Data;
using System.Text;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// The physical compare-and-swap is shared by raw-map and logical-key commands.
internal sealed record SqlPurchasePricePhysicalEdit(SqlPurchasePriceOriginal Original,
    SqlWriteChange Price, SqlWriteChange Formulas, string Details);

internal static class SqlPurchasePriceWriteSql
{
    private const string ExactBeforeTemplate = """
        ((p.[{{column}}]=r.bp) OR (p.[{{column}}] IS NULL AND r.bp IS NULL))
        AND ((p.formulas COLLATE Latin1_General_100_BIN2=r.bf COLLATE Latin1_General_100_BIN2
              AND DATALENGTH(p.formulas)=DATALENGTH(r.bf))
             OR (p.formulas IS NULL AND r.bf IS NULL))
        """;

    internal static SqlWriteReceipt Apply(SqlConnection connection, SqlTransaction transaction,
        SqlWriteIntent intent, IReadOnlyList<SqlPurchasePriceOriginal> originals, IReadOnlyList<string> details)
    {
        if (originals.Count is < 1 or > SqlPurchasePriceWriteCommand.MaxPositions ||
            intent.Changes.Count != originals.Count * 2 || details.Count != originals.Count)
            throw new ArgumentException("Exact bounded price group required.");
        var edits = new SqlPurchasePricePhysicalEdit[originals.Count];
        for (var index = 0; index < edits.Length; index++)
        {
            var (price, formulas) = SqlPurchasePriceWriteCommand.GetChanges(intent, index, originals[index]);
            edits[index] = new(originals[index], price, formulas, details[index]);
        }
        return ApplyPhysical(connection, transaction, intent, edits, logicalKey: false);
    }

    internal static SqlWriteReceipt ApplyPhysical(SqlConnection connection, SqlTransaction transaction,
        SqlWriteIntent intent, IReadOnlyList<SqlPurchasePricePhysicalEdit> edits, bool logicalKey,
        SqlCostGroupOriginal? terminalGroup = null, bool recordTerminalGroup = false, bool materialsPriceClear = false,
        bool directFormulaJournalProof = false, bool directAreaClearJournalProof = false, bool directMaterialsPrice = false,
        SqlClipboardPriceTargets? clipboardTargets = null, bool preparedGroupMoney = false,bool independentMaterialPriceGroup=false,
        bool independentEstimateNumericGroup=false)
    {
        if (edits.Count < 1 || edits.Count > (edits[0].Original.Identity.Schema32Fixture
                ? SqlPurchasePriceKeyCommand.MaxOwnedPositions : SqlPurchasePriceWriteCommand.MaxPositions))
            throw new ArgumentException("Exact bounded numeric group required.");
        var field = edits[0].Original.Field;
        var hasFormula = SqlPositionNumericPolicy.HasFormula(field);
        var numericOwner=edits[0].Original.Identity.NumericOwner;
        if(edits.Any(e=>e.Original.Identity.NumericOwner!=numericOwner) || numericOwner is not null &&
            (!logicalKey || !recordTerminalGroup || !independentMaterialPriceGroup && field is not (SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell) ||
             !SqlNoteWriteBaseline.IsIndependentNumericOwner(numericOwner)))
            throw new SqlWriteDependencyException("Exact company work receipt required.");
        var componentNumeric = edits.Any(e => e.Original.Identity.ComponentNumeric);
        if (componentNumeric && (!logicalKey || field is not (SqlPositionNumericField.Quantity or SqlPositionNumericField.PurchasePrice or SqlPositionNumericField.ManualArea)))
            throw new SqlWriteDependencyException("Component numeric proof requires a reviewed owned logical field.");
        if (intent.Changes.Count != edits.Count * (hasFormula ? 2 : 1))
            throw new ArgumentException("Exact numeric evidence required.");
        if (edits.Any(e => e.Original.Field != field) || !logicalKey && field != SqlPositionNumericField.PurchasePrice)
            throw new ArgumentException("One whitelisted numeric field per physical group required.");
        var column = SqlPositionNumericPolicy.Column(field);
        var markup = edits[0].Original.MarkupCost is not null;
        if (edits.Any(edit => (edit.Original.MarkupCost is not null) != markup) ||
            markup && field != SqlPositionNumericField.WorkSell)
            throw new ArgumentException("Exact homogeneous markup cost evidence required.");
        var estimatePriceLike = (field is SqlPositionNumericField.PurchasePrice or SqlPositionNumericField.SalePrice) &&
            terminalGroup?.Mode == SqlCostGroupMode.EstimateCatalog && edits[0].Original.Identity.Schema32Fixture;
        var materialsSaleGroup = field == SqlPositionNumericField.SalePrice &&
            terminalGroup?.IsOwnedMaterials == true && edits[0].Original.Identity.Schema32Fixture;
        var summarySaleGroup = terminalGroup?.SupportsOwnedSummaryNumericPrice(field)==true;
        if(terminalGroup?.IsOwnedMaterialSupplierSame==true && (!independentMaterialPriceGroup ||
            !intent.Expectations.Contains(terminalGroup.Evidence)))
            throw new SqlWriteDependencyException("Exact independent material supplier selector terminal proof required.");
        var independentSummaryMarkup = markup && recordTerminalGroup && logicalKey &&
            intent.Kind==SqlPurchasePriceKeyCommand.FixtureKind && intent.AtomicGroupId is not null &&
            (terminalGroup is null or {IsOwnedSummary:true,Mode:SqlCostGroupMode.Same or SqlCostGroupMode.System or SqlCostGroupMode.SummaryAll}) &&
            edits.All(e=>e.Original.Identity is {Schema32Fixture:true,ParentId:null,StageSourceId:null,ComponentNumeric:false}) &&
            (terminalGroup is null || terminalGroup.PositionIds.SequenceEqual(edits.Select(e=>e.Original.PositionId)));
        var companyEstimateMaterialGroup=independentMaterialPriceGroup && numericOwner is not null &&
            independentEstimateNumericGroup && directFormulaJournalProof && intent.AtomicGroupId is not null &&
            field is (SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice) && edits.Count is >=2 and <=SqlPurchasePriceKeyCommand.MaxPreparedEstimateFifoMembers &&
            terminalGroup is {Mode:SqlCostGroupMode.EstimateSame,IsOwnedEstimateColor:false,IsOwnedSummary:false,IsOwnedMaterials:false} &&
            intent.Expectations.Contains(terminalGroup.Evidence) && terminalGroup.PositionIds.SequenceEqual(edits.Select(e=>e.Original.PositionId)) &&
            edits.All(e=>e.Original.Identity is {Schema32Fixture:true,ParentId:null,StageSourceId:null,ComponentNumeric:false} &&
                SqlPurchasePriceKeyCommand.NativePlanOperand(e.Price.Expected) && SqlPurchasePriceKeyCommand.NativePlanOperand(e.Price.Desired)) &&
            intent.Changes.Where(c=>c.Target.Field==SqlPositionNumericPolicy.FormulaTarget(field)).All(c=>c.Expected.Value is null && c.Desired.Value is null);
        if(independentMaterialPriceGroup && (!(summarySaleGroup || companyEstimateMaterialGroup) || field is not (SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice) ||
            markup || materialsPriceClear || !logicalKey || !recordTerminalGroup ||
            !intent.Expectations.Contains(new SqlWriteExpectation(new(SqlWriteEntity.Contract,edits[0].Original.ContractId,"locked"),SqlWriteValue.From(false)))))
            throw new SqlWriteDependencyException("Exact independent material-price group terminal proof required.");
        if (summarySaleGroup && (!recordTerminalGroup || !logicalKey || markup && !independentSummaryMarkup || intent.AtomicGroupId is null ||
            edits.Any(e => e.Original.Identity is not { Schema32Fixture: true, ParentId: null, ComponentNumeric: false }) ||
            !terminalGroup!.PositionIds.SequenceEqual(edits.Select(e => e.Original.PositionId))))
            throw new ArgumentException("Exact owned Summary customer-price group requires terminal journal proof.");
        if (materialsSaleGroup && (!recordTerminalGroup || !logicalKey || componentNumeric || markup))
            throw new ArgumentException("Exact owned Materials sale-price group requires terminal journal proof.");
        if (materialsPriceClear && (!recordTerminalGroup || !logicalKey || field is not (SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice) ||
            markup || componentNumeric || !edits[0].Original.Identity.Schema32Fixture ||
            terminalGroup is { IsOwnedMaterials: false } ||
            field == SqlPositionNumericField.PurchasePrice && (terminalGroup is not null || intent.AtomicGroupId is null ||
                edits.Count <= SqlPurchasePriceWriteCommand.MaxPositions || edits.Count > SqlFeedSnapshot.MaxLargeRows)))
            throw new ArgumentException("Exact owned Materials price clear required.");
        // All three EstimateSame formula fields use the same physical
        // group/receipt proof as the command which classified the intent.
        var groupedOwnedEstimateFormula = directFormulaJournalProof &&
            terminalGroup is { Mode: SqlCostGroupMode.EstimateSame, IsOwnedEstimateColor: false } &&
            field is (SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice or SqlPositionNumericField.WorkPrice) &&
            intent.AtomicGroupId is not null && edits.Count >= 2 &&
            edits.All(edit => edit.Original.Identity is { Schema32Fixture: true, ParentId: null, ComponentNumeric: false });
        // A prepared EstimateSame literal uses the existing post-journal
        // group/physical-row read, including for no-ops and its own inverse.
        var preparedSaleGroup = preparedGroupMoney && field == SqlPositionNumericField.SalePrice;
        var preparedPurchaseGroup = preparedGroupMoney && field == SqlPositionNumericField.PurchasePrice &&
            edits.Count > SqlPurchasePriceKeyCommand.MaxInteractivePurchaseMembers && intent.Expectations.Contains(new SqlWriteExpectation(
                new(SqlWriteEntity.Contract,edits[0].Original.ContractId,"locked"),SqlWriteValue.From(false))) &&
            (edits.Count > SqlPurchasePriceWriteCommand.MaxPositions || edits.All(e=>SqlPurchasePriceKeyCommand.NativePlanOperand(e.Price.Expected) &&
                SqlPurchasePriceKeyCommand.NativePlanOperand(e.Price.Desired)));
        if(independentEstimateNumericGroup && (!groupedOwnedEstimateFormula || !recordTerminalGroup || !logicalKey ||
            field is not (SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice) ||
            edits.Count>SqlPurchasePriceKeyCommand.MaxInteractivePurchaseMembers && !companyEstimateMaterialGroup && !(edits.Count<=SqlPurchasePriceKeyCommand.MaxPreparedEstimateFifoMembers &&
                (preparedPurchaseGroup && edits.All(e=>SqlPurchasePriceKeyCommand.NativePlanOperand(e.Price.Expected) && SqlPurchasePriceKeyCommand.NativePlanOperand(e.Price.Desired)) || preparedSaleGroup && edits.All(e=>e.Price.Expected.Value is double old && double.IsFinite(old) &&
                    e.Price.Desired.Value is double next && double.IsFinite(next)))) || !intent.Expectations.Contains(terminalGroup!.Evidence)))
            throw new SqlWriteDependencyException("Exact literal or prepared KP price group terminal proof required.");
        if (preparedGroupMoney && (!directFormulaJournalProof || !recordTerminalGroup || !logicalKey || markup || componentNumeric ||
            !preparedPurchaseGroup && field is not (SqlPositionNumericField.SalePrice or SqlPositionNumericField.WorkPrice) ||
            edits.Count is < 2 or > SqlPurchasePriceKeyCommand.MaxOwnedPositions ||
            preparedSaleGroup && edits.Count <= SqlPurchasePriceKeyCommand.MaxInteractivePurchaseMembers ||
            terminalGroup is not { Mode: SqlCostGroupMode.EstimateSame, IsOwnedEstimateColor: false } ||
            intent.AtomicGroupId is null || !intent.Expectations.Contains(terminalGroup.Evidence) ||
            !terminalGroup.PositionIds.SequenceEqual(edits.Select(e => e.Original.PositionId)) ||
            edits.Any(e => e.Original.Identity is not { Schema32Fixture: true, ParentId: null, ComponentNumeric: false }) ||
            intent.Changes.Any(c => c.Target.Field == SqlPositionNumericPolicy.FormulaTarget(field) &&
                (c.Expected.Value is not null || c.Desired.Value is not null))))
            throw new SqlWriteDependencyException("Требуется полная подтверждаемая числовая группа КП.");
        if (terminalGroup is not null && (!logicalKey ||
            !markup && !estimatePriceLike && !groupedOwnedEstimateFormula && !preparedSaleGroup && !preparedPurchaseGroup && !materialsPriceClear && !materialsSaleGroup && !summarySaleGroup &&
            !(field == SqlPositionNumericField.PurchasePrice && terminalGroup.IsOwnedMaterials) &&
            !(field is (SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell) && terminalGroup.IsOwnedSummarySupplierWorkCost)))
            throw new ArgumentException("Exact grouped numeric membership evidence required.");
        var componentFormulaJournalProof = directFormulaJournalProof && componentNumeric &&
            field is (SqlPositionNumericField.Quantity or SqlPositionNumericField.PurchasePrice) &&
            edits[0].Original.Identity is { Schema32Fixture: true, ParentId: not null, ComponentNumeric: true };
        if (directFormulaJournalProof && (!recordTerminalGroup || !logicalKey || !hasFormula || markup || materialsPriceClear ||
            !groupedOwnedEstimateFormula && !preparedSaleGroup && !preparedPurchaseGroup && (edits.Count != 1 || terminalGroup is not null || intent.AtomicGroupId is not null ||
                !componentFormulaJournalProof &&
                (componentNumeric || edits[0].Original.Identity is not { Schema32Fixture: true, ParentId: null }))))
            throw new ArgumentException("Exact owned estimate formula or component quantity/purchase plan required.");
        // The ordinary KP editor excludes area summaries and linked roots. An audit or
        // journal trigger can change either role without changing the displayed number.
        var directEstimateRoot = directFormulaJournalProof && !componentNumeric && terminalGroup is null &&
            field is (SqlPositionNumericField.Quantity or SqlPositionNumericField.SalePrice);
        var clipboardPrice = clipboardTargets is not null;
        if (clipboardPrice && (!recordTerminalGroup || !logicalKey || field != SqlPositionNumericField.SalePrice ||
            intent.AtomicGroupId is null || edits.Count < 2 || terminalGroup is not null || markup || materialsPriceClear ||
            directFormulaJournalProof || directAreaClearJournalProof || directMaterialsPrice ||
            !intent.Expectations.Contains(clipboardTargets!.Evidence) ||
            edits.Any(e => e.Original.Identity is not { Schema32Fixture: true, ParentId: null, ComponentNumeric: false })))
            throw new ArgumentException("Exact owned estimate clipboard price package required.");
        var verifyAreaRole = preparedGroupMoney || directEstimateRoot || clipboardPrice || componentNumeric || independentMaterialPriceGroup || independentEstimateNumericGroup ||
            field == SqlPositionNumericField.ManualArea;
        if (directAreaClearJournalProof && (!recordTerminalGroup || !logicalKey || field != SqlPositionNumericField.ManualArea ||
            edits.Count != 1 || terminalGroup is not null || markup || materialsPriceClear ||
            intent.AtomicGroupId is not null ||
            edits[0].Original.Identity is not ({ Schema32Fixture: true, ParentId: null, ComponentNumeric: false } or
                { Schema32Fixture: true, ParentId: not null, ComponentNumeric: true }) ||
            edits[0].Price is not ({ Expected.Value: double, Desired.Value: null } or { Expected.Value: null, Desired.Value: double })))
            throw new ArgumentException("Exact direct owned estimate manual-area clear or its inverse required.");
        var materialPlan = field == SqlPositionNumericField.SalePrice ? intent.Expectations.SingleOrDefault(e =>
            e.Target.Entity == SqlWriteEntity.Position && e.Target.Field == "purchase_price") : null;
        if (materialPlan is not null && (!recordTerminalGroup || !logicalKey || edits.Count != 1 ||
            terminalGroup is not null || markup || componentNumeric || materialsPriceClear || directFormulaJournalProof ||
            intent.AtomicGroupId is not null ||
            edits[0].Original.Identity is not { Schema32Fixture: true, ParentId: null } ||
            materialPlan.Target.Id != edits[0].Original.PositionId ||
            materialPlan.Expected.Value is not double planned || !double.IsFinite(planned)))
            throw new SqlWriteDependencyException("Exact standalone Materials planned markup requires terminal journal proof.");
        var materialFact = intent.Expectations.SingleOrDefault(e =>
            e.Target.Entity == SqlWriteEntity.Procurement && e.Target.Field == "cost_price");
        // Match the exact membership policy used by logical-key validation.
        // Raw purchase-price candidates intentionally retain their narrower legacy contract.
        var requireInEstimate = !hasFormula || intent.Expectations.Any(e =>
            e.Target.Entity == SqlWriteEntity.Position && e.Target.Field == "out_of_kp" &&
            Equals(e.Expected.Value, false));
        var summaryWorkDirect = recordTerminalGroup && logicalKey && requireInEstimate && !markup &&
            field is (SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell) &&
            intent.AtomicGroupId is null && terminalGroup is null && edits.Count == 1 &&
            edits[0].Original.Identity is { Schema32Fixture: true, ParentId: null, ComponentNumeric: false };
        if (recordTerminalGroup && !clipboardPrice && !directMaterialsPrice && materialPlan is null && materialFact is null && !directFormulaJournalProof && !directAreaClearJournalProof && !estimatePriceLike && !materialsPriceClear && !materialsSaleGroup && !summarySaleGroup && !summaryWorkDirect && !independentSummaryMarkup && !(field == SqlPositionNumericField.PurchasePrice && terminalGroup?.IsOwnedMaterials == true) &&
            !(field is (SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell) && terminalGroup?.IsOwnedSummarySupplierWorkCost == true))
            throw new ArgumentException("Exact owned numeric group is required to record here.");
        var exactBefore = hasFormula ? ExactBeforeTemplate.Replace("{{column}}", column) :
            "((p.[" + column + "]=r.bp) OR (p.[" + column + "] IS NULL AND r.bp IS NULL))";
        if (markup) exactBefore += " AND (p.work_cost=r.bc OR (p.work_cost IS NULL AND r.bc IS NULL))";
        var directExisting = directMaterialsPrice && materialFact is not null;
        var nullFact = materialFact is not null && materialFact.Expected.Value is null;
        if (materialFact is not null)
        {
            if (!recordTerminalGroup || !logicalKey || markup || componentNumeric || edits.Count != 1 ||
                (field != SqlPositionNumericField.SalePrice && !(directExisting && nullFact && field == SqlPositionNumericField.PurchasePrice)) ||
                terminalGroup is not null || intent.AtomicGroupId is not null ||
                edits[0].Original.Identity is not { Schema32Fixture: true, ParentId: null } ||
                (nullFact ? materialPlan is null && !directExisting :
                    materialPlan is not null || materialFact.Expected.Value is not double raw || !double.IsFinite(raw)))
                throw new SqlWriteDependencyException("Invalid standalone material actual-cost dependency.");
            exactBefore += " AND EXISTS (SELECT 1 FROM dbo.procurement mf WITH (HOLDLOCK) " +
                "WHERE mf.id=@mf_id AND mf.position_id=p.id AND " + (nullFact
                    ? "mf.cost_price IS NULL)" : "CONVERT(binary(8),mf.cost_price)=CONVERT(binary(8),@mf_cost))");
        }
        if (materialPlan is not null)
        {
            // The identical before-map protects the logical plan key. Protect
            // either the exact existing NULL-fact PK above or the absent key.
            exactBefore += " AND CONVERT(binary(8),p.purchase_price)=CONVERT(binary(8),@mp_cost) " +
                (materialFact is null ? SqlPlainPositionRead.MaterialPlanMarkupProcurementAbsent : "");
        }
        if (summarySaleGroup && !requireInEstimate)
            throw new ArgumentException("Exact owned Summary membership required.");
        if (clipboardPrice && (!requireInEstimate || materialPlan is not null || materialFact is not null))
            throw new ArgumentException("Exact ordinary clipboard membership required.");
        if (directMaterialsPrice && (!recordTerminalGroup || !logicalKey || !requireInEstimate ||
            !hasFormula || componentNumeric || markup || materialsPriceClear || directFormulaJournalProof ||
            directAreaClearJournalProof || terminalGroup is not null || materialPlan is not null ||
            directExisting && !intent.Expectations.Contains(new SqlWriteExpectation(new(SqlWriteEntity.Contract, edits[0].Original.ContractId, "locked"), SqlWriteValue.From(false))) ||
            intent.AtomicGroupId is not null || edits.Count != 1 ||
            field is not (SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice) ||
            edits[0].Original.Identity is not { Schema32Fixture: true, ParentId: null }))
            throw new ArgumentException("Exact owned ordinary Materials root price requires terminal journal proof.");
        using var cmd = new SqlCommand { Connection = connection, Transaction = transaction, CommandTimeout = 30 };
        if(numericOwner is not null)SqlPlainPositionRead.BindCompanyWorkOwner(cmd,numericOwner);
        if (materialFact is not null)
        {
            cmd.Parameters.Add("@mf_id", SqlDbType.BigInt).Value = materialFact.Target.Id;
            if (!nullFact)
                cmd.Parameters.Add("@mf_cost", SqlDbType.Float).Value = materialFact.Expected.Value!;
        }
        if (materialPlan is not null)
            cmd.Parameters.Add("@mp_cost", SqlDbType.Float).Value = materialPlan.Expected.Value!;
        var bulk = edits.Count > SqlPurchasePriceWriteCommand.MaxPositions;
        var sql = new StringBuilder();
        var changedCount = edits.Count(edit => !edit.Price.Expected.Equals(edit.Price.Desired) ||
            !edit.Formulas.Expected.Equals(edit.Formulas.Desired));
        if (bulk)
        {
            if (!logicalKey || !edits[0].Original.Identity.Schema32Fixture)
                throw new SqlWriteDependencyException("Expanded batch requires an owned financial adapter.");
            SqlNumericBatchTransport.Stage(connection, transaction, edits, hasFormula, markup);
            sql.AppendLine("SET NOCOUNT ON; DECLARE @actual TABLE(id bigint PRIMARY KEY,bp float,bf nvarchar(max));");
        }
        else
        {
        sql.Append($"""
            SET NOCOUNT ON;
            DECLARE @requested TABLE(id bigint PRIMARY KEY,bp float,ap float,bf nvarchar(max),af nvarchar(max),
              changed bit NOT NULL,details nvarchar(max),{SqlPlainPositionWriteIdentity.Shape}
            """);
        if (markup) sql.Append(",bc float");
        sql.AppendLine(");");
        sql.AppendLine("DECLARE @actual TABLE(id bigint PRIMARY KEY,bp float,bf nvarchar(max));");
        sql.Append("INSERT @requested(id,bp,ap,bf,af,changed,details,")
            .Append(SqlPlainPositionWriteIdentity.Columns);
        if (markup) sql.Append(",bc");
        sql.Append(") VALUES ");
        changedCount = 0;
        for (var index = 0; index < edits.Count; index++)
        {
            var edit = edits[index];
            var original = edit.Original;
            var price = edit.Price;
            var formulas = edit.Formulas;
            var suffix = index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var changed = !price.Expected.Equals(price.Desired) || !formulas.Expected.Equals(formulas.Desired);
            if (index != 0) sql.Append(',');
            sql.Append("(@id").Append(suffix).Append(",@bp").Append(suffix).Append(",@ap").Append(suffix);
            cmd.Parameters.Add("@id" + suffix, SqlDbType.BigInt).Value = original.PositionId;
            cmd.Parameters.Add("@bp" + suffix, SqlDbType.Float).Value = price.Expected.Value ?? DBNull.Value;
            cmd.Parameters.Add("@ap" + suffix, SqlDbType.Float).Value = price.Desired.Value ?? DBNull.Value;
            if (hasFormula)
            {
                sql.Append(",@bf").Append(suffix).Append(",@af").Append(suffix);
                cmd.Parameters.Add("@bf" + suffix, SqlDbType.NVarChar, -1).Value = formulas.Expected.Value ?? DBNull.Value;
                cmd.Parameters.Add("@af" + suffix, SqlDbType.NVarChar, -1).Value = formulas.Desired.Value ?? DBNull.Value;
            }
            else
            {
                if (formulas.Expected.Value is not null || formulas.Desired.Value is not null)
                    throw new InvalidOperationException("Scalar edit cannot own formula evidence.");
                sql.Append(",NULL,NULL");
            }
            sql.Append(changed ? ",1," : ",0,");
            if (changed)
            {
                changedCount++;
                sql.Append("@details").Append(suffix);
                cmd.Parameters.Add("@details" + suffix, SqlDbType.NVarChar, -1).Value = edit.Details;
            }
            else sql.Append("NULL");
            SqlPlainPositionWriteIdentity.AppendValues(sql, cmd, original.Identity, suffix);
            if (markup)
            {
                sql.Append(",@bc").Append(suffix);
                cmd.Parameters.Add("@bc" + suffix, SqlDbType.Float).Value = original.MarkupCost!.Value ?? DBNull.Value;
            }
            sql.Append(')');
        }
        sql.AppendLine(";");
        }
        // Only this journal-owning path needs to replay the bounded input
        // parameters in a later batch; the original OUTPUT proof stays in place.
        var verifyUnchangedSummary = recordTerminalGroup && terminalGroup?.IsOwnedSummarySupplierWorkCost == true;
        var verifyUnchangedEstimatePrice = recordTerminalGroup && estimatePriceLike;
        // A wholly unchanged Materials plan-price group still writes its
        // journal. Bind every hidden member and native value after that write.
        var verifyUnchangedMaterialsPurchase = recordTerminalGroup &&
            field == SqlPositionNumericField.PurchasePrice && terminalGroup?.IsOwnedMaterials == true;
        var terminalInput = recordTerminalGroup && (directMaterialsPrice || changedCount > 0 || verifyUnchangedSummary || verifyUnchangedEstimatePrice
            || verifyUnchangedMaterialsPurchase || materialsPriceClear || materialsSaleGroup || summarySaleGroup || summaryWorkDirect || independentSummaryMarkup || clipboardPrice || materialPlan is not null ||
            materialFact is not null || directFormulaJournalProof)
            ? sql.ToString() : null;
        if (changedCount > 0)
        {
            sql.Append("UPDATE p SET [").Append(column).Append("]=r.ap")
                .Append(hasFormula ? ",formulas=r.af " : " ")
                .Append("OUTPUT inserted.id,deleted.[").Append(column)
                .Append(hasFormula ? "],deleted.formulas INTO @actual " : "],NULL INTO @actual ")
                .Append("FROM dbo.positions p JOIN @requested r ON r.id=p.id WHERE r.changed=1 AND ")
                .Append(exactBefore).AppendLine(";");
            sql.AppendLine("IF @@ROWCOUNT<>@changed_count THROW 51007,'Guarded numeric target changed',1;");
            cmd.Parameters.Add("@changed_count", SqlDbType.Int).Value = changedCount;
        }
        if (changedCount < edits.Count)
        {
            sql.Append("INSERT @actual SELECT p.id,p.[").Append(column)
                .Append(hasFormula ? "],p.formulas FROM dbo.positions p " : "],NULL FROM dbo.positions p ")
                .Append("JOIN @requested r ON r.id=p.id WHERE r.changed=0 AND ").Append(exactBefore).AppendLine(";");
        }
        sql.AppendLine("IF (SELECT COUNT(*) FROM @actual)<>@expected_count THROW 51007,'Guarded numeric target changed',1;");
        cmd.Parameters.Add("@expected_count", SqlDbType.Int).Value = edits.Count;
        if (changedCount > 0)
        {
            cmd.Parameters.Add("@ts", SqlDbType.DateTime2).Value = DateTime.Now;
            cmd.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
            sql.AppendLine("""
                INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id)
                SELECT @ts,@user,N'position',r.id,N'update',r.details,r.contract_id,r.object_id
                FROM @requested r WHERE r.changed=1 ORDER BY r.id OFFSET 0 ROWS;
                IF @@ROWCOUNT<>@changed_count THROW 51007,'Guarded numeric audit incomplete',1;
                """);
        }
        // The exact deleted price/map come from OUTPUT. Read the persisted
        // price and complete physical map only after all business/audit triggers.
        // A missing row or any changed formula key fails the existing receipt
        // validation, so no false acknowledgement or inverse can be recorded.
        var finalReadStart = sql.Length;
        sql.Append("SELECT a.id,a.bp,p.[").Append(column).Append("],a.bf,")
            .Append(hasFormula ? "p.formulas" : "CAST(NULL AS nvarchar(max))");
        if (markup) sql.Append(",p.work_cost");
        if (materialFact is not null) sql.Append(",mf.cost_price,p.extra_json");
        if (materialPlan is not null) sql.Append(materialFact is null ? ",p.purchase_price,p.extra_json" : ",p.purchase_price");
        // Manual area is valid only on a nonsummary row. OUTPUT and the
        // identity join cannot establish that extra_json still has that role.
        if (verifyAreaRole) sql.Append(",p.extra_json");
        if (clipboardPrice) sql.Append(",p.system_id,sy.contract_id,c.object_id");
        if (componentNumeric && (field is SqlPositionNumericField.Quantity or SqlPositionNumericField.ManualArea))
            sql.Append(',').Append(SqlPlainPositionRead.ComponentParentExtra);
        // A displayed price-like group requires an unsigned contract even
        // for purchase prices (ordinary individual purchase edits do not).
        // Reuse the intent's exact permission in the same post-audit SELECT.
        var requireUnsigned = SqlPositionNumericPolicy.RequiresUnsigned(field) ||
            intent.Expectations.Any(e => e.Target.Entity == SqlWriteEntity.Contract &&
                e.Target.Field == "locked" && Equals(e.Expected.Value, false));
        sql.Append(" FROM @actual a ").Append(SqlPlainPositionWriteIdentity.FinalJoin(requireInEstimate,
            requireUnsigned, edits[0].Original.Identity.Schema32Fixture,companyWorkOwner:numericOwner is not null));
        if (materialFact is not null)
            sql.Append(" INNER JOIN dbo.procurement mf WITH (HOLDLOCK) ON mf.id=@mf_id AND mf.position_id=p.id");
        if (materialFact is not null)
            sql.Append(" WHERE 1=1 ").Append(!nullFact ? SqlPlainPositionRead.MaterialFactMarkupReceiptEligibility :
                SqlPlainPositionRead.MaterialNullFactPlanReceiptEligibility);
        else if (materialPlan is not null)
            sql.Append(" WHERE 1=1 ").Append(SqlPlainPositionRead.MaterialPlanMarkupReceiptEligibility);
        else if(independentMaterialPriceGroup)
            sql.Append(" WHERE 1=1 ").Append(SqlPlainPositionRead.IndependentMaterialPriceReceiptEligibility(field));
        else if (terminalGroup?.IsOwnedSummarySupplierWorkCost == true)
            sql.Append(" WHERE 1=1 ").Append(SqlPlainPositionRead.IndependentSummaryWorkReceiptEligibility);
        else if (independentSummaryMarkup || summaryWorkDirect || summarySaleGroup && field is (SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell))
            sql.Append(" WHERE 1=1 ").Append(SqlPlainPositionRead.IndependentSummaryWorkReceiptEligibility);
        else if (preparedPurchaseGroup || preparedSaleGroup || summarySaleGroup || directEstimateRoot || clipboardPrice || materialsPriceClear && terminalGroup is null)
            sql.Append(" WHERE 1=1 ").Append(SqlPlainPositionRead.PlainOwnedRootReceiptEligibility);
        else if (directMaterialsPrice)
            sql.Append(" WHERE 1=1 ").Append(SqlPlainPositionRead.PlainOwnedRootMarkerReceiptEligibility);
        else if (field == SqlPositionNumericField.ManualArea && !componentNumeric)
            sql.Append(" WHERE 1=1 ").Append(SqlPlainPositionRead.ManualAreaReceiptEligibility);
        else if (groupedOwnedEstimateFormula)
            sql.Append(field == SqlPositionNumericField.WorkPrice
                ? " WHERE c.smr_mode COLLATE Latin1_General_100_BIN2=N'pos' AND DATALENGTH(c.smr_mode)=DATALENGTH(N'pos') "
                : " WHERE 1=1 ").Append(SqlPlainPositionRead.PlainOwnedRootReceiptEligibility);
        else if (componentNumeric)
            sql.Append(" WHERE 1=1 ").Append(SqlPlainPositionRead.CostTextReceiptEligibility);
        sql.AppendLine(" ORDER BY a.id;");
        // Reuse the existing membership decoder after the last write. For
        // journal-owning routes, this query belongs in the post-journal batch.
        var verifyTerminalGroup = terminalGroup is not null && changedCount > 0 ||
            verifyUnchangedSummary || verifyUnchangedEstimatePrice || verifyUnchangedMaterialsPurchase || materialsSaleGroup || summarySaleGroup || summaryWorkDirect || independentSummaryMarkup;
        var finalRead = terminalInput is not null ? sql.ToString(finalReadStart, sql.Length - finalReadStart) : null;
        var groupInBusinessBatch = verifyTerminalGroup && terminalInput is null && terminalGroup is not null;
        if (groupInBusinessBatch) sql.AppendLine(terminalGroup!.BindCurrent(cmd));
        var preimageOnly = directMaterialsPrice || directEstimateRoot || directAreaClearJournalProof || materialFact is not null || componentFormulaJournalProof || summarySaleGroup || companyEstimateMaterialGroup || summaryWorkDirect || independentSummaryMarkup || clipboardPrice;
        var exactPreimageFormula = directMaterialsPrice || directEstimateRoot || materialFact is not null || componentFormulaJournalProof || (summarySaleGroup || companyEstimateMaterialGroup) && hasFormula || clipboardPrice;
        if (preimageOnly)
        {
            // Prove exact OUTPUT (including no-op inputs) without a redundant
            // persisted-row read. finalRead validates the postimage after Record.
            sql.Length = finalReadStart;
            if ((summarySaleGroup || companyEstimateMaterialGroup) && hasFormula || clipboardPrice) sql.AppendLine("SELECT id,bp,bf FROM @actual ORDER BY id;");
            else if (exactPreimageFormula) sql.AppendLine("SELECT id,bp,bf FROM @actual;");
            else if (summarySaleGroup || independentSummaryMarkup) sql.AppendLine("SELECT id,bp FROM @actual ORDER BY id;");
            else sql.AppendLine("SELECT id,bp FROM @actual;");
        }
        cmd.CommandText = bulk ? sql.ToString().Replace("@requested", SqlNumericBatchTransport.TableName) : sql.ToString();
        SqlWriteReceipt receipt;
        using (var reader = cmd.ExecuteReader())
        {
            if (preimageOnly)
            {
                InvalidDataException WrongPreimage() => new(directMaterialsPrice ? "Unexpected Materials root price preimage." :
                    directEstimateRoot ? "Unexpected estimate numeric preimage." :
                    summarySaleGroup || summaryWorkDirect || independentSummaryMarkup ? "Unexpected Summary price preimage." :
                    clipboardPrice ? "Unexpected clipboard price preimage." :
                    componentFormulaJournalProof ? "Unexpected component numeric preimage." :
                    exactPreimageFormula ? "Unexpected materials fact-markup preimage." : "Unexpected manual-area preimage.");
                var witness = new SqlNativeValueWitness(bufferedSqlText: exactPreimageFormula);
                if (reader.FieldCount != (exactPreimageFormula ? 3 : 2)) throw WrongPreimage();
                foreach (var edit in edits)
                {
                    var change = edit.Price;
                    if (!reader.Read() || reader.GetInt64(0) != change.Target.Id ||
                        !witness.Matches(reader, 1, change.Expected) ||
                        exactPreimageFormula && !witness.Matches(reader, 2, edit.Formulas.Expected))
                        throw WrongPreimage();
                }
                if (reader.Read() || reader.NextResult()) throw WrongPreimage();
                receipt = new SqlWriteReceipt(intent, intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
            }
            else
                receipt = new SqlWriteReceipt(intent, Actual(reader, groupInBusinessBatch));
        }

        if (recordTerminalGroup)
        {
            SqlWriteReceiptStore.Record(connection, transaction, intent, receipt);
            if (terminalInput is not null)
            {
                // Receipt construction needs OUTPUT evidence before recording.
                // One later batch verifies actual price/map/owner and the
                // complete selector after the provisional journal.
                var replay = terminalInput + "INSERT @actual SELECT id,bp,bf FROM @requested;";
                cmd.CommandText = terminalGroup is null ? replay + finalRead :
                    replay + finalRead + terminalGroup!.BindCurrent(cmd);
                if (bulk) cmd.CommandText = cmd.CommandText.Replace("@requested", SqlNumericBatchTransport.TableName);
                using var reader = cmd.ExecuteReader();
                var terminal = terminalGroup is null ? Actual(reader, verifyGroup: false) : Actual(reader, verifyGroup: true);
                foreach (var _ in terminal) { }
            }
        }
        return receipt;

        IEnumerable<SqlWriteAppliedChange> Actual(SqlDataReader reader, bool verifyGroup)
        {
            var witness = new SqlNativeValueWitness(bufferedSqlText: true);
            var areaBudget = verifyAreaRole || materialFact is not null || materialPlan is not null
                ? new SqlFeedProjectionBudget() : null;
            var actualClipboard = clipboardPrice ? new SqlClipboardPriceTargets.Member[edits.Count] : null;
            if (actualClipboard is not null && reader.FieldCount != 9)
                throw new InvalidDataException("Unexpected clipboard price result shape.");
            var index = 0;
            while (reader.Read())
            {
                var id = reader.GetInt64(0);
                if (index >= edits.Count || edits[index].Original.PositionId != id)
                    throw new InvalidDataException("Unexpected numeric row or order.");
                var edit = edits[index++];
                var beforePrice = edit.Price.Expected;
                var afterPrice = edit.Price.Desired;
                var beforeMap = edit.Formulas.Expected;
                var afterMap = edit.Formulas.Desired;
                // Even logical receipts require exact physical SQL evidence, including
                // the other formula keys which must survive this atomic mutation.
                if (!witness.Matches(reader, 1, beforePrice) || !witness.Matches(reader, 2, afterPrice) ||
                    !witness.Matches(reader, 3, beforeMap) || !witness.Matches(reader, 4, afterMap) ||
                    markup && !witness.Matches(reader, 5, edit.Original.MarkupCost!) ||
                    materialFact is not null && !witness.Matches(reader, 5, materialFact.Expected) ||
                    materialPlan is not null && (materialFact is null
                        ? !witness.Matches(reader, 5, materialPlan.Expected)
                        : !witness.Matches(reader, 7, materialPlan.Expected)))
                    throw new InvalidDataException("Physical numeric evidence mismatch.");
                if ((materialFact is not null || materialPlan is not null) && !SqlPurchasePriceOriginal.IsPlainManualArea(reader, 6, areaBudget!))
                    throw new InvalidDataException("Material markup no longer targets a standalone material.");
                if (areaBudget is not null &&
                    (preparedGroupMoney || directEstimateRoot || clipboardPrice || independentMaterialPriceGroup || independentEstimateNumericGroup || field == SqlPositionNumericField.ManualArea || edit.Original.Identity.ComponentNumeric) &&
                    (!SqlPurchasePriceOriginal.IsPlainManualArea(reader, 5, areaBudget) ||
                     edit.Original.Identity.ComponentNumeric &&
                     (field is SqlPositionNumericField.Quantity or SqlPositionNumericField.ManualArea) &&
                     !SqlPurchasePriceOriginal.IsPlainManualArea(reader, 6, areaBudget)))
                    throw new InvalidDataException(!componentNumeric
                        ? "Estimate row became an area summary." : "Area row or component parent became a summary.");
                if (actualClipboard is not null)
                    actualClipboard[index - 1] = SqlClipboardPriceTargets.Member.FromNative(reader, id, firstOwnerOrdinal: 6);
                if (hasFormula)
                {
                    if (logicalKey)
                        yield return new(new(SqlWriteEntity.Position, id, SqlPositionNumericPolicy.FormulaTarget(field)),
                            SqlFormulaKeyEvidence.Read(beforeMap, column), SqlFormulaKeyEvidence.Read(afterMap, column));
                    else
                        yield return new(new(SqlWriteEntity.Position, id, "formulas"), beforeMap, afterMap);
                }
                yield return new(new(SqlWriteEntity.Position, id, column), beforePrice, afterPrice);
            }
            if (index != edits.Count) throw new InvalidDataException("Unexpected numeric evidence.");
            if (actualClipboard is not null) clipboardTargets!.RequireCurrent(actualClipboard);
            if (verifyGroup)
            {
                if (!reader.NextResult()) throw new InvalidDataException("Missing terminal numeric group membership.");
                terminalGroup!.ReadCurrentResult(reader);
            }
            else if (reader.NextResult()) throw new InvalidDataException("Unexpected numeric evidence.");
        }
    }
}
