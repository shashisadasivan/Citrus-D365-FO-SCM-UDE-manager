using System.Diagnostics;
using System.Text;
using CitrusD365UDEManager.Models;

namespace CitrusD365UDEManager.Services;

public sealed class LocalDbQueryResult
{
    public bool Checked { get; set; }
    public string? Warning { get; set; }
    public List<AttachedLocalDbInfo> Databases { get; set; } = [];
}

public sealed class LocalDbOperationResult
{
    public bool Succeeded { get; set; }
    public string? Error { get; set; }
}

public sealed class LocalDbService
{
    public const string DefaultServerName = @"(LocalDB)\MSSQLLocalDB";

    private const string DiscoverySql =
        "SET NOCOUNT ON; " +
        "SELECT d.name, d.state_desc, ISNULL(mf.physical_name, '') " +
        "FROM sys.databases d " +
        "LEFT JOIN sys.master_files mf ON d.database_id = mf.database_id " +
        "WHERE d.database_id > 4 " +
        "ORDER BY d.name;";

    public async Task<LocalDbQueryResult> GetScopedDatabasesAsync(
        string rootPath,
        string serverName = DefaultServerName,
        CancellationToken ct = default)
    {
        var result = new LocalDbQueryResult();
        var xppConfigPath = Path.Combine(rootPath, "XPPConfig");

        var (ok, output, error) = await ExecuteSqlQueryAsync(serverName, DiscoverySql, ct);
        if (!ok)
        {
            result.Checked = false;
            result.Warning = string.IsNullOrWhiteSpace(error)
                ? $"Unable to query SQL LocalDB ({serverName}). File-system analysis still ran."
                : $"Unable to query SQL LocalDB ({serverName}): {error.Trim()}. File-system analysis still ran.";
            return result;
        }

        result.Checked = true;

        var byDb = new Dictionary<string, AttachedLocalDbInfo>(StringComparer.OrdinalIgnoreCase);
        using var reader = new StringReader(output);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var parts = line.Split('|');
            if (parts.Length < 3)
            {
                continue;
            }

            var dbName = parts[0].Trim();
            var stateDesc = parts[1].Trim();
            var physicalFile = parts[2].Trim();

            if (string.IsNullOrWhiteSpace(dbName))
            {
                continue;
            }

            if (!byDb.TryGetValue(dbName, out var info))
            {
                info = new AttachedLocalDbInfo
                {
                    DatabaseName = dbName,
                    StateDesc = stateDesc,
                    ServerName = serverName,
                    IsRestoring = string.Equals(stateDesc, "RESTORING", StringComparison.OrdinalIgnoreCase)
                };
                byDb[dbName] = info;
            }

            if (!string.IsNullOrWhiteSpace(physicalFile)
                && !info.PhysicalFiles.Contains(physicalFile, StringComparer.OrdinalIgnoreCase))
            {
                info.PhysicalFiles.Add(physicalFile);
            }
        }

        // Strict containment guard: keep ONLY databases whose physical files reside inside <rootPath>\XPPConfig
        var scoped = new List<AttachedLocalDbInfo>();
        foreach (var db in byDb.Values.OrderBy(d => d.DatabaseName, StringComparer.OrdinalIgnoreCase))
        {
            bool insideXppConfig = db.PhysicalFiles.Any(f => FileSystemScanner.IsSubPathOf(f, xppConfigPath));
            if (!insideXppConfig)
            {
                continue;
            }

            db.LinkedConfigKey = ExtractLinkedConfigKey(db.PhysicalFiles, xppConfigPath);
            db.IsGhost = db.PhysicalFiles.Count > 0 && !db.PhysicalFiles.Any(File.Exists);
            scoped.Add(db);
        }

