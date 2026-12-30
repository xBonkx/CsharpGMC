using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedSummaryNumericRoundtripTests
{
    [Fact]
    public void SameSnapshotNegativesNeverAdmitAnythingAndSpillBackToNativeProbeAtBudget()
    {
        var proof = new SqlServerCostSummary.PlainProbeExclusions();
        long[] input = [503, 2, 1, 25, 201];
        Assert.Same(input, proof.Remaining(input, "kp"));
        proof.Exclude(2); proof.Exclude(2); proof.Exclude(25);
        Assert.Equal(new long[] { 503, 1, 201 }, proof.Remaining(input, "kp"));
        // Unrecognized kind cannot get the whole-document shortcut.
        Assert.Equal(new long[] { 503, 1, 201 }, proof.Remaining(input, "custom"));
        Assert.Empty(proof.Remaining(input, "main"));
        Assert.Empty(proof.Remaining(input, "dop"));
        for (long id = 1; id <= EstimateDragPlan.MaxPositions + 1; id++) proof.Exclude(id);
        var all = Enumerable.Range(1, EstimateDragPlan.MaxPositions).Select(i => (long)i).ToArray();
        Assert.Empty(proof.Remaining(all, "kp"));
        long[] overflow = [EstimateDragPlan.MaxPositions + 1L];
        Assert.Equal(overflow, proof.Remaining(overflow, "kp")); // omitted evidence isn't an admission
    }

    [Fact]
    public void SkipOnlyImpossibleTargetsFromNativeOpeningAndKeepOwnerAndCandidateLimits()
    {
        var plain = Source("GmcSmeta.Core", "Db/SqlPlainPositionRead.cs");
        Assert.Contains("AND c.kind=N'kp'", plain);
        Assert.Contains("AND NOT EXISTS(SELECT 1 FROM dbo.procurement pr WHERE pr.position_id=p.id)", plain);
        Assert.Contains("WHERE ch.parent_id=p.id OR ch.stage_src=p.id", plain);
        var sql = Source("GmcSmeta.Core", "Db/SqlServerCostSummary.Read.cs");
        Assert.Contains("row.NativeProcurementId is > 0) plainProbe?.Exclude(row.Id)", sql);
        Assert.Contains("(isOutOfKp || cost is null) && !r.IsDBNull(0)", sql);
        Assert.Contains("if (rootIds.Contains(parent)) plainProbe.Exclude(parent)", sql);
        var route = Source("GmcSmeta.App", "EstimateView.ScopedSummaryFeed.cs");
        Assert.Contains("source is null && !cursor.IsPartial && !checkpoint.HistoryLost", route);
        var cap = route.IndexOf("if (ids.Length > EstimateDragPlan.MaxPositions) return null;", StringComparison.Ordinal);
        var skip = route.IndexOf("plainProbe?.Remaining(ids, documentKind)", StringComparison.Ordinal);
        Assert.True(cap >= 0 && skip > cap && route.IndexOf("SqlPositionFeedProjection.Read(conn, tx", skip, StringComparison.Ordinal) > skip);
        var owned=route.IndexOf("RequireOwnedFixture(conn, tx, nonce, token)",cap,StringComparison.Ordinal);
        var empty=route.IndexOf("if (ids.Length == 0 || nativePlainOwnerIneligible) return numbers;",cap,StringComparison.Ordinal);
        Assert.True(owned>cap&&empty>owned&&skip>empty);
        Assert.Contains("contract <= 0 || ids.Any(id => id <= 0)",route[cap..owned]);
        Assert.Contains("SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn, tx, fields, token)",route[cap..owned]);
    }

    [Fact]
    public void CompanyOpeningSkipsOnlyImpossiblePlainRootsAtTheSameCompleteNativeCheckpoint()
    {
        var plain = Source("GmcSmeta.Core", "Db/SqlPlainPositionRead.cs");
        Assert.Contains("AND c.company_id IS NULL AND c.form IN", plain);
        Assert.Contains("SummaryRootProofSql = WholeOwnerRootProof(CandidateSql)", plain);
        var route = Source("GmcSmeta.App", "EstimateView.ScopedSummaryFeed.cs");
        var start=route.IndexOf("var companyPlainImpossible =",StringComparison.Ordinal);
        var call=route.IndexOf("var stagedNumbers =",start,StringComparison.Ordinal);
        Assert.True(start>=0&&call>start);
        var proof=route[start..call];
        Assert.Contains("!locked && document.Kind==\"kp\" && supplierTargets.Length==0",proof);
        Assert.Contains("companyMetadataOwner is {} companyHint && retainedFinancial is {Original:{Identity:var warmPlainOwner,",proof);
        Assert.Contains("Graph:{HasCompleteNativeSnapshot:true,HasOtherContract:false,HasLinkedWarmTerms:false}",proof);
        Assert.Contains("SqlNoteWriteBaseline.IsIndependentNumericOwner(warmPlainOwner)",proof);
        Assert.Contains("companyHint.ObjectId==warmPlainOwner.ObjectId && companyHint.CompanyId==warmPlainOwner.CompanyId",proof);
        Assert.Contains("SqlFinancialGraphOriginal.MatchesWarmNativeSummary(retainedFinancial,nonce,contract,checkpoint)",proof);
        Assert.Contains("nativePlainOwnerIneligible:companyPlainImpossible",route);
        Assert.Contains("bool nativePlainOwnerIneligible=false",route);
    }

    [Fact]
    public void SummaryBootstrapCombinesEligibilityAndExactOriginalsPerBoundedChunk()
    {
        var summary = Source("GmcSmeta.App", "EstimateView.ScopedSummaryFeed.cs");
        var read = summary[summary.IndexOf("private static OwnedSummarySnapshot ReadScopedSummarySnapshot", StringComparison.Ordinal)..
            summary.IndexOf("private static decimal? SummaryPlanDisplay", StringComparison.Ordinal)];
        Assert.Contains("ReadScopedSummaryNumbers(conn, tx, nonce, contract", read);
        Assert.Contains("plainProbe?.ForSupplierWork(conn,tx,contract,supplierTargets,suppliers,keys.Length)",read);
        Assert.Contains("supplierTargets.Length!=0 && suppliers is not null",read);
        Assert.Contains("native=openedSupplier ?? SqlPlainPositionRead.ReadSummarySupplierWork(conn, tx,",read);
        Assert.Contains("summary.Rows.Where(row => !row.Fact && !row.Kids)", read);
        Assert.Contains("SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn, tx, fields, token)", read);
        Assert.Contains("SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce, token)", read);
        Assert.Contains("ids.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions)", read);
        Assert.Contains("ownedRoots: OwnedRootProjection.Summary", read);
        Assert.Contains("n.ProtocolEpoch != expectedEpoch", read);
        Assert.Contains("SqlScopedNumericCell.FromProjection(projection.Numbers, token)", read);
        Assert.DoesNotContain("ReviewSchema32NoteTargets(", read);
        Assert.DoesNotContain("SqlFeedSnapshot.Batches(", read);
    }

    [Fact]
    public void CombinedProjectionKeepsTheSameNativeQueryAndRejectsOtherMasksAndOwners()
    {
        var plain = Source("GmcSmeta.Core", "Db/SqlPlainPositionRead.cs");
        var read = plain[plain.IndexOf("internal static IReadOnlyList<T> ReadProjection<T>", StringComparison.Ordinal)..
            plain.IndexOf("private static IReadOnlyList<T> ReadCore<T>", StringComparison.Ordinal)];
        Assert.Contains("!schema32Fixture || includeManualArea || literalDisplay || !validShape", read);
        Assert.Contains("OwnedRootProjection.Summary => !includeEstimateFields && !includeCostNote",read);
        Assert.Contains("SqlPositionFeedProjection.SummaryPrivateCostFields or SqlPositionFeedProjection.SummaryDraftFields", read);
        Assert.Contains("t.ContractId != targets[0].ContractId", read);
        Assert.Contains("t.Fields != targets[0].Fields", read);
        Assert.Contains("t.PositionId <= 0", read);
        Assert.Contains("tx.IsolationLevel != IsolationLevel.Snapshot", read);
        Assert.Contains("WithProjectionColumns(CandidateSql,includeEstimateFields,includeCostNote,includeManualArea,",read);
        var columns=plain[plain.IndexOf("private static string WithProjectionColumns",StringComparison.Ordinal)..
            plain.IndexOf("internal static IReadOnlyList<T> ReadProjection<T>",StringComparison.Ordinal)];
        Assert.Contains("CASE WHEN (requested.mask & 30)<>0 THEN p.formulas END", columns);
        Assert.Contains("AND ((requested.mask & 93)=0 OR c.locked=0)", read);
        Assert.Contains("AND ((requested.mask & 96)=0 OR ISNULL(p.out_of_kp,0)=0)", read);
        Assert.Contains("WithSchema32Eligibility(template)", read);
        Assert.Contains("OwnedRootProjection.Summary when !includeCostNote => 19", read);
        Assert.Contains("reader.FieldCount != ordinal + 1 || SqlInteger.ReadInt64(reader, ordinal) != position", read);
        Assert.Contains("reader.GetInt32(16) != (int)fields", read);
        Assert.Contains("allowIneligible: allowIneligible", read);
    }

    [Theory]
    [InlineData(255, false)]
    [InlineData(256, false)]
    [InlineData(257, true)]
    [InlineData(10000, true)]
    [InlineData(10001, false)]
    public void WholeOwnerReadRequiresAllNativeCandidatesWithinTheOriginalBound(int count, bool expected)
    {
        var ids = Enumerable.Range(1, count).Select(i => (long)i).ToArray();
        var raw = ids.ToDictionary(id => id, _ => default(SqlServerCostSummary.NativeRoot));
        Assert.Equal(expected, SqlServerCostSummary.PlainProbeExclusions.Covers(raw, ids));
        raw.Remove(ids[^1]);
        Assert.False(SqlServerCostSummary.PlainProbeExclusions.Covers(raw, ids));
    }

    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 5)]
    public void OnlyProvenRootsGetTheirExactStoredFloats(bool locked, int count)
    {
        var raw = new Dictionary<long, SqlServerCostSummary.NativeRoot> {
            [8] = new(-0.0d, Math.BitIncrement(1d), null, 0d, 8.5d), [19] = default };
        var sql = SqlPlainPositionRead.SummaryRootProofSql;
        Assert.Contains("p.formulas", sql);
        Assert.Contains("WHERE c.id=@contract", sql);
        Assert.Contains("ISNULL(p.out_of_kp,0)=0", sql);
        Assert.Contains("c.locked=0", sql);
        Assert.Contains("FROM dbo.procurement pr WHERE pr.position_id=p.id", sql);
        Assert.Contains("JOIN dbo.objects o", sql);
        Assert.Contains("pm.protocol_version=2", sql);
        Assert.Contains("dbo.agreement_migration_links", sql);
        Assert.DoesNotContain("requested.", sql);
        Assert.DoesNotContain("{{", sql);
        Assert.DoesNotContain("p.purchase_price", sql);
        Assert.DoesNotContain("p.work_cost", sql);
        using var rows = ProofRows(8); // id 19 filtered by the reviewed SQL eligibility
        using var reader = rows.CreateDataReader();
        var originals = new List<SqlPurchasePriceOriginal>();
        var fields = locked ? SqlPositionFeedProjection.SummaryPrivateCostFields : SqlPositionFeedProjection.SummaryDraftFields;
        Assert.True(SqlPositionFeedProjection.DecodeOpeningNumbers(reader, 7, fields, raw.Keys.ToHashSet(), raw,
            default, r => originals.AddRange(r.Numbers)));
        Assert.Equal(count, originals.Count);
        Assert.All(originals, o => { Assert.Equal(8L, o.PositionId); Assert.Equal(7L, o.ContractId); });
        Assert.Null(originals.Single(o => o.Field == SqlPositionNumericField.PurchasePrice).Price.Value);
        Assert.True(originals.Single(o => o.Field == SqlPositionNumericField.WorkCost).Price.MatchesNative(0d));
        if (!locked)
        {
            Assert.True(originals.Single(o => o.Field == SqlPositionNumericField.Quantity).Price.MatchesNative(-0.0d));
            Assert.True(originals.Single(o => o.Field == SqlPositionNumericField.SalePrice).Price.MatchesNative(Math.BitIncrement(1d)));
        }
    }

    [Theory]
    [InlineData(8, 8)] // duplicate
    [InlineData(8, 7)] // wrong order
    [InlineData(8, 20)] // foreign key
    public void AContradictoryProofReturnsToTheKeyedPath(long first, long second)
    {
        using var rows = ProofRows(first, second);
        using var reader = rows.CreateDataReader();
        var raw = new Dictionary<long, SqlServerCostSummary.NativeRoot> { [7] = default, [8] = default };
        Assert.False(SqlPositionFeedProjection.DecodeOpeningNumbers(reader, 7, SqlPositionFeedProjection.SummaryDraftFields,
            raw.Keys.ToHashSet(), raw, default, _ => Assert.Fail("Unexpected publication.")));
    }

    [Fact]
    public void OrdinaryProofAndStandaloneSupplierShareOneCommandWithoutRereadingWorkValues()
    {
        using var cmd=new Microsoft.Data.SqlClient.SqlCommand(SqlPlainPositionRead.SummaryRootProofSql);
        (long ContractId,long PositionId)[] targets=[(7,19),(7,20)];
        SqlPlainPositionRead.AppendBorrowedSupplierOpening(cmd,targets,7);
        // Both result sets bind the one contract parameter. The ordinary mask
        // belongs only to the initial proof; supplier no-fact eligibility is exact.
        Assert.Single(cmd.Parameters.Cast<Microsoft.Data.SqlClient.SqlParameter>().Where(p=>p.ParameterName=="@contract"));
        Assert.Equal(7L,cmd.Parameters["@contract"].Value);
        string tail=cmd.CommandText[SqlPlainPositionRead.SummaryRootProofSql.Length..];
        Assert.Contains("sg.cost_price IS NULL",tail);
        Assert.Contains("sg.supplier_id IS NOT NULL",tail);
        Assert.Contains("AND c.locked=0 AND ISNULL(p.out_of_kp,0)=0",tail);
        Assert.Contains("dbo.agreement_migration_links",tail);
        Assert.Contains("CAST(NULL AS float)",tail);
        Assert.DoesNotContain("p.work_cost",tail);Assert.DoesNotContain("p.work_sell",tail);
        Assert.DoesNotContain("{{",tail);
        Assert.Throws<ArgumentException>(()=>SqlPlainPositionRead.AppendBorrowedSupplierOpening(cmd,[(7,19),(8,20)],7));
        Assert.Throws<ArgumentException>(()=>SqlPlainPositionRead.AppendBorrowedSupplierOpening(cmd,[(7,19),(7,19)],7));
    }

    [Fact]
    public void CombinedResultStillUsesSeparateExactOrdinaryAndSupplierMemberships()
    {
        var epoch=Guid.NewGuid();
        var ordinaryRows=new object?[][]{[epoch,3L,2L,"Корень","шт",null,null,"КП","Раздел","kp",8L,null]};
        string[] ordinaryNames=Enumerable.Range(0,12).Select(i=>"c"+i).ToArray();
        string[] supplierNames=Enumerable.Range(0,13).Select(i=>"s"+i).ToArray();
        object?[] Supplier(int ordinal,long position,Guid owner)=>[owner,3L,2L,"Поставщик","шт",null,null,"КП","Раздел","kp",ordinal,null,position];
        var suppliers=new Dictionary<long,SqlServerCostSummary.SupplierWorkInput>
        { [19]=new(70,null,2.67500049d), [20]=new(71,0d,Math.BitIncrement(12d)) };
        var roots=new Dictionary<long,SqlServerCostSummary.NativeRoot>{[8]=new(1d,2d,null,3d,4d)};
        using var reader=ScriptedReader.Of((ordinaryNames,ordinaryRows),(supplierNames,[Supplier(0,19,epoch),Supplier(1,20,epoch)]));
        var projected=new List<SqlPurchasePriceOriginal>();
        Assert.True(SqlPositionFeedProjection.DecodeOpeningNumbers(reader,7,SqlPositionFeedProjection.SummaryDraftFields,
            roots.Keys.ToHashSet(),roots,default,result=>projected.AddRange(result.Numbers),expectSupplier:true));
        Assert.Equal(5,projected.Count);Assert.All(projected,row=>Assert.Equal(8L,row.PositionId));
        (long ContractId,long PositionId)[] keys=[(7,19),(7,20)];
        var native=SqlPlainPositionRead.DecodeBorrowedSupplierOpening(reader,keys,suppliers,epoch,default);
        Assert.Equal(4,native.Count);
        Assert.Null(native[0].Price.Value);
        Assert.True(native[1].Price.MatchesNative(2.67500049d));
        Assert.True(native[2].Price.MatchesNative(0d));
        Assert.True(native[3].Price.MatchesNative(Math.BitIncrement(12d)));
        using var wrong=ScriptedReader.Of((supplierNames,[Supplier(0,20,epoch)]));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlPlainPositionRead.DecodeBorrowedSupplierOpening(wrong,keys,suppliers,epoch,default));
        using var wrongEpoch=ScriptedReader.Of((supplierNames,[Supplier(0,19,Guid.NewGuid())]));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlPlainPositionRead.DecodeBorrowedSupplierOpening(wrongEpoch,keys,suppliers,epoch,default));
        using var duplicate=ScriptedReader.Of((supplierNames,[Supplier(0,19,epoch),Supplier(0,19,epoch)]));
        Assert.Throws<InvalidDataException>(()=>SqlPlainPositionRead.DecodeBorrowedSupplierOpening(duplicate,keys,suppliers,epoch,default));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void OrdinaryProofAndFactSupplierSuffixShareOneCommandWithoutRereadingWorkValues(int noFactCount)
    {
        using var cmd=new Microsoft.Data.SqlClient.SqlCommand(SqlPlainPositionRead.SummaryRootProofSql);
        (long ContractId,long PositionId)[] targets=[(7,19),(7,20),(7,21)];
        SqlPlainPositionRead.AppendBorrowedSupplierOpening(cmd,targets,7,noFactCount);
        cmd.Parameters.Add("@mask",System.Data.SqlDbType.Int).Value=(int)SqlPositionFeedProjection.SummaryDraftFields;
        var parameters=cmd.Parameters.Cast<Microsoft.Data.SqlClient.SqlParameter>().ToArray();
        Assert.Single(parameters.Where(p=>p.ParameterName=="@contract"));
        Assert.Single(parameters.Where(p=>p.ParameterName=="@mask"));
        string tail=cmd.CommandText[SqlPlainPositionRead.SummaryRootProofSql.Length..];
        if(noFactCount==1)
        {
            Assert.Contains("(requested.mask=1 OR sg.cost_price IS NULL)",tail);
            Assert.Equal(0,cmd.Parameters["@mask0"].Value);Assert.Equal(1,cmd.Parameters["@mask1"].Value);
            Assert.Equal(1,cmd.Parameters["@mask2"].Value);
        }
        else Assert.DoesNotContain("sg.cost_price IS NULL",tail);
        Assert.Contains("sg.supplier_id IS NOT NULL",tail);
        Assert.Contains("AND c.locked=0 AND ISNULL(p.out_of_kp,0)=0",tail);
        Assert.DoesNotContain("p.work_cost",tail);Assert.DoesNotContain("p.work_sell",tail);
        Assert.DoesNotContain("{{",tail);
        Assert.Contains("sg.cost_price IS NULL",SqlPlainPositionRead.SummarySupplierWorkCostReceiptEligibility);
        Assert.DoesNotContain("requested.mask",SqlPlainPositionRead.SummarySupplierWorkSellWithFactReceiptEligibility);
    }

    [Fact]
    public void BorrowedOptionalSupplierOperandsRequireExactNativeInvoiceAndProcurementIncludingZero()
    {
        SqlServerCostSummary.SummarySupplierWitness Witness(long procurement,double? fact)=>new(procurement,5,"", "supplier",2,3,"root","pcs","kp",null)
            {NativeInvoiceFact=fact};
        var suppliers=new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>
            {[19]=Witness(70,null),[20]=Witness(71,0d),[21]=Witness(72,null)};
        var noFact=new Dictionary<long,SqlServerCostSummary.SupplierWorkInput>
            {[19]=new(70,null,2.67500049),[21]=new(72,-0d,Math.BitIncrement(12d))};
        var fact=new Dictionary<long,SqlServerCostSummary.SupplierWorkInput>{[20]=new(71,4d,5d,0d)};
        (long ContractId,long PositionId)[] keys=[(7,19),(7,20),(7,21)];
        IReadOnlyDictionary<long,SqlServerCostSummary.SupplierWorkInput>? Read(int prefix=1)=>
            SqlServerCostSummary.PlainProbeExclusions.SelectSupplierInputs(7,keys,suppliers,prefix,noFact,fact);
        var selected=Read();
        Assert.NotNull(selected);Assert.Equal(3,selected.Count);Assert.Equal(fact[20],selected[20]);
        Assert.True(SqlWriteValue.From(selected[21].Cost).MatchesNative(-0d));
        Assert.Null(Read(2)); // actual zero cannot become a required no-fact row
        fact[20]=fact[20] with {Fact=null};Assert.Null(Read());
        fact[20]=fact[20] with {Fact=-0d};Assert.Null(Read()); // raw SQL FLOAT bit evidence
        fact[20]=fact[20] with {Fact=0d,ProcurementId=73};Assert.Null(Read());
        fact[20]=fact[20] with {ProcurementId=71};Assert.NotNull(Read());
        keys[2]=(7,19);Assert.Null(Read());
        keys[2]=(8,21);Assert.Null(Read());
    }

    [Theory]
    [InlineData(-1,6)]
    [InlineData(3,2)] // one required SQL result is absent, discard ALL optional operands on overflow
    public void MixedBorrowedSupplierPacketPreservesNativePrefixWithoutOptionalPartialPublication(int bad,int expectedCount)
    {
        var epoch=Guid.NewGuid();
        (long ContractId,long PositionId)[] targets=[(7,19),(7,20),(7,21),(7,22)];
        var raw=new Dictionary<long,SqlServerCostSummary.SupplierWorkInput>{
            [19]=new(70,null,2.67500049),[20]=new(71,1d,2d),[21]=new(72,0d,-0d,0d),[22]=new(73,5d,Math.BitIncrement(9d))};
        var ordinary=new Dictionary<long,SqlServerCostSummary.NativeRoot>{[8]=new(1d,2d,null,3d,4d)};
        var ordinaryNames=Enumerable.Range(0,12).Select(i=>"c"+i).ToArray();
        var supplierNames=Enumerable.Range(0,13).Select(i=>"s"+i).ToArray();
        object?[] Supplier(int i)=>[epoch,3L,2L,i==bad?new string('я',SqlWriteBinaryCodec.MaxTextLength+1):"supplier","pcs",null,null,"KP","System","kp",i,null,targets[i].PositionId];
        object?[][] ordinaryRows=[[epoch,3L,2L,"Корень","шт",null,null,"КП","Раздел","kp",8L,null]];
        using var reader=ScriptedReader.Of((ordinaryNames,ordinaryRows),(supplierNames,[Supplier(0),Supplier(2),Supplier(3)]));
        var projected=new List<SqlPurchasePriceOriginal>();
        Assert.True(SqlPositionFeedProjection.DecodeOpeningNumbers(reader,7,SqlPositionFeedProjection.SummaryDraftFields,
            ordinary.Keys.ToHashSet(),ordinary,default,result=>projected.AddRange(result.Numbers),expectSupplier:true));
        Assert.Equal(5,projected.Count);
        var native=SqlPlainPositionRead.DecodeBorrowedSupplierOpening(reader,targets,raw,epoch,default,noFactCount:2);
        Assert.Equal(expectedCount,native.Count);Assert.Equal(19L,native[0].PositionId);Assert.Null(native[0].Price.Value);
        Assert.True(native[1].Price.MatchesNative(2.67500049d));
        if(bad<0)
        {
            Assert.Equal(21L,native[2].PositionId);Assert.True(native[2].Price.MatchesNative(0d));
            Assert.True(native[3].Price.MatchesNative(-0d));
            Assert.True(native[5].Price.MatchesNative(Math.BitIncrement(9d)));
        }
        raw[19]=raw[19] with {Fact=0d};
        using var forbidden=ScriptedReader.Of((supplierNames,[Supplier(0)]));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlPlainPositionRead.DecodeBorrowedSupplierOpening(forbidden,targets,raw,epoch,default,noFactCount:2));
    }

    private static System.Data.DataTable ProofRows(params long[] ids)
    {
        var rows = new System.Data.DataTable();
        Type[] types = [typeof(Guid),typeof(long),typeof(long),typeof(string),typeof(string),typeof(long),
            typeof(string),typeof(string),typeof(string),typeof(string),typeof(long),typeof(string)];
        for (var i = 0; i < types.Length; i++) rows.Columns.Add("c" + i, types[i]);
        var epoch = Guid.NewGuid();
        foreach (var id in ids)
            rows.Rows.Add(epoch, 1L, 2L, null, null, null, null, null, null, null, id, null);
        return rows;
    }

    private static string Source(string project, string path)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", project, path)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", project, path));
    }
}
