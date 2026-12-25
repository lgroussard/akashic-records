# What is really used in Akashic: per table, rows, recent additions, last one. Counts and dates only; reads, never writes.
. (Join-Path $PSScriptRoot 'commun.ps1')
$main = Get-MainCheckout
$db = (Get-LiveDir $main) + 'data\akashic.db'
if (-not (Test-Path $db)) { Stop-Task "Base introuvable : $db" }
Say-Step 'Ce qui sert vraiment (données du PC, téléphone compris par la synchro)'
Invoke-Program { dotnet run (Join-Path $PSScriptRoot 'usage.cs') -- $db } 'Le relevé a échoué'
$config = (Get-LiveDir $main) + 'config\config.json'
if (Test-Path $config) { Write-Host "Modules coupés sur ce PC : $((Get-Content $config -Raw -Encoding UTF8 | ConvertFrom-Json).DisabledModules -join ', ')" }
exit 0
