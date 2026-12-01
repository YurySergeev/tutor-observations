namespace TutorObservations.Web.Data.Audit;

public sealed record AuditActionInfo(string Code, string Area, string Label);

// Every action the log records, with the words the Activity page shows for it. The part of the
// code before the dot is its area ("observation.claim" is in "observation").
public static class AuditActions
{
    // Account
    public const string SignIn = "account.sign-in";
    public const string SignInFailed = "account.sign-in-failed";
    public const string LockedOut = "account.locked-out";
    public const string SignOut = "account.sign-out";
    public const string PasswordChanged = "account.password-changed";

    // Users page
    public const string UserCreate = "user.create";
    public const string UserLock = "user.lock";
    public const string UserUnlock = "user.unlock";
    public const string UserResetLink = "user.reset-link";
    public const string UserDelete = "user.delete";
    public const string UserRoleChange = "user.role-change";
    public const string UserEmailQueued = "user.email-queued";
    public const string UserBulkCreate = "user.bulk-create";

    // Scheduling
    public const string ObservationClaim = "observation.claim";
    public const string ObservationRelease = "observation.release";
    public const string ObservationAppointmentCancelled = "observation.appointment-cancelled";
    public const string ObservationReassign = "observation.reassign";
    public const string ObservationComplete = "observation.complete";
    public const string ObservationNoShow = "observation.no-show";

    // Availability
    public const string AvailabilityAdd = "availability.add";
    public const string AvailabilityRemove = "availability.remove";

    // Tutors
    public const string TutorAdd = "tutor.add";
    public const string TutorEdit = "tutor.edit";
    public const string TutorDelete = "tutor.delete";
    public const string TutorRosterAdd = "tutor.roster-add";
    public const string TutorRosterRemove = "tutor.roster-remove";

    // Observation forms (Observe now saves through the same path)
    public const string FormSaveDraft = "form.save-draft";
    public const string FormSubmit = "form.submit";

    // Semesters
    public const string SemesterCreate = "semester.create";
    public const string SemesterEdit = "semester.edit";
    public const string SemesterStartNew = "semester.start-new";

    // Imports
    public const string AppointmentsImport = "appointments.import";
    public const string RosterImport = "roster.import";
    public const string WorkbookImport = "workbook.import";

    // Reports
    public const string ReportDownload = "report.download";

    public static IReadOnlyList<AuditActionInfo> All { get; } =
    [
        new(SignIn, "Account", "Signed in"),
        new(SignInFailed, "Account", "Sign-in failed"),
        new(LockedOut, "Account", "Locked out after failed sign-ins"),
        new(SignOut, "Account", "Signed out"),
        new(PasswordChanged, "Account", "Changed their password"),

        new(UserCreate, "Users", "Added a user"),
        new(UserLock, "Users", "Locked a user"),
        new(UserUnlock, "Users", "Unlocked a user"),
        new(UserResetLink, "Users", "Made a password link"),
        new(UserDelete, "Users", "Deleted a login account"),
        new(UserRoleChange, "Users", "Changed a user's role"),
        new(UserEmailQueued, "Users", "Queued an email to a user"),
        new(UserBulkCreate, "Users", "Added users in bulk"),

        new(ObservationClaim, "Scheduling", "Claimed an appointment"),
        new(ObservationRelease, "Scheduling", "Released an observation"),
        new(ObservationAppointmentCancelled, "Scheduling", "Marked an appointment cancelled"),
        new(ObservationReassign, "Scheduling", "Reassigned an observation"),
        new(ObservationComplete, "Scheduling", "Marked an observation completed"),
        new(ObservationNoShow, "Scheduling", "Marked a no-show"),

        new(AvailabilityAdd, "Availability", "Added availability"),
        new(AvailabilityRemove, "Availability", "Removed availability"),

        new(TutorAdd, "Tutors", "Added a tutor"),
        new(TutorEdit, "Tutors", "Edited a tutor"),
        new(TutorDelete, "Tutors", "Deleted a tutor"),
        new(TutorRosterAdd, "Tutors", "Put a tutor back on the roster"),
        new(TutorRosterRemove, "Tutors", "Took a tutor off the roster"),

        new(FormSaveDraft, "Forms", "Saved a form draft"),
        new(FormSubmit, "Forms", "Submitted a form"),

        new(SemesterCreate, "Semesters", "Created a semester"),
        new(SemesterEdit, "Semesters", "Edited a semester"),
        new(SemesterStartNew, "Semesters", "Started a new semester"),

        new(AppointmentsImport, "Imports", "Imported appointments"),
        new(RosterImport, "Imports", "Imported the tutor roster"),
        new(WorkbookImport, "Imports", "Imported the workbook"),

        new(ReportDownload, "Reports", "Downloaded a report"),
    ];

    public static IReadOnlyList<string> Areas { get; } = All.Select(a => a.Area).Distinct().ToList();

    private static readonly Dictionary<string, AuditActionInfo> ByCode = All.ToDictionary(a => a.Code);

    public static bool IsKnown(string code) => ByCode.ContainsKey(code);

    // An unknown code (an action removed in a later version) still shows, as its code.
    public static string Label(string code) => ByCode.TryGetValue(code, out var info) ? info.Label : code;

    public static IEnumerable<string> InArea(string area) => All.Where(a => a.Area == area).Select(a => a.Code);

    // Sign-in, sign-out and password events: the only ones that keep an IP address.
    public static bool IsAccountAction(string code) => code.StartsWith("account.", StringComparison.Ordinal);
}
