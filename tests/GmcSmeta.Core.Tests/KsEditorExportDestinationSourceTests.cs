namespace GmcSmeta.Core.Tests;

public sealed class KsEditorExportDestinationSourceTests
{
    [Fact]
    public void ActVorAndAllExportsUseSharedPickerAndRejectWrongExtensionBeforeRead()
    {
        var source=AppResourceSource.ReadSource("ActsEditorView.Export.cs");
        foreach(var name in new[]{"ExportAct_Click","ExportVor_Click","ExportAll_Click"})
        {
            int start=source.IndexOf("private async void "+name+"(",StringComparison.Ordinal);
            int target=source.IndexOf("var target = CaptureReadCommand(sender);",start,StringComparison.Ordinal);
            int picker=source.IndexOf("ContractDocumentSave.Destination(Window.GetWindow(this)",target,StringComparison.Ordinal);
            int cancel=source.IndexOf("if (destination is null) return;",picker,StringComparison.Ordinal);
            int dispatch=source.IndexOf("await ExportActFileAsync(target, destination,",cancel,StringComparison.Ordinal);
            int next=source.IndexOf("\n    }",start,StringComparison.Ordinal);
            Assert.True(start>=0&&target>start&&picker>target&&cancel>picker&&dispatch>cancel&&dispatch<next);
        }
        Assert.DoesNotContain("new Microsoft.Win32.SaveFileDialog",source);
        Assert.Contains("isPdf ? \".pdf\" : \".xlsx\", \"КС-2 и КС-3\"",source);
        Assert.Contains("destination, \".xlsx\", \"ВОР\"",source);
        Assert.Contains("destination, \".xlsx\", \"всех актов\"",source);
        var entry=source.IndexOf("private async Task ExportActFileAsync<T>",StringComparison.Ordinal);
        var current=source.IndexOf("if (!IsVisible || !IsCurrentReadCommand(target))",entry,StringComparison.Ordinal);
        var owner=source.IndexOf("RequireExportContext();",current,StringComparison.Ordinal);
        var extension=source.IndexOf("ContractDocumentSave.RequireDestinationExtension(destination, extension);",owner,StringComparison.Ordinal);
        var read=source.IndexOf("await read(token, proof)",extension,StringComparison.Ordinal);
        var stage=source.IndexOf("ExportFilePublication.Stage(destination,",read,StringComparison.Ordinal);
        var fresh=source.IndexOf("ProveOwnedEditorExportAsync",stage,StringComparison.Ordinal);
        var publish=source.IndexOf("prepared.Publish();",fresh,StringComparison.Ordinal);
        Assert.True(current>entry&&owner>current&&extension>owner&&read>extension&&stage>read&&fresh>stage&&publish>fresh);
    }
}
