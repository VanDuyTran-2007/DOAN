[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $PoolerHost,
    [Parameter(Mandatory)]
    [string] $PoolerUsername,
    [Parameter(Mandatory)]
    [string] $RootCertificate
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot '../src/CineBook.Api/CineBook.Api.csproj'
if ($PoolerHost -notmatch '^[a-z0-9-]+\.pooler\.supabase\.com$' -or
    $PoolerUsername -notmatch '^postgres\.[a-z0-9]+$') {
    throw 'Use Host and User from the Supabase Session pooler connection details.'
}
$certificate = (Get-Item -LiteralPath $RootCertificate).FullName
$password = Read-Host 'Supabase database password' -AsSecureString
$connection = [System.Data.Common.DbConnectionStringBuilder]::new()
try {
    $connection['Host'] = $PoolerHost
    $connection['Port'] = 5432
    $connection['Database'] = 'postgres'
    $connection['Username'] = $PoolerUsername
    $connection['Password'] = [System.Net.NetworkCredential]::new('', $password).Password
    if (!$connection['Password']) { throw 'Database password is required.' }
    $connection['SSL Mode'] = 'VerifyFull'
    $connection['Root Certificate'] = $certificate
    @{ 'ConnectionStrings:Supabase' = $connection.ConnectionString } |
        ConvertTo-Json -Compress | dotnet user-secrets set --project $project | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not save the Supabase connection.' }
    Write-Host 'Saved the Supabase connection for CineBook.Api in Development.'
} finally {
    $connection.Clear()
    $password.Dispose()
}
