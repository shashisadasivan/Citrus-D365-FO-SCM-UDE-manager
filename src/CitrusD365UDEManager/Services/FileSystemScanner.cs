using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using CitrusD365UDEManager.Models;

namespace CitrusD365UDEManager.Services;

public static partial class FileSystemScanner
{
    private static readonly EnumerationOptions SafeDirOptions = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = false,
        AttributesToSkip = FileAttributes.ReparsePoint
    };

    private static readonly EnumerationOptions IncludeReparseDirOptions = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = false,
        AttributesToSkip = 0
    };

    [GeneratedRegex(@"^\d+\.\d+(?:\.\d+){1,2}$", RegexOptions.Compiled)]
    private static partial Regex VersionFolderRegex();

    [GeneratedRegex(@"[\\/](\d+\.\d+(?:\.\d+){1,2})(?:[\\/]|$)", RegexOptions.Compiled)]
    private static partial Regex EmbeddedVersionRegex();

    public static string GetDefaultDynamicsRootPath()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "Microsoft", "Dynamics365");
    }

    public static bool IsVersionFolderName(string folderName) =>
        VersionFolderRegex().IsMatch(folderName);

    public static string? TryExtractVersionFromPath(string? path, string? rootPath = null)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(rootPath))
        {
            var normalizedRoot = NormalizePath(rootPath);
            var normalizedPath = NormalizePath(path);
            if (normalizedPath.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                var relative = normalizedPath[(normalizedRoot.Length + 1)..];
                var firstSegment = relative.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                if (!string.IsNullOrEmpty(firstSegment) && IsVersionFolderName(firstSegment))
                {
                    return firstSegment;
                }
            }
        }

        var match = EmbeddedVersionRegex().Match(path);
        return match.Success ? match.Groups[1].Value : null;
    }

    public static (long TotalBytes, int FileCount) ScanDirectoryStats(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return (0, 0);
        }

        var rootInfo = new DirectoryInfo(path);
        if ((rootInfo.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            return (0, 0);
        }

        long rootBytes = 0;
        int rootFiles = 0;
        var topSubDirs = new List<DirectoryInfo>();

        try
        {
            foreach (var entry in rootInfo.EnumerateFileSystemInfos("*", SafeDirOptions))
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }

                if (entry is FileInfo fi)
                {
                    rootBytes += fi.Length;
                    rootFiles++;
                }
                else if (entry is DirectoryInfo di)
                {
                    topSubDirs.Add(di);
                }
            }
        }
        catch
        {
            return (rootBytes, rootFiles);
        }

        if (topSubDirs.Count == 0)
        {
            return (rootBytes, rootFiles);
        }

        long totalBytes = rootBytes;
        int totalFiles = rootFiles;

        Parallel.ForEach(
            Partitioner.Create(topSubDirs),
            () => (Bytes: 0L, Files: 0),
            (subDir, _, local) =>
            {
                var (b, f) = ScanDirectoryIterative(subDir);
                return (local.Bytes + b, local.Files + f);
            },
            local =>
            {
                Interlocked.Add(ref totalBytes, local.Bytes);
                Interlocked.Add(ref totalFiles, local.Files);
            });

        return (totalBytes, totalFiles);
    }

    public static (long Bytes, int Files) ScanDirectoryIterative(DirectoryInfo startDir)
    {
        long bytes = 0;
        int files = 0;
        var stack = new Stack<DirectoryInfo>();
        stack.Push(startDir);

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if ((current.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                continue;
            }

            try
            {
                foreach (var entry in current.EnumerateFileSystemInfos("*", SafeDirOptions))
                {
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        continue;
                    }

                    if (entry is FileInfo fi)
                    {
                        bytes += fi.Length;
                        files++;
                    }
                    else if (entry is DirectoryInfo di)
                    {
                        stack.Push(di);
                    }
                }
            }
            catch
            {
                // Ignore inaccessible subdirectories
            }
        }

        return (bytes, files);
    }

    public static List<JunctionEntry> InspectDirectJunctions(string dirPath, string rootPath)
    {
        var junctions = new List<JunctionEntry>();
        if (string.IsNullOrWhiteSpace(dirPath) || !Directory.Exists(dirPath))
        {
            return junctions;
        }

        var dirInfo = new DirectoryInfo(dirPath);
        try
        {
            foreach (var entry in dirInfo.EnumerateFileSystemInfos("*", IncludeReparseDirOptions))
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) == 0)
                {
                    continue;
                }

                string target = string.Empty;
                try
                {
                    var rawTarget = entry.LinkTarget;
                    if (string.IsNullOrWhiteSpace(rawTarget))
                    {
                        rawTarget = entry.ResolveLinkTarget(returnFinalTarget: false)?.FullName;
                    }
                    if (!string.IsNullOrWhiteSpace(rawTarget))
                    {
                        target = CleanReparseTarget(rawTarget);
                    }
                }
                catch
                {
                    target = string.Empty;
                }

                bool targetExists = !string.IsNullOrWhiteSpace(target) && (Directory.Exists(target) || File.Exists(target));
                string? appVer = TryExtractVersionFromPath(target, rootPath);
                bool isSourceCodeLink = entry.Name.StartsWith("ZZZZ__", StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrWhiteSpace(target)
                        && string.IsNullOrEmpty(appVer)
                        && !IsSameOrSubPathOf(target, rootPath));

                string linkType = entry is DirectoryInfo ? "Junction/SymLink" : "FileSymLink";

                junctions.Add(new JunctionEntry
                {
                    Name = entry.Name,
                    LinkType = linkType,
                    Target = target,
                    TargetExists = targetExists,
                    PointsToAppVersion = appVer,
                    IsSourceCodeLink = isSourceCodeLink
                });
            }
        }
        catch
        {
            // Ignore inaccessible directories
        }

        return junctions.OrderBy(j => j.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static List<string> FindReparsePointsWithoutTraversingTargets(string dirPath)
    {
        var found = new List<string>();
        if (string.IsNullOrWhiteSpace(dirPath) || !Directory.Exists(dirPath))
        {
            return found;
        }

        var rootInfo = new DirectoryInfo(dirPath);
        if ((rootInfo.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            found.Add(rootInfo.FullName);
            return found;
        }

        var stack = new Stack<DirectoryInfo>();
        stack.Push(rootInfo);

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            try
            {
                foreach (var entry in current.EnumerateFileSystemInfos("*", IncludeReparseDirOptions))
                {
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        found.Add(entry.FullName);
                    }
                    else if (entry is DirectoryInfo di)
                    {
                        stack.Push(di);
                    }
                }
            }
            catch
            {
                // Ignore inaccessible subdirectories
            }
        }

        return found;
    }

    public static bool IsSubPathOf(string? candidatePath, string? rootPath)
    {
        if (string.IsNullOrWhiteSpace(candidatePath) || string.IsNullOrWhiteSpace(rootPath))
        {
            return false;
        }

        try
        {
            var normalizedCandidate = NormalizePath(candidatePath);
            var normalizedRoot = NormalizePath(rootPath);

            if (string.Equals(normalizedCandidate, normalizedRoot, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return normalizedCandidate.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static bool IsSameOrSubPathOf(string? candidatePath, string? rootPath)
    {
        if (string.IsNullOrWhiteSpace(candidatePath) || string.IsNullOrWhiteSpace(rootPath))
        {
            return false;
        }

        try
        {
            var normalizedCandidate = NormalizePath(candidatePath);
            var normalizedRoot = NormalizePath(rootPath);

            return string.Equals(normalizedCandidate, normalizedRoot, StringComparison.OrdinalIgnoreCase)
                || normalizedCandidate.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static string NormalizePath(string path)
    {
        var full = Path.GetFullPath(path);
        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static string CleanReparseTarget(string rawTarget)
    {
        if (rawTarget.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            return rawTarget[4..];
        }
        return rawTarget;
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 0)
        {
            return "-" + FormatBytes(-bytes);
        }

        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int unitIndex = 0;

        while (value >= 1024.0 && unitIndex < units.Length - 1)
        {
            value /= 1024.0;
            unitIndex++;
        }

        return unitIndex == 0
            ? string.Format(CultureInfo.InvariantCulture, "{0:N0} {1}", bytes, units[unitIndex])
            : string.Format(CultureInfo.InvariantCulture, "{0:N2} {1}", value, units[unitIndex]);
    }
}
