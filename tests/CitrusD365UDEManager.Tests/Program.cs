using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CitrusD365UDEManager.Models;
using CitrusD365UDEManager.Services;

namespace CitrusD365UDEManager.Tests;

internal static class TestRunner
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public static async Task<int> Main()
    {
        var tempBase = Path.Combine(Path.GetTempPath(), $"CitrusUdeTests_{Guid.NewGuid():N}");
        var mockRoot = Path.Combine(tempBase, "Dynamics365");

        try
        {
            var mockInfo = MockDataGenerator.Generate(mockRoot);
            var localDb = new LocalDbService();
            var analyzer = new UdeAnalyzer(localDb);
            var deletion = new DeletionService(localDb, analyzer);
            var exporter = new ScriptExporter(analyzer);

            await RunTestAsync("1. Mock Generation & Full Analysis", () => TestAnalysisAsync(analyzer, mockInfo));
            await RunTestAsync("2. Junction-Safe Size Scanning", () => TestJunctionSafeSizingAsync(analyzer, mockInfo));
            await RunTestAsync("3. Dynamic Cascade Engine", () => TestDynamicCascadeAsync(analyzer, mockInfo));
            await RunTestAsync("4. Dry-Run Leaves Disk Untouched", () => TestDryRunAsync(analyzer, deletion, mockInfo));
            await RunTestAsync("5. Protection & Path Containment Guards", () => TestGuardsAsync(analyzer, deletion, mockInfo));
            await RunTestAsync("6. PowerShell Script Export", () => TestScriptExportAsync(analyzer, exporter, mockInfo));
            await RunTestAsync("7. HTTP Minimal API Integration", () => TestHttpEndpointsAsync(mockInfo));
            await RunTestAsync("8. Junction-Safe Permanent Deletion (Preserves SourceRepo)", () => TestPermanentDeletionAsync(analyzer, deletion, mockInfo));

            Console.WriteLine();
            Console.WriteLine("ALL 8 TESTS PASSED.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine();
            Console.Error.WriteLine($"TEST SUITE FAILED: {ex.Message}");
            Console.Error.WriteLine(ex.StackTrace);
            return 1;
        }
        finally
        {
            CleanupTempDir(tempBase);
        }
    }

    private static async Task RunTestAsync(string name, Func<Task> action)
    {
        await action();
        Console.WriteLine($"PASS: {name}");
    }

    private sealed class RecordingProgress : IProgress<ScanProgressInfo>
    {
        public List<ScanProgressInfo> Events { get; } = [];
        public void Report(ScanProgressInfo value)
        {
            lock (Events) Events.Add(value);
        }
    }

    private static async Task TestAnalysisAsync(UdeAnalyzer analyzer, MockGenerationResult mockInfo)
    {
        var recorder = new RecordingProgress();
        var report = await analyzer.AnalyzeAsync(mockInfo.RootPath, logAgeDays: 14, skipLocalDb: true, CancellationToken.None, recorder);

        Assert(recorder.Events.Count >= 4, $"Expected >= 4 progress events, got {recorder.Events.Count}");
        int prevPct = 0;
        foreach (var ev in recorder.Events)
        {
            Assert(ev.Percent >= 0 && ev.Percent <= 100, $"Progress percent out of range: {ev.Percent}");
            Assert(ev.Percent >= prevPct, $"Progress percent decreased from {prevPct} to {ev.Percent}");
            prevPct = ev.Percent;
        }
        Assert(recorder.Events[^1].Percent == 100, $"Final progress percent should be 100, got {recorder.Events[^1].Percent}");

        foreach (var app in report.AppVersions)
        {
            long expectedTotal = app.PackagesSizeBytes + app.XrefBackupSizeBytes + app.InstallerFilesSizeBytes;
            Assert(app.TotalSizeBytes == expectedTotal,
                $"Single-pass AppVersion {app.Version} total mismatch: {app.TotalSizeBytes} != {expectedTotal}");
        }

        Assert(report.AppVersions.Count == 4, $"Expected 4 AppVersions, got {report.AppVersions.Count}");
        AssertStatus(report.AppVersions.Single(v => v.Version == "10.0.2527.78").Status, "SupersededOnly", "10.0.2527.78");
        AssertStatus(report.AppVersions.Single(v => v.Version == "10.0.2645.90").Status, "Shared", "10.0.2645.90");
        AssertStatus(report.AppVersions.Single(v => v.Version == "10.0.2645.99").Status, "Orphaned", "10.0.2645.99");
        AssertStatus(report.AppVersions.Single(v => v.Version == "10.0.2790.105").Status, "InUse", "10.0.2790.105");

        Assert(report.Configurations.Count == 7, $"Expected 7 Configurations, got {report.Configurations.Count}");
        AssertStatus(report.Configurations.Single(c => c.Key == "demoenv___10.0.2527.78").Status, "Superseded", "demoenv old");
        AssertStatus(report.Configurations.Single(c => c.Key == "demoenv___10.0.2790.105").Status, "Active", "demoenv active");
        AssertStatus(report.Configurations.Single(c => c.Key == "alphaenv___10.0.2645.90").Status, "Active", "alphaenv");
        AssertStatus(report.Configurations.Single(c => c.Key == "betaenv___10.0.2645.90").Status, "Active", "betaenv");
        AssertStatus(report.Configurations.Single(c => c.Key == "legacyenv___10.0.2428.63").Status, "OrphanedXRef", "legacyenv");
        AssertStatus(report.Configurations.Single(c => c.Key == "brokenenv___10.0.2345.10").Status, "BrokenVersionRef", "brokenenv");

        var restoringCfg = report.Configurations.Single(c => c.Key == "newsetup___10.0.2800.1");
        AssertStatus(restoringCfg.Status, "Restoring", "newsetup");
        Assert(restoringCfg.IsProtected, "Template/restoring config must be protected.");

        Assert(report.SymLinks.Count == 6, $"Expected 6 SymLinks, got {report.SymLinks.Count}");
        AssertStatus(report.SymLinks.Single(s => s.Name == "demoenv").Status, "Active", "symlink demoenv");
        AssertStatus(report.SymLinks.Single(s => s.Name == "demoenv_old").Status, "Superseded", "symlink demoenv_old");
        AssertStatus(report.SymLinks.Single(s => s.Name == "staleenv1").Status, "Orphaned", "symlink staleenv1");
        AssertStatus(report.SymLinks.Single(s => s.Name == "staleenv_empty").Status, "Orphaned", "symlink staleenv_empty");

        Assert(report.Logs.Count == 3, $"Expected 3 Logs, got {report.Logs.Count}");
        Assert(report.Logs.Count(l => l.Status == "OldLog") == 2, "Expected 2 OldLog files.");
        Assert(report.Logs.Count(l => l.Status == "RecentLog") == 1, "Expected 1 RecentLog file.");
    }

    private static async Task TestJunctionSafeSizingAsync(UdeAnalyzer analyzer, MockGenerationResult mockInfo)
    {
        Assert(mockInfo.JunctionsCreated >= 12, $"Expected >= 12 real NTFS junctions created, got {mockInfo.JunctionsCreated}");

        var report = await analyzer.AnalyzeAsync(mockInfo.RootPath, logAgeDays: 14, skipLocalDb: true);
        var demoSym = report.SymLinks.Single(s => s.Name == "demoenv");
        var staleSym = report.SymLinks.Single(s => s.Name == "staleenv1");

        Assert(demoSym.Junctions.Count == 3, $"Expected 3 junctions in demoenv, got {demoSym.Junctions.Count}");
        Assert(demoSym.RealSizeBytes == 0, $"demoenv contains only junctions, expected RealSizeBytes == 0, got {demoSym.RealSizeBytes}");
        Assert(demoSym.Junctions.Any(j => j.IsSourceCodeLink && j.TargetExists), "Expected ZZZZ__Metadata junction to resolve to SourceRepo.");
        Assert(staleSym.RealSizeBytes == 32 * 1024, $"Expected staleenv1 RealSizeBytes == 32768 (excluding junction targets), got {staleSym.RealSizeBytes}");
    }

    private static async Task TestDynamicCascadeAsync(UdeAnalyzer analyzer, MockGenerationResult mockInfo)
    {
        var report = await analyzer.AnalyzeAsync(mockInfo.RootPath, logAgeDays: 14, skipLocalDb: true);

        // Case A: Superseded demoenv config cascades 10.0.2527.78 and symlink demoenv_old
        var simA = analyzer.SimulateCascade(report, new CascadeSimulationRequest
        {
            SelectedIds = ["config:demoenv___10.0.2527.78"],
            AutoIncludeCascade = true
        });
        Assert(simA.NewlyOrphanedAppVersions.Any(a => a.Id == "appver:10.0.2527.78"), "Expected appver:10.0.2527.78 to cascade.");
        Assert(simA.NewlyOrphanedSymLinks.Any(s => s.Id == "symlink:demoenv_old"), "Expected symlink:demoenv_old to cascade.");
        Assert(simA.EffectiveSelectedIds.Contains("appver:10.0.2527.78"), "EffectiveSelectedIds should include cascaded app version.");

        // Case B: Selecting only alphaenv does NOT cascade shared 10.0.2645.90
        var simB = analyzer.SimulateCascade(report, new CascadeSimulationRequest
        {
            SelectedIds = ["config:alphaenv___10.0.2645.90"],
            AutoIncludeCascade = true
        });
        Assert(!simB.NewlyOrphanedAppVersions.Any(a => a.Id == "appver:10.0.2645.90"), "Shared 10.0.2645.90 must NOT cascade when betaenv still uses it.");

        // Case C: Selecting BOTH alphaenv and betaenv DOES cascade 10.0.2645.90
        var simC = analyzer.SimulateCascade(report, new CascadeSimulationRequest
        {
            SelectedIds = ["config:alphaenv___10.0.2645.90", "config:betaenv___10.0.2645.90"],
            AutoIncludeCascade = true
        });
        Assert(simC.NewlyOrphanedAppVersions.Any(a => a.Id == "appver:10.0.2645.90"), "Shared 10.0.2645.90 MUST cascade when both alphaenv and betaenv are selected.");
    }

    private static async Task TestDryRunAsync(UdeAnalyzer analyzer, DeletionService deletion, MockGenerationResult mockInfo)
    {
        var report = await analyzer.AnalyzeAsync(mockInfo.RootPath, logAgeDays: 14, skipLocalDb: true);
        var res = await deletion.ExecuteAsync(report, new DeleteRequest
        {
            SelectedIds = ["symlink:staleenv1", "config:demoenv___10.0.2527.78"],
            AutoIncludeCascade = true,
            Permanent = true,
            DryRun = true,
            SkipLocalDb = true
        });

        Assert(res.DryRun, "DryRun flag should be true.");
        Assert(res.SucceededCount == 4, $"Expected 4 simulated items (staleenv1, demoenv config, demoenv_old, 10.0.2527.78), got {res.SucceededCount}");
        Assert(res.TotalBytesFreed > 0, "DryRun should calculate planned TotalBytesFreed > 0.");
        Assert(res.UnlinkedJunctionCount >= 6, $"Expected >= 6 junctions in DryRun count, got {res.UnlinkedJunctionCount}");

        Assert(Directory.Exists(Path.Combine(mockInfo.RootPath, "RuntimeSymLinks", "staleenv1")), "DryRun must NOT delete staleenv1.");
        Assert(Directory.Exists(Path.Combine(mockInfo.RootPath, "10.0.2527.78")), "DryRun must NOT delete 10.0.2527.78.");
    }

    private static async Task TestGuardsAsync(UdeAnalyzer analyzer, DeletionService deletion, MockGenerationResult mockInfo)
    {
        var report = await analyzer.AnalyzeAsync(mockInfo.RootPath, logAgeDays: 14, skipLocalDb: true);

        // Protected template config cannot be deleted without Force
        var protRes = await deletion.ExecuteAsync(report, new DeleteRequest
        {
            SelectedIds = ["config:newsetup___10.0.2800.1"],
            Permanent = true,
            DryRun = false,
            Force = false,
            SkipLocalDb = true
        });
        Assert(protRes.SkippedCount == 1 && protRes.SucceededCount == 0, "Protected config should be skipped without Force.");
        Assert(File.Exists(Path.Combine(mockInfo.RootPath, "XPPConfig", "newsetup___10.0.2800.1.json")), "Protected JSON must still exist.");

        // In-use shared AppVersion cannot be deleted without Force
        var sharedRes = await deletion.ExecuteAsync(report, new DeleteRequest
        {
            SelectedIds = ["appver:10.0.2645.90"],
            Permanent = true,
            DryRun = false,
            Force = false,
            SkipLocalDb = true
        });
        Assert(sharedRes.SkippedCount == 1 && sharedRes.SucceededCount == 0, "In-use AppVersion should be skipped without Force.");
        Assert(Directory.Exists(Path.Combine(mockInfo.RootPath, "10.0.2645.90")), "Shared AppVersion must still exist.");

        // Path containment guards
        Assert(!FileSystemScanner.IsSubPathOf(mockInfo.RootPath, mockInfo.RootPath), "Root itself must NOT pass IsSubPathOf.");
        Assert(!FileSystemScanner.IsSubPathOf(mockInfo.SourceRepoPath, mockInfo.RootPath), "Sibling SourceRepo must NOT pass IsSubPathOf.");
        Assert(!FileSystemScanner.IsSubPathOf(Path.Combine(mockInfo.RootPath, "..", "outside"), mockInfo.RootPath), "Traversal path must NOT pass IsSubPathOf.");
        Assert(FileSystemScanner.IsSubPathOf(Path.Combine(mockInfo.RootPath, "Logs", "a.log"), mockInfo.RootPath), "Valid child path must pass IsSubPathOf.");
    }

    private static async Task TestScriptExportAsync(UdeAnalyzer analyzer, ScriptExporter exporter, MockGenerationResult mockInfo)
    {
        var report = await analyzer.AnalyzeAsync(mockInfo.RootPath, logAgeDays: 14, skipLocalDb: true);
        var script = exporter.ExportPowerShellScript(report, new ExportScriptRequest
        {
            SelectedIds = ["config:demoenv___10.0.2527.78", "appver:10.0.2645.99"],
            AutoIncludeCascade = true,
            Permanent = false,
            SkipLocalDb = true
        });

        Assert(script.Contains("SupportsShouldProcess = $true", StringComparison.Ordinal), "Script must support -WhatIf via SupportsShouldProcess.");
        Assert(script.Contains("function Remove-JunctionSafe", StringComparison.Ordinal), "Script must include Remove-JunctionSafe.");
        Assert(script.Contains("10.0.2527.78", StringComparison.Ordinal), "Script must include cascaded 10.0.2527.78.");
        Assert(script.Contains("10.0.2645.99", StringComparison.Ordinal), "Script must include 10.0.2645.99.");
    }

    private static async Task TestHttpEndpointsAsync(MockGenerationResult mockInfo)
    {
        await using var app = Program.CreateWebApplication(
            defaultPath: mockInfo.RootPath,
            port: 0,
            defaultLogAgeDays: 14,
            defaultSkipLocalDb: true);

        await app.StartAsync();
        try
        {
            var baseUrl = app.Urls.First();
            using var http = new HttpClient { BaseAddress = new Uri(baseUrl) };

            var html = await http.GetStringAsync("/");
            Assert(html.Contains("Citrus D365 UDE Manager", StringComparison.Ordinal), "Root page must return index.html.");
            Assert(html.Contains("citrus-logo.png", StringComparison.Ordinal), "Root page must reference citrus-logo.png.");
            Assert(html.Contains("Citrus technologies NZ", StringComparison.Ordinal), "Root page must include 'Citrus technologies NZ'.");
            Assert(!html.Contains("Citrus technologies NZ / Shashi", StringComparison.Ordinal), "Root page must not include 'Shashi' attribution.");
            Assert(html.Contains("built with AI", StringComparison.OrdinalIgnoreCase), "Root page must include AI disclaimer.");
            Assert(html.Contains("http://citrusD365.com", StringComparison.Ordinal), "Root page must include http://citrusD365.com link.");
            Assert(html.Contains("https://github.com/shashisadasivan/Citrus-D365-FO-SCM-UDE-manager", StringComparison.Ordinal), "Root page must include GitHub repo link.");

            var logoRes = await http.GetAsync("/citrus-logo.png");
            Assert(logoRes.StatusCode == HttpStatusCode.OK, "GET /citrus-logo.png must return 200.");
            Assert(string.Equals(logoRes.Content.Headers.ContentType?.MediaType, "image/png", StringComparison.OrdinalIgnoreCase), "Logo content type must be image/png.");
            var logoBytes = await logoRes.Content.ReadAsByteArrayAsync();
            Assert(logoBytes.Length > 1000, $"Expected logo size > 1000 bytes, got {logoBytes.Length}.");

            var healthRes = await http.GetAsync("/api/health");
            Assert(healthRes.StatusCode == HttpStatusCode.OK, "GET /api/health must return 200.");

            // Test async scan job start + polling
            var startRes = await http.PostAsJsonAsync("/api/scan/start", new StartScanRequest
            {
                Path = mockInfo.RootPath,
                LogAgeDays = 14,
                SkipLocalDb = true
            }, JsonOpts);
            Assert(startRes.StatusCode == HttpStatusCode.OK, "POST /api/scan/start must return 200.");
            var startJson = await startRes.Content.ReadFromJsonAsync<JsonElement>(JsonOpts);
            var jobId = startJson.GetProperty("jobId").GetString();
            Assert(!string.IsNullOrWhiteSpace(jobId), "POST /api/scan/start must return a jobId.");

            ScanJobStatus? jobStatus = null;
            for (int attempt = 0; attempt < 60; attempt++)
            {
                jobStatus = await http.GetFromJsonAsync<ScanJobStatus>($"/api/scan/{jobId}", JsonOpts);
                Assert(jobStatus is not null, "GET /api/scan/{jobId} returned null.");
                if (jobStatus!.Status is "Completed" or "Failed") break;
                await Task.Delay(50);
            }
            Assert(jobStatus is not null && jobStatus.Status == "Completed", $"Async scan job did not complete: {jobStatus?.Status} {jobStatus?.Error}");
            Assert(jobStatus!.Progress.Percent == 100, $"Completed scan job progress should be 100, got {jobStatus.Progress.Percent}");
            Assert(jobStatus.Report is not null && jobStatus.Report.AppVersions.Count == 4, "Completed scan job must return 4 AppVersions.");

            var analysis = await http.GetFromJsonAsync<UdeAnalysisReport>("/api/analysis?skipLocalDb=true", JsonOpts);
            Assert(analysis is not null && analysis.AppVersions.Count == 4, "GET /api/analysis must return 4 AppVersions.");

            var simRes = await http.PostAsJsonAsync("/api/simulate", new CascadeSimulationRequest
            {
                Path = mockInfo.RootPath,
                SkipLocalDb = true,
                SelectedIds = ["config:demoenv___10.0.2527.78"],
                AutoIncludeCascade = true
            }, JsonOpts);
            Assert(simRes.StatusCode == HttpStatusCode.OK, "POST /api/simulate must return 200.");
            var sim = await simRes.Content.ReadFromJsonAsync<CascadeSimulationResult>(JsonOpts);
            Assert(sim is not null && sim.NewlyOrphanedAppVersions.Count == 1, "POST /api/simulate must return cascade item.");

            var delRes = await http.PostAsJsonAsync("/api/delete", new DeleteRequest
            {
                Path = mockInfo.RootPath,
                SkipLocalDb = true,
                SelectedIds = ["appver:10.0.2645.99"],
                DryRun = true
            }, JsonOpts);
            Assert(delRes.StatusCode == HttpStatusCode.OK, "POST /api/delete dry-run must return 200.");
            var del = await delRes.Content.ReadFromJsonAsync<DeleteReport>(JsonOpts);
            Assert(del is not null && del.DryRun && del.SucceededCount == 1, "Dry-run delete response invalid.");

            var expRes = await http.PostAsJsonAsync("/api/export-script", new ExportScriptRequest
            {
                Path = mockInfo.RootPath,
                SkipLocalDb = true,
                SelectedIds = ["appver:10.0.2645.99"]
            }, JsonOpts);
            Assert(expRes.StatusCode == HttpStatusCode.OK, "POST /api/export-script must return 200.");
            var scriptText = await expRes.Content.ReadAsStringAsync();
            Assert(scriptText.Contains("Remove-JunctionSafe", StringComparison.Ordinal), "Exported HTTP script must contain Remove-JunctionSafe.");
        }
        finally
        {
            await app.StopAsync();
        }
    }

    private static async Task TestPermanentDeletionAsync(UdeAnalyzer analyzer, DeletionService deletion, MockGenerationResult mockInfo)
    {
        var sentinel1 = Path.Combine(mockInfo.SourceRepoPath, "Metadata", "SentinelModel", "Descriptor", "SentinelModel.xml");
        var sentinel2 = Path.Combine(mockInfo.SourceRepoPath, "Metadata", "SentinelModel", "AxClass", "CriticalBusinessLogic.xml");
        var len1Before = new FileInfo(sentinel1).Length;
        var len2Before = new FileInfo(sentinel2).Length;

        var report = await analyzer.AnalyzeAsync(mockInfo.RootPath, logAgeDays: 14, skipLocalDb: true);
        var res = await deletion.ExecuteAsync(report, new DeleteRequest
        {
            SelectedIds = ["symlink:staleenv1", "config:demoenv___10.0.2527.78"],
            AutoIncludeCascade = true,
            Permanent = true,
            DryRun = false,
            SkipLocalDb = true
        });

        Assert(res.FailedCount == 0, $"Expected 0 failures, got {res.FailedCount}");
        Assert(res.SucceededCount == 4, $"Expected 4 deleted items, got {res.SucceededCount}");
        Assert(res.UnlinkedJunctionCount >= 6, $"Expected >= 6 junctions unlinked, got {res.UnlinkedJunctionCount}");

        Assert(!Directory.Exists(Path.Combine(mockInfo.RootPath, "RuntimeSymLinks", "staleenv1")), "staleenv1 should be deleted.");
        Assert(!Directory.Exists(Path.Combine(mockInfo.RootPath, "RuntimeSymLinks", "demoenv_old")), "demoenv_old should be cascade-deleted.");
        Assert(!File.Exists(Path.Combine(mockInfo.RootPath, "XPPConfig", "demoenv___10.0.2527.78.json")), "demoenv old json should be deleted.");
        Assert(!Directory.Exists(Path.Combine(mockInfo.RootPath, "XPPConfig", "demoenv___10.0.2527.78")), "demoenv old XRef folder should be deleted.");
        Assert(!Directory.Exists(Path.Combine(mockInfo.RootPath, "10.0.2527.78")), "10.0.2527.78 should be cascade-deleted.");

        // CRITICAL SAFETY CHECK: Sentinel files inside MockSourceRepo MUST remain completely untouched!
        Assert(File.Exists(sentinel1) && new FileInfo(sentinel1).Length == len1Before, "Sentinel 1 in SourceRepo MUST be untouched!");
        Assert(File.Exists(sentinel2) && new FileInfo(sentinel2).Length == len2Before, "Sentinel 2 in SourceRepo MUST be untouched!");
    }

    private static void AssertStatus(string actual, string expected, string context) =>
        Assert(string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase), $"[{context}] Expected status '{expected}', got '{actual}'.");

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static void CleanupTempDir(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return;
            foreach (var rp in FileSystemScanner.FindReparsePointsWithoutTraversingTargets(dir).OrderByDescending(p => p.Length))
            {
                if (Directory.Exists(rp)) Directory.Delete(rp, false);
            }
            Directory.Delete(dir, recursive: true);
        }
        catch
        {
            // Best-effort cleanup
        }
    }
}
