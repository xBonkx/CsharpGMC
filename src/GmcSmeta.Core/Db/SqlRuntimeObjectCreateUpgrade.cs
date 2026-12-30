using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>One named opt-in manifest extension for an already installed local test runtime.</summary>
internal static class SqlRuntimeObjectCreateUpgrade
{
    internal static bool Enable(SqlConnection conn, SqlTransaction tx, SqlRuntimeInstallTarget target,
        string deployment, Guid epoch) =>
        EnableKind(conn, tx, target, deployment, epoch, SqlServerWorkspace.SqlObjectCreateCommand.FixtureKind, null);

    internal static bool EnableDocumentAction(SqlConnection conn, SqlTransaction tx, SqlRuntimeInstallTarget target,
        string deployment, Guid epoch, bool kpApplication) =>
        EnableKind(conn, tx, target, deployment, epoch,
            kpApplication ? SqlServerWorkspace.SqlKpApplicationCommand.FixtureKind : SqlEmptyDopCreateCommand.FixtureKind,
            kpApplication
                ? (c, t) => SqlServerWorkspace.SqlKpApplicationCommand.ReviewedIndexes(c, t, default)
                : (c, t) => SqlExcelCreateCommand.ReviewedLegalShape(c, t, default, ds: true));

    internal static bool EnableSystemCopy(SqlConnection conn, SqlTransaction tx, SqlRuntimeInstallTarget target,
        string deployment, Guid epoch) =>
        EnableKind(conn, tx, target, deployment, epoch, SqlSystemCopyCommand.FixtureKind, ReviewedSystemShape);

    internal static bool EnableKpCopy(SqlConnection conn, SqlTransaction tx, SqlRuntimeInstallTarget target,
        string deployment, Guid epoch, out bool undoSchemaEligible)
    {
        bool eligible = false;
        var added = EnableKind(conn, tx, target, deployment, epoch, SqlKpCopyCommand.FixtureKind,
            (c, t) =>
            {
                if (!HasExactGeneratedIdentitySlot(c, t))
                    throw new InvalidOperationException("Не подтверждён защищённый журнал копирования КП; манифест не изменён.");
                SqlKpCopyCommand.RequireActivationPrerequisites(c, t);
                // A missing destructive-route prerequisite must not prohibit
                // a safe creation. Report it separately, using the same full
                // schema proof as the native own-Undo route.
                eligible = SqlKpCopyUndoSql.IsAdministrativeSchemaEligible(c, t);
                return true;
            });
        undoSchemaEligible = eligible;
        return added;
    }

    internal static bool EnableRateTransfer(SqlConnection conn, SqlTransaction tx, SqlRuntimeInstallTarget target,
        string deployment, Guid epoch) =>
        EnableKind(conn, tx, target, deployment, epoch, SqlServerRateTransfer.OwnedCommand.FixtureKind,
            (c, t) =>
            {
                // One opt-in covers work, sale and purchase; prove the full purchase
                // range superset and the receipt slot used by supplier changes.
                // Never install/repair an index or enable a disabled adapter here.
                SqlServerRateTransfer.RequireOwnedRateIndexedRanges(c, t, default, purchase: true);
                if (!HasExactGeneratedIdentitySlot(c, t))
                    throw new InvalidOperationException("Не подтверждён защищённый слот квитанций закупок; манифест не изменён.");
                return true;
            });

    internal static bool EnableAreaBySystem(SqlConnection conn, SqlTransaction tx, SqlRuntimeInstallTarget target,
        string deployment, Guid epoch) =>
        EnableKind(conn, tx, target, deployment, epoch, SqlAreaBySystemCommand.FixtureKind,
            (c, t) =>
            {
                // The shared adapter needs its base native references and
                // journal. Whole-section creation retains its stricter
                // SupportsWholeCreation check in the native variant itself;
                // failure there must not disable safe by-system grouping.
                if (!HasExactGeneratedIdentitySlot(c, t))
                    throw new InvalidOperationException("Не подтверждён защищённый журнал свёртки м²; манифест не изменён.");
                SqlAreaBySystemCommand.Original.RequireReferencePrerequisites(c, t, default);
                return true;
            });

