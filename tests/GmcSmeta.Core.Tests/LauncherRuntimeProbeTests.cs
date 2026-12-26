using GmcSmeta.Launcher;

namespace GmcSmeta.Core.Tests;

public sealed class LauncherRuntimeProbeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "gmc-x64-runtime-" + Guid.NewGuid().ToString("N"));
    public LauncherRuntimeProbeTests() => Directory.CreateDirectory(_root);

    private static void Pe(string file, ushort machine)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var bytes = new byte[128];
        bytes[0] = 0x4d; bytes[1] = 0x5a; bytes[0x3c] = 64;
        bytes[64] = 0x50; bytes[65] = 0x45;
        bytes[68] = (byte)(machine & 0xff); bytes[69] = (byte)(machine >> 8);
        File.WriteAllBytes(file, bytes);
    }

    private static void Runtime(string root, ushort machine, string version = "10.0.16")
    {
        var core = Path.Combine(root, "shared", "Microsoft.NETCore.App", version);
        var desktop = Path.Combine(root, "shared", "Microsoft.WindowsDesktop.App", version);
        Pe(Path.Combine(root, "dotnet.exe"), machine);
        Pe(Path.Combine(root, "host", "fxr", version, "hostfxr.dll"), machine);
        foreach (var name in new[] { "coreclr.dll", "hostpolicy.dll" }) Pe(Path.Combine(core,name),machine);
        foreach (var name in new[] { "System.Private.CoreLib.dll", "Microsoft.NETCore.App.deps.json" }) File.WriteAllText(Path.Combine(core,name),"fixture");
        foreach (var name in new[] { "PresentationNative_cor3.dll", "wpfgfx_cor3.dll" }) Pe(Path.Combine(desktop,name),machine);
        foreach (var name in new[] { "PresentationFramework.dll", "Microsoft.WindowsDesktop.App.deps.json" }) File.WriteAllText(Path.Combine(desktop,name),"fixture");
    }

    [Theory]
    [InlineData(0x8664,true)]
    [InlineData(0x014c,false)]
    [InlineData(0xaa64,false)]
    public void ReadsNativePeMachineNotDirectoryName(int machine, bool x64)
    {
        var file=Path.Combine(_root,"fake.exe"); Pe(file,(ushort)machine);
        Assert.Equal(x64,RuntimeProbe.IsX64Pe(file));
        File.WriteAllText(file,"not PE");
        Assert.False(RuntimeProbe.IsX64Pe(file));
    }

    public sealed class WindowsRuntimeFact : FactAttribute
    {
        public WindowsRuntimeFact() { if (!OperatingSystem.IsWindows()) Skip = "Windows drive / win-x64 Desktop runtime policy"; }
    }

    [WindowsRuntimeFact]
    public void RequiresX64CoreDesktopAndHostAndHonorsExplicitRoot()
    {
        var valid=Path.Combine(_root,"valid"); Runtime(valid,0x8664);
        var x86=Path.Combine(_root,"x86"); Runtime(x86,0x014c);
        var old=Path.Combine(_root,"old"); Runtime(old,0x8664,"9.0.16");
        var programFiles=Path.Combine(_root,"Program Files"); Runtime(Path.Combine(programFiles,"dotnet"),0x8664);
        Assert.True(RuntimeProbe.HasDesktopRuntime10AtRoot(valid));
        Assert.False(RuntimeProbe.HasDesktopRuntime10AtRoot(x86));
        Assert.False(RuntimeProbe.HasDesktopRuntime10AtRoot(old));
        Assert.False(RuntimeProbe.HasDesktopRuntime10(x86, valid, programFiles));
        Assert.False(RuntimeProbe.HasDesktopRuntime10(null, x86, programFiles));
        Assert.True(RuntimeProbe.HasDesktopRuntime10(null, null, programFiles));
        Pe(Path.Combine(valid,"shared","Microsoft.WindowsDesktop.App","10.0.16","wpfgfx_cor3.dll"),0x014c);
        Assert.False(RuntimeProbe.HasDesktopRuntime10AtRoot(valid));
        Pe(Path.Combine(valid,"shared","Microsoft.WindowsDesktop.App","10.0.16","wpfgfx_cor3.dll"),0x8664);
        File.Delete(Path.Combine(valid,"shared","Microsoft.NETCore.App","10.0.16","coreclr.dll"));
        Assert.False(RuntimeProbe.HasDesktopRuntime10AtRoot(valid));
    }

    public void Dispose() => Directory.Delete(_root,true);
}
