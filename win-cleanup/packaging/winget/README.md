# winget manifests

`packaging/build.ps1` writes the three manifest files for each release into
`dist/<version>/winget/ImmanuelR.ArkCleanup/<version>/`, with the MSI's SHA-256 filled in. They point at the MSI
download URL given with `-ReleaseBaseUrl` (for example a GitHub release).

To publish: fork `microsoft/winget-pkgs`, copy the folder to `manifests/i/ImmanuelR/ArkCleanup/<version>/`, run
`winget validate --manifest <folder>` and `winget install --manifest <folder>`, then open a pull request.
The Microsoft Store edition is already installable as `winget install "ARK Cleanup: PC clean-up" -s msstore` once it is
live; this manifest is for the MSI.
