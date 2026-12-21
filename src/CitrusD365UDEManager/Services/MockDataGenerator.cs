using System.Diagnostics;
using System.Text.Json;

namespace CitrusD365UDEManager.Services;

public sealed class MockGenerationResult
{
    public string RootPath { get; set; } = string.Empty;
    public string SourceRepoPath { get; set; } = string.Empty;
    public int JunctionsCreated { get; set; }
}

public static class MockDataGenerator
{
    public static MockGenerationResult Generate(string targetRootPath)
    {
        var fullRoot = FileSystemScanner.NormalizePath(targetRootPath);
        var parentDir = Path.GetDirectoryName(fullRoot) ?? fullRoot;
        var rootName = Path.GetFileName(fullRoot);
        var sourceRepo = Path.Combine(parentDir, $"{rootName}_SourceRepo");
        var sourceMetadata = Path.Combine(sourceRepo, "Metadata");

        Directory.CreateDirectory(fullRoot);
        Directory.CreateDirectory(sourceMetadata);

        // Sentinel files in source repo (must NEVER be counted in Dynamics365 size or touched by deletions)
        WriteSizedFile(Path.Combine(sourceMetadata, "SentinelModel", "Descriptor", "SentinelModel.xml"), 512 * 1024);
        WriteSizedFile(Path.Combine(sourceMetadata, "SentinelModel", "AxClass", "CriticalBusinessLogic.xml"), 512 * 1024);

        // 1. App Versions
        CreateAppVersion(fullRoot, "10.0.2527.78", packagesMb: 3, includeBak: false, includeInstallers: false);
        CreateAppVersion(fullRoot, "10.0.2645.90", packagesMb: 4, includeBak: false, includeInstallers: true);
        CreateAppVersion(fullRoot, "10.0.2645.99", packagesMb: 2, includeBak: true, includeInstallers: true);
        CreateAppVersion(fullRoot, "10.0.2790.105", packagesMb: 4, includeBak: true, includeInstallers: true);

        // 2. XPPConfig
        var xppRoot = Path.Combine(fullRoot, "XPPConfig");
        var symRoot = Path.Combine(fullRoot, "RuntimeSymLinks");
        Directory.CreateDirectory(xppRoot);
        Directory.CreateDirectory(symRoot);

        // demoenv (superseded 10.0.2527.78 + active 10.0.2790.105)
        CreateConfigAndXref(
            fullRoot, xppRoot, symRoot, sourceMetadata,
            envName: "demoenv", version: "10.0.2527.78", symName: "demoenv_old",
            xrefMb: 3, daysOld: 90);

        CreateConfigAndXref(
            fullRoot, xppRoot, symRoot, sourceMetadata,
            envName: "demoenv", version: "10.0.2790.105", symName: "demoenv",
            xrefMb: 4, daysOld: 2);

        // alphaenv + betaenv sharing 10.0.2645.90
        CreateConfigAndXref(
            fullRoot, xppRoot, symRoot, sourceMetadata,
            envName: "alphaenv", version: "10.0.2645.90", symName: "alphaenv",
            xrefMb: 3, daysOld: 10);

        CreateConfigAndXref(
            fullRoot, xppRoot, symRoot, sourceMetadata,
            envName: "betaenv", version: "10.0.2645.90", symName: "betaenv",
            xrefMb: 3, daysOld: 5);

        // legacyenv orphaned XRef folder (no JSON!)
        CreateXrefFolder(xppRoot, "legacyenv___10.0.2428.63", mdfBytes: 3 * 1024 * 1024, ldfBytes: 512 * 1024, daysOld: 120);

        // brokenenv referencing non-existent version 10.0.2345.10
        CreateConfigAndXref(
            fullRoot, xppRoot, symRoot, sourceMetadata,
            envName: "brokenenv", version: "10.0.2345.10", symName: "brokenenv_missing",
            xrefMb: 2, daysOld: 60);

        // newsetup template placeholder JSON (protected restoring/template)
        CreateTemplateConfigAndXref(xppRoot, "newsetup___10.0.2800.1", xrefMb: 1);

        // 3. RuntimeSymLinks
        int junctions = 0;
        junctions += CreateSymLinkFolder(fullRoot, symRoot, "demoenv", "10.0.2790.105", sourceMetadata, realBytes: 0);
        junctions += CreateSymLinkFolder(fullRoot, symRoot, "alphaenv", "10.0.2645.90", sourceMetadata, realBytes: 0);
        junctions += CreateSymLinkFolder(fullRoot, symRoot, "betaenv", "10.0.2645.90", sourceMetadata, realBytes: 0);
        junctions += CreateSymLinkFolder(fullRoot, symRoot, "demoenv_old", "10.0.2527.78", sourceMetadata, realBytes: 64 * 1024);
        junctions += CreateSymLinkFolder(fullRoot, symRoot, "staleenv1", "10.0.2645.99", sourceMetadata, realBytes: 32 * 1024);
        Directory.CreateDirectory(Path.Combine(symRoot, "staleenv_empty"));

        // 4. Logs
        var logsRoot = Path.Combine(fullRoot, "Logs");
        Directory.CreateDirectory(logsRoot);
        WriteDatedFile(Path.Combine(logsRoot, "Microsoft.PowerPlatformVSExtension_old_45d.log"), 512 * 1024, DateTime.Now.AddDays(-45));
        WriteDatedFile(Path.Combine(logsRoot, "Microsoft.PowerPlatformVSExtension_old_20d.log"), 256 * 1024, DateTime.Now.AddDays(-20));
        WriteDatedFile(Path.Combine(logsRoot, "Microsoft.PowerPlatformVSExtension_today.log"), 128 * 1024, DateTime.Now);

        return new MockGenerationResult
        {
            RootPath = fullRoot,
            SourceRepoPath = sourceRepo,
            JunctionsCreated = junctions
        };
    }

