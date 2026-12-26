# Isolate release acceptance from earlier application/test processes. Never
# persist or log environment values, and never modify User/Machine settings.
$ErrorActionPreference = 'Stop'
$keys = @([Environment]::GetEnvironmentVariables('Process').Keys)
foreach ($key in $keys) {
    if ([string]$key -like 'GMC_*') {
        [Environment]::SetEnvironmentVariable([string]$key,$null,'Process')
    }
}
if (@([Environment]::GetEnvironmentVariables('Process').Keys | Where-Object { [string]$_ -like 'GMC_*' }).Count -ne 0) {
    throw 'Inherited GMC environment isolation failed.'
}
