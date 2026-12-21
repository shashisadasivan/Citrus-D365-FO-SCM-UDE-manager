# Strictly PowerShell 5.1+ compatible (avoid ??, ?:, &&, || operators)

function Resolve-UdeManagerExecutable {
    [CmdletBinding()]
    param()

    $repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
    $candidates = @(
        (Join-Path $PSScriptRoot 'CitrusD365UDEManager.exe'),
        (Join-Path $repoRoot 'src\CitrusD365UDEManager\bin\Release\net10.0\CitrusD365UDEManager.exe'),
        (Join-Path $repoRoot 'src\CitrusD365UDEManager\bin\Debug\net10.0\CitrusD365UDEManager.exe')
    )

    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate) {
            return (Resolve-Path -LiteralPath $candidate).Path
        }
    }

    $csproj = Join-Path $repoRoot 'src\CitrusD365UDEManager\CitrusD365UDEManager.csproj'
    if (Test-Path -LiteralPath $csproj) {
        $dotnetCmd = Get-Command -Name 'dotnet' -ErrorAction SilentlyContinue
        if ($null -ne $dotnetCmd) {
            Write-Verbose "Building CitrusD365UDEManager in Release mode..."
            & $dotnetCmd.Source build $csproj -c Release --nologo -v quiet
            if ($LASTEXITCODE -eq 0 -and (Test-Path -LiteralPath $candidates[1])) {
                return (Resolve-Path -LiteralPath $candidates[1]).Path
            }
        }
    }

    throw "CitrusD365UDEManager.exe was not found. Build CitrusD365UDEManager.sln in Release mode first."
}

function Invoke-UdeManagerCli {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string[]]$Arguments,
        [switch]$ParseJson
    )

    $exe = Resolve-UdeManagerExecutable
    $prevEncoding = [Console]::OutputEncoding
    [Console]::OutputEncoding = [System.Text.Encoding]::UTF8

    try {
        $outputLines = & $exe @Arguments
        $exitCode = $LASTEXITCODE
    }
    finally {
        [Console]::OutputEncoding = $prevEncoding
    }

    $joined = ($outputLines | Out-String).Trim()
    if ($exitCode -ne 0) {
        throw "CitrusD365UDEManager exited with code $exitCode. $joined"
    }

    if ($ParseJson) {
        if ([string]::IsNullOrWhiteSpace($joined)) {
            return $null
        }
        return ($joined | ConvertFrom-Json)
    }

    return $joined
}

function Get-D365UdeInventory {
    <#
    .SYNOPSIS
        Scans local Dynamics 365 FinOps UDE folders and LocalDB cross-reference databases.
    #>
    [CmdletBinding()]
    param(
        [string]$Path,
        [int]$LogAgeDays = 14,
        [switch]$SkipLocalDb
    )

    $cliArgs = New-Object System.Collections.Generic.List[string]
    $cliArgs.Add('analyze')
    $cliArgs.Add('--json')
    $cliArgs.Add('--log-age-days')
    $cliArgs.Add([string]$LogAgeDays)

    if (-not [string]::IsNullOrWhiteSpace($Path)) {
        $cliArgs.Add('--path')
        $cliArgs.Add($Path)
    }
    if ($SkipLocalDb) {
        $cliArgs.Add('--skip-localdb')
    }

    return Invoke-UdeManagerCli -Arguments $cliArgs.ToArray() -ParseJson
}

