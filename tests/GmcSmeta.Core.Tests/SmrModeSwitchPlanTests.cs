using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient.Server;

namespace GmcSmeta.Core.Tests;

public sealed class SmrModeSwitchPlanTests
{
    private static SmrModeSwitchSnapshot State(
        string mode = "sum", decimal amount = 100.25m, decimal position = 100.25m,
        bool locked = false, bool stageChild = false, bool stageMoney = false,
        bool acts = false, bool ds = false, int reprices = 0, int formulas = 0) =>
        new(mode, "rev-001", locked, stageChild, stageMoney, acts, ds,
            amount, position, reprices, formulas);

    [Theory]
    [InlineData("sum", "sum", true)]
    [InlineData("sum", "pos", true)]
    [InlineData("sum", "percent", false)]
    [InlineData("sum", "systems", false)]
    [InlineData("pos", "sum", true)]
    [InlineData("pos", "pos", true)]
    [InlineData("pos", "percent", false)]
    [InlineData("pos", "systems", false)]
    [InlineData("percent", "sum", false)]
    [InlineData("percent", "pos", false)]
    [InlineData("percent", "percent", true)]
    [InlineData("percent", "systems", false)]
    [InlineData("systems", "sum", false)]
    [InlineData("systems", "pos", false)]
    [InlineData("systems", "percent", false)]
    [InlineData("systems", "systems", true)]
    public void AllSixteenTransitionsAreClassified(string from, string to, bool safe)
    {
        var plan = SmrModeSwitchPlanning.Build(State(mode: from), to);
        Assert.Equal(safe, plan.Allowed);
        Assert.Equal(from, plan.CurrentMode);
        Assert.Equal(to, plan.TargetMode);
        Assert.Equal("rev-001", plan.ExpectedRevision);
        if (!safe) Assert.False(string.IsNullOrWhiteSpace(plan.RefusalReason));
        if (from == to) Assert.Empty(plan.Differences);
    }

    [Theory]
    [InlineData("sum", "pos")]
    [InlineData("pos", "sum")]
    public void DifferentStoredMoneyRefusesOverwrite(string from, string to)
    {
        var plan = SmrModeSwitchPlanning.Build(State(from, amount: 19.99m, position: 20.00m), to);
        Assert.False(plan.Allowed);
        Assert.Contains("различ", plan.RefusalReason!);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(0, 1)]
    [InlineData(10000, 9000)]
    public void ManualWorkPriceOrFormulaRefusesEvenWhenMoneyMatches(int reprices, int formulas)
    {
        var plan = SmrModeSwitchPlanning.Build(State(reprices: reprices, formulas: formulas), "pos");
        Assert.False(plan.Allowed);
        Assert.Contains("цены или формулы", plan.RefusalReason!);
    }

    [Theory]
    [InlineData(true, false, false, false, false)]
    [InlineData(false, true, false, false, false)]
    [InlineData(false, false, true, false, false)]
    [InlineData(false, false, false, true, false)]
    [InlineData(false, false, false, false, true)]
    public void LocksStagesActsAndDsRejectChange(
        bool locked, bool stageChild, bool stageMoney, bool acts, bool ds)
    {
        var plan = SmrModeSwitchPlanning.Build(State(
            locked: locked, stageChild: stageChild, stageMoney: stageMoney,
            acts: acts, ds: ds), "pos");
        Assert.False(plan.Allowed);
    }

    [Fact]
    public void SameModeIsPureNoOpEvenWhenLockedOrLinked()
    {
        var plan = SmrModeSwitchPlanning.Build(State(
            mode: "pos", locked: true, acts: true, ds: true, reprices: 5, formulas: 3), "pos");
        Assert.True(plan.Allowed);
        Assert.True(plan.IsNoOp);
        Assert.Empty(plan.Differences);
    }

    [Theory]
    [InlineData("sum", "pos")]
    [InlineData("pos", "sum")]
    public void ZeroMoneyMetadataOnlySwitchIsSafe(string from, string to)
    {
        var plan = SmrModeSwitchPlanning.Build(State(from, 0m, 0m), to);
        Assert.True(plan.Allowed);
        Assert.Equal("contracts.smr_mode", Assert.Single(plan.Differences).Field);
        Assert.Equal(0m, plan.BeforeSmr);
        Assert.Equal(0m, plan.AfterSmr);
    }

