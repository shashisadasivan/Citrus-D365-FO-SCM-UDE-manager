using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using CitrusD365UDEManager.Models;

namespace CitrusD365UDEManager.Services;

public sealed class UdeAnalyzer
{
    private readonly LocalDbService _localDb;

    public UdeAnalyzer(LocalDbService localDb)
    {
        _localDb = localDb;
    }

    public async Task<UdeAnalysisReport> AnalyzeAsync(
        string? rootPath = null,
        int logAgeDays = 14,
        bool skipLocalDb = false,
        CancellationToken ct = default,
        IProgress<ScanProgressInfo>? progress = null)
    {
        var resolvedRoot = string.IsNullOrWhiteSpace(rootPath)
            ? FileSystemScanner.GetDefaultDynamicsRootPath()
            : FileSystemScanner.NormalizePath(rootPath);

        if (!Directory.Exists(resolvedRoot))
        {
            throw new DirectoryNotFoundException($"Dynamics365 directory not found: '{resolvedRoot}'.");
        }

        if (logAgeDays < 0)
        {
            logAgeDays = 0;
        }

        var sw = Stopwatch.StartNew();
        var tracker = new ProgressTracker(sw, progress);
        tracker.Report(2, "Initializing scan", $"Inspecting {resolvedRoot}", force: true);

        var vsProcesses = GetRunningVisualStudioProcesses();

        LocalDbQueryResult localDbResult;
        if (skipLocalDb)
        {
            localDbResult = new LocalDbQueryResult
            {
                Checked = false,
                Warning = "LocalDB inspection skipped (--skip-localdb)."
            };
            tracker.Report(12, "Skipping LocalDB inspection", "LocalDB check disabled for this scan", force: true);
        }
        else
        {
            tracker.Report(5, "Inspecting SQL LocalDB", $"Querying {LocalDbService.DefaultServerName}...", force: true);
            localDbResult = await _localDb.GetScopedDatabasesAsync(resolvedRoot, LocalDbService.DefaultServerName, ct);
            tracker.Report(12, "LocalDB inspection complete",
                localDbResult.Checked ? $"Found {localDbResult.Databases.Count} scoped D365 database(s)" : "LocalDB unavailable",
                force: true);
        }

        var appVersions = ScanAppVersions(resolvedRoot, tracker, ct);
        var appVersionMap = appVersions.ToDictionary(v => v.Version, StringComparer.OrdinalIgnoreCase);

        tracker.Report(88, "Scanning XPPConfig & XRef databases", "Parsing environment configs and .mdf/.ldf sizes...", force: true);
        var configs = ScanConfigurations(resolvedRoot, appVersionMap, localDbResult.Databases, tracker);

        tracker.Report(94, "Scanning RuntimeSymLinks", "Inspecting NTFS directory junctions...", force: true);
        var symLinks = ScanSymLinks(resolvedRoot, configs, tracker);

        tracker.Report(96, "Scanning Logs", "Checking log file ages and sizes...", force: true);
        var logs = ScanLogs(resolvedRoot, logAgeDays, tracker);

        tracker.Report(98, "Finalizing cross-references", "Building dependency graph and recommendations...", force: true);
        var ghostDbs = BuildGhostDatabases(localDbResult.Databases);

        LinkCrossReferences(appVersions, configs, symLinks);

        var report = new UdeAnalysisReport
        {
            RootPath = resolvedRoot,
            ScannedAt = DateTimeOffset.UtcNow,
            LogAgeDays = logAgeDays,
            LocalDbChecked = localDbResult.Checked,
            LocalDbWarning = localDbResult.Warning,
            VisualStudioRunning = vsProcesses.Count > 0,
            RunningVsProcesses = vsProcesses,
            AppVersions = appVersions,
            Configurations = configs,
            SymLinks = symLinks,
            Logs = logs,
            GhostDatabases = ghostDbs,
            AllLocalDbs = localDbResult.Databases
        };

        report.Candidates = BuildCandidates(report);
        report.Summary = BuildSummary(report);

        sw.Stop();
        report.ScanDurationMs = sw.ElapsedMilliseconds;
        tracker.Report(100, "Scan complete",
            $"{appVersions.Count} versions, {configs.Count} configs, {symLinks.Count} symlinks, {logs.Count} logs",
            force: true);
        return report;
    }