    private static void CreateAppVersion(
        string rootPath,
        string version,
        int packagesMb,
        bool includeBak,
        bool includeInstallers)
    {
        var verDir = Path.Combine(rootPath, version);
        var pkgDir = Path.Combine(verDir, "PackagesLocalDirectory");
        var binDir = Path.Combine(pkgDir, "Bin");
        var suiteBinDir = Path.Combine(pkgDir, "ApplicationSuite", "bin");

        Directory.CreateDirectory(binDir);
        Directory.CreateDirectory(suiteBinDir);

        WriteSizedFile(Path.Combine(binDir, "aos.exe"), 1024 * 1024);
        WriteSizedFile(Path.Combine(suiteBinDir, "Dynamics.AX.ApplicationSuite.dll"), Math.Max(1, packagesMb - 1) * 1024 * 1024);

        if (includeBak)
        {
            WriteSizedFile(Path.Combine(verDir, "DYNAMICSXREFDB.bak"), 4 * 1024 * 1024);
        }

        if (includeInstallers)
        {
            WriteSizedFile(Path.Combine(verDir, "Microsoft.Dynamics.FinOps.ToolsVS2022.vsix"), 512 * 1024);
            WriteSizedFile(Path.Combine(verDir, "TraceParser.msi"), 256 * 1024);
        }
    }