        result.Databases = scoped;
        return result;
    }

    public async Task<LocalDbOperationResult> DetachDatabaseAsync(
        string dbName,
        string rootPath,
        bool dryRun,
        string serverName = DefaultServerName,
        CancellationToken ct = default)
    {
        var query = await GetScopedDatabasesAsync(rootPath, serverName, ct);
        if (!query.Checked)
        {
            return new LocalDbOperationResult
            {
                Succeeded = false,
                Error = query.Warning ?? "LocalDB is unavailable; cannot safely detach database."
            };
        }

        var target = query.Databases.FirstOrDefault(d =>
            string.Equals(d.DatabaseName, dbName, StringComparison.OrdinalIgnoreCase));

        if (target is null)
        {
            return new LocalDbOperationResult
            {
                Succeeded = false,
                Error = $"Database '{dbName}' was not found inside '{Path.Combine(rootPath, "XPPConfig")}'."
            };
        }

        if (target.IsRestoring)
        {
            return new LocalDbOperationResult
            {
                Succeeded = false,
                Error = $"Database '{dbName}' is in RESTORING state and is protected."
            };
        }

        if (dryRun)
        {
            return new LocalDbOperationResult { Succeeded = true };
        }

        var bracketed = EscapeBracketIdentifier(target.DatabaseName);
        var literal = EscapeSqlString(target.DatabaseName);
        var sql = string.Equals(target.StateDesc, "ONLINE", StringComparison.OrdinalIgnoreCase)
            ? $"ALTER DATABASE [{bracketed}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; EXEC sp_detach_db @dbname = N'{literal}', @skipchecks = 'true';"
            : $"EXEC sp_detach_db @dbname = N'{literal}', @skipchecks = 'true';";

        var (ok, _, error) = await ExecuteSqlNonQueryAsync(serverName, sql, ct);
        return new LocalDbOperationResult
        {
            Succeeded = ok,
            Error = ok ? null : $"Failed to detach '{target.DatabaseName}': {error}"
        };
    }

    public async Task<LocalDbOperationResult> DropGhostDatabaseAsync(
        string dbName,
        string rootPath,
        bool dryRun,
        string serverName = DefaultServerName,
        CancellationToken ct = default)
    {
        var query = await GetScopedDatabasesAsync(rootPath, serverName, ct);
        if (!query.Checked)
        {
            return new LocalDbOperationResult
            {
                Succeeded = false,
                Error = query.Warning ?? "LocalDB is unavailable; cannot verify ghost database."
            };
        }

        var target = query.Databases.FirstOrDefault(d =>
            string.Equals(d.DatabaseName, dbName, StringComparison.OrdinalIgnoreCase));

        if (target is null)
        {
            return new LocalDbOperationResult
            {
                Succeeded = false,
                Error = $"Ghost database '{dbName}' was not found inside '{Path.Combine(rootPath, "XPPConfig")}'."
            };
        }

        if (target.PhysicalFiles.Any(File.Exists))
        {
            return new LocalDbOperationResult
            {
                Succeeded = false,
                Error = $"Database '{dbName}' still has existing physical files on disk and is not a ghost entry."
            };
        }

        if (dryRun)
        {
            return new LocalDbOperationResult { Succeeded = true };
        }

        var bracketed = EscapeBracketIdentifier(target.DatabaseName);
        var sql = $"DROP DATABASE [{bracketed}];";
        var (ok, _, error) = await ExecuteSqlNonQueryAsync(serverName, sql, ct);
        return new LocalDbOperationResult
        {
            Succeeded = ok,
            Error = ok ? null : $"Failed to drop ghost database '{target.DatabaseName}': {error}"
        };
    }

    private static string? ExtractLinkedConfigKey(List<string> physicalFiles, string xppConfigPath)
    {
        var normalizedConfigRoot = FileSystemScanner.NormalizePath(xppConfigPath);
        foreach (var file in physicalFiles)
        {
            if (!FileSystemScanner.IsSubPathOf(file, normalizedConfigRoot))
            {
                continue;
            }

            var normalizedFile = FileSystemScanner.NormalizePath(file);
            var relative = normalizedFile[(normalizedConfigRoot.Length + 1)..];
            var firstSegment = relative.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(firstSegment))
            {
                return firstSegment;
            }
        }

        return null;
    }

    private static async Task<(bool Ok, string Output, string Error)> ExecuteSqlQueryAsync(
        string serverName,
        string sql,
        CancellationToken ct)
    {
        var sqlCmdPath = FindSqlCmdPath();
        if (!string.IsNullOrWhiteSpace(sqlCmdPath))
        {
            var res = await RunProcessAsync(
                sqlCmdPath,
                ["-S", serverName, "-E", "-b", "-h", "-1", "-W", "-s", "|", "-l", "5", "-Q", sql],
                ct);
            if (res.ExitCode == 0)
            {
                return (true, res.StdOut, res.StdErr);
            }

            // Fallback to PowerShell System.Data.SqlClient in case sqlcmd fails due to ODBC driver mismatch
            var psFallback = await ExecuteViaPowerShellSqlClientAsync(serverName, sql, queryMode: true, ct);
            if (psFallback.Ok)
            {
                return psFallback;
            }

            var combinedErr = string.IsNullOrWhiteSpace(res.StdErr) ? res.StdOut : res.StdErr;
            return (false, res.StdOut, combinedErr);
        }

        return await ExecuteViaPowerShellSqlClientAsync(serverName, sql, queryMode: true, ct);
    }

    private static async Task<(bool Ok, string Output, string Error)> ExecuteSqlNonQueryAsync(
        string serverName,
        string sql,
        CancellationToken ct)
    {
        var sqlCmdPath = FindSqlCmdPath();
        if (!string.IsNullOrWhiteSpace(sqlCmdPath))
        {
            var res = await RunProcessAsync(
                sqlCmdPath,
                ["-S", serverName, "-E", "-b", "-l", "5", "-Q", sql],
                ct);
            if (res.ExitCode == 0)
            {
                return (true, res.StdOut, res.StdErr);
            }

            var psFallback = await ExecuteViaPowerShellSqlClientAsync(serverName, sql, queryMode: false, ct);
            if (psFallback.Ok)
            {
                return psFallback;
            }

            var combinedErr = string.IsNullOrWhiteSpace(res.StdErr) ? res.StdOut : res.StdErr;
            return (false, res.StdOut, combinedErr);
        }

        return await ExecuteViaPowerShellSqlClientAsync(serverName, sql, queryMode: false, ct);
    }

    private static async Task<(bool Ok, string Output, string Error)> ExecuteViaPowerShellSqlClientAsync(
        string serverName,
        string sql,
        bool queryMode,
        CancellationToken ct)
    {
        var escapedServer = EscapePowerShellSingleQuoted(serverName);
        var escapedSql = EscapePowerShellSingleQuoted(sql);

        var script = queryMode
            ? $"$ErrorActionPreference='Stop'; $c=New-Object System.Data.SqlClient.SqlConnection 'Server={escapedServer};Integrated Security=true;Connection Timeout=5'; $c.Open(); try {{ $cmd=$c.CreateCommand(); $cmd.CommandText='{escapedSql}'; $r=$cmd.ExecuteReader(); while($r.Read()){{ Write-Output (\"$($r[0])|$($r[1])|$($r[2])\") }} }} finally {{ $c.Close() }}"
            : $"$ErrorActionPreference='Stop'; $c=New-Object System.Data.SqlClient.SqlConnection 'Server={escapedServer};Integrated Security=true;Connection Timeout=5'; $c.Open(); try {{ $cmd=$c.CreateCommand(); $cmd.CommandTimeout=60; $cmd.CommandText='{escapedSql}'; [void]$cmd.ExecuteNonQuery() }} finally {{ $c.Close() }}";

        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var res = await RunProcessAsync(
            "powershell.exe",
            ["-NoProfile", "-NonInteractive", "-EncodedCommand", encoded],
            ct);

        return res.ExitCode == 0
            ? (true, res.StdOut, res.StdErr)
            : (false, res.StdOut, string.IsNullOrWhiteSpace(res.StdErr) ? res.StdOut : res.StdErr);
    }

    private static string? FindSqlCmdPath()
    {
        string[] knownPaths =
        [
            @"C:\Program Files\Microsoft SQL Server\Client SDK\ODBC\180\Tools\Binn\SQLCMD.EXE",
            @"C:\Program Files\Microsoft SQL Server\Client SDK\ODBC\170\Tools\Binn\SQLCMD.EXE",
            @"C:\Program Files\Microsoft SQL Server\Client SDK\ODBC\130\Tools\Binn\SQLCMD.EXE",
            @"C:\Program Files\Microsoft SQL Server\110\Tools\Binn\SQLCMD.EXE"
        ];

        foreach (var path in knownPaths)
        {
            if (File.Exists(path))
            {
                return path;
            }
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var segment in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(segment.Trim(), "sqlcmd.exe");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch
            {
                // Ignore malformed PATH segments
            }
        }

        return null;
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunProcessAsync(
        string fileName,
        IEnumerable<string> arguments,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (var arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        using var process = new Process { StartInfo = psi };
        process.Start();

        var stdOutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stdErrTask = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);

        return (process.ExitCode, await stdOutTask, await stdErrTask);
    }

    private static string EscapeBracketIdentifier(string identifier) => identifier.Replace("]", "]]");
    private static string EscapeSqlString(string value) => value.Replace("'", "''");
    private static string EscapePowerShellSingleQuoted(string value) => value.Replace("'", "''");
}
