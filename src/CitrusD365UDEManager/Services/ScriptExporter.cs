using System.Text;
using CitrusD365UDEManager.Models;

namespace CitrusD365UDEManager.Services;

public sealed class ScriptExporter
{
    private readonly UdeAnalyzer _analyzer;

    public ScriptExporter(UdeAnalyzer analyzer)
    {
        _analyzer = analyzer;
    }

    public string ExportPowerShellScript(UdeAnalysisReport report, ExportScriptRequest request)
    {
        var sim = _analyzer.SimulateCascade(report, new CascadeSimulationRequest
        {
            Path = report.RootPath,
            LogAgeDays = report.LogAgeDays,
            SkipLocalDb = request.SkipLocalDb,
            SelectedIds = request.SelectedIds,
            AutoIncludeCascade = request.AutoIncludeCascade
        });

        var candidateMap = report.Candidates.ToDictionary(c => c.Id, StringComparer.OrdinalIgnoreCase);
        var appMap = report.AppVersions.ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase);
        var cfgMap = report.Configurations.ToDictionary(c => c.Id, StringComparer.OrdinalIgnoreCase);
        var symMap = report.SymLinks.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
        var logMap = report.Logs.ToDictionary(l => l.Id, StringComparer.OrdinalIgnoreCase);
        var ghostMap = report.GhostDatabases.ToDictionary(g => g.Id, StringComparer.OrdinalIgnoreCase);

