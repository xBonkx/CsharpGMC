using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ContractCopyGraphSourceTests
{
    private static string Read(string name)
    {
        const string relative = "src/GmcSmeta.Core/Db";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, relative, name));
    }

    [Fact]
    public void CallerOwnsCopyTransactionAndPublicationBetweenNativeWritesAndProof()
    {
        var route = Read("SqlServerWorkspace.cs").Split("public static long CopyContract(")[1]
            .Split("// ---------------------------------------------------------------- внутреннее копирование")[0];
        var boundary = route.IndexOf("internal static long CopyContractInTransaction(", StringComparison.Ordinal);
        Assert.True(boundary >= 0);
        var wrapper = route[..boundary];
        var core = route[boundary..];
        var dispatch = wrapper.IndexOf("CopyContractInTransaction(conn, tx, sourceId, v, withPositions,", StringComparison.Ordinal);
        var revision = wrapper.IndexOf("_ => BumpRevision(conn, tx)", StringComparison.Ordinal);
        var commit = wrapper.IndexOf("tx.Commit()", StringComparison.Ordinal);
        Assert.True(dispatch >= 0 && dispatch < revision && revision < commit);
        Assert.Contains("CheckRevision(conn, tx, expectedRevision)", wrapper);
        Assert.Contains("ArgumentNullException.ThrowIfNull(afterCopy)", core);
        Assert.Contains("ReferenceEquals(tx.Connection, conn)", core);
        Assert.Contains("tx.IsolationLevel != IsolationLevel.Serializable", core);
        Assert.DoesNotContain("BeginTransaction", core);
        Assert.DoesNotContain("BumpRevision", core);
        Assert.DoesNotContain("tx.Commit()", core);
        var afterCopy = core.IndexOf("afterCopy(id);", StringComparison.Ordinal);
        var copy = core.IndexOf("CopyStructure(conn, tx, sourceId, id)", StringComparison.Ordinal);
        var proof = core.IndexOf("VerifyCopiedTarget(createdEvidence, agreementId);", StringComparison.Ordinal);
        var map = core.IndexOf("SqlPositionCopy.VerifyContractMap(conn, tx, sourceId, id, withPositions);", StringComparison.Ordinal);
        Assert.True(copy >= 0 && copy < afterCopy && afterCopy < proof && proof < map);
    }

    [Fact]
    public void CopyProvesOnlyItsNewLegalAgreementAfterRevisionUsingExistingPkProbe()
    {
        var bind = Read("SqlServerAgreements.cs").Split("internal static long? AttachNewDocument(")[1..];
        Assert.Equal(2, bind.Length);
        Assert.Contains("out _, preferred, sourceId, validateNewAnnex", bind[0]);
        Assert.Contains("createdAgreementId = null;", bind[1]);
        var creation = bind[1].Split("if (id is null && cards.Count == 0)")[1];
        var save = creation.IndexOf("id=Save(conn,tx,draft);", StringComparison.Ordinal);
        var owned = creation.IndexOf("createdAgreementId = id;", StringComparison.Ordinal);
        var selected = creation.IndexOf("cards=new[]", StringComparison.Ordinal);
        Assert.True(save >= 0 && save < owned && owned < selected);

        var route = Read("SqlServerWorkspace.cs").Split("internal static long CopyContractInTransaction(")[1]
            .Split("// ---------------------------------------------------------------- внутреннее копирование")[0];
        var capture = route.IndexOf("out createdAgreementId", StringComparison.Ordinal);
        var revision = route.IndexOf("afterCopy(id);", StringComparison.Ordinal);
        var verify = route.IndexOf("VerifyCopiedTarget(createdEvidence, agreementId);", StringComparison.Ordinal);
        Assert.True(capture >= 0 && capture < revision && revision < verify);
        Assert.Contains("(!legalEnabled || agreementId != createdAgreementId)", route);
        Assert.Contains("createdAgreementId is null ? \"\" :", route);
        Assert.Contains("a.id=d.agreement_id AND a.object_id=d.object_id AND a.archived=0", route);
        Assert.Contains("a.id=@createdAgreement AND NOT EXISTS(", route);
        Assert.Contains("SELECT DATALENGTH(d.number),CONVERT(varbinary(max),d.number),@legalDate,d.company_id", route);
        Assert.Contains("EXCEPT SELECT DATALENGTH(a.number),CONVERT(varbinary(max),a.number),a.agreement_date,a.company_id", route);
    }

    [Fact]
    public void WholeContractGraphIsProvedAfterRevisionBeforeCommit()
    {
        var code = Read("SqlServerWorkspace.cs").Split("public static long CopyContract(")[1];
        var begin = code.IndexOf("BeginCrossDocumentMap(conn, tx)", StringComparison.Ordinal);
        var copy = code.IndexOf("CopyStructure(conn, tx, sourceId, id)", StringComparison.Ordinal);
        var afterCopy = code.IndexOf("afterCopy(id);", StringComparison.Ordinal);
        var proof = code.IndexOf("VerifyContractMap(conn, tx, sourceId, id, withPositions)", StringComparison.Ordinal);
        Assert.True(begin >= 0 && begin < copy && copy < afterCopy && afterCopy < proof);
        Assert.Contains("INSERT #cross_copy_sections", code);
        Assert.Contains("inserted.parent_id INTO @made", code);
    }

    [Fact]
    public void CopyProvesItsCreatedTimestampAndInitialHeaderAfterRevision()
    {
        var route = Read("SqlServerWorkspace.cs").Split("public static long CopyContract(")[1]
            .Split("// ---------------------------------------------------------------- внутреннее копирование")[0];
        Assert.Contains("CONVERT(varbinary(max),INSERTED.created_at) INTO @created", route);
        Assert.Contains("createdEvidence = ReadCreatedContractEvidence(created)", route);
        Assert.Contains("CONVERT(varbinary(max),d.created_at),d.kp_phase,d.note,d.source_file,d.source_sheet,d.locked_by", route);
        var afterCopy = route.IndexOf("afterCopy(id);", StringComparison.Ordinal);
        var proof = route.IndexOf("VerifyCopiedTarget(createdEvidence, agreementId)", StringComparison.Ordinal);
        var map = route.IndexOf("SqlPositionCopy.VerifyContractMap", StringComparison.Ordinal);
        Assert.True(afterCopy >= 0 && afterCopy < proof && proof < map);
        Assert.Contains("MatchesCopiedContractInitialValues(actual, initialStart, created.CreatedAt, phase)", route);
    }

    [Fact]
    public void CopyBindsOriginalNativeDiscountBeforeAuditAndBothDiscountsAfterRevision()
    {
        var writer = Read("SqlServerWorkspace.cs").Split("public static long CopyContract(")[1];
        var capture = writer.IndexOf("ReadSourceContract(conn, tx, sourceId, SqlSchemaCompatibility.HasPreviewColumns(conn))", StringComparison.Ordinal);
        var audit = writer.IndexOf("Log(conn, tx", StringComparison.Ordinal);
        var dml = writer.IndexOf("UPDATE dst SET discount_percent=src.discount_percent", StringComparison.Ordinal);
        var afterCopy = writer.IndexOf("afterCopy(id);", StringComparison.Ordinal);
        var proof = writer.IndexOf("VerifyCopiedTarget(createdEvidence, agreementId)", StringComparison.Ordinal);
        var map = writer.IndexOf("SqlPositionCopy.VerifyContractMap", StringComparison.Ordinal);
        Assert.True(capture >= 0 && capture < audit && audit < dml && dml < afterCopy && afterCopy < proof && proof < map);
        Assert.Contains("captureDiscount ?", writer);
        Assert.Contains("src.DiscountPercent is null ?", writer);
        Assert.Contains("s.discount_percent,d.discount_percent", writer);
        Assert.Contains("MatchesCopiedContractDiscount(actual, 22, discount)", writer);
    }

    [Fact]
    public void CopyDiscountProofDistinguishesSqlNullZeroAndBitExactDriftOnEitherSide()
    {
        const double original = 7.375d;
        Assert.True(Matches(original, original, original));
        Assert.True(Matches(null, null, null));
        Assert.False(Matches(null, null, 0d));
        Assert.False(Matches(0d, null, 0d));
        Assert.False(Matches(original, original, double.BitIncrement(original)));
        Assert.False(Matches(original, double.BitIncrement(original), original));
        Assert.False(Matches(original, 10d, 10d));

        static bool Matches(double? expected, double? source, double? target)
        {
            using var table = new DataTable();
            table.Columns.Add("source", typeof(double));
            table.Columns.Add("target", typeof(double));
            table.Rows.Add((object?)source ?? DBNull.Value, (object?)target ?? DBNull.Value);
            using var reader = table.CreateDataReader();
            Assert.True(reader.Read());
            return SqlServerWorkspace.MatchesCopiedContractDiscount(reader, 0, SqlWriteValue.From(expected));
        }
    }

    [Theory]
    [InlineData(-1, false, "volumes", true)]
    [InlineData(-1, false, "", true)]
    [InlineData(0, false, "volumes", false)]
    [InlineData(0, true, "volumes", false)]
    [InlineData(1, false, "volumes", false)]
    [InlineData(1, true, "", false)]
    [InlineData(2, false, "volumes", false)]
    [InlineData(3, false, "volumes", false)]
    [InlineData(4, false, "", false)]
    [InlineData(5, false, "", false)]
    [InlineData(5, true, "volumes", false)]
    public void InitialCopyHeaderProofMatchesExactTimePhaseAndResetFields(int changed, bool makeNull, string phase, bool expected)
    {
        using var table = new DataTable();
        table.Columns.Add("unrelated", typeof(long));
        table.Columns.Add("timestamp", typeof(byte[]));
        for (int i = 1; i < 6; i++) table.Columns.Add("text" + i, typeof(string));
        byte[] originalTime = [7, 12, 31, 0, 0, 9];
        object[] values = [42L, originalTime, phase, "", "", "", ""];
        if (changed >= 0)
            values[changed + 1] = makeNull ? DBNull.Value
                : changed == 0 ? new byte[] { 7, 12, 31, 0, 0, 8 }
                : changed == 1 ? phase + " " : " ";
        table.Rows.Add(values);
        using var reader = table.CreateDataReader();
        Assert.True(reader.Read());
        Assert.Equal(expected, SqlServerWorkspace.MatchesCopiedContractInitialValues(reader, 1, originalTime, phase));
    }

    [Theory]
    [InlineData("[order]", "dst_order", false)]
    [InlineData("name", "dst_name", true)]
    [InlineData("heading", "dst_heading", true)]
    [InlineData("source_num", "dst_source_num", true)]
    [InlineData("smr_amount", "dst_smr_amount", true)]
    public void WholeContractCopyKeepsNativeSectionOutputForTerminalProof(string column, string staged, bool binary)
    {
        var copy = Read("SqlServerWorkspace.cs").Split("private static void CopyStructure(")[1];
        var output = copy.Split("OUTPUT {source},inserted.id,{originalParent},")[1].Split(" INTO @made")[0];
        var target = "d." + column;
        Assert.Contains(binary ? $"CONVERT(varbinary(max),inserted.{column})" : $"inserted.{column}", output);
        var stage = copy.Split("const string map = \"")[1].Split('"')[0].Split(',');
        Assert.Contains(staged, stage);
        Assert.Contains("INSERT #cross_copy_sections(\").Append(map).Append(\") SELECT \").Append(map).Append(\" FROM @made;", copy);
        Assert.Contains("IF @@ROWCOUNT<>1 THROW", copy);
        Assert.Contains("expected.Count != 0", copy);

        var code = Read("SqlPositionCopy.cs");
        var proof = code.Split("internal static void VerifyContractMap(")[1].Split("private static void CopyCore(")[0];
        var proofSection = proof[..proof.IndexOf("Contract copy section map changed", StringComparison.Ordinal)];
        Assert.Contains(binary ? $"DATALENGTH(k.{staged}),k.{staged}" : $"k.{staged}", proofSection);
        Assert.Contains(binary ? $"DATALENGTH({target}),CONVERT(varbinary(max),{target})" : target, proofSection);
        Assert.Contains("EXCEPT SELECT s.contract_id,d.contract_id,s.parent_id,d.parent_id", proofSection);
    }

    [Theory]
    [InlineData("qty")]
    [InlineData("price")]
    [InlineData("purchase_price")]
    [InlineData("work_price")]
    [InlineData("work_sell")]
    [InlineData("work_cost")]
    [InlineData("num")]
    [InlineData("basis")]
    [InlineData("name")]
    [InlineData("unit")]
    [InlineData("note")]
    [InlineData("area_manual")]
    [InlineData("cost_note")]
    [InlineData("cost_color")]
    public void BothCopyRoutesBindEachNativeFieldBeforeTriggers(string field)
    {
        var code = Read("SqlPositionCopy.cs");
        Assert.Contains($"CONVERT(varbinary(max),inserted.{field})", code);
        Assert.Contains($"{field}_native varbinary(max) NULL", code);
        Assert.Contains($"k.{field}_native", code);
        Assert.Contains($"CONVERT(varbinary(max),s.{field})", code);
        Assert.Contains($"CONVERT(varbinary(max),d.{field})", code);
        var section = code.Split("internal static void VerifySectionMap(")[1]
            .Split("internal static void VerifyContractMap(")[0];
        Assert.Contains("PositionNativeWitness", section);
        Assert.Contains($"k.{field}_native", SqlPositionCopy.PositionNativeWitness);
    }

    [Theory]
    [InlineData("", "", false)]
    [InlineData("qty", "d", true)]
    [InlineData("price", "s", true)]
    [InlineData("purchase_price", "d", true)]
    [InlineData("work_price", "d", true)]
    [InlineData("work_sell", "sd", true)]
    [InlineData("work_cost", "sd", true)]
    public void TerminalNativeMoneyProjectionRejectsInjectedDrift(string field, string side, bool rejected)
    {
        var code = SqlPositionCopy.PositionNativeWitness;
        var comparison = System.Text.RegularExpressions.Regex.Match(code,
            @"(?s)SELECT k\.qty_native,.*?CONVERT\(varbinary\(max\),d\.work_cost\)");
        Assert.True(comparison.Success, "Terminal proof does not compare the two rows with the saved pre-trigger bytes.");

        // Supply already-converted SQL-native blobs. Run the exact SELECT/EXCEPT
        // witness projection in memory, replacing only SQL Server's byte conversion.
        var sqliteComparison = System.Text.RegularExpressions.Regex.Replace(comparison.Value,
            @"CONVERT\(varbinary\(max\),([sd]\.\w+)\)", "$1");
        string[] fields = ["qty", "price", "purchase_price", "work_price", "work_sell", "work_cost"];
        static string Parameters(string alias, int count) =>
            string.Join(',', Enumerable.Range(0, count).Select(i => $"@{alias}{i}"));
        using var conn = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"WITH k({string.Join(',', fields.Select(f => f + "_native"))}) AS (SELECT {Parameters("k", fields.Length)})," +
            $"s({string.Join(',', fields)}) AS (SELECT {Parameters("s", fields.Length)})," +
            $"d({string.Join(',', fields)}) AS (SELECT {Parameters("d", fields.Length)}) " +
            $"SELECT EXISTS({sqliteComparison}) FROM k CROSS JOIN s CROSS JOIN d;";
        for (var index = 0; index < fields.Length; index++)
        {
            var name = fields[index];
            var value = index + 0.125d;
            object original = name == "purchase_price" ? DBNull.Value : BitConverter.GetBytes(value);
            object drift = name switch
            {
                "purchase_price" => BitConverter.GetBytes(0d),
                "work_price" => DBNull.Value,
                _ => BitConverter.GetBytes(double.BitIncrement(value))
            };
            cmd.Parameters.AddWithValue($"@k{index}", original);
            cmd.Parameters.AddWithValue($"@s{index}", name == field && side.Contains('s') ? drift : original);
            cmd.Parameters.AddWithValue($"@d{index}", name == field && side.Contains('d') ? drift : original);
        }
        Assert.Equal(rejected ? 1L : 0L, SqlInteger.RequireInt64(cmd.ExecuteScalar()));
    }

    [Fact]
    public void ContractCopyEntryConfirmsNativeAndRemappedAreaMetadataBeforeCommit()
    {
        var ui = Read("../../GmcSmeta.App/MainWindow.SqlServer.cs");
        Assert.Contains("SqlServerWorkspace.CopyContract(captured.Connection, sourceId, data, revision)", ui);
        var route = Read("SqlServerWorkspace.cs").Split("public static long CopyContract(")[1];
        Assert.Contains("extra => AreaCollapsePlan.RemapOriginalLocation(extra, made)", route);
        var revision = route.IndexOf("afterCopy(id);", StringComparison.Ordinal);
        var proof = route.IndexOf("SqlPositionCopy.VerifyContractMap(conn, tx, sourceId, id, withPositions);", StringComparison.Ordinal);
        Assert.True(revision >= 0 && revision < proof);

        var code = Read("SqlPositionCopy.cs");
        var copySection = code.Split("internal static void CopyMappedSection(")[1]
            .Split("internal static void VerifySectionMap(")[0];
        Assert.Contains("wholeContract: false, null,", copySection);
        var sectionProof = code.Split("internal static void VerifySectionMap(")[1]
            .Split("internal static void VerifyContractMap(")[0];
        Assert.Contains("PositionNativeWitness", sectionProof);

        var contractProof = code.Split("internal static void VerifyContractMap(")[1]
            .Split("private static void CopyCore(")[0];
        Assert.Contains("PositionNativeWitness", contractProof);
        const string shared = SqlPositionCopy.PositionNativeWitness;
        Assert.Contains("CASE WHEN k.dst_extra_remapped=1 THEN k.src_extra ELSE k.dst_extra END", shared);
        Assert.Contains("SELECT DATALENGTH(k.dst_extra),k.dst_extra", shared);
        Assert.Contains("EXCEPT SELECT DATALENGTH(d.extra_json),CONVERT(varbinary(max),d.extra_json)", shared);

        var batch = code.Split("private static void InsertBatch(")[1];
        Assert.Contains("const string extraColumns =", batch);
        Assert.Contains("WHILE @i<@count", batch);
        Assert.Contains("FROM @plan WHERE seq=@i", batch);
        Assert.Contains("SET @i+=1", batch);
        Assert.True(batch.IndexOf("WHILE @i<@count", StringComparison.Ordinal) <
            batch.IndexOf("INSERT dbo.positions", StringComparison.Ordinal));
        Assert.Contains("IF @@ROWCOUNT<>1 THROW 51007,'Source position changed during copy'", batch);
        Assert.Contains("dst_extra_remapped,dst_extra,src_extra", batch);
        Assert.Contains("var remapped = remapExtra(originalExtra)", batch);
        Assert.Contains("!string.Equals(originalExtra, remapped, StringComparison.Ordinal)", batch);
        Assert.Contains("CASE WHEN @changed=1 THEN @newExtra ELSE p.extra_json END", batch);
        Assert.Contains("var extra = \"0,NULL,NULL\"", batch);
        Assert.Contains(",@changed,CONVERT(varbinary(max),inserted.extra_json)", batch);
        Assert.Contains(".Value = remapped;", batch);
        Assert.Contains("CONVERT(varbinary(max),@oldExtra),inserted.catalog_item_id", batch);
        Assert.Contains("[order]{extraColumns},formula,catalog_item_id,source_row{nativeColumns} FROM @made;", batch);
        Assert.Contains("IF @@ROWCOUNT<>1 THROW", batch);
    }

    [Fact]
    public void WholeContractGraphChecksPhysicalOwnershipEdgesAndBothMembershipDirections()
    {
        var code = Read("SqlPositionCopy.cs");
        Assert.Contains("InsertBatch(connection, transaction, systems, chunk, made, remapExtra);", code);
        var proof = code.Split("internal static void VerifyContractMap(")[1]
            .Split("private static void CopyCore(")[0];
        Assert.Contains("SELECT @source,@target,k.src_parent,k.dst_parent", proof);
        Assert.Contains("d.contract_id=@target AND k.dst IS NULL", proof);
        Assert.Contains("s.contract_id=@source AND k.src IS NULL", proof);
        Assert.Contains("LEFT JOIN #cross_copy_positions p ON p.src=k.src_parent AND p.dst=k.dst_parent", proof);
        Assert.Contains("SELECT k.src_system,k.dst_system,k.src_parent,k.dst_parent", proof);
        Assert.Contains("k.catalog_item_id,k.catalog_item_id,k.source_row,k.source_row", proof);
        Assert.Contains("s.catalog_item_id,d.catalog_item_id,s.source_row,d.source_row", proof);
        Assert.Contains("WHERE p.dst IS NULL", proof);
        Assert.Contains("WHERE p.src IS NULL", proof);
        Assert.Contains("IF @withPositions=0", proof);
    }
}
