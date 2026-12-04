# Local setup in one go (Windows): the database, your settings, and a full set of fake demo data.
#   powershell -ExecutionPolicy Bypass -File .\setup.ps1            first time
#   powershell -ExecutionPolicy Bypass -File .\setup.ps1 -Reset     throw the data away and load a fresh demo
#   powershell -ExecutionPolicy Bypass -File .\setup.ps1 -ResetPasswords
#                                                    every account back to LocalDemo#2026 (also reloads the demo)
# Safe to run again: settings you already have are kept, and without -Reset it never deletes anything.
# Then: dotnet run --project src/TutorObservations.Web   and open http://localhost:5128
param(
    [switch]$Reset,
    # Saves -Password over the one you have, and reloads the demo so its PA accounts get it too.
    [switch]$ResetPasswords,
    # Used only when the settings aren't there yet.
    [string]$Database = 'TutorObservations',
    [string]$Password = 'LocalDemo#2026'
)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$web = 'src/TutorObservations.Web'

function Step($text) { Write-Host "`n== $text" -ForegroundColor Cyan }
function Stop-Setup($text) { Write-Host $text -ForegroundColor Red; exit 1 }

Step 'Checking the tools'
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { Stop-Setup 'dotnet not found. Install the .NET 10 SDK: https://dotnet.microsoft.com/download' }
if (-not (Get-Command docker -ErrorAction SilentlyContinue)) { Stop-Setup 'docker not found. Install Docker Desktop: https://www.docker.com/products/docker-desktop/' }
$sdk = dotnet --version
if ($LASTEXITCODE -ne 0 -or [int]($sdk.Split('.')[0]) -lt 10) { Stop-Setup "This needs the .NET 10 SDK (found: $sdk)." }
# Windows PowerShell turns a native command's redirected error output into an error, so not under 'Stop'.
$ErrorActionPreference = 'Continue'
docker info *> $null
$dockerRunning = $LASTEXITCODE -eq 0
$ErrorActionPreference = 'Stop'
if (-not $dockerRunning) { Stop-Setup 'Docker is installed but not running. Start Docker Desktop and run this again.' }
Write-Host ".NET $sdk and Docker are ready."

Step 'Starting the database (SQL Server in Docker, localhost:1433 only)'
docker compose up -d --wait
if ($LASTEXITCODE -ne 0) { Stop-Setup 'The database did not start. See the messages above (docker compose logs sql).' }

Step 'Saving your local settings (user-secrets, kept in your user profile, never in the repo)'
$secrets = dotnet user-secrets list --project $web
$passwordWasSet = $false
if (-not ($secrets | Where-Object { $_ -like 'ConnectionStrings:DefaultConnection = *' })) {
    $sa = if ($env:MSSQL_SA_PASSWORD) { $env:MSSQL_SA_PASSWORD } else { 'TutorObs_Dev_Passw0rd!' }
    dotnet user-secrets set 'ConnectionStrings:DefaultConnection' "Server=127.0.0.1,1433;Database=$Database;User Id=sa;Password=$sa;TrustServerCertificate=True;MultipleActiveResultSets=true" --project $web | Out-Null
    Write-Host "Connection string saved (database $Database)."
} else { Write-Host 'Connection string: already set, kept.' }
if ($ResetPasswords -or -not ($secrets | Where-Object { $_ -like 'DevAccounts:Password = *' })) {
    dotnet user-secrets set 'DevAccounts:Password' $Password --project $web | Out-Null
    $passwordWasSet = $true
    Write-Host 'Account password saved.'
} else { Write-Host 'Account password: already set, kept.' }

Step 'Loading the demo data (fake people only)'
$siteArgs = @('site', '--local', '--appointments-out', 'demo-data/demo-site-appointments.csv')
if ($Reset -or $ResetPasswords) { $siteArgs += '--replace' }
dotnet run --project tools/TutorObservations.DemoData -- @siteArgs
if ($LASTEXITCODE -ne 0) {
    Stop-Setup "The demo data was not loaded. If the database already has data, run this again with -Reset to replace it."
}

Step 'Done'
Write-Host 'Start the app:   dotnet run --project src/TutorObservations.Web'
Write-Host 'Then open:       http://localhost:5128'
Write-Host 'Sign in as ga@example.com (GA), depthead@example.com (Dept Head), pa@example.com (PA),'
Write-Host 'or any PA on the Users page (<username>@demo.example.com).'
if ($passwordWasSet) { Write-Host "Password for every account: $Password (local only)" }
else { Write-Host 'Password for every account: your DevAccounts:Password (dotnet user-secrets list --project src/TutorObservations.Web)' }
Write-Host ''
Write-Host "To put every account back to $Password (this also reloads the demo data; restart the app after):"
Write-Host '  powershell -ExecutionPolicy Bypass -File .\setup.ps1 -ResetPasswords'
