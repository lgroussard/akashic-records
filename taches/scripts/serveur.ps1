# Rebuilds the server (hub) from dev, sends it to the mini-PC and installs it there.
# The install needs the server's sudo password, typed by the user in this window. Data and settings are kept.
#   -SansInstaller   build and send only (what an AI does); then the user runs   bash ~/maj-hub   on the server
#   -SansTests       skips the hub's tests (to avoid)
param([switch]$SansInstaller, [switch]$SansTests)
. (Join-Path $PSScriptRoot 'commun.ps1')
$main = Get-UpToDateMain
$server = Get-Server $main
$url = Get-HubUrl $main
Invoke-Program { ssh -o BatchMode=yes -o ConnectTimeout=10 $server 'true' } 'Serveur injoignable en SSH (éteint, ou Tailscale coupé ?)'

Say-Step 'Tests et construction du serveur'
$options = @('-Runtimes', 'linux-x64')
if ($SansTests) { $options += '-SkipTests' }
Invoke-Program { powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $main 'build-hub.ps1') @options } 'Le serveur n''est pas construit'

Say-Step 'Envoi au serveur'
$out = Join-Path (Split-Path $main -Parent) 'akashic-hub'
$built = Join-Path $out 'linux-x64'
$archive = Join-Path $out 'hub-envoi.tgz'
Invoke-Program { & "$env:SystemRoot\System32\tar.exe" -czf $archive -C $built . } 'L''archive n''a pas pu être faite'
Invoke-Program { scp -o BatchMode=yes -q $archive "${server}:hub-envoi.tgz" } 'La copie a échoué'
$sum = (Get-FileHash (Join-Path $built 'AkashicRecords.Hub.dll') -Algorithm SHA256).Hash.ToLower()
# ~/hub-envoi belongs to this script and only holds the program: replaced each time, once the new one is checked.
$unpack = "rm -rf ~/hub-envoi.part && mkdir ~/hub-envoi.part && tar -xzf ~/hub-envoi.tgz -C ~/hub-envoi.part && echo '$sum  '`$HOME'/hub-envoi.part/AkashicRecords.Hub.dll' | sha256sum -c --quiet && rm -rf ~/hub-envoi && mv ~/hub-envoi.part ~/hub-envoi && touch ~/hub-envoi && rm ~/hub-envoi.tgz"
Invoke-Program { ssh -o BatchMode=yes $server $unpack } 'Ce qui est arrivé sur le serveur ne se vérifie pas : rien n''est remplacé'
Say-Ok 'Nouvelle version déposée dans ~/hub-envoi.'

if ($SansInstaller -or [Console]::IsInputRedirected) {
    Say-Warn "Pas encore installée. À lancer dans un terminal :  ssh -t $server `"bash ~/maj-hub`""
    exit 0
}

Say-Step 'Installation (mot de passe du serveur demandé)'
Invoke-Program { ssh -t $server 'cd ~/hub-envoi && sudo bash install.sh' } 'L''installation a échoué'

Say-Step 'Vérification'
$ErrorActionPreference = 'Continue'
$installed = (ssh -o BatchMode=yes $server 'sha256sum /opt/akashic-hub/AkashicRecords.Hub.dll') -split ' ' | Select-Object -First 1
if ($installed -ne $sum) { Stop-Task 'La version installée n''est pas celle qui vient d''être construite.' }
if (-not (Get-HubHealth $url)) { Stop-Task "Installé, mais le serveur ne répond pas sur $url." }
Say-Ok 'Serveur à jour, il répond.'
exit 0
