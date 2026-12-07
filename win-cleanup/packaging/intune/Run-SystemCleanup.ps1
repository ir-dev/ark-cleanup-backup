<#
  Windows-level clean-up as SYSTEM (Intune platform script, SCCM, or a scheduled task running as SYSTEM).
  Runs only ARK Cleanup's fixed, allow-listed tasks; each uses Windows' own mechanism (DISM, Disk Cleanup handlers,
  Delete-DeliveryOptimizationCache) and is logged to the Application event log and the audit log.
  Policy still applies: AllowSystemCleanup=0 or ReportOnly=1 refuse everything but measuring.
#>
param(
    [string[]]$Tasks = @('system-temp', 'windows-update', 'delivery-optimization', 'error-reports', 'system-logs', 'component-cleanup')
)
$cli = Join-Path $env:ProgramFiles 'ARK Cleanup\ark-cleanup-cli.exe'
if (-not (Test-Path $cli)) { Write-Output 'ARK Cleanup & Backup (MSI) is not installed.'; exit 1 }
$failed = 0
foreach ($t in $Tasks) {
    Write-Output "== $t"
    & $cli system run $t --yes
    if ($LASTEXITCODE -ne 0) { $failed++ }
}
exit ([int]($failed -gt 0))
