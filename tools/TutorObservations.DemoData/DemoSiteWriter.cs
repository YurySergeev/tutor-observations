using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TutorObservations.Web.Components.Account;
using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Audit;
using TutorObservations.Web.Data.Scheduling;

namespace TutorObservations.DemoData;

public sealed class DemoSiteBlockedException(string message) : Exception(message);

public sealed record DemoSiteResult(int Tutors, int ProgramAssistants, int Accounts, int Observations, int Forms, int Drafts,
    int Corrections, int Appointments, int ActivityEntries);

// Identity set up as the web app sets it up (Program.cs), so demo accounts follow the same rules.
public static class DemoSiteServices
{
    public static ServiceProvider Create(Action<DbContextOptionsBuilder> database)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<ApplicationDbContext>(database);
        services.AddIdentityCore<ApplicationUser>(options =>
            {
                // As in Program.cs. The schema version changes the model (passkeys), so it must match for migrations.
                options.SignIn.RequireConfirmedAccount = true;
                options.Stores.SchemaVersion = IdentitySchemaVersions.Version3;
                options.User.RequireUniqueEmail = true;
                options.Password.RequiredLength = PasswordRules.MinimumLength;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            })
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<ApplicationDbContext>();
        return services.BuildServiceProvider();
    }
}

// Writes a DemoSite into the database in one transaction. With replace, the tutors, PAs, observations,
// forms, appointments, locations and semesters already there go first, with the demo PA accounts and
// the Activity entries an earlier run added; other accounts and the rest of the Activity log stay.
// `db` must be the context `users` works on, so the accounts are part of the same transaction.
public sealed class DemoSiteWriter(ApplicationDbContext db, UserManager<ApplicationUser> users, TimeZoneInfo timeZone)
{
    // In the Details of every Activity entry this writes, so a later --replace can find them.
    private const string DemoMarker = "\"Demo\":true";

