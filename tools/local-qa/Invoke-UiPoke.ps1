<#
.SYNOPSIS
    Прогон всех кнопок запущенной ГМЦ-Сметы (C#): кликает каждый кликабельный элемент, ждёт отклика, снимает диалоги и тормоза.
.DESCRIPTION
    Подключается к одному запущенному процессу GmcSmeta.App и обходит видимые кликабельные элементы: кнопки, пункты меню,
    вкладки, узлы дерева, переключатели, флажки, экспандеры. Каждый элемент нажимается один раз за прогон. После нажатия
    ждёт фактического простоя (поток UI отвечает, процесс не потребляет CPU) и пишет время отклика. Полный обход дерева
    делается только когда картинка окна изменилась — поэтому простые экраны прокликиваются за 5–10 нажатий в секунду.
    Новые окна читает (заголовок, текст, кнопки), фотографирует, закрывает безопасной кнопкой и заносит в отчёт. Новые
    состояния основного окна обходятся рекурсивно до -MaxDepth, после чего исходное состояние восстанавливается.
    Зависший поток UI ловится сторожем: если ответа нет дольше -HardHangSeconds, скрипт пишет HANG.txt и завершается
    кодом 3.

    Ничего не удаляет и не закрывает приложение: кнопки «Удалить/Очистить» пропускаются без -Destructive, диалоги всегда
    закрываются безопасной кнопкой (Отмена/Нет/ОК), «Выход» пропускается без -AllowExit. Ячейки таблиц не нажимаются,
    однотипные строки таблиц нажимаются не более трёх раз за состояние. Работает и с экземпляром,
    запущенным ярлыком S01 из-под другой учётной записи: нужны только права UI Automation текущего сеанса. Окно
    приложения восстанавливается из свёрнутого вида и разворачивается на весь экран (в узком окне часть кнопок скрыта).

    Нужен только Windows PowerShell 5.1 (сборки UIAutomationClient входят в Windows). Отчёты: actions.jsonl,
    dialogs.jsonl, notes.log, watchdog.log, shots\*.png, summary.txt.
.PARAMETER AppPid
    PID процесса GmcSmeta.App. Если не указан, должен быть запущен ровно один экземпляр.
.PARAMETER Out
    Папка отчёта. По умолчанию ui-poke-<дата> рядом с запуском; существующая папка не переиспользуется.
.PARAMETER MaxDepth
    Глубина вложенности окон и диалогов (0 — только видимое в главном окне). Навигация внутри главного окна
    обходится на четыре уровня глубже. По умолчанию 3.
.PARAMETER BudgetMinutes / MaxActions
    Общий лимит времени и числа нажатий.
.PARAMETER SettleTimeoutMs
    Сколько ждать простоя интерфейса после нажатия, прежде чем двигаться дальше.
.PARAMETER StableMs / GraceMs
    Сколько интерфейс должен простоять без работы и какая пауза даётся поздней фоновой загрузке.
.PARAMETER SlowMs
    Порог «медленно»: поток UI занят не меньше этого значения после нажатия — SLOW.
.PARAMETER FreezeMs
    Порог «заморозка»: один запрос к потоку UI длится не меньше этого значения — FREEZE.
.PARAMETER HardHangSeconds
    Поток UI не отвечает так долго — стоп с кодом 3 и файлом HANG.txt.
.PARAMETER Destructive
    Разрешить подтверждающее удаление и нажимать кнопки «Удалить/Очистить».
.PARAMETER AllowExit
    Не пропускать кнопки выхода из программы.
.PARAMETER NoScreenshots
    Не фотографировать новые окна.
.PARAMETER Dump
    Только показать, что скрипт считает кликабельным в текущем состоянии окна, и выйти.
.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\local-qa\Invoke-UiPoke.ps1
.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\local-qa\Invoke-UiPoke.ps1 -AppPid 12345 -MaxDepth 4 -BudgetMinutes 45
#>
[CmdletBinding()]
param(
    [int]$AppPid,
    [string]$Out,
    [int]$MaxDepth = 3,
    [int]$BudgetMinutes = 30,
    [int]$MaxActions = 6000,
    [int]$SettleTimeoutMs = 15000,
    [int]$StableMs = 40,
    [int]$GraceMs = 100,
    [int]$SlowMs = 1000,
    [int]$FreezeMs = 2000,
    [int]$HardHangSeconds = 90,
    [int]$MaxPasses = 16,
    [switch]$Destructive,
    [switch]$AllowExit,
    [switch]$NoScreenshots,
    [switch]$Dump
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$script:Utf8 = New-Object Text.UTF8Encoding $false

if (-not $Dump) {
    if (-not $Out) { $Out = Join-Path (Get-Location).Path ('ui-poke-' + (Get-Date -Format 'yyyyMMdd-HHmmss')) }
    $Out = [IO.Path]::GetFullPath($Out)
    if (Test-Path -LiteralPath $Out) { throw "Папка отчёта уже существует: $Out" }
    New-Item -ItemType Directory -Path (Join-Path $Out 'shots') -Force | Out-Null
}

if (-not $AppPid) {
    $running = @(Get-Process -Name 'GmcSmeta.App' -ErrorAction SilentlyContinue)
    if ($running.Count -ne 1) {
        throw ("Запущено экземпляров ГМЦ-Сметы: {0} (PID: {1}). Укажите -AppPid." -f $running.Count, ($running.Id -join ', '))
    }
    $AppPid = $running[0].Id
}

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, WindowsBase, System.Drawing
Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Runtime.InteropServices;

namespace GmcSmetaQa
{
    public sealed class Item
    {
        public AutomationElement E;
        public string TypeName, Name, Aid, Key;
        public bool Enabled, Off, Clickable, Selected;
        public int Patterns;
        public ToggleState Toggle;
        public ExpandCollapseState Expand;
    }

    public static class Heartbeat
    {
        public static string Info = "startup";
        public static DateTime SinceUtc = DateTime.UtcNow;
        public static bool Finished;
        public static void Set(string info) { Info = info; SinceUtc = DateTime.UtcNow; }
    }

    public static class Native
    {
        public delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int command);
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);

        public sealed class BitmapResult
        {
            public bool Saved;
            public double Diff;
        }

        static readonly BitmapResult Failed = new BitmapResult { Saved = false, Diff = -1 };

        public static IntPtr[] Windows(int pid)
        {
            var list = new List<IntPtr>();
            EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                uint p;
                GetWindowThreadProcessId(h, out p);
                if (p == (uint)pid && IsWindowVisible(h)) list.Add(h);
                return true;
            }, IntPtr.Zero);
            return list.ToArray();
        }

        // Round trip to the target UI thread through its message queue: ~0 when idle, the block length when busy.
        public static int Ping(IntPtr h)
        {
            IntPtr result;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            if (SendMessageTimeout(h, 0, IntPtr.Zero, IntPtr.Zero, 2, 5000, out result) == IntPtr.Zero) return -1;
            return (int)sw.Elapsed.TotalMilliseconds;
        }

        static System.Diagnostics.Process app;
        public static double CpuMs(int pid)
        {
            try
            {
                if (app == null) app = System.Diagnostics.Process.GetProcessById(pid);
                return app.TotalProcessorTime.TotalMilliseconds;
            }
            catch { return 0; }
        }

        static int[] lastSample;
        static IntPtr lastWindow;

        static BitmapResult Capture(IntPtr h, string path)
        {
            RECT r;
            if (!GetWindowRect(h, out r)) return Failed;
            int w = r.R - r.L, ht = r.B - r.T;
            if (w <= 0 || ht <= 0 || w > 8000 || ht > 8000) return Failed;
            try
            {
                using (var bmp = new System.Drawing.Bitmap(w, ht, System.Drawing.Imaging.PixelFormat.Format32bppRgb))
                {
                    using (var g = System.Drawing.Graphics.FromImage(bmp))
                    {
                        IntPtr hdc = g.GetHdc();
                        bool ok = PrintWindow(h, hdc, 2);
                        g.ReleaseHdc(hdc);
                        if (!ok) return Failed;
                    }
                    if (path != null)
                    {
                        bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                        return new BitmapResult { Saved = true, Diff = -1 };
                    }
                    int n = w * ht;
                    int step = Math.Max(1, n / 24000);
                    var sample = new int[(n + step - 1) / step];
                    var row = new int[w];
                    var data = bmp.LockBits(new System.Drawing.Rectangle(0, 0, w, ht), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                    try
                    {
                        int k = 0;
                        for (int y = 0; y < ht; y++)
                        {
                            Marshal.Copy((IntPtr)((long)data.Scan0 + (long)y * data.Stride), row, 0, w);
                            for (int x = step - 1 - (y * w) % step; x < w; x += step) sample[k++] = row[x];
                        }
                    }
                    finally { bmp.UnlockBits(data); }
                    double diff;
                    if (lastSample == null || lastWindow != h || lastSample.Length != sample.Length) diff = 1.0;
                    else
                    {
                        int changed = 0;
                        for (int i = 0; i < sample.Length; i++)
                        {
                            int a = sample[i], b = lastSample[i];
                            if (Math.Abs((a & 255) - (b & 255)) > 24 || Math.Abs(((a >> 8) & 255) - ((b >> 8) & 255)) > 24
                                || Math.Abs(((a >> 16) & 255) - ((b >> 16) & 255)) > 24) changed++;
                        }
                        diff = (double)changed / sample.Length;
                    }
                    lastSample = sample;
                    lastWindow = h;
                    return new BitmapResult { Saved = false, Diff = diff };
                }
            }
            catch { return Failed; }
        }

        // Share of sampled pixels that differ from the previous capture of the same window; 1 when there is nothing to
        // compare with. The capture also becomes the new baseline. -1 when the window cannot be captured.
        public static double Fingerprint(IntPtr h)
        {
            return Capture(h, null).Diff;
        }

        // Worker thread: a frozen target must not block the campaign inside PrintWindow.
        public static bool SaveWindow(IntPtr h, string path)
        {
            var task = System.Threading.Tasks.Task.Run(delegate { return Capture(h, path).Saved; });
            try { return task.Wait(5000) && task.Result; }
            catch { return false; }
        }
    }

    public static class Snap
    {
        public const int PInvoke = 1, PSelect = 2, PExpand = 4, PToggle = 8;
        public static int Skipped;
        public static string LastSkip;

        static readonly HashSet<string> Ignored = new HashSet<string>(
            new[] { "ScrollBar", "Thumb", "Slider", "ProgressBar", "TitleBar", "MenuBar", "ToolTip", "Separator", "Pane", "Hyperlink" });

        static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var b = new StringBuilder(s.Length);
            foreach (char ch in s) b.Append(ch < ' ' ? ' ' : ch);
            return b.Length > 200 ? b.ToString(0, 200) : b.ToString();
        }

        static bool IsClickable(Item it)
        {
            if (!it.Enabled || it.Off) return false;
            if ((it.Patterns & (PInvoke | PSelect | PExpand | PToggle)) == 0) return false;
            return !Ignored.Contains(it.TypeName);
        }

        // Live state of selection/toggle/expand: one short cross-process call each, only for elements about to be used.
        public static void Refresh(Item it)
        {
            try
            {
                if ((it.Patterns & PSelect) != 0)
                    it.Selected = ((SelectionItemPattern)it.E.GetCurrentPattern(SelectionItemPattern.Pattern)).Current.IsSelected;
            }
            catch { }
            try
            {
                if ((it.Patterns & PToggle) != 0)
                    it.Toggle = ((TogglePattern)it.E.GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState;
            }
            catch { }
            try
            {
                if ((it.Patterns & PExpand) != 0)
                    it.Expand = ((ExpandCollapsePattern)it.E.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Current.ExpandCollapseState;
            }
            catch { }
        }

        public static bool Alive(Item it)
        {
            try { var t = it.E.Current.ControlType; return t != null; }
            catch { return false; }
        }

        // One cross-process call for the whole subtree (CacheRequest on the calling thread).
        public static Item[] Take(AutomationElement root, out string signature, out Dictionary<string, Item> byKey, out Item[] clickable)
        {
            signature = "";
            var all = root.FindAll(TreeScope.Descendants, Condition.TrueCondition);
            var items = new List<Item>(all.Count);
            var click = new List<Item>();
            var norm = new List<string>();
            var seen = new Dictionary<string, int>(StringComparer.Ordinal);
            byKey = new Dictionary<string, Item>(StringComparer.Ordinal);
            for (int i = 0; i < all.Count; i++)
            {
                // Each element is a round trip to the target: a long scan is not a frozen target.
                if ((i & 63) == 0) Heartbeat.SinceUtc = DateTime.UtcNow;
                Item it = null;
                try
                {
                    var e = all[i];
                    var c = e.Cached;
                    it = new Item();
                    it.E = e;
                    it.TypeName = c.ControlType == null ? "" : c.ControlType.ProgrammaticName.Replace("ControlType.", "");
                    it.Name = Clean(c.Name);
                    it.Aid = c.AutomationId == null ? "" : c.AutomationId;
                    it.Enabled = c.IsEnabled;
                    it.Off = c.IsOffscreen;
                    object o;
                    if (e.TryGetCachedPattern(InvokePattern.Pattern, out o)) it.Patterns |= PInvoke;
                    if (e.TryGetCachedPattern(SelectionItemPattern.Pattern, out o)) it.Patterns |= PSelect;
                    if (e.TryGetCachedPattern(ExpandCollapsePattern.Pattern, out o)) it.Patterns |= PExpand;
                    if (e.TryGetCachedPattern(TogglePattern.Pattern, out o)) it.Patterns |= PToggle;
                }
                catch (Exception ex)
                {
                    Skipped++;
                    if (LastSkip == null) LastSkip = ex.GetType().Name + ": " + ex.Message;
                    continue;
                }
                it.Clickable = IsClickable(it);
                string baseKey = it.TypeName + "|" + it.Aid + "|" + it.Name;
                int n;
                seen.TryGetValue(baseKey, out n);
                n++;
                seen[baseKey] = n;
                it.Key = baseKey + "|" + n;
                items.Add(it);
                if (it.Clickable)
                {
                    click.Add(it);
                    // Digits are masked: counters such as «Актов: 3» must not make a familiar state look new.
                    var sb = new StringBuilder();
                    foreach (char ch in it.Name) sb.Append(char.IsDigit(ch) ? '#' : ch);
                    norm.Add(it.TypeName + "|" + it.Aid + "|" + sb + "|" + n);
                }
                if (!byKey.ContainsKey(it.Key)) byKey[it.Key] = it;
            }
            norm.Sort(StringComparer.Ordinal);
            using (var sha = SHA1.Create())
            {
                var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n", norm)));
                signature = BitConverter.ToString(hash, 0, 6).Replace("-", "").ToLowerInvariant();
            }
            clickable = click.ToArray();
            return items.ToArray();
        }
    }
}
"@ -ReferencedAssemblies @('System.Drawing', 'UIAutomationClient', 'UIAutomationTypes', 'WindowsBase')
[void][GmcSmetaQa.Native]::SetProcessDPIAware()