    internal static bool IsReviewedKpTrashKind(string kind) => kind is SqlServerWorkspace.SqlEmptyKpTrashCommand.FixtureKind
        or SqlServerWorkspace.SqlEmptyKpTrashCommand.PopulatedFixtureKind
        or SqlServerWorkspace.SqlEmptyKpTrashCommand.ProcurementFixtureKind
        or SqlServerWorkspace.SqlEmptyKpTrashCommand.LegacyAreaFixtureKind;

    internal static bool UsesStandaloneTrashInverse(string kind)=>IsReviewedKpTrashKind(kind) ||
        kind==SqlServerWorkspace.SqlEmptyObjectTrashCommand.FixtureKind;

    internal static void RequireStandaloneMovePrerequisites(SqlConnection conn,SqlTransaction tx,string kind)
    {
        if(kind==SqlServerWorkspace.SqlEmptyObjectTrashCommand.FixtureKind) SqlEmptyFolderTrashRanges.Require(conn,tx,default);
        else RequireKpTrashNativePrerequisites(conn,tx,kind);
    }

    // Activation and metadata-only status use the same reviewed native shape.
    internal static void RequireKpTrashNativePrerequisites(SqlConnection conn, SqlTransaction tx, string kind)
    {
        switch (kind)
        {
            case SqlServerWorkspace.SqlEmptyKpTrashCommand.LegacyAreaFixtureKind:
                SqlServerWorkspace.SqlEmptyKpTrashCommand.RequireLegacyAreaActivationPrerequisites(conn, tx);
                break;
            case SqlServerWorkspace.SqlEmptyKpTrashCommand.ProcurementFixtureKind:
                SqlServerWorkspace.SqlEmptyKpTrashCommand.RequireProcurementActivationPrerequisites(conn, tx);
                break;
            case SqlServerWorkspace.SqlEmptyKpTrashCommand.PopulatedFixtureKind:
                SqlServerWorkspace.SqlEmptyKpTrashCommand.RequirePopulatedActivationPrerequisites(conn, tx);
                break;
            case SqlServerWorkspace.SqlEmptyKpTrashCommand.FixtureKind:
                SqlServerWorkspace.SqlEmptyKpTrashCommand.RequireActivationPrerequisites(conn, tx);
                break;
            default: throw new ArgumentException("Expected a reviewed KP trash kind.", nameof(kind));
        }
    }

    internal static bool EnableKpTrash(SqlConnection conn, SqlTransaction tx, SqlRuntimeInstallTarget target,
        string deployment, Guid epoch, string kind)
    {
        if (!UsesStandaloneTrashInverse(kind))
            throw new ArgumentException("Expected a reviewed KP trash kind.", nameof(kind));
        return EnableKind(conn, tx, target, deployment, epoch, kind, (c, t) =>
            {
                // Never activate a move to trash without its typed and already
                // enabled inverse. The same protected receipt slot is required
                // on both sides; no implicit enable or index preparation.
                if (!HasExactGeneratedIdentitySlot(c, t))
                    throw new InvalidOperationException("Не подтверждён защищённый ID корзины; манифест не изменён.");
                using var restore = new SqlCommand { Connection = c, Transaction = t, CommandTimeout = 5 };
                SqlRuntimeOptionalAdapterStatus.BindTrashRestoreProbe(restore);
                if (!SqlWriteProtocolAdmission.IsFixture32Kind(SqlStandaloneTrashRestoreCommand.FixtureKind) ||
                    !Equals(restore.ExecuteScalar(),1))
                    throw new InvalidOperationException("Нет точного допуска восстановления из корзины; манифест не изменён.");
                RequireStandaloneMovePrerequisites(c,t,kind);
                return true;
            });
    }

    internal static bool IsReviewedEmptyDopTrashKind(string kind) => kind is SqlServerTrash.SqlEmptyDopTrashCommand.FixtureKind
        or SqlServerTrash.SqlEmptyDopTrashRestoreCommand.FixtureKind;

    internal static void RequireEmptyDopTrashNativePrerequisites(SqlConnection conn, SqlTransaction tx)
    {
        // Both lifecycle directions read exactly the same incoming keys,
        // original legal family and folder membership. Never prepare or relax
        // these ranges implicitly when enabling the optional adapter pair.
        SqlServerWorkspace.SqlEmptyKpTrashCommand.RequireActivationPrerequisites(conn, tx);
        SqlServerWorkspace.SqlEmptyKpTrashCommand.RequireRestorableNativeColumns(conn, tx, includeTree: false);
        if (!SqlExcelCreateCommand.ReviewedLegalShape(conn, tx, default, ds: true) || !SqlEmptyKpFolderIndex.Ready(conn, tx))
            throw new SqlWriteDependencyException("Empty DS lifecycle legal and folder ranges are not verified.");
    }

