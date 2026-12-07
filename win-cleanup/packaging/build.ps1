<#
.SYNOPSIS
  Builds every ARK Cleanup & Backup deliverable into dist\<version>\. Runs on Windows (Windows PowerShell 5.1 or PowerShell 7).

.DESCRIPTION
  1. tests (unless -SkipTests)
  2. dotnet publish ArkCleanup.exe + ark-cleanup-cli.exe, self-contained, per architecture
  3. portable zip                      ARK-Cleanup-<v>-<arch>-portable.zip
  4. MSI (WiX 5)                       ARK-Cleanup-<v>-<arch>.msi
  5. MSIX                              Store:      ARK-Cleanup-<v>-store.msixupload (x64 + arm64 bundle, unsigned: the Store signs it)
                                       Enterprise: ARK-Cleanup-<v>.msixbundle (signed) [+ ArkCleanup.appinstaller]
  6. winget manifests for the MSI, SHA256SUMS.txt

  Needs: the .NET 10 SDK, the Windows 10/11 SDK (makeappx, makepri, signtool; Visual Studio installs it, or
  `winget install Microsoft.WindowsSDK.10.0.26100`). The WiX SDK comes from NuGet during the build.

.EXAMPLE
  ./packaging/build.ps1                                     # everything, unsigned (fine for testing and the Store upload)
  ./packaging/build.ps1 -Edition Store                      # only the Store upload
  ./packaging/build.ps1 -CertificateThumbprint 0123ABCD…    # sign exe, MSI and enterprise MSIX with a cert from the store
  ./packaging/build.ps1 -PfxPath C:\keys\code.pfx           # password from $env:ARK_CLEANUP_PFX_PASSWORD (never on the command line)
  ./packaging/build.ps1 -AppInstallerUri https://intranet/apps/ark-cleanup -ReleaseBaseUrl https://github.com/ir-dev/ark-cleanup-backup/releases/download/win-v1.0.0