$AE = [System.Windows.Automation.AutomationElement]
$IP = [System.Windows.Automation.InvokePattern]::Pattern
$SP = [System.Windows.Automation.SelectionItemPattern]::Pattern
$EP = [System.Windows.Automation.ExpandCollapsePattern]::Pattern
$TP = [System.Windows.Automation.TogglePattern]::Pattern
$WP = [System.Windows.Automation.WindowPattern]::Pattern
$PT = [GmcSmetaQa.Snap]::PSelect -bor [GmcSmetaQa.Snap]::PToggle

# Every property and pattern the campaign needs travels in one cross-process call per scan.
$request = New-Object System.Windows.Automation.CacheRequest
$request.TreeScope = [System.Windows.Automation.TreeScope]::Element
foreach ($property in @(
        $AE::NameProperty, $AE::AutomationIdProperty, $AE::ControlTypeProperty, $AE::ClassNameProperty,
        $AE::IsEnabledProperty, $AE::IsOffscreenProperty, $AE::ProcessIdProperty, $AE::NativeWindowHandleProperty,
        $AE::BoundingRectangleProperty)) {
    $null = $request.Add($property)
}
foreach ($pattern in @($IP, $SP, $EP, $TP, $WP)) { $null = $request.Add($pattern) }
$activation = $request.Activate()

