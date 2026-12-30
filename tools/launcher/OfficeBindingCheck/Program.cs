using GmcSmeta.RuntimeLaunch;

try
{
    if (args is not [var file]) throw new InvalidOperationException();
    OfficeRuntimeLaunchProfile.RequireApprovedFile(file);
    Console.WriteLine("OFFICE_BINDING_FORMAT_VERIFIED; no SQL access.");
    return 0;
}
catch (Exception)
{
    Console.Error.WriteLine("Missing or invalid approved Office S-01 binding; release refused.");
    return 1;
}