function Get-D365UdeCleanupRecommendation {
    <#
    .SYNOPSIS
        Returns suggested D365 UDE cleanup candidates suitable for inspection or piping to Remove-D365UdeItem.
    #>
    [CmdletBinding()]
    param(
        [string]$Path,
        [int]$LogAgeDays = 14,
        [switch]$SkipLocalDb,
        [ValidateSet('AppVersion', 'XRefBackup', 'EnvironmentConfig', 'OrphanedXRef', 'SymLink', 'Log', 'GhostDatabase')]
        [string[]]$Category,
        [switch]$IncludeSuperseded,
        [switch]$IncludeBroken,
        [switch]$IncludeAll
    )

    $report = Get-D365UdeInventory -Path $Path -LogAgeDays $LogAgeDays -SkipLocalDb:$SkipLocalDb
    if ($null -eq $report -or $null -eq $report.candidates) {
        return
    }

    foreach ($cand in $report.candidates) {
        $include = $false
        if ($IncludeAll) {
            $include = $true
        }
        elseif ($cand.isRecommended) {
            $include = $true
        }
        elseif ($IncludeSuperseded -and $cand.status -eq 'Superseded') {
            $include = $true
        }
        elseif ($IncludeBroken -and $cand.status -eq 'BrokenVersionRef') {
            $include = $true
        }

        if (-not $include) {
            continue
        }

        if ($null -ne $Category -and $Category.Count -gt 0) {
            if ($Category -notcontains $cand.category) {
                continue
            }
        }

        # Normalize capitalized properties alongside JSON properties for ergonomic PS tables & pipeline
        $cand | Add-Member -NotePropertyName 'Id' -NotePropertyValue $cand.id -Force
        $cand | Add-Member -NotePropertyName 'Category' -NotePropertyValue $cand.category -Force
        $cand | Add-Member -NotePropertyName 'Name' -NotePropertyValue $cand.name -Force
        $cand | Add-Member -NotePropertyName 'SizeFormatted' -NotePropertyValue $cand.sizeFormatted -Force
        $cand | Add-Member -NotePropertyName 'Status' -NotePropertyValue $cand.status -Force
        Write-Output $cand
    }
}

function Remove-D365UdeItem {
    <#
    .SYNOPSIS
        Safely cleans selected or recommended D365 UDE items (supports -WhatIf, Recycle Bin / -Permanent, and -Cascade).
    #>
    [CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'High', DefaultParameterSetName = 'ById')]
    param(
        [Parameter(ParameterSetName = 'ById', ValueFromPipeline = $true, ValueFromPipelineByPropertyName = $true)]
        [string[]]$Id,

        [Parameter(ParameterSetName = 'Recommended')]
        [switch]$Recommended,

        [switch]$IncludeSuperseded,
        [switch]$IncludeBroken,
        [switch]$IncludeOldLogs,
        [switch]$IncludeGhostDbs,
        [string]$Path,
        [int]$LogAgeDays = 14,
        [switch]$SkipLocalDb,
        [switch]$Cascade,
        [switch]$Permanent,
        [switch]$Force
    )

    begin {
        $collectedIds = New-Object System.Collections.Generic.List[string]
    }

    process {
        if ($null -ne $Id) {
            foreach ($entry in $Id) {
                if (-not [string]::IsNullOrWhiteSpace($entry)) {
                    $collectedIds.Add($entry)
                }
            }
        }
    }

    end {
        $cliArgs = New-Object System.Collections.Generic.List[string]
        $cliArgs.Add('clean')
        $cliArgs.Add('--json')
        $cliArgs.Add('--log-age-days')
        $cliArgs.Add([string]$LogAgeDays)

        if (-not [string]::IsNullOrWhiteSpace($Path)) {
            $cliArgs.Add('--path')
            $cliArgs.Add($Path)
        }
        if ($SkipLocalDb) {
            $cliArgs.Add('--skip-localdb')
        }
        if ($collectedIds.Count -gt 0) {
            $cliArgs.Add('--ids')
            $cliArgs.Add(($collectedIds -join ','))
        }
        if ($Recommended -or ($collectedIds.Count -eq 0 -and -not $IncludeSuperseded -and -not $IncludeBroken -and -not $IncludeOldLogs -and -not $IncludeGhostDbs)) {
            $cliArgs.Add('--recommended')
        }
        if ($IncludeSuperseded) {
            $cliArgs.Add('--include-superseded')
        }
        if ($IncludeBroken) {
            $cliArgs.Add('--include-broken')
        }
        if ($IncludeOldLogs) {
            $cliArgs.Add('--include-old-logs')
        }
        if ($IncludeGhostDbs) {
            $cliArgs.Add('--include-ghost-dbs')
        }
        if ($Cascade) {
            $cliArgs.Add('--cascade')
        }
        if ($Permanent) {
            $cliArgs.Add('--permanent')
        }
        if ($Force) {
            $cliArgs.Add('--force')
        }

        $targetDesc = if ($collectedIds.Count -gt 0) { ($collectedIds -join ', ') } else { 'Selected/Recommended D365 UDE items' }
        $modeLabel = if ($Permanent) { 'Permanently delete (junction-safe & LocalDB-detach)' } else { 'Move to Recycle Bin (junction-safe & LocalDB-detach)' }

        if ($WhatIfPreference) {
            [void]$PSCmdlet.ShouldProcess($targetDesc, $modeLabel)
            $cliArgs.Add('--what-if')
            return Invoke-UdeManagerCli -Arguments $cliArgs.ToArray() -ParseJson
        }

        if ($PSCmdlet.ShouldProcess($targetDesc, $modeLabel)) {
            $cliArgs.Add('--yes')
            return Invoke-UdeManagerCli -Arguments $cliArgs.ToArray() -ParseJson
        }
    }
}

