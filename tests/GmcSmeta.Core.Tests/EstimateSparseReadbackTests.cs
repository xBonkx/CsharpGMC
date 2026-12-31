using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.Sqlite;

namespace GmcSmeta.Core.Tests;

// PERF-014: точечное авторитетное перечитывание. Sparse-результат обязан
// совпадать с полным reload той же ревизии; любой не-ячеечный сценарий — null.
public sealed class EstimateSparseReadbackTests : IDisposable
{
    private readonly SqliteConnection _conn = new("Data Source=:memory:");
    private readonly int _contract;
    private readonly long _system;
    private readonly long _sub;
    private readonly long _top;
    private readonly long _child;
    private readonly long _work;
    private readonly long _outside;
    private readonly long _otherSystemRow;

    public EstimateSparseReadbackTests()
    {
        _conn.Open();
        Database.Exec(_conn, "PRAGMA foreign_keys=ON");
        Database.EnsureSchema(_conn);
        // Форма с round_rows: ветка округления сумм разделов и правил форм.
        Database.Exec(_conn,
            "INSERT INTO tags ([key], name, note, rules) VALUES ('tst', 'Тест-форма', '', '{\"round_rows\": true}')");
        var obj = LegacyDocuments.CreateObject(_conn, "Объект", form: "tst");
        _contract = checked((int)LegacyDocuments.CreateContract(_conn, obj, "kp", "1", "01.01.2026", "Смета"));
        _system = LegacyDocuments.AddSystem(_conn, _contract, "Вентиляция");
        _sub = LegacyDocuments.AddSystem(_conn, _contract, "Подраздел", _system);
        _top = LegacyDocuments.AddPosition(_conn, _system, "Вентилятор", "шт", 2m, 100m);
        _child = LegacyDocuments.AddPosition(_conn, _system, "Фильтр", "шт", 5m, 0m, parentPositionId: _top);
        _work = LegacyDocuments.AddPosition(_conn, _system, "Монтаж системы", "шт", 1m, 500m);
        _outside = LegacyDocuments.AddPosition(_conn, _system, "Дополнительно", "шт", 3m, 70m);
        Database.Exec(_conn, $"UPDATE positions SET out_of_kp = 1 WHERE id = {_outside}");
        _otherSystemRow = LegacyDocuments.AddPosition(_conn, _sub, "Клапан", "шт", 4m, 30m);
        RowWriter.Update(_conn, "positions", _child, new Dictionary<string, object?>
        { ["purchase_price"] = 12.5d, ["work_price"] = 5d });
        var other = LegacyDocuments.AddSystem(_conn, _contract, "Отопление");
        LegacyDocuments.AddPosition(_conn, other, "Радиатор", "шт", 1m, 200m);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AppendedOpeningMetadataMatchesStandaloneAndDoesNotReplaceTheRows(bool present)
    {
        int contract = present ? _contract : int.MaxValue;
        var expected = Workspace.ReadDocumentMetadata(_conn, contract);
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT @id";
        cmd.Parameters.AddWithValue("@id", _contract);
        Workspace.AppendDocumentMetadataQuery(cmd, _conn, contract, null, default);
        using var reader = cmd.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(_contract, reader.GetInt32(0));
        Assert.False(reader.Read());
        Assert.True(reader.NextResult());
        Assert.Equal(expected, Workspace.ReadSingleDocumentMetadata(reader, default));
        Assert.False(reader.NextResult());
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"round_rows\":false}")]
    public void FullAndSparseReadersRetainExactRawPairDespiteEqualSixPlaceDisplay(string rule)
    {
        Database.Exec(_conn,$"UPDATE tags SET rules='{rule}' WHERE [key]='tst'");
        const double lower=2.67499951d,higher=2.67500049d;
        RowWriter.Update(_conn,"positions",_otherSystemRow,new Dictionary<string,object?>{{"qty",1d},{"price",lower}});
        var before=EstimateReader.Load(_conn,_contract);
        var old=before.PositionsInOrder.Single(r=>r.Id==_otherSystemRow);
        Assert.Equal((1d,lower),old.NativeSaleValues!.Value.SalePair);
        RowWriter.Update(_conn,"positions",_otherSystemRow,new Dictionary<string,object?>{{"price",higher}});
        var next=Assert.IsType<EstimateDocument>(EstimateReader.ReadSparse(_conn,_contract,before,[_otherSystemRow]));
        var fresh=next.PositionsInOrder.Single(r=>r.Id==_otherSystemRow);
        Assert.Equal(old,fresh); // legacy arithmetic is intentionally unchanged
        Assert.False(old.SameNativeSaleInputs(fresh));
        Assert.Equal((1d,higher),fresh.NativeSaleValues!.Value.SalePair);
        var full=EstimateReader.Load(_conn,_contract);
        Assert.True(fresh.SameNativeSaleInputs(full.PositionsInOrder.Single(r=>r.Id==_otherSystemRow)));
        Assert.Null((fresh with{}).NativeSaleValues);
        Assert.Equal(before.Totals,next.Totals);
    }

