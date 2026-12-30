using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Win32;

namespace GmcSmeta.App;

public partial class AgreementCardView : UserControl
{
    private readonly string _connection;
    private readonly int _objectId;
    private readonly long? _initialLegalId;
    private readonly string? _scopedNonce;
    private readonly SqlWriteFeedCursor? _scopedLaunchCursor;
    private readonly Func<SqlWriteFeedCursor?>? _scopedShellFloor;
    private SqlWriteFeedCursor? _lastPublishedCardCursor;
    private readonly Func<bool>? _legacyAdmission;
    private bool LegacyCardCurrent() => _scopedNonce is null && IsLoaded && _legacyAdmission?.Invoke() == true;
    private SqlServerWorkspace.AgreementCardSnapshot? _snapshot;
    private bool _saving;
    private bool _loadingCard;
    private CancellationTokenSource? _ordinaryScopedCardRead;
    private bool _ownedModalClosed;
    private bool _canEditObjectFolderTag;
    private bool _editObjectFolderTagRequested;
    private (DocRow Document, SqlWriteFeedCursor Floor)? _editOwnedApplicationRequested;
    private long _cardVisit;
    private bool CardVisitCurrent(long visit) => _cardVisit == visit &&
        (_scopedNonce is null ? LegacyCardCurrent() : IsLoaded && !_ownedModalClosed);
    private bool HasPendingOwnedCardOutcome =>
        _saving || _pendingPdf is not null || _ownedLegalCreatePending is not null;
    public event Action? BackRequested;
    public event Action? Saved;
    public event Action<DocRow>? EditDocumentRequested;

    public AgreementCardView(string connection, int objectId, long? legalId = null, Func<bool>? legacyAdmission = null)
        : this(connection, objectId, legalId, scopedNonce: null, legacyAdmission: legacyAdmission) { }

    private AgreementCardView(string connection, int objectId, long? legalId, string? scopedNonce,
        SqlWriteFeedCursor? displayed = null, Func<bool>? legacyAdmission = null, Func<SqlWriteFeedCursor?>? shellFloor = null)
    {
        if (scopedNonce is not null) SqlWriteClientAdmission.RequireOwnedFixtureTarget(connection, scopedNonce);
        _scopedNonce = scopedNonce;
        _scopedLaunchCursor = displayed;
        _scopedShellFloor = shellFloor;
        _legacyAdmission = legacyAdmission;
        _connection = connection;
        _objectId = objectId;
        _initialLegalId = legalId;
        InitializeComponent();
        Loaded += LoadOnce;
        if (_scopedNonce is not null)
        {
            SourceGrid.Columns.Remove(EditSourceDocumentColumn);
            InstallOwnedDateEditor();
            SourceDocumentHint.Text = "Здесь можно изменить название и примечание неподписанного приложения.";
            Loaded += (_, _) => UpdatePdfRecovery();
        }
        else SourceGrid.Columns.Remove(EditOwnedApplicationColumn);
        Unloaded += (_, _) => ++_cardVisit;
        Unloaded += (_, _) => CancelOwnedDateRead();
    }

