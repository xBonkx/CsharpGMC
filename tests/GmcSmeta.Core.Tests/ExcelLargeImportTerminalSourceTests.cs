using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ExcelLargeImportTerminalSourceTests
{
    [Theory]
    [InlineData("SqlServerExcelAppend.cs", "public static SqlServerDatabase.SaveResult Append(", "BumpPositionRevision(conn, tx)")]
    [InlineData("SqlServerExcelImport.cs", "public static ExcelImportSaved Import(", "BumpRevision(conn, tx)")]
    public void ExistingNativeBatchProofRunsAfterTheLastRevisionWriteAndBeforeCommit(
        string file, string signature, string revisionCall)
    {
        var source=Source(file);
        var at=source.IndexOf(signature,StringComparison.Ordinal);
        var until=source.IndexOf("internal static ",at,StringComparison.Ordinal);
        var route=source[at..until];
        var apply=route.IndexOf("ApplyInTransaction(conn, tx",StringComparison.Ordinal);
        var bump=route.IndexOf(revisionCall,StringComparison.Ordinal);
        var proof=route.IndexOf("SqlServerExcelPositionBatch.Verify(conn, tx",StringComparison.Ordinal);
        var commit=route.IndexOf("tx.Commit()",StringComparison.Ordinal);
        Assert.True(apply>=0 && bump>apply && proof>bump && commit>proof,
            "The existing exact Excel graph proof must run after the last write but before COMMIT.");
        Assert.Equal(2,route.Split("SqlServerExcelPositionBatch.Verify(",StringSplitOptions.None).Length);
    }

    [Theory]
    [InlineData("SqlServerExcelImport.cs", "VerifyApplied(conn, tx, applied")]
    [InlineData("SqlServerExcelAppend.cs", "VerifyAppendOwner(conn, tx, contractId, objectId")]
    public void NativeOwnerProofCannotBeInvalidatedByTheRevisionWrite(string file, string ownerProof)
    {
        var route = Source(file).Split("internal static ", 2, StringSplitOptions.None)[0];
        var graph = route.IndexOf("SqlServerExcelPositionBatch.Verify(conn, tx", StringComparison.Ordinal);
        var owner = route.IndexOf(ownerProof, StringComparison.Ordinal);
        var commit = route.IndexOf("tx.Commit()", StringComparison.Ordinal);
        Assert.True(graph >= 0 && owner > graph && commit > owner);
        Assert.Contains("cancellationToken.ThrowIfCancellationRequested()", route[owner..commit]);
        Assert.Contains("COMMIT импорта не подтверждён", route[commit..]);
    }

    [Fact]
    public void NewImportRejectsAStampedAnnexNumberOnlyOnTheLegalSchema()
    {
        var headers = Source("SqlServerExcelImport.Headers.cs");
        var legal = headers.IndexOf("+ (legalSchema ? ", StringComparison.Ordinal);
        var agreement = headers.IndexOf("agreement_id=@agreement", legal, StringComparison.Ordinal);
        var annex = headers.IndexOf("AND DATALENGTH(annex_number)=0", agreement, StringComparison.Ordinal);
        var reject = headers.IndexOf("THROW 51007", agreement, StringComparison.Ordinal);
        Assert.True(legal >= 0 && agreement > legal && annex > agreement && reject > annex);
        Assert.DoesNotContain("annex_number", headers[..legal]);
    }

    [Theory]
    [InlineData("#excel_ids")]
    [InlineData("#excel_child_ids")]
    public void TerminalProofUsesTheCatalogIdentityChosenByEachInsert(string map)
    {
        var source=Source("SqlServerExcelPositionBatch.cs");
        Assert.Contains($"CREATE TABLE {map} (idx INT NOT NULL PRIMARY KEY,id BIGINT NOT NULL UNIQUE,catalog_id BIGINT NOT NULL)",source);
        Assert.Contains($"OUTPUT src.idx,INSERTED.id,src.catalog_id INTO {map}(idx,id,catalog_id)",source);

        var verify=source[source.IndexOf("internal static void Verify(",StringComparison.Ordinal)..];
        Assert.Contains("LEFT JOIN dbo.catalog_items c ON c.[key]=r.catalog_key",verify);
        Assert.Contains("c.id<>COALESCE(root.catalog_id,child.catalog_id)",verify);
        Assert.Contains("SELECT p.system_id,p.parent_id,p.catalog_item_id",verify);
        Assert.Contains("COALESCE(m.parent_id,",verify);
        Assert.Contains("var childParent=externalParents is null ? \"parent.id\" : \"COALESCE(parent.id,ext.id)\";",verify);
        Assert.Contains("),COALESCE(root.catalog_id,child.catalog_id)",verify);
        Assert.Contains("THROW 51007,'Excel inserted row differs from source after DML',1",verify);
    }

    [Fact]
    public void ScopedAppendRunsItsSingleTerminalProofAfterTheJournalBeforeCommit()
    {
        var core=Source("SqlServerExcelAppend.cs");
        Assert.DoesNotContain("SqlServerExcelPositionBatch.Verify(",
            core[core.IndexOf("internal static long ApplyInTransaction",StringComparison.Ordinal)..]);
        var owner=Source("SqlExcelAppendCommand.cs");
        var at=owner.IndexOf("internal SqlWriteReceipt ApplyAndRecord(",StringComparison.Ordinal);
        Assert.True(at >= 0, "Scoped Excel append must own the journal-to-terminal-proof ordering.");
        var until=owner.IndexOf("private long[] ReadAddedIds",at,StringComparison.Ordinal);
        var scope=owner[at..until];
        var marker=scope.IndexOf("WriteMarker(conn, tx",StringComparison.Ordinal);
        var verify=scope.IndexOf("SqlServerExcelPositionBatch.Verify(conn, tx",StringComparison.Ordinal);
        var journal=scope.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)",StringComparison.Ordinal);
        var receipt=scope.IndexOf("return receipt;",StringComparison.Ordinal);
        Assert.True(marker>=0 && journal>marker && verify>journal && receipt>verify);
        Assert.Equal(2,scope.Split("SqlWriteReceiptStore.Record(",StringSplitOptions.None).Length);
        Assert.Equal(3,scope.Split("ImportedDigest(",StringSplitOptions.None).Length);
        var executor=Source("SqlWriteExecutor.cs");
        var dispatch=executor.IndexOf("append.ApplyAndRecord(conn, tx, intent)",StringComparison.Ordinal);
        Assert.True(dispatch>=0 && dispatch<executor.IndexOf("var receipt = adapter.Apply(conn, tx, intent)",StringComparison.Ordinal));
        Assert.True(executor.IndexOf("tx.Commit()",StringComparison.Ordinal)>dispatch);
        Assert.Equal(2,scope.Split("SqlServerExcelPositionBatch.Verify(",StringSplitOptions.None).Length);
    }

    [Fact]
    public void ScopedAppendBaselineAndTerminalOriginalRowsUseExactText()
    {
        static string Row(object? value) => System.Text.Json.JsonSerializer.Serialize(new[] { value });
        // Distinct UTF-16 values alias today; NULL and trailing spaces do not.
        Assert.Equal(Row("\ud800"), Row("\ufffd"));
        Assert.NotEqual(Row(null), Row(""));
        Assert.NotEqual(Row("A"), Row("A "));
        var append = Source("SqlExcelAppendCommand.cs");
        var existing = append[append.IndexOf("private static string ExistingDigest", StringComparison.Ordinal)..
            append.IndexOf("private static string ImportedDigest", StringComparison.Ordinal)];
        static string Compact(string code) => string.Concat(code.Where(c=>!char.IsWhiteSpace(c)));
        static void ContainsCode(string body,string expected) => Assert.Contains(Compact(expected),Compact(body));
        ContainsCode(existing,"return DigestRows(cmd,token,shifts,restored,quantity);");
        var digest=append[append.IndexOf("private static string DigestRows",StringComparison.Ordinal)..
            append.IndexOf("private void RequireIntent",StringComparison.Ordinal)];
        // Non-tail child insertion may normalize the exact proved original rank,
        // never other fields or result sets, after validating native current order.
        ContainsCode(digest,"bool orderResult=pending is not null && result==2;");
        ContainsCode(digest, """
            if(orderResult && pending!.Remove(SqlInteger.ReadInt64(reader,idIndex),out var shift))
            {
                if(fields[orderIndex] is not int order || order!=(restored ? shift.Before : shift.After))throw Stale();
                fields[orderIndex]=shift.Before;
            }
            """);
        ContainsCode(digest,"if(pending is {Count:>0})throw Stale();");
        ContainsCode(digest, """
            if(quantityResult && pendingQuantity!.Remove(SqlInteger.ReadInt64(reader,idIndex),out var edit))
            {
                if(!(restored ? edit.NativeOriginal.Quantity : edit.NextQuantity).MatchesNative(fields[qtyIndex]) ||
                   !(restored ? edit.NativeOriginal.Extra : edit.NextProvenance).MatchesNative(fields[extraIndex]))throw Stale();
                fields[qtyIndex]=edit.NativeOriginal.Quantity.Value!;
                fields[extraIndex]=edit.NativeOriginal.Extra.Value!;
            }
            """);
        ContainsCode(digest,"if(pendingQuantity is {Count:>0})throw Stale();");
        ContainsCode(digest,"try { _ = StrictUtf8.GetByteCount(value); }");
        ContainsCode(digest,"JsonSerializer.Serialize(stream, fields);");
        ContainsCode(Source("SqlExcelAppendCommand.Specification.cs"),
            "ChildShifts,restored:absent,quantity:quantityEvidence?.Edits)!=original.Digest");
        // The conventional and already-verified snapshot routes must both hash the
        // full existing rows for the contract whose native identity is stored.
        ContainsCode(append, """
            var identity = ReadIndependentIdentity(conn, tx, contractId, token, out var protectedGraph);
            return OriginalWithDigest(conn, tx, identity, protectedGraph, token);
            """);
        ContainsCode(Source("SqlExcelAppendCommand.Specification.cs"),
            "var original = OriginalWithDigest(conn, tx, owner, protectedGraph, ct);");
        ContainsCode(append, "new(identity, ExistingDigest(conn, tx, identity.ContractId, excludeAdded: false, token), protectedGraph)");
        Assert.Contains("ExistingDigest(conn, tx, id, excludeAdded: true, default)", append);
    }

    [Fact]
    public void CombinedQuantityUsesTheOneAppendJournalAndVerifiesBothAfterTheJournal()
    {
        var qty=Source("SqlEstimateIdentityCommand.Excel.cs");
        var pairMutation=qty[qty.IndexOf("internal void ApplyCombinedQuantity",StringComparison.Ordinal)..
            qty.IndexOf("internal void VerifyCombinedQuantity",StringComparison.Ordinal)];
        Assert.Contains("RequireCombinedQuantityAdmission(conn,tx,default)",pairMutation);
        Assert.Contains("RequireExcelQuantityTargets(conn,tx,default)",pairMutation);
        Assert.Contains("WriteExcelQuantityPairs(conn,tx)",pairMutation);
        Assert.DoesNotContain("SqlWriteReceiptStore.Record",pairMutation);
        Assert.DoesNotContain("Commit(",pairMutation);
        var spec=Source("SqlExcelAppendCommand.Specification.cs");
        var writer=spec[spec.IndexOf("private SqlWriteReceipt ApplySpecification",StringComparison.Ordinal)..];
        var mutation=writer.IndexOf("quantityCommand?.ApplyCombinedQuantity(conn,tx)",StringComparison.Ordinal);
        var add=writer.IndexOf("InsertExistingRoots(conn,tx",StringComparison.Ordinal);
        var stage=writer.IndexOf("SqlServerExcelAppend.ApplyInTransaction(conn,tx,doc,blocks",StringComparison.Ordinal);
        var receipt=writer.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",StringComparison.Ordinal);
        var terminal=writer.IndexOf("VerifySectionContents(conn,tx,intent.OperationId",StringComparison.Ordinal);
        Assert.True(mutation>=0 && add>mutation && stage>add && receipt>stage && terminal>receipt);
        Assert.Single(writer.Split("SqlWriteReceiptStore.Record(",StringSplitOptions.None).Skip(1));
        Assert.Contains("quantityCommand?.VerifyCombinedQuantity(conn,tx,marker",spec);
        Assert.Contains("ExactSpecNumber(Value(2),match.PreserveParentQuantity || match.RetainsOrdinaryValues ? old.Quantity : match.Source.Quantity)",spec);
        Assert.Contains("!match.RetainsOrdinaryValues && !MatchesKeptBasis",spec);
        var preview=Source("SqlServerExcelExistingUpdate.ScopedPreview.cs");
        Assert.Contains("combined ? apply : null",preview);
        var fallback=preview.IndexOf("if(combined && section is null)",StringComparison.Ordinal);
        Assert.True(fallback>=0);
        var publication=preview.IndexOf("if (apply is not null)",fallback,StringComparison.Ordinal);
        Assert.True(publication>fallback);
        Assert.Contains("if (!MayPrepareSpecificationQuantities(plan.Differences,appendSelection))",preview);
        Assert.DoesNotContain("ScopedExcelQuantityBatchEvidence.SupportsDifference",preview[fallback..publication]);
        Assert.Contains("apply=null;",preview[fallback..publication]);
        Assert.Contains("sameSnapshot.Origin.Projection.Rows.Count+selection.Added.PositionCount+newSections",spec);
    }

    [Fact]
    public void ExistingChildFamiliesUseSameNativeParentMapUntilTheSingleJournalAndTerminalProof()
    {
        var batch=Source("SqlServerExcelPositionBatch.cs");
        var duplicate=Source("SqlServerExcelExistingUpdate.cs");
        Assert.Contains("ep.system_id={row}.system_id AND {row}.idx>=ep.first_idx AND {row}.idx<ep.first_idx+ep.row_count AND {row}.parent_idx=-1",batch);
        Assert.Contains("LEFT JOIN #excel_ids p ON p.idx=r.parent_idx",batch);
        Assert.Contains("ExternalParentJoin(\"LEFT JOIN\",\"ext\")",batch);
        Assert.Contains("COALESCE(p.id,ext.id)",batch);
        Assert.Contains("COALESCE(parent.id,ext.id)",batch);
        Assert.Contains("BindExternalParents(insertChildren,externalParents)",batch);
        Assert.Contains("BindExternalParents(command,externalParents)",batch);
        Assert.Contains("SqlServerExcelPositionBatch.ExternalParentMapSql",duplicate);
        Assert.Contains("ExternalParentMatch(\"n\")",duplicate);
        Assert.Contains("p.parent_id=ep.parent_id",duplicate);
        Assert.Contains("GROUP BY n.{section}{groupParent}",duplicate);
        var spec=Source("SqlExcelAppendCommand.Specification.cs");
        Assert.Contains("SqlInteger.ReadInt64(rd,6)!=parentSpan.ParentId",spec);
        Assert.Contains("span.Order+index-span.FirstIndex",spec);
        Assert.Contains("ChildTailOrder(lastOrders[i],externalRows,ordinaryRows)",spec);
        Assert.Contains("existing.Order+row-(externalCounts?.GetValueOrDefault(existing.Id)??0)",spec);
        Assert.Contains("ordinary.Positions.AddRange(section.Positions.Skip(offset))",batch);
        Assert.Contains("AddSectionRows(data,existing.Id,ordinary",batch);
        Assert.Contains("ChildTargetsWithSpans.GroupBy(child=>child.Span!.SectionId)",spec);
        Assert.Contains("SqlScopedOrderWrite.Apply(conn,tx,orderIntent,SqlWriteEntity.Position,domain.Key",spec);
        Assert.Contains("targets,p.Ids[sectionCount..],RowCounts,Layout.ParentOrdinals,ExternalParents!,absent,remove,ct",spec);
        Assert.Contains("projected!.Add(span with {FirstIndex=existingRows.Count+offset})",spec);
        Assert.Contains("shape.ExistingParents,spans,absent,remove,ct",spec);
        Assert.Contains("shape.NewIds,shape.NewOrder,shape.NewCounts,absent,remove,ct,shape.NewParents",spec);
        var writer=spec[spec.IndexOf("private SqlWriteReceipt ApplySpecification",StringComparison.Ordinal)..];
        Assert.Single(writer.Split("SqlWriteReceiptStore.Record(",StringSplitOptions.None).Skip(1));
        Assert.Equal(2,writer.Split("externalParents:ExternalParents",StringSplitOptions.None).Length-1);
        var inverse=Source("SqlServerSystemCopy.UndoProof.cs");
        Assert.Contains("e.parent_id AND parent.system_id=e.system_id",inverse);
        Assert.Contains("externalChildren && shape.All(p=>p.ParentId is not null) ? OwnChildRemovalSql : ownFamily || externalChildren ? OwnPositionRemovalSql",inverse);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM @positions own WHERE own.id=e.parent_id)",inverse);
    }

    [Fact]
    public void SlotlessAppendUsesTheSameExactImportedGraphDigestAtWriteAndRecovery()
    {
        var append=Source("SqlExcelAppendCommand.cs");
        var imported=append[append.IndexOf("private static string ImportedDigest",StringComparison.Ordinal)..
            append.IndexOf("private static string DigestRows",StringComparison.Ordinal)];
        Assert.Contains("return DigestRows(cmd, token);",imported);
        Assert.DoesNotContain("ImportedDigest(conn, tx, id, sectionIds, default, original.RequiresProtectedGraph)",append);
        Assert.DoesNotContain("ImportedDigest(conn, tx, original.Identity.ContractId, marker.Sections, token, original.RequiresProtectedGraph)",append);
        Assert.Contains("else if (fields[i] is string value)",append);
    }

    [Fact]
    public void ImportedKitDigestPreservesValidV1FramingAndRejectsChildMetadataAlias()
    {
        const string replacement="{\"Артикул\":\"A\ufffd\"}";
        const string malformed="{\"Артикул\":\"A\ud800\"}";
        string Digest(string childMetadata)
        {
            using var systems=new DataTable();
            systems.Columns.Add("id",typeof(long));
            systems.Rows.Add(18L);
            using var positions=new DataTable();
            positions.Columns.Add("id",typeof(long));
            positions.Columns.Add("parent_id",typeof(long));
            positions.Columns.Add("extra_json",typeof(string));
            positions.Rows.Add(31L,DBNull.Value,"{}");
            positions.Rows.Add(32L,31L,childMetadata);
            using var reader=new DataTableReader([systems,positions]);
            return SqlExcelAppendCommand.DigestRows(reader,default);
        }
        byte[] OldV1Frame(string childMetadata)
        {
            var tail=System.Text.Json.JsonSerializer.Serialize(new object?[] {32L,31L,childMetadata});
            return System.Text.Encoding.UTF8.GetBytes("\u001e[18]\n\u001e[31,null,\"{}\"]\n"+tail+"\n");
        }
        Assert.Equal(OldV1Frame(replacement),OldV1Frame(malformed));
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(OldV1Frame(replacement))),
            Digest(replacement));
        Assert.NotEqual(Digest(replacement),Digest(replacement.Replace("A","B",StringComparison.Ordinal)));
        Assert.Throws<SqlWriteDependencyException>(()=>Digest(malformed));
    }

    [Fact]
    public void ScopedAppendBatchesProtectedEvidenceWithoutAnExtraProviderRead()
    {
        var append = Source("SqlExcelAppendCommand.cs");
        Assert.Contains("""probe ? "\n" + SqlWriteGeneratedIds.FixtureColumnProbeSql""", append);
        Assert.Contains("""readProtectedProof ? "\n" + SqlWriteGeneratedIds.ReadPayloadSql""", append);
        Assert.Contains("readProtectedProof: original.RequiresProtectedGraph", append);
        var recovery = append[append.IndexOf("private (string Sections, string Digest) ReadMarker", StringComparison.Ordinal)..];
        Assert.Equal(2, recovery.Split("SqlReadCancellation.ExecuteReader(", StringSplitOptions.None).Length);
        Assert.True(recovery.IndexOf("VerifyProtectedGraph(SqlWriteGeneratedIds.DecodePayloadRow", StringComparison.Ordinal) <
            recovery.IndexOf("ImportedDigest(conn, tx", StringComparison.Ordinal));
        var probe = Source("SqlWriteGeneratedIds.cs");
        Assert.Contains("name COLLATE Latin1_General_100_BIN2=N'generated_identity'", probe);
        Assert.Contains("DATALENGTH(name)=DATALENGTH(N'generated_identity')", probe);
        Assert.Contains("DATALENGTH(generated_identity)=@size", probe);
    }

    [Fact]
    public void LargeAppendStagesLastChildInTheSameNativeBatchAndRejectsLateInvalidInput()
    {
        var block=new ExcelImportBlock { Sheet="Смета", FirstRow=2,LastRow=6003 };
        var section=new ExcelImportSection { Name="Раздел" };
        block.Sections.Add(section);
        for(var i=0;i<6000;i++)
            section.Positions.Add(new ExcelImportPosition { Name="Позиция",Unit="шт",SourceRow=i+2+(i>=5000?1:0),Quantity=1 });
        var child=new ExcelImportPosition { Name="Комплектующая",Unit="шт",SourceRow=6003,Quantity=1,PurchasePrice=0 };
        section.Positions[^1].Children.Add(child);
        // Make a root the last row of the first full buffer and its child
        // the first row of the next one.
        section.Positions[SqlServerExcelPositionBatch.StagingBufferRows-1].Children.Add(
            new ExcelImportPosition { Name="Граничное комплектующее",Unit="шт",SourceRow=5002,Quantity=1 });
        Assert.Single(SqlServerExcelAppend.ValidateInput("estimate.xlsx",[block],default));
        var oversized = Assert.Throws<ArgumentException>(() =>
            SqlServerExcelAppend.ValidateInput("estimate.xlsx", Enumerable.Repeat(block, 17).ToArray(), default));
        Assert.Contains("Слишком много позиций", oversized.Message);
        var choice = new ExcelImportChoice(block, "kp", "", "", "Новая смета");
        SqlServerExcelImport.ValidateInput(null, "Новый объект", "estimate.xlsx", [choice], default);
        using var rows=SqlServerExcelPositionBatch.NewTable();
        var nextIndex=0;
        long bufferedTextChars=0;
        var staged=0;
        void Stage(DataTable buffer)
        {
            Assert.Equal(SqlServerExcelPositionBatch.StagingBufferRows,buffer.Rows.Count);
            Assert.Equal(staged,(int)buffer.Rows[0]["idx"]);
            Assert.Equal(staged+buffer.Rows.Count-1,(int)buffer.Rows[^1]["idx"]);
            Assert.Equal(DBNull.Value,buffer.Rows[^1]["parent_idx"]);
            staged+=buffer.Rows.Count;
        }
        Assert.Equal(6000,SqlServerExcelPositionBatch.AddSectionRows(rows,42,section,ref nextIndex,ref bufferedTextChars,Stage,default));
        Assert.Equal(5000,staged);
        Assert.Equal(6002,nextIndex);
        Assert.Equal(nextIndex-staged,rows.Rows.Count);
        Assert.Equal(5000,rows.Rows[0]["idx"]);
        Assert.Equal(4999,rows.Rows[0]["parent_idx"]);
        Assert.Equal(DBNull.Value,rows.Rows[^2]["purchase_price"]);
        Assert.Equal(6000,rows.Rows[^1]["parent_idx"]);
        Assert.Equal(6001,rows.Rows[^1]["row_order"]);
        Assert.Equal(6003,rows.Rows[^1]["source_row"]);
        Assert.Equal(0d,rows.Rows[^1]["purchase_price"]);
        var second=new ExcelImportSection { Name="Другой раздел" };
        second.Positions.Add(new ExcelImportPosition { Name="Другая позиция",Unit="шт",Quantity=1 });
        Assert.Equal(1,SqlServerExcelPositionBatch.AddSectionRows(rows,43,second,ref nextIndex,ref bufferedTextChars,Stage,default));
        Assert.Equal(6003,nextIndex);
        Assert.Equal(6002,rows.Rows[^1]["idx"]);
        Assert.Equal(0,rows.Rows[^1]["row_order"]);
        Assert.Equal(43L,rows.Rows[^1]["system_id"]);
        child.Quantity=-1;
        Assert.Throws<ArgumentException>(()=>SqlServerExcelAppend.ValidateInput("estimate.xlsx",[block],default));
        Assert.Throws<ArgumentException>(()=>SqlServerExcelImport.ValidateInput(null, "Новый объект", "estimate.xlsx", [choice], default));
    }

    [Fact]
    public void AreaWitnessStagesFullChunksAndKeepsBoundedTailsUntilFinalFlush()
    {
        const int limit = SqlServerExcelPositionBatch.StagingBufferRows;
        var batches = new List<(string Destination, long[] Ids)>();
        using var witness = new SqlExcelAreaWitness((rows, destination) => batches.Add(
            (destination, rows.Rows.Cast<DataRow>().Select(row => (long)row["id"]).ToArray())), default);
        for (long id = 1; id <= 2L * limit + 1; id++)
        {
            witness.RecordSystem(id, 1, (int)id, "м²");
            witness.RecordSummary(id, id, 0, "Итого", 1, 2, null, "", "{}");
            witness.RecordMove(id, id, 1, id, id, "{}");
        }

        Assert.Equal(6, batches.Count);
        Assert.All(batches, batch => Assert.Equal(limit, batch.Ids.Length));
        witness.Flush();
        witness.Flush(); // a successful flush clears the buffers
        Assert.Equal(9, batches.Count);
        foreach (var destination in new[] { "#excel_sections", "#excel_area_summaries", "#excel_area_moves" })
        {
            var chunks = batches.Where(batch => batch.Destination == destination).ToArray();
            Assert.Equal(new[] { limit, limit, 1 }, chunks.Select(chunk => chunk.Ids.Length));
            Assert.Equal(Enumerable.Range(1, 2 * limit + 1).Select(id => (long)id),
                chunks.SelectMany(chunk => chunk.Ids));
        }
    }

    [Fact]
    public void AreaWitnessPropagatesFinalChunkFailureAndDoesNotStageLaterTables()
    {
        const int limit = SqlServerExcelPositionBatch.StagingBufferRows;
        var attempts = new List<(string Destination, int Count)>();
        var failure = new DBConcurrencyException("Failed to stage the final moves.");
        using var witness = new SqlExcelAreaWitness((rows, destination) =>
        {
            attempts.Add((destination, rows.Rows.Count));
            if (destination == "#excel_area_moves" && rows.Rows.Count == 1) throw failure;
        }, default);
        for (long id = 1; id <= limit + 1L; id++)
            witness.RecordMove(id, 1, (int)id, 1, 1, "{}");
        witness.RecordSummary(1, 1, 0, "Итого", 1, 2, null, "", "{}");

        Assert.Same(failure, Assert.Throws<DBConcurrencyException>(witness.Flush));
        Assert.Equal(new[] { ("#excel_area_moves", limit), ("#excel_area_moves", 1) }, attempts);
    }

    private static string Source(string file)
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx"))) root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db",file));
    }

    [Fact]
    public void AppendCarriesBusinessAuditThroughBoundedOrderedProviderBatches()
    {
        var core = Source("SqlServerExcelAppend.cs");
        Assert.Contains("SqlDmlCount.ExecuteBatch(conn, tx, batch)", core);
        Assert.Contains("BuildAuditBatches(keys, contractId, objectId,", core);
    }

    [Fact]
    public void AuditTransportPreservesAllExactMarkersAndRequiresFewerProviderCalls()
    {
        var keys = Enumerable.Range(0, 1000).Select(i => $"File|Лист🔧|{i}-1").ToArray();
        var user = new string('u', 70);
        var batches = SqlServerExcelAppend.BuildAuditBatches(keys, 314, 159, user, default).ToArray();
        Assert.Equal(8, batches.Length);
        Assert.Equal(128, batches[0].Count);
        Assert.Equal(104, batches[^1].Count);
        var sent = batches.SelectMany(batch => batch).ToArray();
        Assert.Equal(keys, sent.Select(command => (string)command.Parameters["@details"].Value));
        Assert.All(sent, command =>
        {
            Assert.Equal(314L, command.Parameters["@contract"].Value);
            Assert.Equal(159L, command.Parameters["@obj"].Value);
            Assert.Equal(user[..64], command.Parameters["@user"].Value);
            Assert.Equal(-1, command.Parameters["@details"].Size);
            Assert.Contains("N'contract',@contract,N'excel_append',@details,@contract,@obj", command.CommandText);
            Assert.Equal(4, command.Parameters.Count);
        });
    }

    [Fact]
    public void AuditTransportFlushesAtTextBudgetWithoutTruncationOrReordering()
    {
        var limit = SqlServerExcelPositionBatch.StagingBufferTextChars;
        var edge = new string('я', limit - 2);
        var oversized = new string('б', limit + 1);
        var keys = new[] { edge, "a", "b", oversized, "c" };
        using var cts = new CancellationTokenSource();
        var batches = SqlServerExcelAppend.BuildAuditBatches(keys, 1, 2, "u", cts.Token).ToArray();
        Assert.Equal(new[] { 1, 2, 1, 1 }, batches.Select(batch => batch.Count));
        Assert.Equal(keys, batches.SelectMany(batch => batch).Select(command => (string)command.Parameters["@details"].Value));
        using var pending = SqlServerExcelAppend.BuildAuditBatches(keys, 1, 2, "u", cts.Token).GetEnumerator();
        Assert.True(pending.MoveNext());
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => pending.MoveNext());
    }
}
