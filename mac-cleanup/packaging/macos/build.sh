#!/usr/bin/env bash
# Build ARK Cleanup.app, a .dmg and a .zip for macOS from a clean checkout. The only tool it needs
# installed is uv (brew install uv): the Python that goes inside the bundle, PyInstaller and Pillow
# are fetched into build/macos/venv for the build. codesign, hdiutil, iconutil and ditto are part
# of macOS.
#
#   packaging/macos/build.sh                      # -> dist/macos/ARK Cleanup.app, ARK-Cleanup-<ver>-<arch>.dmg, .zip
#   CODESIGN_IDENTITY="Developer ID Application: Name (TEAMID)" packaging/macos/build.sh
#                                                 # signed with the hardened runtime, ready for notarytool
#   ARK_CLEANUP_PYTHON=3.13 packaging/macos/build.sh  # a different Python inside the bundle (default 3.12)
#
# The app is built for the CPU of the Mac running this script (arm64 on Apple silicon). Without
# CODESIGN_IDENTITY the bundle gets an ad-hoc signature: it runs on this Mac as is; on another Mac
# Gatekeeper asks for a right-click > Open the first time (README, "The macOS app").
set -euo pipefail

ROOT=$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)
PY=${ARK_CLEANUP_PYTHON:-3.12}
BUILD=$ROOT/build/macos
DIST=$ROOT/dist/macos
VENV=$BUILD/venv
cd "$ROOT"

[ "$(uname -s)" = Darwin ] || { echo "build.sh: this builds a macOS app and has to run on macOS" >&2; exit 1; }
command -v uv >/dev/null || { echo "build.sh: uv is required (brew install uv)" >&2; exit 1; }

VERSION=$(sed -n 's/^__version__ = "\(.*\)"/\1/p' ark_cleanup/__init__.py)
ARCH=$(uname -m)
[ -n "$VERSION" ] || { echo "build.sh: could not read __version__ from ark_cleanup/__init__.py" >&2; exit 1; }

echo "==> Python $PY, PyInstaller and Pillow into build/macos/venv"
mkdir -p "$BUILD" "$DIST"
uv venv --quiet --clear --python "$PY" "$VENV"
uv pip install --quiet --python "$VENV/bin/python" -r requirements.txt "pyinstaller>=6.10,<7" "pillow>=10"

echo "==> Icon"
"$VENV/bin/python" packaging/macos/make_icon.py "$BUILD/AppIcon.icns"

echo "==> ARK Cleanup.app $VERSION ($ARCH)"
rm -rf "$DIST/ARK Cleanup.app" "$DIST/ARKCleanup"
ARK_CLEANUP_ICON="$BUILD/AppIcon.icns" "$VENV/bin/pyinstaller" --noconfirm --clean --log-level WARN \
  --distpath "$DIST" --workpath "$BUILD/pyinstaller" packaging/macos/ark_cleanup.spec
rm -rf "$DIST/ARKCleanup"   # PyInstaller's plain folder build; the .app carries its own copy

if [ -n "${CODESIGN_IDENTITY:-}" ]; then
  echo "==> Signing with: $CODESIGN_IDENTITY (hardened runtime, timestamp)"
  codesign --force --deep --options runtime --timestamp \
    --entitlements packaging/macos/entitlements.plist --sign "$CODESIGN_IDENTITY" "$DIST/ARK Cleanup.app"
else
  echo "==> Ad-hoc signature (for this Mac; set CODESIGN_IDENTITY to sign for distribution)"
  codesign --force --deep --sign - "$DIST/ARK Cleanup.app"
fi
codesign --verify --deep --strict "$DIST/ARK Cleanup.app"

echo "==> Smoke test"
"$DIST/ARK Cleanup.app/Contents/MacOS/ARKCleanup" --version

echo "==> Disk image and zip"
STAGE=$BUILD/dmg
rm -rf "$STAGE" && mkdir -p "$STAGE"
cp -R "$DIST/ARK Cleanup.app" "$STAGE/"
ln -s /Applications "$STAGE/Applications"
DMG=$DIST/ARK-Cleanup-$VERSION-$ARCH.dmg
ZIP=$DIST/ARK-Cleanup-$VERSION-$ARCH.zip
rm -f "$DMG" "$ZIP"
hdiutil create -quiet -volname "ARK Cleanup $VERSION" -srcfolder "$STAGE" -fs HFS+ -format UDZO -ov "$DMG"
ditto -c -k --keepParent "$DIST/ARK Cleanup.app" "$ZIP"

echo
echo "Built in dist/macos:"
du -sh "$DIST/ARK Cleanup.app" "$DMG" "$ZIP" | sed 's|'"$ROOT"'/||'
echo
echo "Try it:      open \"$DIST/ARK Cleanup.app\"      (the screen opens in your browser; Quit is top right)"
echo "Install it:  open \"$DMG\" and drag ARK Cleanup to Applications"
if [ -n "${CODESIGN_IDENTITY:-}" ]; then
  echo "Notarize:    xcrun notarytool submit \"$DMG\" --keychain-profile <profile> --wait && xcrun stapler staple \"$DMG\""
fi