$script:Visited = @{}
$script:Known = @{}
$script:Skipped = @{}
$script:UniqueDialogs = @{}
$script:All = New-Object System.Collections.ArrayList
$script:Started = [DateTime]::UtcNow
$script:Count = 0
$script:Stopped = $false
$script:Reason = ''
$script:AppExited = $false
$script:ScanErrors = 0
$script:LastScanMs = 0
$script:LastScanCount = 0
$script:Main = $null
$script:MainHwnd = [IntPtr]::Zero
$script:MainKey = ''
if (-not $Out) { $Out = Join-Path $env:TEMP 'ui-poke-dump' }
New-Item -ItemType Directory -Path $Out -Force | Out-Null
$ActionsLog = Join-Path $Out 'actions.jsonl'
$DialogLog = Join-Path $Out 'dialogs.jsonl'
$NotesLog = Join-Path $Out 'notes.log'
$script:Answers = @('ОК', 'OK', 'Да', 'Yes', 'Нет', 'No', 'Отмена', 'Cancel', 'Удалить', 'Delete')
$script:ChangeThreshold = 0.0005
$script:SuspectRx = '(?i)ошибк|не удалось|сбой|исключени|exception|отказано|доступ запрещ|невозможно|недопустим|повторите|\bfail|\berror|denied|нарушен|поврежд|потерян|занят'

function Note([string]$Text) {
    $line = '{0:O} {1}' -f [DateTime]::UtcNow, $Text
    [IO.File]::AppendAllText($NotesLog, $line + "`n", $script:Utf8)
    Write-Host $line
}

function Cut([string]$Text, [int]$Max = 110) {
    if ($null -eq $Text) { return '' }
    $s = $Text -replace '[\r\n]+', ' '
    if ($s.Length -gt $Max) { return $s.Substring(0, $Max) + '…' }
    return $s
}

function Snap($Root) {
    $sig = ''; $byKey = $null; $items = $null; $click = $null
    $sw = [Diagnostics.Stopwatch]::StartNew()
    try { $items = [GmcSmetaQa.Snap]::Take($Root, [ref]$sig, [ref]$byKey, [ref]$click) }
    catch [System.Windows.Automation.ElementNotAvailableException] {
        return @{ Gone = $true; Failed = $false; Sig = ''; State = ''; Items = @(); Clickable = @(); ByKey = @{}; Ms = 0 } }
    catch {
        $script:ScanErrors++
        if ($script:ScanErrors -le 30) { Note ('SCAN-ERROR ' + $_.Exception.GetType().Name + ': ' + (Cut $_.Exception.Message)) }
        return @{ Gone = $false; Failed = $true; Sig = ''; State = ''; Items = @(); Clickable = @(); ByKey = @{}; Ms = 0 } }
    [GmcSmetaQa.Heartbeat]::Set('scan ok')
    $script:LastScanMs = $sw.ElapsedMilliseconds
    $script:LastScanCount = $items.Length
    return @{ Gone = $false; Failed = $false; Sig = $sig; State = ($sig + '/' + $items.Length); Items = $items; Clickable = $click; ByKey = $byKey; Ms = $sw.ElapsedMilliseconds }
}

function Lookup($Snapshot, [string]$Key) {
    if ($Key -and $Snapshot.ByKey) { return $Snapshot.ByKey[$Key] }
    return $null
}

function Get-Hwnd($Root) { [IntPtr]$Root.Cached.NativeWindowHandle }

# Makes the current picture of the window the comparison baseline.
function Set-Baseline($Root) { [void][GmcSmetaQa.Native]::Fingerprint((Get-Hwnd $Root)) }

function Restore-MainWindow {
    if (-not [GmcSmetaQa.Native]::IsIconic($script:MainHwnd)) { return $false }
    [void][GmcSmetaQa.Native]::ShowWindow($script:MainHwnd, 9)
    Start-Sleep -Milliseconds 500
    [void][GmcSmetaQa.Native]::ShowWindow($script:MainHwnd, 3)
    Start-Sleep -Milliseconds 300
    return $true
}

function Test-Alive($Root) {
    try { return [GmcSmetaQa.Native]::IsWindow((Get-Hwnd $Root)) }
    catch { return $false }
}

function Test-App {
    if ($script:AppExited) { return $false }
    try { $null = [Diagnostics.Process]::GetProcessById($AppPid) }
    catch {
        $script:AppExited = $true
        $script:Stopped = $true
        Note ("ПРИЛОЖЕНИЕ ЗАВЕРШИЛОСЬ (PID $AppPid) после действия №" + $script:Count)
        return $false
    }
    return $true
}

function Test-Budget {
    if ($script:Stopped) { return $true }
    if ($script:Count -ge $MaxActions) { $script:Stopped = $true; $script:Reason = "лимит действий $MaxActions" }
    elseif ((([DateTime]::UtcNow - $script:Started).TotalMinutes) -ge $BudgetMinutes) { $script:Stopped = $true; $script:Reason = "лимит времени $BudgetMinutes мин" }
    return $script:Stopped
}

