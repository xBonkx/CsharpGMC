using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class LetterEditorWindow
{
    private sealed class ScopedDraftEditor(SqlServerLetters.DraftBasis basis,OrderedWriteGate order,Func<bool> owner)
    {
        internal SqlServerLetters.DraftBasis Basis=basis;
        internal readonly OrderedWriteGate Order=order;
        internal readonly Func<bool> Owner=owner;
        internal Guid Session=>History.Session;
        internal PendingDraft? Pending;
        internal readonly SqlServerLetters.DraftCommand.OwnHistory History=new(Guid.NewGuid());
        internal DraftHeaders? InitialHeaders;
        internal (SqlServerLetters.DraftBasis Basis,string Date,string Number)? NumberPreview;
        internal string? InitialRichBody;
        internal bool BodyEditable;
    }
    private sealed record PendingDraft(SqlServerLetters.DraftCommand Command,int Direction,
        SqlWriteExecutionResult? Result=null);
    private sealed record DraftHeaders(string Object,string Subject,string Sender,string Recipient,string Greeting,string Signer,
        string Date,string Number)
    {
        internal void Apply(LetterDocument document,DraftHeaders initial)
        {
            // Use the display baseline (including any WPF newline normalization).
            // Merely opening or saving must not normalize untouched native text.
            if(Object!=initial.Object)document.Object=Object.Trim();
            if(Subject!=initial.Subject)document.Subject=Subject.Trim();
            if(Sender!=initial.Sender)document.Sender=Sender.Trim();
            if(Recipient!=initial.Recipient)document.Recipient=Recipient.Trim();
            if(Greeting!=initial.Greeting)document.Greeting=Greeting.Trim();
            if(Signer!=initial.Signer)document.Signer=Signer.Trim();
        }
    }
    private DraftHeaders CurrentDraftHeaders()=>new(ObjectBox.Text,SubjectBox.Text,SenderBox.Text,
        RecipientBox.Text,GreetingBox.Text,SignerBox.Text,DateBox.Text,NumberBox.Text);
    private readonly ScopedDraftEditor? _scopedDraft;
    private sealed record ScopedHistoryViewer(SqlServerLetters.ReadOnlyDraftHistory View,Func<bool> Owner);
    private readonly ScopedHistoryViewer? _scopedHistoryOnly;
    private bool ScopedHistoryCurrent=>SnapshotOnly && !_closed &&
        _scopedHistoryOnly is {} history && SqlRuntimeAdmission.GuidReaderReady &&
        history.Owner() && history.View.Owns(_letter);
    private Button? _draftUndo,_draftRedo;
    private string? _scopedOpenRoot;
    private bool EditorWriteAdmissionCurrent=>_scopedDraft is {} draft?
        !_closed && draft.Owner() && SqlRuntimeAdmission.GuidReaderReady:LegacyAdmissionCurrent;
    private bool ScopedNumberingCurrent=>_scopedDraft is {Basis.NumberingReady:true,Pending:null} &&
        EditorWriteAdmissionCurrent && !_revisionConflict;
    private bool ScopedFilesCurrent=>_scopedDraft is {Basis.FileMetadataReady:true,Pending:null} &&
        EditorWriteAdmissionCurrent && !_revisionConflict;

    internal static LetterEditorWindow EditScopedDraft(SqlServerLetters.DraftBasis basis,string plain,string connection,
        OrderedWriteGate order,Func<bool> owner)=>new(null,basis.Document(),connection,plain,new(basis,order,owner));

    internal static LetterEditorWindow ViewHistorySnapshot(LetterDocument snapshot,string plain,string connection,
        SqlServerLetters.ReadOnlyDraftHistory history,Func<bool> owner)
        =>new(null,snapshot,connection,plain,scopedHistory:new(history,owner));

    private void ConfigureScopedDraftEditor()
    {
        foreach(UIElement action in EditorActions.Children)
            if(action!=CloseButton && action!=SaveButton && action!=HistoryButton && action!=PreviewButton)action.Visibility=Visibility.Collapsed;
        ObjectButton.Visibility=CombineBox.Visibility=Visibility.Collapsed;
        FileAddButton.Visibility=FileOpenButton.Visibility=Visibility.Collapsed;
        RoleBox.IsEnabled=false;
        FilesGrid.SelectionChanged+=(_,_)=>RefreshScopedOpenSelection();
        ScanMode.Checked+=(_,_)=>RefreshDraftButtons();
        ScanMode.Unchecked+=(_,_)=>RefreshDraftButtons();
        ToolTipService.SetShowOnDisabled(PreviewButton,true);
        RefreshScopedFileButtons();
        _draftUndo=new Button{Content="Отменить сохранение"};
        _draftRedo=new Button{Content="Повторить сохранение"};
        WorkspaceWindowUi.StyleButton(_draftUndo);WorkspaceWindowUi.StyleButton(_draftRedo);
        _draftUndo.Click+=async (_,_)=>await RunAsync(()=>RunDraftHistoryAsync(undo:true));
        _draftRedo.Click+=async (_,_)=>await RunAsync(()=>RunDraftHistoryAsync(undo:false));
        EditorActions.Children.Insert(1,_draftUndo);EditorActions.Children.Insert(2,_draftRedo);
        RefreshDraftButtons();
    }

    private bool CanEditDraftBody=>_scopedDraft is {BodyEditable:true};
    private bool ScopedTextPreviewCurrent=>CanEditDraftBody && ScanMode.IsChecked!=true &&
        _scopedDraft is {Pending:null} && !_revisionConflict && EditorWriteAdmissionCurrent;

    internal async Task<string?> PrepareScopedTextPreviewAsync()
    {
        if(!ScopedTextPreviewCurrent || _scopedDraft is not {} draft)return null;
        var before=draft.Basis;
        if(!await TrySaveScopedDraftAsync())return null;
        var basis=draft.Basis;
        bool Current()=>ScopedTextPreviewCurrent && ReferenceEquals(draft.Basis,basis);
        if(!Current())return null;
        // A confirmed Save already carries the authoritative native card.
        // An unchanged Save had no SQL, so check only the current letter once.
        if(ReferenceEquals(before,basis))
        {
            try
            {
                var card=await SqlServerLetters.ObjectLetterCardAsync(_connectionString,basis.Nonce,basis.Cursor,
                    basis.Header with {Key=basis.Key},default);
                if(!Current())return null;
                if(card.Draft is not {} current || !basis.SameImage(current))
                    throw new SqlWriteDependencyException("Версия письма изменилась. Откройте актуальный черновик.");
            }
            catch(SqlWriteDependencyException)
            {
                if(Current())_revisionConflict=true;
                RefreshDraftButtons();throw;
            }
        }
        // Rendering works on the exact confirmed detached draft, not live
        // WPF controls. No archive constructor, legacy Save or file resolver.
        string path=await RunStaAsync(()=>LettersPdf.CreateScopedTextPreview(basis.Document()));
        if(!Current()){LettersPdf.DiscardScopedTextPreview(path);return null;}
        // Return only the owned local preview. The actual button opens it.
        return path;
    }
    private FlowDocument ScopedDraftBody(string? plain)
    {
        var draft=_scopedDraft!;
        if(!_letter.Body.StartsWith("xaml:",StringComparison.Ordinal))
        {
            draft.BodyEditable=true;
            return LettersPdf.ReadPlainBody(_letter.Body);
        }
        // The same typed whitelist applies to every stored rich body,
        // including our own last save and a restarted editor. Authorship
        // is not permission to load executable XAML.
        draft.BodyEditable=ScopedLetterRichBody.TryDecode(_letter.Body,out var safe);
        return safe??LettersPdf.PlainBody(plain??LettersPdf.SnapshotBodyText(_letter.Body));
    }

    private void RefreshScopedDraftFields()
    {
        if(_scopedDraft is not {} draft)return;
        NumberBox.IsReadOnly=DateBox.IsReadOnly=!draft.Basis.NumberingReady;
        NumberButton.Visibility=draft.Basis.NumberingReady?Visibility.Visible:Visibility.Collapsed;
        draft.NumberPreview=null;
        BodyBox.IsReadOnly=!CanEditDraftBody;
        FormattingBar.Visibility=CanEditDraftBody?Visibility.Visible:Visibility.Collapsed;
        draft.InitialHeaders=CurrentDraftHeaders();
        draft.InitialRichBody=CanEditDraftBody?LettersPdf.SaveBody(BodyBox.Document):null;
        RefreshScopedFileButtons();
        StatusText.Text=$"Черновик · версия {_letter.Revision}. "+
            (CanEditDraftBody?"Оригиналы файлов не изменяются.":"Форматированный текст сохранён без изменений; доступны реквизиты.");
        RefreshDraftButtons();
    }

    private void RefreshScopedFileButtons()
    {
        if(_scopedDraft is not {} draft)return;
        FileCommands.Visibility=draft.Basis.FileMetadataReady?Visibility.Visible:Visibility.Collapsed;
        FileAddButton.Visibility=Visibility.Collapsed;
        _scopedOpenRoot=ScopedFilesCurrent && _letter.Files.Any(LettersArchive.IsCanonicalOpenAttachment)
            ?LettersWindow.ExistingArchiveRoot():null;
        FileOpenButton.Visibility=_scopedOpenRoot is null?Visibility.Collapsed:Visibility.Visible;
        RefreshScopedOpenSelection();
        FileUpButton.Visibility=FileDownButton.Visibility=draft.Basis.FileOrderReady?Visibility.Visible:Visibility.Collapsed;
        // The metadata grid is always read-only; select by exact GUID and
        // physical order, never by a temporary user sort.
        FilesGrid.IsEnabled=draft.Basis.FileMetadataReady;
        FilesGrid.CanUserSortColumns=false;
    }

    private void RefreshScopedOpenSelection()
    {
        if(_scopedDraft is not null)
            FileOpenButton.IsEnabled=_scopedOpenRoot is {} root && ScopedFilesCurrent &&
                SelectedFile is {} file && LettersArchive.HasExistingOpenAttachment(root,file) &&
                _letter.Files.Any(original=>ReferenceEquals(original,file));
    }

    private static LetterAttachment ScopedFile(LetterDocument document,Guid id)=>
        document.Files.SingleOrDefault(f=>f.Id==id)??throw new SqlWriteDependencyException("Original file not found.");

    private static bool SameOpenFile(LetterAttachment a,LetterAttachment b)=>
        a.Id==b.Id && a.Path==b.Path && a.Sha256==b.Sha256 && a.Title==b.Title &&
        a.Kind==b.Kind && a.Pages==b.Pages && a.Included==b.Included;

    // This is the same exact current native image retained by the existing
    // GUID draft card; a displayed id or payload path alone is insufficient.
    internal static LetterAttachment ConfirmScopedOpenFile(SqlServerLetters.DraftBasis before,
        SqlServerLetters.DraftBasis current,LetterAttachment selected)
    {
        if(!before.SameImage(current) || !current.FileMetadataReady || current.Cursor.IsPartial ||
            current.Key.BoundObject!=current.Key.ObjectId || current.Key.BoundContract is <=0)
            throw new SqlWriteDependencyException("Владелец или версия вложения изменились.");
        var document=current.Document();
        if(document.Id!=current.Key.LetterId || document.Revision!=current.Key.Revision ||
            document.ObjectId!=current.Key.BoundObject || document.ContractId!=current.Key.BoundContract ||
            document.Sent is not null)throw new SqlWriteDependencyException("Владелец или версия вложения изменились.");
        var file=ScopedFile(document,selected.Id);
        if(!SameOpenFile(file,selected) || !LettersArchive.IsCanonicalOpenAttachment(file))
            throw new SqlWriteDependencyException("Не подтверждён оригинал вложения.");
        return file;
    }

    private async Task OpenScopedFileAsync(LetterAttachment selected)
    {
        if(_scopedDraft is not {} draft || !ScopedFilesCurrent || _scopedOpenRoot is not {} root)return;
        var basis=draft.Basis;
        // Freeze the selected row before the worker; never read editable WPF
        // controls or the mutable attachment from a worker thread.
        var captured=new LetterAttachment{Id=selected.Id,Title=selected.Title,Kind=selected.Kind,
            Path=selected.Path,Pages=selected.Pages,Sha256=selected.Sha256,Included=selected.Included};
        bool Current()=>ScopedFilesCurrent && ReferenceEquals(_scopedDraft,draft) &&
            ReferenceEquals(draft.Basis,basis) && _letter.Id==basis.Key.LetterId &&
            _letter.Revision==basis.Key.Revision && _letter.ObjectId==basis.Key.BoundObject &&
            _letter.ContractId==basis.Key.BoundContract && ReferenceEquals(SelectedFile,selected) &&
            _letter.Files.Any(original=>ReferenceEquals(original,selected)) && SameOpenFile(selected,captured);
        bool RootCurrent()
        {
            if(string.Equals(root,LettersWindow.ExistingArchiveRoot(),StringComparison.OrdinalIgnoreCase))return true;
            RefreshScopedFileButtons();
            throw new System.IO.IOException("Корень архива изменился. Выберите вложение заново.");
        }
        if(!Current() || !RootCurrent())return;

        using var verified=await Task.Run(()=>
        {
            var original=ConfirmScopedOpenFile(basis,basis,captured);
            return LettersArchive.OpenExistingVerifiedAttachment(root,original);
        });
        if(!Current() || !RootCurrent())return;
        // The last asynchronous step is the existing addressed Snapshot card
        // read, not a legacy archive/session, write queue or guessed file id.
        // Keep the hash-verified read lease during it, rejecting peer changes
        // to the owner, payload, native membership, or the selected file.
        LetterAttachment current;
        try
        {
            var card=await SqlServerLetters.ObjectLetterCardAsync(_connectionString,basis.Nonce,basis.Cursor,
                basis.Header with {Key=basis.Key},default);
            if(card.Draft is not {} exact)
                throw new SqlWriteDependencyException("Не подтверждён текущий черновик письма.");
            current=ConfirmScopedOpenFile(basis,exact,captured);
        }
        catch(SqlWriteDependencyException)
        {
            if(Current())_revisionConflict=true;
            RefreshScopedFileButtons();
            throw;
        }
        if(!Current() || !RootCurrent())return;
        // The path is checked again for redirection while the original file
        // is still held read-only. Same normal shell action as the old Open.
        OpenPath(verified.RequireCurrent(root,current));
    }

    // PromptDialog.Value trims for a new title. A confirmation of the
    // unchanged displayed value must retain the exact stored original.
    internal static string ScopedFileTitleInput(string original,string initialDisplay,string raw,string trimmed)=>
        raw==initialDisplay?original:trimmed;

    private void RefreshDraftButtons()
    {
        if(_scopedDraft is not {} draft)return;
        if(_draftUndo is not null)_draftUndo.IsEnabled=draft.Pending is null && !_revisionConflict && draft.History.CanUndo;
        if(_draftRedo is not null)_draftRedo.IsEnabled=draft.Pending is null && !_revisionConflict && draft.History.CanRedo;
        PreviewButton.IsEnabled=ScopedTextPreviewCurrent;
        PreviewButton.ToolTip=ScanMode.IsChecked==true?"Предпросмотр скана пока недоступен.":!CanEditDraftBody?
            "Формат текста не поддерживается безопасным предпросмотром.":!ScopedTextPreviewCurrent?
            "Сначала подтвердите текущий черновик.":"Предпросмотр сохранённого текста (без выпуска и отправки).";
    }

    internal LetterDocument DraftInput(Action<LetterDocument>? fileEdit=null)
    {
        var draft=_scopedDraft!;
        var proposed=draft.Basis.Document();
        var headers=CurrentDraftHeaders();
        var initialHeaders=draft.InitialHeaders!;
        headers.Apply(proposed,initialHeaders);
        if(draft.Basis.NumberingReady)
        {
            if(headers.Number!=initialHeaders.Number)proposed.Number=headers.Number.Trim();
            if(headers.Date!=initialHeaders.Date)proposed.Date=headers.Date.Trim();
            proposed.NumberAuto=_letter.NumberAuto;
        }
        proposed.UseScan=ScanMode.IsChecked==true;
        if(CanEditDraftBody && draft.InitialRichBody is {} initial)
        {
            var current=LettersPdf.SaveBody(BodyBox.Document);
            // Compare the local rich projection, not just its text. If unchanged,
            // keep the original (including plain/imported) body byte for byte.
            if(current!=initial)
            {
                // Refuse an unsupported clipboard object/format rather
                // than save a body that this editor cannot safely reopen.
                if(!ScopedLetterRichBody.TryDecode(current,out _))
                    throw new SqlWriteDependencyException("Формат текста не поддерживается безопасным редактором.");
                proposed.Body=current;
            }
        }
        // A metadata command can only mutate this private proposal.
        // DraftCommand subsequently proves its exact supported native delta.
        if(fileEdit is not null)
        {
            if(!draft.Basis.FileMetadataReady)throw new SqlWriteDependencyException("Original file metadata is not admitted.");
            fileEdit(proposed);
        }
        return proposed;
    }

    private async Task<bool> TrySaveScopedDraftAsync(Action<LetterDocument>? fileEdit=null)
    {
        var draft=_scopedDraft!;
        if(!EditorWriteAdmissionCurrent || _revisionConflict)return false;
        if(draft.Pending is not null)return fileEdit is null && await ResolveDraftAsync();
        if(fileEdit is not null && !ScopedFilesCurrent)return false;
        // The displayed file list is replaced by the exact readback on ACK,
        // never mutated on request or on an unknown result.
        var proposed=DraftInput(fileEdit);
        if(SqlServerLetters.DraftNumberNeedsAllocation(draft.Basis.Document(),proposed))
        {
            var basis=draft.Basis;
            if(draft.NumberPreview is not {} preview || !ReferenceEquals(preview.Basis,basis) ||
                preview.Date!=proposed.Date || preview.Number!=proposed.Number)
            {
                // Ctrl+S or Close can reach the date before LostFocus's
                // advisory request returned. Obtain one exact suggestion.
                // A displayed suggestion, in contrast, is never silently
                // changed at Save: its writer must confirm or refuse it.
                var value=await SqlServerLetters.SuggestScopedDraftNumberAsync(_connectionString,basis,proposed.Date);
                if(!ScopedNumberingCurrent || !ReferenceEquals(draft.Basis,basis))return false;
                draft.NumberPreview=(basis,proposed.Date,value);
                proposed.Number=value;
                _loading=true;
                try { NumberBox.Text=value; }
                finally { _loading=false; }
            }
        }
        var command=SqlServerLetters.DraftCommand.Create(draft.Basis,proposed,Guid.NewGuid(),draft.Session);
        return command is null || await SubmitDraftAsync(command,0);
    }

    private async Task RunDraftHistoryAsync(bool undo)
    {
        var draft=_scopedDraft!;
        if(draft.Pending is not null || !EditorWriteAdmissionCurrent || _revisionConflict)return;
        if(SqlServerLetters.DraftCommand.Create(draft.Basis,DraftInput(),Guid.NewGuid(),draft.Session) is not null)
        {
            StatusText.Text="Сначала сохраните введённые изменения.";
            return;
        }
        var command=draft.History.CreateInverse(draft.Basis,undo,Guid.NewGuid());
        if(command is null)return;
        await SubmitDraftAsync(command,undo?-1:1);
    }

    private async Task<bool> SubmitDraftAsync(SqlServerLetters.DraftCommand command,int direction)
    {
        var draft=_scopedDraft!;
        if(draft.Pending is not null || !EditorWriteAdmissionCurrent)return false;
        var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
        var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(draft.Session,command.Intent.ProtocolEpoch!.Value,
            submitted=>Task.FromResult(SqlWriteExecutor.ExecutePrepared(_connectionString,submitted))));
        var pending=new PendingDraft(command,direction);
        draft.Pending=pending;RefreshDraftButtons();
        OrderedWriteGate.Ticket? ticket=null;
        try
        {
            ticket=draft.Order.Reserve();
            var ack=await queue.EnqueueScoped(prepared,ticket);
            if(!ack.RequiresScopedReconciliation(draft.Session,command.Intent))
            {
                if(!ack.Saved)
                {
                    draft.Pending=null;StatusText.Text="Запись отклонена. Откройте актуальную версию.";
                    _revisionConflict=true;RefreshDraftButtons();return false;
                }
                draft.Pending=pending with {Result=ack.ScopedResult};
            }
        }
        catch
        {
            ticket?.DiscardIfUnused();
            if(ticket is null || !ticket.HasQueueAdmission)draft.Pending=null;
            else StatusText.Text="Исход записи неизвестен. Сверьте её, не повторяйте.";
            throw;
        }
        finally {await queue.SealScopedAndDrainAsync();}
        return await ResolveDraftAsync();
    }

    private async Task<bool> ResolveDraftAsync()
    {
        var draft=_scopedDraft!;
        if(draft.Pending is not {} pending || !EditorWriteAdmissionCurrent)return false;
        var result=pending.Result??await Task.Run(()=>SqlWriteExecutor.ReconcileOwnedSchema32(_connectionString,
            pending.Command.FixtureNonce,pending.Command.Intent));
        if(SqlWriteReceipt.IsConfirmedNonApplication(draft.Session,pending.Command.Intent,result,journalOnly:true))
        {
            draft.Pending=null;RefreshDraftButtons();StatusText.Text="Запись не выполнена. Ввод сохранён в редакторе.";return false;
        }
        if(!SqlWriteReceipt.IsConfirmed(draft.Session,pending.Command.Intent,result))
        {
            StatusText.Text="Исход записи не подтверждён. Сохранить — сверить, не повторять.";
            return false;
        }
        // COMMIT is confirmed independently of the current native readback.
        // Never replay it if a peer superseded the terminal draft meanwhile.
        draft.Pending=pending with {Result=result};
        try
        {
            var confirmed=await pending.Command.ReadConfirmedAsync(_connectionString,result,draft.Session,default);
            if(!EditorWriteAdmissionCurrent)throw new SqlWriteDependencyException("Изменился владелец редактора.");
            draft.History.Accept(draft.Basis,confirmed,pending.Direction);
            draft.Basis=confirmed.Basis;
            _letter=confirmed.Basis.Document();
            draft.Pending=null;
            LoadLetter();
            return true;
        }
        catch(SqlWriteDependencyException)
        {
            draft.Pending=null;draft.History.Clear();_revisionConflict=true;
            RefreshDraftButtons();StatusText.Text="Запись подтверждена, но текущая версия изменилась. Откройте письмо заново.";
            return false;
        }
    }
}
