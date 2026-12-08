<#
.SYNOPSIS
  Creates an internal self-signed Authenticode .pfx at signing\certificate.pfx for company/testing use.
  Note: public users still require a commercial OV/EV certificate or Azure Trusted Signing to bypass Windows SmartScreen.
#>
param([string]$Password = "FamilyForge-Internal-Sign")
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dir = Join-Path $root 'signing'
New-Item -ItemType Directory -Force -Path $dir | Out-Null

$cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject "CN=FamilyForge (TYRO)" -CertStoreLocation "Cert:\CurrentUser\My" -NotAfter (Get-Date).AddYears(3)
$sec = ConvertTo-SecureString -String $Password -Force -AsPlainText
$pfx = Join-Path $dir 'certificate.pfx'
$cer = Join-Path $dir 'certificate-public.cer'
Export-PfxCertificate -Cert $cert -FilePath $pfx -Password $sec | Out-Null
Export-Certificate -Cert $cert -FilePath $cer | Out-Null
Set-Content (Join-Path $dir 'password.txt') $Password -Encoding UTF8 -NoNewline
Write-Host "Created $pfx and $cer (password saved to signing\password.txt)." -ForegroundColor Green
