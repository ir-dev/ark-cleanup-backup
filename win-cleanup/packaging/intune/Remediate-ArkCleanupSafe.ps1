<#
  Intune Remediations — remediation script (pairs with Detect-ArkCleanupSafe.ps1). Run as the signed-in user.

  Cleans the "Safe to clean" card only: caches and temporary files that apps rebuild on their own. Nothing from
  "Easy to get back" or "Worth a look", never the Recycle Bin unless you add --empty-recycle-bin, and every
  removal is written to the audit log (and to the central folder if the AuditLogPath policy is set).
  Exit 0 = done, 3 = partly done (some files were in use), 4 = blocked by policy.
#>
$cli = Get-Command ark-cleanup-cli.exe -ErrorAction SilentlyContinue
if ($cli) { $cli = $cli.Source } else { $cli = Join-Path $env:ProgramFiles 'ARK Cleanup\ark-cleanup-cli.exe' }
if (-not (Test-Path $cli)) { Write-Output 'ARK Cleanup & Backup is not installed.'; exit 1 }

& $cli clean --tier 1 --yes --json -
$code = $LASTEXITCODE
if ($code -eq 3) { Write-Output 'Partly done: some files were in use.'; exit 0 }
exit $code
