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
3. Pick a password for your local admin account (10+ characters, with upper, lower, digit and symbol):
   ```bash
   dotnet user-secrets set "Bootstrap:AdminPassword" "<your password>" --project src/TutorObservations.Web
   ```
4. Run the app:
   ```bash
   dotnet run --project src/TutorObservations.Web
   ```
   On first start it creates the database, the roles (PA, GA, DeptHead) and the admin account
   `admin@example.com` with the password from step 3.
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
