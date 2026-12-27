using System.Globalization;
using System.Data.Common;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

public enum RowKind { System, Position }

/// <summary>Строка таблицы сметы: заголовок системы или позиция.</summary>
/// <param name="Level">0 — система, 1 — позиция, 2 — подсистема / подпозиция…</param>
/// <param name="SortKey">Порядок в базе (как в Python): система → позиции по «order».</param>
/// <param name="IsSub">Подпозиция (комплектующая): у неё нет своей цены и суммы.</param>
public sealed record EstimateRow(
    RowKind Kind,
    int Level,
    int SortKey,
    int Id,
    bool IsSub,
    string Num,
    string Name,
    string Unit,
    decimal Qty,
    decimal Price,
    decimal Amount,
    decimal? PurchasePrice,
    bool OutOfKp,
    string Note)
{
    // The UI needs the owning section to insert a row without guessing from row numbers.
    public int SystemId { get; init; }
    public int? ParentSystemId { get; init; }
    internal (decimal Amount,int? Parent)? SystemSmrBasis { get; init; } // section facts from the same reader as the note
    public int? ParentPositionId { get; init; }
    public decimal? WorkPrice { get; init; }
    public string Formulas { get; init; } = "";
    public double? AreaManual { get; init; }
    public bool IsAreaSummary { get; init; }
    public string Basis { get; init; } = "";
    public string CostColor { get; init; } = "";

    private NativeSaleOperands<EstimateRow> _native;
    // Separate actual nullable work FLOAT from the sale-only pair. The
    // existing source-reference carrier prevents a draft clone inheriting it.
    private NativeRowOperands<EstimateRow,long> _nativeWork;
    internal long? NativeWorkBits=>_nativeWork.For(this);
    internal void CaptureNativeWorkBits(long? bits)
    {
        if(!_nativeWork.Captured && bits is long raw && !IsSystem && Id>0)_nativeWork=new(this,raw);
    }
    internal Totals.NativeClientValues? NativeReadValues=>_native.For(this);
    // Physical children/work/area/outside values are exact readback evidence,
    // never an ordinary independent sale permission.
    internal Totals.NativeClientValues? NativeSaleValues=>!IsSystem && !IsSub && ParentPositionId is null &&
        !OutOfKp && !IsAreaSummary && !EstimateStatistics.IsWorkName(Name)?NativeReadValues:null;
    internal bool SameNativeSaleInputs(EstimateRow other)=>NativeReadValues==other.NativeReadValues && NativeWorkBits==other.NativeWorkBits;
    internal bool MatchesNativeNumber(string field,SqlWriteValue value) => field=="work_price"
        ? NativeWorkBits is not long raw || Totals.NativeClientValues.Bits(value.Value,out var work) && work==raw
        : NativeReadValues is not {} native || native.MatchesSaleBefore(field,value);
    internal EstimateRow CaptureNativeSaleInputs(Totals.NativeClientValues? native)
    {
        if(!_native.Captured && native is {} value && !IsSystem && Id>0)_native=new(this,value);
        return this;
    }

    // Only the already verified purchase/note terminal graph may carry its
    // unchanged native pair into a NEW authoritative KP row. No draft or
    // rounded equal old pair can provide a fresh SQL witness.
    internal EstimateRow? ConfirmUnchangedSaleReadback(EstimateRow original,
        SqlLinkedFinancialGraph.Snapshot before,SqlLinkedFinancialGraph.Snapshot after)
    {
        if(IsSystem || original.IsSystem || NativeReadValues is not null ||
            (this with {PurchasePrice=original.PurchasePrice,Note=original.Note})!=original ||
            Totals.NativeClientValues.ReadConfirmedSale(before,after,Id,
                System.Collections.Frozen.FrozenDictionary<SqlWriteTarget,SqlWriteAppliedChange>.Empty) is not {} raw ||
            original._native.AfterConfirmed(original,this,raw.Before,raw.After,Qty,Price) is not {} native) return null;
        if(original.NativeWorkBits is long work)
        {
            var target=new SqlWriteTarget(SqlWriteEntity.Position,Id,"work_price");
            if(!before.Cells.TryGetValue(target,out var oldWork) || !after.Cells.TryGetValue(target,out var newWork) ||
                !oldWork.Equals(newWork) || !Totals.NativeClientValues.Bits(oldWork.Value,out var bits) || bits!=work)return null;
            _nativeWork=new(this,work);
        }
        _native=native;
        return this;
    }

    public bool IsSystem => Kind == RowKind.System;

    // Пустые значения у систем и у строк без цены — чтобы таблица не пестрела нулями.
    public decimal? DisplayQty => IsSystem ? null : Qty;
    public decimal? DisplayPrice => IsSystem || IsSub || Price == 0m ? null : Price;
    public decimal? DisplayAmount => Amount == 0m || IsSub ? null : Amount;

    /// <summary>Позиция без цены: в Python её цена подсвечена красным.</summary>
    public bool HasNoPrice => !IsSystem && !IsSub && Price == 0m;
}

