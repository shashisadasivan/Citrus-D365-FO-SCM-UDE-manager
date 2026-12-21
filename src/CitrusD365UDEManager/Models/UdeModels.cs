namespace CitrusD365UDEManager.Models;

public sealed class UdeAnalysisReport
{
    public string RootPath { get; set; } = string.Empty;
    public DateTimeOffset ScannedAt { get; set; }
    public long ScanDurationMs { get; set; }
    public int LogAgeDays { get; set; }
    public bool LocalDbChecked { get; set; }
    public string? LocalDbWarning { get; set; }
    public bool VisualStudioRunning { get; set; }
    public List<string> RunningVsProcesses { get; set; } = [];
    public StorageSummary Summary { get; set; } = new();
    public List<AppVersionItem> AppVersions { get; set; } = [];
    public List<UdeConfigItem> Configurations { get; set; } = [];
    public List<SymLinkItem> SymLinks { get; set; } = [];
    public List<LogFileItem> Logs { get; set; } = [];
    public List<GhostDatabaseItem> GhostDatabases { get; set; } = [];
    public List<AttachedLocalDbInfo> AllLocalDbs { get; set; } = [];
    public List<CleanupCandidate> Candidates { get; set; } = [];
}

public sealed class StorageSummary
{
    public long TotalBytes { get; set; }
    public string TotalFormatted { get; set; } = "0 B";
    public long AppVersionsBytes { get; set; }
    public int AppVersionsCount { get; set; }
    public long XppConfigBytes { get; set; }
    public int XppConfigCount { get; set; }
    public long SymLinksBytes { get; set; }
    public int SymLinksCount { get; set; }
    public long LogsBytes { get; set; }
    public int LogsCount { get; set; }
    public long RecommendedBytes { get; set; }
    public int RecommendedCount { get; set; }
    public string RecommendedFormatted { get; set; } = "0 B";
    public long ProjectedRemainingBytes { get; set; }
    public string ProjectedRemainingFormatted { get; set; } = "0 B";
    public int TotalAttachedLocalDbCount { get; set; }
    public int GhostLocalDbCount { get; set; }
    public int ProtectedCount { get; set; }
}