# Idle = the UI thread answers at once and the process burns no CPU. A quiet window is required because timers tick.
function Wait-Idle {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $maxPing = 0; $busy = 0; $lastBusy = 0; $since = -1; $winCount = -1; $graced = $false; $stable = $false; $failed = 0
    $ticks = 0; $busyTicks = 0; $ring = New-Object 'int[]' 8; $pos = 0
    $cpu0 = [GmcSmetaQa.Native]::CpuMs($AppPid); $lastCpu = $cpu0
    while ($sw.ElapsedMilliseconds -lt $SettleTimeoutMs) {
        if ($script:Stopped) { break }
        $t0 = $sw.ElapsedMilliseconds
        $lat = [GmcSmetaQa.Native]::Ping($script:MainHwnd)
        if ($lat -lt 0) { $failed++; if ($failed -ge 5) { break }; Start-Sleep -Milliseconds 100; continue }
        [GmcSmetaQa.Heartbeat]::Set('ping ok')
        $cpu = [GmcSmetaQa.Native]::CpuMs($AppPid)
        if ($lat -gt $maxPing) { $maxPing = $lat }
        $isBusy = [int]($lat -ge 12 -or ($cpu - $lastCpu) -ge 1)
        $lastCpu = $cpu
        if ($isBusy) { $busy += $lat; $lastBusy = $t0; $graced = $false }
        $busyTicks += $isBusy - $ring[$pos]
        $ring[$pos] = $isBusy
        $pos = ($pos + 1) % 8
        if ($ticks -lt 8) { $ticks++ }
        $wc = [GmcSmetaQa.Native]::Windows($AppPid).Length
        if ($wc -ne $winCount) { $winCount = $wc; $since = -1; $graced = $false }
        if ($ticks -eq 8 -and $busyTicks -gt 1) { $since = -1; $graced = $false }
        if ($since -lt 0) { $since = $t0 }
        if (($t0 - $since) -ge $StableMs -and ($t0 - $lastBusy) -ge $StableMs) {
            if ($graced) { $stable = $true; break }
            $graced = $true
            Start-Sleep -Milliseconds $GraceMs
            continue
        }
        Start-Sleep -Milliseconds 8
    }
    return @{ Ms = $sw.ElapsedMilliseconds; MaxPing = $maxPing; BusyMs = $busy; LastBusyMs = $lastBusy; CpuMs = ([GmcSmetaQa.Native]::CpuMs($AppPid) - $cpu0); Stable = $stable }
}

# Idempotent where possible: re-applying the same action must re-enter the same state.
function Invoke-Open($it) {
    [GmcSmetaQa.Snap]::Refresh($it)
    $e = $it.E; $p = $it.Patterns
    if ($it.TypeName -eq 'MenuItem' -and ($p -band [GmcSmetaQa.Snap]::PExpand)) {
        $ec = $e.GetCurrentPattern($EP)
        if ($ec.Current.ExpandCollapseState -ne [System.Windows.Automation.ExpandCollapseState]::LeafNode) { $ec.Expand(); return 'Expand' }
    }
    if ($p -band [GmcSmetaQa.Snap]::PSelect) { $e.GetCurrentPattern($SP).Select(); return 'Select' }
    if ($p -band [GmcSmetaQa.Snap]::PInvoke) { $e.GetCurrentPattern($IP).Invoke(); return 'Invoke' }
    if ($p -band [GmcSmetaQa.Snap]::PToggle) {
        $t = $e.GetCurrentPattern($TP)
        # Expanders only open (never collapse what the user had open); check boxes are toggled both ways and restored.
        if ($it.TypeName -eq 'CheckBox' -or $t.Current.ToggleState -eq [System.Windows.Automation.ToggleState]::Off) { $t.Toggle(); return 'Toggle' }
        return $null
    }
    if ($p -band [GmcSmetaQa.Snap]::PExpand) { $e.GetCurrentPattern($EP).Expand(); return 'Expand' }
    return $null
}

function Get-SkipReason($it, [bool]$IsMain) {
    $n = $it.Name
    if ($it.Aid -in @('SidebarCollapseButton', 'ShowSidebarButton')) { return 'layout-toggle' }
    if ($n -match '^(Элемент|Item): ') { return 'grid-cell' }
    if (-not $AllowExit -and $n -match '(?i)^(выход|выход из программы|закрыть программу|exit|quit)\b') { return 'exit' }
    if ($n -match '(?i)перезапуск|перезапустить|restart') { return 'restart' }
    if (-not $Destructive -and $n -match '(?i)^(удалить|очистить|delete|purge)\b') { return 'destructive' }
    if (-not $IsMain -and $n -match '(?i)^(закрыть|close)\b') { return 'closes-window' }
    return $null
}

function Get-NewWindows {
    $current = @{}
    $list = New-Object System.Collections.ArrayList
    foreach ($h in [GmcSmetaQa.Native]::Windows($AppPid)) {
        $k = [string]$h
        $current[$k] = $true
        if ($k -eq $script:MainKey -or $script:Known.ContainsKey($k)) { continue }
        $script:Known[$k] = $true
        try { [void]$list.Add($AE::FromHandle($h)) } catch { }
    }
    foreach ($k in @($script:Known.Keys)) { if (-not $current.ContainsKey($k)) { $script:Known.Remove($k) } }
    return ,($list.ToArray())
}

function Get-WindowInfo($el) {
    $c = $el.Cached
    $s = Snap $el
    $items = @($s.Items)
    $texts = @($items | Where-Object { ($_.TypeName -eq 'Text' -or $_.TypeName -eq 'Label') -and $_.Name } | ForEach-Object { $_.Name } | Select-Object -Unique)
    $buttons = @($items | Where-Object { $_.TypeName -eq 'Button' -and $_.Clickable } | ForEach-Object { $_.Name })
    $editors = @($items | Where-Object { $_.TypeName -in @('Edit', 'Document', 'ComboBox', 'Table', 'DataGrid', 'Tree', 'List', 'Calendar', 'Spinner') }).Count
    $unknown = @($buttons | Where-Object { $script:Answers -notcontains $_ }).Count
    $type = if ($c.ControlType) { $c.ControlType.ProgrammaticName.Replace('ControlType.', '') } else { '' }
    # WPF menus, tooltips and dropdowns are top-level "Popup" windows of the process; they belong to the window tree below them.
    $kind = 'window'
    if ($type -eq 'ToolTip' -or $c.ClassName -eq 'tooltips_class32') { $kind = 'tooltip' }
    elseif ($c.ClassName -eq 'Popup' -or ($type -ne 'Window' -and $c.ClassName -ne '#32770')) { $kind = 'popup' }
    elseif ($c.ClassName -eq '#32770') { $kind = 'win32' }
    elseif ($buttons.Count -ge 1 -and $editors -eq 0 -and $unknown -eq 0) { $kind = 'message' }
    New-Object psobject -Property @{
        Kind = $kind; Type = $type; Class = $c.ClassName; Title = $c.Name; Hwnd = [IntPtr]$c.NativeWindowHandle
        Text = ($texts -join ' | '); Buttons = $buttons; Items = $items.Count; Element = $el
    }
}