/// <summary>Документ сметы целиком: шапка, строки и итоги.</summary>
public sealed record EstimateDocument(
    int ContractId,
    string Title,
    string KindTitle,
    string ObjectName,
    string Company,
    string Form,
    decimal VatRate,
    bool VatTop,
    bool Locked,
    string LockedBy,
    int Systems,
    int Positions,
    IReadOnlyList<EstimateRow> Rows,
    IReadOnlyList<EstimateRow> PositionsInOrder,
    ContractTotals Totals)
{
    // Display-only title from the same SQL snapshot as the full document title.
    public string? AnnexDisplayTitle { get; init; }
    public EstimateStatistics Statistics { get; init; } = new(0, 0, 0);
    public string SmrMode { get; init; } = "";
    public decimal SmrPercent { get; init; }
    public bool MoneyFromStages { get; init; }
    // Null for synthetic snapshots that do not carry the SQL form rules.
    public bool? RoundRows { get; init; }
    internal TagRules.RoundRowsDecision? RowRounding { get; init; }
    internal TagRules.FormEvidence? FormRuleEvidence { get; init; }
    internal SqlWriteValue? NativeVatRate { get; init; }
    internal SqlWriteValue? NativeDiscountRate { get; init; }
    public bool BasisAllowed { get; init; }
    // Cold-open SQL already visits every displayed root. Keep its purchase flag
    // on that exact list so replacement/sparse snapshots cannot inherit it.
    internal bool HasRootPurchase => PositionsInOrder is EstimateReader.OpeningPositions opening
        ? opening.HasRootPurchase : PositionsInOrder.Any(row => !row.IsSub && row.PurchasePrice.HasValue);
    // Native values are retained only for an authoritative scoped-editor snapshot.
    internal IReadOnlyDictionary<int, int?>? NativeSectionOrders { get; init; }
    internal IReadOnlyDictionary<int, long?>? NativeSectionSources { get; init; }
    internal IReadOnlyDictionary<int, (int SystemId, int? ParentId, int? Order, long? StageSource, bool? Outside)>? NativePositionOrders { get; init; }
    // Print uses case-insensitive r4, unlike the editor's legacy numbering.
    public bool PrintManualNumbering { get; init; }
    // Этап подготовки КП (kp_workflow.PHASES эталона): volumes / prices / review / ready / sent.
    public string KpPhase { get; init; } = "";
    public bool SupportsFinalDiscount { get; init; }
    // Printing a discount already stored before vat_top was enabled is not permission to edit it.
    public bool PrintAllowStoredVatTopDiscount { get; init; }
    public decimal? DeclaredMaterial { get; init; }
    public decimal? DeclaredTotal { get; init; }
    public EstimateSourceCheck.Result SourceCheck => EstimateSourceCheck.Compare(DeclaredMaterial,DeclaredTotal,Totals);
}

/// <summary>Financial statistics follow material/SMR columns, independently of position names.</summary>
public sealed record EstimateStatistics(decimal Materials, decimal Smr, decimal WorkRows)
{
    public static bool IsWorkName(string name)
    {
        var text = name.Trim().ToLowerInvariant();
        if (text.StartsWith("пусконалад", StringComparison.Ordinal) ||
            text.StartsWith("пуско-налад", StringComparison.Ordinal) ||
            text.StartsWith("пнр ", StringComparison.Ordinal) ||
            text.StartsWith("работы по ", StringComparison.Ordinal)) return true;
        bool Word(string word) => text == word ||
            text.StartsWith(word, StringComparison.Ordinal) && !char.IsLetterOrDigit(text[word.Length]);
        return Word("монтаж") || Word("демонтаж") || Word("наладка");
    }
}

/// <summary>Поиск названия по всем словам, с сохранением родителей и совпавшей ветки.</summary>
public static class EstimateFilter
{
    public static IReadOnlyList<EstimateRow> Apply(IReadOnlyList<EstimateRow> rows, string query) =>
        string.IsNullOrWhiteSpace(query) ? rows : new EstimateSearchIndex(rows).Match(query);
}

/// <summary>
/// Чтение сметы документа: системы (включая подсистемы) и позиции (включая подпозиции)
/// в том же порядке, в каком их показывает Python-версия.
/// </summary>
public static partial class EstimateReader
{
    // Один батч вместо последовательных LoadHead/TagRules/Systems/Positions.
    private const string HeadSql =
        "SELECT c.id, c.kind, c.number, c.[date], c.name, o.name, COALESCE(co.name, ''), " +
        "       c.form, c.smr_mode, c.vat_rate, c.locked, c.locked_by, COALESCE(c.kp_phase, ''), " +
        "       c.smr_amount, c.smr_percent, c.transport_amount, c.pnr_amount, c.declared_material, c.declared_total " +
        "FROM contracts c JOIN objects o ON o.id = c.object_id " +
        "LEFT JOIN companies co ON co.id = c.company_id WHERE c.id = @id;";

    private const string PositionFields =
        "SELECT p.id, p.system_id, p.parent_id, p.num, p.name, p.unit, p.qty, p.price, " +
        "p.purchase_price, p.out_of_kp, p.note, p.\"order\", p.work_price, " +
        "p.area_manual, p.basis, p.extra_json, p.formulas, p.cost_color";
    private const string PositionOwnerFrom =
        " FROM positions p JOIN systems sy ON sy.id = p.system_id WHERE sy.contract_id = @id";
    private const string PositionOrder = "p.\"order\", p.id";

