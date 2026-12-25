# Shared by every task of this folder (dot-sourced): where things are, how to ask, how to call programs.
# Windows PowerShell 5.1: keep these files in UTF-8 WITH BOM (accents), no `&&`, no `??`.
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = New-Object Text.UTF8Encoding $false } catch { }

# No helper left running behind (MSBuild nodes, compiler server, Gradle daemon): they kept the output open, and an AI
# or a pipe waited for them long after the work was done.
$env:MSBUILDDISABLENODEREUSE = '1'
$env:UseSharedCompilation = 'false'
$env:GRADLE_OPTS = '-Dorg.gradle.daemon=false'

$Arbre = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent   # the tree this script sits in (maybe a worktree)

function Say-Step($text) { Write-Host "`n== $text ==" -ForegroundColor Cyan }
function Say-Ok($text) { Write-Host $text -ForegroundColor Green }
function Say-Warn($text) { Write-Host $text -ForegroundColor Yellow }
function Stop-Task($text) { Write-Host $text -ForegroundColor Red; exit 1 }

# Runs a program and stops the task when it fails. (Its stderr is only text: PowerShell 5.1 would take it for an error.)
function Invoke-Program([scriptblock]$Command, [string]$Failure) {
    $ErrorActionPreference = 'Continue'
    & $Command
    if ($LASTEXITCODE -ne 0) { Stop-Task "$Failure (code $LASTEXITCODE)" }
}

# Asks o/n. -Oui answers yes; with nobody at the keyboard (an AI, a scheduled task) and no -Oui, the answer is no.
function Confirm-Task([string]$Question, [bool]$Yes) {
    if ($Yes) { return $true }
    if ([Console]::IsInputRedirected) { Say-Warn "$Question -> pas de réponse possible ici : relance avec -Oui une fois l'accord donné."; return $false }
    return (Read-Host "$Question (o/n)") -match '^\s*[oOyY]'
}

# The main checkout: the live PC app runs from it, and what is delivered (PC, phone, server) is always built from it.
function Get-MainCheckout {
    $line = git -C $Arbre worktree list --porcelain | Select-Object -First 1
    if ($line -notlike 'worktree *') { Stop-Task "Dépôt git introuvable autour de $Arbre." }
    return ($line.Substring(9) -replace '/', '\')
}

# The main checkout, on dev, with everything already published. Only ever moves forward (fast-forward), never merges.
function Get-UpToDateMain {
    $main = Get-MainCheckout
    $ErrorActionPreference = 'Continue'
    $branch = git -C $main branch --show-current
    if ($branch -ne 'dev') { Stop-Task "$main est sur « $branch », pas sur dev : je ne construis pas." }
    git -C $main fetch -q origin 2>&1 | Out-Null
    if ($LASTEXITCODE -ne 0) { Say-Warn "GitHub injoignable : je construis avec le code présent sur ce PC." }
    $behind = [int](git -C $main rev-list --count dev..origin/dev)
    $ahead = [int](git -C $main rev-list --count origin/dev..dev)
    if ($ahead -gt 0) { Stop-Task "dev a $ahead commit(s) pas encore publié(s) : git push origin dev d'abord." }
    if ($behind -gt 0) {
        git -C $main merge --ff-only -q origin/dev 2>&1 | Out-Host
        if ($LASTEXITCODE -ne 0) { Stop-Task "dev a $behind commit(s) de retard et n'a pas pu avancer (fichiers modifiés dans $main ?)." }
    }
    $dirty = @(git -C $main status --porcelain --untracked-files=no)
    if ($dirty.Count -gt 0) { Say-Warn "Attention : $($dirty.Count) fichier(s) modifié(s) pas commités dans $main, ils partent dans le build." }
    Write-Host "Code : $(git -C $main log -1 --format='%h %s')" -ForegroundColor DarkGray
    return $main
}

function Get-LiveDir([string]$Main) { return (Join-Path $Main 'src\AkashicRecords.App\bin\Debug\net8.0-windows\') }

function Get-LiveApp([string]$Main) {
    $exe = (Get-LiveDir $Main) + 'AkashicRecords.App.exe'
    return @(Get-Process AkashicRecords.App -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe })
}

# The server: the address this PC's app is paired with (works at home and away), and the SSH account that owns it.
function Get-HubUrl([string]$Main) {
    $settings = (Get-LiveDir $Main) + 'config\sync.json'
    $url = if (Test-Path $settings) { (Get-Content $settings -Raw | ConvertFrom-Json).HubUrl }
    if (-not $url) { Stop-Task "Adresse du serveur inconnue : l'appli PC n'est pas appairée ($settings)." }
    return $url.TrimEnd('/')
}
function Get-Server([string]$Main) { return 'lgroussard@' + ([Uri](Get-HubUrl $Main)).Host }

function Get-HubHealth([string]$Url) {
    try { return Invoke-RestMethod "$Url/health" -TimeoutSec 8 } catch { return $null }
}
