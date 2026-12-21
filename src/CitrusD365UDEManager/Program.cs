using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CitrusD365UDEManager.Models;
using CitrusD365UDEManager.Services;

namespace CitrusD365UDEManager;

public partial class Program
{
    public const string AppVersion = "1.0.0";

    private static readonly JsonSerializerOptions CliJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        WriteIndented = true
    };

    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        if (args.Length == 0)
        {
            return await RunServeCommandAsync(args);
        }

        var command = args[0].Trim();
        var subArgs = args.Skip(1).ToArray();

        if (command.Equals("--help", StringComparison.OrdinalIgnoreCase)
            || command.Equals("-h", StringComparison.OrdinalIgnoreCase)
            || command.Equals("help", StringComparison.OrdinalIgnoreCase))
        {
            PrintUsage();
            return 0;
        }

        if (command.Equals("version", StringComparison.OrdinalIgnoreCase)
            || command.Equals("--version", StringComparison.OrdinalIgnoreCase)
            || command.Equals("-v", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine($"CitrusD365UDEManager {AppVersion}");
            return 0;
        }

        try
        {
            return command.ToLowerInvariant() switch
            {
                "analyze" => await RunAnalyzeCommandAsync(subArgs),
                "clean" => await RunCleanCommandAsync(subArgs),
                "export-script" => await RunExportScriptCommandAsync(subArgs),
                "serve" => await RunServeCommandAsync(subArgs),
                "generate-mock" => RunGenerateMockCommand(subArgs),
                _ when command.StartsWith('-') => await RunServeCommandAsync(args),
                _ => UnknownCommand(command)
            };
        }
        catch (DirectoryNotFoundException ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 2;
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine($"Argument error: {ex.Message}");
            return 2;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Unexpected error: {ex.Message}");
            return 1;
        }
    }

    public static WebApplication CreateWebApplication(
        string? defaultPath = null,
        int port = 5077,
        int defaultLogAgeDays = 14,
        bool defaultSkipLocalDb = false)
    {
        var webRoot = ResolveWebRootPath();
        var contentRoot = Directory.GetParent(webRoot)?.FullName ?? AppContext.BaseDirectory;

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ContentRootPath = contentRoot,
            WebRootPath = webRoot
        });

        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
        builder.Services.ConfigureHttpJsonOptions(opts =>
        {
            opts.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        });

        builder.Services.AddSingleton<LocalDbService>();
        builder.Services.AddSingleton<UdeAnalyzer>();
        builder.Services.AddSingleton<ScanSessionService>();
        builder.Services.AddSingleton<DeletionService>();
        builder.Services.AddSingleton<ScriptExporter>();

        var app = builder.Build();

        app.UseDefaultFiles();
        app.UseStaticFiles();

        var resolvedDefaultPath = string.IsNullOrWhiteSpace(defaultPath)
            ? FileSystemScanner.GetDefaultDynamicsRootPath()
            : FileSystemScanner.NormalizePath(defaultPath);

        static async Task<UdeAnalysisReport> ResolveReportAsync(
            string target,
            int logAgeDays,
            bool skipLocalDb,
            UdeAnalyzer analyzer,
            ScanSessionService sessions,
            CancellationToken ct)
        {
            var cached = sessions.GetCachedReport(target, logAgeDays, skipLocalDb);
            if (cached is not null)
            {
                return cached;
            }

            var fresh = await analyzer.AnalyzeAsync(target, logAgeDays, skipLocalDb, ct);
            sessions.SetCachedReport(fresh, skipLocalDb);
            return fresh;
        }

        app.MapGet("/api/health", () => Results.Ok(new
        {
            status = "ok",
            version = AppVersion,
            defaultPath = resolvedDefaultPath,
            defaultLogAgeDays,
            defaultSkipLocalDb
        }));

        app.MapPost("/api/scan/start", (
            StartScanRequest req,
            ScanSessionService sessions) =>
        {
            try
            {
                var target = string.IsNullOrWhiteSpace(req.Path) ? resolvedDefaultPath : req.Path;
                var jobId = sessions.StartScanJob(target, req.LogAgeDays, req.SkipLocalDb);
                return Results.Ok(new { jobId });
            }
            catch (DirectoryNotFoundException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapGet("/api/scan/{jobId}", (
            string jobId,
            ScanSessionService sessions) =>
        {
            var status = sessions.GetJobStatus(jobId);
            return status is null ? Results.NotFound(new { error = "Scan job not found." }) : Results.Ok(status);
        });

        app.MapGet("/api/analysis", async (
            string? path,
            int? logAgeDays,
            bool? skipLocalDb,
            UdeAnalyzer analyzer,
            ScanSessionService sessions,
            CancellationToken ct) =>
        {
            try
            {
                var target = string.IsNullOrWhiteSpace(path) ? resolvedDefaultPath : path;
                var age = logAgeDays ?? defaultLogAgeDays;
                var skip = skipLocalDb ?? defaultSkipLocalDb;
                var report = await analyzer.AnalyzeAsync(target, age, skip, ct);
                sessions.SetCachedReport(report, skip);
                return Results.Ok(report);
            }
            catch (DirectoryNotFoundException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/simulate", async (
            CascadeSimulationRequest req,
            UdeAnalyzer analyzer,
            ScanSessionService sessions,
            CancellationToken ct) =>
        {
            try
            {
                var target = string.IsNullOrWhiteSpace(req.Path) ? resolvedDefaultPath : req.Path;
                var report = await ResolveReportAsync(target, req.LogAgeDays, req.SkipLocalDb, analyzer, sessions, ct);
                var sim = analyzer.SimulateCascade(report, req);
                return Results.Ok(sim);
            }
            catch (DirectoryNotFoundException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/delete", async (
            DeleteRequest req,
            UdeAnalyzer analyzer,
            ScanSessionService sessions,
            DeletionService deletionService,
            CancellationToken ct) =>
        {
            try
            {
                var target = string.IsNullOrWhiteSpace(req.Path) ? resolvedDefaultPath : req.Path;
                var report = await ResolveReportAsync(target, req.LogAgeDays, req.SkipLocalDb, analyzer, sessions, ct);
                var result = await deletionService.ExecuteAsync(report, req, ct);
                if (!req.DryRun)
                {
                    sessions.InvalidateRoot(target);
                }
                return Results.Ok(result);
            }
            catch (DirectoryNotFoundException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/export-script", async (
            ExportScriptRequest req,
            UdeAnalyzer analyzer,
            ScanSessionService sessions,
            ScriptExporter exporter,
            HttpResponse response,
            CancellationToken ct) =>
        {
            try
            {
                var target = string.IsNullOrWhiteSpace(req.Path) ? resolvedDefaultPath : req.Path;
                var report = await ResolveReportAsync(target, req.LogAgeDays, req.SkipLocalDb, analyzer, sessions, ct);
                var script = exporter.ExportPowerShellScript(report, req);
                response.Headers.ContentDisposition = "attachment; filename=\"Clean-D365Ude.ps1\"";
                return Results.Text(script, "text/plain; charset=utf-8");
            }
            catch (DirectoryNotFoundException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/open-folder", (OpenFolderRequest req) =>
        {
            var root = string.IsNullOrWhiteSpace(req.RootPath) ? resolvedDefaultPath : req.RootPath;
            var target = req.TargetPath;

            if (string.IsNullOrWhiteSpace(target) || !FileSystemScanner.IsSameOrSubPathOf(target, root))
            {
                return Results.BadRequest(new { error = "Requested folder is outside the scanned Dynamics365 root." });
            }

            var fullTarget = FileSystemScanner.NormalizePath(target);
            if (Directory.Exists(fullTarget))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{fullTarget}\"") { UseShellExecute = true });
                return Results.Ok(new { opened = fullTarget });
            }

            if (File.Exists(fullTarget))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{fullTarget}\"") { UseShellExecute = true });
                return Results.Ok(new { opened = fullTarget });
            }

            return Results.NotFound(new { error = $"Path does not exist: '{fullTarget}'." });
        });

        return app;
    }

    private static async Task<int> RunAnalyzeCommandAsync(string[] args)
    {
        var opts = ParseOptions(args);
        var path = opts.GetValue("path");
        var logAgeDays = opts.GetInt("log-age-days", 14);
        var skipLocalDb = opts.HasFlag("skip-localdb");
        var json = opts.HasFlag("json");

        var localDb = new LocalDbService();
        var analyzer = new UdeAnalyzer(localDb);
        var report = await analyzer.AnalyzeAsync(path, logAgeDays, skipLocalDb);

        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(report, CliJsonOptions));
            return 0;
        }

        PrintHumanAnalysisReport(report);
        return 0;
    }

    private static async Task<int> RunCleanCommandAsync(string[] args)
    {
        var opts = ParseOptions(args);
        var path = opts.GetValue("path");
        var logAgeDays = opts.GetInt("log-age-days", 14);
        var skipLocalDb = opts.HasFlag("skip-localdb");
        var cascade = opts.HasFlag("cascade");
        var permanent = opts.HasFlag("permanent");
        var whatIf = opts.HasFlag("what-if");
        var force = opts.HasFlag("force");
        var yes = opts.HasFlag("yes");
        var json = opts.HasFlag("json");

        var localDb = new LocalDbService();
        var analyzer = new UdeAnalyzer(localDb);
        var deletion = new DeletionService(localDb, analyzer);

        var report = await analyzer.AnalyzeAsync(path, logAgeDays, skipLocalDb);
        var selectedIds = ResolveCliSelection(report, opts);

        if (selectedIds.Count == 0)
        {
            if (json)
            {
                var emptyReport = new DeleteReport
                {
                    RootPath = report.RootPath,
                    DryRun = whatIf,
                    Permanent = permanent,
                    ExecutedAt = DateTimeOffset.UtcNow
                };
                Console.WriteLine(JsonSerializer.Serialize(emptyReport, CliJsonOptions));
            }
            else
            {
                Console.WriteLine("No matching items selected for cleanup.");
            }
            return 0;
        }

        var sim = analyzer.SimulateCascade(report, new CascadeSimulationRequest
        {
            Path = report.RootPath,
            LogAgeDays = logAgeDays,
            SkipLocalDb = skipLocalDb,
            SelectedIds = selectedIds,
            AutoIncludeCascade = cascade
        });

        if (!whatIf && !yes)
        {
            if (Console.IsInputRedirected)
            {
                Console.Error.WriteLine("Refusing non-interactive deletion without --yes or --what-if.");
                return 2;
            }

            Console.WriteLine($"Root: {report.RootPath}");
            Console.WriteLine($"Mode: {(permanent ? "PERMANENT DELETE" : "Recycle Bin")}");
            Console.WriteLine($"Items: {sim.EffectiveSelectedIds.Count} ({sim.TotalReclaimFormatted})");
            foreach (var w in sim.Warnings)
            {
                Console.WriteLine($"WARNING: {w}");
            }
            Console.Write("Proceed with cleanup? [y/N]: ");
            var answer = Console.ReadLine()?.Trim();
            if (!string.Equals(answer, "y", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(answer, "yes", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("Cancelled.");
                return 0;
            }
        }

        var deleteResult = await deletion.ExecuteAsync(report, new DeleteRequest
        {
            Path = report.RootPath,
            LogAgeDays = logAgeDays,
            SkipLocalDb = skipLocalDb,
            SelectedIds = selectedIds,
            AutoIncludeCascade = cascade,
            Permanent = permanent,
            DryRun = whatIf,
            Force = force
        });

        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(deleteResult, CliJsonOptions));
        }
        else
        {
            PrintHumanDeleteReport(deleteResult);
        }

        return deleteResult.FailedCount > 0 ? 1 : 0;
    }

    private static async Task<int> RunExportScriptCommandAsync(string[] args)
    {
        var opts = ParseOptions(args);
        var path = opts.GetValue("path");
        var logAgeDays = opts.GetInt("log-age-days", 14);
        var skipLocalDb = opts.HasFlag("skip-localdb");
        var cascade = opts.HasFlag("cascade");
        var permanent = opts.HasFlag("permanent");
        var outFile = opts.GetValue("out");

        var localDb = new LocalDbService();
        var analyzer = new UdeAnalyzer(localDb);
        var exporter = new ScriptExporter(analyzer);

        var report = await analyzer.AnalyzeAsync(path, logAgeDays, skipLocalDb);
        var selectedIds = ResolveCliSelection(report, opts);

        var script = exporter.ExportPowerShellScript(report, new ExportScriptRequest
        {
            Path = report.RootPath,
            LogAgeDays = logAgeDays,
            SkipLocalDb = skipLocalDb,
            SelectedIds = selectedIds,
            AutoIncludeCascade = cascade,
            Permanent = permanent
        });

        if (!string.IsNullOrWhiteSpace(outFile))
        {
            var fullOut = Path.GetFullPath(outFile);
            var parent = Path.GetDirectoryName(fullOut);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }
            await File.WriteAllTextAsync(fullOut, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            Console.WriteLine($"Exported PowerShell cleanup script to: {fullOut}");
        }
        else
        {
            Console.WriteLine(script);
        }

        return 0;
    }

    private static async Task<int> RunServeCommandAsync(string[] args)
    {
        var opts = ParseOptions(args);
        var path = opts.GetValue("path");
        var port = opts.GetInt("port", 5077);
        var logAgeDays = opts.GetInt("log-age-days", 14);
        var skipLocalDb = opts.HasFlag("skip-localdb");
        var noBrowser = opts.HasFlag("no-browser");

        var app = CreateWebApplication(path, port, logAgeDays, skipLocalDb);
        await app.StartAsync();

        var url = app.Urls.FirstOrDefault() ?? $"http://127.0.0.1:{port}";
        Console.WriteLine($"CitrusD365UDEManager Web UI running at {url}");
        Console.WriteLine($"Default Dynamics365 path: {(string.IsNullOrWhiteSpace(path) ? FileSystemScanner.GetDefaultDynamicsRootPath() : FileSystemScanner.NormalizePath(path))}");
        Console.WriteLine("Press Ctrl+C to stop.");

        if (!noBrowser)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch
            {
                Console.WriteLine($"Open your browser to: {url}");
            }
        }

        await app.WaitForShutdownAsync();
        return 0;
    }

    private static int RunGenerateMockCommand(string[] args)
    {
        var opts = ParseOptions(args);
        var outDir = opts.GetValue("out");
        if (string.IsNullOrWhiteSpace(outDir))
        {
            throw new ArgumentException("Missing required --out <directory> argument for generate-mock.");
        }

        var result = MockDataGenerator.Generate(outDir);
        Console.WriteLine($"Mock UDE root created : {result.RootPath}");
        Console.WriteLine($"Mock SourceRepo       : {result.SourceRepoPath}");
        Console.WriteLine($"NTFS Junctions created: {result.JunctionsCreated}");
        return 0;
    }

    private static List<string> ResolveCliSelection(UdeAnalysisReport report, ParsedCliOptions opts)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in opts.GetMultiValues("ids"))
        {
            foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                ids.Add(part);
            }
        }

        bool anyPresetFlag = opts.HasFlag("recommended")
            || opts.HasFlag("include-superseded")
            || opts.HasFlag("include-broken")
            || opts.HasFlag("include-old-logs")
            || opts.HasFlag("include-ghost-dbs");

        if (opts.HasFlag("recommended") || (ids.Count == 0 && !anyPresetFlag))
        {
            foreach (var c in report.Candidates.Where(c => c.IsRecommended))
            {
                ids.Add(c.Id);
            }
        }

        if (opts.HasFlag("include-superseded"))
        {
            foreach (var c in report.Candidates.Where(c => string.Equals(c.Status, "Superseded", StringComparison.OrdinalIgnoreCase)))
            {
                ids.Add(c.Id);
            }
        }

        if (opts.HasFlag("include-broken"))
        {
            foreach (var c in report.Candidates.Where(c => string.Equals(c.Status, "BrokenVersionRef", StringComparison.OrdinalIgnoreCase)))
            {
                ids.Add(c.Id);
            }
        }

        if (opts.HasFlag("include-old-logs"))
        {
            foreach (var c in report.Candidates.Where(c => c.Category == "Log" && c.Status == "OldLog"))
            {
                ids.Add(c.Id);
            }
        }

        if (opts.HasFlag("include-ghost-dbs"))
        {
            foreach (var c in report.Candidates.Where(c => c.Category == "GhostDatabase"))
            {
                ids.Add(c.Id);
            }
        }

        return ids.ToList();
    }

    private static void PrintHumanAnalysisReport(UdeAnalysisReport report)
    {
        Console.WriteLine("=================================================================");
        Console.WriteLine($" CitrusD365UDEManager v{AppVersion} - UDE Storage Analysis");
        Console.WriteLine("=================================================================");
        Console.WriteLine($"Root Path          : {report.RootPath}");
        Console.WriteLine($"Scan Duration      : {report.ScanDurationMs} ms");
        Console.WriteLine($"Visual Studio      : {(report.VisualStudioRunning ? "RUNNING (" + string.Join(", ", report.RunningVsProcesses) + ")" : "Not detected")}");
        Console.WriteLine($"LocalDB Checked    : {(report.LocalDbChecked ? $"Yes ({report.AllLocalDbs.Count} D365 DBs)" : $"No ({report.LocalDbWarning})")}");
        Console.WriteLine($"Total Space Used   : {report.Summary.TotalFormatted}");
        Console.WriteLine($"Recommended Savings: {report.Summary.RecommendedFormatted} ({report.Summary.RecommendedCount} items)");
        Console.WriteLine($"Projected Remaining: {report.Summary.ProjectedRemainingFormatted}");
        Console.WriteLine();

        Console.WriteLine($"--- App Versions ({report.AppVersions.Count}) ---");
        foreach (var v in report.AppVersions)
        {
            var refs = v.ReferencedByEnvNames.Count > 0 ? string.Join(", ", v.ReferencedByEnvNames) : "(none)";
            Console.WriteLine($"  {v.Version,-15} {v.TotalSizeFormatted,10}  [{v.Status,-14}]  Refs: {refs}");
        }
        Console.WriteLine();

        Console.WriteLine($"--- Environments & XRef DBs ({report.Configurations.Count}) ---");
        foreach (var c in report.Configurations)
        {
            var dbInfo = c.AttachedDatabases.Count > 0
                ? $"DBs: {string.Join(", ", c.AttachedDatabases.Select(d => $"{d.DatabaseName}[{d.StateDesc}]"))}"
                : "No attached DB";
            Console.WriteLine($"  {c.Key,-38} {c.TotalSizeFormatted,10}  [{c.Status,-16}]  {dbInfo}");
        }
        Console.WriteLine();

        Console.WriteLine($"--- RuntimeSymLinks ({report.SymLinks.Count}) ---");
        foreach (var s in report.SymLinks)
        {
            Console.WriteLine($"  {s.Name,-25} {s.RealSizeFormatted,10}  [{s.Status,-12}]  Junctions: {s.Junctions.Count}");
        }
        Console.WriteLine();

        Console.WriteLine($"--- Logs ({report.Logs.Count}, threshold >= {report.LogAgeDays}d) ---");
        foreach (var l in report.Logs.Take(15))
        {
            Console.WriteLine($"  {l.Name,-48} {l.SizeFormatted,10}  [{l.Status,-9}]  Age: {l.AgeDays}d");
        }
        if (report.Logs.Count > 15)
        {
            Console.WriteLine($"  ... and {report.Logs.Count - 15} more log files.");
        }

        if (report.GhostDatabases.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine($"--- Ghost LocalDB Entries ({report.GhostDatabases.Count}) ---");
            foreach (var g in report.GhostDatabases)
            {
                Console.WriteLine($"  {g.DatabaseName,-40} [{g.StateDesc}]  Missing: {g.MissingPhysicalFiles.FirstOrDefault()}");
            }
        }
    }

    private static void PrintHumanDeleteReport(DeleteReport report)
    {
        Console.WriteLine("=================================================================");
        Console.WriteLine($" Cleanup Report ({(report.DryRun ? "DRY RUN" : report.Permanent ? "PERMANENT DELETE" : "RECYCLE BIN")})");
        Console.WriteLine("=================================================================");
        Console.WriteLine($"Root          : {report.RootPath}");
        Console.WriteLine($"Succeeded     : {report.SucceededCount}  | Failed: {report.FailedCount}  | Skipped: {report.SkippedCount}");
        Console.WriteLine($"Space Reclaimed: {report.TotalBytesFreedFormatted}");
        Console.WriteLine($"DBs Detached  : {report.DetachedDatabaseCount}  | Ghost DBs Dropped: {report.DroppedDatabaseCount}  | Junctions Unlinked: {report.UnlinkedJunctionCount}");
        foreach (var w in report.Warnings)
        {
            Console.WriteLine($"WARNING: {w}");
        }
        Console.WriteLine();
        foreach (var r in report.Results)
        {
            var tag = r.Succeeded ? "OK" : "ERR";
            Console.WriteLine($"  [{tag}] {r.Category,-17} {r.Name,-35} {r.BytesFreedFormatted,10}  {r.ActionTaken}");
            if (!string.IsNullOrWhiteSpace(r.Error))
            {
                Console.WriteLine($"        -> {r.Error}");
            }
        }
    }

    private static string ResolveWebRootPath()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "wwwroot"),
            Path.Combine(Directory.GetCurrentDirectory(), "wwwroot"),
            Path.Combine(Directory.GetCurrentDirectory(), "src", "CitrusD365UDEManager", "wwwroot")
        };

        foreach (var candidate in candidates)
        {
            if (Directory.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        return Path.Combine(AppContext.BaseDirectory, "wwwroot");
    }

    private static int UnknownCommand(string command)
    {
        Console.Error.WriteLine($"Unknown command: '{command}'. Run with --help for usage.");
        return 2;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("""
CitrusD365UDEManager - D365 FinOps UDE Storage Analyzer & Safe Cleanup Tool

Usage:
  CitrusD365UDEManager [serve] [--path <dir>] [--port <5077>] [--log-age-days <14>] [--skip-localdb] [--no-browser]
  CitrusD365UDEManager analyze [--path <dir>] [--log-age-days <14>] [--skip-localdb] [--json]
  CitrusD365UDEManager clean [--path <dir>] [--ids <a,b>] [--recommended] [--include-superseded]
                             [--include-broken] [--include-old-logs] [--include-ghost-dbs]
                             [--cascade] [--permanent] [--what-if] [--force] [--yes] [--skip-localdb] [--json]
  CitrusD365UDEManager export-script [--path <dir>] [--ids <a,b>] [--recommended] [--include-superseded]
                                     [--cascade] [--permanent] [--skip-localdb] [--out <file.ps1>]
  CitrusD365UDEManager generate-mock --out <dir>
  CitrusD365UDEManager --help | version
""");
    }

    private static ParsedCliOptions ParseOptions(string[] args)
    {
        var opts = new ParsedCliOptions();
        for (int i = 0; i < args.Length; i++)
        {
            var token = args[i];
            if (!token.StartsWith('-'))
            {
                continue;
            }

            var name = token.TrimStart('-').ToLowerInvariant();
            if (name.Contains('='))
            {
                var eq = name.IndexOf('=');
                var key = name[..eq];
                var val = token[(token.IndexOf('=') + 1)..];
                opts.AddValue(key, val);
                continue;
            }

            if (IsFlagOption(name))
            {
                opts.SetFlag(name);
            }
            else if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                opts.AddValue(name, args[++i]);
            }
            else
            {
                opts.SetFlag(name);
            }
        }
        return opts;
    }

    private static bool IsFlagOption(string name) => name is
        "skip-localdb" or "json" or "recommended" or "include-superseded" or
        "include-broken" or "include-old-logs" or "include-ghost-dbs" or
        "cascade" or "permanent" or "what-if" or "force" or "yes" or "no-browser";

    private sealed class ParsedCliOptions
    {
        private readonly HashSet<string> _flags = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<string>> _values = new(StringComparer.OrdinalIgnoreCase);

        public void SetFlag(string name) => _flags.Add(name);

        public void AddValue(string name, string value)
        {
            if (!_values.TryGetValue(name, out var list))
            {
                list = [];
                _values[name] = list;
            }
            list.Add(value);
        }

        public bool HasFlag(string name) => _flags.Contains(name);

        public string? GetValue(string name) =>
            _values.TryGetValue(name, out var list) && list.Count > 0 ? list[^1] : null;

        public IReadOnlyList<string> GetMultiValues(string name) =>
            _values.TryGetValue(name, out var list) ? list : Array.Empty<string>();

        public int GetInt(string name, int fallback) =>
            int.TryParse(GetValue(name), out var parsed) ? parsed : fallback;
    }
}
