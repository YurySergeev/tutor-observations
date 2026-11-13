using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Statistics;
using TutorObservations.Web.Data.Tracking;

namespace TutorObservations.Tests.Statistics;

public class SemesterStatisticsTests
{
    // 24 Aug to 12 Dec is 16 weeks counted in sevens from the first day.
    private static readonly Semester Fall = new()
    {
        SemesterId = 1, Name = "Fall 2026",
        StartDate = new DateTime(2026, 8, 24), EndDate = new DateTime(2026, 12, 12),
    };
    private static readonly DateTime Now = new(2026, 11, 3, 9, 0, 0);

    private static int nextId;

    private static TutorRow Tutor(string? status, DateTime? o1 = null, DateTime? o2 = null) => new()
    {
        Id = ++nextId, LastName = $"Tutor{nextId}", User = $"t{nextId}", Status = status, Observ1 = o1, Observ2 = o2,
    };

    private static ObservationFact Fact(
        ObservationStatus status, DateTime? scheduled = null, DateTime? completed = null, string? observer = "PO",
        bool hasAppointment = false, bool appointmentCancelled = false) =>
        new(status, scheduled, completed, observer, hasAppointment, appointmentCancelled);

    private static SemesterStatisticsResult Build(
        IReadOnlyCollection<TutorRow> tutors, IReadOnlyCollection<ObservationFact>? observations = null,
        DateTime? now = null, int upForGrabs = 0, bool includeObservers = true, Semester? semester = null) =>
        SemesterStatistics.Build(tutors, observations ?? [], semester ?? Fall, now ?? Now, upForGrabs, includeObservers);

    private static readonly DateTime Sep10 = new(2026, 9, 10);
    private static readonly DateTime Oct20 = new(2026, 10, 20);

    [Fact]
    public void Tutors_are_counted_by_new_or_returning_and_by_how_many_observations_they_have()
    {
        var stats = Build(
        [
            Tutor(ObservationRules.StatusNew),
            Tutor(ObservationRules.StatusNew),
            Tutor(ObservationRules.StatusNew, Sep10),
            Tutor(ObservationRules.StatusNew, Sep10, Oct20),
            Tutor(null),
            Tutor(null, Sep10),
            Tutor(null, Sep10),
            Tutor(null, Sep10, Oct20),
            Tutor(null, Sep10, Oct20),
            Tutor(null, Sep10, Oct20),
        ]);

        Assert.Equal(new ProgressCounts(None: 2, One: 1, Both: 1), stats.NewTutors);
        Assert.Equal(new ProgressCounts(None: 1, One: 2, Both: 3), stats.ReturningTutors);
        Assert.Equal(new ProgressCounts(None: 3, One: 3, Both: 4), stats.Tutors);
        Assert.Equal(10, stats.Tutors.Total);
        Assert.Equal(4, stats.RequirementMet);
        Assert.Equal(40, stats.RequirementMetPercent);
        // 3 tutors with one and 4 with two, out of two each for ten tutors.
        Assert.Equal(11, stats.ObservationsCounted);
        Assert.Equal(20, stats.ObservationsRequired);
        Assert.Equal(55, stats.ObservationsPercent);
        Assert.Equal(9, stats.ObservationsStillNeeded);
    }

    [Fact]
    public void Program_assistants_are_counted_apart_and_never_in_the_percentages()
    {
        var stats = Build(
        [
            Tutor(ObservationRules.StatusPa),
            Tutor(ObservationRules.StatusPa, Sep10, Oct20),
            Tutor(null, Sep10, Oct20),
            Tutor(null),
        ]);

        Assert.Equal(2, stats.ProgramAssistants);
        Assert.Equal(2, stats.Tutors.Total);
        Assert.Equal(50, stats.RequirementMetPercent);
        Assert.Equal(4, stats.ObservationsRequired);
        Assert.Equal(2, stats.ObservationsCounted);
    }

    [Fact]
    public void An_empty_roster_gives_zero_percent_not_an_error()
    {
        var stats = Build([]);

        Assert.Equal(0, stats.Tutors.Total);
        Assert.Equal(0, stats.RequirementMetPercent);
        Assert.Equal(0, stats.ObservationsPercent);
        Assert.Equal(0, stats.ObservationsStillNeeded);
    }

    [Fact]
    public void A_third_observation_does_not_push_the_total_past_what_is_required()
    {
        var tutor = Tutor(null, Sep10, Oct20);
        tutor.CompletedCount = 3;

        var stats = Build([tutor],
        [
            Fact(ObservationStatus.Completed, completed: Sep10),
            Fact(ObservationStatus.Completed, completed: Oct20),
            Fact(ObservationStatus.Completed, completed: Oct20.AddDays(7)),
        ]);

        Assert.Equal(2, stats.ObservationsCounted);
        Assert.Equal(2, stats.ObservationsRequired);
        Assert.Equal(100, stats.ObservationsPercent);
        // Every completed observation still shows in the status list.
        Assert.Equal(3, stats.Statuses.Completed);
    }