    internal static bool EnableEmptyDopTrash(SqlConnection conn, SqlTransaction tx, SqlRuntimeInstallTarget target,
        string deployment, Guid epoch) =>
        EnableKind(conn, tx, target, deployment, epoch, SqlServerTrash.SqlEmptyDopTrashCommand.FixtureKind,
            (c,t) =>
            {
                if (!HasExactGeneratedIdentitySlot(c, t) ||
                    !SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(SqlServerTrash.SqlEmptyDopTrashCommand.FixtureKind) ||
                    !SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(SqlServerTrash.SqlEmptyDopTrashRestoreCommand.FixtureKind))
                    return false;
                RequireEmptyDopTrashNativePrerequisites(c, t);
                return true;
            }, pairedKind: SqlServerTrash.SqlEmptyDopTrashRestoreCommand.FixtureKind);

    internal static bool EnablePositionToSection(SqlConnection conn, SqlTransaction tx, SqlRuntimeInstallTarget target,
        string deployment, Guid epoch) =>
        EnableKind(conn, tx, target, deployment, epoch, SqlPositionToSectionCommand.FixtureKind, ReviewedSystemShape);

    private static bool ReviewedSystemShape(SqlConnection c, SqlTransaction t) =>
        HasExactGeneratedIdentitySlot(c, t) && SqlKpCopyUndoSql.IsSystemSchemaEligible(c, t, default);

    internal static bool EnableCompanyCreate(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch) =>
        EnableKind(conn,tx,target,deployment,epoch,SqlCompanyCreateCommand.FixtureKind,SqlCompanyCreateCommand.ReviewedShape,
            (c,t)=>{ _=SqlCompanyCreateCommand.EnsureRequiredRanges(c,t); },prepareWhenEnabled:true);

    // The independently prepared range, generated slot and native unique name
    // key must already be exact. Activation never installs a missing range.
    internal static bool EnableSupplierDirectoryCreate(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch)=>
        EnableKind(conn,tx,target,deployment,epoch,SqlSupplierDirectoryCreateCommand.FixtureKind,
            SqlSupplierDirectoryCreateCommand.ReviewedShape);

    // Independent optional directory insertions. No implicit person-active
    // enable, no permission grant, schema change or initial data mutation.
    internal static bool EnablePersonCreate(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch)=>
        EnableKind(conn,tx,target,deployment,epoch,SqlPersonCreateCommand.FixtureKind,
            (c,t)=>SqlServerPeopleAccess.ReviewedPersonCreateShape(c,t));

    internal static bool EnableCarCreate(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch)=>
        EnableKind(conn,tx,target,deployment,epoch,SqlCarCreateCommand.FixtureKind,
            SqlServerPeopleAccess.ReviewedCarCreateShape);

    // Rank movement is independently admitted for each physical directory.
    // Neither generated identities nor INSERT/DELETE grants are needed.
    internal static bool EnablePersonReorder(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch)=>EnableKind(conn,tx,target,deployment,epoch,SqlDirectoryReorderCommand.PersonFixtureKind,
            (c,t)=>SqlServerPeopleAccess.ReviewedDirectoryReorderShape(c,t,person:true));

    internal static bool EnableCarReorder(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch)=>EnableKind(conn,tx,target,deployment,epoch,SqlDirectoryReorderCommand.FixtureKind,
            (c,t)=>SqlServerPeopleAccess.ReviewedDirectoryReorderShape(c,t,person:false));

    // Explicit deletion permission and closed native reference shape only.
    // No implicit active/create/reorder registration or permission grants.
    internal static bool EnablePersonDelete(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch)=>EnableKind(conn,tx,target,deployment,epoch,SqlPersonDeleteCommand.FixtureKind,
            SqlServerPeopleAccess.ReviewedPersonDeleteShape);

    internal static bool EnableCarDelete(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch)=>EnableKind(conn,tx,target,deployment,epoch,SqlCarDeleteCommand.FixtureKind,
            SqlServerPeopleAccess.ReviewedCarDeleteShape);

