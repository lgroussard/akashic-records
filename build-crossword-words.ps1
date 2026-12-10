# Rebuilds the phone app's local French Wiktionary lists: crosswords and cooking vocabulary.
#
# Downloads kaikki.org's extraction of the Wiktionnaire (one file, about 3 GB) into a temporary folder, keeps the
# crossword entries and culinary senses, writes them to their local assets, then deletes the downloaded file.
# The hand-written crossword clues (fr.tsv) and Cuisine glossary entries stay and take precedence.
# Wiktionnaire definitions: CC BY-SA.
#
# Usage: powershell -ExecutionPolicy Bypass -File build-crossword-words.ps1 [-Source <existing .jsonl>] [-MinTranslations 3] [-CuisineOnly]
# -CuisineOnly skips the crossword rebuild. Afterwards: build-mobile.ps1 to put the lists in the APK.
param(
    [string]$Source,            # an already downloaded .jsonl (then nothing is downloaded or deleted)
    [int]$MinTranslations = 3,  # higher = fewer, more common crossword words
    [switch]$CuisineOnly
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$url = 'https://kaikki.org/frwiktionary/Fran%C3%A7ais/kaikki.org-dictionary-Fran%C3%A7ais.jsonl'
$crosswordOutput = Join-Path $root 'android\app\src\main\assets\crossword\fr-wiktionnaire.tsv'
$crosswordTool = Join-Path $root 'tools\CrosswordWords'
$cuisineOutput = Join-Path $root 'android\app\src\main\assets\learn\cuisine.tsv'
$cuisineTool = Join-Path $root 'tools\CuisineWords'

$downloaded = $false
if (-not $Source) {
    $work = Join-Path $env:TEMP 'akashic-wiktionnaire'
    New-Item -ItemType Directory -Force $work | Out-Null
    $Source = Join-Path $work 'fr.jsonl'
    Write-Host "== Téléchargement du Wiktionnaire (~3 Go) ==" -ForegroundColor Cyan
    & curl.exe -L -S -s --fail -A 'AkashicRecords/1.0 (personal app)' -o $Source $url
    if ($LASTEXITCODE -ne 0) { throw "Téléchargement impossible ($url)." }
    $downloaded = $true
}

if (-not $CuisineOnly) {
    Write-Host "== Extraction des mots croisés ==" -ForegroundColor Cyan
    & dotnet run --project $crosswordTool -c Release -- $Source $crosswordOutput $MinTranslations
    if ($LASTEXITCODE -ne 0) { throw "L'extraction des mots croisés a échoué." }
}

Write-Host "== Extraction du vocabulaire culinaire ==" -ForegroundColor Cyan
& dotnet run --project $cuisineTool -c Release -- $Source $cuisineOutput
if ($LASTEXITCODE -ne 0) { throw "L'extraction du vocabulaire culinaire a échoué." }

if ($downloaded) {
    # Only the file this script downloaded, in its own temporary folder.
    Remove-Item -LiteralPath $Source -Force
    Write-Host "Fichier téléchargé supprimé."
}
$kb = [math]::Round((Get-Item $cuisineOutput).Length / 1KB)
Write-Host "Lexique culinaire écrit : $cuisineOutput ($kb Ko). Lance build-mobile.ps1 pour le mettre dans l'APK." -ForegroundColor Green
