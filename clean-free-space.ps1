# Erases what deleted files still leave on a drive: their entries in the disk index (name, size, dates, and the
# whole content of very small files), names left in the folders that held them, then asks the SSD to drop every
# free block (TRIM). Needs administrator rights; asks for them when started without.
#   .\clean-free-space.ps1            -> drive D:
#   .\clean-free-space.ps1 -Drive C
#   .\clean-free-space.ps1 -Drive C -Folders 'C:\dossier un|C:\dossier deux'   (folders whose listing held deleted names)
param(
    [string]$Drive = 'D',
    [string[]]$Folders = @(
        # The AI tools folder sits beside the repository (..\tools).
        (Join-Path $PSScriptRoot '..\tools\ComfyUI_windows_portable\ComfyUI\input'),
        (Join-Path $PSScriptRoot '..\tools\ComfyUI_windows_portable\ComfyUI\output'),
        (Join-Path $PSScriptRoot '..\tools\ComfyUI_windows_portable\ComfyUI\temp'),
        (Join-Path $PSScriptRoot '..\tools\ComfyUI_windows_portable\ComfyUI\models\loras'),
        (Join-Path $PSScriptRoot '..\tools\ComfyUI_windows_portable\ComfyUI\user'),
        (Join-Path $PSScriptRoot '..\tools\ai-toolkit\.local')),
    [string]$Log = ''
)

$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) {
    $argv = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"", '-Drive', $Drive)
    if ($Log) { $argv += @('-Log', "`"$Log`"") }
    if ($PSBoundParameters.ContainsKey('Folders')) { $argv += @('-Folders', "`"$($Folders -join '|')`"") }
    Start-Process powershell -Verb RunAs -ArgumentList $argv -Wait
    if ($Log -and (Test-Path $Log)) { Get-Content $Log }
    return
}

$Drive = $Drive.TrimEnd(':', '\')
$Folders = @($Folders | ForEach-Object { $_ -split '\|' } | Where-Object { $_ })
function Say($text) { $line = "$(Get-Date -Format HH:mm:ss)  $text"; Write-Host $line; if ($Log) { Add-Content -Path $Log -Value $line -Encoding UTF8 } }
function MftSize {
    $l = fsutil fsinfo ntfsinfo "${Drive}:" | Where-Object { $_ -match 'MFT' -and $_ -match 'valid' } | Select-Object -First 1
    if (-not $l) { return [int64]0 }
    $h = [regex]::Match($l, '0x([0-9A-Fa-f]+)'); if ($h.Success) { return [Convert]::ToInt64($h.Groups[1].Value, 16) }
    $m = [regex]::Match($l, '([\d\s ÿ,\.]+)\s*(Go|GB|Mo|MB|Ko|KB)')
    if (-not $m.Success) { return [int64]0 }
    $v = [double]::Parse(($m.Groups[1].Value -replace '[\s ÿ]', '' -replace ',', '.'), [Globalization.CultureInfo]::InvariantCulture)
    $u = @{ Go = 1GB; GB = 1GB; Mo = 1MB; MB = 1MB; Ko = 1KB; KB = 1KB }[$m.Groups[2].Value]
    [int64]($v * $u)
}
$filler = New-Object byte[] 600   # small enough to live inside an index record: overwrites what an old one held

try {
    # 1. Names left in the folders that held deleted files: fill each folder's listing, then empty it.
    foreach ($f in $Folders) {
        if (-not (Test-Path $f) -or -not $f.StartsWith("${Drive}:", 'OrdinalIgnoreCase')) { continue }
        $tmp = @()
        for ($i = 0; $i -lt 3000; $i++) { $p = Join-Path $f ('~' + [guid]::NewGuid().ToString('N')); [IO.File]::WriteAllBytes($p, $filler); $tmp += $p }
        $tmp | ForEach-Object { [IO.File]::Delete($_) }
        Say "Dossier repassé : $f"
    }

    # 2. Free index records: create small files until every free record is reused (the index starts to grow).
    $dir = "${Drive}:\~" + [guid]::NewGuid().ToString('N')
    New-Item -ItemType Directory -Path $dir | Out-Null
    $start = MftSize; $n = 0
    Say "Index de ${Drive}: $([math]::Round($start / 1MB)) Mo, remplissage des entrées libres…"
    while ($true) {
        for ($i = 0; $i -lt 5000; $i++) { [IO.File]::WriteAllBytes((Join-Path $dir ($n + $i).ToString('x8')), $filler) }
        $n += 5000
        if (($start -gt 0 -and (MftSize) -gt $start) -or $n -ge $(if ($start -gt 0) { 3000000 } else { 500000 })) { break }
    }
    Say "$n entrées réécrites"
    [IO.Directory]::Delete($dir, $true)
    Say "Fichiers de remplissage supprimés"

    # 3. TRIM: the SSD drops every free block, so deleted content reads back as zeros.
    Optimize-Volume -DriveLetter $Drive -ReTrim
    Say "TRIM complet de ${Drive}: fait"
}
catch { Say "Erreur : $($_.Exception.Message)" }
finally { if ($dir -and (Test-Path $dir)) { Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue } }
Say 'Terminé.'
