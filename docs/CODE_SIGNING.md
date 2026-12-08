# FamilyForge — Authenticode Code Signing Guide

`make-installer.ps1` automatically signs `FamilyForge.Core.dll`, `FamilyForge.Revit.dll`, and `FamilyForge-Setup.exe` when a certificate is present at `signing\certificate.pfx` and `signtool.exe` is installed.

## Why Windows SmartScreen Appears
- **Self-signed certificates** prevent tampering and can be trusted on internal/company machines (via Group Policy or manual certificate import), **but** Windows SmartScreen will still warn external public users until the file is signed with a **trusted CA certificate** or builds reputation.
- To eliminate SmartScreen warnings for public users, use:
  1. **Azure Trusted Signing** (Microsoft's cloud signing service), **or**
  2. An **EV / OV Code Signing Certificate** (`.pfx` or hardware token from DigiCert, Sectigo, SSL.com, or GlobalSign).

## Setup Steps (When You Have a `.pfx` Certificate)
1. Install the **Windows 10/11 SDK** (which provides `signtool.exe`), or run:
   ```powershell
   winget install Microsoft.WindowsSDK.10.0.26100
   ```
2. Create the `signing\` folder (gitignored — **never commit it**):
   - Place your certificate at `signing\certificate.pfx` (or set `$env:FAMILYFORGE_PFX`).
   - Place the `.pfx` password in `signing\password.txt` (or set `$env:FAMILYFORGE_PFX_PASSWORD`).
3. Run `.\make-installer.ps1` — every DLL in `2018`–`2026` and `release\FamilyForge-Setup.exe` will be SHA-256 timestamp-signed automatically.

## Internal / Company Testing (Self-Signed Certificate)
For internal team deployment where IT can trust your root cert, run:
```powershell
.\tools\create-test-cert.ps1
```
This generates `signing\certificate.pfx` + `signing\certificate-public.cer` (for importing into *Trusted Root Certification Authorities* on company PCs).