    internal static bool EnableCompanyDelete(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch) =>
        EnableKind(conn,tx,target,deployment,epoch,SqlCompanyDeleteCommand.FixtureKind,SqlCompanyDeleteCommand.ReviewedShape,
            (c,t)=>{ _=SqlCompanyDeleteCommand.EnsureRequiredRanges(c,t); },prepareWhenEnabled:true);

    internal static bool EnableCompanyMetadata(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch) =>
        EnableKind(conn,tx,target,deployment,epoch,SqlCompanyMetadataCommand.FixtureKind,SqlCompanyMetadataCommand.ReviewedShape,
            (c,t)=>{ _=SqlCompanyMetadataCommand.EnsureRequiredRanges(c,t); },prepareWhenEnabled:true);

    internal static bool EnableCompanyContact(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch) =>
        EnableKind(conn,tx,target,deployment,epoch,SqlCompanyContactCommand.FixtureKind,SqlCompanyContactCommand.ReviewedShape);

    internal static bool EnableCatalogUnusedMerge(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch)
    {
        // Merge lives in the existing rename form. Reuse its exact idle
        // administrative preparation instead of a second range installer.
        var rename=EnableCatalogRename(conn,tx,target,deployment,epoch);
        return EnableKind(conn,tx,target,deployment,epoch,SqlCatalogUnusedMergeCommand.FixtureKind,
            SqlCatalogUnusedMergeCommand.ReviewedShape)||rename;
    }

    internal static bool EnableCatalogHistoryMerge(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch)
    {
        var empty=EnableCatalogUnusedMerge(conn,tx,target,deployment,epoch);
        return EnableKind(conn,tx,target,deployment,epoch,SqlCatalogUnusedMergeCommand.HistoryKind,
            SqlCatalogUnusedMergeCommand.ReviewedHistoryMode)||empty;
    }

    internal static bool EnableCatalogLeafMerge(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch)
    {
        var empty=EnableCatalogUnusedMerge(conn,tx,target,deployment,epoch);
        return EnableKind(conn,tx,target,deployment,epoch,SqlCatalogLeafMergeCommand.FixtureKind,
            SqlCatalogLeafMergeCommand.ReviewedShape)||empty;
    }

    internal static bool EnableCatalogDelete(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch)
    {
        var rename=EnableCatalogRename(conn,tx,target,deployment,epoch);
        return EnableKind(conn,tx,target,deployment,epoch,SqlCatalogDeleteCommand.FixtureKind,
            SqlCatalogDeleteCommand.ReviewedShape)||rename;
    }

    internal static bool EnableCatalogRename(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch) =>
        EnableKind(conn,tx,target,deployment,epoch,SqlCatalogRenameCommand.FixtureKind,
            SqlCatalogRenameCommand.ReviewedShape,(c,t)=>{ _=SqlCatalogRenameCommand.EnsureRequiredRanges(c,t); },
            prepareWhenEnabled:true);

    internal static bool EnablePersonActive(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch) =>
        EnableKind(conn,tx,target,deployment,epoch,SqlCarActiveCommand.PersonFixtureKind,
            SqlServerPeopleAccess.ReviewedPersonActiveShape);

    // Explicit, independent extension: no default install, no implicit index
    // repair and no business row. The separately prepared owner range and
    // protected generated identity slot must already be exact.
    internal static bool EnableAccessListIssue(SqlConnection conn, SqlTransaction tx, SqlRuntimeInstallTarget target,
        string deployment, Guid epoch) =>
        EnableKind(conn, tx, target, deployment, epoch, SqlAccessListIssueCommand.FixtureKind,
            (c,t) => HasExactGeneratedIdentitySlot(c,t) && SqlServerPeopleAccess.ReviewedAccessListIssueReadyShape(c,t));

    internal static bool EnableShipmentDraftRemoval(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch)=>
        EnableKind(conn,tx,target,deployment,epoch,SqlServerShipments.OwnedShipmentRemoveRows.FixtureKind,
            (c,t)=>
            {
                return SqlShipmentDraftRemovalRanges.RequiredAdaptersEnabled(c,t) &&
                    SqlShipmentDraftRemovalRanges.ReviewedShape(c,t);
            },
            (c,t)=>{ _=SqlShipmentDraftRemovalRanges.Ensure(c,t); });

