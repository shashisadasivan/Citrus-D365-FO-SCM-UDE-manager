using System.Runtime.InteropServices;
using CitrusD365UDEManager.Models;

namespace CitrusD365UDEManager.Services;

public sealed class DeletionService
{
    private readonly LocalDbService _localDb;
    private readonly UdeAnalyzer _analyzer;

    public DeletionService(LocalDbService localDb, UdeAnalyzer analyzer)
    {
        _localDb = localDb;
        _analyzer = analyzer;
    }

    public async Task<DeleteReport> ExecuteAsync(
        UdeAnalysisReport report,
        DeleteRequest request,
        CancellationToken ct = default)
    {
        var sim = _analyzer.SimulateCascade(report, new CascadeSimulationRequest
        {
            Path = report.RootPath,
            LogAgeDays = report.LogAgeDays,
            SkipLocalDb = request.SkipLocalDb,
            SelectedIds = request.SelectedIds,
            AutoIncludeCascade = request.AutoIncludeCascade
        });

        var effectiveSet = new HashSet<string>(sim.EffectiveSelectedIds, StringComparer.OrdinalIgnoreCase);
        var candidateMap = report.Candidates.ToDictionary(c => c.Id, StringComparer.OrdinalIgnoreCase);
        var appMap = report.AppVersions.ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase);
        var cfgMap = report.Configurations.ToDictionary(c => c.Id, StringComparer.OrdinalIgnoreCase);
        var symMap = report.SymLinks.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
        var logMap = report.Logs.ToDictionary(l => l.Id, StringComparer.OrdinalIgnoreCase);
        var ghostMap = report.GhostDatabases.ToDictionary(g => g.Id, StringComparer.OrdinalIgnoreCase);

        // Sort into safe dependency execution order:
        // 0: ghostdb, 1: config/xref, 2: symlink, 3: appver, 4: bak, 5: log
        var orderedIds = sim.EffectiveSelectedIds
            .OrderBy(GetExecutionOrder)
            .ThenBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var deleteReport = new DeleteReport
        {
            RootPath = report.RootPath,
            DryRun = request.DryRun,
            Permanent = request.Permanent,
            ExecutedAt = DateTimeOffset.UtcNow,
            Warnings = sim.Warnings.ToList()
        };