    [Fact]
    public void Cancellations_are_split_into_released_appointment_cancelled_and_workbook_history()
    {
        var stats = Build([],
        [
            Fact(ObservationStatus.Canceled, hasAppointment: true),
            Fact(ObservationStatus.Canceled, hasAppointment: true),
            Fact(ObservationStatus.Canceled, hasAppointment: true, appointmentCancelled: true),
            Fact(ObservationStatus.Canceled),
            Fact(ObservationStatus.NoShow),
        ]);

        Assert.Equal(2, stats.Statuses.Released);
        Assert.Equal(1, stats.Statuses.AppointmentCancelled);
        Assert.Equal(1, stats.Statuses.Canceled);
        Assert.Equal(1, stats.Statuses.NoShow);
    }

    [Fact]
    public void A_scheduled_observation_is_overdue_once_its_time_has_passed()
    {
        var stats = Build([],
        [
            Fact(ObservationStatus.Scheduled, scheduled: Now.AddMinutes(-1)),
            Fact(ObservationStatus.Scheduled, scheduled: Now.AddDays(-3)),
            Fact(ObservationStatus.Scheduled, scheduled: Now),
            Fact(ObservationStatus.Scheduled, scheduled: Now.AddDays(2)),
            Fact(ObservationStatus.Scheduled),
        ]);

        Assert.Equal(2, stats.Statuses.ScheduledOverdue);
        Assert.Equal(3, stats.Statuses.ScheduledUpcoming);
        Assert.Equal(2, stats.Attention.ScheduledOverdue);
    }

    [Fact]
    public void Observation_2_is_ready_on_day_14_and_waiting_before_it()
    {
        var day13 = Now.Date.AddDays(-13);
        var day14 = Now.Date.AddDays(-14);

        var stats = Build(
        [
            Tutor(null, day13),
            Tutor(ObservationRules.StatusNew, day14),
            Tutor(null, Sep10),
            Tutor(null, Sep10, Oct20),
            Tutor(null),
            Tutor(ObservationRules.StatusPa, Sep10),
        ], upForGrabs: 3);

        Assert.Equal(2, stats.Attention.ReadyForObservation2);
        Assert.Equal(1, stats.Attention.ReadyForObservation2New);
        Assert.Equal(1, stats.Attention.ReadyForObservation2Returning);
        Assert.Equal(1, stats.Attention.WaitingOnGap);
        Assert.Equal(3, stats.Attention.UpForGrabs);
    }

    [Theory]
    [InlineData("2026-08-24", 1, 16, 110, true, false)]
    [InlineData("2026-08-30", 1, 16, 104, true, false)]
    [InlineData("2026-08-31", 2, 15, 103, true, false)]
    [InlineData("2026-11-03", 11, 6, 39, true, false)]
    [InlineData("2026-12-12", 16, 1, 0, true, false)]
    [InlineData("2026-08-20", 0, 16, 114, false, false)]
    [InlineData("2026-12-13", 16, 0, 0, true, true)]
    public void The_week_is_counted_from_the_first_day_of_the_semester(
        string today, int week, int weeksLeft, int daysLeft, bool started, bool ended)
    {
        var time = SemesterStatistics.Time(Fall, DateTime.Parse(today));

        Assert.Equal(new SemesterTime(week, TotalWeeks: 16, weeksLeft, daysLeft, started, ended), time);
    }

    [Fact]
    public void Completions_are_counted_per_week_with_empty_weeks_kept()
    {
        var stats = Build([],
        [
            Fact(ObservationStatus.Completed, completed: new DateTime(2026, 8, 24, 10, 0, 0)),
            Fact(ObservationStatus.Completed, completed: new DateTime(2026, 8, 30, 16, 0, 0)),
            Fact(ObservationStatus.Completed, completed: new DateTime(2026, 9, 8)),
            // No completed date: falls back to when it was scheduled.
            Fact(ObservationStatus.Completed, scheduled: new DateTime(2026, 9, 9)),
            // Dated just outside the semester: first and last week.
            Fact(ObservationStatus.Completed, completed: new DateTime(2026, 8, 20)),
            Fact(ObservationStatus.Completed, completed: new DateTime(2026, 12, 20)),
            // Not completed, or no date at all: not on the chart.
            Fact(ObservationStatus.Scheduled, scheduled: new DateTime(2026, 9, 9)),
            Fact(ObservationStatus.Completed),
        ]);

        Assert.Equal(16, stats.CompletedPerWeek.Count);
        Assert.Equal(new WeekCount(1, new DateTime(2026, 8, 24), 3), stats.CompletedPerWeek[0]);
        Assert.Equal(new WeekCount(2, new DateTime(2026, 8, 31), 0), stats.CompletedPerWeek[1]);
        Assert.Equal(2, stats.CompletedPerWeek[2].Completed);
        Assert.Equal(1, stats.CompletedPerWeek[15].Completed);
        Assert.Equal(6, stats.CompletedPerWeek.Sum(w => w.Completed));
    }

