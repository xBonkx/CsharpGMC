using System.Text.Json.Nodes;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlScopedPurchasePriceTests
{
    [Theory]
    [InlineData(SqlPositionNumericField.PurchasePrice, null, null, "125,50", 125.5d)]
    [InlineData(SqlPositionNumericField.PurchasePrice, 0d, null, "125,50", 125.5d)]
    [InlineData(SqlPositionNumericField.PurchasePrice, 23.125d, null, "125,50", 125.5d)]
    [InlineData(SqlPositionNumericField.SalePrice, null, null, "125,50", 125.5d)]
    [InlineData(SqlPositionNumericField.SalePrice, 0d, 0d, "125,50", 125.5d)]
    [InlineData(SqlPositionNumericField.SalePrice, 23.125d, 12.5d, "125,50", 125.5d)]
    [InlineData(SqlPositionNumericField.PurchasePrice, 23.125d, null, "", null)]
    [InlineData(SqlPositionNumericField.PurchasePrice, 0d, null, "", null)]
    [InlineData(SqlPositionNumericField.PurchasePrice, null, null, "", null)]
    public void DirectExistingProcurementPriceKeepsTypedWitnessAcrossOwnInverse(SqlPositionNumericField field,
        double? before, double? actual, string replacement, double? expected)
    {
        var native = (SqlNoteWriteBaseline)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string key, object x) => typeof(SqlNoteWriteBaseline).GetField($"<{key}>k__BackingField",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(native,x);
        Set(nameof(native.Schema32Fixture),true); Set(nameof(native.ProtocolEpoch),Guid.NewGuid());
        Set(nameof(native.ContractId),12L); Set(nameof(native.ObjectId),13L); Set(nameof(native.SystemId),14L);
        Set(nameof(native.PositionId),15L); Set(nameof(native.Field),"note"); Set(nameof(native.Name),SqlWriteValue.From("Фланец"));
        Set(nameof(native.Unit),SqlWriteValue.From("шт")); Set(nameof(native.Form),SqlWriteValue.From(""));
        Set(nameof(native.CatalogId),SqlWriteValue.From(null));
        var input = new SqlScopedNumericCell(native,field,SqlWriteValue.From(before), SqlWriteValue.From("\"2+2\""));
        var fact=new SqlProcurementFieldOriginal(native,57,SqlProcurementField.FactCost,SqlWriteValue.From(actual),null);
        var nonce=Guid.NewGuid().ToString("N"); var session=Guid.NewGuid();
        var c=SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(nonce,input,Guid.NewGuid(),session,replacement,fact);
        SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand command) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(x => new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired))));
        var applied=Confirm(c); var undo=c.CreateInverse(session,applied,Guid.NewGuid());
        var redo=undo.CreateInverse(session,Confirm(undo),Guid.NewGuid());
        var col=SqlPositionNumericPolicy.Column(field);
        foreach (var command in new[]{c,undo,redo})
        {
            Assert.True(command.HasMaterialFactMarkupDependency && command.RequiresOwnedMaterialsJournalProof);
            Assert.Contains(new SqlWriteExpectation(fact.Target("cost_price"),fact.Value),command.Intent.Expectations);
            Assert.Contains(new SqlWriteExpectation(new(SqlWriteEntity.Contract,12,"locked"),SqlWriteValue.From(false)),command.Intent.Expectations);
            Assert.Equal(new[]{"formula_"+col,col},command.Intent.Changes.Select(x=>x.Target.Field));
            Assert.DoesNotContain(command.Intent.Expectations,e=>e.Target.Field is "qty" or "formula_qty");
            Assert.Throws<InvalidOperationException>(()=>command.Apply(null!,null!,command.Intent));
        }
        Assert.Equal(SqlWriteValue.From(expected),c.Intent.Changes.Single(x=>x.Target.Field==col).Desired);
        Assert.Null(c.Intent.Changes.Single(x=>x.Target.Field=="formula_"+col).Desired.Value);
        Assert.Equal(input.Value,undo.Intent.Changes.Single(x=>x.Target.Field==col).Desired);
        Assert.Equal(input.FormulaEvidence,undo.Intent.Changes.Single(x=>x.Target.Field=="formula_"+col).Desired);
        Assert.Equal(c.Intent.Changes.ToArray(),redo.Intent.Changes.ToArray());
        var sale=new SqlPurchasePriceOriginal(native,SqlWriteValue.From(expected),SqlWriteValue.From("{}"),SqlPositionNumericField.SalePrice);
        var current=new SqlPlainPositionRead.MaterialFactMarkupOriginal(sale,57, fact.Value);
        c.RequireMaterialFactMarkupEvidence(current);
        Assert.Throws<SqlWriteDependencyException>(()=>c.RequireMaterialFactMarkupEvidence(current with {ProcurementId=58}));
        Assert.Throws<SqlWriteDependencyException>(()=>c.RequireMaterialFactMarkupEvidence(current with {Actual=SqlWriteValue.From(actual is null ? 0d : (double?)null)}));
        Assert.Throws<InvalidOperationException>(()=>c.CreateInverse(Guid.NewGuid(),applied,Guid.NewGuid()));
        var accepted = new SqlScopedNumericCell(native,field,SqlWriteValue.From(expected),SqlWriteValue.From(null));
        Assert.True(c.MatchesDirectMaterialsPublication(applied.Receipt!,accepted,fact));
        Assert.False(c.MatchesDirectMaterialsPublication(applied.Receipt!,input,fact));
        Assert.True(undo.MatchesDirectMaterialsPublication(Confirm(undo).Receipt!,input,fact));
        // A later peer qty formula from the current physical map must survive our inverse.
        var currentMap = SqlWriteValue.From("""{"qty":"7*3"}""");
        var inverseKey = undo.Intent.Changes.Single(x => x.Target.Field == "formula_"+col);
        var inverseMap = SqlFormulaKeyEvidence.Patch(currentMap,col,inverseKey.Expected,inverseKey.Desired);
        Assert.Equal(SqlFormulaKeyEvidence.Read(currentMap,"qty"),SqlFormulaKeyEvidence.Read(inverseMap,"qty"));
        Assert.Equal(input.FormulaEvidence,SqlFormulaKeyEvidence.Read(inverseMap,col));
        Assert.Throws<InvalidOperationException>(()=>c.CreateInverse(session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        var replaced = new SqlProcurementFieldOriginal(native,58,SqlProcurementField.FactCost,fact.Value,null);
        Assert.False(c.MatchesDirectMaterialsPublication(applied.Receipt!,accepted,replaced));
        if (field == SqlPositionNumericField.PurchasePrice)
        {
            var realZeroFact = new SqlProcurementFieldOriginal(native,57,SqlProcurementField.FactCost,SqlWriteValue.From(0d),null);
            Assert.Throws<SqlWriteDependencyException>(()=>SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(
                nonce,input,Guid.NewGuid(),session,replacement,realZeroFact));
        }
    }


    [Theory]
    [InlineData(SqlPositionNumericField.SalePrice, "null-with-formula")]
    [InlineData(SqlPositionNumericField.PurchasePrice, "null-with-formula")]
    [InlineData(SqlPositionNumericField.SalePrice, "native-float")]
    [InlineData(SqlPositionNumericField.PurchasePrice, "native-float")]
    [InlineData(SqlPositionNumericField.SalePrice, "all-no-op")]
    [InlineData(SqlPositionNumericField.PurchasePrice, "all-no-op")]
    public void DirectOrdinaryMaterialsPricesKeepTheSameExactIntentAndRequireTerminalProofThroughHistory(
        SqlPositionNumericField field, string originalForm)
    {
        var identity = (SqlNoteWriteBaseline)System.Runtime.CompilerServices.RuntimeHelpers
            .GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string property, object value) => typeof(SqlNoteWriteBaseline)
            .GetField($"<{property}>k__BackingField", System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic)!.SetValue(identity, value);
        Set(nameof(identity.Schema32Fixture), true);
        Set(nameof(identity.ProtocolEpoch), Guid.NewGuid());
        Set(nameof(identity.ContractId), 12L);
        Set(nameof(identity.ObjectId), 13L);
        Set(nameof(identity.SystemId), 14L);
        Set(nameof(identity.PositionId), 15L);
        Set(nameof(identity.Field), "note");
        Set(nameof(identity.Name), SqlWriteValue.From("Фланец"));
        Set(nameof(identity.Unit), SqlWriteValue.From("шт"));
        Set(nameof(identity.CatalogId), SqlWriteValue.From(null));
        Set(nameof(identity.Form), SqlWriteValue.From(""));
        var noop = originalForm == "all-no-op";
        var column = SqlPositionNumericPolicy.Column(field);
        var value = SqlWriteValue.From(originalForm switch
        {
            "null-with-formula" => (double?)null,
            "native-float" => Math.BitIncrement(100d),
            _ => 44.25d
        });
        var formula = SqlWriteValue.From(noop ? null : "\"=50*2\"");
        var original = new SqlScopedNumericCell(identity, field, value, formula);
        var session = Guid.NewGuid();
        var op = Guid.NewGuid();
        var nonce = Guid.NewGuid().ToString("N");
        var previous = SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce, original, op, session, "44.25", requireInEstimate: true);
        var command = SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(nonce, original, op, session, "44.25");
        Assert.False(previous.RequiresOwnedMaterialsJournalProof);
        Assert.Equal(previous.Intent.RequestFingerprint, command.Intent.RequestFingerprint);
        Assert.Equal(previous.PrepareScope(previous.Intent).Requests.ToArray(),
            SqlWriteExecutor.Prepare(command.Intent, command).DomainScope.Requests.ToArray());
        Assert.Equal(new[] { "formula_" + column, column }, command.Intent.Changes.Select(c => c.Target.Field));
        Assert.Equal(noop, command.Intent.Changes.All(c => c.Expected.Equals(c.Desired)));
        void RequiresProof(SqlPurchasePriceKeyCommand candidate)
        {
            Assert.True(candidate.RequiresOwnedMaterialsJournalProof);
            Assert.False(candidate.RequiresOwnedFormulaCreationJournalProof);
            Assert.Throws<InvalidOperationException>(() => candidate.Apply(null!, null!, candidate.Intent));
        }
        RequiresProof(command);
        SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand candidate) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(candidate.Intent, candidate.Intent.Changes.Select(c =>
                new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        var confirmed = Confirm(command);
        var next = command.CreateNextConfirmed(session, confirmed, Guid.NewGuid(), "46");
        RequiresProof(next);
        Assert.Equal(44.25d, next.Intent.Changes.Single(c => c.Target.Field == column).Expected.Value);
        Assert.Throws<InvalidOperationException>(() => command.CreateNextConfirmed(Guid.NewGuid(), confirmed, Guid.NewGuid(), "46"));
        var exact = new Dictionary<(long Id, string Field), SqlScopedNumericCell>
        { [(15, column)] = new(identity, field, SqlWriteValue.From(44.25d), SqlWriteValue.From(null)) };
        Assert.True(command.MatchesOwnedReadback(confirmed.Receipt!, exact));
        exact[(15,column)] = new(identity, field, SqlWriteValue.From(Math.BitIncrement(44.25d)), SqlWriteValue.From(null));
        Assert.False(command.MatchesOwnedReadback(confirmed.Receipt!, exact));
        if (noop)
        {
            Assert.Throws<InvalidOperationException>(() => command.CreateInverse(session, confirmed, Guid.NewGuid()));
            return;
        }
        var undo = command.CreateInverse(session, confirmed, Guid.NewGuid());
        var redo = undo.CreateInverse(session, Confirm(undo), Guid.NewGuid());
        RequiresProof(undo);
        RequiresProof(redo);
        Assert.Equal(value, undo.Intent.Changes.Single(c => c.Target.Field == column).Desired);
        Assert.Equal(formula, undo.Intent.Changes.Single(c => c.Target.Field == "formula_" + column).Desired);
        Assert.Equal(command.Intent.Changes.ToArray(), redo.Intent.Changes.ToArray());
        var quantity = new SqlScopedNumericCell(identity, SqlPositionNumericField.Quantity, value, formula);
        Assert.Throws<ArgumentException>(() => SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(
            nonce, quantity, Guid.NewGuid(), session, "2"));
        Set(nameof(identity.ParentId), 29L);
        Set(nameof(identity.ComponentNumeric), true);
        var component = new SqlScopedNumericCell(identity, SqlPositionNumericField.PurchasePrice, value, formula);
        Assert.Throws<ArgumentException>(() => SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(
            nonce, component, Guid.NewGuid(), session, "2"));
    }

    [Theory]
    [InlineData("null-with-formula")]
    [InlineData("native-float")]
    [InlineData("all-no-op")]
    public void FilteredSummarySameSaleOwnsNativePriceAndFormulaButNotHiddenTargets(string form)
    {
        var epoch=Guid.NewGuid();
        var native=(SqlNoteWriteBaseline)System.Runtime.CompilerServices.RuntimeHelpers
            .GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string property,object value)=>typeof(SqlNoteWriteBaseline)
            .GetField($"<{property}>k__BackingField",System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(native,value);
        Set(nameof(native.Schema32Fixture),true);
        Set(nameof(native.ProtocolEpoch),epoch);
        Set(nameof(native.ContractId),12L);
        Set(nameof(native.ObjectId),13L);
        Set(nameof(native.SystemId),14L);
        Set(nameof(native.PositionId),15L);
        Set(nameof(native.Field),"note");
        Set(nameof(native.Name),SqlWriteValue.From("Фланец"));
        Set(nameof(native.Unit),SqlWriteValue.From("шт"));
        Set(nameof(native.CatalogId),SqlWriteValue.From(null));
        Set(nameof(native.Form),SqlWriteValue.From(""));
        var value=SqlWriteValue.From(form switch { "null-with-formula" => (double?)null,
            "native-float" => Math.BitIncrement(100d), _ => 44.25d });
        var formula=SqlFormulaKeyEvidence.Read(SqlWriteValue.From(form=="all-no-op" ?
            "{\"qty\":\"=3*4\"}" : "{\"qty\":\"=3*4\",\"price\":\"=50*2\"}"),"price");
        var cell=new SqlScopedNumericCell(native,SqlPositionNumericField.SalePrice,value,formula);
        var full=SqlCostGroupOriginal.FromOwnedSummary([cell],SqlCostGroupMode.Same,name:"ФЛАНЕЦ",unit:"шт",fullGroupIds:[16,15]);
        var differentHidden=SqlCostGroupOriginal.FromOwnedSummary([cell],SqlCostGroupMode.Same,name:"ФЛАНЕЦ",unit:"шт",fullGroupIds:[15,19]);
        Assert.NotEqual(full.Evidence,differentHidden.Evidence);
        var nonce=Guid.NewGuid().ToString("N");
        var session=Guid.NewGuid();
        var inputs=new Dictionary<long,string>{{15,"44.25"}};
        var command=SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce,[cell],Guid.NewGuid(),session,
            inputs,Guid.NewGuid(),full,requireInEstimate:true);
        Assert.True(command.RequiresOwnedSummarySaleJournalProof);
        Assert.False(command.IsOwnedSummarySupplierWorkCost || command.RequiresOwnedMaterialsJournalProof);
        Assert.False(SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,cell,Guid.NewGuid(),session,"44.25",
            requireInEstimate:true).RequiresOwnedSummarySaleJournalProof);
        Assert.False(SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce,[cell],Guid.NewGuid(),session,inputs,Guid.NewGuid(),
            SqlCostGroupOriginal.FromOwnedSummary([cell],SqlCostGroupMode.Supplier,supplier:"",fullGroupIds:[15,16]),
            requireInEstimate:true).RequiresOwnedSummarySaleJournalProof);
        Assert.Equal(15L,Assert.Single(command.PositionIds));
        Assert.Contains(full.Evidence,command.Intent.Expectations);
        Assert.All(command.Intent.Changes,change=>Assert.Equal(15L,change.Target.Id));
        Assert.Equal(value,command.Intent.Changes.Single(c=>c.Target.Field=="price").Expected);
        Assert.Equal(44.25d,command.Intent.Changes.Single(c=>c.Target.Field=="price").Desired.Value);
        Assert.Equal(formula,command.Intent.Changes.Single(c=>c.Target.Field=="formula_price").Expected);
        Assert.Throws<InvalidOperationException>(()=>command.Apply(null!,null!,command.Intent));
        SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand write)=>new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(write.Intent,write.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        var confirmed=Confirm(command);
        var readback=new Dictionary<(long Id,string Field),SqlScopedNumericCell>
        {
            [(15,"price")]=new(native,SqlPositionNumericField.SalePrice,SqlWriteValue.From(44.25d),SqlWriteValue.From(null)),
            [(15,"qty")]=new(native,SqlPositionNumericField.Quantity,SqlWriteValue.From(7d),SqlWriteValue.From(null))
        };
        Assert.True(command.MatchesOwnedReadback(confirmed.Receipt!,readback));
        readback[(15,"price")]=new(native,SqlPositionNumericField.SalePrice,SqlWriteValue.From(Math.BitIncrement(44.25d)),SqlWriteValue.From(null));
        Assert.False(command.MatchesOwnedReadback(confirmed.Receipt!,readback));
        if(form=="all-no-op")
        {
            Assert.All(command.Intent.Changes,change=>Assert.Equal(change.Expected,change.Desired));
            return;
        }
        var undo=command.CreateInverse(session,confirmed,Guid.NewGuid());
        var redo=undo.CreateInverse(session,Confirm(undo),Guid.NewGuid());
        Assert.True(undo.RequiresOwnedSummarySaleJournalProof && redo.RequiresOwnedSummarySaleJournalProof);
        Assert.Contains(full.Evidence,undo.Intent.Expectations);
        Assert.All(undo.Intent.Changes,change=>Assert.Equal(15L,change.Target.Id));
        Assert.Equal(value,undo.Intent.Changes.Single(c=>c.Target.Field=="price").Desired);
        Assert.Equal(formula,undo.Intent.Changes.Single(c=>c.Target.Field=="formula_price").Desired);
        Assert.Equal(command.Intent.Changes.ToArray(),redo.Intent.Changes.ToArray());
    }

    [Fact]
    public void SupplierWorkWithInvoiceFactUsesExactNativeMembersButIndependentWorkValuesInEveryPhase()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core")))
            root = root.Parent;
        Assert.NotNull(root);
        string Read(string path) => File.ReadAllText(Path.Combine(root!.FullName, "src", path));
        var witness = Read("GmcSmeta.Core/Db/SqlServerCostSummary.Read.cs");
        Assert.Contains("NativeInvoiceFact=reader.IsDBNull(11)?null:reader.GetDouble(11)", witness);
        var feed = Read("GmcSmeta.App/EstimateView.ScopedSummaryFeed.cs");
        Assert.Contains("allowProcurementFact: factKeys.Length != 0", feed);
        Assert.Contains("SqlServerCostSummary.SummarySupplierWorkTargets(summary,suppliers,contract,locked,enabledKinds)", feed);
        Assert.Contains("SqlNoteWriteBaseline.MaxRefreshPositions - keys.Length", witness);
        Assert.Contains("if (factKeys.Length > remaining) factKeys = [];", witness);
        Assert.Contains("strictOpeningPrefix: keys.Length != 0 && factKeys.Length != 0 ? keys.Length : null", feed);
        Assert.Contains("catch (SqlWriteDependencyException) when (factKeys.Length != 0)", feed);
        Assert.Contains("conn, tx, keys, token, new SqlFeedProjectionBudget(), allowIneligible: true);", feed);
        var ui = Read("GmcSmeta.App/EstimateView.CostSummary.cs");
        // 69c1f63fc preserves the opening fact budget but deliberately detaches
        // independent Work inputs from cost_price/source. Membership is exact
        // native procurement/supplier id in both directions, not the fact amount.
        var members = ui[ui.IndexOf("private static IReadOnlyDictionary<long, SqlCostGroupOriginal.SummarySupplierMember>? BuildSummarySupplierWorkMembers(", StringComparison.Ordinal)..ui.IndexOf("private static bool IsScopedSummarySupplierMarkup", StringComparison.Ordinal)];
        Assert.Contains("!entry.ProcurementIdentityKnown || entry.NativeProcurementId is <=0",members);
        Assert.Contains("entry.NativeCostValues is not {SupplierKnown:true} native",members);
        Assert.Contains("supplier.Length==0 ? native.SupplierId is not null : entry.NativeProcurementId is not >0 || native.SupplierId is not >0",members);
        Assert.Contains("number.Identity.ObjectId!=first.Identity.ObjectId",members);
        Assert.Contains("number.Identity.ProtocolEpoch!=first.Identity.ProtocolEpoch || number.Identity.NumericOwner!=first.Identity.NumericOwner",members);
        Assert.Contains("number.Identity.SystemId!=entry.SystemId",members);
        Assert.Contains("!native.MatchesBefore(field,number.Value) || number.FormulaEvidence.Value is not null",members);
        Assert.Contains("!full.TryAdd(entry.Id,new(entry.NativeProcurementId,native.SupplierId))",members);
        Assert.Contains("full.Values.Select(member=>member.SupplierId).Distinct().Count()==1",members);
        Assert.Contains("memberIds.All(full.ContainsKey)", members);
        Assert.DoesNotContain("NativeInvoiceFact", members);
        var group = Read("GmcSmeta.Core/Db/SqlCostGroupOriginal.cs");
        Assert.Contains("summary_supplier_work_members_v3:", group);
        Assert.Contains("writer.Write(member.ProcurementId!.Value);",group);
        Assert.Contains("writer.Write(member.SupplierId!.Value);",group);
        Assert.Contains("writer.Write(member.ProcurementId.HasValue);",group);
        Assert.Contains("writer.Write(member.SupplierId.HasValue);",group);
        Assert.Contains("long? NativeId(int ordinal)=>reader.IsDBNull(ordinal)?null:SqlInteger.ReadInt64(reader,ordinal)",group);
        Assert.Contains("NativeId(6) != member.ProcurementId || NativeId(7) != member.SupplierId",group);
        var writer = Read("GmcSmeta.Core/Db/SqlPurchasePriceKeyCommand.cs");
        Assert.Contains("independentWork: true,numericOwner:originals[0].Identity.NumericOwner", writer);
        Assert.Contains("displayGroup?.RequireCurrent(connection, transaction);", writer);
        Assert.Contains("IsOwnedSummarySupplierWorkCost || IsIndependentSummaryWork ? ReadCurrentSummaryWork(connection, transaction)", writer);
        Assert.Contains("displayGroup?.RequireCurrent(conn, tx);", writer);
        Assert.Contains("MatchesOwnedReadback(receipt,cells)", writer);
        var terminal = Read("GmcSmeta.Core/Db/SqlPurchasePriceWriteSql.cs");
        Assert.Contains("terminalGroup?.IsOwnedSummarySupplierWorkCost == true", terminal);
        Assert.Contains("IndependentSummaryWorkReceiptEligibility", terminal);
        var journal = terminal.IndexOf("SqlWriteReceiptStore.Record(connection, transaction, intent, receipt)", StringComparison.Ordinal);
        Assert.True(journal >= 0);
        Assert.Contains("finalRead + terminalGroup!.BindCurrent(cmd)", terminal[journal..]);
    }

    private static (SqlWriteValue Price, SqlWriteValue Formulas) Prepare(object? price, string? map, string input) =>
        SqlServerDatabase.PrepareScopedPurchasePrice(SqlWriteValue.From(price), SqlWriteValue.From(map), input);

    [Theory]
    [InlineData(null, null, null)]
    [InlineData(null, " { } ", null)]
    [InlineData(0d, "{\"qty\":\"=1+2\"}", 0d)]
    [InlineData(null, "{\"price\":null,\"qty\":\"=1+2\"}", 0d)]
    [InlineData(null, "{\"price\":\"\"}", 0d)]
    [InlineData(1e-80, null, 0d)]
    [InlineData(20d, "{\"price\":\"=10+10\"}", 0d)]
    public void MaterialsSaleClearUsesNativeLegacyNoOp(double? price, string? map, double? expected)
    {
        var original = SqlWriteValue.From(price);
        var formulaMap = SqlWriteValue.From(map);
        var oldKey = SqlFormulaKeyEvidence.Read(formulaMap, "price");
        var result = SqlPurchasePriceKeyCommand.PrepareMaterialsSaleClear(original, oldKey);
        Assert.Equal(SqlWriteValue.From(expected), result.Value);
        Assert.Null(result.Formula.Value);
        var cleared = SqlFormulaKeyEvidence.Patch(formulaMap, "price", oldKey, result.Formula);
        if (oldKey.Value is null) Assert.Equal(formulaMap, cleared);
        else Assert.False(JsonNode.Parse((string)cleared.Value!)!.AsObject().ContainsKey("price"));
        if (map?.Contains("qty") == true)
            Assert.Equal("=1+2", JsonNode.Parse((string)cleared.Value!)!["qty"]!.GetValue<string>());
        if (price is null)
            Assert.Equal(0d, SqlPositionNumericPolicy.Prepare(
                SqlPositionNumericField.SalePrice, original, oldKey, "0").Value.Value);
    }

    [Fact]
    public void MaterialsSaleClearUsesTerminalProofEvenForStandaloneNoOpsAndInverse()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core")))
            root = root.Parent;
        Assert.NotNull(root);
        string Read(string path) => File.ReadAllText(Path.Combine(root!.FullName, "src", path));
        var app = Read("GmcSmeta.App/EstimateView.Materials.cs");
        Assert.Equal(1, app.Split("clearSalePrice: field == \"price\"", StringSplitOptions.None).Length - 1);
        Assert.Contains("ClearMaterialsAsync", app);
        Assert.Contains("PrepareMaterialsNumberGroup(nonce, rows, operation, _scopedSession, value, groupKeys, clearSalePrice)",app);
        Assert.Contains("requireInEstimate: true, clearMaterialsPrice: clearPrice",app);
        Assert.Contains("protectCostQuantity:true,clearPrice:clearSalePrice",app);
        Assert.Contains("clearMaterialsPrice:clearPrice",Read("GmcSmeta.App/EstimateView.CostTabIdentity.cs"));
        var command = Read("GmcSmeta.Core/Db/SqlPurchasePriceKeyCommand.cs");
        Assert.Contains("materialsPriceClear || Field == SqlPositionNumericField.PurchasePrice", command);
        Assert.Contains("Field, displayGroup, FixtureNonce, materialsPriceClear,", command);
        Assert.Contains("independentMaterialPriceGroup:independentMaterialPriceGroup);", command);
        Assert.Contains("materialsPriceClear: materialsPriceClear,preparedGroupMoney:preparedGroupMoney,", command);
        var writer = Read("GmcSmeta.Core/Db/SqlPurchasePriceWriteSql.cs");
        Assert.Contains("verifyUnchangedMaterialsPurchase || materialsPriceClear", writer);
        Assert.Contains("materialsPriceClear && terminalGroup is null)", writer);
        Assert.Contains(".Append(SqlPlainPositionRead.PlainOwnedRootReceiptEligibility)", writer);
        var journal = writer.IndexOf("SqlWriteReceiptStore.Record(connection, transaction, intent, receipt)", StringComparison.Ordinal);
        Assert.True(journal >= 0);
        Assert.Contains("terminalGroup is null ? replay + finalRead", writer[journal..]);
        Assert.Contains("replay + finalRead + terminalGroup!.BindCurrent(cmd)", writer[journal..]);
    }

    [Fact]
    public void TypedMaterialsSaleGroupUsesPostJournalMembershipEvenForNoOps()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core")))
            root = root.Parent;
        Assert.NotNull(root);
        string Read(string name) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", name));
        var command = Read("SqlPurchasePriceKeyCommand.cs");
        Assert.Contains("IsOwnedMaterialsSaleGroup;", command);
        Assert.Contains("FixtureNonce is not null && Field == SqlPositionNumericField.SalePrice && displayGroup?.IsOwnedMaterials == true", command);
        Assert.Contains("displayGroup?.RequireCurrent(connection, transaction);", command);
        Assert.Contains("RequiresOwnedMaterialsJournalProof || IsOwnedSummarySupplierWorkCost ? displayGroup : null", command);
        var writer = Read("SqlPurchasePriceWriteSql.cs");
        Assert.Contains("verifyUnchangedMaterialsPurchase || materialsPriceClear || materialsSaleGroup", writer);
        var journal = writer.IndexOf("SqlWriteReceiptStore.Record(connection, transaction, intent, receipt)", StringComparison.Ordinal);
        Assert.True(journal >= 0);
        Assert.Contains("finalRead + terminalGroup!.BindCurrent(cmd)", writer[journal..]);
        Assert.Contains("terminalGroup!.ReadCurrentResult(reader)", writer[journal..]);
    }

    [Fact]
    public void EstimatePurchaseAndSalePriceTransferAndInverseUseTerminalJournalProof()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core")))
            root = root.Parent;
        Assert.NotNull(root);
        string Read(string name) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", name));

        var command = Read("SqlPurchasePriceKeyCommand.cs");
        Assert.Contains("FixtureNonce is not null && (Field is SqlPositionNumericField.PurchasePrice or SqlPositionNumericField.SalePrice) &&", command);
        Assert.Contains("displayGroup?.Mode == SqlCostGroupMode.EstimateCatalog", command);
        Assert.Contains("Field, displayGroup, FixtureNonce, materialsPriceClear,", command);
        Assert.Contains("independentMaterialPriceGroup:independentMaterialPriceGroup);", command);
        Assert.Contains("SqlPurchasePriceKeyCommand { RequiresOwnedEstimatePriceLikeJournalProof: true }", Read("SqlWriteExecutor.cs"));
        var writer = Read("SqlPurchasePriceWriteSql.cs");
        Assert.Contains("var estimatePriceLike = (field is SqlPositionNumericField.PurchasePrice or SqlPositionNumericField.SalePrice) &&", writer);
        Assert.Contains("terminalGroup?.Mode == SqlCostGroupMode.EstimateCatalog", writer);
        var journal = writer.IndexOf("SqlWriteReceiptStore.Record(connection, transaction, intent, receipt)", StringComparison.Ordinal);
        var terminal = writer.IndexOf("finalRead + terminalGroup!.BindCurrent(cmd)", StringComparison.Ordinal);
        Assert.True(journal >= 0 && terminal > journal);
    }

    [Fact]
    public void MaterialSaleUndoKeepsTheRawReadOnlyFactDependency()
    {
        var owner = Guid.NewGuid();
        var sale = new SqlWriteTarget(SqlWriteEntity.Position, 7, "price");
        var fact = new SqlWriteTarget(SqlWriteEntity.Procurement, 9, "cost_price");
        var rawFact = SqlWriteValue.From(Math.BitIncrement(100d));
        var before = SqlWriteValue.From(110d);
        var after = SqlWriteValue.From(120d);
        var intent = new SqlWriteIntent(Guid.NewGuid(), owner, SqlPurchasePriceKeyCommand.FixtureKind,
            [new(sale, before, after)], [new(fact, rawFact)], protocolEpoch: Guid.NewGuid());
        var result = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(intent, [new(sale, before, after)]));
        var inverse = SqlWriteUndoStep.FromConfirmed(owner, intent, result)
            .CreateInverse(Guid.NewGuid(), intent.Kind);
        var change = Assert.Single(inverse.Changes);
        Assert.Equal(sale, change.Target);
        Assert.Equal(after, change.Expected);
        Assert.Equal(before, change.Desired);
        var actual = Assert.Single(inverse.Expectations.Where(e => e.Target == fact));
        Assert.Equal(rawFact, actual.Expected);
        Assert.NotEqual(SqlWriteValue.From(100d), actual.Expected);
    }

    [Fact]
    public void PlannedMaterialsMarkupKeepsExactPlanThroughOwnedSaleAndItsHistory()
    {
        var identity = (SqlNoteWriteBaseline)System.Runtime.CompilerServices.RuntimeHelpers
            .GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string property, object value) => typeof(SqlNoteWriteBaseline)
            .GetField($"<{property}>k__BackingField", System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic)!.SetValue(identity, value);
        Set(nameof(identity.Schema32Fixture), true);
        Set(nameof(identity.ProtocolEpoch), Guid.NewGuid());
        Set(nameof(identity.ContractId), 12L);
        Set(nameof(identity.ObjectId), 13L);
        Set(nameof(identity.SystemId), 14L);
        Set(nameof(identity.PositionId), 15L);
        Set(nameof(identity.Field), "note");
        Set(nameof(identity.Name), SqlWriteValue.From("Фланец"));
        Set(nameof(identity.Unit), SqlWriteValue.From("шт"));
        Set(nameof(identity.CatalogId), SqlWriteValue.From(null));
        Set(nameof(identity.Form), SqlWriteValue.From(null));

        var sale = new SqlScopedNumericCell(identity, SqlPositionNumericField.SalePrice, SqlWriteValue.From(110d),
            SqlWriteValue.From("\"55*2\""));
        var plan = new SqlScopedNumericCell(identity, SqlPositionNumericField.PurchasePrice, SqlWriteValue.From(Math.BitIncrement(100d)),
            SqlWriteValue.From("\"50*2\""));
        var owner = Guid.NewGuid();
        var nonce = Guid.NewGuid().ToString("N");
        SqlPurchasePriceKeyCommand PreparePlan(SqlScopedNumericCell cost) =>
            SqlPurchasePriceKeyCommand.CreateOwnedMaterialPlanMarkup(nonce, sale, cost, Guid.NewGuid(), owner, 20m);
        SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand command) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(change =>
                new SqlWriteAppliedChange(change.Target, change.Expected, change.Desired))));
        var write = PreparePlan(plan);
        var receipt = Confirm(write);
        var inverse = write.CreateInverse(owner, receipt, Guid.NewGuid());
        var redo = inverse.CreateInverse(owner, Confirm(inverse), Guid.NewGuid());
        Assert.Equal(120d, write.Intent.Changes.Single(c => c.Target.Field == "price").Desired.Value);
        Assert.Equal(sale.FormulaEvidence, inverse.Intent.Changes.Single(c => c.Target.Field == "formula_price").Desired);
        Assert.Equal(write.Intent.Changes.ToArray(), redo.Intent.Changes.ToArray());
        foreach (var command in new[] { write, inverse, redo })
        {
            Assert.True(command.RequiresOwnedMaterialsJournalProof);
            Assert.All(command.Intent.Changes, change => Assert.Contains(change.Target.Field, new[] { "price", "formula_price" }));
            Assert.Equal(plan.Value, command.Intent.Expectations.Single(e => e.Target.Field == "purchase_price").Expected);
            Assert.Equal(plan.FormulaEvidence, command.Intent.Expectations.Single(e => e.Target.Field == "formula_purchase_price").Expected);
        }

        Assert.Throws<SqlWriteDependencyException>(() => PreparePlan(new(identity, plan.Field,
            SqlWriteValue.From(null), plan.FormulaEvidence)));
        Assert.Throws<SqlWriteDependencyException>(() => PreparePlan(new(identity, plan.Field,
            SqlWriteValue.From(0d), plan.FormulaEvidence)));
        Assert.Throws<InvalidOperationException>(() => write.CreateNextConfirmed(owner, receipt, Guid.NewGuid(), "17"));
        Assert.Throws<InvalidOperationException>(() => write.AdvanceOwnedLogical(owner, receipt));
        var confirmedSale = new SqlScopedNumericCell(identity, sale.Field, SqlWriteValue.From(120d), SqlWriteValue.From(null));
        var numbers = new Dictionary<(long Id, string Field), SqlScopedNumericCell> { [(15, "price")] = confirmedSale };
        Assert.False(write.MatchesOwnedReadback(receipt.Receipt!, numbers));
        numbers[(15, "purchase_price")] = plan;
        Assert.True(write.MatchesOwnedReadback(receipt.Receipt!, numbers));
        numbers[(15, "purchase_price")] = new(identity, plan.Field, SqlWriteValue.From(100d), plan.FormulaEvidence);
        Assert.False(write.MatchesOwnedReadback(receipt.Receipt!, numbers));
        numbers[(15, "purchase_price")] = new(identity, plan.Field, plan.Value, SqlWriteValue.From("\"25*4\""));
        Assert.False(write.MatchesOwnedReadback(receipt.Receipt!, numbers));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0d)]
    [InlineData(39.123456789d)]
    public void FilteredSupplierMarkupKeepsExactOwnCostAndOnlySelectedSellInHistory(double? invoiceFact)
    {
        var epoch = Guid.NewGuid();
        SqlNoteWriteBaseline Identity(long position)
        {
            var identity = (SqlNoteWriteBaseline)System.Runtime.CompilerServices.RuntimeHelpers
                .GetUninitializedObject(typeof(SqlNoteWriteBaseline));
            void Set(string property, object value) => typeof(SqlNoteWriteBaseline)
                .GetField($"<{property}>k__BackingField", System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.NonPublic)!.SetValue(identity, value);
            Set(nameof(identity.Schema32Fixture), true);
            Set(nameof(identity.ProtocolEpoch), epoch);
            Set(nameof(identity.ContractId), 12L);
            Set(nameof(identity.ObjectId), 13L);
            Set(nameof(identity.SystemId), 14L);
            Set(nameof(identity.PositionId), position);
            Set(nameof(identity.Field), "note");
            Set(nameof(identity.Name), SqlWriteValue.From("Фланец"));
            Set(nameof(identity.Unit), SqlWriteValue.From("шт"));
            Set(nameof(identity.CatalogId), SqlWriteValue.From(null));
            Set(nameof(identity.Form), SqlWriteValue.From(null));
            return identity;
        }
        SqlScopedNumericCell Cell(SqlNoteWriteBaseline identity, SqlPositionNumericField field, double? value) =>
            new(identity, field, SqlWriteValue.From(value), SqlWriteValue.From(null));

        var first = Identity(15);
        var second = Identity(16);
        var sell = Cell(first, SqlPositionNumericField.WorkSell, 90d);
        var cost = Cell(first, SqlPositionNumericField.WorkCost, Math.BitIncrement(100d));
        var skippedSell = Cell(second, SqlPositionNumericField.WorkSell, null);
        var skippedCost = Cell(second, SqlPositionNumericField.WorkCost, null);
        var members = new Dictionary<long, SqlCostGroupOriginal.SummarySupplierMember>
        { [15] = new(101, 200, "buy"), [16] = new(102, 200, "buy"), [17] = new(103, 200, "buy", invoiceFact) };
        var membership = SqlCostGroupOriginal.FromOwnedSummarySupplierWorkCost([sell, skippedSell], "Поставщик", members);
        Assert.StartsWith("summary_supplier_work_members_v3:",
            Assert.IsType<string>(membership.Evidence.Expected.Value));
        var changedMembers = new Dictionary<long, SqlCostGroupOriginal.SummarySupplierMember>(members)
        { [17] = members[17] with { Source = "changed", InvoiceFact = invoiceFact is double raw ? Math.BitIncrement(raw) : 0d } };
        Assert.Equal(membership.Evidence, SqlCostGroupOriginal.FromOwnedSummarySupplierWorkCost(
            [sell, skippedSell], "Поставщик", changedMembers).Evidence);
        changedMembers[17] = members[17] with { ProcurementId = 104 };
        Assert.NotEqual(membership.Evidence, SqlCostGroupOriginal.FromOwnedSummarySupplierWorkCost(
            [sell, skippedSell], "Поставщик", changedMembers).Evidence);
        changedMembers[17] = members[17] with { SupplierId = 201 };
        Assert.Throws<SqlWriteDependencyException>(() => SqlCostGroupOriginal.FromOwnedSummarySupplierWorkCost(
            [sell, skippedSell], "Поставщик", changedMembers));
        var owner = Guid.NewGuid();
        var write = SqlPurchasePriceKeyCommand.CreateOwnedLogicalMarkup(Guid.NewGuid().ToString("N"),
            [(sell, cost), (skippedSell, skippedCost)], Guid.NewGuid(), owner, 20m, Guid.NewGuid(), membership);
        SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand command) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(change =>
                new SqlWriteAppliedChange(change.Target, change.Expected, change.Desired))));
        var directGroup = SqlCostGroupOriginal.FromOwnedSummarySupplierWorkCost([sell], "Поставщик", members);
        var direct = SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(Guid.NewGuid().ToString("N"),
            [sell], Guid.NewGuid(), owner, new Dictionary<long, string> { [15] = "121" }, Guid.NewGuid(), directGroup,
            requireInEstimate: true);
        var directInverse = direct.CreateInverse(owner, Confirm(direct), Guid.NewGuid());
        Assert.Equal("work_sell", Assert.Single(direct.Intent.Changes).Target.Field);
        Assert.Equal(90d, Assert.Single(directInverse.Intent.Changes).Desired.Value);
        Assert.Contains(directGroup.Evidence, directInverse.Intent.Expectations);
        foreach (var target in new[] { sell, cost })
        {
            var zero = Cell(second, target.Field, 0d);
            var group = SqlCostGroupOriginal.FromOwnedSummarySupplierWorkCost([target, zero], "Поставщик", members);
            var clear = SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(Guid.NewGuid().ToString("N"),
                [target, zero], Guid.NewGuid(), owner, new Dictionary<long, string> { [15] = string.Empty, [16] = string.Empty },
                Guid.NewGuid(), group, requireInEstimate: true);
            Assert.Equal(new long[] { 15, 16 }, clear.Intent.Changes.Select(change => change.Target.Id));
            Assert.All(clear.Intent.Changes, change =>
            {
                Assert.Equal(SqlPositionNumericPolicy.Column(target.Field), change.Target.Field);
                Assert.Null(change.Desired.Value);
            });
            var restore = clear.CreateInverse(owner, Confirm(clear), Guid.NewGuid());
            Assert.Equal(new[] { target.Value, zero.Value }, restore.Intent.Changes.Select(change => change.Desired));
            Assert.Contains(group.Evidence, restore.Intent.Expectations);
        }
        var confirmed = Confirm(write);
        var inverse = write.CreateInverse(owner, confirmed, Guid.NewGuid());
        var redo = inverse.CreateInverse(owner, Confirm(inverse), Guid.NewGuid());
        Assert.Equal(120d, write.Intent.Changes.Single(c => c.Target.Id == 15).Desired.Value);
        Assert.Null(write.Intent.Changes.Single(c => c.Target.Id == 16).Desired.Value);
        Assert.Equal(write.Intent.Changes.ToArray(), redo.Intent.Changes.ToArray());
        foreach (var command in new[] { write, inverse, redo })
        {
            Assert.True(command.IsOwnedSummarySupplierWorkCost);
            Assert.All(command.Intent.Changes, change => Assert.Equal("work_sell", change.Target.Field));
            Assert.Equal(new long[] { 15, 16 }, command.Intent.Changes.Select(c => c.Target.Id));
            Assert.Equal(cost.Value, command.Intent.Expectations.Single(e => e.Target.Id == 15 && e.Target.Field == "work_cost").Expected);
            Assert.Contains(membership.Evidence, command.Intent.Expectations);
        }
        var values = new Dictionary<(long Id, string Field), SqlScopedNumericCell>
        {
            [(15, "work_sell")] = Cell(first, SqlPositionNumericField.WorkSell, 120d),
            [(15, "work_cost")] = cost, [(16, "work_sell")] = skippedSell, [(16, "work_cost")] = skippedCost
        };
        Assert.True(write.MatchesOwnedReadback(confirmed.Receipt!, values));
        values[(15, "work_cost")] = Cell(first, SqlPositionNumericField.WorkCost, 100d);
        Assert.False(write.MatchesOwnedReadback(confirmed.Receipt!, values));
    }

    [Fact]
    public void MaterialSaleReceiptUsesTheExistingOwnershipExclusionsExceptTheProvedProcurementRow()
    {
        var scoped = SqlPlainPositionRead.MaterialFactMarkupReceiptEligibility;
        Assert.Contains("mf.cost_price IS NOT NULL", scoped);
        Assert.DoesNotContain("NOT EXISTS(SELECT 1 FROM dbo.procurement", scoped);
        Assert.Contains("ch.parent_id=p.id OR ch.stage_src=p.id", scoped);
        Assert.Contains("al.position_id=p.id", scoped);
        Assert.Contains("sl.position_id=p.id", scoped);
        Assert.Contains("m.position_id=p.id", scoped);
        Assert.Contains("gmc_kp_archived:", scoped);
        Assert.Contains("agreement_migration_links", scoped);
    }

    [Theory]
    [InlineData("12*1,15", 13.8d, "=12*1,15")]
    [InlineData("1 234,5", 1234.5d, null)]
    [InlineData("=4+5", 9d, "=4+5")]
    public void UsesLegacyParsingAndPreservesUnrelatedFormulaEntries(string input, double price, string? formula)
    {
        var result = Prepare(2d, """{"qty":"=1+2","purchase_price":"=1+1","unknown":{"key":[1,2]}}""", input);
        Assert.Equal(price, Assert.IsType<double>(result.Price.Value));
        var json = JsonNode.Parse(Assert.IsType<string>(result.Formulas.Value))!.AsObject();
        Assert.Equal("=1+2", json["qty"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(json["unknown"], JsonNode.Parse("""{"key":[1,2]}""")));
        if (formula is null) Assert.False(json.ContainsKey("purchase_price"));
        else Assert.Equal(formula, json["purchase_price"]!.GetValue<string>());
    }

    [Fact]
    public void ClearKeepsSqlNullAndRemovesOnlyPurchaseFormula()
    {
        var result = Prepare(25d, """{"qty":"=2*3","purchase_price":"=5*5"}""", " ");
        Assert.Null(result.Price.Value);
        Assert.Equal("""{"qty":"=2*3"}""", result.Formulas.Value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  {}  ")]
    public void ExactNoopRetainsOriginalSqlFormulaRepresentation(string? map)
    {
        var result = Prepare(null, map, "");
        Assert.Null(result.Price.Value);
        Assert.Equal(map, result.Formulas.Value);
    }

    [Fact]
    public void FormulaOnlyEditIsNotANoop()
    {
        var result = Prepare(15d, """{"purchase_price":"=10+5"}""", "=3*5");
        Assert.Equal(15d, result.Price.Value);
        Assert.Equal("""{"purchase_price":"=3*5"}""", result.Formulas.Value);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("1/0")]
    [InlineData("hello")]
    [InlineData("1000000000001")]
    public void InvalidInputRejectedBeforeAnySql(string input) =>
        Assert.Throws<ArgumentException>(() => Prepare(5d, "{}", input));

    [Theory]
    [InlineData("{broken")]
    [InlineData("[]")]
    [InlineData("null")]
    public void MalformedFormulaMapFailsClosed(string map) =>
        Assert.Throws<ArgumentException>(() => Prepare(5d, map, "12"));
}
