using System.Text.RegularExpressions;

namespace TutorObservations.Web.Data.Import;

public sealed record ImportOptions(string SemesterName, DateTime SemesterStart, DateTime SemesterEnd);

// The entities to insert, already linked to each other, plus everything the import noticed.
public sealed class ImportPlan
{
    public required Semester Semester { get; init; }
    public List<Location> Locations { get; } = [];
    public List<ProgramAssistant> ProgramAssistants { get; } = [];
    public List<Tutor> Tutors { get; } = [];
    public required ImportReport Report { get; init; }

    public IEnumerable<Observation> Observations => Tutors.SelectMany(t => t.Observations);
}

// Turns parsed workbook rows into linked entities. Pure logic, no database, so it is unit-testable.
//
// Rules:
//  * The Tracking tab is the roster. Scheduling rows whose tutor is not on it are reported and skipped.
//  * Every scheduling row becomes one Observation:
//        Did Observ happen? = Yes -> Completed (CompletedDate = appointment date)
//                             No  -> Canceled  (the sheet does not say whether it was a cancel or a no-show)
//                           blank -> Scheduled (no outcome recorded yet)
//  * Observ 1 / Observ 2 dates on the Tracking tab are the official record. A date with no matching
//    completed scheduling row either marks that day's row as Completed or adds a Completed observation.
//  * Completed observations are numbered 1 and 2 per tutor in date order.
public static partial class ImportPlanBuilder
{
    public static ImportPlan Build(ParsedWorkbook parsed, ImportOptions options)
    {
        var report = new ImportReport();
        report.Issues.AddRange(parsed.Report.Issues);

        var plan = new ImportPlan
        {
            Semester = new Semester
            {
                Name = options.SemesterName.Trim(),
                StartDate = options.SemesterStart.Date,
                EndDate = options.SemesterEnd.Date,
            },
            Report = report,
        };

        var pas = BuildProgramAssistants(parsed, plan);
        var (tutors, tutorsByRow) = BuildTutors(parsed, plan);
        var locations = new Dictionary<string, Location>(StringComparer.OrdinalIgnoreCase);

        foreach (var attempt in parsed.Attempts)
        {
            var where = $"{attempt.Sheet}!{attempt.Row}";
            if (!tutors.TryGetValue(Key(attempt.TutorName), out var tutor))
            {
                report.Error(where, $"Tutor '{attempt.TutorName}' is not on the Tracking tab; row skipped.");
                continue;
            }

            ProgramAssistant? pa = null;
            if (attempt.ObserverInitials is { } initials && !pas.TryGetValue(initials, out pa))
            {
                pa = new ProgramAssistant { Initials = initials };
                pas[initials] = pa;
                plan.ProgramAssistants.Add(pa);
                report.Warn(where, $"PA initials '{initials}' are not in any PA list; added with no name.");
            }

            Location? location = null;
            if (attempt.Location is { } locationName && !locations.TryGetValue(locationName, out location))
            {
                location = new Location { Name = locationName };
                locations[locationName] = location;
                plan.Locations.Add(location);
            }

            var status = attempt.Happened switch
            {
                true => ObservationStatus.Completed,
                false => ObservationStatus.Canceled,
                null => ObservationStatus.Scheduled,
            };

            if (attempt.Date is { } date && (date < plan.Semester.StartDate || date > plan.Semester.EndDate))
            {
                report.Warn(where, $"Date {date:M/d/yyyy} is outside {plan.Semester.Name} ({plan.Semester.StartDate:M/d} to {plan.Semester.EndDate:M/d/yyyy}).");
            }

            tutor.Observations.Add(new Observation
            {
                Tutor = tutor,
                ProgramAssistant = pa,
                Location = location,
                Semester = plan.Semester,
                ScheduledDate = attempt.Date is { } d ? d + (attempt.Time ?? TimeSpan.Zero) : null,
                CompletedDate = status == ObservationStatus.Completed ? attempt.Date : null,
                MeetingType = attempt.MeetingType,
                AppointmentType = attempt.AppointmentType,
                Status = status,
            });
        }

        ReconcileWithTracking(parsed, tutorsByRow, plan);
        NumberCompletedObservations(plan);
        return plan;
    }

    private static Dictionary<string, ProgramAssistant> BuildProgramAssistants(ParsedWorkbook parsed, ImportPlan plan)
    {
        // The same PA list is repeated on several tabs; the first entry with a name wins.
        var byInitials = new Dictionary<string, ProgramAssistant>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in parsed.ProgramAssistants)
        {
            if (byInitials.TryGetValue(p.Initials, out var existing))
            {
                var sameName = string.Equals(existing.FirstName, p.FirstName, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(existing.LastName, p.LastName, StringComparison.OrdinalIgnoreCase);
                if (!sameName && existing.FirstName.Length > 0 && p.FirstName.Length > 0)
                {
                    plan.Report.Warn(p.Source, $"Initials '{p.Initials}' are used for two PAs ({existing.FirstName} {existing.LastName} / {p.FirstName} {p.LastName}); kept the first.");
                }
                continue;
            }

            var pa = new ProgramAssistant { Initials = p.Initials, FirstName = p.FirstName, LastName = p.LastName };
            byInitials[p.Initials] = pa;
            plan.ProgramAssistants.Add(pa);
        }
        return byInitials;
    }

