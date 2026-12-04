# Tutoring Observation Platform

A web app for the Kent State Academic Success Center (ASC). It replaces the "Observation Tracking &
Scheduling" Excel workbook: Program Assistants (PAs) observe tutors, and every tutor needs **two
completed observations per semester, at least 14 days apart**.

Blazor Server on .NET 10, EF Core with SQL Server, ASP.NET Core Identity. Pages talk to the database
through services; there is no separate API. Only accounts created by a Graduate Assistant (GA) or the
Department Head can sign in.

**Live demo:** https://ca-tutorobs-web.happysmoke-0cd100db.canadacentral.azurecontainerapps.io
(fake data only; test sign-ins on request). It scales to zero, so the first page after a quiet spell
can take up to a minute. To run it yourself, see [Run it locally](#run-it-locally-windows-macos-linux).

| Calendar | Find a Session |
|---|---|
| ![Calendar: a month of claimed, completed and released observations](docs/screenshots/calendar.png) | ![Find a Session: the week's appointments in priority order](docs/screenshots/find-a-session.png) |
| **Statistics** | **My Schedule** |
| ![Statistics: semester progress and observations by status](docs/screenshots/statistics.png) | ![My Schedule: a PA's claimed and finished observations](docs/screenshots/my-schedule.png) |

## What is in it

| Page | Who | What it is for |
|---|---|---|
| Statistics | PA and above | Semester progress for the tutors on that semester's roster: none / one / both observations, observations by status, pace per week. **Look up an observation** opens the tutor grid to open a tutor's form; GAs and the Dept Head can also add, edit, take off the roster, put back or delete tutors there. |
| Calendar | PA and above | Month view of observations and of appointments free to claim. Claim or cancel from the day dialog. |
| Observe Now | PA and above | Record an observation of any tutor right now, without an appointment. |
| Find a Session | PA and above | Imported appointments for the week, in priority order (new tutors with none first). Claim one to observe it. |
| My Schedule | PA and above | Your claimed observations (complete, no-show, cancel) and your weekly availability. |
| Import Appointments | GA, Dept Head | Upload the Navigate CSV; preview, then apply. Tutors with appointments who are off the roster are listed and, by default, put back on it. |
| Reports | GA, Dept Head | Two CSV downloads: tutor progress and observation detail. |
| Semesters | GA, Dept Head | Add or edit semesters; start a new one, which carries the roster over. |
| Import Roster | GA, Dept Head | Upload the tutor roster CSV for a semester; everyone in it goes on that semester's roster, and the tutors who left can be taken off it (their history stays). |
| Users | GA, Dept Head | Add accounts one at a time or by pasting a list; email the one-time password link or copy it; lock or unlock. |
| Activity | GA, Dept Head | The audit log: who did what and when. |

## How it is put together

```
src/TutorObservations.Web/
  Components/Pages/      the pages above; Components/Account/ is the Identity sign-in UI
  Data/                  entities, ApplicationDbContext, Migrations/
  Data/Tracking/         tutor grid, observation forms, ObservationRules (the 2-per-semester rules)
  Data/Scheduling/       claiming and cancelling, SchedulingRules, SessionPriority, availability
  Data/Statistics/       every number on the Statistics page
  Data/Audit/            the audit log
  Data/Accounts/         adding accounts, one or many, and the one-time password link
  Data/Mail/             the email outbox, its background sender and the email templates
  Data/Import/           the workbook importer (command line)
  Data/Reports/          CSV downloads
tests/TutorObservations.Tests/     xUnit; SQLite in memory, no SQL Server needed
tools/TutorObservations.DemoData/  generates a fake workbook and Navigate CSV, or writes a whole fake site into a database
setup.ps1, setup.sh                one-command local setup with demo data (see "Run it locally")
```

The things worth knowing before changing anything:

- **Rules live in pure static classes** (`ObservationRules`, `SchedulingRules`, `SessionPriority`,
  `SemesterStatistics`). Pages call services, never the DbContext, so every page applies the same rules.
- **A claim is an `Observation`** with status `Scheduled` and a `TutoringSessionId`. There is no claim
  table. Two unique indexes on live claims stop double booking even when two people click at once.
- **An observation gets its number when it is completed** (the tutor's highest + 1). Everything is
  counted per semester; the current semester is the one containing today.
- **Two kinds of cancel.** *Released* (the observer cannot make it) needs a reason and leaves the
  appointment open, so it shows as **up for grabs**. *Appointment cancelled* (student or tutor) closes
  the appointment too. "Up for grabs" is derived, not stored.
- **Navigate stays the source of truth for appointments.** The CSV import adds and updates, never
  cancels, and never reads the student columns.
- **Audit log.** Every data change, sign-in, failed sign-in, download and refused attempt is written to
  `AuditEntries` with who, when and what changed, in the same save as the change. Passwords, password
  links and the written feedback on forms are never recorded. Entries cannot be edited or deleted.
- **Email goes through an outbox.** Adding a user queues "invite this account" in `OutboxEmails`; a
  background sender makes the one-time link when it sends (so no link is ever stored) and spaces sends
  within the email service's limits. It only runs while the site is awake, and never polls the database
  while idle. With `Email:Provider` empty, email is off and the Users page shows links to copy instead.
- **Roles are checked where the work is done**, not only by hiding a button. Roles: `PA`, `GA`,
  `DeptHead`.
- **Interactive pages use `IDbContextFactory`**, and all time comes from `TimeProvider`.

## Known limitations

- **Email is slow on purpose.** The free Azure-managed email domain allows 5 emails a minute and 10 an
  hour, so the outbox spaces them out. Adding a big list of users with invitations takes a while; the
  Users page says when the last one should go. Copying the link instead is instant.
- **One copy of the app.** The Container App runs at most one replica and scales to zero when idle,
  which keeps it free but means a slow first page. During a deploy an email can, rarely, go twice.
- **The free database can pause.** The Azure SQL free offer pauses once the monthly allowance is used
  up, and the site is down until it resets.
- **Appointments come in by CSV.** There is no live connection to Navigate; a GA uploads the export.
  The old Excel workbook is loaded once, from the command line.
- **No student data.** The importer never reads student names or emails, so nothing can be looked up
  by student.
- **Sign-in is local accounts only.** No Kent single sign-on; GAs and the Dept Head create accounts.
- **One time zone.** Times are Eastern (the hosted app sets `TZ=America/New_York`).

## Run it locally (Windows, macOS, Linux)

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download) and
[Docker Desktop](https://www.docker.com/products/docker-desktop/) (running). On an Apple Silicon Mac, turn
on **Use Rosetta for x86_64/amd64 emulation** in Docker Desktop (SQL Server only ships an Intel image).

### Quick start: everything, with demo data

One command starts the database, saves your local settings and loads a full set of fake data. Then run
the app.

```powershell
# Windows
powershell -ExecutionPolicy Bypass -File .\setup.ps1
dotnet run --project src/TutorObservations.Web
```

```bash
# macOS / Linux
bash setup.sh
dotnet run --project src/TutorObservations.Web
```

Open http://localhost:5128 and sign in. Every account uses the password the script prints
(`LocalDemo#2026` unless you had already set one):

| Sign in as | Role |
|---|---|
| `ga@example.com` | Graduate Assistant: everything, including Users, imports, reports, Activity |
| `depthead@example.com` | Department Head: everything a GA can do, plus GA accounts |
| `pa@example.com` | Program Assistant |
| `bgray@demo.example.com`, ... | 24 more PAs with their own claims, forms and availability (all listed on **Users**) |

What the demo has (all made up):

- **Two semesters.** The current one with about 14 weeks of history up to today, and the one before it,
  finished. 30 tutors left between them, 40 new ones joined; they show under "Not on this semester's
  roster" in the tutor grid.
- **About 340 observations.** Completed ones each have a filled-in form (rubric, tasks, feedback, goal),
  plus no-shows, cancellations, a few drafts, and 8 forms corrected after they were submitted
  (**Earlier versions** on the form page).
- **Navigate appointments** for the coming two weeks: open, claimed, released (**up for grabs**) and
  cancelled, so Find a Session, My Schedule and the Calendar all have something in them.
- **The Activity log** for the current semester, with its original times.

The semester follows the day you run the script, so the demo looks current any day of the year. Run it
again with `-Reset` (Windows) or `--reset` (macOS/Linux) for fresh data; without it the script never
deletes anything and stops if the database already has data. Email is off locally: links that would be
emailed are written to the app's console.

If a password was already saved on your machine, the script keeps it, and every account uses that one.
To put every account back to `LocalDemo#2026`, run it with `-ResetPasswords` (Windows) or
`--reset-passwords` (macOS/Linux), then restart the app. This reloads the demo data too.

### Step by step

The same as the script, by hand:

1. Start the database (SQL Server 2022, reachable on `localhost:1433` only):
   ```bash
   docker compose up -d
   ```
2. Store your settings as user-secrets. They live in your user profile, never in the repo.
   ```bash
   # The sa password is the one in docker-compose.yml (or your MSSQL_SA_PASSWORD).
   dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Server=127.0.0.1,1433;Database=TutorObservations;User Id=sa;Password=<sa password>;TrustServerCertificate=True;MultipleActiveResultSets=true" --project src/TutorObservations.Web

   # One password for all three local accounts: 10+ characters with upper, lower, digit and symbol.
   dotnet user-secrets set "DevAccounts:Password" "<a password>" --project src/TutorObservations.Web
   ```
3. Run it, then open http://localhost:5128:
   ```bash
   dotnet run --project src/TutorObservations.Web
   ```
   The first start creates the database, applies the migrations, and creates the roles and one account
   per role, all with that password:

   | Sign in as | Role |
   |---|---|
   | `pa@example.com` | Program Assistant |
   | `ga@example.com` | Graduate Assistant |
   | `depthead@example.com` | Department Head |

   The password is put back, and the accounts unlocked, at every start, so whatever you change or lock
   while testing, everyone signs in the same way. To change it, set the secret again and restart.
4. Optional, demo data (the database can be empty or brand new; add `--replace` to swap existing data):
   ```bash
   dotnet run --project tools/TutorObservations.DemoData -- site --local
   ```

Everyday commands:

```bash
dotnet watch --project src/TutorObservations.Web      # run with hot reload
dotnet build                                           # build everything
dotnet test                                            # run the tests
dotnet user-secrets list --project src/TutorObservations.Web
docker compose down                                    # stop the database, keep the data
docker compose down -v                                 # stop it and delete the data
```

Add more users on the **Users** page, or paste a list on **Users → Add several users**. Locally, emails
are not sent: `Email:Provider=Log` in `appsettings.Development.json` writes each one, link included, to
the console.

## Changing the database

```bash
dotnet tool restore
dotnet ef migrations add <Name> --project src/TutorObservations.Web
```

Commit the migration. It is applied at the next start. Only one person adds a migration at a time; if
two branches both add one, re-create yours after merging.

## Loading data

**Demo data (fake).** Generates a workbook with 24 PAs and 90 tutors, and a matching Navigate CSV.
Output goes to `demo-data/`, which is ignored by git. The same `--seed` and `--today` give the same data.

```bash
dotnet run --project tools/TutorObservations.DemoData -- --out demo-data/demo-workbook.xlsx --appointments-out demo-data/demo-appointments.csv --seed 2026
```

**A whole demo site (fake).** `site` writes straight into a database:
- Two semesters: the one before (finished) and the current one up to today. 30 tutors leave between them and 40 new ones join.
- 28 PAs. The 24 on the current roster can sign in as `<username>@demo.example.com` and have weekly availability.
- A filled-in form for every completed observation, a few drafts, and a few submitted forms that were corrected later (Earlier versions).
- Navigate appointments that are open, claimed, released (up for grabs) or cancelled.
- The current semester's Activity entries, with their original times.

**Locally,** `site --local` (what `setup.ps1` / `setup.sh` run) takes the connection string and the
password from the web project's user-secrets, creates the database, migrations and roles if needed, and
refuses any server that isn't on this machine. The semester follows today unless you pass `--start`
and `--end`, and `--today` moves "today".

**Anywhere else** (the hosted demo), start the app against the database once first (it applies the
migrations and creates the roles). The target is `ConnectionStrings__DefaultConnection`, and the PA
accounts' shared password comes from `DEMO_PA_PASSWORD`, which must meet the app's password rules.

```powershell
$env:ConnectionStrings__DefaultConnection = "<connection string>"
$env:DEMO_PA_PASSWORD = Read-Host "Password for the demo PA accounts"
dotnet run --project tools/TutorObservations.DemoData -- site --dry-run     # check, save nothing
dotnet run --project tools/TutorObservations.DemoData -- site --replace --appointments-out demo-data/demo-site-appointments.csv
Remove-Item Env:ConnectionStrings__DefaultConnection, Env:DEMO_PA_PASSWORD
```

- **Empty database:** without `--replace`, it refuses a database that already has tutors, observations, semesters or appointments.
- **`--replace`:** deletes those first, with the demo PA accounts and the Activity entries an earlier run added. Other accounts and the rest of the Activity log stay.
- **The CSV:** the coming appointments, plus a few that aren't loaded yet, so **Import Appointments** has something to add.

**The workbook.** `-- import` loads an ASC-format workbook instead of starting the web server. Use a
full path in quotes.

```bash
# Check everything and save nothing
dotnet run --project src/TutorObservations.Web -- import "C:/path/to/workbook.xlsx" --semester "Fall 2026" --start 2026-08-24 --end 2026-12-12 --dry-run

# Save it. Add --replace to delete ALL tutors, PAs, observations, forms, locations and semesters first.
dotnet run --project src/TutorObservations.Web -- import "C:/path/to/workbook.xlsx" --semester "Fall 2026" --start 2026-08-24 --end 2026-12-12
```

It reads the Tracking tab (tutors), the PA lists, and every monthly scheduling tab. Columns are found by
header text. The whole import is one transaction, and it refuses to load into a database that already
has data unless you pass `--replace`. Add `--verbose` to list every note.

**Appointments.** Sign in as a GA and upload the CSV on **Import Appointments**
(`demo-data/demo-appointments.csv` for the demo).

The real workbook contains student records. It stays out of the repo (`*.xlsx` is ignored) and is only
loaded into a local database until the ASC approves hosting real data. The hosted demo uses generated
data only.

## Hosting (Azure)

The demo runs on **Azure Container Apps** (scales to zero) with an **Azure SQL free-offer** database.
The container image is built by GitHub Actions and stored in GitHub Container Registry (GHCR).

### How a build becomes an image

`.github/workflows/build-and-deploy.yml`: pushes and pull requests to `main` build and test only. An
image is published **only from the `release` branch**, tagged with the full commit SHA. So what can be
deployed is exactly what was moved onto `release`.

### First-time setup

Run in one PowerShell window, one block at a time. Passwords: letters, digits and `- _ .` only
(`az` on Windows breaks on other symbols). Nothing secret is written to disk.

```powershell
# 1. Azure CLI and subscription
winget install -e --id Microsoft.AzureCLI          # then open a new window
az login
az account set --subscription "Azure for Students"
az extension add --name containerapp --upgrade --only-show-errors
az policy assignment list --query "[].{name:displayName, params:parameters}" -o json   # allowed regions

# 2. Names, providers, resource group
$LOC = "canadacentral"                # a region the subscription allows
$RG  = "rg-tutorobs-demo"
$SQL = "sql-tutorobs-<suffix>"        # must be globally unique
$DB  = "tutorobs"
$CAE = "cae-tutorobs"
$APP = "ca-tutorobs-web"
$IMAGE = "ghcr.io/<github-owner>/tutor-observations:<full SHA of origin/release>"

az provider register --namespace Microsoft.App --wait
az provider register --namespace Microsoft.Sql --wait
az provider register --namespace Microsoft.OperationalInsights --wait
az group create -n $RG -l $LOC -o table
# Portal: Cost Management > Budgets > a small monthly budget with email alerts.

# 3. Azure SQL free-offer database (pauses instead of billing when the free allowance is used up)
$SQLADMIN = "tutorobsadmin"
$SQLPWD = Read-Host "SQL admin password"
az sql server create -g $RG -n $SQL -l $LOC --admin-user $SQLADMIN --admin-password $SQLPWD -o table
az sql db create -g $RG -s $SQL -n $DB --edition GeneralPurpose --family Gen5 --capacity 2 `
  --compute-model Serverless --use-free-limit true --free-limit-exhaustion-behavior AutoPause -o table
az sql db show -g $RG -s $SQL -n $DB --query "{free:useFreeLimit, onLimit:freeLimitExhaustionBehavior}" -o table   # True / AutoPause
az sql server firewall-rule create -g $RG -s $SQL -n AllowAzureServices --start-ip-address 0.0.0.0 --end-ip-address 0.0.0.0 -o table
$CONN = "Server=tcp:$SQL.database.windows.net,1433;Initial Catalog=$DB;User ID=$SQLADMIN;Password=$SQLPWD;Encrypt=True;TrustServerCertificate=False;Connection Timeout=60;"

# 4. A token so Azure can pull the image
# GitHub > Settings > Developer settings > Personal access tokens (classic): scope read:packages only.
$GHUSER = "<github user>"
$GHPAT  = Read-Host "GHCR token (read:packages)"

# 5. Container Apps environment and the app
az containerapp env create -n $CAE -g $RG -l $LOC --logs-destination none -o table
$ADMINEMAIL = Read-Host "Email for the first GA account"
$ADMINPWD   = Read-Host "First admin password"
az containerapp create -n $APP -g $RG --environment $CAE --image $IMAGE `
  --registry-server ghcr.io --registry-username $GHUSER --registry-password $GHPAT `
  --ingress external --target-port 8080 --transport auto `
  --min-replicas 0 --max-replicas 1 --cpu 0.5 --memory 1.0Gi `
  --secrets "sql-conn=$CONN" "admin-pwd=$ADMINPWD" `
  --env-vars "ASPNETCORE_ENVIRONMENT=Production" `
             "ConnectionStrings__DefaultConnection=secretref:sql-conn" `
             "Database__InitializeOnStartup=true" `
             "Bootstrap__AdminEmail=$ADMINEMAIL" `
             "Bootstrap__AdminName=<your name>" `
             "Bootstrap__AdminPassword=secretref:admin-pwd" `
             "Demo__ShowBanner=true" `
             "Identity__PasswordLinkDays=3" `
             "TZ=America/New_York" -o none

# 6. The site address, and the first start
az containerapp show -n $APP -g $RG --query properties.configuration.ingress.fqdn -o tsv
az containerapp logs show -n $APP -g $RG --follow --tail 100
# Expect: migrations applied, roles created, "Created bootstrap admin", "Now listening on: http://[::]:8080".

# 7. Once you can sign in, remove the bootstrap password
az containerapp update -n $APP -g $RG --remove-env-vars Bootstrap__AdminPassword -o none
az containerapp secret remove -n $APP -g $RG --secret-names admin-pwd
```

**Test accounts for evaluators.** Setting one more secret creates an account per role, all with the same
password, so the team and the stakeholder can see what each role sees:

| Sign in as | Role | Sees |
|---|---|---|
| `pa@example.com` | Program Assistant | Statistics, Calendar, Observe Now, Find a Session, My Schedule |
| `ga@example.com` | Graduate Assistant | everything above, plus Import Appointments, Reports, Semesters, Users, Activity |
| `depthead@example.com` | Department Head | the same as a Graduate Assistant |

```powershell
$TESTPWD = Read-Host "Shared test password (10+, upper/lower/digit and one of - _ .)"
az containerapp secret set -n $APP -g $RG --secrets "test-pwd=$TESTPWD"
az containerapp update -n $APP -g $RG --set-env-vars "Demo__TestAccounts__Password=secretref:test-pwd"
```

The accounts are created at the next start, and their password is set back to this one at every start.
Demo sites only: never set this where real records are stored. To turn it off, remove the variable
(`--remove-env-vars Demo__TestAccounts__Password`) and lock the three accounts on **Users**.

What the settings do: `Database__InitializeOnStartup=true` applies migrations at start-up, so a new
migration needs no manual step. `min-replicas 0` means the app costs nothing when idle and the first
request after a pause is slow. `max-replicas 1` because Blazor Server keeps each user's session in one
process. `TZ` sets the app's local time. `/healthz` deliberately does not touch the database, so health
probes do not keep the free database awake.

### Email (Azure Communication Services)

Without these settings the site works as before: email is off, the log says
`Email is off (Email:Provider is not set)`, and admins copy password links from the Users page.
To send invitation and password-link emails, run these once, in the same window as the setup above:

```powershell
# 1. An Email Communication Service with the free Azure-managed domain, and a Communication Service linked to it
az provider register --namespace Microsoft.Communication --wait
az extension add --name communication --upgrade --only-show-errors
$ECS = "ecs-tutorobs-<suffix>"   # globally unique
$ACS = "acs-tutorobs-<suffix>"   # globally unique
az communication email create -n $ECS -g $RG --location Global --data-location "United States" -o table
az communication email domain create --domain-name AzureManagedDomain --email-service-name $ECS -g $RG `
  --location Global --domain-management AzureManaged -o table
az communication create -n $ACS -g $RG --location Global --data-location "United States" -o table
$DOMAINID = az communication email domain show --domain-name AzureManagedDomain --email-service-name $ECS -g $RG --query id -o tsv
az communication update -n $ACS -g $RG --linked-domains $DOMAINID -o none

# 2. The sender address and the connection string (kept in this window only)
$FROMDOMAIN = az communication email domain show --domain-name AzureManagedDomain --email-service-name $ECS -g $RG --query mailFromSenderDomain -o tsv
$FROM = "DoNotReply@$FROMDOMAIN"
$ACSCONN = az communication list-key -n $ACS -g $RG --query primaryConnectionString -o tsv

# 3. Optional: one test email (or Portal > the Communication Service > Email > Try Email)
az communication email send --connection-string $ACSCONN --sender $FROM `
  --to "<you>@kent.edu" --subject "Tutoring Observation Platform test" --text "If you can read this, email works."

# 4. Turn email on. The connection string is a Container App secret, never an env var value.
$FQDN = az containerapp show -n $APP -g $RG --query properties.configuration.ingress.fqdn -o tsv
az containerapp secret set -n $APP -g $RG --secrets "acs-conn=$ACSCONN"
az containerapp update -n $APP -g $RG --set-env-vars `
  "Email__Provider=Acs" `
  "Email__AcsConnectionString=secretref:acs-conn" `
  "Email__FromAddress=$FROM" `
  "Email__AppBaseUrl=https://$FQDN/" -o none
az containerapp logs show -n $APP -g $RG --follow --tail 50
# Expect: a new revision starts with no "Email is off:" lines.
```

To turn email off again: `--remove-env-vars Email__Provider`. If a setting is wrong (a bad connection string,
a missing address), the site still starts: the log says `Email is off: <what is wrong>` and admins copy links.

**Limits.** The Azure-managed domain sends at most 5 emails a minute and 10 an hour, and that cannot be
raised. The app spaces sends to fit (`Email__MaxPerMinute` / `Email__MaxPerHour`, defaults 5 and 10), so
adding 30 people queues 30 invitations that go out over about three hours. Queued emails only go while the
site is awake: with `min-replicas 0` the app stops a few minutes after the last visit, and carries on at the
next one. The Users page shows how many are waiting. To reach people today, choose **Show it here** (or
**Don't send yet** on Add several users) and send the links yourself.

**Junk mail.** Mail from `azurecomm.net` can land in Junk or Quarantine at kent.edu. Check after the first
test. A verified custom domain (a DNS change by whoever owns the domain) fixes that and raises the limits to
30 a minute and 100 an hour: add the domain to the Email Communication Service, link it to `$ACS`, then set
`Email__FromAddress`, `Email__MaxPerMinute=30` and `Email__MaxPerHour=100`.

### Loading the demo data into Azure

```powershell
# Let your own IP in, for the import only
$MYIP = (Invoke-RestMethod https://api.ipify.org)
az sql server firewall-rule create -g $RG -s $SQL -n TempImport --start-ip-address $MYIP --end-ip-address $MYIP

# Point the importer at Azure for this window. Startup init is off so no local dev accounts are created there.
$env:ConnectionStrings__DefaultConnection = $CONN
$env:Database__InitializeOnStartup = "false"
dotnet run --project src/TutorObservations.Web -- import "$PWD\demo-data\demo-workbook.xlsx" --semester "Fall 2026" --start 2026-08-24 --end 2026-12-12 --dry-run
dotnet run --project src/TutorObservations.Web -- import "$PWD\demo-data\demo-workbook.xlsx" --semester "Fall 2026" --start 2026-08-24 --end 2026-12-12

# Clean up straight away
Remove-Item Env:ConnectionStrings__DefaultConnection, Env:Database__InitializeOnStartup
az sql server firewall-rule delete -g $RG -s $SQL -n TempImport
```

Then sign in on the live site as a GA and upload `demo-appointments.csv` on **Import Appointments**.

Or the whole demo site, with forms, PA accounts and two semesters (see "Loading data"). It replaces the
tutors, observations and appointments there, so run it with `--dry-run` first:

```powershell
$MYIP = (Invoke-RestMethod https://api.ipify.org)
az sql server firewall-rule create -g $RG -s $SQL -n TempImport --start-ip-address $MYIP --end-ip-address $MYIP

$env:ConnectionStrings__DefaultConnection = $CONN
$env:DEMO_PA_PASSWORD = Read-Host "Password for the demo PA accounts"
dotnet run --project tools/TutorObservations.DemoData -- site --replace --dry-run
dotnet run --project tools/TutorObservations.DemoData -- site --replace --appointments-out demo-data/demo-site-appointments.csv

Remove-Item Env:ConnectionStrings__DefaultConnection, Env:DEMO_PA_PASSWORD
az sql server firewall-rule delete -g $RG -s $SQL -n TempImport
```

### Shipping a new version

```powershell
# 1. Merge the work into main (pull request), then move release to it. Fast-forward only.
git switch release; git pull; git merge --ff-only origin/main; git push

# 2. Wait for the "publish-image" job of that run to go green on GitHub Actions, then:
$SHA = git rev-parse origin/release
az containerapp update -n $APP -g $RG --image ghcr.io/<github-owner>/tutor-observations:$SHA
```

Roll back with the same `az containerapp update` command and an older release SHA.
`az containerapp revision list -n $APP -g $RG -o table` shows what ran when.

The workflow also has a `deploy` job that does step 2 by itself. It only runs when the repository
variables `AZURE_CONTAINERAPP_NAME` and `AZURE_RESOURCE_GROUP` and the secret `AZURE_CREDENTIALS` are set.

### Rules for hosted data

- Never commit passwords or connection strings. Locally they are user-secrets; hosted values are
  Container App secrets.
- Fake data only on the hosted demo until the ASC approves hosting real student records.
- The GHCR token expires; when image pulls start failing, make a new one and update the app's registry
  password.
