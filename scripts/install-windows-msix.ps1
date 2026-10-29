<#
.SYNOPSIS
  Trusts the signing certificate of a Tropicast MSIX and installs it. For packages signed with a
  self-signed or private-CA certificate (for example release pre-releases).

.DESCRIPTION
  Windows only installs an MSIX whose signing certificate is trusted on the machine. This script:
    1. takes the certificate from -Certificate, or reads it from the MSIX signature;
    2. adds it to LocalMachine\TrustedPeople (needs an elevated PowerShell);
    3. installs the package with Add-AppxPackage.

  Only trust a certificate you created or received from a source you trust. Remove it afterwards
  with -Remove.

.EXAMPLE
  .\install-windows-msix.ps1 -Package .\Tropicast-Station-<version>-win-x64.msix

.EXAMPLE
  .\install-windows-msix.ps1 -Package .\Tropicast-Station-<version>-win-x64.msix -Certificate .\tropicast.cer

.EXAMPLE
  .\install-windows-msix.ps1 -Package .\Tropicast-Station-<version>-win-x64.msix -Remove

.EXAMPLE
  .\install-windows-msix.ps1 -Setup
  What "Install Tropicast Station.cmd" runs in the extracted setup ZIP (#103): takes the MSIX and
  tropicast.cer next to this script, asks Windows for administrator permission when needed, and
  keeps the window open on an error. Before trusting anything it checks (#104) that the package's
  signer is the certificate Tropicast publishes at app.tropicastradio.com, not one that came with
  the ZIP; with no answer from there it stops and says how to check by hand.

.EXAMPLE
  .\install-windows-msix.ps1 -Setup -ExpectedThumbprint 7AF5C6B90F0C0320A61DEAC828494E70B202DC56
  After checking the thumbprint by hand (offline): installs only a package signed by that certificate.
#>
[CmdletBinding()]
param(
    [string]$Package,
    [string]$Certificate,
    # Uninstall the app and remove the certificate from LocalMachine\TrustedPeople.
    [switch]$Remove,
    # The setup ZIP's double-click install (#103).
    [switch]$Setup,
    # SHA-1 thumbprint the package's signer must have (#104); with -Setup, fetched from Tropicast when not given.
    [string]$ExpectedThumbprint
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# Cmdlets and the Cert: drive only: Constrained Language Mode (AppLocker/WDAC managed machines)
# blocks .NET method calls such as X509Store.Add.

# S-1-16-12288 is the High Mandatory Level group: present only in an elevated process.
$elevated = [bool]((whoami /groups) -match 'S-1-16-12288')

# The thumbprint of Tropicast's Windows signing certificate, as the dashboard publishes it over HTTPS (#104): from
# outside the ZIP, so a ZIP swapped with another package and certificate is refused.
function Get-PublishedThumbprint([string]$actual) {
    $api = if ($env:TC_DOWNLOADS_API) { $env:TC_DOWNLOADS_API } else { 'https://app.tropicastradio.com/api/v1/downloads/station' }
    # HTTPS only; plain HTTP for a local stand-in (tests).
    if ($api -notmatch '^(https://|http://127\.0\.0\.1[:/])') { throw 'TC_DOWNLOADS_API must be an https:// address.' }
    $manual = "To check by hand: this package's certificate is $actual. Compare it with the Windows certificate " +
        "shown with the downloads in the Tropicast dashboard. If they are the same, run in this folder, in an " +
        "administrator PowerShell: .\install-windows-msix.ps1 -Setup -ExpectedThumbprint $actual"
    try {
        # Windows PowerShell 5.1 may not offer TLS 1.2 by default; best effort (blocked in Constrained Language Mode).
        try { [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor 3072 } catch { }
        $response = Invoke-RestMethod -Uri $api -TimeoutSec 10 -UseBasicParsing
    } catch {
        throw "Tropicast's certificate could not be checked: no answer from $api. $manual"
    }
    $field = $response.PSObject.Properties['windowsCertificateThumbprint']
    if (-not $field -or -not $field.Value) { throw "Tropicast does not publish its Windows certificate. $manual" }
    $field.Value
}

if ($Setup) {
    # The files next to this script, as the setup ZIP holds them.
    if (-not $Package) {
        $found = @(Get-ChildItem -LiteralPath $PSScriptRoot -Filter 'Tropicast-Station-*-win-x64.msix' -File)
        if ($found.Count -ne 1) {
            Write-Host 'Tropicast Station''s package is not next to this script. Extract the whole ZIP (right-click, "Extract all"), then run "Install Tropicast Station" from the extracted folder.' -ForegroundColor Red
            exit 1
        }
        $Package = $found[0].FullName
    }
    if (-not $Certificate -and (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'tropicast.cer'))) {
        $Certificate = Join-Path $PSScriptRoot 'tropicast.cer'
    }
    if (-not $elevated) {
        Write-Host 'Installing Tropicast Station. Windows asks for permission: choose Yes.'
        # Start-Process joins the arguments with spaces: quote each path (a path cannot contain a double quote).
        $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"", '-Setup',
            '-Package', "`"$Package`"")
        if ($Certificate) { $arguments += @('-Certificate', "`"$Certificate`"") }
        if ($ExpectedThumbprint) { $arguments += @('-ExpectedThumbprint', $ExpectedThumbprint) }
        try {
            $child = Start-Process -FilePath (Get-Process -Id $PID).Path -Verb RunAs -Wait -PassThru -ArgumentList $arguments
        } catch {
            Write-Host 'Tropicast Station was not installed: Windows did not get administrator permission.' -ForegroundColor Red
            exit 1
        }
        if ($child.ExitCode -eq 0) {
            Write-Host "Installed. Start Tropicast Station from the Start menu." -ForegroundColor Green
        } else {
            Write-Host "Tropicast Station was not installed (error $($child.ExitCode)). The other window said why." -ForegroundColor Red
        }
        exit $child.ExitCode
    }
    # Elevated: the installation below. With -Setup an error is shown and waits (end of the script), so the
    # window does not vanish with it.
}

try {
    if (-not $Package) { throw 'Pass the package with -Package <file.msix>, or run "Install Tropicast Station" from the setup ZIP.' }
    if (-not $elevated) {
        throw 'Run this script from an elevated (Run as administrator) PowerShell: it writes to LocalMachine\TrustedPeople.'
    }

    if (-not (Test-Path -LiteralPath $Package)) { throw "Package not found: $Package" }
    $Package = (Resolve-Path -LiteralPath $Package).Path

    if ($Certificate) {
        if (-not (Test-Path -LiteralPath $Certificate)) { throw "Certificate not found: $Certificate" }
        $Certificate = (Resolve-Path -LiteralPath $Certificate).Path
        $cert = Get-PfxCertificate -FilePath $Certificate
    } else {
        $signature = Get-AuthenticodeSignature -FilePath $Package
        if (-not $signature.SignerCertificate) {
            throw "$Package has no readable signature. Pass the public certificate with -Certificate <file.cer>."
        }
        $cert = $signature.SignerCertificate
    }
    Write-Output "Certificate: $($cert.Subject) [$($cert.Thumbprint)]"

    if (-not $Remove -and ($Setup -or $ExpectedThumbprint)) {
        # Before trusting anything (#104): the package is intact and signed, tropicast.cer is its signer, and the
        # signer is the certificate Tropicast publishes.
        $signature = Get-AuthenticodeSignature -FilePath $Package
        # An untrusted root (self-signed) gives UnknownError: expected. A changed package gives HashMismatch.
        if (-not $signature.SignerCertificate -or
            $signature.Status -in 'HashMismatch', 'NotSigned', 'Incompatible', 'NotSupportedFileFormat') {
            throw "The package is not signed, or it was changed after signing ($($signature.Status)): do not install it."
        }
        $signer = $signature.SignerCertificate
        if ($cert.Thumbprint -ne $signer.Thumbprint) {
            throw 'tropicast.cer is not the certificate that signed this package: do not install it.'
        }
        $expected = if ($ExpectedThumbprint) { $ExpectedThumbprint } else { Get-PublishedThumbprint $signer.Thumbprint }
        $expected = $expected -replace '[\s:]', ''
        if ($expected -notmatch '^[0-9A-Fa-f]{40}$') { throw "The expected thumbprint is not 40 hexadecimal characters: $expected" }
        # -ne compares case-insensitively.
        if ($expected -ne $signer.Thumbprint) {
            throw "This package is not signed by Tropicast (its certificate is $($signer.Thumbprint), Tropicast's is " +
                "$expected). Do not install it: download it again from https://www.tropicastradio.com."
        }
        Write-Output "Signed by Tropicast's certificate [$($signer.Thumbprint)]."
    }

    $trustedPath = "Cert:\LocalMachine\TrustedPeople\$($cert.Thumbprint)"
    if ($Remove) {
        $app = Get-AppxPackage Tropicast.Station
        if ($app) { Remove-AppxPackage $app.PackageFullName; Write-Output 'Removed Tropicast Station.' }
        if (Test-Path -LiteralPath $trustedPath) { Remove-Item -LiteralPath $trustedPath }
        Write-Output 'Removed the certificate from LocalMachine\TrustedPeople.'
        return
    }
    if (Test-Path -LiteralPath $trustedPath) {
        Write-Output 'The certificate is already trusted.'
    } else {
        # Import-Certificate reads a file: write the signer certificate to a temporary .cer if needed.
        $cerFile = $Certificate
        if (-not $cerFile) {
            $cerFile = Join-Path $env:TEMP "tropicast-$((New-Guid).Guid).cer"
            if ($PSVersionTable.PSVersion.Major -ge 6) { Set-Content -LiteralPath $cerFile -Value $cert.RawData -AsByteStream }
            else { Set-Content -LiteralPath $cerFile -Value $cert.RawData -Encoding Byte }
        }
        try {
            Import-Certificate -FilePath $cerFile -CertStoreLocation Cert:\LocalMachine\TrustedPeople | Out-Null
        } finally {
            if (-not $Certificate) { Remove-Item -LiteralPath $cerFile -Force }
        }
        Write-Output 'Added the certificate to LocalMachine\TrustedPeople.'
    }

    Add-AppxPackage -Path $Package
    $installed = Get-AppxPackage Tropicast.Station
    if (-not $installed) { throw 'The MSIX did not install.' }
    Write-Output "Installed Tropicast Station $($installed.Version). Start it from the Start menu."
} catch {
    if (-not $Setup) { throw }
    Write-Host "Tropicast Station was not installed: $($_.Exception.Message)" -ForegroundColor Red
    if ($env:TC_SETUP_NO_PAUSE -ne '1') { Read-Host 'Press Enter to close' | Out-Null }
    exit 1
}
