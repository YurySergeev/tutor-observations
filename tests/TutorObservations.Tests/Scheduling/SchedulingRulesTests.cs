using TutorObservations.Web.Data;
using TutorObservations.Web.Data.Scheduling;
using TutorObservations.Web.Data.Tracking;

namespace TutorObservations.Tests.Scheduling;

public class SchedulingRulesTests
{
    private static readonly DateTime Now = new(2026, 11, 3, 9, 0, 0);

    private static TutorRow Tutor(string? status = null, DateTime? o1 = null, DateTime? o2 = null) =>
        new() { Id = 1, LastName = "Tutor", User = "ttutor", Status = status, Observ1 = o1, Observ2 = o2 };

    private static SessionFacts Session(DateTime? startsAt = null, string status = SessionStatus.Scheduled)
    {
        var start = startsAt ?? Now.AddDays(3);
        return new SessionFacts(SessionId: 10, StartsAt: start, EndsAt: start.AddHours(1), Status: status);
    }

    private static ObserverFacts Observer(params (DateTime Start, DateTime End)[] booked) =>
        new(ProgramAssistantId: 5, Booked: booked);

    [Fact]
    public void Up_for_grabs_needs_a_live_future_appointment_that_someone_released_and_nobody_holds()
    {
        var future = Now.AddDays(3);

        Assert.True(SchedulingRules.IsUpForGrabs(SessionStatus.Scheduled, future, sessionHasLiveObservation: false, sessionHasCancelledObservation: true, Now));

        // Never claimed, reclaimed, already started, or the appointment itself was cancelled.
        Assert.False(SchedulingRules.IsUpForGrabs(SessionStatus.Scheduled, future, false, sessionHasCancelledObservation: false, Now));
        Assert.False(SchedulingRules.IsUpForGrabs(SessionStatus.Scheduled, future, sessionHasLiveObservation: true, true, Now));
        Assert.False(SchedulingRules.IsUpForGrabs(SessionStatus.Scheduled, Now, false, true, Now));
        Assert.False(SchedulingRules.IsUpForGrabs(SessionStatus.Canceled, future, false, true, Now));
    }

    [Fact]
    public void A_clean_future_session_is_claimable()
    {
        var result = SchedulingRules.CanClaim(Session(), Tutor(), Observer(), false, false, Now);

        Assert.True(result.Allowed);
        Assert.Equal(1, result.ObservationNumber);
    }

    [Fact]
    public void A_cancelled_or_past_session_is_not_claimable()
    {
        Assert.False(SchedulingRules.CanClaim(Session(status: SessionStatus.Canceled), Tutor(), Observer(), false, false, Now).Allowed);
        Assert.False(SchedulingRules.CanClaim(Session(startsAt: Now.AddHours(-1)), Tutor(), Observer(), false, false, Now).Allowed);
    }

    [Fact]
    public void Pas_and_finished_tutors_are_not_claimable()
    {
        Assert.False(SchedulingRules.CanClaim(Session(), Tutor(ObservationRules.StatusPa), Observer(), false, false, Now).Allowed);
        Assert.False(SchedulingRules.CanClaim(Session(), Tutor(null, Now.AddDays(-60), Now.AddDays(-30)), Observer(), false, false, Now).Allowed);
    }

    [Fact]
    public void Only_one_observation_in_flight_per_tutor_and_per_session()
    {
        Assert.False(SchedulingRules.CanClaim(Session(), Tutor(), Observer(), tutorHasLiveObservation: true, sessionHasLiveObservation: false, Now).Allowed);
        Assert.False(SchedulingRules.CanClaim(Session(), Tutor(), Observer(), tutorHasLiveObservation: false, sessionHasLiveObservation: true, Now).Allowed);
    }

    [Fact]
    public void Spacing_uses_the_session_date()
    {
        // Observed 12 days ago: a session 3 days out is 15 days clear, one day out is only 13.
        var tutor = Tutor(null, Now.AddDays(-12));

        Assert.True(SchedulingRules.CanClaim(Session(startsAt: Now.AddDays(3)), tutor, Observer(), false, false, Now).Allowed);
        Assert.False(SchedulingRules.CanClaim(Session(startsAt: Now.AddDays(1)), tutor, Observer(), false, false, Now).Allowed);
    }

    [Fact]
    public void An_observer_cannot_be_in_two_places_at_once()
    {
        var start = Now.AddDays(3);

        var clash = Observer((start.AddMinutes(30), start.AddMinutes(90)));
        Assert.False(SchedulingRules.CanClaim(Session(startsAt: start), Tutor(), clash, false, false, Now).Allowed);

        // Back to back is fine: the first ends exactly when this one starts.
        var backToBack = Observer((start.AddHours(-1), start));
        Assert.True(SchedulingRules.CanClaim(Session(startsAt: start), Tutor(), backToBack, false, false, Now).Allowed);

        var clear = Observer((start.AddHours(2), start.AddHours(3)));
        Assert.True(SchedulingRules.CanClaim(Session(startsAt: start), Tutor(), clear, false, false, Now).Allowed);
    }

    [Fact]
    public void The_second_observation_is_numbered_two()
    {
        var tutor = Tutor(null, Now.AddDays(-30));

        Assert.Equal(2, SchedulingRules.CanClaim(Session(), tutor, Observer(), false, false, Now).ObservationNumber);
    }

    [Fact]
    public void Every_refusal_explains_itself()
    {
        var refused = SchedulingRules.CanClaim(Session(status: SessionStatus.Canceled), Tutor(), Observer(), false, false, Now);

        Assert.False(refused.Allowed);
        Assert.False(string.IsNullOrWhiteSpace(refused.Reason));
    }
}
