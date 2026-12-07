<#
  Intune Remediations (Proactive Remediations) — detection script.
  Run in the signed-in user's context (Settings: "Run this script using the logged-on credentials" = Yes),
  because caches and temporary files are per user.

  Exit 1 ("issue found") when more than $ThresholdGB of "Safe to clean" items exist, so Intune runs the
  remediation script; exit 0 otherwise. ARK Cleanup & Backup must be installed (MSI, or MSIX with the ark-cleanup-cli alias).
#>
$ThresholdGB = 5
$cli = Get-Command ark-cleanup-cli.exe -ErrorAction SilentlyContinue
if (-not $cli) {
    $cli = Join-Path $env:ProgramFiles 'ARK Cleanup\ark-cleanup-cli.exe'
    if (-not (Test-Path $cli)) { Write-Output 'ARK Cleanup & Backup is not installed.'; exit 0 }
} else { $cli = $cli.Source }

& $cli scan --max-tier 1 --no-system --no-duplicates --fail-above-gb $ThresholdGB --json - | Out-Null
switch ($LASTEXITCODE) {
    0  { Write-Output "Less than $ThresholdGB GB to clean."; exit 0 }
    10 { Write-Output "More than $ThresholdGB GB of temporary files and caches."; exit 1 }
    default { Write-Output "ark-cleanup-cli exited with $LASTEXITCODE."; exit 0 }
}