    internal static bool EnableShipmentDraftAddition(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch)=>
        EnableKind(conn,tx,target,deployment,epoch,SqlServerShipments.OwnedShipmentAddRows.FixtureKind,
            (c,t)=>HasExactGeneratedIdentitySlot(c,t) && SqlShipmentDraftAdditionRanges.RequiredAdaptersEnabled(c,t) &&
                SqlShipmentDraftAdditionRanges.ReviewedShape(c,t),
            (c,t)=>{ _=SqlShipmentDraftAdditionRanges.Ensure(c,t); });

    internal static bool EnableShipmentDraftQuantity(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch)=>EnableKind(conn,tx,target,deployment,epoch,SqlServerShipments.OwnedShipmentDraftQuantity.FixtureKind,
            (c,t)=>SqlShipmentDraftQuantityRanges.RequiredAdaptersEnabled(c,t) && SqlShipmentDraftQuantityRanges.ReviewedShape(c,t));

    // Existing atomic opt-in of two exact rows. No index creation, default
    // installation or individual Fix/Unfix enable operation.
    internal static bool EnableShipmentFixPair(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch)=>EnableKind(conn,tx,target,deployment,epoch,SqlShipmentFixAdmission.FixKind,
            SqlShipmentFixAdmission.ReviewedNativeShape,pairedKind:SqlShipmentFixAdmission.UnfixKind);

    internal static bool EnableFirstReceipt(SqlConnection conn, SqlTransaction tx, SqlRuntimeInstallTarget target,
        string deployment, Guid epoch) =>
        EnableKind(conn, tx, target, deployment, epoch, SqlServerProcurement.OwnedFirstReceipt.FixtureKind,
            (c, t) => HasExactGeneratedIdentitySlot(c, t) &&
                SqlServerProcurement.OwnedFirstReceipt.ReviewedShape(c, t),
            (c, t) =>
            {
                EnsureFirstReceiptIndex(c, t, movements: true);
                EnsureFirstReceiptIndex(c, t, movements: false);
            });

    internal static bool EnableNextReceipt(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch)=>
        EnableKind(conn,tx,target,deployment,epoch,SqlServerProcurement.OwnedFirstReceipt.NextFixtureKind,
            (c,t)=>HasExactGeneratedIdentitySlot(c,t) && SqlServerProcurement.OwnedFirstReceipt.ReviewedNextPrerequisites(c,t));

    internal static bool EnableThirdReceipt(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch)=>
        EnableKind(conn,tx,target,deployment,epoch,SqlServerProcurement.OwnedFirstReceipt.ThirdFixtureKind,
            (c,t)=>HasExactGeneratedIdentitySlot(c,t) && SqlServerProcurement.OwnedFirstReceipt.ReviewedThirdPrerequisites(c,t));

    // Independent historical issue/return admission. Reuse reviewed native ranges;
    // no implicit first/next adapter dependency, index DDL or new permissions.
    internal static bool EnableObjectReturn(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch)=>
        EnableKind(conn,tx,target,deployment,epoch,SqlServerProcurement.OwnedFirstReceipt.ObjectReturnFixtureKind,
            (c,t)=>HasExactGeneratedIdentitySlot(c,t)&&SqlServerProcurement.OwnedFirstReceipt.ReviewedObjectReturnShape(c,t));

    internal static bool EnableLetterDraftCreation(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch)=>
        EnableKind(conn,tx,target,deployment,epoch,SqlServerLetters.DraftCreateCommand.FixtureKind,
            (c,t)=>HasExactGeneratedIdentitySlot(c,t) &&
                HasExactInstallation(c,t,deployment,epoch,SqlRuntimeSecurity.GuidContractVersion) &&
                SqlServerLetters.ReviewedDraftCreatePrerequisites(c,t),
            SqlServerLetters.PrepareDraftCreateLegalRange);

    internal static bool EnableLetterFileAppend(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch)=>
        EnableKind(conn,tx,target,deployment,epoch,SqlServerLetters.DraftCommand.FileAppendFixtureKind,
            (c,t)=>HasExactGeneratedIdentitySlot(c,t)&&
                HasExactInstallation(c,t,deployment,epoch,SqlRuntimeSecurity.GuidContractVersion)&&
                SqlServerLetters.ReviewedDraftFileAppendPrerequisites(c,t));