    [Theory]
    [InlineData("child")]
    [InlineData("work")]
    [InlineData("outside")]
    public void FullAndSparseRetainPhysicalPairWithoutGrantingOrdinarySaleProof(string kind)
    {
        var id=kind=="child"?_child:kind=="work"?_work:_outside;
        const double lower=2.67499951d,higher=2.67500049d;
        RowWriter.Update(_conn,"positions",id,new Dictionary<string,object?>{{"qty",1d},{"price",lower}});
        var before=EstimateReader.Load(_conn,_contract);
        var old=before.PositionsInOrder.Single(r=>r.Id==id);
        Assert.Null(old.NativeSaleValues);
        Assert.Equal((1d,lower),old.NativeReadValues!.Value.SalePair);
        RowWriter.Update(_conn,"positions",id,new Dictionary<string,object?>{{"price",higher}});
        var next=Assert.IsType<EstimateDocument>(EstimateReader.ReadSparse(_conn,_contract,before,[id]));
        var fresh=next.PositionsInOrder.Single(r=>r.Id==id);
        Assert.Equal(old,fresh); Assert.False(old.SameNativeSaleInputs(fresh));
        Assert.Null(fresh.NativeSaleValues); Assert.Equal((1d,higher),fresh.NativeReadValues!.Value.SalePair);
        Assert.Null((fresh with{}).NativeReadValues);
        Assert.True(fresh.SameNativeSaleInputs(EstimateReader.Load(_conn,_contract).PositionsInOrder.Single(r=>r.Id==id)));
        Assert.Equal(before.Totals,next.Totals);
    }

    [Theory]
    [InlineData("{\"round_rows\":true}","{\"round_rows\":false}")]
    [InlineData("{\"round_rows\":false}","{}")]
    [InlineData("{\"round_rows\":false}","{damaged")]
    [InlineData("{\"round_rows\":true}","{\"round_rows\":true,\"round_rows\":false}")]
    [InlineData("{}","{damaged")]
    [InlineData("{damaged","{\"round_rows\":false}")]
    public void ChangedRoundingDecisionCannotKeepOldUnaddressedRows(string beforeRules,string afterRules)
    {
        Database.Exec(_conn,$"UPDATE tags SET rules='{beforeRules}' WHERE [key]='tst'");
        Database.Exec(_conn,$"UPDATE positions SET qty=1,price=1.005 WHERE id={_top}");
        var before=EstimateReader.Load(_conn,_contract);
        Database.Exec(_conn,$"UPDATE tags SET rules='{afterRules}' WHERE [key]='tst'");
        Database.Exec(_conn,$"UPDATE positions SET qty=2 WHERE id={_otherSystemRow}");
        Assert.Null(EstimateReader.ReadSparse(_conn,_contract,before,[_otherSystemRow]));
        var full=EstimateReader.Load(_conn,_contract);
        Assert.NotEqual(before.RowRounding,full.RowRounding);
        Assert.Equal(TagRules.ParseRoundRows(afterRules),full.RowRounding);
        // A direct same-effective provenance change still requires a full
        // read, but must not change the arithmetic of the unaddressed row.
        if(before.RoundRows==full.RoundRows)
            Assert.Equal(before.PositionsInOrder.Single(r=>r.Id==_top).Amount,
                full.PositionsInOrder.Single(r=>r.Id==_top).Amount);
        Database.Exec(_conn,$"UPDATE positions SET qty=3 WHERE id={_otherSystemRow}");
        var sparse=Assert.IsType<EstimateDocument>(EstimateReader.ReadSparse(_conn,_contract,full,[_otherSystemRow]));
        AssertDocumentsEqual(EstimateReader.Load(_conn,_contract),sparse);
    }

