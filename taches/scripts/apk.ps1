# Builds the phone app from dev, puts it on Google Drive and on the server (restore kit, copied by the nightly backup).
#   -SansServeur   Drive only
#   -Essai         says what it would do, does nothing
param([switch]$SansServeur, [switch]$Essai)
. (Join-Path $PSScriptRoot 'commun.ps1')
$main = if ($Essai) { Get-MainCheckout } else { Get-UpToDateMain }
$build = Join-Path $main 'build-mobile.ps1'
if ($Essai) { Invoke-Program { powershell -NoProfile -ExecutionPolicy Bypass -File $build -DryRun } 'L''essai a échoué'; exit 0 }

Say-Step 'Construction de l''APK (environ 5 minutes)'
Invoke-Program { powershell -NoProfile -ExecutionPolicy Bypass -File $build } 'L''APK n''est pas construite'

if (-not $SansServeur) {
    Say-Step 'Copie sur le serveur'
    $server = Get-Server $main
    $apk = Join-Path (Split-Path $main -Parent) 'akashic-mobile\akashic-records.apk'
    $sum = (Get-FileHash $apk -Algorithm SHA256).Hash.ToLower()
    Invoke-Program { ssh -o BatchMode=yes -o ConnectTimeout=10 $server 'test -f ~/kit-reprise/SHA256SUMS' } 'Pas de kit de reprise sur le serveur, ou serveur injoignable (l''APK est quand même sur le Drive)'
    Invoke-Program { scp -o BatchMode=yes -q $apk "${server}:kit-reprise/akashic-records.apk.part" } 'La copie a échoué (l''APK est quand même sur le Drive)'
    # Checked before it replaces the old one; the kit's list of checksums follows.
    $swap = "cd ~/kit-reprise && echo '$sum  akashic-records.apk.part' | sha256sum -c --quiet && mv akashic-records.apk.part akashic-records.apk && sed -i 's/^[0-9a-f]*  akashic-records.apk`$/$sum  akashic-records.apk/' SHA256SUMS && sha256sum -c --quiet SHA256SUMS"
    Invoke-Program { ssh -o BatchMode=yes $server $swap } 'L''APK arrivée sur le serveur ne se vérifie pas'
    Say-Ok 'APK sur le serveur (~/kit-reprise).'
}
Say-Ok 'Sur le téléphone : Drive > Akashic > akashic-records.apk > Installer.'
exit 0
