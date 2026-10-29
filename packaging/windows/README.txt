Tropicast Station @VERSION@ for Windows 10 (version 1809 or later) and 11, x64

1. If you are reading this inside the ZIP: right-click the ZIP, choose "Extract all".
2. In the extracted folder, double-click "Install Tropicast Station".
3. Windows asks for permission: choose Yes. When the window says "Installed",
   start Tropicast Station from the Start menu.

Windows may say the file comes from the internet: choose "Run"
(or "More info", then "Run anyway").

Before installing, the installer checks that the package is signed by Tropicast's
certificate, as published at app.tropicastradio.com (thumbprint @THUMBPRINT@).
If it cannot reach the site, it stops and explains how to check by hand.

The installer trusts this release's certificate (tropicast.cer) on this computer,
in Local Machine > Trusted People, so Windows accepts the package. To undo it:
  install-windows-msix.ps1 -Package <the .msix> -Remove   (in an administrator PowerShell)

Install guide and troubleshooting: https://app.tropicastradio.com/download/station/readme
