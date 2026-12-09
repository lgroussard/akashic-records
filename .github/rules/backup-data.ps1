# Local backup of Akashic's data (the one backup script: before any build/clean, and by hand).
# Usage: powershell -ExecutionPolicy Bypass -File .github/rules/backup-data.ps1 [-AppDir <folder>] [-Destination <folder>] [-Keep 1..3]
#
# Copies data\, media\, config\, books\, references\ of the app folder (default: this repo's bin output, the one the
# PC app runs from) into a dated folder under .github\data-backup\ (or -Destination), so a clean build can never
# destroy user data. media\ holds the imported images (journal photos, covers, archive): the database only keeps
# their paths. books\ and references\ hold the books and reference images synced from the phone.
#
# The database is copied with SQLite's own online backup (the app may be running: a plain file copy of a live
# database can be torn, or miss what is still in its -wal file). If SQLite cannot be loaded, it falls back to a
# plain copy and says so.
#
# Only the 3 newest dated copies are kept (the user wants no more than 3: the disk is nearly full); -Keep can lower
# that, never raise it. music\ (16 GB) is not copied again each time: it is kept as ONE copy, <destination>\music,
# brought up to date on each run (new and changed files only). A file deleted from the app's music folder stays in
# that copy. The off-site copy is the user's own business: this script never sends anything anywhere.

[CmdletBinding()]
param(
    [string]$AppDir,
    [string]$Destination,
    [int]$Keep = 3
)

$ErrorActionPreference = 'Stop'

$root = Split-Path $MyInvocation.MyCommand.Path -Parent
$root = Split-Path $root -Parent
$root = Split-Path $root -Parent   # repo root

if (-not $AppDir) { $AppDir = Join-Path $root "src\AkashicRecords.App\bin\Debug\net8.0-windows" }
if (-not $Destination) { $Destination = Join-Path $root ".github\data-backup" }
if ($Keep -lt 1 -or $Keep -gt 3) { $Keep = 3 }

if (-not (Test-Path $AppDir)) {
    Write-Output "No app folder found at ${AppDir}"
    Write-Output "Nothing to back up."
    exit 0
}