    [Theory]
    [InlineData("vat", "vat_rate=21")]
    [InlineData("mode", "smr_mode='percent'")]
    [InlineData("smr-percent", "smr_percent=13.25")]
    [InlineData("smr-sum", "smr_amount=51.125")]
    [InlineData("pnr", "pnr_amount=31.125")]
    [InlineData("transport", "transport_amount=22.125")]
    [InlineData("vat-top", "{\"round_rows\":true,\"vat_top\":true}")]
    [InlineData("basis", "{\"round_rows\":true,\"basis\":true}")]
    [InlineData("numbering", "{\"round_rows\":true,\"num_manual\":true}")]
    [InlineData("ks", "{\"round_rows\":true,\"ks_dns\":true}")]
    [InlineData("raw-rules", "{\"round_rows\":true}")]
    public void ChangedFinancialHeaderOrRulesRequireFullReadbackBeforeRetainingRowsOrGraph(string defect,string change)
    {
        Database.Exec(_conn,$"UPDATE contracts SET smr_mode='sum',vat_rate=20,smr_amount=12,smr_percent=0,pnr_amount=0,transport_amount=0 WHERE id={_contract}");
        var before=EstimateReader.Load(_conn,_contract);
        if(defect is "vat-top" or "basis" or "numbering" or "ks" or "raw-rules")
        {
            using var rule=_conn.CreateCommand();rule.CommandText="UPDATE tags SET rules=$rules WHERE [key]='tst'";
            rule.Parameters.AddWithValue("$rules",change);rule.ExecuteNonQuery();
        }
        else Database.Exec(_conn,$"UPDATE contracts SET {change} WHERE id={_contract}");
        Database.Exec(_conn,$"UPDATE positions SET qty=3 WHERE id={_otherSystemRow}");
        Assert.Null(EstimateReader.ReadSparse(_conn,_contract,before,[_otherSystemRow]));
        var current=EstimateReader.Load(_conn,_contract);
        Assert.False(EstimateReader.SameFinancialReuseTerms(before,current));
        Database.Exec(_conn,$"UPDATE positions SET qty=4 WHERE id={_otherSystemRow}");
        var actual=EstimateReader.Load(_conn,_contract);
        var sparse=Assert.IsType<EstimateDocument>(EstimateReader.ReadSparse(_conn,_contract,current,[_otherSystemRow]));
        Assert.True(EstimateReader.SameFinancialReuseTerms(current,sparse));
        AssertDocumentsEqual(actual,sparse);
        Assert.Same(current.PositionsInOrder.Single(r=>r.Id==_top),sparse.PositionsInOrder.Single(r=>r.Id==_top));
    }

    [Fact]
    public void NativeRateChangeCannotHideBehindTheSameDisplayedNumber()
    {
        Database.Exec(_conn,$"UPDATE contracts SET vat_rate=20 WHERE id={_contract}");
        var before=EstimateReader.Load(_conn,_contract);
        using(var sql=_conn.CreateCommand())
        {
            sql.CommandText=$"UPDATE contracts SET vat_rate=$rate WHERE id={_contract}";
            sql.Parameters.AddWithValue("$rate",Math.BitIncrement(20d));
            sql.ExecuteNonQuery();
        }
        var current=EstimateReader.Load(_conn,_contract);
        Assert.Equal(before.VatRate,current.VatRate);
        Assert.NotEqual(before.NativeVatRate,current.NativeVatRate);
        Assert.False(EstimateReader.SameFinancialReuseTerms(before,current));
        Assert.Null(EstimateReader.ReadSparse(_conn,_contract,before,[_otherSystemRow]));
        // Missing/SQL NULL is not the native value zero, even when the displayed
        // discount is zero. No stale graph can borrow that edited evidence.
        Assert.False(EstimateReader.SameFinancialReuseTerms(before,before with {NativeDiscountRate=SqlWriteValue.From(0d)}));
    }

    [Fact]
    public void OpeningSectionReusesExactRoundedTopRowsIncludingSubsectionsOnlyOnce()
    {
        Database.Exec(_conn, $"UPDATE positions SET qty=1,price=1.005 WHERE id={_top}");
        Database.Exec(_conn, $"UPDATE positions SET price=1000 WHERE id={_child}");
        var document = EstimateReader.Load(_conn, _contract);
        var headers = document.Rows.Where(r => r.IsSystem).ToDictionary(r => r.SystemId);
        var root = Money.Round2(1.005m) + 500m + 120m;
        Assert.Equal(120m, headers[(int)_sub].Amount);
        Assert.Equal(root, headers[(int)_system].Amount);
        Assert.Equal(root + 200m, document.Totals.Materials);
    }

