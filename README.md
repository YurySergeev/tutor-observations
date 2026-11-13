# Tutoring Observation Platform

Blazor Server (.NET 10) app for the Kent State Academic Success Center. Pages talk to the database
directly through EF Core; there is no separate API. Only accounts created by a Graduate Assistant
or the Department Head can sign in.

## Run it locally (Windows, macOS, Linux)

Everyone uses the same SQL Server 2022 database in Docker, so the setup is identical on every OS.

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download) and [Docker Desktop](https://www.docker.com/products/docker-desktop/).
   - **Apple Silicon Mac (M1 to M4):** in Docker Desktop, open Settings > General and turn on
     **Use Rosetta for x86_64/amd64 emulation on Apple Silicon**. SQL Server only ships an Intel image.
2. Start the database (from the repo root):
   ```bash
   docker compose up -d
   ```
   It listens on `localhost:1433` only, so nobody else on campus Wi-Fi can reach it.
3. Store your local settings as user-secrets (they live in your user profile, never in the repo).
   Passwords need 10+ characters, with upper, lower, digit and symbol.
   ```bash
   # The local database. Use the sa password from docker-compose.yml (or your MSSQL_SA_PASSWORD).
   dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Server=127.0.0.1,1433;Database=TutorObservations;User Id=sa;Password=<sa password>;TrustServerCertificate=True;MultipleActiveResultSets=true" --project src/TutorObservations.Web

   # Your local admin account.
   dotnet user-secrets set "Bootstrap:AdminPassword" "<your password>" --project src/TutorObservations.Web

   # One shared password for the dev accounts (pa@, ga@ and depthead@example.com). Optional.
   dotnet user-secrets set "DevAccounts:Password" "<a password>" --project src/TutorObservations.Web
   ```
4. Run the app:
   ```bash
   dotnet run --project src/TutorObservations.Web
   ```
   On first start it creates the database, the roles (PA, GA, DeptHead), the admin account
   `admin@example.com` with the password from step 3, and one dev account per role if you set
   `DevAccounts:Password`.
5. Sign in, open **Users**, and add test users. Each new user gets a one-time link to set a password
   (there is no email service, so copy the link from the page).

Stop the database with `docker compose down` (data is kept). `docker compose down -v` deletes it.

## Changing the database

1. Edit or add classes in `src/TutorObservations.Web/Data/` and add a `DbSet` to `ApplicationDbContext`.
2. Create a migration and commit it:
   ```bash
   dotnet tool restore
   dotnet ef migrations add <Name> --project src/TutorObservations.Web
   ```
3. Run the app; pending migrations are applied at startup.

Only one person should add a migration at a time. If two branches both add one, re-create yours after merging.

## Data model and rules

- Tables: `Tutors`, `ProgramAssistants`, `Observations` (one row per scheduled attempt), `ObservationForms` + `EvalScores`
  (the ASC form and rubric, one form per observation), `Locations`, `Semesters`. See `Data/`.
- The observation rules (2 per semester, PAs excluded, Observation 2 due 2 weeks after Observation 1, the New / Returning
  filters) live in `Data/Tracking/ObservationRules.cs`. Pages use `TrackingService` instead of the DbContext, so the
  tutor grid, the Statistics page and the form page all apply the same rules.
- **Statistics** (`/statistics`) shows the current semester: tutors by progress, observations by status, pace per
  week, and (for GA / Dept Head) figures per observer. Every number comes from `Data/Statistics/SemesterStatistics.cs`.
  "Requirement met" counts tutors with both Observation 1 and 2 completed this semester; PAs are left out of every
  percentage, and a third observation does not count towards the required total. The tutor grid is not a page of its
  own: **Look up an observation** opens it on Statistics, and nothing is listed until the user searches or picks a group.
- A claimed observation can be cancelled in two ways. **Released** (the observer cannot make it) needs a reason and
  leaves the appointment `Scheduled`; **Appointment cancelled** (student or tutor) also sets the appointment to
  `Canceled`, so nobody can claim it. An appointment is **up for grabs** when it is still `Scheduled`, in the future,
  has no live observation and has at least one cancelled one; this is derived (`SchedulingRules.IsUpForGrabs`), not
  stored. Re-importing a Navigate CSV that still lists a cancelled appointment sets it back to `Scheduled`.
- Observ 1 / Observ 2 on the grid are the completed dates of the tutor's observations numbered 1 and 2 this semester.
  Typing a date completes (or adds) that observation; submitting a form does the same.
- An observation gets its number when it is completed (the tutor's highest + 1) and keeps it. Claimed appointments
  and drafts have no number yet. **Observe now** logs an observation of any tutor at any time, including a third or
  later one; two per semester stays the requirement.

**The app tables' migrations were rebuilt as one migration (`AddObservationTracking`).** If your local database has older
branch migrations applied (`AddTutorObservations`, `AddTutorObservationTables`, ...), reset it once:
`docker compose down -v`, then `docker compose up -d`.

## Importing the ASC Excel workbook

`dotnet run ... -- import` loads the ASC "Observation Tracking & Scheduling" workbook into the database
instead of starting the web server. Code: `src/TutorObservations.Web/Data/Import/`.

```bash
# 1. Check the workbook and the database rules without saving anything
dotnet run --project src/TutorObservations.Web -- import "C:/path/to/Observation Tracking & Scheduling F26.xlsx" \
    --semester "Fall 2026" --start 2026-08-24 --end 2026-12-12 --dry-run

# 2. Save it (add --replace to wipe and reload tutors, PAs, observations, forms, locations and semesters)
dotnet run --project src/TutorObservations.Web -- import "C:/path/to/....xlsx" --semester "Fall 2026" --start 2026-08-24 --end 2026-12-12
```

Use the real semester start and end dates. Use a full path in quotes (the file name has spaces and an `&`).

What it reads:

| Workbook | Database |
|---|---|
| **Tracking** tab: name, USER, Status, Staff Notes | `Tutors` (USER is the unique key) |
| PA lists (First / Last / Initials) on Tracking and the scheduling tabs | `ProgramAssistants` (Initials is the unique key) |
| Every visible tab with "Observing PA" and "Tutor Name" headers (one per month) | one `Observations` row per scheduling row, linked to the tutor, PA, `Locations` row and `Semesters` row |
| Did Observ happen? Yes / No / blank | `Status` Completed / Canceled / Scheduled |
| Observ 1 / Observ 2 on Tracking | checked against the scheduling rows (see below) |

- Columns are found by header text, so inserted or moved columns are fine. Formula columns (New Tutor?, Observ Count, Latest Observ) are ignored; the app recomputes them.
- `TEMPLATE`, example and hidden tabs are skipped.
- Tracking's Observ 1 / Observ 2 dates are treated as the official record. If a scheduling row on that day says No or has no outcome, it is imported as Completed. If the dates differ, the two are treated as one observation. If there is no scheduling row at all, a Completed observation is added. Every one of these cases is listed as a warning.
- Completed observations are numbered 1, 2, 3, ... per tutor, in date order.
- Errors (for example a tutor on a scheduling tab who is missing from Tracking) stop the import and nothing is saved. Warnings are printed for someone to check in the workbook.
- The whole import runs in one transaction. It refuses to load into a database that already has tutor data unless you pass `--replace`.

The workbook contains real student records. It stays out of the repo (`*.xlsx` is in `.gitignore`), and it should only be loaded into your local Docker database until the ASC approves hosting real data. The tests build their own fake workbook.

## Demo data

`tools/TutorObservations.DemoData` writes a **fake** ASC workbook in the same layout: 24 PAs, 90 tutors
(40 new) with generic names, and scheduling rows up to two weeks past `--today`. Every tracking-grid view
has someone in it. `--appointments-out` also writes a matching fake Navigate export for the next three
weeks: mostly claimable appointments, plus a few that Find a Session refuses (tutor already has both
observations, or was observed under 14 days ago). Output goes to `demo-data/`, which is in `.gitignore`.

```powershell
# 1. Generate (same --seed and --today give the same data; --today defaults to the real date)
dotnet run --project tools/TutorObservations.DemoData -- --out demo-data/demo-workbook.xlsx --appointments-out demo-data/demo-appointments.csv --seed 2026

# 2. Load it into a separate demo database, so your normal local data is untouched
$env:ConnectionStrings__DefaultConnection = "Server=127.0.0.1,1433;Database=TutorObs_Demo;User Id=sa;Password=<your local sa password>;TrustServerCertificate=True;MultipleActiveResultSets=true"
dotnet run --project src/TutorObservations.Web -- import "$PWD\demo-data\demo-workbook.xlsx" --semester "Fall 2026" --start 2026-08-24 --end 2026-12-12
```

Run the app from the same PowerShell window (the variable only lasts for that window), sign in as a GA,
and upload `demo-data\demo-appointments.csv` on **Import Appointments**. Then
`Remove-Item Env:ConnectionStrings__DefaultConnection` when you are done.

The hosted demo is always loaded from generated data like this, never from the real workbook.

## Rules for writing pages

- Every page under `Components/Pages` requires a signed-in user (see `Components/Pages/_Imports.razor`).
- Admin-only pages: `@attribute [Authorize(Roles = Roles.Admins)]`. Hiding a button is not security; check the role on the page or in the code that does the work.
- Interactive pages (`@rendermode InteractiveServer`) must use the factory, not an injected DbContext:
  ```razor
  @inject IDbContextFactory<ApplicationDbContext> DbFactory
  ...
  await using var db = await DbFactory.CreateDbContextAsync();
  ```
- Use fake data (no real student or tutor records) until the ASC approves hosting real data.
- Never commit passwords or connection strings for hosted databases. Locally use `dotnet user-secrets`; hosted values live in Azure.

## Hosting

See [docs/DEPLOY.md](docs/DEPLOY.md) for free hosting on Azure Container Apps with an Azure SQL free database.
