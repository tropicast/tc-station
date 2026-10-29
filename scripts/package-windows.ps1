# Builds artifacts/package/Tropicast-Station-<version>-win-x64.msix and, once it is signed, the setup ZIP
# Tropicast-Station-<version>-win-x64-setup.zip (#103: extract, double-click "Install Tropicast Station").
# Requires the FFmpeg bundle (scripts/build-ffmpeg.sh win-x64) and the Windows SDK (makeappx/signtool).
#
# Signing (an MSIX cannot be installed unsigned):
#   TC_WINDOWS_PFX_PATH / TC_WINDOWS_PFX_PASSWORD  sign with this certificate; TC_MSIX_PUBLISHER must equal its subject
#   TC_REQUIRE_TRUSTED_CHAIN=1                     fail when the certificate does not chain to a trusted root (use with a public CA)
#   -TestSign                                      sign with a throw-away self-signed cert (CI install test only)
#   TC_MSIX_IDENTITY_NAME / TC_MSIX_PUBLISHER_DISPLAY_NAME   identity of this package (default Tropicast.Station / Tropicast)
#
# Microsoft Store (#101): with all three of TC_STORE_IDENTITY_NAME, TC_STORE_PUBLISHER (CN=…) and
# TC_STORE_PUBLISHER_DISPLAY_NAME, from Partner Center › Product identity, it also builds
# Tropicast-Station-<version>-win-x64-store.msix from the same files: that identity, and unsigned, as the Store
# signs what it distributes.
[CmdletBinding()]
param(
    [string]$Version = '0.0.0',
    [switch]$TestSign
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$rid = 'win-x64'
$work = Join-Path $root 'artifacts/package/win-x64'
$layout = Join-Path $work 'layout'
$out = Join-Path $root 'artifacts/package'
$publisher = if ($env:TC_MSIX_PUBLISHER) { $env:TC_MSIX_PUBLISHER } else { 'CN=Tropicast' }
$identityName = if ($env:TC_MSIX_IDENTITY_NAME) { $env:TC_MSIX_IDENTITY_NAME } else { 'Tropicast.Station' }
$publisherDisplayName = if ($env:TC_MSIX_PUBLISHER_DISPLAY_NAME) { $env:TC_MSIX_PUBLISHER_DISPLAY_NAME } else { 'Tropicast' }
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Version must be major.minor.patch, got '$Version'." }
# The Store requires the fourth part to be 0.
$msixVersion = "$Version.0"

$storeValues = @($env:TC_STORE_IDENTITY_NAME, $env:TC_STORE_PUBLISHER, $env:TC_STORE_PUBLISHER_DISPLAY_NAME)
$storeSet = @($storeValues | Where-Object { $_ }).Count
# A missing or malformed Store value skips only the Store package, with a warning: the direct package (and the
# rest of the release) still builds. The release's store job then reports that there is no Store package.
$storeProblem = $null
if ($storeSet -notin 0, 3) {
    $storeProblem = 'set all three of TC_STORE_IDENTITY_NAME, TC_STORE_PUBLISHER and TC_STORE_PUBLISHER_DISPLAY_NAME (GitHub variables STORE_IDENTITY_NAME, STORE_PUBLISHER, STORE_PUBLISHER_DISPLAY_NAME), or none'
} elseif ($storeSet -eq 3 -and $env:TC_STORE_IDENTITY_NAME -notmatch '^[A-Za-z0-9.-]{3,50}$') {
    # Package/Identity/Name: letters, digits, dots and dashes (Partner Center's, e.g. 12345Name.TropicastStation).
    $storeProblem = 'TC_STORE_IDENTITY_NAME is not a package identity name'
} elseif ($storeSet -eq 3 -and $env:TC_STORE_PUBLISHER -notmatch '^CN=') {
    $storeProblem = 'TC_STORE_PUBLISHER must be the CN=… publisher from Partner Center'
}
if ($storeProblem) { Write-Warning "No Microsoft Store package: $storeProblem." }
$store = $storeSet -eq 3 -and -not $storeProblem

if (-not (Test-Path (Join-Path $root "artifacts/ffmpeg/$rid/ffmpeg.exe"))) {
    throw "Missing FFmpeg bundle: run scripts/build-ffmpeg.sh $rid first."
}

function Find-SdkTool([string]$name) {
    $tool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\$name" -ErrorAction SilentlyContinue |
        Sort-Object { [version]($_.Directory.Parent.Name) } -Descending | Select-Object -First 1
    if (-not $tool) { throw "$name not found; install the Windows 10/11 SDK." }
    $tool.FullName
}

Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $layout, $out | Out-Null
dotnet publish (Join-Path $root 'src/Tropicast.Station.App') -c Release -r $rid --self-contained true "-p:Version=$Version" -o $layout
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }
if (-not (Test-Path (Join-Path $layout 'ffmpeg/ffmpeg.exe'))) { throw 'FFmpeg was not included in the publish output.' }
if (-not (Test-Path (Join-Path $layout 'ffmpeg/THIRD_PARTY_NOTICES'))) { throw 'FFmpeg notices were not included.' }
Copy-Item (Join-Path $root 'THIRD_PARTY_NOTICES') (Join-Path $layout 'THIRD_PARTY_NOTICES')
Copy-Item (Join-Path $root 'packaging/windows/Assets') (Join-Path $layout 'Assets') -Recurse