    [Fact]
    public void Audit2500SparseMatchesFullAfterNumericAndNoteChanges()
    {
        Database.Exec(_conn, $"""
            WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<2494)
            INSERT INTO positions(system_id,num,basis,name,unit,qty,price,note,extra_json,"order",out_of_kp,formulas,cost_note,cost_color)
            SELECT system_id,num,basis,'Строка '||i,unit,qty,price,note,extra_json,100+i,0,formulas,cost_note,cost_color
            FROM positions CROSS JOIN n WHERE id={_top};
            """);
        var before = EstimateReader.Load(_conn, _contract);
        Assert.Equal(2500, before.PositionsInOrder.Count);
        RowWriter.Update(_conn, "positions", _top, new Dictionary<string, object?>
            { ["price"] = 110d, ["qty"] = 4d, ["purchase_price"] = 8d, ["work_price"] = 2d });
        RowWriter.Update(_conn, "positions", _otherSystemRow, new Dictionary<string, object?> { ["note"] = "готово" });
        var edited = EstimateReader.ReadSparse(_conn, _contract, before, [_top, _otherSystemRow]);
        Assert.NotNull(edited);
        AssertDocumentsEqual(EstimateReader.Load(_conn, _contract), edited);
        Assert.Equal(2498, before.PositionsInOrder.Zip(edited.PositionsInOrder).Count(p => ReferenceEquals(p.First, p.Second)));
    }

    [Fact]
    public void SparseSectionPassesReadOnlyHeaderSlotsAndLeaveUnchangedRowsAlone()
    {
        var empty = LegacyDocuments.AddSystem(_conn, _contract, "Empty child", _system);
        var before = EstimateReader.Load(_conn, _contract);
        var sectionSlots = Enumerable.Range(0, before.Rows.Count).Where(i => before.Rows[i].IsSystem).ToArray();
        // Exercise the same section post-pass as actual sparse readback. The list
        // rejects both a full scan and any indexed access to a physical position.
        var rows = new HeaderAccessList(before.Rows);
        var sums = before.PositionsInOrder.Where(r => r.ParentPositionId is null && !r.OutOfKp)
            .GroupBy(r => r.SystemId).ToDictionary(g => g.Key, g => g.Sum(r => Money.Round2(r.Qty * r.Price)));
        sums[(int)_sub] += 5.25m;
        EstimateReader.UpdateSparseSectionAmounts(rows, sectionSlots, sums, default);
        Assert.Equal(sectionSlots.Concat(sectionSlots), rows.Reads);
        var changed = sectionSlots.Where(i => before.Rows[i].SystemId == _system || before.Rows[i].SystemId == _sub);
        Assert.Equal(changed, rows.Writes);
        foreach (var i in sectionSlots)
        {
            if (rows.Writes.Contains(i)) Assert.Equal(before.Rows[i].Amount + 5.25m, rows[i].Amount);
            else Assert.Same(before.Rows[i], rows[i]);
        }
        Assert.Equal(0m, rows[sectionSlots.Single(i => before.Rows[i].SystemId == empty)].Amount);
    }

    private sealed class HeaderAccessList(IEnumerable<EstimateRow> source) : List<EstimateRow>(source), IList<EstimateRow>
    {
        public readonly List<int> Reads = new(), Writes = new();
        EstimateRow IList<EstimateRow>.this[int i]
        {
            get { Assert.True(base[i].IsSystem); Reads.Add(i); return base[i]; }
            set { Assert.True(base[i].IsSystem); Writes.Add(i); base[i] = value; }
        }
        IEnumerator<EstimateRow> IEnumerable<EstimateRow>.GetEnumerator() =>
            throw new InvalidOperationException("The section post-pass must not scan positions.");
    }

