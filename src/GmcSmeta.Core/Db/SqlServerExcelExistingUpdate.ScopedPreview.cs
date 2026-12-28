using System.Data;
using System.Globalization;
using System.IO;
using System.Text;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerExcelExistingUpdate
{
    private const int ScopedPreviewLimit = 20_000;

    internal sealed record ScopedSpecificationPreview(IReadOnlyList<ExcelExistingDifference> Differences,
        string Summary, SqlWriteFeedCursor Cursor, ScopedExcelQuantityBatchEvidence? ApplyEvidence,
        string ApplyUnavailableReason, SqlExcelAppendCommand? NewSection = null, ExcelExistingUpdatePlan.ScopedMappingOffer? Mapping = null, string FormulaReview = "");

    // These are display-only addresses from the already retained comparison
    // snapshot. Do not normalize the labels or infer a new mapping. Escape
    // boundary/repeated and nonstandard whitespace so caption variants with
    // the same comparison key remain visibly distinct at confirmation.
    private static string ReviewLiteral(string value)
    {
        var text=new StringBuilder(value.Length+2).Append('«');
        for(int i=0;i<value.Length;i++)
        {
            char c=value[i];
            if(c is '\\' or '«' or '»')text.Append('\\').Append(c);
            else if(char.IsControl(c) || char.IsWhiteSpace(c) &&
                (c!=' ' || i==0 || i==value.Length-1 || value[i-1]==' '))
                text.Append("\\u").Append(((int)c).ToString("X4",CultureInfo.InvariantCulture));
            else text.Append(c);
        }
        return text.Append('»').ToString();
    }

    internal static string ReviewSourceAddress(ExcelImportBlock? block,ExcelExistingSourceRow row) =>
        "Excel: "+(block is null?"лист не указан":$"лист {ReviewLiteral(block.Sheet)}, блок {block.FirstRow}–{block.LastRow}")+
        $" | стр. {row.SourceRow} | порядок в сравнении {row.Ordinal} | stable ID {row.StableId?.ToString()??"нет"}"+
        $" | раздел {ReviewLiteral(row.SectionPath)} | родитель (порядок {row.ParentOrdinal?.ToString()??"—"}) {ReviewLiteral(row.ParentName)}";

    internal static string ReviewSourceText(ExcelImportBlock? block,ExcelExistingSourceRow row) =>
        ReviewSourceAddress(block,row)+$" | {ReviewLiteral(row.Name)} / {ReviewLiteral(row.Unit)} | количество {row.Quantity} | цена {row.Price}";

    internal static string ReviewNativeAddress(ExcelExistingDbRow row) =>
        $"SQL ID {row.Id} | раздел SQL ID {row.SystemId} {ReviewLiteral(row.SectionPath)}"+
        $" | родитель SQL ID {row.ParentId?.ToString()??"—"} {ReviewLiteral(row.ParentName)}"+
        $" | ранее сохранённая строка Excel {row.SourceRow?.ToString()??"—"}";

    internal static string ReviewNativeText(ExcelExistingDbRow row) =>
        ReviewNativeAddress(row)+$" | КП: {ReviewLiteral(row.Name)} / {ReviewLiteral(row.Unit)}"+
        $" | источник: {ReviewLiteral(ExcelSourceIdentity.MatchName(row.ExtraJson,row.Name))}"+
        $" | первая марка: {ReviewLiteral(ExcelSourceIdentity.FirstName(row.ExtraJson)??"не сохранена")}"+
        $" | объём {row.Quantity} | сохранённая цена {row.Price}";
    internal static bool SupportsScopedSpecificationPreview(SqlSectionIdentity owner) =>
        owner is { Schema32Fixture: true, ContractId: > 0 and <= int.MaxValue, ObjectId: > 0, Kind: "kp",
            Locked: false, StageOf: null, AgreementId: null, BaseContractId: null };

    internal static string ScopedSpecificationRevision(SqlWriteFeedCursor cursor) =>
        "s01-preview:" + cursor.ProtocolEpoch.ToString("N") + "/" + cursor.Version.ToString(CultureInfo.InvariantCulture);

    // Only the owner SELECT and the complete unfiltered ordinary projection from this
    // transaction certify the size. Neither the file row count nor the edited subset can.
    internal sealed class ComparisonSnapshot
    {
        private readonly SqlTransaction transaction;
        private readonly string fixture;
        internal SqlSectionIdentity Identity { get; }
        internal PreviewPayload Origin { get; }
        internal bool WithinQuantityLimit { get; }

        private ComparisonSnapshot(SqlTransaction tx,string nonce,SqlSectionIdentity identity,PreviewPayload origin)
        {
            (transaction,fixture,Identity,Origin)=(tx,nonce,identity,origin);
            WithinQuantityLimit=OrdinaryQuantityLimit(origin,identity.ObjectId);
        }

        internal static bool OrdinaryQuantityLimit(PreviewPayload origin,long objectId)
        {
            if (origin.ObjectId!=objectId || origin.Protected || origin.AreaMode.Length!=0)
                throw new SqlWriteDependencyException("Сравнение доступно для обычного КП без этапов и свёртки м².");
            return 1L+origin.Projection.NativeSections.Count+origin.Projection.Rows.Count<=SqlEstimateIdentityCommand.MaxExcelPreservedRows;
        }

        internal static ComparisonSnapshot Read(SqlConnection conn,SqlTransaction tx,string nonce,SqlSectionIdentity expected,CancellationToken ct)
        {
            SqlFeedSnapshot.RequireSnapshot(conn,tx);
            var actual=SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,expected.ContractId,ct);
            if (actual != expected)
                throw new SqlWriteDependencyException("Изменились реквизиты или принадлежность КП. Обновите КП.");
            GuardScopedSpecificationPreview(conn, tx, expected.ContractId, ct);
            var origin=ReadPreviewInTransaction(conn, tx, expected.ContractId, captureBaseline: false, token: ct);
            return new(tx,nonce,actual,origin);
        }

        internal SqlSectionIdentity Require(SqlConnection conn,SqlTransaction tx,string? nonce,long id)
        {
            SqlFeedSnapshot.RequireSnapshot(conn,tx); // also verifies that tx still belongs to conn
            if (!ReferenceEquals(transaction,tx) || fixture!=nonce || Identity.ContractId!=id)
                throw new SqlWriteDependencyException("Изменился исходный снимок КП.");
            return Identity;
        }
    }

    internal static Task<ScopedSpecificationPreview> CompareOwnedSpecificationAsync(string connection, string nonce,
        SqlWriteFeedCursor displayed, SqlSectionIdentity expected, string file, string fingerprint,
        ExcelImportBlock block, CancellationToken token,IReadOnlyList<ExcelExistingUpdatePlan.ScopedMappingChoice>? choices=null)
    {
        if (!SupportsScopedSpecificationPreview(expected) || expected.ProtocolEpoch != displayed.ProtocolEpoch ||
            displayed.IsPartial)
            throw new SqlWriteDependencyException("Для сравнения нужен подтверждённый снимок обычного КП без связей.");

        return SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
        {
            if(block.Sections.Any(s=>s.Positions.Any(p=>p.Children.Any(c=>c.Children.Count!=0))))
                throw new SqlWriteDependencyException("В Excel есть вложенный комплект. Проверьте структуру до импорта. КП не изменено.");
            if (block.PositionCount is < 1 or > ScopedPreviewLimit)
                throw new SqlWriteDependencyException("Выберите непустой блок Excel до 20 000 строк.");
            // Keep the parsed workbook's physical version until comparison ends.
            using var workbook = System.IO.File.Open(file, System.IO.FileMode.Open,
                System.IO.FileAccess.Read, System.IO.FileShare.Read);
            if (!string.Equals(FileFingerprint(workbook, ct), fingerprint, StringComparison.OrdinalIgnoreCase))
                throw new SqlWriteDependencyException("Файл Excel изменился. Выберите его заново.");

            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed);
            var sameSnapshot=ComparisonSnapshot.Read(conn,tx,nonce,expected,ct);
            var actual=sameSnapshot.Identity;
            var origin=sameSnapshot.Origin;

            // Never return the legacy plan. Carry only the exact, immutable
            // S-01 evidence for an independently preflighted batch.
            var source = ExcelExistingUpdatePlan.Flatten([block], ct);
            var plan = ExcelExistingUpdatePlan.Build(expected.ContractId,
                ScopedSpecificationRevision(cursor),
                fingerprint, origin.Projection.Rows, source, origin.Projection.InsertionSystems,
                token: ct, additionBlocker: origin.Projection.AdditionIssue,
                composition: new ExcelExistingComposition(expected.ContractId, origin.ObjectId, origin.AreaMode,
                    origin.Projection.NativeSections));
            // Preserve a read-only comparison, never a typed write intent. A
            // stale numeric cache can still accompany an invalid Excel reference.
            if(block.HasUnusableFormulaCache)
                return new ScopedSpecificationPreview(plan.Differences.Select(ScopedExcelQuantityBatchEvidence.ForScopedPreview).ToArray(),
                    "Сравнение доступно без записи",cursor,null,
                    "В блоке есть пустые, ошибочные или устаревшие результаты формул. Пересчитайте и сохраните файл Excel, затем сравните заново.");
            // The original PlanId binds the checked file, cursor, every unchanged candidate
            // and its physical owner. Recompute it in this snapshot before using the complete set of explicit pairs.
            var capabilities=SpecificationCapabilities(conn,tx,ct);
            if(choices is not null)plan=plan.ResolveScopedQuantityMapping(actual,choices,ct,capabilities.CanAppend);
            var summary = string.Join("  |  ", plan.Differences.GroupBy(row => row switch
                {
                    { ExplicitlySkipped:true } => "Пропущено по вашему выбору",
                    { ReviewedRetained:true } => "Сопоставлено без изменения полей КП",
                    { ReferenceOnlyPriceNoteDifference: true } => "Цены и примечания останутся из КП",
                    { Kind: ExcelExistingChangeKind.DeletedInSource } => "Нет в Excel, останутся в КП",
                    _ when ScopedExcelQuantityBatchEvidence.IsReferenceOnlyNewRoot(row) => "Новые строки Excel, не добавятся в КП",
                    _ => row.Kind.ToString()
                }).Select(g => $"{g.Key}: {g.Count()}"));
            var selection=plan.Differences.Any(row=>row is {Source:not null,Existing:null}) && capabilities.CanAppend
                ? SqlExcelAppendCommand.SelectNewSections(block,plan,origin.Projection.NativeSections,actual,includeQuantity:true) : null;
            bool combined=selection?.ChangedOrdinals is {Length:>0};
            var (apply, reason) = PrepareSpecificationPreviewApply(conn, tx, nonce, actual, cursor, plan, capabilities, sameSnapshot, ct,
                combined ? selection : null);
            SqlExcelAppendCommand? section = null;
            if (selection is not null && (!combined || apply is not null))
            {
                try
                {
                    section=SqlExcelAppendCommand.SpecificationPreview(conn,tx,nonce,sameSnapshot,file,fingerprint,selection,ct,combined ? apply : null);
                    if (section is not null)
                    {
                        apply=null; // one combined packet, not a second quantity operation
                        summary=$"К добавлению: {section.SectionDescription}, позиций: {section.SectionRows}. "+
                            (section.ChangedQuantities==0 ? "Существующие разделы и строки КП сохранятся" :
                            $"Новые объёмы для {section.ChangedQuantities} строк. Остальные поля КП сохранятся");
                        if (section.ComponentRows>0)summary+=$". В том числе прямых комплектующих: {section.ComponentRows}";
                        if (section.UnchangedRows>0)summary+=$". Проверено существующих строк без записи: {section.UnchangedRows}";
                        int skipped=plan.Differences.Count(row=>row.ExplicitlySkipped);
                        if(skipped!=0)summary+=$". Пропущено по вашему выбору: {skipped}";
                        int retained=selection.Kept.Count(row=>row.RetainsOrdinaryValues);
                        if(retained!=0)summary+=$". Сохранено из КП без записи ручных полей: {retained}";
                        summary+=section.NewCatalogNotice;
                        reason="";
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException ||
                    ex is SqlException { Number:51007 or 8622 }) { reason=ex.Message; }
            }
            // A packet containing genuinely new sections or component rows
            // never degrades into a partial quantity-only write on append failure.
            if(combined && section is null)
            {
                apply=null;
                if(reason.Length==0)reason="Не подтверждён атомарный пакет добавлений и изменений объёма Excel.";
            }
            if (apply is not null)
            {
                var eligible = apply.Edits.Select(edit => edit.SourceOrdinal).ToHashSet();
                foreach (var difference in plan.Differences)
                    difference.ScopedApplyAllowed = difference.Source is { } sourceRow && eligible.Contains(sourceRow.Ordinal);
            }
            var retainedOrdinals=section is null ? null : selection!.Kept.Where(row=>row.RetainsOrdinaryValues)
                .Select(row=>row.Source.Ordinal).ToHashSet();
            var published = plan.Differences.Select(row => row.ExplicitlySkipped || row.ReviewedRetained ? row :
                row.Source is {} preserved && retainedOrdinals?.Contains(preserved.Ordinal)==true ?
                new ExcelExistingDifference{Kind=ExcelExistingChangeKind.Conflict,Source=preserved,Existing=row.Existing,
                    Explanation="Исходная строка Excel совпала. Текущий объём, маркировка, цены, формулы, примечание и другие поля КП сохранены без записи."} :
                section is not null && row is { Source:not null, Existing:null } ?
                new ExcelExistingDifference { Kind=ExcelExistingChangeKind.Added,Source=row.Source,Existing=null,
                    Explanation=row.Source.ParentOrdinal is not null ? $"Комплектующая будет добавлена к позиции «{row.Source.ParentName}»." :
                        section.AddsToExistingSection(row.Source.SectionPath) ? "Будет добавлена в существующий раздел. Остальные позиции не изменятся." :
                        "Будет добавлена с новым разделом целиком. Существующие позиции не изменятся." } :
                section is not null && row is {Source:{} receivingSource,Existing:{} receivingParent} &&
                    receivingParent.Quantity!=receivingSource.Quantity && section.KeepsReceivingParent(receivingParent.Id) ?
                new ExcelExistingDifference { Kind=row.Kind,Source=receivingSource,Existing=receivingParent,
                    Explanation="Текущий объём родителя останется из КП. Будут добавлены только новые комплектующие." } :
                section is not null && row is {Source:not null,Existing:not null,Kind:ExcelExistingChangeKind.Changed} && section.ChangesQuantity(row.Source.Ordinal) ?
                new ExcelExistingDifference { Kind=row.Kind,Source=row.Source,Existing=row.Existing,
                    Explanation="Будет записан подтверждённый новый объём. Цены, примечание и остальные поля останутся из КП." } :
                section is not null && row is { Source:{} keptSource,Existing:{} keptRow,Kind:ExcelExistingChangeKind.Unchanged } ?
                new ExcelExistingDifference { Kind=row.Kind,Source=keptSource,Existing=keptRow,
                    Explanation=keptRow.Name!=keptSource.Name ? "Совпадает исходное имя из Excel. Маркировка КП сохранится без изменений." :
                        keptSource.Basis.Length!=0 ? "Строка сверена. Текущее обоснование КП останется без изменений." :
                        "Точное совпадение. Строка КП останется без записи." } :
                ScopedExcelQuantityBatchEvidence.ForScopedPreview(row)).ToArray();
            var mapping=choices is null && section is null && apply is null &&
                sameSnapshot.WithinQuantityLimit
                ? plan.ScopedQuantityMapping(actual,ct,capabilities.CanAppend) : null;
            if(mapping is not null && !capabilities.CanApplyRows)mapping=null;
            if(mapping is not null)reason=$"Выберите строку и нажмите «Сопоставить 1:1…». Неоднозначных строк: {mapping.Rows.Count}. Сопоставьте или явно пропустите каждую; иначе запись недоступна.";
            if(block.FormulaReview.Length!=0)summary=block.FormulaReview+" "+summary;
            return new ScopedSpecificationPreview(published, summary, cursor, apply, reason, section,mapping,block.FormulaReview);
        }, token);
    }

    // A selected block is one operation. Only an explicit skip may remove an
    // unmatched input from it; a missing append adapter/proof is not a skip.
    internal static bool MayPrepareSpecificationQuantities(IReadOnlyList<ExcelExistingDifference> differences,
        SqlExcelAppendCommand.SectionSelection? selection) =>
        selection?.ChangedOrdinals is {Length:>0} ||
        !differences.Any(row=>row is {Source:not null,Existing:null,ExplicitlySkipped:false});

    private static (ScopedExcelQuantityBatchEvidence? Evidence, string Reason) PrepareSpecificationPreviewApply(
        SqlConnection conn, SqlTransaction tx, string nonce, SqlSectionIdentity owner, SqlWriteFeedCursor cursor,
        ExcelExistingUpdatePlan plan, ScopedSpecificationCapabilities capabilities, ComparisonSnapshot sameSnapshot, CancellationToken token,
        SqlExcelAppendCommand.SectionSelection? appendSelection=null)
    {
        if (!MayPrepareSpecificationQuantities(plan.Differences,appendSelection))
            return (null, "Не подтверждено добавление всех новых строк. Отдельно записать объёмы этого блока нельзя.");
        if (appendSelection is null && !plan.Differences.All(ScopedExcelQuantityBatchEvidence.SupportsDifference))
            return (null, "Запись недоступна: в Excel есть спорные или связанные строки. Подготовьте блок с точными соответствиями.");
        var candidates = appendSelection?.ChangedOrdinals ?? plan.Differences.Where(row => row is { Kind: ExcelExistingChangeKind.Changed, SafeForBulk: true, CanConfirmLegacySource: false, Source: not null })
            .Select(row => row.Source!.Ordinal).Take(ScopedExcelQuantityBatchEvidence.MaxSelected + 1).ToArray();
        if (candidates.Length == 0)
            return (null, "Нет подтверждённых изменений объёма. Ручные объёмы и связанные строки не заменяются.");
        if (candidates.Length > ScopedExcelQuantityBatchEvidence.MaxSelected || !sameSnapshot.WithinQuantityLimit)
            return (null, "Для записи нужен блок до 32 изменённых строк и КП в пределах проверяемого состава.");
        if (!capabilities.CanApplyRows)
            return (null, "Для этой базы не включена подтверждаемая запись объёмов Excel. Сравнение доступно.");
        try
        {
            var native = SqlEstimateIdentityOriginal.Capture(conn, tx, nonce, owner, token);
            var candidate = ScopedExcelQuantityBatchEvidence.Prepare(plan, plan.FileSha256, cursor, owner, native, candidates, token,appendSelection);
            return (SqlEstimateIdentityCommand.PrepareExcelQuantityPreview(conn,tx,candidate,sameSnapshot,token), "");
        }
        catch (SqlWriteDependencyException error) { return (null, error.Message); }
        catch (SqlException error) when (error.Number == 51007)
        {
            return (null, "Запись недоступна: обнаружены связанные документы, закупки, акты или движения.");
        }
        catch (SqlException error) when (error.Number == 8622)
        {
            return (null, "SQL Server не смог построить адресную проверку для записи Excel. Сравнение доступно.");
        }
    }

    // One instance per owned SNAPSHOT transaction. Reuse just the identical adapter-list
    // SELECT; the separate receipt-column probe and writer-side guards remain independent.
    internal sealed class ScopedSpecificationCapabilities(Func<IReadOnlySet<string>> readKinds, Func<bool> hasReceiptColumn)
    {
        private IReadOnlySet<string>? enabled;
        private IReadOnlySet<string> Enabled => enabled ??= readKinds();
        internal bool CanAppend => Enabled.Contains(SqlExcelAppendCommand.FixtureKind);
        internal bool CanApplyRows => Enabled.Contains(SqlPurchasePriceKeyCommand.FixtureKind) && hasReceiptColumn();
    }

    private static ScopedSpecificationCapabilities SpecificationCapabilities(SqlConnection conn, SqlTransaction tx, CancellationToken token) =>
        new(() => SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn, tx, token), () => SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, token));

    internal sealed record ScopedSpecificationWriteInput(FileStream Workbook, SqlWritePreparedCommand Command) : IDisposable
    {
        public void Dispose() => Workbook.Dispose();
    }

    internal static async Task<ScopedSpecificationWriteInput> PrepareScopedSpecificationWriteAsync(string connection,
        string file, ScopedExcelQuantityBatchEvidence evidence, IReadOnlyCollection<int> selected, Guid session, CancellationToken token)
    {
        // Return the worker's read-only handle to the caller, which holds it
        // through FIFO receipt handling. Dispose it here if preparation fails.
        var workbook = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (!string.Equals(FileFingerprint(workbook, token), evidence.FileFingerprint, StringComparison.OrdinalIgnoreCase))
                throw new SqlWriteDependencyException("Файл Excel изменился после подтверждения. Сравните заново.");
            var subset = evidence.SelectOrdinals(selected);
            var prepared = await SqlFeedSnapshot.RunOwnedSchema32Async(connection, evidence.Nonce, (conn, tx, ct) =>
            {
                var current = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, evidence.Cursor);
                if (current.Version != evidence.Cursor.Version || !SpecificationCapabilities(conn,tx,ct).CanApplyRows)
                    throw new SqlWriteDependencyException("Снимок или допуск S-01 изменился после сравнения. Сравните заново.");
                var command = SqlEstimateIdentityCommand.CreateExcelQuantityBatch(subset, Guid.NewGuid(), session);
                command.RequireExcelQuantitySnapshot(conn, tx, ct);
                return SqlWriteExecutor.Prepare(command.Intent, command);
            }, token).ConfigureAwait(false);
            return new(workbook, prepared);
        }
        catch
        {
            workbook.Dispose();
            throw;
        }
    }

    internal static async Task<ScopedSpecificationWriteInput> PrepareScopedSectionWriteAsync(string connection,
        string file,ScopedSpecificationPreview result,Guid session,CancellationToken token)
    {
        var section=result.NewSection ?? throw new InvalidOperationException("Не подтверждён состав новых разделов Excel.");
        var workbook=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read);
        try
        {
            if (!string.Equals(FileFingerprint(workbook,token),section.SpecFileHash,StringComparison.OrdinalIgnoreCase))
                throw new SqlWriteDependencyException("Изменился файл спецификации; сравните заново.");
            var prepared=await SqlFeedSnapshot.RunOwnedSchema32Async(connection,section.FixtureNonce,(conn,tx,ct)=>
            {
                var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,result.Cursor);
                if (cursor.Version!=result.Cursor.Version ||
                    !SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,ct).Contains(SqlExcelAppendCommand.FixtureKind))
                    throw new SqlWriteDependencyException("Изменились состав КП или допуск S-01.");
                var command=section.PrepareSpecification(session);
                command.RequireSpecOriginal(conn,tx,ct);
                return SqlWriteExecutor.Prepare(command.Intent,command);
            },token).ConfigureAwait(false);
            return new(workbook,prepared);
        }
        catch { workbook.Dispose(); throw; }
    }

    private static void GuardScopedSpecificationPreview(SqlConnection conn, SqlTransaction tx, long id, CancellationToken token)
    {
        // The reused legacy matcher reads parent labels. Reject foreign
        // physical parents and oversized inputs before that projection.
        using var cmd = new SqlCommand("""
            SELECT CONVERT(bit, CASE WHEN
              NOT EXISTS(SELECT 1 FROM dbo.contracts WHERE id=@id AND m2_mode=N'')
              OR (SELECT COUNT_BIG(*) FROM dbo.systems WHERE contract_id=@id)>@limit
              OR (SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
                     WHERE s.contract_id=@id)>@limit
              OR EXISTS(SELECT 1 FROM dbo.systems s LEFT JOIN dbo.systems parent ON parent.id=s.parent_id
                  WHERE s.contract_id=@id AND s.parent_id IS NOT NULL AND (parent.id IS NULL OR parent.contract_id<>@id))
              OR EXISTS(SELECT 1 FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
                  LEFT JOIN dbo.positions parent ON parent.id=p.parent_id
                  LEFT JOIN dbo.systems parent_system ON parent_system.id=parent.system_id
                  WHERE s.contract_id=@id AND p.parent_id IS NOT NULL
                    AND (parent_system.id IS NULL OR parent_system.contract_id<>@id))
              THEN 0 ELSE 1 END);
            """, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        cmd.Parameters.Add("@limit", SqlDbType.Int).Value = ScopedPreviewLimit;
        using var cancel = SqlReadCancellation.Register(cmd, token);
        if (SqlReadCancellation.Scalar(cmd, token) is not true)
            throw new SqlWriteDependencyException("КП слишком велико для сравнения, свёрнуто в м² или ссылается на другой документ.");
    }
}