function Find-Button($Root, [string[]]$Names) {
    $s = Snap $Root
    if ($s.Gone -or $s.Failed) { return $null }
    foreach ($it in $s.Clickable) {
        if ($it.TypeName -eq 'Button' -and ($Names -contains $it.Name)) { return $it }
    }
    return $null
}

function Wait-Gone($el, [int]$Ms = 1500) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt $Ms) {
        if (-not (Test-Alive $el)) { return $true }
        Start-Sleep -Milliseconds 50
    }
    return -not (Test-Alive $el)
}

function Dismiss-Window($info) {
    if (-not (Test-Alive $info.Element)) { return 'closed-by-app' }
    $used = New-Object System.Collections.ArrayList
    if ($info.Kind -eq 'message') {
        $order = if ($Destructive) { @('Удалить', 'Да', 'Yes', 'Отмена', 'Cancel', 'Нет', 'No', 'ОК', 'OK') } else { @('Отмена', 'Cancel', 'Нет', 'No', 'Не сохранять', 'ОК', 'OK', 'Да', 'Yes') }
    }
    elseif ($info.Kind -eq 'win32') { $order = @('Отмена', 'Cancel', 'Закрыть', 'Close', 'Нет', 'No') }
    else { $order = @('Закрыть', 'Close', 'Отмена', 'Cancel', 'Готово', 'Done') }
    foreach ($n in $order) {
        $b = Find-Button $info.Element @($n)
        if ($b) {
            try { $b.E.GetCurrentPattern($IP).Invoke(); [void]$used.Add("button:$n"); break } catch { }
        }
    }
    if ($used.Count -gt 0) { [void](Wait-Gone $info.Element) }
    if (Test-Alive $info.Element) {
        try { $info.Element.GetCurrentPattern($WP).Close(); [void]$used.Add('WindowPattern.Close'); [void](Wait-Gone $info.Element) } catch { }
    }
    if (Test-Alive $info.Element) {
        [void][GmcSmetaQa.Native]::PostMessage($info.Hwnd, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)
        [void]$used.Add('WM_CLOSE')
        [void](Wait-Gone $info.Element)
    }
    if (Test-Alive $info.Element) { [void]$used.Add('STUCK') }
    return ($used -join ',')
}

function Save-Shot($info, [string]$Tag) {
    if ($NoScreenshots) { return $null }
    $safe = if ($info.Title) { $info.Title -replace '[^\w.-]+', '_' } else { 'untitled' }
    if ($safe.Length -gt 50) { $safe = $safe.Substring(0, 50) }
    $name = '{0:d4}-{1}-{2}.png' -f $script:Count, $Tag, $safe
    $path = Join-Path (Join-Path $Out 'shots') $name
    try { if ([GmcSmetaQa.Native]::SaveWindow($info.Hwnd, $path)) { return $name } } catch { }
    return $null
}

function Main-Info {
    New-Object psobject -Property @{ Kind = 'main'; Title = $script:Main.Cached.Name; Hwnd = $script:MainHwnd; Element = $script:Main; Text = ''; Buttons = @() }
}

function Handle-Windows([int]$Depth, $Rec) {
    $guard = 0
    while ($guard -lt 12 -and -not $script:Stopped) {
        $guard++
        $new = Get-NewWindows
        if ($new.Length -eq 0) { break }
        foreach ($el in $new) {
            if ($script:Stopped) { break }
            try { Handle-OneWindow $el $Depth $Rec }
            catch { Note ('WINDOW-ERROR ' + $_.Exception.GetType().Name + ': ' + (Cut $_.Exception.Message) + ' (строка ' + $_.InvocationInfo.ScriptLineNumber + ')') }
        }
    }
}

function Handle-OneWindow($el, [int]$Depth, $Rec) {
    $c = $el.Cached
    if ($c.ClassName -eq 'Popup' -or ($c.ControlType -and $c.ControlType -eq [System.Windows.Automation.ControlType]::ToolTip)) {
        $script:Skipped['popup'] = 1 + [int]$script:Skipped['popup']
        return
    }
    [void](Wait-Idle)
    $info = Get-WindowInfo $el
    # A window just shown may still be an empty shell.
    for ($try = 0; $try -lt 3 -and $info.Items -lt 3 -and (Test-Alive $el); $try++) {
        Start-Sleep -Milliseconds 300
        [void](Wait-Idle)
        $info = Get-WindowInfo $el
    }
    $shot = Save-Shot $info $info.Kind
    $drec = [ordered]@{
        utc = [DateTime]::UtcNow.ToString('O'); action = $script:Count; kind = $info.Kind; type = $info.Type; class = $info.Class
        title = $info.Title; text = $info.Text; buttons = $info.Buttons; shot = $shot; dismiss = $null; stuck = $false
        suspect = [bool]($info.Text -match $script:SuspectRx -or $info.Title -match $script:SuspectRx)
    }
    if ($info.Kind -eq 'window' -and $Depth -le $MaxDepth) {
        Explore -Root $el -Depth $Depth -Path @() -IsMain $false -Scope ('w|' + $info.Class + '|' + $info.Type + '|' + $info.Title)
    }
    if (-not $script:Stopped) { $drec.dismiss = Dismiss-Window $info }
    $drec.stuck = Test-Alive $info.Element
    [IO.File]::AppendAllText($DialogLog, (($drec | ConvertTo-Json -Compress) + "`n"), $script:Utf8)
    $u = $info.Kind + '|' + $info.Title + '|' + $info.Text
    if (-not $script:UniqueDialogs.ContainsKey($u)) { $script:UniqueDialogs[$u] = $drec }
    if ($Rec) { [void]$Rec.dialogs.Add(@{ kind = $info.Kind; title = $info.Title; text = $info.Text; suspect = $drec.suspect }) }
    $flag = if ($drec.suspect) { 'SUSPECT-DIALOG' } else { 'DIALOG' }
    Write-Host ('      + {0} [{1}] «{2}» — {3} (кнопки: {4}) → {5}' -f $flag, $info.Kind, (Cut $info.Title 60), (Cut $info.Text 90), ($info.Buttons -join '/'), $drec.dismiss)
    if ($drec.stuck) { Note ('ОКНО НЕ ЗАКРЫЛОСЬ: ' + $info.Title) }
}

function Get-SelectionBase($Snapshot) {
    $base = New-Object System.Collections.ArrayList
    foreach ($it in $Snapshot.Clickable) {
        if (($it.Patterns -band $PT) -eq 0) { continue }
        [GmcSmetaQa.Snap]::Refresh($it)
        if ($it.Patterns -band [GmcSmetaQa.Snap]::PSelect) { [void]$base.Add(@{ Key = $it.Key; On = $it.Selected; Kind = 'select' }) }
        else { [void]$base.Add(@{ Key = $it.Key; On = ($it.Toggle -eq [System.Windows.Automation.ToggleState]::On); Kind = 'toggle' }) }
    }
    return ,($base.ToArray())
}

