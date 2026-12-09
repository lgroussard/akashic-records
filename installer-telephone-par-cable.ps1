# Installs (or updates) the Akashic phone app over a USB cable, with adb, instead of opening the APK on the phone.
#
# Why: Google is making Android refuse apps from developers it has not verified when they are opened on the phone
# (from 30 September 2026 in a few countries, worldwide in 2027). Installing from a computer with adb stays allowed:
# this is that way, in one double-click. GUIDE-REPRISE.md, part 3.7 (« Si Android refuse l'APK »).
#
# Where things are found (the first one present wins):
#   the APK : next to this script (restore kit), else D:\workspace\akashic-mobile\akashic-records.apk (build-mobile.ps1)
#   adb     : outils-android-adb.zip next to this script (restore kit, unpacked into a temporary folder),
#             else the Android SDK (Android Studio), else adb on the PATH
#
# On the phone, once: Réglages > À propos du téléphone > Informations sur le logiciel > tap « Numéro de version »
# 7 times (developer options), then Réglages > Options de développement > « Débogage USB » on. Plug the cable, accept
# « Autoriser le débogage USB » on the phone. The app's data stays (it is an update, same signing key).
#
# Usage: double-click installer-telephone-par-cable.cmd, or .\installer-telephone-par-cable.ps1 [-Apk <file>]
param([string]$Apk)

$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot

function Find-Apk {
    if ($Apk) { return $Apk }
    foreach ($p in (Join-Path $here 'akashic-records.apk'), (Join-Path (Split-Path $here -Parent) 'akashic-mobile\akashic-records.apk')) {
        if (Test-Path $p) { return $p }
    }
    return $null
}

function Find-Adb {
    $zip = Join-Path $here 'outils-android-adb.zip'
    if (Test-Path $zip) {
        $dir = Join-Path $env:TEMP 'akashic-adb'
        if (-not (Test-Path (Join-Path $dir 'adb.exe'))) { Expand-Archive $zip -DestinationPath $dir -Force }
        return (Join-Path $dir 'adb.exe')
    }
    foreach ($sdk in $env:ANDROID_HOME, $env:ANDROID_SDK_ROOT, (Join-Path $env:LOCALAPPDATA 'Android\Sdk')) {
        if ($sdk -and (Test-Path (Join-Path $sdk 'platform-tools\adb.exe'))) { return (Join-Path $sdk 'platform-tools\adb.exe') }
    }
    $cmd = Get-Command adb -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    return $null
}

$apkPath = Find-Apk
if (-not $apkPath) { Write-Host "Pas d'APK trouvee (akashic-records.apk a cote de ce script)." -ForegroundColor Red; exit 1 }
$adb = Find-Adb
if (-not $adb) { Write-Host "Pas d'adb : il faut outils-android-adb.zip a cote de ce script (kit de reprise) ou Android Studio." -ForegroundColor Red; exit 1 }

Write-Host "APK : $apkPath ($([math]::Round((Get-Item $apkPath).Length / 1MB)) Mo, du $((Get-Item $apkPath).LastWriteTime.ToString('dd/MM/yyyy HH:mm')))"
Write-Host "adb : $adb"
Write-Host ""

# adb writes its progress on stderr: not an error here.
$ErrorActionPreference = 'Continue'
& $adb start-server *> $null
for ($try = 1; $try -le 30; $try++) {
    $lines = & $adb devices 2>$null | Select-Object -Skip 1 | Where-Object { $_.Trim() }
    $ready = @($lines | Where-Object { $_ -match "\tdevice$" })
    $waiting = @($lines | Where-Object { $_ -match "\tunauthorized$" })
    if ($ready.Count -eq 1) { break }
    if ($ready.Count -gt 1) { Write-Host "Plusieurs telephones branches : n'en garder qu'un." -ForegroundColor Red; exit 1 }
    if ($try -eq 1 -or $try % 5 -eq 0) {
        if ($waiting.Count -gt 0) { Write-Host "Sur le telephone : accepter 'Autoriser le debogage USB' (cocher 'Toujours autoriser')." -ForegroundColor Yellow }
        else { Write-Host "En attente du telephone : cable branche, 'Debogage USB' active dans les Options de developpement..." -ForegroundColor Yellow }
    }
    Start-Sleep 2
}
if ($ready.Count -ne 1) { Write-Host "Aucun telephone pret apres une minute. Verifier le cable (un cable de donnees, pas seulement de charge) et le debogage USB, puis relancer." -ForegroundColor Red; exit 1 }

Write-Host "Installation..."
$out = & $adb install -r $apkPath 2>&1 | ForEach-Object { "$_" }
$out | ForEach-Object { Write-Host "  $_" }
if ($out -match 'Success') {
    Write-Host ""
    Write-Host "Akashic est installe. Les donnees du telephone sont gardees." -ForegroundColor Green
    Write-Host "Tu peux desactiver le debogage USB maintenant."
    exit 0
}
if ($out -match 'INSTALL_FAILED_VERSION_DOWNGRADE') {
    Write-Host "Le telephone a une version d'Akashic PLUS RECENTE que cet APK : Android refuse de revenir en arriere," -ForegroundColor Red
    Write-Host "et c'est voulu (une appli plus ancienne ne saurait pas lire la base du telephone, deja passee a la version d'apres)." -ForegroundColor Red
    Write-Host "Prends l'APK le plus recent (Drive -> Akashic -> akashic-records.apk, ou build-mobile.ps1 depuis dev a jour)." -ForegroundColor Red
    Write-Host "Ne desinstalle PAS Akashic pour forcer : tu perdrais ce qui n'est que sur le telephone (GUIDE-REPRISE.md, partie 3.7)." -ForegroundColor Red
}
if ($out -match 'INSTALL_FAILED_UPDATE_INCOMPATIBLE') {
    Write-Host "Le telephone a une version signee avec une autre cle. Il faut d'abord desinstaller Akashic du telephone" -ForegroundColor Red
    Write-Host "(ses donnees reviennent du serveur ensuite), ou reconstruire l'APK avec la bonne cle (debug.keystore du kit)." -ForegroundColor Red
}
exit 1