    [Theory]
    [InlineData("bad", "sum")]
    [InlineData("sum", "bad")]
    public void UnknownModeMustFailClosed(string from, string to)
    {
        Assert.False(SmrModeSwitchPlanning.Build(State(mode: from), to).Allowed);
    }
    [Theory]
    [InlineData(0d, 0, true)]
    [InlineData(100.25d, 100.25, true)]
    [InlineData(100.251d, 100.25, false)]
    [InlineData(100.24d, 100.25, false)]
    public void ScopedModeSwitchRequiresCanonicalStoredEquality(double stored, double canonical, bool expected)
    {
        Assert.Equal(expected, SqlSmrModeOriginal.CanonicalMatches(SqlWriteValue.From(stored), (decimal)canonical));
        Assert.True(SqlSmrModeOriginal.CanonicalMatches(SqlWriteValue.From(null), 0m));
        Assert.False(SqlSmrModeOriginal.CanonicalMatches(SqlWriteValue.From(null), 0.01m));
    }

    [Fact]
    public void NativeRootProofPreservesIdentityNullAndFormulaSpelling()
    {
        static string Proof(long id, double? qty, double? price, double? sell, string? formula,
            bool? outsideKp = false) =>
            SqlWriteFingerprint.ComputeEvidence(w =>
                SqlServerSmrMode.WriteNativeRootProof(w,id,7L,qty,price,sell,formula,outsideKp));
        var original=Proof(11,2,0,null,"{}");
        Assert.Equal(original,Proof(11,2,0,null,"{}"));
        Assert.NotEqual(original,Proof(12,2,0,null,"{}"));
        Assert.NotEqual(original,Proof(11,2,null,null,"{}"));
        Assert.NotEqual(original,Proof(11,2,0,0,"{}"));
        Assert.NotEqual(original,Proof(11,2,0,null,"{ }"));
        Assert.NotEqual(original,Proof(11,3,0,null,"{}"));
        Assert.NotEqual(original,Proof(11,2,0,null,"{}",null));
    }

    [Fact]
    public void RootMaterialPriceProofDistinguishesNullZeroAndSubKopeckValues()
    {
        static string Proof(long id, double? price) =>
            SqlWriteFingerprint.ComputeEvidence(w => SqlServerSmrMode.WriteNativeRootMaterialProof(w, id, price));
        Assert.Equal(Proof(11, 0), Proof(11, 0));
        Assert.NotEqual(Proof(11, null), Proof(11, 0));
        Assert.NotEqual(Proof(11, 100.001), Proof(11, 100.002));
        Assert.NotEqual(Proof(11, 0), Proof(12, 0));
    }

