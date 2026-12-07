<#
.SYNOPSIS
  Builds the ARK Cleanup apps on Windows and collects the files people download in dist\ (what index.html links to).
  The Windows counterpart of build.sh: same targets, same dist\ layout, same manifest.

.DESCRIPTION
  ./build.ps1                          windows, android, web (macos is skipped: the Mac app can only be built on a Mac)
  ./build.ps1 windows web              only those
  ./build.ps1 -TestSign windows        sign the Windows files with a throwaway self-signed certificate (subject from
                                       win-cleanup/packaging/msix/identity.json), shipped as a .cer; the key is deleted after
  ./build.ps1 -Collect                 build nothing: take what each app's own dist\ already holds, rewrite the manifest
  ./build.ps1 -SkipTests ...           skip the test suites that run before the Windows and web builds

  dist\
    windows\   ARK-Cleanup-<v>-x64.msi / -arm64.msi, -portable.zip per arch, organisation .msix per arch (+ test .cer)
    macos\     whatever mac-cleanup\dist\macos already holds (built on a Mac), with -Collect or macos named
    android\   ark-cleanup-<v>.apk, ark-cleanup-<v>-without-all-files.apk, ark-cleanup-web-app-<v>.zip
    SHA256SUMS.txt   downloads.js (read by index.html)   README.txt

  Like build.sh, this only runs each app's own build script and hard-links the results (a copy across volumes).
  The manifest step runs the Python embedded in build.sh, so both scripts write exactly the same files.

  Needs, per target:
    windows  .NET 10 SDK, Windows SDK (makeappx, makepri, signtool)   see win-cleanup/packaging/build.ps1
             signing: -CertificateThumbprint, or -PfxPath with $env:ARK_CLEANUP_PFX_PASSWORD
    android  bash (Git for Windows), Android SDK 36 + JDK 17, signing set up (android-app/RELEASE.md)
    web      node 20+
    always   python 3 (the manifest)
