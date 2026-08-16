# Creates (or reuses) the self-signed test-signing certificate and exports it
# under tools\certs\, which is gitignored.
#
# This exists so the MSIX can actually be installed and tested. The manifest
# Publisher is CN=RadioTranscriberTest until the real Certum certificate is
# issued, and MSIX refuses to install unsigned - so without this cert there is
# no way to exercise install, first run on a clean machine, or the open
# ONNX/DirectML question. TEST ONLY: nothing signed with it should ever leave
# the development machines.
#
# Outputs:
#   tools\certs\RadioTranscriberTest.pfx  - private key, for signing here
#   tools\certs\RadioTranscriberTest.cer  - public half, to trust on a second
#                                           machine (import to TrustedPeople)

$ErrorActionPreference = "Stop"

$subject = "CN=RadioTranscriberTest"
$outDir = Join-Path $PSScriptRoot "certs"
New-Item -ItemType Directory -Force $outDir | Out-Null

# Reuse an existing store cert with the right subject if it still has life in
# it, so repeated runs do not litter the store with near-duplicates.
$cert = Get-ChildItem Cert:\CurrentUser\My |
    Where-Object { $_.Subject -eq $subject -and $_.NotAfter -gt (Get-Date).AddDays(30) } |
    Sort-Object NotAfter -Descending | Select-Object -First 1

if ($cert) {
    "Reusing existing certificate {0} (expires {1:d})" -f $cert.Thumbprint, $cert.NotAfter
} else {
    $cert = New-SelfSignedCertificate `
        -Type Custom `
        -Subject $subject `
        -FriendlyName "dScribe test signing" `
        -KeyUsage DigitalSignature `
        -CertStoreLocation "Cert:\CurrentUser\My" `
        -NotAfter (Get-Date).AddYears(3) `
        -TextExtension @("2.5.29.37={text}1.3.6.1.5.5.7.3.3", "2.5.29.19={text}")
    "Created certificate {0}" -f $cert.Thumbprint
}

# A fixed password is fine for a certificate whose entire purpose is local
# testing; the .pfx never enters git regardless.
$password = ConvertTo-SecureString "dScribe-test-only" -AsPlainText -Force
Export-PfxCertificate -Cert $cert -FilePath (Join-Path $outDir "RadioTranscriberTest.pfx") -Password $password | Out-Null
Export-Certificate -Cert $cert -FilePath (Join-Path $outDir "RadioTranscriberTest.cer") | Out-Null

"Exported to $outDir"
"Thumbprint: $($cert.Thumbprint)"