# Returns $true when every remembered selection/toggle is still present in the tree.
function Restore-Selection($Root, $Base) {
    $s = Snap $Root
    if ($s.Gone -or $s.Failed) { return $false }
    $allFound = $true
    foreach ($b in $Base) {
        $it = Lookup $s $b.Key
        if (-not $it) { $allFound = $false; continue }
        [GmcSmetaQa.Snap]::Refresh($it)
        $changed = $false
        if ($b.Kind -eq 'select') {
            if ($b.On -and -not $it.Selected) { try { $it.E.GetCurrentPattern($SP).Select(); $changed = $true } catch { } }
        }
        elseif (($it.Toggle -eq [System.Windows.Automation.ToggleState]::On) -ne $b.On) {
            try { $it.E.GetCurrentPattern($TP).Toggle(); $changed = $true } catch { }
        }
        if ($changed) {
            [void](Wait-Idle)
            $s = Snap $Root
            if ($s.Gone -or $s.Failed) { return $false }
        }
    }
    return $allFound
}

function Go-Home {
    for ($i = 0; $i -lt 3; $i++) {
        $s = Snap $script:Main
        if ($s.Gone -or $s.Failed) { return $false }
        $show = $null; $brand = $null
        foreach ($c in $s.Clickable) {
            if ($c.Aid -eq 'ShowSidebarButton') { $show = $c }
            elseif ($c.Aid -eq 'SidebarBrandButton') { $brand = $c }
        }
        if (-not $brand -and -not $show) { return $false }
        try { if ($show) { $show.E.GetCurrentPattern($IP).Invoke() } else { $brand.E.GetCurrentPattern($IP).Invoke() } } catch { return $false }
        [void](Wait-Idle)
        if ($brand -and -not $show) { return $true }
    }
    return $true
}

function Restore-State($Root, [string[]]$Path, [string]$State, $Base, [bool]$IsMain) {
    $cur = Snap $Root
    if ($cur.Gone -or $cur.Failed) { return $false }
    if ($cur.State -eq $State -and (Restore-Selection $Root $Base)) {
        $cur = Snap $Root
        return (-not $cur.Gone -and -not $cur.Failed -and $cur.State -eq $State)
    }
    if ($IsMain) { [void](Go-Home) }
    foreach ($key in $Path) {
        $s = Snap $Root
        if ($s.Gone -or $s.Failed) { return $false }
        $it = Lookup $s $key
        if (-not $it) { Note ('RESTORE-LOST ' + (Cut $key 80)); return $false }
        try { $null = Invoke-Open $it } catch { return $false }
        [void](Wait-Idle)
    }
    [void](Restore-Selection $Root $Base)
    $cur = Snap $Root
    if ($cur.Gone -or $cur.Failed) { return $false }
    if ($cur.State -ne $State) { Note ('RESTORE-MISMATCH ' + (Cut ($Path -join ' > ') 100)); return $false }
    return $true
}

function Invoke-One($Root, $it, [int]$Depth, [string]$Path) {
    [void](Test-App)
    $script:Count++
    $rec = [ordered]@{
        n = $script:Count; utc = [DateTime]::UtcNow.ToString('O'); depth = $Depth; path = $Path
        type = $it.TypeName; name = $it.Name; aid = $it.Aid; action = $null; invokeMs = $null; settleMs = $null
        maxPingMs = 0; busyMs = 0; lastBusyMs = 0; cpuMs = 0; windowsMs = 0; diff = 0; scanMs = $null; elements = $null
        stable = $null; changed = $false; flags = @(); error = $null; shot = $null
        root = ''; dialogs = (New-Object System.Collections.ArrayList)
    }
    $rec.root = if ((Get-Hwnd $Root) -eq $script:MainHwnd) { 'main' } else { Cut $Root.Cached.Name 40 }
    # Anything still open before the click belongs to the previous action; resolve it first.
    Handle-Windows ($Depth + 1) $rec
    [GmcSmetaQa.Heartbeat]::Set(('#' + $script:Count + ' ' + $it.TypeName + ' «' + $it.Name + '»'))
    if (Restore-MainWindow) { Note ('Окно было свёрнуто — восстановлено перед действием №' + $script:Count) }
    $sw = [Diagnostics.Stopwatch]::StartNew()
    try { $rec.action = Invoke-Open $it } catch { $rec.action = 'FAILED'; $rec.error = $_.Exception.GetType().Name + ': ' + (Cut $_.Exception.Message 200) }
    $rec.invokeMs = $sw.ElapsedMilliseconds
    $idle = Wait-Idle
    $rec.settleMs = $sw.ElapsedMilliseconds
    $t1 = $sw.ElapsedMilliseconds
    [void](Test-App)
    if (-not $script:AppExited) { Handle-Windows ($Depth + 1) $rec }
    $rec.windowsMs = $sw.ElapsedMilliseconds - $t1
    if ($rec.dialogs.Count -gt 0 -and -not $script:AppExited) {
        $more = Wait-Idle
        if ($more.MaxPing -gt $idle.MaxPing) { $idle.MaxPing = $more.MaxPing }
        if ($more.LastBusyMs -gt $idle.LastBusyMs) { $idle.LastBusyMs = $more.LastBusyMs }
    }
    $rec.maxPingMs = $idle.MaxPing; $rec.busyMs = $idle.BusyMs; $rec.lastBusyMs = $idle.LastBusyMs; $rec.cpuMs = [Math]::Round($idle.CpuMs); $rec.stable = $idle.Stable
    $rec.changed = $script:AppExited -or [bool]$rec.error
    if (-not $rec.changed) {
        $rec.diff = [GmcSmetaQa.Native]::Fingerprint((Get-Hwnd $Root))
        if ($rec.diff -ge $script:ChangeThreshold -or $rec.diff -lt 0) {
            $rec.changed = $true
            $rec.scanMs = $script:LastScanMs; $rec.elements = $script:LastScanCount
        }
    }
    if ($rec.action -eq $null) { $rec.flags += 'NOOP' }
    if ($rec.error) { $rec.flags += 'UIA-ERROR' }
    if ($idle.MaxPing -ge $FreezeMs) { $rec.flags += 'FREEZE' }
    if ($idle.LastBusyMs -ge $SlowMs -or $rec.settleMs -ge ($SlowMs + $StableMs + $GraceMs)) { $rec.flags += 'SLOW' }
    if (-not $idle.Stable -and -not $script:AppExited -and -not $rec.error) { $rec.flags += 'UNSETTLED' }
    if (@($rec.flags | Where-Object { $_ -in @('SLOW', 'FREEZE', 'UNSETTLED') }).Count -gt 0) { $rec.shot = Save-Shot (Main-Info) 'slow' }
    if ($script:AppExited) { $rec.flags += 'APP-EXITED' }
    if ($rec.dialogs.Count -gt 0) { $rec.flags += 'DIALOG' }
    if (@($rec.dialogs | Where-Object { $_.suspect }).Count -gt 0) { $rec.flags += 'SUSPECT-DIALOG' }
    $flag = $rec.flags -join ','
    [IO.File]::AppendAllText($ActionsLog, (($rec | ConvertTo-Json -Compress -Depth 4) + "`n"), $script:Utf8)
    [void]$script:All.Add($rec)
    if ($flag -ne 'NOOP') {
        Write-Host ('#{0,-5} d{1} {2,-6} отклик {3,5} мс, блок {4,5} мс, CPU {5,5} мс, изм {6,5:P1} {7,-20} {8}' -f $script:Count, $Depth, $rec.action, $rec.settleMs, $rec.maxPingMs, $rec.cpuMs, $(if ($rec.diff -lt 0) { 'n/a' } else { [Math]::Min($rec.diff, 1) }), $flag, (Cut ('«' + $it.Name + '» [' + $it.Aid + ']') 80))
    }
    return $rec
}

