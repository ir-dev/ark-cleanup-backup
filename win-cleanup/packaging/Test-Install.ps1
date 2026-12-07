<#
.SYNOPSIS
  First-run check of the ARK Cleanup & Backup deliverables on a real Windows PC (run in an elevated PowerShell, from dist\<version>).

.DESCRIPTION
  The same checks the CI workflow runs on windows-latest:
   1. portable zip: unzip, run ark-cleanup-cli version / scan / clean --dry-run
   2. MSI: silent install, the installed CLI works, Start menu shortcut + event-log source exist, silent uninstall leaves nothing
   3. organisation MSIX: trust the test certificate (if present), Add-AppxPackage, the ark-cleanup-cli alias works, Remove-AppxPackage
  Then open ArkCleanup.exe yourself once (Start menu after step 2, or the portable folder): scan, look at each page, try
  "Try the sample PC first", and on the Windows page run one task (one UAC prompt).

.EXAMPLE
  cd dist\1.0.0; ..\..\packaging\Test-Install.ps1            # x64
  ..\..\packaging\Test-Install.ps1 -Arch arm64               # on an ARM64 PC
#>
param([ValidateSet('x64', 'arm64')][string]$Arch = 'x64', [string]$Dist = '.')

$ErrorActionPreference = 'Stop'
$results = [System.Collections.Generic.List[string]]::new()
function Check($name, [scriptblock]$body) {
    try { & $body; $results.Add("PASS  $name") } catch { $results.Add("FAIL  $name — $($_.Exception.Message)") }
}
function Run($exe, [string[]]$arguments) { & $exe @arguments | Out-Host; if ($LASTEXITCODE -ne 0) { throw "$(Split-Path $exe -Leaf) $($arguments -join ' ') exited $LASTEXITCODE" } }

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) { throw 'Run this in an elevated PowerShell (the MSI installs per machine).' }
$zip = Get-ChildItem $Dist -Filter "ARK-Cleanup-*-$Arch-portable.zip" | Select-Object -First 1
$msi = Get-ChildItem $Dist -Filter "ARK-Cleanup-*-$Arch.msi" | Select-Object -First 1
$msix = Get-ChildItem $Dist -Filter "ARK-Cleanup-*-$Arch.msix" | Select-Object -First 1
if (-not $msix) { $msix = Get-ChildItem $Dist -Filter 'ARK-Cleanup-*.msixbundle' | Select-Object -First 1 }
$cer = Get-ChildItem $Dist -Filter '*signing-certificate.cer' | Select-Object -First 1

if ($zip) {
    Check "portable zip runs ($($zip.Name))" {
        $dir = Join-Path $env:TEMP "ark-cleanup-portable-test"
        if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
        Expand-Archive $zip.FullName $dir
        Run (Join-Path $dir 'ark-cleanup-cli.exe') @('version')
        Run (Join-Path $dir 'ark-cleanup-cli.exe') @('scan', '--no-system', '--top', '10')
        Run (Join-Path $dir 'ark-cleanup-cli.exe') @('clean', '--tier', '1', '--dry-run')
    }
}

if ($msi) {
    $cli = Join-Path $env:ProgramFiles 'ARK Cleanup\ark-cleanup-cli.exe'
    Check "MSI installs silently ($($msi.Name))" {
        $p = Start-Process msiexec.exe -ArgumentList '/i', "`"$($msi.FullName)`"", '/qn', '/l*v', "`"$env:TEMP\ark-cleanup-install.log`"" -Wait -PassThru
        if ($p.ExitCode -ne 0) { throw "msiexec exit $($p.ExitCode); log: $env:TEMP\ark-cleanup-install.log" }
    }
    Check 'installed ark-cleanup-cli works' { Run $cli @('version'); Run $cli @('policy') }
    Check 'Start menu shortcut' { if (-not (Test-Path "$env:ProgramData\Microsoft\Windows\Start Menu\Programs\ARK Cleanup & Backup.lnk")) { throw 'missing' } }
    Check 'event-log source registered' { if (-not (Test-Path 'HKLM:\SYSTEM\CurrentControlSet\Services\EventLog\Application\ARK Cleanup')) { throw 'missing' } }
    Write-Host "`nOpen ARK Cleanup & Backup from the Start menu now if you want to try the app installed; press Enter to uninstall." -ForegroundColor Yellow
    [void](Read-Host)
    Check 'MSI uninstalls cleanly' {
        $p = Start-Process msiexec.exe -ArgumentList '/x', "`"$($msi.FullName)`"", '/qn' -Wait -PassThru
        if ($p.ExitCode -ne 0) { throw "msiexec /x exit $($p.ExitCode)" }
        if (Test-Path $cli) { throw 'ark-cleanup-cli.exe left behind' }
    }
}

if ($msix) {
    Check "MSIX installs ($($msix.Name))" {
        if ($cer) { Import-Certificate -FilePath $cer.FullName -CertStoreLocation Cert:\LocalMachine\TrustedPeople | Out-Null }
        Add-AppxPackage -Path $msix.FullName
    }
    Check 'MSIX ark-cleanup-cli alias works' { Run "$env:LOCALAPPDATA\Microsoft\WindowsApps\ark-cleanup-cli.exe" @('version') }
    Check 'MSIX removes cleanly' {
        $pkg = Get-AppxPackage | Where-Object { $_.Name -like '*ArkCleanup*' } | Select-Object -First 1
        if (-not $pkg) { throw 'package not found' }
        Remove-AppxPackage -Package $pkg.PackageFullName
    }
}

Write-Host "`n== Results" -ForegroundColor Cyan
$results | ForEach-Object { Write-Host $_ -ForegroundColor $(if ($_ -like 'PASS*') { 'Green' } else { 'Red' }) }
if ($results -like 'FAIL*') { exit 1 }
