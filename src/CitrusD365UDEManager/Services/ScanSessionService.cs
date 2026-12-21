using System.Collections.Concurrent;
using CitrusD365UDEManager.Models;

namespace CitrusD365UDEManager.Services;

public sealed class ScanSessionService
{
    private readonly UdeAnalyzer _analyzer;
    private readonly ConcurrentDictionary<string, UdeAnalysisReport> _reportCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, JobEntry> _jobs = new(StringComparer.OrdinalIgnoreCase);

    public ScanSessionService(UdeAnalyzer analyzer)
    {
        _analyzer = analyzer;
    }

    public UdeAnalysisReport? GetCachedReport(string rootPath, int logAgeDays, bool skipLocalDb)
    {
        var key = BuildCacheKey(rootPath, logAgeDays, skipLocalDb);
        return _reportCache.TryGetValue(key, out var report) ? report : null;
    }

    public void SetCachedReport(UdeAnalysisReport report, bool skipLocalDb)
    {
        var key = BuildCacheKey(report.RootPath, report.LogAgeDays, skipLocalDb);
        _reportCache[key] = report;
    }

    public void InvalidateRoot(string rootPath)
    {
        var prefix = FileSystemScanner.NormalizePath(rootPath) + "|";
        foreach (var key in _reportCache.Keys)
        {
            if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                _reportCache.TryRemove(key, out _);
            }
        }
    }

    public string StartScanJob(string rootPath, int logAgeDays, bool skipLocalDb)
    {
        var normalizedRoot = FileSystemScanner.NormalizePath(rootPath);
        if (!Directory.Exists(normalizedRoot))
        {
            throw new DirectoryNotFoundException($"Dynamics365 directory not found: '{normalizedRoot}'.");
        }

        if (logAgeDays < 0)
        {
            logAgeDays = 0;
        }

        var jobId = Guid.NewGuid().ToString("N");
        var entry = new JobEntry(jobId);
        _jobs[jobId] = entry;

        var progress = new SyncProgress(info => entry.SetProgress(info));

        _ = Task.Run(async () =>
        {
            try
            {
                var report = await _analyzer.AnalyzeAsync(
                    normalizedRoot,
                    logAgeDays,
                    skipLocalDb,
                    CancellationToken.None,
                    progress);

                SetCachedReport(report, skipLocalDb);
                entry.SetCompleted(report);
            }
            catch (Exception ex)
            {
                entry.SetFailed(ex.Message);
            }
            finally
            {
                PruneCompletedJobs();
            }
        });

        return jobId;
    }

    public ScanJobStatus? GetJobStatus(string jobId)
    {
        return _jobs.TryGetValue(jobId, out var entry) ? entry.GetSnapshot() : null;
    }

    private void PruneCompletedJobs()
    {
        var finished = _jobs.Values
            .Where(j => j.IsFinished)
            .OrderByDescending(j => j.CreatedAt)
            .Skip(10)
            .ToList();

        foreach (var old in finished)
        {
            _jobs.TryRemove(old.JobId, out _);
        }
    }

    private static string BuildCacheKey(string rootPath, int logAgeDays, bool skipLocalDb) =>
        $"{FileSystemScanner.NormalizePath(rootPath)}|{Math.Max(0, logAgeDays)}|{skipLocalDb}";

    private sealed class SyncProgress : IProgress<ScanProgressInfo>
    {
        private readonly Action<ScanProgressInfo> _handler;

        public SyncProgress(Action<ScanProgressInfo> handler)
        {
            _handler = handler;
        }

        public void Report(ScanProgressInfo value) => _handler(value);
    }

    private sealed class JobEntry
    {
        private readonly object _lock = new();
        private string _status = "Running";
        private ScanProgressInfo _progress = new()
        {
            Percent = 1,
            Stage = "Starting scan...",
            Detail = "Preparing Dynamics 365 workspace analyzer..."
        };
        private UdeAnalysisReport? _report;
        private string? _error;

        public JobEntry(string jobId)
        {
            JobId = jobId;
            CreatedAt = DateTimeOffset.UtcNow;
        }

        public string JobId { get; }
        public DateTimeOffset CreatedAt { get; }
        public bool IsFinished
        {
            get
            {
                lock (_lock)
                {
                    return _status is "Completed" or "Failed";
                }
            }
        }

        public void SetProgress(ScanProgressInfo info)
        {
            lock (_lock)
            {
                if (_status != "Running")
                {
                    return;
                }
                _progress = info;
            }
        }

        public void SetCompleted(UdeAnalysisReport report)
        {
            lock (_lock)
            {
                _status = "Completed";
                _report = report;
                _progress = new ScanProgressInfo
                {
                    Percent = 100,
                    Stage = "Scan complete",
                    Detail = $"{report.AppVersions.Count} versions, {report.Configurations.Count} configs, {report.SymLinks.Count} symlinks, {report.Logs.Count} logs",
                    FilesScanned = _progress.FilesScanned,
                    BytesScanned = report.Summary.TotalBytes,
                    BytesScannedFormatted = report.Summary.TotalFormatted,
                    ElapsedMs = report.ScanDurationMs
                };
            }
        }

        public void SetFailed(string error)
        {
            lock (_lock)
            {
                _status = "Failed";
                _error = error;
            }
        }

        public ScanJobStatus GetSnapshot()
        {
            lock (_lock)
            {
                return new ScanJobStatus
                {
                    JobId = JobId,
                    Status = _status,
                    Progress = new ScanProgressInfo
                    {
                        Percent = _progress.Percent,
                        Stage = _progress.Stage,
                        Detail = _progress.Detail,
                        FilesScanned = _progress.FilesScanned,
                        BytesScanned = _progress.BytesScanned,
                        BytesScannedFormatted = _progress.BytesScannedFormatted,
                        ElapsedMs = _progress.ElapsedMs
                    },
                    Report = _status == "Completed" ? _report : null,
                    Error = _error
                };
            }
        }
    }
}