    [Theory]
    [InlineData("sum","pos")]
    [InlineData("pos","sum")]
    public void TerminalModeReusesOnlyTheExactOrderedNativeRootCalculation(string from,string target)
    {
        static (string Root,string Material) Proof(params (long Id,double? Qty,double? Work,double? Sell,string? Formula,bool? Outside,double? Price)[] rows) =>
            (SqlWriteFingerprint.ComputeEvidence(w => {
                foreach(var row in rows) SqlServerSmrMode.WriteNativeRootProof(w,row.Id,7L,row.Qty,row.Work,row.Sell,row.Formula,row.Outside);
            }),SqlWriteFingerprint.ComputeEvidence(w => {
                foreach(var row in rows) SqlServerSmrMode.WriteNativeRootMaterialProof(w,row.Id,row.Price);
            }));
        var a=(Id:11L,Qty:(double?)2,Work:(double?)50,Sell:(double?)50,Formula:(string?)"{}",Outside:(bool?)false,Price:(double?)100);
        var b=(Id:12L,Qty:(double?)1,Work:(double?)0.25,Sell:(double?)0.25,Formula:(string?)null,Outside:(bool?)false,Price:(double?)null);
        var proof=Proof(a,b);
        var source=new SqlServerSmrMode.ModeEvidence(9,SqlWriteValue.From(from),SqlWriteValue.From(100.25d),
            State(mode:from),100.25m,proof.Root,"unchanged-system-and-rates",proof.Material);
        Assert.True(SmrModeSwitchPlanning.Build(source.Snapshot,target).Allowed);
        var same=SqlServerSmrMode.ReuseExactRootCalculation(source,proof.Root,proof.Material);
        Assert.Equal(new SqlServerSmrMode.RootCalculation(100.25m,0,0),same);
        var confirmed=source with {RawMode=SqlWriteValue.From(target),Snapshot=source.Snapshot with {CurrentMode=target}};
        Assert.True(SmrModeSwitchPlanning.Build(confirmed.Snapshot,from).Allowed);
        Assert.Equal(same,SqlServerSmrMode.ReuseExactRootCalculation(confirmed,proof.Root,proof.Material));
        (string Root,string Material)[] different=[
            Proof(b,a), Proof(a), Proof(a,b,b),
            Proof((a.Id,Math.BitIncrement(a.Qty!.Value),a.Work,a.Sell,a.Formula,a.Outside,a.Price),b),
            Proof((a.Id,a.Qty,Math.BitIncrement(a.Work!.Value),a.Sell,a.Formula,a.Outside,a.Price),b),
            Proof((a.Id,a.Qty,a.Work,Math.BitIncrement(a.Sell!.Value),a.Formula,a.Outside,a.Price),b),
            Proof((a.Id,a.Qty,a.Work,a.Sell,"{ }",a.Outside,a.Price),b),
            Proof((a.Id,a.Qty,a.Work,a.Sell,a.Formula,null,a.Price),b),
            Proof(a,(b.Id,b.Qty,b.Work,b.Sell,b.Formula,b.Outside,0d)),
            Proof((a.Id,a.Qty,a.Work,a.Sell,a.Formula,a.Outside,Math.BitIncrement(a.Price!.Value)),b)];
        foreach(var changed in different)
        {
            Assert.Throws<SqlWriteDependencyException>(()=>SqlServerSmrMode.ReuseExactRootCalculation(source,changed.Root,changed.Material));
            Assert.Throws<SqlWriteDependencyException>(()=>SqlServerSmrMode.ReuseExactRootCalculation(confirmed,changed.Root,changed.Material));
        }
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerSmrMode.ReuseExactRootCalculation(source,null,proof.Material));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerSmrMode.ReuseExactRootCalculation(source,proof.Root,null));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerSmrMode.ReuseExactRootCalculation(source with {CanonicalPositionSmr=null},proof.Root,proof.Material));
    }

    // DataTableReader.GetChars requires a char[]-typed column, while the
    // production SqlDataReader exposes SQL nvarchar through both GetChars
    // and GetString. SqlDataRecord models that same SQL type without a server.
    private static SqlDataRecord ScopedRootFormulaRow(string? formula, bool overflow = false)
    {
        var row = new SqlDataRecord(
            new SqlMetaData("work_price", SqlDbType.Float),
            new SqlMetaData("work_sell", SqlDbType.Float),
            new SqlMetaData("formulas", SqlDbType.NVarChar, SqlMetaData.Max),
            new SqlMetaData("qty", SqlDbType.Float),
            new SqlMetaData("id", SqlDbType.BigInt),
            new SqlMetaData("system_id", SqlDbType.BigInt),
            new SqlMetaData("out_of_kp", SqlDbType.Bit),
            new SqlMetaData("overflow", SqlDbType.Bit));
        if (formula is null) row.SetDBNull(2);
        else row.SetString(2, formula);
        row.SetBoolean(7, overflow);
        return row;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  { }  ")]
    [InlineData("{\u0022note\u0022:\u0022\U0001F4CF\u0022}")]
    public void ScopedRootFormulaDistinguishesNativeNullFromServerOverflow(string? formula)
    {
        var budget = new SqlFeedProjectionBudget();
        Assert.Equal(formula, SqlServerSmrMode.ReadScopedRootFormula(ScopedRootFormulaRow(formula), budget));
        Assert.Equal((formula?.Length ?? 0) * 2L, budget.Bytes);
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlServerSmrMode.ReadScopedRootFormula(ScopedRootFormulaRow(null, overflow: true), budget));
        Assert.Equal((formula?.Length ?? 0) * 2L, budget.Bytes);
    }

    [Fact]
    public void ScopedRootFormulaUsesWholeProjectionBudget()
    {
        var text = new string('x', SqlWriteBinaryCodec.MaxTextLength);
        var row = ScopedRootFormulaRow(text);
        var budget = new SqlFeedProjectionBudget();
        for (var i = 0; i < 8; i++)
            Assert.Equal(text, SqlServerSmrMode.ReadScopedRootFormula(row, budget));
        Assert.Equal(16_000_000L, budget.Bytes);
        Assert.Throws<SqlWriteDependencyException>(() => SqlServerSmrMode.ReadScopedRootFormula(row, budget));
        Assert.Equal(16_000_000L, budget.Bytes);
    }

    [Fact]
    public void ScopedRootEvidenceBoundsServerPayloadWithoutChangingLegacyFloatingSum()
    {
        const string relative = "src/GmcSmeta.Core/Db/SqlServerSmrMode.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        Assert.Contains("SELECT TOP (@rootLimit) p.work_price,p.work_sell,", SqlServerSmrMode.RootEvidenceSql(IsolationLevel.Serializable,true,true,true));
        Assert.Contains("CASE WHEN DATALENGTH(p.formulas)>@formulaByteLimit THEN NULL ELSE p.formulas END,", source);
        Assert.Contains("CONVERT(bit,CASE WHEN DATALENGTH(p.formulas)>@formulaByteLimit THEN 1 ELSE 0 END)", source);
        Assert.Contains("SqlFeedSnapshot.MaxLargeRows + 1", source);
        Assert.Contains("SqlWriteBinaryCodec.MaxTextLength * 2", source);
        Assert.Contains("ORDER BY p.system_id,p.[order],p.id;", SqlServerSmrMode.RootEvidenceSql(IsolationLevel.Serializable,true,true,true));
        Assert.Contains("SELECT p.work_price,p.work_sell,p.formulas", source);
        Assert.Contains("SELECT p.qty,p.work_price FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id ", source);
        Assert.Contains("WHERE sy.contract_id=@id AND p.parent_id IS NULL AND p.out_of_kp=0;", source);
        Assert.Contains("if (outsideKp is false) legacyRootCount++;", source);
        Assert.Contains("proveCanonical && ++legacyRows > legacyRootCount", source);
        Assert.Contains("proveCanonical && legacyRows != legacyRootCount", source);
        var start = source.IndexOf("void ReadRows(BinaryWriter? witness, BinaryWriter? material = null)", StringComparison.Ordinal);
        var bound = source.IndexOf("++rootCount > SqlFeedSnapshot.MaxLargeRows", start, StringComparison.Ordinal);
        var materialize = source.IndexOf("var rawPrice", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && bound > start && materialize > bound);
        Assert.Contains("sum += qty * work;", source);
        Assert.Contains("nativeRootProof = SqlWriteFingerprint.ComputeEvidence(work => ReadRows(work));", source);
        Assert.Contains("CancelRejectedEvidence();", source);
        Assert.Contains("try { cmd.Cancel(); }", source);
    }

    [Theory]
    [InlineData(IsolationLevel.Snapshot, true, true, false, true)]
    [InlineData(IsolationLevel.Snapshot, true, true, true, false)]
    [InlineData(IsolationLevel.Snapshot, false, true, false, false)]
    [InlineData(IsolationLevel.Snapshot, true, false, false, false)]
    [InlineData(IsolationLevel.Serializable, true, true, true, false)]
    [InlineData(IsolationLevel.Serializable, true, true, false, false)]
    [InlineData(IsolationLevel.ReadCommitted, true, true, false, false)]
    public void KeyedSmrProofIsLimitedToReadOnlyCanonicalSnapshot(IsolationLevel level,bool schema,bool canonical,bool collateral,bool keyed)
    {
        var sql=SqlServerSmrMode.RootEvidenceSql(level,schema,canonical,collateral);
        Assert.Equal(keyed,sql.Contains("DECLARE @smrRootKeys TABLE",StringComparison.Ordinal));
        Assert.Equal(level!=IsolationLevel.Snapshot,sql.Contains(" WITH (HOLDLOCK)",StringComparison.Ordinal));
        Assert.Contains("WHERE sy.contract_id=@id AND p.parent_id IS NULL AND ISNULL(p.out_of_kp,0)=0",sql);
        Assert.Equal(collateral,sql.Contains(",p.price FROM",StringComparison.Ordinal));
        if(!keyed)return;
        var statements=sql.Split(';',StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3,statements.Length);
        Assert.Contains("TOP (@rootLimit) ROW_NUMBER() OVER (ORDER BY p.system_id,p.[order],p.id),p.id",statements[1]);
        Assert.EndsWith(" ORDER BY p.system_id,p.[order],p.id",statements[1]);
        Assert.DoesNotContain("formulas",statements[1]);
        const string prefix="SELECT TOP (@rootLimit) ";
        var old=SqlServerSmrMode.RootEvidenceSql(IsolationLevel.Snapshot,false,true,false);
        var columns=old[prefix.Length..old.IndexOf(" FROM dbo.positions",StringComparison.Ordinal)];
        Assert.Equal("SELECT "+columns+" FROM @smrRootKeys k INNER LOOP JOIN dbo.positions p ON p.id=k.id ORDER BY k.seq OPTION (FORCE ORDER, MAXDOP 1)",statements[2]);
    }

    private static string Collateral(double? discount, params (long Id,long? Parent,double? Smr,long? StageSource)[] systems)
    {
        using var rows = new DataTable();
        rows.Columns.Add("id",typeof(long));
        rows.Columns.Add("parent",typeof(long));
        rows.Columns.Add("smr",typeof(double));
        rows.Columns.Add("stage_source",typeof(long));
        foreach(var system in systems)
            rows.Rows.Add(system.Id,(object?)system.Parent??DBNull.Value,
                (object?)system.Smr??DBNull.Value,(object?)system.StageSource??DBNull.Value);
        using var reader=rows.CreateDataReader();
        return SqlServerSmrMode.ReadCollateralProof(reader,discount,null,default);
    }

    [Fact]
    public void ModeCollateralPreservesDormantAmountsDiscountAndEmptySystemMembership()
    {
        var baseline=Collateral(15d,(1,null,null,null),(2,1,7.25d,null));
        Assert.Equal(baseline,Collateral(15d,(1,null,null,null),(2,1,7.25d,null)));
        Assert.NotEqual(baseline,Collateral(Math.BitIncrement(15d),(1,null,null,null),(2,1,7.25d,null)));
        Assert.NotEqual(baseline,Collateral(15d,(1,null,0d,null),(2,1,7.25d,null)));
        Assert.NotEqual(baseline,Collateral(15d,(1,null,null,null),(2,1,Math.BitIncrement(7.25d),null)));
        Assert.NotEqual(baseline,Collateral(15d,(1,null,null,null),(2,null,7.25d,null)));
        Assert.NotEqual(baseline,Collateral(15d,(1,null,null,null),(2,1,7.25d,9)));
        Assert.NotEqual(baseline,Collateral(15d,(1,null,null,null)));
        Assert.NotEqual(baseline,Collateral(15d,(1,null,null,null),(2,1,7.25d,null),(3,null,null,null)));
        Assert.NotEqual(Collateral(null),Collateral(0d));
        Assert.Throws<SqlWriteDependencyException>(()=>Collateral(15d,(2,null,null,null),(1,null,null,null)));
        Assert.Throws<SqlWriteDependencyException>(()=>Collateral(15d,(1,null,null,null),(1,null,null,null)));
    }

    [Fact]
    public void ModeCollateralPreservesExactNativeVat()
    {
        static string Proof(double? vat)
        {
            using var systems = new DataTable();
            using var reader = systems.CreateDataReader();
            return SqlServerSmrMode.ReadCollateralProof(reader, 15d, vat, default);
        }

        Assert.Equal(Proof(20d), Proof(20d));
        Assert.NotEqual(Proof(20d), Proof(Math.BitIncrement(20d)));
        Assert.NotEqual(Proof(null), Proof(0d));
    }

    [Fact]
    public void ModeCollateralIsBoundedAndNotADisplayedDependency()
    {
        var limit=SqlServerSmrMode.MaxCollateralSystems;
        var systems=Enumerable.Range(1,limit+1)
            .Select(id=>((long)id,(long?)null,(double?)null,(long?)null)).ToArray();
        Assert.NotEmpty(Collateral(null,systems[..limit]));
        Assert.Throws<SqlWriteDependencyException>(()=>Collateral(null,systems));

        const string relative="src/GmcSmeta.Core/Db/SqlSmrModeCommand.cs";
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,relative))) root=root.Parent;
        Assert.NotNull(root);
        var command=File.ReadAllText(Path.Combine(root!.FullName,relative));
        var apply=command[command.IndexOf("public SqlWriteReceipt Apply(",StringComparison.Ordinal)..];
        Assert.Contains("captureCollateral: recordTerminal || !change.Expected.Equals(change.Desired)",apply);
        Assert.Contains("captureCollateral: true",apply);
        Assert.Contains("!current.SameCollateral(final)",apply);
        Assert.Contains("!noteBefore.Equals(final.Identity.TransportNote)",apply);
        var record=apply.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)",StringComparison.Ordinal);
        var final=apply.IndexOf("var final = SqlSmrModeOriginal.Read",StringComparison.Ordinal);
        var result=apply.IndexOf("return receipt;",StringComparison.Ordinal);
        Assert.True(record>=0 && final>record && result>final);
        Assert.Contains("recordTerminal: false",apply);
        Assert.Contains("recordTerminal: true",apply);
        var executor=File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.Core","Db","SqlWriteExecutor.cs"));
        Assert.Contains("adapter is SqlSmrModeCommand { RequiresTerminalProof: true } smrMode",executor);
        Assert.Contains("smrMode.ApplyAndRecord(conn, tx, intent)",executor);
        var reader=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db","SqlServerSmrMode.cs"));
        Assert.Contains("SqlTotalsArticleOriginal.SmrOwnerSql(captureCollateral)",reader);
        Assert.Contains("includeTransportNote: captureCollateral, stageGroup: schema32Fixture);",reader);
        Assert.Contains("captureCollateral ? \",c.discount_percent,c.vat_rate ",reader);
        Assert.Contains("(Evidence with { NativeCollateralProof = null, NativeRootMaterialProof = null })",command);
        Assert.Contains("(other.Evidence with { NativeCollateralProof = null, NativeRootMaterialProof = null })",command);
        Assert.Contains("string.Equals(material, other.Evidence.NativeRootMaterialProof, StringComparison.Ordinal)",command);
        Assert.Contains("(captureCollateral ? \",p.price\" : \"\")",reader);
        Assert.DoesNotContain("NativeCollateralProof",command[command.IndexOf("internal IEnumerable<SqlWriteExpectation> Dependencies()",StringComparison.Ordinal)..command.IndexOf("internal bool SameEvidence",StringComparison.Ordinal)]);
        Assert.Contains("if (plan.IsNoOp && !recordTerminal)",apply);
        Assert.Contains("var actual = plan.IsNoOp ? new SqlWriteAppliedChange",apply);
        Assert.Contains("internal bool RequiresTerminalProof => true",command);
        Assert.Contains("writeRead.TryGetTarget(out var read) && ReferenceEquals(read,tx)",command);
        Assert.Contains("!Identity.StageGroup && !Identity.StageGroupAllocated && !Identity.StageHasTarget && !Identity.LegalHasActs",command);
        Assert.Contains("terminalRootSource: retained is not null && !plan.IsNoOp && current.CanReuseTerminalRoots(tx) ? current : null",apply);
        Assert.Contains("!terminalRootSource.CanReuseTerminalRoots(tx)",reader);
        Assert.Contains("!terminalRootSource.Identity.SameIdentity(identity)",reader);
        Assert.Contains("ReuseExactRootCalculation(terminalRootSource.Evidence,nativeRootProof,nativeRootMaterialProof)",reader);
        Assert.Contains("terminalRootSource is not null || string.IsNullOrWhiteSpace(formulas)",reader);
        Assert.Contains("WriteNativeRootProof(witness, position",reader);
        Assert.Contains("WriteNativeRootMaterialProof(material, position",reader);
        Assert.Contains("sum += qty * work;",reader); // keep independent original floating fold
        Assert.Contains("proveCanonical && legacyRows != legacyRootCount",reader);
        Assert.Contains("verifiedCanonicalWork ?? Money.Round2(canonicalWork)",reader);
    }

    [Fact]
    public void ConfirmedOrdinaryWorkSellRetainsOnlyTransferEligibilityWhenModeNeedsFreshNativeOwner()
    {
        var root=AppResourceSource.AppDirectory();
        string Core(string name)=>File.ReadAllText(Path.Combine(root,"..","GmcSmeta.Core","Db",name));
        var transfer=Core("SqlSystemSmrTransferCommand.cs");
        Assert.Contains("captureModeOwner && schema32Fixture && directSystemId is null && !legalDirect && !captureUntargetedAmounts && verifiedAggregate is null",transfer);
        Assert.Contains("snapshotRead.TryGetTarget(out var read) && ReferenceEquals(read,tx)",transfer);
        Assert.Contains("ReferenceEquals(tx.Connection,conn) && tx.IsolationLevel==System.Data.IsolationLevel.Snapshot",transfer);
        Assert.Contains("ContractId==contractId && DirectSystemId is null && SourceProof is not null",transfer);
        Assert.Contains("StageGroup:false,StageGroupAllocated:false,StageHasTarget:false,LegalHasActs:false",transfer);
        Assert.Contains("Identity.WithoutTransportNoteForMode() : null",transfer);
        var owner=Core("SqlTotalsArticleCommand.cs");
        Assert.Contains("WithoutTransportNoteForMode() => TransportNote is null ? this :",owner);
        Assert.Contains("new(ContractId,ObjectId,ProtocolEpoch,Form,values,Locked,SmrMode,Schema32Fixture,",owner);
        var mode=Core("SqlServerSmrMode.cs");
        Assert.Contains("schema32Fixture && !captureCollateral && terminalRootSource is null",mode);
        Assert.Contains("snapshotTransferOwner?.ModeOwnerIn(conn,tx,contractId) : null",mode);
        Assert.Contains("proveCanonical && knownOwner is null ? identitySql",mode);
        Assert.Contains("SqlTotalsArticleOriginal.ReadCurrentResult(r, contractId, token, schema32Fixture,",mode);
        Assert.Contains("Terminal SMR root owner changed.",mode);
        Assert.Contains("SELECT c.smr_mode,c.locked,c.stage_of,c.smr_amount,c.object_id,",mode);
        Assert.Contains("a.signed=1 OR EXISTS(SELECT 1 FROM dbo.act_lines",mode);
        Assert.Contains("WriteNativeRootProof(witness, position",mode);
        Assert.Contains("sum += qty * work;",mode);
        var command=Core("SqlSmrModeCommand.cs");
        Assert.Contains("!evidence.RawStored.Equals(identity.Value(SqlTotalsArticle.SmrAmount))",command);
        Assert.Contains("!identity.Locked.Equals(SqlWriteValue.From(evidence.Snapshot.Locked))",command);
        Assert.Contains("if(reusedOwner)StartupTrace.Mark(\"estimate_scoped_summary_work_smr_owner_reused\");",command);
        var ack=AppResourceSource.ReadSource("EstimateView.ScopedSummaryAckReadback.cs");
        Assert.Contains("RetainSummaryTransfer(old,projected,owner,kinds,changes.Values,token)",ack);
        var transferReadback=AppResourceSource.ReadSource("EstimateView.ScopedSummaryFeed.cs");
        var retained=transferReadback.Split("private static (SqlSystemSmrTransferOriginal? Transfer,DeferredSummaryTransfer? Deferred) RetainSummaryTransfer(")[1].Split("// Display-only negative hint")[0];
        Assert.Contains("changes.Where(d=>d.Target.Field is \"qty\" or \"work_sell\" && !d.Before.Equals(d.After))",retained);
        Assert.Contains("identity.LegalOwner!=owner || identity.ProtocolEpoch!=owner.ProtocolEpoch",retained);
        Assert.Contains("!SqlSystemSmrTransferOriginal.SupportsDirectOwner(owner)",retained);
        Assert.Contains("return (null,new(identity,hasSources));",retained);
        var app=AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs");
        Assert.Contains("SqlSmrModeOriginal.Read(conn, tx, _contractId, ct, schema32Fixture: true)",app);
        Assert.DoesNotContain("snapshotTransferOwner:",app);
    }

    [Fact]
    public async Task CancelledScopedModePreviewDoesNotConnect()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SqlSmrModeOriginal.CaptureAsync("must not connect", 7, cts.Token));
    }

}
