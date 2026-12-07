# Releasing ARK Cleanup & Backup (Windows)

All deliverables come from one script on a Windows machine (or the GitHub workflow). Nothing here is done
automatically on your behalf: certificates, Partner Center and uploads are yours.

## Two ways to build

| | Windows (`packaging/build.ps1`) | macOS or Linux (`packaging/mac/build.sh`) |
|---|---|---|
| Needs | .NET 10 SDK, Windows SDK; WiX 5 from NuGet | .NET 10 SDK, `brew install msitools osslsigncode` |
| MSI | WiX 5 (`packaging/msi/Package.wxs`), optional `ADDTOPATH` feature | msitools `wixl` (`packaging/mac/ArkCleanup.wixl.wxs`, same UpgradeCode, shortcut and event-log source; no PATH feature) |
| MSIX | `makeappx` (deflated, with `resources.pri`, plus an `.msixbundle` and `.msixupload`) | `tools/MsixPack` (stored entries, one `.msix` per architecture, no `resources.pri`) |
| Signing | `signtool` (`-CertificateThumbprint` / `-PfxPath`) | `osslsigncode` (`ARK_CLEANUP_PFX` + `ARK_CLEANUP_PFX_PASSWORD`, or `ARK_CLEANUP_CERT` + `ARK_CLEANUP_KEY`) |
| Checks | the tests | the tests, then every artifact: zip integrity, MSI template + every installed byte against the build, MSIX block map re-hashed, signatures verified |

Partner Center accepts one `.msix` per architecture in a submission, so either route produces an uploadable Store package.

```text
packaging/mac/build.sh                                            # unsigned, everything (Store package only once identity.json is filled)
ARK_CLEANUP_PFX=~/keys/code.pfx ARK_CLEANUP_PFX_PASSWORD=… packaging/mac/build.sh   # signed with your certificate (timestamped by DigiCert)
ARK_CLEANUP_EDITIONS="store" packaging/mac/build.sh                   # only the Store upload
```

## Before the first release (once)

1. **A Windows build machine**: Windows 10/11 with the .NET 10 SDK and the Windows SDK
   (`winget install Microsoft.DotNet.SDK.10 Microsoft.WindowsSDK.10.0.26100`). WiX comes from NuGet during the build.
   Or push and use the `win-cleanup` workflow (`.github/workflows/win-cleanup.yml`), which builds unsigned artifacts.
2. **Reserve the name** in Partner Center (Apps and games › New product › MSIX or PWA app): `ARK Cleanup & Backup`, and
   `ARK Cleanup` as a second name for the same app (see `store/listing.md` › Product name).
   Copy Product identity into `packaging/msix/identity.json` › `store` (see `store/partner-center.md`).
3. **A code-signing certificate** for the MSI, the portable exe and the organisation MSIX (the Store signs its own package).
   Options: Azure Trusted Signing (cheapest for individuals, needs identity validation), an OV/EV certificate from a CA, or for
   internal-only use an enterprise PKI certificate. The organisation MSIX's `publisher` in `identity.json` must equal the
   certificate's subject exactly (e.g. `CN=Immanuel R, O=…, C=…`).
4. **The privacy policy** is one page for every ARK Cleanup app, `../android-cleanup/pwa-app/app/privacy.html`. It goes live with the
   Android web app at `https://ark-cleanup-android.immanuel.co/privacy.html`; the app's About section opens its `#windows` section. If it moves, change
   the address in `SettingsPageViewModel.OpenPrivacy`, `store/listing.md` and `tests/.../PackagingTests.cs` together.

## Each release

1. Raise `<Version>` in `Directory.Build.props` (the only place; Major.Minor.Patch). The MSIX gets `.0` appended.
2. Run the tests on macOS or Windows:
   ```text
   dotnet test --project tests/ArkCleanup.Core.Tests
   ARK_CLEANUP_SHOTS=$PWD/.shots dotnet test --project tests/ArkCleanup.App.Tests && cp .shots/store/*.png store/screenshots/
   ```
3. On Windows, build and sign:
   ```powershell
   ./packaging/build.ps1 -CertificateThumbprint <SHA1 of your code-signing cert>
   # or: $env:ARK_CLEANUP_PFX_PASSWORD = '…'; ./packaging/build.ps1 -PfxPath C:\keys\code.pfx
   # organisation MSIX with auto-update from a share or intranet URL:
   ./packaging/build.ps1 -CertificateThumbprint … -AppInstallerUri https://intranet.example/apps/ark-cleanup
   ```
   `dist/<version>/` then holds:
   ```text
   ARK-Cleanup-<v>-store.msixupload        → Partner Center (unsigned; the Store signs it)
   ARK-Cleanup-<v>.msixbundle              → Intune (line-of-business app) or App Installer, signed
   ArkCleanup.appinstaller                → with -AppInstallerUri
   ARK-Cleanup-<v>-x64.msi / -arm64.msi    → Intune Win32 / SCCM / GPO / winget, signed
   ARK-Cleanup-<v>-x64-portable.zip / -arm64-portable.zip
   winget/ImmanuelR.ArkCleanup/<v>/       → winget-pkgs pull request (see packaging/winget/README.md)
   SHA256SUMS.txt
   ```
