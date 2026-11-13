using TutorObservations.Web.Data.Scheduling;
using TutorObservations.Web.Data.Tracking;

namespace TutorObservations.Tests.Scheduling;

public class SessionPriorityTests
{
    private static readonly DateTime Earlier = new(2026, 9, 10);
    private static readonly DateTime Later = new(2026, 10, 20);

    private static TutorRow Tutor(string? status, DateTime? o1 = null, DateTime? o2 = null) =>
        new() { Id = 1, LastName = "Tutor", User = "ttutor", Status = status, Observ1 = o1, Observ2 = o2 };

    private static SessionRow Row(int sessionId, string? status, int priority) => new(
        SessionId: sessionId, TutorId: sessionId, TutorName: $"Tutor {sessionId}",
        StartsAt: Later, EndsAt: Later.AddHours(1), Course: null, Location: null, ObserverInitials: null,
        IsMine: false, Claimable: true, Reason: null, FitsAvailability: true, IsOverdue: false,
        TutorStatus: status, CompletedCount: 0, Priority: priority, UpForGrabs: false, ReleasedByInitials: null);

    [Fact]
    public void New_tutors_come_before_returning_ones_and_none_before_one()
    {
        Assert.Equal(SessionPriority.NewNoObservations, SessionPriority.For(Tutor(ObservationRules.StatusNew)));
        Assert.Equal(SessionPriority.NewOneObservation, SessionPriority.For(Tutor(ObservationRules.StatusNew, Earlier)));
        Assert.Equal(SessionPriority.ReturningNoObservations, SessionPriority.For(Tutor(null)));
        Assert.Equal(SessionPriority.ReturningOneObservation, SessionPriority.For(Tutor(null, Earlier)));
    }

    [Fact]
    public void Pas_and_tutors_with_both_observations_go_last()
    {
        Assert.Equal(SessionPriority.Last, SessionPriority.For(Tutor(ObservationRules.StatusPa)));
        Assert.Equal(SessionPriority.Last, SessionPriority.For(Tutor(ObservationRules.StatusNew, Earlier, Later)));
        Assert.Equal(SessionPriority.Last, SessionPriority.For(Tutor(null, Earlier, Later)));
    }

    [Fact]
    public void One_observation_means_one_whatever_its_date()
    {
        // The 14-day gap is SchedulingRules' business, measured against the appointment's date.
        Assert.Equal(SessionPriority.For(Tutor(null, Earlier)), SessionPriority.For(Tutor(null, Later)));
    }

    [Fact]
    public void Each_tier_has_its_own_label()
    {
        Assert.Equal("New · needs Observation 1", SessionPriority.Label(SessionPriority.NewNoObservations));
        Assert.Equal("New · needs Observation 2", SessionPriority.Label(SessionPriority.NewOneObservation));
        Assert.Equal("Returning · needs Observation 1", SessionPriority.Label(SessionPriority.ReturningNoObservations));
        Assert.Equal("Returning · needs Observation 2", SessionPriority.Label(SessionPriority.ReturningOneObservation));
    }

    [Fact]
    public void Find_a_session_offers_the_grid_filters_that_can_ever_be_claimable()
    {
        Assert.DoesNotContain(ObservationRules.BothCompleted, SessionPriority.Filters);
        Assert.DoesNotContain(ObservationRules.ProgramAssistants, SessionPriority.Filters);
        Assert.All(SessionPriority.Filters, f => Assert.Contains(f, ObservationRules.Filters));
    }

    // Sessions 1-4 are tiers 1-4; 5 is a new tutor who is done and 6 a returning one who is done.
    private static readonly SessionRow[] Board =
    [
        Row(1, ObservationRules.StatusNew, SessionPriority.NewNoObservations),
        Row(2, ObservationRules.StatusNew, SessionPriority.NewOneObservation),
        Row(3, null, SessionPriority.ReturningNoObservations),
        Row(4, null, SessionPriority.ReturningOneObservation),
        Row(5, ObservationRules.StatusNew, SessionPriority.Last),
        Row(6, null, SessionPriority.Last),
    ];

    [Theory]
    [InlineData(ObservationRules.All, new[] { 1, 2, 3, 4, 5, 6 })]
    [InlineData(null, new[] { 1, 2, 3, 4, 5, 6 })]
    [InlineData(ObservationRules.NewAll, new[] { 1, 2, 5 })]
    [InlineData(ObservationRules.ReturningAll, new[] { 3, 4, 6 })]
    [InlineData(ObservationRules.NewObservation1Needed, new[] { 1 })]
    [InlineData(ObservationRules.NewObservation2Needed, new[] { 2 })]
    [InlineData(ObservationRules.ReturningObservation1Needed, new[] { 3 })]
    [InlineData(ObservationRules.ReturningObservation2Needed, new[] { 4 })]
    public void Each_filter_keeps_only_its_tutors(string? filter, int[] expected)
    {
        var kept = Board.Where(r => SessionPriority.Matches(filter, r)).Select(r => r.SessionId);

        Assert.Equal(expected, kept);
    }
}
