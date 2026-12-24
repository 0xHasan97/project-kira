# Self-signed code signing for KIRA (owner decision in PLAN.md). Exports the public cert.
param([string[]]$Files = @("publish\KIRA.exe", "publish\KIRA-Setup.exe"))
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
Set-Location $root
$cert = Get-ChildItem Cert:\CurrentUser\My | Where-Object { $_.Subject -eq "CN=KIRA Self-Signed" -and $_.HasPrivateKey } | Select-Object -First 1
if (-not $cert) {
    $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject "CN=KIRA Self-Signed" -KeyExportPolicy Exportable -KeyUsage DigitalSignature -NotAfter (Get-Date).AddYears(2)
}
Export-Certificate -Cert $cert -FilePath "publish\KIRA-selfsigned.cer" | Out-Null
foreach ($f in $Files) {
    if (Test-Path $f) {
        $sig = Set-AuthenticodeSignature -FilePath $f -Certificate $cert -HashAlgorithm SHA256
        Write-Host "$f -> $($sig.Status)"
    }
}
