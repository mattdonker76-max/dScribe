# Builds the MSIX and signs it with the test certificate.
#
# Run tools\make-test-cert.ps1 once first. The result installs on any machine
# that has imported tools\certs\RadioTranscriberTest.cer into its Trusted
# People store - which is the point: install, first run and clean-machine
# behaviour have to be testable before the real Certum certificate exists.
#
# TEST SIGNING ONLY. When the Certum certificate is issued, the manifest
# Publisher changes to match its subject and this script is superseded.

$ErrorActionPreference = "Stop"

$repo = Split-Path $PSScriptRoot -Parent

$cert = Get-ChildItem Cert:\CurrentUser\My |
    Where-Object { $_.Subject -eq "CN=RadioTranscriberTest" -and $_.NotAfter -gt (Get-Date) } |
    Sort-Object NotAfter -Descending | Select-Object -First 1
if (-not $cert) { throw "No test certificate. Run tools\make-test-cert.ps1 first." }

# signtool ships in the Windows SDK BuildTools package the app already
# references, so there is nothing extra to install.
$signtool = Get-ChildItem "$env:USERPROFILE\.nuget\packages\microsoft.windows.sdk.buildtools" -Recurse -Filter signtool.exe |
    Where-Object { $_.FullName -match '\\x64\\' } |
    Sort-Object FullName -Descending | Select-Object -First 1
if (-not $signtool) { throw "signtool.exe not found in the NuGet cache; restore the App project first." }

Write-Host "=== building the package ==="
dotnet publish (Join-Path $repo "src\RadioTranscriber.App\RadioTranscriber.App.csproj") `
    -c Release -r win-x64 -p:Platform=x64 `
    -p:GenerateAppxPackageOnBuild=true -p:AppxPackageSigningEnabled=false `
    --nologo -v minimal
if ($LASTEXITCODE -ne 0) { throw "publish failed" }

$msix = Get-ChildItem (Join-Path $repo "src\RadioTranscriber.App\AppPackages") -Recurse -Filter *.msix |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1

Write-Host "=== signing $($msix.Name) ==="
& $signtool.FullName sign /fd SHA256 /sha1 $cert.Thumbprint $msix.FullName
if ($LASTEXITCODE -ne 0) { throw "signing failed" }

Write-Host "=== verifying ==="
$sig = Get-AuthenticodeSignature $msix.FullName
"  status : {0}" -f $sig.Status
"  signer : {0}" -f $sig.SignerCertificate.Subject
"  package: {0}  ({1:N1} MB)" -f $msix.FullName, ($msix.Length / 1MB)

if ($sig.SignerCertificate.Subject -ne "CN=RadioTranscriberTest") { throw "signed by the wrong certificate" }

Write-Host ""
Write-Host "To install on a machine that has not trusted the cert yet:"
Write-Host "  Import-Certificate -FilePath tools\certs\RadioTranscriberTest.cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople   (elevated)"
Write-Host "  Add-AppxPackage $($msix.FullName)"