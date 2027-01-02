using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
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
    private static string Text(FlowDocument d)=>new TextRange(d.ContentStart,d.ContentEnd).Text;
    private static string Xaml(string xml)=>"xaml:"+Convert.ToBase64String(Encoding.UTF8.GetBytes(xml));
    private static IEnumerable<Run> Runs(InlineCollection inlines)
    {
        foreach(var inline in inlines)
        {
            if(inline is Run run)yield return run;
            else if(inline is Span span)
                foreach(var nested in Runs(span.Inlines))yield return nested;
        }
    }
    private static void CloseOffline(LetterEditorWindow w)
    {
        typeof(LetterEditorWindow).GetField("_closeApproved",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(w,true);
        w.Close();
    }
    // Real local read-only archive seam, not an external PDF viewer. All test
    // storage is an exact new private directory; no archive constructor or DB.
    private static void CheckScopedOpenAttachment(LetterDocument source)
    {
        static void Refuse<T>(Action action,string failure) where T:Exception
        {
            try {action();}
            catch(T){return;}
            throw new InvalidOperationException(failure);
        }

        var sourceFile=source.Files.Single();
        var bytes=Encoding.UTF8.GetBytes("%PDF-1.4\n% scoped attachment check\n");
        sourceFile.Sha256=Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var basis=Basis(source) with {FileMetadataReady=true,FileOrderReady=true};
        var selected=basis.Document().Files.Single();
        var exact=LetterEditorWindow.ConfirmScopedOpenFile(basis,basis,selected);
        Check(exact.Id==selected.Id&&exact.Path==selected.Path&&exact.Sha256==selected.Sha256,
            "The exact GUID attachment did not remain bound to its native draft.");
        Refuse<SqlWriteDependencyException>(()=>LetterEditorWindow.ConfirmScopedOpenFile(basis,
            basis with {Key=basis.Key with {Revision=basis.Key.Revision+1}},selected),"Peer revision admitted an old attachment.");
        Refuse<SqlWriteDependencyException>(()=>LetterEditorWindow.ConfirmScopedOpenFile(basis,
            basis with {Key=basis.Key with {BoundContract=99}},selected),"Foreign contract admitted an attachment.");
        Refuse<SqlWriteDependencyException>(()=>LetterEditorWindow.ConfirmScopedOpenFile(basis,
            basis with {FileMetadataReady=false},selected),"Unproved metadata admitted an attachment.");
        var other=basis.Document().Files.Single();other.Path=$"files/{Guid.NewGuid():N}.pdf";
        Refuse<SqlWriteDependencyException>(()=>LetterEditorWindow.ConfirmScopedOpenFile(basis,basis,other),
            "Wrong path for the same GUID admitted an attachment.");
        other=basis.Document().Files.Single();other.Sha256=new string('b',64);
        Refuse<SqlWriteDependencyException>(()=>LetterEditorWindow.ConfirmScopedOpenFile(basis,basis,other),
            "Wrong digest admitted the attachment.");
        other=basis.Document().Files.Single();other.Id=Guid.NewGuid();
        Refuse<SqlWriteDependencyException>(()=>LetterEditorWindow.ConfirmScopedOpenFile(basis,basis,other),
            "A different GUID was opened.");

        var parent=GmcSmeta.Core.Isolation.IsolatedProfile.LocalData;
        var root=GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(Path.Combine(parent,"GmcScopedLetterOpen-"+Guid.NewGuid().ToString("N")));
        Check(GmcSmeta.Core.Isolation.IsolatedProfile.IsWithin(parent,root)&&!Directory.Exists(root),
            "Scoped attachment fixture was not a new owned test directory.");
        Refuse<DirectoryNotFoundException>(()=>LettersArchive.RequireExistingOpenRoot(root),
            "Unknown archive root became usable.");
        Check(!Directory.Exists(root),"Opening an absent archive created directories.");
        var files=Path.Combine(root,"files");var path=Path.Combine(files,selected.Id.ToString("N")+".pdf");
        Directory.CreateDirectory(files);
        try
        {
            var known=LettersArchive.RequireExistingOpenRoot(root);
            Check(!LettersArchive.HasExistingOpenAttachment(known,selected),"Missing file became openable.");
            File.WriteAllBytes(path,bytes);
            Check(LettersArchive.HasExistingOpenAttachment(known,selected),"Exact existing PDF was not openable.");
            using(var verified=LettersArchive.OpenExistingVerifiedAttachment(known,exact))
            {
                Check(verified.RequireCurrent(known,selected)==path,
                    "Protected Open did not resolve the actual existing original.");
                Refuse<IOException>(()=>{using var denied=File.Open(path,FileMode.Open,FileAccess.Write,FileShare.ReadWrite);},
                    "Hash-verified attachment's held handle allowed a competing write.");
                Refuse<InvalidDataException>(()=>verified.RequireCurrent(Path.Combine(root,"other"),selected),
                    "A changed archive root was accepted after verification.");
                Refuse<InvalidDataException>(()=>verified.RequireCurrent(known,other),
                    "A changed file GUID was accepted after verification.");
            }
            Check(File.ReadAllBytes(path).SequenceEqual(bytes),"Protected Open changed archive bytes.");

            var wrong=basis.Document().Files.Single();wrong.Path=$"files/{wrong.Id:N}.exe";
            Check(!LettersArchive.HasExistingOpenAttachment(known,wrong),"Executable path enabled as an original.");
            Refuse<InvalidDataException>(()=>{using var unused=LettersArchive.OpenExistingVerifiedAttachment(known,wrong);},
                "Non-document shell target was accepted.");
            Refuse<InvalidOperationException>(()=>LettersArchive.RequireExistingOpenRoot(Path.Combine(files,"..")),
                "Redirected/aliased archive root was accepted.");
            File.WriteAllText(path,"changed");
            Refuse<InvalidDataException>(()=>{using var unused=LettersArchive.OpenExistingVerifiedAttachment(known,selected);},
                "A modified archive file was opened with the old hash.");
        }
        finally
        {
            // Non-recursive cleanup of this exact new fixture only.
            if(File.Exists(path))File.Delete(path);
            if(Directory.Exists(files))Directory.Delete(files);
            if(Directory.Exists(root))Directory.Delete(root);
        }
        Console.WriteLine("PASS GUID attachment Open read-only seam: exact owner/GUID/path/hash, existing root, held read-only file and refusal.");
    }

    private static void CheckScopedTextPreview(LetterDocument source,LetterDocument rich)
    {
        var paths=new List<string>();
        try
        {
            foreach(var input in new[]{source,rich})
            {
                var doc=JsonSerializer.Deserialize<LetterDocument>(JsonSerializer.Serialize(input,LettersRules.Json),LettersRules.Json)!;
                var id=Guid.NewGuid();doc.Files.Add(new(){Id=id,Title="metadata only, no original file",Path=$"files/{id:N}.pdf",Pages=2,Sha256=new string('a',64)});
                var raw=JsonSerializer.Serialize(doc,LettersRules.Json);
                var path=LettersPdf.CreateScopedTextPreview(doc);paths.Add(path);
                using(var pdf=PdfSharp.Pdf.IO.PdfReader.Open(path,PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import))
                    Check(pdf.PageCount>0&&pdf.Info.Title==doc.Subject,"Scoped preview PDF did not contain exact current draft title/pages.");
                Check(raw==JsonSerializer.Serialize(doc,LettersRules.Json)&&doc.Releases.Count==0&&doc.Sent is null,
                    "Text preview changed letter or created a release.");
            }
            Check(paths.Distinct(StringComparer.OrdinalIgnoreCase).Count()==2,"Two previews reused/overwrote a shared file.");
            var unsupported=JsonSerializer.Deserialize<LetterDocument>(JsonSerializer.Serialize(source,LettersRules.Json),LettersRules.Json)!;
            unsupported.UseScan=true;
            try {paths.Add(LettersPdf.CreateScopedTextPreview(unsupported));throw new Exception("Scan preview became accessible.");}
            catch(InvalidOperationException) { }
            unsupported.UseScan=false;unsupported.Body=Xaml("<ObjectDataProvider xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" ObjectType=\"System.Diagnostics.Process\"/>");
            try {paths.Add(LettersPdf.CreateScopedTextPreview(unsupported));throw new Exception("Unsafe XAML preview became accessible.");}
            catch(InvalidOperationException) { }
            Console.WriteLine("PASS scoped safe text preview PDFs: plain/rich, distinct private files, no archive/content access/release, scan/unsafe XAML refused.");
        }
        finally {foreach(var path in paths)LettersPdf.DiscardScopedTextPreview(path);}
    }

    private static void CheckScopedScanPreview(LetterDocument source)
    {
        var root=GmcSmeta.Core.Isolation.IsolatedArchivePaths.CreateTemporaryDirectory("gmc-scan-archive-check-");
        var originals=Path.Combine(root,"files");Directory.CreateDirectory(originals);
        var paths=new List<string>();var preview=new List<string>();var held=new Dictionary<Guid,LettersArchive.VerifiedAttachment>();
        var doc=JsonSerializer.Deserialize<LetterDocument>(JsonSerializer.Serialize(source,LettersRules.Json),LettersRules.Json)!;
        doc.UseScan=true;doc.Files.Clear();
        LetterAttachment AddPdf(params PdfSharp.PageSize[] sizes)
        {
            var id=Guid.NewGuid();var relative=$"files/{id:N}.pdf";var path=Path.Combine(originals,id.ToString("N")+".pdf");paths.Add(path);
            using(var pdf=new PdfSharp.Pdf.PdfDocument())
            {foreach(var size in sizes)pdf.AddPage().Size=size;pdf.Save(path);}
            var file=new LetterAttachment{Id=id,Title="scan synthetic",Kind="Скан письма",Path=relative,Pages=sizes.Length,
                Sha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant()};
            doc.Files.Add(file);held.Add(id,LettersArchive.OpenExistingVerifiedAttachment(root,file));return file;
        }
        try
        {
            var a=AddPdf(PdfSharp.PageSize.A5);
            var first=LettersPdf.CreateScopedScanPreview(doc,root,held);preview.Add(first);
            Check(File.ReadAllBytes(first).SequenceEqual(File.ReadAllBytes(paths[0])),"One PDF scan preview did not preserve original verified bytes.");
            try {using var denied=File.Open(paths[0],FileMode.Open,FileAccess.Write,FileShare.ReadWrite);throw new Exception("Held scan original was writable.");}
            catch(IOException) { }
            var b=AddPdf(PdfSharp.PageSize.A4,PdfSharp.PageSize.Letter);
            var id=Guid.NewGuid();var png=Path.Combine(originals,id.ToString("N")+".png");paths.Add(png);
            var pixels=Enumerable.Repeat((byte)255,4*8*8).ToArray();
            var bitmap=System.Windows.Media.Imaging.BitmapSource.Create(8,8,96,96,System.Windows.Media.PixelFormats.Bgra32,null,pixels,32);
            var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using(var output=File.Open(png,FileMode.CreateNew,FileAccess.Write))encoder.Save(output);
            var image=new LetterAttachment{Id=id,Kind="Скан письма",Title="synthetic image",Path=$"files/{id:N}.png",Pages=1,
                Sha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(png))).ToLowerInvariant()};
            doc.Files.Add(image);held.Add(id,LettersArchive.OpenExistingVerifiedAttachment(root,image));
            var raw=JsonSerializer.Serialize(doc,LettersRules.Json);
            try {preview.Add(LettersPdf.CreateScopedScanPreview(doc,root,new Dictionary<Guid,LettersArchive.VerifiedAttachment>{{a.Id,held[a.Id]}}));throw new Exception("Missing scan lease accepted.");}
            catch(InvalidDataException) { }
            var merged=LettersPdf.CreateScopedScanPreview(doc,root,held);preview.Add(merged);
            using(var output=PdfSharp.Pdf.IO.PdfReader.Open(merged,PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import))
            using(var firstOriginal=PdfSharp.Pdf.IO.PdfReader.Open(paths[0],PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import))
            using(var secondOriginal=PdfSharp.Pdf.IO.PdfReader.Open(paths[1],PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import))
            {
                Check(output.PageCount==4&&output.Pages[0].Width==firstOriginal.Pages[0].Width&&
                    output.Pages[1].Width==secondOriginal.Pages[0].Width&&output.Pages[2].Width==secondOriginal.Pages[1].Width,
                    "Scan PDF/image merge lost native physical order/page counts.");
            }
            Check(doc.Files.Zip(paths).All(pair=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(pair.Second))).Equals(pair.First.Sha256,StringComparison.OrdinalIgnoreCase))&&
                JsonSerializer.Serialize(doc,LettersRules.Json)==raw&&!Directory.Exists(Path.Combine(root,"exports"))&&preview.Distinct().Count()==2,
                "Scan preview changed originals/payload, reused a preview, or created shared exports.");
            var wrong=JsonSerializer.Deserialize<LetterDocument>(raw,LettersRules.Json)!;wrong.Files[0].Sha256=new string('b',64);
            try {preview.Add(LettersPdf.CreateScopedScanPreview(wrong,root,held));throw new Exception("Changed scan hash accepted through held handle.");}
            catch(InvalidDataException) { }
            Console.WriteLine("PASS scoped scan preview: held one-PDF exact bytes, ordered PDF/image merge, missing/changed lease refusal, originals and archive unchanged.");
        }
        finally
        {
            foreach(var lease in held.Values)lease.Dispose();foreach(var path in preview)LettersPdf.DiscardScopedTextPreview(path);
            foreach(var path in paths)if(File.Exists(path))File.Delete(path);
            if(Directory.Exists(originals))Directory.Delete(originals);if(Directory.Exists(root))Directory.Delete(root);
        }
    }

    private static void CheckActualWpfVocabulary()
    {
        var rich=new FlowDocument();
        var p=new Paragraph{TextAlignment=TextAlignment.Center,Margin=new Thickness(0,2,0,5)};
        p.Inlines.Add(new Bold(new Run("bold")));
        p.Inlines.Add(new Run(" "));
        p.Inlines.Add(new Italic(new Run("italic")));
        p.Inlines.Add(new LineBreak());
        p.Inlines.Add(new Underline(new Run("underlined")));
        rich.Blocks.Add(p);
        var list=new System.Windows.Documents.List{MarkerStyle=TextMarkerStyle.Decimal,StartIndex=3};
        list.ListItems.Add(new ListItem(new Paragraph(new Run("list body"))));
        rich.Blocks.Add(list);
        var encoded=LettersPdf.SaveBody(rich);
        Check(ScopedLetterRichBody.TryDecode(encoded,out var decoded),"Actual WPF serializer vocabulary was refused.");
        Check(Text(rich)==Text(decoded!),"Safe WPF reconstruction changed content or line breaks.");
        var reconstructed=decoded!.Blocks.OfType<Paragraph>().Single();
        var runs=Runs(reconstructed.Inlines).ToArray();
        Check(reconstructed.TextAlignment==TextAlignment.Center &&
            reconstructed.Margin==new Thickness(0,2,0,5) &&
            runs.Single(r=>r.Text=="bold").FontWeight==FontWeights.Bold &&
            runs.Single(r=>r.Text=="italic").FontStyle==FontStyles.Italic,
            "Safe WPF reconstruction lost alignment or text styles.");
        bool Underlined(Inline inline)
        {
            for(Inline? current=inline;current is not null;current=current.Parent as Inline)
                if(current.TextDecorations?.Any(x=>x.Location==TextDecorationLocation.Underline)==true)return true;
            return false;
        }
        Check(Underlined(runs.Single(r=>r.Text=="underlined")),"Safe WPF reconstruction lost underlining.");
        var parsedList=decoded.Blocks.OfType<System.Windows.Documents.List>().Single();
        Check(parsedList.MarkerStyle==TextMarkerStyle.Decimal && parsedList.StartIndex==3 &&
            parsedList.ListItems.Count==1,"Safe WPF reconstruction lost list semantics.");
        Check(ScopedLetterRichBody.TryDecode(LettersPdf.SaveBody(decoded),out var twice) &&
            Text(twice)==Text(decoded),"Safe reconstruction cannot be saved and reopened again.");
    }
    private static void CheckOpaqueBodies(SqlServerLetters.DraftBasis basis)
    {
        const string prefix="<Section xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xml:space=\"preserve\">";
        var opaque=new[]
        {
            "xaml:invalid base64",
            Xaml(prefix+"<Paragraph></Section>"),
            Xaml("<!DOCTYPE Section [<!ENTITY bad SYSTEM 'file:///does-not-exist'>]>"+prefix+"<Paragraph>&bad;</Paragraph></Section>"),
            Xaml(prefix+"<Paragraph><Run Text=\"{Binding Path=DataContext}\"/></Paragraph></Section>"),
            Xaml(prefix+"<Paragraph FontFamily=\"https://example.invalid/font#Remote\"><Run>text</Run></Paragraph></Section>"),
            Xaml(prefix+"<Paragraph FontFamily=\"../font.ttf#Local\"><Run>text</Run></Paragraph></Section>"),
            Xaml(prefix+"<Paragraph Foreground=\"{StaticResource Brush}\">text</Paragraph></Section>"),
            Xaml(prefix+"<Paragraph><Hyperlink NavigateUri=\"https://example.invalid\">text</Hyperlink></Paragraph></Section>"),
            Xaml(prefix+"<Section.Resources><Run>resource</Run></Section.Resources><Paragraph>text</Paragraph></Section>"),
            Xaml(prefix+"<ObjectDataProvider ObjectType=\"System.Diagnostics.Process\"/><Paragraph>text</Paragraph></Section>"),
            Xaml(prefix+"<Paragraph xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" x:Class=\"Bad\">text</Paragraph></Section>"),
            Xaml(prefix+"<Paragraph xmlns=\"clr-namespace:System;assembly=mscorlib\">text</Paragraph></Section>"),
            Xaml(prefix+"<Paragraph><Run Text=\"okay\" Tag=\"unexpected\"/></Paragraph></Section>"),
            Xaml(prefix+string.Concat(Enumerable.Repeat("<Section>",60))+"<Paragraph>deep</Paragraph>"+
                string.Concat(Enumerable.Repeat("</Section>",60))+"</Section>")
        };
        var literal=Xaml(prefix+"<Paragraph><Run Text=\"{}{Binding literal}\"/><Run>{StaticResource literal}</Run></Paragraph></Section>");
        Check(ScopedLetterRichBody.TryDecode(literal,out var literalBody) &&
            Text(literalBody).Contains("{Binding literal}{StaticResource literal}"),"Escaped and element-text braces did not remain literal.");
        Check(!ScopedLetterRichBody.TryDecode("xaml:"+new string('A',1_000_000),out _),"Oversized encoded body was admitted.");
        var tooMany=Xaml(prefix+"<Paragraph>"+string.Concat(Enumerable.Repeat("<Run>x</Run>",20_001))+"</Paragraph></Section>");
        Check(!ScopedLetterRichBody.TryDecode(tooMany,out _),"Oversized XML node count was admitted.");
        foreach(var body in opaque)
        {
            Check(!ScopedLetterRichBody.TryDecode(body,out _),"Unsupported/malicious stored XML was activated.");
            var doc=basis.Document();doc.Body=body;
            var original=Basis(doc);
            var view=LetterEditorWindow.EditScopedDraft(original,LettersPdf.SnapshotBodyText(body),"",new(),()=>false);
            try
            {
                Check(((RichTextBox)view.FindName("BodyBox")).IsReadOnly &&
                    ((WrapPanel)view.FindName("FormattingBar")).Visibility==Visibility.Collapsed,
                    "Unrecognized stored body was editable.");
                ((TextBox)view.FindName("SubjectBox")).Text="changed header";
                Check(view.DraftInput().Body==body,"Header edit rewrote opaque native body.");
            }
            finally{CloseOffline(view);}
        }
    }
    private static void CheckHistoryOnlySnapshot(SqlServerLetters.DraftBasis basis)
    {
        var snapshot=basis.Document();
        var history=SqlServerLetters.ReadOnlyDraftHistory.Create(basis,snapshot);
        // No live runtime grant here: the actual snapshot UI must not gain
        // any editor command, and an unavailable owner cannot open a modal.
        var window=LetterEditorWindow.ViewHistorySnapshot(snapshot,LettersPdf.SnapshotBodyText(snapshot.Body),
            "must-not-open-connection",history,()=>false);
        try
        {
            Check((bool)typeof(LetterEditorWindow).GetProperty("SnapshotOnly",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(window)! &&
                typeof(LetterEditorWindow).GetField("_scopedDraft",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(window) is null,
                "Reader-only history snapshot acquired a draft writer.");
            foreach(UIElement action in ((WrapPanel)window.FindName("EditorActions")).Children)
                if(!ReferenceEquals(action,window.FindName("CloseButton")))
                    Check(action.Visibility==Visibility.Collapsed&&!action.IsEnabled,"Revoked history owner acquired an action.");
            Check(((RichTextBox)window.FindName("BodyBox")).IsReadOnly &&
                ((TextBox)window.FindName("SubjectBox")).IsReadOnly &&
                ((Button)window.FindName("NumberButton")).Visibility==Visibility.Collapsed &&
                ((WrapPanel)window.FindName("FileCommands")).Visibility==Visibility.Collapsed,
                "Snapshot became writable through a history-only capability.");
            ((Button)window.FindName("HistoryButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var latest=history.ReadVersionAsync("must-not-open-connection",history.History.Single(h=>h.Revision==basis.Key.Revision),default)
                .GetAwaiter().GetResult();
            Check(latest.Snapshot.Id==snapshot.Id&&latest.Revision==snapshot.Revision&&
                LetterEditorWindow.HistoryDetails(latest).Contains(snapshot.Body),
                "Read-only history did not use the exact retained revision.");
        }
        finally{CloseOffline(window);}
    }

    private static void CheckSendingMetadataDialog()
    {
        const string initialDate="25.12.2026", initialRecipient="Initial recipient";
        var owner=new Window {Title="Detached sending metadata check",Width=300,Height=180,ShowInTaskbar=false};
        IEnumerable<T> Walk<T>(DependencyObject root) where T:DependencyObject
        {
            if(root is T found)yield return found;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
                foreach(var child in Walk<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
        }
        try
        {
            owner.Show();
            foreach(var (name,day,channelIndex,destination,warning) in new (string Name,string Day,int Channel,string Destination,string? Warning)[]
            {
                ("invalid date","31.02.2026",0,"Recipient","Дата должна быть в формате ДД.ММ.ГГГГ."),
                ("blank recipient","03.04.2026",0,"   ","Укажите способ отправки и получателя."),
                ("missing channel","03.04.2026",-1,"Recipient","Укажите способ отправки и получателя."),
                ("valid"," 03.04.2026 ",1,"  Exact recipient  ",null)
            })
            {
                // Only the real metadata modal, never the outer Build/MarkSent flow.
                var (dialog,accepted)=LetterEditorWindow.CreateSendingDialog(owner,initialDate,initialRecipient);
                dialog.ShowInTaskbar=false;
                string phase="show",warningText="";
                bool warned=false;
                Exception? failure=null;
                TextBox[]? inputs=null;
                ComboBox? channel=null;
                var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
                timer.Tick+=(_,_)=>
                {
                    var prompt=Application.Current.Windows.OfType<Window>().SingleOrDefault(w=>w.IsVisible&&ReferenceEquals(w.Owner,dialog));
                    if(prompt is null)return;
                    var content=Walk<TextBlock>(prompt).Select(t=>t.Text).ToArray();
                    warningText=string.Join(" | ",content);
                    phase="owned warning "+warningText;
                    try
                    {
                        Check(!warned&&prompt.Title==dialog.Title&&warning is not null&&content.Contains(warning),
                            "Unexpected own metadata warning: "+warningText);
                        warned=true;
                        Walk<Button>(prompt).Single(b=>b.IsDefault).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    catch(Exception ex){failure=ex;prompt.DialogResult=false;}
                };
                dialog.Loaded+=(_,_)=>dialog.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>
                {
                    try
                    {
                        phase="edit";
                        var form=(StackPanel)dialog.Content;
                        inputs=form.Children.OfType<TextBox>().ToArray();channel=form.Children.OfType<ComboBox>().Single();
                        Check(inputs.Length==2&&inputs[0].Text==initialDate&&inputs[1].Text==initialRecipient&&
                            channel.SelectedIndex==0&&accepted() is null,"Metadata modal defaults changed or already published a result.");
                        inputs[0].Text=day;inputs[1].Text=destination;channel.SelectedIndex=channelIndex;
                        Check(inputs[0].Text==day&&inputs[1].Text==destination&&channel.SelectedIndex==channelIndex,
                            "Metadata draft did not match test inputs.");
                        var confirm=Walk<Button>(dialog).Single(b=>Equals(b.Content,"Отметить отправленным"));
                        Check(!confirm.IsDefault,"Sending status must still require explicit confirmation.");
                        phase="confirm";
                        timer.Start();
                        try{confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
                        finally{timer.Stop();}
                        phase="confirm returned";
                        if(failure is not null)throw new InvalidOperationException("Owned metadata warning mismatch: "+warningText,failure);
                        if(warning is not null)
                        {
                            Check(warned&&dialog.IsVisible&&dialog.DialogResult!=true&&accepted() is null&&
                                inputs[0].Text==day&&inputs[1].Text==destination&&channel.SelectedIndex==channelIndex,
                                "Invalid sending metadata closed the modal, published output or lost draft.");
                            var cancel=Walk<Button>(dialog).Single(b=>b.IsCancel);
                            var invoke=new ButtonAutomationPeer(cancel).GetPattern(PatternInterface.Invoke) as IInvokeProvider;
                            Check(invoke is not null,"Metadata Cancel has no actual invoke provider.");
                            phase="cancel requested";
                            invoke!.Invoke();
                        }
                        else
                            Check(!dialog.IsVisible&&dialog.DialogResult==true&&!warned&&accepted() is not null,
                                "Valid sending metadata did not close with accepted result: "+warningText);
                    }
                    catch(Exception ex)
                    {
                        failure=ex;
                        phase="failed "+phase+": "+ex.Message;
                        if(dialog.IsVisible)dialog.DialogResult=false;
                    }
                }));
                using var watchdog=new System.Threading.Timer(_=>
                {
                    Console.Error.WriteLine("Detached sending metadata timed out: "+name+" at "+phase+"; no external prompt touched.");
                    Environment.Exit(1);
                },null,TimeSpan.FromSeconds(15),Timeout.InfiniteTimeSpan);
                var result=dialog.ShowDialog();
                if(failure is not null)throw new InvalidOperationException("Sending metadata "+name,failure);
                if(warning is not null)
                    Check(result!=true&&warned&&accepted() is null,"Invalid metadata Cancel returned accepted input.");
                else
                {
                    var exact=accepted();
                    Check(result==true&&!warned&&exact is {Date:"03.04.2026",Channel:"ЭДО",Destination:"Exact recipient"},
                        "Valid sending metadata did not preserve the exact trimmed inputs.");
                    inputs![0].Text="27.12.2026";inputs[1].Text="Other";channel!.SelectedIndex=0;
                    Check(ReferenceEquals(accepted(),exact),"Accepted metadata changed after its dialog closed.");
                }
                Console.WriteLine("PASS detached letter sending metadata: "+name);
            }
            Console.WriteLine("Letter sending metadata 4/4: invalid drafts retained/cancelled, exact accepted snapshot frozen (no SQL or sending).");
        }
        finally { owner.Close(); }
    }

    internal static void Run()
    {
        CheckSendingMetadataDialog();
        // This is the real scoped window/formatting button and the command
        // factory used by Save, Ctrl+S and Close. No SQL or filesystem writes.
        var doc=new LetterDocument{Id=Guid.NewGuid(),ObjectId=9,ContractId=12,AgreementId=3,
            Date="25.12.2026",Number="25.12-01",Subject="  unchanged  ",Signer="  signed by  ",
            Sender=" sender ",Greeting=" greeting ",Recipient=" line 1\nline 2 ",Object=" object ",Body="plain"};
        var basis=Basis(doc);var session=Guid.NewGuid();
        var window=LetterEditorWindow.EditScopedDraft(basis,"plain","",new(),()=>false);
        LetterEditorWindow? reopened=null,numbered=null,files=null;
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
            var preview=(Button)window.FindName("PreviewButton");
            var scan=(CheckBox)window.FindName("ScanMode");
            Check(preview.Visibility==Visibility.Visible&&!preview.IsEnabled,"Preview command was absent or admitted without current SQL owner.");
            scan.IsChecked=true;
            Check(!preview.IsEnabled&&preview.ToolTip is string scanHint&&scanHint.Contains("скана"),"Unsupported scan preview was not explicitly refused.");
            scan.IsChecked=false;
            Check(((Button)window.FindName("HistoryButton")).Visibility==Visibility.Visible,
                "Bound draft history button was not reachable.");
            CheckHistoryOnlySnapshot(basis);
            var latest=SqlServerLetters.ReadScopedDraftHistoryVersionAsync("must-not-open-connection",basis,basis.History.Single()).GetAwaiter().GetResult();
            Check(LetterEditorWindow.HistoryDetails(latest).Contains(doc.Body) && latest.Snapshot.Subject==doc.Subject,
                "First history card did not use the exact retained payload.");
            box.Selection.Select(box.Document.ContentStart,box.Document.ContentEnd);
            ((Button)toolbar.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var changed=window.DraftInput();
            Check(changed.Body.StartsWith("xaml:",StringComparison.Ordinal) &&
                ScopedLetterRichBody.TryDecode(changed.Body,out var projected) && Text(projected).Trim()=="plain",
                "Formatting-only input was lost.");
            CheckScopedTextPreview(doc,changed);
            CheckScopedScanPreview(doc);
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

            // New editor instance, no in-session authorship bypass. Native
            // confirmed rich text is reconstructed by the same safe decoder.
            reopened=LetterEditorWindow.EditScopedDraft(next,"plain","",new(),()=>false);
            var reopenedBox=(RichTextBox)reopened.FindName("BodyBox");
            var reopenedToolbar=(WrapPanel)reopened.FindName("FormattingBar");
            Check(!reopenedBox.IsReadOnly && reopenedToolbar.Visibility==Visibility.Visible &&
                Text(reopenedBox.Document).Trim()=="plain","Confirmed rich body could not reopen safely.");
            Check(reopened.DraftInput().Body==changed.Body &&
                SqlServerLetters.DraftCommand.Create(next,reopened.DraftInput(),Guid.NewGuid(),session) is null,
                "Reopening an unchanged rich body changed native bytes or created a write.");
            reopenedBox.Selection.Select(reopenedBox.Document.ContentStart,reopenedBox.Document.ContentEnd);
            ((Button)reopenedToolbar.Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var editedRich=reopened.DraftInput();
            Check(editedRich.Body!=changed.Body && ScopedLetterRichBody.TryDecode(editedRich.Body,out var editedProjection) &&
                Text(editedProjection).Trim()=="plain","Second formatting-only edit after reopen was lost.");
            var second=SqlServerLetters.DraftCommand.Create(next,editedRich,Guid.NewGuid(),session) ??
                throw new Exception("No draft command for the reopened rich edit.");
            var editedRaw=JsonSerializer.Serialize(editedRich,LettersRules.Json);
            var secondReceipt=new SqlWriteReceipt(second.Intent,second.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
                {GeneratedIdentity=SqlWriteGeneratedIds.Encode(second.Intent,next.Nonce,[10L])};
            var secondPost=next with {Key=next.Key with {Revision=4},Raw=editedRaw,
                History=[..next.History,new(10,4,next.Updated,editedRaw.Length*2L,Hash(editedRaw))]};
            var secondUndo=second.CreateInverse(session,new(second,new(SqlWriteExecutionState.ConfirmedApplied,secondReceipt),secondPost,10),Guid.NewGuid());
            Check(secondUndo.Intent.Changes.Any(c=>c.Target.Field=="payload_digest" && c.Desired.MatchesNative(next.Digest)),
                "Reopened rich edit lost the exact own inverse.");
            reopenedBox.Document.Blocks.Add(new Paragraph(new Hyperlink(new Run("unsupported paste"))));
            try
            {
                _=reopened.DraftInput();
                throw new InvalidOperationException("Unsupported newly pasted body was writable.");
            }
            catch(SqlWriteDependencyException) { }
            CheckActualWpfVocabulary();
            CheckOpaqueBodies(basis);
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
            var withFiles=basis.Document();
            var id=Guid.NewGuid();
            withFiles.Files.Add(new(){Id=id,Title="  original  ",Path=$"files/{id:N}.pdf",Pages=1,Sha256=new string('a',64),Included=false});
            var fileBasis=Basis(withFiles) with {FileMetadataReady=true,FileOrderReady=true};
            files=LetterEditorWindow.EditScopedDraft(fileBasis,"plain","",new(),()=>false);
            foreach(var name in new[]{"FileRenameButton","FileToggleButton","FileUpButton","FileDownButton"})
                Check(((Button)files.FindName(name)).Visibility==Visibility.Visible,"Proved existing metadata button was hidden.");
            foreach(var name in new[]{"FileAddButton","FileOpenButton"})
                Check(((Button)files.FindName(name)).Visibility==Visibility.Collapsed,"Unproved storage command became visible.");
            var grid=(DataGrid)files.FindName("FilesGrid");
            Check(grid.IsEnabled && grid.IsReadOnly && !grid.CanUserSortColumns,"Native file metadata selection not read-only in physical order.");
            var prompt=new PromptDialog("rename","title","  original  ");
            var initialDisplay=prompt.RawValue;
            var unchangedTitle=LetterEditorWindow.ScopedFileTitleInput("  original  ",initialDisplay,prompt.RawValue,prompt.Value);
            prompt.Close();
            var unchanged=files.DraftInput(d=>d.Files.Single(f=>f.Id==id).Title=unchangedTitle);
            Check(unchangedTitle=="  original  " &&
                SqlServerLetters.DraftCommand.Create(fileBasis,unchanged,Guid.NewGuid(),session) is null,
                "Unedited padded attachment title generated a native write.");
            var editedTitle=LetterEditorWindow.ScopedFileTitleInput("  original  ",initialDisplay," renamed ","renamed");
            var proposal=files.DraftInput(d=>d.Files.Single(f=>f.Id==id).Title=editedTitle);
            Check(((LetterAttachment)grid.Items[0]).Title=="  original  ","File proposal changed visible original before ACK.");
            Check(SqlServerLetters.DraftCommand.Create(fileBasis,proposal,Guid.NewGuid(),session) is {} rename &&
                rename.Intent.Changes.Any(c=>c.Target.Entity==SqlWriteEntity.LetterFile && c.Target.GuidId==id && c.Desired.MatchesNative("renamed")),
                "Real file editor proposal did not reach typed GUID metadata intent.");
            CheckScopedOpenAttachment(fileBasis.Document());
            Console.WriteLine("PASS scoped letter editor: exact no-op, rich re-open and format-only own inverse, native WPF vocabulary, opaque markup, manual numbering and file metadata.");
        }
        finally
        {
            // Close these offline check windows without invoking the normal
            // save-on-close dialog or starting any database work.
            foreach(var w in new[]{window,reopened,numbered,files})
                if(w is not null)CloseOffline(w);
        }
    }
}
