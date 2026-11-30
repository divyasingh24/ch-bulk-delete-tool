<#
  Content Hub bulk delete tool: guided run.
  Asks for the instance, the definition and the range, then runs find, backup or delete.
  The client secret and password are asked for by the tool itself, hidden while you type.

  Usage:  .\run.ps1
#>

$ErrorActionPreference = "Stop"
$startDir = (Get-Location).Path
Set-Location (Join-Path $PSScriptRoot "src")

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Write-Host "The .NET 8 SDK is not installed. Get it from https://dotnet.microsoft.com/download/dotnet/8.0" -ForegroundColor Red
    exit 1
}

function Ask([string]$label, [string]$default = "") {
    $suffix = if ($default) { " [$default]" } else { "" }
    $value = Read-Host "$label$suffix"
    if ([string]::IsNullOrWhiteSpace($value)) { return $default }
    return $value.Trim()
}

Write-Host ""
Write-Host "Content Hub bulk delete tool" -ForegroundColor Cyan
Write-Host "find and backup change nothing. delete always backs up first and asks you to confirm."
Write-Host ""

$command = Ask "Command (find / backup / delete)" "find"
if ($command -notin @("find", "backup", "delete")) { Write-Host "Unknown command: $command" -ForegroundColor Red; exit 1 }

$host_     = Ask "Content Hub URL (e.g. https://<instance>.sitecorecontenthub.cloud)"
$clientId  = Ask "OAuth client ID"
$username  = Ask "User name"
$definition = Ask "Entity definition" "M.Asset"

Write-Host ""
Write-Host "Choose a range (press Enter to skip any of them; at least one is needed):"
$fromId       = Ask "  From ID"
$toId         = Ask "  To ID"
$createdFrom  = Ask "  Created from (yyyy-MM-dd, UTC)"
$createdTo    = Ask "  Created to   (yyyy-MM-dd, UTC, included)"
$modifiedFrom = Ask "  Modified from (yyyy-MM-dd, UTC)"
$modifiedTo   = Ask "  Modified to   (yyyy-MM-dd, UTC, included)"
$idsFile      = Ask "  IDs file (one ID per line)"

$toolArgs = @($command, "--host=$host_", "--client-id=$clientId", "--username=$username", "--definition=$definition")
if ($fromId)       { $toolArgs += "--from-id=$fromId" }
if ($toId)         { $toolArgs += "--to-id=$toId" }
if ($createdFrom)  { $toolArgs += "--created-from=$createdFrom" }
if ($createdTo)    { $toolArgs += "--created-to=$createdTo" }
if ($modifiedFrom) { $toolArgs += "--modified-from=$modifiedFrom" }
if ($modifiedTo)   { $toolArgs += "--modified-to=$modifiedTo" }
if ($idsFile) {
    $full = if ([System.IO.Path]::IsPathRooted($idsFile)) { $idsFile } else { Join-Path $startDir $idsFile }
    if (-not (Test-Path $full)) { Write-Host "IDs file not found: $full" -ForegroundColor Red; exit 1 }
    $toolArgs += "--ids=$full"
}

Write-Host ""
Write-Host "Running: dotnet run -- $($toolArgs -join ' ')" -ForegroundColor DarkGray
Write-Host ""
dotnet run -- @toolArgs
exit $LASTEXITCODE
