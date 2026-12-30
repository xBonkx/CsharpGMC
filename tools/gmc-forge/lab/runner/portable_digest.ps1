# WinPS 5.1-compatible SHA-256 for a future reviewed exact role wrapper.
# This file only defines a read-only function; no role, process, SQL or environment action.
# Uses the portable ComputeHash/BitConverter route proven by the existing isolated B wrapper.
function Get-ForgePortableRoleSha256([string]$LiteralPath) {
    $ErrorActionPreference = 'Stop'
    if ($LiteralPath -notmatch '^[A-Za-z]:\\[A-Za-z0-9_ .\\-]+$') {
        throw [InvalidOperationException]::new('UNSAFE_DIGEST_PATH')
    }
    $full = [IO.Path]::GetFullPath($LiteralPath)
    if ($full -ine $LiteralPath) { throw [InvalidOperationException]::new('NONCANONICAL_DIGEST_PATH') }
    $part = $full
    while ($part) {
        $item = Get-Item -LiteralPath $part -Force
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw [InvalidOperationException]::new('REPARSE_DIGEST_PATH_REFUSED')
        }
        $parent = [IO.Path]::GetDirectoryName($part)
        if (!$parent -or $parent -eq $part) { break }
        $part = $parent
    }
    $info = Get-Item -LiteralPath $full -Force
    if ($info.PSIsContainer -or $info.Length -gt 268435456) {
        throw [InvalidOperationException]::new('DIGEST_FILE_LIMIT')
    }
    $stream = [IO.File]::Open($full,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        # Do not use newer .NET SHA256.HashData or Convert.ToHexString in WinPS 5.1.
        $result = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','').ToLowerInvariant()
        $after = Get-Item -LiteralPath $full -Force
        if ($stream.Length -ne $info.Length -or $after.Length -ne $info.Length -or
            $after.LastWriteTimeUtc -ne $info.LastWriteTimeUtc) {
            throw [InvalidOperationException]::new('DIGEST_FILE_CHANGED')
        }
        return $result
    } finally { $sha.Dispose(); $stream.Dispose() }
}
