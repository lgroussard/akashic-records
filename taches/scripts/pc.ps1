# Rebuilds the PC app from dev and starts it again: backup, close, build, start.
#   -Oui   closes the app without asking (an AI only passes it after the user said yes, each time)
param([switch]$Oui)
. (Join-Path $PSScriptRoot 'commun.ps1')
$main = Get-UpToDateMain
$live = Get-LiveDir $main
$exe = $live + 'AkashicRecords.App.exe'

# Pictures or captures being worked on would be lost with the app.
try { $queue = Invoke-RestMethod http://127.0.0.1:8188/queue -TimeoutSec 3 } catch { $queue = $null }
if ($queue -and (@($queue.queue_running).Count + @($queue.queue_pending).Count) -gt 0) { Stop-Task "Un travail d'IA est en cours (image ou captures) : attends qu'il finisse, puis relance." }

$app = Get-LiveApp $main
if ($app.Count -gt 0 -and -not (Confirm-Task 'Akashic est ouvert. Le fermer pour le reconstruire ?' $Oui)) { Say-Warn 'Rien fait.'; exit 2 }

Say-Step 'Sauvegarde'
Invoke-Program { powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $main '.github\rules\backup-data.ps1') | Select-Object -Last 1 } 'La sauvegarde a échoué : je ne touche pas à l''appli'

foreach ($p in (Get-LiveApp $main)) {
    $null = $p.CloseMainWindow()
    if (-not $p.WaitForExit(15000)) { Stop-Process -Id $p.Id -Force; $null = $p.WaitForExit(5000) }
    Write-Host 'Akashic fermé.'
}

Say-Step 'Construction'
$ErrorActionPreference = 'Continue'
dotnet build (Join-Path $main 'src\AkashicRecords.App') -c Debug -v q -nologo
$code = $LASTEXITCODE
if ($code -ne 0) { Write-Host "La construction a échoué (code $code). Je relance l'appli telle quelle." -ForegroundColor Red }

if (Test-Path $exe) {
    $new = Start-Process $exe -WorkingDirectory $live -PassThru
    Start-Sleep 6
    if ($new.HasExited) { Stop-Task "Akashic s'est refermé tout seul au démarrage." }
    if ($code -eq 0) { Say-Ok 'Appli PC reconstruite et relancée.' }
}
exit $code