function Explore($Root, [int]$Depth, [string[]]$Path, [bool]$IsMain, [string]$Scope, [string]$ParentState = '') {
    if ($script:Stopped -or (Test-Budget)) { return }
    $live = Snap $Root
    if ($live.Gone -or $live.Failed) { return }
    $visited = $script:Visited[$Scope]
    if (-not $visited) {
        $visited = New-Object 'System.Collections.Generic.HashSet[string]'
        $script:Visited[$Scope] = $visited
    }
    $pass = 0; $failures = 0; $sweeps = 0; $lostRestores = 0
    while (-not $script:Stopped) {
        if ($live.Gone -or -not (Test-Alive $Root)) { break }
        if ($live.Failed) {
            $failures++
            if ($failures -ge 4) { $script:Stopped = $true; $script:Reason = 'интерфейс перестал отвечать на запросы'; break }
            Start-Sleep -Milliseconds 200
            $live = Snap $Root
            continue
        }
        $failures = 0
        $state = $live.State
        $base = Get-SelectionBase $live
        Set-Baseline $Root
        # Rows of one grid share a name: three identical rows are enough to judge the row's behaviour.
        $seen = @{}
        $pending = @($live.Clickable | Where-Object { -not $visited.Contains($_.Key) } | Where-Object {
            $base = $_.Key.Substring(0, $_.Key.LastIndexOf('|'))
            $seen[$base] = 1 + [int]$seen[$base]
            $seen[$base] -le 3 })
        if ($pending.Count -eq 0) {
            # Nothing new here. At the root, come back home once more: navigation may have left controls unseen.
            if ($IsMain -and $Depth -eq 0 -and $sweeps -lt 3) {
                $sweeps++
                [void](Go-Home)
                $live = Snap $Root
                if (@($live.Clickable | Where-Object { -not $visited.Contains($_.Key) }).Count -gt 0) { continue }
            }
            break
        }
        $pass++
        if ($pass -gt $MaxPasses) { Note ('MAX-PASSES ' + (Cut $Scope 60)); break }
        $progress = 0; $changed = $false
        foreach ($it in $pending) {
            if ((Test-Budget)) { break }
            [void]$visited.Add($it.Key)
            $cur = Lookup $live $it.Key
            if (-not $cur -or -not [GmcSmetaQa.Snap]::Alive($cur)) { $changed = $true; break }
            $reason = Get-SkipReason $cur $IsMain
            if ($reason) { $script:Skipped[$reason] = 1 + [int]$script:Skipped[$reason]; continue }
            $rec = Invoke-One $Root $cur $Depth ($Path -join ' > ')
            $progress++
            if ($script:Stopped -or $script:AppExited) { break }
            if (-not (Test-Alive $Root)) { break }
            if ($rec.changed) {
                $live = Snap $Root
                if ($live.Gone -or $live.Failed) { $changed = $true; break }
                if ($live.State -ne $state -and $live.State -ne $ParentState) {
                    # A new place (not just a closed menu or a dismissed window that returned us to the parent state).
                    $changed = $true
                    # Main-window navigation is linear; nested windows and dialogs are what bound the depth.
                    $limit = if ($IsMain) { $MaxDepth + 4 } else { $MaxDepth }
                    if ($Depth -lt $limit) {
                        Explore -Root $Root -Depth ($Depth + 1) -Path ($Path + $it.Key) -IsMain $IsMain -Scope $Scope -ParentState $state
                    }
                    else { Note ('MAX-DEPTH ' + (Cut $Scope 40) + ' → состояние после «' + (Cut $it.Name 50) + '» не обходилось') }
                    if ($script:Stopped) { break }
                    if (-not (Restore-State $Root $Path $state $base $IsMain)) { $lostRestores++ }
                    $live = Snap $Root
                    if ($live.Gone -or $live.Failed) { break }
                    Set-Baseline $Root
                    if ($lostRestores -ge 3 -and -not $IsMain) { Note ('Состояние окна не восстанавливается — обход окна остановлен: ' + (Cut $Scope 50)) }
                    break
                }
                # New picture, same controls (sort arrow, counter, closed menu): go on with a fresh tree.
                Set-Baseline $Root
            }
        }
        if (-not $changed -or $progress -eq 0) { break }
        if ($lostRestores -ge 3 -and -not $IsMain) { break }
    }
}

# --- attach ---
$best = -1.0; $fallback = $null; $existing = @()
foreach ($h in [GmcSmetaQa.Native]::Windows($AppPid)) {
    try { $el = $AE::FromHandle($h) } catch { continue }
    if ($el.Cached.ProcessId -ne $AppPid) { continue }
    if ($el.Cached.ControlType -ne [System.Windows.Automation.ControlType]::Window -or $el.Cached.ClassName -eq 'Popup') { $existing += $h; continue }
    $r = $el.Cached.BoundingRectangle
    $area = $r.Width * $r.Height
    if (-not $fallback) { $fallback = $el }
    if ($area -gt $best) { $best = $area; $script:Main = $el }
}
if (-not $script:Main) { $script:Main = $fallback }
if (-not $script:Main) { $activation.Dispose(); throw 'Главное окно ГМЦ-Сметы не найдено: приложение ещё не открылось.' }
$script:MainHwnd = [IntPtr]$script:Main.Cached.NativeWindowHandle
$script:MainKey = [string]$script:MainHwnd
foreach ($h in $existing) { $script:Known[[string]$h] = $true }
# A narrow window hides toolbar buttons and a minimised one exposes nothing: restore and maximise once.
if ([GmcSmetaQa.Native]::IsIconic($script:MainHwnd)) {
    [void][GmcSmetaQa.Native]::ShowWindow($script:MainHwnd, 9)
    Start-Sleep -Milliseconds 800
    Note 'Окно было свёрнуто — восстановлено.'
}
[void][GmcSmetaQa.Native]::ShowWindow($script:MainHwnd, 3)
Start-Sleep -Milliseconds 400
[void](Test-App)

if ($Dump) {
    $d = Snap $script:Main
    'элементов: {0}, кликабельных: {1}, скан {2} мс' -f $d.Items.Length, $d.Clickable.Count, $d.Ms
    foreach ($it in $d.Clickable) {
        '{0,-12} I={1} S={2} E={3} T={4} «{5}» [{6}]' -f $it.TypeName,
            [bool]($it.Patterns -band [GmcSmetaQa.Snap]::PInvoke), [bool]($it.Patterns -band [GmcSmetaQa.Snap]::PSelect),
            [bool]($it.Patterns -band [GmcSmetaQa.Snap]::PExpand), [bool]($it.Patterns -band [GmcSmetaQa.Snap]::PToggle),
            ($it.Name -replace '[\r\n]+', ' '), $it.Aid
    }
    $activation.Dispose()
    exit 0
}

