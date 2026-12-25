# Runs every test of the tree this script sits in (a worktree tests its own code): storage, sync, server, budget
# (made-up statements) and phone. Builds one after the other, then all the tests at the same time.
#   -SansTelephone   skips the phone's tests (the slow ones)
param([switch]$SansTelephone)
. (Join-Path $PSScriptRoot 'commun.ps1')
$projects = @{ 'Données' = 'Storage'; 'Synchro' = 'Sync'; 'Serveur' = 'Hub'; 'Budget' = 'Budget' }
$logs = Join-Path $Arbre 'taches\.journaux'
$null = New-Item -ItemType Directory -Force $logs

Say-Step 'Construction des tests'
foreach ($name in $projects.Keys) {
    $project = Join-Path $Arbre "src\AkashicRecords.$($projects[$name]).SmokeTest"
    Invoke-Program { dotnet build $project -c Debug -v q -nologo } "Les tests « $name » ne se construisent pas"
}

Say-Step 'Tests'
$runs = @()
foreach ($name in $projects.Keys) {
    $project = Join-Path $Arbre "src\AkashicRecords.$($projects[$name]).SmokeTest"
    $log = Join-Path $logs "$($projects[$name]).log"
    $p = Start-Process dotnet "run --no-build -c Debug --project `"$project`"" -NoNewWindow -PassThru -WorkingDirectory $Arbre -RedirectStandardOutput $log -RedirectStandardError "$log.err"
    $null = $p.Handle   # keeps the exit code readable afterwards
    $runs += @{ Name = $name; Process = $p; Log = $log }
}
if (-not $SansTelephone) {
    # Same Java and same temporary folder as build-mobile.ps1 (Gradle fails with the user profile's one in some shells).
    $android = Join-Path $Arbre 'android'
    $tmp = Join-Path $android '.gradle\tmp'
    $null = New-Item -ItemType Directory -Force $tmp
    $env:TEMP = $tmp; $env:TMP = $tmp
    $env:JAVA_TOOL_OPTIONS = "-Djdk.net.unixdomain.tmpdir=$tmp -Djava.io.tmpdir=$tmp"
    $studio = Join-Path $env:ProgramFiles 'Android\Android Studio\jbr'
    if (-not $env:JAVA_HOME -and (Test-Path $studio)) { $env:JAVA_HOME = $studio }
    $log = Join-Path $logs 'Telephone.log'
    $p = Start-Process (Join-Path $android 'gradlew.bat') ':app:testDebugUnitTest --console=plain' -NoNewWindow -PassThru -WorkingDirectory $android -RedirectStandardOutput $log -RedirectStandardError "$log.err"
    $null = $p.Handle
    $runs += @{ Name = 'Téléphone'; Process = $p; Log = $log }
}

$failed = 0
foreach ($run in $runs) {
    $run.Process.WaitForExit()
    if ($run.Process.ExitCode -eq 0) { Say-Ok "  $($run.Name) : tout passe"; continue }
    $failed++
    Write-Host "  $($run.Name) : ÉCHEC (détail : $($run.Log))" -ForegroundColor Red
    Get-Content $run.Log -Encoding UTF8 | Select-String -Pattern 'FAIL|error|e: ' | Select-Object -First 8 | ForEach-Object { Write-Host "    $_" }
}
if ($failed -gt 0) { Stop-Task "`n$failed groupe(s) de tests en échec." }
Say-Ok "`nTous les tests passent."
exit 0