    // Explicit, independent extension for a clean, empty destination. No
    // implicit preparation or office/default activation: retain every native
    // membership and archive/history prerequisite of the existing typed writer.
    internal static bool EnableOwnedLegalTransfer(SqlConnection conn, SqlTransaction tx, SqlRuntimeInstallTarget target,
        string deployment, Guid epoch) =>
        EnableKind(conn, tx, target, deployment, epoch, SqlServerWorkspace.SqlOwnedLegalTransfer.FixtureKind,
            (c,t) => SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(SqlServerWorkspace.SqlOwnedLegalTransfer.FixtureKind) &&
                HasExactGeneratedIdentitySlot(c,t) && SqlServerWorkspace.ReviewedOwnedLegalTransferShape(c,t));

    // Explicit metadata-only opt-in for the same legal DATE and its own inverse.
    // No implicit index preparation, generated-ID grant or default installer row.
    internal static bool EnableAgreementDate(SqlConnection conn, SqlTransaction tx, SqlRuntimeInstallTarget target,
        string deployment, Guid epoch) =>
        EnableKind(conn, tx, target, deployment, epoch, SqlServerWorkspace.SqlAgreementDateCommand.FixtureKind,
            (c,t) => SqlWriteProtocolAdmission.IsFixture32Kind(SqlServerWorkspace.SqlAgreementDateCommand.FixtureKind) &&
                SqlServerWorkspace.SqlAgreementDateCommand.ReviewedDateShape(c,t,default));

    private static bool HasExactGeneratedIdentitySlot(SqlConnection conn, SqlTransaction tx)
    {
        using var slot = new SqlCommand("SELECT CASE WHEN (" +
            SqlWriteGeneratedIds.StandardGeneratedIdentitySlotPredicate + ") THEN 1 ELSE 0 END;", conn, tx);
        return Equals(slot.ExecuteScalar(), 1);
    }

    private static void EnsureFirstReceiptIndex(SqlConnection conn, SqlTransaction tx, bool movements)
    {
        using var probe = new SqlCommand(movements ? SqlServerProcurement.IndependentMovementIndexSql :
            SqlServerProcurement.FirstReceiptShipmentIndexSql, conn, tx);
        if (probe.ExecuteScalar() is string { Length: > 0 and <= 128 }) return;
        // The authorized setup already has a verified backup and an idle, exact deployment.
        // No repair of a named but incompatible index and no changes to business values.
        using var create = new SqlCommand(FirstReceiptPositionIndexDdl(movements), conn, tx) { CommandTimeout = 30 };
        create.ExecuteNonQuery();
    }

    internal static string FirstReceiptPositionIndexDdl(bool movements)
    {
        var table = movements ? "dbo.movements" : "dbo.shipment_lines";
        var index = movements ? "IX_gmc_receipt_movements_position" : "IX_gmc_receipt_shipment_lines_position";
        return $"""
            IF NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'{table}',N'U')
              AND name=N'position_id' AND user_type_id=system_type_id
              AND system_type_id=TYPE_ID(N'bigint') AND max_length=8 AND is_computed=0)
              OR EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'{table}',N'U') AND name=N'{index}')
                THROW 51006,'Cannot prepare the exact first receipt position index',1;
            CREATE INDEX [{index}] ON {table}(position_id);
            """;
    }