    [Theory]
    [InlineData(SqlPositionFeedFields.Quantity)]
    [InlineData(SqlPositionFeedFields.SalePrice)]
    public void OwnLiteralUsesTheSameCapturedRowForNativeAndPassiveResults(SqlPositionFeedFields mask)
    {
        var before = EstimateReader.Load(_conn,_contract);
        Database.Exec(_conn, """
            UPDATE positions SET qty=2.125,price=32.125,purchase_price=NULL,work_price=4.375,
                area_manual=1.5,basis='основа',cost_color='orange',note='пометка',formulas='{}' WHERE id=
            """ + _otherSystemRow);
        var actual = EstimateReader.Load(_conn,_contract);
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT NULL,p.system_id,0,p.name,p.unit,p.catalog_item_id,p.note,'КП','Раздел','',0" +
            SqlPlainPositionRead.LiteralDisplayExtra +
            $" FROM positions p CROSS JOIN (SELECT {(int)mask} AS mask) requested WHERE p.id={_otherSystemRow}";
        EstimateReader.LiteralDisplayRow captured;
        using (var r = cmd.ExecuteReader())
        {
            Assert.True(r.Read());
            Assert.Equal(mask == SqlPositionFeedFields.Quantity ? 2.125d : 32.125d,r.GetDouble(mask == SqlPositionFeedFields.Quantity ? 12 : 13));
            Assert.Equal("{}",r.GetString(15));
            Assert.Throws<InvalidDataException>(() => new EstimateReader.LiteralDisplayRow(r,_contract,_top));
            captured = new(r,_contract,_otherSystemRow);
        }
        var rules = TagRules.Load(_conn);
        AssertDocumentsEqual(actual,Assert.IsType<EstimateDocument>(captured.WithTotals(before,[_otherSystemRow],actual.Totals,rules)));
        Assert.Null(captured.WithTotals(before,[_top],actual.Totals,rules));
        Assert.Null(captured.WithTotals(before,[_otherSystemRow,_top],actual.Totals,rules));
        Assert.Null(captured.WithTotals(before with { ContractId = _contract + 1 },[_otherSystemRow],actual.Totals,rules));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TwoLiteralDisplaysBuildOneSparseResultWithExactTotals(bool mixedFields)
    {
        var before=EstimateReader.Load(_conn,_contract);
        Database.Exec(_conn,$"UPDATE positions SET price=12.125 WHERE id={_work}");
        Database.Exec(_conn,$"UPDATE positions SET {(mixedFields ? "qty" : "price")}=12.125 WHERE id={_otherSystemRow}");
        var actual=EstimateReader.Load(_conn,_contract);
        using var cmd=_conn.CreateCommand();
        cmd.CommandText="SELECT NULL,p.system_id,0,p.name,p.unit,p.catalog_item_id,p.note,'КП','Раздел','',0"+
            SqlPlainPositionRead.LiteralDisplayExtra+
            $" FROM positions p JOIN (SELECT {_work} id,{(int)SqlPositionFeedFields.SalePrice} AS mask UNION ALL "+
            $"SELECT {_otherSystemRow},{(int)(mixedFields ? SqlPositionFeedFields.Quantity : SqlPositionFeedFields.SalePrice)}) requested ON requested.id=p.id";
        var rows=new List<EstimateReader.LiteralDisplayRow>();
        using(var reader=cmd.ExecuteReader())
            while(reader.Read())
            {
                var id=SqlInteger.ReadInt64(reader,19);
                Assert.Equal((int)(mixedFields && id==_otherSystemRow ? SqlPositionFeedFields.Quantity : SqlPositionFeedFields.SalePrice),reader.GetInt32(16));
                rows.Add(new(reader,_contract,id));
            }
        var rules=TagRules.Load(_conn);
        AssertDocumentsEqual(actual,Assert.IsType<EstimateDocument>(EstimateReader.LiteralDisplayRow.WithTotals(
            rows,before,[_work,_otherSystemRow],actual.Totals,rules,default)));
        Assert.Null(EstimateReader.LiteralDisplayRow.WithTotals(rows,before,[_work,_top],actual.Totals,rules,default));
        Assert.Null(EstimateReader.LiteralDisplayRow.WithTotals([rows[0],rows[0]],before,[_work,_otherSystemRow],actual.Totals,rules,default));
    }

    [Theory]
    [InlineData(true,"1.01")]
    [InlineData(false,"1.00")]
    public void StrictMixedLiteralUsesTheSameCurrentSummaryMapping(bool roundRows,string saleCents)
    {
        Database.Exec(_conn,$"UPDATE positions SET qty=1,price=1.00500049,purchase_price=3.005,work_cost=2.345678912,work_sell=5.005,work_price=0.25,cost_color='#123456',cost_note='test' WHERE id={_otherSystemRow}");
        using var cmd=_conn.CreateCommand();
        cmd.CommandText="SELECT NULL,p.system_id,3,p.name,p.unit,p.catalog_item_id,p.note,'КП','Раздел','tst',0"+
            SqlPlainPositionRead.LiteralFinancialDisplayExtra+
            $" FROM positions p CROSS JOIN (SELECT {(int)SqlPositionFeedFields.SalePrice} AS mask) requested WHERE p.id={_otherSystemRow}";
        using var r=cmd.ExecuteReader(); Assert.True(r.Read()); Assert.Equal(29,r.FieldCount);
        _ = new EstimateReader.LiteralDisplayRow(r,_contract,_otherSystemRow);
        var mapped=EstimateReader.LiteralDisplayRow.DecodeFinancialDisplay(r,(int)_otherSystemRow,(int)_sub,r.GetString(3),r.GetString(4),r.GetString(27));
        var row=SqlServerCostSummary.FinalizeRow(mapped,roundClientRows:roundRows);
        Assert.Equal(decimal.Parse(saleCents,System.Globalization.CultureInfo.InvariantCulture),row.MSell);
        Assert.Equal(3m,row.MCost); Assert.Equal(2.35m,row.WCost); Assert.Equal(5m,row.WSell);
        Assert.Equal(2.345678912m,row.MarkupCostOverride); Assert.Equal(2.345679m,row.UWcost);
        Assert.Equal("test",row.CostNote); Assert.Equal("#123456",row.CostColor);
        Assert.True(row.ProcurementIdentityKnown); Assert.Null(row.NativeProcurementId); Assert.Null(row.FactPrice); Assert.False(row.Kids);
        Assert.False(SqlServerCostSummary.CanPatchPlanningRow(row,row with { CostNote="peer" },SqlPositionFeedFields.SalePrice));
    }

    [Theory]
    [InlineData(SqlPositionFeedFields.SalePrice)]
    [InlineData(SqlPositionFeedFields.Quantity)]
    public void SecondOwnedLiteralUsesCanonicalDeltaWithoutReadingPositionsAgain(SqlPositionFeedFields changed)
    {
        Database.Exec(_conn,"ALTER TABLE contracts ADD COLUMN discount_percent REAL NOT NULL DEFAULT 0");
        Database.Exec(_conn,$"UPDATE contracts SET smr_mode='pos',smr_percent=9 WHERE id={_contract}");
        Database.Exec(_conn,$"UPDATE positions SET work_price=0.25 WHERE id={_top}");
        var epoch = Guid.NewGuid();
        SqlWriteFeedCursor At(int version) => new(epoch,version,1,7);
        var owner = new SqlSectionIdentity(_contract,3,epoch,"tst","kp",null,null,null,"",null,null,null,false,true);
        EstimateReader.LiteralDisplayRow Capture(SqlPositionFeedFields mask)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT NULL,p.system_id,3,p.name,p.unit,p.catalog_item_id,p.note,'КП','Раздел','tst',0" +
                SqlPlainPositionRead.LiteralDisplayExtra +
                $" FROM positions p CROSS JOIN (SELECT {(int)mask} AS mask) requested WHERE p.id={_top}";
            using var r=cmd.ExecuteReader(); Assert.True(r.Read());
            return new(r,_contract,_top);
        }
        var original=EstimateReader.Load(_conn,_contract,includeDiscount:true);
        Database.Exec(_conn,$"UPDATE positions SET price=2.67499951 WHERE id={_top}");
        var first=Assert.IsType<EstimateDocument>(Capture(SqlPositionFeedFields.SalePrice)
            .CompleteTotals(_conn,null,original,owner,At(1),At(2),default));
        AssertDocumentsEqual(EstimateReader.Load(_conn,_contract,includeDiscount:true),first);

        var field=changed==SqlPositionFeedFields.SalePrice ? "price" : "qty";
        Database.Exec(_conn,$"UPDATE positions SET {field}=2.125 WHERE id={_top}");
        if (changed==SqlPositionFeedFields.Quantity)
        {
            // Same six-decimal price, different source FLOAT. A qty-only ACK
            // cannot silently advance the unaddressed price witness.
            Database.Exec(_conn,$"UPDATE positions SET price=2.67500049 WHERE id={_top}");
            Assert.Null(Capture(changed).CompleteTotals(_conn,null,first,owner,At(2),At(3),default));
            Database.Exec(_conn,$"UPDATE positions SET price=2.67499951 WHERE id={_top}");
        }
        var expected=EstimateReader.Load(_conn,_contract,includeDiscount:true);
        var terminal=Capture(changed);
        // Any whole numeric requery now fails. Rules/contract still come from SQL;
        // selected terminal row is the already captured native postimage.
        Database.Exec(_conn,"ALTER TABLE positions RENAME TO offline_positions");
        AssertDocumentsEqual(expected,Assert.IsType<EstimateDocument>(
            terminal.CompleteTotals(_conn,null,first,owner,At(2),At(3),default)));
        Assert.Throws<SqliteException>(() => terminal.CompleteTotals(_conn,null,first,owner,At(3),At(4),default));
        Assert.Null(terminal.CompleteTotals(_conn,null,first,owner with {ObjectId=4},At(2),At(3),default));
        Database.Exec(_conn,$"UPDATE contracts SET discount_percent=7 WHERE id={_contract}");
        Assert.Null(terminal.CompleteTotals(_conn,null,first,owner,At(2),At(3),default));
    }

