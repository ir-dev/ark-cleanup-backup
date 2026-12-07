#!/usr/bin/env bash
# Builds every ARK Cleanup & Backup deliverable on macOS or Linux, no Windows needed, and verifies each one:
#
#   ARK-Cleanup-<v>-<arch>-portable.zip     unzip and run
#   ARK-Cleanup-<v>-<arch>.msi              per-machine MSI (msitools wixl; ARM64 template set with msibuild)
#   ARK-Cleanup-<v>-<arch>.msix             organisation MSIX (allowElevation), signed when a certificate is given
#   ARK-Cleanup-<v>-<arch>-store.msix       Microsoft Store MSIX (unsigned: the Store signs), only with a real Store identity
#   SHA256SUMS.txt, README.txt
#
# Needs: .NET 10 SDK, msitools + osslsigncode (brew install msitools osslsigncode), zip, python3.
# Signing (optional): ARK_CLEANUP_PFX=path/to/cert.pfx with ARK_CLEANUP_PFX_PASSWORD in the environment, or ARK_CLEANUP_CERT + ARK_CLEANUP_KEY (PEM).
#   ARK_CLEANUP_TIMESTAMP_URL (default http://timestamp.digicert.com; set it empty to sign without a timestamp, e.g. offline tests).
# Other knobs: ARK_CLEANUP_ARCHS="x64 arm64", ARK_CLEANUP_EDITIONS="portable installer enterprise store", ARK_CLEANUP_SKIP_TESTS=1,
#   ARK_CLEANUP_ALLOW_PLACEHOLDER=1 (build the Store package with placeholder identity, for testing only).
#
# The Windows route (packaging/build.ps1: WiX 5, makeappx, signtool) gives the same deliverables plus an .msixbundle;
# differences are in RELEASE.md ("Building on macOS").
set -euo pipefail

root="$(cd "$(dirname "$0")/../.." && pwd)"
cd "$root"
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props | head -1)
archs=${ARK_CLEANUP_ARCHS:-"x64 arm64"}
editions=${ARK_CLEANUP_EDITIONS:-"portable installer enterprise store"}
dist="$root/dist/$version"
out="$root/out/mac"
timestamp=${ARK_CLEANUP_TIMESTAMP_URL-http://timestamp.digicert.com}

step() { printf '\n== %s\n' "$*"; }
want() { case " $editions " in *" $1 "*) return 0 ;; *) return 1 ;; esac; }
need() { command -v "$1" >/dev/null 2>&1 || { echo "missing tool: $1 ($2)" >&2; exit 1; }; }

need dotnet "install the .NET 10 SDK"
need zip "zip"
need python3 "python3"
if want installer; then need wixl "brew install msitools"; need wixl-heat "brew install msitools"; need msibuild "brew install msitools"; need msiinfo "brew install msitools"; fi
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "Version '$version' in Directory.Build.props must be Major.Minor.Patch" >&2; exit 1; }

# ---------------------------------------------------------------- signing setup (password never on a command line)
sign_args=()
passfile=""
cleanup() { [[ -n "$passfile" ]] && rm -f "$passfile"; return 0; }
trap cleanup EXIT
if [[ -n "${ARK_CLEANUP_PFX:-}" ]]; then
  need osslsigncode "brew install osslsigncode"
  [[ -n "${ARK_CLEANUP_PFX_PASSWORD:-}" ]] || { echo "Set ARK_CLEANUP_PFX_PASSWORD for ARK_CLEANUP_PFX." >&2; exit 1; }
  passfile=$(mktemp); chmod 600 "$passfile"; printf '%s' "$ARK_CLEANUP_PFX_PASSWORD" > "$passfile"
  sign_args=(-pkcs12 "$ARK_CLEANUP_PFX" -readpass "$passfile")
elif [[ -n "${ARK_CLEANUP_CERT:-}" && -n "${ARK_CLEANUP_KEY:-}" ]]; then
  need osslsigncode "brew install osslsigncode"
  sign_args=(-certs "$ARK_CLEANUP_CERT" -key "$ARK_CLEANUP_KEY")
