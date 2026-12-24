$ErrorActionPreference = 'Continue'
$dir = 'D:\1. Ai\Ai sub\project-kira\src\Kira.App\bin\Release\net10.0-windows10.0.22621.0'
Set-Location $dir
Get-Process KIRA,nyx,ItachiSpatial -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 2
$p = Start-Process -FilePath "$dir\KIRA.exe" -PassThru
Start-Sleep -Seconds 12
$procs = Get-Process | Where-Object { $_.ProcessName -match 'KIRA|nyx|Itachi' }
Write-Host "=== PROCESSES ==="
$procs | Select-Object ProcessName,Id | Format-Table -AutoSize
Write-Host "=== BRIDGE ==="
$bp = "$env:APPDATA\KIRA\bar-bridge.json"
if (Test-Path $bp) { Get-Content $bp } else { Write-Host "no bridge file" }
Write-Host "=== KIRA EXITED? ==="
if ($p.HasExited) { Write-Host "KIRA exited with code $($p.ExitCode)" } else { Write-Host "KIRA still running" }
# try POST
if (Test-Path $bp) {
  $j = Get-Content $bp | ConvertFrom-Json
  $h = @{ Authorization = "Bearer $($j.token)" }
  try {
    $r = Invoke-RestMethod -Uri "http://127.0.0.1:$($j.port)/run" -Method POST -Headers $h -Body '{"goal":"say hi"}' -ContentType 'application/json' -TimeoutSec 30
    Write-Host "=== BRIDGE REPLY ==="
    $r | ConvertTo-Json
  } catch { Write-Host "POST failed: $($_.Exception.Message)" }
}
# leave running; user can stop
Write-Host "done"