        var effectiveSet = new HashSet<string>(sim.EffectiveSelectedIds, StringComparer.OrdinalIgnoreCase);
        var orderedIds = sim.EffectiveSelectedIds
            .OrderBy(GetExecutionOrder)
            .ThenBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var sb = new StringBuilder();
        sb.AppendLine("<#");
        sb.AppendLine(".SYNOPSIS");
        sb.AppendLine("    CitrusD365UDEManager generated cleanup script for Dynamics 365 FinOps UDE.");
        sb.AppendLine(".DESCRIPTION");
        sb.AppendLine($"    Root Path       : {report.RootPath}");
        sb.AppendLine($"    Generated At    : {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"    Selected Items  : {orderedIds.Count}");
        sb.AppendLine($"    Est. Reclaim    : {sim.TotalReclaimFormatted}");
        sb.AppendLine($"    Default Mode    : {(request.Permanent ? "Permanent Delete" : "Recycle Bin")}");
        sb.AppendLine("    Supports -WhatIf and -Confirm for safe dry-run execution.");
        sb.AppendLine("#>");
        sb.AppendLine("[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'High')]");
        sb.AppendLine("param(");
        sb.AppendLine($"    [bool]$Permanent = {(request.Permanent ? "$true" : "$false")}");
        sb.AppendLine(")");
        sb.AppendLine();
        sb.AppendLine("$ErrorActionPreference = 'Stop'");
        sb.AppendLine("if (-not $Permanent) {");
        sb.AppendLine("    Add-Type -AssemblyName Microsoft.VisualBasic");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("function Invoke-LocalDbSql {");
        sb.AppendLine("    param([string]$ServerName, [string]$Sql)");
        sb.AppendLine("    $conn = New-Object System.Data.SqlClient.SqlConnection \"Server=$ServerName;Integrated Security=true;Connection Timeout=10\"");
        sb.AppendLine("    $conn.Open()");
        sb.AppendLine("    try {");
        sb.AppendLine("        $cmd = $conn.CreateCommand()");
        sb.AppendLine("        $cmd.CommandTimeout = 60");
        sb.AppendLine("        $cmd.CommandText = $Sql");
        sb.AppendLine("        [void]$cmd.ExecuteNonQuery()");
        sb.AppendLine("    } finally {");
        sb.AppendLine("        $conn.Close()");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("function Dismount-UdeLocalDb {");
        sb.AppendLine("    param([string]$ServerName, [string]$DatabaseName, [string]$StateDesc)");
        sb.AppendLine("    $escapedBracket = $DatabaseName.Replace(']', ']]')");
        sb.AppendLine("    $escapedQuote = $DatabaseName.Replace(\"'\", \"''\")");
        sb.AppendLine("    if ($StateDesc -eq 'ONLINE') {");
        sb.AppendLine("        $sql = \"ALTER DATABASE [$escapedBracket] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; EXEC sp_detach_db @dbname = N'$escapedQuote', @skipchecks = 'true';\"");
        sb.AppendLine("    } else {");
        sb.AppendLine("        $sql = \"EXEC sp_detach_db @dbname = N'$escapedQuote', @skipchecks = 'true';\"");
        sb.AppendLine("    }");
        sb.AppendLine("    Invoke-LocalDbSql -ServerName $ServerName -Sql $sql");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("function Remove-JunctionSafe {");
        sb.AppendLine("    param([string]$DirectoryPath, [bool]$DeletePermanently)");
        sb.AppendLine("    if (-not (Test-Path -LiteralPath $DirectoryPath)) { return }");
        sb.AppendLine("    $stack = New-Object System.Collections.Generic.Stack[System.IO.DirectoryInfo]");
        sb.AppendLine("    $stack.Push((Get-Item -LiteralPath $DirectoryPath -Force))");
        sb.AppendLine("    $reparse = New-Object System.Collections.Generic.List[string]");
        sb.AppendLine("    while ($stack.Count -gt 0) {");
        sb.AppendLine("        $curr = $stack.Pop()");
        sb.AppendLine("        if (($curr.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {");
        sb.AppendLine("            $reparse.Add($curr.FullName)");
        sb.AppendLine("            continue");
        sb.AppendLine("        }");
        sb.AppendLine("        foreach ($entry in $curr.EnumerateFileSystemInfos()) {");
        sb.AppendLine("            if (($entry.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {");
        sb.AppendLine("                $reparse.Add($entry.FullName)");
        sb.AppendLine("            } elseif ($entry -is [System.IO.DirectoryInfo]) {");
        sb.AppendLine("                $stack.Push($entry)");
        sb.AppendLine("            }");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine("    foreach ($rp in ($reparse | Sort-Object Length -Descending)) {");
        sb.AppendLine("        if (Test-Path -LiteralPath $rp) {");
        sb.AppendLine("            if ((Get-Item -LiteralPath $rp -Force).PSIsContainer) {");
        sb.AppendLine("                [System.IO.Directory]::Delete($rp, $false)");
        sb.AppendLine("            } else {");
        sb.AppendLine("                [System.IO.File]::Delete($rp)");
        sb.AppendLine("            }");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine("    if (Test-Path -LiteralPath $DirectoryPath) {");
        sb.AppendLine("        if ($DeletePermanently) {");
        sb.AppendLine("            Remove-Item -LiteralPath $DirectoryPath -Recurse -Force");
        sb.AppendLine("        } else {");
        sb.AppendLine("            [Microsoft.VisualBasic.FileIO.FileSystem]::DeleteDirectory($DirectoryPath, 'OnlyErrorDialogs', 'SendToRecycleBin')");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("function Remove-FileSafe {");
        sb.AppendLine("    param([string]$FilePath, [bool]$DeletePermanently)");
        sb.AppendLine("    if (-not (Test-Path -LiteralPath $FilePath)) { return }");
        sb.AppendLine("    if ($DeletePermanently) {");
        sb.AppendLine("        Remove-Item -LiteralPath $FilePath -Force");
        sb.AppendLine("    } else {");
        sb.AppendLine("        [Microsoft.VisualBasic.FileIO.FileSystem]::DeleteFile($FilePath, 'OnlyErrorDialogs', 'SendToRecycleBin')");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        sb.AppendLine();

        foreach (var id in orderedIds)
        {
            if (!candidateMap.TryGetValue(id, out var cand))
            {
                continue;
            }

            if (cand.IsProtected)
            {
                sb.AppendLine($"# SKIPPED PROTECTED ITEM: {cand.Id} ({cand.Name}) - {cand.ProtectionReason}");
                sb.AppendLine();
                continue;
            }

            sb.AppendLine($"# [{cand.Category}] {cand.Name} ({cand.SizeFormatted}) - {cand.Reason}");

            if (ghostMap.TryGetValue(id, out var ghost))
            {
                var bracketed = ghost.DatabaseName.Replace("]", "]]");
                sb.AppendLine($"if ($PSCmdlet.ShouldProcess('{EscapePs(ghost.DatabaseName)}', 'DROP ghost LocalDB database')) {{");
                sb.AppendLine($"    Invoke-LocalDbSql -ServerName '{EscapePs(ghost.ServerName)}' -Sql 'DROP DATABASE [{EscapePs(bracketed)}];'");
                sb.AppendLine("}");
            }
            else if (cfgMap.TryGetValue(id, out var cfg))
            {
                foreach (var db in cfg.AttachedDatabases.Where(d => !d.IsGhost))
                {
                    sb.AppendLine($"if ($PSCmdlet.ShouldProcess('{EscapePs(db.DatabaseName)}', 'Detach LocalDB database')) {{");
                    sb.AppendLine($"    Dismount-UdeLocalDb -ServerName '{EscapePs(db.ServerName)}' -DatabaseName '{EscapePs(db.DatabaseName)}' -StateDesc '{EscapePs(db.StateDesc)}'");
                    sb.AppendLine("}");
                }

                if (cfg.HasXrefFolder && !string.IsNullOrWhiteSpace(cfg.XrefFolderPath))
                {
                    sb.AppendLine($"if ($PSCmdlet.ShouldProcess('{EscapePs(cfg.XrefFolderPath)}', 'Remove XRef DB folder')) {{");
                    sb.AppendLine($"    Remove-JunctionSafe -DirectoryPath '{EscapePs(cfg.XrefFolderPath)}' -DeletePermanently $Permanent");
                    sb.AppendLine("}");
                }

                if (cfg.HasJson && !string.IsNullOrWhiteSpace(cfg.JsonPath))
                {
                    sb.AppendLine($"if ($PSCmdlet.ShouldProcess('{EscapePs(cfg.JsonPath)}', 'Remove XPPConfig JSON')) {{");
                    sb.AppendLine($"    Remove-FileSafe -FilePath '{EscapePs(cfg.JsonPath)}' -DeletePermanently $Permanent");
                    sb.AppendLine("}");
                }
            }
            else if (symMap.TryGetValue(id, out var sym))
            {
                sb.AppendLine($"if ($PSCmdlet.ShouldProcess('{EscapePs(sym.Path)}', 'Unlink junctions and remove RuntimeSymLinks folder')) {{");
                sb.AppendLine($"    Remove-JunctionSafe -DirectoryPath '{EscapePs(sym.Path)}' -DeletePermanently $Permanent");
                sb.AppendLine("}");
            }
            else if (appMap.TryGetValue(id, out var app))
            {
                sb.AppendLine($"if ($PSCmdlet.ShouldProcess('{EscapePs(app.Path)}', 'Remove AppVersion folder')) {{");
                sb.AppendLine($"    Remove-JunctionSafe -DirectoryPath '{EscapePs(app.Path)}' -DeletePermanently $Permanent");
                sb.AppendLine("}");
            }
            else if (id.StartsWith("bak:", StringComparison.OrdinalIgnoreCase))
            {
                var version = id["bak:".Length..];
                if (effectiveSet.Contains($"appver:{version}"))
                {
                    sb.AppendLine($"# Already covered by parent AppVersion {version}");
                }
                else
                {
                    sb.AppendLine($"if ($PSCmdlet.ShouldProcess('{EscapePs(cand.Path)}', 'Remove DYNAMICSXREFDB.bak')) {{");
                    sb.AppendLine($"    Remove-FileSafe -FilePath '{EscapePs(cand.Path)}' -DeletePermanently $Permanent");
                    sb.AppendLine("}");
                }
            }
            else if (logMap.TryGetValue(id, out var log))
            {
                sb.AppendLine($"if ($PSCmdlet.ShouldProcess('{EscapePs(log.Path)}', 'Remove old log file')) {{");
                sb.AppendLine($"    Remove-FileSafe -FilePath '{EscapePs(log.Path)}' -DeletePermanently $Permanent");
                sb.AppendLine("}");
            }

            sb.AppendLine();
        }

        sb.AppendLine("Write-Host 'Cleanup script finished.' -ForegroundColor Green");
        return sb.ToString();
    }

    private static int GetExecutionOrder(string id)
    {
        if (id.StartsWith("ghostdb:", StringComparison.OrdinalIgnoreCase)) return 0;
        if (id.StartsWith("config:", StringComparison.OrdinalIgnoreCase)) return 1;
        if (id.StartsWith("xref:", StringComparison.OrdinalIgnoreCase)) return 1;
        if (id.StartsWith("symlink:", StringComparison.OrdinalIgnoreCase)) return 2;
        if (id.StartsWith("appver:", StringComparison.OrdinalIgnoreCase)) return 3;
        if (id.StartsWith("bak:", StringComparison.OrdinalIgnoreCase)) return 4;
        if (id.StartsWith("log:", StringComparison.OrdinalIgnoreCase)) return 5;
        return 6;
    }

    private static string EscapePs(string value) => value.Replace("'", "''");
}