$cert = $null
if ($TestSign) {
    $cert = New-SelfSignedCertificate -Type Custom -Subject $publisher -KeyUsage DigitalSignature `
        -FriendlyName 'Tropicast Station test signing' -CertStoreLocation 'Cert:\CurrentUser\My' `
        -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}')
    Export-Certificate -Cert $cert -FilePath (Join-Path $out 'tropicast-test-signing.cer') | Out-Null
}

$manifestTemplate = Get-Content (Join-Path $root 'packaging/windows/AppxManifest.xml') -Raw
$makeappx = Find-SdkTool 'makeappx.exe'
# Packs the layout with this identity.
function New-Package([string]$path, [string]$name, [string]$packagePublisher, [string]$displayName) {
    $manifestTemplate.
        Replace('@IDENTITY_NAME@', [Security.SecurityElement]::Escape($name)).
        Replace('@PUBLISHER_DISPLAY_NAME@', [Security.SecurityElement]::Escape($displayName)).
        Replace('@PUBLISHER@', [Security.SecurityElement]::Escape($packagePublisher)).
        Replace('@VERSION@', $msixVersion) |
        Set-Content (Join-Path $layout 'AppxManifest.xml') -Encoding utf8
    Remove-Item $path -Force -ErrorAction SilentlyContinue
    & $makeappx pack /d $layout /p $path /o
    if ($LASTEXITCODE -ne 0) { throw 'makeappx failed.' }
}

if ($store) {
    $storePackage = Join-Path $out "Tropicast-Station-$Version-$rid-store.msix"
    New-Package $storePackage $env:TC_STORE_IDENTITY_NAME $env:TC_STORE_PUBLISHER $env:TC_STORE_PUBLISHER_DISPLAY_NAME
    Write-Output "Built $storePackage (Microsoft Store, unsigned: the Store signs it)"
}

$package = Join-Path $out "Tropicast-Station-$Version-$rid.msix"
New-Package $package $identityName $publisher $publisherDisplayName

$signtool = Find-SdkTool 'signtool.exe'
if ($TestSign) {
    & $signtool sign /fd SHA256 /sha1 $cert.Thumbprint $package
} elseif ($env:TC_WINDOWS_PFX_PATH) {
    & $signtool sign /fd SHA256 /f $env:TC_WINDOWS_PFX_PATH /p $env:TC_WINDOWS_PFX_PASSWORD `
        /tr http://timestamp.digicert.com /td SHA256 $package
} else {
    Write-Warning "$package is NOT signed and cannot be installed until it is signed with a trusted certificate."
    Write-Output "Built $package"
    return
}
if ($LASTEXITCODE -ne 0) { throw 'signtool failed.' }
if (-not $TestSign) {
    # signtool sign already rejects a publisher that differs from the manifest, so verify only checks
    # integrity and trust. A self-signed or private-CA root is not trusted on the runner: that is expected
    # (users import the certificate), so warn. Anything else, such as a tampered file, still fails.
    $ErrorActionPreference = 'Continue'
    $verify = & $signtool verify /pa $package 2>&1 | Out-String
    $verifyExit = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    Write-Output $verify
    if ($verifyExit -ne 0) {
        $untrustedRoot = $verify -match 'terminated in a root\s+certificate which is not trusted'
        if ($untrustedRoot -and $env:TC_REQUIRE_TRUSTED_CHAIN -ne '1') {
            Write-Warning 'The signing certificate does not chain to a trusted root (self-signed or private CA). The MSIX installs only on machines that trust this certificate; set TC_REQUIRE_TRUSTED_CHAIN=1 to make this an error.'
            # pwsh exits with the last native exit code; the handled verify failure must not fail the script.
            $global:LASTEXITCODE = 0
        } else {
            throw 'The MSIX signature did not verify.'
        }
    }
}
Write-Output "Built $package"

# The setup ZIP (#103): the signed package, its certificate (public part, from the package's own signature, so it
# always matches), the install script and a double-click launcher. Extract, double-click, accept the prompt.
$setup = Join-Path $work 'setup'
New-Item -ItemType Directory -Force $setup | Out-Null
Copy-Item $package $setup
$signer = (Get-AuthenticodeSignature -FilePath $package).SignerCertificate
if (-not $signer) { throw "$package has no readable signature." }
Export-Certificate -Cert $signer -FilePath (Join-Path $setup 'tropicast.cer') | Out-Null
Copy-Item (Join-Path $root 'scripts/install-windows-msix.ps1') $setup
Copy-Item (Join-Path $root 'packaging/windows/Install Tropicast Station.cmd') $setup
(Get-Content (Join-Path $root 'packaging/windows/README.txt') -Raw).Replace('@VERSION@', $Version).Replace('@THUMBPRINT@', $signer.Thumbprint) |
    Set-Content (Join-Path $setup 'README.txt') -NoNewline -Encoding utf8
$zip = Join-Path $out "Tropicast-Station-$Version-$rid-setup.zip"
Remove-Item $zip -Force -ErrorAction SilentlyContinue
Compress-Archive -Path (Join-Path $setup '*') -DestinationPath $zip
Write-Output "Built $zip"
