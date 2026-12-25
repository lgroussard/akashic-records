# Builds the Android APK (and, on request, packs the current desktop data for the phone).
#
# Local output (by default D:\workspace\akashic-mobile\):
#   akashic-records.apk          -> to install on the phone
#   akashic-data-<date>.zip      -> only with -WithData: data\akashic.db + media\ (dated copies stay on the PC)
#
# Google Drive (automatic once "Google Drive for desktop" is installed):
#   <Mon Drive>\Akashic\akashic-records.apk
#   <Mon Drive>\Akashic\akashic-data-latest.zip   -> only with -WithData; replaced at each run, no pile-up
#   <Mon Drive>\Akashic\cle-signature\debug.keystore -> backup of the APK signing key (copied once)
#   The phone menu path is printed at the end.
#
# Usage, from the repo root (or double-click build-mobile.cmd):
#   .\build-mobile.ps1                  # APK (+ Drive if found)
#   .\build-mobile.ps1 -WithData        # APK + the old dump of the PC's data (never for a phone linked to the hub)
#   .\build-mobile.ps1 -SkipApk -WithData   # data dump only
#   .\build-mobile.ps1 -NoDrive         # do not copy to Google Drive
#   .\build-mobile.ps1 -DriveDir "G:\Mon Drive\Autre"   # Drive folder chosen by hand
#   .\build-mobile.ps1 -OutDir D:\autre\dossier
#   .\build-mobile.ps1 -AllowPartial    # APK even from a tree missing commits of dev (to avoid)
#   .\build-mobile.ps1 -DryRun          # says what it would do (Java found, Drive folder, steps), does nothing
#   -SkipData is still accepted (it was needed before the dump became opt-in): it changes nothing now.
#
# Java: JAVA_HOME if set, else the one bundled with Android Studio (jbr), else java on the PATH.
# The data dump reads the desktop data, never modifies or deletes it. If the desktop app is running it
# stops, because its database may not be written to disk yet.

param(
    [string]$OutDir = (Join-Path (Split-Path $PSScriptRoot -Parent) 'akashic-mobile'),
    [string]$DriveDir,
    [switch]$NoDrive,
    [switch]$SkipApk,
    [switch]$WithData,     # also the dump of the PC's data (opt-in since December 2026)
    [switch]$SkipData,     # no-op, kept so old habits and shortcuts still work
    [switch]$AllowPartial, # build the APK even from a tree missing commits of dev (not recommended)
    [switch]$DryRun        # print the plan and stop
)

$ErrorActionPreference = 'Stop'
$repo = $PSScriptRoot
$android = Join-Path $repo 'android'
$desktopOut = Join-Path $repo 'src\AkashicRecords.App\bin\Debug\net8.0-windows'

if ($SkipData) { Write-Host "-SkipData n'est plus necessaire : les donnees ne sont faites qu'avec -WithData." -ForegroundColor DarkGray }
if ($SkipApk -and -not $WithData) {
    Write-Host "Rien a faire : -SkipApk sans -WithData (pour le paquet des donnees seul : -SkipApk -WithData)." -ForegroundColor Yellow
    exit 0
}

