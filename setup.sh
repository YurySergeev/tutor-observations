#!/usr/bin/env bash
# Local setup in one go (macOS, Linux): the database, your settings, and a full set of fake demo data.
#   bash setup.sh            first time
#   bash setup.sh --reset    throw the data away and load a fresh demo
#   bash setup.sh --reset-passwords
#                            every account back to LocalDemo#2026 (also reloads the demo)
# Safe to run again: settings you already have are kept, and without --reset it never deletes anything.
# Then: dotnet run --project src/TutorObservations.Web   and open http://localhost:5128
set -euo pipefail
cd "$(dirname "$0")"

RESET=""
RESET_PASSWORDS=""
DATABASE="TutorObservations"      # used only when the settings aren't there yet
PASSWORD="LocalDemo#2026"
for arg in "$@"; do
  case "$arg" in
    --reset) RESET="--replace" ;;
    # Saves the password over the one you have, and reloads the demo so its PA accounts get it too.
    --reset-passwords) RESET_PASSWORDS="yes"; RESET="--replace" ;;
    *) echo "Unknown option: $arg (only --reset or --reset-passwords)"; exit 2 ;;
  esac
done
WEB="src/TutorObservations.Web"

step() { printf '\n== %s\n' "$1"; }
fail() { echo "$1" >&2; exit 1; }

step "Checking the tools"
command -v dotnet >/dev/null || fail "dotnet not found. Install the .NET 10 SDK: https://dotnet.microsoft.com/download"
command -v docker >/dev/null || fail "docker not found. Install Docker Desktop: https://www.docker.com/products/docker-desktop/"
SDK="$(dotnet --version)" || fail "This needs the .NET 10 SDK."
[ "${SDK%%.*}" -ge 10 ] || fail "This needs the .NET 10 SDK (found: $SDK)."
docker info >/dev/null 2>&1 || fail "Docker is installed but not running. Start Docker Desktop and run this again."
echo ".NET $SDK and Docker are ready."

step "Starting the database (SQL Server in Docker, localhost:1433 only)"
docker compose up -d --wait || fail "The database did not start. See the messages above (docker compose logs sql)."

step "Saving your local settings (user-secrets, kept in your user profile, never in the repo)"
SECRETS="$(dotnet user-secrets list --project "$WEB")"
PASSWORD_SET=""
if ! grep -q '^ConnectionStrings:DefaultConnection = ' <<<"$SECRETS"; then
  SA="${MSSQL_SA_PASSWORD:-TutorObs_Dev_Passw0rd!}"
  dotnet user-secrets set "ConnectionStrings:DefaultConnection" \
    "Server=127.0.0.1,1433;Database=$DATABASE;User Id=sa;Password=$SA;TrustServerCertificate=True;MultipleActiveResultSets=true" \
    --project "$WEB" >/dev/null
  echo "Connection string saved (database $DATABASE)."
else
  echo "Connection string: already set, kept."
fi
if [ -n "$RESET_PASSWORDS" ] || ! grep -q '^DevAccounts:Password = ' <<<"$SECRETS"; then
  dotnet user-secrets set "DevAccounts:Password" "$PASSWORD" --project "$WEB" >/dev/null
  PASSWORD_SET="yes"
  echo "Account password saved."
else
  echo "Account password: already set, kept."
fi

step "Loading the demo data (fake people only)"
dotnet run --project tools/TutorObservations.DemoData -- site --local --appointments-out demo-data/demo-site-appointments.csv $RESET \
  || fail "The demo data was not loaded. If the database already has data, run this again with --reset to replace it."

step "Done"
echo "Start the app:   dotnet run --project src/TutorObservations.Web"
echo "Then open:       http://localhost:5128"
echo "Sign in as ga@example.com (GA), depthead@example.com (Dept Head), pa@example.com (PA),"
echo "or any PA on the Users page (<username>@demo.example.com)."
if [ -n "$PASSWORD_SET" ]; then
  echo "Password for every account: $PASSWORD (local only)"
else
  echo "Password for every account: your DevAccounts:Password (dotnet user-secrets list --project src/TutorObservations.Web)"
fi
echo
echo "To put every account back to $PASSWORD (this also reloads the demo data; restart the app after):"
echo "  bash setup.sh --reset-passwords"
