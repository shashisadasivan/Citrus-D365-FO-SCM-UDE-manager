[CmdletBinding()]
param(
    [string]$Path,
    [int]$Port = 5077,
    [int]$LogAgeDays = 14,
    [switch]$SkipLocalDb,
    [switch]$NoBrowser
)

$moduleManifest = Join-Path $PSScriptRoot 'powershell\CitrusD365UDEManager\CitrusD365UDEManager.psd1'
Import-Module -Name $moduleManifest -Force

$startParams = @{
    Port       = $Port
    LogAgeDays = $LogAgeDays
}

if (-not [string]::IsNullOrWhiteSpace($Path)) {
    $startParams['Path'] = $Path
}
if ($SkipLocalDb) {
    $startParams['SkipLocalDb'] = $true
}
if ($NoBrowser) {
    $startParams['NoBrowser'] = $true
}

Start-D365UdeManager @startParams