    public CascadeSimulationResult SimulateCascade(UdeAnalysisReport report, CascadeSimulationRequest request)
    {
        var candidateById = report.Candidates.ToDictionary(c => c.Id, StringComparer.OrdinalIgnoreCase);
        var requested = new HashSet<string>(
            request.SelectedIds.Where(id => !string.IsNullOrWhiteSpace(id) && candidateById.ContainsKey(id)),
            StringComparer.OrdinalIgnoreCase);

        var effective = new HashSet<string>(requested, StringComparer.OrdinalIgnoreCase);
        var newlyOrphanedApps = new List<CascadeImpactItem>();
        var newlyOrphanedSymLinks = new List<CascadeImpactItem>();
        var warnings = new List<string>();

        // 1. Check AppVersions that become orphaned when all referencing configs are selected
        foreach (var app in report.AppVersions)
        {
            if (requested.Contains(app.Id) || app.ReferencedByConfigIds.Count == 0)
            {
                continue;
            }

            if (app.ReferencedByConfigIds.All(cfgId => requested.Contains(cfgId)))
            {
                newlyOrphanedApps.Add(new CascadeImpactItem
                {
                    Id = app.Id,
                    Category = "AppVersion",
                    Name = app.Version,
                    Path = app.Path,
                    SizeBytes = app.TotalSizeBytes,
                    SizeFormatted = app.TotalSizeFormatted,
                    Reason = $"All referencing config(s) ({string.Join(", ", app.ReferencedByEnvNames)}) are selected for deletion."
                });

                if (request.AutoIncludeCascade)
                {
                    effective.Add(app.Id);
                }
            }
        }

        // 2. Check SymLinks that become orphaned when all referencing configs are selected
        foreach (var sym in report.SymLinks)
        {
            if (requested.Contains(sym.Id) || sym.ReferencedByConfigIds.Count == 0)
            {
                continue;
            }

            if (sym.ReferencedByConfigIds.All(cfgId => requested.Contains(cfgId)))
            {
                newlyOrphanedSymLinks.Add(new CascadeImpactItem
                {
                    Id = sym.Id,
                    Category = "SymLink",
                    Name = sym.Name,
                    Path = sym.Path,
                    SizeBytes = sym.RealSizeBytes,
                    SizeFormatted = sym.RealSizeFormatted,
                    Reason = "All referencing config(s) are selected for deletion."
                });

                if (request.AutoIncludeCascade)
                {
                    effective.Add(sym.Id);
                }
            }
        }

        // 3. Gather safety warnings
        if (report.VisualStudioRunning)
        {
            warnings.Add($"Visual Studio is currently running ({string.Join(", ", report.RunningVsProcesses)}). Close Visual Studio before deleting active/LocalDB files.");
        }

        foreach (var id in effective)
        {
            var cand = candidateById[id];
            if (cand.IsProtected)
            {
                warnings.Add($"Protected item selected ({cand.Name}): {cand.ProtectionReason ?? "Protected from accidental deletion."}");
            }
        }

        foreach (var app in report.AppVersions)
        {
            if (!effective.Contains(app.Id) || app.ReferencedByConfigIds.Count == 0)
            {
                continue;
            }

            var remainingRefs = app.ReferencedByConfigIds
                .Where(cfgId => !effective.Contains(cfgId))
                .ToList();

            if (remainingRefs.Count > 0)
            {
                warnings.Add($"App Version {app.Version} is still referenced by {remainingRefs.Count} unselected configuration(s): {string.Join(", ", remainingRefs)}.");
            }
        }

        // 4. Calculate sizes without double-counting (e.g. if both appver:X and bak:X are selected)
        long selectedBytes = SumWithoutDoubleCount(requested, candidateById);
        long totalReclaimBytes = SumWithoutDoubleCount(effective, candidateById);
        long cascadeAdditionalBytes = Math.Max(0, totalReclaimBytes - selectedBytes);
        long remainingBytes = Math.Max(0, report.Summary.TotalBytes - totalReclaimBytes);

        // 5. Count LocalDB detaches, drops, and junctions
        int detachCount = 0;
        int dropCount = 0;
        int junctionCount = 0;

        var cfgMap = report.Configurations.ToDictionary(c => c.Id, StringComparer.OrdinalIgnoreCase);
        var symMap = report.SymLinks.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);

        foreach (var id in effective)
        {
            if (cfgMap.TryGetValue(id, out var cfg))
            {
                detachCount += cfg.AttachedDatabases.Count(d => !d.IsGhost && !d.IsRestoring);
            }
            else if (id.StartsWith("ghostdb:", StringComparison.OrdinalIgnoreCase))
            {
                dropCount++;
            }
            else if (symMap.TryGetValue(id, out var sym))
            {
                junctionCount += sym.Junctions.Count;
            }
        }

