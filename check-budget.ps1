# Checks the Budget's money logic (src/AkashicRecords.Budget.SmokeTest).
#
#   1. Made-up statements: totals (Épargne left out), the classifier, the proof against the bank's figures, the CSV
#      reader and the verified re-import. Nothing personal; runs in the test's own folder.
#   2. Your own HelloBank PDF statements (RLV_*.pdf in -Statements): each must still match the bank's totals, read the
#      same rows as last time (snapshots kept outside the repository, in -Snapshots), and the app's database must hold
#      exactly those rows for each statement's period. The database is only read (an in-memory copy is checked).
#
# Usage, from the repo root:
#   .\check-budget.ps1                      # both
#   .\check-budget.ps1 -SkipReal            # the made-up statements only
#   .\check-budget.ps1 -Statements D:\Relevés -Db <path to akashic.db>
#
# Run it before importing a new statement and after any change to Budget code. Exit code 0 = all good.
param(
    [string]$Statements = (Join-Path $env:USERPROFILE 'Downloads'),
    [string]$Db = (Join-Path $PSScriptRoot 'src\AkashicRecords.App\bin\Debug\net8.0-windows\data\akashic.db'),
    [string]$Snapshots = (Join-Path (Split-Path $PSScriptRoot -Parent) 'akashic-tools\budget-statements\snapshots'),
    [switch]$SkipReal
)
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'src\AkashicRecords.Budget.SmokeTest'

& dotnet run --project $project
$code = $LASTEXITCODE
if (-not $SkipReal) {
    $realArgs = @('real', $Statements, '--snapshots', $Snapshots)
    if (Test-Path $Db) { $realArgs += @('--db', $Db) } else { Write-Host "Base de l'app introuvable ($Db) : relevés vérifiés sans la base." }
    & dotnet run --project $project -- @realArgs
    if ($LASTEXITCODE -ne 0) { $code = $LASTEXITCODE }
}
if ($code -eq 0) { Write-Host "`nBudget : tout est conforme." -ForegroundColor Green } else { Write-Host "`nBudget : au moins une vérification en échec (voir plus haut)." -ForegroundColor Red }
exit $code
