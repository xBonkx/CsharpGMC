using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

internal static class ScopedLetterEditorChecks
{
    private static void Check(bool test,string failure)
    {
        if(!test)throw new InvalidOperationException(failure);
    }
    private static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(value)));
    private static SqlServerLetters.DraftBasis Basis(LetterDocument document)
    {
        var raw=JsonSerializer.Serialize(document,LettersRules.Json);
        var key=new SqlServerLetters.CardKey(document.Id,2,9,12,9,12);
        var header=new SqlServerLetters.ObjectLetterHeader(document.Number,document.Date,document.Subject,document.Recipient,document.Status);
        var stamp=new DateTime(123456);
        return new("abcdef0123456789abcdef0123456789",new(Guid.NewGuid(),4,1,7),key,header,raw,stamp,stamp,
            [new(8,2,stamp,raw.Length*2L,Hash(raw))]);
    }
    internal static void Run()
    {
        // This is the real scoped window/formatting button and the command
        // factory used by Save, Ctrl+S and Close. No SQL or filesystem writes.
        var doc=new LetterDocument{Id=Guid.NewGuid(),ObjectId=9,ContractId=12,AgreementId=3,
            Date="25.12.2026",Number="25.12-01",Subject="  unchanged  ",Signer="  signed by  ",
            Sender=" sender ",Greeting=" greeting ",Recipient=" line 1\nline 2 ",Object=" object ",Body="plain"};
        var basis=Basis(doc);var session=Guid.NewGuid();
        var window=LetterEditorWindow.EditScopedDraft(basis,"plain","",new(),()=>false);
        LetterEditorWindow? foreign=null,numbered=null;
        try
        {
            var first=window.DraftInput();
            Check(SqlServerLetters.DraftCommand.Create(basis,first,Guid.NewGuid(),session) is null,
                "Unedited padded headers or plain body generated a write.");
            var box=(RichTextBox)window.FindName("BodyBox");
            var toolbar=(WrapPanel)window.FindName("FormattingBar");
            Check(!box.IsReadOnly && toolbar.Visibility==Visibility.Visible,"Eligible formatting was not reachable.");
            Check(((Button)window.FindName("CompanyButton")).Visibility==Visibility.Visible,
                "Bound draft company picker was not reachable.");
            box.Selection.Select(box.Document.ContentStart,box.Document.ContentEnd);
            ((Button)toolbar.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var changed=window.DraftInput();
            Check(changed.Body.StartsWith("xaml:",StringComparison.Ordinal) && LettersPdf.BodyText(changed.Body)=="plain",
                "Formatting-only input was lost.");
            Check(changed.Subject==doc.Subject && changed.Recipient==doc.Recipient && changed.Signer==doc.Signer &&
                changed.Object==doc.Object && changed.Sender==doc.Sender && changed.Greeting==doc.Greeting,
                "Formatting normalized an untouched header.");
            var command=SqlServerLetters.DraftCommand.Create(basis,changed,Guid.NewGuid(),session) ??
                throw new Exception("No draft command for the changed format.");
            var raw=JsonSerializer.Serialize(changed,LettersRules.Json);
            var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
                {GeneratedIdentity=SqlWriteGeneratedIds.Encode(command.Intent,basis.Nonce,[9L])};
            var next=basis with {Key=basis.Key with {Revision=3},Raw=raw,
                History=[..basis.History,new(9,3,basis.Updated,raw.Length*2L,Hash(raw))]};
            var confirmed=new SqlServerLetters.DraftCommand.Confirmed(command,new(SqlWriteExecutionState.ConfirmedApplied,receipt),next,9);
            var inverse=command.CreateInverse(session,confirmed,Guid.NewGuid());
            Check(inverse.Intent.Changes.Any(c=>c.Target.Field=="payload_digest" && c.Desired.MatchesNative(basis.Digest)),
                "Own inverse does not restore the exact original payload.");
            ((TextBox)window.FindName("SubjectBox")).Text="  new  ";
            var headerEdit=window.DraftInput();
            Check(headerEdit.Subject=="new" && headerEdit.Recipient==doc.Recipient && headerEdit.Body==changed.Body,
                "Editing one header disturbed another field.");

            // Fresh window has no local authorship evidence, even for this same
            // serialized string. The foreign body stays untouched and read-only.
            foreign=LetterEditorWindow.EditScopedDraft(next,"plain","",new(),()=>false);
            Check(((RichTextBox)foreign.FindName("BodyBox")).IsReadOnly &&
                ((WrapPanel)foreign.FindName("FormattingBar")).Visibility==Visibility.Collapsed,
                "Untrusted stored markup became editable.");
            ((TextBox)foreign.FindName("SubjectBox")).Text="new";
            Check(foreign.DraftInput().Body==changed.Body,"A header edit rewrote foreign rich text.");
            Check(((TextBox)window.FindName("NumberBox")).IsReadOnly && ((TextBox)window.FindName("DateBox")).IsReadOnly &&
                ((Button)window.FindName("NumberButton")).Visibility==Visibility.Collapsed,
                "Unproved native index exposed editable numbering.");
            var numbering=basis with {NumberingReady=true};
            numbered=LetterEditorWindow.EditScopedDraft(numbering,"plain","",new(),()=>false);
            var numberBox=(TextBox)numbered.FindName("NumberBox");
            var dateBox=(TextBox)numbered.FindName("DateBox");
            Check(!numberBox.IsReadOnly && !dateBox.IsReadOnly &&
                ((Button)numbered.FindName("NumberButton")).Visibility==Visibility.Visible,
                "Native numbering controls were not exposed.");
            numberBox.Text=" custom ";
            dateBox.Text="24.12.2026";
            var edited=numbered.DraftInput();
            Check(edited.Number=="custom" && edited.Date=="24.12.2026" && !edited.NumberAuto &&
                edited.Subject==doc.Subject && edited.Body==doc.Body,"Manual native numbering lost input or changed unrelated fields.");
            Check(SqlServerLetters.DraftCommand.Create(numbering,edited,Guid.NewGuid(),session) is {RequiresNumberAllocation:false},
                "Manual native numbering unexpectedly allocated a number.");
            Console.WriteLine("PASS scoped letter editor: exact no-op, format-only save, own inverse, foreign markup, native manual numbering.");
        }
        finally
        {
            // Close these offline check windows without invoking the normal
            // save-on-close dialog or starting any database work.
            var close=typeof(LetterEditorWindow).GetField("_closeApproved",BindingFlags.Instance|BindingFlags.NonPublic)!;
            foreach(var w in new[]{window,foreign,numbered})
                if(w is not null){close.SetValue(w,true);w.Close();}
        }
    }
}