    private static void CreateConfigAndXref(
        string rootPath,
        string xppRoot,
        string symRoot,
        string sourceMetadata,
        string envName,
        string version,
        string symName,
        int xrefMb,
        int daysOld)
    {
        var key = $"{envName}___{version}";
        var pkgPath = Path.Combine(rootPath, version, "PackagesLocalDirectory");
        var symPath = Path.Combine(symRoot, symName);
        var dbName = $"XRef_{envName}{version.Replace(".", "")}";

        var payload = new
        {
            CrossReferencesDatabaseName = dbName,
            CrossReferencesDbServerName = @"(LocalDB)\MSSQLLocalDB",
            ModelStoreFolder = sourceMetadata,
            ModuleExclusionList = (string?)null,
            DefaultModelForNewProjects = "FleetManagement",
            DebugSourceFolder = sourceMetadata,
            FrameworkDirectory = pkgPath,
            ReferencePackagesPaths = new[] { pkgPath },
            RuntimePackagesDirectory = symPath,
            Description = $"Unified development environment {envName}. \r\nFinOps application version {version}."
        };

        var jsonPath = Path.Combine(xppRoot, $"{key}.json");
        File.WriteAllText(jsonPath, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
        File.SetLastWriteTime(jsonPath, DateTime.Now.AddDays(-daysOld));

        CreateXrefFolder(xppRoot, key, xrefMb * 1024 * 1024, 512 * 1024, daysOld);
    }

    private static void CreateTemplateConfigAndXref(string xppRoot, string key, int xrefMb)
    {
        var payload = new
        {
            CrossReferencesDatabaseName = "SampleXRef",
            CrossReferencesDbServerName = @"(LocalDB)\MSSQLLocalDB",
            DebugSourceFolder = @"C:\CustomXppMetadata",
            Description = "Sample Description",
            FrameworkDirectory = @"C:\Users\user1\AppData\Local\Microsoft\Dynamics365\PackagesLocalDirectory",
            ModelStoreFolder = @"C:\CustomXppMetadata",
            ReferencePackagesPaths = new[] { @"C:\Users\user1\AppData\Local\Microsoft\Dynamics365\PackagesLocalDirectory" },
            RuntimePackagesDirectory = @"C:\Users\user1\AppData\Local\Microsoft\Dynamics365\XppMetadata1"
        };

        var jsonPath = Path.Combine(xppRoot, $"{key}.json");
        File.WriteAllText(jsonPath, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
        CreateXrefFolder(xppRoot, key, xrefMb * 1024 * 1024, 256 * 1024, daysOld: 0);
    }

    private static void CreateXrefFolder(string xppRoot, string key, int mdfBytes, int ldfBytes, int daysOld)
    {
        var dir = Path.Combine(xppRoot, key);
        Directory.CreateDirectory(dir);
        WriteDatedFile(Path.Combine(dir, "DYNAMICSXREFDB1.mdf"), mdfBytes, DateTime.Now.AddDays(-daysOld));
        WriteDatedFile(Path.Combine(dir, "DYNAMICSXREFDB1_log.ldf"), ldfBytes, DateTime.Now.AddDays(-daysOld));
    }

    private static int CreateSymLinkFolder(
        string rootPath,
        string symRoot,
        string symName,
        string appVersion,
        string sourceMetadata,
        int realBytes)
    {
        var symFolder = Path.Combine(symRoot, symName);
        Directory.CreateDirectory(symFolder);

        int count = 0;
        var pkgTarget = Path.Combine(rootPath, appVersion, "PackagesLocalDirectory");
        var binTarget = Path.Combine(pkgTarget, "Bin");

        if (Directory.Exists(binTarget) && CreateJunction(Path.Combine(symFolder, "bin"), binTarget)) count++;
        if (Directory.Exists(pkgTarget) && CreateJunction(Path.Combine(symFolder, "PackagesLocalDirectory"), pkgTarget)) count++;
        if (Directory.Exists(sourceMetadata) && CreateJunction(Path.Combine(symFolder, "ZZZZ__Metadata"), sourceMetadata)) count++;

        if (realBytes > 0)
        {
            WriteSizedFile(Path.Combine(symFolder, "GeneratedXppSource", "generated_cache.txt"), realBytes);
        }

        return count;
    }

    public static bool CreateJunction(string linkPath, string targetPath)
    {
        if (Directory.Exists(linkPath))
        {
            return false;
        }

        var psi = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c mklink /J \"{linkPath}\" \"{targetPath}\"",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var proc = Process.Start(psi);
        proc?.WaitForExit(5000);
        return proc?.ExitCode == 0;
    }

    private static void WriteSizedFile(string path, int byteCount)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var bytes = new byte[Math.Max(0, byteCount)];
        if (bytes.Length > 0)
        {
            bytes[0] = (byte)'M';
            bytes[^1] = (byte)'Z';
        }
        File.WriteAllBytes(path, bytes);
    }

    private static void WriteDatedFile(string path, int byteCount, DateTime lastWrite)
    {
        WriteSizedFile(path, byteCount);
        File.SetLastWriteTime(path, lastWrite);
    }
}
