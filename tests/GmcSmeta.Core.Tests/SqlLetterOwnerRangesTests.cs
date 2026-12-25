using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlLetterOwnerRangesTests
{
    [Fact]
    public void LetterRangesHaveNativeGuidLeadingKeysAndKeepTheExistingBigintRangeProof()
    {
        Assert.Equal(new[]{("gmc_letter_files","letter_id"),("gmc_letter_history","letter_id"),("gmc_letter_releases","letter_id")},
            SqlLetterOwnerRanges.Ranges);
        var sql=SqlLetterOwnerRanges.RangeProofSql;
        for(var i=0;i<SqlLetterOwnerRanges.Ranges.Length;i++)
            Assert.Contains($"({i+1},N'dbo.{SqlLetterOwnerRanges.Ranges[i].Table}',N'letter_id')",sql);
        foreach(var evidence in new[]{"TYPE_ID(N'uniqueidentifier')","c.max_length=16","c.is_nullable=0","c.is_computed=0",
            "c.user_type_id=c.system_type_id","k.key_ordinal=1","k.is_included_column=0","i.type IN(1,2)",
            "i.has_filter=0","i.is_disabled=0","i.is_hypothetical=0","i.allow_row_locks=1","st.is_memory_optimized=0"})
            Assert.Contains(evidence,sql);
        var old=SqlCatalogFillWorkRanges.BuildLeadingRangeProof([("positions","catalog_item_id")]);
        Assert.Contains("TYPE_ID(N'bigint')",old);
        Assert.Contains("c.max_length=8 AND c.is_computed=0",old);
        Assert.DoesNotContain("uniqueidentifier",old);
        Assert.DoesNotContain("c.is_nullable=0",old);
        Assert.Equal("WITH (HOLDLOCK,ROWLOCK,FORCESEEK ([ix]]guid] (letter_id)))",
            SqlCatalogFillWorkRanges.Seek("ix]guid","letter_id",true));
    }

    [Fact]
    public void ExactOwnerShapePreservesPhysicalGuidAndBigintNamespacesAndTrustedEdges()
    {
        var shape=SqlLetterOwnerRanges.NativeOwnerPredicate;
        foreach(var evidence in new[]{"(N'dbo.gmc_letters',N'id',N'uniqueidentifier',16,0)",
            "(N'dbo.gmc_letter_files',N'id',N'uniqueidentifier',16,0)",
            "(N'dbo.gmc_letter_sending',N'letter_id',N'uniqueidentifier',16,0)",
            "(N'dbo.gmc_letter_history',N'id',N'bigint',8,1)","(N'dbo.gmc_letter_releases',N'id',N'bigint',8,1)",
            "i.is_primary_key=1 AND i.is_unique=1","tail.key_ordinal>1","c.is_identity=wanted.identity_col",
            "fk.is_disabled=0 AND fk.is_not_trusted=0 AND fk.is_not_for_replication=0",
            "fk.delete_referential_action=0 AND fk.update_referential_action=0",
            "fk.referenced_object_id=OBJECT_ID(N'dbo.gmc_letters',N'U')",
            "child.name=N'letter_id' AND child.system_type_id=TYPE_ID(N'uniqueidentifier')",
            "more.constraint_column_id>1"})
            Assert.Contains(evidence,shape);
        Assert.DoesNotContain("payload_json",shape); // range readiness is not a draft preimage
    }

    [Theory]
    [InlineData(0,0,0,3)]
    [InlineData(1,0,0,2)]
    [InlineData(1,2,0,1)]
    [InlineData(1,2,3,0)]
    [InlineData(3,3,99,2)]
    public void PartialOrForeignRangeSlotsNeverAttestTheCompleteOwner(int first,int second,int third,int missing)
    {
        var absent=SqlLetterOwnerRanges.Missing([first,second,third]);
        Assert.Equal(missing,absent.Length);
        Assert.Equal(missing==0,new SqlLetterOwnerRanges.Status(true,absent).Ready);
        Assert.False(new SqlLetterOwnerRanges.Status(false,absent).Ready);
        Assert.All(absent,slot=>Assert.InRange(slot,1,3));
    }

    [Fact]
    public void RangePreparationOnlyCreatesMissingIndexAndLeavesDurableGuidFenceClosed()
    {
        for(var slot=1;slot<=3;slot++)
        {
            var sql=SqlLetterOwnerRanges.CreateSql(slot);
            var (table,key)=SqlLetterOwnerRanges.Ranges[slot-1];
            Assert.Contains($"CREATE NONCLUSTERED INDEX [IX_s1_{table}_letter_id] ON dbo.[{table}]([{key}])",sql);
            Assert.True(sql.IndexOf("THROW 51006",StringComparison.Ordinal)<sql.IndexOf("CREATE NONCLUSTERED INDEX",StringComparison.Ordinal));
            foreach(var forbidden in new[]{"DROP ","ALTER ","INSERT ","UPDATE ","DELETE ","gmc_write_adapters","gmc_write_operations"})
                Assert.DoesNotContain(forbidden,sql);
        }
        Assert.Throws<ArgumentOutOfRangeException>(()=>SqlLetterOwnerRanges.CreateSql(0));
        Assert.Throws<ArgumentOutOfRangeException>(()=>SqlLetterOwnerRanges.CreateSql(4));
        var target=new SqlWriteTarget(SqlWriteEntity.Letter,Guid.NewGuid(),"state");
        var intent=new SqlWriteIntent(Guid.NewGuid(),Guid.NewGuid(),"letter_probe",
            [new(target,SqlWriteValue.From(null),SqlWriteValue.From("draft"))],protocolEpoch:Guid.NewGuid());
        Assert.Throws<SqlWriteDependencyException>(intent.RequireDurableTargets);
        Assert.DoesNotContain("letter_probe",SqlWriteProtocolAdmission.RuntimeInstallKinds);
    }

    [Fact]
    public void OnlyTheExistingAuthorizedAdministrativeTransactionCanPrepareTheRanges()
    {
        string Source(string file)
        {
            DirectoryInfo? root=new(AppContext.BaseDirectory);
            while(root is not null && !File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx"))) root=root.Parent;
            Assert.NotNull(root);
            return File.ReadAllText(Path.Combine(root!.FullName,file));
        }
        var admin=Source("src/GmcSmeta.Core/Db/SqlRuntimeObjectCreateUpgrade.cs");
        var method=admin.Split("internal static bool PrepareLetterRanges(")[1].Split("\n    }")[0];
        var guard=method.IndexOf("RequireUpgrade(conn,tx,target,deployment,epoch);",StringComparison.Ordinal);
        var prepare=method.IndexOf("SqlLetterOwnerRanges.Ensure(conn,tx,requireNativeOwnerShape:true)",StringComparison.Ordinal);
        Assert.True(guard>=0 && prepare>guard && method.IndexOf("RequireExactInstallation(conn,tx,deployment,epoch);",StringComparison.Ordinal)>prepare);
        var installer=Source("src/GmcSmeta.Core/Db/SqlRuntimeInstaller.cs");
        Assert.Contains("SqlLetterOwnerRanges.Ensure(conn,tx,requireNativeOwnerShape:false)",installer);
        var cli=Source("tools/runtime-setup/GmcSmeta.RuntimeSetup/Program.cs");
        var status=cli.Split("if (letterRangesStatus)")[1].Split("if (catalogStatus)")[0];
        Assert.Contains("IsolationLevel.Snapshot",status);
        Assert.Contains("HasExactInstallation",status);
        Assert.Contains("SqlLetterOwnerRanges.ReadStatus",status);
        Assert.Contains("DurableGuidWriterReady=false",status);
        Assert.DoesNotContain("Backup(",status);
        Assert.DoesNotContain("Ensure(",status);
        var upgrade=cli.Split("if (upgrade)")[1].Split("if(args[0]==\"--status\")")[0];
        Assert.True(upgrade.IndexOf("Backup(conn, target",StringComparison.Ordinal)<
            upgrade.IndexOf("SqlRuntimeObjectCreateUpgrade.PrepareLetterRanges",StringComparison.Ordinal));
        Assert.Contains("\"--prepare-letter-ranges\" or \"--prepare-catalog-purchase\"",upgrade);
        Assert.Contains("UNKNOWN_COMMIT_REQUIRES_INSPECTION",upgrade);
    }
}