    // Isolated fixture entry until the ordinary card writer/startup is ported.
    // The existing card is hosted modally so navigation cannot discard a pending PDF.
    internal static (bool FolderAndTag, (DocRow Document, SqlWriteFeedCursor Floor)? Application, OwnedDateNavigation? DateChange) ShowOwnedPdfCard(Window owner, string connection, string nonce, int objectId, long? legalId,
        SqlWriteFeedCursor? displayed, Func<SqlWriteFeedCursor?> shellFloor, bool canEditObjectFolderTag)
    {
        var page = new AgreementCardView(connection, objectId, legalId, nonce, displayed, shellFloor: shellFloor)
        {
            _canEditObjectFolderTag = canEditObjectFolderTag
        };
        var host = new Window
        {
            Owner = owner, Content = page, Title = "Реквизиты договора", Width = 1065, Height = 780,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        host.Closing += (_, e) =>
        {
            if (page.HasPendingOwnedCardOutcome)
            {
                e.Cancel = true;
                page.StatusText.Text = page._ownedLegalCreatePending?.IsField == true ? "Сначала сверьте сохранение реквизита договора." :
                    page.OwnedLegalCreateUnresolved ? "Сначала сверьте создание договора." :
                    page._ownedLegalCreatePending is not null ? "Создание подтверждено. Завершите сверку карточки." :
                    "Сначала дождитесь или сверьте запись PDF.";
            }
        };
        ReferenceWindowOperation.ProtectOwnerCloseWhile(host, () => page.HasPendingOwnedCardOutcome);
        host.Closed += (_, _) =>
        {
            page._ownedModalClosed = true;
            page._ordinaryScopedCardRead?.Cancel();
            page.CancelOwnedDateRead();
        };
        page.BackRequested += host.Close;
        host.ShowDialog();
        return (page._editObjectFolderTagRequested, page._editOwnedApplicationRequested, page._dateNavigation);
    }

    private async void LoadOnce(object sender, RoutedEventArgs e)
    {
        Loaded -= LoadOnce;
        await LoadCard(_initialLegalId);
    }

    private async Task<bool> LoadCard(long? legalId,
        Action<SqlServerWorkspace.AgreementCardSnapshot>? validateReadback = null,
        Func<Task<SqlServerWorkspace.AgreementCardSnapshot>>? readScopedCard = null)
    {
        var visit = _cardVisit;
        if (!CardVisitCurrent(visit) || _loadingCard || (_pendingPdf is not null &&
            (_pendingPdfResult is null || validateReadback is null))) return false;
        // A modal close can abandon ordinary reads, not mandatory post-write verification.
        var ordinaryScopedRead = _scopedNonce is not null && validateReadback is null && readScopedCard is null;
        using var ordinaryRead = ordinaryScopedRead ? new CancellationTokenSource() : null;
        _loadingCard = true;
        _ordinaryScopedCardRead = ordinaryRead;
        var readToken = ordinaryRead?.Token ?? CancellationToken.None;
        var expectedSelection = ordinaryScopedRead ? LegalSelector.SelectedValue : null;
        var readFloor = _scopedLaunchCursor;
        SqlWriteFeedCursor? candidate = null;
        bool Current() => !readToken.IsCancellationRequested && CardVisitCurrent(visit) &&
            (!ordinaryScopedRead || Equals(LegalSelector.SelectedValue, expectedSelection) &&
                _scopedShellFloor?.Invoke() is { IsPartial: false } live &&
                (candidate is null || candidate.IsCompletedContinuationOf(live)));
        var prior = ordinaryScopedRead ? _snapshot : null;
        var bindingStarted = false;
        var published = false;
        try
        {
            CancelOwnedDateRead();
            _snapshot = null; // never retain writable stale identity after failed load
            _ownedLegalCreateBasis = null;
            Fields.IsEnabled = SaveButton.IsEnabled = false;
            StatusText.Text = "Загрузка реквизитов…";
            if (!Current()) return false;
            if (ordinaryScopedRead)
            {
                if (_scopedShellFloor?.Invoke() is not { IsPartial: false } live) return false;
                readFloor = SqlFeedSnapshot.RequireRecoveryBasis(_lastPublishedCardCursor ?? _scopedLaunchCursor, live);
            }
            readToken.ThrowIfCancellationRequested();
            var snapshot = _scopedNonce is { } nonce
                ? (readScopedCard is null
                    ? await SqlServerWorkspace.ReadAgreementCardOwnedSchema32Async(_connection, nonce, _objectId, legalId, token: readToken, displayed: readFloor)
                    : await readScopedCard())
                : await Task.Run(() => SqlServerWorkspace.ReadAgreementCard(_connection, _objectId, legalId));
            if (ordinaryScopedRead && ((candidate = snapshot.ScopedCursor) is null ||
                !candidate.IsCompletedContinuationOf(readFloor))) return false;
            if (!Current()) return false;
            validateReadback?.Invoke(snapshot);
            if (!Current()) return false;
            bindingStarted = true;
            _ownedLegalCreateBasis = snapshot.OwnedLegalCreateBasis;
            _ownedLegalCreateDraft = false;
            _snapshot = snapshot;
            var p = snapshot.Properties;
            var v = snapshot.Print;
            TitleText.Text = p.Name;
            var agreement = snapshot.Agreement;
            AgreementNumberBox.Text = agreement?.Number ?? "Не определён";
            AgreementDateBox.Text = agreement?.Date ?? "Не определена";
            CompanyBox.Text = snapshot.Contractor.Length == 0 ? "Не определён" : snapshot.Contractor;
            AgreementText.Text = agreement is null
                ? "Единые реквизиты не подтверждены. Проверьте номера, даты, подрядчиков и основания ДС в списке ниже."
                : "Общие номер, дата и подрядчик подтверждены реквизитами приложений.";
            SourceGrid.ItemsSource = snapshot.Documents;
            if (!Current()) return false;
            SourceExpander.IsExpanded = agreement is null;
            SourceExpander.Visibility = snapshot.Documents.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (snapshot.Documents.Count == 0 && !snapshot.LegalEnabled)
                AgreementText.Text = "Приложений пока нет. Самостоятельные юридические реквизиты карточки ещё не поддерживаются.";
            NameBox.Text = p.Name;
            CustomerBox.Text = p.Customer;
            AddressBox.Text = p.Address;
            FolderBox.Text = p.Folder;
            NoteBox.Text = p.Note;
            TagBox.ItemsSource = snapshot.Tags;
            TagBox.SelectedValue = p.Form;
            if (!Current()) return false;
            CustomerFullBox.Text = v.CustomerFull;
            SiteFullBox.Text = v.SiteFull;
            CustOrgBox.Text = v.CustomerOrganization;
            CustPostBox.Text = v.CustomerPosition;
            CustNameBox.Text = v.CustomerName;
            SecondRoleBox.Text = v.SecondRole;
            SecondOrgBox.Text = v.SecondOrganization;
            SecondPostBox.Text = v.SecondPosition;
            SecondNameBox.Text = v.SecondName;
            WorkTitleBox.Text = v.WorkTitle;
            WorksStartBox.Text = v.WorksStart;
            if (!Current()) return false;
            // The picker intentionally binds the SQL-selected identity on first open.
            expectedSelection = snapshot.SelectedLegal?.Id;
            InitializeLegal(snapshot);
            if (!Current()) return false;
            // Bind the read-only policy before the page can accept input again.
            SetSelectionOnly(snapshot.RequiresLegalSelection);
            if (!Current()) return false;
            Fields.IsEnabled = true;
            if (!Current()) return false;
            SaveButton.IsEnabled = CanSaveCard(snapshot);
            if (!Current()) return false;
            StatusText.Text = snapshot.RequiresLegalSelection
                ? "Выберите юридический договор или явно создайте новый. Сохранение пока недоступно."
                : _scopedNonce is not null ? (_ownedLegalCreateBasis is not null
                    ? "Тестовый режим S-01: можно создать первый юридический договор."
                    : CanEditCompany(snapshot) ? "Смену подрядчика сохраняйте отдельно. Организация и НДС в КП не изменятся."
                    : snapshot.OwnedSigner is not null ? "Доступные поля договора и подписанта сохраняются по одному."
                    : CanEditOwnedAddress(snapshot) ? (CanEditOwnedSubject(snapshot) ? "Предмет и адрес заказчика сохраняются по одному полю." : "Можно изменить адрес заказчика.")
                    : CanEditOwnedSubject(snapshot) ? "Можно изменить предмет договора."
                    : "Тестовый режим S-01: регистрация и открытие PDF; реквизиты только для чтения.")
                : "Изменения вступят в силу после сохранения. Переход на другую карточку отменяет несохранённые правки.";
            published = Current();
            if (published && snapshot.ScopedCursor is { } accepted) _lastPublishedCardCursor = accepted;
            return published;
        }
        catch (OperationCanceledException) when (readToken.IsCancellationRequested) { return false; }
        catch (Exception ex)
        {
            if (Current()) StatusText.Text = "Не удалось загрузить: " + ex.Message;
            return false;
        }
        finally
        {
            try
            {
                if (!published)
                {
                    // A reentrant UI event can invalidate the visit during binding.
                    // Revoke only the unaccepted display; pending receipts are retained.
                    _snapshot = null;
                    _ownedLegalCreateBasis = null;
                    Fields.IsEnabled = SaveButton.IsEnabled = false;
                    if (ordinaryScopedRead && CardVisitCurrent(visit) && !Current())
                        StatusText.Text = "Контекст карточки изменился. Откройте реквизиты заново.";
                    // The prior fields still describe this exact selection only before any new bind.
                    // Keep them for display, never re-enable edits on an unsuccessful read.
                    if (!bindingStarted && prior?.ScopedCursor is { } priorCursor &&
                        ReferenceEquals(priorCursor, _lastPublishedCardCursor) && CardVisitCurrent(visit) &&
                        (legalId is null || legalId == prior.SelectedLegal?.Id) &&
                        Equals(LegalSelector.SelectedValue, prior.SelectedLegal?.Id) &&
                        priorCursor.IsCompletedContinuationOf(_scopedShellFloor?.Invoke()))
                        _snapshot = prior;
                }
            }
            finally
            {
                _ordinaryScopedCardRead = null;
                _loadingCard = false;
                PaintOwnedDateEditor();
                PaintAddressUndo();
            }
        }
    }

    // A legacy card without legal schema, or an explicit new legal card,
    // retains its old admission. Existing legal cards must match the selector.
    private bool LegacyCardSelectionCurrent(SqlServerWorkspace.AgreementCardSnapshot snapshot) =>
        !snapshot.LegalEnabled || Equals(LegalSelector.SelectedValue, snapshot.SelectedLegal?.Id);

    // Use the same admission policy on publication and after a read-only PDF dialog.
    private bool CanSaveCard(SqlServerWorkspace.AgreementCardSnapshot snapshot,
        SqlAgreementPdfRegisterCommand? resolvedPdf = null) =>
        (_scopedNonce is not null || LegacyCardSelectionCurrent(snapshot)) &&
        !snapshot.RequiresLegalSelection && (LegacyCardCurrent() || CanEditOwnedSubject(snapshot, resolvedPdf) ||
            CanEditOwnedAddress(snapshot, resolvedPdf) || CanEditCompany(snapshot, resolvedPdf) || CanEditOwnedDate(snapshot,resolvedPdf));

    private bool CanEditOwnedSubject(SqlServerWorkspace.AgreementCardSnapshot snapshot,
        SqlAgreementPdfRegisterCommand? resolvedPdf = null) =>
        CanEditOwnedField(snapshot,snapshot.OwnedSubjectBasis,resolvedPdf) && LegalSelectionCurrent(snapshot);
    private bool CanEditOwnedAddress(SqlServerWorkspace.AgreementCardSnapshot snapshot,
        SqlAgreementPdfRegisterCommand? resolvedPdf=null) =>
        CanEditOwnedField(snapshot,snapshot.OwnedAddressBasis,resolvedPdf) && LegalSelectionCurrent(snapshot);
    private bool CanEditCompany(SqlServerWorkspace.AgreementCardSnapshot snapshot,
        SqlAgreementPdfRegisterCommand? resolvedPdf=null) =>
        snapshot.OwnedCompany is { } company &&
        CanEditOwnedField(snapshot,company.ObjectId,company.AgreementId,resolvedPdf) && LegalSelectionCurrent(snapshot);
    private bool LegalSelectionCurrent(SqlServerWorkspace.AgreementCardSnapshot snapshot) =>
        Equals(LegalSelector.SelectedValue,snapshot.SelectedLegal?.Id) &&
        snapshot.ScopedCursor?.IsCompletedContinuationOf(_scopedShellFloor?.Invoke())==true;
    private (TextBox Box,SqlKsCustomerSignerCommand.Field Field)[] SignerEditors() =>
        [(CustOrgBox,SqlKsCustomerSignerCommand.Field.Organization),(CustPostBox,SqlKsCustomerSignerCommand.Field.Position),
            (CustNameBox,SqlKsCustomerSignerCommand.Field.Name)];
    private bool CanEditCardSigner(SqlServerWorkspace.AgreementCardSnapshot snapshot,
        SqlKsCustomerSignerCommand.Field field,SqlAgreementPdfRegisterCommand? resolvedPdf=null) =>
        CanEditOwnedAddress(snapshot,resolvedPdf) && SqlKsCustomerSignerCommand.MatchesCard(snapshot.OwnedSigner,snapshot.OwnedAddressBasis) &&
        snapshot.OwnedSigner!.Get(field) is not null;
    private (TextBox Box,SqlKsCustomerSignerCommand.Field Field)[] ChangedSignerEditors(SqlServerWorkspace.AgreementCardSnapshot snapshot) =>
        SignerEditors().Where(e=>snapshot.OwnedSigner?.Get(e.Field) is { } original && e.Box.Text!=original.Value).ToArray();
    private bool PaintSignerEditors(SqlServerWorkspace.AgreementCardSnapshot? editable,Func<bool> current,
        SqlAgreementPdfRegisterCommand? resolvedPdf=null)
    {
        if (!current()) return false;
        if (_scopedNonce is not null)
            LegalCompanySelector.IsEnabled = editable is not null && CanEditCompany(editable, resolvedPdf);
        foreach(var (box,field) in SignerEditors())
        {
            if(!current()) return false;
            CustomerSignerEditor.ApplyLimit(box, editable?.OwnedSigner?.Get(field));
            if(!current()) return false;
            box.IsReadOnly=editable is null || !CanEditCardSigner(editable,field,resolvedPdf);
        }
        return current();
    }
    private bool CanEditOwnedField(SqlServerWorkspace.AgreementCardSnapshot snapshot,SqlOwnedAgreementSubjectCommand.Original? field,
        SqlAgreementPdfRegisterCommand? resolvedPdf) =>
        field is not null && CanEditOwnedField(snapshot,field.ObjectId,field.AgreementId,resolvedPdf);
    private bool CanEditOwnedField(SqlServerWorkspace.AgreementCardSnapshot snapshot, long objectId, long agreementId,
        SqlAgreementPdfRegisterCommand? resolvedPdf) =>
        _scopedNonce is not null && CardVisitCurrent(_cardVisit) && !_ownedLegalCreateDraft &&
        _ownedLegalCreatePending is null && !snapshot.RequiresLegalSelection &&
        (resolvedPdf is null ? _pendingPdf is null : IsAcceptedPdfReadback(snapshot,resolvedPdf)) &&
        objectId==_objectId && snapshot.SelectedLegal?.Id==agreementId;

    private void SetSelectionOnly(bool selectionOnly)
    {
        // Keep the existing selector accessible, but do not allow edits that
        // cannot be saved until the user chooses the actual legal card.
        var readOnly = selectionOnly || _scopedNonce is not null;
        foreach (var field in new[] { NameBox, CustomerBox, AddressBox, FolderBox, NoteBox,
            CustomerFullBox, SiteFullBox, CustOrgBox, CustPostBox, CustNameBox,
            SecondRoleBox, SecondOrgBox, SecondPostBox, SecondNameBox, WorkTitleBox, WorksStartBox })
            field.IsReadOnly = readOnly;
        TagBox.IsEnabled = !readOnly;
        EditObjectFolderTagButton.Visibility = _canEditObjectFolderTag && !selectionOnly
            ? Visibility.Visible : Visibility.Collapsed;
        LegalDetailsPanel.IsEnabled = !selectionOnly;
        LegalCompanySelector.IsEnabled = !readOnly;
        NewLegalButton.IsEnabled = _scopedNonce is null ||
            !_ownedLegalCreateDraft && _snapshot is { } createCard && CanCreateOwnedLegal(createCard);
        if (_scopedNonce is not null) NewLegalButton.Content = "Создать первый договор…";
        BrowseFolderButton.IsEnabled = !readOnly;
        if (_scopedNonce is not null)
        {
            foreach (var field in new[] { AgreementNumberBox, AgreementDateBox, LegalSubjectBox,
                LegalCustomerAddressBox, LegalContractorFullBox, LegalContractorPostBox,
                LegalContractorNameBox, LegalWorksEndBox })
                field.IsReadOnly = true;
            LegalSubjectBox.IsReadOnly = _snapshot is not { } snapshot || !CanEditOwnedSubject(snapshot);
            LegalCustomerAddressBox.IsReadOnly = _snapshot is not { } current || !CanEditOwnedAddress(current);
            var card=_snapshot;
            var visit=_cardVisit;
            PaintSignerEditors(card,()=>CardVisitCurrent(visit) && ReferenceEquals(card,_snapshot));
        }
        if (selectionOnly)
        {
            AgreementNumberBox.IsReadOnly = AgreementDateBox.IsReadOnly = true;
            AgreementText.Text = "На объекте несколько юридических договоров. Выберите точную карточку.";
        }
    }

    private ObjectProperties ReadProperties() => new(NameBox.Text, CustomerBox.Text, AddressBox.Text,
        FolderBox.Text, NoteBox.Text, TagBox.SelectedValue as string ?? "");

    private SqlServerKsRequisites.Values ReadPrint(SqlServerKsRequisites.Values v) => v with
    {
        CustomerFull = CustomerFullBox.Text, SiteFull = SiteFullBox.Text,
        CustomerOrganization = CustOrgBox.Text, CustomerPosition = CustPostBox.Text, CustomerName = CustNameBox.Text,
        SecondRole = SecondRoleBox.Text, SecondOrganization = SecondOrgBox.Text,
        SecondPosition = SecondPostBox.Text, SecondName = SecondNameBox.Text,
        WorkTitle = WorkTitleBox.Text, WorksStart = WorksStartBox.Text
    };

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedNonce is not null)
        {
            if (_ownedLegalCreatePending is null &&
                (_ownedLegalCreateDraft || _snapshot is { } scoped && (CanEditOwnedSubject(scoped) ||
                    CanEditOwnedAddress(scoped) || CanEditCompany(scoped) || CanEditOwnedDate(scoped) || HasUnsavedOwnedDate(scoped))))
                await RunOwnedLegalCreateAsync();
            return;
        }
        var visit = _cardVisit;
        if (!CardVisitCurrent(visit) || _saving || _loadingCard || _snapshot is not { } snapshot || snapshot.RequiresLegalSelection || !SaveButton.IsEnabled) return;
        if (!LegacyCardSelectionCurrent(snapshot))
        {
            StatusText.Text = "Выбор договора изменился. Откройте карточку заново.";
            return;
        }
        var properties = ReadProperties();
        var print = ReadPrint(snapshot.Print);
        var legal = ReadLegal(print);
        try
        {
            if (legal is not null) SqlServerAgreements.Validate(legal);
            SqlServerWorkspace.ValidateObject(properties);
            SqlServerWorkspace.ValidateSharedPrint(_objectId, print);
        }
        catch (ArgumentException ex) { StatusText.Text = ex.Message; return; }
        _saving = true;
        Fields.IsEnabled = SaveButton.IsEnabled = false;
        StatusText.Text = "Сохранение…";
        long? savedLegalId;
        try
        {
            if (!CardVisitCurrent(visit) || !ReferenceEquals(snapshot, _snapshot)) return;
            if (!LegacyCardSelectionCurrent(snapshot))
            {
                StatusText.Text = "Выбор договора изменился. Откройте карточку заново.";
                return;
            }
            savedLegalId = await Task.Run(() => SqlServerWorkspace.SaveAgreementCard(_connection, _objectId, properties, print, snapshot.Revision, legal, snapshot));
        }
        catch (System.Data.DBConcurrencyException ex)
        {
            // Keep the submitted values visible; do not load over them or retry
            // against a newly substituted revision.
            if (CardVisitCurrent(visit)) StatusText.Text = "Реквизиты не сохранены: " + ex.Message + " Введённые данные оставлены на экране.";
            return;
        }
        catch (Exception ex)
        {
            if (CardVisitCurrent(visit)) StatusText.Text = "Сохранение не подтверждено: " + ex.Message + ". Вернитесь к карточке и откройте реквизиты заново.";
            return;
        }
        finally { _saving = false; }
        // Read the exact saved identity, including a newly inserted legal card.
        if (!CardVisitCurrent(visit)) return;
        if (await LoadCard(savedLegalId))
        {
            if (CardVisitCurrent(visit)) Saved?.Invoke();
        }
        else if (CardVisitCurrent(visit))
            StatusText.Text = "Реквизиты сохранены, но перечитывание не удалось. Откройте карточку заново.";
    }

    private bool HasUnsavedChanges() => _snapshot is { RequiresLegalSelection: false } snapshot &&
        (ReadProperties() != snapshot.Properties || ReadPrint(snapshot.Print) != snapshot.Print || LegalHasChanges(snapshot));

    // A row command belongs to the displayed legal card, not merely the
    // object shared by all of its legal agreements. Reject retained/recycled
    // buttons from a previous list even if their document IDs still exist.
    private bool IsCurrentCardDocument(SqlServerWorkspace.AgreementCardSnapshot snapshot,
        SqlServerWorkspace.AgreementCardDocument source) =>
        !snapshot.RequiresLegalSelection &&
        snapshot.Documents.Any(document => ReferenceEquals(document, source)) &&
        SqlServerWorkspace.IsAgreementCardDocument(source.Document, _objectId, snapshot.LegalEnabled, snapshot.SelectedLegal?.Id) &&
        (!snapshot.LegalEnabled || Equals(LegalSelector.SelectedValue, snapshot.SelectedLegal?.Id));

    private void EditDocument_Click(object sender, RoutedEventArgs e)
    {
        if (!LegacyCardCurrent() || _saving || _loadingCard || _snapshot is not { } snapshot ||
            sender is not Button { DataContext: SqlServerWorkspace.AgreementCardDocument { CanEdit: true } source } ||
            !IsCurrentCardDocument(snapshot, source)) return;
        if (HasUnsavedChanges())
        {
            StatusText.Text = "Сначала сохраните общие реквизиты или вернитесь к карточке без сохранения.";
            return;
        }
        EditDocumentRequested?.Invoke(source.Document);
    }

    private void EditOwnedApplication_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedNonce is null || !CardVisitCurrent(_cardVisit) || _loadingCard || HasPendingOwnedCardOutcome ||
            _snapshot is not { RequiresLegalSelection: false, SelectedLegal: { } legal, ScopedCursor: { IsPartial: false } shown } snapshot ||
            sender is not Button { DataContext: SqlServerWorkspace.AgreementCardDocument { CanEditOwnedApplication: true } source } ||
            !IsCurrentCardDocument(snapshot, source) || source.Document.ObjectId != legal.ObjectId ||
            !Equals(LegalSelector.SelectedValue, legal.Id) || source.Document.LegalIdentity?.AgreementId != legal.Id ||
            _scopedShellFloor?.Invoke() is not { IsPartial: false } floor || !shown.IsCompletedContinuationOf(floor))
            return;
        if (_ownedLegalCreateDraft || HasUnsavedOwnedSubject(snapshot))
        {
            StatusText.Text = "Сначала сохраните или отмените правки договора.";
            return;
        }
        _editOwnedApplicationRequested = (source.Document, shown);
        BackRequested?.Invoke();
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        var visit = _cardVisit;
        if (!CardVisitCurrent(visit) || _saving || _loadingCard || _pendingPdf is not null) return;
        if ((_scopedNonce is null && HasUnsavedChanges() || _snapshot is { } shown && HasUnsavedOwnedSubject(shown)) &&
            MessageBox.Show(Window.GetWindow(this), "Вернуться без сохранения изменений?", "Реквизиты",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (CardVisitCurrent(visit)) BackRequested?.Invoke();
    }

    private void EditObjectFolderTag_Click(object sender, RoutedEventArgs e)
    {
        if (!_canEditObjectFolderTag || _scopedNonce is null || !CardVisitCurrent(_cardVisit) ||
            _loadingCard || HasPendingOwnedCardOutcome || _snapshot is not { RequiresLegalSelection: false } snapshot) return;
        if (_ownedLegalCreateDraft || HasUnsavedOwnedSubject(snapshot))
        {
            StatusText.Text = "Сначала сохраните или отмените правки договора.";
            return;
        }
        if (_scopedShellFloor?.Invoke() is not { IsPartial: false } floor ||
            snapshot.ScopedCursor?.IsCompletedContinuationOf(floor) != true) return;
        _editObjectFolderTagRequested = true;
        BackRequested?.Invoke();
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var visit = _cardVisit;
        if (!LegacyCardCurrent() || _snapshot is not { RequiresLegalSelection: false } snapshot || _saving || _loadingCard) return;
        var dialog = new OpenFolderDialog { Title = "Папка документов", Multiselect = false };
        if (System.IO.Path.IsPathFullyQualified(FolderBox.Text) && !FolderBox.Text.StartsWith(@"\\"))
            dialog.InitialDirectory = FolderBox.Text;
        if (dialog.ShowDialog(Window.GetWindow(this)) == true && CardVisitCurrent(visit) &&
            ReferenceEquals(snapshot, _snapshot) && !_saving && !_loadingCard)
            FolderBox.Text = dialog.FolderName;
    }
}