public sealed class AppVersionItem
{
    public string Id { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public long TotalSizeBytes { get; set; }
    public string TotalSizeFormatted { get; set; } = "0 B";
    public long PackagesSizeBytes { get; set; }
    public long XrefBackupSizeBytes { get; set; }
    public string? XrefBackupPath { get; set; }
    public long InstallerFilesSizeBytes { get; set; }
    public int FileCount { get; set; }
    public DateTimeOffset LastModified { get; set; }
    public List<string> ReferencedByConfigIds { get; set; } = [];
    public List<string> ReferencedByEnvNames { get; set; } = [];
    public List<string> ReferencedBySymLinkIds { get; set; } = [];
    public List<string> OrphanedXrefIds { get; set; } = [];
    public string Status { get; set; } = string.Empty; // Orphaned, SupersededOnly, InUse, Shared
    public bool IsRecommended { get; set; }
    public string Reason { get; set; } = string.Empty;
    public XrefBackupCandidate? XrefBackupCandidate { get; set; }
}

public sealed class XrefBackupCandidate
{
    public string Id { get; set; } = string.Empty; // bak:<version>
    public string Version { get; set; } = string.Empty;
    public string Name { get; set; } = "DYNAMICSXREFDB.bak";
    public string Path { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public string SizeFormatted { get; set; } = "0 B";
    public DateTimeOffset LastModified { get; set; }
    public string Reason { get; set; } = string.Empty;
}

public sealed class UdeConfigItem
{
    public string Id { get; set; } = string.Empty; // config:<key> or xref:<key>
    public string Key { get; set; } = string.Empty;
    public string EnvironmentName { get; set; } = string.Empty;
    public string AppVersion { get; set; } = string.Empty;
    public string? JsonPath { get; set; }
    public string? XrefFolderPath { get; set; }
    public bool HasJson { get; set; }
    public bool HasXrefFolder { get; set; }
    public bool IsRestoringOrTemplate { get; set; }
    public bool IsLatestForEnvironment { get; set; }
    public bool AppVersionExistsOnDisk { get; set; }
    public long JsonSizeBytes { get; set; }
    public long XrefSizeBytes { get; set; }
    public long TotalSizeBytes { get; set; }
    public string TotalSizeFormatted { get; set; } = "0 B";
    public DateTimeOffset LastModified { get; set; }
    public string? CrossReferencesDatabaseName { get; set; }
    public string? CrossReferencesDbServerName { get; set; }
    public string? FrameworkDirectory { get; set; }
    public string? ModelStoreFolder { get; set; }
    public string? RuntimePackagesDirectory { get; set; }
    public string? LinkedSymLinkId { get; set; }
    public string? Description { get; set; }
    public List<AttachedLocalDbInfo> AttachedDatabases { get; set; } = [];
    public string Status { get; set; } = string.Empty; // Active, Superseded, OrphanedXRef, BrokenVersionRef, Restoring
    public bool IsRecommended { get; set; }
    public bool IsProtected { get; set; }
    public string? ProtectionReason { get; set; }
    public string Reason { get; set; } = string.Empty;
}

public sealed class AttachedLocalDbInfo
{
    public string DatabaseName { get; set; } = string.Empty;
    public string StateDesc { get; set; } = string.Empty;
    public string ServerName { get; set; } = @"(LocalDB)\MSSQLLocalDB";
    public List<string> PhysicalFiles { get; set; } = [];
    public string? LinkedConfigKey { get; set; }
    public bool IsGhost { get; set; }
    public bool IsRestoring { get; set; }
}

public sealed class SymLinkItem
{
    public string Id { get; set; } = string.Empty; // symlink:<name>
    public string Name { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public long RealSizeBytes { get; set; }
    public string RealSizeFormatted { get; set; } = "0 B";
    public int RealFileCount { get; set; }
    public DateTimeOffset LastModified { get; set; }
    public bool IsEmpty { get; set; }
    public List<JunctionEntry> Junctions { get; set; } = [];
    public List<string> ReferencedByConfigIds { get; set; } = [];
    public List<string> ReferencedByEnvNames { get; set; } = [];
    public string Status { get; set; } = string.Empty; // Active, Superseded, Orphaned, BrokenTarget
    public bool IsRecommended { get; set; }
    public string Reason { get; set; } = string.Empty;
}

public sealed class JunctionEntry
{
    public string Name { get; set; } = string.Empty;
    public string LinkType { get; set; } = string.Empty;
    public string Target { get; set; } = string.Empty;
    public bool TargetExists { get; set; }
    public string? PointsToAppVersion { get; set; }
    public bool IsSourceCodeLink { get; set; }
}

public sealed class LogFileItem
{
    public string Id { get; set; } = string.Empty; // log:<relativePath>
    public string Name { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public string SizeFormatted { get; set; } = "0 B";
    public DateTimeOffset LastModified { get; set; }
    public int AgeDays { get; set; }
    public string Status { get; set; } = string.Empty; // OldLog, RecentLog
    public bool IsRecommended { get; set; }
    public string Reason { get; set; } = string.Empty;
}

public sealed class GhostDatabaseItem
{
    public string Id { get; set; } = string.Empty; // ghostdb:<dbName>
    public string DatabaseName { get; set; } = string.Empty;
    public string ServerName { get; set; } = @"(LocalDB)\MSSQLLocalDB";
    public string StateDesc { get; set; } = string.Empty;
    public List<string> MissingPhysicalFiles { get; set; } = [];
    public bool IsRecommended { get; set; }
    public string Reason { get; set; } = string.Empty;
}

public sealed class CleanupCandidate
{
    public string Id { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty; // AppVersion, XRefBackup, EnvironmentConfig, OrphanedXRef, SymLink, Log, GhostDatabase
    public string Name { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public string SizeFormatted { get; set; } = "0 B";
    public string Status { get; set; } = string.Empty;
    public string Priority { get; set; } = "Info"; // High, Medium, Low, Optional, Info
    public bool IsRecommended { get; set; }
    public bool IsProtected { get; set; }
    public string? ProtectionReason { get; set; }
    public string Reason { get; set; } = string.Empty;
    public DateTimeOffset LastModified { get; set; }
    public List<string> RelatedIds { get; set; } = [];
    public string? EnvironmentName { get; set; }
    public string? AppVersion { get; set; }
}

public sealed class CascadeSimulationRequest
{
    public string? Path { get; set; }
    public int LogAgeDays { get; set; } = 14;
    public bool SkipLocalDb { get; set; }
    public List<string> SelectedIds { get; set; } = [];
    public bool AutoIncludeCascade { get; set; } = true;
}

public sealed class CascadeSimulationResult
{
    public List<string> RequestedSelectedIds { get; set; } = [];
    public List<string> EffectiveSelectedIds { get; set; } = [];
    public List<CascadeImpactItem> NewlyOrphanedAppVersions { get; set; } = [];
    public List<CascadeImpactItem> NewlyOrphanedSymLinks { get; set; } = [];
    public List<string> Warnings { get; set; } = [];
    public long SelectedBytes { get; set; }
    public string SelectedFormatted { get; set; } = "0 B";
    public long CascadeAdditionalBytes { get; set; }
    public string CascadeAdditionalFormatted { get; set; } = "0 B";
    public long TotalReclaimBytes { get; set; }
    public string TotalReclaimFormatted { get; set; } = "0 B";
    public long RemainingBytes { get; set; }
    public string RemainingFormatted { get; set; } = "0 B";
    public int LocalDbDetachCount { get; set; }
    public int LocalDbDropCount { get; set; }
    public int JunctionUnlinkCount { get; set; }
}

public sealed class CascadeImpactItem
{
    public string Id { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public string SizeFormatted { get; set; } = "0 B";
    public string Reason { get; set; } = string.Empty;
}

public sealed class DeleteRequest
{
    public string? Path { get; set; }
    public int LogAgeDays { get; set; } = 14;
    public bool SkipLocalDb { get; set; }
    public List<string> SelectedIds { get; set; } = [];
    public bool AutoIncludeCascade { get; set; } = true;
    public bool Permanent { get; set; }
    public bool DryRun { get; set; } = true;
    public bool Force { get; set; }
}

public sealed class DeleteReport
{
    public string RootPath { get; set; } = string.Empty;
    public bool DryRun { get; set; }
    public bool Permanent { get; set; }
    public DateTimeOffset ExecutedAt { get; set; }
    public long TotalBytesFreed { get; set; }
    public string TotalBytesFreedFormatted { get; set; } = "0 B";
    public int SucceededCount { get; set; }
    public int FailedCount { get; set; }
    public int SkippedCount { get; set; }
    public int DetachedDatabaseCount { get; set; }
    public int DroppedDatabaseCount { get; set; }
    public int UnlinkedJunctionCount { get; set; }
    public List<string> Warnings { get; set; } = [];
    public List<DeleteItemResult> Results { get; set; } = [];
}

public sealed class DeleteItemResult
{
    public string Id { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public bool Succeeded { get; set; }
    public bool DryRun { get; set; }
    public long BytesFreed { get; set; }
    public string BytesFreedFormatted { get; set; } = "0 B";
    public List<string> DetachedDatabases { get; set; } = [];
    public List<string> DroppedDatabases { get; set; } = [];
    public int UnlinkedJunctions { get; set; }
    public string ActionTaken { get; set; } = string.Empty;
    public string? Error { get; set; }
}

public sealed class ExportScriptRequest
{
    public string? Path { get; set; }
    public int LogAgeDays { get; set; } = 14;
    public bool SkipLocalDb { get; set; }
    public List<string> SelectedIds { get; set; } = [];
    public bool AutoIncludeCascade { get; set; } = true;
    public bool Permanent { get; set; }
}

public sealed class OpenFolderRequest
{
    public string? RootPath { get; set; }
    public string? TargetPath { get; set; }
}

public sealed class StartScanRequest
{
    public string? Path { get; set; }
    public int LogAgeDays { get; set; } = 14;
    public bool SkipLocalDb { get; set; }
}

public sealed class ScanProgressInfo
{
    public int Percent { get; set; }
    public string Stage { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
    public int FilesScanned { get; set; }
    public long BytesScanned { get; set; }
    public string BytesScannedFormatted { get; set; } = "0 B";
    public long ElapsedMs { get; set; }
}

public sealed class ScanJobStatus
{
    public string JobId { get; set; } = string.Empty;
    public string Status { get; set; } = "Running"; // Running, Completed, Failed
    public ScanProgressInfo Progress { get; set; } = new();
    public UdeAnalysisReport? Report { get; set; }
    public string? Error { get; set; }
}
