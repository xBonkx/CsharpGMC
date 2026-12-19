# Samples the requests the app is running on SQL Server: sys.dm_exec_requests of one login, every ~0.5 ms.
# Read-only. Needs a login with VIEW SERVER STATE on the server (Windows authentication of the caller).
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File Measure-SqlRequests.ps1 -OutFile requests.tsv -Seconds 90 -Login DOMAIN\GmcSmetaS01
#
# Output TSV: qpc (Stopwatch ticks, same clock as Measure-TabLatency.ps1), utc, session, request, status,
# command, wait type, wait ms, server elapsed ms, server cpu ms, logical reads, statement offsets, statement text.
# A request seen in consecutive polls with the same key is one execution; "status = running" with
# server cpu close to server elapsed means the time is spent on the server, not in the network.
param(
    [Parameter(Mandatory = $true)][string]$OutFile,
    [int]$Seconds = 90,
    [string]$Server = 'localhost',
    [string]$Login = ($env:COMPUTERNAME + '\GmcSmetaS01')
)
$ErrorActionPreference = 'Stop'
$query = @"
set nocount on;
select r.session_id, r.request_id, r.status, r.command, isnull(r.wait_type,''), r.wait_time, r.total_elapsed_time, r.cpu_time, r.logical_reads,
       r.statement_start_offset, r.statement_end_offset, isnull(t.text,'')
from sys.dm_exec_requests r outer apply sys.dm_exec_sql_text(r.sql_handle) t
join sys.dm_exec_sessions s on s.session_id = r.session_id
where s.is_user_process = 1 and r.session_id <> @@spid and s.login_name = @login
"@
Add-Type -AssemblyName System.Data
$connectionString = 'Data Source=' + $Server + ';Initial Catalog=master;Integrated Security=True;Encrypt=False;Connect Timeout=10'
$conn = New-Object System.Data.SqlClient.SqlConnection $connectionString
$conn.Open()
$cmd = $conn.CreateCommand(); $cmd.CommandText = $query
$cmd.Parameters.Add('@login', [System.Data.SqlDbType]::NVarChar, 128) | Out-Null
$cmd.Parameters['@login'].Value = $Login
$writer = New-Object System.IO.StreamWriter($OutFile, $false, (New-Object System.Text.UTF8Encoding($false)))
$writer.WriteLine("qpc`tutc`tsession`trequest`tstatus`tcommand`twait`twaitMs`telapsedMs`tcpuMs`treads`tstartOff`tendOff`ttext")
$sw = [Diagnostics.Stopwatch]::StartNew(); $ticks = [Diagnostics.Stopwatch]::GetTimestamp(); $utc0 = [DateTime]::UtcNow
$polls = 0; $rows = 0
while ($sw.ElapsedMilliseconds -lt $Seconds * 1000) {
    $now = [Diagnostics.Stopwatch]::GetTimestamp()
    $stamp = $utc0.AddTicks([long](($now - $ticks) * 1e7 / [Diagnostics.Stopwatch]::Frequency))
    try {
        $r = $cmd.ExecuteReader()
        while ($r.Read()) {
            $start = if ($r.IsDBNull(9)) { 0 } else { [int]($r.GetValue(9) / 2) }
            $len = if ($r.IsDBNull(10)) { 800 } else { [int](($r.GetValue(10) - $r.GetValue(9)) / 2) }
            if ($len -le 0 -or $len -gt 800) { $len = 800 }
            $text = if ($r.IsDBNull(11)) { '' } else { $r.GetString(11) }
            if ($start -lt $text.Length) { $text = $text.Substring($start) } else { $text = '' }
            if ($text.Length -gt $len) { $text = $text.Substring(0, $len) }
            $text = $text.Replace("`t", ' ').Replace("`r", ' ').Replace("`n", ' ')
            $writer.WriteLine(($now, $stamp.ToString('O'), $r.GetValue(0), $r.GetValue(1), $r.GetValue(2), $r.GetValue(3), $r.GetValue(4), $r.GetValue(5), $r.GetValue(6), $r.GetValue(7), $r.GetValue(8), $r.GetValue(9), $r.GetValue(10), $text -join "`t"))
            $rows++
        }
        $r.Close()
    } catch { $writer.WriteLine("ERR`t" + $_.Exception.Message); try { if ($r -and -not $r.IsClosed) { $r.Close() } } catch { } }
    $polls++
}
$writer.Close(); $conn.Close()
"polls $polls rows $rows in $([int]$sw.ElapsedMilliseconds) ms"
