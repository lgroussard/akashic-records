# Builds the "restore kit" and sends it to the server, whose nightly backup copies it onto the backup disk.
#
# Why: the backup disk held the data only. To rebuild after losing the server AND every device, you needed a new
# Windows PC, Git, .NET, GitHub access and a build first. With the kit, the disk carries everything needed to start
# again from nothing (GUIDE-REPRISE.md, partie 6):
#
#   <disque>/akashic-sauvegarde/kit/
#       LISEZ-MOI.txt              what to do, in order (written by the server's backup.sh)
#       hub-linux-x64/             the hub running on the server, ready to install (copied by the server itself,
#                                  every night: always the version that matches the data)
#       pc/                        what this script sends:
#           appli-pc-win-x64.zip     the Windows app, self-contained (no .NET to install): unzip, run AkashicRecords.App.exe
#           akashic-records.apk      the phone app (the latest one built by build-mobile.ps1)
#           debug.keystore           the APK signing key (without it, no update of the phone app installs over the old one)
#           installer-telephone-par-cable.cmd/.ps1, outils-android-adb.zip
#                                    the phone app installed from a PC over USB (adb), if Android refuses to open the APK
#           akashic-records.bundle   the whole source code with its history (git clone akashic-records.bundle)
#           GUIDE-REPRISE.md, README.md
#           CONTENU.txt              versions, dates, sizes; SHA256SUMS: the fingerprint of each file
#
# The kit lands on the server in ~/kit-reprise (the SSH user's home, no sudo needed); it replaces the previous one only
# once it has arrived whole and its fingerprints match. The next nightly backup puts it on the disk.
#
# Usage, from the repo root (or build-restore-kit.cmd, which needs no execution-policy change):
#   .\build-restore-kit.ps1                       # build, then send to the server of this PC's app (config\sync.json)
#   .\build-restore-kit.ps1 -Server 192.168.1.200 # another address
#   .\build-restore-kit.ps1 -NoSend               # build only (in D:\workspace\akashic-kit\pc)
#   .\build-restore-kit.ps1 -AllowPartial         # even from a tree missing commits of dev (to avoid)
#
# Run it again after a big change (new phone app, new PC app): the kit on the disk is the one last sent.
# It never touches the running app, its bin\ folder or its data: the PC app is published in Release, elsewhere.

param(
    [string]$Server,
    [string]$User = 'lgroussard',
    [string]$OutDir = (Join-Path (Split-Path $PSScriptRoot -Parent) 'akashic-kit'),
    [string]$Apk = (Join-Path (Split-Path $PSScriptRoot -Parent) 'akashic-mobile\akashic-records.apk'),
    [switch]$NoSend,
    [switch]$AllowPartial
)

$ErrorActionPreference = 'Stop'
$repo = $PSScriptRoot
$dotnet = 'C:\Program Files\dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) { $dotnet = 'dotnet' }
$kit = Join-Path $OutDir 'pc'
$remote = 'kit-reprise'   # in the SSH user's home on the server

function Step($text) { Write-Host "== $text ==" -ForegroundColor Cyan }

# ---- The server's address: the one this PC's app is paired with ----------------------------------------------
if (-not $NoSend -and -not $Server) {
    # The live app runs from the main checkout; a worktree has no config of its own.
    $candidates = @(
        (Join-Path $repo 'src\AkashicRecords.App\bin\Debug\net8.0-windows\config\sync.json'),
        (Join-Path (Split-Path $repo -Parent) 'akashic-records\src\AkashicRecords.App\bin\Debug\net8.0-windows\config\sync.json')
    )
    foreach ($c in $candidates) {
        if (Test-Path $c) {
            $url = (Get-Content $c -Raw | ConvertFrom-Json).HubUrl
            if ($url) { $Server = ([Uri]$url).Host; break }
        }
    }
    if (-not $Server) { throw "Adresse du serveur inconnue (appli pas appairee ?) : relance avec -Server <adresse>, ou -NoSend." }
}

# ---- Never a kit missing someone's work (same rule as build-mobile.ps1) ----------------------------------------
if (-not $AllowPartial) {
    $ErrorActionPreference = 'Continue'
    $null = git -C $repo fetch -q origin 2>&1
    $ErrorActionPreference = 'Stop'
    $missing = @()
    foreach ($ref in 'origin/dev', 'dev') {
        git -C $repo rev-parse -q --verify $ref *> $null
        if ($LASTEXITCODE -ne 0) { continue }
        git -C $repo merge-base --is-ancestor $ref HEAD
        if ($LASTEXITCODE -ne 0) { $missing += $ref }
    }
    if ($missing.Count -gt 0) {
        Write-Host "Ce dossier n'a pas tout : il manque des commits de $($missing -join ' et '). Fusionne-les d'abord." -ForegroundColor Red
        Write-Host "Kit non construit (-AllowPartial pour passer outre, a eviter)." -ForegroundColor Red
        exit 1
    }
}
$commit = (git -C $repo log -1 --format='%h %cs %s').Trim()