    private static (Dictionary<string, Tutor> ByName, Dictionary<int, Tutor> ByRow) BuildTutors(ParsedWorkbook parsed, ImportPlan plan)
    {
        var byName = new Dictionary<string, Tutor>();
        var byRow = new Dictionary<int, Tutor>();
        var usernames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in parsed.Tutors)
        {
            var where = $"Tracking!{t.Row}";
            if (byName.ContainsKey(Key(t.Name)))
            {
                plan.Report.Error(where, $"Tutor '{t.Name}' appears twice on the Tracking tab; kept the first row.");
                continue;
            }
            if (!usernames.Add(t.Username))
            {
                plan.Report.Error(where, $"Username '{t.Username}' appears twice on the Tracking tab; row skipped.");
                continue;
            }

            var status = t.Status switch
            {
                null => null,
                var s when s.Equals("new", StringComparison.OrdinalIgnoreCase) => "New",
                var s when s.Equals("pa", StringComparison.OrdinalIgnoreCase) => "PA",
                var s => s,
            };
            if (status is not (null or "New" or "PA"))
            {
                plan.Report.Warn(where, $"Unexpected status '{status}' kept as-is.");
            }

            var (last, first) = SplitName(t.Name);
            var tutor = new Tutor { LastName = last, FirstName = first, User = t.Username, Status = status, Notes = t.Notes };
            byName[Key(t.Name)] = tutor;
            byRow[t.Row] = tutor;
            plan.Tutors.Add(tutor);
        }
        return (byName, byRow);
    }

    private static void ReconcileWithTracking(ParsedWorkbook parsed, Dictionary<int, Tutor> tutorsByRow, ImportPlan plan)
    {
        foreach (var t in parsed.Tutors)
        {
            if (!tutorsByRow.TryGetValue(t.Row, out var tutor))
            {
                continue;
            }

            var where = $"Tracking!{t.Row}";
            var trackingDates = new[] { t.Observation1, t.Observation2 }.OfType<DateTime>().ToList();

            // Completed scheduling rows whose date Tracking does not list: likely the same observation
            // with a mistyped date, so they are paired with unmatched Tracking dates before adding anything.
            var unpairedCompleted = new Queue<Observation>(tutor.Observations
                .Where(o => o.Status == ObservationStatus.Completed && o.ScheduledDate is { } d && !trackingDates.Contains(d.Date))
                .OrderBy(o => o.ScheduledDate));

            foreach (var date in trackingDates)
            {
                var sameDay = tutor.Observations.Where(o => o.ScheduledDate?.Date == date).ToList();
                if (sameDay.Any(o => o.Status == ObservationStatus.Completed))
                {
                    continue;
                }

                if (sameDay.FirstOrDefault() is { } row)
                {
                    plan.Report.Warn(where, $"Tracking lists an observation of '{t.Name}' on {date:M/d/yyyy}, but the scheduling row says it did not happen or has no outcome; imported as Completed.");
                    row.Status = ObservationStatus.Completed;
                    row.CompletedDate = date;
                    continue;
                }

                if (unpairedCompleted.TryDequeue(out var mismatch))
                {
                    plan.Report.Warn(where, $"Tracking lists '{t.Name}' observed on {date:M/d/yyyy}; the scheduling tab has the completed observation on {mismatch.ScheduledDate:M/d/yyyy}. Treated as one observation with the Tracking date as the completed date. Check which date is right.");
                    mismatch.CompletedDate = date;
                    continue;
                }

                plan.Report.Info(where, $"Observation of '{t.Name}' on {date:M/d/yyyy} is only on the Tracking tab; added as Completed with no PA, time or location.");
                tutor.Observations.Add(new Observation
                {
                    Tutor = tutor,
                    Semester = plan.Semester,
                    ScheduledDate = date,
                    CompletedDate = date,
                    Status = ObservationStatus.Completed,
                    Notes = "Imported from the Tracking tab (no scheduling row).",
                });
            }

            foreach (var o in tutor.Observations.Where(o => o.Status == ObservationStatus.Completed
                         && o.CompletedDate is { } d && !trackingDates.Contains(d)))
            {
                plan.Report.Warn(where, $"Scheduling tab shows '{t.Name}' observed on {o.CompletedDate:M/d/yyyy}, but Observ 1/2 on the Tracking tab does not list that date.");
            }
        }
    }

    private static void NumberCompletedObservations(ImportPlan plan)
    {
        foreach (var tutor in plan.Tutors)
        {
            var completed = tutor.Observations
                .Where(o => o.Status == ObservationStatus.Completed)
                .OrderBy(o => o.CompletedDate)
                .ToList();
            for (var i = 0; i < completed.Count; i++)
            {
                completed[i].ObservationNumber = i < 2 ? i + 1 : null;
            }
            if (completed.Count > 2)
            {
                plan.Report.Warn("Tracking", $"'{tutor.TutorName}' has {completed.Count} completed observations; only the first two are numbered.");
            }
        }
    }

    // "Last, First" -> ("Last", "First"). A name without a comma is all last name.
    public static (string Last, string First) SplitName(string name)
    {
        var comma = name.IndexOf(',');
        return comma < 0 ? (name.Trim(), "") : (name[..comma].Trim(), name[(comma + 1)..].Trim());
    }

    // Name matching key: case-insensitive, single spaces, space after the comma optional.
    private static string Key(string name) =>
        Spaces().Replace(name.Replace(",", ", "), " ").Trim().ToLowerInvariant();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