    // Only the existing complete Snapshot can split membership from row retrieval.
    // Rank native (nullable order, unique id) before fetching any wide/LOB fields.
    // The rank PK streams the same order, even across sections and stage copies.
    internal static string PositionReadSql(bool native, bool identity, bool metadata, System.Data.IsolationLevel? isolation)
    {
        var fields = PositionFields + (native ? ", p.stage_src" + (identity ? SqlEstimateIdentityOriginal.DisplayIdentitySuffix : "") : "");
        if (!native || !metadata || isolation != System.Data.IsolationLevel.Snapshot)
            return fields + PositionOwnerFrom + " ORDER BY " + PositionOrder;
        return "DECLARE @estimatePositionKeys TABLE (seq bigint NOT NULL PRIMARY KEY CLUSTERED, id bigint NOT NULL);" +
            "INSERT INTO @estimatePositionKeys (seq,id) SELECT ROW_NUMBER() OVER (ORDER BY " + PositionOrder + "), p.id" + PositionOwnerFrom + ";" +
            fields + " FROM @estimatePositionKeys k INNER LOOP JOIN positions p ON p.id=k.id ORDER BY k.seq OPTION (FORCE ORDER, MAXDOP 1)";
    }

    private const string BatchHeadSql = HeadSql + "SELECT [key], rules FROM tags;";

    private sealed class SystemRow
    {
        public int Id;
        public string Name = "";
        public int? ParentId;
        public int Order;
        public bool OrderWasNull;
        public long? StageSource;
        public decimal SmrAmount;
        public string SourceNum = "";
    }

    private sealed class PositionRow
    {
        public int Id;
        public int SystemId;
        public int? ParentId;
        public string Num = "";
        public string Name = "";
        public string Unit = "";
        public decimal Qty;
        public decimal Price;
        // Exact contribution from the canonical fold of this private SQL row.
        // Never copied into a writable original or another document snapshot.
        public decimal? PreparedMaterial;
        public decimal? PurchasePrice;
        public bool OutOfKp;
        public bool OutOfKpWasNull;
        public string Note = "";
        public int Order;
        public bool OrderWasNull;
        public long? StageSource;
        public bool ClipboardExact;
        public Totals.NativeClientValues? Sale;
        public long? NativeWorkBits;
        public decimal? WorkPrice;
        public double? AreaManual;
        public string Basis = "";
        public string ExtraJson = "";
        public string Formulas = "";
        public string CostColor = "";
    }

    public static EstimateDocument Load(DbConnection conn, int contractId, bool? includeDiscount = null)
    {
        // Один RTT на документ: реквизиты, правила тегов, системы и позиции
        // идут одним батчем. Итоги считаются из этих же строк.
        using var cmd = CreateLoadCommand(conn, contractId, includeDiscount);
        using var r = cmd.ExecuteReader();
        var head = ReadHead(r)
                   ?? throw new InvalidOperationException($"нет документа {contractId}");
        if (!r.NextResult())
            throw new InvalidOperationException("Батч сметы: нет правил тегов.");
        var rules = TagRules.Read(r);
        if (!r.NextResult())
            throw new InvalidOperationException("Батч сметы: нет систем.");
        var systems = ReadSystems(r);
        if (!r.NextResult())
            throw new InvalidOperationException("Батч сметы: нет позиций.");
        var positions = ReadPositions(r);

        return BuildDocument(contractId, head, rules, systems, positions);
    }

    public static async Task<EstimateDocument> LoadSqlAsync(
        Microsoft.Data.SqlClient.SqlConnection conn, int contractId, CancellationToken token,
        Microsoft.Data.SqlClient.SqlTransaction? transaction = null, bool? includeDiscount = null,
        bool captureNativeSectionOrders = false)
        => (await ReadSqlDocumentAsync(conn, contractId, token, transaction, includeDiscount,
            captureNativeSectionOrders, withMetadata: false).ConfigureAwait(false)).Document;

