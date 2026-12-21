@{
    RootModule           = 'CitrusD365UDEManager.psm1'
    ModuleVersion        = '1.0.0'
    GUID                 = '7f4d1d90-2b35-4e92-9c83-8a1122334455'
    Author               = 'Citrus technologies NZ'
    CompanyName          = 'Citrus technologies NZ'
    Copyright            = '(c) 2026 Citrus technologies NZ. All rights reserved.'
    Description          = 'PowerShell module for analyzing and safely cleaning Dynamics 365 FinOps UDE local storage (AppVersions, XPPConfig/XRef LocalDBs, RuntimeSymLinks, Logs) and launching the interactive Web UI.'
    PowerShellVersion    = '5.1'
    CompatiblePSEditions = @('Desktop', 'Core')
    FunctionsToExport    = @(
        'Get-D365UdeInventory',
        'Get-D365UdeCleanupRecommendation',
        'Remove-D365UdeItem',
        'Export-D365UdeCleanupScript',
        'Start-D365UdeManager'
    )
    CmdletsToExport      = @()
    VariablesToExport    = @()
    AliasesToExport      = @()
    PrivateData          = @{
        PSData = @{
            ProjectUri = 'https://github.com/shashisadasivan/Citrus-D365-FO-SCM-UDE-manager'
        }
    }
}
