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
    private string? _scopedOpenRoot,_scopedAppendRoot;
    private bool EditorWriteAdmissionCurrent=>_scopedDraft is {} draft?
        !_closed && draft.Owner() && SqlRuntimeAdmission.GuidReaderReady:LegacyAdmissionCurrent;
    private bool ScopedNumberingCurrent=>_scopedDraft is {Basis.NumberingReady:true,Pending:null} &&
        EditorWriteAdmissionCurrent && !_revisionConflict;
    private bool ScopedFilesCurrent=>_scopedDraft is {Basis.FileMetadataReady:true,Pending:null} &&
        EditorWriteAdmissionCurrent && !_revisionConflict;
    private bool ScopedReadOnlyFilesCurrent=>ScopedHistoryCurrent && !_revisionConflict &&
        _scopedHistoryOnly is {View.FileMetadataReady:true};
    private bool ScopedOpenCurrent=>ScopedFilesCurrent || ScopedReadOnlyFilesCurrent;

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
    private SqlServerLetters.DraftBasis? _scanPreviewRefusedBasis;
    private static LetterAttachment[] ScanSources(LetterDocument document)=>document.Files.Where(f=>f.Kind=="Скан письма").ToArray();
    private bool ScopedScanMetadataReady=>_scopedDraft is {Basis.FileMetadataReady:true} draft &&
        !ReferenceEquals(_scanPreviewRefusedBasis,draft.Basis) && _scopedOpenRoot is not null &&
        ScanSources(_letter) is {Length:>0} scans && scans.All(LettersArchive.IsCanonicalOpenAttachment);
    private bool ScopedPreviewCurrent=>(_scopedDraft is {Pending:null} && !_revisionConflict && EditorWriteAdmissionCurrent) &&
        (ScanMode.IsChecked==true?ScopedScanMetadataReady:CanEditDraftBody);
    private bool _readOnlyTextPreviewReady,_readOnlyScanPreviewRefused;
    private bool ReadOnlyScanMetadataReady=>_scopedHistoryOnly is {View.FileMetadataReady:true} &&
        !_readOnlyScanPreviewRefused && _scopedOpenRoot is not null &&
        ScanSources(_letter) is {Length:>0} scans && scans.All(LettersArchive.IsCanonicalOpenAttachment);
    private bool ScopedReadOnlyPreviewCurrent=>ScopedHistoryCurrent && !_revisionConflict &&
        (ScanMode.IsChecked==true)==_letter.UseScan && (_letter.UseScan?ReadOnlyScanMetadataReady:_readOnlyTextPreviewReady);

    private void RefreshReadOnlyPreview()
    {
        if(_scopedHistoryOnly is null || _closed)return;
        bool available=!_letter.UseScan || ReadOnlyScanMetadataReady && ScanSources(_letter).All(file=>LettersArchive.HasExistingOpenAttachment(_scopedOpenRoot!,file));
        PreviewButton.IsEnabled=ScopedReadOnlyPreviewCurrent && available;
        PreviewButton.ToolTip=ScopedReadOnlyPreviewCurrent && available?
            (_letter.UseScan?"Предпросмотр сохранённых сканов (только просмотр, без записи).":"Предпросмотр сохранённого текста (только просмотр, без записи)."):
            (_letter.UseScan?"Не подтверждены оригиналы сканов или текущая версия письма.":"Не подтверждены формат текста или текущая версия письма.");
    }

    private void ConfigureReadOnlyPreview()
    {
        if(!ScopedHistoryCurrent)return;
        PreviewButton.Visibility=Visibility.Visible;
        ToolTipService.SetShowOnDisabled(PreviewButton,true);
        if(_letter.UseScan){RefreshReadOnlyPreview();return;}
        var body=_letter.Body;
        _readOnlyTextPreviewReady=!body.StartsWith("xaml:",StringComparison.Ordinal);
        RefreshReadOnlyPreview();
        if(_readOnlyTextPreviewReady)return;
        // Use the very same bounded safe text vocabulary as the editor and
        // renderer, but do not parse rich markup on the UI thread.
        async void Validate(object sender,RoutedEventArgs args)
        {
            Loaded-=Validate;
            bool safe=false;
            try{safe=await RunStaAsync(()=>ScopedLetterRichBody.TryDecode(body,out _));}
            catch(Exception){/* fail closed; opaque body stays read-only */}
            if(_closed || !ScopedHistoryCurrent || _letter.Body!=body)return;
            _readOnlyTextPreviewReady=safe;
            RefreshReadOnlyPreview();
        }
        Loaded+=Validate;
    }

    private static Dictionary<Guid,LettersArchive.VerifiedAttachment> HoldScanOriginals(string root,
        IReadOnlyList<LetterAttachment> scans,Func<LetterAttachment,LetterAttachment> confirm)
    {
        var held=new Dictionary<Guid,LettersArchive.VerifiedAttachment>();
        try
        {
            foreach(var scan in scans)
            {
                var original=confirm(scan);
                if(held.ContainsKey(original.Id))throw new SqlWriteDependencyException("Повторяющийся оригинал скана.");
                held.Add(original.Id,LettersArchive.OpenExistingVerifiedAttachment(root,original));
            }
            return held;
        }
        catch {foreach(var lease in held.Values)lease.Dispose();throw;}
    }

    private static void ConfirmHeldScanOriginals(string root,IReadOnlyList<LetterAttachment> scans,
        LetterDocument document,IReadOnlyDictionary<Guid,LettersArchive.VerifiedAttachment> held,Func<LetterAttachment,LetterAttachment> confirm)
    {
        var current=ScanSources(document);
        if(current.Length!=scans.Count || !scans.Zip(current).All(pair=>SameOpenFile(pair.First,pair.Second)))
            throw new SqlWriteDependencyException("Состав сканов изменился.");
        foreach(var file in current)held[file.Id].RequireCurrent(root,confirm(file));
    }

    internal async Task<string?> PrepareScopedPreviewAsync()
    {
        var draft=_scopedDraft;var history=_scopedHistoryOnly;
        bool readOnly=draft is null && history is not null;
        var before=draft?.Basis;var basis=before;bool scan=ScanMode.IsChecked==true;
        string? root=scan?_scopedOpenRoot:null,path=null;
        Dictionary<Guid,LettersArchive.VerifiedAttachment>? held=null;
        LetterAttachment[] scans=[];
        bool returned=false;
        bool ArchiveCurrent()=>!scan || root is not null && string.Equals(root,LettersWindow.ExistingArchiveRoot(),StringComparison.OrdinalIgnoreCase);
        bool Current()=>(readOnly?ScopedReadOnlyPreviewCurrent && ReferenceEquals(history,_scopedHistoryOnly):
            ScopedPreviewCurrent && draft is not null && ReferenceEquals(draft.Basis,basis)) &&
            (ScanMode.IsChecked==true)==scan && ArchiveCurrent();
        LetterAttachment Confirm(LetterAttachment file)=>readOnly?RequireCanonicalOpenFile(history!.View.ConfirmFile(file)):
            ConfirmScopedOpenFile(basis!,basis!,file);
        void Refresh(){if(readOnly)RefreshReadOnlyPreview();else RefreshDraftButtons();}
        if(!Current())
        {
            if(readOnly && scan && ScopedReadOnlyPreviewCurrent && !ArchiveCurrent()){_readOnlyScanPreviewRefused=true;Refresh();}
            return null;
        }
        try
        {
            if(scan)
            {
                var captured=readOnly?history!.View.ConfirmCurrentDocument(history.View):before!.Document();
                scans=ScanSources(captured);
                try
                {
                    held=await Task.Run(()=>HoldScanOriginals(root!,scans,Confirm));
                    if(!Current())return null;
                    // Both card modes share the held original verification and
                    // renderer. No dirty Save can precede a failed scan render.
                    captured.UseScan=true;
                    path=await RunStaAsync(()=>LettersPdf.CreateScopedScanPreview(captured,root!,held));
                }
                catch
                {
                    if(readOnly){_readOnlyScanPreviewRefused=true;Refresh();}
                    else if(ReferenceEquals(draft!.Basis,before)){_scanPreviewRefusedBasis=before;Refresh();}
                    throw;
                }
                if(!Current())return null;
            }
            // Preserve the writer's existing Save/refusal behavior: only a
            // native readback dependency refusal invalidates the current card.
            if(!readOnly)
            {
                if(!await TrySaveScopedDraftAsync())return null;
                basis=draft!.Basis;
                if(!Current())return null;
            }
            LetterDocument document;
            try
            {
                if(readOnly)
                {
                    // The writer remains disabled. Confirm the native card
                    // once, holding the verified scan leases during readback.
                    document=await history!.View.ReadCurrentDocumentAsync(_connectionString);
                }
                else
                {
                    // A confirmed Save already carries the authoritative native card.
                    // An unchanged Save had no SQL, so check only the current letter once.
                    if(ReferenceEquals(before,basis))
                    {
                        var card=await SqlServerLetters.ObjectLetterCardAsync(_connectionString,basis!.Nonce,basis.Cursor,
                            basis.Header with {Key=basis.Key},default);
                        if(!Current())return null;
                        if(card.Draft is not {} current || !basis.SameImage(current))
                            throw new SqlWriteDependencyException("Версия письма изменилась. Откройте карточку заново.");
                    }
                    document=basis!.Document();
                }
                if(!Current())return null;
                if(document.UseScan!=scan)throw new SqlWriteDependencyException("Версия письма изменилась. Откройте карточку заново.");
            }
            catch(SqlWriteDependencyException)
            {
                if(Current())_revisionConflict=true;
                Refresh();throw;
            }
            if(scan)
            {
                // The exact receipt/native readback must still describe the
                // very same ordered scan originals, not another revision/path.
                await Task.Run(()=>ConfirmHeldScanOriginals(root!,scans,document,held!,Confirm));
            }
            else path=await RunStaAsync(()=>LettersPdf.CreateScopedTextPreview(document));
            if(!Current())return null;
            returned=true;return path;
        }
        finally
        {
            if(held is not null)foreach(var lease in held.Values)lease.Dispose();
            if(!returned && path is not null)LettersPdf.DiscardScopedTextPreview(path);
        }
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
        _scopedAppendRoot=draft.Basis.FileAppendReady?LettersWindow.ExistingArchiveRoot():null;
        FileAddButton.Visibility=_scopedAppendRoot is not null?Visibility.Visible:Visibility.Collapsed;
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

    private void ConfigureReadOnlyAttachmentOpen()
    {
        if(!ScopedReadOnlyFilesCurrent)return;
        _scopedOpenRoot=_letter.Files.Any(LettersArchive.IsCanonicalOpenAttachment)?LettersWindow.ExistingArchiveRoot():null;
        if(_scopedOpenRoot is null)return;
        FileCommands.Visibility=FileOpenButton.Visibility=Visibility.Visible;
        FileCommands.IsEnabled=true;
        foreach(UIElement control in FileCommands.Children)
            if(control!=FileOpenButton){control.Visibility=Visibility.Collapsed;control.IsEnabled=false;}
        FilesGrid.CanUserSortColumns=false;
        FilesGrid.SelectionChanged+=(_,_)=>RefreshScopedOpenSelection();
        RefreshScopedOpenSelection();
    }

    private void RefreshScopedOpenSelection()
    {
        if(_scopedDraft is not null || _scopedHistoryOnly is not null)
            FileOpenButton.IsEnabled=_scopedOpenRoot is {} root && ScopedOpenCurrent &&
                SelectedFile is {} file && LettersArchive.HasExistingOpenAttachment(root,file) &&
                _letter.Files.Any(original=>ReferenceEquals(original,file));
    }

    private static LetterAttachment ScopedFile(LetterDocument document,Guid id)=>
        document.Files.SingleOrDefault(f=>f.Id==id)??throw new SqlWriteDependencyException("Original file not found.");

    private static bool SameOpenFile(LetterAttachment a,LetterAttachment b)=>SqlServerLetters.DraftAttachmentMatches(a,b);

    internal static LetterAttachment ConfirmScopedOpenFile(SqlServerLetters.DraftBasis before,
        SqlServerLetters.DraftBasis current,LetterAttachment selected)=>
        RequireCanonicalOpenFile(SqlServerLetters.ConfirmDraftAttachment(before,current,selected));

    private static LetterAttachment RequireCanonicalOpenFile(LetterAttachment file)=>LettersArchive.IsCanonicalOpenAttachment(file)
        ? file:throw new SqlWriteDependencyException("Не подтверждён оригинал вложения.");

    internal sealed class PreparedScopedOpenFile(LettersArchive.VerifiedAttachment held,LetterAttachment file,
        string root,Func<bool> current) : IDisposable
    {
        internal string? CurrentPath()=>current() ? held.RequireCurrent(root,file):null;
        public void Dispose()=>held.Dispose();
    }

    private async Task OpenScopedFileAsync(LetterAttachment selected)
    {
        using var prepared=await PrepareScopedOpenFileAsync(selected);
        if(prepared?.CurrentPath() is {} path)OpenPath(path);
    }

    internal async Task<PreparedScopedOpenFile?> PrepareScopedOpenFileAsync(LetterAttachment selected)
    {
        var draft=_scopedDraft;var basis=draft?.Basis;var history=_scopedHistoryOnly;
        if(!ScopedOpenCurrent || _scopedOpenRoot is not {} root || (basis is null && history is null))return null;
        // Freeze the selected row before the worker; never read editable WPF
        // controls or the mutable attachment from a worker thread.
        var captured=new LetterAttachment{Id=selected.Id,Title=selected.Title,Kind=selected.Kind,
            Path=selected.Path,Pages=selected.Pages,Sha256=selected.Sha256,Included=selected.Included};
        bool Current()=>ScopedOpenCurrent && (basis is {} retained?
            ReferenceEquals(_scopedDraft,draft) && ReferenceEquals(draft!.Basis,retained) &&
            _letter.Id==retained.Key.LetterId && _letter.Revision==retained.Key.Revision &&
            _letter.ObjectId==retained.Key.BoundObject && _letter.ContractId==retained.Key.BoundContract:
            ReferenceEquals(history,_scopedHistoryOnly) && ScopedReadOnlyFilesCurrent) &&
            ReferenceEquals(SelectedFile,selected) && _letter.Files.Any(original=>ReferenceEquals(original,selected)) && SameOpenFile(selected,captured);
        void RefreshOpen()
        {
            if(draft is not null)RefreshScopedFileButtons();
            else {_scopedOpenRoot=null;RefreshScopedOpenSelection();}
        }
        bool RootCurrent()
        {
            if(string.Equals(root,LettersWindow.ExistingArchiveRoot(),StringComparison.OrdinalIgnoreCase))return true;
            RefreshOpen();
            throw new System.IO.IOException("Корень архива изменился. Откройте карточку заново.");
        }
        if(!Current() || !RootCurrent())return null;
        var verified=await Task.Run(()=>
        {
            var original=basis is {} retained?ConfirmScopedOpenFile(retained,retained,captured):RequireCanonicalOpenFile(history!.View.ConfirmFile(captured));
            return LettersArchive.OpenExistingVerifiedAttachment(root,original);
        });
        bool retainedLease=false;
        try
        {
            if(!Current() || !RootCurrent())return null;
            // Same addressed native snapshot and exact original-file proof
            // for editor and read-only card. Keep the verified read lease.
            LetterAttachment current;
            try
            {
                current=RequireCanonicalOpenFile(basis is {} writable?
                    await SqlServerLetters.ReadCurrentDraftAttachmentAsync(_connectionString,writable,captured):
                    await history!.View.ReadCurrentFileAsync(_connectionString,captured));
            }
            catch(SqlWriteDependencyException)
            {
                if(Current())_revisionConflict=true;
                RefreshOpen();
                throw;
            }
            if(!Current() || !RootCurrent())return null;
            var prepared=new PreparedScopedOpenFile(verified,current,root,()=>Current() && RootCurrent());
            retainedLease=true;
            return prepared;
        }
        finally {if(!retainedLease)verified.Dispose();}
    }

    // PromptDialog.Value trims for a new title. A confirmation of the
    // unchanged displayed value must retain the exact stored original.
    internal static string ScopedFileTitleInput(string original,string initialDisplay,string raw,string trimmed)=>
        raw==initialDisplay?original:trimmed;

    private void RefreshDraftButtons()
    {
        if(_scopedDraft is not {} draft)return;
        FileAddButton.IsEnabled=ScopedFilesCurrent && SqlServerLetters.DraftCommand.CanAppendFile(draft.Basis,_letter.Files.Count) && _scopedAppendRoot is not null;
        if(_draftUndo is not null)_draftUndo.IsEnabled=draft.Pending is null && !_revisionConflict && draft.History.CanUndo;
        if(_draftRedo is not null)_draftRedo.IsEnabled=draft.Pending is null && !_revisionConflict && draft.History.CanRedo;
        bool scan=ScanMode.IsChecked==true;
        bool available=!scan || ScopedScanMetadataReady && ScanSources(_letter).All(file=>LettersArchive.HasExistingOpenAttachment(_scopedOpenRoot!,file));
        PreviewButton.IsEnabled=ScopedPreviewCurrent && available;
        PreviewButton.ToolTip=scan?!available?"Оригиналы скана не подтверждены. Проверьте архив и откройте черновик заново.":
            !ScopedPreviewCurrent?"Сначала подтвердите текущий черновик.":"Предпросмотр сохранённых сканов (без выпуска и отправки).":
            !CanEditDraftBody?"Формат текста не поддерживается безопасным предпросмотром.":!ScopedPreviewCurrent?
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
                    draft.Pending=null;command.ReleaseFileAppendLease();StatusText.Text=command.AppendsFile?
                        "Запись отклонена. Файл сохранён в архиве; проверьте актуальную версию.":"Запись отклонена. Откройте актуальную версию.";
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
            draft.Pending=null;pending.Command.ReleaseFileAppendLease();RefreshDraftButtons();StatusText.Text=pending.Command.AppendsFile?
                "Вложение не записано в SQL. Исходный файл сохранён в архиве.":"Запись не выполнена. Ввод сохранён в редакторе.";return false;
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
            pending.Command.ReleaseFileAppendLease();
            LoadLetter();
            return true;
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException || pending.Command.AppendsFile && (ex is System.IO.IOException or UnauthorizedAccessException))
        {
            draft.Pending=null;pending.Command.ReleaseFileAppendLease();draft.History.Clear();_revisionConflict=true;
            RefreshDraftButtons();StatusText.Text=pending.Command.AppendsFile?
                "Запись вложения подтверждена. Текущее письмо или архив изменились; откройте письмо заново, не добавляйте повторно.":
                "Запись подтверждена, но текущая версия изменилась. Откройте письмо заново.";
            return false;
        }
    }
}
