using System.IO;
using Microsoft.Win32;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class LetterEditorWindow
{
    // One ordinary PDF attachment through the existing button, without
    // touching unsaved editor fields or invoking any legacy Save/constructor.
    private async Task AddScopedDraftPdfAsync()
    {
        if(_scopedDraft is not {} draft || !ScopedFilesCurrent || !SqlServerLetters.DraftCommand.CanAppendFile(draft.Basis,_letter.Files.Count) ||
            _scopedAppendRoot is not {} root)return;
        var basis=draft.Basis;
        bool Current()=>ScopedFilesCurrent && ReferenceEquals(basis,draft.Basis) &&
            EditorWriteAdmissionCurrent && string.Equals(root,LettersWindow.ExistingArchiveRoot(),StringComparison.OrdinalIgnoreCase);
        if(!Current())return;
        if(SqlServerLetters.DraftCommand.Create(basis,DraftInput(),Guid.NewGuid(),draft.Session) is not null)
        {
            StatusText.Text="Сначала сохраните изменения черновика.";
            return;
        }
        var picker=new OpenFileDialog{Title="Добавить одно вложение PDF",Filter="Документы PDF|*.pdf",Multiselect=false,CheckFileExists=true};
        // Cancellation is before file publication and before any SQL write.
        if(picker.ShowDialog(this)!=true || !Current())return;
        var frozen=basis.Document();var selected=picker.FileName;
        var published=await RunStaAsync(()=>LettersArchive.PublishScopedPdf(root,frozen,selected));
        SqlServerLetters.DraftCommand? command=null;
        try
        {
            if(!Current())throw new SqlWriteDependencyException("Владелец или архив черновика изменился.");
            command=SqlServerLetters.DraftCommand.CreateFileAppend(basis,published,Guid.NewGuid(),draft.Session);
            if(await SubmitDraftAsync(command,0))
                StatusText.Text="Вложение сохранено в черновике. История обновлена.";
            else if(ReferenceEquals(draft.Pending?.Command,command))
                StatusText.Text="Исход записи неизвестен. Исходный файл сохранён. Нажмите Сохранить для сверки, не добавляйте повторно.";
        }
        catch(Exception ex)
        {
            throw new IOException("Исходный файл сохранён: "+published.Path+
                (command is not null&&ReferenceEquals(draft.Pending?.Command,command)
                    ?"\nИсход записи не повторять; Сохранить — сверить.":"\nПроверьте актуальную версию черновика."),ex);
        }
        finally
        {
            // After admission, ownership belongs to the existing pending
            // command. Only terminal reconciliation/close may release it.
            if(command is null||!ReferenceEquals(draft.Pending?.Command,command))published.Dispose();
        }
    }
}