        return new CascadeSimulationResult
        {
            RequestedSelectedIds = requested.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
            EffectiveSelectedIds = effective.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
            NewlyOrphanedAppVersions = newlyOrphanedApps,
            NewlyOrphanedSymLinks = newlyOrphanedSymLinks,
            Warnings = warnings,
            SelectedBytes = selectedBytes,
            SelectedFormatted = FileSystemScanner.FormatBytes(selectedBytes),
            CascadeAdditionalBytes = cascadeAdditionalBytes,
            CascadeAdditionalFormatted = FileSystemScanner.FormatBytes(cascadeAdditionalBytes),
            TotalReclaimBytes = totalReclaimBytes,
            TotalReclaimFormatted = FileSystemScanner.FormatBytes(totalReclaimBytes),
            RemainingBytes = remainingBytes,
            RemainingFormatted = FileSystemScanner.FormatBytes(remainingBytes),
            LocalDbDetachCount = detachCount,
            LocalDbDropCount = dropCount,
            JunctionUnlinkCount = junctionCount
        };
    }

    private static long SumWithoutDoubleCount(
        HashSet<string> selectedIds,
        Dictionary<string, CleanupCandidate> candidateById)
    {
        long total = 0;
        foreach (var id in selectedIds)
        {
            if (!candidateById.TryGetValue(id, out var cand))
            {
                continue;
            }

            // Avoid double-counting DYNAMICSXREFDB.bak if its parent AppVersion is also selected
            if (id.StartsWith("bak:", StringComparison.OrdinalIgnoreCase))
            {
                var version = id["bak:".Length..];
                if (selectedIds.Contains($"appver:{version}"))
                {
                    continue;
                }
            }

            total += cand.SizeBytes;
        }

        return total;
    }

    private static List<AppVersionItem> ScanAppVersions(string rootPath, ProgressTracker tracker, CancellationToken ct)
    {
        var items = new List<AppVersionItem>();
        var rootInfo = new DirectoryInfo(rootPath);
        var topDirOpts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };

        var plans = new List<AppVersionScanPlan>();
        foreach (var dir in rootInfo.EnumerateDirectories("*", topDirOpts))
        {
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                continue;
            }

            if (!FileSystemScanner.IsVersionFolderName(dir.Name))
            {
                continue;
            }

            plans.Add(BuildAppVersionScanPlan(dir, topDirOpts));
        }

        int totalWorkUnits = Math.Max(1, plans.Sum(p => p.PkgSubDirs.Count + p.OtherSubDirs.Count));
        int completedUnits = 0;

        foreach (var plan in plans)
        {
            ct.ThrowIfCancellationRequested();

            // Account for top-level files and root files in PackagesLocalDirectory once
            tracker.AddStats(plan.TopBytes + plan.PkgRootBytes, plan.TopFileCount + plan.PkgRootFileCount);

            long pkgSubBytes = 0;
            int pkgSubFiles = 0;

            if (plan.PkgSubDirs.Count > 0)
            {
                var parallelOpts = new ParallelOptions { CancellationToken = ct };
                Parallel.ForEach(
                    plan.PkgSubDirs,
                    parallelOpts,
                    subDir =>
                    {
                        var (b, f) = FileSystemScanner.ScanDirectoryIterative(subDir);
                        Interlocked.Add(ref pkgSubBytes, b);
                        Interlocked.Add(ref pkgSubFiles, f);
                        tracker.AddStats(b, f);

                        int done = Interlocked.Increment(ref completedUnits);
                        int pct = 12 + (int)Math.Round((done / (double)totalWorkUnits) * 76.0);
                        tracker.Report(
                            Math.Clamp(pct, 12, 88),
                            $"Scanning App Version {plan.Version}",
                            $"{subDir.Name} ({done}/{totalWorkUnits} folders)",
                            force: done == totalWorkUnits);
                    });
            }

            long otherBytes = 0;
            int otherFiles = 0;

            if (plan.OtherSubDirs.Count > 0)
            {
                var parallelOpts = new ParallelOptions { CancellationToken = ct };
                Parallel.ForEach(
                    plan.OtherSubDirs,
                    parallelOpts,
                    subDir =>
                    {
                        var (b, f) = FileSystemScanner.ScanDirectoryIterative(subDir);
                        Interlocked.Add(ref otherBytes, b);
                        Interlocked.Add(ref otherFiles, f);
                        tracker.AddStats(b, f);

                        int done = Interlocked.Increment(ref completedUnits);
                        int pct = 12 + (int)Math.Round((done / (double)totalWorkUnits) * 76.0);
                        tracker.Report(
                            Math.Clamp(pct, 12, 88),
                            $"Scanning App Version {plan.Version}",
                            $"{subDir.Name} ({done}/{totalWorkUnits} folders)",
                            force: done == totalWorkUnits);
                    });
            }

            long packagesBytes = plan.PkgRootBytes + pkgSubBytes;
            long totalBytes = packagesBytes + plan.TopBytes + otherBytes;
            int fileCount = plan.TopFileCount + plan.PkgRootFileCount + pkgSubFiles + otherFiles;

            XrefBackupCandidate? bakCandidate = null;
            if (plan.BakBytes > 0 && plan.BakPath is not null)
            {
                bakCandidate = new XrefBackupCandidate
                {
                    Id = $"bak:{plan.Version}",
                    Version = plan.Version,
                    Path = plan.BakPath,
                    SizeBytes = plan.BakBytes,
                    SizeFormatted = FileSystemScanner.FormatBytes(plan.BakBytes),
                    LastModified = plan.BakLastModified,
                    Reason = $"Backup archive inside {plan.Version}. Safe to delete if you already configured your environments and do not need to recreate fresh XRef DBs for {plan.Version} without re-downloading."
                };
            }

            items.Add(new AppVersionItem
            {
                Id = $"appver:{plan.Version}",
                Version = plan.Version,
                Path = plan.FullPath,
                TotalSizeBytes = totalBytes,
                TotalSizeFormatted = FileSystemScanner.FormatBytes(totalBytes),
                PackagesSizeBytes = packagesBytes,
                XrefBackupSizeBytes = plan.BakBytes,
                XrefBackupPath = plan.BakPath,
                InstallerFilesSizeBytes = plan.InstallerBytes,
                FileCount = fileCount,
                LastModified = plan.LastModified,
                XrefBackupCandidate = bakCandidate
            });
        }

        return items
            .OrderByDescending(v => ParseVersionSafe(v.Version))
            .ThenBy(v => v.Version, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static AppVersionScanPlan BuildAppVersionScanPlan(DirectoryInfo versionDir, EnumerationOptions topDirOpts)
    {
        var plan = new AppVersionScanPlan
        {
            Version = versionDir.Name,
            FullPath = versionDir.FullName,
            LastModified = versionDir.LastWriteTime,
            BakLastModified = versionDir.LastWriteTime
        };

        try
        {
            foreach (var entry in versionDir.EnumerateFileSystemInfos("*", topDirOpts))
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }

                if (entry is FileInfo fi)
                {
                    plan.TopFileCount++;
                    plan.TopBytes += fi.Length;
                    if (string.Equals(fi.Name, "DYNAMICSXREFDB.bak", StringComparison.OrdinalIgnoreCase))
                    {
                        plan.BakBytes = fi.Length;
                        plan.BakPath = fi.FullName;
                        plan.BakLastModified = fi.LastWriteTime;
                    }
                    else
                    {
                        plan.InstallerBytes += fi.Length;
                    }
                }
                else if (entry is DirectoryInfo subDir)
                {
                    if (string.Equals(subDir.Name, "PackagesLocalDirectory", StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (var pkgEntry in subDir.EnumerateFileSystemInfos("*", topDirOpts))
                        {
                            if ((pkgEntry.Attributes & FileAttributes.ReparsePoint) != 0)
                            {
                                continue;
                            }

                            if (pkgEntry is FileInfo pfi)
                            {
                                plan.PkgRootFileCount++;
                                plan.PkgRootBytes += pfi.Length;
                            }
                            else if (pkgEntry is DirectoryInfo pdi)
                            {
                                plan.PkgSubDirs.Add(pdi);
                            }
                        }
                    }
                    else
                    {
                        plan.OtherSubDirs.Add(subDir);
                    }
                }
            }
        }
        catch
        {
            // Ignore inaccessible files or directories
        }

        return plan;
    }

    private sealed class AppVersionScanPlan
    {
        public string Version { get; init; } = string.Empty;
        public string FullPath { get; init; } = string.Empty;
        public DateTimeOffset LastModified { get; init; }
        public long TopBytes { get; set; }
        public int TopFileCount { get; set; }
        public long BakBytes { get; set; }
        public string? BakPath { get; set; }
        public DateTimeOffset BakLastModified { get; set; }
        public long InstallerBytes { get; set; }
        public long PkgRootBytes { get; set; }
        public int PkgRootFileCount { get; set; }
        public List<DirectoryInfo> PkgSubDirs { get; } = [];
        public List<DirectoryInfo> OtherSubDirs { get; } = [];
    }

    private sealed class ProgressTracker
    {
        private readonly Stopwatch _sw;
        private readonly IProgress<ScanProgressInfo>? _progress;
        private readonly object _lock = new();
        private long _bytesScanned;
        private int _filesScanned;
        private long _lastReportTicks = -1000;
        private int _maxPercent;

        public ProgressTracker(Stopwatch sw, IProgress<ScanProgressInfo>? progress)
        {
            _sw = sw;
            _progress = progress;
        }

        public void AddStats(long bytes, int files)
        {
            if (bytes > 0) Interlocked.Add(ref _bytesScanned, bytes);
            if (files > 0) Interlocked.Add(ref _filesScanned, files);
        }

        public void Report(int percent, string stage, string detail, bool force = false)
        {
            if (_progress is null)
            {
                return;
            }

            ScanProgressInfo? snapshot = null;
            lock (_lock)
            {
                var nowTicks = Environment.TickCount64;
                if (percent < _maxPercent)
                {
                    percent = _maxPercent;
                }
                else
                {
                    _maxPercent = percent;
                }

                if (!force && nowTicks - _lastReportTicks < 80)
                {
                    return;
                }

                _lastReportTicks = nowTicks;
                long bytes = Interlocked.Read(ref _bytesScanned);
                int files = Volatile.Read(ref _filesScanned);

                snapshot = new ScanProgressInfo
                {
                    Percent = percent,
                    Stage = stage,
                    Detail = detail,
                    FilesScanned = files,
                    BytesScanned = bytes,
                    BytesScannedFormatted = FileSystemScanner.FormatBytes(bytes),
                    ElapsedMs = _sw.ElapsedMilliseconds
                };
            }

            _progress.Report(snapshot);
        }
    }

    private static List<UdeConfigItem> ScanConfigurations(
        string rootPath,
        Dictionary<string, AppVersionItem> appVersionMap,
        List<AttachedLocalDbInfo> localDbs,
        ProgressTracker tracker)
    {
        var xppConfigPath = Path.Combine(rootPath, "XPPConfig");
        if (!Directory.Exists(xppConfigPath))
        {
            return [];
        }

        var xppDir = new DirectoryInfo(xppConfigPath);
        var jsonFiles = new Dictionary<string, FileInfo>(StringComparer.OrdinalIgnoreCase);
        var xrefFolders = new Dictionary<string, DirectoryInfo>(StringComparer.OrdinalIgnoreCase);

        foreach (var fi in xppDir.EnumerateFiles("*.json", new EnumerationOptions { IgnoreInaccessible = true }))
        {
            var key = Path.GetFileNameWithoutExtension(fi.Name);
            jsonFiles[key] = fi;
        }

        foreach (var di in xppDir.EnumerateDirectories("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }))
        {
            if ((di.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                continue;
            }
            xrefFolders[di.Name] = di;
        }

        var allKeys = jsonFiles.Keys
            .Union(xrefFolders.Keys, StringComparer.OrdinalIgnoreCase)
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var dbsByConfigKey = localDbs
            .Where(d => !d.IsGhost && !string.IsNullOrWhiteSpace(d.LinkedConfigKey))
            .GroupBy(d => d.LinkedConfigKey!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var items = new List<UdeConfigItem>();

        foreach (var key in allKeys)
        {
            jsonFiles.TryGetValue(key, out var jsonFile);
            xrefFolders.TryGetValue(key, out var xrefDir);

            var (parsedEnv, parsedVer) = ParseConfigKey(key);
            var item = new UdeConfigItem
            {
                Id = jsonFile is not null ? $"config:{key}" : $"xref:{key}",
                Key = key,
                EnvironmentName = parsedEnv,
                AppVersion = parsedVer,
                HasJson = jsonFile is not null,
                HasXrefFolder = xrefDir is not null,
                JsonPath = jsonFile?.FullName,
                XrefFolderPath = xrefDir?.FullName,
                JsonSizeBytes = jsonFile?.Length ?? 0
            };

            DateTimeOffset latestTime = DateTimeOffset.MinValue;
            if (jsonFile is not null)
            {
                latestTime = jsonFile.LastWriteTime;
                tracker.AddStats(jsonFile.Length, 1);
                ParseConfigJson(jsonFile.FullName, rootPath, item);
            }

            if (xrefDir is not null)
            {
                var (xrefBytes, xrefFiles) = FileSystemScanner.ScanDirectoryStats(xrefDir.FullName);
                tracker.AddStats(xrefBytes, xrefFiles);
                item.XrefSizeBytes = xrefBytes;
                if (xrefDir.LastWriteTime > latestTime)
                {
                    latestTime = xrefDir.LastWriteTime;
                }
            }

            item.TotalSizeBytes = item.JsonSizeBytes + item.XrefSizeBytes;
            item.TotalSizeFormatted = FileSystemScanner.FormatBytes(item.TotalSizeBytes);
            item.LastModified = latestTime == DateTimeOffset.MinValue ? DateTimeOffset.Now : latestTime;

            if (dbsByConfigKey.TryGetValue(key, out var attached))
            {
                item.AttachedDatabases = attached;
                if (attached.Any(d => d.IsRestoring))
                {
                    item.IsRestoringOrTemplate = true;
                }
            }

            if (!string.IsNullOrWhiteSpace(item.AppVersion))
            {
                item.AppVersionExistsOnDisk = appVersionMap.ContainsKey(item.AppVersion);
            }

            if (!string.IsNullOrWhiteSpace(item.RuntimePackagesDirectory))
            {
                var symRoot = FileSystemScanner.NormalizePath(Path.Combine(rootPath, "RuntimeSymLinks"));
                if (FileSystemScanner.IsSubPathOf(item.RuntimePackagesDirectory, symRoot))
                {
                    var symName = Path.GetFileName(FileSystemScanner.NormalizePath(item.RuntimePackagesDirectory));
                    if (!string.IsNullOrWhiteSpace(symName))
                    {
                        item.LinkedSymLinkId = $"symlink:{symName}";
                    }
                }
            }

            items.Add(item);
        }

        // Determine latest version per environment for entries that have JSON
        var jsonGroups = items
            .Where(c => c.HasJson)
            .GroupBy(c => c.EnvironmentName, StringComparer.OrdinalIgnoreCase);

        foreach (var group in jsonGroups)
        {
            var ordered = group
                .OrderByDescending(c => ParseVersionSafe(c.AppVersion))
                .ThenByDescending(c => c.LastModified)
                .ToList();

            if (ordered.Count > 0)
            {
                ordered[0].IsLatestForEnvironment = true;
            }

            var latest = ordered.FirstOrDefault();
            foreach (var cfg in ordered)
            {
                ClassifyConfigItem(cfg, latest);
            }
        }

        // Classify orphaned XRef folders (no JSON)
        foreach (var cfg in items.Where(c => !c.HasJson))
        {
            ClassifyConfigItem(cfg, latestInEnv: null);
        }

        return items
            .OrderBy(c => c.EnvironmentName, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(c => ParseVersionSafe(c.AppVersion))
            .ToList();
    }

    private static void ParseConfigJson(string jsonPath, string rootPath, UdeConfigItem item)
    {
        try
        {
            var text = File.ReadAllText(jsonPath);
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            item.CrossReferencesDatabaseName = GetStringProp(root, "CrossReferencesDatabaseName");
            item.CrossReferencesDbServerName = GetStringProp(root, "CrossReferencesDbServerName");
            item.FrameworkDirectory = GetStringProp(root, "FrameworkDirectory");
            item.ModelStoreFolder = GetStringProp(root, "ModelStoreFolder");
            item.RuntimePackagesDirectory = GetStringProp(root, "RuntimePackagesDirectory");
            item.Description = GetStringProp(root, "Description");

            string? refPath = null;
            if (root.TryGetProperty("ReferencePackagesPaths", out var refPathsEl)
                && refPathsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in refPathsEl.EnumerateArray())
                {
                    if (el.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(el.GetString()))
                    {
                        refPath = el.GetString();
                        break;
                    }
                }
            }

            var extractedVer = FileSystemScanner.TryExtractVersionFromPath(item.FrameworkDirectory, rootPath)
                ?? FileSystemScanner.TryExtractVersionFromPath(refPath, rootPath);

            if (!string.IsNullOrWhiteSpace(extractedVer))
            {
                item.AppVersion = extractedVer;
            }

            bool isTemplate =
                (!string.IsNullOrWhiteSpace(item.FrameworkDirectory) && item.FrameworkDirectory.Contains(@"\user1\", StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrWhiteSpace(refPath) && refPath.Contains(@"\user1\", StringComparison.OrdinalIgnoreCase))
                || string.Equals(item.Description?.Trim(), "Sample Description", StringComparison.OrdinalIgnoreCase)
                || string.Equals(item.CrossReferencesDatabaseName?.Trim(), "SampleXRef", StringComparison.OrdinalIgnoreCase);

            if (isTemplate)
            {
                item.IsRestoringOrTemplate = true;
            }
        }
        catch
        {
            item.Description = "Warning: Failed to parse XPPConfig JSON.";
        }
    }

    private static void ClassifyConfigItem(UdeConfigItem cfg, UdeConfigItem? latestInEnv)
    {
        if (cfg.AttachedDatabases.Any(d => d.IsRestoring) || cfg.IsRestoringOrTemplate)
        {
            cfg.Status = "Restoring";
            cfg.IsRecommended = false;
            cfg.IsProtected = true;
            cfg.ProtectionReason = cfg.AttachedDatabases.Any(d => d.IsRestoring)
                ? "LocalDB cross-reference database is currently in RESTORING state (environment setup in progress)."
                : "Configuration JSON is a placeholder template (environment setup/restore in progress).";
            cfg.Reason = cfg.ProtectionReason;
            return;
        }

        if (!cfg.HasJson)
        {
            cfg.Status = "OrphanedXRef";
            cfg.IsRecommended = true;
            var dbNote = cfg.AttachedDatabases.Count > 0
                ? $" Includes {cfg.AttachedDatabases.Count} attached LocalDB database(s) that will be detached first."
                : string.Empty;
            cfg.Reason = $"Cross-reference database folder without a matching .json configuration file.{dbNote}";
            return;
        }

        if (!cfg.IsLatestForEnvironment)
        {
            cfg.Status = "Superseded";
            cfg.IsRecommended = false;
            var latestNote = latestInEnv is not null
                ? $" Newer configuration {latestInEnv.AppVersion} exists for '{cfg.EnvironmentName}'{(latestInEnv.IsRestoringOrTemplate ? " (note: newer config is currently restoring/template)" : "")}."
                : string.Empty;
            var missingNote = !cfg.AppVersionExistsOnDisk && !string.IsNullOrWhiteSpace(cfg.AppVersion)
                ? $" Target version {cfg.AppVersion} is already absent from disk."
                : string.Empty;
            cfg.Reason = $"Older configuration for '{cfg.EnvironmentName}'.{latestNote}{missingNote}";
            return;
        }

        if (!cfg.AppVersionExistsOnDisk && !string.IsNullOrWhiteSpace(cfg.AppVersion))
        {
            cfg.Status = "BrokenVersionRef";
            cfg.IsRecommended = false;
            cfg.Reason = $"Latest JSON for '{cfg.EnvironmentName}', but target application version '{cfg.AppVersion}' does not exist on disk.";
            return;
        }

        cfg.Status = "Active";
        cfg.IsRecommended = false;
        cfg.Reason = $"Active latest configuration for '{cfg.EnvironmentName}' ({cfg.AppVersion}).";
    }

    private static List<SymLinkItem> ScanSymLinks(string rootPath, List<UdeConfigItem> configs, ProgressTracker tracker)
    {
        var symRoot = Path.Combine(rootPath, "RuntimeSymLinks");
        if (!Directory.Exists(symRoot))
        {
            return [];
        }

        var items = new List<SymLinkItem>();
        var symRootDir = new DirectoryInfo(symRoot);

        foreach (var dir in symRootDir.EnumerateDirectories("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }))
        {
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                continue;
            }

            var (realBytes, realFiles) = FileSystemScanner.ScanDirectoryStats(dir.FullName);
            tracker.AddStats(realBytes, realFiles);
            var junctions = FileSystemScanner.InspectDirectJunctions(dir.FullName, rootPath);
            bool isEmpty = junctions.Count == 0 && realFiles == 0 && !Directory.EnumerateFileSystemEntries(dir.FullName).Any();

            var symId = $"symlink:{dir.Name}";
            var referencingConfigs = configs
                .Where(c => string.Equals(c.LinkedSymLinkId, symId, StringComparison.OrdinalIgnoreCase))
                .ToList();

            bool hasBrokenTarget = junctions.Any(j => !j.TargetExists);
            string status;
            bool isRecommended;
            string reason;

            if (referencingConfigs.Count == 0)
            {
                status = "Orphaned";
                isRecommended = true;
                reason = isEmpty
                    ? "Empty RuntimeSymLinks folder not referenced by any XPPConfig .json file."
                    : $"RuntimeSymLinks folder with {junctions.Count} junction(s) not referenced by any XPPConfig .json file.";
            }
            else if (referencingConfigs.All(c => string.Equals(c.Status, "Superseded", StringComparison.OrdinalIgnoreCase)))
            {
                status = "Superseded";
                isRecommended = false;
                reason = $"Only referenced by superseded configuration(s): {string.Join(", ", referencingConfigs.Select(c => c.Key))}.";
            }
            else if (hasBrokenTarget)
            {
                status = "BrokenTarget";
                isRecommended = false;
                var brokenNames = junctions.Where(j => !j.TargetExists).Select(j => j.Name);
                reason = $"Referenced by active configuration(s), but has broken junction target(s): {string.Join(", ", brokenNames)}.";
            }
            else
            {
                status = "Active";
                isRecommended = false;
                reason = $"Active RuntimeSymLinks folder used by {string.Join(", ", referencingConfigs.Select(c => c.Key))}.";
            }

            items.Add(new SymLinkItem
            {
                Id = symId,
                Name = dir.Name,
                Path = dir.FullName,
                RealSizeBytes = realBytes,
                RealSizeFormatted = FileSystemScanner.FormatBytes(realBytes),
                RealFileCount = realFiles,
                LastModified = dir.LastWriteTime,
                IsEmpty = isEmpty,
                Junctions = junctions,
                ReferencedByConfigIds = referencingConfigs.Select(c => c.Id).ToList(),
                ReferencedByEnvNames = referencingConfigs.Select(c => c.EnvironmentName).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                Status = status,
                IsRecommended = isRecommended,
                Reason = reason
            });
        }

        return items.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static List<LogFileItem> ScanLogs(string rootPath, int logAgeDays, ProgressTracker tracker)
    {
        var logsDir = Path.Combine(rootPath, "Logs");
        if (!Directory.Exists(logsDir))
        {
            return [];
        }

        var now = DateTimeOffset.Now;
        var rootNormalized = FileSystemScanner.NormalizePath(logsDir);
        var items = new List<LogFileItem>();

        foreach (var file in new DirectoryInfo(logsDir).EnumerateFiles("*", new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
        {
            tracker.AddStats(file.Length, 1);
            var ageDays = Math.Max(0, (int)(now - file.LastWriteTime).TotalDays);
            var relative = FileSystemScanner.NormalizePath(file.FullName)[(rootNormalized.Length + 1)..];
            bool isOld = ageDays >= logAgeDays && !(ageDays == 0 && file.Length == 0);

            items.Add(new LogFileItem
            {
                Id = $"log:{relative}",
                Name = file.Name,
                Path = file.FullName,
                SizeBytes = file.Length,
                SizeFormatted = FileSystemScanner.FormatBytes(file.Length),
                LastModified = file.LastWriteTime,
                AgeDays = ageDays,
                Status = isOld ? "OldLog" : "RecentLog",
                IsRecommended = isOld,
                Reason = isOld
                    ? $"Log file is {ageDays} day(s) old (threshold: {logAgeDays} days)."
                    : $"Recent log file ({ageDays} day(s) old; threshold: {logAgeDays} days)."
            });
        }

        return items
            .OrderByDescending(l => l.AgeDays)
            .ThenByDescending(l => l.SizeBytes)
            .ToList();
    }

    private static List<GhostDatabaseItem> BuildGhostDatabases(List<AttachedLocalDbInfo> localDbs)
    {
        return localDbs
            .Where(d => d.IsGhost)
            .Select(d => new GhostDatabaseItem
            {
                Id = $"ghostdb:{d.DatabaseName}",
                DatabaseName = d.DatabaseName,
                ServerName = d.ServerName,
                StateDesc = d.StateDesc,
                MissingPhysicalFiles = d.PhysicalFiles,
                IsRecommended = true,
                Reason = $"LocalDB catalog entry '{d.DatabaseName}' ({d.StateDesc}) points to missing .mdf file(s) on disk. Dropping removes the stale SQL entry."
            })
            .ToList();
    }

    private static void LinkCrossReferences(
        List<AppVersionItem> appVersions,
        List<UdeConfigItem> configs,
        List<SymLinkItem> symLinks)
    {
        var cfgById = configs.ToDictionary(c => c.Id, StringComparer.OrdinalIgnoreCase);

        foreach (var app in appVersions)
        {
            var jsonRefs = configs
                .Where(c => c.HasJson && string.Equals(c.AppVersion, app.Version, StringComparison.OrdinalIgnoreCase))
                .ToList();

            var orphanXrefRefs = configs
                .Where(c => !c.HasJson && string.Equals(c.AppVersion, app.Version, StringComparison.OrdinalIgnoreCase))
                .Select(c => c.Id)
                .ToList();

            var symRefs = symLinks
                .Where(s => s.Junctions.Any(j => string.Equals(j.PointsToAppVersion, app.Version, StringComparison.OrdinalIgnoreCase)))
                .Select(s => s.Id)
                .ToList();

            app.ReferencedByConfigIds = jsonRefs.Select(c => c.Id).ToList();
            app.ReferencedByEnvNames = jsonRefs.Select(c => c.EnvironmentName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            app.ReferencedBySymLinkIds = symRefs;
            app.OrphanedXrefIds = orphanXrefRefs;

            if (app.ReferencedByConfigIds.Count == 0)
            {
                app.Status = "Orphaned";
                app.IsRecommended = true;
                app.Reason = app.OrphanedXrefIds.Count > 0
                    ? "Not referenced by any XPPConfig .json file (only orphaned XRef DB folders remain)."
                    : "Not referenced by any XPPConfig .json file. Safe to delete.";
            }
            else if (app.ReferencedByConfigIds.All(id => string.Equals(cfgById[id].Status, "Superseded", StringComparison.OrdinalIgnoreCase)))
            {
                app.Status = "SupersededOnly";
                app.IsRecommended = false;
                app.Reason = $"Only referenced by superseded configuration(s) ({string.Join(", ", app.ReferencedByEnvNames)}). Will auto-cascade if those configs are selected.";
            }
            else if (app.ReferencedByConfigIds.Count >= 2)
            {
                app.Status = "Shared";
                app.IsRecommended = false;
                app.Reason = $"Shared by {app.ReferencedByConfigIds.Count} environment configurations ({string.Join(", ", app.ReferencedByEnvNames)}). Deleting would break them.";
            }
            else
            {
                app.Status = "InUse";
                app.IsRecommended = false;
                app.Reason = $"Actively used by {app.ReferencedByEnvNames[0]}.";
            }
        }
    }

    private static List<CleanupCandidate> BuildCandidates(UdeAnalysisReport report)
    {
        var list = new List<CleanupCandidate>();

        foreach (var app in report.AppVersions)
        {
            var priority = app.Status switch
            {
                "Orphaned" => "High",
                "SupersededOnly" => "Optional",
                _ => "Info"
            };

            list.Add(new CleanupCandidate
            {
                Id = app.Id,
                Category = "AppVersion",
                Name = app.Version,
                Path = app.Path,
                SizeBytes = app.TotalSizeBytes,
                SizeFormatted = app.TotalSizeFormatted,
                Status = app.Status,
                Priority = priority,
                IsRecommended = app.IsRecommended,
                Reason = app.Reason,
                LastModified = app.LastModified,
                RelatedIds = app.ReferencedByConfigIds.Concat(app.ReferencedBySymLinkIds).ToList(),
                AppVersion = app.Version
            });

            // Only surface standalone DYNAMICSXREFDB.bak candidate if parent AppVersion is NOT already Orphaned
            if (app.XrefBackupCandidate is not null && !string.Equals(app.Status, "Orphaned", StringComparison.OrdinalIgnoreCase))
            {
                var bak = app.XrefBackupCandidate;
                list.Add(new CleanupCandidate
                {
                    Id = bak.Id,
                    Category = "XRefBackup",
                    Name = $"{app.Version} / {bak.Name}",
                    Path = bak.Path,
                    SizeBytes = bak.SizeBytes,
                    SizeFormatted = bak.SizeFormatted,
                    Status = "OptionalBackup",
                    Priority = "Optional",
                    IsRecommended = false,
                    Reason = bak.Reason,
                    LastModified = bak.LastModified,
                    RelatedIds = [app.Id],
                    AppVersion = app.Version
                });
            }
        }

        foreach (var cfg in report.Configurations)
        {
            var category = cfg.HasJson ? "EnvironmentConfig" : "OrphanedXRef";
            var priority = cfg.Status switch
            {
                "OrphanedXRef" => "High",
                "Superseded" => "Medium",
                "BrokenVersionRef" => "Medium",
                _ => "Info"
            };

            var related = new List<string>();
            if (!string.IsNullOrWhiteSpace(cfg.AppVersion) && cfg.AppVersionExistsOnDisk)
            {
                related.Add($"appver:{cfg.AppVersion}");
            }
            if (!string.IsNullOrWhiteSpace(cfg.LinkedSymLinkId))
            {
                related.Add(cfg.LinkedSymLinkId);
            }

            list.Add(new CleanupCandidate
            {
                Id = cfg.Id,
                Category = category,
                Name = cfg.Key,
                Path = cfg.XrefFolderPath ?? cfg.JsonPath ?? string.Empty,
                SizeBytes = cfg.TotalSizeBytes,
                SizeFormatted = cfg.TotalSizeFormatted,
                Status = cfg.Status,
                Priority = priority,
                IsRecommended = cfg.IsRecommended,
                IsProtected = cfg.IsProtected,
                ProtectionReason = cfg.ProtectionReason,
                Reason = cfg.Reason,
                LastModified = cfg.LastModified,
                RelatedIds = related,
                EnvironmentName = cfg.EnvironmentName,
                AppVersion = cfg.AppVersion
            });
        }

        foreach (var sym in report.SymLinks)
        {
            var priority = sym.Status switch
            {
                "Orphaned" => "Medium",
                "Superseded" => "Optional",
                _ => "Info"
            };

            list.Add(new CleanupCandidate
            {
                Id = sym.Id,
                Category = "SymLink",
                Name = sym.Name,
                Path = sym.Path,
                SizeBytes = sym.RealSizeBytes,
                SizeFormatted = sym.RealSizeFormatted,
                Status = sym.Status,
                Priority = priority,
                IsRecommended = sym.IsRecommended,
                Reason = sym.Reason,
                LastModified = sym.LastModified,
                RelatedIds = sym.ReferencedByConfigIds.ToList()
            });
        }

        foreach (var log in report.Logs)
        {
            list.Add(new CleanupCandidate
            {
                Id = log.Id,
                Category = "Log",
                Name = log.Name,
                Path = log.Path,
                SizeBytes = log.SizeBytes,
                SizeFormatted = log.SizeFormatted,
                Status = log.Status,
                Priority = log.IsRecommended ? "Low" : "Info",
                IsRecommended = log.IsRecommended,
                Reason = log.Reason,
                LastModified = log.LastModified
            });
        }

        foreach (var ghost in report.GhostDatabases)
        {
            list.Add(new CleanupCandidate
            {
                Id = ghost.Id,
                Category = "GhostDatabase",
                Name = ghost.DatabaseName,
                Path = ghost.MissingPhysicalFiles.FirstOrDefault() ?? ghost.ServerName,
                SizeBytes = 0,
                SizeFormatted = "0 B",
                Status = "Ghost",
                Priority = "Medium",
                IsRecommended = ghost.IsRecommended,
                Reason = ghost.Reason,
                LastModified = DateTimeOffset.UtcNow
            });
        }

        return list
            .OrderByDescending(c => c.IsRecommended)
            .ThenByDescending(c => c.SizeBytes)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static StorageSummary BuildSummary(UdeAnalysisReport report)
    {
        var appBytes = report.AppVersions.Sum(v => v.TotalSizeBytes);
        var xppBytes = report.Configurations.Sum(c => c.TotalSizeBytes);
        var symBytes = report.SymLinks.Sum(s => s.RealSizeBytes);
        var logBytes = report.Logs.Sum(l => l.SizeBytes);
        var totalBytes = appBytes + xppBytes + symBytes + logBytes;

        var recommended = report.Candidates.Where(c => c.IsRecommended).ToList();
        var recBytes = recommended.Sum(c => c.SizeBytes);
        var remaining = Math.Max(0, totalBytes - recBytes);

        return new StorageSummary
        {
            TotalBytes = totalBytes,
            TotalFormatted = FileSystemScanner.FormatBytes(totalBytes),
            AppVersionsBytes = appBytes,
            AppVersionsCount = report.AppVersions.Count,
            XppConfigBytes = xppBytes,
            XppConfigCount = report.Configurations.Count,
            SymLinksBytes = symBytes,
            SymLinksCount = report.SymLinks.Count,
            LogsBytes = logBytes,
            LogsCount = report.Logs.Count,
            RecommendedBytes = recBytes,
            RecommendedCount = recommended.Count,
            RecommendedFormatted = FileSystemScanner.FormatBytes(recBytes),
            ProjectedRemainingBytes = remaining,
            ProjectedRemainingFormatted = FileSystemScanner.FormatBytes(remaining),
            TotalAttachedLocalDbCount = report.AllLocalDbs.Count,
            GhostLocalDbCount = report.GhostDatabases.Count,
            ProtectedCount = report.Candidates.Count(c => c.IsProtected)
        };
    }

    private static (string EnvName, string AppVersion) ParseConfigKey(string key)
    {
        var idx = key.IndexOf("___", StringComparison.Ordinal);
        if (idx > 0 && idx + 3 < key.Length)
        {
            return (key[..idx], key[(idx + 3)..]);
        }
        return (key, string.Empty);
    }

    private static string? GetStringProp(JsonElement obj, string name)
    {
        return obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;
    }

    private static Version ParseVersionSafe(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return new Version(0, 0, 0, 0);
        }

        if (Version.TryParse(version, out var parsed))
        {
            return parsed;
        }

        return new Version(0, 0, 0, 0);
    }

    private static List<string> GetRunningVisualStudioProcesses()
    {
        var list = new List<string>();
        try
        {
            foreach (var proc in Process.GetProcessesByName("devenv"))
            {
                try
                {
                    list.Add($"devenv.exe (PID {proc.Id})");
                }
                finally
                {
                    proc.Dispose();
                }
            }
        }
        catch
        {
            // Ignore process enumeration failures
        }
        return list;
    }
}