# ---- Java ---------------------------------------------------------------------
# Gradle needs a JDK 17+. JAVA_HOME wins; otherwise the JDK Android Studio ships (jbr) is enough, no separate install.
function Find-Java {
    if ($env:JAVA_HOME -and (Test-Path (Join-Path $env:JAVA_HOME 'bin\java.exe'))) { return @{ Home = $env:JAVA_HOME.TrimEnd('\'); From = 'JAVA_HOME' } }
    $candidates = @(
        (Join-Path $env:ProgramFiles 'Android\Android Studio\jbr'),
        (Join-Path $env:ProgramFiles 'Android\Android Studio\jre'),
        (Join-Path $env:LOCALAPPDATA 'Programs\Android Studio\jbr')
    )
    # JetBrains Toolbox installs: ...\Toolbox\apps\AndroidStudio\ch-0\<version>\jbr (the newest first).
    $toolbox = Join-Path $env:LOCALAPPDATA 'JetBrains\Toolbox\apps\AndroidStudio'
    if (Test-Path $toolbox) {
        $candidates += Get-ChildItem $toolbox -Recurse -Depth 3 -Directory -Filter jbr -ErrorAction SilentlyContinue |
            Sort-Object FullName -Descending | ForEach-Object { $_.FullName }
    }
    foreach ($c in $candidates) {
        if ($c -and (Test-Path (Join-Path $c 'bin\java.exe'))) { return @{ Home = $c; From = "Android Studio ($c)" } }
    }
    $onPath = Get-Command java.exe -ErrorAction SilentlyContinue
    if ($onPath) { return @{ Home = $null; From = "PATH ($($onPath.Source))" } }
    return $null
}

$java = $null
if (-not $SkipApk) {
    $java = Find-Java
    if (-not $java) {
        Write-Host "Java introuvable : installe Android Studio (il apporte le sien), ou regle JAVA_HOME vers un JDK 17." -ForegroundColor Red
        exit 1
    }
}

# ---- Never an APK missing someone's work --------------------------------------
# There is only one APK on the phone and on Drive: built from a tree that lacks commits of dev (published, or
# merged into the local dev of the main checkout but not pushed yet), it silently removes them from the phone.
# So the tree built must hold both origin/dev and the local dev; and the local dev must be pushed.
if (-not $SkipApk -and -not $AllowPartial) {
    if (-not $DryRun) { $null = git -C $repo fetch -q origin 2>$null }
    $missing = @()
    foreach ($ref in 'origin/dev', 'dev') {
        git -C $repo rev-parse -q --verify $ref *> $null
        if ($LASTEXITCODE -ne 0) { continue }
        git -C $repo merge-base --is-ancestor $ref HEAD
        if ($LASTEXITCODE -ne 0) { $missing += $ref }
    }
    $unpushed = @(git -C $repo log --oneline origin/dev..dev 2>$null)
    if ($missing.Count -gt 0 -or $unpushed.Count -gt 0) {
        if ($missing.Count -gt 0) { Write-Host "Ce dossier n'a pas tout : il manque des commits de $($missing -join ' et '). Fusionne-les d'abord (git merge origin/dev / dev)." -ForegroundColor Red }
        if ($unpushed.Count -gt 0) { Write-Host "Le dev local a $($unpushed.Count) commits pas encore publies : git push origin dev d'abord, sinon la prochaine APK faite ailleurs les perdra." -ForegroundColor Red }
        Write-Host "APK non construite (-AllowPartial pour passer outre, a eviter)." -ForegroundColor Red
        if (-not $DryRun) { exit 1 }
    }
}

if (-not $DryRun) { New-Item -ItemType Directory -Force $OutDir | Out-Null }

# ---- Google Drive folder ----------------------------------------------------
# Google Drive for desktop: "stream" mode mounts a drive letter (G: by default) holding
# "Mon Drive" / "My Drive"; "mirror" mode puts that folder in the user profile.
function Find-DriveFolder {
    $roots = @((Get-PSDrive -PSProvider FileSystem | ForEach-Object { $_.Root }) + $env:USERPROFILE)
    foreach ($root in $roots) {
        foreach ($name in 'Mon Drive', 'My Drive') {
            $p = Join-Path $root $name
            if (Test-Path $p) { return (Join-Path $p 'Akashic') }
        }
    }
    return $null
}

$drive = $null
if (-not $NoDrive) {
    $drive = if ($DriveDir) { $DriveDir } else { Find-DriveFolder }
    if ($drive) {
        if (-not $DryRun) { New-Item -ItemType Directory -Force $drive | Out-Null }
        Write-Host "Google Drive : $drive" -ForegroundColor Cyan
    }
    else {
        Write-Host "Google Drive introuvable (Google Drive for desktop pas installe ?) : sortie locale seulement." -ForegroundColor Yellow
    }
}

# ---- Signing key: the one every installed APK was signed with ----------------------------------------------
# The phone only accepts an update signed with the same key. A missing ~/.android/debug.keystore makes Gradle
# create a NEW key silently; a different one gives an APK the phone refuses (or that must be uninstalled first,
# with its data). So: stop if the key is missing, or if its fingerprint differs from the copy kept on Drive.
if (-not $SkipApk) {
    $key = Join-Path $env:USERPROFILE '.android\debug.keystore'
    $keyBackup = if ($drive) { Join-Path $drive 'cle-signature\debug.keystore' } else { $null }
    $keyProblem = $null
    if (-not (Test-Path $key)) {
        $keyProblem = "Cle de signature introuvable ($key). Remets la copie du Drive (cle-signature\debug.keystore) ou du kit de reprise a cet endroit (GUIDE-REPRISE.md, partie 3.5)."
    } elseif ($keyBackup -and (Test-Path $keyBackup) -and (Get-FileHash $key -Algorithm SHA256).Hash -ne (Get-FileHash $keyBackup -Algorithm SHA256).Hash) {
        $keyProblem = "La cle de signature de ce PC ($key) n'est pas celle du Drive ($keyBackup) : l'APK ne s'installerait pas par-dessus l'appli du telephone. Remets la cle du Drive a la place."
    } elseif (-not $keyBackup -or -not (Test-Path $keyBackup)) {
        Write-Host "Cle de signature : pas de copie sur le Drive pour comparer (elle y sera copiee apres le build si le Drive est la)." -ForegroundColor Yellow
    } else {
        Write-Host "Cle de signature : la meme que celle du Drive." -ForegroundColor DarkGray
    }
    if ($keyProblem) {
        Write-Host $keyProblem -ForegroundColor Red
        if (-not $DryRun) { exit 1 }
    }
}

# ---- Dry run: the plan, nothing done --------------------------------------------
if ($DryRun) {
    Write-Host "== Essai (-DryRun) : rien n'est construit ni copie ==" -ForegroundColor Cyan
    if (-not $SkipApk) {
        Write-Host "  Java : $($java.From)"
        Write-Host "  APK : gradlew assembleRelease -> $(Join-Path $OutDir 'akashic-records.apk')$(if ($drive) { ' + Drive' })"
    }
    if ($WithData) { Write-Host "  Donnees du PC : $(Join-Path $desktopOut 'data') (+ media) -> akashic-data-<date>.zip$(if ($drive) { ' + Drive (akashic-data-latest.zip)' })" }
    else { Write-Host "  Donnees du PC : non (ajoute -WithData pour les faire)" }
    exit 0
}

# ---- Java for Gradle ------------------------------------------------------------
if ($java -and $java.Home) {
    $env:JAVA_HOME = $java.Home
    Write-Host "Java : $($java.From)" -ForegroundColor DarkGray
}

# ---- APK -------------------------------------------------------------------
if (-not $SkipApk) {
    Write-Host "== Build de l'APK ==" -ForegroundColor Cyan

    # Gradle fails with "Unable to establish loopback connection" when its temp dir is under the
    # user profile in some shells; a temp dir inside android\.gradle (gitignored) avoids it.
    $tmp = Join-Path $android '.gradle\tmp'
    New-Item -ItemType Directory -Force $tmp | Out-Null
    $env:TEMP = $tmp
    $env:TMP = $tmp
    $env:JAVA_TOOL_OPTIONS = "-Djdk.net.unixdomain.tmpdir=$tmp -Djava.io.tmpdir=$tmp"

    Push-Location $android
    try {
        # Release, not debug: a debuggable build runs Compose several times slower (cold start measured
        # at 0.9 s against 0.3 s, section switches twice as slow). It is signed with the same key as the
        # debug builds installed before (see app/build.gradle.kts), so it updates the app in place.
        # Gradle writes notes on stderr ("Picked up JAVA_TOOL_OPTIONS"): with 'Stop', PowerShell 5.1 took them for a
        # failure as soon as the output was redirected. Only the exit code counts.
        $ErrorActionPreference = 'Continue'
        & .\gradlew.bat assembleRelease --console=plain
        $ErrorActionPreference = 'Stop'
        if ($LASTEXITCODE -ne 0) { throw "Echec du build Gradle (code $LASTEXITCODE)." }
    }
    finally {
        Pop-Location
    }

    $apk = Join-Path $android 'app\build\outputs\apk\release\app-release.apk'
    Copy-Item $apk (Join-Path $OutDir 'akashic-records.apk') -Force
    Write-Host "APK : $(Join-Path $OutDir 'akashic-records.apk')" -ForegroundColor Green

    if ($drive) {
        Copy-Item $apk (Join-Path $drive 'akashic-records.apk') -Force
        Write-Host "APK -> Drive" -ForegroundColor Green

        # The phone only accepts an update signed with the same key. Keep a copy of it, once:
        # an existing backup is never overwritten.
        $key = Join-Path $env:USERPROFILE '.android\debug.keystore'
        $keyDir = Join-Path $drive 'cle-signature'
        $keyBackup = Join-Path $keyDir 'debug.keystore'
        if ((Test-Path $key) -and -not (Test-Path $keyBackup)) {
            New-Item -ItemType Directory -Force $keyDir | Out-Null
            Copy-Item $key $keyBackup
            Write-Host "Cle de signature sauvegardee : $keyBackup" -ForegroundColor Green
        }
    }
}

# ---- Data dump -------------------------------------------------------------
if ($WithData) {
    Write-Host "== Dump des donnees du PC ==" -ForegroundColor Cyan

    if (Get-Process -Name 'AkashicRecords.App' -ErrorAction SilentlyContinue) {
        throw "L'app Akashic tourne sur le PC : quitte-la (icone de la barre des taches -> Exit) puis relance le script."
    }

    $db = Join-Path $desktopOut 'data\akashic.db'
    if (-not (Test-Path $db)) { throw "Base introuvable : $db" }

    # Zipped straight from the desktop folders (read only, nothing copied or deleted there).
    # The app being closed, data\ holds a complete akashic.db.
    $paths = @(Join-Path $desktopOut 'data')
    $media = Join-Path $desktopOut 'media'
    if (Test-Path $media) { $paths += $media }

    # Timestamped name: never overwrites an earlier dump.
    $zip = Join-Path $OutDir ("akashic-data-" + (Get-Date -Format 'yyyy-MM-dd_HH-mm-ss') + ".zip")
    Compress-Archive -Path $paths -DestinationPath $zip -CompressionLevel Optimal

    $mb = [math]::Round((Get-Item $zip).Length / 1MB, 1)
    Write-Host "Donnees : $zip ($mb Mo)" -ForegroundColor Green

    if ($drive) {
        # Single replaced file on Drive; the dated history stays on the PC.
        Copy-Item $zip (Join-Path $drive 'akashic-data-latest.zip') -Force
        Write-Host "Donnees -> Drive (akashic-data-latest.zip)" -ForegroundColor Green
    }
}

# ---- What to do on the phone (the app's real menu names) ----------------------
Write-Host ""
Write-Host "Sur le telephone :" -ForegroundColor Cyan
$n = 1
if (-not $SkipApk) {
    if ($drive) { Write-Host "  $n. App Google Drive -> dossier Akashic -> akashic-records.apk -> Installer (une mise a jour garde les donnees)" }
    else {
        Write-Host "  $n. Copier $(Join-Path $OutDir 'akashic-records.apk') sur le telephone (cable USB, dossier Download)"
        $n++
        Write-Host "  $n. L'ouvrir depuis l'app Fichiers -> Installer (autoriser l'installation la premiere fois)"
    }
    $n++
}
if ($WithData) {
    $from = if ($drive) { "Drive -> Akashic -> akashic-data-latest.zip" } else { "le fichier akashic-data-....zip copie dans Download" }
    Write-Host "  $n. Dans Akashic : Plus (barre du bas) -> Reglages -> Importer les donnees du PC -> Choisir un fichier... -> $from -> Remplacer"
    Write-Host "     (jamais sur un telephone relie au serveur : l'import remplace ses donnees ; la synchro les lui apporte deja)"
}
elseif (-not $SkipApk) {
    Write-Host "  $n. Ouvrir Akashic : un telephone relie au serveur recoit ses donnees tout seul (Plus -> Reglages -> Synchronisation)"
}