#>
[CmdletBinding(PositionalBinding = $false)]
param(
    [Parameter(Position = 0, ValueFromRemainingArguments = $true)]
    [ValidateSet('windows', 'macos', 'android', 'web')]
    [string[]]$Targets,
    [switch]$Collect,
    [switch]$TestSign,
    [switch]$SkipTests,
    [string]$CertificateThumbprint,
    [string]$PfxPath
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3.0
$Root = $PSScriptRoot
$Dist = Join-Path $Root 'dist'
if (-not $Targets) { $Targets = @('windows', 'android', 'web') }

function Step($text) { Write-Host "`n== $text" -ForegroundColor Cyan }
function Invoke-Checked($exe, [string[]]$arguments) {
    & $exe @arguments
    if ($LASTEXITCODE -ne 0) { throw "$exe failed with exit code $LASTEXITCODE" }
}
function Add-Download($file, $folder) {   # a hard link, or a copy across volumes
    $dest = Join-Path $folder (Split-Path -Leaf $file)
    if (Test-Path $dest) { Remove-Item $dest -Force }
    try { New-Item -ItemType HardLink -Path $dest -Target $file -ErrorAction Stop | Out-Null }
    catch { Copy-Item $file $dest }
}
function Reset-Folder($path) {
    if (Test-Path $path) { Remove-Item $path -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $path | Out-Null
}
function Find-Python {
    foreach ($name in 'python3', 'python', 'py') {
        $cmd = Get-Command $name -ErrorAction SilentlyContinue
        if ($cmd) {
            & $cmd.Source -c 'import sys; sys.exit(0 if sys.version_info >= (3, 8) else 1)' 2>$null
            if ($LASTEXITCODE -eq 0) { return $cmd.Source }
        }
    }
    throw 'Python 3 is needed for the manifest (winget install Python.Python.3.12).'
}

# ------------------------------------------------------------------------------------------------------------- Windows
function New-TestCertificate {   # returns the certificate; the caller removes it from the store when the build ends
    $identity = Get-Content (Join-Path $Root 'win-cleanup\packaging\msix\identity.json') -Raw | ConvertFrom-Json
    $publisher = $identity.enterprise.publisher
    $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $publisher -KeyAlgorithm RSA -KeyLength 3072 `
        -HashAlgorithm SHA256 -NotAfter (Get-Date).AddDays(30) -CertStoreLocation 'Cert:\CurrentUser\My' `
        -TextExtension @('2.5.29.19={critical}{text}ca=0')
    Write-Host "Signing with a throwaway TEST certificate: $publisher (its key is deleted when this build ends)"
    return $cert
}

function Build-Windows {
    $app = Join-Path $Root 'win-cleanup'
    [xml]$props = Get-Content (Join-Path $app 'Directory.Build.props')
    $v = $props.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
    $src = Join-Path $app "dist\$v"
    $testCert = $null
    if (-not $Collect) {
        Step "Windows ${v}: win-cleanup\packaging\build.ps1"
        $buildArgs = @{}
        if ($SkipTests) { $buildArgs.SkipTests = $true }
        if ($PfxPath) { $buildArgs.PfxPath = $PfxPath }
        elseif ($CertificateThumbprint) { $buildArgs.CertificateThumbprint = $CertificateThumbprint }
        elseif ($TestSign) {
            $testCert = New-TestCertificate
            $buildArgs.CertificateThumbprint = $testCert.Thumbprint
        }
        try {
            & (Join-Path $app 'packaging\build.ps1') @buildArgs
            if ($testCert) {
                New-Item -ItemType Directory -Force -Path $src | Out-Null
                Export-Certificate -Cert $testCert -FilePath (Join-Path $src 'ARK-Cleanup-TEST-signing-certificate.cer') | Out-Null
            }
        }
        finally {
            if ($testCert) { Remove-Item "Cert:\CurrentUser\My\$($testCert.Thumbprint)" -DeleteKey -Force }
        }
    }
    if (-not (Test-Path $src)) { throw "win-cleanup\dist\$v does not exist: build it first (./build.ps1 windows)" }
    $out = Join-Path $Dist 'windows'
    Reset-Folder $out
    $files = @(Get-ChildItem $src -File | Where-Object {
        $_.Name -match "^ARK-Cleanup-$([regex]::Escape($v))-(x64|arm64)(\.msi|-portable\.zip|\.msix)$" -or
        $_.Name -eq 'ARK-Cleanup-TEST-signing-certificate.cer' })
    # packaging\build.ps1 bundles the organisation MSIX; the per-architecture packages it bundles are what dist\ offers
    $msixDir = Join-Path $app 'out\msix\enterprise'
    if (Test-Path $msixDir) { $files += @(Get-ChildItem $msixDir -File -Filter "ARK-Cleanup-$v-*.msix") }
    foreach ($f in $files) { Add-Download $f.FullName $out }
}

# --------------------------------------------------------------------------------------------------------------- macOS
function Build-Macos {   # cannot build here; collects a build copied over from a Mac
    $app = Join-Path $Root 'mac-cleanup'
    $v = (Select-String -Path (Join-Path $app 'ark_cleanup\__init__.py') -Pattern '^__version__ = "(.*)"').Matches[0].Groups[1].Value
    if (-not $Collect) { Write-Host 'The Mac app can only be built on macOS: collecting what mac-cleanup\dist\macos holds.' -ForegroundColor Yellow }
    $out = Join-Path $Dist 'macos'
    Reset-Folder $out
    $files = @(Get-ChildItem (Join-Path $app 'dist\macos') -File -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -like "ARK-Cleanup-$v-*.dmg" -or $_.Name -like "ARK-Cleanup-$v-*.zip" })
    foreach ($f in $files) { Add-Download $f.FullName $out }
    if (-not ($files | Where-Object Extension -eq '.dmg')) { throw "mac-cleanup\dist\macos has no ARK-Cleanup-$v disk image: build it on a Mac (./build.sh macos)" }
}

# ------------------------------------------------------------------------------------------------- Android (native app)
function Build-Android {
    $app = Join-Path $Root 'android-cleanup\android-app'
    $gradle = Get-Content (Join-Path $app 'app\build.gradle.kts') -Raw
    $v = [regex]::Match($gradle, 'versionName = "(.*?)"').Groups[1].Value
    $code = if ($env:ARK_CLEANUP_VERSION_CODE) { $env:ARK_CLEANUP_VERSION_CODE.Trim() } else { [regex]::Match($gradle, 'versionCode = (\d+)').Groups[1].Value }
    if (-not $Collect) {
        $bash = Get-Command bash -ErrorAction SilentlyContinue
        if (-not $bash) { throw 'The Android release script needs bash: install Git for Windows (winget install Git.Git).' }
        Push-Location $app
        try {
            Step "Android $v ($code): android-cleanup\android-app\tools\release.sh"
            Invoke-Checked $bash.Source @('tools/release.sh')
            Step "Android $v ($code) without All files access: tools/release.sh --without-all-files"
            Invoke-Checked $bash.Source @('tools/release.sh', '--without-all-files')
        }
        finally { Pop-Location }
    }
    $out = Join-Path $Dist 'android'
    New-Item -ItemType Directory -Force -Path $out | Out-Null
    Get-ChildItem $out -File -Filter 'ark-cleanup-*.apk' | Where-Object Name -match '^ark-cleanup-\d' | Remove-Item -Force
    foreach ($f in @("dist\$v-$code\ark-cleanup-$v.apk", "dist\$v-$code-without-all-files\ark-cleanup-$v-without-all-files.apk")) {
        $p = Join-Path $app $f
        if (Test-Path $p) { Add-Download $p $out }
    }
    if (-not (Test-Path (Join-Path $out "ark-cleanup-$v.apk"))) { throw "android-app\dist\$v-$code has no APK: build it first (./build.ps1 android)" }
}

# ------------------------------------------------------------------------------------------------- Android (the web app)
function Build-Web {
    $app = Join-Path $Root 'android-cleanup\pwa-app'
    $v = (Select-String -Path (Join-Path $app 'app\js\version.js') -Pattern 'VERSION = "(.*?)"').Matches[0].Groups[1].Value
    if (-not $Collect -and -not $SkipTests) {
        Step "Web app ${v}: tests"
        Push-Location $app
        try {
            $tests = @(Get-ChildItem 'tests' -Filter '*.test.mjs' | ForEach-Object { "tests/$($_.Name)" })
            Invoke-Checked 'node' (@('--test') + $tests)
        }
        finally { Pop-Location }
    }
    Step "Web app ${v}: android-cleanup\pwa-app\app -> ark-cleanup-web-app-$v.zip"
    $out = Join-Path $Dist 'android'
    New-Item -ItemType Directory -Force -Path $out | Out-Null
    Get-ChildItem $out -File -Filter 'ark-cleanup-web-app-*.zip' | Remove-Item -Force
    # System.IO.Compression, not Compress-Archive: entries must use '/' (Windows PowerShell 5.1 writes '\', which breaks hosts)
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $base = (Resolve-Path (Join-Path $app 'app')).Path.TrimEnd('\') + '\'
    $zip = [System.IO.Compression.ZipFile]::Open((Join-Path $out "ark-cleanup-web-app-$v.zip"), 'Create')
    try {
        Get-ChildItem $base -Recurse -File | Where-Object { $_.Name -ne '.DS_Store' -and $_.Name -ne 'Thumbs.db' } |
            Sort-Object FullName | ForEach-Object {
                $entry = $_.FullName.Substring($base.Length).Replace('\', '/')
                [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $_.FullName, $entry, 'Optimal') | Out-Null
            }
    }
    finally { $zip.Dispose() }
}

# ------------------------------------------------------------------------------------------------------------- the run
New-Item -ItemType Directory -Force -Path $Dist | Out-Null
$ok = @(); $failed = @()
foreach ($t in 'windows', 'macos', 'android', 'web') {
    if ($Targets -notcontains $t) { continue }
    try {
        switch ($t) { 'windows' { Build-Windows } 'macos' { Build-Macos } 'android' { Build-Android } 'web' { Build-Web } }
        $ok += $t
    }
    catch {
        $failed += $t
        Write-Host "!! $t failed: $($_.Exception.Message); going on with the others" -ForegroundColor Red
    }
    finally { Set-Location $Root }
}

Step 'Manifest: dist\SHA256SUMS.txt, dist\downloads.js, dist\README.txt'
# The manifest code lives once, in build.sh (between <<'PY' and PY); run that same code here.
$sh = Get-Content (Join-Path $Root 'build.sh')
$start = [array]::FindIndex($sh, [Predicate[string]] { param($l) $l -match "<<'PY'\s*$" })
$end = [array]::FindIndex($sh, [Predicate[string]] { param($l) $l -eq 'PY' })
if ($start -lt 0 -or $end -le $start) { throw "build.sh: the manifest block (<<'PY' ... PY) was not found" }
$script = Join-Path ([System.IO.Path]::GetTempPath()) "ark-cleanup-manifest-$PID.py"
Set-Content -Path $script -Value $sh[($start + 1)..($end - 1)] -Encoding UTF8
try { Invoke-Checked (Find-Python) @('-I', $script, $Root) }
finally { Remove-Item $script -ErrorAction SilentlyContinue }

Write-Host ''
if ($ok) { Write-Host "Built: $($ok -join ' ')" }
if ($failed) { Write-Host "FAILED: $($failed -join ' ')" -ForegroundColor Red; exit 1 }
Write-Host 'Open index.html: every download is linked from it.'
