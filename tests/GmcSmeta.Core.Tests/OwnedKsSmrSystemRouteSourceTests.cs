namespace GmcSmeta.Core.Tests;

public sealed class OwnedKsSmrSystemRouteSourceTests
{
    [Fact]
    public void ScopedSmrSwitchUsesItsPublishedAdjustmentAndNeverFallsThroughTheLegacyCapture()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "GmcSmeta.slnx"))) dir=dir.Parent;
        Assert.NotNull(dir);
        var app=Path.Combine(dir.FullName,"src","GmcSmeta.App");
        var editor=File.ReadAllText(Path.Combine(app,"ActsEditorView.xaml.cs"));
        var scoped=File.ReadAllText(Path.Combine(app,"ActsEditorView.ScopedWrites.cs"));
        var start=editor.IndexOf("private async void SmrBySystem_Changed(",StringComparison.Ordinal);
        Assert.True(start>=0);
        var handler=editor[start..editor.IndexOf("// -------------------------------------------------------------- позиции вне сметы",start,StringComparison.Ordinal)];
        var legacy=handler.IndexOf("var target = CaptureActCommand();",StringComparison.Ordinal);
        var owned=handler.IndexOf("var scopedTarget = CaptureScopedReadTarget();",StringComparison.Ordinal);
        Assert.True(owned>=0 && legacy>owned,"The scoped checkbox must capture its own act before any legacy path.");
        Assert.Contains("if (_building",handler[..owned]);
        Assert.Contains("!IsCurrentReadCommand(scopedTarget)",handler[owned..legacy]);
        Assert.Contains("SmrBySystemCheck.IsChecked = details.SmrBySystem;",handler[owned..legacy]);
        Assert.Contains("BeginScopedActWrite(SqlWriteExecutor.Prepare(command.Intent, command)",handler[owned..legacy]);
        Assert.Contains("SmrBySystemCheck.IsEnabled=available && CanToggleScopedSmrBySystem;",scoped);
        Assert.Contains("basis.Identity.SectionJson.Length == 0",scoped);
    }
}