    [Fact]
    public void SinglePriceRefreshUpdatesNestedAmountsAndPreservesUnrelatedRows()
    {
        var before = EstimateReader.Load(_conn, _contract);
        RowWriter.Update(_conn, "positions", _otherSystemRow, new Dictionary<string, object?> { ["price"] = 32.125d });
        var sparse = EstimateReader.ReadSparse(_conn, _contract, before, [_otherSystemRow]);
        Assert.NotNull(sparse);
        AssertDocumentsEqual(EstimateReader.Load(_conn, _contract), sparse);
        Assert.Equal(128.50m, sparse.PositionsInOrder.Single(r => r.Id == _otherSystemRow).Amount);
        foreach (var id in new[] { _system, _sub })
            Assert.Equal(before.Rows.Single(r => r.IsSystem && r.SystemId == id).Amount + 8.50m,
                sparse.Rows.Single(r => r.IsSystem && r.SystemId == id).Amount);
        Assert.Same(before.PositionsInOrder.Single(r => r.Id == _top),
            sparse.PositionsInOrder.Single(r => r.Id == _top));
    }

    [Fact]
    public void SparseMatchesFullReloadAfterSingleCellEdits()
    {
        var before = EstimateReader.Load(_conn, _contract);

        // Эмуляция подтверждённых SaveCell-правок: qty, name (работа → не-работа),
        // note, unit и purchase_price — разные строки, как в реальном burst.
        RowWriter.Update(_conn, "positions", _top, new Dictionary<string, object?> { ["qty"] = 3d });
        RowWriter.Update(_conn, "positions", _work, new Dictionary<string, object?>
        { ["name"] = "Демонтаж старой системы", ["unit"] = "компл." });
        RowWriter.Update(_conn, "positions", _otherSystemRow, new Dictionary<string, object?>
        { ["note"] = "примечание после сверки", ["purchase_price"] = 21.5d });

        var full = EstimateReader.Load(_conn, _contract);
        var sparse = EstimateReader.ReadSparse(_conn, _contract, before,
            new List<long> { _top, _work, _otherSystemRow });

        Assert.NotNull(sparse);
        AssertDocumentsEqual(full, sparse!);
        // Правки реально видны: количество и статистика работ изменились.
        Assert.NotEqual(before.Totals.Total, sparse!.Totals.Total);
        Assert.Contains("Демонтаж", sparse.Rows.Single(r => r.Id == _work).Name);
        var topRow = sparse.Rows.Single(r => r.Id == _top);
        Assert.Equal(3m, topRow.Qty);
        Assert.Equal(Money.Round2(3m * 100m), topRow.Amount);
        // Changed parent amount is rebuilt; unrelated section and untouched
        // position keep their immutable source instances.
        var oldHeader = before.Rows.Single(r => r.IsSystem && r.SystemId == _system);
        var newHeader = sparse.Rows.Single(r => r.IsSystem && r.SystemId == _system);
        Assert.NotSame(oldHeader, newHeader);
        var otherHeader = before.Rows.Single(r => r.IsSystem && r.Name == "Отопление");
        Assert.Same(otherHeader, sparse.Rows.Single(r => r.IsSystem && r.SystemId == otherHeader.SystemId));
        Assert.Same(before.Rows.Single(r => r.Id == _child), sparse.Rows.Single(r => r.Id == _child));
        Assert.All(sparse.PositionsInOrder, row => Assert.Same(row, sparse.Rows.Single(r => r.SortKey == row.SortKey)));
    }