    private static bool EnableKind(SqlConnection conn, SqlTransaction tx, SqlRuntimeInstallTarget target,
        string deployment, Guid epoch, string exactKind, Func<SqlConnection, SqlTransaction, bool>? reviewedShape,
        Action<SqlConnection, SqlTransaction>? prepareMissing = null,bool prepareWhenEnabled=false,
        string? pairedKind = null)
    {
        RequireUpgrade(conn, tx, target, deployment, epoch);
        using var cmd = new SqlCommand("""
            SELECT protocol_version,enabled FROM dbo.gmc_write_adapters WITH(UPDLOCK,HOLDLOCK)
            WHERE DATALENGTH(kind)=DATALENGTH(@kind) AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@kind);
            """, conn, tx);
        var kind = cmd.Parameters.Add("@kind", SqlDbType.NVarChar, 64);
        bool ReadExactPresence(string name)
        {
            kind.Value = name;
            using var reader = cmd.ExecuteReader();
            bool present = reader.Read();
            if (present && (reader.GetInt32(0) != 2 || !reader.GetBoolean(1) || reader.Read()))
                throw new InvalidOperationException("Adapter was disabled or has unexpected metadata; no implicit enable or repair.");
            return present;
        }
        var exists = ReadExactPresence(exactKind);
        if (pairedKind is not null)
            RequirePairedAdapterPresence(exists, ReadExactPresence(pairedKind));
        if (!exists || prepareWhenEnabled) prepareMissing?.Invoke(conn, tx);
        if (reviewedShape?.Invoke(conn, tx) == false)
            throw new InvalidOperationException("Не подтверждена нативная структура для этой операции; манифест не изменён.");
        if (exists)
        {
            if(prepareWhenEnabled) RequireExactInstallation(conn,tx,deployment,epoch);
            return false; // Already enabled: don't insert/enable another manifest row.
        }
        kind.Value = exactKind;
        cmd.CommandText = "INSERT dbo.gmc_write_adapters(kind,protocol_version,enabled) VALUES(@kind,2,1)";
        if (pairedKind is not null)
        {
            cmd.Parameters.Add("@pairedKind", SqlDbType.NVarChar, 64).Value = pairedKind;
            cmd.CommandText += ",(@pairedKind,2,1)";
        }
        // One statement and one exact row count; the manifest is never
        // validated or committed with just one lifecycle direction installed.
        if (SqlDmlCount.Execute(cmd) != (pairedKind is null ? 1 : 2))
            throw new InvalidOperationException("Unexpected number of new adapter rows.");
        RequireExactInstallation(conn, tx, deployment, epoch);
        return true;
    }

    internal static void RequirePairedAdapterPresence(bool primary, bool inverse)
    {
        if (primary != inverse)
            throw new InvalidOperationException("Incomplete lifecycle adapter pair; no implicit enable or repair.");
    }

    internal static bool PrepareLetterRanges(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch)
    {
        RequireUpgrade(conn,tx,target,deployment,epoch);
        var added=SqlLetterOwnerRanges.Ensure(conn,tx,requireNativeOwnerShape:true);
        RequireExactInstallation(conn,tx,deployment,epoch);
        return added;
    }

    internal static bool PrepareCatalogPurchase(SqlConnection conn, SqlTransaction tx, SqlRuntimeInstallTarget target,
        string deployment, Guid epoch)
    {
        RequireUpgrade(conn, tx, target, deployment, epoch);
        var added = SqlCatalogPurchaseIndexes.Ensure(conn, tx);
        RequireExactInstallation(conn, tx, deployment, epoch);
        return added;
    }

    internal static bool PrepareSystemUndoRanges(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch,Action readOriginalValues)=>
        PrepareAdministrativeRanges(conn,tx,target,deployment,epoch,readOriginalValues,SqlGeneratedSystemRanges.Ensure);

    internal static bool PrepareEmptyObjectTrashRanges(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch,Action readOriginalValues)=>
        PrepareAdministrativeRanges(conn,tx,target,deployment,epoch,readOriginalValues,SqlEmptyFolderTrashRanges.Ensure);

    internal static bool PrepareAccessListIssueRange(SqlConnection conn, SqlTransaction tx, SqlRuntimeInstallTarget target,
        string deployment, Guid epoch, Action readOriginalValues) =>
        PrepareAdministrativeRanges(conn, tx, target, deployment, epoch, readOriginalValues, (c,t) =>
        {
            if (!SqlServerPeopleAccess.ReviewedAccessListIssueShape(c,t,default))
                throw new SqlWriteDependencyException("Native access-list registration shape is not admitted.");
            var added = SqlEmptyFolderTrashRanges.EnsureAccessListOwnerRange(c,t);
            _ = SqlServerPeopleAccess.RequireAccessListIssueRange(c,t,default);
            return added;
        });

    internal static bool PrepareSupplierDirectoryRange(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch,Action readOriginalValues)=>
        PrepareAdministrativeRanges(conn,tx,target,deployment,epoch,readOriginalValues,SqlSupplierDirectoryCreateCommand.EnsureRequiredRanges);

    internal static bool PrepareShipmentDraftQuantityRange(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch,Action readOriginalValues)=>
        PrepareAdministrativeRanges(conn,tx,target,deployment,epoch,readOriginalValues,SqlShipmentDraftQuantityRanges.EnsurePositionRange);