# ---- SQLite's online backup, through the e_sqlite3.dll shipped with the app (Windows PowerShell 5.1 cannot load
# the app's .NET libraries, the native one it can).
$sqliteDll = Join-Path $AppDir ("runtimes\" + $(if ([Environment]::Is64BitProcess) { 'win-x64' } else { 'win-x86' }) + "\native\e_sqlite3.dll")
$canBackup = $false
if (Test-Path $sqliteDll) {
    try {
        if (-not ('AkashicSqliteBackup' -as [type])) {
            Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

public static class AkashicSqliteBackup
{
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibrary(string path);
    [DllImport("e_sqlite3", CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_open_v2(byte[] name, out IntPtr db, int flags, IntPtr vfs);
    [DllImport("e_sqlite3", CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_close(IntPtr db);
    [DllImport("e_sqlite3", CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_busy_timeout(IntPtr db, int ms);
    [DllImport("e_sqlite3", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr sqlite3_backup_init(IntPtr dest, byte[] destName, IntPtr src, byte[] srcName);
    [DllImport("e_sqlite3", CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_backup_step(IntPtr backup, int pages);
    [DllImport("e_sqlite3", CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_backup_finish(IntPtr backup);
    [DllImport("e_sqlite3", CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_errcode(IntPtr db);

    static byte[] Z(string s) { return Encoding.UTF8.GetBytes(s + "\0"); }

    public static void Load(string dll)
    {
        if (LoadLibrary(dll) == IntPtr.Zero) throw new Exception("e_sqlite3.dll ne se charge pas (" + Marshal.GetLastWin32Error() + ")");
    }

    // The whole database, as one consistent snapshot, into a new file. Returns null when done, else why not.
    public static string Copy(string source, string dest)
    {
        IntPtr src, dst;
        if (sqlite3_open_v2(Z(source), out src, 1 /* READONLY */, IntPtr.Zero) != 0) { sqlite3_close(src); return "ouverture de la base"; }
        try
        {
            sqlite3_busy_timeout(src, 10000);
            if (sqlite3_open_v2(Z(dest), out dst, 6 /* READWRITE | CREATE */, IntPtr.Zero) != 0) { sqlite3_close(dst); return "creation de la copie"; }
            try
            {
                IntPtr b = sqlite3_backup_init(dst, Z("main"), src, Z("main"));
                if (b == IntPtr.Zero) return "debut de la copie (" + sqlite3_errcode(dst) + ")";
                int rc;
                for (int tries = 0; ; tries++)
                {
                    rc = sqlite3_backup_step(b, -1);
                    if (rc == 101 /* DONE */) break;
                    if ((rc == 5 /* BUSY */ || rc == 6 /* LOCKED */) && tries < 50) { Thread.Sleep(200); continue; }
                    break;
                }
                int end = sqlite3_backup_finish(b);
                return rc == 101 && end == 0 ? null : "copie interrompue (" + rc + "/" + end + ")";
            }
            finally { sqlite3_close(dst); }
        }
        finally { sqlite3_close(src); }
    }
}
'@
        }
        [AkashicSqliteBackup]::Load($sqliteDll)
        $canBackup = $true
    } catch {
        Write-Output "SQLite could not be loaded ($($_.Exception.Message)): the database is copied as a plain file."
    }
} else {
    Write-Output "No e_sqlite3.dll at ${sqliteDll}: the database is copied as a plain file."
}

$backupDir = Join-Path $Destination (Get-Date -Format "yyyy-MM-dd_HH-mm-ss")
New-Item -ItemType Directory -Force -Path $backupDir | Out-Null

foreach ($f in @('data', 'media', 'config', 'books', 'references')) {
    $src = Join-Path $AppDir $f
    if (-not (Test-Path $src)) { continue }
    $dest = Join-Path $backupDir $f
    if ($f -ne 'data') {
        Copy-Item -Path $src -Destination $dest -Recurse -Force
        Write-Output "Backed up $f -> $dest"
        continue
    }
    # data\: every file as it is, except the databases (and their -wal / -shm), which go through SQLite.
    New-Item -ItemType Directory -Force -Path $dest | Out-Null
    Get-ChildItem -Path $src -Force | Where-Object { $_.Name -notmatch '\.db(-wal|-shm|-journal)?$' } | ForEach-Object {
        Copy-Item -Path $_.FullName -Destination $dest -Recurse -Force
    }
    foreach ($db in @(Get-ChildItem -Path $src -Filter '*.db' -File)) {
        $target = Join-Path $dest $db.Name
        $why = if ($canBackup) { [AkashicSqliteBackup]::Copy($db.FullName, $target) } else { 'SQLite absent' }
        if ($null -eq $why) {
            Write-Output "Backed up $($db.Name) (SQLite online backup)"
        } else {
            # Plain copy, with its -wal so nothing written lately is missing (a torn copy is possible if the app writes now).
            Write-Output "SQLite backup of $($db.Name) failed ($why): plain copy instead (close the app first for a sure copy)."
            if (Test-Path $target) { Remove-Item -LiteralPath $target -Force }
            foreach ($part in @($db.FullName, "$($db.FullName)-wal", "$($db.FullName)-shm")) {
                if (Test-Path $part) { Copy-Item -LiteralPath $part -Destination $dest -Force }
            }
        }
    }
    Write-Output "Backed up data -> $dest"
}

$music = Join-Path $AppDir 'music'
if (Test-Path $music) {
    $musicDest = Join-Path $Destination 'music'
    # /E: with subfolders; no /PURGE: nothing is ever removed from the copy. Exit codes below 8 are successes.
    robocopy $music $musicDest /E /R:1 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "La copie de la musique a echoue (robocopy $LASTEXITCODE)." }
    $copied = if ($LASTEXITCODE -band 1) { 'new files copied' } else { 'already up to date' }
    Write-Output "Backed up music -> $musicDest ($copied)"
}

# Only the last $Keep dated copies are kept (each is a full copy of data, media, config, books, references:
# hundreds of MB). Older ones are deleted; the music copy above is a single folder and stays.
$dated = @(Get-ChildItem $Destination -Directory | Where-Object { $_.Name -match '^\d{4}-\d{2}-\d{2}_\d{2}-\d{2}-\d{2}$' } | Sort-Object Name)
if ($dated.Count -gt $Keep) {
    foreach ($old in $dated[0..($dated.Count - $Keep - 1)]) {
        Remove-Item -LiteralPath $old.FullName -Recurse -Force
        Write-Output "Removed old backup $($old.Name)"
    }
}

$bytes = (Get-ChildItem -Path $backupDir -Recurse -File -ErrorAction SilentlyContinue | Measure-Object -Property Length -Sum).Sum
Write-Output ("Backup complete: $backupDir ({0} MB)" -f [math]::Round($bytes / 1MB, 1))
exit 0
