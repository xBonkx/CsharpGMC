using System.Globalization;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Detached preparation only. The owned identity command rechecks these
// exact native inputs and owns both columns in its write and inverse.
internal sealed class ScopedExcelQuantityBatchEvidence
{
    internal const int MaxSelected = 32;

    // A genuinely new root in an existing section has no target to mutate.
    // SafeForBulk rules out possible renames; do not make an added row writable.
    internal static bool IsReferenceOnlyNewRoot(ExcelExistingDifference difference) => difference is
        { Kind: ExcelExistingChangeKind.Added, Existing: null, SafeToApply: true, SafeForBulk: true,
            CanConfirmLegacySource: false, Action: ExcelExistingAction.Skip,
            Source: { Ordinal: > 0, StableId: null, ParentOrdinal: null, ParentName: "" } };

    internal static ExcelExistingDifference ForScopedPreview(ExcelExistingDifference difference) =>
        IsReferenceOnlyNewRoot(difference) ? new()
        {
            Kind = difference.Kind, Source = difference.Source, Existing = null,
            Explanation = "Новая строка из Excel, только для сравнения. В КП не добавится."
        } : difference;

    // Omitted and independently unmatched rows remain read-only. Real
    // conflicts still block the write; only exact quantity changes may be selected.
    internal static bool SupportsDifference(ExcelExistingDifference difference) =>
        IsReferenceOnlyNewRoot(difference) ||
        difference is {ExplicitlySkipped:true,Kind:ExcelExistingChangeKind.Ambiguous,Source:not null,Existing:null,
            Action:ExcelExistingAction.Skip,SafeToApply:false,SafeForBulk:false} ||
        difference is {ReviewedRetained:true,Kind:ExcelExistingChangeKind.Unchanged or ExcelExistingChangeKind.Conflict,
            Source:not null,Existing:not null,Action:ExcelExistingAction.Skip,SafeToApply:false,SafeForBulk:false} ||
        difference.Kind is ExcelExistingChangeKind.Changed or ExcelExistingChangeKind.Unchanged ||
        difference is { Existing: not null, SafeToApply: false, SafeForBulk: false,
            CanConfirmLegacySource: false, Action: ExcelExistingAction.Skip } &&
        (difference is { Kind: ExcelExistingChangeKind.DeletedInSource, Source: null } ||
         difference is { Kind: ExcelExistingChangeKind.Conflict, Source: not null, ReferenceOnlyPriceNoteDifference: true });

    internal sealed record Edit(int SourceOrdinal, ExcelExistingDbRow Existing,
        SqlEstimateIdentityOriginal.Row NativeOriginal, SqlWriteValue NextQuantity, SqlWriteValue NextProvenance)
    {
        internal IReadOnlyList<SqlWriteChange> Changes =>
        [
            new(new(SqlWriteEntity.Position, Existing.Id, "qty"), NativeOriginal.Quantity, NextQuantity),
            new(new(SqlWriteEntity.Position, Existing.Id, "extra_json"), NativeOriginal.Extra, NextProvenance)
        ];
    }

    internal string Nonce { get; }
    internal SqlSectionIdentity Owner { get; }
    internal SqlWriteFeedCursor Cursor { get; }
    internal string FileFingerprint { get; }
    internal string PlanId { get; }
    internal IReadOnlyList<Edit> Edits { get; }
    internal ExcelExistingUpdatePlan.ReviewedQuantityFamily? ReviewedScope { get; }
    internal IReadOnlyList<SqlExcelAppendCommand.KeptRow> ReviewedFamily=>ReviewedScope?.Mapped??Array.Empty<SqlExcelAppendCommand.KeptRow>();
    internal IReadOnlyList<ExcelExistingDbRow> ReviewedOmittedChildren=>ReviewedScope?.OmittedChildren??Array.Empty<ExcelExistingDbRow>();
    internal IReadOnlyList<ExcelExistingDbRow> ReviewedNativeFamily=>ReviewedScope?.NativeRows??Array.Empty<ExcelExistingDbRow>();
    internal string? ReviewedFamilyDigest { get; }

    private ScopedExcelQuantityBatchEvidence(string nonce, SqlSectionIdentity owner, SqlWriteFeedCursor cursor,
        string fileFingerprint, string planId, Edit[] edits,
        ExcelExistingUpdatePlan.ReviewedQuantityFamily? reviewedFamily=null,string? reviewedFamilyDigest=null)
    {
        Nonce = nonce;
        Owner = owner;
        Cursor = cursor;
        FileFingerprint = fileFingerprint;
        PlanId = planId;
        Edits = Array.AsReadOnly(edits);
        ReviewedScope=reviewedFamily;
        ReviewedFamilyDigest=reviewedFamilyDigest;
    }