4. **Try each artifact on a clean Windows PC or VM** — `packaging/Test-Install.ps1` (elevated, from `dist\<version>`) runs the
   install/use/uninstall checks for the zip, MSI and MSIX and prints PASS/FAIL; then (Windows Sandbox works for the MSI and portable zip): install, scan,
   clean "Safe to clean", run one Windows task (MSI: UAC prompt, the task runs, Application event log has a "ARK Cleanup" entry),
   uninstall. The Store package cannot be installed as built: Windows installs an unsigned package only when its `Publisher`
   ends with Microsoft's "unsigned" OID marker, and the publisher Partner Center assigns has none. Test the organisation MSIX or
   the portable zip instead (the same app; the Store edition only never elevates). To try the Store package itself, sign a
   copy with a throwaway certificate whose subject equals `identity.json` › `store` › `publisher`, trust that certificate in
   *Local Machine › Trusted People*, `Add-AppxPackage` the copy, and upload the unsigned original.
5. **Microsoft Store**: Partner Center › your app › Start a submission › Packages › upload the `.msixupload`; fill the rest
   from `store/partner-center.md` and `store/listing.md`; screenshots from `store/screenshots/`. First submissions take a few days.
6. **GitHub release** (if you publish the MSI there): tag `win-v<version>`, attach the MSIs, zips and `SHA256SUMS.txt`; the
   winget manifests point to `https://github.com/ir-dev/ark-cleanup-backup/releases/download/win-v<version>/…`
   (change with `-ReleaseBaseUrl`).

## Trying the organisation MSIX before you have a real certificate

`dist/1.0.0` was built on 2026-11-12 with a throwaway self-signed certificate (`CN=Immanuel R`, valid 30 days, private
key not kept). To sideload those packages on a test PC: import `ARK-Cleanup-TEST-signing-certificate.cer` into
*Local Machine › Trusted People* (`certutil -addstore TrustedPeople ARK-Cleanup-TEST-signing-certificate.cer`, elevated),
then `Add-AppxPackage ARK-Cleanup-1.0.0-x64.msix`. For real deployment, rebuild with your own certificate: its subject must
equal `publisher` in `identity.json` › `enterprise`.

## What a Store reviewer will look at first

* Accuracy of claims for a "cleaner": ARK Cleanup shows sizes and facts only, no "issues found", no speed promises (`store/partner-center.md`).
* The sample PC (*Try the sample PC first*) lets them see everything without touching their machine.
* `runFullTrust` justification (in `store/partner-center.md`). The Store package does not declare `allowElevation`.

## Signing notes

* Sign the executables before packaging (build.ps1 does: `ArkCleanup.exe`, `ark-cleanup-cli.exe`, `ArkCleanup.Core.dll`, `ArkCleanup.Windows.dll`),
  then the MSI and the organisation bundle. A timestamp (`-TimestampUrl`, DigiCert by default) keeps signatures valid after the certificate expires.
* SmartScreen reputation builds per certificate; an EV certificate or Trusted Signing starts with more trust.
* Never put a password in a tracked file or on the command line; build.ps1 reads `$env:ARK_CLEANUP_PFX_PASSWORD`.

## Raising tool and library versions

* `Directory.Packages.props`: Avalonia (all `Avalonia.*` move together), CommunityToolkit.Mvvm, ServiceController, xunit.v3.
  `tests/ArkCleanup.App.Tests` pins `xunit.v3` to 3.2.x because `Avalonia.Headless.XUnit` 12.1 is built against it; raise both together.
* .NET: `global.json` (SDK) and `TargetFramework` in `Directory.Build.props`. .NET 10 is LTS (supported to November 2028).
* WiX: `packaging/msi/ArkCleanup.wixproj` uses WiX **5.0.2** (MS-RL, no fee, no EULA step). WiX 6 introduced the Open Source
  Maintenance Fee for projects that generate revenue; WiX 7 also requires accepting its EULA (`-acceptEula wix7`). Moving up is a
  licensing decision, not a technical one.
* MSIX `MaxVersionTested` in `packaging/msix/AppxManifest.xml` when a new Windows release is tested.