    public async Task<DemoSiteResult> WriteAsync(DemoSite site, string paPassword, bool replace, bool dryRun, CancellationToken ct = default)
    {
        if (!await db.Roles.AnyAsync(r => r.Name == Roles.ProgramAssistant, ct))
        {
            throw new DemoSiteBlockedException("The database has no roles yet. Start the app once against it (it creates them), then run this again.");
        }

        var hasData = await db.Tutors.AnyAsync(ct) || await db.Observations.AnyAsync(ct) || await db.Semesters.AnyAsync(ct)
            || await db.ProgramAssistants.AnyAsync(ct) || await db.TutoringSessions.AnyAsync(ct);
        if (hasData && !replace)
        {
            throw new DemoSiteBlockedException(
                "The database already has tutors, PAs, observations, semesters or appointments. Run again with --replace to delete them first.");
        }

        var probe = new ApplicationUser { UserName = $"probe@{DemoSite.EmailDomain}", Email = $"probe@{DemoSite.EmailDomain}" };
        foreach (var validator in users.PasswordValidators)
        {
            var check = await validator.ValidateAsync(users, probe, paPassword);
            if (!check.Succeeded)
            {
                throw new DemoSiteBlockedException("The PA password doesn't meet the app's rules: " + string.Join(" ", check.Errors.Select(e => e.Description)));
            }
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (replace)
        {
            await DeleteAsync(ct);
        }
        else
        {
            // Nothing uses them yet (no observations): the app's default "Tri Towers" and "Eastway" would
            // sit next to the demo's "Tri-Towers Rm 211" and "Eastway Lounge", which cover them.
            await db.Locations.ExecuteDeleteAsync(ct);
        }

        var result = await InsertAsync(site, paPassword, ct);

        if (dryRun)
        {
            await transaction.RollbackAsync(ct);
        }
        else
        {
            await transaction.CommitAsync(ct);
        }
        return result;
    }

    private async Task DeleteAsync(CancellationToken ct)
    {
        await db.AuditEntries.Where(e => e.Details != null && e.Details.Contains(DemoMarker)).ExecuteDeleteAsync(ct);
        await db.ObservationFormRevisions.ExecuteDeleteAsync(ct);
        await db.TaskAnswers.ExecuteDeleteAsync(ct);
        await db.EvalScores.ExecuteDeleteAsync(ct);
        await db.ObservationForms.ExecuteDeleteAsync(ct);
        await db.Observations.ExecuteDeleteAsync(ct);
        await db.TutoringSessions.ExecuteDeleteAsync(ct);
        await db.ObserverAvailabilities.ExecuteDeleteAsync(ct);
        await db.SemesterTutors.ExecuteDeleteAsync(ct);
        await db.ProgramAssistants.ExecuteDeleteAsync(ct);
        await db.Tutors.ExecuteDeleteAsync(ct);
        await db.Locations.ExecuteDeleteAsync(ct);
        await db.Semesters.ExecuteDeleteAsync(ct);
        // Their roles, queued emails and so on go with them (cascade).
        var suffix = "@" + DemoSite.EmailDomain;
        await db.Users.Where(u => u.Email != null && u.Email.EndsWith(suffix)).ExecuteDeleteAsync(ct);
        db.ChangeTracker.Clear();
    }

    private async Task<DemoSiteResult> InsertAsync(DemoSite site, string paPassword, CancellationToken ct)
    {
        var semesters = new Dictionary<DemoSemester, Semester>
        {
            [site.Previous] = new() { Name = site.Previous.Name, StartDate = site.Previous.Start, EndDate = site.Previous.End },
            [site.Current] = new() { Name = site.Current.Name, StartDate = site.Current.Start, EndDate = site.Current.End },
        };
        db.Semesters.AddRange(semesters.Values);

        var locations = DemoRoster.Locations.ToDictionary(name => name, name => new Location { Name = name });
        db.Locations.AddRange(locations.Values);

        var tutors = site.Tutors.ToDictionary(t => t, t => new Tutor
        {
            LastName = t.LastName, FirstName = t.FirstName, User = t.User, Status = t.Status, Notes = t.Notes, Version = Guid.NewGuid(),
        });
        db.Tutors.AddRange(tutors.Values);
        foreach (var (row, tutor) in tutors)
        {
            if (row.OnPrevious) db.SemesterTutors.Add(new SemesterTutor { Semester = semesters[site.Previous], Tutor = tutor });
            if (row.OnCurrent) db.SemesterTutors.Add(new SemesterTutor { Semester = semesters[site.Current], Tutor = tutor });
        }

        var observers = site.Observers.ToDictionary(o => o, o => new ProgramAssistant
        {
            FirstName = o.Person.FirstName, LastName = o.Person.LastName, Initials = o.Initials,
        });
        db.ProgramAssistants.AddRange(observers.Values);
        await db.SaveChangesAsync(ct);

        // Sign-in accounts for the PAs on the current roster, and their weekly availability.
        var accounts = new Dictionary<DemoObserverRow, ApplicationUser>();
        foreach (var observer in site.Observers.Where(o => o.HasAccount))
        {
            var user = new ApplicationUser
            {
                UserName = observer.Email, Email = observer.Email, DisplayName = observer.DisplayName, EmailConfirmed = true,
            };
            Check(await users.CreateAsync(user, paPassword), observer.Email);
            Check(await users.AddToRoleAsync(user, Roles.ProgramAssistant), observer.Email);
            accounts[observer] = user;
            observers[observer].ApplicationUserId = user.Id;
            foreach (var (day, from, to) in observer.Availability)
            {
                db.ObserverAvailabilities.Add(new ObserverAvailability { ProgramAssistant = observers[observer], Day = day, StartTime = from, EndTime = to });
            }
        }

        // Corrections a GA made are credited to the first GA account, if there is one.
        var ga = (await users.GetUsersInRoleAsync(Roles.GraduateAssistant)).OrderBy(u => u.Email, StringComparer.Ordinal).FirstOrDefault();

        var imported = TimeZoneInfo.ConvertTimeToUtc(site.Options.Today.Date.AddDays(-1).AddHours(8), timeZone);
        var sessions = site.Sessions.Where(s => s.InDatabase).ToDictionary(s => s, s => new TutoringSession
        {
            // As AppointmentImporter keys a row with a Navigate id, so importing the CSV matches these.
            ExternalKey = "nav:" + s.Id.ToString(CultureInfo.InvariantCulture), TutorId = tutors[s.Tutor].TutorId,
            StartsAt = s.StartsAt, EndsAt = s.EndsAt, Course = s.Course, Location = s.Location,
            Status = s.Canceled ? SessionStatus.Canceled : SessionStatus.Scheduled, LastImportedAt = imported,
        });
        db.TutoringSessions.AddRange(sessions.Values);

        var observations = new Dictionary<DemoObservationRow, Observation>();
        var corrections = 0;
        foreach (var row in site.Observations)
        {
            var observation = new Observation
            {
                Tutor = tutors[row.Tutor], ProgramAssistant = observers[row.Observer], Location = locations[row.Location],
                Semester = semesters[row.Semester], TutoringSession = row.Session is { } s ? sessions[s] : null,
                ObservationNumber = row.Number, ScheduledDate = row.StartsAt,
                CompletedDate = row.Status == ObservationStatus.Completed ? row.StartsAt.Date : null,
                MeetingType = row.MeetingType, AppointmentType = row.DropIn ? AppointmentType.DropIn : AppointmentType.Scheduled,
                Status = row.Status, Notes = row.Notes,
            };
            observations[row] = observation;
            db.Observations.Add(observation);

            if (row.Form is not { } demoForm)
            {
                continue;
            }
            var form = ToEntity(demoForm, row, accounts.GetValueOrDefault(row.Observer)?.Id);
            form.Observation = observation;
            db.ObservationForms.Add(form);

            foreach (var correction in demoForm.Corrections)
            {
                var by = Corrector(correction, row, accounts, ga);
                db.ObservationFormRevisions.Add(new ObservationFormRevision
                {
                    ObservationForm = form, ReplacedAt = correction.At, ReplacedByUserId = by?.Id, ReplacedByName = by?.UserName,
                    Snapshot = FormSnapshot.Of(ToEntity(correction.Before, row, form.ObserverId), row.MeetingType).ToJson(),
                });
                corrections++;
            }
        }
        await db.SaveChangesAsync(ct);

        var activity = Activity(site, observations, sessions, accounts, ga).ToList();
        db.AuditEntries.AddRange(activity);
        await db.SaveChangesAsync(ct);

        return new DemoSiteResult(
            Tutors: site.Tutors.Count(t => !t.IsProgramAssistant),
            ProgramAssistants: site.Observers.Count,
            Accounts: accounts.Count,
            Observations: site.Observations.Count,
            Forms: site.Observations.Count(o => o.Form is { Submitted: true }),
            Drafts: site.Observations.Count(o => o.Form is { Submitted: false }),
            Corrections: corrections,
            Appointments: sessions.Count,
            ActivityEntries: activity.Count);
    }

    // What the Activity page would have recorded for the current semester as it happened.
    private IEnumerable<AuditEntry> Activity(DemoSite site, Dictionary<DemoObservationRow, Observation> observations,
        Dictionary<DemoSessionRow, TutoringSession> sessions, Dictionary<DemoObserverRow, ApplicationUser> accounts, ApplicationUser? ga)
    {
        foreach (var (row, observation) in observations.Where(o => o.Key.Semester == site.Current))
        {
            if (!accounts.TryGetValue(row.Observer, out var pa))
            {
                continue;
            }
            var id = observation.ObservationId.ToString(CultureInfo.InvariantCulture);
            var what = $"{row.Tutor.Name}, {row.StartsAt.ToString("ddd d MMM h:mm tt", CultureInfo.InvariantCulture)}";
            AuditEntry Entry(DateTime at, ApplicationUser user, string role, string action, string summary, object details) => new()
            {
                OccurredAt = TimeZoneInfo.ConvertTimeToUtc(at, timeZone), UserId = user.Id, UserName = user.UserName ?? "",
                Role = role, Action = action, Outcome = AuditOutcome.Succeeded, EntityType = nameof(Observation), EntityId = id,
                Summary = summary.Length > 500 ? summary[..500] : summary, Details = AuditDetails.Serialize(details),
            };

            if (row.ClaimedAt is { } claimedAt && row.Session is { } session)
            {
                yield return Entry(claimedAt, pa, Roles.ProgramAssistant, AuditActions.ObservationClaim, $"Claimed {what}",
                    new { Appointment = sessions[session].Id, session.Course, session.Location, Demo = true });
            }

            switch (row.Status)
            {
                case ObservationStatus.Canceled when row.ClosedAt is { } closedAt:
                    yield return row.Notes == SchedulingService.AppointmentCancelledReason
                        ? Entry(closedAt, pa, Roles.ProgramAssistant, AuditActions.ObservationAppointmentCancelled,
                            $"Marked {what} as cancelled by the student or tutor", new { Demo = true })
                        : Entry(closedAt, pa, Roles.ProgramAssistant, AuditActions.ObservationRelease,
                            $"Released {what}: {row.Notes}", new { Reason = row.Notes, Demo = true });
                    break;
                case ObservationStatus.NoShow when row.ClosedAt is { } closedAt:
                    yield return Entry(closedAt, pa, Roles.ProgramAssistant, AuditActions.ObservationNoShow, $"Marked {what} as a no-show", new { Demo = true });
                    break;
            }

            if (row.Form is not { } form)
            {
                continue;
            }
            var observed = row.StartsAt.ToString("ddd d MMM h:mm tt", CultureInfo.InvariantCulture);
            if (!form.Submitted)
            {
                yield return Entry(form.SavedAt, pa, Roles.ProgramAssistant, AuditActions.FormSaveDraft, $"Saved a draft form for {row.Tutor.Name}",
                    new { ObserverName = row.Observer.DisplayName, form.Location, Demo = true });
                continue;
            }

            var first = form.Corrections.Count > 0 ? form.Corrections[0].Before : form;
            yield return Entry(form.SavedAt, pa, Roles.ProgramAssistant, AuditActions.FormSubmit,
                $"Submitted the form for {row.Tutor.Name}, observed {observed} (Observation {row.Number})",
                new { Number = row.Number, ObserverName = row.Observer.DisplayName, first.Location, Demo = true });

            for (var i = 0; i < form.Corrections.Count; i++)
            {
                var correction = form.Corrections[i];
                var after = i + 1 < form.Corrections.Count ? form.Corrections[i + 1].Before : form;
                var changed = FormSnapshot.Of(ToEntity(correction.Before, row, null), row.MeetingType)
                    .ChangedFields(FormSnapshot.Of(ToEntity(after, row, null), row.MeetingType));
                var by = Corrector(correction, row, accounts, ga) ?? pa;
                yield return Entry(correction.At, by, by == pa ? Roles.ProgramAssistant : Roles.GraduateAssistant, AuditActions.FormSubmit,
                    $"Changed the submitted form for {row.Tutor.Name}, observed {observed} (Observation {row.Number}): {string.Join(", ", changed)}",
                    new { Number = row.Number, ObserverName = row.Observer.DisplayName, after.Location, ChangedAfterSubmit = true, ChangedFields = changed, Demo = true });
            }
        }
    }

    // A GA for the corrections marked so (when there is a GA account), otherwise the observer.
    private static ApplicationUser? Corrector(DemoCorrection correction, DemoObservationRow row,
        Dictionary<DemoObserverRow, ApplicationUser> accounts, ApplicationUser? ga) =>
        correction.ByAdmin && ga is not null ? ga : accounts.GetValueOrDefault(row.Observer) ?? ga;

    private static ObservationForm ToEntity(DemoForm form, DemoObservationRow row, string? observerId) => new()
    {
        ObserverId = observerId,
        ObserverName = row.Observer.DisplayName,
        ObservedAt = row.StartsAt,
        Subject = form.Subject,
        Location = form.Location,
        StudentCount = form.StudentCount,
        NametagWorn = form.NametagWorn,
        Summary = form.Summary,
        Status = form.Submitted ? FormStatus.Submitted : FormStatus.Draft,
        Version = Guid.NewGuid(),
        PostMeetingDate = form.PostMeetingDate,
        DidWell = form.DidWell,
        CouldImprove = form.CouldImprove,
        Goal = form.Goal,
        ActionStep1 = form.ActionStep1,
        ActionStep2 = form.ActionStep2,
        Scores = RubricData.Rows.Select((r, i) => new EvalScore { Category = r.Category, Rating = form.Ratings[i] }).ToList(),
        Tasks = RubricData.Tasks.Select((q, i) => new TaskAnswer { Question = q, Answer = form.Tasks[i] }).ToList(),
    };

    private static void Check(IdentityResult result, string email)
    {
        if (!result.Succeeded)
        {
            throw new DemoSiteBlockedException($"Could not create the account {email}: " + string.Join(" ", result.Errors.Select(e => e.Description)));
        }
    }

    // The coming appointments as a Navigate export, including a few that aren't in the database yet,
    // so importing it on Import Appointments updates most rows and adds some.
    public static string AppointmentsCsv(DemoSite site)
    {
        var us = CultureInfo.GetCultureInfo("en-US");
        var rng = new Random(unchecked(site.Options.Seed * 31 + 7));
        var csv = new StringBuilder(DemoAppointmentsGenerator.Header).Append('\n');
        foreach (var s in site.Sessions.Where(s => !s.Canceled && s.StartsAt.Date >= site.Options.Today.Date))
        {
            var student = rng.Next(1000, 10000);
            string[] fields =
            [
                s.Id.ToString(CultureInfo.InvariantCulture), $"Student {student:0000}", $"student{student:0000}@example.edu", s.Tutor.User,
                s.StartsAt.ToString("M/d/yyyy h:mm tt", us), s.EndsAt.ToString("M/d/yyyy h:mm tt", us), s.Course, s.Location,
            ];
            csv.AppendJoin(',', fields).Append('\n');
        }
        return csv.ToString();
    }
}