    [Fact]
    public void Pace_compares_what_was_done_per_week_with_what_is_still_needed_per_week()
    {
        // Week 11 of 16: six weeks left including this one. Ten tutors, 20 required.
        var tutors = Enumerable.Range(0, 5).Select(_ => Tutor(null, Sep10))
            .Concat(Enumerable.Range(0, 5).Select(_ => Tutor(null))).ToList();
        var done = Enumerable.Range(0, 5).Select(_ => Fact(ObservationStatus.Completed, completed: Sep10)).ToList();

        var stats = Build(tutors, done);

        Assert.Equal(15, stats.ObservationsStillNeeded);
        Assert.Equal(0.5, stats.AveragePerWeekSoFar); // 5 in 11 weeks, to one decimal
        Assert.Equal(2.5, stats.NeededPerWeek);       // 15 in 6 weeks
    }

    [Fact]
    public void Pace_has_no_weekly_target_once_the_semester_is_over_and_no_average_before_it_starts()
    {
        List<TutorRow> tutors = [Tutor(null)];

        var after = Build(tutors, now: new DateTime(2027, 1, 5));
        Assert.True(after.Time.Ended);
        Assert.Null(after.NeededPerWeek);

        var before = Build(tutors, now: new DateTime(2026, 8, 1));
        Assert.False(before.Time.Started);
        Assert.Equal(0, before.AveragePerWeekSoFar);
        Assert.Equal(0.1, before.NeededPerWeek); // 2 over 16 weeks
    }

    [Fact]
    public void A_semester_of_a_single_day_is_one_week()
    {
        var oneDay = new Semester { Name = "Day", StartDate = Now.Date, EndDate = Now.Date };

        var stats = Build([], semester: oneDay);

        Assert.Equal(new SemesterTime(1, 1, 1, 0, Started: true, Ended: false), stats.Time);
        Assert.Single(stats.CompletedPerWeek);
    }

    [Fact]
    public void Observers_are_named_by_first_initial_and_last_name()
    {
        Assert.Equal("P. Observer", SemesterStatistics.ObserverName("Pat", "Observer", "PO"));
        Assert.Equal("P. Observer", SemesterStatistics.ObserverName(" pat ", " Observer ", null));
        Assert.Equal("Observer", SemesterStatistics.ObserverName("", "Observer", "PO"));
        // Imported from the workbook with initials only.
        Assert.Equal("PO", SemesterStatistics.ObserverName("", "", "PO"));
        Assert.Null(SemesterStatistics.ObserverName(null, null, " "));
    }

    [Fact]
    public void Observers_are_sorted_by_last_name()
    {
        var stats = Build([],
        [
            Fact(ObservationStatus.Completed, observer: "A. Zimmer"),
            Fact(ObservationStatus.Completed, observer: "Z. Abbott"),
            Fact(ObservationStatus.Completed, observer: "B. Abbott"),
            Fact(ObservationStatus.Completed, observer: "MK"),
            Fact(ObservationStatus.Completed, observer: null),
        ]);

        Assert.Equal(["B. Abbott", "Z. Abbott", "MK", "A. Zimmer", SemesterStatistics.Unassigned],
            stats.Observers.Select(o => o.Observer));
    }

    [Fact]
    public void Observers_are_grouped_by_name_with_unassigned_last()
    {
        var stats = Build([],
        [
            Fact(ObservationStatus.Completed, observer: "ZZ"),
            Fact(ObservationStatus.Completed, observer: "AB"),
            Fact(ObservationStatus.Completed, observer: " AB "),
            Fact(ObservationStatus.Scheduled, observer: "AB"),
            Fact(ObservationStatus.NoShow, observer: "AB"),
            Fact(ObservationStatus.Canceled, observer: "AB", hasAppointment: true),
            // Not a release: the appointment itself was cancelled, or there never was one.
            Fact(ObservationStatus.Canceled, observer: "AB", hasAppointment: true, appointmentCancelled: true),
            Fact(ObservationStatus.Canceled, observer: "AB"),
            Fact(ObservationStatus.Completed, observer: null),
            Fact(ObservationStatus.Scheduled, observer: "  "),
        ]);

        Assert.Equal(
        [
            new ObserverCounts("AB", Completed: 2, Scheduled: 1, NoShow: 1, Released: 1),
            new ObserverCounts("ZZ", 1, 0, 0, 0),
            new ObserverCounts(SemesterStatistics.Unassigned, 1, 1, 0, 0),
        ], stats.Observers);
    }

    [Fact]
    public void Observers_are_left_out_unless_asked_for()
    {
        var stats = Build([], [Fact(ObservationStatus.Completed, observer: "AB")], includeObservers: false);

        Assert.Empty(stats.Observers);
        Assert.Equal(1, stats.Statuses.Completed);
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(1, 3, 33)]
    [InlineData(2, 3, 67)]
    [InlineData(1, 8, 13)]
    [InlineData(5, 5, 100)]
    public void Percent_is_whole_and_safe_with_nothing_to_count(int part, int whole, int expected) =>
        Assert.Equal(expected, SemesterStatistics.Percent(part, whole));
}
