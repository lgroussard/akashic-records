# Where everything stands: code, PC app, APK, backup, server. Reads only, changes nothing.
. (Join-Path $PSScriptRoot 'commun.ps1')
$main = Get-MainCheckout
$ErrorActionPreference = 'Continue'

Say-Step 'Code (dev)'
git -C $main fetch -q origin 2>&1 | Out-Null
Write-Host "  $(git -C $main log -1 --format='%h du %ad : %s' --date=format:'%d/%m %H:%M' dev)"
Write-Host "  À récupérer : $(git -C $main rev-list --count dev..origin/dev)   À publier : $(git -C $main rev-list --count origin/dev..dev)"

Say-Step 'Appli PC'
$dll = (Get-LiveDir $main) + 'AkashicRecords.App.dll'
if (Test-Path $dll) { Write-Host "  Construite le $((Get-Item $dll).LastWriteTime.ToString('dd/MM HH:mm'))" }
$app = Get-LiveApp $main
if ($app.Count -gt 0) { Write-Host "  Ouverte depuis le $($app[0].StartTime.ToString('dd/MM HH:mm'))" } else { Write-Host '  Fermée' }

Say-Step 'APK'
$apk = Join-Path (Split-Path $main -Parent) 'akashic-mobile\akashic-records.apk'
if (Test-Path $apk) { Write-Host "  Construite le $((Get-Item $apk).LastWriteTime.ToString('dd/MM HH:mm'))" } else { Write-Host '  Aucune' }

Say-Step 'Sauvegarde locale'
$last = Get-ChildItem (Join-Path $main '.github\data-backup') -Directory -ErrorAction SilentlyContinue | Where-Object Name -match '^\d{4}-' | Sort-Object Name | Select-Object -Last 1
Write-Host "  Dernière : $(if ($last) { $last.Name } else { 'aucune' })"

Say-Step 'Serveur'
$health = Get-HubHealth (Get-HubUrl $main)
if ($health) { Say-Ok "  Répond ($($health.status), version $($health.version))" } else { Say-Warn '  Ne répond pas (éteint, ou Tailscale coupé ?)' }
if ($health) {
    $ask = "date -r /opt/akashic-hub/AkashicRecords.Hub.dll '+  Installé le %d/%m %H:%M'; systemctl show akashic-backup.service -p Result --value | sed 's/^/  Sauvegarde de nuit : /'; df -h --output=avail / | tail -1 | sed 's/^/  Disque libre :/'"
    ssh -o BatchMode=yes -o ConnectTimeout=8 (Get-Server $main) $ask
}
exit 0