        var removedAppVersions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var id in orderedIds)
        {
            ct.ThrowIfCancellationRequested();

            if (!candidateMap.TryGetValue(id, out var candidate))
            {
                continue;
            }

            if (candidate.IsProtected && !request.Force)
            {
                deleteReport.Results.Add(new DeleteItemResult
                {
                    Id = candidate.Id,
                    Category = candidate.Category,
                    Name = candidate.Name,
                    Path = candidate.Path,
                    Succeeded = false,
                    DryRun = request.DryRun,
                    ActionTaken = "Skipped (protected)",
                    Error = candidate.ProtectionReason ?? "Item is protected. Pass Force to override."
                });
                deleteReport.SkippedCount++;
                continue;
            }

            DeleteItemResult itemResult;

            if (ghostMap.TryGetValue(id, out var ghost))
            {
                itemResult = await HandleGhostDatabaseAsync(ghost, report.RootPath, request.DryRun, ct);
            }
            else if (cfgMap.TryGetValue(id, out var cfg))
            {
                itemResult = await HandleConfigAsync(cfg, report.RootPath, request.Permanent, request.DryRun, ct);
            }
            else if (symMap.TryGetValue(id, out var sym))
            {
                itemResult = HandleSymLink(sym, report.RootPath, request.Permanent, request.DryRun);
            }
            else if (appMap.TryGetValue(id, out var app))
            {
                itemResult = HandleAppVersion(app, effectiveSet, report.RootPath, request.Permanent, request.DryRun, request.Force);
                if (itemResult.Succeeded && !request.DryRun)
                {
                    removedAppVersions.Add(app.Version);
                }
            }
            else if (id.StartsWith("bak:", StringComparison.OrdinalIgnoreCase))
            {
                var version = id["bak:".Length..];
                if (removedAppVersions.Contains(version) || (request.DryRun && effectiveSet.Contains($"appver:{version}")))
                {
                    itemResult = new DeleteItemResult
                    {
                        Id = candidate.Id,
                        Category = candidate.Category,
                        Name = candidate.Name,
                        Path = candidate.Path,
                        Succeeded = true,
                        DryRun = request.DryRun,
                        BytesFreed = 0,
                        BytesFreedFormatted = "0 B",
                        ActionTaken = request.DryRun
                            ? "Included in parent AppVersion deletion"
                            : "Already removed with parent AppVersion"
                    };
                }
                else
                {
                    itemResult = HandleSingleFile(candidate, report.RootPath, request.Permanent, request.DryRun);
                }
            }
            else if (logMap.TryGetValue(id, out _))
            {
                itemResult = HandleSingleFile(candidate, report.RootPath, request.Permanent, request.DryRun);
            }
            else
            {
                itemResult = new DeleteItemResult
                {
                    Id = id,
                    Category = candidate.Category,
                    Name = candidate.Name,
                    Path = candidate.Path,
                    Succeeded = false,
                    DryRun = request.DryRun,
                    ActionTaken = "Skipped (unknown category)",
                    Error = $"Unsupported candidate type for '{id}'."
                };
            }

            deleteReport.Results.Add(itemResult);

            if (itemResult.Succeeded)
            {
                deleteReport.SucceededCount++;
                deleteReport.TotalBytesFreed += itemResult.BytesFreed;
                deleteReport.DetachedDatabaseCount += itemResult.DetachedDatabases.Count;
                deleteReport.DroppedDatabaseCount += itemResult.DroppedDatabases.Count;
                deleteReport.UnlinkedJunctionCount += itemResult.UnlinkedJunctions;
            }
            else if (itemResult.ActionTaken.StartsWith("Skipped", StringComparison.OrdinalIgnoreCase))
            {
                deleteReport.SkippedCount++;
            }
            else
            {
                deleteReport.FailedCount++;
            }
        }

        deleteReport.TotalBytesFreedFormatted = FileSystemScanner.FormatBytes(deleteReport.TotalBytesFreed);
        return deleteReport;
    }

    private async Task<DeleteItemResult> HandleGhostDatabaseAsync(
        GhostDatabaseItem ghost,
        string rootPath,
        bool dryRun,
        CancellationToken ct)
    {
        var result = new DeleteItemResult
        {
            Id = ghost.Id,
            Category = "GhostDatabase",
            Name = ghost.DatabaseName,
            Path = ghost.MissingPhysicalFiles.FirstOrDefault() ?? ghost.ServerName,
            DryRun = dryRun,
            BytesFreed = 0,
            BytesFreedFormatted = "0 B"
        };

        if (dryRun)
        {
            result.Succeeded = true;
            result.DroppedDatabases.Add(ghost.DatabaseName);
            result.ActionTaken = $"[Dry-Run] Would DROP ghost LocalDB database '{ghost.DatabaseName}'.";
            return result;
        }

        var op = await _localDb.DropGhostDatabaseAsync(ghost.DatabaseName, rootPath, dryRun: false, ghost.ServerName, ct);
        if (op.Succeeded)
        {
            result.Succeeded = true;
            result.DroppedDatabases.Add(ghost.DatabaseName);
            result.ActionTaken = $"Dropped ghost LocalDB database '{ghost.DatabaseName}'.";
        }
        else
        {
            result.Succeeded = false;
            result.ActionTaken = "Failed to drop ghost database";
            result.Error = op.Error;
        }

        return result;
    }

    private async Task<DeleteItemResult> HandleConfigAsync(
        UdeConfigItem cfg,
        string rootPath,
        bool permanent,
        bool dryRun,
        CancellationToken ct)
    {
        var result = new DeleteItemResult
        {
            Id = cfg.Id,
            Category = cfg.HasJson ? "EnvironmentConfig" : "OrphanedXRef",
            Name = cfg.Key,
            Path = cfg.XrefFolderPath ?? cfg.JsonPath ?? string.Empty,
            DryRun = dryRun,
            BytesFreed = cfg.TotalSizeBytes,
            BytesFreedFormatted = cfg.TotalSizeFormatted
        };

        // Validate paths strictly inside rootPath before doing anything
        if (cfg.HasJson && !string.IsNullOrWhiteSpace(cfg.JsonPath) && !FileSystemScanner.IsSubPathOf(cfg.JsonPath, rootPath))
        {
            result.Succeeded = false;
            result.ActionTaken = "Blocked (path outside root)";
            result.Error = $"Config JSON path '{cfg.JsonPath}' is outside root '{rootPath}'.";
            return result;
        }

        if (cfg.HasXrefFolder && !string.IsNullOrWhiteSpace(cfg.XrefFolderPath) && !FileSystemScanner.IsSubPathOf(cfg.XrefFolderPath, rootPath))
        {
            result.Succeeded = false;
            result.ActionTaken = "Blocked (path outside root)";
            result.Error = $"XRef folder path '{cfg.XrefFolderPath}' is outside root '{rootPath}'.";
            return result;
        }

        var dbsToDetach = cfg.AttachedDatabases.Where(d => !d.IsGhost).ToList();

        if (dryRun)
        {
            foreach (var db in dbsToDetach)
            {
                result.DetachedDatabases.Add(db.DatabaseName);
            }

            var mode = permanent ? "permanently delete" : "move to Recycle Bin";
            var dbText = dbsToDetach.Count > 0
                ? $"detach {dbsToDetach.Count} LocalDB ({string.Join(", ", dbsToDetach.Select(d => d.DatabaseName))}) and "
                : string.Empty;
            result.Succeeded = true;
            result.ActionTaken = $"[Dry-Run] Would {dbText}{mode} config/XRef '{cfg.Key}'.";
            return result;
        }

        // Step 1: Detach attached LocalDB databases BEFORE removing .mdf/.ldf files
        foreach (var db in dbsToDetach)
        {
            var detach = await _localDb.DetachDatabaseAsync(db.DatabaseName, rootPath, dryRun: false, db.ServerName, ct);
            if (!detach.Succeeded)
            {
                result.Succeeded = false;
                result.BytesFreed = 0;
                result.BytesFreedFormatted = "0 B";
                result.ActionTaken = "Failed during LocalDB detach";
                result.Error = detach.Error;
                return result;
            }
            result.DetachedDatabases.Add(db.DatabaseName);
        }

        long actuallyFreed = 0;

        // Step 2: Delete XRef folder if present
        if (cfg.HasXrefFolder && !string.IsNullOrWhiteSpace(cfg.XrefFolderPath) && Directory.Exists(cfg.XrefFolderPath))
        {
            var (ok, unlinked, err) = DeleteDirectorySafe(cfg.XrefFolderPath, rootPath, permanent);
            result.UnlinkedJunctions += unlinked;
            if (!ok)
            {
                result.Succeeded = false;
                result.BytesFreed = 0;
                result.BytesFreedFormatted = "0 B";
                result.ActionTaken = "Failed to remove XRef folder";
                result.Error = err;
                return result;
            }
            actuallyFreed += cfg.XrefSizeBytes;
        }

        // Step 3: Delete JSON file if present
        if (cfg.HasJson && !string.IsNullOrWhiteSpace(cfg.JsonPath) && File.Exists(cfg.JsonPath))
        {
            var (ok, err) = DeleteFileSafe(cfg.JsonPath, rootPath, permanent);
            if (!ok)
            {
                result.Succeeded = false;
                result.BytesFreed = actuallyFreed;
                result.BytesFreedFormatted = FileSystemScanner.FormatBytes(actuallyFreed);
                result.ActionTaken = "Failed to remove config JSON";
                result.Error = err;
                return result;
            }
            actuallyFreed += cfg.JsonSizeBytes;
        }

        result.Succeeded = true;
        result.BytesFreed = actuallyFreed;
        result.BytesFreedFormatted = FileSystemScanner.FormatBytes(actuallyFreed);
        result.ActionTaken = permanent ? "Permanently deleted" : "Moved to Recycle Bin";
        return result;
    }

    private static DeleteItemResult HandleSymLink(
        SymLinkItem sym,
        string rootPath,
        bool permanent,
        bool dryRun)
    {
        var result = new DeleteItemResult
        {
            Id = sym.Id,
            Category = "SymLink",
            Name = sym.Name,
            Path = sym.Path,
            DryRun = dryRun,
            BytesFreed = sym.RealSizeBytes,
            BytesFreedFormatted = sym.RealSizeFormatted
        };

        if (!FileSystemScanner.IsSubPathOf(sym.Path, rootPath))
        {
            result.Succeeded = false;
            result.BytesFreed = 0;
            result.BytesFreedFormatted = "0 B";
            result.ActionTaken = "Blocked (path outside root)";
            result.Error = $"SymLink path '{sym.Path}' is outside root '{rootPath}'.";
            return result;
        }

        var reparsePoints = FileSystemScanner.FindReparsePointsWithoutTraversingTargets(sym.Path);

        if (dryRun)
        {
            result.Succeeded = true;
            result.UnlinkedJunctions = reparsePoints.Count;
            var mode = permanent ? "permanently delete" : "move remaining files to Recycle Bin";
            result.ActionTaken = $"[Dry-Run] Would safely unlink {reparsePoints.Count} junction(s) and {mode} '{sym.Name}'.";
            return result;
        }

        if (!Directory.Exists(sym.Path))
        {
            result.Succeeded = true;
            result.BytesFreed = 0;
            result.BytesFreedFormatted = "0 B";
            result.ActionTaken = "Already absent on disk";
            return result;
        }

        var (ok, unlinked, err) = DeleteDirectorySafe(sym.Path, rootPath, permanent);
        result.UnlinkedJunctions = unlinked;

        if (!ok)
        {
            result.Succeeded = false;
            result.BytesFreed = 0;
            result.BytesFreedFormatted = "0 B";
            result.ActionTaken = "Failed to remove SymLink folder";
            result.Error = err;
            return result;
        }

        result.Succeeded = true;
        result.ActionTaken = permanent
            ? $"Unlinked {unlinked} junction(s) & permanently deleted"
            : $"Unlinked {unlinked} junction(s) & moved folder to Recycle Bin";
        return result;
    }

    private static DeleteItemResult HandleAppVersion(
        AppVersionItem app,
        HashSet<string> effectiveSelectedIds,
        string rootPath,
        bool permanent,
        bool dryRun,
        bool force)
    {
        var result = new DeleteItemResult
        {
            Id = app.Id,
            Category = "AppVersion",
            Name = app.Version,
            Path = app.Path,
            DryRun = dryRun,
            BytesFreed = app.TotalSizeBytes,
            BytesFreedFormatted = app.TotalSizeFormatted
        };

        if (!FileSystemScanner.IsSubPathOf(app.Path, rootPath))
        {
            result.Succeeded = false;
            result.BytesFreed = 0;
            result.BytesFreedFormatted = "0 B";
            result.ActionTaken = "Blocked (path outside root)";
            result.Error = $"AppVersion path '{app.Path}' is outside root '{rootPath}'.";
            return result;
        }

        var remainingRefs = app.ReferencedByConfigIds
            .Where(cfgId => !effectiveSelectedIds.Contains(cfgId))
            .ToList();

        if (remainingRefs.Count > 0 && !force)
        {
            result.Succeeded = false;
            result.BytesFreed = 0;
            result.BytesFreedFormatted = "0 B";
            result.ActionTaken = "Skipped (still referenced)";
            result.Error = $"App Version {app.Version} is still referenced by {string.Join(", ", remainingRefs)}. Pass Force to override.";
            return result;
        }

        if (dryRun)
        {
            result.Succeeded = true;
            var mode = permanent ? "permanently delete" : "move to Recycle Bin";
            result.ActionTaken = $"[Dry-Run] Would {mode} AppVersion '{app.Version}'.";
            return result;
        }

        if (!Directory.Exists(app.Path))
        {
            result.Succeeded = true;
            result.BytesFreed = 0;
            result.BytesFreedFormatted = "0 B";
            result.ActionTaken = "Already absent on disk";
            return result;
        }

        var (ok, unlinked, err) = DeleteDirectorySafe(app.Path, rootPath, permanent);
        result.UnlinkedJunctions = unlinked;

        if (!ok)
        {
            result.Succeeded = false;
            result.BytesFreed = 0;
            result.BytesFreedFormatted = "0 B";
            result.ActionTaken = "Failed to remove AppVersion folder";
            result.Error = err;
            return result;
        }

        result.Succeeded = true;
        result.ActionTaken = permanent ? "Permanently deleted" : "Moved to Recycle Bin";
        return result;
    }

    private static DeleteItemResult HandleSingleFile(
        CleanupCandidate candidate,
        string rootPath,
        bool permanent,
        bool dryRun)
    {
        var result = new DeleteItemResult
        {
            Id = candidate.Id,
            Category = candidate.Category,
            Name = candidate.Name,
            Path = candidate.Path,
            DryRun = dryRun,
            BytesFreed = candidate.SizeBytes,
            BytesFreedFormatted = candidate.SizeFormatted
        };

        if (!FileSystemScanner.IsSubPathOf(candidate.Path, rootPath))
        {
            result.Succeeded = false;
            result.BytesFreed = 0;
            result.BytesFreedFormatted = "0 B";
            result.ActionTaken = "Blocked (path outside root)";
            result.Error = $"File path '{candidate.Path}' is outside root '{rootPath}'.";
            return result;
        }

        if (dryRun)
        {
            result.Succeeded = true;
            var mode = permanent ? "permanently delete" : "move to Recycle Bin";
            result.ActionTaken = $"[Dry-Run] Would {mode} '{candidate.Name}'.";
            return result;
        }

        if (!File.Exists(candidate.Path))
        {
            result.Succeeded = true;
            result.BytesFreed = 0;
            result.BytesFreedFormatted = "0 B";
            result.ActionTaken = "Already absent on disk";
            return result;
        }

        var (ok, err) = DeleteFileSafe(candidate.Path, rootPath, permanent);
        if (!ok)
        {
            result.Succeeded = false;
            result.BytesFreed = 0;
            result.BytesFreedFormatted = "0 B";
            result.ActionTaken = "Failed to delete file";
            result.Error = err;
            return result;
        }

        result.Succeeded = true;
        result.ActionTaken = permanent ? "Permanently deleted" : "Moved to Recycle Bin";
        return result;
    }

    private static (bool Ok, int UnlinkedCount, string? Error) DeleteDirectorySafe(
        string dirPath,
        string rootPath,
        bool permanent)
    {
        if (!FileSystemScanner.IsSubPathOf(dirPath, rootPath))
        {
            return (false, 0, $"Refusing to delete path outside root: '{dirPath}'.");
        }

        int unlinked = 0;
        try
        {
            // Step 1: Always unlink every NTFS junction/reparse point BEFORE deleting or recycling!
            // Reverse depth order so nested junctions (if any) are unlinked safely.
            var reparsePoints = FileSystemScanner.FindReparsePointsWithoutTraversingTargets(dirPath)
                .OrderByDescending(p => p.Length)
                .ToList();

            foreach (var rp in reparsePoints)
            {
                if (!FileSystemScanner.IsSubPathOf(rp, rootPath))
                {
                    return (false, unlinked, $"Refusing to unlink reparse point outside root: '{rp}'.");
                }

                if (Directory.Exists(rp))
                {
                    var di = new DirectoryInfo(rp);
                    if ((di.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        Directory.Delete(rp, recursive: false);
                        unlinked++;
                    }
                }
                else if (File.Exists(rp))
                {
                    var attrs = File.GetAttributes(rp);
                    if ((attrs & FileAttributes.ReparsePoint) != 0)
                    {
                        File.Delete(rp);
                        unlinked++;
                    }
                }
            }

            if (!Directory.Exists(dirPath))
            {
                return (true, unlinked, null);
            }

            if (permanent)
            {
                ClearReadOnlyAttributesSafe(dirPath);
                Directory.Delete(dirPath, recursive: true);
                return (true, unlinked, null);
            }

            var (recycled, recycleErr) = SendToRecycleBin(dirPath);
            return (recycled, unlinked, recycleErr);
        }
        catch (Exception ex)
        {
            return (false, unlinked, ex.Message);
        }
    }

    private static (bool Ok, string? Error) DeleteFileSafe(string filePath, string rootPath, bool permanent)
    {
        if (!FileSystemScanner.IsSubPathOf(filePath, rootPath))
        {
            return (false, $"Refusing to delete file outside root: '{filePath}'.");
        }

        try
        {
            if (permanent)
            {
                var attrs = File.GetAttributes(filePath);
                if ((attrs & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(filePath, attrs & ~FileAttributes.ReadOnly);
                }
                File.Delete(filePath);
                return (true, null);
            }

            return SendToRecycleBin(filePath);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private static void ClearReadOnlyAttributesSafe(string dirPath)
    {
        var opts = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = false,
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        var stack = new Stack<DirectoryInfo>();
        stack.Push(new DirectoryInfo(dirPath));

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if ((current.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                continue;
            }

            try
            {
                if ((current.Attributes & FileAttributes.ReadOnly) != 0)
                {
                    current.Attributes &= ~FileAttributes.ReadOnly;
                }

                foreach (var entry in current.EnumerateFileSystemInfos("*", opts))
                {
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        continue;
                    }

                    if (entry is FileInfo fi)
                    {
                        if ((fi.Attributes & FileAttributes.ReadOnly) != 0)
                        {
                            fi.Attributes &= ~FileAttributes.ReadOnly;
                        }
                    }
                    else if (entry is DirectoryInfo di)
                    {
                        stack.Push(di);
                    }
                }
            }
            catch
            {
                // Best effort clearing read-only attributes
            }
        }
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

    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT64
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? lpszProgressTitle;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT32
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", EntryPoint = "SHFileOperationW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int SHFileOperation64(ref SHFILEOPSTRUCT64 lpFileOp);

    [DllImport("shell32.dll", EntryPoint = "SHFileOperationW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int SHFileOperation32(ref SHFILEOPSTRUCT32 lpFileOp);

    private static (bool Ok, string? Error) SendToRecycleBin(string path)
    {
        var fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var doubleNullPath = fullPath + "\0\0";
        ushort flags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_SILENT;

        int rc;
        bool aborted;

        if (IntPtr.Size == 8)
        {
            var op64 = new SHFILEOPSTRUCT64
            {
                wFunc = FO_DELETE,
                pFrom = doubleNullPath,
                fFlags = flags
            };
            rc = SHFileOperation64(ref op64);
            aborted = op64.fAnyOperationsAborted;
        }
        else
        {
            var op32 = new SHFILEOPSTRUCT32
            {
                wFunc = FO_DELETE,
                pFrom = doubleNullPath,
                fFlags = flags
            };
            rc = SHFileOperation32(ref op32);
            aborted = op32.fAnyOperationsAborted;
        }

        if (rc == 0 && !aborted)
        {
            return (true, null);
        }

        return (false,
            $"Recycle Bin failed with Win32 code 0x{rc:X} (aborted={aborted}). Multi-GB folders may exceed Windows Recycle Bin quota; retry with Permanent Delete.");
    }
}
