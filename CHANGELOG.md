# Changelog

All notable user-facing changes. Format: [Keep a Changelog](https://keepachangelog.com/);
versions follow [Semantic Versioning](https://semver.org/).

When releasing, rename `Unreleased` to the version (for example `## [0.2.0] - 2026-11-01`) and add a
new empty `Unreleased` section. The release workflow publishes the matching section above the
auto-generated list of merged pull requests.

## [0.2.7] - 2026-10-29

### Added
- The Windows setup checks the package's signer before trusting it (#104): `install-windows-msix.ps1 -Setup` refuses a package whose signature is broken, whose `tropicast.cer` is not its signer, or whose signer is not the certificate tc-dashboard publishes (`windowsCertificateThumbprint` of `GET /api/v1/downloads/station`). Offline, it refuses and explains the manual check (`-ExpectedThumbprint`). The ZIP's `README.txt` gives the thumbprint.

### Changed
- README: the GitLab pipeline badge, broken for anyone not signed in to the private project, is replaced by a static *CI on GitLab* badge linking to the pipelines.

## [0.2.6] - 2026-10-28

### Added
- Windows setup ZIP (#103): a signed release also ships `Tropicast-Station-<version>-win-x64-setup.zip` (the MSIX, its certificate, the install script, a `README.txt` and **Install Tropicast Station.cmd**). Extract it, double-click the launcher, accept the administrator prompt: it trusts the certificate and installs the app, with no PowerShell to type (`install-windows-msix.ps1 -Setup`). Run from inside the ZIP, it says to extract first. Without the Microsoft Store, the mirror serves the ZIP as the Windows download instead of the bare MSIX.
- Microsoft Store (#101): with the `STORE_*` GitHub variables (Partner Center's product identity), the Windows release also builds `Tropicast-Station-<version>-win-x64-store.msix`, unsigned (the Store signs it), and the new `store` job uploads it to the Store app with the Microsoft Store Developer CLI: release tags to the public submission, pre-release tags to an optional package flight, as a draft for review unless `STORE_COMMIT` is `1`. Without the variables or credentials, releases are unchanged. The mirror skips the Store package. Setup and first submission: docs/packaging.md, *Microsoft Store*.
- Mirror with the Microsoft Store (#102): with the `STORE_PRODUCT_ID` GitHub variable, `mirror-release.yml` writes the `win-x64` entry of `manifest.json` as the Store page (`store`, `productId`) instead of a file, and no longer mirrors the MSIX, `tropicast.cer` or the install script. The install guide covers installing from the Store. A test (`tests/scripts/mirror-release.test.sh`, GitLab job `mirror-release`) runs the mirror with and without it.

### Fixed
- A partial or malformed Microsoft Store setup (one or two of the `STORE_IDENTITY_NAME`, `STORE_PUBLISHER`, `STORE_PUBLISHER_DISPLAY_NAME` variables) no longer fails the Windows release (`v0.2.6-rc.1`): `package-windows.ps1` warns and skips only the Store package; the direct MSIX and the setup ZIP still build.

## [0.2.5] - 2026-10-28

### Added
- Settings › About links to the Tropicast website (tropicast/tc-landing#9).
- **Record** box next to Go Live (#100): also saves the broadcast to an MP3 or Opus file in the recordings folder (Music › Tropicast Station by default, configurable in Settings › General). The recording keeps the audio captured during reconnects; a recording failure never stops the broadcast. REC indicator in the Go Live bar and the tray, and an **Open recordings folder** action.

### Changed
- The app runs `secret-tool`, `pactl`, `parec` and `dbus-send` from the system directories only (`/usr/bin`, `/bin`, `/usr/local/bin`, NixOS's `/run/current-system/sw/bin`), never through `PATH` (#99).
- SonarQube (#99): the Linux CI job collects test coverage for SonarQube; OS interop and app startup are excluded from coverage; reliability and maintainability findings fixed.

## [0.2.4] - 2026-10-24

### Added
- GitLab CI (#97): `.gitlab-ci.yml` builds and tests on Linux (arm64), runs the end-to-end suite and the shared security jobs on the self-hosted GitLab. Windows, macOS, the AppImage and releases stay on GitHub Actions; see docs/packaging.md, *GitLab CI*.

### Changed

- The repository moved to the self-hosted GitLab (tropicast/tc-devops#7), which pushes `main` and the tags to the private GitHub repository. There, `release.yml` and `mirror-release.yml` build and publish each release as before, and `ci.yml` runs only by hand; Dependabot is removed. The README links to the public downloads instead of the GitHub releases.
- The install guide sends users who are stuck to the dashboard's Support page (tc-dashboard#175) instead of GitHub issues, which go private with tropicast/tc-devops#7.

## [0.2.3] - 2026-10-20

### Fixed
- macOS: the app no longer fails at launch while adding its menu-bar icon (#78).

## [0.2.2] - 2026-10-17

### Changed
- Lower delay on air (tropicast/tc-streaming#83): Opus leaves in 100 ms Ogg pages instead of about 1 s, so listeners hear the first audio after about 0.25 s instead of 2 s, and every second after it about 1 s sooner. The encoder holds at most 200 ms of audio, instead of up to 2 s. When the computer falls behind, the app drops the oldest audio and logs a warning; it stops the broadcast only if more than 1 s is dropped within 10 s.

### Added
- Install guide with troubleshooting per platform (`docs/install/README.md`), published with the installers.
- Each published release is mirrored to Tropicast's own storage, so the app can be downloaded from `app.tropicastradio.com`.

## [0.2.1] - 2026-10-15

### Added
- First-start screen: a privacy summary, the Terms of Service and Privacy Policy to accept, and the third-party licenses. It shows again when the terms change; Settings › About shows the accepted version and can open it again.

## [0.2.0] - 2026-10-14

First public release.

### Fixed
- Windows: loopback capture keeps publishing during silence, and FFmpeg no longer opens a console window.
- Windows: `install-windows-msix.ps1` and `new-windows-signing-cert.ps1` run under Constrained Language Mode.

### Added
- Scripts to create the self-signed MSIX signing certificate and to trust it on a customer machine.
- Ogg Opus publishing (48/64/96 kbps) alongside MP3 from one capture, each stream reconnecting on its own; the bundled FFmpeg now includes libopus.
- End-to-end test suite against the Tropicast Icecast container (go-live, restart recovery, wrong password, mount in use, unreachable host), run in CI.
- Packaging: Windows MSIX, Linux AppImage and macOS DMG (Apple Silicon and Intel) with a tag-driven release workflow.
- Credential-safe rolling diagnostics and a diagnostics export.
- Per-profile stream quality and public stream metadata.
- Automatic reconnect with exponential backoff.
- Audio level meters, clipping and silence warnings.
- Go Live / Stop broadcast workflow with tray status.