    [Fact]
    public void SparseMatchesFullReloadWithoutEditsToo()
    {
        // SQL-order ties, negative order and child-before-parent input
        // must still use root/child presentation order with exact row IDs.
        RowWriter.Update(_conn, "positions", _top, new Dictionary<string, object?> { ["order"] = 0 });
        RowWriter.Update(_conn, "positions", _work, new Dictionary<string, object?> { ["order"] = 0 });
        RowWriter.Update(_conn, "positions", _child, new Dictionary<string, object?> { ["order"] = -1 });
        RowWriter.Update(_conn, "positions", _outside, new Dictionary<string, object?> { ["order"] = 1 });
        var full = EstimateReader.Load(_conn, _contract);
        Assert.Equal(new[] { _top, _child, _work, _outside }, full.PositionsInOrder
            .Where(r => r.SystemId == _system).Select(r => (long)r.Id));
        Assert.All(full.PositionsInOrder, row => Assert.Same(row, full.Rows.Single(r => r.SortKey == row.SortKey)));
        var sparse = EstimateReader.ReadSparse(_conn, _contract, full, new List<long> { _top });
        Assert.NotNull(sparse);
        AssertDocumentsEqual(full, sparse!);
        foreach (var header in full.Rows.Where(r => r.IsSystem))
            Assert.Same(header, sparse!.Rows.Single(r => r.IsSystem && r.SystemId == header.SystemId));
    }

