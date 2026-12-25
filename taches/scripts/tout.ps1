# Everything, in order: tests, phone app, PC app, server. Stops at the first failure.
#   -Oui             closes the PC app without asking (an AI only passes it after the user said yes)
#   -SansInstaller   server: build and send only (see serveur.ps1)
param([switch]$Oui, [switch]$SansInstaller)
. (Join-Path $PSScriptRoot 'commun.ps1')
if (-not (Confirm-Task 'Tout reconstruire (tests, APK, appli PC, serveur) ? Akashic sera fermé puis relancé sur le PC.' $Oui)) { Say-Warn 'Rien fait.'; exit 2 }
$null = Get-UpToDateMain
$serverOptions = @(); if ($SansInstaller) { $serverOptions += '-SansInstaller' }
# The tests of the main checkout: it is the code that gets delivered.
$scripts = Join-Path (Get-MainCheckout) 'taches\scripts'
Invoke-Program { powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $scripts 'tests.ps1') } 'Tests en échec : rien n''est livré'
Invoke-Program { powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $scripts 'apk.ps1') } 'Arrêt à l''APK'
Invoke-Program { powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $scripts 'pc.ps1') -Oui } 'Arrêt à l''appli PC'
Invoke-Program { powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $scripts 'serveur.ps1') @serverOptions } 'Arrêt au serveur'
Say-Ok "`nTout est à jour."
exit 0