    internal static async Task<(EstimateDocument Document, DocRow? Metadata)> ReadSqlDocumentAsync(
        Microsoft.Data.SqlClient.SqlConnection conn, int contractId, CancellationToken token,
        Microsoft.Data.SqlClient.SqlTransaction? transaction, bool? includeDiscount,
        bool captureNativeSectionOrders, bool withMetadata, OrdinarySalesRead? saleRead = null,
        SqlEstimateIdentityOriginal.DisplayRead? identityRead = null, SqlOrdinarySaleOpening? openingSales = null)
    {
        token.ThrowIfCancellationRequested();
        using var sqlTiming = GmcSmeta.Core.StartupTrace.MeasureElapsed("estimate_sql_batch");
        GmcSmeta.Core.StartupTrace.Mark("estimate_sql_batch_begin");
        bool readIdentity = withMetadata && captureNativeSectionOrders && identityRead?.Begin(conn,transaction,contractId)==true;
        using var cmd = CreateLoadCommand(conn, contractId, includeDiscount, captureNativeSectionOrders,
            readIdentity, withMetadata, transaction?.IsolationLevel);
        cmd.Transaction = transaction;
        if (withMetadata)
        {
            if (transaction is null) throw new InvalidOperationException("Для реквизитов сметы требуется общий снимок.");
            Workspace.AppendDocumentMetadataQuery(cmd, conn, contractId, transaction, token);
        }
        if(openingSales is not null)cmd.CommandText=openingSales.Prefix("@id")+cmd.CommandText;
        using var r = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false);
        if(openingSales is not null)
        {
            using var registration=SqlReadCancellation.Register(cmd,token);
            openingSales.ReadHeader(r,token);
        }
        if (!await r.ReadAsync(token).ConfigureAwait(false))
            throw new InvalidOperationException($"нет документа {contractId}");
        var head = ReadHeadCurrent(r);
        if (saleRead?.In(transaction) == true) saleRead.Terms(head.ContractId,r.GetValue(9),
            r.FieldCount > 19 && r.GetName(19) == "discount_percent" ? r.GetValue(19) : null);
        if (!await r.NextResultAsync(token).ConfigureAwait(false))
            throw new InvalidOperationException("Батч сметы: нет правил тегов.");
        var rules = await TagRules.ReadSqlAsync(r, token).ConfigureAwait(false);
        if (!await r.NextResultAsync(token).ConfigureAwait(false))
            throw new InvalidOperationException("Батч сметы: нет систем.");
        var systems = new List<SystemRow>();
        while (await r.ReadAsync(token).ConfigureAwait(false))
            systems.Add(ReadSystemCurrent(r));
        if (!await r.NextResultAsync(token).ConfigureAwait(false))
            throw new InvalidOperationException("Батч сметы: нет позиций.");
        if (saleRead?.In(transaction) != true || !withMetadata || !captureNativeSectionOrders || head.Kind != "kp" ||
            head.Locked || head.MoneyFromStages || head.VatRate != 0m || head.DiscountPercent != 0m ||
            rules.ExplicitRoundRows(head.Form) is not false) saleRead = null;
        var positions = new List<PositionRow>();
        bool collectIdentity=readIdentity && head.Kind=="kp" && !head.Locked;
        while (await r.ReadAsync(token).ConfigureAwait(false))
        {
            if (collectIdentity) identityRead!.Observe(r);
            var p=ReadPositionCurrent(r,clipboard:withMetadata && captureNativeSectionOrders && head.Kind=="kp");
            positions.Add(p);
        }
        DocRow? metadata = null;
        if (withMetadata)
        {
            if (!await r.NextResultAsync(token).ConfigureAwait(false))
                throw new InvalidOperationException("Батч сметы: нет реквизитов документа.");
            using var registration = SqlReadCancellation.Register(cmd, token);
            metadata = Workspace.ReadSingleDocumentMetadata(r, token);
        }
        token.ThrowIfCancellationRequested();
        sqlTiming?.Dispose();
        GmcSmeta.Core.StartupTrace.Mark("estimate_sql_batch_end");
        using var timing = GmcSmeta.Core.StartupTrace.Measure("estimate_worker_dto_projection");
        var scopedOpening = withMetadata && captureNativeSectionOrders && head.Kind == "kp" &&
            transaction?.IsolationLevel == System.Data.IsolationLevel.Snapshot;
        var document=BuildDocument(contractId, head, rules, systems, positions, token, captureNativeSectionOrders, scopedOpening,saleRead);
        if (collectIdentity) identityRead!.Seal(document,metadata);
        if(transaction is not null)openingSales?.Bind(transaction,document,metadata,token);
        return (document, metadata);
    }

    private static DbCommand CreateLoadCommand(DbConnection conn, int contractId, bool? includeDiscount = null,
        bool native = false, bool identity = false, bool metadata = false, System.Data.IsolationLevel? isolation = null)
    {
        var cmd = conn.CreateCommand();
        cmd.CommandText = WithDiscountColumn(conn, BatchHeadSql, includeDiscount) +
            "SELECT id, name, parent_id, \"order\", smr_amount, source_num" + (native ? ", stage_sys_src" : "") +
            " FROM systems WHERE contract_id = @id ORDER BY \"order\", id;" + PositionReadSql(native, identity, metadata, isolation);
        if (conn is Microsoft.Data.SqlClient.SqlConnection)
            cmd.CommandText = cmd.CommandText.Replace("FROM contracts c JOIN objects",
                ", CASE WHEN c.stage_of IS NULL AND EXISTS (SELECT 1 FROM contracts st " +
                "WHERE st.stage_of=c.id AND st.stage_sum IS NOT NULL AND ISNULL(st.stage_rest,0)=0) " +
                "THEN 1 ELSE 0 END AS money_from_stages FROM contracts c JOIN objects",
                StringComparison.Ordinal);
        var parameter = cmd.CreateParameter();
        parameter.ParameterName = "@id";
        parameter.Value = contractId;
        cmd.Parameters.Add(parameter);

        return cmd;
    }

    private static string WithDiscountColumn(DbConnection conn, string sql, bool? includeDiscount = null) =>
        includeDiscount ?? SqlSchemaCompatibility.HasPreviewColumns(conn)
            ? sql.Replace("c.declared_total ", "c.declared_total, c.discount_percent ", StringComparison.Ordinal)
            : sql;

    // Structural bounds belong to this exact private row list, never to a cursor, ID,
    // revision or another list with the same count. Sparse/synthetic Rows cannot inherit them.
    internal sealed class OpeningRows : System.Collections.ObjectModel.ReadOnlyCollection<EstimateRow>
    {
        private readonly Dictionary<int, int> _last;
        private OpeningRows(List<EstimateRow> owned, Dictionary<int, int> last) : base(owned) => _last = last;
        internal bool TryLastInBranch(int header, out int end) => _last.TryGetValue(header, out end);

        internal sealed class Builder(List<EstimateRow> owned)
        {
            private Dictionary<int, int>? _last;
            internal void FinishBranch(int header)
            {
                // Keep only long runs: one entry per large group, not per position.
                if (owned.Count - header > 16) (_last ??= new()).Add(header, owned.Count - 1);
            }

            internal IReadOnlyList<EstimateRow> Seal()
            {
                if (_last is not { } last) return owned;
                _last = null; // transfer the index; no mutable map escapes with the rows
                return new OpeningRows(owned, last);
            }
        }
    }

    internal sealed class OpeningPositions(List<EstimateRow> positions, bool hasRootPurchase, Dictionary<EstimateRow,(int Index,int Count)>? exactFamilies=null,
        System.Collections.BitArray? plainFamilies=null)
        : System.Collections.ObjectModel.ReadOnlyCollection<EstimateRow>(positions)
    {
        internal bool HasRootPurchase { get; } = hasRootPurchase;
        internal int ExactFamilyIndex(EstimateRow row,int count,bool plain=false,int at=-1)
        {
            if(!plain) return exactFamilies is not null && exactFamilies.TryGetValue(row,out var f) && f.Count==count ? f.Index : -1;
            if(plainFamilies is null || plainFamilies.Length!=Count || count<0) return -1;
            if(at<0)
            {
                int lo=0,hi=Count;
                while(lo<hi) {int mid=lo+(hi-lo)/2; if(this[mid].SortKey<row.SortKey) lo=mid+1; else hi=mid;}
                at=lo;
            }
            // Native AddPositions marked this complete, contiguous root/children group, not
            // another document's equal decimal row. The next root/header cannot be swallowed.
            if(at>=Count || !ReferenceEquals(this[at],row) || !plainFamilies[at] || count>=Count-at) return -1;
            int last=at+count;
            // A stamped leaf is a complete family with zero components.
            return (count==0 ? row.ParentPositionId is null :
                this[last].ParentPositionId==row.Id && this[last].SystemId==row.SystemId) &&
                (last+1==Count || this[last+1].ParentPositionId!=row.Id) ? at : -1;
        }
    }

    private static EstimateDocument BuildDocument(int contractId, Head head, TagRules rules,
        List<SystemRow> systems, List<PositionRow> positions, CancellationToken token = default,
        bool captureNativeSectionOrders = false, bool openingBounds = false, OrdinarySalesRead? saleRead = null)
    {
        token.ThrowIfCancellationRequested();
        var rowRounding = rules.RowRounding(head.Form);
        var roundRows = rowRounding.Effective;
        var vatTop = rules.Has(head.Form, "vat_top");
        // Форма «ДНС» (r4) и теги с num_manual: номер в колонке «№» — из документа заказчика.
        var numManual = string.Equals(head.Form, "r4", StringComparison.Ordinal) ||
                        rules.Has(head.Form, "num_manual");
        var workCodes = string.Equals(head.Form, "r4", StringComparison.OrdinalIgnoreCase);
        // Emit roots and immediate children directly from their final sibling lists.
        // Include the system in the key: a component pointing across sections never belongs
        // to the displayed parent. SQL order is usually sufficient within each list.
        var siblings = new Dictionary<(int SystemId, int? ParentId), List<PositionRow>>();
        var needsSort = new HashSet<(int SystemId, int? ParentId)>();
        foreach (var p in positions)
        {
            token.ThrowIfCancellationRequested();
            var key = (p.SystemId, p.ParentId);
            if (!siblings.TryGetValue(key, out var list))
                siblings.Add(key, list = new List<PositionRow>());
            if (list.Count > 0)
            {
                var previous = list[^1];
                if (previous.Order > p.Order ||
                    (previous.Order == p.Order && previous.Id > p.Id))
                    needsSort.Add(key);
            }
            list.Add(p);
        }
        // One parent index for the whole snapshot. Lookup groups preserve
        // source order for monetary sums; display order is sorted explicitly.
        var systemsByParent = systems.ToLookup(system => system.ParentId);

        var rows = new List<EstimateRow>();
        var bounds = openingBounds ? new OpeningRows.Builder(rows) : null;
        var inOrder = new List<EstimateRow>();
        bool hasRootPurchase = false;
        Dictionary<EstimateRow,(int Index,int Count)>? exactFamilies=null;
        System.Collections.BitArray? plainFamilies=null; // at most one bit per position, no second raw-value map
        var sort = 0;
        var num = 1;   // сквозная нумерация документа, как в Python: разделы и позиции подряд

        // «Без системы» — служебный раздел: в Python он не нумеруется.
        const string NoSystem = "Без системы";

        // Сумма материалов системы: только её верхние позиции (подпозиции входят в цену родителя),
        // без «вне КП». Как System.material_sum в Python.
        var sumBySystem = new Dictionary<int, decimal>();
        // The private sibling lists still preserve native input order here. Totals can
        // consume roots without scanning every child or building another root index.
        var totals = CalculateTotals(head, rules, systems, positions, token, sumBySystem,
            ownedCandidates: id => siblings.GetValueOrDefault((id, null)), retainMaterial: true);
        // Usually input and display order coincide: reuse the exact canonical subtotal.
        // Preserve the previous decimal addition order for groups reordered after NULL normalization.
        foreach (var key in needsSort)
        {
            token.ThrowIfCancellationRequested();
            siblings[key] = siblings[key].OrderBy(p => p.Order).ThenBy(p => p.Id).ToList();
            if (key.ParentId is not null) continue;
            decimal sum = 0m;
            foreach (var p in siblings[key])
            {
                token.ThrowIfCancellationRequested();
                if (p.OutOfKp) continue;
                sum += p.PreparedMaterial ?? (roundRows ? Money.Amount(p.Qty, p.Price) : p.Qty * p.Price);
            }
            sumBySystem[key.SystemId] = sum;
        }

        decimal GroupMaterial(SystemRow system) =>
            sumBySystem.GetValueOrDefault(system.Id) +
            systemsByParent[system.Id].Sum(x => sumBySystem.GetValueOrDefault(x.Id));

        // Примечание системы: её СМР (только когда СМР считается по системам). Как COL_NOTE в Python.
        string SystemNote(SystemRow system)
        {
            if (!string.Equals(head.SmrMode, "systems", StringComparison.Ordinal)) return "";
            var subs = systemsByParent[system.Id];
            return SystemSmrNote(system.SmrAmount,subs.Any() ? subs.Sum(x => x.SmrAmount) : null);
        }

        void AddSystem(SystemRow system, int level)
        {
            token.ThrowIfCancellationRequested();
            var showHeader = !string.Equals(system.Name, NoSystem, StringComparison.Ordinal);
            var rowNum = numManual
                ? system.SourceNum
                : showHeader ? (num++).ToString() : "";
            rows.Add(new EstimateRow(RowKind.System, level, sort++, 0, false, rowNum, system.Name, "",
                0m, 0m, GroupMaterial(system), null, false, SystemNote(system))
            { SystemId = system.Id, ParentSystemId = system.ParentId, SystemSmrBasis = captureNativeSectionOrders && head.SmrMode=="systems" ? (system.SmrAmount,system.ParentId) : null });
        }

        void AddPositions(SystemRow system, int level)
        {
            if (!siblings.TryGetValue((system.Id, null), out var roots)) return;
            foreach (var p in roots)
            {
                token.ThrowIfCancellationRequested();
                var rowNum = numManual ? p.Num : p.OutOfKp ? "" : (num++).ToString();
                var row = MakeRow(p, level, sort++, rowNum, workCodes, saleRead,
                    p.PreparedMaterial is decimal material ? roundRows ? material : Money.Round2(material) : null);
                rows.Add(row);
                inOrder.Add(row);
                hasRootPurchase |= row.PurchasePrice.HasValue;
                void MarkFamily(int count,bool formulas)
                {
                    int at=inOrder.Count-count-1;
                    if(formulas) (exactFamilies??=new(ReferenceEqualityComparer.Instance)).Add(row,(at,count));
                    else if(at<positions.Count)
                        (plainFamilies??=new(positions.Count))[at]=true;
                }
                var exactFamily=openingBounds && p.ClipboardExact && !row.IsAreaSummary;
                if (!siblings.TryGetValue((system.Id, p.Id), out var children))
                {
                    if (exactFamily)
                        MarkFamily(0,!string.IsNullOrWhiteSpace(p.Formulas) && p.Formulas.Trim()!="{}");
                    continue;
                }
                bool formulaFamily=!string.IsNullOrWhiteSpace(p.Formulas) && p.Formulas.Trim()!="{}";
                foreach (var s in children)
                {
                    token.ThrowIfCancellationRequested();
                    var child = MakeRow(s, level + 1, sort++, numManual ? s.Num : "", workCodes);
                    rows.Add(child);
                    inOrder.Add(child);
                    exactFamily &= s.ClipboardExact && !child.IsAreaSummary;
                    formulaFamily |= !string.IsNullOrWhiteSpace(s.Formulas) && s.Formulas.Trim()!="{}";
                }
                if(exactFamily) MarkFamily(children.Count,formulaFamily);
                bounds?.FinishBranch(row.SortKey);
            }
        }

        var top = systemsByParent[null].OrderBy(s => s.Order).ThenBy(s => s.Id);
        foreach (var system in top)
        {
            var rootStart = rows.Count;
            AddSystem(system, 0);
            AddPositions(system, 1);
            foreach (var sub in systemsByParent[system.Id].OrderBy(s => s.Order).ThenBy(s => s.Id))
            {
                var subStart = rows.Count;
                AddSystem(sub, 1);
                AddPositions(sub, 2);
                bounds?.FinishBranch(subStart);
            }
            bounds?.FinishBranch(rootStart);
        }

        token.ThrowIfCancellationRequested();

        return new EstimateDocument(
            contractId, head.Title, head.KindTitle, head.ObjectName, head.Company,
            head.Form, head.VatRate, vatTop, head.Locked, head.LockedBy,
            rows.Count - inOrder.Count, inOrder.Count,
            bounds?.Seal() ?? rows, openingBounds ? new OpeningPositions(inOrder, hasRootPurchase,positions.Count==inOrder.Count ? exactFamilies : null,
                positions.Count==inOrder.Count ? plainFamilies : null) : inOrder, totals)
        {
            AnnexDisplayTitle = head.Kind == "main" ? AgreementPresentation.AnnexTitle(contractId, head.Name) : null,
            SmrMode = head.SmrMode,
            SmrPercent = head.SmrPercent,
            PrintManualNumbering = string.Equals(head.Form, "r4", StringComparison.OrdinalIgnoreCase) ||
                rules.Has(head.Form, "num_manual"),
            MoneyFromStages = head.MoneyFromStages,
            RoundRows = roundRows,
            RowRounding = rowRounding,
            FormRuleEvidence=rules.ExactForm(head.Form),NativeVatRate=head.NativeVatRate,NativeDiscountRate=head.NativeDiscountRate,
            BasisAllowed = AreaCellPresentation.IsBasisAllowed(head.Form, rules.Has(head.Form, "basis")),
            NativeSectionOrders = captureNativeSectionOrders
                ? systems.ToDictionary(s => s.Id, s => s.OrderWasNull ? (int?)null : s.Order) : null,
            NativeSectionSources = captureNativeSectionOrders
                ? systems.ToDictionary(s => s.Id, s => s.StageSource) : null,
            NativePositionOrders = captureNativeSectionOrders
                ? positions.ToDictionary(p => p.Id, p => (p.SystemId, p.ParentId,
                    p.OrderWasNull ? (int?)null : p.Order, p.StageSource, p.OutOfKpWasNull ? (bool?)null : p.OutOfKp)) : null,
            Statistics = Statistics(totals, positions),
            KpPhase = head.KpPhase,
            SupportsFinalDiscount=DiscountPolicy.SupportsDiscount(vatTop,rules.Has(head.Form,"ks_dns"),head.Form,head.ObjectName),
            PrintAllowStoredVatTopDiscount = rules.HasOnly(head.Form, "vat_top") &&
                !string.Equals(head.Form, "dns", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(head.Form, "r4", StringComparison.OrdinalIgnoreCase) &&
                DiscountPolicy.SupportsDiscount(false, false, head.Form, head.ObjectName),
            DeclaredMaterial = head.DeclaredMaterial,
            DeclaredTotal = head.DeclaredTotal
        };
    }

    internal static string SystemSmrNote(decimal own,decimal? children) =>
        children is decimal group && own==0m ? group!=0m ? $"СМР раздела {Money.Format(group)}" : "СМР раздела —" :
        own!=0m ? $"СМР {Money.Format(own)}" : "СМР —";

    private static EstimateRow MakeRow(PositionRow p, int level, int sortKey, string num, bool workCodes = false,
        OrdinarySalesRead? saleRead = null, decimal? preparedAmount = null)
    {
        // Показ всегда до копеек (как колонка «Сумма» в Python); итоги считает Totals — там точная сумма.
        var amount = preparedAmount ?? Money.Amount(p.Qty, p.Price);
        var basis = p.Basis;
        bool summary;
        if (workCodes) basis = AreaCellPresentation.ReadWorkCode(basis, p.ExtraJson, true, out summary);
        else summary = Area.IsSummary(p.ExtraJson);
        var row = new EstimateRow(RowKind.Position, level, sortKey, p.Id, p.ParentId is not null,
            num, p.Name, p.Unit, p.Qty, p.Price, amount, p.PurchasePrice, p.OutOfKp, p.Note)
        {
            SystemId = p.SystemId, ParentPositionId = p.ParentId, WorkPrice = p.WorkPrice,
            AreaManual = p.AreaManual, IsAreaSummary = summary,
            Basis = basis, Formulas = p.Formulas, CostColor = p.CostColor
        };
        row.CaptureNativeSaleInputs(p.Sale);
        row.CaptureNativeWorkBits(p.NativeWorkBits);
        if (saleRead is not null && p.Sale?.SalePair is { } native) saleRead.Observe(row,native.Qty,native.Price);
        return row;
    }

    private sealed class Head
    {
        public int ContractId;
        public string Title = "";
        public string Name = "";
        public string KindTitle = "";
        public string ObjectName = "";
        public string Company = "";
        public string Form = "";
        public string SmrMode = "";
        public decimal VatRate;
        public SqlWriteValue? NativeVatRate;
        public SqlWriteValue? NativeDiscountRate;
        public bool Locked;
        public string LockedBy = "";
        public string Kind = "";
        public string KpPhase = "";
        public decimal SmrAmount;
        public decimal SmrPercent;
        public bool MoneyFromStages;
        public decimal Transport;
        public decimal Pnr;
        public decimal DiscountPercent;
        public decimal? DeclaredMaterial;
        public decimal? DeclaredTotal;
    }

    private static Head? ReadHead(DbDataReader r)
    {
        return r.Read() ? ReadHeadCurrent(r) : null;
    }

    private static Head ReadHeadCurrent(DbDataReader r)
    {
        var kind = Str(r, 1);
        var kindTitle = kind switch { "main" => "Договор", "dop" => "Допсоглашение", _ => "КП" };
        return new Head
        {
            ContractId = SqlInteger.ReadInt32(r, 0),
            Kind = kind,
            KindTitle = kindTitle,
            Title = AgreementPresentation.FormatDocumentTitle(kindTitle, Str(r, 2), Str(r, 3), Str(r, 4)),
            Name = Str(r, 4),
            ObjectName = Str(r, 5),
            Company = Str(r, 6),
            Form = Str(r, 7),
            SmrMode = Str(r, 8),
            VatRate = Dec(r, 9), NativeVatRate=SqlWriteValue.From(r.IsDBNull(9)?null:r.GetValue(9)),
            Locked = !r.IsDBNull(10) && Convert.ToBoolean(r.GetValue(10)),
            LockedBy = Str(r, 11),
            KpPhase = Str(r, 12),
            SmrAmount = Dec(r, 13),
            SmrPercent = Dec(r, 14),
            Transport = Dec(r, 15),
            Pnr = Dec(r, 16),
            DeclaredMaterial = r.IsDBNull(17)?null:Dec(r,17),
            DeclaredTotal = r.IsDBNull(18)?null:Dec(r,18),
            DiscountPercent = r.FieldCount > 19 && r.GetName(19) != "money_from_stages"
                ? DiscountPolicy.ReadPercent(r, 19) : 0m,
            NativeDiscountRate=SqlWriteValue.From(r.FieldCount>19 && r.GetName(19)!="money_from_stages" && !r.IsDBNull(19)?r.GetValue(19):null),
            MoneyFromStages = r.GetName(r.FieldCount - 1) == "money_from_stages" &&
                Convert.ToBoolean(r.GetValue(r.FieldCount - 1), CultureInfo.InvariantCulture),
        };
    }

    private static List<SystemRow> ReadSystems(DbDataReader r)
    {
        var list = new List<SystemRow>();
        while (r.Read()) list.Add(ReadSystemCurrent(r));
        return list;
    }

    private static SystemRow ReadSystemCurrent(DbDataReader r) => new SystemRow
    {
        Id = SqlInteger.ReadInt32(r, 0),
        Name = Str(r, 1),
        ParentId = r.IsDBNull(2) ? null : SqlInteger.ReadInt32(r, 2),
        Order = r.IsDBNull(3) ? 0 : SqlInteger.ReadInt32(r, 3),
        OrderWasNull = r.IsDBNull(3),
        SmrAmount = Dec(r, 4),
        SourceNum = Str(r, 5),
        StageSource = r.FieldCount > 6 && !r.IsDBNull(6) ? SqlInteger.ReadInt64(r, 6) : null,
    };

    private static List<PositionRow> ReadPositions(DbDataReader r)
    {
        var list = new List<PositionRow>();
        while (r.Read()) list.Add(ReadPositionCurrent(r));
        return list;
    }

    private readonly record struct PositionColumns(int Id, int System, int Parent, int Number, int Name, int Unit, int Qty,
        int Price, int Purchase, int Outside, int Note, int Order, int Work, int Manual, int Basis, int Extra, int Formulas, int Color);
    private static readonly PositionColumns DocumentColumns = new(0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17);
    private static PositionRow ReadPositionCurrent(DbDataReader r,bool clipboard=false) =>
        ReadPositionCurrent(r,DocumentColumns,r.FieldCount > 18 ? 18 : -1,clipboard);

    private static PositionRow ReadPositionCurrent(DbDataReader r,in PositionColumns c,int stage,bool clipboard=false)
    {
        // Both the legacy decimal and the row's exact nullable FLOAT use the same read scalar.
        var qty = r.GetValue(c.Qty); var price = r.GetValue(c.Price);
        var purchase=r.GetValue(c.Purchase); var work=r.GetValue(c.Work);
        var row=new PositionRow
        {
            Id = SqlInteger.ReadInt32(r,c.Id), SystemId = SqlInteger.ReadInt32(r,c.System),
            ParentId = r.IsDBNull(c.Parent) ? null : SqlInteger.ReadInt32(r,c.Parent),
            Num = Str(r,c.Number), Name = Str(r,c.Name), Unit = Str(r,c.Unit),
            Sale = Totals.NativeClientValues.Read(qty,price,null),
            NativeWorkBits = Totals.NativeClientValues.Bits(work,out var workBits)?workBits:null,
            Qty = Dec(qty), Price = Dec(price), PurchasePrice = purchase is null or DBNull ? null : Dec(purchase),
            OutOfKp = !r.IsDBNull(c.Outside) && Convert.ToBoolean(r.GetValue(c.Outside)), OutOfKpWasNull = r.IsDBNull(c.Outside),
            Note = Str(r,c.Note), Order = r.IsDBNull(c.Order) ? 0 : SqlInteger.ReadInt32(r,c.Order), OrderWasNull = r.IsDBNull(c.Order),
            WorkPrice = work is null or DBNull ? null : Dec(work),
            AreaManual = r.IsDBNull(c.Manual) ? null : Convert.ToDouble(r.GetValue(c.Manual), CultureInfo.InvariantCulture),
            Basis = Str(r,c.Basis), ExtraJson = Str(r,c.Extra), Formulas = Str(r,c.Formulas), CostColor = Str(r,c.Color),
            StageSource = stage >= 0 && !r.IsDBNull(stage) ? SqlInteger.ReadInt64(r,stage) : null,
        };
        if (clipboard && !row.OutOfKp && !row.StageSource.HasValue && !row.AreaManual.HasValue &&
            (!row.ParentId.HasValue || row.Price==0 && row.WorkPrice is null && (row.PurchasePrice is null ||
                !string.IsNullOrWhiteSpace(row.Formulas) && row.Formulas.Trim()!="{}")))
            row.ClipboardExact=ExactClipboardFloat(qty,row.Qty) && ExactClipboardFloat(price,row.Price) &&
                ExactClipboardFloat(purchase,row.PurchasePrice) && ExactClipboardFloat(work,row.WorkPrice);
        return row;
    }

    private static string Str(DbDataReader r, int i) => r.IsDBNull(i) ? "" : Convert.ToString(r.GetValue(i)) ?? "";

    // A clipboard witness, not a write capability. Keep the reference/count for
    // exact formula families or one bit for each exact plain root in the same
    // publication; never retain four parallel native scalar arrays.
    internal static bool ExactClipboardFloat(DbDataReader reader,int ordinal,decimal? value) =>
        ExactClipboardFloat(reader.GetValue(ordinal),value);
    private static bool ExactClipboardFloat(object? raw,decimal? value) =>
        raw is null or DBNull ? !value.HasValue : value.HasValue && raw is double native &&
            BitConverter.DoubleToInt64Bits(native)==BitConverter.DoubleToInt64Bits((double)value.Value);

    private static decimal Dec(DbDataReader r, int i) =>
        Dec(r.GetValue(i));
    private static decimal Dec(object? value) => value is null or DBNull ? 0m : Money.FromDouble(Convert.ToDouble(value));
}