fi
signing=$([[ ${#sign_args[@]} -gt 0 ]] && echo yes || echo no)
ts_args=()
[[ -n "$timestamp" ]] && ts_args=(-ts "$timestamp")

sign_file() {   # sign_file FILE [description]
  [[ "$signing" == yes ]] || return 0
  local f="$1" tmp="$1.signing"
  osslsigncode sign "${sign_args[@]}" ${ts_args[@]+"${ts_args[@]}"} -h sha256 -n "ARK Cleanup & Backup" -i "https://immanuel.co" -in "$f" -out "$tmp" >/dev/null
  mv -f "$tmp" "$f"
}

echo "ARK Cleanup & Backup $version  (archs: $archs; editions: $editions; signing: $signing)"
rm -rf "$out" "$dist"
mkdir -p "$out" "$dist"

# ---------------------------------------------------------------- tests
if [[ "${ARK_CLEANUP_SKIP_TESTS:-}" != 1 ]]; then
  step "Tests"
  dotnet test --project tests/ArkCleanup.Core.Tests/ArkCleanup.Core.Tests.csproj -c Release
  dotnet test --project tests/ArkCleanup.App.Tests/ArkCleanup.App.Tests.csproj -c Release
fi

step "msixpack"
dotnet build tools/MsixPack/MsixPack.csproj -c Release -v q -nologo >/dev/null
msixpack() { dotnet "$root/tools/MsixPack/bin/Release/net10.0/msixpack.dll" "$@"; }

# ---------------------------------------------------------------- publish (+ sign the binaries first)
for arch in $archs; do
  step "Publish win-$arch"
  pub="$out/publish/$arch"
  for proj in src/ArkCleanup.App/ArkCleanup.App.csproj src/ArkCleanup.Cli/ArkCleanup.Cli.csproj; do
    dotnet publish "$proj" -c Release -r "win-$arch" --self-contained true -o "$pub" -p:DebugType=embedded -p:SatelliteResourceLanguages=en -v q -nologo >/dev/null
  done
  for f in ArkCleanup.exe ark-cleanup-cli.exe; do [[ -f "$pub/$f" ]] || { echo "$f missing from $pub" >&2; exit 1; }; done
  for f in ArkCleanup.exe ark-cleanup-cli.exe ArkCleanup.dll ark-cleanup-cli.dll ArkCleanup.Core.dll ArkCleanup.Windows.dll; do sign_file "$pub/$f"; done
  echo "$(find "$pub" -type f | wc -l | tr -d ' ') files, $(du -sh "$pub" | cut -f1)"
done

# ---------------------------------------------------------------- portable
if want portable; then
  for arch in $archs; do
    step "Portable zip ($arch)"
    zipfile="$dist/ARK-Cleanup-$version-$arch-portable.zip"
    (cd "$out/publish/$arch" && zip -qr -X "$zipfile" .)
    unzip -tq "$zipfile"
  done
fi

# ---------------------------------------------------------------- MSI
if want installer; then
  for arch in $archs; do
    step "MSI ($arch)"
    pub="$out/publish/$arch"
    msi="$dist/ARK-Cleanup-$version-$arch.msi"
    find "$pub" -type f | LC_ALL=C sort | wixl-heat --prefix "$pub/" --var var.SourceDir --directory-ref INSTALLFOLDER --component-group CG.Files --win64 > "$out/files-$arch.wxs"
    # wixl only targets x86/x64; an ARM64 MSI is the same tables with the ARM64 template (64-bit components, ProgramFiles64Folder).
    wixl -a x64 -D ProductVersion="$version" -D Win64=yes -D SourceDir="$pub" -D BrandDir="$root/packaging/brand" -o "$msi" packaging/mac/ArkCleanup.wixl.wxs "$out/files-$arch.wxs"
    if [[ "$arch" == arm64 ]]; then
      msibuild "$msi" -s "ARK Cleanup & Backup" "Immanuel R" "Arm64;1033" "{$(python3 -c 'import uuid; print(str(uuid.uuid4()).upper())')}"
    fi
    # Verify: template, files, and every installed byte against the publish output.
    template=$(msiinfo suminfo "$msi" | sed -n 's/^Template: //p')
    expected=$([[ "$arch" == arm64 ]] && echo "Arm64;1033" || echo "x64;1033")
    [[ "$template" == "$expected" ]] || { echo "MSI template is '$template', expected '$expected'" >&2; exit 1; }
    rm -rf "$out/msi-check-$arch"; mkdir -p "$out/msi-check-$arch"
    msiextract -C "$out/msi-check-$arch" "$msi" >/dev/null
    (cd "$pub" && find . -type f -exec shasum -a 256 {} + | LC_ALL=C sort -k2) > "$out/a.sha"
    (cd "$out/msi-check-$arch/ARK Cleanup" && find . -type f -exec shasum -a 256 {} + | LC_ALL=C sort -k2) > "$out/b.sha"
    cmp -s "$out/a.sha" "$out/b.sha" || { echo "MSI payload differs from the publish output" >&2; diff "$out/a.sha" "$out/b.sha" | head; exit 1; }
    echo "MSI: template $template, $(wc -l < "$out/a.sha" | tr -d ' ') files installed to Program Files\\ARK Cleanup, identical to the build"
    sign_file "$msi"
  done
fi

# ---------------------------------------------------------------- MSIX
make_msix() {   # make_msix FLAVOUR ARCH OUTPUT
  local flavour="$1" arch="$2" output="$3" layout="$out/msix/$1/$2"
  rm -rf "$layout"; mkdir -p "$layout"
  cp -R "$out/publish/$arch/." "$layout/"
  cp -R packaging/msix/Assets "$layout/Assets"
  python3 - "$flavour" "$arch" "$version" "$layout" <<'PY'
import json, sys
flavour, arch, version, layout = sys.argv[1:5]
ident = json.load(open('packaging/msix/identity.json'))[flavour]
extra = '\n    <rescap:Capability Name="allowElevation" />' if flavour == 'enterprise' else ''
s = open('packaging/msix/AppxManifest.xml', encoding='utf-8').read()
for k, v in {'$IDENTITY_NAME$': ident['name'], '$PUBLISHER$': ident['publisher'], '$PUBLISHER_DISPLAY$': ident['publisherDisplayName'],
             '$VERSION$': version + '.0', '$ARCH$': arch, '$EXTRA_CAPABILITIES$': extra}.items():
    s = s.replace(k, v)
open(layout + '/AppxManifest.xml', 'w', encoding='utf-8').write(s)
PY
  msixpack "$layout" "$output"
}

if want enterprise; then
  for arch in $archs; do
    step "Organisation MSIX ($arch)"
    pkg="$dist/ARK-Cleanup-$version-$arch.msix"
    make_msix enterprise "$arch" "$pkg"
    sign_file "$pkg"
    msixpack --check "$pkg"
  done
fi

if want store; then
  store_name=$(python3 -c "import json; print(json.load(open('packaging/msix/identity.json'))['store']['name'])")
  if [[ "$store_name" == REPLACE-* && "${ARK_CLEANUP_ALLOW_PLACEHOLDER:-}" != 1 ]]; then
    step "Store MSIX: skipped"
    echo "packaging/msix/identity.json still has the placeholder Store identity. Copy Package/Identity/Name and Publisher from"
    echo "Partner Center > Product identity, then run again (or ARK_CLEANUP_ALLOW_PLACEHOLDER=1 for a test package)."
  else
    for arch in $archs; do
      step "Store MSIX ($arch)"
      suffix=$([[ "$store_name" == REPLACE-* ]] && echo "-store-PLACEHOLDER-IDENTITY" || echo "-store")
      pkg="$dist/ARK-Cleanup-$version-$arch$suffix.msix"
      make_msix store "$arch" "$pkg"          # unsigned: Partner Center signs Store packages
      msixpack --check "$pkg"
    done
  fi
fi

# ---------------------------------------------------------------- verify signatures, checksums, notes
if [[ "$signing" == yes ]]; then
  step "Signatures"
  ca_args=()
  [[ -n "${ARK_CLEANUP_CA:-}" ]] && ca_args=(-CAfile "$ARK_CLEANUP_CA")
  for f in "$dist"/*.msi "$dist"/ARK-Cleanup-"$version"-x64.msix "$dist"/ARK-Cleanup-"$version"-arm64.msix "$out"/publish/*/ArkCleanup.exe; do
    [[ -f "$f" ]] || continue
    if osslsigncode verify ${ca_args[@]+"${ca_args[@]}"} -in "$f" >/dev/null 2>&1; then echo "ok    ${f#$root/}"; else echo "FAIL  ${f#$root/}" >&2; exit 1; fi
  done
fi

# A self-signed test certificate (ARK_CLEANUP_CA) is shipped as .cer so testers can trust it before sideloading.
if [[ "$signing" == yes && -n "${ARK_CLEANUP_CA:-}" ]] && command -v openssl >/dev/null; then
  openssl x509 -in "$ARK_CLEANUP_CA" -outform der -out "$dist/ARK-Cleanup-TEST-signing-certificate.cer"
fi

step "Checksums"
(cd "$dist" && shasum -a 256 -- * > SHA256SUMS.txt)
cat > "$dist/README.txt" <<EOF
ARK Cleanup & Backup $version for Windows — built on $(uname -s) by packaging/mac/build.sh on $(date -u +%Y-%m-%d).
Signed: $signing$([[ "$signing" == yes ]] && echo " (subject: ${ARK_CLEANUP_SIGNER:-see the certificate})")

ARK-Cleanup-$version-<arch>-portable.zip   unzip anywhere, run ArkCleanup.exe (ark-cleanup-cli.exe for scripts)
ARK-Cleanup-$version-<arch>.msi            msiexec /i ARK-Cleanup-$version-x64.msi /qn   (per-machine, C:\\Program Files\\ARK Cleanup)
ARK-Cleanup-$version-<arch>.msix           organisation MSIX: Intune line-of-business app or Add-AppxPackage (must be signed with a certificate the PCs trust)
ARK-Cleanup-$version-<arch>-store.msix     Microsoft Store upload (Partner Center signs it)

See ENTERPRISE.md and RELEASE.md in the source.
EOF
ls -l "$dist" | awk 'NR>1 {printf "%8.1f MB  %s\n", $5/1048576, $9}'
echo "Done: $dist"