#>
[CmdletBinding()]
param(
    [ValidateSet('All', 'Store', 'Enterprise', 'Installer', 'Portable')]
    [string]$Edition = 'All',
    [string[]]$Architectures = @('x64', 'arm64'),
    [string]$Configuration = 'Release',
    [switch]$SkipTests,
    [switch]$ReadyToRun,
    [string]$CertificateThumbprint,
    [string]$PfxPath,
    [string]$TimestampUrl = 'http://timestamp.digicert.com',
    [string]$AppInstallerUri,
    [string]$ReleaseBaseUrl = 'https://github.com/ir-dev/ark-cleanup-backup/releases/download/win-v{0}',
    [switch]$AllowPlaceholderIdentity
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3.0
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

function Step($text) { Write-Host "`n== $text" -ForegroundColor Cyan }
function Run($exe, [string[]]$arguments) {
    Write-Host "> $exe $($arguments -join ' ')" -ForegroundColor DarkGray
    & $exe @arguments
    if ($LASTEXITCODE -ne 0) { throw "$exe failed with exit code $LASTEXITCODE" }
}

# ---------------------------------------------------------------- version (Directory.Build.props is the only source)
[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props')
$version = $props.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "Version '$version' in Directory.Build.props must be Major.Minor.Patch" }
$msixVersion = "$version.0"
$dist = Join-Path $root "dist\$version"
$out = Join-Path $root "out"
New-Item -ItemType Directory -Force -Path $dist, $out | Out-Null
Write-Host "ARK Cleanup & Backup $version  ($Edition; $($Architectures -join ', '))"

$want = @{
    Store      = $Edition -in @('All', 'Store')
    Enterprise = $Edition -in @('All', 'Enterprise')
    Installer  = $Edition -in @('All', 'Installer')
    Portable   = $Edition -in @('All', 'Portable')
}

# ---------------------------------------------------------------- Windows SDK tools
function Find-SdkTool($name) {
    $kits = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    $hit = Get-ChildItem -Path $kits -Filter $name -Recurse -ErrorAction SilentlyContinue |
        Where-Object { $_.Directory.Name -eq 'x64' -and $_.Directory.Parent.Name -match '^\d+\.\d+\.\d+\.\d+$' } |
        Sort-Object { [version]$_.Directory.Parent.Name } -Descending | Select-Object -First 1
    if (-not $hit) { throw "$name not found. Install the Windows 10/11 SDK." }
    return $hit.FullName
}
$signing = [bool]($CertificateThumbprint -or $PfxPath)
# Without the Windows SDK, MSIX are packed by tools/MsixPack (as packaging/mac/build.sh does): one package per
# architecture, no resources.pri, no bundle.
$useMsixPack = $false
if ($want.Store -or $want.Enterprise) {
    try { $makeappx = Find-SdkTool 'makeappx.exe'; $makepri = Find-SdkTool 'makepri.exe' }
    catch {
        Write-Warning 'Windows SDK not found (makeappx, makepri): packing MSIX with tools/MsixPack instead, one package per architecture.'
        $useMsixPack = $true
        Run dotnet @('build', 'tools/MsixPack/MsixPack.csproj', '-c', 'Release', '-v', 'q', '-nologo')
        $msixpackDll = Join-Path $root 'tools\MsixPack\bin\Release\net10.0\msixpack.dll'
    }
}
if ($signing) { $signtool = Find-SdkTool 'signtool.exe' }

function Sign([string[]]$files) {
    if (-not $signing) { return }
    $common = @('sign', '/fd', 'SHA256', '/tr', $TimestampUrl, '/td', 'SHA256')
    if ($CertificateThumbprint) { $common += @('/sha1', $CertificateThumbprint) }
    else {
        if (-not $env:ARK_CLEANUP_PFX_PASSWORD) { throw 'Set $env:ARK_CLEANUP_PFX_PASSWORD for -PfxPath (it is never passed on the command line of this script).' }
        $common += @('/f', $PfxPath, '/p', $env:ARK_CLEANUP_PFX_PASSWORD)
    }
    foreach ($f in $files) { & $signtool @($common + $f) | Out-Host; if ($LASTEXITCODE -ne 0) { throw "signtool failed on $f" } }
}

# ---------------------------------------------------------------- 1. tests
if (-not $SkipTests) {
    Step 'Tests'
    Run dotnet @('test', '--project', 'tests/ArkCleanup.Core.Tests/ArkCleanup.Core.Tests.csproj', '-c', $Configuration)
    Run dotnet @('test', '--project', 'tests/ArkCleanup.App.Tests/ArkCleanup.App.Tests.csproj', '-c', $Configuration)
}

# ---------------------------------------------------------------- 2. publish
$publish = @{}
foreach ($arch in $Architectures) {
    Step "Publish win-$arch"
    $dir = Join-Path $out "publish\$arch"
    if (Test-Path $dir) { Remove-Item -Recurse -Force $dir }
    $common = @('-c', $Configuration, '-r', "win-$arch", '--self-contained', 'true', '-o', $dir, '-p:DebugType=embedded', '-p:SatelliteResourceLanguages=en')
    if ($ReadyToRun) { $common += '-p:PublishReadyToRun=true' }
    Run dotnet (@('publish', 'src/ArkCleanup.App/ArkCleanup.App.csproj') + $common)
    Run dotnet (@('publish', 'src/ArkCleanup.Cli/ArkCleanup.Cli.csproj') + $common)
    foreach ($exe in 'ArkCleanup.exe', 'ark-cleanup-cli.exe') { if (-not (Test-Path (Join-Path $dir $exe))) { throw "$exe missing from $dir" } }
    Sign @((Join-Path $dir 'ArkCleanup.exe'), (Join-Path $dir 'ark-cleanup-cli.exe'), (Join-Path $dir 'ArkCleanup.Core.dll'), (Join-Path $dir 'ArkCleanup.Windows.dll'))
    $publish[$arch] = $dir
}

# ---------------------------------------------------------------- 3. portable
if ($want.Portable) {
    foreach ($arch in $Architectures) {
        Step "Portable zip ($arch)"
        $zip = Join-Path $dist "ARK-Cleanup-$version-$arch-portable.zip"
        if (Test-Path $zip) { Remove-Item $zip }
        Set-Content -Path (Join-Path $publish[$arch] 'README.txt') -Encoding UTF8 -Value @"
ARK Cleanup & Backup $version for Windows ($arch), portable.
Unzip anywhere and run ArkCleanup.exe. Nothing is installed; settings and the audit log live in %LOCALAPPDATA%\ARK Cleanup.
ark-cleanup-cli.exe is the command line (ark-cleanup-cli help).
"@
        Compress-Archive -Path (Join-Path $publish[$arch] '*') -DestinationPath $zip
        Remove-Item (Join-Path $publish[$arch] 'README.txt')
    }
}

# ---------------------------------------------------------------- 4. MSI
if ($want.Installer) {
    foreach ($arch in $Architectures) {
        Step "MSI ($arch)"
        Run dotnet @('build', 'packaging/msi/ArkCleanup.wixproj', '-c', $Configuration, "-p:Platform=$arch", "-p:ProductVersion=$version",
            "-p:PublishDir=$($publish[$arch])", '-o', (Join-Path $out "msi\$arch"))
        $msi = Get-ChildItem (Join-Path $out "msi\$arch") -Filter '*.msi' | Select-Object -First 1
        Copy-Item $msi.FullName (Join-Path $dist "ARK-Cleanup-$version-$arch.msi") -Force
        Sign @((Join-Path $dist "ARK-Cleanup-$version-$arch.msi"))
    }
}

# ---------------------------------------------------------------- 5. MSIX
$identities = Get-Content (Join-Path $root 'packaging\msix\identity.json') -Raw | ConvertFrom-Json

function New-Msix([string]$flavour, [string]$arch) {
    $id = $identities.$flavour
    if ($flavour -eq 'store' -and $id.name -like 'REPLACE-*' -and -not $AllowPlaceholderIdentity) {
        throw 'packaging\msix\identity.json still has placeholder Store identity. Copy Package/Identity/Name and Publisher from Partner Center (or pass -AllowPlaceholderIdentity for a local test build).'
    }
    $layout = Join-Path $out "msix\$flavour\$arch\layout"
    if (Test-Path $layout) { Remove-Item -Recurse -Force $layout }
    New-Item -ItemType Directory -Force -Path $layout | Out-Null
    Copy-Item -Path (Join-Path $publish[$arch] '*') -Destination $layout -Recurse
    Copy-Item -Path (Join-Path $root 'packaging\msix\Assets') -Destination (Join-Path $layout 'Assets') -Recurse
    $extra = ''
    if ($flavour -eq 'enterprise') { $extra = "`r`n    <rescap:Capability Name=`"allowElevation`" />" }
    $manifest = (Get-Content (Join-Path $root 'packaging\msix\AppxManifest.xml') -Raw).
        Replace('$IDENTITY_NAME$', $id.name).Replace('$PUBLISHER$', $id.publisher).Replace('$PUBLISHER_DISPLAY$', $id.publisherDisplayName).
        Replace('$VERSION$', $msixVersion).Replace('$ARCH$', $arch).Replace('$EXTRA_CAPABILITIES$', $extra)
    Set-Content -Path (Join-Path $layout 'AppxManifest.xml') -Value $manifest -Encoding UTF8
    $msix = Join-Path $out "msix\$flavour\ARK-Cleanup-$version-$arch.msix"
    if ($useMsixPack) {
        if (Test-Path $msix) { Remove-Item $msix -Force }
        Run dotnet @($msixpackDll, $layout, $msix) | Out-Host
        Run dotnet @($msixpackDll, '--check', $msix) | Out-Host
        return $msix
    }
    $priConfig = Join-Path $out "msix\$flavour\$arch\priconfig.xml"
    Run $makepri @('createconfig', '/cf', $priConfig, '/dq', 'en-US', '/pv', '10.0.0', '/o') | Out-Host
    Run $makepri @('new', '/pr', $layout, '/cf', $priConfig, '/of', (Join-Path $layout 'resources.pri'), '/o') | Out-Host
    Run $makeappx @('pack', '/d', $layout, '/p', $msix, '/o') | Out-Host
    return $msix
}

function New-Bundle([string]$flavour, [string[]]$packages, [string]$target) {
    $bundleDir = Join-Path $out "msix\$flavour\bundle"
    if (Test-Path $bundleDir) { Remove-Item -Recurse -Force $bundleDir }
    New-Item -ItemType Directory -Force -Path $bundleDir | Out-Null
    foreach ($p in $packages) { Copy-Item $p $bundleDir }
    Run $makeappx @('bundle', '/d', $bundleDir, '/p', $target, '/bv', $msixVersion, '/o')
}

$storePlaceholder = $identities.store.name -like 'REPLACE-*' -and -not $AllowPlaceholderIdentity
if ($want.Store -and $storePlaceholder -and $Edition -eq 'All') {
    Step 'MSIX for the Microsoft Store: skipped'
    Write-Host 'packaging\msix\identity.json still has the placeholder Store identity. Copy Package/Identity/Name and Publisher from'
    Write-Host 'Partner Center > Product identity, then run again (or -AllowPlaceholderIdentity for a test package).'
} elseif ($want.Store -and $useMsixPack) {
    Step 'MSIX for the Microsoft Store (one per architecture, unsigned: Partner Center signs it)'
    foreach ($arch in $Architectures) { Copy-Item (New-Msix 'store' $arch) (Join-Path $dist "ARK-Cleanup-$version-$arch-store.msix") -Force }
} elseif ($want.Store) {
    Step 'MSIX for the Microsoft Store'
    $pkgs = foreach ($arch in $Architectures) { New-Msix 'store' $arch }
    $bundle = Join-Path $out "msix\store\ARK-Cleanup-$version-store.msixbundle"
    New-Bundle 'store' $pkgs $bundle
    # An .msixupload is a zip holding the bundle; Partner Center accepts it (and plain .msixbundle) and signs it.
    $upload = Join-Path $dist "ARK-Cleanup-$version-store.msixupload"
    if (Test-Path $upload) { Remove-Item $upload }
    $zip = [System.IO.Path]::ChangeExtension($upload, '.zip')
    Compress-Archive -Path $bundle -DestinationPath $zip -Force
    Move-Item $zip $upload -Force
}

if ($want.Enterprise) {
    Step 'MSIX for organisations (sideload, Intune)'
    $pkgs = foreach ($arch in $Architectures) { New-Msix 'enterprise' $arch }
    if ($useMsixPack) {
        $signed = foreach ($arch in $Architectures) {
            $target = Join-Path $dist "ARK-Cleanup-$version-$arch.msix"
            Copy-Item (Join-Path $out "msix\enterprise\ARK-Cleanup-$version-$arch.msix") $target -Force
            $target
        }
        Sign $signed
    } else {
        $bundle = Join-Path $dist "ARK-Cleanup-$version.msixbundle"
        New-Bundle 'enterprise' $pkgs $bundle
        Sign @($bundle)
    }
    if (-not $signing) { Write-Warning 'Enterprise MSIX is unsigned: Windows installs only signed MSIX. Pass -CertificateThumbprint or -PfxPath.' }
    if ($AppInstallerUri) {
        $id = $identities.enterprise
        (Get-Content (Join-Path $root 'packaging\msix\ArkCleanup.appinstaller') -Raw).
            Replace('$URI$', $AppInstallerUri.TrimEnd('/')).Replace('$VERSION$', $msixVersion).Replace('$IDENTITY_NAME$', $id.name).Replace('$PUBLISHER$', $id.publisher) |
            Set-Content -Path (Join-Path $dist 'ArkCleanup.appinstaller') -Encoding UTF8
    }
}

# ---------------------------------------------------------------- 6. winget, checksums
if ($want.Installer) {
    Step 'winget manifests'
    $wg = Join-Path $dist "winget\ImmanuelR.ArkCleanup\$version"
    New-Item -ItemType Directory -Force -Path $wg | Out-Null
    $base = [string]::Format($ReleaseBaseUrl, $version)
    $installers = foreach ($arch in $Architectures) {
        $msiPath = Join-Path $dist "ARK-Cleanup-$version-$arch.msi"
        $sha = (Get-FileHash $msiPath -Algorithm SHA256).Hash
@"
  - Architecture: $arch
    InstallerType: wix
    Scope: machine
    InstallerUrl: $base/ARK-Cleanup-$version-$arch.msi
    InstallerSha256: $sha
"@
    }
    Set-Content -Encoding UTF8 -Path (Join-Path $wg 'ImmanuelR.ArkCleanup.yaml') -Value @"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.version.1.9.0.schema.json
PackageIdentifier: ImmanuelR.ArkCleanup
PackageVersion: $version
DefaultLocale: en-US
ManifestType: version
ManifestVersion: 1.9.0
"@
    Set-Content -Encoding UTF8 -Path (Join-Path $wg 'ImmanuelR.ArkCleanup.installer.yaml') -Value (@"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.installer.1.9.0.schema.json
PackageIdentifier: ImmanuelR.ArkCleanup
PackageVersion: $version
MinimumOSVersion: 10.0.19041.0
InstallModes:
  - interactive
  - silent
UpgradeBehavior: install
Commands:
  - ark-cleanup-cli
Installers:
"@ + "`n" + ($installers -join "`n") + @"

ManifestType: installer
ManifestVersion: 1.9.0
"@)
    Set-Content -Encoding UTF8 -Path (Join-Path $wg 'ImmanuelR.ArkCleanup.locale.en-US.yaml') -Value @"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.defaultLocale.1.9.0.schema.json
PackageIdentifier: ImmanuelR.ArkCleanup
PackageVersion: $version
PackageLocale: en-US
Publisher: Immanuel R
PublisherUrl: https://immanuel.co
PackageName: ARK Cleanup & Backup
License: Proprietary
ShortDescription: Finds what fills your PC, explains why each item can go, and removes what you pick.
Description: ARK Cleanup & Backup scans a Windows PC for caches, temporary files, developer leftovers, old installers, duplicates and Windows' own leftovers, ranks them in three plain-language cards, and removes only what you choose, or moves it to your own drive at home. It needs no internet, logs every removal, and can be managed with Group Policy and Intune.
Tags:
  - cleanup
  - disk-space
  - storage
  - cache
ManifestType: defaultLocale
ManifestVersion: 1.9.0
"@
}

Step 'Checksums'
$sums = Get-ChildItem $dist -File | Where-Object { $_.Name -ne 'SHA256SUMS.txt' } | ForEach-Object { "{0}  {1}" -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name }
Set-Content -Path (Join-Path $dist 'SHA256SUMS.txt') -Value $sums -Encoding ASCII
Get-ChildItem $dist -File | Format-Table Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } } -AutoSize | Out-Host
Write-Host "Done: $dist" -ForegroundColor Green