    // Only the authoritative comparison Snapshot can seal the read-only
    // family preimage. Never manufacture a digest from display decimals.
    internal ScopedExcelQuantityBatchEvidence CaptureReviewedFamily(SqlConnection conn,SqlTransaction tx,CancellationToken token)
    {
        if(ReviewedScope is not {} family)return this;
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        if(ReviewedFamilyDigest is not null)throw new InvalidOperationException("Reviewed Excel family already captured.");
        SqlExcelAppendCommand.AttestReviewedQuantityFamily(conn,tx,Owner.ContractId,family,token);
        var digest=SqlEstimateIdentityCommand.ReadReviewedExcelFamilyDigest(conn,tx,Owner.ContractId,family,token);
        return new(Nonce,Owner,Cursor,FileFingerprint,PlanId,Edits.ToArray(),family,digest);
    }

    internal static ScopedExcelQuantityBatchEvidence Prepare(ExcelExistingUpdatePlan plan, string checkedFingerprint,
        SqlWriteFeedCursor cursor, SqlSectionIdentity expectedOwner, SqlEstimateIdentityOriginal native,
        IEnumerable<int> selectedOrdinals, CancellationToken token = default,
        SqlExcelAppendCommand.SectionSelection? appendSelection=null)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(plan);
        if (!SqlServerExcelExistingUpdate.SupportsScopedSpecificationPreview(expectedOwner) ||
            expectedOwner != native.Owner || expectedOwner.ProtocolEpoch != cursor.ProtocolEpoch || cursor.IsPartial ||
            plan.ContractId != expectedOwner.ContractId || !plan.HasScopedOrdinaryQuantitySource(expectedOwner) ||
            plan.Revision != SqlServerExcelExistingUpdate.ScopedSpecificationRevision(cursor) ||
            !string.Equals(plan.FileSha256, checkedFingerprint, StringComparison.OrdinalIgnoreCase))
            throw new SqlWriteDependencyException("Изменились версия Excel, исходный снимок или реквизиты КП.");

