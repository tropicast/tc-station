# Packaging and releases

Tropicast Station ships as self-contained builds (no .NET install needed) that bundle the
source-built LGPL FFmpeg, its corresponding sources and full license texts, and
[`THIRD_PARTY_NOTICES`](../THIRD_PARTY_NOTICES).

| Platform | Package | Script | Runtime ID |
|----------|---------|--------|------------|
| Windows 10 1809+ | `Tropicast-Station-<v>-win-x64.msix`, and the setup ZIP `…-win-x64-setup.zip` | `scripts/package-windows.ps1` | `win-x64` |
| Linux x86-64 | `Tropicast-Station-<v>-x86_64.AppImage` | `scripts/package-linux.sh` | `linux-x64` |
| macOS 13+ Apple Silicon | `Tropicast-Station-<v>-osx-arm64.dmg` | `scripts/package-macos.sh osx-arm64` | `osx-arm64` |
| macOS 13+ Intel | `Tropicast-Station-<v>-osx-x64.dmg` | `scripts/package-macos.sh osx-x64` | `osx-x64` |

`win-arm64` and `linux-arm64` are not built yet: they need their own FFmpeg bundles and CI runners.
Flatpak is not provided.

Every package needs the FFmpeg bundle first (`scripts/build-ffmpeg.sh <rid>`, output in
`artifacts/ffmpeg/<rid>`). Packages are written to `artifacts/package/`.

## Runtime prerequisites for users

- **Windows / macOS:** none. Grant microphone / screen-recording (system audio) permission when asked.
- **Linux:** the AppImage bundles .NET and FFmpeg but not the system audio and credential tools:
  `pactl` and `parec` (`pulseaudio-utils`, or `libpulse` on Arch) with a PulseAudio or PipeWire-Pulse
  server, and `secret-tool` (`libsecret-tools`) with an unlocked Secret Service keyring.
  Make the file executable (`chmod +x`) and run it. If FUSE is missing, run it with
  `--appimage-extract-and-run`.

## Building locally

```bash
bash scripts/build-ffmpeg.sh linux-x64 && bash scripts/package-linux.sh
bash scripts/build-ffmpeg.sh osx-arm64 && bash scripts/package-macos.sh osx-arm64   # on macOS
```

```powershell
bash scripts/build-ffmpeg.sh win-x64   # from an MSYS2 MINGW64 shell
./scripts/package-windows.ps1 -TestSign   # throw-away certificate for local install tests
```

Without signing configuration the packages are still produced, but:

- **MSIX cannot be installed unsigned.** `-TestSign` creates a self-signed certificate and exports
  `tropicast-test-signing.cer`; import it into `LocalMachine\TrustedPeople` (administrator) before
  `Add-AppxPackage`. Do not distribute test-signed packages.
- **A real but untrusted certificate** (self-signed or private CA, for example a PFX in
  `WINDOWS_PFX_BASE64`) still produces the MSIX: the build only warns that the chain is not trusted.
  The MSIX installs on machines that import that certificate into `LocalMachine\TrustedPeople`.
  Set the repository variable `TC_REQUIRE_TRUSTED_CHAIN` to `1` (public CA certificates) to make an untrusted chain an error.
  A tampered or otherwise invalid signature always fails the build.
- **macOS images are ad-hoc signed and not notarized.** Gatekeeper requires manual approval.
- **AppImage** needs no signing.

## Installing a self-signed MSIX (Windows)

