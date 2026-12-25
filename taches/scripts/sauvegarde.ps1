# Backs up the PC app's data (database, pictures, settings, books; music as one mirror). Keeps the 3 newest copies.
. (Join-Path $PSScriptRoot 'commun.ps1')
$main = Get-MainCheckout
Say-Step 'Sauvegarde des données du PC'
Invoke-Program { powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $main '.github\rules\backup-data.ps1') } 'La sauvegarde a échoué'
exit 0