# ---- The signing key: the one the phone's app was signed with (same check as build-mobile.ps1) -----------------
# A kit with a missing or different debug.keystore could not rebuild an APK that installs over the phone's app.
$key = Join-Path $env:USERPROFILE '.android\debug.keystore'
$keyBackup = $null
foreach ($root in @((Get-PSDrive -PSProvider FileSystem | ForEach-Object { $_.Root }) + $env:USERPROFILE)) {
    foreach ($name in 'Mon Drive', 'My Drive') {
        $p = Join-Path $root "$name\Akashic\cle-signature\debug.keystore"
        if (-not $keyBackup -and (Test-Path $p)) { $keyBackup = $p }
    }
}
if (-not (Test-Path $key)) {
    Write-Host "Cle de signature introuvable ($key) : remets la copie du Drive (Akashic\cle-signature\debug.keystore). Kit non construit." -ForegroundColor Red
    exit 1
}
if ($keyBackup -and (Get-FileHash $key -Algorithm SHA256).Hash -ne (Get-FileHash $keyBackup -Algorithm SHA256).Hash) {
    Write-Host "La cle de signature de ce PC ($key) n'est pas celle du Drive ($keyBackup) : remets celle du Drive. Kit non construit." -ForegroundColor Red
    exit 1
}
if (-not $keyBackup) { Write-Host "Cle de signature : pas de copie sur le Drive pour comparer." -ForegroundColor Yellow }

if (Test-Path $kit) { Remove-Item $kit -Recurse -Force }
New-Item -ItemType Directory -Force $kit | Out-Null

