# Citrus D365 UDE Storage Manager

A lightweight `.NET 10` CLI, local browser Web UI dashboard, and PowerShell 5.1+ / 7+ module for analyzing and safely cleaning **Dynamics 365 Finance & Operations Unified Developer Experience (UDE)** local storage under `%LOCALAPPDATA%\Microsoft\Dynamics365`.

## Demo Video

[![Watch the 60-Second Walkthrough](docs/assets/feature-banner.jpg)](https://youtu.be/igCwoKPieJc)

Watch on YouTube: [https://youtu.be/igCwoKPieJc](https://youtu.be/igCwoKPieJc)

## What It Analyzes & Cleans

1. **Application Versions (`<Root>\<Version>`)**: Tracks which `XPPConfig` `.json` files reference each version (detecting **Orphaned**, **SupersededOnly**, **Shared**, and **InUse** versions), separates `PackagesLocalDirectory` from large `DYNAMICSXREFDB.bak` files, and dynamically unlocks newly-orphaned versions via **Cascade Analysis** when older configs are selected for cleanup.
2. **Environment Configurations & Cross-Reference DBs (`XPPConfig\`)**: Pairs `<Env>___<Version>.json` files with their `<Env>___<Version>\` `.mdf`/`.ldf` folders and `(LocalDB)\MSSQLLocalDB` catalog entries. Identifies **Active (latest)**, **Superseded**, **OrphanedXRef** (folders without `.json`), **BrokenVersionRef**, and **Restoring / Template** configs (protected while setup/restore is in progress).
3. **Runtime Symbolic Links (`RuntimeSymLinks\`)**: Enumerates directory junctions (`bin`, `PackagesLocalDirectory`, `ZZZZ__*`), flags **Orphaned**, **Superseded**, and **BrokenTarget** folders, and never counts target directory bytes or deletes target source repositories.
4. **Logs (`Logs\`)**: Detects old extension logs beyond a configurable age threshold (`--log-age-days`, default `14`).
5. **LocalDB Health (`(LocalDB)\MSSQLLocalDB`)**: Strictly scoped to databases whose `sys.master_files.physical_name` resides inside `<Root>\XPPConfig\`. Detaches attached XRef DBs before deleting `.mdf`/`.ldf` files and identifies **Ghost** LocalDB entries whose files are already missing on disk.

---

## Quick Start

### 1. Launch Interactive Browser Web UI (One Step)

```powershell
.\Launch-UdeManager.ps1
```

Or specify a custom root path, port, or log age threshold:

```powershell
.\Launch-UdeManager.ps1 -Path "C:\Users\you\AppData\Local\Microsoft\Dynamics365" -Port 5077 -LogAgeDays 14
```

### 2. Use from PowerShell (5.1 & 7+)

```powershell
Import-Module .\powershell\CitrusD365UDEManager\CitrusD365UDEManager.psd1

# Full inventory object
$inv = Get-D365UdeInventory
$inv.Summary
$inv.AppVersions | Format-Table Version, Status, TotalSizeFormatted, ReferencedByEnvNames

# Get recommended cleanup candidates
Get-D365UdeCleanupRecommendation | Format-Table Id, Category, Name, SizeFormatted, Status

# Include superseded environment configs and preview dry-run (-WhatIf) with cascade
Get-D365UdeCleanupRecommendation -IncludeSuperseded |
    Remove-D365UdeItem -Cascade -WhatIf

# Export a standalone reviewable PowerShell cleanup script
Export-D365UdeCleanupScript -Recommended -IncludeSuperseded -Cascade -OutFile .\Clean-MyUde.ps1
```

### 3. Use Directly from CLI

```powershell
# Build solution
dotnet build CitrusD365UDEManager.sln -c Release

# Analyze local Dynamics365 storage
.\src\CitrusD365UDEManager\bin\Release\net10.0\CitrusD365UDEManager.exe analyze

# Dry-run cleanup of recommended + superseded items with cascade
.\src\CitrusD365UDEManager\bin\Release\net10.0\CitrusD365UDEManager.exe clean --recommended --include-superseded --cascade --what-if

# Test safely using synthetic mock data (creates real NTFS junctions to a mock source repo)
.\src\CitrusD365UDEManager\bin\Release\net10.0\CitrusD365UDEManager.exe generate-mock --out C:\Temp\MockDynamics365
.\src\CitrusD365UDEManager\bin\Release\net10.0\CitrusD365UDEManager.exe serve --path C:\Temp\MockDynamics365 --skip-localdb
```

---

## Safety Guarantees

- **Junction-Safe Scanning & Deletion**: `FileAttributes.ReparsePoint` folders are never traversed during size scanning and every child NTFS junction (`ZZZZ__*`, `PackagesLocalDirectory`, `bin`) is unlinked via `Directory.Delete(path, false)` *before* folder deletion or Recycle Bin move. Your source code repositories (`ModelStoreFolder`) are never modified.
- **Strict Path Containment**: Every file/folder deletion and `/api/open-folder` request is validated to reside strictly inside the scanned Dynamics365 root path.
- **Scoped LocalDB Detach**: Only LocalDB databases whose physical `.mdf`/`.ldf` path lives under `<Root>\XPPConfig\` are queried, detached, or dropped. Unrelated LocalDB databases are ignored.
- **Protected Restoring Configs**: Template JSONs (`user1` / `Sample Description`) and `RESTORING` LocalDB databases are flagged protected and blocked from deletion unless explicitly overridden with `--force`.
- **No Silent Permanent Deletion**: Recycle Bin mode (`SHFileOperationW`) reports an actionable error if multi-GB folders exceed Windows Recycle Bin quota instead of silently permanently deleting.

---

## Credits & Links

- **Project Page:** https://shashisadasivan.github.io/Citrus-D365-FO-SCM-UDE-manager/
- **Demo Video (YouTube):** https://youtu.be/igCwoKPieJc
- **Made by:** Citrus technologies NZ
- **Website:** http://citrusD365.com
- **GitHub:** https://github.com/shashisadasivan/Citrus-D365-FO-SCM-UDE-manager
- **Disclaimer:** This tool was built with AI. Always review selected items and run a Dry-Run (`-WhatIf` / Dry-Run Preview) before deleting files.
