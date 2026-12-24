# KIRA CI smoke: build, run smoke suites, publish single file, refresh SHA256SUMS.
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
Set-Location $root
$env:PATH += ";C:\Program Files\dotnet"

dotnet build project-kira.slnx -c Release -v m
if ($LASTEXITCODE -ne 0) { throw "build failed" }
foreach ($suite in @("P1Smoke", "P2Smoke", "P3Smoke")) {
    dotnet run --project "tools/$suite/$suite.csproj" -c Release
    if ($LASTEXITCODE -ne 0) { throw "$suite failed" }
}
dotnet publish src/Kira.App/Kira.App.csproj -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish
if ($LASTEXITCODE -ne 0) { throw "publish failed" }
$hash = (Get-FileHash publish/KIRA.exe -Algorithm SHA256).Hash
"$hash  KIRA.exe" | Set-Content -Encoding ASCII publish/SHA256SUMS
Write-Host "CI smoke passed. KIRA.exe SHA256=$hash"