# ---- 1. The Windows app, self-contained ------------------------------------------------------------------------
Step "Appli PC (Windows, autonome)"
$publish = Join-Path $OutDir 'appli-pc-win-x64'
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
& $dotnet publish (Join-Path $repo 'src\AkashicRecords.App\AkashicRecords.App.csproj') -c Release -r win-x64 `
    --self-contained true -o $publish -nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet publish de l'appli PC a echoue" }
# A fresh publish holds no data, but be sure: the kit must never carry this PC's data or settings.
foreach ($d in 'data', 'media', 'music', 'config', 'books', 'references', 'backups', 'tools') {
    Remove-Item (Join-Path $publish $d) -Recurse -Force -ErrorAction SilentlyContinue
}
Compress-Archive -Path (Join-Path $publish '*') -DestinationPath (Join-Path $kit 'appli-pc-win-x64.zip') -CompressionLevel Optimal
Remove-Item $publish -Recurse -Force

# ---- 2. The phone app and its signing key ------------------------------------------------------------------------
Step "Appli telephone + cle de signature"
$apkNote = 'absente'
if (Test-Path $Apk) {
    Copy-Item $Apk (Join-Path $kit 'akashic-records.apk')
    $apkTime = (Get-Item $Apk).LastWriteTime
    $apkNote = "construite le $($apkTime.ToString('yyyy-MM-dd HH:mm'))"
    # An APK older than the last change of the phone app's code: say so (build-mobile.ps1 makes a new one).
    $lastAndroid = git -C $repo log -1 --format=%ct -- android
    if ($lastAndroid -and [DateTimeOffset]::FromUnixTimeSeconds([long]$lastAndroid).LocalDateTime -gt $apkTime) {
        Write-Host "  L'APK date d'avant le dernier changement du code du telephone : lance build-mobile.ps1 puis ce script pour un kit a jour." -ForegroundColor Yellow
        $apkNote += ' (plus ancienne que le dernier changement du code du telephone)'
    }
} else {
    Write-Host "  Pas d'APK ($Apk) : lance build-mobile.ps1 d'abord. Le kit part sans." -ForegroundColor Yellow
}
Copy-Item $key (Join-Path $kit 'debug.keystore')   # checked above: present, and the same as on Drive
# Plan B if Android refuses to open the APK on the phone (developer verification, 2026-2027): install it from a
# Windows PC over a USB cable with adb, which stays allowed. The script, and adb itself (Android SDK platform-tools,
# ~5 MB) so no Android Studio is needed. GUIDE-REPRISE.md, part 3.7.
foreach ($f in 'installer-telephone-par-cable.cmd', 'installer-telephone-par-cable.ps1') { Copy-Item (Join-Path $repo $f) $kit }
$sdk = @($env:ANDROID_HOME, $env:ANDROID_SDK_ROOT, (Join-Path $env:LOCALAPPDATA 'Android\Sdk')) |
    Where-Object { $_ -and (Test-Path (Join-Path $_ 'platform-tools\adb.exe')) } | Select-Object -First 1
if ($sdk) {
    $pt = Join-Path $sdk 'platform-tools'
    $adbFiles = 'adb.exe', 'AdbWinApi.dll', 'AdbWinUsbApi.dll', 'libwinpthread-1.dll', 'NOTICE.txt', 'source.properties' |
        ForEach-Object { Join-Path $pt $_ } | Where-Object { Test-Path $_ }
    Compress-Archive -Path $adbFiles -DestinationPath (Join-Path $kit 'outils-android-adb.zip') -CompressionLevel Optimal
} else { Write-Host "  adb introuvable (Android SDK) : le kit part sans outils-android-adb.zip." -ForegroundColor Yellow }

# ---- 3. The source code, whole ---------------------------------------------------------------------------------
Step "Code source (git bundle)"
$bundle = Join-Path $kit 'akashic-records.bundle'
# git writes its progress on stderr, which Windows PowerShell 5.1 turns into an error under 'Stop': not here.
$ErrorActionPreference = 'Continue'
git -C $repo bundle create $bundle --branches --tags 2>&1 | Out-Null
$created = $LASTEXITCODE
git -C $repo bundle verify $bundle 2>&1 | Out-Null
$verified = $LASTEXITCODE
$ErrorActionPreference = 'Stop'
if ($created -ne 0) { throw "git bundle a echoue" }
if ($verified -ne 0) { throw "le bundle ne se verifie pas" }

foreach ($f in 'GUIDE-REPRISE.md', 'README.md') { Copy-Item (Join-Path $repo $f) $kit }

# ---- 4. What is in it -------------------------------------------------------------------------------------------
$files = Get-ChildItem $kit -File | Sort-Object Name
$sums = foreach ($f in $files) { "$((Get-FileHash $f.FullName -Algorithm SHA256).Hash.ToLower())  $($f.Name)" }
[IO.File]::WriteAllText((Join-Path $kit 'SHA256SUMS'), (($sums -join "`n") + "`n"))
$lines = @(
    "Kit de reprise Akashic, fait le $(Get-Date -Format 'yyyy-MM-dd HH:mm') sur $env:COMPUTERNAME",
    "Code : $commit (branche dev)",
    "APK : $apkNote",
    '',
    'Fichiers :'
) + ($files | ForEach-Object { '  {0,-26} {1,8:N1} Mo' -f $_.Name, ($_.Length / 1MB) }) + @(
    '',
    'appli-pc-win-x64.zip   : decompresser n''importe ou, lancer AkashicRecords.App.exe (rien a installer).',
    '                         Ses donnees se rangent a cote de lui. Reglages -> Synchronisation pour le relier au serveur.',
    'akashic-records.apk    : l''appli du telephone. La copier sur le telephone et l''ouvrir pour l''installer.',
    '                         Si Android refuse de l''ouvrir : installer-telephone-par-cable.cmd sur un PC Windows, telephone',
    '                         branche en USB (outils-android-adb.zip y sert ; GUIDE-REPRISE.md, partie 3.7).',
    'debug.keystore         : a remettre dans C:\Users\<toi>\.android\ AVANT de reconstruire l''APK (GUIDE-REPRISE.md, partie 3.5).',
    'akashic-records.bundle : tout le code. git clone akashic-records.bundle akashic-records ; cd akashic-records ; git switch dev',
    'SHA256SUMS             : verifier les fichiers : sha256sum -c SHA256SUMS (Linux) ; Get-FileHash (Windows).'
)
[IO.File]::WriteAllText((Join-Path $kit 'CONTENU.txt'), (($lines -join "`r`n") + "`r`n"))
$total = ($files | Measure-Object Length -Sum).Sum / 1MB
Write-Host ("Kit pret : {0} ({1:N0} Mo)" -f $kit, $total) -ForegroundColor Green

if ($NoSend) { exit 0 }

# ---- 5. To the server: in a side folder, swapped in only once whole and checked -----------------------------------
$target = "$User@$Server"
Step "Envoi vers ${target}:~/$remote"
ssh -o BatchMode=yes -o ConnectTimeout=10 $target "rm -rf ~/$remote.part && mkdir -p ~/$remote.part"
if ($LASTEXITCODE -ne 0) { throw "Connexion SSH a $target impossible (cle SSH de ce PC pas autorisee sur le serveur ?)." }
scp -o BatchMode=yes -q (Get-ChildItem $kit -File).FullName "${target}:$remote.part/"
if ($LASTEXITCODE -ne 0) { throw "La copie vers le serveur a echoue : le kit precedent est garde." }
$swap = "cd ~/$remote.part && sha256sum -c --quiet SHA256SUMS && cd ~ && rm -rf ~/$remote.old && " +
        "{ [ ! -d ~/$remote ] || mv ~/$remote ~/$remote.old; } && mv ~/$remote.part ~/$remote && rm -rf ~/$remote.old && " +
        "chmod -R go+rX ~/$remote && du -sh ~/$remote"
ssh -o BatchMode=yes $target $swap
if ($LASTEXITCODE -ne 0) { throw "Le kit arrive sur le serveur ne se verifie pas : le precedent est garde (~/$remote)." }
Write-Host "Kit sur le serveur. La prochaine sauvegarde de nuit le copie sur le disque (akashic-sauvegarde/kit/pc)." -ForegroundColor Green