    [Fact]
    public void SparseFallsBackWhenStructureMoved()
    {
        var before = EstimateReader.Load(_conn, _contract);
        // Позиция переехала в другую систему — это не ячеечная правка.
        using (var cmd = _conn.CreateCommand())
        {
            cmd.CommandText = "UPDATE positions SET system_id = " +
                "(SELECT id FROM systems WHERE name = 'Отопление') WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", _otherSystemRow);
            cmd.ExecuteNonQuery();
        }
        var sparse = EstimateReader.ReadSparse(_conn, _contract, before, new List<long> { _otherSystemRow });
        Assert.Null(sparse);
    }

    [Fact]
    public void SparseFallsBackOnMissingOrForeignPositions()
    {
        var current = EstimateReader.Load(_conn, _contract);
        Assert.Null(EstimateReader.ReadSparse(_conn, _contract, current, new List<long> { 987654321 }));
        Assert.Null(EstimateReader.ReadSparse(_conn, _contract, current, Array.Empty<long>()));
        // Чужой документ/чужой scope — сразу полный reload.
        Assert.Null(EstimateReader.ReadSparse(_conn, _contract + 1, current, new List<long> { _top }));
    }

    [Fact]
    public void SparseReadbackWhitelistIsExactlyTheSaveCellFieldSet()
    {
        var safe = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in new[] { "qty", "price", "purchase_price", "work_price", "name", "unit", "note", "area_manual", "basis", "out_of_kp", "system_id", "formulas" })
            if (EstimateReader.IsSparseReadbackSafe(field))
                safe.Add(field);
        Assert.Equal(new[] { "name", "note", "price", "purchase_price", "qty", "unit", "work_price" },
            safe.OrderBy(f => f, StringComparer.Ordinal));
        // Специальные колонки и структура — всегда полный reload.
        Assert.False(EstimateReader.IsSparseReadbackSafe("area_manual"));
        Assert.False(EstimateReader.IsSparseReadbackSafe("basis"));
        Assert.False(EstimateReader.IsSparseReadbackSafe("out_of_kp"));
        Assert.False(EstimateReader.IsSparseReadbackSafe(""));
    }

    private static void AssertDocumentsEqual(EstimateDocument full, EstimateDocument sparse)
    {
        Assert.Equal(full.Rows, sparse.Rows);
        Assert.Equal(full.PositionsInOrder, sparse.PositionsInOrder);
        Assert.Equal(full.Totals, sparse.Totals);
        Assert.Equal(full.Statistics, sparse.Statistics);
        Assert.Equal(full.ContractId, sparse.ContractId);
        Assert.Equal(full.Title, sparse.Title);
        Assert.Equal(full.KindTitle, sparse.KindTitle);
        Assert.Equal(full.ObjectName, sparse.ObjectName);
        Assert.Equal(full.Company, sparse.Company);
        Assert.Equal(full.Form, sparse.Form);
        Assert.Equal(full.VatRate, sparse.VatRate);
        Assert.Equal(full.VatTop, sparse.VatTop);
        Assert.Equal(full.Locked, sparse.Locked);
        Assert.Equal(full.Systems, sparse.Systems);
        Assert.Equal(full.Positions, sparse.Positions);
        Assert.Equal(full.SmrMode, sparse.SmrMode);
        Assert.Equal(full.SmrPercent, sparse.SmrPercent);
        Assert.Equal(full.MoneyFromStages, sparse.MoneyFromStages);
        Assert.Equal(full.RoundRows, sparse.RoundRows);
        Assert.Equal(full.RowRounding,sparse.RowRounding);
        Assert.Equal(full.FormRuleEvidence,sparse.FormRuleEvidence);
        Assert.Equal(full.NativeVatRate,sparse.NativeVatRate);
        Assert.Equal(full.NativeDiscountRate,sparse.NativeDiscountRate);
        Assert.Equal(full.BasisAllowed, sparse.BasisAllowed);
        Assert.Equal(full.PrintManualNumbering, sparse.PrintManualNumbering);
        Assert.Equal(full.KpPhase, sparse.KpPhase);
        Assert.Equal(full.SupportsFinalDiscount, sparse.SupportsFinalDiscount);
        Assert.Equal(full.DeclaredMaterial, sparse.DeclaredMaterial);
        Assert.Equal(full.DeclaredTotal, sparse.DeclaredTotal);
        Assert.Equal(full.SourceCheck, sparse.SourceCheck);
    }

    public void Dispose() => _conn.Dispose();
}
