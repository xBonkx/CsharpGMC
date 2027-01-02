using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.Win32.SafeHandles;

namespace GmcSmeta.App.Checks;

// The existing reviewed backend owns the attempt and native terminal oracle.
// A selector, file hash, or child-written READY is never execution authority.
internal sealed class RuntimeManagedReadOnlyHandshake
{
    private const int MaxBytes=65536;
    private const string Prefix="gmc-forge.managed-readonly-";
    // Active role protocol only. Static owner payloads and historical receipts retain their own v1 schema.
    private const string ActiveEnvelopeVersion=".v2";
    private const string Catalog="GmcSmetaPilot_Test_Home_20261224_153318";
    private const string HomeServer="WIN-PJILKU9M5U1";
    private const string Pc2Machine="WIN-03810OJ4GLM";
    private static readonly Guid DatabaseGuid=Guid.Parse("8e351f6a-2b90-4dc4-be79-558d3593a4b7");
    private readonly string path, directory, payloadSha, run, role, nonce;
    private readonly string approvedProfilePath;
    private readonly bool remoteClient;
    private readonly long ticks;
    private readonly int pid=Environment.ProcessId;
    private readonly JsonElement payload;
    private readonly DateTimeOffset expires=DateTimeOffset.UtcNow.AddMinutes(6);
    private string? hostProofPath;
    private string? hostProofSha;
    private string? hostAttemptPath;
    private string? hostAttemptSha;
    private string? hostAdmitSha, armedSha, startGrantSha, mountedSha, observeGrantSha;
    private string? armedNativeSha, mountedNativeSha;
    private int hostPid;
    private long hostTicks;
    private DateTimeOffset hostDeadline;
    internal sealed record Owner(string TaskId,int ObjectId,int DocumentId,long[] SystemIds,long[] PositionIds,
        SqlWriteFeedCursor Cursor);
    internal sealed record Criteria(bool ViewportPlus4,bool PortionsLe64,bool SameCollection,bool ExactHeaderSums,
        bool SelectionRetained,bool FocusRetained,bool ScrollRetained,bool EarlyEditFenceWitnessed,
        bool HiddenPrewarmWitnessed,bool StaleFailedOwnerWitnessed);
    internal sealed record Observation(Criteria Criteria,bool FullCriterion);
    private static void Need(bool ok,string reason)
    {
        if(!ok)throw new InvalidOperationException("MANAGED_READONLY:"+reason);
    }
    private static bool Sha(string? value)=>value is {Length:64} && value.All(Uri.IsHexDigit) && value.Any(c=>c!='0');
    private static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static string FileHash(string file)
    {
        SafePath(file,true);
        using var s=File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
    }
    private static bool Same(string? a,string? b)=>string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    private static void Fields(JsonElement e,params string[] names)
    {
        Need(e.ValueKind==JsonValueKind.Object,"OBJECT_REQUIRED");
        var actual=e.EnumerateObject().Select(p=>p.Name).ToArray();
        Need(actual.Length==names.Length && actual.Distinct(StringComparer.Ordinal).Count()==actual.Length &&
            actual.ToHashSet(StringComparer.Ordinal).SetEquals(names),"EXACT_SCHEMA_REQUIRED");
    }
    private static string S(JsonElement e,string k)=>e.GetProperty(k).GetString()??throw new InvalidOperationException("MANAGED_READONLY:STRING_REQUIRED");
    private static long L(JsonElement e,string k)=>e.GetProperty(k).GetInt64();
    private static string H(JsonElement e,string k)
    {
        string h=S(e,k);Need(Sha(h),"SHA_REQUIRED");return h.ToLowerInvariant();
    }
    private static bool HexId(string s)=>Regex.IsMatch(s,"^[0-9a-f]{32}$")&&s!=new string('0',32);
    private static DateTimeOffset Deadline(JsonElement e,int maxSeconds)
    {
        var now=DateTimeOffset.UtcNow;
        Need(DateTimeOffset.TryParse(S(e,"deadlineUtc"),System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None,out var d) && d.Offset==TimeSpan.Zero &&
            d>now && d<=now.AddSeconds(maxSeconds),"DEADLINE_REQUIRED");
        return d;
    }
    private static string Now()=>DateTimeOffset.UtcNow.ToString("O");
    private static void SafePath(string file,bool exists)
    {
        Need(Path.IsPathFullyQualified(file)&&!file.StartsWith(@"\\",StringComparison.Ordinal) &&
            Path.GetFullPath(file)==file,"LOCAL_PATH_REQUIRED");
        for(string? p=exists?file:Path.GetDirectoryName(file);p is not null;p=Path.GetDirectoryName(p))
            Need((File.GetAttributes(p)&FileAttributes.ReparsePoint)==0,"REPARSE_PATH_REFUSED");
    }
    private static void PrivateDirectory(string dir)
    {
        SafePath(dir,true);
        var acl=new DirectoryInfo(dir).GetAccessControl(AccessControlSections.Access|AccessControlSections.Owner);
        var sid=WindowsIdentity.GetCurrent().User??throw new InvalidOperationException("MANAGED_READONLY:SID_REQUIRED");
        var allowed=new HashSet<string>{sid.Value,"S-1-5-18","S-1-5-32-544"};
        Need(acl.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner && allowed.Contains(owner.Value),
            "PRIVATE_DIRECTORY_OWNER_REQUIRED");
        foreach(FileSystemAccessRule rule in acl.GetAccessRules(true,true,typeof(SecurityIdentifier)))
            Need(rule.AccessControlType!=AccessControlType.Allow || allowed.Contains(rule.IdentityReference.Value),
                "PRIVATE_DIRECTORY_DACL_REQUIRED");
    }
    private static (JsonElement Json,string Sha) Read(string file,bool approvedProfile=false)
    {
        SafePath(file,true);
        using var s=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);
        Need(s.Length is >0 and <=MaxBytes,"FILE_BOUND");
        byte[] bytes=new byte[checked((int)s.Length)];s.ReadExactly(bytes);
        // The stock Home profile can have a UTF-8 BOM. Hash the original bytes;
        // only its JSON parser skips that prefix. Handshake files remain strict.
        int offset=approvedProfile&&bytes.Length>=3&&bytes[0]==0xef&&bytes[1]==0xbb&&bytes[2]==0xbf?3:0;
        using var doc=JsonDocument.Parse(bytes.AsMemory(offset),new JsonDocumentOptions{MaxDepth=12});
        return(doc.RootElement.Clone(),Hash(bytes));
    }
    private string FileName(string suffix)=>path+"."+suffix+".json";
    private static byte[] JsonBytes(Dictionary<string,object?> fields)=>
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(fields)+"\n");
    // A netonly/elevated token can default a new file to Administrators even
    // inside a private directory. Pin its actual local user SID and a protected
    // user/SYSTEM DACL at CREATE_NEW, before writing any signal bytes. Never
    // rewrite an existing security descriptor or relax the host verifier.
    [StructLayout(LayoutKind.Sequential)]
    private struct PrivateSecurityAttributes
    {
        public int Length;
        public IntPtr Descriptor;
        [MarshalAs(UnmanagedType.Bool)] public bool InheritHandle;
    }

    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(
        string sddl,uint revision,out IntPtr descriptor,IntPtr size);

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    private static extern SafeFileHandle CreateFileW(string file,uint access,uint share,
        ref PrivateSecurityAttributes attributes,uint disposition,uint flags,IntPtr template);

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectoryW(string directory,ref PrivateSecurityAttributes attributes);

    [DllImport("kernel32.dll",ExactSpelling=true)]
    private static extern IntPtr LocalFree(IntPtr pointer);

    private static SecurityIdentifier LocalUserSid()
    {
        using var identity=WindowsIdentity.GetCurrent();
        return identity.User??throw new InvalidOperationException("MANAGED_READONLY:SID_REQUIRED");
    }

    private static SecurityIdentifier SystemSid()=>new(WellKnownSidType.LocalSystemSid,null);

    private static PrivateSecurityAttributes PrivateAttributes(SecurityIdentifier sid,bool directory)
    {
        // Exactly the Forge private-file/dir allow-list; OICI only on directories.
        string inherit=directory?"OICI":"";
        string sddl=$"O:{sid.Value}D:P(A;{inherit};FA;;;{sid.Value})(A;{inherit};FA;;;SY)";
        if(!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl,1,out var descriptor,IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error(),"MANAGED_READONLY:PRIVATE_DESCRIPTOR_REFUSED");
        return new(){Length=Marshal.SizeOf<PrivateSecurityAttributes>(),Descriptor=descriptor,InheritHandle=false};
    }

    private static void VerifyCreatedPrivateAcl(FileSystemSecurity acl,SecurityIdentifier sid,bool directory)
    {
        var inherit=directory?InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit:InheritanceFlags.None;
        var rules=acl.GetAccessRules(true,true,typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToArray();
        Need(acl.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner && owner.Equals(sid) &&
            acl.AreAccessRulesProtected && rules.Length==2 &&
            rules.All(r=>r.AccessControlType==AccessControlType.Allow && !r.IsInherited &&
                r.FileSystemRights==FileSystemRights.FullControl && r.InheritanceFlags==inherit &&
                r.PropagationFlags==PropagationFlags.None) &&
            rules.Select(r=>r.IdentityReference.Value).ToHashSet(StringComparer.Ordinal)
                .SetEquals(new[]{sid.Value,SystemSid().Value}),"NEW_PRIVATE_ACL_REQUIRED");
    }

    private static void CreatePrivateDirectory(string dir,SecurityIdentifier sid)
    {
        SafePath(dir,false);
        var attributes=PrivateAttributes(sid,directory:true);
        try
        {
            if(!CreateDirectoryW(dir,ref attributes))
                throw new Win32Exception(Marshal.GetLastWin32Error(),"MANAGED_READONLY:PRIVATE_DIRECTORY_CREATE_REFUSED");
        }
        finally { LocalFree(attributes.Descriptor); }
        SafePath(dir,true);
        VerifyCreatedPrivateAcl(new DirectoryInfo(dir).GetAccessControl(AccessControlSections.Owner|AccessControlSections.Access),
            sid,directory:true);
    }

    private static FileStream CreatePrivateSignalFile(string file,SecurityIdentifier sid)
    {
        SafePath(file,false);
        var attributes=PrivateAttributes(sid,directory:false);
        SafeFileHandle handle;
        try
        {
            // GENERIC_WRITE + READ_CONTROL, no sharing, CREATE_NEW, NORMAL.
            handle=CreateFileW(file,0x40020000,0,ref attributes,1,0x80,IntPtr.Zero);
            if(handle.IsInvalid)
            {
                int error=Marshal.GetLastWin32Error();handle.Dispose();
                throw new Win32Exception(error,"MANAGED_READONLY:PRIVATE_FILE_CREATE_REFUSED");
            }
        }
        finally { LocalFree(attributes.Descriptor); }
        FileStream? stream=null;
        try
        {
            stream=new FileStream(handle,FileAccess.Write,4096,isAsync:false);
            // Verify on the still-exclusive handle, before writing data.
            VerifyCreatedPrivateAcl(stream.GetAccessControl(),sid,directory:false);
            return stream;
        }
        catch
        {
            if(stream is null)handle.Dispose();else stream.Dispose();
            throw;
        }
    }

    private static void VerifyPrivateSignalFile(string file,SecurityIdentifier sid)
    {
        SafePath(file,true);
        VerifyCreatedPrivateAcl(new FileInfo(file).GetAccessControl(AccessControlSections.Owner|AccessControlSections.Access),
            sid,directory:false);
    }

    private static void MovePrivateSignal(string tmp,string dest,SecurityIdentifier sid)
    {
        VerifyPrivateSignalFile(tmp,sid);
        SafePath(dest,false);
        // Same-directory move keeps the verified descriptor and never overwrites.
        Need(string.Equals(Path.GetDirectoryName(tmp),Path.GetDirectoryName(dest),StringComparison.OrdinalIgnoreCase),
            "PRIVATE_ATOMIC_MOVE_DIRECTORY_REQUIRED");
        File.Move(tmp,dest,false);
        VerifyPrivateSignalFile(dest,sid);
    }

    private static string PublishPrivateBytes(string dest,byte[] bytes,SecurityIdentifier sid)
    {
        SafePath(dest,false);Need(!File.Exists(dest)&&!Directory.Exists(dest),"CONSUMED_FILE");
        Need(bytes.Length is >0 and <=MaxBytes,"OUTPUT_BOUND");
        string tmp=dest+"."+Guid.NewGuid().ToString("N")+".tmp";
        using(var s=CreatePrivateSignalFile(tmp,sid))
        {s.Write(bytes);s.Flush(true);}
        MovePrivateSignal(tmp,dest,sid);
        return Hash(bytes);
    }

    private string Publish(string suffix,Dictionary<string,object?> data) =>
        PublishPrivateBytes(FileName(suffix),JsonBytes(data),LocalUserSid());

    // Bounded synthetic file/ACL check. No manifest, arbitrary path, SQL or
    // Application instance; the caller must use an otherwise clean check host.
    internal static int RunPrivatePublicationCheck()
    {
        string? dir=null;
        var files=new List<string>();
        bool created=false;
        try
        {
            Need(OperatingSystem.IsWindows() &&
                string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")) &&
                !RuntimeCostOpeningReadOnlyChecks.ManagedRequested,"PRIVATE_CHECK_OFFLINE_REQUIRED");
            var sid=LocalUserSid();
            dir=Path.GetFullPath(Path.Combine(Path.GetTempPath(),"gmc-managed-private-publish-"+Guid.NewGuid().ToString("N")));
            CreatePrivateDirectory(dir,sid);created=true;
            bool duplicateDir=false;
            try { CreatePrivateDirectory(dir,sid); }
            catch(Win32Exception ex) when(ex.NativeErrorCode==183) { duplicateDir=true; }
            Need(duplicateDir,"PRIVATE_DIRECTORY_DUPLICATE_ACCEPTED");
            foreach(string suffix in new[]{"ready","armed","mounted","observed"})
            {
                string dest=Path.Combine(dir,"synthetic."+suffix+".json");
                files.Add(dest);
                byte[] bytes=JsonBytes(new(){["synthetic"]=true,["phase"]=suffix});
                string expected=Hash(bytes);
                Need(PublishPrivateBytes(dest,bytes,sid)==expected && FileHash(dest)==expected,
                    "PRIVATE_SIGNAL_HASH_CHANGED");
                VerifyPrivateSignalFile(dest,sid);
                bool duplicateFile=false,duplicatePublish=false;
                try { using var unexpected=CreatePrivateSignalFile(dest,sid); }
                catch(Win32Exception ex) when(ex.NativeErrorCode is 80 or 183) { duplicateFile=true; }
                try { PublishPrivateBytes(dest,JsonBytes(new(){["synthetic"]=false}),sid); }
                catch(InvalidOperationException ex) when(ex.Message=="MANAGED_READONLY:CONSUMED_FILE") { duplicatePublish=true; }
                Need(duplicateFile&&duplicatePublish&&FileHash(dest)==expected,"PRIVATE_SIGNAL_DUPLICATE_CHANGED");
                string collision=Path.Combine(dir,"collision."+suffix+".tmp");
                files.Add(collision);
                using(var s=CreatePrivateSignalFile(collision,sid)){s.Write(bytes);s.Flush(true);}
                bool duplicateMove=false;
                try { MovePrivateSignal(collision,dest,sid); }
                catch(IOException) { duplicateMove=true; }
                Need(duplicateMove&&FileHash(collision)==expected&&FileHash(dest)==expected,"PRIVATE_MOVE_DUPLICATE_CHANGED");
                VerifyPrivateSignalFile(dest,sid);VerifyPrivateSignalFile(collision,sid);
            }
            // Only our known synthetic names in the exact freshly created directory.
            foreach(string file in files) File.Delete(file);
            Directory.Delete(dir,false);created=false;
            Console.WriteLine("MANAGED_PRIVATE_PUBLICATION_PASS owner=current_sid dacl=protected_user_system phases=4 duplicate_create=true duplicate_publish=true duplicate_move=true hash_exact=true no_sql=true no_wpf=true");
            return 0;
        }
        catch(Exception ex)
        {
            Console.Error.WriteLine("MANAGED_PRIVATE_PUBLICATION_FAILED "+ex.GetType().Name+
                (ex is Win32Exception native?" native="+native.NativeErrorCode:""));
            return 1;
        }
        finally
        {
            if(created&&dir is not null)
            {
                // Nonrecursive cleanup of exact names only. On an unexpected
                // artifact leave the synthetic directory for diagnosis.
                try { foreach(string file in files) File.Delete(file);Directory.Delete(dir,false); }
                catch(IOException) { }
                catch(UnauthorizedAccessException) { }
            }
        }
    }
    private Dictionary<string,object?> Envelope(string suffix)=>new()
    {
        ["schema"]=Prefix+suffix+ActiveEnvelopeVersion,["runId"]=run,["role"]=role,["casePayloadSha256"]=payloadSha,
        ["childPid"]=pid,["childStartUtcTicks"]=ticks,["childNonce"]=nonce
    };
    private void VerifyEnvelope(JsonElement e,string suffix,params string[] extra)
    {
        Fields(e,new[]{"schema","runId","role","casePayloadSha256","childPid","childStartUtcTicks","childNonce"}.Concat(extra).ToArray());
        Need(S(e,"schema")==Prefix+suffix+ActiveEnvelopeVersion&&S(e,"runId")==run&&S(e,"role")==role&&
            Same(H(e,"casePayloadSha256"),payloadSha)&&L(e,"childPid")==pid&&L(e,"childStartUtcTicks")==ticks&&
            S(e,"childNonce")==nonce,"FOREIGN_CHILD_GRANT");
    }
    private (JsonElement Json,string Sha) Wait(string suffix,DateTimeOffset until,bool pump)
    {
        var file=FileName(suffix);
        while(DateTimeOffset.UtcNow<until && DateTimeOffset.UtcNow<expires)
        {
            if(File.Exists(file))return Read(file);
            if(hostPid!=0&&!Current())throw new InvalidOperationException("MANAGED_READONLY:HOST_LOST");
            if(pump)
            {
                var frame=new DispatcherFrame();
                var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(50)};
                timer.Tick+=(_,_)=>frame.Continue=false;timer.Start();
                try{Dispatcher.PushFrame(frame);}finally{timer.Stop();}
            }
            else Thread.Sleep(30);
        }
        throw new TimeoutException("MANAGED_READONLY:HANDSHAKE_TIMEOUT");
    }
    [DllImport("kernel32.dll",SetLastError=true)] private static extern bool IsProcessInJob(IntPtr process,IntPtr job,out bool result);
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size,Usage,Id; public IntPtr Heap; public uint Module,Threads,Parent;
        public int Priority; public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string Name;
    }
    [DllImport("kernel32.dll",SetLastError=true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags,uint id);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] private static extern bool Process32First(IntPtr h,ref ProcessEntry e);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] private static extern bool Process32Next(IntPtr h,ref ProcessEntry e);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint id);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern bool GetUserObjectInformation(IntPtr handle,int index,StringBuilder buffer,int length,out int needed);
    [DllImport("user32.dll")] private static extern IntPtr OpenInputDesktop(uint flags,bool inherit,uint access);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr h);
    private static string DesktopName(IntPtr h)
    {
        var b=new StringBuilder(128);
        Need(h!=IntPtr.Zero&&GetUserObjectInformation(h,2,b,b.Capacity*2,out _),"DESKTOP_IDENTITY_REQUIRED");
        return b.ToString();
    }
    private static void RequireDesktop()
    {
        Need(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1","PRIVATE_DESKTOP_FLAG_REQUIRED");
        string actual=DesktopName(GetThreadDesktop(GetCurrentThreadId()));
        IntPtr input=OpenInputDesktop(0,false,1);
        try{Need(Regex.IsMatch(actual,"^GmcIsolatedQa_[0-9a-f]{32}$")&&actual!=DesktopName(input),"PRIVATE_DESKTOP_REQUIRED");}
        finally{if(input!=IntPtr.Zero)CloseDesktop(input);}
    }
    private bool Ancestor(int expected)
    {
        var h=CreateToolhelp32Snapshot(2,0);
        if(h==new IntPtr(-1))return false;
        try
        {
            var entry=new ProcessEntry{Size=(uint)Marshal.SizeOf<ProcessEntry>(),Name=""};
            var parents=new Dictionary<uint,uint>();
            if(Process32First(h,ref entry))do{parents[entry.Id]=entry.Parent;}while(Process32Next(h,ref entry));
            uint current=(uint)pid;
            for(int i=0;i<12&&parents.TryGetValue(current,out var parent)&&parent>0&&parent!=current;i++)
            {if(parent==expected)return true;current=parent;}
            return false;
        }
        finally{CloseHandle(h);}
    }
    private bool Current()
    {
        try
        {
            if(hostPid<=0||DateTimeOffset.UtcNow>=hostDeadline||DateTimeOffset.UtcNow>=expires)return false;
            using var host=Process.GetProcessById(hostPid);
            return !host.HasExited&&host.StartTime.ToUniversalTime().Ticks==hostTicks;
        }
        catch{return false;}
    }
    private void VerifyHost(JsonElement admit)
    {
        hostPid=checked((int)L(admit,"hostPid"));hostTicks=L(admit,"hostStartUtcTicks");
        hostDeadline=Deadline(admit,180);
        using var host=Process.GetProcessById(hostPid);
        using var child=Process.GetCurrentProcess();
        string winps=Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe");
        Need(hostPid!=pid&&hostTicks>0&&host.StartTime.ToUniversalTime().Ticks==hostTicks&&
            Same(host.MainModule?.FileName,winps)&&Ancestor(hostPid)&&
            IsProcessInJob(child.Handle,IntPtr.Zero,out bool ownJob)&&ownJob&&
            IsProcessInJob(host.Handle,IntPtr.Zero,out bool parentJob)&&parentJob,"OWNED_JOB_ANCESTOR_REQUIRED");
        var gatePath=Path.Combine(directory,"role-"+role+"-gate.json");
        var gate=Read(gatePath);
        Fields(gate.Json,"protocol","purpose","gateToken","case","role","repoSha","manifestSha256","attemptSha256");
        string token=S(gate.Json,"gateToken");
        Need(Same(gate.Sha,H(admit,"gateSha256"))&&HexId(token)&&Same(Hash(Encoding.UTF8.GetBytes(token)),H(admit,"gateTokenSha256"))&&
            S(gate.Json,"protocol")=="forge-reviewed-gated-winps-v1"&&S(gate.Json,"purpose")=="role"&&
            S(gate.Json,"case")=="managed-materials-readonly"&&
            S(gate.Json,"role")==role&&Same(S(gate.Json,"repoSha"),S(payload,"repoSha"))&&
            Same(H(gate.Json,"manifestSha256"),H(admit,"manifestSha256"))&&
            Same(H(gate.Json,"attemptSha256"),H(admit,"attemptSha256")),"REVIEWED_ROLE_GATE_REQUIRED");
        var original=Path.Combine(directory,"forge-lab-attempt.json");
        var attempt=Read(Path.Combine(directory,"run-attempt.json"));
        Need(Same(FileHash(original),H(admit,"attemptSha256"))&&
            attempt.Json.TryGetProperty("OuterAttemptSha256",out var outer)&&Same(outer.GetString(),H(admit,"attemptSha256"))&&
            Same(S(attempt.Json,"ManifestSha256"),H(admit,"manifestSha256"))&&Same(S(attempt.Json,"RepoSha"),S(payload,"repoSha")),
            "ONE_SHOT_MARKER_REQUIRED");
        hostAttemptPath=original;hostAttemptSha=H(admit,"attemptSha256");
        _=H(admit,"leaseProofSha256");_=H(admit,"nativeBeforeSha256");
        hostProofPath=gatePath;hostProofSha=gate.Sha;
        Need(Current(),"HOST_LOST");
    }
    private string NativeProofPath(string phase)
    {
        Need(phase is "armed" or "mounted" or "observed","EXACT_NATIVE_PHASE_REQUIRED");
        return Path.Combine(directory,"native-"+phase+".json");
    }
    private void VerifyNativeProof(string phase,string expected) =>
        Need(Same(FileHash(NativeProofPath(phase)),expected),"NATIVE_PHASE_PROOF_CHANGED");

    private void VerifyStable()
    {
        Need(Current()&&hostProofPath is not null&&Same(FileHash(hostProofPath),hostProofSha)&&
            hostAttemptPath is not null&&Same(FileHash(hostAttemptPath),hostAttemptSha)&&
            Same(FileHash(path),payloadSha)&&
            (hostAdmitSha is null||Same(FileHash(FileName("admit")),hostAdmitSha))&&
            (armedSha is null||Same(FileHash(FileName("armed")),armedSha))&&
            (startGrantSha is null||Same(FileHash(FileName("observe-start")),startGrantSha))&&
            (mountedSha is null||Same(FileHash(FileName("mounted")),mountedSha))&&
            (observeGrantSha is null||Same(FileHash(FileName("observe")),observeGrantSha)),
            "ADMISSION_LOST");
        if(armedNativeSha is not null)VerifyNativeProof("armed",armedNativeSha);
        if(mountedNativeSha is not null)VerifyNativeProof("mounted",mountedNativeSha);
    }
    private RuntimeManagedReadOnlyHandshake(string file,string expected)
    {
        RequireDesktop();
        // Select the reviewed profile from the actual Windows host, not from
        // an environment-supplied path or a caller-supplied machine name.
        string machine=Environment.MachineName;
        Need(machine==HomeServer||machine==Pc2Machine,"REVIEWED_CLIENT_MACHINE_REQUIRED");
        remoteClient=machine==Pc2Machine;
        var profileRoot=Environment.GetFolderPath(remoteClient?
            Environment.SpecialFolder.LocalApplicationData:Environment.SpecialFolder.CommonApplicationData);
        Need(!string.IsNullOrEmpty(profileRoot),"APPROVED_PROFILE_ROOT_REQUIRED");
        approvedProfilePath=remoteClient?
            Path.Combine(profileRoot,"GMCForgeClient","managed-home","runtime-launch.json"):
            Path.Combine(profileRoot,"GmcSmetaS01Home","runtime-launch.json");
        path=file;directory=Path.GetDirectoryName(file)!;
        PrivateDirectory(directory);
        var read=Read(path);payload=read.Json;payloadSha=read.Sha;
        Need(Sha(expected)&&Same(expected,payloadSha),"PAYLOAD_PIN_REQUIRED");
        Fields(payload,"schema","taskId","runId","role","forgeClaimId","standLeaseId","repoSha","target","owner","checkpoint");
        run=S(payload,"runId");role=S(payload,"role");
        Need(S(payload,"schema")==Prefix+"owner.v1"&&S(payload,"taskId") is "974" or "980"&&
            HexId(run)&&role is "a" or "b"&&Path.GetFileName(path)=="owner-"+role+".json"&&
            S(payload,"forgeClaimId")==run&&S(payload,"standLeaseId")==run&&
            Regex.IsMatch(S(payload,"repoSha"),"^[0-9a-f]{40}$"),"STATIC_OWNER_REQUIRED");
        foreach(string suffix in new[]{"ready","admit","armed","observe-start","mounted","observe","observed","close"})
            Need(!File.Exists(FileName(suffix))&&!Directory.Exists(FileName(suffix)),"CONSUMED_ATTEMPT");
        using var process=Process.GetCurrentProcess();
        ticks=process.StartTime.ToUniversalTime().Ticks;nonce=Guid.NewGuid().ToString("N");
    }
    private Owner ReadOwner()
    {
        var t=payload.GetProperty("target");var o=payload.GetProperty("owner");var c=payload.GetProperty("checkpoint");
        Fields(t,"server","catalog","databaseId","databaseGuid","deployment","epoch","runtimeContractVersion","profileSha256","principalSha256");
        Need(Same(S(t,"server"),HomeServer)&&S(t,"catalog")==Catalog&&L(t,"databaseId")==193&&
            Guid.Parse(S(t,"databaseGuid"))==DatabaseGuid&&L(t,"runtimeContractVersion")==1&&HexId(S(t,"deployment")),"EXACT_TEST_HOME_REQUIRED");
        _=H(t,"profileSha256");_=H(t,"principalSha256");
        Fields(o,"namespace","kind","fixtureId","ownerMarker","synthetic","objectId","documentIds","systemIds","positionIds","ownerFingerprintSha256","targetRowsSha256","collateralSha256");
        Need(S(o,"namespace")=="existing-read-only"&&S(o,"kind")=="kp"&&
            o.GetProperty("fixtureId").ValueKind==JsonValueKind.Null&&o.GetProperty("ownerMarker").ValueKind==JsonValueKind.Null&&
            !o.GetProperty("synthetic").GetBoolean(),"EXISTING_READ_ONLY_OWNER_REQUIRED");
        foreach(string k in new[]{"ownerFingerprintSha256","targetRowsSha256","collateralSha256"})_=H(o,k);
        long[] Ids(string k)
        {
            var a=o.GetProperty(k).EnumerateArray().Select(e=>e.GetInt64()).ToArray();
            Need(a.Length>0&&a.Length<=30000&&a.All(x=>x>0)&&a.SequenceEqual(a.Distinct().Order()),"EXACT_OWNER_ROSTER_REQUIRED");
            return a;
        }
        var docs=Ids("documentIds");var systems=Ids("systemIds");var positions=Ids("positionIds");
        Need(docs.Length==1&&positions.Length>=2500&&L(o,"objectId")>0,"EXACT_LARGE_OWNER_REQUIRED");
        Fields(c,"journalCount","ctVersion","trackingBegin","journalTableObjectId","priorJournalPrefixSha256","complete");
        Need(c.GetProperty("complete").GetBoolean()&&L(c,"journalCount")>0&&L(c,"ctVersion")>=L(c,"trackingBegin")&&
            L(c,"trackingBegin")>=0&&L(c,"journalTableObjectId")>0,"COMPLETE_NONZERO_CHECKPOINT_REQUIRED");
        _=H(c,"priorJournalPrefixSha256");Guid epoch=Guid.Parse(S(t,"epoch"));Need(epoch!=Guid.Empty,"EPOCH_REQUIRED");
        return new(S(payload,"taskId"),checked((int)L(o,"objectId")),checked((int)docs[0]),systems,positions,
            new SqlWriteFeedCursor(epoch,L(c,"ctVersion"),L(c,"trackingBegin"),checked((int)L(c,"journalTableObjectId"))));
    }
    private void ReadNativePreflight(string cs,Owner owner,CancellationToken token)
    {
        var t=payload.GetProperty("target");
        var approved=Read(approvedProfilePath,approvedProfile:true);
        var profileFields=approved.Json.EnumerateObject().Select(x=>x.Name).ToArray();
        Need(Same(approved.Sha,H(t,"profileSha256"))&&profileFields.Distinct(StringComparer.Ordinal).Count()==profileFields.Length&&
            new[]{"ConnectionString","Deployment","Epoch"}.All(profileFields.Contains)&&
            profileFields.All(k=>k is "ConnectionString" or "Deployment" or "Epoch" or "ContractVersion" or "WindowsIdentity")&&
            S(approved.Json,"Deployment")==S(t,"deployment")&&Guid.Parse(S(approved.Json,"Epoch"))==owner.Cursor.ProtocolEpoch&&
            (!approved.Json.TryGetProperty("ContractVersion",out var contractVersion)||contractVersion.GetInt32()==1),
            "APPROVED_PROFILE_SHA_REQUIRED");
        var b=new SqlConnectionStringBuilder(cs);
        var expected=new SqlConnectionStringBuilder(S(approved.Json,"ConnectionString"));
        Need(b.ConnectionString==expected.ConnectionString&&b.InitialCatalog==Catalog&&b.IntegratedSecurity&&!b.TrustServerCertificate&&
            b.Encrypt.ToString() is "Mandatory" or "Strict" or "True" &&
            // IP and host forms remain subject to the same actual SqlClient TLS
            // validation above, with no alternate certificate name or retry.
            (remoteClient?
                b.DataSource=="tcp:"+HomeServer+",1433"||b.DataSource=="tcp:192.168.101.13,1433":
                b.DataSource=="localhost"||b.DataSource=="tcp:localhost,1433")&&
            string.IsNullOrEmpty(b.UserID)&&string.IsNullOrEmpty(b.Password)&&
            !b.MultipleActiveResultSets&&!b.UserInstance&&string.IsNullOrEmpty(b.AttachDBFilename)&&
            string.IsNullOrEmpty(b.FailoverPartner)&&!b.PersistSecurityInfo&&b.ApplicationIntent==ApplicationIntent.ReadWrite,
            "EXACT_TLS_PROFILE_REQUIRED");
        b.Pooling=false;b.ConnectTimeout=5;b.ConnectRetryCount=0;
        using var conn=new SqlConnection(b.ConnectionString);conn.Open();
        var c=payload.GetProperty("checkpoint");
        using(var cmd=conn.CreateCommand())
        {
            cmd.CommandTimeout=10;
            cmd.CommandText="SELECT CONVERT(nvarchar(128),@@SERVERNAME),DB_NAME(),DB_ID(),rs.database_guid,r.deployment_id,r.epoch,r.contract_version,CHANGE_TRACKING_CURRENT_VERSION(),ct.begin_version,ct.object_id,(SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations),CONVERT(varchar(64),HASHBYTES('SHA2_256',CONVERT(varbinary(max),ORIGINAL_LOGIN())),2) FROM dbo.gmc_write_runtime r JOIN dbo.gmc_write_protocol p ON p.id=r.id JOIN sys.database_recovery_status rs ON rs.database_id=DB_ID() JOIN sys.change_tracking_tables ct ON ct.object_id=p.journal_table_object_id AND ct.begin_version=p.journal_tracking_begin_version WHERE r.id=1";
            using var reader=cmd.ExecuteReader();
            Need(reader.Read()&&Same(reader.GetString(0),HomeServer)&&reader.GetString(1)==Catalog&&Convert.ToInt32(reader.GetValue(2),System.Globalization.CultureInfo.InvariantCulture)==193&&
                reader.GetGuid(3)==DatabaseGuid&&reader.GetString(4)==S(t,"deployment")&&reader.GetGuid(5)==owner.Cursor.ProtocolEpoch&&
                Convert.ToInt32(reader.GetValue(6),System.Globalization.CultureInfo.InvariantCulture)==1&&reader.GetInt64(7)==owner.Cursor.Version&&reader.GetInt64(8)==L(c,"trackingBegin")&&
                reader.GetInt32(9)==L(c,"journalTableObjectId")&&reader.GetInt64(10)==L(c,"journalCount")&&
                Same(reader.GetString(11),H(t,"principalSha256"))&&!reader.Read(),"NATIVE_IDENTITY_CHECKPOINT_REQUIRED");
        }
        Need(SqlRuntimeHealthCheck.MissingPermissions(conn,token).Count==0,"NATIVE_MISSING_PERMISSION");
    }
    internal static int Run(string? sectionScenario)
    {
        // Preserve the existing strict selector grammar. The actual authority
        // is the new reviewed host role and one-shot gate, checked below.
        RuntimeCostOpeningReadOnlyChecks.ValidateManagedSelector(sectionScenario);
        var h=new RuntimeManagedReadOnlyHandshake(
            Environment.GetEnvironmentVariable(RuntimeCostOpeningReadOnlyChecks.ManagedOwnerManifest)!,
            Environment.GetEnvironmentVariable(RuntimeCostOpeningReadOnlyChecks.ManagedOwnerManifestSha)!);
        return h.Execute();
    }
    private int Execute()
    {
        Application? app=null;MainWindow? window=null;
        var previousProfile=EstimateUiSettings.CheckProfileDirectory;
        try
        {
            var owner=ReadOwner();
            var ready=Envelope("ready");ready["status"]="READY_NO_SQL";
            ready["executableSha256"]=FileHash(Environment.ProcessPath!);
            ready["assemblySha256"]=FileHash(typeof(RuntimeManagedReadOnlyHandshake).Assembly.Location);
            ready["createdAtUtc"]=Now();ready["deadlineUtc"]=DateTimeOffset.UtcNow.AddSeconds(90).ToString("O");
            string readySha=Publish("ready",ready);
            var (admit,admitSha)=Wait("admit",DateTimeOffset.UtcNow.AddSeconds(90),false);
            VerifyEnvelope(admit,"admit","status","readySha256","manifestSha256","attemptSha256","gateSha256","gateTokenSha256",
                "hostPid","hostStartUtcTicks","leaseProofSha256","nativeBeforeSha256","deadlineUtc");
            Need(S(admit,"status")=="ADMITTED"&&Same(H(admit,"readySha256"),readySha),"EXACT_ADMIT_REQUIRED");
            VerifyHost(admit);hostAdmitSha=admitSha;VerifyStable();
            var cs=Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")??"";
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            ReadNativePreflight(cs,owner,timeout.Token);VerifyStable();
            var target=payload.GetProperty("target");
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,S(target,"deployment"),
                owner.Cursor.ProtocolEpoch,timeout.Token,1).GetAwaiter().GetResult();
            Need(lease.HasRetainedTransport&&lease.Cursor.IsSameCompletedCheckpoint(owner.Cursor)&&
                lease.Nonce==S(target,"deployment"),"EXACT_RUNTIME_LEASE_REQUIRED");
            // Keep the actual retained connection reference, not a string or new connection.
            const BindingFlags privateFields=BindingFlags.Instance|BindingFlags.NonPublic;
            object? LeaseTransport()=>typeof(SqlWorkspaceStartupAdmission.OwnedStartupLease)
                .GetField("_connection",privateFields)?.GetValue(lease);
            var retainedTransport=LeaseTransport() as SqlConnection;
            Need(retainedTransport is {State:System.Data.ConnectionState.Open},"RETAINED_STARTUP_TRANSPORT_REQUIRED");
            var document=lease.Documents.SingleOrDefault(d=>d.Id==owner.DocumentId);
            Need(document is {Kind:"kp",Locked:false,IsStage:false,StageRest:false,IsKpArchived:false,BaseContractId:null}&&
                document.ObjectId==owner.ObjectId&&document.Positions==owner.PositionIds.Length&&
                lease.Objects.Any(o=>o.Id==owner.ObjectId&&!o.Archived),"EXACT_ORDINARY_OWNER_REQUIRED");
            string profile=Path.Combine(directory,"profile-"+role);Need(!Directory.Exists(profile),"PROFILE_ALREADY_EXISTS");
            CreatePrivateDirectory(profile,LocalUserSid());EstimateUiSettings.CheckProfileDirectory=profile;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            app=Program.CreateApplication();GridEditInteraction.Install();
            window=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,ShowInTaskbar=false,Width=1280,Height=820};
            window.InitializeWorkspaceNavigation();window.Show();
            var init=window.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted||!Current(),"managed read-only workspace");
            VerifyStable();Need(init.GetAwaiter().GetResult(),"WORKSPACE_NOT_READY");
            var (_,host,nodes)=RuntimeOpeningOverlapChecks.ResolveRealTreeTargets(window,[document!],allowSingleManaged:true);
            var node=nodes.Single();
            object? ShellField(string name)=>typeof(MainWindow).GetField(name,privateFields)?.GetValue(window);
            void VerifyShellBeforeSelection()
            {
                // A previously opened and left KP may be unselected with an empty
                // host yet retain a warm cached editor. Never reset that cache or
                // label it a cold opening; refuse the attempt before START.
                Need(!node.IsSelected&&host.Content is not EstimateView&&
                    typeof(MainWindow).GetField("_openDocumentId",privateFields) is {} openDocument&&
                    openDocument.FieldType==typeof(int?)&&openDocument.GetValue(window) is null&&
                    ShellField("_estimateCache") is Dictionary<int,EstimateView> cache&&!cache.ContainsKey(owner.DocumentId)&&
                    node.Tag is DocRow admitted&&admitted.Id==owner.DocumentId&&admitted.ObjectId==owner.ObjectId&&
                    !lease.HasRetainedTransport&&LeaseTransport() is null&&
                    typeof(MainWindow).GetField("_ownedStartupLease",privateFields) is {} startup&&startup.GetValue(window) is null&&
                    ReferenceEquals(ShellField("_serverConn"),retainedTransport)&&
                    retainedTransport is {State:System.Data.ConnectionState.Open}&&
                    ShellField("_ownedShellNonce") is string shellNonce&&shellNonce==lease.Nonce&&
                    ShellField("_ownedShellBindingInvalid") is false&&
                    ShellField("_ownedShellCursor") is SqlWriteFeedCursor shellCursor&&
                    ReferenceEquals(shellCursor,lease.Cursor)&&shellCursor.IsSameCompletedCheckpoint(owner.Cursor),
                    "EXACT_UNSELECTED_OWNED_STARTUP_REQUIRED");
            }
            object Checkpoint(SqlWriteFeedCursor cursor)=>new{epoch=cursor.ProtocolEpoch.ToString("D"),
                ctVersion=cursor.Version,trackingBegin=cursor.TrackingStartVersion,
                journalTableObjectId=cursor.JournalTableObjectId,complete=!cursor.IsPartial};
            VerifyShellBeforeSelection();VerifyStable();
            var hwnd=new WindowInteropHelper(window).Handle;
            Need(hwnd!=IntPtr.Zero&&window.IsLoaded&&window.IsVisible,"REAL_STARTUP_WINDOW_REQUIRED");
            var armed=Envelope("armed");armed["status"]="ARMED";armed["admitSha256"]=admitSha;
            armed["checkpoint"]=Checkpoint((SqlWriteFeedCursor)ShellField("_ownedShellCursor")!);
            armed["documentId"]=owner.DocumentId;armed["objectId"]=owner.ObjectId;
            armed["windowHandle"]=hwnd.ToInt64();armed["createdAtUtc"]=Now();
            armedSha=Publish("armed",armed);
            // The host independently verifies the live startup pair and native no-write
            // checkpoint on these owned processes before either role may select its KP.
            var (startOpening,startSha)=Wait("observe-start",DateTimeOffset.UtcNow.AddSeconds(180),true);
            VerifyEnvelope(startOpening,"observe-start","status","armedSha256","nativeArmedProofSha256",
                "leaseProofSha256","registrySnapshotSha256","deadlineUtc");
            Need(S(startOpening,"status")=="OBSERVE_START"&&Same(H(startOpening,"armedSha256"),armedSha)&&
                Same(H(startOpening,"leaseProofSha256"),H(admit,"leaseProofSha256")),
                "EXACT_OBSERVE_START_REQUIRED");
            _=H(startOpening,"registrySnapshotSha256");
            armedNativeSha=H(startOpening,"nativeArmedProofSha256");startGrantSha=startSha;
            VerifyStable();VerifyShellBeforeSelection();
            Need(new WindowInteropHelper(window).Handle==hwnd,"STARTUP_WINDOW_CHANGED");
            hostDeadline=Deadline(startOpening,300);
            VerifyStable();

            void PublishMounted(EstimateView page)
            {
                // Local observation has its own exact parent/cursor/roster gate. This
                // callback publishes real owner/session identity without waiting for
                // the later host proof, so it cannot hide the natural first click.
                VerifyStable();
                Need(mountedSha is null&&node.IsSelected&&ReferenceEquals(host.Content,page)&&
                    page.MatchesDocumentIdentity(document!)&&ReferenceEquals(Window.GetWindow(page),window)&&
                    !page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&
                    !string.IsNullOrEmpty(page.ServerRevision)&&new WindowInteropHelper(window).Handle==hwnd,
                    "EXACT_REAL_MOUNT_REQUIRED");
                var cursor=typeof(EstimateView).GetField("_scopedCursor",privateFields)?.GetValue(page) as SqlWriteFeedCursor;
                Need(cursor is not null&&cursor.IsSameCompletedCheckpoint(owner.Cursor),"MOUNTED_NATIVE_CURSOR_REQUIRED");
                var sessionValue=typeof(EstimateView).GetField("_scopedSession",privateFields)?.GetValue(page);
                Need(sessionValue is Guid session&&session!=Guid.Empty,"RUNTIME_SESSION_REQUIRED");
                var mounted=Envelope("mounted");mounted["status"]="MOUNTED";mounted["admitSha256"]=admitSha;
                mounted["observeStartSha256"]=startSha;mounted["checkpoint"]=Checkpoint(cursor!);
                mounted["runtimeSessionId"]=((Guid)sessionValue!).ToString("N");mounted["windowHandle"]=hwnd.ToInt64();
                mounted["createdAtUtc"]=Now();
                mountedSha=Publish("mounted",mounted);
            }
            Observation result;
            var console=Console.Out;var captured=new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
            string status;
            try
            {
                Console.SetOut(captured);
                result=RuntimeCostOpeningReadOnlyChecks.RunManagedEarly(host,node,cs,document!,owner,Current,PublishMounted);
                status=result.FullCriterion?"WITNESSED":"NOT_WITNESSED_TIMING";
            }
            catch(Exception e)
            {
                captured.WriteLine("MANAGED_READONLY_OBSERVER_FAILED "+e.GetType().Name);
                result=new(new(false,false,false,false,false,false,false,false,false,false),false);status="FAILED";
            }
            finally{Console.SetOut(console);}
            // The observer ran continuously under OBSERVE_START. A final grant
            // follows the independent MOUNTED proof, not a preliminary wait that
            // lets hidden prewarm complete before the actual click.
            Need(mountedSha is not null,"REAL_MOUNTED_WITNESS_REQUIRED");
            var (observe,observeSha)=Wait("observe",DateTimeOffset.UtcNow.AddSeconds(300),true);
            VerifyEnvelope(observe,"observe","status","mountedSha256","nativeMountedProofSha256",
                "observeStartSha256","leaseProofSha256","deadlineUtc");
            Need(S(observe,"status")=="OBSERVE"&&Same(H(observe,"mountedSha256"),mountedSha)&&
                Same(H(observe,"observeStartSha256"),startSha)&&
                Same(H(observe,"leaseProofSha256"),H(admit,"leaseProofSha256")),
                "EXACT_OBSERVE_REQUIRED");
            mountedNativeSha=H(observe,"nativeMountedProofSha256");observeGrantSha=observeSha;
            VerifyStable();hostDeadline=Deadline(observe,300);VerifyStable();

            string report=captured.ToString().Replace("\r\n","\n");
            Console.WriteLine("MANAGED_READONLY_REPORT_BEGIN");Console.Write(report);Console.WriteLine("MANAGED_READONLY_REPORT_END");
            VerifyStable();var observed=Envelope("observed");observed["status"]=status;observed["observeSha256"]=observeSha;
            observed["observeStartSha256"]=startSha;
            observed["reportSha256"]=Hash(Encoding.UTF8.GetBytes(report));
            observed["criteria"]=JsonSerializer.SerializeToElement(result.Criteria,new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase});
            observed["createdAtUtc"]=Now();string observedSha=Publish("observed",observed);
            var (close,_)=Wait("close",DateTimeOffset.UtcNow.AddSeconds(90),true);
            VerifyEnvelope(close,"close","status","observedSha256","terminalProofSha256","leaseProofSha256","deadlineUtc");
            Need(Same(H(close,"observedSha256"),observedSha)&&Same(H(close,"leaseProofSha256"),H(admit,"leaseProofSha256")),"EXACT_TERMINAL_REQUIRED");
            VerifyNativeProof("observed",H(close,"terminalProofSha256"));_=Deadline(close,90);
            VerifyStable();Need(S(close,"status") is "TERMINAL_OK" or "ABORT","TERMINAL_STATUS_REQUIRED");
            return S(close,"status")=="TERMINAL_OK"&&status=="WITNESSED"?0:status=="NOT_WITNESSED_TIMING"?2:1;
        }
        catch(Exception e)
        {
            Console.WriteLine("MANAGED_READONLY_HOLD "+(e.Message.StartsWith("MANAGED_READONLY:",StringComparison.Ordinal)?e.Message:e.GetType().Name));
            return 78;
        }
        finally
        {
            try{window?.Close();}finally{app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=previousProfile;}
        }
    }
}