function Export-D365UdeCleanupScript {
    <#
    .SYNOPSIS
        Generates a standalone reviewable PowerShell cleanup script with -WhatIf support.
    #>
    [CmdletBinding()]
    param(
        [string]$Path,
        [int]$LogAgeDays = 14,
        [string[]]$Id,
        [switch]$Recommended,
        [switch]$IncludeSuperseded,
        [switch]$IncludeBroken,
        [switch]$Cascade,
        [switch]$Permanent,
        [switch]$SkipLocalDb,
        [string]$OutFile
    )

    $cliArgs = New-Object System.Collections.Generic.List[string]
    $cliArgs.Add('export-script')
    $cliArgs.Add('--log-age-days')
    $cliArgs.Add([string]$LogAgeDays)

    if (-not [string]::IsNullOrWhiteSpace($Path)) {
        $cliArgs.Add('--path')
        $cliArgs.Add($Path)
    }
    if ($null -ne $Id -and $Id.Count -gt 0) {
        $cliArgs.Add('--ids')
        $cliArgs.Add(($Id -join ','))
    }
    if ($Recommended -or (($null -eq $Id -or $Id.Count -eq 0) -and -not $IncludeSuperseded -and -not $IncludeBroken)) {
        $cliArgs.Add('--recommended')
    }
    if ($IncludeSuperseded) {
        $cliArgs.Add('--include-superseded')
    }
    if ($IncludeBroken) {
        $cliArgs.Add('--include-broken')
    }
    if ($Cascade) {
        $cliArgs.Add('--cascade')
    }
    if ($Permanent) {
        $cliArgs.Add('--permanent')
    }
    if ($SkipLocalDb) {
        $cliArgs.Add('--skip-localdb')
    }
    if (-not [string]::IsNullOrWhiteSpace($OutFile)) {
        $cliArgs.Add('--out')
        $cliArgs.Add($OutFile)
    }

    return Invoke-UdeManagerCli -Arguments $cliArgs.ToArray()
}

function Start-D365UdeManager {
    <#
    .SYNOPSIS
        Starts the CitrusD365UDEManager local web dashboard server and opens your browser.
    #>
    [CmdletBinding()]
    param(
        [string]$Path,
        [int]$Port = 5077,
        [int]$LogAgeDays = 14,
        [switch]$SkipLocalDb,
        [switch]$NoBrowser
    )

    $exe = Resolve-UdeManagerExecutable
    $cliArgs = New-Object System.Collections.Generic.List[string]
    $cliArgs.Add('serve')
    $cliArgs.Add('--port')
    $cliArgs.Add([string]$Port)
    $cliArgs.Add('--log-age-days')
    $cliArgs.Add([string]$LogAgeDays)

    if (-not [string]::IsNullOrWhiteSpace($Path)) {
        $cliArgs.Add('--path')
        $cliArgs.Add($Path)
    }
    if ($SkipLocalDb) {
        $cliArgs.Add('--skip-localdb')
    }
    if ($NoBrowser) {
        $cliArgs.Add('--no-browser')
    }

    & $exe @($cliArgs.ToArray())
}

Export-ModuleMember -Function @(
    'Get-D365UdeInventory',
    'Get-D365UdeCleanupRecommendation',
    'Remove-D365UdeItem',
    'Export-D365UdeCleanupScript',
    'Start-D365UdeManager'
)