**For users: the setup ZIP (#103).** Once the MSIX is signed, `package-windows.ps1` also builds
`Tropicast-Station-<v>-win-x64-setup.zip`: the MSIX, `tropicast.cer` (exported from the package's own
signature, so it always matches), `install-windows-msix.ps1`, the launcher
`Install Tropicast Station.cmd` and a `README.txt`. Users extract it and double-click the launcher: it
runs `install-windows-msix.ps1 -Setup`, which takes the files next to it, asks Windows for
administrator permission (one prompt), trusts the certificate in `LocalMachine\TrustedPeople` and
installs the app; an error stays on screen. Started from inside the ZIP (only the launcher is there),
it says to extract first. `TC_SETUP_NO_PAUSE=1` skips the pauses (CI).

**Signer check (#104).** Before trusting anything, `-Setup` checks that the package's signature is
intact, that `tropicast.cer` is its signer, and that the signer's SHA-1 thumbprint equals
`windowsCertificateThumbprint` of `GET https://app.tropicastradio.com/api/v1/downloads/station`. That
value comes from tc-dashboard's configuration (`WINDOWS_CERT_THUMBPRINT`), not from the release or the
mirror, so a ZIP swapped with another package, certificate and checksums is refused. No answer, or
no published thumbprint: it refuses and explains the manual check (`-ExpectedThumbprint`). The
thumbprint is also in the ZIP's `README.txt`. **When the signing certificate changes**
(`WINDOWS_PFX_BASE64`), update `WINDOWS_CERT_THUMBPRINT` in tc-dashboard and deploy it before
publishing the release, or every setup is refused. Read it from a signed MSIX:
`(Get-AuthenticodeSignature <file.msix>).SignerCertificate.Thumbprint`. `TC_DOWNLOADS_API` overrides
the address (HTTPS, or `http://127.0.0.1` for tests). The release attaches the ZIP;
the mirror serves it as the Windows download when the Store is not set up. An unsigned build has no
ZIP. The steps below are the manual path.


Use this for pre-releases signed with a self-signed or private-CA certificate. Windows blocks the
install until the certificate is trusted **machine-wide**. Importing the PFX into your personal
store (`CurrentUser\My`) is not enough; the certificate must be in `LocalMachine\TrustedPeople`.

**1. Create the certificate (once, maintainer).** Follow the Windows section of
[`signing-secrets.md`](signing-secrets.md): create the self-signed certificate, export the PFX,
store `WINDOWS_PFX_BASE64`, `WINDOWS_PFX_PASSWORD` and `WINDOWS_MSIX_PUBLISHER` as secrets. The
publisher must equal the certificate subject exactly (for example `CN=Tropicast`).

**2. Release.** Push a tag such as `v1.2.3-rc.1` (commit on `main`). When the workflow ends, download
`Tropicast-Station-<version>-win-x64.msix` from the draft release. The build prints a warning that
the chain is not trusted; that is expected.

**3. Install on the test machine.** Open PowerShell **as administrator** and run:

```powershell
.\scripts\install-windows-msix.ps1 -Package .\Tropicast-Station-<version>-win-x64.msix
```

The script reads the certificate from the MSIX signature, adds it to `LocalMachine\TrustedPeople`
and runs `Add-AppxPackage`. If it cannot read the signature, export the public certificate and pass
it:

```powershell
Export-Certificate -Cert (Get-PfxCertificate .\tropicast.pfx) -FilePath .\tropicast.cer
.\scripts\install-windows-msix.ps1 -Package .\Tropicast-Station-<version>-win-x64.msix -Certificate .\tropicast.cer
```

To trust the certificate without installing (for example before handing the MSIX to a customer),
send the customer `tropicast.cer` and its thumbprint through separate channels; they run:

```powershell
.\scripts\trust-windows-certificate.ps1 -Certificate .\tropicast.cer -ExpectedThumbprint <thumbprint>
```

It asks for elevation, refuses a PFX, a non-code-signing or expired certificate, or a thumbprint
mismatch, and adds the certificate to `LocalMachine\TrustedPeople` only. Undo with `-Remove`.

Manual equivalent:

```powershell
Import-Certificate -FilePath .\tropicast.cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople
Add-AppxPackage .\Tropicast-Station-<version>-win-x64.msix
```

**4. Uninstall and untrust.**

```powershell
.\scripts\install-windows-msix.ps1 -Package .\Tropicast-Station-<version>-win-x64.msix -Remove
```

**Troubleshooting.**

- `0x800B0109` / `0x800B010A`: the certificate is not in `LocalMachine\TrustedPeople`. Repeat step 3
  as administrator.
- `0x8007000B` / publisher mismatch: `WINDOWS_MSIX_PUBLISHER` differs from the certificate subject.
  Read the subject with `(Get-PfxCertificate tropicast.pfx).Subject` and update the secret.
- After you regenerate the certificate, update all three secrets, push a **new** tag and install
  the new package. Remove the old certificate first with `-Remove` using the old package.

Only trust certificates you created yourself, and remove them when testing ends.

## Continuous integration

`ci.yml` packages on every platform for each PR and push: it installs and launches the MSIX
(test-signed) on Windows, launches the AppImage under Xvfb on Linux, and mounts and verifies both
DMGs on macOS. Packages are uploaded as 7-day workflow artifacts. This proves the packages build,
install and start on hosted runners; it does **not** replace manual verification on clean physical
machines or of audio capture hardware.

### GitLab CI

`.gitlab-ci.yml` (#97) runs on the self-hosted GitLab (`gitlab.tropicastradio.com`):

- `linux`: build and tests with the keyring, PulseAudio and Icecast, as `ci.yml` on Linux;
- `e2e`: the end-to-end suite against the Tropicast Icecast image;
- the shared security jobs (secret detection, SAST, dependencies, IaC, SonarQube) from tc-devops.

GitLab's runner is arm64, so these jobs build and test `linux-arm64`, with the FFmpeg bundle built for
it (cached until `scripts/build-ffmpeg.sh` or `THIRD_PARTY_NOTICES` change). The tests run as a
non-root user, because Icecast refuses to start as root. The Linux audio capture tests run first and
alone: the job has a CPU quota, and while every test assembly runs, its throttling pauses outlast their
40 ms PulseAudio buffers and the captured tone has gaps.

Everything that needs Windows, macOS or x86_64 stays on GitHub Actions: the Windows and macOS builds,
tests and packages, the x86_64 AppImage, and `release.yml` and `mirror-release.yml`. Since the move to
GitLab (tropicast/tc-devops#7), merge requests are merged and tags pushed on GitLab, which pushes `main`
and the tags to the private GitHub repository (push mirror). There, `release.yml` builds the packages on
each tag, as described below, and `ci.yml` tests every platform when run by hand (*Actions > CI > Run
workflow*), which keeps the free Actions minutes for the releases.

## Release workflow

`release.yml` runs when a tag matching `v<major>.<minor>.<patch>[-prerelease]` is pushed. The tag's
commit must be on `main`. It builds all packages, signs them if secrets exist, writes
`SHA256SUMS.txt`, and creates a **draft** GitHub Release (marked pre-release for `-` tags). Release
notes are the matching `## [x.y.z]` section of [`CHANGELOG.md`](../CHANGELOG.md) (pre-release tags use
their base version; a warning is printed if it is missing) followed by GitHub's generated list of
merged pull requests, grouped by label (`.github/release.yml`; label a PR `skip-changelog` to omit
it). Before tagging, rename `Unreleased` in `CHANGELOG.md` to the new version. Review the draft and
confirm the signing state before publishing.

```bash
git tag v0.2.0 && git push origin v0.2.0
```

The tag is the only place the version is set: the workflow passes it to every package and to the
app (`-p:Version`). The `0.0.0` in `Directory.Build.props`, `Info.plist` and the packaging scripts is
a development placeholder; local and CI builds report it. MSIX versions are `major.minor.patch.0`;
the pre-release suffix only appears in the release title.

## Microsoft Store

Windows users get the app from the Microsoft Store (#101): the Store signs the package with
Microsoft's certificate, which every Windows 10/11 machine trusts, and keeps it up to date. No
certificate to buy, no `.cer` step for users.

**The Store package.** With the three Store identity values set, `scripts/package-windows.ps1` also
builds `Tropicast-Station-<version>-win-x64-store.msix` from the same files: that identity, and
**unsigned**, since the Store signs what it distributes. The direct package
(`…-win-x64.msix`, signed with the PFX) is built as before. The mirror skips the Store package; it is
attached to the GitHub release for reference.

| Where (GitHub, tropicast/tc-station) | Name | Value |
|---|---|---|
| Variable | `STORE_IDENTITY_NAME` | Partner Center › the app › *Product identity* › `Package/Identity/Name` |
| Variable | `STORE_PUBLISHER` | `Package/Identity/Publisher` (`CN=…`) |
| Variable | `STORE_PUBLISHER_DISPLAY_NAME` | `Package/Properties/PublisherDisplayName` |
| Variable | `STORE_PRODUCT_ID` | the Store ID of the app (e.g. `9NXXXXXXXXXX`) |
| Variable | `STORE_FLIGHT_ID` | optional: the package flight for pre-release tags |
| Variable | `STORE_COMMIT` | optional: `1` submits for certification at once; otherwise the submission stays a draft |
| Secret | `STORE_TENANT_ID`, `STORE_SELLER_ID`, `STORE_CLIENT_ID`, `STORE_CLIENT_SECRET` | the Microsoft Entra app that may submit ([below](#microsoft-entra-app-for-submissions)) |

The identity values are not secrets: they are in every published package. Locally, the same values
go in `TC_STORE_IDENTITY_NAME`, `TC_STORE_PUBLISHER` and `TC_STORE_PUBLISHER_DISPLAY_NAME`; set all
three or none.

**Submission: by hand for now.** The `STORE_*` secrets are not set, so the release workflow's
`store` job skips itself with a notice. For each release, once its GitHub release is published:

1. Download `Tropicast-Station-<version>-win-x64-store.msix` from the GitHub release.
2. In [Partner Center](https://partner.microsoft.com/dashboard), open *Tropicast Station* › **Start
   update** (or the pending submission) › **Packages**, remove the previous package and upload the
   new one. Update *Store listing › What's new in this version* from `CHANGELOG.md` if wanted.
3. **Submit to the Store.** Microsoft certifies it (hours to a few days), then publishes it; users get
   the update automatically.

Pre-releases are not uploaded, or only to a package flight (*Package flights*, a list of testers).

**Automatic submission (later).** It needs a Microsoft Entra app the pipeline signs in with
([below](#microsoft-entra-app-for-submissions)); an individual account may not offer it. With the
four `STORE_*` secrets and `STORE_PRODUCT_ID` set, the `store` job uploads the Store package with
the [Microsoft Store Developer CLI](https://learn.microsoft.com/windows/apps/publish/msstore-dev-cli/commands)
(`msstore publish --inputFile … --appId $STORE_PRODUCT_ID`) instead of the steps above:

- a release tag (`v1.2.3`) goes to the public submission; a pre-release tag (`v1.2.3-rc.1`) to the
  package flight `STORE_FLIGHT_ID`, or nowhere when it is not set;
- the submission stays a **draft** (`--noCommit`) for review in Partner Center, like the GitHub
  release, unless `STORE_COMMIT` is `1`; then Microsoft certifies it (hours to a few days) and
  publishes it;
- no Store package, no product ID or missing credentials: the job is skipped with a notice and the
  release goes on.

**First submission (once, by hand).** The CLI only updates an app that has a submission. In Partner
Center: reserve the name *Tropicast Station*, then fill in the first submission:

- *Pricing and availability*: free; markets; visibility (private while in beta, with a list of
  testers);
- *Properties*: category Music, privacy policy `https://app.tropicastradio.com/privacy`;
- *Age ratings*: the IARC questionnaire;
- *Packages*: the `-store.msix` of a release (attached to the GitHub release);
- *Store listing* in English and French: description, at least one screenshot (1366×768 or larger);
- *Submission options*: why the restricted capability `runFullTrust` is needed, for example "Desktop
  broadcasting app: captures audio devices and system audio and runs FFmpeg to encode and stream to
  the user's station." The `microphone` capability is declared too.

Running the Windows App Certification Kit (Windows SDK) on the package before submitting finds most
certification failures early.

### Microsoft Entra app for submissions

Only for the automatic submission; the Store itself does not need it. In Partner Center, *Account settings › User management › Microsoft Entra applications*: associate a
Microsoft Entra tenant with the account if it has none, add an application with the **Manager**
role, and create a key for it. The tenant ID, client ID and key are `STORE_TENANT_ID`,
`STORE_CLIENT_ID` and `STORE_CLIENT_SECRET`; the seller ID (*Account settings › Legal info*) is
`STORE_SELLER_ID`. The key expires: renew it in Partner Center and update the secret. If the account
cannot add an Entra application, leave the secrets unset and submit the `-store.msix` from the GitHub
release by hand.

## Mirror to Object Storage

`mirror-release.yml` copies the latest **published** release to the Object Storage bucket that
tc-dashboard serves downloads from (tropicast/tc-dashboard#127), so users download from
`app.tropicastradio.com` while the bucket stays private. It runs when a release is published, or by
hand (**Actions › Mirror release › Run workflow**, optional `tag`). Pre-releases are skipped; a
draft is refused. The work is in [`scripts/mirror-release.sh`](../scripts/mirror-release.sh), which
also runs locally with the same variables.

Only the latest version is kept, under `releases/tc-station/latest/`:

| Key | Content |
|---|---|
| `Tropicast-Station-<v>-win-x64-setup.zip` (else the `.msix`), `.dmg`, `.AppImage`, `tropicast.cer`, `SHA256SUMS.txt` | The release assets, checked against `SHA256SUMS.txt` first. With a setup ZIP (#103), it is the `win-x64` download and the bare `.msix` is not mirrored |
| `install-windows-msix.ps1` | From the release's tagged commit |
| `README.md` | [`docs/install/README.md`](install/README.md) of the tagged commit (`main` when the tag has none): install and troubleshooting |
| `manifest.json` | Written last; `version`, `tag`, `mirroredAt` and per file `name`, `platform`, `contentType`, `size`, `sha256` |

`platform` is `win-x64`, `osx-arm64`, `osx-x64`, `linux-x64`, `certificate`, `checksums`,
`script` or `readme`. An asset the script does not know stops the mirror before anything is
switched. The Store package (`…-win-x64-store.msix`, [Microsoft Store](#microsoft-store)) is never
mirrored.

**With the Microsoft Store** (#102): when the `STORE_PRODUCT_ID` variable is set (the 12-character
Store ID, the same as for the `store` release job), Windows users install from the Store. The
`win-x64` entry of `manifest.json` then has no file:

```json
{"platform": "win-x64", "store": "https://apps.microsoft.com/detail/9NXXXXXXXXXX", "productId": "9NXXXXXXXXXX"}
```

and the direct `.msix`, `tropicast.cer` and `install-windows-msix.ps1` are not mirrored (an earlier
version's copies are deleted with the rest). tc-dashboard sends Windows users to the Store page
(tropicast/tc-dashboard#199); a consumer that reads only `name` and `size` sees no Windows file, as for
a missing platform. Set the variable once the app is published on the Store. The script refuses an ID
that is not 12 letters and digits. `tests/scripts/mirror-release.test.sh` (GitLab job
`mirror-release`) runs the script with stand-ins for `gh` and `aws`, with and without it. After `manifest.json` is written, objects of the previous version are deleted; the rest of
the bucket (`stations/`, AutoDJ tracks) is never touched. A failed run (storage down, checksum
mismatch, size check after upload) leaves the previous manifest in place; run it again.

Settings (repository):

| Name | Kind | Value |
|---|---|---|
| `STORAGE_S3_ENDPOINT` | variable | `https://fsn1.your-objectstorage.com` |
| `STORAGE_S3_BUCKET` | variable | `tropicast-tracks` |
| `STORAGE_S3_ACCESS_KEY`, `STORAGE_S3_SECRET_KEY` | secrets | An Object Storage key for this bucket, not tc-dashboard's |
| `STORE_PRODUCT_ID` | variable | Optional: the app's Microsoft Store ID; set, Windows points to the Store |

Check after a run: `manifest.json` names the new version, and
`aws --endpoint-url $STORAGE_S3_ENDPOINT s3 ls s3://tropicast-tracks/releases/tc-station/latest/`
lists only its files.

## Code-signing secrets

Configure these repository (or environment) secrets. Missing secrets never fail the build; the
affected package is unsigned and the workflow prints a warning. See
[signing-secrets.md](signing-secrets.md) for how to obtain each value.

| Secret | Purpose |
|--------|---------|
| `WINDOWS_PFX_BASE64` | Base64 of the code-signing `.pfx` (`base64 -w0 cert.pfx`) |
| `WINDOWS_PFX_PASSWORD` | Password of that `.pfx` |
| `WINDOWS_MSIX_PUBLISHER` | Certificate subject exactly as in the manifest, e.g. `CN=Tropicast, O=Tropicast, C=FR`. MSIX signing fails if it differs. |
| `MACOS_CERTIFICATE_BASE64` | Base64 of the **Developer ID Application** certificate exported as `.p12` |
| `MACOS_CERTIFICATE_PASSWORD` | Password of the `.p12` |
| `MACOS_SIGNING_IDENTITY` | e.g. `Developer ID Application: Tropicast (TEAMID)` |
| `APPLE_ID` | Apple ID used for notarization |
| `APPLE_TEAM_ID` | Apple Developer Team ID |
| `APPLE_APP_SPECIFIC_PASSWORD` | App-specific password for that Apple ID (never the account password) |

Notes:

- Certificates are imported into a temporary runner keychain or file that is deleted or discarded
  with the runner. Secrets are never echoed.
- macOS signing uses the hardened runtime with `packaging/macos/entitlements.plist` (JIT, unsigned
  executable memory and library validation exceptions required by .NET, plus audio input). The app
  and then the DMG are notarized and stapled only when all notarization secrets exist.
- For a trusted Windows install without a commercial certificate, publish the `.cer` and have users
  trust it, or use a certificate chain trusted on the target machines.

## Terms, privacy and licenses at first start

None of the packages has an installer wizard that could ask for consent: App Installer shows only the
MSIX publisher and capabilities, an AppImage has no install step, and a DMG license agreement is
deprecated and skipped when the image is opened from the command line. Consent is therefore asked
by the app itself, the same way on every platform (#68):

- At the first start, before anything else loads (account, profiles, audio devices, tray icon), a
  screen shows a privacy summary, links to the
  [Terms of Service](https://app.tropicastradio.com/terms) and the
  [Privacy Policy](https://app.tropicastradio.com/privacy), and the bundled third-party licenses
  (`THIRD_PARTY_NOTICES`, embedded in the app). **Continue** needs the checkbox; **Quit** exits and
  stores nothing.
- The accepted version and time are stored in `settings.json` (`"Consent": {"Version", "AcceptedAt"}`),
  never in the credential store or the logs. Deleting `settings.json` shows the screen again.
- The version (`LegalTerms.Version` in `src/Tropicast.Station.Core/Settings/AppSettings.cs`) is the
  dashboard's `Legal.TermsVersion`; update both together. A newer version, bundled or reported by
  the account (`GET /api/v1/auth/me` after sign-in), shows the screen again, after the current
  broadcast if one is live. Until it is answered, Go Live is off in the window and the tray. If the
  account has not accepted the current terms on the web, the Account page says so.
- With only a manual Icecast profile, Tropicast's services are not used: only the licenses and the
  privacy summary apply. The screen says this; there is no separate mode.
- **Settings › About** shows the accepted version and date, opens the texts, and **Review** shows
  the screen again.

## License obligations

FFmpeg/LAME/Opus/OpenSSL are redistributed under the licenses in `THIRD_PARTY_NOTICES`. Each package
contains the notices, the corresponding source archives, full license texts and the build script
(in `ffmpeg/` next to the app; Windows and Linux packages also carry the root notices file, and the
DMG carries it beside the app). The application's own license is not yet decided; a distribution
review is required before shipping publicly.

## Not verified yet

- Installing and launching on **clean** Windows, Linux and macOS machines.
- Real Developer ID signing, notarization, and a trusted Windows certificate (need your credentials).
- Physical audio capture in packaged builds (MSIX file-system virtualization of the log folder and
  macOS permission prompts should be checked by hand).