    internal static bool PrepareDocumentLifecycleRanges(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch,Action readOriginalValues)=>
        PrepareAdministrativeRanges(conn,tx,target,deployment,epoch,readOriginalValues,SqlDocumentLifecycleRanges.Ensure);

    // Existing idle administrative barrier, original value fingerprint and
    // exact installation proof; no activation, no general range argument.
    internal static bool PrepareLegalHistoryRanges(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch,Action readOriginalValues)=>
        PrepareAdministrativeRanges(conn,tx,target,deployment,epoch,readOriginalValues,SqlLegalHistoryRanges.Ensure);

    private static bool PrepareAdministrativeRanges(SqlConnection conn,SqlTransaction tx,SqlRuntimeInstallTarget target,
        string deployment,Guid epoch,Action readOriginalValues,Func<SqlConnection,SqlTransaction,bool> ensure)
    {
        RequireUpgrade(conn,tx,target,deployment,epoch);
        // Fingerprint under the exact exclusive protocol barrier, before DDL.
        readOriginalValues();
        var added=ensure(conn,tx);
        RequireExactInstallation(conn,tx,deployment,epoch);
        return added;
    }

    internal static bool PrepareEmptyKpFolder(SqlConnection conn, SqlTransaction tx, SqlRuntimeInstallTarget target,
        string deployment, Guid epoch)
    {
        RequireUpgrade(conn, tx, target, deployment, epoch);
        var added = SqlEmptyKpFolderIndex.Ensure(conn, tx);
        RequireExactInstallation(conn, tx, deployment, epoch);
        return added;
    }

    private static void RequireUpgrade(SqlConnection conn, SqlTransaction tx, SqlRuntimeInstallTarget target,
        string deployment, Guid epoch)
    {
        if (!ReferenceEquals(tx.Connection, conn) || tx.IsolationLevel != IsolationLevel.ReadCommitted ||
            !SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(deployment) || epoch == Guid.Empty)
            throw new InvalidOperationException("Explicit transaction, deployment and epoch required.");
        SqlWriteScopeLocks.AcquireAdministrativeProtocol(conn,tx,target);
        RequireExactInstallation(conn, tx, deployment, epoch);
    }

    private static void RequireExactInstallation(SqlConnection conn, SqlTransaction tx, string deployment, Guid epoch)
    {
        if (!HasExactInstallation(conn, tx, deployment, epoch) || !SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, default))
            throw new InvalidOperationException("Installed S-01 deployment, exact manifest, guards or journal did not match.");
    }

    // Shared proof for a metadata-only Snapshot or the existing explicit migration transaction.
    internal static bool HasExactInstallation(SqlConnection conn, SqlTransaction tx, string deployment, Guid epoch,int? contractVersion=null)
    {
        using var cmd = new SqlCommand { Connection = conn, Transaction = tx };
        using var generation=new SqlCommand("SELECT contract_version FROM dbo.gmc_write_runtime WHERE id=1;",conn,tx);
        if(generation.ExecuteScalar() is not int version || !SqlRuntimeSecurity.SupportedContractVersion(version) ||
            contractVersion is int requested && requested!=version)return false;
        var registry=SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(cmd,version==SqlRuntimeSecurity.GuidContractVersion);
        var identity=SqlRuntimeSecurity.IdentityPredicateFor(version);
        cmd.CommandText="SELECT CASE WHEN ("+identity.Replace("@nonce","@deployment",StringComparison.Ordinal)+") AND ("+
            SqlRuntimeSecurity.ActiveDeploymentPredicate+") AND EXISTS(SELECT 1 FROM dbo.gmc_write_protocol "+
            "WHERE id=1 AND protocol_version=2 AND epoch=@epoch) AND ("+SqlWriteProtocolAdmission.Fixture32SchemaPredicate+") AND ("+
            SqlWriteProtocolSchema.ActiveTrackingPredicate+") AND ("+SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate+") AND ("+
            registry+") THEN 1 ELSE 0 END;";
        cmd.Parameters.Add("@deployment", SqlDbType.NVarChar, 32).Value = deployment;
        cmd.Parameters.Add("@epoch", SqlDbType.UniqueIdentifier).Value = epoch;
        return Equals(cmd.ExecuteScalar(), 1);
    }
}