        var requested = selectedOrdinals.Take(MaxSelected + 1).ToArray();
        if (requested.Length is < 1 or > MaxSelected || requested.Any(i => i <= 0) ||
            requested.Distinct().Count() != requested.Length)
            throw new SqlWriteDependencyException("Выберите от 1 до 32 различных строк с изменением объёма.");
        var selected = requested.ToHashSet();
        // Only the exact selection already accepted by the shared append matcher
        // can account for unmatched family/section rows. It is not a quantity-only
        // exception and never authorizes selecting those rows as quantity targets.
        var reviewProof=plan.ReviewedNoWriteProof(expectedOwner);
        var reviewedFamily=appendSelection is null && plan.HasReviewedFamily ? plan.ReviewedQuantityOnlyFamily(expectedOwner):null;
        if((plan.HasUnreviewedRequiredFamilyParents || plan.HasReviewedFamily && reviewedFamily is null) && appendSelection is null)
            throw new SqlWriteDependencyException("Рассмотренная семья требует полного пакета добавлений с проверкой всех её исходных строк.");
        if(reviewedFamily is {} family)
        {
            if(family.Mapped.Any(kept=>selected.Contains(kept.Source.Ordinal)))
                throw new SqlWriteDependencyException("Reviewed Excel family is read-only.");
            // Guard every physical member, including native-only omitted children.
            // The latter have no Excel ordinal and cannot be selected as a write.
            foreach(var kept in family.NativeRows)
            {
                token.ThrowIfCancellationRequested();
                if(!native.Rows.TryGetValue(kept.Id,out var keptNative) ||
                    !NativeMatches(keptNative,kept,retainedFamilyFormula:true))
                    throw new SqlWriteDependencyException("Reviewed Excel family original changed; compare again.");
            }
        }
        Dictionary<int,ExcelExistingSourceRow>? appended=null;
        Dictionary<int,SqlExcelAppendCommand.KeptRow>? preservedRows=null;
        if(appendSelection is not null)
        {
            if(appendSelection.ReviewProof!=reviewProof || appendSelection.ChangedOrdinals is not {Length:>0} changed ||
                !selected.SetEquals(changed) || appendSelection.Appended is not {Count:>0} additions ||
                additions.Count!=appendSelection.Added.PositionCount || additions.Select(row=>row.Ordinal).Distinct().Count()!=additions.Count)
                throw new SqlWriteDependencyException("Не подтверждён общий состав изменений и добавлений Excel.");
            appended=additions.ToDictionary(row=>row.Ordinal);
            preservedRows=appendSelection.Kept.Where(row=>row.PreserveParentQuantity || row.RetainsOrdinaryValues).ToDictionary(row=>row.Source.Ordinal);
        }
        var edits = new List<Edit>(selected.Count);
        foreach (var difference in plan.Differences)
        {
            token.ThrowIfCancellationRequested();
            if(difference.Source is { } added && appended is not null && appended.Remove(added.Ordinal,out var expectedAppend))
            {
                if(added!=expectedAppend || selected.Contains(added.Ordinal) || difference is not
                    {Existing:null,Action:ExcelExistingAction.Skip,Source:{StableId:null},Kind:ExcelExistingChangeKind.Added or ExcelExistingChangeKind.Conflict})
                    throw new SqlWriteDependencyException("Изменился исходный состав добавляемых строк Excel.");
                if(difference.ReviewedNewChild && (!plan.IsReviewedChildAppend(expectedOwner,difference) ||
                    plan.Differences.SingleOrDefault(row=>row.Source?.Ordinal==added.ParentOrdinal) is not
                        {ReviewedRetained:true,Existing:{} parent} parentDifference ||
                    !plan.IsReviewedMapping(expectedOwner,parentDifference) ||
                    appendSelection?.ParentTargets.Any(target=>target.Id==parent.Id)!=true))
                    throw new SqlWriteDependencyException("Не подтверждён выбранный родитель новой комплектующей Excel.");
                continue;
            }
            if(difference.Source is { } retained && preservedRows is not null && preservedRows.Remove(retained.Ordinal,out var kept))
            {
                // These exact rows belong to the immutable kept graph, NEVER
                // the qty writer, even when the legacy matcher offers a change.
                bool exactOrdinary=kept.RetainsOrdinaryValues && !difference.ReviewedRetained &&
                    ExcelExistingUpdatePlan.IsExactOrdinaryPreservedSource(difference);
                bool proved=kept.RetainsOrdinaryValues ?
                    (difference.ReviewedRetained ?
                        reviewProof is not null && plan.IsReviewedMapping(expectedOwner,difference) && SupportsDifference(difference) : exactOrdinary) &&
                    native.Rows.TryGetValue(kept.Existing.Id,out var keptNative) && NativeMatches(keptNative,kept.Existing,
                        retainedFamilyFormula:exactOrdinary && kept.Existing.Formulas is not ("" or "{}") ||
                            difference.ReviewedRetained && (kept.Existing.ParentId is not null || kept.Existing.HasChildren ||
                            appendSelection?.ParentTargets.Any(parent=>parent.Id==kept.Existing.Id)==true)) :
                    kept.PreserveParentQuantity && kept.Existing.Quantity!=retained.Quantity &&
                    appendSelection?.ParentTargets.Any(parent=>parent.Id==kept.Existing.Id)==true;
                if(kept.Source!=retained || kept.Existing!=difference.Existing || selected.Contains(retained.Ordinal) ||
                    difference.Action!=ExcelExistingAction.Skip || !proved)
                    throw new SqlWriteDependencyException("Изменился исходный объём сохраняемой позиции Excel.");
                continue;
            }
            if (!SupportsDifference(difference) || (difference.ExplicitlySkipped || difference.ReviewedRetained) && reviewProof is null ||
                appendSelection is not null && (difference.ReviewedRetained || ExcelExistingUpdatePlan.IsExactOrdinaryPreservedSource(difference)))
                throw new SqlWriteDependencyException("Запись недоступна: в Excel есть спорные или связанные строки.");
            if (difference.Source is not { } source || !selected.Remove(source.Ordinal)) continue;
            // A shifted sibling may own qty + extra_json and a separate typed order
            // change. The existing parent receiving children must remain untouched.
            if (difference is not { Kind: ExcelExistingChangeKind.Changed, SafeToApply: true, SafeForBulk: true,
                    CanConfirmLegacySource: false, Existing: { IsImported: true, HasChildren: false,
                        HasDependencies: false, HasSignedAct: false, AreaMember: false, ParentId: null } old } ||
                appendSelection?.ParentTargets.Any(parent=>parent.Id==old.Id)==true ||
                source.ParentOrdinal is not null || source.ParentName.Length != 0 || old.ParentName.Length != 0 ||
                (source.StableId is not null && source.StableId != old.Id) ||
                source.SectionPath != old.SectionPath || source.Unit != old.Unit ||
                (source.Name != ExcelSourceIdentity.MatchName(old.ExtraJson, old.Name) &&
                    (!difference.ReviewedRename || !plan.IsReviewedMapping(expectedOwner,difference))) ||
                !native.Rows.TryGetValue(old.Id, out var raw) || !NativeMatches(raw, old))
                throw new SqlWriteDependencyException("Исходная строка не подтверждена: зависимость, ручная правка или иной состав.");
            bool retainsManual=difference.ReviewedRename && !ExcelExistingUpdatePlan.HasUnchangedImportQuantity(old);
            var next=retainsManual ? raw.Quantity : SqlWriteValue.From((double)source.Quantity);
            var extra=SqlWriteValue.From(retainsManual
                ? ExcelSourceIdentity.Renamed(old.ExtraJson,source.Name)
                : ExcelSourceIdentity.Applied(old.ExtraJson,source.Name,source.Quantity));
            if (source.Quantity is < 0 or > NumberText.MaxNumber ||
                !retainsManual && Convert.ToDecimal(next.Value,CultureInfo.InvariantCulture)!=source.Quantity ||
                raw.Quantity.Equals(next) && (!difference.ReviewedRename || raw.Extra.Equals(extra)))
                throw new SqlWriteDependencyException("Новое количество или метка Excel не подтверждены.");

            edits.Add(new(source.Ordinal,old,raw,next,extra));
        }
        token.ThrowIfCancellationRequested();
        if (selected.Count != 0 || appended is {Count:>0} || preservedRows is {Count:>0} || edits.Count != requested.Length ||
            edits.Select(edit => edit.Existing.Id).Distinct().Count() != edits.Count ||
            reviewedFamily is {} guarded && edits.Any(edit=>guarded.NativeRows.Any(row=>row.Id==edit.Existing.Id)))
            throw new SqlWriteDependencyException("Выбор не соответствует уникальным позициям текущего КП.");
        return new(native.Nonce, expectedOwner, cursor, plan.FileSha256, plan.PlanId,
            edits.OrderBy(edit => edit.Existing.Id).ToArray(),reviewedFamily);
    }

    internal ScopedExcelQuantityBatchEvidence SelectOrdinals(IReadOnlyCollection<int> ordinals)
    {
        if (ordinals.Count is < 1 or > MaxSelected)
            throw new SqlWriteDependencyException("Выберите от 1 до 32 проверенных строк.");
        var ids = ordinals.ToHashSet();
        if (ids.Count != ordinals.Count)
            throw new SqlWriteDependencyException("Строки спецификации повторяются.");
        var selected = Edits.Where(edit => ids.Remove(edit.SourceOrdinal)).ToArray();
        if (ids.Count != 0 || selected.Length != ordinals.Count)
            throw new SqlWriteDependencyException("Часть выбранных строк отсутствует в проверенном сравнении.");
        return new(Nonce, Owner, Cursor, FileFingerprint, PlanId, selected,ReviewedScope,ReviewedFamilyDigest);
    }

    private static bool NativeMatches(SqlEstimateIdentityOriginal.Row raw, ExcelExistingDbRow old,bool retainedFamilyFormula=false)
    {
        if (raw.System != old.SystemId || raw.Parent != old.ParentId || raw.StageSource is not null ||
            raw.SourceOwner is not null || raw.Outside != false || raw.Manual.Value is not null ||
            !raw.Name.MatchesNative(old.Name) || !raw.Unit.MatchesNative(old.Unit) ||
            !raw.Extra.MatchesNative(old.ExtraJson) ||
            (retainedFamilyFormula ? !ExcelExistingUpdatePlan.RetainedFamilyFormula(old) : raw.Formulas.Value is not (null or "" or "{}")) ||
            !string.Equals(raw.Formulas.Value as string ?? "", old.Formulas, StringComparison.Ordinal) ||
            raw.Quantity.Value is not double quantity || !double.IsFinite(quantity) ||
            old.Quantity is < 0 or > NumberText.MaxNumber ||
            BitConverter.DoubleToInt64Bits(quantity) != BitConverter.DoubleToInt64Bits((double)old.Quantity))
            return false;
        // Already-confirmed import provenance only. Do not repair malformed or
        // repeated keys by passing them through JSON serialization.
        try
        {
            using var doc = JsonDocument.Parse(old.ExtraJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || ExcelSourceIdentity.FirstName(old.ExtraJson) is null)
                return false;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return doc.RootElement.EnumerateObject().All(property => names.Add(property.Name));
        }
        catch (JsonException) { return false; }
    }
}
