using System.Reflection;
using System.Runtime.CompilerServices;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlSchema32NoteAdmissionTests
{
    private const string Nonce = "abcdef0123456789abcdef0123456789";
    private static SqlWriteIntent Intent(string kind) => new(Guid.NewGuid(), Guid.NewGuid(), kind,
        [new(new(SqlWriteEntity.Position, 1, "note"), SqlWriteValue.From("old"), SqlWriteValue.From("new"))],
        protocolEpoch: Guid.NewGuid());

    [Fact]
    public void FixtureNoteKindCannotUseOrdinarySchemaAdmission()
    {
        using var command = new SqlCommand();
        Assert.Throws<InvalidOperationException>(() =>
            SqlWriteProtocolAdmission.AppendEnter(command, Intent(SqlSchema32NoteCommand.CommandKind)));
        Assert.DoesNotContain("sp_set_session_context", command.CommandText);
    }

    [Fact]
    public void OrdinaryKindCannotBorrowFixture32Admission()
    {
        using var command = new SqlCommand();
        Assert.Throws<InvalidOperationException>(() =>
            SqlWriteProtocolAdmission.AppendEnter(command, Intent(SqlNoteWriteAdapter.CommandKind),
                schema32FixtureNonce: Nonce));
        Assert.DoesNotContain("sp_set_session_context", command.CommandText);
    }

    [Fact]
    public void Fixture32AdmissionChecksBothMarkersBeforeContextAndRejectsBadNonce()
    {
        using var command = new SqlCommand();
        SqlWriteProtocolAdmission.AppendEnter(command, Intent(SqlSchema32NoteCommand.CommandKind),
            schema32FixtureNonce: Nonce);
        var schema = command.CommandText.IndexOf("[value]=N'32'", StringComparison.Ordinal);
        var manifest = command.CommandText.IndexOf("AGR10-expand-1", StringComparison.Ordinal);
        var context = command.CommandText.IndexOf("sp_set_session_context", StringComparison.Ordinal);
        Assert.True(schema >= 0 && manifest > schema && context > manifest);
        Assert.DoesNotContain("[value]=N'28'", command.CommandText);
        using var refused = new SqlCommand();
        Assert.Throws<InvalidOperationException>(() =>
            SqlWriteProtocolAdmission.AppendEnter(refused, Intent(SqlSchema32NoteCommand.CommandKind),
                schema32FixtureNonce: "bad"));
        Assert.DoesNotContain("sp_set_session_context", refused.CommandText);
    }

    [Fact]
    public void AdditionalTextFieldsAreOwnedOnlyAndUseExistingValidation()
    {
        Assert.Equal("note", SqlNoteWriteBaseline.RequireTextField("note", false));
        foreach (var field in new[] { "cost_color", "basis", "cost_note", "name", "unit" })
        {
            Assert.Equal(field, SqlNoteWriteBaseline.RequireTextField(field, true));
            Assert.Throws<ArgumentException>(() => SqlNoteWriteBaseline.RequireTextField(field, false));
        }
        Assert.Throws<ArgumentException>(() => SqlNoteWriteBaseline.RequireTextField("system_id", true));
        Assert.False(SqlNoteWriteBaseline.IsEstimateScalarField("name"));
        Assert.False(SqlNoteWriteBaseline.IsEstimateScalarField("unit"));
        Assert.True(SqlNoteWriteBaseline.IsEstimateScalarField("cost_color"));
        Assert.True(SqlNoteWriteBaseline.IsEstimateScalarField("basis"));
        Assert.True(GmcSmeta.Core.Domain.AreaCellPresentation.IsBasisAllowed("r4", false));
        Assert.True(GmcSmeta.Core.Domain.AreaCellPresentation.IsBasisAllowed("kp", true));
        Assert.False(GmcSmeta.Core.Domain.AreaCellPresentation.IsBasisAllowed("kp", false));
        Assert.Throws<ArgumentException>(() => SqlNoteWriteBaseline.RequireTextField("cost_color]--", true));
        SqlServerCostOperations.RequireCostFormatting("cost_color", "#E8F0FE");
        SqlServerCostOperations.RequireCostFormatting("cost_color", "");
        SqlServerCostOperations.RequireCostFormatting("cost_note", "Внутренняя пометка");
        SqlServerCostOperations.RequireCostFormatting("cost_note", "");
        Assert.Throws<ArgumentException>(() => SqlServerCostOperations.RequireCostFormatting("cost_color", "#abc"));
        Assert.Equal(new string('x', 64), SqlServerDatabase.NormalizeBasis(" " + new string('x', 80) + " "));
        Assert.Equal("", SqlServerDatabase.NormalizeBasis("  "));
        Assert.True(SqlServerDatabase.BasisRule("{\"basis\":true}"));
        Assert.False(SqlServerDatabase.BasisRule("{\"basis\":false}"));
        Assert.False(SqlServerDatabase.BasisRule("{bad"));
    }

    [Theory]
    [InlineData("note","прежний текст  ","",true)]
    [InlineData("note",null,"",false)]
    [InlineData("note","одинаково","одинаково",true)] // no-op still journals
    [InlineData("basis","до","после",true)]
    [InlineData("name","Воздуховод","Клапан",false)]
    [InlineData("unit","м","шт",false)]
    public void EstimateTextReadbackPreservesItsExactPhysicalAndLegalOwnerForOwnHistory(
        string field,string? oldText,string input,bool expanded)
    {
        var epoch=Guid.NewGuid();
        var session=Guid.NewGuid();
        SqlSectionIdentity? owner=expanded ? field=="note"
            ? new(42,43,epoch,"","kp",null,null,null,"",null,null,null,false,true,61,"kp")
            : new(42,43,epoch,"r4","dop",70,71,72,"2","0001","ДС","КП",false,true)
            : null;
        SqlNoteWriteBaseline Image(string? text,long system=44,long? parent=null,long? stageSource=null,
            SqlSectionIdentity? currentOwner=null,Guid? generation=null,string? currentField=null,
            long position=45,long contract=42,long obj=43,long? catalog=null)
        {
            currentOwner??=owner;
            var image=(SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
            void Set(string property,object? value)=>typeof(SqlNoteWriteBaseline)
                .GetField($"<{property}>k__BackingField",BindingFlags.Instance|BindingFlags.NonPublic)!
                .SetValue(image,value);
            Set(nameof(image.Schema32Fixture),true);
            Set(nameof(image.EstimateScalarOnly),expanded);
            Set(nameof(image.NoteOwner),currentOwner);
            Set(nameof(image.ParentId),parent ?? (expanded ? 54L : null));
            Set(nameof(image.StageSourceId),stageSource ?? owner?.StageOf);
            Set(nameof(image.ProtocolEpoch),generation ?? epoch);
            Set(nameof(image.ContractName),"КП");
            Set(nameof(image.SystemName),"Раздел");
            Set(nameof(image.ContractId),contract);
            Set(nameof(image.ObjectId),obj);
            Set(nameof(image.SystemId),system);
            Set(nameof(image.PositionId),position);
            Set(nameof(image.Field),currentField ?? field);
            Set(nameof(image.Name),SqlWriteValue.From(field=="name" ? text : "Позиция"));
            Set(nameof(image.Unit),SqlWriteValue.From(field=="unit" ? text : "шт"));
            Set(nameof(image.CatalogId),SqlWriteValue.From(catalog));
            Set(nameof(image.Form),SqlWriteValue.From(owner?.Form ?? ""));
            Set(nameof(image.OriginalNote),SqlWriteValue.From(text));
            return image;
        }
        SqlWriteReceipt Receipt(SqlSchema32NoteCommand step)=>new(step.Intent,
            step.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        SqlWriteExecutionResult Confirm(SqlSchema32NoteCommand step)=>new(SqlWriteExecutionState.ConfirmedApplied,Receipt(step));
        var original=Image(oldText);
        var command=SqlSchema32NoteCommand.Create(Nonce,original,Guid.NewGuid(),session,input);
        var receipt=Receipt(command);
        var value=(string?)receipt.Changes[0].After.Value;
        Assert.True(command.IsDirectEstimateTextReadback);
        Assert.True(command.MatchesEstimateTextReadback(receipt,Image(value)));
        Assert.True(command.MatchesEstimateTextReadback(receipt,command.AdvanceConfirmed(Confirm(command)).Single()));
        foreach (var other in new[] { Image(value,system:46),Image(value,parent:55),Image(value,position:46),
            Image(value,contract:47),Image(value,obj:48),Image(value,generation:Guid.NewGuid()),
            Image(value,currentField:"cost_note"),Image(value,catalog:99),Image(value is null ? "" : null),
            Image(value + " "),Image(value + "\u0301") })
            Assert.False(command.MatchesEstimateTextReadback(receipt,other));
        if(owner is not null)
        {
            Assert.False(command.MatchesEstimateTextReadback(receipt,Image(value,currentOwner:owner with { Number="Другой" })));
            Assert.False(command.MatchesEstimateTextReadback(receipt,Image(value,stageSource:62)));
        }
        var foreign=SqlSchema32NoteCommand.Create(Nonce,original,Guid.NewGuid(),session,input);
        Assert.False(command.MatchesEstimateTextReadback(Receipt(foreign),Image(value)));
        if(oldText==value) return;
        var undo=command.CreateInverse(session,Confirm(command),Guid.NewGuid());
        Assert.True(undo.IsDirectEstimateTextReadback);
        Assert.True(undo.MatchesEstimateTextReadback(Receipt(undo),Image(oldText)));
        Assert.False(undo.MatchesEstimateTextReadback(Receipt(undo),Image(oldText,system:46)));
        var redo=undo.CreateInverse(session,Confirm(undo),Guid.NewGuid());
        Assert.True(redo.MatchesEstimateTextReadback(Receipt(redo),Image(value)));
    }

    [Fact]
    public void DirectEstimateTextChecksNativePostimageBetweenJournalAndTransactionCommit()
    {
        const string relative = "src/GmcSmeta.Core/Db/SqlWriteExecutor.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var apply = source.IndexOf("var receipt = adapter.Apply(conn, tx, intent);", StringComparison.Ordinal);
        var recorded = source.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt);", apply, StringComparison.Ordinal);
        var done = source.IndexOf("return (SqlWriteJournalResult.Recorded(receipt), false);", recorded, StringComparison.Ordinal);
        var proof = source[recorded..done];
        Assert.Contains("if (adapter is SqlSchema32NoteCommand estimateText &&", proof);
        Assert.Contains("(estimateText.IsDirectEstimateTextReadback || estimateText.IsDirectEstimateColor))", proof);
        Assert.Contains("estimateText.VerifyTerminalEstimateText(conn, tx, receipt);", proof);
        Assert.DoesNotContain("AlreadyRecorded", proof);
    }

    [Fact]
    public void LogicalNumericGroupRequiresExplicitIdentityAndBoundsBeforeSql()
    {
        var op=Guid.NewGuid();
        var session=Guid.NewGuid();
        var inputs=new Dictionary<long,string>();
        Assert.Throws<InvalidOperationException>(()=>SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(
            Nonce,[],op,session,inputs,Guid.Empty));
        Assert.Throws<ArgumentException>(()=>SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(
            Nonce,[],op,session,inputs,Guid.NewGuid()));
        var count=0;
        IEnumerable<SqlScopedNumericCell> TooMany()
        {
            while(true) { count++; yield return null!; }
        }
        Assert.Throws<ArgumentException>(()=>SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(
            Nonce,TooMany(),op,session,inputs,Guid.NewGuid()));
        // Bulk logical edits share the explicitly bounded price-like planner.
        Assert.Equal(10001,SqlPurchasePriceKeyCommand.MaxOwnedPositions);
        Assert.Equal(10002,count);
    }

    [Fact]
    public void Schema32GroupRequiresExplicitIdentityAndBoundedOriginalsBeforeSql()
    {
        var operation = Guid.NewGuid();
        var session = Guid.NewGuid();
        var inputs = new Dictionary<long, string>();
        Assert.Throws<InvalidOperationException>(() => SqlSchema32NoteCommand.CreateGroup(
            "bad", [], operation, session, inputs, Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => SqlSchema32NoteCommand.CreateGroup(
            Nonce, [], operation, session, inputs, Guid.Empty));
        Assert.Throws<ArgumentException>(() => SqlSchema32NoteCommand.CreateGroup(
            Nonce, [], operation, session, inputs, Guid.NewGuid()));
        var count = 0;
        IEnumerable<SqlNoteWriteBaseline> TooMany()
        {
            while (true) { count++; yield return null!; }
        }
        Assert.Throws<ArgumentException>(() => SqlSchema32NoteCommand.CreateGroup(
            Nonce, TooMany(), operation, session, inputs, Guid.NewGuid()));
        Assert.Equal(SqlNoteWriteBatchAdapter.MaxPositions + 1, count);
        Assert.Equal(GmcSmeta.Core.Domain.EstimateDragPlan.MaxPositions,
            SqlNoteWriteBatchAdapter.MaxEstimateColorPositions);
        Assert.Equal(128, SqlNoteWriteSql.InlineEstimateColorLimit);
        Assert.Throws<ArgumentException>(() => SqlSchema32NoteCommand.CreateEstimateColor(
            Nonce, new SqlNoteWriteBaseline[SqlNoteWriteBatchAdapter.MaxEstimateColorPositions + 1],
            operation, session, "", Guid.NewGuid(), [], []));
        Assert.Throws<ArgumentException>(() => SqlSchema32NoteCommand.CreateEstimateColor(
            Nonce, [], operation, session, "", Guid.NewGuid(), [], []));
    }

    [Fact]
    public void Schema32FeedRejectsNonOwnedTargetsAndUnsupportedViewsBeforeSql()
    {
        const string ordinary = "Server=localhost;Database=GmcSmetaPilot_Synthetic;Integrated Security=True";
        var cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 10, 2, 1);
        var mixed = new SqlNoteFeedPublicationGate(new(7, [1L], SqlPositionFeedFields.All), cursor).TryBegin()!;
        Assert.Throws<InvalidOperationException>(() => { _ = SqlNoteFeedReadback.ReadOwnedSchema32Async(ordinary,Nonce,mixed); });
        var totals = new SqlNoteFeedPublicationGate(SqlNoteFeedView.ForTotalsArticles(7), cursor).TryBegin()!;
        Assert.Throws<InvalidOperationException>(() => { _ = SqlNoteFeedReadback.ReadOwnedSchema32Async(ordinary,Nonce,totals); });
        var financial = new SqlNoteFeedPublicationGate(SqlNoteFeedView.ForFinancialRows(7,[1L]), cursor).TryBegin()!;
        Assert.Throws<ArgumentException>(() => { _ = SqlNoteFeedReadback.ReadOwnedSchema32Async(ordinary,Nonce,financial); });
        var note = new SqlNoteFeedPublicationGate(new(7, [1L]), cursor).TryBegin()!;
        Assert.Throws<InvalidOperationException>(() => { _ = SqlNoteFeedReadback.ReadOwnedSchema32Async(ordinary,Nonce,note); });
        Assert.Throws<InvalidOperationException>(() => { _ = SqlPositionFeedBootstrap.CaptureOwnedSchema32NotesAsync(ordinary,Nonce,7,[1L]); });
    }

    [Fact]
    public void Schema32NumericAdmissionAndReconciliationStayOnOwnedRoute()
    {
        var intent = Intent(SqlPurchasePriceKeyCommand.FixtureKind);
        using var ordinary = new SqlCommand();
        Assert.Throws<InvalidOperationException>(() => SqlWriteProtocolAdmission.AppendEnter(ordinary,intent));
        Assert.DoesNotContain("sp_set_session_context", ordinary.CommandText);
        using var owned = new SqlCommand();
        SqlWriteProtocolAdmission.AppendEnter(owned,intent,schema32FixtureNonce:Nonce);
        Assert.Contains("AGR10-expand-1",owned.CommandText);
        Assert.DoesNotContain("[value]=N'28'",owned.CommandText);
        const string cs = "Server=localhost;Database=GmcSmetaPilot_Synthetic;Integrated Security=True";
        Assert.Throws<InvalidOperationException>(() => SqlWriteExecutor.Reconcile(cs,intent));
        Assert.Throws<InvalidOperationException>(() => SqlWriteExecutor.ReconcileOwnedSchema32(cs,Nonce,intent));
        Assert.Throws<InvalidOperationException>(() => SqlPurchasePriceOriginal.CaptureOwnedSchema32(cs,Nonce,[(7L,1L)],SqlPositionNumericField.Quantity));
        Assert.Throws<ArgumentException>(() => SqlWriteExecutor.Prepare(intent,new WrongAdapter(SqlPurchasePriceKeyCommand.FixtureKind)));
    }

    [Theory]
    [InlineData(SqlProcurementFieldCommand.FixtureKind)]
    [InlineData(SqlServerProcurement.OwnedExtraDelete.FixtureKind)]
    [InlineData(SqlServerProcurement.OwnedExtraCreate.FixtureKind)]
    [InlineData(SqlServerProcurement.OwnedExtraEdit.FixtureKind)]
    [InlineData(SqlTotalsArticleCommand.FixtureKind)]
    [InlineData(SqlSmrModeCommand.FixtureKind)]
    [InlineData(SqlSystemSmrTransferCommand.FixtureKind)]
    [InlineData(SqlSectionRenameCommand.FixtureKind)]
    [InlineData(SqlSectionOrderCommand.FixtureKind)]
    [InlineData(SqlPositionOrderCommand.FixtureKind)]
    [InlineData(SqlPositionTransferCommand.FixtureKind)]
    [InlineData(SqlPositionIndentCommand.FixtureKind)]
    [InlineData(SqlExcelAppendCommand.FixtureKind)]
    [InlineData(SqlActChargeCommand.FixtureKind)]
    [InlineData(SqlActQuantityCommand.FixtureKind)]
    [InlineData(SqlActExtraCommand.FixtureKind)]
    [InlineData(SqlActSignatureCommand.FixtureKind)]
    [InlineData(SqlActLifecycleCommand.FixtureKind)]
    [InlineData(SqlKsGroupCommand.FixtureKind)]
    [InlineData(SqlActPropertiesCommand.FixtureKind)]
    [InlineData(SqlActAdjustmentCommand.FixtureKind)]
    [InlineData(SqlContractDiscountCommand.FixtureKind)]
    [InlineData(SqlStageRenameCommand.FixtureKind)]
    [InlineData(SqlStageTargetCommand.FixtureKind)]
    [InlineData(SqlStageCreationCommand.FixtureKind)]
    [InlineData(SqlStageAllocationCommand.FixtureKind)]
    [InlineData(SqlStageDeleteCommand.FixtureKind)]
    [InlineData(SqlStageRestoreCommand.FixtureKind)]
    [InlineData(SqlAttachmentRegisterCommand.FixtureKind)]
    [InlineData(SqlAttachmentMetadataCommand.FixtureKind)]
    [InlineData(SqlAgreementPdfRegisterCommand.FixtureKind)]
    [InlineData(SqlTagUpdateCommand.FixtureKind)]
    [InlineData(SqlCarActiveCommand.FixtureKind)]
    [InlineData(SqlServerShipments.OwnedShipmentCreate.FixtureKind)]
    [InlineData(SqlServerShipments.OwnedShipmentDelete.FixtureKind)]
    [InlineData(SqlServerShipments.OwnedShipmentHeader.FixtureKind)]
    public void Schema32FinancialKindsRequireOwnedTransportAndExactAdapters(string kind)
    {
        var intent = Intent(kind);
        using var ordinary = new SqlCommand();
        Assert.Throws<InvalidOperationException>(() => SqlWriteProtocolAdmission.AppendEnter(ordinary,intent));
        Assert.DoesNotContain("sp_set_session_context",ordinary.CommandText);
        using var owned = new SqlCommand();
        SqlWriteProtocolAdmission.AppendEnter(owned,intent,schema32FixtureNonce:Nonce);
        Assert.Contains("AGR10-expand-1",owned.CommandText);
        const string cs = "Server=localhost;Database=GmcSmetaPilot_Synthetic;Integrated Security=True";
        Assert.Throws<InvalidOperationException>(() => SqlWriteExecutor.Reconcile(cs,intent));
        Assert.Throws<InvalidOperationException>(() => SqlWriteExecutor.ReconcileOwnedSchema32(cs,Nonce,intent));
        Assert.Throws<ArgumentException>(() => SqlWriteExecutor.Prepare(intent,new WrongAdapter(kind)));
    }

    [Fact]
    public async Task FinancialCaptureRejectsOrdinaryTargetsBeforeNetwork()
    {
        const string cs = "Server=localhost;Database=GmcSmetaPilot_Synthetic;Integrated Security=True";
        Assert.Throws<InvalidOperationException>(() => SqlProcurementFieldOriginal.CaptureOwnedSchema32(cs,Nonce,[(7L,1L)],SqlProcurementField.FactCost));
        Assert.Throws<InvalidOperationException>(() => { _ = SqlProcurementFeedBootstrap.CaptureOwnedSchema32Async(cs,Nonce,7,[1L],SqlPositionFeedFields.ProcurementAll); });
        Assert.Throws<InvalidOperationException>(() => { _ = SqlTotalsArticleOriginal.CaptureOwnedSchema32Async(cs,Nonce,7); });
        Assert.Throws<InvalidOperationException>(() => { _ = SqlTotalsArticleFeed.CaptureOwnedSchema32Async(cs,Nonce,7); });
        Assert.Throws<InvalidOperationException>(() => { _ = SqlKsGroupCommand.CaptureOwnedSchema32Async(cs,Nonce,7); });
        Assert.Throws<InvalidOperationException>(() => { _ = SqlKsGroupCommand.CaptureOverviewOwnedSchema32Async(cs,Nonce,7); });
        Assert.Throws<InvalidOperationException>(() => { _ = SqlActAdjustmentCommand.CaptureOwnedSchema32Async(cs,Nonce,7,8); });
        Assert.Throws<InvalidOperationException>(() => { _ = SqlActAdjustmentCommand.CaptureSectionsAsync(cs,Nonce,7,8); });
        Assert.Throws<InvalidOperationException>(() => { _ = SqlContractDiscountCommand.CaptureOwnedSchema32Async(cs,Nonce,7); });
        await Assert.ThrowsAsync<InvalidOperationException>(() => SqlServerAttachments.CaptureOwnedSchema32Async(cs,Nonce,7));
        Assert.Throws<InvalidOperationException>(() => { _ = SqlServerAgreementFiles.CaptureOwnedSchema32Async(cs,Nonce,1,7); });
        Assert.Throws<InvalidOperationException>(() => { _ = SqlServerWorkspace.ReadAgreementCardOwnedSchema32Async(cs,Nonce,1,7); });
    }

    private sealed class WrongAdapter(string kind = SqlSchema32NoteCommand.CommandKind) : ISqlWriteAdapter
    {
        public string Kind => kind;
        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) => throw new Exception("Must refuse before preparing scope.");
        public void Validate(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent) => throw new NotSupportedException();
        public SqlWriteReceipt Apply(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent) => throw new NotSupportedException();
    }

    [Fact]
    public void ExecutorRejectsImpersonatedFixtureKindBeforePreparingSql()
    {
        var kinds = SqlWriteProtocolAdmission.Fixture32Kinds.ToArray();
        Assert.Equal(45, kinds.Length);
        Assert.Contains(SqlCarActiveCommand.FixtureKind, kinds);
        Assert.DoesNotContain(SqlOwnedAgreementSubjectCommand.FixtureKind, kinds);
        Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(SqlOwnedAgreementSubjectCommand.FixtureKind));
        Assert.Throws<ArgumentException>(() => SqlWriteExecutor.Prepare(
            Intent(SqlOwnedAgreementSubjectCommand.FixtureKind), new WrongAdapter(SqlOwnedAgreementSubjectCommand.FixtureKind)));

        Assert.Contains(SqlServerProcurement.OwnedLinkedNoteCreate.FixtureKind, kinds);
        Assert.Contains(SqlPositionTransferCommand.FixtureKind, kinds);
        Assert.Contains(SqlPositionIndentCommand.FixtureKind, kinds);
        Assert.Contains(SqlServerProcurement.OwnedExtraCreate.FixtureKind, kinds);
        Assert.Contains(SqlServerProcurement.OwnedExtraEdit.FixtureKind, kinds);
        Assert.Contains(SqlServerProcurement.OwnedExtraDelete.FixtureKind, kinds);
        Assert.Contains(SqlRootPositionInsertCommand.FixtureKind, kinds);
        Assert.Contains(SqlExcelAppendCommand.FixtureKind, kinds);
        Assert.Contains(SqlOwnedEmptyAgreementCreate.FixtureKind, kinds);
        Assert.Contains(SqlServerProcurement.OwnedSheetInvoiceWrite.FixtureKind, kinds);
        Assert.Contains(SqlServerWorkspace.SqlObjectHeaderCommand.FixtureKind, kinds);
        Assert.Contains(SqlServerWorkspace.SqlContractLockCommand.FixtureKind, kinds);
        Assert.Contains(SqlStandaloneTrashRestoreCommand.FixtureKind, kinds);
        Assert.Contains(SqlTrashForgetCommand.FixtureKind, kinds);
        Assert.Equal(kinds.Length, kinds.Distinct(StringComparer.Ordinal).Count());
        foreach (var kind in kinds)
        {
            Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(kind));
            Assert.Throws<ArgumentException>(() =>
                SqlWriteExecutor.Prepare(Intent(kind), new WrongAdapter(kind)));
        }
        Assert.False(SqlWriteProtocolAdmission.IsFixture32Kind(SqlNoteWriteAdapter.CommandKind));
        Assert.False(SqlWriteProtocolAdmission.IsFixture32Kind("fixture32_unreviewed"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("bad")]
    [InlineData("00000000000000000000000000000000")]
    [InlineData("ABCDEF0123456789ABCDEF0123456789")]
    [InlineData(" abcdef0123456789abcdef0123456789")]
    public void ExplicitOwnedRecoveryRejectsInvalidIdentityBeforeConnectionParsing(string? nonce)
    {
        // Invalid connection syntax makes unintended ordinary transport selection
        // observable without touching a SQL server, even for an ordinary intent.
        const string invalidConnection = "not a connection string";
        foreach (var kind in new[] { SqlNoteWriteAdapter.CommandKind, SqlSchema32NoteCommand.CommandKind })
            Assert.Throws<InvalidOperationException>(() =>
                SqlWriteExecutor.ReconcileOwnedSchema32(invalidConnection, nonce!, Intent(kind)));

        using var command = new SqlCommand();
        Assert.Throws<InvalidOperationException>(() =>
            SqlWriteProtocolAdmission.AppendEnter(command, Intent(SqlSchema32NoteCommand.CommandKind),
                schema32FixtureNonce: nonce));
        Assert.DoesNotContain("sp_set_session_context", command.CommandText);
    }

    [Fact]
    public void ReconcileAndAdminRoutesRejectWrongKindsAndNonOwnedTargetsBeforeNetwork()
    {
        const string ordinary = "Server=localhost;Database=GmcSmetaPilot_Synthetic;Integrated Security=True";
        var intent = Intent(SqlSchema32NoteCommand.CommandKind);
        Assert.Throws<InvalidOperationException>(() => SqlWriteExecutor.Reconcile(ordinary,intent));
        Assert.Throws<InvalidOperationException>(() => SqlWriteExecutor.ReconcileOwnedSchema32(
            ordinary,Nonce,Intent(SqlNoteWriteAdapter.CommandKind)));
        Assert.Throws<InvalidOperationException>(() => SqlWriteExecutor.ReconcileOwnedSchema32(ordinary,Nonce,intent));
        Assert.Throws<InvalidOperationException>(() => SqlWriteClientAdmission.OpenOwnedFixtureTransport(ordinary,Nonce));
        Assert.Throws<InvalidOperationException>(() => SqlWriteProtocolFixtureInstaller.InstallOwnedSchema32Fixture(ordinary,Nonce));
        Assert.Throws<InvalidOperationException>(() => SqlWriteProtocolFreeze.FreezeOwnedSchema32Fixture(ordinary,Nonce,Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => SqlSchema32NoteCommand.CaptureOwned(ordinary,Nonce,[(1L,1L)]));
    }
}