# The sidebar carries navigation; a hidden one (layout toggle) is shown once and never toggled again.
$initial = Snap $script:Main
if (-not $initial.Gone -and -not $initial.Failed) {
    foreach ($it in $initial.Clickable) {
        if ($it.Aid -eq 'ShowSidebarButton') {
            try { $it.E.GetCurrentPattern($IP).Invoke() } catch { }
            [void](Wait-Idle)
            Note 'Боковая панель была скрыта — раскрыта перед прогоном.'
            break
        }
    }
}

# --- watchdog: a single UIA call must never block the report ---
$watchLog = Join-Path $Out 'watchdog.log'
$watch = [powershell]::Create()
$null = $watch.AddScript(@'
param($Log, $Freeze, $Hard)
$reported = [DateTime]::MinValue
$utf8 = New-Object Text.UTF8Encoding $false
while (-not [GmcSmetaQa.Heartbeat]::Finished) {
    Start-Sleep -Milliseconds 200
    $since = [GmcSmetaQa.Heartbeat]::SinceUtc
    $age = ([DateTime]::UtcNow - $since).TotalMilliseconds
    if ($age -gt $Freeze -and $since -ne $reported) {
        $reported = $since
        [IO.File]::AppendAllText($Log, ('FREEZE {0:O} без ответа {1:N0} мс, шаг: {2}' -f [DateTime]::UtcNow, $age, [GmcSmetaQa.Heartbeat]::Info) + "`n", $utf8)
    }
    if ($age -gt ($Hard * 1000)) {
        [IO.File]::AppendAllText($Log, ('HANG {0:O} без ответа {1:N0} мс, шаг: {2}' -f [DateTime]::UtcNow, $age, [GmcSmetaQa.Heartbeat]::Info) + "`n", $utf8)
        [IO.File]::WriteAllText((Join-Path (Split-Path $Log -Parent) 'HANG.txt'), ('Интерфейс не отвечает {0:N0} мс. Последнее действие: {1}' -f $age, [GmcSmetaQa.Heartbeat]::Info), $utf8)
        [Environment]::Exit(3)
    }
}
'@).AddArgument($watchLog).AddArgument($FreezeMs).AddArgument($HardHangSeconds)
$watchHandle = $watch.BeginInvoke()

Write-Host ("Прогон кнопок: PID {0}, окно «{1}», отчёт {2}" -f $AppPid, $script:Main.Cached.Name, $Out)
$exitCode = 0
try {
    Explore -Root $script:Main -Depth 0 -Path @() -IsMain $true -Scope 'main'
}
catch {
    Note ('CAMPAIGN-ERROR ' + $_.Exception.GetType().Name + ': ' + (Cut $_.Exception.Message 300) + ' (строка ' + $_.InvocationInfo.ScriptLineNumber + ')')
    $script:Reason = 'ошибка скрипта: ' + $_.Exception.Message
    $exitCode = 2
}
finally {
    [GmcSmetaQa.Heartbeat]::Finished = $true
    try { $null = $watch.EndInvoke($watchHandle) } catch { }
    $watch.Dispose()
    $activation.Dispose()
}

# --- summary ---
$sb = New-Object System.Text.StringBuilder
$flags = @{}
foreach ($a in $script:All) { foreach ($f in $a.flags) { $flags[$f] = 1 + [int]$flags[$f] } }
$elapsed = ([DateTime]::UtcNow - $script:Started)
[void]$sb.AppendLine(('Прогон кнопок ГМЦ-Сметы. PID {0}, {1:O}, длительность {2:N0} с.' -f $AppPid, $script:Started, $elapsed.TotalSeconds))
[void]$sb.AppendLine(('Останов: {0}' -f $(if ($script:Reason) { $script:Reason } else { 'обход завершён' })))
[void]$sb.AppendLine(('Действий: {0}, окон/диалогов: {1} (уникальных {2}), ошибок сканирования: {3}' -f $script:All.Count, ($flags['DIALOG'] + $flags['SUSPECT-DIALOG']), $script:UniqueDialogs.Count, $script:ScanErrors))
[void]$sb.AppendLine(('Пометки: ' + ((@($flags.Keys | Sort-Object | ForEach-Object { '{0}={1}' -f $_, $flags[$_] })) -join ', ')))
[void]$sb.AppendLine(('Пропущено: ' + ((@($script:Skipped.Keys | Sort-Object | ForEach-Object { '{0}={1}' -f $_, $script:Skipped[$_] })) -join ', ')))
[void]$sb.AppendLine('')
[void]$sb.AppendLine('МЕДЛЕННО (поток UI занят не меньше ' + $SlowMs + ' мс после клика) и ЗАМОРОЗКИ (блок >= ' + $FreezeMs + ' мс):')
foreach ($a in @($script:All | Where-Object { $_.flags -contains 'SLOW' -or $_.flags -contains 'FREEZE' -or $_.flags -contains 'UNSETTLED' } | Sort-Object { -([Math]::Max($_.settleMs, $_.maxPingMs)) })) {
    [void]$sb.AppendLine(('  #{0} d{1} {2,-7} отклик {3,6} мс, блок UI {4,5} мс, CPU {5,5} мс, занят до {6,5} мс {7,-22} {8} [{9}]  путь: {10}' -f $a.n, $a.depth, $a.action, $a.settleMs, $a.maxPingMs, $a.cpuMs, $a.lastBusyMs, ($a.flags -join ','), (Cut $a.name 60), $a.aid, (Cut $a.path 80)))
}
[void]$sb.AppendLine('')
[void]$sb.AppendLine('ОШИБКИ UIA / ЗАВЕРШЕНИЕ:')
foreach ($a in @($script:All | Where-Object { $_.error -or $_.flags -contains 'APP-EXITED' })) {
    [void]$sb.AppendLine(('  #{0} d{1} {2} [{3}] {4}' -f $a.n, $a.depth, (Cut $a.name 70), $a.aid, $a.error))
}
[void]$sb.AppendLine('')
[void]$sb.AppendLine('ДИАЛОГИ И ОКНА (уникальные; * — текст похож на ошибку):')
foreach ($k in @($script:UniqueDialogs.Keys | Sort-Object)) {
    $d = $script:UniqueDialogs[$k]
    $mark = if ($d.suspect) { '*' } else { ' ' }
    $stuck = if ($d.stuck) { ' НЕ ЗАКРЫЛОСЬ' } else { '' }
    [void]$sb.AppendLine((' {0}[{1}] «{2}» — {3} (кнопки: {4}; закрыто: {5}){6}' -f $mark, $d.kind, (Cut $d.title 70), (Cut $d.text 140), ($d.buttons -join '/'), $d.dismiss, $stuck))
}
$summary = $sb.ToString()
[IO.File]::WriteAllText((Join-Path $Out 'summary.txt'), $summary, $script:Utf8)
Write-Host ''
Write-Host $summary
exit $exitCode
